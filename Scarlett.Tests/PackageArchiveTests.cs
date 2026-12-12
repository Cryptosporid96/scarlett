using Scarlett.Extensions;
using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Writes ZIP archives byte by byte, so a test can make one say anything about itself: names, links, encryption,
    /// methods and sizes that lie.
    /// </summary>
    internal sealed class TestZip
    {
        public sealed class Entry
        {
            public string Name = "";
            public byte[] Data = Array.Empty<byte>();
            public bool Deflate = true;
            public ushort Flags = 0x0800;
            public ushort? Method;
            public ushort MadeBy = 20;
            public uint Attributes;
            public uint? StatedSize;
            public uint? Crc;
            public byte[]? RawName;
        }

        public readonly List<Entry> Entries = new();

        public TestZip Add(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));

        public TestZip Add(string name, byte[] data) => Add(new Entry { Name = name, Data = data });

        public TestZip Add(Entry entry)
        {
            Entries.Add(entry);
            return this;
        }

        public TestZip Folder(string name) => Add(new Entry { Name = name, Deflate = false });

        public byte[] Build()
        {
            using var output = new MemoryStream();
            var writer = new BinaryWriter(output);
            var offsets = new List<(Entry Entry, uint Offset, byte[] Packed, byte[] Name)>();
            foreach (var entry in Entries)
            {
                byte[] packed = entry.Deflate ? Deflate(entry.Data) : entry.Data;
                byte[] name = entry.RawName ?? Encoding.UTF8.GetBytes(entry.Name);
                uint offset = (uint)output.Position;
                writer.Write(0x04034b50u);
                writer.Write((ushort)20);
                writer.Write(entry.Flags);
                writer.Write(MethodOf(entry));
                writer.Write(0u);
                writer.Write(entry.Crc ?? Crc32.Of(entry.Data));
                writer.Write((uint)packed.Length);
                writer.Write(entry.StatedSize ?? (uint)entry.Data.Length);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write(name);
                writer.Write(packed);
                offsets.Add((entry, offset, packed, name));
            }
            uint directory = (uint)output.Position;
            foreach (var (entry, offset, packed, name) in offsets)
            {
                writer.Write(0x02014b50u);
                writer.Write(entry.MadeBy);
                writer.Write((ushort)20);
                writer.Write(entry.Flags);
                writer.Write(MethodOf(entry));
                writer.Write(0u);
                writer.Write(entry.Crc ?? Crc32.Of(entry.Data));
                writer.Write((uint)packed.Length);
                writer.Write(entry.StatedSize ?? (uint)entry.Data.Length);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write(entry.Attributes);
                writer.Write(offset);
                writer.Write(name);
            }
            uint size = (uint)output.Position - directory;
            writer.Write(0x06054b50u);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)Entries.Count);
            writer.Write((ushort)Entries.Count);
            writer.Write(size);
            writer.Write(directory);
            writer.Write((ushort)0);
            writer.Flush();
            return output.ToArray();
        }

        private static ushort MethodOf(Entry entry) => entry.Method ?? (ushort)(entry.Deflate ? 8 : 0);

        private static byte[] Deflate(byte[] data)
        {
            using var packed = new MemoryStream();
            using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(data);
            return packed.ToArray();
        }
    }

    public sealed class PackageArchiveTests
    {
        internal static string Manifest(string id, int apiVersion = 1) =>
            $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": {{apiVersion}}, "id": "{{id}}", "name": "Midnight", "version": "1.0.0", "theme": "theme.json" }""";

        internal const string Card = """{ "name": "midnight-card", "root": { "type": "text", "field": "title" } }""";

        /// <summary>A small theme that builds on Scarlett Default: a color, a template of its own and a licence.</summary>
        internal static TestZip GoodTheme(string id = "example.midnight", string theme = """
            { "apiVersion": 1, "colors": { "accent": "#E0313B", "text": "#F4F4F4" }, "templates": { "midnight-card": "templates/card.json" } }
            """) => new TestZip()
            .Add("manifest.json", Manifest(id))
            .Add("theme.json", theme)
            .Folder("templates/")
            .Add("templates/card.json", Card)
            .Add("LICENSE.txt", "Free to use.");

        /// <summary>The official themes as tests have them: Scarlett Default and Blades from the repository, and nothing else.</summary>
        internal static IPackageFiles? Official(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            OfficialThemes.BladesId => new FolderPackageFiles(LayoutCatalogTests.BladesPackageFolder()),
            _ => null,
        };

        private static LayoutProblem Refused(TestZip zip)
        {
            var opened = PackageArchive.Open(zip.Build());
            Assert.Null(opened.Files);
            return opened.Problem!;
        }

        private static ThemeImportResult Import(TestZip zip) => ThemeImport.Check(zip.Build(), Official);

        // ── A good archive ───────────────────────────────────────────────────

        [Fact]
        public void AGoodArchiveLoadsAsTheSameFilesInAFolderDo()
        {
            var zip = GoodTheme();
            var imported = Import(zip);

            Assert.Empty(imported.Problems.Select(p => p.ToString()));
            Assert.False(imported.HasErrors);
            Assert.Equal(new[] { "manifest.json", "theme.json", "templates/card.json", "LICENSE.txt" }, imported.Files!.FileNames);
            Assert.Equal(64, imported.Files.Hash.Length);

            string folder = Path.Combine(Path.GetTempPath(), "scarlett-archive-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (var entry in zip.Entries.Where(e => !e.Name.EndsWith('/')))
                {
                    string path = Path.Combine(folder, entry.Name.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, entry.Data);
                }
                var fromFolder = ThemeImport.Validate(new FolderPackageFiles(folder), imported.Files.FileNames, Official);

                Assert.Equal(imported.Problems, fromFolder.Problems);
                var a = imported.Theme!;
                var b = fromFolder.Theme!;
                Assert.Equal(a.Packages.Select(p => p.Manifest), b.Packages.Select(p => p.Manifest));
                Assert.Equal(a.Layouts.Keys.OrderBy(k => k), b.Layouts.Keys.OrderBy(k => k));
                Assert.Equal(a.Templates.Keys, b.Templates.Keys);
                Assert.Equal(a.Tokens["colors"]["accent"].Text, b.Tokens["colors"]["accent"].Text);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public void AFileIsFoundAsWindowsWouldFindItAndCounted()
        {
            var files = PackageArchive.Open(GoodTheme().Build()).Files!;
            Assert.Equal(PackageRead.Ok, files.TryRead("TEMPLATES/Card.json", LayoutLimits.MaxFileBytes, out var bytes));
            Assert.Equal(Card, Encoding.UTF8.GetString(bytes));
            Assert.Equal(bytes.Length, files.Unpacked);
            Assert.Equal(PackageRead.Missing, files.TryRead("templates/none.json", LayoutLimits.MaxFileBytes, out _));
            Assert.Equal(PackageRead.Refused, files.TryRead("../manifest.json", LayoutLimits.MaxFileBytes, out _));
            Assert.Equal(PackageRead.TooLarge, files.TryRead("manifest.json", 8, out _));
        }

        [Fact]
        public void AFileNothingNamesIsAWarning()
        {
            var imported = Import(GoodTheme().Add("templates/spare.json", Card));
            var problem = Assert.Single(imported.Problems);
            Assert.False(problem.IsError);
            Assert.Equal("templates/spare.json", problem.File);
            Assert.False(imported.HasErrors);
        }

        // ── Names ────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("../theme.json")]
        [InlineData("templates/../../theme.json")]
        [InlineData("/theme.json")]
        [InlineData("C:/theme.json")]
        [InlineData("templates\\card2.json")]
        [InlineData("templates//card2.json")]
        [InlineData("./card2.json")]
        public void APathThatLeavesThePackageIsRefused(string name)
        {
            var problem = Refused(GoodTheme().Add(name, Card));
            Assert.Equal(name, problem.File);
        }

        [Theory]
        [InlineData("CON.json")]
        [InlineData("templates/nul.json")]
        [InlineData("com1/card.json")]
        [InlineData("LPT9.txt")]
        [InlineData("aux .json")]
        public void AWindowsDeviceNameIsRefused(string name) => Assert.Contains("device", Refused(GoodTheme().Add(name, Card)).Message);

        [Theory]
        [InlineData("card.json.")]
        [InlineData("card.json ")]
        [InlineData("templates./card2.json")]
        [InlineData("templates /card2.json")]
        public void ANameEndingInADotOrSpaceIsRefused(string name) => Assert.Contains("dot or a space", Refused(GoodTheme().Add(name, Card)).Message);

        [Theory]
        [InlineData("Theme.json")]
        [InlineData("TEMPLATES/card.json")]
        public void TwoNamesThatDifferOnlyInCaseAreRefused(string name) => Assert.Equal(name, Refused(GoodTheme().Add(name, Card)).File);

        [Fact]
        public void TwoNamesThatDifferOnlyInUnicodeNormalisationAreRefused()
        {
            var problem = Refused(GoodTheme().Add("caf\u00E9.json", Card).Add("cafe\u0301.json", Card));
            Assert.Equal("cafe\u0301.json", problem.File);
        }

        [Fact]
        public void AFileAndAFolderOfTheSameNameAreRefused()
        {
            var problem = Refused(GoodTheme().Add("art.png", new byte[4]).Add("art.png/wall.png", new byte[4]));
            Assert.Equal("art.png", problem.File);
            Assert.Contains("both a file and a folder", problem.Message);
        }

        [Fact]
        public void ANameThatIsNotUtf8IsRefused()
        {
            var zip = GoodTheme().Add(new TestZip.Entry { Name = "x", RawName = new byte[] { 0x63, 0xE9, 0x2E, 0x6A, 0x73, 0x6F, 0x6E }, Flags = 0, Data = new byte[1] });
            Assert.Contains("UTF-8", Refused(zip).Message);
            var broken = GoodTheme().Add(new TestZip.Entry { Name = "x", RawName = new byte[] { 0x63, 0xC3, 0x2E, 0x6A, 0x73, 0x6F, 0x6E }, Data = new byte[1] });
            Assert.Contains("UTF-8", Refused(broken).Message);
        }

        [Fact]
        public void ATooLongNameIsRefused() => Assert.Contains("longer", Refused(GoodTheme().Add(new string('a', 196) + ".json", Card)).Message);

        [Fact]
        public void AnExtensionOutsideTheListIsRefused()
        {
            Assert.Contains("kind of file", Refused(GoodTheme().Add("run.exe", new byte[4])).Message);
            Assert.Contains("kind of file", Refused(GoodTheme().Add("README", "hi")).Message);
        }

        // ── Entries ──────────────────────────────────────────────────────────

        [Fact]
        public void AnEntryMarkedAsALinkIsRefused()
        {
            // A Unix symbolic link (mode 0120777), as zip -y writes one.
            var unix = GoodTheme().Add(new TestZip.Entry { Name = "link.json", Data = Encoding.UTF8.GetBytes("/etc/passwd"), MadeBy = 0x0314, Attributes = 0xA1FFu << 16 });
            Assert.Contains("link", Refused(unix).Message);
            // A Windows reparse point.
            var windows = GoodTheme().Add(new TestZip.Entry { Name = "link.json", Data = new byte[1], MadeBy = 0x0A14, Attributes = 0x400 });
            Assert.Contains("link", Refused(windows).Message);
        }

        [Fact]
        public void AnEncryptedEntryIsRefused()
        {
            var zip = GoodTheme().Add(new TestZip.Entry { Name = "secret.json", Data = Encoding.UTF8.GetBytes(Card), Flags = 0x0801 });
            Assert.Contains("encrypted", Refused(zip).Message);
        }

        [Fact]
        public void AnUnsupportedMethodIsRefused()
        {
            var zip = GoodTheme().Add(new TestZip.Entry { Name = "bz.json", Data = Encoding.UTF8.GetBytes(Card), Deflate = false, Method = 12 });
            Assert.Contains("method", Refused(zip).Message);
        }

        [Fact]
        public void TooManyEntriesAreRefused()
        {
            var zip = GoodTheme();
            for (int i = 0; zip.Entries.Count <= PackageLimits.MaxEntries; i++) zip.Add($"notes/{i}.txt", "x");
            Assert.Contains("entries", Refused(zip).Message);
        }

        [Fact]
        public void TooDeepAFolderIsRefused()
        {
            Assert.Contains("deep", Refused(GoodTheme().Add("a/b/c/d/e/f/g/h/i/card.json", Card)).Message);
            Assert.NotNull(PackageArchive.Open(GoodTheme().Add("a/b/c/d/e/f/g/h/card.json", Card).Build()).Files);
        }

        [Fact]
        public void AnEntryThatUnpacksTooFarPastItsPackedSizeIsRefused()
        {
            // 400 KiB of spaces packs to well under a hundredth of that.
            var zip = GoodTheme().Add("padding.json", new string(' ', 400 * 1024));
            Assert.Contains("times its packed size", Refused(zip).Message);
        }

        [Fact]
        public void EntriesAddingUpPastTheUnpackedLimitAreRefused()
        {
            // Pictures that say they are 8 MiB each, packed from data that doesn't shrink so each stays within the ratio.
            var zip = GoodTheme();
            var random = new Random(7);
            for (int i = 0; i < 9; i++)
            {
                var data = new byte[100 * 1024];
                random.NextBytes(data);
                zip.Add(new TestZip.Entry { Name = $"art/{i}.png", Data = data, StatedSize = 8 * 1024 * 1024 });
            }
            var problem = Refused(zip);
            Assert.Equal(PackageArchive.ArchiveLabel, problem.File);
            Assert.Contains("MiB unpacked", problem.Message);
        }

        [Fact]
        public void AFileLargerThanItsKindMayBeIsRefused()
        {
            var data = new byte[600 * 1024];
            new Random(3).NextBytes(data);
            Assert.Contains("larger than", Refused(GoodTheme().Add(new TestZip.Entry { Name = "big.json", Data = data })).Message);
        }

        [Fact]
        public void AFifthFontIsRefused()
        {
            var zip = GoodTheme();
            for (int i = 0; i < 5; i++) zip.Add($"fonts/{i}.ttf", new byte[16]);
            Assert.Contains("fonts", Refused(zip).Message);
        }

        [Theory]
        [InlineData(-5)]
        [InlineData(5)]
        public void AnEntryWhoseSizeLiesIsNotRead(int by)
        {
            string manifest = Manifest("example.midnight");
            var zip = new TestZip()
                .Add(new TestZip.Entry { Name = "manifest.json", Data = Encoding.UTF8.GetBytes(manifest), StatedSize = (uint)(manifest.Length + by) })
                .Add("theme.json", """{ "apiVersion": 1 }""");
            var files = PackageArchive.Open(zip.Build()).Files!;
            Assert.Equal(PackageRead.Failed, files.TryRead("manifest.json", LayoutLimits.MaxFileBytes, out var bytes));
            Assert.Empty(bytes);

            var imported = ThemeImport.Check(zip.Build(), Official);
            Assert.True(imported.HasErrors);
            Assert.Equal("manifest.json", Assert.Single(imported.Problems).File);
        }

        [Fact]
        public void AnEntryWhoseChecksumDiffersIsNotRead()
        {
            var zip = new TestZip().Add(new TestZip.Entry { Name = "manifest.json", Data = Encoding.UTF8.GetBytes(Manifest("example.midnight")), Crc = 1234 });
            Assert.Equal(PackageRead.Failed, PackageArchive.Open(zip.Build()).Files!.TryRead("manifest.json", LayoutLimits.MaxFileBytes, out _));
        }

        [Fact]
        public void SomethingThatIsNotAZipIsRefused()
        {
            Assert.Null(PackageArchive.Open(Encoding.UTF8.GetBytes("not a zip at all, just some text")).Files);
            var good = GoodTheme().Build();
            Assert.Null(PackageArchive.Open(good, good.Length - 3).Files);
            Assert.Null(PackageArchive.Open(Array.Empty<byte>()).Files);
        }

        [Fact]
        public void AStreamLongerThanTheLimitIsNotReadToItsEnd()
        {
            using var stream = new MemoryStream(new byte[PackageLimits.MaxArchiveBytes + 1]);
            var opened = PackageArchive.Open(stream);
            Assert.Null(opened.Files);
            Assert.Contains("larger than", opened.Problem!.Message);
        }

        // ── What an imported theme is held to ────────────────────────────────

        [Fact]
        public void AReservedIdIsRefused()
        {
            var imported = Import(GoodTheme("scarlett.midnight"));
            var problem = Assert.Single(imported.Problems, p => p.IsError);
            Assert.Equal(("manifest.json", "$.id"), (problem.File, problem.Path));
        }

        [Theory]
        [InlineData("nul.midnight")]
        [InlineData("com1.midnight")]
        public void AnIdThatCannotNameAFolderIsRefused(string id)
        {
            var problem = Assert.Single(Import(GoodTheme(id)).Problems, p => p.IsError);
            Assert.Equal(("manifest.json", "$.id"), (problem.File, problem.Path));
        }

        [Fact]
        public void ABaseOnADevelopmentPackageIsRefusedEvenWhenItIsBundled()
        {
            var zip = GoodTheme(theme: """{ "apiVersion": 1, "base": "scarlett.dev.list-home", "templates": { "midnight-card": "templates/card.json" } }""");
            var dev = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("scarlett.dev.list-home"),
                ["theme.json"] = """{ "apiVersion": 1 }""",
            });
            var imported = ThemeImport.Check(zip.Build(), id => id == "scarlett.dev.list-home" ? dev : Official(id));

            var problem = Assert.Single(imported.Problems, p => p.IsError);
            Assert.Equal(("theme.json", "$.base"), (problem.File, problem.Path));
            Assert.Contains("development", problem.Message);
            Assert.Empty(dev.Asked);
        }

        [Fact]
        public void ABaseThatIsNotOfficialIsRefused()
        {
            var zip = GoodTheme(theme: """{ "apiVersion": 1, "base": "example.dusk", "templates": { "midnight-card": "templates/card.json" } }""");
            var problem = Assert.Single(Import(zip).Problems, p => p.IsError);
            Assert.Equal(("theme.json", "$.base"), (problem.File, problem.Path));
            Assert.Contains("official", problem.Message);
        }

        [Fact]
        public void AnApiVersionAboveThisScarlettsNeedsANewerScarlett()
        {
            var zip = new TestZip().Add("manifest.json", Manifest("example.midnight", LayoutLimits.ApiVersion + 1)).Add("theme.json", """{ "apiVersion": 1 }""");
            var imported = Import(zip);
            Assert.True(imported.HasErrors);
            Assert.True(imported.NeedsNewerScarlett);
            Assert.Equal("$.apiVersion", Assert.Single(imported.Problems).Path);

            // theme.json's own version is read the same way, and nothing it names is then called unknown.
            var definition = GoodTheme(theme: $$"""{ "apiVersion": {{LayoutLimits.ApiVersion + 1}}, "layouts": { "future": "layouts/future.json" } }""");
            var newer = Import(definition);
            Assert.True(newer.NeedsNewerScarlett);
            var problem = Assert.Single(newer.Problems);
            Assert.Equal(("theme.json", "$.apiVersion"), (problem.File, problem.Path));

            // An unknown name in a theme for this Scarlett is still just unknown.
            var unknown = Import(GoodTheme(theme: """{ "apiVersion": 1, "layouts": { "future": "templates/card.json" } }"""));
            Assert.True(unknown.HasErrors);
            Assert.False(unknown.NeedsNewerScarlett);
        }

        [Theory]
        [InlineData("text", "#333333", "$.colors.text")]
        [InlineData("textSecondary", "#3A3A3A", "$.colors.textSecondary")]
        [InlineData("surface", "#E0E0E0", "$.colors.surface")]
        [InlineData("focusRing", "#202020", "$.colors.focusRing")]
        public void FailingContrastIsAnError(string token, string value, string path)
        {
            var zip = GoodTheme(theme: $$"""{ "apiVersion": 1, "colors": { "{{token}}": "{{value}}" }, "templates": { "midnight-card": "templates/card.json" } }""");
            var errors = Import(zip).Problems.Where(p => p.IsError).ToList();
            Assert.NotEmpty(errors);
            Assert.All(errors, p => Assert.Equal(("theme.json", path), (p.File, p.Path)));
        }

        [Fact]
        public void ContrastIsMeasuredAsWcagDoes()
        {
            Assert.Equal(21, LayoutValidator.Contrast(0xFFFFFFFF, 0xFF000000), 3);
            Assert.Equal(1, LayoutValidator.Contrast(0xFF777777, 0xFF777777), 3);
            // A see-through text is drawn over the background first: fully clear text has no contrast at all.
            Assert.Equal(1, LayoutValidator.Contrast(0x00FFFFFF, 0xFF0A0A0A), 3);
        }
    }
}
