using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Surfaces
{
    // Settings → Performance's normal settings under Scarlett's control: each power source's way (Manual, Dynamic,
    // Battery life) and its value, as a game preset's editor shows them, and the normal frame rate limit. Each change
    // goes through the same command as Command Center over Home (scope "default", CommandCenterBridge), so presets that
    // follow the normal power take it (GamePresets.NormalPowerChanged).
    internal sealed partial class PerformanceSettingsRows
    {
        private static string Src(PowerSource source) => source == PowerSource.Plugged ? "plugged" : "battery";

        /// <summary>
        /// A power source's normal power: its ways as chips (Battery life on battery only), the current one lit; the value
        /// of that way at the right, stepped with ←/→ (A first, as every stepper in Settings): Manual's watts, Dynamic's
        /// frame rate target, Battery life's time left. X switches the way, as on the Command Center tile.
        /// </summary>
        private PadRow NormalPowerRow(PowerSource source)
        {
            bool battery = source == PowerSource.Battery;
            var ways = GamePresetEditor.Ways(battery ? PresetRow.Battery : PresetRow.Plugged).ToList();
            return new PadRow
            {
                Label = L10n.Get(battery ? "OnBattery" : "PluggedIn"),
                Glyph = battery ? "" : "",
                Detail = L10n.Get(battery ? "NormalPowerBatteryDetail" : "NormalPowerPluggedDetail"),
                Stepper = true,
                Chips = ways.Select(GamePresetText.WayName).ToList(),
                ChipLit = () => ways.IndexOf(DynamicPowerControl.Way(null, source)),
                Value = () => NormalPowerValue(source) + (PowerService.Source == source ? L10n.Get("NowSuffix") : ""),
                Adjust = dir => StepNormalPower(source, dir),
                XLabel = () => L10n.Get("GamePresetWay"),
                XAction = () => SwitchNormalWay(source),
            };
        }

        /// <summary>The value of the normal way on a source: "25 W", "60 fps", or Battery life's time left ("2 h 15 min", "–" with none ahead).</summary>
        private static string NormalPowerValue(PowerSource source)
        {
            switch (DynamicPowerControl.Way(null, source))
            {
                case PowerWay.Dynamic:
                    return L10n.Format("PowerWayFps0", DynamicPowerControl.FpsTarget(null, source));
                case PowerWay.BatteryLife:
                {
                    var now = DateTime.UtcNow;
                    return SettingsStore.Data.BatteryLifeUntilUtc is DateTime until && until > now
                        ? GamePresetText.PlayTime((int)Math.Round((until - now).TotalMinutes))
                        : "–";
                }
                default:
                    return PowerService.Describe(PowerService.DefaultWatts(source));
            }
        }

        /// <summary>
        /// ←/→ on a normal power row, by its way: Manual's watts (as before the ways), Dynamic's target in 5 fps steps up to
        /// what the frame rate limit and the screen allow, Battery life's time left in 15 min steps inside what the battery
        /// can give now. Nothing at an end (the row knocks).
        /// </summary>
        private void StepNormalPower(PowerSource source, int dir)
        {
            bool battery = source == PowerSource.Battery;
            switch (DynamicPowerControl.Way(null, source))
            {
                case PowerWay.Dynamic:
                {
                    var state = DynamicPowerControl.State(null, source);
                    int fps = (int?)state?["fps"] ?? DynamicPowerControl.FpsTarget(null, source);
                    int highest = (int?)state?["fpsMax"] ?? fps;
                    if (PerformanceSettingsPlan.StepTarget(fps, highest, dir) is not int next) return;
                    if (Report(CommandCenterBridge.Run(new JsonObject { ["t"] = "dynFps", ["scope"] = "default", ["src"] = Src(source), ["fps"] = next }))) return;
                    HostEvents.SettingChanged(battery ? nameof(ScarlettSettingsData.DefaultDynamicFpsBattery) : nameof(ScarlettSettingsData.DefaultDynamicFpsPlugged));
                    break;
                }
                case PowerWay.BatteryLife:
                {
                    var state = DynamicPowerControl.State(null, source);
                    if (PerformanceSettingsPlan.StepBatteryLeft((int?)state?["left"] ?? 0, (int?)state?["leftMin"], (int?)state?["leftMax"], dir) is not int minutes) return;
                    if (Report(CommandCenterBridge.Run(new JsonObject { ["t"] = "batteryLeft", ["min"] = minutes }))) return;
                    HostEvents.SettingChanged(nameof(ScarlettSettingsData.BatteryLifeUntilUtc));
                    break;
                }
                default:
                    // SetDefaultWatts saves the limit; Home, whose hero shows it, follows the change (setting.changed).
                    PowerService.SetDefaultWatts(source, PowerService.Step(PowerService.DefaultWatts(source), dir));
                    GamePresets.NormalPowerChanged();
                    HostEvents.SettingChanged(battery ? nameof(ScarlettSettingsData.DefaultWattsBattery) : nameof(ScarlettSettingsData.DefaultWattsPlugged));
                    break;
            }
        }

        /// <summary>
        /// X on a normal power row: the next way, Manual → Dynamic → Battery life → Manual (PowerWays.Next: Dynamic only
        /// with the frame counter set up, Battery life on battery only). With nothing to switch to, or refused, why as an
        /// error. The command makes presets that follow the normal power take the new way.
        /// </summary>
        private void SwitchNormalWay(PowerSource source)
        {
            var now = DynamicPowerControl.Way(null, source);
            var next = PowerWays.Next(now, source == PowerSource.Battery, GamePresets.DynamicOffered());
            if (next == now)
            {
                Host.ShowToast(L10n.Get("PowerWayNeedsFrameCounter"), NoticeKind.Error);
                return;
            }
            if (Report(CommandCenterBridge.Run(new JsonObject { ["t"] = "way", ["scope"] = "default", ["src"] = Src(source), ["way"] = PowerWays.Id(next) }))) return;
            HostEvents.SettingChanged(source == PowerSource.Battery ? nameof(ScarlettSettingsData.DefaultPowerWayBattery) : nameof(ScarlettSettingsData.DefaultPowerWayPlugged));
        }

        /// <summary>A command's error as a toast: true when there was one.</summary>
        private bool Report(string? error)
        {
            if (error == null) return false;
            Host.ShowToast(error, NoticeKind.Error);
            return true;
        }

        /// <summary>
        /// The normal frame rate limit (FrameLimit's default, Off included), stepped with ←/→ through the steps the in-game
        /// menu offers, as Command Center over Home sets it. Only where presets are in force and the driver has a limit
        /// (as in a preset's editor); null otherwise.
        /// </summary>
        private PadRow? NormalFrameLimitRow()
        {
            if (DeviceProfile.IsLivingRoom || !GamePresets.InForceHere || !AmdGraphics.Read().FrameLimit.Supported) return null;
            static int Current() => FrameLimit.Default(AmdGraphics.Read().FrameLimit);
            return new PadRow
            {
                Label = L10n.Get("FrameRateLimit"), Glyph = "",
                Detail = L10n.Get("NormalFrameLimitDetail"),
                Stepper = true,
                Value = () => Current() is var fps && fps > 0 ? L10n.Format("PowerWayFps0", fps) : L10n.Get("Off"),
                Adjust = dir =>
                {
                    var driver = AmdGraphics.Read().FrameLimit;
                    if (!driver.Supported) return;
                    int current = FrameLimit.Default(driver);
                    int hz;
                    try { hz = CommandCenterBridge.SavedDisplayMode().Hz; }
                    catch { hz = 0; }
                    int next = GamePresetEdits.Stepped(FrameRateLimits.Steps(driver.Min, driver.Max, hz, current), current, dir);
                    if (next == current) return;
                    var cmd = new JsonObject { ["t"] = "gfx", ["what"] = "frtc", ["on"] = next > 0, ["scope"] = "default" };
                    if (next > 0) cmd["fps"] = next;
                    if (Report(CommandCenterBridge.Run(cmd))) return;
                    HostEvents.SettingChanged(nameof(ScarlettSettingsData.DefaultFrameLimit));
                },
            };
        }
    }
}
