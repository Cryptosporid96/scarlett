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
        /// The chip's power-state mask (<see cref="StickLightingReports.LightPower"/>): with the rings off, lit only while
        /// awake, so the chip doesn't light them while the device sleeps; the X20's Xbox button light as it is now.
        /// </summary>
        public void SendLitStates(StickLighting lighting, string why)
        {
            bool besidesAwake = StickLightingReports.RingsLitBesidesAwake(lighting);
            var report = StickLightingReports.LightPower(besidesAwake, XboxButtonLight.Lit);
            if (AllyController.Send(new[] { report }, "lighting states") is not { } taken)
            {
                DebugLogger.Log($"[Lighting] lit states not written ({why}): the controller wasn't found");
                return;
            }
            DebugLogger.Log($"[Lighting] {why}: rings lit {(besidesAwake ? "in every state" : "only while awake (dark asleep, at boot and shut down)")}:"
                + $" {StickLightingReports.Describe(report, 5)}: {(taken[0] ? "ok" : "refused")}");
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
