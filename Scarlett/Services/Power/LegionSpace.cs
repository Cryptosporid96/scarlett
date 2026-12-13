using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Turns Legion Space's background pieces off (Scarlett power control) or back on (Legion Space control), the way
    /// Handheld Companion and GoPilot do for the Legion Go (the same service, and the programs it leaves running), in one
    /// elevated PowerShell command (one admin prompt), like <see cref="ArmouryCrateServices"/>.
    ///
    /// Taking over also installs Scarlett's helper (<see cref="LegionScripts.HelperScript"/>), or renews an older one.
    /// Lenovo's firmware interface refuses callers that aren't elevated, and Scarlett isn't, so the helper is a script in
    /// an administrators-only folder that a scheduled task starts elevated, without a prompt, when Scarlett asks: the way
    /// Handheld Companion and Lenovo Legion Toolkit get their own admin rights at sign-in. It stays running while Scarlett
    /// does and answers on a named pipe only the signed-in user can open (<see cref="Devices.LegionHelperProtocol"/>);
    /// Scarlett 0.2.4's helper instead ran once per request (a request file in, an answer in HKLM out) and is still
    /// served that way until the handoff runs again (LegionPower).
    /// </summary>
    internal static class LegionSpace
    {
        private static string[] Services => LegionScripts.Services;
        private static string[] Processes => LegionScripts.Processes;

        internal const string HelperTask = LegionScripts.HelperTask;

        /// <summary>
        /// With Scarlett in control, why Legion Space is no longer switched off (or Scarlett's helper is gone), or null
        /// when everything is as Scarlett left it.
        /// </summary>
        internal static string? TakenBackReason(bool helperNeeded)
        {
            try
            {
                foreach (var name in Services)
                {
                    using var sc = new ServiceController(name);
                    ServiceControllerStatus status;
                    ServiceStartMode start;
                    try { status = sc.Status; start = sc.StartType; }
                    catch (InvalidOperationException) { continue; } // not installed
                    if (status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) return $"{name} is running";
                    if (start != ServiceStartMode.Disabled) return $"{name} is set to start ({start})";
                }
                foreach (var name in Processes)
                {
                    var running = Process.GetProcessesByName(name);
                    foreach (var process in running) process.Dispose();
                    if (running.Length > 0) return $"{name} is running";
                }
                if (helperNeeded && !HelperInstalled) return "Scarlett's helper is not installed";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Legion Space check failed: {ex.Message}");
            }
            return null;
        }

        /// <summary>True when Legion Space's service is on this PC.</summary>
        internal static bool Installed
        {
            get
            {
                foreach (var name in Services)
                {
                    try
                    {
                        using var sc = new ServiceController(name);
                        _ = sc.Status;
                        return true;
                    }
                    catch { } // not installed
                }
                return false;
            }
        }

        /// <summary>True when Legion Space's service or one of its programs is running.</summary>
        internal static bool Running
        {
            get
            {
                try
                {
                    foreach (var name in Services)
                    {
                        try
                        {
                            using var sc = new ServiceController(name);
                            if (sc.Status == ServiceControllerStatus.Running) return true;
                        }
                        catch (InvalidOperationException) { } // not installed
                    }
                    foreach (var name in Processes)
                    {
                        var running = Process.GetProcessesByName(name);
                        foreach (var process in running) process.Dispose();
                        if (running.Length > 0) return true;
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Power] Legion Space check failed: {ex.Message}"); }
                return false;
            }
        }

        /// <summary>True when the helper task is registered (or that can't be told).</summary>
        internal static bool HelperInstalled
        {
            get
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\" + HelperTask);
                    return key != null;
                }
                catch { return true; }
            }
        }

        /// <param name="onStep">Gets each progress marker the handoff writes (see <see cref="ArmouryCrateServices.RunElevatedAsync"/>).
        /// The markers go around <see cref="LegionScripts.ChangeScript"/>: one before it for Legion Space, and one at the
        /// start of the Game Bar slot change it runs last.</param>
        /// <param name="others">Run after Legion Space's own change, inside the same rollback (<see cref="LegionScripts.ChangeScript"/>).</param>
        /// <param name="fullFanOff">Handing back: full fan speed goes off (Scarlett had turned it on).</param>
        internal static Task<bool> SetEnabledAsync(bool enabled, LegionModel model, Action<string>? onStep = null, string others = "", bool fullFanOff = false)
        {
            string helperPath = Devices.LegionLink.HelperPath;
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            string user = identity.Name;
            string sid = identity.User?.Value ?? "";
            if (!enabled && !LegionScripts.ValidSid(sid))
            {
                DebugLogger.Log($"[Power] not handing control to Scarlett: this account's SID '{sid}' isn't a user's");
                return Task.FromResult(false);
            }
            DebugLogger.Log($"[Power] {(enabled ? "re-enabling" : "stopping")} Legion Space services (helper for {user} at {helperPath})");
            string helper = enabled ? "" : LegionScripts.HelperScript(new LegionScripts.HelperSettings(
                Devices.LegionHelperProtocol.PipeName, sid, LegionModel.MinWatts, model.MaxWatts, model.FanCurveFloor,
                LowestWatts: model.LowestWatts));
            string change = LegionScripts.ChangeScript(enabled, user, helperPath, helper,
                "Step 'widget'; " + ArmouryCrateServices.SlotScript(!enabled, makersWidget: null), others, fullFanOff);
            return ArmouryCrateServices.RunElevatedAsync($"Step '{(enabled ? "maker-on" : "maker-off")}'\n" + change, onStep);
        }
    }
}
