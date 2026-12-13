#nullable disable
using System;
using Windows.UI;
using Windows.UI.ViewManagement;

// Scarlett's colors. This file uses only Windows.UI types (no WinUI or UWP XAML) and C# 8, so the Command Center widget
// (a UWP app inside Game Bar) compiles the same file and can't drift from Scarlett. Brush helpers live in Tokens.cs.
//
// The values follow Windows' own dark theme (WinUI's theme resources, which Game Bar and the Xbox full screen
// experience are built on): neutral greys, and the Windows accent color instead of a green of Scarlett's own.
// docs/design-tokens.md lists where each value comes from.
namespace Scarlett.Theming
{
    /// <summary>Colors. A token is a color; each use says how opaque it is (<see cref="Alpha"/>, <see cref="Opacity"/>).</summary>
    public static partial class Palette
    {
        // Backgrounds and surfaces
        /// <summary>App background behind every screen; also the fades over hero art. Windows: SolidBackgroundFillColorBaseAlt.</summary>
        public static Color Background { get; internal set; } = Rgb(0x0A0A0A);
        /// <summary>Home backdrop when the game has no hero art. Windows: SolidBackgroundFillColorSecondary.</summary>
        public static Color BackgroundPlain { get; internal set; } = Rgb(0x1C1C1C);
        /// <summary>The colour laid over the blurred game art behind Game Pass and the Store (AmbientBackdrop).</summary>
        public static Color ArtWash { get; internal set; } = Rgb(0x16181A);
        /// <summary>Darker than <see cref="Surface"/>: Settings preview pane, Quick Resume dock.</summary>
        public static Color SurfaceSunken { get; internal set; } = Rgb(0x131313);
        /// <summary>Side panels, Settings, cards, notifications, the welcome tour card. Windows: SolidBackgroundFillColorSecondary.</summary>
        public static Color Surface { get; internal set; } = Rgb(0x1C1C1C);
        /// <summary>Dialogs and controls in the in-game menu, Friends detail, the achievement pop-up well.
        /// Windows: SolidBackgroundFillColorTertiary.</summary>
        public static Color SurfaceRaised { get; internal set; } = Rgb(0x282828);
        /// <summary>Solid fill of a focused row in Settings and the controller editors. Windows: LayerFillColorDefault's color.</summary>
        public static Color SurfaceFocused { get; internal set; } = Rgb(0x3A3A3A);
        /// <summary>Game tile before its artwork loads. Windows: SolidBackgroundFillColorQuarternary.</summary>
        public static Color ArtPlaceholder { get; internal set; } = Rgb(0x2C2C2C);
        /// <summary>Game Bar's widget title bar in its dark theme, as measured on a ROG Xbox Ally X. The Command Center widget's
        /// background, so Game Bar's frame and the widget read as one panel (Game Bar draws next to nothing behind a widget).</summary>
        public static Color GameBarChrome { get; internal set; } = Rgb(0x25282C);

        // Lines
        /// <summary>Windows: DividerStrokeColorDefault (white at 0x15) over <see cref="Surface"/>.</summary>
        public static Color Divider { get; internal set; } = Rgb(0x2E2E2E);
        /// <summary>Card and window outlines.</summary>
        public static Color Border { get; internal set; } = Rgb(0x4A4A4A);

