using System;
using System.Collections.Generic;

namespace Scarlett.Plugins
{
    /// <summary>When a permission opens to plugins (docs/plugins.md, "Steps"): now, or with a later step.</summary>
    internal enum PermissionStep { Open = 1, Contributions = 2, Hooks = 3 }

    /// <summary>One permission a manifest can ask for: its stable name and the step it opens with.</summary>
    internal sealed record PluginPermission(string Name, PermissionStep Step)
    {
        public bool IsOpen => Step == PermissionStep.Open;
    }

    /// <summary>
    /// The permissions a plugin can ask for (docs/plugins.md, "Permissions"), now and in the later steps, so a manifest
    /// written for a later Scarlett reads as "needs a newer Scarlett" rather than as broken, and the approval panel can
    /// name each. The names never change once they ship. No XAML: linked into the tests.
    /// </summary>
    internal static class PluginPermissions
    {
        /// <summary>The game events, with the game as GameInfo; later also reading the library.</summary>
        public const string LibraryRead = "library.read";

        /// <summary>Adding tabs to Quick access.</summary>
        public const string QuickAccessTab = "quickaccess.tab";

        public static readonly IReadOnlyList<PluginPermission> All = new PluginPermission[]
        {
            new(LibraryRead, PermissionStep.Open),
            new(QuickAccessTab, PermissionStep.Open),
            new("settings.page", PermissionStep.Contributions),
            new("game.action", PermissionStep.Contributions),
            new("home.shelf", PermissionStep.Contributions),
            new("library.collection", PermissionStep.Contributions),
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
