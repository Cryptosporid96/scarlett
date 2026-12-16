using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Windows.Foundation;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Home's elements in ShellPage.xaml. The hero's art (<see cref="HeroHost"/>, <see cref="HeroA"/>, <see cref="HeroB"/>
    /// and <see cref="DockScrim"/>) is in the shell's backdrop, behind every tab; the rest is in <see cref="HomeView"/>.
    /// </summary>
    internal sealed class HomeParts
    {
        /// <summary>The shell's root: the hero is sized for the screen.</summary>
        public required FrameworkElement Root;
        public required Grid HomeView;
        public required Grid HeroHost;
        /// <summary>The two layers the art cross-fades between, each painted by an <see cref="ImageBrush"/>.</summary>
        public required Border HeroA, HeroB;
        public required UIElement DockScrim;
        /// <summary>
        /// The stack Home fits the hero's lines in: Scarlett Default's <c>hero</c> stack, drawn again with each layout
        /// (<see cref="HomeSurface.UseLayout"/>), or a stack out of the tree under a layout that has none for Home to fit.
        /// </summary>
        public required StackPanel HeroPanel;
        public required Border HeroSourcePill;
        public required TextBlock HeroSource;
        public required Grid HeroLogoBox;
        public required Image HeroLogo;
        public required TextBlock HeroTitle, HeroMeta, HeroFriendActivity;
        public required Border PlayButton;
        public required TextBlock PlayLabel;
        public required Border OptionsButton;
        /// <summary>The hero's Game preset button, after Options while the game's preset is on (HomeSurface.Preset.cs), and its power line.</summary>
        public required Border PresetButton;
        public required TextBlock PresetButtonText;
        public required StackPanel HeroStats;
        public required StackPanel QrDock;
        public required TextBlock QrDockInfo;
        public required ScrollViewer QrDockScroll;
        public required StackPanel QrDockList;
        public required UIElement QrDockFade;
        public required Grid QrStripRow;
        public required StackPanel QrStrip;
        public required TextBlock JumpLabel;
        public required Grid RowHost;
        public required RectangleGeometry RowClip;
        public required Canvas RowCanvas, RowLabels;
        public required Border RowRing;
        public required TextBlock EmptyText;
    }

    /// <summary>
    /// The Home tab: the hero (the focused game's art, name, state and buttons), the row of the games played last with its
    /// compositor motion, and Quick Resume at the start of the row, in a strip above it or in a panel beside the hero. The view
    /// for <see cref="HomeViewModel"/>; the games in Quick Resume and their state come from <see cref="HomeFeed"/>. The
    /// shell keeps the cursor: on Home it can also be on the hero's buttons or the Quick Resume cards. The game page, the
    /// resume screen, ≡ Options and the panels are the shell's, reached through <see cref="IShellHost"/>.
    /// </summary>
    internal sealed partial class HomeSurface : ISurface, IOptionsSurface, IFocusSurface, ILayoutSurface
    {
        private static SolidColorBrush RingBrush => Palette.FocusRingBrush;
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        // Home row geometry (effective pixels) and animation speeds (exponential ease-out, per second)
        private static double FocusH => Metrics.HomeRow.FocusHeight;
        private static double WideTileH => Metrics.HomeRow.WideTileHeight;
        private static double TileSquare => Metrics.HomeRow.TileSquare;
        private static double PortraitTileH => Metrics.HomeRow.PortraitTileHeight;
        private static double TileGap => Metrics.HomeRow.TileGap;
        private static double RowLeft => Metrics.HomeRow.RowLeft;
        private static double RingPad => Metrics.HomeRow.RingPad;
        private const double RowBaseHeight = 232, GroupedRowExtraHeight = 26;
        private static double TileSpeed => Motion.TileSpeed;
        private static double RingSpeed => Motion.RingSpeed;
        private static double ScrollSpeed => Motion.ScrollSpeed;

        private readonly IShellHost _host;
        private readonly HomeFeed _feed;
        private readonly FriendsFeed _friends;
        private readonly HomeViewModel _model;
        private readonly HomeParts _ui;

        private bool _homePresenting;
        private bool _homeDirty = true;
        private bool _tileAlignTop;

        private sealed class HomeTile
        {
            public required FrameworkElement Root;
            /// <summary>The tile's place and size in the row, which the compositor keeps.</summary>
            public required HomeRowMotion.Part Part;
            /// <summary>Null for the library tile.</summary>
            public Game? Game;
            /// <summary>How far the tile has grown: 0 at rest, 1 focused. The compositor eases it; this follows along.</summary>
            public HomeRowGlide Focus;
            /// <summary>
            /// The tile's picture, drawn and fitted to its bounds by the compositor. Null for a tile XAML lays out: a
            /// cartridge and the library tile, which XAML sizes as they grow.
            /// </summary>
            public HomeTileArt? Art;
            /// <summary>The art-coloured glow, enabled by default and adjustable by the active theme.</summary>
            public CardGlow? Glow;
            /// <summary>What holds the glow in the row, beneath every tile, so it never draws over the tile beside it.</summary>
            public Canvas? GlowHost;
            /// <summary>
            /// What a game's tile shows until its art is in: the placeholder colour and the game's name. XAML sizes it,
            /// and only while it shows; null once the art covers it.
            /// </summary>
            public Grid? Plain;
            public double DrawnWidth = double.NaN, DrawnHeight = double.NaN;
            public readonly List<HomeArtSurfaces.Lease> Leases = new();
            /// <summary>The row was built again without this tile: art still on its way is dropped.</summary>
            public bool Closed;
            /// <summary>Wide artwork that fades in as a square or portrait tile grows.</summary>
            public ContainerVisual? Wide;
            /// <summary>
            /// Set for an emulated game shown as its cartridge or case: the tile is that drawing alone, sized by its own
            /// shape. It grows when focused and keeps its art.
            /// </summary>
            public CartridgeTemplate? Cartridge;
            /// <summary>The cartridge's focus ring, which follows its outline.</summary>
            public CartridgeRing? Ring;
            /// <summary>The Quick Resume status pill, constrained to the compact tile's inset bounds.</summary>
            public Border? Badge;
            public (double Width, double Height) Compact, Expanded;
        }
        private readonly List<HomeTile> _tiles = new();
        private HomeTheme _homeTheme = HomeTheme.All[0];
        private double _scrollTarget, _rowMaxScroll;
        /// <summary>Where the row has scrolled to. The compositor eases it; this follows along.</summary>
        private HomeRowGlide _scroll;
        private readonly RectangleGeometry _rowLabelsClip = new();
        private (double Width, double Height) _compactTile, _expandedTile;
        private Rect _ringTo, _ringRest;
        private double _ringScroll;
        private bool _rowSnap = true, _sizingTiles, _rowWarmed;
        private HomeRowRing? _ring;
        private HomeRowMotion? _rowMotion;
        private (HomeRowMotion.Part? Last, HomeRowMotion.Part? First, double Width) _labelsAt;

        /// <summary>Where each group of the row after the first starts (a gap goes before it): Quick Resume's end, each plugin shelf's start.</summary>
        private int[] _groupStarts = Array.Empty<int>();

        /// <summary>
        /// With plugins' shelves in the row, each group's label and the tiles it spans, and how it was last bound to them
        /// (bound again only when that changes). Empty otherwise: Quick Resume's two labels go as they always have.
        /// </summary>
        private RowLabel[] _rowLabels = Array.Empty<RowLabel>();

        /// <summary>The labels of plugins' shelves over the row, made as needed and kept.</summary>
        private readonly List<TextBlock> _shelfLabels = new();

        /// <summary>A group's label in the row: its element, its first and last tile, and the binding last made.</summary>
        private sealed class RowLabel
        {
            public required FrameworkElement Element;
            public required int First, Last;
            public (HomeRowMotion.Part? First, HomeRowMotion.Part? Last, double Width, int How) Bound;
        }

        /// <summary>Plugins: their shelves join the row, and Home asks them for fresh lists when it comes on screen.</summary>
        private readonly Plugins.PluginHost _plugins;
        /// <summary>Screen pixels per effective pixel: tiles the compositor draws are sized to whole pixels, as XAML sizes its own.</summary>
        private double _scale = 1;
        private bool _heroOnA;
        private SolidColorBrush? _playBrush;
        private string? _heroPath;
        private string? _heroKey;
        private int _heroRequest;

        // Home's Quick Resume strip (design B): small cards above "Jump back in" for the game running in the background and
        // the suspended ones. Also the game-state-aware main button: Return to game (running), Resume (suspended) or Play
        // (closed).
        private readonly List<(Game Game, Border Card)> _qrCards = new();
        // Gameplay clips on Home's cards: the thumbnail shows the clip's first frame, and plays it when highlighted.
        private readonly Dictionary<Border, (Border Thumb, ImageBrush Brush, ClipSheet Sheet)> _qrClips = new();
        private SheetPlayer? _qrClipPlayer;
        private readonly List<GameRunState> _qrStates = new();
        private string? _qrMembers;

        // The cursor's regions on Home, from the layout drawn now (Scarlett Default's or a development theme's).
        /// <summary>The layout drawn now, whichever it is; null only when not even the last resort could be drawn.</summary>
        private RenderedLayout? _drawn;
        /// <summary>Which of its regions are the games, the hero's buttons and Quick Resume's cards.</summary>
        private HomeRegions _regions = new(HomeLayout.LastResort());

        // Home drawn from a layout other than Scarlett Default's (a development theme, docs/layout-renderer.md "The proof").
        // All null or false under Scarlett Default.
        /// <summary>The layout drawn now when it isn't Scarlett Default's; null under Scarlett Default.</summary>
        private RenderedLayout? _layout;
        /// <summary>Its main region: the list of games (with <see cref="_layout"/>).</summary>
        private RenderedRegion? _main;
        /// <summary>The layout leaves the row out: the row's code builds no tiles, and the panel fits its place in the layout.</summary>
        private bool _rowAway;
        private bool _dockSizeHooked;

        public HomeSurface(IShellHost host, HomeFeed feed, FriendsFeed friends, ContributionRegistry registry, HomeParts ui, Plugins.PluginHost plugins)
        {
            _host = host;
            _plugins = plugins;
            _feed = feed;
            _friends = friends;
            _ui = ui;
            // Home's own shelves (home.shelf); the model and the strip ask the registry which of them show. Plugins' shelves are
            // on the same point (the session's registry keeps them across a rebuild); the row follows when they change.
            HomeShelves.Register(registry);
            host.Lifetime.On(() => plugins.ShelvesChanged += Build, () => plugins.ShelvesChanged -= Build, "PluginHost.ShelvesChanged");
            _model = new HomeViewModel(HomeFeed.QuickResumeGames, () => LibraryService.Recent, () => SettingsStore.Data.RecentCount,
                () => HomeFeed.Placement, registry, g => _ = PlayByStateAsync(g), CloseGameWithWarning, SuspendFromHome, host.OpenLibrary);

            // Set here rather than with x:Bind in XAML: x:Bind applies at Loading and would undo the running game's
            // green that UpdatePlayButton may already have set by then.
            PlayButton.Background = PrimaryBrush();
            HeroLogo.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            HeroTitle.OpacityTransition = new ScalarTransition { Duration = Motion.Fast };
            HeroA.OpacityTransition = new ScalarTransition { Duration = Motion.Slow };
            HeroB.OpacityTransition = new ScalarTransition { Duration = Motion.Slow };
            RowLabels.Clip = _rowLabelsClip;
            UpdateRowClip(RowHost.ActualWidth, RowHost.ActualHeight);

            // The friends feed outlives the page (ShellSession): the subscription goes with the page's lifetime.
            Action friendsChanged = () => { if (_host.IsShowing(this)) UpdateHeroMeta(); };
            host.Lifetime.On(() => friends.Changed += friendsChanged, () => friends.Changed -= friendsChanged, "FriendsFeed.Changed");
            Root.SizeChanged += (_, _) =>
            {
                FitHero();
                if (QrDock.Visibility == Visibility.Visible) FitDock();
            };
            // The art spans Home's backdrop, which a theme can make narrower than the window (Blades puts it beside the blades).
            if (HeroHost.Parent is FrameworkElement backdrop) backdrop.SizeChanged += (_, _) => FitHero();
            // The framed card (Blades) stays clear of Quick Resume's strip, by where the strip is once it is laid out.
            QrStripRow.SizeChanged += (_, _) => { if (_framedArt) FitHero(); };
            // And when the strip moves without changing size (what is under it got taller or shorter).
            QrStripRow.EffectiveViewportChanged += (_, _) => RefitIfStripMoved();
            RowHost.SizeChanged += (_, e) =>
            {
                UpdateRowClip(e.NewSize.Width, e.NewSize.Height);
                _rowSnap = true;
                LayoutHomeRow();
            };
            RowHost.Tapped += RowHost_Tapped;
            RowHost.ManipulationStarted += RowHost_ManipulationStarted;
            RowHost.ManipulationDelta += RowHost_ManipulationDelta;
            PlayButton.Tapped += (_, _) => HomeInput(PadButton.A);
            PresetButton.Tapped += (_, _) => OpenHeroPreset();
            // A game's preset changed (≡ Options, the game page, Command Center, Settings): the hero's line and button follow.
            Action presetsChanged = () => { if (_host.IsShowing(this)) UpdateHeroMeta(); };
            host.Lifetime.On(() => GamePresets.Changed += presetsChanged, () => GamePresets.Changed -= presetsChanged, "GamePresets.Changed (Home)");
            host.Lifetime.On(() => Palette.Changed += OnColorsChanged, () => Palette.Changed -= OnColorsChanged, "Palette.Changed");
            host.Lifetime.Add(HostEvents.Bus.Subscribe<SettingChanged>(e => OnSettingChanged(e.Setting)), "setting.changed");
            host.Lifetime.Add(HostEvents.Bus.Subscribe<ArtworkCleared>(_ => ForgetHeroArt()), "artwork.cleared");
            // The row's per-frame sizing stops itself once Home isn't shown; a torn-down Home stops it at once.
            host.Lifetime.Defer(StopHomeRowMotion, "CompositionTarget.Rendering (Home's row)");
        }

        /// <summary>
        /// A setting Home shows was changed in Settings (setting.changed): the part of Home it changes is drawn again. The
        /// shell lays everything out again after this where a setting changes what Home lists (ShellPage.Settings.cs).
        /// </summary>
        private void OnSettingChanged(string setting)
        {
            switch (setting)
            {
                case nameof(ScarlettSettingsData.HideHomeGameLogos):
                    ForgetHero();
                    BuildRecentRow();
                    break;
                case nameof(ScarlettSettingsData.MinimalHomeUi):
                    UpdateJumpLabel();
                    UpdateHero();
                    break;
                case nameof(ScarlettSettingsData.HidePlayStats):
                    ForgetHero();
                    UpdateHeroMeta();
                    break;
                // The hero's line shows the normal power: its limits, ways and Dynamic's targets.
                case nameof(ScarlettSettingsData.DefaultWattsBattery):
                case nameof(ScarlettSettingsData.DefaultWattsPlugged):
                case nameof(ScarlettSettingsData.DefaultPowerWayBattery):
                case nameof(ScarlettSettingsData.DefaultPowerWayPlugged):
                case nameof(ScarlettSettingsData.DefaultDynamicFpsBattery):
                case nameof(ScarlettSettingsData.DefaultDynamicFpsPlugged):
                // A device's own power levels: a default set to one of them follows its watts.
                case nameof(ScarlettSettingsData.PowerLevelPreset):
                case nameof(ScarlettSettingsData.PowerLevelWatts):
                    UpdateHeroMeta();
                    break;
                case nameof(ScarlettSettingsData.HomeQuickResume):
                case nameof(ScarlettSettingsData.QuickResumeClipsWhere):
                    RebuildQuickResume();
                    break;
                case nameof(ScarlettSettingsData.QuickResumeFrameHero):
                    ForgetHero();
                    UpdateHero();
                    break;
            }
        }

        // ShellPage.xaml's elements, by their names there.
        private FrameworkElement Root => _ui.Root;
        private Grid HomeView => _ui.HomeView;
        private Grid HeroHost => _ui.HeroHost;
        private Border HeroA => _ui.HeroA;
        private Border HeroB => _ui.HeroB;
        private UIElement DockScrim => _ui.DockScrim;
        private StackPanel HeroPanel => _ui.HeroPanel;
        private Border HeroSourcePill => _ui.HeroSourcePill;
        private TextBlock HeroSource => _ui.HeroSource;
        private Grid HeroLogoBox => _ui.HeroLogoBox;
        private Image HeroLogo => _ui.HeroLogo;
        private TextBlock HeroTitle => _ui.HeroTitle;
        private TextBlock HeroMeta => _ui.HeroMeta;
        private TextBlock HeroFriendActivity => _ui.HeroFriendActivity;
        private Border PlayButton => _ui.PlayButton;
        private TextBlock PlayLabel => _ui.PlayLabel;
        private Border OptionsButton => _ui.OptionsButton;
        private StackPanel HeroStats => _ui.HeroStats;
        private StackPanel QrDock => _ui.QrDock;
        private TextBlock QrDockInfo => _ui.QrDockInfo;
        private ScrollViewer QrDockScroll => _ui.QrDockScroll;
        private StackPanel QrDockList => _ui.QrDockList;
        private UIElement QrDockFade => _ui.QrDockFade;
        private Grid QrStripRow => _ui.QrStripRow;
        private StackPanel QrStrip => _ui.QrStrip;
        private TextBlock JumpLabel => _ui.JumpLabel;
        private Grid RowHost => _ui.RowHost;
        private RectangleGeometry RowClip => _ui.RowClip;
        private Canvas RowCanvas => _ui.RowCanvas;
        private Canvas RowLabels => _ui.RowLabels;
        private Border RowRing => _ui.RowRing;
        private TextBlock EmptyText => _ui.EmptyText;
        private DispatcherQueue DispatcherQueue => _ui.HomeView.DispatcherQueue;

        public string Id => "home";
        public FrameworkElement View => HomeView;

        public string? FocusId => _model.Hero?.Key ?? HomeViewModel.LibraryTileId;

        public void Activate() { }

        public void Deactivate() { }

        public bool HandleInput(PadButton b)
        {
            if (_layout != null) return LayoutInput(b);
            int hero = HeroPlace;
            if (hero >= 0) return HeroInput(b, hero);
            if (StripHasCursor) return StripInput(b);
            HomeInput(b);
            return true;
        }

        /// <summary>Home's regions for the shell's one cursor, from the layout drawn now.</summary>
        public FocusGraph Focus { get; private set; } = null!;

        /// <summary>The layout drawn now when it isn't Scarlett Default's: its buttons and lists run what they bind to A, X, Y and ≡ through the shell.</summary>
        public RenderedLayout? Drawn => _layout;

        /// <summary>The region is Quick Resume's strip or panel (the shell tells Home when the cursor goes there).</summary>
        public bool IsQuickResume(string? region) => _regions.IsQuickResume(region);

        /// <summary>Which of the hero's buttons has the cursor (Play 0, Options 1, Game preset 2), or -1 when it isn't on them.</summary>
        private int HeroPlace
        {
            get
            {
                var (region, place) = _host.Cursor(this);
                return region != null && region == _regions.Buttons ? place : -1;
            }
        }

        /// <summary>The cursor is on Quick Resume's cards (the strip or the panel).</summary>
        private bool StripHasCursor => _regions.IsQuickResume(_host.Cursor(this).Region);

        /// <summary>The region the cards are in now: the panel or the strip, by Home's setting.</summary>
        private string? CardsRegion => DockLayout ? _regions.Dock : _regions.Strip;

        /// <summary>
        /// Takes its regions from the layout drawn now: which are the games, the buttons and the cards, and the graph the
        /// shell's cursor moves on. A region shows while its element and everything around it does; a move's <c>when</c>
        /// reads Home's feeds; the buttons have a place each (Play, Options on a game, Game preset while it shows); a
        /// region's place on screen is its
        /// element's, asked only when a layout that says "spatial" makes a move a region doesn't name.
        /// </summary>
        internal void UseRegions(RenderedLayout? drawn)
        {
            _drawn = drawn;
            var plan = drawn?.Plan ?? HomeLayout.LastResort();
            _regions = new HomeRegions(plan);
            Focus = FocusGraph.FromPlan(plan, start: _regions.Main,
                showing: id => _drawn?.Region(id) is not { } region || region.IsShowing,
                holds: when => when.Feed != null && LayoutValues.Shows(when.Is, when.Not, _model.Read(when.Feed)),
                places: id => id == _regions.Buttons ? HeroButtonCount : 1,
                bounds: id => _drawn?.Region(id) is { } region ? LayoutBounds.Of(region.Element) : null);
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            Game? game;
            if (StripHasCursor)
            {
                hints.Add(("A", PlayLabel.Text));
                game = _model.QuickResumeIndex < _model.QuickResume.Count ? _model.QuickResume[_model.QuickResumeIndex] : null;
            }
            else
            {
                hints.Add(("A", HeroPlace == 2 ? L10n.Get("GamePreset") : _model.OnGame ? PlayLabel.Text : "Open"));
                game = _model.Selected;
            }
            if (game == null) return;
            if (HomeFeed.RunState(game) != GameRunState.Closed) hints.Add(("X", L10n.Get("CloseGame")));
            if (CanSuspend(game)) hints.Add(("Y", L10n.Get("Suspend")));
        }

        public void RefreshFocus()
        {
            int hero = HeroPlace;
            PlayButton.BorderBrush = hero == 0 ? Palette.AccentBrush : NoRing;
            OptionsButton.BorderBrush = hero == 1 ? RingBrush : NoRing;
            PresetButton.BorderBrush = hero == 2 ? RingBrush : NoRing;

            RefreshStripRing();
            UpdateRowRing();
            // Under another layout a region it draws itself shows the cursor itself: the main list's pick in its focused
            // state, a carousel or list of Quick Resume's games in the strip's place, a button's ring.
            if (_layout != null)
            {
                string? at = _host.Cursor(this).Region;
                _layout.ShowCursor(_host.HasFocus(this) ? _main : at != null && _layout.Region(at) is { Plan.Generic: true } drawn ? drawn : null);
            }
        }

        // ── Asked for by the shell ──────────────────────────────────────

        /// <summary>The row's games (without the Full library tile).</summary>
        public IReadOnlyList<Game> Games => _model.Games;

        /// <summary>The game the hero shows, which ≡ Options is for; null on the Full library tile.</summary>
        public Game? HeroGame => _model.Hero;

        object? IOptionsSurface.OptionsItem => HeroGame;

        // ── Layout "row": Quick Resume games first in the row ──
        public static bool RowLayout => HomeFeed.Placement == QuickResumePlacement.Row;
        public static bool DockLayout => HomeFeed.Placement == QuickResumePlacement.Dock;

        /// <summary>Home came on screen and brought its row, hero and Quick Resume up to date (the on-screen check of a theme waits for it).</summary>
        internal event Action? Presented;

        /// <summary>Whether Home is on screen with nothing over it.</summary>
        internal bool Presenting => _homePresenting;

        /// <summary>
        /// Home is on screen with nothing over it, or no longer: the row and the hero are brought up to date, or their
        /// motion, clips and pending art stop.
        /// </summary>
        public void Present(bool home)
        {
            if (home == _homePresenting) return;
            _homePresenting = home;
            _rowSnap = true;
            if (home)
            {
                // Play, Resume or Return to game: what ended outside Scarlett since is dropped before Home shows it.
                HomeFeed.ConfirmOpen();
                RefreshQuickResumeUi();
                if (_homeDirty) RebuildHome();
                UpdateHero();
                RefreshStripRing();
                LayoutHomeRow();
                // Plugins' shelves show the games they last gave; each plugin is asked for a fresh list in the background.
                _plugins.ShowLists(Plugins.PluginListKind.Shelf);
                Presented?.Invoke();
            }
            else
            {
                StopHomeRowMotion();
                _heroKey = null;
                _heroRequest++;
                ShowHeroClip(null);
                _qrClipPlayer?.Stop();
            }
        }

        /// <summary>The library changed: the row is built again now if Home is on screen, otherwise the next time it is.</summary>
        public void Build()
        {
            _homeDirty = true;
            if (_homePresenting) RebuildHome();
        }

        /// <summary>
        /// The shell's cursor moved. The hero shows the strip card the cursor went to, and the row's tile again once the
        /// cursor is back in the row; the focused tile grows only while the row has the cursor.
        /// </summary>
        public void CursorMoved(bool toStrip, bool toContent)
        {
            if (toStrip) _model.HeroFromQuickResume = true;
            else if (toContent) _model.HeroFromQuickResume = false;
            if (_host.IsShowing(this)) { UpdateHero(); LayoutHomeRow(); }
        }

        /// <summary>The row follows what changed (a tab shown, the cursor moved): it eases there, or snaps after a rebuild.</summary>
        public void LayoutRow() => LayoutHomeRow();

        /// <summary>The hero loads the focused game's art and logo again the next time it's brought up to date.</summary>
        public void ForgetHero() => _heroKey = null;

        /// <summary>As <see cref="ForgetHero"/>, and the background is set again even when it's the same file (new art on disk).</summary>
        public void ForgetHeroArt()
        {
            _heroKey = null;
            _heroPath = null;
        }

        /// <summary>The cards and the row are built again with Quick Resume's games as they are now (its settings changed).</summary>
        public void RebuildQuickResume()
        {
            QrStrip.Tag = null;
            _qrMembers = null;
            RefreshQuickResumeUi();
        }

        /// <summary>The strip's or the panel's cards are drawn again (their art changed).</summary>
        public void RedrawQuickResume()
        {
            if (!RowLayout)
            {
                QrStrip.Tag = null;
                RefreshQuickResumeUi();
            }
        }

        /// <summary>Keeps the cards' "12 min ago" current.</summary>
        public void RefreshQuickResumeAges()
        {
            if (QrStrip.Tag != null && !RowLayout) { QrStrip.Tag = null; RefreshQuickResumeUi(); }
        }

        /// <summary>Rebuild the strip and the hero button (game started/closed, suspended/resumed).</summary>
        public void RefreshQuickResume() => RefreshQuickResumeUi();

        // ── Home ────────────────────────────────────────────────────────

        private void RebuildHome()
        {
            _homeDirty = false;
            _model.Refresh();
            BuildRecentRow();
        }

        public void BuildRecentRow()
        {
            if (!_homePresenting) { _homeDirty = true; return; }
            _homeTheme = HomeTheme.FromId(SettingsStore.Data.HomeTileStyle);
            _scale = RowHost.XamlRoot?.RasterizationScale ?? 1;
            foreach (var t in _tiles)
            {
                RowCanvas.Children.Remove(t.Root);
                if (t.GlowHost != null) RowCanvas.Children.Remove(t.GlowHost);
                CloseTile(t);
            }
            _tiles.Clear();
            EmptyText.Visibility = _model.Games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // A layout without the row: no tiles are built for it (RowHost isn't in the tree); the hero still follows.
            if (_rowAway)
            {
                UpdateHero();
                return;
            }

            for (int gi = 0; gi < _model.Games.Count; gi++)
            {
                var game = _model.Games[gi];
                if (LibraryFeed.CartridgeFor(game) is { } cartridge)
                {
                    // The cartridge or case is the tile: no rectangle behind it, no change of art when focused.
                    var drawing = new Image { Stretch = Stretch.Uniform };
                    var ring = new CartridgeRing();
                    var shape = new Grid { Children = { ring.Element, drawing } };
                    var held = AddTile(shape, game);
                    held.Cartridge = cartridge;
                    held.Ring = ring;
                    _ = LoadCartridgeAsync(game, src => drawing.Source = src);
                    Border? badge = gi < _model.QuickResumeInRow ? RunBadge(game) : null;
                    if (badge != null) { held.Badge = badge; shape.Children.Add(badge); }
                    // The ring's fade is the compositor's from here: to XAML it is simply there.
                    ring.Element.Opacity = 1;
                    RowMotion.Scale(held.Part, ring.Element, badge, badge?.Margin.Left ?? 0);
                    continue;
                }

                // The compositor draws the tile's art (HomeTileArt). Under it, until the art is in: the name on the placeholder,
                // shown only if the art is slow (see RevealTileNameAsync).
                var placeholder = Palette.ArtPlaceholder;
                var name = new TextBlock { Text = game.Name, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0 };
                var plain = new Grid
                {
                    CornerRadius = new CornerRadius(Shape.RadiusMedium),
                    Background = new SolidColorBrush(placeholder),
                    Children = { name },
                };
                var artHost = new Canvas();
                var root = new Canvas { Children = { plain, artHost } };
                var tile = AddTile(root, game, Effects.HomeRowGlow > 0);
                tile.Plain = plain;
                _ = RevealTileNameAsync(DispatcherQueue, tile, name);
                var picture = tile.Art = new HomeTileArt(artHost, Shape.RadiusMedium);
                if (tile.Glow is CardGlow glow && tile.GlowHost is Canvas glowHost) RowMotion.DrawGlow(tile.Part, glow, glowHost);
                bool restingCovers = _homeTheme.RestingArt != ArtKind.Landscape;
                if (_homeTheme.RestingArt == ArtKind.Square)
                    _ = LoadSquareLayersAsync(game, tile, picture.AddGroup(), _homeTheme.FocusedArt == ArtKind.Square ? placeholder : null, !SettingsStore.Data.HideHomeGameLogos);
                else if (_homeTheme.RestingArt == ArtKind.Cover)
                {
                    var portrait = picture.AddGroup();
                    bool crop = game.Source == GameSource.Xbox;
                    _ = LoadLayerAsync(tile, game, ArtKind.Cover, 460, art => picture.AddArt(portrait, art, cover: crop, centred: false),
                        () => { picture.AddColor(portrait, placeholder, behind: true); Covered(tile, placeholder); }, fallback: ArtKind.Landscape, glow: true);
                }
                if (_homeTheme.FocusedArt == ArtKind.Landscape)
                {
                    var wide = picture.AddGroup();
                    if (restingCovers)
                    {
                        wide.Opacity = 0;
                        tile.Wide = wide;
                    }
                    _ = LoadLayerAsync(tile, game, ArtKind.Landscape, 760, art => picture.AddArt(wide, art, cover: true, centred: false), () =>
                    {
                        picture.AddColor(wide, placeholder, behind: true);
                        if (!restingCovers) Covered(tile, placeholder);
                    }, glow: !restingCovers);
                }
                if (gi < _model.QuickResumeInRow)
                {
                    tile.Badge = RunBadge(game);
                    root.Children.Add(tile.Badge);
                }
            }

            var libRoot = new Grid
            {
                CornerRadius = new CornerRadius(Shape.RadiusMedium),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = "", FontSize = TypeRamp.TitleLarge },
                            new TextBlock { Text = L10n.Get("FullLibrary"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold },
                        }
                    }
                }
            };
            AddTile(libRoot, null);
            foreach (var tile in _tiles)
                if (tile.Art != null) RowMotion.Draw(tile.Part, tile.Art, tile.Wide);
            UpdateGroupDecor();
            _rowSnap = true;
            UpdateHero();
            LayoutHomeRow();
        }

        private HomeTile AddTile(FrameworkElement root, Game? game, bool withGlow = false)
        {
            // Taps are matched against where the row drew the tile (RowHost_Tapped): XAML doesn't know where the compositor put it.
            root.IsHitTestVisible = false;
            var previous = _tiles.Count > 0 ? _tiles[^1].Part : null;
            var tile = new HomeTile { Root = root, Part = RowMotion.Add(root, previous), Game = game };
            if (withGlow)
            {
                var glow = tile.Glow = new CardGlow();
                glow.SetIntensity(Effects.HomeRowGlow);
                // A layer of its own under all the tiles, as the Library's glows are: inside its tile, a glow drew over the
                // edge of the tile before it. The compositor keeps it at its tile's place (HomeRowMotion.DrawGlow).
                var host = tile.GlowHost = new Canvas { IsHitTestVisible = false, Children = { glow.Element } };
                Canvas.SetZIndex(host, -1);
                RowCanvas.Children.Add(host);
            }
            _tiles.Add(tile);
            RowCanvas.Children.Add(root);
            return tile;
        }

        private void RowHost_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (!_homePresenting) return;
            var at = e.GetPosition(RowHost);
            int index = TileAt(at);
            if (index < 0) return;
            // The library tile opens right away; game tiles select first, then launch on a second tap.
            if (_tiles[index].Game == null) { _model.Run(HomeViewModel.Select, index); _model.Run(HomeViewModel.OpenLibrary); }
            else if (_model.Index == index) HomeInput(PadButton.A);
            else { _model.Run(HomeViewModel.Select, index); OnHomeFocusChanged(); }
        }

        private static void CloseTile(HomeTile tile)
        {
            tile.Closed = true;
            foreach (var lease in tile.Leases) HomeArtSurfaces.Return(lease);
            tile.Leases.Clear();
            tile.Glow?.SetArt(null);
            tile.Art?.Close();
        }

        /// <summary>How long a tile waits for its art before the game's name shows on the placeholder.</summary>
        private const int TileNameWaitMs = 300;

        /// <summary>
        /// The game's name on a tile's placeholder, once the art has had time to come in. Art already on disk is drawn
        /// well within that, so the name doesn't flash up before it each time Home is built (Discord report by Callum);
        /// art still to be downloaded, or none, leaves the name showing.
        /// </summary>
        private static async Task RevealTileNameAsync(DispatcherQueue ui, HomeTile tile, TextBlock name)
        {
            await Task.Delay(TileNameWaitMs).ConfigureAwait(false);
            ui.TryEnqueue(() =>
            {
                if (!tile.Closed && tile.Plain != null) name.Opacity = 1;
            });
        }

        /// <summary>The tile's art is in and hides the name on the placeholder: the placeholder's colour stays behind the art.</summary>
        private static void Covered(HomeTile tile, Windows.UI.Color placeholder)
        {
            if (tile.Plain == null || tile.Art == null) return;
            tile.Art.AddColor(tile.Art.Base, placeholder, behind: true);
            tile.Plain.Visibility = Visibility.Collapsed;
            tile.Plain = null;
        }

        /// <summary>
        /// One picture of a tile, by kind. <paramref name="add"/> puts it in the tile right away (it shows once decoded);
        /// <paramref name="opened"/> runs when it can be seen. With <paramref name="glow"/> it is the picture the tile
        /// shows at rest, and the glow takes its colour: the wide art a tile only opens into leaves the glow alone, or
        /// the colour would be whichever of the two happened to be found last.
        /// </summary>
        private async Task LoadLayerAsync(HomeTile tile, Game g, ArtKind kind, int decodeWidth, Action<LoadedImageSurface> add, Action? opened, ArtKind? fallback = null, bool glow = false)
        {
            var path = await ArtworkService.GetAsync(g, kind);
            if (path == null && fallback != null) path = await ArtworkService.GetAsync(g, fallback.Value);
            if (path != null)
            {
                if (glow && !tile.Closed) tile.Glow?.SetArt(path);
                AddLayer(tile, g, path, decodeWidth, add, opened);
            }
        }

        private void AddLayer(HomeTile tile, Game g, string path, int decodeWidth, Action<LoadedImageSurface> add, Action? opened)
        {
            long stamp = 0;
            try { stamp = System.IO.File.GetLastWriteTimeUtc(path).Ticks; } catch { }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (tile.Closed) return;
                try
                {
                    var lease = HomeArtSurfaces.Take(path, stamp, decodeWidth, () => { if (!tile.Closed) opened?.Invoke(); });
                    tile.Leases.Add(lease);
                    add(lease.Art);
                }
                catch (Exception ex) { DebugLogger.Log($"[Shell] art load failed for {g.Key}: {ex.Message}"); }
            });
        }

        /// <summary>
        /// A square tile's picture, as <see cref="LoadSquareArtAsync"/> composes it for XAML: square artwork when there
        /// is some, otherwise the game's background with its logo over it. With <paramref name="fitBackground"/> the
        /// whole image is fitted inside the tile, on that colour.
        /// </summary>
        private async Task LoadSquareLayersAsync(Game g, HomeTile tile, ContainerVisual group, Windows.UI.Color? fitBackground, bool showLogo)
        {
            var ui = DispatcherQueue; // captured on the UI thread, before any await
            bool fit = fitBackground != null;
            try
            {
                var square = await ArtworkService.GetAsync(g, ArtKind.Square);
                string? background = square ?? await ArtworkService.GetAsync(g, ArtKind.Hero) ?? await ArtworkService.GetAsync(g, ArtKind.Landscape);
                string? logo = square == null && !fit && showLogo ? await ArtworkService.GetAsync(g, ArtKind.Logo) : null;
                if (background == null || tile.Art is not HomeTileArt picture) return;
                if (!tile.Closed) tile.Glow?.SetArt(background);
                var placeholder = Palette.ArtPlaceholder;
                bool whole = fit && g.Source != GameSource.Xbox;
                // The background and its logo are decoded apart: the host stays hidden until both are in, so the art
                // doesn't show without its logo first. A logo that can't be read doesn't hold the background back for long.
                bool withLogo = square == null && logo != null, backgroundIn = false, shown = false;
                int waiting = withLogo ? 2 : 1;
                // Hide the XAML host, not the compositor group: writing a ContainerVisual's Opacity from a delayed
                // callback crashes the compositor when Home is rebuilt (Quick Resume). UIElement.Opacity is marshalled.
                if (withLogo) ui.TryEnqueue(() => { if (!tile.Closed) picture.Host.Opacity = 0; });
                void Show()
                {
                    if (shown || tile.Closed) return;
                    shown = true;
                    ui.TryEnqueue(() =>
                    {
                        if (tile.Closed || tile.Art != picture) return;
                        picture.Host.Opacity = 1;
                        Covered(tile, placeholder);
                    });
                }
                void In() { if (--waiting <= 0) Show(); }
                AddLayer(tile, g, background, square == null ? 640 : fit ? 480 : 320, art => picture.AddArt(group, art, cover: !whole, centred: true), () =>
                {
                    if (fitBackground is Windows.UI.Color behind) picture.AddColor(group, behind, behind: true);
                    backgroundIn = true;
                    In();
                });
                if (!withLogo) return;
                ui.TryEnqueue(() =>
                {
                    // Darken the background a little so the logo reads on bright art.
                    if (!tile.Closed) picture.AddShade(group, Palette.ShadeAt(0x30), Palette.ShadeAt(0x80));
                });
                AddLayer(tile, g, logo!, 320, art => picture.AddArt(group, art, cover: false, centred: true, inset: 14), In);
                _ = Task.Delay(1500).ContinueWith(_ => ui.TryEnqueue(() => { if (backgroundIn) Show(); }), TaskScheduler.Default);
            }
            catch (Exception ex) { DebugLogger.Log($"[Shell] square art failed for {g.Key}: {ex.Message}"); }
        }

        /// <summary>
        /// Use square artwork when available. The expanding theme can also compose a square with the game's background
        /// and logo. The fixed square theme fits the whole image inside the tile.
        /// </summary>
        public async Task LoadSquareArtAsync(Game g, Grid host, Brush? fitBackground = null, bool showLogo = true)
        {
            bool fit = fitBackground != null;
            try
            {
                var square = await ArtworkService.GetAsync(g, ArtKind.Square);
                string? background = square ?? await ArtworkService.GetAsync(g, ArtKind.Hero) ?? await ArtworkService.GetAsync(g, ArtKind.Landscape);
                string? logo = square == null && !fit && showLogo ? await ArtworkService.GetAsync(g, ArtKind.Logo) : null;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (background == null) return;
                    var art = new Image
                    {
                        Stretch = fit && g.Source != GameSource.Xbox ? Stretch.Uniform : Stretch.UniformToFill,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    };
                    if (fit) art.ImageOpened += (_, _) => host.Background = fitBackground;
                    art.Source = new BitmapImage { UriSource = new Uri(background), DecodePixelWidth = square == null ? 640 : fit ? 480 : 320 };
                    host.Children.Add(art);
                    if (square != null || logo == null) return;
                    // Darken the background a little so the logo reads on bright art.
                    host.Children.Add(new Border
                    {
                        Background = new LinearGradientBrush
                        {
                            StartPoint = new Windows.Foundation.Point(0.5, 0), EndPoint = new Windows.Foundation.Point(0.5, 1),
                            GradientStops =
                            {
                                new GradientStop { Color = Palette.ShadeAt(0x30), Offset = 0 },
                                new GradientStop { Color = Palette.ShadeAt(0x80), Offset = 1 },
                            },
                        },
                    });
                    host.Children.Add(new Image
                    {
                        Stretch = Stretch.Uniform, Margin = new Thickness(14), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Source = new BitmapImage { UriSource = new Uri(logo), DecodePixelWidth = 320 },
                    });
                });
            }
            catch (Exception ex) { DebugLogger.Log($"[Shell] square art failed for {g.Key}: {ex.Message}"); }
        }

        private void OnHomeFocusChanged()
        {
            _touchScrolling = false;
            FrameProbe.Mark();
            UiSound.Play(ElementSoundKind.Focus);
            long t = FrameProbe.Stamp();
            // The footer is updated just below: the hero's Game preset button coming or going leaves it to that.
            _footerFollows = true;
            try { UpdateHero(); }
            finally { _footerFollows = false; }
            FrameProbe.AddWorkSince("hero", t);
            t = FrameProbe.Stamp();
            _host.UpdateFooter();
            FrameProbe.AddWorkSince("footer", t);
            t = FrameProbe.Stamp();
            LayoutHomeRow();
            FrameProbe.AddWorkSince("move", t);
        }

        public void UpdateHero()
        {
            if (!_homePresenting) return;
            bool onGame = HeroGame != null;
            HeroSourcePill.Visibility = SettingsStore.Data.MinimalHomeUi || _heroPillHidden ? Visibility.Collapsed : Visibility.Visible;
            if (!onGame) ShowPlay(L10n.Get("OpenLibrary"), running: false);
            OptionsButton.Visibility = onGame ? Visibility.Visible : Visibility.Collapsed;
            if (!onGame)
            {
                _heroKey = null;
                _heroRequest++;
                ShowHeroClip(null);
                HeroSource.Text = L10n.Get("Library");
                HeroTitle.Text = L10n.Get("AllYourGames");
                HeroTitle.Visibility = Visibility.Visible;
                HeroTitle.Opacity = 1;
                HeroLogo.Opacity = 0;
                int stores = LibraryService.Games.Select(g => g.Source).Distinct().Count();
                HeroMeta.Text = L10n.Format("Text0Games1Apps2Sources", LibraryService.Games.Count, LibraryService.Apps.Count, stores);
                _heroFriendLine = false;
                HeroFriendActivity.Visibility = Visibility.Collapsed;
                UpdatePresetButton();
                SetHero(null);
                return;
            }
            var g = HeroGame!;
            long t = FrameProbe.Stamp();
            UpdatePlayButton();
            FrameProbe.AddWorkSince("hero.button", t);
            t = FrameProbe.Stamp();
            UpdateHeroMeta();
            FrameProbe.AddWorkSince("hero.meta", t);
            if (_heroKey == g.Key) return;
            _heroKey = g.Key;
            ShowHeroClip(null);
            HeroSource.Text = L10n.SourceLabel(g);
            HeroTitle.Text = g.Name;
            HeroTitle.Visibility = Visibility.Visible;
            HeroLogo.Opacity = 0;
            int request = ++_heroRequest;
            // A layout that doesn't place the hero's title shows no logo: nothing is decoded for it.
            bool logo = !SettingsStore.Data.HideHomeGameLogos && !(_layout != null && HeroLogoBox.Parent == null);
            // With a logo to come, the name stays hidden until the logo is known to be missing: shown first, it
            // flashed up as plain text before the logo replaced it (Discord report by Callum).
            HeroTitle.Opacity = logo ? 0 : 1;
            _ = SetHeroForAsync(g, request);
            if (logo) _ = SetHeroLogoAsync(g, request);
        }

        /// <summary>How long the hero waits for a logo before showing the name instead (a logo still to be downloaded).</summary>
        private const int HeroLogoWaitMs = 250;

        /// <summary>
        /// The selected game's logo in place of its name. Looked up straight away, beside the background rather than
        /// after it, and shown once decoded; the name is shown instead when there is no logo, it fails to load, or it
        /// isn't on disk yet (then the logo replaces the name when its download is done).
        /// </summary>
        private async Task SetHeroLogoAsync(Game g, int request)
        {
            var lookup = Task.Run(() => ArtworkService.GetAsync(g, ArtKind.Logo));
            if (await Task.WhenAny(lookup, Task.Delay(HeroLogoWaitMs)) != lookup)
            {
                if (request != _heroRequest) return;
                HeroTitle.Opacity = 1;
            }
            string? logo;
            try { logo = await lookup; }
            catch (Exception ex) { DebugLogger.Log($"[Shell] logo lookup failed: {ex.Message}"); logo = null; }
            if (request != _heroRequest) return;
            if (logo == null) { HeroTitle.Opacity = 1; return; }
            try
            {
                long t = FrameProbe.Stamp();
                var image = new BitmapImage { DecodePixelHeight = 240 };
                image.ImageOpened += (_, _) =>
                {
                    if (request != _heroRequest) return;
                    HeroLogo.Opacity = 1;
                    HeroTitle.Visibility = Visibility.Collapsed;
                };
                image.ImageFailed += (_, e) =>
                {
                    DebugLogger.Log($"[Shell] logo load failed: {e.ErrorMessage}");
                    if (request == _heroRequest) HeroTitle.Opacity = 1;
                };
                image.UriSource = new Uri(logo);
                HeroLogo.Source = image;
                FrameProbe.AddWorkSince("logo", t);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Shell] logo load failed: {ex.Message}");
                HeroTitle.Opacity = 1;
            }
        }

        public void UpdateHeroMeta()
        {
            if (HeroGame is not Game g) return;
            var text = HomeFeed.RunState(g) switch
            {
                GameRunState.Suspended => L10n.Get("SuspendedResumesRightWhereYouLeftOff"),
                GameRunState.Running => L10n.Get("RunningInTheBackground") + (_feed.PausedKey == g.Key ? L10n.Get("Paused2") : ""),
                _ => g.LastPlayed > 0 ? L10n.Get("LastPlayed2") + Ago(g.LastPlayed) : L10n.Get("NotPlayedYet"),
            };
            text += HeroPowerLine(g);
            var activity = _friends.Activity(g.MatchName);
            HeroFriendActivity.Text = activity ?? "";
            _heroFriendLine = activity != null;
            HeroFriendActivity.Visibility = _heroFriendLine && !_heroLinesHidden ? Visibility.Visible : Visibility.Collapsed;
            HeroMeta.Text = text;
            // The button first: the stats then place the achievements pill beside it as it is for this game (it steps
            // aside while the button shows), the one place that decides the pill on a move.
            UpdatePresetButton(statsFollow: true);
            ShowHeroStats(g);
        }

        /// <summary>
        /// Time played and achievement progress for the selected game, as pills beside Play and Options: time played, and
        /// unlocked out of total with a progress bar. Off in Settings → Home → Time played and achievements.
        /// </summary>
        private Border? _playedPill, _achPill, _achFill;
        private TextBlock? _playedText, _achText;
        private string? _achTip;
        private int _statsRequest;

        private void ShowHeroStats(Game g)
        {
            int request = ++_statsRequest;
            if (SettingsStore.Data.HidePlayStats || g.IsApp) { HeroStats.Visibility = Visibility.Collapsed; return; }
            // The pills are made once and updated in place: rebuilding them on every move along the row cost frames.
            if (_playedPill == null)
            {
                _playedPill = StatPill("\uE916", "", out _playedText);
                var bar = new Grid { Width = 72, Height = 4, VerticalAlignment = VerticalAlignment.Center };
                bar.Children.Add(new Border { CornerRadius = Shape.PillCorner(bar.Height), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Stronger)) });
                bar.Children.Add(_achFill = new Border
                {
                    CornerRadius = Shape.PillCorner(bar.Height), HorizontalAlignment = HorizontalAlignment.Left, Width = 0,
                    Background = new SolidColorBrush(Palette.Callout),
                });
                _achPill = StatPill("\uE734", "", out _achText, bar);
                HeroStats.Children.Add(_playedPill);
                HeroStats.Children.Add(_achPill);
            }
            var played = PlayStats.Describe(g);
            if (played != null && _playedText!.Text != played) _playedText.Text = played;
            _playedPill.Visibility = played != null ? Visibility.Visible : Visibility.Collapsed;

            // Steam's achievement files are read on a pool thread; what's already known shows straight away.
            var (known, fresh, list) = PlayStats.CachedAchievements(g);
            if (known) ShowAchievements(list);
            else ShowAchievements(null);
            if (!fresh)
                _ = Task.Run(() => PlayStats.Achievements(g)).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                {
                    if (request == _statsRequest && t.Status == TaskStatus.RanToCompletion) ShowAchievements(t.Result);
                }), TaskScheduler.Default);
        }

        private void ShowAchievements(List<Achievement>? all)
        {
            if (_achPill == null) return;
            if (all is { Count: > 0 })
            {
                int got = all.Count(a => a.Unlocked);
                var text = L10n.Format("AchievementsCount", got, all.Count);
                if (_achText!.Text != text) _achText.Text = text;
                _achFill!.Width = 72.0 * got / all.Count;
                var latest = all.Where(a => a.Unlocked && a.UnlockedAt != null).MaxBy(a => a.UnlockedAt);
                var tip = latest == null ? null : L10n.Format("LatestAchievement", latest.Name, Ago(latest.UnlockedAt!.Value.ToUnixTimeSeconds()));
                if (tip != _achTip) { _achTip = tip; ToolTipService.SetToolTip(_achPill, tip); }
                // Beside the Game preset button there is room for the time played only.
                _achPill.Visibility = PresetButton.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            }
            else _achPill.Visibility = Visibility.Collapsed;
            HeroStats.Visibility = _playedPill!.Visibility == Visibility.Visible || _achPill.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private static Border StatPill(string glyph, string text, out TextBlock label, UIElement? extra = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.Callout) });
            row.Children.Add(label = new TextBlock { Text = text, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis });
            if (extra != null) row.Children.Add(extra);
            return new Border { CornerRadius = Shape.PillCorner(32), Background = new SolidColorBrush(Palette.ShadeAt(Theming.Opacity.Pill)), Padding = new Thickness(12, 0, 12, 0), Height = 32, Child = row };
        }

        private Border? _heroClip, _heroFrost;
        /// <summary>How much of the frosted (blurred) layer covers the clip: 0 = sharp, 1 = fully frosted.</summary>
        private static double HeroFrostAmount => Effects.HeroFrost;
        private SheetPlayer? _heroPlayer;

        /// <summary>A suspended game on Home: the background plays its clip (looping) over the still.</summary>
        private void ShowHeroClip(ClipSheet? sheet)
        {
            if (sheet == null)
            {
                _heroPlayer?.Stop();
                if (_heroClip != null) _heroClip.Opacity = 0;
                if (_heroFrost != null) _heroFrost.Opacity = 0;
                return;
            }
            if (_heroClip == null)
            {
                _heroClip = new Border { Opacity = 0, IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = Motion.Normal } };
                HeroHost.Children.Insert(HeroHost.Children.IndexOf(HeroB) + 1, _heroClip);
                // Frosted glass over the clip: the motion shows through, the low resolution doesn't.
                _heroFrost = new Border
                {
                    Opacity = 0, IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = Motion.Normal },
                    Background = new AcrylicBrush
                    {
                        TintColor = Palette.Background, TintOpacity = 0.1, TintLuminosityOpacity = 0.2,
                        FallbackColor = Palette.Alpha(Palette.Background, 0xB0),
                    },
                };
                HeroHost.Children.Insert(HeroHost.Children.IndexOf(_heroClip) + 1, _heroFrost);
            }
            var brush = sheet.CreateBrush();
            _heroClip.Background = brush;
            _heroClip.Opacity = 1;
            if (_heroFrost != null) _heroFrost.Opacity = HeroFrostAmount;
            (_heroPlayer ??= new SheetPlayer(DispatcherQueue)).Stop();
            _heroPlayer.Play(_heroClip, brush, sheet, loop: false);
        }

        private long _heroChangedAt;

        private async Task SetHeroForAsync(Game g, int request)
        {
            // Holding a direction moves along the row every ~95 ms: decoding a full-screen background (and its logo) for
            // each game passed over cost frames. While moving that fast, only the game you stop on loads its art.
            long now = Environment.TickCount64;
            bool quick = now - _heroChangedAt < 200;
            _heroChangedAt = now;
            if (quick)
            {
                await Task.Delay(130);
                if (request != _heroRequest) return;
            }
            var entry = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key);
            var data = SettingsStore.Data;
            var sheet = data.ClipsOnHome && data.QuickResumeFrameHero && entry?.Clip != null ? await ClipSheet.LoadAsync(entry.Clip) : null;
            if (request != _heroRequest) return;
            ShowHeroClip(sheet);
            var frame = SettingsStore.Data.QuickResumeFrameHero ? QuickResume.Games.FirstOrDefault(x => x.Key == g.Key)?.HeroFrame : null;
            // Finding the files (disk checks, maybe a download) happens on a pool thread, not in the input handler.
            var path = await Task.Run(async () => frame != null && System.IO.File.Exists(frame) ? frame
                     : await ArtworkService.GetAsync(g, ArtKind.Hero) ?? await ArtworkService.GetAsync(g, ArtKind.Landscape));
            if (request != _heroRequest) return;
            long t = FrameProbe.Stamp();
            SetHero(path);
            FrameProbe.AddWorkSince("art", t);
        }

        private void SetHero(string? path)
        {
            if (path == _heroPath) return;
            _heroPath = path;
            var front = _heroOnA ? HeroB : HeroA;
            var back = _heroOnA ? HeroA : HeroB;
            _heroOnA = !_heroOnA;
            if (path != null)
                ((ImageBrush)front.Background).ImageSource = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 1920 };
            front.Opacity = path != null ? 1 : 0;
            back.Opacity = 0;
            ShowFramedArtFor(path);
        }

        private void HomeInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.Left:
                    if (_model.Run(HomeViewModel.Previous)) OnHomeFocusChanged();
                    break;
                case PadButton.Right:
                    if (_model.Run(HomeViewModel.Next)) OnHomeFocusChanged(); // up to the "Full library" tile
                    break;
                case PadButton.A:
                    _model.Run(HomeViewModel.Open); break; // the game by its state, or the Library from the "Full library" tile
                case PadButton.X:
                    _model.Run(HomeViewModel.Close); break;
                case PadButton.Y:
                    _model.Run(HomeViewModel.Suspend); break;
                case PadButton.Up:
                    _host.Leave(b); break; // the strip, the hero's buttons on a game, otherwise the header
            }
        }

        /// <summary>The cursor is on the hero's buttons: Play (or Resume, Return to game) at 0, Options at 1 and Game preset at 2.</summary>
        private bool HeroInput(PadButton b, int index)
        {
            switch (b)
            {
                case PadButton.Left when index > 0: _host.MoveCursor(_regions.Buttons, index - 1); break;
                case PadButton.Right when index < HeroButtonCount - 1: _host.MoveCursor(_regions.Buttons, index + 1); break;
                // Off the buttons by the layout's moves: the panel, the header, the strip or the row.
                case PadButton.Left or PadButton.Right or PadButton.Up or PadButton.Down or PadButton.B: _host.Leave(b); break;
                case PadButton.X when HeroGame is Game closing:
                    CloseGameWithWarning(closing); break;
                case PadButton.Y when HeroGame is Game suspending:
                    SuspendFromHome(suspending); break;
                case PadButton.A:
                    if (index == 2) OpenHeroPreset();
                    else if (index != 0) _host.OpenOptions();
                    else if (HeroGame is Game hg) _ = PlayByStateAsync(hg);
                    else _model.Run(HomeViewModel.OpenLibrary);
                    break;
            }
            return true;
        }

        // ── Home row layout and compositor motion ────────────────────────────

        private double RowViewport => Math.Max(0, RowHost.ActualWidth - RowLeft * 2);

        private (double Width, double Height) TileSize(bool focused, double viewport)
        {
            var art = focused ? _homeTheme.FocusedArt : _homeTheme.RestingArt;
            double ratio = ArtworkService.TileAspect(art);
            double height = focused ? FocusH : art switch
            {
                ArtKind.Square => TileSquare,
                ArtKind.Cover => PortraitTileH,
                _ => WideTileH,
            };
            if (viewport > 0) height = Math.Min(height, viewport / ratio);
            return (height * ratio, height);
        }

        /// <summary>
        /// A tile's size at rest or focused. A cartridge keeps its own shape: it fits the height of the tiles around it,
        /// and may be somewhat wider than a square.
        /// </summary>
        private (double Width, double Height) TileSize(HomeTile tile, bool focused)
        {
            var size = focused ? _expandedTile : _compactTile;
            if (tile.Cartridge == null) return size;
            return focused
                ? tile.Cartridge.Fit(_expandedTile.Height * 1.5, _expandedTile.Height - CartridgeLift * 2)
                : tile.Cartridge.Fit(Math.Max(_compactTile.Width, _compactTile.Height * 1.25), _compactTile.Height);
        }

        /// <summary>How far a cartridge sits above the row's baseline, so its ring and shadow stay inside the row.</summary>
        private static double CartridgeLift => Metrics.HomeRow.CartridgeLift;

        private void UpdateRowRing()
        {
            bool cartridge = _model.Index < _tiles.Count && _tiles[_model.Index].Cartridge != null;
            double opacity = _host.CursorInContent && !cartridge ? 1 : 0;
            if (RowRing.Opacity != opacity) RowRing.Opacity = opacity;
            (_ring ??= new HomeRowRing(RowRing)).Look(Palette.FocusRing, Shape.FocusRingWidthLarge, Shape.RadiusXL);
        }

        private void LayoutHomeRow()
        {
            UpdateRowClip(RowHost.ActualWidth, RowHost.ActualHeight);
            double viewport = RowViewport;
            if (!_homePresenting || _tiles.Count == 0 || viewport <= 0) return;
            _compactTile = TileSize(focused: false, viewport);
            _expandedTile = TileSize(focused: true, viewport);
            _scale = RowHost.XamlRoot?.RasterizationScale ?? 1;
            UpdateRowRing();

            bool rowHasCursor = _host.HasFocus(this);
            double right = 0, focusLeft = 0, focusWidth = 0;
            for (int i = 0; i < _tiles.Count; i++)
            {
                var tile = _tiles[i];
                tile.Compact = TileSize(tile, focused: false);
                tile.Expanded = TileSize(tile, focused: true);
                if (tile.Badge != null)
                    tile.Badge.MaxWidth = Math.Max(0, tile.Compact.Width - RunBadgeInset * 2);
                if (tile.Glow != null)
                {
                    tile.Glow.Element.Width = tile.Expanded.Width;
                    tile.Glow.Element.Height = tile.Expanded.Height;
                }
                right += GapBefore(i);
                double width = i == _model.Index && rowHasCursor ? tile.Expanded.Width : tile.Compact.Width;
                if (i == _model.Index) { focusLeft = right; focusWidth = width; }
                right += width + TileGap;
            }
            double rowWidth = right - TileGap;
            _rowMaxScroll = Math.Max(0, rowWidth - viewport);
            if (!_touchScrolling)
                _scrollTarget = Math.Max(Math.Min(_scrollTarget, focusLeft), focusLeft + focusWidth - viewport);
            _scrollTarget = ScrollStop(_scrollTarget);

            MoveHomeRow(rowHasCursor);
        }

        private void UpdateRowClip(double width, double height)
        {
            var bounds = new Rect(0, 0, width, height);
            _rowLabelsClip.Rect = bounds;
            // The row is the last child of the default bottom stack; upward bleed would paint over the
            // Jump Back In label or Quick Resume strip immediately above it.
            double bleed = Effects.HomeRowGlow > 0 ? CardGlow.BottomBleed : RingPad;
            RowClip.Rect = new Rect(0, 0, width, height + bleed);
        }

        private HomeRowMotion RowMotion => _rowMotion ??= new HomeRowMotion(RowCanvas);

        private static PlanNode? HomeRow(LayoutPlan? plan) =>
            plan?.Root.DescendantsAndSelf().FirstOrDefault(node =>
                node.Type == "carousel" &&
                (!node.Binds.TryGetValue("items", out var items) || items == LayoutCatalog.HomeRowFeed));

        /// <summary>To a whole screen pixel.</summary>
        private double Snap(double value) => Math.Floor(value * _scale + 0.5) / _scale;

        /// <summary>
        /// Where the row scrolls to, on a whole screen pixel. XAML kept art and text sharp even where a move left the row
        /// between two pixels; the compositor draws where it is told, so the row is only ever sent to rest on a whole one.
        /// </summary>
        private double ScrollStop(double value) => Snap(Math.Clamp(value, 0, _rowMaxScroll));

        /// <summary>
        /// Sends the row to where the selection and the scroll now put it. The compositor does the moving: this starts
        /// an ease for each tile whose focus changed, for the scroll and for the ring, and is done. Only the library
        /// tile and a tile still waiting for its art are sized from here, frame by frame while they change.
        /// </summary>
        private void MoveHomeRow(bool rowHasCursor)
        {
            var motion = RowMotion;
            double tileSpeed = TileSpeed, scrollSpeed = ScrollSpeed, ringSpeed = RingSpeed;
            bool snap = _rowSnap || tileSpeed >= HomeRowMotion.Instant;
            _rowSnap = false;
            motion.Frame(RowLeft, _scale);

            int inRow = _model.QuickResumeInRow, index = _model.Index;
            bool started = false;
            for (int i = 0; i < _tiles.Count; i++)
            {
                var tile = _tiles[i];
                motion.Shape(tile.Part, tile.Compact.Width, tile.Expanded.Width - tile.Compact.Width,
                    tile.Compact.Height, tile.Expanded.Height - tile.Compact.Height,
                    i == 0 ? 0 : TileGap + GapBefore(i),
                    tile.Cartridge?.Overhang(1) ?? 0, tile.Cartridge == null ? 0 : CartridgeLift,
                    _tileAlignTop ? RowTopAnchor : RowBottomAnchor, _tileAlignTop);
                double to = i == index && rowHasCursor ? 1 : 0;
                tile.Glow?.SetFocused(to > 0);
                if (tile.Cartridge != null) LayCartridge(tile);
                if (snap)
                {
                    tile.Focus.Jump(to);
                    motion.Focus(tile.Part, to, HomeRowMotion.Instant);
                }
                else if (tile.Focus.To != to)
                {
                    tile.Focus.Go(to, tileSpeed);
                    motion.Focus(tile.Part, to, tileSpeed);
                    started = true;
                }
            }

            // Touch follows the finger at once; the tiles still ease, and so does the ring towards its tile.
            if (snap || _touchScrolling)
            {
                if (snap || _scroll.To != _scrollTarget || _scroll.Moving(0)) motion.Scroll(_scrollTarget, HomeRowMotion.Instant);
                _scroll.Jump(_scrollTarget);
            }
            else if (_scroll.To != _scrollTarget)
            {
                _scroll.Go(_scrollTarget, scrollSpeed);
                motion.Scroll(_scrollTarget, scrollSpeed);
                started = true;
            }

            if (_ring != null && index < _tiles.Count)
            {
                _ring.Scale(_scale);
                // The ring goes to where the focused tile will rest, and on the way trails the tile as it is now.
                var rest = FocusBounds(index, now: false);
                var to = new Rect(rest.X - _scrollTarget - RingPad, rest.Y - RingPad, rest.Width + RingPad * 2, rest.Height + RingPad * 2);
                if (snap || !_ring.Placed) _ring.Jump(to);
                // A finger dragging the row carries the ring with it at once, as it does the tiles: only the scroll
                // has changed, and a glide started afresh on every move of the finger left the ring far behind its tile.
                else if (_touchScrolling && !started && rest == _ringRest) _ring.Carry(_scrollTarget - _ringScroll);
                else if (started || to != _ringTo)
                {
                    var now = FocusBounds(index, now: true);
                    _ring.Glide(motion.Follow(tileSpeed, scrollSpeed, ringSpeed), to,
                        new Vector4((float)(now.X - rest.X), (float)(now.Y - rest.Y), (float)(now.Width - rest.Width), (float)(now.Height - rest.Height)),
                        _scrollTarget - _scroll.Now);
                }
                _ringTo = to;
                _ringRest = rest;
                _ringScroll = _scrollTarget;
            }

            if (_rowLabels.Length > 0) BindRowLabels(motion);
            else if (inRow > 0 && inRow < _tiles.Count && _qrLabel != null && _jumpLabel != null)
            {
                var labels = (_tiles[inRow - 1].Part, _tiles[inRow].Part, _qrLabel.ActualWidth);
                if (labels != _labelsAt)
                {
                    _labelsAt = labels;
                    motion.Lead(_qrLabel, labels.Item1, labels.Item3);
                    motion.Trail(_jumpLabel, labels.Item2);
                }
            }

            if (SizeLaidOutTiles() && !_sizingTiles)
            {
                _sizingTiles = true;
                CompositionTarget.Rendering += OnLaidOutTilesFrame;
            }
            if (!_rowWarmed)
            {
                // The eases are built on first use: do that once Home is up, not on the first press.
                _rowWarmed = true;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => motion.Warm(tileSpeed, scrollSpeed, ringSpeed));
            }
        }

        /// <summary>
        /// Lays a cartridge out, once, at its focused size. XAML draws it at that size and the compositor scales that
        /// to the size it has: laying it out again for each size it rests at cost a frame on every press onto or off one.
        /// </summary>
        private void LayCartridge(HomeTile tile)
        {
            // The drawing reaches past the cartridge's outline (shadow, ring): the outline is what lines up.
            double over = tile.Cartridge!.Overhang(tile.Expanded.Width);
            double width = tile.Expanded.Width + over * 2, height = tile.Expanded.Height + over * 2;
            if (tile.DrawnWidth == width && tile.DrawnHeight == height) return;
            tile.Root.Width = tile.DrawnWidth = width;
            tile.Root.Height = tile.DrawnHeight = height;
            tile.Ring!.Show(tile.Cartridge, width);
            RowMotion.Laid(tile.Part, tile.Expanded.Width);
        }

        /// <summary>The common bottom anchor for resting and focused tiles in bottom-aligned mode.</summary>
        private double RowBottomAnchor => RowHost.Height - RingPad;
        /// <summary>The common top anchor for resting and focused tiles in top-aligned mode.</summary>
        // Group labels add height above the bottom-placed row host. Offset by that same amount so the top
        // anchor remains at the same screen position when Quick Resume games or shelf groups appear.
        private double RowTopAnchor => RingPad + Math.Max(0, RowHost.Height - RowBaseHeight);

        /// <summary>
        /// The outline of tile <paramref name="index"/> in the row's own coordinates (before scrolling): where it is
        /// <paramref name="now"/>, or where it will rest. A cartridge's outline sits above the baseline.
        /// </summary>
        private Rect FocusBounds(int index, bool now)
        {
            double x = RowLeft;
            for (int i = 0; i <= index && i < _tiles.Count; i++)
            {
                var tile = _tiles[i];
                if (i > 0) x += TileGap + GapBefore(i);
                double focus = now ? tile.Focus.Now : tile.Focus.To;
                double width = tile.Compact.Width + (tile.Expanded.Width - tile.Compact.Width) * focus;
                double height = tile.Compact.Height + (tile.Expanded.Height - tile.Compact.Height) * focus;
                if (i == index)
                {
                    double lift = tile.Cartridge == null ? 0 : CartridgeLift;
                    double y = _tileAlignTop ? RowTopAnchor + lift : RowBottomAnchor - height - lift;
                    return new Rect(x, y, width, height);
                }
                x += width;
            }
            return default;
        }

        /// <summary>The tile at a point of the row as it is on screen now, or -1.</summary>
        private int TileAt(Point at)
        {
            double scroll = _scroll.Now;
            for (int i = 0; i < _tiles.Count; i++)
            {
                var bounds = FocusBounds(i, now: true);
                // The drawing reaches past a cartridge's outline (shadow, ring), and a tap on that counts too.
                double over = _tiles[i].Cartridge?.Overhang(bounds.Width) ?? 0;
                if (at.X + scroll >= bounds.X - over && at.X + scroll < bounds.Right + over && at.Y >= bounds.Y - over && at.Y < bounds.Bottom + over) return i;
            }
            return -1;
        }

        /// <summary>
        /// Sizes the tiles XAML lays out frame by frame (the library tile, a tile still waiting for its art) to where
        /// their growth has got to. The compositor moves them like any other tile; their content is XAML's, so their
        /// size is too. True while any of them is still changing.
        /// </summary>
        private bool SizeLaidOutTiles()
        {
            bool changing = false;
            foreach (var tile in _tiles)
            {
                if (tile.Cartridge != null || (tile.Art != null && tile.Plain == null)) continue;
                bool moving = tile.Focus.Moving(0.001);
                changing |= moving;
                double focus = moving ? tile.Focus.Now : tile.Focus.To;
                double width = tile.Compact.Width + (tile.Expanded.Width - tile.Compact.Width) * focus;
                double height = tile.Compact.Height + (tile.Expanded.Height - tile.Compact.Height) * focus;
                FrameworkElement sized = tile.Plain ?? tile.Root;
                if (tile.DrawnWidth != width || sized.Width != width) sized.Width = tile.DrawnWidth = width;
                if (tile.DrawnHeight != height || sized.Height != height) sized.Height = tile.DrawnHeight = height;
            }
            return changing;
        }

        private void OnLaidOutTilesFrame(object? sender, object args)
        {
            long t = FrameProbe.Stamp();
            if (!_homePresenting || !SizeLaidOutTiles()) StopHomeRowMotion();
            FrameProbe.AddWorkSince("row", t);
        }

        private void StopHomeRowMotion()
        {
            if (!_sizingTiles) return;
            CompositionTarget.Rendering -= OnLaidOutTilesFrame;
            _sizingTiles = false;
        }

        private bool _touchScrolling;

        private void RowHost_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _touchScrolling = true;
            _scrollTarget = _scroll.Now;
        }

        private void RowHost_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (!_homePresenting) return;
            _touchScrolling = true;
            _scrollTarget = ScrollStop(_scrollTarget - e.Delta.Translation.X);
            // Touch follows the finger immediately, the ring with it (MoveHomeRow); the tiles keep easing.
            LayoutHomeRow();
        }

        // ── Quick Resume on Home ────────────────────────────────────────

        /// <summary>Unselected cards: the game still running gets a green edge, the rest none.</summary>
        private static Brush RestBorder(GameRunState state) =>
            state == GameRunState.Running ? new SolidColorBrush(Palette.Alpha(Palette.Accent, 0x99)) : NoRing;

        private bool StripVisible => _qrCards.Count > 0;

        private static double GroupGap => Metrics.HomeRow.GroupGap;

        /// <summary>The extra gap before tile <paramref name="i"/>: a group's gap where one starts, none elsewhere.</summary>
        private double GapBefore(int i) => i > 0 && Array.IndexOf(_groupStarts, i) >= 0 ? GroupGap : 0;
        private StackPanel? _qrLabel;
        private TextBlock? _jumpLabel;

        private static SolidColorBrush Green => Palette.AccentBrush;

        /// <summary>State badge on individual Quick Resume covers.</summary>
        private static double RunBadgeInset => 8;

        private static Border RunBadge(Game g)
        {
            bool running = HomeFeed.RunState(g) == GameRunState.Running;
            var icon = new FontIcon
            {
                Glyph = running ? "\uE768" : "\uE769", FontSize = TypeRamp.Caption,
                Foreground = running ? Green : new SolidColorBrush(Palette.Text),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock
            {
                Text = running ? L10n.Get("Running") : L10n.Get("Suspended"), FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold,
                Foreground = new SolidColorBrush(Palette.Text), TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(label, 1);
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(RunBadgeInset),
                CornerRadius = Shape.CornerLarge, Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(Palette.Alpha(Palette.SurfaceSunken, 0xDF)),
                Child = new Grid
                {
                    ColumnSpacing = 5,
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Auto },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    },
                    Children = { icon, label },
                },
            };
        }

        /// <summary>Standalone heading; the grouped row draws its own labels when Quick Resume or a plugin's shelf shares it.</summary>
        public void UpdateJumpLabel() =>
            JumpLabel.Visibility = SettingsStore.Data.MinimalHomeUi || _model.Grouped || (!DockLayout && !RowLayout && _qrCards.Count > 0)
                ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Show the two section headings above the covers in Row layout.</summary>
        private void UpdateGroupDecor()
        {
            bool on = _model.Grouped;
            if (_qrLabel == null)
            {
                var heading = new SolidColorBrush(Palette.TextSecondary);
                _qrLabel = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    IsHitTestVisible = false,
                    Children =
                    {
                        new Border
                        {
                            Width = 6, Height = 6, CornerRadius = Shape.PillCorner(6), Background = Green,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new TextBlock { Text = L10n.Get("QuickResume"), FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = heading },
                    },
                };
                _jumpLabel = new TextBlock { Text = L10n.Get("JumpBackIn"), FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = heading, IsHitTestVisible = false };
                RowLabels.Children.Add(_qrLabel);
                _qrLabel.SizeChanged += (_, _) => LayoutHomeRow();
                RowLabels.Children.Add(_jumpLabel);
                // Its width matters when it leads the row (a plugin's shelf follows the games played last).
                _jumpLabel.SizeChanged += (_, _) => { if (_rowLabels.Length > 0) LayoutHomeRow(); };
            }
            var vis = on ? Visibility.Visible : Visibility.Collapsed;
            _qrLabel.Visibility = _jumpLabel!.Visibility = vis;
            PlaceShelfGroups();
            UpdateJumpLabel();
            RowHost.Height = on ? RowBaseHeight + GroupedRowExtraHeight : RowBaseHeight;
        }

        /// <summary>
        /// The row's groups after the tiles are built: where each starts (for the gaps) and, with plugins' shelves in the
        /// row, each group's label and the tiles it spans. Quick Resume's group leads, then the games played last ("Jump
        /// back in", left out when there are none), then each shelf under its own title. Without a plugin's shelf the
        /// row is grouped as it always was: Quick Resume's end is the one group start, and its two labels go by
        /// <see cref="MoveHomeRow"/>'s own binding.
        /// </summary>
        private void PlaceShelfGroups()
        {
            int inRow = _model.QuickResumeInRow;
            var shelves = _model.ShelfGroups;
            foreach (var label in _rowLabels) label.Element.Visibility = Visibility.Collapsed;
            _labelsAt = default;
            if (shelves.Count == 0)
            {
                _groupStarts = inRow > 0 ? new[] { inRow } : Array.Empty<int>();
                _rowLabels = Array.Empty<RowLabel>();
                if (_qrLabel != null) _qrLabel.Visibility = inRow > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_jumpLabel != null) _jumpLabel.Visibility = inRow > 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            var labels = new List<RowLabel>();
            if (inRow > 0) labels.Add(new RowLabel { Element = _qrLabel!, First = 0, Last = inRow - 1 });
            int recentEnd = shelves[0].Start;
            if (recentEnd > inRow) labels.Add(new RowLabel { Element = _jumpLabel!, First = inRow, Last = recentEnd - 1 });
            for (int i = 0; i < shelves.Count; i++)
            {
                if (i == _shelfLabels.Count)
                {
                    var made = new TextBlock
                    {
                        FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = new SolidColorBrush(Palette.TextSecondary),
                        IsHitTestVisible = false, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    made.SizeChanged += (_, _) => LayoutHomeRow();
                    RowLabels.Children.Add(made);
                    _shelfLabels.Add(made);
                }
                var shelf = shelves[i];
                _shelfLabels[i].Text = shelf.Title;
                labels.Add(new RowLabel { Element = _shelfLabels[i], First = shelf.Start, Last = shelf.Start + shelf.Count - 1 });
            }
            for (int i = shelves.Count; i < _shelfLabels.Count; i++) _shelfLabels[i].Visibility = Visibility.Collapsed;
            foreach (var label in labels) label.Element.Visibility = Visibility.Visible;
            if (_qrLabel != null && inRow == 0) _qrLabel.Visibility = Visibility.Collapsed;
            if (_jumpLabel != null && recentEnd <= inRow) _jumpLabel.Visibility = Visibility.Collapsed;
            _rowLabels = labels.ToArray();
            _groupStarts = labels.Where(l => l.First > 0).Select(l => l.First).ToArray();
        }

        /// <summary>
        /// Binds each group's label to its tiles, where that changed: the first group's stays at the row's start while its
        /// tiles are in view and leaves with its last (Lead), the last group's rides over its first tile until it reaches
        /// the row's start and stays there (Trail), and each between rides over its first tile, stays at the start, and
        /// leaves with its last (Between). Nothing is made on a press where nothing moved.
        /// </summary>
        private void BindRowLabels(HomeRowMotion motion)
        {
            for (int i = 0; i < _rowLabels.Length; i++)
            {
                var label = _rowLabels[i];
                if (label.Last >= _tiles.Count) continue;
                int how = i == _rowLabels.Length - 1 ? 2 : i == 0 ? 0 : 1;
                var bound = (_tiles[label.First].Part, _tiles[label.Last].Part, label.Element.ActualWidth, how);
                if (bound == label.Bound) continue;
                label.Bound = bound;
                switch (how)
                {
                    case 0: motion.Lead(label.Element, bound.Item2, bound.Item3); break;
                    case 1: motion.Between(label.Element, bound.Item1, bound.Item2, bound.Item3); break;
                    default: motion.Trail(label.Element, bound.Item1); break;
                }
            }
        }

        /// <summary>Rebuild the strip and the hero button (game started/closed, suspended/resumed).</summary>
        private void RefreshQuickResumeUi()
        {
            if (!_homePresenting) return;
            var games = HomeFeed.QuickResumeGames();
            var keys = string.Join("|", games.Select(g => g.Key + ":" + HomeFeed.RunState(g)));
            if (RowLayout)
            {
                if (_qrCards.Count > 0 || QrStrip.Visibility == Visibility.Visible) BuildStrip(new List<Game>());
                if (keys != (string?)QrStrip.Tag) { QrStrip.Tag = keys; _qrMembers = null; _host.Rebuild(); } // badges follow the state
                UpdatePlayButton();
                UpdateHeroMeta();
                return;
            }
            if (keys != (string?)QrStrip.Tag)
            {
                bool membersChanged = string.Join("|", games.Select(g => g.Key)) != _qrMembers;
                QrStrip.Tag = keys;
                _qrMembers = string.Join("|", games.Select(g => g.Key));
                BuildStrip(games);
                if (membersChanged) _host.Rebuild(); // games in Quick Resume leave "Jump back in" (and come back)
            }
            UpdatePlayButton();
            UpdateHeroMeta();
        }

        private void BuildStrip(List<Game> games)
        {
            QrStrip.Children.Clear();
            QrDockList.Children.Clear();
            _qrCards.Clear();
            _model.ShowQuickResume(games);
            _qrClipPlayer?.Stop();
            _qrClips.Clear();
            _qrStates.Clear();
            // The panel or the strip, whichever of Quick Resume's shelves shows for these games where they go now.
            bool dock = _model.ShelfShows(HomeShelves.QuickResumeDock, games.Count);
            bool strip = _model.ShelfShows(HomeShelves.QuickResumeStrip, games.Count);
            if (!dock && !strip)
            {
                QrStrip.Visibility = Visibility.Collapsed;
                QrStripRow.Visibility = Visibility.Collapsed;
                QrDock.Visibility = Visibility.Collapsed;
                DockScrim.Opacity = 0;
                UpdateJumpLabel();
                CompactHero(false);
                _model.HeroFromQuickResume = false;
                if (StripHasCursor) _host.MoveCursor(_regions.Main);
                return;
            }
            QrStrip.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
            QrStripRow.Visibility = QrStrip.Visibility;
            QrDock.Visibility = dock ? Visibility.Visible : Visibility.Collapsed;
            DockScrim.Opacity = dock ? 1 : 0;
            if (dock) FitDock();
            CompactHero(!dock); // the panel sits beside the hero, so it doesn't need the room
            var host = dock ? QrDockList : QrStrip;
            if (dock)
            {
                long held = QuickResume.Games.Sum(x => x.CommitBytes);
                QrDockInfo.Text = L10n.Format(games.Count == 1 ? "OneGame" : "GameCount", games.Count) + (held > 0 ? L10n.Format("0GB", (held / 1073741824.0).ToString("0.0")) : "");
            }
            foreach (var g in games)
            {
                var state = HomeFeed.RunState(g);
                var entry = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key);
                var thumb = new Border { Width = dock ? 88 : 72, Height = dock ? 50 : 40, CornerRadius = Shape.CornerSmall, Background = new SolidColorBrush(Palette.ArtPlaceholder) };
                // The clip (first frame, plays when highlighted); without one, the game's art.
                var sheet = SettingsStore.Data.ClipsOnHome ? ClipSheet.Ready(entry?.Clip) : null;
                ImageBrush? sheetBrush = null;
                if (sheet != null) thumb.Background = sheetBrush = sheet.CreateBrush();
                else if (SettingsStore.Data.ClipsOnHome && entry?.Clip != null)
                {
                    _ = ClipSheet.LoadAsync(entry.Clip).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (t.Result != null) { QrStrip.Tag = null; RefreshQuickResumeUi(); } // rebuild with the clip
                    }), TaskScheduler.Default);
                }
                if (sheet == null)
                {
                    thumb.Height = thumb.Width / ArtworkService.LandscapeAspect;
                    _ = LoadArtAsync(g, ArtKind.Landscape, 240, source =>
                        thumb.Background = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill });
                }
                string sub = state == GameRunState.Running ? "● " + L10n.Get("Running") : SuspendedAgo(entry?.At ?? DateTime.Now);
                var card = new Border
                {
                    // Panel cards use the row's look: rounded like its tiles, the same white ring when selected.
                    CornerRadius = Shape.CornerXL, Padding = dock ? new Thickness(4) : new Thickness(4, 4, 14, 4), BorderThickness = Shape.FocusRingThicknessLarge, BorderBrush = RestBorder(state),
                    Background = new SolidColorBrush(Palette.LightAt(dock ? Theming.Opacity.Subtle : Theming.Opacity.Fill)),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        Children =
                        {
                            thumb,
                            new StackPanel
                            {
                                VerticalAlignment = VerticalAlignment.Center, Spacing = 1,
                                Children =
                                {
                                    new TextBlock { Text = g.Name, FontSize = dock ? TypeRamp.Body : TypeRamp.BodySmall, FontWeight = TypeRamp.Bold, MaxWidth = dock ? 170 : 180, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = dock ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap, MaxLines = dock ? 2 : 1 },
                                    new TextBlock { Text = sub, FontSize = TypeRamp.Label, Foreground = state == GameRunState.Running ? Palette.AccentBrush : new SolidColorBrush(Palette.TextSecondary) },
                                },
                            },
                        },
                    },
                };
                int index = _qrCards.Count;
                card.Tapped += (_, _) =>
                {
                    if (StripHasCursor && _model.QuickResumeIndex == index) StripActivate();
                    else { _model.Run(HomeViewModel.QuickResumeSelect, index); _host.MoveCursor(CardsRegion); }
                };
                _qrCards.Add((g, card));
                if (sheet != null && sheetBrush != null) _qrClips[card] = (thumb, sheetBrush, sheet);
                _qrStates.Add(state);
                host.Children.Add(card);
            }
            // The heading's rule counts the cards, so it is settled once they are in: asked earlier it saw none and
            // showed the heading above a strip that was only being built again.
            UpdateJumpLabel();
            RefreshStripRing();
        }

        private bool _heroCompact;

        /// <summary>Make room for the strip: the hero moves up and its logo area gets a little smaller.</summary>
        // The framed card's squeeze (FitHero): the lines under the card hidden for its room, the source pill hidden
        // because it doesn't fit on the card; whether the friends' line has something to show; the meta line's height.
        private bool _heroLinesHidden, _heroPillHidden, _heroFriendLine;
        private double _heroLineHeight = 24;

        private void CompactHero(bool compact)
        {
            _heroCompact = compact;
            FitHero();
        }

        /// <summary>
        /// Size Home's artwork and the hero text above the game row for the screen. Home is designed for a screen 720
        /// high. A shorter one (an ultrawide scaled up, a larger Interface size) would push the text into the row, so
        /// it gives up what it is short by: first the space above the text, then logo height, then line spacing.
        /// </summary>
        private void FitHero()
        {
            double width = Root.ActualWidth, height = Root.ActualHeight;
            if (width <= 0 || height <= 0) return;
            // The banner follows the width it is drawn across: the backdrop's, narrower than the window in a theme that
            // puts it beside its tabs (Blades), so the art shows whole there too.
            var backdrop = HeroHost.Parent as FrameworkElement;
            double across = backdrop is { ActualWidth: > 0 } ? backdrop.ActualWidth : width;
            // Framed (Blades), the card and its tinted background fill all of Home; otherwise the banner is as tall as
            // BannerFit makes it.
            HeroHost.Height = _framedArt && backdrop is { ActualHeight: > 0 } ? backdrop.ActualHeight : BannerFit.Height(across, height);

            double top = _heroCompact ? 84 : 124, spacing = _heroCompact ? 8 : 12, logo = _heroCompact ? 92 : 120;
            double fontSize = _heroCompact ? TypeRamp.Spotlight : TypeRamp.Hero, lineHeight = _heroCompact ? 44 : 52;
            double shortBy = Math.Max(0, InterfaceScale.DesignHeight - height);
            double fromTop = Math.Min(shortBy, top - 72);
            shortBy -= fromTop;
            double fromLogo = Math.Min(shortBy, logo - 56);
            shortBy -= fromLogo;
            double fromSpacing = Math.Min(shortBy / 4, spacing - 4); // four gaps between the hero's lines
            logo -= fromLogo;

            double gap = spacing - fromSpacing;
            if (_framedArt)
            {
                // The logo on the card's lower left, the line and the buttons under the card. The lines under it: the meta
                // line, the friends' line when it shows, then the buttons (46 tall, 6 below the line above them).
                // The line's height while it shows; kept for when it is hidden, so the choice below doesn't flip with it.
                if (HeroMeta.ActualHeight > 0) _heroLineHeight = HeroMeta.ActualHeight;
                double line = _heroLineHeight;
                double buttons = gap + 6 + 46;
                double under = line + (_heroFriendLine ? line + gap : 0) + buttons;
                var (cardWidth, cardHeight) = FitFramedArt(across, height, under);
                // A short Home (a larger Interface size) with Quick Resume's strip leaves the card almost no room: under
                // HomeFramedArt.LinesFloor the lines under the card give way and the card takes their room.
                bool heldShort = cardWidth < across - 2 * HomeFramedArt.Side - 0.5;
                bool hideLines = HomeFramedArt.LinesGiveWay(cardHeight, heldShort);
                if (hideLines) (cardWidth, cardHeight) = FitFramedArt(across, height, buttons);
                if (hideLines != _heroLinesHidden)
                {
                    _heroLinesHidden = hideLines;
                    // Kept in the panel (its margin is what puts the buttons under the card), with no height.
                    HeroMeta.MaxHeight = hideLines ? 0 : double.PositiveInfinity;
                    HeroFriendActivity.Visibility = _heroFriendLine && !hideLines ? Visibility.Visible : Visibility.Collapsed;
                }
                double cardBottom = HomeFramedArt.Top + cardHeight;
                // The logo sits on the card, so a small card (16:9 art held short) gets a smaller logo.
                logo = HomeFramedArt.LogoHeight(logo, cardHeight);
                HeroLogo.MaxWidth = HomeFramedArt.LogoWidth(cardWidth);
                // The source pill sits on the card above the logo; on a card too short for both it is hidden, so it
                // never rides up into the header.
                bool pillWanted = !SettingsStore.Data.MinimalHomeUi;
                _heroPillHidden = pillWanted && !HomeFramedArt.PillFits(cardHeight, logo, HeroSourcePill.Height + gap);
                HeroSourcePill.Visibility = pillWanted && !_heroPillHidden ? Visibility.Visible : Visibility.Collapsed;
                double pill = HeroSourcePill.Visibility == Visibility.Visible ? HeroSourcePill.Height + gap : 0;
                double logoTop = cardBottom - HomeFramedArt.LogoAbove - logo;
                HeroPanel.Margin = new Thickness(HomeFramedArt.Side + HomeFramedArt.LogoInset, logoTop - pill, 0, 0);
                HeroMeta.Margin = new Thickness(0, HomeFramedArt.LogoAbove + HomeFramedArt.BelowCard - gap, 0, 0);
            }
            else
            {
                HeroPanel.Margin = new Thickness(64, top - fromTop, 0, 0);
                HeroMeta.Margin = new Thickness(0);
                // What a framed card held back (a theme switched away from it) comes back.
                if (_heroLinesHidden)
                {
                    _heroLinesHidden = false;
                    HeroMeta.MaxHeight = double.PositiveInfinity;
                    HeroFriendActivity.Visibility = _heroFriendLine ? Visibility.Visible : Visibility.Collapsed;
                }
                if (_heroPillHidden)
                {
                    _heroPillHidden = false;
                    HeroSourcePill.Visibility = SettingsStore.Data.MinimalHomeUi ? Visibility.Collapsed : Visibility.Visible;
                }
                HeroLogo.MaxWidth = HomeFramedArt.BannerLogoWidth;
            }
            HeroPanel.Spacing = gap;
            HeroLogoBox.Height = logo;
            HeroLogo.MaxHeight = logo;
            HeroTitle.FontSize = fontSize;
            HeroTitle.LineHeight = lineHeight;
            HeroTitle.MaxLines = logo >= lineHeight * 2 ? 2 : 1;
        }

        /// <summary>
        /// Coming back to Home with games in Quick Resume: the hero shows the last one (the game still running,
        /// otherwise the most recently suspended) with Resume / Return to game selected, so A puts you back in.
        /// </summary>
        public void FocusLastQuickResume()
        {
            if (!_host.IsShowing(this) || _host.PageOrMenuOpen) return;
            // Focus starts on the game's card (not the button), so Left / Right browse games right away;
            // the hero above shows it with Resume, and A resumes.
            _heroKey = null;
            if (RowLayout)
            {
                if (_model.QuickResumeInRow == 0) return;
                _model.Run(HomeViewModel.Select, 0);
                _host.MoveCursor(_regions.Main);
            }
            else
            {
                if (_qrCards.Count == 0) return;
                _model.Run(HomeViewModel.QuickResumeSelect, 0);
                _host.MoveCursor(CardsRegion);
            }
        }

        /// <summary>"Suspended 2 h 05 ago" under a Quick Resume card, in the language in use.</summary>
        private static string SuspendedAgo(DateTime at)
        {
            var t = DateTime.Now - at;
            if (t.TotalMinutes < 1) return L10n.Get("Suspended") + " " + L10n.Get("JustNow");
            return L10n.Format("Suspended0Ago", t.TotalHours >= 1
                ? L10n.Format("DurationHoursMinutes", (int)t.TotalHours, t.Minutes)
                : L10n.Format("DurationMinutes", (int)t.TotalMinutes));
        }

        /// <summary>A new accent or highlight: the running game's card edge is a see-through copy of the accent, so it's
        /// painted again (everything else here uses the shared brushes, which follow by themselves).</summary>
        private void OnColorsChanged()
        {
            bool strip = StripHasCursor;
            for (int i = 0; i < _qrCards.Count && i < _qrStates.Count; i++)
                if (!(strip && i == _model.QuickResumeIndex)) _qrCards[i].Card.BorderBrush = RestBorder(_qrStates[i]);
        }

        private void RefreshStripRing()
        {
            bool strip = StripHasCursor;
            for (int i = 0; i < _qrCards.Count; i++)
            {
                bool on = strip && i == _model.QuickResumeIndex;
                _qrCards[i].Card.BorderBrush = on ? RingBrush : RestBorder(_qrStates[i]);
                if (on) _qrCards[i].Card.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.5, HorizontalAlignmentRatio = 0.5 });
            }
            // The highlighted card plays its clip; the others show their first frame.
            var focused = _homePresenting && strip && _model.QuickResumeIndex < _qrCards.Count ? _qrCards[_model.QuickResumeIndex].Card : null;
            if (focused != null && _qrClips.TryGetValue(focused, out var c))
                (_qrClipPlayer ??= new SheetPlayer(DispatcherQueue)).Play(c.Thumb, c.Brush, c.Sheet, loop: false);
            else _qrClipPlayer?.Stop();
        }

        /// <summary>
        /// The panel must end above the row's big focused tile (it grows up out of the row), so its list gets
        /// the height that's left and scrolls if there are more games than that.
        /// </summary>
        private int _fitTries;
        private bool _fadeHooked;

        /// <summary>Fade the bottom while more games are below.</summary>
        private void UpdateDockFade() =>
            QrDockFade.Visibility = QrDockScroll.ScrollableHeight > 1 && QrDockScroll.VerticalOffset < QrDockScroll.ScrollableHeight - 1 ? Visibility.Visible : Visibility.Collapsed;

        private void FitDock()
        {
            if (_rowAway)
            {
                FitDockInPlace();
                return;
            }
            try
            {
                var rowTop = RowHost.TransformToVisual(HomeView).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                // Bottom alignment grows upward; top alignment grows downward. Both bounds use the ring
                // inset, so the dock is kept clear of the focused tile and its ring in either mode.
                double bigTileBound = _tileAlignTop
                    ? rowTop + RingPad + FocusH + RingPad
                    : rowTop + RowHost.Height - RingPad - FocusH - RingPad;
                var listTop = QrDockScroll.TransformToVisual(HomeView).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                if (rowTop <= 0 || listTop <= 0)
                {
                    if (++_fitTries < 20) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitDock); // not laid out yet
                    return;
                }
                _fitTries = 0;
                QrDockScroll.MaxHeight = Math.Max(80, bigTileBound - 14 - listTop);
                if (!_fadeHooked)
                {
                    _fadeHooked = true;
                    QrDockScroll.ViewChanged += (_, _) => UpdateDockFade();
                    QrDockScroll.SizeChanged += (_, _) => UpdateDockFade();
                    QrDockList.SizeChanged += (_, _) => UpdateDockFade();
                }
                UpdateDockFade();
            }
            catch { }
        }

        /// <summary>The cursor is on the strip's or the panel's cards.</summary>
        private bool StripInput(PadButton b)
        {
            if (DockLayout)
            {
                switch (b)
                {
                    case PadButton.Up:
                        if (_model.Run(HomeViewModel.QuickResumePrevious)) _host.MoveCursor(_regions.Dock);
                        else _host.Leave(b);
                        break;
                    case PadButton.Down:
                        if (_model.Run(HomeViewModel.QuickResumeNext)) _host.MoveCursor(_regions.Dock);
                        else _host.Leave(b);
                        break;
                    case PadButton.Left or PadButton.B: _host.Leave(b); break;
                    case PadButton.A: StripActivate(); break;
                    case PadButton.X: StripClose(); break;
                    case PadButton.Y: StripSuspend(); break;
                }
                return true;
            }
            switch (b)
            {
                case PadButton.Left:
                    if (_model.Run(HomeViewModel.QuickResumePrevious)) _host.MoveCursor(_regions.Strip);
                    break;
                case PadButton.Right:
                    if (_model.Run(HomeViewModel.QuickResumeNext)) _host.MoveCursor(_regions.Strip);
                    break;
                case PadButton.Up or PadButton.Down or PadButton.B: _host.Leave(b); break;
                case PadButton.A: StripActivate(); break;
                case PadButton.X: StripClose(); break;
                case PadButton.Y: StripSuspend(); break;
            }
            return true;
        }

        private void StripActivate() => _model.Run(HomeViewModel.QuickResumeOpen);

        /// <summary>X: close the card's game right away (running or suspended), after a warning about unsaved progress.</summary>
        private void StripClose() => _model.Run(HomeViewModel.QuickResumeClose);

        /// <summary>Y: suspend the card's game when it is the one running in the background.</summary>
        private void StripSuspend() => _model.Run(HomeViewModel.QuickResumeSuspend);

        /// <summary>Y suspends this game: a library game running in the background, not yet in Quick Resume. Apps aren't held by Quick Resume.</summary>
        private static bool CanSuspend(Game g) => !g.IsApp && HomeFeed.RunState(g) == GameRunState.Running;

        /// <summary>
        /// Suspend a game running in the background into Quick Resume, as Quick access's Suspend does: frozen and paged out,
        /// marked paused when Scarlett paused it on the way Home. Home then shows it in Quick Resume, with a toast saying how
        /// much memory it freed. Does nothing for a game that isn't running or is already suspended.
        /// </summary>
        private void SuspendFromHome(Game g)
        {
            if (!CanSuspend(g) || ThemePreview.Holds(PreviewGate.Suspend)) return;
            bool paused = _feed.PausedKey == g.Key;
            var error = QuickResume.Suspend(g, paused);
            if (error != null) { _host.ShowToast(L10n.Format("CantSuspend0", error), NoticeKind.Error); return; }
            if (paused) _feed.PausedKey = null;
            DebugLogger.Log($"[Home] suspended {g.Name} from Home");
            RefreshQuickResumeUi();
            var freed = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key)?.FreedBytes ?? 0;
            _host.ShowToast(freed > 0
                ? L10n.Format("0Suspended1GBOfMemoryFreed", g.Name, freed / 1073741824.0)
                : L10n.Format("0Suspended", g.Name));
        }

        /// <summary>Close a running or suspended game right away, after a warning about unsaved progress.</summary>
        private void CloseGameWithWarning(Game g)
        {
            if (HomeFeed.RunState(g) == GameRunState.Closed || ThemePreview.Holds(PreviewGate.Close)) return;
            _host.Confirm(PanelSide.Full, L10n.Format("Close0ClosesRightAwayAnything", g.Name), L10n.Get("CloseGame"), async () =>
            {
                if (QuickResume.Games.FirstOrDefault(x => x.Key == g.Key) is { } entry)
                {
                    if (!await QuickResume.ForceCloseSuspendedAsync(entry)) { _host.ShowToast(L10n.Format("WindowsDidntLetScarlettClose0", g.Name), NoticeKind.Error); return; }
                }
                else GameSession.ForceClose(g);
                _host.ShowToast(L10n.Format("0Closed", g.Name));
                _ = Task.Delay(800).ContinueWith(_ => DispatcherQueue.TryEnqueue(RefreshQuickResumeUi));
            });
        }

        /// <summary>The main action for a game, by its state: return to it, resume it, or start it.</summary>
        private async Task PlayByStateAsync(Game g)
        {
            HomeFeed.ConfirmOpen(); // ended since Home showed it: started as usual below
            // A theme preview returns to nothing and wakes nothing (nor suspends the game behind Home on the way); a closed
            // game's page still opens, and its Play is held there.
            if (HomeFeed.RunState(g) != GameRunState.Closed && ThemePreview.Holds(PreviewGate.Resume)) return;
            switch (HomeFeed.RunState(g))
            {
                case GameRunState.Running:
                    if (_feed.TryReturnToRunning(g)) break;
                    DebugLogger.Log($"[Home] {g.Name} has no window left: opening its page to start it");
                    _host.OpenGame(g);
                    break;
                case GameRunState.Suspended:
                    await _host.ResumeSuspendedAsync(g); // suspends the game running behind Home first, when Settings say so
                    break;
                default:
                    _host.OpenGame(g);
                    break;
            }
        }

        /// <summary>The hero's main button follows the focused game's state.</summary>
        private void UpdatePlayButton()
        {
            if (HeroGame is not Game g) return;
            var state = HomeFeed.RunState(g);
            ShowPlay(state switch { GameRunState.Running => L10n.Get("ReturnToGame"), GameRunState.Suspended => L10n.Get("Resume"), _ => L10n.Get("Play") },
                running: state == GameRunState.Running);
        }

        /// <summary>
        /// The main button's label and colour, written only when they change. Every press along the row asks for them,
        /// and a new brush or a label set twice cost the next frame a redraw of the button for nothing.
        /// </summary>
        private void ShowPlay(string label, bool running)
        {
            if (PlayLabel.Text != label) PlayLabel.Text = label;
            SolidColorBrush brush = running ? Palette.AccentBrush : PrimaryBrush();
            if (!ReferenceEquals(PlayButton.Background, brush)) PlayButton.Background = brush;
        }

        private SolidColorBrush PrimaryBrush()
        {
            if (_playBrush == null || _playBrush.Color != Palette.ButtonPrimary) _playBrush = new SolidColorBrush(Palette.ButtonPrimary);
            return _playBrush;
        }

        // ── Art ─────────────────────────────────────────────────────────

        private async Task LoadCartridgeAsync(Game g, Action<ImageSource> apply)
        {
            void Show(string path) => DispatcherQueue.TryEnqueue(() =>
            {
                try { apply(new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 600 }); }
                catch (Exception ex) { DebugLogger.Log($"[Shell] cartridge load failed for {g.Key}: {ex.Message}"); }
            });
            // While the art downloads, the cartridge shows with the game's name on its label.
            if (await ArtworkService.CartridgeAsync(g, early: Show) is string path) Show(path);
        }

        private async Task LoadArtAsync(Game g, ArtKind kind, int decodeWidth, Action<ImageSource> apply, ArtKind? fallback = null)
        {
            var path = await ArtworkService.GetAsync(g, kind);
            if (path == null && fallback != null) path = await ArtworkService.GetAsync(g, fallback.Value);
            if (path == null) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                try { apply(new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = decodeWidth }); }
                catch (Exception ex) { DebugLogger.Log($"[Shell] art load failed for {g.Key}: {ex.Message}"); }
            });
        }

        private static string Ago(long unix) => RelativeTime.Ago(unix);

        // ── Another layout (development themes) ────────────────────────

        /// <summary>Home's model, for a layout drawn from its feeds and actions.</summary>
        internal HomeViewModel Model => _model;

        /// <summary>
        /// Under a layout without the row, the element that stands in for it where the welcome tour points at the row
        /// (the layout's list of games); null under Scarlett Default, where the tour points at the row itself.
        /// </summary>
        internal FrameworkElement? RowStandIn => _rowAway ? _main?.Element : null;

        /// <summary>
        /// Home is now drawn from <paramref name="arranged"/> (the shell drew it again for a development theme switch).
        /// Home takes its new hero stack, and under a layout other than Scarlett Default's its regions and moves; the
        /// row's tiles let go of their art, and Home is built again for the new layout: Scarlett Default's row from
        /// scratch, or just the hero for a layout that leaves the row out.
        /// </summary>
        internal void UseLayout(ArrangedHome arranged)
        {
            bool other = !arranged.ScarlettDefaults && arranged.Layout != null;
            _layout = other ? arranged.Layout : null;
            _tileAlignTop = HomeRow(arranged.Layout?.Plan)?.TileAlignTop == true;
            UseRegions(arranged.Layout);
            _main = other && _regions.Main != null ? _layout!.Region(_regions.Main) : null;
            // Parent can stay null until Home is attached to the visual tree; the resolved plan says whether the row exists.
            _rowAway = other && !HomeLayout.HasNativeRow(_layout!.Plan);
            _ui.HeroPanel = arranged.Hero;
            if (_rowAway && !_dockSizeHooked)
            {
                // The panel's list fits the place the layout gives the panel, which changes as the lines above it do.
                _dockSizeHooked = true;
                QrDock.SizeChanged += (_, _) => { if (_rowAway && QrDock.Visibility == Visibility.Visible) FitDock(); };
            }

            StopHomeRowMotion();
            foreach (var t in _tiles)
            {
                RowCanvas.Children.Remove(t.Root);
                if (t.GlowHost != null) RowCanvas.Children.Remove(t.GlowHost);
                CloseTile(t);
            }
            _tiles.Clear();
            _labelsAt = default;
            foreach (var label in _rowLabels) label.Bound = default;
            _rowSnap = true;
            ForgetHero();
            FitHero();
            if (QrDock.Visibility == Visibility.Visible) FitDock();
            _homeDirty = true;
            if (_homePresenting)
            {
                RebuildHome();
                RefreshStripRing();
            }
        }

        /// <summary>
        /// Where the cursor is on Home, to put it back once Home is drawn again: the ID of the region it is on, its place
        /// there (the hero's buttons), and the game it is on (its focus ID).
        /// </summary>
        internal (string? Region, int Place, string? Item) SaveCursor()
        {
            var (region, place) = _host.Cursor(this);
            return (region, place, FocusId);
        }

        /// <summary>
        /// Where the cursor goes after Home was drawn again: on the same game, in the region with the same ID when the
        /// new layout has it showing, otherwise where the layout starts; on the hero's buttons, at the same place while
        /// it is there.
        /// </summary>
        internal FocusSpot RestoreCursor(string? regionId, int place, string? item)
        {
            string? region = regionId != null && Focus.Region(regionId) != null && Focus.Takes(new MoveTarget(regionId)) ? regionId : null;
            region ??= Focus.Start ?? _regions.Main ?? "";
            bool cards = _regions.IsQuickResume(region);
            if (cards && _model.QuickResume.Count == 0)
            {
                region = _regions.Main ?? region;
                cards = false;
            }

            if (item != null)
            {
                if (cards)
                {
                    int card = -1;
                    for (int i = 0; i < _model.QuickResume.Count; i++)
                        if (_model.QuickResume[i].Key == item) card = i;
                    if (card >= 0 && card != _model.QuickResumeIndex) _model.Run(HomeViewModel.QuickResumeSelect, card);
                }
                else
                {
                    int tile = item == HomeViewModel.LibraryTileId ? _model.Games.Count : -1;
                    for (int i = 0; i < _model.Games.Count && tile < 0; i++)
                        if (_model.Games[i].Key == item) tile = i;
                    if (tile >= 0 && tile != _model.Index) _model.Run(HomeViewModel.Select, tile);
                }
            }
            if (region != _regions.Buttons || place >= Focus.Places(region)) place = 0;
            return new FocusSpot(false, region, place);
        }

        /// <summary>
        /// A press while Home is drawn from a layout other than Scarlett Default's. Its games (the row, or a list of them)
        /// run the presses along their axis through their bound <c>previous</c> and <c>next</c>; any other region the layout
        /// draws itself (a carousel or list of Quick Resume's games, any other list, carousel or button) steps and leaves as
        /// a tab's does (<see cref="DrawnRegions.Press"/>). A, X, Y and ≡ on such a region were run by the shell when it
        /// binds them (<see cref="RenderedLayout.Press"/>), so here they do nothing. The hero's buttons and Quick
        /// Resume's own strip and panel keep Home's own handling inside them. A press a region can't use
        /// goes where the layout's named moves say (through the shell's cursor), and on from the frame's content when the
        /// layout names none: Up to the header.
        /// </summary>
        private bool LayoutInput(PadButton b)
        {
            var (from, hero) = _host.Cursor(this);
            if (from == null) return true;
            bool move = Scarlett.Layout.FocusManager.MoveOf(b) != null;
            if (from == _regions.Buttons)
            {
                // Between Play, Options and Game preset as today; A, Y and the rest as today.
                if (b == PadButton.Left && hero > 0) { _host.MoveCursor(from, hero - 1); return true; }
                if (b == PadButton.Right && hero < HeroButtonCount - 1) { _host.MoveCursor(from, hero + 1); return true; }
                if (!move) return HeroInput(b, hero);
            }
            else if (from != _regions.Main && _layout!.Region(from) is { Plan.Generic: true } generic)
            {
                // Any other region the layout draws itself steps and leaves as it does on a tab. What it leaves to the
                // screen does nothing on Home, except B, which goes on as the back move.
                if (!DrawnRegions.Press(_host, from, generic, b) && move) _host.Leave(b);
                return true;
            }
            else if (from == _regions.Main && _layout!.Region(from) is { } drawn)
            {
                string? step = _regions.Inside(from, b);
                if (step != null && drawn.Run(step))
                {
                    OnHomeFocusChanged();
                    return true;
                }
                if (step == null && !move)
                {
                    // Home's own row placed by another layout isn't one the layout draws, so the shell left its A, X
                    // and Y to Home: they run its bound actions here, as before.
                    if (!drawn.Plan.Generic)
                        switch (b)
                        {
                            case PadButton.A: drawn.Run("activate"); break;
                            case PadButton.Y: drawn.Run("y"); break;
                            case PadButton.X: drawn.Run("x"); break;
                        }
                    return true;
                }
            }
            else if (_regions.IsQuickResume(from))
            {
                // Quick Resume's own strip or panel: along the cards as today; A, Y and X as today.
                string? step = _regions.Inside(from, b);
                if (step == null && !move) return StripInput(b);
                if (step != null && _model.Run(step == "next" ? HomeViewModel.QuickResumeNext : HomeViewModel.QuickResumePrevious))
                {
                    _host.MoveCursor(from);
                    return true;
                }
            }
            _host.Leave(b);
            return true;
        }

        /// <summary>
        /// The panel under a layout without the row: its list gets the height the panel's place in the layout leaves
        /// below its heading, and scrolls when there are more games than that.
        /// </summary>
        private void FitDockInPlace()
        {
            if (QrDock.Parent == null || QrDock.ActualHeight <= 0) return; // laid out later: its SizeChanged fits it then
            try
            {
                double listTop = QrDockScroll.TransformToVisual(QrDock).TransformPoint(new Point(0, 0)).Y;
                QrDockScroll.MaxHeight = Math.Max(80, QrDock.ActualHeight - listTop);
            }
            catch (ArgumentException) { return; } // not in the tree yet
            if (!_fadeHooked)
            {
                _fadeHooked = true;
                QrDockScroll.ViewChanged += (_, _) => UpdateDockFade();
                QrDockScroll.SizeChanged += (_, _) => UpdateDockFade();
                QrDockList.SizeChanged += (_, _) => UpdateDockFade();
            }
            UpdateDockFade();
        }
    }
}
