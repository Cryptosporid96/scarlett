using System.Collections.Generic;

namespace Scarlett.Controls
{
    /// <summary>One step from a list shown to the next: remove at, move from one place to another, or insert an item.</summary>
    internal enum ListEditKind { Remove, Move, Insert }

    /// <param name="Index">Where the step happens: the place removed at, the place moved to, the place inserted at.</param>
    /// <param name="From">For a move, where the item was (counted before it is taken out).</param>
    internal readonly record struct ListEdit<T>(ListEditKind Kind, int Index, int From, T? Item) where T : class;

    /// <summary>
    /// The few steps that turn the list a cover grid shows into the next one, when the next keeps the same tile objects
    /// (the Library keeps a game's tile across builds). A grid that is given a new list makes every tile again: for one
    /// game played, installed or added, that was a whole screen of tiles. Done step by step, the tiles that stay keep
    /// their elements, pictures and glows, and only the ones that come or go are made or dropped.
    /// Items are compared as objects. Null, meaning "give the grid the new list instead", when the lists hold an object
    /// twice or more than <c>maxEdits</c> steps would be needed (a new sort, another section), where starting over costs
    /// less than going step by step.
    /// WinUI-free, so it can be tested on its own.
    /// </summary>
    internal static class ListEdits
    {
        internal static List<ListEdit<T>>? Plan<T>(IReadOnlyList<T> from, IReadOnlyList<T> to, int maxEdits) where T : class
        {
            var wanted = new HashSet<T>(to, ReferenceEqualityComparer.Instance);
            if (wanted.Count != to.Count) return null;
            var had = new HashSet<T>(from, ReferenceEqualityComparer.Instance);
            if (had.Count != from.Count) return null;

            var edits = new List<ListEdit<T>>();
            var work = new List<T>(from);
            // What isn't wanted goes first, from the end, so the places counted stay right.
            for (int i = work.Count - 1; i >= 0; i--)
            {
                if (wanted.Contains(work[i])) continue;
                edits.Add(new(ListEditKind.Remove, i, i, null));
                work.RemoveAt(i);
                if (edits.Count > maxEdits) return null;
            }
            // Then place by place: the item that belongs there is moved up from further on, or comes in new. Everything
            // before the place already matches.
            for (int i = 0; i < to.Count; i++)
            {
                var item = to[i];
                if (i < work.Count && ReferenceEquals(work[i], item)) continue;
                int at = -1;
                for (int j = i + 1; j < work.Count; j++)
                    if (ReferenceEquals(work[j], item)) { at = j; break; }
                if (at >= 0)
                {
                    edits.Add(new(ListEditKind.Move, i, at, item));
                    work.RemoveAt(at);
                }
                else edits.Add(new(ListEditKind.Insert, i, i, item));
                work.Insert(i, item);
                if (edits.Count > maxEdits) return null;
            }
            return edits;
        }

        /// <summary>Applies the steps to <paramref name="list"/>, a move as a remove and an insert.</summary>
        internal static void Apply<T>(IList<T> list, IReadOnlyList<ListEdit<T>> edits) where T : class
        {
            foreach (var edit in edits)
            {
                switch (edit.Kind)
                {
                    case ListEditKind.Remove: list.RemoveAt(edit.Index); break;
                    case ListEditKind.Move:
                        list.RemoveAt(edit.From);
                        list.Insert(edit.Index, edit.Item!);
                        break;
                    case ListEditKind.Insert: list.Insert(edit.Index, edit.Item!); break;
                }
            }
        }
    }
}
