using Microsoft.Win32;
using System;

namespace Scarlett.Services
{
    /// <summary>
    /// The two controller shortcuts Windows keeps under Settings → Gaming → Game Bar. A living-room PC turns off the
    /// one that clashes with Scarlett's menu button (or with Quick access on the Xbox button) while Scarlett runs, and puts back whatever was there when
    /// Scarlett closes or the menu button changes. An Xbox Ally turns off the Xbox button's while that button's press
    /// is Scarlett's (Settings → Controller → Device buttons), the same way.
    /// </summary>
    internal static class WindowsControllerShortcuts
    {
        /// <summary>"Allow your controller to open Game Bar": the Xbox button.</summary>
        internal const string XboxButton = "UseNexusForGameBarEnabled";
        /// <summary>"Use View + Menu as Guide button in apps".</summary>
        internal const string ViewAndMenu = "GamepadNexusChordEnabled";
        internal const int NotSet = -1;
        // Package.appxmanifest exempts this key from the registry copy Windows keeps for a packaged app.
        private const string Key = @"Software\Microsoft\GameBar";

        /// <summary>
        /// Whether Scarlett wants Windows' Xbox button shortcut (<see cref="XboxButton"/>) off. Two rules share that one
        /// setting and the one value remembered for it, and never apply at once (an Xbox Ally is never a living-room
        /// PC): on a living-room PC it is off while Scarlett's menu shortcuts are on and the Xbox button is Scarlett's
        /// (the menu button, or Quick access in place of Game Bar: LivingRoomXboxButton.TakesButton); anywhere else while
        /// Scarlett has taken the Xbox Ally's Xbox button (its press in the map in front is anything but Windows:
        /// DeviceButtons.TakesXboxButton). Deciding both here keeps either rule from putting the setting back while the
        /// other has it off.
        /// </summary>
        internal static bool XboxButtonOff(bool livingRoomMenu, bool livingRoomTakesButton, bool xboxAllyTakesButton) =>
            livingRoomMenu ? livingRoomTakesButton : xboxAllyTakesButton;

        /// <summary>
        /// Turn a shortcut off (<paramref name="takeOver"/>) or give it back. <paramref name="restore"/> is what
        /// Scarlett remembered to put back; the return value is what to remember from now on.
        /// </summary>
        internal static int? Apply(string shortcut, bool takeOver, int? restore)
        {
            if (!takeOver && restore == null) return null; // nothing of Scarlett's to undo
            try
            {
                using var key = takeOver ? Registry.CurrentUser.CreateSubKey(Key) : Registry.CurrentUser.OpenSubKey(Key, writable: true);
                int current = key?.GetValue(shortcut) is int value ? value : NotSet;
                if (Next(takeOver, current, ref restore) is { } next && key != null)
                {
                    if (next == NotSet) key.DeleteValue(shortcut, throwOnMissingValue: false);
                    else key.SetValue(shortcut, next, RegistryValueKind.DWord);
                    DebugLogger.Log($"[Input] Windows {shortcut}: {current} -> {next}");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Input] Windows {shortcut} failed: {ex.Message}"); }
            return restore;
        }

        /// <summary>
        /// The value to write, if any. <paramref name="restore"/> is set when Scarlett turns the shortcut off and
        /// cleared once it has been put back. A shortcut the user turned off or back on themselves is left alone.
        /// </summary>
        internal static int? Next(bool takeOver, int current, ref int? restore)
        {
            if (takeOver)
            {
                if (current == 0) return null;
                restore ??= current;
                return 0;
            }
            if (restore is not { } before) return null;
            restore = null;
            return current == 0 ? before : null;
        }
    }
}
