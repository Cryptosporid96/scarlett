using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The unified store: shelves built from Steam's featured lists, cross-store deals, Epic's free games and
    /// Game Pass; each game appears once. Opening a game gathers every store's offer (Steam and Xbox prices in
    /// your currency; Epic/GOG via IsThereAnyDeal when a key is set, otherwise just listed).
    /// </summary>
    public static class UnifiedStore
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly SemaphoreSlim Gate = new(2, 2);
        // Price services rate-limit (HTTP 429). When one does, leave it alone for a while instead of hammering it.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> BlockedUntil = new();
        private static readonly SemaphoreSlim CheapSharkGate = new(1, 1);

        /// <summary>A shelf's title for people. Shelves are built with fixed English names (they double as lookups);
        /// translate them where they are shown, and pass anything else (Xbox's own genre names) through.</summary>
        public static string ShelfLabel(string title) => title switch
        {
            "Top sellers" => L10n.Get("ShelfTopSellers"),
            "Deals" => L10n.Get("ShelfDeals"),
            "Free games" => L10n.Get("ShelfFreeGames"),
            "On sale" or "Specials" => L10n.Get("ShelfOnSale"),
            "Included with Game Pass" => L10n.Get("IncludedWithGamePass"),
            "New releases" => L10n.Get("ShelfNewReleases"),
            "Free this week" => L10n.Get("ShelfFreeThisWeek"),
            "Free next" => L10n.Get("ShelfFreeNext"),
            "Most popular" => L10n.Get("ShelfMostPopular"),
            "Recently added" => L10n.Get("ShelfRecentlyAdded"),
            "Leaving soon" => L10n.Get("LeavingSoon"),
            "Coming soon" => L10n.Get("ComingSoon"),
            "Action & adventure" => L10n.Get("GenreActionAdventure"),
            "Shooter" => L10n.Get("GenreShooter"),
            "Role playing" => L10n.Get("GenreRolePlaying"),
            "Strategy" => L10n.Get("GenreStrategy"),
            "Racing & flying" => L10n.Get("GenreRacingFlying"),
            "Sports" => L10n.Get("GenreSports"),
            "Fighting" => L10n.Get("GenreFighting"),
            "Puzzle & trivia" => L10n.Get("GenrePuzzleTrivia"),
            "Platformer" => L10n.Get("GenrePlatformer"),
            "Simulation" => L10n.Get("GenreSimulation"),
            "Family & kids" => L10n.Get("GenreFamilyKids"),
            "Music" => L10n.Get("GenreMusic"),
            "Card & board" => L10n.Get("GenreCardBoard"),
            "Educational" => L10n.Get("GenreEducational"),
            "Tools" => L10n.Get("GenreTools"),
            "Other" => L10n.Get("GenreOther"),
            _ => title,
        };

        /// <summary>A price or status shown on a tile. "Free" and "Free now" are store sentinels, translated here.</summary>
        public static string PriceLabel(string? text) => text switch
        {
            "Free" => L10n.Get("PriceFree"),
            "Free now" => L10n.Get("PriceFreeNow"),
            "Free soon" => L10n.Get("PriceFreeSoon"),
            null => "",
            _ => text,
        };

        /// <summary>A store's name for people: on tiles, price chips and the game page.</summary>
        public static string StoreName(GameSource s) => s switch
        {
            GameSource.Steam => "Steam", GameSource.Xbox => "Xbox", GameSource.Epic => "Epic Games", GameSource.Gog => "GOG",
            GameSource.Emulated => L10n.Get("Emulated"), _ => L10n.Get("AddedByYou"),
        };

        private static bool Blocked(string host) => BlockedUntil.TryGetValue(host, out var until) && DateTime.UtcNow < until;

        /// <summary>GET with rate-limit handling: on 429 the host is skipped for 10 minutes.</summary>
        private static async Task<string?> GetAsync(string url)
        {
            var host = new Uri(url).Host;
            if (Blocked(host)) return null;
            using var res = await Http.GetAsync(url);
            if ((int)res.StatusCode == 429)
            {
                BlockedUntil[host] = DateTime.UtcNow.AddMinutes(10);
                DebugLogger.Log($"[Store] {host} is rate-limiting; pausing requests to it for 10 minutes");
                return null;
            }
            res.EnsureSuccessStatusCode();
            return await res.Content.ReadAsStringAsync();
        }
        private static readonly Regex Hardware = new(@"^(Steam (Deck|Machine|Frame|Controller|Link)|Valve Index)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static UnifiedStore() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0 (personal handheld game launcher)");

        /// <summary>Your store region from Windows' home location (e.g. "NL"), not the display language.</summary>
        public static string Country
        {
            get
            {
                try { var r = Windows.System.UserProfile.GlobalizationPreferences.HomeGeographicRegion; if (r.Length == 2) return r; }
                catch { }
                return RegionInfo.CurrentRegion.TwoLetterISORegionName;
            }
        }

        private static string Lang => "en-" + Country;

        public static string Key(string title) => new string(WebUtility.HtmlDecode(title).ToLowerInvariant()
            .Replace("™", "").Replace("®", "").Where(char.IsLetterOrDigit).ToArray());

        // ── Shelves ─────────────────────────────────────────────────────

        /// <summary>The Store's shelves, and whether every source answered: when one didn't, its shelf is missing or short.</summary>
        public sealed record StoreShelves(List<(string Title, List<StoreGame> Games)> Shelves, bool Complete);

        public static async Task<StoreShelves> ShelvesAsync(IEnumerable<StoreItem> gamePass)
        {
            var seen = new HashSet<string>();
            var shelves = new List<(string, List<StoreGame>)>();
            void Add(string title, IEnumerable<StoreGame> games)
            {
                var list = games.Where(g => g.IsGame && seen.Add(g.Key)).ToList();
                if (list.Count > 0) shelves.Add((title, list));
            }
            // A source that fails leaves its shelf out and the rest stand; the feed tries again on a later visit.
            bool complete = true;
            async Task<T> Read<T>(Task<T> task, T fallback)
            {
                try { return await task; }
                catch (Exception ex) { DebugLogger.Log($"[Store] shelf failed: {ex.Message}"); complete = false; return fallback; }
            }

            var steam = Task.Run(SteamFeaturedAsync);
            var deals = Task.Run(DealsAsync);
            var epic = Task.Run(EpicFreeAsync);
            var featured = await Read(steam, new Dictionary<string, List<StoreGame>>());
            if (featured.TryGetValue("top_sellers", out var top)) Add("Top sellers", top);
            var (dealList, dealsComplete) = await Read(deals, (new List<StoreGame>(), false));
            complete &= dealsComplete;
            // Deals only know the legacy Steam art path, which 404s for newer games: take the featured list's URL when it has the game.
            var current = featured.Values.SelectMany(l => l).Where(g => g.SteamAppId != null && g.WideUrl != null)
                .GroupBy(g => g.SteamAppId!).ToDictionary(g => g.Key, g => g.First().WideUrl!);
            foreach (var g in dealList)
                if (g.SteamAppId != null && current.TryGetValue(g.SteamAppId, out var wide))
                {
                    g.WideUrl = wide;
                    if (g.Offers.FirstOrDefault(o => o.Source == GameSource.Steam)?.Item is StoreItem item) item.WideUrl = wide;
                }
            // DLC, soundtracks and the like are left to search: Steam says what each of its apps is, other deals go by title.
            // Off the caller's thread (the UI's): reading Steam's answers and matching titles would otherwise run on it.
            var marking = featured.Values.SelectMany(list => list).Concat(dealList).ToList();
            await Task.Run(() => MarkAddOnsAsync(marking));
            Add("Deals", dealList);
            Add("Free games", await Read(epic, new List<StoreGame>()));
            if (featured.TryGetValue("specials", out var specials)) Add("On sale", specials);
            Add("Included with Game Pass", gamePass.Take(40).Select(FromGamePass));
            if (featured.TryGetValue("new_releases", out var fresh)) Add("New releases", fresh);
            return new StoreShelves(shelves, complete);
        }

        private static async Task MarkAddOnsAsync(IEnumerable<StoreGame> games)
        {
            var list = games.ToList();
            var ids = list.Select(game => game.SteamAppId).OfType<string>().Distinct().ToList();
            var types = new Dictionary<string, int>();
            try
            {
                foreach (var batch in ids.Chunk(50))
                    if (await GetAsync(StoreProductKind.SteamItemsUrl(batch, Country)) is string json)
                        foreach (var (id, type) in StoreProductKind.SteamTypes(json)) types[id] = type;
            }
            catch (Exception ex) { DebugLogger.Log($"[Store] Steam app types failed: {ex.Message}"); }
            foreach (var game in list) StoreProductKind.Mark(game, types);
        }

        private static async Task<T> Safe<T>(Task<T> task, T fallback)
        {
            try { return await task; }
            catch (Exception ex) { DebugLogger.Log($"[Store] shelf failed: {ex.Message}"); return fallback; }
        }

        private static StoreGame FromSteam(string appId, string name, decimal? price, string? priceText, string? regular, decimal? regularAmount = null,
            string? wideUrl = null)
        {
            var g = new StoreGame
            {
                Key = Key(name), Title = name, SteamAppId = appId, IsHardware = Hardware.IsMatch(name),
                // The legacy header path 404s for newer games; the featured API hands out working ones.
                WideUrl = wideUrl ?? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg",
                HeroUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_hero.jpg",
                CoverUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900.jpg",
            };
            var o = g.Offer(GameSource.Steam);
            o.Price = price; o.PriceText = priceText; o.RegularText = regular; o.Regular = regularAmount;
            o.CheckoutUri = "steam://store/" + appId;
            o.Item = new StoreItem { Id = appId, Title = name, Source = GameSource.Steam, CoverUrl = g.CoverUrl, HeroUrl = g.HeroUrl, WideUrl = g.WideUrl, InstallUri = "steam://install/" + appId };
            return g;
        }

        private static StoreGame FromGamePass(StoreItem i)
        {
            var g = new StoreGame { Key = Key(i.Title), Title = i.Title, WideUrl = i.HeroUrl ?? i.CoverUrl, HeroUrl = i.HeroUrl, CoverUrl = i.CoverUrl };
            var o = g.Offer(GameSource.Xbox);
            o.GamePass = true; o.PriceText = "Game Pass"; o.Item = i;
            o.CheckoutUri = "ms-windows-store://pdp/?productid=" + i.Id;
            return g;
        }

        private static async Task<Dictionary<string, List<StoreGame>>> SteamFeaturedAsync()
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/featuredcategories?cc={Country}&l=english"));
            var result = new Dictionary<string, List<StoreGame>>();
            foreach (var key in new[] { "top_sellers", "specials", "new_releases" })
            {
                if (!doc.RootElement.TryGetProperty(key, out var cat) || !cat.TryGetProperty("items", out var items)) continue;
                var list = new List<StoreGame>();
                foreach (var i in items.EnumerateArray())
                {
                    if (i.TryGetProperty("type", out var t) && t.GetInt32() != 0) continue;
                    var id = i.GetProperty("id").GetInt32().ToString();
                    var name = i.GetProperty("name").GetString() ?? id;
                    var currency = i.TryGetProperty("currency", out var c) ? c.GetString() ?? "EUR" : "EUR";
                    int? final = i.TryGetProperty("final_price", out var fp) && fp.ValueKind == JsonValueKind.Number ? fp.GetInt32() : null;
                    int? orig = i.TryGetProperty("original_price", out var op) && op.ValueKind == JsonValueKind.Number ? op.GetInt32() : null;
                    string? header = i.TryGetProperty("header_image", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
                    list.Add(FromSteam(id, name, final / 100m, final is int cents ? Money(cents, currency) : null,
                        orig > final ? Money(orig!.Value, currency) : null, orig / 100m, string.IsNullOrEmpty(header) ? null : header));
                }
                result[key] = list;
            }
            return result;
        }

        /// <summary>
        /// Cross-store deals from CheapShark: each store's (Steam, GOG, Epic) asked for apart, bundles left out, then taken
        /// in turn (<see cref="StoreDeals"/>). Used for discovery; prices are re-read locally on open. Complete is false
        /// when a store's deals couldn't be read: the others still make the shelf.
        /// </summary>
        private static async Task<(List<StoreGame> Deals, bool Complete)> DealsAsync()
        {
            var perStore = new List<IReadOnlyList<StoreGame>>();
            bool complete = true;
            foreach (var store in StoreDeals.Stores)
            {
                try { perStore.Add((await StoreDealsAsync(store)).Take(StoreDeals.PerStore).ToList()); }
                catch (Exception ex) { DebugLogger.Log($"[Store] deals from store {store} failed: {ex.Message}"); complete = false; }
            }
            // Nothing at all came back: fail as one, so the shelf is tried again like any other failed source.
            if (perStore.Count == 0) throw new InvalidOperationException("no store's deals could be read");
            return (StoreDeals.Interleave(perStore), complete);
        }

        /// <summary>One store's deals, best rated first, without bundles.</summary>
        private static async Task<List<StoreGame>> StoreDealsAsync(string storeId)
        {
            string? json;
            // Through GetAsync and the CheapShark gate, spaced like the game pages' calls: a rate limit holds back both.
            await CheapSharkGate.WaitAsync();
            try
            {
                json = await GetAsync(StoreDeals.Url(storeId));
                await Task.Delay(350);
            }
            finally { CheapSharkGate.Release(); }
            if (json == null) throw new InvalidOperationException("CheapShark is rate-limiting");
            using var doc = JsonDocument.Parse(json);
            // CheapShark refuses with an object ({"error": "…"}) rather than a list: say why instead of failing on its shape.
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("CheapShark deals: " + (doc.RootElement.TryGetProperty("error", out var error) ? error.ToString() : "not a list"));
            var list = new List<StoreGame>();
            foreach (var d in doc.RootElement.EnumerateArray())
            {
                var title = d.GetProperty("title").GetString() ?? "";
                var steamId = d.TryGetProperty("steamAppID", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                if (StoreProductKind.DealIsBundle(title, gog: storeId == "7", steamApp: !string.IsNullOrEmpty(steamId))) continue;
                var g = !string.IsNullOrEmpty(steamId)
                    ? FromSteam(steamId, title, null, null, null)
                    : new StoreGame { Key = Key(title), Title = title, WideUrl = d.GetProperty("thumb").GetString() };
                var source = d.GetProperty("storeID").GetString() switch
                {
                    "1" => GameSource.Steam, "7" => GameSource.Gog, "25" => GameSource.Epic, _ => (GameSource?)null,
                };
                if (source is GameSource store)
                {
                    int? discount = null;
                    if (d.TryGetProperty("savings", out var savings))
                    {
                        var text = savings.ValueKind == JsonValueKind.String ? savings.GetString() : savings.GetRawText();
                        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var percent) && percent is > 0 and <= 100)
                            discount = (int)Math.Round(percent, MidpointRounding.AwayFromZero);
                    }
                    var price = d.TryGetProperty("salePrice", out var sale) ? UsdPrice(sale.GetString()) : null;
                    g.FeaturedDeal = (store, price, discount);
                }
                list.Add(g);
            }
            return list;
        }

        private static async Task<List<StoreGame>> EpicFreeAsync()
        {
            var list = new List<StoreGame>();
            foreach (var shelf in await StoreBrowse.EpicAsync())
                foreach (var i in shelf.Items)
                {
                    var g = new StoreGame { Key = Key(i.Title), Title = i.Title, WideUrl = i.WideUrl, HeroUrl = i.HeroUrl, CoverUrl = i.CoverUrl, Description = i.Description, EpicPromotion = i.Price };
                    var o = g.Offer(GameSource.Epic);
                    o.Price = i.Price == "Free now" ? 0 : null;
                    o.PriceText = i.Price;
                    o.RegularText = i.OriginalPrice;
                    o.CheckoutUri = i.CheckoutUri;
                    list.Add(g);
                }
            return list;
        }

        // ── Search ──────────────────────────────────────────────────────

        public static async Task<List<StoreGame>> SearchAsync(string query)
        {
            var steam = Task.Run(() => StoreBrowse.SteamSearchAsync(query));
            var xbox = Task.Run(() => StoreBrowse.XboxSearchAsync(query));
            var epic = EpicStoreSearchAsync(query);
            var map = new Dictionary<string, StoreGame>();
            foreach (var i in await Safe(steam, new List<StoreItem>()))
            {
                var g = FromSteam(i.Id, i.Title, ParsePrice(i.Price), i.Price, i.OriginalPrice);
                if (!g.IsHardware) map.TryAdd(g.Key, g);
            }
            foreach (var i in await Safe(xbox, new List<StoreItem>()))
            {
                var key = XboxTitleKey(i.Title);
                if (!map.TryGetValue(key, out var g))
                    map[key] = g = new StoreGame { Key = key, Title = i.Title, WideUrl = i.WideUrl, HeroUrl = i.HeroUrl, CoverUrl = i.CoverUrl, Description = i.Description };
                ApplyXbox(g, i);
            }
            foreach (var item in await Safe(epic, new List<StoreGame>()))
            {
                if (!map.TryGetValue(item.Key, out var game)) map[item.Key] = item;
                else
                {
                    game.Offers.Add(item.Offers[0]);
                    game.WideUrl ??= item.WideUrl;
                }
            }
            return map.Values.ToList();
        }

        private static string XboxTitleKey(string title) =>
            Key(Regex.Replace(title, @"\s+Standard Edition\s*$", "", RegexOptions.IgnoreCase));

        private static async Task<List<StoreGame>> EpicStoreSearchAsync(string query)
        {
            string? json;
            await CheapSharkGate.WaitAsync();
            try
            {
                json = await GetAsync($"https://www.cheapshark.com/api/1.0/deals?storeID=25&pageSize=24&title={Uri.EscapeDataString(query)}");
                await Task.Delay(350);
            }
            finally { CheapSharkGate.Release(); }
            var games = new Dictionary<string, StoreGame>();
            if (json == null) return new();
            using var doc = JsonDocument.Parse(json);
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                string title = row.GetProperty("title").GetString() ?? "";
                string key = Key(title);
                if (key.Length == 0 || games.ContainsKey(key)) continue;
                var game = new StoreGame { Key = key, Title = title, WideUrl = row.GetProperty("thumb").GetString() };
                var offer = game.Offer(GameSource.Epic);
                offer.PriceText = UsdPrice(row.GetProperty("salePrice").GetString());
                offer.RegularText = UsdPrice(row.GetProperty("normalPrice").GetString());
                offer.CheckoutUri = "https://www.cheapshark.com/redirect?dealID=" + row.GetProperty("dealID").GetString();
                games.Add(key, game);
            }
            return games.Values.ToList();
        }

        private static string? UsdPrice(string? text) =>
            decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
                ? "US$" + amount.ToString("0.00", CultureInfo.InvariantCulture) : null;

        private static void ApplyXbox(StoreGame g, StoreItem i)
        {
            var o = g.Offer(GameSource.Xbox);
            if (o.Item != null && o.Item.Id != i.Id) return;
            o.Item ??= i;
            o.CheckoutUri = "ms-windows-store://pdp/?productid=" + i.Id;
            o.GamePass |= i.IncludedWithGamePass;
            if (i.Price != null)
            {
                o.Price = i.PriceAmount ?? ParsePrice(i.Price);
                o.PriceText = i.Price;
                o.RegularText = i.OriginalPrice;
                o.Regular = ParsePrice(i.OriginalPrice);
            }
            if (!g.OwnDetails) g.Description ??= i.Description; // a "No match" pick stays bare
            g.HeroUrl ??= i.HeroUrl;
        }

        // ── Details: every store's offer, description, media ────────────

        public static async Task EnrichAsync(StoreGame g)
        {
            if (g.Enriched) return;
            await Gate.WaitAsync();
            try
            {
                var tasks = new List<Task>
                {
                    Try(() => SteamDetailsAsync(g)),
                    Try(() => XboxOfferAsync(g)),
                    Try(() => OtherStoresAsync(g)),
                };
                await Task.WhenAll(tasks);
                g.Enriched = !BlockedUntil.Values.Any(u => DateTime.UtcNow < u);
            }
            finally { Gate.Release(); }
        }

        private static async Task Try(Func<Task> f)
        {
            try { await f(); } catch (Exception ex) { DebugLogger.Log($"[Store] details failed: {ex.Message}"); }
        }

        private static async Task SteamDetailsAsync(StoreGame g)
        {
            if (g.SteamAppId is not string appId) return;
            var language = GameDisplayName.StoreCode();
            var json = await GetAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&cc={Country}&l={language}");
            if (json == null) return;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement.GetProperty(appId);
            if (!root.GetProperty("success").GetBoolean()) return;
            var d = root.GetProperty("data");
            if (d.TryGetProperty("type", out var type) && type.GetString() is string kind)
            {
                if (kind == "hardware") g.IsHardware = true;
                else if (StoreProductKind.SteamDetailsTypeIsAddOn(kind)) g.IsAddOn = true;
            }
            // The player's pick keeps its own description and media; a second enrich (after a rate limit) starts afresh.
            if (!g.OwnDetails && GameMetadata.ParseSteam(appId, json) is GameDetails details)
            {
                g.Description = details.Description ?? g.Description;
                g.Screenshots.Clear();
                g.Screenshots.AddRange(details.Screenshots);
                g.Videos.Clear();
                g.Videos.AddRange(details.Videos);
            }
            var o = g.Offer(GameSource.Steam);
            if (d.TryGetProperty("is_free", out var free) && free.GetBoolean())
            {
                o.Price = 0; o.PriceText = "Free"; o.Regular = null; o.RegularText = null;
            }
            else if (d.TryGetProperty("price_overview", out var po))
            {
                o.Price = po.GetProperty("final").GetInt32() / 100m;
                o.PriceText = po.GetProperty("final_formatted").GetString();
                o.Regular = po.TryGetProperty("initial", out var initial) && initial.ValueKind == JsonValueKind.Number ? initial.GetInt32() / 100m : null;
                var init = po.TryGetProperty("initial_formatted", out var i) ? i.GetString() : null;
                o.RegularText = string.IsNullOrEmpty(init) ? null : init;
            }
        }

        private static async Task XboxOfferAsync(StoreGame g)
        {
            if (g.Offers.Any(o => o.Source == GameSource.Xbox && o.Item != null && o.Price != null)) return;
            var results = await StoreBrowse.XboxSearchAsync(g.Title);
            var itemId = g.Offers.FirstOrDefault(o => o.Source == GameSource.Xbox)?.Item?.Id;
            var match = results.FirstOrDefault(r => r.Id == itemId)
                ?? results.FirstOrDefault(r => XboxTitleKey(r.Title) == XboxTitleKey(g.Title));
            if (match != null) ApplyXbox(g, match);
        }

        /// <summary>Epic and GOG: which stores sell it (CheapShark), and local prices when an IsThereAnyDeal key is set.</summary>
        private static async Task OtherStoresAsync(StoreGame g)
        {
            var url = g.SteamAppId != null
                ? $"https://www.cheapshark.com/api/1.0/games?steamAppID={g.SteamAppId}"
                : $"https://www.cheapshark.com/api/1.0/games?title={Uri.EscapeDataString(g.Title)}&limit=5";
            string? gameId = null;
            string? listJson, detailJson = null;
            await CheapSharkGate.WaitAsync();
            try
            {
                listJson = await GetAsync(url);
                await Task.Delay(350); // CheapShark asks clients to go easy
            }
            finally { CheapSharkGate.Release(); }
            if (listJson == null) { await IsThereAnyDealAsync(g); return; }
            using (var doc = JsonDocument.Parse(listJson))
                foreach (var r in doc.RootElement.EnumerateArray())
                    if (g.SteamAppId != null || Key(r.GetProperty("external").GetString() ?? "") == g.Key)
                    {
                        gameId = r.GetProperty("gameID").GetString();
                        if (g.SteamAppId == null && r.TryGetProperty("steamAppID", out var sid) && sid.ValueKind == JsonValueKind.String) g.SteamAppId = sid.GetString();
                        break;
                    }
            if (gameId == null) { await IsThereAnyDealAsync(g); return; }
            await CheapSharkGate.WaitAsync();
            try
            {
                detailJson = await GetAsync($"https://www.cheapshark.com/api/1.0/games?id={gameId}");
                await Task.Delay(350);
            }
            finally { CheapSharkGate.Release(); }
            if (detailJson == null) { await IsThereAnyDealAsync(g); return; }
            using var details = JsonDocument.Parse(detailJson);
            foreach (var deal in details.RootElement.GetProperty("deals").EnumerateArray())
            {
                var store = deal.GetProperty("storeID").GetString() switch { "25" => GameSource.Epic, "7" => GameSource.Gog, _ => (GameSource?)null };
                if (store == null) continue;
                var o = g.Offer(store.Value);
                o.CheckoutUri ??= "https://www.cheapshark.com/redirect?dealID=" + deal.GetProperty("dealID").GetString();
                o.PriceText ??= UsdPrice(deal.GetProperty("price").GetString());
                o.RegularText ??= UsdPrice(deal.GetProperty("retailPrice").GetString());
            }
            await IsThereAnyDealAsync(g);
        }

        /// <summary>Local-currency prices for every store via IsThereAnyDeal (needs a free API key in Settings).</summary>
        private static async Task IsThereAnyDealAsync(StoreGame g)
        {
            var key = SettingsStore.Clean(SettingsStore.Data.IsThereAnyDealKey);
            if (key == null) return;
            string? id = null;
            using (var look = JsonDocument.Parse(await Http.GetStringAsync(
                       g.SteamAppId != null ? $"https://api.isthereanydeal.com/games/lookup/v1?key={key}&appid={g.SteamAppId}"
                                            : $"https://api.isthereanydeal.com/games/lookup/v1?key={key}&title={Uri.EscapeDataString(g.Title)}")))
                if (look.RootElement.TryGetProperty("found", out var f) && f.GetBoolean()) id = look.RootElement.GetProperty("game").GetProperty("id").GetString();
            if (id == null) return;
            var body = new StringContent($"[\"{id}\"]", System.Text.Encoding.UTF8, "application/json");
            // shops: 61 Steam, 16 Epic, 35 GOG, 48 Microsoft Store
            using var res = await Http.PostAsync($"https://api.isthereanydeal.com/games/prices/v3?key={key}&country={Country}&shops=61,16,35,48", body);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            foreach (var game in doc.RootElement.EnumerateArray())
                foreach (var deal in game.GetProperty("deals").EnumerateArray())
                {
                    var shop = deal.GetProperty("shop").GetProperty("id").GetInt32();
                    var store = shop switch { 61 => GameSource.Steam, 16 => GameSource.Epic, 35 => GameSource.Gog, 48 => GameSource.Xbox, _ => (GameSource?)null };
                    if (store == null) continue;
                    var o = g.Offer(store.Value);
                    if (o.Price != null && store is GameSource.Steam or GameSource.Xbox) continue; // keep the store's own price
                    var price = deal.GetProperty("price");
                    o.Price = price.GetProperty("amount").GetDecimal();
                    o.PriceText = Money((int)Math.Round(o.Price.Value * 100), price.GetProperty("currency").GetString() ?? "EUR");
                    var regular = deal.GetProperty("regular").GetProperty("amount").GetDecimal();
                    o.Regular = regular;
                    o.RegularText = regular > o.Price ? Money((int)Math.Round(regular * 100), price.GetProperty("currency").GetString() ?? "EUR") : null;
                    o.CheckoutUri ??= deal.GetProperty("url").GetString();
                }
        }

        // ── helpers ─────────────────────────────────────────────────────

        public static decimal? ParsePrice(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (text.Contains("Free", StringComparison.OrdinalIgnoreCase)) return 0;
            var digits = Regex.Match(text, @"\d+([.,]\d{1,2})?").Value.Replace(',', '.');
            return decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
        }

        private static string Money(int cents, string currency)
        {
            if (cents == 0) return "Free";
            // Looking through every culture for the currency costs hundreds of objects, so the pick is kept per currency and country.
            var culture = MoneyCultures.GetOrAdd((currency, Country), key =>
                CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                    .FirstOrDefault(c => { try { return new RegionInfo(c.Name).ISOCurrencySymbol == key.Currency && c.Name.EndsWith(key.Country, StringComparison.OrdinalIgnoreCase); } catch { return false; } })
                ?? CultureInfo.GetCultures(CultureTypes.SpecificCultures).FirstOrDefault(c => { try { return new RegionInfo(c.Name).ISOCurrencySymbol == key.Currency; } catch { return false; } }));
            return (cents / 100m).ToString("C", culture ?? CultureInfo.CurrentCulture);
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Currency, string Country), CultureInfo?> MoneyCultures = new();
    }
}
