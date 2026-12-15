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

        private bool _complete;
        private DateTime _loadedAt;

        /// <summary>A load runs behind the shown shelves (<see cref="StoreLoad.Background"/>); <see cref="Loading"/> stays false.</summary>
        private bool _refreshing;

        /// <summary>Settings' refresh came while a background load ran: that load's shelves are dropped and a fresh load follows.</summary>
        private bool _forceAfter;

        /// <summary>Counts <see cref="Invalidate"/>: a background load that began before one doesn't put its shelves in.</summary>
        private int _generation;

        public async void Load(bool force = false)
        {
            var kind = StoreReload.Decide(Loading || _refreshing, Loaded, force, _complete, DateTime.UtcNow - _loadedAt, Shelves.Count > 0);
            switch (kind)
            {
                case StoreLoad.Busy:
                    if (force && _refreshing) _forceAfter = true;
                    return;
                case StoreLoad.Keep:
                    // Keep the laid-out cards when revisiting. Only their prices and statuses may have changed.
                    RefreshPrices();
                    return;
                case StoreLoad.Background:
                    await LoadBehindAsync();
                    return;
            }
            Loading = true;
            Changed?.Invoke();
            bool complete = false;
            try
            {
                var loaded = await FetchAsync(force);
                complete = loaded.Complete;
                // A retry that got fewer games than the shelves already show leaves them be until a fuller one.
                if (StoreReload.Replaces(complete, Shelves, loaded.Shelves)) Put(loaded.Shelves);
            }
            catch (Exception ex) { DebugLogger.Log($"[Store] load failed: {ex.Message}"); }
            _complete = complete;
            _loadedAt = DateTime.UtcNow;
            Loaded = true;
            Loading = false;
            Changed?.Invoke();
        }

        /// <summary>
        /// Loads the shelves again while the shown ones stay as they are (stale, or a short load being retried): nothing
        /// steps aside. The new shelves go in at the end, only when they take the shown ones' place and differ from them.
        /// </summary>
        private async Task LoadBehindAsync()
        {
            _refreshing = true;
            int generation = _generation;
            UnifiedStore.StoreShelves? loaded = null;
            try { loaded = await FetchAsync(false); }
            catch (Exception ex) { DebugLogger.Log($"[Store] reload failed: {ex.Message}"); }
            _refreshing = false;
            if (_forceAfter)
            {
                _forceAfter = false;
                Load(force: true);
                return;
            }
            // Invalidated meanwhile: the next visit loads afresh.
            if (generation != _generation) return;
            _loadedAt = DateTime.UtcNow;
            _complete = loaded?.Complete == true;
            if (loaded == null || !StoreReload.Replaces(_complete, Shelves, loaded.Shelves)) return;
            if (StoreReload.Same(Shelves, loaded.Shelves)) { RefreshPrices(); return; }
            Put(loaded.Shelves);
            Changed?.Invoke();
        }

        /// <summary>Fetches every shelf. Game Pass's catalog failing leaves out its shelf only, not the whole Store.</summary>
        private async Task<UnifiedStore.StoreShelves> FetchAsync(bool force)
        {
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
            return loaded with { Complete = loaded.Complete && gamePassRead };
        }

        /// <summary>Puts in new shelves. A game already known keeps what was fetched for it, so its tile keeps its price.</summary>
        private void Put(List<(string Title, List<StoreGame> Games)> shelves)
        {
            foreach (var (_, games) in shelves)
                foreach (var game in games)
                {
                    if (Games.TryGetValue(game.Key, out var known)) StoreReload.CarryOver(game, known);
                    Games[game.Key] = game;
                }
            Shelves = shelves;
        }

        /// <summary>Settings' store refresh: the next <see cref="Load"/> fetches the shelves again.</summary>
        public void Invalidate()
        {
            Loaded = false;
            _generation++;
        }

        public void RefreshPrices() => PricesChanged?.Invoke();

        /// <summary>Takes off the hardware and add-ons that games' details revealed (the earlier checks missed them).</summary>
        public void RemoveNonGames() =>
            Shelves = Shelves.Select(shelf => (shelf.Title, shelf.Games.Where(game => game.IsGame).ToList())).ToList();
    }
}
