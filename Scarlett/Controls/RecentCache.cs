using System;
using System.Collections.Generic;

namespace Scarlett.Controls
{
    /// <summary>
    /// A small cache that keeps the most recently used values, up to a fixed number: past that, the one used longest ago
    /// goes. Used for the cover grids' decoded pictures (CardArtwork), so a tile made again for a cover it showed a moment
    /// ago (scrolling back, coming back to the tab) takes the picture that is already there instead of decoding the file
    /// again. Not thread-safe: each UI thread keeps its own.
    /// WinUI-free, so it can be tested on its own.
    /// </summary>
    internal sealed class RecentCache<TKey, TValue> where TKey : notnull
    {
        private readonly int _capacity;
        private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _byKey;
        // Most recently used first.
        private readonly LinkedList<(TKey Key, TValue Value)> _order = new();

        internal RecentCache(int capacity, IEqualityComparer<TKey>? comparer = null)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
            _byKey = new Dictionary<TKey, LinkedListNode<(TKey, TValue)>>(comparer);
        }

        internal int Count => _byKey.Count;

        /// <summary>The value kept for the key, which becomes the most recently used; false when there is none.</summary>
        internal bool TryGet(TKey key, out TValue value)
        {
            if (_byKey.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
            value = default!;
            return false;
        }

        /// <summary>Keeps the value as the most recently used, in place of one kept for the same key; the oldest goes past the limit.</summary>
        internal void Put(TKey key, TValue value)
        {
            if (_byKey.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _byKey.Remove(key);
            }
            _byKey[key] = _order.AddFirst((key, value));
            while (_byKey.Count > _capacity && _order.Last is { } oldest)
            {
                _order.RemoveLast();
                _byKey.Remove(oldest.Value.Key);
            }
        }

        internal bool Remove(TKey key)
        {
            if (!_byKey.Remove(key, out var node)) return false;
            _order.Remove(node);
            return true;
        }

        internal void Clear()
        {
            _byKey.Clear();
            _order.Clear();
        }
    }
}
