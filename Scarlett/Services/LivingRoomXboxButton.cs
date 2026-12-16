namespace Scarlett.Services
{
    /// <summary>What a living-room PC's Xbox button does while Scarlett's menu shortcuts are on.</summary>
    internal enum LivingRoomXboxRole
    {
        /// <summary>Windows keeps it: Game Bar opens, as without Scarlett.</summary>
        Windows,
        /// <summary>It is the menu button (Settings → In game → Menu button): Scarlett's in-game menu, as View + Menu is otherwise.</summary>
        Menu,
        /// <summary>"Open Quick access instead of Game Bar" is on: what opened Game Bar opens Quick access.</summary>
        QuickAccess,
    }

    /// <summary>
    /// A living-room PC's controller is any pad: its Xbox button is read through XInput (ControllerInput.IsXboxButtonDown)
    /// and Windows opens Game Bar on it. It is Scarlett's when it is the menu button, or when "Open Quick access instead of
    /// Game Bar" is on: Game Bar is what Windows opens on it, so Quick access opens instead. The menu button comes first, so
    /// turning that switch on never takes the menu away from the button. Either way Windows' own shortcut on the button is
    /// off while Scarlett runs (WindowsControllerShortcuts.XboxButtonOff).
    /// </summary>
    internal static class LivingRoomXboxButton
    {
        internal static LivingRoomXboxRole Role(bool xboxButtonMenu, bool quickAccessReplacesGameBar) =>
            xboxButtonMenu ? LivingRoomXboxRole.Menu
            : quickAccessReplacesGameBar ? LivingRoomXboxRole.QuickAccess
            : LivingRoomXboxRole.Windows;

        /// <summary>The button is Scarlett's: Windows' Game Bar shortcut on it is off.</summary>
        internal static bool TakesButton(LivingRoomXboxRole role) => role != LivingRoomXboxRole.Windows;
    }
}
