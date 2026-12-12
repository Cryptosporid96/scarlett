using System;

namespace Scarlett.Services
{
    /// <summary>
    /// How much larger or smaller than Windows' own display scaling Scarlett draws itself. The screens are designed
    /// for 1280 × 720, a handheld's 1080p panel at 150%. A living-room PC fits that design to whatever monitor or TV
    /// it has: an ultrawide at 100% would otherwise show it tiny, and one scaled up in Windows runs out of height.
    /// So does a handheld docked to a monitor or TV. On its own screen a handheld keeps following Windows. The
    /// Interface size setting applies on top of either. Which applies to a window is in InterfaceScale.Fit.cs
    /// (kept apart, so the unit tests can link this file alone).
    /// </summary>
    internal static partial class InterfaceScale
    {
        internal const double DesignWidth = 1280, DesignHeight = 720;
        internal const int DefaultSize = 100;
        /// <summary>The Interface size choices, in percent.</summary>
        internal static readonly int[] Sizes = { 70, 80, 90, 100, 110, 125 };

        /// <summary>
        /// The factor for a window of this size (in Windows' scaled units). With <paramref name="fit"/>, the design
        /// fills the window in whichever direction is tighter, so nothing is cut off on any aspect ratio.
        /// </summary>
        internal static double For(double width, double height, bool fit, int sizePercent)
        {
            double scale = 1;
            if (fit && width > 0 && height > 0 && !double.IsInfinity(width) && !double.IsInfinity(height))
                scale = Math.Min(width / DesignWidth, height / DesignHeight);
            if (sizePercent <= 0) sizePercent = DefaultSize;
            return Math.Round(Math.Clamp(scale * sizePercent / 100.0, 0.5, 5), 2);
        }

        /// <summary>The next choice up or down from <paramref name="sizePercent"/>, stopping at either end.</summary>
        internal static int Step(int sizePercent, int direction)
        {
            int index = Array.IndexOf(Sizes, sizePercent);
            if (index < 0) index = Array.IndexOf(Sizes, DefaultSize);
            return Sizes[Math.Clamp(index + Math.Sign(direction), 0, Sizes.Length - 1)];
        }
    }
}
