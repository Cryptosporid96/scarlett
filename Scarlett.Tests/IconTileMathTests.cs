using Scarlett.Services.Library;
using System;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace Scarlett.Tests
{
    public class IconTileMathTests
    {
        private static byte[] Icon(int width, int height, int x0, int y0, int w, int h, byte alpha = 255)
        {
            var px = new byte[width * height * 4];
            for (int y = y0; y < y0 + h; y++)
                for (int x = x0; x < x0 + w; x++) px[(y * width + x) * 4 + 3] = alpha;
            return px;
        }

        [Fact]
        public void A_rows_icon_is_cut_to_its_picture()
        {
            // A 4 by 2 picture at (3, 5) in a 16 by 16 square.
            var (pixels, width, height) = IconTileMath.ForRow(Icon(16, 16, 3, 5, 4, 2), 16, 16);
            Assert.Equal((4, 2), (width, height));
            Assert.Equal(4 * 2 * 4, pixels.Length);
            for (int i = 3; i < pixels.Length; i += 4) Assert.Equal(255, pixels[i]);
        }

        [Fact]
        public void A_rows_icon_has_its_colours_multiplied_by_their_alpha()
        {
            var icon = new byte[] { 200, 100, 50, 128, /* clear, with colour left in it */ 255, 255, 255, 0 };
            var (pixels, width, height) = IconTileMath.ForRow(icon, 2, 1);
            Assert.Equal((1, 1), (width, height)); // the clear pixel is not part of the picture
            Assert.Equal(new byte[] { 100, 50, 25, 128 }, pixels);
        }

        [Fact]
        public void A_rows_icon_with_nothing_to_see_keeps_its_size()
        {
            var (pixels, width, height) = IconTileMath.ForRow(new byte[4 * 4 * 4], 4, 4);
            Assert.Equal((4, 4), (width, height));
            Assert.All(pixels, b => Assert.Equal(0, b));
        }

        [Fact]
        public void The_icon_is_six_tenths_of_a_tiles_shorter_side()
        {
            Assert.Equal(360, IconTileMath.Box(600, 900, background: false));
            Assert.Equal(258, IconTileMath.Box(920, 430, background: false));
            Assert.Equal(307, IconTileMath.Box(512, 512, background: false));
        }

        [Fact]
        public void A_page_background_has_a_smaller_icon()
        {
            Assert.Equal(389, IconTileMath.Box(1920, 1080, background: true));
        }

        [Fact]
        public void The_picture_is_where_the_visible_pixels_are()
        {
            // A Store app's logo: 66 pixels in the middle of an empty 256 pixel square.
            Assert.Equal((95, 95, 66, 66), IconTileMath.Picture(Icon(256, 256, 95, 95, 66, 66), 256, 256));
            Assert.Equal((0, 0, 256, 256), IconTileMath.Picture(Icon(256, 256, 0, 0, 256, 256), 256, 256));
            Assert.Equal((10, 20, 30, 5), IconTileMath.Picture(Icon(64, 48, 10, 20, 30, 5), 64, 48));
        }

        [Fact]
        public void Faint_pixels_and_an_empty_icon_do_not_count()
        {
            Assert.Equal((0, 0, 32, 32), IconTileMath.Picture(new byte[32 * 32 * 4], 32, 32));
            Assert.Equal((0, 0, 32, 32), IconTileMath.Picture(Icon(32, 32, 4, 4, 8, 8, alpha: 8), 32, 32));
            Assert.Equal((4, 4, 8, 8), IconTileMath.Picture(Icon(32, 32, 4, 4, 8, 8, alpha: 9), 32, 32));
        }

        [Fact]
        public void A_small_picture_is_scaled_up_to_the_box()
        {
            var fit = IconTileMath.Fit(256, 256, (95, 95, 66, 66), 360);
            Assert.Equal(360, fit.Width);
            Assert.Equal(360, fit.Height);
            Assert.True(fit.X + fit.Width <= fit.ScaledWidth);
            Assert.True(fit.Y + fit.Height <= fit.ScaledHeight);
            Assert.InRange(fit.ScaledWidth, 1390, 1400); // 256 * 360 / 66
        }

        [Fact]
        public void An_icon_that_fills_its_square_is_scaled_whole()
        {
            Assert.Equal((360, 360, 0, 0, 360, 360), IconTileMath.Fit(256, 256, (0, 0, 256, 256), 360));
        }

        [Fact]
        public void A_wide_picture_keeps_its_shape()
        {
            var fit = IconTileMath.Fit(256, 256, (28, 78, 200, 100), 300);
            Assert.Equal(300, fit.Width);
            Assert.Equal(150, fit.Height);
        }

        [Theory]
        [InlineData(1, 1, 1)]
        [InlineData(256, 256, 360)]
        [InlineData(48, 300, 258)]
        public void The_fit_never_leaves_the_scaled_icon_or_the_box(int width, int height, int box)
        {
            foreach (var picture in new[] { (0, 0, width, height), (width - 1, height - 1, 1, 1), (width / 3, height / 2, Math.Max(1, width / 3), Math.Max(1, height / 4)) })
            {
                var fit = IconTileMath.Fit(width, height, picture, box);
                Assert.InRange(fit.Width, 1, box);
                Assert.InRange(fit.Height, 1, box);
                Assert.True(fit.X >= 0 && fit.Y >= 0);
                Assert.True(fit.X + fit.Width <= fit.ScaledWidth);
                Assert.True(fit.Y + fit.Height <= fit.ScaledHeight);
            }
        }

        // ---------------------------------------------------------------- telling a drawn tile from other art

        private static void Chunk(Stream png, string kind, byte[] data)
        {
            var length = new byte[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length };
            png.Write(length);
            png.Write(System.Text.Encoding.ASCII.GetBytes(kind));
            png.Write(data);
            png.Write(new byte[4]); // the checksum, which is not read
        }

        private static MemoryStream Png(byte[] firstPixel, byte colourKind = 6, byte depth = 8, bool extraChunks = true)
        {
            var png = new MemoryStream();
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            Chunk(png, "IHDR", new byte[] { 0, 0, 2, 0x58, 0, 0, 3, 0x84, depth, colourKind, 0, 0, 0 });
            if (extraChunks)
            {
                Chunk(png, "sRGB", new byte[] { 0 });
                Chunk(png, "gAMA", new byte[] { 0, 0, 0xB1, 0x8F });
                Chunk(png, "pHYs", new byte[9]);
            }
            var rows = new MemoryStream();
            using (var packed = new ZLibStream(rows, CompressionLevel.Optimal, leaveOpen: true))
            {
                packed.WriteByte(1); // how the row is packed
                packed.Write(firstPixel);
                packed.Write(new byte[4096]);
            }
            Chunk(png, "IDAT", rows.ToArray());
            png.Position = 0;
            return png;
        }

        [Fact]
        public void A_tile_on_the_background_colour_is_a_drawn_tile()
        {
            Assert.True(IconTileMath.IsDrawn(Png(new byte[] { 0x2A, 0x2E, 0x31, 0xFF })));
            Assert.True(IconTileMath.IsDrawn(Png(new byte[] { 0x2A, 0x2E, 0x31, 0xFF }, extraChunks: false)));
        }

        [Fact]
        public void Other_pictures_are_not()
        {
            Assert.False(IconTileMath.IsDrawn(Png(new byte[] { 0x2A, 0x2E, 0x32, 0xFF })));
            Assert.False(IconTileMath.IsDrawn(Png(new byte[] { 0x2A, 0x2E, 0x31, 0x00 })));
            Assert.False(IconTileMath.IsDrawn(Png(new byte[] { 0x2A, 0x2E, 0x31, 0xFF }, colourKind: 2)));
            Assert.False(IconTileMath.IsDrawn(Png(new byte[] { 0x2A, 0x2E, 0x31, 0xFF }, depth: 16)));
            Assert.False(IconTileMath.IsDrawn(new MemoryStream(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46 }))); // a JPEG
            Assert.False(IconTileMath.IsDrawn(new MemoryStream()));
            Assert.False(IconTileMath.IsDrawn(new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0 })));
        }
    }
}
