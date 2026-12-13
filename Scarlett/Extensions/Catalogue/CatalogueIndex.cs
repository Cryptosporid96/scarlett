using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace Scarlett.Extensions
{
    /// <summary>A picture of a theme in the catalogue: where it is, its size in pixels and the SHA-256 of its file (lower-case hex).</summary>
    internal sealed record CataloguePicture(string Url, int Width, int Height, string Sha256);

    /// <summary>A theme's file in the catalogue: where it is, its size in bytes and its SHA-256 (lower-case hex).</summary>
    internal sealed record CatalogueFile(string Url, long Size, string Sha256);

    /// <summary>A version of a theme the catalogue listed before, by the SHA-256 of its file, so a copy installed then still counts as the catalogue's.</summary>
    internal sealed record CatalogueEarlier(string Version, string Sha256);

    /// <summary>How much a theme changes from the theme it builds on: screens, templates and values.</summary>
    internal sealed record CatalogueChanges(int Screens, int Templates, int Values);

    /// <summary>One theme in the catalogue, every field checked and every text made fit to show.</summary>
    internal sealed record CatalogueEntry(
        string Id, string Name, string? Author, string? Description, string Version,
        CatalogueFile File, IReadOnlyList<CatalogueEarlier> Earlier,
        string? RequiresScarlett,
        CatalogueChanges? Changes, CataloguePicture? Thumb, IReadOnlyList<CataloguePicture> Screenshots,
        bool Sample);

    /// <summary>Why the catalogue blocks a theme. Anything the index says that isn't one of these reads as broken.</summary>
    internal enum BlockReason { Malicious, Broken, Withdrawn }

    /// <summary>A theme the catalogue blocks, by its ID (every version) or by its file's SHA-256 (one file), never both.</summary>
    internal sealed record CatalogueBlock(string? Id, string? Sha256, BlockReason Reason, string? Note);

    /// <summary>
    /// The catalogue's index (<c>v1/index.json</c>): its sequence, which goes up by one at every publish, the themes it
    /// lists and the themes it blocks. Everything in the file is hostile input: <see cref="Parse"/> reads it by hand with
    /// a depth limit and caps, and leaves out any entry or blocked item that fails its own checks.
    /// </summary>
    internal sealed record CatalogueIndex(long Sequence, DateTimeOffset? Generated,
        IReadOnlyList<CatalogueEntry> Themes, IReadOnlyList<CatalogueBlock> Blocked)
    {
        public const int Schema = 1;
        public const int MaxBytes = 4 * 1024 * 1024;

        // Far more than the catalogue holds; they keep a hostile file from costing much.
        internal const int MaxDepth = 16, MaxEntries = 5000, MaxBlocked = 5000, MaxEarlier = 50, MaxScreenshots = 5;
        internal const int MaxIdLength = 64, MaxVersionLength = 40;
        internal const int MaxNameLength = 80, MaxAuthorLength = 60, MaxDescriptionLength = 500, MaxNoteLength = 200;
        private const int MaxChange = 100000, MaxPictureSide = 10000;

        public static readonly CatalogueIndex Empty = new(0, null, Array.Empty<CatalogueEntry>(), Array.Empty<CatalogueBlock>());

        private static readonly string[] DateFormats = { "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" };

        /// <summary>
        /// The index in a file's bytes, or null when they aren't one: larger than <see cref="MaxBytes"/>, not JSON, not an
        /// object, a schema other than 1, or a sequence that isn't a positive whole number. Never throws.
        /// </summary>
        public static CatalogueIndex? Parse(ReadOnlySpan<byte> json)
        {
            if (json.Length == 0 || json.Length > MaxBytes) return null;
            try
            {
                using var document = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { MaxDepth = MaxDepth });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number
                    || !schema.TryGetInt32(out int version) || version != Schema) return null;
                if (!root.TryGetProperty("sequence", out var sequenceElement) || sequenceElement.ValueKind != JsonValueKind.Number
                    || !sequenceElement.TryGetInt64(out long sequence) || sequence < 1) return null;

                var themes = new List<CatalogueEntry>();
                if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    int read = 0;
                    foreach (var item in entries.EnumerateArray())
                    {
                        if (read++ == MaxEntries) break;
                        var entry = ReadEntry(item);
                        if (entry != null && seen.Add(entry.Id)) themes.Add(entry);
                    }
                }

                var blocked = new List<CatalogueBlock>();
                if (root.TryGetProperty("blocked", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
                {
                    int read = 0;
                    foreach (var item in blocks.EnumerateArray())
                    {
                        if (read++ == MaxBlocked) break;
                        if (ReadBlock(item) is { } block) blocked.Add(block);
                    }
                }

                DateTimeOffset? generated = DateTimeOffset.TryParseExact(Text(root, "generated"), DateFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var when) ? when : null;
                return new CatalogueIndex(sequence, generated, themes, blocked);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or FormatException)
            {
                return null;
            }
        }

        private static CatalogueEntry? ReadEntry(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object || Text(e, "kind") != "theme") return null;
            string? id = Text(e, "id"), version = Text(e, "version");
            if (!IsId(id) || !IsVersion(version)) return null;
            string? name = Shown(Text(e, "name"), MaxNameLength);
            if (name == null) return null;
            var file = ReadFile(e);
            if (file == null) return null;
            return new CatalogueEntry(id, name, Shown(Text(e, "author"), MaxAuthorLength), Shown(Text(e, "description"), MaxDescriptionLength),
                version, file, ReadEarlier(e), ReadRequires(e), ReadChanges(e),
                e.TryGetProperty("thumb", out var thumb) ? ReadPicture(thumb) : null, ReadScreenshots(e),
                e.TryGetProperty("sample", out var sample) && sample.ValueKind == JsonValueKind.True);
        }

        private static CatalogueFile? ReadFile(JsonElement entry)
        {
            if (!entry.TryGetProperty("file", out var e) || e.ValueKind != JsonValueKind.Object) return null;
            string? url = Text(e, "url"), hash = NormalHash(Text(e, "sha256"));
            if (url == null || !CatalogueRules.AllowedUrl(url) || hash == null) return null;
            if (!e.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out long bytes)
                || bytes < 1 || bytes > CatalogueRules.MaxThemeBytes) return null;
            return new CatalogueFile(url, bytes, hash);
        }

        private static IReadOnlyList<CatalogueEarlier> ReadEarlier(JsonElement entry)
        {
            if (!entry.TryGetProperty("earlier", out var list) || list.ValueKind != JsonValueKind.Array) return Array.Empty<CatalogueEarlier>();
            var earlier = new List<CatalogueEarlier>();
            int read = 0;
            foreach (var e in list.EnumerateArray())
            {
                if (read++ == MaxEarlier) break;
                if (e.ValueKind != JsonValueKind.Object) continue;
                string? version = Text(e, "version"), hash = NormalHash(Text(e, "sha256"));
                if (IsVersion(version) && hash != null) earlier.Add(new CatalogueEarlier(version, hash));
            }
            return earlier;
        }

        private static string? ReadRequires(JsonElement entry)
        {
            if (!entry.TryGetProperty("requires", out var e) || e.ValueKind != JsonValueKind.Object) return null;
            string? scarlett = Text(e, "scarlett");
            return IsVersion(scarlett) ? scarlett : null;
        }

        private static CatalogueChanges? ReadChanges(JsonElement entry)
        {
            if (!entry.TryGetProperty("changes", out var e) || e.ValueKind != JsonValueKind.Object) return null;
            int? screens = Whole(e, "screens", 0, MaxChange), templates = Whole(e, "templates", 0, MaxChange), values = Whole(e, "values", 0, MaxChange);
            return screens is int s && templates is int t && values is int v ? new CatalogueChanges(s, t, v) : null;
        }

        private static IReadOnlyList<CataloguePicture> ReadScreenshots(JsonElement entry)
        {
            if (!entry.TryGetProperty("screenshots", out var list) || list.ValueKind != JsonValueKind.Array) return Array.Empty<CataloguePicture>();
            var pictures = new List<CataloguePicture>();
            foreach (var e in list.EnumerateArray())
            {
                if (pictures.Count == MaxScreenshots) break;
                if (ReadPicture(e) is { } picture) pictures.Add(picture);
            }
            return pictures;
        }

        private static CataloguePicture? ReadPicture(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            string? url = Text(e, "url"), hash = NormalHash(Text(e, "sha256"));
            int? width = Whole(e, "width", 1, MaxPictureSide), height = Whole(e, "height", 1, MaxPictureSide);
            if (url == null || !CatalogueRules.AllowedUrl(url) || hash == null || width is not int w || height is not int h) return null;
            return new CataloguePicture(url, w, h, hash);
        }

        private static CatalogueBlock? ReadBlock(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object || Text(e, "kind") != "theme") return null;
            bool hasId = Present(e, "id"), hasHash = Present(e, "sha256");
            if (hasId == hasHash) return null;
            string? id = null, hash = null;
            if (hasId)
            {
                id = Text(e, "id");
                if (!IsId(id)) return null;
            }
            else
            {
                hash = NormalHash(Text(e, "sha256"));
                if (hash == null) return null;
            }
            var reason = Text(e, "reason") switch
            {
                "malicious" => BlockReason.Malicious,
                "withdrawn" => BlockReason.Withdrawn,
                _ => BlockReason.Broken,
            };
            return new CatalogueBlock(id, hash, reason, Shown(Text(e, "note"), MaxNoteLength));
        }

        // ── Shapes ───────────────────────────────────────────────────────────

        /// <summary>
        /// Whether a text is a catalogue ID: two or more dot-separated parts, each of lower-case letters and digits in
        /// runs joined by single hyphens, at most 64 characters.
        /// </summary>
        internal static bool IsId([NotNullWhen(true)] string? id)
        {
            if (id is not { Length: > 0 and <= MaxIdLength }) return false;
            var parts = id.Split('.');
            if (parts.Length < 2) return false;
            foreach (var part in parts)
            {
                if (part.Length == 0 || part[0] == '-' || part[^1] == '-' || part.Contains("--", StringComparison.Ordinal)) return false;
                foreach (char c in part)
                    if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return false;
            }
            return true;
        }

        /// <summary>Whether a text is two to four dot-separated runs of digits, at most 40 characters.</summary>
        internal static bool IsVersion([NotNullWhen(true)] string? version)
        {
            if (version is not { Length: > 0 and <= MaxVersionLength }) return false;
            var parts = version.Split('.');
            if (parts.Length is < 2 or > 4) return false;
            foreach (var part in parts)
            {
                if (part.Length == 0) return false;
                foreach (char c in part)
                    if (c is not (>= '0' and <= '9')) return false;
            }
            return true;
        }

        /// <summary>
        /// A SHA-256 in hex of either case as lower-case hex, the way the theme store records an installed version's hash
        /// (<see cref="PackageFolders.IsHash"/>), so hashes compare ordinally; null when the text isn't one.
        /// </summary>
        internal static string? NormalHash(string? text)
        {
            if (text is not { Length: 64 }) return null;
            foreach (char c in text)
                if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')) return null;
            return text.ToLowerInvariant();
        }

        // Control characters and direction overrides out, runs of spaces as one, trimmed, then cut to the cap.
        private static string? Shown(string? text, int max) =>
            PackageManifest.DisplayText(text) is { } shown ? PackageManifest.Cut(shown, max) : null;

        private static int? Whole(JsonElement e, string property, int min, int max) =>
            e.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
            && number >= min && number <= max ? number : null;

        private static bool Present(JsonElement e, string property) =>
            e.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null;

        private static string? Text(JsonElement e, string property) =>
            e.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
