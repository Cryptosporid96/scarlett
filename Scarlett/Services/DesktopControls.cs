using Scarlett.Models;
using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// What DesktopControlsService knows about the window in front, gathered on the UI thread and handed to
    /// <see cref="DesktopControls.Decide"/>. Plain values only, so the rules can be tested without Windows.
    /// </summary>
    internal sealed record DesktopFacts
    {
        /// <summary>A sleep is under way (SleepCoordinator.Active).</summary>
        public bool Sleeping { get; init; }
        /// <summary>First-run setup is finished; before that the controller belongs to Scarlett's own pages.</summary>
        public bool OnboardingDone { get; init; } = true;
        /// <summary>The app that has the controller instead of Scarlett (GyroAimService.ControllerHolder), or null.</summary>
        public string? ControllerHolder { get; init; }
        /// <summary>One of Scarlett's own screens is in front (ScarlettScreens); a dialog shown for it, such as the program picker, is not.</summary>
        public bool ScarlettInFront { get; init; }
        /// <summary>Scarlett's in-game menu is open (it leaves the game's window in front).</summary>
        public bool MenuOpen { get; init; }
        /// <summary>
        /// Game Bar is on screen over what is in front (CommandCenterBridge.GameBarOnScreen). In Xbox mode it never
        /// becomes the window in front, so the program in front says nothing about it.
        /// </summary>
        public bool GameBarOnScreen { get; init; }
        /// <summary>The name of the game in Scarlett's library that the process in front belongs to, or null.</summary>
        public string? KnownGame { get; init; }
        /// <summary>That game's key (Game.Key), which <see cref="DesktopControlsSettings.OnGames"/> keeps.</summary>
        public string? KnownGameKey { get; init; }
        /// <summary>The process that owns the window in front (for a Store app, the app's own process rather than its frame host).</summary>
        public int ProcessId { get; init; }
        /// <summary>That process's program, or null when it can't be read.</summary>
        public string? ProgramPath { get; init; }
        /// <summary>The class name of the top-level window in front.</summary>
        public string? WindowClass { get; init; }
        /// <summary>The window in front covers its monitor exactly and has no caption (see <see cref="DesktopControls.CoversMonitor"/>).</summary>
        public bool FullScreen { get; init; }
        /// <summary>
        /// Scarlett opened Task View and this is the window that came up for it (<see cref="XboxTaskViewMark"/>): in Xbox
        /// mode the window class alone can't tell Task View from ShellHost's other screens.
        /// </summary>
        public bool OpenedTaskView { get; init; }
    }

    /// <summary>
    /// Which ShellHost frame is Task View. In Xbox mode ShellHost draws Task View, Quick settings and its other screens in
    /// one full-screen frame (the same window, <see cref="DesktopControls.XboxTaskViewClass"/>, no title, nothing UI
    /// Automation can read), so the window can't say which screen it shows. What can: Scarlett itself just opened Task
    /// View (Win + Tab, from a hold shortcut, the View button or a widget button). That frame counts as Task View from the
    /// moment it comes to front, within <see cref="WindowMs"/> of the press, until something else is in front. The others
    /// keep Windows' own controller navigation. Task View opened some other way isn't known, and keeps that too.
    /// Pure: times and windows are given, so it can be tested.
    /// </summary>
    internal sealed class XboxTaskViewMark
    {
        /// <summary>How long after Scarlett's Win + Tab the frame may take to come to front.</summary>
        public const long WindowMs = 2500;

        private long _sentAt = long.MinValue;
        private IntPtr _window;

        /// <summary>Scarlett sent Win + Tab at <paramref name="now"/> (Environment.TickCount64).</summary>
        public void Sent(long now) => _sentAt = now;

        /// <summary>
        /// The window in front now (and whether it is the ShellHost frame): true while it is the frame that came up for
        /// Scarlett's Task View. Anything else in front forgets it, so the frame showing another screen later isn't it.
        /// </summary>
        public bool Update(IntPtr window, bool shellFrame, long now)
        {
            if (window == IntPtr.Zero || !shellFrame) { _window = IntPtr.Zero; return false; }
            if (_sentAt != long.MinValue && now - _sentAt >= 0 && now - _sentAt <= WindowMs)
            {
                _window = window;
                _sentAt = long.MinValue;
            }
            return _window == window;
        }
    }

    /// <summary>
    /// Whether desktop controls are on for what is in front, and why (for the log). <see cref="App"/> is the app's name as
    /// the off and on lists keep it, or null when nothing app-like is in front. <see cref="CountsAsGame"/>: the rules
    /// alone (a known game, an app that takes the controller itself, or an unknown program full screen) keep it off, so
    /// turning it on by hand puts it on an on list. <see cref="CanToggle"/>: it may be turned on or off by hand (not
    /// Scarlett, Game Bar or nothing). <see cref="GameKey"/>: the key of the library game in front, which is turned on or off
    /// in <see cref="DesktopControlsSettings.OnGames"/> instead of the app lists; null for anything else.
    /// <see cref="PointerOnly"/>: on, but only the pointer and the mouse buttons (<see cref="DesktopControls.PointerOnlySettings"/>),
    /// over Windows' own surfaces that the controller drives itself (Start, Search, the notification centre).
    /// </summary>
    internal readonly record struct DesktopDecision(bool On, string Reason, string? App, bool CountsAsGame, bool CanToggle, string? GameKey = null,
        bool PointerOnly = false);

    /// <summary>Which arrow keys a stick in arrow-keys mode holds.</summary>
    [Flags]
    internal enum StickArrows { None = 0, Up = 1, Down = 2, Left = 4, Right = 8 }

    /// <summary>What View and Menu did this tick (see <see cref="ViewMenuPresses"/>).</summary>
    [Flags]
    internal enum ViewMenuEvents { None = 0, TapView = 1, TapMenu = 2, HoldMenu = 4 }

    /// <summary>
    /// The rules of desktop controls: the controller works as mouse and keyboard while an app that isn't a game is in
    /// front, or a game of the library they were turned on for (a browser added to the Games tab). DesktopControlsService gathers the facts and runs the output; everything decided here is free of Windows
    /// calls so it can be tested.
    /// </summary>
    internal static class DesktopControls
    {
        /// <summary>
        /// Window classes of apps that read the controller themselves. Scarlett can't hide the controller from the app in
        /// front, so in an app that already moves its focus with the stick or the D-pad every press would act twice.
        /// "ApplicationFrameWindow" and "Windows.UI.Core.CoreWindow" are UWP and XAML apps (Windows Settings, Microsoft
        /// Store, the Xbox app, the Start menu and search, which all navigate with a controller); WinUI 3 desktop apps use
        /// "WinUIDesktopWin32WindowClass" and get controller focus navigation from XAML the same way.
        /// </summary>
        public static readonly IReadOnlySet<string> ControllerNativeClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "ApplicationFrameWindow", "Windows.UI.Core.CoreWindow", "WinUIDesktopWin32WindowClass",
        };

        /// <summary>
        /// Windows' own switchers, which belong to explorer.exe and so would count as the desktop: Task View, Alt + Tab
        /// and the snap layouts share this window class. They move their focus with the D-pad and choose with A
        /// themselves, so with desktop controls on every press acted twice there (an arrow key as well, a click as well).
        /// Off whatever the app lists say: those are about File Explorer and the desktop.
        /// </summary>
        public static readonly IReadOnlySet<string> SwitcherClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "XamlExplorerHostIslandWindow",
        };

        /// <summary>
        /// Task View as Xbox mode shows it (the Xbox full screen experience): a full-screen window of ShellHost with this
        /// class and no title, not the switcher class above. Unlike the desktop's Task View, Windows doesn't drive it with
        /// the controller at all (nothing moved there even with Scarlett closed), and the full-screen rule took it for a
        /// game, so the controller did nothing. Desktop controls stay fully on over it: the pointer, A to click, B as set.
        /// Read on a Legion Go 2 with Task View open. ShellHost shows its other Xbox mode screens (Quick settings among
        /// them) in the same frame, which Windows drives with the controller, so the class only counts with
        /// <see cref="DesktopFacts.OpenedTaskView"/> (<see cref="XboxTaskViewMark"/>).
        /// </summary>
        public const string XboxTaskViewClass = "ShellUXFrameWindowClass";

        /// <summary>The program that draws <see cref="XboxTaskViewClass"/>.</summary>
        public const string ShellHost = "shellhost.exe";

        /// <summary>
        /// Controller-first programs by file name, for the same reason: the Xbox app, Playnite's full-screen mode, Kodi
        /// and Moonlight. Steam's Big Picture is steamwebhelper.exe shown full screen (the ordinary Steam window is the
        /// same program, which stays a desktop app); see <see cref="ControllerNative"/>.
        /// </summary>
        public static readonly IReadOnlySet<string> ControllerNativePrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "xboxpcapp.exe", "xboxpcappce.exe", "playnite.fullscreenapp.exe", "kodi.exe", "moonlight.exe",
        };

        /// <summary>Steam's browser process, which draws Big Picture as well as the ordinary Steam window.</summary>
        public const string SteamWebHelper = "steamwebhelper.exe";

        /// <summary>
        /// Programs that are known desktop apps even when they fill the screen (a video full screen in a browser or a
        /// player, File Explorer and the desktop itself, whose window covers the monitor), so the full-screen rule doesn't
        /// take them for an unknown game.
        /// </summary>
        public static readonly IReadOnlySet<string> DesktopPrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "arc.exe",
            "vlc.exe", "mpc-hc64.exe", "mpc-be64.exe", "mpv.exe",
            "explorer.exe",
        };

        /// <summary>
        /// Game Bar and its widgets (Scarlett's Command Center among them): an overlay over whatever was in front, which
        /// navigates with the controller itself. Toggling while it is open acts on the app behind it.
        /// </summary>
        public static readonly IReadOnlySet<string> GameBarPrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "gamebar.exe", "gamebarftserver.exe", "gamebarpresencewriter.exe", "xboxgamebarwidgets.exe", "scarlettwidget.exe",
        };

        /// <summary>
        /// Windows' own surfaces that come and go over an app and that Windows drives with the controller itself: Start,
        /// Search and the notification centre (with its calendar). Their windows are <c>Windows.UI.Core.CoreWindow</c>,
        /// which turned desktop controls fully off, so the pointer froze the moment Start opened. Over them desktop controls
        /// keep only the pointer and the mouse buttons (<see cref="PointerOnlySettings"/>), and Windows' controller keys are
        /// not held back: the D-pad, A, B and the left stick work as Windows has them, without acting twice. Quick
        /// settings (<c>ControlCenterWindow</c> in ShellHost) is a different window class and keeps full desktop controls.
        /// </summary>
        public static readonly IReadOnlySet<string> PointerOnlyPrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "startmenuexperiencehost.exe", "searchhost.exe", "searchapp.exe", "shellexperiencehost.exe", "shellhost.exe",
        };

        /// <summary>The window class of those surfaces.</summary>
        public const string CoreWindowClass = "Windows.UI.Core.CoreWindow";

        /// <summary>The lock screen's program (the secure desktop shows no foreground window at all: process 0).</summary>
        public const string LockScreen = "lockapp.exe";

        /// <summary>The rules, in order; the first that applies decides. The reason is for the log ("off (reason)").</summary>
        public static DesktopDecision Decide(DesktopControlsSettings settings, DesktopFacts facts)
        {
            string? app = DesktopMap.AppName(facts.ProgramPath);
            bool appLike = app != null && facts.ProcessId > 4 && !facts.ScarlettInFront
                && !GameBarPrograms.Contains(app) && app != LockScreen;
            // A known game is turned on or off by its key; one without a key can't be (nothing to keep it under).
            string? game = appLike && facts.KnownGame != null ? facts.KnownGameKey : null;
            bool canToggle = appLike && (facts.KnownGame == null || game != null);
            bool countsAsGame = app != null && (facts.KnownGame != null || RulesKeepOff(app, facts));
            DesktopDecision Off(string why) => new(false, why, canToggle ? app : null, countsAsGame, canToggle, game);

            if (!settings.Enabled) return Off("turned off in Settings");
            if (facts.Sleeping) return Off("sleep");
            if (!facts.OnboardingDone) return Off("setup isn't finished");
            if (facts.ControllerHolder != null) return Off($"{facts.ControllerHolder} has the controller");
            if (facts.ScarlettInFront) return Off("Scarlett is in front");
            if (facts.MenuOpen) return Off("menu open");
            // Game Bar navigates with the controller itself, over an app or a game alike. The toggle still acts on
            // what is behind it.
            if (facts.GameBarOnScreen) return Off("Game Bar is on screen");
            // A game keeps its own controls unless desktop controls were turned on for it; the app lists don't count
            // for it (its program may be a browser that is on or off as an app elsewhere).
            if (facts.KnownGame != null)
                return game != null && Contains(settings.OnGames, game)
                    ? new(true, $"turned on in {facts.KnownGame}", app, true, true, game)
                    : Off($"{facts.KnownGame} is a game");
            if (facts.ProcessId <= 4 || app == null) return Off("nothing readable in front");
            if (app == LockScreen) return Off("lock screen");
            if (GameBarPrograms.Contains(app)) return Off("Game Bar");
            if (facts.WindowClass != null && SwitcherClasses.Contains(facts.WindowClass)) return Off("Task View");
            if (Contains(settings.OffApps, app)) return Off($"turned off in {app}");
            if (Contains(settings.OnApps, app)) return new(true, $"turned on in {app}", app, countsAsGame, true);
            if (PointerOnlySurface(app, facts)) return new(true, $"{app}: pointer only, Windows drives the rest", app, countsAsGame, true, PointerOnly: true);
            if (XboxTaskView(app, facts)) return new(true, "Task View in Xbox mode", app, countsAsGame, true);
            if (ControllerNative(app, facts)) return Off($"{app} takes the controller itself");
            if (LikelyGame(app, facts)) return Off($"{app} is full screen, probably a game");
            return new(true, app, app, countsAsGame, true);
        }

        /// <summary>
        /// Whether desktop controls are set to be on in an app, by the settings alone (the switch, the off and on lists, and
        /// whether the rules count it as a game): what the toggle and the Command Center show for it.
        /// </summary>
        public static bool OnFor(DesktopControlsSettings settings, string app, bool countsAsGame) =>
            settings.Enabled && !Contains(settings.OffApps, app) && (Contains(settings.OnApps, app) || !countsAsGame);

        /// <summary>Whether desktop controls are set to be on in a library game (by its key), by the settings alone.</summary>
        public static bool OnInGame(DesktopControlsSettings settings, string gameKey) =>
            settings.Enabled && Contains(settings.OnGames, gameKey);

        /// <summary>The last two rules of <see cref="Decide"/>: the app takes the controller itself, or looks like an unknown game.</summary>
        public static bool RulesKeepOff(string app, DesktopFacts facts) =>
            !PointerOnlySurface(app, facts) && !XboxTaskView(app, facts) && (ControllerNative(app, facts) || LikelyGame(app, facts));

        /// <summary>Task View in Xbox mode (<see cref="XboxTaskViewClass"/>, opened by Scarlett), where desktop controls stay on.</summary>
        public static bool XboxTaskView(string app, DesktopFacts facts) =>
            facts.OpenedTaskView && app == ShellHost && facts.WindowClass == XboxTaskViewClass;

        /// <summary>One of Windows' surfaces that keep only the pointer (<see cref="PointerOnlyPrograms"/>).</summary>
        public static bool PointerOnlySurface(string app, DesktopFacts facts) =>
            facts.WindowClass == CoreWindowClass && PointerOnlyPrograms.Contains(app);

        /// <summary>
        /// The settings as they run over a pointer-only surface: every button that isn't a mouse function does nothing
        /// (keys, Windows actions, View and Menu), and a stick that isn't the pointer does nothing (scrolling or arrow keys
        /// would act on top of Windows' own stick and D-pad navigation). The pointer, its speed, aim assist and the mouse
        /// buttons stay as set.
        /// </summary>
        public static DesktopControlsSettings PointerOnlySettings(DesktopControlsSettings settings)
        {
            var copy = settings.Copy();
            foreach (var id in DesktopMap.Buttons)
                if (DesktopMap.KindOf(DesktopMap.Get(settings, id)) != DesktopFunctionKind.Mouse) copy.Map[id] = DesktopMap.Nothing;
            if (DesktopMap.StickMode(settings, left: true) != DesktopMap.StickPointer) copy.LeftStick = DesktopMap.StickNothing;
            if (DesktopMap.StickMode(settings, left: false) != DesktopMap.StickPointer) copy.RightStick = DesktopMap.StickNothing;
            return copy;
        }

        public static bool ControllerNative(string app, DesktopFacts facts) =>
            (facts.WindowClass != null && ControllerNativeClasses.Contains(facts.WindowClass))
            || ControllerNativePrograms.Contains(app)
            || (app == SteamWebHelper && facts.FullScreen);

        public static bool LikelyGame(string app, DesktopFacts facts) => facts.FullScreen && !DesktopPrograms.Contains(app);

        /// <summary>
        /// A window counts as full screen when its rectangle is exactly its monitor's and it has no caption (a maximized
        /// window with a title bar is an ordinary app; a borderless window over the whole screen is how games show).
        /// </summary>
        public static bool CoversMonitor(int left, int top, int right, int bottom, int monitorLeft, int monitorTop, int monitorRight, int monitorBottom, bool hasCaption) =>
            !hasCaption && left == monitorLeft && top == monitorTop && right == monitorRight && bottom == monitorBottom;

        private static bool Contains(List<string>? apps, string app) => apps != null && apps.Contains(app);

        /// <summary>
        /// Whether a button's function is held back while the touch keyboard is showing: keys and Windows actions are (the
        /// keyboard may take the controller itself, and the same press would type twice), mouse functions are not. The
        /// sticks always keep working.
        /// </summary>
        public static bool HeldBackByKeyboard(DesktopFunctionKind kind) => kind is DesktopFunctionKind.Key or DesktopFunctionKind.Action;

        /// <summary>How far a trigger must be pulled to count as pressed, as a button.</summary>
        public const double TriggerPressed = 0.5;

        /// <summary>XInput's buttons plus the trigger bits (<see cref="GyroAim"/>'s values) for triggers past half travel.</summary>
        public static uint PressedMask(ushort buttons, double leftTrigger, double rightTrigger) =>
            buttons
            | (leftTrigger >= TriggerPressed ? 1u << 16 : 0)
            | (rightTrigger >= TriggerPressed ? 1u << 17 : 0);
    }

    /// <summary>
    /// View and Menu in the Desktop map. Their functions run as a tap when the button is let go, not when it goes down,
    /// because both have other uses: pressed together they are the menu shortcut (MainWindow), so a press during which the
    /// other one was down too runs nothing; a long press runs nothing either; and holding Menu for
    /// <see cref="CardHold"/> opens the layout card. Times are seconds on one clock. Not thread-safe: one thread owns it.
    /// </summary>
    internal sealed class ViewMenuPresses
    {
        /// <summary>A press this long or longer is not a tap.</summary>
        public const double LongPress = 0.5;
        /// <summary>Holding Menu this long opens the layout card (once per press).</summary>
        public const double CardHold = 0.6;

        private double _viewAt = double.NaN, _menuAt = double.NaN;
        private bool _chord, _cardOpened;

        /// <summary>Forget any press under way (desktop controls turned off, the card closed).</summary>
        public void Reset()
        {
            _viewAt = _menuAt = double.NaN;
            _chord = _cardOpened = false;
        }

        /// <summary>The buttons' state now; what to do about it.</summary>
        public ViewMenuEvents Update(bool view, bool menu, double now)
        {
            var events = ViewMenuEvents.None;
            if (view && menu) _chord = true;

            if (view && double.IsNaN(_viewAt)) _viewAt = now;
            if (menu && double.IsNaN(_menuAt)) { _menuAt = now; _cardOpened = false; }

            if (menu && !_chord && !_cardOpened && now - _menuAt >= CardHold)
            {
                _cardOpened = true;
                events |= ViewMenuEvents.HoldMenu;
            }

            if (!view && !double.IsNaN(_viewAt))
            {
                if (!_chord && now - _viewAt < LongPress) events |= ViewMenuEvents.TapView;
                _viewAt = double.NaN;
            }
            if (!menu && !double.IsNaN(_menuAt))
            {
                if (!_chord && !_cardOpened && now - _menuAt < LongPress) events |= ViewMenuEvents.TapMenu;
                _menuAt = double.NaN;
                _cardOpened = false;
            }
            // The chord lasts until both are up, so letting go of one first doesn't make the other a tap.
            if (!view && !menu) _chord = false;
            return events;
        }
    }

    /// <summary>
    /// Which of Windows' own controller keys desktop controls hold back. Windows turns the controller into key presses
    /// of its own for the window in front (VK_GAMEPAD_A to VK_GAMEPAD_RIGHT_THUMBSTICK_LEFT), and File Explorer and
    /// other apps move the selection by them, on top of what the Desktop map sends: one press of the D-pad moved twice.
    /// While desktop controls are on for the window in front those keys are swallowed (GamepadKeyMute), and only the
    /// Desktop map's input arrives. Game Bar is steered by the same keys without ever being the window in front, so
    /// they are only held back while Scarlett can tell when it comes up (DesktopFacts.GameBarOnScreen turns desktop
    /// controls off then). A key's release is treated as its press was, so no app ever sees half a press:
    /// a release whose press was held back is held back too, wherever the focus has gone since, and a release whose
    /// press went through goes through. Free of Windows calls so it can be tested; used from one thread.
    /// </summary>
    internal sealed class GamepadKeyBlock
    {
        /// <summary>VK_GAMEPAD_A and VK_GAMEPAD_RIGHT_THUMBSTICK_LEFT: the buttons, the triggers, the D-pad and both sticks' directions lie between.</summary>
        internal const int First = 0xC3, Last = 0xDA;

        private uint _heldBack;

        /// <summary>One of the keys Windows sends for the controller.</summary>
        internal static bool IsGamepadKey(int key) => key is >= First and <= Last;

        /// <summary>
        /// Whether this key event is to be swallowed. <paramref name="down"/> is a press (or its repeat), otherwise a
        /// release; <paramref name="inFront"/> says the window desktop controls are on for is the one in front now.
        /// </summary>
        internal bool Swallows(int key, bool down, bool inFront)
        {
            if (!IsGamepadKey(key)) return false;
            uint bit = 1u << (key - First);
            if (down)
            {
                if (inFront) _heldBack |= bit;
                else _heldBack &= ~bit;
                return inFront;
            }
            bool was = (_heldBack & bit) != 0;
            _heldBack &= ~bit;
            return was;
        }

        /// <summary>Forget every press under way.</summary>
        internal void Reset() => _heldBack = 0;
    }
}
