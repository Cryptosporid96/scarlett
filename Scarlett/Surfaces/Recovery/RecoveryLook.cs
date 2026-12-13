using System.Collections.Generic;

namespace Scarlett.Surfaces.Recovery
{
    /// <summary>
    /// The few values Scarlett's own recovery screens are drawn with (docs/theme-packages.md, section 5): safe mode's
    /// page, the recovery panel, the Keep theme prompt, and the theme preview's bar and dialog. They are compiled here and
    /// never read from the token statics a theme sets, so no theme can make these screens unreadable. Each colour and size
    /// a token has is Scarlett Default's compiled value of that token (<see cref="Tokens"/>), which a test holds to the
    /// Theming code. Colours are ARGB. Free of WinUI.
    /// </summary>
    internal static class RecoveryLook
    {
        public const uint Background = 0xFF0A0A0A, Surface = 0xFF1C1C1C, SurfaceRaised = 0xFF282828, SurfaceFocused = 0xFF3A3A3A,
            Text = 0xFFFFFFFF, TextSecondary = 0xFFC5C5C5, FocusRing = 0xFFFFFFFF, Shade = 0xFF000000;

        /// <summary>How opaque the shade behind the recovery panel is (Opacity.Scrim).</summary>
        public const byte ScrimAlpha = 0x99;

        public const double TitleSize = 24, BodySize = 15, ButtonSize = 16, DetailSize = 14;

        public const double CardRadius = 10, ButtonRadius = 8, FocusRingWidth = 2;

        /// <summary>The card's width, and the space around and between its pieces.</summary>
        public const double CardWidth = 560, Padding = 32, Gap = 12;

        /// <summary>The theme preview's bar along the top edge: its height, and the space at its two ends.</summary>
        public const double BarHeight = 44, BarPadding = 24;

        /// <summary>Each value and the Theming token whose compiled value it is, as "Class.Property".</summary>
        public static readonly IReadOnlyList<(string Token, double Value)> Tokens = new (string, double)[]
        {
            ("Palette.Background", Background), ("Palette.Surface", Surface), ("Palette.SurfaceRaised", SurfaceRaised),
            ("Palette.SurfaceFocused", SurfaceFocused), ("Palette.Text", Text), ("Palette.TextSecondary", TextSecondary),
            ("Palette.FocusRing", FocusRing), ("Palette.Shade", Shade),
            ("TypeRamp.TitleLarge", TitleSize), ("TypeRamp.BodyLarge", BodySize), ("TypeRamp.Subtitle", ButtonSize), ("TypeRamp.Body", DetailSize),
            ("Shape.RadiusLarge", CardRadius), ("Shape.RadiusMedium", ButtonRadius), ("Shape.FocusRingWidth", FocusRingWidth),
        };
    }
}
