using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Scarlett.Theming
{
    /// <summary>
    /// The player's colour picks for one theme (Settings → System → Highlight colour and Background), saved by theme id
    /// in ScarlettSettingsData.ThemeColors. Null is no pick: the theme's own colour where it gives one (the Theme entry),
    /// Scarlett's default where it doesn't. The accent isn't one of them: it is one pick for every theme
    /// (ScarlettSettingsData.AccentColor).
    /// </summary>
    public sealed class ColorPicks
    {
        /// <summary>
        /// An accent saved for this theme by a build that kept one for each theme. Read only to make it the one accent
        /// pick on load (<see cref="ThemeColorPicks.MigrateAccent"/>), then dropped.
        /// </summary>
        [JsonPropertyName("Accent"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LegacyAccent { get; set; }

        /// <summary>An id from ColorChoices.Highlights or <see cref="ThemeColorChoice.Id"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Highlight { get; set; }

        /// <summary>An id from <see cref="BackgroundChoice.Ids"/> or <see cref="ThemeColorChoice.Id"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Background { get; set; }
    }

    /// <summary>
    /// Each theme keeps its own highlight and background picks: applying a theme shows its picks, and going back to
    /// another brings that one's back. A theme the player never picked a colour for shows its own colours. The accent is
    /// one pick for every theme, kept apart from these, so applying, resetting or going back to a theme never changes it.
    /// Free of XAML.
    /// </summary>
    internal static class ThemeColorPicks
    {
        /// <summary>The picks saved for a theme, or null when there are none.</summary>
        public static ColorPicks? For(IReadOnlyDictionary<string, ColorPicks> all, string themeId) =>
            all.TryGetValue(themeId, out var picks) ? picks : null;

        /// <summary>The picks saved for a theme, added empty when there are none, to save a new pick into.</summary>
        public static ColorPicks Edit(IDictionary<string, ColorPicks> all, string themeId)
        {
            if (!all.TryGetValue(themeId, out var picks)) all[themeId] = picks = new ColorPicks();
            return picks;
        }

        /// <summary>
        /// The highlight saved before each theme kept its own (one for every theme) becomes Scarlett Default's pick
        /// (<paramref name="defaultId"/>), so it stays where the player chose it; other themes start with their own.
        /// Nothing happens without an old pick, or when Scarlett Default has a highlight pick already. True when the old
        /// one was read, and can be dropped.
        /// </summary>
        public static bool MigrateHighlight(IDictionary<string, ColorPicks> all, string defaultId, string? highlight)
        {
            if (highlight == null) return false;
            Edit(all, defaultId).Highlight ??= highlight;
            return true;
        }

        /// <summary>
        /// Accents saved for each theme (by the builds that kept one per theme) become the one accent pick again: the
        /// selected theme's (<paramref name="selectedId"/>, asked only when a theme has one), else Scarlett Default's
        /// (<paramref name="defaultId"/>); with neither, <paramref name="accent"/> stays as it is. Every theme's accent is
        /// then dropped, and picks left with nothing in them with it. True when any theme had one: the settings changed.
        /// </summary>
        public static bool MigrateAccent(IDictionary<string, ColorPicks> all, Func<string> selectedId, string defaultId, ref string? accent)
        {
            if (!all.Values.Any(p => p.LegacyAccent != null)) return false;
            accent = AccentOf(selectedId()) ?? AccentOf(defaultId) ?? accent;
            foreach (var (themeId, picks) in all.ToArray())
            {
                picks.LegacyAccent = null;
                if (picks.Highlight == null && picks.Background == null) all.Remove(themeId);
            }
            return true;

            string? AccentOf(string themeId) => all.TryGetValue(themeId, out var picks) ? picks.LegacyAccent : null;
        }
    }
}
