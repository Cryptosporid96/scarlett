using Scarlett.Services.Power;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion Go and Go 2's touchpad switch (experimental, from the documented protocols; see
    /// <see cref="LegionControllerReports.TouchpadCommands"/>). Read at start and whenever the controller reports again
    /// (AllyButtons.LegionControllerSeen: a reattach, a wake, a mode change) or Scarlett takes control again, so the row can show what the controller
    /// says. Written only once the user switched it on this device (<see cref="LegionControllerSettings.TouchpadSetOn"/>),
    /// and read or written only while Scarlett may set the controller (no other control app has it, as for vibration); after that the
    /// choice is sent again each time the controller comes back, since it isn't known whether the controller keeps it.
    /// </summary>
    internal sealed class LegionTouchpad : ITouchpadSwitch
    {
        private readonly object _writeLock = new();
        /// <summary>What the controller said last: -1 unknown, 0 off, 1 on.</summary>
        private volatile int _reported = -1;
        private bool _started;
        /// <summary>When the controller coming back was last followed up (Environment.TickCount64), so a burst of notices reads once.</summary>
        private long _lastSeen = long.MinValue / 2;
        private const long SeenQuietMs = 5000;

        /// <summary>This handheld's name (IHandheld.Name), the marker that the user switched the touchpad here.</summary>
        private static string Device => Handheld.Current.Name;

        private static LegionControllerSettings? State => SettingsStore.Data.LegionController;

        public string? NoteKey => LegionModel.CurrentIsExperimental ? "LegionTouchpadNote" : null;

        // Legion Space sets the controller itself while it is in control: the switch waits for Scarlett, as the Legion
        // buttons do.
        public string? UnavailableReasonKey => PowerService.ScarlettControl ? null : "NeedsScarlettPerformanceControl";

        public bool? Reported => _reported switch { 0 => false, 1 => true, _ => null };

        public bool? Chosen => State is { } state && state.TouchpadSetOn == Device ? state.TouchpadOn : null;

        // Held off for a sleep screen (HoldOff). The file says what to give back ("on" or "off"), so a run that ended
        // while holding still gives the touchpad back at the next start.
        private volatile bool _held;
        private const string HoldFileName = "sleep-touchpad-off";
        private static string HoldFile => System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, HoldFileName);

        public void HoldOff(bool hold)
        {
            if (hold)
            {
                if (_held) return;
                // Nothing to hold where the touchpad is off anyway, or isn't Scarlett's to switch.
                bool back = Chosen ?? Reported ?? true;
                if (!back || !PowerService.ScarlettControl) return;
                try { System.IO.File.WriteAllText(HoldFile, "on"); }
                catch (Exception ex) { DebugLogger.Log($"[Legion] touchpad left on for the sleep screen (flag not written): {ex.Message}"); return; }
                _held = true;
                Run("a sleep screen is up", write: false, hold: true);
            }
            else GiveBack("the sleep screen is gone");
        }

        /// <summary>The touchpad on again after a hold, from this run or one that ended while holding.</summary>
        private void GiveBack(string why)
        {
            try
            {
                if (!System.IO.File.Exists(HoldFile)) { _held = false; return; }
            }
            catch { _held = false; return; }
            _held = false;
            Run(why, write: Chosen ?? true, done: ok =>
            {
                // Not given back (Scarlett isn't in control now, or no answer): the file stays, and the next time the
                // controller reports or Scarlett has it again tries once more. Held again meanwhile: that hold's end does it.
                if (!ok || _held) return;
                try { System.IO.File.Delete(HoldFile); } catch { }
            });
        }

        private bool HoldLeftBehind
        {
            get
            {
                try { return !_held && System.IO.File.Exists(HoldFile); }
                catch { return false; }
            }
        }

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
                if (_held) Run("the controller reports again during a sleep screen", write: false, delayMs: 1000, hold: true);
                else if (HoldLeftBehind) GiveBack("the controller reports again, and a sleep screen had the touchpad off");
                else Run("the controller reports again", write: Chosen, delayMs: 1000);
            };
            // The app that had the controller may have changed it: Scarlett's choice again once it has the device.
            PowerService.ControlChanged += scarlett =>
            {
                if (!scarlett) return;
                if (_held) Run("Scarlett has the controller again during a sleep screen", write: false, hold: true);
                else if (HoldLeftBehind) GiveBack("Scarlett has the controller again, and a sleep screen had the touchpad off");
                else Run("Scarlett has the controller again", write: Chosen);
            };
        }

        public void Set(bool on)
        {
            var state = SettingsStore.Data.LegionController ??= new LegionControllerSettings();
            state.TouchpadSetOn = Device;
            state.TouchpadOn = on;
            SettingsStore.Save();
            Run("touchpad switched in Settings", write: on);
        }

        /// <summary>Off the calling thread: read the touchpad, and write <paramref name="write"/> when it is set and Scarlett may.</summary>
        /// <param name="hold">Written for a hold (HoldOff): if the hold has ended by the time this runs, the user's choice is written instead.</param>
        /// <param name="done">Told whether a state was written.</param>
        private void Run(string why, bool? write, int delayMs = 0, bool hold = false, Action<bool>? done = null) => _ = Task.Run(async () =>
        {
            bool written = false;
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs);
                lock (_writeLock)
                {
                    // A hold that began or ended while this waited: what holds now wins.
                    if (_held) write = false;
                    else if (hold) write = Chosen;
                    // Every control app on these devices sets the controller's own settings too: Scarlett leaves them.
                    if (HeldBy() is { } app)
                    {
                        DebugLogger.Log($"[Legion] {why}: touchpad left alone, {app} has the controller");
                        return;
                    }
                    // The switch is Scarlett's only while it controls the device (UnavailableReasonKey): reading is still fine.
                    if (!PowerService.ScarlettControl) write = null;
                    if (write is bool wanted)
                    {
                        if (LegionController.SetTouchpad(wanted, why)) { _reported = wanted ? 1 : 0; written = true; }
                    }
                    else if (LegionController.ReadTouchpad(why) is { On: bool read }) _reported = read ? 1 : 0;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] touchpad failed: {ex.Message}"); }
            finally { done?.Invoke(written); }
        });

        /// <summary>The app that has the controller's own settings instead of Scarlett, by name, or null (as for vibration and the lights).</summary>
        private static string? HeldBy() =>
            ControlSoftware.LightingHeldBy(PowerService.ControlStatus, ControlApps.GHelperControllerMode)?.Name;
    }
}
