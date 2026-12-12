using System;
using System.Collections.Generic;

namespace Scarlett.Controls
{
    /// <summary>
    /// Which of the shelves' rows and tiles have their art (ShelfView): what is in view, and one more on every side of it.
    /// A press moves one row or one tile, so the art it brings into view was decoded beforehand, while nothing was being
    /// pressed, rather than in the frames right after the press. Plain arithmetic, so it is tested without XAML.
    /// </summary>
    internal static class ShelfWindow
    {
        /// <summary>The rows at least partly in view, first to last; null when none is.</summary>
        /// <param name="rows">Each row's top (from the top of the view) and height. A height of 0 or less is a row that
        /// isn't laid out yet, which counts as out of view.</param>
        /// <param name="viewport">The height of the view.</param>
        internal static (int First, int Last)? RowsInView(IReadOnlyList<(double Top, double Height)> rows, double viewport)
        {
            int first = -1, last = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                var (top, height) = rows[i];
                if (height <= 0 || top >= viewport || top + height <= 0) continue;
                if (first < 0) first = i;
                last = i;
            }
            return first < 0 ? null : (first, last);
        }

        /// <summary>The tiles along a row that are at least partly in view, as [Start, End).</summary>
        /// <param name="offset">How far the row is scrolled sideways.</param>
        /// <param name="width">The row's visible width.</param>
        /// <param name="inset">Where the row's first tile starts inside it.</param>
        /// <param name="pitch">One tile and the gap after it.</param>
        /// <param name="count">How many tiles the row has.</param>
        internal static (int Start, int End) TilesInView(double offset, double width, double inset, double pitch, int count)
        {
            if (count <= 0 || pitch <= 0 || width <= 0) return (0, 0);
            double start = offset - inset;
            int first = Math.Max(0, (int)Math.Floor(start / pitch));
            int end = Math.Min(count, (int)Math.Ceiling((start + width) / pitch));
            return first < end ? (first, end) : (0, 0);
        }

        /// <summary>A range [Start, End) widened by <paramref name="by"/> on both sides, kept within [0, count). Empty stays empty.</summary>
        internal static (int Start, int End) Widen((int Start, int End) range, int by, int count) =>
            range.End <= range.Start ? range : (Math.Max(0, range.Start - by), Math.Min(count, range.End + by));
    }
}
