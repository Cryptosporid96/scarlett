using Microsoft.Win32;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>Reads each store's own install records. Every scanner is best effort: a failure skips that store.</summary>
    internal static partial class GameSources
    {
        public static List<Game> ScanAll()
        {
            var all = new List<Game>();
            foreach (var (name, scan) in new (string, Func<IEnumerable<Game>>)[]
                     { ("Steam", ScanSteam), ("Xbox", ScanXbox), ("Epic", ScanEpic), ("GOG", ScanGog) })
            {
                if (SettingsStore.Data.DisabledSources.Contains(name)) continue;
                try
                {
                    var found = scan().ToList();
                    DebugLogger.Log($"[Library] {name}: {found.Count} games");
                    all.AddRange(found);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Library] {name} scan failed: {ex.Message}");
                }
            }
            return all;
        }

        // ── Steam ───────────────────────────────────────────────────────────

        public static string? SteamPath()
        {
            var p = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string;
            if (string.IsNullOrEmpty(p)) return null;
            p = p.Replace('/', '\\');
            return Directory.Exists(p) ? p : null;
        }

        /// <summary>Every "steamapps" folder across all Steam library drives.</summary>
        public static List<string> SteamAppsFolders()
        {
            var result = new List<string>();
            var steam = SteamPath();
            if (steam == null) return result;
            result.Add(Path.Combine(steam, "steamapps"));
            var vdfPath = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                var root = VdfNode.Parse(File.ReadAllText(vdfPath)).Child("libraryfolders");
                foreach (var lib in root?.Children.Values ?? Enumerable.Empty<VdfNode>())
                {
                    var path = lib.Get("path");
                    if (string.IsNullOrEmpty(path)) continue;
                    var apps = Path.Combine(path.Replace("\\\\", "\\"), "steamapps");
                    if (Directory.Exists(apps) && !result.Contains(apps, StringComparer.OrdinalIgnoreCase))
                        result.Add(apps);
                }
            }
            return result;
        }

        // Tools and runtimes that Steam installs alongside games.
        private static readonly HashSet<string> SteamToolIds = new()
        {
            "228980", "1070560", "1391110", "1628350", "1493710", "2180100", "961940", "1826330", "250820", "1887720", "2805730", "3658110",
        };

        private static IEnumerable<Game> ScanSteam()
        {
            var steam = SteamPath();
            if (steam == null) yield break;
            var cache = Path.Combine(steam, "appcache", "librarycache");
            var info = SteamAppInfo.All(steam);

            foreach (var appsDir in SteamAppsFolders())
            {
                foreach (var acf in Directory.EnumerateFiles(appsDir, "appmanifest_*.acf"))
                {
                    VdfNode? st;
                    try { st = VdfNode.Parse(File.ReadAllText(acf)).Child("AppState"); }
                    catch { continue; }
                    if (st == null) continue;

                    var id = st.Get("appid");
                    var name = st.Get("name");
                    if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) continue;
                    if (SteamToolIds.Contains(id) || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)) continue;
                    // Steam's type for the app: software goes to Apps; tools, DLC and the rest aren't listed.
                    var kind = info.GetValueOrDefault(id);
                    if (kind is { IsGame: false, IsSoftware: false }) continue;
                    // StateFlags bit 4 = fully installed
                    if (!int.TryParse(st.Get("StateFlags"), out var flags) || (flags & 4) == 0) continue;

                    var installDir = Path.Combine(appsDir, "common", st.Get("installdir") ?? "");
                    long.TryParse(st.Get("LastPlayed"), out var lastPlayed);
                    var artDir = Path.Combine(cache, id);

                    yield return new Game
                    {
                        Key = "steam:" + id,
                        Source = GameSource.Steam,
                        IsApp = kind?.IsSoftware == true,
                        SourceId = id,
                        Name = Clean(name),
                        InstallDir = installDir,
                        LaunchKind = LaunchKind.Uri,
                        LaunchTarget = "steam://rungameid/" + id,
                        LastPlayed = lastPlayed,
                        Added = Directory.Exists(installDir) ? ToUnix(Directory.GetCreationTimeUtc(installDir)) : 0,
                        LocalCover = FindArt(artDir, "library_600x900", ".jpg") ?? FindArt(artDir, "library_capsule", ".jpg"),
                        LocalLandscape = FindArt(artDir, "header", ".jpg") ?? FindArt(artDir, "library_header", ".jpg"),
                        LocalHero = FindArt(artDir, "library_hero", ".jpg"),
                        LocalLogo = FindArt(artDir, "logo", ".png"),
                    };
                }
            }
        }

        /// <summary>Steam stores art either directly in the app folder or in hashed subfolders.</summary>
        /// <remarks>
        /// Newer games also name the art after the language the Steam client downloaded it in ("logo_schinese.png",
        /// "library_capsule_schinese.jpg" next to "library_hero.jpg"), which is what the client shows itself, so that
        /// file comes first and the plain name second. Anything is better than nothing for the last case: no other
        /// source has art for these games, so a missing file means the name is shown instead.
        /// </remarks>
        private static string? FindArt(string dir, string stem, string extension)
        {
            if (!Directory.Exists(dir)) return null;
            if (GameDisplayName.ArtCode() is string language
                && Find(dir, $"{stem}_{language}{extension}") is string translated) return translated;
            if (Find(dir, $"{stem}{extension}") is string plain) return plain;
            // The client picks its language on its own, so ours may have no file at all.
            return Directory.EnumerateFiles(dir, $"{stem}_*{extension}", SearchOption.AllDirectories)
                .FirstOrDefault(file => !Path.GetFileNameWithoutExtension(file).EndsWith("_blur", StringComparison.OrdinalIgnoreCase));
        }

        private static string? Find(string dir, string name)
        {
            var direct = Path.Combine(dir, name);
            if (File.Exists(direct)) return direct;
            return Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault();
        }

        // ── Xbox / Microsoft Store (GDK games) ─────────────────────────────

        [GeneratedRegex(@"\bDLC\d*\b|Game Stub|Launch Tracker", RegexOptions.IgnoreCase)]
        private static partial Regex XboxAddOnPattern();

        private static IEnumerable<Game> ScanXbox()
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var pkg in pm.FindPackagesForUser(string.Empty))
            {
                string? path;
                try
                {
                    if (pkg.IsFramework || pkg.IsResourcePackage) continue;
                    path = pkg.InstalledPath;
                }
                catch { continue; }
                var cfgPath = path == null ? null : Path.Combine(path, "MicrosoftGame.config");
                if (cfgPath == null || !File.Exists(cfgPath)) continue;

                Game? game = null;
                try
                {
                    var visuals = XDocument.Load(cfgPath).Root?.Element("ShellVisuals");
                    // The config's name can be a resource reference ("ms-resource:…"); Windows resolves the package's.
                    var configName = visuals?.Attribute("DefaultDisplayName")?.Value;
                    if (string.IsNullOrWhiteSpace(configName) || configName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                        configName = pkg.DisplayName;
                    var name = Clean(configName ?? "");
                    if (name.Length == 0 || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = pkg.Id.Name;
                    if (XboxAddOnPattern().IsMatch(name) || XboxAddOnPattern().IsMatch(pkg.Id.Name)) continue;

                    var entry = pkg.GetAppListEntries().FirstOrDefault();
                    if (entry == null) continue;

                    string? Asset(string attr)
                    {
                        var rel = visuals?.Attribute(attr)?.Value;
                        if (string.IsNullOrEmpty(rel)) return null;
                        var full = Path.Combine(path!, rel);
                        return File.Exists(full) ? full : null;
                    }

                    game = new Game
                    {
                        Key = "xbox:" + pkg.Id.FamilyName,
                        Source = GameSource.Xbox,
                        SourceId = pkg.Id.FamilyName,
                        Name = name,
                        InstallDir = path,
                        LaunchKind = LaunchKind.Aumid,
                        LaunchTarget = entry.AppUserModelId,
                        StoreId = XDocument.Load(cfgPath).Root?.Element("StoreId")?.Value?.Trim(),
                        Added = ToUnix(pkg.InstalledDate.UtcDateTime),
                        LocalHero = Asset("SplashScreenImage"),
                        LocalLandscape = Asset("SplashScreenImage"),
                    };
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Library] Xbox package {pkg.Id.Name} skipped: {ex.Message}");
                }
                if (game != null) yield return game;
            }
        }

        // ── Epic Games ──────────────────────────────────────────────────────

        public static string EpicManifestDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");

        private static IEnumerable<Game> ScanEpic()
        {
            var legendary = Scarlett.Services.Downloads.Legendary.InstalledGames()
                .ToDictionary(game => game.SourceId, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var manifests = Directory.Exists(EpicManifestDir) ? Directory.EnumerateFiles(EpicManifestDir, "*.item") : Array.Empty<string>();
            foreach (var file in manifests)
            {
                Game? game = null;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var r = doc.RootElement;
                    string S(string p) => r.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    bool B(string p) => r.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;

                    if (B("bIsIncompleteInstall")) continue;
                    var appName = S("AppName");
                    var main = S("MainGameAppName");
                    if (!string.IsNullOrEmpty(main) && !main.Equals(appName, StringComparison.OrdinalIgnoreCase)) continue; // DLC
                    var isGame = r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array
                                 && cats.EnumerateArray().Any(c => c.GetString() == "games");
                    if (!isGame) continue;

                    var install = S("InstallLocation");
                    game = new Game
                    {
                        Key = "epic:" + appName,
                        Source = GameSource.Epic,
                        SourceId = appName,
                        Name = Clean(S("DisplayName")),
                        InstallDir = install,
                        LaunchKind = LaunchKind.Uri,
                        LaunchTarget = $"com.epicgames.launcher://apps/{S("CatalogNamespace")}%3A{S("CatalogItemId")}%3A{appName}?action=launch&silent=true",
                        Added = Directory.Exists(install) ? ToUnix(Directory.GetCreationTimeUtc(install)) : 0,
                    };
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Library] Epic manifest {Path.GetFileName(file)} skipped: {ex.Message}");
                }
                if (game != null && seen.Add(game.SourceId))
                {
                    legendary.Remove(game.SourceId);
                    yield return game;
                }
            }
            // The new Epic Games Launcher: it removes the manifests above and keeps its installs elsewhere.
            foreach (var found in EpicNewLauncherGames())
            {
                if (!seen.Add(found.AppName)) continue;
                legendary.Remove(found.AppName);
                yield return new Game
                {
                    Key = "epic:" + found.AppName,
                    Source = GameSource.Epic,
                    SourceId = found.AppName,
                    Name = Clean(found.Name),
                    InstallDir = found.Dir,
                    LaunchKind = LaunchKind.Uri,
                    LaunchTarget = $"com.epicgames.launcher://apps/{found.Namespace}%3A{found.ItemId}%3A{found.AppName}?action=launch&silent=true",
                    Added = Directory.Exists(found.Dir) ? ToUnix(Directory.GetCreationTimeUtc(found.Dir)) : 0,
                };
            }
            foreach (var game in legendary.Values) yield return game;
        }

        private static List<EpicNewLauncher.InstalledGame> EpicNewLauncherGames()
        {
            try
            {
                var games = EpicNewLauncher.InstalledGames(EpicNewLauncher.DataDir, EpicInstalledAppName, out int unfinished);
                if (games.Count > 0 || unfinished > 0)
                    DebugLogger.Log($"[Library] Epic: {games.Count} from the new launcher{(unfinished > 0 ? $", {unfinished} left out until the launcher finishes installing or updating" : "")}");
                return games;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] Epic new launcher skipped: {ex.Message}");
                return new();
            }
        }

        /// <summary>The name the new Epic launcher gave a game in Windows' installed apps (per user), if it wrote one.</summary>
        private static string? EpicInstalledAppName(string appName)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\EpicGames-" + appName);
                return key?.GetValue("DisplayName") as string;
            }
            catch { return null; }
        }

        // ── GOG ─────────────────────────────────────────────────────────────

        /// <summary>Installed GOG games, from GOG's install records (GogInstalls).</summary>
        private static IEnumerable<Game> ScanGog() =>
            GogInstalls.Scan().Select(install => new Game
            {
                Key = "gog:" + install.Id,
                Source = GameSource.Gog,
                SourceId = install.Id,
                Name = Clean(install.Name),
                InstallDir = install.InstallDir,
                LaunchKind = LaunchKind.Exe,
                LaunchTarget = install.Exe,
                LaunchArgs = install.Args,
                WorkingDir = install.WorkingDir,
                Added = install.InstallDir != null && Directory.Exists(install.InstallDir)
                    ? ToUnix(Directory.GetCreationTimeUtc(install.InstallDir)) : 0,
            });

        // ── helpers ─────────────────────────────────────────────────────────

        private static string Clean(string name) =>
            name.Replace("®", "").Replace("™", "").Replace("  ", " ").Trim();

        public static long ToUnix(DateTime utc) =>
            utc.Year < 1980 ? 0 : new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds();
    }
}
