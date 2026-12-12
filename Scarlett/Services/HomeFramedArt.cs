using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Where Home's framed art goes (Blades, HomeSurface.FramedArt.cs): a card across the top of Home under the header,
    /// showing the art whole, as tall as the art's proportions make it but never so tall that the line and buttons under
    /// it run into the row of games, nor taller than <see cref="HeightShare"/> of the screen (an ultrawide display).
    /// </summary>
    internal static class HomeFramedArt
    {
        /// <summary>The card's distance from Home's left and right edges.</summary>
        internal const double Side = 40;
        /// <summary>The card's top: under the header.</summary>
        internal const double Top = 64;
        /// <summary>The logo's inset from the card's left edge, and its foot's distance above the card's bottom.</summary>
        internal const double LogoInset = 24, LogoAbove = 18;
        /// <summary>The gap between the card's bottom and the line under it.</summary>
        internal const double BelowCard = 16;
        /// <summary>
        /// Home's row of games, from the bottom of the screen up to the top of its label: Scarlett Default's home layout
        /// (52 below, the 232 row, 10 between) and the label's line.
        /// </summary>
        internal const double RowRoom = 312;
        /// <summary>The least room left between the buttons and the row's label.</summary>
        internal const double RowGap = 8;
        /// <summary>The most of the screen's height the card takes.</summary>
        internal const double HeightShare = 0.45;
        /// <summary>The card's proportions before its art is open: Steam's library hero, 3840×1240.</summary>
        internal const double DefaultAspect = 3840.0 / 1240;
        /// <summary>How long a new game's art waits for its tint colour before fading in without it (it is sampled once per file).</summary>
        internal const int TintWaitMs = 250;

        /// <summary>
        /// The opacity a new game's slide waits at while its picture loads: XAML draws (and so decodes) nothing at 0, and
        /// this little dark over the last game's art can't be seen.
        /// </summary>
        internal const double PrimedOpacity = 0.01;

        /// <summary>How long a new game's picture is drawn (just visible) before its slide fades in: a 1920-wide decode's time.</summary>
        internal const int DrawWaitMs = 60;

        /// <summary>The longest a new game's picture is waited for (opened) before its slide fades in anyway.</summary>
        internal const int DecodeWaitMs = 1500;
        /// <summary>The tint fades out by this far down Home.</summary>
        internal const double TintReach = 0.75;

        /// <summary>
        /// The card's size for a Home <paramref name="across"/> wide on a screen <paramref name="height"/> tall, for art
        /// shaped <paramref name="aspect"/> (width over height), with <paramref name="under"/> taken by the lines under the
        /// card. A card held shorter than its width would make it keeps the art's shape: it gets narrower, from the left.
        /// </summary>
        internal static (double Width, double Height) Card(double across, double height, double aspect, double under)
        {
            if (!(aspect > 0) || double.IsInfinity(aspect)) aspect = DefaultAspect;
            double width = Math.Max(0, across - 2 * Side);
            double most = Math.Min(height * HeightShare, height - RowRoom - RowGap - under - BelowCard - Top);
            double tall = width / aspect;
            if (tall <= most) return (width, tall);
            tall = Math.Max(0, most);
            return (tall * aspect, tall);
        }

        /// <summary>The logo's widest on the banner (ShellPage.xaml's HeroLogo).</summary>
        internal const double BannerLogoWidth = 420;

        /// <summary>The logo's height on a card <paramref name="cardHeight"/> tall: at most the banner's, and under half the card.</summary>
        internal static double LogoHeight(double banner, double cardHeight) => Math.Min(banner, Math.Max(40, cardHeight * 0.4));

        /// <summary>The logo's widest on a card <paramref name="cardWidth"/> wide: inside the shade on its left.</summary>
        internal static double LogoWidth(double cardWidth) => Math.Min(BannerLogoWidth, Math.Max(120, cardWidth * 0.5));

        /// <summary>How strongly the art's colour tints the background: faint, a little more for art with a strong colour.</summary>
        internal static int TintAlpha(double strength) => (int)Math.Round(56 + 64 * Math.Clamp(strength, 0, 1));
    }
}
