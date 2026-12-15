using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>A theme package held in memory, which notes every path asked of it.</summary>
    internal sealed class MemoryPackageFiles : IPackageFiles
    {
        private readonly Dictionary<string, string> _files;
        public readonly List<string> Asked = new();

        public MemoryPackageFiles(Dictionary<string, string> files) => _files = files;

        public PackageRead TryRead(string relativePath, int maxBytes, out byte[] bytes)
        {
            Asked.Add(relativePath);
            bytes = Array.Empty<byte>();
            if (!_files.TryGetValue(relativePath, out var text)) return PackageRead.Missing;
            bytes = Encoding.UTF8.GetBytes(text);
            return bytes.Length > maxBytes ? PackageRead.TooLarge : PackageRead.Ok;
        }
    }

    public sealed class ThemeLoaderTests
    {
        private static string Manifest(string id, string name) =>
            $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "{{id}}", "name": "{{name}}", "version": "1.0.0", "theme": "theme.json" }""";

        private const string HomeLayout = """
            { "surface": "home", "variants": { "default": { "type": "grid", "focus": { "start": "row" }, "children": [
              { "type": "part", "name": "home.hero.buttons", "id": "hero", "down": "row" },
              { "type": "carousel", "id": "row", "items": "home.games", "previous": "home.previous", "next": "home.next",
                "activate": "home.open", "x": "home.close", "y": "home.suspend", "tile": "home-tile", "up": "hero" } ] } } }
            """;

        /// <summary>A small Scarlett Default: Home's layout, the built-in templates and one token.</summary>
        private static MemoryPackageFiles Default() => new(new Dictionary<string, string>
        {
            ["manifest.json"] = Manifest("scarlett.default", "Scarlett Default"),
            ["theme.json"] = """
                { "apiVersion": 1, "colors": { "accent": "#84E08C", "surface": "#1C1C1C" },
                  "templates": { "home-tile": "builtIn", "game-card": "builtIn" }, "layouts": { "home": "layouts/home.json" } }
                """,
            ["layouts/home.json"] = HomeLayout,
        });

        private static ThemeLoadResult Load(MemoryPackageFiles package, MemoryPackageFiles? defaults = null)
        {
            defaults ??= Default();
            return ThemeLoader.LoadAndValidate(package, id => id == ThemeLoader.DefaultId ? defaults : null);
        }

        [Fact]
        public void AThemeInheritsWhatItDoesNotDefineFromItsBase()
        {
            var midnight = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.midnight", "Midnight"),
                // No base named: every theme builds on Scarlett Default.
                ["theme.json"] = """
                    { "apiVersion": 1, "colors": { "accent": "#E0313B" }, "templates": { "game-card": "templates/card.json" } }
                    """,
                ["templates/card.json"] = """{ "name": "game-card", "root": { "type": "text", "field": "title" } }""",
            });

            var result = Load(midnight);

            Assert.Empty(result.Problems);
            var theme = result.Theme!;
            Assert.Equal("example.midnight", theme.Id);
            Assert.Equal(new[] { "example.midnight", "scarlett.default" }, theme.Packages.Select(p => p.Manifest.Id));
            // Home's layout is Scarlett Default's, named under its ID in problems.
            Assert.Equal("scarlett.default/layouts/home.json", theme.Layouts["home"].File);
            // Its own accent wins; the surface color comes from the base.
            Assert.Equal("#E0313B", theme.Tokens["colors"]["accent"].Text);
            Assert.Equal("#1C1C1C", theme.Tokens["colors"]["surface"].Text);
            // Its own game card replaces the built-in one; the Home tile stays built in.
            Assert.Equal("templates/card.json", theme.Templates["game-card"].File);
            Assert.DoesNotContain("game-card", theme.BuiltInTemplates);
            Assert.Contains("home-tile", theme.BuiltInTemplates);
        }

        [Fact]
        public void AThirdPartyThemeCanOverrideTheHomeGlow()
        {
            var glowTheme = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.glow", "Glow Theme"),
                ["theme.json"] = """{ "apiVersion": 1, "base": "scarlett.default", "measures": { "homeRow.glow": 0.7 } }""",
            });

            var result = ThemeLoader.LoadAndValidate(glowTheme, PackageArchiveTests.Official);

            Assert.Empty(result.Problems);
            Assert.Equal(0.7, result.Theme!.Tokens["measures"]["homeRow.glow"].Number);
        }

        [Fact]
        public void ALayoutOfItsOwnReplacesTheBases()
        {
            var midnight = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.midnight", "Midnight"),
                ["theme.json"] = """{ "apiVersion": 1, "base": "scarlett.default", "layouts": { "home": "layouts/home.json" } }""",
                ["layouts/home.json"] = HomeLayout,
            });

            var result = Load(midnight);

            Assert.Empty(result.Problems);
            Assert.Equal("layouts/home.json", result.Theme!.Layouts["home"].File);
        }

        [Fact]
        public void AnOverriddenHomeLayoutKeepsTheBuiltInHomeTileControl()
        {
            var theme = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.home", "Home Theme"),
                ["theme.json"] = """
                    { "apiVersion": 1, "base": "scarlett.default", "templates": { "home-tile": "builtIn" },
                      "layouts": { "home": "layouts/home.json" } }
                    """,
                ["layouts/home.json"] = HomeLayout,
            });

            var loaded = Load(theme);
            var resolved = Scarlett.Layout.HomeLayout.ResolveTheme(loaded);

            Assert.Empty(resolved.Problems);
            var row = resolved.Plan!.Find("row")!;
            Assert.Equal("home.games", row.Binds["items"]);
            Assert.Equal("home-tile", row.NativeTemplate);
            Assert.Empty(resolved.Plan.Templates);
            Assert.True(Scarlett.Layout.HomeLayout.HasNativeRow(resolved.Plan));
        }

        [Fact]
        public void AMissingFileIsAProblemAndTheRestStillLoads()
        {
            var midnight = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.midnight", "Midnight"),
                ["theme.json"] = """{ "apiVersion": 1, "layouts": { "home": "layouts/home.json", "library": "layouts/library.json" } }""",
                ["layouts/home.json"] = HomeLayout,
            });

            var result = Load(midnight);

            var problem = Assert.Single(result.Problems);
            Assert.Equal(("theme.json", "$.layouts.library"), (problem.File, problem.Path));
            Assert.Equal("layouts/home.json", result.Theme!.Layouts["home"].File);
            Assert.False(result.Theme.Layouts.ContainsKey("library"));
        }

        [Fact]
        public void APackageWithoutAManifestDoesNotLoad()
        {
            var result = Load(new MemoryPackageFiles(new Dictionary<string, string> { ["theme.json"] = "{}" }));
            Assert.Null(result.Theme);
            Assert.Equal("manifest.json", Assert.Single(result.Problems).File);
        }

        [Fact]
        public void AMissingBaseIsAProblem()
        {
            var midnight = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.midnight", "Midnight"),
                ["theme.json"] = """{ "apiVersion": 1, "base": "example.dusk" }""",
            });

            var result = Load(midnight);

            Assert.Equal(("theme.json", "$.base"), (Assert.Single(result.Problems).File, result.Problems[0].Path));
            Assert.Equal("example.midnight", Assert.Single(result.Theme!.Packages).Manifest.Id);
        }

        [Theory]
        [InlineData("../layouts/home.json")]
        [InlineData("layouts/../../home.json")]
        [InlineData("/layouts/home.json")]
        [InlineData("C:/layouts/home.json")]
        [InlineData("layouts\\home.json")]
        [InlineData("./layouts/home.json")]
        [InlineData("layouts//home.json")]
        public void APathThatLeavesThePackageIsRefusedWithoutReadingIt(string path)
        {
            var midnight = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.midnight", "Midnight"),
                ["theme.json"] = $$"""{ "apiVersion": 1, "layouts": { "home": {{System.Text.Json.JsonSerializer.Serialize(path)}} } }""",
            });

            var result = Load(midnight);

            var problem = Assert.Single(result.Problems);
            Assert.Equal(("theme.json", "$.layouts.home"), (problem.File, problem.Path));
            Assert.DoesNotContain(path, midnight.Asked);
            // Home falls back to Scarlett Default's layout.
            Assert.Equal("scarlett.default/layouts/home.json", result.Theme!.Layouts["home"].File);
        }

        [Fact]
        public void AFolderPackageRefusesPathsThatLeaveIt()
        {
            var folder = new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder());
            Assert.Equal(PackageRead.Ok, folder.TryRead("manifest.json", LayoutLimits.MaxFileBytes, out var manifest));
            Assert.NotEmpty(manifest);
            Assert.Equal(PackageRead.Refused, folder.TryRead("../scarlett.default/manifest.json", LayoutLimits.MaxFileBytes, out _));
            Assert.Equal(PackageRead.Missing, folder.TryRead("layouts/nothing.json", LayoutLimits.MaxFileBytes, out _));
            Assert.Equal(PackageRead.TooLarge, folder.TryRead("manifest.json", 8, out _));
            Assert.True(Directory.Exists(LayoutCatalogTests.DefaultPackageFolder()));
        }
    }
}
