using System;
using System.Collections.Generic;

namespace Scarlett.Controls
{
    /// <summary>
    /// The footer's button hints (a glyph and its words), kept once built. Every tab, and the cursor's place on it, brings
    /// its own set of hints. Building a hint's elements again for each (a keycap, a label and the panel holding them) was
    /// most of the footer's cost on a tab switch at low power, and taking one out of the footer or putting one in costs
    /// nearly as much: XAML takes the whole hint out of the page or into it, and lays it out and draws it again.
    /// Changing a hint's words costs only those words. So each hint is chosen, in this order:
    /// <list type="number">
    /// <item>the same hint, showing now: nothing changes;</item>
    /// <item>a hint showing now with the same glyph (the one in that place first) takes the new words: the footer keeps
    /// its children, and with every set of hints in the same order of glyphs (A, X, Y, the triggers, B, ≡, ⧉) going from
    /// one tab to another mostly only changes words;</item>
    /// <item>a hint not showing with the same words, then one with the same glyph (the least recently shown), which takes
    /// the words;</item>
    /// <item>only when there is none, a new one.</item>
    /// </list>
    /// So no more hints are kept for a glyph than one set of hints has with it at once.
    /// Invalidation: <see cref="Clear"/> whenever what a hint looks like changes rather than what it says: the theme's
    /// colours, or the pad's button faces (a PlayStation "A" and an Xbox "A" are the same glyph here). The words come
    /// with each take, so a change of language only changes words.
    /// WinUI-free: <typeparamref name="T"/> is whatever holds one hint's elements.
    /// </summary>
    internal sealed class HintPool<T> where T : class
    {
        private sealed class Entry
        {
            public required string Glyph;
            public required string Label;
            public required T Item;
            /// <summary>The <see cref="Take"/> that last showed it; equal to the current one while a take is choosing.</summary>
            public long Used;
        }

        private readonly Func<string, string, T> _build;
        private readonly Action<T, string> _relabel;
        private readonly List<Entry> _entries = new();
        private List<Entry> _shown = new();
        private long _clock;

        /// <param name="build">Builds a hint's elements for a glyph and its words.</param>
        /// <param name="relabel">Changes a kept hint's words.</param>
        public HintPool(Func<string, string, T> build, Action<T, string> relabel)
        {
            _build = build;
            _relabel = relabel;
        }

        /// <summary>How many hints are kept, shown or not.</summary>
        public int Count => _entries.Count;

        /// <summary>
        /// The items for these hints, in their order, each item at most once: the ones showing now wherever their glyph
        /// is still wanted, then kept ones, then new ones (see the class). The caller shows exactly these.
        /// </summary>
        public IReadOnlyList<T> Take(IReadOnlyList<(string Glyph, string Label)> hints)
        {
            long now = ++_clock;
            var taken = new Entry?[hints.Count];

            // 1. The same hint, showing now.
            for (int i = 0; i < hints.Count; i++)
                foreach (var e in _shown)
                    if (e.Used != now && e.Glyph == hints[i].Glyph && e.Label == hints[i].Label) { taken[i] = Use(e, now); break; }

            // 2. A hint showing now with this glyph takes the words: the one in this place if it can, else the first.
            for (int i = 0; i < hints.Count; i++)
            {
                if (taken[i] != null) continue;
                var glyph = hints[i].Glyph;
                Entry? showing = i < _shown.Count && _shown[i].Used != now && _shown[i].Glyph == glyph ? _shown[i] : null;
                if (showing == null)
                    foreach (var e in _shown)
                        if (e.Used != now && e.Glyph == glyph) { showing = e; break; }
                if (showing != null) taken[i] = Relabel(Use(showing, now), hints[i].Label);
            }

            // 3. A kept hint with these words.
            for (int i = 0; i < hints.Count; i++)
            {
                if (taken[i] != null) continue;
                foreach (var e in _entries)
                    if (e.Used != now && e.Glyph == hints[i].Glyph && e.Label == hints[i].Label) { taken[i] = Use(e, now); break; }
            }

            // 4. A kept hint with this glyph, the least recently shown, takes the words; with none to spare, a new one.
            for (int i = 0; i < hints.Count; i++)
            {
                if (taken[i] != null) continue;
                var (glyph, label) = hints[i];
                Entry? spare = null;
                foreach (var e in _entries)
                    if (e.Used != now && e.Glyph == glyph && (spare == null || e.Used < spare.Used)) spare = e;
                if (spare != null)
                {
                    taken[i] = Relabel(Use(spare, now), label);
                    continue;
                }
                var made = new Entry { Glyph = glyph, Label = label, Item = _build(glyph, label), Used = now };
                _entries.Add(made);
                taken[i] = made;
            }

            _shown = new List<Entry>(taken.Length);
            var items = new T[taken.Length];
            for (int i = 0; i < taken.Length; i++)
            {
                _shown.Add(taken[i]!);
                items[i] = taken[i]!.Item;
            }
            return items;
        }

        /// <summary>Forget every hint (their look changed); the next <see cref="Take"/> builds what it needs.</summary>
        public void Clear()
        {
            _entries.Clear();
            _shown.Clear();
        }

        private static Entry Use(Entry e, long now)
        {
            e.Used = now;
            return e;
        }

        private Entry Relabel(Entry e, string label)
        {
            if (e.Label != label)
            {
                e.Label = label;
                _relabel(e.Item, label);
            }
            return e;
        }
    }

    /// <summary>Changing a panel's children to a new order with as few removals and insertions as it takes.</summary>
    internal static class PanelOrder
    {
        /// <summary>
        /// Bring <paramref name="shown"/>, a copy of a panel's children, to <paramref name="target"/> (distinct items),
        /// telling the panel each step: children not wanted are removed, children kept stay where they can, and only items
        /// out of place are moved or inserted. Returns whether anything changed.
        /// </summary>
        public static bool Match<T>(List<T> shown, IReadOnlyList<T> target, Action<int> removeAt, Action<int, T> insert) where T : class
        {
            bool changed = false;
            for (int i = shown.Count - 1; i >= 0; i--)
            {
                if (IndexOf(target, shown[i]) >= 0) continue;
                removeAt(i);
                shown.RemoveAt(i);
                changed = true;
            }
            for (int i = 0; i < target.Count; i++)
            {
                if (i < shown.Count && ReferenceEquals(shown[i], target[i])) continue;
                int at = IndexOf(shown, target[i]);
                if (at >= 0)
                {
                    removeAt(at);
                    shown.RemoveAt(at);
                }
                insert(i, target[i]);
                shown.Insert(i, target[i]);
                changed = true;
            }
            return changed;
        }

        private static int IndexOf<T>(IReadOnlyList<T> list, T item) where T : class
        {
            for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], item)) return i;
            return -1;
        }
    }
}
