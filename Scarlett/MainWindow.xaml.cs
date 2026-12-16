using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using WinRT.Interop;

namespace Scarlett
{
    /// <summary>
    /// Scarlett's one window: full screen, borderless. Shows the launcher (ShellPage), or the setup screen
    /// (SetupPage) when Xbox mode isn't ready for Scarlett yet.
    /// </summary>
    public sealed partial class MainWindow : Window, IDesktopModeHost
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

        private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
        [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);
        [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
        [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        private const int DwmCornerPreference = 33, DwmSquareCorners = 1;
        private const int DwmTransitionsForceDisabled = 3;
        private const int DwmBorderColor = 34, DwmColorNone = unchecked((int)0xFFFFFFFE);
        private const int GwlStyle = -16, GwlExStyle = -20;
        private const int FrameStyles = 0x00C00000 /* WS_CAPTION */ | 0x00040000 /* WS_THICKFRAME */;
        private const int FrameExStyles = 0x00000001 /* WS_EX_DLGMODALFRAME */ | 0x00000100 /* WS_EX_WINDOWEDGE */
            | 0x00000200 /* WS_EX_CLIENTEDGE */ | 0x00020000 /* WS_EX_STATICEDGE */;

        private readonly IntPtr _hwnd;
        private readonly GameControllerMapping _controllerMapping;
        private readonly GyroAimService _gyroAim;
        private readonly DesktopControlsService _desktopControls;
        private readonly Controls.AchievementPopup _achievementPopup;
        private readonly DispatcherQueueTimer _menuShortcut;
        private readonly LivingRoomHotkeys _keyboardShortcuts;
        private readonly ControllerMenuShortcut _menuPress = new();
        private readonly ControllerTapShortcut _xboxTap = new();
        // A living-room PC's Xbox button while it opens Quick access in place of Game Bar (see PollMenuShortcut).
        private readonly ControllerTapShortcut _xboxQuickTap = new();

        /// <summary>
        /// On a living-room PC, whether the controller's Xbox button opens Quick access: "Open Quick access instead of Game
        /// Bar" on, and only on the Experimental channel (ExperimentalFeature.PcXboxButtonQuickAccess). On Stable the button
        /// stays Game Bar's (or the in-game menu's), as in 0.2.7, and the switch keeps its saved value.
        /// </summary>
        private static bool LivingRoomQuickAccess =>
            ExperimentalFeatures.IsOn(ExperimentalFeature.PcXboxButtonQuickAccess) && ControllerMap.QuickAccessReplacesGameBar;
        // The DualSense's PS button, polled like the Xbox button (a tap opens the menu; see PollMenuShortcut).
        private readonly ControllerTapShortcut _psTap = new();
        // The Xbox Allys' Xbox button while it is free for Scarlett (see UpdateXboxButton).
        private readonly DispatcherQueueTimer _xboxButtonPoll;
        private readonly ControllerPressOrHold _xboxGesture = new();
        private int _xboxContextPid = -1;
        private string? _xboxContextGame;
        private bool _shuttingDown;
        private bool _menuOpening;
        private bool _leaving;
        private ulong? _displayApplied;

        // Keeping the window full screen (see KeepFullScreen).
        private static readonly TimeSpan FullScreenDebounce = TimeSpan.FromMilliseconds(400), FrontCheckDelay = TimeSpan.FromMilliseconds(150);
        private readonly Services.Sleep.RestartBudget _fullScreenRepairs = new(FullScreenRules.RepairAttempts, FullScreenRules.RepairWindow);
        private DispatcherQueueTimer? _fullScreenCheck;
        private string _fullScreenWhy = "";
        private bool _fullScreenShown, _repairWhenInFront, _repairsGivenUp;
        private int _ownPresenterSwitch;
        private FullScreenVerdict _lastFullScreenVerdict = FullScreenVerdict.Fits;
        private readonly SubclassProc _frameWatch; // kept alive while the window is subclassed

        public MainWindow()
        {
            // Before any service below starts: a safe start names what it holds back on this device (Services.SafeStart).
            SafeStart.LogHeld();
            InitializeComponent();
            // Before the shell and its services: settings saved by a worker are announced on this thread (their listeners
            // include pages and menus).
            SettingsStore.UseDispatcher(DispatcherQueue);
            // The launcher, made here rather than in the XAML so a live rebuild can put a new one in its place.
            ShellPageControl = CreateShell();
            _session.CanRebuild = CanRebuildShell;
            _session.Rebuild = RebuildShell;
            _session.RebuildRepeatedly = RebuildRepeatedlyAsync;
            // The theme preview and the Keep theme prompt (MainWindow.Preview.cs).
            InitThemePreview();
            // A rebuild that failed and restarted Scarlett left where the player was: put back once the shell is up.
            _session.RestoreAtStart = TakeSavedShellState();
            PointerHider.Init(DispatcherQueue);
            PointerHider.Watch(Content);

            if (AppWindow.Presenter is OverlappedPresenter overlapped)
            {
                overlapped.SetBorderAndTitleBar(false, false);
                overlapped.IsResizable = false;
                overlapped.IsMinimizable = false;
            }
            AppWindow.SetIcon(System.IO.Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Assets", "AppIcon.ico"));

            _hwnd = WindowNative.GetWindowHandle(this);
            _keyboardShortcuts = new LivingRoomHotkeys(_hwnd,
                () => DispatcherQueue.TryEnqueue(() => HandleMenuRequest(quickMenuOutside: false, keyboard: true)),
                () => DispatcherQueue.TryEnqueue(ReturnLivingRoomHome));
            App.MainHwnd = _hwnd;
            if (Content is Controls.InterfaceScaleHost scaleHost) scaleHost.ScaleWindow = _hwnd; // fitted on an external display
            int square = DwmSquareCorners;
            DwmSetWindowAttribute(_hwnd, DwmCornerPreference, ref square, sizeof(int));
            // No open / restore animation: Scarlett appears in place (the in-game menu does its own fade).
            int noTransitions = 1;
            DwmSetWindowAttribute(_hwnd, DwmTransitionsForceDisabled, ref noTransitions, sizeof(int));
            // No Windows 11 border line either: DWM draws one round a restored borderless window, which the full-screen
            // repair passes through (see UseBorderlessOverlapped). Fails harmlessly where the attribute doesn't exist.
            int noBorder = DwmColorNone;
            DwmSetWindowAttribute(_hwnd, DwmBorderColor, ref noBorder, sizeof(int));
            _frameWatch = WatchForFrame;
            if (!SetWindowSubclass(_hwnd, _frameWatch, UIntPtr.Zero, UIntPtr.Zero))
                DebugLogger.Log("[Display] could not watch the window's styles; frames are still caught by the full-screen checks");

            ForegroundMonitor.Start(DispatcherQueue);
            ForegroundMonitor.Changed += UpdateLauncherForeground;
            GamePresets.Changed += OnPresetSwitched;
            Activated += (_, _) => UpdateLauncherForeground();
            AppWindow.Changed += OnAppWindowChanged;
            _menuShortcut = DispatcherQueue.CreateTimer();
            _menuShortcut.Interval = TimeSpan.FromMilliseconds(50);
            _menuShortcut.Tick += (_, _) => PollMenuShortcut();
            _xboxButtonPoll = DispatcherQueue.CreateTimer();
            _xboxButtonPoll.Interval = TimeSpan.FromMilliseconds(50);
            _xboxButtonPoll.Tick += (_, _) => PollXboxButton();
            SettingsStore.Changed += OnSettingsChanged;
            // PlayStation pads (DualSense, DualSense Edge): Windows delivers their input to no app (they are not
            // XInput pads and Windows.Gaming.Input doesn't list them), so DualSenseInput reads their HID reports
            // with Raw Input, always on — whatever is in front.
            DualSenseInput.Start();
            // A swipe in from the left edge opens Quick access, as it opens Game Bar in Xbox mode, while "Open Quick
            // access instead of Game Bar" is on (LeftSwipeOn). A handheld's own touch screen only: a living-room PC
            // keeps Windows' swipes.
            _touchSwipes = !DeviceProfile.IsLivingRoom && TouchScreenInput.Usable();
            if (_touchSwipes)
            {
                TouchScreenInput.Swiped += kind => DispatcherQueue.TryEnqueue(() => { if (kind == SwipeKind.InFromLeft) OnLeftSwipe(); else OnSwipeBack(); });
                TouchScreenInput.Start();
            }
            // Windows' own swipe from that edge is off meanwhile, and back once Scarlett's is not wanted.
            ApplyWindowsLeftEdge(LeftSwipeOn);
            // The menu over Home takes nothing from a game: Scarlett is in front then anyway.
            // The lambdas here and below read ShellPageControl when they run, so they reach the page a rebuild put in place.
            _controllerMapping = new GameControllerMapping(DispatcherQueue, () => ShellPageControl.GameMenuOverGame);
            GameControllerMapping.ActionRequested += OnSecondaryAction;
            AllyLighting.Start();
            _gyroAim = new GyroAimService(DispatcherQueue, () => ShellPageControl.GameMenuOverGame);
            _desktopControls = new DesktopControlsService(DispatcherQueue, () => ShellPageControl.GameMenuOpen);
            DesktopControlsService.ActionRequested += OnDesktopAction;
            ClipRecorder.Start();
            Services.Library.PlayStats.Start(DispatcherQueue);
            // Unlocks seen while a game runs: Scarlett's pop-up over the game, where the setting and the store call for one.
            _achievementPopup = new Controls.AchievementPopup(DispatcherQueue, () => ShellPageControl.GameMenuOpen,
                () => GameSession.IsForeground(_hwnd), text => ShellPageControl.ShowAchievementToast(text));
            Services.Library.PlayStats.LiveUnlocked += (game, achievement, popup) =>
            {
                if (popup) DispatcherQueue.TryEnqueue(() => _achievementPopup.Enqueue(game, achievement));
            };

            SetupPageControl.ReturnToDesktopRequested += (_, _) => LeaveToDesktop();
            SetupPageControl.LivingRoomRequested += (_, _) => { ShowShell(); ShellPageControl.HandPowerBackForLivingRoom(); };
            DesktopMode.Init(DispatcherQueue, this);
            OnboardingPageControl.Completed += FinishOnboarding;
            UpdatePageControl.Completed += FinishUpdate;
            AppWindow.Closing += (_, args) =>
            {
                // A close that arrives while the clean-up runs (its blocking waits let messages in): the window stays
                // until the clean-up ends the process, so nothing it still uses goes from under it.
                if (_shuttingDown) { args.Cancel = true; return; }
                CloseWithWindows("Windows is closing the window");
            };

            AllyButtons.Pressed += OnAllyButtonPressed;
            AllyButtons.Held += OnAllyButtonHeld;
            AllyButtons.HasHold = HasHoldShortcut;
            AllyButtons.LegionPressed += OnLegionButtonPressed;
            AllyButtons.TimesHold = TimesDeviceHold;
            AllyButtons.IsLayerButton = IsDeviceLayerButton;
            AllyButtons.ExtraButton += OnExtraDeviceButton;
            AllyButtons.ExtraHeld += OnExtraDeviceButtonHeld;
            DeviceButtonKeys.Start();
            CommandCenterBridge.MenuRequested += OnWidgetMenuRequested;
            CommandCenterBridge.QuickMenuRequested += () => DispatcherQueue.TryEnqueue(() => RunQuickMenuAction("bridge action"));
            // Before the listener: the controller's first report is what reads (and, once chosen, sends) the touchpad.
            Handheld.Current.ControllerConfig?.Touchpad?.Start();
            Handheld.Current.ControllerConfig?.GyroStick?.Start();
            // The power button light is read once the firmware can be asked, and set again only where the user switched it.
            Handheld.Current.PowerLight?.Start();
            // The back buttons the controller sends as controller buttons follow the same map context as their presses.
            BackButtonRemapApplier.Start(DispatcherQueue, DeviceButtonContext);
            AllyButtons.Start();
            Services.Sleep.SleepCoordinator.Init(DispatcherQueue);
            // After the sleep's start-up check, which leaves the built-in controls alone while they are held off for another controller.
            ExternalControllerSwitch.Start(DispatcherQueue, text => ShellPageControl.ShowShellToast(text));
            Services.Sleep.Hibernation.Init();
            Services.Sleep.PowerButtonService.Start(DispatcherQueue);
            Services.Sleep.IdleSleep.Start(DispatcherQueue);
            // Windows' Game Bar shortcut on the Xbox button, left off by an earlier build, is put back now. A living-room
            // PC settles it in ShowShell.
            if (!DeviceProfile.IsLivingRoom) ApplyWindowsShortcuts(livingRoomMenu: false);
            // Whether the Xbox button is free is read once, off the UI thread; the button is watched once it is.
            if (Handheld.Current.DeviceButtons?.SystemButton is { } systemButton)
            {
                systemButton.Changed += () => DispatcherQueue.TryEnqueue(UpdateXboxButton);
                systemButton.Start();
            }
            // A safe start ends once the game it began behind has closed and no game is in front: what it held starts then.
            if (SafeStart.Active)
            {
                SafeStart.Lifted += StartWhatSafeStartHeld;
                SafeStart.WatchForClose(DispatcherQueue);
            }
        }

        /// <summary>
        /// A safe start was lifted (Services.SafeStart; UI thread, once): what it held back starts, in the order the start
        /// runs it: game presets (PowerService.Start, from the first ShellPage), the controller's chip, the lighting, the
        /// back buttons and the external controller switch. The overlay and frame counter, the AMD driver features and the
        /// live achievement checks need nothing: they read SafeStart.Active each time (the next tick, the next read, the
        /// next game).
        /// </summary>
        private void StartWhatSafeStartHeld()
        {
            if (_shuttingDown) return;
            static void Run(string what, Action start)
            {
                try { start(); }
                catch (Exception ex) { DebugLogger.Log($"[SafeStart] {what} didn't start: {ex.Message}"); }
            }
            Run("game presets", GamePresets.StartHeld);
            Run("the controller's mapping", GameControllerMapping.WriteAfterSafeStart);
            // Writes the rings and the Xbox button light ("start") once it has looked for the control apps.
            Run("the lighting", AllyLighting.Start);
            Run("the back buttons", () => BackButtonRemapApplier.Start(DispatcherQueue, DeviceButtonContext));
            Run("the external controller switch", ExternalControllerSwitch.StartHeld);
        }

        /// <summary>Safe mode's page over the launcher (a second launch asked for safe mode while Scarlett is in it).</summary>
        internal void ShowSafeModePage() => ShellPageControl.ShowSafeModePage();

        /// <summary>Show the launcher, optionally on a tab ("home", "library", ...).</summary>
        public void ShowShell(string? tab = null)
        {
            PrepareFullScreen();
            SetupPageControl.Hide();
            if (!SettingsStore.Data.OnboardingCompleted)
            {
                ShellPageControl.Visibility = Visibility.Collapsed;
                OnboardingPageControl.Show();
                return;
            }
            // The first start after an update: "Scarlett updated" takes the window as first-run setup does, once.
            if (UpdatePageControl.TryShow())
            {
                ShellPageControl.Visibility = Visibility.Collapsed;
                OnboardingPageControl.Hide();
                return;
            }

            tab ??= App.StartTab;
            App.StartTab = null;
            OnboardingPageControl.Hide();
            UpdatePageControl.Hide();
            ShellPageControl.Visibility = Visibility.Visible;
            ShellPageControl.Activate();
            if (tab != null) ShellPageControl.GoTo(tab);
            RestoreSavedShellState();
            UpdateLauncherForeground();
            UpdateMenuShortcut();
            // Windows can hand Scarlett the foreground a moment after it asks (or report no window in front while it
            // switches), so look again once that has settled.
            _foregroundRecheck ??= CreateForegroundRecheck();
            _foregroundRecheck.Stop();
            _foregroundRecheck.Start();
        }

        private DispatcherQueueTimer? _foregroundRecheck;

        private DispatcherQueueTimer CreateForegroundRecheck()
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(1);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => { if (!_shuttingDown) UpdateLauncherForeground(); };
            return timer;
        }

        /// <summary>
        /// While Scarlett reads itself as behind another window, a look once a second at whether its window has the
        /// foreground after all. Windows can hand the window the foreground with no event Scarlett hears: a Scarlett
        /// restarted behind a running game was never activated, and when that game closed the foreground event came
        /// while nothing was in front, then the window got the foreground silently, so Home stayed half built (no art,
        /// no tiles, no clock) until something else brought Scarlett forward. It only reads who is in front: it never
        /// takes the foreground. Stopped while Scarlett is in front.
        /// </summary>
        private DispatcherQueueTimer? _behindRecheck;

        /// <summary>What <see cref="UpdateLauncherForeground"/> last told the shell.</summary>
        private bool _launcherInFront;

        private void WatchWhileBehind(bool inFront)
        {
            if (inFront || _shuttingDown) { _behindRecheck?.Stop(); return; }
            if (_behindRecheck == null)
            {
                _behindRecheck = DispatcherQueue.CreateTimer();
                _behindRecheck.Interval = TimeSpan.FromSeconds(1);
                _behindRecheck.IsRepeating = true;
                _behindRecheck.Tick += (timer, _) =>
                {
                    if (_shuttingDown) { timer.Stop(); return; }
                    // Only a change is passed on: telling the shell "behind" again would lay its presentation out for nothing.
                    if (_launcherInFront || !GameSession.IsForeground(_hwnd)) return;
                    DebugLogger.Log("[Shell] in front: found by the re-check (no foreground event came)");
                    UpdateLauncherForeground();
                };
            }
            if (!_behindRecheck.IsRunning) _behindRecheck.Start();
        }

        /// <summary>
        /// The window was activated (WM_ACTIVATE, WM_ACTIVATEAPP): look at who is in front, in case WinUI's Activated
        /// and the foreground event both stay quiet. Only while Scarlett reads itself as behind; queued, so the look
        /// comes after the activation has finished.
        /// </summary>
        private void OnWindowActivated()
        {
            if (_launcherInFront || _shuttingDown) return;
            DispatcherQueue.TryEnqueue(() => { if (!_shuttingDown && !_launcherInFront) UpdateLauncherForeground(); });
        }

        private void UpdateLauncherForeground()
        {
            // Minimised and restored for its frame pace (MainWindow.FramePace): the shell stays in front meanwhile.
            if (_paceResetting) return;
            bool inFront = GameSession.IsForeground(_hwnd);
            _launcherInFront = inFront;
            WatchWhileBehind(inFront);
            ShellPageControl.SetLauncherForeground(inFront);
            // An app run beside Scarlett may have taken the controller (G-Helper's mouse mode): take it back.
            PowerService.LauncherInFront(inFront);
            // Back from a game (gyro aiming may have moved the pointer there): no mouse pointer left over Scarlett.
            PointerHider.LauncherFront(inFront);
            // Cheap: only a repair put off for a game, or a presenter that isn't full screen, is worth a look.
            try
            {
                if (inFront && FullScreenWanted && (_repairWhenInFront || AppWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen || HasFrame()))
                    CheckFullScreenSoon("Scarlett came to the front", FrontCheckDelay);
            }
            catch (Exception ex) { DebugLogger.Log($"[Display] full-screen check on coming to the front failed: {ex.Message}"); }
            if (inFront) ResetFramePaceSoon();
        }

        private void OnSettingsChanged() => DispatcherQueue.TryEnqueue(() =>
        {
            if (_shuttingDown) return;
            UpdateMenuShortcut();
            ApplyLivingRoomDisplay();
            // "Open Quick access instead of Game Bar" may have changed: the left edge swipe goes with it.
            if (LeftSwipeOn != _leftEdgeTaken) ApplyWindowsLeftEdge(LeftSwipeOn);
        });

        /// <summary>A living-room PC's menu shortcuts (the controller's menu button, the keyboard's) are on.</summary>
        private bool LivingRoomMenuOn => !_shuttingDown && DeviceProfile.IsLivingRoom && SettingsStore.Data.OnboardingCompleted;

        private void UpdateMenuShortcut()
        {
            bool enabled = LivingRoomMenuOn;
            if (enabled) _keyboardShortcuts.Enable();
            else _keyboardShortcuts.Dispose();
            UpdateXboxButton();
            ApplyWindowsShortcuts(enabled);
            if (enabled == _menuShortcut.IsRunning) return;
            _menuPress.Reset();
            _xboxTap.Reset();
            _xboxQuickTap.Reset();
            _psTap.Reset();
            if (enabled) _menuShortcut.Start();
            else
            {
                _menuShortcut.Stop();
                BackgroundGamepad.SetShortcutActive(false);
            }
        }

        /// <summary>
        /// Windows has a shortcut of its own on each menu button: Game Bar on the Xbox button, and View + Menu
        /// standing in for the Xbox button in apps. On a living-room PC (<paramref name="livingRoomMenu"/>: its menu
        /// shortcuts are on) the one on Scarlett's menu button is off while Scarlett runs, and Game Bar's on the Xbox
        /// button also while that button opens Quick access in its place (LivingRoomXboxButton). An Xbox Ally leaves Windows'
        /// Game Bar setting alone: Scarlett only uses its Xbox button while Windows can't hear it anyway, and a value an
        /// earlier build turned off for it is put back. This is the one place that writes either, so neither rule puts
        /// back what the other turned off (WindowsControllerShortcuts.XboxButtonOff).
        /// </summary>
        private void ApplyWindowsShortcuts(bool livingRoomMenu)
        {
            var data = SettingsStore.Data;
            bool livingRoomTakes = LivingRoomXboxButton.TakesButton(LivingRoomXboxButton.Role(data.XboxButtonMenu, LivingRoomQuickAccess));
            int? xboxButton = WindowsControllerShortcuts.Apply(WindowsControllerShortcuts.XboxButton,
                WindowsControllerShortcuts.XboxButtonOff(livingRoomMenu, livingRoomTakes, xboxAllyTakesButton: false), data.WindowsXboxButtonBefore);
            int? viewAndMenu = WindowsControllerShortcuts.Apply(WindowsControllerShortcuts.ViewAndMenu,
                livingRoomMenu && !data.XboxButtonMenu, data.WindowsViewAndMenuBefore);
            if (xboxButton == data.WindowsXboxButtonBefore && viewAndMenu == data.WindowsViewAndMenuBefore) return;
            data.WindowsXboxButtonBefore = xboxButton;
            data.WindowsViewAndMenuBefore = viewAndMenu;
            SettingsStore.Save();
        }

        /// <summary>
        /// The swipe in from the left edge is Scarlett's: it opens Quick access while "Open Quick access instead of
        /// Game Bar" is on. With that off the swipe is Windows' again and opens Game Bar, as the buttons do.
        /// </summary>
        private bool LeftSwipeOn => !_shuttingDown && _touchSwipes && ControllerMap.QuickAccessReplacesGameBar;
        // Scarlett reads this device's touch screen (TouchScreenInput.Usable at start).
        private bool _touchSwipes;
        // What ApplyWindowsLeftEdge was last asked for, so a saved setting only reaches Windows when this changed.
        private bool _leftEdgeTaken;

        /// <summary>
        /// Windows opens Game Bar with a swipe in from the left edge in Xbox mode. While Scarlett's own swipe opens
        /// Quick access, Windows' is off (WindowsLeftEdgeSwipe); what was there is put back when Scarlett closes.
        /// </summary>
        private void ApplyWindowsLeftEdge(bool takeOver)
        {
            _leftEdgeTaken = takeOver;
            var data = SettingsStore.Data;
            int? before = WindowsLeftEdgeSwipe.Apply(takeOver, data.WindowsLeftEdgeBefore);
            if (before == data.WindowsLeftEdgeBefore) return;
            data.WindowsLeftEdgeBefore = before;
            SettingsStore.Save();
        }

        private void PollMenuShortcut()
        {
            bool inGame = !GameSession.IsForeground(_hwnd) || ShellPageControl.GameMenuOpen;
            var role = LivingRoomXboxButton.Role(SettingsStore.Data.XboxButtonMenu, LivingRoomQuickAccess);
            bool xboxButton = role == LivingRoomXboxRole.Menu;
            // Quick access in place of Game Bar: a tap of the Xbox button runs what a device button set to Quick access
            // runs, wherever Game Bar would have opened (over Home, Home's menu, as on a handheld). Not while asleep.
            if (role == LivingRoomXboxRole.QuickAccess && !Services.Sleep.SleepCoordinator.Active)
            {
                if (_xboxQuickTap.Poll(ControllerInput.IsXboxButtonDown(), Environment.TickCount64))
                {
                    PointerHider.ControllerUsed(); // the menu opened with the controller shows no mouse pointer
                    RunQuickMenuAction("Xbox button");
                }
            }
            else _xboxQuickTap.Reset();
            BackgroundGamepad.SetShortcutActive(inGame && !xboxButton);
            if (!inGame || xboxButton) _menuPress.Reset();
            if (!inGame || !xboxButton) _xboxTap.Reset();
            if (!inGame)
            {
                _psTap.Reset();
                DualSenseInput.TakeGuidePress(); // a PS press over Home is nothing; don't fire it when a game comes up
                return;
            }
            // One menu button at a time: a tap of the Xbox button, or View and Menu pressed together. The DualSense's
            // PS button stands in for the Xbox button on a PlayStation pad whatever the setting says (Windows takes no
            // shortcut of its own on it). A wrapped pad (Steam Input &c.) reports its PS button as the Xbox button
            // through XInput: then the Xbox path below covers the press, and the PS one is dropped so the menu doesn't
            // open and close again.
            bool xboxDown = xboxButton && ControllerInput.IsXboxButtonDown();
            bool psPressed = DualSenseInput.TakeGuidePress(); // always asked, so a dropped press doesn't fire late
            if (xboxDown) psPressed = false;
            bool pressed = (xboxButton
                ? _xboxTap.Poll(xboxDown, Environment.TickCount64)
                : _menuPress.Poll(ControllerInput.IsMenuChordDown()))
                || _psTap.Poll(psPressed, Environment.TickCount64);
            if (!pressed) return;
            PointerHider.ControllerUsed(); // the menu opened with the controller shows no mouse pointer
            HandleMenuRequest(quickMenuOutside: false);
        }

        private void FinishOnboarding()
        {
            App.StartTab = null;
            ShellPageControl.ApplyOnboardingPreferences(OnboardingPageControl.EpicLinked);
            ShowShell("home");
            ShellPageControl.HandPowerBackForLivingRoom();
            if (OnboardingPageControl.OpenEmulatedGames) ShellPageControl.OpenAddEmulatedGamesAfterTour();
            if (OnboardingPageControl.GetLaunchBox) ShellPageControl.GetLaunchBoxMetadata();
        }

        private void FinishUpdate()
        {
            App.StartTab = null;
            ShowShell("home");
            if (UpdatePageControl.OpenEmulatedGames) ShellPageControl.OpenAddEmulatedGames();
        }

        private void PrepareFullScreen()
        {
            if (Services.DevPreview.DemoBounds is { } demo)
            {
                // Development only: a borderless window of the demo size instead of full screen (see DevPreview).
                if (AppWindow.Presenter is not OverlappedPresenter overlapped)
                {
                    AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                    overlapped = (OverlappedPresenter)AppWindow.Presenter;
                }
                overlapped.SetBorderAndTitleBar(false, false); // the constructor already took the Windows 11 border line off
                AppWindow.MoveAndResize(demo);
                Activate();
                return;
            }
            ApplyLivingRoomDisplay();
            _fullScreenShown = true;
            _ownPresenterSwitch++;
            try
            {
                if (AppWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
                    AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
            finally { _ownPresenterSwitch--; }
            Activate();
        }

        private void ApplyLivingRoomDisplay()
        {
            if (!DeviceProfile.IsLivingRoom) { _displayApplied = null; return; }
            ulong requested = SettingsStore.Data.LivingRoomDisplay;
            if (requested == _displayApplied) return;
            var display = requested == 0 ? DisplayArea.Primary
                : DisplayArea.FindAll().FirstOrDefault(area => area.DisplayId.Value == requested);
            if (display == null) return;
            _displayApplied = requested;
            if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)?.DisplayId.Value == display.DisplayId.Value) return;
            bool fullScreen = AppWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
            _ownPresenterSwitch++;
            try
            {
                if (fullScreen) UseBorderlessOverlapped();
                var bounds = display.WorkArea;
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X, bounds.Y,
                    Math.Min(bounds.Width, 1000), Math.Min(bounds.Height, 700)));
            }
            catch (Exception ex) { DebugLogger.Log($"[Display] could not move Scarlett: {ex.Message}"); }
            finally
            {
                try { if (fullScreen) AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen); }
                finally { _ownPresenterSwitch--; }
            }
        }

        // ── Staying full screen ───────────────────────────────────────────────
        // Windows can take a full-screen window out of full screen by itself: the display it was on disappearing and
        // coming back (download mode's panel switch), sleep and wake, a game changing the display mode, the Xbox full
        // screen experience shell. AppWindow then drops to the overlapped presenter, and the window stays an ordinary
        // maximized window with a dialog frame (a 2 px grey and 1 px white edge all round) until it is put back. The frame
        // is taken off at once (see TakeFrameOffNow); the move back to full screen waits for the checks below. A frame can
        // also come back while AppWindow still reports full screen at the display's size, when the window's styles change
        // under it: WatchForFrame and HasFrame catch that, since the presenter and the bounds look right.

        /// <summary>Every state in which <see cref="PrepareFullScreen"/> uses the full-screen presenter, outside Scarlett's own presenter switches.</summary>
        private bool FullScreenWanted =>
            _fullScreenShown && !_shuttingDown && Services.DevPreview.DemoBounds == null && _ownPresenterSwitch == 0
            && !DesktopMode.Active; // hidden in desktop mode: a repair would show it again (ShowShell brings it back)

        /// <summary>
        /// After the desktop went to the virtual display and back (download mode's panel switch), Windows moves this window
        /// back by itself, but it can come back at the virtual display's size or out of full screen altogether. The layout
        /// has settled by the time this runs (SleepCoordinator calls it a while after the switch), so the switch's notice
        /// grace doesn't hold it up. The device profile and the interface scale don't depend on the display, so nothing
        /// else needs redoing.
        /// </summary>
        public void RefitToDisplay()
        {
            try { KeepFullScreen("after the display switch", settled: true); }
            catch (Exception ex) { DebugLogger.Log($"[Display] refitting Scarlett failed: {ex.Message}"); }
        }

        /// <summary>
        /// Look at the window shortly: bursts (AppWindow.Changed fires for each move, resize and presenter change) end
        /// in one check. Safe from any UI-thread path; never throws.
        /// </summary>
        public void CheckFullScreenSoon(string why, TimeSpan? delay = null)
        {
            try
            {
                if (_shuttingDown || DesktopMode.Active) return;
                _fullScreenWhy = why;
                if (_fullScreenCheck == null)
                {
                    _fullScreenCheck = DispatcherQueue.CreateTimer();
                    _fullScreenCheck.IsRepeating = false;
                    _fullScreenCheck.Tick += (_, _) =>
                    {
                        try { KeepFullScreen(_fullScreenWhy, settled: false); }
                        catch (Exception ex) { DebugLogger.Log($"[Display] full-screen check failed: {ex.Message}"); }
                    };
                }
                _fullScreenCheck.Stop();
                _fullScreenCheck.Interval = delay ?? FullScreenDebounce;
                _fullScreenCheck.Start();
            }
            catch (Exception ex) { DebugLogger.Log($"[Display] scheduling a full-screen check failed: {ex.Message}"); }
        }

        private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
        {
            try
            {
                // Scarlett's own Overlapped → move → FullScreen sequences change all three on purpose.
                if (_ownPresenterSwitch > 0 || !FullScreenWanted) return;
                if (!args.DidPresenterChange && !args.DidSizeChange && !args.DidPositionChange) return;
                CheckFullScreenSoon(args.DidPresenterChange ? $"the presenter changed to {sender.Presenter?.Kind}" : "the window moved or resized");
                if (args.DidPresenterChange && sender.Presenter is OverlappedPresenter dropped) TakeFrameOffNow(dropped);
            }
            catch (Exception ex) { DebugLogger.Log($"[Display] window change check failed: {ex.Message}"); }
        }

        /// <summary>
        /// Windows dropped the window out of full screen onto a fresh overlapped presenter, which has a frame. Take the frame
        /// off now, so none shows while the move back to full screen waits (the debounce, a game in front, the display
        /// settling, or repairs given up). The window stays where Windows put it; the repair moves it.
        /// </summary>
        private void TakeFrameOffNow(OverlappedPresenter overlapped)
        {
            _ownPresenterSwitch++;
            try { overlapped.SetBorderAndTitleBar(false, false); }
            catch (Exception ex) { DebugLogger.Log($"[Display] taking the frame off failed: {ex.Message}"); }
            finally { _ownPresenterSwitch--; }
        }

        /// <summary>The window draws a frame: its client area is smaller than the window. Cheap; never throws.</summary>
        private bool HasFrame()
        {
            if (!GetWindowRect(_hwnd, out var outer) || !GetClientRect(_hwnd, out var inner)) return false;
            return inner.Right - inner.Left < outer.Right - outer.Left || inner.Bottom - inner.Top < outer.Bottom - outer.Top;
        }

        /// <summary>
        /// Style changes made outside Scarlett's own switches that give the window a frame: look at the window soon.
        /// AppWindow.Changed doesn't report these, and the presenter and bounds can still look full screen.
        /// </summary>
        private IntPtr WatchForFrame(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
        {
            // Windows is signing out, restarting, shutting down or installing an update over Scarlett, and ends it without
            // a close, or with one a moment later: still a clean exit, and the last thing this thread does.
            if (message == 0x0016 /* WM_ENDSESSION */ && wParam != IntPtr.Zero)
            {
                SafeStart.EndRun("Windows is ending the session");
                CloseWithWindows("Windows is ending the session", EndSessionLimit);
            }
            if (message == 0x007D /* WM_STYLECHANGED */)
            {
                try
                {
                    int which = unchecked((int)wParam.ToInt64());
                    int frameBits = which == GwlStyle ? FrameStyles : which == GwlExStyle ? FrameExStyles : 0;
                    // STYLESTRUCT: the old style, then the new one.
                    int added = Marshal.ReadInt32(lParam, 4) & ~Marshal.ReadInt32(lParam, 0) & frameBits;
                    if (added != 0 && _ownPresenterSwitch == 0 && FullScreenWanted)
                        CheckFullScreenSoon($"the window's {(which == GwlStyle ? "style" : "extended style")} gained frame bits 0x{added:X}");
                }
                catch (Exception ex) { DebugLogger.Log($"[Display] style change check failed: {ex.Message}"); }
            }
            else if ((message == 0x0006 /* WM_ACTIVATE */ && (wParam.ToInt64() & 0xFFFF) != 0 /* not WA_INACTIVE */)
                || (message == 0x001C /* WM_ACTIVATEAPP */ && wParam != IntPtr.Zero))
                OnWindowActivated();
            return DefSubclassProc(hwnd, message, wParam, lParam);
        }

        /// <summary>
        /// Last resort after a repair that left a frame: clear the frame styles directly and have Windows redraw the
        /// non-client area, which then has nothing to draw.
        /// </summary>
        private void StripFrameStyles()
        {
            SetWindowLong(_hwnd, GwlStyle, GetWindowLong(_hwnd, GwlStyle) & ~FrameStyles);
            SetWindowLong(_hwnd, GwlExStyle, GetWindowLong(_hwnd, GwlExStyle) & ~FrameExStyles);
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                0x0001 /* SWP_NOSIZE */ | 0x0002 /* SWP_NOMOVE */ | 0x0004 /* SWP_NOZORDER */ | 0x0010 /* SWP_NOACTIVATE */ | 0x0020 /* SWP_FRAMECHANGED */);
        }

        /// <summary>
        /// Put the window back into full screen on the display it belongs on if Windows took it out, unless the display
        /// layout is mid-change (looked at again once it settles) or a game is in front (repaired when Scarlett is next
        /// in front, see <see cref="UpdateLauncherForeground"/>: switching presenters can bring the window forward, and
        /// the frame can't be seen behind a game anyway). At most <see cref="FullScreenRules.RepairAttempts"/> repairs
        /// close together, so a system that keeps forcing the window out never makes it flicker.
        /// </summary>
        private void KeepFullScreen(string why, bool settled)
        {
            if (!FullScreenWanted) return;
            var display = HomeDisplay();
            if (display == null) return;
            var target = display.OuterBounds;
            var (at, size) = (AppWindow.Position, AppWindow.Size);
            var window = new ScreenBox(at.X, at.Y, size.Width, size.Height);
            var wanted = new ScreenBox(target.X, target.Y, target.Width, target.Height);
            var sleep = Services.Sleep.SleepCoordinator.Current;
            // While download mode is dark the desktop may be on the virtual display, and while asleep the display is
            // going off or coming back: nothing can be seen, and the end of the sleep flow looks again.
            bool flowHolds = sleep is Services.Sleep.SleepFlowState.DownloadDark or Services.Sleep.SleepFlowState.Asleep;
            bool switchGrace = !settled && Services.Sleep.PanelOff.IgnoringDisplayNotices;
            bool framed = HasFrame();
            var verdict = FullScreenRules.Check(true, AppWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen, framed,
                window, wanted, flowHolds || switchGrace, GameSession.IsForeground(_hwnd));
            var previous = _lastFullScreenVerdict;
            _lastFullScreenVerdict = verdict;
            string found = $"presenter {DescribePresenter()}, {DescribeFrame()}, window {window}, display {wanted}";
            switch (verdict)
            {
                case FullScreenVerdict.Fits:
                    if (previous is FullScreenVerdict.WaitForDisplay || _repairWhenInFront)
                        DebugLogger.Log($"[Display] Scarlett is full screen again without a repair ({why}: {window})");
                    _repairWhenInFront = false;
                    _repairsGivenUp = false;
                    if (settled) DebugLogger.Log($"[Display] {why}: Scarlett fits its display ({size.Width} × {size.Height})");
                    return;
                case FullScreenVerdict.WaitForDisplay:
                    if (previous != verdict) DebugLogger.Log($"[Display] Scarlett is out of full screen ({why}: {found}); waiting for the display layout to settle");
                    // The switch's grace ends on its own: look again then. A dark or sleeping flow looks again when it ends.
                    if (switchGrace && !flowHolds)
                        CheckFullScreenSoon(why, Services.Sleep.PanelOff.QuietLeft + TimeSpan.FromMilliseconds(300));
                    return;
                case FullScreenVerdict.WaitForFront:
                    if (!_repairWhenInFront) DebugLogger.Log($"[Display] Scarlett is out of full screen ({why}: {found}); a game is in front, so repairing when Scarlett is next in front");
                    _repairWhenInFront = true;
                    return;
                case FullScreenVerdict.Repair:
                    break;
                default:
                    return;
            }

            if (!_fullScreenRepairs.TryConsume(DateTime.UtcNow))
            {
                if (!_repairsGivenUp)
                    DebugLogger.Log($"[Display] Scarlett is out of full screen again ({why}: {found}) after {FullScreenRules.RepairAttempts} repairs in a row; giving up until the next trigger after {FullScreenRules.RepairWindow.TotalSeconds:0} s of quiet");
                _repairsGivenUp = true;
                return;
            }
            _repairsGivenUp = false;
            _repairWhenInFront = false;
            string? failure = null;
            _ownPresenterSwitch++;
            try
            {
                // Through a borderless, restored overlapped window: full screen then takes the display the window is on.
                UseBorderlessOverlapped();
                AppWindow.MoveAndResize(target);
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
            catch (Exception ex) { failure = ex.Message; }
            finally
            {
                try
                {
                    if (AppWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen) AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                }
                catch (Exception ex) { failure ??= ex.Message; }
                // Never leave a frame, whatever happened above.
                try { if (AppWindow.Presenter is OverlappedPresenter overlapped) overlapped.SetBorderAndTitleBar(false, false); }
                catch (Exception ex) { failure ??= ex.Message; }
                bool stripped = false;
                try { if (HasFrame()) { StripFrameStyles(); stripped = true; } }
                catch (Exception ex) { failure ??= ex.Message; }
                if (stripped) failure = (failure != null ? failure + "; " : "") + $"a frame was left, styles cleared directly: now {DescribeFrame()}";
                _ownPresenterSwitch--;
            }
            var (nowAt, nowSize) = (AppWindow.Position, AppWindow.Size);
            DebugLogger.Log($"[Display] Scarlett was out of full screen ({why}): {found}; put back in full screen: now presenter {DescribePresenter()}, {DescribeFrame()}, window {new ScreenBox(nowAt.X, nowAt.Y, nowSize.Width, nowSize.Height)}"
                + (failure != null ? $" ({failure})" : ""));
        }

        private string DescribeFrame() => HasFrame()
            ? $"framed (style 0x{GetWindowLong(_hwnd, GwlStyle):X8}, extended 0x{GetWindowLong(_hwnd, GwlExStyle):X8})"
            : "no frame";

        /// <summary>
        /// The display Scarlett's window belongs on: the living-room display picked in Settings (as in
        /// <see cref="ApplyLivingRoomDisplay"/>) when it is connected, otherwise the one the window is on.
        /// </summary>
        private DisplayArea? HomeDisplay()
        {
            if (DeviceProfile.IsLivingRoom)
            {
                ulong requested = SettingsStore.Data.LivingRoomDisplay;
                var picked = requested == 0 ? DisplayArea.Primary
                    : DisplayArea.FindAll().FirstOrDefault(area => area.DisplayId.Value == requested);
                if (picked != null) return picked;
            }
            return DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        }

        private string DescribePresenter() => AppWindow.Presenter switch
        {
            OverlappedPresenter overlapped => $"Overlapped ({overlapped.State})",
            { } presenter => presenter.Kind.ToString(),
            null => "none",
        };

        /// <summary>
        /// The overlapped presenter with no border or title bar, restored (not maximized): the way through for Scarlett's
        /// own moves. A fresh overlapped presenter has a frame, so it is taken off every time, as the constructor does.
        /// </summary>
        private void UseBorderlessOverlapped()
        {
            if (AppWindow.Presenter is not OverlappedPresenter) AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (AppWindow.Presenter is not OverlappedPresenter overlapped) return;
            overlapped.SetBorderAndTitleBar(false, false);
            overlapped.IsResizable = false;
            overlapped.IsMinimizable = false;
            if (overlapped.State != OverlappedPresenterState.Restored) overlapped.Restore(false);
        }

        /// <summary>Explain what's missing before Scarlett can be the Xbox mode home screen.</summary>
        public void ShowSetup(XboxModeProblem problem)
        {
            ShellPageControl.Deactivate();
            ShellPageControl.Visibility = Visibility.Collapsed;
            OnboardingPageControl.Hide();
            UpdatePageControl.Hide();
            PrepareFullScreen();
            SetupPageControl.Show(problem);
        }

        /// <summary>Windows relaunched the home app, or Game Bar's Home / Library was pressed, while we're running.</summary>
        public void Reactivate(string? tab = null)
        {
            // A dev preview runs on the desktop of whatever PC it's on, so Xbox mode's state there says nothing.
            if (SettingsStore.Data.OnboardingCompleted && !XboxMode.IsOn && !DeviceProfile.IsLivingRoom && !DevPreview.Active
                && XboxMode.Problem() is var problem && problem != XboxModeProblem.None)
            {
                ShowSetup(problem);
                return;
            }
            ShowShell(tab);
        }

        /// <summary>
        /// Stop everything that polls or owns windows; called before the process exits. Every caller ends the process
        /// when this returns (Quit, App.ExitApp, App.RestartApp, CloseWithWindows): nothing may go back to the message
        /// loop after it, as what is stopped here is no longer there for a callback to use.
        /// </summary>
        public void ShutDown()
        {
            if (_shuttingDown) return;
            _shuttingDown = true;
            // First: the run is ending on purpose, however long the rest takes (Services.SafeStart).
            SafeStart.EndRun("Scarlett is closing");
            SettingsStore.Changed -= OnSettingsChanged;
            AllyButtons.Pressed -= OnAllyButtonPressed;
            AllyButtons.Held -= OnAllyButtonHeld;
            AllyButtons.HasHold = null;
            AllyButtons.LegionPressed -= OnLegionButtonPressed;
            AllyButtons.TimesHold = null;
            AllyButtons.IsLayerButton = null;
            AllyButtons.ExtraButton -= OnExtraDeviceButton;
            AllyButtons.ExtraHeld -= OnExtraDeviceButtonHeld;
            DeviceButtonKeys.ReleaseAll("Scarlett is closing");
            CommandCenterBridge.MenuRequested -= OnWidgetMenuRequested;
            _menuShortcut.Stop();
            UpdateXboxButton(); // stops watching it, and gives it back to Windows just below
            _fullScreenCheck?.Stop();
            AppWindow.Changed -= OnAppWindowChanged;
            GamePresets.Changed -= OnPresetSwitched;
            _paceLook?.Stop();
            RemoveWindowSubclass(_hwnd, _frameWatch, UIntPtr.Zero);
            _keyboardShortcuts.Dispose();
            BackgroundGamepad.SetShortcutActive(false);
            DualSenseInput.Stop(); // its listener window and the pads' descriptions go with it
            TouchScreenInput.Stop();
            ApplyWindowsLeftEdge(takeOver: false);
            ApplyWindowsShortcuts(livingRoomMenu: false);
            // Before the page goes: their tabs leave the menu, and their threads end at their next statement.
            _session.Plugins.StopAll();
            ShellPageControl.CloseGameMenuWindow();
            ShellPageControl.CloseLoadingSurface();
            ShellPageControl.Deactivate();
            SetupPageControl.Hide();
            OnboardingPageControl.Hide();
            GameControllerMapping.ActionRequested -= OnSecondaryAction;
            UpdatePageControl.Hide();
            // The built-in controls back on if they were off for another controller: before the controller mapping's exit
            // write, which then goes to the controller as it is left.
            ExternalControllerSwitch.ShutDown();
            _controllerMapping.Dispose();
            _gyroAim.Dispose();
            // After the controller mapping: its exit write already puts the paddles back from desktop controls' stand-in keys.
            DesktopControlsService.ActionRequested -= OnDesktopAction;
            _desktopControls.Dispose();
            PointerHider.Stop();
            ForegroundMonitor.Changed -= UpdateLauncherForeground;
            _behindRecheck?.Stop();
            _recordWaitTimer?.Stop();
            ForegroundMonitor.Stop();
            // No game preset switch starts from here on; one being written gets a moment to finish (the next start puts
            // back what applies then, as before).
            GamePresets.ShutDown();
            Services.Sleep.SleepCoordinator.ShutDown();
            // The way out of download mode asks for the normal power limit again; its write is on the power backend's
            // own thread. An Ally whose mode changes with it pauses 1.5 s before the write, hence more than a second.
            Services.Power.PowerService.WaitForWrite(PowerWriteWait);
            Services.Sleep.Hibernation.ShutDown();
            Services.Sleep.PowerButtonService.Close("Scarlett is closing");
            FpsService.Shutdown();
        }

        /// <summary>
        /// How long the clean-up gets once Windows is ending the session. Windows ends an app that is still answering
        /// WM_ENDSESSION after about 5 s, wherever it is by then. The clean-up takes about a second on a handheld, but its
        /// waits for hardware work caught under way (the controller being switched on, a game preset being written, the
        /// way out of download mode, the power button daemon's goodbye) add up to more than that at their longest. Past
        /// this, Scarlett ends itself as a clean exit: each of those is finished or written again at the next start.
        /// </summary>
        private static readonly TimeSpan EndSessionLimit = TimeSpan.FromSeconds(3);

        /// <summary>How long the clean-up waits for a power limit still being written (PowerService.WaitForWrite).</summary>
        private static readonly TimeSpan PowerWriteWait = TimeSpan.FromSeconds(2);

        // Kept so the timer isn't collected while the clean-up runs.
        private System.Threading.Timer? _closeDeadline;

        /// <summary>
        /// Windows closes Scarlett (the window's close, or the session ending: sign-out, restart, shutdown, an install
        /// over the running app): clean up, then end the process here, on this thread, before it dispatches anything
        /// else. ShutDown() alone left the message loop running with the services stopped and the window going: timers
        /// and callbacks already queued then ran against that, and the first to throw inside the dispatcher's own
        /// callback ended Scarlett as a crash (CoreMessagingXP.dll, 0xc000027b), which Application.UnhandledException
        /// never sees. A clean-up already under way (Quit, ExitApp, RestartApp, or this) ends the process itself when
        /// it is done, so a second message arriving meanwhile changes nothing.
        /// </summary>
        /// <param name="limit">The longest the clean-up may take before the process ends anyway; none for a plain close.</param>
        private void CloseWithWindows(string why, TimeSpan? limit = null)
        {
            if (_shuttingDown) return;
            DebugLogger.Log($"[App] closing: {why}");
            if (limit is { } most)
                _closeDeadline = new System.Threading.Timer(_ =>
                {
                    DebugLogger.Log($"[App] the clean-up is still running {most.TotalSeconds:0} s into closing; ending Scarlett now, the next start finishes what is left");
                    Environment.Exit(0);
                }, null, most, System.Threading.Timeout.InfiniteTimeSpan);
            try { ShutDown(); }
            catch (Exception ex) { DebugLogger.Log($"[App] clean-up while closing failed: {ex.Message}"); }
            App.ExitApp();
        }

        /// <summary>
        /// Desktop mode: where Scarlett may stay in the background it does (DesktopMode); otherwise, as before, leave Xbox
        /// mode if it's on (Windows asks the user to confirm), then quit.
        /// </summary>
        private async void LeaveToDesktop()
        {
            if (_leaving) return;
            _leaving = true;
            try
            {
                if (await DesktopMode.TrySwitchToBackgroundAsync()) return;
                if (XboxMode.IsOn && !await LeaveXboxModeAsync()) return; // the user chose to stay
                Quit();
            }
            finally { _leaving = false; }
        }

        private void Quit()
        {
            ShutDown();
            ShowWindow(_hwnd, 0 /* SW_HIDE */);
            App.ExitApp();
        }

        // ── Desktop mode's window (DesktopMode decides) ──

        bool IDesktopModeHost.UpdateShowing => UpdatePageControl.IsShowing;

        bool IDesktopModeHost.SetupShowing => SetupPageControl.Visibility == Visibility.Visible;

        void IDesktopModeHost.HideForDesktop()
        {
            // A menu closes as it does for an action (a game under it keeps the screen, still paused); everything else runs on.
            if (ShellPageControl.GameMenuOpen) ShellPageControl.ResumeFromMenu(unpause: false);
            ShowWindow(_hwnd, 0 /* SW_HIDE */);
            UpdateLauncherForeground(); // Home idles: nothing of it is on screen
        }

        void IDesktopModeHost.ShowShellOn(string? tab)
        {
            ShowShell(tab);
            App.ForceForeground();
        }

        void IDesktopModeHost.Say(string text) => ShellPageControl.ShowShellToast(text);

        void IDesktopModeHost.Quit() => Quit();

        private static async Task<bool> LeaveXboxModeAsync()
        {
            var off = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check() { if (!XboxMode.IsOn) off.TrySetResult(true); }
            XboxMode.Changed += Check;
            try
            {
                XboxMode.Leave();
                var finished = await Task.WhenAny(off.Task, Task.Delay(TimeSpan.FromSeconds(30)));
                return finished == off.Task;
            }
            finally { XboxMode.Changed -= Check; }
        }

        // ── ROG Xbox Ally buttons ─────────────────────────────────────────────

        /// <summary>
        /// A press of one of the device buttons (the Ally's Command Center / Armoury Crate / Library, a Legion Go's
        /// Legion L and R). Where the button obeys its map (<see cref="DeviceButtonApplies"/>) the press runs what
        /// Settings → Controller says for the map that applies now; otherwise it keeps what <see cref="OnAllyButton"/>
        /// does with it. Arrives on the button listener's thread: everything read here is a plain settings value, and
        /// the map is looked up on the UI thread.
        /// </summary>
        private void OnAllyButtonPressed(byte code) => OnDeviceButtonPressed(code, layer: null);

        /// <summary>
        /// A press of Legion L or R, with whether the secondary layer was held as the button went down: the press may
        /// come at the release (the button has a hold somewhere), when the layer may have changed.
        /// </summary>
        private void OnLegionButtonPressed(byte code, bool layer) => OnDeviceButtonPressed(code, layer);

        /// <summary>layer: whether the secondary layer was held, as the listener saw it; null: read when the press runs (the Allys).</summary>
        private void OnDeviceButtonPressed(byte code, bool? layer)
        {
            if (!DeviceButtonApplies(code))
            {
                DebugLogger.Log($"[AllyButtons] button {code}: its map doesn't apply (Scarlett in control: {PowerService.ScarlettControl}, "
                    + $"third-party app: {PowerService.ThirdPartyHasButtons}, device: {ControllerMap.DeviceFamily?.ToString() ?? "none"})");
                OnAllyButton(code);
                return;
            }
            if (Services.Sleep.SleepCoordinator.Active || !SettingsStore.Data.OnboardingCompleted || _shuttingDown) return;
            // On the Allys, whether a Secondary-function paddle goes with this click is settled here, as the click arrives:
            // the chip reports the click when the button comes up, and by the time the UI thread runs it the paddle may be
            // up too (GameControllerMapping.SecondaryLayerHeldForClick). A Legion button brings its own, taken as it went down.
            bool taken = layer ?? GameControllerMapping.SecondaryLayerHeldForClick;
            DispatcherQueue.TryEnqueue(() => RunDeviceButton(code, held: false, taken));
        }

        /// <summary>
        /// What the device buttons do without any setting, and where their maps don't count: a third-party app has
        /// the device, or the widget asked for the menu.
        /// </summary>
        private void OnAllyButton(byte code)
        {
            if (Services.Sleep.SleepCoordinator.Active) return;
            if (!SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing) return;
            // On a Legion Go the two Legion buttons belong to Legion Space while it runs: it opens itself on them,
            // and Scarlett taking the screen right after would fight it. They are Scarlett's once it is in control.
            if (Handheld.Current.DeviceButtons?.OemOwnsButtonsWhileOemInControl == true && !PowerService.ScarlettControl) return;
            // With Scarlett in charge of performance, the Command Center button opens Scarlett's menu: the in-game menu
            // over a game, the menu over Home, or the quick menu over anything else (ScarlettMenu.Decide). The same while
            // a third-party app has the device and Armoury Crate is off. With Armoury Crate running beside that app,
            // the button is Armoury Crate's.
            if (code == AllyButtons.CommandCenterPress && !DeviceProfile.IsLivingRoom
                && (PowerService.ScarlettControl || (PowerService.ThirdPartyHasButtons && !ArmouryCrateServices.Running)))
            {
                DispatcherQueue.TryEnqueue(() => HandleMenuRequest(quickMenuOutside: true));
                return;
            }

            // The Ally's Library button opens Scarlett's Library. Other apps may react to the same press and
            // grab the screen, so take the foreground back a moment later too. Not while a third-party app has the
            // device (G-Helper, Handheld Companion): it handles the button itself (PowerService.ThirdPartyHasButtons).
            if (code != AllyButtons.LibraryPress && code != AllyButtons.LegacyAcPress) return;
            if (PowerService.ThirdPartyHasButtons) return;
            App.ShowTabFromRedirect("library");
            _ = Task.Delay(700).ContinueWith(_ => App.ShowTabFromRedirect("library"));
        }

        /// <summary>
        /// Whether a button can have a hold now: it obeys its map and has a hold slot on this device (the Allys
        /// without an Xbox button type Ctrl+Alt+Del on a held Command Center themselves: DeviceButtons.SlotExists). The Armoury Crate button's hold code (167, older Allys) counts
        /// whenever that holds; the holds the chip's keyboard types (F22 = Library, F21 = Command Center) only while
        /// Scarlett is in charge, as for the press: otherwise Armoury Crate SE runs and acts on those keys itself.
        /// What the hold does, if anything, depends on the map in front and is looked up when it happens
        /// (<see cref="RunDeviceButton"/>). Asked on the button listener's thread: everything read here is a plain
        /// settings value.
        /// </summary>
        private static bool HasHoldShortcut(byte code) =>
            DeviceButtonApplies(code) && ControllerMap.DeviceFamily is { } family
            && HoldShortcuts.SlotFor(code) is { } button && DeviceButtons.SlotExists(family, button, DeviceSlot.Hold);

        /// <summary>
        /// Whether this button obeys its map now (DeviceButtons.Applies): on an Ally or a Legion Go that isn't a
        /// living-room PC, while Scarlett is in control (the older Allys' Armoury Crate button always), and a
        /// third-party app in control keeps the Library button. Asked on the listener's thread.
        /// </summary>
        private static bool DeviceButtonApplies(byte code) =>
            DeviceButtons.Applies(code, ControllerMap.DeviceFamily, PowerService.ScarlettControl, PowerService.ThirdPartyHasButtons);

        /// <summary>
        /// Whether a Legion button (by its id in the maps) has its press told from a hold as it goes down: it obeys its
        /// map now and some map sets a hold for it (DeviceButtons.HoldSetAnywhere). Otherwise its press goes at once.
        /// Asked on the listener's thread: everything read here is a plain settings value.
        /// </summary>
        private static bool TimesDeviceHold(string button)
        {
            if (ControllerMap.DeviceFamily is not { } family || !DeviceButtons.IsLegion(family)) return false;
            bool applies = HoldShortcuts.PressCodeFor(button) is { } code ? DeviceButtonApplies(code)
                : DeviceButtons.ExtraApplies(button, family, PowerService.ScarlettControl);
            return applies && DeviceButtons.HoldSetAnywhere(SettingsStore.Data.DeviceButtons, family, button);
        }

        /// <summary>
        /// Whether an extra button holds the secondary layer as it goes down: it has the Secondary function role and obeys
        /// its map now. Asked on the listener's thread.
        /// </summary>
        private static bool IsDeviceLayerButton(string button) =>
            ControllerMap.DeviceFamily is { } family && DeviceButtons.ExtraApplies(button, family, PowerService.ScarlettControl)
            && DeviceButtons.IsLayerButton(SettingsStore.Data.DeviceButtons, family, button);

        private void OnAllyButtonHeld(byte code)
        {
            if (!SettingsStore.Data.OnboardingCompleted || _shuttingDown) return;
            DispatcherQueue.TryEnqueue(() => RunDeviceButton(code, held: true));
        }

        /// <summary>
        /// The library game or app whose map the device buttons follow now, by its key: the game the in-game menu is
        /// open over, else the game or app in front. Null: nothing from the library is in front (Scarlett's home, the
        /// desktop, anything else), where only the Global map applies.
        /// </summary>
        private string? DeviceButtonContext() =>
            // The quick menu's own window is in front, but the game or app beside it is what the player is in: the
            // foreground seam (GameSession.ForegroundProcessId) sees through the sidebar to it, library game or not.
            DeviceButtons.ContextOf(ShellPageControl.QuickMenuOpen, ShellPageControl.GameMenuOpen, ShellPageControl.GameMenuGame?.Key,
                GameSession.IsForeground(_hwnd), () => PowerService.GameOrAppForForegroundProcess(GameSession.ForegroundProcessId)?.Key);

        /// <summary>
        /// Run a device button's press or hold as its map says (DeviceButtons decides, by the map in front and whether a
        /// Secondary-function paddle or back button is held: <paramref name="layer"/> as the listener saw it, or, when
        /// null, as it is now). On the UI thread. What ran is logged: a report of a button that "ignores its setting" then
        /// shows which map applied.
        /// </summary>
        private void RunDeviceButton(byte code, bool held, bool? layer = null)
        {
            if (_shuttingDown || ControllerMap.DeviceFamily is not { } family || HoldShortcuts.SlotFor(code) is not { } button) return;
            // The welcome tour asks for a Command Center press at Scarlett's home and shows the in-game menu for it.
            if (!held && button == DeviceButtons.CommandCenter && SettingsStore.Data.InGameMenu && !UpdatePageControl.IsShowing
                && GameSession.IsForeground(_hwnd) && ShellPageControl.TryOpenTourMenu()) return;
            var settings = SettingsStore.Data.DeviceButtons;
            string? context = DeviceButtonContext();
            bool quickAccess = ControllerMap.QuickAccessReplacesGameBar;
            bool layerHeld = !held && (layer ?? GameControllerMapping.SecondaryLayerHeld);
            var function = held ? DeviceButtons.ForHold(settings, family, button, context, quickAccess)
                : DeviceButtons.ForPress(settings, family, button, context, layerHeld, quickAccess);
            // Which map the press or hold went by and what it ran: a report of a button "doing nothing" can be told apart
            // from one Scarlett never heard (no "[AllyButtons] button …" line before it).
            DebugLogger.Log($"[AllyButtons] {button} {(held ? "hold" : "press")} (map: {context ?? "global"}"
                + $"{(layerHeld ? ", secondary layer held" : "")}): {(function is { } set ? (set.IsKey ? "keys" : set.Action) : "nothing")}");
            if (function is not { } run) return;
            if (held) Controls.SliderMotion.Click(0.6, 70); // felt in the grips the moment the hold counts
            RunDeviceFunction(run);
        }

        // ── Extra device buttons (a Legion Go's back buttons) ───────────

        /// <summary>
        /// One of the device's extra buttons went down or up (AllyButtons.ExtraButton, on the listener's thread), with
        /// whether the secondary layer was held as it went down. Both go through the UI thread's queue, so a let-go is
        /// always handled after its press.
        /// </summary>
        private void OnExtraDeviceButton(string button, bool down, bool layer)
        {
            if (!DispatcherQueue.TryEnqueue(() => RunExtraDeviceButton(button, down, layer)) && !down)
                DeviceButtonKeys.Release(button, "let go");
        }

        /// <summary>An extra button with a hold was held past the hold time (AllyButtons.ExtraHeld, on the listener's thread).</summary>
        private void OnExtraDeviceButtonHeld(string button)
        {
            if (!SettingsStore.Data.OnboardingCompleted || _shuttingDown) return;
            DispatcherQueue.TryEnqueue(() => RunExtraDeviceHold(button));
        }

        /// <summary>
        /// An extra button's hold runs what its map in front says, under the same condition as its press: an action once,
        /// a key or combination tapped once (the button is still down, but the hold is one moment). On the UI thread.
        /// </summary>
        private void RunExtraDeviceHold(string button)
        {
            if (_shuttingDown || Services.Sleep.SleepCoordinator.Active || !SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing) return;
            if (ControllerMap.DeviceFamily is not { } family || !DeviceButtons.ExtraApplies(button, family, PowerService.ScarlettControl)) return;
            string? context = DeviceButtonContext();
            var function = DeviceButtons.ForHold(SettingsStore.Data.DeviceButtons, family, button, context, ControllerMap.QuickAccessReplacesGameBar);
            DebugLogger.Log($"[Input] {button} hold (map: {context ?? "global"}): {(function is { } set ? (set.IsKey ? "keys" : set.Action) : "nothing")}");
            if (function is not { } run) return;
            Controls.SliderMotion.Click(0.6, 70); // felt in the grips the moment the hold counts
            RunDeviceFunction(run);
        }

        /// <summary>
        /// An extra button's press runs what its map in front says, under the same condition as Legion L and R
        /// (DeviceButtons.ExtraApplies): an action once, a key or combination held down until the button is let go
        /// (DeviceButtonKeys). With the secondary layer held as it went down (<paramref name="layer"/>), its secondary
        /// function instead, where it has one, held the same way. A controller button runs nothing here: the controller
        /// sends it itself (BackButtonRemapApplier), and still reports the button pressed. Nor does a button with the
        /// Secondary function role: it only holds the layer. A let-go puts its keys up, whatever else has changed
        /// meanwhile. On the UI thread.
        /// </summary>
        private void RunExtraDeviceButton(string button, bool down, bool layer)
        {
            if (!down)
            {
                DeviceButtonKeys.Release(button, "let go");
                return;
            }
            if (_shuttingDown || Services.Sleep.SleepCoordinator.Active || !SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing) return;
            if (ControllerMap.DeviceFamily is not { } family || !DeviceButtons.ExtraApplies(button, family, PowerService.ScarlettControl)) return;
            string? context = DeviceButtonContext();
            var function = DeviceButtons.ForPress(SettingsStore.Data.DeviceButtons, family, button, context, layer,
                ControllerMap.QuickAccessReplacesGameBar);
            // A back button with nothing set is pressed all the time by the hand that holds the device: not worth a line.
            if (function is not { } run) return;
            DebugLogger.Log($"[Input] {button} press{(layer ? " (layer held)" : "")} (map: {context ?? "global"}): {(run.IsKey ? "keys" : run.Action)}");
            if (run.IsKey && DeviceButtons.HoldsKeys(button)) DeviceButtonKeys.Press(button, run, context, layer);
            else RunDeviceFunction(run);
        }

        // ── The Xbox Allys' Xbox button ─────────────────────────────────

        /// <summary>
        /// Start or stop watching the device's system button (the Xbox Allys' Xbox button). It is watched while it is
        /// free (ControllerMap.SystemButtonFree: a driver keeps it from Windows' shell, so Windows no longer opens Game
        /// Bar on it and only Scarlett hears it), after first-run setup and until closing. While it isn't free, Windows
        /// keeps it: Scarlett neither watches it nor touches Windows' Game Bar setting.
        /// </summary>
        private void UpdateXboxButton()
        {
            bool watch = ControllerMap.SystemButtonFree && !_shuttingDown && SettingsStore.Data.OnboardingCompleted;
            _xboxContextPid = -1; // the library or the maps may have changed: look up the game in front again
            if (watch == _xboxButtonPoll.IsRunning) return;
            _xboxGesture.Reset();
            if (watch) _xboxButtonPoll.Start();
            else _xboxButtonPoll.Stop();
            // Where the Xbox Allys' Xbox button can be read: the controller's raw reports (XInput never shows it there).
            BackgroundGamepad.SetXboxButtonWatch(watch);
            DebugLogger.Log($"[Input] Xbox button: {(watch ? "watched" : "not watched")}");
        }

        /// <summary>
        /// <see cref="DeviceButtonContext"/> for the Xbox button's poll, every 50 ms: the library lookup for the window in
        /// front runs once per process in front rather than on every tick.
        /// </summary>
        private string? XboxButtonContext()
        {
            if (ShellPageControl.GameMenuOpen || GameSession.IsForeground(_hwnd)) return DeviceButtonContext();
            int pid = GameSession.ForegroundProcessId;
            if (pid != _xboxContextPid)
            {
                _xboxContextPid = pid;
                _xboxContextGame = PowerService.GameOrAppForForegroundProcess(pid)?.Key;
            }
            return _xboxContextGame;
        }

        /// <summary>
        /// Every 50 ms while the Xbox button is watched, Scarlett in front or not (the raw reports reach Scarlett in the
        /// background too). Runs a tap's press or a hold as the map in front says, at once: Windows can't hear the
        /// button, so nothing of Windows' opens on it to wait for. The button's Windows choice runs what Windows would.
        /// </summary>
        private void PollXboxButton()
        {
            if (_shuttingDown) return;
            var gesture = _xboxGesture.Poll(BackgroundGamepad.ReadXboxButton(), Environment.TickCount64);
            if (gesture == ButtonGesture.None) return;
            // As for the other device buttons: not while asleep or on the update screen.
            if (Services.Sleep.SleepCoordinator.Active || !SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing) return;
            bool held = gesture == ButtonGesture.Hold;
            var settings = SettingsStore.Data.DeviceButtons;
            string? context = XboxButtonContext();
            bool quickAccess = ControllerMap.QuickAccessReplacesGameBar;
            var function = held ? DeviceButtons.ForHold(settings, DeviceButtonFamily.XboxAlly, DeviceButtons.Xbox, context, quickAccess, systemButtonFree: true)
                : DeviceButtons.ForPress(settings, DeviceButtonFamily.XboxAlly, DeviceButtons.Xbox, context, layerHeld: false, quickAccess, systemButtonFree: true);
            DebugLogger.Log($"[Input] Xbox button {(held ? "hold" : "press")} (map: {context ?? "global"}): {(function is { } set ? (set.IsKey ? "keys" : set.Action) : "nothing")}");
            if (function is not { } run) return;
            if (held) Controls.SliderMotion.Click(0.6, 70); // felt in the grips the moment the hold counts
            PointerHider.ControllerUsed(); // the menu opened with the controller shows no mouse pointer
            RunDeviceFunction(run);
        }

        private void RunDeviceFunction(DeviceFunction function)
        {
            if (function.IsKey)
            {
                TapKeys(function.Key);
                return;
            }
            switch (function.Action)
            {
                case DeviceButtons.Menu:
                    // Scarlett's menu over Home or a game, with the quick menu over anything else.
                    HandleMenuRequest(quickMenuOutside: true);
                    break;
                case DeviceButtons.Widget:
                    if (UpdatePageControl.IsShowing) return;
                    // Not over a game that is still starting, as the press never did while the in-game menu is on.
                    if (ShellPageControl.GameStarting && SettingsStore.Data.InGameMenu) return;
                    // Over the in-game menu: the menu closes and the game stays paused.
                    if (ShellPageControl.GameMenuOpen) ShellPageControl.ResumeFromMenu(unpause: false);
                    OpenWidget();
                    break;
                case DeviceButtons.OpenLibrary:
                    if (UpdatePageControl.IsShowing) return;
                    // Other apps may react to the same press and grab the screen, so take the foreground back a
                    // moment later too.
                    App.ShowTabFromRedirect("library");
                    _ = Task.Delay(700).ContinueWith(_ => App.ShowTabFromRedirect("library"));
                    break;
                case { } action when action != DeviceButtons.Nothing:
                    RunHoldAction(action);
                    break;
            }
        }

        /// <summary>
        /// Type a key or combination once for whatever is in front: the device buttons report a click, never how long
        /// they are held, so the keys go down (modifiers first), stay for a moment (games read the keyboard once per
        /// frame) and come up in reverse.
        /// </summary>
        private static async void TapKeys(int keyCombo)
        {
            var keys = KeyCombo.Keys(keyCombo);
            try
            {
                foreach (ushort key in keys) GameSession.SetMappedKey(key, down: true);
                await Task.Delay(60);
            }
            catch (Exception ex) { DebugLogger.Log($"[AllyButtons] sending keys failed: {ex.Message}"); }
            finally
            {
                for (int i = keys.Count - 1; i >= 0; i--) GameSession.SetMappedKey(keys[i], down: false);
            }
        }

        /// <summary>A secondary function's Windows action (paddle held + button): run as a hold shortcut's action runs.</summary>
        private void OnSecondaryAction(string action)
        {
            if (!SettingsStore.Data.OnboardingCompleted || _shuttingDown) return;
            RunHoldAction(action);
        }

        /// <summary>A Desktop map button's Windows action (desktop controls): run as a hold shortcut's action runs.</summary>
        private void OnDesktopAction(string action)
        {
            if (!SettingsStore.Data.OnboardingCompleted || _shuttingDown) return;
            RunHoldAction(action);
        }

        /// <summary>
        /// Run a HoldShortcuts action on the UI thread, minding the in-game menu. Game Bar opens Quick access instead
        /// while "Open Quick access instead of Game Bar" is on (DeviceButtons.EffectiveAction).
        /// </summary>
        private void RunHoldAction(string action)
        {
            action = DeviceButtons.EffectiveAction(action, ControllerMap.QuickAccessReplacesGameBar);
            // A theme preview holds back what changes how the controller works (desktop controls) and, with Scarlett in front,
            // what leaves it (Task View, Game Bar, Task Manager). With a game in front they go on: the player has left
            // Scarlett already, and the preview ends when it is back in front. A screenshot, a recording, the touch
            // keyboard, sleep and Quick access always go on.
            if ((action == HoldShortcuts.DesktopControls
                    || (ScarlettInFront && action is HoldShortcuts.TaskView or HoldShortcuts.GameBar or HoldShortcuts.TaskManager))
                && Surfaces.Themes.ThemePreview.Holds(Surfaces.Themes.PreviewGate.LeaveScarlett))
                return;
            if (action == HoldShortcuts.QuickMenu)
            {
                RunQuickMenuAction("action");
                return;
            }
            // A screenshot over the in-game menu: the game resumes and the shot follows once the menu has faded, so it
            // shows the game rather than the menu or a pause screen.
            if (action == HoldShortcuts.Screenshot && ShellPageControl.GameMenuOpen)
            {
                ShellPageControl.ResumeFromMenu();
                _ = Task.Delay(700).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => CommandCenterBridge.RunAction(action)));
                return;
            }
            // Over the in-game menu: the menu closes and the game stays paused, as for the Command Center widget. Over
            // Home the menu just closes (ResumeFromMenu has no game to resume there), and the quick menu hands the game
            // its focus back.
            bool menuClosed = ShellPageControl.GameMenuOpen;
            // Record what happened: Game Bar records the window in front, so the window to record is noted now, before
            // the menu closes (the one the menu is over; with no menu, the one in front unless it is Scarlett's own).
            IntPtr recordWindow = action != HoldShortcuts.Record ? IntPtr.Zero
                : menuClosed ? ShellPageControl.GameMenuWindow
                : GameSession.ActualForegroundProcessId == Environment.ProcessId ? IntPtr.Zero : GameSession.ActualForegroundWindow;
            if (menuClosed) ShellPageControl.ResumeFromMenu(unpause: false);
            if (action == HoldShortcuts.Record)
            {
                RecordOnceGameInFront(recordWindow);
                return;
            }
            // The touch keyboard from a shortcut pressed with a back paddle held (a secondary function, or the paddle's
            // own Desktop map function) opens once the paddle is let go: Windows closes it when a hardware key comes up,
            // and the paddle's stand-in key is one.
            if (action == HoldShortcuts.Keyboard)
            {
                OnScreenKeyboard.ToggleOnceKeysAreUp(() => GameControllerMapping.StandInKeyDown);
                return;
            }
            CommandCenterBridge.RunAction(action);
        }

        // A Record press waiting for the game's window to be in front (RecordOnceGameInFront): the window noted at the
        // press and since when; and the timer that looks. Null: nothing waits.
        private (IntPtr Window, long Since)? _recordWait;
        private DispatcherQueueTimer? _recordWaitTimer;

        /// <summary>
        /// Ask Windows to record what happened once <paramref name="window"/>, the game's or app's window noted at the
        /// press, is in front (RecordWhenInFront.Next): at once when it already is; after a menu closed, when the focus
        /// is back with it, at most RecordWhenInFront.WaitMs; never to another window, and not at all when none was
        /// noted (Home in front) or a menu opens again meanwhile. One press waits at a time: another meanwhile is
        /// dropped, so two never land together.
        /// </summary>
        private void RecordOnceGameInFront(IntPtr window)
        {
            if (_recordWait != null)
            {
                DebugLogger.Log("[Record] not sent: an earlier Record press is still waiting for the game");
                return;
            }
            if (RecordStepNow(window, waitedMs: 0) != RecordStep.Wait) return;
            _recordWait = (window, Environment.TickCount64);
            if (_recordWaitTimer == null)
            {
                var timer = DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(RecordWhenInFront.PollMs);
                timer.IsRepeating = true;
                timer.Tick += (_, _) => RecordWaitTick();
                _recordWaitTimer = timer;
            }
            _recordWaitTimer.Start();
        }

        private void RecordWaitTick()
        {
            if (_shuttingDown || _recordWait is not { } wait)
            {
                _recordWait = null;
                _recordWaitTimer?.Stop();
                return;
            }
            if (RecordStepNow(wait.Window, Environment.TickCount64 - wait.Since) == RecordStep.Wait) return;
            _recordWait = null;
            _recordWaitTimer?.Stop();
        }

        /// <summary>
        /// Do what RecordWhenInFront.Next says for the window noted at the press, but wait: send, or log why nothing was
        /// sent. In front means that very window has the focus (GameSession.IsForeground), as for the Quick access Record
        /// tile; while Quick access still holds the focus for a button that is down, it isn't.
        /// </summary>
        private RecordStep RecordStepNow(IntPtr window, long waitedMs)
        {
            var step = RecordWhenInFront.Next(window != IntPtr.Zero, GameSession.IsForeground(window), ShellPageControl.GameMenuOpen, waitedMs);
            if (step == RecordStep.Wait) return step;
            if (step != RecordStep.Send)
            {
                DebugLogger.Log(RecordWhenInFront.Reason(step, waitedMs) ?? $"[Record] not sent: {step}");
                return step;
            }
            if (waitedMs > 0) DebugLogger.Log($"[Record] sent: the game was back in front after {waitedMs} ms");
            try { CommandCenterBridge.RunAction(HoldShortcuts.Record); }
            catch (Exception ex) { DebugLogger.Log($"[Record] failed: {ex.Message}"); }
            return step;
        }

        /// <summary>
        /// The quick menu as a Windows action (a hold, a device button, a secondary function, a Desktop map button, the
        /// widget): it toggles over a game or app; with Scarlett in front it is the menu over Home; over the full
        /// in-game menu it does nothing (QuickMenu.ForAction).
        /// </summary>
        private void RunQuickMenuAction(string why, bool lookedAgain = false)
        {
            if (!SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing || _shuttingDown) return;
            if (!lookedAgain) _quickMenuPress++;
            bool quickOpen = ShellPageControl.QuickMenuOpen;
            bool fullOpen = ShellPageControl.GameMenuOverGame && !quickOpen;
            // Under a game's loading screen Scarlett's window is in front but Home isn't what shows: Quick access opens
            // over the loading screen (OpenQuickMenu) rather than the menu over Home behind it.
            bool scarlettInFront = GameSession.IsForeground(_hwnd) && !ShellPageControl.GameStarting;
            var step = QuickMenu.ForAction(quickOpen, fullOpen, scarlettInFront);
            DebugLogger.Log($"[QuickMenu] {why}: {step} (quick open={quickOpen}, full menu open={fullOpen}, Scarlett in front={scarlettInFront})");
            switch (step)
            {
                case QuickMenuStep.Close:
                    ShellPageControl.CloseQuickMenu(why, giveBack: true);
                    break;
                case QuickMenuStep.HomeMenu:
                    if (ShellPageControl.TryOpenTourMenu()) return;
                    if (ShellPageControl.HomeMenuOpen) ShellPageControl.ResumeFromMenu(); // closes it, as the menu button does
                    else ShellPageControl.OpenHomeMenu();
                    break;
                case QuickMenuStep.Sidebar:
                    OpenQuickMenu(why, lookedAgain);
                    break;
            }
        }

        /// <summary>
        /// A finger came in from the screen's left edge (TouchScreenInput): Quick access opens, as a button set to it
        /// opens it. It only opens: a swipe with a menu already up does nothing, where a button would close it.
        /// </summary>
        private void OnLeftSwipe()
        {
            if (!LeftSwipeOn || Services.Sleep.SleepCoordinator.Active) return; // off: the swipe is Windows' and opens Game Bar
            if (!SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing) return;
            WatchForGameBarAfterSwipe();
            if (ShellPageControl.QuickMenuOpen || ShellPageControl.HomeMenuOpen || ShellPageControl.GameMenuOverGame)
            {
                DebugLogger.Log("[QuickMenu] left swipe: a menu is open already");
                return;
            }
            // Game Bar may take the focus from the sidebar a moment after it opens: it keeps its place meanwhile.
            ShellPageControl.HoldQuickFocus(SwipeGameBarWatchMs);
            RunQuickMenuAction("left swipe");
        }

        /// <summary>A finger swiped back to the left (TouchScreenInput): the open quick menu closes, as B closes it.</summary>
        private void OnSwipeBack()
        {
            if (_shuttingDown || Services.Sleep.SleepCoordinator.Active) return;
            if (ShellPageControl.QuickMenuOpen) ShellPageControl.CloseQuickMenu("swipe back", giveBack: true);
            else if (ShellPageControl.HomeMenuOpen) ShellPageControl.ResumeFromMenu();
        }

        // In Xbox mode Windows opens Game Bar with the same swipe from the left edge, about a fifth of a second after
        // it, and Game Bar takes the focus from whatever Scarlett opened. Until Windows can be told not to, Scarlett
        // watches for Game Bar this long after a swipe and closes it.
        private const int SwipeGameBarWatchMs = 1500;
        private DispatcherQueueTimer? _swipeWatch;
        private long _swipeWatchUntil;
        private bool _swipeOverGameBarFrame;

        private void WatchForGameBarAfterSwipe()
        {
            _swipeWatchUntil = Environment.TickCount64 + SwipeGameBarWatchMs;
            // Game Bar's closed frame can be in front before the swipe (QuickMenu.OverFront): that alone is not Game Bar opening.
            _swipeOverGameBarFrame = GameBarInFront(LaunchMonitor.Foreground);
            if (_swipeWatch == null)
            {
                _swipeWatch = DispatcherQueue.CreateTimer();
                _swipeWatch.Interval = TimeSpan.FromMilliseconds(50);
                _swipeWatch.IsRepeating = true;
                _swipeWatch.Tick += (_, _) => CheckGameBarAfterSwipe();
            }
            _swipeWatch.Start();
        }

        private void CheckGameBarAfterSwipe()
        {
            if (_shuttingDown || Environment.TickCount64 > _swipeWatchUntil)
            {
                _swipeWatch?.Stop();
                return;
            }
            if (_widgetPressBusy) return;
            bool showing = GameBarShowingNow();
            if (!showing && (_swipeOverGameBarFrame || !GameBarInFront(LaunchMonitor.Foreground))) return;
            _swipeWatch?.Stop();
            DebugLogger.Log($"[QuickMenu] left swipe: Windows opened Game Bar too ({(showing ? "its widget reported" : "its frame is in front")}); closing it");
            CloseGameBarAfterSwipe();
            // Windows' own swipe is on again (turned on in Settings since Scarlett turned it off): off once more.
            ApplyWindowsLeftEdge(takeOver: true);
        }

        private async void CloseGameBarAfterSwipe()
        {
            ShellPageControl.HoldQuickFocus(WidgetPress.CloseSettleMs + 400);
            CloseGameBar();
            await Task.Delay(WidgetPress.CloseSettleMs + 100);
            if (_shuttingDown) return;
            if (ShellPageControl.QuickMenuOpen) ShellPageControl.RetakeQuickFocus();
            else if (ShellPageControl.HomeMenuOpen && !GameSession.IsForeground(_hwnd))
                DebugLogger.Log($"[QuickMenu] left swipe: Scarlett in front again after Game Bar={App.TakeForeground(_hwnd, keepOnTop: false)}");
        }

        // Counts the quick menu presses, so a second look (QuickMenu.LookAgainMs) is dropped once another press has come.
        private int _quickMenuPress;

        /// <summary>
        /// A press found no window in front: the same press once more, shortly, unless another has come since. As a
        /// Windows action whichever button it was: by then Scarlett may be in front (the menu over Home) or a window
        /// has arrived (the sidebar over it).
        /// </summary>
        private async void LookAgainForQuickMenu(string why)
        {
            int press = _quickMenuPress;
            await Task.Delay(QuickMenu.LookAgainMs);
            if (_shuttingDown || press != _quickMenuPress) return;
            RunQuickMenuAction(why, lookedAgain: true);
        }

        /// <summary>Game Bar or one of its widgets owns the window in front (a Store app's frame counts as the app inside it).</summary>
        private static bool GameBarInFront(IntPtr front) =>
            front != IntPtr.Zero && WidgetPress.IsGameBar(ProcessName(DesktopControlsService.WindowProcessId(front)));

        /// <summary>
        /// No menu can open now: the lock screen is in front, or Windows' secure desktop (a UAC prompt, Ctrl+Alt+Del) has
        /// the input (MenuFront.Unavailable). Nothing opens there, Game Bar included: true, and the press is dropped.
        /// </summary>
        private static bool MenusUnavailable(IntPtr foreground, string why)
        {
            if (!MenuFront.Unavailable(foreground, out string reason)) return false;
            DebugLogger.Log($"[QuickMenu] {why}: nothing opens, {reason}");
            return true;
        }

        /// <summary>
        /// Quick access over the window the player sees in front, or what stands in for it: the full menu over a
        /// recognised game in exclusive full screen (where no window shows over it) while the in-game menu is on; the
        /// menu over Home when Scarlett's own window is what shows. Not while Scarlett is starting up, updating, shutting
        /// down or putting the device to sleep, nor on the lock screen or Windows' secure desktop. What is in front is
        /// what shows (MenuFront): Game Bar, its closed frame, Start or the taskbar in front are looked under. Then
        /// QuickMenu.OverFront: Game Bar on screen is closed (and with Quick access in its place, Quick access opens once
        /// it has gone: <paramref name="gameBarClosed"/>), and with no window in front the press looks once more
        /// (<paramref name="lookedAgain"/>: this is that second look, which also looks down the windows on screen).
        /// </summary>
        private void OpenQuickMenu(string why, bool lookedAgain = false, bool gameBarClosed = false)
        {
            if (!SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing || _shuttingDown || Services.Sleep.SleepCoordinator.Active)
            {
                DebugLogger.Log($"[QuickMenu] {why}: not now (setup, the update page, shutting down or sleep)");
                return;
            }
            if (!lookedAgain) _quickMenuPress++; // the menu button comes straight here
            // The window the player is playing: the one in front, or for a moment after Quick access closed with a button
            // still held, the game it was over (its window keeps the focus until the button is let go:
            // GameMenuSurface.CloseQuickMenu), so it opens over that game again. The quick menu itself is never open here.
            var player = GameSession.PlayerForeground;
            int pid = GameSession.ForegroundProcessId;
            if (MenusUnavailable(player, why)) return;
            // A game is starting and Scarlett's own window has the focus under its loading screen: Quick access opens over
            // the loading screen, with Home's tabs (the game's window isn't up yet). The launch goes on underneath; when
            // the game's window takes over, the card closes as it does when anything else takes the focus.
            if (ShellPageControl.GameStarting && player != IntPtr.Zero && pid == Environment.ProcessId)
            {
                DebugLogger.Log($"[QuickMenu] {why}: a game is starting; opening over the loading screen");
                if (!ShellPageControl.OpenQuickMenu(_hwnd, null)) OnQuickMenuFailed(null, _hwnd);
                return;
            }
            // Scarlett's own windows in front count as nothing, and in desktop mode the desktop stands in for nothing
            // (DesktopModeRules.QuickMenuTarget). Then what shows: under Game Bar, Start or the taskbar.
            var front = DesktopMode.QuickMenuTarget(player, pid);
            // Down the windows on screen only on the second look, and not from one of Scarlett's own (the loading screen
            // while a game starts): what shows under that is Scarlett or the game on its way.
            bool ownInFront = player != IntPtr.Zero && pid == Environment.ProcessId;
            var found = MenuFront.Find(front, _hwnd, walkIfNone: lookedAgain && !ownInFront);
            var target = found.Window;
            // Nothing in front and only Scarlett's own window showing: as likely a game on its way back from Quick Resume,
            // which Scarlett coming forward would fight. Nothing to open over, as before.
            if (target == _hwnd && found.Foreground == IntPtr.Zero) target = IntPtr.Zero;
            bool replaces = ControllerMap.QuickAccessReplacesGameBar;
            switch (QuickMenu.OverFront(!gameBarClosed && GameBarShowingNow(), target != IntPtr.Zero, lookedAgain, replaces))
            {
                case QuickMenuStep.CloseGameBar:
                    DebugLogger.Log($"[QuickMenu] {why}: Game Bar is on screen (foreground 0x{player.ToInt64():X}, pid {pid}): closing it rather than opening under it");
                    if (_widgetPressBusy) DebugLogger.Log("[QuickMenu] still settling the last Game Bar press");
                    else CloseGameBar();
                    return;
                case QuickMenuStep.CloseGameBarThenOpen:
                    DebugLogger.Log($"[QuickMenu] {why}: Game Bar is on screen and Quick access replaces it: closing it, then Quick access");
                    CloseGameBarThen(() => OpenQuickMenu(why, gameBarClosed: true));
                    return;
                case QuickMenuStep.LookAgain:
                    DebugLogger.Log($"[QuickMenu] {why}: nothing in front right now (foreground 0x{player.ToInt64():X}, pid {pid}); looking again in {QuickMenu.LookAgainMs} ms");
                    LookAgainForQuickMenu(why);
                    return;
                case QuickMenuStep.Ignore:
                    DebugLogger.Log($"[QuickMenu] {why}: nothing to open over (foreground 0x{player.ToInt64():X}, pid {pid}); Quick access replaces Game Bar, so nothing opens");
                    return;
                case QuickMenuStep.Widget:
                    DebugLogger.Log($"[QuickMenu] {why}: nothing to open over (foreground 0x{player.ToInt64():X}, pid {pid}); the widget instead");
                    OpenWidget();
                    return;
            }
            if (found.Under)
                DebugLogger.Log($"[QuickMenu] {why}: {(found.Foreground == IntPtr.Zero ? "no window in front" : $"{MenuFront.ProgramOf(found.Foreground) ?? "a window"} in front (0x{found.Foreground.ToInt64():X})")}, "
                    + $"opening over what shows under it: 0x{target.ToInt64():X} ({MenuFront.ProgramOf(target) ?? "unknown"})");
            if (target == _hwnd)
            {
                OpenOverScarlett(why);
                return;
            }
            if (target != player && DesktopMode.Active && !found.Under)
            {
                DebugLogger.Log($"[DesktopMode] Quick access: nothing in front (foreground 0x{player.ToInt64():X}, pid {pid}), opening over the desktop (0x{target.ToInt64():X})");
                if (!ShellPageControl.OpenQuickMenu(target, null)) OnQuickMenuFailed(null, target);
                return;
            }
            int targetPid = target == player ? pid : DesktopControlsService.WindowProcessId(target);
            var game = PowerService.GameForForegroundProcess(targetPid);
            bool inGameMenu = InGameMenuNow;
            bool exclusive = game != null && GameSession.ExclusiveFullScreen();
            // Not while the game is still starting (its loading screen is still Scarlett's to hand over): Quick access then.
            if (!ShellPageControl.GameStarting && QuickMenu.Presentation(exclusive, game != null, inGameMenu) == QuickMenuStep.FullMenu)
            {
                DebugLogger.Log($"[QuickMenu] {why}: {game!.Name} is in exclusive full screen, opening the full menu instead");
                OpenGameMenu(game, target, preferKeyboard: false);
                return;
            }
            DebugLogger.Log($"[QuickMenu] {why}: opening over {ProcessName(targetPid)} ({game?.Name ?? "not a library game"})");
            if (!ShellPageControl.OpenQuickMenu(target, game)) OnQuickMenuFailed(game, target);
        }

        /// <summary>
        /// Scarlett's own window is what shows, under Game Bar's closed frame (which in Xbox mode can keep the focus after
        /// Game Bar closes: seen on an Xbox Ally X with 0.2.4), Start or the taskbar: Scarlett comes in front with the menu
        /// over Home. If Windows refuses it the focus, Quick access opens over Scarlett's window instead, without the focus
        /// if need be (QuickMenu.FocusRefused), rather than Game Bar.
        /// </summary>
        private void OpenOverScarlett(string why)
        {
            bool home = App.TakeForeground(_hwnd, keepOnTop: false);
            DebugLogger.Log($"[QuickMenu] {why}: Scarlett is what shows; in front now={home}");
            if (home)
            {
                if (ShellPageControl.TryOpenTourMenu()) return;
                if (!ShellPageControl.HomeMenuOpen) ShellPageControl.OpenHomeMenu();
                return;
            }
            if (!ShellPageControl.OpenQuickMenu(_hwnd, null)) OnQuickMenuFailed(null, _hwnd);
        }

        /// <summary>
        /// Game Bar is on screen and Quick access replaces it: Game Bar closes (Win+G, as the button that opens it), and
        /// once it has settled <paramref name="then"/> runs, unless another press came meanwhile.
        /// </summary>
        private async void CloseGameBarThen(Action then)
        {
            if (_widgetPressBusy)
            {
                DebugLogger.Log("[QuickMenu] still settling the last Game Bar press");
                return;
            }
            int press = ++_quickMenuPress;
            CloseGameBar();
            await Task.Delay(WidgetPress.CloseSettleMs + 100);
            if (_shuttingDown || press != _quickMenuPress) return;
            then();
        }

        /// <summary>
        /// The sidebar couldn't open, or couldn't take the focus over a recognised game (QuickMenu.FocusRefused): the full
        /// menu over that game while the in-game menu is on; in desktop mode one more try over the desktop; otherwise
        /// the Command Center widget as before the quick menu, or nothing while Quick access replaces Game Bar
        /// (QuickMenu.CouldNotOpen). Refused the focus anywhere else, the sidebar stays open without it and this isn't asked.
        /// </summary>
        private void OnQuickMenuFailed(Game? game, IntPtr window)
        {
            if (_shuttingDown) return;
            if (game != null && InGameMenuNow && !ShellPageControl.GameStarting && LaunchMonitor.IsAlive(window))
            {
                DebugLogger.Log($"[QuickMenu] fallback: the full menu over {game.Name}");
                LaunchMonitor.BringToFront(window);
                OpenGameMenu(game, window, preferKeyboard: false);
                return;
            }
            // In desktop mode the card tries once more over the desktop (DesktopModeRules.FallbackTarget).
            var desktop = DesktopMode.FallbackTarget(window);
            if (desktop != IntPtr.Zero)
            {
                DebugLogger.Log($"[DesktopMode] Quick access: trying again over the desktop (0x{desktop.ToInt64():X})");
                if (ShellPageControl.OpenQuickMenu(desktop, null)) return;
            }
            var step = QuickMenu.CouldNotOpen(ControllerMap.QuickAccessReplacesGameBar);
            DebugLogger.Log($"[QuickMenu] fallback: {(step == QuickMenuStep.Widget ? "the widget" : "nothing, Quick access replaces Game Bar")}");
            if (step == QuickMenuStep.Widget) OpenWidget();
        }

        /// <summary>
        /// The in-game menu setting as menu requests use it: off in desktop mode, where the full menu would need Scarlett's
        /// hidden window, so Quick access opens instead (DesktopModeRules.FullMenuAllowed).
        /// </summary>
        private static bool InGameMenuNow => SettingsStore.Data.InGameMenu && DesktopModeRules.FullMenuAllowed(DesktopMode.Active);

        private void OnWidgetMenuRequested()
        {
            if (DeviceProfile.IsLivingRoom) HandleMenuRequest(quickMenuOutside: false);
            else OnAllyButton(AllyButtons.CommandCenterPress);
        }

        private void ReturnLivingRoomHome()
        {
            if (_shuttingDown || !DeviceProfile.IsLivingRoom) return;
            ShowShell("home");
            App.ForceForeground();
        }

        /// <summary>
        /// A menu button press (ScarlettMenu.Decide). What is in front is what the player sees: a device button's press
        /// (<paramref name="quickMenuOutside"/>) looks under Game Bar's frame, Start or the taskbar (MenuFront), so the
        /// full menu opens over a library game under them and Quick access over anything else. Game Bar on screen is
        /// closed first; with Quick access in its place the press then goes on as if Game Bar had not been there
        /// (<paramref name="gameBarClosed"/>). Nothing opens on the lock screen or Windows' secure desktop.
        /// </summary>
        private void HandleMenuRequest(bool quickMenuOutside, bool keyboard = false, bool gameBarClosed = false)
        {
            if (!SettingsStore.Data.OnboardingCompleted || UpdatePageControl.IsShowing || _shuttingDown) return;
            // What the player is playing: the game, also while Quick access's window keeps the focus for it a moment
            // after closing (GameMenuSurface.CloseQuickMenu).
            var player = GameSession.PlayerForeground;
            if (MenusUnavailable(player, "menu button")) return;
            bool scarlettInFront = GameSession.IsForeground(_hwnd);
            if (scarlettInFront && ShellPageControl.TryOpenTourMenu()) return;
            bool menuOpen = ShellPageControl.GameMenuOpen, starting = ShellPageControl.GameStarting, inGameMenu = InGameMenuNow;
            // Game Bar on screen: with Quick access in its place it closes first; otherwise the press closes it (OpenQuickMenu),
            // so nothing is looked for under it.
            bool gameBarShowing = quickMenuOutside && !menuOpen && !scarlettInFront && !gameBarClosed && GameBarShowingNow();
            if (gameBarShowing && ControllerMap.QuickAccessReplacesGameBar)
            {
                DebugLogger.Log("[QuickMenu] menu button: Game Bar is on screen and Quick access replaces it: closing it first");
                CloseGameBarThen(() => HandleMenuRequest(quickMenuOutside, keyboard, gameBarClosed: true));
                return;
            }
            Game? game = null;
            IntPtr target = IntPtr.Zero;
            if (!menuOpen && !starting && inGameMenu && !scarlettInFront && !gameBarShowing)
            {
                var found = quickMenuOutside ? MenuFront.Find(player, _hwnd, walkIfNone: false) : new MenuFrontWindow(player, player, false);
                target = found.Window;
                if (target != IntPtr.Zero && target != _hwnd)
                {
                    game = PowerService.GameForForegroundProcess(DesktopControlsService.WindowProcessId(target));
                    if (game != null && found.Under)
                    {
                        DebugLogger.Log($"[GameMenu] menu button: {MenuFront.ProgramOf(found.Foreground) ?? "a window"} in front, {game.Name} under it");
                        LaunchMonitor.BringToFront(target);
                    }
                }
            }
            switch (ScarlettMenu.Decide(menuOpen, starting, inGameMenu, game != null, scarlettInFront, quickMenuOutside))
            {
                // Over Home the menu just closes; over a game the game resumes; the quick menu hands the game its focus back.
                case MenuRequestStep.CloseMenu: ShellPageControl.ResumeFromMenu(); break;
                case MenuRequestStep.OpenGameMenu: OpenGameMenu(game!, target, preferKeyboard: keyboard); break;
                case MenuRequestStep.OpenHomeMenu: ShellPageControl.OpenHomeMenu(); break;
                case MenuRequestStep.OpenQuickMenu: OpenQuickMenu("menu button", gameBarClosed: gameBarClosed); break;
                case MenuRequestStep.ReturnHome: ReturnLivingRoomHome(); break;
            }
        }

        private static string WidgetDetails() =>
            $"widget installed: {ArmouryCrateServices.WidgetInstalled switch { true => "yes", false => "no", _ => "unknown" }}, " +
            $"Game Bar slot: {ArmouryCrateServices.WidgetSlot}, Developer Mode: {ArmouryCrateServices.DeveloperMode}";

        /// <summary>Game Bar is on screen, by the widget's reports (WidgetPress.GameBarShowing).</summary>
        private bool GameBarShowingNow()
        {
            var lastReport = CommandCenterBridge.LastWidgetHeartbeat;
            return WidgetPress.GameBarShowing((DateTime.UtcNow - lastReport).TotalMilliseconds,
                reportedSinceOwnClose: lastReport > _gameBarClosedAt.AddMilliseconds(WidgetPress.CloseSettleMs));
        }

        private void OpenWidget()
        {
            // A theme preview with Scarlett in front holds Game Bar back, as the Game Bar shortcut is. Over a game it opens:
            // the widget's commands ask the gate themselves (CommandCenterBridge.Execute), and its menu button brings
            // Scarlett back, where the preview ends.
            if (ScarlettInFront && Surfaces.Themes.ThemePreview.Holds(Surfaces.Themes.PreviewGate.LeaveScarlett)) return;
            // Without Scarlett's widget the Game Bar link can only open Game Bar on whatever is in its device slot
            // (Armoury Crate's widget, reported on a ROG Ally with 0.2.0): Scarlett's own menu, on its System tab, instead.
            if (ArmouryCrateServices.WidgetInstalled == false)
            {
                DebugLogger.Log($"[AllyButtons] Command Center: Scarlett's widget isn't installed, opening Scarlett's menu ({WidgetDetails()})");
                App.ShowTabFromRedirect("system");
                return;
            }
            string foreground = ProcessName(GameSession.ForegroundProcessId);
            switch (WidgetPress.Decide(_widgetPressBusy, GameBarShowingNow()))
            {
                case WidgetPressStep.Ignore:
                    DebugLogger.Log("[AllyButtons] Command Center: still settling the last press");
                    return;
                case WidgetPressStep.CloseGameBar:
                    CloseGameBar();
                    return;
                default:
                    OpenGameBarForWidget(foreground);
                    return;
            }
        }

        /// <summary>Send Game Bar the link that moves it to Scarlett's widget. False (and Scarlett's menu) when it can't be sent.</summary>
        private bool SendWidgetLink()
        {
            var uri = ArmouryCrateServices.WidgetUri;
            DebugLogger.Log($"[AllyButtons] Command Center -> {uri}");
            // Opened through the shell (like Start-Process), which Game Bar accepts; Launcher.LaunchUriAsync didn't.
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); return true; }
            catch (Exception ex) { DebugLogger.Log($"[AllyButtons] widget launch failed: {ex.Message}"); App.ShowTabFromRedirect("system"); return false; }
        }

        // True from a press until it is settled (Game Bar up, or known not to be): presses meanwhile are ignored.
        private bool _widgetPressBusy;
        private DateTime _gameBarAskedAt;
        private DispatcherQueueTimer? _gameBarWait;

        /// <summary>
        /// Show Game Bar with Win+G, as the hold shortcut does, and get it onto Scarlett's widget with the link (see
        /// WidgetPress for why it takes both): at Scarlett's home the link also goes out just before Win+G, and
        /// everywhere it goes out once the widget reports that Game Bar is up.
        /// </summary>
        private async void OpenGameBarForWidget(string foreground)
        {
            _widgetPressBusy = true;
            _widgetPressCount++;
            bool home = GameSession.IsForeground(_hwnd);
            DebugLogger.Log($"[AllyButtons] Command Center -> Game Bar with Win+G{(home ? ", link first" : "")} (foreground: {foreground})");
            if (home)
            {
                if (!SendWidgetLink()) { _widgetPressBusy = false; return; }
                await Task.Delay(WidgetPress.LinkLeadMs);
                if (_shuttingDown) { _widgetPressBusy = false; return; }
            }
            try { CommandCenterBridge.RunAction(HoldShortcuts.GameBar); }
            catch (Exception ex) { DebugLogger.Log($"[AllyButtons] Win+G failed: {ex.Message}"); }
            _gameBarAskedAt = DateTime.UtcNow;
            if (_gameBarWait == null)
            {
                _gameBarWait = DispatcherQueue.CreateTimer();
                _gameBarWait.Interval = TimeSpan.FromMilliseconds(50);
                _gameBarWait.IsRepeating = true;
                _gameBarWait.Tick += (_, _) => CheckWidgetReported();
            }
            _gameBarWait.Stop();
            _gameBarWait.Start();
            WatchWidgetOpening();
        }

        private void CheckWidgetReported()
        {
            int waited = (int)(DateTime.UtcNow - _gameBarAskedAt).TotalMilliseconds;
            bool reported = CommandCenterBridge.LastWidgetHeartbeat >= _gameBarAskedAt;
            if (!_shuttingDown && !WidgetPress.WaitOver(reported, waited)) return;
            _gameBarWait?.Stop();
            _widgetPressBusy = false;
            if (_shuttingDown) return;
            DebugLogger.Log(reported
                ? $"[AllyButtons] Game Bar is up after {waited} ms, moving it to Scarlett's widget"
                : $"[AllyButtons] no word from Scarlett's widget after {waited} ms, sending the link anyway (foreground: {ProcessName(GameSession.ForegroundProcessId)})");
            SendWidgetLink();
        }

        private DateTime _gameBarClosedAt;
        private int _widgetPressCount;

        /// <summary>
        /// A press while Game Bar is up closes it: Win+G again. The widget's last report may be from just before Game
        /// Bar was closed some other way, in which case this Win+G opened it instead: look again shortly, and if the
        /// widget reports after all, send the link the opening still needs.
        /// </summary>
        private async void CloseGameBar()
        {
            DebugLogger.Log("[AllyButtons] Command Center: Game Bar is on screen, closing it with Win+G");
            _widgetWatch?.Stop();
            _widgetPressBusy = true;
            int press = ++_widgetPressCount;
            var closedAt = _gameBarClosedAt = DateTime.UtcNow;
            try { CommandCenterBridge.RunAction(HoldShortcuts.GameBar); }
            catch (Exception ex) { DebugLogger.Log($"[AllyButtons] Win+G failed: {ex.Message}"); }
            try { await Task.Delay(WidgetPress.CloseSettleMs); }
            finally { _widgetPressBusy = false; }
            await Task.Delay(WidgetPress.CloseCheckMs - WidgetPress.CloseSettleMs);
            if (_shuttingDown || press != _widgetPressCount) return;
            if (CommandCenterBridge.LastWidgetHeartbeat <= closedAt.AddMilliseconds(WidgetPress.CloseSettleMs)) return;
            DebugLogger.Log("[AllyButtons] Command Center: Game Bar had already been closed, so that opened it; moving it to Scarlett's widget");
            SendWidgetLink();
        }

        // How long a launched widget gets to come alive. Generous: a cold Game Bar start on the Xbox Ally X can take
        // several seconds, and Scarlett must not jump in front of a widget that is merely slow.
        private const int WidgetOpenTimeoutMs = 6000;
        private DispatcherQueueTimer? _widgetWatch;
        private DateTime _widgetLaunchedAt;

        /// <summary>
        /// Neither Win+G nor the Game Bar link gives a sign whether anything opened: on some Allys nothing does, on others
        /// Game Bar opens on ASUS's widget instead. Scarlett's widget touches widget-alive every second while Game Bar
        /// is up, so watch for a touch after the press and log how it went. If it never came and Game Bar isn't in front either,
        /// the press would have done nothing: bring Scarlett up with its menu instead. Another press restarts the watch.
        /// </summary>
        private void WatchWidgetOpening()
        {
            _widgetLaunchedAt = DateTime.UtcNow;
            if (_widgetWatch == null)
            {
                _widgetWatch = DispatcherQueue.CreateTimer();
                _widgetWatch.Interval = TimeSpan.FromMilliseconds(500);
                _widgetWatch.IsRepeating = true;
                _widgetWatch.Tick += (_, _) => CheckWidgetOpened();
            }
            _widgetWatch.Stop();
            _widgetWatch.Start();
        }

        private void CheckWidgetOpened()
        {
            int elapsed = (int)(DateTime.UtcNow - _widgetLaunchedAt).TotalMilliseconds;
            bool opened = CommandCenterBridge.LastWidgetHeartbeat >= _widgetLaunchedAt;
            if (!opened && elapsed < WidgetOpenTimeoutMs && !_shuttingDown) return;
            _widgetWatch?.Stop();
            string details = WidgetDetails();
            if (opened)
            {
                DebugLogger.Log($"[AllyButtons] Scarlett's widget reported {elapsed} ms after the press ({details})");
                return;
            }
            if (_shuttingDown) return;
            int pid = GameSession.ForegroundProcessId;
            string foreground = ProcessName(pid);
            DebugLogger.Log($"[AllyButtons] Scarlett's widget did not report within {WidgetOpenTimeoutMs / 1000} s (foreground: {foreground}, {details})");
            // The player is looking at Game Bar (ASUS's widget, or Game Bar without one): leave it to them. A game
            // started meanwhile keeps the screen too.
            if (WidgetPress.IsGameBar(foreground) || PowerService.GameForForegroundProcess(pid) != null) return;
            App.ShowTabFromRedirect("system");
        }

        private static string ProcessName(int pid)
        {
            if (pid == 0) return "(none)";
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return process.ProcessName;
            }
            catch { return $"(pid {pid})"; }
        }

        private async void OpenGameMenu(Game game, IntPtr hwnd, bool preferKeyboard)
        {
            // A theme preview opens no menu over a game: nothing is paused, copied or moved (docs/theme-packages.md, section 4).
            // Scarlett comes to the front instead, where the preview ends, so the button is never a dead end.
            if (_menuOpening || BackToScarlettFromPreview()) return;
            _menuOpening = true;
            bool paused = false;
            bool allowFreeze = false;
            bool opened = false;
            try
            {
                long pressedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                // The performance overlay steps aside first: the menu hides it anyway, and in Scarlett's window it would
                // be in the copy of the game that goes behind the menu.
                bool overlay = OverlayService.Showing;
                if (overlay) OverlayService.HideForMenu(true);
                bool pause = SettingsStore.Data.InGameMenuPause;
                MenuBackdrop? backdrop;
                MenuPresentation presentation;
                (paused, allowFreeze, backdrop, presentation) = await Task.Run<(bool, bool, MenuBackdrop?, MenuPresentation)>(() =>
                {
                    if (!GameSession.IsForeground(hwnd)) return (false, false, null, MenuPresentation.InScarlett);
                    bool freeze = pause && QuickResume.Blocker(game) == null;
                    var shown = ScarlettMenu.Presentation(freeze, GameSession.ExclusiveFullScreen(), preferKeyboard);
                    // Over the game, in a window of its own, the game itself shows through the menu: nothing is copied.
                    // Scarlett's window covers the game, so the copy that goes behind the menu there is taken now, before
                    // anything else is on screen (the game's pause screen after Escape).
                    MenuBackdrop? copy = null;
                    if (shown == MenuPresentation.InScarlett)
                    {
                        if (overlay) System.Threading.Thread.Sleep(50); // the overlay's thread hides it, then a frame is drawn without it
                        copy = MenuBackdrop.Capture(hwnd);
                    }
                    if (!pause || freeze) return (false, freeze, copy, shown);
                    // A game played with desktop controls (a browser) has no pause: Esc would leave full screen.
                    if (DesktopControlsService.OnInGame(game.Key)) return (false, false, copy, shown);
                    GameSession.TapKey(GameSession.VkEscape);
                    return (true, false, copy, shown);
                });
                if (!GameSession.IsForeground(hwnd)) return;
                ShellPageControl.OpenGameMenu(game, hwnd, paused, allowFreeze, presentation, backdrop, pressedAt);
                opened = true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[GameMenu] open failed: {ex}");
                if (paused && GameSession.IsForeground(hwnd)) await Task.Run(() => GameSession.TapKey(GameSession.VkEscape));
            }
            finally
            {
                _menuOpening = false;
                if (!opened && !ShellPageControl.GameMenuOpen) OverlayService.HideForMenu(false); // stepped aside for nothing
            }
        }
    }
}
