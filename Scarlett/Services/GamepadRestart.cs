using Scarlett.Services.Devices;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    /// A switch-off that Windows refuses or finishes late can leave the gamepad off after Scarlett switched it on again
    /// (<see cref="GamepadLeftOffRules"/>): <see cref="CheckLeftOff"/> switches it on when devices change, after a wake,
    /// and for a while after such a switch-off.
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
                if (step.StartsWith("found ", StringComparison.Ordinal)) Volatile.Write(ref _interfaceId, step[6..].Trim());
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
            // The caller switches it on again now, which does nothing while the switch-off is still going; the switch-off
            // may then still take, or Windows keeps a refused one for the next time the controller comes back.
            WatchLeftOff("a switch-off that didn't finish in time", TimeSpan.FromSeconds(20));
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

        // The gamepad's USB interface, as the switch-on task holds it: read from the task once, or given by the setup.
        private static string? _interfaceId;
        private static int _interfaceRead;
        // One look at a time; a notice during a look asks for one more (device changes come in bursts).
        private static int _looking, _again;
        // Switch-ons since the interface was last seen on (GamepadLeftOffRules.MaxTries). Only the look touches it.
        private static int _tries;

        /// <summary>
        /// Any thread, returns at once: if the gamepad's interface is switched off in Windows while nothing of Scarlett's
        /// means it off (the handheld's controller isn't off for sleep or behind another controller), switch it on. On
        /// devices changed, so a refused switch-off that Windows applies when the controller comes back (after standby)
        /// is undone as soon as it shows. Nothing without the tasks.
        /// </summary>
        public static void CheckLeftOff(string why)
        {
            if (!Installed) return;
            Volatile.Write(ref _again, 1);
            if (Interlocked.Exchange(ref _looking, 1) == 1) return;
            _ = Task.Run(() =>
            {
                do
                {
                    try
                    {
                        while (Interlocked.Exchange(ref _again, 0) == 1) Look(why);
                    }
                    catch (Exception ex) { DebugLogger.Log($"[Controller] checking the gamepad's interface failed: {ex.Message}"); }
                    finally { Volatile.Write(ref _looking, 0); }
                }
                // A notice that came between the last look and the end.
                while (Volatile.Read(ref _again) == 1 && Interlocked.Exchange(ref _looking, 1) == 0);
            });
        }

        /// <summary>
        /// <see cref="CheckLeftOff"/> every second for <paramref name="span"/>: after a wake (the controller comes back on
        /// the bus a few seconds later, and Scarlett may miss the notice while it is still paused) and after a switch-off
        /// that didn't finish in time.
        /// </summary>
        public static void WatchLeftOff(string why, TimeSpan span)
        {
            if (!Installed) return;
            _ = Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed < span)
                {
                    await Task.Delay(1000);
                    CheckLeftOff(why);
                }
            });
        }

        private static void Look(string why)
        {
            if (InterfaceId() is not string id) return;
            var state = ReadState(id);
            if (state == GamepadLeftOffRules.InterfaceState.Running) { _tries = 0; return; }
            bool meantOff = Handheld.Current.ControllerPower?.IsOff == true;
            switch (GamepadLeftOffRules.Decide(state, Installed, meantOff, _tries))
            {
                case GamepadLeftOffRules.Kind.SwitchOn:
                    _tries++;
                    DebugLogger.Log($"[Controller] the gamepad is switched off in Windows with nothing of Scarlett's holding it off ({why}): switching it on (try {_tries} of {GamepadLeftOffRules.MaxTries})");
                    if (!Run(OnTask)) return;
                    var sw = Stopwatch.StartNew();
                    while (sw.Elapsed < TimeSpan.FromSeconds(5) && ReadState(id) == GamepadLeftOffRules.InterfaceState.Disabled) Thread.Sleep(200);
                    bool on = ReadState(id) != GamepadLeftOffRules.InterfaceState.Disabled;
                    if (on) _tries = 0;
                    DebugLogger.Log(on ? "[Controller] gamepad switched on again" : "[Controller] the gamepad is still switched off 5 s after the switch-on task started");
                    break;
                case GamepadLeftOffRules.Kind.GiveUp:
                    // Said once: _tries goes past the limit and stays there until the gamepad is seen on.
                    if (_tries++ == GamepadLeftOffRules.MaxTries)
                        DebugLogger.Log($"[Controller] the gamepad is still switched off in Windows after {GamepadLeftOffRules.MaxTries} switch-ons; not trying again until it is seen on (the sign-in task switches it on too)");
                    break;
            }
        }

        /// <summary>The interface's instance id from the switch-on task, read once; null when there isn't one.</summary>
        private static string? InterfaceId()
        {
            if (Volatile.Read(ref _interfaceId) is string known) return known;
            if (Interlocked.Exchange(ref _interfaceRead, 1) == 1) return null;
            string? id = Schtasks.Run(out string xml, TaskLimit, "/query", "/tn", OnTask, "/xml") == 0 ? GamepadLeftOffRules.InterfaceFromTaskXml(xml) : null;
            DebugLogger.Log(id != null ? $"[Controller] the gamepad's interface, from the switch-on task: {id}"
                : "[Controller] couldn't read the gamepad's interface from the switch-on task: a gamepad Windows leaves switched off isn't noticed");
            Interlocked.CompareExchange(ref _interfaceId, id, null);
            return Volatile.Read(ref _interfaceId);
        }

        private static GamepadLeftOffRules.InterfaceState ReadState(string id)
        {
            try
            {
                if (CM_Locate_DevNodeW(out uint node, id, 0 /*CM_LOCATE_DEVNODE_NORMAL*/) != 0) return GamepadLeftOffRules.FromStatus(false, 0);
                if (CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) != 0) return GamepadLeftOffRules.InterfaceState.Unknown;
                return GamepadLeftOffRules.FromStatus(true, (status & 0x400 /*DN_HAS_PROBLEM*/) != 0 ? problem : 0);
            }
            catch { return GamepadLeftOffRules.InterfaceState.Unknown; }
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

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
