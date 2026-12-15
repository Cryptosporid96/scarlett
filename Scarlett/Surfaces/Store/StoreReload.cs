using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>What a Store visit does with its shelves (<see cref="StoreReload.Decide"/>).</summary>
    internal enum StoreLoad
    {
        /// <summary>A load is already running: nothing more starts.</summary>
        Busy,
        /// <summary>The shelves are current: only their prices and statuses are refreshed.</summary>
        Keep,
        /// <summary>Load with the Store showing that it loads: the first load, after Settings' refresh, or with nothing shown.</summary>
        Fresh,
        /// <summary>Load behind the shelves already shown, and swap the new ones in at the end if they differ.</summary>
        Background,
    }

    /// <summary>
    /// When the Store's shelves are loaded again, and how new shelves take the place of shown ones without the Store
    /// stepping aside: the rules of <see cref="StoreFeed"/>, apart so they can be tested.
    /// </summary>
    internal static class StoreReload
    {
        /// <summary>
        /// A load that some source failed (no connection yet after waking, a rate limit) is tried again on a later visit,
        /// at most this often. Without it the Store stayed short, or empty, until Settings' refresh or a restart.
        /// </summary>
        public static readonly TimeSpan RetryShortLoad = TimeSpan.FromMinutes(1);

        /// <summary>Shelves this old are fetched again on a visit: deals end and new ones start while Scarlett stays open for days.</summary>
        public static readonly TimeSpan Stale = TimeSpan.FromHours(6);

        /// <param name="busy">A load, fresh or in the background, is running.</param>
        /// <param name="loaded">A load has finished since the shelves were last invalidated.</param>
        /// <param name="force">Settings' store refresh asks for it.</param>
        /// <param name="complete">Every source answered the last load.</param>
        /// <param name="age">Time since the last load finished.</param>
        /// <param name="showing">There are shelves to show meanwhile.</param>
        public static StoreLoad Decide(bool busy, bool loaded, bool force, bool complete, TimeSpan age, bool showing)
        {
            if (busy) return StoreLoad.Busy;
            if (!loaded || force) return StoreLoad.Fresh;
            if (age < Stale && (complete || age < RetryShortLoad)) return StoreLoad.Keep;
            return showing ? StoreLoad.Background : StoreLoad.Fresh;
        }

        /// <summary>A load's shelves take the place of the shown ones: all its sources answered, or it has at least as many games.</summary>
        public static bool Replaces(bool complete, IReadOnlyList<(string Title, List<StoreGame> Games)> shown,
            IReadOnlyList<(string Title, List<StoreGame> Games)> loaded) =>
            complete || Count(loaded) >= Count(shown);

        /// <summary>The same shelves, in the same order, with the same games in the same order.</summary>
        public static bool Same(IReadOnlyList<(string Title, List<StoreGame> Games)> a, IReadOnlyList<(string Title, List<StoreGame> Games)> b) =>
            a.Count == b.Count && a.Zip(b).All(pair => pair.First.Title == pair.Second.Title
                && pair.First.Games.Select(game => game.Key).SequenceEqual(pair.Second.Games.Select(game => game.Key)));

        /// <summary>
        /// Gives a game of new shelves what was already fetched for the same game (<paramref name="known"/>): the offers its
        /// own list didn't bring, a price where it has none, and its description and media. Its tile then keeps its
        /// price while it is fetched again (the game is left un-enriched), instead of going blank.
        /// </summary>
        public static void CarryOver(StoreGame fresh, StoreGame known)
        {
            if (ReferenceEquals(fresh, known) || !known.Enriched) return;
            foreach (var offer in known.Offers)
            {
                var mine = fresh.Offers.FirstOrDefault(o => o.Source == offer.Source);
                if (mine == null)
                    fresh.Offers.Add(mine = new StoreOffer { Source = offer.Source, CheckoutUri = offer.CheckoutUri, Item = offer.Item, GamePass = offer.GamePass });
                else if (mine.Price != null || mine.PriceText != null) continue; // the new list's own price stands
                mine.Price = offer.Price;
                mine.PriceText = offer.PriceText;
                mine.Regular = offer.Regular;
                mine.RegularText = offer.RegularText;
                mine.CheckoutUri ??= offer.CheckoutUri;
                mine.Item ??= offer.Item;
                mine.GamePass |= offer.GamePass;
            }
            fresh.SteamAppId ??= known.SteamAppId;
            fresh.Description ??= known.Description;
            if (fresh.Screenshots.Count == 0) fresh.Screenshots.AddRange(known.Screenshots);
            if (fresh.Videos.Count == 0) fresh.Videos.AddRange(known.Videos);
            fresh.IsHardware |= known.IsHardware;
            fresh.IsAddOn |= known.IsAddOn;
        }

        private static int Count(IReadOnlyList<(string Title, List<StoreGame> Games)> shelves) => shelves.Sum(shelf => shelf.Games.Count);
    }
}
