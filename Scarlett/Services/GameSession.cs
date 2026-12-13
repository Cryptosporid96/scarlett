using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scarlett.Services
{
    /// <summary>
    /// Talking to the running game for the in-game menu: find its window, pause it with a key press,
    /// give it focus back, ask it to close (like its own Quit) or force close it, and grab a blurred
    /// still of the screen for the menu's background.
    /// </summary>
    public static class GameSession
    {
        /// <summary>
        /// The game's biggest top-level window. Normally only visible ones count; includeHidden also finds a
        /// window Windows has hidden behind a "Not responding" placeholder (a game frozen for a while).
        /// </summary>
        public static IntPtr MainWindow(Game g, bool includeHidden = false) => MainWindow(OwnProcessIds(g), includeHidden);

        /// <summary>
        /// The game's processes, less any that Quick Resume holds frozen for another game: games that run as the same
        /// program (two games on one emulator) would otherwise take each other's frozen process.
        /// </summary>
        internal static HashSet<int> OwnProcessIds(Game g, bool exactManual = false)
        {
            var pids = new HashSet<int>(PowerService.GameProcessIds(g, exactManual));
            if (pids.Count > 0) pids.ExceptWith(QuickResume.HeldPids(exceptKey: g.Key));
            return pids;
        }

        /// <summary>The biggest top-level window of these processes (see <see cref="MainWindow(Game, bool)"/>).</summary>
        internal static IntPtr MainWindow(IReadOnlySet<int> pids, bool includeHidden = false)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumWindows((h, _) =>
            {
                if ((!includeHidden && !IsWindowVisible(h)) || GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (!pids.Contains((int)pid)) return true;
                GetWindowRect(h, out var r);
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (includeHidden && (r.Right - r.Left < 640 || r.Bottom - r.Top < 360)) return true; // skip helper windows
                if (area > bestArea) { bestArea = area; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        public static bool IsForeground(IntPtr hwnd) => hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

        /// <summary>
        /// A Direct3D game holds the screen in true exclusive full screen. Windows draws no other window over it then,
        /// so a topmost window over the game (the in-game menu's overlay) counts as shown but is never seen.
        /// Windows also reports most "exclusive" games as full screen when it runs them with full screen
        /// optimizations, where windows over the game still show. Those keep the overlay: only a game that took
        /// exclusive ownership of the display counts.
        /// </summary>
        public static bool ExclusiveFullScreen()
        {
            try
            {
                if (SHQueryUserNotificationState(out int state) != 0 || state != 3 /* QUNS_RUNNING_D3D_FULL_SCREEN */) return false;
                if (D3DKMTCheckExclusiveOwnership()) return true;
                DebugLogger.Log("[GameMenu] full screen without exclusive ownership: the overlay can show");
                return false;
            }
            catch { return false; } // without the check, the overlay as before 0.2.2
        }

        /// <summary>Hold the game's last presented frame while the menu owns input.</summary>
        public static IDisposable? TryFreezeWindow(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid <= 4 || pid == Environment.ProcessId) return null;
            using var process = OpenProcess(0x0800 | 0x0200, false, pid); // SUSPEND_RESUME | SET_INFORMATION
            if (process.IsInvalid) return null;
            var status = NtCreateProcessStateChange(out var state, 0x001F0001, IntPtr.Zero, process, 0);
            if (status >= 0)
            {
                status = NtChangeProcessState(state, process, 0, IntPtr.Zero, 0, 0);
                if (status >= 0)
                {
                    // Closing this handle undoes the freeze, including if Scarlett exits unexpectedly.
                    return state;
                }
            }
            state?.Dispose();
            DebugLogger.Log($"[GameMenu] game freeze unavailable (0x{status:X8})");
            return null;
        }

        public static bool IsRunning(Game g) => PowerService.GameProcessIds(g).Count > 0;

        /// <summary>When the game's oldest process started (for "playing for 1 h 12 min").</summary>
        public static DateTime? StartedAt(Game g)
        {
            DateTime? first = null;
            foreach (var pid in PowerService.GameProcessIds(g))
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    var t = p.StartTime;
                    if (first == null || t < first) first = t;
                }
                catch { }
            }
            return first;
        }

        /// <summary>
        /// Press a key for the foreground window (Esc pauses almost every PC game). It's held for ~60 ms:
        /// engines like Unity check the keyboard once per frame and miss a press shorter than a frame.
        /// </summary>
        public static void TapKey(ushort vk)
        {
            var down = new[] { new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0) } } };
            var up = new[] { new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0), dwFlags = 2 /*KEYUP*/ } } };
            SendInput(1, down, Marshal.SizeOf<INPUT>());
            System.Threading.Thread.Sleep(60);
            SendInput(1, up, Marshal.SizeOf<INPUT>());
        }

        public const ushort VkEscape = 0x1B;

        // The quick menu's window and the window it opened over, while it is open (zero otherwise). One object, swapped
        // whole, so a reader on another thread never sees one half of an old pair.
        private sealed record QuickMenuWindows(IntPtr Sidebar, IntPtr Over);
        private static volatile QuickMenuWindows? _quickMenu;

        /// <summary>
        /// The quick menu opened (<paramref name="sidebar"/> its window, <paramref name="over"/> what it opened over, zero
        /// for nothing), or closed (both zero). While its window has the focus, <see cref="PlayerForeground"/> sees through it.
        /// </summary>
        internal static void SetQuickMenu(IntPtr sidebar, IntPtr over) =>
            _quickMenu = sidebar == IntPtr.Zero ? null : new QuickMenuWindows(sidebar, over);

        /// <summary>
        /// The window the player is playing: the one in front, or while the quick menu's sidebar has the focus, the window
        /// it opened over (the game keeps running and drawing beside it). For "what is the player playing" questions
        /// (power, the frame counter, the overlay, play time); checks of whether a window really has the focus, or may be
        /// sent a key, read the window in front itself (<see cref="IsForeground"/>, LaunchMonitor.Foreground).
        /// </summary>
        internal static IntPtr PlayerForeground
        {
            get
            {
                var front = GetForegroundWindow();
                return _quickMenu is { } quick && front != IntPtr.Zero && front == quick.Sidebar ? quick.Over : front;
            }
        }

        /// <summary>The process of <see cref="PlayerForeground"/>: the game under the quick menu while it is open.</summary>
        internal static int ForegroundProcessId
        {
            get
            {
                GetWindowThreadProcessId(PlayerForeground, out var pid);
                return (int)pid;
            }
        }

        /// <summary>The window really in front, even when that is one of Scarlett's own; none while the focus changes hands.</summary>
        internal static IntPtr ActualForegroundWindow => GetForegroundWindow();

        /// <summary>The process of the window really in front, even when that is the quick menu's own (Scarlett).</summary>
        internal static int ActualForegroundProcessId
        {
            get
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                return (int)pid;
            }
        }

        /// <summary>
        /// Press or release a key, as the mapped keys and desktop controls send them. False when Windows refused it. Sent
        /// by reference, so a held key repeating many times a second allocates nothing.
        /// </summary>
        internal static bool SetMappedKey(ushort vk, bool down)
        {
            var scan = MapVirtualKey(vk, 4); // MAPVK_VK_TO_VSC_EX keeps the extended-key prefix
            uint flags = (scan & 0xFF00) == 0xE000 ? 1u : 0u;
            if (!down) flags |= 2;
            var input = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)(scan & 0xFF), dwFlags = flags } };
            return SendOneInput(1, ref input, InputSize) == 1;
        }

        /// <summary>
        /// Move the mouse by a relative amount (gyro aiming), injected the same way as the mapped keys. Games that read
        /// raw mouse input get these counts as they are; the desktop cursor follows Windows' pointer speed. False when
        /// Windows refused it (a game running as administrator doesn't take input from Scarlett). Called a few hundred
        /// times a second while aiming, so it allocates nothing: the one INPUT is passed by reference (it is blittable,
        /// so it is pinned in place, not copied) and its size is worked out once.
        /// </summary>
        internal static bool MoveMouse(int dx, int dy)
        {
            var input = new INPUT { type = 0 /*INPUT_MOUSE*/, mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = 0x0001 /*MOUSEEVENTF_MOVE*/ } };
            return SendOneInput(1, ref input, InputSize) == 1;
        }

        private static readonly int InputSize = Marshal.SizeOf<INPUT>();

        /// <summary>
        /// Move the pointer to a point on the virtual desktop (desktop controls), with absolute coordinates so Windows'
        /// pointer acceleration ("Enhance pointer precision") doesn't change the distance. The point is clamped to the
        /// virtual desktop. Absolute input is in 0–65535 across the virtual desktop; the value is rounded up so that
        /// Windows' conversion back (by truncation) lands on the pixel asked for, otherwise slow movement could stall a
        /// pixel short. False when Windows refused it. Allocates nothing.
        /// </summary>
        internal static bool MoveMouseTo(int x, int y)
        {
            int left = GetSystemMetrics(76 /*SM_XVIRTUALSCREEN*/), top = GetSystemMetrics(77 /*SM_YVIRTUALSCREEN*/);
            int width = Math.Max(1, GetSystemMetrics(78 /*SM_CXVIRTUALSCREEN*/)), height = Math.Max(1, GetSystemMetrics(79 /*SM_CYVIRTUALSCREEN*/));
            long nx = ((long)Math.Clamp(x - left, 0, width - 1) * 65536 + width - 1) / width;
            long ny = ((long)Math.Clamp(y - top, 0, height - 1) * 65536 + height - 1) / height;
            var input = new INPUT
            {
                type = 0 /*INPUT_MOUSE*/,
                mi = new MOUSEINPUT { dx = (int)Math.Min(nx, 65535), dy = (int)Math.Min(ny, 65535), dwFlags = 0x0001 | 0x8000 | 0x4000 /*MOVE | ABSOLUTE | VIRTUALDESK*/ },
            };
            return SendOneInput(1, ref input, InputSize) == 1;
        }

        /// <summary>The pointer's position on the virtual desktop. False when Windows can't say (the secure desktop is up).</summary>
        internal static bool CursorPosition(out int x, out int y)
        {
            bool ok = GetCursorPos(out var point);
            (x, y) = (point.X, point.Y);
            return ok;
        }

        /// <summary>A mouse button the desktop controls press: 0 left, 1 right, 2 middle.</summary>
        internal static bool SetMouseButton(int button, bool down)
        {
            uint flags = button switch
            {
                0 => down ? 0x0002u : 0x0004u, // LEFTDOWN / LEFTUP
                1 => down ? 0x0008u : 0x0010u, // RIGHTDOWN / RIGHTUP
                _ => down ? 0x0020u : 0x0040u, // MIDDLEDOWN / MIDDLEUP
            };
            var input = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = flags } };
            return SendOneInput(1, ref input, InputSize) == 1;
        }

        /// <summary>
        /// Turn the mouse wheel by an amount in wheel units (120 is one notch; smaller amounts scroll smoothly where apps
        /// support it). Positive scrolls up, or right for the horizontal wheel.
        /// </summary>
        internal static bool Wheel(int amount, bool horizontal)
        {
            var input = new INPUT { type = 0, mi = new MOUSEINPUT { mouseData = unchecked((uint)amount), dwFlags = horizontal ? 0x1000u /*HWHEEL*/ : 0x0800u /*WHEEL*/ } };
            return SendOneInput(1, ref input, InputSize) == 1;
        }

        /// <summary>Ask every window of the game to close, the same as clicking its X (games save and exit).</summary>
        public static void RequestClose(Game g)
        {
            var pids = OwnProcessIds(g, exactManual: true);
            RequestClose(pids);
            DebugLogger.Log($"[GameMenu] asked {g.Name} to close ({pids.Count} processes)");
        }

        /// <summary>Post WM_CLOSE to every visible window of these processes. Returns how many windows were asked.</summary>
        internal static int RequestClose(IReadOnlySet<int> pids)
        {
            int asked = 0;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pids.Contains((int)pid) && IsWindowVisible(h) && PostMessage(h, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero)) asked++;
                return true;
            }, IntPtr.Zero);
            return asked;
        }

        public static void ForceClose(Game g)
        {
            foreach (var pid in OwnProcessIds(g, exactManual: true))
            {
                try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); }
                catch { }
            }
            DebugLogger.Log($"[GameMenu] force closed {g.Name}");
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; [FieldOffset(8)] public MOUSEINPUT mi; }

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.U1)] private static extern bool D3DKMTCheckExclusiveOwnership();
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll", EntryPoint = "SendInput")] private static extern uint SendOneInput(uint n, ref INPUT input, int size);
        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("kernel32.dll")] private static extern SafeFileHandle OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("ntdll.dll")] private static extern int NtCreateProcessStateChange(out SafeFileHandle state, uint access, IntPtr attrs, SafeFileHandle process, ulong reserved);
        [DllImport("ntdll.dll")] private static extern int NtChangeProcessState(SafeFileHandle state, SafeFileHandle process, int change, IntPtr extra, nuint extraLength, ulong reserved);
    }
}
