using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Game Pass on PC: the catalog, the curated lists' product IDs and the list games not in the catalog yet (loaded
    /// once, then kept). Shared: the Game Pass tab shows them, and the Store's Game Pass shelf takes the catalog. Lives
    /// on the UI thread.
    /// </summary>
    internal sealed class GamePassFeed
    {
        private Task<List<StoreItem>>? _catalogTask;

        /// <summary>Every game included with Game Pass on PC.</summary>
        public List<StoreItem> Catalog { get; private set; } = new();

        /// <summary>The curated lists' product IDs, by their fixed English titles (StoreCatalog.GamePassLists).</summary>
        public Dictionary<string, List<string>> Lists { get; private set; } = new();

        /// <summary>Games on the lists that aren't in the catalog, e.g. coming soon.</summary>
        public List<StoreItem> Extras { get; private set; } = new();

        /// <summary>A load has started since the lists were last refreshed (it may still be running).</summary>
        public bool Requested { get; private set; }

        /// <summary>The last load has finished (or failed).</summary>
        public bool Ready { get; private set; }

        public bool Loading => Requested && !Ready;

        /// <summary>The catalog started or finished loading.</summary>
        public event Action? Changed;

        /// <summary>A download started, moved on or finished: the tiles' badges and the featured block's details update.</summary>
        public event Action? BadgesChanged;

        /// <summary>
        /// The store IDs of installed games, which Game Pass marks Installed and the Store's Game Pass shelf leaves out.
        /// Made once per list of games (LibraryService hands out the same list until the library changes) and shared:
        /// read it, don't change it.
        /// </summary>
        public static HashSet<string> InstalledIds()
        {
            var games = LibraryService.Games;
            if (_installed is { } kept && ReferenceEquals(kept.From, games)) return kept.Ids;
            var ids = games.Where(g => g.StoreId != null).Select(g => g.StoreId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _installed = new InstalledSet(games, ids);
            return ids;
        }

        private sealed record InstalledSet(IReadOnlyList<Game> From, HashSet<string> Ids);
        private static volatile InstalledSet? _installed;

        /// <summary>Loads the catalog once; <paramref name="force"/> fetches it again.</summary>
        public async void Load(bool force = false)
        {
            if (Loading || (Requested && !force)) return;
            Requested = true;
            Ready = false;
            Changed?.Invoke();
            try
            {
                // StoreCatalog reads and parses its files off the UI thread; what is left here is short (laps gp:load:*).
                Catalog = await FetchCatalogAsync(force);
                Lists = await StoreCatalog.GamePassListIdsAsync(force);
                long t = FrameProbe.Stamp();
                var known = Catalog.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = Lists.Values.SelectMany(v => v).Where(id => !known.Contains(id)).Distinct().ToList();
                FrameProbe.AddWorkSince("gp:load:missing", t);
                Extras = missing.Count > 0 ? await StoreCatalog.GamePassExtrasAsync(missing, force) : new();
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePass] load failed: {ex.Message}"); }
            Ready = true;
            long done = FrameProbe.Stamp();
            Changed?.Invoke();
            FrameProbe.AddWorkSince("gp:load:changed", done);
        }

        // StoreCatalog keeps what it fetched in LocalCache\catalog, a file per list, and reads a file instead of the network
        // for 12 hours (StoreCatalog.Cached). Checked a few minutes short of that, so a file can't go stale between the check
        // and the read.
        private static readonly TimeSpan CacheFresh = TimeSpan.FromHours(12) - TimeSpan.FromMinutes(5);

        /// <summary>
        /// Whether <see cref="Load"/> would be answered from the device alone: the catalog and every curated list are in
        /// StoreCatalog's cache and fresh, and so are the extra games if they were fetched at all. The tab's warm-up loads
        /// only then, as a warm-up asks nothing of the network. This follows StoreCatalog's file names and freshness: if
        /// those change, it answers false and the tab simply loads when it is first opened.
        /// </summary>
        public static bool CachedOnDevice()
        {
            try
            {
                var folder = Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "catalog");
                bool Fresh(string name) => File.Exists(Path.Combine(folder, name + ".json"))
                    && DateTime.UtcNow - File.GetLastWriteTimeUtc(Path.Combine(folder, name + ".json")) < CacheFresh;
                if (!Fresh("gamepass3") || StoreCatalog.GamePassLists.Any(list => !Fresh("gp_" + list.Id[..8]))) return false;
                // Only written when the lists had games the catalog hadn't: none then means none were needed.
                return !File.Exists(Path.Combine(folder, "gp_extras2.json")) || Fresh("gp_extras2");
            }
            catch { return false; }
        }

        /// <summary>Settings' store refresh: the next <see cref="Load"/> fetches the catalog again.</summary>
        public void Invalidate() => Requested = false;

        /// <summary>The catalog for the Store's Game Pass shelf: the one loaded here, or fetched (fetched again when forced).</summary>
        public Task<List<StoreItem>> CatalogAsync(bool force) =>
            Requested && Ready ? Task.FromResult(Catalog) : FetchCatalogAsync(force);

        public void RefreshBadges() => BadgesChanged?.Invoke();

        // The Store needs the base catalog too. Share it if both tabs are opened while it loads.
        private Task<List<StoreItem>> FetchCatalogAsync(bool force) =>
            _catalogTask is { IsCompleted: false } && !force ? _catalogTask : (_catalogTask = StoreCatalog.GamePassAsync(force));
    }
}
