#nullable disable
using System;

// The tokens the Command Center widget shares with Scarlett: type sizes, corner radii and focus ring geometry,
// animation timings, and the in-game menu's measurements (the widget is laid out like the in-game menu). Like
// Palette.cs this file uses only plain .NET types and C# 8, so the widget (a UWP app inside Game Bar) compiles the
// same file. The WinUI forms of these values (CornerRadius, Thickness, FontWeight) are in Tokens.cs.
namespace Scarlett.Theming
{
    /// <summary>Type sizes (effective pixels) and spacing.</summary>
    public static partial class TypeRamp
    {
        public static double Caption { get; internal set; } = 11;
        public static double Label { get; internal set; } = 12;
        public static double BodySmall { get; internal set; } = 13;
        public static double Body { get; internal set; } = 14;
        public static double BodyLarge { get; internal set; } = 15;
        public static double Subtitle { get; internal set; } = 16;
        public static double TitleSmall { get; internal set; } = 18;
        public static double Title { get; internal set; } = 22;
        public static double TitleLarge { get; internal set; } = 24;
        public static double Headline { get; internal set; } = 30;
        /// <summary>A game title that leads a screen but isn't the Home hero: the compact hero, the in-game menu.</summary>
        public static double Spotlight { get; internal set; } = 40;
        public static double Display { get; internal set; } = 34;
        public static double Hero { get; internal set; } = 48;
        public static double HeroLarge { get; internal set; } = 56;

        /// <summary>Letter spacing of the small uppercase section labels (CharacterSpacing units).</summary>
        public static int OverlineSpacing { get; internal set; } = 80;
    }

    /// <summary>Corner radii and focus ring geometry.</summary>
    public static partial class Shape
    {
        public static double RadiusSmall { get; internal set; } = 6;
        public static double RadiusMedium { get; internal set; } = 8;
        public static double RadiusLarge { get; internal set; } = 10;
        public static double RadiusXL { get; internal set; } = 12;
        public static double RadiusXXL { get; internal set; } = 16;

        /// <summary>Gap between an element and the focus ring drawn around it.</summary>
        public static double RingGap { get; internal set; } = 3;
        /// <summary>
        /// Radius of the focus ring around a tile with <see cref="RadiusMedium"/> corners: that radius and the gap, unless
        /// a theme gives it a value of its own.
        /// </summary>
        public static double FocusRingRadius
        {
            get => _focusRingRadius ?? RadiusMedium + RingGap;
            internal set => _focusRingRadius = value;
        }
        private static double? _focusRingRadius;

        /// <summary>
        /// Drops a value a theme gave <see cref="FocusRingRadius"/>, so it is worked out from the corner radius and the gap
        /// again (a live rebuild, before the next theme's values). True when that changed it.
        /// </summary>
        internal static bool DeriveFocusRingRadius()
        {
            if (_focusRingRadius == null) return false;
            double before = FocusRingRadius;
            _focusRingRadius = null;
            return FocusRingRadius != before;
        }
        public static double FocusRingWidth { get; internal set; } = 2;
        /// <summary>Ring width on tiles, the game page and the cartridge ring.</summary>
        public static double FocusRingWidthLarge { get; internal set; } = 3;

        /// <summary>Radius of a focus ring drawn <see cref="RingGap"/> outside an element with this radius.</summary>
        public static double RingAround(double radius) => radius + RingGap;
        /// <summary>Fully rounded ends for an element of this height (or a circle of this diameter).</summary>
        public static double Pill(double height) => height / 2;
    }

    /// <summary>Animation timings. Every duration and speed goes through <see cref="Scale"/>.</summary>
    public static class Motion
    {
        /// <summary>
        /// Multiplies every duration (and divides speeds). 0 = no motion: the theme's <see cref="ThemeScale"/>, or 0 while
        /// Windows' "Animation effects" is off (<see cref="WindowsAnimations"/>).
        /// </summary>
        public static double Scale => WindowsAnimations ? ThemeScale : 0;

        /// <summary>The theme's <c>motionScale</c> token.</summary>
        public static double ThemeScale { get; internal set; } = 1.0;

        /// <summary>
        /// Windows' Settings → Accessibility → Visual effects → Animation effects (Appearance follows it). Off makes
        /// <see cref="Scale"/> 0. Motion set up before a change keeps its timing until it is set up again; what reads
        /// <see cref="Scale"/> as it plays (a <see cref="Controls.FitText"/>) follows <see cref="Changed"/>.
        /// </summary>
        public static bool WindowsAnimations
        {
            get => _windowsAnimations;
            internal set
            {
                if (_windowsAnimations == value) return;
                _windowsAnimations = value;
                Changed?.Invoke();
            }
        }
        private static bool _windowsAnimations = true;

        /// <summary>Raised on the UI thread when <see cref="Scale"/> changes while Scarlett runs (Windows' setting).</summary>
        public static event Action? Changed;

