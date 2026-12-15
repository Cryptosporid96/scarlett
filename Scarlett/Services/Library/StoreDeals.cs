using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The Deals shelf's mix from CheapShark: each store's deals asked for apart and then taken in turn, so one store's
    /// list can't crowd out the others (asked for together, GOG's bundles and Epic took every place and Steam got none).
    /// </summary>
    public static class StoreDeals
    {
        /// <summary>CheapShark's store IDs, in the order the shelf takes from them: Steam, GOG, Epic.</summary>
        public static readonly IReadOnlyList<string> Stores = new[] { "1", "7", "25" };

        /// <summary>Deals the shelf takes from each store, after bundles are left out.</summary>
        public const int PerStore = 20;

        /// <summary>Deals asked for per store: more than are kept, so that leaving out bundles still leaves enough.</summary>
        public const int Asked = 40;

        /// <summary>A store's best-rated deals on games with a retail price of about US$30 or more (AAA).</summary>
        public static string Url(string storeId) =>
            $"https://www.cheapshark.com/api/1.0/deals?storeID={Uri.EscapeDataString(storeId)}&onSale=1&sortBy=Deal%20Rating&pageSize={Asked}&AAA=1";

        /// <summary>The lists taken in turn, one from each while any has one left: [a1, b1, c1, a2, b2, …].</summary>
        public static List<T> Interleave<T>(IEnumerable<IReadOnlyList<T>> lists)
        {
            var all = lists.ToList();
            int longest = all.Count == 0 ? 0 : all.Max(list => list.Count);
            var mixed = new List<T>(all.Sum(list => list.Count));
            for (int i = 0; i < longest; i++)
                foreach (var list in all)
                    if (i < list.Count) mixed.Add(list[i]);
            return mixed;
        }
    }
}
