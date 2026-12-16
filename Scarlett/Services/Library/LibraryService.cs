using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The merged game library. Loads instantly from a cache, then re-scans the stores in the background,
    /// and re-scans again whenever store install folders change.
    /// </summary>
    public static class LibraryService
    {
        private static readonly string CachePath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "library.json");
        private static readonly string PlayedPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "played.json");

        private static List<Game> _games = new();
        private static Dictionary<string, long> _played = new(); // our own launch times, key → unix seconds
        private static readonly SemaphoreSlim _scanLock = new(1, 1);
        private static readonly List<FileSystemWatcher> _watchers = new();
        private static Timer? _debounce;

        /// <summary>
        /// Raised after the library changes, on whichever thread changed it: a pool thread for a rescan after a store's
        /// folders changed, the UI thread for most of the player's own changes. The host event bus listens from the start
        /// (library.changed).
        /// </summary>
        public static event Action? Changed = HostApi.HostEvents.LibraryChanged;

        /// <summary>Every game: scanned from stores, plus ones added by hand and emulated games.</summary>
        public static IReadOnlyList<Game> Games => Current().Games;

        /// <summary>Apps (Library → Apps): software installed through Steam, plus apps added by hand.</summary>
        public static IReadOnlyList<Game> Apps => Current().Apps;

        public static bool IsHidden(Game g) => SettingsStore.Data.HiddenGames.Contains(g.Key);

        /// <summary>Games and apps you hid, by name.</summary>
        public static IReadOnlyList<Game> Hidden => Current().Hidden;

        // ── The lists, kept until the library changes ──────────────────
        //
        // Games, Apps and Hidden are asked for many times a second (the Library on every press, Game Pass on every visit,
        // the power and controller services as games start), and each used to copy the whole library and name every
        // game again, which looks at the registry and Steam's files. They are now made once per change and handed out
        // read-only until then. A change is: the generation, bumped after anything here changes the library (a scan, a
        // game added, removed, hidden, renamed or launched); the counts of the hand-added and emulated lists and of the
        // hidden and renamed games, which catch a change made without going through here; and the names' version
        // (GameDisplayName: the language and Steam's appinfo.vdf).

        private static long _generation;
        private static volatile Lists? _lists;
        private static readonly object ListsGate = new();

        /// <summary>What the lists were made from (see above): equal inputs make equal lists.</summary>
        private readonly record struct ListInputs(long Generation, long Names, int Manual, int Emulated, int Hidden, int Renamed);

        private sealed record Lists(ListInputs From, IReadOnlyList<Game> Games, IReadOnlyList<Game> Apps, IReadOnlyList<Game> Hidden);

        private static ListInputs Inputs()
        {
            var settings = SettingsStore.Data;
            return new ListInputs(Interlocked.Read(ref _generation), GameDisplayName.Version(), ManualLibrary.Entries.Count,
                EmulatedLibrary.Entries.Count, settings.HiddenGames.Count, settings.GameNames.Count);
        }

        private static Lists Current()
        {
            var inputs = Inputs();
            if (_lists is { } lists && lists.From == inputs) return lists;
            lock (ListsGate)
            {
                // Another thread may have made them while this one waited.
                inputs = Inputs();
                if (_lists is { } made && made.From == inputs) return made;
                // Tagged with the inputs read before making them: a change while they're made shows on the next call.
                var scanned = _games;
                var all = scanned.Concat(ManualLibrary.Entries).Concat(EmulatedLibrary.Entries).ToList();
                GameNames.Apply(all);
                var games = scanned.Where(g => !g.IsApp).Concat(ManualLibrary.Entries.Where(e => !e.IsApp)).Concat(EmulatedLibrary.Entries).ToList();
                var apps = scanned.Where(g => g.IsApp).Concat(ManualLibrary.Entries.Where(e => e.IsApp)).ToList();
                var hidden = all.Where(IsHidden).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                var fresh = new Lists(inputs, games.AsReadOnly(), apps.AsReadOnly(), hidden.AsReadOnly());
                _lists = fresh;
                return fresh;
            }
        }

        /// <summary>The library changed: the lists are made again the next time they're asked for, and whoever listens hears.</summary>
        private static void Notify()
        {
            Interlocked.Increment(ref _generation);
            Changed?.Invoke();
        }

        /// <summary>Hide games or apps from Home and the Library (or show them again).</summary>
        public static void SetHidden(IEnumerable<Game> games, bool hidden)
        {
            var list = SettingsStore.Data.HiddenGames;
            foreach (var g in games)
            {
                list.Remove(g.Key);
                if (hidden) list.Add(g.Key);
            }
            SettingsStore.Save();
            Notify();
        }

        /// <summary>Rename games (null = back to the store's name). Kept across refreshes.</summary>
        public static void Rename(IEnumerable<Game> games, string? name)
        {
            foreach (var g in games) GameNames.Set(g, name);
            Save();
            Notify();
        }

        public static IEnumerable<Game> Recent => Games
            .Where(g => !IsHidden(g))
            .OrderByDescending(g => g.LastPlayed)
            .ThenByDescending(g => g.Added);

        public static Game AddManual(string name, LaunchKind kind, string target, bool isApp)
        {
            var g = ManualLibrary.Add(name, kind, target, isApp);
            Notify();
            return g;
        }

        /// <summary>Start a game or app you added by hand with another program. Everything else about it is kept.</summary>
        public static void ChangeManualProgram(Game g, LaunchKind kind, string target)
        {
            ManualLibrary.SetProgram(g.Key, kind, target);
            Notify();
        }

        /// <summary>Add a game file you picked, started with the emulator you picked.</summary>
        internal static Game AddEmulatedByHand(string name, EmuPlatform platform, string rom, string emulator, EmulatorCommand command)
        {
            var game = EmulatedLibrary.AddByHand(name, platform, rom, emulator, command);
            Notify();
            return game;
        }

        /// <summary>Add emulated games found on this device. Returns how many were new.</summary>
        internal static int AddEmulated(IEnumerable<FoundRom> roms)
        {
            int added = EmulatedLibrary.Add(roms);
            if (added > 0) Notify();
            return added;
        }

        /// <summary>Take a game you added (by hand, or an emulated one) out of the library. Its files are left alone.</summary>
        public static void RemoveManual(Game g)
        {
            ManualLibrary.Remove(g.Key);
            EmulatedLibrary.Remove(g.Key);
            if (SettingsStore.Data.GameLaunchOptions.Remove(g.Key)) SettingsStore.Save();
            Notify();
        }

        /// <summary>Re-scan and always notify (used after settings change which stores are scanned).</summary>
        public static async Task ForceRefreshAsync()
        {
            await RefreshAsync();
            Notify();
        }

        public static void LoadCache()
        {
            try
            {
                if (File.Exists(PlayedPath))
                    _played = JsonSerializer.Deserialize(File.ReadAllText(PlayedPath), ScarlettJsonContext.Default.DictionaryStringInt64) ?? new();
                if (File.Exists(CachePath))
                    _games = JsonSerializer.Deserialize(File.ReadAllText(CachePath), ScarlettJsonContext.Default.ListGame) ?? new();
                GameNames.Apply(_games);
                foreach (var m in ManualLibrary.Entries.Concat(EmulatedLibrary.Entries))
                    if (_played.TryGetValue(m.Key, out var t)) m.LastPlayed = t;
                Interlocked.Increment(ref _generation);
                DebugLogger.Log($"[Library] cache loaded: {_games.Count} games");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] cache load failed: {ex.Message}");
            }
        }

        public static async Task RefreshAsync()
        {
            if (DevPreview.FrozenHome) return; // demo recording: keep the copied library
            if (!await _scanLock.WaitAsync(0)) return; // a scan is already running
            try
            {
                var sw = Stopwatch.StartNew();
                var scanned = await Task.Run(GameSources.ScanAll);
                GameDisplayName.Recheck(); // name the scan from Steam's file as it is now
                GameNames.Apply(scanned);
                foreach (var g in scanned)
                    if (_played.TryGetValue(g.Key, out var ours) && ours > g.LastPlayed) g.LastPlayed = ours;

                bool changed = !SameLibrary(_games, scanned);
                _games = scanned;
                Interlocked.Increment(ref _generation); // new objects even when nothing changed: the lists hand these out
                DebugLogger.Log($"[Library] scan done in {sw.ElapsedMilliseconds} ms: {scanned.Count} games, changed={changed}");
                if (changed)
                {
                    Save();
                    Notify();
                }
                EnsureWatchers();
            }
            finally
            {
                _scanLock.Release();
            }
        }

        /// <summary>
        /// Start a game or app. Returns the process Windows started for it when there is one (a program, batch file or
        /// shortcut started directly), so the loading screen can follow what that process starts.
        /// </summary>
        /// <param name="say">Tells the loading screen a step before the game starts (signing Steam in to the game's account).</param>
        public static async Task<int?> LaunchAsync(Game game, Action<string>? say = null)
        {
            var options = GameLaunchOptions.Get(game);
            if (options != null && !GameLaunchOptions.Supports(game))
                throw new InvalidOperationException(L10n.Get("LaunchOptionsUnavailable"));
            if (EmulatedLibrary.Problem(game) != null)
            {
                // The emulator may have moved, or an update may have renamed its program: look for it again first.
                await EmulatedLibrary.FindAgainAsync(game);
                if (EmulatedLibrary.Problem(game) is string problem) throw new InvalidOperationException(problem);
            }
            // A Steam game with an account of its own (Options → Steam account): Steam is signed in to it first.
            if (SteamAccountSwitch.SwitchFor(game) is { } account)
            {
                say?.Invoke(L10n.Format("SigningInToSteamAs0", account.Shown));
                await SteamAccountSwitch.SwitchAsync(account);
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _played[game.Key] = now;
            game.LastPlayed = now;
            foreach (var m in ManualLibrary.Entries.Concat(EmulatedLibrary.Entries)) if (m.Key == game.Key) m.LastPlayed = now;
            Save();
            DebugLogger.Log($"[Library] launch {game.Key} via {game.LaunchKind}: {game.LaunchTarget}");
            PlayStats.Started(game, viaLegendary: game.Source == GameSource.Epic && Downloads.Legendary.IsInstalled);

            if (game.Source == GameSource.Epic && Downloads.Legendary.IsInstalled)
            {
                // Legendary handles Epic's online sign-in for the game without opening the Epic launcher.
                if (options != null)
                {
                    var result = await Downloads.Legendary.RunAsync(GameLaunchOptions.LegendaryCommand(game, options));
                    if (result.Code != 0) throw new InvalidOperationException(L10n.Get("LegendaryLaunchOptionsFailed"));
                    Notify();
                    return null;
                }
                _ = Downloads.Legendary.RunAsync($"launch {game.SourceId}").ContinueWith(t =>
                {
                    if (t.IsFaulted || t.Result.Code != 0)
                    {
                        DebugLogger.Log("[Library] Legendary launch failed");
                        if (game.LaunchKind == LaunchKind.Uri)
                            _ = Windows.System.Launcher.LaunchUriAsync(new Uri(game.LaunchTarget));
                    }
                });
                Notify();
                return null;
            }

            int? started = null;
            switch (game.LaunchKind)
            {
                case LaunchKind.Uri when options != null && GameLaunchOptions.SteamAppId(game) is uint appId:
                    string steam = GameSources.SteamPath() ?? throw new InvalidOperationException(L10n.Get("SteamLaunchOptionsUnavailable"));
                    Process.Start(GameLaunchOptions.Steam(Downloads.SteamInstaller.SteamExe(steam), appId, options))?.Dispose();
                    break;
                case LaunchKind.Uri:
                    await Windows.System.Launcher.LaunchUriAsync(new Uri(game.LaunchTarget));
                    break;
                case LaunchKind.Aumid when options != null:
                    GameLaunchOptions.ActivatePackagedApp(game.LaunchTarget, options);
                    break;
                case LaunchKind.Aumid:
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + game.LaunchTarget) { UseShellExecute = true });
                    break;
                case LaunchKind.Exe:
                    // GOG games can start through GOG Galaxy instead, which syncs their cloud saves (Settings →
                    // Library → GOG), when the player turned that on. Galaxy can't pass on arguments, so the game's
                    // saved options don't apply to that launch — the trace says so.
                    // A game Heroic installed has no GOG record, so Galaxy doesn't know it: it starts directly.
                    if (SettingsStore.Data.LaunchGogViaGalaxy && game.Source == GameSource.Gog)
                    {
                        string? galaxy = GogGalaxy.ClientPath();
                        bool known = GogInstalls.HasRecord(game.SourceId);
                        if (galaxy != null && known && GogGalaxy.Launches(game, galaxy))
                        {
                            DebugLogger.Log($"[Library] launch {game.Key} via GOG Galaxy"
                                + (options is { Length: > 0 } saved ? $" (not passing on its saved options: {saved})" : "")
                                + $": {game.LaunchTarget}");
                            Process.Start(new ProcessStartInfo(galaxy, GogGalaxy.RunGameArguments(game.SourceId, game.InstallDir))
                                { UseShellExecute = true })?.Dispose();
                            break;
                        }
                        DebugLogger.Log(galaxy == null
                            ? $"[Library] launch {game.Key}: GOG Galaxy launch is on, but Galaxy isn't installed; starting directly"
                            : !known
                            ? $"[Library] launch {game.Key}: not installed through GOG Galaxy or GOG's installer; starting directly"
                            : $"[Library] launch {game.Key}: GOG Galaxy can't pass on this game's launch arguments; starting directly");
                    }
                    using (var process = Process.Start(GameLaunchOptions.Executable(game, options)))
                    {
                        try { started = process?.Id; }
                        catch (InvalidOperationException) { } // already gone
                    }
                    break;
            }
            Notify();
            return started;
        }

        /// <summary>
        /// Note the program a game or app added by hand turned out to run as (see <see cref="Game.RunsAs"/>), so it's
        /// recognised from now on: for the in-game menu, time played, and closing it.
        /// </summary>
        public static void RememberProgram(Game game, string program)
        {
            if (game.Source != GameSource.Manual || string.Equals(game.RunsAs, program, StringComparison.OrdinalIgnoreCase)) return;
            game.RunsAs = program;
            ManualLibrary.SetRunsAs(game.Key, program);
            DebugLogger.Log($"[Library] {game.Key} runs as {program}");
            Notify();
        }


        private static void Save()
        {
            try
            {
                File.WriteAllText(CachePath, JsonSerializer.Serialize(_games, ScarlettJsonContext.Default.ListGame));
                File.WriteAllText(PlayedPath, JsonSerializer.Serialize(_played, ScarlettJsonContext.Default.DictionaryStringInt64));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] save failed: {ex.Message}");
            }
        }

        private static bool SameLibrary(List<Game> a, List<Game> b) =>
            a.Count == b.Count &&
            a.Select(g => g.Key + "|" + g.Name + "|" + g.StoreName + "|" + g.LastPlayed + "|" + g.LocalCover + "|" + g.LocalLandscape + "|" + g.LocalHero + "|" + g.LocalLogo).OrderBy(s => s)
             .SequenceEqual(b.Select(g => g.Key + "|" + g.Name + "|" + g.StoreName + "|" + g.LastPlayed + "|" + g.LocalCover + "|" + g.LocalLandscape + "|" + g.LocalHero + "|" + g.LocalLogo).OrderBy(s => s));

        /// <summary>Watch store folders so installs/uninstalls show up without a restart.</summary>
        private static void EnsureWatchers()
        {
            if (_watchers.Count > 0) return;
            var targets = new List<(string dir, string filter)>();
            foreach (var d in GameSources.SteamAppsFolders()) targets.Add((d, "appmanifest_*.acf"));
            targets.Add((GameSources.EpicManifestDir, "*.item"));
            targets.Add((EpicNewLauncher.DataDir, EpicNewLauncher.InstallLog));
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                targets.Add((Path.Combine(drive.RootDirectory.FullName, "XboxGames"), "*"));

            foreach (var (dir, filter) in targets)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var w = new FileSystemWatcher(dir, filter)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                        IncludeSubdirectories = false,
                    };
                    w.Changed += OnStoreChanged;
                    w.Created += OnStoreChanged;
                    w.Deleted += OnStoreChanged;
                    w.Renamed += OnStoreChanged;
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Library] watch {dir} failed: {ex.Message}");
                }
            }
            DebugLogger.Log($"[Library] watching {_watchers.Count} folders");
        }

        private static void OnStoreChanged(object sender, FileSystemEventArgs e)
        {
            // Installs touch many files; wait for things to settle before re-scanning.
            _debounce?.Dispose();
            _debounce = new Timer(_ => _ = RefreshAsync(), null, TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
        }
    }
}
