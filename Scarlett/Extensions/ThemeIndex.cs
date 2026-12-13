using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Scarlett.Extensions
{
    /// <summary>One installed version of a theme: its folder under the theme's, its version, the archive's SHA-256 and when it came in.</summary>
    internal sealed record InstalledVersion(string Folder, string Version, string Hash, DateTimeOffset Imported);

    /// <summary>An imported theme: its ID and name, the version in use and the one before it, if kept.</summary>
    internal sealed record InstalledTheme(string Id, string Name, InstalledVersion Current, InstalledVersion? Previous);

    /// <summary>How reading the index went.</summary>
    internal enum IndexState { Missing, Read, Corrupt }

    /// <summary>
    /// <c>index.json</c>, the store's one commit point (docs/theme-packages.md, "Where an imported theme is kept"): each
    /// imported theme with its current and previous folders, the selected theme, the selection before it, a pending
    /// selection while the Keep theme prompt is up, and the imported theme whose current version is on trial (an update
    /// of the theme in use, not kept yet: the version before it is made current again unless the player keeps it). A folder is named here only once it is whole, and stops being named
    /// before it is deleted. The file is written to a temporary file and moved over the old one, so it is always either
    /// the old index or the new one. Read and written by hand with System.Text.Json's reader and writer.
    /// </summary>
    internal sealed record ThemeIndex(IReadOnlyDictionary<string, InstalledTheme> Themes, string? Selected, string? Previous, string? Pending, string? Trial = null)
    {
        public const string FileName = "index.json";
        public const int Format = 1;

        /// <summary>The largest index read; far more than any number of themes needs.</summary>
        private const int MaxBytes = 1024 * 1024;

        public static readonly ThemeIndex Empty = new(new Dictionary<string, InstalledTheme>(StringComparer.Ordinal), null, null, null);

        /// <summary>
        /// Reads the index. A missing file is the empty index; so is a damaged one (Scarlett Default), reported as
        /// <see cref="IndexState.Corrupt"/>. Entries that don't make sense (an ID that isn't a package ID or is reserved, a
        /// folder name that isn't one the store makes) are left out, so nothing from the file can lead outside the store.
        /// </summary>
        public static ThemeIndex Read(string path, out IndexState state)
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

        /// <summary>
        /// The index in a file's bytes, or null when they aren't one. A trial that names no installed theme, or one with no
        /// previous version to go back to, is left out.
        /// </summary>
        internal static ThemeIndex? Parse(byte[] bytes)
        {
            try
            {
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number
                    || !format.TryGetInt32(out int version) || version != Format) return null;

                var themes = new Dictionary<string, InstalledTheme>(StringComparer.Ordinal);
                if (root.TryGetProperty("themes", out var list) && list.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in list.EnumerateObject())
                    {
                        string id = entry.Name;
                        if (!ThemeLoader.IsPackageId(id) || ThemeLoader.IsReservedId(id) || entry.Value.ValueKind != JsonValueKind.Object) continue;
                        var current = ReadVersion(entry.Value, "current");
                        if (current == null) continue;
                        var previous = ReadVersion(entry.Value, "previous");
                        if (previous != null && previous.Folder == current.Folder) previous = null;
                        string name = Text(entry.Value, "name") ?? id;
                        themes[id] = new InstalledTheme(id, name, current, previous);
                    }
                }
                string? trial = Text(root, "trial");
                if (trial != null && (!themes.TryGetValue(trial, out var onTrial) || onTrial.Previous == null)) trial = null;
                return new ThemeIndex(themes, Text(root, "selected"), Text(root, "previous"), Text(root, "pending"), trial);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static InstalledVersion? ReadVersion(JsonElement theme, string property)
        {
            if (!theme.TryGetProperty(property, out var e) || e.ValueKind != JsonValueKind.Object) return null;
            string? folder = Text(e, "folder"), version = Text(e, "version"), hash = Text(e, "hash"), imported = Text(e, "imported");
            if (folder == null || version == null || !PackageFolders.IsHash(hash) || !PackageFolders.IsVersionFolder(folder)) return null;
            var when = DateTimeOffset.TryParse(imported, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTimeOffset.MinValue;
            return new InstalledVersion(folder, version, hash, when);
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
                WriteText(writer, "selected", Selected);
                WriteText(writer, "previous", Previous);
                WriteText(writer, "pending", Pending);
                WriteText(writer, "trial", Trial);
                writer.WriteStartObject("themes");
                foreach (var theme in Themes.Values)
                {
                    writer.WriteStartObject(theme.Id);
                    writer.WriteString("name", theme.Name);
                    WriteVersion(writer, "current", theme.Current);
                    if (theme.Previous != null) WriteVersion(writer, "previous", theme.Previous);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            return output.ToArray();
        }

        private static void WriteText(Utf8JsonWriter writer, string name, string? value)
        {
            if (value == null) writer.WriteNull(name);
            else writer.WriteString(name, value);
        }

        private static void WriteVersion(Utf8JsonWriter writer, string name, InstalledVersion version)
        {
            writer.WriteStartObject(name);
            writer.WriteString("folder", version.Folder);
            writer.WriteString("version", version.Version);
            writer.WriteString("hash", version.Hash);
            writer.WriteString("imported", version.Imported.ToString("o", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        /// <summary>
        /// Writes the index to <c>index.json.tmp</c>, flushes it to the disk, then moves it over <c>index.json</c>. A
        /// failure at any point leaves the old index as it was; the temporary file is deleted at the next start.
        /// </summary>
        public void Write(string path, Action<string>? checkpoint = null) => PackageFolders.WriteIndex(path, ToBytes(), checkpoint);

        public ThemeIndex With(InstalledTheme theme)
        {
            var themes = new Dictionary<string, InstalledTheme>(Themes, StringComparer.Ordinal) { [theme.Id] = theme };
            return this with { Themes = themes };
        }

        public ThemeIndex Without(string id)
        {
            var themes = new Dictionary<string, InstalledTheme>(Themes, StringComparer.Ordinal);
            themes.Remove(id);
            return this with { Themes = themes };
        }
    }
}
