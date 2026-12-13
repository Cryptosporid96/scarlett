using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Scarlett.Extensions
{
    /// <summary>How a catalogue entry stands on this device, for the mark on its tile and what its page offers.</summary>
    internal enum EntryState { NotInstalled, Installed, UpdateAvailable, NeedsNewerScarlett }

    /// <summary>
    /// The catalogue's rules, free of the disk and the network: which addresses Scarlett fetches from, what Browse lists,
    /// how an entry stands against the installed themes, which update is offered, which block covers a file, whether
    /// downloaded bytes and a checked archive are the entry's, and which pictures Scarlett shows.
    /// </summary>
    internal static class CatalogueRules
    {
        public const string Origin = "https://eltarras.github.io/scarlett-catalogue/";
        public const string IndexUrl = Origin + "v1/index.json";
        public const long MaxThemeBytes = 8 * 1024 * 1024, MaxThumbBytes = 1024 * 1024, MaxScreenshotBytes = 4 * 1024 * 1024;

        private const string OriginHost = "eltarras.github.io";
        private const int MaxUrlLength = 300;

        /// <summary>
        /// Whether Scarlett may fetch from an address: absolute https under <see cref="Origin"/> (exact case), at most 300
        /// characters of printable ASCII, with no user info, query, fragment, <c>..</c>, backslash or percent escape, so
        /// nothing in the index can point anywhere but the catalogue's own files.
        /// </summary>
        public static bool AllowedUrl(string? url)
        {
            if (url == null || url.Length > MaxUrlLength || !url.StartsWith(Origin, StringComparison.Ordinal)) return false;
            foreach (char c in url)
                if (c is < '!' or > '~' or '\\' or '%' or '?' or '#' or '@') return false;
            if (url.Contains("..", StringComparison.Ordinal)) return false;
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
                && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
                && string.Equals(uri.Host, OriginHost, StringComparison.Ordinal);
        }

        /// <summary>
        /// What Browse lists, in the index's order: nothing blocked by ID or by its file's hash, and no samples while any
        /// real theme is left. While every theme left is a sample, the samples are listed: an empty store is no use, and
        /// the samples are real themes. They leave the grid by themselves once the first real theme is published, with
        /// no new release of Scarlett.
        /// </summary>
        public static IReadOnlyList<CatalogueEntry> Listed(CatalogueIndex index)
        {
            var open = new List<CatalogueEntry>();
            foreach (var entry in index.Themes)
                if (BlockOf(index, entry.Id, entry.File.Sha256) == null) open.Add(entry);
            if (OnlySamples(open)) return open;
            return open.FindAll(entry => !entry.Sample);
        }

        /// <summary>Whether <see cref="Listed"/> gives the samples: there are themes not blocked, and every one of them is a sample.</summary>
        public static bool SamplesShown(CatalogueIndex index)
        {
            var open = new List<CatalogueEntry>();
            foreach (var entry in index.Themes)
                if (BlockOf(index, entry.Id, entry.File.Sha256) == null) open.Add(entry);
            return open.Count > 0 && OnlySamples(open);
        }

        private static bool OnlySamples(List<CatalogueEntry> entries) => entries.TrueForAll(entry => entry.Sample);

        /// <summary>
        /// How an entry stands on this device. Not installed: NeedsNewerScarlett when this Scarlett can't use it, else
        /// NotInstalled. Installed at the same or a higher version: Installed. Installed at a lower version:
        /// UpdateAvailable when the installed copy came from the catalogue and this Scarlett can use the entry, else
        /// Installed. An installed theme never reads NeedsNewerScarlett: it works as it is. The entry is taken to be one
        /// <see cref="Listed"/> gives, so it isn't blocked.
        /// </summary>
        public static EntryState StateOf(CatalogueEntry entry, ThemeIndex installed, Version scarlett)
        {
            bool needsNewer = NeedsNewerScarlett(entry, scarlett);
            if (!installed.Themes.TryGetValue(entry.Id, out var theme)) return needsNewer ? EntryState.NeedsNewerScarlett : EntryState.NotInstalled;
            if (PackageFolders.CompareVersions(theme.Current.Version, entry.Version) >= 0) return EntryState.Installed;
            return !needsNewer && IsEntrysFile(entry, theme.Current.Hash) ? EntryState.UpdateAvailable : EntryState.Installed;
        }

        /// <summary>The installed file is one the catalogue lists or listed: the entry's ID with its file's hash or an earlier one's.</summary>
        public static bool FromCatalogue(CatalogueIndex index, string id, string hash)
        {
            foreach (var entry in index.Themes)
                if (string.Equals(entry.Id, id, StringComparison.Ordinal) && IsEntrysFile(entry, hash)) return true;
            return false;
        }

        /// <summary>
        /// The entry to update an installed theme to, or null: same ID, the installed copy is from the catalogue, the
        /// entry's version is higher (<see cref="PackageFolders.CompareVersions"/>), this Scarlett can use it, and it isn't blocked.
        /// </summary>
        public static CatalogueEntry? UpdateFor(CatalogueIndex index, InstalledTheme installed, Version scarlett)
        {
            CatalogueEntry? entry = null;
            foreach (var e in index.Themes)
            {
                if (!string.Equals(e.Id, installed.Id, StringComparison.Ordinal)) continue;
                entry = e;
                break;
            }
            if (entry == null || !FromCatalogue(index, installed.Id, installed.Current.Hash)) return null;
            if (PackageFolders.CompareVersions(entry.Version, installed.Current.Version) <= 0) return null;
            if (NeedsNewerScarlett(entry, scarlett)) return null;
            return BlockOf(index, entry.Id, entry.File.Sha256) == null ? entry : null;
        }

        /// <summary>The block that covers this theme file (by ID or by hash), or null. Malicious before broken before withdrawn.</summary>
        public static CatalogueBlock? BlockOf(CatalogueIndex index, string? id, string? hash)
        {
            string? normal = CatalogueIndex.NormalHash(hash);
            CatalogueBlock? found = null;
            foreach (var block in index.Blocked)
            {
                bool covers = (block.Id != null && id != null && string.Equals(block.Id, id, StringComparison.Ordinal))
                    || (block.Sha256 != null && normal != null && string.Equals(block.Sha256, normal, StringComparison.Ordinal));
                // BlockReason is in that order: the lowest value is the most serious.
                if (covers && (found == null || block.Reason < found.Reason)) found = block;
            }
            return found;
        }

        /// <summary>A downloaded file is the entry's: this size, this SHA-256 (lower-case hex).</summary>
        public static bool IsListedFile(CatalogueEntry entry, ReadOnlySpan<byte> bytes) =>
            bytes.Length == entry.File.Size && string.Equals(Sha256Hex(bytes), entry.File.Sha256, StringComparison.Ordinal);

        /// <summary>A checked archive is the entry's: the plan's ID and version are the entry's.</summary>
        public static bool IsEntrysTheme(CatalogueEntry entry, string? planId, string? planVersion) =>
            string.Equals(planId, entry.Id, StringComparison.Ordinal) && string.Equals(planVersion, entry.Version, StringComparison.Ordinal);

        /// <summary>
        /// Whether the entry asks for a newer Scarlett than this one, comparing the first three parts (a missing part is
        /// 0). An entry that asks for nothing suits every Scarlett.
        /// </summary>
        public static bool NeedsNewerScarlett(CatalogueEntry entry, Version scarlett)
        {
            if (entry.RequiresScarlett == null) return false;
            var parts = entry.RequiresScarlett.Split('.');
            long[] required = new long[3];
            for (int i = 0; i < 3 && i < parts.Length; i++)
                if (!long.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out required[i]))
                    return true;   // A number too large to read is newer than any Scarlett.
            long[] have = { scarlett.Major, scarlett.Minor, Math.Max(scarlett.Build, 0) };
            for (int i = 0; i < 3; i++)
                if (required[i] != have[i]) return required[i] > have[i];
            return false;
        }

        /// <summary>The longest side, in pixels, a catalogue picture may have.</summary>
        public const int MaxPictureSide = 4096;

        /// <summary>
        /// The pixel size a WebP file's header gives, read without decoding anything, or null when the bytes don't start
        /// with a well-formed header: a RIFF container of type WEBP whose first chunk is "VP8 " (lossy: after the 3-byte
        /// frame tag, the start code 9D 01 2A, then 14-bit width and height), "VP8L" (lossless: the signature byte 2F, then
        /// width - 1 and height - 1 in 14 bits each) or "VP8X" (extended: a flags byte and 3 reserved bytes, then the
        /// canvas's width - 1 and height - 1 in 24 bits each). Every number is little-endian.
        /// </summary>
        public static (int Width, int Height)? WebPSize(ReadOnlySpan<byte> file)
        {
            const int Data = 20;   // RIFF, size, WEBP, then the first chunk's FourCC and size.
            if (file.Length < Data + 5 || !file[..4].SequenceEqual("RIFF"u8) || !file.Slice(8, 4).SequenceEqual("WEBP"u8)) return null;
            var chunk = file.Slice(12, 4);
            if (chunk.SequenceEqual("VP8 "u8))
            {
                if (file.Length < Data + 10 || file[Data + 3] != 0x9D || file[Data + 4] != 0x01 || file[Data + 5] != 0x2A) return null;
                int width = (file[Data + 6] | file[Data + 7] << 8) & 0x3FFF;
                int height = (file[Data + 8] | file[Data + 9] << 8) & 0x3FFF;
                return width == 0 || height == 0 ? null : (width, height);
            }
            if (chunk.SequenceEqual("VP8L"u8))
            {
                if (file[Data] != 0x2F) return null;
                uint bits = (uint)(file[Data + 1] | file[Data + 2] << 8 | file[Data + 3] << 16 | file[Data + 4] << 24);
                return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            }
            if (chunk.SequenceEqual("VP8X"u8))
            {
                if (file.Length < Data + 10) return null;
                int width = (file[Data + 4] | file[Data + 5] << 8 | file[Data + 6] << 16) + 1;
                int height = (file[Data + 7] | file[Data + 8] << 8 | file[Data + 9] << 16) + 1;
                return (width, height);
            }
            return null;
        }

        /// <summary>
        /// Whether Scarlett shows a catalogue picture: a WebP (<see cref="WebPSize"/>) whose width and height are each 1 to
        /// <see cref="MaxPictureSide"/>, and, for an extended one, without the animation flag. The catalogue lists stills:
        /// an animated picture in a grid of tiles would cost frames, and a huge one would cost memory and time to decode.
        /// </summary>
        public static bool IsUsablePicture(ReadOnlySpan<byte> file)
        {
            if (WebPSize(file) is not { } size) return false;
            var (width, height) = size;
            if (width is < 1 or > MaxPictureSide || height is < 1 or > MaxPictureSide) return false;
            const byte Animated = 0x02;
            return !file.Slice(12, 4).SequenceEqual("VP8X"u8) || (file[20] & Animated) == 0;
        }

        /// <summary>The SHA-256 of some bytes in lower-case hex, as the theme store writes it.</summary>
        internal static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        private static bool IsEntrysFile(CatalogueEntry entry, string? hash)
        {
            string? normal = CatalogueIndex.NormalHash(hash);
            if (normal == null) return false;
            if (string.Equals(entry.File.Sha256, normal, StringComparison.Ordinal)) return true;
            foreach (var earlier in entry.Earlier)
                if (string.Equals(earlier.Sha256, normal, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
