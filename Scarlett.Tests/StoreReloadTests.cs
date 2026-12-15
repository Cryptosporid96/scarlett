using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class StoreReloadTests
    {
        private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5), AfterRetry = TimeSpan.FromMinutes(2), Old = TimeSpan.FromHours(7);

        private static StoreGame Game(string key) => new() { Key = key, Title = key };

        private static List<(string Title, List<StoreGame> Games)> Shelves(params (string Title, string[] Keys)[] shelves) =>
            shelves.Select(shelf => (shelf.Title, shelf.Keys.Select(Game).ToList())).ToList();

        [Fact]
        public void AFirstLoadAndSettingsRefreshShowThatTheyLoad()
        {
            Assert.Equal(StoreLoad.Fresh, StoreReload.Decide(busy: false, loaded: false, force: false, complete: false, TimeSpan.Zero, showing: false));
            Assert.Equal(StoreLoad.Fresh, StoreReload.Decide(busy: false, loaded: true, force: true, complete: true, Fresh, showing: true));
        }

        [Fact]
        public void ARevisitKeepsCurrentShelves()
        {
            Assert.Equal(StoreLoad.Keep, StoreReload.Decide(false, true, false, complete: true, Fresh, true));
            // A short load is tried again only after a minute.
            Assert.Equal(StoreLoad.Keep, StoreReload.Decide(false, true, false, complete: false, TimeSpan.FromSeconds(30), true));
        }

        [Fact]
        public void ShortOrStaleShelvesLoadBehindTheShownOnes()
        {
            Assert.Equal(StoreLoad.Background, StoreReload.Decide(false, true, false, complete: false, AfterRetry, showing: true));
            Assert.Equal(StoreLoad.Background, StoreReload.Decide(false, true, false, complete: true, Old, showing: true));
            // With nothing shown there is nothing to keep in place: the Store says it loads.
            Assert.Equal(StoreLoad.Fresh, StoreReload.Decide(false, true, false, complete: false, AfterRetry, showing: false));
        }

        [Fact]
        public void OnlyOneLoadRunsAtATime()
        {
            Assert.Equal(StoreLoad.Busy, StoreReload.Decide(busy: true, loaded: true, force: false, complete: false, Old, showing: true));
            Assert.Equal(StoreLoad.Busy, StoreReload.Decide(busy: true, loaded: false, force: true, complete: false, Old, showing: false));
        }

        [Fact]
        public void ALoadReplacesTheShownShelvesWhenCompleteOrNoSmaller()
        {
            var shown = Shelves(("Top sellers", new[] { "a", "b" }), ("Deals", new[] { "c" }));
            var shorter = Shelves(("Top sellers", new[] { "a", "b" }));
            Assert.False(StoreReload.Replaces(complete: false, shown, shorter));
            Assert.True(StoreReload.Replaces(complete: true, shown, shorter));
            Assert.True(StoreReload.Replaces(complete: false, shorter, shown));
        }

        [Fact]
        public void ShelvesAreTheSameByTitlesAndGamesInOrder()
        {
            var a = Shelves(("Top sellers", new[] { "a", "b" }), ("Deals", new[] { "c" }));
            Assert.True(StoreReload.Same(a, Shelves(("Top sellers", new[] { "a", "b" }), ("Deals", new[] { "c" }))));
            Assert.False(StoreReload.Same(a, Shelves(("Top sellers", new[] { "b", "a" }), ("Deals", new[] { "c" }))));
            Assert.False(StoreReload.Same(a, Shelves(("Top sellers", new[] { "a", "b" }))));
            Assert.False(StoreReload.Same(a, Shelves(("Top sellers", new[] { "a", "b" }), ("On sale", new[] { "c" }))));
        }

        [Fact]
        public void ANewCopyKeepsTheFetchedPricesUntilFetchedAgain()
        {
            var known = Game("hades");
            known.Enriched = true;
            known.Description = "Roguelike";
            var steam = known.Offer(GameSource.Steam);
            steam.Price = 5; steam.PriceText = "€5"; steam.Regular = 25; steam.RegularText = "€25";
            var gog = known.Offer(GameSource.Gog);
            gog.PriceText = "US$6.00"; gog.CheckoutUri = "https://gog";

            // A deal's copy: a Steam offer without a price, and the deal's own Epic price.
            var fresh = Game("hades");
            fresh.Offer(GameSource.Steam);
            var epic = fresh.Offer(GameSource.Epic);
            epic.PriceText = "US$4.00";

            StoreReload.CarryOver(fresh, known);

            Assert.Equal(5, fresh.Offer(GameSource.Steam).Price);
            Assert.Equal("€25", fresh.Offer(GameSource.Steam).RegularText);
            Assert.Equal("US$6.00", fresh.Offer(GameSource.Gog).PriceText);
            Assert.NotSame(gog, fresh.Offer(GameSource.Gog));
            Assert.Equal("US$4.00", fresh.Offer(GameSource.Epic).PriceText);
            Assert.Equal("Roguelike", fresh.Description);
            Assert.False(fresh.Enriched);
        }

        [Fact]
        public void NothingCarriesOverFromAGameNotYetFetched()
        {
            var known = Game("hades");
            known.Offer(GameSource.Gog).PriceText = "US$6.00";
            var fresh = Game("hades");
            StoreReload.CarryOver(fresh, known);
            Assert.Empty(fresh.Offers);
        }
    }
}
