using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Scarlett.Theming
{
    /// <summary>
    /// The player's colour picks for one theme (Settings → System → Accent colour, Highlight colour and Background),
    /// saved by theme id in ScarlettSettingsData.ThemeColors. Null is no pick: the theme's own colour where it gives one
    /// (the Theme entry), Scarlett's default where it doesn't.
    /// </summary>
    public sealed class ColorPicks
    {
        /// <summary>An id from ColorChoices.Accents or <see cref="ThemeColorChoice.Id"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Accent { get; set; }

        /// <summary>An id from ColorChoices.Highlights or <see cref="ThemeColorChoice.Id"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Highlight { get; set; }

        /// <summary>An id from <see cref="BackgroundChoice.Ids"/> or <see cref="ThemeColorChoice.Id"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Background { get; set; }
    }

    /// <summary>
    /// Each theme keeps its own colour picks: applying a theme shows its picks, and going back to another brings that
    /// one's back. A theme the player never picked a colour for shows its own colours. Free of XAML.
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
        /// The accent and highlight saved before each theme kept its own (one pair for every theme) become Scarlett
        /// Default's picks (<paramref name="defaultId"/>), so the colours the player chose stay where they chose them;
        /// other themes start with their own. Nothing happens without an old pick, or when Scarlett Default has picks
        /// already. True when the old ones were read, and can be dropped.
        /// </summary>
        public static bool Migrate(IDictionary<string, ColorPicks> all, string defaultId, string? accent, string? highlight)
        {
            if (accent == null && highlight == null) return false;
            if (!all.ContainsKey(defaultId)) all[defaultId] = new ColorPicks { Accent = accent, Highlight = highlight };
            return true;
        }
    }
}
