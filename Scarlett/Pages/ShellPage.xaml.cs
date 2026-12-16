using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.System;

namespace Scarlett.Pages
{
    /// <summary>
    /// The launcher: Home · Library · Game Pass · Store, switched with LB/RB.
    /// ≡ opens options for the selected game; View opens the System panel (power + settings).
    /// This file holds the frame and input routing; see ShellPage.Panels.cs, and Scarlett/Surfaces for the tabs, the game
    /// page, the loading screen, the Quick Resume screen, the game menu, the living room's menus, the panel stack, the
    /// Settings root, the welcome tour, ≡ Options with what its rows open, adding games, the sign-ins, the text entry page
    /// and the control switch with its window moved out.
    /// </summary>
    public sealed partial class ShellPage : UserControl
    {
        private readonly ControllerInput _input;
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(15) };
        // The header's tabs: each one's tap target and the icon in it, in the registry's order, and the dot under the current one.
        private readonly List<Border> _tabButtons = new();
        private readonly List<FrameworkElement> _tabIcons = new();
        private TabDot? _tabDot;
        private FrameworkElement[] _views = Array.Empty<FrameworkElement>();
        // One per view, in the same order, and one for the backdrop behind Home: shown and hidden on the compositor.
        private LayerFade[] _viewFades = Array.Empty<LayerFade>();
        // One per view: where XAML takes the view to be, for touches. A hidden view is far off to the side (TabFar), so
        // nothing in it can be touched. Its IsHitTestVisible would say the same, but changing that made XAML walk the
        // whole view (20 ms of every tab switch at low power), and raising the view over the others cost more still.
        // A view that hasn't been shown yet is the exception: it is in its place with IsHitTestVisible off, changed
        // once when it first comes up. Off to the side, a grid that only makes the tiles in view (CoverGrid) made
        // none when the tab was laid out ahead (WarmTabs), and the Library opened empty.
        private TranslateTransform[] _viewShifts = Array.Empty<TranslateTransform>();
        private const double TabFar = 100000;
        // What the views were last given, kept here so a tab switch writes only what changes, and only to the views
        // involved: every read or write of a XAML property is a call into Windows, and a switch used to make a few of
        // them for every view. Only ShowTab, TabFadedOut and the warm-up (LayOutView) change these properties.
        private bool[] _viewLaidOut = Array.Empty<bool>();   // Visibility is Visible
        private bool[] _viewAway = Array.Empty<bool>();      // _viewShifts[i].X is TabFar
        private bool[] _viewTouchable = Array.Empty<bool>(); // IsHitTestVisible
        // The tab whose icon is at full strength (-1: none yet), and PlainBackdrop's Opacity.
        private int _tabLit = -1;
        private double _plainOpacity;

        private LayerFade? _homeBackdropFade;
        private bool _shellActive, _launcherForeground;
        private bool LauncherIsActive => _shellActive && _launcherForeground;

        public event EventHandler? ExitToDesktopRequested;

        /// <summary>
        /// The Library, Game Pass, Store and Friends clear the shell's header and hints by the theme's
        /// <c>shell.contentTop</c> and <c>shell.contentBottom</c> (76 and 52 in Scarlett Default, as these margins were in
        /// ShellPage.xaml), so a theme that moves the header still gets them out from under it. Read when the page is built.
        /// </summary>
        private void PlaceTabViews()
        {
            double top = Theming.Metrics.Shell.ContentTop, bottom = Theming.Metrics.Shell.ContentBottom;
            LibraryView.Margin = new Thickness(48, top + 4, 48, bottom);
            GamePassView.Margin = new Thickness(32, top, 32, bottom);
            StoreView.Margin = new Thickness(32, top, 32, bottom);
            FriendsView.Margin = new Thickness(48, top + 4, 48, bottom);
        }

        /// <summary>
        /// Hangs the current tab's dot under the tabs' icons, or over them where the frame's tabStrip says <c>dot: above</c>
        /// (a tab bar at the bottom of the screen). Either way it takes no room, so LB and RB stay level with the icons.
        /// </summary>
        private void HangTabDot(LayoutPlan? frame)
        {
            bool above = frame?.Root.DescendantsAndSelf().Any(n => n.Type == ShellLayout.Tabs && n.DotAbove) == true;
            TabDotHost.VerticalAlignment = above ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            TabDotHost.Margin = above ? new Thickness(0, -TabDot.Size, 0, 0) : new Thickness(0, 0, 0, -TabDot.Size);
        }

