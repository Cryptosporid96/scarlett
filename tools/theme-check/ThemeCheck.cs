using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Scarlett.Authoring
{
    /// <summary>
    /// What theme-check does, apart from reading its arguments: checks a theme's folder or a <c>.scarlett-theme</c> with
    /// the app's own loader, validator and import checks, says each problem as one line, and packs a theme folder into a
    /// <c>.scarlett-theme</c> that passes an import's checks. Free of the console, so the tests run it as the program does.
    /// </summary>
    internal static class ThemeCheck
    {
        public const string Extension = ".scarlett-theme";

        /// <summary>
        /// Checks a theme's folder. Scarlett's own themes (an official one, or a development one, checked as themselves)
        /// are checked as Scarlett loads them. Any other folder is going to be imported, so it is held to an import's rules
        /// as well (<see cref="ThemeImport.Validate"/>): no reserved ID, an official base, and a warning for a file nothing
        /// names.
        /// </summary>
        public static ThemeLoadResult CheckFolder(string folder, Func<string, IPackageFiles?> findOfficial)
        {
            var files = new FolderPackageFiles(folder);
            var loaded = ThemeLoader.LoadAndValidate(files, findOfficial);
            if (loaded.Theme == null || IsScarlettsOwn(loaded.Theme.Id, findOfficial)) return loaded;
            return ThemeImport.Validate(files, FolderFiles(folder), findOfficial);
        }

        /// <summary>Whether an ID is one of Scarlett's own themes: an official one, or a development one.</summary>
        private static bool IsScarlettsOwn(string id, Func<string, IPackageFiles?> findOfficial) =>
            ThemeLoader.IsDevelopmentId(id) || (ThemeLoader.IsReservedId(id) && findOfficial(id) != null);

        /// <summary>
        /// Checks a <c>.scarlett-theme</c> as Scarlett's import does (<see cref="ThemeImport.Check(Stream, Func{string, IPackageFiles?})"/>):
        /// the archive's own checks first, whose refusal is the one problem, then the theme inside it with an import's rules.
        /// </summary>
        public static ThemeImportResult CheckArchive(Stream archive, Func<string, IPackageFiles?> findOfficial) =>
            ThemeImport.Check(archive, findOfficial);

        /// <summary>Every file in a folder by its path in the package, hidden files and folders (a name starting with a dot) passed over.</summary>
        public static List<string> FolderFiles(string folder)
        {
            string root = Path.GetFullPath(folder);
            var files = new List<string>();
            foreach (var full in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string path = Path.GetRelativePath(root, full).Replace(Path.DirectorySeparatorChar, '/');
                if (!path.Split('/').Any(segment => segment.StartsWith('.'))) files.Add(path);
            }
            files.Sort(StringComparer.Ordinal);
            return files;
        }

        /// <summary>One problem as a line: <c>file: $.path: error|warning: sentence</c>.</summary>
        public static string Line(LayoutProblem problem) =>
            $"{problem.File}: {problem.Path}: {(problem.IsError ? "error" : "warning")}: {problem.Message}";

        /// <summary>The line after the problems: how many there are, or that there are none.</summary>
        public static string Summary(ThemeLoadResult result)
        {
            int errors = result.Problems.Count(p => p.IsError), warnings = result.Problems.Count - errors;
            var manifest = result.Theme?.Packages[0].Manifest;
            string theme = manifest != null ? $"{manifest.Name} ({manifest.Id} {manifest.Version})" : "The theme";
            if (errors == 0 && warnings == 0) return $"{theme}: no problems.";
            return $"{theme}: {Count(errors, "error")}, {Count(warnings, "warning")}.";
        }

        private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

        // ── Packing ──────────────────────────────────────────────────────────

        /// <summary>
        /// What goes into a package, what is left out of the folder (each with why), and the files theme.json names that
        /// no package can hold, which stop it being packed.
        /// </summary>
        public sealed record PackContents(IReadOnlyList<string> Files, IReadOnlyList<(string Path, string Why)> LeftOut, IReadOnlyList<LayoutProblem> Refused);

        /// <summary>
        /// The files a checked theme's package holds: its manifest, its theme.json and every layout and template file
        /// theme.json names (its bases' are theirs), with any text file (a licence, a readme) in the folder. Only file
        /// types the archive reader accepts (<see cref="PackageLimits"/>) under names it accepts go in, so a packed theme is
        /// never refused for what it holds. A picture or font goes in once theme.json can name it; until then nothing would
        /// use it, so it is left out with the other files.
        /// </summary>
        public static PackContents Contents(string folder, LoadedTheme theme)
        {
            var own = theme.Packages[0];
            var named = new SortedSet<string>(StringComparer.Ordinal) { ThemeLoader.ManifestFile };
            if (own.Manifest.Theme != null) named.Add(own.Manifest.Theme);
            foreach (var path in own.Definition.Layouts.Values) named.Add(path);
            foreach (var path in own.Definition.Templates.Values)
                if (path != ThemeDefinition.BuiltIn) named.Add(path);

            var files = new SortedSet<string>(StringComparer.Ordinal);
            var refused = new List<LayoutProblem>();
            foreach (var path in named)
            {
                if (Unpackable(path) is { } why) refused.Add(LayoutProblem.Error(path, "$", why));
                else files.Add(path);
            }
            var leftOut = new List<(string, string)>();
            foreach (var path in FolderFiles(folder))
            {
                if (named.Contains(path)) continue;
                if (Unpackable(path) is { } why) leftOut.Add((path, why));
                else if (PackageLimits.TypeOf(path)!.Kind != PackageFileKind.Text) leftOut.Add((path, "theme.json doesn't name it, so Scarlett would never use it."));
                else files.Add(path);
            }
            return new PackContents(files.ToList(), leftOut, refused);
        }

        /// <summary>Why the archive reader would refuse a file under this path, or null when it takes it.</summary>
        private static string? Unpackable(string path)
        {
            if (PackageLimits.TypeOf(path) == null)
                return $"A theme package can't hold this kind of file. It holds only {PackageLimits.Extensions()} files.";
            return PackageArchive.CheckName(path, folder: false);
        }

        /// <summary>What packing gave: why it couldn't write the archive, or what an import's checks found in it.</summary>
        public sealed record PackResult(string? Failure, ThemeImportResult? Reopened)
        {
            public bool Packed => Failure == null && Reopened is { HasErrors: false };
        }

        /// <summary>
        /// Writes the files to a ZIP at <paramref name="output"/>, in path order with one fixed time on every entry, so the
        /// same files always give the same archive (and the same hash, which names an installed version). It is written
        /// beside the output first, opened again through an import's checks, and moved over the output only when those
        /// find no error; otherwise it is deleted.
        /// </summary>
        public static PackResult Pack(IPackageFiles package, IReadOnlyList<string> files, string output, Func<string, IPackageFiles?> findOfficial)
        {
            ThemeImportResult? reopened = null;
            string? failure = WriteChecked(package, files, output, path => PackageLimits.TypeOf(path)?.MaxBytes ?? LayoutLimits.MaxFileBytes, "theme",
                stream => !(reopened = ThemeImport.Check(stream, findOfficial)).HasErrors);
            return new PackResult(failure, reopened);
        }

        /// <summary>
        /// Writes the files to a ZIP at <paramref name="output"/> as <see cref="Pack"/> says, a theme's or a plugin's:
        /// <paramref name="passes"/> opens the written archive through the kind's import checks. Gives why it couldn't be
        /// written, or null (written, or deleted because it didn't pass).
        /// </summary>
        public static string? WriteChecked(IPackageFiles package, IReadOnlyList<string> files, string output, Func<string, int> limitOf, string noun,
            Func<Stream, bool> passes)
        {
            var contents = new List<(string Path, byte[] Bytes)>();
            foreach (var path in files)
            {
                int limit = limitOf(path);
                var read = package.TryRead(path, limit, out var bytes);
                if (read != PackageRead.Ok) return read == PackageRead.TooLarge
                    ? $"{path} is larger than {limit:N0} bytes, the most a {noun}'s file of its kind may be."
                    : $"{path} couldn't be read.";
                contents.Add((path, bytes));
            }

            string temporary = output + ".partial";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (var (path, bytes) in contents)
                    {
                        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
                        entry.LastWriteTime = PackedTime;
                        using var to = entry.Open();
                        to.Write(bytes);
                    }
                }
                bool passed;
                using (var stream = File.OpenRead(temporary)) passed = passes(stream);
                if (passed) File.Move(temporary, output, overwrite: true);
                else File.Delete(temporary);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                return e.Message;
            }
        }

        /// <summary>The time every packed entry carries.</summary>
        private static readonly DateTimeOffset PackedTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
