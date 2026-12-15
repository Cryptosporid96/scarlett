using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace Scarlett.Controls
{
    /// <summary>
    /// A native popup with WinUI content. Normally it never activates and the game stays in the foreground; the in-game
    /// menu over a game that keeps running and the quick menu's sidebar are the activating kind, which takes the focus
    /// while it is open (see the constructor).
    /// </summary>
    internal sealed class GameSurfaceWindow : IDisposable
    {
        private const string ClassName = "ScarlettGameSurface";
        private const uint Popup = 0x80000000;
        private const uint Topmost = 0x00000008, ToolWindow = 0x00000080, NoRedirectionBitmap = 0x00200000, NoActivate = 0x08000000;
        private const uint Layered = 0x00080000, Transparent = 0x00000020;
        private const uint ShowWindowFlag = 0x0040, NoActivateFlag = 0x0010;
        private static readonly IntPtr TopmostWindow = new(-1), NotTopmostWindow = new(-2);
        private static readonly WindowProc Procedure = OnWindowMessage;
        private static bool _registered;
        // The activating windows by handle, for the shared window procedure. The UI thread only.
        private static readonly System.Collections.Generic.Dictionary<IntPtr, GameSurfaceWindow> Activating = new();

        private readonly DesktopWindowXamlSource _source;
        // The overlay is drawn at the same interface size as the launcher, for the display the game is on.
        private readonly Microsoft.UI.Xaml.Controls.Border _frame = new();
        private readonly InterfaceScaleHost _host = new();
        private readonly IntPtr _hwnd;

        /// <param name="clickThrough">
        /// Clicks and touches pass through to the window below (the game): for something that is only looked at, like the
        /// achievement pop-up. A layered, transparent window, drawn fully opaque.
        /// </param>
        /// <param name="activating">
        /// The window can be the foreground window (the in-game menu over a game that keeps running, the quick menu): a game keeps reading
        /// the controller while its own window is in front, so this one takes the focus as Game Bar does. A click or touch
        /// on it activates it too, and <see cref="Deactivated"/> says when something else took the focus.
        /// </param>
        public GameSurfaceWindow(bool clickThrough = false, bool activating = false)
        {
            var instance = GetModuleHandle(null);
            if (!_registered)
            {
                var windowClass = new WindowClass
                {
                    Procedure = Procedure,
                    Instance = instance,
                    Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)), // IDC_ARROW
                    Name = ClassName,
                };
                if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
                _registered = true;
            }

            _hwnd = CreateWindowEx((activating ? 0 : NoActivate) | NoRedirectionBitmap | ToolWindow | Topmost | (clickThrough ? Layered | Transparent : 0), ClassName,
                activating ? "Scarlett menu" : "Scarlett game overlay", Popup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new Win32Exception();
            if (activating)
            {
                Activating[_hwnd] = this;
                ScarlettScreens.Add(_hwnd); // one of Scarlett's screens when in front, not a dialog
            }
            try
            {
                // A layered window shows nothing until it is given an opacity.
                if (clickThrough && !SetLayeredWindowAttributes(_hwnd, 0, 255, 0x2 /* LWA_ALPHA */)) throw new Win32Exception();
                int disableTransitions = 1;
                DwmSetWindowAttribute(_hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref disableTransitions, sizeof(int));
                _source = new DesktopWindowXamlSource();
                _source.Initialize(Win32Interop.GetWindowIdFromWindow(_hwnd));
                _host.Children.Add(_frame);
                _source.Content = _host;
                PointerHider.Watch(_host);
            }
            catch
            {
                Activating.Remove(_hwnd);
                ScarlettScreens.Remove(_hwnd);
                DestroyWindow(_hwnd);
                throw;
            }
        }

        /// <summary>
        /// An activating window lost the focus (WM_ACTIVATE, inactive): to another window, or because it was hidden.
        /// Raised on the UI thread inside the window's message; whoever listens should do their work after it returns.
        /// </summary>
        public event Action? Deactivated;

        /// <summary>
        /// The display's mode or scaling changed (WM_DISPLAYCHANGE, WM_DPICHANGED; a game switching resolution, or the
        /// screen coming back after sleep). A surface covering a display is sized for the mode it was shown in, so
        /// whoever shows one fits it again. Raised on the thread that made the windows (the UI thread), once per surface.
        /// </summary>
        public static event Action? DisplayChanged;

        /// <summary>Where <see cref="ShowOver"/> (or <see cref="ShowSidebar"/>, <see cref="ShowPopup"/>) last put the window, in physical pixels.</summary>
        public RectInt32 Bounds { get; private set; }

        /// <summary>
        /// An activating window on its way out: still on screen for a moment while what it shows leaves, but no longer a
        /// window to use. A click or touch does not activate it, and losing the focus raises no <see cref="Deactivated"/>
        /// (whoever closed it has nothing left to close). <see cref="Hide"/> ends it; setting it false takes the window
        /// back into use.
        /// </summary>
        public bool Leaving { get; set; }

        public UIElement? Content { get => _frame.Child; set => _frame.Child = value; }
        public IntPtr Handle => _hwnd;
        public bool IsOnScreen => !LaunchMonitor.IsCloaked(_hwnd) && LaunchMonitor.IsAlive(_hwnd);

        /// <summary>
        /// Where the window, the island inside it and its content really are, for the log: a sleep screen that leaves part
        /// of the display uncovered (seen on a Legion Go 2) shows here which of them is short.
        /// </summary>
        public string Describe()
        {
            try
            {
                GetWindowRect(_hwnd, out var window);
                GetClientRect(_hwnd, out var client);
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                GetMonitorInfo(MonitorFromWindow(_hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref info);
                var text = new System.Text.StringBuilder();
                text.Append($"window {window.Right - window.Left}x{window.Bottom - window.Top} at {window.Left},{window.Top}, client {client.Right}x{client.Bottom}, dpi {GetDpiForWindow(_hwnd)}, ");
                text.Append($"monitor {info.Monitor.Right - info.Monitor.Left}x{info.Monitor.Bottom - info.Monitor.Top} at {info.Monitor.Left},{info.Monitor.Top}");
                EnumChildWindows(_hwnd, (child, _) =>
                {
                    GetWindowRect(child, out var rect);
                    text.Append($", child {rect.Right - rect.Left}x{rect.Bottom - rect.Top} at {rect.Left},{rect.Top} dpi {GetDpiForWindow(child)}");
                    return true;
                }, IntPtr.Zero);
                var root = _host.XamlRoot;
                text.Append(root == null ? ", no XAML root" : $", XAML root {root.Size.Width:0.##}x{root.Size.Height:0.##} at scale {root.RasterizationScale:0.###}");
                text.Append($", host {_host.ActualWidth:0.##}x{_host.ActualHeight:0.##}");
                if (_frame.Child is FrameworkElement content) text.Append($", content {content.ActualWidth:0.##}x{content.ActualHeight:0.##}");
                return text.ToString();
            }
            catch (Exception ex) { return "not readable: " + ex.Message; }
        }

        public void ShowOver(IntPtr targetWindow)
        {
            var display = DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(targetWindow), DisplayAreaFallback.Nearest);
            RectInt32 bounds = Services.DevPreview.DemoBounds ?? display.OuterBounds;
            Bounds = bounds;
            if (_host.ScaleBasis != null || _host.ScaleWindow != targetWindow)
            {
                _host.ScaleBasis = null;
                _host.ScaleWindow = targetWindow;
                _host.InvalidateMeasure();
            }
            // Prepare the native and XAML bounds while hidden. Showing changes only z-order and visibility.
            SetWindowPos(_hwnd, TopmostWindow, bounds.X, bounds.Y, bounds.Width, bounds.Height, NoActivateFlag);
            _source.SiteBridge.MoveAndResize(new RectInt32(0, 0, bounds.Width, bounds.Height));
            _source.SiteBridge.Show();
            SetWindowPos(_hwnd, TopmostWindow, 0, 0, 0, 0, ShowWindowFlag | NoActivateFlag | 0x0001 | 0x0002);
            PointerHider.WindowShown("game overlay");
        }

        /// <summary>
        /// Show a pop-up <paramref name="width"/> × <paramref name="height"/> (Scarlett's design units) at one of
        /// <see cref="Services.Library.AchievementPopupLook.Positions"/> on the display the game is on, <paramref name="edge"/>
        /// units from the top or bottom and <paramref name="side"/> from the left or right: the size it would have in a
        /// Scarlett window filling that display, so it follows the Interface size and the display's scaling as everything
        /// else does.
        /// </summary>
        public void ShowPopup(IntPtr targetWindow, double width, double height, string position, double edge, double side)
        {
            var (bounds, pixels, basis) = Measure(targetWindow);
            _host.ScaleBasis = basis;
            _host.ScaleWindow = targetWindow;
            _host.InvalidateMeasure();
            int w = Math.Min(bounds.Width, (int)Math.Round(width * pixels)), h = Math.Min(bounds.Height, (int)Math.Round(height * pixels));
            var (x, y) = Services.Library.AchievementPopupLook.Place(position, bounds.X, bounds.Y, bounds.Width, bounds.Height, w, h,
                (int)Math.Round(edge * pixels), (int)Math.Round(side * pixels));
            Bounds = new RectInt32(x, y, w, h);
            SetWindowPos(_hwnd, TopmostWindow, x, y, w, h, NoActivateFlag);
            _source.SiteBridge.MoveAndResize(new RectInt32(0, 0, w, h));
            _source.SiteBridge.Show();
            SetWindowPos(_hwnd, TopmostWindow, 0, 0, 0, 0, ShowWindowFlag | NoActivateFlag | 0x0001 | 0x0002);
        }

        /// <summary>
        /// The display <paramref name="targetWindow"/> is on, in physical pixels; how many pixels one of Scarlett's design
        /// units takes there (Interface size × the display's scaling), as a Scarlett window filling that display draws
        /// them; and the display's size in Windows' scaled units, the basis the content is laid out against.
        /// </summary>
        public static (RectInt32 Bounds, double PixelsPerUnit, Windows.Foundation.Size Basis) Measure(IntPtr targetWindow)
        {
            var display = DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(targetWindow), DisplayAreaFallback.Nearest);
            RectInt32 bounds = Services.DevPreview.DemoBounds ?? display.OuterBounds;
            double dpi = GetDpiForMonitor(MonitorFromWindow(targetWindow, 2 /* MONITOR_DEFAULTTONEAREST */), 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0 && dpiX > 0 ? dpiX / 96.0 : 1;
            var basis = new Windows.Foundation.Size(bounds.Width / dpi, bounds.Height / dpi);
            double pixels = InterfaceScale.For(basis.Width, basis.Height, InterfaceScale.Fits(targetWindow), SettingsStore.Data.InterfaceSize) * dpi;
            return (bounds, pixels, basis);
        }

        /// <summary>
        /// Show the window as a sidebar at the left edge of the display <paramref name="targetWindow"/> is on, full height
        /// and <paramref name="width"/> design units wide (converted as <see cref="ShowPopup"/> does), topmost. It is only
        /// shown here, not activated: the caller takes the foreground for it. Returns where it went, in physical pixels.
        /// </summary>
        public RectInt32 ShowSidebar(IntPtr targetWindow, double width)
        {
            var (display, pixels, basis) = Measure(targetWindow);
            _host.ScaleBasis = basis;
            _host.ScaleWindow = targetWindow;
            _host.InvalidateMeasure();
            var bounds = new RectInt32(display.X, display.Y, QuickMenu.SidebarPixels(width, pixels, display.Width), display.Height);
            Bounds = bounds;
            SetWindowPos(_hwnd, TopmostWindow, bounds.X, bounds.Y, bounds.Width, bounds.Height, NoActivateFlag);
            _source.SiteBridge.MoveAndResize(new RectInt32(0, 0, bounds.Width, bounds.Height));
            _source.SiteBridge.Show();
            SetWindowPos(_hwnd, TopmostWindow, 0, 0, 0, 0, ShowWindowFlag | NoActivateFlag | 0x0001 | 0x0002);
            PointerHider.WindowShown("quick menu");
            return bounds;
        }

        /// <summary>Hidden; a window that was <see cref="Leaving"/> has left.</summary>
        public void Hide()
        {
            ShowWindow(_hwnd, 0 /* SW_HIDE */);
            Leaving = false;
        }

        /// <summary>
        /// Out of the topmost band, just behind <paramref name="window"/> (the window that took the focus from it), as a
        /// normal window goes behind the one activated over it. Still shown. <see cref="ReturnOnTop"/> undoes it.
        /// </summary>
        public void StepBehind(IntPtr window)
        {
            SetWindowPos(_hwnd, NotTopmostWindow, 0, 0, 0, 0, NoActivateFlag | 0x0001 | 0x0002);
            if (window != IntPtr.Zero) SetWindowPos(_hwnd, window, 0, 0, 0, 0, NoActivateFlag | 0x0001 | 0x0002);
        }

        /// <summary>Back in the topmost band, over the game (after <see cref="StepBehind"/>).</summary>
        public void ReturnOnTop() => SetWindowPos(_hwnd, TopmostWindow, 0, 0, 0, 0, NoActivateFlag | 0x0001 | 0x0002);

        public void Dispose()
        {
            Activating.Remove(_hwnd);
            ScarlettScreens.Remove(_hwnd);
            _source.Dispose();
            DestroyWindow(_hwnd);
        }

        private static IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
        {
            // A click or touch activates an activating window in use (MA_ACTIVATE / PA_ACTIVATE), and no other (…NOACTIVATE):
            // not one that is leaving.
            if (message is 0x0021 /* WM_MOUSEACTIVATE */ or 0x024B /* WM_POINTERACTIVATE */)
                return new IntPtr(Activating.TryGetValue(hwnd, out var clicked) && !clicked.Leaving ? 1 : 3);
            if (message == 0x0014 /* WM_ERASEBKGND */) return new IntPtr(1);
            if (message == 0x0006 /* WM_ACTIVATE */ && (wParam.ToInt64() & 0xFFFF) == 0 /* WA_INACTIVE */ && Activating.TryGetValue(hwnd, out var left) && !left.Leaving)
            {
                try { left.Deactivated?.Invoke(); }
                catch (Exception ex) { DebugLogger.Log($"[Surface] deactivation handler failed: {ex.Message}"); }
            }
            // Activated, the window itself gets the keyboard focus: hand it to the XAML island inside, so keys reach the menu.
            if (message == 0x0007 /* WM_SETFOCUS */ && Activating.ContainsKey(hwnd) && GetWindow(hwnd, 5 /* GW_CHILD */) is var island && island != IntPtr.Zero)
            {
                SetFocus(island);
                return IntPtr.Zero;
            }
            if (message is 0x007E /* WM_DISPLAYCHANGE */ or 0x02E0 /* WM_DPICHANGED */)
            {
                try { DisplayChanged?.Invoke(); }
                catch (Exception ex) { DebugLogger.Log($"[Surface] display change handler failed: {ex.Message}"); }
            }
            return DefWindowProc(hwnd, message, wParam, lParam);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint Style;
            public WindowProc Procedure;
            public int ClassExtra, WindowExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string? Menu, Name;
        }

        private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass windowClass);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumChildProcedure procedure, IntPtr lParam);
        private delegate bool EnumChildProcedure(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    }
}
