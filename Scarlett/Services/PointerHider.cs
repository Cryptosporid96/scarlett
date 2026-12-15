using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Controller first: the mouse pointer is kept out of sight over Scarlett's windows while the controller is in use, the
    /// way a console launcher behaves. On a touch device Windows hides the pointer after a touch and shows it again after
    /// any mouse input, and gyro aiming's movement (sent with SendInput) is mouse input: without this the arrow stayed in
    /// the middle of Scarlett's screens after gyro aiming until the screen was touched.
    /// PointerRules decides when (hidden after controller input and gyro movement, shown again as soon as a real mouse
    /// moves or clicks over Scarlett; WinUI's pointer events on each window's root, see <see cref="Watch"/>, tell it).
    /// Two layers, since neither can be checked from here alone:
    /// - Parking: the pointer is moved to a corner pixel of Scarlett's screen where the arrow is drawn off the screen
    ///   (PointerRules.ParkingSpot), only while one of Scarlett's own screens (ScarlettScreens) is the foreground window:
    ///   a game in front owns the pointer, and so does a dialog shown for Scarlett (the program picker). Moving it also
    ///   makes Windows look again at which window is under it, so the second layer applies to Scarlett's window rather
    ///   than to whichever window last had the pointer (a game's).
    /// - Win32 ShowCursor on the UI thread: its display count belongs to the calling thread's input queue and only counts
    ///   while the pointer belongs to one of that thread's windows (the main window and the GameSurfaceWindow popups), so
    ///   a hidden count did nothing when coming back from a game with the pointer standing still, which is why parking was
    ///   added. The count dies with the thread, so a crash leaves nothing changed; <see cref="Stop"/> puts it back on exit.
    /// Both are applied again, while the rules say hidden, whenever Scarlett comes to the front (<see cref="LauncherFront"/>),
    /// one of its overlay windows is shown (<see cref="WindowShown"/>), a controller press reaches it and after gyro
    /// movement: the state alone isn't enough, as the pointer moves and changes owner without the state changing.
    /// A controller press that finds the pointer where the last re-hide parked it, and Windows not drawing it, has nothing
    /// to bring in line and stops at that one look (<see cref="StillSettled"/>): presses and stick repeats come many times
    /// a second, and the full re-hide is about eight Windows calls each.
    /// Neither layer applies while desktop controls drive the pointer for an app (<see cref="DesktopControlsDriving"/>):
    /// Scarlett's window behind that app is then just part of the screen the pointer crosses.
    /// UI thread, except <see cref="GyroMoved"/> and <see cref="DesktopControlsDriving"/>.
    /// </summary>
    internal static class PointerHider
    {
        private const uint MonitorDefaultToNull = 0, MonitorDefaultToNearest = 2;
        private const uint CursorShowing = 0x1;
        /// <summary>Lines saying only that nothing could be done are written at most this often.</summary>
        private const long QuietLogMs = 5000;
        /// <summary>Gyro movement while Scarlett is in front and the pointer hidden asks to park again at most this often.</summary>
        private const long GyroReparkMs = 100;

        private static readonly PointerRules Rules = new();
        private static readonly Func<int, int, bool> OnAnyMonitor = (x, y) =>
            MonitorFromPoint(new NativePoint { X = x, Y = y }, MonitorDefaultToNull) != IntPtr.Zero;
        private static DispatcherQueue? _dispatcher;
        private static long _gyroAt = long.MinValue;
        private static long _gyroPostedAt = long.MinValue;
        private static int _gyroPosted;
        private static volatile bool _hidden;
        private static volatile bool _launcherInFront;
        /// <summary>ShowCursor(FALSE) calls made to hide, undone one for one to show.</summary>
        private static int _hideCalls;
        private static long _quietLoggedAt = long.MinValue;
        private static bool _stopped;
        /// <summary>Desktop controls are driving the pointer for an app in front (<see cref="DesktopControlsDriving"/>).</summary>
        private static bool _desktopDriving;
        /// <summary>
        /// Where the last re-hide left the pointer parked, with this thread's ShowCursor count below 0: nothing more for a
        /// controller press to do while the pointer is still there and not drawn. Set by <see cref="Apply"/> only (cleared
        /// first by every Apply, by showing, by a game coming to the front and on <see cref="Stop"/>).
        /// </summary>
        private static (int X, int Y)? _settledAt;
        private static readonly int CursorInfoSize = Marshal.SizeOf<CursorInfo>();

        /// <summary>Start with the UI thread's dispatcher (MainWindow).</summary>
        internal static void Init(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

        /// <summary>Hear real mouse movement and clicks over one of Scarlett's windows: called with the window's root element.</summary>
        internal static void Watch(UIElement root)
        {
            root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
            root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerButton), true);
            root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointerButton), true);
        }

        /// <summary>A controller press reached Scarlett. UI thread.</summary>
        internal static void ControllerUsed()
        {
            if (_dispatcher is { HasThreadAccess: false } dispatcher) { dispatcher.TryEnqueue(ControllerUsed); return; }
            bool changed = Rules.Controller();
            if (!changed && StillSettled()) return;
            Apply(changed, "controller", quiet: true);
        }

        /// <summary>
        /// The pointer is still hidden and parked as the last re-hide left it: where it was parked, the rules still taking
        /// it as parked there, and Windows not drawing it. One Windows call. Anything else (moved by a mouse, gyro or a game,
        /// drawn because its owner changed) gets the full re-hide.
        /// </summary>
        private static bool StillSettled()
        {
            if (_stopped || !Rules.Hidden || _settledAt is not { } spot || !Rules.IsParkedAt(spot.X, spot.Y)) return false;
            var info = new CursorInfo { Size = CursorInfoSize };
            return GetCursorInfo(ref info) && (info.Flags & CursorShowing) == 0 && info.Position.X == spot.X && info.Position.Y == spot.Y;
        }

        /// <summary>
        /// Whether Scarlett's main window is in front, each time that is looked at (MainWindow: activation, foreground
        /// changes, showing the launcher). Coming to the front hides the pointer again if gyro moved it since a mouse last
        /// showed it, and re-applies the hiding while hidden. UI thread.
        /// </summary>
        internal static void LauncherFront(bool inFront)
        {
            _launcherInFront = inFront;
            if (!inFront)
            {
                _settledAt = null;
                return;
            }
            Apply(Rules.CameToFront(Volatile.Read(ref _gyroAt)), "Scarlett in front", quiet: false);
        }

        /// <summary>One of Scarlett's overlay windows (in-game menu, loading screen, sleep screen) was shown. UI thread.</summary>
        internal static void WindowShown(string what) => Apply(false, what + " shown", quiet: false);

        /// <summary>
        /// Gyro aiming sent mouse movement. On the gyro output thread, up to 500 times a second: only a time is written,
        /// and the UI thread is asked to act once at a time, only while the pointer is shown (to hide it) or while Scarlett
        /// itself is in front (to park it again, at most every <see cref="GyroReparkMs"/>). With a game in front the
        /// movement is caught up with when Scarlett comes back (<see cref="LauncherFront"/>).
        /// </summary>
        internal static void GyroMoved()
        {
            long now = Environment.TickCount64;
            Volatile.Write(ref _gyroAt, now);
            if (_hidden && (!_launcherInFront || now - Volatile.Read(ref _gyroPostedAt) < GyroReparkMs)) return;
            if (Interlocked.Exchange(ref _gyroPosted, 1) != 0) return;
            Volatile.Write(ref _gyroPostedAt, now);
            var dispatcher = _dispatcher;
            if (dispatcher == null || !dispatcher.TryEnqueue(() =>
                {
                    Interlocked.Exchange(ref _gyroPosted, 0);
                    Apply(Rules.Gyro(Volatile.Read(ref _gyroAt)), "gyro aiming", quiet: true);
                }))
                Interlocked.Exchange(ref _gyroPosted, 0);
        }

        /// <summary>
        /// Desktop controls switched on or off for an app in front (DesktopControlsService). In Xbox mode Scarlett's
        /// full-screen window stays behind every app, so the pointer crosses it whenever it leaves a window that doesn't
        /// cover the screen (a file picker, a windowed game). With this thread's display count lowered the arrow vanished
        /// there, as if it had gone behind that window, and a click there would bring Scarlett to the front unseen. While
        /// desktop controls are on, the count is given back, so the arrow shows over Scarlett too; the rules keep their
        /// state (the controller's movement still counts as gyro's), so the pointer is hidden and parked again as soon as
        /// desktop controls go off: Scarlett in front, the in-game menu, a game. Any thread; acts on the UI thread.
        /// </summary>
        internal static void DesktopControlsDriving(bool on)
        {
            if (_dispatcher is { HasThreadAccess: false } dispatcher) { dispatcher.TryEnqueue(() => DesktopControlsDriving(on)); return; }
            if (_desktopDriving == on) return;
            _desktopDriving = on;
            Apply(false, on ? "desktop controls on" : "desktop controls off", quiet: false);
        }

        /// <summary>Scarlett is closing: show the pointer again and stop hiding it. UI thread.</summary>
        internal static void Stop()
        {
            _stopped = true;
            _settledAt = null;
            RestoreCount();
            _hidden = false;
        }

        private static void OnPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!Rules.Hidden || !IsMouse(e)) return;
            if (!GetCursorPos(out var at)) return;
            Rules.GyroSeen(Volatile.Read(ref _gyroAt));
            Apply(Rules.MouseMoved(at.X, at.Y, Environment.TickCount64), "mouse moved", quiet: true);
        }

        private static void OnPointerButton(object sender, PointerRoutedEventArgs e)
        {
            if (!Rules.Hidden || !IsMouse(e)) return;
            Rules.GyroSeen(Volatile.Read(ref _gyroAt));
            Apply(Rules.MouseButton(Environment.TickCount64), "mouse button", quiet: true);
        }

        /// <summary>A mouse or touchpad; never touch or pen (Windows hides the pointer for those itself).</summary>
        private static bool IsMouse(PointerRoutedEventArgs e) =>
            e.Pointer.PointerDeviceType is not (PointerDeviceType.Touch or PointerDeviceType.Pen);

        /// <summary>
        /// Bring the pointer in line with the rules: shown when <paramref name="changed"/> showed it; while hidden, lower
        /// the ShowCursor count and park the pointer again whatever happened since. Logged when something changed or
        /// moved; a line saying only that it couldn't park, or that Windows still showed the pointer, is written at most
        /// every <see cref="QuietLogMs"/>, and never for <paramref name="quiet"/> triggers (controller presses, gyro).
        /// </summary>
        private static void Apply(bool changed, string why, bool quiet)
        {
            if (_stopped) return;
            _settledAt = null;
            if (_desktopDriving)
            {
                // Desktop controls own the pointer: shown over Scarlett as anywhere else, never parked (Scarlett isn't in
                // front while they are on). The rules stay as they are for when desktop controls go off.
                _hidden = Rules.Hidden;
                if (_hideCalls == 0) return;
                int given = RestoreCount();
                DebugLogger.Log($"[Pointer] shown over Scarlett while desktop controls drive it ({why}; ShowCursor count {given})");
                return;
            }
            if (!Rules.Hidden)
            {
                _hidden = false;
                if (!changed) return;
                int restored = RestoreCount();
                DebugLogger.Log($"[Pointer] shown ({why}; ShowCursor count {restored})");
                return;
            }

            _hidden = true;
            bool visibleBefore = PointerVisible();
            int callsBefore = _hideCalls;
            int count = LowerCount();
            bool moved = Park(out string parking, out bool skipped, out var parkedAt);
            if (count < 0 && parkedAt is { } spot) _settledAt = spot;
            bool countChanged = _hideCalls != callsBefore;
            if (!changed && !moved && !countChanged)
            {
                if (!visibleBefore && !skipped) return;
                long now = Environment.TickCount64;
                if (quiet || (_quietLoggedAt != long.MinValue && now - _quietLoggedAt < QuietLogMs)) return;
                _quietLoggedAt = now;
            }
            string visible = $"{(visibleBefore ? "showing" : "not showing")} before, {(PointerVisible() ? "showing" : "not showing")} after";
            DebugLogger.Log($"[Pointer] {(changed ? "hidden" : "re-hidden")} ({why}; {parking}; ShowCursor count {count}; Windows reports it {visible})");
        }

        /// <summary>
        /// Move the pointer to the parking corner of the screen Scarlett is on, only while one of Scarlett's screens is the
        /// foreground window. True when it was moved; <paramref name="what"/> says what happened, for the log, and
        /// <paramref name="at"/> where it is parked (null when it isn't, or didn't get all the way to the corner).
        /// </summary>
        private static bool Park(out string what, out bool skipped, out (int X, int Y)? at)
        {
            skipped = true;
            at = null;
            var front = GetForegroundWindow();
            // Only over Scarlett's own screens: a dialog shown for it (the program picker) is used as an app is.
            if (front == IntPtr.Zero || GetWindowThreadProcessId(front, out uint process) == 0 || process != (uint)Environment.ProcessId
                || !ScarlettScreens.IsScreen(front))
            {
                what = "not parked: Scarlett isn't in front";
                return false;
            }
            if (!GetCursorPos(out var from))
            {
                what = "not parked: no pointer position";
                return false;
            }
            var monitor = MonitorFromWindow(front, MonitorDefaultToNearest);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            {
                what = "not parked: no monitor for Scarlett's window";
                return false;
            }
            skipped = false;
            var (x, y) = PointerRules.ParkingSpot(info.Bounds.Left, info.Bounds.Top, info.Bounds.Right, info.Bounds.Bottom, OnAnyMonitor);
            if (from.X == x && from.Y == y)
            {
                Rules.Parked(x, y);
                at = (x, y);
                what = $"already parked at {x},{y}";
                return false;
            }
            if (!SetCursorPos(x, y))
            {
                what = $"parking at {x},{y} failed (error {Marshal.GetLastWin32Error()})";
                return false;
            }
            // Where it really went (a pointer still confined by a game's ClipCursor stops at that rectangle's edge).
            var spot = (x, y);
            if (GetCursorPos(out var went)) (x, y) = (went.X, went.Y);
            Rules.Parked(x, y);
            if ((x, y) == spot) at = spot; // held short of the corner, it is parked again at the next chance
            what = $"parked at {x},{y} from {from.X},{from.Y}";
            return true;
        }

        /// <summary>
        /// ShowCursor(FALSE) until this thread's display count is below 0 (it starts at 0 with a mouse attached, -1
        /// without), and no lower than needed: one call too many is given back. Run each time, so a count something else
        /// raised is lowered again. Returns the count.
        /// </summary>
        private static int LowerCount()
        {
            int count = ShowCursor(false);
            _hideCalls++;
            while (count >= 0 && _hideCalls < 16)
            {
                count = ShowCursor(false);
                _hideCalls++;
            }
            if (count < -1 && _hideCalls > 0)
            {
                count = ShowCursor(true);
                _hideCalls--;
            }
            return count;
        }

        /// <summary>Undo exactly the ShowCursor(FALSE) calls made, so the count is back where it was. Returns the count.</summary>
        private static int RestoreCount()
        {
            int count = 0;
            for (; _hideCalls > 0; _hideCalls--) count = ShowCursor(true);
            return count;
        }

        /// <summary>Whether Windows draws the pointer now (whichever thread's count applies, and touch suppression).</summary>
        private static bool PointerVisible()
        {
            var info = new CursorInfo { Size = CursorInfoSize };
            return GetCursorInfo(ref info) && (info.Flags & CursorShowing) != 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Bounds, Work;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo
        {
            public int Size;
            public uint Flags;
            public IntPtr Cursor;
            public NativePoint Position;
        }

        [DllImport("user32.dll")] private static extern int ShowCursor(bool show);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    }
}
