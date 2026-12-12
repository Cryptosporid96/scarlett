using Scarlett.Extensions;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Scarlett.Plugins
{
    /// <summary>
    /// A plugin's own stored data (docs/plugins.md, "API v1", <c>scarlett.storage</c>): keys to JSON values, kept in one
    /// file only this plugin reaches, at most <see cref="PluginLimits.StorageBytes"/> as JSON. Values cross in and out as
    /// JSON text, so nothing of the script's engine is held. Used on the plugin's own thread only; changes reach the disk
    /// when <see cref="Flush"/> runs after each call into the plugin, so a loop of sets is one write. No XAML: linked into
    /// the tests.
    /// </summary>
    internal sealed class PluginStorage
    {
        private readonly string _path;
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        private long _bytes = 2; // "{}"
        private bool _dirty;

        public PluginStorage(string path)
        {
            _path = path;
            Read();
        }

        /// <summary>The bytes the data takes as JSON, near enough: keys, values, quotes and separators.</summary>
        public long Bytes => _bytes;

        /// <summary>A key's value as JSON text, or null when there is none.</summary>
        public string? Get(string key) => _values.TryGetValue(key, out var json) ? json : null;

        /// <summary>
        /// Stores a value given as JSON text. Null when stored, otherwise why not: a key that is empty or too long, or the
        /// data growing past its cap (nothing changes then).
        /// </summary>
        public string? Set(string key, string json)
        {
            if (KeyProblem(key) is { } problem) return problem;
            long size = Size(key, json);
            if (size > PluginLimits.StorageBytes || !IsJson(json)) return "Only values JSON can hold are stored, nested at most 64 deep.";
            long before = _values.TryGetValue(key, out var old) ? Size(key, old) : 0;
            if (_bytes - before + size > PluginLimits.StorageBytes)
                return $"The plugin's stored data would pass {PluginLimits.StorageBytes / 1024} KiB. Remove something first.";
            _values[key] = json;
            _bytes += size - before;
            _dirty = true;
            return null;
        }

        public void Remove(string key)
        {
            if (!_values.Remove(key, out var old)) return;
            _bytes -= Size(key, old);
            _dirty = true;
        }

        public IReadOnlyCollection<string> Keys => _values.Keys;

        private static bool IsJson(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        internal static string? KeyProblem(string key) =>
            key.Length is 0 or > PluginLimits.MaxKeyLength ? $"A key is text of 1 to {PluginLimits.MaxKeyLength} characters." : null;

        // "key":value, — quotes, colon and comma, with the key as JSON writes it.
        private static long Size(string key, string json) => Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(key)) + Encoding.UTF8.GetByteCount(json) + 2;

        /// <summary>Writes the data when it changed since the last write. A failure is logged and tried again next time.</summary>
        public void Flush()
        {
            if (!_dirty) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                PackageFolders.WriteIndex(_path, ToBytes(), null);
                _dirty = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[Plugins] stored data not written: {e.Message}");
            }
        }

        private byte[] ToBytes()
        {
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output))
            {
                writer.WriteStartObject();
                foreach (var (key, json) in _values)
                {
                    writer.WritePropertyName(key);
                    writer.WriteRawValue(json, skipInputValidation: true);
                }
                writer.WriteEndObject();
            }
            return output.ToArray();
        }

        private void Read()
        {
            try
            {
                var info = new FileInfo(_path);
                // Twice the cap: room for how this writer and the size count differ, never an unbounded read.
                if (!info.Exists || info.Length > PluginLimits.StorageBytes * 2L) return;
                using var document = JsonDocument.Parse(File.ReadAllBytes(_path), new JsonDocumentOptions { MaxDepth = 64 });
                if (document.RootElement.ValueKind != JsonValueKind.Object) return;
                foreach (var property in document.RootElement.EnumerateObject())
                    if (KeyProblem(property.Name) == null && Set(property.Name, property.Value.GetRawText()) != null) break;
                _dirty = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                // A damaged file starts the plugin with no data rather than not at all.
                DebugLogger.Log($"[Plugins] stored data not read: {e.Message}");
                _values.Clear();
                _bytes = 2;
            }
        }
    }
}
