using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// One screen of the launcher (a tab, or an overlay over it: the game page, its media viewer and the game menu; the
    /// panels are a layer of their own over them, <see cref="PanelStack"/>, the welcome tour a guide over everything,
    /// <see cref="WelcomeTourSurface"/>, and the control switch's window a modal layer over that,
    /// <see cref="ControlSwitchSurface"/>). It keeps its own state and reaches the rest
    /// of Scarlett only through <see cref="IShellHost"/> and the shared stores. What the surface stack drives is
    /// <see cref="IStackedSurface"/>.
    /// </summary>
    internal interface ISurface : IStackedSurface
    {
        /// <summary>Stable: "home", "library", "game-pass", "store", "friends", "game-page", "media-viewer", "game-menu", "tour", …</summary>
        string Id { get; }

        FrameworkElement View { get; }

        /// <summary>The footer's button hints for this screen (a tab's come before ≡ Options and ⧉ System, which are the shell's).</summary>
        void AddHints(List<(string Glyph, string Label)> hints);

        /// <summary>What has the cursor, by logical ID, so a theme swap or a resume can put it back. Null when nothing does.</summary>
        string? FocusId { get; }
    }

    /// <summary>What the shell offers its screens. Implemented by ShellPage until phase 2 leaves only the frame there.</summary>
    internal interface IShellHost
    {
        /// <summary>
        /// The page's lifetime: every subscription a screen makes to a static event or to the session's feeds, and every
        /// timer it keeps running, goes through it, so the page's teardown before a live rebuild releases it.
        /// </summary>
        ShellLifetime Lifetime { get; }

        /// <summary>
        /// Builds the shell again in the theme with this ID, at once and without restarting Scarlett (Apply and Reset
        /// theme). First, only once the shell can be built again, <paramref name="beforeBuild"/> runs (selecting the theme
        /// in the store): it returns null to go on, or the sentence that says why not. Returns null when the rebuild
        /// started; otherwise the sentence that says why it can't now, for a toast, and nothing was selected or built.
        /// </summary>
        string? ApplyTheme(string themeId, Func<string?>? beforeBuild = null);

        /// <summary>
        /// Asks before Scarlett restarts (<paramref name="question"/>, <paramref name="yes"/>), saying what happens to a game
        /// that is running or frozen in Quick Resume when there is one, then runs <paramref name="restart"/>.
        /// </summary>
        void ConfirmRestart(string question, string yes, Action restart);

        /// <summary>The screen is the one showing.</summary>
        bool IsShowing(ISurface surface);

        /// <summary>
        /// What a tab shows changed while another tab is up: its <see cref="IWarmSurface.Warm"/> is called again once
        /// Scarlett has been left alone for a moment, so the tab is up to date before it's opened.
        /// </summary>
        void WarmSoon(IWarmSurface surface);

        /// <summary>The screen is showing and the cursor is in its content (not the header).</summary>
        bool HasFocus(ISurface surface);

        void UpdateFooter();

        /// <summary>Back to Home.</summary>
        void GoHome();

        /// <summary>
        /// The region the cursor is on can't use <paramref name="button"/> itself (the top of the grid, the end of the
        /// cards): the cursor goes where the named moves send it from there (docs/layout-renderer.md, section 7), and
        /// stays when they name nowhere. A press that isn't a direction or B does nothing.
        /// </summary>
        void Leave(PadButton button);

        /// <summary>
        /// The region of <paramref name="surface"/> the cursor is on, by its ID, and its place there (the hero's buttons:
        /// Play 0, Options 1); a null region when the screen isn't showing or the cursor is on the header.
        /// </summary>
        (string? Region, int Place) Cursor(ISurface surface);

        /// <summary>
        /// The cursor moves onto a region of the showing screen (null: where the screen starts), at a place in it, with
        /// the ring, the footer and the sound a move has. A region moving its own pick (the next card) calls it too.
        /// </summary>
        void MoveCursor(string? region = null, int place = 0);

        /// <summary>A game by its name: its page when it's in the library, its store page otherwise.</summary>
        void OpenTitle(string title);

        LibraryEntry? EntryForTitle(string title);

        /// <summary>Home's square tile art for a game, loaded into the given tile.</summary>
        Task LoadSquareArtAsync(Game game, Grid tile);

        void OpenUri(string uri);

        /// <summary>A Store game's page, with every store's offer (an overlay over the screen).</summary>
        void OpenStoreProduct(StoreGame game);

        /// <summary>A full grid of games over the screen (a shelf's View all). Picking one calls <paramref name="open"/> with its tag.</summary>
        void OpenCatalogGrid<T>(string eyebrow, string title, IEnumerable<CoverItem> items, Action<T> open);

        /// <summary>Redraws every focus ring (a search box gained or lost the keyboard focus).</summary>
        void RefreshFocus();

        /// <summary>The cursor is in the content, on neither the header nor a search bar.</summary>
        bool CursorInContent { get; }

        /// <summary>The cursor is on the screen's search bar, typing or not.</summary>
        bool SearchHasCursor(ISurface surface);

        /// <summary>The cursor moves onto the search bar and typing starts (Y).</summary>
        void BeginSearch();

        /// <summary>Off the search bar: back to the content, or on up to the header.</summary>
        void LeaveSearch(bool toHeader);

        /// <summary>Something in the content was picked with the pointer: the cursor moves there.</summary>
        void SelectContentWithPointer();

        /// <summary>Scarlett is on screen and in front (no game or other app has the screen).</summary>
        bool LauncherIsActive { get; }

        /// <summary>What a screen shows changed (its shelves swapped for search results): the screens are told again what's presented.</summary>
        void RefreshPresentation();

        /// <summary>The showing screen's focused art changed: the wash behind it follows (<see cref="IShelfSurface.AmbientArt"/>).</summary>
        void UpdateAmbient();

        /// <summary>The game page or the game menu is open over the screens.</summary>
        bool PageOrMenuOpen { get; }

        /// <summary>The screen is showing and the cursor is on its rail (<see cref="IRailSurface"/>).</summary>
        bool RailHasCursor(ISurface surface);

        /// <summary>A title's page, with its copies on every store.</summary>
        void OpenEntry(LibraryEntry entry);

        /// <summary>A game's or app's page.</summary>
        void OpenGame(Game game);

        /// <summary>A game's achievements, from the record.</summary>
        void OpenAchievements(Game game);

        /// <summary>The newest unlocks across every game.</summary>
        void OpenRecentUnlocks();

        /// <summary>Adding a game (false) or an app (true) by hand.</summary>
        void OpenAddProgram(bool isApp);

        /// <summary>Adding emulated games.</summary>
        void OpenAddEmulated();

        /// <summary>A panel over the screen (B closes it).</summary>
        void OpenPanel(PadPanel panel);

        /// <summary>Asks before doing something that can't be undone; <paramref name="action"/> runs on yes.</summary>
        void Confirm(PanelSide side, string question, string yes, Action action);

        /// <summary>
        /// A notification at the top of the screen, over a game or Scarlett (<see cref="ShellNotice"/>). How long it stays
        /// follows its kind (<see cref="NoticeRules"/>): <see cref="NoticeKind.Working"/> stays until the next notification
        /// or <see cref="HideToast"/>, so every caller that shows one ends it with the result or a hide.
        /// </summary>
        void ShowToast(string text, NoticeKind kind = NoticeKind.Info);

        /// <summary>The notification goes at once (a check that showed one is over and a page follows).</summary>
        void HideToast();

        /// <summary>Settings → Storage, biggest games first, to make room for a download.</summary>
        void OpenStorageToFreeSpace();

        /// <summary>Shows the Library tab.</summary>
        void OpenLibrary();

        /// <summary>≡ Options for what the showing screen has picked.</summary>
        void OpenOptions();

        /// <summary>Wakes a game from Quick Resume behind the resume screen, and gives it the screen.</summary>
        Task ResumeSuspendedAsync(Game game);

        /// <summary>The library changed (or what's in Quick Resume): every screen is laid out again from it, the game page too.</summary>
        void Rebuild();

        /// <summary>A screen opens over the showing one (the game page, its media viewer): it has the controller until it closes.</summary>
        void OpenOverlay(ISurface overlay);

        /// <summary>The screen over the others closed: the one below gets the cursor back.</summary>
        void CloseOverlay(ISurface overlay);

        /// <summary>
        /// A screen opens over everything Scarlett shows, open panels included (Quick access's card over Settings): it has
        /// the controller ahead of them until it closes, and they stay as they are under it. A panel it opens goes over it.
        /// </summary>
        void OpenOverPanels(ISurface overlay);

        /// <summary>
        /// Closes the panels opened over <paramref name="overlay"/> (from it), leaving those it was opened over as they are;
        /// for a screen opened the usual way (<see cref="OpenOverlay"/>), every panel. Before <see cref="CloseOverlay"/>:
        /// for one that isn't open (closed already), nothing closes.
        /// </summary>
        void ClosePanelsOver(ISurface overlay);

        /// <summary>What the game page's Back button names: the View all grid it was opened from, otherwise the tab.</summary>
        string BackLabel { get; }

        /// <summary>
        /// The game page closed. <paramref name="back"/>: with B, so the View all grid it was opened from comes back;
        /// otherwise that grid closes too.
        /// </summary>
        void PageClosed(bool back);

        /// <summary>Play was pressed on the game page: it's the loading screen until the game's window is up (or B).</summary>
        bool Launching { get; }

        /// <summary>Play on the game page: starts its game (or returns to it, or resumes it), the page turning into the loading screen.</summary>
        void Launch();

        /// <summary>
        /// Starts a library game or app at once, as Play on its page does (<see cref="Launch"/>): its page opens and is
        /// the loading screen straight away, with no second press. Scarlett is expected to be in front already.
        /// </summary>
        void StartGame(Game game);

        /// <summary>A press while the game page is the loading screen (B cancels; Y and A answer what a launcher shows).</summary>
        void LoadingScreenInput(PadButton button);

        /// <summary>
        /// Quick access open over the loading screen stays above it each time the launch raises the loading screen again
        /// (LaunchSurface keeps it over launchers); nothing while Quick access is closed.
        /// </summary>
        void KeepQuickMenuOnTop();

        /// <summary>Closes the panel on top.</summary>
        void ClosePanel();

        /// <summary>Plays a store copy if it's installed, shows its download if one is running, otherwise downloads it in Scarlett.</summary>
        Task GetStoreItemAsync(StoreItem item);

        /// <summary>Buying in the living room: the checkout as a code to open on the phone.</summary>
        void OpenPhoneCheckout(string checkout);

        /// <summary>
        /// A page over the screen: inside Settings when Settings is open (B goes back to the page before), otherwise a panel
        /// of its own (B closes it).
        /// </summary>
        void OpenSettingsPage(PadPanel page, string name);

        /// <summary>Closes every panel, Settings included.</summary>
        void CloseAllPanels();

        /// <summary>The game page, when it's open, shows its title again (the games owned changed).</summary>
        void RefreshGamePage();

        /// <summary>The keyboard focus goes back to the shell (the menu over Home closed).</summary>
        void FocusShell();

        /// <summary>A key pressed in a window of a screen's own (the menu's over a game), handled as the shell handles its keys.</summary>
        void HandleKey(object sender, KeyRoutedEventArgs e);

        /// <summary>Home or Library ("home", "library"), the menu on its System tab ("system"), as Game Bar's buttons go there.</summary>
        void GoTo(string where);

        /// <summary>The Quick Resume screen, while a suspended game wakes up behind it.</summary>
        void ShowResumeTransition(Game game);

        /// <summary>The Quick Resume screen fades, after <paramref name="delayMs"/>.</summary>
        void HideResumeTransition(int delayMs);

        /// <summary>How long the Quick Resume screen shows before the game comes to the front.</summary>
        TimeSpan ResumeTransitionTime { get; }

        /// <summary>
        /// "Switch to desktop mode": Scarlett leaves Xbox mode and stays in the background for Quick access where it may
        /// (DesktopMode); elsewhere (a living-room PC, the dev modes) it closes, as it always did.
        /// </summary>
        void ExitToDesktop();

        /// <summary>Scarlett runs in the background on the desktop, its window hidden (DesktopMode.Active).</summary>
        bool InDesktopMode { get; }

        /// <summary>What the menu's Power card offers for desktop mode (DesktopModeRules.PowerRow).</summary>
        DesktopPowerRow DesktopModeRow { get; }

        /// <summary>
        /// Back to Scarlett from desktop mode: Windows is asked to enter Xbox mode, then Scarlett shows at Home and
        /// <paramref name="then"/> runs. Nothing happens if the user stays on the desktop.
        /// </summary>
        void BackToScarlett(Action? then);

        /// <summary>Scarlett closes (MainWindow.ShutDown, then the process exits).</summary>
        void CloseScarlett();

        void OpenSettings();

        /// <summary>Settings opened at In game with its Arrange tabs page on top (Quick access's System tab): B goes back to In game.</summary>
        void OpenQuickTabsSettings();

        /// <summary>
        /// The controller map for a game or app, as a panel; game null: the In games map (<paramref name="inGames"/>)
        /// or the Global map.
        /// </summary>
        void OpenControllerMap(Game? game, bool inGames = false);

        /// <summary>Scarlett's menu is open, over a game or over Home.</summary>
        bool GameMenuOpen { get; }

        /// <summary>A panel on Scarlett's menu while it is open (B goes back to the page before).</summary>
        void OpenOnGameMenu(PadPanel panel);

        /// <summary>
        /// The panel is the page the controller drives now: Settings' page on top, or the top panel on Scarlett's menu. Not
        /// while a screen opened over the panels has the controller (<see cref="OpenOverPanels"/>).
        /// </summary>
        bool TakesController(PadPanel panel);

        /// <summary>The frame counter's one-time setup.</summary>
        void RunFpsSetup();

        /// <summary>The shell's page is shown (not first-run setup, the update screen or Xbox mode setup in its place).</summary>
        bool ShellVisible { get; }

        /// <summary>The panel on top, while one is open.</summary>
        FrameworkElement? TopPanel { get; }

        /// <summary>The panel is on the panel stack, on top or under another.</summary>
        bool IsPanelOpen(PadPanel panel);

        /// <summary>The tab showing, under whatever is open over it.</summary>
        ISurface ShowingTab { get; }

        /// <summary>The button is held down on the controller.</summary>
        bool ButtonHeld(PadButton button);

        /// <summary>The tab shows in the header, by its ID (<see cref="ShellTabs"/>): Game Pass, the Store and Friends can be hidden.</summary>
        bool IsTabVisible(string id);

        /// <summary>Lossless Scaling's rows for a game, built with the menu's own <paramref name="row"/> (label, value, A, Left / Right, description).</summary>
        void FillLosslessScalingCard(StackPanel body, Game game, Func<string, Func<string>, Action?, Action<int>?, string?, Border> row);
    }

    /// <summary>A tab whose first showing takes long enough to be worth doing ahead of time.</summary>
    internal interface IWarmSurface
    {
        /// <summary>
        /// Builds what the screen shows from what is already on the device, before the screen is first shown, all at once.
        /// The shell asks for it (through <see cref="WarmStep"/>) after start, and again when the screen asked for it
        /// (<see cref="IShellHost.WarmSoon"/>), while Scarlett is in front and left alone and another tab is up, so that
        /// switching to the tab doesn't have to. Nothing is asked of the network for it.
        /// </summary>
        void Warm();

        /// <summary>
        /// One piece of <see cref="Warm"/>, short enough that a press arriving meanwhile isn't kept waiting (a few ms on
        /// the Ally at 7 W). Returns whether there is more to do: the shell then calls it again a frame or so later, while
        /// Scarlett is still in front and left alone and the tab still isn't showing; pressing something holds the rest
        /// back until Scarlett is idle again. A tab shown before its last piece does whatever is left as it shows, as it
        /// would have without the warm-up, so it never shows half built; the shell doesn't call it again for that round.
        /// A screen whose warm-up is one short piece, or that spreads its own steps over frames, does it all in one call.
        /// </summary>
        bool WarmStep()
        {
            Warm();
            return false;
        }
    }

    /// <summary>
    /// A screen of game art (the Library's grid, Game Pass's and the Store's shelves). The shell tells it when its art is on
    /// screen, so the art can be decoded then and released once a game takes the screen.
    /// </summary>
    internal interface IArtSurface
    {
        /// <summary>
        /// What's on screen may have changed (a tab, the game page or a menu over it, Scarlett in front or not).
        /// <paramref name="browsing"/>: the screen is showing with nothing over it. <paramref name="launcher"/>: Scarlett is
        /// in front, so art decoded for the screen stays while it's hidden; it's released when a game (or anything else)
        /// takes the screen.
        /// </summary>
        void Present(bool browsing, bool launcher);
    }

    /// <summary>A screen of game shelves (Game Pass, the Store). The shell washes the focused game's art behind it.</summary>
    internal interface IShelfSurface : IArtSurface
    {
        /// <summary>The focused game's art, for the blurred wash behind the screen. Null for none.</summary>
        string? AmbientArt { get; }
    }

    /// <summary>
    /// A screen with a rail of sections down its left side (the Library). The shell keeps the rail's cursor, as it keeps
    /// the header's: Left from the content's edge moves onto the rail, Up and Down there pick a section, and Right or A
    /// go back to the content.
    /// </summary>
    internal interface IRailSurface
    {
        /// <summary>The picked section's place on the rail, from the top.</summary>
        int RailIndex { get; }

        int RailCount { get; }

        /// <summary>Shows the section at that place (the cursor moved onto it).</summary>
        void SelectRail(int index);
    }

    /// <summary>
    /// A screen whose regions aren't just its content: Home's from its layout, the Library's, Game Pass's and the
    /// Store's written in code for now (<see cref="Scarlett.Layout.ScreenRegions"/>). A screen without it is one region.
    /// </summary>
    internal interface IFocusSurface
    {
        /// <summary>The screen's regions and their moves, for the shell's one cursor.</summary>
        Scarlett.Layout.FocusGraph Focus { get; }
    }

    /// <summary>
    /// A screen drawn from a theme's layout, which hands the shell its drawing so the regions the layout draws itself (a
    /// button, a list, a carousel from its tile) run what they bind to A, X, Y and ≡ (<see cref="Scarlett.Layout.Rendering.RenderedLayout.Press"/>).
    /// Null while the screen is drawn from Scarlett Default's layout, which has no such region, so a press costs what it did.
    /// </summary>
    internal interface ILayoutSurface
    {
        Scarlett.Layout.Rendering.RenderedLayout? Drawn { get; }
    }

    /// <summary>A screen whose picked game ≡ Options is for (Home's hero, the tile under the cursor on the Library, Game Pass and the Store).</summary>
    internal interface IOptionsSurface
    {
        /// <summary>What ≡ Options is for: a game, a store copy or a download's game. Null when nothing is picked.</summary>
        object? OptionsItem { get; }
    }

    /// <summary>
    /// A screen with a search bar. The shell keeps the bar's cursor, which the Library's and Game Pass's bars share:
    /// moving onto a bar only puts the cursor there; A starts typing and brings up the keyboard, Y does both.
    /// </summary>
    internal interface ISearchable
    {
        /// <summary>The box has the keyboard focus.</summary>
        bool SearchEditing { get; }

        /// <summary>Starts typing in the box, with the touch keyboard.</summary>
        void BeginTyping();

        /// <summary>A while typing: search now rather than after the pause.</summary>
        void SubmitSearch();
    }
}