        // Text
        /// <summary>Primary text and icons. Windows: TextFillColorPrimary.</summary>
        public static Color Text { get; internal set; } = Rgb(0xFFFFFF);
        /// <summary>Text on artwork and cards.</summary>
        public static Color TextStrong { get; internal set; } = Rgb(0xE6E6E6);
        /// <summary>Long text: descriptions, tour body, game menu status.</summary>
        public static Color TextBody { get; internal set; } = Rgb(0xDCDCDC);
        /// <summary>Secondary text (what the XAML resource Muted was). Windows: TextFillColorSecondary (white at 0xC5).</summary>
        public static Color TextSecondary { get; internal set; } = Rgb(0xC5C5C5);
        /// <summary>Hints, button glyph labels, section labels.</summary>
        public static Color TextTertiary { get; internal set; } = Rgb(0xA9A9A9);
        /// <summary>Section headings in the in-game menu, steppers, Coming soon. Close to Windows' TextFillColorTertiary.</summary>
        public static Color TextDim { get; internal set; } = Rgb(0x969696);
        /// <summary>Text on light fills: selected rows, light buttons.</summary>
        public static Color TextOnLight { get; internal set; } = Rgb(0x111111);
        /// <summary>Text and icons on accent fills. Windows: TextOnAccentFillColorPrimary.</summary>
        public static Color TextOnAccent { get; internal set; } = Rgb(0x000000);

        // Overlays: use with an Opacity step (or a gradient stop's own opacity) through Alpha, LightAt or ShadeAt.
        /// <summary>White at low opacity: control fills, hairlines, progress tracks.</summary>
        public static Color OverlayLight { get; internal set; } = Rgb(0xFFFFFF);
        /// <summary>Black at partial opacity: scrims, badges and pills on art, art gradients.</summary>
        public static Color Shade { get; internal set; } = Rgb(0x000000);
        /// <summary>Opaque black: sleep veil, media viewer, shadows.</summary>
        public static Color Black { get; internal set; } = Rgb(0x000000);

        // Focus
        /// <summary>The highlight: the ring around whatever has focus. White by default, like Windows' FocusStrokeColorOuter;
        /// the user can pick the accent or a swatch instead (ApplyChoices).</summary>
        public static Color FocusRing { get; internal set; } = Rgb(0xFFFFFF);
        /// <summary>The fill behind a focused list row.</summary>
        public static Color FocusFill { get; internal set; } = Argb(0x26FFFFFF);

        // Accent and states. The accent is the user's choice in Settings → Appearance → Colors (ApplyChoices): by default the
        // one picked in Windows (Settings → Personalization → Colors), in the shades Windows' dark theme uses, or one of
        // the AccentSwatches. Scarlett's own greens are the fallback when Windows can't say.
        /// <summary>Running state, selection, toggles, progress, update dot. Windows: SystemAccentColorLight2
        /// (AccentFillColorDefault in the dark theme).</summary>
        public static Color Accent { get; internal set; } = WindowsAccent(UIColorType.AccentLight2, 0x84E08C);
        /// <summary>Accent on a value that is not focused; the sleep screen's accent. Windows: SystemAccentColorLight1.</summary>
        public static Color AccentMuted { get; internal set; } = WindowsAccent(UIColorType.AccentLight1, 0x73BD83);
        /// <summary>Accent on a dim screen (sleep and download progress). Windows: SystemAccentColorDark1.</summary>
        public static Color AccentDim { get; internal set; } = WindowsAccent(UIColorType.AccentDark1, 0x3C9A4A);
        /// <summary>Xbox's brand green: Game Pass actions. A theme token (xboxGreen), though Scarlett Default keeps the brand's.</summary>
        public static Color XboxGreen { get; internal set; } = Rgb(0x107C10);
        /// <summary>Play button fill.</summary>
        public static Color ButtonPrimary { get; internal set; } = Rgb(0xF2F2F2);
        /// <summary>Light fill of a selected tab, menu option, segment or switch knob.</summary>
        public static Color Selection { get; internal set; } = Rgb(0xEDEDED);
        /// <summary>Fill of destructive actions (close game, force close), an error notification's edge. Windows: the title bar's close button red.</summary>
        public static Color Danger { get; internal set; } = Rgb(0xC42B1C);
        /// <summary>Failure message text, an error notification's words. Windows: SystemFillColorCritical.</summary>
        public static Color DangerText { get; internal set; } = Rgb(0xFF99A4);
        /// <summary>Windows: SystemFillColorCaution.</summary>
        public static Color Warning { get; internal set; } = Rgb(0xFCE100);
        /// <summary>Sale and achievement chips; the HUD's yellow. (Not the highlight: that is <see cref="FocusRing"/>.)</summary>
        public static Color Callout { get; internal set; } = Rgb(0xFACC15);

