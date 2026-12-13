using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// The player's arrangement of the menu's tabs, as saved (ScarlettSettingsData.QuickTabOrder and QuickTabsHidden):
    /// the tabs' keys in the order chosen, and the keys hidden. Null in either means Scarlett's own.
    /// </summary>
    internal sealed record QuickTabArrangement(IReadOnlyList<string>? Order, IReadOnlyCollection<string>? Hidden)
    {
        /// <summary>Scarlett's own order, every tab shown.</summary>
        public static readonly QuickTabArrangement Default = new(null, null);
    }

    /// <summary>
    /// How the tabs of Quick access and the full menu are ordered from the player's arrangement (Settings → In game →
    /// Arrange tabs): one order everywhere the tabs show. A tab is known by its key: a built-in one by its entry ID
    /// (GameMenuEntries.Tabs: "game", "achievements" and the others), a plugin's by its own ("pluginid/tabid").
    /// Game and System can't be hidden, and at least <see cref="MinShown"/> tabs stay shown. A key stays in the saved
    /// order while its plugin is turned off or removed, so the tab comes back in its place. No XAML: linked into the tests.
    /// </summary>
    internal static class QuickTabOrder
    {
        /// <summary>The tabs that are always shown: the way back to the game, and power and Settings.</summary>
        public const string GameKey = "game", SystemKey = "system";

        /// <summary>The fewest tabs hiding may leave shown.</summary>
        public const int MinShown = 4;

        /// <summary>Whether a tab can be hidden at all: every one but Game and System.</summary>
        public static bool Hideable(string key) => key != GameKey && key != SystemKey;

        /// <summary>A plugin tab's key ("pluginid/tabid"), not a built-in tab's.</summary>
        public static bool IsPluginKey(string key) => key.Contains('/');

        /// <summary>Whether <paramref name="key"/> is hidden by <paramref name="hidden"/> (Game and System never are).</summary>
        public static bool IsHidden(string key, IReadOnlyCollection<string>? hidden) =>
            hidden is { Count: > 0 } && Hideable(key) && hidden.Contains(key);

        /// <summary>
        /// The tabs that show, in order. <paramref name="builtIns"/> are the built-in tabs available here, in Scarlett's
        /// order (as GameMenuEntries.Pick gives them); <paramref name="plugins"/> the plugin tabs available here, in the
        /// registry's order. First the keys of <paramref name="saved"/> that are available and not hidden, in that order;
        /// then each available key the saved order doesn't have (a new plugin tab, or a built-in one a later Scarlett
        /// added), unless it is hidden: a built-in one right after the nearest key before it in Scarlett's order that is
        /// already placed (first when none is), so it lands where it would be by default; a plugin's at the end. Keys
        /// saved but not available here (a plugin turned off, a tab this place doesn't have) are skipped, not dropped.
        /// </summary>
        public static List<string> Arrange(IReadOnlyList<string> builtIns, IReadOnlyList<string> plugins, IReadOnlyList<string>? saved,
            IReadOnlyCollection<string>? hidden) =>
            Place(builtIns, plugins, saved, key => !IsHidden(key, hidden), keepAbsent: false);

        /// <summary>
        /// Every tab for Settings' page, in order, hidden ones too: the saved order's keys (those of plugin tabs not here
        /// now among them, to show as not installed), then the available keys it doesn't have, placed as
        /// <see cref="Arrange"/> places them. A saved key that is neither available nor a plugin's is left out.
        /// </summary>
        public static List<string> Listed(IReadOnlyList<string> builtIns, IReadOnlyList<string> plugins, IReadOnlyList<string>? saved) =>
            Place(builtIns, plugins, saved, _ => true, keepAbsent: true);

        /// <summary>
        /// Whether <paramref name="key"/> may be hidden now: it is one that can be (<see cref="Hideable"/>), it isn't hidden
        /// already, and hiding it leaves at least <see cref="MinShown"/> of the <paramref name="available"/> tabs shown.
        /// </summary>
        public static bool CanHide(string key, IEnumerable<string> available, IReadOnlyCollection<string>? hidden)
        {
            if (!Hideable(key) || IsHidden(key, hidden)) return false;
            int shown = available.Distinct(StringComparer.Ordinal).Count(k => !IsHidden(k, hidden));
            return shown - 1 >= MinShown;
        }

        /// <summary>
        /// The hidden keys after <paramref name="key"/> is shown or hidden (<paramref name="hide"/>), in a new list; null
        /// when none is hidden.
        /// </summary>
        public static List<string>? WithHidden(IReadOnlyCollection<string>? hidden, string key, bool hide)
        {
            var next = hidden?.Where(k => k != key).ToList() ?? new List<string>();
            if (hide && Hideable(key)) next.Add(key);
            return next.Count == 0 ? null : next;
        }

        /// <summary><paramref name="order"/> with the key at <paramref name="from"/> taken out and put in at <paramref name="to"/>, in a new list.</summary>
        public static List<string> Move(IReadOnlyList<string> order, int from, int to)
        {
            var next = order.ToList();
            if (from < 0 || from >= next.Count || to < 0 || to >= next.Count || from == to) return next;
            var key = next[from];
            next.RemoveAt(from);
            next.Insert(to, key);
            return next;
        }

        /// <summary>
        /// The saved order's keys that are available and <paramref name="keep"/> says to keep (and, with
        /// <paramref name="keepAbsent"/>, plugin keys not available now), then the available ones it doesn't have.
        /// </summary>
        private static List<string> Place(IReadOnlyList<string> builtIns, IReadOnlyList<string> plugins, IReadOnlyList<string>? saved,
            Func<string, bool> keep, bool keepAbsent)
        {
            var defaults = new List<string>(builtIns.Count + plugins.Count);
            var available = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in builtIns) if (available.Add(key)) defaults.Add(key);
            foreach (var key in plugins) if (available.Add(key)) defaults.Add(key);
            var builtIn = new HashSet<string>(builtIns, StringComparer.Ordinal);

            var result = new List<string>(defaults.Count);
            var inSaved = new HashSet<string>(StringComparer.Ordinal);
            if (saved != null)
                foreach (var key in saved)
                {
                    if (string.IsNullOrEmpty(key) || !inSaved.Add(key)) continue;
                    if (available.Contains(key) ? keep(key) : keepAbsent && IsPluginKey(key)) result.Add(key);
                }

            for (int i = 0; i < defaults.Count; i++)
            {
                var key = defaults[i];
                if (inSaved.Contains(key) || !keep(key)) continue;
                if (!builtIn.Contains(key))
                {
                    result.Add(key);
                    continue;
                }
                int at = 0;
                for (int j = i - 1; j >= 0; j--)
                {
                    int placed = result.IndexOf(defaults[j]);
                    if (placed >= 0)
                    {
                        at = placed + 1;
                        break;
                    }
                }
                result.Insert(at, key);
            }
            return result;
        }
    }
}
