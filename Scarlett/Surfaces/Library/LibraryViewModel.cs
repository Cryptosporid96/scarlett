using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>A game's tile in Library → Achievements (it opens the game's achievements rather than the game).</summary>
    internal sealed record AchievementTile(Game Game);

    /// <summary>
    /// A tile of the Library's grid. <paramref name="Tag"/> is what it opens and how the cursor finds it again after a
    /// rebuild: a <see cref="LibraryEntry"/>, a <see cref="Game"/>, an <see cref="AchievementTile"/>, or one of
    /// <see cref="LibraryViewModel"/>'s tags for Recent unlocks and the Add tiles.
    /// </summary>
    /// <param name="Achievements">For an <see cref="AchievementTile"/>: how far along the game is.</param>
    internal sealed record LibraryTile(object Tag, AchievementGameSummary? Achievements = null);

    /// <summary>
    /// How a collection's tiles are drawn: <see cref="Cover"/>, its art in a cover's shape (the game lists);
    /// <see cref="Icon"/>, each one's own icon alone with its name under it (Apps). Contract words <c>cover</c> and <c>icon</c>.
    /// </summary>
    internal enum LibraryTileShape { Cover, Icon }

    /// <summary>
    /// What a rail entry lists: its tiles in order, and how many games or apps matched (not counting the extra tiles). It
    /// is also the list of its tiles, so a layout's list or carousel on <c>library.tiles</c> draws them as they are, with
    /// no copy: <see cref="Count"/> stays the count matched, and the list's own count is the tiles'.
    /// </summary>
    internal sealed record LibraryListing(IReadOnlyList<LibraryTile> Tiles, int Count) : IReadOnlyList<LibraryTile>
    {
        LibraryTile IReadOnlyList<LibraryTile>.this[int index] => Tiles[index];

        int IReadOnlyCollection<LibraryTile>.Count => Tiles.Count;

        public IEnumerator<LibraryTile> GetEnumerator() => Tiles.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => Tiles.GetEnumerator();

        /// <summary>How the tiles are drawn: the collection's <see cref="LibraryCollection.Shape"/> (covers for the fixed pages).</summary>
        public LibraryTileShape Shape { get; init; }

        /// <summary>
        /// The tile with this key (<see cref="LibraryViewModel.TileKey"/>), or null. Titles are grouped afresh whenever the
        /// library changes, so after a rebuild the cursor finds its tile again by key, not by the object it was on.
        /// </summary>
        public LibraryTile? Find(string? key) => key == null ? null : Tiles.FirstOrDefault(tile => LibraryViewModel.TileKey(tile.Tag) == key);
    }

    /// <summary>What a collection is asked to list with: the search bar's text, the sort and the store filter (null for every store).</summary>
    internal sealed record LibraryQuery(string Search, LibrarySort Sort, GameSource? Store);

    /// <summary>
    /// library.collection: a list of games or apps in the Library's rail.
    /// </summary>
    /// <param name="Label">The rail's name for it, read each time the rail is drawn.</param>
    /// <param name="List">What it lists for a query: its tiles in order and how many games or apps matched.</param>
    /// <param name="Count">The count the rail shows next to it.</param>
    /// <param name="Sorted">Sort and filter applies to it.</param>
    /// <param name="Shape">How its tiles are drawn: covers unless it says icons.</param>
    internal sealed record LibraryCollection(Func<string> Label, Func<LibraryQuery, LibraryListing> List, Func<int> Count,
        bool Sorted = false, LibraryTileShape Shape = LibraryTileShape.Cover);

    /// <summary>What the Library's rail is laid out for, the context collections' visibility is asked about: how many games and apps are hidden.</summary>
    internal sealed record LibraryRailContext(int Hidden);

    /// <summary>
    /// The Library page's model: the rail's entries, by ID, with one picked, the sort and the store filter, the search, and
    /// what the picked entry lists. The rail is the collections registered on <c>library.collection</c> that show for it
    /// (Hidden only when something is hidden), with two fixed pages among them by their order: Achievements (only while
    /// time played shows), which lists the games with unlocks, and Downloads, whose list is the downloads' own (the view
    /// keeps it). After every action and <see cref="LayOut"/> it announces each feed that changed
    /// (<see cref="SurfaceModel.FeedChanged"/>), as Home's model does; with nothing listening nothing is noted.
    /// </summary>
    internal sealed class LibraryViewModel : SurfaceModel
    {
        // Data feeds
        public const string SectionsFeed = "library.sections", SectionFeed = "library.section", CountsFeed = "library.counts",
            TilesFeed = "library.tiles", SortFeed = "library.sort", StoreFeed = "library.store", StoresFeed = "library.stores";

        // Actions
        public const string SelectSection = "library.section.select", PreviousSection = "library.section.previous",
            NextSection = "library.section.next", SortBy = "library.sort.set", FilterStore = "library.store.set",
            Search = "library.search", Open = "library.open";

        /// <summary>The extra tiles' tags: Recent unlocks leads Achievements; an Add tile ends a list when nothing is searched.</summary>
        public const string RecentUnlocksTag = "achievements:recent", AddGameTag = "add:game", AddAppTag = "add:app",
            AddEmulatedTag = "add:emulated";

        /// <summary>What a tile stands for, kept across rebuilds: a title's key, a game's key (an achievement tile's game), or an extra's tag.</summary>
        public static string? TileKey(object? tag) => tag switch
        {
            LibraryEntry entry => entry.Key,
            Game game => game.Key,
            AchievementTile tile => tile.Game.Key,
            string extra => extra,
            _ => null,
        };

        /// <summary>The contribution point's ID.</summary>
        public const string PointId = "library.collection";

        /// <summary>The rail's entries' IDs: the built-in collections and the two fixed pages (Achievements and Downloads).</summary>
        public const string Installed = "installed", AllGames = "allGames", Emulated = "emulated", Achievements = "achievements",
            Apps = "apps", Downloads = "downloads", Hidden = "hidden";

        /// <summary>Where the fixed pages go among the collections, as order hints: a collection with the same hint comes first.</summary>
        public const int AchievementsOrder = 300, DownloadsOrder = 500;

        /// <summary>The sorts, in the order Sort and filter lists them.</summary>
        public static readonly LibrarySort[] Sorts = { LibrarySort.Recent, LibrarySort.Alphabetical, LibrarySort.MostPlayed };

        private readonly ContributionRegistry _registry;
        private readonly ContributionPoint<LibraryCollection, LibraryRailContext> _point;
        private readonly Func<IReadOnlyList<LibraryEntry>> _entries;
        private readonly Func<IReadOnlyList<Game>> _hidden;
        private readonly Func<List<(Game Game, AchievementGameSummary Summary)>?> _achievements;
        private readonly Func<int> _downloads;
        private readonly Action<LibraryEntry> _openEntry;
        private readonly Action<Game> _openGame, _openAchievements;
        private readonly Action _openRecentUnlocks, _addEmulated;
        private readonly Action<bool> _addProgram;

        private string? _pending;
        private List<(Game Game, AchievementGameSummary Summary)>? _achievementGames;
        /// <summary>How many games Library → Achievements showed when the rail was last laid out (the rail's count).</summary>
        private int _achievementCount;

        /// <param name="registry">Where the rail's collections are registered (<see cref="LibraryCollections.Register"/> for the built-ins).</param>
        /// <param name="point">The collections' point, <c>library.collection</c>.</param>
        /// <param name="entries">Every title in the library with its copies (LibraryFeed), for the stores Sort and filter offers.</param>
        /// <param name="hidden">The hidden games and apps, for the rail's context.</param>
        /// <param name="achievements">The games with unlocks in the record, the latest first; null while time played and achievements are hidden.</param>
        /// <param name="downloads">How many downloads there are.</param>
        /// <param name="openEntry">Opens a title's page.</param>
        /// <param name="openGame">Opens a game's or app's page (Apps and Hidden list games, not titles).</param>
        /// <param name="openAchievements">Opens a game's achievements.</param>
        /// <param name="openRecentUnlocks">Opens the newest unlocks across every game.</param>
        /// <param name="addProgram">Adds a game (false) or an app (true).</param>
        /// <param name="addEmulated">Adds emulated games.</param>
        public LibraryViewModel(ContributionRegistry registry, ContributionPoint<LibraryCollection, LibraryRailContext> point,
            Func<IReadOnlyList<LibraryEntry>> entries, Func<IReadOnlyList<Game>> hidden,
            Func<List<(Game Game, AchievementGameSummary Summary)>?> achievements, Func<int> downloads, Action<LibraryEntry> openEntry, Action<Game> openGame, Action<Game> openAchievements, Action openRecentUnlocks,
            Action<bool> addProgram, Action addEmulated)
        {
            _registry = registry;
            _point = point;
            _entries = entries;
            _hidden = hidden;
            _achievements = achievements;
            _downloads = downloads;
            _openEntry = openEntry;
            _openGame = openGame;
            _openAchievements = openAchievements;
            _openRecentUnlocks = openRecentUnlocks;
            _addProgram = addProgram;
            _addEmulated = addEmulated;

            AddFeed(SectionsFeed, () => Sections);
            AddFeed(SectionFeed, () => Section);
            AddFeed(CountsFeed, () => Counts());
            AddFeed(TilesFeed, () => List());
            AddFeed(SortFeed, () => Sort);
            AddFeed(StoreFeed, () => StoreFilter);
            AddFeed(StoresFeed, () => Stores());

            AddAction(SelectSection, arg =>
            {
                if (arg is not int index || index < 0 || index >= Sections.Count) return false;
                var before = Note();
                Index = index;
                Tell(before);
                return true;
            });
            AddAction(PreviousSection, _ => Step(-1));
            AddAction(NextSection, _ => Step(+1));
            AddAction(SortBy, arg =>
            {
                if (arg is not LibrarySort sort) return false;
                var before = Note();
                Sort = sort;
                Tell(before);
                return true;
            });
            AddAction(FilterStore, arg =>
            {
                var before = Note();
                StoreFilter = arg as GameSource?;
                Tell(before);
                return true;
            });
            AddAction(Search, arg =>
            {
                if (arg is not string query) return false;
                var before = Note();
                Query = query;
                Tell(before);
                return true;
            });
            AddAction(Open, OpenTile);
        }

        /// <summary>The rail's entries' IDs, top to bottom, as last laid out.</summary>
        public IReadOnlyList<string> Sections { get; private set; } = Array.Empty<string>();

        /// <summary>The picked entry's place on the rail.</summary>
        public int Index { get; private set; }

        /// <summary>The picked entry's ID; null before the rail is laid out.</summary>
        public string? Section => Index >= 0 && Index < Sections.Count ? Sections[Index] : null;

        public LibrarySort Sort { get; private set; } = LibrarySort.Recent;

        /// <summary>The store the game lists are narrowed to, or null for every store.</summary>
        public GameSource? StoreFilter { get; private set; }

        /// <summary>What the search bar holds; empty lists the entry as it is.</summary>
        public string Query { get; private set; } = "";

        /// <summary>
        /// Sorting and the store filter apply to the picked entry: a collection that says so (the game lists, not Apps or
        /// Hidden) and Downloads, but not Achievements.
        /// </summary>
        public bool HasSort => Section switch
        {
            null or Achievements => false,
            Downloads => true,
            string id => Collection(id)?.Sorted ?? false,
        };

        /// <summary>The collection registered with this ID, or null (a fixed page, or nothing).</summary>
        public LibraryCollection? Collection(string id) => _registry.Find(_point, id)?.Value;

        /// <summary>The collection with this ID is one of Scarlett's own, not a plugin's (whose code runs only when the Library asks).</summary>
        public bool IsBuiltIn(string id) => _registry.Find(_point, id)?.Owner == ContributionRegistry.ScarlettOwner;

        /// <summary>The next time the rail is laid out, it picks this entry (where something just added landed).</summary>
        public void ShowNext(string id) => _pending = id;

        /// <summary>
        /// Lays the rail out again from the registry and the library as they are now, keeping the picked place (or the one
        /// asked for): the collections that show, with the fixed pages put in by their order hints.
        /// </summary>
        public void LayOut()
        {
            var before = Note();
            // Achievements go with time played: hidden together (Settings → Home → Time played and achievements).
            _achievementGames = _achievements();
            _achievementCount = _achievementGames?.Count ?? 0;
            var fixedPages = new List<(string Id, int Order)>();
            if (_achievementGames != null) fixedPages.Add((Achievements, AchievementsOrder));
            fixedPages.Add((Downloads, DownloadsOrder));

            var sections = new List<string>();
            int next = 0;
            foreach (var collection in _registry.Visible(_point, new LibraryRailContext(_hidden().Count)))
            {
                // A fixed page's ID belongs to the page, so a collection can't take its place.
                if (collection.Id is Achievements or Downloads) continue;
                while (next < fixedPages.Count && fixedPages[next].Order < collection.Order) sections.Add(fixedPages[next++].Id);
                sections.Add(collection.Id);
            }
            while (next < fixedPages.Count) sections.Add(fixedPages[next++].Id);
            Sections = sections;
            if (_pending is string requested)
            {
                Index = Math.Max(0, sections.IndexOf(requested));
                _pending = null;
            }
            Index = Math.Clamp(Index, 0, sections.Count - 1);
            Tell(before);
        }

        /// <summary>
        /// The count the rail shows next to an entry. Achievements counts the games as last laid out; a collection that
        /// can't count is logged and counts 0.
        /// </summary>
        public int Count(string id)
        {
            switch (id)
            {
                case Downloads: return _downloads();
                case Achievements: return _achievementCount;
            }
            if (_registry.Find(_point, id) is not { } collection) return 0;
            try { return collection.Value.Count(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] {collection.Owner}'s collection {collection.Id} couldn't count: {ex.Message}");
                return 0;
            }
        }

        /// <summary>How many games or apps each entry lists, by its ID, in the rail's order.</summary>
        public Dictionary<string, int> Counts()
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var id in Sections) counts[id] = Count(id);
            return counts;
        }

        /// <summary>The stores Sort and filter offers: every store (null) first, then each one a title in the library is from.</summary>
        public List<GameSource?> Stores()
        {
            var entries = _entries();
            var stores = new List<GameSource?> { null };
            foreach (GameSource source in Enum.GetValues<GameSource>())
                if (entries.Any(e => e.Sources.Contains(source))) stores.Add(source);
            return stores;
        }

        /// <summary>
        /// What the picked entry lists now, searched, filtered and sorted (Installed's before the rail is laid out), in its
        /// collection's tile shape. Downloads lists nothing here; a collection that can't list is logged and lists nothing.
        /// </summary>
        public LibraryListing List()
        {
            string query = Query;
            string id = Section ?? Installed;
            switch (id)
            {
                case Downloads:
                    return new LibraryListing(Array.Empty<LibraryTile>(), 0);
                case Achievements:
                {
                    var tiles = new List<LibraryTile>();
                    if (query.Length == 0) tiles.Add(new LibraryTile(RecentUnlocksTag));
                    int count = 0;
                    foreach (var (g, s) in _achievementGames ?? new())
                    {
                        if (!LibraryCatalog.MatchesSearch(g.Name, query)) continue;
                        tiles.Add(new LibraryTile(new AchievementTile(g), s));
                        count++;
                    }
                    return new LibraryListing(tiles, count);
                }
            }
            if (_registry.Find(_point, id) is not { } collection) return new LibraryListing(Array.Empty<LibraryTile>(), 0);
            try { return collection.Value.List(new LibraryQuery(query, Sort, StoreFilter)) with { Shape = collection.Value.Shape }; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] {collection.Owner}'s collection {collection.Id} couldn't list: {ex.Message}");
                return new LibraryListing(Array.Empty<LibraryTile>(), 0);
            }
        }

        /// <summary>LT and RT: the entry above or below, round the ends.</summary>
        private bool Step(int delta)
        {
            if (Sections.Count == 0) return false;
            var before = Note();
            Index = (Index + delta + Sections.Count) % Sections.Count;
            Tell(before);
            return true;
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds' values as a listener was last told them, to compare a change with.</summary>
        private sealed record Values(IReadOnlyList<string> Sections, string? Section, Dictionary<string, int> Counts, LibraryListing Tiles, LibrarySort Sort,
            GameSource? Store, List<GameSource?> Stores);

        /// <summary>
        /// The values as last told, kept only while something listens: the rail's IDs, one count per entry, the picked
        /// entry's listing (the tiles the grid was last told of, not the library) and the stores. Forgotten as soon as a
        /// change finds nobody listening.
        /// </summary>
        private Values? _told;

        private Values Now() => new(Sections, Section, Counts(), List(), Sort, StoreFilter, Stores());

        /// <summary>
        /// What a change is compared with: the values as last told, since the counts, the tiles and the stores read the
        /// library live and it may have changed outside the model before the change (a lay-out is called after it has),
        /// or the values now when nothing was told yet. Null when nothing listens, so nothing is noted or kept.
        /// </summary>
        private Values? Note()
        {
            if (!HasFeedListeners) return _told = null;
            return _told ??= Now();
        }

        /// <summary>
        /// Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent,
        /// and keeps the values as told. The counts, the tiles and the stores are compared by value: the tiles count as
        /// changed when they list other tiles (by <see cref="TileKey"/>), other progress, or in another shape.
        /// </summary>
        private void Tell(Values? before)
        {
            if (before == null) return;
            var now = _told = Now();
            if (!before.Sections.SequenceEqual(now.Sections)) Announce(SectionsFeed);
            if (before.Section != now.Section) Announce(SectionFeed);
            if (!SameCounts(before.Counts, now.Counts)) Announce(CountsFeed);
            if (!SameTiles(before.Tiles, now.Tiles)) Announce(TilesFeed);
            if (before.Sort != now.Sort) Announce(SortFeed);
            if (before.Store != now.Store) Announce(StoreFeed);
            if (!before.Stores.SequenceEqual(now.Stores)) Announce(StoresFeed);
        }

        /// <summary>The same entries in the same order, with the same counts.</summary>
        public static bool SameCounts(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b) =>
            a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out int count) && count == kv.Value) && a.Keys.SequenceEqual(b.Keys);

        /// <summary>The same tiles (by key, with the same progress) in the same order and shape, and the same count.</summary>
        public static bool SameTiles(LibraryListing a, LibraryListing b)
        {
            if (a.Shape != b.Shape || a.Count != b.Count || a.Tiles.Count != b.Tiles.Count) return false;
            for (int i = 0; i < a.Tiles.Count; i++)
                if (TileKey(a.Tiles[i].Tag) != TileKey(b.Tiles[i].Tag) || a.Tiles[i].Achievements != b.Tiles[i].Achievements) return false;
            return true;
        }

        private bool OpenTile(object? tag)
        {
            switch (tag)
            {
                // A layout's list or carousel on library.tiles opens its picked tile.
                case LibraryTile tile: return OpenTile(tile.Tag);
                case LibraryEntry entry: _openEntry(entry); return true;
                case Game game: _openGame(game); return true;
                case AchievementTile tile: _openAchievements(tile.Game); return true;
                case RecentUnlocksTag: _openRecentUnlocks(); return true;
                case AddEmulatedTag: _addEmulated(); return true;
                case string add when add.StartsWith("add:", StringComparison.Ordinal): _addProgram(add == AddAppTag); return true;
                default: return false;
            }
        }
    }
}
