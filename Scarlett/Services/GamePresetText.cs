using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// A game preset in words, for every screen that shows one (≡ Options' Game preset row and editor, the game page,
    /// Home's hero, Settings): the power on a source ("Dynamic 45 fps", "25 W", "Battery life 3 h 00 min"), Battery
    /// life's play time, and the whole preset on one line ("Dynamic 45 fps · 25 W plugged in · 144 Hz · FSR 4.1").
    /// Which parts the line has is GamePresetEdits.Summary's; this only words them. UI thread.
    /// </summary>
    internal static class GamePresetText
    {
        /// <summary>A play time or time left: "3 h 00 min", under an hour "45 min".</summary>
        public static string PlayTime(int minutes)
        {
            minutes = Math.Max(0, minutes);
            return minutes >= 60
                ? L10n.Format("PlaytimeHoursMinutes", minutes / 60, (minutes % 60).ToString("00"))
                : L10n.Format("PlaytimeMinutes", minutes);
        }

        /// <summary>A way's name: "Manual", "Dynamic", "Battery life".</summary>
        public static string WayName(PowerWay way) => way switch
        {
            PowerWay.Dynamic => L10n.Get("PowerWayDynamic"),
            PowerWay.BatteryLife => L10n.Get("PowerWayBatteryLife"),
            _ => L10n.Get("Manual"),
        };

        /// <summary>A limit by itself: "25 W", or what 0 stands for ("Not set").</summary>
        public static string Watts(int watts) => watts > 0 ? $"{watts} W" : PowerService.Describe(watts);

        /// <summary>
        /// The value of a way alone, as the editor's power rows show it at the right: the limit for Manual, the target for
        /// Dynamic ("45 fps"), the play time for Battery life (a power row following the normal settings has none of its
        /// own: the time the device's Battery life has left, or "–").
        /// </summary>
        public static string PowerValue(PowerView power, int fps) => power.Way switch
        {
            PowerWay.Dynamic => L10n.Format("PowerWayFps0", fps),
            PowerWay.BatteryLife => power.PlayMinutes > 0 ? PlayTime(power.PlayMinutes) : DeviceTimeLeft(),
            _ => Watts(power.Watts),
        };

        /// <summary>The power on a source on one line: "25 W", "Dynamic 45 fps", "Battery life 3 h 00 min".</summary>
        public static string Power(PowerView power, int fps) => power.Way == PowerWay.Manual
            ? Watts(power.Watts)
            : WayName(power.Way) + " " + PowerValue(power, fps);

        /// <summary>
        /// The game's power on a source on one line (its preset's, or the normal settings' with none). Dynamic's target
        /// as last seen (GamePresets.DynamicTargetSeen), as every line drawn is: it asks neither the display nor a driver.
        /// </summary>
        public static string Power(Game g, PowerSource source)
        {
            var power = GamePresets.PowerOf(g, source);
            return Power(power, power.Way == PowerWay.Dynamic ? GamePresets.DynamicTargetSeen(g, source) : 0);
        }

        /// <summary>
        /// The game's power on a source on one line, cheaply, for what is drawn on every move (Home's hero line and
        /// button, the game page's strip): asks neither the display nor a driver (GamePresets.DynamicTargetSeen).
        /// <paramref name="inForce"/>: the power put in force when it is in front (the normal settings' while its preset
        /// is off); otherwise its preset's, on or off.
        /// </summary>
        public static string PowerSeen(Game g, PowerSource source, bool inForce = false)
        {
            var power = inForce ? GamePresets.PowerInForce(g, source) : GamePresets.PowerOf(g, source);
            return Power(power, power.Way == PowerWay.Dynamic ? GamePresets.DynamicTargetSeen(g, source, inForce) : 0);
        }

        /// <summary>The time the device's Battery life has left now ("2 h 15 min"), or "–" with none ahead.</summary>
        private static string DeviceTimeLeft() =>
            SettingsStore.Data.BatteryLifeUntilUtc is DateTime until && until > DateTime.UtcNow
                ? PlayTime((int)Math.Round((until - DateTime.UtcNow).TotalMinutes))
                : "–";

        /// <summary>
        /// The game's preset on one line: the power on battery, plugged in where it differs, then what it holds that differs
        /// from the normal settings ("Dynamic 45 fps · 25 W plugged in · 144 Hz · FSR 4.1 on"). "Same as your normal
        /// settings" when nothing does. For its saved preset, on or off; for a game without one, the normal power. Never
        /// waits on a driver or the display (GamePresets.SeenForSummary, DynamicTargetSeen).
        /// </summary>
        public static string Summary(Game g)
        {
            // A game with no preset: the normal power alone. The normal settings and what the device has as last read
            // (never waiting on a driver); before the first read, the power and frame rate limit alone.
            var preset = GamePresets.Saved(g) ?? new GamePreset { NormalPowerBattery = true, NormalPowerPlugged = true, Values = new PresetValues() };
            var seen = GamePresets.SeenForSummary();
            var usable = seen is { } read ? GamePresets.Usable(preset, read.Choices, read.Normal) : preset.Values ?? new PresetValues();
            var normal = seen?.Normal ?? usable;
            bool power = PowerService.Supported && PowerService.ScarlettControl;
            int? normalLimit = SettingsStore.Data.DefaultFrameLimit;
            var parts = GamePresetEdits.Summary(preset, usable, normal, normalLimit,
                GamePresets.PowerOf(g, PowerSource.Battery), GamePresets.PowerOf(g, PowerSource.Plugged), power);
            var words = new List<string>();
            foreach (var part in parts)
            {
                string? text = part.Kind switch
                {
                    // Dynamic's target as last seen (DynamicTargetSeen): the exact one (DynamicTargetOf) asks Windows for
                    // the saved display mode, and a summary is drawn on every refresh of Settings → Performance's list,
                    // ≡ Options' row and Home's preset button.
                    SummaryKind.Power => part.Plugged
                        ? Power(part.Power, GamePresets.DynamicTargetSeen(g, PowerSource.Plugged)) + " " + L10n.Get("PluggedInLower")
                        : Power(part.Power, GamePresets.DynamicTargetSeen(g, PowerSource.Battery)),
                    SummaryKind.FrameLimit => part.Number > 0 ? L10n.Format("GamePresetFrameLimit0", part.Number) : L10n.Get("GamePresetNoFrameLimit"),
                    SummaryKind.Resolution => $"{part.Number}×{part.Second}",
                    SummaryKind.RefreshRate => $"{part.Number} Hz",
                    SummaryKind.Rsr => Switch("RSR", part.On),
                    SummaryKind.Fsr4 => Switch(L10n.Get("Fsr4Upscaling"), part.On),
                    SummaryKind.FrameGen => Switch("AFMF", part.On),
                    SummaryKind.CpuBoost => Switch(L10n.Get("CpuBoost"), part.On),
                    SummaryKind.FanMode => FanName(part.Id),
                    _ => null,
                };
                if (!string.IsNullOrEmpty(text)) words.Add(text);
            }
            return words.Count == 0 ? L10n.Get("GamePresetSameAsNormal") : string.Join(" · ", words);
        }

        /// <summary>
        /// ≡ Options' Game preset row: "On · Dynamic 45 fps · …" or "Off", or the app that has performance control while
        /// presets aren't in force here.
        /// </summary>
        public static string RowValue(Game g)
        {
            if (!GamePresets.InForceHere) return PowerService.OemSoftware;
            return GamePresets.IsOn(g) ? L10n.Format("GamePresetOn0", Summary(g)) : L10n.Get("Off");
        }

        /// <summary>A fan mode's name on this device, or null for an id it doesn't have.</summary>
        public static string? FanName(string? id) =>
            id != null && Handheld.Current.Thermal is { Available: true } thermal ? L10n.Get(thermal.KeyFor(id)) : null;

        private static string Switch(string name, bool on) => L10n.Format(on ? "GamePresetPartOn0" : "GamePresetPartOff0", name);
    }
}
