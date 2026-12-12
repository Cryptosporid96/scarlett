using Scarlett.Extensions;
using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Scarlett.Plugins
{
    /// <summary>
    /// One installed version of a plugin: its folder under the plugin's, its version, its payload hash
    /// (PluginPackage.PayloadHash), when it came in, and the hash the player approved for it, if any. The approval holds
    /// only while it names this version's own hash (docs/plugins.md, "Install, update, roll back, remove").
    /// </summary>
    internal sealed record PluginVersion(string Folder, string Version, string Hash, DateTimeOffset Imported, string? ApprovedHash = null)
    {
        public bool Approved => ApprovedHash != null && ApprovedHash == Hash;
    }

    /// <summary>Why a plugin that was on is off without the player turning it off.</summary>
    internal static class PluginOffReason
    {
        /// <summary>It broke its limits <see cref="PluginLimits.Strikes"/> times.</summary>
        public const string Limits = "limits";
    }

    /// <summary>
    /// An installed plugin: its ID and name, the version in use and the one before it, whether the player turned it on,
    /// and why it went off by itself (<see cref="PluginOffReason"/>), if it did.
    /// </summary>
    internal sealed record InstalledPlugin(string Id, string Name, PluginVersion Current, PluginVersion? Previous, bool Enabled, string? OffReason)
    {
        /// <summary>On, and the version in use approved: what runs (outside safe mode).</summary>
        public bool Runs => Enabled && Current.Approved;
    }

    /// <summary>
    /// The plugins' <c>index.json</c>, their store's one commit point, written as the themes' is
    /// (<see cref="PackageFolders.WriteIndex"/>): each plugin with its current and previous folders, whether it is on, and
    /// each version's approval. Entries that don't make sense (an ID that isn't a package ID or is reserved, a folder name
    /// the store doesn't make, a hash that isn't one) are left out, so nothing read from it can lead outside the store.
    /// </summary>
    internal sealed record PluginIndex(IReadOnlyDictionary<string, InstalledPlugin> Plugins)
    {
        public const string FileName = "index.json";
        public const int Format = 1;

        private const int MaxBytes = 1024 * 1024;

        public static readonly PluginIndex Empty = new(new Dictionary<string, InstalledPlugin>(StringComparer.Ordinal));

        /// <summary>Reads the index: missing is empty; so is damaged, reported as <see cref="IndexState.Corrupt"/>.</summary>
        public static PluginIndex Read(string path, out IndexState state)
        {
            byte[] bytes;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    state = IndexState.Missing;
                    return Empty;
                }
                if (info.Length > MaxBytes)
                {
                    state = IndexState.Corrupt;
                    return Empty;
                }
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                state = IndexState.Corrupt;
                return Empty;
            }
            var index = Parse(bytes);
            state = index == null ? IndexState.Corrupt : IndexState.Read;
            return index ?? Empty;
        }

        /// <summary>The index in a file's bytes, or null when they aren't one.</summary>
        internal static PluginIndex? Parse(byte[] bytes)
        {
            try
            {
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number
                    || !format.TryGetInt32(out int version) || version != Format) return null;

                var plugins = new Dictionary<string, InstalledPlugin>(StringComparer.Ordinal);
                if (root.TryGetProperty("plugins", out var list) && list.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in list.EnumerateObject())
                    {
                        string id = entry.Name;
                        if (!ThemeLoader.IsPackageId(id) || ThemeLoader.IsReservedId(id) || entry.Value.ValueKind != JsonValueKind.Object) continue;
                        var current = ReadVersion(entry.Value, "current");
                        if (current == null) continue;
                        var previous = ReadVersion(entry.Value, "previous");
                        if (previous != null && previous.Folder == current.Folder) previous = null;
                        bool enabled = entry.Value.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
                        plugins[id] = new InstalledPlugin(id, Text(entry.Value, "name") ?? id, current, previous, enabled, Text(entry.Value, "offReason"));
                    }
                }
                return new PluginIndex(plugins);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static PluginVersion? ReadVersion(JsonElement plugin, string property)
        {
            if (!plugin.TryGetProperty(property, out var e) || e.ValueKind != JsonValueKind.Object) return null;
            string? folder = Text(e, "folder"), version = Text(e, "version"), hash = Text(e, "hash"), imported = Text(e, "imported"), approved = Text(e, "approved");
            if (folder == null || version == null || !PackageFolders.IsHash(hash) || !PackageFolders.IsVersionFolder(folder)) return null;
            var when = DateTimeOffset.TryParse(imported, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTimeOffset.MinValue;
            return new PluginVersion(folder, version, hash, when, PackageFolders.IsHash(approved) ? approved : null);
        }

        private static string? Text(JsonElement e, string property) =>
            e.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        /// <summary>The index as the bytes of its file.</summary>
        internal byte[] ToBytes()
        {
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("format", Format);
                writer.WriteStartObject("plugins");
                foreach (var plugin in Plugins.Values)
                {
                    writer.WriteStartObject(plugin.Id);
                    writer.WriteString("name", plugin.Name);
                    writer.WriteBoolean("enabled", plugin.Enabled);
                    if (plugin.OffReason != null) writer.WriteString("offReason", plugin.OffReason);
                    WriteVersion(writer, "current", plugin.Current);
                    if (plugin.Previous != null) WriteVersion(writer, "previous", plugin.Previous);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            return output.ToArray();
        }

        private static void WriteVersion(Utf8JsonWriter writer, string name, PluginVersion version)
        {
            writer.WriteStartObject(name);
            writer.WriteString("folder", version.Folder);
            writer.WriteString("version", version.Version);
            writer.WriteString("hash", version.Hash);
            writer.WriteString("imported", version.Imported.ToString("o", CultureInfo.InvariantCulture));
            if (version.ApprovedHash != null) writer.WriteString("approved", version.ApprovedHash);
            writer.WriteEndObject();
        }

        public PluginIndex With(InstalledPlugin plugin)
        {
            var plugins = new Dictionary<string, InstalledPlugin>(Plugins, StringComparer.Ordinal) { [plugin.Id] = plugin };
            return new PluginIndex(plugins);
        }

        public PluginIndex Without(string id)
        {
            var plugins = new Dictionary<string, InstalledPlugin>(Plugins, StringComparer.Ordinal);
            plugins.Remove(id);
            return new PluginIndex(plugins);
        }
    }
}
