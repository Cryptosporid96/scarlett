using Scarlett.HostApi;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The tabs along the header (<c>nav.tab</c> contributions), by their screens' IDs (<see cref="ISurface.Id"/>): their order
    /// and visibility are the registry's, and LB / RB step through the ones shown, round from the ends. No XAML here, so the
    /// tests hold the stepping to it.
    /// </summary>
    internal static class ShellTabs
    {
        /// <summary>The contribution point's ID.</summary>
        public const string PointId = "nav.tab";

        /// <summary>The built-in tabs' IDs. Game Bar's "home" and "library" go by them.</summary>
        public const string Home = "home", Library = "library", GamePass = "game-pass", Store = "store", Friends = "friends";

        /// <summary>
        /// The next tab shown that way from <paramref name="from"/> (+1 right, -1 left) among <paramref name="tabs"/> (every
        /// tab, in the header's order), round from the ends. <paramref name="from"/> itself when no other tab shows.
        /// </summary>
        public static string Step<TValue, TContext>(IReadOnlyList<Contribution<TValue, TContext>> tabs, TContext context, string from, int delta)
        {
            int count = tabs.Count;
            int index = 0;
            for (int i = 0; i < count; i++) if (tabs[i].Id == from) index = i;
            for (int tried = 0; tried < count; tried++)
            {
                index = (index + delta + count) % count;
                if (tabs[index].IsVisible(context)) return tabs[index].Id;
            }
            return from;
        }

        /// <summary>
        /// <paramref name="tabs"/> in the order a frame's tabStrip gives (<paramref name="order"/>, tab IDs): the tabs it
        /// names first, as it names them, then the rest in their own order. Null or empty keeps the order as it is.
        /// </summary>
        public static IReadOnlyList<T> Ordered<T>(IReadOnlyList<T> tabs, Func<T, string> id, IReadOnlyList<string>? order)
        {
            if (order == null || order.Count == 0) return tabs;
            var ordered = new List<T>(tabs.Count);
            foreach (var wanted in order)
                foreach (var tab in tabs)
                    if (id(tab) == wanted && !ordered.Contains(tab)) ordered.Add(tab);
            foreach (var tab in tabs)
                if (!ordered.Contains(tab)) ordered.Add(tab);
            return ordered;
        }
    }
}