        /// <summary>
        /// The launcher, built by MainWindow with the session it keeps (<see cref="ShellSession"/>): once at start-up, and
        /// again for each live rebuild in a new theme, from the same code, so a rebuilt page is the page start-up makes.
        /// </summary>
        internal ShellPage(ShellSession session)
        {
            _session = session;
            // Only the first page starts the services that outlive it (Quick Resume, downloads, power, the overlay...).
            bool first = !session.ServicesStarted;
            _homeFeed = session.HomeFeed;
            _libraryFeed = session.LibraryFeed;
            _storeFeed = session.StoreFeed;
            _gamePassFeed = session.GamePassFeed;
            _friendsFeed = session.FriendsFeed;
            _contributions = session.Contributions;
            InitializeComponent();
            PlaceTabViews();
            // The frame goes where Scarlett Default's layout puts it, first, before anything reads where its pieces are.
            _shellParts = new Dictionary<string, FrameworkElement>
            {
                [ShellLayout.Backdrop] = ShellBackdrop, [ShellLayout.Content] = ShellContent, [ShellLayout.Profile] = HeaderProfile,
                [ShellLayout.Downloads] = DownloadIndicator, [ShellLayout.Settings] = HeaderSettings, [ShellLayout.Power] = HeaderPower,
            };
            _shellSmart = new Dictionary<string, FrameworkElement>
            {
                [ShellLayout.Tabs] = HeaderTabs, [ShellLayout.Status] = BatteryPanel, [ShellLayout.Clock] = ClockText, [ShellLayout.Hints] = FooterHints,
                // A frame whose tab strip is drawn as blades places these in its place.
                [ShellLayout.Blades] = TabBladesHost,
            };
            // Every screen gets its layouts' tv variant on a living-room PC; the profile is read once, here.
            var shell = _shellArranged = ShellArrangement.Arrange(ShellFrame, _shellParts, _shellSmart,
                DeviceProfile.IsLivingRoom ? LayoutDevice.LivingRoom : LayoutDevice.Handheld);
            MakeFocus(shell.Layout?.Plan);
            FrameDrawn(shell.Layout);
            // Every other screen is arranged once, below, from the theme the frame and Home are drawn from at start (a
            // development theme in a Debug build) where it has a usable layout of its own, otherwise from Scarlett Default's.
            var layouts = _layouts = new LayoutSources(shell.ScarlettDefault, StartTheme(shell.ScarlettDefault));
            _panels = new PanelStack(PanelHost, Scrim, _surfaces, FocusTopScreen);
            // Panels and Settings are drawn from their layouts each time one opens; the layouts are resolved once, here.
            PanelArrangement.Resolve(layouts);
            _settings = new SettingsSurface(this, _panels, _contributions, SettingsArrangement.Resolve(layouts));
            _textEntry = new TextEntry(this, _settings);
            _controlSwitch = new ControlSwitchSurface(_surfaces, Root, () => Focus(FocusState.Programmatic));
            // The toast and its window are the session's: a toast outlives a rebuild.
            _notice = session.Notice(DispatcherQueue);
            _input = new ControllerInput(DispatcherQueue);
            _input.Pressed += OnPad;
            // Holding View and ≡ opens the recovery panel anywhere in the launcher (ShellPage.Recovery.cs).
            InitRecovery();
            // The screens show a PlayStation pad's own buttons while one is connected (Services\PadFace.cs).
            Lifetime.On(() => PadFace.Changed += OnPadFaceChanged, () => PadFace.Changed -= OnPadFaceChanged, "PadFace.Changed");
            ApplyButtonFaces();
            // Before the screens are made, so a changed setting is applied before they follow it.
            ApplyChangedSettings();
            // The feeds are the session's (made once, before the first page): they reach this page through these hooks, which
            // the teardown clears.
            session.ShowToast = ShowToast;
            session.LoadSteamSession = LoadSteamSessionAsync;
            session.GameMenuOverGame = () => GameMenuOverGame;
            session.CloseAllPanels = CloseAllPanels;
            Lifetime.Defer(() =>
            {
                session.ShowToast = null;
                session.LoadSteamSession = null;
                session.GameMenuOverGame = null;
                session.CloseAllPanels = null;
            }, "the session's hooks");
            // Each tab's parts and controls go where its layout puts them as soon as its model is made, before its code
            // uses any of them; a theme's own layout can bind the model's feeds and actions and its items' fields, which
            // are made only when the layout reads one.
            _gamePassSurface = new GamePassSurface(this, _gamePassFeed, _storeFeed, GamePassView, GpCountText, GpAllGames, GamePassSearch,
                GpShelves, GpSearchResults, GpLoading, GpLoadingSpinner, (model, items) =>
                    SurfaceArrangement.Arrange(GamePassLayout.Surface, layouts, GamePassLayout.Resolve, GamePassLayout.LastResort, GamePassView,
                        new SurfaceBinding
                        {
                            Model = model,
                            ItemsFrom = items,
                            Parts = new Dictionary<string, FrameworkElement>
                            {
                                [GamePassLayout.Title] = GpTitleText, [GamePassLayout.Count] = GpCountText, [GamePassLayout.AllGames] = GpAllGames,
                                [GamePassLayout.Results] = GpSearchResults, [GamePassLayout.Loading] = GpLoading,
                            },
                            Smart = new Dictionary<string, FrameworkElement> { [GamePassLayout.Search] = GamePassSearch, [GamePassLayout.Shelves] = GpShelves },
                            Dispatcher = DispatcherQueue,
                        }));
            _storeSurface = new StoreSurface(this, _storeFeed, StoreView, StoreHeaderTitle, StoreInfoText, StoreSearchFrame, StoreSearchBox, StoreShelves,
                (model, items) => SurfaceArrangement.Arrange(StoreLayout.Surface, layouts, StoreLayout.Resolve, StoreLayout.LastResort, StoreView,
                    new SurfaceBinding
                    {
                        Model = model,
                        ItemsFrom = items,
                        Parts = new Dictionary<string, FrameworkElement> { [StoreLayout.Title] = StoreHeaderTitle, [StoreLayout.Status] = StoreInfoText },
                        Smart = new Dictionary<string, FrameworkElement> { [StoreLayout.Search] = StoreSearchFrame, [StoreLayout.Shelves] = StoreShelves },
                        Dispatcher = DispatcherQueue,
                    }));
            _librarySurface = new LibrarySurface(this, _libraryFeed, _contributions, LibraryView, LibRail, LibRailIndicator, LibCountText, LibrarySearch,
                SortHint, SortText, LibGrid, DownloadsScroll, DownloadsList, session.Plugins, model =>
                    SurfaceArrangement.Arrange(LibraryLayout.Surface, layouts, LibraryLayout.Resolve, LibraryLayout.LastResort, LibraryView,
                        new SurfaceBinding
                        {
                            Model = model,
                            // The tiles' games in Home's own words, with the game Scarlett paused before going Home.
                            ItemsFrom = () => GameFields.ForLibrary(() => _homeFeed.PausedKey),
                            Parts = new Dictionary<string, FrameworkElement>
                            {
                                [LibraryLayout.Count] = LibCountText, [LibraryLayout.Sort] = SortHint, [LibraryLayout.Downloads] = DownloadsScroll,
                            },
                            Smart = new Dictionary<string, FrameworkElement>
                            {
                                [LibraryLayout.Rail] = LibRailPanel, [LibraryLayout.Search] = LibrarySearch, [LibraryLayout.Grid] = LibGrid,
                            },
                            Dispatcher = DispatcherQueue,
                        }));
            // The game page's parts go where its layout puts them, before its code uses any of them.
            var gamePage = SurfaceArrangement.Arrange(GamePageLayout.Surface, layouts, GamePageLayout.Resolve, GamePageLayout.LastResort,
                GamePageOverlay, new SurfaceBinding
                {
                    Parts = new Dictionary<string, FrameworkElement>
                    {
                        [GamePageLayout.Art] = GpArtLayer, [GamePageLayout.Back] = GpBack, [GamePageLayout.Title] = GpTitleBlock,
                        [GamePageLayout.Buttons] = GpActions, [GamePageLayout.Download] = GpDownload, [GamePageLayout.Launch] = GpLaunch,
                        [GamePageLayout.Performance] = GpPerformance, [GamePageLayout.Description] = GpAbout, [GamePageLayout.Media] = GpMediaBlock,
                    },
                    Smart = new Dictionary<string, FrameworkElement> { [GamePageLayout.Hints] = GpHints },
                    Dispatcher = DispatcherQueue,
                });
            // And the media viewer's, which the game page makes.
            SurfaceArrangement.Arrange(MediaViewerLayout.Surface, layouts, MediaViewerLayout.Resolve, MediaViewerLayout.LastResort,
                MediaViewer, new SurfaceBinding
                {
                    Parts = new Dictionary<string, FrameworkElement> { [MediaViewerLayout.Stage] = MediaStage },
                    Smart = new Dictionary<string, FrameworkElement> { [MediaViewerLayout.Hints] = MediaHints },
                    Dispatcher = DispatcherQueue,
                });
            _gamePage = new GamePageSurface(this, _contributions, _libraryFeed, _storeFeed, new GamePageParts
            {
                GamePageOverlay = GamePageOverlay, GpArtHost = GpArtHost, GpArt = GpArt, GpLogo = GpLogo, GpBack = GpBack, GpBackText = GpBackText,
                GpTitle = GpTitle, GpStatus = GpStatus, GpChips = GpChips, GpActions = GpActions, GpPrimary = GpPrimary,
                GpPrimaryGlyph = GpPrimaryGlyph, GpPrimaryGlyphText = GpPrimaryGlyphText, GpPrimaryText = GpPrimaryText,
                GpStore = GpStore, GpStoreIcon = GpStoreIcon, GpStoreText = GpStoreText, GpMore = GpMore, GpDownload = GpDownload,
                GpDlTitle = GpDlTitle, GpDlDetail = GpDlDetail, GpDlBar = GpDlBar, GpDlPause = GpDlPause, GpDlPauseText = GpDlPauseText,
                GpDlCancel = GpDlCancel, GpLaunch = GpLaunch, GpPerformance = GpPerformance, GpAbout = GpAbout, GpMediaBlock = GpMediaBlock, GpDescFrame = GpDescFrame,
                GpDescScroll = GpDescScroll, GpDesc = GpDesc, GpMediaLabel = GpMediaLabel, GpMedia = GpMedia, GpHints = GpHints,
                MediaViewer = MediaViewer, MediaImage = MediaImage, MediaVideoHost = MediaVideoHost,
            }, gamePage?.Plan ?? GamePageLayout.LastResort());
            // The loading screen's parts go where its layout puts them, inside the game page's place for it.
            SurfaceArrangement.Arrange(LaunchLayout.Surface, layouts, LaunchLayout.Resolve, LaunchLayout.LastResort, GpLaunch,
                new SurfaceBinding
                {
                    Parts = new Dictionary<string, FrameworkElement>
                    {
                        [LaunchLayout.Stage] = GpStageText, [LaunchLayout.Progress] = GpStageBar, [LaunchLayout.Prompt] = GpPromptCard,
                        [LaunchLayout.Hint] = GpHint,
                    },
                    Dispatcher = DispatcherQueue,
                });
            _launch = new LaunchSurface(this, _gamePage, _homeFeed, new LaunchParts
            {
                Root = Root, GamePageOverlay = GamePageOverlay, GpStageText = GpStageText, GpStageBar = GpStageBar,
                GpPromptCard = GpPromptCard, GpPromptOwner = GpPromptOwner, GpPromptTitle = GpPromptTitle,
                GpPromptText = GpPromptText, GpPromptButtons = GpPromptButtons, GpHint = GpHint,
            });
            _resume = new ResumeTransition(this, _gamePage, _homeFeed, Root);
            Action ownedChanged = () => _gamePage.Refresh();
            Lifetime.On(() => _libraryFeed.OwnedChanged += ownedChanged, () => _libraryFeed.OwnedChanged -= ownedChanged, "LibraryFeed.OwnedChanged");
            _livingRoom = new LivingRoomPanels(this, _homeFeed, _libraryFeed);
            // Home's parts go where Scarlett Default's layout puts them, before Home's code reads any of their sizes.
            _homeParts = new Dictionary<string, FrameworkElement>
            {
                [HomeLayout.Dock] = QrDock, [HomeLayout.Source] = HeroSourcePill, [HomeLayout.Title] = HeroLogoBox, [HomeLayout.Meta] = HeroMeta,
                [HomeLayout.Friends] = HeroFriendActivity, [HomeLayout.Buttons] = HeroButtons, [HomeLayout.Stats] = HeroStats,
                [HomeLayout.Strip] = QrStripRow, [HomeLayout.JumpLabel] = JumpLabel, [HomeLayout.Empty] = EmptyText,
            };
            _homeArranged = HomeArrangement.Arrange(HomeView, _homeParts, RowHost, shell.ScarlettDefault);
            var heroPanel = _homeArranged.Hero;
            _homeSurface = new HomeSurface(this, _homeFeed, _friendsFeed, _contributions, new HomeParts
            {
                Root = Root, HomeView = HomeView, HeroHost = HeroHost, HeroA = HeroA, HeroB = HeroB, DockScrim = DockScrim,
                HeroPanel = heroPanel, HeroSourcePill = HeroSourcePill, HeroSource = HeroSource, HeroLogoBox = HeroLogoBox,
                HeroLogo = HeroLogo, HeroTitle = HeroTitle, HeroMeta = HeroMeta, HeroFriendActivity = HeroFriendActivity,
                PlayButton = PlayButton, PlayLabel = PlayLabel, OptionsButton = OptionsButton,
                PresetButton = PresetButton, PresetButtonText = PresetButtonText, HeroStats = HeroStats, QrDock = QrDock,
                QrDockInfo = QrDockInfo, QrDockScroll = QrDockScroll, QrDockList = QrDockList, QrDockFade = QrDockFade,
                QrStripRow = QrStripRow, QrStrip = QrStrip, JumpLabel = JumpLabel, RowHost = RowHost, RowClip = RowClip,
                RowCanvas = RowCanvas, RowLabels = RowLabels, RowRing = RowRing, EmptyText = EmptyText,
            }, session.Plugins);
            _gameMenu = new GameMenuSurface(this, _homeFeed, _homeSurface, _livingRoom, new GameMenuParts
            {
                Root = Root, WelcomeTour = WelcomeTour,
                // The menu builds its view each time it opens: its layout is resolved once here and drawn then.
                MenuLayout = MenuArrangement.Resolve(GameMenuLayout.Surface, layouts, GameMenuLayout.Resolve, GameMenuLayout.LastResort, DispatcherQueue),
                CardLayout = MenuArrangement.Resolve(QuickAccessLayout.Surface, layouts, QuickAccessLayout.Resolve, QuickAccessLayout.LastResort, DispatcherQueue),
            }, session.Plugins);
            // Its pages open in Settings or on the menu; its categories are registered below.
            _controllerPages = new ControllerPages(this, _settings);
            _tour = new WelcomeTourSurface(this, _surfaces, _homeSurface, _librarySurface, _gameMenu, new WelcomeTourParts
            {
                WelcomeTour = WelcomeTour, TourDim = TourDim, TourRing = TourRing, WelcomeTourMenuHost = WelcomeTourMenuHost,
                TourCard = TourCard, TourPrompt = TourPrompt, TourSkipBar = TourSkipBar, WelcomeTourCount = WelcomeTourCount,
                WelcomeTourTitle = WelcomeTourTitle, WelcomeTourBody = WelcomeTourBody, TourPromptRow = TourPromptRow,
                WelcomeTourSkip = WelcomeTourSkip, RowHost = RowHost, OptionsButton = OptionsButton, HeaderPower = HeaderPower,
                TabsTarget = TourTabsTarget, LibraryView = LibraryView, QrDock = QrDock, QrStripRow = QrStripRow,
            });
            // Adding games: the Library and Settings open it, ≡ Options' Change program picks with it, and emulated games
            // asked for by setup open when the tour is over.
            _addGame = new AddGamePanels(this, _settings, _librarySurface, _tour, _textEntry);
            _tour.Finished += _addGame.OnWelcomeTourFinished;
            _signIn = new SignInPanels(this, _settings, _libraryFeed, _friendsFeed, Root);
            // The control switch: ≡ Options' power limits, Settings → Performance and the checks below start it.
            _controlSwitchFlow = new ControlSwitchFlow(this, _settings, _controlSwitch, _gameMenu, _gamePage, _tour);
            // ≡ Options and what its rows open; Settings → Storage uninstalls through it. Its rows are registered below.
            _gameOptions = new GameOptionsPanels(this, _contributions, _settings, _gamePage, _homeSurface, _libraryFeed, _launch, _tour,
                _textEntry, _addGame, _controlSwitchFlow);
            // After the screens are made, so what the shell lays out again comes after what they did themselves.
            FollowChangedSettings();
            RegisterTabs();
            RegisterSettingsCategories();
            _gameOptions.RegisterGameActions();
            _tabs = _contributions.All(ShellContributions.Tabs);
            int home = TabPlace(_homeSurface);
            // Home is the tab from the start: ShowTab brings it up once the rest is ready.
            _surfaces.SetBase(_homeSurface);
            _homeSurface.UseRegions(_homeArranged.Layout);
            _focus.Show(FocusOf(_homeSurface));
            _views = _tabs.Select(t => t.Value.Surface.View).ToArray();

            var fade = Motion.Normal;
            for (int i = 0; i < _views.Length; i++) if (i != home) _views[i].Visibility = Visibility.Collapsed;
            for (int i = 0; i < _views.Length; i++) if (i != home) _views[i].IsHitTestVisible = false;
            _viewLaidOut = _views.Select((_, i) => i == home).ToArray();
            _viewTouchable = _views.Select((_, i) => i == home).ToArray();
            _viewAway = new bool[_views.Length];
            _viewShifts = _views.Select(_ => new TranslateTransform()).ToArray();
            for (int i = 0; i < _views.Length; i++) _views[i].RenderTransform = _viewShifts[i];
            // The views and Home's backdrop fade and slide on the compositor (LayerFade), so they get none of XAML's own
            // transitions: an element with one doesn't give its visual out.
            _viewFades = _views.Select((view, i) => new LayerFade(view, shown: i == home, aside: TabAside(right: i > home), away: () => TabFadedOut(i))).ToArray();
            _homeBackdropFade = new LayerFade(HomeBackdrop, shown: true);
            foreach (var el in new UIElement[] { PlainBackdrop, Scrim })
                el.OpacityTransition = new ScalarTransition { Duration = fade };
            InitAmbient();

            // Icons, as the in-game menu's tabs: the current one at full strength, the others dimmed.
            foreach (var tab in _tabs)
            {
                var icon = TabIcon(tab.Value);
                icon.Opacity = 0.55;
                icon.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
                var button = new Border { Background = Palette.Paint(Palette.Clear), Padding = new Thickness(8, 6, 8, 6), Child = icon };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tab.Value.Label);
                int index = _tabButtons.Count;
                button.Tapped += (_, _) => ShowTab(_tabs[index].Value.Surface);
                _tabButtons.Add(button);
                _tabIcons.Add(icon);
                TabStrip.Children.Add(button);
            }
            _tabDot = new TabDot(TabDotHost);
            OrderTabs(_shellArranged.Layout?.Plan);
            MakeBlades();
            ApplyVisibleTabs();

