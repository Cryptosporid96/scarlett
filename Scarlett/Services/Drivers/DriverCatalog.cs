using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Drivers
{
    /// <summary>Where a driver comes from.</summary>
    internal enum DriverSource { Asus, Lenovo, WindowsUpdate }

    /// <summary>
    /// What a driver is for. The makers' catalogs are only read for the kinds the user agreed to (graphics, chipset,
    /// Wi-Fi, Bluetooth, audio); Windows Update offers the rest as <see cref="Other"/>.
    /// </summary>
    internal enum DriverKind { Graphics, Chipset, Network, Bluetooth, Audio, Other }

    /// <summary>
    /// A driver one of the sources offers, before it is matched to a device on this handheld.
    /// </summary>
    /// <param name="Url">The installer (makers only): always https on the maker's own download host.</param>
    /// <param name="Sha256">The installer's SHA-256 as the maker's catalog gives it, 64 hex digits upper case (makers only).</param>
    /// <param name="Arguments">What makes the installer run without asking (makers only): checked to hold only switches.</param>
    /// <param name="HardwareIds">The devices it is for (ASUS and Windows Update); empty for Lenovo, whose catalog has none
    /// (<see cref="LenovoCatalog"/> matches by kind instead).</param>
    /// <param name="UpdateId">Windows Update's ID for the update.</param>
    /// <param name="Page">The maker's page for it, for a link.</param>
    internal sealed record DriverPackage(
        DriverSource Source, DriverKind Kind, string Title, string Version, DateTime? Released,
        string? Url, string? Sha256, long? Size, string Arguments, bool NeedsRestart,
        IReadOnlyList<string> HardwareIds, string? UpdateId = null, string? Page = null)
    {
        /// <summary>The same driver from the same source is announced once (the toast) whatever else changes.</summary>
        public string Key => $"{Source}|{Title}|{Version}";
    }

    /// <summary>A BIOS newer than the one installed: listed with a link to the maker's page, never installed by Scarlett.</summary>
    internal sealed record BiosOffer(DriverSource Source, string Installed, string Version, DateTime? Released, string Page);

    /// <summary>Driver version numbers as the catalogs and Windows write them ("V32.0.32029.2010", "AMD_32.0.23033.5002").</summary>
    internal static class DriverVersion
    {
        private static readonly Regex Number = new(@"\d+(?:\.\d+){1,3}", RegexOptions.CultureInvariant);

        /// <summary>The first dotted number in <paramref name="text"/>, after <paramref name="label"/>_ when one is given
        /// ("PSP" in "AMD_8.07.16.2041_I2C_1.2.0.130_PSP_5.46.0.0" is 5.46.0.0); null when there is none.</summary>
        internal static Version? Parse(string? text, string? label = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (label != null)
            {
                int at = text.IndexOf(label + "_", StringComparison.OrdinalIgnoreCase);
                if (at < 0) return null;
                text = text.Substring(at + label.Length + 1);
            }
            var m = Number.Match(text);
            if (!m.Success) return null;
            var parts = m.Value.Split('.').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : -1).ToArray();
            if (parts.Any(p => p < 0)) return null;
            return parts.Length switch
            {
                2 => new Version(parts[0], parts[1]),
                3 => new Version(parts[0], parts[1], parts[2]),
                _ => new Version(parts[0], parts[1], parts[2], parts[3]),
            };
        }

        /// <summary>
        /// Whether <paramref name="offered"/> is newer than <paramref name="installed"/>. Missing parts count as 0, so
        /// 32.0.23033 and 32.0.23033.0 are the same version.
        /// </summary>
        internal static bool IsNewer(Version offered, Version installed) => Full(offered) > Full(installed);

        private static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    /// <summary>Checks shared by both makers' catalogs: only files on the maker's own host, with a hash, run by switches.</summary>
    internal static class CatalogRules
    {
        private static readonly Regex Hex64 = new("^[0-9A-Fa-f]{64}$", RegexOptions.CultureInvariant);
        // Switches only: no quotes, no command separators, nothing PowerShell or cmd would read as more than an argument.
        private static readonly Regex Switches = new(@"^[A-Za-z0-9 /_\-=:.]{0,200}$", RegexOptions.CultureInvariant);

        /// <summary>The installer's address when it is an https .exe on <paramref name="host"/> itself; null otherwise.</summary>
        internal static Uri? InstallerUrl(string? url, string host)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort) return null;
            return uri.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? uri : null;
        }

        internal static string? Sha256(string? hex) => hex != null && Hex64.IsMatch(hex.Trim()) ? hex.Trim().ToUpperInvariant() : null;

        internal static bool SafeArguments(string arguments) => Switches.IsMatch(arguments);

        /// <summary>"828.92 MB" → bytes; null when it isn't a size.</summary>
        internal static long? Size(string? text)
        {
            if (text == null) return null;
            var m = Regex.Match(text.Trim(), @"^([\d.]+)\s*(KB|MB|GB|B)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return null;
            double unit = m.Groups[2].Value.ToUpperInvariant() switch { "KB" => 1024, "MB" => 1024 * 1024, "GB" => 1024d * 1024 * 1024, _ => 1 };
            return (long)(n * unit);
        }

        /// <summary>Of several files that are the same driver (the catalogs list older versions too), the newest.</summary>
        internal static IReadOnlyList<DriverPackage> NewestOnly(IEnumerable<DriverPackage> packages) => packages
            .GroupBy(p => (p.Kind, p.Title.ToUpperInvariant(), string.Join("|", p.HardwareIds.Select(h => h.ToUpperInvariant()).OrderBy(h => h, StringComparer.Ordinal))))
            .Select(g => g.OrderByDescending(p => DriverVersion.Parse(p.Version) ?? new Version(0, 0)).First())
            .ToList();
    }

    /// <summary>
    /// ASUS's support API, the one G-Helper reads (https://github.com/seerge/g-helper, app/Updates.cs): the drivers and
    /// BIOS for a model by its code ("RC73XA"). Undocumented, so anything unexpected in it is skipped, never guessed.
    /// Each file gives its hardware IDs, SHA-256, the switches that install it silently and whether it needs a restart.
    /// </summary>
    internal static class AsusCatalog
    {
        internal const string DownloadHost = "dlcdnets.asus.com";
        /// <summary>Where the BIOS row's link goes: ASUS's own download centre (Scarlett never installs a BIOS).</summary>
        internal const string SupportPage = "https://rog.asus.com/support/";

        internal static string DriversUrl(string model) =>
            $"https://rog.asus.com/support/webapi/product/GetPDDrivers?website=global&model={Uri.EscapeDataString(model)}&cpu={Uri.EscapeDataString(model)}&osid=52&systemCode=rog";

        internal static string BiosUrl(string model) =>
            $"https://rog.asus.com/support/webapi/product/GetPDBIOS?website=global&model={Uri.EscapeDataString(model)}&cpu={Uri.EscapeDataString(model)}&systemCode=rog";

        /// <summary>The kind of an ASUS category; null for the categories Scarlett leaves alone (utilities, card reader, BIOS…).</summary>
        internal static DriverKind? KindOf(string category) => category.Trim() switch
        {
            "Graphics" => DriverKind.Graphics,
            "Chipset" => DriverKind.Chipset,
            "Networking" => DriverKind.Network,
            "Bluetooth" => DriverKind.Bluetooth,
            "Audio" => DriverKind.Audio,
            _ => null,
        };

        /// <summary>The drivers in a GetPDDrivers answer that Scarlett could install, newest of each only.</summary>
        internal static IReadOnlyList<DriverPackage> Parse(string json)
        {
            var found = new List<DriverPackage>();
            using var doc = JsonDocument.Parse(json);
            foreach (var group in Groups(doc.RootElement))
            {
                if (KindOf(Text(group, "Name")) is not { } kind || !group.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array) continue;
                foreach (var file in files.EnumerateArray())
                    if (Read(file, kind) is { } package) found.Add(package);
            }
            return CatalogRules.NewestOnly(found);
        }

        private static DriverPackage? Read(JsonElement file, DriverKind kind)
        {
            if (Text(file, "IsRelease") != "1") return null;
            string version = Text(file, "Version").TrimStart('V', 'v');
            if (DriverVersion.Parse(version) == null) return null;
            string? url = file.TryGetProperty("DownloadUrl", out var urls) && urls.ValueKind == JsonValueKind.Object ? Text(urls, "Global") : null;
            if (CatalogRules.InstallerUrl(url, DownloadHost) is not { } installer) return null;
            if (CatalogRules.Sha256(Text(file, "sha256")) is not { } sha) return null;
            // "AMD_Graphic_DriverOnly_ROG_AMD_Z_V32.0.32029.2010_53087.exe%%/SUPPRESSMSGBOXES /VERYSILENT /NORESTART"
            string module = Text(file, "ExeModule");
            int split = module.IndexOf("%%", StringComparison.Ordinal);
            if (split < 0) return null;
            string arguments = module.Substring(split + 2).Trim();
            string exe = module.Substring(0, split).Trim();
            if (!CatalogRules.SafeArguments(arguments)) return null;
            // The module must be the file the address downloads, not something inside it (a zip's contents).
            if (!exe.Equals(Uri.UnescapeDataString(installer.Segments[^1]), StringComparison.OrdinalIgnoreCase)) return null;
            var ids = new List<string>();
            if (file.TryGetProperty("HardwareInfoList", out var hw) && hw.ValueKind == JsonValueKind.Array)
                foreach (var h in hw.EnumerateArray())
                    if (h.ValueKind == JsonValueKind.Object && Text(h, "hardwareid").Trim() is { Length: > 0 } id) ids.Add(id);
            if (ids.Count == 0) return null; // nothing to match it to a device with
            return new DriverPackage(DriverSource.Asus, kind, Text(file, "Title").Trim(), version, Date(Text(file, "ReleaseDate")),
                installer.AbsoluteUri, sha, CatalogRules.Size(Text(file, "FileSize")), arguments, Text(file, "Reboot") == "1", ids);
        }

        /// <summary>
        /// The newest "BIOS Update for Windows" in a GetPDBIOS answer, when it is newer than <paramref name="installedBios"/>
        /// (the BIOSVersion Windows reports, "RC73XA.319"); null otherwise.
        /// </summary>
        internal static BiosOffer? Bios(string json, string installedBios)
        {
            if (InstalledNumber(installedBios) is not int installed) return null;
            using var doc = JsonDocument.Parse(json);
            int best = -1; DateTime? released = null; string bestText = "";
            foreach (var group in Groups(doc.RootElement))
            {
                if (!Text(group, "Name").Trim().StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)) continue;
                if (!group.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array) continue;
                foreach (var file in files.EnumerateArray())
                {
                    if (!Text(file, "Title").Contains("BIOS", StringComparison.OrdinalIgnoreCase)) continue;
                    string v = Text(file, "Version").Trim().TrimStart('V', 'v');
                    if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > best)
                        (best, bestText, released) = (n, v, Date(Text(file, "ReleaseDate")));
                }
            }
            return best > installed ? new BiosOffer(DriverSource.Asus, installed.ToString(CultureInfo.InvariantCulture), bestText, released, SupportPage) : null;
        }

        /// <summary>"RC73XA.319" → 319 (the number after the last dot); null when there isn't one.</summary>
        internal static int? InstalledNumber(string bios)
        {
            var m = Regex.Match(bios.Trim(), @"\.(\d+)$", RegexOptions.CultureInvariant);
            return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
        }

        private static IEnumerable<JsonElement> Groups(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Result", out var result) || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty("Obj", out var obj) || obj.ValueKind != JsonValueKind.Array) yield break;
            foreach (var g in obj.EnumerateArray()) if (g.ValueKind == JsonValueKind.Object) yield return g;
        }

        private static DateTime? Date(string text) =>
            DateTime.TryParseExact(text.Trim(), "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;

        internal static string Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }

    /// <summary>
    /// Lenovo's support API (pcsupport.lenovo.com api/v4, as Lenovo Legion Toolkit and Winhanced read it): the downloads
    /// for a machine type ("83N0"). Undocumented. It gives a SHA-256 per file but no hardware IDs and no install switches,
    /// so each driver is matched to the device it is for by its title (<see cref="Rules"/>), and installed with Inno
    /// Setup's silent switches (Lenovo's consumer packages are Inno Setup; not checked on a real install).
    /// </summary>
    internal static class LenovoCatalog
    {
        internal const string DownloadHost = "download.lenovo.com";
        /// <summary>Inno Setup's switches: no window, no restart.</summary>
        internal const string SilentArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";

        internal static string DriversUrl(string machineType) =>
            $"https://pcsupport.lenovo.com/us/en/api/v4/downloads/drivers?productId={Uri.EscapeDataString(machineType)}";

        /// <summary>A download's page on Lenovo's site ("DS577405").</summary>
        internal static string Page(string docId) => $"https://pcsupport.lenovo.com/us/en/downloads/{Uri.EscapeDataString(docId)}";

        /// <summary>
        /// How a Lenovo driver is found on the device it is for, since the catalog names no hardware: the words in its title,
        /// the device class and hardware ID start of that device, an optional word in the device's name, and which number in
        /// the package's version to compare ("PSP" for the chipset package, whose own number belongs to no single driver).
        /// </summary>
        internal sealed record Rule(DriverKind Kind, string TitleWords, string DeviceClass, string HardwarePrefix, string? NameWord, string? VersionLabel);

        internal static IReadOnlyList<Rule> Rules { get; } = new Rule[]
        {
            new(DriverKind.Graphics, "VGA Driver", "DISPLAY", @"PCI\VEN_1002", null, null),
            new(DriverKind.Chipset, "Chipset Driver", "SYSTEM", @"PCI\VEN_1022", "PSP", "PSP"),
            new(DriverKind.Network, "WLAN Driver", "NET", @"PCI\VEN_14C3", null, "MTK"),
            new(DriverKind.Bluetooth, "Bluetooth Driver", "BLUETOOTH", @"USB\VID_0E8D", null, "MTK"),
            new(DriverKind.Audio, "Audio Driver", "MEDIA", @"HDAUDIO\FUNC_01&VEN_10EC", null, "RTK"),
        };

        internal static Rule? RuleFor(DriverPackage p) =>
            p.Source == DriverSource.Lenovo ? Rules.FirstOrDefault(r => r.Kind == p.Kind && p.Title.Contains(r.TitleWords, StringComparison.OrdinalIgnoreCase)) : null;

        /// <summary>The drivers in the answer that Scarlett could install, and the newest BIOS listed (null when none).</summary>
        internal static (IReadOnlyList<DriverPackage> Drivers, (string Version, DateTime? Released, string Page)? Bios) Parse(string json)
        {
            var found = new List<DriverPackage>();
            (string, DateTime?, string)? bios = null;
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object
                || !body.TryGetProperty("DownloadItems", out var items) || items.ValueKind != JsonValueKind.Array) return (found, null);
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !ForWindows11(item)) continue;
                string title = AsusCatalog.Text(item, "Title").Trim();
                // "AMD VGA Driver for Windows 11 (64-bit) - Legion Go 8ASP2, Legion Go 8AHP2" → "AMD VGA Driver"
                int forWindows = title.IndexOf(" for Windows", StringComparison.OrdinalIgnoreCase);
                if (forWindows > 0 && !title.StartsWith("BIOS Update", StringComparison.OrdinalIgnoreCase)) title = title.Substring(0, forWindows).Trim();
                string page = AsusCatalog.Text(item, "DocId") is { Length: > 0 } doc2 ? Page(doc2) : "";
                if (title.StartsWith("BIOS Update", StringComparison.OrdinalIgnoreCase))
                {
                    if (FirstFile(item, requireInstaller: false) is { } f && page.Length > 0) bios = (AsusCatalog.Text(f, "Version").Trim(), Date(f), page);
                    continue;
                }
                var rule = Rules.FirstOrDefault(r => title.Contains(r.TitleWords, StringComparison.OrdinalIgnoreCase));
                if (rule == null || FirstFile(item, requireInstaller: true) is not { } file) continue;
                string version = AsusCatalog.Text(file, "Version").Trim();
                if (DriverVersion.Parse(version, rule.VersionLabel) == null) continue;
                if (CatalogRules.InstallerUrl(AsusCatalog.Text(file, "URL"), DownloadHost) is not { } url) continue;
                if (CatalogRules.Sha256(AsusCatalog.Text(file, "SHA256")) is not { } sha) continue;
                found.Add(new DriverPackage(DriverSource.Lenovo, rule.Kind, title, version, Date(file), url.AbsoluteUri, sha,
                    CatalogRules.Size(AsusCatalog.Text(file, "Size")), SilentArguments, NeedsRestart: true, Array.Empty<string>(), Page: page));
            }
            return (CatalogRules.NewestOnly(found), bios);
        }

        /// <summary>
        /// A Lenovo BIOS newer than the installed one: both are named like "RRCN16WW" (four characters of family, a
        /// two-digit build, "WW"); only the same family is compared.
        /// </summary>
        internal static BiosOffer? Bios((string Version, DateTime? Released, string Page)? listed, string installedBios)
        {
            if (listed is not { } l) return null;
            var a = Regex.Match(installedBios.Trim(), "^([A-Z0-9]{4})(\\d{2})WW$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var b = Regex.Match(l.Version, "^([A-Z0-9]{4})(\\d{2})WW$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!a.Success || !b.Success || !a.Groups[1].Value.Equals(b.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) return null;
            return int.Parse(b.Groups[2].Value, CultureInfo.InvariantCulture) > int.Parse(a.Groups[2].Value, CultureInfo.InvariantCulture)
                ? new BiosOffer(DriverSource.Lenovo, installedBios.Trim(), l.Version, l.Released, l.Page) : null;
        }

        private static bool ForWindows11(JsonElement item)
        {
            if (!item.TryGetProperty("OperatingSystemKeys", out var keys) || keys.ValueKind != JsonValueKind.Array) return false;
            return keys.EnumerateArray().Any(k => k.ValueKind == JsonValueKind.String && (k.GetString() ?? "").Contains("Windows 11", StringComparison.OrdinalIgnoreCase));
        }

        private static JsonElement? FirstFile(JsonElement item, bool requireInstaller)
        {
            if (!item.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array) return null;
            foreach (var f in files.EnumerateArray())
                if (f.ValueKind == JsonValueKind.Object && (!requireInstaller || AsusCatalog.Text(f, "TypeString").Equals("EXE", StringComparison.OrdinalIgnoreCase)))
                    return f;
            return null;
        }

        private static DateTime? Date(JsonElement file) =>
            file.TryGetProperty("Date", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Unix", out var u) && u.TryGetInt64(out long ms)
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null;
    }
}
