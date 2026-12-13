using Scarlett.Services.Devices;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Switches only the built-in gamepad off, on, or off-and-on in Windows, the way Device Manager would, while the
    /// controller chip (and the mapping and lights written to it) is left alone. Switching the chip instead
    /// (<see cref="AllyController.SetEnabled"/>) makes it set itself up again, and the controller dropped once more
    /// about 2 s after every switch-on (Steam's log, 2026-12-08): two connects where this gives one.
    /// Device changes need an administrator, so they are set up once (one admin prompt) as scheduled tasks that run
    /// elevated, which Scarlett starts without a prompt. The tasks act on the gamepad's USB interface (the one above its
    /// HID collection), found when they are set up. The switch-on task also runs at every sign-in: a gamepad left
    /// switched off in Windows (Scarlett ended while it was off) would otherwise stay off, even after a restart.
    /// Which gamepad that is comes from the handheld (<see cref="IControllerPower.WindowsGamepad"/>): the Ally's
    /// controller, or a Legion Go's (where this switch is the only one: see LegionControllerPower).
    /// </summary>
    internal static class GamepadRestart
    {
        private const string RestartTask = "ScarlettRestartController", OffTask = "ScarlettControllerOff", OnTask = "ScarlettControllerOn";
        private static readonly TimeSpan TaskLimit = TimeSpan.FromSeconds(5);
        private static Task<bool>? _installed;
        private static volatile bool _available;

        /// <summary>This device's built-in gamepad as Windows sees it, or null where there is none to switch.</summary>
        private static IWindowsGamepad? Pad => Handheld.Current.ControllerPower?.WindowsGamepad;

        /// <summary>At startup (any thread): whether the tasks exist, checked in the background where the handheld has a gamepad to switch.</summary>
        public static void Init()
        {
            if (_installed != null) return;
            _installed = Task.Run(() =>
            {
                if (Pad is not { ControllerPresent: true }) return false;
                _available = true;
                bool found = Exists(RestartTask) && Exists(OffTask) && Exists(OnTask);
                DebugLogger.Log(found ? "[Controller] gamepad tasks found: Scarlett switches only the gamepad"
                                : Handheld.Current.ControllerPower?.HasWholeSwitch == true ? "[Controller] no gamepad tasks: Scarlett switches the whole controller off and on"
                                : "[Controller] no gamepad tasks: nothing switches the controller on this device until Gamepad only is set up");
                return found;
            });
        }

        private static bool Exists(string task) => Schtasks.Run(out _, TaskLimit, "/query", "/tn", task) == 0;

        /// <summary>This device has a built-in gamepad to switch, so the tasks can be set up (false while that is still being checked).</summary>
        public static bool Available => _available;

        /// <summary>The tasks are set up (false while that is still being checked).</summary>
        public static bool Installed => _installed is { IsCompletedSuccessfully: true, Result: true };

        public enum SetupResult { Done, Declined, NoGamepad, Failed }

        /// <summary>One admin prompt: find the built-in gamepad and register the tasks that switch it.</summary>
        public static async Task<SetupResult> SetUpAsync()
        {
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            DebugLogger.Log($"[Controller] setting up the gamepad tasks for {user}");
            if (Pad is not { } pad) { DebugLogger.Log("[Controller] no built-in gamepad to switch on this device"); return SetupResult.NoGamepad; }
            string? last = null;
            string script = GamepadRestartScript.Setup(user, pad.Ids, RestartTask, OffTask, OnTask);
            bool ok = await Power.ArmouryCrateServices.RunElevatedAsync(script, step =>
            {
                last = step;
                DebugLogger.Log($"[Controller] gamepad task setup: {step}");
            });
            if (ok) { _installed = Task.FromResult(true); return SetupResult.Done; }
            return last switch { null => SetupResult.Declined, "no-gamepad" => SetupResult.NoGamepad, _ => SetupResult.Failed };
        }

        /// <summary>
        /// One admin prompt: switch the gamepad on (in case it was left off) and remove the tasks. Scarlett goes back to
        /// switching the whole controller.
        /// </summary>
        public static async Task<bool> RemoveAsync()
        {
            bool ok = await Power.ArmouryCrateServices.RunElevatedAsync($$"""
                Start-ScheduledTask -TaskName '{{OnTask}}' -ErrorAction SilentlyContinue
                Start-Sleep -Seconds 2
                foreach ($t in '{{RestartTask}}', '{{OffTask}}', '{{OnTask}}') { Unregister-ScheduledTask -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue }
                exit 0
                """);
            if (ok) _installed = Task.FromResult(false);
            DebugLogger.Log(ok ? "[Controller] gamepad tasks removed" : "[Controller] gamepad tasks not removed");
            return ok;
        }

        /// <summary>
        /// Start the restart task: returns once Windows has started it (the gamepad then goes and comes back within about
        /// a second). False when it isn't set up or didn't start. Blocks for up to a few seconds.
        /// </summary>
        public static bool Start() => Installed && Run(RestartTask);

        /// <summary>
        /// Switch the gamepad off in Windows and wait until it is gone (up to 3 s). False when the tasks aren't set up,
        /// the task didn't start, or the gamepad is still there; then it may still go a moment later, so the caller
        /// switches it on again. Blocks.
        /// </summary>
        public static bool SwitchOff()
        {
            if (!Installed || !Run(OffTask)) return false;
            if (WaitFor(present: false, TimeSpan.FromSeconds(3))) return true;
            DebugLogger.Log("[Controller] the gamepad was still there 3 s after the switch-off task started");
            return false;
        }

        /// <summary>
        /// Switch the gamepad on in Windows and wait until it is back (up to 5 s). Works without <see cref="Installed"/>
        /// being known yet (at startup, after a crash): it just tries the task. True when the gamepad is there. Blocks.
        /// </summary>
        public static bool SwitchOn()
        {
            if (!Run(OnTask)) return false;
            if (WaitFor(present: true, TimeSpan.FromSeconds(5))) return true;
            DebugLogger.Log("[Controller] the gamepad wasn't back 5 s after the switch-on task started");
            return false;
        }

        private static bool Run(string task)
        {
            int code = Schtasks.Run(out string output, TaskLimit, "/run", "/tn", task);
            if (code != 0) DebugLogger.Log($"[Controller] task {task} didn't start: exit {code}{(output.Length > 0 ? " (" + output + ")" : "")}");
            return code == 0;
        }

        private static bool WaitFor(bool present, TimeSpan limit)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if ((Pad?.GamepadPresent() ?? false) == present) return true;
                if (sw.Elapsed >= limit) return false;
                Thread.Sleep(100);
            }
        }
    }
}
