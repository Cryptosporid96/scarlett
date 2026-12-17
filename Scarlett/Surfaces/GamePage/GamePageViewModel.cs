using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>How a copy of a game is had, in the order the page lists them.</summary>
    internal enum CopyState { Installed, Owned, GamePass, NotOwned }

    /// <summary>One way to have the game: installed, owned (not installed), Game Pass, or for sale on a store.</summary>
    internal sealed record GameCopy(GameSource Source, CopyState State, Game? Game, StoreItem? Item, StoreOffer? Offer);

    /// <summary>What the page's main button does for the copy picked (its label follows).</summary>
    internal enum GamePageButton { NotAvailable, Play, Open, Resume, Install, InstallWithGamePass, Buy, GetForFree }

    /// <summary>The page's rows, top to bottom: the buttons, the Performance strip, the screenshots and trailers, the description.</summary>
    internal enum GamePageZone { Actions, Performance, Media, About }

    /// <summary>A screenshot or trailer on the page: its thumbnail, and what the viewer shows.</summary>
    internal sealed record GamePageMedia(bool Video, string Thumb, string Url);

    /// <summary>
    /// What the game page's buttons are shown for, the context of <c>gamepage.action</c>: the copy picked (null when there's
    /// none) and whether it is downloading or installing in Scarlett.
    /// </summary>
    internal sealed record GamePageState(GameCopy? Copy, bool Downloading);

    /// <summary>
    /// gamepage.action: a button in the game page's row after the main one: its element on the page (a XAML element in the
    /// app, anything in the tests) and what pressing it does.
    /// </summary>
    internal sealed record GamePageAction<TElement>(TElement Element, Action Press);

    /// <summary>
    /// The game page's model: the title it shows, every way to have it (installed and owned copies when you own it anywhere,
    /// otherwise each store that sells it, cheapest first, and Game Pass) with the copy picked kept across a rebuild, the
    /// main button for that copy, the buttons in their order (the main button, then those registered on <c>gamepage.action</c>
    /// that show for the copy picked; no main button while it downloads), the Performance strip's tiles with the one picked
    /// (the view works out which show, GamePerformanceStrip), the cursor on
    /// the page, and the screenshots and trailers with the one picked (which the media viewer shares). The cursor moves
    /// between the rows as the page's layout names it (<see cref="GamePageLayout.Focus"/>). The art, the chips, the status
    /// line and the loading screen are the view's (GamePageSurface) and the shell's. After every action and every call that
    /// changes it, it announces each feed that changed (<see cref="SurfaceModel.FeedChanged"/>), as Home's model does;
    /// with nothing listening nothing is noted.
    /// </summary>
    internal sealed class GamePageViewModel : SurfaceModel
    {
        // Data feeds
        public const string TitleFeed = "gamepage.title", CopiesFeed = "gamepage.copies", CopyFeed = "gamepage.copy",
            MainButtonFeed = "gamepage.main-button", ActionsFeed = "gamepage.actions", ZoneFeed = "gamepage.zone",
            ActionFeed = "gamepage.action", PerformanceFeed = "gamepage.performance", PerformanceSelectedFeed = "gamepage.performance.selected",
            MediaFeed = "gamepage.media", MediaSelectedFeed = "gamepage.media.selected";

        // The buttons, as ActionsFeed lists them: each is also an action.
        public const string Primary = "gamepage.primary", ChooseStore = "gamepage.store", Options = "gamepage.options",
            PauseDownload = "gamepage.download.pause", CancelDownload = "gamepage.download.cancel";

        /// <summary>
        /// The contribution point the buttons after the main one are registered on. The main button isn't a contribution:
        /// launching and buying are Scarlett's own.
        /// </summary>
        public const string PointId = "gamepage.action";

        // Actions
        public const string Activate = "gamepage.activate", Previous = "gamepage.previous", Next = "gamepage.next",
            Up = "gamepage.up", Down = "gamepage.down", SelectCopy = "gamepage.copy.select", SelectMedia = "gamepage.media.select",
            PreviousMedia = "gamepage.media.previous", NextMedia = "gamepage.media.next";

        /// <summary>
        /// The description's focus ID; a screenshot's or trailer's is <see cref="MediaFocusPrefix"/> and its place, a tile
        /// of the Performance strip's <see cref="PerformanceFocusPrefix"/> and its ID.
        /// </summary>
        public const string AboutFocusId = "gamepage.about", MediaFocusPrefix = "gamepage.media:", PerformanceFocusPrefix = "gamepage.performance:";

        private readonly Func<IEnumerable<LibraryEntry>> _entries;
        private readonly Func<Game, bool> _suspended;
        private readonly Func<StoreItem, bool> _downloading;
        private readonly Func<bool> _launching;
        private readonly Action _primary;
        private readonly Func<GamePageState, IReadOnlyList<(string Id, Action Press)>> _buttons;
        /// <summary>The page's rows as its layout names them, and the moves between them.</summary>
        private readonly FocusGraph _rows;

        private List<GameCopy> _copies = new();
        /// <summary>The buttons last worked out, and the state they were for: asked again only when the state changes or the page is built.</summary>
        private Shown? _shown;
        private IReadOnlyList<GamePageMedia> _media = Array.Empty<GamePageMedia>();
        /// <summary>The Performance strip's tiles as the view last gave them (<see cref="ShowPerformance"/>), with what A on each does.</summary>
        private IReadOnlyList<(string Id, Action Press)> _performance = Array.Empty<(string, Action)>();

        /// <param name="entries">The library's titles, to find the page's title again when the library changes.</param>
        /// <param name="suspended">The game is in Quick Resume.</param>
        /// <param name="downloading">The store copy is downloading or installing in Scarlett.</param>
        /// <param name="launching">The page is the loading screen (Play was pressed).</param>
        /// <param name="primary">Does what the main button does.</param>
        /// <param name="buttons">
        /// The registered buttons that show for a state, in order, with what each does (<see cref="Buttons{TElement}"/>).
        /// </param>
        /// <param name="layout">
        /// The page's layout, whose regions (the buttons, the media, the description) and named moves say where Up and
        /// Down go between the rows; the media's row counts only while there is media, the Performance strip's only while
        /// it has tiles.
        /// </param>
        public GamePageViewModel(Func<IEnumerable<LibraryEntry>> entries, Func<Game, bool> suspended, Func<StoreItem, bool> downloading,
            Func<bool> launching, Action primary, Func<GamePageState, IReadOnlyList<(string Id, Action Press)>> buttons, LayoutPlan layout)
        {
            _entries = entries;
            _suspended = suspended;
            _downloading = downloading;
            _launching = launching;
            _primary = primary;
            _buttons = buttons;
            _rows = GamePageLayout.Focus(layout, () => _media.Count > 0, () => _performance.Count > 0);

            AddFeed(TitleFeed, () => Title);
            AddFeed(CopiesFeed, () => Copies);
            AddFeed(CopyFeed, () => CopyIndex);
            AddFeed(MainButtonFeed, () => MainButton);
            AddFeed(ActionsFeed, () => Actions);
            AddFeed(ZoneFeed, () => Zone);
            AddFeed(ActionFeed, () => Column);
            AddFeed(PerformanceFeed, () => Performance);
            AddFeed(PerformanceSelectedFeed, () => PerformanceIndex);
            AddFeed(MediaFeed, () => Media);
            AddFeed(MediaSelectedFeed, () => MediaIndex);

            foreach (var button in new[] { Primary, ChooseStore, Options, PauseDownload, CancelDownload })
                Act(button, _ => Press(button));
            Act(Activate, _ => Zone switch
            {
                GamePageZone.Performance => PressTile(),
                _ => Column < Actions.Count && Press(Actions[Column]),
            });
            Act(Previous, _ => Zone switch
            {
                GamePageZone.Actions when Column > 0 => Set(() => Column--),
                GamePageZone.Performance when PerformanceIndex > 0 => Set(() => PerformanceIndex--),
                GamePageZone.Media => StepMedia(-1),
                _ => false,
            });
            Act(Next, _ => Zone switch
            {
                GamePageZone.Actions when Column < Actions.Count - 1 => Set(() => Column++),
                GamePageZone.Performance when PerformanceIndex < _performance.Count - 1 => Set(() => PerformanceIndex++),
                GamePageZone.Media => StepMedia(+1),
                _ => false,
            });
            Act(Up, _ => MoveRow(FocusManager.Up));
            Act(Down, _ => MoveRow(FocusManager.Down));
            Act(SelectCopy, arg =>
            {
                if (arg is not int index || index < 0 || index >= _copies.Count) return false;
                CopyIndex = index;
                return true;
            });
            Act(SelectMedia, arg =>
            {
                if (arg is not int index || index < 0 || index >= _media.Count) return false;
                MediaIndex = index;
                return true;
            });
            Act(PreviousMedia, _ => StepMedia(-1));
            Act(NextMedia, _ => StepMedia(+1));
        }

        /// <summary>The page is open (closing it forgets its title and store data, not its copies).</summary>
        public bool IsOpen { get; private set; }

        /// <summary>The title in the library, when it's there.</summary>
        public LibraryEntry? Entry { get; private set; }

        /// <summary>The Store's data for it: offers, description, media.</summary>
        public StoreGame? Product { get; private set; }

        public string Title => Entry?.Name ?? Product?.Title ?? "";

        /// <summary>Installed, then owned, then Game Pass, then for sale (cheapest first).</summary>
        public IReadOnlyList<GameCopy> Copies => _copies;

        public int CopyIndex { get; private set; }

        public GameCopy? Current => CopyIndex < _copies.Count ? _copies[CopyIndex] : null;

        /// <summary>The installed copy that Play starts (null when the copy picked isn't installed, or the page is closed).</summary>
        public Game? LaunchGame => IsOpen ? Current?.Game : null;

        /// <summary>The store copy picked, for ≡ Options (null when the page is closed).</summary>
        public StoreItem? VersionItem => IsOpen ? Current?.Item : null;

        public GamePageButton MainButton => Current switch
        {
            { State: CopyState.Installed, Game: Game g } when _suspended(g) => GamePageButton.Resume,
            { State: CopyState.Installed, Game: Game g } => g.IsApp ? GamePageButton.Open : GamePageButton.Play,
            { State: CopyState.Owned } => GamePageButton.Install,
            { State: CopyState.GamePass } => GamePageButton.InstallWithGamePass,
            { State: CopyState.NotOwned } c => c.Offer?.Price == 0 ? GamePageButton.GetForFree : GamePageButton.Buy,
            _ => GamePageButton.NotAvailable,
        };

        /// <summary>The copy picked is downloading or installing in Scarlett (and the page isn't the loading screen).</summary>
        public bool Downloading => Current?.Item is StoreItem item && _downloading(item) && !_launching();

        /// <summary>What the buttons are shown for: the copy picked and whether it downloads.</summary>
        public GamePageState State => new(Current, Downloading);

        /// <summary>
        /// The buttons, left to right: the main button unless the copy picked downloads, then the registered buttons that show
        /// for <see cref="State"/>, in the registry's order. Built in: the store picker (when there's a copy) and ≡ Options,
        /// or Pause and Cancel while it downloads.
        /// </summary>
        public IReadOnlyList<string> Actions => ShownFor(State).Ids;

        public GamePageZone Zone { get; private set; }

        /// <summary>The button picked, from the left.</summary>
        public int Column { get; private set; }

        /// <summary>The Performance strip's tiles, left to right, by their IDs (none: the strip isn't shown).</summary>
        public IReadOnlyList<string> Performance => _performance.Select(t => t.Id).ToArray();

        /// <summary>The strip's tile picked, from the left.</summary>
        public int PerformanceIndex { get; private set; }

        /// <summary>The ID of the strip's tile picked, or null with no strip.</summary>
        public string? PerformanceTile => PerformanceIndex < _performance.Count ? _performance[PerformanceIndex].Id : null;

        public IReadOnlyList<GamePageMedia> Media => _media;

        /// <summary>The screenshot or trailer picked; it stays where it was (in range) when another game's page opens.</summary>
        public int MediaIndex { get; private set; }

        /// <summary>What has the cursor: a button's ID, a screenshot's or trailer's, or the description's. Null when closed.</summary>
        public string? FocusId => !IsOpen ? null : Zone switch
        {
            GamePageZone.Actions => Column < Actions.Count ? Actions[Column] : null,
            GamePageZone.Performance => PerformanceTile is string tile ? PerformanceFocusPrefix + tile : null,
            GamePageZone.Media => MediaFocusPrefix + MediaIndex,
            _ => AboutFocusId,
        };

        /// <summary>
        /// Opens the page on a title (from the library, the Store or both): the cursor on the main button, and the copy picked
        /// <paramref name="preferred"/> when it's one of them.
        /// </summary>
        public void Open(LibraryEntry? entry, StoreGame? product, Game? preferred)
        {
            var before = Note();
            _copies = new List<GameCopy>();
            _shown = null;
            IsOpen = true;
            Entry = entry;
            Product = product;
            Zone = GamePageZone.Actions;
            Column = 0;
            PerformanceIndex = 0;
            Rebuild(preferred);
            Tell(before);
        }

        public void Close()
        {
            var before = Note();
            IsOpen = false;
            Entry = null;
            Product = null;
            Tell(before);
        }

        /// <summary>
        /// The ways you can have this game, again. If you own it anywhere, only owned copies are offered (play / install from
        /// each store). If you don't, every store that sells it, cheapest first, plus Game Pass. The copy picked stays:
        /// <paramref name="preferred"/>, else the game Play would start, else the same store and state.
        /// </summary>
        public void Rebuild(Game? preferred)
        {
            var before = Note();
            var previousCopy = IsOpen ? Current : null;
            var launchGame = LaunchGame;
            _shown = null;
            var copies = new List<GameCopy>();
            var e = Entry != null ? _entries().FirstOrDefault(x => x.Key == Entry.Key) ?? Entry : null;
            Entry = e;
            if (e != null)
            {
                foreach (var g in e.Games.OrderByDescending(g => g.LastPlayed)) copies.Add(new GameCopy(g.Source, CopyState.Installed, g, null, null));
                foreach (var o in e.Owned) copies.Add(new GameCopy(o.Source, CopyState.Owned, null, o, null));
            }
            if (Product != null)
            {
                bool ownsAny = copies.Count > 0;
                foreach (var o in Product.Offers)
                {
                    if (copies.Any(c => c.Source == o.Source)) continue;
                    if (o.GamePass && o.Item != null)
                    {
                        if (!ownsAny || copies.All(c => c.State != CopyState.Installed)) copies.Add(new GameCopy(o.Source, CopyState.GamePass, null, o.Item, o));
                        if (!ownsAny && o.Price != null && o.CheckoutUri != null) copies.Add(new GameCopy(o.Source, CopyState.NotOwned, null, null, o));
                    }
                    else if (!ownsAny) copies.Add(new GameCopy(o.Source, CopyState.NotOwned, null, null, o));
                }
            }
            // Installed, then owned, then Game Pass, then for sale (cheapest first).
            _copies = copies.OrderBy(c => c.State).ThenBy(c => c.Offer?.Price ?? decimal.MaxValue).ToList();

            int keep = -1;
            if (preferred != null) keep = _copies.FindIndex(c => c.Game == preferred);
            if (keep < 0 && launchGame != null) keep = _copies.FindIndex(c => c.Game == launchGame);
            if (keep < 0 && previousCopy != null)
                keep = _copies.FindIndex(c => c.Source == previousCopy.Source && c.State == previousCopy.State);
            CopyIndex = Math.Max(0, keep);
            Tell(before);
        }

        /// <summary>The library changed (an install finished): when the title's entry was replaced, the copies are rebuilt from it.</summary>
        public void RefreshEntry()
        {
            if (Entry != null && _entries().FirstOrDefault(x => x.Key == Entry.Key) is LibraryEntry fresh && fresh != Entry)
            {
                Entry = fresh;
                Rebuild(LaunchGame);
            }
        }

        /// <summary>The title was renamed: the page goes on with its entry under the new name.</summary>
        public void Renamed(LibraryEntry entry)
        {
            var before = Note();
            Entry = entry;
            Tell(before);
        }

        /// <summary>The screenshots and trailers from the Store's data, trailers first; the one picked stays in range.</summary>
        /// <param name="empty">Show no media: the product's are about to be loaded again (the cursor leaves the media row).</param>
        public void BuildMedia(bool empty = false)
        {
            var before = Note();
            var media = new List<GamePageMedia>();
            if (Product is StoreGame p && !empty)
            {
                // Copies: a details load running on another thread may be refilling the lists.
                foreach (var video in p.Videos.ToArray()) media.Add(new GamePageMedia(true, video.Thumb, video.Url));
                foreach (var shot in p.Screenshots.ToArray()) media.Add(new GamePageMedia(false, shot.Thumb, shot.Url));
            }
            _media = media;
            MediaIndex = Math.Min(MediaIndex, Math.Max(0, media.Count - 1));
            if (empty && Zone == GamePageZone.Media) Zone = GamePageZone.Actions;
            Tell(before);
        }

        /// <summary>
        /// The Performance strip's tiles, as the view worked them out (GamePerformanceStrip.Tiles), with what A on each
        /// does: the tile picked stays the same one when it is still there, otherwise in range; with none, a cursor on the
        /// strip goes back to the buttons.
        /// </summary>
        public void ShowPerformance(IReadOnlyList<(string Id, Action Press)> tiles)
        {
            var before = Note();
            string? picked = PerformanceTile;
            _performance = tiles;
            int at = -1;
            for (int i = 0; i < tiles.Count && picked != null; i++)
                if (tiles[i].Id == picked) at = i;
            PerformanceIndex = at >= 0 ? at : Math.Clamp(PerformanceIndex, 0, Math.Max(0, tiles.Count - 1));
            if (tiles.Count == 0 && Zone == GamePageZone.Performance) Zone = GamePageZone.Actions;
            Tell(before);
        }

        /// <summary>The buttons changed (a download started or ended): the one picked stays in range.</summary>
        public void KeepColumnInRange()
        {
            var before = Note();
            Column = Math.Clamp(Column, 0, Math.Max(0, Actions.Count - 1));
            Tell(before);
        }

        /// <summary>
        /// The registered buttons that show for a state, in the registry's order, with what each does: what the model is given
        /// as its buttons. Generic over the element, so the model stays free of XAML.
        /// </summary>
        public static Func<GamePageState, IReadOnlyList<(string Id, Action Press)>> Buttons<TElement>(ContributionRegistry registry,
            ContributionPoint<GamePageAction<TElement>, GamePageState> point) =>
            state => registry.Visible(point, state).Select(c => (c.Id, c.Value.Press)).ToArray();

        /// <summary>
        /// Registers the built-in buttons on <paramref name="point"/>, a hundred apart: the store picker (100), ≡ Options (200),
        /// Pause (300) and Cancel (400), each shown when its rule below says so.
        /// </summary>
        public static void AddBuiltInButtons<TElement>(ContributionRegistry registry, ContributionPoint<GamePageAction<TElement>, GamePageState> point,
            GamePageAction<TElement> chooseStore, GamePageAction<TElement> options, GamePageAction<TElement> pause, GamePageAction<TElement> cancel)
        {
            registry.Add(point, ChooseStore, chooseStore, 100, ShowsStorePicker);
            registry.Add(point, Options, options, 200, ShowsOptions);
            registry.Add(point, PauseDownload, pause, 300, ShowsDownload);
            registry.Add(point, CancelDownload, cancel, 400, ShowsDownload);
        }

        /// <summary>The store picker shows when there's a copy and it isn't downloading.</summary>
        public static bool ShowsStorePicker(GamePageState state) => !state.Downloading && state.Copy != null;

        /// <summary>≡ Options shows unless the copy picked is downloading.</summary>
        public static bool ShowsOptions(GamePageState state) => !state.Downloading;

        /// <summary>Pause and Cancel show while the copy picked downloads.</summary>
        public static bool ShowsDownload(GamePageState state) => state.Downloading;

        /// <summary>The buttons for this state, worked out again only when it differs from the last one asked about.</summary>
        private Shown ShownFor(GamePageState state)
        {
            if (_shown is { } shown && shown.State == state) return shown;
            var buttons = _buttons(state);
            var ids = new List<string>(buttons.Count + 1);
            if (!state.Downloading) ids.Add(Primary);
            foreach (var button in buttons) ids.Add(button.Id);
            return _shown = new Shown(state, ids, buttons);
        }

        /// <summary>Presses a button that is showing: the main button is the view's, a registered one does its own.</summary>
        private bool Press(string button)
        {
            var shown = ShownFor(State);
            if (!shown.Ids.Contains(button)) return false;
            if (button == Primary) _primary();
            else shown.Buttons.First(b => b.Id == button).Press();
            return true;
        }

        /// <summary>A on the strip: the tile picked does what it does.</summary>
        private bool PressTile()
        {
            if (PerformanceIndex >= _performance.Count) return false;
            _performance[PerformanceIndex].Press();
            return true;
        }

        private bool StepMedia(int delta)
        {
            int index = MediaIndex + delta;
            if (index < 0 || index >= _media.Count) return false;
            MediaIndex = index;
            return true;
        }

        private static bool Set(Action change)
        {
            change();
            return true;
        }

        /// <summary>
        /// Up or Down between the rows, where the layout's named move from the row the cursor is on goes: false when it
        /// names none that is showing.
        /// </summary>
        private bool MoveRow(string move)
        {
            if (GamePageLayout.Next(_rows, RegionOf(Zone), move) is not string to || ZoneOf(to) is not GamePageZone zone) return false;
            Zone = zone;
            return true;
        }

        private static string RegionOf(GamePageZone zone) => zone switch
        {
            GamePageZone.Performance => GamePageLayout.PerformanceRegion,
            GamePageZone.Media => GamePageLayout.MediaRegion,
            GamePageZone.About => GamePageLayout.AboutRegion,
            _ => GamePageLayout.ButtonsRegion,
        };

        private static GamePageZone? ZoneOf(string region) => region switch
        {
            GamePageLayout.ButtonsRegion => GamePageZone.Actions,
            GamePageLayout.PerformanceRegion => GamePageZone.Performance,
            GamePageLayout.MediaRegion => GamePageZone.Media,
            GamePageLayout.AboutRegion => GamePageZone.About,
            _ => null,
        };

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>An action that announces the feeds it changed once it has run.</summary>
        private void Act(string id, Func<object?, bool> run) => AddAction(id, arg =>
        {
            var before = Note();
            try { return run(arg); }
            finally { Tell(before); }
        });

        /// <summary>The feeds' values before a change, to compare with after it; null when nothing listens, so nothing is noted.</summary>
        private sealed record Values(string Title, IReadOnlyList<GameCopy> Copies, int Copy, GamePageButton MainButton, IReadOnlyList<string> Actions,
            GamePageZone Zone, int Column, IReadOnlyList<string> Performance, int PerformanceIndex, IReadOnlyList<GamePageMedia> Media, int MediaIndex);

        /// <summary>A change is being noted: a call made inside it (Open's Rebuild, an action's redraw) is part of it, and announces nothing itself.</summary>
        private bool _noting;

        private Values? Note()
        {
            if (!HasFeedListeners || _noting) return null;
            _noting = true;
            return new Values(Title, Copies, CopyIndex, MainButton, Actions, Zone, Column, Performance, PerformanceIndex, Media, MediaIndex);
        }

        /// <summary>
        /// Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent.
        /// The copies, the buttons, the strip's tiles and the media are compared by what they list, as a rebuild makes new
        /// lists of the same.
        /// </summary>
        private void Tell(Values? before)
        {
            if (before == null) return;
            _noting = false;
            if (before.Title != Title) Announce(TitleFeed);
            if (!before.Copies.SequenceEqual(Copies)) Announce(CopiesFeed);
            if (before.Copy != CopyIndex) Announce(CopyFeed);
            if (before.MainButton != MainButton) Announce(MainButtonFeed);
            if (!before.Actions.SequenceEqual(Actions)) Announce(ActionsFeed);
            if (before.Zone != Zone) Announce(ZoneFeed);
            if (before.Column != Column) Announce(ActionFeed);
            if (!before.Performance.SequenceEqual(Performance)) Announce(PerformanceFeed);
            if (before.PerformanceIndex != PerformanceIndex) Announce(PerformanceSelectedFeed);
            if (!before.Media.SequenceEqual(Media)) Announce(MediaFeed);
            if (before.MediaIndex != MediaIndex) Announce(MediaSelectedFeed);
        }

        /// <summary>The buttons shown for a state: their IDs left to right, and the registered ones with what each does.</summary>
        private sealed record Shown(GamePageState State, IReadOnlyList<string> Ids, IReadOnlyList<(string Id, Action Press)> Buttons);
    }
}
