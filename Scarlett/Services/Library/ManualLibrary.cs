using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// A program you could add: a Start menu shortcut or a packaged (Store) app. <see cref="Icon"/>: what Windows shows
    /// its icon for, as the shell names it (the shortcut's file, or a Store app's place in the apps folder); see
    /// <see cref="ShellIcon"/>.
    /// </summary>
    public sealed record InstalledProgram(string Name, LaunchKind Kind, string Target, string Group, string? Icon = null);

    /// <summary>Games and apps added by hand, plus discovery of installed programs to add from.</summary>
    public static class ManualLibrary
    {
        private static readonly string PathOnDisk = Path.Combine(ApplicationData.Current.LocalFolder.Path, "manual.json");
        private static List<Game>? _entries;

        public static List<Game> Entries
        {
            get
            {
                if (_entries != null) return _entries;
                try
                {
                    if (File.Exists(PathOnDisk))
                        _entries = JsonSerializer.Deserialize(File.ReadAllText(PathOnDisk), ScarlettJsonContext.Default.ListGame);
                }
                catch (Exception ex) { DebugLogger.Log($"[Manual] read failed: {ex.Message}"); }
                return _entries ??= new List<Game>();
            }
        }

        public static Game Add(string name, LaunchKind kind, string target, bool isApp)
        {
            var entry = new Game
            {
                Key = "manual:" + Guid.NewGuid().ToString("N")[..12],
                Source = GameSource.Manual,
                SourceId = target,
                Name = name,
                IsApp = isApp,
                LaunchKind = kind,
                LaunchTarget = target,
                WorkingDir = WorkingDirFor(kind, target),
                Added = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            Entries.Add(entry);
            Save();
            return entry;
        }

        /// <summary>A program starts in its own folder; a shortcut, link or packaged app decides for itself.</summary>
        private static string? WorkingDirFor(LaunchKind kind, string target) =>
            kind == LaunchKind.Exe && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(target) : null;

        /// <summary>
        /// Start an entry with another program. It stays the same entry (its key), so its name, art, play time and
        /// own settings are kept. What it ran as before (<see cref="Game.RunsAs"/>) belonged to the old program.
        /// </summary>
        public static void SetProgram(string key, LaunchKind kind, string target)
        {
            foreach (var entry in Entries)
            {
                if (entry.Key != key) continue;
                DebugLogger.Log($"[Manual] {entry.Name} now starts with {target} (was {entry.LaunchTarget})");
                entry.SourceId = target;
                entry.LaunchKind = kind;
                entry.LaunchTarget = target;
                entry.WorkingDir = WorkingDirFor(kind, target);
                entry.RunsAs = null;
            }
            Save();
        }

        public static void Remove(string key)
        {
            Entries.RemoveAll(e => e.Key == key);
            Save();
        }

        /// <summary>Keep the program an entry turned out to run as (see <see cref="Game.RunsAs"/>).</summary>
        public static void SetRunsAs(string key, string program)
        {
            foreach (var entry in Entries) if (entry.Key == key) entry.RunsAs = program;
            Save();
        }

        private static void Save()
        {
            try { File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(Entries, ScarlettJsonContext.Default.ListGame)); }
            catch (Exception ex) { DebugLogger.Log($"[Manual] save failed: {ex.Message}"); }
        }

        private static readonly string[] Junk = { "uninstall", "readme", "help", "website", "manual", "license", "release notes", "documentation", "support", "on the web", "changelog" };

        /// <summary>Everything in the Start menu plus packaged apps, sorted by name. Slow-ish: call off the UI thread.</summary>
        public static List<InstalledProgram> FindInstalledPrograms()
        {
            var found = new Dictionary<string, InstalledProgram>(StringComparer.OrdinalIgnoreCase);
            // Steam's desktop shortcuts (.url files with a steam://rungameid/ link), listed first. They're added as that link,
            // so they start through Steam and keep the game's Steam Input setup.
            foreach (var desktop in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                         Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                     })
            {
                if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop)) continue;
                foreach (var url in TopLevel(desktop, "*.url"))
                    if (SteamUrl(url) is string link)
                        found.TryAdd(Path.GetFileNameWithoutExtension(url), new InstalledProgram(Path.GetFileNameWithoutExtension(url), LaunchKind.Uri, link, SteamShortcutGroup, url));
            }
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                         Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                     })
            {
                if (!Directory.Exists(root)) continue;
                foreach (var lnk in SafeEnumerate(root, "*.lnk").Concat(SafeEnumerate(root, "*.url")))
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (Junk.Any(j => name.Contains(j, StringComparison.OrdinalIgnoreCase))) continue;
                    if (lnk.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && SteamUrl(lnk) is string link)
                        found.TryAdd(name, new InstalledProgram(name, LaunchKind.Uri, link, SteamShortcutGroup, lnk));
                    else
                        found.TryAdd(name, new InstalledProgram(name, LaunchKind.Exe, lnk, ProgramsGroup, lnk));
                }
            }
            try
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                foreach (var pkg in pm.FindPackagesForUser(string.Empty))
                {
                    try
                    {
                        if (pkg.IsFramework || pkg.IsResourcePackage) continue;
                        // Windows' own packages count too: Settings is one. They were left out as a whole, but the
                        // list entries are only what the Start menu lists (of 44 such packages on Windows 11 26300,
                        // four entries: Settings, Windows Backup, Get Started and Click to Do).
                        string group = pkg.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System ? WindowsGroup : StoreAppsGroup;
                        foreach (var entry in pkg.GetAppListEntries())
                        {
                            var name = entry.DisplayInfo.DisplayName;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            found.TryAdd(name, new InstalledProgram(name, LaunchKind.Aumid, entry.AppUserModelId, group, AppsFolder + entry.AppUserModelId));
                        }
                    }
                    catch { /* some packages can't be inspected */ }
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Manual] package scan failed: {ex.Message}"); }
            return found.Values.OrderBy(p => p.Group == SteamShortcutGroup ? 0 : 1)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>The groups of <see cref="InstalledProgram.Group"/>; the picker shows each in the player's language.</summary>
        public const string SteamShortcutGroup = "Steam shortcut", ProgramsGroup = "Programs", StoreAppsGroup = "Store apps", WindowsGroup = "Windows";

        /// <summary>Where the shell keeps every app the Start menu lists; a Store app is found there by its ID.</summary>
        public const string AppsFolder = @"shell:AppsFolder\";

        /// <summary>The steam://rungameid/ link in an Internet Shortcut (.url) file, or null.</summary>
        public static string? SteamUrl(string file)
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > 64 * 1024) return null;
                foreach (var raw in File.ReadLines(file))
                {
                    var line = raw.Trim();
                    if (!line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) continue;
                    var url = line[4..].Trim();
                    return url.StartsWith("steam://rungameid/", StringComparison.OrdinalIgnoreCase) ? url : null;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Manual] can't read {Path.GetFileName(file)}: {ex.Message}"); }
            return null;
        }

        private static IEnumerable<string> TopLevel(string folder, string pattern)
        {
            try { return Directory.EnumerateFiles(folder, pattern, new EnumerationOptions { IgnoreInaccessible = true }).ToList(); }
            catch { return Enumerable.Empty<string>(); }
        }

        private static IEnumerable<string> SafeEnumerate(string root, string pattern)
        {
            try { return Directory.EnumerateFiles(root, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList(); }
            catch { return Enumerable.Empty<string>(); }
        }
    }
}
