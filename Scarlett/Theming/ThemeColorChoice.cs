using System;
using System.Collections.Generic;

namespace Scarlett.Theming
{
    /// <summary>
    /// The Theme entry of Settings → Appearance → Accent colour, Highlight colour and Background (docs/theme-packages.md,
    /// decision 3). A theme that sets an accent adds a Theme entry to the accent's choices, one that sets the highlight
    /// (<c>focusRing</c>) to the highlight's, and one that sets any of the background family to the background's. The
    /// accent is one pick for every theme: picked as Theme, each theme that gives an accent shows its own, and applying
    /// a theme never changes the pick. The highlight and background are each theme's own (<see cref="ThemeColorPicks"/>),
    /// and until the player picks one for a theme, the Theme entry is its pick wherever the theme gives that colour; any
    /// other pick wins. The entry is saved as
    /// <see cref="Id"/>, which anything that doesn't know it (an older Scarlett, the widget's own choices) reads as the
    /// default: Windows' accent, a white highlight. Free of XAML.
    /// </summary>
    internal static class ThemeColorChoice
    {
        /// <summary>The saved choice that means "the theme's own colour". Saved in settings: never rename it.</summary>
        public const string Id = "theme";

        /// <summary>The tokens the accent's Theme entry takes from the theme, and the highlight's.</summary>
        public static readonly IReadOnlyList<string> AccentTokens = new[] { "accent", "accentMuted", "accentDim" };
        public const string HighlightToken = "focusRing";

        /// <summary>The choices a row offers: the Theme entry first while the theme in use gives the colour, then <paramref name="choices"/>.</summary>
        public static string[] Offer(IReadOnlyList<string> choices, bool themeGives)
        {
            var offered = new List<string>(choices.Count + 1);
            if (themeGives) offered.Add(Id);
            offered.AddRange(choices);
            return offered.ToArray();
        }

        /// <summary>Whether the theme's colour shows: the player picked Theme and the theme in use gives one.</summary>
        public static bool Shows(string? saved, bool themeGives) => themeGives && saved == Id;

        /// <summary>
        /// The choice a theme has: the player's pick for it (<paramref name="saved"/>), or with none, Theme where the theme
        /// gives the colour and <paramref name="fallback"/>, Scarlett's default, where it doesn't.
        /// </summary>
        public static string Pick(string? saved, bool themeGives, string fallback) => saved ?? (themeGives ? Id : fallback);

        /// <summary>
        /// The colour tokens of the theme in use that the Command Center widget must not be sent, because the player's own
        /// choice shows instead: the accent family unless the accent is Theme, the highlight unless it is Theme, the
        /// background family unless the background is Theme.
        /// </summary>
        public static IReadOnlyList<string> HeldBack(bool accentIsTheme, bool highlightIsTheme, bool backgroundIsTheme)
        {
            var held = new List<string>();
            if (!accentIsTheme) held.AddRange(AccentTokens);
            if (!highlightIsTheme) held.Add(HighlightToken);
            if (!backgroundIsTheme) held.AddRange(BackgroundChoice.Tokens);
            return held;
        }
    }
}
