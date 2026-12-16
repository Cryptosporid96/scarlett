using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// A row of the Game preset editor (≡ Options → Game preset), top to bottom: what another screen asks the editor to
    /// open at (GameOptionsPanels.OpenGamePreset), and what "Use normal" (Y) sets back to the normal setting.
    /// </summary>
    internal enum PresetRow
    {
        /// <summary>The Game preset switch.</summary>
        Switch,
        /// <summary>The power on battery: the way, Dynamic's target, the limit and Battery life's play time.</summary>
        Battery,
        /// <summary>The power plugged in: the way, Dynamic's target and the limit.</summary>
        Plugged,
        FrameLimit,
        Resolution,
        RefreshRate,
        Rsr,
        RsrSharpness,
        Fsr4,
        FrameGen,
        CpuBoost,
        FanMode,
        /// <summary>Copy another game's preset into this one.</summary>
        CopyFrom,
        /// <summary>Copy this preset to another game.</summary>
        CopyTo,
        /// <summary>Every row back to "Use normal".</summary>
        Reset,
    }

    /// <summary>
    /// What this device can be set to now, for the values a preset holds: the display modes it lists (width, height,
    /// refresh rate; null when they couldn't be read, and then the display values are kept as they are), whether the
    /// graphics driver has RSR, FSR 4 and AFMF, whether CPU boost can be set, and the fan mode ids it has (null: none).
    /// </summary>
    internal sealed record PresetChoices(
        IReadOnlyList<(int W, int H, int Hz)>? Modes,
        bool Rsr,
        bool Fsr4,
        bool FrameGen,
        bool CpuBoost,
        IReadOnlyList<string>? FanModes);

    /// <summary>
    /// A preset's power on one power source as it applies: the way, the limit (W) for Manual, Dynamic's saved target (0:
    /// never chosen), Battery life's play time (minutes, 0: none) and whether it follows the normal settings.
    /// </summary>
    internal readonly record struct PowerView(PowerWay Way, int Watts, int Fps, int PlayMinutes, bool Normal);

    /// <summary>What one part of a preset's summary line names (GamePresetText words it).</summary>
    internal enum SummaryKind { Power, FrameLimit, Resolution, RefreshRate, Rsr, Fsr4, FrameGen, CpuBoost, FanMode }

    /// <summary>
    /// One part of a preset's summary line: the power on a source (<see cref="Power"/>, <see cref="Plugged"/>), a frame
    /// rate limit or refresh rate (<see cref="Number"/>), a resolution (<see cref="Number"/> × <see cref="Second"/>), a
    /// switch (<see cref="On"/>) or a fan mode id (<see cref="Id"/>).
    /// </summary>
    internal readonly record struct SummaryPart(SummaryKind Kind, bool Plugged = false, PowerView Power = default,
        int Number = 0, int Second = 0, bool On = false, string? Id = null);

    /// <summary>
    /// Game preset's rules for editing a preset from Home (≡ Options → Game preset), with no hardware or settings file
    /// behind them (GamePresets does the reading, writing and saving): the first change turns a preset on, "Use normal"
    /// per row, the power rows following the normal way and target, Battery life's play time, copying and resetting,
    /// values the device no longer has falling back to the normal ones, the values the editor steps through, and the
    /// parts of the summary line. Linked into the tests.
    /// </summary>
    internal static class GamePresetEdits
    {
        // ── The first change ────────────────────────────────────────

        /// <summary>
        /// The preset a change from Home goes into: the game's own, turned on first when it wasn't (the saved one as it
        /// was, or a new one from <paramref name="start"/>: a copy of the normal settings, GamePresetRules.StartFrom).
        /// The second value says whether it was turned on by this, so the player can be told.
        /// </summary>
        public static (GamePreset Preset, bool TurnedOn) ForChange(GamePreset? saved, Func<GamePreset> start)
        {
            bool wasOn = saved?.On == true;
            var (preset, _) = GamePresetRules.TurnOn(saved, start);
            return (preset, !wasOn);
        }

        // ── Use normal ──────────────────────────────────────────────

        /// <summary>The rows "Use normal" applies to, in the editor's order.</summary>
        public static readonly PresetRow[] ValueRows =
        {
            PresetRow.Battery, PresetRow.Plugged, PresetRow.FrameLimit, PresetRow.Resolution, PresetRow.RefreshRate, PresetRow.Rsr,
            PresetRow.RsrSharpness, PresetRow.Fsr4, PresetRow.FrameGen, PresetRow.CpuBoost, PresetRow.FanMode,
        };

        /// <summary>
        /// The row follows the normal setting: a power row by its flag, a frame rate limit or a value the preset doesn't
        /// hold (null). A row that isn't a setting (the switch, copy, reset) never does.
        /// </summary>
        public static bool Follows(GamePreset p, PresetRow row) => row switch
        {
            PresetRow.Battery => p.NormalPowerBattery,
            PresetRow.Plugged => p.NormalPowerPlugged,
            PresetRow.FrameLimit => p.FrameLimit == null,
            PresetRow.Resolution => p.Values.Width == null || p.Values.Height == null,
            PresetRow.RefreshRate => p.Values.RefreshRate == null,
            PresetRow.Rsr => p.Values.Rsr == null,
            PresetRow.RsrSharpness => p.Values.RsrSharpness == null,
            PresetRow.Fsr4 => p.Values.Fsr4 == null,
            PresetRow.FrameGen => p.Values.FrameGen == null,
            PresetRow.CpuBoost => p.Values.CpuBoost == null,
            PresetRow.FanMode => p.Values.FanMode == null,
            _ => false,
        };

        /// <summary>
        /// The row follows the normal setting from now on (Y). A power row: its flag, the limit -1 (the normal limit), and
        /// the normal way and target are copied in by <see cref="FollowNormalPower"/>. Others: the value dropped.
        /// </summary>
        public static void UseNormal(GamePreset p, PresetRow row)
        {
            var v = p.Values;
            switch (row)
            {
                case PresetRow.Battery: p.NormalPowerBattery = true; p.WattsBattery = -1; break;
                case PresetRow.Plugged: p.NormalPowerPlugged = true; p.WattsPlugged = -1; break;
                case PresetRow.FrameLimit: p.FrameLimit = null; break;
                case PresetRow.Resolution: v.Width = null; v.Height = null; break;
                case PresetRow.RefreshRate: v.RefreshRate = null; break;
                case PresetRow.Rsr: v.Rsr = null; break;
                case PresetRow.RsrSharpness: v.RsrSharpness = null; break;
                case PresetRow.Fsr4: v.Fsr4 = null; break;
                case PresetRow.FrameGen: v.FrameGen = null; break;
                case PresetRow.CpuBoost: v.CpuBoost = null; break;
                case PresetRow.FanMode: v.FanMode = null; break;
            }
        }

        /// <summary>
        /// A power row gets a value of its own (a way, target, limit or play time chosen for the game): it stops following
        /// the normal settings, keeping what it followed (the way and target copied in, the normal limit
        /// <paramref name="normalWatts"/>), so only the change made differs. A row with its own values is left as it is.
        /// </summary>
        public static void OwnPower(GamePreset p, bool plugged, int normalWatts)
        {
            if (plugged ? !p.NormalPowerPlugged : !p.NormalPowerBattery) return;
            if (plugged) { p.NormalPowerPlugged = false; p.WattsPlugged = normalWatts; }
            else { p.NormalPowerBattery = false; p.WattsBattery = normalWatts; }
        }

        /// <summary>
        /// The normal way and Dynamic target copied into a preset's power rows that follow them (and the limit -1), so that
        /// what reads the preset's fields (DynamicPowerControl) reads the normal ones. True when something changed.
        /// </summary>
        public static bool FollowNormalPower(GamePreset p, string? wayBattery, string? wayPlugged, int fpsBattery, int fpsPlugged)
        {
            bool changed = false;
            if (p.NormalPowerBattery && (p.WayBattery != wayBattery || p.DynamicFpsBattery != fpsBattery || p.WattsBattery != -1))
            {
                p.WayBattery = wayBattery;
                p.DynamicFpsBattery = fpsBattery;
                p.WattsBattery = -1;
                changed = true;
            }
            if (p.NormalPowerPlugged && (p.WayPlugged != wayPlugged || p.DynamicFpsPlugged != fpsPlugged || p.WattsPlugged != -1))
            {
                p.WayPlugged = wayPlugged;
                p.DynamicFpsPlugged = fpsPlugged;
                p.WattsPlugged = -1;
                changed = true;
            }
            return changed;
        }

        /// <summary>Every row back to "Use normal" (Reset to normal settings), the play time with them. On or off stays as it is.</summary>
        public static void Reset(GamePreset p)
        {
            foreach (var row in ValueRows) UseNormal(p, row);
            p.PlayMinutes = 0;
        }

        /// <summary>A copy of <paramref name="source"/> for another game (Copy another game's preset / Copy to another game): on, its own values.</summary>
        public static GamePreset CopyOf(GamePreset source) => new()
        {
            On = true,
            WattsBattery = source.WattsBattery,
            WattsPlugged = source.WattsPlugged,
            FrameLimit = source.FrameLimit,
            WayBattery = source.WayBattery,
            WayPlugged = source.WayPlugged,
            DynamicFpsBattery = source.DynamicFpsBattery,
            DynamicFpsPlugged = source.DynamicFpsPlugged,
            NormalPowerBattery = source.NormalPowerBattery,
            NormalPowerPlugged = source.NormalPowerPlugged,
            PlayMinutes = source.PlayMinutes,
            Values = (source.Values ?? new PresetValues()).Copy(),
        };

        // ── Power ───────────────────────────────────────────────────

        /// <summary>
        /// A preset's power on a source as it applies: the normal way, target and limit while the row follows them;
        /// otherwise its own (Battery life saved for plugged in, never offered there, is Manual; a limit of -1 is the normal
        /// one). <paramref name="normalWay"/>, <paramref name="normalFps"/> and <paramref name="normalWatts"/> are the
        /// normal settings' on that source.
        /// </summary>
        public static PowerView PowerOf(GamePreset p, bool plugged, string? normalWay, int normalFps, int normalWatts)
        {
            if (plugged ? p.NormalPowerPlugged : p.NormalPowerBattery)
                return new PowerView(Offered(PowerWays.Parse(normalWay), plugged), normalWatts, normalFps, 0, true);
            int watts = plugged ? p.WattsPlugged : p.WattsBattery;
            var way = Offered(PowerWays.Parse(plugged ? p.WayPlugged : p.WayBattery), plugged);
            return new PowerView(way, watts >= 0 ? watts : normalWatts, plugged ? p.DynamicFpsPlugged : p.DynamicFpsBattery,
                plugged ? 0 : p.PlayMinutes, false);
        }

        private static PowerWay Offered(PowerWay way, bool plugged) => plugged && way == PowerWay.BatteryLife ? PowerWay.Manual : way;

        /// <summary>
        /// The highest Dynamic target the preset's own settings allow (DynamicTarget.Highest): its own frame rate limit or
        /// else the normal one (<paramref name="defaultLimit"/>; null while none was chosen in Scarlett, when the driver's
        /// own <paramref name="driverLimit"/> is in force), else the refresh rate it plays at.
        /// </summary>
        public static int DynamicHighest(GamePreset p, int? defaultLimit, int driverLimit, int refreshHz) =>
            DynamicTarget.Highest(FrameRateLimits.Target(p.FrameLimit, defaultLimit) ?? driverLimit, refreshHz);

        // ── Battery life's play time ────────────────────────────────

        /// <summary>
        /// The play time a preset's Battery life can keep: 30 min to 10 h, in Battery life's own 15 min steps, starting at
        /// 3 h where none was chosen.
        /// </summary>
        public const int PlayTimeShortest = 30, PlayTimeLongest = 600, PlayTimeStep = 15, PlayTimeStart = 180;

        /// <summary>
        /// Left / Right on the play time: the next 15 min mark below / above, inside 30 min..10 h. None chosen yet (0):
        /// where it starts, 3 h.
        /// </summary>
        public static int StepPlayTime(int minutes, int dir)
        {
            if (minutes <= 0) return PlayTimeStart;
            int next = dir > 0 ? (minutes / PlayTimeStep + 1) * PlayTimeStep
                : dir < 0 ? ((minutes + PlayTimeStep - 1) / PlayTimeStep - 1) * PlayTimeStep
                : minutes;
            return Math.Clamp(next, PlayTimeShortest, PlayTimeLongest);
        }

        /// <summary>
        /// How long the battery should last from the moment the game is started (not woken from Quick Resume): its play
        /// time, when its preset is on, its way on battery is Battery life of its own and it has a play time, and
        /// Scarlett controls power here (<paramref name="control"/>). Null: the device's end time is left as it is.
        /// Kept inside 30 min..10 h; what can be reached at that moment is the caller's (DynamicPowerControl.SetBatteryLeft).
        /// </summary>
        public static TimeSpan? PlayTimeAtLaunch(GamePreset? preset, bool control) =>
            control && preset is { On: true, NormalPowerBattery: false, PlayMinutes: > 0 } p && PowerWays.Parse(p.WayBattery) == PowerWay.BatteryLife
                ? TimeSpan.FromMinutes(Math.Clamp(p.PlayMinutes, PlayTimeShortest, PlayTimeLongest))
                : null;

        // ── What the device has ─────────────────────────────────────

        /// <summary>
        /// A preset's values with what the device can't be set to now dropped (null: the normal value applies, and the
        /// editor shows the normal one): a resolution the display doesn't list, a refresh rate it doesn't list at the
        /// resolution that will be used (the preset's, else <paramref name="normal"/>'s), RSR / FSR 4 / AFMF the driver
        /// doesn't have, CPU boost that can't be set, a fan mode id the device doesn't have. Never throws; a copy.
        /// </summary>
        public static PresetValues Usable(PresetValues values, PresetChoices choices, PresetValues? normal = null)
        {
            var v = values.Copy();
            if (choices.Modes is { } modes)
            {
                if (v.Width is not int w || v.Height is not int h || !modes.Any(m => m.W == w && m.H == h))
                {
                    v.Width = null;
                    v.Height = null;
                }
                if (v.RefreshRate is int hz)
                {
                    int rw = v.Width ?? normal?.Width ?? 0, rh = v.Height ?? normal?.Height ?? 0;
                    bool listed = rw > 0 && rh > 0 ? modes.Any(m => m.W == rw && m.H == rh && m.Hz == hz) : modes.Any(m => m.Hz == hz);
                    if (!listed) v.RefreshRate = null;
                }
            }
            if (!choices.Rsr) { v.Rsr = null; v.RsrSharpness = null; }
            if (!choices.Fsr4) v.Fsr4 = null;
            if (!choices.FrameGen) v.FrameGen = null;
            if (!choices.CpuBoost) v.CpuBoost = null;
            if (v.FanMode != null && (choices.FanModes == null || !choices.FanModes.Contains(v.FanMode))) v.FanMode = null;
            return v;
        }

        /// <summary>
        /// The resolutions the editor steps through, smallest first: the display's (at least 800 wide) with the shape of
        /// the normal one (<paramref name="normalW"/> × <paramref name="normalH"/>, every shape when that is unknown), as
        /// the in-game menu lists them.
        /// </summary>
        public static List<(int W, int H)> Resolutions(IEnumerable<(int W, int H, int Hz)> modes, int normalW, int normalH)
        {
            double? shape = normalW > 0 && normalH > 0 ? (double)normalW / normalH : null;
            return modes.Where(m => m.W >= 800 && m.H > 0 && (shape == null || Math.Abs((double)m.W / m.H - shape.Value) < 0.02))
                .Select(m => (m.W, m.H)).Distinct().OrderBy(r => r.W).ThenBy(r => r.H).ToList();
        }

        /// <summary>The refresh rates the display lists at a resolution, lowest first (every one listed when the resolution is unknown).</summary>
        public static List<int> Rates(IEnumerable<(int W, int H, int Hz)> modes, int w, int h) =>
            modes.Where(m => m.Hz > 0 && (w <= 0 || h <= 0 || (m.W == w && m.H == h))).Select(m => m.Hz).Distinct().OrderBy(hz => hz).ToList();

        /// <summary>
        /// Left / Right through <paramref name="list"/> from <paramref name="current"/>, stopping at the ends. A current
        /// value not in the list steps to the nearest one on that side (the first or last when there is none). An empty
        /// list keeps the current value.
        /// </summary>
        public static T Stepped<T>(IReadOnlyList<T> list, T current, int dir) where T : IComparable<T>
        {
            if (list.Count == 0) return current;
            int at = -1;
            for (int i = 0; i < list.Count; i++)
                if (list[i].CompareTo(current) == 0) { at = i; break; }
            if (at >= 0) return list[Math.Clamp(at + Math.Sign(dir), 0, list.Count - 1)];
            if (dir > 0)
            {
                for (int i = 0; i < list.Count; i++)
                    if (list[i].CompareTo(current) > 0) return list[i];
                return list[^1];
            }
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i].CompareTo(current) < 0) return list[i];
            return list[0];
        }

        // ── Summary ─────────────────────────────────────────────────

        /// <summary>
        /// The parts of a preset's summary line, in order: the power on battery, then plugged in where it differs (only
        /// where Scarlett controls power, <paramref name="power"/>), then each value the preset holds that differs from the
        /// normal settings now (<paramref name="normal"/>, <paramref name="normalLimit"/>): frame rate limit, resolution,
        /// refresh rate, RSR, FSR 4, AFMF, CPU boost, fan mode. Values the device can't be set to are left out (pass
        /// <see cref="Usable"/>'s).
        /// </summary>
        public static List<SummaryPart> Summary(GamePreset p, PresetValues usable, PresetValues normal, int? normalLimit,
            PowerView battery, PowerView plugged, bool power)
        {
            var parts = new List<SummaryPart>();
            if (power)
            {
                parts.Add(new SummaryPart(SummaryKind.Power, Plugged: false, Power: battery));
                if (!SamePower(battery, plugged)) parts.Add(new SummaryPart(SummaryKind.Power, Plugged: true, Power: plugged));
            }
            if (p.FrameLimit is int limit && limit != (normalLimit ?? 0)) parts.Add(new SummaryPart(SummaryKind.FrameLimit, Number: limit));
            if (usable.Width is int w && usable.Height is int h && (w != normal.Width || h != normal.Height))
                parts.Add(new SummaryPart(SummaryKind.Resolution, Number: w, Second: h));
            if (usable.RefreshRate is int hz && hz != normal.RefreshRate) parts.Add(new SummaryPart(SummaryKind.RefreshRate, Number: hz));
            if (usable.Rsr is bool rsr && rsr != normal.Rsr) parts.Add(new SummaryPart(SummaryKind.Rsr, On: rsr));
            if (usable.Fsr4 is bool fsr4 && fsr4 != normal.Fsr4) parts.Add(new SummaryPart(SummaryKind.Fsr4, On: fsr4));
            if (usable.FrameGen is bool frameGen && frameGen != normal.FrameGen) parts.Add(new SummaryPart(SummaryKind.FrameGen, On: frameGen));
            if (usable.CpuBoost is bool boost && boost != normal.CpuBoost) parts.Add(new SummaryPart(SummaryKind.CpuBoost, On: boost));
            if (usable.FanMode is string fan && fan != normal.FanMode) parts.Add(new SummaryPart(SummaryKind.FanMode, Id: fan));
            return parts;
        }

        /// <summary>Two power sources would be described the same: the same way and, for it, the same value.</summary>
        public static bool SamePower(PowerView a, PowerView b) => a.Way == b.Way && a.Way switch
        {
            PowerWay.Manual => a.Watts == b.Watts,
            PowerWay.Dynamic => a.Fps == b.Fps,
            _ => a.PlayMinutes == b.PlayMinutes,
        };
    }
}
