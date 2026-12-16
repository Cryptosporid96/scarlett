using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System;
using Windows.UI;
using Windows.UI.Text;

// Scarlett's design tokens: every type size, radius, timing and component measurement the launcher draws with.
// The colors are in Palette.cs; type sizes, radii, timings and the in-game menu's measurements are in SharedTokens.cs.
// The Command Center widget compiles both.
// These hold Scarlett Default's values. Themes (docs/modular-architecture.md, phase 5) load their own values into
// the same properties before the shell is built; nothing outside this folder writes a color or size literal
// (scripts/check-tokens.py enforces that). Names follow docs/design-tokens.md.
//
// The classes are public so XAML can reach them with x:Bind, e.g.
//   Background="{x:Bind t:Palette.Paint(t:Palette.Surface)}"
//   Color="{x:Bind t:Palette.Alpha(t:Palette.Background, 224)}"
//   FontSize="{x:Bind t:TypeRamp.Body}"  CornerRadius="{x:Bind t:Shape.CornerMedium}"
// with xmlns:t="using:Scarlett.Theming".
namespace Scarlett.Theming
{
    /// <summary>Brushes for the colors in Palette.cs (kept here because they're WinUI types; the widget has its own).</summary>
    public static partial class Palette
    {
        /// <summary>A new brush of the color (brushes aren't shared, so code that changes a brush changes only its own).</summary>
        public static SolidColorBrush Paint(Color color) => new(color);
        /// <summary>A new brush of the color at the given opacity.</summary>
        public static SolidColorBrush PaintAlpha(Color color, int alpha) => new(Alpha(color, alpha));

        /// <summary>
        /// One brush per color, shared, for templates that only ever draw with it (a cover grid's tiles): a tile made again
        /// for another game takes the same brush instead of a new one each time, at every step through the grid. Never
        /// change a shared brush; use <see cref="Paint"/> for a brush of your own. Kept by color value, so a theme's new
        /// color gets a brush of its own, and per UI thread, as brushes belong to the thread that made them.
        /// </summary>
        public static SolidColorBrush SharedPaint(Color color)
        {
            var brushes = _sharedBrushes ??= new();
            if (!brushes.TryGetValue(color, out var brush)) brushes[color] = brush = new SolidColorBrush(color);
            return brush;
        }

        /// <summary>A shared brush (<see cref="SharedPaint"/>) of the color at the given opacity.</summary>
        public static SolidColorBrush SharedPaintAlpha(Color color, int alpha) => SharedPaint(Alpha(color, alpha));

        [ThreadStatic] private static System.Collections.Generic.Dictionary<Color, SolidColorBrush>? _sharedBrushes;

        /// <summary>The transparent color, for gradient ends and "no fill". Not a theme token.</summary>
        public static Color Clear => Microsoft.UI.Colors.Transparent;

        // Shared brushes that follow the accent and highlight choices: every element that uses one changes the moment the
        // choice does (TokenResources keeps their colors current). Brushes belong to the UI thread that made them, so
        // these are for Scarlett's main window only; windows on other threads, and GDI+ surfaces, read the colors and
        // listen to Palette.Changed instead.
        /// <summary>Follows <see cref="Accent"/>.</summary>
        public static SolidColorBrush AccentBrush => TokenResources.Shared(TokenResources.AccentBrushKey);
        /// <summary>Follows <see cref="AccentMuted"/>.</summary>
        public static SolidColorBrush AccentMutedBrush => TokenResources.Shared(TokenResources.AccentMutedBrushKey);
        /// <summary>Follows <see cref="AccentDim"/>.</summary>
        public static SolidColorBrush AccentDimBrush => TokenResources.Shared(TokenResources.AccentDimBrushKey);
        /// <summary>Follows <see cref="FocusRing"/>: the highlight.</summary>
        public static SolidColorBrush FocusRingBrush => TokenResources.Shared(TokenResources.FocusRingBrushKey);

        /// <summary>
        /// Raises <see cref="Changed"/> after a live rebuild gave the background family other colours (a background
        /// choice or another theme, applied by PackageTokens): anything that keeps its own copy of a color reads it again.
        /// </summary>
        internal static void BackgroundChanged() => Changed?.Invoke();
    }

