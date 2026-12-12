using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Windows.UI.ViewManagement;

namespace Scarlett.Services
{
    /// <summary>
    /// The touch keyboard. In a desktop app InputPane has to be fetched for Scarlett's window (GetForCurrentView has no
    /// view to use); if that's refused, the keyboard's own toggle opens it.
    ///
    /// InputPane.TryShow follows Windows' own rule for when the touch keyboard may appear, and it can say yes without
    /// showing anything: docked to a TV with an external controller the keyboard stayed closed although TryShow
    /// succeeded. So, docked, Show looks again a moment later and opens the keyboard with its toggle (as the taskbar's
    /// keyboard button does, which ignores that rule) when it still isn't there. A keyboard Scarlett opened that way is
    /// closed the same way if InputPane.TryHide leaves it up.
    ///
    /// The toggle closes a keyboard that is up, so that second look is risky wherever it can miss one. On the ROG Xbox
    /// Ally X's own screen the keyboard came up and closed again a moment later, which is what the toggle would do to a
    /// keyboard the look missed. There TryShow's yes is trusted as it was before, and docked the look also counts the
    /// input pane saying the keyboard showed or covers part of the window.
    ///
    /// Windows closes the touch keyboard when a key of a hardware keyboard is let go (seen in a Windows 11 VM,
    /// 2026-12-11: a real F13 press and release closed it, keys sent with SendInput did not, and the key going down alone
    /// did not within a second). A back paddle that types its stand-in key (F13 / F14, see GameControllerMapping) is such
    /// a keyboard, so a shortcut pressed with a paddle held opened the keyboard and letting the paddle go closed it again.
    /// <see cref="ToggleOnceKeysAreUp"/> is the toggle for shortcuts: it opens the keyboard only after those keys are up.
    /// </summary>
    internal static class OnScreenKeyboard
    {
        /// <summary>How long Windows gets to bring the keyboard up (or take it down) before Scarlett looks.</summary>
        private const int CheckAfterMs = 400;

        /// <summary>Bumped by every Show and Hide, so a late look acts only for the latest request.</summary>
        private static int _request;
        /// <summary>The keyboard showing now was opened with the toggle, not by InputPane.</summary>
        private static bool _toggledOpen;

        private static InputPane? _pane;
        private static IntPtr _paneWindow;
        /// <summary>The request during which the input pane last said the keyboard was coming up.</summary>
        private static int _paneShowedFor = -1;

        /// <summary>Scarlett's window's input pane, fetched once per window so its Showing event is heard.</summary>
        private static InputPane? Pane()
        {
            if (App.MainHwnd == IntPtr.Zero) return null;
            if (_pane != null && _paneWindow == App.MainHwnd) return _pane;
            try
            {
                var pane = InputPaneInterop.GetForWindow(App.MainHwnd);
                pane.Showing += (_, _) => _paneShowedFor = _request;
                (_pane, _paneWindow) = (pane, App.MainHwnd);
                return pane;
            }
            catch (Exception ex) { DebugLogger.Log($"[Keyboard] no input pane: {ex.Message}"); return null; }
        }

        public static void Show()
        {
            int request = ++_request;
            var pane = Pane();
            bool asked = false;
            try { asked = pane != null && (pane.Visible || pane.TryShow()); }
            catch (Exception ex) { DebugLogger.Log($"[Keyboard] show failed: {ex.Message}"); }
            if (!asked)
            {
                OpenWithToggle(pane, request, "Windows refused to show it");
                return;
            }
            // Windows agreeing and showing nothing was only seen docked; on the device's own screen it shows the keyboard.
            if (BuiltInDisplay.Contains(App.MainHwnd)) return;
            Later(() =>
            {
                if (request != _request || Showing(pane, request, out string how)) return;
                OpenWithToggle(pane, request, $"Windows agreed to show it but it isn't there ({how})");
            });
        }

        public static void Hide()
        {
            int request = ++_request;
            bool toggledOpen = _toggledOpen;
            _toggledOpen = false;
            var pane = Pane();
            try { pane?.TryHide(); }
            catch (Exception ex) { DebugLogger.Log($"[Keyboard] hide failed: {ex.Message}"); }
            if (!toggledOpen) return;
            Later(() =>
            {
                if (request != _request || !Showing(pane, request, out string how)) return;
                DebugLogger.Log($"[Keyboard] still up after hiding it ({how}); closing it with its toggle");
                Toggle();
            });
        }

