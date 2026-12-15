using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The sums behind a tile drawn from an app's icon (<see cref="IconTile"/>): how large the icon is on the tile,
    /// where the picture in an icon really is, and whether a cached file is such a tile.
    /// </summary>
    internal static class IconTileMath
    {
        /// <summary>The tile's background, #2A2E31 (the colour of an empty tile).</summary>
        internal const byte Red = 0x2A, Green = 0x2E, Blue = 0x31;

        /// <summary>The icon's longer side as a share of the tile's shorter side.</summary>
        internal const double Share = 0.6;
        /// <summary>The same for a wide background (1920 by 1080), where the icon sits behind a page's text.</summary>
        internal const double BackgroundShare = 0.36;

        /// <summary>The length of the icon's longer side on a tile of this size, in pixels.</summary>
        internal static int Box(int width, int height, bool background) =>
            Math.Max(1, (int)Math.Round(Math.Min(width, height) * (background ? BackgroundShare : Share)));

        /// <summary>
        /// Where the picture is in an icon: the smallest rectangle holding every pixel that is more than faintly
        /// visible. A Store app's logo often comes as a small picture in the middle of an empty square, which made it
        /// tiny on the tile. An icon with nothing visible gives the whole image.
        /// </summary>
        /// <param name="bgra">Four bytes a pixel, alpha last, top row first.</param>
        internal static (int X, int Y, int Width, int Height) Picture(ReadOnlySpan<byte> bgra, int width, int height)
        {
            const int Faint = 8;
            int left = width, top = height, right = -1, bottom = -1;
            for (int y = 0; y < height; y++)
            {
                var row = bgra.Slice(y * width * 4, width * 4);
                for (int x = 0; x < width; x++)
                {
                    if (row[x * 4 + 3] <= Faint) continue;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    bottom = y;
                }
            }
            return right < 0 ? (0, 0, width, height) : (left, top, right - left + 1, bottom - top + 1);
        }

        /// <summary>
        /// How to scale an icon so that its picture's longer side is <paramref name="box"/> pixels: the size to scale
        /// the whole icon to, and the picture's rectangle within that.
        /// </summary>
        internal static (int ScaledWidth, int ScaledHeight, int X, int Y, int Width, int Height) Fit(
            int width, int height, (int X, int Y, int Width, int Height) picture, int box)
        {
            // A speck of a picture is not blown up to fill the box: past this it is only a blur, and a huge image to scale.
            const double Most = 8;
            double scale = Math.Min(Most, (double)box / Math.Max(picture.Width, picture.Height));
            int scaledWidth = Math.Max(1, (int)Math.Round(width * scale)), scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
            int x = Math.Min(scaledWidth - 1, (int)Math.Floor(picture.X * scale)), y = Math.Min(scaledHeight - 1, (int)Math.Floor(picture.Y * scale));
            int w = Math.Clamp((int)Math.Round(picture.Width * scale), 1, Math.Min(box, scaledWidth - x));
            int h = Math.Clamp((int)Math.Round(picture.Height * scale), 1, Math.Min(box, scaledHeight - y));
            return (scaledWidth, scaledHeight, x, y, w, h);
        }

        /// <summary>
        /// The size a list row's icon is asked for at, in pixels. A row shows it Metrics.List.IconSize (32) units square, which is 48 to 64
        /// pixels on a handheld's screen; the extra is for an icon whose picture is smaller than its square.
        /// </summary>
        internal const int RowAsk = 96;

        /// <summary>
        /// An icon for a list row: cut down to its picture (<see cref="Picture"/>), so every row's icon is the same size
        /// whatever empty space it came with, and with its colours multiplied by their alpha, as a XAML bitmap holds them.
        /// </summary>
        /// <param name="bgra">Four bytes a pixel, straight alpha last, top row first.</param>
        internal static (byte[] Pixels, int Width, int Height) ForRow(ReadOnlySpan<byte> bgra, int width, int height)
        {
            var (left, top, w, h) = Picture(bgra, width, height);
            var cut = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                var from = bgra.Slice(((top + y) * width + left) * 4, w * 4);
                var to = cut.AsSpan(y * w * 4, w * 4);
                for (int i = 0; i < from.Length; i += 4)
                {
                    int alpha = from[i + 3];
                    to[i] = (byte)(from[i] * alpha / 255);
                    to[i + 1] = (byte)(from[i + 1] * alpha / 255);
                    to[i + 2] = (byte)(from[i + 2] * alpha / 255);
                    to[i + 3] = (byte)alpha;
                }
            }
            return (cut, w, h);
        }

        private static ReadOnlySpan<byte> Signature => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>
        /// Whether a file is a tile Scarlett drew from an icon: a PNG with transparency whose first pixel is the tile's
        /// background. Art from a store or the community is a JPEG, or doesn't start on that exact colour. Used once to
        /// draw the tiles of an older version again at the new size; a wrong yes only costs fetching that art again.
        /// </summary>
        internal static bool IsDrawn(Stream file)
        {
            try
            {
                Span<byte> head = stackalloc byte[8], header = stackalloc byte[13], first = stackalloc byte[5];
                if (!Fill(file, head) || !head.SequenceEqual(Signature)) return false;
                for (int chunk = 0; chunk < 16; chunk++) // the picture's data comes after a handful of small chunks
                {
                    if (!Fill(file, head)) return false;
                    int length = BinaryPrimitives.ReadInt32BigEndian(head);
                    if (length < 0) return false;
                    var kind = head.Slice(4);
                    if (kind.SequenceEqual("IHDR"u8))
                    {
                        // Eight bits a channel, colour with alpha: what the tiles are saved as.
                        if (length != 13 || !Fill(file, header) || header[8] != 8 || header[9] != 6) return false;
                        file.Seek(4, SeekOrigin.Current);
                    }
                    else if (kind.SequenceEqual("IDAT"u8))
                    {
                        var data = new byte[Math.Min(length, 2048)];
                        if (!Fill(file, data)) return false;
                        using var unpacked = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
                        // A row starts with one byte for how it is packed; the first pixel of the first row follows as it is.
                        return Fill(unpacked, first) && first[1] == Red && first[2] == Green && first[3] == Blue && first[4] == 0xFF;
                    }
                    else file.Seek(length + 4L, SeekOrigin.Current);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException) { }
            return false;
        }

        private static bool Fill(Stream stream, Span<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                int read = stream.Read(buffer);
                if (read <= 0) return false;
                buffer = buffer.Slice(read);
            }
            return true;
        }
    }
}
