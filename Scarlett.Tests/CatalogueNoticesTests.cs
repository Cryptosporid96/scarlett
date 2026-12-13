using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Surfaces.Themes;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The catalogue's background notices (CatalogueNotices): each update of a theme from the catalogue and each block of
    /// the theme in use is said once, updates only while update messages are on, and only with an imported theme installed.
    /// </summary>
    public sealed class CatalogueNoticesTests
    {
        private static readonly Version AppVersion = new(0, 2, 6);
        private static readonly string OldHash = new('1', 64), NewHash = new('2', 64), HandHash = new('3', 64);

        private static CatalogueEntry Entry(string id, string version = "2.0.0", string? requires = null) =>
            new(id, id, null, null, version,
                new CatalogueFile(CatalogueRules.Origin + $"themes/{id}/{version}/{id}-{version}.scarlett-theme", 1000, NewHash),
                new[] { new CatalogueEarlier("1.0.0", OldHash) }, requires, null, null, Array.Empty<CataloguePicture>(), false);

        private static InstalledTheme Theme(string id, string name, string hash = "") =>
            new(id, name, new InstalledVersion(PackageFolders.VersionFolder("1.0.0", hash.Length > 0 ? hash : OldHash), "1.0.0",
                hash.Length > 0 ? hash : OldHash, DateTimeOffset.UnixEpoch), null);

        private static ThemeIndex Installed(params InstalledTheme[] themes) =>
            themes.Aggregate(ThemeIndex.Empty, (index, theme) => index.With(theme));

        private static CatalogueIndex Index(CatalogueEntry[] themes, params CatalogueBlock[] blocked) => new(3, null, themes, blocked);

        [Fact]
        public void OnlyImportedThemesStartTheBackgroundCheck()
        {
            Assert.False(CatalogueNotices.ChecksInBackground(ThemeIndex.Empty));
            Assert.True(CatalogueNotices.ChecksInBackground(Installed(Theme("example.a", "A"))));
        }

        [Fact]
        public void AnUpdateIsSaidOnceAndCountedWhileItWaits()
        {
            var index = Index(new[] { Entry("example.a") });
            var installed = Installed(Theme("example.a", "A"));
            var first = CatalogueNotices.Decide(index, installed, ThemeLoader.DefaultId, AppVersion, Array.Empty<string>(), updateNotify: true);
            Assert.Equal("example.a", Assert.Single(first.Updates).Installed.Id);
            Assert.Equal("2.0.0", first.Updates[0].Entry.Version);
            Assert.Equal(new[] { "example.a@2.0.0" }, first.Announced);
            Assert.Equal(1, first.Waiting);

            var again = CatalogueNotices.Decide(index, installed, ThemeLoader.DefaultId, AppVersion, first.Announced, updateNotify: true);
            Assert.Empty(again.Updates);
            Assert.Empty(again.Announced);
            Assert.False(again.SaysAnything);
            Assert.Equal(1, again.Waiting);
        }

        [Fact]
        public void UpdatesAreRememberedButNotSaidWithUpdateMessagesOff()
        {
            var index = Index(new[] { Entry("example.a"), Entry("example.b") });
            var notices = CatalogueNotices.Decide(index, Installed(Theme("example.a", "A"), Theme("example.b", "B")), ThemeLoader.DefaultId,
                AppVersion, Array.Empty<string>(), updateNotify: false);
            Assert.Empty(notices.Updates);
            Assert.Equal(new[] { "example.a@2.0.0", "example.b@2.0.0" }, notices.Announced);
            Assert.Equal(2, notices.Waiting);
        }

        [Fact]
        public void NoUpdateForAHandImportOrAThemeThisScarlettCantUse()
        {
            var index = Index(new[] { Entry("example.a"), Entry("example.b", requires: "9.0.0") });
            var notices = CatalogueNotices.Decide(index, Installed(Theme("example.a", "A", HandHash), Theme("example.b", "B")), ThemeLoader.DefaultId,
                AppVersion, Array.Empty<string>(), updateNotify: true);
            Assert.Empty(notices.Updates);
            Assert.Equal(0, notices.Waiting);
        }

        [Theory]
        [InlineData(nameof(BlockReason.Malicious), true)]
        [InlineData(nameof(BlockReason.Broken), true)]
        [InlineData(nameof(BlockReason.Withdrawn), false)]
        public void ABlockOfTheThemeInUseIsSaidOnceWhateverTheUpdateMessages(string reasonName, bool said)
        {
            var reason = Enum.Parse<BlockReason>(reasonName);
            var index = Index(Array.Empty<CatalogueEntry>(), new CatalogueBlock("example.a", null, reason, null));
            var installed = Installed(Theme("example.a", "A"));
            var notices = CatalogueNotices.Decide(index, installed, "example.a", AppVersion, Array.Empty<string>(), updateNotify: false);
            Assert.Equal(said, notices.Blocked?.Id == "example.a");
            Assert.Equal(said ? new[] { "blocked:example.a" } : Array.Empty<string>(), notices.Announced);
            Assert.Null(CatalogueNotices.Decide(index, installed, "example.a", AppVersion, notices.Announced, updateNotify: false).Blocked);
            // A blocked theme that isn't in use isn't announced.
            Assert.Null(CatalogueNotices.Decide(index, installed, ThemeLoader.DefaultId, AppVersion, Array.Empty<string>(), updateNotify: true).Blocked);
        }

        [Fact]
        public void TheLatestFiftyAreRemembered()
        {
            var before = Enumerable.Range(0, 49).Select(i => "example.t" + i + "@1.0.0").ToList();
            var after = CatalogueNotices.Remember(before, new[] { "example.x@2.0.0", "blocked:example.y" });
            Assert.Equal(CatalogueNotices.MaxRemembered, after.Count);
            Assert.Equal("example.t1@1.0.0", after[0]);
            Assert.Equal("blocked:example.y", after[^1]);
        }
    }
}