        // The durations' and speeds' values before Scale: what a theme sets (durationQuick … durationSlow in
        // milliseconds; tileSpeed, ringSpeed and scrollSpeed per second).
        public static double QuickMs { get; internal set; } = 90;
        public static double FastMs { get; internal set; } = 150;
        public static double NormalMs { get; internal set; } = 220;
        public static double SlowMs { get; internal set; } = 350;
        public static double TileRate { get; internal set; } = 13;
        public static double RingRate { get; internal set; } = 18;
        public static double ScrollRate { get; internal set; } = 11;
        // A row's words that scroll on focus (Controls.FitText): marqueeDelay and marqueeHold in milliseconds, marqueeSpeed
        // in pixels per second.
        public static double MarqueeDelayMs { get; internal set; } = 1000;
        public static double MarqueeHoldMs { get; internal set; } = 1500;
        public static double MarqueeRate { get; internal set; } = 40;

        public static TimeSpan Quick => Scaled(QuickMs);
        public static TimeSpan Fast => Scaled(FastMs);
        public static TimeSpan Normal => Scaled(NormalMs);
        public static TimeSpan Slow => Scaled(SlowMs);

        /// <summary>Home row tile growth: exponential ease rate per second.</summary>
        public static double TileSpeed => Speed(TileRate);
        /// <summary>Focus ring glide on Home and in grids.</summary>
        public static double RingSpeed => Speed(RingRate);
        public static double ScrollSpeed => Speed(ScrollRate);

        /// <summary>How long words that don't fit wait, once their row has the cursor, before they scroll.</summary>
        public static TimeSpan MarqueeDelay => Scaled(MarqueeDelayMs);
        /// <summary>How long scrolled words hold at their end before they jump back to the start.</summary>
        public static TimeSpan MarqueeHold => Scaled(MarqueeHoldMs);
        /// <summary>How fast words that don't fit scroll, in pixels per second.</summary>
        public static double MarqueeSpeed => Scale <= 0 ? 1000 : Math.Max(1, MarqueeRate) / Scale;

        /// <summary>A choreographed step that keeps its own timing (tab indicator, sleep screen, resume transition).</summary>
        // Never zero: composition animations refuse a zero duration, so reduced motion becomes 1 ms.
        public static TimeSpan Scaled(double milliseconds) => TimeSpan.FromMilliseconds(Math.Max(1, milliseconds * Scale));
        private static double Speed(double perSecond) => Scale <= 0 ? 1000 : perSecond / Scale;
    }

    public static partial class Metrics
    {
        public static class GameMenu
        {
            public static double Pad { get; internal set; } = 40;
            public static double RailWidth { get; internal set; } = 84;
            public static double TopBarHeight { get; internal set; } = 76;
            public static double RailTopLine { get; internal set; } = 68;
            public static double FooterHeight { get; internal set; } = 60;
            public static double SidebarMinWidth { get; internal set; } = 400;
            public static double SidebarMaxWidth { get; internal set; } = 520;
            public static double SidebarInset { get; internal set; } = 18;
            /// <summary>Quick access is a card: how far it sits in from the screen's edges.</summary>
            public static double QuickCardMargin { get; internal set; } = 12;
            public static double ResumeHeight { get; internal set; } = 64;
            /// <summary>The game's art across the top of Quick access's Game tab.</summary>
            public static double QuickBannerHeight { get; internal set; } = 132;
            /// <summary>The picture's height on a row of Quick access's Recent list (16:9), smaller than an Open now row's.</summary>
            public static double QuickRecentThumbHeight { get; internal set; } = 40;
            /// <summary>An app's icon in Quick access: a tile of the Apps row, and the picture of an app's row in its lists.</summary>
            public static double QuickAppIconSize { get; internal set; } = 52;
            /// <summary>A tile of the card's Apps row: its icon over its name, this wide.</summary>
            public static double QuickAppTileWidth { get; internal set; } = 76;
            /// <summary>The round running / suspended mark at the end of a row of Quick access's Open now list.</summary>
            public static double QuickStateMarkSize { get; internal set; } = 10;
            public static double ActionTileHeight { get; internal set; } = 104;
            public static double QuickTileGap { get; internal set; } = 10;
            /// <summary>The card's Wide Power tile: the mode over the watts and their slider (a Normal row of tiles is shorter).</summary>
            public static double QuickPowerTileHeight { get; internal set; } = 140;
            /// <summary>A Wide slider tile's thumb (and the height of its track).</summary>
            public static double QuickSliderKnobSize { get; internal set; } = 14;
            /// <summary>A Wide slider tile's bar, under its thumb.</summary>
            public static double QuickSliderBarHeight { get; internal set; } = 6;
            public static double BoardMinColumn { get; internal set; } = 340;
            public static double BoardMaxColumn { get; internal set; } = 520;
            public static double BoardColumnGap { get; internal set; } = 20;
            public static double BoardCardGap { get; internal set; } = 16;
            public static double CardPadX { get; internal set; } = 16;
            public static double CardPadY { get; internal set; } = 14;
            public static double SettingsDetailHeight { get; internal set; } = 82;
            public static double SettingsTopPad { get; internal set; } = 8;
        }
    }
}
