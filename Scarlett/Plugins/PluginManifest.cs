using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Plugins
{
    /// <summary>
    /// A plugin's <c>manifest.json</c> as read (docs/plugins.md, "The package"): who it is, the script it runs, what it
    /// may do and the sites it may reach. Only a manifest without errors is ever installed or run.
    /// </summary>
    internal sealed record PluginManifest(
        string Id,
        string Name,
        string Version,
        string? Author,
        string? Description,
        string Main,
        IReadOnlyList<string> Permissions,
        IReadOnlyList<string> Network,
        string? Icon)
    {
        public const string FileName = "manifest.json";

        public const int SchemaVersion = 1, ApiVersion = 1;

        public const string Kind = "plugin", DefaultMain = "main.js";

        public const int MaxIdLength = 64, MaxNameLength = 64, MaxVersionLength = 32, MaxAuthorLength = 64, MaxDescriptionLength = 300;

        private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
        {
            "schemaVersion", "kind", "apiVersion", "id", "name", "version", "author", "description", "main", "permissions", "network", "icon",
        };

        public bool Has(string permission) => Permissions.Contains(permission);

        /// <summary>
        /// Reads a manifest's bytes. Every problem goes into <paramref name="problems"/>, by its JSON path; the manifest is
        /// null when any is an error. Whether <c>main</c> and <c>icon</c> are in the package is the package's check.
        /// </summary>
        public static PluginManifest? Parse(byte[] bytes, List<LayoutProblem> problems)
        {
            int errors = problems.Count;
            void Error(string path, string message) => problems.Add(LayoutProblem.Error(FileName, path, message));
            void Newer(string path, string message) => problems.Add(LayoutProblem.NeedsNewer(FileName, path, message));

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            }
            catch (JsonException e)
            {
                Error("$", $"This isn't valid JSON: {e.Message}");
                return null;
            }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    Error("$", "A plugin's manifest is a JSON object.");
                    return null;
                }
                foreach (var property in root.EnumerateObject())
                    if (!Known.Contains(property.Name))
                        problems.Add(LayoutProblem.Warning(FileName, "$." + property.Name, "Scarlett doesn't know this field, so it is left alone."));

                if (Integer(root, "schemaVersion") is not int schema) Error("$.schemaVersion", $"Give the manifest's format: \"schemaVersion\": {SchemaVersion}.");
                else if (schema > SchemaVersion) Newer("$.schemaVersion", "This plugin is written for a newer Scarlett. Update Scarlett to use it.");
                else if (schema != SchemaVersion) Error("$.schemaVersion", $"The manifest's format is {SchemaVersion}.");

                if (Text(root, "kind") != Kind) Error("$.kind", $"A plugin's manifest says \"kind\": \"{Kind}\".");

                if (Integer(root, "apiVersion") is not int api) Error("$.apiVersion", $"Give the version of the scarlett API the plugin is written for: \"apiVersion\": {ApiVersion}.");
                else if (api > ApiVersion) Newer("$.apiVersion", "This plugin is written for a newer Scarlett. Update Scarlett to use it.");
                else if (api < 1) Error("$.apiVersion", $"The scarlett API's first version is 1.");

                string? id = Text(root, "id");
                if (id == null || !ThemeLoader.IsPackageId(id))
                    Error("$.id", "Give the plugin a lowercase reverse-DNS ID, such as \"example.session-timer\".");
                else if (ThemeLoader.IsReservedId(id))
                    Error("$.id", $"IDs starting \"{ThemeLoader.ReservedPrefix}\" belong to Scarlett. Use a name of your own, such as \"example.session-timer\".");
                else if (id.Length > MaxIdLength || PackageArchive.CheckName(id, folder: true, "plugin") != null)
                    Error("$.id", $"This ID can't name a folder on Windows. Keep it under {MaxIdLength} characters, and don't use a device name such as \"con\" or \"nul\" as its first part.");

                string? name = Text(root, "name")?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) Error("$.name", $"Give the plugin a name of 1 to {MaxNameLength} characters.");

                string? version = Text(root, "version")?.Trim();
                if (string.IsNullOrEmpty(version) || version.Length > MaxVersionLength) Error("$.version", $"Give the plugin a version of 1 to {MaxVersionLength} characters, such as \"1.0.0\".");

                string? author = Optional(root, "author", MaxAuthorLength, Error);
                string? description = Optional(root, "description", MaxDescriptionLength, Error);

                string main = DefaultMain;
                if (root.TryGetProperty("main", out var m))
                {
                    if (m.ValueKind != JsonValueKind.String || m.GetString() is not { } path || !path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                        || !PackagePaths.IsSafe(path))
                        Error("$.main", "\"main\" names the plugin's script: a .js file in the package, such as \"main.js\".");
                    else main = path;
                }

                var permissions = new List<string>();
                if (root.TryGetProperty("permissions", out var list))
                {
                    if (list.ValueKind != JsonValueKind.Array) Error("$.permissions", "\"permissions\" is a list of names, such as [\"quickaccess.tab\"].");
                    else
                    {
                        int i = 0;
                        foreach (var item in list.EnumerateArray())
                        {
                            string at = $"$.permissions[{i++}]";
                            var permission = item.ValueKind == JsonValueKind.String ? PluginPermissions.Find(item.GetString()!) : null;
                            if (permission == null) Error(at, $"Scarlett has no permission by this name. It knows {string.Join(", ", OpenNames())}.");
                            else if (!permission.IsOpen) Newer(at, $"\"{permission.Name}\" isn't open to plugins in this Scarlett yet. Update Scarlett to use this plugin.");
                            else if (permissions.Contains(permission.Name)) Error(at, "This permission is listed twice.");
                            else permissions.Add(permission.Name);
                        }
                    }
                }

                var network = new List<string>();
                if (root.TryGetProperty("network", out var sites) && sites.ValueKind != JsonValueKind.Null)
                {
                    if (sites.ValueKind != JsonValueKind.Array) Error("$.network", "\"network\" is a list of the sites the plugin reaches, such as [\"api.example.com\"].");
                    else
                    {
                        int i = 0;
                        foreach (var item in sites.EnumerateArray())
                        {
                            string at = $"$.network[{i++}]";
                            if (item.ValueKind != JsonValueKind.String) { Error(at, "A site is a name in quotes, such as \"api.example.com\"."); continue; }
                            string site = item.GetString()!;
                            if (PluginDomains.Problem(site) is { } why) Error(at, why);
                            else if (network.Contains(site)) Error(at, "This site is listed twice.");
                            else network.Add(site);
                        }
                        if (network.Count > PluginDomains.MaxDomains) Error("$.network", $"A plugin may list at most {PluginDomains.MaxDomains} sites.");
                    }
                }

                string? icon = null;
                if (root.TryGetProperty("icon", out var ic) && ic.ValueKind != JsonValueKind.Null)
                {
                    if (ic.ValueKind != JsonValueKind.String || ic.GetString() is not { } path || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                        || !PackagePaths.IsSafe(path))
                        Error("$.icon", "\"icon\" names a .png in the package, such as \"icon.png\".");
                    else icon = path;
                }

                if (HasErrors(problems, errors)) return null;
                return new PluginManifest(id!, name!, version!, author, description, main, permissions, network, icon);
            }
        }

        private static IEnumerable<string> OpenNames()
        {
            foreach (var permission in PluginPermissions.All)
                if (permission.IsOpen) yield return permission.Name;
        }

        private static bool HasErrors(List<LayoutProblem> problems, int from)
        {
            for (int i = from; i < problems.Count; i++)
                if (problems[i].IsError) return true;
            return false;
        }

        private static string? Optional(JsonElement root, string field, int max, Action<string, string> error)
        {
            if (!root.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            string? text = value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;
            if (text == null || text.Length > max)
            {
                error("$." + field, $"\"{field}\" is text of at most {max} characters.");
                return null;
            }
            return text.Length == 0 ? null : text;
        }

        private static string? Text(JsonElement root, string field) =>
            root.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static int? Integer(JsonElement root, string field) =>
            root.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : null;
    }
}
