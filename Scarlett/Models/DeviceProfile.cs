using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Linq;

namespace Scarlett.Models
{
    /// <summary>A device choice for presentation. Hardware capabilities always come from AllyModel.Current.</summary>
    internal sealed record DeviceProfile(string Id, string Name, string Detail, AllyModel? Ally = null, bool IsExperimental = false,
        string? NameKey = null, string? DetailKey = null)
    {
        internal const string DesktopId = "desktop";
        internal static bool IsLivingRoom => SettingsStore.Data.DeviceProfile == DesktopId;
        internal static readonly DeviceProfile OtherHandheld = new("handheld", "Another handheld", "Built-in screen and controls",
            NameKey: "AnotherHandheld", DetailKey: "BuiltInScreenAndControls");

        // The name and detail shown to people: a resource entry for Scarlett's own choices, the model's own name for hardware.
        // Read here rather than built into the fields, because Program reads IsLivingRoom before the app's resources exist.
        internal string LocalizedName => NameKey is { } key ? L10n.Get(key) : Name;
        internal string LocalizedDetail => DetailKey is { } key ? L10n.Get(key) : Detail;

        // Every model is offered, whether or not this PC is one: setup's list is where an unrecognized handheld is picked.
        // A Legion whose support is still experimental says so instead of a detail line; the Legion Go 2 has its own.
        private static readonly DeviceProfile[] LegionProfiles = LegionHandheld.All
            .Select(handheld => new DeviceProfile(handheld.Id, handheld.Name, handheld.IsExperimental ? "" : "OLED · Detachable controllers",
                IsExperimental: handheld.IsExperimental, DetailKey: handheld.IsExperimental ? null : "LegionGo2Detail")).ToArray();

        private static readonly DeviceProfile[] AllyProfiles = AllyModel.Models.Select(model => new DeviceProfile(
            model.BoardPrefix, model.Name,
            model.BoardPrefix switch
            {
                AllyModel.XboxAllyX20Board => "OLED · AMD Ryzen AI Z2 Extreme",
                "RC73X" => "Black · AMD Ryzen AI Z2 Extreme",
                "RC73Y" => "White · AMD Ryzen Z2 A",
                "RC72L" => "Black · AMD Ryzen Z1 Extreme",
                _ => "White · AMD Ryzen Z1 series",
            }, model, DetailKey: model.BoardPrefix switch
            {
                AllyModel.XboxAllyX20Board => "AllyDetailOledZ2Extreme",
                "RC73X" => "AllyDetailBlackZ2Extreme",
                "RC73Y" => "AllyDetailWhiteZ2A",
                "RC72L" => "AllyDetailBlackZ1Extreme",
                _ => "AllyDetailWhiteZ1Series",
            })).ToArray();

        internal static readonly DeviceProfile[] All =
            AllyProfiles.Concat(LegionProfiles).Concat(new[]
            {
                OtherHandheld,
                new DeviceProfile(DesktopId, "Living-room PC", "Full-screen on a TV with a controller",
                    NameKey: "LivingRoomPC", DetailKey: "FullScreenOnATVWithController"),
            }).ToArray();

        internal static DeviceProfile? Detected => Array.Find(AllyProfiles, profile => profile.Ally == AllyModel.Current)
            ?? Array.Find(LegionProfiles, profile => profile.Id == LegionHandheld.Current?.Id);
        internal static DeviceProfile Get(string? id) => Array.Find(All, profile => profile.Id == id) ?? Detected ?? OtherHandheld;
        internal string DisplayName => IsExperimental ? L10n.Format("ExperimentalDeviceName", Name) : LocalizedName;

        // Existing X20s could only select a different handheld profile before the X20 had its own.
        internal static bool UpgradeX20Selection(ScarlettSettingsData settings, AllyModel? detected)
        {
            // 0.1.7 saved the X20 as RC74XA; the profile id is now RC74X.
            if (settings.DeviceProfile == AllyModel.OldXboxAllyX20Board)
            {
                settings.DeviceProfile = AllyModel.XboxAllyX20Board;
                settings.X20DeviceProfileMigrated = true;
                return true;
            }
            if (settings.X20DeviceProfileMigrated || detected?.BoardPrefix != AllyModel.XboxAllyX20Board) return false;
            if (settings.DeviceProfile != DesktopId) settings.DeviceProfile = AllyModel.XboxAllyX20Board;
            settings.X20DeviceProfileMigrated = true;
            return true;
        }
    }
}
