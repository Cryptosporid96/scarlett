using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class GamePassViewModelTests
    {
        private static StoreItem Item(string id, string title, string? genre = null) =>
            new() { Id = id, Title = title, Source = GameSource.Xbox, Categories = genre == null ? null : new() { genre } };

        private static List<StoreItem> Items(string prefix, string genre, int count) =>
            Enumerable.Range(1, count).Select(i => Item($"{prefix[0]}{i:00}".ToLowerInvariant(), $"{prefix} {i:00}", genre)).ToList();

        private static readonly string[] ListTitles = { "Most popular", "Recently added", "Leaving soon", "Coming soon" };

        private sealed class Harness
        {
            public readonly List<StoreItem> Catalog = new();
            public readonly List<StoreItem> Extras = new();
            public readonly Dictionary<string, List<string>> Lists = new();
            public readonly List<Game> Library = new();
            public readonly HashSet<string> Installed = new(StringComparer.OrdinalIgnoreCase);
            public bool Loading, Ready = true;
            public readonly List<StoreItem> Opened = new();
            public readonly List<GamePassShelf> OpenedShelves = new();
            public readonly GamePassViewModel Model;

            public Harness()
            {
                Model = new GamePassViewModel(() => Catalog, () => Extras, () => Lists, ListTitles, () => Loading, () => Ready,
                    () => Library, title => new string(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()),
                    Opened.Add, OpenedShelves.Add);
            }

            public void Build() => Model.Build(Installed);

            public StoreItem this[string id] => Catalog.Concat(Extras).First(item => item.Id == id);

            public string[] Shown(int shelf) => Model.Shelves[shelf].Shown.Select(item => item.Id).ToArray();
        }

        /// <summary>
        /// Shooter 01–12, Puzzle 01–07 and Racing 01–03; Most popular s01, s02, p01; Recently added p02; Leaving soon r01;
        /// Coming soon x01, which isn't in the catalog yet.
        /// </summary>
        private static Harness GamePass()
        {
            var h = new Harness();
            h.Catalog.AddRange(Items("Shooter", "Shooter", 12));
            h.Catalog.AddRange(Items("Puzzle", "Puzzle", 7));
            h.Catalog.AddRange(Items("Racing", "Racing", 3));
            h.Extras.Add(Item("x01", "Xeno Soon"));
            h.Lists["Most popular"] = new() { "s01", "s02", "p01" };
            h.Lists["Recently added"] = new() { "p02" };
            h.Lists["Leaving soon"] = new() { "r01" };
            h.Lists["Coming soon"] = new() { "x01" };
            return h;
        }

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(
                new[] { "gamepass.front", "gamepass.games", "gamepass.loading", "gamepass.search.results", "gamepass.shelves" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "gamepass.all", "gamepass.open", "gamepass.search" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal("gpall:3", GamePassViewModel.ViewAllId(3));
            Assert.True(GamePassViewModel.IsViewAll("gpall:0"));
            Assert.False(GamePassViewModel.IsViewAll("s01"));
        }

        [Fact]
        public void TheShelvesComeRecommendedThenTheListsThenTheBiggestGenresThenEveryGame()
        {
            var h = GamePass();
            h.Build();
            var shelves = h.Model.Shelves;
            Assert.Equal(
                new[] { (GamePassShelfKind.Recommended, ""), (GamePassShelfKind.List, "Most popular"), (GamePassShelfKind.List, "Recently added"),
                    (GamePassShelfKind.List, "Leaving soon"), (GamePassShelfKind.List, "Coming soon"), (GamePassShelfKind.Genre, "Shooter"),
                    (GamePassShelfKind.Genre, "Puzzle"), (GamePassShelfKind.All, "") },
                shelves.Select(s => (s.Kind, s.Name)));
            // Racing has too few games for a shelf of its own.
            Assert.Equal(3, h.Model.LeavingIndex);
            Assert.Equal(4, h.Model.ComingIndex);
            // With nothing played, recommendations are the popular and recent games.
            Assert.Equal(new[] { "s01", "s02", "p01", "p02" }, h.Shown(0));
            Assert.Same(h.Catalog, shelves[^1].Games);
            // A list may hold a game that isn't in the catalog yet.
            Assert.Equal(new[] { "x01" }, h.Shown(4));
        }

        [Fact]
        public void MostPopularIsRankedWithTenAndViewAllTheOthersPreviewFive()
        {
            var h = GamePass();
            h.Build();
            var popular = h.Model.Shelves[1];
            Assert.True(popular.Ranked);
            Assert.True(popular.ViewAll);
            Assert.Equal(new[] { "s01", "s02", "p01" }, h.Shown(1));

            var shooter = h.Model.Shelves[5];
            Assert.False(shooter.Ranked);
            Assert.True(shooter.ViewAll);
            // Popular games first, then by title.
            Assert.Equal(new[] { "s01", "s02", "s03", "s04", "s05" }, h.Shown(5));
            Assert.Equal(12, shooter.Games.Count);

            var recent = h.Model.Shelves[2];
            Assert.False(recent.ViewAll);
            Assert.Single(recent.Games);
            Assert.All(h.Model.Shelves.Where(s => !s.Ranked), s => Assert.True(s.Shown.Count() <= 5));
        }

        [Fact]
        public void RecommendationsFollowTheGenresYouPlayAndSkipWhatIsInstalled()
        {
            var h = GamePass();
            h.Library.Add(new Game { Name = "Puzzle Fan", StoreId = "p03", LastPlayed = 200 });
            // Matched by name, without a store ID.
            h.Library.Add(new Game { Name = "Shooter 05", LastPlayed = 100 });
            // Apps don't count, however recently they ran.
            h.Library.Add(new Game { Name = "Racer", StoreId = "r01", LastPlayed = 300, IsApp = true });
            h.Installed.Add("p03");
            h.Build();

            var recommended = h.Model.Shelves[0].Games.Select(i => i.Id).ToList();
            Assert.Equal(new[] { "p01", "s01", "s02", "p02", "p04", "p05", "p06", "p07", "s03", "s04" }, recommended.Take(10));
            Assert.DoesNotContain("p03", recommended);
            Assert.Equal(18, recommended.Count);

            // The game played last gets a row of its own when Game Pass has four or more like it.
            var because = h.Model.Shelves[1];
            Assert.Equal((GamePassShelfKind.BecauseYouPlayed, "Puzzle Fan"), (because.Kind, because.Name));
            Assert.Equal(new[] { "p01", "p02", "p04", "p05", "p06", "p07" }, because.Games.Select(i => i.Id));
            Assert.Equal(4, h.Model.LeavingIndex);
            Assert.Equal(5, h.Model.ComingIndex);
        }

        [Fact]
        public void APlayedGameMatchesTheFirstCatalogGameWithItsStoreIdOrItsName()
        {
            var h = GamePass();
            // "Shooter 05" by name comes before "p03" by store ID in the catalog's order, so the name's match counts.
            h.Library.Add(new Game { Name = "Shooter 05", StoreId = "p03", LastPlayed = 100 });
            h.Build();
            Assert.Equal((GamePassShelfKind.BecauseYouPlayed, "Shooter 05"), (h.Model.Shelves[1].Kind, h.Model.Shelves[1].Name));
            Assert.All(h.Model.Shelves[1].Games, item => Assert.Equal("Shooter", item.Categories![0]));

            // With the IDs in the other order, the store ID's match comes first.
            var g = GamePass();
            g.Catalog.Reverse();
            g.Library.Add(new Game { Name = "Shooter 05", StoreId = "p03", LastPlayed = 100 });
            g.Build();
            Assert.All(g.Model.Shelves[1].Games, item => Assert.Equal("Puzzle", item.Categories![0]));
        }

        [Fact]
        public void APlanChangesNothingUntilItIsAppliedAndMatchesABuild()
        {
            var h = GamePass();
            h.Library.Add(new Game { Name = "Puzzle Fan", StoreId = "p03", LastPlayed = 200 });
            var inputs = h.Model.Inputs(h.Installed);
            var plan = h.Model.Plan(inputs);
            Assert.Empty(h.Model.Shelves);
            Assert.Null(h.Model.Front);
            Assert.Same(inputs, plan.From);

            h.Model.Apply(plan);
            Assert.Same(plan.Shelves, h.Model.Shelves);
            Assert.Same(plan.Front, h.Model.Front);

            var built = GamePass();
            built.Library.Add(new Game { Name = "Puzzle Fan", StoreId = "p03", LastPlayed = 200 });
            built.Build();
            Assert.Equal(built.Model.Shelves.Select(s => (s.Kind, s.Name, string.Join(",", s.Games.Select(i => i.Id)))),
                h.Model.Shelves.Select(s => (s.Kind, s.Name, string.Join(",", s.Games.Select(i => i.Id)))));
            Assert.Equal(built.Model.LeavingIndex, h.Model.LeavingIndex);
            Assert.Equal(built.Model.ComingIndex, h.Model.ComingIndex);
            Assert.Equal(built.Model.Front?.Feature?.Game.Id, h.Model.Front?.Feature?.Game.Id);
        }

        [Fact]
        public void InputsAreEqualOnlyWhileEveryListIsTheSameOne()
        {
            var h = GamePass();
            var first = h.Model.Inputs(h.Installed);
            Assert.Equal(first, h.Model.Inputs(h.Installed));
            // Another set of installed games (the library changed), or the load no longer finished: something to build again.
            Assert.NotEqual(first, h.Model.Inputs(new HashSet<string>(h.Installed)));
            h.Ready = false;
            Assert.NotEqual(first, h.Model.Inputs(h.Installed));
        }

        [Fact]
        public void TheFrontFeaturesARecentGameWithWhatIsLeavingAndComing()
        {
            var h = GamePass();
            h.Build();
            var front = h.Model.Front;
            Assert.NotNull(front);
            Assert.Equal("p02", front!.Feature?.Game.Id);
            Assert.Equal("Recently added", front.Feature?.Shelf);
            Assert.Equal(new[] { "r01" }, front.Leaving.Select(i => i.Id));
            Assert.Equal(new[] { "x01" }, front.Coming.Select(i => i.Id));
            Assert.Same(front, h.Model.Read(GamePassViewModel.FrontFeed));

            // Built again once it's installed, the feature moves on to the most popular game.
            h.Installed.Add("p02");
            h.Build();
            Assert.Equal("s01", h.Model.Front?.Feature?.Game.Id);
            Assert.Equal("Most popular", h.Model.Front?.Feature?.Shelf);
        }

        [Fact]
        public void BeforeTheCatalogIsReadyThereIsNoFront()
        {
            var h = GamePass();
            h.Ready = false;
            h.Loading = true;
            h.Build();
            Assert.Null(h.Model.Front);
            Assert.True(h.Model.Read(GamePassViewModel.LoadingFeed) is true);
        }

        [Fact]
        public void SearchMatchesTheCatalogAndTheListsOnceEachByTitle()
        {
            var h = GamePass();
            h.Extras.Add(Item("S10", "Shooter 10 again"));
            Assert.Equal(new[] { "Shooter 10", "Shooter 11", "Shooter 12" }, h.Model.Matches("shooter 1").Select(i => i.Title));
            Assert.Equal(new[] { "Xeno Soon" }, h.Model.Matches("XENO").Select(i => i.Title));
            Assert.Empty(h.Model.Matches("zelda"));

            Assert.Null(h.Model.Read(GamePassViewModel.ResultsFeed));
            Assert.True(h.Model.Run(GamePassViewModel.Search, "  racing "));
            Assert.Equal("racing", h.Model.Query);
            Assert.Equal(new[] { "r01", "r02", "r03" }, ((List<StoreItem>)h.Model.Read(GamePassViewModel.ResultsFeed)!).Select(i => i.Id));
            Assert.True(h.Model.Run(GamePassViewModel.Search, ""));
            Assert.Null(h.Model.Read(GamePassViewModel.ResultsFeed));
            Assert.False(h.Model.Run(GamePassViewModel.Search, 42));
        }

        [Fact]
        public void OpenTakesAGameOrARowsViewAllAndAllOpensEveryGame()
        {
            var h = GamePass();
            h.Build();
            Assert.True(h.Model.Run(GamePassViewModel.Open, h["s03"]));
            Assert.Equal(new[] { h["s03"] }, h.Opened);

            Assert.True(h.Model.Run(GamePassViewModel.Open, new StoreItem { Id = GamePassViewModel.ViewAllId(5) }));
            Assert.Same(h.Model.Shelves[5], h.OpenedShelves[0]);

            Assert.True(h.Model.Run(GamePassViewModel.OpenAll));
            Assert.Equal(GamePassShelfKind.All, h.OpenedShelves[1].Kind);
            Assert.Same(h.Catalog, h.OpenedShelves[1].Games);

            Assert.False(h.Model.Run(GamePassViewModel.Open, new StoreItem { Id = GamePassViewModel.ViewAllId(8) }));
            Assert.False(h.Model.Run(GamePassViewModel.Open, new StoreItem { Id = "gpall:x" }));
            Assert.False(h.Model.Run(GamePassViewModel.Open, "s03")); // not a tile
            Assert.False(h.Model.Run("gamepass.unknown"));
            Assert.Single(h.Opened);
            Assert.Equal(2, h.OpenedShelves.Count);
        }

        [Fact]
        public void AnEmptyCatalogLeavesAnEmptyRecommendedRowAndEveryGame()
        {
            var h = new Harness();
            Assert.Empty(h.Model.Shelves);
            h.Build();
            Assert.Equal(new[] { GamePassShelfKind.Recommended, GamePassShelfKind.All }, h.Model.Shelves.Select(s => s.Kind));
            Assert.All(h.Model.Shelves, s => Assert.Empty(s.Games));
            Assert.All(h.Model.Shelves, s => Assert.False(s.ViewAll));
            Assert.Null(h.Model.Front);
            Assert.Equal(-1, h.Model.LeavingIndex);
            Assert.Equal(-1, h.Model.ComingIndex);
            Assert.True(h.Model.Run(GamePassViewModel.Open, new StoreItem { Id = GamePassViewModel.ViewAllId(0) }));
            Assert.Empty(h.OpenedShelves[0].Games);
            Assert.True(h.Model.Run(GamePassViewModel.OpenAll));
            Assert.Empty(h.OpenedShelves[^1].Games);
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>Every feed's value now, as a test compares it: the front, the shelves and the results by the games they hold.</summary>
        private static Dictionary<string, object?> Snapshot(GamePassViewModel model)
        {
            var values = new Dictionary<string, object?>();
            foreach (var id in model.FeedIds) values[id] = model.Read(id);
            return values;
        }

        private static string Ids(IEnumerable<StoreItem> games) => string.Join(",", games.Select(game => game.Id));

        private static bool SameValue(object? a, object? b) => (a, b) switch
        {
            (FrontPicks.GamePass<StoreItem> x, FrontPicks.GamePass<StoreItem> y) =>
                (x.Feature?.Game.Id, x.Feature?.Shelf, Ids(x.Leaving), Ids(x.Coming)) == (y.Feature?.Game.Id, y.Feature?.Shelf, Ids(y.Leaving), Ids(y.Coming)),
            (IReadOnlyList<GamePassShelf> x, IReadOnlyList<GamePassShelf> y) =>
                x.Select(r => (r.Kind, r.Name, r.Ranked, Ids(r.Games))).SequenceEqual(y.Select(r => (r.Kind, r.Name, r.Ranked, Ids(r.Games)))),
            (List<StoreItem> x, List<StoreItem> y) => Ids(x) == Ids(y),
            _ => Equals(a, b),
        };

        [Fact]
        public void FeedChangedNamesEachChangedFeedOnceAndNothingElse()
        {
            var h = GamePass();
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

            Check("the first build", h.Build);
            Assert.Contains(GamePassViewModel.ShelvesFeed, told);
            Check("the same build", h.Build);
            Check("the catalog starts loading", () => { h.Loading = true; h.Ready = false; h.Model.CatalogChanged(); });
            Check("told again with nothing changed", () => h.Model.CatalogChanged());
            Check("it finishes with another game", () =>
            {
                h.Catalog.Add(Item("s13", "Shooter 13", "Shooter"));
                h.Loading = false;
                h.Ready = true;
                h.Model.CatalogChanged();
            });
            Check("the shelves built from it", h.Build);
            Check("search", () => h.Model.Run(GamePassViewModel.Search, "puzzle"));
            Check("search for the same", () => h.Model.Run(GamePassViewModel.Search, " puzzle "));
            Check("the catalog loses a puzzle while searching", () =>
            {
                h.Catalog.RemoveAll(item => item.Id == "p01");
                h.Model.CatalogChanged();
            });
            Check("clear the search", () => h.Model.Run(GamePassViewModel.Search, ""));
            Check("open a tile", () => h.Model.Run(GamePassViewModel.Open, h["s02"]));
            Check("open every game", () => h.Model.Run(GamePassViewModel.OpenAll));
            Assert.NotEmpty(h.Opened);
        }

        [Fact]
        public void WithNothingNotedYetTheCatalogChangingAnnouncesEveryFeed()
        {
            // Something started listening after the last change: what the catalog changed can't be compared, so every feed
            // is announced once; from then on only what differs.
            var h = GamePass();
            h.Build();
            var told = new List<string>();
            h.Model.FeedChanged += told.Add;
            h.Model.CatalogChanged();
            Assert.Equal(h.Model.FeedIds.OrderBy(id => id, StringComparer.Ordinal), told.OrderBy(id => id, StringComparer.Ordinal));
            told.Clear();
            h.Model.CatalogChanged();
            Assert.Empty(told);
        }

        [Fact]
        public void NothingIsNotedWithoutAListener()
        {
            // No subscriber: the calls behave as before and nothing is announced to anyone.
            var h = GamePass();
            h.Build();
            h.Model.CatalogChanged();
            Assert.True(h.Model.Run(GamePassViewModel.Search, "puzzle"));
            Assert.Equal("puzzle", h.Model.Query);
            Assert.NotEmpty((List<StoreItem>)h.Model.Read(GamePassViewModel.ResultsFeed)!);
        }
    }
}
