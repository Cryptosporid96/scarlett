using System;
using System.Collections.Generic;

namespace Scarlett.Plugins
{
    /// <summary>The step of docs/plugins.md ("Steps") a permission opens with.</summary>
    internal enum PermissionStep { Runtime = 1, Contributions = 2, Hooks = 3 }

    /// <summary>One permission a manifest can ask for: its stable name and the step it opens with.</summary>
    internal sealed record PluginPermission(string Name, PermissionStep Step)
    {
        /// <summary>Plugins can ask for it in this Scarlett: its step is built.</summary>
        public bool IsOpen => Step <= PluginPermissions.OpenStep;
    }

    /// <summary>
    /// The permissions a plugin can ask for (docs/plugins.md, "Permissions"), now and in the later steps, so a manifest
    /// written for a later Scarlett reads as "needs a newer Scarlett" rather than as broken, and the approval panel can
    /// name each. The names never change once they ship. No XAML: linked into the tests.
    /// </summary>
    internal static class PluginPermissions
    {
        /// <summary>The last step built: its permissions and those of the steps before it are open.</summary>
        public const PermissionStep OpenStep = PermissionStep.Contributions;

        /// <summary>The game events, with the game as GameInfo, and reading the library.</summary>
        public const string LibraryRead = "library.read";

        /// <summary>Adding tabs to Quick access.</summary>
        public const string QuickAccessTab = "quickaccess.tab";

        /// <summary>A page of its own in Settings, opened from its entry in Settings → Extensions → Plugins.</summary>
        public const string SettingsPage = "settings.page";

        /// <summary>Rows in a game's ≡ Options.</summary>
        public const string GameAction = "game.action";

        /// <summary>A shelf of games on Home.</summary>
        public const string HomeShelf = "home.shelf";

        /// <summary>Collections of games in the Library.</summary>
        public const string LibraryCollection = "library.collection";

        public static readonly IReadOnlyList<PluginPermission> All = new PluginPermission[]
        {
            new(LibraryRead, PermissionStep.Runtime),
            new(QuickAccessTab, PermissionStep.Runtime),
            new(SettingsPage, PermissionStep.Contributions),
            new(GameAction, PermissionStep.Contributions),
            new(HomeShelf, PermissionStep.Contributions),
            new(LibraryCollection, PermissionStep.Contributions),
            new("hook.library", PermissionStep.Hooks),
            new("hook.launch", PermissionStep.Hooks),
            new("hook.settings", PermissionStep.Hooks),
            new("hook.power", PermissionStep.Hooks),
        };

        /// <summary>The permission with this name, or null when Scarlett knows none by it.</summary>
        public static PluginPermission? Find(string name)
        {
            foreach (var permission in All)
                if (string.Equals(permission.Name, name, StringComparison.Ordinal)) return permission;
            return null;
        }
    }
}
