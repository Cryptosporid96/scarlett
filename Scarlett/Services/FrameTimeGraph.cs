using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// The overlay's frame time graph (the "frametime" item, Muted-Green-2880's request): the game's frame times of the
    /// last two seconds (FpsService.CurrentFrameTimes) as a line, a spike being a stutter. Drawn by the Compact and Full
    /// styles only (<see cref="DrawnIn"/>), at the overlay's own four ticks a second, never per frame. This is the
    /// arithmetic, with no drawing: FrameTimeGraphPainter draws it.
    /// </summary>
    internal static class FrameTimeGraph
    {
        /// <summary>The item's id in OverlayService.Catalog and the saved style items.</summary>
        public const string ItemId = "frametime";

        /// <summary>The styles that draw the graph: a single row of values has no room for it.</summary>
        public static bool DrawnIn(string style) => style is "compact" or "full";

        // The graph's top, in ms: the frame time of 120, 60, 30 and 15 FPS, then round values, so a steady game sits
        // at a height the player can read against the label ("17 ms" over a 60 FPS game).
        private static readonly double[] Tops = { 1000 / 120.0, 1000 / 60.0, 1000 / 30.0, 50, 1000 / 15.0, 100, 200 };

        /// <summary>The graph's top for the worst frame time shown: the first of the steps it fits under, else the next 100 ms.</summary>
        public static double Top(double worst)
        {
            foreach (double top in Tops)
                if (worst <= top) return top;
            return Math.Ceiling(worst / 100) * 100;
        }

        /// <summary>
        /// The samples as at most <paramref name="columns"/>.Length points, into <paramref name="columns"/> (reused by the
        /// caller between draws): one per sample while they fit, otherwise the worst of each run of samples, so a single
        /// slow frame is never averaged away. Returns how many were filled; <paramref name="worst"/> is the largest.
        /// </summary>
        public static int Columns(IReadOnlyList<double> samples, double[] columns, out double worst)
        {
            worst = 0;
            int n = samples.Count, count = Math.Min(n, columns.Length);
            if (count == 0) return 0;
            if (n <= columns.Length)
            {
                for (int i = 0; i < n; i++)
                {
                    columns[i] = samples[i];
                    if (samples[i] > worst) worst = samples[i];
                }
                return n;
            }
            for (int c = 0; c < count; c++)
            {
                int from = (int)((long)c * n / count), to = (int)((long)(c + 1) * n / count);
                double most = 0;
                for (int i = from; i < to; i++) if (samples[i] > most) most = samples[i];
                columns[c] = most;
                if (most > worst) worst = most;
            }
            return count;
        }

        /// <summary>Where a frame time sits in an area <paramref name="height"/> tall from <paramref name="topY"/>: 0 ms at the bottom, <paramref name="top"/> and over at the top.</summary>
        public static float Y(double ms, double top, float topY, float height) =>
            topY + height - (float)(Math.Clamp(ms / top, 0, 1) * height);

        /// <summary>
        /// What the graph would show, as a short text for the overlay's content key: the same samples give the same text,
        /// so a tick with nothing new skips the repaint. Empty without samples.
        /// </summary>
        public static string Stamp(IReadOnlyList<double>? samples)
        {
            if (samples == null || samples.Count == 0) return "";
            double sum = 0;
            for (int i = 0; i < samples.Count; i++) sum += samples[i];
            return samples.Count + ":" + Math.Round(sum, 1) + ":" + Math.Round(samples[samples.Count - 1], 2);
        }

        /// <summary>The label at the graph's top ("17 ms").</summary>
        public static string TopLabel(double top) => Math.Round(top) + " ms";
    }
}
