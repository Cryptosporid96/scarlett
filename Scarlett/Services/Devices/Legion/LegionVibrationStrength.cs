using Scarlett.Services.Power;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion Go and Go 2's vibration strength (experimental, from the documented protocols; see
    /// <see cref="LegionControllerReports.VibrationFor"/> for how Scarlett's percentages map to the controller's levels).
    /// The values are the shared default and per-game ones the Ally uses; the context rule is GameControllerMapping's.
    /// Written only once the user changed a strength on this device (<see cref="LegionControllerSettings.VibrationSetOn"/>),
    /// only while Scarlett may set the controller (no other control app has it), and only when the strength changes.
    /// 100% is the device's own: Scarlett writes nothing until it changed it, and afterwards puts back what it read
    /// before (LegionController.SetVibration).
    /// </summary>
    internal sealed class LegionVibrationStrength : IVibrationStrength
    {
        private readonly object _gate = new();
        /// <summary>The strength wanted last (null: the device's own), and whether it is on the controller.</summary>
        private LegionVibration? _wanted;
        private bool _hasWanted, _applied;
        /// <summary>When writing the wanted strength last failed (the controllers detached, say): not tried again for a while on every save.</summary>
        private long _failedAt = long.MinValue / 2;
        private const long RetryMs = 30_000;
        private readonly object _writeLock = new();
        private string? _heldLogged;

        /// <summary>This handheld's name (IHandheld.Name), the marker that the user set a strength here.</summary>
        private static string Device => Handheld.Current.Name;

        public string? NoteKey => LegionModel.CurrentIsExperimental ? "LegionControllerExperimentalNote" : null;

        private bool SetHere => SettingsStore.Data.LegionController?.VibrationSetOn == Device;

        public void UserChanged()
        {
            var state = SettingsStore.Data.LegionController ??= new LegionControllerSettings();
            // Saved with the strength the caller saves next.
            state.VibrationSetOn = Device;
        }

        public void Apply(int? percent)
        {
            if (!SetHere) return;
            var want = percent is int p ? LegionControllerReports.VibrationFor(ControllerFeel.ClampVibration(p)) : null;
            lock (_gate)
            {
                if (_hasWanted && _wanted == want && (_applied || Environment.TickCount64 - _failedAt < RetryMs)) return;
                _hasWanted = true;
                _wanted = want;
                _applied = false;
            }
            // One write at a time, each of the latest wish: a wish that changes meanwhile has its own turn after.
            _ = Task.Run(() =>
            {
                try
                {
                    lock (_writeLock)
                    {
                        LegionVibration? target;
                        lock (_gate)
                        {
                            if (_applied) return;
                            target = _wanted;
                        }
                        var status = PowerService.ControlStatus;
                        if (ControlSoftware.LightingHeldBy(status, ControlApps.GHelperControllerMode) is { } app)
                        {
                            // Every control app on these devices sets the controller's own settings too: Scarlett leaves them.
                            if (_heldLogged != app.Name) DebugLogger.Log($"[Legion] vibration not written: {app.Name} has the controller");
                            _heldLogged = app.Name;
                            return;
                        }
                        _heldLogged = null;
                        bool ok = LegionController.SetVibration(target, target == null ? "vibration back to the device's own" : "vibration strength");
                        lock (_gate)
                        {
                            if (_wanted != target) return;
                            _applied = ok;
                            if (!ok) _failedAt = Environment.TickCount64;
                        }
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Legion] vibration failed: {ex.Message}"); }
            });
        }
    }
}
