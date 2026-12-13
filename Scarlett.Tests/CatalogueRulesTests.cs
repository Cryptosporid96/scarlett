using Scarlett.Extensions;
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The catalogue's rules (CatalogueRules): allowed addresses, what Browse lists, states, updates, blocks and file checks.</summary>
    public sealed class CatalogueRulesTests
    {
        private static readonly Version AppVersion = new(0, 2, 6);
        private static readonly string Unknown = new('c', 64);

        private static ThemeIndex Installed(string id, string version, string hash) =>
            ThemeIndex.Empty.With(Theme(id, version, hash));

        private static InstalledTheme Theme(string id, string version, string hash) =>
            new(id, "Midnight", new InstalledVersion(PackageFolders.VersionFolder(version, hash), version, hash, DateTimeOffset.UnixEpoch), null);

        /// <summary>example.midnight 2.0.0 in the catalogue, which listed 1.0.0 before.</summary>
        private static CatalogueIndex WithEarlier(params JsonNode[] blocks)
        {
            var entry = CatalogueJson.Entry(version: "2.0.0");
            entry["earlier"] = new JsonArray(new JsonObject { ["version"] = "1.0.0", ["sha256"] = CatalogueJson.Hash(CatalogueJson.File(version: "1.0.0")) });
            return CatalogueJson.Parse(CatalogueJson.Index(1, entry).WithBlocks(blocks));
        }

        private static readonly string OldHash = CatalogueJson.Hash(CatalogueJson.File(version: "1.0.0"));

        // ── Addresses ────────────────────────────────────────────────────────

        [Theory]
        [InlineData(CatalogueRules.IndexUrl)]
        [InlineData(CatalogueRules.Origin + "themes/a.b/1.0.0/a.b-1.0.0.scarlett-theme")]
        [InlineData(CatalogueRules.Origin + "shots/thumb.webp")]
        public void CatalogueAddressesAreAllowed(string url) => Assert.True(CatalogueRules.AllowedUrl(url));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("http://eltarras.github.io/scarlett-catalogue/v1/index.json")]
        [InlineData("https://example.com/scarlett-catalogue/v1/index.json")]
        [InlineData("https://eltarras.github.io.evil.example/scarlett-catalogue/v1/index.json")]
        [InlineData("https://eltarras.github.io/scarlett-catalogue-evil/v1/index.json")]
        [InlineData("https://eltarras.github.io/scarlett-catalogue")]
        [InlineData("https://eltarras.github.io/other/v1/index.json")]
        [InlineData("https://user@eltarras.github.io/scarlett-catalogue/v1/index.json")]
        [InlineData("https://user:pass@eltarras.github.io/scarlett-catalogue/v1/index.json")]
        [InlineData("https://eltarras.github.io:8443/scarlett-catalogue/v1/index.json")]
        [InlineData("HTTPS://ELTARRAS.GITHUB.IO/scarlett-catalogue/v1/index.json")]
        [InlineData("https://eltarras.github.io/Scarlett-Catalogue/v1/index.json")]
        [InlineData(CatalogueRules.Origin + "v1/index.json?x=1")]
        [InlineData(CatalogueRules.Origin + "v1/index.json#top")]
        [InlineData(CatalogueRules.Origin + "../other/index.json")]
        [InlineData(CatalogueRules.Origin + "v1/../../other/index.json")]
        [InlineData(CatalogueRules.Origin + "v1/%2e%2e/index.json")]
        [InlineData(CatalogueRules.Origin + "v1/index%2Ejson")]
        [InlineData(CatalogueRules.Origin + "v1\\index.json")]
        [InlineData(CatalogueRules.Origin + "v1/index json")]
        [InlineData(CatalogueRules.Origin + "v1/index\u0001.json")]
        [InlineData(CatalogueRules.Origin + "v1/indéx.json")]
        [InlineData(CatalogueRules.Origin + "v1/@index.json")]
        public void OtherAddressesAreRefused(string? url) => Assert.False(CatalogueRules.AllowedUrl(url));

        [Fact]
        public void AddressesLongerThanThreeHundredCharactersAreRefused()
        {
            string at300 = CatalogueRules.Origin + new string('a', 300 - CatalogueRules.Origin.Length);
            Assert.True(CatalogueRules.AllowedUrl(at300));
            Assert.False(CatalogueRules.AllowedUrl(at300 + "a"));
        }

        // ── What Browse lists ────────────────────────────────────────────────

        private static JsonObject Sample(string id)
        {
            var entry = CatalogueJson.Entry(id: id);
            entry["sample"] = true;
            return entry;
        }

        [Fact]
        public void WithOnlySamplesTheSamplesAreListed()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1, Sample("samples.one"), Sample("samples.two")));
            Assert.Equal(new[] { "samples.one", "samples.two" }, CatalogueRules.Listed(index).Select(e => e.Id));
            Assert.True(CatalogueRules.SamplesShown(index));
        }

        [Fact]
        public void OneRealThemeHidesTheSamples()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1, Sample("samples.one"), CatalogueJson.Entry(id: "example.real"), Sample("samples.two")));
            Assert.Equal(new[] { "example.real" }, CatalogueRules.Listed(index).Select(e => e.Id));
            Assert.False(CatalogueRules.SamplesShown(index));
        }

        [Fact]
        public void WhenTheOnlyRealThemeIsBlockedTheSamplesComeBack()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1, Sample("samples.one"), CatalogueJson.Entry(id: "example.real"))
                .WithBlocks(CatalogueJson.Block(id: "example.real")));
            Assert.Equal(new[] { "samples.one" }, CatalogueRules.Listed(index).Select(e => e.Id));
            Assert.True(CatalogueRules.SamplesShown(index));
        }

        [Fact]
        public void ABlockedSampleIsNeverListed()
        {
            var bySample = CatalogueJson.Parse(CatalogueJson.Index(1, Sample("samples.one"), Sample("samples.two"))
                .WithBlocks(CatalogueJson.Block(id: "samples.one")));
            Assert.Equal(new[] { "samples.two" }, CatalogueRules.Listed(bySample).Select(e => e.Id));

            var allBlocked = CatalogueJson.Parse(CatalogueJson.Index(1, Sample("samples.one"))
                .WithBlocks(CatalogueJson.Block(sha256: CatalogueJson.Hash(CatalogueJson.File("samples.one")))));
            Assert.Empty(CatalogueRules.Listed(allBlocked));
            Assert.False(CatalogueRules.SamplesShown(allBlocked));
            Assert.Empty(CatalogueRules.Listed(CatalogueIndex.Empty));
        }

        [Fact]
        public void BlockedThemesAreNotListedAndTheOrderIsKept()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1,
                    CatalogueJson.Entry(id: "example.c"), CatalogueJson.Entry(id: "example.byid"), CatalogueJson.Entry(id: "example.a"),
                    CatalogueJson.Entry(id: "example.byhash"), CatalogueJson.Entry(id: "example.b"))
                .WithBlocks(CatalogueJson.Block(id: "example.byid", reason: "withdrawn"),
                    CatalogueJson.Block(sha256: CatalogueJson.Hash(CatalogueJson.File("example.byhash")), reason: "malicious")));
            Assert.Equal(new[] { "example.c", "example.a", "example.b" }, CatalogueRules.Listed(index).Select(e => e.Id));
        }

        // ── States ───────────────────────────────────────────────────────────

        [Fact]
        public void ANewThemeIsNotInstalled()
        {
            var entry = WithEarlier().Themes[0];
            Assert.Equal(EntryState.NotInstalled, CatalogueRules.StateOf(entry, ThemeIndex.Empty, AppVersion));
            Assert.Equal(EntryState.NotInstalled, CatalogueRules.StateOf(entry, Installed("example.other", "2.0.0", entry.File.Sha256), AppVersion));
        }

        [Fact]
        public void TheSameOrAHigherVersionIsInstalled()
        {
            var entry = WithEarlier().Themes[0];
            Assert.Equal(EntryState.Installed, CatalogueRules.StateOf(entry, Installed(entry.Id, "2.0.0", entry.File.Sha256), AppVersion));
            Assert.Equal(EntryState.Installed, CatalogueRules.StateOf(entry, Installed(entry.Id, "2.0", Unknown), AppVersion));
            Assert.Equal(EntryState.Installed, CatalogueRules.StateOf(entry, Installed(entry.Id, "3.0.0", Unknown), AppVersion));
        }

        [Fact]
        public void ALowerVersionFromTheCatalogueHasAnUpdate()
        {
            var entry = WithEarlier().Themes[0];
            Assert.Equal(EntryState.UpdateAvailable, CatalogueRules.StateOf(entry, Installed(entry.Id, "1.0.0", OldHash), AppVersion));
        }

        [Fact]
        public void ALowerVersionNotFromTheCatalogueIsJustInstalled()
        {
            var entry = WithEarlier().Themes[0];
            Assert.Equal(EntryState.Installed, CatalogueRules.StateOf(entry, Installed(entry.Id, "1.0.0", Unknown), AppVersion));
        }

        [Fact]
        public void NeedsNewerScarlettIsOnlyForAThemeNotInstalled()
        {
            var entry = WithEarlier().Themes[0] with { RequiresScarlett = "9.0.0" };
            Assert.Equal(EntryState.NeedsNewerScarlett, CatalogueRules.StateOf(entry, ThemeIndex.Empty, AppVersion));
            // Installed, it works as it is: a lower version whose update needs a newer Scarlett has no update to offer.
            Assert.Equal(EntryState.Installed, CatalogueRules.StateOf(entry, Installed(entry.Id, "1.0.0", OldHash), AppVersion));
            Assert.Equal(EntryState.Installed, CatalogueRules.StateOf(entry, Installed(entry.Id, "1.0.0", Unknown), AppVersion));
            Assert.Equal(EntryState.Installed, CatalogueRules.StateOf(entry, Installed(entry.Id, "2.0.0", entry.File.Sha256), AppVersion));
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("0.2.6", false)]
        [InlineData("0.2.5", false)]
        [InlineData("0.2", false)]
        [InlineData("0.1.9", false)]
        [InlineData("0.2.6.9", false)]
        [InlineData("0.2.7", true)]
        [InlineData("0.3", true)]
        [InlineData("1.0.0", true)]
        [InlineData("99999999999999999999.0", true)]
        public void NeedsNewerScarlettComparesTheFirstThreeParts(string? requires, bool needsNewer)
        {
            var entry = CatalogueJson.Only(CatalogueJson.Entry())! with { RequiresScarlett = requires };
            Assert.Equal(needsNewer, CatalogueRules.NeedsNewerScarlett(entry, AppVersion));
        }

        [Fact]
        public void AScarlettVersionWithoutAThirdPartCountsItAsZero()
        {
            var entry = CatalogueJson.Only(CatalogueJson.Entry())! with { RequiresScarlett = "0.2.1" };
            Assert.True(CatalogueRules.NeedsNewerScarlett(entry, new Version(0, 2)));
            Assert.False(CatalogueRules.NeedsNewerScarlett(entry with { RequiresScarlett = "0.2.0" }, new Version(0, 2)));
            Assert.False(CatalogueRules.NeedsNewerScarlett(entry, new Version(0, 2, 6, 262)));
        }

        // ── From the catalogue, updates, blocks ──────────────────────────────

        [Fact]
        public void AFileIsFromTheCatalogueByItsIdAndACurrentOrEarlierHash()
        {
            var index = WithEarlier();
            var entry = index.Themes[0];
            Assert.True(CatalogueRules.FromCatalogue(index, entry.Id, entry.File.Sha256));
            Assert.True(CatalogueRules.FromCatalogue(index, entry.Id, OldHash));
            Assert.True(CatalogueRules.FromCatalogue(index, entry.Id, OldHash.ToUpperInvariant()));
            Assert.False(CatalogueRules.FromCatalogue(index, entry.Id, Unknown));
            Assert.False(CatalogueRules.FromCatalogue(index, "example.other", entry.File.Sha256));
            Assert.False(CatalogueRules.FromCatalogue(index, "example.other", OldHash));
        }

        [Fact]
        public void AnUpdateIsOfferedForACatalogueCopyOfALowerVersion()
        {
            var index = WithEarlier();
            Assert.Same(index.Themes[0], CatalogueRules.UpdateFor(index, Theme("example.midnight", "1.0.0", OldHash), AppVersion));
        }

        [Fact]
        public void NoUpdateIsOfferedOtherwise()
        {
            var index = WithEarlier();
            var entry = index.Themes[0];
            // Not from the catalogue.
            Assert.Null(CatalogueRules.UpdateFor(index, Theme(entry.Id, "1.0.0", Unknown), AppVersion));
            // Not in the catalogue at all.
            Assert.Null(CatalogueRules.UpdateFor(index, Theme("example.other", "1.0.0", OldHash), AppVersion));
            // The same version, or a higher one.
            Assert.Null(CatalogueRules.UpdateFor(index, Theme(entry.Id, "2.0.0", entry.File.Sha256), AppVersion));
            Assert.Null(CatalogueRules.UpdateFor(index, Theme(entry.Id, "3.0.0", OldHash), AppVersion));
            // Blocked by ID, or the new file blocked by its hash.
            Assert.Null(CatalogueRules.UpdateFor(WithEarlier(CatalogueJson.Block(id: entry.Id)), Theme(entry.Id, "1.0.0", OldHash), AppVersion));
            Assert.Null(CatalogueRules.UpdateFor(WithEarlier(CatalogueJson.Block(sha256: entry.File.Sha256)), Theme(entry.Id, "1.0.0", OldHash), AppVersion));
            // Needs a newer Scarlett.
            var needsNewer = index with { Themes = new[] { entry with { RequiresScarlett = "0.3.0" } } };
            Assert.Null(CatalogueRules.UpdateFor(needsNewer, Theme(entry.Id, "1.0.0", OldHash), AppVersion));
        }

        [Fact]
        public void TheMostSeriousBlockIsGiven()
        {
            string hash = CatalogueJson.Hash(CatalogueJson.File());
            var index = CatalogueJson.Parse(CatalogueJson.Index(1).WithBlocks(
                CatalogueJson.Block(id: "example.midnight", reason: "withdrawn"),
                CatalogueJson.Block(sha256: hash, reason: "broken"),
                CatalogueJson.Block(id: "example.other", reason: "withdrawn"),
                CatalogueJson.Block(sha256: Unknown, reason: "malicious", note: "Bad.")));
            Assert.Equal(BlockReason.Broken, CatalogueRules.BlockOf(index, "example.midnight", hash)!.Reason);
            Assert.Equal(BlockReason.Withdrawn, CatalogueRules.BlockOf(index, "example.midnight", Unknown.Replace('c', 'd'))!.Reason);
            var malicious = CatalogueRules.BlockOf(index, "example.midnight", Unknown.ToUpperInvariant());
            Assert.Equal((BlockReason.Malicious, "Bad."), (malicious!.Reason, malicious.Note));
            Assert.Equal(BlockReason.Broken, CatalogueRules.BlockOf(index, null, hash)!.Reason);
            Assert.Null(CatalogueRules.BlockOf(index, "example.free", Unknown.Replace('c', 'd')));
            Assert.Null(CatalogueRules.BlockOf(index, null, null));
            Assert.Null(CatalogueRules.BlockOf(CatalogueIndex.Empty, "example.midnight", hash));
        }

        // ── Downloaded files and checked archives ────────────────────────────

        [Fact]
        public void ADownloadIsTheEntrysFileOnlyAtItsSizeAndHash()
        {
            byte[] file = CatalogueJson.File();
            var entry = CatalogueJson.Only(CatalogueJson.Entry(file: file))!;
            Assert.True(CatalogueRules.IsListedFile(entry, file));
            Assert.False(CatalogueRules.IsListedFile(entry, file.Concat(new byte[] { 0 }).ToArray()));
            Assert.False(CatalogueRules.IsListedFile(entry, file.AsSpan(0, file.Length - 1)));
            byte[] changed = (byte[])file.Clone();
            changed[0] ^= 1;
            Assert.False(CatalogueRules.IsListedFile(entry, changed));
            Assert.False(CatalogueRules.IsListedFile(entry, ReadOnlySpan<byte>.Empty));
        }

        [Fact]
        public void ACheckedArchiveIsTheEntrysByIdAndVersion()
        {
            var entry = CatalogueJson.Only(CatalogueJson.Entry())!;
            Assert.True(CatalogueRules.IsEntrysTheme(entry, "example.midnight", "1.0.0"));
            Assert.False(CatalogueRules.IsEntrysTheme(entry, "example.other", "1.0.0"));
            Assert.False(CatalogueRules.IsEntrysTheme(entry, "example.midnight", "1.0.1"));
            Assert.False(CatalogueRules.IsEntrysTheme(entry, "Example.Midnight", "1.0.0"));
            Assert.False(CatalogueRules.IsEntrysTheme(entry, null, "1.0.0"));
            Assert.False(CatalogueRules.IsEntrysTheme(entry, "example.midnight", null));
        }

        // ── Pictures ─────────────────────────────────────────────────────────

        [Fact]
        public void ALossyHeaderGivesItsSize()
        {
            Assert.Equal<(int, int)?>((640, 400), CatalogueRules.WebPSize(WebPHeaders.Lossy(640, 400)));
            // The top two bits of each field are the scale, not the size.
            Assert.Equal<(int, int)?>((640, 400), CatalogueRules.WebPSize(WebPHeaders.Lossy(640 | 0xC000, 400 | 0x4000)));
            Assert.Equal<(int, int)?>((16383, 16383), CatalogueRules.WebPSize(WebPHeaders.Lossy(16383, 16383)));
            Assert.Null(CatalogueRules.WebPSize(WebPHeaders.Lossy(0, 400)));
        }

        [Fact]
        public void ALosslessHeaderGivesItsSize()
        {
            Assert.Equal<(int, int)?>((1, 1), CatalogueRules.WebPSize(WebPHeaders.Lossless(1, 1)));
            Assert.Equal<(int, int)?>((640, 400), CatalogueRules.WebPSize(WebPHeaders.Lossless(640, 400)));
            Assert.Equal<(int, int)?>((16384, 16384), CatalogueRules.WebPSize(WebPHeaders.Lossless(16384, 16384)));
        }

        [Fact]
        public void AnExtendedHeaderGivesItsCanvas()
        {
            Assert.Equal<(int, int)?>((4096, 2304), CatalogueRules.WebPSize(WebPHeaders.Extended(4096, 2304)));
            Assert.Equal<(int, int)?>((16_000_000, 1), CatalogueRules.WebPSize(WebPHeaders.Extended(16_000_000, 1)));
            Assert.Equal<(int, int)?>((1 << 24, 1 << 24), CatalogueRules.WebPSize(WebPHeaders.Extended(1 << 24, 1 << 24)));
        }

        [Fact]
        public void APictureIsUsableUpTo4096ASide()
        {
            Assert.True(CatalogueRules.IsUsablePicture(WebPHeaders.Lossy(4096, 4096)));
            Assert.True(CatalogueRules.IsUsablePicture(WebPHeaders.Lossless(4096, 1)));
            Assert.True(CatalogueRules.IsUsablePicture(WebPHeaders.Extended(1, 4096)));
            Assert.True(CatalogueRules.IsUsablePicture(WebPHeaders.Lossy(1, 1)));

            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Lossy(4097, 4096)));
            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Lossy(4096, 4097)));
            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Lossy(16383, 16383)));
            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Lossless(4097, 100)));
            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Lossless(16384, 16384)));
            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Extended(16_000_000, 16_000_000)));
            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Extended(100, 4097)));
        }

        [Fact]
        public void AnAnimatedPictureIsNotUsable()
        {
            Assert.True(CatalogueRules.IsUsablePicture(WebPHeaders.Extended(640, 400)));
            Assert.False(CatalogueRules.IsUsablePicture(WebPHeaders.Extended(640, 400, animated: true)));
        }

        [Fact]
        public void ATruncatedHeaderIsNoSize()
        {
            foreach (var whole in new[] { WebPHeaders.Lossy(640, 400), WebPHeaders.Lossless(640, 400), WebPHeaders.Extended(640, 400) })
            {
                Assert.NotNull(CatalogueRules.WebPSize(whole));
                for (int length = 0; length < whole.Length; length++)
                {
                    Assert.Null(CatalogueRules.WebPSize(whole.AsSpan(0, length)));
                    Assert.False(CatalogueRules.IsUsablePicture(whole.AsSpan(0, length)));
                }
            }
        }

        [Fact]
        public void BytesThatArentAWebPHeaderAreNoSize()
        {
            byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 2, 0x80, 0, 0, 1, 0x90, 8, 6, 0, 0, 0, 0 };
            byte[] jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            Assert.Null(CatalogueRules.WebPSize(png));
            Assert.Null(CatalogueRules.WebPSize(jpeg));
            Assert.False(CatalogueRules.IsUsablePicture(png));
            Assert.False(CatalogueRules.IsUsablePicture(jpeg));

            byte[] wave = WebPHeaders.Lossy(640, 400);
            wave[8] = (byte)'W'; wave[9] = (byte)'A'; wave[10] = (byte)'V'; wave[11] = (byte)'E';
            Assert.Null(CatalogueRules.WebPSize(wave));

            byte[] noStartCode = WebPHeaders.Lossy(640, 400);
            noStartCode[23] = 0x9C;
            Assert.Null(CatalogueRules.WebPSize(noStartCode));

            byte[] noSignature = WebPHeaders.Lossless(640, 400);
            noSignature[20] = 0x2E;
            Assert.Null(CatalogueRules.WebPSize(noSignature));

            byte[] otherChunk = WebPHeaders.Extended(640, 400);
            otherChunk[12] = (byte)'A'; otherChunk[13] = (byte)'L'; otherChunk[14] = (byte)'P'; otherChunk[15] = (byte)'H';
            Assert.Null(CatalogueRules.WebPSize(otherChunk));
        }
    }

    /// <summary>WebP files as far as their headers: enough for CatalogueRules.WebPSize, nothing a decoder would show.</summary>
    internal static class WebPHeaders
    {
        /// <summary>A lossy ("VP8 ") picture; the fields are written as given, so the top two (scale) bits can be set.</summary>
        public static byte[] Lossy(int width, int height, string tail = "") =>
            Riff("VP8 ", new byte[] { 0x10, 0x02, 0x00, 0x9D, 0x01, 0x2A, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8) }, tail);

        /// <summary>A lossless ("VP8L") picture, 1 to 16384 a side.</summary>
        public static byte[] Lossless(int width, int height, string tail = "")
        {
            uint bits = (uint)(width - 1) | (uint)(height - 1) << 14;
            return Riff("VP8L", new byte[] { 0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24) }, tail);
        }

        /// <summary>An extended ("VP8X") picture, 1 to 2^24 a side, animated or not.</summary>
        public static byte[] Extended(int width, int height, bool animated = false, string tail = "")
        {
            int w = width - 1, h = height - 1;
            byte flags = animated ? (byte)0x02 : (byte)0x00;
            return Riff("VP8X", new byte[] { flags, 0, 0, 0, (byte)w, (byte)(w >> 8), (byte)(w >> 16), (byte)h, (byte)(h >> 8), (byte)(h >> 16) }, tail);
        }

        // RIFF, size, WEBP, then one chunk: its FourCC, its size, the data and a tail that makes otherwise equal pictures differ.
        private static byte[] Riff(string fourCc, byte[] data, string tail)
        {
            byte[] extra = Encoding.ASCII.GetBytes(tail);
            int chunk = data.Length + extra.Length;
            var file = new byte[20 + chunk];
            Encoding.ASCII.GetBytes("RIFF").CopyTo(file, 0);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 12 + chunk);
            Encoding.ASCII.GetBytes("WEBP").CopyTo(file, 8);
            Encoding.ASCII.GetBytes(fourCc).CopyTo(file, 12);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), chunk);
            data.CopyTo(file, 20);
            extra.CopyTo(file, 20 + data.Length);
            return file;
        }
    }
}
