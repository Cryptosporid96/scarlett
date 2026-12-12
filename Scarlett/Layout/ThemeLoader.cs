using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Scarlett.Layout
{
    /// <summary>
    /// A theme as loaded, or null when it couldn't be, and every problem found on the way. An error costs only what it is
    /// in (docs/layout-renderer.md, section 8): one in a layout file costs that surface (<see cref="LayoutFails"/>), one in
    /// a template file the surfaces that draw it (<see cref="TemplateFails"/>), and a token value that can't be used is
    /// left out, so the value the theme builds on stays; any other error (in a manifest, in theme.json, in the chain of
    /// bases) rejects the whole package (<see cref="Rejected"/>).
    /// </summary>
    internal sealed record ThemeLoadResult(LoadedTheme? Theme, IReadOnlyList<LayoutProblem> Problems)
    {
        public bool HasErrors => Problems.Any(p => p.IsError);

        /// <summary>Whether the package can't be used at all: it didn't load, or it has an error that isn't one surface's, template's or token's.</summary>
        public bool Rejected => Theme == null || Fails(ProblemScope.Package, null);

        /// <summary>Whether the layout file for <paramref name="surface"/> (the package's own or a base's), or theme.json's entry naming it, has an error.</summary>
        public bool LayoutFails(string surface) => Fails(ProblemScope.Layout, surface);

        /// <summary>Whether the template <paramref name="name"/>'s file, or theme.json's entry naming it, has an error.</summary>
        public bool TemplateFails(string name) => Fails(ProblemScope.Template, name);

        private bool Fails(ProblemScope scope, string? name)
        {
            foreach (var problem in Problems)
                if (problem.IsError && ThemeLoader.ScopeOf(problem, Theme, out string? of) == scope && (name == null || of == name)) return true;
            return false;
        }

        /// <summary>
        /// The device the theme's layouts are arranged for, which picks each layout's variant
        /// (<see cref="SurfaceLayout.VariantFor"/>). The shell sets it once, when it loads Scarlett Default at start-up; a
        /// load without it is for a handheld.
        /// </summary>
        public LayoutDevice Device { get; init; }

        /// <summary>Whether the theme is written for a newer Scarlett: shown as such, and never applied.</summary>
        public bool NeedsNewerScarlett => Problems.Any(p => p.NeedsNewerScarlett);
    }

    /// <summary>What a load's error costs: the whole package, one surface's layout, one template, or one token's value.</summary>
    internal enum ProblemScope { Package, Layout, Template, Token }

    /// <summary>
    /// Loads a theme package: its manifest, its theme.json and the layout and template files theme.json names, then its
    /// base, so the theme inherits the layouts, templates and tokens it doesn't define. Every package but Scarlett
    /// Default builds on Scarlett Default unless it names another base. It never throws on a bad package: problems are
    /// returned with the file and JSON path, and a file that can't be read is left out.
    /// </summary>
    internal static class ThemeLoader
    {
        public const string DefaultId = "scarlett.default";
        public const string ManifestFile = "manifest.json";

        /// <summary>IDs under this belong to Scarlett's own themes; an imported package can't use one.</summary>
        public const string ReservedPrefix = "scarlett.";

        /// <summary>IDs under this are development packages: in Debug builds only, never listed or selected.</summary>
        public const string DevelopmentPrefix = "scarlett.dev.";

        /// <summary>The theme API versions this Scarlett reads, for messages.</summary>
        internal static string ApiVersions => LayoutLimits.MinApiVersion == LayoutLimits.ApiVersion
            ? $"theme API version {LayoutLimits.ApiVersion}"
            : $"theme API versions {LayoutLimits.MinApiVersion} to {LayoutLimits.ApiVersion}";

        public static bool IsReservedId(string? id) => id != null && id.StartsWith(ReservedPrefix, StringComparison.Ordinal);

        public static bool IsDevelopmentId(string? id) => id != null && id.StartsWith(DevelopmentPrefix, StringComparison.Ordinal);

        /// <summary>
        /// Loads a package and its bases. <paramref name="findPackage"/> gives a package's files by its ID (the bundled
        /// ones in phase 4), or null when there is no such package. <paramref name="timings"/>, when given, gets the time
        /// spent reading files and parsing them.
        /// </summary>
        public static ThemeLoadResult Load(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null)
        {
            var problems = new List<LayoutProblem>();
            var chain = new List<(LoadedPackage Package, Dictionary<string, LayoutFile> Layouts, Dictionary<string, TemplateFile> Templates)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            IPackageFiles? files = package;
            string label = "";
            while (files != null)
            {
                var loaded = LoadOne(files, label, problems, timings);
                if (loaded == null) break;
                string id = loaded.Value.Package.Manifest.Id!;
                if (!seen.Add(id))
                {
                    problems.Add(LayoutProblem.Error(Name(label, "theme.json"), "$.base", $"The themes' bases go round in a circle back to \"{id}\". Make one of them build on \"{DefaultId}\"."));
                    break;
                }
                chain.Add(loaded.Value);

                string? baseId = loaded.Value.Package.Definition.Base ?? (id == DefaultId ? null : DefaultId);
                if (id == DefaultId && loaded.Value.Package.Definition.Base != null)
                    problems.Add(LayoutProblem.Error(Name(label, "theme.json"), "$.base", "Scarlett Default builds on nothing, so it can't have a \"base\"."));
                if (baseId == null || id == DefaultId) break;
                if (chain.Count >= LayoutLimits.MaxBaseChain)
                {
                    problems.Add(LayoutProblem.Error(Name(label, "theme.json"), "$.base",
                        $"A theme may build on at most {LayoutLimits.MaxBaseChain - 1} others in a row. Build on \"{DefaultId}\" or a theme closer to it."));
                    break;
                }
                files = findPackage(baseId);
                if (files == null)
                {
                    problems.Add(LayoutProblem.Error(Name(label, "theme.json"), "$.base", $"The base theme \"{baseId}\" isn't installed."));
                    break;
                }
                label = baseId + "/";
            }

            if (chain.Count == 0) return new ThemeLoadResult(null, problems);

            // Merge from the last base up, so each theme overrides what its base defines.
            var layouts = new Dictionary<string, LayoutFile>(StringComparer.Ordinal);
            var templates = new Dictionary<string, TemplateFile>(StringComparer.Ordinal);
            var builtIn = new HashSet<string>(StringComparer.Ordinal);
            var tokens = new Dictionary<string, Dictionary<string, LayoutValue>>(StringComparer.Ordinal);
            string listCursor = LayoutCatalog.Glide;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                var (loaded, ownLayouts, ownTemplates) = chain[i];
                if (loaded.Definition.ListCursor is string cursor) listCursor = cursor;
                foreach (var (surface, layout) in ownLayouts) layouts[surface] = layout;
                foreach (var (name, source) in loaded.Definition.Templates)
                {
                    if (source == ThemeDefinition.BuiltIn)
                    {
                        templates.Remove(name);
                        builtIn.Add(name);
                    }
                    else if (ownTemplates.TryGetValue(name, out var template))
                    {
                        templates[name] = template;
                        builtIn.Remove(name);
                    }
                }
                foreach (var (section, values) in loaded.Definition.Tokens)
                {
                    if (!tokens.TryGetValue(section, out var merged)) tokens[section] = merged = new Dictionary<string, LayoutValue>(StringComparer.Ordinal);
                    // A value that can't be used for its token is left out, so the base's stays (it is an error, logged with the load).
                    foreach (var (name, value) in values)
                        if (TokenValues.Fits(section, name, value)) merged[name] = value;
                    TokenValues.FollowBackground(section, values, merged);
                }
            }

            var theme = new LoadedTheme(
                chain.Select(c => c.Package).ToList(),
                layouts,
                templates,
                builtIn,
                tokens.ToDictionary(t => t.Key, t => (IReadOnlyDictionary<string, LayoutValue>)t.Value, StringComparer.Ordinal))
            {
                ListCursor = listCursor,
            };
            return new ThemeLoadResult(theme, problems);
        }

        /// <summary>Loads a package and checks everything it will use.</summary>
        public static ThemeLoadResult LoadAndValidate(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null)
        {
            var result = Load(package, findPackage, timings);
            if (result.Theme == null) return result;
            long start = Stopwatch.GetTimestamp();
            var problems = new List<LayoutProblem>(result.Problems);
            problems.AddRange(LayoutValidator.Validate(result.Theme));
            timings?.AddValidate(start);
            return result with { Problems = problems };
        }

        /// <summary>
        /// What an error of a load costs (<paramref name="name"/> is the surface, template or token it is about): an error
        /// in a layout file, or at theme.json's <c>layouts</c> entry naming it, is that surface's; in a template file, or
        /// at its <c>templates</c> entry, that template's; at a token's value in theme.json, that token's. Anything else (a
        /// manifest, the rest of theme.json, a base that is missing or goes round in a circle, a package that didn't load)
        /// is the package's.
        /// </summary>
        internal static ProblemScope ScopeOf(LayoutProblem problem, LoadedTheme? theme, out string? name)
        {
            name = null;
            if (theme == null) return ProblemScope.Package;
            foreach (var package in theme.Packages)
            {
                var definition = package.Definition;
                if (problem.File == definition.File)
                {
                    if (Under(problem.Path, "$.layouts.", out name)) return ProblemScope.Layout;
                    if (Under(problem.Path, "$.templates.", out name)) return ProblemScope.Template;
                    foreach (var section in LayoutCatalog.TokenSections.Keys)
                        if (Under(problem.Path, "$." + section + ".", out name)) return ProblemScope.Token;
                    return ProblemScope.Package;
                }
                foreach (var (surface, path) in definition.Layouts)
                    if (problem.File == Name(package.Label, path))
                    {
                        name = surface;
                        return ProblemScope.Layout;
                    }
                foreach (var (template, path) in definition.Templates)
                    if (path != ThemeDefinition.BuiltIn && problem.File == Name(package.Label, path))
                    {
                        name = template;
                        return ProblemScope.Template;
                    }
            }
            return ProblemScope.Package;
        }

        /// <summary>Whether <paramref name="path"/> is below <paramref name="prefix"/>, giving the rest as <paramref name="rest"/>.</summary>
        private static bool Under(string path, string prefix, out string? rest)
        {
            rest = path.Length > prefix.Length && path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : null;
            return rest != null;
        }

        /// <summary>One package's manifest, theme.json and the files it names; null when the package can't be used at all.</summary>
        private static (LoadedPackage Package, Dictionary<string, LayoutFile> Layouts, Dictionary<string, TemplateFile> Templates)? LoadOne(
            IPackageFiles files, string label, List<LayoutProblem> problems, LayoutTimings? timings)
        {
            // Reading the files and parsing them are timed apart: the first is the package's storage, the second JSON.
            byte[]? Read(string path, string file, string? namedIn = null, string? namedAt = null)
            {
                long start = Stopwatch.GetTimestamp();
                var bytes = ReadFile(files, path, file, "$", problems, namedIn, namedAt);
                timings?.AddRead(start);
                return bytes;
            }
            T? Parse<T>(Func<T?> parse) where T : class
            {
                long start = Stopwatch.GetTimestamp();
                var parsed = parse();
                timings?.AddParse(start);
                return parsed;
            }

            string manifestFile = Name(label, ManifestFile);
            if (Read(ManifestFile, manifestFile) is not { } manifestBytes) return null;
            var manifest = Parse(() => LayoutParser.ParseManifest(manifestFile, manifestBytes, problems));
            if (manifest == null || !CheckManifest(manifest, problems)) return null;

            string definitionFile = Name(label, manifest.Theme!);
            if (Read(manifest.Theme!, definitionFile, manifestFile, "$.theme") is not { } definitionBytes) return null;
            var definition = Parse(() => LayoutParser.ParseTheme(definitionFile, definitionBytes, problems));
            if (definition == null) return null;
            // A theme.json for a newer Scarlett may name files in formats this one can't read, so none is read.
            if (definition.ApiVersion > LayoutLimits.ApiVersion)
            {
                problems.Add(LayoutProblem.NeedsNewer(definitionFile, "$.apiVersion",
                    $"This theme needs a newer Scarlett: it is written for theme API version {definition.ApiVersion}, and this Scarlett reads up to {LayoutLimits.ApiVersion}."));
                return null;
            }

            var layouts = new Dictionary<string, LayoutFile>(StringComparer.Ordinal);
            foreach (var (surface, path) in definition.Layouts)
            {
                string file = Name(label, path);
                if (Read(path, file, definitionFile, "$.layouts." + surface) is not { } bytes) continue;
                if (Parse(() => LayoutParser.ParseLayout(file, bytes, problems)) is not { } layout) continue;
                if (layout.Surface != surface)
                {
                    problems.Add(LayoutProblem.Error(file, "$.surface",
                        $"theme.json names this file as the layout for \"{surface}\", but it lays out \"{layout.Surface}\". Make the two agree."));
                    continue;
                }
                layouts[surface] = layout;
            }

            var templates = new Dictionary<string, TemplateFile>(StringComparer.Ordinal);
            foreach (var (name, path) in definition.Templates)
            {
                if (path == ThemeDefinition.BuiltIn) continue;
                string file = Name(label, path);
                if (Read(path, file, definitionFile, "$.templates." + name) is not { } bytes) continue;
                if (Parse(() => LayoutParser.ParseTemplate(file, bytes, problems)) is not { } template) continue;
                if (template.Name != name)
                {
                    problems.Add(LayoutProblem.Error(file, "$.name",
                        $"theme.json names this file as the template \"{name}\", but it calls itself \"{template.Name}\". Make the two agree."));
                    continue;
                }
                templates[name] = template;
            }

            return (new LoadedPackage(manifest, definition, label), layouts, templates);
        }

        /// <summary>Checks the manifest is a theme's this Scarlett can read; false when the package can't be used.</summary>
        private static bool CheckManifest(PackageManifest manifest, List<LayoutProblem> problems)
        {
            string file = manifest.File;
            bool usable = true;
            void Fail(string path, string message)
            {
                problems.Add(LayoutProblem.Error(file, path, message));
                usable = false;
            }

            void Newer(string path, string message)
            {
                problems.Add(LayoutProblem.NeedsNewer(file, path, message));
                usable = false;
            }

            if (manifest.SchemaVersion > LayoutLimits.SchemaVersion)
                Newer("$.schemaVersion", $"This theme needs a newer Scarlett: its manifest is format {manifest.SchemaVersion}, and this Scarlett reads format {LayoutLimits.SchemaVersion}.");
            else if (manifest.SchemaVersion != LayoutLimits.SchemaVersion)
                Fail("$.schemaVersion", $"This Scarlett reads manifests with \"schemaVersion\": {LayoutLimits.SchemaVersion}.");
            if (manifest.Kind != PackageManifest.ThemeKind)
                Fail("$.kind", $"This package isn't a theme. A theme's manifest has \"kind\": \"{PackageManifest.ThemeKind}\".");
            if (manifest.ApiVersion > LayoutLimits.ApiVersion)
                Newer("$.apiVersion", $"This theme needs a newer Scarlett: it is written for theme API version {manifest.ApiVersion}, and this Scarlett reads up to {LayoutLimits.ApiVersion}.");
            else if (manifest.ApiVersion is not int api || api < LayoutLimits.MinApiVersion)
                Fail("$.apiVersion", $"This Scarlett reads themes written for {ApiVersions}.");
            if (!IsPackageId(manifest.Id))
                Fail("$.id", "The \"id\" must be a lowercase reverse-DNS name, such as \"example.midnight\".");
            if (string.IsNullOrWhiteSpace(manifest.Name))
                Fail("$.name", "The theme needs a \"name\" to show in Settings.");
            if (string.IsNullOrWhiteSpace(manifest.Version))
                Fail("$.version", "The theme needs a \"version\", such as \"1.0.0\".");
            if (manifest.Theme == null)
                Fail("$.theme", "The manifest doesn't name its theme definition. Add \"theme\": \"theme.json\".");
            return usable;
        }

        /// <summary>
        /// Reads a file the package names, reporting a path that leaves the package at the place that names it and any
        /// other failure at the file itself.
        /// </summary>
        private static byte[]? ReadFile(IPackageFiles files, string path, string file, string filePath, List<LayoutProblem> problems,
            string? namedIn = null, string? namedAt = null)
        {
            if (!PackagePaths.IsSafe(path))
            {
                problems.Add(LayoutProblem.Error(namedIn ?? file, namedAt ?? filePath,
                    $"\"{path}\" isn't a path inside the package. Use a relative path with forward slashes and no \"..\", such as \"layouts/home.json\"."));
                return null;
            }
            var read = files.TryRead(path, LayoutLimits.MaxFileBytes, out var bytes);
            string? message = read switch
            {
                PackageRead.Ok => null,
                PackageRead.Missing => $"The package has no file \"{path}\".",
                PackageRead.TooLarge => $"\"{path}\" is larger than {LayoutLimits.MaxFileBytes:N0} bytes, the most a theme's file may be.",
                PackageRead.Refused => $"\"{path}\" can't be read from the package: it leads outside it or is a link.",
                _ => $"\"{path}\" couldn't be read.",
            };
            if (message == null) return bytes;
            problems.Add(LayoutProblem.Error(namedIn ?? file, namedAt ?? filePath, message));
            return null;
        }

        /// <summary>
        /// Whether an ID is a lowercase reverse-DNS name: at least two parts joined by dots, each part lowercase letters
        /// and digits in groups joined by single hyphens ("example.midnight", "scarlett.dev.list-home"). Checked by hand
        /// so loading a theme compiles no regular expression.
        /// </summary>
        internal static bool IsPackageId(string? id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            int parts = 1;
            char previous = '.';
            foreach (char c in id)
            {
                bool word = c is >= 'a' and <= 'z' or >= '0' and <= '9';
                if (c == '.') parts++;
                // A dot or hyphen only between letters or digits.
                if (!word && (c is not ('.' or '-') || previous is '.' or '-')) return false;
                previous = c;
            }
            return parts >= 2 && previous is not ('.' or '-');
        }

        /// <summary>How a package file is named in problems: as written for the theme itself, under its ID for a base.</summary>
        private static string Name(string label, string path) => label + path;
    }
}
