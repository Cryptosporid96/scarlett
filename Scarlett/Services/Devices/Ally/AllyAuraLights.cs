using Scarlett.Services.Power;
using System;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Ally's stick lights set with ASUS's Aura reports (<see cref="StickLightingReports"/>) through the controller
    /// chip (<see cref="AllyController"/>). AllyLighting calls it under its own lock, one send at a time.
    /// </summary>
    internal sealed class AllyAuraLights : IControllerLights
    {
        internal static readonly AllyAuraLights Instance = new();

        /// <summary>The effect last kept with "apply" in this run; null: none yet (so the first write applies).</summary>
        private byte? _applied;
        private StickLightingReports.Look? _lastLook;
        private long _lastAt;
        /// <summary>Held for every read-decide-send of the power-state mask, so an older one never lands after a newer one.</summary>
        private readonly object _maskGate = new();
        /// <summary>The X20's Xbox button bit as last sent (null: not yet in this run).</summary>
        private bool? _buttonLit;

        private AllyAuraLights() { }

        /// <summary>
        /// The models whose lighting protocol is documented: the ROG Ally, Ally X, ROG Xbox Ally, Xbox Ally X and the X20.
        /// An Ally Scarlett doesn't know yet gets no lighting rows.
        /// </summary>
        public bool Supported => AllyModel.Current?.BoardPrefix is "RC71L" or "RC72L" or "RC73Y" or "RC73X" or AllyModel.XboxAllyX20Board;

        public bool IsOwnLampArray(string deviceId) => StickLightingLamps.IsAllyLampArray(deviceId);

        /// <summary>On the Ally the lights stay set during games only on the controller, so that is the default.</summary>
        public StickLightingMode DefaultMode => StickLightingMode.Controller;

        /// <summary>Colour cycle and rainbow can only be dimmed by the chip's own level, which not every Ally honours.</summary>
        public bool BrightnessDims(string? effect) => StickLightingReports.UsesColour(effect);

        public void Forget() => _applied = null;

        /// <summary>
        /// The chip's power-state mask (<see cref="StickLightingReports.LightPower"/>) for the rings: with them off, lit
        /// only while awake, so the chip doesn't light them while the device sleeps; on again, every state, once, to undo
        /// that; otherwise left alone (<see cref="StickLightingReports.LitStatesNeedSending"/>). On the X20 with the Xbox
        /// button's bit as last sent.
        /// </summary>
        public void SendLitStates(StickLighting lighting, string why)
        {
            lock (_maskGate)
            {
                bool off = StickLightingReports.IsOff(lighting);
                bool sentAwakeOnly = SettingsStore.Data.StickLightsAwakeOnly;
                // The X20's mask goes out with the button's light just before every write but a change in Settings.
                bool x20 = AllyModel.Current?.BoardPrefix == AllyModel.XboxAllyX20Board;
                if (!StickLightingReports.LitStatesNeedSending(off, sentAwakeOnly, sentWithButton: x20)) return;
                // Before the button's light was ever sent in this run: as saved in Settings (null: on, as the device comes).
                if (SendMask(awakeOnly: off, x20 && (_buttonLit ?? SettingsStore.Data.XboxButtonLight ?? true), why, "rings") && off != sentAwakeOnly)
                {
                    SettingsStore.Data.StickLightsAwakeOnly = off;
                    SettingsStore.Save();
                }
            }
        }

        /// <summary>
        /// The X20's Xbox button light (XboxButtonLight): the mask with its bit, and the rings' bits as Scarlett last sent
        /// them (awake-only for rings it set to off, every state otherwise, as Armoury Crate sends it). True when the chip took it.
        /// </summary>
        internal bool SendXboxButton(bool lit, string why)
        {
            lock (_maskGate)
            {
                _buttonLit = lit;
                return SendMask(SettingsStore.Data.StickLightsAwakeOnly, lit, why, "Xbox button light");
            }
        }

        /// <summary>
        /// The mask, then with the X20's button lit its brightness at full (<see cref="StickLightingReports.XboxButtonLevel"/>):
        /// the bit alone leaves a button whose level is 0 (Armoury Crate's dimmest, or a chip that came up at 0) dark.
        /// Switched off, only the mask goes: the level stays as the chip has it. True when the chip took the mask.
        /// </summary>
        private static bool SendMask(bool awakeOnly, bool button, string why, string what)
        {
            var mask = StickLightingReports.LightPower(ringsBesidesAwake: !awakeOnly, xboxButton: button);
            var reports = button ? new[] { mask, StickLightingReports.XboxButtonLevel(StickLightingReports.MaxLevel) } : new[] { mask };
            if (AllyController.Send(reports, what) is not { } taken)
            {
                DebugLogger.Log($"[Lighting] lit states not written ({why}, {what}): the controller wasn't found");
                return false;
            }
            DebugLogger.Log($"[Lighting] {why} ({what}): rings lit {(awakeOnly ? "only while awake (dark asleep, at boot and shut down)" : "in every state")}"
                + $"{(button ? ", Xbox button lit" : "")}: {StickLightingReports.Describe(mask, 5)}: {(taken[0] ? "ok" : "refused")}"
                + (button ? $"; button level {StickLightingReports.Describe(reports[1], 5)}: {(taken[1] ? "ok" : "refused")}" : ""));
            return taken[0];
        }

        public void Send(StickLighting lighting, bool dark, string why, bool user)
        {
            var look = StickLightingReports.LookFor(lighting, dark);
            bool apply = _applied != look.Effect;
            if (!user && !apply && _lastLook == look && Environment.TickCount64 - _lastAt < 3000) return;
            var reports = StickLightingReports.Reports(look, apply);
            if (AllyController.Send(reports, "lighting") is not { } taken)
            {
                DebugLogger.Log($"[Lighting] not written ({why}): the controller wasn't found");
                return;
            }
            // The summary (the chosen brightness, then what was sent for it), then each report and whether the
            // chip took it, so a test on the device shows exactly what reached it.
            DebugLogger.Log($"[Lighting] {why}: effect {look.Effect}, brightness {StickLightingReports.Level(lighting)}{(dark || !lighting.On ? " (off)" : "")}"
                + $" sent as colour {look.R},{look.G},{look.B} and chip level {look.Level}{(apply ? ", applying" : "")}");
            // The rings show what the 0x5A reports say; the 0x5D ones are the level's second way in.
            bool shown = true, applied = false;
            for (int i = 0; i < reports.Count; i++)
            {
                DebugLogger.Log($"[Lighting]   {StickLightingReports.Describe(reports[i])}: {(taken[i] ? "ok" : "refused")}");
                if (reports[i][0] == StickLightingReports.ReportId && !taken[i]) shown = false;
                if (StickLightingReports.IsApply(reports[i]) && taken[i]) applied = true;
            }
            if (applied) _applied = look.Effect;
            if (!shown)
            {
                DebugLogger.Log($"[Lighting] not all written ({why}): the chip refused a report");
                return;
            }
            _lastLook = look;
            _lastAt = Environment.TickCount64;
        }
    }
}
