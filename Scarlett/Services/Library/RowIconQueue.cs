using System.Collections.Generic;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The order of a list's row icon reads (<see cref="ShellIcon.QueueAsync"/>): the newest list's first, as it is the
    /// one in front, and each list's in the order asked, from its top. A list that closes takes its reads out
    /// (<see cref="Drop"/>). Not thread-safe: the caller locks. Pure, so the tests check the order.
    /// </summary>
    internal sealed class RowIconQueue<T>
    {
        private readonly List<(object Owner, Queue<T> Items)> _batches = new();

        public int Count
        {
            get
            {
                int count = 0;
                foreach (var batch in _batches) count += batch.Items.Count;
                return count;
            }
        }

        /// <summary>A read for <paramref name="owner"/>: after its others when it asked last, else ahead of every other list's.</summary>
        public void Add(object owner, T item)
        {
            if (_batches.Count == 0 || !ReferenceEquals(_batches[^1].Owner, owner)) _batches.Add((owner, new Queue<T>()));
            _batches[^1].Items.Enqueue(item);
        }

        /// <summary>The next read: the newest list's first.</summary>
        public bool TryTake(out T item)
        {
            while (_batches.Count > 0)
            {
                var items = _batches[^1].Items;
                if (items.Count > 0)
                {
                    item = items.Dequeue();
                    if (items.Count == 0) _batches.RemoveAt(_batches.Count - 1);
                    return true;
                }
                _batches.RemoveAt(_batches.Count - 1);
            }
            item = default!;
            return false;
        }

        /// <summary>Takes out every read of <paramref name="owner"/> that hasn't started, and gives them back.</summary>
        public List<T> Drop(object owner)
        {
            var dropped = new List<T>();
            for (int i = _batches.Count - 1; i >= 0; i--)
            {
                if (!ReferenceEquals(_batches[i].Owner, owner)) continue;
                dropped.InsertRange(0, _batches[i].Items);
                _batches.RemoveAt(i);
            }
            return dropped;
        }
    }
}
