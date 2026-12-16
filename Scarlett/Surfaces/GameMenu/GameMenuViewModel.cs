using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Scarlett's menu's model: where it is open (over a game, full screen; or as "Quick access", the card: in a window of
    /// its own beside a game or app that keeps running, or over Home in Scarlett's window; every tab in each), its tabs in
    /// order and the one showing, the cursor on that tab, the Game tab's buttons (Resume, Home, Suspend, Close game; none
    /// over Home), the quick tiles for this device (beside them over a game, the Command Center tab on the card), the
    /// suspended games it offers to switch to, the card's Resume and Recent lists, and the power mode LT / RT step
    /// through. Tabs, buttons, tiles and the card's Game tab sections are entries with IDs and order hints
    /// (<see cref="GameMenuEntries"/>). The settings tabs' cards, the window the menu shows in and how a press moves the
    /// cursor on screen are the view's (GameMenuSurface).
    /// </summary>
    internal sealed class GameMenuViewModel : SurfaceModel
    {
        // Data feeds
        public const string ContextFeed = "gamemenu.context", TabsFeed = "gamemenu.tabs", TabFeed = "gamemenu.tab",
            CursorFeed = "gamemenu.cursor", ActionsFeed = "gamemenu.actions", TilesFeed = "gamemenu.tiles",
            SwitchToFeed = "gamemenu.switch-to", PowerModeFeed = "gamemenu.power-mode",
            SectionsFeed = "gamemenu.game.sections", OpenNowFeed = "gamemenu.open-now", RecentFeed = "gamemenu.recent",
            AppsFeed = "gamemenu.apps";

        // The Game tab's buttons, as ActionsFeed lists them: each is also an action. BackToScarlett is Home's in desktop
        // mode (Quick access on the desktop, Scarlett's window hidden).
        public const string Resume = "gamemenu.resume", Home = "gamemenu.home", Suspend = "gamemenu.suspend", CloseGame = "gamemenu.close-game",
            BackToScarlett = "gamemenu.back-to-scarlett";

        // Actions
        public const string PreviousTab = "gamemenu.tab.previous", NextTab = "gamemenu.tab.next", SelectTab = "gamemenu.tab.select",
            Select = "gamemenu.select", SwitchTo = "gamemenu.switch-to.select", PowerDown = "gamemenu.power.previous",
            PowerUp = "gamemenu.power.next", Close = "gamemenu.close", FullMenu = "gamemenu.full-menu",
            SwitchToRunning = "gamemenu.open-now.running.select", StartRecent = "gamemenu.recent.start";

        // The card's Game tab sections, as SectionsFeed lists them: the view draws each by its ID. OpenNowSection is the
        // list headed "Resume"; EmptySection is the line over Home that says the lists fill up, while all are empty.
        public const string HeaderSection = "header", ActionsSection = "actions", OpenNowSection = "open", RecentSection = "recent",
            AppsSection = "apps", EmptySection = "empty";

        /// <summary>The most games the card's Recent list shows.</summary>
        public const int RecentCap = 4;

        /// <summary>The most apps the card's Apps row shows.</summary>
        public const int AppsCap = 8;

        /// <summary>Where the menu is open, as <see cref="ContextFeed"/> says it.</summary>
        public const string OverGameContext = "game", OverHomeContext = "home", QuickContext = "quick";

        // The quick tiles, as TilesFeed lists them (the Game tab is built from these).
        public const string PowerTile = "power", BrightnessTile = "bright", VolumeTile = "vol", OverlayTile = "ov",
            RsrTile = "rsr", Fsr4Tile = "fsr4", FrameGenTile = "afmf";
        /// <summary>
        /// The card's own tiles on its Command Center tab, after the others, as the Command Center widget has them: the
        /// frame rate limit and the display's refresh rate (whose lists A opens), and beside a game or app desktop controls
        /// (which A turns on or off). Game profile's tile ("profile") is gone: Game preset is a switch above the board
        /// (<see cref="GameMenuEntries.ShowsPresetSwitch"/>), and a board saved with the tile loads without it.
        /// </summary>
        public const string FrameLimitTile = "fps", DesktopControlsTile = "desk", RefreshRateTile = "hz";
        /// <summary>
        /// The player's own Lossless Scaling beside a library game, where it is installed: its frame generation (Off, 2×,
        /// 3×, 4×: A holds the tile, ‹ › picks, A applies), or where Scarlett can't change its settings, its scale shortcut.
        /// On the card's board as it comes, Wide; Normal at the player's choice.
        /// </summary>
        public const string LosslessTile = "lossless";
        /// <summary>
        /// Tiles the Command Center board offers to add (not on it as it comes, CommandCenterBoard.Default): the screen's
        /// resolution and RSR's sharpness, the power drawn now (a readout), CPU boost, the fan mode, the charge limit and
        /// where the performance overlay sits. Each does what its settings row does.
        /// </summary>
        public const string ResolutionTile = "res", RsrSharpnessTile = "sharp", PowerDrawTile = "draw", CpuBoostTile = "boost",
            FanModeTile = "fan", ChargeLimitTile = "charge", OverlayPositionTile = "ovpos";
        /// <summary>
        /// The card's Connections tiles, in place of Windows' quick settings, which Xbox mode doesn't have: Wi-Fi and
        /// Bluetooth (whose lists A opens; on the board as it comes, where the device has the radio), airplane mode (A turns
        /// it on or off) and Windows Settings (A opens the app).
        /// </summary>
        public const string WifiTile = "wifi", BluetoothTile = "bt", AirplaneModeTile = "plane", WindowsSettingsTile = "winset";
        /// <summary>
        /// The built-in controls on or off while another controller is connected (A turns them the other way for that
        /// connection: ExternalControllerSwitch). Offered to add, and shown, only while one is connected.
        /// </summary>
        public const string BuiltInControlsTile = "builtin";
        /// <summary>
        /// Three tiles the board offers to add (none is on it as it comes). Microphone: the default recording device, On
        /// or Muted, and A mutes it or turns it back on; shown while the PC has a recording device. Keyboard: A closes the
        /// card and opens the touch keyboard for the game or app it was beside (or closes a keyboard that is up). Record:
        /// A closes the card and starts recording that game or app with Windows' own recorder (Game Bar's start / stop
        /// recording), or stops the recording that runs; shown while Windows' captures aren't turned off. The last two
        /// act on what is in front, so they aren't offered over Home.
        /// </summary>
        public const string MicrophoneTile = "mic", KeyboardTile = "keyboard", RecordTile = "record";
        /// <summary>
        /// The Discord tiles (docs/discord-integration.md, phase 1), offered to add while Discord is installed, under their
        /// own heading. Discord: A brings Discord's window up, starting Discord if it isn't running or is in the tray.
        /// Discord mute, Discord deafen and Discord overlay: A presses the key the player set in Discord for that keybind
        /// (DiscordRules), once the card has closed; Scarlett can't see whether Discord is muted, so these tiles name the
        /// key they press rather than show a state. The overlay is drawn over the game in front, so its tile isn't offered over Home.
        /// </summary>
        public const string DiscordTile = "discord", DiscordMuteTile = "discordmute", DiscordDeafenTile = "discorddeaf",
            DiscordOverlayTile = "discordov";

        private readonly Func<IEnumerable<SuspendedGame>> _suspended;
        private readonly Func<JsonObject?> _state;
        private readonly Func<bool> _power;
        private readonly Action<string, object?> _press;
        private readonly Func<IEnumerable<QuickRow>> _running, _played;
        private readonly Func<string, bool> _hidden;
        private readonly Func<GameMenuWhere, IReadOnlyList<string>> _pluginTabs;
        private readonly Func<QuickTabArrangement> _arrangement;
        private string _gameKey = "";
        private bool _frontIsApp, _desktop;

        /// <param name="suspended">The games in Quick Resume.</param>
        /// <param name="state">Command Center's state as the menu last read it (null until it has).</param>
        /// <param name="power">Scarlett controls the device's power here.</param>
        /// <param name="press">Does what a button or press does, by its ID (with the game's key for <see cref="SwitchTo"/>,
        /// <see cref="SwitchToRunning"/> and <see cref="StartRecent"/>).</param>
        /// <param name="running">The library games and apps running now (not suspended), for the Resume list.</param>
        /// <param name="played">The library's games and apps with when each was last played, for Recent.</param>
        /// <param name="hidden">A game or app hidden in the library, by its key: Recent leaves it out.</param>
        /// <param name="pluginTabs">The plugins' tabs that show there, by their keys, in order (Plugins.QuickAccessTabs).</param>
        /// <param name="arrangement">The player's order of the tabs and the ones hidden (Settings → In game → Arrange tabs),
        /// read as the menu opens; Scarlett's own when not given.</param>
        public GameMenuViewModel(Func<IEnumerable<SuspendedGame>> suspended, Func<JsonObject?> state, Func<bool> power, Action<string, object?> press,
            Func<IEnumerable<QuickRow>>? running = null, Func<IEnumerable<QuickRow>>? played = null, Func<string, bool>? hidden = null,
            Func<GameMenuWhere, IReadOnlyList<string>>? pluginTabs = null, Func<QuickTabArrangement>? arrangement = null)
        {
            _suspended = suspended;
            _state = state;
            _power = power;
            _press = press;
            _running = running ?? (() => Array.Empty<QuickRow>());
            _played = played ?? (() => Array.Empty<QuickRow>());
            _hidden = hidden ?? (_ => false);
            _pluginTabs = pluginTabs ?? (_ => Array.Empty<string>());
            _arrangement = arrangement ?? (() => QuickTabArrangement.Default);

            AddFeed(ContextFeed, () => Context);
            AddFeed(TabsFeed, () => Tabs);
            AddFeed(TabFeed, () => Tab);
            AddFeed(CursorFeed, () => Cursor);
            AddFeed(ActionsFeed, () => Actions);
            AddFeed(TilesFeed, () => Tiles);
            AddFeed(SwitchToFeed, () => OverHome ? new List<SuspendedGame>() : SwitchTargets(_gameKey));
            AddFeed(PowerModeFeed, () => _state() is { } st && GameMenuState.Bool(st, "scarlett") != false ? GameMenuState.MenuMode(st) : null);
            AddFeed(SectionsFeed, () => Sections);
            AddFeed(OpenNowFeed, () => Card ? OpenNowRows() : new List<QuickRow>());
            AddFeed(RecentFeed, () => Card ? RecentRows() : new List<QuickRow>());
            AddFeed(AppsFeed, () => Card ? AppRows() : new List<QuickRow>());

            // Each of the Game tab's buttons does something only where it is offered (Actions): over Home none is.
            foreach (var entry in GameMenuEntries.Actions)
            {
                var button = entry.Value;
                AddAction(button, _ => Actions.Contains(button) && Press(button));
            }
            // A suspended game: the full menu's Switch to shelf, and the card's Resume list rows (over Home too, where there is
            // no shelf: SwitchToFeed is empty there).
            AddAction(SwitchTo, arg => arg is string key && key.Length > 0 && Press(SwitchTo, key));
            // The Resume list's running rows and Recent's rows are the card's only (beside a game or app, and over Home).
            AddAction(SwitchToRunning, arg => Card && arg is string key && key.Length > 0 && key != _gameKey && Press(SwitchToRunning, key));
            AddAction(StartRecent, arg => Card && arg is string key && key.Length > 0 && key != _gameKey && Press(StartRecent, key));
            AddAction(Close, _ => Press(Close));
            AddAction(FullMenu, _ => Quick && OffersFullMenu && Press(FullMenu));
            AddAction(PreviousTab, _ => SelectInStrip(ScarlettMenu.Next(StripCount, TabIndex, -1)));
            AddAction(NextTab, _ => SelectInStrip(ScarlettMenu.Next(StripCount, TabIndex, +1)));
            // A built-in tab by its MenuTab, or a plugin's by its key.
            AddAction(SelectTab, arg => arg switch
            {
                MenuTab tab => tab != MenuTab.Plugin && Tabs.Contains(tab) && SetTab(tab),
                string key => PluginTabs.Contains(key) && SetPluginTab(key),
                _ => false,
            });
            AddAction(Select, arg =>
            {
                if (arg is not int index || index < 0 || index >= ItemCount) return false;
                Cursor = index;
                return true;
            });
            AddAction(PowerDown, _ => TriggersStepPower && Press(PowerDown));
            AddAction(PowerUp, _ => TriggersStepPower && Press(PowerUp));
        }

        /// <summary>
        /// Open over Home, with no game: the card in Scarlett's window. Its Game tab has only the lists, and power changes
        /// are the defaults.
        /// </summary>
        public bool OverHome { get; private set; }

        /// <summary>
        /// Open as the quick menu (QuickMenu): the card in a window of its own beside a game or app that keeps running.
        /// What is under it may not be a library game (its key is empty then).
        /// </summary>
        public bool Quick { get; private set; }

        /// <summary>
        /// Drawn as the card, "Quick access": beside a game or app (<see cref="Quick"/>) or over Home (<see cref="OverHome"/>).
        /// Its look and content are the same in both (the Game tab's lists, the Command Center tab's tiles, list presses);
        /// what differs is only where it shows and what is in front of it.
        /// </summary>
        public bool Card => Quick || OverHome;

        /// <summary>The quick menu offers the full menu over the game under it (its Full menu row, and Y): QuickMenu.OffersFullMenu.</summary>
        public bool OffersFullMenu { get; private set; }

        /// <summary>Where it is open, as <see cref="ContextFeed"/> says it.</summary>
        public string Context => OverHome ? OverHomeContext : Quick ? QuickContext : OverGameContext;

        /// <summary>
        /// Open as Quick access in desktop mode: Scarlett runs in the background with its window hidden, so Back to
        /// Scarlett stands where Home does.
        /// </summary>
        public bool Desktop => Quick && _desktop;

        /// <summary>
        /// Where it is open, whether over a library game or (beside one only) a library app, and whether in desktop mode:
        /// what its entries' visibility is asked about.
        /// </summary>
        public GameMenuWhere Where => new(Context, _gameKey.Length > 0 && !_frontIsApp, _gameKey.Length > 0 && _frontIsApp, Desktop);

        /// <summary>
        /// Every tab here, by its key, in the order the strip shows them: the built-in ones by their entry IDs
        /// (GameMenuEntries.Tabs) and the plugins' by theirs (docs/plugins.md, "The contribution point"), mixed in the
        /// player's order (QuickTabOrder.Arrange), hidden ones left out. LB / RB walk it. Read as the menu opens, and again
        /// when plugins add or take tabs (<see cref="RefreshPluginTabs"/>).
        /// </summary>
        public IReadOnlyList<string> Strip { get; private set; } = GameMenuEntries.TabsIn(OverGameContext).Select(GameMenuEntries.TabId).ToList();

        /// <summary>The built-in tabs in the strip, in its order.</summary>
        public IReadOnlyList<MenuTab> Tabs { get; private set; } = GameMenuEntries.TabsIn(OverGameContext);

        /// <summary>The tab showing: a built-in one, or <see cref="MenuTab.Plugin"/> while a plugin's (<see cref="PluginTab"/>) shows.</summary>
        public MenuTab Tab { get; private set; }

        /// <summary>The plugins' tabs in the strip, by their keys ("example.session-timer/session"), in its order.</summary>
        public IReadOnlyList<string> PluginTabs { get; private set; } = Array.Empty<string>();

        /// <summary>The plugin tab showing, by its key, while <see cref="Tab"/> is <see cref="MenuTab.Plugin"/>; otherwise null.</summary>
        public string? PluginTab { get; private set; }

        /// <summary>How many tabs the strip has.</summary>
        public int StripCount => Strip.Count;

        /// <summary>The showing tab's key in <see cref="Strip"/>: the plugin tab's, or the built-in tab's entry ID.</summary>
        public string? TabKey => Tab == MenuTab.Plugin ? PluginTab : GameMenuEntries.TabId(Tab);

        /// <summary>The tab's place in the strip, or -1.</summary>
        public int TabIndex
        {
            get
            {
                var key = TabKey;
                if (key == null) return -1;
                for (int i = 0; i < Strip.Count; i++) if (Strip[i] == key) return i;
                return -1;
            }
        }

        /// <summary>Whether the strip's tab at <paramref name="index"/> is the one showing.</summary>
        public bool IsShowing(int index) => index >= 0 && index == TabIndex;

        /// <summary>
        /// The plugins' tabs here again (a plugin started, stopped or added one while the menu is open). A plugin tab that
        /// was showing and is gone gives way to the nearest tab before it that is still there (the strip's first when none
        /// is). True when the strip changed.
        /// </summary>
        public bool RefreshPluginTabs()
        {
            var before = Strip;
            BuildStrip(_builtIns);
            if (Strip.SequenceEqual(before)) return false;
            if (Tab == MenuTab.Plugin && (PluginTab == null || !Strip.Contains(PluginTab)))
            {
                int at = PluginTab == null ? -1 : IndexIn(before, PluginTab);
                string? next = null;
                for (int i = at - 1; i >= 0 && next == null; i--)
                    if (Strip.Contains(before[i])) next = before[i];
                next ??= Strip.Count > 0 ? Strip[0] : null;
                if (next != null) SelectKey(next);
            }
            return true;
        }

        /// <summary>The built-in tabs this place has, in Scarlett's order, as the menu opened.</summary>
        private IReadOnlyList<MenuTab> _builtIns = GameMenuEntries.TabsIn(OverGameContext);

        /// <summary>
        /// The strip from <paramref name="builtIns"/> (the built-in tabs this place has), the plugins' tabs here (their
        /// hidden ones left out before the plugin tab cap, Plugins.QuickAccessTabs) and the player's arrangement, read now.
        /// </summary>
        private void BuildStrip(IReadOnlyList<MenuTab> builtIns)
        {
            _builtIns = builtIns;
            var ids = new List<string>(builtIns.Count);
            foreach (var tab in builtIns) ids.Add(GameMenuEntries.TabId(tab));
            var arrangement = _arrangement();
            var strip = QuickTabOrder.Arrange(ids, _pluginTabs(Where), arrangement.Order, arrangement.Hidden);
            var tabs = new List<MenuTab>(builtIns.Count);
            var plugins = new List<string>();
            foreach (var key in strip)
            {
                if (GameMenuEntries.TabFor(key) is MenuTab tab) tabs.Add(tab);
                else plugins.Add(key);
            }
            Strip = strip;
            Tabs = tabs;
            PluginTabs = plugins;
        }

        /// <summary>Where <paramref name="key"/> is in <paramref name="keys"/>, or -1.</summary>
        private static int IndexIn(IReadOnlyList<string> keys, string key)
        {
            for (int i = 0; i < keys.Count; i++) if (keys[i] == key) return i;
            return -1;
        }

        /// <summary>What has the cursor on the tab: its place among the things that take it, in the order they were built.</summary>
        public int Cursor { get; private set; }

        /// <summary>How many things on the tab take the cursor (as last built).</summary>
        public int ItemCount { get; private set; }

        /// <summary>
        /// The Game tab's buttons, in order: over a game all four; beside a game or app Resume and Home (Back to Scarlett in
        /// its place in desktop mode), and Suspend and Close game over a library game (Close only over a library app:
        /// Quick Resume holds games only); none over Home.
        /// </summary>
        public IReadOnlyList<string> Actions => GameMenuEntries.Pick(GameMenuEntries.Actions, Where);

        /// <summary>
        /// The card's Game tab sections, in order (none elsewhere: the full menu's Game tab is laid out on its own). The
        /// empty line over Home only while every list is empty (<see cref="ListsEmpty"/>).
        /// </summary>
        public IReadOnlyList<string> Sections => SectionsWith(ListsEmpty);

        /// <summary>
        /// <see cref="Sections"/> for a view that has read the lists already and knows whether they are all empty, so
        /// they aren't worked out a second time.
        /// </summary>
        public IReadOnlyList<string> SectionsWith(bool listsEmpty)
        {
            var picked = GameMenuEntries.Pick(GameMenuEntries.Sections, Where);
            return picked.Contains(EmptySection) && !listsEmpty ? picked.Where(id => id != EmptySection).ToList() : picked;
        }

        /// <summary>The card's Resume and Recent lists and its Apps row have nothing in them now.</summary>
        public bool ListsEmpty
        {
            get
            {
                var open = OpenNowRows();
                return open.Count == 0 && RecentRows(open).Count == 0 && AppRows(open).Count == 0;
            }
        }

        /// <summary>The quick tiles the full menu's Game tab (or the card's Command Center tab) was last built with (<see cref="PickTiles"/>).</summary>
        public IReadOnlyList<string> Tiles { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// LT / RT step the power mode where Scarlett controls the power: over a game, on the Game tab; on the card (beside a
        /// game or app, and over Home, where it is the default's), on Command Center (the Performance tab) while the Power
        /// tile is on its board (it shows wherever Scarlett controls the power) and the board isn't being edited.
        /// </summary>
        public bool TriggersStepPower => _power() && (Card
            ? Tab == MenuTab.Performance && !Editing && Board.Any(t => t.Id == PowerTile)
            : Tab == MenuTab.Game);

        /// <summary>
        /// The card's Command Center board: its tiles in order, at their sizes, every one placed (also those that don't show
        /// where the card is now). One board everywhere; the view loads it from the settings and saves it after an edit
        /// (<see cref="TakeBoardChange"/>).
        /// </summary>
        public IReadOnlyList<BoardTile> Board { get; private set; } = CommandCenterBoard.Default;

        /// <summary>
        /// The Command Center board is being edited (Menu on the tab): A picks a tile up, Y resizes it, X removes it, the
        /// panel beside it adds the tiles not on it (<see cref="BoardPanel"/>), Menu or B is done.
        /// </summary>
        public bool Editing { get; private set; }

        /// <summary>The tile picked up while editing (the D-pad moves it through the board), or null.</summary>
        public string? Carried { get; private set; }

        private bool _boardChanged;

        /// <summary>The logical ID of what has the cursor: the tab and the place on it.</summary>
        public string FocusId => Tab == MenuTab.Plugin
            ? $"gamemenu.plugin.{PluginTab}:{Cursor}"
            : $"gamemenu.{Tab.ToString().ToLowerInvariant()}:{Cursor}";

        /// <summary>Opened over a game: every tab, on the Game tab.</summary>
        public void OpenOverGame(string gameKey) => Open(OverGameContext, ScarlettMenu.Opening(home: false), gameKey);

        /// <summary>
        /// Opened over Home: the card with every tab, on <paramref name="asked"/> when the menu there has it, otherwise where
        /// it opens (<see cref="ScarlettMenu.Opening"/>: the Game tab and its lists).
        /// </summary>
        public void OpenOverHome(MenuTab? asked)
        {
            Open(OverHomeContext, ScarlettMenu.Opening(home: true), "");
            if (asked is MenuTab tab && Tabs.Contains(tab))
            {
                Tab = tab;
                PluginTab = null;
            }
        }

        /// <summary>
        /// Opened as the quick menu (Quick access), over <paramref name="gameKey"/> (empty: not in the library): its tabs,
        /// on <see cref="QuickMenu.Opening"/> (the Game tab, the cursor on Resume). <paramref name="fullMenu"/>: it offers
        /// the full menu over that game. <paramref name="app"/>: the key is a library app's, not a game's.
        /// <paramref name="desktop"/>: in desktop mode (<see cref="Desktop"/>).
        /// </summary>
        public void OpenQuick(string gameKey, bool fullMenu, bool app = false, bool desktop = false)
        {
            Open(QuickContext, QuickMenu.Opening, gameKey);
            _frontIsApp = app && gameKey.Length > 0; // after Open, which starts over a game
            _desktop = desktop;
            OffersFullMenu = fullMenu;
        }

        /// <summary>The tour's preview: the menu as it is over a game, on the Game tab.</summary>
        public void Preview(string gameKey) => Open(OverGameContext, MenuTab.Game, gameKey);

        /// <summary>The menu closed: it is over neither until it opens again.</summary>
        public void Closed()
        {
            OverHome = false;
            Quick = false;
            OffersFullMenu = false;
            _gameKey = "";
            _frontIsApp = false;
            _desktop = false;
            StopEditing();
        }

        /// <summary>The tab's rows were built with <paramref name="count"/> things that take the cursor: it stays where it was, within them.</summary>
        public void ItemsBuilt(int count)
        {
            ItemCount = count;
            Cursor = Math.Clamp(Cursor, 0, Math.Max(0, count - 1));
        }

        /// <summary>
        /// The quick tiles, in order (<see cref="TilesFor"/>), kept as the ones the tab was built with. In
        /// <paramref name="context"/>: over a game (the full menu's Game tab, the default), or on the card's Command Center
        /// tab (<see cref="QuickContext"/>, <see cref="OverHomeContext"/>), which has the widget's tiles too.
        /// </summary>
        public IReadOnlyList<string> PickTiles(GameMenuDevice device, string context = OverGameContext)
        {
            var ids = TilesFor(device, context);
            Tiles = ids;
            return ids;
        }

        /// <summary>
        /// The quick tiles for <paramref name="device"/>, in order: Power (where Scarlett controls it), Brightness (where
        /// the device has a screen whose brightness is reported), Volume and Overlay always, then the graphics driver's
        /// RSR, FSR 4.1 and AFMF where it has them. A living-room PC has neither brightness nor those (it may have any
        /// graphics card). The card's Command Center tab (<paramref name="context"/> quick or home) adds, as the widget has
        /// them, the frame rate limit (where Scarlett controls the power and the driver has one) and the refresh rate;
        /// beside a game or app also desktop controls (while there is an app or game to turn them on for). Over Home there
        /// is nothing in front for it. The card also offers tiles that are
        /// only on its board when added (<see cref="ResolutionTile"/> and the others): the card draws its board
        /// (<see cref="PickBoard"/>), not this list.
        /// </summary>
        public static IReadOnlyList<string> TilesFor(GameMenuDevice device, string context) =>
            GameMenuEntries.Pick(GameMenuEntries.Tiles, new GameMenuTileContext(device, context)).Select(t => t.Id).ToList();

        /// <summary>The board as saved (CommandCenterBoard.Load has resolved it): nothing to save until it is edited.</summary>
        public void LoadBoard(IReadOnlyList<BoardTile> board)
        {
            Board = board;
            _boardChanged = false;
        }

        /// <summary>
        /// The card's Command Center tiles: those of <see cref="Board"/> that show on <paramref name="device"/> in
        /// <paramref name="context"/> (quick or home), in order with their sizes, kept as the ones the tab was built with
        /// (<see cref="Tiles"/>, their IDs).
        /// </summary>
        public IReadOnlyList<BoardTile> PickBoard(GameMenuDevice device, string context)
        {
            var shown = CommandCenterBoard.Shown(Board, device, context);
            Tiles = shown.Select(t => t.Id).ToList();
            return shown;
        }

        /// <summary>
        /// The state says whether the microphone is muted (CommandCenterBridge.Snapshot): only on the card, where the
        /// Microphone tile shows, and only while that tile is on its board or the board is being edited (the panel offers
        /// the tile, and one added there must work at once). Someone who never adds it has the microphone read only there.
        /// </summary>
        public bool ReadsMicrophone => Card && OnBoardOrOffered(MicrophoneTile);

        /// <summary>
        /// Windows is asked whether it records games (GameCapture.Available), for the Record tile: only beside a game or
        /// app, where that tile shows, and only while it is on the board or the board is being edited.
        /// </summary>
        public bool ReadsCapture => Quick && OnBoardOrOffered(RecordTile);

        /// <summary>
        /// Whether Discord is installed is looked at (DiscordClient.Installed, a few folder reads), for the Discord tiles:
        /// only on the card, and only while one of them is on its board or the board is being edited.
        /// </summary>
        public bool ReadsDiscord => Card && (Editing || Board.Any(t => t.Id is DiscordTile or DiscordMuteTile or DiscordDeafenTile or DiscordOverlayTile));

        private bool OnBoardOrOffered(string id) => Editing || Board.Any(t => t.Id == id);

        /// <summary>Start editing the board: only on the card's Command Center tab. Nothing is picked up.</summary>
        public bool StartEditing()
        {
            if (!Card || Tab != MenuTab.Performance) return false;
            Editing = true;
            Carried = null;
            return true;
        }

        /// <summary>
        /// While the board is edited, the panel beside it: every tile not on the board that shows on
        /// <paramref name="device"/> in <paramref name="context"/>, under its heading (CommandCenterBoard.PanelGroups).
        /// Nothing while it isn't.
        /// </summary>
        public IReadOnlyList<TileGroup> BoardPanel(GameMenuDevice device, string context) =>
            Editing ? CommandCenterBoard.PanelGroups(Board, device, context) : Array.Empty<TileGroup>();

        /// <summary>Done editing: a tile picked up is dropped where it is.</summary>
        public void StopEditing()
        {
            Editing = false;
            Carried = null;
        }

        /// <summary>While editing: pick <paramref name="id"/> up (a tile on the board), or drop what is picked up (null).</summary>
        public bool Carry(string? id)
        {
            if (!Editing || (id != null && !Board.Any(t => t.Id == id))) return false;
            Carried = id;
            return true;
        }

        /// <summary>
        /// While editing: the board after <paramref name="edit"/> (one of CommandCenterBoard's edits). True when it changed;
        /// a picked-up tile that is no longer on it is let go.
        /// </summary>
        public bool EditBoard(Func<IReadOnlyList<BoardTile>, IReadOnlyList<BoardTile>> edit)
        {
            if (!Editing) return false;
            var next = edit(Board);
            if (ReferenceEquals(next, Board) || next.SequenceEqual(Board)) return false;
            Board = next;
            _boardChanged = true;
            if (Carried != null && !Board.Any(t => t.Id == Carried)) Carried = null;
            return true;
        }

        /// <summary>The board, once, when it has been edited since it was loaded or last taken (for the view to save); else null.</summary>
        public IReadOnlyList<BoardTile>? TakeBoardChange()
        {
            if (!_boardChanged) return null;
            _boardChanged = false;
            return Board;
        }

        /// <summary>The suspended games the Game tab offers to switch to: every one but <paramref name="gameKey"/>'s, once each, the latest first.</summary>
        public List<SuspendedGame> SwitchTargets(string gameKey) =>
            _suspended().Where(x => x.Key != gameKey).GroupBy(x => x.Key).Select(x => x.First()).OrderByDescending(x => x.At).ToList();

        /// <summary>The card's Resume list as the feeds give it now (<see cref="OpenNow"/>), without what is in front (nothing over Home).</summary>
        public List<QuickRow> OpenNowRows() => OpenNow(_running(), _suspended(), _gameKey);

        /// <summary>The card's Recent list as the feeds give it now (<see cref="Recent"/>): games only, apps have their own row.</summary>
        public List<QuickRow> RecentRows() => RecentRows(OpenNowRows());

        /// <summary><see cref="RecentRows()"/> for a caller that has <see cref="OpenNowRows"/> already (what is open isn't recent).</summary>
        public List<QuickRow> RecentRows(IReadOnlyList<QuickRow> open) =>
            Recent(_played().Where(r => r.Kind == QuickRowKind.Game), _hidden, open.Select(r => r.Id), _gameKey);

        /// <summary>
        /// The card's Apps row as the feeds give it now: the library's apps used lately that aren't open, the latest
        /// first, up to <see cref="AppsCap"/> (<see cref="Recent"/>, of the apps).
        /// </summary>
        public List<QuickRow> AppRows() => AppRows(OpenNowRows());

        /// <summary><see cref="AppRows()"/> for a caller that has <see cref="OpenNowRows"/> already.</summary>
        public List<QuickRow> AppRows(IReadOnlyList<QuickRow> open) =>
            Recent(_played().Where(r => r.Kind == QuickRowKind.App), _hidden, open.Select(r => r.Id), _gameKey, AppsCap);

        /// <summary>
        /// The card's three lists at once, the same as <see cref="OpenNowRows"/>, <see cref="RecentRows(IReadOnlyList{QuickRow})"/>
        /// and <see cref="AppRows(IReadOnlyList{QuickRow})"/> give them, with the library's played games and apps read once
        /// for both of the last two (reading them goes through the whole library, and the card is built as it opens).
        /// </summary>
        public (List<QuickRow> Open, List<QuickRow> Recent, List<QuickRow> Apps) Lists()
        {
            var open = OpenNowRows();
            var played = _played().ToList();
            var openKeys = open.Select(r => r.Id).ToList();
            return (open,
                Recent(played.Where(r => r.Kind == QuickRowKind.Game), _hidden, openKeys, _gameKey),
                Recent(played.Where(r => r.Kind == QuickRowKind.App), _hidden, openKeys, _gameKey, AppsCap));
        }

        /// <summary>
        /// What is open now, for Quick access's Resume list: the <paramref name="running"/> games and apps (by name),
        /// then the <paramref name="suspended"/> games (latest suspended first), each once, without <paramref name="front"/>
        /// (what Quick access is over: it is the header). A game both running and suspended is the suspended one.
        /// </summary>
        public static List<QuickRow> OpenNow(IEnumerable<QuickRow> running, IEnumerable<SuspendedGame> suspended, string front)
        {
            var frozen = suspended.Where(s => s.Key.Length > 0 && s.Key != front).GroupBy(s => s.Key).Select(g => g.OrderByDescending(s => s.At).First())
                .OrderByDescending(s => s.At).ToList();
            var frozenKeys = frozen.Select(s => s.Key).ToHashSet();
            var rows = running.Where(r => r.Id.Length > 0 && r.Id != front && !frozenKeys.Contains(r.Id)).DistinctBy(r => r.Id)
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(r => r with { State = QuickRowState.Running })
                .ToList();
            rows.AddRange(frozen.Select(s => new QuickRow(s.Key, s.Name, QuickRowKind.Game, QuickRowState.Suspended, s.At)));
            return rows;
        }

        /// <summary>
        /// What was played recently and isn't open, for Quick access's Recent list: of <paramref name="played"/> (games
        /// and apps with when each was last played), those played at all, not hidden, not <paramref name="open"/> (running
        /// or suspended) and not <paramref name="front"/>, newest first, at most <paramref name="cap"/>.
        /// </summary>
        public static List<QuickRow> Recent(IEnumerable<QuickRow> played, Func<string, bool> hidden, IEnumerable<string> open, string front, int cap = RecentCap)
        {
            var openKeys = open.ToHashSet();
            return played.Where(r => r.At != null && r.Id.Length > 0 && r.Id != front && !openKeys.Contains(r.Id) && !hidden(r.Id))
                .DistinctBy(r => r.Id)
                .OrderByDescending(r => r.At)
                .Take(Math.Max(0, cap))
                .Select(r => r with { State = QuickRowState.None })
                .ToList();
        }

        /// <summary>
        /// Of <paramref name="library"/> (in its order), the first entry for each of <paramref name="ids"/> by
        /// <paramref name="keyOf"/>, read in one pass that stops once every one is found: what the card's rows need of the
        /// library, without a dictionary of the whole of it built each time the card opens. An ID with no entry is left out.
        /// </summary>
        public static Dictionary<string, T> EntriesFor<T>(IEnumerable<T> library, Func<T, string> keyOf, IEnumerable<string> ids)
        {
            var wanted = new HashSet<string>(ids);
            var found = new Dictionary<string, T>(wanted.Count);
            if (wanted.Count == 0) return found;
            foreach (var entry in library)
            {
                string key = keyOf(entry);
                if (wanted.Contains(key) && found.TryAdd(key, entry) && found.Count == wanted.Count) break;
            }
            return found;
        }

        private void Open(string context, MenuTab tab, string gameKey)
        {
            OverHome = context == OverHomeContext;
            Quick = context == QuickContext;
            OffersFullMenu = false;
            _gameKey = gameKey;
            _frontIsApp = false;
            _desktop = false;
            BuildStrip(GameMenuEntries.Pick(GameMenuEntries.Tabs, Where));
            PluginTab = null;
            Tab = tab;
            // The tab asked for, or the strip's first when it is hidden or this place doesn't have it.
            var open = TabToOpen(Strip, GameMenuEntries.TabId(tab));
            if (GameMenuEntries.TabFor(open) is MenuTab builtIn) Tab = builtIn;
            else
            {
                Tab = MenuTab.Plugin;
                PluginTab = open;
            }
            Cursor = 0;
            StopEditing();
        }

        /// <summary>
        /// The tab to open on: <paramref name="asked"/> when it is among <paramref name="tabs"/>, otherwise the first of
        /// them, so a context that leaves out the tab it would open on (a theme's or a plugin's tabs, later) still opens
        /// on one it has.
        /// </summary>
        public static MenuTab TabToOpen(IReadOnlyList<MenuTab> tabs, MenuTab asked) =>
            tabs.Count == 0 || tabs.Contains(asked) ? asked : tabs[0];

        /// <summary>
        /// The tab to open on, by key: <paramref name="asked"/> when it is in <paramref name="strip"/>, otherwise the
        /// strip's first (which may be a plugin's), so a tab the player hid, or one this place doesn't have, opens on one
        /// it has. With no tabs at all the asked one stays.
        /// </summary>
        public static string TabToOpen(IReadOnlyList<string> strip, string asked) =>
            strip.Count == 0 || strip.Contains(asked) ? asked : strip[0];

        private bool SetTab(MenuTab tab)
        {
            Tab = tab;
            PluginTab = null;
            Cursor = 0;
            StopEditing();
            return true;
        }

        private bool SetPluginTab(string key)
        {
            Tab = MenuTab.Plugin;
            PluginTab = key;
            Cursor = 0;
            StopEditing();
            return true;
        }

        private bool SelectInStrip(int index)
        {
            if (index < 0 || index >= StripCount) return false;
            return SelectKey(Strip[index]);
        }

        /// <summary>The strip's tab by its key: a built-in one by its entry ID, otherwise a plugin's.</summary>
        private bool SelectKey(string key) =>
            GameMenuEntries.TabFor(key) is MenuTab tab ? SetTab(tab) : SetPluginTab(key);

        private bool Press(string id, object? argument = null)
        {
            _press(id, argument);
            return true;
        }
    }

    /// <summary>What the device has, for the quick tiles (<see cref="GameMenuViewModel.PickTiles"/>).</summary>
    /// <param name="Power">Scarlett controls the device's power.</param>
    /// <param name="LivingRoom">A living-room PC.</param>
    /// <param name="Brightness">Command Center reports the screen's brightness (or hasn't reported yet).</param>
    /// <param name="Rsr">The graphics driver has Radeon Super Resolution.</param>
    /// <param name="Fsr4">The graphics driver has FSR 4.1 upscaling.</param>
    /// <param name="FrameGen">The graphics driver has frame generation (AFMF).</param>
    /// <param name="FrameLimit">The graphics driver has a frame rate limit (or Command Center hasn't reported yet).</param>
    /// <param name="GamePreset">A library game is in front that can have its own settings (Game preset): presets are in force here (GamePresets.InForceHere).</param>
    /// <param name="DesktopControls">There is an app or game in front that desktop controls can be turned on or off for.</param>
    /// <param name="CpuBoost">Command Center reports CPU boost (or hasn't reported yet).</param>
    /// <param name="FanMode">The device's fans can be set (Handheld.Thermal).</param>
    /// <param name="Lossless">The player's own Lossless Scaling is installed.</param>
    /// <param name="LibraryGame">A library game is in front (what Lossless Scaling's tile acts on).</param>
    /// <param name="Wifi">The device has a Wi-Fi radio (or its radios haven't been read yet).</param>
    /// <param name="Bluetooth">The device has a Bluetooth radio (or its radios haven't been read yet).</param>
    /// <param name="OtherController">Another controller is connected, and the device has built-in controls Scarlett can switch off for it.</param>
    /// <param name="Microphone">Windows has a default recording device (or Command Center hasn't reported yet).</param>
    /// <param name="Capture">Windows' own recorder can be used: its captures aren't turned off (GameCapture.Available).</param>
    /// <param name="Discord">The player's Discord app is installed (DiscordClient.Installed).</param>
    internal sealed record GameMenuDevice(bool Power, bool LivingRoom, bool Brightness, bool Rsr, bool Fsr4, bool FrameGen,
        bool FrameLimit = false, bool GamePreset = false, bool DesktopControls = false, bool CpuBoost = false, bool FanMode = false,
        bool Lossless = false, bool LibraryGame = false, bool Wifi = false, bool Bluetooth = false, bool OtherController = false,
        bool Microphone = false, bool Capture = false, bool Discord = false);

    /// <summary>
    /// Where the menu is open (<see cref="GameMenuViewModel.Context"/>), whether over a library game, whether over a
    /// library app (Quick access only), and whether in desktop mode (Quick access only: <see cref="GameMenuViewModel.Desktop"/>).
    /// </summary>
    internal sealed record GameMenuWhere(string Context, bool HasGame, bool HasApp = false, bool Desktop = false);

    /// <summary>A row of the card's Resume and Recent lists: a game or an app.</summary>
    internal enum QuickRowKind { Game, App }

    /// <summary>What a row of Quick access's lists is: running, suspended, or neither (a Recent row).</summary>
    internal enum QuickRowState { None, Running, Suspended }

    /// <summary>
    /// One game or app in Quick access's Resume or Recent list.
    /// </summary>
    /// <param name="Id">The game's or app's library key.</param>
    /// <param name="Name">Its name.</param>
    /// <param name="Kind">A game or an app.</param>
    /// <param name="State">Running or Suspended (the Resume list), None (Recent).</param>
    /// <param name="At">When it was suspended (a suspended row), or last played (a Recent row); null when not known.</param>
    internal sealed record QuickRow(string Id, string Name, QuickRowKind Kind, QuickRowState State, DateTime? At);

    /// <summary>
    /// What a quick tile's visibility is asked about: the device, and where the menu is open
    /// (<see cref="GameMenuViewModel.Context"/>): over a game, the full menu's Game tab; quick or home, the card's Command Center tab.
    /// </summary>
    internal sealed record GameMenuTileContext(GameMenuDevice Device, string Context)
    {
        /// <summary>For the card's Command Center tab (beside a game or app, or over Home).</summary>
        public bool Card => Context is GameMenuViewModel.QuickContext or GameMenuViewModel.OverHomeContext;

        /// <summary>For the card beside a game or app: something is in front for Game preset and desktop controls.</summary>
        public bool Beside => Context == GameMenuViewModel.QuickContext;
    }

    /// <summary>
    /// One of the menu's built-in entries: a tab, a Game tab button or a quick tile. Shaped as a contribution on the
    /// contribution registry is (HostApi.Contribution): a stable ID, what it carries, an order hint (lower first, a
    /// hundred apart) and when it shows, so a contribution point (gamemenu.tile, later) can take the built-ins over as
    /// they are.
    /// </summary>
    internal sealed record GameMenuEntry<TValue, TContext>(string Id, TValue Value, int Order, Func<TContext, bool>? Visible = null)
    {
        public bool Shows(TContext context) => Visible?.Invoke(context) ?? true;
    }

    /// <summary>
    /// The menu's built-in entries, registered in this one place: its tabs (by context), the Game tab's buttons and the
    /// quick tiles, each with its ID, order hint and visibility. The view draws what <see cref="Pick"/> returns, in
    /// that order; nothing else lists them. No XAML: linked into the tests.
    /// </summary>
    internal static class GameMenuEntries
    {
        private static bool NotOverHome(GameMenuWhere w) => w.Context != GameMenuViewModel.OverHomeContext;

        /// <summary>
        /// The tabs, in every context: Game (over Home only the card's lists: no game is in front), Achievements (the card's,
        /// beside a library game: where Scarlett isn't in front to pop one up), Performance (named
        /// Command Center on the card), Controller and System (power, sleep, Settings), last at the far end from the game.
        /// Their IDs are the focus ID's names.
        /// </summary>
        public static readonly IReadOnlyList<GameMenuEntry<MenuTab, GameMenuWhere>> Tabs = new GameMenuEntry<MenuTab, GameMenuWhere>[]
        {
            new("game", MenuTab.Game, 0),
            new("achievements", MenuTab.Achievements, 100, w => w.Context != GameMenuViewModel.OverHomeContext && w.HasGame),
            new("performance", MenuTab.Performance, 200),
            new("controller", MenuTab.Controller, 300),
            new("system", MenuTab.System, 400),
        };

        /// <summary>
        /// The Game tab's buttons: none over Home, where no game is in front; elsewhere Resume and Home, and Suspend and Close game only over a library
        /// game (Quick access can be over any app); Close also over a library app (Quick access), which Quick Resume
        /// doesn't hold, so it has no Suspend. In desktop mode Back to Scarlett takes Home's place (and order hint):
        /// Scarlett's window is hidden, and going back to it means entering Xbox mode again.
        /// </summary>
        public static readonly IReadOnlyList<GameMenuEntry<string, GameMenuWhere>> Actions = new GameMenuEntry<string, GameMenuWhere>[]
        {
            new(GameMenuViewModel.Resume, GameMenuViewModel.Resume, 0, NotOverHome),
            new(GameMenuViewModel.Home, GameMenuViewModel.Home, 100, w => NotOverHome(w) && !w.Desktop),
            new(GameMenuViewModel.BackToScarlett, GameMenuViewModel.BackToScarlett, 100, w => NotOverHome(w) && w.Desktop),
            new(GameMenuViewModel.Suspend, GameMenuViewModel.Suspend, 200, w => NotOverHome(w) && w.HasGame),
            new(GameMenuViewModel.CloseGame, GameMenuViewModel.CloseGame, 300, w => NotOverHome(w) && (w.HasGame || w.HasApp)),
        };

        private static bool InQuick(GameMenuWhere w) => w.Context == GameMenuViewModel.QuickContext;
        private static bool OnCard(GameMenuWhere w) => w.Context is GameMenuViewModel.QuickContext or GameMenuViewModel.OverHomeContext;
        private static bool OverHome(GameMenuWhere w) => w.Context == GameMenuViewModel.OverHomeContext;

        /// <summary>
        /// The card's Game tab sections, top to bottom: the header (what it is over) and the actions beside a game or app
        /// only; Resume (running and suspended games and apps: the ID stays "open"), Recent (games played lately, not open)
        /// and Apps (apps used lately, not open, side by side) on the card wherever it is; and over Home, where nothing
        /// else is on the tab, a line saying the lists fill up (the model leaves it out while any has rows:
        /// GameMenuViewModel.Sections). A list with nothing in it is left out where it is drawn.
        /// </summary>
        public static readonly IReadOnlyList<GameMenuEntry<string, GameMenuWhere>> Sections = new GameMenuEntry<string, GameMenuWhere>[]
        {
            new(GameMenuViewModel.HeaderSection, GameMenuViewModel.HeaderSection, 0, InQuick),
            new(GameMenuViewModel.ActionsSection, GameMenuViewModel.ActionsSection, 100, InQuick),
            new(GameMenuViewModel.OpenNowSection, GameMenuViewModel.OpenNowSection, 200, OnCard),
            new(GameMenuViewModel.RecentSection, GameMenuViewModel.RecentSection, 300, OnCard),
            new(GameMenuViewModel.AppsSection, GameMenuViewModel.AppsSection, 400, OnCard),
            new(GameMenuViewModel.EmptySection, GameMenuViewModel.EmptySection, 500, OverHome),
        };

        /// <summary>
        /// The quick tiles (<see cref="GameMenuViewModel.TilesFor"/> says when each shows), each carrying what it is
        /// (<see cref="GameMenuTile"/>: whether it is a slider, its size when added to the card's board, the heading the
        /// board's edit panel lists it under). The full menu's Game tab shows them in this order; the card's Command Center
        /// tab is a board of them in the player's order (CommandCenterBoard), and while it is edited its panel offers every
        /// one not on it that shows there (CommandCenterBoard.PanelGroups).
        /// </summary>
        public static readonly IReadOnlyList<GameMenuEntry<GameMenuTile, GameMenuTileContext>> Tiles = new GameMenuEntry<GameMenuTile, GameMenuTileContext>[]
        {
            Tile(GameMenuViewModel.PowerTile, TileCategory.Performance, 0, c => c.Device.Power, size: TileSize.Wide),
            Tile(GameMenuViewModel.BrightnessTile, TileCategory.Display, 100, c => c.Device.Brightness && !c.Device.LivingRoom, slider: true),
            Tile(GameMenuViewModel.VolumeTile, TileCategory.System, 200, slider: true),
            Tile(GameMenuViewModel.OverlayTile, TileCategory.Overlay, 300),
            Tile(GameMenuViewModel.RsrTile, TileCategory.Graphics, 400, c => c.Device.Rsr && !c.Device.LivingRoom),
            Tile(GameMenuViewModel.Fsr4Tile, TileCategory.Graphics, 500, c => c.Device.Fsr4 && !c.Device.LivingRoom),
            Tile(GameMenuViewModel.FrameGenTile, TileCategory.Graphics, 600, c => c.Device.FrameGen && !c.Device.LivingRoom),
            // The card's Command Center tab only. The frame rate limit is one of the full menu's Performance rows, wherever
            // the driver has one (on a PC without power control too: it follows Game preset there as well).
            Tile(GameMenuViewModel.FrameLimitTile, TileCategory.Performance, 700, c => c.Card && c.Device.FrameLimit),
            // The player's own Lossless Scaling, beside a library game only (it acts on the game in front).
            Tile(GameMenuViewModel.LosslessTile, TileCategory.Graphics, 800, c => c.Beside && c.Device.Lossless && c.Device.LibraryGame, size: TileSize.Wide),
            // Desktop controls are about what is in front: not over Home.
            Tile(GameMenuViewModel.DesktopControlsTile, TileCategory.System, 900, c => c.Beside && c.Device.DesktopControls),
            Tile(GameMenuViewModel.RefreshRateTile, TileCategory.Display, 1000, c => c.Card),
            // The card's board only, when added: each a settings row of the full menu's Performance or System tab, where
            // the device has it.
            Tile(GameMenuViewModel.ResolutionTile, TileCategory.Display, 1100, c => c.Card),
            Tile(GameMenuViewModel.RsrSharpnessTile, TileCategory.Graphics, 1200, c => c.Card && c.Device.Rsr && !c.Device.LivingRoom, slider: true),
            Tile(GameMenuViewModel.PowerDrawTile, TileCategory.Performance, 1300, c => c.Card && c.Device.Power),
            Tile(GameMenuViewModel.CpuBoostTile, TileCategory.Performance, 1400, c => c.Card && c.Device.Power && c.Device.CpuBoost),
            Tile(GameMenuViewModel.FanModeTile, TileCategory.Performance, 1500, c => c.Card && c.Device.Power && c.Device.FanMode),
            Tile(GameMenuViewModel.ChargeLimitTile, TileCategory.System, 1600, c => c.Card && c.Device.Power),
            Tile(GameMenuViewModel.OverlayPositionTile, TileCategory.Overlay, 1700, c => c.Card),
            // In place of Windows' quick settings, on the card only: each radio's tile where the device has it, airplane
            // mode where it has either, and Windows Settings everywhere.
            Tile(GameMenuViewModel.WifiTile, TileCategory.Connections, 1800, c => c.Card && c.Device.Wifi),
            Tile(GameMenuViewModel.BluetoothTile, TileCategory.Connections, 1900, c => c.Card && c.Device.Bluetooth),
            Tile(GameMenuViewModel.AirplaneModeTile, TileCategory.Connections, 2000, c => c.Card && (c.Device.Wifi || c.Device.Bluetooth)),
            Tile(GameMenuViewModel.WindowsSettingsTile, TileCategory.Connections, 2100, c => c.Card),
            // On the card only, while another controller is connected and the device has built-in controls to switch.
            Tile(GameMenuViewModel.BuiltInControlsTile, TileCategory.System, 2200, c => c.Card && c.Device.OtherController),
            // On the card only, when added. The microphone is the device's, so over Home too, while there is one to mute.
            Tile(GameMenuViewModel.MicrophoneTile, TileCategory.System, 2300, c => c.Card && c.Device.Microphone),
            // The touch keyboard and Windows' recorder are for the game or app in front: not over Home. The recorder only
            // where Windows' captures are on.
            Tile(GameMenuViewModel.KeyboardTile, TileCategory.System, 2400, c => c.Beside),
            Tile(GameMenuViewModel.RecordTile, TileCategory.System, 2500, c => c.Beside && c.Device.Capture),
            // On the card only, when added, while Discord is installed: Discord itself and its mute and deafen keybinds
            // wherever the card is; its overlay beside a game or app only, which it is drawn over.
            Tile(GameMenuViewModel.DiscordTile, TileCategory.Discord, 2600, c => c.Card && c.Device.Discord),
            Tile(GameMenuViewModel.DiscordMuteTile, TileCategory.Discord, 2700, c => c.Card && c.Device.Discord),
            Tile(GameMenuViewModel.DiscordDeafenTile, TileCategory.Discord, 2800, c => c.Card && c.Device.Discord),
            Tile(GameMenuViewModel.DiscordOverlayTile, TileCategory.Discord, 2900, c => c.Beside && c.Device.Discord),
        };

        private static GameMenuEntry<GameMenuTile, GameMenuTileContext> Tile(string id, TileCategory category, int order, Func<GameMenuTileContext, bool>? visible = null,
            bool slider = false, TileSize size = TileSize.Normal) =>
            new(id, new GameMenuTile(id, slider, size, category), order, visible);

        /// <summary>What the entries that show in <paramref name="context"/> carry, by order hint (equal hints in the order listed).</summary>
        public static IReadOnlyList<TValue> Pick<TValue, TContext>(IReadOnlyList<GameMenuEntry<TValue, TContext>> entries, TContext context) =>
            entries.Where(e => e.Shows(context)).OrderBy(e => e.Order).Select(e => e.Value).ToList();

        /// <summary>The tabs in a context (<see cref="GameMenuViewModel.OverGameContext"/> and the others), over a library game.</summary>
        public static IReadOnlyList<MenuTab> TabsIn(string context) => Pick(Tabs, new GameMenuWhere(context, true));

        /// <summary>A built-in tab's key in the strip and the player's saved order: its entry ID ("game", "system").</summary>
        public static string TabId(MenuTab tab)
        {
            foreach (var entry in Tabs) if (entry.Value == tab) return entry.Id;
            return tab.ToString().ToLowerInvariant();
        }

        /// <summary>The built-in tab whose entry ID is <paramref name="key"/>, or null (a plugin tab's key).</summary>
        public static MenuTab? TabFor(string key)
        {
            foreach (var entry in Tabs) if (entry.Id == key) return entry.Value;
            return null;
        }

        /// <summary>
        /// The Game preset switch at the top of the card's Command Center tab, above the board and not one of its tiles:
        /// beside a library game (Quick access, not over Home), where presets are in force (<see cref="GameMenuDevice.GamePreset"/>:
        /// Scarlett controls performance, or the PC has no power control and a preset holds its display and frame rate limit).
        /// </summary>
        public static bool ShowsPresetSwitch(GameMenuTileContext context) => context.Beside && context.Device.GamePreset;
    }

    /// <summary>
    /// Command Center's state as the menu reads it (CommandCenterBridge.Snapshot): typed reads of its JSON, and the power
    /// mode with the limit it stands for. The menu's rows and tiles read it by these names.
    /// </summary>
    internal static class GameMenuState
    {
        // The power modes, for their names: Windows (no limit of Scarlett's) is still named when a saved setting has it,
        // but the menu offers only the others (MenuModeChoices; LT / RT step through the same, QuickModes).
        public static readonly (string Id, int Watts, string Key)[] MenuModes = { ("windows", 0, "Windows"), ("silent", 13, "Silent"), ("perf", 17, "Performance"), ("turbo", 25, "Turbo"), ("manual", -1, "Manual") };
        public static readonly (string Id, int Watts, string Key)[] MenuModeChoices = MenuModes.Where(m => m.Id != "windows").ToArray();
        public static readonly string[] QuickModes = MenuModeChoices.Select(m => m.Id).ToArray();

        public static double? Num(JsonObject? o, string key)
        {
            if (o?[key] is not JsonValue v) return null;
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return l;
            return null;
        }

        /// <summary>
        /// A switch tile's press, for a tile that shows <paramref name="now"/>: <paramref name="send"/> sends the command
        /// for the other value and says why it wasn't done (null when it was, as CommandCenterBridge.Run does). The value
        /// the tile shows from now on, or null when the command was refused (a theme preview holds every change back) or
        /// failed: the tile then keeps the value it has.
        /// </summary>
        public static bool? Toggled(bool now, Func<bool, string?> send) => send(!now) == null ? !now : null;

        public static JsonObject Sub(JsonObject st, string key) => st[key] as JsonObject ?? (JsonObject)(st[key] = new JsonObject());
        public static bool? Bool(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        public static string? Str(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        public static JsonObject? Obj(JsonObject? o, string key) => o?[key] as JsonObject;

        public static string MenuSource(JsonObject st) => Str(st, "src") ?? "battery";

        /// <summary>
        /// Game preset is on for the running game, as the state says ("preset"); a state without it (from before Game
        /// preset) says it by the game having power limits of its own, as Game profile did.
        /// </summary>
        public static bool MenuPresetOn(JsonObject st)
        {
            if (Bool(Obj(st, "preset"), "on") is bool on) return on;
            var g = Obj(Obj(st, "watts"), "game");
            return g != null && ((Num(g, "battery") ?? -1) >= 0 || (Num(g, "plugged") ?? -1) >= 0);
        }

        public static int MenuWatts(JsonObject st)
        {
            var w = Obj(st, "watts");
            var src = MenuSource(st);
            if (MenuPresetOn(st) && Num(Obj(w, "game"), src) is double gw && gw >= 0) return (int)gw;
            return (int)(Num(Obj(w, "default"), src) ?? 0);
        }

        public static bool MenuManual(JsonObject st)
        {
            var man = Obj(Obj(st, "watts"), "manual");
            var scope = Obj(st, "game") != null && MenuPresetOn(st) ? "game" : "default";
            return Bool(Obj(man, scope), MenuSource(st)) == true;
        }

        /// <summary>
        /// The profile the menu's power changes go to: "game" when the state has a running game with Game preset on,
        /// otherwise "default" (as <see cref="MenuManual"/> and the "watts" command pick it).
        /// </summary>
        public static string MenuScope(JsonObject st) => Obj(st, "game") != null && MenuPresetOn(st) ? "game" : "default";

        /// <summary>
        /// The way of control of the profile in use on the power source in use (state "watts"."way", resolved by the
        /// service): <see cref="PowerWays.ManualId"/>, <see cref="PowerWays.DynamicId"/> or <see cref="PowerWays.BatteryId"/>.
        /// Manual when the state doesn't say, or while another app controls performance (the ways only run under
        /// Scarlett's control).
        /// </summary>
        public static string MenuWay(JsonObject st)
        {
            if (Bool(st, "scarlett") == false) return PowerWays.ManualId;
            return Str(Obj(Obj(Obj(st, "watts"), "way"), MenuScope(st)), MenuSource(st)) switch
            {
                PowerWays.DynamicId => PowerWays.DynamicId,
                PowerWays.BatteryId => PowerWays.BatteryId,
                _ => PowerWays.ManualId,
            };
        }

        /// <summary>The default profile's way on <paramref name="src"/> ("battery" or "plugged"), as <see cref="MenuWay"/> reads it.</summary>
        public static string MenuDefaultWay(JsonObject st, string src)
        {
            if (Bool(st, "scarlett") == false) return PowerWays.ManualId;
            return Str(Obj(Obj(Obj(st, "watts"), "way"), "default"), src) switch
            {
                PowerWays.DynamicId => PowerWays.DynamicId,
                PowerWays.BatteryId => PowerWays.BatteryId,
                _ => PowerWays.ManualId,
            };
        }

        /// <summary>
        /// The ways of control may use frame times (state "watts"."frames": the frame counter's one-time setup is done and
        /// this is not a safe start, on which the frame trace never runs): Dynamic needs them to read the game's frame
        /// rate. Battery life doesn't.
        /// </summary>
        public static bool MenuFramesReadable(JsonObject st) => Bool(Obj(st, "watts"), "frames") == true;

        /// <summary>
        /// The way X on the Power tile switches to (PowerWays.Next): Dynamic only with the frame counter set up, Battery
        /// life only on battery. The way in use when there is nothing to switch to.
        /// </summary>
        public static string MenuNextWay(JsonObject st) =>
            PowerWays.Id(PowerWays.Next(PowerWays.Parse(MenuWay(st)), MenuSource(st) == "battery", MenuFramesReadable(st)));

        /// <summary>
        /// The menu's copy of "dyn" right after X switched to <paramref name="way"/>, so the tile shows the new way at once
        /// (the next state from the service replaces it): none for Manual; the state's own while it is already that
        /// way's; otherwise a Dynamic target where one never chosen starts (DynamicTarget.Effective: the frame rate limit, else 60 fps)
        /// and no time left yet for Battery life.
        /// </summary>
        public static JsonObject? GuessDyn(JsonObject st, string way, int frameLimit)
        {
            if (way == PowerWays.ManualId) return null;
            if (Obj(st, "dyn") is { } had && Str(had, "way") == way) return (JsonObject)had.DeepClone();
            int hz = (int)(Num(Obj(st, "disp"), "hz") ?? 0);
            int highest = DynamicTarget.Highest(frameLimit, hz), start = DynamicTarget.Effective(0, frameLimit, hz);
            return new JsonObject
            {
                ["way"] = way, ["state"] = "off", ["fps"] = start, ["fpsMax"] = highest, ["now"] = null,
                ["left"] = null, ["leftMin"] = null, ["leftMax"] = null, ["short"] = false,
            };
        }

        /// <summary>
        /// Dynamic's frame rate target a step down or up (<paramref name="dir"/>) from the state's ("dyn"."fps", inside
        /// DynamicTarget.Lowest to "fpsMax"), or null when the state has none or it can't go further.
        /// </summary>
        public static int? NextDynFps(JsonObject st, int dir)
        {
            var dyn = Obj(st, "dyn");
            if (Num(dyn, "fps") is not double fps || Num(dyn, "fpsMax") is not double max) return null;
            int next = DynamicTarget.Stepped((int)fps, dir, (int)max);
            return next == (int)fps ? null : next;
        }

        /// <summary>
        /// Battery life's time left, in minutes, a 15 minute step down or up (<paramref name="dir"/>) from the state's
        /// ("dyn"."left", inside "leftMin" to "leftMax": BatteryLifePlan.Stepped), or null when the state has none or it
        /// can't go further.
        /// </summary>
        public static int? NextBatteryLeft(JsonObject st, int dir)
        {
            var dyn = Obj(st, "dyn");
            if (Num(dyn, "left") is not double left || Num(dyn, "leftMin") is not double lo || Num(dyn, "leftMax") is not double hi) return null;
            var next = BatteryLifePlan.Stepped(TimeSpan.FromMinutes(left), dir, (TimeSpan.FromMinutes(lo), TimeSpan.FromMinutes(hi)));
            int minutes = (int)Math.Round(next.TotalMinutes);
            return minutes == (int)Math.Round(left) ? null : minutes;
        }

        /// <summary>
        /// Where the way's value sits along its range, 0 to 1, for the Wide Power tile's slider: Dynamic's target from
        /// DynamicTarget.Lowest to "fpsMax", Battery life's time left from "leftMin" to "leftMax". Null when the state
        /// doesn't have them.
        /// </summary>
        public static double? MenuWayShare(JsonObject st, string way)
        {
            var dyn = Obj(st, "dyn");
            double? value, lo, hi;
            if (way == PowerWays.DynamicId) (value, lo, hi) = (Num(dyn, "fps"), (double?)DynamicTarget.Lowest, Num(dyn, "fpsMax"));
            else if (way == PowerWays.BatteryId) (value, lo, hi) = (Num(dyn, "left"), Num(dyn, "leftMin"), Num(dyn, "leftMax"));
            else return null;
            if (value is not double v || lo is not double l || hi is not double h) return null;
            return h > l ? Math.Clamp((v - l) / (h - l), 0, 1) : 1;
        }

        /// <summary>
        /// The watts a mode stands for: the device's own power levels where the state has them ("levels", a Legion Go's,
        /// whose Silent can be Lenovo's 7 W), otherwise <see cref="MenuModes"/>' (0 for Windows, -1 for Manual).
        /// </summary>
        public static int ModeWatts(JsonObject? st, string id) =>
            Num(Obj(st, "levels"), id) is double w && w > 0 ? (int)w : MenuModes.First(m => m.Id == id).Watts;

        /// <summary>
        /// windows / silent / perf / turbo / manual — Manual is kept even when the watts match a preset. The limits in the
        /// state are already the levels' watts as they are now (PowerService.DefaultWatts), so they are compared with those.
        /// </summary>
        public static string MenuMode(JsonObject st)
        {
            int w = MenuWatts(st);
            if (w > 0 && MenuManual(st)) return "manual";
            foreach (var m in MenuModes) if (ModeWatts(st, m.Id) == w) return m.Id;
            return "manual";
        }

        /// <summary>
        /// LT / RT from <paramref name="current"/>: Silent → Performance → Turbo → Manual, stopping at the ends (null: it stays).
        /// From Windows (a setting saved before the menu left it out) either way goes to Silent, the nearest.
        /// </summary>
        public static string? NextQuickMode(string current, int dir)
        {
            int i = Array.IndexOf(QuickModes, current);
            int next = i < 0 ? 0 : Math.Clamp(i + dir, 0, QuickModes.Length - 1);
            return next == i ? null : QuickModes[next];
        }
    }
}
