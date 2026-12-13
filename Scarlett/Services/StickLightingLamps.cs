using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>How Scarlett sets an Ally's stick lights on this device.</summary>
    internal enum StickLightingPath
    {
        /// <summary>Not looked yet (the look runs once, shortly after start).</summary>
        Unknown,
        /// <summary>ASUS's Aura reports straight to the controller chip (<see cref="StickLightingReports"/>).</summary>
        Aura,
        /// <summary>
        /// Windows Dynamic Lighting: the controller is a HID LampArray, which Windows hands to one app at a time (the
        /// app in front, else the first background controller the user ranked in Settings). The chip ignores Aura
        /// while Windows drives it.
        /// </summary>
        LampArray,
    }

    /// <summary>How the user wants the lights of a Dynamic Lighting controller set (Settings → System → Lights → Set the lights).</summary>
    internal enum StickLightingMode
    {
        /// <summary>
        /// The default: Scarlett turns Windows Dynamic Lighting off for the controller and sends the Aura reports,
        /// which stay in the controller, games included.
        /// </summary>
        Controller,
        /// <summary>Through Windows Dynamic Lighting (<c>AllyLampArray</c>), which hands the lamps to one app at a time.</summary>
        Windows,
    }

    /// <summary>What the Windows Dynamic Lighting row shows.</summary>
    internal enum StickDynamicLightingRow
    {
        /// <summary>No row: the controller isn't a Dynamic Lighting device.</summary>
        None,
        /// <summary>Through Windows: who has the lamps, and where to rank Scarlett.</summary>
        Holder,
        /// <summary>On the controller: the state of Windows' switch, which Scarlett turns off.</summary>
        Switch,
    }

    /// <summary>Who has the lamps of a Dynamic Lighting controller, as far as Scarlett can tell.</summary>
    internal enum StickLampsHolder
    {
        /// <summary>Scarlett hasn't asked for them (nothing set yet, or another control app has the lights).</summary>
        NotAsked,
        /// <summary>Windows gives them to Scarlett now.</summary>
        Scarlett,
        /// <summary>Windows gave them to another app (or its own effects) while Scarlett was in the background.</summary>
        OtherInBackground,
        /// <summary>Windows doesn't give them to Scarlett even with Scarlett in front.</summary>
        Other,
    }

    /// <summary>
    /// What the stick lights show on the Dynamic Lighting path: one of four shapes, with the colours already dimmed
    /// to the brightness level and how long each step takes.
    /// </summary>
    internal enum LampShape { Solid, Breathing, Cycle, Rainbow }

    /// <summary>
    /// A look for a LampArray. <paramref name="Colours"/>: Solid and Breathing one colour; Cycle and Rainbow the
    /// colours they go round, in order. <paramref name="StepMs"/>: Cycle and Rainbow the time from one colour to the
    /// next; Breathing one breath; Solid 0.
    /// </summary>
    internal sealed record LampLook(LampShape Shape, IReadOnlyList<StickColour> Colours, int StepMs)
    {
        /// <summary>The record's own equality compares the list by reference: this compares the colours.</summary>
        public bool SameAs(LampLook? other)
        {
            if (other == null || other.Shape != Shape || other.StepMs != StepMs || other.Colours.Count != Colours.Count) return false;
            for (int i = 0; i < Colours.Count; i++) if (other.Colours[i] != Colours[i]) return false;
            return true;
        }

        public string Describe()
        {
            var parts = new List<string>();
            foreach (var colour in Colours) parts.Add($"{colour.R},{colour.G},{colour.B}");
            return $"{Shape} {string.Join(" / ", parts)}{(StepMs > 0 ? $" every {StepMs} ms" : "")}";
        }
    }

    /// <summary>
    /// The decisions of the stick lighting that don't need Windows: which way to set the lights, what each setting
    /// looks like on a Dynamic Lighting controller, and what Settings says about it. Free of Windows calls so it can be
    /// tested; <c>AllyLampArray</c> does the Windows side.
    /// </summary>
    internal static class StickLightingLamps
    {
        /// <summary>ASUS's USB vendor id: the Ally's controller.</summary>
        public const ushort AsusVendorId = 0x0B05;

        /// <summary>
        /// Whether a LampArray device id (a PnP interface path such as
        /// <c>\\?\HID#VID_0B05&amp;PID_1B4C&amp;MI_00#…</c>) is an ASUS device, the Ally's controller on a handheld.
        /// </summary>
        public static bool IsAllyLampArray(string? deviceId) =>
            deviceId != null && deviceId.Contains("VID_0B05", StringComparison.OrdinalIgnoreCase);

        /// <summary>The way to set the lights: Dynamic Lighting when the Ally's controller is a LampArray, else Aura.</summary>
        public static StickLightingPath PathFor(bool allyLampArrayFound) => allyLampArrayFound ? StickLightingPath.LampArray : StickLightingPath.Aura;

        /// <summary>The ids <see cref="StickLightingMode"/> is saved as; anything else (or none) is the default, on the controller.</summary>
        public const string ModeController = "controller", ModeWindows = "dynamic-lighting";

        public static StickLightingMode ModeOf(string? id) => id == ModeWindows ? StickLightingMode.Windows : StickLightingMode.Controller;

        public static string IdOf(StickLightingMode mode) => mode == StickLightingMode.Windows ? ModeWindows : ModeController;

        /// <summary>
        /// Whether the controller's lights are a Windows Dynamic Lighting device: found as one, or Scarlett switched
        /// Dynamic Lighting off for it (Windows may then not list it, and the choice must stay).
        /// </summary>
        public static bool IsDynamicLightingDevice(StickLightingPath detected, bool switchedOff) =>
            detected == StickLightingPath.LampArray || switchedOff;

        /// <summary>
        /// How the lights are written: on a Dynamic Lighting device, Aura in "On the controller" mode and LampArray
        /// through Windows (Aura when Scarlett switched it off and Windows no longer lists it); elsewhere as detected.
        /// </summary>
        public static StickLightingPath WritePath(StickLightingPath detected, StickLightingMode mode, bool switchedOff)
        {
            if (!IsDynamicLightingDevice(detected, switchedOff)) return detected;
            if (mode == StickLightingMode.Controller) return StickLightingPath.Aura;
            return detected == StickLightingPath.LampArray ? StickLightingPath.LampArray : StickLightingPath.Aura;
        }

        /// <summary>Whether Settings offers "Set the lights": only on a Dynamic Lighting device.</summary>
        public static bool OffersMode(StickLightingPath detected, bool switchedOff) => IsDynamicLightingDevice(detected, switchedOff);

        /// <summary>The Windows Dynamic Lighting row for this device and mode.</summary>
        public static StickDynamicLightingRow DynamicLightingRow(StickLightingPath detected, StickLightingMode mode, bool switchedOff) =>
            !IsDynamicLightingDevice(detected, switchedOff) ? StickDynamicLightingRow.None
            : mode == StickLightingMode.Windows ? StickDynamicLightingRow.Holder : StickDynamicLightingRow.Switch;

        /// <summary>
        /// Whether Scarlett wants Windows' switch off for the controller: the user set the lights, Scarlett may set
        /// them (no other control app has them), they are a Dynamic Lighting device, and the mode is on the controller.
        /// Otherwise whatever Scarlett switched off is put back.
        /// </summary>
        public static bool WantsSwitchOff(bool lightingSet, bool mayWrite, StickLightingPath detected, StickLightingMode mode, bool switchedOff) =>
            lightingSet && mayWrite && mode == StickLightingMode.Controller && IsDynamicLightingDevice(detected, switchedOff);

        /// <summary>
        /// Whether the brightness row dims this effect. Aura: only the colour effects (colour cycle and rainbow can only
        /// be dimmed by the chip's own level, which not every Ally honours). Dynamic Lighting: every effect, as Scarlett
        /// picks every colour sent.
        /// </summary>
        public static bool BrightnessDims(StickLightingPath path, string? effect) =>
            path == StickLightingPath.LampArray || StickLightingReports.UsesColour(effect);

        /// <summary>The colours Cycle and Rainbow go round, at full strength: red, yellow, green, cyan, blue, magenta.</summary>
        public static readonly StickColour[] Wheel =
        {
            new("red", 255, 0, 0), new("yellow", 255, 255, 0), new("green", 0, 255, 0),
            new("cyan", 0, 255, 255), new("blue", 0, 0, 255), new("magenta", 255, 0, 255),
        };

        /// <summary>One breath (in, held, out, then a pause before the next), in milliseconds.</summary>
        public const int BreatheInMs = 1500, BreatheHoldMs = 300, BreatheOutMs = 1500, BreathePauseMs = 400;
        public const int BreathMs = BreatheInMs + BreatheHoldMs + BreatheOutMs + BreathePauseMs;
        /// <summary>Colour cycle: from one wheel colour to the next. Rainbow turns faster.</summary>
        public const int CycleStepMs = 2000, RainbowStepMs = 1000;

        private static readonly StickColour Black = new("black", 0, 0, 0);

        /// <summary>
        /// The look for these settings on a LampArray. Off, a chosen black (<see cref="StickLightingReports.IsOff"/>),
        /// or <paramref name="dark"/>: solid black. Every colour is dimmed to the level the same way as on the Aura path
        /// (<see cref="StickLightingReports.Scaled"/>).
        /// </summary>
        public static LampLook LookFor(StickLighting lighting, bool dark)
        {
            if (dark || StickLightingReports.IsOff(lighting)) return new LampLook(LampShape.Solid, new[] { Black }, 0);
            int level = StickLightingReports.Level(lighting);
            string effect = StickLightingReports.Effects[StickLightingReports.EffectIndex(lighting.Effect)].Id;
            var colour = StickLightingReports.Scaled(StickLightingReports.ColourOf(lighting.Colour), level);
            StickColour[] Wheeled() => Array.ConvertAll(Wheel, c => StickLightingReports.Scaled(c, level));
            return effect switch
            {
                StickLightingReports.Breathing => new LampLook(LampShape.Breathing, new[] { colour }, BreathMs),
                StickLightingReports.ColourCycle => new LampLook(LampShape.Cycle, Wheeled(), CycleStepMs),
                StickLightingReports.Rainbow => new LampLook(LampShape.Rainbow, Wheeled(), RainbowStepMs),
                _ => new LampLook(LampShape.Solid, new[] { colour }, 0),
            };
        }

        /// <summary>
        /// Rainbow: where in the wheel lamp <paramref name="lamp"/> of <paramref name="lampCount"/> starts, so the
        /// colours are spread round the lamps and all turn together. Colour cycle: every lamp starts at 0.
        /// </summary>
        public static int StartFor(LampShape shape, int lamp, int lampCount, int colours)
        {
            if (shape != LampShape.Rainbow || lampCount <= 1 || colours <= 0) return 0;
            return (int)((long)Math.Clamp(lamp, 0, lampCount - 1) * colours / lampCount) % colours;
        }

        /// <summary>The colours one lamp goes through, starting at <paramref name="start"/> and wrapping round.</summary>
        public static StickColour[] Sequence(IReadOnlyList<StickColour> colours, int start)
        {
            var sequence = new StickColour[colours.Count];
            for (int i = 0; i < colours.Count; i++) sequence[i] = colours[(start + i) % colours.Count];
            return sequence;
        }

        /// <summary>
        /// Who has the lamps, from what Scarlett saw: whether it asked for them, whether they are its now, whether
        /// Scarlett is the window in front, and whether it lost them the last time it was in the background.
        /// </summary>
        public static StickLampsHolder Holder(bool asked, bool available, bool scarlettInFront, bool lostInBackground)
        {
            if (!asked) return StickLampsHolder.NotAsked;
            if (!available) return scarlettInFront ? StickLampsHolder.Other : StickLampsHolder.OtherInBackground;
            // In front Windows gives the lamps to Scarlett whatever the background order; if a game took them from it
            // last time, say so rather than "Scarlett", as that is what the user sees while playing.
            return lostInBackground ? StickLampsHolder.OtherInBackground : StickLampsHolder.Scarlett;
        }
    }
}