        /// <summary>Opens the keyboard if it's closed, closes it if it's open (Command Center's keyboard button).</summary>
        public static void Toggle()
        {
            _toggledOpen = false;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("4ce576fa-83dc-4F88-951c-9d0782b4e376"));
                if (type != null && Activator.CreateInstance(type) is ITipInvocation tip) { tip.Toggle(GetDesktopWindow()); return; }
            }
            catch { }
            try { Process.Start(new ProcessStartInfo(@"C:\Program Files\Common Files\microsoft shared\ink\TabTip.exe") { UseShellExecute = true }); }
            catch (Exception ex) { DebugLogger.Log($"[Keyboard] toggle failed: {ex.Message}"); }
        }

        /// <summary>How often a waiting shortcut looks whether the keys are up, and how long it waits for them at most.</summary>
        private const int KeysUpPollMs = 30, KeysUpWaitMs = 10_000;
        /// <summary>
        /// How long after the last key came up the keyboard is opened: Windows closes it on that key coming up, and has to
        /// have seen that first.
        /// </summary>
        private const int KeysUpSettleMs = 150;

        /// <summary>Bumped by every <see cref="ToggleOnceKeysAreUp"/>; a wait that is no longer the latest stops.</summary>
        private static int _shortcut;
        private static bool _shortcutWaiting;

        /// <summary>
        /// The toggle for a button shortcut (a device button, a secondary function, a Desktop map button). A keyboard
        /// that is up closes at once. One that isn't opens once <paramref name="keysHeld"/> says no more (the back
        /// paddles' stand-in keys are up) and a moment has passed: Windows closes the touch keyboard when a hardware key
        /// is let go, so opening it under a held paddle loses it again the moment the paddle is released. The shortcut
        /// pressed again while the first press still waits takes that press back. Gives up when the keys stay down for
        /// <see cref="KeysUpWaitMs"/>. UI thread.
        /// </summary>
        public static void ToggleOnceKeysAreUp(Func<bool> keysHeld)
        {
            int shortcut = ++_shortcut;
            if (_shortcutWaiting)
            {
                // Pressed twice under the same held paddle: open, then close again. Nothing is left to do.
                _shortcutWaiting = false;
                DebugLogger.Log("[Keyboard] shortcut pressed again while waiting for the paddle: not opened");
                return;
            }
            bool showing = WindowShowing(out string how);
            if (showing || !keysHeld())
            {
                DebugLogger.Log($"[Keyboard] shortcut: {(showing ? "closing" : "opening")} ({how})");
                Toggle();
                return;
            }
            var queue = DispatcherQueue.GetForCurrentThread();
            if (queue == null) { Toggle(); return; }
            DebugLogger.Log($"[Keyboard] shortcut with a paddle held: opening once it is let go ({how})");
            _shortcutWaiting = true;
            long started = Environment.TickCount64;
            long? upSince = null;
            var timer = queue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(KeysUpPollMs);
            timer.Tick += (t, _) =>
            {
                if (shortcut != _shortcut) { t.Stop(); return; }
                long now = Environment.TickCount64;
                bool held;
                try { held = keysHeld(); }
                catch { held = false; }
                if (held)
                {
                    upSince = null;
                    if (now - started < KeysUpWaitMs) return;
                    t.Stop();
                    _shortcutWaiting = false;
                    DebugLogger.Log("[Keyboard] the paddle stayed held: not opened");
                    return;
                }
                upSince ??= now;
                if (now - upSince < KeysUpSettleMs) return;
                t.Stop();
                _shortcutWaiting = false;
                // Something else may have opened it meanwhile: the toggle would close that.
                if (WindowShowing(out string then)) { DebugLogger.Log($"[Keyboard] already up after the paddle was let go ({then})"); return; }
                DebugLogger.Log("[Keyboard] paddle let go: opening");
                Toggle();
            };
            timer.Start();
        }

        /// <summary>The toggle closes an open keyboard, so it's used only once Scarlett is sure the keyboard isn't up.</summary>
        private static void OpenWithToggle(InputPane? pane, int request, string why)
        {
            if (Showing(pane, request, out _)) return;
            DebugLogger.Log($"[Keyboard] {why}; opening it with its toggle");
            Toggle();
            _toggledOpen = true;
        }

        /// <summary>Whether anything says the keyboard is up: the input pane (now, or by its Showing event since the request) or its window.</summary>
        private static bool Showing(InputPane? pane, int request, out string how)
        {
            bool visible = false, covering = false;
            try
            {
                visible = pane?.Visible == true;
                covering = pane is { OccludedRect: { Width: > 0, Height: > 0 } };
            }
            catch { }
            bool showed = _paneShowedFor == request;
            bool window = WindowShowing(out how);
            how = $"input pane visible {visible}, covering {covering}, showed {showed}, {how}";
            return visible || covering || showed || window;
        }

        /// <summary>Runs on the UI thread a moment from now; Show and Hide are called from it.</summary>
        private static void Later(Action action)
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            if (queue == null) return;
            var timer = queue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(CheckAfterMs);
            timer.IsRepeating = false;
            timer.Tick += (t, _) =>
            {
                t.Stop();
                try { action(); }
                catch (Exception ex) { DebugLogger.Log($"[Keyboard] check failed: {ex.Message}"); }
            };
            timer.Start();
        }

        /// <summary>
        /// Whether the Windows touch keyboard is showing, from any thread and without Scarlett's own window (InputPane
        /// answers only for the window it was fetched for). Asked first of Windows' framework input pane, which gives the
        /// rectangle the keyboard covers, empty while it is hidden: in a Windows 11 VM (2026-12-11) that was right from a
        /// program not in front, on its main thread and on a worker thread alike, where the window look below found
        /// nothing (the keyboard's window is titled "Windows Input Experience" there and reads as cloaked shown or not).
        /// Then the keyboard's host window, as before, for where the input pane can't be had: on Windows 11 the keyboard
        /// lives in TextInputHost's CoreWindow ("Microsoft Text Input Application"), which stays visible and is cloaked
        /// while the keyboard is hidden; on Windows 10 TabTip's "IPTip_Main_Window" is visible and not disabled while it
        /// shows. Callers log what it reports.
        /// </summary>
        public static bool WindowShowing(out string how)
        {
            string pane = PaneLocation(out bool covering);
            if (covering) { how = pane; return true; }
            try
            {
                var host = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Windows.UI.Core.CoreWindow", "Microsoft Text Input Application");
                if (host != IntPtr.Zero)
                {
                    bool cloaked = DwmGetWindowAttribute(host, 14 /*DWMWA_CLOAKED*/, out int value, sizeof(int)) == 0 && value != 0;
                    bool sized = GetWindowRect(host, out var r) && r.Bottom - r.Top > 0 && r.Right - r.Left > 0;
                    how = $"{pane}, TextInputHost window: visible {IsWindowVisible(host)}, cloaked {cloaked}";
                    return IsWindowVisible(host) && !cloaked && sized;
                }
                var tip = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "IPTip_Main_Window", null);
                if (tip != IntPtr.Zero)
                {
                    bool disabled = (GetWindowLong(tip, -16 /*GWL_STYLE*/) & 0x08000000 /*WS_DISABLED*/) != 0;
                    how = $"{pane}, TabTip window: visible {IsWindowVisible(tip)}, disabled {disabled}";
                    return IsWindowVisible(tip) && !disabled;
                }
                how = $"{pane}, no keyboard window";
                return false;
            }
            catch (Exception ex)
            {
                how = $"{pane}, window can't be read: {ex.Message}";
                return false;
            }
        }

        /// <summary>Each thread that asks has its own framework input pane (a COM object; false once it couldn't be made).</summary>
        [ThreadStatic] private static IFrameworkInputPane? _frameworkPane;
        [ThreadStatic] private static bool _frameworkPaneFailed;

        /// <summary>The rectangle the touch keyboard covers, by Windows' framework input pane: covering when it isn't empty.</summary>
        private static string PaneLocation(out bool covering)
        {
            covering = false;
            if (_frameworkPaneFailed) return "input pane unavailable";
            try
            {
                if (_frameworkPane == null)
                {
                    var type = Type.GetTypeFromCLSID(new Guid("D5120AA3-46BA-44C5-822D-CA8092C1FC72"));
                    _frameworkPane = type == null ? null : Activator.CreateInstance(type) as IFrameworkInputPane;
                    if (_frameworkPane == null) { _frameworkPaneFailed = true; return "input pane unavailable"; }
                }
                int hr = _frameworkPane.Location(out var r);
                if (hr != 0) return $"input pane location failed 0x{hr:X8}";
                covering = r.Right > r.Left && r.Bottom > r.Top;
                return covering ? $"input pane covers {r.Left},{r.Top} to {r.Right},{r.Bottom}" : "input pane covers nothing";
            }
            catch (Exception ex)
            {
                _frameworkPaneFailed = true;
                _frameworkPane = null;
                return "input pane unavailable: " + ex.Message;
            }
        }

        [ComImport, Guid("37c994e7-432b-4834-a2f7-dce1f13b834b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITipInvocation { void Toggle(IntPtr hwnd); }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        /// <summary>Windows' framework input pane (CLSID_FrameworkInputPane); only <see cref="Location"/> is used.</summary>
        [ComImport, Guid("5752238B-24F0-495A-82F1-2FD593056796"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFrameworkInputPane
        {
            [PreserveSig] int Advise(IntPtr window, IntPtr handler, out int cookie);
            [PreserveSig] int AdviseWithHWND(IntPtr hwnd, IntPtr handler, out int cookie);
            [PreserveSig] int Unadvise(int cookie);
            [PreserveSig] int Location(out Rect rect);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    }
}
