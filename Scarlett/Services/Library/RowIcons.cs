using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Icons for list rows (<c>PadRow.IconOf</c>), ready to draw (<see cref="IconTileMath.ForRow"/>), kept while Scarlett
    /// runs so a list opened again shows them at once instead of reading them all again. Kept by the shell name of the
    /// item (a file's path, or "shell:AppsFolder\" with a Store app's ID), and kept when there is none, so an item
    /// without one (or one too slow to read) isn't asked again.
    /// </summary>
    internal static class RowIcons
    {
        /// <summary>A row's icon: premultiplied BGRA, top row first.</summary>
        internal sealed record Icon(byte[] Pixels, int Width, int Height);

        /// <summary>
        /// The most kept: about the programs of a well-filled Start menu. An icon is at most 96 pixels square (36 KB), so
        /// this is at most some 14 MB; past it the store starts again empty.
        /// </summary>
        private const int MostKept = 400;

        private static readonly Dictionary<string, Icon?> Kept = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether this item's icon was read before; <paramref name="icon"/> is null when it has none.</summary>
        public static bool TryKept(string item, out Icon? icon)
        {
            lock (Kept) return Kept.TryGetValue(item, out icon);
        }

        /// <summary>
        /// The item's icon, read in the queue for <paramref name="owner"/> (<see cref="ShellIcon.QueueAsync"/>) unless it is
        /// kept. Null: no icon, or the read was cancelled (not kept, so the next ask reads it).
        /// </summary>
        public static async Task<Icon?> GetAsync(string item, object owner)
        {
            if (TryKept(item, out var kept)) return kept;
            var read = await ShellIcon.QueueAsync(item, IconTileMath.RowAsk, owner).ConfigureAwait(false);
            if (read.Cancelled) return null;
            Icon? icon = null;
            if (read.Icon is { } found)
            {
                var (pixels, width, height) = IconTileMath.ForRow(found.Data, found.Width, found.Height);
                icon = new Icon(pixels, width, height);
            }
            lock (Kept)
            {
                if (Kept.Count >= MostKept) Kept.Clear();
                Kept[item] = icon;
            }
            return icon;
        }
    }
}
