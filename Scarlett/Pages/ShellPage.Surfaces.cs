using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Layout;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // The screens moved out of ShellPage (docs/modular-architecture.md, phase 2), and what the shell offers them.
    public sealed partial class ShellPage : IShellHost
    {
        /// <summary>Quick Resume as Home shows it: the game page, the game menu and the living-room menus share it with Home.</summary>
        private readonly HomeFeed _homeFeed;

        /// <summary>The Home tab, which ≡ Options asks for the game its hero shows, and the shell tells when the cursor moves.</summary>
        private readonly HomeSurface _homeSurface;

        /// <summary>The library as titles: the Library tab, and the game page, ≡ Options and the other tabs finding a game's title.</summary>
        private readonly LibraryFeed _libraryFeed;

        /// <summary>The Library tab, which ≡ Options asks for its focused game, and the shell sends to a section.</summary>
        private readonly LibrarySurface _librarySurface;

        /// <summary>Friends from every linked service: the Friends tab, and Home's "is playing" line.</summary>
        private readonly FriendsFeed _friendsFeed;

        /// <summary>The Store's shelves and games: the Store tab, the game page's store data, and Game Pass games opened there.</summary>
        private readonly StoreFeed _storeFeed;

        /// <summary>Game Pass's catalog and lists: the Game Pass tab, and the Store's Game Pass shelf.</summary>
        private readonly GamePassFeed _gamePassFeed;

        /// <summary>The Game Pass tab, which ≡ Options asks for its focused game.</summary>
        private readonly GamePassSurface _gamePassSurface;

        /// <summary>The Store tab, which ≡ Options asks for its focused game.</summary>
        private readonly StoreSurface _storeSurface;

        /// <summary>The game page, over the tabs; ≡ Options, the launch code and the shell's refreshes reach it here.</summary>
        private readonly GamePageSurface _gamePage;

        /// <summary>The loading screen and the hand-over to the game, behind the game page; MainWindow reaches it through the members below.</summary>
        private readonly LaunchSurface _launch;

        /// <summary>The Quick Resume screen, which Home, the game page and the game menu put up while a game wakes.</summary>
        private readonly ResumeTransition _resume;

        /// <summary>The control switch's progress window, the surface stack's modal layer while it is up.</summary>
        private readonly ControlSwitchSurface _controlSwitch;

        /// <summary>The control switch and the prompts that start one, which ≡ Options, Settings → Performance and MainWindow reach.</summary>
        private readonly ControlSwitchFlow _controlSwitchFlow;

        /// <summary>The living room's own menus (Quick settings, Running games, a checkout on the phone), which the game menu and Settings open.</summary>
        private readonly LivingRoomPanels _livingRoom;

        /// <summary>Scarlett's menu, over a game or over Home: MainWindow and the services reach it through the members below.</summary>
        private readonly GameMenuSurface _gameMenu;

        /// <summary>Settings, a panel on <see cref="_panels"/>: the shell opens it and builds its categories' rows.</summary>
        private readonly SettingsSurface _settings;

        /// <summary>The controller map editor: Settings → Controller and Desktop controls, and the in-game menu's controller map.</summary>
        private readonly ControllerPages _controllerPages;

        /// <summary>≡ Options and what its rows open, which the header, the game page, Library → Achievements and Settings → Storage reach.</summary>
        private readonly GameOptionsPanels _gameOptions;

        /// <summary>The welcome tour, the surface stack's guide while it runs; the shell reaches it through the members below.</summary>
        private readonly WelcomeTourSurface _tour;

        /// <summary>The text entry page, which ≡ Options, adding games and Settings → Accounts open.</summary>
        private readonly TextEntry _textEntry;

        /// <summary>Adding games, apps and emulated games, which the Library, Settings, ≡ Options and MainWindow reach.</summary>
        private readonly AddGamePanels _addGame;

        /// <summary>The store sign-ins and Store setup, which Settings → Accounts and getting a store game reach.</summary>
        private readonly SignInPanels _signIn;

        /// <summary>
        /// What Scarlett's screens and (from phase 6) plugins contribute: the tabs, the Settings categories, the rows of
        /// ≡ Options. Scarlett's own are registered by the constructor.
        /// </summary>
        private readonly ContributionRegistry _contributions;

        /// <summary>What outlives this page: the feeds and the registry above are the session's (MainWindow keeps it across rebuilds).</summary>
        private readonly ShellSession _session;

        /// <summary>Every subscription, timer and static callback this page and its screens hold outside it, released by <see cref="TearDown"/>.</summary>
        internal ShellLifetime Lifetime { get; } = new();

        ShellLifetime IShellHost.Lifetime => Lifetime;

        /// <summary>
        /// The tabs (nav.tab), hidden ones too, in the header's order as the constructor registered them: the header's labels
        /// and the views go by their place here.
        /// </summary>
        private readonly IReadOnlyList<Contribution<NavTab, ScarlettSettingsData>> _tabs;

        private readonly SurfaceStack _surfaces = new();

        /// <summary>The tab showing: the surface stack's base (Home from the start).</summary>
        private ISurface ShowingTab => (ISurface)_surfaces.Base!;

        private int TabPlace(ISurface tab)
        {
            for (int i = 0; i < _tabs.Count; i++)
                if (_tabs[i].Value.Surface == tab) return i;
            return -1;
        }

        private ISurface TabById(string id) => _tabs.First(tab => tab.Id == id).Value.Surface;

        /// <summary>
        /// The built-in tabs (nav.tab), left to right along the header, a hundred apart so a plugin's page can go between two.
        /// Game Pass, the Store and Friends show unless their Hide* setting is on. Called by the constructor, once the XAML is
        /// loaded and <see cref="_friendsFeed"/>, <see cref="_homeSurface"/>, <see cref="_librarySurface"/>,
        /// <see cref="_gamePassSurface"/> and <see cref="_storeSurface"/> exist.
        /// </summary>
        private void RegisterTabs()
        {
            AddTab(_homeSurface, L10n.Get("Home"), "\uE80F", 0);                                      // Home
            AddTab(_librarySurface, L10n.Get("Library"), "\uE8F1", 100);                              // Library
            // The service's name as the icon, not translated: its own mark (the Xbox sphere) is Microsoft's.
            AddTab(_gamePassSurface, L10n.Get("GamePass"), "\uE7FC", 200, d => !d.HideGamePass, words: "GAME\nPASS");
            AddTab(_storeSurface, L10n.Get("Store"), "\uE719", 300, d => !d.HideStore);               // Shop
            AddTab(new FriendsSurface(this, _friendsFeed, FriendsView, _layouts), L10n.Get("Friends"), "\uE716", 400, d => !d.HideFriends); // People
        }

        /// <summary>A tab under its screen's ID, shown for the settings unless <paramref name="visible"/> says otherwise.</summary>
        private void AddTab(ISurface surface, string label, string glyph, int order, Func<ScarlettSettingsData, bool>? visible = null, string? words = null) =>
            _contributions.Add(ShellContributions.Tabs, surface.Id, new NavTab(surface, label, glyph, words), order, visible);

        // ── Scarlett's menu, as MainWindow, the services and the rest of the shell ask for it ──

        public bool GameMenuOpen => _gameMenu.IsOpen;

        internal bool HomeMenuOpen => _gameMenu.HomeMenuOpen;

        /// <summary>The window of the game or app Scarlett's menu is open over; none with no menu open, or over Home.</summary>
        internal IntPtr GameMenuWindow => _gameMenu.IsOpen && !_gameMenu.HomeMenuOpen ? _gameMenu.GameWindow : IntPtr.Zero;

        /// <summary>The menu is open over a game (not over Home): the game's controller setup and Lossless Scaling wait.</summary>
        internal bool GameMenuOverGame => _gameMenu.OverGame;

        /// <summary>The game under the menu, when it is open over a game.</summary>
        internal Game? GameMenuGame => _gameMenu.MenuGame;

        /// <summary>The menu over a game (the Command Center button, Legion L, View + Menu, the keyboard shortcut).</summary>
        internal void OpenGameMenu(Game g, IntPtr hwnd, bool paused, bool allowFreeze, MenuPresentation presentation, MenuBackdrop? backdrop = null, long pressedAt = 0)
        {
            HideWelcomeTour();
            _gameMenu.OpenGameMenu(g, hwnd, paused, allowFreeze, presentation, backdrop, pressedAt);
        }

        /// <summary>The menu over Home (<see cref="GameMenuSurface.OpenHomeMenu"/>), while Scarlett is up and the tour lets it open.</summary>
        internal void OpenHomeMenu(MenuTab? tab = null)
        {
            if (!_shellActive || _gameMenu.TourPreviewShowing) return;
            // The tour holds most presses back, so the menu would trap them: it opens only at the stop that teaches it.
            if (TourActive && _tour.Stop != TourStop.System) return;
            // That stop teaches the System tab: the menu opens there (elsewhere it opens on its Game tab).
            if (TourActive) tab ??= MenuTab.System;
            _gameMenu.OpenHomeMenu(tab);
        }

        /// <summary>View at Home: open the menu, or close it if it is open over Home.</summary>
        internal void ToggleHomeMenu()
        {
            if (HomeMenuOpen) _gameMenu.CloseHomeMenu();
            else if (!_gameMenu.IsOpen) OpenHomeMenu();
        }

        /// <summary>The quick menu is open: the sidebar beside a game or app that keeps running.</summary>
        internal bool QuickMenuOpen => _gameMenu.QuickOpen;

        /// <summary>
        /// The quick menu over <paramref name="target"/> (the window in front; <paramref name="game"/> its library game,
        /// if any): <see cref="GameMenuSurface.OpenQuickMenu"/>. False when it can't open now (Scarlett's shell isn't up,
        /// the tour runs, another menu is open, or its window failed): the caller falls back.
        /// </summary>
        internal bool OpenQuickMenu(IntPtr target, Game? game)
        {
            if (!_shellActive || _gameMenu.TourPreviewShowing || TourActive || _gameMenu.IsOpen)
            {
                DebugLogger.Log($"[QuickMenu] not opening: shell active={_shellActive}, tour={TourActive || _gameMenu.TourPreviewShowing}, menu open={_gameMenu.IsOpen}");
                return false;
            }
            return _gameMenu.OpenQuickMenu(target, game);
        }

        /// <summary>Close the quick menu (<see cref="GameMenuSurface.CloseQuickMenu"/>).</summary>
        internal void CloseQuickMenu(string why, bool giveBack) => _gameMenu.CloseQuickMenu(why, giveBack);

        /// <summary>The quick menu keeps its place without the focus for this long (<see cref="GameMenuSurface.HoldQuickFocus"/>).</summary>
        internal void HoldQuickFocus(int ms) => _gameMenu.HoldQuickFocus(ms);

        /// <summary>The open quick menu asks for the focus again (<see cref="GameMenuSurface.RetakeQuickFocus"/>).</summary>
        internal void RetakeQuickFocus() => _gameMenu.RetakeQuickFocus();

        /// <summary>The quick menu's Full menu row (Y) asks for the full in-game menu over this game, in front of it.</summary>
        internal event Action<Game, IntPtr>? FullMenuRequested
        {
            add => _gameMenu.FullMenuRequested += value;
            remove => _gameMenu.FullMenuRequested -= value;
        }

        /// <summary>The quick menu couldn't take the focus and closed: the game (null: none) and window it was over, for the fallback.</summary>
        internal event Action<Game?, IntPtr>? QuickMenuFailed
        {
            add => _gameMenu.QuickMenuFailed += value;
            remove => _gameMenu.QuickMenuFailed -= value;
        }

        /// <summary>Back to the game: give it the screen again and unpause it (over Home, the menu just closes).</summary>
        public void ResumeFromMenu(bool unpause = true) => _gameMenu.ResumeFromMenu(unpause);

        internal void CloseGameMenuWindow() => _gameMenu.CloseGameMenuWindow();

        // ── Launching, as MainWindow and the rest of the shell ask for it ──

        /// <summary>The loading screen is kept on top while a game starts.</summary>
        internal bool GameStarting => _launch.GameStarting;

        /// <summary>The loading screen's own window goes for good (Scarlett is closing).</summary>
        internal void CloseLoadingSurface() => _launch.CloseLoadingSurface();

        /// <summary>Play on the game page (or on ≡ Options for the game it shows).</summary>
        private void ConfirmLaunch() => _launch.Launch();

        // ── The welcome tour, as the rest of the shell and MainWindow ask for it ──

        private bool TourActive => _tour.TourActive;

        /// <summary>Start the tour the first time the launcher shows Home after setup; keep it on screen while it runs.</summary>
        private void ShowWelcomeTourIfNeeded() => _tour.ShowWelcomeTourIfNeeded();

        /// <summary>Take the tour off screen without finishing it (the launcher went away); it starts over next time.</summary>
        private void HideWelcomeTour() => _tour.HideWelcomeTour();

        /// <summary>Settings → Updates and about → Take the tour.</summary>
        private void RestartWelcomeTour() => _tour.RestartWelcomeTour();

        /// <summary>The Command Center button while the tour asks for it: the tour shows its preview of the menu.</summary>
        internal bool TryOpenTourMenu() => _tour.TryOpenTourMenu();

        // ── Adding emulated games, as MainWindow asks for it ──

        /// <summary>The update screen's "Look for emulated games" (<see cref="AddGamePanels.OpenAddEmulatedGames"/>).</summary>
        internal void OpenAddEmulatedGames() => _addGame.OpenAddEmulatedGames();

        /// <summary>First-run setup's "Look for emulated games" (<see cref="AddGamePanels.OpenAddEmulatedGamesAfterTour"/>).</summary>
        internal void OpenAddEmulatedGamesAfterTour() => _addGame.OpenAddEmulatedGamesAfterTour();

        /// <summary>After setup's LaunchBox switch: turn LaunchBox metadata on and download its database, with notices.</summary>
        internal void GetLaunchBoxMetadata()
        {
            SettingsStore.Data.LaunchBoxMetadataEnabled = true;
            SettingsStore.Save();
            _ = GameMetadataService.UpdateLaunchBoxWithNoticesAsync(ShowToast);
        }

        // ── The control switch, as MainWindow asks for it ──

        /// <summary>Living-room PCs leave power to Windows: give an Ally's power control back to Armoury Crate (<see cref="ControlSwitchFlow.HandPowerBackForLivingRoom"/>).</summary>
        internal void HandPowerBackForLivingRoom() => _controlSwitchFlow.HandPowerBackForLivingRoom();

        /// <summary>
        /// Steam's sign-in read from Scarlett's browser, for the friends feed (<see cref="SignInPanels.LoadSteamSessionAsync"/>).
        /// The feed is made before the sign-ins, which refresh it; it reads the sign-in only when it refreshes, after start.
        /// </summary>
        private Task LoadSteamSessionAsync() => _signIn.LoadSteamSessionAsync();

        // ── What the shell offers its screens ──

        bool IShellHost.IsShowing(ISurface surface) => ShowingTab == surface;

        bool IShellHost.HasFocus(ISurface surface) => InContent && ShowingTab == surface;

        void IShellHost.UpdateFooter() => UpdateFooter();

        void IShellHost.GoHome() => ShowTab(_homeSurface);

        void IShellHost.Leave(PadButton button) => Leave(button);

        (string? Region, int Place) IShellHost.Cursor(ISurface surface) =>
            ShowingTab == surface && !_focus.Cursor.InFrame ? (_focus.Cursor.Region, _focus.Cursor.Place) : (null, 0);

        void IShellHost.MoveCursor(string? region, int place)
        {
            if (region != null) CursorTo(new FocusSpot(false, region, place));
            else if (_focus.Start is { } start) CursorTo(start);
        }

        void IShellHost.OpenTitle(string title)
        {
            if (_libraryFeed.EntryForTitle(title) is LibraryEntry entry) _gamePage.OpenEntry(entry);
            else _gamePage.OpenStoreProduct(new StoreGame { Key = UnifiedStore.Key(title), Title = title });
        }

        LibraryEntry? IShellHost.EntryForTitle(string title) => _libraryFeed.EntryForTitle(title);

        Task IShellHost.LoadSquareArtAsync(Game game, Grid tile) => _homeSurface.LoadSquareArtAsync(game, tile);

        // A link opens in another app, which a theme preview holds back (docs/theme-packages.md, section 4).
        void IShellHost.OpenUri(string uri)
        {
            if (!ThemePreview.Holds(PreviewGate.LeaveScarlett)) _ = OpenUriAsync(uri);
        }

        void IShellHost.OpenStoreProduct(StoreGame game) => _gamePage.OpenStoreProduct(game);

        void IShellHost.OpenCatalogGrid<T>(string eyebrow, string title, IEnumerable<CoverItem> items, Action<T> open) =>
            OpenCatalogGrid(eyebrow, title, items, open);

        void IShellHost.RefreshFocus() => RefreshFocusVisuals();

        bool IShellHost.CursorInContent => InContent && !CursorOnSearch;

        bool IShellHost.SearchHasCursor(ISurface surface) => InContent && CursorOnSearch && ShowingTab == surface;

        void IShellHost.BeginSearch() => BeginSearch();

        void IShellHost.LeaveSearch(bool toHeader) => LeaveSearch(toHeader);

        void IShellHost.SelectContentWithPointer() => SelectCatalogContent();

        bool IShellHost.LauncherIsActive => LauncherIsActive;

        void IShellHost.RefreshPresentation() => RefreshPresentation();

        void IShellHost.UpdateAmbient() => UpdateAmbient();

        bool IShellHost.PageOrMenuOpen => _gamePage.IsOpen || _gameMenu.IsOpen;

        bool IShellHost.RailHasCursor(ISurface surface) => _focus.On(ScreenRegions.Rail) && ShowingTab == surface;

        void IShellHost.OpenEntry(LibraryEntry entry) => _gamePage.OpenEntry(entry);

        void IShellHost.OpenGame(Game game) => _gamePage.OpenGame(game);

        void IShellHost.OpenAchievements(Game game) => _gameOptions.OpenAchievementsFromLibrary(game);

        void IShellHost.OpenRecentUnlocks() => _gameOptions.OpenRecentUnlocks();

        void IShellHost.OpenAddProgram(bool isApp) => _addGame.OpenAddPicker(isApp);

        void IShellHost.OpenAddEmulated() => _addGame.OpenAddEmulated();

        void IShellHost.OpenPanel(PadPanel panel) => Push(panel);

        void IShellHost.Confirm(PanelSide side, string question, string yes, Action action) => Confirm(side, question, yes, action);

        void IShellHost.ShowToast(string text, NoticeKind kind) => ShowToast(text, kind);

        void IShellHost.HideToast() => _notice.Hide();

        void IShellHost.OpenStorageToFreeSpace() => OpenStorageToFreeSpace();

        void IShellHost.OpenLibrary() => ShowTab(_librarySurface);

        void IShellHost.OpenOptions() => _gameOptions.OpenOptions();

        Task IShellHost.ResumeSuspendedAsync(Game game) => _resume.ResumeSuspendedAsync(game);

        void IShellHost.Rebuild() => Rebuild();

        void IShellHost.OpenOverlay(ISurface overlay) => _surfaces.Push(overlay);

        void IShellHost.CloseOverlay(ISurface overlay) => _surfaces.Remove(overlay);

        void IShellHost.OpenOverPanels(ISurface overlay) => _surfaces.PushOverPanels(overlay);

        // Only for an overlay that is open: asked for one that has closed already (the card, hidden again by a late
        // message after it opened a page), there is nothing over it, and the panels open now are not its to close.
        void IShellHost.ClosePanelsOver(ISurface overlay)
        {
            if (_surfaces.Contains(overlay)) _panels.CloseAbove(_surfaces.PanelsUnder(overlay));
        }

        // The tab names are the same strings the page's Back button names its tab by.
        string IShellHost.BackLabel => _catalogBehindGame != null ? L10n.Get("Back") : _tabs[TabPlace(ShowingTab)].Value.Label;

        void IShellHost.PageClosed(bool back) => FinishCatalogGame(back);

        bool IShellHost.Launching => _launch.Launching;

        void IShellHost.Launch() => _launch.Launch();

        void IShellHost.StartGame(Game game)
        {
            _gamePage.OpenGame(game);
            if (_gamePage.LaunchGame?.Key == game.Key) _launch.Launch();
        }

        void IShellHost.LoadingScreenInput(PadButton button) => _launch.HandleInput(button);

        void IShellHost.KeepQuickMenuOnTop() => _gameMenu.KeepQuickOnTop();

        void IShellHost.ClosePanel() => Pop();

        Task IShellHost.GetStoreItemAsync(StoreItem item) => GetStoreItemAsync(item);

        void IShellHost.OpenPhoneCheckout(string checkout)
        {
            if (!ThemePreview.Holds(PreviewGate.Buy)) _livingRoom.OpenPhoneCheckout(checkout);
        }

        void IShellHost.OpenSettingsPage(PadPanel page, string name) => PushSettingsPage(page, name);

        void IShellHost.CloseAllPanels() => CloseAllPanels();

        void IShellHost.RefreshGamePage() => _gamePage.Refresh();

        void IShellHost.FocusShell() => Focus(FocusState.Programmatic);

        void IShellHost.HandleKey(object sender, KeyRoutedEventArgs e) => OnKeyDown(sender, e);

        void IShellHost.GoTo(string where) => GoTo(where);

        void IShellHost.ShowResumeTransition(Game game) => _resume.Show(game);

        void IShellHost.HideResumeTransition(int delayMs) => _resume.Hide(delayMs);

        TimeSpan IShellHost.ResumeTransitionTime => ResumeTransition.Time;

        void IShellHost.ExitToDesktop()
        {
            if (!ThemePreview.Holds(PreviewGate.LeaveScarlett)) ExitToDesktopRequested?.Invoke(this, EventArgs.Empty);
        }

        bool IShellHost.InDesktopMode => Services.DesktopMode.Active;

        DesktopPowerRow IShellHost.DesktopModeRow => Services.DesktopMode.PowerRow;

        void IShellHost.BackToScarlett(Action? then) => _ = Services.DesktopMode.ReturnAsync(ShellTabs.Home, then);

        void IShellHost.CloseScarlett()
        {
            if (!ThemePreview.Holds(PreviewGate.LeaveScarlett)) Services.DesktopMode.Quit();
        }

        /// <summary>A message in the shell's toast, for MainWindow (desktop mode's "stayed in Xbox mode").</summary>
        internal void ShowShellToast(string text) => ShowToast(text);

        void IShellHost.OpenSettings() => OpenSettings();
        void IShellHost.OpenQuickTabsSettings() => OpenQuickTabsSettings();

        void IShellHost.OpenControllerMap(Game? game, bool inGames) => _controllerPages.OpenControllerMap(game, inGames);

        bool IShellHost.GameMenuOpen => _gameMenu.IsOpen;

        void IShellHost.OpenOnGameMenu(PadPanel panel) => Push(panel, _gameMenu.Overlay);

        /// <summary>Whether <paramref name="panel"/> is the page the controller drives now: Settings' page on top, or the in-game menu's top panel.</summary>
        bool IShellHost.TakesController(PadPanel panel) =>
            !Services.Sleep.SleepCoordinator.Active && _controlSwitch.Window == null && !_surfaces.PanelsCovered
            && _panels.Count > 0 && (_panels[^1] == panel || ActiveSettings?.ActivePage == panel);

        // The frame counter's setup installs a task with an admin prompt: held back in a theme preview.
        void IShellHost.RunFpsSetup()
        {
            if (!ThemePreview.Holds(PreviewGate.Install)) RunFpsSetup();
        }

        bool IShellHost.ShellVisible => Visibility == Visibility.Visible;

        FrameworkElement? IShellHost.TopPanel => _panels.Count > 0 ? _panels[^1] : null;

        bool IShellHost.IsPanelOpen(PadPanel panel) => _panels.Contains(panel);

        ISurface IShellHost.ShowingTab => ShowingTab;

        bool IShellHost.ButtonHeld(PadButton button) => _input.IsHeld(button);

        bool IShellHost.IsTabVisible(string id) => IsTabVisible(id);

        void IShellHost.FillLosslessScalingCard(StackPanel body, Game game, Func<string, Func<string>, Action?, Action<int>?, string?, Border> row) =>
            FillLosslessScalingCard(body, game, row);
    }
}
