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
        /// <summary>
        /// The same room when Quick Resume's strip stands above the row in the label's place, until the strip has been
        /// laid out and its top can be measured: 52 below, the 232 row, 10 between, the strip's own 6 below it, and its
        /// cards (a 40 picture in 4 of padding and the focus ring's room, inside 4 of scrolling room).
        /// </summary>
        internal const double RowRoomWithStrip = 52 + 232 + 10 + 6 + 62;
        /// <summary>The least room left between the buttons and the row's label, or the strip in its place.</summary>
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
        /// <paramref name="rowRoom"/> is what the row takes from the bottom of the screen up to the top of what stands
        /// above it: the label (<see cref="RowRoom"/>), or Quick Resume's strip, which is taller (<see cref="RowRoomFor"/>).
        /// </summary>
        internal static (double Width, double Height) Card(double across, double height, double aspect, double under, double rowRoom = RowRoom)
        {
            if (!(aspect > 0) || double.IsInfinity(aspect)) aspect = DefaultAspect;
            double width = Math.Max(0, across - 2 * Side);
            double most = Math.Min(height * HeightShare, height - rowRoom - RowGap - under - BelowCard - Top);
            double tall = width / aspect;
            if (tall <= most) return (width, tall);
            tall = Math.Max(0, most);
            return (tall * aspect, tall);
        }

        /// <summary>
        /// The row's room on a screen <paramref name="height"/> tall. Without the strip, the label's (<see cref="RowRoom"/>).
        /// With it, up to the strip's top where the layout put it (<paramref name="stripTop"/>, from the top of the
        /// screen), or <see cref="RowRoomWithStrip"/> while that isn't known (null, or a value off the screen: the strip
        /// was only just shown). Never less than the label's, so a strip can only make the card shorter.
        /// </summary>
        internal static double RowRoomFor(double height, bool strip, double? stripTop)
        {
            if (!strip) return RowRoom;
            double room = stripTop is { } top && top > 0 && top < height ? height - top : RowRoomWithStrip;
            return Math.Max(RowRoom, room);
        }

        /// <summary>
        /// The card's height under which the lines under it (last played, friends) give way, so the card gets their
        /// room: about where the smallest logo and the source pill above it still fit on the card
        /// (<see cref="LogoAbove"/>, a 40 logo, the pill's 22 and a gap, <see cref="PillInset"/>).
        /// </summary>
        internal const double LinesFloor = 92;
        /// <summary>The least room between the card's top and the source pill on it.</summary>
        internal const double PillInset = 4;

        /// <summary>
        /// Whether the lines under the card give way: the card, fitted with them (<paramref name="cardHeight"/>), is
        /// both under <see cref="LinesFloor"/> and held short (<paramref name="heldShort"/>; a card that is small because
        /// its art is wide and its Home narrow gains nothing from their room).
        /// </summary>
        internal static bool LinesGiveWay(double cardHeight, bool heldShort) => heldShort && cardHeight < LinesFloor;

        /// <summary>
        /// Whether the source pill fits on a card <paramref name="cardHeight"/> tall, above a logo <paramref name="logo"/>
        /// tall, taking <paramref name="pillRoom"/> (its height and the gap under it). When it doesn't it is hidden, so it
        /// never rides up into the header above the card.
        /// </summary>
        internal static bool PillFits(double cardHeight, double logo, double pillRoom) =>
            cardHeight - LogoAbove - logo - pillRoom >= PillInset;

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
