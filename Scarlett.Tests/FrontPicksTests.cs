using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class FrontPicksTests
    {
        private sealed record Game(string Id, bool Installed = false, DateOnly? Release = null);

        private static (string Title, List<Game> Games) Shelf(string title, params string[] ids) =>
            (title, ids.Select(id => new Game(id)).ToList());

        [Fact]
        public void StorePicksFromNamedShelvesWithoutRepeats()
        {
            var picks = FrontPicks.ForStore(new[]
            {
                Shelf("New releases", "TOP", "new", "second-new"),
                Shelf("Free games", "free"),
                Shelf("Deals", "top", "FREE", "new", "a", "a", "b", "c", "d", "e"),
                Shelf("Top sellers", "top", "other"),
            }, game => game.Id);

            Assert.Equal(new[] { "top", "free", "new", "a", "b", "c", "d" }, picks.Games.Select(game => game.Id));
            Assert.Equal("Top sellers", picks.Feature!.Shelf);
            Assert.Equal("Free games", picks.TopSpot!.Shelf);
            Assert.Equal("New releases", picks.BottomSpot!.Shelf);
        }

        [Fact]
        public void StoreKeepsPicksStillOnTheirShelvesWhenTheyLoadAgain()
        {
            var before = FrontPicks.ForStore(new[]
            {
                Shelf("Top sellers", "top", "other"),
                Shelf("Free games", "free"),
                Shelf("New releases", "new"),
                Shelf("Deals", "a", "b", "c", "d"),
            }, game => game.Id);
            // Loaded again: a new top seller and a new deal lead, the free game is gone, the old picks are still there.
            var again = FrontPicks.ForStore(new[]
            {
                Shelf("Top sellers", "zelda", "top", "other"),
                Shelf("Free games", "free2"),
                Shelf("New releases", "new"),
                Shelf("Deals", "z", "b", "a", "d", "c"),
            }, game => game.Id, keep: before);

            Assert.Equal("top", again.Feature!.Game.Id);
            Assert.Equal("free2", again.TopSpot!.Game.Id);
            Assert.Equal("new", again.BottomSpot!.Game.Id);
            Assert.Equal(new[] { "b", "a", "d", "c" }, again.Deals.Select(game => game.Id));
            // The new shelves' own copies, not the old ones.
            Assert.NotSame(before.Feature!.Game, again.Feature.Game);

            // A pick that left its shelf gives its place to the usual choice.
            var moved = FrontPicks.ForStore(new[] { Shelf("Top sellers", "zelda"), Shelf("New releases", "top") }, game => game.Id, keep: before);
            Assert.Equal("zelda", moved.Feature!.Game.Id);
        }

        [Fact]
        public void StoreFallsBackToNewReleasesThenTheFirstPopulatedShelf()
        {
            var releases = FrontPicks.ForStore(new[] { Shelf("Deals", "deal"), Shelf("New releases", "first", "second") }, game => game.Id);
            Assert.Equal(new[] { "first", "second", "deal" }, releases.Games.Select(game => game.Id));
            Assert.Equal("New releases", releases.Feature!.Shelf);
            Assert.Null(releases.TopSpot);
            Assert.Single(releases.Deals);

            var first = FrontPicks.ForStore(new[] { Shelf("Top sellers"), Shelf("On sale", "sale"), Shelf("Deals", "deal") }, game => game.Id);
            Assert.Equal("sale", first.Feature!.Game.Id);
            Assert.Equal("On sale", first.Feature.Shelf);
            Assert.Null(first.BottomSpot);
        }

        [Theory]
        [InlineData(false, false, "next", "third")]
        [InlineData(true, false, "free", "next")]
        [InlineData(false, true, "next", "new")]
        [InlineData(true, true, "free", "new")]
        public void StoreSpotsFallBackToNextUnusedTopSellers(bool free, bool recent, string top, string bottom)
        {
            var picks = FrontPicks.ForStore(new[]
            {
                Shelf("Top sellers", "feature", "next", "third"),
                free ? Shelf("Free games", "free") : Shelf("Free games"),
                recent ? Shelf("New releases", "new") : Shelf("New releases"),
            }, game => game.Id);
            Assert.Equal(new[] { "feature", top, bottom }, picks.Games.Select(game => game.Id));
            Assert.Equal(free ? "Free games" : "Top sellers", picks.TopSpot!.Shelf);
            Assert.Equal(recent ? "New releases" : "Top sellers", picks.BottomSpot!.Shelf);
        }

        [Fact]
        public void StoreHandlesNoGamesOrOnlyOneGame()
        {
            var empty = FrontPicks.ForStore(Array.Empty<(string, List<Game>)>(), game => game.Id);
            Assert.Empty(empty.Games);
            var one = FrontPicks.ForStore(new[] { Shelf("Deals", "deal") }, game => game.Id);
            Assert.Equal("deal", one.Feature!.Game.Id);
            Assert.Empty(one.Deals);
            Assert.Null(one.TopSpot);
            Assert.Null(one.BottomSpot);
        }

        [Theory]
        [InlineData(false, false, "recent", "Recently added")]
        [InlineData(true, false, "popular", "Most popular")]
        [InlineData(true, true, "recommended", "RecommendedForYou")]
        public void GamePassFeaturePrefersAnUninstalledGame(bool recentInstalled, bool popularInstalled, string expected, string shelf)
        {
            IEnumerable<Game> Games(string name) => name switch
            {
                "Recently added" => new[] { new Game("owned", Installed: true), new Game("recent", recentInstalled) },
                "Most popular" => new[] { new Game("popular", popularInstalled) },
                _ => Array.Empty<Game>(),
            };
            var picks = FrontPicks.ForGamePass(Games, new[] { new Game("recommended") }, game => game.Id, game => game.Installed, game => game.Release, new(2026, 12, 6));
            Assert.Equal(expected, picks.Feature!.Game.Id);
            Assert.Equal(shelf, picks.Feature.Shelf);
        }

        [Fact]
        public void GamePassPicksDistinctPanelGamesAndCapsPanelsAtFour()
        {
            var today = new DateOnly(2026, 12, 6);
            IEnumerable<Game> Games(string name) => name switch
            {
                "Recently added" => new[] { new Game("feature") },
                "Leaving soon" => new[] { new Game("FEATURE"), new Game("liked", Installed: true), new Game("other") },
                "Coming soon" => new[]
                {
                    new Game("liked"), new Game("undated"), new Game("later", Release: today.AddDays(6)),
                    new Game("past", Release: today.AddDays(-1)), new Game("first", Release: today), new Game("second", Release: today.AddDays(2)),
                },
                _ => Array.Empty<Game>(),
            };

            var picks = FrontPicks.ForGamePass(Games, Array.Empty<Game>(), game => game.Id, game => game.Installed, game => game.Release, today);
            Assert.Equal(new[] { "liked", "other" }, picks.Leaving.Select(game => game.Id));
            Assert.Equal(new[] { "first", "second", "later", "undated" }, picks.Coming.Select(game => game.Id));
        }

        [Fact]
        public void GamePassHandlesEmptyLists()
        {
            var picks = FrontPicks.ForGamePass(_ => Array.Empty<Game>(), Array.Empty<Game>(), game => game.Id, game => game.Installed, game => game.Release, new(2026, 12, 6));
            Assert.Null(picks.Feature);
            Assert.Empty(picks.Leaving);
            Assert.Empty(picks.Coming);
        }

        [Fact]
        public void ComingSoonKeepsListOrderWithinEqualAndUnknownDates()
        {
            var today = new DateOnly(2026, 12, 6);
            var games = new[]
            {
                new Game("unknown"), new Game("later", Release: today.AddDays(1)),
                new Game("past", Release: today.AddDays(-1)), new Game("today", Release: today),
                new Game("same day", Release: today), new Game("placeholder", Release: new DateOnly(9998, 12, 30)), new Game("another unknown"),
            };
            Assert.Equal(new[] { "today", "same day", "later", "unknown", "past", "placeholder", "another unknown" },
                FrontPicks.OrderComingSoon(games, game => game.Release, today).Select(game => game.Id));
            Assert.Null(FrontPicks.UpcomingDate(new DateOnly(9998, 12, 30), today));
        }

        [Theory]
        [InlineData(9.49, 10d, 5)]
        [InlineData(7.5, 12d, 38)]
        [InlineData(10d, 12d, 17)]
        [InlineData(null, 10d, null)]
        [InlineData(5d, null, null)]
        [InlineData(10d, 10d, null)]
        [InlineData(11d, 10d, null)]
        [InlineData(0d, 10d, null)]
        [InlineData(-1d, 10d, null)]
        public void DiscountUsesValidLocalPrices(double? sale, double? regular, int? expected) =>
            Assert.Equal(expected, FrontPicks.Discount((decimal?)sale, (decimal?)regular));
    }
}