            ApplyProfileName();
            // Look for new versions while Scarlett stays open (GitHub is asked at most every 6 hours).
            _updateTimer = DispatcherQueue.CreateTimer();
            _updateTimer.Interval = TimeSpan.FromHours(1);
            _updateTimer.Tick += (_, _) => _ = AnnounceUpdateAsync();
            _updateTimer.Start();
            Lifetime.Defer(_updateTimer.Stop, "the update timer");
            Action driversChanged = () => DispatcherQueue.TryEnqueue(() => { UpdateUpdateDot(); ActiveSettings?.Refresh(); });
            Services.Drivers.DriverUpdates.Changed += driversChanged;
            Lifetime.Defer(() => Services.Drivers.DriverUpdates.Changed -= driversChanged, "the driver list");
            Action<Services.Drivers.DriverBatchOutcome> driversInstalled = o => DispatcherQueue.TryEnqueue(() => DriversInstallEnded(o));
            Services.Drivers.DriverUpdates.InstallEnded += driversInstalled;
            Lifetime.Defer(() => Services.Drivers.DriverUpdates.InstallEnded -= driversInstalled, "the driver installs");
            Action graphicsInstalling = () => DispatcherQueue.TryEnqueue(() => ShowToast(L10n.Get("DriverGraphicsInstalling")));
            Services.Drivers.DriverUpdates.GraphicsInstalling += graphicsInstalling;
            Lifetime.Defer(() => Services.Drivers.DriverUpdates.GraphicsInstalling -= graphicsInstalling, "the graphics driver notice");
            // A graphics change the driver turned down is tried again once AMD Software runs (AmdGraphics, AmdSoftware).
            Action<string> amdStarting = name => DispatcherQueue.TryEnqueue(() => ShowToast(L10n.Format("AmdSoftwareStarting0", name)));
            Action<string, string?> amdRetried = (name, error) => DispatcherQueue.TryEnqueue(() =>
                ShowToast(error ?? L10n.Format("AmdSoftwareChanged0", name), error == null ? NoticeKind.Info : NoticeKind.Error));
            Action amdChanged = () => DispatcherQueue.TryEnqueue(() => ActiveSettings?.Refresh());
            AmdGraphics.AmdSoftwareStarting += amdStarting;
            AmdGraphics.Retried += amdRetried;
            AmdGraphics.Changed += amdChanged;
            Lifetime.Defer(() =>
            {
                AmdGraphics.AmdSoftwareStarting -= amdStarting;
                AmdGraphics.Retried -= amdRetried;
                AmdGraphics.Changed -= amdChanged;
            }, "the AMD Software notices");

