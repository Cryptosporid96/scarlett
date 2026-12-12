using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    internal enum GamePassShelfKind { Recommended, BecauseYouPlayed, List, Genre, All }

    /// <summary>A row of Game Pass.</summary>
    /// <param name="Kind">What the row is, which gives its title.</param>
    /// <param name="Name">The curated list's or genre's fixed English name, or the game a "Because you played" row is for; empty otherwise.</param>
    /// <param name="Games">Everything on it, as its View all grid shows them.</param>
    /// <param name="Ranked">Most popular: numbered covers, ten of them, always ending with View all.</param>
    internal sealed record GamePassShelf(GamePassShelfKind Kind, string Name, List<StoreItem> Games, bool Ranked = false)
    {
        private int Limit => Ranked ? 10 : StoreViewModel.ShelfPreview;

        /// <summary>The games the row previews.</summary>
        public IEnumerable<StoreItem> Shown => Games.Take(Limit);

        /// <summary>The row ends with a View all tile.</summary>
        public bool ViewAll => Ranked || Games.Count > Limit;
    }

    /// <summary>What a Game Pass layout is made from (GamePassViewModel.Inputs). Equal when every list is the same one.</summary>
    /// <param name="Catalog">Every game included with Game Pass.</param>
    /// <param name="Extras">The list games not in the catalog yet.</param>
    /// <param name="Lists">The curated lists' product IDs by their fixed English titles.</param>
    /// <param name="Library">The library's games.</param>
    /// <param name="Installed">The store IDs of installed games.</param>
    /// <param name="Ready">The catalog's last load has finished.</param>
    /// <param name="Today">The day, which the featured block's coming-soon dates are counted from.</param>
    internal sealed record GamePassInputs(List<StoreItem> Catalog, List<StoreItem> Extras, Dictionary<string, List<string>> Lists,
        IEnumerable<Game> Library, HashSet<string> Installed, bool Ready, DateOnly Today);

    /// <summary>The rows and the featured block worked out from <paramref name="From"/> (GamePassViewModel.Plan).</summary>
    internal sealed record GamePassPlan(GamePassInputs From, IReadOnlyList<GamePassShelf> Shelves, FrontPicks.GamePass<StoreItem>? Front,
        int LeavingIndex, int ComingIndex);

    /// <summary>
    /// The Game Pass page's model: shelves recommended from the games you play, the curated lists, the biggest genres and
    /// every game; a featured block with what's leaving and coming; and the search, which filters the catalog as you type.
    /// Moving along and between shelves is the shelves control's own, so actions take the tile they act on. After every
    /// change it makes, and when told the catalog changed (<see cref="CatalogChanged"/>), it announces each feed whose
    /// value differs from the one it last announced (<see cref="SurfaceModel.FeedChanged"/>); with nothing listening
    /// nothing is noted.
    /// </summary>
    internal sealed class GamePassViewModel : SurfaceModel
    {
        // Data feeds
        public const string LoadingFeed = "gamepass.loading", FrontFeed = "gamepass.front", ShelvesFeed = "gamepass.shelves",
            GamesFeed = "gamepass.games", ResultsFeed = "gamepass.search.results";

        // Actions
        public const string Open = "gamepass.open", OpenAll = "gamepass.all", Search = "gamepass.search";

        private const string ViewAllPrefix = "gpall:";

        private readonly Func<List<StoreItem>> _catalog, _extras;
        private readonly Func<Dictionary<string, List<string>>> _lists;
        private readonly IReadOnlyList<string> _listTitles;
        private readonly Func<bool> _loading, _ready;
        private readonly Func<IEnumerable<Game>> _library;
        private readonly Func<string, string> _key;
        private readonly Action<StoreItem> _openGame;
        private readonly Action<GamePassShelf> _openShelf;

        /// <param name="catalog">Every game included with Game Pass (GamePassFeed).</param>
        /// <param name="extras">The list games not in the catalog yet (GamePassFeed).</param>
        /// <param name="lists">The curated lists' product IDs by their fixed English titles (GamePassFeed).</param>
        /// <param name="listTitles">The curated lists' titles, in the order their shelves come.</param>
        /// <param name="loading">The catalog is loading.</param>
        /// <param name="ready">The catalog's last load has finished.</param>
        /// <param name="library">The library's games, for recommendations from the ones you played last.</param>
        /// <param name="key">A title's store key (UnifiedStore.Key), to match library games to the catalog by name.</param>
        /// <param name="openGame">Opens a game's page.</param>
        /// <param name="openShelf">Opens a row's View all grid.</param>
        public GamePassViewModel(Func<List<StoreItem>> catalog, Func<List<StoreItem>> extras, Func<Dictionary<string, List<string>>> lists,
            IReadOnlyList<string> listTitles, Func<bool> loading, Func<bool> ready, Func<IEnumerable<Game>> library, Func<string, string> key,
            Action<StoreItem> openGame, Action<GamePassShelf> openShelf)
        {
            _catalog = catalog;
            _extras = extras;
            _lists = lists;
            _listTitles = listTitles;
            _loading = loading;
            _ready = ready;
            _library = library;
            _key = key;
            _openGame = openGame;
            _openShelf = openShelf;

            AddFeed(LoadingFeed, () => _loading());
            AddFeed(FrontFeed, () => Front);
            AddFeed(ShelvesFeed, () => Shelves);
            AddFeed(GamesFeed, () => Games(Shelves));
            AddFeed(ResultsFeed, () => Query.Length > 0 ? Matches(Query) : null);

            AddAction(Open, arg => arg is StoreItem tile && OpenTile(tile));
            AddAction(OpenAll, _ => { _openShelf(All); return true; });
            AddAction(Search, arg =>
            {
                if (arg is not string query) return false;
                var before = Before();
                Query = query.Trim();
                Tell(before);
                return true;
            });
        }

        /// <summary>The rows, top to bottom, as last built.</summary>
        public IReadOnlyList<GamePassShelf> Shelves { get; private set; } = Array.Empty<GamePassShelf>();

        /// <summary>The featured block's games, or null before the catalog loads.</summary>
        public FrontPicks.GamePass<StoreItem>? Front { get; private set; }

        /// <summary>The Leaving soon and Coming soon rows' places among <see cref="Shelves"/>; -1 without them.</summary>
        public int LeavingIndex { get; private set; } = -1;
        public int ComingIndex { get; private set; } = -1;

        /// <summary>
        /// The games the rows show, row by row (<c>gamepass.games</c>): one flat list for a layout's list or carousel, since
        /// a feed can't be one per shelf. Read from the rows as they are read, so nothing more is kept.
        /// </summary>
        public static List<StoreItem> Games(IReadOnlyList<GamePassShelf> shelves)
        {
            var games = new List<StoreItem>();
            foreach (var shelf in shelves) games.AddRange(shelf.Shown);
            return games;
        }

        /// <summary>What the search box holds; empty shows the shelves.</summary>
        public string Query { get; private set; } = "";

        /// <summary>Every game, as X and the header's All games open it.</summary>
        public GamePassShelf All => new(GamePassShelfKind.All, "", _catalog());

        /// <summary>Lays the rows and the featured block out again from the catalog and the library as they are now.</summary>
        /// <param name="installed">The store IDs of installed games, which recommendations and the featured block skip.</param>
        public void Build(HashSet<string> installed) => Apply(Plan(Inputs(installed)));

        /// <summary>
        /// What a layout is made from, as it is now: read on the thread the model lives on, so that <see cref="Plan"/> can
        /// run on any thread. Each part is a list the feed or the library hands out whole and never changes afterwards (a
        /// change is a new list), so two equal inputs (the same lists, load state and day) make the same layout.
        /// </summary>
        public GamePassInputs Inputs(HashSet<string> installed) =>
            new(_catalog(), _extras(), _lists(), _library(), installed, _ready(), DateOnly.FromDateTime(DateTime.Today));

        /// <summary>Puts a layout from <see cref="Plan"/> in place: the rows and the featured block the page shows.</summary>
        public void Apply(GamePassPlan layout)
        {
            var before = Before();
            Shelves = layout.Shelves;
            Front = layout.Front;
            LeavingIndex = layout.LeavingIndex;
            ComingIndex = layout.ComingIndex;
            Tell(before);
        }

        /// <summary>
        /// Works out the rows and the featured block from <paramref name="inputs"/> alone, changing nothing here: the
        /// Game Pass tab runs it off the UI thread when the catalog lands, then puts it in place with <see cref="Apply"/>.
        /// </summary>
        public GamePassPlan Plan(GamePassInputs inputs)
        {
            var catalog = inputs.Catalog;
            var installed = inputs.Installed;
            var byId = catalog.Concat(inputs.Extras).GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var curated = inputs.Lists.ToDictionary(pair => pair.Key, pair => pair.Value.Where(byId.ContainsKey)
                .Select(id => byId[id]).DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToList());
            List<StoreItem> List(string title) => curated.GetValueOrDefault(title) ?? new();
            var popular = List("Most popular");
            var popularRank = popular.Select((i, n) => (i.Id, n)).ToDictionary(x => x.Id, x => x.n, StringComparer.OrdinalIgnoreCase);
            int Rank(StoreItem i) => popularRank.TryGetValue(i.Id, out var r) ? r : 1000;

            var shelves = new List<GamePassShelf>();
            // Recommendations: genres of the games you play (Game Pass ones we know the genre of), most recent first.
            var genreWeight = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            StoreItem? recentGp = null;
            // Each played game's match is the first catalog game with its store ID or its title's key. The catalog's first
            // place for each ID and each key is found once, rather than every catalog title's key worked out again for
            // each of the fifteen games (thousands of keys per build); the earlier of the two places is that first match.
            Dictionary<string, int>? firstById = null, firstByKey = null;
            StoreItem? Match(Game game)
            {
                if (catalog.Count == 0) return null;
                if (firstById == null)
                {
                    firstById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    firstByKey = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int i = 0; i < catalog.Count; i++)
                    {
                        firstById.TryAdd(catalog[i].Id, i);
                        firstByKey.TryAdd(_key(catalog[i].Title), i);
                    }
                }
                int at = int.MaxValue;
                if (game.StoreId != null && firstById.TryGetValue(game.StoreId, out int idAt)) at = idAt;
                if (firstByKey!.TryGetValue(_key(game.MatchName), out int keyAt)) at = Math.Min(at, keyAt);
                return at < catalog.Count ? catalog[at] : null;
            }
            foreach (var g in inputs.Library.Where(g => !g.IsApp).OrderByDescending(g => g.LastPlayed).Take(15).Select((g, n) => (g, n)))
            {
                var match = Match(g.g);
                if (match?.Categories is not { Count: > 0 } cats) continue;
                recentGp ??= g.g.LastPlayed > 0 ? match : null;
                foreach (var c in cats) genreWeight[c] = genreWeight.GetValueOrDefault(c) + 1.0 / (1 + g.n * 0.3);
            }
            var notMine = catalog.Where(i => !installed.Contains(i.Id)).ToList();
            List<StoreItem> recommended = genreWeight.Count > 0
                ? notMine.Select(i => (i, score: (i.Categories ?? new()).Sum(c => genreWeight.GetValueOrDefault(c)) + (Rank(i) < 1000 ? 0.5 : 0)))
                         .Where(x => x.score > 0).OrderByDescending(x => x.score).ThenBy(x => Rank(x.i)).Select(x => x.i).Take(30).ToList()
                : new();
            if (recommended.Count < 10) recommended = recommended.Concat(popular.Concat(List("Recently added")).Where(i => !installed.Contains(i.Id))).Distinct().Take(30).ToList();
            shelves.Add(new(GamePassShelfKind.Recommended, "", recommended));
            if (recentGp?.Categories is { Count: > 0 } rc)
            {
                var recentKey = _key(recentGp.Title);
                var played = inputs.Library.OrderByDescending(g => g.LastPlayed).First(g => _key(g.MatchName) == recentKey || g.StoreId == recentGp.Id);
                var similar = notMine.Where(i => i.Id != recentGp.Id && i.Categories != null && i.Categories.Intersect(rc).Any()).OrderBy(Rank).Take(30).ToList();
                if (similar.Count >= 4) shelves.Add(new(GamePassShelfKind.BecauseYouPlayed, played.Name, similar));
            }
            int leavingIndex = -1, comingIndex = -1;
            foreach (var title in _listTitles)
                if (List(title) is { Count: > 0 } l)
                {
                    if (title == "Leaving soon") leavingIndex = shelves.Count;
                    if (title == "Coming soon") comingIndex = shelves.Count;
                    shelves.Add(new(GamePassShelfKind.List, title, l, Ranked: ReferenceEquals(l, popular)));
                }

            // Genres, biggest first
            foreach (var genre in catalog.SelectMany(i => (i.Categories ?? new()).Take(1)).GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
                                         .Where(g => g.Count() >= 6).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(8))
                shelves.Add(new(GamePassShelfKind.Genre, genre, catalog.Where(i => i.Categories?.FirstOrDefault()?.Equals(genre, StringComparison.OrdinalIgnoreCase) == true).OrderBy(Rank).ThenBy(i => i.Title).ToList()));

            shelves.Add(new(GamePassShelfKind.All, "", catalog));

            var front = inputs.Ready && catalog.Count > 0
                ? FrontPicks.ForGamePass(List, recommended, item => item.Id, item => installed.Contains(item.Id), item => item.ReleaseDate, inputs.Today)
                : null;
            return new GamePassPlan(inputs, shelves, front, leavingIndex, comingIndex);
        }

        /// <summary>
        /// The catalog started or finished loading (GamePassFeed): the feeds read from it are compared with the ones last
        /// announced, and each that differs is announced.
        /// </summary>
        public void CatalogChanged() => Tell(HasFeedListeners ? _told : null);

        /// <summary>The catalog's and the lists' games whose titles match, each once, by title.</summary>
        public List<StoreItem> Matches(string query) => _catalog().Concat(_extras())
            .Where(game => LibraryCatalog.MatchesSearch(game.Title, query))
            .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

        public static string ViewAllId(int index) => ViewAllPrefix + index;

        public static bool IsViewAll(string id) => id.StartsWith(ViewAllPrefix, StringComparison.Ordinal);

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds' values at a moment, to compare with another.</summary>
        private sealed record Values(bool Loading, FrontPicks.GamePass<StoreItem>? Front, IReadOnlyList<GamePassShelf> Shelves, List<StoreItem>? Results);

        /// <summary>The feeds' values as last announced; kept only while something listens.</summary>
        private Values? _told;

        private Values Note() => new(_loading(), Front, Shelves, Query.Length > 0 ? Matches(Query) : null);

        /// <summary>The values to compare a change with: the ones last announced, or now's; null when nothing listens, so nothing is noted.</summary>
        private Values? Before() => HasFeedListeners ? _told ?? Note() : null;

        /// <summary>
        /// Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent,
        /// and keeps the values for the next change. With nothing to compare with (the catalog changed before anything was
        /// noted), every feed is announced. The front, the shelves and the results are compared by the games they hold,
        /// not by the lists that hold them.
        /// </summary>
        private void Tell(Values? before)
        {
            if (!HasFeedListeners) { _told = null; return; }
            var now = Note();
            _told = now;
            if (before == null || before.Loading != now.Loading) Announce(LoadingFeed);
            if (before == null || !SameFront(before.Front, now.Front)) Announce(FrontFeed);
            if (before == null || !SameShelves(before.Shelves, now.Shelves)) Announce(ShelvesFeed);
            if (before == null || !SameGames(Games(before.Shelves), Games(now.Shelves))) Announce(GamesFeed);
            if (before == null || !SameGames(before.Results, now.Results)) Announce(ResultsFeed);
        }

        /// <summary>The same games, by ID, in the same order; none and none are the same, none and an empty list aren't.</summary>
        public static bool SameGames(IReadOnlyList<StoreItem>? a, IReadOnlyList<StoreItem>? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!string.Equals(a[i].Id, b[i].Id, StringComparison.Ordinal)) return false;
            return true;
        }

        /// <summary>The same feature, picked from the same shelf, and the same games leaving and coming.</summary>
        public static bool SameFront(FrontPicks.GamePass<StoreItem>? a, FrontPicks.GamePass<StoreItem>? b)
        {
            if (a == null || b == null) return a == b;
            bool sameFeature = a.Feature == null || b.Feature == null
                ? a.Feature == b.Feature
                : a.Feature.Game.Id == b.Feature.Game.Id && a.Feature.Shelf == b.Feature.Shelf;
            return sameFeature && SameGames(a.Leaving, b.Leaving) && SameGames(a.Coming, b.Coming);
        }

        /// <summary>The same rows in the same order, each of the same kind and name, ranked or not, with the same games.</summary>
        public static bool SameShelves(IReadOnlyList<GamePassShelf> a, IReadOnlyList<GamePassShelf> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Kind != b[i].Kind || a[i].Name != b[i].Name || a[i].Ranked != b[i].Ranked || !SameGames(a[i].Games, b[i].Games)) return false;
            return true;
        }

        private bool OpenTile(StoreItem tile)
        {
            if (IsViewAll(tile.Id))
            {
                if (!int.TryParse(tile.Id[ViewAllPrefix.Length..], out int index) || index < 0 || index >= Shelves.Count) return false;
                _openShelf(Shelves[index]);
                return true;
            }
            _openGame(tile);
            return true;
        }
    }
}
