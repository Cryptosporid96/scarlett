using Scarlett.Extensions;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Browse themes as the pages decide it (CataloguePage): a tile's mark, dimming, second line and picture, what the grid
    /// says without tiles, a catalogue theme's main row, and how a block or an update shows on an installed theme and on a
    /// hand import.
    /// </summary>
    public sealed class CataloguePageTests
    {
        private static readonly string FileHash = new('a', 64), OtherHash = new('b', 64), PictureHash = new('d', 64);

        private static CataloguePicture Picture(string name) =>
            new(CatalogueRules.Origin + "shots/" + name, 1600, 1000, PictureHash);

        private static CatalogueEntry Entry(string id = "example.midnight", string version = "1.0.0", string? author = "Ada",
            CataloguePicture? thumb = null, CataloguePicture[]? screenshots = null, bool sample = false, string hash = "") =>
            new(id, "Midnight", author, "Dark and quiet.", version,
                new CatalogueFile(CatalogueRules.Origin + $"themes/{id}/{version}/{id}-{version}.scarlett-theme", 1000, hash.Length > 0 ? hash : FileHash),
                Array.Empty<CatalogueEarlier>(), null, null, thumb, screenshots ?? Array.Empty<CataloguePicture>(), sample);

        private static CatalogueIndex Index(CatalogueEntry[] themes, params CatalogueBlock[] blocked) => new(1, null, themes, blocked);

        private static InstalledTheme Installed(string id, string hash) =>
            new(id, "Midnight", new InstalledVersion(PackageFolders.VersionFolder("1.0.0", hash), "1.0.0", hash, DateTimeOffset.UnixEpoch), null);

        // ── Tiles ────────────────────────────────────────────────────────────

        [Theory]
        [InlineData(nameof(EntryState.NotInstalled), nameof(TileMark.None), false)]
        [InlineData(nameof(EntryState.Installed), nameof(TileMark.Installed), false)]
        [InlineData(nameof(EntryState.UpdateAvailable), nameof(TileMark.Update), false)]
        [InlineData(nameof(EntryState.NeedsNewerScarlett), nameof(TileMark.NeedsNewer), true)]
        public void ATilesMarkAndDimmingFollowHowTheEntryStands(string stateName, string markName, bool dimmed)
        {
            var state = Enum.Parse<EntryState>(stateName);
            var mark = Enum.Parse<TileMark>(markName);
            Assert.Equal(mark, CataloguePage.MarkOf(state));
            Assert.Equal(dimmed, CataloguePage.Dimmed(state));
        }

        [Fact]
        public void ATileShowsItsThumbElseItsFirstScreenshotElseNothing()
        {
            var thumb = Picture("thumb.webp");
            var first = Picture("1.webp");
            Assert.Equal((thumb, true), CataloguePage.TilePicture(Entry(thumb: thumb, screenshots: new[] { first })));
            Assert.Equal((first, false), CataloguePage.TilePicture(Entry(screenshots: new[] { first, Picture("2.webp") })));
            Assert.Equal(((CataloguePicture?)null, false), CataloguePage.TilePicture(Entry()));
        }

        [Fact]
        public void ASampleIsSaidAfterTheAuthorOrAlone()
        {
            Assert.True(CataloguePage.ShowsSample(Entry(sample: true)));
            Assert.False(CataloguePage.ShowsSample(Entry()));
            Assert.Equal("By Ada", CataloguePage.SecondLine("By Ada", sample: false, "Sample"));
            Assert.Equal("By Ada · Sample", CataloguePage.SecondLine("By Ada", sample: true, "Sample"));
            Assert.Equal("Sample", CataloguePage.SecondLine(null, sample: true, "Sample"));
            Assert.Equal("", CataloguePage.SecondLine(null, sample: false, "Sample"));
        }

        // ── The grid without tiles ───────────────────────────────────────────

        [Theory]
        [InlineData(nameof(CatalogueSource.None), 0, true, nameof(BrowseText.Loading), false)]
        [InlineData(nameof(CatalogueSource.None), 0, false, nameof(BrowseText.Offline), true)]
        [InlineData(nameof(CatalogueSource.Saved), 0, false, nameof(BrowseText.Empty), false)]
        [InlineData(nameof(CatalogueSource.Fresh), 0, true, nameof(BrowseText.Empty), false)]
        [InlineData(nameof(CatalogueSource.Fresh), 3, false, nameof(BrowseText.None), false)]
        [InlineData(nameof(CatalogueSource.Saved), 3, true, nameof(BrowseText.None), false)]
        public void TheGridSaysLoadingOfflineOrEmptyOnlyWithoutTiles(string sourceName, int listed, bool loading, string textName, bool tryAgain)
        {
            var source = Enum.Parse<CatalogueSource>(sourceName);
            var text = Enum.Parse<BrowseText>(textName);
            Assert.Equal(text, CataloguePage.TextOf(source, listed, loading));
            Assert.Equal(tryAgain, CataloguePage.OffersTryAgain(source, loading));
        }

        // ── What a theme changes, in words ───────────────────────────────────

        [Theory]
        [InlineData(0, 0, 32, "Values")]                    // tokens only
        [InlineData(2, 0, 5, "Screens,Values")]
        [InlineData(1, 3, 0, "Screens,Templates")]
        [InlineData(1, 1, 1, "Screens,Templates,Values")]
        [InlineData(0, 4, 0, "Templates")]
        [InlineData(0, 0, 0, "")]                           // nothing to say: the row isn't shown
        public void AThemesChangesAreNamedWithoutCountsOrZeroes(int screens, int templates, int values, string expected)
        {
            var parts = CataloguePage.ChangedParts(new CatalogueChanges(screens, templates, values));
            Assert.Equal(expected, string.Join(",", parts));
        }

        // ── A download's progress ────────────────────────────────────────────

        [Theory]
        [InlineData(0, 1000, 0)]
        [InlineData(99, 1000, 0)]
        [InlineData(100, 1000, 10)]
        [InlineData(999, 1000, 90)]
        [InlineData(1000, 1000, 100)]
        [InlineData(5000, 1000, 100)] // more than listed never reads past 100
        [InlineData(500, 0, 0)]       // a size that makes no sense
        [InlineData(500, -1, 0)]
        [InlineData(-5, 1000, 0)]
        [InlineData(8L * 1024 * 1024, 8L * 1024 * 1024, 100)]
        public void ADownloadsProgressIsSaidInStepsOfTen(long bytes, long size, int step)
        {
            Assert.Equal(step, CataloguePage.ProgressStep(bytes, size));
        }

        // ── A catalogue theme's page ─────────────────────────────────────────

        [Theory]
        [InlineData(nameof(EntryState.NotInstalled), nameof(CatalogueAction.Install))]
        [InlineData(nameof(EntryState.UpdateAvailable), nameof(CatalogueAction.Update))]
        [InlineData(nameof(EntryState.Installed), nameof(CatalogueAction.OpenInstalled))]
        [InlineData(nameof(EntryState.NeedsNewerScarlett), nameof(CatalogueAction.Blocked))]
        public void TheMainRowFollowsHowTheEntryStands(string stateName, string actionName)
        {
            var state = Enum.Parse<EntryState>(stateName);
            var action = Enum.Parse<CatalogueAction>(actionName);
            Assert.Equal(action, CataloguePage.ActionOf(state));
        }

        [Fact]
        public void AnEntryIsFoundByItsId()
        {
            var entries = new[] { Entry("example.a"), Entry("example.b") };
            Assert.Same(entries[1], CataloguePage.Find(entries, "example.b"));
            Assert.Null(CataloguePage.Find(entries, "example.c"));
        }

        // ── An installed theme ───────────────────────────────────────────────

        [Theory]
        [InlineData(nameof(BlockReason.Malicious), nameof(CatalogueStanding.Blocked))]
        [InlineData(nameof(BlockReason.Broken), nameof(CatalogueStanding.Blocked))]
        [InlineData(nameof(BlockReason.Withdrawn), nameof(CatalogueStanding.Withdrawn))]
        public void BrokenAndMaliciousBlockAndWithdrawnIsOnlySaid(string reasonName, string standingName)
        {
            var reason = Enum.Parse<BlockReason>(reasonName);
            var standing = Enum.Parse<CatalogueStanding>(standingName);
            var block = new CatalogueBlock("example.midnight", null, reason, null);
            Assert.Equal(standing, CataloguePage.StandingOf(block));
            // Reset theme is offered only for a blocked theme in use.
            Assert.Equal(standing == CatalogueStanding.Blocked, CataloguePage.OffersReset(block, inUse: true));
            Assert.False(CataloguePage.OffersReset(block, inUse: false));
            Assert.Equal(CatalogueStanding.None, CataloguePage.StandingOf(null));
        }

        [Fact]
        public void TheListsNoteIsTheBlockThenTheThemesOwnThenTheUpdate()
        {
            var broken = new CatalogueBlock(null, FileHash, BlockReason.Broken, "Stops Home from loading.");
            var withdrawn = new CatalogueBlock("example.midnight", null, BlockReason.Withdrawn, null);
            var update = Entry(version: "2.0.0");
            Assert.Equal(ListNote.Blocked, CataloguePage.NoteOf(broken, hasOwnNote: true, update));
            Assert.Equal(ListNote.OwnNote, CataloguePage.NoteOf(null, hasOwnNote: true, update));
            Assert.Equal(ListNote.Update, CataloguePage.NoteOf(null, hasOwnNote: false, update));
            Assert.Equal(ListNote.Update, CataloguePage.NoteOf(withdrawn, hasOwnNote: false, update));
            Assert.Equal(ListNote.None, CataloguePage.NoteOf(withdrawn, hasOwnNote: false, null));
        }

        [Fact]
        public void AnInstalledThemeIsFromTheCatalogueWhenItsFileIsListed()
        {
            var index = Index(new[] { Entry() });
            Assert.True(CataloguePage.FromCatalogue(index, Installed("example.midnight", FileHash)));
            Assert.False(CataloguePage.FromCatalogue(index, Installed("example.midnight", OtherHash)));
            Assert.False(CataloguePage.FromCatalogue(index, Installed("example.other", FileHash)));
            Assert.False(CataloguePage.FromCatalogue(index, null));
        }

        // ── A hand import ────────────────────────────────────────────────────

        [Fact]
        public void AHandImportIsRefusedWhenItsIdOrFileIsBlockedAsBrokenOrMalicious()
        {
            var index = Index(Array.Empty<CatalogueEntry>(),
                new CatalogueBlock("example.bad", null, BlockReason.Malicious, "Harmful."),
                new CatalogueBlock(null, FileHash, BlockReason.Broken, null),
                new CatalogueBlock("example.gone", null, BlockReason.Withdrawn, null));
            Assert.Equal(BlockReason.Malicious, CataloguePage.RefusedImport(index, "example.bad", OtherHash)?.Reason);
            Assert.Equal("Harmful.", CataloguePage.RefusedImport(index, "example.bad", null)?.Note);
            Assert.Equal(BlockReason.Broken, CataloguePage.RefusedImport(index, null, FileHash)?.Reason);
            Assert.Equal(BlockReason.Broken, CataloguePage.RefusedImport(index, "example.fine", FileHash)?.Reason);
            Assert.Null(CataloguePage.RefusedImport(index, "example.gone", OtherHash));
            Assert.Null(CataloguePage.RefusedImport(index, "example.fine", OtherHash));
            Assert.Null(CataloguePage.RefusedImport(CatalogueIndex.Empty, "example.bad", FileHash));
        }
    }
}