    /// <summary>Type weights and the GDI+ font (sizes are in SharedTokens.cs).</summary>
    public static partial class TypeRamp
    {
        public static FontWeight Regular { get; internal set; } = Microsoft.UI.Text.FontWeights.Normal;
        public static FontWeight Medium { get; internal set; } = Microsoft.UI.Text.FontWeights.Medium;
        public static FontWeight SemiBold { get; internal set; } = Microsoft.UI.Text.FontWeights.SemiBold;
        public static FontWeight Bold { get; internal set; } = Microsoft.UI.Text.FontWeights.Bold;
        /// <summary>Large titles (hero, game page).</summary>
        public static FontWeight DisplayWeight { get; internal set; } = Microsoft.UI.Text.FontWeights.ExtraBold;

        /// <summary>Font for surfaces drawn with GDI+ (HUD, desktop-controls overlay, cartridge art): Windows 11's
        /// Segoe UI Variable, which WinUI text uses too, or Segoe UI where it isn't installed.</summary>
        public static string GdiFamily
        {
            get => _gdiFamily ??= GdiInstalled("Segoe UI Variable Text", "Segoe UI");
            internal set => _gdiFamily = value;
        }
        public static string GdiFamilySemibold
        {
            get => _gdiFamilySemibold ??= GdiInstalled("Segoe UI Variable Text Semibold", "Segoe UI Semibold");
            internal set => _gdiFamilySemibold = value;
        }
        private static string? _gdiFamily, _gdiFamilySemibold;

