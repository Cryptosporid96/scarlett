using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Drivers
{
    /// <summary>A device on this handheld and the driver it has (Win32_PnPSignedDriver and Win32_PnPEntity).</summary>
    /// <param name="Class">Its device class in capitals ("DISPLAY", "NET").</param>
    /// <param name="HardwareIds">Its hardware IDs, then its compatible IDs, most specific first.</param>
    /// <param name="InfName">Its driver package in the driver store ("oem42.inf"), for the copy kept before an update.</param>
    internal sealed record InstalledDevice(string InstanceId, string Name, string Class, string? Version, IReadOnlyList<string> HardwareIds, string? InfName = null)
    {
        public Version? ParsedVersion => DriverVersion.Parse(Version);
    }

    /// <summary>A driver newer than the one a device here has.</summary>
    internal sealed record DriverOffer(DriverPackage Package, InstalledDevice Device)
    {
        public string Key => Package.Key;
    }

    /// <summary>Why a driver can't be installed right now; <see cref="None"/> when it can.</summary>
    internal enum DriverInstallBlock { None, GameRunning, GameFrozen, OnBattery, BatteryLow, Downloading, Busy }

    /// <summary>
    /// Which offered drivers are for this handheld and newer than what it has. Agreed with the user (2026-12-12): only
    /// drivers for devices that are present, only newer than the installed one, the maker's catalog first and Windows
    /// Update for the rest, one row per device; never AMD's own packages or another maker's.
    /// </summary>
    internal static class DriverMatching
    {
        /// <summary>The lowest battery charge an install starts at (and only on the charger).</summary>
        internal const int MinBatteryPercent = 30;

        /// <summary>
        /// Each package matched to the device it is for, when that device's driver is older. ASUS and Windows Update
        /// packages name hardware IDs; Lenovo's are matched by <see cref="LenovoCatalog.Rules"/>.
        /// </summary>
        internal static IReadOnlyList<DriverOffer> Match(IEnumerable<DriverPackage> packages, IReadOnlyList<InstalledDevice> devices)
        {
            var offers = new List<DriverOffer>();
            foreach (var package in packages)
            {
                Version? offered = DriverVersion.Parse(package.Version, LenovoCatalog.RuleFor(package)?.VersionLabel);
                if (offered == null && package.Source != DriverSource.WindowsUpdate) continue;
                var device = DeviceFor(package, devices);
                if (device == null) continue;
                if (offered != null && device.ParsedVersion is { } installed)
                {
                    if (!DriverVersion.IsNewer(offered, installed)) continue;
                    // Lenovo's version is the package's, matched by title: a different numbering (a MediaTek package
                    // numbered 26.x for a driver Windows reports as 3.x) would be offered forever, so the numbers must
                    // belong to the same series.
                    if (package.Source == DriverSource.Lenovo && offered.Major - installed.Major is not (0 or 1)) continue;
                }
                // No way to tell it is newer: a maker's driver isn't offered; Windows Update only offers what it ranks better.
                else if (package.Source != DriverSource.WindowsUpdate) continue;
                offers.Add(new DriverOffer(package, device));
            }
            return OnePerDevice(offers);
        }

        /// <summary>The device a package is for: by hardware ID, or for Lenovo by its rule.</summary>
        internal static InstalledDevice? DeviceFor(DriverPackage package, IReadOnlyList<InstalledDevice> devices)
        {
            if (LenovoCatalog.RuleFor(package) is { } rule)
                return devices.FirstOrDefault(d => d.Class.Equals(rule.DeviceClass, StringComparison.OrdinalIgnoreCase)
                    && d.HardwareIds.Any(h => h.StartsWith(rule.HardwarePrefix, StringComparison.OrdinalIgnoreCase))
                    && (rule.NameWord == null || d.Name.Contains(rule.NameWord, StringComparison.OrdinalIgnoreCase)));
            if (package.HardwareIds.Count == 0) return null;
            var wanted = new HashSet<string>(package.HardwareIds.Select(h => h.Trim()), StringComparer.OrdinalIgnoreCase);
            return devices.FirstOrDefault(d => d.HardwareIds.Any(wanted.Contains));
        }

        /// <summary>
        /// One driver per device: when the maker and Windows Update both offer one, the newer; the maker's when they are
        /// the same version or can't be compared. Makers' first in the list, then Windows Update's, by kind.
        /// </summary>
        internal static IReadOnlyList<DriverOffer> OnePerDevice(IEnumerable<DriverOffer> offers) => offers
            .GroupBy(o => o.Device.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(o => Comparable(o)).ThenBy(o => o.Package.Source == DriverSource.WindowsUpdate ? 1 : 0).First())
            .OrderBy(o => o.Package.Source == DriverSource.WindowsUpdate ? 1 : 0)
            .ThenBy(o => o.Package.Kind)
            .ThenBy(o => o.Package.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        private static Version Comparable(DriverOffer o)
        {
            var v = DriverVersion.Parse(o.Package.Version, LenovoCatalog.RuleFor(o.Package)?.VersionLabel) ?? new Version(0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        }

        /// <summary>
        /// Why a driver can't be installed now. Agreed: never while a game runs or one is frozen in Quick Resume (a
        /// graphics driver install resets the display), only on the charger with at least <see cref="MinBatteryPercent"/>%
        /// (a handheld without a battery reading counts as charged), and not while Scarlett downloads a game.
        /// </summary>
        internal static DriverInstallBlock Block(bool gameRunning, bool gameFrozen, bool pluggedIn, int? batteryPercent, bool downloading, bool busy)
        {
            if (busy) return DriverInstallBlock.Busy;
            if (gameRunning) return DriverInstallBlock.GameRunning;
            if (gameFrozen) return DriverInstallBlock.GameFrozen;
            if (!pluggedIn) return DriverInstallBlock.OnBattery;
            if (batteryPercent is int p && p < MinBatteryPercent) return DriverInstallBlock.BatteryLow;
            if (downloading) return DriverInstallBlock.Downloading;
            return DriverInstallBlock.None;
        }

        /// <summary>
        /// A Windows Update driver's version from its title ("Advanced Micro Devices, Inc. - Display - 32.0.23033.5002"):
        /// the last " - " part when it is a version; null otherwise.
        /// </summary>
        internal static string? WindowsUpdateVersion(string title)
        {
            int at = title.LastIndexOf(" - ", StringComparison.Ordinal);
            if (at < 0) return null;
            string tail = title.Substring(at + 3).Trim();
            return DriverVersion.Parse(tail) != null && tail.All(c => char.IsDigit(c) || c == '.') ? tail : null;
        }

        /// <summary>The kind of a Windows Update driver by its device class; Firmware (a BIOS or capsule) is left out (null).</summary>
        internal static DriverKind? WindowsUpdateKind(string driverClass) => driverClass.Trim().ToUpperInvariant() switch
        {
            "FIRMWARE" => null,
            "DISPLAY" => DriverKind.Graphics,
            "SYSTEM" => DriverKind.Chipset,
            "NET" => DriverKind.Network,
            "BLUETOOTH" => DriverKind.Bluetooth,
            "MEDIA" or "AUDIOENDPOINT" or "AUDIOPROCESSINGOBJECT" => DriverKind.Audio,
            _ => DriverKind.Other,
        };
    }
}
