using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// How the cursor travels inside a <c>list</c> (docs/layout-renderer.md, choice 8): a list's own <c>cursor</c>, the
    /// theme's <c>listCursor</c> for the lists that don't say, inherited from its bases, and <c>glide</c> when nothing
    /// says; anything else is an error.
    /// </summary>
    public sealed class ListCursorTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static readonly TemplateFile Row = ParseTemplate();

        private static TemplateFile ParseTemplate()
        {
            var problems = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate("templates/row.json",
                """{ "name": "row", "root": { "type": "text", "field": "title" }, "states": {} }""", problems);
            Assert.Empty(problems);
            return template!;
        }

        private static LayoutFile Layout(string cursor)
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/home.json", $$"""
                { "surface": "home", "variants": { "default":
                  { "type": "list", "id": "games", "items": "home.games", "selected": "home.selected", "itemTemplate": "row"{{cursor}} } } }
                """, problems);
            Assert.Empty(problems);
            return layout!;
        }

        /// <summary>Whether the list glides, resolved in a theme whose lists glide or snap by default.</summary>
        private static bool Glides(string cursor, string themeDefault)
        {
            var problems = new List<LayoutProblem>();
            var plan = LayoutResolver.Resolve(Layout(cursor), LayoutFile.DefaultVariant, problems,
                new Dictionary<string, TemplateFile> { ["row"] = Row }, themeDefault);
            Assert.Empty(problems.Select(p => p.ToString()));
            return plan!.Find("games")!.Glides;
        }

        [Fact]
        public void AListThatDoesntSayFollowsTheThemeAndItsOwnWordWins()
        {
            Assert.True(Glides("", LayoutCatalog.Glide));
            Assert.False(Glides("", LayoutCatalog.Snap));
            Assert.True(Glides(""", "cursor": "glide" """, LayoutCatalog.Snap));
            Assert.False(Glides(""", "cursor": "snap" """, LayoutCatalog.Glide));
            // Left out altogether, the resolver's default is the design's: glide.
            var problems = new List<LayoutProblem>();
            var plan = LayoutResolver.Resolve(Layout(""), LayoutFile.DefaultVariant, problems, new Dictionary<string, TemplateFile> { ["row"] = Row });
            Assert.True(plan!.Find("games")!.Glides);
            // Nothing but a list glides.
            Assert.All(plan.Root.DescendantsAndSelf().Where(n => n.Type != "list"), n => Assert.False(n.Glides));
        }

        private static MemoryPackageFiles Package(string id, string themeExtra, string? baseId = null) => new(new Dictionary<string, string>
        {
            ["manifest.json"] = $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "{{id}}", "name": "Test", "version": "1.0.0", "theme": "theme.json" }""",
            ["theme.json"] = $$"""{ "apiVersion": 1{{(baseId != null ? $", \"base\": \"{baseId}\"" : "")}}{{themeExtra}} }""",
        });

        [Fact]
        public void TheThemeWideDefaultIsGlideAndIsInheritedFromABase()
        {
            // Scarlett Default doesn't say: glide.
            var scarlettDefault = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(scarlettDefault.Problems);
            Assert.Null(scarlettDefault.Theme!.Packages[0].Definition.ListCursor);
            Assert.Equal(LayoutCatalog.Glide, scarlettDefault.Theme.ListCursor);

            var snapping = Package("example.snap", """, "listCursor": "snap" """);
            var child = Package("example.child", "", "example.snap");
            var gliding = Package("example.glide", """, "listCursor": "glide" """, "example.snap");
            IPackageFiles? Packages(string id) => id switch
            {
                "example.snap" => snapping,
                _ => Find(id),
            };
            var snap = ThemeLoader.LoadAndValidate(snapping, Packages);
            Assert.Empty(snap.Problems.Select(p => p.ToString()));
            Assert.Equal(LayoutCatalog.Snap, snap.Theme!.Packages[0].Definition.ListCursor);
            Assert.Equal(LayoutCatalog.Snap, snap.Theme.ListCursor);
            // A theme that doesn't say takes its base's; one that says overrides it.
            Assert.Equal(LayoutCatalog.Snap, ThemeLoader.Load(child, Packages).Theme!.ListCursor);
            Assert.Equal(LayoutCatalog.Glide, ThemeLoader.Load(gliding, Packages).Theme!.ListCursor);
        }

        [Fact]
        public void AnyOtherWordIsAnError()
        {
            // On a list.
            var layout = Layout(""", "cursor": "slide" """);
            var problems = LayoutValidator.ValidateLayout(layout, LayoutCatalog.BuiltInTemplates.Append("row").ToList(), new[] { "row" });
            var problem = Assert.Single(problems, p => p.Path.EndsWith(".cursor", StringComparison.Ordinal));
            Assert.True(problem.IsError);

            // In theme.json.
            var loaded = ThemeLoader.LoadAndValidate(Package("example.slide", """, "listCursor": "slide" """), Find);
            problem = Assert.Single(loaded.Problems);
            Assert.True(problem.IsError);
            Assert.Equal(("theme.json", "$.listCursor"), (problem.File, problem.Path));

            // Not text at all: the parser says so, and the theme's lists glide.
            var parsed = new List<LayoutProblem>();
            var definition = LayoutParser.ParseTheme("theme.json", """{ "apiVersion": 1, "listCursor": 2 }""", parsed);
            Assert.Null(definition!.ListCursor);
            Assert.Contains(parsed, p => p.Path == "$.listCursor");
        }

        [Fact]
        public void TheDevelopmentThemesListGlidesAsTheDefaultSays()
        {
            var result = HomeLayout.BuildTheme(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Null(result.Theme!.Packages[0].Definition.ListCursor);
            Assert.Null(result.Theme.Layouts["home"].Variants["default"].DescendantsAndSelf().Single(n => n.Id == "games").Text("cursor"));
            Assert.True(result.Plan!.Find("games")!.Glides);
        }
    }
}
