using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// What a menu press opens over: the window the player sees in front, which is not always the foreground window
    /// (MenuFront finds it). Free of Windows calls so it can be tested.
    /// </summary>
    internal static class MenuFrontRules
    {
        // Windows' own surfaces that come and go over an app: Start, Search, the notification centre and quick settings,
        // the touch keyboard's host. Game Bar is told apart by WidgetPress.IsGameBar.
        private static readonly HashSet<string> PassingSurfaces = new(StringComparer.OrdinalIgnoreCase)
        {
            "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost", "ShellHost", "TextInputHost",
        };

        // The taskbar (on the main display and the others): explorer's, like the desktop and File Explorer, which count.
        private static readonly HashSet<string> TaskbarClasses = new(StringComparer.Ordinal)
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        };

        /// <summary>
        /// Whether the foreground window stands in for what is under it, so the menu looks under it: Game Bar (open, or
        /// its closed frame keeping the focus), one of Windows' passing surfaces (they close as the menu takes the focus,
        /// leaving what was under them), the taskbar. <paramref name="process"/> is the window's program (a Store app's
        /// frame counts as the app inside it), without ".exe".
        /// </summary>
        public static bool LookUnder(string? process, string? windowClass) =>
            WidgetPress.IsGameBar(process)
            || (process != null && PassingSurfaces.Contains(process))
            || (windowClass != null && TaskbarClasses.Contains(windowClass));

        /// <summary>
        /// Whether a window met walking down from the top of the z-order can be what the menu opens over: on screen
        /// (visible, not cloaked, not minimised, with an area), a window one works in (not a tool window, an overlay that
        /// takes no clicks or a window that never takes the focus), not another of Scarlett's own windows, and not one the
        /// menu would look under anyway (<see cref="LookUnder"/>).
        /// </summary>
        public static bool Candidate(bool visible, bool cloaked, bool minimized, bool hasArea, bool toolWindow, bool noActivate,
            bool clickThrough, bool scarlettsOther, string? process, string? windowClass) =>
            visible && !cloaked && !minimized && hasArea && !toolWindow && !noActivate && !clickThrough && !scarlettsOther
            && !LookUnder(process, windowClass);

        /// <summary>
        /// No menu can open: the input goes to Windows' secure desktop (a UAC prompt, Ctrl+Alt+Del, sign-in), or the
        /// lock screen is in front. Nothing on the user's desktop can be drawn over those, Game Bar included, and a window
        /// opened under the lock screen would still take the focus from it.
        /// </summary>
        public static bool Unavailable(bool inputDesktopIsUsers, string? frontProcess) =>
            !inputDesktopIsUsers || string.Equals(frontProcess, "LockApp", StringComparison.OrdinalIgnoreCase);
    }
}
