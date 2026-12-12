using System;
using System.IO;

namespace Scarlett.Controls
{
    /// <summary>
    /// The size to decode a picture at so that it is exactly as big as it is drawn: a card's art fills its slot
    /// (UniformToFill), so one side of the picture matches the slot and the other runs past it and is cut off. Decoding
    /// at that size, in screen pixels, draws the same picture as decoding a bigger one and scaling it down, with fewer
    /// pixels to decode and to hand to the GPU in the frame the picture first shows. Never smaller than drawn.
    /// Also reads a picture's pixel size from the start of its file (PNG, JPEG, GIF, BMP, WebP) without decoding it.
    /// Plain arithmetic and bytes, so it is tested without XAML.
    /// </summary>
    internal static class ArtDecode
    {
        /// <summary>
        /// What to decode a picture of <paramref name="pixelWidth"/> x <paramref name="pixelHeight"/> at to fill a slot of
        /// <paramref name="slotWidth"/> x <paramref name="slotHeight"/> view pixels at <paramref name="scale"/> screen
        /// pixels per view pixel: a width (Height 0) when the slot's width decides, otherwise a height (Width 0), as
        /// BitmapImage's DecodePixelWidth / DecodePixelHeight, which keep the picture's shape. Null when any size is unknown.
        /// </summary>
        internal static (int Width, int Height)? Fill(double slotWidth, double slotHeight, double scale, int pixelWidth, int pixelHeight)
        {
            if (!(slotWidth > 0) || !(slotHeight > 0) || !(scale > 0) || pixelWidth <= 0 || pixelHeight <= 0) return null;
            // Wider than the slot (or the same shape): the heights match and the sides are cut off. Narrower: the widths match.
            bool heightDecides = (double)pixelWidth * slotHeight >= (double)pixelHeight * slotWidth;
            return heightDecides ? (0, Up(slotHeight * scale)) : (Up(slotWidth * scale), 0);
        }

        // Rounded up, so the picture is never decoded below the size it is drawn at; a hair over a whole pixel (a scale
        // like 1.25 times a laid-out size) is that pixel, not the next.
        private static int Up(double pixels) => Math.Max(1, (int)Math.Ceiling(pixels - 0.001));

        /// <summary>
        /// The pixel size written at the start of a picture file, or null when the format isn't one of these or the size
        /// can't be trusted: a JPEG carrying Exif data may be turned on its side when shown, which swaps its sides.
        /// </summary>
        internal static (int Width, int Height)? ReadSize(Stream stream)
        {
            try
            {
                Span<byte> head = stackalloc byte[30];
                int read = ReadUpTo(stream, head);
                if (read < 10) return null;
                var h = head[..read];
                // PNG: the IHDR chunk comes first, width and height big-endian at 16 and 20.
                if (read >= 24 && h[0] == 0x89 && h[1] == (byte)'P' && h[2] == (byte)'N' && h[3] == (byte)'G')
                    return Valid(BigEndian32(h, 16), BigEndian32(h, 20));
                // GIF: the logical screen's size, little-endian at 6 and 8.
                if (h[0] == (byte)'G' && h[1] == (byte)'I' && h[2] == (byte)'F')
                    return Valid(h[6] | h[7] << 8, h[8] | h[9] << 8);
                // BMP: width and height at 18 and 22 (a negative height is a picture stored top-down).
                if (read >= 26 && h[0] == (byte)'B' && h[1] == (byte)'M')
                    return Valid(LittleEndian32(h, 18), Math.Abs(LittleEndian32(h, 22)));
                // WebP: RIFF....WEBP and then a lossy, lossless or extended chunk, each with its own way of writing the size.
                if (read >= 30 && h[0] == (byte)'R' && h[1] == (byte)'I' && h[2] == (byte)'F' && h[3] == (byte)'F'
                    && h[8] == (byte)'W' && h[9] == (byte)'E' && h[10] == (byte)'B' && h[11] == (byte)'P')
                {
                    if (h[12] == (byte)'V' && h[13] == (byte)'P' && h[14] == (byte)'8' && h[15] == (byte)' ')
                        return Valid((h[26] | h[27] << 8) & 0x3FFF, (h[28] | h[29] << 8) & 0x3FFF);
                    if (h[12] == (byte)'V' && h[13] == (byte)'P' && h[14] == (byte)'8' && h[15] == (byte)'L')
                        return Valid(1 + ((h[22] & 0x3F) << 8 | h[21]), 1 + ((h[24] & 0x0F) << 10 | h[23] << 2 | (h[22] & 0xC0) >> 6));
                    if (h[12] == (byte)'V' && h[13] == (byte)'P' && h[14] == (byte)'8' && h[15] == (byte)'X')
                        return Valid(1 + (h[24] | h[25] << 8 | h[26] << 16), 1 + (h[27] | h[28] << 8 | h[29] << 16));
                    return null;
                }
                if (h[0] == 0xFF && h[1] == 0xD8)
                {
                    stream.Seek(2, SeekOrigin.Begin);
                    return ReadJpegSize(stream);
                }
                return null;
            }
            catch (IOException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        /// <summary>Walks a JPEG's segments (after its start marker) to the frame header, which has the size.</summary>
        private static (int Width, int Height)? ReadJpegSize(Stream stream)
        {
            Span<byte> buffer = stackalloc byte[7];
            // A picture's headers come well before this; past it the file isn't one we can read the size of.
            for (int segments = 0; segments < 256; segments++)
            {
                int marker = stream.ReadByte();
                if (marker != 0xFF) return null;
                // Any number of fill bytes may come before a marker.
                do marker = stream.ReadByte(); while (marker == 0xFF);
                if (marker < 0) return null;
                // Markers without a length.
                if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) continue;
                if (marker is 0xD9 or 0xDA) return null;   // end of picture, or the picture's data, before any frame header
                if (ReadUpTo(stream, buffer[..2]) < 2) return null;
                int length = buffer[0] << 8 | buffer[1];
                if (length < 2) return null;
                // Exif can turn the picture on its side when it is shown: its drawn shape isn't the stored one.
                if (marker == 0xE1)
                {
                    int consumed = 0;
                    if (length >= 8)
                    {
                        consumed = ReadUpTo(stream, buffer[..6]);
                        if (consumed == 6 && buffer[0] == (byte)'E' && buffer[1] == (byte)'x' && buffer[2] == (byte)'i'
                            && buffer[3] == (byte)'f' && buffer[4] == 0 && buffer[5] == 0) return null;
                    }
                    stream.Seek(length - 2 - consumed, SeekOrigin.Current);
                    continue;
                }
                // Start of frame, in any of its codings (C4 = Huffman tables, C8 = reserved, CC = arithmetic conditioning
                // aren't frames): precision, then height and width, big-endian.
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                {
                    if (length < 7 || ReadUpTo(stream, buffer[..5]) < 5) return null;
                    return Valid(buffer[3] << 8 | buffer[4], buffer[1] << 8 | buffer[2]);
                }
                stream.Seek(length - 2, SeekOrigin.Current);
            }
            return null;
        }

        private static (int Width, int Height)? Valid(int width, int height) => width > 0 && height > 0 ? (width, height) : null;

        private static int BigEndian32(ReadOnlySpan<byte> b, int at) => b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3];

        private static int LittleEndian32(ReadOnlySpan<byte> b, int at) => b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24;

        private static int ReadUpTo(Stream stream, Span<byte> buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int n = stream.Read(buffer[total..]);
                if (n == 0) break;
                total += n;
            }
            return total;
        }
    }
}
