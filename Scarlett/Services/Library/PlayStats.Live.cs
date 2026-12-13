using Microsoft.UI.Dispatching;
using Scarlett.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    // The record of unlocks (achievements.json), and the live check while a game runs. What counts as new, and what the
    // record keeps, is decided in AchievementRules.cs; this reads the stores and the files at the right times.
    internal static partial class PlayStats
    {
        private static readonly string LedgerPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "achievements.json");
        private static readonly object _ledgerLock = new();
        private static AchievementLedgerData? _ledger;

        /// <summary>
        /// An achievement unlocked while its game runs: the game, the achievement, and whether Scarlett shows its own
        /// pop-up for it (the Achievement pop-ups setting and the store's own overlay). Raised on any thread.
        /// </summary>
        public static event Action<Game, Achievement, bool>? LiveUnlocked;

        /// <summary>The record, read from disk on first use. Only under <see cref="_ledgerLock"/>.</summary>
        private static AchievementLedgerData Ledger => _ledger ??= LoadLedger();

        private static AchievementLedgerData LoadLedger()
        {
            try
            {
                if (File.Exists(LedgerPath))
                    return JsonSerializer.Deserialize(File.ReadAllText(LedgerPath), ScarlettJsonContext.Default.AchievementLedgerData) ?? new();
            }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] read {Path.GetFileName(LedgerPath)} failed: {ex.Message}"); }
            return new();
        }

        /// <summary>Written whole to a second file first, so the record is never left half-written. Under <see cref="_ledgerLock"/>.</summary>
        private static void SaveLedger()
        {
            try
            {
                var temp = LedgerPath + ".new";
                File.WriteAllText(temp, JsonSerializer.Serialize(Ledger, ScarlettJsonContext.Default.AchievementLedgerData));
                File.Move(temp, LedgerPath, overwrite: true);
            }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] save {Path.GetFileName(LedgerPath)} failed: {ex.Message}"); }
        }

        private static string SteamLedgerAccount(string account) => "steam:" + account;
        private static string XboxLedgerAccount(string xuid) => "xbox:" + xuid;

        /// <summary>
        /// Where the record keeps a game's unlocks: "steam:&lt;app id&gt;" (Steam shortcuts too), "epic:&lt;AppName&gt;" or
        /// "xbox:&lt;package family name&gt;".
        /// </summary>
        public static string? AchievementKey(Game g) => g.Source switch
        {
            GameSource.Epic => "epic:" + g.SourceId,
            GameSource.Xbox => "xbox:" + g.SourceId,
            _ => SteamApp(g) is string app ? "steam:" + app : null,
        };

        /// <summary>
        /// A read of a game's list, added to the record. While the game is being watched the watch looks at it first, so
        /// an unlock seen this way during play still counts as live.
        /// </summary>
        private static void Record(string account, string gameKey, string gameName, List<Achievement> list, string how)
        {
            if (_watches.TryGetValue(gameKey, out var watch) && (watch.Account ?? account) == account)
            {
                watch.Account ??= account;
                Check(watch, list, how);
                return;
            }
            Import(account, gameKey, gameName, list, save: true);
        }

        /// <summary>Add what a read shows to the record; returns how many unlocks were new to it.</summary>
        private static int Import(string account, string gameKey, string gameName, List<Achievement> list, bool save)
        {
            int added;
            lock (_ledgerLock)
            {
                added = AchievementLedger.Merge(Ledger, account, gameKey, gameName, list, AchievementLedger.Import, DateTimeOffset.UtcNow, out bool changed).Count;
                if (changed && save) SaveLedger();
            }
            if (added > 0 && save) DebugLogger.Log($"[Achievements] {gameName}: {added} unlock{(added == 1 ? "" : "s")} added to the record");
            return added;
        }

        // ── Reading the record ─────────────────────────────────────────

        /// <summary>The newest unlocks first, for whoever plays here now.</summary>
        public static List<AchievementUnlock> RecentUnlocks(int max)
        {
            var accounts = CurrentAccounts();
            lock (_ledgerLock) return AchievementLedger.Recent(Ledger, accounts, max);
        }

        /// <summary>Every game with an unlock in the record, for whoever plays here now, the latest first.</summary>
        public static List<AchievementGameSummary> AchievementGames()
        {
            var accounts = CurrentAccounts();
            lock (_ledgerLock) return AchievementLedger.Games(Ledger, accounts);
        }

        /// <summary>
        /// The record's accounts of whoever plays here now: Steam's signed-in account, Legendary's Epic account and the
        /// Xbox account signed in in Settings. With none known, none: every account counts then.
        /// </summary>
        private static List<string> CurrentAccounts()
        {
            // The Library builds its Achievements page on every search key: look for the accounts again only now and then.
            if (_accounts is { } cached && Environment.TickCount64 - cached.At < 30_000) return cached.List;
            var accounts = new List<string>();
            try
            {
                if (SteamAccount() is string steam) accounts.Add(SteamLedgerAccount(steam));
                if (EpicAccountId() is string epic) accounts.Add("epic:" + epic);
                if (XboxFriends.Xuid is string xbox) accounts.Add(XboxLedgerAccount(xbox));
            }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] accounts: {ex.Message}"); }
            _accounts = (Environment.TickCount64, accounts);
            return accounts;
        }

        private static (long At, List<string> List)? _accounts;

        /// <summary>Legendary's Epic account, read from its sign-in file without renewing anything.</summary>
        private static string? EpicAccountId()
        {
            var file = Path.Combine(Downloads.Legendary.ConfigDir, "user.json");
            if (!File.Exists(file)) return null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                return doc.RootElement.TryGetProperty("account_id", out var a) && a.GetString() is { Length: > 0 } account ? account : null;
            }
            catch (Exception) { return null; }
        }

        // ── Importing Steam's cache ────────────────────────────────────

        /// <summary>
        /// Once, a little after start (the library is in by then, for the games' names): every Steam game whose stats this
        /// account has cached on this PC goes into the record. Local files only; no network.
        /// </summary>
        private static void ScheduleSteamImport(DispatcherQueue dispatcher)
        {
            var timer = _importTimer = dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(20);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                _importTimer = null;
                var names = new Dictionary<string, string>();
                foreach (var g in LibraryService.Games)
                    if (SteamApp(g) is string app) names.TryAdd(app, g.Name);
                _ = Task.Run(() => ImportSteamCache(names));
            };
            timer.Start();
        }

        /// <summary>Held until it fires, so it isn't collected first.</summary>
        private static DispatcherQueueTimer? _importTimer;

        private static void ImportSteamCache(Dictionary<string, string> names)
        {
            try
            {
                if (GameSources.SteamPath() is not string steam || SteamAccount() is not string account) return;
                var dir = Path.Combine(steam, "appcache", "stats");
                if (!Directory.Exists(dir)) return;
                var started = DateTimeOffset.UtcNow;
                DateTimeOffset? since;
                lock (_ledgerLock) since = Ledger.Accounts.GetValueOrDefault(SteamLedgerAccount(account))?.SteamImportedAt;
                string prefix = $"UserGameStats_{account}_";
                int games = 0, added = 0, skipped = 0;
                foreach (var file in Directory.EnumerateFiles(dir, prefix + "*.bin"))
                {
                    string app = Path.GetFileNameWithoutExtension(file)[prefix.Length..];
                    if (app.Length == 0 || !app.All(char.IsAsciiDigit)) continue;
                    var schema = Path.Combine(dir, $"UserGameStatsSchema_{app}.bin");
                    if (!File.Exists(schema)) continue;
                    try
                    {
                        var stamp = SteamStamp(schema, file);
                        // Read at an earlier start and not changed since (a minute's leeway for a write as it was read).
                        if (since is DateTimeOffset last && stamp < last.UtcDateTime - TimeSpan.FromMinutes(1)) { skipped++; continue; }
                        var (list, schemaName) = ReadSteam(app, schema, file);
                        // Known for Home and the Achievements page, but checked again on the next look.
                        _achievementCache[app] = (stamp, Environment.TickCount64 - AchievementRecheckMs, list);
                        if (list == null) continue;
                        games++;
                        added += Import(SteamLedgerAccount(account), "steam:" + app, names.GetValueOrDefault(app) ?? schemaName ?? "", list, save: false);
                    }
                    catch (Exception ex) { DebugLogger.Log($"[Achievements] Steam {app}: {ex.Message}"); }
                }
                lock (_ledgerLock)
                {
                    var player = Ledger.Accounts.TryGetValue(SteamLedgerAccount(account), out var known) ? known : Ledger.Accounts[SteamLedgerAccount(account)] = new();
                    player.SteamImportedAt = started;
                    SaveLedger();
                }
                DebugLogger.Log($"[Achievements] Steam import: {games} games read ({skipped} unchanged since the last import), {added} unlock{(added == 1 ? "" : "s")} added to the record");
                if (added > 0) Changed?.Invoke();
            }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] Steam import failed: {ex.Message}"); }
        }

        // ── Live unlocks ───────────────────────────────────────────────

        /// <summary>
        /// A game being watched for unlocks while it runs. Steam: its stats file (Steam rewrites it, though maybe not the
        /// moment an achievement unlocks) and Steam's Web API every minute. Epic and Xbox: your unlocks every minute.
        /// </summary>
        private sealed class Watch
        {
            public required Game Game;
            public required string GameKey, App;
            public required WatchedStore Store;
            public bool ViaLegendary, Ended;
            public DateTimeOffset Started = DateTimeOffset.UtcNow;
            /// <summary>The record's account: known at once for Steam and Xbox, after the first answer for Epic.</summary>
            public string? Account;
            /// <summary>What was unlocked when the session started, and every unlock seen since. Null until the first read.</summary>
            public HashSet<string>? Known;
            public FileSystemWatcher? Files;
            public Timer? Poll, Debounce;
            public bool WebApiOff, WebApiNoted, WebApiWorked;
            public int Polling, LiveCount;
        }

        private enum WatchedStore { Steam, Epic, Xbox }

        private static readonly ConcurrentDictionary<string, Watch> _watches = new();
        private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(60);
        private const int FileSettleMs = 400, FileRetryMs = 500;

        /// <summary>A game session started: watch it for unlocks until it ends. Nothing is checked while no game runs.</summary>
        private static void BeginWatch(Game g, bool viaLegendary)
        {
            // A safe start (SafeStart): no live checks or pop-ups this run; play time is still counted, and the record
            // picks the unlocks up from the stores later.
            if (SafeStart.Active || g.IsApp || AchievementKey(g) is not string key) return;
            // Steam shortcuts are Steam's (AchievementKey gives them Steam's key).
            var store = g.Source switch { GameSource.Epic => WatchedStore.Epic, GameSource.Xbox => WatchedStore.Xbox, _ => WatchedStore.Steam };
            // Signed out of Xbox: nothing to ask, so no watch.
            if (store == WatchedStore.Xbox && !XboxFriends.SignedIn) return;
            var watch = new Watch { Game = g, GameKey = key, App = key[(key.IndexOf(':') + 1)..], Store = store, ViaLegendary = viaLegendary };
            if (!_watches.TryAdd(key, watch)) return;
            string how = store switch
            {
                WatchedStore.Steam => "Steam stats file, Steam Web API every minute",
                WatchedStore.Epic => "Epic every minute",
                _ => "Xbox every minute",
            };
            DebugLogger.Log($"[Achievements] watching {g.Name} for unlocks ({how}; pop-ups {(PopupFor(watch) ? "on" : "off")})");
            _ = Task.Run(() => StartWatchAsync(watch));
        }

        private static async Task StartWatchAsync(Watch w)
        {
            try
            {
                // Epic and Xbox: the first answer is the snapshot (see Check). Without one (offline at the start), the
                // first minute's answer becomes it.
                switch (w.Store)
                {
                    case WatchedStore.Steam:
                        StartSteamWatch(w);
                        break;
                    case WatchedStore.Epic:
                        if (await FetchEpicAchievementsAsync(w.Game, how: "Epic, at the start") is { } list) _epic[w.App] = (DateTime.UtcNow, list);
                        break;
                    case WatchedStore.Xbox:
                        if (XboxFriends.Xuid is not string xuid) break;
                        lock (w) w.Account ??= XboxLedgerAccount(xuid);
                        if (await FetchXboxAchievementsAsync(w.Game, xuid, how: "Xbox, at the start") is { } xboxList) _xbox[w.App] = (xuid, DateTime.UtcNow, xboxList);
                        break;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] watching {w.Game.Name}: {ex.GetType().Name} {ex.Message}"); }
            // Checked every minute even when the first read failed, so a network that comes back still counts.
            lock (w)
                if (!w.Ended) w.Poll = new Timer(_ => _ = PollAsync(w), null, PollEvery, PollEvery);
        }

        private static void StartSteamWatch(Watch w)
        {
            if (SteamStatsFiles(w.App) is not var (account, schema, mine)) { DebugLogger.Log($"[Achievements] {w.Game.Name}: no Steam account found; not watched"); return; }
            w.Account = SteamLedgerAccount(account);
            List<Achievement>? list = null;
            if (File.Exists(schema))
                try { list = ReadSteamAchievements(w.App, schema, mine); }
                catch (Exception ex) { DebugLogger.Log($"[Achievements] Steam {w.App}: {ex.Message}"); }
            if (list != null) Check(w, list, "Steam stats file, at the start");
            else lock (w) lock (_ledgerLock) w.Known ??= new HashSet<string>(AchievementLedger.UnlockedIds(Ledger, w.Account, w.GameKey));

            var dir = Path.GetDirectoryName(mine)!;
            if (!Directory.Exists(dir)) return;
            lock (w)
            {
                if (w.Ended) return;
                w.Debounce = new Timer(_ => ReadSteamFile(w));
                w.Files = new FileSystemWatcher(dir, Path.GetFileName(mine))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                };
                // Steam may write the file in more than one go: read it once it has been quiet for a moment.
                FileSystemEventHandler changed = (_, _) => { lock (w) if (!w.Ended) w.Debounce?.Change(FileSettleMs, Timeout.Infinite); };
                w.Files.Changed += changed;
                w.Files.Created += changed;
                w.Files.Renamed += (_, _) => changed(null!, null!);
                w.Files.EnableRaisingEvents = true;
            }
        }

        /// <summary>The stats file changed. It may still be mid-write: a read that fails is tried once more shortly after.</summary>
        private static void ReadSteamFile(Watch w)
        {
            if (w.Ended || SteamStatsFiles(w.App) is not var (_, schema, mine) || !File.Exists(schema)) return;
            List<Achievement>? list;
            try { list = ReadSteamAchievements(w.App, schema, mine); }
            catch (Exception first)
            {
                DebugLogger.Log($"[Achievements] Steam {w.App}: the stats file couldn't be read ({first.Message}); trying again");
                Thread.Sleep(FileRetryMs);
                try { list = ReadSteamAchievements(w.App, schema, mine); }
                catch (Exception ex) { DebugLogger.Log($"[Achievements] Steam {w.App}: {ex.Message}"); return; }
            }
            if (list == null) return;
            _achievementCache[w.App] = (SteamStamp(schema, mine), Environment.TickCount64, list);
            Check(w, list, "Steam stats file");
        }

        /// <summary>Once a minute while the game runs (and isn't frozen by Quick Resume).</summary>
        private static async Task PollAsync(Watch w)
        {
            if (w.Ended || Interlocked.Exchange(ref w.Polling, 1) == 1) return;
            try
            {
                if (QuickResume.IsSuspended(w.Game.Key)) return;
                switch (w.Store)
                {
                    case WatchedStore.Steam:
                        await PollSteamWebApiAsync(w);
                        break;
                    case WatchedStore.Epic:
                        if (await FetchEpicAchievementsAsync(w.Game, definitionsKnown: true, how: "Epic, every minute") is { } list) _epic[w.App] = (DateTime.UtcNow, list);
                        break;
                    case WatchedStore.Xbox:
                        if (XboxFriends.Xuid is string xuid && await FetchXboxAchievementsAsync(w.Game, xuid, how: "Xbox, every minute", log: false) is { } xboxList)
                            _xbox[w.App] = (xuid, DateTime.UtcNow, xboxList);
                        break;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] checking {w.Game.Name}: {ex.GetType().Name} {ex.Message}"); }
            finally { Volatile.Write(ref w.Polling, 0); }
        }

        /// <summary>
        /// Steam's Web API knows of an unlock as soon as Steam's servers do, which may be before the stats file changes.
        /// Only with a Web API token already at hand: a check once a minute mustn't renew the sign-in in a browser.
        /// </summary>
        private static async Task PollSteamWebApiAsync(Watch w)
        {
            if (w.WebApiOff || w.Account is not string account || SteamAchievementData.SteamId64(account["steam:".Length..]) is not string steamId) return;
            if (!SteamCommunity.HasUsableToken(steamId))
            {
                if (!w.WebApiNoted) DebugLogger.Log($"[Achievements] {w.Game.Name}: no Steam Web API token at hand; only the stats file is watched");
                w.WebApiNoted = true;
                return;
            }
            var result = await SteamCommunity.WebApiAsync(steamId, token => new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,
                $"https://api.steampowered.com/ISteamUserStats/GetPlayerAchievements/v1/?appid={w.App}&steamid={steamId}&access_token={Uri.EscapeDataString(token)}"));
            if (result.Status != SteamCommunity.WebApiStatus.Ok)
            {
                // A network failure may pass; anything else (refused, no stats for this game) won't within this session.
                if (result.Status != SteamCommunity.WebApiStatus.Failed) w.WebApiOff = true;
                DebugLogger.Log($"[Achievements] {w.Game.Name}: Steam Web API check failed ({result.Detail}){(w.WebApiOff ? "; not asked again this session" : "")}");
                return;
            }
            if (SteamAchievementData.ParsePlayerAchievements(result.Body ?? "") is not { } unlocked)
            {
                w.WebApiOff = true;
                DebugLogger.Log($"[Achievements] {w.Game.Name}: Steam Web API gave no achievements (private game details?); not asked again this session");
                return;
            }
            if (!w.WebApiWorked) DebugLogger.Log($"[Achievements] {w.Game.Name}: Steam Web API check works ({unlocked.Count} unlocked)");
            w.WebApiWorked = true;
            List<Achievement>? definitions = _achievementCache.TryGetValue(w.App, out var hit) ? hit.List : null;
            if (definitions == null && SteamStatsFiles(w.App) is var (_, schema, mine) && File.Exists(schema)) definitions = ReadSteamAchievements(w.App, schema, mine);
            if (definitions != null) Check(w, LiveUnlocks.WithUnlocks(definitions, unlocked), "Steam Web API");
        }

        /// <summary>
        /// Compare a read with what was known: the first read is the snapshot; after that, what's new is a live unlock,
        /// recorded, logged with what saw it and when, and passed on for the pop-up. Whichever source sees an unlock
        /// first wins; the record keeps the others from seeing it again.
        /// </summary>
        private static void Check(Watch w, List<Achievement> list, string how)
        {
            List<(AchievementUnlock Record, Achievement Achievement)> live = new();
            bool popup;
            lock (w)
            {
                var account = w.Account!;
                if (w.Ended)
                {
                    Import(account, w.GameKey, w.Game.Name, list, save: true);
                    return;
                }
                if (w.Known == null)
                {
                    lock (_ledgerLock) w.Known = new HashSet<string>(AchievementLedger.UnlockedIds(Ledger, account, w.GameKey));
                    w.Known.UnionWith(list.Where(a => a.Unlocked).Select(a => a.Id));
                    Import(account, w.GameKey, w.Game.Name, list, save: true);
                    DebugLogger.Log($"[Achievements] {w.Game.Name}: {list.Count(a => a.Unlocked)} of {list.Count} unlocked as the session starts ({how})");
                    return;
                }
                var fresh = LiveUnlocks.New(w.Known, list, w.Started);
                var now = DateTimeOffset.UtcNow;
                lock (_ledgerLock)
                {
                    var added = AchievementLedger.Merge(Ledger, account, w.GameKey, w.Game.Name, fresh, AchievementLedger.Live, now, out bool liveChanged);
                    AchievementLedger.Merge(Ledger, account, w.GameKey, w.Game.Name, list, AchievementLedger.Import, now, out bool importChanged);
                    if (liveChanged || importChanged) SaveLedger();
                    live.AddRange(added.Select(record => (record, fresh.First(a => a.Id == record.Id))));
                }
                w.Known.UnionWith(list.Where(a => a.Unlocked).Select(a => a.Id));
                w.LiveCount += live.Count;
                popup = PopupFor(w);
            }
            foreach (var (record, achievement) in live)
            {
                DebugLogger.Log($"[Achievements] live unlock in {w.Game.Name}: \"{achievement.Name}\" seen by {how}, "
                    + $"{(record.FirstSeenAt - w.Started).TotalSeconds:0} s after the session started"
                    + $"{(achievement.UnlockedAt is DateTimeOffset at ? $" (store time {(at - w.Started).TotalSeconds:0} s)" : "")}; pop-up {(popup ? "shown" : "not shown")}");
                LiveUnlocked?.Invoke(w.Game, achievement, popup);
            }
            if (live.Count > 0) Changed?.Invoke();
        }

        /// <summary>Whether Scarlett shows its own pop-up for this session's unlocks (see AchievementPopupRule).</summary>
        private static bool PopupFor(Watch w)
        {
            var d = SettingsStore.Data;
            return AchievementPopupRule.Show(d.AchievementPopups, d.HidePlayStats,
                AchievementPopupRule.StoreShowsOwn(w.Game.Source, steamShortcut: w.Game.Source == GameSource.Manual, w.ViaLegendary));
        }

        /// <summary>The session ended: stop watching (no checks while no game runs).</summary>
        private static void EndWatch(Game g)
        {
            if (AchievementKey(g) is not string key || !_watches.TryRemove(key, out var w)) return;
            lock (w)
            {
                w.Ended = true;
                w.Files?.Dispose();
                w.Poll?.Dispose();
                w.Debounce?.Dispose();
            }
            DebugLogger.Log($"[Achievements] stopped watching {g.Name}: {w.LiveCount} live unlock{(w.LiveCount == 1 ? "" : "s")} in {(DateTimeOffset.UtcNow - w.Started).TotalMinutes:0} min");
        }
    }
}
