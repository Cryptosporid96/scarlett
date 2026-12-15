using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// Which of Scarlett's windows are its own screens, by window handle: the main window (App.MainHwnd) and the windows
    /// that take the foreground over a game (the in-game menu, Quick access: GameSurfaceWindow with activating on, which
    /// adds and removes itself). Any other window of Scarlett's that comes to the front is a dialog Windows shows for it,
    /// such as File Explorer's picker for adding a program (Add game, Add app, Change program) or a message box. A
    /// dialog is treated as an app: desktop controls drive it (DesktopControlsService), the mouse pointer isn't hidden or
    /// parked over it (PointerHider), and Scarlett's own screens don't take the controller's presses behind it
    /// (ControllerInput). Any thread.
    /// </summary>
    internal static class ScarlettScreens
    {
        private static readonly object Gate = new();
        private static readonly HashSet<IntPtr> Screens = new();

        /// <summary>A window that takes the foreground as one of Scarlett's screens was made.</summary>
        internal static void Add(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (Gate) Screens.Add(hwnd);
        }

        /// <summary>That window is gone.</summary>
        internal static void Remove(IntPtr hwnd)
        {
            lock (Gate) Screens.Remove(hwnd);
        }

        /// <summary>Whether <paramref name="hwnd"/> is one of Scarlett's own screens.</summary>
        internal static bool IsScreen(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (hwnd == App.MainHwnd) return true;
            lock (Gate) return Screens.Contains(hwnd);
        }

        /// <summary>
        /// The window in front belongs to Scarlett's process but isn't one of its screens: a dialog shown for it (the
        /// program picker, a message box).
        /// </summary>
        internal static bool DialogInFront() => IsDialog(GetForegroundWindow());

        /// <summary>Whether <paramref name="hwnd"/> is a window of Scarlett's process that isn't one of its screens.</summary>
        internal static bool IsDialog(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == (uint)Environment.ProcessId && !IsScreen(hwnd);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    }
}
