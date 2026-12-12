using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// What keeps a move along the Library's rail cheap: names sorted from sort keys, a title's primary copy found without
    /// sorting, and the built-in collections' lists and counts kept while what they're made from stays the same.
    /// </summary>
    public sealed class LibraryListingTests
    {
        private static Game Game(string name, long lastPlayed = 0, bool app = false) => new()
        {
            Key = "steam:" + name.ToLowerInvariant(), Source = GameSource.Steam, SourceId = name, Name = name, LastPlayed = lastPlayed, IsApp = app,
        };

        private static readonly string[] Names =
        {
            "zeta", "Alpha", "alpha", "ALPHA", "Ångström", "beta", "Beta", "éclair", "Eclair", "eclair", "Æon", "10 Second Ninja",
            "2064: Read Only Memories", "_Under", "Öde", "Ode", "Zebra", "Hades II", "HADES II™", "Hades", "Ünder", "under", "",
        };

        private static void InCulture(string name, Action test)
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                test();
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        [Theory]
        [InlineData("en-US")]
        [InlineData("sv-SE")]
        [InlineData("de-DE")]
        [InlineData("ja-JP")]
        public void NamesSortAsTheCultureComparesThem(string culture) => InCulture(culture, () =>
        {
            // Both sorts are stable, so names the culture calls equal ("alpha", "ALPHA") keep the same order in each.
            var byCulture = Names.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var byKeys = Names.OrderBy(NameOrder.Key, NameOrder.Comparer).ToArray();
            Assert.Equal(byCulture, byKeys);
        });

        [Fact]
        public void SortKeysFollowTheCultureInUse()
        {
            // Swedish puts Ö after Z; English sorts it with O.
            InCulture("sv-SE", () => Assert.Equal(new[] { "Zebra", "Öde" }, new[] { "Öde", "Zebra" }.OrderBy(NameOrder.Key, NameOrder.Comparer)));
            InCulture("en-US", () => Assert.Equal(new[] { "Öde", "Zebra" }, new[] { "Zebra", "Öde" }.OrderBy(NameOrder.Key, NameOrder.Comparer)));
        }

        [Fact]
        public void ThePrimaryCopyIsTheFirstOfThoseLastPlayed()
        {
            var entry = new LibraryEntry { Key = "hades", Name = "Hades", MatchName = "Hades" };
            Assert.Null(entry.Primary);
            var early = Game("A", lastPlayed: 5);
            var first = Game("B", lastPlayed: 9);
            var second = Game("C", lastPlayed: 9);
            entry.Games.AddRange(new[] { early, first, second });
            Assert.Same(first, entry.Primary);
            Assert.Same(entry.Games.OrderByDescending(g => g.LastPlayed).First(), entry.Primary);
        }

        [Fact]
        public void AListIsKeptWhileItsVersionStaysTheSame()
        {
            object version = 1;
            var memo = new LibraryListingMemo(() => version);
            int made = 0;
            LibraryListing Make() { made++; return new LibraryListing(new[] { new LibraryTile("tile" + made) }, made); }
            var query = new LibraryQuery("", LibrarySort.Recent, null);

            var first = memo.List("installed", query, Make);
            Assert.Same(first, memo.List("installed", query, Make));
            Assert.Same(first, memo.List("installed", new LibraryQuery("", LibrarySort.Recent, null), Make));
            Assert.Equal(1, made);

            // Another entry, sort, store or search is a list of its own.
            Assert.NotSame(first, memo.List("allGames", query, Make));
            Assert.NotSame(first, memo.List("installed", query with { Sort = LibrarySort.Alphabetical }, Make));
            Assert.NotSame(first, memo.List("installed", query with { Store = GameSource.Epic }, Make));
            Assert.NotSame(first, memo.List("installed", query with { Search = "ha" }, Make));
            Assert.Equal(5, made);

            // A new version drops everything kept; an equal one (not the same object) keeps it.
            version = 2;
            var again = memo.List("installed", query, Make);
            Assert.NotSame(first, again);
            Assert.Equal(6, made);
            version = 2;
            Assert.Same(again, memo.List("installed", query, Make));
            Assert.Equal(6, made);
        }

        [Fact]
        public void ACountIsKeptWhileItsVersionStaysTheSame()
        {
            var games = new List<Game> { Game("A") };
            object version = games;
            var memo = new LibraryListingMemo(() => version);
            Assert.Equal(1, memo.Count("installed", () => games.Count));
            games.Add(Game("B"));
            Assert.Equal(1, memo.Count("installed", () => games.Count));
            Assert.Equal(2, memo.Count("allGames", () => games.Count));
            version = new List<Game>(games);
            Assert.Equal(2, memo.Count("installed", () => games.Count));
        }

        [Fact]
        public void ManySearchesStillListWhatWasAskedFor()
        {
            var memo = new LibraryListingMemo(() => 1);
            for (int round = 0; round < 2; round++)
                for (int i = 0; i < 200; i++)
                {
                    var listing = memo.List("installed", new LibraryQuery("q" + i, LibrarySort.Recent, null),
                        () => new LibraryListing(new[] { new LibraryTile("q" + i) }, i));
                    Assert.Equal(i, listing.Count);
                    Assert.Equal("q" + i, listing.Tiles[0].Tag);
                }
        }

        [Fact]
        public void TheBuiltInCollectionsAreListedAgainOnlyWhenTheirVersionChanges()
        {
            var games = new List<Game> { Game("Bravo", lastPlayed: 1), Game("Alpha", lastPlayed: 2) };
            var apps = new List<Game> { Game("Zip", app: true) };
            var hidden = new List<Game>();
            long version = 0;
            var registry = new ContributionRegistry();
            LibraryCollections.Register(registry, LibraryCollections.Point, () => LibraryCatalog.Build(games, hidden, new Dictionary<GameSource, List<StoreItem>>()),
                () => apps, () => hidden, _ => null, key => key, () => version);
            var installed = registry.Find(LibraryCollections.Point, LibraryViewModel.Installed)!.Value;
            var appList = registry.Find(LibraryCollections.Point, LibraryViewModel.Apps)!.Value;
            var query = new LibraryQuery("", LibrarySort.Recent, null);

            var first = installed.List(query);
            Assert.Equal(new[] { "Alpha", "Bravo" }, first.Tiles.Select(t => (t.Tag as LibraryEntry)?.Name).Where(n => n != null));
            Assert.Same(first, installed.List(query));
            Assert.Equal(2, installed.Count());
            Assert.Equal(1, appList.Count());

            // Kept until the version moves on, then made from the library as it is now.
            games.Add(Game("Charlie", lastPlayed: 3));
            apps.Add(Game("App", app: true));
            Assert.Same(first, installed.List(query));
            Assert.Equal(2, installed.Count());
            Assert.Equal(1, appList.Count());
            version++;
            Assert.Equal(new[] { "Charlie", "Alpha", "Bravo" }, installed.List(query).Tiles.Select(t => (t.Tag as LibraryEntry)?.Name).Where(n => n != null));
            Assert.Equal(3, installed.Count());
            Assert.Equal(new[] { "App", "Zip" }, appList.List(query).Tiles.Select(t => (t.Tag as Game)?.Name).Where(n => n != null));
        }

        [Fact]
        public void WithoutAVersionTheBuiltInCollectionsAreListedAfreshEachTime()
        {
            var apps = new List<Game> { Game("Zip", app: true) };
            var registry = new ContributionRegistry();
            LibraryCollections.Register(registry, LibraryCollections.Point, () => new List<LibraryEntry>(), () => apps, () => new List<Game>(),
                _ => null, key => key);
            var appList = registry.Find(LibraryCollections.Point, LibraryViewModel.Apps)!.Value;
            var query = new LibraryQuery("", LibrarySort.Recent, null);
            var first = appList.List(query);
            apps.Add(Game("App", app: true));
            Assert.NotSame(first, appList.List(query));
            Assert.Equal(2, appList.Count());
        }
    }
}
