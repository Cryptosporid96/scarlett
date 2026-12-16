using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// The app desktop controls last saw in front that they can be turned on or off for, for the Command Center widget:
    /// its name as the lists keep it, its name for people, and whether desktop controls are set to be on in it.
    /// </summary>
    internal sealed record DesktopAppState(string App, string Name, bool On);

    /// <summary>
    /// Desktop controls: while an app that isn't a game is in front (a browser, File Explorer, the Windows desktop), or a
    /// game of the library they were turned on for (DesktopControlsSettings.OnGames), the controller works as mouse and
    /// keyboard. The right stick moves the pointer, the left one scrolls and the buttons click or type, by the Desktop
    /// map (DesktopMap). Built like gyro aiming (GyroAimService): Scarlett stays behind
    /// the app, follows the window in front, reads the controller from the background through XInput and the
    /// controller's raw HID reports (BackgroundGamepad), and sends mouse and keyboard input with SendInput (GameSession).
    /// Two threads. The UI thread decides (DesktopControls.Decide, on focus changes, settings changes, a change of the app
    /// in control and every 2 s, since the library may learn a game later) and publishes an immutable snapshot of what
    /// to do. An output thread of its own, running only while desktop controls are on, turns the controller into input:
    /// every 8 ms while something is pushed or held, and otherwise asleep until the controller reports something (or
    /// 100 ms pass), so an idle controller beside a film playing for two hours costs almost nothing.
    /// Nothing is ever left held down: every key and mouse button goes up when desktop controls turn off, the window in
    /// front changes, the in-game menu opens, sleep starts or the thread stops. Everything fails soft.
    /// Windows turns the controller into keys of its own as well, which File Explorer and other apps act on; while
    /// desktop controls are on those are held back for the window in front (GamepadKeyMute), so a press does one thing.
    /// </summary>
    internal sealed class DesktopControlsService : IDisposable
    {
        /// <summary>Turning on waits until the decision has been "on" this long: an app starting flickers through windows.</summary>
        private const long TurnOnDelayMs = 250;
        /// <summary>The pill says desktop controls are on when they had been off at least this long (not on every Alt + Tab).</summary>
        private const long PillAfterOffMs = 3000;
        /// <summary>The layout card shown the first time desktop controls switch on stays this long unless a button is pressed.</summary>
        private const long IntroCardMs = 8000;
        /// <summary>The output tick while something is pushed or held, in 100 ns units: 8 ms.</summary>
        private const long BusyTick = 80_000;
        /// <summary>With nothing pushed, the longest the output thread sleeps waiting for the controller to report something.</summary>
        private const int IdleWaitMs = 100;

        private static DesktopControlsService? _instance;
        private static DesktopAppState? _appState;

        /// <summary>
        /// "Change the layout" was chosen on the layout card: Settings should open on the Desktop map. Raised on the UI
        /// thread.
        /// </summary>
        internal static event Action? LayoutRequested;

        /// <summary>A Desktop map button's Windows action (a HoldShortcuts action id) should run now. Raised on the UI thread; MainWindow runs it as a hold shortcut runs.</summary>
        internal static event Action<string>? ActionRequested;

        /// <summary>Desktop controls are on right now.</summary>
        internal static bool Active => _instance?._snapshot != null;

        /// <summary>The app the toggle acts on and whether desktop controls are set to be on in it, or null (any thread).</summary>
        internal static DesktopAppState? LastApp => Volatile.Read(ref _appState);

        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _maintenance, _turnOn, _introTimer, _gameBar;
        private bool _keysPass;
        private readonly Func<bool> _menuOpen;
        private bool _disposed;
        private string _state = "";
        private IntPtr _candidate;
        private long _candidateSince;
        private long _offSince = long.MinValue, _pillQuietUntil = long.MinValue;
        /// <summary>
        /// What the toggle acts on: the app or library game in front, or the last one before Scarlett or Game Bar came up.
        /// GameKey and GameName are set for a game, which is turned on or off by its key. UI thread.
        /// </summary>
        private (string App, string? Path, bool CountsAsGame, string? GameKey, string? GameName)? _last;
        private int _resolvedPid = -1;
        private Game? _resolvedGame;
        /// <summary>Programs' names for people, by path (or file name), as <see cref="FriendlyName"/> found them: read once each.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);
        private Thread? _output;
        /// <summary>Bumped to start or stop the output thread: a thread runs while this still has the value it started with.</summary>
        private int _outputGeneration;

        // Read by the output thread.
        private volatile Snapshot? _snapshot;
        private volatile bool _menu, _cardOpen, _cardIntro;
        private int _sendFailures, _errors;

        public DesktopControlsService(DispatcherQueue dispatcher, Func<bool> menuOpen)
        {
            _dispatcher = dispatcher;
            _menuOpen = menuOpen;
            _instance = this;
            _maintenance = dispatcher.CreateTimer();
            _maintenance.Interval = TimeSpan.FromSeconds(2);
            _maintenance.Tick += (_, _) => Maintain();
            _turnOn = dispatcher.CreateTimer();
            _turnOn.IsRepeating = false;
            _turnOn.Tick += (_, _) => Refresh();
            _introTimer = dispatcher.CreateTimer();
            _introTimer.IsRepeating = false;
            _introTimer.Interval = TimeSpan.FromMilliseconds(IntroCardMs);
            _introTimer.Tick += (_, _) => { if (_cardIntro) CloseCard(); };
            // While Game Bar is on screen: it says nothing when it leaves, its widget only stops reporting.
            _gameBar = dispatcher.CreateTimer();
            _gameBar.Interval = TimeSpan.FromMilliseconds(250);
            _gameBar.Tick += (_, _) => Refresh();
            SettingsStore.Changed += OnSettingsChanged;
            ForegroundMonitor.Changed += OnForegroundChanged;
            CommandCenterBridge.GameBarShown += Refresh;
            PowerService.ControlStatusChanged += Refresh;
            Refresh();
        }

        /// <summary>The in-game menu opened or closed: everything held goes up the moment it opens.</summary>
        internal static void MenuContextChanged() => _instance?.Refresh();

        private void OnSettingsChanged()
        {
            if (_dispatcher.HasThreadAccess) Refresh();
            else _dispatcher.TryEnqueue(() => { if (_instance == this) Refresh(); });
        }

        private void OnForegroundChanged()
        {
            // The layout card belongs to the window it was opened over.
            if (_cardOpen) CloseCard();
            Refresh();
        }

        private void Maintain()
        {
            // The library may have learned the program in front since the last look; a window may have gone full screen.
            if (_resolvedGame == null) _resolvedPid = -1;
            Refresh();
        }

        /// <summary>Decide whether desktop controls are on, for which window, with which settings. UI thread.</summary>
        private void Refresh()
        {
            if (_disposed) return;
            try { RefreshNow(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Desktop] off after an error: {ex.Message}");
                TurnOff("error");
            }
        }

        private void RefreshNow()
        {
            var settings = SettingsStore.Data.DesktopControls ?? new DesktopControlsSettings();
            bool menu = _menuOpen();
            _menu = menu;
            if (!settings.Enabled)
            {
                _maintenance.Stop();
                _gameBar.Stop();
                TurnOff("turned off in Settings");
                PublishAppState(settings);
                return;
            }
            if (!_maintenance.IsRunning) _maintenance.Start();

            var (window, foregroundPid, facts) = Gather(menu);
            if (facts.GameBarOnScreen)
            {
                if (!_gameBar.IsRunning) _gameBar.Start();
                // Coming back from Game Bar is no news: no pill for it.
                _pillQuietUntil = Math.Max(_pillQuietUntil, Environment.TickCount64 + 2500);
            }
            else _gameBar.Stop();
            var decision = DesktopControls.Decide(settings, facts);
            // What the toggle acts on: the app or game in front (a game also while the in-game menu is open over it);
            // nothing for a game that can't be kept; the one before otherwise (Scarlett, Game Bar, the lock screen or
            // nothing in front).
            if (decision.CanToggle && decision.App != null)
                _last = (decision.App, facts.ProgramPath, decision.CountsAsGame, decision.GameKey, decision.GameKey != null ? facts.KnownGame : null);
            else if (facts.KnownGame != null) _last = null;
            PublishAppState(settings);

            if (!decision.On || decision.App == null)
            {
                TurnOff(decision.Reason);
                return;
            }
            if (_snapshot == null)
            {
                long now = Environment.TickCount64;
                if (_candidate != window) { _candidate = window; _candidateSince = now; }
                long wait = TurnOnDelayMs - (now - _candidateSince);
                if (wait > 0)
                {
                    _turnOn.Interval = TimeSpan.FromMilliseconds(wait + 5);
                    _turnOn.Start();
                    return;
                }
            }
            var snapshot = BuildSnapshot(settings, window, foregroundPid, decision.App, decision.PointerOnly);
            var current = _snapshot;
            if (current == null || !current.SameAs(snapshot)) _snapshot = snapshot;
            // Game Bar takes the same keys, and only its widget tells Scarlett when it comes up: without the widget
            // running they pass, as they did before, rather than leave Game Bar without the controller.
            bool keysPass = !CommandCenterBridge.WidgetRunning;
            if (keysPass != _keysPass)
            {
                _keysPass = keysPass;
                DebugLogger.Log(keysPass
                    ? "[Desktop] Windows' controller keys pass: the Command Center widget isn't running, so Game Bar coming up can't be told"
                    : "[Desktop] Windows' controller keys are held back");
            }
            // Over a pointer-only surface (Start, Search, the notification centre) Windows' own controller keys are what
            // drive it, so they are never held back there.
            GamepadKeyMute.Set(keysPass || decision.PointerOnly ? IntPtr.Zero : window);
            if (current == null) TurnOn(settings, quiet: decision.PointerOnly);
            // With the window's class: what tells one of an app's windows from another (File Explorer, the desktop, a switcher).
            Announce($"on for {decision.App} [{facts.WindowClass}]{(decision.Reason != decision.App ? $" ({decision.Reason})" : "")}");
        }

        /// <param name="quiet">No pill and no first-time layout card: over a pointer-only surface (Start opened from Scarlett),
        /// where neither says what the buttons do there.</param>
        private void TurnOn(DesktopControlsSettings settings, bool quiet = false)
        {
            _candidate = IntPtr.Zero;
            _turnOn.Stop();
            Interlocked.Exchange(ref _sendFailures, 0);
            BackgroundGamepad.SetDesktopActive(true);
            GameControllerMapping.SetDesktop(true);
            // The pointer shows over Scarlett's own window too, behind a file picker or a windowed game in Xbox mode.
            PointerHider.DesktopControlsDriving(true);
            StartOutput();
            long now = Environment.TickCount64;
            if (!quiet && !settings.IntroShown)
            {
                // The first time ever: the layout card, once. Saved after this refresh is done (saving refreshes again).
                OpenCard(intro: true);
                _dispatcher.TryEnqueue(SaveIntroShown);
            }
            else if (!quiet && now >= _pillQuietUntil && (_offSince == long.MinValue || now - _offSince >= PillAfterOffMs))
            {
                bool rightPointer = DesktopMap.StickMode(settings, left: false) == DesktopMap.StickPointer;
                DesktopControlsOverlay.ShowPill(L10n.Get("DesktopControls"), L10n.Get(rightPointer ? "DesktopPillOn" : "DesktopPillOnNoPointer"));
            }
        }

        private void TurnOff(string why)
        {
            _candidate = IntPtr.Zero;
            _turnOn.Stop();
            bool wasOn = _snapshot != null;
            _snapshot = null;
            GamepadKeyMute.Set(IntPtr.Zero);
            StopOutput();
            BackgroundGamepad.SetDesktopActive(false);
            GameControllerMapping.SetDesktop(false);
            PointerHider.DesktopControlsDriving(false);
            if (_cardOpen) CloseCard();
            if (wasOn) _offSince = Environment.TickCount64;
            Announce($"off ({why})");
        }

        private static void SaveIntroShown()
        {
            var settings = SettingsStore.Data.DesktopControls ?? new DesktopControlsSettings();
            if (settings.IntroShown) return;
            var next = settings.Copy();
            next.IntroShown = true;
            SettingsStore.Data.DesktopControls = next;
            SettingsStore.Save();
        }

        /// <summary>Log when the state changes, not on every refresh.</summary>
        private void Announce(string state)
        {
            if (state == _state) return;
            _state = state;
            DebugLogger.Log("[Desktop] " + state);
        }

        private void PublishAppState(DesktopControlsSettings settings)
        {
            Volatile.Write(ref _appState, _last is { } last
                ? new DesktopAppState(last.App, last.GameName ?? FriendlyName(last.App, last.Path), OnFor(settings, last))
                : null);
        }

        /// <summary>Whether desktop controls are set to be on for what the toggle acts on: a game by its key, an app by the lists.</summary>
        private static bool OnFor(DesktopControlsSettings settings, (string App, string? Path, bool CountsAsGame, string? GameKey, string? GameName) target) =>
            target.GameKey is { } key ? DesktopControls.OnInGame(settings, key) : DesktopControls.OnFor(settings, target.App, target.CountsAsGame);

        /// <summary>
        /// Desktop controls are set to be on in this library game. Esc is then no pause (in a browser it leaves full screen
        /// or stops a page loading), so the in-game menu and Quick Resume don't press it. Any thread.
        /// </summary>
        internal static bool OnInGame(string gameKey) =>
            DesktopControls.OnInGame(SettingsStore.Data.DesktopControls ?? new DesktopControlsSettings(), gameKey);

        // ------------------------------------------------------------------ the toggle

        /// <summary>
        /// Turn desktop controls off, or on again, for the app or library game in front, or, while Scarlett or Game Bar is
        /// in front, for the last other one that was. Saved in the off and on lists (DesktopMap.WithApp), for a game in
        /// its own list (DesktopMap.WithGame), and said in the pill. Turning them on while they are switched off in
        /// Settings switches them on there too: the person asked for them. UI thread.
        /// </summary>
        internal static void Toggle() => _instance?.ToggleNow();

        private void ToggleNow()
        {
            if (_disposed) return;
            Refresh();
            if (_last is not { } target)
            {
                DebugLogger.Log("[Desktop] toggle: nothing in front to turn desktop controls on or off for");
                return;
            }
            var settings = SettingsStore.Data.DesktopControls ?? new DesktopControlsSettings();
            bool on = OnFor(settings, target);
            var next = target.GameKey is { } key
                ? DesktopMap.WithGame(settings, key, !on)
                : DesktopMap.WithApp(settings, target.App, !on, target.CountsAsGame);
            if (!on) next.Enabled = true;
            DebugLogger.Log($"[Desktop] turned {(on ? "off" : "on")} in {target.GameName ?? target.App} by hand");
            // The toggle's own pill is the one to see, not "on" from the refresh the save causes.
            _pillQuietUntil = Environment.TickCount64 + 2500;
            string name = target.GameName ?? FriendlyName(target.App, target.Path);
            DesktopControlsOverlay.ShowPill(L10n.Get("DesktopControls"),
                name.Length == 0 ? L10n.Get("DesktopPillOff") : L10n.Format(on ? "DesktopPillOffIn0" : "DesktopPillOnIn0", name));
            SettingsStore.Data.DesktopControls = next;
            SettingsStore.Save();
        }

        /// <summary>An app's name for people: the program's file description ("Microsoft Edge"), else its file name without ".exe".</summary>
        private static string FriendlyName(string app, string? path)
        {
            string key = path ?? app;
            if (Names.TryGetValue(key, out var known)) return known;
            string name = "";
            try
            {
                if (path != null && File.Exists(path)) name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? "";
            }
            catch { }
            if (name.Length == 0) name = app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;
            Names[key] = name;
            return name;
        }

        /// <summary>
        /// The process a window belongs to, for people and for the library: a Store app's frame (ApplicationFrameHost)
        /// counts as the app inside it. 0 when there is none.
        /// </summary>
        internal static int WindowProcessId(IntPtr window)
        {
            if (window == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(window, out uint raw);
            int pid = (int)raw;
            if (ClassName(window) == "ApplicationFrameWindow" && HostedProcess(window) is int hosted) pid = hosted;
            return pid;
        }

        /// <summary>
        /// The name for people of the program a window belongs to, as the desktop controls pill names it ("Microsoft
        /// Edge"); null when it can't be read (no window, a protected process). Quick access's header over a program
        /// outside the library. UI thread or any.
        /// </summary>
        internal static string? ProgramName(IntPtr window)
        {
            int pid = WindowProcessId(window);
            if (pid <= 4 || pid == Environment.ProcessId || ProgramPath(pid) is not { Length: > 0 } path) return null;
            var name = FriendlyName(Path.GetFileName(path), path);
            return name.Length > 0 ? name : null;
        }

        // ------------------------------------------------------------------ the layout card

        /// <summary>Open the layout card (any thread): the output thread stops running button functions at once.</summary>
        private void OpenCard(bool intro)
        {
            _cardIntro = intro;
            _cardOpen = true;
            if (_dispatcher.HasThreadAccess) ShowCardNow();
            else _dispatcher.TryEnqueue(ShowCardNow);
        }

        private void ShowCardNow()
        {
            if (!_cardOpen) return;
            if (_snapshot is not { } snapshot) { CloseCard(); return; }
            try { DesktopControlsOverlay.ShowCard(BuildCard(snapshot.Settings, inGame: _last?.GameKey != null)); }
            catch (Exception ex) { DebugLogger.Log($"[Desktop] the layout card can't be shown: {ex.Message}"); CloseCard(); return; }
            _introTimer.Stop();
            if (_cardIntro) _introTimer.Start();
        }

        /// <summary>Close the layout card (any thread).</summary>
        private void CloseCard()
        {
            _cardOpen = false;
            _cardIntro = false;
            DesktopControlsOverlay.HideCard();
        }

        private enum CardChoice { ChangeLayout, OffHere, Close }

        /// <summary>A button on the layout card was pressed (output thread): close it, and do what was chosen on the UI thread.</summary>
        private void Choose(CardChoice choice)
        {
            CloseCard();
            if (choice == CardChoice.ChangeLayout) _dispatcher.TryEnqueue(() => LayoutRequested?.Invoke());
            else if (choice == CardChoice.OffHere) _dispatcher.TryEnqueue(ToggleNow);
        }

        /// <summary>
        /// The card's content from the settings in use, in three columns: triggers, bumpers, sticks and the small buttons
        /// on the left and in the middle, the face buttons and the paddles (where Scarlett writes the chip) on the right.
        /// </summary>
        private static DesktopCard BuildCard(DesktopControlsSettings settings, bool inGame)
        {
            DesktopCardRow Row(GamepadInputId id, string? cap = null, string? note = null) =>
                new(cap ?? DesktopMapNames.Button(id), DesktopMapNames.Function(settings, id), note);
            DesktopCardRow Stick(bool leftStick) =>
                new(L10n.Get(leftStick ? "DesktopCardLeftStick" : "DesktopCardRightStick"), DesktopMapNames.StickMode(DesktopMap.StickMode(settings, leftStick)));

            var left = new List<DesktopCardRow>
            {
                Row(GamepadInputId.LT, "LT"), Row(GamepadInputId.LB, "LB"), Stick(leftStick: true),
                new(L10n.Get("DesktopCardDPad"), DPadText(settings)), Row(GamepadInputId.View),
            };
            var middle = new List<DesktopCardRow>
            {
                Row(GamepadInputId.RT, "RT"), Row(GamepadInputId.RB, "RB"), Stick(leftStick: false),
                Row(GamepadInputId.RS, "RS"), Row(GamepadInputId.Menu, note: L10n.Get("DesktopCardHoldMenu")),
            };
            var right = new List<DesktopCardRow>
            {
                Row(GamepadInputId.A, "A"), Row(GamepadInputId.B, "B"), Row(GamepadInputId.X, "X"), Row(GamepadInputId.Y, "Y"),
            };
            if (GameControllerMapping.HardwareRemappingAvailable)
            {
                string Paddle(GamepadInputId id) => GameControllerMapping.IsSecondaryPaddle(id) ? L10n.Get("SecondaryFunction") : DesktopMapNames.Function(settings, id);
                right.Add(new(L10n.Get("DesktopCardPaddles"), Paddle(GamepadInputId.BackLeft) + " · " + Paddle(GamepadInputId.BackRight)));
            }
            var hints = new List<DesktopCardRow>
            {
                new("A", L10n.Get("DesktopCardChange")), new("Y", L10n.Get(inGame ? "DesktopCardOffInGame" : "DesktopCardOffHere")), new("B", L10n.Get("DesktopCardClose")),
            };
            return new DesktopCard(L10n.Get("DesktopControls"), new IReadOnlyList<DesktopCardRow>[] { left, middle, right }, hints);
        }

        /// <summary>"Arrow keys" when the D-pad is the four arrow keys, otherwise its four functions in a line.</summary>
        private static string DPadText(DesktopControlsSettings settings)
        {
            bool Is(GamepadInputId id, int vk) => DesktopMap.Get(settings, id).Key == vk;
            if (Is(GamepadInputId.DPadUp, 0x26) && Is(GamepadInputId.DPadDown, 0x28) && Is(GamepadInputId.DPadLeft, 0x25) && Is(GamepadInputId.DPadRight, 0x27))
                return L10n.Get("DesktopStickArrows");
            return $"↑ {DesktopMapNames.Function(settings, GamepadInputId.DPadUp)} · ↓ {DesktopMapNames.Function(settings, GamepadInputId.DPadDown)} · "
                + $"← {DesktopMapNames.Function(settings, GamepadInputId.DPadLeft)} · → {DesktopMapNames.Function(settings, GamepadInputId.DPadRight)}";
        }

        // ------------------------------------------------------------------ what is in front

        /// <summary>The window in front, its own process, and the facts the rules need. UI thread.</summary>
        private (IntPtr Window, int ForegroundPid, DesktopFacts Facts) Gather(bool menu)
        {
            var window = GetForegroundWindow();
            uint raw = 0;
            if (window != IntPtr.Zero) GetWindowThreadProcessId(window, out raw);
            int pid = (int)raw;
            string windowClass = window != IntPtr.Zero ? ClassName(window) : "";
            // A Store app's window is a frame owned by ApplicationFrameHost; the app itself owns the CoreWindow inside it.
            int appPid = pid;
            if (windowClass == "ApplicationFrameWindow" && HostedProcess(window) is int hosted) appPid = hosted;
            // A dialog Windows shows for Scarlett (the program picker of Add game) is driven as an app: only Scarlett's
            // own screens count as Scarlett in front.
            bool scarlett = pid == Environment.ProcessId && ScarlettScreens.IsScreen(window);
            string? path = scarlett || appPid <= 4 ? null : ProgramPath(appPid);
            // Looked up with the in-game menu open too, so the toggle there acts on the game behind it.
            var game = scarlett ? null : GameInFront(appPid);
            return (window, pid, new DesktopFacts
            {
                Sleeping = SleepCoordinator.Active,
                OnboardingDone = SettingsStore.Data.OnboardingCompleted,
                ControllerHolder = GyroAimService.ControllerHolder,
                ScarlettInFront = scarlett,
                MenuOpen = menu,
                GameBarOnScreen = CommandCenterBridge.GameBarOnScreen,
                KnownGame = game?.Name,
                KnownGameKey = game?.Key,
                ProcessId = appPid,
                ProgramPath = path,
                WindowClass = windowClass,
                FullScreen = window != IntPtr.Zero && FullScreen(window),
                OpenedTaskView = _taskView.Update(window, pid != Environment.ProcessId && windowClass == DesktopControls.XboxTaskViewClass, Environment.TickCount64),
            });
        }

        /// <summary>Which ShellHost frame is the Task View Scarlett opened (Xbox mode). UI thread.</summary>
        private readonly XboxTaskViewMark _taskView = new();

        /// <summary>
        /// Scarlett sent Win + Tab (CommandCenterBridge.RunAction): the ShellHost frame that comes to front next is Task
        /// View. Looked at again shortly after, for a frame that was already in front (no foreground change). Any thread.
        /// </summary>
        internal static void TaskViewSent()
        {
            var me = _instance;
            if (me == null) return;
            long now = Environment.TickCount64;
            me._dispatcher.TryEnqueue(() =>
            {
                if (_instance != me) return;
                me._taskView.Sent(now);
                var again = me._dispatcher.CreateTimer();
                again.IsRepeating = false;
                again.Interval = TimeSpan.FromMilliseconds(700);
                again.Tick += (_, _) => { if (_instance == me) me.Refresh(); };
                again.Start();
            });
        }

        /// <summary>The game whose window is in front, looked up again only when the process changes.</summary>
        private Game? GameInFront(int pid)
        {
            if (pid != _resolvedPid)
            {
                _resolvedPid = pid;
                _resolvedGame = PowerService.GameForForegroundProcess(pid);
            }
            return _resolvedGame;
        }

        private static string ClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        private static int? HostedProcess(IntPtr frame)
        {
            var core = FindWindowEx(frame, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core == IntPtr.Zero) return null;
            GetWindowThreadProcessId(core, out uint pid);
            return pid == 0 ? null : (int)pid;
        }

        private static string? ProgramPath(int pid)
        {
            var h = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, (uint)pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int length = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref length) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>The window covers its monitor exactly, with no caption (DesktopControls.CoversMonitor).</summary>
        private static bool FullScreen(IntPtr hwnd)
        {
            if (!GetWindowRect(hwnd, out var r) || !MonitorBounds(hwnd, out var m)) return false;
            bool caption = (GetWindowLong(hwnd, -16 /*GWL_STYLE*/) & 0x00C00000 /*WS_CAPTION*/) == 0x00C00000;
            return DesktopControls.CoversMonitor(r.Left, r.Top, r.Right, r.Bottom, m.Left, m.Top, m.Right, m.Bottom, caption);
        }

        private static bool MonitorBounds(IntPtr hwnd, out RECT bounds)
        {
            bounds = default;
            var monitor = MonitorFromWindow(hwnd, 2 /*MONITOR_DEFAULTTONEAREST*/);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return false;
            bounds = info.rcMonitor;
            return true;
        }

        // ------------------------------------------------------------------ the snapshot for the output thread

        // Bits for the back paddles beside XInput's buttons and the trigger bits; the paddles are read through the
        // stand-in keys their chip types (GameControllerMapping.BackDown).
        private const uint PaddleLeft = 1u << 18, PaddleRight = 1u << 19;
        private const uint ViewBit = 0x0020, MenuBit = 0x0010, ABit = 0x1000, BBit = 0x2000, YBit = 0x8000;

        /// <summary>A button's function, resolved once for the output thread.</summary>
        private sealed class Binding
        {
            public GamepadInputId Id;
            public uint Mask;
            public DesktopFunctionKind Kind;
            /// <summary>Key functions: the keys, modifiers first.</summary>
            public ushort[] Keys = Array.Empty<ushort>();
            /// <summary>Key functions: the key sent again while held (0: it doesn't repeat, a modifier).</summary>
            public ushort RepeatKey;
            /// <summary>Mouse functions: 0 left, 1 right, 2 middle, 3 slow pointer.</summary>
            public int Mouse = -1;
            public string? Action;
        }

        /// <summary>What the output thread works from. Never changed once published.</summary>
        private sealed class Snapshot
        {
            /// <summary>The settings object as stored (to tell a settings change from a window change).</summary>
            public DesktopControlsSettings Source = null!;
            public DesktopControlsSettings Settings = null!;
            public Binding[] Buttons = Array.Empty<Binding>();
            public Binding View = null!, Menu = null!;
            public string LeftStick = DesktopMap.StickScroll, RightStick = DesktopMap.StickPointer;
            public IntPtr Window;
            public int ForegroundPid;
            public string App = "";
            public double ScreenHeight;
            /// <summary>Aim assist: its strength in percent (0 = off), whether the target is outlined, and the monitor's height over 1080.</summary>
            public int AimStrength;
            public bool AimOutline;
            public double Scale = 1;
            /// <summary>Paddles read for their Desktop map function, and paddles set to Secondary function (the layer).</summary>
            public uint PaddleMask, SecondaryMask;
            /// <summary>Buttons whose function holds a mouse button (kept held when only the window in front changes).</summary>
            public uint MouseMask;
            /// <summary>Only the pointer and the mouse buttons run (DesktopControls.PointerOnlySettings); holding Menu opens no card.</summary>
            public bool PointerOnly;

            public bool SameAs(Snapshot other) =>
                ReferenceEquals(Source, other.Source) && Window == other.Window && ScreenHeight == other.ScreenHeight
                && PaddleMask == other.PaddleMask && SecondaryMask == other.SecondaryMask && PointerOnly == other.PointerOnly;
        }

        private static Snapshot BuildSnapshot(DesktopControlsSettings source, IntPtr window, int foregroundPid, string app, bool pointerOnly)
        {
            var settings = pointerOnly ? DesktopControls.PointerOnlySettings(source) : source.Copy();
            bool paddles = GameControllerMapping.HardwareRemappingAvailable && !PowerService.ThirdPartyHasButtons;
            var s = new Snapshot
            {
                Source = source, Settings = settings, Window = window, ForegroundPid = foregroundPid, App = app, PointerOnly = pointerOnly,
                LeftStick = DesktopMap.StickMode(settings, left: true), RightStick = DesktopMap.StickMode(settings, left: false),
                ScreenHeight = MonitorBounds(window, out var m) && m.Bottom > m.Top ? m.Bottom - m.Top : 1080,
                AimStrength = DesktopMap.AimStrength(settings), AimOutline = settings.AimAssistOutline,
            };
            s.Scale = s.ScreenHeight / 1080.0;
            var buttons = new List<Binding>();
            foreach (var id in DesktopMap.Buttons)
            {
                uint mask = MaskOf(id);
                if (Handheld.IsBackButton(id))
                {
                    if (!paddles) continue;
                    if (GameControllerMapping.IsSecondaryPaddle(id)) { s.SecondaryMask |= mask; continue; }
                }
                var function = DesktopMap.Get(settings, id);
                var b = new Binding { Id = id, Mask = mask, Kind = DesktopMap.KindOf(function) };
                switch (b.Kind)
                {
                    case DesktopFunctionKind.Key:
                        b.Keys = KeyCombo.Keys(function.Key).ToArray();
                        b.RepeatKey = DesktopPointer.Repeats(function.Key) ? (ushort)KeyCombo.Key(function.Key) : (ushort)0;
                        break;
                    case DesktopFunctionKind.Mouse:
                        b.Mouse = Array.IndexOf(DesktopMap.MouseFunctions, function.Mouse);
                        if (b.Mouse is >= 0 and <= 2) s.MouseMask |= mask;
                        break;
                    case DesktopFunctionKind.Action:
                        b.Action = function.Action;
                        break;
                }
                if (Handheld.IsBackButton(id) && b.Kind != DesktopFunctionKind.Nothing) s.PaddleMask |= mask;
                if (id == GamepadInputId.View) s.View = b;
                else if (id == GamepadInputId.Menu) s.Menu = b;
                else buttons.Add(b);
            }
            s.Buttons = buttons.ToArray();
            s.View ??= new Binding { Id = GamepadInputId.View, Mask = ViewBit };
            s.Menu ??= new Binding { Id = GamepadInputId.Menu, Mask = MenuBit };
            return s;
        }

        private static uint MaskOf(GamepadInputId id) => id switch
        {
            GamepadInputId.View => ViewBit,
            GamepadInputId.Menu => MenuBit,
            GamepadInputId.BackLeft => PaddleLeft,
            GamepadInputId.BackRight => PaddleRight,
            _ => GameControllerMapping.Buttons.FirstOrDefault(b => b.Id == id).Mask,
        };

        // ------------------------------------------------------------------ output thread

        private static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        private void StartOutput()
        {
            StopOutput();
            int generation = Interlocked.Increment(ref _outputGeneration);
            var (delay, interval) = RepeatTiming();
            var thread = new Thread(() => RunOutput(generation, delay, interval)) { IsBackground = true, Name = "DesktopControls", Priority = ThreadPriority.AboveNormal };
            _output = thread;
            thread.Start();
        }

        /// <summary>Stop the output thread and wait for it (it lets go of everything it holds on the way out). UI thread.</summary>
        private void StopOutput()
        {
            Interlocked.Increment(ref _outputGeneration);
            var thread = _output;
            _output = null;
            if (thread == null) return;
            BackgroundGamepad.WakeWaiter();
            if (thread != Thread.CurrentThread && !thread.Join(250))
                DebugLogger.Log("[Desktop] the output thread didn't stop in time");
        }

        /// <summary>Windows' own key repeat delay and rate, or the defaults when they can't be read.</summary>
        private static (double Delay, double Interval) RepeatTiming()
        {
            int delay = 0, speed = 0;
            if (SystemParametersInfo(0x0016 /*SPI_GETKEYBOARDDELAY*/, 0, ref delay, 0) && SystemParametersInfo(0x000A /*SPI_GETKEYBOARDSPEED*/, 0, ref speed, 0))
                return DesktopPointer.RepeatTiming(delay, speed);
            return (DesktopPointer.DefaultRepeatDelay, DesktopPointer.DefaultRepeatInterval);
        }

        private void RunOutput(int generation, double repeatDelay, double repeatInterval)
        {
            IntPtr timer = IntPtr.Zero;
            var loop = new OutputLoop(this, repeatDelay, repeatInterval);
            try
            {
                timer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
                bool busy = true;
                double last = Now();
                while (Volatile.Read(ref _outputGeneration) == generation)
                {
                    if (busy) Wait(timer, BusyTick);
                    else BackgroundGamepad.WaitForReport(IdleWaitMs);
                    if (Volatile.Read(ref _outputGeneration) != generation) break;
                    double now = Now();
                    double elapsed = now - last;
                    last = now;
                    var snapshot = _snapshot;
                    if (snapshot == null) { busy = false; continue; }
                    try { busy = loop.Tick(snapshot, now, elapsed); }
                    catch (Exception ex)
                    {
                        if (Interlocked.Increment(ref _errors) <= 3) DebugLogger.Log($"[Desktop] output failed: {ex.Message}");
                        loop.ReleaseAll();
                        busy = false;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Desktop] output stopped after an error: {ex.Message}");
            }
            finally
            {
                try { loop.ReleaseAll(); } catch { }
                try { loop.LogPointerTiming(_snapshot); } catch { }
                try { loop.CloseAim(); } catch { }
                try { loop.ClosePointer(); } catch { }
                if (timer != IntPtr.Zero) CloseHandle(timer);
            }
        }

        /// <summary>Sleep until the next tick: a relative high-resolution waitable timer, or a 1 ms sleep without one.</summary>
        private static void Wait(IntPtr timer, long hundredNanoseconds)
        {
            if (timer != IntPtr.Zero)
            {
                long due = -hundredNanoseconds; // negative: relative to now
                if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                {
                    WaitForSingleObject(timer, 50);
                    return;
                }
            }
            Thread.Sleep(1);
        }

        /// <summary>Something was sent; Windows refusing it (an app running as administrator) is logged once per switch-on.</summary>
        private void Sent(bool ok)
        {
            if (!ok && Interlocked.Increment(ref _sendFailures) == 1)
                DebugLogger.Log("[Desktop] Windows refused the input; an app running as administrator doesn't take input from Scarlett");
        }

        private void RaiseAction(string action) => _dispatcher.TryEnqueue(() => { if (!_disposed) ActionRequested?.Invoke(action); });

        /// <summary>B was pressed with the touch keyboard up and it is still up: close it (UI thread, looking once more first).</summary>
        private void HideKeyboard() => _dispatcher.TryEnqueue(() =>
        {
            if (!OnScreenKeyboard.WindowShowing(out _)) { DebugLogger.Log("[Desktop] the touch keyboard closed by itself after B"); return; }
            DebugLogger.Log("[Desktop] closing the touch keyboard after B");
            OnScreenKeyboard.Toggle();
        });

        private readonly record struct Pad(uint Pressed, double LeftX, double LeftY, double RightX, double RightY);

        /// <summary>
        /// The output thread's own state and one tick of work: read the controller, run the buttons' functions, move the
        /// pointer and scroll. Not thread-safe: the output thread alone uses it. Per-tick work allocates nothing.
        /// </summary>
        private sealed class OutputLoop
        {
            private const double ForegroundEvery = 0.016, KeyboardCloseAfter = 0.15;
            /// <summary>Seconds the outline stays around a target once the pointer rests on it (what is there may change by itself).</summary>
            private const double OutlineRestSeconds = 5;
            /// <summary>
            /// Seconds the moving pointer must stay on one target before it is outlined: a pointer sweeping across a row
            /// of links doesn't flash a ring around each (every ring is a change on screen the pointer's drawing waits for).
            /// </summary>
            private const double OutlineDwellSeconds = 0.12;
            /// <summary>Seconds between pointer timing lines in the log, while the pointer is in use.</summary>
            private const double TimingEverySeconds = 30;
            /// <summary>A tick that comes later than this many seconds after the one before counts as late (a tick is 8 ms).</summary>
            private const double LateTickSeconds = 0.025;

            private readonly DesktopControlsService _service;
            private readonly List<ushort> _held = new(), _desired = new(), _ordered = new();
            private readonly PointerMotion _pointerLeft = new(), _pointerRight = new();
            private readonly ScrollMotion _scrollLeft = new(), _scrollRight = new();
            private readonly ArrowStick _arrowsLeft = new(), _arrowsRight = new();
            private readonly ViewMenuPresses _viewMenu = new();
            private readonly KeyRepeat _repeat;
            // Aim assist: the target finder and the outline exist only while its setting is on and the pointer has moved.
            private readonly DesktopAimAssist _assist = new();
            private DesktopTargets? _targets;
            private DesktopAimOutline? _outline;
            /// <summary>The part of a pixel aim assist's adjusted movement has left over, for the next tick.</summary>
            private double _aimRestX, _aimRestY;
            /// <summary>The pointer's last direction of travel, for the target finder's look ahead.</summary>
            private double _aimDirX, _aimDirY;
            private bool _aimPushed, _outlined;
            private int _outlinedX, _outlinedY;
            private double _outlinedAt;
            /// <summary>The target under the moving pointer and since when, until it has been there long enough to outline.</summary>
            private AimTarget _outlineCandidate;
            private bool _outlineHasCandidate;
            private double _outlineCandidateSince;
            // Pointer timing, for the log: a pointer that stutters shows here as late ticks or slow sends.
            private int _timedTicks, _timedLate;
            private double _timedGap, _timedSend, _timedSince = double.NaN;
            private bool _timedPointing;
            /// <summary>Looks at what Windows says about the mouse pointer while it is moved, and how many found it not showing.</summary>
            private int _cursorLooks, _cursorNotShowing, _cursorLast = 1;
            private double _cursorLookAt;
            /// <summary>Keeps the screen being drawn around the pointer while it moves (see DesktopPointerRefresh).</summary>
            private DesktopPointerRefresh? _refresh;
            private double _scale = 1;
            private double _now;
            private Snapshot? _last;
            private bool _first = true, _paused, _card, _layer;
            /// <summary>Buttons that must be let go before they do anything (held when desktop controls came on, and so on).</summary>
            private uint _blocked;
            private uint _previous;
            /// <summary>Buttons pressed while the touch keyboard showed: their key or action is held back for that press.</summary>
            private uint _gated;
            private int _mouseHeld;
            private ushort _repeatKey;
            private double _foregroundAt = double.NegativeInfinity, _keyboardCheckAt = double.NaN;
            private bool _foregroundMatches = true;
            private long _slotsScannedAt;
            private int _slotsConnected = 0b1111;
            private int _keyboardLogs;
            private bool? _keyboardSeen;
            /// <summary>The touch keyboard this tick: 0 not looked at yet, 1 hidden, 2 showing.</summary>
            private int _keyboardNow;

            public OutputLoop(DesktopControlsService service, double repeatDelay, double repeatInterval)
            {
                _service = service;
                _repeat = new KeyRepeat { Delay = repeatDelay, Interval = repeatInterval };
            }

            /// <summary>One tick. True while something is pushed or held, so the next tick comes soon.</summary>
            public bool Tick(Snapshot s, double now, double elapsed)
            {
                _now = now;
                _scale = s.Scale;
                var pad = ReadPad(s);
                uint pressed = pad.Pressed;

                if (_first)
                {
                    // A button already held when desktop controls came on does nothing until it has been let go once.
                    _first = false;
                    _blocked = pressed;
                }
                if (!ReferenceEquals(s, _last))
                {
                    if (_last != null)
                    {
                        // Another window, or other settings: nothing carries over. Only a mouse button held across a
                        // change of window stays down (clicking another window brings it to the front, mid-drag).
                        bool sameSettings = ReferenceEquals(s.Source, _last.Source);
                        ReleaseKeys();
                        if (!sameSettings) ReleaseMouse();
                        _blocked |= pressed & ~(sameSettings ? s.MouseMask : 0);
                        ResetSticks();
                    }
                    _last = s;
                }

                // Checked here, not only on the focus events: input must stop the moment the window in front changes.
                if (now - _foregroundAt >= ForegroundEvery)
                {
                    _foregroundAt = now;
                    _foregroundMatches = GetForegroundWindow() == s.Window;
                }
                if (_service._menu || SleepCoordinator.Active)
                {
                    Pause(pressed, keepMouse: false);
                    return false;
                }
                if (!_foregroundMatches)
                {
                    // Waiting for the UI thread to decide about the new window. Mouse buttons let go still go up.
                    Pause(pressed, keepMouse: true);
                    ApplyMouse(_mouseHeld & MouseWanted(s, pressed));
                    return _mouseHeld != 0;
                }
                _paused = false;

                _blocked &= pressed;
                uint live = pressed & ~_blocked;

                // The layout card: no button functions; A, Y, B and Menu answer it. The sticks keep working.
                if (_service._cardOpen)
                {
                    if (!_card)
                    {
                        _card = true;
                        ReleaseKeys();
                        ReleaseMouse();
                        _viewMenu.Reset();
                        _blocked |= pressed; // Menu, held to open it, must be let go before it can close it
                        live = 0;
                        _previous = 0;
                    }
                    uint pushed = live & ~_previous;
                    _previous = live;
                    if ((pushed & ABit) != 0) _service.Choose(CardChoice.ChangeLayout);
                    else if ((pushed & YBit) != 0) _service.Choose(CardChoice.OffHere);
                    else if ((pushed & (BBit | MenuBit)) != 0 || (pushed != 0 && _service._cardIntro)) _service.Choose(CardChoice.Close);
                    Sticks(s, pad, elapsed, slow: false);
                    return true;
                }
                if (_card)
                {
                    // Closed: the button that closed it (and any other held) mustn't run its function now.
                    _card = false;
                    _blocked |= pressed;
                    live = 0;
                }

                // The secondary layer: while a Secondary-function paddle is held, GameControllerMapping runs the other
                // buttons' secondary functions, so theirs here are held back (until each is let go).
                if ((pressed & s.SecondaryMask) != 0)
                {
                    if (!_layer)
                    {
                        _layer = true;
                        ReleaseKeys();
                        ReleaseMouse();
                        _viewMenu.Reset();
                    }
                    _blocked |= pressed;
                    live = 0;
                }
                else _layer = false;

                uint edges = live & ~_previous;
                _previous = live;
                _gated &= live;
                _keyboardNow = 0;

                // B closes the touch keyboard if it is still up a moment after B went down, whether or not Windows
                // closes it on B by itself.
                if ((edges & BBit) != 0 && Keyboard()) _keyboardCheckAt = now + KeyboardCloseAfter;
                if (!double.IsNaN(_keyboardCheckAt) && now >= _keyboardCheckAt)
                {
                    _keyboardCheckAt = double.NaN;
                    if (KeyboardShowing()) _service.HideKeyboard();
                }

                _desired.Clear();
                bool slow = false;
                int mouseWanted = 0;
                foreach (var b in s.Buttons)
                {
                    if ((live & b.Mask) == 0 || b.Mask == 0) continue;
                    bool edge = (edges & b.Mask) != 0;
                    if (edge && DesktopControls.HeldBackByKeyboard(b.Kind) && Keyboard()) _gated |= b.Mask;
                    if ((_gated & b.Mask) != 0) continue;
                    switch (b.Kind)
                    {
                        case DesktopFunctionKind.Key:
                            foreach (var key in b.Keys) Want(key);
                            if (edge && b.RepeatKey != 0) StartRepeat(b.RepeatKey, now);
                            break;
                        case DesktopFunctionKind.Mouse:
                            if (b.Mouse == 3) slow = true;
                            else if (b.Mouse >= 0) mouseWanted |= 1 << b.Mouse;
                            break;
                        case DesktopFunctionKind.Action:
                            if (edge && b.Action != null) _service.RaiseAction(b.Action);
                            break;
                    }
                }

                // View and Menu: a tap when let go; holding Menu opens the layout card.
                var taps = _viewMenu.Update((live & ViewBit) != 0, (live & MenuBit) != 0, now);
                if ((taps & ViewMenuEvents.TapView) != 0) Tap(s.View);
                if ((taps & ViewMenuEvents.TapMenu) != 0) Tap(s.Menu);
                if ((taps & ViewMenuEvents.HoldMenu) != 0 && !s.PointerOnly) _service.OpenCard(intro: false);

                // Sticks in arrow-keys mode hold arrow keys like buttons.
                bool arrows = Arrows(_arrowsLeft, s.LeftStick, pad.LeftX, pad.LeftY, now) | Arrows(_arrowsRight, s.RightStick, pad.RightX, pad.RightY, now);

                ApplyKeys();
                if (_repeatKey != 0)
                {
                    if (!_held.Contains(_repeatKey)) StopRepeat();
                    else if (_repeat.Due(now)) _service.Sent(GameSession.SetMappedKey(_repeatKey, down: true));
                }
                ApplyMouse(mouseWanted);
                bool moving = Sticks(s, pad, elapsed, slow);

                return pressed != 0 || _held.Count > 0 || _mouseHeld != 0 || moving || arrows || !double.IsNaN(_keyboardCheckAt);
            }

            /// <summary>Stop acting until things are back to normal: everything held goes up (mouse buttons too, unless keepMouse).</summary>
            private void Pause(uint pressed, bool keepMouse)
            {
                if (!_paused)
                {
                    _paused = true;
                    ReleaseKeys();
                    if (!keepMouse) ReleaseMouse();
                    ResetSticks();
                    _viewMenu.Reset();
                    _previous = 0;
                }
                if (!keepMouse && _mouseHeld != 0) ReleaseMouse();
                _blocked |= pressed & ~(keepMouse ? MouseButtonsHeld() : 0);
            }

            /// <summary>The buttons whose mouse button is held now (they stay held through a change of window).</summary>
            private uint MouseButtonsHeld()
            {
                uint mask = 0;
                if (_last == null) return 0;
                foreach (var b in _last.Buttons)
                    if (b.Mouse is >= 0 and <= 2 && (_mouseHeld & (1 << b.Mouse)) != 0) mask |= b.Mask;
                return mask;
            }

            private static int MouseWanted(Snapshot s, uint pressed)
            {
                int wanted = 0;
                foreach (var b in s.Buttons)
                    if (b.Mouse is >= 0 and <= 2 && (pressed & b.Mask) != 0) wanted |= 1 << b.Mouse;
                return wanted;
            }

            /// <summary>A View or Menu function as a tap: keys down and up, a click, or the action.</summary>
            private void Tap(Binding b)
            {
                if (DesktopControls.HeldBackByKeyboard(b.Kind) && Keyboard()) return;
                PageChanged();
                switch (b.Kind)
                {
                    case DesktopFunctionKind.Key:
                        int pressed = 0; // which of the keys this tap put down (a key already held stays as it is)
                        for (int i = 0; i < b.Keys.Length && i < 30; i++)
                            if (!_held.Contains(b.Keys[i]))
                            {
                                _service.Sent(GameSession.SetMappedKey(b.Keys[i], down: true));
                                pressed |= 1 << i;
                            }
                        for (int i = Math.Min(b.Keys.Length, 30) - 1; i >= 0; i--)
                            if ((pressed & (1 << i)) != 0) _service.Sent(GameSession.SetMappedKey(b.Keys[i], down: false));
                        break;
                    case DesktopFunctionKind.Mouse:
                        if (b.Mouse is >= 0 and <= 2 && (_mouseHeld & (1 << b.Mouse)) == 0)
                        {
                            _service.Sent(GameSession.SetMouseButton(b.Mouse, down: true));
                            _service.Sent(GameSession.SetMouseButton(b.Mouse, down: false));
                        }
                        break;
                    case DesktopFunctionKind.Action:
                        if (b.Action != null) _service.RaiseAction(b.Action);
                        break;
                }
            }

            /// <summary>A stick in arrow-keys mode: the arrow keys it holds go into the wanted keys. True while it holds any.</summary>
            private bool Arrows(ArrowStick stick, string mode, double x, double y, double now)
            {
                if (mode != DesktopMap.StickArrows) { stick.Reset(); return false; }
                var before = stick.Held;
                var held = stick.Step(x, y);
                Arrow(StickArrows.Up, 0x26);
                Arrow(StickArrows.Down, 0x28);
                Arrow(StickArrows.Left, 0x25);
                Arrow(StickArrows.Right, 0x27);
                return held != StickArrows.None;

                void Arrow(StickArrows direction, ushort vk)
                {
                    if ((held & direction) == 0) return;
                    Want(vk);
                    if ((before & direction) == 0) StartRepeat(vk, now);
                }
            }

            private void Want(ushort key)
            {
                if (!_desired.Contains(key)) _desired.Add(key);
            }

            /// <summary>Only the key pressed last repeats, as on a keyboard.</summary>
            private void StartRepeat(ushort key, double now)
            {
                _repeatKey = key;
                _repeat.Start(now);
            }

            private void StopRepeat()
            {
                _repeatKey = 0;
                _repeat.Stop();
            }

            /// <summary>
            /// Press and release keys to match what is wanted: a key two held buttons share stays down until neither wants
            /// it; keys go up in the reverse of the order they went down; modifiers go down before any other key.
            /// </summary>
            private void ApplyKeys()
            {
                for (int i = _held.Count - 1; i >= 0; i--)
                    if (!_desired.Contains(_held[i]))
                    {
                        _service.Sent(GameSession.SetMappedKey(_held[i], down: false));
                        _held.RemoveAt(i);
                    }
                _ordered.Clear();
                foreach (var key in _desired) if (KeyCombo.FlagOf(key) != null) _ordered.Add(key);
                foreach (var key in _desired) if (KeyCombo.FlagOf(key) == null) _ordered.Add(key);
                foreach (var key in _ordered)
                    if (!_held.Contains(key))
                    {
                        PageChanged();
                        _service.Sent(GameSession.SetMappedKey(key, down: true));
                        _held.Add(key);
                    }
            }

            /// <summary>Press and release mouse buttons (bit 0 left, 1 right, 2 middle) to match what is wanted.</summary>
            private void ApplyMouse(int wanted)
            {
                for (int button = 0; button < 3; button++)
                {
                    int bit = 1 << button;
                    if (((wanted ^ _mouseHeld) & bit) == 0) continue;
                    bool down = (wanted & bit) != 0;
                    if (down) PageChanged(); // a click changes what is under the pointer
                    _service.Sent(GameSession.SetMouseButton(button, down));
                    if (down) _mouseHeld |= bit;
                    else _mouseHeld &= ~bit;
                }
            }

            /// <summary>
            /// The sticks by their modes: the pointer and the wheel. True while a pointer or scroll stick is pushed.
            /// </summary>
            private bool Sticks(Snapshot s, Pad pad, double elapsed, bool slow)
            {
                int dx = 0, dy = 0, vertical = 0, horizontal = 0;
                double push = 0;
                bool moving = false;
                Stick(s.LeftStick, pad.LeftX, pad.LeftY, _pointerLeft, _scrollLeft);
                Stick(s.RightStick, pad.RightX, pad.RightY, _pointerRight, _scrollRight);

                if (vertical != 0 || horizontal != 0) PageChanged(); // what was outlined scrolls away
                TimePointer(s, push > 0, elapsed);
                MovePointer(s, dx, dy, push, _mouseHeld != 0, elapsed);
                if (vertical != 0) _service.Sent(GameSession.Wheel(vertical, horizontal: false));
                if (horizontal != 0) _service.Sent(GameSession.Wheel(horizontal, horizontal: true));
                // A settle (aim assist's short glide once the stick is at rest) needs its ticks too.
                return moving || _assist.Settling;

                void Stick(string mode, double x, double y, PointerMotion pointer, ScrollMotion scroll)
                {
                    var (sx, sy) = DesktopPointer.ApplyDeadZone(x, y);
                    double magnitude = Math.Sqrt(sx * sx + sy * sy);
                    if (mode == DesktopMap.StickPointer)
                    {
                        var (mx, my) = pointer.Step(x, y, elapsed, s.ScreenHeight, s.Settings.PointerSpeed, slow);
                        dx += mx;
                        dy += my;
                        push = Math.Max(push, magnitude);
                        moving |= magnitude > 0;
                    }
                    else pointer.Reset();
                    if (mode == DesktopMap.StickScroll)
                    {
                        var (v, h) = scroll.Step(x, y, elapsed, s.Settings.ScrollSpeed);
                        vertical += v;
                        horizontal += h;
                        moving |= magnitude > 0;
                    }
                    else scroll.Reset();
                }
            }

            /// <summary>
            /// The pointer step: this tick's movement in whole pixels, before it is sent. <paramref name="push"/> is how far
            /// the pointer stick is pushed (0–1, after the dead zone) and <paramref name="buttonHeld"/> whether a mouse
            /// button is held (a drag). With aim assist on, the movement goes through DesktopAimAssist first (slower over
            /// a target, bent a little toward one nearby, a short glide onto one when the stick comes to rest) and the
            /// target under the pointer is outlined. The movement is sent as an absolute position (the pointer's position
            /// plus the step, clamped to the virtual desktop), so Windows' pointer acceleration doesn't change it.
            /// </summary>
            private void MovePointer(Snapshot s, int dx, int dy, double push, bool buttonHeld, double elapsed)
            {
                if (s.AimStrength <= 0)
                {
                    if (_targets != null || _outline != null) CloseAim();
                }
                else if (push > 0 || _aimPushed || _assist.Settling)
                {
                    AimedMove(s, dx, dy, push, buttonHeld, elapsed);
                    return;
                }
                else if (_outlined)
                {
                    // At rest with a target outlined: until something else moves the pointer, or for a few seconds.
                    if (_now - _outlinedAt > OutlineRestSeconds
                        || !GameSession.CursorPosition(out int cx, out int cy) || Math.Abs(cx - _outlinedX) > 2 || Math.Abs(cy - _outlinedY) > 2)
                        HideOutline();
                }
                if (dx == 0 && dy == 0) return;
                if (!GameSession.CursorPosition(out int x, out int y)) return;
                Send(x + dx, y + dy);
            }

            /// <summary>The pointer step with aim assist: also runs on the ticks just after the stick came to rest (the settle).</summary>
            private void AimedMove(Snapshot s, int dx, int dy, double push, bool buttonHeld, double elapsed)
            {
                if (!GameSession.CursorPosition(out int x, out int y)) return;
                _targets ??= new DesktopTargets();
                if (dx != 0 || dy != 0) { _aimDirX = dx; _aimDirY = dy; }
                if (push > 0) _targets.Request(x, y, _aimDirX, _aimDirY, s.Scale);
                var found = _targets.For(x, y, s.Scale);
                var (ax, ay) = _assist.Apply(x, y, dx, dy, push, elapsed, found, s.AimStrength, s.Scale, buttonHeld);
                _aimPushed = push > 0;
                _aimRestX += ax;
                _aimRestY += ay;
                int mx = (int)_aimRestX, my = (int)_aimRestY; // towards zero; the rest stays for the next tick
                _aimRestX -= mx;
                _aimRestY -= my;
                if (!_aimPushed && !_assist.Settling) _aimRestX = _aimRestY = _aimDirX = _aimDirY = 0;
                if (mx != 0 || my != 0) Send(x + mx, y + my);

                if (!s.AimOutline || buttonHeld) HideOutline();
                else if (DesktopAimAssist.Under(x + mx, y + my, found, s.Scale) is { } target)
                {
                    if (!_outlineHasCandidate || target != _outlineCandidate)
                    {
                        // Another target: its ring comes once the pointer has stayed on it a moment, or stops on it.
                        HideOutline();
                        _outlineCandidate = target;
                        _outlineHasCandidate = true;
                        _outlineCandidateSince = _now;
                    }
                    if (!_aimPushed || _now - _outlineCandidateSince >= OutlineDwellSeconds)
                    {
                        _outline ??= new DesktopAimOutline();
                        _outline.Show(target, s.Scale);
                        _outlined = true;
                        _outlinedX = x + mx;
                        _outlinedY = y + my;
                        _outlinedAt = _now;
                    }
                }
                else if (found.Length > 0 || _aimPushed) HideOutline();
            }

            private void Send(int x, int y)
            {
                long started = Stopwatch.GetTimestamp();
                bool sent = GameSession.MoveMouseTo(x, y);
                double took = Stopwatch.GetElapsedTime(started).TotalSeconds;
                if (took > _timedSend) _timedSend = took;
                _service.Sent(sent);
                if (sent) (_refresh ??= new DesktopPointerRefresh()).Moved(x, y, _scale);
                // The movement is the controller's, not a mouse: it mustn't leave the pointer showing over Scarlett.
                if (sent) PointerHider.GyroMoved();
            }

            /// <summary>
            /// A click, key or scroll went out: what is on screen may have moved, so nothing stays outlined and the target
            /// finder forgets the targets it remembers.
            /// </summary>
            private void PageChanged()
            {
                HideOutline();
                _targets?.Forget();
            }

            private void HideOutline()
            {
                _outlineHasCandidate = false;
                if (!_outlined) return;
                _outlined = false;
                _outline?.Hide();
            }

            /// <summary>
            /// Keeps the pointer's timing while a pointer stick is pushed, and writes it to the log every so often: how
            /// many ticks, the longest wait between two, how many came late, the longest a movement took to send, and
            /// how often and how slowly the outline's window changed.
            /// </summary>
            private void TimePointer(Snapshot s, bool pointing, double elapsed)
            {
                if (pointing && _timedPointing)
                {
                    _timedTicks++;
                    if (elapsed > _timedGap) _timedGap = elapsed;
                    if (elapsed > LateTickSeconds) _timedLate++;
                    if (_now - _cursorLookAt >= 0.1)
                    {
                        _cursorLookAt = _now;
                        _cursorLast = DesktopPointerRefresh.CursorState();
                        _cursorLooks++;
                        if (_cursorLast != 1) _cursorNotShowing++;
                    }
                }
                _timedPointing = pointing;
                if (double.IsNaN(_timedSince)) _timedSince = _now;
                if (_now - _timedSince >= TimingEverySeconds) LogPointerTiming(s);
            }

            /// <summary>Write the pointer's timing since the last line, if the pointer was used.</summary>
            public void LogPointerTiming(Snapshot? s)
            {
                _timedSince = _now;
                if (_timedTicks > 0)
                {
                    string aim = s == null || s.AimStrength <= 0 ? "aim assist off" : $"aim assist {s.AimStrength}%";
                    if (_outline != null)
                    {
                        var (updates, longest) = _outline.TakeTiming();
                        aim += $", outline changed {updates} times (longest {longest:0.0} ms)";
                    }
                    string cursor = _cursorNotShowing == 0 ? "Windows had the pointer showing"
                        : $"Windows had the pointer not showing in {_cursorNotShowing} of {_cursorLooks} looks (last: {_cursorLast})";
                    DebugLogger.Log($"[Desktop] pointer: {_timedTicks} ticks, longest gap {_timedGap * 1000:0} ms, {_timedLate} late, longest send {_timedSend * 1000:0.0} ms; {cursor}; {aim}");
                }
                _cursorLooks = _cursorNotShowing = 0;
                _timedTicks = _timedLate = 0;
                _timedGap = _timedSend = 0;
            }

            /// <summary>Aim assist starts over: no settle under way, nothing outlined.</summary>
            private void ResetAim()
            {
                _assist.Reset();
                _aimPushed = false;
                _aimRestX = _aimRestY = _aimDirX = _aimDirY = 0;
                HideOutline();
            }

            /// <summary>
            /// Let go of the target finder and the outline (aim assist was switched off, or desktop controls are going
            /// off). Their threads are ended from the thread pool: ending them waits for a scan in progress, and the UI
            /// thread waits for this one.
            /// </summary>
            public void CloseAim()
            {
                ResetAim();
                var targets = _targets;
                var outline = _outline;
                _targets = null;
                _outline = null;
                if (targets == null && outline == null) return;
                outline?.Hide();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { targets?.Dispose(); } catch { }
                    try { outline?.Dispose(); } catch { }
                });
            }

            /// <summary>Desktop controls are going off: the pointer refresh window goes too (ended from the thread pool, as above).</summary>
            public void ClosePointer()
            {
                var refresh = _refresh;
                _refresh = null;
                if (refresh != null) ThreadPool.QueueUserWorkItem(_ => { try { refresh.Dispose(); } catch { } });
            }

            private void ResetSticks()
            {
                _pointerLeft.Reset();
                _pointerRight.Reset();
                _scrollLeft.Reset();
                _scrollRight.Reset();
                _arrowsLeft.Reset();
                _arrowsRight.Reset();
                ResetAim();
            }

            private void ReleaseKeys()
            {
                for (int i = _held.Count - 1; i >= 0; i--) _service.Sent(GameSession.SetMappedKey(_held[i], down: false));
                _held.Clear();
                StopRepeat();
            }

            private void ReleaseMouse() => ApplyMouse(0);

            /// <summary>Let go of every key and mouse button held.</summary>
            public void ReleaseAll()
            {
                ReleaseKeys();
                ReleaseMouse();
                _desired.Clear();
            }

            /// <summary>Whether the touch keyboard shows, looked at once per tick at most, and only when a press needs it.</summary>
            private bool Keyboard()
            {
                if (_keyboardNow == 0) _keyboardNow = KeyboardShowing() ? 2 : 1;
                return _keyboardNow == 2;
            }

            /// <summary>Whether the touch keyboard shows, logging what it reports the first time and when that changes (a few times).</summary>
            private bool KeyboardShowing()
            {
                bool showing = OnScreenKeyboard.WindowShowing(out string how);
                if (_keyboardSeen != showing && _keyboardLogs < 8)
                {
                    _keyboardLogs++;
                    DebugLogger.Log($"[Desktop] touch keyboard {(showing ? "showing" : "not showing")} ({how})");
                }
                _keyboardSeen = showing;
                return showing;
            }

            /// <summary>
            /// Both sticks and every button: XInput where Windows delivers it to Scarlett, OR-ed with the controller's raw
            /// reports, which reach Scarlett with another app in front (BackgroundGamepad); each stick is whichever source
            /// shows it pushed further. Triggers count as buttons past half travel. The back paddles are read through the
            /// stand-in keys their chip types. Empty XInput slots are looked at again once a second only.
            /// </summary>
            private Pad ReadPad(Snapshot s)
            {
                long tick = Environment.TickCount64;
                bool rescan = tick - _slotsScannedAt > 1000;
                if (rescan) _slotsScannedAt = tick;
                uint pressed = 0;
                double lx = 0, ly = 0, rx = 0, ry = 0;
                for (uint slot = 0; slot < 4; slot++)
                {
                    int bit = 1 << (int)slot;
                    if (!rescan && (_slotsConnected & bit) == 0) continue;
                    if (XInputGetState(slot, out var state) == 0)
                    {
                        _slotsConnected |= bit;
                        pressed |= DesktopControls.PressedMask(state.Buttons, state.LeftTrigger / 255.0, state.RightTrigger / 255.0);
                        Pick(ref lx, ref ly, Axis(state.LeftX), Axis(state.LeftY));
                        Pick(ref rx, ref ry, Axis(state.RightX), Axis(state.RightY));
                    }
                    else _slotsConnected &= ~bit;
                }
                var raw = BackgroundGamepad.Current;
                pressed |= DesktopControls.PressedMask(GyroAimService.XInputButtons(raw.Buttons), raw.LeftTrigger, raw.RightTrigger);
                Pick(ref lx, ref ly, raw.X, raw.Y);
                Pick(ref rx, ref ry, raw.RightX, raw.RightY);
                uint paddles = s.PaddleMask | s.SecondaryMask;
                if ((paddles & PaddleLeft) != 0 && GameControllerMapping.BackDown(GamepadInputId.BackLeft)) pressed |= PaddleLeft;
                if ((paddles & PaddleRight) != 0 && GameControllerMapping.BackDown(GamepadInputId.BackRight)) pressed |= PaddleRight;
                return new Pad(pressed, lx, ly, rx, ry);
            }

            private static double Axis(short value) => Math.Clamp(value / 32767.0, -1, 1);

            private static void Pick(ref double x, ref double y, double nx, double ny)
            {
                if (nx * nx + ny * ny > x * x + y * y) { x = nx; y = ny; }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            SettingsStore.Changed -= OnSettingsChanged;
            ForegroundMonitor.Changed -= OnForegroundChanged;
            CommandCenterBridge.GameBarShown -= Refresh;
            PowerService.ControlStatusChanged -= Refresh;
            _maintenance.Stop();
            _gameBar.Stop();
            _introTimer.Stop();
            TurnOff("Scarlett is closing");
            DesktopControlsOverlay.HideAll();
            if (_instance == this) _instance = null;
        }

        // ------------------------------------------------------------------ Win32

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        [DllImport("xinput1_4.dll")] private static extern uint XInputGetState(uint index, out XInputState state);

        private const uint CreateWaitableTimerHighResolution = 0x00000002, TimerAllAccess = 0x001F0003;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr argument, bool resume);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint ini);
    }
}
