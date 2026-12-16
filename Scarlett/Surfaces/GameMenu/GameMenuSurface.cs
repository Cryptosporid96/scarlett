using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Plugins;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Windows.UI;
using static Scarlett.Surfaces.GameMenuState;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The shell's elements the menu shows itself among, in ShellPage.xaml: the frame (<see cref="Root"/>), where the menu goes
    /// full screen or as a sidebar; the toast, which moves into the menu's window over a game; and the guided tour, which
    /// the sidebar sits below.
    /// </summary>
    internal sealed class GameMenuParts
    {
        public required Grid Root;
        public required Grid WelcomeTour;
        /// <summary>Where the full menu's tab bar and page go over a game (Scarlett Default's <c>gamemenu.json</c>), drawn each time the menu is built.</summary>
        public required MenuArrangement MenuLayout;
        /// <summary>Where Quick access's tab strip, page, Full menu row and foot go inside the card (Scarlett Default's <c>quickaccess.json</c>), drawn each time it is built.</summary>
        public required MenuArrangement CardLayout;
    }

    /// <summary>
    /// Scarlett's menu: the Command Center button opens it full screen over a running game (its tabs along a top bar or
    /// down a side rail, Settings → Appearance → Menu layout), and as Quick access's card over Home when Scarlett itself is in
    /// front (as View does there). Games are held in place while the overlay is open. Games that cannot be frozen use
    /// Escape to pause. Tabs: Game (over a game resume, home, suspend, close, quick tiles; on the card what is open and
    /// what was played lately), Performance (power, the screen, graphics, the overlay; Command Center's tiles on the card),
    /// Controller, System (power at the far end). Settings go through the same commands as the Game Bar widget
    /// (CommandCenterBridge).
    ///
    /// The view for <see cref="GameMenuViewModel"/>, on the surface stack over everything else while it is open. Over a game
    /// it shows in a window of its own over the game, which shows through it, darkened: frozen under a window that leaves
    /// it the focus, or running under one that takes the focus (<see cref="MenuPresentation"/>). In Scarlett's window,
    /// brought to the front over a blurred copy of the game, when no window can be shown over the game or the menu's
    /// window can't have the focus. The panels it opens (Settings, the controller maps, the living room's Quick
    /// settings), the resume screen and the tour are the shell's, reached through <see cref="IShellHost"/>.
    ///
    /// The card, "Quick access" (GameMenuSurface.QuickMenu.cs and .QuickGameTab.cs), is drawn the same over Home (in
    /// Scarlett's window) and as the quick menu (in a window of its own beside a game or app that keeps running), with
    /// every tab. One of the three presentations is open at a time. Which tabs, Game tab buttons, sections and quick tiles
    /// show, in what order, is the model's (GameMenuEntries); the view draws each by its ID.
    /// </summary>
    internal sealed partial class GameMenuSurface : ISurface
    {
        private sealed class MenuItem
        {
            public Border El = null!;
            public int Row, Col;
            public Action? Activate;
            /// <summary>Runs a model action, which asks the theme preview's gate itself (Press): Home and Resume go on during a preview.</summary>
            public bool AsksItself;
            public Action<int>? Adjust;
            public Action<JsonObject>? Update;
            /// <summary>Y: close (for a suspended game's card).</summary>
            public Action? Close;
            /// <summary>X: force close (for a suspended game's card), after a confirmation.</summary>
            public SuspendedGame? Suspended;
            /// <summary>
            /// X: close it, after a question (a row of Quick access's Resume list). <see cref="XLabel"/> is what the
            /// list's "X  …" hint says while the cursor is on it.
            /// </summary>
            public Action? X;
            public string? XLabel;
            /// <summary>
            /// The kind of change <see cref="X"/> is, for a theme preview to hold back: closing (the Resume list's rows),
            /// or a Quick access change (the Power tile's way of control).
            /// </summary>
            public PreviewGate XGate = PreviewGate.Close;
            /// <summary>
            /// A takes hold of it (a slider tile): Left / Right then go to <see cref="Adjust"/> and focus stays on it until
            /// A or B lets go. Not held, Left / Right move the focus as usual.
            /// </summary>
            public bool Grab;
            /// <summary>Draws it held (true) or let go.</summary>
            public Action<bool>? Grabbed;
            /// <summary>Its border while it doesn't have the focus (a faint edge on the Game tab's tiles); none when null.</summary>
            public Brush? Idle;
            /// <summary>Runs when A lets go of a held tile (a choice that is applied once picked: Lossless Scaling's frame generation).</summary>
            public Action? Commit;
            /// <summary>A tile: Left / Right move the focus, unless it is held (they adjust it then).</summary>
            public bool Tile;
            /// <summary>What the description panel beside the settings rows shows for it: the row's label and description.</summary>
            public string? Title, Detail;
            /// <summary>A live line under the description ("Now drawing 14.2 W"), or null for none.</summary>
            public Func<string?>? Extra;
            /// <summary>An action row's A keycap: shown only while the row is the one lit, so the hint reads
            /// where the cursor is and nowhere else.</summary>
            public UIElement? Hint;
            /// <summary>What shows in the <see cref="Hint"/>'s place while the item is not the one lit (the Power tile's "Power" label).</summary>
            public UIElement? Unlit;
            /// <summary>Its words that show whole while it is the one lit (scrolled or wrapped): UpdateMenuFocus tells them.</summary>
            public List<FitText>? Fits;

            /// <summary>Adds words to <see cref="Fits"/> (none for a null).</summary>
            public MenuItem Fit(params FitText?[] fits)
            {
                foreach (var fit in fits)
                    if (fit != null) (Fits ??= new List<FitText>()).Add(fit);
                return this;
            }

            /// <summary>Its words back to one line, still: the item is put away (the rows built anew, the menu closed).</summary>
            public void Unfocus()
            {
                if (Fits == null) return;
                foreach (var fit in Fits) fit.Focused = false;
            }
        }

        private readonly IShellHost _host;
        private readonly HomeFeed _homeFeed;
        private readonly HomeSurface _homeSurface;
        private readonly LivingRoomPanels _livingRoom;
        private readonly GameMenuParts _ui;
        private readonly GameMenuViewModel _model;

        /// <param name="homeSurface">Home, behind the menu over Home: its hero shows the default power limit, and a game suspended from the menu is picked in its Quick Resume.</param>
        /// <param name="livingRoom">The living room's own menus, which the System tab opens on a living-room PC.</param>
        /// <param name="plugins">The session's plugins, whose Quick access tabs follow the menu's own.</param>
        public GameMenuSurface(IShellHost host, HomeFeed homeFeed, HomeSurface homeSurface, LivingRoomPanels livingRoom, GameMenuParts ui, PluginHost plugins)
        {
            _host = host;
            _homeFeed = homeFeed;
            _homeSurface = homeSurface;
            _livingRoom = livingRoom;
            _ui = ui;
            _plugins = plugins;
            _model = new GameMenuViewModel(() => QuickResume.Games, () => _menuState, () => PowerService.Supported, Press,
                QuickRunningRows, QuickPlayedRows, key => SettingsStore.Data.HiddenGames.Contains(key),
                where => plugins.Tabs(where, IsTabHidden).Select(t => t.Key).ToList(),
                () => new QuickTabArrangement(SettingsStore.Data.QuickTabOrder, SettingsStore.Data.QuickTabsHidden));
            // Plugins add and take tabs while the menu is open; the tab on screen is told when it leaves, the page too.
            host.Lifetime.On(() => plugins.TabsChanged += OnPluginTabsChanged, () => plugins.TabsChanged -= OnPluginTabsChanged, "PluginHost.TabsChanged");
            host.Lifetime.Defer(LeavePluginTab, "the plugin tab on screen");
            _model.LoadBoard(SavedCommandCenterBoard());
            GameMenuOverlay.SizeChanged += (_, _) => FitMenuList();
            // The Game tab over Home as last built (QuickGameBuild) goes when what it shows may look different. First, so
            // a rebuild for new pad faces (OnPadFaceChanged) doesn't find it.
            host.Lifetime.On(() => Palette.Changed += DropQuickGameBuild, () => Palette.Changed -= DropQuickGameBuild, "Palette.Changed");
            host.Lifetime.On(() => PadFace.Changed += DropQuickGameBuild, () => PadFace.Changed -= DropQuickGameBuild, "PadFace.Changed");
            host.Lifetime.On(() => SettingsStore.Changed += DropQuickGameBuild, () => SettingsStore.Changed -= DropQuickGameBuild, "SettingsStore.Changed");
            host.Lifetime.On(() => LibraryService.Changed += DropQuickGameBuild, () => LibraryService.Changed -= DropQuickGameBuild, "LibraryService.Changed");
            host.Lifetime.On(() => QuickResume.Changed += DropQuickGameBuild, () => QuickResume.Changed -= DropQuickGameBuild, "QuickResume.Changed");
            // The card's frame over Home as last built (HomeCard) goes the same way when its look may change; an app's
            // icon file as last found (AppIconFiles) when the library changes.
            host.Lifetime.On(() => Palette.Changed += DropHomeCard, () => Palette.Changed -= DropHomeCard, "Palette.Changed");
            host.Lifetime.On(() => PadFace.Changed += DropHomeCard, () => PadFace.Changed -= DropHomeCard, "PadFace.Changed");
            host.Lifetime.On(() => SettingsStore.Changed += DropHomeCard, () => SettingsStore.Changed -= DropHomeCard, "SettingsStore.Changed");
            host.Lifetime.On(() => LibraryService.Changed += ForgetAppIcons, () => LibraryService.Changed -= ForgetAppIcons, "LibraryService.Changed");
            // The menu draws its own prompts: they follow the pad last touched like every other one
            // (Services\PadFace.cs), so it builds itself again when the faces flip while it is open.
            host.Lifetime.On(() => PadFace.Changed += OnPadFaceChanged, () => PadFace.Changed -= OnPadFaceChanged, "PadFace.Changed");
            // The card over Home is built ahead while Scarlett is idle after start (Warm), so the first opening
            // only has to show it.
            _host.WarmSoon(this);
            // A game preset turned on or off, or put in force or back as the game in front changed: the menu shows what applies now.
            Action presets = () => { if (_menuOpen) RefreshMenuState(); };
            host.Lifetime.On(() => GamePresets.Changed += presets, () => GamePresets.Changed -= presets, "GamePresets.Changed");
            // A graphics change taken in the background once AMD Software ran (AmdGraphics): the menu shows it.
            Action graphics = () => DispatcherQueue.TryEnqueue(() => { if (_menuOpen) RefreshMenuState(); });
            host.Lifetime.On(() => AmdGraphics.Changed += graphics, () => AmdGraphics.Changed -= graphics, "AmdGraphics.Changed");
            // The menu's own windows (over a game, Quick access) go with the page.
            host.Lifetime.Defer(CloseGameMenuWindow, "the game menu's windows");
        }

        // ShellPage.xaml's elements, by their names there.
        private Grid Root => _ui.Root;
        private Grid WelcomeTour => _ui.WelcomeTour;
        private DispatcherQueue DispatcherQueue => GameMenuOverlay.DispatcherQueue;

        // What the menu asks of the shell, by the names it had there.
        private void RefreshPresentation() => _host.RefreshPresentation();
        private void CloseAllPanels() => _host.CloseAllPanels();
        private void ShowToast(string text, NoticeKind kind = NoticeKind.Info) => _host.ShowToast(text, kind);
        private void GoTo(string where) => _host.GoTo(where);
        private void ShowResumeTransition(Game g) => _host.ShowResumeTransition(g);
        private void HideResumeTransition(int delayMs = 0) => _host.HideResumeTransition(delayMs);
        private TimeSpan ResumeTransitionTime => _host.ResumeTransitionTime;
        private void OpenSettings() => _host.OpenSettings();
        private void OpenControllerMap(Game? game, bool inGames) => _host.OpenControllerMap(game, inGames);
        private void RunFpsSetup() => _host.RunFpsSetup();
        private void FillLosslessScalingCard(StackPanel body, Game game, Func<string, Func<string>, Action?, Action<int>?, string?, Border> row) =>
            _host.FillLosslessScalingCard(body, game, row);

        /// <summary>Open over Home, with no game (the model's context): the rows below read it by this name.</summary>
        private bool _menuHome => _model.OverHome;

        public string Id => "game-menu";
        public FrameworkElement View => GameMenuOverlay;
        public string? FocusId => _menuOpen ? _model.FocusId : null;

        public void Activate() { }

        public void Deactivate() { }

        public bool HandleInput(PadButton button)
        {
            GameMenuInput(button);
            return true;
        }

        // The menu draws its own hints; the frame's footer is hidden behind it.
        public void AddHints(List<(string Glyph, string Label)> hints) { }

        public void RefreshFocus()
        {
            if (_menuOpen) UpdateMenuFocus();
        }

        /// <summary>What the model's actions do, by their IDs.</summary>
        private void Press(string id, object? argument)
        {
            // A theme preview holds back what leaves Home or changes something (docs/theme-packages.md, section 4); closing
            // the menu and moving between its tabs go on.
            if (id is GameMenuViewModel.SwitchTo or GameMenuViewModel.SwitchToRunning && ThemePreview.Holds(PreviewGate.Resume)) return;
            if (id == GameMenuViewModel.StartRecent && ThemePreview.Holds(PreviewGate.Launch)) return;
            if (id == GameMenuViewModel.Suspend && ThemePreview.Holds(PreviewGate.Suspend)) return;
            if (id == GameMenuViewModel.CloseGame && ThemePreview.Holds(PreviewGate.Close)) return;
            if (id is GameMenuViewModel.PowerDown or GameMenuViewModel.PowerUp && ThemePreview.Holds(PreviewGate.Power)) return;
            if (id == GameMenuViewModel.FullMenu && ThemePreview.Holds(PreviewGate.GameMenu)) return;
            switch (id)
            {
                case GameMenuViewModel.Resume: ResumeFromMenu(); break;
                case GameMenuViewModel.Home: if (_menuInQuickWindow) QuickMenuGoHome(); else MenuGoHome(); break;
                case GameMenuViewModel.BackToScarlett: DesktopBackToScarlett(); break;
                case GameMenuViewModel.Suspend: MenuSuspend(); break;
                case GameMenuViewModel.CloseGame: MenuAskClose(); break;
                case GameMenuViewModel.SwitchTo when argument is string key: MenuSwitchTo(key); break;
                case GameMenuViewModel.SwitchToRunning when argument is string key: QuickSwitchToRunning(key); break;
                case GameMenuViewModel.StartRecent when argument is string key: QuickStartRecent(key); break;
                case GameMenuViewModel.Close:
                    if (_menuInQuickWindow) CloseQuickMenu("B", giveBack: true);
                    else if (_menuHome) CloseHomeMenu();
                    else ResumeFromMenu();
                    break;
                case GameMenuViewModel.FullMenu: QuickMenuFullMenu(); break;
                case GameMenuViewModel.PowerDown: StepPowerMode(-1); break;
                case GameMenuViewModel.PowerUp: StepPowerMode(+1); break;
            }
        }

        /// <summary>Arrange tabs' glyph (Segoe Fluent: Sort), on the System tab's row and the Settings row that opens the page.</summary>
        internal const string QuickTabsGlyph = "\uE8CB";

        // Names live in resources, so they are read on first use: the type can be touched before the app's resources exist.
        private static readonly Lazy<string[]> MenuTabsOnce = new(() => GameMenuEntries.TabsIn(GameMenuViewModel.OverGameContext).Select(MenuTabName).ToArray());
        /// <summary>The in-game menu's tab names, for previews of it (setup).</summary>
        internal static string[] MenuTabs => MenuTabsOnce.Value;

        private static string MenuTabName(MenuTab tab) => tab switch
        {
            MenuTab.Game => MenuText("Game"),
            MenuTab.Achievements => MenuText("Achievements"),
            MenuTab.Performance => MenuText("Performance"),
            MenuTab.System => MenuText("System"),
            _ => MenuText("Controller"),
        };

        /// <summary>A tab's name in the menu open now: the card (Quick access) names its Performance tab Command Center, after the widget it replaces.</summary>
        private string TabName(MenuTab tab) => _menuCard ? CardTabName(tab) : MenuTabName(tab);

        /// <summary>A built-in tab's name on the card (Quick access), where Performance is Command Center: Settings' Arrange tabs page names them so.</summary>
        internal static string CardTabName(MenuTab tab) => tab == MenuTab.Performance ? MenuText("CommandCenter") : MenuTabName(tab);
        private static readonly (string Id, string Key)[] MenuOverlayStyles = { ("off", "Off"), ("minimal", "Minimal"), ("row", "OverlayRow"), ("compact", "Compact"), ("full", "Full") };
        private static readonly (string Id, string Key)[] MenuOverlayPos = { ("top-left", "TopLeft"), ("top", "Top"), ("top-right", "TopRight"), ("bottom-left", "BottomLeft"), ("bottom-right", "BottomRight") };

        private bool _menuOpen;
        private Game? _menuGame;
        private IntPtr _menuHwnd;
        private bool _menuPaused;
        private readonly List<MenuItem> _menuItems = new();
        private JsonObject? _menuState;
        private DispatcherQueueTimer? _menuTimer;
        private TextBlock? _menuStatus;
        private TextBlock? _menuPauseLabel;
        private FontIcon? _menuPauseIcon;
        // Each tab's look, current or not (the full-screen menu's text tabs, or the sidebar's icons).
        private readonly List<Action<bool>> _menuTabMarks = new();
        private Grid? _menuBody;
        private string _menuClose = "";          // "" / ask / closing
        private DateTime _menuCloseAt;
        private Border? _menuDialog;
        private DateTime _menuLocalAt;
        // A question over the menu waiting for A / B ("force close this suspended game?", "restart the device?").
        private (string Title, string Text, string Yes, Color? YesColor, Action Confirm)? _menuAsk;
        private Border? _menuAskEl;
        // Gameplay clips on the Switch to cards: the highlighted card plays its clip.
        private readonly Dictionary<Border, (ImageBrush Brush, ClipSheet Sheet)> _menuSheets = new();
        private SheetPlayer? _sheetPlayer;
        private Border? _menuHud;
        private StackPanel? _menuList;              // the settings tabs' list
        private FrameworkElement? _menuCloseHint;   // "Y  Close suspended game": shown on a suspended game's card
        private DispatcherQueueTimer? _menuHudTimer;
        /// <summary>The menu over a game is drawn with the side rail (layout C) rather than the top bar (layout A).</summary>
        private bool _menuRail;
        /// <summary>The tile A has taken hold of: Left / Right adjust it, A or B let go (MenuItem.Grab).</summary>
        private MenuItem? _menuGrabbed;
        private FrameworkElement? _menuHintsNormal, _menuHintsGrab;  // the footer's hints, and the ones while a tile is held
        // The live status (paused · playing for · FPS): the Game tab's hero in the top bar layout, the top line in the
        // side rail's. ApplyMenuState fills it in.
        private TextBlock? _menuLiveStatus;
        private TextBlock? _menuHeading;            // the side rail: the settings tab's name in the top line
        private FrameworkElement? _menuTopStatus;   // the side rail: the status in the top line, on the Game tab
        private DateTime? _menuStartedAt;           // when the game started, for "playing for"
        private IReadOnlyList<string>? _menuTileIds; // the quick tiles the tab was built with (GameMenuViewModel.PickTiles)
        private string _menuTileContext = GameMenuViewModel.OverGameContext; // and for which context they were picked
        private ImageSource? _menuBackdropReuse;    // the blurred game, kept when the menu is rebuilt in place
        // The settings tabs' description (full screen), along the foot of the tab: the focused control's title, its
        // description and a live line.
        private FrameworkElement? _menuDetailPanel;
        private FrameworkElement? _menuDetailContent;
        private TextBlock? _menuDetailTitle, _menuDetailText, _menuDetailExtra;
        private MenuItem? _menuDetailShown;
        private ScrollViewer? _menuBoard;           // the settings tabs' cards in columns, paging sideways (full screen)
        private (int Columns, double Width, double Room) _menuBoardShape;   // what the board was laid out for (MenuBoardShape)
        // Live figures that take no focus (the power draw), a choice bar's note and dimming: redrawn with the rows.
        private readonly List<Action<JsonObject>> _menuReadouts = new();
        private bool _menuPreview;                  // drawn as the tour's preview, at a fixed size
        private bool _tourMenuShowing;              // the tour's preview is up (ShowTourPreview): read-only, with a sample game

        public bool IsOpen => _menuOpen;
        public bool HomeMenuOpen => _menuOpen && _menuHome;
        /// <summary>The menu is open over a game (not over Home): the game's controller setup and Lossless Scaling wait.</summary>
        public bool OverGame => _menuOpen && !_menuHome;
        /// <summary>The game under the menu, when it is open over a game.</summary>
        public Game? MenuGame => OverGame ? _menuGame : null;
        /// <summary>The game's window under the menu (none over Home).</summary>
        public IntPtr GameWindow => _menuHwnd;
        /// <summary>The menu is shown in Scarlett's window (over Home, or over a game that couldn't be shown over) rather than its own.</summary>
        public bool InShell => _menuInShell;
        /// <summary>
        /// The menu has the screen: in Scarlett's window, that window is in front; in its own window over a running game,
        /// that window is; over a frozen game, its window is up and the game is in front.
        /// </summary>
        public bool OwnsFocus => MenuOwnsFocus;
        /// <summary>What the menu is drawn in: panels opened from it go over it here.</summary>
        public Grid Overlay => GameMenuOverlay;
        /// <summary>The card over Home (null otherwise), which the tour points at.</summary>
        public FrameworkElement? Sidebar => _menuSidebar;
        /// <summary>How far the card reaches in from the window's left edge: its width and its margin.</summary>
        public double SidebarWidth => _menuSidebarWidth + SidebarLeft;
        /// <summary>The tour shows its preview of the menu.</summary>
        public bool TourPreviewShowing => _tourMenuShowing;

        // Dropdown (resolution, refresh rate…): a list over the menu; Up / Down, A picks, B closes.
        private List<(string Label, bool Current, Action Pick)>? _picker;
        private int _pickerIndex;
        private Border? _pickerEl;
        private StackPanel? _pickerList;
        private Action? _pickerDismissed;

        private void OpenPicker(string title, List<(string Label, bool Current, Action Pick)> options, Action? dismissed = null)
        {
            if (options.Count == 0) return;
            _picker = options;
            _pickerDismissed = dismissed;
            _pickerIndex = Math.Max(0, options.FindIndex(o => o.Current));
            _pickerList = new StackPanel { Spacing = 4 };
            var panel = new StackPanel { Spacing = 14 };
            panel.Children.Add(new TextBlock { Text = title, FontSize = TypeRamp.Title, FontWeight = TypeRamp.Bold, TextWrapping = TextWrapping.Wrap });
            // The list takes what the screen leaves after the title, the hints and a margin.
            double room = GameMenuOverlay.ActualHeight > 0 ? GameMenuOverlay.ActualHeight - 160 : 560;
            panel.Children.Add(new ScrollViewer { Content = _pickerList, MaxHeight = Math.Clamp(room, 120, 560), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, HorizontalAlignment = HorizontalAlignment.Right, Children = {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { KeyGlyph("A"), new TextBlock { Text = L10n.Get("Choose"), FontSize = TypeRamp.Body, Foreground = Paint(Palette.TextTertiary), VerticalAlignment = VerticalAlignment.Center } } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { KeyGlyph("B"), new TextBlock { Text = L10n.Get("Cancel"), FontSize = TypeRamp.Body, Foreground = Paint(Palette.TextTertiary), VerticalAlignment = VerticalAlignment.Center } } } } });
            var box = new Border
            {
                Background = Paint(Palette.SurfaceRaised), BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Hairline)), BorderThickness = new Thickness(1),
                CornerRadius = Shape.CornerXXL, Padding = _menuSidebar != null ? new Thickness(20, 18, 20, 16) : new Thickness(26, 22, 26, 20),
                VerticalAlignment = VerticalAlignment.Center, Child = panel,
            };
            PlaceOverMenu(box, 520);
            var scrim = MenuScrim();
            scrim.Tapped += (_, e) => { if (ReferenceEquals(e.OriginalSource, scrim)) ClosePicker(); };
            scrim.Children.Add(box);
            _pickerEl = new Border { Child = scrim };
            GameMenuOverlay.Children.Add(_pickerEl);
            DrawPicker();
            UiSound.Play(ElementSoundKind.Show);
        }

        private void DrawPicker()
        {
            if (_picker == null || _pickerList == null) return;
            _pickerList.Children.Clear();
            for (int i = 0; i < _picker.Count; i++)
            {
                var o = _picker[i];
                bool focus = i == _pickerIndex;
                var g = new Grid();
                g.Children.Add(new TextBlock { Text = o.Label, FontSize = TypeRamp.Subtitle, FontWeight = o.Current ? TypeRamp.Bold : TypeRamp.Regular, Foreground = focus ? Paint(Palette.TextOnLight) : Paint(Palette.Selection) });
                if (o.Current) g.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = TypeRamp.Subtitle, HorizontalAlignment = HorizontalAlignment.Right, Foreground = focus ? Paint(Palette.TextOnLight) : Palette.AccentBrush });
                var row = new Border { CornerRadius = Shape.CornerMedium, Padding = new Thickness(16, 11, 16, 11), Background = focus ? Paint(Palette.OverlayLight) : Paint(Palette.LightAt(Theming.Opacity.Subtle)), Child = g };
                int idx = i;
                row.Tapped += (_, _) => { _pickerIndex = idx; PickerInput(PadButton.A); };
                _pickerList.Children.Add(row);
                if (focus) row.Loaded += (_, _) => row.StartBringIntoView();
            }
        }

        private void ClosePicker(bool dismissed = true)
        {
            if (_pickerEl != null) GameMenuOverlay.Children.Remove(_pickerEl);
            _picker = null; _pickerEl = null; _pickerList = null;
            var onDismiss = _pickerDismissed;
            _pickerDismissed = null;
            if (dismissed) onDismiss?.Invoke();
        }

        private void PickerInput(PadButton b)
        {
            if (_picker == null) return;
            switch (b)
            {
                case PadButton.Up when _pickerIndex > 0: _pickerIndex--; DrawPicker(); UiSound.Play(ElementSoundKind.Focus); break;
                case PadButton.Down when _pickerIndex < _picker.Count - 1: _pickerIndex++; DrawPicker(); UiSound.Play(ElementSoundKind.Focus); break;
                case PadButton.A: { var pick = _picker[_pickerIndex].Pick; ClosePicker(dismissed: false); pick(); UiSound.Play(ElementSoundKind.Invoke); break; }
                case PadButton.B: ClosePicker(); UiSound.Play(ElementSoundKind.GoBack); break;
            }
        }

        private readonly Grid GameMenuOverlay = new()
        {
            Background = new SolidColorBrush(Colors.Transparent),
            RequestedTheme = ElementTheme.Dark,
            IsTabStop = true,
        };
        // The menu's own windows over a game: one that never takes the focus (over a frozen game), and one that does
        // (over a game that keeps running, which would otherwise go on reading the controller under the menu).
        private GameSurfaceWindow? _menuWindow;
        private GameSurfaceWindow? _menuFocusWindow;
        private bool _menuInShell;
        /// <summary>The menu is in <see cref="_menuFocusWindow"/>, over a game that is not frozen by it.</summary>
        private bool _menuTakesFocus;
        // Over a running game: set once its window is seen in front after opening (losing the focus only counts from
        // then on), and while it has stepped behind the window that took the focus from it.
        private bool _menuFocusConfirmed, _menuSteppedBack;
        private bool _menuForegroundWatched, _menuKeysWired;
        /// <summary>How long after taking the focus the menu over a running game checks that its window really is in front.</summary>
        private const int MenuFocusCheckMs = 200;
        /// <summary>The game may be frozen while the menu has the screen (the pause setting on and the game freezable).</summary>
        private bool _menuAllowFreeze;
        private Grid? _menuVisuals;
        private IDisposable? _menuFreeze;
        private bool _menuResuming;
        private static TimeSpan MenuFade => Motion.Normal;
        /// <summary>The menu's fade in over a game: shorter than its fade out, so it is there the moment it is asked for.</summary>
        private static TimeSpan MenuOpenFade => Motion.Fast;

        // The game behind the in-game menu, to tune on the device: enough for the buttons and text to stand out, not so
        // much that the game seems hidden. The darkening is black over the whole game, then a little more toward the left
        // edge (behind the text column) and the bottom edge (the footer). In the menu's own window the game itself shows
        // through it, unblurred. Only the copy behind the menu in Scarlett's window is blurred: the radius is in pixels of
        // the half-size copy (MenuBackdrop), so about twice that on screen; three box passes make it close to a Gaussian.
        private static int MenuBlurRadius => Effects.MenuBlurRadius;
        private const byte MenuGameDarken = 0x80;   // ≈ 50 % over everything
        private const byte MenuTextShade = 0x73;    // ≈ 45 % more at the left edge, a third of that midway, none past three quarters
        private const byte MenuFooterShade = 0x80;  // ≈ 50 % more at the bottom edge, fading out a third of the way up
        /// <summary>The recorded frame used when no copy could be taken is a quarter size already: it needs less blur.</summary>
        private static int MenuRecordedBlurRadius => Effects.MenuRecordedBlurRadius;

        // The full-screen menu's surfaces, to tune on the device: dark and translucent, so text on them reads whatever the
        // game shows, with a faint light edge so a card still reads as one; the game shows around them. (The sidebar over
        // Home keeps its own look.)
        /// <summary>Cards, the Game tab's tiles, the Switch to cards' text, the description and the hints: ≈ 78 %.</summary>
        private static Color MenuSurface => Palette.Alpha(Palette.Surface, 0xC8);
        /// <summary>A control inside a card (a row, a choice bar, an action tile): a step lighter than the card.</summary>
        private static Color MenuControl => Palette.Alpha(Palette.SurfaceRaised, 0xD0);
        /// <summary>The 1 px edge round a surface (≈ 8 % white); focusable tiles show it, fainter, where the focus ring goes.</summary>
        private static Color MenuEdge => Palette.LightAt(Theming.Opacity.Subtle);
        private static Color MenuTileEdge => Palette.LightAt(Theming.Opacity.Subtle);
        /// <summary>The top bar's band and the side rail.</summary>
        private static Color MenuBand => Palette.Alpha(Palette.Background, 0xC7);
        /// <summary>Secondary text (was #A3ABA6) and captions (was #8F9892), a little brighter on the darker surfaces.</summary>
        private static Color MenuMuted => Palette.TextSecondary;
        private static Color MenuFaint => Palette.TextTertiary;
        private static SolidColorBrush Paint(Color c) => new(c);

        // No edge, for the items without one of their own while the cursor is elsewhere (UpdateMenuFocus): one brush for
        // all of them, so a move sets only the two borders that change rather than a new brush on every item, each of
        // which had to be drawn again. Transparent, like the new one each had before.
        private readonly SolidColorBrush _menuNoEdge = Paint(Palette.Clear);

        /// <summary>For the developer frame probe: the time since <paramref name="since"/> under a name, and the next lap's start.</summary>
        private static long MenuLap(string name, long since)
        {
            FrameProbe.AddWorkSince(name, since);
            return FrameProbe.Stamp();
        }

        private MenuBackdrop? _menuCapture;   // the copy of the game taken as the menu opened (in Scarlett's window only)
        private Image? _menuBackdrop;          // where it shows, behind the menu
        /// <summary>
        /// The menu goes in a window of its own over the game, which shows through it: nothing is copied. Should it go in
        /// Scarlett's window after all, a copy is taken then (<see cref="CopyGameForShell"/>).
        /// </summary>
        private bool _menuSeeThrough;
        private int _menuOpenId;               // which opening a late check or copy belongs to
        private long _menuPressedAt;           // Stopwatch timestamp of the press, for the log's timings
        private string MenuElapsed => $"+{System.Diagnostics.Stopwatch.GetElapsedTime(_menuPressedAt).TotalMilliseconds:0} ms";

        /// <summary>Over a game (the shell has taken the tour off screen first).</summary>
        /// <param name="presentation">How it is shown (<see cref="ScarlettMenu.Presentation"/>).</param>
        /// <param name="backdrop">A copy of the game taken already, for the menu in Scarlett's window; null over the game.</param>
        /// <param name="pressedAt">Stopwatch timestamp of the press that asked for the menu (0: now).</param>
        public void OpenGameMenu(Game g, IntPtr hwnd, bool paused, bool allowFreeze, MenuPresentation presentation, MenuBackdrop? backdrop = null, long pressedAt = 0)
        {
            // Quick access closed a moment ago and its window still keeps the focus for the game: this menu has it now.
            DropQuickHandBack("the full menu opened", reopening: false);
            CloseAllPanels();
            _menuCapture = backdrop;
            _menuOpenId++;
            _menuPressedAt = pressedAt != 0 ? pressedAt : System.Diagnostics.Stopwatch.GetTimestamp();
            _menuGame = g;
            _menuHwnd = hwnd;
            _menuPaused = paused;
            _menuAllowFreeze = allowFreeze;
            _model.OpenOverGame(g.Key);
            _menuClose = "";
            _menuState = null;
            _menuOpen = true;
            _host.OpenOverlay(this);
            GameControllerMapping.MenuContextChanged();
            RefreshPresentation();
            ClipRecorder.MenuOver = true; // the menu is drawn over the game, which stays in front
            try
            {
                // Leave the game selected in Xbox mode so the shell keeps presenting it.
                // A game in exclusive full screen would hide the overlay (and, frozen behind it, leave its last frame up
                // with the menu taking presses unseen): Scarlett comes to the front instead, which takes the game out of
                // exclusive full screen. It may have gone exclusive since that was decided: then it is copied now.
                if (presentation != MenuPresentation.InScarlett && GameSession.ExclusiveFullScreen())
                {
                    presentation = MenuPresentation.InScarlett;
                    if (backdrop == null && GameSession.IsForeground(hwnd)) _menuCapture = MenuBackdrop.Capture(hwnd);
                }
                string how = presentation switch
                {
                    MenuPresentation.OverFrozenGame => "over the frozen game, which keeps the focus",
                    MenuPresentation.OverRunningGame => "over the running game, taking the focus",
                    _ => "in Scarlett's window (exclusive full screen)",
                };
                DebugLogger.Log($"[GameMenu] {g.Name}: {how}, {MenuElapsed}");
                _menuSeeThrough = presentation != MenuPresentation.InScarlett; // before the menu is built: it leaves the backdrop empty
                BuildGameMenu();
                if (presentation == MenuPresentation.InScarlett || !TryShowMenuOverGame(hwnd, takeFocus: presentation == MenuPresentation.OverRunningGame))
                {
                    CopyGameForShell(hwnd);
                    ShowMenuInShell();
                }
                _ = PresentMenuAsync(_menuVisuals!, hwnd, allowFreeze);
                _menuTimer ??= CreateMenuTimer();
                _menuTimer.Start();
                RefreshMenuState();
                UiSound.Play(ElementSoundKind.Show);
                DebugLogger.Log($"[GameMenu] opened for {g.Name} (paused={paused}), {MenuElapsed}");
            }
            catch
            {
                HideGameMenu();
                throw;
            }
        }

        /// <summary>
        /// The menu over Home, with no game: View or the header's power button, and the Command Center button while
        /// Scarlett is in front. It is Quick access's card, in Scarlett's own window: Home stays visible, dimmed, behind
        /// and around it; nothing is paused or frozen. Opens on the Game tab's lists (ScarlettMenu.Opening) unless a tab is
        /// asked for (the header's power button and the tour ask for System). (The shell checks first that Scarlett is up
        /// and the tour lets it open.)
        /// </summary>
        public void OpenHomeMenu(MenuTab? tab = null)
        {
            if (_menuOpen)
            {
                if (_menuHome && tab is MenuTab open && _model.Tabs.Contains(open) && open != _model.Tab) SetMenuTab(open);
                return;
            }
            // The developer frame probe's laps (menu:*): the whole press, and its parts.
            long pressAt = FrameProbe.Stamp(), lap = pressAt;
            DropQuickHandBack("the menu over Home opened", reopening: false);
            // Whatever Scarlett shows (Settings, another panel, a page, any tab) stays as it is under the card, which is
            // opened over it (OpenOverPanels) and so has the presses ahead of it until it closes.
            string under = UnderCardName();
            _menuGame = null;
            _menuHwnd = IntPtr.Zero;
            _menuApp = null;
            _menuProgramName = null;
            _quickClosed.Clear();
            _menuPaused = false;
            _menuAllowFreeze = false;
            _model.OpenOverHome(tab);
            _menuClose = "";
            _menuState = null;
            _homeMenuClosing = null;
            _menuSeeThrough = false;
            _menuPressedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _menuOpen = true;
            _host.OpenOverPanels(this);
            // The controller's context follows a moment later, once the card is up: over Home it changes nothing in the
            // press itself (Scarlett is in front either way, and no game is), and it can read the window and process in
            // front. Closed by then, the close has refreshed it already and this does the same again.
            _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                long context = FrameProbe.Stamp();
                GameControllerMapping.MenuContextChanged();
                FrameProbe.AddWorkSince("menu:context", context);
            });
            if (under.Length > 0) DebugLogger.Log($"[QuickMenu] opened over {under}; it stays open under the card");
            lap = MenuLap("menu:prep", lap);
            try
            {
                BuildGameMenu(); // its own laps: menu:build, then the tab's (menu:rows and the Game tab's menu:data)
                lap = FrameProbe.Stamp();
                ShowHomeMenuInShell();
                lap = MenuLap("menu:show", lap);
                _ = PresentMenuAsync(_menuVisuals!, IntPtr.Zero, allowFreeze: false);
                _menuTimer ??= CreateMenuTimer();
                _menuTimer.Start();
                RefreshMenuState();
                UiSound.Play(ElementSoundKind.Show);
                MenuLap("menu:start", lap);
                DebugLogger.Log($"[GameMenu] opened over Home on {_model.Tab}");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[GameMenu] opening over Home failed: {ex}");
                HideGameMenu();
            }
            FrameProbe.AddWorkSince("menu:open", pressAt);
        }

        // The Home menu fading out: presses wait for it, and only this menu is closed once the fade ends.
        private Grid? _homeMenuClosing;

        /// <summary>Close the menu over Home: it fades out and Home has the focus again. No game comes to the front.</summary>
        public async void CloseHomeMenu()
        {
            var visuals = _menuVisuals;
            if (!HomeMenuOpen || visuals == null || _homeMenuClosing == visuals) return;
            _homeMenuClosing = visuals;
            try
            {
                long close = FrameProbe.Stamp();
                visuals.Opacity = 0;
                if (_menuSidebar != null) SidebarAway(_menuSidebar, SidebarTravel, fade: false); // the menu's own fade fades it
                UiSound.Play(ElementSoundKind.Hide);
                FrameProbe.AddWorkSince("menu:close", close);
                await Task.Delay(SidebarSlide);
                if (HomeMenuOpen && _menuVisuals == visuals) HideGameMenu();
            }
            catch (Exception ex) { DebugLogger.Log($"[GameMenu] closing over Home failed: {ex.Message}"); }
            finally { if (_homeMenuClosing == visuals) _homeMenuClosing = null; }
        }

        /// <summary>
        /// Over Home the menu is the card in Scarlett's window, below the tour so the tour can talk about it. Its light dim
        /// over Home is part of the menu's visuals (BuildHomeSidebar), so it fades in with the card.
        /// </summary>
        private void ShowHomeMenuInShell()
        {
            ClearMenuWindows(); // one may still hold the overlay from the last time over a game
            _menuInShell = true;
            RefreshPresentation();
            GameMenuOverlay.Background = Paint(Palette.Clear);
            int below = Root.Children.IndexOf(WelcomeTour);
            Root.Children.Insert(below >= 0 ? below : Root.Children.Count, GameMenuOverlay);
            GameMenuOverlay.Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// Show the menu in a window of its own over the game, see-through where the menu draws nothing: the one that
        /// leaves the game the focus, or with <paramref name="takeFocus"/> the one that takes it (checked a moment later,
        /// <see cref="CheckMenuFocusAsync"/>). False when the window can't be had: the menu goes in Scarlett's.
        /// </summary>
        private bool TryShowMenuOverGame(IntPtr hwnd, bool takeFocus)
        {
            try
            {
                GameSurfaceWindow window;
                if (takeFocus)
                {
                    if (_menuFocusWindow == null)
                    {
                        _menuFocusWindow = new GameSurfaceWindow(activating: true);
                        _menuFocusWindow.Deactivated += OnMenuWindowDeactivated;
                    }
                    window = _menuFocusWindow;
                }
                else window = _menuWindow ??= new GameSurfaceWindow();
                WireMenuKeys();
                ClearMenuWindows(); // the other may still hold the overlay from the last time
                // Nothing behind the menu: the game shows through wherever the menu's layers leave it.
                GameMenuOverlay.Background = Paint(Palette.Clear);
                window.Content = GameMenuOverlay;
                window.ShowOver(hwnd);
                _menuTakesFocus = takeFocus;
                if (!takeFocus) return true;

                _menuFocusConfirmed = false;
                _menuSteppedBack = false;
                // Asked for plainly first: TakeForeground taps Alt to be allowed the focus, and that tap reaches the game
                // in front, so it is kept for when Windows refuses the plain request.
                LaunchMonitor.BringToFront(window.Handle);
                bool front = GameSession.IsForeground(window.Handle) || App.TakeForeground(window.Handle, keepOnTop: true);
                GameMenuOverlay.Focus(FocusState.Programmatic);
                if (!_menuForegroundWatched)
                {
                    ForegroundMonitor.Changed += OnMenuForegroundChanged;
                    _menuForegroundWatched = true;
                }
                DebugLogger.Log($"[GameMenu] its window took the focus at once: {front}, {MenuElapsed}");
                _ = CheckMenuFocusAsync(_menuOpenId, front);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[GameMenu] overlay host unavailable: {ex.Message}");
                return false;
            }
        }

        /// <summary>Keys pressed in a menu window of its own drive the menu (in Scarlett's window the shell has them already).</summary>
        private void WireMenuKeys()
        {
            if (_menuKeysWired) return;
            GameMenuOverlay.KeyDown += OnMenuKeyDown;
            _menuKeysWired = true;
        }

        /// <summary>
        /// Completes once <paramref name="element"/> is in the tree and two frames have gone out with it (the first draws it
        /// as it starts, which a fade or slide needs or it would jump), or after <paramref name="atMostMs"/> whatever
        /// happened. It waits on the frames themselves, not on a clock, so a fast frame isn't followed by dead time.
        /// </summary>
        private static Task DrawnOnceAsync(FrameworkElement element, int atMostMs)
        {
            var drawn = new TaskCompletionSource<bool>();
            void Frames()
            {
                int frames = 0;
                void OnFrame(object? sender, object e)
                {
                    if (++frames < 2) return;
                    Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnFrame;
                    drawn.TrySetResult(true);
                }
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnFrame;
            }
            if (element.IsLoaded) Frames();
            else
            {
                RoutedEventHandler? loaded = null;
                loaded = (_, _) =>
                {
                    element.Loaded -= loaded;
                    Frames();
                };
                element.Loaded += loaded;
            }
            return Task.WhenAny(drawn.Task, Task.Delay(atMostMs));
        }

        /// <summary>Both of the menu's own windows hidden and emptied (the overlay can be in one place only).</summary>
        private void ClearMenuWindows()
        {
            foreach (var window in new[] { _menuWindow, _menuFocusWindow })
            {
                if (window == null) continue;
                window.Hide();
                window.Content = null;
            }
        }

        private async Task PresentMenuAsync(Grid visuals, IntPtr gameWindow, bool allowFreeze)
        {
            bool OverlayReady() => MenuOwnWindow?.IsOnScreen == true && visuals.ActualWidth > 0;
            // In Scarlett's window the menu shows as soon as it has been drawn once at its start (hidden, the card away to the
            // left), so its fade and slide have something to start from: a couple of frames, where it used to wait 75 ms flat.
            if (_menuInShell) await DrawnOnceAsync(visuals, 75);
            else
            {
                // Over a game the menu shows (and freezes the game) as soon as its window is on screen and laid out: a
                // frame or two. 75 ms at most, which is what it always waited before.
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (waited.ElapsedMilliseconds < 75 && !OverlayReady() && _menuVisuals == visuals && !_menuInShell) await Task.Delay(8);
            }
            if (_menuVisuals != visuals || _menuResuming) return;
            if (!_menuInShell)
            {
                bool visible = OverlayReady();
                DebugLogger.Log($"[GameMenu] native overlay visible={visible} width={visuals.ActualWidth:0}, {MenuElapsed}");
                // Over a running game nothing is frozen here (unless the menu froze it as it does in Scarlett's window,
                // below); over a frozen one the game freezes now, under the menu's window.
                if (!_menuTakesFocus && visible && GameSession.IsForeground(gameWindow))
                    _menuFreeze = GameSession.TryFreezeWindow(gameWindow);
                if (!visible || (!_menuTakesFocus && _menuFreeze == null))
                {
                    DebugLogger.Log($"[GameMenu] falling back to Scarlett's window: {(visible ? "the game could not be frozen" : "its window is not on screen")}");
                    // The menu is still see-through (not faded in yet): a copy of the screen is the game alone.
                    CopyGameForShell(gameWindow);
                    ShowMenuInShell();
                    await Task.Delay(125);
                    if (_menuVisuals != visuals || _menuResuming) return;
                }
                else RefreshPresentation();
            }
            if (allowFreeze && MenuOwnsFocus)
                _menuFreeze ??= GameSession.TryFreezeWindow(gameWindow);
            RefreshMenuPauseStatus();
            // Over a game, and as the card over Home, the menu comes up quicker than it leaves.
            if ((gameWindow != IntPtr.Zero || _menuHome) && visuals.OpacityTransition is { } fade) fade.Duration = MenuOpenFade;
            visuals.Opacity = 1;
            if (_menuSidebar != null) SidebarIn(_menuSidebar); // slides in from the left
            DebugLogger.Log($"[GameMenu] host={MenuHostName}, frozen={_menuFreeze != null}, {MenuElapsed}");
        }

        /// <summary>The menu's own window it is in over a game (none in Scarlett's window).</summary>
        private GameSurfaceWindow? MenuOwnWindow => _menuInShell ? null : _menuTakesFocus ? _menuFocusWindow : _menuWindow;

        private string MenuHostName => _menuInShell ? "shell" : _menuTakesFocus ? "overlay with the focus" : "overlay";

        /// <summary>
        /// Shortly after the menu over a running game opened: is its window really in front? Windows can refuse a window
        /// the focus (or the game takes it back). If it isn't, the game would go on reading the controller under a menu
        /// that reads it too, so the menu moves to Scarlett's window, which takes the focus as it always did.
        /// </summary>
        private async Task CheckMenuFocusAsync(int openId, bool frontAtOnce)
        {
            await Task.Delay(MenuFocusCheckMs);
            if (openId != _menuOpenId || !_menuOpen || !_menuTakesFocus || _menuInShell || _menuResuming || _menuFocusWindow is not { } window) return;
            bool front = GameSession.IsForeground(window.Handle);
            DebugLogger.Log($"[GameMenu] focus after {MenuFocusCheckMs} ms: in front={front} (at once={frontAtOnce}, "
                + $"foreground 0x{LaunchMonitor.Foreground.ToInt64():X}, pid {GameSession.ForegroundProcessId}), {MenuElapsed}");
            if (front)
            {
                _menuFocusConfirmed = true;
                RefreshPresentation();
                // Asked for from the keyboard with the game freezable: frozen now, as in Scarlett's window.
                if (_menuGame != null && _menuFreeze == null && _menuAllowFreeze && MenuOwnsFocus)
                {
                    _menuFreeze = GameSession.TryFreezeWindow(_menuHwnd);
                    RefreshMenuPauseStatus();
                }
                return;
            }
            DebugLogger.Log("[GameMenu] its window could not take the focus: falling back to Scarlett's window");
            // The menu is on screen over the game: it goes first, so the copy for Scarlett's window is the game alone.
            window.Hide();
            var gameWindow = _menuHwnd;
            var copy = await Task.Run(() =>
            {
                System.Threading.Thread.Sleep(35); // a frame or two without the menu
                return GameSession.IsForeground(gameWindow) ? MenuBackdrop.Capture(gameWindow) : null;
            });
            if (openId != _menuOpenId || !_menuOpen || _menuInShell || _menuResuming) return;
            if (copy != null)
            {
                _menuSeeThrough = false;
                ShowGameCopy(copy);
            }
            else CopyGameForShell(gameWindow);
            ShowMenuInShell();
            if (_menuAllowFreeze && MenuOwnsFocus) _menuFreeze ??= GameSession.TryFreezeWindow(gameWindow);
            RefreshMenuPauseStatus();
        }

        // WM_ACTIVATE (inactive) arrives inside the window's message: look once it has returned.
        private void OnMenuWindowDeactivated()
        {
            int openId = _menuOpenId;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (openId == _menuOpenId) CheckMenuWindowFront("deactivated");
            });
        }

        private void OnMenuForegroundChanged() => CheckMenuWindowFront("foreground changed");

        /// <summary>
        /// The menu over a running game and the focus. Something else took it (Game Bar, the Start menu, another app, the
        /// game): its window steps behind that window and the menu stays open without the controller, as it does in
        /// Scarlett's window when that window loses the front; the menu button still closes it. Given the focus back
        /// (Game Bar closing), it is over the game again and reads the controller again. Scarlett's own window taking
        /// the front closes it, leaving the game as it is, as going to one of Scarlett's pages does. Not before its focus
        /// was first confirmed, and not while Windows has nothing in front for a moment, mid-switch.
        /// </summary>
        private void CheckMenuWindowFront(string why)
        {
            if (!_menuOpen || !_menuTakesFocus || _menuInShell || _menuResuming || _menuFocusWindow is not { } window) return;
            var front = LaunchMonitor.Foreground;
            if (front == window.Handle)
            {
                if (!_menuSteppedBack) return;
                _menuSteppedBack = false;
                window.ReturnOnTop();
                DebugLogger.Log($"[GameMenu] its window is in front again ({why})");
                RefreshPresentation();
                return;
            }
            if (!_menuFocusConfirmed || _menuSteppedBack || front == IntPtr.Zero) return;
            DebugLogger.Log($"[GameMenu] its window lost the focus ({why}) to 0x{front.ToInt64():X} (pid {GameSession.ForegroundProcessId})");
            if (front == App.MainHwnd)
            {
                CloseForShell();
                return;
            }
            _menuSteppedBack = true;
            window.StepBehind(front);
            RefreshPresentation();
        }

        /// <summary>
        /// The menu goes in Scarlett's window after all (no window of its own, the game couldn't be frozen, or its window
        /// couldn't have the focus): copy the game now, before that window covers it. Without a copy, the clip
        /// recorder's last frame. Not when a copy was taken already, as the menu opened.
        /// </summary>
        private void CopyGameForShell(IntPtr gameWindow)
        {
            if (!_menuSeeThrough) return;
            _menuSeeThrough = false;
            if (GameSession.IsForeground(gameWindow) && MenuBackdrop.Capture(gameWindow) is { } copy) ShowGameCopy(copy);
            else if (_menuGame != null && _menuBackdrop is { Source: null } target
                && ClipRecorder.LatestBlurred(PowerService.GameProcessIds(_menuGame), MenuRecordedBlurRadius) is { } recorded)
                _ = ShowBackdropAsync(target, new MenuBackdrop(ClipRecorder.Width, ClipRecorder.Height, recorded), 0);
        }

        /// <summary>A copy of the game that arrived after the menu was built: blur it and fade it in behind the menu.</summary>
        private void ShowGameCopy(MenuBackdrop copy)
        {
            _menuCapture = copy;
            if (_menuBackdrop is { Source: null } target) _ = ShowBackdropAsync(target, copy, MenuBlurRadius);
        }

        private bool MenuGamePaused => _tourMenuShowing || _menuPaused || _menuFreeze != null;

        private void RefreshMenuPauseStatus()
        {
            if (_menuPauseIcon != null) _menuPauseIcon.Glyph = MenuGamePaused ? "\uE769" : "\uE768";
            if (_menuPauseLabel != null) _menuPauseLabel.Text = MenuGamePaused ? L10n.Get("Paused") : L10n.Get("Running");
            if (_menuLiveStatus != null) _menuLiveStatus.Text = MenuStatusLine();
            ApplyMenuState();
        }

        /// <summary>"Paused  ·  Playing for 1 h 5 min  ·  60 FPS": the Game tab's hero, or the side rail's top line.</summary>
        private string MenuStatusLine()
        {
            var parts = new List<string> { MenuGamePaused ? L10n.Get("Paused") : L10n.Get("Running") };
            if (_tourMenuShowing) return parts[0];
            if (_menuStartedAt is DateTime s0) parts.Add(L10n.Format("PlayingFor0", Duration(DateTime.Now - s0)));
            if (FpsService.Current() is { } f) parts.Add(f.Fps + " FPS");
            return string.Join("  ·  ", parts);
        }

        // In Scarlett's window: that window is in front. Over a running game: the menu's window is. Over a frozen game:
        // the menu's window is up and the game keeps the focus. The quick menu: its own window is in front.
        private bool MenuOwnsFocus => _menuInQuickWindow
            ? _quickWindow?.IsOnScreen == true && GameSession.IsForeground(_quickWindow.Handle)
            : _menuInShell
            ? GameSession.IsForeground(App.MainHwnd)
            : _menuTakesFocus
                ? _menuFocusWindow?.IsOnScreen == true && GameSession.IsForeground(_menuFocusWindow.Handle)
                : _menuWindow?.IsOnScreen == true && GameSession.IsForeground(_menuHwnd);

        private void OnMenuKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (!_menuInShell) _host.HandleKey(sender, e);
        }

        private void ShowMenuInShell()
        {
            HandFocusFromMenuWindow(App.MainHwnd);
            ClearMenuWindows();
            StopMenuFocusWatch();
            _menuInShell = true;
            RefreshPresentation();
            GameMenuOverlay.Background = Paint(Palette.Background);
            Root.Children.Add(GameMenuOverlay);
            LaunchMonitor.BringToFront(App.MainHwnd);
            if (!GameSession.IsForeground(App.MainHwnd)) App.ForceForeground();
            GameMenuOverlay.Focus(FocusState.Programmatic);
        }

        /// <summary>Scarlett is closing: the menu closes, and its window goes.</summary>
        public void CloseGameMenuWindow()
        {
            if (_menuOpen) HideGameMenu(atOnce: true);
            _menuWindow?.Dispose();
            _menuWindow = null;
            _menuFocusWindow?.Dispose();
            _menuFocusWindow = null;
            DisposeQuickWindow();
        }

        /// <summary>Builds the tab's rows again if it is the one showing (something it shows changed elsewhere).</summary>
        public void RefillTab(MenuTab tab)
        {
            if (_menuOpen && _model.Tab == tab) FillMenuBody();
        }

        /// <summary>Scarlett goes somewhere of its own (Game Bar's Home and Library buttons): the menu closes, leaving the game as it is.</summary>
        public void CloseForShell()
        {
            // Over Home there is no game, and the quick menu pauses none: a game paused earlier keeps its mark.
            if (!_menuHome && !_menuInQuickWindow) _homeFeed.PausedKey = _menuPaused ? _menuGame?.Key : null;
            HideGameMenu();
        }

        /// <summary>
        /// The tour's preview: the real Game tab with a sample game, drawn into the tour's own host. Read-only: no game window,
        /// game timer or hardware actions are involved.
        /// </summary>
        public void ShowTourPreview(Border host)
        {
            _tourMenuShowing = true;
            _menuGame = new Game { Key = "tour:trailbound", Name = "Trailbound", Source = GameSource.Steam };
            _model.Preview(_menuGame.Key); // the preview shows the menu as it is over a game
            _menuState = null;
            BuildGameMenu(host);
        }

        /// <summary>The tour's preview is gone (the shell has emptied its host): what it drew is let go.</summary>
        public void CloseTourPreview()
        {
            _tourMenuShowing = false;
            _menuGame = null;
            _menuVisuals = null;
            _menuBody = null;
            ClearMenuItems();
            _menuTabMarks.Clear();
            _menuBackdrop = null; // drops the preview's blurred art
            _menuLiveStatus = null;
            _menuHeading = null;
            _menuTopStatus = null;
            _tabIcons.Clear();
            _tabDotCanvas = null;
            _tabDotEdges = null;
            _menuRail = false;
            WarmHomeCardSoon(); // held back while the preview was up
        }

        private DispatcherQueueTimer CreateMenuTimer()
        {
            var t = DispatcherQueue.CreateTimer();
            _host.Lifetime.Defer(t.Stop, "the menu's timer");
            t.Interval = TimeSpan.FromSeconds(1);
            t.Tick += (_, _) =>
            {
                if (_menuInQuickWindow && QuickMenuLostFocus("timer")) return;
                if (_menuFreeze != null && !MenuOwnsFocus && !_menuResuming)
                {
                    _homeFeed.PausedKey = _menuPaused ? _menuGame?.Key : null;
                    HideGameMenu();
                    return;
                }
                RefreshMenuState();
                MenuCloseTick();
            };
            return t;
        }

        /// <summary>
        /// Close the menu, wherever it is. Everything it holds lets go at once. Quick access's sidebar then slides away
        /// in its window as a still picture (HideQuickMenuWindow); with <paramref name="atOnce"/> its window is hidden
        /// at once, where a sidebar still on screen would be wrong (a failed opening, a fallback, the full menu, sleep,
        /// Scarlett closing).
        /// </summary>
        public void HideGameMenu(bool atOnce = false)
        {
            long hide = FrameProbe.Stamp();
            bool home = _menuHome, quick = _menuInQuickWindow;
            if (!home && !quick)
            {
                ClipRecorder.MenuOver = false;
                OverlayService.HideForMenu(false);
            }
            if (quick)
            {
                ReleaseQuickMenu();
            }
            else if (_menuInShell)
            {
                Root.Children.Remove(GameMenuOverlay);
                GameMenuOverlay.Background = Paint(Palette.Clear);
                _menuInShell = false;
            }
            else if (_menuTakesFocus)
            {
                // While its window still has the focus Windows lets Scarlett hand it on: to the game, unless a caller has
                // handed it somewhere already. Hidden first, Windows would pick the next window itself, which can be
                // Scarlett's own, over the game.
                if (_menuFocusWindow != null && GameSession.IsForeground(_menuFocusWindow.Handle) && LaunchMonitor.IsAlive(_menuHwnd))
                    LaunchMonitor.BringToFront(_menuHwnd);
                _menuFocusWindow?.Hide();
            }
            else
            {
                _menuWindow?.Hide();
            }
            StopMenuFocusWatch();
            ThawMenuGame();
            StopClip();
            ClosePicker();
            // The panels opened from the menu close with it; those the card was opened over stay (ClosePanelsOver).
            _host.ClosePanelsOver(this);
            _menuOpen = false;
            LeavePluginTab();
            SaveCommandCenterBoard(); // an edit the menu closed on is kept
            _model.Closed();
            _host.CloseOverlay(this);
            _menuAsk = null;
            _menuAskEl = null;
            GameControllerMapping.MenuContextChanged();
            RefreshPresentation();
            _menuTimer?.Stop();
            // Last, once nothing else of the menu is left over it: its window hidden, or the sidebar taken out to leave.
            if (quick) HideQuickMenuWindow(atOnce);
            GameMenuOverlay.Children.Clear();
            _menuVisuals = null;
            ClearMenuItems();
            // The copy of the game is a few MB: let it go with the menu.
            if (_menuBackdrop != null) _menuBackdrop.Source = null;
            _menuBackdrop = null;
            _menuCapture = null;
            _menuSeeThrough = false;
            _menuAllowFreeze = false;
            _menuSidebar = null;
            // The edit panel went with the menu's visuals: the next opening's window is the card's width.
            _boardPanel = null;
            _boardPanelList = null;
            _panelKeys.Clear();
            if (home) _host.FocusShell(); // back to Home, where the menu was opened
            // What was given up while it was open (or never built) is built ahead again once Scarlett is idle.
            if (_homeCard == null || _quickGameBuild == null) WarmHomeCardSoon();
            FrameProbe.AddWorkSince("menu:hide", hide);
        }

        /// <summary>The menu is no longer in its window that takes the focus: that window's watch on the focus ends.</summary>
        private void StopMenuFocusWatch()
        {
            _menuTakesFocus = false;
            _menuFocusConfirmed = false;
            _menuSteppedBack = false;
            if (!_menuForegroundWatched) return;
            ForegroundMonitor.Changed -= OnMenuForegroundChanged;
            _menuForegroundWatched = false;
        }

        private void ThawMenuGame()
        {
            _menuFreeze?.Dispose();
            _menuFreeze = null;
        }

        private string? SuspendMenuGame(Game game)
        {
            bool wasFrozen = _menuFreeze != null;
            ThawMenuGame();
            var error = QuickResume.Suspend(game, _menuPaused);
            if (error != null && wasFrozen) _menuFreeze = GameSession.TryFreezeWindow(_menuHwnd);
            return error;
        }

        /// <summary>
        /// Scarlett's window is about to come up from the menu over a running game: while the menu's window still has the
        /// focus, Windows lets Scarlett hand it on, so it goes to <paramref name="window"/> now rather than to the game
        /// as the menu closes.
        /// </summary>
        private void HandFocusFromMenuWindow(IntPtr window)
        {
            // Quick access's own window has the focus the same way (Home, Suspend, Close game and Switch to from its Game tab).
            if (QuickOpen && _quickWindow != null && GameSession.IsForeground(_quickWindow.Handle))
            {
                LaunchMonitor.BringToFront(window);
                return;
            }
            if (_menuTakesFocus && !_menuInShell && _menuFocusWindow != null && GameSession.IsForeground(_menuFocusWindow.Handle))
                LaunchMonitor.BringToFront(window);
        }

        /// <summary>Back to the game: give it the screen again and unpause it.</summary>
        public async void ResumeFromMenu(bool unpause = true)
        {
            if (HomeMenuOpen) { CloseHomeMenu(); return; } // no game to go back to
            if (QuickOpen) { CloseQuickMenu("resume", giveBack: true); return; } // the game never stopped
            if (!_menuOpen || _menuResuming) return;
            _menuResuming = true;
            try
            {
                var hwnd = _menuHwnd;
                bool press = unpause && _menuPaused;
                if (unpause && _menuVisuals != null)
                {
                    if (_menuVisuals.OpacityTransition is { } fade) fade.Duration = MenuFade;
                    _menuVisuals.Opacity = 0;
                    var fading = System.Diagnostics.Stopwatch.StartNew();
                    // A game frozen under the overlay is let go while the menu fades, not after it. A frozen game's clock
                    // kept running, so its first frame back catches up in one step (Unity: up to a third of a second);
                    // under the fading copy of the frame it stopped on that step isn't seen, and the menu dissolves into
                    // a game that is already moving. Not before the button that closed the menu is let go (the game
                    // would take it as a press): if it is held past the fade, the game is let go then, as it always was.
                    if (!_menuInShell && _menuFreeze != null)
                    {
                        while (fading.Elapsed < MenuFade && ControllerInput.IsAnyButtonDown()) await Task.Delay(8);
                        if (!_menuOpen) return;
                        if (fading.Elapsed < MenuFade)
                        {
                            ThawMenuGame();
                            DebugLogger.Log($"[GameMenu] game let go {fading.ElapsedMilliseconds} ms into the fade");
                        }
                    }
                    var left = MenuFade - fading.Elapsed;
                    if (left > TimeSpan.Zero) await Task.Delay(left);
                }
                if (!_menuOpen) return;
                if (!LaunchMonitor.IsAlive(hwnd) && _menuGame != null) hwnd = GameSession.MainWindow(_menuGame);
                // From Scarlett's window, or the menu's window that has the focus, the game is handed the focus before the
                // menu goes, so nothing else of Scarlett's comes up in between.
                if ((_menuInShell || _menuTakesFocus) && hwnd != IntPtr.Zero)
                {
                    ThawMenuGame();
                    LaunchMonitor.BringToFront(hwnd);
                }
                HideGameMenu();
                if (hwnd == IntPtr.Zero) return;
                LaunchMonitor.BringToFront(hwnd);
                if (press)
                {
                    await Task.Delay(150);
                    if (GameSession.IsForeground(hwnd)) await Task.Run(() => GameSession.TapKey(GameSession.VkEscape));
                }
            }
            finally { _menuResuming = false; }
        }

        private void MenuGoHome()
        {
            _homeFeed.PausedKey = _menuPaused ? _menuGame?.Key : null; // Return to game presses Esc again
            ReturnHomeFromGameMenu();
        }

        private void ReturnHomeFromGameMenu()
        {
            // In desktop mode Scarlett's window stays hidden: what would end at Home (a game closed from the card, a
            // running row with no window left) just closes the card, on the desktop.
            if (_menuOnDesktop)
            {
                DebugLogger.Log("[DesktopMode] Quick access: done, staying on the desktop");
                HideGameMenu();
                return;
            }
            HandFocusFromMenuWindow(App.MainHwnd);
            HideGameMenu();
            GoTo("home");
            LaunchMonitor.BringToFront(App.MainHwnd);
            if (!GameSession.IsForeground(App.MainHwnd)) App.ForceForeground();
        }

        /// <summary>Suspend: the game stays paused, is frozen and paged out, and Scarlett goes to Home.</summary>
        private void MenuSuspend()
        {
            var g = _menuGame;
            if (g == null) return;
            // Quick Resume lives on Home: in desktop mode, Back to Scarlett first, and the game is suspended there.
            if (BackToScarlettFirst(DesktopCardAction.Suspend, () => SuspendAfterDesktop(g))) return;
            var error = SuspendMenuGame(g);
            if (error != null) { ShowToast(L10n.Format("CantSuspend0", error), NoticeKind.Error); return; }
            ReturnHomeFromGameMenu();
            ShowSuspendedOnHome(g);
        }

        /// <summary>A game just suspended: Home's Quick Resume shows it, picked, and the toast says how much memory it freed.</summary>
        private void ShowSuspendedOnHome(Game g)
        {
            var freed = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key)?.FreedBytes ?? 0;
            _homeSurface.RefreshQuickResume();
            _homeSurface.FocusLastQuickResume();
            ShowToast(freed > 0
                ? L10n.Format("0Suspended1GBOfMemoryFreed", g.Name, freed / 1073741824.0)
                : L10n.Format("0Suspended", g.Name));
        }

        /// <summary>
        /// Leaving the game under the menu for another game or app (Switch to, and Quick access's Resume list and Recent
        /// rows): it is suspended first when Settings say so (Suspend on switch), otherwise left running (marked paused
        /// for Return to game when the menu paused it). False when it should have been suspended and couldn't be: the
        /// switch stops there, with a message. An app in front (Quick access) is left as it is: Quick Resume holds games.
        /// </summary>
        private bool SuspendMenuGameForSwitch()
        {
            var g = _menuGame;
            if (g == null || g.IsApp || QuickResume.IsSuspended(g.Key)) return true;
            if (SettingsStore.Data.AutoSuspendOnSwitch)
            {
                var error = SuspendMenuGame(g);
                if (error != null) { ShowToast(L10n.Format("CantSuspend0Details1", g.Name, error), NoticeKind.Error); return false; }
            }
            else if (_menuPaused) _homeFeed.PausedKey = g.Key;
            return true;
        }

        /// <summary>
        /// Resume another game, following the user's automatic suspension preference. Over Home (the card's Resume list) no
        /// game is under the menu: a game running behind Home is suspended first, as Home's own Resume does.
        /// </summary>
        private async void MenuSwitchTo(string key)
        {
            if (ThemePreview.Holds(PreviewGate.Resume)) return;
            // The resume screen is Scarlett's: in desktop mode, Back to Scarlett first.
            if (BackToScarlettFirst(DesktopCardAction.ResumeSuspended, () => ResumeAfterDesktop(key))) return;
            var next = LibraryService.Games.FirstOrDefault(x => x.Key == key);
            // Ended while suspended (not by Scarlett) since the list was drawn: it starts as usual, nothing to wake.
            HomeFeed.ConfirmOpen();
            if (!QuickResume.IsSuspended(key) && next != null)
            {
                DebugLogger.Log($"[GameMenu] {next.Name} is no longer suspended: starting it");
                if (_menuCard) QuickStartRecent(key);
                else if (SuspendMenuGameForSwitch())
                {
                    ReturnHomeFromGameMenu();
                    _host.StartGame(next);
                }
                return;
            }
            if (!SuspendMenuGameForSwitch()) return;
            if (_menuHome && next != null) _homeFeed.SuspendRunningOtherThan(next);
            HandFocusFromMenuWindow(App.MainHwnd); // the resume screen is Scarlett's
            HideGameMenu();
            if (next != null)
            {
                ShowResumeTransition(next);
                LaunchMonitor.BringToFront(App.MainHwnd);
            }
            await QuickResume.ResumeAsync(key, ResumeTransitionTime);
            HideResumeTransition(delayMs: 600);
        }

        /// <summary>
        /// One of Scarlett's own pages from the menu (Settings, Quick Settings…): over Home the card closes and the page
        /// opens over what Scarlett shows (Settings already open under the card stays as it is); beside a game or app
        /// Scarlett comes to the front with the page open, and backing out of it puts the game or app back in front
        /// (QuickMenuOpenPage); over a game the full menu goes Home first, as its Home button does, and the game stays as it is.
        /// </summary>
        private void OpenFromMenu(Action open)
        {
            // In desktop mode Scarlett's window comes back first (Back to Scarlett), and the page opens there.
            if (BackToScarlettFirst(DesktopCardAction.OpenScarlettPage, open)) return;
            if (_menuInQuickWindow)
            {
                QuickMenuOpenPage(open); // the game keeps running: nothing to press Esc for on the way back
                return;
            }
            if (_menuHome) HideGameMenu();
            else MenuGoHome();
            open();
        }

        /// <summary>Restart or shut down, after a question over the menu. Over a game, the question says the game closes unsaved.</summary>
        private void MenuAskPower(string question, string yes, Action act)
        {
            // A game under the menu closes unsaved (the quick menu's too, when it is one Scarlett knows).
            bool game = !_menuHome && _menuGame != null;
            string text = game ? L10n.Format("GameClosesWithoutSaving0", _menuGame!.Name) : "";
            AskInMenu(question, text, yes, () =>
            {
                // The menu goes first: it thaws a frozen game, which could otherwise hold Windows up as it closes apps.
                HideGameMenu();
                act();
            }, game ? Palette.Danger : null);
        }

        /// <summary>
        /// Desktop mode, after a question over the menu. Scarlett leaves Xbox mode (Windows may ask to confirm) and stays
        /// in the background for Quick access (DesktopMode); nothing closes a game, so over a game the menu first hands the
        /// game the screen, still paused, and the question says the game keeps running.
        /// </summary>
        private void MenuAskDesktopMode()
        {
            bool game = !_menuHome && _menuGame != null;
            string text = game ? L10n.Format("DesktopModeKeepsGameRunning0", _menuGame!.Name) : "";
            AskInMenu(L10n.Get("SwitchToDesktopMode2"), text, L10n.Get("SwitchToDesktop"), () =>
            {
                if (_menuHome) HideGameMenu();
                else ResumeFromMenu(unpause: false);
                _host.ExitToDesktop();
            });
        }

        // ── Closing the game ────────────────────────────────────────────

        private void MenuAskClose()
        {
            _menuClose = "ask";
            ShowMenuDialog();
        }

        /// <summary>What Close game closes: the game under the menu, or in Quick access the library app it is over.</summary>
        private Game? MenuCloseTarget => _menuGame ?? (_menuInQuickWindow ? _menuApp : null);

        private void MenuStartClose()
        {
            if (MenuCloseTarget is not { } target) return;
            _menuClose = "closing";
            _menuCloseAt = DateTime.UtcNow;
            ThawMenuGame();
            GameSession.RequestClose(target);
            ShowMenuDialog();
        }

        private void MenuCloseTick()
        {
            if (_menuClose != "closing" || MenuCloseTarget is not { } target) return;
            if (!GameSession.IsRunning(target))
            {
                var name = target.Name;
                _menuClose = "";
                ReturnHomeFromGameMenu();
                ShowToast(L10n.Format("0Closed", name));
                return;
            }
            ShowMenuDialog();
        }

        private void MenuForceClose()
        {
            if (MenuCloseTarget is not { } target) return;
            var name = target.Name;
            GameSession.ForceClose(target);
            _menuClose = "";
            ReturnHomeFromGameMenu();
            ShowToast(L10n.Format("0Closed", name));
        }

        /// <summary>The game may be showing its own "quit?" question: show it.</summary>
        private void MenuShowGame() => ResumeFromMenu(unpause: false);

        private void ShowMenuDialog()
        {
            if (_menuDialog != null) GameMenuOverlay.Children.Remove(_menuDialog);
            _menuDialog = null;
            if (_menuClose == "") return;
            bool slow = _menuClose == "closing" && DateTime.UtcNow - _menuCloseAt > TimeSpan.FromSeconds(4);
            var target = MenuCloseTarget;
            bool app = target?.IsApp == true;
            string title = _menuClose == "ask" ? L10n.Format("Close0", target?.Name)
                : slow ? L10n.Get("StillClosing") : L10n.Format("Closing0", target?.Name);
            string text = _menuClose == "ask"
                ? L10n.Get(app ? "QuickAccessAppClosesRightAway" : "TheGameClosesRightAwayAnythingSince")
                : slow ? L10n.Get("TheGameHasntExitedYetItMayBeSaving")
                       : L10n.Get("WaitingForTheGameToSaveAndExit");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            if (_menuClose == "ask") { buttons.Children.Add(DialogButton("A", L10n.Get(app ? "Close" : "CloseGame"), true, Palette.Danger)); buttons.Children.Add(DialogButton("B", L10n.Get("Cancel"), false)); }
            else if (slow)
            {
                buttons.Children.Add(DialogButton("Y", L10n.Get("ForceClose"), true, Palette.Danger));
                buttons.Children.Add(DialogButton("X", L10n.Get("ShowGame"), false));
                buttons.Children.Add(DialogButton("B", L10n.Get("KeepWaiting"), false));
            }
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = title, FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold, TextWrapping = TextWrapping.WrapWholeWords });
            panel.Children.Add(new TextBlock { Text = text, FontSize = TypeRamp.BodyLarge, Foreground = Paint(Palette.TextSecondary), TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 22 });
            if (_menuClose == "closing") panel.Children.Add(new ProgressBar { IsIndeterminate = true, Foreground = Palette.AccentBrush });
            panel.Children.Add(buttons);
            _menuDialog = new Border
            {
                Background = Paint(Palette.SurfaceRaised), BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Hairline)), BorderThickness = new Thickness(1),
                CornerRadius = Shape.CornerXXL, Padding = _menuSidebar != null ? new Thickness(22, 20, 22, 20) : new Thickness(30, 26, 30, 26),
                VerticalAlignment = VerticalAlignment.Center, Child = panel,
            };
            // Centred over a game; inside the sidebar in Quick access, where Close game is on its Game tab.
            PlaceOverMenu(_menuDialog, 620);
            var scrim = MenuScrim();
            scrim.Children.Add(_menuDialog);
            _menuDialog = new Border { Child = scrim };
            GameMenuOverlay.Children.Add(_menuDialog);
        }

        /// <summary>
        /// A question over the menu: A runs <paramref name="confirm"/>, B cancels. <paramref name="text"/> may be empty;
        /// <paramref name="yesColor"/> marks a button that loses something (red), otherwise the button is white.
        /// </summary>
        private void AskInMenu(string title, string text, string yes, Action confirm, Color? yesColor = null)
        {
            _menuAsk = (title, text, yes, yesColor, confirm);
            ShowMenuAsk();
            UiSound.Play(ElementSoundKind.Show);
        }

        /// <summary>"Force close …?" for a suspended game on the Switch to shelf.</summary>
        private void AskKillSuspended(SuspendedGame entry)
        {
            if (ThemePreview.Holds(PreviewGate.Close)) return;
            AskInMenu(L10n.Format("Close0", entry.Name), L10n.Get("GameClosesRightAwayAnythingSince"), L10n.Get("CloseGame"), async () =>
            {
                bool closed = await QuickResume.ForceCloseSuspendedAsync(entry);
                ShowToast(closed ? L10n.Format("0WasClosed", entry.Name) : L10n.Format("WindowsDidntLetScarlettClose0", entry.Name), closed ? NoticeKind.Info : NoticeKind.Error);
                if (_menuOpen) FillMenuBody();
            }, Palette.Danger);
        }

        private void ShowMenuAsk()
        {
            if (_menuAskEl != null) GameMenuOverlay.Children.Remove(_menuAskEl);
            _menuAskEl = null;
            if (_menuAsk is not { } ask) return;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(DialogButton("A", ask.Yes, true, ask.YesColor));
            buttons.Children.Add(DialogButton("B", L10n.Get("Cancel"), false));
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = ask.Title, FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold, TextWrapping = TextWrapping.WrapWholeWords });
            if (ask.Text.Length > 0)
                panel.Children.Add(new TextBlock { Text = ask.Text, FontSize = TypeRamp.BodyLarge, Foreground = Paint(Palette.TextSecondary), TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 22 });
            panel.Children.Add(buttons);
            var box = new Border
            {
                Background = Paint(Palette.SurfaceRaised), BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Hairline)), BorderThickness = new Thickness(1),
                CornerRadius = Shape.CornerXXL, Padding = _menuSidebar != null ? new Thickness(22, 20, 22, 20) : new Thickness(30, 26, 30, 26),
                VerticalAlignment = VerticalAlignment.Center, Child = panel,
            };
            PlaceOverMenu(box, 560);
            var scrim = MenuScrim();
            scrim.Children.Add(box);
            _menuAskEl = new Border { Child = scrim };
            GameMenuOverlay.Children.Add(_menuAskEl);
        }

        private Border DialogButton(string key, string label, bool primary, Color? color = null)
        {
            var bg = color is Color c ? new SolidColorBrush(c) : primary ? Paint(Palette.OverlayLight) : Paint(Palette.LightAt(Theming.Opacity.Hairline));
            var fg = primary && color == null ? Paint(Palette.TextOnLight) : Paint(Palette.Text);
            return new Border
            {
                Background = bg, CornerRadius = Shape.CornerLarge, Padding = new Thickness(16, 10, 18, 10),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { KeyGlyph(key, fg, primary && color == null), new TextBlock { Text = label, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, Foreground = fg, VerticalAlignment = VerticalAlignment.Center } } },
            };
        }

        // ── Input ───────────────────────────────────────────────────────

        private void GameMenuInput(PadButton b)
        {
            if (_menuResuming || (_homeMenuClosing != null && _homeMenuClosing == _menuVisuals)) return;
            if (_picker != null) { PickerInput(b); return; }
            if (_menuAsk is { } ask)
            {
                if (b is not (PadButton.A or PadButton.B)) return;
                _menuAsk = null;
                ShowMenuAsk();
                if (b == PadButton.A) { UiSound.Play(ElementSoundKind.Invoke); ask.Confirm(); }
                else UiSound.Play(ElementSoundKind.GoBack);
                return;
            }
            if (_menuClose == "ask")
            {
                // Close ends the game right away (asking it to quit could leave it half-closed with no window).
                if (b == PadButton.A) MenuForceClose();
                else if (b == PadButton.B) { _menuClose = ""; ShowMenuDialog(); }
                return;
            }
            if (_menuClose == "closing")
            {
                bool slow = DateTime.UtcNow - _menuCloseAt > TimeSpan.FromSeconds(4);
                if (slow && b == PadButton.Y) MenuForceClose();
                else if (slow && b == PadButton.X) { _menuClose = ""; MenuShowGame(); }
                else if (b == PadButton.B && slow) { _menuCloseAt = DateTime.UtcNow; ShowMenuDialog(); }
                return;
            }
            // Editing the card's Command Center board: its own buttons (A move or add, Y size, X remove, Menu or B done),
            // nothing else.
            if (_model.Editing && CardTilesShown)
            {
                BoardEditInput(b);
                return;
            }
            // Menu on Command Center edits its board (a tile held is let go first).
            if (b == PadButton.Menu && CardTilesShown && !_tourMenuShowing)
            {
                StartBoardEdit();
                UiSound.Play(ElementSoundKind.Invoke);
                return;
            }
            // A held tile keeps the focus: Left / Right adjust it, A or B let go (B doesn't resume the game then).
            // LT / RT still change the power mode.
            if (_menuGrabbed is { } held)
            {
                if (!_menuItems.Contains(held)) SetMenuGrab(null);
                else
                {
                    switch (b)
                    {
                        case PadButton.A or PadButton.B:
                            SetMenuGrab(null);
                            UiSound.Play(b == PadButton.A ? ElementSoundKind.Invoke : ElementSoundKind.GoBack);
                            if (b == PadButton.A && !ThemePreview.Holds(PreviewGate.QuickAccessChange)) held.Commit?.Invoke();
                            return;
                        case PadButton.Left or PadButton.Right:
                            if (ThemePreview.Holds(PreviewGate.QuickAccessChange)) return;
                            held.Adjust?.Invoke(b == PadButton.Right ? 1 : -1);
                            UiSound.Play(ElementSoundKind.Focus);
                            return;
                        case PadButton.LT or PadButton.RT:
                            break;
                        // The Power tile's X (its way of control) works while it is held, and it stays held.
                        case PadButton.X when held.X != null:
                            if (!ThemePreview.Holds(held.XGate)) held.X();
                            return;
                        default:
                            return;
                    }
                }
            }
            switch (b)
            {
                // LT / RT change the power mode on the Game tab only, or the quick menu's Performance tab (their Power tile
                // shows it); elsewhere they do nothing.
                case PadButton.LT: _model.Run(GameMenuViewModel.PowerDown); return;
                case PadButton.RT: _model.Run(GameMenuViewModel.PowerUp); return;
                case PadButton.B: _model.Run(GameMenuViewModel.Close); return;
                // View closes the menu over Home, where it opened it; over a game it stays ignored.
                case PadButton.View: if (_menuHome) CloseHomeMenu(); return;
                // Y anywhere in the quick menu: the full menu over the game (when it offers that).
                case PadButton.Y when _menuInQuickWindow: _model.Run(GameMenuViewModel.FullMenu); return;
                case PadButton.LB: if (_model.Run(GameMenuViewModel.PreviousTab)) ShowMenuTab(); return;
                case PadButton.RB: if (_model.Run(GameMenuViewModel.NextTab)) ShowMenuTab(); return;
            }
            if (_menuItems.Count == 0) return;
            var cur = _menuItems[Math.Clamp(_model.Cursor, 0, _menuItems.Count - 1)];
            switch (b)
            {
                case PadButton.Y when cur.Close != null:
                    if (!ThemePreview.Holds(PreviewGate.Close)) cur.Close();
                    return;
                case PadButton.X when cur.Suspended != null:
                    AskKillSuspended(cur.Suspended);
                    return;
                case PadButton.X when cur.X != null:
                    if (!ThemePreview.Holds(cur.XGate)) cur.X();
                    return;
                case PadButton.A:
                    ActivateMenuItem(cur);
                    UiSound.Play(ElementSoundKind.Invoke);
                    return;
                case PadButton.Left or PadButton.Right:
                {
                    int dir = b == PadButton.Right ? 1 : -1;
                    if (cur.Adjust != null && !cur.Grab && !cur.Tile)
                    {
                        if (!ThemePreview.Holds(PreviewGate.QuickAccessChange)) { cur.Adjust(dir); UiSound.Play(ElementSoundKind.Focus); }
                        return;
                    }
                    long move = FrameProbe.Stamp();
                    MoveSpatial(dir, 0);
                    FrameProbe.AddWorkSince("menu:move", move);
                    return;
                }
                case PadButton.Up or PadButton.Down:
                {
                    long move = FrameProbe.Stamp();
                    MoveSpatial(0, b == PadButton.Down ? 1 : -1);
                    FrameProbe.AddWorkSince("menu:move", move);
                    return;
                }
            }
        }

        /// <summary>
        /// Move focus to the nearest item in that direction on screen (so Down always goes down, whatever
        /// the layout): candidates must lie in the direction; the score favours staying in line. On the settings
        /// board Up / Down stay in the column (only items above or below in line count), Left / Right go to the
        /// nearest edge (the next segment of a choice bar, or the next column), and ties go to the nearest centre.
        /// With <paramref name="among"/>, only the items it accepts are candidates (the Command Center board or the edit
        /// panel beside it). False when nothing lies that way.
        /// </summary>
        private bool MoveSpatial(int dx, int dy, Func<MenuItem, bool>? among = null)
        {
            if (_menuItems.Count == 0) return false;
            Windows.Foundation.Rect Bounds(Border el)
            {
                try { return el.TransformToVisual(GameMenuOverlay).TransformBounds(new Windows.Foundation.Rect(0, 0, el.ActualWidth, el.ActualHeight)); }
                catch { return new Windows.Foundation.Rect(); }
            }
            var from = Bounds(_menuItems[_model.Cursor].El);
            double cx = from.X + from.Width / 2, cy = from.Y + from.Height / 2;
            bool board = _menuBoard != null;
            int best = -1;
            double bestScore = double.MaxValue;
            for (int i = 0; i < _menuItems.Count; i++)
            {
                if (i == _model.Cursor || _menuItems[i].El.ActualWidth <= 0) continue;
                if (among != null && !among(_menuItems[i])) continue;
                var r = Bounds(_menuItems[i].El);
                double ox = r.X + r.Width / 2, oy = r.Y + r.Height / 2;
                double primary, secondary, tie = 0;
                if (dy != 0)
                {
                    // Must be past the current item's edge in that direction.
                    if (dy > 0 ? r.Top < from.Bottom - 4 : r.Bottom > from.Top + 4) continue;
                    primary = Math.Abs(oy - cy);
                    // Overlapping horizontally counts as "in line".
                    secondary = Math.Max(0, Math.Max(r.Left - from.Right, from.Left - r.Right));
                    if (board)
                    {
                        if (secondary > 0) continue;
                        primary = dy > 0 ? r.Top - from.Bottom : from.Top - r.Bottom;
                        tie = Math.Abs(ox - cx) * 0.25;
                    }
                }
                else
                {
                    if (dx > 0 ? r.Left < from.Right - 4 : r.Right > from.Left + 4) continue;
                    primary = Math.Abs(ox - cx);
                    secondary = Math.Max(0, Math.Max(r.Top - from.Bottom, from.Top - r.Bottom));
                    if (board)
                    {
                        primary = Math.Max(0, dx > 0 ? r.Left - from.Right : from.Left - r.Right);
                        tie = Math.Abs(oy - cy) * 0.25;
                    }
                }
                // In line (overlapping across the move) always beats out of line, however near: Left from a tile goes to
                // the tile beside it, even a wide one whose centre is further off, not diagonally to the row below.
                double score = (secondary > 0 ? 1e6 : 0) + primary + secondary * 3 + tie;
                if (score < bestScore) { bestScore = score; best = i; }
            }
            if (best < 0) return false;
            MoveMenuFocus(best);
            return true;
        }

        /// <summary>The card a control on the settings board sits in: the board's columns hold the cards.</summary>
        private FrameworkElement? BoardCardOf(DependencyObject el)
        {
            if (_menuBoard?.Content is not Panel columns) return null;
            for (DependencyObject? at = el, up = VisualTreeHelper.GetParent(el); up != null; at = up, up = VisualTreeHelper.GetParent(up))
                if (VisualTreeHelper.GetParent(up) == columns) return at as FrameworkElement; // up is a column, at the card in it
            return null;
        }

        private FrameworkElement? _menuPowerHint;   // "LT / RT  Power mode" in the footer: shown on the Game tab only

        private void MoveMenuFocus(int index)
        {
            _model.Run(GameMenuViewModel.Select, index);
            UpdateMenuFocus();
            UiSound.Play(ElementSoundKind.Focus);
            var el = _menuItems[index].El;
            // The settings tabs page sideways: the whole card the control is in comes into view (not only the control),
            // with a little of what is past it.
            if (_menuBoard != null)
            {
                FrameworkElement target = BoardCardOf(el) ?? el;
                target.StartBringIntoView(new BringIntoViewOptions
                {
                    AnimationDesired = true,
                    TargetRect = new Windows.Foundation.Rect(-BoardColumnGap * 2, 0, target.ActualWidth + BoardColumnGap * 4, target.ActualHeight),
                });
            }
            else el.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = true });
        }

        private void UpdateMenuFocus()
        {
            for (int i = 0; i < _menuItems.Count; i++)
            {
                bool on = i == _model.Cursor;
                if (_menuItems[i].El.Tag is "grow")
                {
                    _menuItems[i].El.Scale = on ? new System.Numerics.Vector3(1.12f, 1.12f, 1) : System.Numerics.Vector3.One;
                    Canvas.SetZIndex(_menuItems[i].El, on ? 1 : 0);
                }
                var edge = on ? MenuRing(_menuItems[i]) : _menuItems[i].Idle ?? _menuNoEdge;
                // Set only where it changes (the property gives back the brush that was set): a move touches two borders.
                if (!ReferenceEquals(_menuItems[i].El.BorderBrush, edge)) _menuItems[i].El.BorderBrush = edge;
                if (_menuItems[i].Hint is { } hint) hint.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                if (_menuItems[i].Unlit is { } unlit) unlit.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
                // Its words whole while it is lit (a cut name scrolls), one line with "…" again once the cursor moves on.
                if (_menuItems[i].Fits is { } fits)
                    foreach (var fit in fits) fit.Focused = on;
            }
            if (_menuCloseHint != null)
            {
                var at = _model.Cursor >= 0 && _model.Cursor < _menuItems.Count ? _menuItems[_model.Cursor] : null;
                // An X that closes something has its label (XLabel); the Power tile's X names its way in the tile instead.
                _menuCloseHint.Visibility = at != null && (at.Close != null || at.Suspended != null || at.XLabel != null) ? Visibility.Visible : Visibility.Collapsed;
                if (_menuCloseHintLabel != null && at?.XLabel is { } label) _menuCloseHintLabel.Text = label;
            }
            if (_menuHintsNormal != null) _menuHintsNormal.Visibility = _menuGrabbed == null ? Visibility.Visible : Visibility.Collapsed;
            if (_menuHintsGrab != null) _menuHintsGrab.Visibility = _menuGrabbed != null ? Visibility.Visible : Visibility.Collapsed;
            ShowCardHints();
            UpdateMenuDetail();
            UpdateClip();
        }

        /// <summary>
        /// The focused item's ring: white, or green on a white or near-white fill (a white ring wouldn't show there: the
        /// Game tab's white buttons, the chosen segment of a choice bar) and on a held control.
        /// </summary>
        private Brush MenuRing(MenuItem item)
        {
            bool light = item.El.Background is SolidColorBrush sb && sb.Color.A == 0xFF && sb.Color.R >= 0xE0 && sb.Color.G >= 0xE0 && sb.Color.B >= 0xE0;
            return light || item == _menuGrabbed || IsCarried(item) ? Palette.AccentBrush : Palette.FocusRingBrush;
        }

        /// <summary>A on an item (or a tap): a slider tile is taken hold of; anything else runs, or steps its value on.</summary>
        private void ActivateMenuItem(MenuItem item)
        {
            // A theme preview shows the card but holds back every change made from it, plugin tabs' rows too: none of
            // their handlers is called (docs/theme-packages.md, section 4).
            if (!item.AsksItself && ThemePreview.Holds(PreviewGate.QuickAccessChange)) return;
            if (item.Grab) { SetMenuGrab(item); return; }
            if (item.Activate != null) item.Activate();
            else item.Adjust?.Invoke(+1);
        }

        /// <summary>Take hold of a tile, or let go (null): its ring turns green and ‹ › show by its value; the footer says how.</summary>
        private void SetMenuGrab(MenuItem? item)
        {
            var old = _menuGrabbed;
            _menuGrabbed = item;
            if (old != null && old != item) old.Grabbed?.Invoke(false);
            item?.Grabbed?.Invoke(true);
            UpdateMenuFocus();
        }

        /// <summary>
        /// The description panel beside the settings rows: the focused row's label, its description and a live line,
        /// fading in on the compositor as the focus moves to another row.
        /// </summary>
        private void UpdateMenuDetail(bool refresh = false)
        {
            if (_menuDetailPanel == null || _menuDetailTitle == null || _menuDetailText == null || _menuDetailExtra == null) return;
            var item = _model.Cursor >= 0 && _model.Cursor < _menuItems.Count ? _menuItems[_model.Cursor] : null;
            if (item?.Title == null)
            {
                _menuDetailPanel.Opacity = 0;
                _menuDetailShown = null;
                return;
            }
            _menuDetailPanel.Opacity = 1;
            string? extra = item.Extra?.Invoke();
            _menuDetailExtra.Text = extra ?? "";
            _menuDetailExtra.Visibility = extra != null ? Visibility.Visible : Visibility.Collapsed;
            if (refresh || item == _menuDetailShown) return;
            bool first = _menuDetailShown == null;
            _menuDetailShown = item;
            _menuDetailTitle.Text = item.Title;
            _menuDetailText.Text = item.Detail ?? "";
            _menuDetailText.Visibility = item.Detail != null ? Visibility.Visible : Visibility.Collapsed;
            if (first || _menuDetailContent == null) return; // the panel itself fades in with the rows
            try
            {
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_menuDetailContent);
                var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(0, 0);
                fade.InsertKeyFrame(1, 1);
                fade.Duration = MenuDetailFade;
                visual.StartAnimation("Opacity", fade);
            }
            catch (Exception ex) { DebugLogger.Log("[GameMenu] description fade failed: " + ex.Message); }
        }

        private static TimeSpan MenuDetailFade => Motion.Fast;

        private void UseSheet(Border card, ClipSheet sheet)
        {
            var brush = sheet.CreateBrush();
            card.BackgroundSizing = BackgroundSizing.OuterBorderEdge; // the brush spans the whole card, so frames line up
            card.Background = brush;
            _menuSheets[card] = (brush, sheet);
        }

        /// <summary>The highlighted card plays its clip; the others show its first frame.</summary>
        private void UpdateClip()
        {
            var focused = _model.Cursor >= 0 && _model.Cursor < _menuItems.Count ? _menuItems[_model.Cursor].El : null;
            _sheetPlayer ??= new SheetPlayer(DispatcherQueue);
            if (focused != null && _menuSheets.TryGetValue(focused, out var c)) _sheetPlayer.Play(focused, c.Brush, c.Sheet);
            else _sheetPlayer.Stop();
        }

        private void StopClip() => _sheetPlayer?.Stop();

        private void SetMenuTab(MenuTab tab)
        {
            _model.Run(GameMenuViewModel.SelectTab, tab);
            ShowMenuTab();
        }

        /// <summary>Another tab was picked (the cursor at its start): its rows come in.</summary>
        private void ShowMenuTab()
        {
            long tab = FrameProbe.Stamp();
            UiSound.Play(ElementSoundKind.MoveNext);
            FillMenuBody(switching: true);
            // The press's own part; the tab's rows come a frame later (menu:tab-rows).
            FrameProbe.AddWorkSince("menu:tab", tab);
        }

        // ── State ───────────────────────────────────────────────────────

        private void RefreshMenuState()
        {
            if (!_menuOpen) return;
            var started = DateTime.UtcNow;
            var visuals = _menuVisuals;
            var displayWindow = MenuDisplayWindow;
            bool home = _menuHome;
            // The microphone is only read while its tile can show (on the card's board, or offered while it is edited).
            bool microphone = _model.ReadsMicrophone;
            _ = Task.Run(() =>
            {
                JsonObject st;
                try { st = CommandCenterBridge.Snapshot(displayWindow, microphone); }
                catch (Exception ex) { DebugLogger.Log("[GameMenu] state failed: " + ex.Message); return; }
                // Over Home the menu changes the defaults, never a game's own settings: the state names the game
                // Scarlett last saw in front, which may still be running (or suspended) behind Home.
                if (home)
                {
                    // Dynamic's or Battery life's figures are the running game's while its preset is on: not the
                    // default's the menu shows here (the tile names the default's way without them).
                    if (Obj(st, "game") != null && MenuPresetOn(st)) st.Remove("dyn");
                    st.Remove("game");
                    st.Remove("preset");
                    (st["watts"] as JsonObject)?.Remove("game");
                }
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_menuOpen || _menuVisuals != visuals) return;
                    if (started < _menuLocalAt.AddMilliseconds(300)) return; // older than a change just made here
                    // Read before the microphone was asked for (the board's edit began meanwhile): what the menu has of
                    // it stays, so the panel doesn't lose its Microphone tile until the next read.
                    if (!microphone && _model.ReadsMicrophone && Obj(_menuState, "sys") is { } had && had.ContainsKey("micMute"))
                        Sub(st, "sys")["micMute"] = had["micMute"]?.DeepClone();
                    _menuState = st;
                    // The tiles were built before the state said which of them apply (brightness, and on the card the
                    // frame rate limit and desktop controls, and the Game preset switch above them), or that has changed
                    // since: again. Not while a tile is held or the board is being edited: what is under the cursor would change.
                    if (_menuTileIds != null && _menuTileDevice != null && _menuGrabbed == null && !_model.Editing
                        && (!_menuTileIds.SequenceEqual(TileIdsFor(StateTileDevice(_menuTileDevice, st)))
                            || _menuPresetSwitchShown != PresetSwitchShows(StateTileDevice(_menuTileDevice, st))))
                    {
                        FillMenuRows();
                        return;
                    }
                    ApplyMenuState();
                });
            });
        }

        private void ApplyMenuState()
        {
            var st = _menuState;
            if (st == null) return;
            long apply = FrameProbe.Stamp();
            var m = st["m"] as JsonObject;
            var parts = new List<string>();
            if (Num(m, "bat") is double bat)
                parts.Add($"{bat:0}%" + (Bool(m, "charging") == true ? " ⚡" : ""));
            parts.Add(DateTime.Now.ToString(SettingsStore.Data.Clock24h ? "HH:mm" : "h:mm tt"));
            // The side rail is narrow: battery over the time.
            if (_menuStatus != null) _menuStatus.Text = string.Join(_menuRail ? "\n" : "     ", parts);
            if (_menuLiveStatus != null) _menuLiveStatus.Text = MenuStatusLine();
            foreach (var i in _menuItems) i.Update?.Invoke(st);
            foreach (var r in _menuReadouts) r(st);
            UpdateMenuDetail(refresh: true);
            FrameProbe.AddWorkSince("menu:state", apply);
        }

        /// <summary>Change the menu's copy of the state right away, so repeated presses build on each other.</summary>
        private void Local(Action<JsonObject> change)
        {
            if (_menuState == null) return;
            _menuLocalAt = DateTime.UtcNow;
            try { change(_menuState); } catch { }
            ApplyMenuState();
        }

        /// <summary>The window whose screen the Performance tab's Screen card shows and changes: the game's, or over Home, Scarlett's own.</summary>
        private IntPtr MenuDisplayWindow => _menuHwnd != IntPtr.Zero ? _menuHwnd : App.MainHwnd;

        private async void ChangeMenuDisplay(int w, int h, int hz)
        {
            if (!DeviceProfile.IsLivingRoom)
            {
                var cmd = new JsonObject { ["t"] = "display", ["w"] = w, ["h"] = h, ["hz"] = hz };
                if (_menuHome) cmd["scope"] = "default"; // over Home a change is to the normal settings (GamePresets.Keep)
                if (CommandCenterBridge.Run(cmd) is { } failed)
                    ShowToast(failed, NoticeKind.Error);
                RefreshMenuState();
                return;
            }
            if (CommandCenterBridge.PreviewDisplayMode(MenuDisplayWindow, w, h, hz, out var finish) is { } error)
            {
                ShowToast(error, NoticeKind.Error);
                return;
            }

            void Finish(bool keep)
            {
                bool done = finish != null;
                if (finish?.Invoke(keep) is { } failure) { ShowToast(failure, NoticeKind.Error); done = false; }
                finish = null;
                // A mode the player kept goes into the game's preset while one is in force (over Home, into the normal
                // settings it puts back), as the "display" command does on a handheld (GamePresets.Keep).
                if (done && keep)
                    GamePresets.Keep((w > 0 && h > 0 ? PresetPart.Resolution : PresetPart.None) | (hz > 0 ? PresetPart.RefreshRate : PresetPart.None), forGame: !_menuHome);
                if (_menuOpen) ResizeMenuAfterDisplayChange();
                RefreshMenuState();
            }

            ResizeMenuAfterDisplayChange();
            OpenPicker(L10n.Get("ConfirmDisplayMode"), new()
            {
                (L10n.Get("RevertDisplayMode"), false, () => Finish(false)),
                (L10n.Get("KeepDisplayMode"), false, () => Finish(true)),
            }, () => Finish(false));
            await Task.Delay(TimeSpan.FromSeconds(15));
            if (finish != null) ClosePicker();
        }

        private void ResizeMenuAfterDisplayChange()
        {
            if (_menuInQuickWindow) { PlaceQuickMenu(); return; }
            if (MenuOwnWindow is not { } window || !MenuOwnsFocus) return;
            try { window.ShowOver(_menuHwnd); }
            catch (Exception ex) { DebugLogger.Log($"[GameMenu] could not resize for display mode: {ex.Message}"); }
        }

        private void MenuSetWatts(int watts, bool manual)
        {
            var st = _menuState;
            if (st == null) return;
            bool game = Obj(st, "game") != null && MenuPresetOn(st);
            string scope = game ? "game" : "default", src = MenuSource(st);
            // Nothing changes (held at an end), unless Dynamic or Battery life is on: setting the watts goes back to Manual.
            bool way = MenuWay(st) != PowerWays.ManualId;
            if (!way && MenuWatts(st) == watts && (MenuMode(st) == "manual") == (manual && watts > 0)) return;
            Local(s2 =>
            {
                var w = Sub(s2, "watts");
                Sub(w, scope)[src] = watts;
                Sub(Sub(w, "manual"), scope)[src] = manual && watts > 0;
                // The service puts the profile back to the Manual way when its watts are set: the tile shows it at once.
                if (way)
                {
                    Sub(Sub(w, "way"), scope)[src] = PowerWays.ManualId;
                    s2.Remove("dyn");
                }
            });
            CommandCenterBridge.Run(new JsonObject { ["t"] = "watts", ["scope"] = scope, ["src"] = src, ["w"] = watts, ["manual"] = manual });
            if (_menuHome) _homeSurface.UpdateHeroMeta(); // Home, behind the menu, shows the default limit
        }

        // ── Commands the settings rows and the Game tab's quick tiles share ──

        private static double? MenuBrightness(JsonObject st) => Num(Obj(st, "disp"), "bright");
        private static double? MenuVolume(JsonObject st) => Num(Obj(st, "sys"), "vol");
        private static string MenuOverlayStyle(JsonObject st) => Str(Obj(st, "ov"), "style") is { Length: > 0 } v ? v : "off";
        private static string MenuOverlayStyleName(JsonObject st) => L10n.Get(MenuOverlayStyles.FirstOrDefault(x => x.Id == Str(Obj(st, "ov"), "style")).Key ?? "Off");

        /// <summary>Brightness 5 % up or down, shown at once and sent as the widget sends it.</summary>
        private void MenuStepBrightness(int dir)
        {
            var st = _menuState; if (st == null) return;
            int b = ScarlettMenu.StepPercent((int)(MenuBrightness(st) ?? 50), dir);
            Local(s2 => Sub(s2, "disp")["bright"] = b);
            CommandCenterBridge.Run(new JsonObject { ["t"] = "brightness", ["v"] = b });
        }

        /// <summary>Volume 5 up or down.</summary>
        private void MenuStepVolume(int dir)
        {
            var st = _menuState; if (st == null) return;
            int v = ScarlettMenu.StepPercent((int)(MenuVolume(st) ?? 50), dir);
            Local(s2 => Sub(s2, "sys")["vol"] = v);
            CommandCenterBridge.Run(new JsonObject { ["t"] = "volume", ["v"] = v });
        }

        /// <summary>One of the performance overlay's settings (style, pos, size).</summary>
        private void MenuSetOverlay(string key, string value)
        {
            Local(st => Sub(st, "ov")[key] = value);
            CommandCenterBridge.Run(new JsonObject { ["t"] = "overlay", [key] = value });
        }

        /// <summary>The overlay tile: the next style, round to Off after the last.</summary>
        private void MenuCycleOverlayStyle()
        {
            var st = _menuState; if (st == null) return;
            var ids = MenuOverlayStyles.Select(x => x.Id).ToList();
            MenuSetOverlay("style", ids[ScarlettMenu.NextInCycle(ids.Count, ids.IndexOf(MenuOverlayStyle(st)))]);
        }

        /// <summary>
        /// After a change to one of the graphics driver's features: what went wrong, if anything; otherwise the change is
        /// kept in the game's preset while one is in force (over Home in the normal settings, GamePresets.Keep).
        /// </summary>
        private void MenuGfxResult(string? error, PresetPart part)
        {
            if (error != null) ShowToast(error, NoticeKind.Error);
            else GamePresets.Keep(part, forGame: !_menuHome);
            ApplyMenuState();
        }

        private void MenuToggleRsr() => MenuGfxResult(AmdGraphics.SetRsr(!AmdGraphics.Read().Rsr.On, null), PresetPart.Rsr);
        private void MenuToggleFsr4() => MenuGfxResult(AmdGraphics.SetFsr4(!AmdGraphics.Read().Fsr4.On), PresetPart.Fsr4);
        private void MenuToggleFrameGen() => MenuGfxResult(AmdGraphics.SetFrameGen(!AmdGraphics.Read().FrameGen.On), PresetPart.FrameGen);

        // The frame rate limit (the Performance tab's row, Quick access's tile): with Game preset on it is the game's own,
        // otherwise (and over Home) the default (FrameLimit).
        private static JsonObject? MenuFrtc(JsonObject? st) => Obj(Obj(st, "gfx"), "frtc");
        private static bool MenuFrameLimitSupported(JsonObject? st) => Bool(MenuFrtc(st), "sup") == true;
        private static int MenuFrameLimitNow(JsonObject? st) => Bool(MenuFrtc(st), "on") == true ? (int)(Num(MenuFrtc(st), "fps") ?? 0) : 0;
        private static string MenuFrameLimitLabel(int fps) => fps > 0 ? $"{fps} FPS" : L10n.Get("Off");

        /// <summary>The limit the menu shows and changes: over Home the default, otherwise what the driver has now.</summary>
        private int MenuFrameLimit(JsonObject? st) => _menuHome ? (int)(Num(MenuFrtc(st), "def") ?? MenuFrameLimitNow(st)) : MenuFrameLimitNow(st);

        private static List<int> MenuFrameLimitSteps(JsonObject st, int cur) =>
            FrameRateLimits.Steps((int)(Num(MenuFrtc(st), "min") ?? 0), (int)(Num(MenuFrtc(st), "max") ?? 0), (int)(Num(Obj(st, "disp"), "hz") ?? 0), cur);

        private void MenuSetFrameLimit(int next)
        {
            var cmd = new JsonObject { ["t"] = "gfx", ["what"] = "frtc", ["on"] = next > 0 };
            if (next > 0) cmd["fps"] = next;
            if (_menuHome) cmd["scope"] = "default";
            if (CommandCenterBridge.Run(cmd) != null) { ShowToast(L10n.Get("NotAvailableWithThisGraphicsDriver"), NoticeKind.Error); return; }
            Local(s2 =>
            {
                var f = Sub(Sub(s2, "gfx"), "frtc");
                // Over Home the default changes; what the driver has is a running game's business.
                if (_menuHome) { f["def"] = next; return; }
                f["on"] = next > 0;
                if (next > 0) f["fps"] = next;
            });
        }

        /// <summary>The frame rate limits in a list over the menu (the row full screen, the tile in Quick access).</summary>
        private void MenuPickFrameLimit()
        {
            var st = _menuState; if (st == null || !MenuFrameLimitSupported(st)) return;
            int cur = MenuFrameLimit(st);
            OpenPicker(L10n.Get("FrameRateLimit"), MenuFrameLimitSteps(st, cur).Select(fps => (MenuFrameLimitLabel(fps), fps == cur, (Action)(() => { MenuSetFrameLimit(fps); ApplyMenuState(); }))).ToList());
        }

        /// <summary>
        /// Game preset on or off for the game in front (the switch at the top of Command Center, the Performance tab's row):
        /// on, the game's saved settings come back, or the first time a copy of the settings in use; off, the normal
        /// settings come back and the preset is kept (GamePresets). The rest of the state follows at the next refresh.
        /// </summary>
        private void MenuToggleGamePreset()
        {
            var st = _menuState; if (st == null) return;
            bool on = !MenuPresetOn(st);
            if (CommandCenterBridge.Run(new JsonObject { ["t"] = "preset", ["on"] = on }) is { } error) { ShowToast(error, NoticeKind.Error); return; }
            Local(s2 => Sub(s2, "preset")["on"] = on);
        }

        /// <summary>
        /// Desktop controls on or off for the app or game in front, as the Command Center widget's tile turns them
        /// (DesktopControlsService, through the widget's command); Scarlett says so in its pill.
        /// </summary>
        private void MenuToggleDesktopControls()
        {
            bool on = Bool(Obj(_menuState, "desk"), "on") == true;
            CommandCenterBridge.Run(new JsonObject { ["t"] = "desktop" });
            Local(s2 => Sub(s2, "desk")["on"] = !on);
        }

        // The device the quick tiles were last built for (MenuTileDevice), so the state can say when they change.
        private GameMenuDevice? _menuTileDevice;

        /// <summary>
        /// What the device and the state say about the quick tiles (GameMenuViewModel.TilesFor). The graphics driver is only
        /// asked where its tiles can show: a living-room PC may have any graphics card. Windows' game captures likewise
        /// (two registry reads): only where the Record tile can show (GameMenuViewModel.ReadsCapture), so not for the
        /// full menu's Game tab, the card over Home, or a board the tile isn't on. Discord's install the same way, for its
        /// tiles (GameMenuViewModel.ReadsDiscord).
        /// </summary>
        private GameMenuDevice MenuTileDevice(JsonObject? st)
        {
            var amd = DeviceProfile.IsLivingRoom ? null : AmdGraphics.Shown();
            return StateTileDevice(new GameMenuDevice(PowerService.Supported, DeviceProfile.IsLivingRoom, Brightness: true,
                amd?.Rsr.Supported == true, amd?.Fsr4.Supported == true, amd?.FrameGen.Supported == true,
                FanMode: Services.Devices.Handheld.Current.Thermal?.Available == true, Lossless: LosslessScaling.Installed,
                Capture: _model.ReadsCapture && GameCapture.Available, Discord: ExperimentalFeatures.IsOn(ExperimentalFeature.DiscordTiles)
                    && _model.ReadsDiscord && DiscordClient.Installed), st);
        }

        /// <summary>
        /// <paramref name="device"/> with what the state says (none yet: what is likely, as the Performance tab assumes):
        /// the screen's brightness, the frame rate limit, a game whose power profile Scarlett keeps, and an app or game
        /// desktop controls can be turned on for; the radios Connections has found (all of them until it has read them);
        /// another controller connected, for the built-in controls' tile; and a recording device, for the Microphone tile.
        /// </summary>
        private GameMenuDevice StateTileDevice(GameMenuDevice device, JsonObject? st) => device with
        {
            Brightness = BrightnessTile(st),
            // On a PC without power control the tile comes with Game preset on PCs, on the Experimental channel only.
            FrameLimit = (st == null || MenuFrameLimitSupported(st))
                && (PowerService.Supported || ExperimentalFeatures.IsOn(ExperimentalFeature.PcGamePreset)),
            GamePreset = st == null ? _menuGame != null && GamePresets.InForceHere : Obj(st, "game") != null && Bool(st, "presets") != false,
            DesktopControls = st == null ? DesktopControlsService.LastApp != null : Obj(st, "desk") != null,
            CpuBoost = st == null || Bool(Obj(st, "sys"), "boost") != null,
            LibraryGame = _menuGame != null,
            Wifi = Connections.MayHave(ConnectionRadio.WiFi),
            Bluetooth = Connections.MayHave(ConnectionRadio.Bluetooth),
            OtherController = ExternalControllerSwitch.Offered,
            Microphone = st == null || MenuMicMuted(st) != null,
        };

        /// <summary>
        /// The tiles the tab now showing them would be built with on <paramref name="device"/>: the card's Command Center
        /// board as it shows where the card is, or the full menu's Game tab tiles.
        /// </summary>
        private IReadOnlyList<string> TileIdsFor(GameMenuDevice device) => _menuTileContext == GameMenuViewModel.OverGameContext
            ? GameMenuViewModel.TilesFor(device, _menuTileContext)
            : CommandCenterBoard.Shown(_model.Board, device, _menuTileContext).Select(t => t.Id).ToList();

        /// <summary>
        /// "Now drawing 14.2 W" under the power rows' description, while there is a reading (PowerService.SystemDrawWatts,
        /// on battery), as the state read off the UI thread has it.
        /// </summary>
        private string? MenuDrawLine() =>
            Num(Obj(_menuState, "m"), "draw") is double draw ? L10n.Format("NowDrawing0", $"{draw:0.0}") : null;

        // ── Power mode on LT / RT ───────────────────────────────────────

        private string MenuModeLabel(JsonObject st)
        {
            if (Bool(st, "scarlett") == false) return PowerService.OemSoftware;
            if (MenuWay(st) is var way && way != PowerWays.ManualId) return MenuWayLabel(st, way, "  ·  ");
            int w = MenuWatts(st);
            string mode = MenuMode(st);
            string name = L10n.Get(MenuModes.First(x => x.Id == mode).Key);
            return w > 0 ? $"{name}  ·  {w} W" : name;
        }

        // ── Ways of control: Dynamic and Battery life (X on the Power tile) ──

        /// <summary>A way's name: "Dynamic", "Battery life" (<paramref name="brief"/>: "Battery", beside its time left), "Manual".</summary>
        private static string MenuWayName(string way, bool brief = false) => way switch
        {
            PowerWays.DynamicId => L10n.Get("PowerWayDynamic"),
            PowerWays.BatteryId => L10n.Get(brief ? "PowerWayBatteryShort" : "PowerWayBatteryLife"),
            _ => L10n.Get("Manual"),
        };

        /// <summary>"3 h 30 left", or under an hour "45 min left".</summary>
        private static string MenuLeftText(int minutes)
        {
            minutes = Math.Max(0, minutes);
            string time = minutes >= 60
                ? L10n.Format("PowerWayHours01", minutes / 60, (minutes % 60).ToString("00"))
                : L10n.Format("PowerWayMinutes0", minutes);
            return L10n.Format("PowerWayLeft0", time);
        }

        /// <summary>
        /// The way's value as the state has it: Dynamic's target ("60 fps"), Battery life's time left ("3 h 30 left");
        /// null while the state doesn't have it yet.
        /// </summary>
        private static string? MenuWayValue(JsonObject st, string way)
        {
            var dyn = Obj(st, "dyn");
            if (way == PowerWays.DynamicId) return Num(dyn, "fps") is double fps ? L10n.Format("PowerWayFps0", (int)fps) : null;
            if (way == PowerWays.BatteryId) return Num(dyn, "left") is double left ? MenuLeftText((int)Math.Round(left)) : null;
            return null;
        }

        /// <summary>The way and its value on one line ("Dynamic · 60 fps", "Battery · 3 h 30 left"), or its name alone while the value isn't known.</summary>
        private static string MenuWayLabel(JsonObject st, string way, string separator) =>
            MenuWayValue(st, way) is { } value ? MenuWayName(way, brief: way == PowerWays.BatteryId) + separator + value : MenuWayName(way);

        /// <summary>
        /// The line under a way on the Power tile, where the mode marks are in Manual: the limit in force as it moves
        /// ("now 11 W", state "applied"), or for Battery life a time that can't be reached even at the floor
        /// ("Can't last that long · holding 5 W"). Empty while there is no limit to name.
        /// </summary>
        private static string MenuWayLine(JsonObject st, string way)
        {
            int applied = (int)(Num(st, "applied") ?? 0);
            if (way == PowerWays.BatteryId && Bool(Obj(st, "dyn"), "short") == true)
                return L10n.Format("PowerWayCantLast0W", applied > 0 ? applied : (int)(Num(st, "minW") ?? PowerService.MinWatts));
            // The way runs but reads no frame from the game: say why the limit stands still.
            if (applied > 0 && Bool(Obj(st, "dyn"), "quiet") == true) return L10n.Format("PowerWayNoFrames0W", applied);
            // More watts don't bring the game to the target: the limit is held at the lowest that gives what it can do,
            // and the line names what the game gives there (a ten-second average).
            if (applied > 0 && way == PowerWays.DynamicId && Num(Obj(st, "dyn"), "reach") is double gives && Num(Obj(st, "dyn"), "fps") is double target)
                return L10n.Format("PowerWayCantReach0FpsGives1Holding2W", (int)target, (int)gives, applied);
            return applied > 0 ? L10n.Format("PowerWayNow0W", applied) : "";
        }

        /// <summary>
        /// X on the Power tile: the next way of control for the profile in use on this power source (Manual → Dynamic →
        /// Battery life → Manual: GameMenuState.MenuNextWay). Dynamic only with the frame counter set up, Battery life
        /// only on battery. Not while another app controls performance; with nothing to switch to (plugged in, no frame
        /// counter) a toast says what is missing.
        /// </summary>
        private void MenuCycleWay()
        {
            var st = _menuState;
            if (st == null) return;
            if (Bool(st, "scarlett") == false)
            {
                ShowToast(PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance2")));
                return;
            }
            string now = MenuWay(st), next = MenuNextWay(st);
            if (next == now)
            {
                ShowToast(L10n.Get("PowerWayNeedsFrameCounter"));
                return;
            }
            string scope = MenuScope(st), src = MenuSource(st);
            int frameLimit = MenuFrameLimit(st);
            Local(s2 =>
            {
                Sub(Sub(Sub(s2, "watts"), "way"), scope)[src] = next;
                s2["dyn"] = GuessDyn(s2, next, frameLimit);
            });
            if (CommandCenterBridge.Run(new JsonObject { ["t"] = "way", ["scope"] = scope, ["src"] = src, ["way"] = next }) is { } failed)
            {
                ShowToast(failed, NoticeKind.Error);
                RefreshMenuState(); // the tile goes back to what the service has
            }
            // The ways are experimental: said once per way each time Scarlett runs, when it is switched on.
            else if (next != PowerWays.ManualId && SaidExperimental.Add(next))
                ShowToast(string.Format(L10n.Get("PowerWayExperimental0"), MenuWayName(next)));
            UiSound.Play(ElementSoundKind.Invoke);
        }

        private static readonly HashSet<string> SaidExperimental = new();

        /// <summary>
        /// Left / Right on a held Power tile in a way: Dynamic's frame rate target (5 fps steps) or Battery life's time
        /// left (15 min steps), shown at once and sent to the service. Nothing at an end (the tile knocks).
        /// </summary>
        private void MenuStepWay(string way, int dir)
        {
            var st = _menuState;
            if (st == null) return;
            if (way == PowerWays.DynamicId && NextDynFps(st, dir) is int fps)
            {
                string scope = MenuScope(st), src = MenuSource(st);
                Local(s2 => Sub(s2, "dyn")["fps"] = fps);
                if (CommandCenterBridge.Run(new JsonObject { ["t"] = "dynFps", ["scope"] = scope, ["src"] = src, ["fps"] = fps }) is { } failed)
                    ShowToast(failed, NoticeKind.Error);
            }
            else if (way == PowerWays.BatteryId && NextBatteryLeft(st, dir) is int minutes)
            {
                Local(s2 => Sub(s2, "dyn")["left"] = minutes);
                if (CommandCenterBridge.Run(new JsonObject { ["t"] = "batteryLeft", ["min"] = minutes }) is { } failed)
                    ShowToast(failed, NoticeKind.Error);
            }
        }

        /// <summary>
        /// The Power tile's X hint in its head, in place of "Power" while the tile is the one lit: the X keycap and the
        /// way X switches to. With nothing to switch to it still says Dynamic, so the press leads to the toast that says
        /// what is missing. Drawn only when it changes.
        /// </summary>
        private static void DrawWayHint(JsonObject st, TextBlock name, ref string? shown)
        {
            string next = MenuNextWay(st);
            if (next == MenuWay(st)) next = PowerWays.DynamicId;
            if (next == shown) return;
            shown = next;
            name.Text = MenuWayName(next);
        }

        /// <summary>
        /// LT / RT: Silent → Performance → Turbo → Manual, applied right away and saved like the Performance tab does. From
        /// Windows (a setting saved before the menu left it out) either way goes to Silent, the nearest.
        /// </summary>
        private void StepPowerMode(int dir, bool sound = true)
        {
            var st = _menuState;
            if (st == null) return;
            if (Bool(st, "scarlett") == false)
            {
                ShowToast(PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance2")));
                return;
            }
            // At an end of the levels under Dynamic or Battery life the press still counts: the level itself, back in Manual.
            string mode = MenuMode(st);
            if ((NextQuickMode(mode, dir) ?? (MenuWay(st) != PowerWays.ManualId ? mode : null)) is not { } id) return;
            if (id == "manual") { int w = MenuWatts(st); MenuSetWatts(w > 0 ? w : 15, true); }
            else MenuSetWatts(ModeWatts(st, id), false);
            if (sound) UiSound.Play(ElementSoundKind.Focus);
        }

        private void ShowPowerHud()
        {
            var st = _menuState;
            if (st == null) return;
            bool game = Obj(st, "game") != null && MenuPresetOn(st);
            string where = game
                ? L10n.Format(MenuSource(st) == "plugged" ? "SavedFor0PluggedIn" : "SavedFor0OnBattery", _menuGame?.Name ?? L10n.Get("ThisGame"))
                : L10n.Get(MenuSource(st) == "plugged" ? "DefaultWhilePluggedIn" : "DefaultWhileOnBattery");
            if (_menuHud == null)
            {
                _menuHud = new Border
                {
                    CornerRadius = Shape.CornerXL, Padding = new Thickness(16, 10, 18, 10), Background = Paint(Palette.Alpha(Palette.SurfaceSunken, 0xEB)),
                    BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Hairline)), BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 84, 0, 0),
                    OpacityTransition = new ScalarTransition { Duration = Motion.Fast },
                };
            }
            _menuHud.Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 14,
                Children =
                {
                    new Border { Width = 8, Height = 8, CornerRadius = Shape.PillCorner(8), Background = Palette.AccentBrush, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = MenuModeLabel(st), FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.Bold, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = where, FontSize = TypeRamp.BodySmall, Foreground = Paint(Palette.TextTertiary), VerticalAlignment = VerticalAlignment.Center },
                },
            };
            if (!GameMenuOverlay.Children.Contains(_menuHud)) GameMenuOverlay.Children.Add(_menuHud);
            _menuHud.Opacity = 1;
            if (_menuHudTimer == null)
            {
                var hudTimer = _menuHudTimer = DispatcherQueue.CreateTimer();
                _host.Lifetime.Defer(hudTimer.Stop, "the menu HUD's timer");
            }
            _menuHudTimer.Stop();
            _menuHudTimer.Interval = TimeSpan.FromMilliseconds(1600);
            _menuHudTimer.IsRepeating = false;
            _menuHudTimer.Tick += HideHud;
            _menuHudTimer.Start();
            void HideHud(DispatcherQueueTimer t, object? _) { t.Tick -= HideHud; if (_menuHud != null) _menuHud.Opacity = 0; }
        }

        private static Border SmallGlyph(string key)
        {
            if (PadFace.PlayStation) key = PadFace.RemapText(key);
            return new Border
            {
                MinWidth = 28, Height = 20, CornerRadius = Shape.CornerSmall, BorderThickness = new Thickness(1.5), Padding = new Thickness(5, 0, 5, 0),
                BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Glyph)), VerticalAlignment = VerticalAlignment.Center,
                Child = PlayStationGlyphs.Face(key, 16) ?? PlayStationGlyphs.Symbol(key)
                    ?? new TextBlock { Text = key, FontSize = TypeRamp.Caption, FontWeight = TypeRamp.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
            };
        }

        // ── Building ────────────────────────────────────────────────────

        /// <summary>LB / RB beside the tabs: an outlined rounded box, as on Home.</summary>
        private static Border TabGlyph(string key)
        {
            if (PadFace.PlayStation) key = PadFace.RemapText(key);
            return new Border
            {
                MinWidth = 32, Height = 24, CornerRadius = Shape.CornerSmall, BorderThickness = new Thickness(1.5), Padding = new Thickness(6, 0, 6, 0),
                BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Glyph)), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = key, FontSize = TypeRamp.Caption, FontWeight = TypeRamp.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
            };
        }

        /// <summary>Hint glyphs in the footer: round for one letter, rounded box for longer labels, as on Home.</summary>
        private static Border HintGlyph(string key)
        {
            if (PadFace.PlayStation) key = PadFace.RemapText(key);
            bool round = key.Length == 1;
            return new Border
            {
                MinWidth = 26, Height = 26, CornerRadius = new CornerRadius(round ? Shape.Pill(26) : Shape.RadiusSmall), BorderThickness = new Thickness(1.5), Padding = round ? new Thickness(0) : new Thickness(6, 0, 6, 0),
                BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Glyph)),
                Child = PlayStationGlyphs.Face(key) ?? PlayStationGlyphs.Symbol(key)
                    ?? new TextBlock { Text = key, FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
            };
        }

        private static Border KeyGlyph(string key, Brush? fg = null, bool dark = false)
        {
            if (PadFace.PlayStation) key = PadFace.RemapText(key);
            // A face or a symbol is a circle: its mark is square, so it must not take the breathing room
            // a two-letter pill (LB, L1) does — with it, the mark's keycap comes out oblong.
            bool round = key.Length == 1;
            return new Border
            {
                MinWidth = 24, Height = 24, CornerRadius = Shape.PillCorner(24), BorderThickness = new Thickness(1.5), Padding = round ? new Thickness(0) : new Thickness(5, 0, 5, 0),
                BorderBrush = fg ?? Paint(Palette.TextTertiary),
                Child = PlayStationGlyphs.Face(key, dark: dark) ?? PlayStationGlyphs.Symbol(key)
                    ?? new TextBlock { Text = key, FontSize = TypeRamp.Caption, FontWeight = TypeRamp.Bold, Foreground = fg ?? Paint(Palette.TextTertiary), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
            };
        }

        private void BuildGameMenu(Border? previewHost = null, bool shown = false)
        {
            long build = FrameProbe.Stamp();
            if (previewHost == null) GameMenuOverlay.Children.Clear();
            _menuAsk = null; _menuAskEl = null;
            StopClip();
            _menuSheets.Clear();
            _menuHud = null;
            _menuTabMarks.Clear();
            _menuCloseHint = null;
            _menuCloseHintLabel = null;
            _menuPowerHint = null;
            _menuPauseIcon = null;
            _menuPauseLabel = null;
            _menuSidebar = null;
            _menuBackdrop = null;
            _menuRail = false;
            _menuPreview = previewHost != null;
            _menuGrabbed = null;
            _menuHintsNormal = _menuHintsGrab = null;
            _cardHintsNormal = _cardHintsBoard = _cardHintsEdit = _cardHintsPanel = null;
            _cardHintsHost = null;
            _menuLiveStatus = null;
            _menuHeading = null;
            _menuTopStatus = null;
            _tabIcons.Clear();
            _tabDotCanvas = null;
            _tabDotEdges = null;
            _tabDotIndex = -1;
            _menuStartedAt = _menuGame != null && !_tourMenuShowing ? GameSession.StartedAt(_menuGame) : null;

            // Rebuilt in place (another layout chosen from the menu), it shows at once: the old one is gone already.
            var visuals = new Grid { Opacity = shown ? 1 : 0, OpacityTransition = new ScalarTransition { Duration = MenuFade } };
            _menuVisuals = visuals;
            _menuBuilds++; // a card being built ahead gives way (Warm)
            if (_menuInQuickWindow && previewHost == null) BuildQuickSidebar(visuals);
            // Over Home the card's frame as last built (or built ahead) is put back when it would come out the same.
            else if (_menuHome && previewHost == null) { if (shown || !PutBackHomeCard(visuals)) BuildHomeCard(visuals); }
            else BuildFullScreenMenu(visuals, previewHost);

            if (previewHost == null) GameMenuOverlay.Children.Add(visuals);
            else
            {
                visuals.Width = 1140;
                visuals.Height = 640;
                previewHost.Child = new Viewbox { Child = visuals, StretchDirection = StretchDirection.DownOnly };
                visuals.Opacity = 1;
            }
            // The frame (tabs, foot, backdrop): the tab's rows have their own laps (menu:rows).
            FrameProbe.AddWorkSince("menu:build", build);
            FillMenuBody();
        }

        /// <summary>The full-screen menu's side margins (in the shell's units, after Interface size).</summary>
        private static double MenuPad => Metrics.GameMenu.Pad;
        /// <summary>The side rail's width (layout C).</summary>
        private static double RailWidth => Metrics.GameMenu.RailWidth;
        /// <summary>The top bar's height (layout A), the side rail's top line (C), and the hints along the foot (both).</summary>
        private static double TopBarHeight => Metrics.GameMenu.TopBarHeight;
        private static double RailTopLine => Metrics.GameMenu.RailTopLine;
        private static double FooterHeight => Metrics.GameMenu.FooterHeight;

        /// <summary>
        /// Over a game (and the tour's preview of that): full screen, over the game itself, darkened (in Scarlett's window,
        /// over a lightly blurred and darkened copy of it).
        /// The tabs are along a bar at the top (layout A, BuildTopBarFrame) or down a rail on the left (layout C,
        /// BuildSideRailFrame), as Settings → Appearance → Menu layout has it; the tabs' contents are the same in both.
        /// </summary>
        private void BuildFullScreenMenu(Grid visuals, Border? previewHost)
        {
            // The game behind the menu. In the menu's own window, nothing: the game shows through, under the darkening. In
            // Scarlett's window, the copy taken as the menu opened, blurred off the UI thread and faded in when it is
            // ready; without a copy, the clip recorder's last frame; without that either, the darkening alone. Rebuilt in
            // place, the blurred copy already made.
            var keep = _menuBackdropReuse;
            var backdrop = new Image { Stretch = Stretch.UniformToFill, Source = keep, Opacity = keep != null ? 1 : 0, OpacityTransition = new ScalarTransition { Duration = MenuFade } };
            _menuBackdrop = backdrop;
            visuals.Children.Add(backdrop);
            if (keep == null)
            {
                if (previewHost != null) _ = ShowPreviewBackdropAsync(backdrop);
                else if (_menuCapture is { } capture) _ = ShowBackdropAsync(backdrop, capture, MenuBlurRadius);
                else if (_menuSeeThrough) { } // the game itself shows through (a copy comes only if the menu moves to Scarlett's window)
                else if (_menuGame != null && ClipRecorder.LatestBlurred(PowerService.GameProcessIds(_menuGame), MenuRecordedBlurRadius) is { } recorded)
                    _ = ShowBackdropAsync(backdrop, new MenuBackdrop(ClipRecorder.Width, ClipRecorder.Height, recorded), 0);
            }
            visuals.Children.Add(new Border { Background = Paint(Palette.Alpha(Palette.Background, MenuGameDarken)) });
            visuals.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0),
                    GradientStops = { new GradientStop { Color = Palette.Alpha(Palette.Background, MenuTextShade), Offset = 0 }, new GradientStop { Color = Palette.Alpha(Palette.Background, MenuTextShade / 3), Offset = 0.45 }, new GradientStop { Color = Palette.Alpha(Palette.Background, 0), Offset = 0.75 } },
                },
            });
            visuals.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 1), EndPoint = new Windows.Foundation.Point(0, 0),
                    GradientStops = { new GradientStop { Color = Palette.Alpha(Palette.Background, MenuFooterShade), Offset = 0 }, new GradientStop { Color = Palette.Alpha(Palette.Background, 0), Offset = 0.35 } },
                },
            });

            _menuRail = ScarlettMenu.LayoutFor(SettingsStore.Data.GameMenuLayout) == MenuLayout.SideRail;
            _menuPauseIcon = new FontIcon { FontSize = TypeRamp.Label };
            _menuPauseLabel = new TextBlock { FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold };
            visuals.Children.Add(_menuRail ? BuildSideRailFrame(previewHost != null) : BuildTopBarFrame(previewHost != null));
            RefreshMenuPauseStatus();
        }

        /// <summary>
        /// Layout A, the top bar: the pause chip on the left; in the middle the tabs' icons between LB / RB, with the dot
        /// under the current one; battery and time on the right. The tab's contents below it, the button
        /// hints at the foot. The bar (gamemenu.tabs) and the page under it (gamemenu.page) are placed by the menu's
        /// layout (Scarlett Default's gamemenu.json: the bar along the top, the page in the rest).
        /// </summary>
        private FrameworkElement BuildTopBarFrame(bool preview)
        {
            // The bar, as tall as the top bar's token, so the layout's row fits it.
            var bar = new Grid { Height = TopBarHeight };

            // A dark band behind the bar, as the side rail has, so the tabs, the status and the time read over any game.
            bar.Children.Add(new Border { Background = Paint(MenuBand), BorderBrush = Paint(MenuEdge), BorderThickness = new Thickness(0, 0, 0, 1) });
            var top = new Grid { Padding = new Thickness(MenuPad, 0, MenuPad, 0) };
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.Children.Add(new Border
            {
                Height = 30, CornerRadius = Shape.CornerMedium, Padding = new Thickness(10, 0, 12, 0), Background = Paint(Palette.ShadeAt(Theming.Opacity.Pill)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
                    Children = { _menuPauseIcon!, _menuPauseLabel! },
                },
            });

            // LB, the tabs (icons, as on the card) and RB on one line, the dot on a line of its own under them.
            var strip = new Grid { VerticalAlignment = VerticalAlignment.Center, ColumnSpacing = 18, RowSpacing = 2 };
            for (int c = 0; c < 3; c++) strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            strip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            strip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            strip.Children.Add(TabGlyph("LB"));
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22 };
            foreach (var tab in StripTabs())
            {
                var icon = StripIcon(tab, TypeRamp.Title);
                icon.OpacityTransition = new ScalarTransition { Duration = TabFade };
                var t = new Border { Background = Paint(Palette.Clear), Padding = new Thickness(8, 6, 8, 4), Child = icon };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(t, StripName(tab));
                if (!preview) t.Tapped += (_, _) => SelectStripTab(tab);
                _menuTabMarks.Add(on => icon.Opacity = on ? 1 : 0.55);
                _tabIcons.Add(icon);
                tabs.Children.Add(t);
            }
            Grid.SetColumn(tabs, 1);
            strip.Children.Add(tabs);
            var rb = TabGlyph("RB");
            Grid.SetColumn(rb, 2);
            strip.Children.Add(rb);
            _tabDotCanvas = new Canvas { Height = TabDotSize };
            Grid.SetRow(_tabDotCanvas, 1);
            Grid.SetColumn(_tabDotCanvas, 1);
            strip.Children.Add(_tabDotCanvas);
            BuildTabDot(_tabDotCanvas, vertical: false, TabDotSize, TabDotSize);
            // Placed once the tabs have a size (and again if they are laid out anew), without the slide.
            tabs.SizeChanged += (_, _) => MoveTabDot(_model.TabIndex, animate: false);
            Grid.SetColumn(strip, 1);
            top.Children.Add(strip);

            _menuStatus = new TextBlock { FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.Medium, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_menuStatus, 2);
            top.Children.Add(_menuStatus);
            bar.Children.Add(top);

            // The page: the tab's contents, and the hints in a row of the footer's height at the foot.
            var page = new Grid();
            page.RowDefinitions.Add(new RowDefinition());
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterHeight) });
            _menuBody = new Grid();
            page.Children.Add(_menuBody);
            var hints = MenuHints();
            Grid.SetRow(hints, 1);
            page.Children.Add(hints);

            var layout = new Grid();
            _ui.MenuLayout.Draw(layout, new Dictionary<string, FrameworkElement> { [GameMenuLayout.Tabs] = bar, [GameMenuLayout.Page] = page });
            return layout;
        }

        /// <summary>
        /// Layout C, the side rail: down the left edge LB, the tabs (icon over name) with a bar beside the current one, RB,
        /// and battery and time at the foot. To its right a top line (the status, or on a settings tab its name), the tab's
        /// contents, and the button hints at the foot.
        /// </summary>
        private FrameworkElement BuildSideRailFrame(bool preview)
        {
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RailWidth) });
            layout.ColumnDefinitions.Add(new ColumnDefinition());

            var railGrid = new Grid { Padding = new Thickness(0, 24, 0, 20) };
            for (int r = 0; r < 3; r++) railGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            railGrid.RowDefinitions.Add(new RowDefinition());
            railGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var lb = TabGlyph("LB");
            lb.HorizontalAlignment = HorizontalAlignment.Center;
            lb.Margin = new Thickness(0, 0, 0, 12);
            railGrid.Children.Add(lb);
            var tabs = new StackPanel { Spacing = 2 };
            foreach (var tab in StripTabs())
            {
                var icon = StripIcon(tab, TypeRamp.TitleSmall);
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                // One line with "…"; the current tab's name scrolls when it doesn't fit the rail (longer translations).
                var label = new FitText
                {
                    Overflow = TextOverflow.Scroll, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = RailWidth - 10,
                    Block = { Text = StripName(tab), FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold, TextAlignment = TextAlignment.Center },
                };
                var content = new StackPanel { Spacing = 5, Children = { icon, label }, OpacityTransition = new ScalarTransition { Duration = TabFade } };
                var t = new Border { Background = Paint(Palette.Clear), Padding = new Thickness(4, 10, 4, 10), Child = content };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(t, StripName(tab));
                if (!preview) t.Tapped += (_, _) => SelectStripTab(tab);
                _menuTabMarks.Add(on =>
                {
                    content.Opacity = on ? 1 : 0.5;
                    label.Focused = on;
                });
                _tabIcons.Add(t);
                tabs.Children.Add(t);
            }
            // The bar runs down the rail's left edge, beside the current tab.
            _tabDotCanvas = new Canvas { Width = TabBarThickness, HorizontalAlignment = HorizontalAlignment.Left };
            var tabsHost = new Grid { Children = { tabs, _tabDotCanvas } };
            BuildTabDot(_tabDotCanvas, vertical: true, TabBarThickness, TabBarLength);
            tabs.SizeChanged += (_, _) => MoveTabDot(_model.TabIndex, animate: false);
            Grid.SetRow(tabsHost, 1);
            railGrid.Children.Add(tabsHost);
            var rb = TabGlyph("RB");
            rb.HorizontalAlignment = HorizontalAlignment.Center;
            rb.Margin = new Thickness(0, 12, 0, 0);
            Grid.SetRow(rb, 2);
            railGrid.Children.Add(rb);
            _menuStatus = new TextBlock { FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.Medium, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, LineHeight = 20 };
            Grid.SetRow(_menuStatus, 4);
            railGrid.Children.Add(_menuStatus);
            layout.Children.Add(new Border
            {
                Background = Paint(MenuBand), BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Fill)), BorderThickness = new Thickness(0, 0, 1, 0),
                Child = railGrid,
            });

            var main = new Grid();
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RailTopLine) });
            main.RowDefinitions.Add(new RowDefinition());
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterHeight) });
            Grid.SetColumn(main, 1);

            // The top line: the status on the Game tab (paused · playing for · FPS), a settings tab's name on the others.
            var topLine = new Grid { Padding = new Thickness(MenuPad, 0, MenuPad, 0) };
            _menuPauseLabel!.FontSize = TypeRamp.BodyLarge;
            _menuPauseLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            _menuPauseLabel.Foreground = Paint(Palette.TextBody);
            _menuPauseIcon!.Foreground = Paint(Palette.TextBody);
            _menuLiveStatus = _menuPauseLabel;
            // The label in a column of the line's width, so a long status ends in "…" there (a row of its own gave it
            // all the room it asked for, and it ran on past the line).
            var status = new Grid { ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Center };
            status.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            status.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(_menuPauseLabel, 1);
            status.Children.Add(_menuPauseIcon);
            status.Children.Add(_menuPauseLabel);
            _menuTopStatus = status;
            _menuHeading = new TextBlock { FontSize = TypeRamp.Title, FontWeight = TypeRamp.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
            topLine.Children.Add(status);
            topLine.Children.Add(_menuHeading);
            main.Children.Add(topLine);

            _menuBody = new Grid();
            Grid.SetRow(_menuBody, 1);
            main.Children.Add(_menuBody);

            var hints = MenuHints();
            Grid.SetRow(hints, 2);
            main.Children.Add(hints);
            layout.Children.Add(main);
            return layout;
        }

        /// <summary>The footer's button hints, bottom right; while a tile is held, how to adjust it and let go instead.</summary>
        private FrameworkElement MenuHints()
        {
            StackPanel Line(IEnumerable<(string Key, string Label)> prompts)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                foreach (var (k, l) in prompts)
                {
                    var hint = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { HintGlyph(k), new TextBlock { Text = l, FontSize = TypeRamp.Body, VerticalAlignment = VerticalAlignment.Center } } };
                    if (k == "Y") _menuCloseHint = hint;
                    if (k == "LT / RT") _menuPowerHint = hint;
                    line.Children.Add(hint);
                }
                return line;
            }
            var prompts = new List<(string, string)> { ("A", L10n.Get("Select")) };
            if (PowerService.Supported) prompts.Add(("LT / RT", L10n.Get("PowerMode")));
            prompts.Add(("Y", L10n.Get("CloseSuspendedGame")));
            prompts.Add(("B", L10n.Get("Resume")));
            _menuHintsNormal = Line(prompts);
            var grab = Line(new[] { ("‹ ›", L10n.Get("Adjust")), ("A", L10n.Get("Done")) });
            grab.Visibility = Visibility.Collapsed;
            _menuHintsGrab = grab;
            // On a dark pill of their own, so they read over the game.
            return new Border
            {
                Margin = new Thickness(0, 0, MenuPad - 14, 10), Padding = new Thickness(14, 0, 16, 0), Height = 40, CornerRadius = Shape.PillCorner(40),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Background = Paint(MenuSurface), BorderBrush = Paint(MenuEdge), BorderThickness = new Thickness(1),
                Child = new Grid { Children = { _menuHintsNormal, grab } },
            };
        }

        /// <summary>
        /// Choose the menu's layout over a game: saved, and the open menu is built again in it on the same tab, with the
        /// focus where it was (the Menu layout row).
        /// </summary>
        private void SetGameMenuLayout(MenuLayout layout)
        {
            SaveGameMenuLayout(layout);
            if (!OverGame || _tourMenuShowing || _menuSidebar != null || _menuRail == (layout == MenuLayout.SideRail)) return;
            int focus = _model.Cursor;
            _menuBackdropReuse = _menuBackdrop?.Source;
            try { BuildGameMenu(shown: true); }
            finally { _menuBackdropReuse = null; }
            if (focus != _model.Cursor && _model.Run(GameMenuViewModel.Select, focus)) UpdateMenuFocus();
            RefreshMenuState();
        }

        /// <summary>
        /// The pad's faces flipped while the menu was up (the shell refreshes its own keycaps on the
        /// same event): the menu's prompts draw the pad's faces too, so it builds itself again in
        /// place — the same tab, the focus where it was, the game's blurred copy kept — rather than
        /// leave the other pad's marks on its buttons.
        /// </summary>
        private void OnPadFaceChanged()
        {
            // The listener thread noticed the pad; the menu is drawn on the UI thread's.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_menuOpen || _tourMenuShowing || _menuResuming) return; // shut, the tour's read-only preview, or on the way back to the game
                _menuBackdropReuse = _menuBackdrop?.Source; // over a game: keep the copy already blurred
                try { BuildGameMenu(shown: true); }
                finally { _menuBackdropReuse = null; }
                if (_menuSidebar != null) _menuSidebar.Translation = System.Numerics.Vector3.Zero; // on screen already: it slides in as it did at open
                RefreshMenuState();
            });
        }

        /// <summary>Save the menu layout: Settings → Appearance → Menu layout, and the menu's own row.</summary>
        internal static void SaveGameMenuLayout(MenuLayout layout)
        {
            SettingsStore.Data.GameMenuLayout = ScarlettMenu.LayoutValue(layout);
            SettingsStore.Save();
        }

        /// <summary>The menu over a game has the side rail (Settings → Appearance → Menu layout).</summary>
        internal static bool GameMenuRailLayout => ScarlettMenu.LayoutFor(SettingsStore.Data.GameMenuLayout) == MenuLayout.SideRail;

        /// <summary>Blur a copy of the game off the UI thread, then fade it in behind the menu if the menu is still the same.</summary>
        private async Task ShowBackdropAsync(Image target, MenuBackdrop frame, int radius)
        {
            try
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                await Task.Run(() => frame.Blur(radius));
                if (!ReferenceEquals(target, _menuBackdrop)) return; // closed (or rebuilt) meanwhile
                var bitmap = new WriteableBitmap(frame.Width, frame.Height);
                using (var buffer = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bitmap.PixelBuffer))
                    buffer.Write(frame.Pixels, 0, frame.Pixels.Length);
                bitmap.Invalidate();
                target.Source = bitmap;
                target.Opacity = 1;
                DebugLogger.Log($"[GameMenu] backdrop {frame.Width}x{frame.Height}, blur {radius}, ready in {started.ElapsedMilliseconds} ms, {MenuElapsed}");
            }
            catch (Exception ex) { DebugLogger.Log("[GameMenu] backdrop failed: " + ex.Message); }
        }

        /// <summary>The tour's preview: the sample game art at the size a copy of a 1080p game would be, given the same blur.</summary>
        private async Task ShowPreviewBackdropAsync(Image target)
        {
            try
            {
                var file = await Windows.Storage.StorageFile.GetFileFromApplicationUriAsync(ShellPreview.SampleGameArt);
                using var stream = await file.OpenReadAsync();
                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                uint w = 960, h = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * 960.0 / Math.Max(1, decoder.PixelWidth)));
                var data = await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                    new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = w, ScaledHeight = h, InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant },
                    Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
                if (!ReferenceEquals(target, _menuBackdrop)) return;
                await ShowBackdropAsync(target, new MenuBackdrop((int)w, (int)h, data.DetachPixelData()), MenuBlurRadius);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[GameMenu] preview backdrop failed: " + ex.Message);
                if (ReferenceEquals(target, _menuBackdrop)) { target.Source = new BitmapImage(ShellPreview.SampleGameArt); target.Opacity = 1; }
            }
        }

        // ── Home: the sidebar ───────────────────────────────────────────

        /// <summary>About a third of the screen, within these (in the shell's units, after Interface size).</summary>
        private static double SidebarMinWidth => Metrics.GameMenu.SidebarMinWidth;
        private static double SidebarMaxWidth => Metrics.GameMenu.SidebarMaxWidth;
        /// <summary>The sidebar's inner margin; the list, the dialogs and the toast keep to it.</summary>
        private static double SidebarInset => Metrics.GameMenu.SidebarInset;
        /// <summary>How dark Home gets beside the card: light, so its art stays easy to see.</summary>
        private const byte SidebarHomeDim = 0x4D; // ≈ 30 %
        /// <summary>
        /// The card's panel (Quick access, beside a game or app and over Home): slightly see-through, so what is beside it
        /// still shows a little behind it, while its rows read as on a solid panel. Its dialogs and pickers keep their own
        /// opaque surfaces.
        /// </summary>
        private const byte SidebarQuickAlpha = 0xE6; // ≈ 90 %
        /// <summary>
        /// The card slides in from the left (and in its own window fades in) over this, a theme's Motion tokens: the quick
        /// one, so the card is there as soon as the press is (it took the normal one, 220 ms, before).
        /// </summary>
        private static TimeSpan SidebarSlide => Motion.Fast;
        /// <summary>The card leaves its own window quicker than it comes, so the game is back in view at once.</summary>
        private static TimeSpan SidebarLeave => Motion.Fast;
        private Border? _menuSidebar;
        private double _menuSidebarWidth = SidebarMinWidth;
        /// <summary>
        /// The card floats: set in from the screen's edges by this much all round, with rounded corners and a hairline
        /// edge, beside a game and over Home alike.
        /// </summary>
        private static double QuickCardMargin => Metrics.GameMenu.QuickCardMargin;
        /// <summary>Where the menu's panel starts from the left: the card's margin.</summary>
        private double SidebarLeft => _menuCard ? QuickCardMargin : 0;
        /// <summary>How far left the panel goes to be out of sight: its width and what it sits in from the edge.</summary>
        private double SidebarTravel => _menuSidebarWidth + SidebarLeft;
        /// <summary>
        /// The width of Quick access's window, in design units: the card and its margin on both sides; while Command
        /// Center's board is edited, the edit panel beside it too (as wide as the card, and a margin after it).
        /// </summary>
        private double QuickWindowWidth => _menuSidebarWidth + 2 * QuickCardMargin + (_boardPanel != null ? _menuSidebarWidth + QuickCardMargin : 0);

        /// <summary>A built-in tab's glyph, in the strip and on Settings' Arrange tabs page.</summary>
        internal static string MenuTabGlyph(MenuTab tab) => tab switch
        {
            MenuTab.Game => "\uE768",          // Play
            MenuTab.Achievements => "\uE734",  // FavoriteStar
            MenuTab.Performance => "\uEC4A",   // SpeedHigh
            MenuTab.System => "\uE7E8",        // PowerButton
            _ => "\uE7FC",                     // Game (a controller): the Controller tab
        };

        /// <summary>
        /// The menu over Home: Quick access's card (BuildSidebarFrame) in Scarlett's own window, Home lightly dimmed behind
        /// it and around it. A tap on Home closes it. About a third of the window wide, set in by the card's margin.
        /// </summary>
        private void BuildHomeSidebar(Grid visuals)
        {
            // The same rule as beside a game (no width yet: the design width's third).
            _menuSidebarWidth = QuickMenu.SidebarWidth(Root.ActualWidth, SidebarMinWidth, SidebarMaxWidth);

            visuals.Children.Add(HomeDim());
            BuildSidebarFrame(visuals);
        }

        /// <summary>The dim part over Home under the card: Home stays easy to see, and a tap on it closes the menu.</summary>
        private FrameworkElement HomeDim()
        {
            var dim = new Border { Background = Paint(Palette.ShadeAt(SidebarHomeDim)) };
            dim.Tapped += (_, e) => { e.Handled = true; CloseHomeMenu(); };
            return dim;
        }

        /// <summary>
        /// The card itself, Quick access, beside a game or app (in its own window) or over Home (in Scarlett's): the tab
        /// strip, the tab's rows (<see cref="_menuBody"/>), and along the foot the clock and battery beside the hints, on a
        /// slightly see-through panel <see cref="_menuSidebarWidth"/> wide, set in from the edges with rounded corners and
        /// an edge all round. In its own window the Full menu row (<see cref="_quickFullMenuHost"/>) sits above the foot.
        /// It starts away to the left and slides in once shown (SidebarIn): over Home as the menu fades in over it; in its
        /// own window fading in too, since nothing else of the menu does there. Both move by the same Motion tokens
        /// (SidebarSlide, SidebarLeave), so a theme changes both.
        /// </summary>
        private void BuildSidebarFrame(Grid visuals)
        {
            bool window = _menuInQuickWindow;
            // The card's inside, set in from its edges; where the tab strip, the page, the Full menu row and the foot go
            // in it is the card's layout (Scarlett Default's quickaccess.json: one under the other).
            var layout = new Grid { Padding = new Thickness(SidebarInset, 22, SidebarInset, 18) };

            var strip = SidebarTabStrip();
            _menuBody = new Grid();

            // The Full menu row in its own window (FillMenuRows puts it in, when it is offered); over Home its place stays
            // empty. Then the foot: the hints. No battery or time in the card: beside a game the status strip at the
            // screen's top right shows them (ShowQuickStatus), over Home its top bar does.
            var fullMenu = new Grid();
            if (window) _quickFullMenuHost = fullMenu;
            _menuStatus = null;
            var foot = QuickSidebarFoot(new TextBlock { Visibility = Visibility.Collapsed }, SidebarHints());
            _ui.CardLayout.Draw(layout, new Dictionary<string, FrameworkElement>
            {
                [QuickAccessLayout.Tabs] = strip, [QuickAccessLayout.Page] = _menuBody, [QuickAccessLayout.FullMenu] = fullMenu, [QuickAccessLayout.Foot] = foot,
            });

            _menuSidebar = new Border
            {
                Width = _menuSidebarWidth, HorizontalAlignment = HorizontalAlignment.Left,
                Background = Paint(Palette.Alpha(Palette.Surface, SidebarQuickAlpha)), BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Subtle)),
                BorderThickness = new Thickness(1), Margin = new Thickness(QuickCardMargin), CornerRadius = Shape.CornerXXL,
                Child = layout,
            };
            SidebarAway(_menuSidebar, SidebarTravel, fade: window);
            SidebarMotion(_menuSidebar, SidebarSlide, fade: window);
            visuals.Children.Add(_menuSidebar);
        }

        /// <summary>
        /// How a sidebar panel moves to where <see cref="SidebarAway"/> or <see cref="SidebarIn"/> puts it: slid over
        /// <paramref name="duration"/> and, with <paramref name="fade"/>, faded too.
        /// </summary>
        private static void SidebarMotion(UIElement panel, TimeSpan duration, bool fade)
        {
            panel.TranslationTransition = new Vector3Transition { Duration = duration };
            if (fade) panel.OpacityTransition = new ScalarTransition { Duration = duration };
        }

        /// <summary>
        /// A sidebar panel away to the left by its own <paramref name="width"/> (and, with <paramref name="fade"/>,
        /// transparent): where it waits before it comes in, and where it goes as it leaves.
        /// </summary>
        private static void SidebarAway(UIElement panel, double width, bool fade)
        {
            panel.Translation = new System.Numerics.Vector3(-(float)width, 0, 0);
            if (fade) panel.Opacity = 0;
        }

        /// <summary>A sidebar panel in its place, fully shown.</summary>
        private static void SidebarIn(UIElement panel)
        {
            panel.Translation = System.Numerics.Vector3.Zero;
            panel.Opacity = 1;
        }

        /// <summary>
        /// The sidebar's tab strip part: LB, the tabs' icons as the model lists them, with a dot under the current one
        /// (MoveTabDot), and RB. A tap on an icon shows its tab.
        /// </summary>
        private FrameworkElement SidebarTabStrip()
        {
            // The layout sets it apart from the page (quickaccess.json).
            var strip = new Grid();
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            strip.ColumnDefinitions.Add(new ColumnDefinition());
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            strip.Children.Add(TabGlyph("LB"));
            // Icons only; a dot under the current one (MoveTabDot) shows where you are.
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 26, HorizontalAlignment = HorizontalAlignment.Center };
            _tabIcons.Clear();
            _tabDotIndex = -1;
            foreach (var tab in StripTabs())
            {
                var icon = StripIcon(tab, TypeRamp.TitleSmall);
                var t = new Border { Background = Paint(Palette.Clear), Padding = new Thickness(8, 6, 8, 6), Child = icon };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(t, StripName(tab, card: true));
                t.Tapped += (_, _) => SelectStripTab(tab);
                icon.OpacityTransition = new ScalarTransition { Duration = TabFade };
                _menuTabMarks.Add(on => icon.Opacity = on ? 1 : 0.55);
                _tabIcons.Add(t);
                row.Children.Add(t);
            }
            _tabDotCanvas = new Canvas { Height = TabDotSize, Margin = new Thickness(0, 4, 0, 0) };
            BuildTabDot(_tabDotCanvas, vertical: false, TabDotSize, TabDotSize);
            var icons = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            icons.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            icons.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            icons.Children.Add(row);
            Grid.SetRow(_tabDotCanvas, 1);
            icons.Children.Add(_tabDotCanvas);
            // Placed once the icons have a size (and again if they are laid out anew), without the slide.
            icons.SizeChanged += (_, _) => MoveTabDot(_model.TabIndex, animate: false);
            // More tabs than fit: the icons (and the dot, which moves with them) show through a window of a few at a time,
            // with a chevron on each side that has more (TabWindow).
            FrameworkElement middle = row.Children.Count > TabWindow.Shown
                ? TabWindow.Build(row, icons, () => { if (_model.Run(GameMenuViewModel.PreviousTab)) ShowMenuTab(); },
                    () => { if (_model.Run(GameMenuViewModel.NextTab)) ShowMenuTab(); })
                : icons;
            Grid.SetColumn(middle, 1);
            strip.Children.Add(middle);
            var rb = TabGlyph("RB");
            Grid.SetColumn(rb, 2);
            strip.Children.Add(rb);
            return strip;
        }

        /// <summary>
        /// The sidebar's button hints: A Select, B Close; on Command Center Menu Edit among them; while its board is edited,
        /// A Move, Y Size, X Remove, Menu or B Done in their place, or A Add, Menu or B Done with the cursor in the panel
        /// beside it (ShowCardHints).
        /// </summary>
        private FrameworkElement SidebarHints()
        {
            _cardHintsNormal = CardHintsLine(new[] { ("A", MenuText("Select")), ("B", MenuText("Close")) });
            _cardHintsBoard = CardHintsLine(BoardHints(), TapStartBoardEdit);
            _cardHintsBoard.Visibility = Visibility.Collapsed;
            // The edit hints (the board's and the panel's) are made the first time the board is edited (ShowCardHints):
            // most openings never show them.
            _cardHintsEdit = _cardHintsPanel = null;
            // The foot sets its margin and alignment (QuickSidebarFoot).
            _cardHintsHost = new Grid { Children = { _cardHintsNormal, _cardHintsBoard } };
            return _cardHintsHost;
        }

        /// <summary>
        /// A line of the card's hints: each button's glyph and what it does, side by side, at the foot's right.
        /// <paramref name="menu"/>: what a tap on the Menu button's hint does, as Menu itself does there (Command Center's edit).
        /// </summary>
        private StackPanel CardHintsLine(IEnumerable<(string Key, string Label)> prompts, Action? menu = null)
        {
            var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var (k, l) in prompts)
            {
                // "≡/B": either button does it, their glyphs side by side.
                var hint = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                foreach (var key in k.Split('/')) hint.Children.Add(PadPanel.Glyph(key));
                hint.Children.Add(new TextBlock { Text = l, FontSize = TypeRamp.BodySmall, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center });
                if (menu != null && k.StartsWith('≡'))
                {
                    hint.Background = Paint(Palette.Clear); // the whole hint takes the tap, not only its glyph and text
                    hint.Tapped += (_, e) => { e.Handled = true; menu(); };
                }
                hints.Children.Add(hint);
            }
            return hints;
        }

        // The tab indicator: a dot under the current tab's icon (the sidebar and the top bar), or a bar beside the current
        // tab at the side rail's edge. On a tab change its leading edge sets off first and the trailing edge follows a
        // moment later, so it draws out into a short line on the way and closes back up. Both edges are compositor
        // animations (and the indicator a composition shape, so its ends stay round): they run at the display's rate
        // whatever the UI thread is doing, such as building the next tab's rows.
        private const float TabDotSize = 6;
        private const float TabBarThickness = 3, TabBarLength = 26;                     // the side rail's bar
        // Quick, so LB and RB feel as quick as the press: the next tab's rows are there within the quick fade.
        private static TimeSpan TabDotLead => Motion.Scaled(180);                       // the leading edge's move
        private static TimeSpan TabDotTrailDelay => Motion.Scaled(40);
        private static TimeSpan TabDotTrail => Motion.Scaled(210);                      // the trailing edge's move
        private static TimeSpan TabFade => Motion.Fast;                                 // icons dimming, rows fading in
        private const float TabRowsSlide = 14;                                          // how far the next tab's rows slide in
        private readonly List<FrameworkElement> _tabIcons = new();
        private Canvas? _tabDotCanvas;
        private Microsoft.UI.Composition.CompositionPropertySet? _tabDotEdges;
        private int _tabDotIndex = -1;
        private float _tabDotCenter;
        private bool _tabDotVertical;     // the indicator moves up and down (the side rail)
        private float _tabDotLength = TabDotSize; // its length along the way it moves, at rest

        /// <summary>
        /// The indicator: a rounded rectangle <paramref name="thickness"/> across, whose two ends along the way it moves
        /// (L, R: left and right, or top and bottom when <paramref name="vertical"/>) are two animatable numbers. At rest
        /// it is <paramref name="length"/> long.
        /// </summary>
        private void BuildTabDot(Canvas host, bool vertical, float thickness, float length)
        {
            var compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(host).Compositor;
            var shape = compositor.CreateRoundedRectangleGeometry();
            shape.CornerRadius = new System.Numerics.Vector2((float)Shape.Pill(thickness));
            var sprite = compositor.CreateSpriteShape(shape);
            sprite.FillBrush = compositor.CreateColorBrush(Palette.Text);
            var visual = compositor.CreateShapeVisual();
            visual.RelativeSizeAdjustment = System.Numerics.Vector2.One;
            visual.Shapes.Add(sprite);
            _tabDotVertical = vertical;
            _tabDotLength = length;
            _tabDotEdges = compositor.CreatePropertySet();
            // Far out of sight until the tabs have a size and MoveTabDot places it.
            _tabDotEdges.InsertScalar("L", -10000);
            _tabDotEdges.InsertScalar("R", -10000 + length);
            var offset = compositor.CreateExpressionAnimation(vertical ? "Vector2(0, e.L)" : "Vector2(e.L, 0)");
            offset.SetReferenceParameter("e", _tabDotEdges);
            shape.StartAnimation("Offset", offset);
            var size = compositor.CreateExpressionAnimation(vertical ? "Vector2(t, Max(e.R - e.L, n))" : "Vector2(Max(e.R - e.L, n), t)");
            size.SetReferenceParameter("e", _tabDotEdges);
            size.SetScalarParameter("t", thickness);
            size.SetScalarParameter("n", length);
            shape.StartAnimation("Size", size);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(host, visual);
            _tabDotIndex = -1;
        }

        /// <summary>Put the indicator by the tab: straight there, or drawn out into a line on the way.</summary>
        private void MoveTabDot(int index, bool animate)
        {
            if (_tabDotCanvas == null || _tabDotEdges is not { } edges) return;
            if (index < 0 || index >= _tabIcons.Count || _tabIcons[index].ActualWidth <= 0) return;
            var icon = _tabIcons[index];
            // The card's strip with more tabs than it shows: its window moves to keep this one in view first.
            if ((icon.Parent as FrameworkElement)?.Tag is TabWindow window) window.Show(index, animate);
            Windows.Foundation.Point mid;
            try { mid = icon.TransformToVisual(_tabDotCanvas).TransformPoint(new Windows.Foundation.Point(icon.ActualWidth / 2, icon.ActualHeight / 2)); }
            catch (ArgumentException) { return; } // not in the same tree (yet)
            float center = (float)(_tabDotVertical ? mid.Y : mid.X);
            float left = center - _tabDotLength / 2, right = center + _tabDotLength / 2;
            bool slide = animate && _tabDotIndex >= 0 && _tabDotIndex != index;
            _tabDotIndex = index;
            // A move under way stops where it is (StopAnimation keeps the current value) and the next starts from there.
            edges.StopAnimation("L");
            edges.StopAnimation("R");
            if (!slide)
            {
                edges.InsertScalar("L", left);
                edges.InsertScalar("R", right);
                _tabDotCenter = center;
                return;
            }
            bool toRight = center > _tabDotCenter; // or down, on the rail
            _tabDotCenter = center;
            var compositor = edges.Compositor;
            var lead = compositor.CreateScalarKeyFrameAnimation();
            lead.InsertKeyFrame(1, toRight ? right : left, compositor.CreateCubicBezierEasingFunction(new(0.3f, 0f), new(0.1f, 1f)));
            lead.Duration = TabDotLead;
            var trail = compositor.CreateScalarKeyFrameAnimation();
            trail.InsertKeyFrame(1, toRight ? left : right, compositor.CreateCubicBezierEasingFunction(new(0.45f, 0f), new(0.15f, 1f)));
            trail.Duration = TabDotTrail;
            trail.DelayTime = TabDotTrailDelay;
            edges.StartAnimation(toRight ? "R" : "L", lead);
            edges.StartAnimation(toRight ? "L" : "R", trail);
        }

        /// <summary>
        /// The dark layer under a dialog or dropdown: the whole screen over a game; on the card (beside a game or app, and
        /// over Home), only the card, with its corners, and while Command Center's board is edited the panel beside it too
        /// (a layer of its own over it, with its corners: the dialog still sits on the card).
        /// </summary>
        private Grid MenuScrim()
        {
            if (_menuSidebar == null) return new Grid { Background = Paint(Palette.ShadeAt(Theming.Opacity.Scrim)) };
            var scrim = new Grid
            {
                Background = Paint(Palette.ShadeAt(Theming.Opacity.Scrim)), Width = _menuSidebarWidth, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = _menuSidebar.Margin, CornerRadius = _menuSidebar.CornerRadius,
            };
            if (_boardPanel is not { } panel) return scrim;
            // Both cards' layers in one, laid from the card's edge as the card's alone is, so a dialog placed in it
            // (PlaceOverMenu) lands where it does without the panel.
            var card = new Border
            {
                Background = scrim.Background, Width = _menuSidebarWidth, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = _menuSidebar.CornerRadius,
            };
            var beside = new Border
            {
                Background = scrim.Background, Width = panel.Width, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = panel.CornerRadius,
                Margin = new Thickness(panel.Margin.Left - _menuSidebar.Margin.Left, 0, 0, 0),
            };
            return new Grid
            {
                Width = panel.Margin.Left - _menuSidebar.Margin.Left + panel.Width, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = _menuSidebar.Margin, Children = { card, beside },
            };
        }

        /// <summary>Dialogs and dropdowns over the menu: centred over a game; on the card, inside it.</summary>
        private void PlaceOverMenu(FrameworkElement box, double width)
        {
            if (_menuSidebar != null)
            {
                box.Width = _menuSidebarWidth - 2 * SidebarInset;
                box.HorizontalAlignment = HorizontalAlignment.Left;
                box.Margin = new Thickness(SidebarInset, 0, 0, 0); // from the scrim's edge, which is the panel's
            }
            else
            {
                box.Width = width;
                box.HorizontalAlignment = HorizontalAlignment.Center;
            }
        }

        private int _menuBodyBuild;

        private void FillMenuBody() => FillMenuBody(switching: false);

        /// <summary>
        /// The current tab's rows. On a tab change the indicator and the tabs start moving first; the rows are built once
        /// that frame has gone out, then fade and slide in from the side the indicator went (from below or above on the
        /// side rail), so the switch doesn't stall.
        /// </summary>
        private void FillMenuBody(bool switching)
        {
            if (_menuBody == null) return;
            for (int i = 0; i < _menuTabMarks.Count; i++)
                _menuTabMarks[i](_model.IsShowing(i));
            if (_menuPowerHint != null) _menuPowerHint.Visibility = _model.TriggersStepPower ? Visibility.Visible : Visibility.Collapsed;
            // The side rail's top line: the status on the Game tab, the tab's name on the others.
            if (_menuHeading != null && _menuTopStatus != null)
            {
                bool game = _model.Tab == MenuTab.Game;
                _menuHeading.Text = CurrentTabName();
                _menuHeading.Visibility = game ? Visibility.Collapsed : Visibility.Visible;
                _menuTopStatus.Visibility = game ? Visibility.Visible : Visibility.Collapsed;
            }
            float from = _tabDotCenter;
            MoveTabDot(_model.TabIndex, animate: true);
            int build = ++_menuBodyBuild;
            if (switching && _tabDotCanvas != null)
            {
                ClearMenuItems(); // nothing to press until the next rows are there
                _menuGrabbed = null;
                float dir = _tabDotCenter >= from ? 1 : -1;
                var start = _tabDotVertical ? new System.Numerics.Vector3(0, dir * TabRowsSlide, 0) : new System.Numerics.Vector3(dir * TabRowsSlide, 0, 0);
                long pressed = System.Diagnostics.Stopwatch.GetTimestamp();
                // At normal priority: at low, beside a game that keeps every core busy, the rows waited behind everything
                // else Scarlett had queued. The indicator's move is on the compositor and goes on regardless.
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
                {
                    if (build != _menuBodyBuild || !_menuOpen || _menuBody == null) return;
                    long rowsAt = FrameProbe.Stamp();
                    double queued = System.Diagnostics.Stopwatch.GetElapsedTime(pressed).TotalMilliseconds;
                    FillMenuRows();
                    FrameProbe.AddWorkSince("menu:tab-rows", rowsAt);
                    double built = System.Diagnostics.Stopwatch.GetElapsedTime(pressed).TotalMilliseconds;
                    if (_menuBody.Children.Count == 0) return;
                    var rows = _menuBody.Children[0];
                    rows.Opacity = 0;
                    rows.Translation = start;
                    rows.OpacityTransition = new ScalarTransition { Duration = TabFade };
                    rows.TranslationTransition = new Vector3Transition { Duration = TabFade };
                    // Only once the rows have been drawn at their start (one frame out), or the change would skip the fade.
                    int frames = 0;
                    void Reveal(object? sender, object e)
                    {
                        if (++frames < 2) return;
                        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Reveal;
                        rows.Opacity = 1;
                        rows.Translation = System.Numerics.Vector3.Zero;
                        DebugLogger.Log($"[GameMenu] tab {_model.Tab}: rows built +{built:0} ms (queued {queued:0}), fading in +{System.Diagnostics.Stopwatch.GetElapsedTime(pressed).TotalMilliseconds:0} ms");
                    }
                    Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Reveal;
                });
                return;
            }
            FillMenuRows();
        }

        private void FillMenuRows()
        {
            if (_menuBody == null) return;
            long rows = FrameProbe.Stamp();
            FollowPluginTab();
            // The board edited and no longer being edited (Done, another tab): saved once, now.
            if (!_model.Editing) SaveCommandCenterBoard();
            // The edit panel beside the card goes once the edit is over or another tab shows (BuildQuickPerformanceTab
            // builds it again while it goes on).
            if (!(_model.Editing && CardTilesShown)) CloseBoardPanel();
            _menuBody.Children.Clear();
            ClearMenuItems();
            _menuGrabbed = null;
            _menuList = null;
            _menuBoard = null;
            _menuReadouts.Clear();
            _menuDetailPanel = null;
            _menuDetailContent = null;
            _menuDetailTitle = _menuDetailText = _menuDetailExtra = null;
            _menuDetailShown = null;
            _menuTileIds = null;
            _menuTileDevice = null;
            _menuPresetSwitchShown = false;
            if (_menuSidebar != null) _menuCloseHint = _menuCloseHintLabel = null; // the sidebar's is on its Game tab (the full menu's in its footer)
            if (!_menuRail) _menuLiveStatus = null; // the top bar's is in the Game tab's hero
            // The performance overlay would sit on the menu's top bar; it stays only where its own settings are. Over
            // Home it is left alone: the menu isn't over a game there. Beside the quick menu it stays up, moved clear of it.
            if (!_menuHome && !_menuInQuickWindow) OverlayService.HideForMenu(_menuOpen && _model.Tab != MenuTab.Performance);
            if (_model.Tab == MenuTab.Game && _menuCard) BuildQuickGameTab();
            else if (_model.Tab == MenuTab.Game) BuildMenuGameTab();
            else if (_model.Tab == MenuTab.Achievements && _menuCard) BuildQuickAchievementsTab();
            else if (_model.Tab == MenuTab.Achievements) BuildFullAchievementsTab();
            else if (CardTilesShown) BuildQuickPerformanceTab();
            else BuildMenuSettings(_model.Tab);
            if (_menuInQuickWindow) AddQuickFullMenuRow();
            rows = MenuLap("menu:rows", rows);
            _model.ItemsBuilt(_menuItems.Count);
            UpdateMenuFocus();
            ApplyMenuState();
            FrameProbe.AddWorkSince("menu:rows-state", rows);
            if (_model.Tab == MenuTab.Plugin) RefreshPluginValues();
        }

        /// <summary>An item whose action is a model action (<see cref="Press"/>), which asks the theme preview's gate itself.</summary>
        private static MenuItem ByPress(MenuItem item)
        {
            item.AsksItself = true;
            return item;
        }

        /// <summary>
        /// The items let go, their words back to one line first: a lit row kept for later (the Game tab's reused parts,
        /// the card kept warm) or left in a hidden window would otherwise go on scrolling.
        /// </summary>
        private void ClearMenuItems()
        {
            foreach (var item in _menuItems) item.Unfocus();
            _menuItems.Clear();
        }

        private MenuItem AddItem(Border el, int row, int col, Action? activate = null, Action<int>? adjust = null, Action<JsonObject>? update = null)
        {
            el.BorderThickness = Shape.FocusRingThicknessLarge;
            el.BorderBrush = _menuNoEdge; // the shared clear edge UpdateMenuFocus gives it anyway, not a new brush per item
            var item = new MenuItem { El = el, Row = row, Col = col };
            _menuItems.Add(item);
            if (_tourMenuShowing) return item;
            item.Activate = activate;
            item.Adjust = adjust;
            item.Update = update;
            el.Tapped += (_, _) =>
            {
                int index = _menuItems.IndexOf(item);
                if (index < 0) return;
                bool letGo = _menuGrabbed == item;
                if (_menuGrabbed != null) SetMenuGrab(null); // a tap elsewhere lets a held tile go
                _model.Run(GameMenuViewModel.Select, index);
                UpdateMenuFocus();
                if (!letGo) ActivateMenuItem(item);
            };
            return item;
        }

        // Game tab: the hero, the actions and the quick tiles beside them, and Switch to along the bottom. The same in
        // both layouts, but for the hero: on the side rail it has the game's art, and its status is in the rail's top line.
        private void BuildMenuGameTab()
        {
            var g = _menuGame!;
            var others = _tourMenuShowing
                ? new List<SuspendedGame> { new() { Key = "tour:fablewood", Name = "Fablewood", At = DateTime.Now.AddMinutes(-14) } }
                : _model.SwitchTargets(g.Key);
            bool shelf = others.Count > 0;
            bool rail = _menuRail;

            // Hero, actions and tiles near the top, Switch to along the bottom, open space between them. The page scrolls
            // only where the screen is too short for all of it (large interface sizes); otherwise it fills the screen.
            // Its first column stops growing on wide screens (the shelf's doesn't), so the tiles don't spread out.
            var page = new Grid { Padding = rail ? new Thickness(MenuPad, 2, MenuPad, 10) : new Thickness(MenuPad + 16, 12, MenuPad, 10), RowSpacing = 12 };
            page.RowDefinitions.Add(new RowDefinition());
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = rail ? 1300 : 1420 });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.001, GridUnitType.Star) });
            var scroller = new ScrollViewer
            {
                Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            scroller.SizeChanged += (_, e) => page.MinHeight = e.NewSize.Height;

            var main = new Grid { ColumnSpacing = rail ? 32 : 40, RowSpacing = rail ? 20 : 18, VerticalAlignment = VerticalAlignment.Top };
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.Children.Add(main);

            // Hero, like Home's: source chip and title; on the top bar the status line under them (the side rail has it
            // in its top line), on the side rail the game's art beside them.
            var chip = new Border
            {
                CornerRadius = Shape.CornerSmall, Padding = new Thickness(9, 3, 9, 4), Background = Paint(Palette.ShadeAt(Theming.Opacity.Pill)), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = L10n.SourceLabel(g), FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold },
            };
            var title = new TextBlock
            {
                Text = g.Name, FontSize = rail ? TypeRamp.Display : TypeRamp.Spotlight, FontWeight = TypeRamp.DisplayWeight,
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Left,
            };
            FrameworkElement hero;
            if (rail)
            {
                var words = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { chip, title } };
                var row = new Grid { ColumnSpacing = 18 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(MenuGameThumb(g));
                Grid.SetColumn(words, 1);
                row.Children.Add(words);
                hero = row;
            }
            else
            {
                // Paused · playing for · FPS: live (not focusable), ApplyMenuState keeps it current.
                var statusText = new TextBlock { FontSize = TypeRamp.BodyLarge, Foreground = Paint(Palette.TextBody), Text = MenuStatusLine() };
                _menuLiveStatus = statusText;
                hero = new StackPanel { Spacing = 8, Children = { chip, title, statusText } };
            }
            Grid.SetColumnSpan(hero, 2);
            main.Children.Add(hero);

            // Actions: Resume across the top (the focus starts there), then Home, Suspend and Close game as three tiles,
            // the same family as the quick tiles beside them.
            var actions = new Grid { RowSpacing = QuickTileGap, ColumnSpacing = QuickTileGap, VerticalAlignment = VerticalAlignment.Top };
            for (int c = 0; c < 3; c++) actions.ColumnDefinitions.Add(new ColumnDefinition());
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var dark = Paint(Palette.TextOnAccent);
            var resume = new Border
            {
                Height = ResumeHeight, CornerRadius = Shape.CornerXL, Padding = new Thickness(20, 0, 20, 0), Background = Palette.AccentBrush,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        // A PlayStation pad's cross comes as a picture: the black one where this button's ink is dark.
                        KeyGlyph("A", dark, dark: Palette.TextOnAccent.R + Palette.TextOnAccent.G + Palette.TextOnAccent.B < 384),
                        new TextBlock { Text = L10n.Get("Resume"), FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, Foreground = dark, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            Grid.SetColumnSpan(resume, 3);
            actions.Children.Add(resume);
            ByPress(AddItem(resume, 0, 0, () => _model.Run(GameMenuViewModel.Resume)));
            // The buttons after Resume, as the model lists them (GameMenuEntries.Actions).
            var defs = _model.Actions.Where(id => id != GameMenuViewModel.Resume)
                .Select(id => (GameActionLook(id).Glyph, GameActionLook(id).Label, Act: (Action)(() => _model.Run(id)))).ToArray();
            for (int i = 0; i < defs.Length; i++)
            {
                var d = defs[i];
                // One line with "…"; on the lit tile a name that doesn't fit scrolls (the tile can't grow).
                var label = new FitText
                {
                    Overflow = TextOverflow.Scroll, HorizontalAlignment = HorizontalAlignment.Center,
                    Block = { Text = d.Label, FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.SemiBold, TextAlignment = TextAlignment.Center },
                };
                var tile = new Border
                {
                    Height = ActionTileHeight, CornerRadius = Shape.CornerXL, Padding = new Thickness(10, 8, 10, 8), Background = TileFill,
                    Child = new StackPanel
                    {
                        Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = d.Glyph, FontSize = TypeRamp.TitleLarge, HorizontalAlignment = HorizontalAlignment.Center },
                            label,
                        },
                    },
                };
                Grid.SetRow(tile, 1);
                Grid.SetColumn(tile, i);
                actions.Children.Add(tile);
                ByPress(AddItem(tile, 1, i, d.Act)).Fit(label).Idle = Paint(MenuTileEdge);
            }
            Grid.SetRow(actions, 1);
            main.Children.Add(actions);

            BuildQuickTiles(main);

            // Bottom: "Switch to" — suspended games (their last frame) and Home
            if (shelf)
            {
                var head = new Grid();
                head.Children.Add(new TextBlock { Text = L10n.Get("SwitchToHeading"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing, Foreground = Paint(MenuMuted) });
                long held = _tourMenuShowing ? 3L << 30 : QuickResume.Games.Sum(x => x.CommitBytes);
                head.Children.Add(new TextBlock
                {
                    Text = L10n.Format("Text000GBHeldBySuspendedGames", held / 1073741824.0),
                    FontSize = TypeRamp.BodySmall, Foreground = Paint(MenuMuted), HorizontalAlignment = HorizontalAlignment.Right,
                });
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, Padding = new Thickness(14, 12, 14, 12) };
                int col = 0;
                foreach (var other in others)
                {
                    var game = LibraryService.Games.FirstOrDefault(x => x.Key == other.Key);
                    var key = other.Key;
                    // The clip (first frame frozen, plays when highlighted); without one, the game's art.
                    string? art = game?.LocalLandscape ?? game?.LocalHero ?? game?.LocalCover;
                    var card = SwitchCard(art, other.Name, L10n.Format("Suspended0Ago", Duration(DateTime.Now - other.At)), null, out var words);
                    if (art == null && game != null) _ = FillCardArtAsync(card, game);
                    if (SettingsStore.Data.ClipsInMenu && other.Clip != null)
                    {
                        if (ClipSheet.Ready(other.Clip) is { } sheet) UseSheet(card, sheet);
                        else
                        {
                            var pending = card;
                            _ = ClipSheet.LoadAsync(other.Clip).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                            {
                                if (t.Result is { } loaded && _menuOpen && pending.Parent != null) { UseSheet(pending, loaded); UpdateClip(); }
                            }), TaskScheduler.Default);
                        }
                    }
                    row.Children.Add(card);
                    var item = AddItem(card, 3, col++, () => _model.Run(GameMenuViewModel.SwitchTo, key)).Fit(words);
                    item.Suspended = other;
                    item.Close = () => AskKillSuspended(other);
                }
                var home = SwitchCard(null, L10n.Get("Home"), L10n.Format("Suspends0", g.Name), "", out var homeWords);
                row.Children.Add(home);
                AddItem(home, 3, col, () =>
                {
                    var error = SuspendMenuGame(g);
                    if (error != null) { ShowToast(L10n.Format("CantSuspend0", error), NoticeKind.Error); return; }
                    ReturnHomeFromGameMenu();
                }).Fit(homeWords);
                var shelfPanel = new StackPanel { Spacing = 10, Children = { head, new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
                Grid.SetRow(shelfPanel, 1);
                Grid.SetColumnSpan(shelfPanel, 2);
                page.Children.Add(shelfPanel);
            }
            _menuBody!.Children.Add(scroller);
        }

        /// <summary>The side rail's hero: the game's cover (or other art) as a small square, or a plain tile without any.</summary>
        private Border MenuGameThumb(Game g)
        {
            Brush? art = _tourMenuShowing
                ? new ImageBrush { ImageSource = new BitmapImage(ShellPreview.SampleGameArt), Stretch = Stretch.UniformToFill }
                : ClipSheet.ArtBrush(g.LocalCover ?? g.LocalLandscape ?? g.LocalHero);
            var thumb = new Border
            {
                Width = 80, Height = 80, CornerRadius = Shape.CornerXL, VerticalAlignment = VerticalAlignment.Center,
                Background = art ?? Paint(Palette.Surface), BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Fill)), BorderThickness = new Thickness(1),
            };
            if (art == null) thumb.Child = new FontIcon { Glyph = "", FontSize = TypeRamp.Headline, Foreground = Paint(MenuFaint), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            return thumb;
        }

        /// <summary>The brightness tile is there when the device has a built-in screen whose brightness the state reports (or no state yet).</summary>
        private static bool BrightnessTile(JsonObject? st) => !DeviceProfile.IsLivingRoom && (st == null || MenuBrightness(st) != null);

        // The Game tab's sizes: Resume, the three action tiles under it, and the quick tiles beside them, two rows as tall
        // as the actions.
        private static double ResumeHeight => Metrics.GameMenu.ResumeHeight;
        private static double ActionTileHeight => Metrics.GameMenu.ActionTileHeight;
        private static double QuickTileGap => Metrics.GameMenu.QuickTileGap;
        private static double QuickTileHeight => (ResumeHeight + ActionTileHeight) / 2;
        private const int QuickTileColumns = 4;
        /// <summary>The tiles' fill: the Game tab's quick tiles and action tiles (MenuSurface).</summary>
        private static SolidColorBrush TileFill => Paint(MenuSurface);
        /// <summary>A quick tile's padding inside its edge.</summary>
        private static Thickness QuickTilePadding => new(14, 7, 14, 9);

        /// <summary>The parts of a tile that change: its value, the line beside its name, its bar, the ‹ › shown while held.</summary>
        private sealed class MenuTileView
        {
            public Border El = null!;
            public TextBlock Value = null!, Sub = null!;
            public Border? Fill;
            public UIElement Less = null!, More = null!;
            public bool Holdable;    // keeps room for ‹ › while held
            /// <summary>A Normal tile's note under its value (none on the other tiles).</summary>
            public TextBlock? Note;
            /// <summary>Its name: two lines on a Normal tile (one while the note shows, to fit), scrolling on the lit tile.</summary>
            public FitText? Name;

            public void ShowNote(string? text)
            {
                if (Note == null) return;
                Note.Text = text ?? "";
                Note.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
                if (Name != null) Name.RestingLines = text != null ? 1 : 2;
            }
            /// <summary>A Wide slider tile's track, and the thumb that slides along it (none on the other tiles).</summary>
            public FrameworkElement? Track;
            public Border? Knob;
            private double _fraction;

            public void SetFraction(double? f)
            {
                _fraction = Math.Clamp(f ?? 0, 0, 1);
                if (Fill != null) Fill.Scale = new System.Numerics.Vector3((float)_fraction, 1, 1);
                PlaceKnob();
            }

            /// <summary>The thumb where the value is along the track (again when the track's width changes).</summary>
            public void PlaceKnob()
            {
                if (Knob == null || Track == null) return;
                Knob.Translation = new System.Numerics.Vector3((float)(_fraction * Math.Max(0, Track.ActualWidth - Knob.Width)), 0, 0);
            }

            public void Held(bool on)
            {
                Less.Visibility = More.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                Fit();
            }

            /// <summary>The value trims with an ellipsis inside the tile, and makes room for ‹ › while the tile is held.</summary>
            public void Fit()
            {
                if (El.ActualWidth <= 0) return;
                bool held = Less.Visibility == Visibility.Visible;
                Value.MaxWidth = Math.Max(30, El.ActualWidth - El.Padding.Left - El.Padding.Right - 6 - (held ? 2 * (12 + 8) : 0));
            }
        }

        /// <summary>
        /// A tile, as the Game tab's quick tiles draw it: its name small at the top (with an
        /// icon before it, and a short line such as "17 W" at its end), its value large under it, and a thin bar under
        /// that for a value with a range. ‹ › show beside the value while A holds the tile. With <paramref name="note"/>,
        /// a small line in the bar's place for a note under the value, hidden until there is one (MenuTileView.ShowNote).
        /// </summary>
        private MenuTileView NewMenuTile(string label, string? headGlyph = null, bool bar = false, bool note = false)
        {
            var view = new MenuTileView();
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (headGlyph != null)
                head.Children.Add(new FontIcon { Glyph = headGlyph, FontSize = TypeRamp.BodyLarge, Foreground = Paint(MenuMuted), VerticalAlignment = VerticalAlignment.Center });
            // Two lines with "…"; on the lit tile one line that scrolls when it doesn't fit (the tile can't grow).
            var name = new FitText
            {
                Overflow = TextOverflow.Scroll, RestingLines = 2, VerticalAlignment = VerticalAlignment.Center,
                Block = { Text = label, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Foreground = Paint(Palette.TextSecondary) },
            };
            Grid.SetColumn(name, 1);
            head.Children.Add(name);
            view.Name = name;
            view.Sub = new TextBlock { FontSize = TypeRamp.BodySmall, Foreground = Paint(MenuMuted), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(view.Sub, 2);
            head.Children.Add(view.Sub);

            view.Value = new TextBlock { FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            view.Less = TileChevron("‹");
            view.More = TileChevron("›");
            var valueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            valueRow.Children.Add(view.Less);
            valueRow.Children.Add(view.Value);
            valueRow.Children.Add(view.More);

            var content = new Grid { RowSpacing = 4 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(head);
            Grid.SetRow(valueRow, 2);
            content.Children.Add(valueRow);
            if (note && !bar)
            {
                view.Note = new TextBlock
                {
                    FontSize = TypeRamp.Caption, Foreground = Paint(MenuMuted), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
                    Visibility = Visibility.Collapsed,
                };
                Grid.SetRow(view.Note, 3);
                content.Children.Add(view.Note);
            }
            if (bar)
            {
                // It grows on the compositor.
                view.Fill = new Border
                {
                    CornerRadius = Shape.PillCorner(4), Background = Paint(Palette.OverlayLight),
                    Scale = new System.Numerics.Vector3(0, 1, 1), ScaleTransition = new Vector3Transition { Duration = Motion.Fast },
                };
                var track = new Grid { Height = 4, Children = { new Border { CornerRadius = Shape.PillCorner(4), Background = Paint(Palette.LightAt(Theming.Opacity.Strong)) }, view.Fill } };
                Grid.SetRow(track, 3);
                content.Children.Add(track);
            }
            view.El = new Border { CornerRadius = Shape.CornerXL, Padding = QuickTilePadding, Background = TileFill, Child = content };
            view.El.SizeChanged += (_, _) => view.Fit();
            return view;
        }

        /// <summary>
        /// The Game tab's quick tiles beside the actions, four across: Power first and twice as wide, then Brightness and
        /// Volume, which adjust while A holds them (Left / Right; A or B let go), and Overlay, RSR, FSR 4.1 and AFMF, which change
        /// on A. They send what the settings rows send. Each is left out where the device doesn't have it.
        /// </summary>
        private void BuildQuickTiles(Grid main)
        {
            var tiles = BuildQuickTileGrid(QuickTileColumns, GameMenuViewModel.OverGameContext);
            Grid.SetRow(tiles, 1);
            Grid.SetColumn(tiles, 1);
            main.Children.Add(tiles);
        }

        /// <summary>
        /// The full menu's Game tab quick tiles in a grid <paramref name="columns"/> across, the Power tile two columns
        /// wide (<paramref name="context"/> over a game). Which tiles, and in what order, is the model's; each is drawn by
        /// its ID (QuickTileSpecFor, AddQuickTile, PowerTile). The tile grid part. The card's Command Center tab is a
        /// board of the same tiles (BuildCommandCenterBoard).
        /// </summary>
        private Grid BuildQuickTileGrid(int columns, string context)
        {
            var device = MenuTileDevice(_menuState);
            var ids = _model.PickTiles(device, context);
            _menuTileIds = ids;
            _menuTileDevice = device;
            _menuTileContext = context;

            int cells = ids.Count + (ids.Contains("power") ? 1 : 0);
            var tiles = new Grid { RowSpacing = QuickTileGap, ColumnSpacing = QuickTileGap, VerticalAlignment = VerticalAlignment.Top };
            for (int c = 0; c < columns; c++) tiles.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < (cells + columns - 1) / columns; r++) tiles.RowDefinitions.Add(new RowDefinition { Height = new GridLength(QuickTileHeight) });
            int cell = 0;
            void Place(FrameworkElement el, int span)
            {
                span = Math.Min(span, columns);
                if (cell % columns + span > columns) cell += columns - cell % columns;
                Grid.SetRow(el, cell / columns);
                Grid.SetColumn(el, cell % columns);
                Grid.SetColumnSpan(el, span);
                tiles.Children.Add(el);
                cell += span;
            }

            foreach (var id in ids)
            {
                if (id == GameMenuViewModel.PowerTile) PowerTile(Place, span: 2);
                else if (QuickTileSpecFor(id) is { } spec) AddQuickTile(spec, wide: false, Place);
            }
            return tiles;
        }

        /// <summary>The display's refresh rates in a list over the menu (the Screen card's Refresh rate row, as a tile's A).</summary>
        private void MenuPickRefreshRate()
        {
            var st = _menuState; if (st == null) return;
            var rates = (Obj(st, "disp")?["rates"] as JsonArray)?.Select(x => x?.GetValue<int>() ?? 0).Where(x => x > 0).ToList() ?? new();
            int cur = (int)(Num(Obj(st, "disp"), "hz") ?? 0);
            OpenPicker(L10n.Get("RefreshRate"), rates.Select(r => ($"{r} Hz", r == cur, (Action)(() => ChangeMenuDisplay(0, 0, r)))).ToList());
        }

        /// <summary>
        /// The power mode's tile, <paramref name="span"/> tiles wide (two on the full menu's Game tab; one, Normal, on the
        /// card's board): "Power" between the LT and RT glyphs (they change it from anywhere in the menu), the mode and its
        /// watts large, and a mark for each mode (Silent, Performance, Turbo, Manual) with the one in use lit. A holds it:
        /// Left / Right then step it as LT / RT do. X switches the way of control (MenuCycleWay); in Dynamic or Battery
        /// life the large line is the way and its target or time left, Left / Right step those, and a line saying the
        /// limit in force takes the marks' row. The card's Wide Power tile has the watts as a slider under the mode
        /// (PowerSliderTile).
        /// </summary>
        private MenuItem PowerTile(Action<FrameworkElement, int> place, int span)
        {
            var head = PowerTileHead();
            var view = new MenuTileView { Sub = new TextBlock(), Holdable = true };
            view.Value = new TextBlock { FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            view.Less = TileChevron("‹");
            view.More = TileChevron("›");
            var valueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { view.Less, view.Value, view.More } };
            var marks = PowerModeMarks(out var light);
            var wayLine = PowerWayLine();

            var content = new Grid { RowSpacing = 4 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(head.Head);
            Grid.SetRow(valueRow, 2);
            content.Children.Add(valueRow);
            Grid.SetRow(marks, 3);
            content.Children.Add(marks);
            Grid.SetRow(wayLine, 3);
            content.Children.Add(wayLine);
            view.El = new Border { CornerRadius = Shape.CornerXL, Padding = new Thickness(12, 7, 12, 9), Background = TileFill, Child = content };
            view.El.SizeChanged += (_, _) => view.Fit();
            place(view.El, span);

            Action<int> step = dir =>
            {
                if (_menuState is not { } s0) return;
                var before = MenuModeLabel(s0);
                string way = MenuWay(s0);
                if (way == PowerWays.ManualId) StepPowerMode(dir, sound: false);
                else MenuStepWay(way, dir);
                if (_menuState is { } s1 && before == MenuModeLabel(s1)) SliderMotion.Bump(view.Value, dir);
            };
            MenuItem? item = null;
            var wayHint = WayHint(() => item, head);
            var showWay = PowerWayShown(marks, wayLine);
            item = AddItem(view.El, 1, 0, null, step, st =>
            {
                view.Value.Text = MenuModeLabel(st);
                string way = MenuWay(st);
                showWay(way);
                if (way == PowerWays.ManualId) light(Bool(st, "scarlett") == false ? null : MenuMode(st));
                else wayLine.Text = MenuWayLine(st, way);
                wayHint(st);
            });
            item.Tile = true;
            item.Grab = true;
            item.Grabbed = view.Held;
            item.Idle = Paint(MenuTileEdge);
            AddWayControl(item, head);
            if (_tourMenuShowing)
            {
                view.Value.Text = L10n.Get("Performance17W");
                light("perf");
            }
            return item;
        }

        /// <summary>The Power tile's head: the grid, its "Power" label, and the X hint shown in the label's place while the tile is lit.</summary>
        private sealed record PowerHead(Grid Head, TextBlock Label, FrameworkElement Hint, TextBlock HintName);

        /// <summary>
        /// The Power tile's head part: "Power" between the LT and RT glyphs, and in its place while the tile is the one lit
        /// (MenuItem.Hint / Unlit) the X keycap and the way X switches to.
        /// </summary>
        private static PowerHead PowerTileHead()
        {
            var head = new Grid { ColumnSpacing = 6 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lt = SmallGlyph("LT");
            lt.HorizontalAlignment = HorizontalAlignment.Left;
            var rt = SmallGlyph("RT");
            rt.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(rt, 2);
            head.Children.Add(lt);
            var label = new TextBlock
            {
                Text = L10n.Get("Power"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Foreground = Paint(Palette.TextSecondary),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(label, 1);
            head.Children.Add(label);
            var hintName = new TextBlock
            {
                FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Foreground = Paint(Palette.TextSecondary),
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center,
            };
            var hint = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed, Children = { SmallGlyph("X"), hintName },
            };
            Grid.SetColumn(hint, 1);
            head.Children.Add(hint);
            head.Children.Add(rt);
            return new PowerHead(head, label, hint, hintName);
        }

        /// <summary>
        /// The line under the way on the Power tile, in the mode marks' row (PowerWayLine's text: "now 11 W"), hidden in
        /// Manual. It takes no room of its own: the marks' row is only as tall as a mark and the tile has none to spare
        /// (a line with a height of its own was cut off at the tile's bottom), so the margins take its whole height back
        /// and it is drawn centred on the marks' line, a little into the row gap above and the tile's padding below.
        /// </summary>
        private static TextBlock PowerWayLine() => new()
        {
            FontSize = TypeRamp.BodySmall, Foreground = Paint(Palette.TextSecondary), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -TypeRamp.BodySmall / 2, 0, -TypeRamp.BodySmall / 2),
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, TextLineBounds = TextLineBounds.Tight, Visibility = Visibility.Collapsed,
        };

        /// <summary>
        /// Shows the mode marks in Manual and the way's line in Dynamic or Battery life, touching them only when the way
        /// changes, so a refresh in Manual does nothing more here. Under a way the marks are see-through, not collapsed:
        /// they keep their row, so the tile is laid out exactly as in Manual.
        /// </summary>
        private static Action<string> PowerWayShown(FrameworkElement marks, FrameworkElement wayLine)
        {
            bool manualShown = true;
            return way =>
            {
                bool manual = way == PowerWays.ManualId;
                if (manual == manualShown) return;
                manualShown = manual;
                marks.Opacity = manual ? 1 : 0;
                wayLine.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
            };
        }

        /// <summary>X on a Power tile (either size) switches the way of control, held back by a theme preview like other Quick access changes. Not in the tour.</summary>
        private void AddWayControl(MenuItem item, PowerHead head)
        {
            if (_tourMenuShowing) return;
            item.X = MenuCycleWay;
            item.XGate = PreviewGate.QuickAccessChange;
            item.Hint = head.Hint;
            item.Unlit = head.Label;
        }

        /// <summary>
        /// The Power tile's X hint from the state: the way X switches to (DrawWayHint). While another app controls
        /// performance there is no hint: the label stays (X only says so in a toast).
        /// </summary>
        private Action<JsonObject> WayHint(Func<MenuItem?> item, PowerHead head)
        {
            bool offered = true;
            string? shown = null;
            return st =>
            {
                if (item() is not { } it || _tourMenuShowing || _model.Editing) return;
                bool ours = Bool(st, "scarlett") != false;
                if (ours != offered)
                {
                    offered = ours;
                    it.Hint = ours ? head.Hint : null;
                    it.Unlit = ours ? head.Label : null;
                    bool lit = ours && _model.Cursor >= 0 && _model.Cursor < _menuItems.Count && _menuItems[_model.Cursor] == it;
                    head.Hint.Visibility = lit ? Visibility.Visible : Visibility.Collapsed;
                    head.Label.Visibility = lit ? Visibility.Collapsed : Visibility.Visible;
                }
                if (ours) DrawWayHint(st, head.HintName, ref shown);
            };
        }

        /// <summary>The Power tile's mode marks part: one per mode LT / RT step through; <paramref name="light"/> lights the one in use (null: none).</summary>
        private static StackPanel PowerModeMarks(out Action<string?> light)
        {
            var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            var markEls = new List<Border>();
            foreach (var mode in MenuModeChoices)
            {
                var mark = new Border { Width = 22, Height = 4, CornerRadius = Shape.PillCorner(4), Background = Paint(Palette.LightAt(Theming.Opacity.Stronger)) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mark, L10n.Get(mode.Key));
                markEls.Add(mark);
                marks.Children.Add(mark);
            }
            light = mode =>
            {
                for (int i = 0; i < MenuModeChoices.Length; i++)
                    markEls[i].Background = MenuModeChoices[i].Id == mode ? Palette.AccentBrush : Paint(Palette.LightAt(Theming.Opacity.Stronger));
            };
            return marks;
        }

        /// <summary>A ‹ or › beside a held tile's value, shown only while A holds it.</summary>
        private static TextBlock TileChevron(string c) => new()
        {
            Text = c, FontSize = TypeRamp.Title, FontWeight = TypeRamp.Bold, Foreground = Palette.AccentBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -3, 0, 0), Visibility = Visibility.Collapsed,
        };

        /// <summary>Games with no artwork of their own on disk (added by hand, Xbox…) get Scarlett's copy, unless a clip is showing.</summary>
        private async Task FillCardArtAsync(Border card, Game game)
        {
            try
            {
                var path = await ArtworkService.GetAsync(game, ArtKind.Landscape) ?? await ArtworkService.GetAsync(game, ArtKind.Hero);
                if (path == null || _menuSheets.ContainsKey(card)) return;
                if (ClipSheet.ArtBrush(path) is { } brush) card.Background = brush;
            }
            catch (Exception ex) { DebugLogger.Log("[GameMenu] card artwork failed: " + ex.Message); }
        }

        /// <summary>
        /// A "Switch to" card: the game's last frame (or art), its name and when it was suspended. <paramref name="words"/>:
        /// the name and the line, one line each with "…", scrolling on the lit card (for its item's Fit).
        /// </summary>
        private Border SwitchCard(string? image, string name, string sub, string? glyph, out FitText[] words)
        {
            // The picture is the card's background brush, so it follows the rounded corners.
            Brush back = Paint(Palette.Surface);
            if (image != null)
            {
                back = ClipSheet.ArtBrush(image) ?? back;
            }
            var inner = new Grid();
            if (glyph != null) inner.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.Headline, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 26) });
            var title = new FitText { Overflow = TextOverflow.Scroll, Block = { Text = name, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.Bold } };
            var line = new FitText { Overflow = TextOverflow.Scroll, Block = { Text = sub, FontSize = TypeRamp.Label, Foreground = Paint(Palette.LightAt(Theming.Opacity.Glyph)) } };
            // The name and line under it on a dark band across the card's foot, so they read on any picture.
            inner.Children.Add(new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(0, 0, Shape.RadiusMedium, Shape.RadiusMedium), Padding = new Thickness(12, 6, 12, 8),
                Background = Paint(MenuSurface),
                Child = new StackPanel { Spacing = 1, Children = { title, line } },
            });
            words = new[] { title, line };
            var card = new Border { Width = 236, Height = 133, CornerRadius = Shape.CornerXL, Background = back, Child = inner, Tag = "grow" };
            card.CenterPoint = new System.Numerics.Vector3(118, 66.5f, 0);
            card.ScaleTransition = new Vector3Transition { Duration = Motion.Fast };
            return card;
        }

        private static string Duration(TimeSpan t) => t.TotalHours >= 1
            ? L10n.Format("DurationHoursMinutes", (int)t.TotalHours, t.Minutes)
            : L10n.Format("DurationMinutes", Math.Max(1, t.Minutes));

        /// <summary>The settings list in the sidebar: its width inside the margins (and its 1 px edge).</summary>
        private double MenuListWidth => _menuSidebarWidth - 2 * SidebarInset - 1;

        // The settings tabs full screen: cards in up to three columns, paging sideways when they don't all fit.
        private static double BoardMinColumn => Metrics.GameMenu.BoardMinColumn;
        private static double BoardMaxColumn => Metrics.GameMenu.BoardMaxColumn;
        private static double BoardColumnGap => Metrics.GameMenu.BoardColumnGap;
        private static double BoardCardGap => Metrics.GameMenu.BoardCardGap;
        private static double CardPadX => Metrics.GameMenu.CardPadX;
        private static double CardPadY => Metrics.GameMenu.CardPadY;
        private static double SettingsDetailHeight => Metrics.GameMenu.SettingsDetailHeight;     // the description along the foot: a title line and two lines, on its panel
        private static double SettingsTopPad => Metrics.GameMenu.SettingsTopPad;
        /// <summary>A control's own fill inside its card (rows, the segments' bar, the action tiles).</summary>
        private static SolidColorBrush ControlFill => Paint(MenuControl);
        private static TimeSpan ControlMotion => Motion.Fast;

        /// <summary>
        /// A switch, as the settings rows full screen and the Game preset switch above Command Center's board draw it: green
        /// (the accent) with a dark knob when on, grey when off; the knob slides across. <paramref name="set"/> draws it on or off.
        /// </summary>
        private static Border NewMenuSwitch(out Action<bool> set)
        {
            var knob = new Border
            {
                Width = 20, Height = 20, CornerRadius = Shape.PillCorner(20), HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0), Background = Paint(Palette.Selection),
                TranslationTransition = new Vector3Transition { Duration = ControlMotion }, BackgroundTransition = new BrushTransition { Duration = ControlMotion },
            };
            var track = new Border
            {
                Width = 46, Height = 26, CornerRadius = Shape.PillCorner(26), Background = Paint(Palette.LightAt(Theming.Opacity.FocusDim)),
                BackgroundTransition = new BrushTransition { Duration = ControlMotion }, Child = new Grid { Children = { knob } },
            };
            bool? shown = null;
            set = now =>
            {
                if (shown == now) return;
                shown = now;
                track.Background = now ? Palette.AccentBrush : Paint(Palette.LightAt(Theming.Opacity.FocusDim));
                knob.Background = now ? Paint(Palette.TextOnLight) : Paint(Palette.Selection);
                knob.Translation = new System.Numerics.Vector3(now ? 20 : 0, 0, 0);
            };
            return track;
        }

        /// <summary>The kind of control a settings row is, full screen (on the card every row is a list row).</summary>
        private enum RowKind
        {
            /// <summary>On / off: a switch at the row's end; A flips it (the row's adjust).</summary>
            Switch,
            /// <summary>A range, or values stepped through: A takes hold, Left / Right change it, A or B let go. A track under it when it has a fraction.</summary>
            Slider,
            /// <summary>"value ▾" at the row's end; A opens the list.</summary>
            Dropdown,
            /// <summary>An action: icon, name (and a short state under it), A at the end.</summary>
            Button,
            /// <summary>A live figure: a big number with a caption, not focusable.</summary>
            Readout,
        }

        /// <summary>The settings board's left padding: in from the side rail, or under the top bar's edge.</summary>
        private double BoardPadLeft => _menuRail ? MenuPad : MenuPad + 16;

        /// <summary>How the settings board is laid out on this screen: its columns, their width, and the height they have.</summary>
        private (int Columns, double Width, double Room) MenuBoardShape()
        {
            // The tour's preview is drawn at a fixed size and scaled down (BuildGameMenu).
            double width = _menuPreview ? 1140 : GameMenuOverlay.ActualWidth > 0 ? GameMenuOverlay.ActualWidth : InterfaceScale.DesignWidth;
            double height = _menuPreview ? 640 : GameMenuOverlay.ActualHeight > 0 ? GameMenuOverlay.ActualHeight : InterfaceScale.DesignHeight;
            double across = width - (_menuRail ? RailWidth : 0) - BoardPadLeft - MenuPad;
            double room = height - (_menuRail ? RailTopLine : TopBarHeight) - FooterHeight - SettingsDetailHeight - SettingsTopPad - 8;
            int columns = ScarlettMenu.BoardColumns(across, BoardMinColumn, BoardColumnGap);
            return (columns, Math.Floor(ScarlettMenu.BoardColumnWidth(across, columns, BoardColumnGap, BoardMaxColumn)), Math.Floor(room));
        }

        /// <summary>The window changed size (a display mode, Interface size): the sidebar's list follows; the cards are laid out again.</summary>
        private void FitMenuList()
        {
            if (_menuSidebar != null)
            {
                if (_menuList != null) _menuList.Width = MenuListWidth;
                PlaceBoardPanel(); // the edit panel beside the card, while its board is edited
                return;
            }
            if (_menuBoard == null || _menuBoardShape == MenuBoardShape()) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_menuOpen && _menuBoard != null && _menuGrabbed == null && _menuBoardShape != MenuBoardShape()) FillMenuRows();
            });
        }

        // Settings tabs. On the card: one list with section headings; Up / Down move, Left / Right change the
        // value, A changes it too or runs the action; dense, with no descriptions. Full screen: each section a card in up
        // to three columns (the board pages sideways when they don't fit), with its own kinds of controls: switches,
        // choice buttons side by side, sliders held with A, dropdowns, action buttons and tiles, and live figures. The
        // focused control's description shows along the foot. (The card's Command Center tab is its board of tiles
        // instead: BuildQuickPerformanceTab.)
        private void BuildMenuSettings(MenuTab tab)
        {
            bool narrow = _menuSidebar != null;
            double listWidth = narrow ? MenuListWidth : 0;
            var cols = new StackPanel
            {
                Spacing = 5, Width = listWidth, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 6, 0, 24),
            };
            if (narrow) _menuList = cols;
            var shape = narrow ? default : MenuBoardShape();
            double cardWidth = shape.Width;
            double inner = cardWidth - 2 * CardPadX;   // a control's width inside its card
            var cards = new List<(FrameworkElement Card, double Estimate)>();
            double estimate = 0;                       // the card being filled, should measuring it give nothing
            int row = 0;
            double labelSize = TypeRamp.BodyLarge;
            var rowPadding = new Thickness(14, 10, 14, 10);
            const double knobSize = 16;
            var muted = narrow ? Paint(Palette.TextDim) : Paint(MenuFaint);
            // The sidebar's slider track: the row's width less its padding, the focus border (3 px each side) and the − / +
            // either side of the track.
            double trackWidth = Math.Max(120, listWidth - rowPadding.Left - rowPadding.Right - 6 - 2 * (12 + 10));
            void AddCard(string title, Action<StackPanel> fill)
            {
                var body = new StackPanel { Spacing = narrow ? 5 : 8 };
                estimate = 0;
                fill(body);
                if (body.Children.Count == 0) return;
                if (narrow)
                {
                    cols.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = TypeRamp.Label, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing,
                        TextWrapping = TextWrapping.WrapWholeWords,
                        Foreground = muted, Margin = new Thickness(6, cols.Children.Count == 0 ? 0 : 16, 0, 4) });
                    cols.Children.Add(body);
                    return;
                }
                var card = new Border
                {
                    Width = cardWidth, CornerRadius = Shape.CornerXL, Padding = new Thickness(CardPadX, CardPadY - 2, CardPadX, CardPadY),
                    Background = Paint(MenuSurface), BorderBrush = Paint(MenuEdge), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top,
                    Child = new StackPanel
                    {
                        Spacing = 10,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = title.ToUpperInvariant(), FontSize = TypeRamp.Label, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing, Foreground = muted,
                                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 0, 0, 0),
                            },
                            body,
                        },
                    },
                };
                cards.Add((card, estimate + 8 * (body.Children.Count - 1) + 26 + 2 * CardPadY));
            }
            // A row. In the sidebar: label on the left; on the right the value with ‹ › (Left / Right change it), a slider
            // bar (fraction), or a ▾ for a dropdown / A for an action. Full screen: the control <paramref name="kind"/>
            // names (BoardRow). Its description (and a live line such as the power draw, <paramref name="extra"/>)
            // shows along the foot while it has the focus; <paramref name="icon"/> marks an action, <paramref name="on"/>
            // says where a switch is.
            Border Row(StackPanel host, RowKind kind, string label, Func<JsonObject, string> value, Action? activate, Action<int>? adjust,
                       string? detail = null, Func<JsonObject, bool>? enabled = null, Func<JsonObject, double?>? fraction = null,
                       Func<string?>? extra = null, string? icon = null, Func<JsonObject, bool>? on = null)
            {
                MenuItem rowItem;
                Border el;
                if (!narrow)
                {
                    if (kind == RowKind.Readout) return Readout(host, label, value, hideEmpty: false);
                    return BoardRow(host, kind, label, value, activate, adjust, detail, enabled, fraction, extra, icon, on);
                }
                bool dropdown = kind == RowKind.Dropdown && adjust == null;
                var g = new Grid { ColumnSpacing = 10 };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                // The sidebar is labels and values only: no descriptions under them.
                text.Children.Add(new TextBlock { Text = label, FontSize = labelSize, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.WrapWholeWords });
                g.Children.Add(text);
                var val = new TextBlock { FontSize = labelSize, FontWeight = TypeRamp.Bold, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
                // A long value wraps rather than pushing the label out.
                val.MaxWidth = 150;
                val.TextWrapping = TextWrapping.WrapWholeWords;
                var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                Border? fill = null, knob = null;
                FrameworkElement? slider = null;
                FrameworkElement? hint = null;
                if (fraction != null)
                {
                    var track = new Grid { Width = trackWidth, Height = knobSize, VerticalAlignment = VerticalAlignment.Center };
                    track.Children.Add(new Border { Height = 6, CornerRadius = Shape.PillCorner(6), Background = Paint(Palette.LightAt(Theming.Opacity.Strong)) });
                    fill = new Border { Height = 6, CornerRadius = Shape.PillCorner(6), Background = Paint(Palette.OverlayLight), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                    track.Children.Add(fill);
                    knob = new Border { Width = 16, Height = 16, CornerRadius = Shape.PillCorner(16), Background = Paint(Palette.OverlayLight), HorizontalAlignment = HorizontalAlignment.Left };
                    track.Children.Add(knob);
                    slider = track;
                    var minus = new TextBlock { Text = "−", FontSize = TypeRamp.TitleSmall, Width = 12, Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
                    var plus = new TextBlock { Text = "+", FontSize = TypeRamp.TitleSmall, Width = 12, Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
                    // The value beside the label, the slider on a second line across the row.
                    var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 8, 0, 0), Children = { minus, track, plus } };
                    Grid.SetRow(bar, 1);
                    Grid.SetColumnSpan(bar, 2);
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    g.Children.Add(bar);
                    val.MinWidth = 48;
                    right.Children.Add(val);
                }
                else if (dropdown)
                {
                    right.Children.Add(val);
                    right.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.Body, Foreground = muted });
                }
                else if (adjust != null)
                {
                    right.Children.Add(new TextBlock { Text = "‹", FontSize = TypeRamp.TitleSmall, Foreground = muted, VerticalAlignment = VerticalAlignment.Center });
                    val.MinWidth = 96;
                    val.TextAlignment = TextAlignment.Center;
                    right.Children.Add(val);
                    right.Children.Add(new TextBlock { Text = "›", FontSize = TypeRamp.TitleSmall, Foreground = muted, VerticalAlignment = VerticalAlignment.Center });
                }
                else
                {
                    right.Children.Add(val);
                    if (activate != null)
                    {
                        // The row's A keycap says what A does here — but only while the row is the one lit.
                        hint = KeyGlyph("A");
                        hint.Visibility = Visibility.Collapsed;
                        right.Children.Add(hint);
                    }
                }
                Grid.SetColumn(right, 1);
                g.Children.Add(right);
                el = new Border { CornerRadius = Shape.CornerLarge, Padding = rowPadding, Background = Paint(Palette.LightAt(Theming.Opacity.Subtle)), Child = g };
                host.Children.Add(el);
                // Show the change straight away (not when Command Center next reports), and knock against the end when
                // the value can't go further.
                Action<int>? step = adjust == null ? null : dir =>
                {
                    var st0 = St();
                    string? before = st0 != null ? value(st0) : null;
                    double? fBefore = st0 != null ? fraction?.Invoke(st0) : null;
                    adjust(dir);
                    ApplyMenuState();
                    var st1 = St();
                    if (st1 == null) return;
                    double? fAfter = fraction?.Invoke(st1);
                    bool stuck = fraction != null
                        ? fAfter is double fa && fBefore is double fb && Math.Abs(fa - fb) < 0.0001 && (dir < 0 ? fa <= 0.001 : fa >= 0.999)
                        : before == value(st1);
                    if (stuck) SliderMotion.Bump(slider ?? (UIElement)val, dir);
                };
                rowItem = AddItem(el, row++, 0, activate, step, st =>
                {
                    val.Text = value(st);
                    bool ok = enabled?.Invoke(st) ?? true;
                    el.Opacity = ok ? 1 : 0.45;
                    if (fill != null)
                        SliderMotion.To(fill, trackWidth * Math.Clamp(fraction!(st) ?? 0, 0, 1), w =>
                        {
                            fill.Width = w;
                            knob!.Margin = new Thickness(Math.Clamp(w - knobSize / 2, 0, trackWidth - knobSize), 0, 0, 0);
                        });
                });
                rowItem.Title = label;
                rowItem.Detail = detail;
                rowItem.Extra = extra;
                rowItem.Hint = hint;
                return el;
            }
            // A row's name, full screen: two lines with "…", all of it on the lit row (the row grows to hold it).
            FitText RowName(string label) => new()
            {
                Overflow = TextOverflow.Wrap, RestingLines = 2, VerticalAlignment = VerticalAlignment.Center,
                Block = { Text = label, FontSize = labelSize, FontWeight = TypeRamp.SemiBold },
            };
            // Full screen, a row as the control it is: a switch, a slider (held with A), a dropdown or an action button.
            Border BoardRow(StackPanel host, RowKind kind, string label, Func<JsonObject, string> value, Action? activate, Action<int>? adjust,
                            string? detail, Func<JsonObject, bool>? enabled, Func<JsonObject, double?>? fraction, Func<string?>? extra, string? icon,
                            Func<JsonObject, bool>? on)
            {
                var g = new Grid { ColumnSpacing = 10 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (kind == RowKind.Button && icon != null)
                    g.Children.Add(new FontIcon { Glyph = icon, FontSize = TypeRamp.TitleSmall, Foreground = Paint(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Center });
                var name = RowName(label);
                FitText? sub = null;
                var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name } };
                Grid.SetColumn(text, 1);
                g.Children.Add(text);
                var val = new TextBlock
                {
                    FontSize = labelSize, FontWeight = TypeRamp.Bold, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Max(80, inner * 0.45),
                };
                var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(right, 2);
                g.Children.Add(right);
                UIElement bumpOn = val;
                Action<JsonObject>? draw = null;
                Action<bool>? held = null;
                FrameworkElement? hint = null;
                double height = 50;
                switch (kind)
                {
                    case RowKind.Switch:
                    {
                        var track = NewMenuSwitch(out var setSwitch);
                        right.Children.Add(track);
                        bumpOn = track;
                        draw = st => setSwitch(on?.Invoke(st) ?? false);
                        break;
                    }
                    case RowKind.Dropdown:
                        right.Children.Add(val);
                        right.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.Label, Foreground = muted, VerticalAlignment = VerticalAlignment.Center });
                        break;
                    case RowKind.Button:
                    {
                        // A short state under the name ("Custom", what Lossless Scaling last did), when there is one: one
                        // line with "…", scrolling on the lit row.
                        var state = new FitText
                        {
                            Overflow = TextOverflow.Scroll, Visibility = Visibility.Collapsed,
                            Block = { FontSize = TypeRamp.Label, Foreground = muted },
                        };
                        sub = state;
                        text.Children.Add(state);
                        // The row's A keycap says what A does here — but only while the row is the one lit.
                        hint = KeyGlyph("A", Paint(MenuMuted));
                        hint.Visibility = Visibility.Collapsed;
                        right.Children.Add(hint);
                        draw = st =>
                        {
                            string v = value(st);
                            state.Text = v;
                            state.Visibility = v.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                        };
                        break;
                    }
                    default:
                    {
                        // A slider: ‹ › beside the value while it is held, and its track across the row under the name.
                        TextBlock Chevron(string c) => new()
                        {
                            Text = c, FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, Foreground = Palette.AccentBrush,
                            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -3, 0, 0), Visibility = Visibility.Collapsed,
                        };
                        var less = Chevron("‹");
                        var more = Chevron("›");
                        right.Children.Add(less);
                        right.Children.Add(val);
                        right.Children.Add(more);
                        held = h => less.Visibility = more.Visibility = h ? Visibility.Visible : Visibility.Collapsed;
                        if (fraction != null)
                        {
                            double guess = inner - 24 - 6;
                            var fillBar = new Border
                            {
                                Height = 6, CornerRadius = Shape.PillCorner(6), Background = Paint(Palette.OverlayLight), VerticalAlignment = VerticalAlignment.Center,
                                Scale = new System.Numerics.Vector3(0, 1, 1), ScaleTransition = new Vector3Transition { Duration = ControlMotion },
                            };
                            var knob = new Border
                            {
                                Width = 14, Height = 14, CornerRadius = Shape.PillCorner(14), Background = Paint(Palette.OverlayLight),
                                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                                TranslationTransition = new Vector3Transition { Duration = ControlMotion },
                            };
                            var track = new Grid
                            {
                                Height = 16, Margin = new Thickness(0, 8, 0, 0),
                                Children =
                                {
                                    new Border { Height = 6, CornerRadius = Shape.PillCorner(6), Background = Paint(Palette.LightAt(Theming.Opacity.Strong)), VerticalAlignment = VerticalAlignment.Center },
                                    fillBar, knob,
                                },
                            };
                            double last = 0;
                            void Place()
                            {
                                double w = track.ActualWidth > 0 ? track.ActualWidth : guess;
                                fillBar.Scale = new System.Numerics.Vector3((float)last, 1, 1);
                                knob.Translation = new System.Numerics.Vector3((float)(last * Math.Max(0, w - 14)), 0, 0);
                            }
                            track.SizeChanged += (_, _) => Place();
                            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                            Grid.SetRow(track, 1);
                            Grid.SetColumnSpan(track, 3);
                            g.Children.Add(track);
                            bumpOn = track;
                            draw = st => { last = Math.Clamp(fraction(st) ?? 0, 0, 1); Place(); };
                            height = 70;
                        }
                        break;
                    }
                }
                var el = new Border { CornerRadius = Shape.CornerLarge, Padding = new Thickness(12, 8, 12, 8), MinHeight = 46, Background = ControlFill, Child = g };
                host.Children.Add(el);
                estimate += height;
                // Show the change straight away (not when Command Center next reports), and knock against the end when
                // the value can't go further.
                Action<int>? step = adjust == null ? null : dir =>
                {
                    var st0 = _menuState;
                    string? before = st0 != null ? value(st0) : null;
                    double? fBefore = st0 != null ? fraction?.Invoke(st0) : null;
                    adjust(dir);
                    ApplyMenuState();
                    if (_menuState is not { } st1) return;
                    double? fAfter = fraction?.Invoke(st1);
                    bool stuck = fraction != null
                        ? fAfter is double fa && fBefore is double fb && Math.Abs(fa - fb) < 0.0001 && (dir < 0 ? fa <= 0.001 : fa >= 0.999)
                        : before == value(st1);
                    if (stuck) SliderMotion.Bump(bumpOn, dir);
                };
                bool hold = kind == RowKind.Slider && adjust != null;
                var item = AddItem(el, 0, 0, hold ? null : activate, step, st =>
                {
                    val.Text = value(st);
                    el.Opacity = enabled?.Invoke(st) ?? true ? 1 : 0.45;
                    draw?.Invoke(st);
                });
                item.Tile = true;
                item.Grab = hold;
                item.Fit(name, sub);
                if (hold)
                {
                    item.Grabbed = held;
                    item.Commit = activate; // a choice applied once picked (Lossless Scaling's frame generation)
                }
                item.Title = label;
                item.Detail = detail;
                item.Extra = extra;
                item.Hint = hint;
                return el;
            }
            // A live figure (the power draw): a big number over a small caption. It takes no focus; with
            // <paramref name="hideEmpty"/> it is left out while there is no reading.
            Border Readout(StackPanel host, string caption, Func<JsonObject, string?> figure, bool hideEmpty)
            {
                var number = new TextBlock { FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold, Text = "—" };
                var el = new Border
                {
                    Padding = new Thickness(12, 0, 12, 2), Visibility = hideEmpty ? Visibility.Collapsed : Visibility.Visible,
                    Child = new StackPanel { Children = { number, new TextBlock { Text = caption, FontSize = TypeRamp.Label, Foreground = muted, TextTrimming = TextTrimming.CharacterEllipsis } } },
                };
                host.Children.Add(el);
                estimate += 54;
                _menuReadouts.Add(st =>
                {
                    string? f = figure(st);
                    number.Text = f ?? "—";
                    if (hideEmpty) el.Visibility = f != null ? Visibility.Visible : Visibility.Collapsed;
                });
                return el;
            }
            // A short list of choices. Full screen: its name over a bar with every choice, the current one filled; each is
            // focused on its own (Left / Right go along the bar) and A picks it. When the choices don't fit the card
            // across, a dropdown instead. In the sidebar: a row stepped with Left / Right, as before.
            void Segments(StackPanel host, string label, string[] options, Func<JsonObject, int> selected, Action<int> choose, Func<JsonObject, string> value,
                          string? detail = null, Func<JsonObject, bool>? enabled = null, Func<JsonObject, string>? note = null, Func<string?>? extra = null,
                          string[]? shortOptions = null)
            {
                if (narrow)
                {
                    Row(host, RowKind.Slider, label, value, null, dir =>
                    {
                        var st = St(); if (st == null) return;
                        int i = selected(st);
                        int next = i < 0 ? 0 : Math.Clamp(i + dir, 0, options.Length - 1); // stops at the ends instead of wrapping
                        if (next != i) choose(next);
                    }, detail, enabled, extra: extra);
                    return;
                }
                var labels = shortOptions ?? options;
                double segment = (inner - 6 - 2 * (labels.Length - 1)) / labels.Length;
                TextBlock SegmentText(string text, double size) => new()
                {
                    Text = text, FontSize = size, FontWeight = TypeRamp.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
                };
                // The names at their size, or a little smaller, inside the segments (less the focus ring and a margin).
                double? textSize = new[] { TypeRamp.BodySmall, TypeRamp.Label }.Cast<double?>().FirstOrDefault(size => labels.All(t =>
                {
                    var probe = SegmentText(t, size!.Value);
                    probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                    return probe.DesiredSize.Width <= segment - 10;
                }));
                if (textSize == null)
                {
                    Row(host, RowKind.Dropdown, label, value, () =>
                    {
                        var st = St(); if (st == null) return;
                        int cur = selected(st);
                        OpenPicker(label, options.Select((o, i) => (o, i == cur, (Action)(() => { choose(i); ApplyMenuState(); }))).ToList());
                    }, null, detail, enabled, extra: extra);
                    return;
                }
                var head = new Grid { Margin = new Thickness(4, 0, 4, 0) };
                head.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = Paint(Palette.TextSecondary), TextTrimming = TextTrimming.CharacterEllipsis });
                if (note != null)
                {
                    var noteText = new TextBlock { FontSize = TypeRamp.BodySmall, Foreground = muted, HorizontalAlignment = HorizontalAlignment.Right };
                    head.Children.Add(noteText);
                    _menuReadouts.Add(st => noteText.Text = note(st));
                }
                var bar = new Grid { ColumnSpacing = 2 };
                var group = new StackPanel { Spacing = 6, Children = { head, new Border { CornerRadius = Shape.CornerXL, Padding = new Thickness(3), Background = ControlFill, Child = bar } } };
                host.Children.Add(group);
                estimate += 66;
                if (enabled != null) _menuReadouts.Add(st => group.Opacity = enabled(st) ? 1 : 0.45);
                for (int i = 0; i < labels.Length; i++)
                {
                    int index = i;
                    bar.ColumnDefinitions.Add(new ColumnDefinition());
                    var text = SegmentText(labels[i], textSize.Value);
                    var seg = new Border
                    {
                        Height = 38, CornerRadius = Shape.CornerMedium, Background = Paint(Palette.ShadeAt(0)), Child = text,
                        BackgroundTransition = new BrushTransition { Duration = ControlMotion },
                    };
                    Grid.SetColumn(seg, i);
                    bar.Children.Add(seg);
                    MenuItem? me = null;
                    bool? shown = null;
                    me = AddItem(seg, 0, 0, () => { choose(index); ApplyMenuState(); }, null, st =>
                    {
                        bool now = selected(st) == index;
                        if (shown == now) return;
                        shown = now;
                        seg.Background = now ? Paint(Palette.Selection) : Paint(Palette.ShadeAt(0));
                        text.Foreground = now ? Paint(Palette.TextOnLight) : Paint(Palette.Text);
                        if (me != null && _menuItems.IndexOf(me) == _model.Cursor) seg.BorderBrush = MenuRing(me);
                    });
                    me.Tile = true;
                    me.Title = label;
                    me.Detail = detail;
                    me.Extra = extra;
                }
            }
            // The big actions (sleep, restart, shut down): tiles side by side, an icon over the name. In the sidebar, rows.
            void ActionTiles(StackPanel host, params (string Label, string Icon, Action Run, string? Detail)[] tiles)
            {
                if (narrow)
                {
                    foreach (var t in tiles) Row(host, RowKind.Button, t.Label, _ => "", t.Run, null, t.Detail);
                    return;
                }
                var grid = new Grid { ColumnSpacing = 8 };
                for (int i = 0; i < tiles.Length; i++)
                {
                    var t = tiles[i];
                    grid.ColumnDefinitions.Add(new ColumnDefinition());
                    // One line with "…"; on the lit tile a name that doesn't fit scrolls (the tile can't grow).
                    var name = new FitText
                    {
                        Overflow = TextOverflow.Scroll, HorizontalAlignment = HorizontalAlignment.Center,
                        Block = { Text = t.Label, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold },
                    };
                    var tile = new Border
                    {
                        Height = 82, CornerRadius = Shape.CornerXL, Background = ControlFill,
                        Child = new StackPanel
                        {
                            Spacing = 6, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                            Children = { new FontIcon { Glyph = t.Icon, FontSize = TypeRamp.Title }, name },
                        },
                    };
                    Grid.SetColumn(tile, i);
                    grid.Children.Add(tile);
                    var item = AddItem(tile, 0, 0, t.Run).Fit(name);
                    item.Tile = true;
                    item.Title = t.Label;
                    item.Detail = t.Detail;
                }
                host.Children.Add(grid);
                estimate += 82;
            }
            // A note in a card (or the sidebar): smaller text across it.
            void Note(StackPanel host, string text, Color color, double? size = null, double top = 4)
            {
                host.Children.Add(new TextBlock
                {
                    Text = text, FontSize = size ?? TypeRamp.BodySmall, Foreground = new SolidColorBrush(color), TextWrapping = TextWrapping.WrapWholeWords,
                    Margin = new Thickness(narrow ? 6 : 4, top, 0, 0),
                });
                estimate += 20 * Math.Max(1, Math.Ceiling(text.Length * 7.0 / Math.Max(100, inner)));
            }
            static T Step<T>(IList<T> list, T cur, int dir)
            {
                int i = list.IndexOf(cur);
                if (i < 0) return list[0];
                return list[Math.Clamp(i + dir, 0, list.Count - 1)]; // stops at the ends instead of wrapping
            }
            JsonObject? St() => _menuState;
            string OnOff(bool on) => L10n.Get(on ? "On" : "Off");
            var noteColor = narrow ? Palette.TextTertiary : MenuMuted;
            // The frame rate limit where Scarlett can't offer it (FrameLimitAvailability): a dimmed row saying so, with why
            // as its description (shown when it's lit) and, in the sidebar, which has no descriptions, as a note under it.
            // Before the menu's state is read, the driver is asked as the AMD card asks it.
            void FrameLimitUnavailable(StackPanel body, bool performanceControl)
            {
                var st = St();
                bool driver = st != null ? MenuFrameLimitSupported(st) : AmdGraphics.Shown().FrameLimit.Supported;
                if (FrameLimitAvailability.ReasonKey(FrameLimitAvailability.Why(driver, performanceControl)) is not { } key) return;
                string why = L10n.Get(key);
                Row(body, RowKind.Dropdown, L10n.Get("FrameRateLimit"), _ => L10n.Get("NotAvailable"), null, null, why, enabled: _ => false);
                if (narrow) Note(body, why, noteColor);
            }

            // The frame rate limit: with Game preset on it is the game's own, otherwise the default (FrameLimit). Where
            // Scarlett controls performance it is in the card of the power limits, because it follows the game the same
            // way; on a PC without power control, in the screen's card with the preset's switch. Where the graphics driver
            // doesn't have one, a dimmed row says so (FrameLimitUnavailable). Full screen it is a dropdown; in a sidebar
            // Left / Right step it.
            void FrameLimitRow(StackPanel body)
            {
                var st0 = St();
                if (st0 != null && !MenuFrameLimitSupported(st0)) FrameLimitUnavailable(body, performanceControl: true);
                else
                    Row(body, RowKind.Dropdown, L10n.Get("FrameRateLimit"), st => MenuFrameLimitLabel(MenuFrameLimit(st)), narrow ? null : MenuPickFrameLimit, !narrow ? null : dir =>
                    {
                        var st = St(); if (st == null || !MenuFrameLimitSupported(st)) return;
                        int cur = MenuFrameLimit(st);
                        int next = Step(MenuFrameLimitSteps(st, cur), cur, dir);
                        if (next != cur) MenuSetFrameLimit(next);
                    }, L10n.Get("FrameRateLimitDescription"), MenuFrameLimitSupported, extra: () => MenuFrameLimitNote(St()));
            }

            if (tab == MenuTab.Performance)
            {
                if (PowerService.Supported)
                {
                    var st0 = St();
                    bool scarlett = st0 == null || Bool(st0, "scarlett") == true;
                    // Armoury Crate's other performance controls, Scarlett's while it controls performance. Each is one
                    // choice for the device (CpuBoost, FanProfiles), kept per game with Game preset on (GamePresets). Full
                    // screen they have a card of their own.
                    // The frame rate limit is not one of them: it belongs to the game's preset (FrameLimitRow).
                    void DeviceRows(StackPanel body)
                    {
                        if (st0 == null || Bool(Obj(st0, "sys"), "boost") != null)
                            Row(body, RowKind.Switch, L10n.Get("CpuBoost"), st => Bool(Obj(st, "sys"), "boost") is bool b ? OnOff(b) : "—", null, _ => MenuToggleCpuBoost(),
                                L10n.Get("CpuBoostDescription"), st => Bool(Obj(st, "sys"), "boost") != null, on: st => Bool(Obj(st, "sys"), "boost") == true);
                        if (Services.Devices.Handheld.Current.Thermal is { Available: true } thermal)
                        {
                            var fans = thermal.Choices;
                            Segments(body, L10n.Get("FanMode"), fans.Select(x => L10n.Get(x.Key)).ToArray(),
                                st => Array.FindIndex(fans, x => x.Id == thermal.Normalize(Str(Obj(st, "sys"), "fanMode"))),
                                i => MenuSetFanMode(fans[i].Id),
                                st => L10n.Get(thermal.KeyFor(Str(Obj(st, "sys"), "fanMode"))),
                                L10n.Get(thermal.DescriptionKey),
                                shortOptions: fans.Select(x => L10n.Get(x.Id == FanProfiles.Automatic ? "AutomaticShort" : x.Key == "Performance" ? "PerformanceShort"
                                    : x.Key == "FanFullSpeed" ? "FanFullSpeedShort" : x.Key)).ToArray());
                        }
                    }
                    AddCard(_menuHome ? L10n.Get("PowerCard") : L10n.Get(PowerService.Source == PowerSource.Plugged ? "PowerPluggedIn" : "PowerOnBattery"), body =>
                    {
                        bool hasGame = !_menuHome && (st0 == null || Obj(st0, "game") != null);
                        if (!scarlett)
                        {
                            Note(body, PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance")), noteColor, TypeRamp.Body, 0);
                            return;
                        }
                        // The firmware doesn't take the limit at all, or holds it at the edge of a range it narrowed by itself
                        // (PowerService.LimitNotApplied, worded by LimitNoticeRules): said first, and instead of the draw check's
                        // note. Otherwise the limit written isn't held (PowerService.LimitNotHolding): said first, while it stands.
                        if (PowerService.LimitNotApplied is { } refused)
                        {
                            var (key, values) = LimitNoticeRules.Card(refused);
                            Note(body, L10n.Format(key, values), noteColor, TypeRamp.Body, 0);
                        }
                        else if (PowerService.LimitNotHolding is { } notHolding)
                            Note(body, L10n.Format(notHolding.Kind == DrawKind.Apu ? "LimitNotHoldingApu01" : "LimitNotHoldingDevice01",
                                notHolding.Limit, notHolding.Average.ToString("0.0")), noteColor, TypeRamp.Body, 0);
                        if (_menuHome)
                        {
                            // Over Home, both defaults (as Settings → Performance has them): what Scarlett sets outside games
                            // and for games without their own limit. The one for the power source in use now says so.
                            static double Share(int w) => w <= 0 ? 0 : (w - PowerService.MinWatts + 1.0) / (PowerService.MaxWatts - PowerService.MinWatts + 1);
                            foreach (var source in new[] { PowerSource.Battery, PowerSource.Plugged })
                                Row(body, RowKind.Slider, L10n.Get(source == PowerSource.Battery ? "OnBattery" : "PluggedIn"),
                                    st => (MenuDefaultWay(st, source == PowerSource.Battery ? "battery" : "plugged") is var way && way != PowerWays.ManualId
                                        ? MenuWayName(way) : PowerService.Describe(PowerService.DefaultWatts(source))) + (PowerService.Source == source ? L10n.Get("NowSuffix") : ""), null,
                                    dir => { PowerService.SetDefaultWatts(source, PowerService.Step(PowerService.DefaultWatts(source), dir)); _homeSurface.UpdateHeroMeta(); RefreshMenuState(); },
                                    L10n.Get("OutsideGamesAndForGamesWithoutLimit"), extra: MenuDrawLine,
                                    fraction: narrow ? null : _ => Share(PowerService.DefaultWatts(source)));
                            FrameLimitRow(body);
                            Row(body, RowKind.Readout, L10n.Get("PowerDrawNow"), _ => PowerService.DrawText(PowerService.SystemDrawWatts) ?? "—", null, null,
                                L10n.Get("PowerDrawNowDescription"));
                        }
                        else
                        {
                            if (hasGame)
                                Row(body, RowKind.Switch, L10n.Get("GamePreset"), st => OnOff(MenuPresetOn(st)), null, _ => MenuToggleGamePreset(), L10n.Format("GamePresetDescription0", MenuPresetGameName(St())), on: MenuPresetOn);
                            // Windows isn't offered here: a setting saved with it shows no choice lit, and the value says so.
                            Segments(body, L10n.Get("OperatingMode"), MenuModeChoices.Select(x => L10n.Get(x.Key)).ToArray(),
                                // In Dynamic or Battery life no level is lit; picking one sets it, back in Manual.
                                st => MenuWay(st) != PowerWays.ManualId ? -1 : Array.FindIndex(MenuModeChoices, x => x.Id == MenuMode(st)),
                                i =>
                                {
                                    var st = St(); if (st == null) return;
                                    int w = MenuWatts(st);
                                    if (MenuModeChoices[i].Id == "manual") MenuSetWatts(w > 0 ? w : 15, true);
                                    else MenuSetWatts(ModeWatts(st, MenuModeChoices[i].Id), false);
                                },
                                st =>
                                {
                                    if (MenuWay(st) is var way && way != PowerWays.ManualId) return MenuWayLabel(st, way, " · ");
                                    int w = MenuWatts(st);
                                    return L10n.Get(MenuModes.First(x => x.Id == MenuMode(st)).Key) + (w > 0 ? $" · {w} W" : "");
                                }, L10n.Format("Silent0WPerformance1WTurbo2WManual", ModeWatts(st0, "silent"), ModeWatts(st0, "perf"), ModeWatts(st0, "turbo")),
                                note: st => MenuWay(st) is var way && way != PowerWays.ManualId ? MenuWayLine(st, way) : MenuWatts(st) is int w and > 0 ? $"{w} W" : "",
                                extra: MenuDrawLine,
                                shortOptions: MenuModeChoices.Select(x => L10n.Get(x.Key == "Performance" ? "PerformanceShort" : x.Key)).ToArray());
                            // In Dynamic or Battery life it shows "—" as in a level; stepping it sets Manual watts, back in Manual.
                            static bool ManualWatts(JsonObject st) => MenuMode(st) == "manual" && MenuWay(st) == PowerWays.ManualId;
                            Row(body, RowKind.Slider, L10n.Get("ManualPowerLimit"), st => ManualWatts(st) ? MenuWatts(st) + " W" : "—", null,
                                MenuStepManualWatts, L10n.Format("ManualPowerLimitRange01", PowerService.MinWatts, PowerService.MaxWatts), ManualWatts,
                                fraction: st => ManualWatts(st) ? MenuManualShare(MenuWatts(st)) : 0, extra: MenuDrawLine);
                            FrameLimitRow(body);
                            // What the device draws now, while there is a reading (full screen; over a game the card has tiles on this tab instead).
                            if (!narrow)
                                Readout(body, L10n.Get("PowerDrawNow"), st => PowerService.DrawText(Num(Obj(st, "m"), "draw")), hideEmpty: true);
                        }
                        if (narrow) DeviceRows(body);
                    });
                    if (!narrow && scarlett) AddCard(L10n.Get("Device"), DeviceRows);
                }
                // The screen and the graphics driver's upscaling and frame generation (a Display tab of their own before).
                // On a PC without power control there is no power card: Game preset's switch leads the screen's card, over
                // the display mode and the frame rate limit it keeps there (GamePresets.InForceHere).
                // Experimental channel only (ExperimentalFeature.PcGamePreset): on Stable the card says why the limit
                // isn't there, as Scarlett has no performance control on this PC.
                bool pcPreset = !PowerService.Supported && GamePresets.InForceHere;
                AddCard(L10n.Get("Screen"), body =>
                {
                    if (pcPreset && !_menuHome && (St() is not { } stp || Obj(stp, "game") != null))
                        Row(body, RowKind.Switch, L10n.Get("GamePreset"), st => OnOff(MenuPresetOn(st)), null, _ => MenuToggleGamePreset(),
                            L10n.Format("GamePresetPcDescription0", MenuPresetGameName(St())), on: MenuPresetOn);
                    List<int> Rates(JsonObject st) => (Obj(st, "disp")?["rates"] as JsonArray)?.Select(x => x?.GetValue<int>() ?? 0).Where(x => x > 0).ToList() ?? new();
                    Row(body, RowKind.Dropdown, L10n.Get("Resolution"), MenuResolutionLabel, MenuPickResolution, null, L10n.Get("LowerResolutionsRunFasterAndUseLessPower"));
                    Row(body, RowKind.Dropdown, L10n.Get("RefreshRate"), st => Num(Obj(st, "disp"), "hz") is double hz ? $"{hz:0} Hz" : "—", () =>
                        {
                            var st = St(); if (st == null) return;
                            int cur = (int)(Num(Obj(st, "disp"), "hz") ?? 0);
                            OpenPicker(L10n.Get("RefreshRate"), Rates(st).Select(r => ($"{r} Hz", r == cur, (Action)(() =>
                            {
                                ChangeMenuDisplay(0, 0, r);
                            }))).ToList());
                        }, null);
                    if (!DeviceProfile.IsLivingRoom)
                        Row(body, RowKind.Slider, L10n.Get("Brightness"), st => MenuBrightness(st) is double b ? $"{b:0}%" : "—", null, MenuStepBrightness,
                            enabled: st => MenuBrightness(st) != null, fraction: st => MenuBrightness(st) / 100);
                    if (pcPreset) FrameLimitRow(body);
                    else if (!PowerService.Supported) FrameLimitUnavailable(body, performanceControl: false);
                });
                // A living-room PC may have any graphics card.
                if (!DeviceProfile.IsLivingRoom)
                    AddCard(L10n.Get("AMDRadeon"), body =>
                    {
                        // The driver's upscaling and frame generation, as Settings → Graphics and the Command Center widget set
                        // them (AmdGraphics). What the driver doesn't offer is left out; with neither, so is the card.
                        var amd = AmdGraphics.Shown();
                        if (amd.Fsr4.Supported)
                            Row(body, RowKind.Switch, L10n.Get("Fsr4Upscaling"), _ => OnOff(AmdGraphics.Shown().Fsr4.On), null,
                                _ => MenuToggleFsr4(), L10n.Get("Fsr4UpscalingDescription"), on: _ => AmdGraphics.Shown().Fsr4.On);
                        if (amd.Rsr.Supported)
                        {
                            Row(body, RowKind.Switch, L10n.Get("RSRRadeonSuperResolution"), _ => OnOff(AmdGraphics.Shown().Rsr.On), null,
                                _ => MenuToggleRsr(), L10n.Get("RSRRadeonSuperResolutionDescription"), on: _ => AmdGraphics.Shown().Rsr.On);
                            Row(body, RowKind.Slider, L10n.Get("RSRSharpness"), _ => MenuRsrSharpnessLabel(), null, MenuStepRsrSharpness,
                                enabled: _ => AmdGraphics.Shown().Rsr.On, fraction: _ => MenuRsrSharpness() ?? 0);
                        }
                        if (amd.FrameGen.Supported)
                            Row(body, RowKind.Switch, L10n.Get("FrameGenerationAFMF"), _ => OnOff(AmdGraphics.Shown().FrameGen.On), null,
                                _ => MenuToggleFrameGen(), L10n.Get("FrameGenerationAFMFDescription"), on: _ => AmdGraphics.Shown().FrameGen.On);
                    });
                // The player's own Lossless Scaling, where it's installed (ShellPage.LosslessScaling.cs): its on / off row
                // a switch, frame generation held and applied as A lets go, the rest action buttons.
                if (LosslessScaling.Installed && _menuGame is { } lsGame)
                    AddCard("Lossless Scaling", body => FillLosslessScalingCard(body, lsGame,
                        (label, value, activate, adjust, detail) => Row(body,
                            activate == null && adjust != null ? RowKind.Switch : adjust != null ? RowKind.Slider : RowKind.Button,
                            label, _ => value(), activate, adjust, detail, icon: "", on: _ => value() == L10n.Get("On"))));
                AddCard(L10n.Get("PerformanceOverlay"), body =>
                {
                    string Ov(JsonObject st, string k) => Str(Obj(st, "ov"), k) ?? "";
                    void SetOv(string k, string v) => MenuSetOverlay(k, v);
                    bool Showing(JsonObject st) => MenuOverlayShowing(st);
                    Segments(body, L10n.Get("Style"), MenuOverlayStyles.Select(x => L10n.Get(x.Key)).ToArray(),
                            st => Array.FindIndex(MenuOverlayStyles, x => x.Id == MenuOverlayStyle(st)),
                            i => SetOv("style", MenuOverlayStyles[i].Id),
                            MenuOverlayStyleName, string.Join(" · ", MenuOverlayStyles.Select(x => L10n.Get(x.Key))));
                    Row(body, RowKind.Dropdown, L10n.Get("Position"), MenuOverlayPositionName, null, null,
                        enabled: Showing);
                    _menuItems[^1].Activate = MenuPickOverlayPosition;
                    var sizes = new[] { "S", "M", "L" };
                    Segments(body, L10n.Get("Size"), new[] { L10n.Get("Small"), L10n.Get("Medium"), L10n.Get("Large") },
                        st => Array.IndexOf(sizes, Ov(st, "size") is { Length: > 0 } sz ? sz : "M"),
                        i => SetOv("size", sizes[i]),
                        st => L10n.Get(Ov(st, "size") switch { "S" => "Small", "L" => "Large", _ => "Medium" }), enabled: Showing);
                    // The frame counter's one-time setup, here too (not only in the widget, which may not open). An earlier
                    // setup still waiting for a sign-out is finished by the same action, at once.
                    string fpsStatus = FpsService.Status;
                    if (fpsStatus == "setup")
                        Row(body, RowKind.Button, L10n.Get("SetUpFrameCounter"), _ => "", RunFpsSetup, null, L10n.Get("SetUpFrameCounterOnceDescription"), icon: "");
                    else if (fpsStatus == "signin")
                        Row(body, RowKind.Button, L10n.Get("SetUpFrameCounter"), _ => "", RunFpsSetup, null, L10n.Get("FinishFrameCounterSetupDescription"), icon: "");
                });
            }
            else if (tab == MenuTab.Controller)
            {
                AddCard(L10n.Get("ControllerMapping"), body =>
                {
                    // Over a game or app from the library: which map to open, its own (by name), In games or Global.
                    // Anywhere else (over Home, beside a window outside the library) only the Global map applies.
                    if (!_menuHome && (_menuGame ?? _menuApp) is { } front)
                    {
                        Row(body, RowKind.Button, front.Name, _ => L10n.Get(ControllerMap.HasOwnMap(front) ? "Custom" : "Default"),
                            () => MenuOpenControllerMap(front), null, icon: "");
                        Row(body, RowKind.Button, L10n.Get("DefaultGameMap"), _ => "", () => MenuOpenControllerMap(null, inGames: true), null,
                            L10n.Get("MapInGamesDescription"), icon: "");
                    }
                    Row(body, RowKind.Button, L10n.Get("GlobalMap"), _ => "", () => MenuOpenControllerMap(null), null,
                        L10n.Get("MapGlobalDescription"), icon: "");
                    // The touchpad: one switch for the device, the same as on the Adjust page under the controller picture.
                    if (ControllerPages.Touchpad is { } touchpad)
                        Row(body, RowKind.Switch, L10n.Get("Touchpad"), _ => ControllerPages.TouchpadValue(touchpad), null,
                            _ => ControllerPages.ToggleTouchpad(touchpad),
                            ControllerPages.TouchpadBlocked(touchpad) ?? ControllerPages.TouchpadDetail(touchpad),
                            enabled: _ => touchpad.Available, on: _ => touchpad.On);
                });
                if (ControllerPages.TriggersAdjustable)
                {
                    var tgame = _menuGame;
                    string title = tgame != null ? L10n.Format("Triggers0", tgame.Name) : L10n.Get("Triggers");
                    // Full screen the meter has a card of its own, as tall as the column allows (its caption, padding and
                    // note take about 150), so the triggers read as triggers rather than stubs.
                    double meterHeight = narrow ? 170 : Math.Clamp(shape.Room - 150, 120, 240);
                    bool apart = !narrow;
                    void Meter(StackPanel body)
                    {
                        body.Children.Add(new TriggerMeter(null, () => ControllerPages.TriggerPoints(tgame), height: meterHeight, hint: false) { Margin = new Thickness(0, 4, 0, 4) });
                        estimate += meterHeight + 93;
                        // With the game in front, Windows only shares one combined trigger reading with Scarlett. Over Home
                        // Scarlett is in front and reads both, and in the quick menu, whose own window has the focus.
                        if (!_menuHome && !_menuInQuickWindow)
                        {
                            body.Children.Add(new TextBlock
                            {
                                Text = L10n.Get("OverGameScarlettSeesOneTrigger"),
                                FontSize = TypeRamp.BodySmall, TextWrapping = TextWrapping.WrapWholeWords, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Center,
                                TextAlignment = TextAlignment.Center, Foreground = muted, Margin = new Thickness(0, 0, 0, narrow ? 8 : 2),
                            });
                            estimate += 40;
                        }
                    }
                    void Actuation(StackPanel body)
                    {
                        foreach (var left in new[] { true, false })
                            Row(body, RowKind.Slider, L10n.Get(left ? "LeftTriggerActuation" : "RightTriggerActuation"), _ => ControllerPages.TriggerValue(tgame, left), null,
                                dir => ControllerPages.AdjustTrigger(tgame, left, dir),
                                left ? L10n.Get("HowFarYouPullBeforeItCountsAsFully") : null,
                                fraction: _ => (left ? ControllerPages.TriggerPoints(tgame).Left : ControllerPages.TriggerPoints(tgame).Right) / 100.0);
                        if (tgame != null)
                            Row(body, RowKind.Button, L10n.Get("UseTheDefaultTriggers"), _ => GameControllerMapping.TriggersOf(tgame, inherit: false) == null ? L10n.Get("InUse") : "",
                                () => { SettingsStore.Data.GameTriggers.Remove(tgame.Key); SettingsStore.Save(); }, null, icon: "\uE72C");
                    }
                    if (apart)
                    {
                        AddCard(L10n.Get("TriggerTest"), Meter);
                        AddCard(title, Actuation);
                    }
                    else AddCard(title, body => { Meter(body); Actuation(body); });
                }
            }
            else if (tab == MenuTab.Plugin)
            {
                BuildPluginTab(AddCard,
                    (host, kind, label, value, activate, adjust, detail, on, fraction, icon) =>
                        Row(host, kind, label, value, activate, adjust, detail, fraction: fraction, icon: icon, on: on),
                    (host, label, options, selected, choose, value, detail) => Segments(host, label, options, selected, choose, value, detail),
                    (host, text) => Note(host, text, noteColor), noteColor);
            }
            else
            {
                if (DeviceProfile.IsLivingRoom)
                    AddCard(L10n.Get("QuickSettings"), body => Row(body, RowKind.Button, L10n.Get("AudioDisplayAndConnections"),
                        _ => "", () => OpenFromMenu(_livingRoom.OpenQuickSettings), null, icon: ""));
                // Over Home brightness, changed often, heads this tab, where the header's power button opens the menu (it is
                // a quick tile too, on the card's Command Center tab and the full menu's Game tab).
                if (_menuHome && !DeviceProfile.IsLivingRoom)
                    AddCard(L10n.Get("Screen"), body =>
                        Row(body, RowKind.Slider, L10n.Get("Brightness"), st => MenuBrightness(st) is double b ? $"{b:0}%" : "—", null, MenuStepBrightness,
                            enabled: st => MenuBrightness(st) != null, fraction: st => MenuBrightness(st) / 100));
                AddCard(L10n.Get("Sound"), body =>
                {
                    Row(body, RowKind.Slider, L10n.Get("Volume"), st => MenuVolume(st) is double v ? $"{v:0}" : "—", null, MenuStepVolume,
                        fraction: st => MenuVolume(st) / 100);
                    Row(body, RowKind.Switch, L10n.Get("Mute"), st => OnOff(Bool(Obj(st, "sys"), "mute") == true), null, _ =>
                    {
                        bool on = !(Bool(Obj(St(), "sys"), "mute") ?? false);
                        Local(s2 => Sub(s2, "sys")["mute"] = on);
                        CommandCenterBridge.Run(new JsonObject { ["t"] = "mute", ["on"] = on });
                    }, on: st => Bool(Obj(st, "sys"), "mute") == true);
                });
                if (PowerService.Supported && Services.Devices.Handheld.Current.ChargeLimit is { } charge)
                    AddCard(L10n.Get("Battery"), body =>
                    {
                        var limits = charge.Choices;
                        Segments(body, L10n.Get("ChargeLimit"), limits.Select(x => $"{x}%").ToArray(),
                            st => Array.IndexOf(limits, (int)(Num(Obj(st, "sys"), "charge") ?? 100)),
                            i => MenuSetChargeLimit(limits[i]),
                            MenuChargeLimitLabel, L10n.Get(charge.DescriptionKey));
                    });
                AddCard(L10n.Get("PowerCard"), body =>
                {
                    // The quick menu hands the game its focus back first, so sleep finds it in front and freezes it as usual,
                    // and its window goes at once: no sidebar left on the screen as it goes dark, or there again on waking.
                    Action sleep = _menuHome
                        ? () => { HideGameMenu(); if (!Services.Sleep.SleepCoordinator.Request()) PowerActions.Sleep(); }
                        : _menuInQuickWindow
                        ? () => { CloseQuickMenu("sleep", giveBack: true, atOnce: true); CommandCenterBridge.Run(new JsonObject { ["t"] = "action", ["name"] = "sleep" }); }
                        : () => { HideGameMenu(); CommandCenterBridge.Run(new JsonObject { ["t"] = "action", ["name"] = "sleep" }); };
                    ActionTiles(body,
                        (L10n.Get("Sleep"), "", sleep, _menuHome || _menuInQuickWindow ? null : L10n.Get("TheGameStaysPausedWhileThePcSleeps")),
                        (L10n.Get("Restart"), "", () => MenuAskPower(L10n.Get("RestartTheDevice"), L10n.Get("Restart"), PowerActions.Restart), null),
                        (L10n.Get("ShutDown"), "", () => MenuAskPower(L10n.Get("ShutDownTheDevice"), L10n.Get("ShutDown"), PowerActions.ShutDown), null));
                    // Desktop mode's rows (DesktopModeRules.PowerRow): Switch to desktop mode; on the desktop Back to
                    // Scarlett and Close Scarlett; where Scarlett can't stay in the background, Close Scarlett alone.
                    switch (_host.DesktopModeRow)
                    {
                        case DesktopPowerRow.BackAndClose:
                            Row(body, RowKind.Button, L10n.Get("BackToScarlett"), _ => "", DesktopBackToScarlett, null, L10n.Get("BackToScarlettDescription"), icon: "\uE80F");
                            Row(body, RowKind.Button, L10n.Get("CloseScarlett"), _ => "", () => MenuAskCloseScarlett(desktopMode: true), null, L10n.Get("CloseScarlettDescription"), icon: "\uE711");
                            break;
                        case DesktopPowerRow.CloseOnly:
                            Row(body, RowKind.Button, L10n.Get("CloseScarlett"), _ => "", () => MenuAskCloseScarlett(desktopMode: false), null, L10n.Get("CloseScarlettDescription"), icon: "\uE711");
                            break;
                        default:
                            Row(body, RowKind.Button, L10n.Get("SwitchToDesktopMode"), _ => "", MenuAskDesktopMode, null, L10n.Get("DesktopModeKeepsScarlettRunning"), icon: "\uE7F4");
                            break;
                    }
                    Row(body, RowKind.Button, L10n.Get("TaskManager"), _ => "", () => { HideGameMenu(); CommandCenterBridge.Run(new JsonObject { ["t"] = "action", ["name"] = "taskmgr" }); }, null, icon: "");
                });
                AddCard("Scarlett", body =>
                {
                    if (_menuHome && DeviceProfile.IsLivingRoom)
                        Row(body, RowKind.Button, L10n.Get("RunningGames"), _ => "", () => OpenFromMenu(_livingRoom.OpenRunningGames), null, icon: "");
                    // Over a game: the menu's own layout, changed in place (SetGameMenuLayout). Not the quick menu's.
                    if (!_menuHome && !_menuInQuickWindow)
                        Segments(body, L10n.Get("MenuLayout"), new[] { L10n.Get("TopBar"), L10n.Get("SideRail") },
                            _ => _menuRail ? 1 : 0, i => SetGameMenuLayout(i == 1 ? MenuLayout.SideRail : MenuLayout.TopBar),
                            _ => L10n.Get(_menuRail ? "SideRail" : "TopBar"), L10n.Get("MenuLayoutDescription"));
                    Row(body, RowKind.Button, L10n.Get("Settings"), _ => "", () => OpenFromMenu(OpenSettings), null, icon: "");
                    // Settings → In game → Arrange tabs, opened straight on its page.
                    Row(body, RowKind.Button, L10n.Get("ArrangeTabs"), _ => "", () => OpenFromMenu(_host.OpenQuickTabsSettings), null,
                        L10n.Get("ArrangeTabsDescription"), icon: QuickTabsGlyph);
                });
            }
            if (narrow)
            {
                _menuBody!.Children.Add(new ScrollViewer { Content = cols, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
                return;
            }
            // Full screen: the cards in columns, each next one under the shortest so far, and past the screen's edge when
            // they don't fit (the board pages sideways: MoveMenuFocus brings a control off the edge in). The focused
            // control's description along the foot (UpdateMenuDetail).
            var heights = cards.Select(c =>
            {
                c.Card.Measure(new Windows.Foundation.Size(cardWidth, double.PositiveInfinity));
                return c.Card.DesiredSize.Height > 0 ? c.Card.DesiredSize.Height : c.Estimate;
            }).ToList();
            var place = ScarlettMenu.PlaceCards(heights, shape.Columns, shape.Room, BoardCardGap);
            var columns = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = BoardColumnGap, VerticalAlignment = VerticalAlignment.Top,
                Padding = new Thickness(BoardPadLeft, SettingsTopPad, MenuPad, 0),
            };
            for (int c = 0; c <= (place.Length > 0 ? place.Max() : -1); c++)
            {
                var column = new StackPanel { Spacing = BoardCardGap, Width = cardWidth, VerticalAlignment = VerticalAlignment.Top };
                for (int i = 0; i < cards.Count; i++)
                    if (place[i] == c) column.Children.Add(cards[i].Card);
                columns.Children.Add(column);
            }
            _menuBoardShape = shape;
            _menuBoard = new ScrollViewer
            {
                Content = columns,
                HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            var page = new Grid();
            page.RowDefinitions.Add(new RowDefinition());
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(SettingsDetailHeight) });
            page.Children.Add(_menuBoard);
            _menuDetailTitle = new TextBlock { FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Bottom };
            _menuDetailExtra = new TextBlock { FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = Palette.AccentBrush, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
            _menuDetailText = new TextBlock
            {
                FontSize = TypeRamp.Body, LineHeight = 20, Foreground = Paint(Palette.TextSecondary),
                TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left,
            };
            // The title in a star column of a grid only as wide as its words: the live line follows right after it, and a
            // long title ends in "…" short of the panel's edge (a row of its own let it run on past it).
            var detailHead = new Grid { ColumnSpacing = 14, HorizontalAlignment = HorizontalAlignment.Left };
            detailHead.ColumnDefinitions.Add(new ColumnDefinition());
            detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_menuDetailExtra, 1);
            detailHead.Children.Add(_menuDetailTitle);
            detailHead.Children.Add(_menuDetailExtra);
            _menuDetailContent = new StackPanel { Spacing = 3, Children = { detailHead, _menuDetailText } };
            _menuDetailPanel = new Border
            {
                Margin = new Thickness(BoardPadLeft, 2, MenuPad, 2), Padding = new Thickness(14, 6, 14, 6), VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = Shape.CornerXL, Background = Paint(MenuSurface), BorderBrush = Paint(MenuEdge), BorderThickness = new Thickness(1),
                Opacity = 0, OpacityTransition = new ScalarTransition { Duration = MenuDetailFade },
                Child = _menuDetailContent,
            };
            Grid.SetRow(_menuDetailPanel, 1);
            page.Children.Add(_menuDetailPanel);
            _menuBody!.Children.Add(page);
        }

    }
}
