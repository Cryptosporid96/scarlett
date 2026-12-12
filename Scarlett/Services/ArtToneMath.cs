using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Colour sampling for game art: the glow behind a card and the blurred page backdrop.
    /// Works on small BGRA8 thumbnails (about 96 wide) so it stays cheap.
    /// </summary>
    internal static class ArtToneMath
    {
        // Glow sent back when the art has no real colour: a cool light grey that sits quietly on the dark page.
        private const byte NeutralR = 0xB4, NeutralG = 0xBC, NeutralB = 0xC6;

        // Pixels below this alpha are treated as missing.
        private const byte MinAlpha = 128;

        // Hue buckets; 16 is fine enough to separate red from orange without splitting one colour across many.
        private const int HueBuckets = 16;

        // Near-black and near-grey pixels say nothing about the art's colour.
        private const double MinValue = 0.15;
        private const double MinSaturation = 0.15;

        // Brightness weight ramps from MinValue up to full weight here, so mid and bright tones lead.
        private const double FullWeightValue = 0.5;

        // Every glow is pushed into this range so they all read as similarly luminous on the dark page.
        private const double GlowMinSaturation = 0.55, GlowMaxSaturation = 0.90;
        private const double GlowMinValue = 0.75, GlowMaxValue = 1.0;

        // Colourful weight per pixel below which the art counts as grey, and at which the glow is at full strength.
        private const double NoColourCoverage = 0.01;
        private const double FullColourCoverage = 0.25;

        // Below 1 lifts ordinary key art (coverage around 0.1 to 0.2) towards 0.6 to 0.9.
        private const double StrengthCurve = 0.6;

        // Page colour that missing pixels blend towards in the backdrop.
        private const byte PageR = 0x16, PageG = 0x18, PageB = 0x1A;

        // Blur radius as a fraction of the width, with a floor so tiny images still lose all detail.
        private const int BlurDivisor = 14;
        private const int MinBlurRadius = 2;
        private const int BlurPasses = 3;

        // Saturation boost applied around each pixel's luma after blurring; blurring dulls colour.
        private const double BackdropSaturation = 1.35;

        // Brightest the backdrop may get (0 to 1 luma) so pale art never washes out the white text on top.
        private const double BackdropMaxLuma = 0.42;

        /// <summary>The colour a card's glow should take, and how colourful the art is (0 = grey art, 1 = vivid).</summary>
        internal static (byte R, byte G, byte B, double Strength) Glow(ReadOnlySpan<byte> bgra, int width, int height)
        {
            var neutral = (NeutralR, NeutralG, NeutralB, 0.0);
            if (width <= 0 || height <= 0)
                return neutral;
            long pixelCount = Math.Min((long)width * height, bgra.Length / 4);
            if (pixelCount <= 0)
                return neutral;

            Span<double> weight = stackalloc double[HueBuckets];
            Span<double> hueX = stackalloc double[HueBuckets];
            Span<double> hueY = stackalloc double[HueBuckets];
            Span<double> saturation = stackalloc double[HueBuckets];
            Span<double> value = stackalloc double[HueBuckets];
            weight.Clear(); hueX.Clear(); hueY.Clear(); saturation.Clear(); value.Clear();

            long present = 0;
            double total = 0;
            for (long i = 0; i < pixelCount; i++)
            {
                int o = (int)(i * 4);
                if (bgra[o + 3] < MinAlpha)
                    continue;
                present++;

                double b = bgra[o] / 255.0, g = bgra[o + 1] / 255.0, r = bgra[o + 2] / 255.0;
                double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                double v = max, s = max <= 0 ? 0 : (max - min) / max;
                if (v < MinValue || s < MinSaturation)
                    continue;

                double w = s * Math.Clamp((v - MinValue) / (FullWeightValue - MinValue), 0, 1);
                if (w <= 0)
                    continue;

                double hue = Hue(r, g, b, max, max - min);
                int bucket = (int)(hue / 360.0 * HueBuckets) % HueBuckets;
                double radians = hue * Math.PI / 180.0;
                weight[bucket] += w;
                hueX[bucket] += Math.Cos(radians) * w;
                hueY[bucket] += Math.Sin(radians) * w;
                saturation[bucket] += s * w;
                value[bucket] += v * w;
                total += w;
            }

            if (present == 0)
                return neutral;
            double coverage = total / present;
            if (coverage < NoColourCoverage)
                return neutral;

            int heaviest = 0;
            for (int k = 1; k < HueBuckets; k++)
            {
                if (weight[k] > weight[heaviest])
                    heaviest = k;
            }

            double sumW = 0, sumX = 0, sumY = 0, sumS = 0, sumV = 0;
            for (int d = -1; d <= 1; d++)
            {
                int k = (heaviest + d + HueBuckets) % HueBuckets;
                sumW += weight[k]; sumX += hueX[k]; sumY += hueY[k]; sumS += saturation[k]; sumV += value[k];
            }

            double meanHue = Math.Atan2(sumY, sumX) * 180.0 / Math.PI;
            if (meanHue < 0)
                meanHue += 360;
            double meanS = Math.Clamp(sumS / sumW, GlowMinSaturation, GlowMaxSaturation);
            double meanV = Math.Clamp(sumV / sumW, GlowMinValue, GlowMaxValue);
            var (gr, gg, gb) = FromHsv(meanHue, meanS, meanV);

            double strength = Math.Clamp((coverage - NoColourCoverage) / (FullColourCoverage - NoColourCoverage), 0, 1);
            return (gr, gg, gb, Math.Pow(strength, StrengthCurve));
        }

        /// <summary>The art blurred, a little more saturated and capped in brightness: BGRA, same size, opaque.</summary>
        internal static byte[] Backdrop(ReadOnlySpan<byte> bgra, int width, int height)
        {
            if (width <= 0 || height <= 0)
                return Array.Empty<byte>();

            int count = width * height;
            // Two working buffers, B G R per pixel, ping-ponged between blur passes. Borrowed: at the largest sample each is
            // past the large-object size, and every new one counts towards a full collection.
            var a = System.Buffers.ArrayPool<float>.Shared.Rent(count * 3);
            var t = System.Buffers.ArrayPool<float>.Shared.Rent(count * 3);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    int o = i * 4, p = i * 3;
                    if (o + 3 < bgra.Length && bgra[o + 3] >= MinAlpha)
                    {
                        a[p] = bgra[o]; a[p + 1] = bgra[o + 1]; a[p + 2] = bgra[o + 2];
                    }
                    else
                    {
                        a[p] = PageB; a[p + 1] = PageG; a[p + 2] = PageR;
                    }
                }

                int radius = Math.Max(MinBlurRadius, width / BlurDivisor);
                for (int pass = 0; pass < BlurPasses; pass++)
                {
                    for (int y = 0; y < height; y++)
                        BoxBlur(a, t, y * width * 3, 3, width, radius);
                    for (int x = 0; x < width; x++)
                        BoxBlur(t, a, x * 3, width * 3, height, radius);
                }

                var output = new byte[count * 4];
                for (int i = 0; i < count; i++)
                {
                    int p = i * 3, o = i * 4;
                    double b = a[p], g = a[p + 1], r = a[p + 2];

                    double luma = Luma(r, g, b);
                    r = Math.Clamp(luma + (r - luma) * BackdropSaturation, 0, 255);
                    g = Math.Clamp(luma + (g - luma) * BackdropSaturation, 0, 255);
                    b = Math.Clamp(luma + (b - luma) * BackdropSaturation, 0, 255);

                    luma = Luma(r, g, b) / 255.0;
                    if (luma > BackdropMaxLuma)
                    {
                        double scale = BackdropMaxLuma / luma;
                        r *= scale; g *= scale; b *= scale;
                    }

                    output[o] = (byte)Math.Round(b);
                    output[o + 1] = (byte)Math.Round(g);
                    output[o + 2] = (byte)Math.Round(r);
                    output[o + 3] = 255;
                }
                return output;
            }
            finally
            {
                System.Buffers.ArrayPool<float>.Shared.Return(a);
                System.Buffers.ArrayPool<float>.Shared.Return(t);
            }
        }

        /// <summary>One box blur along a line of <paramref name="length"/> pixels, edges clamped, all three channels.</summary>
        private static void BoxBlur(float[] source, float[] target, int start, int step, int length, int radius)
        {
            float divisor = radius * 2 + 1;
            for (int c = 0; c < 3; c++)
            {
                int first = start + c;
                float sum = 0;
                for (int i = -radius; i <= radius; i++)
                    sum += source[first + Math.Clamp(i, 0, length - 1) * step];

                for (int i = 0; i < length; i++)
                {
                    target[first + i * step] = sum / divisor;
                    sum += source[first + Math.Min(i + radius + 1, length - 1) * step]
                         - source[first + Math.Max(i - radius, 0) * step];
                }
            }
        }

        private static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

        private static double Hue(double r, double g, double b, double max, double chroma)
        {
            if (chroma <= 0)
                return 0;
            double hue;
            if (max == r)
                hue = 60 * ((g - b) / chroma);
            else if (max == g)
                hue = 60 * ((b - r) / chroma + 2);
            else
                hue = 60 * ((r - g) / chroma + 4);
            return hue < 0 ? hue + 360 : hue;
        }

        private static (byte R, byte G, byte B) FromHsv(double hue, double s, double v)
        {
            double c = v * s;
            double h = hue / 60.0;
            double x = c * (1 - Math.Abs(h % 2 - 1));
            double r, g, b;
            if (h < 1) (r, g, b) = (c, x, 0);
            else if (h < 2) (r, g, b) = (x, c, 0);
            else if (h < 3) (r, g, b) = (0, c, x);
            else if (h < 4) (r, g, b) = (0, x, c);
            else if (h < 5) (r, g, b) = (x, 0, c);
            else (r, g, b) = (c, 0, x);
            double m = v - c;
            return (ToByte(r + m), ToByte(g + m), ToByte(b + m));
        }

        private static byte ToByte(double unit) => (byte)Math.Round(Math.Clamp(unit, 0, 1) * 255);
    }
}
