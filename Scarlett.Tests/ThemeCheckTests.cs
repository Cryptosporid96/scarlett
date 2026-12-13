using Scarlett.Layout;
using Scarlett.Authoring;
using Scarlett.Plugins;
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
    /// theme-check as the program runs it: the bundled themes check as Scarlett loads them, a theme's mistakes are
    /// reported by file and field in the validator's words, and packing holds the files theme.json names.
    /// </summary>
    public sealed class ThemeCheckTests
    {
        private static IPackageFiles? Official(string id) => PackageArchiveTests.Official(id);

        [Theory]
        [MemberData(nameof(ThemeSchemaTests.BundledThemes), MemberType = typeof(ThemeSchemaTests))]
        public void ABundledThemeChecksAsScarlettLoadsIt(string id)
        {
            string folder = ThemeSchemaTests.BundledFolder(id);
            var checkedByTool = ThemeCheck.CheckFolder(folder, Official);
            var loadedByScarlett = ThemeLoader.LoadAndValidate(new FolderPackageFiles(folder), Official);

            Assert.Equal(loadedByScarlett.Problems.Select(ThemeCheck.Line), checkedByTool.Problems.Select(ThemeCheck.Line));
            Assert.False(checkedByTool.HasErrors, string.Join("\n", checkedByTool.Problems.Select(ThemeCheck.Line)));
            Assert.Equal(id, checkedByTool.Theme!.Id);
            if (id == ThemeLoader.DefaultId) Assert.Equal("Scarlett Default (scarlett.default 1.0.0): no problems.", ThemeCheck.Summary(checkedByTool));
        }

        private const string Manifest =
            """{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "example.midnight", "name": "Midnight", "version": "1.0.0", "theme": "theme.json" }""";

        [Fact]
        public void MistakesAreReportedByFileAndField()
        {
            using var folder = new TemporaryFolder(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest,
                ["theme.json"] = """
                    { "apiVersion": 1, "colors": { "acent": "#E0313B", "surface": "dark" },
                      "templates": { "game-card": "templates/card.json" }, "layouts": { "home": "layouts/home.json" } }
                    """,
                ["templates/card.json"] = """{ "name": "game-card", "root": { "type": "text", "field": "art.cover" } }""",
                ["layouts/home.json"] = """
                    { "surface": "home", "variants": { "default": { "type": "stack", "children": [
                      { "type": "stak" },
                      { "type": "text", "feed": "home.gmes" },
                      { "type": "text", "text": "Hi", "colour": "accent" } ] } } }
                    """,
            });

            var result = ThemeCheck.CheckFolder(folder.Path, Official);
            var lines = result.Problems.Select(ThemeCheck.Line).ToList();

            Assert.True(result.HasErrors);
            AssertLine(lines, "theme.json: $.colors.acent: error: \"acent\" isn't a color token. Did you mean \"accent\"?");
            AssertLine(lines, "theme.json: $.colors.surface: error: A color token's value is \"#RRGGBB\" or \"#AARRGGBB\", not \"dark\".");
            AssertLine(lines, "templates/card.json: $.root.field: error: \"art.cover\" isn't text, so a text can't show it.");
            AssertLine(lines, "layouts/home.json: $.variants.default.children[0].type: error: \"stak\" isn't a node type. Did you mean \"stack\"?");
            AssertLine(lines, "layouts/home.json: $.variants.default.children[1].feed: error: \"home.gmes\" isn't a feed of home. Did you mean \"home.games\"?");
            AssertLine(lines, "layouts/home.json: $.variants.default.children[2].colour: warning: A \"text\" has no property \"colour\", so it is ignored.");
            // A home layout that carries none of Home's Required actions is an error too.
            AssertLine(lines, "layouts/home.json: $.variants.default: error: The Required action \"home.open\" isn't on any region of this variant, so the player can't use it. Bind it on a region the cursor can reach.");
            Assert.Matches(@"^Midnight \(example\.midnight 1\.0\.0\): \d+ errors, \d+ warnings?\.$", ThemeCheck.Summary(result));
        }

        /// <summary>Asserts a line starts as given: the rest is the validator's hint, which may name more.</summary>
        private static void AssertLine(List<string> lines, string start) =>
            Assert.True(lines.Any(l => l.StartsWith(start, StringComparison.Ordinal)), $"No line starts \"{start}\". The lines:\n{string.Join("\n", lines)}");

        [Fact]
        public void PackingHoldsTheNamedFilesAndTextFilesAndNothingElse()
        {
            using var folder = new TemporaryFolder(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest,
                ["theme.json"] = """{ "apiVersion": 1, "colors": { "accent": "#E0313B" }, "templates": { "game-card": "templates/card.json" } }""",
                ["templates/card.json"] = """{ "name": "game-card", "root": { "type": "text", "field": "title" } }""",
                ["templates/unused.json"] = """{ "name": "unused", "root": { "type": "spacer" } }""",
                ["README.md"] = "Midnight, a dark theme.",
                ["art/sketch.psd"] = "not a theme file",
                [".DS_Store"] = "",
            });
            var package = new FolderPackageFiles(folder.Path);
            var result = ThemeCheck.CheckFolder(folder.Path, Official);
            // A folder is held to an import's rules, so the file nothing names is said.
            Assert.Equal(new[] { "templates/unused.json: $: warning: Nothing in theme.json names this file, so Scarlett never uses it. Name it there, or leave it out of the theme." },
                result.Problems.Select(ThemeCheck.Line));

            var contents = ThemeCheck.Contents(folder.Path, result.Theme!);
            Assert.Equal(new[] { "README.md", "manifest.json", "templates/card.json", "theme.json" }, contents.Files);
            Assert.Equal(new[] { "art/sketch.psd", "templates/unused.json" }, contents.LeftOut.Select(l => l.Path));
            Assert.Empty(contents.Refused);

            string first = Path.Combine(folder.Path, "..", Guid.NewGuid().ToString("N") + ThemeCheck.Extension);
            string second = Path.Combine(folder.Path, "..", Guid.NewGuid().ToString("N") + ThemeCheck.Extension);
            try
            {
                var packed = ThemeCheck.Pack(package, contents.Files, first, Official);
                Assert.True(packed.Packed, packed.Failure ?? string.Join("\n", packed.Reopened!.Problems.Select(ThemeCheck.Line)));
                // What was written reopens clean through an import's checks.
                Assert.Empty(packed.Reopened!.Problems.Select(ThemeCheck.Line));
                using (var stream = File.OpenRead(first))
                    Assert.Empty(ThemeCheck.CheckArchive(stream, Official).Problems.Select(ThemeCheck.Line));
                Assert.True(ThemeCheck.Pack(package, contents.Files, second, Official).Packed);
                using (var zip = ZipFile.OpenRead(first))
                {
                    Assert.Equal(contents.Files, zip.Entries.Select(e => e.FullName));
                    using var reader = new StreamReader(zip.GetEntry("theme.json")!.Open());
                    Assert.Contains("#E0313B", reader.ReadToEnd());
                }
                // The same files give the same archive, byte for byte.
                Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
            }
            finally
            {
                File.Delete(first);
                File.Delete(second);
            }
        }

        [Fact]
        public void AFolderIsHeldToAnImportsRulesUnlessItIsOneOfScarlettsOwn()
        {
            using var folder = new TemporaryFolder(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest.Replace("example.midnight", "scarlett.midnight"),
                ["theme.json"] = """{ "apiVersion": 1 }""",
            });
            var lines = ThemeCheck.CheckFolder(folder.Path, Official).Problems.Select(ThemeCheck.Line).ToList();
            AssertLine(lines, "manifest.json: $.id: error: IDs starting \"scarlett.\" belong to Scarlett's own themes.");
        }

        [Fact]
        public void AnArchivesRefusalIsReportedAsOneLine()
        {
            var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, text) in new[] { ("manifest.json", Manifest), ("theme.json", """{ "apiVersion": 1 }"""), ("setup.exe", "MZ") })
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
            }
            memory.Position = 0;
            var result = ThemeCheck.CheckArchive(memory, Official);
            var line = Assert.Single(result.Problems.Select(ThemeCheck.Line));
            Assert.StartsWith("setup.exe: $: error: ", line);
            Assert.True(result.HasErrors);

            var garbage = ThemeCheck.CheckArchive(new MemoryStream(new byte[] { 1, 2, 3, 4 }), Official);
            Assert.StartsWith(PackageArchive.ArchiveLabel + ": $: error: ", Assert.Single(garbage.Problems.Select(ThemeCheck.Line)));
        }

        // ── Plugins ──────────────────────────────────────────────────────────

        private static string SampleFolder(string id) => Path.Combine(ThemeSchemaTests.RepoRoot(), "samples", "plugins", id);

        [Fact]
        public void TheSamplePluginChecksClean()
        {
            var check = PluginTool.CheckFolder(SampleFolder("session-timer"));
            Assert.Empty(check.Problems.Select(ThemeCheck.Line));
            Assert.Equal("Session Timer (example.session-timer 1.0.0): no problems.", PluginTool.Summary(check));
            Assert.True(check.Manifest!.Has(PluginPermissions.QuickAccessTab));
            Assert.Empty(check.Manifest.Network);
        }

        [Fact]
        public void TheStepTwoSampleChecksClean()
        {
            var check = PluginTool.CheckFolder(SampleFolder("recently-played"));
            Assert.Empty(check.Problems.Select(ThemeCheck.Line));
            foreach (var permission in new[] { PluginPermissions.SettingsPage, PluginPermissions.GameAction, PluginPermissions.HomeShelf,
                         PluginPermissions.LibraryCollection, PluginPermissions.LibraryRead })
                Assert.True(check.Manifest!.Has(permission), permission);
        }

        [Fact]
        public void APluginsCallsAreCheckedAgainstItsPermissions()
        {
            var manifest = PluginManifest.Parse(Encoding.UTF8.GetBytes(PluginPackageTests.Manifest(permissions: "[\"quickaccess.tab\", \"home.shelf\"]")),
                new List<LayoutProblem>())!;
            var problems = PluginTool.ApiUse("""
                scarlett.home.addShelf({ id: 'a', title: 'A', games: [] });
                scarlett.gameActions.add({ id: 'b', label: 'B', onRun: () => {} });
                scarlett.events.on('game.started', () => {});
                """, manifest);
            Assert.All(problems, p => Assert.Equal(ProblemSeverity.Warning, p.Severity));
            Assert.Equal(3, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains("scarlett.library.games()") || p.Message.Contains("the game.started event"));
            Assert.Contains(problems, p => p.Message.Contains("scarlett.gameActions.add()") && p.Message.Contains("\"game.action\""));
            Assert.Contains(problems, p => p.File == PluginManifest.FileName && p.Message.Contains("\"quickaccess.tab\""));
        }

        [Fact]
        public void PackingAPluginLeavesOutWhatItCantHoldAndGivesTheSameArchiveEachTime()
        {
            using var folder = new TemporaryFolder(new Dictionary<string, string>
            {
                ["manifest.json"] = PluginPackageTests.Manifest(),
                ["main.js"] = PluginPackageTests.Main,
                ["README.md"] = "A plugin.",
                ["art/sketch.psd"] = "not a plugin file",
                [".DS_Store"] = "",
            });
            var contents = PluginTool.Contents(folder.Path);
            Assert.Equal(new[] { "README.md", "main.js", "manifest.json" }, contents.Files);
            Assert.Equal(new[] { "art/sketch.psd" }, contents.LeftOut.Select(l => l.Path));
            var check = PluginTool.CheckFolder(folder.Path);
            Assert.False(check.HasErrors, string.Join("\n", check.Problems.Select(ThemeCheck.Line)));

            string first = Path.Combine(folder.Path, "..", Guid.NewGuid().ToString("N") + PluginPackage.Extension);
            string second = Path.Combine(folder.Path, "..", Guid.NewGuid().ToString("N") + PluginPackage.Extension);
            try
            {
                var (failure, reopened) = PluginTool.Pack(folder.Path, contents.Files, first);
                Assert.Null(failure);
                Assert.False(reopened!.HasErrors, string.Join("\n", reopened.Problems.Select(ThemeCheck.Line)));
                // The archive's payload is the folder's: what the author checked is what Scarlett approves.
                Assert.Equal(check.Hash, reopened.Hash);
                Assert.Null(PluginTool.Pack(folder.Path, contents.Files, second).Failure);
                Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
            }
            finally
            {
                File.Delete(first);
                File.Delete(second);
            }
        }

        [Fact]
        public void APluginWhoseScriptDoesntParseIsReportedAndNotPacked()
        {
            using var folder = new TemporaryFolder(new Dictionary<string, string>
            {
                ["manifest.json"] = PluginPackageTests.Manifest(),
                ["main.js"] = "scarlett.log(\"unclosed\";",
            });
            var check = PluginTool.CheckFolder(folder.Path);
            Assert.True(check.HasErrors);
            Assert.StartsWith("main.js: ", Assert.Single(check.Problems.Where(p => p.IsError).Select(ThemeCheck.Line)));
        }

        /// <summary>A theme folder written to the temporary folder for one test and deleted after it.</summary>
        private sealed class TemporaryFolder : IDisposable
        {
            public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "scarlett-theme-check-" + Guid.NewGuid().ToString("N"));

            public TemporaryFolder(Dictionary<string, string> files)
            {
                foreach (var (name, text) in files)
                {
                    string full = System.IO.Path.Combine(Path, name);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, text);
                }
            }

            public void Dispose() => Directory.Delete(Path, recursive: true);
        }
    }
}
