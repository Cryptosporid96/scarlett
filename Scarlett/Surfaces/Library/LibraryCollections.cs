using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Library rail's built-in collections (<c>library.collection</c>): Installed, All games, Emulated, Apps and Hidden,
    /// with what each lists, how it searches, filters and sorts, the Add tile it ends with when nothing is searched, and
    /// its tiles' shape (Apps as icons, the rest as covers). No
    /// XAML: the app and the tests register them through it.
    /// </summary>
    internal static class LibraryCollections
    {
        /// <summary>The point the Library's rail is filled from. Visible for the rail's context (how many games and apps are hidden).</summary>
        public static readonly ContributionPoint<LibraryCollection, LibraryRailContext> Point = new(LibraryViewModel.PointId);

        /// <summary>
        /// Registers the built-in collections on <paramref name="point"/>, a hundred apart with room for the fixed pages
        /// (Achievements at 300, Downloads at 500): Installed (0), All games (100), Emulated (200), Apps (400) and Hidden
        /// (600, only while something is hidden).
        /// </summary>
        /// <param name="entries">Every title in the library with its copies (LibraryFeed).</param>
        /// <param name="apps">The apps that aren't hidden.</param>
        /// <param name="hidden">The hidden games and apps.</param>
        /// <param name="secondsPlayed">A game's time played, for Most played.</param>
        /// <param name="text">The name for a resource key (the rail's names).</param>
        /// <param name="version">
        /// What the lists and counts are made from, compared with <see cref="object.Equals(object, object)"/>: while it is
        /// the same, what a collection listed for a query and its count are kept (<see cref="LibraryListingMemo"/>). Null
        /// makes them afresh every time.
        /// </param>
        public static void Register(ContributionRegistry registry, ContributionPoint<LibraryCollection, LibraryRailContext> point,
            Func<IReadOnlyList<LibraryEntry>> entries, Func<IEnumerable<Game>> apps, Func<IReadOnlyList<Game>> hidden,
            Func<Game, long?> secondsPlayed, Func<string, string> text, Func<object?>? version = null)
        {
            var memo = version == null ? null : new LibraryListingMemo(version);
            Func<LibraryQuery, LibraryListing> Listed(string id, Func<LibraryQuery, LibraryListing> list)
            {
                if (memo is not { } kept) return list;
                return query => kept.List(id, query, () => list(query));
            }
            Func<int> Counted(string id, Func<int> count)
            {
                if (memo is not { } kept) return count;
                return () => kept.Count(id, count);
            }

            // The game lists: the titles that aren't emulated, Installed's only those installed unless something is searched.
            LibraryListing Games(LibraryQuery query, bool allGames)
            {
                var shown = LibraryCatalog.FilterAndSort(
                    entries().Where(e => !e.Emulated), query.Search, allGames, query.Store, query.Sort, secondsPlayed).ToList();
                var tiles = shown.Select(e => new LibraryTile(e)).ToList();
                if (query.Search.Length == 0 && query.Store is (null or GameSource.Manual)) tiles.Add(new LibraryTile(LibraryViewModel.AddGameTag));
                return new LibraryListing(tiles, shown.Count);
            }

            registry.Add(point, LibraryViewModel.Installed, new LibraryCollection(() => text("Installed"),
                Listed(LibraryViewModel.Installed, query => Games(query, false)),
                Counted(LibraryViewModel.Installed, () => entries().Count(LibraryCatalog.InInstalledView)), Sorted: true), order: 0);

            registry.Add(point, LibraryViewModel.AllGames, new LibraryCollection(() => text("AllGames"),
                Listed(LibraryViewModel.AllGames, query => Games(query, true)),
                Counted(LibraryViewModel.AllGames, () => entries().Count(e => !e.Emulated)), Sorted: true), order: 100);

            // Emulated games come from no store: the store filter doesn't narrow them.
            registry.Add(point, LibraryViewModel.Emulated, new LibraryCollection(() => text("Emulated"),
                Listed(LibraryViewModel.Emulated, query =>
                {
                    var shown = LibraryCatalog.FilterAndSort(
                        entries().Where(e => e.Emulated), query.Search, true, null, query.Sort, secondsPlayed).ToList();
                    var tiles = shown.Select(e => new LibraryTile(e)).ToList();
                    if (query.Search.Length == 0) tiles.Add(new LibraryTile(LibraryViewModel.AddEmulatedTag));
                    return new LibraryListing(tiles, shown.Count);
                }),
                Counted(LibraryViewModel.Emulated, () => entries().Count(e => e.Emulated)), Sorted: true), order: 200);

            // Apps by name, whatever the sort, each shown as its own icon.
            registry.Add(point, LibraryViewModel.Apps, new LibraryCollection(() => text("AllApps"),
                Listed(LibraryViewModel.Apps, query =>
                {
                    var shown = apps().Where(g => LibraryCatalog.MatchesSearch(g.Name, query.Search))
                        .OrderBy(g => NameOrder.Key(g.Name), NameOrder.Comparer).ToList();
                    var tiles = shown.Select(g => new LibraryTile(g)).ToList();
                    if (query.Search.Length == 0) tiles.Add(new LibraryTile(LibraryViewModel.AddAppTag));
                    return new LibraryListing(tiles, shown.Count);
                }),
                Counted(LibraryViewModel.Apps, () => apps().Count()), Shape: LibraryTileShape.Icon), order: 400);

            // The hidden games and apps, with nothing to add.
            registry.Add(point, LibraryViewModel.Hidden, new LibraryCollection(() => text("Hidden"),
                Listed(LibraryViewModel.Hidden, query =>
                {
                    var shown = hidden().Where(g => LibraryCatalog.MatchesSearch(g.Name, query.Search)).ToList();
                    return new LibraryListing(shown.Select(g => new LibraryTile(g)).ToList(), shown.Count);
                }),
                Counted(LibraryViewModel.Hidden, () => hidden().Count)), order: 600, visible: rail => rail.Hidden > 0);
        }
    }

    /// <summary>
    /// What the built-in collections listed for each query, and their counts, kept while what they are made from stays
    /// the same: a move along the rail, or back to a list already seen, then sorts and filters nothing. The version (what
    /// the lists are made from) is read on every call; when it differs from the last one, everything kept is dropped.
    /// Searching keeps a list per query typed, so past a few dozen the kept lists start afresh.
    /// </summary>
    internal sealed class LibraryListingMemo
    {
        private const int MaxLists = 48;
        private readonly Func<object?> _version;
        private readonly object _gate = new();
        private readonly Dictionary<(string Id, LibraryQuery Query), LibraryListing> _lists = new();
        private readonly Dictionary<string, int> _counts = new();
        private object? _madeFrom;
        private bool _made;

        /// <param name="version">What the lists are made from, compared with <see cref="object.Equals(object, object)"/>.</param>
        public LibraryListingMemo(Func<object?> version) => _version = version;

        /// <summary>What <paramref name="id"/> lists for <paramref name="query"/>: the kept listing, or <paramref name="make"/>'s, kept.</summary>
        public LibraryListing List(string id, LibraryQuery query, Func<LibraryListing> make)
        {
            lock (_gate)
            {
                Follow();
                if (_lists.TryGetValue((id, query), out var kept)) return kept;
                if (_lists.Count >= MaxLists) _lists.Clear();
                var listing = make();
                _lists[(id, query)] = listing;
                return listing;
            }
        }

        /// <summary><paramref name="id"/>'s count: the kept one, or <paramref name="make"/>'s, kept.</summary>
        public int Count(string id, Func<int> make)
        {
            lock (_gate)
            {
                Follow();
                if (_counts.TryGetValue(id, out var kept)) return kept;
                int count = make();
                _counts[id] = count;
                return count;
            }
        }

        private void Follow()
        {
            var now = _version();
            if (_made && Equals(now, _madeFrom)) return;
            _made = true;
            _madeFrom = now;
            _lists.Clear();
            _counts.Clear();
        }
    }
}
