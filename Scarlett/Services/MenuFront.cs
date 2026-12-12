using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services
{
    /// <summary>
    /// The window a menu press opens over (<see cref="Window"/>): the foreground window, or when that stands in for
    /// something else (Game Bar or its closed frame, Start, the taskbar…) or there is none, the top window on screen
    /// under it. <see cref="Under"/>: it was found under the foreground. Zero when nothing was found.
    /// </summary>
    internal readonly record struct MenuFrontWindow(IntPtr Window, IntPtr Foreground, bool Under);

    /// <summary>
    /// Finds what a menu press opens over, the way the player sees it (MenuFrontRules has the rules), and whether a menu
    /// can open at all (the lock screen, Windows' secure desktop).
    /// </summary>
    internal static class MenuFront
    {
        // Enough for any desktop: the walk stops there rather than loop on a z-order that changes under it.
        private const int MaxWalk = 600;

        /// <summary>
        /// What the menu opens over, starting from <paramref name="foreground"/> (the window the player plays: the game
        /// beside Quick access while it keeps the focus for it). <paramref name="scarlett"/> is Scarlett's main window,
        /// which counts when it is the one on screen; Scarlett's other windows (overlays, the loading screen, the card's
        /// own) never do. With no foreground window, the walk only runs when <paramref name="walkIfNone"/>.
        /// </summary>
        public static MenuFrontWindow Find(IntPtr foreground, IntPtr scarlett, bool walkIfNone)
        {
            if (foreground != IntPtr.Zero && !MenuFrontRules.LookUnder(ProgramOf(foreground), ClassOf(foreground)))
                return new(foreground, foreground, Under: false);
            if (foreground == IntPtr.Zero && !walkIfNone) return new(IntPtr.Zero, IntPtr.Zero, Under: false);
            return new(TopOnScreen(scarlett), foreground, Under: true);
        }

        /// <summary>The top window on screen that a menu can open over (MenuFrontRules.Candidate), or zero.</summary>
        private static IntPtr TopOnScreen(IntPtr scarlett)
        {
            int own = Environment.ProcessId;
            var names = new Dictionary<int, string?>();
            var window = GetTopWindow(IntPtr.Zero);
            for (int i = 0; window != IntPtr.Zero && i < MaxWalk; i++, window = GetWindow(window, 2 /* GW_HWNDNEXT */))
            {
                // Most windows in the z-order are hidden: that is looked at first, the program's name only for the few
                // that could be the one.
                if (!IsWindowVisible(window)) continue;
                long ex = GetWindowLongPtr(window, -20 /* GWL_EXSTYLE */).ToInt64();
                bool tool = (ex & 0x80) != 0 /* WS_EX_TOOLWINDOW */, noActivate = (ex & 0x08000000) != 0 /* WS_EX_NOACTIVATE */;
                bool clickThrough = (ex & 0x20) != 0 && (ex & 0x80000) != 0; // WS_EX_TRANSPARENT | WS_EX_LAYERED
                bool minimized = IsIconic(window);
                bool hasArea = GetWindowRect(window, out var r) && r.Right - r.Left > 1 && r.Bottom - r.Top > 1;
                GetWindowThreadProcessId(window, out uint rawPid);
                bool scarlettsOther = rawPid == own && window != scarlett;
                bool plain = !tool && !noActivate && !clickThrough && !minimized && hasArea && !scarlettsOther;
                bool cloaked = plain && Cloaked(window);
                string? name = null;
                if (plain && !cloaked)
                {
                    int pid = DesktopControlsService.WindowProcessId(window);
                    if (!names.TryGetValue(pid, out name)) names[pid] = name = ProcessName(pid);
                }
                if (MenuFrontRules.Candidate(visible: true, cloaked, minimized, hasArea, tool, noActivate, clickThrough, scarlettsOther,
                        name, plain && !cloaked ? ClassOf(window) : null))
                    return window;
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Whether no menu can open now: the input goes to Windows' secure desktop (UAC, Ctrl+Alt+Del, sign-in) or the lock
        /// screen is in front (MenuFrontRules.Unavailable).
        /// </summary>
        public static bool Unavailable(IntPtr foreground, out string why)
        {
            bool users = InputDesktopIsUsers();
            string? front = foreground != IntPtr.Zero ? ProgramOf(foreground) : null;
            why = !users ? "Windows' secure desktop has the input" : "the lock screen is in front";
            return MenuFrontRules.Unavailable(users, front);
        }

        /// <summary>
        /// The desktop that gets the input is this session's own ("Default"). Opening it fails while Windows' secure
        /// desktop has it, which this process may not open: that counts as not ours.
        /// </summary>
        private static bool InputDesktopIsUsers()
        {
            var desktop = OpenInputDesktop(0, false, 0x0001 /* DESKTOP_READOBJECTS */);
            if (desktop == IntPtr.Zero) return false;
            try
            {
                var name = new StringBuilder(64);
                if (!GetUserObjectInformation(desktop, 2 /* UOI_NAME */, name, name.Capacity * 2, out _)) return true; // unreadable: don't block presses
                return string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(desktop); }
        }

        /// <summary>The program a window belongs to (a Store app's frame: the app inside it), without ".exe".</summary>
        internal static string? ProgramOf(IntPtr window) => ProcessName(DesktopControlsService.WindowProcessId(window));

        private static string? ProcessName(int pid)
        {
            if (pid <= 0) return null;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return process.ProcessName;
            }
            catch { return null; }
        }

        private static string ClassOf(IntPtr window)
        {
            var sb = new StringBuilder(256);
            return GetClassName(window, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        // A Store app's window Windows keeps but doesn't show (suspended, on another virtual desktop) is cloaked.
        private static bool Cloaked(IntPtr window) =>
            DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder info, int length, out int needed);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    }
}