        /// <summary>Store colors on the game page. Fixed: themes don't change them, so a store stays recognizable.</summary>
        public static class Store
        {
            public static Color Steam { get; } = Rgb(0x66C0F4);
            public static Color Xbox { get; } = Rgb(0x3CB043);
            public static Color Gog { get; } = Rgb(0xB388FF);
            public static Color Epic { get; } = Rgb(0xE5E5E5);
        }

        /// <summary>Initials background for friends without a picture. Identity colors: each friend keeps theirs.</summary>
        public static Color[] Avatars { get; internal set; } =
            { Rgb(0x6F5BD6), Rgb(0x3E8E5E), Rgb(0xB0563E), Rgb(0x2F6F8F), Rgb(0x8F6A2F), Rgb(0x7A3E6E) };

        /// <summary>Performance HUD metric colors: one per graph, so they stay apart (it also uses Accent, Callout,
        /// white at 0xB0 and black at 0x96).</summary>
        public static class Hud
        {
            public static Color Blue { get; internal set; } = Rgb(0x60A5FA);
            public static Color Pink { get; internal set; } = Rgb(0xF472B6);
            public static Color Orange { get; internal set; } = Rgb(0xFB923C);
            public static Color Purple { get; internal set; } = Rgb(0xC084FC);
            public static Color Slate { get; internal set; } = Rgb(0x94A3B8);
        }

        /// <summary>The sleep and download screen's deliberately dim greys, brightest first, and its accents.</summary>
        public static class Sleep
        {
            public static Color Pale { get; internal set; } = Rgb(0xE2E2E2);
            public static Color Light { get; internal set; } = Rgb(0xD9D9D9);
            public static Color Title { get; internal set; } = Rgb(0xBBBBBB);
            public static Color GlowEnd { get; internal set; } = Rgb(0xA1A1A1);
            public static Color Hint { get; internal set; } = Rgb(0x919191);
            public static Color JobTitle { get; internal set; } = Rgb(0x8D8D8D);
            public static Color Status { get; internal set; } = Rgb(0x7C7C7C);
            public static Color Track { get; internal set; } = Rgb(0x727272);
            public static Color Faint { get; internal set; } = Rgb(0x5C5C5C);
            public static Color Accent => AccentMuted;
            public static Color Progress => AccentDim;
        }

        /// <summary>Line drawings of controllers and devices.</summary>
        public static class Illustration
        {
            public static Color Glass { get; internal set; } = Rgb(0x0C0C0C);
            public static Color Body { get; internal set; } = Rgb(0x161616);
            public static Color Idle { get; internal set; } = Rgb(0x1F1F1F);
            public static Color Mapped { get; internal set; } = Rgb(0x3A3A3A);
            public static Color Detail { get; internal set; } = Rgb(0x787878);
            public static Color Label { get; internal set; } = Rgb(0x919191);
            public static Color Line { get; internal set; } = Rgb(0xC1C1C1);
            public static Color Bright { get; internal set; } = Rgb(0xEAEAEA);
        }

        /// <summary>Onboarding background gradient, top to bottom: neutral, with a trace of the accent at the bottom.</summary>
        public static class Onboarding
        {
            public static Color GradientStart { get; internal set; } = Rgb(0x131313);
            public static Color GradientMiddle { get; internal set; } = Rgb(0x1C1C1C);
            public static Color GradientEnd => Mix(Rgb(0x2C2C2C), AccentDim, 0.15);
        }

        // The user's choices (ScarlettSettingsData.AccentColor and HighlightColor)
        /// <summary>The accent choice that follows Windows' accent color (the default).</summary>
        public const string WindowsAccentChoice = "windows";
        /// <summary>Highlight choices besides a swatch: white (the default) and the accent.</summary>
        public const string WhiteHighlight = "white", AccentHighlight = "accent";

