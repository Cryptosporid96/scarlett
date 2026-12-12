using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LibraryViewModelTests
    {
        private static Game Game(string name, GameSource source = GameSource.Steam, long lastPlayed = 0, bool app = false) => new()
        {
            Key = $"{source}:{name}".ToLowerInvariant(), Source = source, SourceId = name, Name = name, LastPlayed = lastPlayed, IsApp = app,
        };

        private static StoreItem Owned(string title, GameSource source) => new() { Id = title, Title = title, Source = source };

        private static AchievementGameSummary Summary(Game game, int unlocked, int total) =>
            new("me", game.Key, game.Name, unlocked, total, null);

        private sealed class Harness
        {
            public readonly List<Game> Games = new();
            public readonly List<Game> Apps = new();
            public readonly List<Game> Hidden = new();
            public readonly Dictionary<GameSource, List<StoreItem>> Owned = new();
            public List<(Game Game, AchievementGameSummary Summary)>? Achievements = new();
            public int Downloads;
            public readonly Dictionary<Game, long> Played = new();
            public readonly List<string> Opened = new();
            public readonly ContributionRegistry Registry = new();
            public readonly LibraryViewModel Model;

            public Harness()
            {
                // The built-ins as the app registers them; a collection's name is its resource key here.
                LibraryCollections.Register(Registry, LibraryCollections.Point, () => LibraryCatalog.Build(Games, Hidden, Owned), () => Apps,
                    () => Hidden, game => Played.TryGetValue(game, out var seconds) ? seconds : null, key => key);
                Model = new LibraryViewModel(Registry, LibraryCollections.Point, () => LibraryCatalog.Build(Games, Hidden, Owned), () => Hidden,
                    () => Achievements, () => Downloads, entry => Opened.Add("entry:" + entry.Name), game => Opened.Add("game:" + game.Name),
                    game => Opened.Add("achievements:" + game.Name), () => Opened.Add("recent"),
                    isApp => Opened.Add(isApp ? "add app" : "add game"), () => Opened.Add("add emulated"));
            }

            /// <summary>Lays the rail out and picks an entry by its ID.</summary>
            public void Show(string id)
            {
                Model.LayOut();
                Assert.True(Model.Run(LibraryViewModel.SelectSection, Model.Sections.ToList().IndexOf(id)));
            }

            /// <summary>The picked entry's tiles: a title or game by name, an achievement tile as "★ name", an extra by its tag.</summary>
            public string[] Tiles() => Model.List().Tiles.Select(tile => tile.Tag switch
            {
                LibraryEntry entry => entry.Name,
                Game game => game.Name,
                AchievementTile achievement => "★ " + achievement.Game.Name,
                _ => tile.Tag.ToString()!,
            }).ToArray();
        }

        /// <summary>
        /// Installed: Alpha (Steam, played 30), Bravo (Epic, played 10), Charlie (Manual, never played). Owned only: Delta
        /// (GOG). Emulated: Mario (played 20), Zelda. Apps: Discord, Browser. Hidden: Old Game.
        /// </summary>
        private static Harness Library()
        {
            var h = new Harness();
            h.Games.Add(Game("Alpha", GameSource.Steam, lastPlayed: 30));
            h.Games.Add(Game("Bravo", GameSource.Epic, lastPlayed: 10));
            h.Games.Add(Game("Charlie", GameSource.Manual));
            h.Games.Add(Game("Mario", GameSource.Emulated, lastPlayed: 20));
            h.Games.Add(Game("Zelda", GameSource.Emulated));
            h.Owned[GameSource.Gog] = new() { Owned("Delta", GameSource.Gog) };
            h.Apps.Add(Game("Discord", GameSource.Manual, app: true));
            h.Apps.Add(Game("Browser", GameSource.Manual, app: true));
            h.Hidden.Add(Game("Old Game", GameSource.Steam));
            return h;
        }

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(
                new[] { "library.counts", "library.section", "library.sections", "library.sort", "library.store", "library.stores", "library.tiles" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "library.open", "library.search", "library.section.next", "library.section.previous", "library.section.select",
                    "library.sort.set", "library.store.set" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal("achievements:recent", LibraryViewModel.RecentUnlocksTag);
            Assert.Equal("add:game", LibraryViewModel.AddGameTag);
            Assert.Equal("add:app", LibraryViewModel.AddAppTag);
            Assert.Equal("add:emulated", LibraryViewModel.AddEmulatedTag);
        }

        [Fact]
        public void TheRailListsEverySectionInOrder()
        {
            var h = Library();
            h.Model.LayOut();
            Assert.Equal(new[] { "installed", "allGames", "emulated", "achievements", "apps", "downloads", "hidden" }, h.Model.Sections);
            Assert.Equal(LibraryViewModel.Installed, h.Model.Section);
            Assert.Same(h.Model.Sections, h.Model.Read(LibraryViewModel.SectionsFeed));
        }

        [Fact]
        public void AchievementsGoWithTimePlayedAndHiddenOnlyWhenSomethingIs()
        {
            var h = Library();
            h.Achievements = null;
            h.Hidden.Clear();
            h.Model.LayOut();
            Assert.Equal(new[] { LibraryViewModel.Installed, LibraryViewModel.AllGames, LibraryViewModel.Emulated,
                LibraryViewModel.Apps, LibraryViewModel.Downloads }, h.Model.Sections);
        }

        [Fact]
        public void ThePickedSectionIsKeptAcrossALayOutAndClampedAtTheEnd()
        {
            var h = Library();
            h.Show(LibraryViewModel.Apps);
            h.Model.LayOut();
            Assert.Equal(LibraryViewModel.Apps, h.Model.Section);

            h.Show(LibraryViewModel.Hidden);
            h.Hidden.Clear();
            h.Model.LayOut();
            Assert.Equal(LibraryViewModel.Downloads, h.Model.Section);
        }

        [Fact]
        public void ASectionAskedForIsPickedAtTheNextLayOutOnly()
        {
            var h = Library();
            h.Model.LayOut();
            h.Model.ShowNext(LibraryViewModel.Emulated);
            Assert.Equal(LibraryViewModel.Installed, h.Model.Section);
            h.Model.LayOut();
            Assert.Equal(LibraryViewModel.Emulated, h.Model.Section);

            // Asked for once: picking another section afterwards sticks.
            h.Model.Run(LibraryViewModel.NextSection);
            h.Model.LayOut();
            Assert.Equal(LibraryViewModel.Achievements, h.Model.Section);

            // A section that isn't on the rail falls back to the top.
            h.Achievements = null;
            h.Model.ShowNext(LibraryViewModel.Achievements);
            h.Model.LayOut();
            Assert.Equal(LibraryViewModel.Installed, h.Model.Section);
        }

        [Fact]
        public void PreviousAndNextGoRoundTheEnds()
        {
            var h = Library();
            Assert.False(h.Model.Run(LibraryViewModel.NextSection)); // nothing laid out yet
            h.Model.LayOut();
            Assert.True(h.Model.Run(LibraryViewModel.PreviousSection));
            Assert.Equal(LibraryViewModel.Hidden, h.Model.Section);
            Assert.True(h.Model.Run(LibraryViewModel.NextSection));
            Assert.Equal(LibraryViewModel.Installed, h.Model.Section);
            Assert.True(h.Model.Run(LibraryViewModel.NextSection));
            Assert.Equal(LibraryViewModel.AllGames, h.Model.Section);
        }

        [Fact]
        public void SelectingASectionOffTheRailDoesNothing()
        {
            var h = Library();
            h.Model.LayOut();
            Assert.False(h.Model.Run(LibraryViewModel.SelectSection, 7));
            Assert.False(h.Model.Run(LibraryViewModel.SelectSection, -1));
            Assert.False(h.Model.Run(LibraryViewModel.SelectSection, "Apps"));
            Assert.Equal(0, h.Model.Index);
        }

        [Fact]
        public void InstalledListsInstalledGamesMostRecentFirstThenAdd()
        {
            var h = Library();
            h.Show(LibraryViewModel.Installed);
            Assert.Equal(new[] { "Alpha", "Bravo", "Charlie", "add:game" }, h.Tiles());
            Assert.Equal(3, h.Model.List().Count);
        }

        [Fact]
        public void AllGamesAddsTheOnesOwnedOnOtherStoresAfterTheInstalledOnes()
        {
            var h = Library();
            h.Show(LibraryViewModel.AllGames);
            Assert.Equal(new[] { "Alpha", "Bravo", "Charlie", "Delta", "add:game" }, h.Tiles());
            Assert.Equal(4, h.Model.List().Count);
        }

        [Fact]
        public void SearchFindsOwnedGamesFromInstalledAndDropsTheAddTile()
        {
            var h = Library();
            h.Show(LibraryViewModel.Installed);
            Assert.True(h.Model.Run(LibraryViewModel.Search, "delt"));
            Assert.Equal(new[] { "Delta" }, h.Tiles());
            Assert.True(h.Model.Run(LibraryViewModel.Search, "nothing like it"));
            Assert.Empty(h.Tiles());
            Assert.Equal(0, h.Model.List().Count);
            Assert.False(h.Model.Run(LibraryViewModel.Search, 3));
        }

        [Fact]
        public void TheStoreFilterNarrowsTheGamesAndKeepsAddOnlyForGamesAddedByHand()
        {
            var h = Library();
            h.Show(LibraryViewModel.AllGames);
            Assert.True(h.Model.Run(LibraryViewModel.FilterStore, GameSource.Epic));
            Assert.Equal(GameSource.Epic, h.Model.Read(LibraryViewModel.StoreFeed));
            Assert.Equal(new[] { "Bravo" }, h.Tiles());

            h.Model.Run(LibraryViewModel.FilterStore, GameSource.Manual);
            Assert.Equal(new[] { "Charlie", "add:game" }, h.Tiles());

            h.Model.Run(LibraryViewModel.FilterStore, null);
            Assert.Null(h.Model.StoreFilter);
            Assert.Equal(5, h.Tiles().Length);
        }

        [Fact]
        public void SortsByNameOrByTimePlayed()
        {
            var h = Library();
            h.Show(LibraryViewModel.Installed);
            h.Played[h.Games[2]] = 5000; // Charlie
            h.Played[h.Games[0]] = 100;  // Alpha

            Assert.True(h.Model.Run(LibraryViewModel.SortBy, LibrarySort.MostPlayed));
            Assert.Equal(new[] { "Charlie", "Alpha", "Bravo", "add:game" }, h.Tiles());
            h.Model.Run(LibraryViewModel.SortBy, LibrarySort.Alphabetical);
            Assert.Equal(new[] { "Alpha", "Bravo", "Charlie", "add:game" }, h.Tiles());
            Assert.Equal(LibrarySort.Alphabetical, h.Model.Read(LibraryViewModel.SortFeed));
            Assert.False(h.Model.Run(LibraryViewModel.SortBy, "A-Z"));
            Assert.Equal(new[] { LibrarySort.Recent, LibrarySort.Alphabetical, LibrarySort.MostPlayed }, LibraryViewModel.Sorts);
        }

        [Fact]
        public void EmulatedListsOnlyEmulatedGamesWhateverTheStoreFilter()
        {
            var h = Library();
            h.Show(LibraryViewModel.Emulated);
            h.Model.Run(LibraryViewModel.FilterStore, GameSource.Steam);
            Assert.Equal(new[] { "Mario", "Zelda", "add:emulated" }, h.Tiles());
            Assert.Equal(2, h.Model.List().Count);
        }

        [Fact]
        public void AppsAreListedByNameThenAdd()
        {
            var h = Library();
            h.Show(LibraryViewModel.Apps);
            Assert.Equal(new[] { "Browser", "Discord", "add:app" }, h.Tiles());
            h.Model.Run(LibraryViewModel.Search, "disc");
            Assert.Equal(new[] { "Discord" }, h.Tiles());
        }

        [Fact]
        public void AppsAreDrawnAsIconsAndEveryOtherListAsCovers()
        {
            var h = Library();
            h.Achievements!.Add((h.Games[0], Summary(h.Games[0], 1, 4)));
            h.Model.LayOut();
            foreach (var id in h.Model.Sections)
            {
                h.Show(id);
                Assert.Equal(id == LibraryViewModel.Apps ? LibraryTileShape.Icon : LibraryTileShape.Cover, h.Model.List().Shape);
            }
            // The tiles feed carries the shape with the tiles.
            h.Show(LibraryViewModel.Apps);
            Assert.Equal(LibraryTileShape.Icon, ((LibraryListing)h.Model.Read(LibraryViewModel.TilesFeed)!).Shape);
        }

        [Fact]
        public void ACollectionIsDrawnInTheShapeItIsRegisteredWithWhateverItsListSays()
        {
            var h = Library();
            Assert.True(h.Registry.Add(LibraryCollections.Point, "favourites", Favourites(h, 1), order: 250, owner: "plugin.favourites"));
            Assert.True(h.Registry.Add(LibraryCollections.Point, "tools",
                new LibraryCollection(() => "Tools", _ => new LibraryListing(new[] { new LibraryTile(h.Apps[0]) }, 1), () => 1,
                    Shape: LibraryTileShape.Icon), order: 450, owner: "plugin.tools"));
            h.Show("favourites");
            Assert.Equal(LibraryTileShape.Cover, h.Model.List().Shape);
            h.Show("tools");
            Assert.Equal(LibraryTileShape.Icon, h.Model.List().Shape);
        }

        [Fact]
        public void OnlyScarlettsOwnCollectionsCountAsBuiltIn()
        {
            // The warm-up counts the built-ins ahead (their counts are kept); a plugin's code runs only when the Library asks.
            var h = Library();
            h.Registry.Add(LibraryCollections.Point, "favourites", Favourites(h, 1), order: 250, owner: "plugin.favourites");
            Assert.True(h.Model.IsBuiltIn(LibraryViewModel.Installed));
            Assert.True(h.Model.IsBuiltIn(LibraryViewModel.Apps));
            Assert.False(h.Model.IsBuiltIn("favourites"));
            Assert.False(h.Model.IsBuiltIn(LibraryViewModel.Downloads)); // a fixed page, not a collection
            Assert.False(h.Model.IsBuiltIn("nothing"));
        }

        [Fact]
        public void HiddenListsTheHiddenGamesWithoutAnAddTile()
        {
            var h = Library();
            h.Show(LibraryViewModel.Hidden);
            Assert.Equal(new[] { "Old Game" }, h.Tiles());
            Assert.Equal(1, h.Model.List().Count);
        }

        [Fact]
        public void AchievementsLeadWithRecentUnlocksAndCarryEachGamesProgress()
        {
            var h = Library();
            h.Achievements!.Add((h.Games[1], Summary(h.Games[1], 3, 10)));
            h.Achievements.Add((h.Games[0], Summary(h.Games[0], 1, 0)));
            h.Show(LibraryViewModel.Achievements);
            Assert.Equal(new[] { "achievements:recent", "★ Bravo", "★ Alpha" }, h.Tiles());
            var listing = h.Model.List();
            Assert.Equal(2, listing.Count);
            Assert.Null(listing.Tiles[0].Achievements);
            Assert.Equal(3, listing.Tiles[1].Achievements!.Unlocked);

            h.Model.Run(LibraryViewModel.Search, "alp");
            Assert.Equal(new[] { "★ Alpha" }, h.Tiles());
        }

        [Fact]
        public void DownloadsListsNothingHere()
        {
            var h = Library();
            h.Show(LibraryViewModel.Downloads);
            Assert.Empty(h.Tiles());
            Assert.Equal(0, h.Model.List().Count);
        }

        [Fact]
        public void TheRailCountsEachSection()
        {
            var h = Library();
            h.Downloads = 2;
            h.Achievements!.Add((h.Games[0], Summary(h.Games[0], 1, 4)));
            h.Model.LayOut();
            var counts = (Dictionary<string, int>)h.Model.Read(LibraryViewModel.CountsFeed)!;
            Assert.Equal(3, counts[LibraryViewModel.Installed]);
            Assert.Equal(4, counts[LibraryViewModel.AllGames]);
            Assert.Equal(2, counts[LibraryViewModel.Emulated]);
            Assert.Equal(1, counts[LibraryViewModel.Achievements]);
            Assert.Equal(2, counts[LibraryViewModel.Apps]);
            Assert.Equal(2, counts[LibraryViewModel.Downloads]);
            Assert.Equal(1, counts[LibraryViewModel.Hidden]);

            // Achievements counts the games as last laid out.
            h.Achievements.Add((h.Games[1], Summary(h.Games[1], 1, 4)));
            Assert.Equal(1, h.Model.Count(LibraryViewModel.Achievements));
            h.Model.LayOut();
            Assert.Equal(2, h.Model.Count(LibraryViewModel.Achievements));
        }

        [Fact]
        public void SortAndFilterIsForTheGameListsOnly()
        {
            var h = Library();
            Assert.False(h.Model.HasSort); // nothing laid out yet
            foreach (var id in new[] { LibraryViewModel.Installed, LibraryViewModel.AllGames, LibraryViewModel.Emulated, LibraryViewModel.Downloads })
            {
                h.Show(id);
                Assert.True(h.Model.HasSort, id);
            }
            foreach (var id in new[] { LibraryViewModel.Achievements, LibraryViewModel.Apps, LibraryViewModel.Hidden })
            {
                h.Show(id);
                Assert.False(h.Model.HasSort, id);
            }
        }

        [Fact]
        public void TheStoresOfferedAreEveryStoreThenTheLibrarysInStoreOrder()
        {
            var h = Library();
            Assert.Equal(new GameSource?[] { null, GameSource.Steam, GameSource.Epic, GameSource.Gog, GameSource.Manual, GameSource.Emulated },
                h.Model.Stores());
        }

        [Fact]
        public void OpeningATileGoesWhereItsTagSays()
        {
            var h = Library();
            var entry = LibraryCatalog.Build(h.Games, h.Hidden, h.Owned).First(e => e.Name == "Alpha");
            Assert.True(h.Model.Run(LibraryViewModel.Open, entry));
            Assert.True(h.Model.Run(LibraryViewModel.Open, h.Apps[0]));
            Assert.True(h.Model.Run(LibraryViewModel.Open, new AchievementTile(h.Games[1])));
            Assert.True(h.Model.Run(LibraryViewModel.Open, LibraryViewModel.RecentUnlocksTag));
            Assert.True(h.Model.Run(LibraryViewModel.Open, LibraryViewModel.AddGameTag));
            Assert.True(h.Model.Run(LibraryViewModel.Open, LibraryViewModel.AddAppTag));
            Assert.True(h.Model.Run(LibraryViewModel.Open, LibraryViewModel.AddEmulatedTag));
            Assert.False(h.Model.Run(LibraryViewModel.Open, "something else"));
            Assert.False(h.Model.Run(LibraryViewModel.Open));
            Assert.Equal(new[] { "entry:Alpha", "game:Discord", "achievements:Bravo", "recent", "add game", "add app", "add emulated" }, h.Opened);
        }

        [Fact]
        public void AfterARebuildTheCursorFindsItsTileByKey()
        {
            // Changing a game's artwork (or renaming or hiding one) groups the titles again: every title is a new object,
            // so the tile the cursor was on is found by its key, not by the object (#89).
            var h = Library();
            h.Show(LibraryViewModel.Installed);
            var before = h.Model.List().Tiles.First(t => t.Tag is LibraryEntry { Name: "Bravo" });
            var after = h.Model.List();
            Assert.NotSame(before.Tag, after.Tiles.First(t => t.Tag is LibraryEntry { Name: "Bravo" }).Tag);
            var found = after.Find(LibraryViewModel.TileKey(before.Tag));
            Assert.NotNull(found);
            Assert.Equal("Bravo", Assert.IsType<LibraryEntry>(found.Tag).Name);

            Assert.Equal(LibraryViewModel.AddGameTag, after.Find(LibraryViewModel.AddGameTag)?.Tag);
            Assert.Null(after.Find(null));
            Assert.Null(after.Find("steam:gone"));
            Assert.Null(LibraryViewModel.TileKey(42));

            // Apps, Hidden and Achievements list games: found by the game's key too.
            h.Show(LibraryViewModel.Apps);
            Assert.Same(h.Apps[1], h.Model.List().Find(LibraryViewModel.TileKey(h.Apps[1]))?.Tag);
            h.Show(LibraryViewModel.Achievements);
            h.Achievements!.Add((h.Games[0], Summary(h.Games[0], 1, 2)));
            h.Model.LayOut();
            var tile = Assert.IsType<AchievementTile>(h.Model.List().Find(LibraryViewModel.TileKey(new AchievementTile(h.Games[0])))?.Tag);
            Assert.Same(h.Games[0], tile.Game);
        }

        [Fact]
        public void AnEmptyLibraryOffersOnlyAdding()
        {
            var h = new Harness();
            h.Show(LibraryViewModel.Installed);
            Assert.Equal(new[] { "add:game" }, h.Tiles());
            Assert.Equal(0, h.Model.List().Count);
            Assert.Equal(new GameSource?[] { null }, h.Model.Stores());
        }

        /// <summary>A collection of one game, Bravo, that keeps the query it was last asked with.</summary>
        private static LibraryCollection Favourites(Harness h, int count, Action<LibraryQuery>? asked = null) =>
            new(() => "Favourites", query =>
            {
                asked?.Invoke(query);
                return new LibraryListing(new[] { new LibraryTile(h.Games[1]) }, 1);
            }, () => count);

        [Fact]
        public void ACollectionBetweenEmulatedAndAchievementsShowsThereWithItsOwnNameCountAndList()
        {
            var h = Library();
            LibraryQuery? asked = null;
            Assert.True(h.Registry.Add(LibraryCollections.Point, "favourites", Favourites(h, 7, query => asked = query), order: 250,
                owner: "plugin.favourites"));
            h.Model.LayOut();
            Assert.Equal(new[] { "installed", "allGames", "emulated", "favourites", "achievements", "apps", "downloads", "hidden" },
                h.Model.Sections);
            Assert.Equal("Favourites", h.Model.Collection("favourites")!.Label());
            Assert.Equal(7, h.Model.Count("favourites"));
            Assert.Equal(7, ((Dictionary<string, int>)h.Model.Read(LibraryViewModel.CountsFeed)!)["favourites"]);

            h.Show("favourites");
            h.Model.Run(LibraryViewModel.Search, "bra");
            h.Model.Run(LibraryViewModel.SortBy, LibrarySort.MostPlayed);
            h.Model.Run(LibraryViewModel.FilterStore, GameSource.Epic);
            Assert.Equal(new[] { "Bravo" }, h.Tiles());
            Assert.Equal(new LibraryQuery("bra", LibrarySort.MostPlayed, GameSource.Epic), asked);
            Assert.False(h.Model.HasSort); // it didn't say Sort and filter applies to it
        }

        [Fact]
        public void ACollectionWithAchievementsOrderComesBeforeIt()
        {
            var h = Library();
            h.Registry.Add(LibraryCollections.Point, "favourites", Favourites(h, 1), order: 300, owner: "plugin.favourites");
            h.Model.LayOut();
            Assert.Equal(new[] { "installed", "allGames", "emulated", "favourites", "achievements", "apps", "downloads", "hidden" },
                h.Model.Sections);
        }

        [Fact]
        public void ACollectionWhosePredicateSaysNoIsLeftOut()
        {
            var h = Library();
            h.Registry.Add(LibraryCollections.Point, "favourites", Favourites(h, 1), order: 250,
                visible: rail => rail.Hidden == 0, owner: "plugin.favourites");
            h.Model.LayOut();
            Assert.DoesNotContain("favourites", h.Model.Sections);

            // Asked about the rail as it is laid out: with nothing hidden it shows, and Hidden doesn't.
            h.Hidden.Clear();
            h.Model.LayOut();
            Assert.Contains("favourites", h.Model.Sections);
            Assert.DoesNotContain(LibraryViewModel.Hidden, h.Model.Sections);
        }

        [Fact]
        public void ACollectionRemovedWithItsOwnerIsGoneAtTheNextLayOutAndThePlaceStaysOnTheRail()
        {
            var h = Library();
            h.Registry.Add(LibraryCollections.Point, "favourites", Favourites(h, 1), order: 700, owner: "plugin.favourites");
            h.Show("favourites");
            Assert.Equal(7, h.Model.Index);

            Assert.Equal(1, h.Registry.RemoveOwner("plugin.favourites"));
            h.Model.LayOut();
            Assert.DoesNotContain("favourites", h.Model.Sections);
            Assert.Equal(7, h.Model.Sections.Count);
            Assert.Equal(6, h.Model.Index);
            Assert.Equal(LibraryViewModel.Hidden, h.Model.Section);
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>Every feed's value now, as a test compares it: lists and counts by value, the tiles by their keys and progress.</summary>
        private static Dictionary<string, object?> Snapshot(LibraryViewModel model)
        {
            var values = new Dictionary<string, object?>();
            foreach (var id in model.FeedIds) values[id] = model.Read(id);
            return values;
        }

        private static bool SameValue(object? a, object? b) => (a, b) switch
        {
            (LibraryListing x, LibraryListing y) => x.Shape == y.Shape && x.Count == y.Count
                && x.Tiles.Select(t => (LibraryViewModel.TileKey(t.Tag), t.Achievements)).SequenceEqual(y.Tiles.Select(t => (LibraryViewModel.TileKey(t.Tag), t.Achievements))),
            (Dictionary<string, int> x, Dictionary<string, int> y) => x.OrderBy(kv => kv.Key, StringComparer.Ordinal).SequenceEqual(y.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                && x.Keys.SequenceEqual(y.Keys),
            (IReadOnlyList<string> x, IReadOnlyList<string> y) => x.SequenceEqual(y),
            (List<GameSource?> x, List<GameSource?> y) => x.SequenceEqual(y),
            _ => Equals(a, b),
        };

        [Fact]
        public void FeedChangedNamesEachChangedFeedOnceAndNothingElse()
        {
            var h = Library();
            var told = new List<string>();
            h.Model.FeedChanged += told.Add;

            void Check(string what, Action call)
            {
                var before = Snapshot(h.Model);
                told.Clear();
                call();
                var after = Snapshot(h.Model);
                var changed = h.Model.FeedIds.Where(id => !SameValue(before[id], after[id])).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                Assert.True(told.Count == told.Distinct().Count(), $"{what}: a feed was announced twice: {string.Join(", ", told)}");
                Assert.True(changed.SequenceEqual(told.OrderBy(id => id, StringComparer.Ordinal)),
                    $"{what}: changed {string.Join(", ", changed)}; announced {string.Join(", ", told)}");
            }

            Check("the first lay-out", () => h.Model.LayOut());
            Check("the same lay-out", () => h.Model.LayOut());
            Check("next section", () => h.Model.Run(LibraryViewModel.NextSection));
            Check("previous section", () => h.Model.Run(LibraryViewModel.PreviousSection));
            Check("previous round the top", () => h.Model.Run(LibraryViewModel.PreviousSection));
            Check("select Installed", () => h.Model.Run(LibraryViewModel.SelectSection, 0));
            Check("select it again", () => h.Model.Run(LibraryViewModel.SelectSection, 0));
            Check("select off the rail", () => h.Model.Run(LibraryViewModel.SelectSection, 99));
            Check("sort by name", () => h.Model.Run(LibraryViewModel.SortBy, LibrarySort.Alphabetical));
            Check("sort by name again", () => h.Model.Run(LibraryViewModel.SortBy, LibrarySort.Alphabetical));
            Check("filter to Epic", () => h.Model.Run(LibraryViewModel.FilterStore, GameSource.Epic));
            Check("every store", () => h.Model.Run(LibraryViewModel.FilterStore, null));
            Check("search", () => h.Model.Run(LibraryViewModel.Search, "al"));
            Check("search for the same", () => h.Model.Run(LibraryViewModel.Search, "al"));
            Check("clear the search", () => h.Model.Run(LibraryViewModel.Search, ""));
            Check("open a tile", () => h.Model.Run(LibraryViewModel.Open, h.Model.List().Tiles[0].Tag));
            // The library changes outside the model first and the lay-out follows, as in the app: the model compares with
            // what it last told, since the feeds read the library live (and the Achievements tiles read this very list).
            Check("lay out with a game's unlocks", () =>
            {
                h.Achievements!.Add((h.Games[0], Summary(h.Games[0], 1, 4)));
                h.Model.LayOut();
            });
            h.Show(LibraryViewModel.Achievements);
            Check("Achievements' progress moves on", () =>
            {
                h.Achievements![0] = (h.Achievements[0].Game, Summary(h.Achievements[0].Game, 5, 10));
                h.Model.LayOut();
            });
            Check("lay out with downloads", () =>
            {
                h.Downloads = 2;
                h.Model.LayOut();
            });
            Check("lay out with a new game", () =>
            {
                h.Games.Add(Game("Echo", GameSource.Gog, lastPlayed: 40));
                h.Model.LayOut();
            });
            Check("lay out with nothing hidden", () =>
            {
                h.Hidden.Clear();
                h.Model.LayOut();
            });
            h.Model.ShowNext(LibraryViewModel.Apps);
            Check("lay out on the entry asked for", () => h.Model.LayOut());
        }

        [Fact]
        public void NothingIsNotedWithoutAListener()
        {
            // No subscriber: the calls behave as before and nothing is announced to anyone.
            var h = Library();
            h.Model.LayOut();
            Assert.True(h.Model.Run(LibraryViewModel.NextSection));
            Assert.Equal(1, h.Model.Index);
        }

        [Fact]
        public void AnEntryAskedForThatIsNotOnTheRailPicksTheFirst()
        {
            var h = Library();
            h.Show(LibraryViewModel.Apps);
            h.Model.ShowNext("favourites");
            h.Model.LayOut();
            Assert.Equal(0, h.Model.Index);
            Assert.Equal(LibraryViewModel.Installed, h.Model.Section);
        }
    }
}
