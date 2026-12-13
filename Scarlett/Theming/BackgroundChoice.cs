using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Theming
{
    /// <summary>
    /// The Background choice of Settings → System: Scarlett's own dark greys or one of a few dark tints, each laid over
    /// the whole background family at once (<see cref="Tokens"/>), and the Theme entry first while the theme in use gives
    /// a background of its own (<see cref="ThemeColorChoice"/>). A tint is worked out from one base colour on Scarlett's
    /// own steps, so every surface keeps the brightness it has in Scarlett's greys and the contrast between them stays
    /// the same; only the outlines (divider and border) sit on brighter steps, so they stay easy to see on a tinted
    /// surface. Colours are ARGB. Free of XAML.
    /// </summary>
    internal static class BackgroundChoice
    {
        /// <summary>Scarlett's own dark greys (the default). Saved in settings: never rename it.</summary>
        public const string Scarlett = "scarlett";

        /// <summary>The background family: the tokens a background choice sets, and a theme's background is.</summary>
        public static readonly IReadOnlyList<string> Tokens = new[]
        {
            "background", "backgroundPlain", "artWash", "surfaceSunken", "surface", "surfaceRaised", "surfaceFocused", "artPlaceholder",
            "divider", "border",
        };

        // Scarlett's own values for each token of the family, in the order of Tokens (Palette.cs, Scarlett Default's
        // theme.json): the steps every tint keeps. All greys but the art wash, which has a little blue of its own.
        private static readonly uint[] Steps = { 0x0A0A0A, 0x1C1C1C, 0x16181A, 0x131313, 0x1C1C1C, 0x282828, 0x3A3A3A, 0x2C2C2C, 0x2E2E2E, 0x4A4A4A };

        // The steps a tint is worked out on: Scarlett's, but brighter for the outlines. Tinted at Scarlett's own steps a
        // divider and a border sat too close to the surfaces around them to be seen easily.
        private static readonly uint[] TintSteps = Steps.Select((step, i) => Tokens[i] switch
        {
            "divider" => 0x3C3C3Cu,
            "border" => 0x5E5E5Eu,
            _ => step,
        }).ToArray();

        /// <summary>
        /// The choices with their base colour, in the order Settings shows them. Ids are saved: never rename one. Each base
        /// is about as bright as Scarlett's surface, and only a little coloured, so the tints stay quiet behind art.
        /// </summary>
        public static readonly IReadOnlyList<(string Id, uint Base)> Swatches = new[]
        {
            (Scarlett, 0x1C1C1Cu),
            ("slate", 0x1A1E24u),
            ("midnight", 0x171A28u),
            ("plum", 0x221A24u),
            ("forest", 0x18211Bu),
            ("cocoa", 0x241D19u),
        };

        /// <summary>The choice ids in order: Scarlett's first, then the tints.</summary>
        public static readonly string[] Ids = Swatches.Select(s => s.Id).ToArray();

        /// <summary>No colours: nothing over a theme's.</summary>
        public static readonly IReadOnlyDictionary<string, uint> None = new Dictionary<string, uint>();

        /// <summary>Whether a choice is one of the tints (not Scarlett's own, the Theme entry or anything unknown).</summary>
        public static bool IsTint(string? id) => id != null && id != Scarlett && Array.IndexOf(Ids, id) >= 0;

        /// <summary>
        /// Whether a theme gives a background of its own: it sets a token of the family to something other than Scarlett's
        /// own value. A theme based on Scarlett Default carries all of Default's values, and one may set a token to the
        /// value it already has; neither is a background of its own, so neither adds a Theme entry that looks just like
        /// Scarlett's.
        /// </summary>
        public static bool Gives(IReadOnlyDictionary<string, uint> themeColors)
        {
            var own = Family(Scarlett);
            foreach (var name in Tokens)
                if (themeColors.TryGetValue(name, out uint argb) && argb != own[name]) return true;
            return false;
        }

        /// <summary>
        /// The family a choice sets, by token name: the tint's (with its brighter outlines), or Scarlett's own for
        /// <see cref="Scarlett"/> and anything unknown (the Theme entry included: the theme's own are <see cref="ThemeFamily"/>).
        /// </summary>
        public static IReadOnlyDictionary<string, uint> Family(string? id)
        {
            foreach (var (swatch, baseRgb) in Swatches)
                if (swatch == id) return Tinted(baseRgb, IsTint(id) ? TintSteps : Steps);
            return Tinted(Swatches[0].Base, Steps);
        }

        /// <summary>The family a theme gives: its own value for each token it sets, Scarlett's for the rest.</summary>
        public static IReadOnlyDictionary<string, uint> ThemeFamily(IReadOnlyDictionary<string, uint> themeColors)
        {
            var family = Tinted(Swatches[0].Base, Steps);
            foreach (var name in Tokens)
                if (themeColors.TryGetValue(name, out uint argb)) family[name] = argb;
            return family;
        }

        /// <summary>
        /// <paramref name="steps"/> (Scarlett's own, or a tint's) tinted by <paramref name="baseRgb"/>: how far each of its
        /// channels sits from its own grey (the average of the three) is added to each step, scaled by how bright the step
        /// is next to the base. A step keeps its grey, so its brightness; darker steps get less of the tint than lighter
        /// ones, as they would in light. A grey base gives the steps exactly.
        /// </summary>
        private static Dictionary<string, uint> Tinted(uint baseRgb, uint[] steps)
        {
            double r = (baseRgb >> 16) & 0xFF, g = (baseRgb >> 8) & 0xFF, b = baseRgb & 0xFF;
            double grey = (r + g + b) / 3;
            var family = new Dictionary<string, uint>(StringComparer.Ordinal);
            for (int i = 0; i < Tokens.Count; i++)
            {
                double sr = (steps[i] >> 16) & 0xFF, sg = (steps[i] >> 8) & 0xFF, sb = steps[i] & 0xFF, scale = (sr + sg + sb) / 3 / grey;
                family[Tokens[i]] = 0xFF000000 | Channel(sr + (r - grey) * scale) << 16 | Channel(sg + (g - grey) * scale) << 8 | Channel(sb + (b - grey) * scale);
            }
            return family;
        }

        private static uint Channel(double v) => (uint)Math.Clamp(Math.Round(v), 0, 255);
    }
}
