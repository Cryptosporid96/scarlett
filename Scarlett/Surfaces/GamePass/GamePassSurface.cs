using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Game Pass tab: shelves (recommended, curated lists, genres) under a featured block, the full list, and a
    /// search bar that filters the catalog as you type. A game opens its page (install with Game Pass, or play if
    /// installed). The view for <see cref="GamePassViewModel"/>; the catalog comes from <see cref="GamePassFeed"/>.
    /// </summary>
    internal sealed class GamePassSurface : ISurface, ISearchable, IShelfSurface, IOptionsSurface, IFocusSurface, ILayoutSurface, IWarmSurface
    {
        /// <summary>
        /// Its shelves (where the cursor stays while the search results show in their place) and its search bar above
        /// them, which always shows, as its layout names them.
        /// </summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Game Pass layout draws itself (a list or carousel of its games); null under Scarlett Default.</summary>
        private readonly DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private readonly IShellHost _host;
        private readonly GamePassFeed _feed;
        private readonly StoreFeed _store;
        private readonly GamePassViewModel _model;
        private readonly Grid _view;
        private readonly TextBlock _count;
        private readonly CatalogSearchBar _search;
        private readonly ShelfView _shelves;
        private readonly CoverGrid _results;
        private readonly FrameworkElement _loading;
        private readonly ProgressRing _loadingSpinner;
        private readonly FrontBlock _front = new();
        // What the featured block was last filled from (RefreshFront): its picks, the installed games' IDs (one set per list
        // of games, GamePassFeed.InstalledIds) and the day. A visit with all three the same has nothing to change in it:
        // downloads update it as they happen (BadgesChanged), and new picks come with a new build (ShowGamePass).
        private (object? Picks, HashSet<string>? Installed, DateOnly Day) _frontFrom;
        // What the shelves were last built from (GamePassViewModel.Inputs: the catalog, the lists, the library's games, the
        // installed games, the load's state and the day). The same inputs make the same shelves, so clearing a search, or a
        // load that brought nothing new, keeps the ones built; badges follow downloads as they happen (BadgesChanged).
        private GamePassInputs? _shelvesFrom;
        // Counts builds and loads, so a layout worked out off the UI thread for an earlier one is dropped (ShowLoaded).
        private int _builds;
        // A layout is being worked out off the UI thread for a load that just finished: the loading screen stays up until
        // the shelves are in place, rather than an empty page showing in between.
        private bool _planning;

        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout: its header, search bar, shelves and search results.</param>
        /// <param name="store">The Store's games, which a Game Pass game joins when its page opens.</param>
        /// <param name="allGames">The header's All games button.</param>
        /// <param name="arrange">
        /// Arranges the view from Game Pass's layout (the start's theme's own, or Scarlett Default's <c>game-pass.json</c>,
        /// or its last resort) with Game Pass's model and, when the layout reads an item's field, its games' fields;
        /// returns the drawing, whose regions the cursor moves between. Called once the model is made, before anything
        /// else uses the view's pieces.
        /// </param>
        public GamePassSurface(IShellHost host, GamePassFeed feed, StoreFeed store, Grid view, TextBlock count, UIElement allGames,
            CatalogSearchBar search, ShelfView shelves, CoverGrid results, FrameworkElement loading, ProgressRing loadingSpinner,
            Func<SurfaceModel, Func<IItemProjection>, RenderedLayout?> arrange)
        {
            _host = host;
            _feed = feed;
            _store = store;
            _view = view;
            _count = count;
            _search = search;
            _shelves = shelves;
            _results = results;
            _loading = loading;
            _loadingSpinner = loadingSpinner;
            _model = new GamePassViewModel(() => feed.Catalog, () => feed.Extras, () => feed.Lists,
                StoreCatalog.GamePassLists.Select(list => list.Title).ToArray(), () => feed.Loading, () => feed.Ready,
                () => LibraryService.Games, UnifiedStore.Key, OpenGamePassItem, OpenGamePassGrid);
            var drawn = arrange(_model, () => Items);
            var layout = drawn?.Plan ?? GamePassLayout.LastResort();
            _drawn = DrawnRegions.Of(drawn);
            Focus = _drawn != null ? DrawnRegions.Focus(layout, _model, () => _drawn) : GamePassLayout.Focus(layout);
            Action changed = () =>
            {
                _model.CatalogChanged();
                // Loading: the front and the count step aside and the spinner shows. Loaded: the shelves fill in.
                if (_feed.Loading)
                {
                    _builds++;
                    _planning = false;
                    _frontFrom = default; // the count is cleared here: the next show fills the block and the count in again
                    _shelves.ShowHeader(false);
                    UpdateLoading();
                    _count.Text = "";
                    return;
                }
                ShowLoaded();
            };
            Action badges = () =>
            {
                var installed = GamePassFeed.InstalledIds();
                _shelves.UpdateBadges(item => Badge(item, installed));
                RefreshFront(installed);
            };
            // The feed outlives the page (ShellSession): the subscriptions go with the page's lifetime.
            host.Lifetime.On(() => feed.Changed += changed, () => feed.Changed -= changed, "GamePassFeed.Changed");
            // A page built again for a theme (MainWindow.RebuildShell) gets a feed that has already loaded and won't say so
            // again: the tab fills in from it when it is first shown.
            _feedChanged = changed;
            _catchUp = feed.Requested;
            host.Lifetime.On(() => feed.BadgesChanged += badges, () => feed.BadgesChanged -= badges, "GamePassFeed.BadgesChanged");
            host.Lifetime.Defer(search.Release, "the search bar");

            shelves.SetHeader(_front);
            shelves.SelectedWithPointer += host.SelectContentWithPointer;
            shelves.Activated += tile => _model.Run(GamePassViewModel.Open, tile);
            shelves.CurrentArtChanged += host.UpdateAmbient;
            results.Activated += item => { if (item.Tag is StoreItem game) _model.Run(GamePassViewModel.Open, game); };
            allGames.Tapped += (_, _) => _model.Run(GamePassViewModel.OpenAll);
            search.Placeholder = L10n.Get("SearchPCGamePass");
            search.QueryChanged += () =>
            {
                _model.Run(GamePassViewModel.Search, _search.Query);
                if (_search.Query.Length == 0) ShowGamePass(); else ShowGamePassResults();
            };
            search.ExitRequested += up => host.LeaveSearch(up);
            search.FocusChanged += host.RefreshFocus;
        }

        // The feed's change handler, run once on the first show when the feed had loaded before this tab was made.
        private Action? _feedChanged;
        private bool _catchUp;

        public string Id => "game-pass";
        public FrameworkElement View => _view;
        public string? FocusId => (_search.Query.Length > 0 ? _results.Current?.Tag as StoreItem : _shelves.Current)?.Id;

        /// <summary>The game under the cursor on the shelves, for ≡ Options.</summary>
        public object? OptionsItem => _shelves.Current is StoreItem item && !GamePassViewModel.IsViewAll(item.Id) ? item : null;

        public void Activate()
        {
            if (_catchUp)
            {
                _catchUp = false;
                _feedChanged?.Invoke();
            }
            // Revisiting keeps the laid-out shelves; only the featured block's details may have changed (installs, the day).
            long t = FrameProbe.Stamp();
            if (_feed.Requested && _feed.Ready && _search.Query.Length == 0) RefreshFrontIfChanged(GamePassFeed.InstalledIds());
            t = Lap("tab:activate:game-pass:front", t);
            _feed.Load();
            Lap("tab:activate:game-pass:load", t);
        }

        private static long Lap(string name, long since)
        {
            FrameProbe.AddWorkSince(name, since);
            return FrameProbe.Stamp();
        }

        /// <summary>The featured block, unless it was last filled from the same picks, installed games and day (_frontFrom).</summary>
        private void RefreshFrontIfChanged(HashSet<string> installed)
        {
            if (!ReferenceEquals(_frontFrom.Picks, _model.Front) || !ReferenceEquals(_frontFrom.Installed, installed)
                || _frontFrom.Day != DateOnly.FromDateTime(DateTime.Today))
                RefreshFront(installed);
        }

        /// <summary>
        /// Before the tab is first opened, while Scarlett is idle: the catalog read from the device and the shelves and the
        /// featured block built behind Home, rather than all of it in the frames of the first switch to the tab. Only when
        /// the catalog is on the device and fresh (GamePassFeed.CachedOnDevice): the network is asked when the tab is opened,
        /// as before. Their art is decoded when the tab shows, as on any visit (Present).
        /// </summary>
        public void Warm()
        {
            if (_feed.Requested || _host.IsShowing(this) || !GamePassFeed.CachedOnDevice()) return;
            _feed.Load();
        }

        public void Deactivate() { }

        public bool HandleInput(PadButton b)
        {
            if (_drawn != null && _drawn.Input(_host, this, b)) return true;
            bool searching = _search.Query.Length > 0;
            switch (b)
            {
                case PadButton.Y: _host.BeginSearch(); break;
                case PadButton.X: _model.Run(GamePassViewModel.OpenAll); break;
                case PadButton.B when searching: _search.Clear(); break;
                case PadButton.B: _host.GoHome(); break;
                default:
                    // Up from the top reaches the search bar.
                    if (!(searching ? _results.Handle(b) : _shelves.Handle(b))) _host.Leave(b);
                    break;
            }
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            hints.Add(("A", L10n.Get("PlayInstall"))); hints.Add(("X", L10n.Get("AllGames"))); hints.Add(("Y", L10n.Get("Search")));
            hints.Add(("B", L10n.Get(_search.Query.Length > 0 ? "ClearSearch" : "Home")));
        }

        public void RefreshFocus()
        {
            // One cursor: while the search bar has it, the shelves' and results' ring steps aside.
            _search.Selected = _host.SearchHasCursor(this);
            _shelves.SetRingVisible(_host.CursorInContent);
            _results.SetRingVisible(_host.CursorInContent);
            _drawn?.ShowCursor(_host, this);
        }

        // ── Shelves ─────────────────────────────────────────────────────

        public string? AmbientArt => _shelves.CurrentArtPath;

        public void Present(bool browsing, bool launcher)
        {
            _shelves.SetActive(browsing && _shelves.Visibility == Visibility.Visible, keepArtwork: launcher);
            _results.SetActive(browsing && _results.Visibility == Visibility.Visible, keepArtwork: launcher);
            UpdateLoading();
        }

        private static string Label(GamePassShelf shelf) => shelf.Kind switch
        {
            GamePassShelfKind.Recommended => L10n.Get("RecommendedForYou"),
            GamePassShelfKind.BecauseYouPlayed => L10n.Format("BecauseYouPlayed0", shelf.Name),
            GamePassShelfKind.All => L10n.Get("AllGames"),
            _ => UnifiedStore.ShelfLabel(shelf.Name),
        };

        /// <summary>
        /// The catalog has loaded: the shelves are laid out from it. Working out the rows (recommendations from what you
        /// play, the lists, the genres) runs off the UI thread, then the shelves are put in place on it (ShowGamePass), the
        /// rows in view at once and the rest over the next frames (ShelfView.SetShelves). Nothing to work out when the
        /// shelves were built from the same inputs already.
        /// </summary>
        private async void ShowLoaded()
        {
            int build = ++_builds;
            var inputs = _model.Inputs(GamePassFeed.InstalledIds());
            if (_search.Query.Length == 0 && inputs != _shelvesFrom)
            {
                _planning = true;
                UpdateLoading();
                GamePassPlan? layout = null;
                try
                {
                    double ms;
                    (layout, ms) = await System.Threading.Tasks.Task.Run(() =>
                    {
                        long start = System.Diagnostics.Stopwatch.GetTimestamp();
                        var planned = _model.Plan(inputs);
                        return (planned, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    });
                    // Off the UI thread: counted apart from its work (the probe is read and written on the UI thread only).
                    FrameProbe.AddWork("gp:load:plan-offthread", ms);
                }
                // Worked out again on the UI thread below, as it always was before.
                catch (Exception ex) { DebugLogger.Log($"[GamePass] layout failed off the UI thread: {ex.Message}"); }
                // A newer load or build took over meanwhile: it shows its own.
                if (build != _builds) return;
                _planning = false;
                ShowGamePass(layout);
            }
            else ShowGamePass();
            UpdateLoading();
        }

        /// <param name="planned">A layout worked out off the UI thread (ShowLoaded): used if what it was made from is still
        /// what the page has, else the layout is worked out again here.</param>
        private void ShowGamePass(GamePassPlan? planned = null)
        {
            if (_search.Query.Length > 0) { ShowGamePassResults(); return; }
            long t = FrameProbe.Stamp(), lap = t;
            _builds++;
            if (_planning)
            {
                // This build takes over from the one being worked out off the UI thread, and its loading screen.
                _planning = false;
                UpdateLoading();
            }
            _results.Visibility = Visibility.Collapsed;
            _shelves.Visibility = Visibility.Visible;
            _host.RefreshPresentation();
            lap = Lap("gp:show:views", lap);
            var installed = GamePassFeed.InstalledIds();
            var inputs = _model.Inputs(installed);
            bool rebuild = inputs != _shelvesFrom;
            if (rebuild)
            {
                _model.Apply(planned != null && planned.From == inputs ? planned : _model.Plan(inputs));
                lap = Lap("gp:show:model", lap);
                RefreshFront(installed);
            }
            else RefreshFrontIfChanged(installed);
            _shelves.ShowHeader(_feed.Ready);
            lap = Lap("gp:show:front", lap);

            if (rebuild)
            {
                var shelves = _model.Shelves;
                var view = new List<Shelf>();
                for (int n = 0; n < shelves.Count; n++)
                {
                    var shelf = shelves[n];
                    var tiles = shelf.Shown.ToList();
                    if (shelf.ViewAll) tiles.Add(ViewAllTile(n, shelf.Games.Count));
                    view.Add(new Shelf(Label(shelf), tiles, RankedCovers: shelf.Ranked));
                }
                _shelves.SetShelves(view, L10n.Get("CouldntLoadTheGamePassCatalog"), item => Badge(item, installed));
                _shelvesFrom = inputs;
                Lap("gp:show:shelves", lap);
            }
            FrameProbe.AddWorkSince("gp:show", t);
        }

        private static StoreItem ViewAllTile(int index, int count) =>
            new() { Id = GamePassViewModel.ViewAllId(index), Title = L10n.Format("ViewAll0", count), OpensList = true };

        private void RefreshFront(HashSet<string>? installed = null)
        {
            installed ??= GamePassFeed.InstalledIds();
            var today = DateOnly.FromDateTime(DateTime.Today);
            FrontCard? feature = null;
            FrontPanel? leaving = null, coming = null;
            if (_model.Front is { } picks)
            {
                if (picks.Feature is { } pick)
                {
                    string label = pick.Shelf == "RecommendedForYou" ? L10n.Get("RecommendedForYou") : UnifiedStore.ShelfLabel(pick.Shelf);
                    string detail = L10n.Get("IncludedWithGamePass");
                    if (pick.Game.Categories?.FirstOrDefault() is string category)
                        detail += " · " + UnifiedStore.ShelfLabel(category);
                    feature = new FrontCard(pick.Game, Label: label, Detail: detail, Dot: true);
                }

                FrontPanel? Panel(int index, List<StoreItem> rows, bool showDates)
                {
                    if (index < 0 || rows.Count == 0) return null;
                    var shelf = _model.Shelves[index];
                    var cards = rows.Select(item => new FrontCard(item,
                        Detail: DownloadBadge(item) ?? (!showDates && installed.Contains(item.Id) ? L10n.Get("Installed")
                            : item.Categories?.FirstOrDefault() is string category ? UnifiedStore.ShelfLabel(category) : null),
                        Date: showDates ? FrontPicks.UpcomingDate(item.ReleaseDate, today) : null)).ToList();
                    return new FrontPanel(Label(shelf), ViewAllTile(index, shelf.Games.Count), cards);
                }

                leaving = Panel(_model.LeavingIndex, picks.Leaving, false);
                coming = Panel(_model.ComingIndex, picks.Coming, true);
            }
            _front.Update(new(feature, Middle: leaving, Right: coming));
            _frontFrom = (_model.Front, installed, today);
            if (_search.Query.Length == 0 && _feed.Ready)
            {
                var catalog = _feed.Catalog;
                int count = catalog.Count(item => installed.Contains(item.Id));
                _count.Text = catalog.Count == 0 ? "" : count == 0 ? L10n.Format("GameCount", catalog.Count)
                    : L10n.Format("GamePassCountInstalled", catalog.Count, count);
            }
        }

        private static string? DownloadBadge(StoreItem item) =>
            DownloadManager.Find(item) is { Active: true } job ? job.Badge : null;

        private string? Badge(StoreItem s) => Badge(s, GamePassFeed.InstalledIds());

        private StoreProjection? _items;

        /// <summary>
        /// The fields of Game Pass's games (<c>gamepass.front</c>, <c>gamepass.games</c>, <c>gamepass.search.results</c>)
        /// for a layout's templates: the price the catalog gives, the badge as the game's tile shows it, and whether it is
        /// installed. Made when first asked for; each field is worked out only when a template reads it.
        /// </summary>
        public IItemProjection Items => _items ??= new StoreProjection(
            price: item => (item as StoreItem)?.Price ?? "",
            badge: item => item is StoreItem s ? Badge(s) : null,
            installed: item => item is StoreItem s && LibraryService.Games.Any(g => string.Equals(g.StoreId, s.Id, StringComparison.OrdinalIgnoreCase)));

        private string? Badge(StoreItem s, HashSet<string> installed)
        {
            if (GamePassViewModel.IsViewAll(s.Id)) return null;
            if (DownloadBadge(s) is string badge) return badge;
            if (installed.Contains(s.Id)) return L10n.Get("Installed");
            if (_feed.Lists.TryGetValue("Coming soon", out var soon) && soon.Contains(s.Id)) return L10n.Get("ComingSoon");
            if (_feed.Lists.TryGetValue("Leaving soon", out var leaving) && leaving.Contains(s.Id)) return L10n.Get("LeavingSoon");
            return null;
        }

        /// <summary>The game page for a Game Pass game (install with Game Pass, or play if installed).</summary>
        private void OpenGamePassItem(StoreItem s)
        {
            var key = UnifiedStore.Key(s.Title);
            bool inCatalog = _feed.Catalog.Any(i => i.Id == s.Id);
            if (!_store.Games.TryGetValue(key, out var g))
            {
                g = new StoreGame { Key = key, Title = s.Title, CoverUrl = s.CoverUrl, HeroUrl = s.HeroUrl, WideUrl = s.WideUrl, Description = s.Description };
                _store.Games[key] = g;
            }
            if (inCatalog && !g.Offers.Any(o => o.GamePass))
                g.Offers.Add(new StoreOffer { Source = GameSource.Xbox, GamePass = true, PriceText = "Game Pass", Item = s });
            g.Description ??= s.Description;
            _host.OpenStoreProduct(g);
        }

        /// <summary>A full grid of Game Pass games (a shelf's "View all", or every game).</summary>
        private void OpenGamePassGrid(GamePassShelf shelf)
        {
            var installed = GamePassFeed.InstalledIds();
            var items = shelf.Games.Select(item => StoreCover(item, Badge(item, installed) ?? ""));
            _host.OpenCatalogGrid<StoreItem>(L10n.Get("GamePass"), L10n.Format("Text01Games", Label(shelf), shelf.Games.Count), items, OpenGamePassItem);
        }

        private static CoverItem StoreCover(StoreItem s, string badge) => new()
        {
            Title = s.Title, Tag = s, Badge = badge,
            Artwork = () => ArtworkService.StoreArtAsync(s.CoverUrl, s.Title, ArtKind.Cover, $"store_{s.Source}_{s.Id}_cover"),
        };

        // ── Search: the bar filters the catalog as you type ─────────────

        public bool SearchEditing => _search.IsEditing;

        public void BeginTyping() => _search.Begin();

        // The results follow every keystroke: there's nothing left to search for.
        public void SubmitSearch() { }

        private void ShowGamePassResults()
        {
            string query = _search.Query;
            var matches = _model.Matches(query);
            _shelves.Visibility = Visibility.Collapsed;
            _results.Visibility = Visibility.Visible;
            _host.RefreshPresentation();
            _results.SetColumns(6, 150, 232);
            // One look at what's installed for the whole list, not one per result on every keystroke.
            var installed = GamePassFeed.InstalledIds();
            _results.SetItems(matches.Select(game => StoreCover(game, Badge(game, installed) ?? "")).ToList(),
                _feed.Ready ? L10n.Format("NoMatchesFor0", query) : L10n.Get("LoadingGamePass"), _results.Current?.Tag);
            _count.Text = L10n.Format(matches.Count == 1 ? "OneResult" : "ResultCount", matches.Count);
            _host.UpdateFooter();
        }

        // ── Loading screen ──────────────────────────────────────────────

        private void UpdateLoading()
        {
            bool loading = _host.LauncherIsActive && _host.IsShowing(this) && (_feed.Loading || _planning);
            _loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            _loadingSpinner.IsActive = loading;
        }
    }
}
