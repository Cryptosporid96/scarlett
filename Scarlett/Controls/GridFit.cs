using System;

namespace Scarlett.Controls
{
    /// <summary>
    /// How many columns a cover grid shows, and how wide its tiles are, so the two agree with what the grid's layout draws.
    /// The layout fits as many columns as tiles of its least width allow, up to the grid's columns: a grid narrower than its
    /// design (Library between Blades' blades) would otherwise draw fewer columns than the cursor counts, so Down would
    /// land beside the tile below and the cursor drift further off with every row.
    /// </summary>
    internal static class GridFit
    {
        /// <summary>A tile may be this share of its least width to keep the design's columns; narrower, a column goes.</summary>
        internal const double Squeeze = 0.85;

        /// <summary>
        /// How far under the exact fit a tile's least width is kept. A tile exactly as wide as the cell puts the layout on
        /// the line between two column counts, and the width it is measured with can be a hair under the width it is
        /// finally given (layout rounding at 150 % scaling): it then drew a column fewer than the cursor counted. The
        /// tiles still fill the row (they stretch), so the slack doesn't show.
        /// </summary>
        internal const double Slack = 2;

        /// <summary>
        /// The columns for a grid <paramref name="width"/> wide that asks for <paramref name="columns"/> of tiles at least
        /// <paramref name="minWidth"/> wide, <paramref name="spacing"/> apart, and the least tile width that makes the
        /// layout draw exactly that many.
        /// </summary>
        internal static (int Columns, double ItemWidth) Fit(double width, int columns, double minWidth, double spacing)
        {
            columns = Math.Max(1, columns);
            if (!(width > 0) || double.IsInfinity(width) || !(minWidth > 0)) return (columns, minWidth);
            while (columns > 1 && Cell(width, columns, spacing) < minWidth * Squeeze) columns--;
            double cell = Math.Floor(Cell(width, columns, spacing)) - Slack;
            return (columns, Math.Max(1, Math.Min(minWidth, cell)));
        }

        /// <summary>How many columns a layout fits: as many tiles <paramref name="itemWidth"/> wide as the width holds.</summary>
        internal static int Drawn(double width, double itemWidth, double spacing, int most) =>
            Math.Clamp((int)Math.Floor((width + spacing) / (itemWidth + spacing)), 1, Math.Max(1, most));

        private static double Cell(double width, int columns, double spacing) => (width - spacing * (columns - 1)) / columns;
    }
}
