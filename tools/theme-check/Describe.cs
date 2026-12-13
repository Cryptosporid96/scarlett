using Scarlett.Layout;
using Scarlett.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Scarlett.Authoring
{
    /// <summary>
    /// theme-check describe: a packed theme's or plugin's facts as one JSON object, for a store or a script to read rather
    /// than a person: whether it passes an import's checks (the same answer as <c>theme-check &lt;file&gt;</c> and
    /// <c>theme-check plugin &lt;file&gt;</c>), the SHA-256 and size of the file, what its manifest says, its files and
    /// every problem. Every key is always written, null where it isn't known. Free of the console, so the tests run it as
    /// the program does.
    /// </summary>
    internal static class Describe
    {
        public const int Passed = 0, HasErrors = 1;

        /// <summary>The colours a theme's description gives, by key, each with the color token it is read from.</summary>
        public static readonly IReadOnlyList<(string Key, string Token)> Colors = new[]
        {
            ("background", "background"),
            ("surface", "surface"),
            // The accent family's head: what focus, the selected tab and progress are drawn in once the player picks Theme.
            ("accent", "accent"),
            ("text", "text"),
        };

        /// <summary>A description: the JSON text, and the exit code (<see cref="Passed"/> or <see cref="HasErrors"/>).</summary>
        public sealed record Description(string Json, int ExitCode);

        /// <summary>
        /// Describes the <c>.scarlett-theme</c> or <c>.scarlett-plugin</c> at <paramref name="path"/>, by its extension.
        /// Gives the description, or why there is none: no such file, another kind of file, or one that couldn't be read.
        /// </summary>
        public static (Description? Described, string? Failure) Package(string path, Func<string, IPackageFiles?> findOfficial)
        {
            bool theme = path.EndsWith(ThemeCheck.Extension, StringComparison.OrdinalIgnoreCase);
            bool plugin = path.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase);
            if (!File.Exists(path))
                return (null, Directory.Exists(path)
                    ? $"{path} is a folder. theme-check describes a packed {ThemeCheck.Extension} or {PluginPackage.Extension} file."
                    : $"There is no file at {path}.");
            if (!theme && !plugin) return (null, $"{path} is neither a {ThemeCheck.Extension} nor a {PluginPackage.Extension} file.");
            try
            {
                using var stream = File.OpenRead(path);
                return (theme ? Theme(stream, findOfficial) : Plugin(stream), null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (null, $"{path} couldn't be read: {e.Message}");
            }
        }

        /// <summary>
        /// Describes a packed theme as Scarlett's import checks it (<see cref="ThemeImport.Check(Stream, Func{string, IPackageFiles?})"/>).
        /// The stream is read from where it is to its end, and must be able to seek: it is read twice, once for the hash.
        /// </summary>
        public static Description Theme(Stream archive, Func<string, IPackageFiles?> findOfficial)
        {
            long start = archive.Position;
            var (sha256, size) = HashOf(archive);
            archive.Position = start;
            var import = ThemeImport.Check(archive, findOfficial);
            var load = import.Load;
            var theme = load.Theme;
            bool passes = theme != null && !load.HasErrors;

            return new Description(Write(json =>
            {
                json.WriteString("kind", "theme");
                json.WriteBoolean("passes", passes);
                json.WriteBoolean("needsNewerScarlett", load.NeedsNewerScarlett);
                json.WriteString("sha256", sha256);
                json.WriteNumber("size", size);

                var own = theme?.Packages[0];
                var manifest = own?.Manifest;
                json.WriteString("id", manifest?.Id);
                json.WriteString("name", PackageManifest.DisplayText(manifest?.Name));
                json.WriteString("version", manifest?.Version);
                json.WriteString("author", manifest?.Author);
                json.WriteString("description", manifest?.Description);
                WriteNumber(json, "apiVersion", manifest?.ApiVersion);
                json.WriteString("base", own == null ? null : BaseOf(own));
                WriteList(json, "files", Sorted(import.Files?.FileNames));

                if (theme == null)
                {
                    json.WriteNull("changes");
                    json.WriteNull("colors");
                }
                else
                {
                    var (screens, templates, values) = Changes(theme);
                    json.WriteStartObject("changes");
                    json.WriteNumber("screens", screens);
                    json.WriteNumber("templates", templates);
                    json.WriteNumber("values", values);
                    json.WriteEndObject();

                    theme.Tokens.TryGetValue("colors", out var colors);
                    json.WriteStartObject("colors");
                    foreach (var (key, token) in Colors)
                        json.WriteString(key, colors != null && colors.TryGetValue(token, out var value) && value.IsString ? value.Text : null);
                    json.WriteEndObject();
                }

                WriteProblems(json, load.Problems);
            }), passes ? Passed : HasErrors);
        }

        /// <summary>
        /// Describes a packed plugin as Scarlett's import checks it (<see cref="PluginPackage.Check"/>), with theme-check's
        /// warnings about what its script calls (<see cref="PluginTool.WithApiUse"/>), as <c>theme-check plugin</c> does.
        /// The stream is read as <see cref="Theme"/> reads it.
        /// </summary>
        public static Description Plugin(Stream archive)
        {
            long start = archive.Position;
            var (sha256, size) = HashOf(archive);
            archive.Position = start;
            var check = PluginPackage.Check(archive);
            var files = check.Files;
            if (files != null) check = PluginTool.WithApiUse(check, files);
            var manifest = check.Manifest;
            bool passes = !check.HasErrors;

            return new Description(Write(json =>
            {
                json.WriteString("kind", "plugin");
                json.WriteBoolean("passes", passes);
                json.WriteBoolean("needsNewerScarlett", check.NeedsNewerScarlett);
                json.WriteString("sha256", sha256);
                json.WriteNumber("size", size);
                json.WriteString("payload", check.Hash);
                json.WriteString("id", manifest?.Id);
                json.WriteString("name", manifest?.Name);
                json.WriteString("version", manifest?.Version);
                json.WriteString("author", manifest?.Author);
                json.WriteString("description", manifest?.Description);
                WriteNumber(json, "apiVersion", manifest != null && files != null ? ApiVersionOf(files) : null);
                json.WriteString("main", manifest?.Main);
                json.WriteString("icon", manifest?.Icon);
                if (manifest == null)
                {
                    json.WriteNull("permissions");
                    json.WriteNull("network");
                }
                else
                {
                    WriteList(json, "permissions", manifest.Permissions);
                    WriteList(json, "network", manifest.Network);
                }
                WriteList(json, "files", Sorted(files?.FileNames));
                WriteProblems(json, check.Problems);
            }), passes ? Passed : HasErrors);
        }

        /// <summary>
        /// The base a theme's own package builds on, as the loader resolves it: the one its theme.json names, Scarlett
        /// Default when it names none, and nothing for Scarlett Default itself.
        /// </summary>
        public static string? BaseOf(LoadedPackage own) =>
            own.Definition.Base ?? (own.Manifest.Id == ThemeLoader.DefaultId ? null : ThemeLoader.DefaultId);

        /// <summary>
        /// What a theme's own package changes, as the import page counts it (ThemePage.Changes in the app): how many
        /// screens it lays out, how many templates it draws from its own files and how many token values it sets.
        /// </summary>
        public static (int Screens, int Templates, int Values) Changes(LoadedTheme theme)
        {
            var own = theme.Packages[0].Definition;
            int templates = own.Templates.Values.Count(path => path != ThemeDefinition.BuiltIn);
            int values = own.Tokens.Values.Sum(section => section.Count);
            return (own.Layouts.Count, templates, values);
        }

        /// <summary>The <c>apiVersion</c> a plugin's manifest gives, which <see cref="PluginManifest"/> checks but doesn't keep.</summary>
        private static int? ApiVersionOf(IPackageFiles files)
        {
            if (files.TryRead(PluginManifest.FileName, PluginLimits.FileBytes, out var bytes) != PackageRead.Ok) return null;
            try
            {
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
                return document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("apiVersion", out var value)
                    && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>The SHA-256 of the stream's bytes from where it is, in lowercase hex as the store names a package, and how many there are.</summary>
        private static (string Sha256, long Size) HashOf(Stream stream)
        {
            long start = stream.Position;
            byte[] hash = SHA256.HashData(stream);
            return (Convert.ToHexString(hash).ToLowerInvariant(), stream.Position - start);
        }

        private static IReadOnlyList<string> Sorted(IEnumerable<string>? names) =>
            names == null ? Array.Empty<string>() : names.OrderBy(n => n, StringComparer.Ordinal).ToList();

        private static void WriteNumber(Utf8JsonWriter json, string key, int? value)
        {
            if (value is int n) json.WriteNumber(key, n);
            else json.WriteNull(key);
        }

        private static void WriteList(Utf8JsonWriter json, string key, IEnumerable<string> items)
        {
            json.WriteStartArray(key);
            foreach (var item in items) json.WriteStringValue(item);
            json.WriteEndArray();
        }

        /// <summary>Every problem, in the order theme-check prints them.</summary>
        private static void WriteProblems(Utf8JsonWriter json, IEnumerable<LayoutProblem> problems)
        {
            json.WriteStartArray("problems");
            foreach (var problem in problems)
            {
                json.WriteStartObject();
                json.WriteString("file", problem.File);
                json.WriteString("path", problem.Path);
                json.WriteString("severity", problem.IsError ? "error" : "warning");
                json.WriteString("message", problem.Message);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }

        /// <summary>One indented JSON object, as UTF-8 text without a byte-order mark.</summary>
        private static string Write(Action<Utf8JsonWriter> body)
        {
            using var buffer = new MemoryStream();
            // Only what JSON itself needs is escaped, so a message's quotes and an author's accents read as written.
            using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                json.WriteStartObject();
                body(json);
                json.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }
}