        // GDI+ quietly draws a missing family in Microsoft Sans Serif, so check first. Looked up on first use, not at
        // start: listing the installed fonts takes a moment, and only the HUD and overlays need it.
        private static string GdiInstalled(string family, string fallback)
        {
            try
            {
                using var fonts = new System.Drawing.Text.InstalledFontCollection();
                foreach (var f in fonts.Families)
                    if (string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase)) return family;
            }
            catch (Exception) { }
            return fallback;
        }
    }

    /// <summary>XAML forms of the radii and ring widths in SharedTokens.cs.</summary>
    public static partial class Shape
    {
        public static CornerRadius CornerSmall => new(RadiusSmall);
        public static CornerRadius CornerMedium => new(RadiusMedium);
        public static CornerRadius CornerLarge => new(RadiusLarge);
        public static CornerRadius CornerXL => new(RadiusXL);
        public static CornerRadius CornerXXL => new(RadiusXXL);
        public static CornerRadius CornerFocusRing => new(FocusRingRadius);

        /// <summary>Fully rounded ends for an element of this height (or a circle of this diameter).</summary>
        public static CornerRadius PillCorner(double height) => new(height / 2);
        public static Thickness FocusRingThickness => new(FocusRingWidth);
        public static Thickness FocusRingThicknessLarge => new(FocusRingWidthLarge);
    }

    /// <summary>Blur and glow amounts.</summary>
    public static class Effects
    {
        public static int MenuBlurRadius { get; internal set; } = 3;
        public static int MenuRecordedBlurRadius { get; internal set; } = 1;
        public static double HeroFrost { get; internal set; } = 0.5;
        public static double CardGlowResting { get; internal set; } = 0.5;
        public static double CardGlowFocused { get; internal set; } = 1;
        public static double HomeRowGlow { get; internal set; } = 1;
    }

    /// <summary>Measurements of shared components. Margins and padding elsewhere stay in place until layouts take them
    /// over (phase 4); these are the ones the smart primitives will expose as parameters.</summary>
    public static partial class Metrics
    {
        public static class HomeRow
        {
            public static double FocusHeight { get; internal set; } = 210;
            public static double WideTileHeight { get; internal set; } = 126;
            public static double TileSquare { get; internal set; } = 150;
            public static double PortraitTileHeight { get; internal set; } = 180;
            public static double TileGap { get; internal set; } = 14;
            public static double RowLeft { get; internal set; } = 64;
            public static double RingPad { get; internal set; } = 6;
            public static double CartridgeLift { get; internal set; } = 2;
            /// <summary>Gap between Quick Resume groups.</summary>
            public static double GroupGap { get; internal set; } = 44;
        }

        public static class Shelf
        {
            public static double TileWidth { get; internal set; } = 230;
            public static double TileHeight { get; internal set; } = 129;
            public static double CoverWidth { get; internal set; } = 158;
            public static double CoverHeight { get; internal set; } = 237;
            public static double TileGap { get; internal set; } = 7;
            public static double Bleed { get; internal set; } = 32;
            public static double GlowTop { get; internal set; } = 14;
            public static double GlowBottom { get; internal set; } = 40;
        }

        public static class CoverGrid
        {
            public static double CardInsets { get; internal set; } = 12;
            public static double SideBleed { get; internal set; } = 28;
            public static double TopBleed { get; internal set; } = 12;
            /// <summary>The narrowest a cell gets (the cells share the row's width): covers and icon tiles alike.</summary>
            public static double TileMinWidth { get; internal set; } = 150;
            /// <summary>An icon tile's icon (a collection shown as icons, Library → Apps).</summary>
            public static double IconSize { get; internal set; } = 96;
            /// <summary>An icon tile's cell: the icon with the name under it, and room around them for the focus ring.</summary>
            public static double IconTileHeight { get; internal set; } = 160;
            /// <summary>A captioned tile's caption under its art (Settings → Browse themes): the name and a quiet line under it.</summary>
            public static double CaptionHeight { get; internal set; } = 52;
        }

        /// <summary>A button hint that can be clicked (a panel's B hint, Controls/PadPanel.cs): the room around its glyph and
        /// label that takes the click and shows the hover, drawn out into the hint row's spacing so nothing moves.</summary>
        public static class Hint
        {
            public static double ChipPadding { get; internal set; } = 8;
            public static Thickness ChipInset => new(ChipPadding, ChipPadding / 2, ChipPadding, ChipPadding / 2);
            public static Thickness ChipOutset => new(-ChipPadding, -ChipPadding / 2, -ChipPadding, -ChipPadding / 2);
        }

        public static class List
        {
            public static double RowHeight { get; internal set; } = 52;
            public static double HeaderHeight { get; internal set; } = 44;
            public static double IndentWidth { get; internal set; } = 30;
            /// <summary>
            /// A row's program icon (a file's or app's own icon, as the add picker shows them), square. Not open to themes
            /// (no list.* token for it in the catalog).
            /// </summary>
            public static double IconSize { get; internal set; } = 32;
        }

        public static class Settings
        {
            public static double RailPlainRow { get; internal set; } = 52;
            public static double RailSummaryRow { get; internal set; } = 50;
            public static double RailMinRow { get; internal set; } = 36;
            public static double RailMaxRow { get; internal set; } = 54;
            public static double HubCompactRow { get; internal set; } = 150;
        }

        public static class LibraryRail
        {
            public static double Row { get; internal set; } = 42;
            public static double Gap { get; internal set; } = 6;
            public static double Header { get; internal set; } = 34;
        }

        public static class AchievementPopup
        {
            public static double Edge { get; internal set; } = 28;
            public static double Side { get; internal set; } = 24;
        }

        /// <summary>
        /// The room the shell's frame takes above and below the Library, Game Pass, Store and Friends: Scarlett Default's
        /// header is at the top and its hints at the bottom. A theme that moves them sets these, so the tabs it doesn't lay
        /// out itself still clear them.
        /// </summary>
        public static class Shell
        {
            public static double ContentTop { get; internal set; } = 76;
            public static double ContentBottom { get; internal set; } = 52;

            /// <summary>A blade's width, for a frame whose tab strip folds the tabs into blades (Controls/TabBlades.cs).</summary>
            public static double BladeWidth { get; internal set; } = 64;

            /// <summary>How far a blade's edge facing the open panel bows toward it at mid-height.</summary>
            public static double BladeCurve { get; internal set; } = 14;
        }

        /// <summary>
        /// The game page's Performance strip (Surfaces/GamePage/GamePageSurface.Performance.cs): its tiles' height, the
        /// widest a tile gets, the gap between tiles, and how much wider than the others the "Make one" tile is. Not open
        /// to themes (no gamepage.* tokens in the catalog).
        /// </summary>
        public static class GamePage
        {
            public static double StripTileHeight { get; internal set; } = 74;
            public static double StripTileMaxWidth { get; internal set; } = 156;
            public static double StripTileGap { get; internal set; } = 10;
            public static double StripWideShare { get; internal set; } = 0.8;
            /// <summary>
            /// A page shorter than this (the Ally's 720) gives the strip room from the description and the media while it
            /// shows: the description this tall, the media thumbnails at this share of their size.
            /// </summary>
            public static double ShortPageHeight { get; internal set; } = 780;
            public static double ShortDescriptionHeight { get; internal set; } = 86;
            public static double ShortMediaScale { get; internal set; } = 0.78;
        }

        public static class KeyPicker
        {
            public static double KeySize { get; internal set; } = 58;
            public static double Gap { get; internal set; } = 6;
        }
    }
}