        /// <summary>The colors offered for the accent and the highlight, in the order Settings shows them. Ids are saved:
        /// never rename one. Scarlett green keeps Scarlett's old greens; the others are Windows accent colors.</summary>
        public static readonly AccentSwatch[] AccentSwatches =
        {
            new AccentSwatch("scarlett-green", Rgb(0x84E08C), Rgb(0x73BD83), Rgb(0x3C9A4A)),
            AccentSwatch.FromBase("xbox-green", 0x107C10),
            AccentSwatch.FromBase("blue", 0x0078D4),
            AccentSwatch.FromBase("teal", 0x00B7C3),
            AccentSwatch.FromBase("purple", 0x8764B8),
            AccentSwatch.FromBase("pink", 0xE3008C),
            AccentSwatch.FromBase("red", 0xE81123),
            AccentSwatch.FromBase("orange", 0xF7630C),
        };

        /// <summary>The swatch with this id, or null.</summary>
        public static AccentSwatch FindSwatch(string id)
        {
            foreach (var swatch in AccentSwatches)
                if (swatch.Id == id) return swatch;
            return null;
        }

        /// <summary>Raised after <see cref="ApplyChoices"/> changed the accent or the highlight, or a background choice the
        /// background family (Scarlett only), on the caller's thread.</summary>
        public static event Action Changed;

        /// <summary>
        /// Sets <see cref="Accent"/>, <see cref="AccentMuted"/>, <see cref="AccentDim"/> and <see cref="FocusRing"/> from the
        /// saved choices: <paramref name="accent"/> is <see cref="WindowsAccentChoice"/> or a swatch id (anything else
        /// counts as Windows), <paramref name="highlight"/> is <see cref="WhiteHighlight"/>, <see cref="AccentHighlight"/>
        /// or a swatch id (anything else counts as white). Windows' accent is read again, so this also picks up a change
        /// made in Windows.
        /// </summary>
        public static void ApplyChoices(string accent, string highlight)
        {
            Resolve(accent, highlight, out Color light2, out Color light1, out Color dark1, out Color ring);
            SetAccentColors(light2, light1, dark1, ring);
        }

        /// <summary>
        /// Sets <see cref="Accent"/>, <see cref="AccentMuted"/>, <see cref="AccentDim"/> and <see cref="FocusRing"/> to
        /// these colors and raises <see cref="Changed"/> when any of them changed: the one path the accent family and the
        /// highlight change by while Scarlett runs (the player's choices, and a theme's values over them).
        /// </summary>
        internal static void SetAccentColors(Color accent, Color muted, Color dim, Color ring)
        {
            bool changed = !Accent.Equals(accent) || !AccentMuted.Equals(muted) || !AccentDim.Equals(dim) || !FocusRing.Equals(ring);
            Accent = accent;
            AccentMuted = muted;
            AccentDim = dim;
            FocusRing = ring;
            if (changed) Changed?.Invoke();
        }

        /// <summary>The colors a choice gives (as <see cref="ApplyChoices"/> would set them), without applying it: for
        /// previews of a choice not made yet.</summary>
        public static void Resolve(string accent, string highlight, out Color accentColor, out Color muted, out Color dim, out Color ring)
        {
            var swatch = accent == null ? null : FindSwatch(accent);
            accentColor = swatch?.Accent ?? WindowsAccent(UIColorType.AccentLight2, 0x84E08C);
            muted = swatch?.Muted ?? WindowsAccent(UIColorType.AccentLight1, 0x73BD83);
            dim = swatch?.Dim ?? WindowsAccent(UIColorType.AccentDark1, 0x3C9A4A);
            ring = highlight == AccentHighlight ? accentColor
                : highlight != null && FindSwatch(highlight) is AccentSwatch ringSwatch ? ringSwatch.Accent
                : Rgb(0xFFFFFF);
        }

