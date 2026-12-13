using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett
{
    public partial class App : Application
    {
        private static MainWindow? _window;
        private static DispatcherQueue? _ui;
        private readonly bool _openedFromLink;

        /// <param name="openedFromLink">Opened through a scarlett:// link: show Scarlett where it is instead of switching to Xbox mode.</param>
        public App(bool openedFromLink = false)
        {
            _openedFromLink = openedFromLink;
            InitializeComponent();

            // Log crashes, and keep running when the error is recoverable.
            UnhandledException += (_, e) => { DebugLogger.Log($"[CRASH] {e.Exception}"); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => DebugLogger.Log($"[CRASH/domain] {e.ExceptionObject}");
            TaskScheduler.UnobservedTaskException += (_, e) => { DebugLogger.Log($"[CRASH/task] {e.Exception}"); e.SetObserved(); };
            // An error thrown inside a dispatcher callback or an async void method ends the app without reaching the
            // handlers above and leaves nothing in the log. Note that kind (invalid-operation errors) where it is thrown,
            // with the call stack, so the log names the place even when the app goes down right after.
            AppDomain.CurrentDomain.FirstChanceException += (_, e) => NoteFirstChance(e.Exception);
        }

        [ThreadStatic] private static bool _noting;
        private static int _noted;
        private static readonly System.Collections.Generic.Dictionary<string, int> _notedMessages = new();

        private static void NoteFirstChance(Exception ex)
        {
            if (_noting || ex is not InvalidOperationException || ex is ObjectDisposedException) return;
            // GPU counters for a process that just exited throw several times a second and are handled where they're read.
            // (Told by the message: at this point the exception has no Source yet.)
            if (ex.Message.Contains("does not exist in the specified Category", StringComparison.Ordinal)) return;
            _noting = true;
            try
            {
                // The same error twice is enough; rethrows up an async chain would otherwise use up the allowance.
                lock (_notedMessages)
                {
                    _notedMessages.TryGetValue(ex.Message, out int seen);
                    if (seen >= 2 || (seen == 0 && _notedMessages.Count >= 200)) return;
                    _notedMessages[ex.Message] = seen + 1;
                }
                if (System.Threading.Interlocked.Increment(ref _noted) > 40) return; // enough to find it, never a flood
                DebugLogger.Log($"[FirstChance] {ex.GetType().Name}: {ex.Message}\n{new System.Diagnostics.StackTrace(1, false)}");
            }
            catch { }
            finally { _noting = false; }
        }

        /// <summary>The launcher window's handle (for keeping it on top while a game starts).</summary>
        public static IntPtr MainHwnd { get; set; }

        /// <summary>Tab to open at startup (from Game Bar's Home / Library buttons).</summary>
        public static string? StartTab { get; set; }

        /// <summary>Set while the game loading screen is up: taking the foreground must not drop always-on-top.</summary>
        public static bool KeepOnTop { get; set; }

        /// <summary>This run skipped Xbox mode for development (dev-skip-fse, or a dev preview started on the desktop).</summary>
        internal static bool SkippedXboxMode { get; private set; }

        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            // The theme this start draws, decided once (Extensions.ActiveTheme): safe mode's Scarlett Default, a Debug
            // build's development theme, or the one selected in the theme store. Then its token values (nothing happens
            // for Scarlett Default), so the resources below and every window are built with them.
            Extensions.ActiveTheme.Begin();
            Layout.Rendering.PackageTokens.ApplyAtStart(Extensions.ActiveTheme.Loaded);
            // Before any window is built: pages look these keys up while they load. (Here and not in the
            // constructor, where WinUI refuses to hand out the application's resources.)
            Theming.TokenResources.Install(Resources);
            Theming.Appearance.Start();
            PowerService.RestoreDesktopPreviewPlan();
            XboxMode.Watch();
            bool inXboxMode = XboxMode.IsOn;
            DebugLogger.Log($"[App] launched: xboxMode={inXboxMode} link={_openedFromLink}");
            GpuPriority.Raise();
            UpdateCheck.CleanUpInstallers();

            bool devSkip = !inXboxMode && !_openedFromLink && (DevLoopSkipsXboxMode() || DevPreview.Active);
            SkippedXboxMode = devSkip;
            if (!SettingsStore.Data.OnboardingCompleted)
            {
                // First run, usually opened from Scarlett Setup: come to the front, then let setup close.
                var first = CreateWindow();
                first.ShowShell();
                TakeForeground(first);
                SignalSetupShown();
                return;
            }

            // Started from the desktop: Scarlett lives in Xbox mode, so switch to it and let Windows relaunch us there.
            bool livingRoom = DeviceProfile.IsLivingRoom;
            if (!inXboxMode && !_openedFromLink && !devSkip && !livingRoom)
            {
                var problem = XboxMode.Problem();
                if (problem != XboxModeProblem.None)
                {
                    var setup = CreateWindow();
                    setup.ShowSetup(problem);
                    TakeForeground(setup);
                    SignalSetupShown();
                    return;
                }

                await XboxMode.MakeSureGameBarIsRunningAsync();
                XboxMode.CloseFocusStealers();
                SignalSetupShown(); // Windows' Xbox mode prompt comes up next
                XboxMode.Enter(); // blocks until the user answers Windows' prompt; either way this instance is done
                ExitApp();
                return;
            }

            var window = CreateWindow();
            window.ShowShell();
            if (_openedFromLink || livingRoom) TakeForeground(window);
            SignalSetupShown();
        }

        /// <summary>
        /// Scarlett Setup waits on this event after "Open Scarlett" so it stays on screen until our window is up;
        /// closing earlier dropped the user into whatever was behind setup (the Xbox app, in Xbox mode).
        /// </summary>
        private static void SignalSetupShown()
        {
            try
            {
                if (System.Threading.EventWaitHandle.TryOpenExisting(@"Local\Scarlett.Shown", out var shown))
                    using (shown) shown.Set();
            }
            catch (Exception ex) { DebugLogger.Log($"[App] setup signal failed: {ex.Message}"); }
        }

        private static MainWindow CreateWindow()
        {
            ElementSoundPlayer.State = SettingsStore.Data.Sounds ? ElementSoundPlayerState.On : ElementSoundPlayerState.Off;
            _window = new MainWindow();
            _ui = _window.DispatcherQueue;
            _window.Activate();
            return _window;
        }

        /// <summary>
        /// scripts/ally.sh writes LocalState\dev-skip-fse just before a test launch so the app opens on the
        /// desktop instead of asking to enter Xbox mode. The flag is single-use and expires after a minute.
        /// </summary>
        private static bool DevLoopSkipsXboxMode()
        {
            try
            {
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-skip-fse");
                if (!File.Exists(flag)) return false;
                bool recent = DateTime.UtcNow - File.GetLastWriteTimeUtc(flag) < TimeSpan.FromMinutes(1);
                File.Delete(flag);
                return recent;
            }
            catch { return false; }
        }

        /// <summary>A scarlett:// link while running: show the launcher and come to the front (in desktop mode, Back to Scarlett first).</summary>
        public static void ShowFromLink() => OnUi(w =>
        {
            switch (DesktopMode.ForRedirect(null))
            {
                case DesktopRedirect.Return: _ = DesktopMode.ReturnAsync(null); break;
                case DesktopRedirect.Ignore: break;
                default: w.ShowShell(); TakeForeground(w); break;
            }
        });

        /// <summary>
        /// A second launch asked for safe mode while Scarlett runs: Scarlett restarts itself in safe mode, or, already in
        /// it, comes to the front with safe mode's page.
        /// </summary>
        public static void RestartInSafeModeFromRedirect() => OnUi(w =>
        {
            if (!Extensions.ActiveTheme.SafeMode) { Extensions.ActiveTheme.RestartInSafeMode(); return; }
            w.ShowShell();
            TakeForeground(w);
            w.ShowSafeModePage();
        });

        /// <summary>
        /// A <c>.scarlett-theme</c> opened from File Explorer while Scarlett runs: show the launcher where it is (as a
        /// scarlett:// link does) and hand the file to the Themes page (Extensions.ActiveTheme.ImportRequested).
        /// </summary>
        public static void OpenThemeFileFromRedirect(string path)
        {
            ShowFromLink();
            OnUi(_ => Extensions.ActiveTheme.OfferImport(path));
        }

        /// <summary>
        /// Game Bar Home / Library (or Windows relaunching the home app) while running: show that tab. In desktop mode,
        /// Back to Scarlett first (DesktopMode.ForRedirect).
        /// </summary>
        public static void ShowTabFromRedirect(string tab)
        {
            DebugLogger.Log($"[App] show tab {tab}");
            OnUi(w =>
            {
                switch (DesktopMode.ForRedirect(tab))
                {
                    case DesktopRedirect.Return: _ = DesktopMode.ReturnAsync(tab); break;
                    case DesktopRedirect.Ignore: break;
                    case DesktopRedirect.FrontOnly: TakeForeground(w); break;
                    default: w.Reactivate(tab); TakeForeground(w); break;
                }
            });
        }

        /// <summary>The display layout changed under Scarlett (download mode's panel switch): fit the window to its display again.</summary>
        public static void RefitMainWindow() => OnUi(w => w.RefitToDisplay());

        /// <summary>Something that can take a window out of full screen happened (screen on, wake): check Scarlett's window soon. Any thread.</summary>
        public static void CheckMainWindowFullScreen(string why) => OnUi(w => w.CheckFullScreenSoon(why));

        public static void ForceForeground()
        {
            if (_window != null) TakeForeground(_window);
        }

        /// <summary>
        /// In desktop mode Scarlett's window stays hidden: nothing but Back to Scarlett brings it up (DesktopMode). Taking
        /// the foreground for it is refused then (a game launched earlier closing, the loading screen's recoveries).
        /// </summary>
        private static bool KeepHidden(IntPtr hwnd)
        {
            if (hwnd != MainHwnd || !DesktopMode.Active) return false;
            var callers = new System.Diagnostics.StackTrace(2, false).GetFrames().Take(3).Select(f => f.GetMethod()?.Name);
            DebugLogger.Log($"[DesktopMode] not bringing Scarlett's window to the front: in desktop mode (from {string.Join(" ← ", callers)})");
            return true;
        }

        public static void ExitApp()
        {
            DebugLogger.Log("[App] exit");
            // Also when there is no window yet (the switch to Xbox mode from the desktop): a clean exit either way.
            SafeStart.EndRun("Scarlett closed");
            try { _window?.ShutDown(); } catch { }
            XboxMode.StopWatching();
            Environment.Exit(0);
        }

        /// <summary>Close Scarlett and start it again, e.g. to show a newly picked language.</summary>
        public static void RestartApp() => RestartApp("");

        /// <summary>
        /// Close Scarlett and start it again with <paramref name="arguments"/> on its command line (Extensions.StartArguments:
        /// "--safe-mode" starts it in safe mode; empty is a normal start).
        /// </summary>
        public static void RestartApp(string arguments)
        {
            DebugLogger.Log($"[App] restart{(arguments.Length > 0 ? " with " + arguments : "")}");
            // Before Windows starts the new instance, which reads the marker: a restart Scarlett asked for (a language, a
            // theme rebuild, safe mode) is a clean exit.
            SafeStart.EndRun(arguments.Length > 0 ? "restarting with " + arguments : "restarting");
            try { _window?.ShutDown(); } catch { }
            XboxMode.StopWatching();
            // Only returns if Windows couldn't restart Scarlett; quit then, as switching to desktop does.
            var failure = Microsoft.Windows.AppLifecycle.AppInstance.Restart(arguments);
            DebugLogger.Log($"[App] restart failed: {failure}");
            Environment.Exit(0);
        }

        private static void OnUi(Action<MainWindow> action) =>
            _ui?.TryEnqueue(() => { if (_window != null) action(_window); });

        // ── Taking the foreground ─────────────────────────────────────────────
        // Windows only lets the process that received the last input take the foreground. Sending a
        // harmless Alt tap first satisfies that rule; if it still fails, briefly raising the window to the
        // topmost band puts it above everything else.

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        private static readonly IntPtr Topmost = new(-1), NotTopmost = new(-2);
        private const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10, Show = 0x40;
        private const byte VkAlt = 0x12;
        private const uint KeyUp = 0x2;

        private static void TakeForeground(Window window)
        {
            try
            {
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                if (hwnd == IntPtr.Zero) return;
                TakeForeground(hwnd, KeepOnTop);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[App] taking the foreground failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Bring one of Scarlett's windows to the foreground (the main window, or the in-game menu's window over a game). A
        /// window that stays topmost (<paramref name="keepOnTop"/>) is left in the topmost band after the fallback. True
        /// when it is the foreground window afterwards, as far as Windows says straight away.
        /// </summary>
        internal static bool TakeForeground(IntPtr hwnd, bool keepOnTop)
        {
            try
            {
                if (hwnd == IntPtr.Zero || KeepHidden(hwnd)) return false;
                if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, 5 /* SW_SHOW */);
                if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);

                keybd_event(VkAlt, 0, 0, UIntPtr.Zero);
                keybd_event(VkAlt, 0, KeyUp, UIntPtr.Zero);
                if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return true;

                SetWindowPos(hwnd, Topmost, 0, 0, 0, 0, NoMove | NoSize | Show);
                if (!keepOnTop) SetWindowPos(hwnd, NotTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                bool front = GetForegroundWindow() == hwnd;
                DebugLogger.Log($"[App] foreground after fallback: {front}");
                return front;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[App] taking the foreground failed: {ex.Message}");
                return false;
            }
        }
    }
}
