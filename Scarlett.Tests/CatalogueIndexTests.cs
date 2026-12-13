using Scarlett.Extensions;
using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Builds catalogue indexes as JSON for the catalogue tests, each part valid unless a test changes it.</summary>
    internal static class CatalogueJson
    {
        public static string Hash(byte[] bytes) => CatalogueRules.Sha256Hex(bytes);

        /// <summary>A theme file's bytes: any bytes do, the catalogue only checks the size and the hash.</summary>
        public static byte[] File(string id = "example.midnight", string version = "1.0.0") => Encoding.UTF8.GetBytes($"theme {id} {version}");

        public static JsonObject Entry(string id = "example.midnight", string version = "1.0.0", byte[]? file = null)
        {
            file ??= File(id, version);
            return new JsonObject
            {
                ["kind"] = "theme",
                ["id"] = id,
                ["name"] = "Midnight",
                ["author"] = "Someone",
                ["description"] = "A dark theme.",
                ["version"] = version,
                ["file"] = new JsonObject
                {
                    ["url"] = $"{CatalogueRules.Origin}themes/{id}/{version}/{id}-{version}.scarlett-theme",
                    ["size"] = file.Length,
                    ["sha256"] = Hash(file),
                },
            };
        }

        public static JsonObject Picture(byte[] bytes, string name = "1.webp") => new()
        {
            ["url"] = $"{CatalogueRules.Origin}shots/{name}",
            ["width"] = 640,
            ["height"] = 400,
            ["sha256"] = Hash(bytes),
        };

        public static JsonObject Block(string? id = null, string? sha256 = null, string? reason = "broken", string? note = null)
        {
            var block = new JsonObject { ["kind"] = "theme" };
            if (id != null) block["id"] = id;
            if (sha256 != null) block["sha256"] = sha256;
            if (reason != null) block["reason"] = reason;
            if (note != null) block["note"] = note;
            return block;
        }

        public static JsonObject Index(long sequence, params JsonNode[] entries) => new()
        {
            ["schema"] = 1,
            ["sequence"] = sequence,
            ["generated"] = "2026-12-13T20:31:01Z",
            ["entries"] = new JsonArray(entries),
            ["blocked"] = new JsonArray(),
        };

        public static JsonObject WithBlocks(this JsonObject index, params JsonNode[] blocks)
        {
            foreach (var block in blocks) index["blocked"]!.AsArray().Add(block);
            return index;
        }

        public static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());

        public static CatalogueIndex Parse(JsonNode node) => CatalogueIndex.Parse(Bytes(node)) ?? throw new InvalidOperationException("The index didn't parse.");

        /// <summary>The one theme an index with this entry keeps, or null when the entry was left out.</summary>
        public static CatalogueEntry? Only(JsonObject entry) => Parse(Index(1, entry)).Themes.SingleOrDefault();
    }

    /// <summary>The catalogue's index as Scarlett reads it (CatalogueIndex.Parse): hostile input, checked field by field.</summary>
    public sealed class CatalogueIndexTests
    {
        private static readonly string HashA = new('a', 64), HashB = new('b', 64);

        private static CatalogueIndex? Parse(string json) => CatalogueIndex.Parse(Encoding.UTF8.GetBytes(json));

        // ── The whole file ───────────────────────────────────────────────────

        [Fact]
        public void TheContractsSampleParses()
        {
            string origin = CatalogueRules.Origin;
            string json = $$"""
                {
                  "schema": 1, "sequence": 9, "generated": "2026-12-13T20:31:01Z", "commit": "0fe0", "featured": [],
                  "entries": [{
                    "kind": "theme", "id": "scarlett-samples.deep-sea", "name": "Deep Sea", "author": "Scarlett guide",
                    "description": "Dark blue.", "version": "1.0.0", "added": "x", "published": "y",
                    "file": { "url": "{{origin}}themes/scarlett-samples.deep-sea/1.0.0/scarlett-samples.deep-sea-1.0.0.scarlett-theme", "size": 1081, "sha256": "{{HashA}}" },
                    "earlier": [{ "version": "0.9.0", "sha256": "{{HashB}}" }],
                    "requires": { "scarlett": "0.2.6", "api": 1 },
                    "base": "scarlett.default", "changes": { "screens": 0, "templates": 0, "values": 32 },
                    "colors": { "background": "#0B1320", "surface": "#16233A", "accent": "#4FD1C5", "text": "#F4F7FB" },
                    "thumb": { "url": "{{origin}}shots/thumb.webp", "width": 640, "height": 400, "sha256": "{{HashA}}" },
                    "screenshots": [{ "url": "{{origin}}shots/1.webp", "width": 1600, "height": 1000, "sha256": "{{HashB}}" }],
                    "tags": ["dark"], "licence": "CC-BY-4.0", "source": "https://example.com", "review": "checked", "sample": true
                  }],
                  "blocked": [
                    { "kind": "theme", "sha256": "{{HashA}}", "reason": "broken", "note": "Stops Home from loading." },
                    { "kind": "theme", "id": "some.theme", "reason": "withdrawn" },
                    { "kind": "plugin", "id": "bad.actor", "reason": "malicious", "note": "x", "since": "y" }
                  ]
                }
                """;
            var index = Parse(json);
            Assert.NotNull(index);
            Assert.Equal(9, index!.Sequence);
            Assert.Equal(new DateTimeOffset(2026, 12, 13, 20, 31, 1, TimeSpan.Zero), index.Generated);

            var entry = Assert.Single(index.Themes);
            Assert.Equal(("scarlett-samples.deep-sea", "Deep Sea", "Scarlett guide", "Dark blue.", "1.0.0"),
                (entry.Id, entry.Name, entry.Author, entry.Description, entry.Version));
            Assert.Equal(new CatalogueFile(origin + "themes/scarlett-samples.deep-sea/1.0.0/scarlett-samples.deep-sea-1.0.0.scarlett-theme", 1081, HashA), entry.File);
            Assert.Equal(new CatalogueEarlier("0.9.0", HashB), Assert.Single(entry.Earlier));
            Assert.Equal("0.2.6", entry.RequiresScarlett);
            Assert.Equal(new CatalogueChanges(0, 0, 32), entry.Changes);
            Assert.Equal(new CataloguePicture(origin + "shots/thumb.webp", 640, 400, HashA), entry.Thumb);
            Assert.Equal(new CataloguePicture(origin + "shots/1.webp", 1600, 1000, HashB), Assert.Single(entry.Screenshots));
            Assert.True(entry.Sample);

            Assert.Equal(2, index.Blocked.Count);
            Assert.Equal(new CatalogueBlock(null, HashA, BlockReason.Broken, "Stops Home from loading."), index.Blocked[0]);
            Assert.Equal(new CatalogueBlock("some.theme", null, BlockReason.Withdrawn, null), index.Blocked[1]);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("\"index\"")]
        [InlineData("""{ "sequence": 1 }""")]
        [InlineData("""{ "schema": 2, "sequence": 1 }""")]
        [InlineData("""{ "schema": "1", "sequence": 1 }""")]
        [InlineData("""{ "schema": 1.5, "sequence": 1 }""")]
        [InlineData("""{ "schema": 1 }""")]
        [InlineData("""{ "schema": 1, "sequence": 0 }""")]
        [InlineData("""{ "schema": 1, "sequence": -3 }""")]
        [InlineData("""{ "schema": 1, "sequence": 1.5 }""")]
        [InlineData("""{ "schema": 1, "sequence": "9" }""")]
        [InlineData("""{ "schema": 1, "sequence": 99999999999999999999 }""")]
        [InlineData("""{ "schema": 1, "sequence": 1, }""")]
        [InlineData("""{ "schema": 1, "sequence": 1 /* comment */ }""")]
        public void AFileThatIsntAnIndexIsNull(string json) => Assert.Null(Parse(json));

        [Fact]
        public void AMinimalIndexIsEmptyButRead()
        {
            var index = Parse("""{ "schema": 1, "sequence": 4 }""");
            Assert.NotNull(index);
            Assert.Equal(4, index!.Sequence);
            Assert.Empty(index.Themes);
            Assert.Empty(index.Blocked);
            Assert.Null(index.Generated);
        }

        [Fact]
        public void TheEmptyIndexHasSequenceZeroAndNothingInIt()
        {
            Assert.Equal(0, CatalogueIndex.Empty.Sequence);
            Assert.Empty(CatalogueIndex.Empty.Themes);
            Assert.Empty(CatalogueIndex.Empty.Blocked);
        }

        [Fact]
        public void AFileLargerThanTheCapIsNull()
        {
            byte[] head = Encoding.UTF8.GetBytes("""{ "schema": 1, "sequence": 1 }""");
            byte[] within = new byte[CatalogueIndex.MaxBytes];
            Array.Fill(within, (byte)' ');
            head.CopyTo(within, 0);
            Assert.NotNull(CatalogueIndex.Parse(within));

            byte[] over = new byte[CatalogueIndex.MaxBytes + 1];
            Array.Fill(over, (byte)' ');
            head.CopyTo(over, 0);
            Assert.Null(CatalogueIndex.Parse(over));
        }

        [Fact]
        public void NestingDeeperThanTheLimitIsNull()
        {
            var entry = CatalogueJson.Entry();
            JsonNode deep = new JsonArray();
            for (int i = 0; i < 20; i++) deep = new JsonArray(deep);
            entry["tags"] = deep;
            Assert.Null(CatalogueIndex.Parse(CatalogueJson.Bytes(CatalogueJson.Index(1, entry))));
        }

        [Fact]
        public void AGeneratedTimeThatIsntOneIsNull()
        {
            var index = CatalogueJson.Index(1);
            index["generated"] = "yesterday";
            Assert.Null(CatalogueJson.Parse(index).Generated);
        }

        // ── Entries ──────────────────────────────────────────────────────────

        [Fact]
        public void AGoodEntryIsKept()
        {
            var entry = CatalogueJson.Only(CatalogueJson.Entry());
            Assert.NotNull(entry);
            Assert.Equal(("example.midnight", "Midnight", "Someone", "A dark theme.", "1.0.0"), (entry!.Id, entry.Name, entry.Author, entry.Description, entry.Version));
            Assert.Empty(entry.Earlier);
            Assert.Empty(entry.Screenshots);
            Assert.Null(entry.Thumb);
            Assert.Null(entry.Changes);
            Assert.Null(entry.RequiresScarlett);
            Assert.False(entry.Sample);
        }

        [Theory]
        [InlineData("Example.midnight")]
        [InlineData("example")]
        [InlineData("example.")]
        [InlineData(".example")]
        [InlineData("example..midnight")]
        [InlineData("example.-midnight")]
        [InlineData("example.midnight-")]
        [InlineData("example.mid--night")]
        [InlineData("example.mid_night")]
        [InlineData("example.mid night")]
        [InlineData("example.midnïght")]
        public void AnEntryWithABadIdIsLeftOut(string id)
        {
            var entry = CatalogueJson.Entry();
            entry["id"] = id;
            Assert.Null(CatalogueJson.Only(entry));
        }

        [Fact]
        public void AnIdOfSixtyFourCharactersIsKeptAndLongerIsLeftOut()
        {
            string longest = "a." + new string('b', 62);
            Assert.NotNull(CatalogueJson.Only(CatalogueJson.Entry(id: longest)));
            Assert.Null(CatalogueJson.Only(CatalogueJson.Entry(id: longest + "b")));
            Assert.NotNull(CatalogueJson.Only(CatalogueJson.Entry(id: "a1-b2.c3-d4.e5")));
        }

        [Theory]
        [InlineData("1")]
        [InlineData("1.0.0.0.0")]
        [InlineData("1.0-beta")]
        [InlineData("v1.0")]
        [InlineData("1..0")]
        [InlineData("1.0.")]
        [InlineData("")]
        public void AnEntryWithABadVersionIsLeftOut(string version)
        {
            var entry = CatalogueJson.Entry();
            entry["version"] = version;
            Assert.Null(CatalogueJson.Only(entry));
        }

        [Fact]
        public void VersionsOfTwoToFourNumbersUpToFortyCharactersAreKept()
        {
            Assert.NotNull(CatalogueJson.Only(CatalogueJson.Entry(version: "1.0")));
            Assert.NotNull(CatalogueJson.Only(CatalogueJson.Entry(version: "1.2.3.4")));
            string forty = new string('1', 19) + "." + new string('2', 20);
            Assert.NotNull(CatalogueJson.Only(CatalogueJson.Entry(version: forty)));
            Assert.Null(CatalogueJson.Only(CatalogueJson.Entry(version: forty + "3")));
        }

        [Fact]
        public void AnEntryWithoutANameIsLeftOut()
        {
            var missing = CatalogueJson.Entry();
            missing.Remove("name");
            Assert.Null(CatalogueJson.Only(missing));
            var blank = CatalogueJson.Entry();
            blank["name"] = " \t\u0007 ";
            Assert.Null(CatalogueJson.Only(blank));
            var number = CatalogueJson.Entry();
            number["name"] = 5;
            Assert.Null(CatalogueJson.Only(number));
        }

        [Theory]
        [InlineData("http://eltarras.github.io/scarlett-catalogue/themes/a.b/1.0.0/a.b-1.0.0.scarlett-theme")]
        [InlineData("https://example.com/scarlett-catalogue/themes/a.b/1.0.0/a.b-1.0.0.scarlett-theme")]
        [InlineData("https://eltarras.github.io/scarlett-catalogue/../other/x.scarlett-theme")]
        [InlineData("https://eltarras.github.io/scarlett-catalogue/x.scarlett-theme?x=1")]
        public void AnEntryWhoseFileIsntAtTheCatalogueIsLeftOut(string url)
        {
            var entry = CatalogueJson.Entry();
            entry["file"]!["url"] = url;
            Assert.Null(CatalogueJson.Only(entry));
        }

        [Fact]
        public void AnEntryWithABadFileSizeIsLeftOut()
        {
            foreach (JsonNode size in new JsonNode[] { 0, -1, CatalogueRules.MaxThemeBytes + 1, 1.5, "100" })
            {
                var entry = CatalogueJson.Entry();
                entry["file"]!["size"] = size;
                Assert.Null(CatalogueJson.Only(entry));
            }
            var largest = CatalogueJson.Entry();
            largest["file"]!["size"] = CatalogueRules.MaxThemeBytes;
            Assert.Equal(CatalogueRules.MaxThemeBytes, CatalogueJson.Only(largest)!.File.Size);
            var missing = CatalogueJson.Entry();
            missing["file"]!.AsObject().Remove("size");
            Assert.Null(CatalogueJson.Only(missing));
        }

        [Theory]
        [InlineData("")]
        [InlineData("abc")]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
        public void AnEntryWithABadHashIsLeftOut(string hash)
        {
            var entry = CatalogueJson.Entry();
            entry["file"]!["sha256"] = hash;
            Assert.Null(CatalogueJson.Only(entry));
        }

        [Fact]
        public void HashesAreReadInLowerCaseAsTheStoreWritesThem()
        {
            var entry = CatalogueJson.Entry();
            string upper = new string('A', 32) + new string('f', 32);
            entry["file"]!["sha256"] = upper;
            entry["earlier"] = new JsonArray(new JsonObject { ["version"] = "0.9", ["sha256"] = upper });
            var read = CatalogueJson.Only(entry)!;
            Assert.Equal(upper.ToLowerInvariant(), read.File.Sha256);
            Assert.Equal(upper.ToLowerInvariant(), read.Earlier[0].Sha256);
            Assert.True(PackageFolders.IsHash(read.File.Sha256));
        }

        [Fact]
        public void ASecondEntryWithTheSameIdIsLeftOut()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1,
                CatalogueJson.Entry(version: "1.0.0"), CatalogueJson.Entry(id: "example.other"), CatalogueJson.Entry(version: "2.0.0")));
            Assert.Equal(new[] { ("example.midnight", "1.0.0"), ("example.other", "1.0.0") }, index.Themes.Select(t => (t.Id, t.Version)));
        }

        [Fact]
        public void EntriesOfOtherKindsAreIgnored()
        {
            var plugin = CatalogueJson.Entry(id: "example.plugin");
            plugin["kind"] = "plugin";
            var none = CatalogueJson.Entry(id: "example.none");
            none.Remove("kind");
            var index = CatalogueJson.Parse(CatalogueJson.Index(1, plugin, none, CatalogueJson.Entry(), new JsonArray(), "theme"));
            Assert.Equal("example.midnight", Assert.Single(index.Themes).Id);
        }

        [Fact]
        public void TextIsCleanedAndCutNotRejected()
        {
            var entry = CatalogueJson.Entry();
            entry["name"] = "  Mid\u0007night‮  ";
            entry["author"] = new string('a', 70);
            entry["description"] = "Line one\nline two " + new string('d', 600);
            var read = CatalogueJson.Only(entry)!;
            Assert.Equal("Mid night", read.Name);
            Assert.Equal(new string('a', 60), read.Author);
            Assert.StartsWith("Line one line two ", read.Description);
            Assert.Equal(500, read.Description!.Length);

            var longName = CatalogueJson.Entry();
            longName["name"] = new string('n', 100);
            longName["author"] = "\u0001\u0002";
            longName.Remove("description");
            var cut = CatalogueJson.Only(longName)!;
            Assert.Equal(80, cut.Name.Length);
            Assert.Null(cut.Author);
            Assert.Null(cut.Description);
        }

        [Fact]
        public void EarlierVersionsAreCappedAndBadOnesSkipped()
        {
            var entry = CatalogueJson.Entry();
            var earlier = new JsonArray
            {
                new JsonObject { ["version"] = "beta", ["sha256"] = HashA },
                new JsonObject { ["version"] = "0.8", ["sha256"] = "short" },
                "0.7",
            };
            for (int i = 0; i < 60; i++) earlier.Add(new JsonObject { ["version"] = $"0.{i}", ["sha256"] = HashB });
            entry["earlier"] = earlier;
            var read = CatalogueJson.Only(entry)!;
            // Fifty items are read, three of them bad.
            Assert.Equal(47, read.Earlier.Count);
            Assert.Equal("0.0", read.Earlier[0].Version);
        }

        [Fact]
        public void RequiresScarlettIsKeptOnlyAsTwoToFourNumbers()
        {
            foreach (var (value, expected) in new (JsonNode?, string?)[] { ("0.2.6", "0.2.6"), ("0.2", "0.2"), ("latest", null), ("1", null), ("0.2.6-beta", null), (3, null) })
            {
                var entry = CatalogueJson.Entry();
                entry["requires"] = new JsonObject { ["scarlett"] = value, ["api"] = 1 };
                Assert.Equal(expected, CatalogueJson.Only(entry)!.RequiresScarlett);
            }
        }

        [Fact]
        public void ChangesNeedThreeWholeNumbersInRange()
        {
            var good = CatalogueJson.Entry();
            good["changes"] = new JsonObject { ["screens"] = 1, ["templates"] = 2, ["values"] = 100000 };
            Assert.Equal(new CatalogueChanges(1, 2, 100000), CatalogueJson.Only(good)!.Changes);
            foreach (var bad in new[]
            {
                new JsonObject { ["screens"] = -1, ["templates"] = 2, ["values"] = 3 },
                new JsonObject { ["screens"] = 1, ["templates"] = 2, ["values"] = 100001 },
                new JsonObject { ["screens"] = 1, ["templates"] = 2 },
                new JsonObject { ["screens"] = 1, ["templates"] = 2.5, ["values"] = 3 },
            })
            {
                var entry = CatalogueJson.Entry();
                entry["changes"] = bad;
                Assert.Null(CatalogueJson.Only(entry)!.Changes);
            }
        }

        [Fact]
        public void BadPicturesAreSkippedAndScreenshotsCapped()
        {
            byte[] picture = { 1, 2, 3 };
            var entry = CatalogueJson.Entry();
            var badThumb = CatalogueJson.Picture(picture, "thumb.webp");
            badThumb["url"] = "https://example.com/thumb.webp";
            entry["thumb"] = badThumb;
            var shots = new JsonArray();
            var wide = CatalogueJson.Picture(picture, "wide.webp");
            wide["width"] = 10001;
            var flat = CatalogueJson.Picture(picture, "flat.webp");
            flat["height"] = 0;
            var unhashed = CatalogueJson.Picture(picture, "unhashed.webp");
            unhashed["sha256"] = "nope";
            shots.Add(wide);
            shots.Add(flat);
            shots.Add(unhashed);
            for (int i = 0; i < 7; i++) shots.Add(CatalogueJson.Picture(picture, $"{i}.webp"));
            entry["screenshots"] = shots;

            var read = CatalogueJson.Only(entry)!;
            Assert.Null(read.Thumb);
            Assert.Equal(5, read.Screenshots.Count);
            Assert.Equal(CatalogueRules.Origin + "shots/0.webp", read.Screenshots[0].Url);
            Assert.Equal((640, 400), (read.Screenshots[0].Width, read.Screenshots[0].Height));
        }

        [Fact]
        public void SampleIsTrueOnlyForTheLiteralTrue()
        {
            foreach (var (value, expected) in new (JsonNode?, bool)[] { (true, true), (false, false), ("true", false), (1, false) })
            {
                var entry = CatalogueJson.Entry();
                entry["sample"] = value;
                Assert.Equal(expected, CatalogueJson.Only(entry)!.Sample);
            }
        }

        [Fact]
        public void AtMostFiveThousandEntriesAreRead()
        {
            var entries = Enumerable.Range(0, 5001).Select(i => (JsonNode)CatalogueJson.Entry(id: $"example.t{i}")).ToArray();
            var index = CatalogueJson.Parse(CatalogueJson.Index(1, entries));
            Assert.Equal(5000, index.Themes.Count);
            Assert.Equal("example.t4999", index.Themes[^1].Id);
        }

        // ── Blocked ──────────────────────────────────────────────────────────

        [Fact]
        public void BlocksNeedExactlyOneOfAnIdOrAHash()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1).WithBlocks(
                CatalogueJson.Block(id: "example.bad"),
                CatalogueJson.Block(sha256: HashA.ToUpperInvariant()),
                CatalogueJson.Block(id: "example.both", sha256: HashB),
                CatalogueJson.Block(),
                CatalogueJson.Block(id: "Not An Id"),
                CatalogueJson.Block(sha256: "short"),
                new JsonObject { ["kind"] = "plugin", ["id"] = "example.plugin", ["reason"] = "malicious" },
                new JsonObject { ["id"] = "example.nokind" },
                "example.text"));
            Assert.Equal(2, index.Blocked.Count);
            Assert.Equal(("example.bad", (string?)null), (index.Blocked[0].Id, index.Blocked[0].Sha256));
            Assert.Equal(((string?)null, HashA), (index.Blocked[1].Id, index.Blocked[1].Sha256));
        }

        [Fact]
        public void BlockReasonsReadAsMaliciousWithdrawnOrElseBroken()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1).WithBlocks(
                CatalogueJson.Block(id: "example.a", reason: "malicious"),
                CatalogueJson.Block(id: "example.b", reason: "withdrawn"),
                CatalogueJson.Block(id: "example.c", reason: "broken"),
                CatalogueJson.Block(id: "example.d", reason: "Malicious"),
                CatalogueJson.Block(id: "example.e", reason: null)));
            Assert.Equal(new[] { BlockReason.Malicious, BlockReason.Withdrawn, BlockReason.Broken, BlockReason.Broken, BlockReason.Broken },
                index.Blocked.Select(b => b.Reason));
        }

        [Fact]
        public void BlockNotesAreCleanedAndCut()
        {
            var index = CatalogueJson.Parse(CatalogueJson.Index(1).WithBlocks(
                CatalogueJson.Block(id: "example.a", note: "Stops\u0000Home " + new string('x', 300)),
                CatalogueJson.Block(id: "example.b", note: "   ")));
            Assert.StartsWith("Stops Home ", index.Blocked[0].Note);
            Assert.Equal(200, index.Blocked[0].Note!.Length);
            Assert.Null(index.Blocked[1].Note);
        }

        [Fact]
        public void AtMostFiveThousandBlocksAreRead()
        {
            var index = CatalogueJson.Index(1);
            for (int i = 0; i < 5001; i++) index.WithBlocks(CatalogueJson.Block(id: $"example.b{i}"));
            Assert.Equal(5000, CatalogueJson.Parse(index).Blocked.Count);
        }
    }
}
