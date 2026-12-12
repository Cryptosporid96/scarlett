using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Scarlett.Extensions
{
    /// <summary>
    /// The official themes: embedded in the app as Scarlett Default is, listed first, never removed, updated with
    /// Scarlett (docs/theme-packages.md, "Official themes"). The development packages (<c>scarlett.dev.*</c>) are
    /// embedded in Debug builds only and are not official: never listed, never selected, never a base.
    /// </summary>
    internal static class OfficialThemes
    {
        /// <summary>Blades: every tab but the open one folded into a blade at the screen's edge.</summary>
        public const string BladesId = "scarlett.blades";

        /// <summary>The official themes' IDs, in the order they are listed.</summary>
        public static readonly IReadOnlyList<string> Ids = new[] { ThemeLoader.DefaultId, BladesId };

        /// <summary>How an embedded package's resources are named: this, its ID and a slash, then its path.</summary>
        public const string ResourcePrefix = "Scarlett.Themes.";

        public static bool IsOfficial(string? id)
        {
            foreach (var official in Ids)
                if (string.Equals(official, id, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// Finds an official theme's files in an assembly (the app's own): null for any other ID, a development
        /// package's included. Each package's resource list is read once.
        /// </summary>
        public static Func<string, IPackageFiles?> In(Assembly assembly)
        {
            var found = new Dictionary<string, IPackageFiles?>(StringComparer.Ordinal);
            return id =>
            {
                if (!IsOfficial(id)) return null;
                lock (found)
                {
                    if (found.TryGetValue(id, out var files)) return files;
                    var embedded = new EmbeddedPackageFiles(assembly, ResourcePrefix + id + "/");
                    return found[id] = embedded.HasFiles ? embedded : null;
                }
            };
        }
    }
}