            _clock.Tick += (_, _) => { UpdateStatus(); _gameOptions.OfferArtworkRefresh(); };
            Lifetime.Defer(_clock.Stop, "the clock");
            KeyDown += OnKeyDown;
            // The theme this start draws, when it isn't Scarlett Default, draws the frame and Home; in a Debug build a
            // dev-theme file can switch them (ShellPage.DevTheme.cs).
            StartDevTheme();
            // Placed once the icons have a size (and again when a tab is hidden or shown), without the slide.
            TabStrip.SizeChanged += (_, _) => PlaceTabDot(animate: false);

            if (first)
            {
                _ = _libraryFeed.LoadOwnedAsync();
                // Pictures of this device for Controller settings, downloaded once in the background.
                DevicePhotos.Prefetch(AllyModel.Current?.BoardPrefix, DeviceProfile.Get(SettingsStore.Data.DeviceProfile).Ally?.BoardPrefix);
                CommandCenterBridge.Start(DispatcherQueue);
            }
            // "Change the layout" on desktop controls' layout card: Settings → Controller on the Desktop map.
            Lifetime.On(() => DesktopControlsService.LayoutRequested += OnDesktopLayoutRequested,
                () => DesktopControlsService.LayoutRequested -= OnDesktopLayoutRequested, "DesktopControlsService.LayoutRequested");
            if (first)
            {
                QuickResume.Init(DispatcherQueue);
                GamepadRestart.Init();
                OverlayService.Start();
                QuickResume.Prune();
            }
            Action quickResumeChanged = () => DispatcherQueue.TryEnqueue(() => { ClipSheet.Trim(); _homeSurface.RefreshQuickResume(); _gamePage.Refresh(); });
            Lifetime.On(() => QuickResume.Changed += quickResumeChanged, () => QuickResume.Changed -= quickResumeChanged, "QuickResume.Changed");
            Action powerChanged = () => DispatcherQueue.TryEnqueue(_homeSurface.RefreshQuickResume);
            Lifetime.On(() => PowerService.Changed += powerChanged, () => PowerService.Changed -= powerChanged, "PowerService.Changed");
            // The firmware doesn't take the power limit (a Legion Go after a resume from hibernate), said once per episode,
            // or holds it at the edge of a range it narrowed by itself, said once per held value.
            Action<LimitRefusal> limitRefused = refusal =>
            {
                var (key, values, kind) = LimitNoticeRules.Toast(refusal);
                string text = L10n.Format(key, values);
                DispatcherQueue.TryEnqueue(() => ShowToast(text, kind));
            };
            Lifetime.On(() => PowerService.LimitRefused += limitRefused, () => PowerService.LimitRefused -= limitRefused, "PowerService.LimitRefused");
            if (first) Services.Downloads.DownloadManager.Init(DispatcherQueue);
            SteamCommunity.RenewSession = _signIn.RenewSteamSessionAsync;
            Lifetime.Defer(() => SteamCommunity.RenewSession = null, "SteamCommunity.RenewSession");
            Lifetime.On(() => Services.Downloads.DownloadManager.Changed += OnDownloadsChanged,
                () => Services.Downloads.DownloadManager.Changed -= OnDownloadsChanged, "DownloadManager.Changed");
            Lifetime.On(() => Services.Downloads.DownloadManager.Finished += OnDownloadFinished,
                () => Services.Downloads.DownloadManager.Finished -= OnDownloadFinished, "DownloadManager.Finished");
            ApplySettings();
            Action libraryChanged = () => DispatcherQueue.TryEnqueue(Rebuild);
            Lifetime.On(() => LibraryService.Changed += libraryChanged, () => LibraryService.Changed -= libraryChanged, "LibraryService.Changed");
            Action statsChanged = () => DispatcherQueue.TryEnqueue(() =>
            {
                _homeSurface.UpdateHeroMeta();
                _gamePage.Refresh();
                _librarySurface.RefreshAchievements(); // new unlocks in the record
            });
            Lifetime.On(() => PlayStats.Changed += statsChanged, () => PlayStats.Changed -= statsChanged, "PlayStats.Changed");
            if (first)
            {
                LibraryService.LoadCache();
                PowerService.Start(DispatcherQueue);
                // Through the session: a rebuilt page answers for the menu, never the one Lossless Scaling met first.
                LosslessScaling.Start(DispatcherQueue, () => session.GameMenuOverGame?.Invoke() == true);
            }
            Rebuild();
            ShowTab(_homeSurface);
            StartWarmingTabs();
            if (first) _ = LibraryService.RefreshAsync();
            // Every game's banner, a minute in, when the start's own work is done.
            if (first) ArtworkService.FillHeroesSoon(TimeSpan.FromMinutes(1));
            StartPerfProbe(first);
            session.ServicesStarted = true;
        }

        private void OnDownloadFinished(Services.Downloads.DownloadJob job)
        {
            if (job.State == Services.Downloads.DownloadState.Done) ShowToast(L10n.Format("0IsReadyToPlay", job.Title));
            else if (job.Failure == Services.Downloads.DownloadFailure.DiskSpace) ShowToast(L10n.Format("DownloadFailedDiskSpace", job.Title), NoticeKind.Error);
            else ShowToast(L10n.Format("0CouldnTBeInstalled", job.Title), NoticeKind.Error);
        }

        // ── Lifecycle ───────────────────────────────────────────────────

        /// <summary>Called whenever the shell comes to the front (startup, Home button, redirects).</summary>
        public void Activate()
        {
            _shellActive = true;
            SetLauncherForeground(GameSession.IsForeground(App.MainHwnd));
            UpdateStatus();
            _homeSurface.FocusLastQuickResume(); // back on Home: your last game first, Resume selected
            Focus(FocusState.Programmatic);
            _ = LibraryService.RefreshAsync(); // pick up anything installed or played meanwhile
            _ = AnnounceUpdateAsync();
            ShowWelcomeTourIfNeeded();
            DispatcherQueue.TryEnqueue(_gameOptions.OfferArtworkRefresh);
            // The checks need different states, and share one ask per session: never two panels at once.
            _ = _controlSwitchFlow.CheckArmouryCrateAsync();
            _ = _controlSwitchFlow.CheckGHelperControllerModeAsync();
            _ = _controlSwitchFlow.CheckUnfinishedSwitchAsync();
            // The first time: the start marker's ten seconds, the theme toast, safe mode's page (ShellPage.Recovery.cs).
            OnShellStarted();
        }

        private Version? _updateAnnounced;
        private bool _updating;

        /// <summary>Scarlett's update is downloading or its Setup starting: no theme preview or theme change begins (ShellRebuildBlock.Updating).</summary>
        private bool _installingUpdate;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _updateTimer;

        /// <summary>The name at the top of Home: your own (Settings → Accounts) or the Windows account name.</summary>
        private void ApplyProfileName()
        {
            var user = SettingsStore.Data.ProfileName ?? Environment.UserName;
            UserText.Text = user;
            AvatarText.Text = user.Length > 0 ? user[..1].ToUpperInvariant() : "?";
        }

        /// <summary>The dot on Settings while a new version or a newer driver is out (unless update messages are off).</summary>
        private void UpdateUpdateDot() =>
            UpdateDot.Visibility = SettingsStore.Data.UpdateNotify
                && (UpdateCheck.Status == UpdateCheck.State.Available || Services.Drivers.DriverUpdates.Offers.Count > 0 || Surfaces.Themes.CatalogueAnnouncer.UpdatesWaiting > 0) ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Checks for a new version (GitHub is asked at most every 6 hours). Automatic updates install it when it's a
        /// good moment; otherwise each new version is mentioned once, and the dot on Settings stays until it's installed.
        /// </summary>
        private async Task AnnounceUpdateAsync()
        {
            _ = AnnounceDriversAsync();
            _ = Surfaces.Themes.CatalogueAnnouncer.AnnounceAsync(ShowToast, UpdateUpdateDot);
            var state = await UpdateCheck.CheckAsync();
            UpdateUpdateDot();
            ActiveSettings?.Refresh();
            if (state != UpdateCheck.State.Available || _updating || UpdateCheck.AvailableRelease is not { } release) return;
            if (SettingsStore.Data.AutoUpdate && GoodMomentToUpdate())
            {
                DebugLogger.Log($"[Update] installing {release.Version} automatically");
                ShowToast(L10n.Format("UpdatingScarlettTo0", release.Version), NoticeKind.Working);
                InstallUpdate(release);
                return;
            }
            if (!SettingsStore.Data.UpdateNotify || _updateAnnounced == release.Version) return;
            _updateAnnounced = release.Version;
            ShowToast(SettingsStore.Data.AutoUpdate
                ? L10n.Format("UpdateAvailableInstallsOnHome", release.Version)
                : L10n.Format("UpdateAvailableInSettings", release.Version));
        }

        /// <summary>
        /// Checks the handheld's drivers (at most once a day, on an Ally or a Legion Go) and mentions each newer one once,
        /// with the dot on Settings until it is installed. Installing is always chosen in Settings → Updates and about → Drivers.
        /// </summary>
        private async Task AnnounceDriversAsync()
        {
            // Not while a game runs: the Windows Update scan is heavy. The next hourly tick checks instead.
            if (!Services.Drivers.DriverUpdates.Supported || PowerService.ForegroundGame != null) return;
            await Services.Drivers.DriverUpdates.CheckAsync();
            UpdateUpdateDot();
            ActiveSettings?.Refresh();
            var d = SettingsStore.Data;
            var fresh = Services.Drivers.DriverUpdates.Offers.Where(o => !d.DriversAnnounced.Contains(o.Key)).ToList();
            if (fresh.Count == 0) return;
            d.DriversAnnounced = d.DriversAnnounced.Concat(fresh.Select(o => o.Key)).TakeLast(50).ToList();
            SettingsStore.Save();
            if (!d.UpdateNotify) return;
            ShowToast(fresh.Count == 1
                ? L10n.Format("DriverUpdateAvailable0", fresh[0].Package.Title)
                : L10n.Format("DriverUpdatesAvailable0", fresh.Count));
        }

        /// <summary>
        /// A driver install (one or all) or a put-back ended in the background: one toast for how it went, and when a
        /// restart finishes it, Restart now / Later while Settings is open and no game runs (otherwise the toast says so
        /// and the Drivers page keeps a Restart now row). Scarlett never restarts by itself.
        /// </summary>
        private void DriversInstallEnded(Services.Drivers.DriverBatchOutcome o)
        {
            static bool Ok(Services.Drivers.DriverScriptResult r) =>
                r is Services.Drivers.DriverScriptResult.Installed or Services.Drivers.DriverScriptResult.InstalledNeedsRestart;
            int ok = o.Results.Count(r => Ok(r.Result));
            var failed = o.Results.Where(r => !Ok(r.Result) && r.Result != Services.Drivers.DriverScriptResult.Declined).ToList();
            var parts = new List<string>();
            var kind = NoticeKind.Info;
            if (o.Results.Count > 0 && o.Results.All(r => r.Result == Services.Drivers.DriverScriptResult.Declined))
                parts.Add(L10n.Get("DriverDeclined"));
            else if (failed.Count > 0)
            {
                kind = NoticeKind.Error;
                parts.Add(o.Results.Count == 1 ? UpdatesSettingsRows.DriverResultText(failed[0].Result) : L10n.Format("DriversPartlyInstalled01", ok, o.Results.Count));
            }
            else if (ok == 1) parts.Add(L10n.Format(o.PutBack ? "DriverPutBack0" : "DriverInstalled0", o.Results.First(r => Ok(r.Result)).Name));
            else if (ok > 1) parts.Add(L10n.Format("DriversInstalled0", ok));
            if (o.Held > 0)
                parts.Add(o.HeldFor switch
                {
                    Services.Drivers.DriverInstallBlock.GameRunning or Services.Drivers.DriverInstallBlock.GameFrozen => L10n.Format("DriversHeldGame0", o.Held),
                    Services.Drivers.DriverInstallBlock.OnBattery or Services.Drivers.DriverInstallBlock.BatteryLow => L10n.Format("DriversHeldPower01", o.Held, Services.Drivers.DriverMatching.MinBatteryPercent),
                    _ => L10n.Format("DriversHeld0", o.Held),
                });
            bool ask = o.RestartNeeded && ActiveSettings != null && LauncherIsActive && PowerService.ForegroundGame == null;
            if (o.RestartNeeded && !ask) parts.Add(L10n.Get("DriversRestartLater"));
            if (parts.Count > 0) ShowToast(string.Join(" ", parts), kind);
            if (ask) AskRestartForDrivers();
        }

        /// <summary>Restart now / Later after a driver that needs a restart: Later (or B) leaves it to the user.</summary>
        private void AskRestartForDrivers()
        {
            string question = L10n.Get("RestartToFinishDriver");
            var p = new PadPanel(PanelSide.Full, L10n.Get("Drivers"), question, 360, settingsRows: true);
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("RestartNow"), Glyph = "\uE777", Invoke = () => { p.Back?.Invoke(); PowerActions.Restart(); } },
                new PadRow { Label = L10n.Get("Later"), Glyph = "\uE711", Invoke = () => p.Back?.Invoke() },
            }, 1);
            PushSettingsPage(p, L10n.Get("Drivers"), question);
        }

        /// <summary>Automatic updates close Scarlett: only on Home, with nothing open, no game running and no theme preview or Keep theme prompt on.</summary>
        private bool GoodMomentToUpdate() =>
            LauncherIsActive && ShowingTab == _homeSurface && _panels.Count == 0 && !_gamePage.IsOpen
            && !QuickResume.HasSuspendedGames && PowerService.ForegroundGame == null && !Services.Drivers.DriverUpdates.Installing
            // A theme preview or the Keep theme prompt is on: installing would close Scarlett in the middle of it.
            && !Surfaces.Themes.ThemeChange.TrialOn;

        private async void CheckForUpdate()
        {
            if (_updating) return;
            var settings = ActiveSettings;
            if (UpdateCheck.AvailableRelease is not { } release)
            {
                _updating = true;
                ShowToast(L10n.Get("CheckingForUpdates"), NoticeKind.Working);
                var result = await UpdateCheck.CheckAsync(force: true);
                _updating = false;
                settings?.Refresh();
                if (UpdateCheck.AvailableRelease is not { } found)
                {
                    ShowToast(result switch
                    {
                        UpdateCheck.State.UpToDate => L10n.Get("ScarlettIsUpToDate"),
                        UpdateCheck.State.MissingInstaller => L10n.Get("NoVerifiedInstallerForThisDevice"),
                        _ => L10n.Get("CouldntCheckGitHubForUpdates"),
                    }, result is UpdateCheck.State.UpToDate or UpdateCheck.State.MissingInstaller ? NoticeKind.Info : NoticeKind.Error);
                    return;
                }
                release = found;
                ShowToast(L10n.Format("Scarlett0IsAvailable", release.Version));
            }

            if (settings != null && settings == ActiveSettings)
                Confirm(PanelSide.Full, L10n.Format("InstallScarlett0ScarlettWillClose", release.Version),
                    L10n.Get("DownloadAndInstall"), () => InstallUpdate(release));
        }

        private async void InstallUpdate(UpdateCheck.Release release)
        {
            if (_updating) return;
            _updating = true;
            _installingUpdate = true;
            ShowToast(L10n.Format("DownloadingScarlett0", release.Version), NoticeKind.Working);
            try
            {
                await UpdateCheck.InstallAsync(release);
                ShowToast(L10n.Get("ScarlettSetupIsOpenFinishTheUpdateThere"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Update] setup failed: {ex}");
                ShowToast(L10n.Get("CouldnStartUpdateSelectUpdatesTry"), NoticeKind.Error);
            }
            finally { _updating = _installingUpdate = false; }
        }

        private void RepairScarlett() => Confirm(PanelSide.Full,
            L10n.Get("DownloadTheLatestVerifiedScarlettInstall"),
            L10n.Get("DownloadRepairInstaller"), async () =>
            {
                if (_updating) return;
                _updating = true;
                UpdateCheck.Release? release = null;
                try
                {
                    ShowToast(L10n.Get("CheckingForARepairInstaller"), NoticeKind.Working);
                    release = await UpdateCheck.RepairReleaseAsync();
                    if (release == null) ShowToast(L10n.Get("NoVerifiedRepairInstaller"));
                }
                catch (Exception ex) { DebugLogger.Log($"[Update] repair check failed: {ex.Message}"); ShowToast(L10n.Get("CouldnTCheckForARepairInstaller"), NoticeKind.Error); }
                finally { _updating = false; }
                if (release != null) InstallUpdate(release);
            });

        public void Deactivate()
        {
            if (HomeMenuOpen || QuickMenuOpen) _gameMenu.HideGameMenu();
            _shellActive = false;
            RefreshPresentation();
            CloseAllPanels();
            HideWelcomeTour();
        }

        internal void SetLauncherForeground(bool foreground)
        {
            if (foreground != _launcherForeground) DebugLogger.Log($"[Shell] in front: {foreground}");
            // Another app took the screen from the menu over Home: it closes, so it isn't still open when Scarlett is
            // next in front, or counted as a menu while a game has the screen.
            if (!foreground && _launcherForeground && HomeMenuOpen) _gameMenu.HideGameMenu();
            _launcherForeground = foreground;
            RefreshPresentation();
            NoteStartInFront();
        }

        private void RefreshPresentation() => RefreshPresentation(null, null);

        /// <param name="from">With <paramref name="to"/>: a tab switch, from this tab. Only the two tabs are told; every other
        /// tab was hidden before it and is after it, with Scarlett in front or not as before, so it would be told the same again
        /// (whatever changes that, Scarlett coming to the front or going, a game page, calls this without them). Showing the
        /// tab that shows tells every tab, as before.</param>
        /// <param name="to">The tab the switch goes to.</param>
        private void RefreshPresentation(ISurface? from, ISurface? to)
        {
            bool launcher = LauncherIsActive;
            if (launcher && !_clock.IsEnabled) { UpdateStatus(); _clock.Start(); }
            else if (!launcher) _clock.Stop();
            if (launcher) ResumeWarmingTabs(); // stopped itself while Scarlett wasn't in front
            _tour.Present(launcher);

            // The loading screen is up while something else (the game, Xbox's launch screen, a launcher) has the focus:
            // only the controller's raw reports reach Scarlett then, so B (cancel) and Y (show the window) still work.
            bool loadingOverGame = _launch.LoadingOverGame;
            // The quick menu reads the controller the whole time it is open, whichever window has the focus: raw input
            // reaches Scarlett either way, and XInput too once its window is in front (one press, counted once).
            bool menuOverGame = _gameMenu.IsOpen && !_gameMenu.InShell && (_gameMenu.QuickOpen || _gameMenu.OwnsFocus);
            _input.UseBackgroundController(_shellActive && (loadingOverGame || menuOverGame));
            if (_shellActive && (launcher || loadingOverGame || menuOverGame)) _input.Start();
            else _input.Stop();

            // The menu over Home leaves Home showing behind it, dimmed, as a panel does.
            bool browse = launcher && !_gamePage.IsOpen && (!_gameMenu.IsOpen || _gameMenu.HomeMenuOpen) && !_gamePage.Viewer.IsOpen;
            // While Scarlett is in front, a tab's artwork stays decoded when you switch away; it's released when a game
            // (or anything else) takes the screen.
            foreach (var tab in _tabs)
                if (tab.Value.Surface is IArtSurface art && (to == null || from == to || tab.Value.Surface == from || tab.Value.Surface == to))
                {
                    long t = FrameProbe.Stamp();
                    art.Present(browse && ShowingTab == tab.Value.Surface, launcher);
                    FrameProbe.AddWorkSince("present:" + tab.Id, t);
                }

            // Home, after the others: its row and hero are brought up to date, or stop.
            long home = FrameProbe.Stamp();
            _homeSurface.Present(browse && ShowingTab == _homeSurface);
            FrameProbe.AddWorkSince("present:home", home);
        }

        private void ApplySettings()
        {
            ElementSoundPlayer.State = SettingsStore.Data.Sounds ? ElementSoundPlayerState.On : ElementSoundPlayerState.Off;
            UpdateStatus();
        }

        // ── Input ───────────────────────────────────────────────────────

        private void OnPad(PadButton b)
        {
            if (_inputHeld) return; // a rebuild is taking this page's place
            _lastInput = Environment.TickCount64;
            if (Services.Sleep.SleepCoordinator.Active) { Services.Sleep.SleepCoordinator.OnPadButton(b); return; }
            // The press that keeps the device awake (Sleep when idle's notice) does nothing else.
            if (Services.Sleep.IdleSleep.TakesPadPress()) return;
            // Safe mode's page and the recovery panel are above everything, the tour and the control switch included.
            if (RecoveryInput(b)) return;
            // A device control switch running (or showing why it failed) is the stack's modal window: nothing behind it can be
            // driven. Otherwise the welcome tour, while it runs, is the stack's guide: it has each press first and holds back
            // what it doesn't allow.
            if (_surfaces.Intercept(b)) return;
            // The panels, the game page, its media viewer and the game menu are on the surface stack, over the tab: the panels
            // have the controller while one is open, otherwise the screen on top (the menu, while it is open: nothing opens
            // over it but panels).
            if (_surfaces.Covered) { _surfaces.Route(b); return; }
            if (CatalogSearchInput(b)) return;
            if (LayoutRegionInput(b)) return;
            switch (b)
            {
                case PadButton.LB: SwitchTab(-1); return;
                case PadButton.RB: SwitchTab(+1); return;
                case PadButton.Menu: _gameOptions.OpenOptions(); return;
                case PadButton.View: ToggleHomeMenu(); return;
            }
            if (!InContent && FrameInput(b)) return;
            _surfaces.Route(b);
        }

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.F9 && DevPreview.ThemeSwitching)
            {
                // Development only, with a dev-theme file: F9 switches Home's theme.
                ToggleDevTheme();
                e.Handled = true;
                return;
            }
            if (DevRebuildKey(e.Key))
            {
                e.Handled = true;
                return;
            }
            if (DevPreview.Active && e.Key is VirtualKey.F1 or VirtualKey.F2 or VirtualKey.F3 or VirtualKey.F4)
            {
                // Device preview: F1 is Legion R (the Library button), F2 is Legion L (the menu button); F3 holds the
                // Library / Armoury Crate button, F4 the Command Center button.
                if (e.Key == VirtualKey.F3) AllyButtons.Simulate(AllyButtons.LegacyAcPress, held: true);
                else if (e.Key == VirtualKey.F4) AllyButtons.Simulate(AllyButtons.CommandCenterPress, held: true);
                else AllyButtons.Simulate(e.Key == VirtualKey.F1 ? AllyButtons.LibraryPress : AllyButtons.CommandCenterPress);
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is TextBox or PasswordBox) return; // typing in a text field
            if (e.Handled) return;
            var b = PadKeyboard.ButtonFor(e.Key);
            if (b != null)
            {
                OnPad(b.Value);
                e.Handled = true;
            }
        }

        private void SwitchTab(int delta)
        {
            // The sound first: it is the quickest answer to the press, and showing the tab takes a moment.
            UiSound.Play(ElementSoundKind.MoveNext);
            FrameProbe.Mark();
            ShowTab(TabById(ShellTabs.Step(_tabOrder, SettingsStore.Data, ShowingTab.Id, delta)));
        }

        /// <summary>The tab shows in the header: its visibility (the Hide* settings for the built-ins) for the settings now.</summary>
        private bool IsTabVisible(string id)
        {
            // A loop rather than a query: asked on every tab switch.
            foreach (var tab in _tabs)
                if (tab.Id == id) return tab.IsVisible(SettingsStore.Data);
            return false;
        }

        private bool IsTabVisible(ISurface tab) => IsTabVisible(tab.Id);

        private void ApplyVisibleTabs()
        {
            for (int i = 0; i < _tabButtons.Count; i++)
                _tabButtons[i].Visibility = _tabs[i].IsVisible(SettingsStore.Data) ? Visibility.Visible : Visibility.Collapsed;
            // The blades of the tabs shown, and the panel as wide as they leave it.
            _blades?.Show(VisibleTabs(), TabPlace(ShowingTab), animate: false);
            if (!IsTabVisible(ShowingTab)) ShowTab(_homeSurface);
        }

        internal void ApplyOnboardingPreferences(bool epicLinked)
        {
            ApplyVisibleTabs();
            _homeSurface.RebuildQuickResume();
            Rebuild();
            _friendsFeed.RefreshSoon();
            if (epicLinked)
            {
                _signIn.EpicSignedIn = true;
                _ = _libraryFeed.LoadOwnedAsync(force: true);
            }
        }

        /// <summary>A view has faded out: it goes out of reach of touches, and the shield comes down with the last one.</summary>
        private void TabFadedOut(int view)
        {
            // The handler only; what the move costs XAML (a grid dropping its tiles) comes in the layout after it.
            long t = FrameProbe.Stamp();
            _viewShifts[view].X = TabFar;
            _viewAway[view] = true;
            // A view asked for again before it had gone doesn't report: the one that went out for it does.
            if (!_viewFades.Any(fade => fade.FadingOut)) TabShield.IsHitTestVisible = false;
            FrameProbe.AddWorkSince("tab:away", t);
        }

        /// <summary>A view is laid out from now on (its Visibility goes Visible): the first time it is shown, or ahead (WarmTabs).</summary>
        private void LayOutView(int view)
        {
            if (_viewLaidOut[view]) return;
            _views[view].Visibility = Visibility.Visible;
            _viewLaidOut[view] = true;
        }

        // A tab whose icon is its name in two lines (NavTab.Words): the letters' size.
        private const double TabWordSize = 10;

        /// <summary>Where a tab's view rests while another tab is up: a little to its side.</summary>
        private static Vector3 TabAside(bool right) => new(right ? 60 : -60, 0, 0);

        private void ShowTab(ISurface tab)
        {
            int to = TabPlace(tab);
            if (to < 0 || !_tabs[to].IsVisible(SettingsStore.Data)) return;
            long t = FrameProbe.Stamp(), views = t;
            var from = ShowingTab;
            if (from != tab) ResetSearchCursor();
            _surfaces.SetBase(tab);
            // The cursor goes to where the tab starts, without a sound; showing the same tab again leaves it on its search bar.
            _focus.Show(FocusOf(tab), keep: ScreenRegions.Search);
            t = Lap("tab:views:focus", t);
            // A tab's view stays laid out and drawn once it has been shown: hidden on the compositor (LayerFade) and
            // out of reach of touches (TabFar) while another tab is up. Collapsing it after the slide meant every switch laid the whole tab
            // out again in one frame (100+ ms with Game Pass's and the Store's shelves at low power), and fading it with
            // its own Opacity meant every switch drew it again in one frame (40–75 ms).
            var fade = Motion.Normal;
            for (int i = 0; i < _views.Length; i++)
            {
                bool on = i == to;
                // Tabs sit side by side: views to the left of the current one slide left, to the right slide right.
                // The view coming in is back in its place for touches; the one going out leaves when it has faded
                // (TabFadedOut), and the shield takes the touches until then. Only the view coming in is written to;
                // the others only change on the compositor, and only those whose fade or resting side changes.
                if (on)
                {
                    LayOutView(i);
                    if (_viewAway[i]) { _viewShifts[i].X = 0; _viewAway[i] = false; }
                    if (!_viewTouchable[i]) { _views[i].IsHitTestVisible = true; _viewTouchable[i] = true; }
                }
                if (_viewFades[i].Show(on, fade, TabAside(right: TabRank(i) > TabRank(to)))) TabShield.IsHitTestVisible = true;
            }
            t = Lap("tab:views:layers", t);
            _homeBackdropFade?.Show(tab == _homeSurface, fade);
            double plain = tab == _homeSurface ? 0 : 1;
            if (plain != _plainOpacity) { PlainBackdrop.Opacity = plain; _plainOpacity = plain; }
            t = Lap("tab:views:backdrop", t);
            // Two icons change at most: the one that was lit dims, the new one lights.
            if (_tabLit != to && to < _tabIcons.Count)
            {
                if (_tabLit >= 0 && _tabLit < _tabIcons.Count) _tabIcons[_tabLit].Opacity = 0.55;
                _tabIcons[to].Opacity = 1;
                _tabLit = to;
            }
            t = Lap("tab:views:icons", t);
            PlaceTabDot(animate: true);
            t = Lap("tab:views:dot", t);
            _blades?.Show(VisibleTabs(), to, animate: true);
            FrameProbe.AddWorkSince("tab:views", views);
            UpdateAmbient();
            t = Lap("tab:ambient", t);
            RefreshPresentation(from, tab);
            t = Lap("tab:present", t);
            UpdateFooter();
            t = Lap("tab:footer", t);
            RefreshFocusVisuals(from, tab);
            t = Lap("tab:focus", t);

            tab.Activate();
            t = Lap("tab:activate", t);
            ShowWelcomeTourIfNeeded();
            DispatcherQueue.TryEnqueue(_gameOptions.OfferArtworkRefresh);
            t = Lap("tab:tour", t);
            _homeSurface.LayoutRow();
            Lap("tab:homerow", t);
        }

        /// <summary>For the developer frame probe: records the time since <paramref name="since"/> under a name, and starts the next lap.</summary>
        private static long Lap(string name, long since)
        {
            FrameProbe.AddWorkSince(name, since);
            return FrameProbe.Stamp();
        }

        /// <summary>The dot goes under the current tab's icon: sliding there on a tab change, straight there after a layout.</summary>
        private void PlaceTabDot(bool animate)
        {
            var button = _tabButtons[TabPlace(ShowingTab)];
            if (!button.IsLoaded || !TabStrip.IsLoaded) return; // placed from TabStrip.SizeChanged once laid out
            _tabDot?.Move(button, animate);
        }

        /// <summary>The hints the footer shows now, as asked for (glyph and words): it is touched only when they change.</summary>
        private readonly List<(string Glyph, string Label)> _footerShown = new();
        /// <summary>FooterHints' children, in order, as the hints that are in them.</summary>
        private readonly List<FooterHint> _footerViews = new();
        /// <summary>Every hint built, shown or not (per glyph, as many as one set of hints shows at once): cleared with the theme's colours (below) and the pad's faces (OnPadFaceChanged).</summary>
        private readonly HintPool<FooterHint> _footerHints = new(BuildFooterHint, (hint, label) => hint.Label.Text = label);
        private (Windows.UI.Color, Windows.UI.Color) _footerInk;

        /// <summary>One footer hint's elements: the panel in FooterHints, and its words.</summary>
        private sealed record FooterHint(StackPanel View, TextBlock Label);

        private void UpdateFooter()
        {
            long t = FrameProbe.Stamp();
            UpdateFooterHints();
            FrameProbe.AddWorkSince("footer", t);
        }

        private void UpdateFooterHints()
        {
            long t = FrameProbe.Stamp();
            var hints = new List<(string, string)>();
            if (InContent && CursorOnSearch)
            {
                // With the touch keyboard up, A types on it and B is Done (see CatalogSearchInput).
                if (SearchEditing && SearchKeyboardUp()) hints.Add(("B", L10n.Get("Done")));
                else
                {
                    // Typing with the keyboard closed: A brings it back and B is Done.
                    hints.Add(("A", L10n.Get("Type")));
                    hints.Add(SearchEditing ? ("B", L10n.Get("Done")) : ("B", L10n.Get("BackToGames")));
                }
            }
            else ShowingTab.AddHints(hints);
            hints.Add(("≡", L10n.Get("Options")));
            hints.Add(("⧉", L10n.Get("System")));
            t = Lap("footer:ask", t);
            // Called on every move: touch the footer only when its hints change, and then only the hints that did.
            if (_footerShown.SequenceEqual(hints)) return;
            _footerShown.Clear();
            _footerShown.AddRange(hints);
            // Hints drawn in a theme's colours don't outlive it.
            var ink = (Palette.TextSecondary, Palette.LightAt(Theming.Opacity.Glyph));
            if (ink != _footerInk)
            {
                _footerInk = ink;
                ForgetFooterHints();
            }
            t = Lap("footer:ink", t);
            // Each tab switch brings another set of hints. A glyph that stays keeps its hint in the footer and only its
            // words change; only glyphs that come or go take a hint out of the footer or put one in, as it was built
            // (HintPool). Taking one out or putting one in made XAML lay out and draw that hint from the start.
            var take = _footerHints.Take(hints);
            t = Lap("footer:take", t);
            PanelOrder.Match(_footerViews, take,
                i => FooterHints.Children.RemoveAt(i), (i, hint) => FooterHints.Children.Insert(i, hint.View));
            FrameProbe.AddWorkSince("footer:panel", t);
        }

        private static FooterHint BuildFooterHint(string glyph, string label)
        {
            var text = new TextBlock { Text = label, FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Center };
            var hint = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            hint.Children.Add(PadPanel.Glyph(glyph));
            hint.Children.Add(text);
            return new FooterHint(hint, text);
        }

        /// <summary>Empty the footer and drop every hint built: the next update builds them again.</summary>
        private void ForgetFooterHints()
        {
            FooterHints.Children.Clear();
            _footerViews.Clear();
            _footerHints.Clear();
        }

        // ── PlayStation faces ───────────────────────────────────────────

        /// <summary>The keycaps XAML draws itself (the footer's and the panels' come from
        /// PadPanel.Glyph, which follows the pad as it builds): swap their letters for the
        /// PlayStation pad's faces while one is connected, and back when it is not.</summary>
        private void ApplyButtonFaces()
        {
            bool ps = PadFace.PlayStation;
            PlayGlyphHost.Child = ps ? PlayStationGlyphs.Face("A", 16, dark: true)! : PlayGlyph;
            OptionsGlyphHost.Child = ps ? PlayStationGlyphs.Symbol("≡")! : OptionsGlyph;
            GpBackGlyphHost.Child = ps ? PlayStationGlyphs.Face("B")! : GpBackGlyph;
            GpCloseGlyphHost.Child = ps ? PlayStationGlyphs.Face("B")! : GpCloseGlyph;
            TourSkipGlyphHost.Child = ps ? PlayStationGlyphs.Face("B")! : TourSkipGlyph;
            RailLt.Text = PadFace.RemapText("LT");
            RailRt.Text = PadFace.RemapText("RT");
            TabLb.Text = PadFace.RemapText("LB");
            TabRb.Text = PadFace.RemapText("RB");
            SortGlyphHost.Child = ps ? PlayStationGlyphs.Face("X")! : SortGlyph;
            GpAllGlyphHost.Child = ps ? PlayStationGlyphs.Face("X")! : GpAllGlyph;
            StoreSearchGlyph.Child = ps ? PlayStationGlyphs.Face("Y")! : StoreSearchGlyphText;
            GpDlPauseGlyphHost.Child = ps ? PlayStationGlyphs.Face("A")! : GpDlPauseGlyph;
            GpDlCancelGlyphHost.Child = ps ? PlayStationGlyphs.Face("X")! : GpDlCancelGlyph;
        }

        private void OnPadFaceChanged()
        {
            // The listener thread notices the pad; the screens are drawn on the UI thread's.
            DispatcherQueue.TryEnqueue(() =>
            {
                ApplyButtonFaces();
                _blades?.RefreshGlyphs();
                // The footer keeps its hints by glyph and words, and a PlayStation "A" and an Xbox "A"
                // spell the same: rebuild it rather than compare again.
                ForgetFooterHints();
                _footerShown.Clear();
                UpdateFooter();
            });
        }

        private void PrevTab_Tapped(object sender, TappedRoutedEventArgs e) => SwitchTab(-1);
        private void NextTab_Tapped(object sender, TappedRoutedEventArgs e) => SwitchTab(+1);
        private void OptionsButton_Tapped(object sender, TappedRoutedEventArgs e) => _gameOptions.OpenOptions();
        private void Settings_Tapped(object sender, TappedRoutedEventArgs e) => OpenSettings();
        private void Power_Tapped(object sender, TappedRoutedEventArgs e) => OpenHomeMenu(MenuTab.System);
        private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => CloseAllPanels();
        private void DownloadIndicator_Tapped(object sender, TappedRoutedEventArgs e) { CloseAllPanels(); _gamePage.Close(); ShowDownloads(); }

        // ── Data → UI ───────────────────────────────────────────────────

        private void Rebuild()
        {
            try { RebuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/rebuild] {ex}"); }
        }

        private void RebuildCore()
        {
            _libraryFeed.Invalidate();
            _homeSurface.Build();
            _librarySurface.Build();
            UpdateFooter();
            if (LauncherIsActive) _gamePage.Refresh();
        }

        /// <summary>Go to Home or Library from outside (Game Bar buttons), to Scarlett's menu on its System tab, or to Settings → Controller on the Desktop map (desktop controls' layout card).</summary>
        public void GoTo(string? where)
        {
            if (_gameMenu.IsOpen) _gameMenu.CloseForShell();
            if (_panels.Count > 0) DebugLogger.Log($"[Shell] going to {where ?? "the front"}: closing {_panels.Count} open panels ({_panels[^1].Title})");
            CloseAllPanels();
            _gamePage.Close();
            if (where == ShellTabs.Library) { _librarySurface.LeaveDownloads(); ShowTab(_librarySurface); }
            else if (where == ShellTabs.Home) ShowTab(_homeSurface);
            else if (where == "system") { ShowTab(_homeSurface); OpenHomeMenu(MenuTab.System); }
            else if (where == DesktopMapPlace) { ShowTab(_homeSurface); OpenDesktopMapSettings(); }
        }

        // ── Shared ──────────────────────────────────────────────────────

        private ShellNotice _notice = null!;

        /// <summary>A notification at the top of the screen (<see cref="ShellNotice"/>); how long it stays follows its kind.</summary>
        private void ShowToast(string text, NoticeKind kind = NoticeKind.Info) => _notice.Show(text, kind);

        private static async Task OpenUriAsync(string uri)
        {
            try { await Launcher.LaunchUriAsync(new Uri(uri)); }
            catch (Exception ex) { DebugLogger.Log($"[Shell] open {uri} failed: {ex.Message}"); }
        }

        private (int? Percent, bool Charging) BatteryState()
        {
            try
            {
                var report = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                if (report.FullChargeCapacityInMilliwattHours is int full && full > 0 && report.RemainingCapacityInMilliwattHours is int rem)
                    return ((int)Math.Round(100.0 * rem / full), report.Status == Windows.System.Power.BatteryStatus.Charging);
            }
            catch { }
            return (null, false);
        }

        private string ClockString() => DateTime.Now.ToString(SettingsStore.Data.Clock24h ? "HH:mm" : "h:mm tt");

        private void UpdateStatus()
        {
            _ = _friendsFeed.RefreshAsync();
            ClockText.Text = ClockString();
            _homeSurface.RefreshQuickResumeAges();
            var (pct, charging) = BatteryState();
            if (pct is int p)
            {
                BatteryText.Text = p + "%";
                // Segoe Fluent battery glyphs: 0xEBA0..0xEBAA (discharging), 0xEBAB..0xEBB5 (charging)
                BatteryIcon.Glyph = ((char)((charging ? 0xEBAB : 0xEBA0) + Math.Clamp(p / 10, 0, 10))).ToString();
                BatteryReading.Visibility = Visibility.Visible;
            }
            else BatteryReading.Visibility = Visibility.Collapsed;
        }
    }
}
