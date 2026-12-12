using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Scarlett.Theming
{
    /// <summary>
    /// The few token values XAML reaches through {StaticResource}: style setters and shared resources, where x:Bind
    /// can't be used. Installed into the application's resources at startup, before any page is parsed.
    /// Everything else in XAML uses x:Bind to <see cref="Palette"/>, <see cref="TypeRamp"/> and <see cref="Shape"/>.
    /// scripts/check-tokens.py checks that every {StaticResource} key a page uses is defined here or in that page.
    ///
    /// The accent and highlight brushes are shared: one brush each, whose color follows <see cref="Palette.Changed"/>,
    /// so everything drawn with them (XAML through {StaticResource}, code through <see cref="Palette.AccentBrush"/> and
    /// the like) changes at once when the user picks another color.
    /// </summary>
    internal static class TokenResources
    {
        internal const string AccentBrushKey = "TokenAccentBrush", AccentMutedBrushKey = "TokenAccentMutedBrush",
            AccentDimBrushKey = "TokenAccentDimBrush", FocusRingBrushKey = "TokenFocusRingBrush";

        private static ResourceDictionary? _resources;

        /// <summary>
        /// Puts the values in <paramref name="resources"/>: at start-up, and again by a live rebuild once a new theme's
        /// values are in the statics, before the new shell is built. Again, the four shared brushes are kept (only their
        /// colours follow), since screens outside the shell hold them, and they aren't subscribed twice.
        /// </summary>
        internal static void Install(ResourceDictionary resources)
        {
            bool again = _resources == resources;
            _resources = resources;

            // Brushes
            resources["Muted"] = Palette.Paint(Palette.TextSecondary);
            resources["GlyphStroke"] = Palette.Paint(Palette.LightAt(Opacity.Glyph));
            resources["TokenTextBrush"] = Palette.Paint(Palette.Text);
            resources["TokenHairlineBrush"] = Palette.Paint(Palette.LightAt(Opacity.Hairline));

            // Shared brushes that follow the color choices
            if (again) Follow();
            else
            {
                resources[AccentBrushKey] = Palette.Paint(Palette.Accent);
                resources[AccentMutedBrushKey] = Palette.Paint(Palette.AccentMuted);
                resources[AccentDimBrushKey] = Palette.Paint(Palette.AccentDim);
                resources[FocusRingBrushKey] = Palette.Paint(Palette.FocusRing);
                Palette.Changed += Follow;
            }

            // Type sizes
            resources["TokenCaption"] = TypeRamp.Caption;
            resources["TokenBodySmall"] = TypeRamp.BodySmall;

            // Corners
            resources["TokenCornerSmall"] = Shape.CornerSmall;
            resources["RoundGlyphCorner"] = Shape.PillCorner(22);   // the 22 × 22 round button glyph
            resources["IconButtonCorner"] = Shape.PillCorner(36);   // the 36 × 36 icon button
        }

        /// <summary>One of the shared brushes above. UI thread only.</summary>
        internal static SolidColorBrush Shared(string key) => (SolidColorBrush)_resources![key];

        // Palette.Changed is raised on the UI thread (Appearance), where the brushes live.
        private static void Follow()
        {
            Shared(AccentBrushKey).Color = Palette.Accent;
            Shared(AccentMutedBrushKey).Color = Palette.AccentMuted;
            Shared(AccentDimBrushKey).Color = Palette.AccentDim;
            Shared(FocusRingBrushKey).Color = Palette.FocusRing;
        }
    }
}
