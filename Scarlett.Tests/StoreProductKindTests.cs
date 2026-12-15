using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class StoreProductKindTests
    {
        private static StoreGame Game(string title, string? steamAppId = null) =>
            new() { Key = title.Replace(" ", "").ToLowerInvariant(), Title = title, SteamAppId = steamAppId };

        [Theory]
        [InlineData(0, false)]   // game
        [InlineData(6, false)]   // software (Wallpaper Engine, Lossless Scaling)
        [InlineData(10, false)]  // hardware: left out as hardware, not as an add-on
        [InlineData(1, true)]    // demo
        [InlineData(4, true)]    // DLC
        [InlineData(11, true)]   // music
        [InlineData(14, true)]   // advertising (a sale page)
        public void SteamTypesThatAreAddOns(int type, bool addOn) =>
            Assert.Equal(addOn, StoreProductKind.SteamTypeIsAddOn(type));

        [Theory]
        [InlineData("game", false)]
        [InlineData("hardware", false)]
        [InlineData(null, false)]
        [InlineData("dlc", true)]
        [InlineData("music", true)]
        [InlineData("demo", true)]
        public void SteamDetailsTypesThatAreAddOns(string? type, bool addOn) =>
            Assert.Equal(addOn, StoreProductKind.SteamDetailsTypeIsAddOn(type));

        [Fact]
        public void EpicAddOnsByOfferTypeOrCategory()
        {
            Assert.False(StoreProductKind.EpicIsAddOn("BASE_GAME", new[] { "freegames", "games", "games/edition/base" }));
            Assert.False(StoreProductKind.EpicIsAddOn("BUNDLE", new[] { "bundles", "freegames", "games", "bundles/games" }));
            Assert.False(StoreProductKind.EpicIsAddOn("OTHERS", new[] { "freegames/vaulted", "freegames", "games" }));
            Assert.True(StoreProductKind.EpicIsAddOn("ADD_ON", new[] { "addons", "freegames", "addons/durable" }));
            Assert.True(StoreProductKind.EpicIsAddOn("DLC", Array.Empty<string>()));
            Assert.True(StoreProductKind.EpicIsAddOn(null, new[] { "freegames", "addons/durable" }));
        }

        [Theory]
        [InlineData("Game", false)]
        [InlineData(null, false)]
        [InlineData("Durable", true)]
        [InlineData("Consumable", true)]
        public void XboxAddOnsByProductKind(string? kind, bool addOn) =>
            Assert.Equal(addOn, StoreProductKind.XboxIsAddOn(kind));

        [Theory]
        [InlineData("Hollow Knight - Official Soundtrack", true)]
        [InlineData("Thomas & Friends™: Wonders of Sodor – Henry Add-On", true)]
        [InlineData("Drunken Goddess Reflux - DIGITAL ARTWORKS", true)]
        [InlineData("Le Mans Ultimate - US Track Pack 3", true)]
        [InlineData("Cyberpunk 2077 Season Pass", true)]
        [InlineData("Some Game OST", true)]
        [InlineData("Ghost of Tsushima DIRECTOR'S CUT", false)]
        [InlineData("Warhammer 40,000: Darktide - Imperial Edition", false)]
        [InlineData("LISA: The Definitive Edition", false)]
        [InlineData("Lost Castle", false)]
        public void TitlesThatNameAnAddOn(string title, bool addOn) =>
            Assert.Equal(addOn, StoreProductKind.TitleLooksLikeAddOn(title));

        [Theory]
        // Titles from CheapShark's GOG and Epic deals, 2026-12-15.
        [InlineData("Middle-earth: The Shadow Bundle", true, true, true)]
        [InlineData("Darksiders Blades and Whip Franchise Pack", true, false, true)]
        [InlineData("Dying Light Franchise Bundle", false, false, true)]
        [InlineData("Dishonored Complete Collection", true, false, true)]
        [InlineData("BATTLETECH Mercenary Collection", true, false, true)]
        [InlineData("Golf With Your Friends - Complete the Set", true, false, true)]
        // A collection Steam sells as one app is a game, on GOG or anywhere.
        [InlineData("Homeworld Remastered Collection", true, true, false)]
        [InlineData("Homeworld Remastered Collection", false, false, false)]
        [InlineData("Frostpunk", true, true, false)]
        [InlineData("Neverwinter Nights: Enhanced Edition Digital Deluxe Edition", true, false, false)]
        [InlineData("Remnant II - Ultimate Edition", false, false, false)]
        public void DealsThatAreBundles(string title, bool gog, bool steamApp, bool bundle) =>
            Assert.Equal(bundle, StoreProductKind.DealIsBundle(title, gog, steamApp));

        [Fact]
        public void DealsAreTakenFromEachStoreInTurn()
        {
            var mixed = StoreDeals.Interleave(new IReadOnlyList<string>[] { new[] { "s1", "s2", "s3" }, new[] { "g1" }, new[] { "e1", "e2" } });
            Assert.Equal(new[] { "s1", "g1", "e1", "s2", "e2", "s3" }, mixed);
            Assert.Empty(StoreDeals.Interleave(Array.Empty<IReadOnlyList<string>>()));
        }

        [Fact]
        public void EachStoresDealsAreAskedForApart()
        {
            Assert.Equal(new[] { "1", "7", "25" }, StoreDeals.Stores);
            Assert.Equal("https://www.cheapshark.com/api/1.0/deals?storeID=7&onSale=1&sortBy=Deal%20Rating&pageSize=40&AAA=1", StoreDeals.Url("7"));
        }

        [Fact]
        public void SteamsTypeDecidesForAnAppItDescribes()
        {
            var types = new Dictionary<string, int> { ["5247570"] = 4, ["1675200"] = 10, ["2"] = 0 };
            // DLC whose title says nothing about it.
            var dlc = Game("Warhammer 40,000: Rogue Trader - Processional of the Damned", "5247570");
            // A game whose title happens to sound like an add-on.
            var game = Game("Soundtrack Attack", "2");
            var deck = Game("Steam Deck", "1675200");
            foreach (var g in new[] { dlc, game, deck }) StoreProductKind.Mark(g, types);

            Assert.True(dlc.IsAddOn);
            Assert.False(dlc.IsGame);
            Assert.False(game.IsAddOn);
            Assert.True(game.IsGame);
            Assert.True(deck.IsHardware);
            Assert.False(deck.IsAddOn);
            Assert.False(deck.IsGame);
        }

        [Fact]
        public void WithoutSteamsAnswerTheTitleDecides()
        {
            var types = new Dictionary<string, int>();
            var unknownSteam = Game("Hollow Knight - Official Soundtrack", "598190");
            var gogDeal = Game("The Witcher 3: Wild Hunt - Expansion Pass");
            var game = Game("The Witcher 3: Wild Hunt");
            foreach (var g in new[] { unknownSteam, gogDeal, game }) StoreProductKind.Mark(g, types);

            Assert.True(unknownSteam.IsAddOn);
            Assert.True(gogDeal.IsAddOn);
            Assert.True(game.IsGame);
        }

        [Fact]
        public void ReadsSteamsStoreItems()
        {
            const string json = """
                {"response":{"store_items":[
                  {"item_type":0,"id":5026150,"success":1,"visible":true,"name":"Darktide - Sisters Novitiate Class Deluxe Edition","appid":5026150,"type":4},
                  {"item_type":0,"id":2272360,"success":1,"visible":true,"name":"Warhammer 40,000: Dawn of War IV","appid":2272360,"type":0},
                  {"item_type":0,"id":1091500,"success":1,"name":"Cyberpunk 2077","appid":1091500},
                  {"item_type":0,"id":9,"success":2,"appid":9}
                ]}}
                """;
            var types = StoreProductKind.SteamTypes(json);
            Assert.Equal(4, types["5026150"]);
            Assert.Equal(0, types["2272360"]);
            // A field at its default may be left out: no type is a game.
            Assert.Equal(0, types["1091500"]);
            // Steam couldn't describe it: the title decides instead.
            Assert.False(types.ContainsKey("9"));
        }

        [Fact]
        public void TheSteamQueryCarriesOnlyAppIds()
        {
            var url = StoreProductKind.SteamItemsUrl(new[] { "1091500", "not-an-id", "4" }, "NL");
            Assert.StartsWith("https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=", url);
            var input = Uri.UnescapeDataString(url[(url.IndexOf('=') + 1)..]);
            Assert.Equal("""{"ids":[{"appid":1091500},{"appid":4}],"context":{"language":"english","country_code":"NL"},"data_request":{}}""", input);
        }
    }
}
