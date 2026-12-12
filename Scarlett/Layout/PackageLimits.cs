using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>What a file in a package's archive is, by its extension.</summary>
    internal enum PackageFileKind { Json, Image, Font, Text, Script }

    /// <summary>
    /// One kind of file a <c>.scarlett-theme</c> may hold: its extension, what it is, the largest it may be unpacked, and
    /// how many of its kind a package may have (0 for no count beyond the archive's own).
    /// </summary>
    internal sealed record PackageFileType(string Extension, PackageFileKind Kind, int MaxBytes, int MaxOfKind = 0);

    /// <summary>
    /// The bounds a <c>.scarlett-theme</c> archive is held to while it is read (docs/theme-packages.md, section 1,
    /// "Limits"). Every one is checked against what the archive really holds, never against the sizes it states about
    /// itself alone.
    /// </summary>
    internal static class PackageLimits
    {
        /// <summary>The largest <c>.scarlett-theme</c> file Scarlett reads.</summary>
        public const int MaxArchiveBytes = 32 * 1024 * 1024;

        /// <summary>How many entries (files and folders) an archive may hold.</summary>
        public const int MaxEntries = 512;

        /// <summary>How many folders deep a file may sit.</summary>
        public const int MaxFolderDepth = 8;

        /// <summary>The longest name an entry may have, its folders included.</summary>
        public const int MaxNameLength = 200;

        /// <summary>The most every file of an archive may add up to once unpacked.</summary>
        public const long MaxUnpackedBytes = 64L * 1024 * 1024;

        /// <summary>How many times its packed size an entry may grow to when unpacked.</summary>
        public const int MaxRatio = 100;

        /// <summary>The largest picture's width and height, read from its header in a later step.</summary>
        public const int MaxImagePixels = 4096;

        /// <summary>
        /// The files a theme may hold. Images and fonts wait on the owner's decision 4: taking a kind out of the first
        /// release is removing its lines here.
        /// </summary>
        public static readonly IReadOnlyList<PackageFileType> FileTypes = new[]
        {
            new PackageFileType(".json", PackageFileKind.Json, LayoutLimits.MaxFileBytes),
            new PackageFileType(".png", PackageFileKind.Image, 8 * 1024 * 1024),
            new PackageFileType(".jpg", PackageFileKind.Image, 8 * 1024 * 1024),
            new PackageFileType(".jpeg", PackageFileKind.Image, 8 * 1024 * 1024),
            new PackageFileType(".ttf", PackageFileKind.Font, 4 * 1024 * 1024, MaxOfKind: 4),
            new PackageFileType(".otf", PackageFileKind.Font, 4 * 1024 * 1024, MaxOfKind: 4),
            // A licence or a readme.
            new PackageFileType(".txt", PackageFileKind.Text, LayoutLimits.MaxFileBytes),
            new PackageFileType(".md", PackageFileKind.Text, LayoutLimits.MaxFileBytes),
        };

        /// <summary>The type of a file by its name's extension, or null when a theme may not hold such a file.</summary>
        public static PackageFileType? TypeOf(string path) => PackageRules.Theme.TypeOf(path);

        /// <summary>The extensions a theme may hold, for messages.</summary>
        public static string Extensions() => PackageRules.Theme.Extensions();
    }

    /// <summary>
    /// What one kind of package is held to while its archive is read (<see cref="PackageArchive"/>): what it is called in
    /// messages ("theme", "plugin") and as a file (<c>.scarlett-theme</c>), the files it may hold, and its bounds. A theme
    /// is held to <see cref="PackageLimits"/>; a plugin to its own (Plugins.PluginPackage.Rules).
    /// </summary>
    internal sealed record PackageRules(string Noun, string Label, IReadOnlyList<PackageFileType> FileTypes, int MaxArchiveBytes,
        int MaxEntries, long MaxUnpackedBytes)
    {
        public static readonly PackageRules Theme = new("theme", PackageArchive.ArchiveLabel, PackageLimits.FileTypes, PackageLimits.MaxArchiveBytes,
            PackageLimits.MaxEntries, PackageLimits.MaxUnpackedBytes);

        /// <summary>The type of a file by its name's extension, or null when this kind of package may not hold such a file.</summary>
        public PackageFileType? TypeOf(string path)
        {
            int slash = path.LastIndexOf('/');
            int dot = path.LastIndexOf('.');
            if (dot <= slash + 1) return null;
            var extension = path.AsSpan(dot);
            foreach (var type in FileTypes)
                if (extension.Equals(type.Extension, StringComparison.OrdinalIgnoreCase)) return type;
            return null;
        }

        /// <summary>The extensions this kind of package may hold, for messages.</summary>
        public string Extensions()
        {
            var names = new List<string>();
            foreach (var type in FileTypes) names.Add(type.Extension);
            return string.Join(", ", names);
        }
    }
}
