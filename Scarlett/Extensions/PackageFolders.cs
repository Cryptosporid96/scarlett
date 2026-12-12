using Scarlett.Layout;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Scarlett.Extensions
{
    /// <summary>
    /// The folder steps the theme store and the plugin store share (docs/theme-packages.md, "Where an imported theme is
    /// kept"; docs/plugins.md, "Install, update, roll back, remove"): unpacking a checked archive into a staging folder
    /// with every file flushed, naming a version's folder after its version and hash, comparing versions, and deleting
    /// what an operation leaves without letting a failure stop it. Each store keeps its own index and lock. No XAML:
    /// linked into the tests.
    /// </summary>
    internal static class PackageFolders
    {
        public const string StagingFolder = "staging";

        // The points an operation passes, for the tests to stop it at.
        internal const string Unpacking = "unpacking", Unpacked = "unpacked", Moved = "moved", IndexWritten = "index-written";

        /// <summary>
        /// Writes every file of the archive into a new staging folder, each read from the archive within its kind's limit
        /// and flushed to the disk, so a folder moved into place later is whole.
        /// </summary>
        public static void Unpack(ZipPackageFiles files, string staging, PackageRules rules, Action<string>? checkpoint)
        {
            Directory.CreateDirectory(staging);
            string inside = staging + Path.DirectorySeparatorChar;
            foreach (var name in files.FileNames)
            {
                var type = rules.TypeOf(name) ?? throw new IOException($"\"{name}\" isn't a file a {rules.Noun} may hold.");
                if (files.TryRead(name, type.MaxBytes, out var bytes) != PackageRead.Ok)
                    throw new IOException($"\"{name}\" couldn't be read from the archive.");
                string path = Path.GetFullPath(Path.Combine(staging, name.Replace('/', Path.DirectorySeparatorChar)));
                // Belt and braces: the archive's names were checked already.
                if (!path.StartsWith(inside, StringComparison.OrdinalIgnoreCase)) throw new IOException($"\"{name}\" leads outside the {rules.Noun}'s folder.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes);
                    file.Flush(flushToDisk: true);
                }
                checkpoint?.Invoke(Unpacking);
            }
        }

        /// <summary>
        /// Writes an index to <c>&lt;path&gt;.tmp</c>, flushes it to the disk, then moves it over <paramref name="path"/>. A
        /// failure at any point leaves the old index as it was; the temporary file is deleted at the next start.
        /// </summary>
        public static void WriteIndex(string path, byte[] bytes, Action<string>? checkpoint)
        {
            string temporary = path + ".tmp";
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            checkpoint?.Invoke(IndexWritten);
            File.Move(temporary, path, overwrite: true);
        }

        /// <summary>The folders in a folder, none when it is missing or can't be read.</summary>
        public static IEnumerable<string> Folders(string path)
        {
            try
            {
                return Directory.Exists(path) ? Directory.GetDirectories(path) : Array.Empty<string>();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>Deletes a folder; one that can't be is logged under <paramref name="tag"/> ("[Themes]") and left.</summary>
        public static void DeleteFolder(string path, string tag)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left for the next start's clean-up, which finds it unnamed by the index.
                DebugLogger.Log($"{tag} couldn't delete a folder: {e.Message}");
            }
        }

        /// <summary>Deletes a file; one that can't be is logged under <paramref name="tag"/> and left.</summary>
        public static void TryDeleteFile(string path, string tag)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"{tag} couldn't delete a file: {e.Message}");
            }
        }

        /// <summary>A staging folder's name: sixteen random hex digits.</summary>
        public static string RandomName() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

        // ── Names ────────────────────────────────────────────────────────────

        private const int MaxVersionLength = 32, HashDigits = 8;

        /// <summary>
        /// A version's folder name: the version as written, kept to letters, digits, dots, hyphens, underscores and plus
        /// signs and at most 32 characters, then a hyphen and the first eight hex digits of its hash. A version that would
        /// make a name Windows can't use becomes "v".
        /// </summary>
        public static string VersionFolder(string version, string hash)
        {
            var kept = new StringBuilder();
            foreach (char c in version)
            {
                if (kept.Length == MaxVersionLength) break;
                if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_' or '+') kept.Append(c);
            }
            string name = kept.ToString().Trim('.') + "-" + hash[..HashDigits];
            return IsVersionFolder(name) ? name : "v-" + hash[..HashDigits];
        }

        /// <summary>Whether a name is one <see cref="VersionFolder"/> makes, so a name read from an index can't lead elsewhere.</summary>
        public static bool IsVersionFolder(string? name)
        {
            if (name == null || name.Length is < HashDigits + 2 or > MaxVersionLength + HashDigits + 1) return false;
            if (name[^(HashDigits + 1)] != '-' || !IsHex(name.AsSpan(name.Length - HashDigits))) return false;
            foreach (char c in name)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_' or '+')) return false;
            return !name.StartsWith('.') && PackageArchive.CheckName(name, folder: true) == null;
        }

        /// <summary>Whether a text is a SHA-256 in lowercase hex.</summary>
        public static bool IsHash([NotNullWhen(true)] string? text) => text is { Length: 64 } && IsHex(text);

        private static bool IsHex(ReadOnlySpan<char> text)
        {
            foreach (char c in text)
                if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            return true;
        }

        /// <summary>
        /// Compares two versions part by part between the dots: numbers as numbers, anything else as text, a missing part
        /// as zero. Enough to say "older" about "1.10.0" and "1.9.2".
        /// </summary>
        public static int CompareVersions(string a, string b)
        {
            var left = a.Split('.');
            var right = b.Split('.');
            for (int i = 0; i < Math.Max(left.Length, right.Length); i++)
            {
                string x = i < left.Length ? left[i] : "0", y = i < right.Length ? right[i] : "0";
                int order = long.TryParse(x, out long m) && long.TryParse(y, out long n)
                    ? m.CompareTo(n)
                    : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
                if (order != 0) return Math.Sign(order);
            }
            return 0;
        }
    }
}
