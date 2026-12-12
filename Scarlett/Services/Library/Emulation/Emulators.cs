using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// An emulator Scarlett knows how to start a game with.
    /// </summary>
    /// <param name="Id">Scarlett's id ("dolphin"); a game remembers it.</param>
    /// <param name="Exes">Program file names, most specific first. A trailing * matches any ending ("duckstation-qt*").</param>
    /// <param name="FolderHints">Words an install folder's name contains ("Dolphin-x64", "PCSX2-Qt").</param>
    /// <param name="Arguments">
    /// The command line that boots a game straight into full screen. {rom} is the game's path, {core} a RetroArch core,
    /// {romdir} and {romname} the folder and bare name (MAME). Paths are quoted when the command is built.
    /// </param>
    internal sealed record EmulatorDef(string Id, string Name, string[] Exes, string[] FolderHints, string Arguments);

    /// <summary>An emulator found on this device.</summary>
    internal sealed record InstalledEmulator(EmulatorDef Def, string Exe)
    {
        public string Dir => Path.GetDirectoryName(Exe) ?? "";
    }

    /// <summary>What to run for a game.</summary>
    internal sealed record EmulatorCommand(string Exe, string Arguments);

    internal static class Emulators
    {
        public const string RetroArch = "retroarch";

        public static readonly IReadOnlyList<EmulatorDef> All = new EmulatorDef[]
        {
            new(RetroArch, "RetroArch", new[] { "retroarch.exe" }, new[] { "retroarch" }, "-L {core} {rom} -f"),
            new("dolphin", "Dolphin", new[] { "Dolphin.exe" }, new[] { "dolphin" }, "-b -e {rom} -C Dolphin.Display.Fullscreen=True"),
            new("pcsx2", "PCSX2", new[] { "pcsx2-qt.exe", "pcsx2-qtx64.exe", "pcsx2-qtx64-avx2.exe", "pcsx2-qt*.exe" }, new[] { "pcsx2" }, "-batch -fullscreen -- {rom}"),
            new("duckstation", "DuckStation", new[] { "duckstation-qt-x64-ReleaseLTCG.exe", "duckstation-qt*.exe" }, new[] { "duckstation" }, "-batch -fullscreen -- {rom}"),
            new("rpcs3", "RPCS3", new[] { "rpcs3.exe" }, new[] { "rpcs3" }, "--no-gui --fullscreen {rom}"),
            new("cemu", "Cemu", new[] { "Cemu.exe" }, new[] { "cemu" }, "-f -g {rom}"),
            new("ppsspp", "PPSSPP", new[] { "PPSSPPWindows64.exe", "PPSSPPWindowsARM64.exe", "PPSSPPWindows.exe" }, new[] { "ppsspp" }, "--fullscreen {rom}"),
            new("xemu", "xemu", new[] { "xemu.exe" }, new[] { "xemu" }, "-full-screen -dvd_path {rom}"),
            new("xenia", "Xenia", new[] { "xenia_canary.exe", "xenia.exe" }, new[] { "xenia" }, "{rom} --fullscreen=true"),
            new("ryujinx", "Ryujinx", new[] { "Ryujinx.exe" }, new[] { "ryujinx" }, "--fullscreen {rom}"),
            new("yuzu", "yuzu", new[] { "yuzu.exe", "eden.exe", "suyu.exe", "citron.exe", "sudachi.exe" }, new[] { "yuzu", "eden", "suyu", "citron", "sudachi" }, "-f -g {rom}"),
            new("melonds", "melonDS", new[] { "melonDS.exe" }, new[] { "melonds" }, "-f {rom}"),
            new("mgba", "mGBA", new[] { "mGBA.exe" }, new[] { "mgba" }, "-f {rom}"),
            new("azahar", "Azahar", new[] { "azahar.exe", "lime3ds.exe", "citra-qt.exe" }, new[] { "azahar", "lime3ds", "citra" }, "-f {rom}"),
            new("flycast", "Flycast", new[] { "flycast.exe" }, new[] { "flycast" }, "-config window:fullscreen=yes {rom}"),
            // MAME takes a set's name, not a path, and looks for it in -rompath; it is full screen unless told -window.
            new("mame", "MAME", new[] { "mame.exe" }, new[] { "mame" }, "-rompath {romdir} {romname}"),
            // ares runs many systems and works out which from the file. No system's games go to it by themselves
            // (see EmuPlatforms): it is here so "Add a game" starts it full screen.
            new("ares", "ares", new[] { "ares.exe" }, new[] { "ares" }, "{rom} --fullscreen"),
        };

        public static EmulatorDef? Get(string? id) => All.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

        /// <summary>The emulator part of a game's saved emulator id: "retroarch" for "retroarch:snes9x".</summary>
        public static string BaseId(string emulator) => emulator.Split(':')[0];

        /// <summary>The RetroArch core in a game's saved emulator id ("snes9x" for "retroarch:snes9x"), or null.</summary>
        public static string? CoreOf(string? emulator)
        {
            if (emulator == null) return null;
            int colon = emulator.IndexOf(':');
            return colon > 0 && colon < emulator.Length - 1 ? emulator[(colon + 1)..] : null;
        }

        /// <summary>How a game's emulator reads in the interface: "PCSX2", or "RetroArch (snes9x)".</summary>
        public static string Describe(string? emulator)
        {
            if (string.IsNullOrEmpty(emulator)) return "";
            string name = Get(BaseId(emulator))?.Name ?? BaseId(emulator);
            return CoreOf(emulator) is string core ? $"{name} ({core})" : name;
        }

        /// <summary>The emulators that could run a platform, for "no emulator found": "PCSX2 or RetroArch".</summary>
        public static string Needed(EmuPlatform platform)
        {
            var names = platform.Emulators.Select(id => Get(id)?.Name ?? id).ToList();
            if (platform.Cores.Length > 0) names.Add(Get(RetroArch)!.Name);
            return string.Join(" or ", names);
        }

        /// <summary>A core's short name from its file: "snes9x" for "C:\RetroArch\cores\snes9x_libretro.dll".</summary>
        public static string CoreName(string corePath)
        {
            string name = Path.GetFileNameWithoutExtension(corePath.Replace('/', '\\'));
            return name.EndsWith("_libretro", StringComparison.OrdinalIgnoreCase) ? name[..^"_libretro".Length] : name;
        }

        /// <summary>
        /// The command line that starts <paramref name="rom"/>. <paramref name="core"/> is the full path of a RetroArch
        /// core, needed only for RetroArch.
        /// </summary>
        public static EmulatorCommand Command(InstalledEmulator emulator, string rom, string? core = null)
        {
            // A ROM inside an archive is "C:\roms\game.zip#game.gba": the folder and name come from the archive.
            string file = rom.Split('#')[0].TrimEnd('\\');
            string args = emulator.Def.Arguments
                .Replace("{rom}", Quote(rom))
                .Replace("{core}", Quote(core ?? ""))
                .Replace("{romdir}", Quote(Path.GetDirectoryName(file) ?? ""))
                .Replace("{romname}", Quote(Path.GetFileNameWithoutExtension(file)));
            return new EmulatorCommand(emulator.Exe, args);
        }

        /// <summary>
        /// One argument for a Windows command line. File names can't contain quotes; a trailing backslash is dropped so it
        /// can't escape the closing quote.
        /// </summary>
        public static string Quote(string value) => "\"" + value.Replace("\"", "").TrimEnd('\\') + "\"";

        /// <summary>
        /// The emulators in these folders. <paramref name="installDirs"/> are folders that may hold an emulator themselves;
        /// <paramref name="parentDirs"/> are folders whose subfolders may (Program Files, EmuDeck's Emulators folder). The
        /// first copy found of each emulator wins, so put the preferred places first.
        /// </summary>
        public static List<InstalledEmulator> Find(IEnumerable<string> installDirs, IEnumerable<string> parentDirs) =>
            FindEvery(installDirs, parentDirs).GroupBy(e => e.Def.Id).Select(copies => copies.First()).ToList();

        /// <summary>
        /// Like <see cref="Find"/>, but with every copy of an emulator, in the order found: a device can have two
        /// RetroArchs (EmuDeck's and one installed by hand), each with its own cores and playlists.
        /// </summary>
        public static List<InstalledEmulator> FindEvery(IEnumerable<string> installDirs, IEnumerable<string> parentDirs)
        {
            var found = new List<InstalledEmulator>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Look(string dir, bool anyName)
            {
                foreach (var def in All)
                {
                    if (!anyName && !def.FolderHints.Any(h => Path.GetFileName(dir.TrimEnd('\\')).Contains(h, StringComparison.OrdinalIgnoreCase))) continue;
                    if (FindExe(dir, def) is string exe && seen.Add(exe)) found.Add(new InstalledEmulator(def, exe));
                }
            }

            foreach (var dir in installDirs.Where(Directory.Exists)) Look(dir, anyName: true);
            foreach (var parent in parentDirs.Where(Directory.Exists))
            {
                IEnumerable<string> children;
                try { children = Directory.EnumerateDirectories(parent).ToList(); }
                catch (Exception) { continue; }
                foreach (var child in children) Look(child, anyName: false);
            }
            return All.SelectMany(d => found.Where(e => e.Def == d)).ToList();
        }

        /// <summary>The emulator's program in an install folder: in the folder itself, or one level down (zip releases unpack into a subfolder).</summary>
        private static string? FindExe(string dir, EmulatorDef def)
        {
            try
            {
                var folders = new List<string> { dir };
                folders.AddRange(Directory.EnumerateDirectories(dir).Take(40));
                foreach (var folder in folders)
                    foreach (var pattern in def.Exes)
                    {
                        if (!pattern.Contains('*'))
                        {
                            var exact = Path.Combine(folder, pattern);
                            if (File.Exists(exact)) return exact;
                            continue;
                        }
                        var match = Directory.EnumerateFiles(folder, pattern).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                        if (match != null) return match;
                    }
            }
            catch (Exception) { /* unreadable folder */ }
            return null;
        }

        /// <summary>How far before a game's launch (LastPlayed, whole seconds) its emulator's process may have started and still count.</summary>
        public const long LaunchSlackSeconds = 2;

        /// <summary>
        /// Whether an emulator's process, started at <paramref name="processStart"/> (Unix seconds), runs the emulated game
        /// last launched at <paramref name="lastPlayed"/> (Unix seconds): only when it started with that launch or after
        /// it. One started earlier was opened on its own (from Apps, the desktop) and runs no game of the library, and
        /// neither does any emulator for a game never launched (no LastPlayed). An unknown start counts, as before this
        /// was asked.
        /// </summary>
        public static bool StartedForGame(long? processStart, long lastPlayed) =>
            lastPlayed > 0 && (processStart is not long start || start >= lastPlayed - LaunchSlackSeconds);

        /// <summary>
        /// Of the games matched to a running process, the ones being played. Emulated games share their emulator's
        /// program, so every game added for it matches: only the one started last is running. Other games pass through.
        /// </summary>
        public static IEnumerable<Game> RunningOnly(IEnumerable<Game> matches)
        {
            var list = matches.ToList();
            var latest = list.Where(g => g.Source == GameSource.Emulated)
                .GroupBy(g => g.LaunchTarget, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MaxBy(x => x.LastPlayed)!).ToHashSet();
            return list.Where(g => g.Source != GameSource.Emulated || latest.Contains(g));
        }
    }
}
