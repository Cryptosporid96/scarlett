using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion Go and Go 2's back buttons as controller buttons, set inside the controller with its remap command
    /// (experimental; see <see cref="LegionControllerReports.Remap"/>). The controller can't be read back, so what was
    /// written is kept: in this run, per button (forgotten when the controller comes back, AllyButtons.LegionControllerSeen,
    /// and when Scarlett takes control, since it isn't known whether the controller keeps a mapping through a sleep, a
    /// detach or another app), and between runs the buttons Scarlett left a mapping on
    /// (<see cref="LegionControllerSettings.BackButtonsMapped"/>), the only ones ever written back to disabled.
    /// Written only while Scarlett controls the device and no other control app has the controller (as the touchpad);
    /// when Scarlett hands the device back, every mapping it left is disabled. Nothing is written when Scarlett closes.
    /// </summary>
    internal sealed class LegionBackButtonRemap : IBackButtonRemap
    {
        private readonly object _gate = new();
        private readonly object _writeLock = new();
        /// <summary>What the maps want, latest first; null until the first <see cref="Apply"/>.</summary>
        private IReadOnlyDictionary<string, GamepadInputId?>? _wanted;
        /// <summary>What was written in this run and reached the controller, per button (null: disabled). Under <see cref="_writeLock"/>.</summary>
        private readonly Dictionary<string, GamepadInputId?> _sent = new();
        private bool _started;
        /// <summary>When the controller coming back was last followed up (Environment.TickCount64), so a burst of notices writes once.</summary>
        private long _lastSeen = long.MinValue / 2;
        private const long SeenQuietMs = 5000;
        /// <summary>The writes that last failed and when: the same writes aren't tried again for a while on every change.</summary>
        private string? _failedPlan;
        private long _failedAt = long.MinValue / 2;
        private const long RetryMs = 30_000;
        private string? _heldLogged;

        public string? NoteKey => LegionModel.CurrentIsExperimental ? "BackButtonsControllerNote" : "BackButtonsControllerSupportedNote";

        public void Start()
        {
            if (_started) return;
            _started = true;
            // The first report of the controller comes with this too (Scarlett starting), so it covers the start.
            AllyButtons.LegionControllerSeen += () =>
            {
                long now = Environment.TickCount64;
                if (now - _lastSeen < SeenQuietMs) return;
                _lastSeen = now;
                // A moment for a controller that is still coming up.
                Run("the controller reports again", forget: true, delayMs: 1000);
            };
            PowerService.ControlChanged += scarlett =>
            {
                if (scarlett) Run("Scarlett has the controller again", forget: true);
                else HandBack();
            };
            // Another control app started or ended beside Scarlett.
            PowerService.ControlStatusChanged += () => Run("control apps changed", forget: false);
        }

        public void Apply(IReadOnlyDictionary<string, GamepadInputId?> wanted)
        {
            lock (_gate)
            {
                if (_wanted != null && _wanted.Count == wanted.Count && _wanted.All(e => wanted.TryGetValue(e.Key, out var w) && w == e.Value)) return;
                _wanted = wanted;
            }
            Run("back buttons' maps", forget: false);
        }

        /// <summary>Off the calling thread: write what the maps want and the controller doesn't have yet, while Scarlett may.</summary>
        private void Run(string why, bool forget, int delayMs = 0) => _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs);
                lock (_writeLock)
                {
                    if (forget)
                    {
                        _sent.Clear();
                        _failedPlan = null;
                    }
                    IReadOnlyDictionary<string, GamepadInputId?>? wanted;
                    lock (_gate) wanted = _wanted;
                    if (wanted == null || !PowerService.ScarlettControl) return;
                    var mapped = Mapped();
                    var steps = BackButtonRemap.Plan(wanted, _sent, mapped);
                    if (steps.Count == 0) return;
                    // Every control app on these devices sets the controller's own settings too: Scarlett leaves them.
                    if (HeldBy() is { } app)
                    {
                        if (_heldLogged != app) DebugLogger.Log($"[Legion] {why}: back buttons left alone, {app} has the controller");
                        _heldLogged = app;
                        return;
                    }
                    _heldLogged = null;
                    string plan = string.Join(", ", steps);
                    if (plan == _failedPlan && Environment.TickCount64 - _failedAt < RetryMs) return;
                    DebugLogger.Log($"[Legion] {why}: writing the back buttons: {Describe(steps)}");
                    bool failed = Write(steps, why, mapped);
                    _failedPlan = failed ? plan : null;
                    if (failed) _failedAt = Environment.TickCount64;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] back buttons failed: {ex.Message}"); }
        });

        /// <summary>Scarlett handed the device back: every mapping it left is disabled (whoever has the controller now), and the run's record forgotten.</summary>
        private void HandBack() => _ = Task.Run(() =>
        {
            try
            {
                lock (_writeLock)
                {
                    _sent.Clear();
                    _failedPlan = null;
                    var mapped = Mapped();
                    if (mapped.Count == 0) return;
                    var steps = BackButtonRemap.HandBack(mapped);
                    DebugLogger.Log($"[Legion] Scarlett handed the device back: disabling the back buttons it mapped: {Describe(steps)}");
                    Write(steps, "handing back", mapped);
                    // The run's record goes: the app now in control may change the controller.
                    _sent.Clear();
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] back buttons failed: {ex.Message}"); }
        });

        /// <summary>
        /// Writes the steps in order, recording each that reached the controller, and saves the mapped buttons when they
        /// changed. Stops at a controller that isn't there. True when any step failed.
        /// </summary>
        private bool Write(IReadOnlyList<BackButtonStep> steps, string why, List<string> mapped)
        {
            bool failed = false, changed = false;
            foreach (var step in steps)
            {
                if (DeviceButtons.Extra(step.Button)?.RemapCode is not byte code) continue;
                var result = LegionController.SetBackButton(step.Button.ToUpperInvariant(), code, step.Target, why);
                if (result is LegionController.RemapResult.Taken or LegionController.RemapResult.Unanswered)
                {
                    int before = mapped.Count;
                    bool had = mapped.Contains(step.Button);
                    BackButtonRemap.Record(step, _sent, mapped);
                    changed |= mapped.Count != before || had != mapped.Contains(step.Button);
                    continue;
                }
                failed = true;
                if (result == LegionController.RemapResult.NotFound) break;
            }
            if (changed) SaveMapped(mapped);
            return failed;
        }

        /// <summary>The buttons Scarlett left a mapping on, as saved (a copy to change).</summary>
        private static List<string> Mapped() => SettingsStore.Data.LegionController?.BackButtonsMapped is { } saved
            ? saved.Where(button => DeviceButtons.Extra(button)?.RemapCode != null).Distinct().ToList()
            : new List<string>();

        private static void SaveMapped(List<string> mapped)
        {
            var state = SettingsStore.Data.LegionController ??= new LegionControllerSettings();
            state.BackButtonsMapped = mapped.Count == 0 ? null : mapped.ToList();
            SettingsStore.Save();
        }

        private static string Describe(IReadOnlyList<BackButtonStep> steps) =>
            string.Join(", ", steps.Select(s => $"{s.Button.ToUpperInvariant()} {(s.Target is { } t ? t.ToString() : "disabled")}"));

        /// <summary>The app that has the controller's own settings instead of Scarlett, by name, or null (as for the touchpad).</summary>
        private static string? HeldBy() =>
            ControlSoftware.LightingHeldBy(PowerService.ControlStatus, ControlApps.GHelperControllerMode)?.Name;
    }
}
