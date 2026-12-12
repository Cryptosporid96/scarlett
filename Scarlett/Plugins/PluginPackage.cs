using Jint;
using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Scarlett.Plugins
{
    /// <summary>
    /// What checking a <c>.scarlett-plugin</c> or a plugin's folder found: the manifest when it has no errors, every
    /// problem, the payload's hash (<see cref="PluginPackage.PayloadHash"/>), and for an archive its files, for the store
    /// to unpack.
    /// </summary>
    internal sealed record PluginCheck(PluginManifest? Manifest, IReadOnlyList<LayoutProblem> Problems, string? Hash, ZipPackageFiles? Files)
    {
        public bool HasErrors => Manifest == null || Hash == null || Problems.Any(p => p.IsError);

        public bool NeedsNewerScarlett => Problems.Any(p => p.NeedsNewerScarlett);
    }

    /// <summary>
    /// The checks a plugin passes before a byte of it reaches the disk, and again on its unpacked folder and every time it
    /// is loaded (docs/plugins.md, "The package"): the archive's own (<see cref="PackageArchive"/> with
    /// <see cref="Rules"/>), the manifest, the script named by <c>main</c> (there, UTF-8, and JavaScript that parses), the
    /// icon, and a warning for a file nothing uses. No XAML: linked into the tests and theme-check.
    /// </summary>
    internal static class PluginPackage
    {
        public const string Extension = ".scarlett-plugin";

        /// <summary>What a plugin's archive may hold and how large it may be.</summary>
        public static readonly PackageRules Rules = new("plugin", Extension, new[]
        {
            new PackageFileType(".js", PackageFileKind.Script, PluginLimits.ScriptBytes),
            new PackageFileType(".json", PackageFileKind.Json, PluginLimits.FileBytes),
            new PackageFileType(".png", PackageFileKind.Image, PluginLimits.FileBytes),
            new PackageFileType(".txt", PackageFileKind.Text, PluginLimits.FileBytes),
            new PackageFileType(".md", PackageFileKind.Text, PluginLimits.FileBytes),
        }, MaxArchiveBytes: 4 * 1024 * 1024, MaxEntries: 64, MaxUnpackedBytes: 8L * 1024 * 1024);

        private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        /// <summary>Checks an archive. Reads nothing to disk.</summary>
        public static PluginCheck Check(Stream archive)
        {
            var opened = PackageArchive.Open(archive, Rules);
            if (opened.Files == null) return new PluginCheck(null, new[] { opened.Problem! }, null, null);
            var check = Validate(opened.Files, opened.Files.FileNames);
            return check with { Files = opened.Files };
        }

        /// <summary>
        /// Checks a plugin from any source (the archive, its unpacked folder, an author's folder), given the names of every
        /// file it holds.
        /// </summary>
        public static PluginCheck Validate(IPackageFiles files, IReadOnlyCollection<string> fileNames)
        {
            var problems = new List<LayoutProblem>();
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in fileNames)
            {
                // An archive has been held to these already; an author's folder hasn't.
                if (Rules.TypeOf(name) == null)
                    problems.Add(LayoutProblem.Error(name, "$", $"A plugin can't hold this kind of file. It may hold {Rules.Extensions()} files."));
                else if (PackageArchive.CheckName(name, folder: false, Rules.Noun) is { } why) problems.Add(LayoutProblem.Error(name, "$", why));
                else if (!names.TryAdd(PackageArchive.Key(name), name))
                    problems.Add(LayoutProblem.Error(name, "$", "Another file has the same name once letter case is set aside. Windows would mix them up."));
            }
            if (!names.ContainsKey(PackageArchive.Key(PluginManifest.FileName)))
            {
                problems.Add(LayoutProblem.Error(PluginManifest.FileName, "$", "A plugin has a manifest.json at its root."));
                return new PluginCheck(null, problems, null, null);
            }
            var read = files.TryRead(PluginManifest.FileName, PluginLimits.FileBytes, out var manifestBytes);
            if (read != PackageRead.Ok)
            {
                problems.Add(LayoutProblem.Error(PluginManifest.FileName, "$", "The manifest couldn't be read."));
                return new PluginCheck(null, problems, null, null);
            }
            var manifest = PluginManifest.Parse(manifestBytes, problems);
            if (manifest != null)
            {
                CheckScript(files, names, manifest.Main, problems);
                if (manifest.Icon is { } icon && !names.ContainsKey(PackageArchive.Key(icon)))
                    problems.Add(LayoutProblem.Error(PluginManifest.FileName, "$.icon", $"There is no {icon} in the plugin."));
                foreach (var name in fileNames)
                {
                    if (Rules.TypeOf(name)?.Kind != PackageFileKind.Script || PackageArchive.Key(name) == PackageArchive.Key(manifest.Main)) continue;
                    problems.Add(LayoutProblem.Warning(name, "$", $"Only {manifest.Main} runs: a plugin has one script. Put this file's code in it, or leave it out."));
                }
            }
            string? hash = problems.Any(p => p.IsError) ? null : PayloadHash(files, fileNames);
            return new PluginCheck(problems.Any(p => p.IsError) ? null : manifest, problems, hash, null);
        }

        private static void CheckScript(IPackageFiles files, Dictionary<string, string> names, string main, List<LayoutProblem> problems)
        {
            if (!names.ContainsKey(PackageArchive.Key(main)))
            {
                problems.Add(LayoutProblem.Error(PluginManifest.FileName, "$.main", $"There is no {main} in the plugin."));
                return;
            }
            if (ReadScript(files, main) is not { } code)
            {
                problems.Add(LayoutProblem.Error(main, "$", $"The script couldn't be read as UTF-8 text of at most {PluginLimits.ScriptBytes / 1024} KiB."));
                return;
            }
            try
            {
                Engine.PrepareScript(code, main, strict: true);
            }
            catch (Exception e)
            {
                problems.Add(LayoutProblem.Error(main, "$", "The script doesn't parse as JavaScript: " + e.Message));
            }
        }

        /// <summary>The script's text, read strictly as UTF-8 (a byte-order mark is dropped), or null when it can't be.</summary>
        public static string? ReadScript(IPackageFiles files, string main)
        {
            if (files.TryRead(main, PluginLimits.ScriptBytes, out var bytes) != PackageRead.Ok) return null;
            try
            {
                var text = bytes.AsSpan();
                if (text.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) text = text[3..];
                return Strict.GetString(text);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        /// <summary>
        /// The plugin's hash: a SHA-256, in lowercase hex, over each file's name (as Windows compares names) and bytes, in
        /// name order. Over the files rather than the ZIP, so the same files packed again are the same plugin, and the
        /// files on disk can be checked against it each time the plugin loads. Null when a file can't be read.
        /// </summary>
        public static string? PayloadHash(IPackageFiles files, IEnumerable<string> fileNames)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> length = stackalloc byte[8];
            foreach (var name in fileNames.OrderBy(PackageArchive.Key, StringComparer.Ordinal))
            {
                int limit = Rules.TypeOf(name)?.MaxBytes ?? 0;
                if (limit == 0 || files.TryRead(name, limit, out var bytes) != PackageRead.Ok) return null;
                sha.AppendData(Encoding.UTF8.GetBytes(PackageArchive.Key(name)));
                sha.AppendData(new byte[] { 0 });
                BitConverter.TryWriteBytes(length, (long)bytes.Length);
                sha.AppendData(length);
                sha.AppendData(bytes);
            }
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }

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
    }
}
