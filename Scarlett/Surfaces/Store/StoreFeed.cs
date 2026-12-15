using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The unified Store's games: its shelves (loaded once, then kept), and every game it has listed or found, by key.
    /// Shared: the Store tab shows the shelves, the game page takes a game's offers, description and media from the
    /// games, and Game Pass adds the games it opens there. Lives on the UI thread.
    /// </summary>
    internal sealed class StoreFeed
    {
        private readonly Func<bool, Task<List<StoreItem>>> _gamePassCatalog;
        private readonly Func<HashSet<string>> _installedIds;

        /// <param name="gamePassCatalog">Game Pass's catalog, for the Store's Game Pass shelf (fetched again when forced).</param>
        /// <param name="installedIds">The store IDs of installed games, which that shelf leaves out.</param>
        public StoreFeed(Func<bool, Task<List<StoreItem>>> gamePassCatalog, Func<HashSet<string>> installedIds)
        {
            _gamePassCatalog = gamePassCatalog;
            _installedIds = installedIds;
        }

        /// <summary>Every game the Store knows, by key: the shelves', search results, and Game Pass games opened as products.</summary>
        public Dictionary<string, StoreGame> Games { get; } = new();

        /// <summary>The shelves by their fixed English titles (UnifiedStore.ShelfLabel shows them), each game on one.</summary>
        public List<(string Title, List<StoreGame> Games)> Shelves { get; private set; } = new();

        public bool Loading { get; private set; }

        /// <summary>A load has finished (or failed) since the lists were last refreshed.</summary>
        public bool Loaded { get; private set; }

        /// <summary>The shelves started or finished loading.</summary>
        public event Action? Changed;

        /// <summary>Prices or what you own may have changed (a download, a game page's offers): the tiles' badges update.</summary>
        public event Action? PricesChanged;

        /// <summary>
        /// A load that some source failed (no connection yet after waking, a rate limit) is tried again on a later visit,
        /// at most this often. Without it the Store stayed short, or empty, until Settings' refresh or a restart.
        /// </summary>
        private static readonly TimeSpan RetryShortLoad = TimeSpan.FromMinutes(1);

        /// <summary>Shelves this old are fetched again on a visit: deals end and new ones start while Scarlett stays open for days.</summary>
        private static readonly TimeSpan Stale = TimeSpan.FromHours(6);

        private bool _complete;
        private DateTime _loadedAt;

        /// <summary>A visit now keeps the shelves: they loaded fully, or a short load was tried again only a moment ago, and they aren't stale.</summary>
        private bool Current
        {
            get
            {
                var age = DateTime.UtcNow - _loadedAt;
                return age < Stale && (_complete || age < RetryShortLoad);
            }
        }

        public async void Load(bool force = false)
        {
            if (Loading) return;
            // Keep the laid-out cards when revisiting. Only their prices and statuses may have changed.
            if (Loaded && !force && Current) { RefreshPrices(); return; }
            Loading = true;
            Changed?.Invoke();
            bool complete = false;
            try
            {
                // Game Pass's catalog failing leaves out its shelf only, not the whole Store.
                List<StoreItem> gamePass;
                bool gamePassRead = true;
                try { gamePass = await _gamePassCatalog(force); }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Store] Game Pass catalog failed: {ex.Message}");
                    gamePass = new();
                    gamePassRead = false;
                }
                var installed = _installedIds();
                var loaded = await UnifiedStore.ShelvesAsync(gamePass.Where(g => !installed.Contains(g.Id)));
                complete = loaded.Complete && gamePassRead;
                // A retry that got fewer games than the shelves already show leaves them be until a fuller one.
                if (complete || Count(loaded.Shelves) >= Count(Shelves))
                {
                    Shelves = loaded.Shelves;
                    foreach (var (_, games) in Shelves) foreach (var g in games) Games[g.Key] = g;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Store] load failed: {ex.Message}"); }
            _complete = complete;
            _loadedAt = DateTime.UtcNow;
            Loaded = true;
            Loading = false;
            Changed?.Invoke();
        }

        private static int Count(List<(string Title, List<StoreGame> Games)> shelves) => shelves.Sum(shelf => shelf.Games.Count);

        /// <summary>Settings' store refresh: the next <see cref="Load"/> fetches the shelves again.</summary>
        public void Invalidate() => Loaded = false;

        public void RefreshPrices() => PricesChanged?.Invoke();

        /// <summary>Takes off the hardware and add-ons that games' details revealed (the earlier checks missed them).</summary>
        public void RemoveNonGames() =>
            Shelves = Shelves.Select(shelf => (shelf.Title, shelf.Games.Where(game => game.IsGame).ToList())).ToList();
    }
}
