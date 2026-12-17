using Scarlett.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The kinds of art. <see cref="Icon"/> is an app's own icon alone on a clear square (apps only: null for a game), for
    /// showing an app as its icon; it is never offered in the artwork picker.
    /// </summary>
    public enum ArtKind { Cover, Landscape, Hero, Logo, Square, Icon }

    /// <summary>One artwork option offered in the artwork picker.</summary>
    public sealed record ArtChoice(string Label, string ThumbUrl, string Url, bool CropToFill = false);

    /// <summary>
    /// What became of SteamGridDB in an artwork search: asked, not asked (no API key), or asked without an answer (the key
    /// was turned down, or the site couldn't be reached or was busy). The picker says so, so SteamGridDB isn't left out
    /// without a word.
    /// </summary>
    public enum SgdbSearchState { Searched, NoKey, KeyRejected, Unreachable }

    /// <summary>The artwork picker's choices, and whether SteamGridDB was among the places asked.</summary>
    public sealed record ArtChoices(List<ArtChoice> Choices, SgdbSearchState Sgdb);

    /// <summary>
    /// Finds and caches art: cover (600x900, library), landscape (920x430, home cards), hero (wide banner)
    /// logo (transparent title art), square (1:1 tiles for the Square Home themes) and an app's bare icon (256x256, clear).
    /// Picks override the defaults. Rectangle tiles prefer official Steam headers and matching SteamGridDB grids.
    /// Other artwork gives Microsoft Store images priority for Xbox games. Automatic title matches must be exact.
    /// </summary>
    public static class ArtworkService
    {
        private const int LandscapeWidth = 920, LandscapeHeight = 430;
        /// <summary>An app's bare icon (<see cref="ArtKind.Icon"/>): a square this many pixels, sharp up to 128 units at 2x.</summary>
        private const int IconPixels = 256;
        internal const double LandscapeAspect = (double)LandscapeWidth / LandscapeHeight;
        internal const double CoverAspect = 2.0 / 3;

        internal static double TileAspect(ArtKind kind) => kind switch
        {
            ArtKind.Cover => CoverAspect,
            ArtKind.Square or ArtKind.Icon => 1,
            _ => LandscapeAspect,
        };

        private static readonly string CacheDir = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "art");
        private static readonly string OverridesPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "art-overrides.json");
        private static readonly TimeSpan MissRetry = TimeSpan.FromDays(3);

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly SemaphoreSlim Gate = new(4, 4);
        // Finding art by a title's name is searches and then a download, and can take many seconds. It has a queue of
        // its own (as many at once as before), so a cover whose address is known never waits behind one that is being
        // searched for.
        private static readonly SemaphoreSlim NameGate = new(4, 4);
        // Drawing cartridges and cases is processor work: two at a time, however many tiles ask at once.
        private static readonly SemaphoreSlim DrawGate = new(2, 2);
        // Requests that got no answer (no connection, a timeout, a server error, an empty reply). A miss is only
        // remembered when this hasn't moved during the lookup: a request that failed says nothing about the game.
        private static int _failedRequests;
        private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> InFlight = new();
        // SteamGridDB's games named like a title (its search answer), by the title asked for.
        private static readonly ConcurrentDictionary<string, List<(int Id, string Name)>> SgdbMatches = new();
        // SteamGridDB's API is asked at most three times a second, by everything together, and is left alone for a while
        // when it says "too many requests" (the hero fill below asks for a whole library).
        private static readonly RequestPacer SgdbPacer = new(TimeSpan.FromMilliseconds(334));
        // SteamGridDB heroes downloaded as a game's banner since the app started (for the hero fill's log).
        private static int _sgdbHeroes;
        // SteamGridDB answers that turned the key down (401/403), and requests that got no answer (an error status other
        // than "not found", or no connection), since the app started: the picker compares them before and after its search.
        private static int _sgdbKeyRejections, _sgdbFailures;
        private static readonly ConcurrentDictionary<int, string?> SteamIdsForSgdb = new();
        private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> SteamTitleMatches = new();
        private static readonly ConcurrentDictionary<string, Lazy<Task<Dictionary<string, string>?>>> XboxImages = new();
        private static readonly Lazy<ConcurrentDictionary<string, string>> ArtOverrides = new(LoadOverrides);
        private static int _filesChanged;

        /// <summary>
        /// Counts the art files replaced or deleted (a refresh, a new pick, a repaired tile, a newer local file), so that a
        /// picture decoded from the old file is not shown again for the new one (CardArtwork's SharedImages). A file
        /// written where there was none doesn't count: nothing was decoded from it.
        /// </summary>
        internal static int FilesChanged => Volatile.Read(ref _filesChanged);

        // After the change on disk, so a picture decoded from the old file in the meantime goes too.
        private static void FileChanged() => Interlocked.Increment(ref _filesChanged);

        static ArtworkService()
        {
            Directory.CreateDirectory(CacheDir);
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0");
            DropLooseMatches();
            DropSmallIconTiles();
        }

        /// <summary>
        /// Once: forget the tiles drawn from an app's icon by older versions, where the icon was small (and tiny for a
        /// Store app). They are drawn again, larger, when next shown. Art you picked is not such a tile and is kept.
        /// </summary>
        private static void DropSmallIconTiles()
        {
            var marker = Path.Combine(CacheDir, "icon-tiles-v2");
            if (File.Exists(marker)) return;
            try
            {
                int dropped = 0;
                foreach (var f in Directory.EnumerateFiles(CacheDir))
                {
                    bool drawn;
                    try { using var stream = File.OpenRead(f); drawn = IconTileMath.IsDrawn(stream); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                    if (!drawn) continue;
                    TryDelete(f);
                    dropped++;
                }
                File.WriteAllText(marker, "");
                DebugLogger.Log($"[Art] {dropped} icon tiles from an older version will be drawn again");
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] icon tile cleanup failed: {ex.Message}"); }
        }

        /// <summary>
        /// Once: forget art found by name for non-Steam games, which older versions matched loosely (an Xbox game could get
        /// another game's cover). It's fetched again with exact matching; art you picked is kept and downloaded again.
        /// </summary>
        private static void DropLooseMatches()
        {
            var marker = Path.Combine(CacheDir, "exact-matches-v1");
            if (File.Exists(marker)) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(CacheDir))
                {
                    var name = Path.GetFileName(f);
                    if (name.StartsWith("xbox_") || name.StartsWith("epic_") || name.StartsWith("gog_") || name.StartsWith("manual_")
                        || name.StartsWith("friend_") || name.EndsWith("_sgdb"))
                        TryDelete(f);
                }
                File.WriteAllText(marker, "");
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] cache cleanup failed: {ex.Message}"); }
        }

        public static string? ApiKey => SettingsStore.Clean(SettingsStore.Data.SteamGridDbApiKey);

        // ── Banner fill ─────────────────────────────────────────────────

        /// <summary>
        /// Marks a game whose banner was looked for with a SteamGridDB key and not found anywhere: it isn't looked for again
        /// by itself, only when the player asks (see FetchAsync).
        /// </summary>
        private const string Settled = ".settled";

        /// <summary>How long after the player asks for art again (Re-download artwork, a new key) the banner fill starts over.</summary>
        private static readonly TimeSpan FillAgainDelay = TimeSpan.FromSeconds(15);

        private static int _fillRunning;
        private static volatile bool _fillWanted;

        /// <summary>
        /// Looks for every game's banner in the background after <paramref name="delay"/>, so a game has its official
        /// banner, or SteamGridDB's when there is none, before it is first focused. Only with a SteamGridDB key (without
        /// one, banners are found when shown, as before). One game at a time, paused while Scarlett isn't in front (a game
        /// or the desktop is), and SteamGridDB is asked at most three times a second. A banner found shows the next time
        /// its game is focused: the one on screen is never swapped. Asking while a fill runs runs it again after.
        /// </summary>
        public static void FillHeroesSoon(TimeSpan delay)
        {
            _fillWanted = true;
            if (Interlocked.Exchange(ref _fillRunning, 1) == 1) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay);
                    while (_fillWanted)
                    {
                        _fillWanted = false;
                        await FillHeroesAsync();
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Art] banner fill failed: {ex.Message}"); }
                finally
                {
                    Volatile.Write(ref _fillRunning, 0);
                    // Asked for between the last pass and the line above.
                    if (_fillWanted) FillHeroesSoon(TimeSpan.Zero);
                }
            });
        }

        private static async Task FillHeroesAsync()
        {
            if (ApiKey == null) return;
            var games = LibraryService.Games.Where(game => !game.IsApp).ToList();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int sgdbBefore = Volatile.Read(ref _sgdbHeroes), looked = 0, found = 0;
            foreach (var game in games)
            {
                if (ApiKey == null) return;
                var file = CachePath(game, ArtKind.Hero);
                if (Overrides.ContainsKey(OverrideKey(game, ArtKind.Hero)) || File.Exists(file) || File.Exists(file + Settled)) continue;
                while (!GameSession.IsForeground(App.MainHwnd)) await Task.Delay(TimeSpan.FromSeconds(10));
                looked++;
                if (await GetAsync(game, ArtKind.Hero) == file) found++;
            }
            DebugLogger.Log($"[Art] banner fill: {games.Count} games, {looked} without a banner, {found} found " +
                $"({Volatile.Read(ref _sgdbHeroes) - sgdbBefore} from SteamGridDB) in {clock.Elapsed.TotalSeconds:0} s");
        }

        // ── Public API ──────────────────────────────────────────────────

        /// <summary>Returns a local file path for the art, or null if none could be found.</summary>
        public static async Task<string?> GetAsync(Game game, ArtKind kind)
        {
            if (kind == ArtKind.Icon && !game.IsApp) return null; // a game is shown by its art, not an icon
            if (Overrides.TryGetValue(OverrideKey(game, kind), out var url))
            {
                if (await GetUrlAsync(url, PickedCacheKey(url)) is string picked) return picked;
                var legacyPick = LegacyCachePath(game, kind);
                if (File.Exists(legacyPick)) return legacyPick;
            }

            var file = CachePath(game, kind);
            if (File.Exists(file)) return file;
            // (Not for an app with a corrected icon: a tile from before is in its old colours.)
            if (kind == ArtKind.Landscape && CorrectionPart(game).Length == 0)
            {
                var legacy = LegacyCachePath(game, kind);
                if (File.Exists(legacy)) return legacy;
            }
            return await InFlight.GetOrAdd(file, f => new Lazy<Task<string?>>(() => Task.Run(() => FetchAsync(game, kind, f)))).Value;
        }

        /// <summary>
        /// An emulated game's tile: its platform's cartridge or case with the game's art on the label (see
        /// <see cref="CartridgeArt"/>). Drawn once per game and art, then served from the cache.
        /// </summary>
        /// <param name="early">
        /// Called with a tile that has the game's name on its label when the art still has to be downloaded, so there is
        /// something to show meanwhile.
        /// </param>
        public static async Task<string?> CartridgeAsync(Game game, Action<string>? early = null)
        {
            var template = CartridgeTemplates.For(EmuPlatforms.Get(game.Platform));
            var kinds = CartridgeArt.ArtOrder(template);
            if (early != null && !kinds.Any(k => File.Exists(CachePath(game, k))) && await DrawCartridgeAsync(game, template, null) is string plain)
                early(plain);

            string? art = null;
            foreach (var kind in kinds)
                if ((art = await GetAsync(game, kind)) != null) break;
            return await DrawCartridgeAsync(game, template, art);
        }

        private static async Task<string?> DrawCartridgeAsync(Game game, CartridgeTemplate template, string? art)
        {
            // Named for everything that's drawn, so new art, a new name or a changed drawing gets a new tile.
            string drawn = $"{CartridgeArt.Version}|{template.Id}|{game.Name}|{art}|{(art == null ? 0 : File.GetLastWriteTimeUtc(art).Ticks)}";
            string prefix = Safe(game.Key) + (art == null ? "_cartname_" : "_cart_");
            string file = Path.Combine(CacheDir, prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(drawn)), 0, 6) + ".png");
            if (File.Exists(file)) return file;
            return await InFlight.GetOrAdd(file, f => new Lazy<Task<string?>>(() => Task.Run(async () =>
            {
                await DrawGate.WaitAsync();
                try
                {
                    foreach (var old in Directory.EnumerateFiles(CacheDir, prefix + "*")) TryDelete(old);
                    CartridgeArt.Render(template, game.Name, art, f);
                    return (string?)f;
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Art] cartridge for {game.Key} failed: {ex.Message}");
                    return null;
                }
                finally { DrawGate.Release(); InFlight.TryRemove(f, out _); }
            }))).Value;
        }

        /// <summary>
        /// Official store, SteamGridDB and local LaunchBox choices for a game or an explicit artwork search, and what became
        /// of SteamGridDB: it is asked only with the player's own API key, and a key turned down or a site that didn't
        /// answer is reported rather than leaving the other sources to look like everything there is.
        /// </summary>
        public static async Task<ArtChoices> GetChoicesAsync(Game game, ArtKind kind, string? search = null)
        {
            var xbox = XboxChoiceAsync(game, kind, search);
            var steam = SteamChoiceAsync(game, kind, search);
            var launchBox = LaunchBoxChoicesAsync(kind, search ?? game.MatchName);
            bool hasKey = ApiKey != null;
            int rejectedBefore = Volatile.Read(ref _sgdbKeyRejections), failedBefore = Volatile.Read(ref _sgdbFailures);
            var community = !hasKey ? Task.FromResult(new List<ArtChoice>())
                : search == null ? SgdbPickerChoicesAsync(game, kind) : SgdbSearchChoicesAsync(search, kind);
            var choices = await community;
            // Counted over the search's own time, so a background banner fill's request can count too: it asks the same
            // site with the same key, so what it met holds for this search as well.
            var sgdb = !hasKey ? SgdbSearchState.NoKey
                : Volatile.Read(ref _sgdbKeyRejections) != rejectedBefore ? SgdbSearchState.KeyRejected
                : Volatile.Read(ref _sgdbFailures) != failedBefore && choices.Count == 0 ? SgdbSearchState.Unreachable
                : SgdbSearchState.Searched;
            choices.AddRange(await launchBox);
            if (await steam is { } steamChoice) choices.Insert(0, steamChoice);
            if (await xbox is { } xboxChoice) choices.Insert(kind == ArtKind.Landscape ? choices.Count : 0, xboxChoice);
            return new ArtChoices(choices.DistinctBy(choice => choice.Url).ToList(), sgdb);
        }

        /// <summary>
        /// The LaunchBox images for a kind of artwork, from the local index (when the player turned LaunchBox on in Settings):
        /// a cover from front boxes, a landscape tile from banners and backgrounds, a hero from backgrounds, a logo from clear
        /// logos, a square from square art and front boxes.
        /// </summary>
        private static Task<List<ArtChoice>> LaunchBoxChoicesAsync(ArtKind kind, string query)
        {
            if (!SettingsStore.Data.LaunchBoxMetadataEnabled) return Task.FromResult(new List<ArtChoice>());
            LaunchBoxImageKind[] kinds = kind switch
            {
                ArtKind.Cover => new[] { LaunchBoxImageKind.BoxFront },
                ArtKind.Landscape => new[] { LaunchBoxImageKind.Banner, LaunchBoxImageKind.Background },
                ArtKind.Hero => new[] { LaunchBoxImageKind.Background },
                ArtKind.Logo => new[] { LaunchBoxImageKind.ClearLogo },
                ArtKind.Square => new[] { LaunchBoxImageKind.Square, LaunchBoxImageKind.BoxFront },
                _ => Array.Empty<LaunchBoxImageKind>(),
            };
            if (kinds.Length == 0) return Task.FromResult(new List<ArtChoice>());

            return Task.Run(() =>
            {
                try
                {
                    return LaunchBoxMetadataIndex.SearchArtwork(GameMetadataService.LaunchBoxFolder, query, kinds)
                        .Select(image =>
                        {
                            string region = image.Region.Length == 0 ? "" : $" · {image.Region}";
                            return new ArtChoice($"LaunchBox · {image.Title} ({image.Platform}){region} · {LaunchBoxKindName(image.Kind)}",
                                image.Url, image.Url, CropToFill: kind is ArtKind.Landscape or ArtKind.Hero);
                        })
                        .ToList();
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Art] LaunchBox search failed: {ex.Message}");
                    return new List<ArtChoice>();
                }
            });
        }

        /// <summary>A LaunchBox image kind as LaunchBox names it.</summary>
        private static string LaunchBoxKindName(LaunchBoxImageKind kind) => kind switch
        {
            LaunchBoxImageKind.BoxFront => "Box - Front",
            LaunchBoxImageKind.Banner => "Banner",
            LaunchBoxImageKind.Background => "Fanart - Background",
            LaunchBoxImageKind.ClearLogo => "Clear Logo",
            LaunchBoxImageKind.Square => "Square",
            _ => "Screenshot",
        };

        private static async Task<ArtChoice?> XboxChoiceAsync(Game game, ArtKind kind, string? search)
        {
            if (kind is ArtKind.Logo or ArtKind.Icon) return null;
            string label = kind == ArtKind.Landscape ? "Microsoft Store · cropped to fit" : "Microsoft Store";
            if (search == null && await XboxArtUrlAsync(game, kind) is string known)
                return new ArtChoice(label, known, known, CropToFill: true);

            var name = search ?? game.MatchName;
            var key = UnifiedStore.Key(name);
            if (key.Length == 0) return null;
            try
            {
                var ids = (await StoreBrowse.XboxSearchAsync(name))
                    .Where(result => result.Id.Length > 0 && UnifiedStore.Key(result.Title) == key)
                    .Select(result => result.Id).Distinct().Take(2).ToArray();
                if (ids is [var id] && await XboxArtUrlAsync(id, kind) is string matched)
                    return new ArtChoice(label, matched, matched, CropToFill: true);
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] Microsoft Store title search failed: {ex.Message}"); }
            return null;
        }

        private static async Task<ArtChoice?> SteamChoiceAsync(Game game, ArtKind kind, string? search)
        {
            if (kind == ArtKind.Square) return null;
            var steamId = search == null ? await SteamAppIdAsync(game) : null;
            steamId ??= await SteamTitleAppIdAsync(search ?? game.MatchName);
            if (steamId != null)
                foreach (var url in SteamCdnUrls(steamId, kind))
                    if (await ExistsAsync(url)) return new ArtChoice("Steam", url, url);
            return null;
        }

        /// <summary>Use a specific image from now on (kept until reset).</summary>
        public static async Task<string?> SetChoiceAsync(Game game, ArtKind kind, string url)
        {
            // A new choice needs its own path for WinUI's image cache, and a default fetch may still be running.
            var file = await GetUrlAsync(url, PickedCacheKey(url));
            if (file == null) return null;
            Overrides[OverrideKey(game, kind)] = url;
            SaveOverrides();
            return file;
        }

        /// <summary>Go back to the default choice for one kind (or all kinds when null).</summary>
        public static void Reset(Game game, ArtKind? kind = null)
        {
            foreach (var k in kind is ArtKind one ? new[] { one } : Enum.GetValues<ArtKind>())
            {
                Overrides.TryRemove(OverrideKey(game, k), out _);
                DeleteCached(game, k);
            }
            SaveOverrides();
        }

        /// <summary>Fetch art again (your picks are kept).</summary>
        public static void Forget(Game game)
        {
            SgdbMatches.TryRemove(game.MatchName, out _);
            SteamTitleMatches.TryRemove(UnifiedStore.Key(game.MatchName), out _);
            if (!string.IsNullOrWhiteSpace(game.StoreId)) XboxImages.TryRemove(game.StoreId.Trim().ToUpperInvariant(), out _);
            foreach (var k in Enum.GetValues<ArtKind>()) DeleteCached(game, k);
        }

        /// <summary>Download (once) and cache an image from a URL, e.g. store catalog art.</summary>
        public static Task<string?> GetUrlAsync(string url, string cacheKey)
        {
            var file = Path.Combine(CacheDir, Safe(cacheKey));
            if (File.Exists(file)) return Task.FromResult<string?>(file);
            return InFlight.GetOrAdd(file, f => new Lazy<Task<string?>>(() => Task.Run(async () =>
            {
                await Gate.WaitAsync();
                try { return await DownloadAsync(url, f) ? f : null; }
                finally { Gate.Release(); InFlight.TryRemove(f, out _); }
            }))).Value;
        }

        /// <summary>
        /// Store art, with Steam or community art as fallbacks. <paramref name="skipStore"/> forces the fallback.
        /// </summary>
        public static async Task<string?> StoreArtAsync(string? url, string title, ArtKind kind, string cacheKey, bool skipStore = false)
        {
            if (!skipStore && url != null && await GetUrlAsync(url, cacheKey) is string got) return got;
            var file = Path.Combine(CacheDir, Safe(cacheKey + "_sgdb"));
            if (File.Exists(file)) return file;
            if (string.IsNullOrWhiteSpace(title)) return null;
            // Nothing was found by this name lately: it isn't searched for again on every start. Some stores' owned games
            // come with no art address at all (Epic's), so each one is found by name or not at all.
            if (RecentlyMissed(file + ".miss")) return null;
            return await InFlight.GetOrAdd(file, f => new Lazy<Task<string?>>(() => FindByNameAsync(title, kind, f))).Value;
        }

        /// <summary>Art for a store title found by its name: Steam's, then SteamGridDB's. One search per file at a time.</summary>
        private static async Task<string?> FindByNameAsync(string title, ArtKind kind, string file)
        {
            try
            {
                await NameGate.WaitAsync();
                try
                {
                    int failedBefore = Volatile.Read(ref _failedRequests);
                    var probe = new Game { Name = title, Source = GameSource.Manual, Key = "store:" + title };
                    if (await DownloadSteamArtAsync(await SteamAppIdAsync(probe), kind, file)) return file;
                    if (ApiKey != null)
                    {
                        var urls = kind == ArtKind.Hero ? (await SgdbAutomaticHeroesAsync(probe)).Select(hero => hero.Url)
                            : (await SgdbListAsync(probe, kind)).Select(choice => choice.Url);
                        foreach (var url in urls.Take(3))
                            if (await DownloadAsync(url, file)) return file;
                        // A wide slot can use a hero, a tall one a wide grid, rather than nothing. A banner has no stand-in:
                        // only the heroes above may be used without asking.
                        var alt = kind == ArtKind.Cover ? ArtKind.Landscape : ArtKind.Hero;
                        if (alt != kind)
                            foreach (var choice in (await SgdbListAsync(probe, alt)).Take(2))
                                if (await DownloadAsync(choice.Url, file)) return file;
                    }
                    RememberMiss(file + ".miss", failedBefore);
                    return null;
                }
                finally { NameGate.Release(); }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] store fallback for {title} failed: {ex.Message}");
                return null;
            }
            finally { InFlight.TryRemove(file, out _); }
        }

        private static bool RecentlyMissed(string miss) => File.Exists(miss) && DateTime.UtcNow - File.GetLastWriteTimeUtc(miss) < MissRetry;

        /// <summary>
        /// Notes that nothing was found, so it isn't looked for again for a while (<see cref="MissRetry"/>), unless a request
        /// failed since <paramref name="failedBefore"/> was read: then the answer isn't known, and the next start asks again.
        /// </summary>
        private static void RememberMiss(string miss, int failedBefore)
        {
            if (Volatile.Read(ref _failedRequests) != failedBefore) return;
            try { File.WriteAllText(miss, ""); } catch { }
        }

        private static void RequestFailed() => Interlocked.Increment(ref _failedRequests);

        public static void ClearMisses()
        {
            foreach (var f in Directory.EnumerateFiles(CacheDir, "*.miss")) TryDelete(f);
            foreach (var f in Directory.EnumerateFiles(CacheDir, "*" + Settled)) TryDelete(f);
            SgdbMatches.Clear();
            SteamTitleMatches.Clear();
            XboxImages.Clear();
            FillHeroesSoon(FillAgainDelay);
        }

        public static void ClearAll()
        {
            foreach (var f in Directory.EnumerateFiles(CacheDir))
                if (!f.EndsWith(".tmp", StringComparison.Ordinal)) TryDelete(f);
            SgdbMatches.Clear();
            SteamIdsForSgdb.Clear();
            SteamTitleMatches.Clear();
            XboxImages.Clear();
            FillHeroesSoon(FillAgainDelay);
        }

        public static async Task<int> RefreshXboxTileArtAsync(IEnumerable<Game> games)
        {
            var results = await Task.WhenAll(games.Where(game => game.Source == GameSource.Xbox && !game.IsApp)
                .DistinctBy(game => game.Key).Select(RefreshXboxTileAsync));
            return results.Count(updated => updated);
        }

        private static async Task<bool> RefreshXboxTileAsync(Game game)
        {
            const ArtKind kind = ArtKind.Landscape;
            if (Overrides.ContainsKey(OverrideKey(game, kind))) return false;
            var file = CachePath(game, kind);
            var existing = new[] { file, LegacyCachePath(game, kind), file + "_store", file + "_local", LocalSource(game, kind) }
                .FirstOrDefault(File.Exists);
            if (existing == null || await MatchesWideTileAsync(existing) != false) return false;

            var candidate = file + ".repair.tmp";
            await Gate.WaitAsync();
            try
            {
                if (!await DownloadSteamOrCommunityArtAsync(game, kind, candidate)
                    || await MatchesWideTileAsync(candidate) != true
                    || Overrides.ContainsKey(OverrideKey(game, kind)))
                    return false;
                File.Move(candidate, file, overwrite: true);
                FileChanged();
                TryDelete(file + ".miss");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] Xbox tile refresh failed for {game.Key}: {ex.Message}");
                return false;
            }
            finally
            {
                TryDelete(candidate);
                TryDelete(candidate + ".tmp");
                Gate.Release();
            }
        }

        private static async Task<bool?> MatchesWideTileAsync(string path)
        {
            try
            {
                var art = await StorageFile.GetFileFromPathAsync(path);
                using var stream = await art.OpenReadAsync();
                var bitmap = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                return Math.Abs(bitmap.PixelWidth - bitmap.PixelHeight * LandscapeAspect) <= 1;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] couldn't read rectangle art dimensions: {ex.Message}");
                return null;
            }
        }

        // ── Default lookup ──────────────────────────────────────────────

        private static async Task<string?> FetchAsync(Game game, ArtKind kind, string file)
        {
            try
            {
                await Gate.WaitAsync();
                try
                {
                    // An app's bare icon is the program's own, wherever the app is from (not Steam's art for its software).
                    if (kind == ArtKind.Icon) return await BareIconAsync(game, file);
                    // Software from Steam has the art Steam shows for it, found by its app ID. Without any, its own icon.
                    if (game.IsApp && game.Source == GameSource.Steam)
                        return await SteamAppArtAsync(game, kind, file) ?? await IconTileAsync(game, kind, file);
                    // Apps you added aren't games: looking them up by name only finds some game's art. They get their own icon.
                    if (game.IsApp) return await IconTileAsync(game, kind, file);

                    bool landscape = kind == ArtKind.Landscape;
                    if (landscape && game.Source == GameSource.Steam && game.LocalLandscape is string header
                        && CopyLocal(header, file)) return file;
                    // An emulated game's box art that ES-DE or RetroArch already scraped is the right edition of the game.
                    if (kind == ArtKind.Cover && game.Source == GameSource.Emulated && game.LocalCover is string scraped
                        && CopyLocal(scraped, file + "_local")) return file + "_local";

                    var miss = file + ".miss";
                    if (!RecentlyMissed(miss) && !(kind == ArtKind.Hero && File.Exists(file + Settled)))
                    {
                        int failedBefore = Volatile.Read(ref _failedRequests);
                        if (!landscape && await XboxArtUrlAsync(game, kind) is string xbox && await DownloadAsync(xbox, file))
                            return file;

                        if (!landscape && game.Source == GameSource.Steam && LocalSource(game, kind) is string steamLocal
                            && CopyLocal(steamLocal, file)) return file;
                        if (await DownloadSteamOrCommunityArtAsync(game, kind, file)) return file;
                        if (kind == ArtKind.Cover && game.Source == GameSource.Emulated && await DownloadLibretroBoxArtAsync(game, file)) return file;
                        // A game with no official banner and none on SteamGridDB keeps what it shows now: it isn't looked
                        // for again by itself (a SteamGridDB hero added later would change it by surprise), only when the
                        // player asks (Re-download artwork, a new key, Refresh in the artwork panel). Without a key it's
                        // a plain miss, asked again after a while as before.
                        if (kind == ArtKind.Hero && ApiKey != null) RememberMiss(file + Settled, failedBefore);
                        else RememberMiss(miss, failedBefore);
                    }

                    if (landscape)
                    {
                        // Keep the Store fallback separate so it can be replaced when a Steam or community header is found.
                        var fallback = file + "_store";
                        if (File.Exists(fallback)) return fallback;
                        if (await XboxArtUrlAsync(game, kind) is string store && await DownloadAsync(store, fallback)) return fallback;

                        var old = LegacyCachePath(game, kind);
                        if (File.Exists(old)) return old;
                    }

                    // Whatever the store keeps on disk (e.g. Xbox splash screens)
                    if (LocalSource(game, kind) is string local && CopyLocal(local, file + "_local")) return file + "_local";

                    // A game you added yourself that has no art anywhere: its own icon
                    return game.Source == GameSource.Manual ? await IconTileAsync(game, kind, file) : null;
                }
                finally
                {
                    Gate.Release();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] {game.Key} {kind} failed: {ex.Message}");
                return null;
            }
            finally
            {
                InFlight.TryRemove(file, out _);
            }
        }

        /// <summary>
        /// Steam's official art for the game, then SteamGridDB's. A banner (hero) is Steam's own when the game is on Steam
        /// (found by its app ID, or for another store's game by its exact title), otherwise the most popular SteamGridDB
        /// hero that may be used without asking (<see cref="SgdbPick.AutomaticHeroes"/>).
        /// </summary>
        private static async Task<bool> DownloadSteamOrCommunityArtAsync(Game game, ArtKind kind, string file)
        {
            bool landscape = kind == ArtKind.Landscape;
            var steamId = await SteamAppIdAsync(game);
            if (await DownloadSteamArtAsync(steamId, kind, file)) return true;
            if ((landscape || kind == ArtKind.Hero) && game.Source != GameSource.Steam
                && await SteamTitleAppIdAsync(game.MatchName) is string exact && exact != steamId
                && await DownloadSteamArtAsync(exact, kind, file)) return true;

            if (ApiKey == null) return false;
            if (kind == ArtKind.Hero)
            {
                foreach (var hero in (await SgdbAutomaticHeroesAsync(game)).Take(3))
                    if (await DownloadAsync(hero.Url, file))
                    {
                        Interlocked.Increment(ref _sgdbHeroes);
                        return true;
                    }
                return false;
            }
            foreach (var choice in (await SgdbListAsync(game, kind)).Take(landscape ? 3 : 1))
                if (await DownloadAsync(choice.Url, file)) return true;
            return false;
        }

        /// <summary>
        /// Box art from the libretro thumbnail set (the one RetroArch downloads from), found by the ROM's file name. It
        /// needs no account, so emulated games get art even without a SteamGridDB key.
        /// </summary>
        private static async Task<bool> DownloadLibretroBoxArtAsync(Game game, string file)
        {
            if (EmuPlatforms.Get(game.Platform).Libretro is not string system) return false;
            // The set is named after ROM files. A PS3 or Wii U game's file is a program inside its folder (EBOOT.BIN), so
            // only its title can match.
            string rom = game.SourceId.Split('#')[0];
            bool namedFile = Path.GetExtension(rom).ToLowerInvariant() is not (".rpx" or ".xex")
                             && !Path.GetFileName(rom).Equals("EBOOT.BIN", StringComparison.OrdinalIgnoreCase);
            foreach (var name in new[] { namedFile ? Path.GetFileNameWithoutExtension(rom) : game.MatchName, game.MatchName }.Distinct())
            {
                var url = $"https://thumbnails.libretro.com/{Uri.EscapeDataString(system)}/Named_Boxarts/{Uri.EscapeDataString(RomNames.ThumbnailName(name))}.png";
                if (await DownloadAsync(url, file)) return true;
            }
            return false;
        }

        private static string? LocalSource(Game game, ArtKind kind) => kind switch
        {
            ArtKind.Cover => game.LocalCover,
            ArtKind.Landscape => game.LocalLandscape ?? game.LocalHero,
            ArtKind.Hero => game.LocalHero,
            ArtKind.Logo => game.LocalLogo,
            _ => null,
        };

        private static bool CopyLocal(string src, string dest)
        {
            try
            {
                if (!File.Exists(dest)) File.Copy(src, dest, overwrite: true);
                else if (File.GetLastWriteTimeUtc(dest) < File.GetLastWriteTimeUtc(src))
                {
                    File.Copy(src, dest, overwrite: true);
                    FileChanged();
                }
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] can't copy {src}: {ex.Message}");
                return false;
            }
        }

        /// <summary>Steam's own art for software in the Steam library: what the Steam client keeps on disk, then Steam's servers.</summary>
        private static async Task<string?> SteamAppArtAsync(Game game, ArtKind kind, string file)
        {
            if (kind == ArtKind.Landscape && game.LocalLandscape is string header && CopyLocal(header, file)) return file;
            if (LocalSource(game, kind) is string local && CopyLocal(local, file)) return file;
            var miss = file + ".miss";
            if (RecentlyMissed(miss)) return null;
            int failedBefore = Volatile.Read(ref _failedRequests);
            if (await DownloadSteamArtAsync(game.SourceId, kind, file)) return file;
            RememberMiss(miss, failedBefore);
            return null;
        }

        // ── Icons (apps) ────────────────────────────────────────────────

        /// <summary>A tile for an app: its own icon, centred on a dark background, in the shape of the art kind (<see cref="IconTile"/>).</summary>
        private static async Task<string?> IconTileAsync(Game game, ArtKind kind, string file)
        {
            var (w, h) = kind switch
            {
                ArtKind.Cover => (600, 900),
                ArtKind.Landscape => (LandscapeWidth, LandscapeHeight),
                ArtKind.Hero => (1920, 1080),
                ArtKind.Square => (512, 512),
                _ => (0, 0), // no logo: the name is shown instead (and the bare icon is BareIconAsync's)
            };
            if (w == 0) return null;
            try
            {
                using var icon = await AppIconAsync(game);
                if (icon == null) return null;
                await IconTile.DrawAsync(icon, w, h, background: kind == ArtKind.Hero, file);
                DropUncorrected(game, kind);
                return file;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] icon for {game.Key} failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// An app's bare icon (<see cref="ArtKind.Icon"/>): its own icon alone, filling a clear square. An app with no icon
        /// to be found is asked again after <see cref="MissRetry"/> (or when its art is fetched again).
        /// </summary>
        private static async Task<string?> BareIconAsync(Game game, string file)
        {
            var miss = file + ".miss";
            if (File.Exists(miss) && DateTime.UtcNow - File.GetLastWriteTimeUtc(miss) < MissRetry) return null;
            try
            {
                using var icon = await AppIconAsync(game);
                if (icon == null)
                {
                    File.WriteAllText(miss, "");
                    return null;
                }
                await IconTile.DrawBareAsync(icon, IconPixels, file);
                DropUncorrected(game, ArtKind.Icon);
                return file;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] bare icon for {game.Key} failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The app's own icon, as the Start menu shows it: asked of the shell, for a Store app by its place in the
        /// shell's Applications folder, otherwise for the program or shortcut. Windows' storage classes refuse a
        /// shortcut in the Start menu ("Access is denied"), and a Store app's logo from its package is often a small
        /// picture in an empty square; that logo is only the fallback. Software from a store's library has no program
        /// on record, so the largest one in its folder stands for it.
        /// </summary>
        /// <remarks>The app's icon correction, if it has one (<see cref="AppIconCorrections"/>), is applied here.</remarks>
        private static async Task<Windows.Storage.Streams.IRandomAccessStream?> AppIconAsync(Game game)
        {
            if (await AppIconPixelsAsync(game) is not { } icon) return null;
            AppIconCorrections.Apply(PackageFamily(game), icon.Data);
            return await IconTile.AsStreamAsync(icon);
        }

        private static async Task<ShellIcon.Pixels?> AppIconPixelsAsync(Game game)
        {
            if (game.LaunchKind == LaunchKind.Aumid)
            {
                if (await ShellIcon.GetAsync(ManualLibrary.AppsFolder + game.LaunchTarget, IconPixels) is { } listed) return listed;
                var pm = new Windows.Management.Deployment.PackageManager();
                foreach (var pkg in pm.FindPackagesForUser(string.Empty, game.LaunchTarget.Split('!')[0]))
                    foreach (var entry in await pkg.GetAppListEntriesAsync())
                        if (entry.AppUserModelId.Equals(game.LaunchTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            using var logo = await entry.DisplayInfo.GetLogo(new Windows.Foundation.Size(IconPixels, IconPixels)).OpenReadAsync();
                            return await IconTile.ReadPixelsAsync(logo);
                        }
                return null;
            }
            string? program = game.LaunchKind == LaunchKind.Exe && File.Exists(game.LaunchTarget) ? game.LaunchTarget
                : game.Source != GameSource.Manual && game.InstallDir is string dir && Directory.Exists(dir)
                    ? new DirectoryInfo(dir).EnumerateFiles("*.exe").OrderByDescending(exe => exe.Length).FirstOrDefault()?.FullName
                    : null;
            return program != null ? await ShellIcon.GetAsync(program, IconPixels) : null;
        }

        /// <summary>A Store app's package family (the part of its app ID before the "!"); null for anything else.</summary>
        private static string? PackageFamily(Game game) =>
            game.LaunchKind == LaunchKind.Aumid ? game.LaunchTarget.Split('!')[0] : null;

        /// <summary>
        /// In the names of the art drawn for an app whose icon is corrected (<see cref="AppIconCorrections"/>), so art drawn
        /// from its icon before the correction (or with an older one) is drawn again; empty for every other game and app.
        /// </summary>
        private static string CorrectionPart(Game game) =>
            game.IsApp && AppIconCorrections.AppliesTo(PackageFamily(game)) ? "_corrected" + AppIconCorrections.Version : "";

        /// <summary>
        /// After drawing art for an app with a corrected icon: the same art drawn before the correction, under the name
        /// without it, is no longer used and is deleted.
        /// </summary>
        private static void DropUncorrected(Game game, ArtKind kind)
        {
            if (CorrectionPart(game).Length > 0) TryDelete(BaseCachePath(game, kind));
        }

        // ── Microsoft Store ─────────────────────────────────────────────

        /// <summary>Official art for an Xbox game from the Microsoft Store catalog, by its product ID.</summary>
        private static Task<string?> XboxArtUrlAsync(Game game, ArtKind kind) =>
            game.Source == GameSource.Xbox && !string.IsNullOrWhiteSpace(game.StoreId)
                ? XboxArtUrlAsync(game.StoreId, kind) : Task.FromResult<string?>(null);

        private static async Task<string?> XboxArtUrlAsync(string productId, ArtKind kind)
        {
            var images = await XboxImages.GetOrAdd(productId.Trim().ToUpperInvariant(),
                id => new Lazy<Task<Dictionary<string, string>?>>(() => XboxImagesAsync(id))).Value;
            if (images == null) return null;
            string? Pick(params string[] purposes) => purposes.Select(p => images.GetValueOrDefault(p)).FirstOrDefault(u => u != null);
            return kind switch
            {
                ArtKind.Cover => Pick("Poster") is string c ? c + "?w=600" : null,
                ArtKind.Landscape => Pick("TitledHeroArt", "SuperHeroArt") is string l ? l + "?w=920" : null,
                ArtKind.Hero => Pick("SuperHeroArt", "TitledHeroArt") is string h ? h + "?w=1920" : null,
                ArtKind.Square => Pick("BoxArt", "FeaturePromotionalSquareArt") is string q ? q + "?w=512" : null,
                _ => null, // the store's "Logo" is a square icon, not title art
            };
        }

        private static async Task<Dictionary<string, string>?> XboxImagesAsync(string productId)
        {
            try
            {
                var url = $"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={Uri.EscapeDataString(productId)}&market={UnifiedStore.Country}&languages=en-us&MS-CV=DGU1mcuYo0WMMp+F.1";
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                var images = new Dictionary<string, string>();
                foreach (var p in doc.RootElement.GetProperty("Products").EnumerateArray())
                {
                    if (!string.Equals(p.GetProperty("ProductId").GetString(), productId, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var lp in p.GetProperty("LocalizedProperties").EnumerateArray())
                        foreach (var i in lp.GetProperty("Images").EnumerateArray())
                        {
                            var purpose = i.GetProperty("ImagePurpose").GetString();
                            var uri = i.GetProperty("Uri").GetString();
                            if (purpose != null && !string.IsNullOrEmpty(uri) && !images.ContainsKey(purpose))
                                images[purpose] = uri.StartsWith("//") ? "https:" + uri : uri;
                        }
                }
                DebugLogger.Log($"[Art] Microsoft Store {productId}: {images.Count} image kinds");
                return images;
            }
            catch (Exception ex)
            {
                XboxImages.TryRemove(productId, out _); // try again next time
                DebugLogger.Log($"[Art] Microsoft Store lookup for {productId} failed: {ex.Message}");
                return null;
            }
        }

        // ── Steam ───────────────────────────────────────────────────────

        private static async Task<bool> DownloadSteamArtAsync(string? appId, ArtKind kind, string file)
        {
            if (string.IsNullOrEmpty(appId)) return false;
            foreach (var url in SteamCdnUrls(appId, kind))
                if (await DownloadAsync(url, file)) return true;
            return false;
        }

        private static IEnumerable<string> SteamCdnUrls(string appId, ArtKind kind)
        {
            var root = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/";
            var language = GameDisplayName.ArtCode();
            return kind switch
            {
                ArtKind.Cover => SteamArtUrls(root, "library_600x900", ".jpg", language, true),
                ArtKind.Landscape => SteamArtUrls(root, "header", ".jpg", language, false),
                ArtKind.Hero => SteamArtUrls(root, "library_hero", ".jpg", language, true),
                ArtKind.Logo => SteamArtUrls(root, "logo", ".png", language, true),
                _ => Array.Empty<string>(), // Steam has no square art
            };
        }

        /// <summary>
        /// One image in the languages Steam may have it in, then in English: only some games ship translated art, so a
        /// missing file answers 404 and the next name is tried. A translated picture wins over a sharper one, and 2x over
        /// 1x when the language is the same.
        /// </summary>
        private static IEnumerable<string> SteamArtUrls(string root, string name, string extension, string? language, bool twoX)
        {
            if (language != null && twoX) yield return $"{root}{name}_{language}_2x{extension}";
            if (language != null) yield return $"{root}{name}_{language}{extension}";
            if (twoX) yield return $"{root}{name}_2x{extension}";
            yield return $"{root}{name}{extension}";
        }

        /// <summary>Finds the Steam app ID for Steam games and exact matches from other stores.</summary>
        internal static async Task<string?> SteamAppIdAsync(Game game)
        {
            if (game.Source == GameSource.Steam) return game.SourceId;
            if (game.IsApp) return null;
            if (SteamShortcutAppId(game.LaunchTarget) is string shortcut) return shortcut;
            if (ApiKey == null || await SgdbGameIdAsync(game.MatchName, single: true) is not int gid)
                return await SteamTitleAppIdAsync(game.MatchName);
            if (SteamIdsForSgdb.TryGetValue(gid, out var cached)) return cached;
            string? steam = null;
            using (var doc = await GetJsonAsync($"https://www.steamgriddb.com/api/v2/games/id/{gid}?platformdata=steam"))
            {
                if (doc != null && doc.RootElement.TryGetProperty("data", out var d)
                    && d.TryGetProperty("external_platform_data", out var ext) && ext.TryGetProperty("steam", out var s)
                    && s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0 && s[0].TryGetProperty("id", out var sid))
                    steam = sid.ValueKind == JsonValueKind.String ? sid.GetString() : sid.GetRawText();
            }
            SteamIdsForSgdb[gid] = steam;
            return steam;
        }

        /// <summary>
        /// The Steam app in a steam://rungameid/ link (added Steam shortcuts). Shortcuts to non-Steam games use
        /// 64-bit ids with no store art, so only real app ids (below 2^32) count.
        /// </summary>
        public static string? SteamShortcutAppId(string? target)
        {
            const string prefix = "steam://rungameid/";
            if (target == null || !target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var id = new string(target[prefix.Length..].TakeWhile(char.IsDigit).ToArray());
            return ulong.TryParse(id, out var n) && n > 0 && n <= uint.MaxValue ? n.ToString() : null;
        }

        private static async Task<string?> FindSteamTitleAsync(string name, string title)
        {
            try
            {
                var results = await StoreBrowse.SteamSearchAsync(name);
                return results.Where(result => UnifiedStore.Key(result.Title) == title)
                    .Select(result => result.Id).Distinct().Take(2).ToArray() is [var appId] ? appId : null;
            }
            catch (Exception ex)
            {
                SteamTitleMatches.TryRemove(title, out _);
                RequestFailed();
                DebugLogger.Log($"[Art] Steam title lookup failed: {ex.Message}");
                return null;
            }
        }

        internal static Task<string?> SteamTitleAppIdAsync(string name)
        {
            string title = UnifiedStore.Key(name);
            return title.Length == 0 ? Task.FromResult<string?>(null) : SteamTitleMatches.GetOrAdd(title,
                _ => new Lazy<Task<string?>>(() => FindSteamTitleAsync(name, title))).Value;
        }

        // ── SteamGridDB ─────────────────────────────────────────────────

        /// <summary>SteamGridDB's art for a game, chosen without asking: a Steam game by its app ID, another by its title alone.</summary>
        private static async Task<List<ArtChoice>> SgdbListAsync(Game game, ArtKind kind)
        {
            if (game.Source == GameSource.Steam)
                return await SgdbArtAsync("steam/" + game.SourceId, kind);
            return await SgdbTitleChoicesAsync(game.MatchName, kind, single: true);
        }

        /// <summary>
        /// The SteamGridDB heroes a game may get as its banner without asking (<see cref="SgdbPick.AutomaticHeroes"/>),
        /// best first. A game on Steam (or a Steam shortcut) is found by its app ID; any other, or a Steam game SteamGridDB
        /// doesn't know by its ID, by its title, when exactly one SteamGridDB game has that name.
        /// </summary>
        private static async Task<List<SgdbImage>> SgdbAutomaticHeroesAsync(Game game)
        {
            const string query = "?types=static&nsfw=false&humor=false&epilepsy=false";
            var steam = game.Source == GameSource.Steam ? game.SourceId : SteamShortcutAppId(game.LaunchTarget);
            if (!string.IsNullOrEmpty(steam))
            {
                var byId = SgdbPick.AutomaticHeroes(await SgdbImagesAsync($"heroes/steam/{steam}{query}"));
                if (byId.Count > 0) return byId;
            }
            return await SgdbGameIdAsync(game.MatchName, single: true) is int id
                ? SgdbPick.AutomaticHeroes(await SgdbImagesAsync($"heroes/game/{id}{query}")) : new();
        }

        private static async Task<List<ArtChoice>> SgdbPickerChoicesAsync(Game game, ArtKind kind)
        {
            var steam = game.Source == GameSource.Steam ? game.SourceId : SteamShortcutAppId(game.LaunchTarget);
            if (!string.IsNullOrEmpty(steam))
            {
                var choices = await SgdbArtAsync("steam/" + steam, kind);
                if (choices.Count > 0) return choices;
            }
            return await SgdbTitleChoicesAsync(game.MatchName, kind);
        }

        private static async Task<List<ArtChoice>> SgdbTitleChoicesAsync(string name, ArtKind kind, bool single = false) =>
            await SgdbGameIdAsync(name, single) is int id
                ? await SgdbArtAsync("game/" + id, kind) : new();

        private static async Task<List<ArtChoice>> SgdbSearchChoicesAsync(string name, ArtKind kind)
        {
            var key = UnifiedStore.Key(name);
            if (key.Length == 0) return new();
            var matches = (await SgdbSearchAsync(name)).OrderByDescending(match => UnifiedStore.Key(match.Name) == key)
                .DistinctBy(match => match.Id).Take(5);
            var choices = await Task.WhenAll(matches.Select(async match =>
                (await SgdbArtAsync("game/" + match.Id, kind)).Take(12)
                    .Select(choice => choice with { Label = match.Name + " · SteamGridDB" })));
            return choices.SelectMany(result => result).ToList();
        }

        private static async Task<List<ArtChoice>> SgdbArtAsync(string gamePath, ArtKind kind)
        {
            var (path, query) = kind switch
            {
                ArtKind.Cover => ("grids", "?dimensions=600x900&nsfw=false&humor=false"),
                ArtKind.Landscape => ("grids", $"?dimensions={LandscapeWidth}x{LandscapeHeight},{LandscapeWidth / 2}x{LandscapeHeight / 2}&nsfw=false&humor=false"),
                ArtKind.Hero => ("heroes", "?nsfw=false&humor=false"),
                ArtKind.Square => ("grids", "?dimensions=512x512,1024x1024&nsfw=false&humor=false"),
                ArtKind.Icon => ("icons", "?nsfw=false&humor=false"),
                _ => ("logos", "?nsfw=false&humor=false"),
            };
            var items = new List<(int Rank, int Score, ArtChoice Choice)>();
            foreach (var image in await SgdbImagesAsync($"{path}/{gamePath}{query}"))
            {
                if (image.Url.EndsWith(".webm") || image.Url.EndsWith(".mp4")) continue;
                // A logo has the game's title in it, so the ones in the language in use come first (Steam itself ships no
                // logo for newer games, which leaves the community's).
                items.Add((kind == ArtKind.Logo ? LanguageRank(image.Language) : 0, image.Score * 1000 + image.Upvotes,
                    new ArtChoice($"SteamGridDB · {image.Style ?? "art"} · ▲{image.Upvotes}", image.Thumb, image.Url)));
            }
            return items.OrderByDescending(x => x.Rank).ThenByDescending(x => x.Score).Select(x => x.Choice).ToList();
        }

        /// <summary>The images in a SteamGridDB answer (<paramref name="request"/> is the API path after /api/v2/), as listed.</summary>
        private static async Task<List<SgdbImage>> SgdbImagesAsync(string request)
        {
            var images = new List<SgdbImage>();
            using var doc = await GetJsonAsync("https://www.steamgriddb.com/api/v2/" + request);
            if (doc == null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return images;
            static int Number(JsonElement item, string name) =>
                item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : 0;
            static string? Text(JsonElement item, string name) =>
                item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            static bool Flag(JsonElement item, string name) =>
                item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
            foreach (var i in data.EnumerateArray())
            {
                if (i.ValueKind != JsonValueKind.Object || Text(i, "url") is not { Length: > 0 } url) continue;
                images.Add(new SgdbImage(url, Text(i, "thumb") ?? url, Text(i, "style"), Number(i, "width"), Number(i, "height"),
                    Text(i, "mime"), Flag(i, "nsfw"), Flag(i, "humor"), Flag(i, "epilepsy"), Number(i, "score"), Number(i, "upvotes"),
                    Text(i, "language")));
            }
            return images;
        }

        /// <summary>
        /// Where a SteamGridDB logo's language ("en", "zh-cn", …) stands for us: 2 for the language in use, 1 for a logo
        /// that names none, 0 for another language. Chinese counts as the language in use for both scripts, since a title
        /// in Traditional characters is closer than an English one.
        /// </summary>
        private static int LanguageRank(string? language)
        {
            if (language == null) return 1;
            var tag = AppLanguage.Tag.Replace('_', '-');
            int dash = tag.IndexOf('-');
            return language.StartsWith(dash < 0 ? tag : tag[..dash], StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        }

        /// <summary>
        /// The SteamGridDB game for a title: with <paramref name="single"/> (art chosen without asking) only when exactly
        /// one game has the title's name (<see cref="SgdbPick.SingleExact"/>), otherwise the first that has it.
        /// </summary>
        private static async Task<int?> SgdbGameIdAsync(string name, bool single = false)
        {
            if (UnifiedStore.Key(name).Length == 0) return null;
            if (!SgdbMatches.TryGetValue(name, out var matches))
            {
                int failedBefore = Volatile.Read(ref _failedRequests);
                matches = await SgdbSearchAsync(name);
                // A search that failed says nothing about the title: it's asked again next time.
                if (Volatile.Read(ref _failedRequests) == failedBefore) SgdbMatches[name] = matches;
            }
            int? id = single ? SgdbPick.SingleExact(matches, name, UnifiedStore.Key) : SgdbPick.FirstExact(matches, name, UnifiedStore.Key);
            if (id == null && single && SgdbPick.FirstExact(matches, name, UnifiedStore.Key) != null)
                DebugLogger.Log($"[Art] SteamGridDB has more than one game named \"{name}\": none is used by itself");
            else if (id == null) DebugLogger.Log($"[Art] SteamGridDB has no exact match for \"{name}\"");
            return id;
        }

        private static async Task<List<(int Id, string Name)>> SgdbSearchAsync(string name)
        {
            var matches = new List<(int, string)>();
            using var doc = await GetJsonAsync("https://www.steamgriddb.com/api/v2/search/autocomplete/" + Uri.EscapeDataString(name));
            if (doc == null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return matches;
            foreach (var row in data.EnumerateArray())
                if (row.TryGetProperty("name", out var title) && title.GetString() is string found
                    && row.TryGetProperty("id", out var id) && id.TryGetInt32(out int value))
                    matches.Add((value, found));
            return matches;
        }

        private static async Task<JsonDocument?> GetJsonAsync(string url)
        {
            if (ApiKey == null) return null;
            try
            {
                var wait = SgdbPacer.Reserve(DateTime.UtcNow);
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
                using var res = await Http.SendAsync(req);
                if (!res.IsSuccessStatusCode)
                {
                    if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                    {
                        var retry = res.Headers.RetryAfter;
                        var asked = retry?.Delta ?? (retry?.Date is DateTimeOffset date ? date - DateTimeOffset.UtcNow : null);
                        SgdbPacer.Hold(DateTime.UtcNow, RequestPacer.BackOff(asked));
                    }
                    // "Not found" is an answer; anything else (too many requests, a server error) isn't.
                    if (res.StatusCode != System.Net.HttpStatusCode.NotFound) RequestFailed();
                    if (res.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                    {
                        Interlocked.Increment(ref _sgdbKeyRejections);
                        DebugLogger.Log($"[Art] SGDB turned the API key down ({(int)res.StatusCode}) for {url}");
                    }
                    else
                    {
                        if (res.StatusCode != System.Net.HttpStatusCode.NotFound) Interlocked.Increment(ref _sgdbFailures);
                        DebugLogger.Log($"[Art] SGDB {(int)res.StatusCode} for {url}");
                    }
                    return null;
                }
                return JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            }
            catch (Exception ex)
            {
                RequestFailed();
                Interlocked.Increment(ref _sgdbFailures);
                DebugLogger.Log($"[Art] SGDB request failed: {ex.Message}");
                return null;
            }
        }

        // ── Files ───────────────────────────────────────────────────────

        private static async Task<bool> ExistsAsync(string url)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, url);
                using var res = await Http.SendAsync(req);
                return res.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        private static async Task<bool> DownloadAsync(string url, string file)
        {
            try
            {
                using var res = await Http.GetAsync(url);
                if (!res.IsSuccessStatusCode)
                {
                    if ((int)res.StatusCode is 429 or >= 500) RequestFailed();
                    return false;
                }
                var tmp = file + ".tmp";
                await using (var fs = File.Create(tmp))
                    await res.Content.CopyToAsync(fs);
                bool replaced = File.Exists(file);
                File.Move(tmp, file, overwrite: true);
                if (replaced) FileChanged();
                return true;
            }
            catch (Exception ex)
            {
                RequestFailed();
                DebugLogger.Log($"[Art] download {url} failed: {ex.Message}");
                return false;
            }
        }

        private static string LegacyCachePath(Game game, ArtKind kind) =>
            Path.Combine(CacheDir, Safe(game.Key) + "_" + kind.ToString().ToLowerInvariant());

        // Keep new Steam-sized results separate so a refresh can replace old Store art without losing its fallback.
        private static string CachePath(Game game, ArtKind kind) => BaseCachePath(game, kind) + CorrectionPart(game);

        // An icon has no language.
        private static string BaseCachePath(Game game, ArtKind kind) =>
            LegacyCachePath(game, kind) + (kind == ArtKind.Icon ? "" : LanguagePart(game)) + (kind == ArtKind.Landscape ? "_steam_header" : "");

        /// <summary>
        /// Steam has some art per language, so the language belongs in the file name: without it, changing the language
        /// would keep showing the picture found for the old one. English art has no suffix, so English keeps the old names.
        /// </summary>
        private static string LanguagePart(Game game) =>
            game.Source == GameSource.Steam && GameDisplayName.ArtCode() is string language ? "_" + language : "";

        private static void DeleteCached(Game game, ArtKind kind)
        {
            var file = CachePath(game, kind);
            foreach (var f in new[] { file, file + "_local", file + "_store", file + ".miss", file + Settled }) TryDelete(f);
            if (kind == ArtKind.Landscape && !Overrides.ContainsKey(OverrideKey(game, kind)))
                TryDelete(LegacyCachePath(game, kind));
        }

        private static void TryDelete(string f)
        {
            try
            {
                if (!File.Exists(f)) return;
                File.Delete(f);
                // Markers and part-written downloads were never shown.
                if (!f.EndsWith(".miss", StringComparison.Ordinal) && !f.EndsWith(".tmp", StringComparison.Ordinal)
                    && !f.EndsWith(Settled, StringComparison.Ordinal)) FileChanged();
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] can't delete {f}: {ex.Message}"); }
        }

        private static string OverrideKey(Game game, ArtKind kind) => game.Key + "|" + kind;
        private static string PickedCacheKey(string url) => "picked_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

        private static ConcurrentDictionary<string, string> Overrides => ArtOverrides.Value;

        private static ConcurrentDictionary<string, string> LoadOverrides()
        {
            try
            {
                if (File.Exists(OverridesPath)
                    && JsonSerializer.Deserialize(File.ReadAllText(OverridesPath), ScarlettJsonContext.Default.DictionaryStringString) is { } saved)
                    return new ConcurrentDictionary<string, string>(saved);
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] read overrides failed: {ex.Message}"); }
            return new();
        }

        private static void SaveOverrides()
        {
            try { File.WriteAllText(OverridesPath, JsonSerializer.Serialize(new Dictionary<string, string>(Overrides), ScarlettJsonContext.Default.DictionaryStringString)); }
            catch (Exception ex) { DebugLogger.Log($"[Art] save overrides failed: {ex.Message}"); }
        }

        private static string Safe(string key)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) key = key.Replace(c, '_');
            return key;
        }
    }
}
