using Scarlett.Extensions;
using System;
using System.Linq;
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
    }
}
