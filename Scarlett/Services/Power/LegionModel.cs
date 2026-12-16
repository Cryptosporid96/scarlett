using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The Lenovo Legion Go models Scarlett's power control and extra buttons are made for. Power limits are only
    /// ever written on one of these: Legion laptops expose the same firmware interface with very different ranges.
    /// Product IDs and limits follow the open-source tools that already drive these devices (facts only: none of
    /// their code or assets are included, since their licenses differ from Scarlett's):
    ///   Handheld Companion  https://github.com/Valkirie/HandheldCompanion/tree/main/HandheldCompanion/Devices/Lenovo
    ///   Handheld Daemon     https://github.com/hhd-dev/hhd/tree/master/src/adjustor/drivers/lenovo
    ///                       https://github.com/hhd-dev/hhd/tree/master/src/hhd/device/legion_go
    /// Nothing here has been checked on a device by Scarlett's author.
    /// </summary>
    /// <param name="Id">Device profile id, shared with <see cref="LegionHandheld"/>.</param>
    /// <param name="MaxWatts">Highest sustained limit. Where the two references disagree (Go S: 30 and 33/40), the lower one.</param>
    /// <param name="Controller">Which controller protocol carries the Legion L / Legion R buttons.</param>
    /// <param name="Presets">Lenovo's own modes, with the sustained limit each stands for on this model, lowest first. Only
    /// used until the firmware's own capability table has been read (LegionPower reads it through the helper).</param>
    internal sealed record LegionModel(string Id, string Name, int MaxWatts, (string Name, int Watts)[] Presets,
        LegionControllerKind Controller, params string[] ProductIds)
    {
        /// <summary>
        /// Scarlett's standard lowest limit, and the lowest of the fixed levels. Handheld Daemon treats anything under 7 W as
        /// outside the device's spec; only <see cref="LowestWatts"/> goes lower, where the firmware's own range does.
        /// </summary>
        internal const int MinWatts = 7;

        /// <summary>
        /// The lowest limit Scarlett writes on this model when the firmware's own range for the power source in use goes
        /// that low (<see cref="Clamp"/>); <see cref="MinWatts"/> elsewhere. The Go 2's chip is not recorded anywhere here;
        /// it is taken to run at 5 W. Unverified on a device.
        /// </summary>
        internal int LowestWatts => Id == "legion-go-2" ? 5 : MinWatts;

        /// <summary>
        /// Whether Scarlett's support for this model is still experimental. The Legion Go 2 is fully supported: its power
        /// levels, limits, fan, charge limit, Scarlett control, device buttons, Enhanced sleep and controller settings
        /// were used on one. The original Legion Go and the Legion Go S haven't been tried on a device.
        /// </summary>
        internal bool IsExperimental => Id != "legion-go-2";

        /// <summary>The Legion in use is one whose support is still experimental (true where no Legion was recognized).</summary>
        internal static bool CurrentIsExperimental => Current?.IsExperimental ?? true;

        // Handheld Companion gives every model 8, 15 and 25 W. Handheld Daemon puts the original Go's Performance mode at
        // 20 W and the Go S's at 25 W (performance_tdp in
        // https://github.com/hhd-dev/hhd/blob/master/src/adjustor/drivers/lenovo/__init__.py).
        private static readonly (string Name, int Watts)[] LenovoModes = { ("Quiet", 8), ("Balanced", 15), ("Performance", 25) };

        internal static IReadOnlyList<LegionModel> Models { get; } = new LegionModel[]
        {
            // Performance at 20 W on the original Go: Handheld Daemon's performance_tdp (above).
            new("legion-go", "Lenovo Legion Go", 30, new[] { ("Quiet", 8), ("Balanced", 15), ("Performance", 20) },
                LegionControllerKind.Detachable, "83E1"),
            // The Go 2's own capability table, read on a Go 2 (83N0, BIOS RRCN16WW, on battery, 2026-12-11): the sustained
            // limit's mode rows default to 7, 15 and 20 W.
            new("legion-go-2", "Lenovo Legion Go 2", 35, new[] { ("Quiet", 7), ("Balanced", 15), ("Performance", 20) },
                LegionControllerKind.Detachable, "83N0", "83N1"),
            new("legion-go-s", "Lenovo Legion Go S", 30, LenovoModes, LegionControllerKind.BuiltIn, "83L3", "83N6", "83Q2", "83Q3"),
        };

        /// <summary>
        /// The lowest fan curve Scarlett may write on this model (fan speed in percent at 10, 20 … 100 °C), or null where
        /// the fan table's scale isn't understood: no fan curve is ever written there, only full speed.
        /// The Go S's is its factory curve as GoPilot read it (Fan_Get_Table in Balanced mode, a Go S 83N6, 2026-10-17:
        /// https://github.com/dlavia/GoPilot, src/GoSPanel.Service/LenovoWmi.cs, MinFanCurve), and GoPilot writes
        /// percentages there. The Go 2 answers Fan_Get_Table with 1 2 3 4 5 6 7 7 7 7 (read on a Go 2, 2026-12-11): not
        /// percentages, scale unknown. The original Go: the sources disagree on the table's layout and nothing was read on
        /// one, so it is treated like the Go 2.
        /// </summary>
        internal int[]? FanCurveFloor => Id == "legion-go-s" ? GoSFanFloor : null;

        private static readonly int[] GoSFanFloor = { 25, 27, 32, 36, 41, 45, 51, 55, 59, 64 };

        /// <summary>
        /// The fan speed feature (0x04030001) gives a reading here: GoPilot reads it on the Go S, and on a Go 2 it read
        /// about 2,000 rpm, changing from read to read, with Legion Space in control (2026-12-11; an earlier read gave 0,
        /// likely with the fan stopped). Unknown on the original Go.
        /// </summary>
        internal bool FanSpeedReadable => Id is "legion-go-s" or "legion-go-2";

        /// <summary>
        /// The limit to write: <paramref name="watts"/> inside Scarlett's range for the model (<see cref="MinWatts"/> up to
        /// <paramref name="maxWatts"/>), narrowed to the firmware's own range when it gave one that makes sense. Only a
        /// firmware range that starts below <see cref="MinWatts"/> lowers the bottom, and never past
        /// <paramref name="lowest"/> (the model's <see cref="LowestWatts"/>, or <see cref="MinWatts"/> where the link to the
        /// firmware can't take less); nothing goes past <paramref name="maxWatts"/>.
        /// </summary>
        internal static int Clamp(int watts, int lowest, int maxWatts, (uint Min, uint Max, uint Step)? firmware)
        {
            int low = MinWatts, high = maxWatts;
            if (firmware is { } r && r.Max >= r.Min && r.Max >= MinWatts)
            {
                if (r.Max < high) high = (int)r.Max;
                if (r.Min > low && r.Min <= high) low = (int)r.Min;
                if (r.Min < MinWatts) low = Math.Max(lowest, (int)r.Min);
            }
            return Math.Clamp(watts, low, high);
        }

        /// <summary>
        /// Lenovo's three modes with the sustained limit the firmware's capability table gives each (<paramref name="quiet"/>,
        /// <paramref name="balanced"/>, <paramref name="performance"/>; null when a row couldn't be read), inside Scarlett's
        /// range and lowest first; this model's own table when any is missing or they don't rise from mode to mode.
        /// </summary>
        internal (string Name, int Watts)[] PresetsFrom(int? quiet, int? balanced, int? performance)
        {
            if (quiet is not int q || balanced is not int b || performance is not int p || !(q <= b && b <= p)) return Presets;
            int Fit(int w) => Math.Clamp(w, MinWatts, MaxWatts);
            return new[] { ("Quiet", Fit(q)), ("Balanced", Fit(b)), ("Performance", Fit(p)) };
        }

        private static readonly Lazy<LegionModel?> Detected = new(Detect);

        /// <summary>Development only (see DevPreview): detect this product id instead of the PC Scarlett runs on.</summary>
        internal static string? PreviewProduct { get; set; }

        /// <summary>This device, or null when it isn't a known Legion Go.</summary>
        public static LegionModel? Current => Detected.Value;

        /// <param name="product">SystemProductName: Lenovo's machine type ("83E1").</param>
        /// <param name="bios">BIOSVersion. Some original Legion Go units report no usable product name, so their BIOS family
        /// ("N3CN…", which only the original Go uses) identifies them instead, as Handheld Daemon does.</param>
        internal static LegionModel? Match(string maker, string boardMaker, string product, string bios = "")
        {
            if (!IsLenovo(maker) && !IsLenovo(boardMaker)) return null;
            product = product.Trim();
            foreach (var model in Models)
                if (model.ProductIds.Contains(product, StringComparer.OrdinalIgnoreCase)) return model;
            return bios.Trim().StartsWith("N3CN", StringComparison.OrdinalIgnoreCase) ? Models[0] : null;
        }

        private static bool IsLenovo(string maker) => maker.Trim().Equals("LENOVO", StringComparison.OrdinalIgnoreCase);

        private static LegionModel? Detect()
        {
            try
            {
                if (PreviewProduct is { } preview) return Match("LENOVO", "LENOVO", preview);
                using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                string Read(string field) => bios?.GetValue(field) as string ?? "";
                return Match(Read("SystemManufacturer"), Read("BaseBoardManufacturer"), Read("SystemProductName"), Read("BIOSVersion"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Legion model check failed: {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// Values of Lenovo's firmware interface (see <see cref="LenovoWmi"/>): its modes, and the feature ids of the
    /// Custom mode's power limits.
    /// </summary>
    internal static class LenovoFirmware
    {
        internal const uint ModeQuiet = 1, ModeBalanced = 2, ModePerformance = 3, ModeCustom = 255;

        // Feature ids for the custom mode's limits (watts). Names as in the Linux driver; in brackets, the AMD term. An id
        // is CPU (01), limit, mode (FF Custom; 01 Quiet, 02 Balanced, 03 Performance in the capability table), 00.
        internal const uint SustainedLimit = 0x0102FF00;    // ppt_pl1_spl (SPL)
        internal const uint SlowBoostLimit = 0x0101FF00;    // ppt_pl2_sppt (sPPT)
        internal const uint FastBoostLimit = 0x0103FF00;    // ppt_pl3_fppt (fPPT)
        /// <summary>
        /// ppt_cpu_cl. Not written: GoPilot doesn't write it, and a Go 2 kept reading 23 after Scarlett 0.2.4 wrote 13 to
        /// it (2026-12-11), so it does nothing Scarlett can rely on.
        /// </summary>
        internal const uint CrossLoadingLimit = 0x0106FF00;

        /// <summary>The limits Scarlett writes, all to the same value, sustained first (the order they are named in).</summary>
        internal static readonly uint[] PowerLimits = { SustainedLimit, SlowBoostLimit, FastBoostLimit };

        /// <summary>The capability table's row for a limit in one of Lenovo's modes (1–3), or in Custom (255).</summary>
        internal static uint LimitInMode(uint customLimit, uint mode) => (customLimit & 0xFFFF00FF) | (mode & 0xFF) << 8;

        /// <summary>Full fan speed: 1 on, 0 the fan curve (GoPilot's fan.set, Handheld Companion's FanFullSpeed).</summary>
        internal const uint FanFullSpeed = 0x04020000;
        /// <summary>The fan's speed (RPM): GoPilot's FanRpmId, the kernel's fan reading (wmi-other.c).</summary>
        internal const uint FanSpeed = 0x04030001;
        /// <summary>Long-life charging, which stops at 80%: 1 on, 0 off (GoPilot's ChargeLimitId, the kernel's charge types).</summary>
        internal const uint ChargeLongLife = 0x03010001;
        /// <summary>The APU's temperature (°C): GoPilot's ApuTempId. Read on a Go 2 too (50–54 °C, 2026-12-11).</summary>
        internal const uint ApuTemperature = 0x05040000;
        /// <summary>
        /// The BIOS's UMA frame buffer size (video memory), device byte 0D ("direct BIOS"), as Legion Space reads and writes
        /// it (LegionOSSetting.dll's LNGetDirectBIOSRAM / LNSetDirectBIOSRAM): its value is an index into the sizes the
        /// LENOVO_REPORT_DIRECT_BIOS_DATA row with this Setup_ID lists, never megabytes, and it applies at the next start.
        /// Read 12 (12 GB) on a Go 2, 2026-12-12.
        /// </summary>
        internal const uint UmaFrameBufferSize = 0x0D010201;
    }

    internal enum LegionControllerKind
    {
        /// <summary>Legion Go and Go 2: two detachable controllers behind one USB device (17EF:6182–6185, 61EB–61EE).</summary>
        Detachable,
        /// <summary>Legion Go S: built-in controls (1A86:E310, E311).</summary>
        BuiltIn,
    }
}
