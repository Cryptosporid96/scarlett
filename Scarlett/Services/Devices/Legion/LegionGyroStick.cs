using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion Go 2's own gyro to right stick, for gyro aiming's "Use gyro as right stick" (commands in
    /// <see cref="LegionGyroReports"/>). On: the right controller's gyro is set to move the right stick, while the hold
    /// button is held (the controller's activation button) or always, at gyro aiming's sensitivity and left-right
    /// inversion. Off: the gyro as it was before Scarlett's first write, kept in
    /// <see cref="LegionControllerSettings.GyroStickOriginal"/> until it is put back, so a run that ends with it on is
    /// undone at the next start. A gyro Scarlett never changed is never written.
    /// <para>Written only while Scarlett controls the device and no other app has the controller (as the touchpad and
    /// lights), off the calling thread, one exchange at a time, and only when the wish changed; sent again when the
    /// controller comes back (a reattach, a wake) or Scarlett takes control again.</para>
    /// </summary>
    internal sealed class LegionGyroStick : IGyroStick
    {
        private readonly object _lock = new();
        private GyroStickWanted? _wanted, _applied;
        private bool _wantedSet, _appliedKnown, _started;
        private long _lastSeen = long.MinValue / 2;
        private const long SeenQuietMs = 5000;

        private static LegionControllerSettings State => SettingsStore.Data.LegionController ??= new LegionControllerSettings();

        public void Start()
        {
            if (_started) return;
            _started = true;
            AllyButtons.LegionControllerSeen += () =>
            {
                long now = Environment.TickCount64;
                if (now - _lastSeen < SeenQuietMs) return;
                _lastSeen = now;
                Queue("the controller reports again", force: true, delayMs: 1000);
            };
            PowerService.ControlChanged += scarlett =>
            {
                if (scarlett) Queue("Scarlett has the controller again", force: true);
            };
            // Nothing is wanted yet: this turns off what a run that ended left on.
            Queue("start", force: true);
        }

        public void Want(GyroStickWanted? wanted, string why)
        {
            lock (_lock)
            {
                if (_wantedSet && Equals(wanted, _wanted)) return;
                _wanted = wanted;
                _wantedSet = true;
            }
            Queue(why, force: false);
        }

        public void OffNow(string why)
        {
            lock (_lock)
            {
                _wanted = null;
                _wantedSet = true;
                ApplyLocked(why, force: false);
            }
        }

        private void Queue(string why, bool force, int delayMs = 0) => _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs);
                lock (_lock) ApplyLocked(why, force);
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] gyro on the right stick failed: {ex.Message}"); }
        });

        /// <summary>Brings the controller to the latest wish, under the lock. Left as it is when it isn't Scarlett's to set.</summary>
        private void ApplyLocked(string why, bool force)
        {
            var wanted = _wanted;
            if (!force && _appliedKnown && Equals(wanted, _applied)) return;
            if (wanted == null && State.GyroStickOriginal == null)
            {
                // Scarlett never changed the gyro (or already put it back): it is left as Legion Space set it.
                _applied = null;
                _appliedKnown = true;
                return;
            }
            if (HeldBy() is { } app)
            {
                DebugLogger.Log($"[Legion] {why}: gyro on the right stick left alone, {app} has the controller");
                return;
            }
            if (!PowerService.ScarlettControl)
            {
                DebugLogger.Log($"[Legion] {why}: gyro on the right stick left alone, Scarlett doesn't control the device");
                return;
            }
            bool ok = wanted == null ? TurnOff(why) : TurnOn(wanted, why);
            if (!ok) return;
            _applied = wanted;
            _appliedKnown = true;
        }

        private static bool TurnOn(GyroStickWanted wanted, string why)
        {
            List<LegionCommand> reads = new();
            var read = LegionHid.Send($"{why}, reading the right gyro", device =>
            {
                reads = device == LegionProtocol.Go2025
                    ? new() { LegionGyroReports.ReadOutput(), LegionGyroReports.ReadActivation(), LegionGyroReports.ReadSettings() }
                    : new();
                return reads;
            });
            if (read == null) return false;
            if (read.Device != LegionProtocol.Go2025)
            {
                DebugLogger.Log($"[Legion] {why}: no gyro command is known for this controller ({read.Device}); gyro stays off on the right stick");
                return false;
            }
            if (read.Results is not [{ Reply: [var output, ..] }, { Reply: var activationRead }, { Reply: var settingsRead }]
                || !LegionGyroReports.IsOutput(output) || LegionGyroReports.ActivationOf(activationRead) is not { } activation
                || !LegionGyroReports.LooksLikeSettings(settingsRead))
            {
                DebugLogger.Log($"[Legion] {why}: the right gyro didn't read as expected; nothing written");
                return false;
            }
            var settings = LegionGyroReports.SettingsOf(settingsRead!);
            if (State.GyroStickOriginal == null)
            {
                // Kept before the first write, so it is put back however this run ends.
                State.GyroStickOriginal = LegionGyroReports.Original(output, activation, settings);
                SettingsStore.Save();
                DebugLogger.Log($"[Legion] {why}: the right gyro before Scarlett: {State.GyroStickOriginal}");
            }
            var writes = new List<LegionCommand>
            {
                LegionGyroReports.SetSettings(LegionGyroReports.SettingsFor(settings, wanted)),
                LegionGyroReports.SetActivation(LegionGyroReports.ActivationData(wanted.Hold)),
                LegionGyroReports.SetOutput(LegionGyroReports.OutputRightStick),
            };
            bool ok = Write(why, writes);
            DebugLogger.Log($"[Legion] {why}: gyro on the right stick ({(wanted.Hold == Models.GamepadInputId.Nothing ? "always" : "while holding " + wanted.Hold)}, "
                + $"{wanted.Sensitivity}% as {LegionGyroReports.SensitivityByte(wanted.Sensitivity)}{(wanted.InvertHorizontal ? ", left and right inverted" : "")}): {(ok ? "taken" : "not taken")}");
            return ok;
        }

        private static bool TurnOff(string why)
        {
            if (LegionGyroReports.ParseOriginal(State.GyroStickOriginal) is not { } original)
            {
                DebugLogger.Log($"[Legion] {why}: the right gyro's kept original doesn't read ({State.GyroStickOriginal}); its output goes back to nothing");
                original = (LegionGyroReports.OutputNothing, new byte[] { 0x01 }, Array.Empty<byte>());
            }
            var writes = new List<LegionCommand>
            {
                // The stick first, so the gyro stops moving it before anything else changes.
                LegionGyroReports.SetOutput(original.Output),
                LegionGyroReports.SetActivation(original.Activation),
            };
            if (original.Settings.Length == LegionGyroReports.SettingsLength) writes.Add(LegionGyroReports.SetSettings(original.Settings));
            bool ok = Write(why, writes);
            DebugLogger.Log($"[Legion] {why}: gyro off the right stick, back as it was: {(ok ? "taken" : "not taken")}");
            if (!ok) return false;
            State.GyroStickOriginal = null;
            SettingsStore.Save();
            return true;
        }

        private static bool Write(string why, List<LegionCommand> writes)
        {
            var exchange = LegionHid.Send(why, device => device == LegionProtocol.Go2025 ? writes : Array.Empty<LegionCommand>());
            return exchange is { Device: LegionProtocol.Go2025 } && exchange.Results.Length == writes.Count
                && exchange.Results.All(result => result.Sent && LegionControllerReports.Taken(result.Reply));
        }

        /// <summary>The app that has the controller's own settings instead of Scarlett, by name, or null (as for the touchpad).</summary>
        private static string? HeldBy() =>
            ControlSoftware.LightingHeldBy(PowerService.ControlStatus, ControlApps.GHelperControllerMode)?.Name;
    }
}
