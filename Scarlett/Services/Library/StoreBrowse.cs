using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>A titled row of games in the Store.</summary>
    public sealed record Shelf(string Title, List<StoreItem> Items, bool RankedCovers = false);

    /// <summary>
    /// Store catalogs for browsing and buying: Steam (featured lists + search), Xbox (Game Pass + search),
    /// Epic (free games). Buying opens the store only at checkout.
    /// </summary>
    public static class StoreBrowse
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static string Country => UnifiedStore.Country;
        private static string Locale => CultureInfo.CurrentUICulture.Name is { Length: > 0 } l ? l : "en-US";

        static StoreBrowse() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0");

        // ── Steam ───────────────────────────────────────────────────────

        public static async Task<List<Shelf>> SteamAsync()
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/featuredcategories?cc={Country}&l=english"));
            var shelves = new List<Shelf>();
            foreach (var (key, title) in new[] { ("top_sellers", "Top sellers"), ("specials", "Specials"), ("new_releases", "New releases"), ("coming_soon", "Coming soon") })
            {
                if (!doc.RootElement.TryGetProperty(key, out var cat) || !cat.TryGetProperty("items", out var items)) continue;
                var list = new List<StoreItem>();
                foreach (var i in items.EnumerateArray())
                {
                    if (i.TryGetProperty("type", out var type) && type.GetInt32() != 0) continue; // apps only, not bundles
                    var id = i.GetProperty("id").GetInt32().ToString();
                    if (list.Any(x => x.Id == id)) continue;
                    int final = i.TryGetProperty("final_price", out var fp) ? fp.GetInt32() : 0;
                    int original = i.TryGetProperty("original_price", out var op) && op.ValueKind == JsonValueKind.Number ? op.GetInt32() : final;
                    string currency = i.TryGetProperty("currency", out var c) ? c.GetString() ?? "USD" : "USD";
                    list.Add(SteamItem(id, i.GetProperty("name").GetString() ?? id, Money(final, currency), original > final ? Money(original, currency) : null));
                }
                if (list.Count > 0) shelves.Add(new Shelf(title, list));
            }
            return shelves;
        }

        public static async Task<List<StoreItem>> SteamSearchAsync(string query)
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(query)}&cc={Country}&l=english"));
            var list = new List<StoreItem>();
            foreach (var i in doc.RootElement.GetProperty("items").EnumerateArray())
            {
                if (i.GetProperty("type").GetString() != "app") continue;
                var id = i.GetProperty("id").GetInt32().ToString();
                string? price = null, original = null;
                if (i.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object)
                {
                    var cur = p.GetProperty("currency").GetString() ?? "USD";
                    int f = p.GetProperty("final").GetInt32(), init = p.GetProperty("initial").GetInt32();
                    price = Money(f, cur);
                    if (init > f) original = Money(init, cur);
                }
                list.Add(SteamItem(id, i.GetProperty("name").GetString() ?? id, price ?? "Free", original));
            }
            return list;
        }

        private static StoreItem SteamItem(string id, string name, string? price, string? original) => new()
        {
            Id = id,
            Title = name,
            Source = GameSource.Steam,
            WideUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/header.jpg",
            CoverUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900.jpg",
            HeroUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_hero.jpg",
            Price = price,
            OriginalPrice = original,
            InstallUri = "steam://install/" + id,
            CheckoutUri = "steam://store/" + id,
        };

        /// <summary>Fill in description (and a better price) from Steam's app details.</summary>
        public static async Task SteamDetailsAsync(StoreItem item)
        {
            try
            {
                var language = GameDisplayName.StoreCode();
                using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={item.Id}&cc={Country}&l={language}"));
                var root = doc.RootElement.GetProperty(item.Id);
                if (!root.GetProperty("success").GetBoolean()) return;
                var data = root.GetProperty("data");
                item.Description = System.Net.WebUtility.HtmlDecode(data.TryGetProperty("short_description", out var d) ? d.GetString() : null);
                if (data.TryGetProperty("is_free", out var free) && free.GetBoolean()) item.Price = "Free";
                else if (data.TryGetProperty("price_overview", out var po))
                {
                    item.Price = po.GetProperty("final_formatted").GetString();
                    var init = po.TryGetProperty("initial_formatted", out var i) ? i.GetString() : null;
                    item.OriginalPrice = string.IsNullOrEmpty(init) ? null : init;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Store] Steam details {item.Id} failed: {ex.Message}"); }
        }

        private static string Money(int cents, string currency)
        {
            if (cents == 0) return "Free";
            try
            {
                // Kept per currency: looking through every culture costs hundreds of objects.
                var culture = MoneyCultures.GetOrAdd(currency, code => CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                    .FirstOrDefault(c => { try { return new RegionInfo(c.Name).ISOCurrencySymbol == code; } catch { return false; } }));
                return (cents / 100m).ToString("C", culture ?? CultureInfo.CurrentCulture);
            }
            catch { return $"{cents / 100m:0.00} {currency}"; }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CultureInfo?> MoneyCultures = new();

        // ── Xbox / Microsoft Store ──────────────────────────────────────

        public static async Task<List<StoreItem>> XboxSearchAsync(string query)
        {
            var url = $"https://storeedgefd.dsx.mp.microsoft.com/v9.0/search?market={Country}&locale={Locale}&query={Uri.EscapeDataString(query)}&deviceFamily=Windows.Desktop&mediaType=games";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var list = new List<StoreItem>();
            if (!doc.RootElement.TryGetProperty("Payload", out var payload) || !payload.TryGetProperty("SearchResults", out var results)) return list;
            foreach (var r in results.EnumerateArray())
            {
                var id = r.GetProperty("ProductId").GetString() ?? "";
                string? Img(params string[] kinds)
                {
                    if (!r.TryGetProperty("Images", out var imgs)) return null;
                    foreach (var k in kinds)
                        foreach (var i in imgs.EnumerateArray())
                            if (i.TryGetProperty("ImageType", out var t) && string.Equals(t.GetString(), k, StringComparison.OrdinalIgnoreCase))
                                return i.GetProperty("Url").GetString();
                    return null;
                }
                var price = r.TryGetProperty("DisplayPrice", out var dp) ? dp.GetString() : null;
                var strike = r.TryGetProperty("StrikethroughPrice", out var sp) ? sp.GetString()?.Trim('​', ' ') : null;
                if (string.IsNullOrEmpty(strike)) strike = null;
                bool gamePass = r.TryGetProperty("PlaintextPassName", out var pass) &&
                    pass.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(pass.GetString());
                decimal? amount = r.TryGetProperty("Price", out var rawPrice) && rawPrice.ValueKind == JsonValueKind.Number
                    ? rawPrice.GetDecimal() : null;
                if (gamePass)
                {
                    price = null;
                    amount = null;
                    if (r.TryGetProperty("SkusSummary", out var skus) && skus.ValueKind == JsonValueKind.Array)
                        foreach (var sku in skus.EnumerateArray())
                        {
                            if (!sku.TryGetProperty("DisplayMSRP", out var retail) || retail.ValueKind != JsonValueKind.String) continue;
                            price = retail.GetString();
                            if (sku.TryGetProperty("MSRP", out var msrp) && msrp.ValueKind == JsonValueKind.Number) amount = msrp.GetDecimal();
                            if (sku.TryGetProperty("SalePrices", out var sales) && sales.ValueKind == JsonValueKind.Array)
                                foreach (var sale in sales.EnumerateArray())
                                {
                                    if (sale.TryGetProperty("Conditions", out var condition) && condition.ValueKind != JsonValueKind.Null) continue;
                                    if (!sale.TryGetProperty("Price", out var salePrice) || salePrice.ValueKind != JsonValueKind.Number ||
                                        !sale.TryGetProperty("DisplayPrice", out var saleText) || saleText.ValueKind != JsonValueKind.String) continue;
                                    decimal discounted = salePrice.GetDecimal();
                                    if (amount.HasValue && discounted >= amount.Value) continue;
                                    strike ??= price;
                                    price = saleText.GetString();
                                    amount = discounted;
                                }
                            break;
                        }
                }
                list.Add(new StoreItem
                {
                    Id = id,
                    Title = r.GetProperty("Title").GetString() ?? id,
                    Source = GameSource.Xbox,
                    WideUrl = Img("SuperHeroArt", "TitledHeroArt", "BoxArt", "Poster") is string w ? w + "?w=600" : null,
                    CoverUrl = Img("Poster", "BoxArt") is string c ? c + "?w=300" : null,
                    HeroUrl = Img("SuperHeroArt", "TitledHeroArt", "BoxArt") is string h ? h + "?w=1920" : null,
                    Price = price,
                    PriceAmount = amount,
                    IncludedWithGamePass = gamePass,
                    OriginalPrice = string.IsNullOrEmpty(strike) ? null : strike,
                    Description = r.TryGetProperty("LongDescription", out var ld) ? ld.GetString() : null,
                    InstallUri = "msxbox://game/?productId=" + id,
                    CheckoutUri = "ms-windows-store://pdp/?productid=" + id,
                });
            }
            return list;
        }

        // ── Epic ────────────────────────────────────────────────────────

        public static async Task<List<Shelf>> EpicAsync()
        {
            var url = $"https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions?locale={Locale}&country={Country}&allowCountries={Country}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var now = new List<StoreItem>();
            var soon = new List<StoreItem>();
            foreach (var e in doc.RootElement.GetProperty("data").GetProperty("Catalog").GetProperty("searchStore").GetProperty("elements").EnumerateArray())
            {
                string? Img(params string[] types)
                {
                    foreach (var t in types)
                        foreach (var i in e.GetProperty("keyImages").EnumerateArray())
                            if (i.GetProperty("type").GetString() == t) return i.GetProperty("url").GetString();
                    return null;
                }
                var slug = e.TryGetProperty("productSlug", out var ps) && ps.ValueKind == JsonValueKind.String ? ps.GetString() : null;
                if (string.IsNullOrEmpty(slug) && e.TryGetProperty("catalogNs", out var ns) && ns.TryGetProperty("mappings", out var maps) && maps.ValueKind == JsonValueKind.Array && maps.GetArrayLength() > 0)
                    slug = maps[0].GetProperty("pageSlug").GetString();
                slug = slug?.Replace("/home", "");
                bool freeNow = false, freeSoon = false;
                if (e.TryGetProperty("promotions", out var promo) && promo.ValueKind == JsonValueKind.Object)
                {
                    freeNow = promo.TryGetProperty("promotionalOffers", out var po) && po.GetArrayLength() > 0;
                    freeSoon = promo.TryGetProperty("upcomingPromotionalOffers", out var up) && up.GetArrayLength() > 0;
                }
                if (!freeNow && !freeSoon) continue;
                // Free DLC for a game isn't a free game: the shelves list games only.
                var offerType = e.TryGetProperty("offerType", out var offer) && offer.ValueKind == JsonValueKind.String ? offer.GetString() : null;
                var categories = new List<string>();
                if (e.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                    foreach (var category in cats.EnumerateArray())
                        if (category.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String && path.GetString() is string text) categories.Add(text);
                if (StoreProductKind.EpicIsAddOn(offerType, categories)) continue;
                var price = e.GetProperty("price").GetProperty("totalPrice").GetProperty("fmtPrice");
                var item = new StoreItem
                {
                    Id = e.GetProperty("id").GetString() ?? "",
                    Title = e.GetProperty("title").GetString() ?? "",
                    Source = GameSource.Epic,
                    WideUrl = Img("OfferImageWide", "DieselStoreFrontWide", "Thumbnail"),
                    CoverUrl = Img("OfferImageTall", "DieselStoreFrontTall"),
                    HeroUrl = Img("OfferImageWide", "DieselStoreFrontWide"),
                    Price = freeNow ? "Free now" : "Free soon",
                    OriginalPrice = price.GetProperty("originalPrice").GetString(),
                    Description = e.TryGetProperty("description", out var d) ? d.GetString() : null,
                    CheckoutUri = slug == null ? "https://store.epicgames.com/" : $"https://store.epicgames.com/p/{slug}",
                };
                (freeNow ? now : soon).Add(item);
            }
            var shelves = new List<Shelf>();
            if (now.Count > 0) shelves.Add(new Shelf("Free this week", now));
            if (soon.Count > 0) shelves.Add(new Shelf("Free next", soon));
            return shelves;
        }
    }
}
