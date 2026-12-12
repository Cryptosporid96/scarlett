using Scarlett.Controls;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ArtDecodeTests
    {
        [Fact]
        public void AWiderPictureIsDecodedToTheSlotsHeight()
        {
            // A Steam header (2.14:1) in a 224 x 123 card at 150 %: the heights match, the sides are cut off.
            Assert.Equal((0, 185), ArtDecode.Fill(224, 123, 1.5, 460, 215));
        }

        [Fact]
        public void ANarrowerPictureIsDecodedToTheSlotsWidth()
        {
            // 16:9 art in a slightly wider card: the widths match, the top and bottom are cut off.
            Assert.Equal((336, 0), ArtDecode.Fill(224, 123, 1.5, 1920, 1080));
        }

        [Fact]
        public void APictureOfTheSlotsShapeIsDecodedToItsSize()
        {
            Assert.Equal((0, 188), ArtDecode.Fill(100, 150, 1.25, 600, 900));
        }

        [Fact]
        public void TheSizeIsRoundedUpButNotPastAWholePixel()
        {
            // Never below the drawn size...
            Assert.Equal((231, 0), ArtDecode.Fill(230.4, 100, 1, 100, 1000));
            // ...and a laid-out size a hair over a whole pixel is that pixel.
            Assert.Equal((230, 0), ArtDecode.Fill(230.0004, 100, 1, 100, 1000));
        }

        [Fact]
        public void UnknownSizesGiveNoDecodeSize()
        {
            Assert.Null(ArtDecode.Fill(0, 100, 1, 100, 100));
            Assert.Null(ArtDecode.Fill(100, 100, 0, 100, 100));
            Assert.Null(ArtDecode.Fill(100, 100, 1, 0, 100));
            Assert.Null(ArtDecode.Fill(double.NaN, 100, 1, 100, 100));
        }

        private static (int, int)? Read(IEnumerable<byte> bytes) => ArtDecode.ReadSize(new MemoryStream(bytes.ToArray()));

        private static byte[] BigEndian(int value) => new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };

        private static byte[] LittleEndian(int value) => new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) };

        [Fact]
        public void ReadsAPngsSize()
        {
            var png = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }
                .Concat(BigEndian(1920)).Concat(BigEndian(620)).Concat(new byte[] { 8, 6, 0, 0, 0 });
            Assert.Equal((1920, 620), Read(png));
        }

        [Fact]
        public void ReadsAGifsSize()
        {
            var gif = "GIF89a"u8.ToArray().Concat(new byte[] { 0x2C, 0x01, 0xC8, 0x00, 0, 0, 0 });
            Assert.Equal((300, 200), Read(gif));
        }

        [Fact]
        public void ReadsABmpsSizeStoredTopDown()
        {
            var bmp = "BM"u8.ToArray().Concat(new byte[16]).Concat(LittleEndian(640)).Concat(LittleEndian(-360)).Concat(new byte[8]);
            Assert.Equal((640, 360), Read(bmp));
        }

        /// <summary>A JPEG's start, the given segments, then a baseline frame header for <paramref name="width"/> x <paramref name="height"/>.</summary>
        private static IEnumerable<byte> Jpeg(int width, int height, params byte[][] segments)
        {
            var bytes = new List<byte> { 0xFF, 0xD8 };
            foreach (var segment in segments) bytes.AddRange(segment);
            bytes.AddRange(new byte[] { 0xFF, 0xC0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3 });
            bytes.AddRange(new byte[9]);
            return bytes;
        }

        private static byte[] Segment(byte marker, byte[] content) =>
            new byte[] { 0xFF, marker, (byte)((content.Length + 2) >> 8), (byte)(content.Length + 2) }.Concat(content).ToArray();

        [Fact]
        public void ReadsAJpegsSizePastItsOtherSegments()
        {
            var jfif = Segment(0xE0, "JFIF\0"u8.ToArray().Concat(new byte[9]).ToArray());
            var tables = Segment(0xC4, new byte[40]);   // Huffman tables: C4 isn't a frame header
            var quant = Segment(0xDB, new byte[67]);
            Assert.Equal((616, 353), Read(Jpeg(616, 353, jfif, tables, quant)));
        }

        [Fact]
        public void ReadsAJpegsSizeAfterFillBytes()
        {
            var padded = new byte[] { 0xFF, 0xD8, 0xFF, 0xFF, 0xFF, 0xC2, 0, 17, 8, 0x01, 0x00, 0x02, 0x00, 3 }.Concat(new byte[9]);
            Assert.Equal((512, 256), Read(padded));
        }

        [Fact]
        public void AJpegWithExifHasNoTrustedSize()
        {
            // Exif may turn it on its side when shown.
            var exif = Segment(0xE1, "Exif\0\0"u8.ToArray().Concat(new byte[20]).ToArray());
            Assert.Null(Read(Jpeg(1920, 1080, exif)));
        }

        [Fact]
        public void AnXmpSegmentIsSkippedLikeAnyOther()
        {
            var xmp = Segment(0xE1, "http://ns.adobe.com/xap/1.0/\0"u8.ToArray());
            Assert.Equal((800, 450), Read(Jpeg(800, 450, xmp)));
        }

        [Fact]
        public void AJpegThatEndsBeforeItsFrameHeaderHasNoSize()
        {
            Assert.Null(Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 1, 2, 3 }));
            Assert.Null(Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xDA, 0, 4, 0, 0, 0, 0, 0, 0 }));
        }

        private static IEnumerable<byte> WebP(string chunk, byte[] data) =>
            "RIFF"u8.ToArray().Concat(LittleEndian(4 + 8 + data.Length)).Concat("WEBP"u8.ToArray())
                .Concat(System.Text.Encoding.ASCII.GetBytes(chunk)).Concat(LittleEndian(data.Length)).Concat(data);

        [Fact]
        public void ReadsALossyWebPsSize()
        {
            // Frame tag (3 bytes), start code, then 14-bit width and height.
            var data = new byte[] { 0, 0, 0, 0x9D, 0x01, 0x2A, 0x80, 0x07, 0x38, 0x04, 0, 0 };
            Assert.Equal((1920, 1080), Read(WebP("VP8 ", data)));
        }

        [Fact]
        public void ReadsALosslessWebPsSize()
        {
            // Signature, then width - 1 and height - 1 in 14 bits each: 300 x 200.
            int w = 299, h = 199;
            uint bits = (uint)w | (uint)h << 14;
            var data = new byte[] { 0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24), 0, 0, 0, 0, 0 };
            Assert.Equal((300, 200), Read(WebP("VP8L", data)));
        }

        [Fact]
        public void ReadsAnExtendedWebPsSize()
        {
            // Flags and reserved bytes, then the canvas's width - 1 and height - 1 in 24 bits each.
            var data = new byte[] { 0, 0, 0, 0, 0x7F, 0x07, 0x00, 0x37, 0x04, 0x00 };
            Assert.Equal((1920, 1080), Read(WebP("VP8X", data)));
        }

        [Fact]
        public void AnythingElseHasNoSize()
        {
            Assert.Null(Read("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()));
            Assert.Null(Read(new byte[] { 1, 2, 3 }));
            Assert.Null(Read(new byte[0]));
        }
    }
}
