using Scarlett.Extensions;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>An installed theme and the catalogue entry it can be updated to.</summary>
    internal sealed record ThemeUpdate(InstalledTheme Installed, CatalogueEntry Entry);

    /// <summary>
    /// What the background check says: the updates not announced before (empty when update messages are off), the theme
    /// in use when it was newly blocked, every key to remember as announced, and how many updates wait in all (the dot).
    /// </summary>
    internal sealed record ThemeNotices(IReadOnlyList<ThemeUpdate> Updates, InstalledTheme? Blocked, IReadOnlyList<string> Announced, int Waiting)
    {
        public bool SaysAnything => Updates.Count > 0 || Blocked != null;
    }

    /// <summary>
    /// The catalogue's notices (docs/theme-packages.md, "Browse themes"), free of XAML: each update of an imported theme
    /// that came from the catalogue is mentioned once ("id@version"), and so is a block of the theme in use as broken or
    /// malicious ("blocked:id"), whether update messages are on or not. Nothing is installed or switched by itself.
    /// The wording and the toasts are CatalogueAnnouncer's.
    /// </summary>
    internal static class CatalogueNotices
    {
        /// <summary>How many announced keys are kept, as for the drivers.</summary>
        public const int MaxRemembered = 50;

        /// <summary>The background check runs only with an imported theme installed: with only official themes the catalogue is never asked.</summary>
        public static bool ChecksInBackground(ThemeIndex installed) => installed.Themes.Count > 0;

        public static string UpdateKey(string id, string version) => id + "@" + version;

        public static string BlockedKey(string id) => "blocked:" + id;

        public static ThemeNotices Decide(CatalogueIndex index, ThemeIndex installed, string selectedId, Version scarlett,
            IReadOnlyCollection<string> announced, bool updateNotify)
        {
            var updates = new List<ThemeUpdate>();
            var keys = new List<string>();
            int waiting = 0;
            foreach (var theme in installed.Themes.Values.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id, StringComparer.Ordinal))
            {
                if (CatalogueRules.UpdateFor(index, theme, scarlett) is not { } entry) continue;
                waiting++;
                string key = UpdateKey(theme.Id, entry.Version);
                if (announced.Contains(key)) continue;
                keys.Add(key);
                if (updateNotify) updates.Add(new ThemeUpdate(theme, entry));
            }
            InstalledTheme? blocked = null;
            if (installed.Themes.TryGetValue(selectedId, out var inUse)
                && CataloguePage.StandingOf(CatalogueRules.BlockOf(index, inUse.Id, inUse.Current.Hash)) == CatalogueStanding.Blocked)
            {
                string key = BlockedKey(inUse.Id);
                if (!announced.Contains(key))
                {
                    keys.Add(key);
                    blocked = inUse;
                }
            }
            return new ThemeNotices(updates, blocked, keys, waiting);
        }

        /// <summary>The keys announced before with the new ones after them, the latest <see cref="MaxRemembered"/> kept.</summary>
        public static List<string> Remember(IEnumerable<string> before, IEnumerable<string> added) =>
            before.Concat(added).TakeLast(MaxRemembered).ToList();
    }
}
