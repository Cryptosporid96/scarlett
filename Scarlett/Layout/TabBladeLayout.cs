using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>
    /// One tab folded into a blade: the tab (its place among all the tabs, hidden ones too), the blade's left edge in the
    /// frame, the side it is on, how many blades lie between it and the open panel (0 for the one next to it) and whether
    /// it is the outermost on its side, whose outer edge is the screen's.
    /// </summary>
    internal readonly record struct BladePlace(int Tab, double X, bool Left, int Depth, bool Outermost)
    {
        /// <summary>The blade next to the open panel, which LB (on the left) or RB (on the right) opens.</summary>
        public bool Adjacent => Depth == 0;
    }

    /// <summary>Where every blade goes and where the open tab's panel goes, across a frame of a given width.</summary>
    internal sealed record BladeArrangement(IReadOnlyList<BladePlace> Blades, double PanelX, double PanelWidth)
    {
        public static readonly BladeArrangement None = new(Array.Empty<BladePlace>(), 0, 0);

        /// <summary>The blade of a tab, or null when the tab has none (it is open, or hidden).</summary>
        public BladePlace? Of(int tab)
        {
            foreach (var blade in Blades)
                if (blade.Tab == tab) return blade;
            return null;
        }
    }

    /// <summary>
    /// The blades' arithmetic, free of XAML so the tests hold it (docs/theme-authoring.md, "tabStrip"; the shell draws
    /// it in Controls/TabBlades.cs). Every tab the player shows but the open one is a blade one <c>shell.bladeWidth</c>
    /// wide and the frame's height: those before the open tab stack at the left edge in tab order, the first outermost,
    /// and those after it at the right edge, the last outermost. The open tab's panel fills what is left between them, so
    /// it is always the frame's width less one blade per other shown tab, and only its place changes from tab to tab.
    /// </summary>
    internal static class TabBladeLayout
    {
        /// <summary>
        /// Arranges the blades and the panel. <paramref name="visible"/> are the tabs the player shows, by their place
        /// among all the tabs, in order; <paramref name="open"/> is the open tab's place. An open tab that isn't shown (the
        /// shell then opens Home) is taken as the first shown one. Nothing shown gives no blades and the whole width.
        /// </summary>
        public static BladeArrangement Arrange(double frameWidth, double bladeWidth, IReadOnlyList<int> visible, int open)
        {
            frameWidth = Math.Max(0, frameWidth);
            bladeWidth = Math.Max(0, bladeWidth);
            int count = visible.Count;
            if (count == 0) return new BladeArrangement(Array.Empty<BladePlace>(), 0, frameWidth);
            int at = 0;
            for (int i = 0; i < count; i++)
                if (visible[i] == open) at = i;

            var blades = new BladePlace[count - 1];
            int n = 0;
            for (int i = 0; i < at; i++)
                blades[n++] = new BladePlace(visible[i], i * bladeWidth, true, at - 1 - i, i == 0);
            for (int i = at + 1; i < count; i++)
                blades[n++] = new BladePlace(visible[i], frameWidth - (count - i) * bladeWidth, false, i - at - 1, i == count - 1);
            return new BladeArrangement(blades, at * bladeWidth, Math.Max(0, frameWidth - (count - 1) * bladeWidth));
        }

        /// <summary>
        /// How far a blade's fill has gone from <c>surface</c> (the blade next to the panel) to <c>surfaceRaised</c>: a
        /// third of the way per blade further out, all the way from the fourth on.
        /// </summary>
        public static double FillStep(int depth) => Math.Min(1, Math.Max(0, depth) / 3.0);

        /// <summary>
        /// How far a blade's curved edge bows out from its straight line at <paramref name="y"/>, for a frame
        /// <paramref name="height"/> high and a curve of <paramref name="curve"/> pixels: nothing at the top and the
        /// bottom, the whole curve at mid-height. The edge is a quadratic Bezier whose control point is
        /// <see cref="ControlOffset"/> out, which bows it this much.
        /// </summary>
        public static double Bulge(double y, double height, double curve)
        {
            if (height <= 0) return 0;
            double t = Math.Clamp(y / height, 0, 1);
            return 4 * curve * t * (1 - t);
        }

        /// <summary>How far out a curved edge's control point is for it to bow <paramref name="curve"/> pixels at mid-height.</summary>
        public static double ControlOffset(double curve) => 2 * curve;
    }
}
