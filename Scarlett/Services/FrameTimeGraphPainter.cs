using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Scarlett.Services
{
    /// <summary>
    /// Draws the overlay's frame time graph (FrameTimeGraph) into the pill: "FRAME TIME" and the graph's top ("17 ms") on
    /// a caption line, a faint guide at that top, and the frame times as a line under it. One painter on the overlay's
    /// thread; its point buffers are kept between draws and only made again when the graph's width changes.
    /// </summary>
    internal sealed class FrameTimeGraphPainter
    {
        private double[] _columns = Array.Empty<double>();
        private PointF[] _points = Array.Empty<PointF>();

        /// <summary>The caption line's height, over the graph itself, for a label font of this size.</summary>
        public static float CaptionHeight(float scale) => 14 * scale;

        /// <summary>
        /// The caption and graph in <paramref name="area"/> (the caption takes its top <see cref="CaptionHeight"/>).
        /// <paramref name="line"/> is the graph's colour, <paramref name="dim"/> the caption's and the guide's. Draws
        /// nothing with fewer than two samples.
        /// </summary>
        public void Draw(Graphics g, RectangleF area, IReadOnlyList<double> samples, Font label, Color line, Color dim, float scale, string caption)
        {
            int wanted = Math.Max(2, (int)(area.Width / (2 * scale))); // a point every 2 px is as fine as the eye sees here
            if (_columns.Length != wanted) _columns = new double[wanted];
            int n = FrameTimeGraph.Columns(samples, _columns, out double worst);
            if (n < 2) return;
            double top = FrameTimeGraph.Top(worst);

            float captionH = CaptionHeight(scale);
            using (var text = new SolidBrush(dim))
            {
                g.DrawString(caption, label, text, area.Left, area.Top, StringFormat.GenericTypographic);
                string topText = FrameTimeGraph.TopLabel(top);
                float topWidth = g.MeasureString(topText, label, PointF.Empty, StringFormat.GenericTypographic).Width;
                g.DrawString(topText, label, text, area.Right - topWidth, area.Top, StringFormat.GenericTypographic);
            }
            var plot = new RectangleF(area.Left, area.Top + captionH, area.Width, area.Height - captionH);
            using (var guide = new Pen(dim, Math.Max(1f, scale)) { DashStyle = DashStyle.Dot })
                g.DrawLine(guide, plot.Left, plot.Top, plot.Right, plot.Top);

            if (_points.Length != n) _points = new PointF[n];
            float step = plot.Width / (n - 1);
            for (int i = 0; i < n; i++)
                _points[i] = new PointF(plot.Left + i * step, FrameTimeGraph.Y(_columns[i], top, plot.Top, plot.Height));
            using var pen = new Pen(line, 1.5f * scale) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(pen, _points);
        }
    }
}
