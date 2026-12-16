using Scarlett.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Services.FrameLimiter
{
    /// <summary>Which fact decided an anti-cheat verdict.</summary>
    internal enum AntiCheatFact
    {
        None,
        /// <summary>The player marked the game as one Quick Resume must not freeze (an online game).</summary>
        PlayerMark,
        /// <summary>The game is on the bundled list of protected online games (by store id or program name).</summary>
        BundledList,
        /// <summary>An anti-cheat file or folder in the game's folder.</summary>
        Files,
        /// <summary>The game's folder could not be read, so it is not known to be clean.</summary>
        FolderUnreadable,
        /// <summary>The game's folder is not known, so it can't be checked.</summary>
        FolderUnknown,
        /// <summary>An anti-cheat program is running.</summary>
        Process,
        /// <summary>An anti-cheat library is loaded in the game.</summary>
        Modules,
    }

    /// <summary>Refuse or allow, with the anti-cheat's name (when one was named) and the fact that decided.</summary>
    internal readonly record struct AntiCheatVerdict(bool Refuse, string? Name, AntiCheatFact Fact, string? Match = null)
    {
        public static readonly AntiCheatVerdict Allow = new(false, null, AntiCheatFact.None);

        public override string ToString() =>
            Refuse ? $"refused ({Fact}{(Name != null ? ": " + Name : "")}{(Match != null ? ", " + Match : "")})" : "allowed";
    }

    /// <summary>What a look through a game's folder found.</summary>
    internal enum FolderOutcome
    {
        /// <summary>Read in full, nothing found.</summary>
        Clean,
        /// <summary>An anti-cheat file or folder: <see cref="FolderScan.Name"/> says which.</summary>
        Found,
        /// <summary>Nothing found, but the folder or one of its folders could not be read.</summary>
        Unreadable,
        /// <summary>No folder known, or it isn't there.</summary>
        Unknown,
    }

    internal readonly record struct FolderScan(FolderOutcome Outcome, string? Name = null, string? Match = null)
    {
        public static readonly FolderScan Unknown = new(FolderOutcome.Unknown);
    }

    /// <summary>
    /// Everything the anti-cheat rule looks at for one game. <see cref="Modules"/> is null until the game's process has
    /// been opened (step 5 of the rule runs only after a permitted open).
    /// </summary>
    internal sealed record AntiCheatFacts
    {
        public GameSource Source { get; init; }
        /// <summary>The store's id (a Steam app id for Steam games).</summary>
        public string SourceId { get; init; } = "";
        /// <summary>The game's own program, by file name ("game.exe"), or null when not known.</summary>
        public string? Program { get; init; }
        /// <summary>The game's folder, or null when not known.</summary>
        public string? Folder { get; init; }
        public FolderScan Files { get; init; } = FolderScan.Unknown;
        /// <summary>The names of the programs running now, without ".exe".</summary>
        public IReadOnlyCollection<string> Processes { get; init; } = Array.Empty<string>();
        /// <summary>The player's own "can't suspend" mark for the game (Quick Resume's NoSuspend list).</summary>
        public bool PlayerMark { get; init; }
        /// <summary>The file names of the libraries loaded in the game, or null when not read.</summary>
        public IReadOnlyCollection<string>? Modules { get; init; }
    }

    /// <summary>
    /// Whether a game may have Scarlett's frame limiter loaded into it. Anti-cheat that finds a foreign library in a game
    /// can refuse to start it, kick the player or ban their account, so the rule refuses whenever any of these holds, and
    /// any doubt (a folder that can't be read, a folder that isn't known) counts as a refusal:
    /// 1. the player marked the game as one Quick Resume must not freeze (an online game);
    /// 2. the game is on a bundled list of protected online games, a backstop for anti-cheat that leaves no files;
    /// 3. the game's folder, up to three folders deep, has an anti-cheat file or folder;
    /// 4. an anti-cheat program is running (Vanguard's only for Riot's games: it runs from boot wherever one is installed);
    /// 5. after a permitted open, the game has an anti-cheat library loaded that the file check missed.
    /// Quick Resume uses the same file rule (<see cref="ScanFolder"/>), so the two never disagree about a game's files.
    /// The rule is free of Windows calls; the folder look is a plain directory read and is kept for the run.
    /// </summary>
    internal static class AntiCheatCheck
    {
        // ── 3. Files ──────────────────────────────────────────────

        /// <summary>
        /// The anti-cheat a file or folder in a game's folder belongs to, or null. <paramref name="relativePath"/> is the
        /// entry's path below the game's folder ("EasyAntiCheat", "Binaries/Win64/BEClient_x64.dll"); its parent folder
        /// matters for PunkBuster only, whose files sit in a folder called "pb" (a bare "pb" folder, or a "pbr_textures"
        /// one, is not PunkBuster).
        /// </summary>
        public static (string Name, string Match)? MatchEntry(string relativePath, bool directory)
        {
            var parts = relativePath.Split('/', '\\').Where(p => p.Length > 0).ToArray();
            if (parts.Length == 0) return null;
            string name = parts[^1];
            string? parent = parts.Length > 1 ? parts[^2] : null;
            if (directory)
            {
                // Contains, as Quick Resume's own check always matched these two (EasyAntiCheat_EOS, BattlEye_Launcher).
                if (Has(name, "EasyAntiCheat")) return ("Easy Anti-Cheat", name);
                if (Has(name, "BattlEye")) return ("BattlEye", name);
                if (Starts(name, "EAAntiCheat")) return ("EA anti-cheat", name);
                if (Is(name, "GameGuard")) return ("GameGuard", name);
                if (Starts(name, "xigncode")) return ("XIGNCODE3", name);
                if (Has(name, "AntiCheatExpert")) return ("Anti-Cheat Expert", name);
                return null;
            }
            if (Is(name, "start_protected_game.exe") || Starts(name, "EasyAntiCheat")) return ("Easy Anti-Cheat", name);
            if (Starts(name, "BEService") || Starts(name, "BEClient")) return ("BattlEye", name);
            if (Starts(name, "EAAntiCheat")) return ("EA anti-cheat", name);
            if (Is(name, "Randgrid.sys")) return ("Ricochet", name);
            if (Starts(name, "mhyprot") || Starts(name, "HoYoKProtect")) return ("HoYoverse anti-cheat", name);
            if (Starts(name, "GameMon")) return ("GameGuard", name);
            if (Is(name, "x3.xem")) return ("XIGNCODE3", name);
            if (Starts(name, "ACE-")) return ("Anti-Cheat Expert", name);
            if (parent != null && Is(parent, "pb") && (Starts(name, "pbsvc") || Starts(name, "pbcl"))) return ("PunkBuster", name);
            return null;
        }

        /// <summary>Folder looks kept for the run, by folder: a game's files don't gain an anti-cheat while it is played.</summary>
        private static readonly ConcurrentDictionary<string, FolderScan> Scans = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Looks through a game's folder and the folders in it, three folders deep (as Quick Resume's check always did),
        /// and says what it found (kept for the run). A folder that can't be read is passed over and makes the result
        /// <see cref="FolderOutcome.Unreadable"/> unless something is found elsewhere. Quick Resume refuses only on
        /// <see cref="FolderOutcome.Found"/>, as before; the frame limiter refuses on anything but Clean.
        /// </summary>
        public static FolderScan ScanFolder(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return FolderScan.Unknown;
            return Scans.GetOrAdd(folder, ScanUncached);
        }

        /// <summary>The same without the run's record: for tests, which make folders of their own.</summary>
        internal static FolderScan ScanUncached(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return FolderScan.Unknown;
            }
            catch { return FolderScan.Unknown; }
            bool unreadable = false;
            var found = Walk(new DirectoryInfo(folder), "", 0, ref unreadable);
            if (found is { } f) return new FolderScan(FolderOutcome.Found, f.Name, f.Match);
            return new FolderScan(unreadable ? FolderOutcome.Unreadable : FolderOutcome.Clean);
        }

        /// <summary>Entries of the folder (depth 0), of its folders (1) and of theirs (2).</summary>
        private const int MaxDepth = 2;

        private static (string Name, string Match)? Walk(DirectoryInfo dir, string relative, int depth, ref bool unreadable)
        {
            FileSystemInfo[] entries;
            try
            {
                // Hidden and system files too: an anti-cheat's own files may be marked so.
                entries = dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).ToArray();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                unreadable = true;
                return null;
            }
            var folders = new List<(DirectoryInfo Dir, string Relative)>();
            foreach (var entry in entries)
            {
                string path = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                bool isDir = entry is DirectoryInfo;
                if (MatchEntry(path, isDir) is { } hit) return hit;
                // Not into links: a junction can point anywhere, even back up.
                if (isDir && depth < MaxDepth && (entry.Attributes & FileAttributes.ReparsePoint) == 0)
                    folders.Add(((DirectoryInfo)entry, path));
            }
            foreach (var (sub, path) in folders)
                if (Walk(sub, path, depth + 1, ref unreadable) is { } hit) return hit;
            return null;
        }

        // ── 4. Processes ──────────────────────────────────────────

        /// <summary>
        /// Anti-cheat programs, by name without ".exe": LaunchMonitor's own list (shown on the loading screen), then the
        /// others the file rule knows. A name ending in '*' matches any name that starts with the rest.
        /// </summary>
        private static readonly (string Process, string Name)[] Programs =
        {
            ("BEService", "BattlEye"), ("BEService_x64", "BattlEye"), ("EasyAntiCheat", "Easy Anti-Cheat"),
            ("EasyAntiCheat_EOS", "Easy Anti-Cheat"), ("EACLauncher", "Easy Anti-Cheat"), ("start_protected_game", "Easy Anti-Cheat"),
            ("EAAntiCheat.GameServiceLauncher", "EA anti-cheat"), ("vgc", "Vanguard"), ("Randgrid", "Ricochet"),
            ("BEService*", "BattlEye"), ("EasyAntiCheat*", "Easy Anti-Cheat"), ("EAAntiCheat*", "EA anti-cheat"),
            ("vgtray", "Vanguard"), ("GameMon*", "GameGuard"), ("ACE-*", "Anti-Cheat Expert"),
            ("SGuard64", "Anti-Cheat Expert"), ("SGuardSvc64", "Anti-Cheat Expert"),
            // Not PunkBuster's services (PnkBstrA, PnkBstrB): once installed they run from boot beside every game, as
            // Vanguard's does, and PunkBuster only looks at its own game, which the file rule finds by its "pb" folder.
        };

        /// <summary>The anti-cheat a running program belongs to, or null. Vanguard counts only for Riot's games (<paramref name="riotGame"/>).</summary>
        public static string? MatchProcess(string process, bool riotGame)
        {
            string name = process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process[..^4] : process;
            foreach (var (pattern, anticheat) in Programs)
            {
                bool hit = pattern.EndsWith('*') ? Starts(name, pattern[..^1]) : Is(name, pattern);
                if (!hit) continue;
                if (anticheat == "Vanguard" && !riotGame) continue;
                return anticheat;
            }
            return null;
        }

        // ── 5. Loaded libraries ───────────────────────────────────

        private static readonly (string Prefix, string Name)[] Libraries =
        {
            ("EasyAntiCheat", "Easy Anti-Cheat"), ("BEClient", "BattlEye"), ("EAAntiCheat", "EA anti-cheat"),
            ("GameGuard", "GameGuard"), ("npgg", "GameGuard"), ("GameMon", "GameGuard"), ("x3.xem", "XIGNCODE3"),
            ("ACE-", "Anti-Cheat Expert"), ("AntiCheatExpert", "Anti-Cheat Expert"), ("pbcl", "PunkBuster"), ("pbag", "PunkBuster"),
            ("pbsv", "PunkBuster"), ("mhyprot", "HoYoverse anti-cheat"), ("HoYoKProtect", "HoYoverse anti-cheat"),
        };

        /// <summary>The anti-cheat a library loaded in the game belongs to, or null.</summary>
        public static string? MatchModule(string module)
        {
            string name = Path.GetFileName(module);
            foreach (var (prefix, anticheat) in Libraries)
                if (Starts(name, prefix)) return anticheat;
            return null;
        }

        // ── 2. The bundled list ───────────────────────────────────

        /// <summary>
        /// Protected online games: anti-cheat of their own (Valve's VAC, Riot's, Activision's Ricochet and others) that
        /// can leave nothing in the folder to find. By Steam app id where it is certain, and by the game's program name,
        /// which also covers other stores' copies.
        /// </summary>
        internal static readonly (string Name, string[] SteamIds, string[] Programs, bool Riot)[] Protected =
        {
            ("Counter-Strike 2", new[] { "730" }, new[] { "cs2.exe" }, false),
            ("Dota 2", new[] { "570" }, new[] { "dota2.exe" }, false),
            ("Team Fortress 2", new[] { "440" }, new[] { "tf_win64.exe" }, false),
            ("Deadlock", new[] { "1422450" }, new[] { "deadlock.exe", "project8.exe" }, false),
            ("Roblox", Array.Empty<string>(), new[] { "RobloxPlayerBeta.exe" }, false),
            ("VALORANT", Array.Empty<string>(), new[] { "VALORANT.exe", "VALORANT-Win64-Shipping.exe" }, true),
            ("League of Legends", Array.Empty<string>(), new[] { "League of Legends.exe", "LeagueClient.exe" }, true),
            ("Call of Duty", new[] { "1938090", "1962663", "2933620" },
                new[] { "cod.exe", "ModernWarfare.exe", "BlackOpsColdWar.exe", "BlackOps4.exe", "BlackOps3.exe", "s2_mp64_ship.exe", "iw7_ship.exe" }, false),
            ("Fortnite", Array.Empty<string>(), new[] { "FortniteClient-Win64-Shipping.exe", "FortniteClient-Win64-Shipping_EAC.exe",
                "FortniteClient-Win64-Shipping_BE.exe", "FortniteClient-Win64-Shipping_EAC_EOS.exe", "FortniteLauncher.exe" }, false),
            ("Apex Legends", new[] { "1172470" }, new[] { "r5apex.exe", "r5apex_dx12.exe" }, false),
            ("PUBG: BATTLEGROUNDS", new[] { "578080" }, new[] { "TslGame.exe" }, false),
            ("Rainbow Six Siege", new[] { "359550" }, new[] { "RainbowSix.exe", "RainbowSix_BE.exe", "RainbowSix_Vulkan.exe" }, false),
            ("Destiny 2", new[] { "1085660" }, new[] { "destiny2.exe" }, false),
            ("EA SPORTS FC", new[] { "2195250", "2669320" }, new[] { "FC24.exe", "FC25.exe", "FC26.exe" }, false),
            ("Genshin Impact", Array.Empty<string>(), new[] { "GenshinImpact.exe", "YuanShen.exe" }, false),
            ("Honkai: Star Rail", Array.Empty<string>(), new[] { "StarRail.exe" }, false),
            ("Zenless Zone Zero", Array.Empty<string>(), new[] { "ZenlessZoneZero.exe" }, false),
            ("Forza Horizon 5", new[] { "1551360" }, new[] { "ForzaHorizon5.exe" }, false),
            ("Forza Horizon 6", Array.Empty<string>(), new[] { "ForzaHorizon6.exe" }, false),
            ("Escape from Tarkov", Array.Empty<string>(), new[] { "EscapeFromTarkov.exe" }, false),
            ("Rust", new[] { "252490" }, new[] { "RustClient.exe" }, false),
            ("Grand Theft Auto V", new[] { "271590", "3240220" }, new[] { "GTA5.exe", "GTA5_Enhanced.exe", "PlayGTAV.exe" }, false),
        };

        /// <summary>The bundled list's entry for a game, by its Steam app id or its program's file name, or null.</summary>
        public static (string Name, bool Riot)? ListEntry(GameSource source, string sourceId, string? program)
        {
            string? file = program != null ? Path.GetFileName(program) : null;
            foreach (var entry in Protected)
            {
                if (source == GameSource.Steam && entry.SteamIds.Contains(sourceId)) return (entry.Name, entry.Riot);
                if (file != null && entry.Programs.Any(p => Is(p, file))) return (entry.Name, entry.Riot);
            }
            return null;
        }

        /// <summary>A Riot game: on the list as one, or installed under a "Riot Games" folder.</summary>
        public static bool IsRiotGame(AntiCheatFacts f) =>
            ListEntry(f.Source, f.SourceId, f.Program) is { Riot: true }
            || (f.Folder != null && f.Folder.Replace('/', '\\').Split('\\').Any(part => Is(part, "Riot Games")));

        // ── The rule ──────────────────────────────────────────────

        /// <summary>The verdict for one game, from its facts (the steps in the class's summary, in order).</summary>
        public static AntiCheatVerdict Decide(AntiCheatFacts f)
        {
            if (f.PlayerMark) return new(true, null, AntiCheatFact.PlayerMark);
            if (ListEntry(f.Source, f.SourceId, f.Program) is { } listed) return new(true, listed.Name, AntiCheatFact.BundledList);
            switch (f.Files.Outcome)
            {
                case FolderOutcome.Found: return new(true, f.Files.Name, AntiCheatFact.Files, f.Files.Match);
                case FolderOutcome.Unreadable: return new(true, null, AntiCheatFact.FolderUnreadable, f.Folder);
                case FolderOutcome.Unknown: return new(true, null, AntiCheatFact.FolderUnknown);
            }
            bool riot = IsRiotGame(f);
            foreach (var process in f.Processes)
                if (MatchProcess(process, riot) is string running) return new(true, running, AntiCheatFact.Process, process);
            if (f.Modules != null)
                foreach (var module in f.Modules)
                    if (MatchModule(module) is string loaded) return new(true, loaded, AntiCheatFact.Modules, module);
            return AntiCheatVerdict.Allow;
        }

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static bool Starts(string a, string prefix) => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        private static bool Has(string a, string part) => a.Contains(part, StringComparison.OrdinalIgnoreCase);
    }
}
