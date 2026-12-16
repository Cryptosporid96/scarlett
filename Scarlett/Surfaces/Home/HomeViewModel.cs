using Scarlett.HostApi;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>Where Home shows the games in Quick Resume (Settings → Quick Resume → Position).</summary>
    internal enum QuickResumePlacement
    {
        /// <summary>At the start of the row, as their own group.</summary>
        Row,

        /// <summary>In a strip of small cards above the row.</summary>
        Strip,

        /// <summary>In a panel beside the hero.</summary>
        Dock,
    }

    /// <summary>A plugin's shelf in Home's row: where its games start in the row, how many there are, and its title.</summary>
    internal readonly record struct HomeRowGroup(int Start, int Count, string Title);

    /// <summary>
    /// Home's model: the row (the games in Quick Resume first when they share it, then the games played last, then each
    /// plugin's shelf as a group of its own, then the Full library tile) with the tile picked, kept by game across a rebuild; the games in Quick Resume when they're in the strip
    /// or the panel instead, with the card picked; which game the hero shows; and what A, X and Y do. The tiles, their motion
    /// and the hero's art are the view's (HomeSurface). Every action and method that changes a feed announces it through
    /// <see cref="SurfaceModel.FeedChanged"/>, once, after the change; with nothing listening it notes nothing.
    /// </summary>
    internal sealed class HomeViewModel : SurfaceModel
    {
        // Data feeds
        public const string GamesFeed = "home.games", SelectedFeed = "home.selected", InRowFeed = "home.quick-resume.in-row",
            PlacementFeed = "home.quick-resume.placement", QuickResumeFeed = "home.quick-resume",
            QuickResumeSelectedFeed = "home.quick-resume.selected", HeroFeed = "home.hero", OnGameFeed = "home.on-game";

        // Actions
        public const string Select = "home.select", Previous = "home.previous", Next = "home.next", Open = "home.open",
            Close = "home.close", Suspend = "home.suspend", OpenLibrary = "home.library", QuickResumeSelect = "home.quick-resume.select",
            QuickResumePrevious = "home.quick-resume.previous", QuickResumeNext = "home.quick-resume.next",
            QuickResumeOpen = "home.quick-resume.open", QuickResumeClose = "home.quick-resume.close",
            QuickResumeSuspend = "home.quick-resume.suspend";

        /// <summary>The Full library tile's focus ID (the games' are their keys).</summary>
        public const string LibraryTileId = "home:library";

        private readonly Func<IReadOnlyList<Game>> _quickResume;
        private readonly Func<IEnumerable<Game>> _recent;
        private readonly Func<int> _recentCount;
        private readonly Func<QuickResumePlacement> _placement;
        private readonly ContributionRegistry _shelves;
        private readonly Action<Game> _play, _close, _suspend;
        private readonly Action _openLibrary;

        private List<Game> _games = new();
        private IReadOnlyList<Game> _quickResumeCards = Array.Empty<Game>();
        private QuickResumePlacement _shownPlacement;

        /// <param name="quickResume">The games in Quick Resume: the one running in the background first, then the suspended ones, the latest first.</param>
        /// <param name="recent">The games played last, the latest first.</param>
        /// <param name="recentCount">How many of them the row shows (Settings → Home), kept between 3 and 30.</param>
        /// <param name="placement">Where the games in Quick Resume go.</param>
        /// <param name="shelves">
        /// Where Home's shelves are registered (<c>home.shelf</c>, <see cref="HomeShelves.Register"/> for the built-ins): the
        /// model asks it whether Quick Resume leads the row and whether the games played last show.
        /// </param>
        /// <param name="play">Returns to a game, resumes it or starts it, by its state.</param>
        /// <param name="close">Closes a running or suspended game, after a warning.</param>
        /// <param name="suspend">Suspends a running game into Quick Resume; does nothing for a game that isn't running or is already suspended.</param>
        /// <param name="openLibrary">Shows the Library.</param>
        public HomeViewModel(Func<IReadOnlyList<Game>> quickResume, Func<IEnumerable<Game>> recent, Func<int> recentCount,
            Func<QuickResumePlacement> placement, ContributionRegistry shelves, Action<Game> play, Action<Game> close, Action<Game> suspend, Action openLibrary)
        {
            _quickResume = quickResume;
            _recent = recent;
            _recentCount = recentCount;
            _placement = placement;
            _shelves = shelves;
            _play = play;
            _close = close;
            _suspend = suspend;
            _openLibrary = openLibrary;
            _shownPlacement = placement();

            AddFeed(GamesFeed, () => Games);
            AddFeed(SelectedFeed, () => Index);
            // A layout's move reads it when the cursor looks for where to go; the two answers are boxed once, so reading it costs no allocation.
            AddFeed(OnGameFeed, () => OnGame ? Yes : No);
            AddFeed(InRowFeed, () => QuickResumeInRow);
            AddFeed(PlacementFeed, () => _shownPlacement);
            AddFeed(QuickResumeFeed, () => QuickResume);
            AddFeed(QuickResumeSelectedFeed, () => QuickResumeIndex);
            AddFeed(HeroFeed, () => Hero);

            AddAction(Select, arg =>
            {
                if (arg is not int index || index < 0 || index > _games.Count) return false;
                var before = Note();
                Index = index;
                Tell(before);
                return true;
            });
            AddAction(Previous, _ =>
            {
                if (Index <= 0) return false;
                var before = Note();
                Index--;
                Tell(before);
                return true;
            });
            AddAction(Next, _ =>
            {
                if (Index >= _games.Count) return false;
                var before = Note();
                Index++;
                Tell(before);
                return true;
            });
            AddAction(Open, _ =>
            {
                if (Selected is Game game) _play(game);
                else _openLibrary();
                return true;
            });
            AddAction(Close, _ => CloseGame(Selected));
            AddAction(Suspend, _ => SuspendGame(Selected));
            AddAction(OpenLibrary, _ =>
            {
                _openLibrary();
                return true;
            });
            AddAction(QuickResumeSelect, arg =>
            {
                if (arg is not int index || index < 0 || index >= _quickResumeCards.Count) return false;
                var before = Note();
                QuickResumeIndex = index;
                Tell(before);
                return true;
            });
            AddAction(QuickResumePrevious, _ =>
            {
                if (QuickResumeIndex <= 0) return false;
                var before = Note();
                QuickResumeIndex--;
                Tell(before);
                return true;
            });
            AddAction(QuickResumeNext, _ =>
            {
                if (QuickResumeIndex >= _quickResumeCards.Count - 1) return false;
                var before = Note();
                QuickResumeIndex++;
                Tell(before);
                return true;
            });
            AddAction(QuickResumeOpen, _ =>
            {
                if (QuickResumeIndex >= _quickResumeCards.Count) return false;
                _play(_quickResumeCards[QuickResumeIndex]);
                return true;
            });
            AddAction(QuickResumeClose, _ =>
                CloseGame(QuickResumeIndex < _quickResumeCards.Count ? _quickResumeCards[QuickResumeIndex] : null));
            AddAction(QuickResumeSuspend, _ =>
                SuspendGame(QuickResumeIndex < _quickResumeCards.Count ? _quickResumeCards[QuickResumeIndex] : null));
        }

        /// <summary>The row's games, without the Full library tile that ends it.</summary>
        public IReadOnlyList<Game> Games => _games;

        /// <summary>The tile picked: 0 to <see cref="Games"/>' count, which is the Full library tile.</summary>
        public int Index { get; private set; }

        /// <summary>The tile picked is a game (not the Full library tile).</summary>
        public bool OnGame => Index < _games.Count;

        private static readonly object Yes = true, No = false;

        public Game? Selected => OnGame ? _games[Index] : null;

        /// <summary>How many games in Quick Resume lead the row (none unless they share it).</summary>
        public int QuickResumeInRow { get; private set; }

        /// <summary>
        /// The plugins' shelves in the row, after the games played last, in their order: each a group of its own with its
        /// title. A shelf with no games in the library is left out. None when no plugin adds one.
        /// </summary>
        public IReadOnlyList<HomeRowGroup> ShelfGroups { get; private set; } = Array.Empty<HomeRowGroup>();

        /// <summary>The row has groups: Quick Resume shares it, or a plugin's shelf follows the games played last.</summary>
        public bool Grouped => QuickResumeInRow > 0 || ShelfGroups.Count > 0;

        /// <summary>The games in Quick Resume as the strip or the panel shows them (none when they're in the row).</summary>
        public IReadOnlyList<Game> QuickResume => _quickResumeCards;

        /// <summary>The card picked in the strip or the panel.</summary>
        public int QuickResumeIndex { get; private set; }

        /// <summary>The hero shows the strip or panel card the cursor came from, rather than the row's tile.</summary>
        public bool HeroFromQuickResume
        {
            get => _heroFromQuickResume;
            set
            {
                if (value == _heroFromQuickResume) return;
                var before = Note();
                _heroFromQuickResume = value;
                Tell(before);
            }
        }
        private bool _heroFromQuickResume;

        /// <summary>The game the hero shows: the card the cursor came from, otherwise the row's tile; null on the Full library tile.</summary>
        public Game? Hero => HeroFromQuickResume && QuickResumeIndex < _quickResumeCards.Count ? _quickResumeCards[QuickResumeIndex] : Selected;

        /// <summary>
        /// The hero's Game preset button shows, after Play and Options: only for a game (not the Full library tile, not an
        /// app) whose preset is on, where presets are in force (Scarlett, not the maker's app, controls performance).
        /// </summary>
        public static bool ShowsPresetButton(Game? hero, bool presetOn, bool presetsInForce) =>
            hero != null && !hero.IsApp && presetOn && presetsInForce;

        /// <summary>
        /// Builds the row again from the games played last, Quick Resume and the plugins' shelves. The tile picked stays on
        /// its game when the game is still in the row (the same game nearest where it was, when a shelf lists it again),
        /// otherwise the first tile is picked.
        /// </summary>
        public void Refresh()
        {
            var before = Note();
            var focusedKey = Selected?.Key;
            int focusedAt = Index;
            var quick = _quickResume();
            var inQuickResume = quick.Select(x => x.Key).ToHashSet();
            _shownPlacement = _placement();
            // The shelves that show (home.shelf): Quick Resume's games lead the row as their own group with the row
            // placement (with the strip or the panel they're there instead), then the games played last.
            var shelf = new HomeShelfContext(_shownPlacement, quick.Count);
            var rest = HomeShelves.Shows(_shelves, HomeShelves.Recent, shelf)
                ? _recent().Where(x => !inQuickResume.Contains(x.Key)).Take(Math.Clamp(_recentCount(), 3, 30))
                : Enumerable.Empty<Game>();
            bool row = HomeShelves.Shows(_shelves, HomeShelves.QuickResumeRow, shelf);
            QuickResumeInRow = row ? quick.Count : 0;
            var games = (row ? quick.Concat(rest) : rest).ToList();
            // Then each plugin's shelf (home.shelf), as a group of its own: never waiting on the plugin, which gave its
            // games before; a shelf with none in the library is left out.
            List<HomeRowGroup>? groups = null;
            foreach (var added in HomeShelves.Added(_shelves, shelf))
            {
                if (added.Games.Count == 0) continue;
                (groups ??= new()).Add(new HomeRowGroup(games.Count, added.Games.Count, added.Title));
                games.AddRange(added.Games);
            }
            var shelfGroups = groups ?? (IReadOnlyList<HomeRowGroup>)Array.Empty<HomeRowGroup>();
            // The same games in the same order keep the same list, so nothing is told the row changed when it didn't.
            if (!Same(games, _games) || !shelfGroups.SequenceEqual(ShelfGroups)) _games = games;
            ShelfGroups = shelfGroups;
            Index = Math.Max(0, Nearest(focusedKey, focusedAt));
            Tell(before);
        }

        /// <summary>Where the game with this key is in the row, nearest <paramref name="at"/> (a shelf may list it again); -1 when it isn't.</summary>
        private int Nearest(string? key, int at)
        {
            if (key == null) return -1;
            int found = -1;
            for (int i = 0; i < _games.Count; i++)
                if (_games[i].Key == key && (found < 0 || Math.Abs(i - at) < Math.Abs(found - at))) found = i;
            return found;
        }

        /// <summary>Whether Home's shelf <paramref name="id"/> shows with this many games in Quick Resume, where they go now.</summary>
        public bool ShelfShows(string id, int quickResumeGames) =>
            HomeShelves.Shows(_shelves, id, new HomeShelfContext(_placement(), quickResumeGames));

        /// <summary>The strip or the panel shows these games now; the card picked stays in range.</summary>
        public void ShowQuickResume(IReadOnlyList<Game> games)
        {
            var before = Note();
            _quickResumeCards = games;
            if (games.Count > 0) QuickResumeIndex = Math.Clamp(QuickResumeIndex, 0, games.Count - 1);
            Tell(before);
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds' values before a change, to compare with after it; null when nothing listens, so nothing is noted.</summary>
        private sealed record Values(List<Game> Games, int Index, bool OnGame, int InRow, QuickResumePlacement Placement, IReadOnlyList<Game> QuickResume,
            int QuickResumeIndex, Game? Hero);

        private Values? Note() =>
            HasFeedListeners ? new Values(_games, Index, OnGame, QuickResumeInRow, _shownPlacement, _quickResumeCards, QuickResumeIndex, Hero) : null;

        /// <summary>Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent.</summary>
        private void Tell(Values? before)
        {
            if (before == null) return;
            if (!ReferenceEquals(before.Games, _games)) Announce(GamesFeed);
            if (before.Index != Index) Announce(SelectedFeed);
            if (before.OnGame != OnGame) Announce(OnGameFeed);
            if (before.InRow != QuickResumeInRow) Announce(InRowFeed);
            if (before.Placement != _shownPlacement) Announce(PlacementFeed);
            if (!Same(before.QuickResume, _quickResumeCards)) Announce(QuickResumeFeed);
            if (before.QuickResumeIndex != QuickResumeIndex) Announce(QuickResumeSelectedFeed);
            if (!ReferenceEquals(before.Hero, Hero)) Announce(HeroFeed);
        }

        /// <summary>The same games, in the same order.</summary>
        private static bool Same(IReadOnlyList<Game> a, IReadOnlyList<Game> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!ReferenceEquals(a[i], b[i])) return false;
            return true;
        }

        private bool CloseGame(Game? game)
        {
            if (game == null) return false;
            _close(game);
            return true;
        }

        private bool SuspendGame(Game? game)
        {
            if (game == null) return false;
            _suspend(game);
            return true;
        }
    }
}
