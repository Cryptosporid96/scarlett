using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Scarlett.Layout
{
    /// <summary>An archive that passed the checks on its central directory, or the first reason it didn't.</summary>
    internal sealed record ArchiveOpenResult(ZipPackageFiles? Files, LayoutProblem? Problem);

    /// <summary>
    /// Reads a <c>.scarlett-theme</c> or <c>.scarlett-plugin</c> (a ZIP) as hostile input (docs/theme-packages.md,
    /// section 1, "Checks before anything is unpacked"), held to its kind's <see cref="PackageRules"/> (a theme's when
    /// none are given). The whole file is held in memory, at most the kind's largest archive, and
    /// its central directory is read by hand so every field can be checked: names, links, encryption, the packing method,
    /// sizes and where each entry's data lies. The whole file is refused on the first problem. Nothing is unpacked and
    /// nothing is written to disk here; <see cref="ZipPackageFiles"/> inflates one entry at a time when it is asked for.
    /// </summary>
    internal static class PackageArchive
    {
        /// <summary>How the archive itself is named in a problem that isn't about one entry.</summary>
        public const string ArchiveLabel = ".scarlett-theme";

        private const uint EndSignature = 0x06054b50, CentralSignature = 0x02014b50, LocalSignature = 0x04034b50, Zip64LocatorSignature = 0x07064b50;
        private const int EndSize = 22, CentralSize = 46, LocalSize = 30;
        // Traditional encryption, strong encryption and an encrypted central directory.
        private const ushort EncryptedFlags = 0x0001 | 0x0040 | 0x2000;
        private const ushort Utf8Flag = 0x0800;
        private const ushort Stored = 0, Deflated = 8;

        /// <summary>Reads an archive from a stream, never more than the limit, whatever the stream says its length is.</summary>
        public static ArchiveOpenResult Open(Stream stream, PackageRules? kind = null)
        {
            var rules = kind ?? PackageRules.Theme;
            byte[] data;
            int length;
            try
            {
                if (stream.CanSeek)
                {
                    long remaining = stream.Length - stream.Position;
                    if (remaining > rules.MaxArchiveBytes) return TooLarge(rules);
                    data = new byte[remaining];
                    length = ReadUpTo(stream, data);
                    // A stream that grows while it is read is read no further than the limit.
                    if (length == data.Length && stream.ReadByte() >= 0) return TooLarge(rules);
                }
                else
                {
                    using var memory = new MemoryStream();
                    var chunk = new byte[81920];
                    int read;
                    while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        if (memory.Length + read > rules.MaxArchiveBytes) return TooLarge(rules);
                        memory.Write(chunk, 0, read);
                    }
                    data = memory.GetBuffer();
                    length = (int)memory.Length;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ObjectDisposedException)
            {
                return new ArchiveOpenResult(null, LayoutProblem.Error(rules.Label, "$", $"The {rules.Noun} file couldn't be read."));
            }
            return Open(data, length, rules);
        }

        /// <summary>Reads an archive held in memory: the first <paramref name="length"/> bytes of <paramref name="data"/>.</summary>
        public static ArchiveOpenResult Open(byte[] data, int length, PackageRules? kind = null)
        {
            var rules = kind ?? PackageRules.Theme;
            if (length > rules.MaxArchiveBytes) return TooLarge(rules);
            try
            {
                return new ArchiveOpenResult(Read(data, length, rules), null);
            }
            catch (Refusal refusal)
            {
                return new ArchiveOpenResult(null, LayoutProblem.Error(refusal.Entry ?? rules.Label, "$", refusal.Message));
            }
        }

        public static ArchiveOpenResult Open(byte[] data, PackageRules? kind = null) => Open(data, data.Length, kind);

        private static ArchiveOpenResult TooLarge(PackageRules rules) => new(null, LayoutProblem.Error(rules.Label, "$",
            $"The {rules.Noun} file is larger than {rules.MaxArchiveBytes / (1024 * 1024)} MiB, the most a {rules.Noun} may be."));

        private static int ReadUpTo(Stream stream, byte[] into)
        {
            int total = 0, read;
            while (total < into.Length && (read = stream.Read(into, total, into.Length - total)) > 0) total += read;
            return total;
        }

        /// <summary>Why an archive is refused, and the entry it is about (null for the archive as a whole).</summary>
        private sealed class Refusal : Exception
        {
            public string? Entry { get; }

            public Refusal(string? entry, string message) : base(message) => Entry = entry;
        }

        private static ZipPackageFiles Read(byte[] data, int length, PackageRules rules)
        {
            string noun = rules.Noun;
            Refusal Damaged() => new(null, $"The {noun} file isn't a ZIP archive, or it is damaged.");
            Refusal Plain(string? entry, string what) => new(entry, $"{what} Pack the {noun} as a plain ZIP.");
            ushort U16(long p) => p >= 0 && p + 2 <= length ? (ushort)(data[p] | data[p + 1] << 8) : throw Damaged();
            uint U32(long p) => p >= 0 && p + 4 <= length ? (uint)(data[p] | data[p + 1] << 8 | data[p + 2] << 16 | data[p + 3] << 24) : throw Damaged();

            // The end record sits last, after a comment of at most 65,535 bytes that must reach the end of the file exactly.
            long end = -1;
            for (long at = length - EndSize; at >= 0 && at >= length - EndSize - 0xFFFF; at--)
            {
                if (U32(at) == EndSignature && U16(at + 20) == length - at - EndSize)
                {
                    end = at;
                    break;
                }
            }
            if (end < 0) throw Damaged();
            if (end >= 20 && U32(end - 20) == Zip64LocatorSignature)
                throw new Refusal(null, $"The {noun} file is a ZIP64 archive, which a {noun} never needs. Pack it as a plain ZIP.");
            if (U16(end + 4) != 0 || U16(end + 6) != 0 || U16(end + 8) != U16(end + 10))
                throw new Refusal(null, $"The {noun} file is split across several files. Pack it as one ZIP.");
            int count = U16(end + 10);
            uint directorySize = U32(end + 12), directoryStart = U32(end + 16);
            if (count == 0xFFFF || directorySize == 0xFFFFFFFF || directoryStart == 0xFFFFFFFF)
                throw new Refusal(null, $"The {noun} file is a ZIP64 archive, which a {noun} never needs. Pack it as a plain ZIP.");
            if (count > rules.MaxEntries)
                throw new Refusal(null, $"The {noun} file holds {count} entries; a {noun} may hold at most {rules.MaxEntries}.");
            // The central directory ends where the end record starts: nothing hidden between them.
            if ((long)directoryStart + directorySize != end) throw Damaged();

            var entries = new Dictionary<string, ZipEntry>(StringComparer.Ordinal);
            var names = new List<string>();
            var folders = new Dictionary<string, string>(StringComparer.Ordinal);
            var ranges = new List<(long Start, long End, string Name)>();
            var ofKind = new Dictionary<PackageFileKind, int>();
            long total = 0;
            long cursor = directoryStart;
            for (int i = 0; i < count; i++)
            {
                if (U32(cursor) != CentralSignature) throw Damaged();
                ushort madeBy = U16(cursor + 4), flags = U16(cursor + 8), method = U16(cursor + 10);
                uint crc = U32(cursor + 16), packed = U32(cursor + 20), size = U32(cursor + 24);
                ushort nameLength = U16(cursor + 28), extraLength = U16(cursor + 30), commentLength = U16(cursor + 32), disk = U16(cursor + 34);
                uint attributes = U32(cursor + 38), offset = U32(cursor + 42);
                long nameStart = cursor + CentralSize;
                if (nameStart + nameLength > end) throw Damaged();
                string name = DecodeName(data, nameStart, nameLength, (flags & Utf8Flag) != 0);
                cursor = nameStart + nameLength + extraLength + commentLength;
                if (cursor > end) throw Damaged();

                bool folder = name.EndsWith('/');
                string path = folder ? name[..^1] : name;
                if (CheckName(path, folder, noun) is { } nameProblem) throw new Refusal(name, nameProblem);
                if ((flags & EncryptedFlags) != 0) throw new Refusal(name, $"This entry is encrypted. A {noun}'s files are never encrypted.");
                if (method != Stored && method != Deflated)
                    throw Plain(name, "This entry is packed with a method other than stored or deflate.");
                if (packed == 0xFFFFFFFF || size == 0xFFFFFFFF || offset == 0xFFFFFFFF)
                    throw new Refusal(name, $"This entry is in the ZIP64 format, which a {noun} never needs. Pack it as a plain ZIP.");
                if (disk != 0) throw new Refusal(name, $"The {noun} file is split across several files. Pack it as one ZIP.");
                if (IsLink(madeBy, attributes))
                    throw new Refusal(name, $"This entry is a link. A {noun} holds only files and folders.");
                if (method == Stored && packed != size) throw Damaged();

                // Where the entry's data is, from its local header, which must agree with the central directory.
                if (offset + (long)LocalSize > directoryStart || U32(offset) != LocalSignature) throw Damaged();
                ushort localFlags = U16(offset + 6), localMethod = U16(offset + 8), localNameLength = U16(offset + 26), localExtra = U16(offset + 28);
                if ((localFlags & EncryptedFlags) != 0) throw new Refusal(name, $"This entry is encrypted. A {noun}'s files are never encrypted.");
                long dataStart = offset + LocalSize + localNameLength + localExtra;
                if (dataStart + packed > directoryStart) throw Damaged();
                if (localMethod != method || localNameLength != nameLength
                    || !data.AsSpan((int)(offset + LocalSize), localNameLength).SequenceEqual(data.AsSpan((int)nameStart, nameLength)))
                    throw Damaged();
                ranges.Add((offset, dataStart + packed, name));

                string key = Key(path);
                if (folder)
                {
                    if (size != 0) throw Plain(name, "This folder entry holds data.");
                    if (entries.ContainsKey(key) || !folders.TryAdd(key, name)) throw Duplicate(name);
                    continue;
                }

                if ((attributes & 0x10) != 0 && (madeBy >> 8) == 0)
                    throw Plain(name, "This entry is marked as a folder but named as a file.");
                var type = rules.TypeOf(path)
                    ?? throw new Refusal(name, $"A {noun} can't hold this kind of file. It may hold {rules.Extensions()} files.");
                if (size > type.MaxBytes)
                    throw new Refusal(name, $"This file is larger than {type.MaxBytes:N0} bytes, the most a {noun}'s {Describe(type.Kind)} may be.");
                if (type.MaxOfKind > 0)
                {
                    int kindCount = ofKind.TryGetValue(type.Kind, out var n) ? n + 1 : 1;
                    if (kindCount > type.MaxOfKind)
                        throw new Refusal(name, $"A {noun} may hold at most {type.MaxOfKind} {Describe(type.Kind)}s.");
                    ofKind[type.Kind] = kindCount;
                }
                if (size > (long)PackageLimits.MaxRatio * Math.Max(packed, 1u))
                    throw new Refusal(name, $"This file unpacks to more than {PackageLimits.MaxRatio} times its packed size, which no {noun} file needs.");
                total += size;
                if (total > rules.MaxUnpackedBytes)
                    throw new Refusal(null, $"The {noun}'s files add up to more than {rules.MaxUnpackedBytes / (1024 * 1024)} MiB unpacked, the most a {noun} may be.");
                if (entries.ContainsKey(key) || folders.ContainsKey(key)) throw Duplicate(name);
                entries[key] = new ZipEntry(name, method, crc, packed, size, dataStart, type);
                names.Add(name);
            }
            if (cursor != end) throw Damaged();

            // A file whose name is also a folder another entry sits in can't both be unpacked.
            foreach (var entry in entries.Values)
            {
                string path = entry.Name;
                for (int slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
                    if (entries.ContainsKey(Key(path[..slash])))
                        throw new Refusal(path[..slash], $"This name is both a file and a folder in the {noun} file.");
            }

            // No two entries share bytes: each entry's data is its own.
            ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
            for (int i = 1; i < ranges.Count; i++)
                if (ranges[i].Start < ranges[i - 1].End) throw new Refusal(ranges[i].Name, $"This entry overlaps another in the {noun} file, which is damaged or crafted.");

            string hash = Convert.ToHexString(SHA256.HashData(data.AsSpan(0, length))).ToLowerInvariant();
            return new ZipPackageFiles(data, entries, names, hash, rules.MaxUnpackedBytes);
        }

        private static Refusal Duplicate(string name) => new(name,
            "Another entry has the same name once letter case and accents are set aside. Windows would mix them up; give each file its own name.");

        private static string Describe(PackageFileKind kind) => kind switch
        {
            PackageFileKind.Json => "JSON file",
            PackageFileKind.Image => "picture",
            PackageFileKind.Font => "font",
            PackageFileKind.Script => "script",
            _ => "text file",
        };

        /// <summary>
        /// An entry's name: UTF-8 when the entry says so (and then strictly, so no broken sequence slips through as a
        /// replacement character), otherwise plain ASCII only, since the old code page's other characters differ by system.
        /// </summary>
        private static string DecodeName(byte[] data, long start, int length, bool utf8)
        {
            var bytes = data.AsSpan((int)start, length);
            if (!utf8)
            {
                foreach (byte b in bytes)
                    if (b >= 0x80) throw new Refusal(null, "An entry's name isn't written in UTF-8. Pack it with a tool that writes UTF-8 names.");
                return Encoding.ASCII.GetString(bytes);
            }
            try
            {
                return Strict.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                throw new Refusal(null, "An entry's name isn't valid UTF-8, so the file is damaged.");
            }
        }

        private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        /// <summary>
        /// Whether the entry's external attributes mark it as a link: a Unix mode of a symbolic link (or anything but a
        /// file or folder) from a Unix or macOS packer, or the Windows reparse-point attribute from any.
        /// </summary>
        private static bool IsLink(ushort madeBy, uint attributes)
        {
            int host = madeBy >> 8;
            if (host is 3 or 19)
            {
                uint type = (attributes >> 16) & 0xF000;
                if (type != 0 && type != 0x8000 && type != 0x4000) return true;
            }
            return (attributes & 0x400) != 0;
        }

        /// <summary>
        /// Why an entry's name can't be unpacked safely on Windows, or null when it can: a path that leaves the package
        /// (<see cref="PackagePaths.IsSafe"/>), a character Windows refuses, a device name, a segment ending in a dot or
        /// a space, too long a name or too deep a folder.
        /// </summary>
        internal static string? CheckName(string path, bool folder, string noun = "theme")
        {
            if (path.Length > PackageLimits.MaxNameLength)
                return $"This name is longer than {PackageLimits.MaxNameLength} characters, the most a {noun}'s file name may be.";
            if (!PackagePaths.IsSafe(path))
                return $"This name leads outside the {noun}'s folder. Names are relative, with forward slashes and no \"..\".";
            if (path.IndexOfAny(WindowsRefuses) >= 0)
                return "This name has a character Windows doesn't allow in a file name (< > \" | ? *).";
            var segments = path.Split('/');
            int folders = folder ? segments.Length : segments.Length - 1;
            if (folders > PackageLimits.MaxFolderDepth)
                return $"This entry is {folders} folders deep; a {noun}'s files may sit at most {PackageLimits.MaxFolderDepth} deep.";
            foreach (var segment in segments)
            {
                if (segment.EndsWith('.') || segment.EndsWith(' '))
                    return "A part of this name ends in a dot or a space, which Windows drops. Rename it.";
                if (IsDeviceName(segment))
                    return $"\"{segment}\" is a name Windows keeps for a device. Rename it.";
            }
            return null;
        }

        private static readonly char[] WindowsRefuses = { '<', '>', '"', '|', '?', '*' };

        private static readonly string[] DeviceNames =
        {
            "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$",
            "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
            "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
        };

        /// <summary>Whether a name is a Windows device's, with any extension (<c>nul.json</c> is the device too).</summary>
        private static bool IsDeviceName(string segment)
        {
            int dot = segment.IndexOf('.');
            string stem = (dot >= 0 ? segment[..dot] : segment).TrimEnd(' ');
            foreach (var device in DeviceNames)
                if (string.Equals(stem, device, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// The name as Windows compares it: composed Unicode, upper case. Two entries with the same key would land on one
        /// file once unpacked, so an archive with two is refused, and a file is found by its key.
        /// </summary>
        internal static string Key(string path)
        {
            try
            {
                return path.Normalize(NormalizationForm.FormC).ToUpperInvariant();
            }
            catch (ArgumentException)
            {
                return path.ToUpperInvariant();
            }
        }
    }

    /// <summary>
    /// What importing a <c>.scarlett-theme</c> found: the theme as loaded and every problem, and the archive's files when
    /// its central directory passed (for the store to unpack). A theme with any error, one needing a newer Scarlett
    /// included, can't be installed.
    /// </summary>
    internal sealed record ThemeImportResult(ThemeLoadResult Load, ZipPackageFiles? Files)
    {
        public LoadedTheme? Theme => Load.Theme;

        public IReadOnlyList<LayoutProblem> Problems => Load.Problems;

        public bool HasErrors => Load.Theme == null || Load.HasErrors;

        public bool NeedsNewerScarlett => Load.NeedsNewerScarlett;
    }

    /// <summary>
    /// The checks an imported theme passes before a byte of it reaches the disk (docs/theme-packages.md, section 1): the
    /// archive's own (<see cref="PackageArchive"/>), then the loader and validator over the archive's files, then what
    /// only an imported package is held to: no reserved ID, a base that is an official theme and never a development
    /// one, and a warning for a file nothing names. The same checks run again on the unpacked folder.
    /// </summary>
    internal static class ThemeImport
    {
        /// <summary>The longest ID an imported theme may have, as it names the theme's folder.</summary>
        public const int MaxIdLength = 64;

        /// <summary>
        /// Checks an archive. <paramref name="findOfficial"/> gives an official theme's files by its ID, or null when no
        /// official theme has it; an imported theme may build on nothing else.
        /// </summary>
        public static ThemeImportResult Check(Stream archive, Func<string, IPackageFiles?> findOfficial)
        {
            var opened = PackageArchive.Open(archive);
            return Check(opened, findOfficial);
        }

        public static ThemeImportResult Check(byte[] archive, Func<string, IPackageFiles?> findOfficial) =>
            Check(PackageArchive.Open(archive), findOfficial);

        private static ThemeImportResult Check(ArchiveOpenResult opened, Func<string, IPackageFiles?> findOfficial)
        {
            if (opened.Files == null) return new ThemeImportResult(new ThemeLoadResult(null, new[] { opened.Problem! }), null);
            return new ThemeImportResult(Validate(opened.Files, opened.Files.FileNames, findOfficial), opened.Files);
        }

        /// <summary>
        /// Loads and checks an imported package from any source (the archive, or its unpacked folder), given the names of
        /// every file it holds.
        /// </summary>
        public static ThemeLoadResult Validate(IPackageFiles files, IReadOnlyCollection<string> fileNames, Func<string, IPackageFiles?> findOfficial)
        {
            // A development package is never a base, even in a Debug build where it is bundled.
            var result = ThemeLoader.LoadAndValidate(files, id => ThemeLoader.IsDevelopmentId(id) ? null : findOfficial(id));
            if (result.Theme == null) return result;
            var problems = new List<LayoutProblem>(result.Problems);
            var own = result.Theme.Packages[0];
            CheckIdentity(own, findOfficial, problems);
            CheckFiles(own, fileNames, problems);
            return result with { Problems = problems };
        }

        private static void CheckIdentity(LoadedPackage own, Func<string, IPackageFiles?> findOfficial, List<LayoutProblem> problems)
        {
            string? id = own.Manifest.Id;
            if (ThemeLoader.IsReservedId(id))
                problems.Add(LayoutProblem.Error(own.Manifest.File, "$.id",
                    $"IDs starting \"{ThemeLoader.ReservedPrefix}\" belong to Scarlett's own themes. Use a name of your own, such as \"example.midnight\"."));
            // An installed theme is kept in a folder named by its ID.
            else if (id != null && (id.Length > MaxIdLength || PackageArchive.CheckName(id, folder: true) != null))
                problems.Add(LayoutProblem.Error(own.Manifest.File, "$.id",
                    $"This ID can't name a folder on Windows. Keep it under {MaxIdLength} characters, and don't use a device name such as \"con\" or \"nul\" as its first part."));

            string? baseId = own.Definition.Base;
            if (baseId == null) return;
            string? message = ThemeLoader.IsDevelopmentId(baseId)
                ? $"\"{baseId}\" is a development theme, which exists only in Scarlett's own test builds. Build on \"{ThemeLoader.DefaultId}\"."
                : !ThemeLoader.IsReservedId(baseId) || findOfficial(baseId) == null
                    ? $"An imported theme builds only on an official theme, such as \"{ThemeLoader.DefaultId}\", so it keeps working when other themes are removed or updated. Copy what it needs from \"{baseId}\" into it instead."
                    : null;
            if (message == null) return;
            // Said once, in place of the loader's "isn't installed".
            string file = own.Definition.File;
            problems.RemoveAll(p => p.File == file && p.Path == "$.base");
            problems.Add(LayoutProblem.Error(file, "$.base", message));
        }

        /// <summary>A warning for each layout, template, picture or font nothing in theme.json names.</summary>
        private static void CheckFiles(LoadedPackage own, IReadOnlyCollection<string> fileNames, List<LayoutProblem> problems)
        {
            var named = new HashSet<string>(StringComparer.Ordinal) { PackageArchive.Key(ThemeLoader.ManifestFile) };
            if (own.Manifest.Theme != null) named.Add(PackageArchive.Key(own.Manifest.Theme));
            foreach (var path in own.Definition.Layouts.Values) named.Add(PackageArchive.Key(path));
            foreach (var path in own.Definition.Templates.Values)
                if (path != ThemeDefinition.BuiltIn) named.Add(PackageArchive.Key(path));
            foreach (var name in fileNames)
            {
                if (PackageLimits.TypeOf(name) is not { Kind: not PackageFileKind.Text }) continue;
                if (!named.Contains(PackageArchive.Key(name)))
                    problems.Add(LayoutProblem.Warning(name, "$", "Nothing in theme.json names this file, so Scarlett never uses it. Name it there, or leave it out of the theme."));
            }
        }
    }

    /// <summary>One file in a checked archive: where its data is and what the central directory says about it.</summary>
    internal sealed record ZipEntry(string Name, ushort Method, uint Crc, long PackedSize, long Size, long DataStart, PackageFileType Type);

    /// <summary>
    /// The files of a checked archive, read one at a time into memory. Each read inflates no more than the size the
    /// archive states (already held to the limits), refuses an entry that inflates to more or less than that or whose
    /// checksum differs, and counts the bytes it really gets from each entry, so the archive's files can't unpack past
    /// their kind's limit together (<see cref="PackageRules.MaxUnpackedBytes"/>). A name is found as Windows would find it,
    /// ignoring case, so the archive reads as its unpacked folder does.
    /// </summary>
    internal sealed class ZipPackageFiles : IPackageFiles
    {
        private readonly byte[] _data;
        private readonly Dictionary<string, ZipEntry> _entries;
        // Each entry counts once, so the loader reading a file and the store unpacking it later don't add up twice.
        private readonly HashSet<string> _counted = new(StringComparer.Ordinal);
        private readonly long _maxUnpacked;
        private long _unpacked;

        public ZipPackageFiles(byte[] data, Dictionary<string, ZipEntry> entries, IReadOnlyList<string> fileNames, string hash, long maxUnpacked)
        {
            _data = data;
            _entries = entries;
            FileNames = fileNames;
            Hash = hash;
            _maxUnpacked = maxUnpacked;
        }

        /// <summary>Every file's name as the archive writes it, folders left out.</summary>
        public IReadOnlyList<string> FileNames { get; }

        /// <summary>The archive's SHA-256, in lowercase hex.</summary>
        public string Hash { get; }

        /// <summary>The bytes read out of the archive so far.</summary>
        public long Unpacked => _unpacked;

        public PackageRead TryRead(string relativePath, int maxBytes, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            if (!PackagePaths.IsSafe(relativePath)) return PackageRead.Refused;
            if (!_entries.TryGetValue(PackageArchive.Key(relativePath), out var entry)) return PackageRead.Missing;
            if (entry.Size > Math.Min(maxBytes, entry.Type.MaxBytes)) return PackageRead.TooLarge;
            bool first = !_counted.Contains(entry.Name);
            if (first && _unpacked + entry.Size > _maxUnpacked) return PackageRead.Failed;

            var buffer = new byte[entry.Size];
            try
            {
                using var packed = new MemoryStream(_data, (int)entry.DataStart, (int)entry.PackedSize, writable: false);
                using Stream source = entry.Method == 0 ? packed : new DeflateStream(packed, CompressionMode.Decompress);
                int filled = 0, read;
                while (filled < buffer.Length && (read = source.Read(buffer, filled, buffer.Length - filled)) > 0) filled += read;
                // Fewer bytes than stated, or any byte past them, means the archive lies about the entry.
                if (filled != buffer.Length || source.ReadByte() >= 0) return PackageRead.Failed;
            }
            catch (InvalidDataException)
            {
                return PackageRead.Failed;
            }
            if (first && _counted.Add(entry.Name)) _unpacked += buffer.Length;
            if (Crc32.Of(buffer) != entry.Crc) return PackageRead.Failed;
            bytes = buffer;
            return PackageRead.Ok;
        }
    }

    /// <summary>The ZIP checksum (CRC-32, the IEEE polynomial), so a changed entry is caught.</summary>
    internal static class Crc32
    {
        private static readonly uint[] Table = MakeTable();

        private static uint[] MakeTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        public static uint Of(ReadOnlySpan<byte> bytes)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in bytes) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFF;
        }
    }
}
