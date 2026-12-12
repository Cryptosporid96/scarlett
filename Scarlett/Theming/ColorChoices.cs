using Scarlett.Services;
using System.Linq;

namespace Scarlett.Theming
{
    /// <summary>The accent, highlight and background choices as Settings and the Colors page list them: ids in order, and their names.</summary>
    internal static class ColorChoices
    {
        /// <summary>Windows accent first, then the swatches.</summary>
        internal static readonly string[] Accents =
            new[] { Palette.WindowsAccentChoice }.Concat(Palette.AccentSwatches.Select(s => s.Id)).ToArray();

        /// <summary>White first, then the accent, then the swatches.</summary>
        internal static readonly string[] Highlights =
            new[] { Palette.WhiteHighlight, Palette.AccentHighlight }.Concat(Palette.AccentSwatches.Select(s => s.Id)).ToArray();

        /// <summary>The accent choices Settings → System offers: with a Theme entry first while the theme in use sets an accent.</summary>
        internal static string[] AccentOptions() => ThemeColorChoice.Offer(Accents, Appearance.ThemeGivesAccent);

        /// <summary>The highlight choices Settings → System offers: with a Theme entry first while the theme in use sets the highlight.</summary>
        internal static string[] HighlightOptions() => ThemeColorChoice.Offer(Highlights, Appearance.ThemeGivesHighlight);

        /// <summary>The background choices Settings → System offers: with a Theme entry first while the theme in use gives a background.</summary>
        internal static string[] BackgroundOptions() => ThemeColorChoice.Offer(BackgroundChoice.Ids, Appearance.ThemeGivesBackground);

        /// <summary>The name shown for a choice ("Windows accent", "Same as accent", "Teal", "Slate").</summary>
        internal static string Name(string id) => id switch
        {
            ThemeColorChoice.Id => L10n.Get("ThemeColorChoice"),
            Palette.WindowsAccentChoice => L10n.Get("WindowsAccent"),
            Palette.WhiteHighlight => L10n.Get("HighlightWhite"),
            Palette.AccentHighlight => L10n.Get("SameAsAccent"),
            "scarlett-green" => L10n.Get("SwatchScarlettGreen"),
            "xbox-green" => L10n.Get("SwatchXboxGreen"),
            "blue" => L10n.Get("SwatchBlue"),
            "teal" => L10n.Get("SwatchTeal"),
            "purple" => L10n.Get("SwatchPurple"),
            "pink" => L10n.Get("SwatchPink"),
            "red" => L10n.Get("SwatchRed"),
            "orange" => L10n.Get("SwatchOrange"),
            BackgroundChoice.Scarlett => L10n.Get("BackgroundScarlett"),
            "slate" => L10n.Get("BackgroundSlate"),
            "midnight" => L10n.Get("BackgroundMidnight"),
            "plum" => L10n.Get("BackgroundPlum"),
            "forest" => L10n.Get("BackgroundForest"),
            "cocoa" => L10n.Get("BackgroundCocoa"),
            _ => id,
        };

        /// <summary>Where a saved choice sits in its list (an unknown one counts as the first, the default).</summary>
        internal static int IndexOf(string[] choices, string? id)
        {
            int i = System.Array.IndexOf(choices, id);
            return i < 0 ? 0 : i;
        }

        /// <summary>
        /// Where a saved choice sits in a list that may start with the Theme entry: an unknown one (Theme while the theme in
        /// use doesn't give the colour) counts as <paramref name="fallback"/>, the default, as it shows.
        /// </summary>
        internal static int IndexOf(string[] choices, string? id, string fallback)
        {
            int i = System.Array.IndexOf(choices, id);
            return i >= 0 ? i : System.Math.Max(0, System.Array.IndexOf(choices, fallback));
        }
    }
}