        // Helpers
        /// <summary>The color at the given opacity (0–255), e.g. Alpha(Background, 0xE0) for a gradient stop.</summary>
        public static Color Alpha(Color color, int alpha) => Color.FromArgb((byte)alpha, color.R, color.G, color.B);
        /// <summary><see cref="OverlayLight"/> at an <see cref="Opacity"/> step.</summary>
        public static Color LightAt(int alpha) => Alpha(OverlayLight, alpha);
        /// <summary><see cref="Shade"/> at an <see cref="Opacity"/> step (or a gradient stop's opacity).</summary>
        public static Color ShadeAt(int alpha) => Alpha(Shade, alpha);
        /// <summary>An opaque color <paramref name="amount"/> (0–1) of the way from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static Color Mix(Color from, Color to, double amount) => Color.FromArgb(0xFF,
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));

        internal static Color Rgb(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        internal static Color Argb(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        /// <summary>A shade of the Windows accent color, or <paramref name="fallback"/> when Windows can't say.</summary>
        private static Color WindowsAccent(UIColorType shade, uint fallback)
        {
            try
            {
                Color c = new UISettings().GetColorValue(shade);
                if (c.A != 0) return Color.FromArgb(0xFF, c.R, c.G, c.B);
            }
            catch (Exception) { }
            return Rgb(fallback);
        }
    }

    /// <summary>A color offered for the accent and the highlight, in the three shades the accent is used in.</summary>
    public sealed class AccentSwatch
    {
        /// <summary>Saved in settings: never renamed.</summary>
        public string Id { get; }
        /// <summary>The bright shade: <see cref="Palette.Accent"/>, the highlight ring, and the swatch Settings shows.</summary>
        public Color Accent { get; }
        public Color Muted { get; }
        public Color Dim { get; }

        public AccentSwatch(string id, Color accent, Color muted, Color dim)
        {
            Id = id;
            Accent = accent;
            Muted = muted;
            Dim = dim;
        }

        /// <summary>
        /// The shades of a Windows accent color for a dark background, the way Windows makes SystemAccentColorLight2,
        /// Light1 and Dark1: the same hue at fixed lightness steps, so every swatch reads alike on Scarlett's greys.
        /// </summary>
        public static AccentSwatch FromBase(string id, uint rgb)
        {
            ToHsl(Palette.Rgb(rgb), out double h, out double s, out _);
            s = Math.Min(s, 0.8);
            return new AccentSwatch(id, FromHsl(h, s, 0.72), FromHsl(h, s, 0.6), FromHsl(h, s, 0.4));
        }

        private static void ToHsl(Color c, out double h, out double s, out double l)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2;
            if (max == min) { h = s = 0; return; }
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6;
        }

        private static Color FromHsl(double h, double s, double l)
        {
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            return Color.FromArgb(0xFF, Channel(p, q, h + 1.0 / 3), Channel(p, q, h), Channel(p, q, h - 1.0 / 3));
        }

        private static byte Channel(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            double v = t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
            return (byte)Math.Round(v * 255);
        }
    }

    /// <summary>Opacity steps for <see cref="Palette.OverlayLight"/> and <see cref="Palette.Shade"/> (0–255).
    /// Gradient stops over artwork keep their own opacity instead.</summary>
    public static class Opacity
    {
        // White (OverlayLight)
        public const byte Subtle = 0x14;
        public const byte Hairline = 0x1A;
        public const byte Fill = 0x24;
        public const byte Strong = 0x33;
        public const byte Stronger = 0x40;
        public const byte FocusDim = 0x60;
        public const byte Half = 0x80;
        public const byte Text = 0xB0;
        public const byte Glyph = 0xE6;
        // Black (Shade)
        public const byte Pill = 0x8C;
        public const byte Scrim = 0x99;
        public const byte Badge = 0xD9;
    }
}
