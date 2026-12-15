using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// GOG's install records: what GOG Galaxy and GOG's own installers write for each installed game under
    /// HKLM\SOFTWARE\GOG.com\Games\&lt;game id&gt;, and the goggame-&lt;id&gt;.info file each install leaves in its folder
    /// (the file Galaxy itself starts the game from). Games Heroic installed from GOG write no such record: Heroic's own
    /// list of them (%APPDATA%\heroic\gog_store\installed.json) is read as well. Every entry is read on its own: one
    /// broken entry is left out with a log line, never the whole GOG library.
    /// </summary>
    internal static class GogInstalls
    {
        private const string GamesKey = @"SOFTWARE\GOG.com\Games";

        /// <summary>One game's registry entry, as GOG wrote it.</summary>
        internal sealed record Entry(string Id, string? Name, string? Exe, string? LaunchCommand, string? LaunchParam,
            string? WorkingDir, string? Path, string? DependsOn);

        /// <summary>A game that can be listed: its name, the program that starts it, and where it is.</summary>
        internal sealed record Install(string Id, string Name, string Exe, string? Args, string? WorkingDir, string? InstallDir);

        /// <summary>Why an entry was left out: logged once per entry and reason, not on every scan.</summary>
        private static readonly HashSet<string> Logged = new();

        /// <summary>Heroic's list of the GOG games it installed.</summary>
        private static string HeroicInstalledFile => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic", "gog_store", "installed.json");

        /// <summary>Every installed GOG game Scarlett can start.</summary>
        internal static List<Install> Scan()
        {
            var entries = Read();
            // Heroic's installs: a game GOG's record already lists is read from that record.
            var known = new HashSet<string>(entries.Select(entry => entry.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var heroic in ReadHeroic())
                if (known.Add(heroic.Id)) entries.Add(heroic);
            var found = new List<Install>();
            foreach (var entry in entries)
            {
                try
                {
                    var install = Resolve(entry, entries, File.Exists, ReadInfo, out string? skipped);
                    if (install != null) found.Add(install);
                    else if (skipped != null) LogOnce(entry.Id, skipped);
                }
                catch (Exception ex) { LogOnce(entry.Id, $"unreadable ({ex.Message})"); }
            }
            return found;
        }

        /// <summary>
        /// The registry entries, from the 32-bit view first (where Galaxy and the classic installers write, the
        /// WOW6432Node key) and then the 64-bit one (a 64-bit installer's); an id seen in both is read once.
        /// </summary>
        private static List<Entry> Read()
        {
            var entries = new List<Entry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var games = root.OpenSubKey(GamesKey);
                    if (games == null) continue;
                    foreach (var id in games.GetSubKeyNames())
                    {
                        if (!seen.Add(id)) continue;
                        try
                        {
                            using var k = games.OpenSubKey(id);
                            if (k == null) continue;
                            string? S(string name) => k.GetValue(name) as string;
                            entries.Add(new Entry(id, S("gameName"), S("exe"), S("launchCommand"), S("launchParam"),
                                S("workingDir"), S("path"), S("dependsOn")));
                        }
                        catch (Exception ex) { LogOnce(id, $"unreadable ({ex.Message})"); }
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Library] GOG registry ({view}) unreadable: {ex.Message}"); }
            }
            return entries;
        }

        /// <summary>
        /// Whether GOG's own record of the game is there (written by GOG Galaxy or GOG's installer): only then does
        /// Galaxy know the install, so a game Heroic installed starts through its own program instead.
        /// </summary>
        internal static bool HasRecord(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var game = root.OpenSubKey(GamesKey + "\\" + id);
                    if (game != null) return true;
                }
                catch { /* unreadable reads as missing: the game then starts directly, as it can */ }
            }
            return false;
        }

        private static List<Entry> ReadHeroic()
        {
            try
            {
                var file = HeroicInstalledFile;
                return File.Exists(file) ? ParseHeroic(File.ReadAllText(file)) : new();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] Heroic's GOG list unreadable: {ex.Message}");
                return new();
            }
        }

        /// <summary>
        /// The Windows games in Heroic's installed.json ({"installed": [{"appName", "install_path", "platform",
        /// "is_dlc", "executable"}, …]}), as entries with no name or program of their own: those come from the
        /// install's goggame-&lt;id&gt;.info file, as for a GOG record without them. DLC and other platforms' installs are
        /// left out. An empty list for a file that isn't Heroic's.
        /// </summary>
        internal static List<Entry> ParseHeroic(string json)
        {
            var entries = new List<Entry>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("installed", out var installed) || installed.ValueKind != JsonValueKind.Array)
                    return entries;
                foreach (var game in installed.EnumerateArray())
                {
                    if (game.ValueKind != JsonValueKind.Object) continue;
                    string? Str(string p) => game.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? Blank(v.GetString()) : null;
                    if (game.TryGetProperty("is_dlc", out var dlc) && dlc.ValueKind == JsonValueKind.True) continue;
                    if (Str("platform") is string platform && !platform.Equals("windows", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Str("appName") is not string id || Str("install_path") is not string path) continue;
                    entries.Add(new Entry(id, null, Str("executable"), null, null, null, path, null));
                }
            }
            catch (JsonException) { }
            return entries;
        }

        /// <summary>
        /// What one entry starts, or null with the reason in <paramref name="skipped"/> (null when the entry is a DLC,
        /// which is expected and not worth a log line). The program comes from the entry's "exe", else its
        /// "launchCommand", else the primary play task of the install's goggame-&lt;id&gt;.info file — the first of
        /// those that exists on disk.
        /// </summary>
        internal static Install? Resolve(Entry entry, IReadOnlyCollection<Entry> all, Func<string, bool> fileExists,
            Func<string, string?> readText, out string? skipped)
        {
            skipped = null;
            if (IsDlc(entry, all)) return null;

            string? installDir = Blank(entry.Path);
            PlayTask? info = null;
            string? infoText = installDir == null ? null : readText(System.IO.Path.Combine(installDir, $"goggame-{entry.Id}.info"));
            if (infoText != null) info = PrimaryPlayTask(infoText, installDir!);

            string? name = Blank(entry.Name) ?? info?.Name;
            if (name == null) { skipped = "no name"; return null; }

            if (Blank(entry.Exe) is string exe && fileExists(exe))
                return new Install(entry.Id, name, exe, Blank(entry.LaunchParam), Blank(entry.WorkingDir) ?? installDir, installDir);

            if (SplitCommand(entry.LaunchCommand) is { } command && fileExists(command.Exe))
                return new Install(entry.Id, name, command.Exe, command.Args ?? Blank(entry.LaunchParam),
                    Blank(entry.WorkingDir) ?? installDir ?? System.IO.Path.GetDirectoryName(command.Exe), installDir);

            if (info is { Exe: string infoExe } && fileExists(infoExe))
                return new Install(entry.Id, name, infoExe, info.Args, info.WorkingDir ?? installDir, installDir);

            skipped = "no program found (exe, launchCommand and goggame info all missing or not on disk)";
            return null;
        }

        /// <summary>
        /// A DLC's entry: it names another installed entry in "dependsOn" and sits in that game's folder. Both are
        /// asked, so a game that depends on something installed elsewhere (a shared runtime) is still listed.
        /// </summary>
        internal static bool IsDlc(Entry entry, IReadOnlyCollection<Entry> all)
        {
            if (Blank(entry.DependsOn) is not string parentId || parentId.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)) return false;
            var parent = all.FirstOrDefault(other => other.Id.Equals(parentId, StringComparison.OrdinalIgnoreCase));
            return parent != null && SameFolder(parent.Path, entry.Path);
        }

        /// <summary>
        /// A launch command split into its program and arguments: "\"C:\Games\X\x.exe\" -arg" or an unquoted
        /// "C:\Games\X\x.exe -arg" (cut after ".exe"). Null for an empty command.
        /// </summary>
        internal static (string Exe, string? Args)? SplitCommand(string? command)
        {
            command = command?.Trim();
            if (string.IsNullOrEmpty(command)) return null;
            if (command[0] == '"')
            {
                int close = command.IndexOf('"', 1);
                if (close <= 1) return null;
                return (command[1..close], Blank(command[(close + 1)..]));
            }
            int exeEnd = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeEnd < 0) return (command, null);
            exeEnd += ".exe".Length;
            return (command[..exeEnd], Blank(command[exeEnd..]));
        }

        /// <summary>The game's own play task from a goggame-&lt;id&gt;.info file: its name, program, arguments and folder.</summary>
        internal sealed record PlayTask(string? Name, string? Exe, string? Args, string? WorkingDir);

        /// <summary>
        /// The primary play task of a goggame-&lt;id&gt;.info file, with its paths made full from
        /// <paramref name="installDir"/>; the file's name alone when it has no program to start. Null for a file that
        /// isn't JSON.
        /// </summary>
        internal static PlayTask? PrimaryPlayTask(string infoText, string installDir)
        {
            try
            {
                using var doc = JsonDocument.Parse(infoText);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? Blank(v.GetString()) : null;
                string? name = Str(root, "name");
                if (!root.TryGetProperty("playTasks", out var tasks) || tasks.ValueKind != JsonValueKind.Array)
                    return new PlayTask(name, null, null, null);
                foreach (var task in tasks.EnumerateArray())
                {
                    if (task.ValueKind != JsonValueKind.Object) continue;
                    bool primary = task.TryGetProperty("isPrimary", out var p) && p.ValueKind == JsonValueKind.True;
                    if (!primary || Str(task, "type") is string type && !type.Equals("FileTask", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Str(task, "path") is not string path) continue;
                    string? dir = Str(task, "workingDir");
                    return new PlayTask(name, Full(installDir, path), Str(task, "arguments"), dir == null ? null : Full(installDir, dir));
                }
                return new PlayTask(name, null, null, null);
            }
            catch (JsonException) { return null; }
        }

        private static string Full(string installDir, string path) =>
            System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(installDir, path.TrimStart('\\', '/'));

        private static bool SameFolder(string? a, string? b) =>
            Blank(a) is string x && Blank(b) is string y
            && x.TrimEnd('\\', '/').Equals(y.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

        private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string? ReadInfo(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch { return null; }
        }

        private static void LogOnce(string id, string reason)
        {
            lock (Logged)
                if (!Logged.Add(id + "|" + reason)) return;
            DebugLogger.Log($"[Library] GOG {id} left out: {reason}");
        }
    }
}
