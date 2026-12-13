using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Library tab: a rail of collections (games, emulated games, apps, hidden) with Achievements and Downloads among
    /// them, beside a grid of tiles with a search bar and Sort and filter above it, or Downloads' list of downloads. The view for
    /// <see cref="LibraryViewModel"/>; the titles come from <see cref="LibraryFeed"/>. The game page, panels and the
    /// achievements a tile opens are the shell's, reached through <see cref="IShellHost"/>.
    /// </summary>
    internal sealed class LibrarySurface : ISurface, ISearchable, IArtSurface, IRailSurface, IOptionsSurface, IWarmSurface, IFocusSurface, ILayoutSurface
    {
        /// <summary>Its grid, the search bar above it (hidden in Downloads) and the rail of sections on its left, as its layout names them.</summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Library layout draws itself (a list or carousel of its tiles); null under Scarlett Default.</summary>
        private readonly DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private static double RailRow => Metrics.LibraryRail.Row;
        private static double RailGap => Metrics.LibraryRail.Gap;
        private static double RailHeader => Metrics.LibraryRail.Header;

        private readonly IShellHost _host;
        private readonly LibraryFeed _feed;
        private readonly LibraryViewModel _model;
        private readonly Grid _view;
        private readonly StackPanel _rail;
        private readonly Border _railIndicator;
        private readonly TextBlock _count;
        private readonly CatalogSearchBar _search;
        private readonly FrameworkElement _sortHint;
        private readonly TextBlock _sortText;
        private readonly CoverGrid _grid;
        private readonly FrameworkElement _downloadsScroll;
        private readonly StackPanel _downloadsList;
        private readonly Dictionary<GameSource, StoreIcon> _storeIcons = new();
        private List<Grid> _railRows = new();
        /// <summary>Each selectable rail row's count, where it shows one: in step with <see cref="_railRows"/>.</summary>
        private readonly List<TextBlock?> _railCounts = new();
        /// <summary>The rail's lines as drawn now (see <see cref="BuildRail()"/>).</summary>
        private List<RailLine> _railLines = new();
        private bool _dirty = true;
        /// <summary>Counts every change to time played and achievements (PlayStats.Changed): Most played and Achievements follow it.</summary>
        private long _playVersion;
        /// <summary>The cells the grid is laid out in now (CoverGrid.xaml starts with cover cells).</summary>
        private GridCells _cells = GridCells.Covers;

        /// <summary>The grid's cells: covers, squares (Emulated's cartridges and cases), or icon tiles (a collection drawn as icons).</summary>
        private enum GridCells { Covers, Squares, Icons }

        /// <summary>Plugins: their collections are on the rail, and the Library asks them for fresh lists when it comes on screen.</summary>
        private readonly Plugins.PluginHost _plugins;

        /// <summary>The Library was being browsed when last presented: plugins are asked for their lists only as it comes on.</summary>
        private bool _browsing;

        /// <param name="registry">Where the built-in collections are registered (library.collection) and the rail is read from.</param>
        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout: the rail on the left and the grid or Downloads on the right.</param>
        /// <param name="rail">The rail's rows; <paramref name="railIndicator"/> glides to the picked one.</param>
        /// <param name="count">The line above the grid: how many games, and the store they're narrowed to.</param>
        /// <param name="sortHint">X Sort and filter, with <paramref name="sortText"/> saying how the games are sorted.</param>
        /// <param name="downloadsScroll">Downloads' list, shown in the grid's place, with its rows in <paramref name="downloadsList"/>.</param>
        /// <param name="plugins">The plugins, whose collections join the rail (on <paramref name="registry"/>, the session's).</param>
        /// <param name="arrange">
        /// Arranges the view from the Library's layout (the start's theme's own, or Scarlett Default's <c>library.json</c>,
        /// or its last resort) with the Library's model; returns the drawing, whose regions the cursor moves between.
        /// Called once the model is made, before anything else uses the view's pieces.
        /// </param>
        public LibrarySurface(IShellHost host, LibraryFeed feed, ContributionRegistry registry, Grid view, StackPanel rail, Border railIndicator, TextBlock count,
            CatalogSearchBar search, FrameworkElement sortHint, TextBlock sortText, CoverGrid grid, FrameworkElement downloadsScroll,
            StackPanel downloadsList, Plugins.PluginHost plugins, Func<SurfaceModel, RenderedLayout?> arrange)
        {
            _host = host;
            _plugins = plugins;
            _feed = feed;
            _view = view;
            _rail = rail;
            _railIndicator = railIndicator;
            _count = count;
            _search = search;
            _sortHint = sortHint;
            _sortText = sortText;
            _grid = grid;
            _grid.LogName = "library";
            _downloadsScroll = downloadsScroll;
            _downloadsList = downloadsList;
            // Before the collections, whose lists follow it: raised on whichever thread changed the numbers.
            Action played = () => System.Threading.Interlocked.Increment(ref _playVersion);
            host.Lifetime.On(() => PlayStats.Changed += played, () => PlayStats.Changed -= played, "PlayStats.Changed");
            // The built-in lists are kept while the titles, the apps, the hidden games and time played stay the same objects
            // and numbers (LibraryFeed and LibraryService hand out the same lists until something changes): a move along the
            // rail then sorts nothing.
            LibraryCollections.Register(registry, ShellContributions.LibraryCollections, () => feed.Entries,
                () => LibraryService.Apps.Where(a => !LibraryService.IsHidden(a)), () => LibraryService.Hidden, PlayStats.SecondsPlayed,
                L10n.Get, () => (feed.Entries, LibraryService.Apps, LibraryService.Hidden, System.Threading.Interlocked.Read(ref _playVersion)));
            _model = new LibraryViewModel(registry, ShellContributions.LibraryCollections, () => feed.Entries, () => LibraryService.Hidden,
                () => SettingsStore.Data.HidePlayStats ? null : AchievementGamesInLibrary(), () => DownloadManager.Jobs.Count,
                host.OpenEntry, host.OpenGame, host.OpenAchievements, host.OpenRecentUnlocks, host.OpenAddProgram, host.OpenAddEmulated);
            var drawn = arrange(_model);
            var layout = drawn?.Plan ?? LibraryLayout.LastResort();
            _drawn = DrawnRegions.Of(drawn);
            Focus = _drawn != null
                ? DrawnRegions.Focus(layout, _model, () => _drawn, id => id != ScreenRegions.Search || _search.Visibility == Visibility.Visible)
                : LibraryLayout.Focus(layout, () => _search.Visibility == Visibility.Visible);
            // The feed outlives the page (ShellSession): the subscription goes with the page's lifetime.
            host.Lifetime.On(() => feed.OwnedChanged += Build, () => feed.OwnedChanged -= Build, "LibraryFeed.OwnedChanged");
            // Plugins' collections came, went or listed other games: the rail and the grid follow, now or the next time they show.
            host.Lifetime.On(() => plugins.CollectionsChanged += Build, () => plugins.CollectionsChanged -= Build, "PluginHost.CollectionsChanged");
            // Time played and achievements, turned on or off in Settings: the tiles and the Achievements section follow.
            host.Lifetime.Add(HostEvents.Bus.Subscribe<SettingChanged>(e => { if (e.Setting == nameof(ScarlettSettingsData.HidePlayStats)) Build(); }), "setting.changed");
            host.Lifetime.Defer(search.Release, "the search bar");

            railIndicator.TranslationTransition = new Vector3Transition { Duration = Motion.Normal };
            grid.Activated += item => _model.Run(LibraryViewModel.Open, item.Tag);
            search.Placeholder = L10n.Get("SearchLibrary");
            search.QueryChanged += () =>
            {
                _model.Run(LibraryViewModel.Search, _search.Query);
                Build();
            };
            search.ExitRequested += up => host.LeaveSearch(up);
            search.FocusChanged += host.RefreshFocus;
            sortHint.Tapped += (_, _) => { if (_model.HasSort) OpenSortAndFilter(); };
        }

        public string Id => "library";
        public FrameworkElement View => _view;

        public string? FocusId => InDownloads ? FocusedJob?.Item.Id : LibraryViewModel.TileKey(_grid.Current?.Tag);

        /// <summary>What's under the cursor, for ≡ Options: a game, an owned store copy, or a download's game.</summary>
        public object? OptionsItem => InDownloads ? FocusedJob?.Item : _grid.Current?.Tag is LibraryEntry le ? (object?)le.Primary ?? le.Owned.FirstOrDefault()
            : _grid.Current?.Tag is AchievementTile tile ? tile.Game : _grid.Current?.Tag;

        private bool InDownloads => _host.IsShowing(this) && _model.Section == LibraryViewModel.Downloads;

        /// <summary>Library → Achievements is in view (its tiles open a game's achievements rather than the game).</summary>
        private bool InAchievements => _host.IsShowing(this) && _model.Section == LibraryViewModel.Achievements;

        public void Activate() { }

        public void Deactivate() { }

        public void Warm()
        {
            if (!_dirty || !_host.LauncherIsActive || _host.IsShowing(this)) return;
            _dirty = false;
            _warmNext = WarmPiece.Start;
            try { BuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/library] {ex}"); }
            // Not on screen: as for a tab you have switched away from, what was decoded for it stays.
            _grid.SetActive(false, keepArtwork: true);
        }

        // ── Built ahead in pieces ───────────────────────────────────────
        //
        // Building the page in one go behind Home took 50 ms in the VM (several frames at 7 W), and a press that came
        // meanwhile waited for all of it. The shell's warm-up (WarmStep) now builds it in pieces a frame or so apart, each a
        // few ms: the lists of games and the record's achievements read off the UI thread, the model laid out, the titles
        // grouped, the rail's counts, the rail, the listing, its tiles (made and kept a couple of ms at a time, so the grid
        // finds them kept), and last the grid given its tiles. The page stays out of date (_dirty) until the last piece,
        // so a tab shown partway is built in one go as it shows, exactly as without the warm-up. Every change that makes
        // the page out of date (Build, ShowNext, LeaveDownloads) is counted (_changes): pieces begun before one start over.

        private enum WarmPiece { Start, Data, LayOut, Titles, Counts, Rail, List, Items, Grid }

        // About this much of the UI thread for a piece that works through a list (the rail's counts, the tiles).
        private const double WarmPieceMs = 2;
        // The lists and achievements read off the UI thread are waited for at most this long, then read as a build reads them.
        private const long WarmDataWaitMs = 2000;

        private WarmPiece _warmNext;
        private int _changes, _warmFor;
        private Task<KeptAchievements?>? _warmData;
        private long _warmDataAt;
        /// <summary>How many times this round read ahead (once more when a press held the rest back until what was read is stale).</summary>
        private int _warmDataReads;
        /// <summary>The last piece only waited for what is read off the UI thread (timed as warm:library:wait).</summary>
        private bool _warmWaited;
        private int _warmCount, _warmTile;
        private LibraryListing? _warmListing;
        private string? _warmFocusKey;

        public bool WarmStep()
        {
            if (!_dirty || !_host.LauncherIsActive || _host.IsShowing(this))
            {
                _warmNext = WarmPiece.Start;
                return false;
            }
            if (_warmNext == WarmPiece.Start || _warmFor != _changes)
            {
                _warmFor = _changes;
                _warmNext = WarmPiece.Data;
                _warmData = null;
                _warmDataReads = 0;
                _warmListing = null;
            }
            long t = FrameProbe.Stamp();
            var piece = _warmNext;
            _warmWaited = false;
            bool more;
            try { more = BuildPiece(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[CRASH/library] {ex}");
                // As a build that failed in one go: not tried again until something changes.
                _dirty = false;
                _warmNext = WarmPiece.Start;
                more = false;
            }
            // Not on screen: as for a tab you have switched away from, what was decoded for it stays.
            _grid.SetActive(false, keepArtwork: true);
            FrameProbe.AddWorkSince(_warmWaited ? "warm:library:wait" : "warm:library:" + piece.ToString().ToLowerInvariant(), t);
            return more;
        }

        /// <summary>The next piece of the page built ahead (<see cref="_warmNext"/>). Returns whether there is more.</summary>
        private bool BuildPiece()
        {
            switch (_warmNext)
            {
                case WarmPiece.Data:
                {
                    // The lists of games are made again after a library change (names looked up in the registry and Steam's
                    // files), and the achievements read the record and the accounts' files: both away from the UI thread.
                    bool achievements = !SettingsStore.Data.HidePlayStats;
                    long plays = System.Threading.Interlocked.Read(ref _playVersion), at = Environment.TickCount64;
                    _warmDataAt = at;
                    _warmDataReads++;
                    _warmData = Task.Run<KeptAchievements?>(() =>
                    {
                        var games = LibraryService.Games;
                        _ = LibraryService.Hidden;
                        return achievements ? new KeptAchievements(games, plays, at, AchievementGamesIn(games)) : null;
                    });
                    _warmNext = WarmPiece.LayOut;
                    return true;
                }
                case WarmPiece.LayOut:
                {
                    if (_warmData is { IsCompleted: false } && Environment.TickCount64 - _warmDataAt < WarmDataWaitMs)
                    {
                        _warmWaited = true;
                        return true;
                    }
                    if (_warmData is { IsCompletedSuccessfully: true, Result: { } read })
                    {
                        // A press held this piece back until the achievements read are about to be read again anyway:
                        // read them again ahead (once), rather than on the UI thread as the model lays out.
                        if (Environment.TickCount64 - read.At > AchievementRecheckMs / 2 && _warmDataReads < 2)
                        {
                            _warmNext = WarmPiece.Data;
                            return true;
                        }
                        // Kept as AchievementGamesInLibrary keeps its own, so laying out finds it (unless the games or the
                        // record changed meanwhile: then it reads them again itself, as it always did).
                        _keptAchievements = read;
                    }
                    else if (_warmData is { IsFaulted: true } failed) DebugLogger.Log($"[Library] reading ahead failed: {failed.Exception?.GetBaseException().Message}");
                    _warmData = null;
                    LayOutModel();
                    _warmNext = WarmPiece.Titles;
                    return true;
                }
                case WarmPiece.Titles:
                    _ = _feed.Entries; // grouped once per library change
                    _warmCount = 0;
                    _warmNext = WarmPiece.Counts;
                    return true;
                case WarmPiece.Counts:
                {
                    // The built-in collections keep their counts (LibraryListingMemo), so the rail finds them counted. A
                    // plugin's collection isn't counted here: its code would run twice.
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var sections = _model.Sections;
                    while (_warmCount < sections.Count)
                    {
                        string id = sections[_warmCount++];
                        if (_model.IsBuiltIn(id)) _model.Count(id);
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= WarmPieceMs) break;
                    }
                    if (_warmCount >= sections.Count) _warmNext = WarmPiece.Rail;
                    return true;
                }
                case WarmPiece.Rail:
                    if (!BuildHead())
                    {
                        WarmBuilt(); // Downloads: its list was drawn with the rail
                        return false;
                    }
                    _warmNext = WarmPiece.List;
                    return true;
                case WarmPiece.List:
                    (_warmListing, _warmFocusKey) = ListGrid();
                    _warmTile = 0;
                    _warmNext = WarmPiece.Items;
                    return true;
                case WarmPiece.Items:
                {
                    var listing = _warmListing!;
                    _warmTile = KeepItems(_model.Section ?? LibraryViewModel.Installed, listing, listing.Shape == LibraryTileShape.Icon, _warmTile, WarmPieceMs);
                    if (_warmTile >= listing.Tiles.Count) _warmNext = WarmPiece.Grid;
                    return true;
                }
                case WarmPiece.Grid:
                    BuildGrid(_warmListing!, _warmFocusKey);
                    WarmBuilt();
                    // A download's count that changed after the rail was drawn (written in place only once the page is built).
                    UpdateDownloadsCount();
                    return false;
                default:
                    _warmNext = WarmPiece.Start;
                    return false;
            }
        }

        /// <summary>The last piece is through: the page is up to date.</summary>
        private void WarmBuilt()
        {
            _dirty = false;
            _warmNext = WarmPiece.Start;
            _warmListing = null;
        }

        public bool HandleInput(PadButton b)
        {
            if (_drawn != null && _drawn.Input(_host, this, b)) return true;
            switch (b)
            {
                case PadButton.LT: StepSection(LibraryViewModel.PreviousSection); break;
                case PadButton.RT: StepSection(LibraryViewModel.NextSection); break;
                case PadButton.X when !InDownloads && _model.HasSort: OpenSortAndFilter(); break;
                case PadButton.Y when !InDownloads: _host.BeginSearch(); break;
                case PadButton.B when !InDownloads && _search.Query.Length > 0: _search.Clear(); break;
                case PadButton.B: _host.GoHome(); break;
                default:
                    // Up from the top reaches the search bar (the header in Downloads, where it hides); Left reaches the rail.
                    if (InDownloads) { if (!DownloadInput(b)) _host.Leave(b); }
                    else if (!_grid.Handle(b)) _host.Leave(b);
                    break;
            }
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            if (InDownloads)
            {
                hints.Add(("A", L10n.Get("PauseResume"))); hints.Add(("X", L10n.Get("Cancel")));
                hints.Add(("Y", FocusedJob is { } focusedJob && NeedsSpace(focusedJob) ? L10n.Get("FreeUpSpace") : L10n.Get("MoveUp")));
                hints.Add(("B", L10n.Get("Home")));
                return;
            }
            hints.Add(("A", L10n.Get(InAchievements ? "Select" : "Play")));
            if (_model.HasSort) hints.Add(("X", L10n.Get("SortAndFilter")));
            hints.Add(("Y", L10n.Get("Search"))); hints.Add(("B", L10n.Get(_search.Query.Length > 0 ? "ClearSearch" : "Home")));
        }

        public void RefreshFocus()
        {
            bool rail = _host.RailHasCursor(this);
            for (int i = 0; i < _railRows.Count; i++)
                SetRing(_railRows[i], rail && i == _model.Index);
            // One cursor: while the search bar has it, the grid's ring steps aside.
            _search.Selected = _host.SearchHasCursor(this);
            _grid.SetRingVisible(_host.CursorInContent);
            if (InDownloads) UpdateDownloadRows();
            _drawn?.ShowCursor(_host, this);
        }

        private static void SetRing(FrameworkElement el, bool on)
        {
            if (el is Grid g) g.BorderBrush = on ? Palette.FocusRingBrush : NoRing;
            else if (el is Border b) b.BorderBrush = on ? Palette.FocusRingBrush : NoRing;
        }

        public void Present(bool browsing, bool launcher)
        {
            _grid.SetActive(browsing && !InDownloads, keepArtwork: launcher);
            if (browsing && _dirty) Build();
            // Plugins' collections show the games they last gave; each plugin is asked for a fresh list in the background.
            if (browsing && !_browsing) _plugins.ShowLists(Plugins.PluginListKind.Collection);
            _browsing = browsing;
        }

        // ── Asked for by the shell ──────────────────────────────────────

        /// <summary>Lays the page out again now if it's in view, otherwise the next time it is.</summary>
        public void Build()
        {
            _dirty = true;
            _changes++;
            if (!_host.IsShowing(this)) _host.WarmSoon(this);
            if (!_host.IsShowing(this) || !_host.LauncherIsActive || _host.PageOrMenuOpen) return;
            _dirty = false;
            try { BuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/library] {ex}"); }
        }

        /// <summary>New unlocks in the record: Library → Achievements, if it's in view, shows them.</summary>
        public void RefreshAchievements()
        {
            if (InAchievements) Build();
        }

        /// <summary>The next time the page is laid out it shows this rail entry, by its ID (where something just added landed).</summary>
        public void ShowNext(string id)
        {
            _model.ShowNext(id);
            _dirty = true;
            _changes++;
        }

        /// <summary>The Library's own pick, for a live rebuild to put back: its section, sort, store filter and search text.</summary>
        internal LibraryState SavePick() => new(_model.Section, _model.Sort.ToString(), _model.StoreFilter?.ToString(), _model.Query);

        /// <summary>
        /// Puts back a pick saved by <see cref="SavePick"/> on a Library just built: the sort and filter by name, the
        /// section by ID (or where the rail starts when this Library has no such section), then the search text.
        /// </summary>
        internal void RestorePick(LibraryState pick)
        {
            if (Enum.TryParse<LibrarySort>(pick.Sort, out var sort)) _model.Run(LibraryViewModel.SortBy, sort);
            if (pick.StoreFilter != null && Enum.TryParse<GameSource>(pick.StoreFilter, out var store)) _model.Run(LibraryViewModel.FilterStore, store);
            if (pick.Section != null) ShowNext(pick.Section);
            // As if typed: the box's change runs the search and builds the page.
            if (pick.Query.Length > 0) _search.SetQuery(pick.Query);
            Build();
        }

        /// <summary>Back to the games when Downloads is in view (the Library button goes to the games).</summary>
        public void LeaveDownloads()
        {
            if (!InDownloads) return;
            _model.Run(LibraryViewModel.SelectSection, 0);
            _dirty = true;
            _changes++;
        }

        /// <summary>
        /// A download started, moved on or finished: Downloads' rows or the rail's count follow. Downloads' list is the
        /// only part of the page that shows a download's progress, and the rail's Downloads count the only part elsewhere
        /// that shows downloads at all, so a progress update changes those in place and leaves the rest of the page as
        /// it is (it used to have the whole page laid out again).
        /// </summary>
        public void DownloadsChanged()
        {
            if (_model.Section == LibraryViewModel.Downloads)
            {
                if (!_host.LauncherIsActive || !_host.IsShowing(this)) _dirty = true; // Downloads' list is drawn again when it shows
                else if (_dlRows.Count == DownloadManager.Jobs.Count && _dlRows.All(r => DownloadManager.Jobs.Contains(r.Job))) UpdateDownloadRows();
                else Build();
                return;
            }
            UpdateDownloadsCount();
        }

        /// <summary>The rail's Downloads count, written in place (when the rail isn't waiting to be drawn anew anyway).</summary>
        private void UpdateDownloadsCount()
        {
            if (_dirty || _railRows.Count != _model.Sections.Count) return;
            int row = -1;
            for (int i = 0; i < _model.Sections.Count; i++)
                if (_model.Sections[i] == LibraryViewModel.Downloads) { row = i; break; }
            if (row < 0) return;
            int count = _model.Count(LibraryViewModel.Downloads);
            string? text = count == 0 ? null : count.ToString();
            SetRailCount(row, text);
            // Kept in step with what's drawn, so the next rail build compares with it.
            for (int i = 0, entry = -1; i < _railLines.Count; i++)
                if (!_railLines[i].Header && ++entry == row) { _railLines[i] = _railLines[i] with { Count = text }; break; }
        }

        // ── Rail ────────────────────────────────────────────────────────

        public int RailIndex => _model.Index;

        public int RailCount => _model.Sections.Count;

        public void SelectRail(int index)
        {
            _model.Run(LibraryViewModel.SelectSection, index);
            Build();
        }

        private void StepSection(string action)
        {
            _model.Run(action);
            Build();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        /// <summary>The rail's name for an entry: a collection's own label, the fixed pages' names.</summary>
        private string Label(string id)
        {
            switch (id)
            {
                case LibraryViewModel.Achievements: return L10n.Get("Achievements");
                case LibraryViewModel.Downloads: return L10n.Get("Downloads");
            }
            try { return _model.Collection(id)?.Label() ?? id; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] collection {id}'s label failed: {ex.Message}");
                return id;
            }
        }

        /// <summary>A line of the rail: a header, or a section's row with its count (null for none).</summary>
        private readonly record struct RailLine(string Label, string? Count, bool Header);

        /// <summary>
        /// The rail as the model lays it out. When it has the same sections under the same names as the rail drawn now,
        /// which is every move along it, the rows stay and only a count that changed is written again; otherwise it is
        /// drawn anew. Then the indicator glides to the picked row and the rows' rings follow.
        /// </summary>
        private void BuildRail()
        {
            long t = FrameProbe.Stamp();
            var lines = new List<RailLine> { new(L10n.Get("Games"), null, true) };
            foreach (var id in _model.Sections)
            {
                if (id == LibraryViewModel.Apps) lines.Add(new(L10n.Get("Apps"), null, true));
                if (id == LibraryViewModel.Downloads) lines.Add(new(L10n.Get("Manage"), null, true));
                int count = _model.Count(id);
                lines.Add(new(Label(id), id == LibraryViewModel.Downloads && count == 0 ? null : count.ToString(), false));
            }
            if (SameRail(lines))
            {
                int row = 0;
                foreach (var line in lines)
                    if (!line.Header) SetRailCount(row++, line.Count);
            }
            else DrawRail(lines);
            _railLines = lines;
            PlaceRailIndicator();
            // This page's rings: the rows' and the grid's. The shell draws the other pages' when the cursor moves.
            RefreshFocus();
            FrameProbe.AddWorkSince("lib:rail", t);
        }

        /// <summary>The rail drawn now has these lines' headers and names in this order (their counts may differ).</summary>
        private bool SameRail(List<RailLine> lines)
        {
            if (_railLines.Count != lines.Count || _rail.Children.Count != lines.Count) return false;
            int rows = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Header != _railLines[i].Header || lines[i].Label != _railLines[i].Label) return false;
                if (!lines[i].Header) rows++;
            }
            return rows == _railRows.Count && rows > 0;
        }

        /// <summary>Draws the rail's lines: headers, and rows the cursor can pick (in <see cref="_railRows"/>).</summary>
        private void DrawRail(List<RailLine> lines)
        {
            _rail.Children.Clear();
            _railRows = new List<Grid>();
            _railCounts.Clear();
            int entry = -1;
            foreach (var (label, count, header) in lines)
            {
                if (header)
                {
                    _rail.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Opacity = 0.55, Height = RailHeader, Padding = new Thickness(14, 12, 0, 0) });
                    continue;
                }
                int index = ++entry;
                var row = new Grid
                {
                    Height = RailRow,
                    Margin = new Thickness(0, 0, 0, RailGap),
                    Padding = new Thickness(14, 0, 14, 0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = Shape.FocusRingThickness,
                    BorderBrush = new SolidColorBrush(Colors.Transparent),
                    CornerRadius = Shape.CornerMedium,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    }
                };
                _railRows.Add(row);
                var countText = count != null ? RailCountText(count) : null;
                if (countText != null) row.Children.Add(countText);
                _railCounts.Add(countText);
                row.Tapped += (_, _) => { _model.Run(LibraryViewModel.SelectSection, index); Build(); };
                _rail.Children.Add(row);
            }
        }

        private static TextBlock RailCountText(string count) =>
            new() { Text = count, FontSize = TypeRamp.BodyLarge, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>Writes a rail row's count in place: added, changed or taken away.</summary>
        private void SetRailCount(int row, string? count)
        {
            if (row < 0 || row >= _railRows.Count) return;
            var shown = _railCounts[row];
            if (count == null)
            {
                if (shown == null) return;
                _railRows[row].Children.Remove(shown);
                _railCounts[row] = null;
            }
            else if (shown == null)
            {
                shown = RailCountText(count);
                _railRows[row].Children.Add(shown);
                _railCounts[row] = shown;
            }
            else if (shown.Text != count) shown.Text = count;
        }

        /// <summary>The indicator glides to the picked (non-header) row.</summary>
        private void PlaceRailIndicator()
        {
            double y = 0, selectedY = 0;
            int entry = -1;
            foreach (var line in _railLines)
            {
                if (line.Header) { y += RailHeader; continue; }
                if (++entry == _model.Index) selectedY = y;
                y += RailRow + RailGap;
            }
            var at = new Vector3(0, (float)selectedY, 0);
            if (_railIndicator.Translation != at) _railIndicator.Translation = at;
        }

        // ── Grid ────────────────────────────────────────────────────────

        private void BuildCore()
        {
            long started = FrameProbe.Stamp();
            LayOutModel();
            if (BuildHead())
            {
                var (listing, focusKey) = ListGrid();
                BuildGrid(listing, focusKey);
            }
            FrameProbe.AddWorkSince("lib:build", started);
        }

        /// <summary>The model lays the rail out again from the registry and the library as they are now.</summary>
        private void LayOutModel()
        {
            long t = FrameProbe.Stamp();
            _model.LayOut();
            FrameProbe.AddWorkSince("lib:layout", t);
        }

        /// <summary>
        /// The rail, and the grid or Downloads in its place, for the picked entry. Returns whether the grid follows (it
        /// doesn't in Downloads, whose list is drawn here).
        /// </summary>
        private bool BuildHead()
        {
            // What the view does specially goes by the entry's ID; a collection it doesn't know is drawn as Installed is.
            var section = _model.Section ?? LibraryViewModel.Installed;
            BuildRail();

            bool downloads = section == LibraryViewModel.Downloads;
            _grid.SetActive(!downloads);
            _grid.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            _downloadsScroll.Visibility = downloads ? Visibility.Visible : Visibility.Collapsed;
            _sortHint.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            _search.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            _host.UpdateFooter();
            if (!downloads) return true;
            BuildDownloads();
            return false;
        }

        /// <summary>What the picked entry lists now, and the key of the tile the cursor is on (it stays on it).</summary>
        private (LibraryListing Listing, string? FocusKey) ListGrid()
        {
            string? focusKey = LibraryViewModel.TileKey(_grid.Current?.Tag);
            long t = FrameProbe.Stamp();
            var listing = _model.List();
            FrameProbe.AddWorkSince("lib:list", t);
            return (listing, focusKey);
        }

        /// <summary>The grid's tiles for <paramref name="listing"/>, the line above it, and X Sort and filter's words.</summary>
        private void BuildGrid(LibraryListing listing, string? focusKey)
        {
            var section = _model.Section ?? LibraryViewModel.Installed;
            string query = _model.Query;
            bool icons = listing.Shape == LibraryTileShape.Icon;
            // Cartridges and cases come wide and tall: the Emulated list uses square cells so both fit.
            bool cellsChanged = LayOutCells(icons ? GridCells.Icons
                : section == LibraryViewModel.Emulated && !SettingsStore.Data.HideEmulatedCartridges ? GridCells.Squares : GridCells.Covers);
            long t = FrameProbe.Stamp();
            var items = Items(section, listing, icons);
            FrameProbe.AddWorkSince("lib:items", t);
            // The titles may be new objects (a change to the library groups them again): the cursor stays on the same one by its key.
            object? focusTag = listing.Find(focusKey)?.Tag;
            int count = listing.Count;
            SetText(_count, section switch
            {
                LibraryViewModel.Hidden => (count == 1 ? L10n.Format("OneHidden", count) : L10n.Format("HiddenCount", count)) + L10n.Get("ShowInLibraryHint"),
                LibraryViewModel.Apps => L10n.Format(count == 1 ? "OneApp" : "AppCount", count),
                LibraryViewModel.Achievements => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + L10n.Get("Achievements"),
                LibraryViewModel.Emulated => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + L10n.Get("Emulated"),
                // A plugin's collection: its own order, with no store filter to name.
                _ when !_model.IsBuiltIn(section) && _model.Collection(section) != null =>
                    L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + Label(section),
                _ => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + (_model.StoreFilter is GameSource sf ? StoreName(sf) : L10n.Get("AllStores")),
            });
            string empty = query.Length > 0 ? L10n.Format("NoMatchesFor0", query) :
                section == LibraryViewModel.Apps ? L10n.Get("NoAppsYet") : section == LibraryViewModel.Hidden ? L10n.Get("NothingHidden") : L10n.Get("NoGamesHereYet");
            t = FrameProbe.Stamp();
            // The grid is given the tiles only when they aren't the ones it shows: giving it the same ones again would
            // make every tile anew for nothing. Its cursor is on the same tile either way (it was found by its key).
            if (cellsChanged || !GridShows(items, empty))
            {
                _grid.SetItems(items, empty, focusTag);
                _gridEmptyText = empty;
            }
            FrameProbe.AddWorkSince("lib:setitems", t);
            // X Sort and filter shows where X opens it.
            _sortHint.Visibility = _model.HasSort ? Visibility.Visible : Visibility.Collapsed;
            SetText(_sortText, SortName(_model.Sort) + (_model.StoreFilter is GameSource sfx && section != LibraryViewModel.Emulated ? "  ·  " + StoreName(sfx) : ""));
        }

        private static void SetText(TextBlock block, string text)
        {
            if (block.Text != text) block.Text = text;
        }

        /// <summary>What the grid was last given to say when it has no tiles.</summary>
        private string? _gridEmptyText;

        /// <summary>
        /// The grid shows exactly these tiles, the same objects in the same order (and, with none, the same words). With
        /// tiles, the words for none don't show, so they don't count.
        /// </summary>
        private bool GridShows(List<CoverItem> items, string empty)
        {
            var shown = _grid.Items;
            if (shown.Count != items.Count) return false;
            for (int i = 0; i < items.Count; i++)
                if (!ReferenceEquals(shown[i], items[i])) return false;
            return items.Count > 0 || empty == _gridEmptyText;
        }

        /// <summary>
        /// Lays the grid out in these cells, when it isn't already: six across for covers and icon tiles, five for squares.
        /// Returns whether it changed.
        /// </summary>
        private bool LayOutCells(GridCells cells)
        {
            if (cells == _cells) return false;
            _cells = cells;
            switch (cells)
            {
                case GridCells.Squares: _grid.SetAspectColumns(5, 1); break;
                case GridCells.Icons: _grid.SetColumns(6, Metrics.CoverGrid.TileMinWidth, Metrics.CoverGrid.IconTileHeight); break;
                default: _grid.SetColumns(6, Metrics.CoverGrid.TileMinWidth, 232); break;
            }
            return true;
        }

        // ── Tiles kept across builds ────────────────────────────────────
        //
        // A tile (CoverItem) shows what its title, game or achievement record is, in the way its section draws it. The
        // tiles made for a build are kept by what they show, so the next build (a move along the rail, a search, a sort)
        // hands the grid the same objects, and their art lookups are not made again. What a tile shows can only change
        // when the titles are grouped again (every library change, new owned games, an artwork change: they all regroup
        // LibraryFeed) or with the cartridges setting, so a change to either drops every kept tile. A tile whose art
        // lookup found nothing isn't kept, so the art is looked for again next time, as a new tile always did.

        private enum CoverKind { Hidden, Game, Achievement, Emulated, Entry, Extra }

        /// <summary>What a tile shows: drawn as an icon or not, in which way, for what, and an achievement tile's progress.</summary>
        private readonly record struct CoverKey(bool Icons, CoverKind Kind, object Tag, int Unlocked, int Total);

        private const int MaxKeptItems = 4096;
        private readonly Dictionary<CoverKey, CoverItem> _keptItems = new();
        private List<LibraryEntry>? _keptItemsEntries;
        private bool _keptItemsCartridges;

        /// <summary>The grid's tiles for a listing, kept ones where they show the same thing.</summary>
        private List<CoverItem> Items(string section, LibraryListing listing, bool icons)
        {
            FollowKeptItems();
            var items = new List<CoverItem>(listing.Tiles.Count);
            var used = new HashSet<CoverItem>(listing.Tiles.Count);
            foreach (var tile in listing.Tiles)
            {
                var item = KeptItem(section, tile, icons);
                // A tile listed twice gets an object of its own the second time: the grid finds a tapped tile by its object.
                if (!used.Add(item))
                {
                    item = icons ? IconItem(section, tile) : Cover(section, tile);
                    used.Add(item);
                }
                items.Add(item);
            }
            return items;
        }

        /// <summary>The kept tiles go when the titles are grouped again or the cartridges setting changes (see above), or past a few thousand.</summary>
        private void FollowKeptItems()
        {
            var entries = _feed.Entries;
            bool cartridges = !SettingsStore.Data.HideEmulatedCartridges;
            if (!ReferenceEquals(entries, _keptItemsEntries) || cartridges != _keptItemsCartridges || _keptItems.Count > MaxKeptItems)
            {
                _keptItems.Clear();
                _keptItemsEntries = entries;
                _keptItemsCartridges = cartridges;
            }
        }

        /// <summary>The kept tile for <paramref name="tile"/>, made and kept when there is none that can be shown again.</summary>
        private CoverItem KeptItem(string section, LibraryTile tile, bool icons)
        {
            var key = KeyOf(section, tile, icons);
            if (!_keptItems.TryGetValue(key, out var item) || !Keepable(item))
            {
                item = icons ? IconItem(section, tile) : Cover(section, tile);
                _keptItems[key] = item;
            }
            return item;
        }

        /// <summary>
        /// Makes and keeps a listing's tiles from <paramref name="from"/> on, for about <paramref name="budgetMs"/>, so that
        /// <see cref="Items"/> finds them kept; returns where it stopped (the listing's length when it got through).
        /// </summary>
        private int KeepItems(string section, LibraryListing listing, bool icons, int from, double budgetMs)
        {
            FollowKeptItems();
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            int at = from;
            while (at < listing.Tiles.Count)
            {
                KeptItem(section, listing.Tiles[at++], icons);
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budgetMs) break;
            }
            return at;
        }

        /// <summary>A kept tile can be shown again unless its art was looked for and not found (then it's looked for again).</summary>
        private static bool Keepable(CoverItem item) => item.Artwork == null || !item.ArtSettled || item.ArtPath != null;

        /// <summary>The key a tile is kept by: the same as <see cref="Cover"/>'s cases, with what each one's tile shows.</summary>
        private static CoverKey KeyOf(string section, LibraryTile tile, bool icons) => tile.Tag switch
        {
            Game g when section == LibraryViewModel.Hidden => new(icons, CoverKind.Hidden, g, 0, 0),
            Game g => new(icons, CoverKind.Game, g, 0, 0),
            AchievementTile a => new(icons, CoverKind.Achievement, a.Game, tile.Achievements?.Unlocked ?? -1, tile.Achievements?.Total ?? -1),
            LibraryEntry e when section == LibraryViewModel.Emulated => new(icons, CoverKind.Emulated, e, 0, 0),
            LibraryEntry e => new(icons, CoverKind.Entry, e, 0, 0),
            _ => new(icons, CoverKind.Extra, tile.Tag, 0, 0),
        };

        // An icon tile's art is decoded at twice the icon's size, for a sharp picture on a dense screen.
        private static int IconPixels => (int)Math.Ceiling(Metrics.CoverGrid.IconSize * 2);

        /// <summary>
        /// A tile of a collection drawn as icons (Apps): what its cover would be (its name, what it opens, an extra's glyph),
        /// drawn as an icon with the name under it. A game or app shows its own icon (ArtKind.Icon), with the app mark in
        /// its place until it is there (and for good where there is none: a game has no bare icon).
        /// </summary>
        private CoverItem IconItem(string section, LibraryTile tile)
        {
            var cover = Cover(section, tile);
            var game = tile.Tag switch { Game g => g, LibraryEntry e => e.Primary, AchievementTile a => a.Game, _ => null };
            return new CoverItem
            {
                Shape = CoverTileShape.Icon, Title = cover.Title, Tag = cover.Tag, Opacity = cover.Opacity,
                Icon = cover.Icon.Length > 0 ? cover.Icon : "\uECAA" /* AppIconDefault */, DecodeWidth = IconPixels,
                Artwork = game != null ? () => LibraryFeed.IconArtAsync(game) : null,
            };
        }

        /// <summary>A tile of the grid: a game or app (hidden ones dimmed), a title with its stores, a game's achievements, or an extra.</summary>
        private CoverItem Cover(string section, LibraryTile tile) => tile.Tag switch
        {
            Game g when section == LibraryViewModel.Hidden => new CoverItem
            {
                Title = g.Name, Tag = g, Badge = L10n.Get("Hidden"), Opacity = 0.7, Cartridge = LibraryFeed.CartridgeFor(g), Artwork = () => LibraryFeed.TileArtAsync(g),
            },
            Game g => new CoverItem { Title = g.Name, Tag = g, Artwork = () => LibraryFeed.CoverArtAsync(g) },
            AchievementTile a => new CoverItem
            {
                Title = a.Game.Name, Tag = a,
                Badge = tile.Achievements is not { } s ? "" : s.Total > 0 ? L10n.Format("AchievementsCount", s.Unlocked, s.Total) : L10n.Format("Unlocked0", s.Unlocked),
                Artwork = () => LibraryFeed.CoverArtAsync(a.Game),
            },
            LibraryEntry e when section == LibraryViewModel.Emulated => new CoverItem
            {
                Title = e.Name, Tag = e, Cartridge = LibraryFeed.CartridgeFor(e.Primary), DecodeWidth = 360, Artwork = () => LibraryFeed.TileArtAsync(e.Primary!),
            },
            LibraryEntry e => new CoverItem
            {
                Title = e.Name, Tag = e, Opacity = e.Installed ? 1 : 0.45, Badge = e.Installed ? "" : L10n.Get("NotInstalled"),
                StoreIcons = e.Sources.Where(LibraryFeed.StoreIconUrls.ContainsKey).Select(MakeStoreIcon).ToList(),
                Artwork = e.Primary is Game game ? () => LibraryFeed.CoverArtAsync(game) : e.Owned.FirstOrDefault() is StoreItem owned
                    ? () => ArtworkService.StoreArtAsync(owned.CoverUrl, e.MatchName, ArtKind.Cover, $"store_{owned.Source}_{owned.Id}_cover") : null,
            },
            LibraryViewModel.RecentUnlocksTag => new CoverItem { Title = L10n.Get("RecentUnlocks"), Icon = "", Tag = tile.Tag },
            LibraryViewModel.AddAppTag => new CoverItem { Title = L10n.Get("AddAnApp"), Icon = "", Tag = tile.Tag },
            LibraryViewModel.AddEmulatedTag => new CoverItem { Title = L10n.Get("AddEmulatedGames"), Icon = "", Tag = tile.Tag },
            _ => new CoverItem { Title = L10n.Get("AddAGame"), Icon = "", Tag = tile.Tag },
        };

        private StoreIcon MakeStoreIcon(GameSource source)
        {
            if (_storeIcons.TryGetValue(source, out var cached)) return cached;
            var icon = new StoreIcon();
            if (LibraryFeed.StoreIconUrls.TryGetValue(source, out var url))
                _ = ArtworkService.GetUrlAsync(url, $"storeicon_{source}").ContinueWith(t => _view.DispatcherQueue.TryEnqueue(() =>
                {
                    if (t.Result != null) icon.Image = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 32 };
                }), TaskScheduler.Default);
            return _storeIcons[source] = icon;
        }

        private static string StoreName(GameSource s) => UnifiedStore.StoreName(s);

        // The rail lays out with these on every move. Kept while the games are the same list (LibraryService hands out the
        // same one until the library changes) and nothing new was recorded (PlayStats.Changed), and for a few seconds at
        // most: the record can also take in old unlocks quietly, and whose accounts count can change with a sign-in.
        private const long AchievementRecheckMs = 10_000;
        private sealed record KeptAchievements(IReadOnlyList<Game> Games, long Plays, long At, List<(Game Game, AchievementGameSummary Summary)> Shown);
        private KeptAchievements? _keptAchievements;

        /// <summary>The record's games that are in the library (for their art and their achievement list), the latest first.</summary>
        private List<(Game Game, AchievementGameSummary Summary)> AchievementGamesInLibrary()
        {
            var games = LibraryService.Games;
            long plays = System.Threading.Interlocked.Read(ref _playVersion), now = Environment.TickCount64;
            if (_keptAchievements is { } kept && ReferenceEquals(kept.Games, games) && kept.Plays == plays && now - kept.At < AchievementRecheckMs)
                return kept.Shown;
            var shown = AchievementGamesIn(games);
            _keptAchievements = new KeptAchievements(games, plays, now, shown);
            return shown;
        }

        /// <summary>
        /// The record's games among <paramref name="games"/>, the latest first. Touches no view and nothing of this page
        /// but what it is given: the warm-up runs it off the UI thread (the record and the lists of games lock themselves;
        /// the accounts it looks for read a few files).
        /// </summary>
        private static List<(Game Game, AchievementGameSummary Summary)> AchievementGamesIn(IReadOnlyList<Game> games)
        {
            var byKey = new Dictionary<string, Game>();
            foreach (var g in games)
                if (PlayStats.AchievementKey(g) is string key) byKey.TryAdd(key, g);
            var shown = new List<(Game, AchievementGameSummary)>();
            var seen = new HashSet<string>();
            foreach (var s in PlayStats.AchievementGames())
                if (byKey.TryGetValue(s.GameKey, out var g) && seen.Add(s.GameKey)) shown.Add((g, s));
            return shown;
        }

        // ── Sort and filter ─────────────────────────────────────────────

        private static string SortName(LibrarySort mode) => mode switch
        {
            LibrarySort.Alphabetical => L10n.Get("AZ"),
            LibrarySort.MostPlayed => L10n.Get("MostPlayed"),
            _ => L10n.Get("RecentlyPlayed"),
        };

        /// <summary>
        /// X in the Library: how the games are sorted and which store they're from. A applies a choice straight away
        /// (the list updates behind the panel); B closes it.
        /// </summary>
        private void OpenSortAndFilter()
        {
            var panel = new PadPanel(PanelSide.Right, L10n.Get("Library"), L10n.Get("SortAndFilter"));
            void Fill(int focus)
            {
                var rows = new List<PadRow> { PadRow.Section(L10n.Get("SortBy")) };
                foreach (var mode in LibraryViewModel.Sorts)
                    rows.Add(new PadRow
                    {
                        Label = SortName(mode), Glyph = _model.Sort == mode ? "" : "",
                        Detail = mode == LibrarySort.MostPlayed ? L10n.Get("ByTimePlayedFromYourLaunchersAndScarlett") : null,
                        Invoke = () => { int at = panel.List.Index; _model.Run(LibraryViewModel.SortBy, mode); Build(); _host.UpdateFooter(); Fill(at); },
                    });
                rows.Add(PadRow.Section(L10n.Get("Store")));
                foreach (var store in _model.Stores())
                    rows.Add(new PadRow
                    {
                        Label = store is GameSource s ? StoreName(s) : L10n.Get("AllStores"), Glyph = _model.StoreFilter == store ? "" : "",
                        Invoke = () => { int at = panel.List.Index; _model.Run(LibraryViewModel.FilterStore, store); Build(); _host.UpdateFooter(); Fill(at); },
                    });
                panel.List.SetRows(rows, focus);
            }
            Fill(1 + Array.IndexOf(LibraryViewModel.Sorts, _model.Sort));
            panel.SetHints(("A", L10n.Get("Choose")), ("B", L10n.Get("Done")));
            _host.OpenPanel(panel);
        }

        // ── Search: the bar filters the list as you type ────────────────

        public bool SearchEditing => _search.IsEditing;

        public void BeginTyping() => _search.Begin();

        // The grid follows every keystroke: there's nothing left to search for.
        public void SubmitSearch() { }

        // ── Downloads ───────────────────────────────────────────────────

        private int _dlRow;   // -1 = "Pause all / Cancel all" bar, 0.. = downloads
        private int _dlCol;   // 0 = pause/resume, 1 = cancel
        private readonly List<(DownloadJob Job, Border Frame, TextBlock Status, ProgressBar Bar, Border Pause, TextBlock PauseText, FontIcon PauseIcon, Border Cancel, Border FreeSpace)> _dlRows = new();
        private Border? _pauseAll, _cancelAll;
        private TextBlock? _pauseAllText;

        /// <summary>A download that failed for lack of disk space: Y (and a button on its row) opens Settings → Storage.</summary>
        private static bool NeedsSpace(DownloadJob job) => job.State == DownloadState.Failed && job.Failure == DownloadFailure.DiskSpace;

        private static Border ActionButton(string glyph, string label, out TextBlock text, out FontIcon icon, Action tapped)
        {
            icon = new FontIcon { Glyph = glyph, FontSize = TypeRamp.Body };
            text = new TextBlock { Text = label, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var b = new Border
            {
                Height = 40, Padding = new Thickness(14, 0, 16, 0), CornerRadius = Shape.PillCorner(40),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                BorderThickness = Shape.FocusRingThickness, BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { icon, text } },
            };
            b.Tapped += (_, e) => { e.Handled = true; tapped(); };
            return b;
        }

        /// <summary>"Pause all / Cancel all" on top, the active download as a large card, then the queue.</summary>
        private void BuildDownloads()
        {
            var jobs = DownloadManager.Jobs
                .OrderBy(j => j.State is DownloadState.Downloading or DownloadState.Installing or DownloadState.Starting ? 0 : 1)
                .ToList();
            _dlRow = Math.Clamp(_dlRow, -1, jobs.Count - 1);
            _downloadsList.Children.Clear();
            _dlRows.Clear();
            int active = jobs.Count(j => j.Active);
            _count.Text = jobs.Count == 0 ? "" : L10n.Format(active == 1 ? "OneDownload" : "DownloadCount", active);

            _pauseAll = ActionButton("", L10n.Get("PauseAll"), out _pauseAllText, out _, () => { _dlRow = -1; _dlCol = 0; DownloadInput(PadButton.A); });
            _cancelAll = ActionButton("", L10n.Get("CancelAll"), out _, out _, () => { _dlRow = -1; _dlCol = 1; DownloadInput(PadButton.A); });
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6), Children = { _pauseAll, _cancelAll } };
            _downloadsList.Children.Add(bar);

            if (jobs.Count == 0)
            {
                bar.Opacity = 0.4;
                _downloadsList.Children.Add(new TextBlock
                {
                    Text = L10n.Get("NothingDownloadingPickGameGamePass"),
                    FontSize = TypeRamp.Subtitle, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, 30, 0, 0),
                });
                UpdateDownloadRows();
                return;
            }

            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                bool big = i == 0;
                if (i == 1) _downloadsList.Children.Add(new TextBlock { Text = L10n.Get("UpNext"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Opacity = 0.6, Margin = new Thickness(4, 12, 0, 0) });

                var art = new Image { Stretch = Stretch.UniformToFill };
                var artBox = new Grid
                {
                    Width = big ? 320 : 128, Height = big ? 180 : 72, CornerRadius = Shape.CornerMedium,
                    Background = new SolidColorBrush(Palette.ArtPlaceholder), Children = { art },
                };
                var url = job.Item.HeroUrl ?? job.Item.CoverUrl;
                if (url != null)
                    _ = ArtworkService.GetUrlAsync(url, $"store_{job.Source}_{job.Item.Id}_{(job.Item.HeroUrl != null ? "hero" : "cover")}")
                        .ContinueWith(t => _view.DispatcherQueue.TryEnqueue(() => { if (t.Result != null) art.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = big ? 640 : 256 }; }), TaskScheduler.Default);

                var status = new TextBlock { FontSize = big ? TypeRamp.BodyLarge : TypeRamp.BodySmall, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis };
                var progress = new ProgressBar { Height = big ? 6 : 4, Minimum = 0, Maximum = 1, Foreground = new SolidColorBrush(Palette.OverlayLight), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)) };
                var info = new StackPanel { Spacing = big ? 10 : 6, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = job.Item.Source == GameSource.Xbox ? "Xbox" : job.Item.Source.ToString(), FontSize = TypeRamp.Label, Opacity = 0.6 });
                info.Children.Add(new TextBlock { Text = job.Title, FontSize = big ? TypeRamp.TitleLarge : TypeRamp.Subtitle, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(status);
                info.Children.Add(progress);

                int row = i;
                var pause = ActionButton("", L10n.Get("Pause"), out var pauseText, out var pauseIcon, () => { _dlRow = row; _dlCol = 0; DownloadInput(PadButton.A); });
                var cancel = ActionButton("", L10n.Get("Cancel"), out _, out _, () => { _dlRow = row; _dlCol = 1; DownloadInput(PadButton.A); });
                // Touch only: on the controller it is Y, so it stays out of the ←/→ columns.
                var freeSpace = ActionButton("", L10n.Get("FreeUpSpace"), out _, out _, _host.OpenStorageToFreeSpace);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { pause, cancel, freeSpace } };

                var grid = new Grid { ColumnSpacing = 20, Padding = new Thickness(10) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(artBox);
                Grid.SetColumn(info, 1);
                grid.Children.Add(info);
                Grid.SetColumn(buttons, 2);
                grid.Children.Add(buttons);

                var frame = new Border
                {
                    Child = grid, CornerRadius = Shape.CornerXL, BorderThickness = Shape.FocusRingThickness,
                    Background = new SolidColorBrush(big ? Palette.LightAt(Theming.Opacity.Hairline) : Palette.LightAt(0x0D)),
                };
                _downloadsList.Children.Add(frame);
                _dlRows.Add((job, frame, status, progress, pause, pauseText, pauseIcon, cancel, freeSpace));
            }
            UpdateDownloadRows();
        }

        /// <summary>Refresh progress, button labels and focus rings in place (called on every download update).</summary>
        private void UpdateDownloadRows()
        {
            bool content = _host.HasFocus(this) && InDownloads;
            bool anyRunning = _dlRows.Any(r => r.Job.State is DownloadState.Downloading or DownloadState.Starting or DownloadState.Queued);
            if (_pauseAllText != null) _pauseAllText.Text = anyRunning || _dlRows.Count == 0 ? L10n.Get("PauseAll") : L10n.Get("ResumeAll");
            if (_pauseAll != null) _pauseAll.BorderBrush = content && _dlRow == -1 && _dlCol == 0 ? Palette.FocusRingBrush : NoRing;
            if (_cancelAll != null) _cancelAll.BorderBrush = content && _dlRow == -1 && _dlCol == 1 ? Palette.FocusRingBrush : NoRing;

            for (int i = 0; i < _dlRows.Count; i++)
            {
                var (job, frame, status, bar, pause, pauseText, pauseIcon, cancel, freeSpace) = _dlRows[i];
                var text = job.Status;
                if (job.State == DownloadState.Downloading && job.Remaining is TimeSpan left) text += " · " + DownloadJob.Eta(left);
                status.Text = text;
                bar.Value = job.Progress;
                bar.IsIndeterminate = job.State is DownloadState.Starting or DownloadState.Installing;
                bar.Opacity = job.State == DownloadState.Queued ? 0.4 : 1;

                bool paused = job.State == DownloadState.Paused, failed = job.State == DownloadState.Failed, queued = !job.Started && job.State == DownloadState.Queued;
                pauseText.Text = failed ? L10n.Get("Retry") : queued ? L10n.Get("DownloadNow") : paused ? L10n.Get("Resume") : L10n.Get("Pause");
                pauseIcon.Glyph = failed ? "" : queued ? "" : paused ? "" : "";
                pause.Opacity = job.CanPause || failed || paused || queued ? 1 : 0.35;
                freeSpace.Visibility = NeedsSpace(job) ? Visibility.Visible : Visibility.Collapsed;

                frame.BorderBrush = content && i == _dlRow ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)) : NoRing;
                pause.BorderBrush = content && i == _dlRow && _dlCol == 0 ? Palette.FocusRingBrush : NoRing;
                cancel.BorderBrush = content && i == _dlRow && _dlCol == 1 ? Palette.FocusRingBrush : NoRing;
            }
            if (_dlRow >= 0 && _dlRow < _dlRows.Count)
                _dlRows[_dlRow].Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
            // Y's hint follows the focused job (Free up space for one that ran out of room).
            if (_host.IsShowing(this)) _host.UpdateFooter();
        }

        private DownloadJob? FocusedJob => _dlRow >= 0 && _dlRow < _dlRows.Count ? _dlRows[_dlRow].Job : null;

        /// <summary>Returns false when focus should leave the list (left edge / top).</summary>
        private bool DownloadInput(PadButton b)
        {
            var job = FocusedJob;
            // A theme preview starts, pauses, cancels, clears and reorders no download (docs/theme-packages.md, section 4);
            // Y on one that ran out of room still opens Storage.
            bool changes = b == PadButton.A && (_dlRow == -1 || job != null) || b == PadButton.X && job != null
                || b == PadButton.Y && job != null && !NeedsSpace(job) && !job.Started;
            if (changes && ThemePreview.Holds(PreviewGate.Install)) return true;
            switch (b)
            {
                case PadButton.Up when _dlRow > -1: _dlRow--; break;
                case PadButton.Up: return false;
                case PadButton.Down when _dlRow < _dlRows.Count - 1: _dlRow++; break;
                case PadButton.Left when _dlCol > 0: _dlCol--; break;
                case PadButton.Left: return false;
                case PadButton.Right when _dlCol < 1: _dlCol++; break;
                case PadButton.A when _dlRow == -1:
                    if (_dlCol == 0)
                    {
                        bool anyRunning = DownloadManager.Jobs.Any(j => j.State is DownloadState.Downloading or DownloadState.Starting);
                        foreach (var j in DownloadManager.Jobs.ToList())
                            if (anyRunning) DownloadManager.Pause(j); else DownloadManager.Resume(j);
                    }
                    else if (DownloadManager.Jobs.Any(j => j.Active))
                        _host.Confirm(PanelSide.Right, L10n.Get("CancelAllDownloads"), L10n.Get("CancelAll"), () => { foreach (var j in DownloadManager.Jobs.ToList()) DownloadManager.Cancel(j); });
                    return true;
                case PadButton.A when job != null && _dlCol == 0:
                    if (!job.Started && job.State == DownloadState.Queued) DownloadManager.StartNow(job);
                    else if (job.State == DownloadState.Paused) DownloadManager.Resume(job);
                    else if (job.State == DownloadState.Failed) DownloadManager.Retry(job);
                    else if (job.CanPause) DownloadManager.Pause(job);
                    else _host.ShowToast(L10n.Get("SteamDownloadsCanTBePausedFromScarlettYet"));
                    return true;
                case PadButton.A or PadButton.X when job != null:
                    if (!job.Active) DownloadManager.Remove(job);
                    else _host.Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", job.Title), L10n.Get("CancelDownload"), () => DownloadManager.Cancel(job));
                    return true;
                // Before "move up": a job that failed for space may never have started.
                case PadButton.Y when job != null && NeedsSpace(job): _host.OpenStorageToFreeSpace(); return true;
                case PadButton.Y when job != null && !job.Started: DownloadManager.MoveToFront(job); return true;
                default: return true;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdateDownloadRows();
            return true;
        }
    }
}
