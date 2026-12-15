using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>A row of the Store: one of its shelves, or the search results above them.</summary>
    /// <param name="Title">The shelf's fixed English title (UnifiedStore.ShelfLabel shows it), or the query for results.</param>
    /// <param name="Games">Everything on it, as its View all grid shows them.</param>
    /// <param name="Shown">The games the row previews.</param>
    /// <param name="ViewAll">The row ends with a View all tile.</param>
    /// <param name="Index">The shelf's place among the Store's shelves; -1 for the search results.</param>
    internal sealed record StoreSection(string Title, IReadOnlyList<StoreGame> Games, IReadOnlyList<StoreGame> Shown, bool ViewAll, int Index)
    {
        public bool IsResults => Index < 0;
    }

    /// <summary>A tile by its ID (a game's key, or a View all tile's), and whether it is in the featured block at the top.</summary>
    internal sealed record StoreTile(string Id, bool Front);

    internal enum StoreSearchStatus { None, Searching, Done, Failed }

    /// <summary>What the search last did, for the line beside the Store's title.</summary>
    /// <param name="Query">The query being searched or found.</param>
    /// <param name="Found">How many games it found (Done).</param>
    internal sealed record StoreSearchState(StoreSearchStatus Status, string Query = "", int Found = 0);

    /// <summary>
    /// The Store page's model: a featured block picked from the shelves, the shelves themselves (each previewing a few
    /// games and ending with View all), and search results above them while there are any. Moving along and between
    /// shelves is the shelves control's own, so actions take the tile they act on. After every change it makes, and when
    /// told the shelves changed (<see cref="ShelvesChanged"/>), it announces each feed whose value differs from the one
    /// it last announced (<see cref="SurfaceModel.FeedChanged"/>); with nothing listening nothing is noted.
    /// </summary>
    internal sealed class StoreViewModel : SurfaceModel
    {
        // Data feeds
        public const string LoadingFeed = "store.loading", FrontFeed = "store.front", SectionsFeed = "store.sections",
            GamesFeed = "store.games", SearchStatusFeed = "store.search.status";

        // Actions
        public const string Open = "store.open", Search = "store.search", SearchTyped = "store.search.typed";

        /// <summary>Tiles a shelf shows before its View all tile. Game Pass's shelves show as many.</summary>
        public const int ShelfPreview = 5;

        /// <summary>How long typing pauses before the Store searches.</summary>
        public const int TypingPauseMs = 450;

        private const string ViewAllPrefix = "viewall:";

        private readonly Func<IReadOnlyList<(string Title, List<StoreGame> Games)>> _shelves;
        private readonly Func<bool> _loading;
        private readonly Dictionary<string, StoreGame> _games;
        private readonly Func<string, Task<List<StoreGame>>> _search;
        private readonly Action<StoreGame> _openGame;
        private readonly Action<StoreSection> _openSection;
        private HashSet<string> _frontKeys = new();
        private CancellationTokenSource? _searchCts;

        /// <param name="shelves">The shelves, by their fixed English titles (StoreFeed).</param>
        /// <param name="loading">The shelves are loading.</param>
        /// <param name="games">Every game the Store knows, by key (StoreFeed). Search results are added to it.</param>
        /// <param name="search">Searches every store.</param>
        /// <param name="openGame">Opens a game's page.</param>
        /// <param name="openSection">Opens a row's View all grid.</param>
        public StoreViewModel(Func<IReadOnlyList<(string Title, List<StoreGame> Games)>> shelves, Func<bool> loading,
            Dictionary<string, StoreGame> games, Func<string, Task<List<StoreGame>>> search, Action<StoreGame> openGame,
            Action<StoreSection> openSection)
        {
            _shelves = shelves;
            _loading = loading;
            _games = games;
            _search = search;
            _openGame = openGame;
            _openSection = openSection;

            AddFeed(LoadingFeed, () => _loading());
            AddFeed(FrontFeed, () => Front);
            AddFeed(SectionsFeed, () => Sections());
            AddFeed(GamesFeed, () => Games(Sections()));
            AddFeed(SearchStatusFeed, () => SearchState);

            // A tile of the shelves, or a game of a layout's list or carousel (store.front, store.games).
            AddAction(Open, arg => arg switch
            {
                StoreTile tile => OpenTile(tile),
                StoreGame game => OpenGame(game),
                _ => false,
            });
            // The search runs on after the action returns: the results and the status line follow it through the events.
            AddAction(Search, arg => StartSearch(arg, 0));
            AddAction(SearchTyped, arg => StartSearch(arg, TypingPauseMs));
        }

        /// <summary>The featured block's games (one feature, two spots and up to four deals), or null before the shelves load.</summary>
        public FrontPicks.Store<StoreGame>? Front { get; private set; }

        /// <summary>The last search's results, shown above the shelves; null when the box is empty.</summary>
        public (string Query, List<StoreGame> Results)? Results { get; private set; }

        public StoreSearchState SearchState { get; private set; } = new(StoreSearchStatus.None);

        /// <summary>The featured block shows: not while searching or loading.</summary>
        public bool ShowsFront => Results == null && !_loading();

        /// <summary>The results changed (or went away): the rows are laid out again.</summary>
        public event Action? ResultsChanged;

        /// <summary>The search's status changed.</summary>
        public event Action? StatusChanged;

        /// <summary>
        /// Picks the featured block from the shelves as they are now. The shelves then preview the other games. Picks
        /// already shown that are still on their shelves keep their places (the shelves loaded again behind them).
        /// </summary>
        public void PickFront()
        {
            var before = Before();
            Front = FrontPicks.ForStore(_shelves(), game => game.Key, keep: Front);
            _frontKeys = Front.Games.Select(game => game.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Tell(before);
        }

        /// <summary>
        /// The shelves started or finished loading, or changed (StoreFeed): the feeds read from them are compared with
        /// the ones last announced, and each that differs is announced.
        /// </summary>
        public void ShelvesChanged() => Tell(HasFeedListeners ? _told : null);

        /// <summary>The rows, top to bottom: the search results when there are any, then every shelf.</summary>
        public IReadOnlyList<StoreSection> Sections()
        {
            bool front = ShowsFront;
            var sections = new List<StoreSection>();
            // Results always end with View all, which opens them as a grid.
            if (Results is (string query, List<StoreGame> results))
                sections.Add(new StoreSection(query, results, results.Take(ShelfPreview).ToList(), ViewAll: true, Index: -1));
            var shelves = _shelves();
            for (int i = 0; i < shelves.Count; i++)
            {
                var (title, games) = shelves[i];
                // Under the featured block, the shelves skip the games it already shows.
                var shown = (front ? Preview(games) : games.Take(ShelfPreview)).ToList();
                sections.Add(new StoreSection(title, games, shown, ViewAll: games.Count > shown.Count, Index: i));
            }
            return sections;
        }

        /// <summary>
        /// The games the rows show, row by row (<c>store.games</c>): one flat list for a layout's list or carousel, since a
        /// feed can't be one per shelf. Read from the rows as they are read, so nothing more is kept.
        /// </summary>
        public static List<StoreGame> Games(IReadOnlyList<StoreSection> sections)
        {
            var games = new List<StoreGame>();
            foreach (var section in sections) games.AddRange(section.Shown);
            return games;
        }

        /// <summary>The featured block's games and each shelf's preview under it: the games whose prices are fetched first.</summary>
        public IEnumerable<StoreGame> Previewed(IEnumerable<(string Title, List<StoreGame> Games)> shelves) =>
            (Front?.Games ?? Enumerable.Empty<StoreGame>()).Concat(shelves.SelectMany(shelf => Preview(shelf.Games)));

        /// <summary>
        /// The game on a tile. The featured block's games are the shelves' own copies: a search can list the same game
        /// again under the same key.
        /// </summary>
        public StoreGame? GameFor(StoreTile tile) =>
            tile.Front ? Front?.Games.FirstOrDefault(game => game.Key == tile.Id) : _games.GetValueOrDefault(tile.Id);

        public static string ViewAllId(int index) => ViewAllPrefix + index;

        public static bool IsViewAll(string id) => id.StartsWith(ViewAllPrefix, StringComparison.Ordinal);

        /// <summary>Searches every store, after a pause while typing. An empty box goes back to the shelves.</summary>
        public async Task SearchAsync(string text, int delayMs)
        {
            _searchCts?.Cancel();
            var cts = _searchCts = new CancellationTokenSource();
            var q = text.Trim();
            try
            {
                if (q.Length == 0)
                {
                    SetStatus(new(StoreSearchStatus.None));
                    if (Results != null) SetResults(null);
                    return;
                }
                if (delayMs > 0) await Task.Delay(delayMs, cts.Token);
                if (q.Length < 2 || Results?.Query == q) return;
                SetStatus(new(StoreSearchStatus.Searching, q));
                var results = await _search(q);
                if (cts.IsCancellationRequested) return;
                foreach (var game in results) _games[game.Key] = game;
                SetResults((q, results));
                SetStatus(new(StoreSearchStatus.Done, q, results.Count));
            }
            catch (TaskCanceledException) { }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Store] search failed: {ex.Message}");
                if (cts.IsCancellationRequested) return;
                SetStatus(new(StoreSearchStatus.Failed));
            }
        }

        private IEnumerable<StoreGame> Preview(IEnumerable<StoreGame> games) =>
            games.Where(game => !_frontKeys.Contains(game.Key)).Take(ShelfPreview);

        private bool OpenGame(StoreGame game)
        {
            _openGame(game);
            return true;
        }

        private bool OpenTile(StoreTile tile)
        {
            if (IsViewAll(tile.Id))
            {
                if (!int.TryParse(tile.Id[ViewAllPrefix.Length..], out int i)) return false;
                // The results' View all, or a shelf's. Once the results are cleared, theirs opens the first shelf.
                int index = i < 0 && Results != null ? -1 : Math.Max(0, i);
                if (Sections().FirstOrDefault(section => section.Index == index) is not StoreSection section) return false;
                _openSection(section);
                return true;
            }
            if (GameFor(tile) is not StoreGame game) return false;
            _openGame(game);
            return true;
        }

        private void SetStatus(StoreSearchState state)
        {
            var before = Before();
            SearchState = state;
            Tell(before);
            StatusChanged?.Invoke();
        }

        private void SetResults((string Query, List<StoreGame> Results)? results)
        {
            var before = Before();
            Results = results;
            Tell(before);
            ResultsChanged?.Invoke();
        }

        private bool StartSearch(object? text, int delayMs)
        {
            if (text is not string query) return false;
            _ = SearchAsync(query, delayMs);
            return true;
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds' values at a moment, to compare with another.</summary>
        private sealed record Values(bool Loading, FrontPicks.Store<StoreGame>? Front, IReadOnlyList<StoreSection> Sections, StoreSearchState Status);

        /// <summary>The feeds' values as last announced; kept only while something listens.</summary>
        private Values? _told;

        private Values Note() => new(_loading(), Front, Sections(), SearchState);

        /// <summary>The values to compare a change with: the ones last announced, or now's; null when nothing listens, so nothing is noted.</summary>
        private Values? Before() => HasFeedListeners ? _told ?? Note() : null;

        /// <summary>
        /// Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent,
        /// and keeps the values for the next change. With nothing to compare with (the shelves changed before anything was
        /// noted), every feed is announced. The front and the sections are compared by the games they show, not by the
        /// lists that hold them.
        /// </summary>
        private void Tell(Values? before)
        {
            if (!HasFeedListeners) { _told = null; return; }
            var now = Note();
            _told = now;
            if (before == null || before.Loading != now.Loading) Announce(LoadingFeed);
            if (before == null || !SameFront(before.Front, now.Front)) Announce(FrontFeed);
            if (before == null || !SameSections(before.Sections, now.Sections)) Announce(SectionsFeed);
            if (before == null || !SameShown(before.Sections, now.Sections)) Announce(GamesFeed);
            if (before == null || before.Status != now.Status) Announce(SearchStatusFeed);
        }

        /// <summary>The same games in the same places of the featured block, picked from the same shelves.</summary>
        public static bool SameFront(FrontPicks.Store<StoreGame>? a, FrontPicks.Store<StoreGame>? b)
        {
            static bool SamePick(FrontPicks.Pick<StoreGame>? x, FrontPicks.Pick<StoreGame>? y) =>
                x == null || y == null ? x == y : x.Game.Key == y.Game.Key && x.Shelf == y.Shelf;
            if (a == null || b == null) return a == b;
            return SamePick(a.Feature, b.Feature) && SamePick(a.TopSpot, b.TopSpot) && SamePick(a.BottomSpot, b.BottomSpot)
                && a.Deals.Select(game => game.Key).SequenceEqual(b.Deals.Select(game => game.Key));
        }

        /// <summary>The same games shown by the rows, in the same order, whatever rows they are in (<c>store.games</c>).</summary>
        public static bool SameShown(IReadOnlyList<StoreSection> a, IReadOnlyList<StoreSection> b) =>
            a.SelectMany(section => section.Shown).Select(game => game.Key).SequenceEqual(b.SelectMany(section => section.Shown).Select(game => game.Key));

        /// <summary>The same rows in the same order, each with the same title, games shown, count and View all.</summary>
        public static bool SameSections(IReadOnlyList<StoreSection> a, IReadOnlyList<StoreSection> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var (x, y) = (a[i], b[i]);
                if (x.Title != y.Title || x.Index != y.Index || x.ViewAll != y.ViewAll || x.Games.Count != y.Games.Count
                    || !x.Shown.Select(game => game.Key).SequenceEqual(y.Shown.Select(game => game.Key))) return false;
            }
            return true;
        }
    }
}
