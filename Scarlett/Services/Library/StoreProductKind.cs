using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Whether a store's product is a game of its own or something for one: DLC, an expansion, a season pass, a
    /// soundtrack, an artbook or a demo. The Store's and Game Pass's shelves and featured blocks list games only, and
    /// search still finds everything. Each store says what a product is in its own way; a title is the last resort.
    /// </summary>
    public static partial class StoreProductKind
    {
        /// <summary>Steam's store item types (IStoreBrowseService): every other type is DLC, music, a demo, a video and the like.</summary>
        public const int SteamGame = 0, SteamSoftware = 6, SteamHardware = 10;

        /// <summary>A Steam store item type that is something for a game rather than a game or software of its own.</summary>
        public static bool SteamTypeIsAddOn(int type) => type is not (SteamGame or SteamSoftware or SteamHardware);

        /// <summary>Steam's app details type ("game", "dlc", "music", "demo", …) for something that isn't a game of its own.</summary>
        public static bool SteamDetailsTypeIsAddOn(string? type) =>
            type is "dlc" or "music" or "video" or "demo" or "mod" or "advertising" or "episode" or "series";

        /// <summary>
        /// Epic's offer type (BASE_GAME, EDITION, BUNDLE, ADD_ON, DLC, OTHERS) and category paths ("games", "addons",
        /// "addons/durable"): an add-on by either.
        /// </summary>
        public static bool EpicIsAddOn(string? offerType, IEnumerable<string> categories) =>
            offerType is "ADD_ON" or "DLC" || categories.Any(path => path == "addons" || path.StartsWith("addons/", StringComparison.Ordinal));

        /// <summary>The Microsoft Store's product kind: games are "Game", add-ons "Durable" or "Consumable".</summary>
        public static bool XboxIsAddOn(string? productKind) => productKind is "Durable" or "Consumable" or "UnmanagedConsumable";

        // Only words that name an add-on outright: "Edition", "Bundle" and a bare "Pack" are games too.
        // Generated at build time: a pattern compiled the first time it was used held up the first Store or Game Pass load.
        [GeneratedRegex(@"\b(DLC|Soundtrack|OST|Season Pass|Expansion Pass|Expansion Pack|Art ?book|Digital Art(work)?s?|Add-?On|(Character|Costume|Skin|Track|Map|Upgrade) Pack)\b", RegexOptions.IgnoreCase)]
        private static partial Regex AddOnTitle();

        /// <summary>For a product no store described: its title names it an add-on.</summary>
        public static bool TitleLooksLikeAddOn(string title) => AddOnTitle().IsMatch(title);

        [GeneratedRegex(@"\b(Bundle|Franchise Pack)\b", RegexOptions.IgnoreCase)]
        private static partial Regex BundleTitle();

        [GeneratedRegex(@"\b(Collection|Complete the Set)\b", RegexOptions.IgnoreCase)]
        private static partial Regex GogPackTitle();

        /// <summary>
        /// A deal that sells several games together, which the Deals shelf leaves out (CheapShark doesn't say, so the
        /// title decides). "Bundle" and "Franchise Pack" name one on any store. On GOG a "Collection" or "Complete the
        /// Set" with no Steam app is one of its packs too; a collection Steam sells as one app is a game.
        /// </summary>
        /// <param name="gog">The deal is GOG's.</param>
        /// <param name="steamApp">CheapShark matched it to a Steam app.</param>
        public static bool DealIsBundle(string title, bool gog, bool steamApp) =>
            BundleTitle().IsMatch(title) || gog && !steamApp && GogPackTitle().IsMatch(title);

        /// <summary>
        /// Marks a shelf game that isn't a game of its own. Steam's type decides for a Steam app it describes (hardware
        /// is marked as such); anything else goes by its title.
        /// </summary>
        /// <param name="steamTypes">Steam's store item type by app ID (<see cref="SteamTypes"/>).</param>
        public static void Mark(StoreGame game, IReadOnlyDictionary<string, int> steamTypes)
        {
            if (game.SteamAppId != null && steamTypes.TryGetValue(game.SteamAppId, out int type))
            {
                game.IsHardware |= type == SteamHardware;
                game.IsAddOn = SteamTypeIsAddOn(type);
            }
            else game.IsAddOn = TitleLooksLikeAddOn(game.Title);
        }

        /// <summary>Steam's IStoreBrowseService/GetItems query for these apps' store items (no key needed).</summary>
        public static string SteamItemsUrl(IEnumerable<string> appIds, string country)
        {
            var json = new StringBuilder("{\"ids\":[");
            bool first = true;
            foreach (var id in appIds)
            {
                if (!uint.TryParse(id, out uint appId)) continue;
                if (!first) json.Append(',');
                json.Append("{\"appid\":").Append(appId).Append('}');
                first = false;
            }
            json.Append("],\"context\":{\"language\":\"english\",\"country_code\":\"").Append(JsonEncodedText.Encode(country)).Append("\"},\"data_request\":{}}");
            return "https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=" + Uri.EscapeDataString(json.ToString());
        }

        /// <summary>Each app's store item type from a GetItems answer. Apps Steam couldn't describe are left out.</summary>
        public static Dictionary<string, int> SteamTypes(string json)
        {
            var types = new Dictionary<string, int>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("store_items", out var items)
                || items.ValueKind != JsonValueKind.Array) return types;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("appid", out var appId) || appId.ValueKind != JsonValueKind.Number) continue;
                if (!item.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.Number || success.GetInt32() != 1) continue;
                // A protobuf answer may leave out a field at its default, and the default type is a game.
                int type = item.TryGetProperty("type", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : SteamGame;
                types[appId.GetUInt32().ToString()] = type;
            }
            return types;
        }
    }
}
