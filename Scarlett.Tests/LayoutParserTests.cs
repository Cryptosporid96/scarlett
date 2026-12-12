using Scarlett.Layout;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LayoutParserTests
    {
        private const string File = "layouts/home.json";

        /// <summary>Whether a problem of that severity was reported at that path of the test file.</summary>
        internal static bool Has(IEnumerable<LayoutProblem> problems, string path, ProblemSeverity severity = ProblemSeverity.Error, string file = File) =>
            problems.Any(p => p.Severity == severity && p.Path == path && p.File == file);

        private static string Report(IEnumerable<LayoutProblem> problems) => string.Join("\n", problems);

        [Fact]
        public void AGoodLayoutIsReadIntoTheModel()
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, """
                {
                  "surface": "home",
                  "variants": {
                    "default": {
                      "type": "grid", "rows": ["*", "auto"], "margin": [24, 12],
                      "focus": { "start": "row" },
                      "children": [
                        { "type": "part", "name": "home.hero.buttons", "id": "hero", "row": 0, "align": "bottomLeft", "down": "row" },
                        { "type": "carousel", "id": "row", "row": 1, "columnSpan": 2, "items": "home.games", "activate": "home.open",
                          "up": ["resume", "hero"], "width": 300, "when": { "feed": "home.quick-resume.placement", "is": "Strip" } }
                      ]
                    },
                    "tv": { "type": "stack" }
                  }
                }
                """, problems);

            Assert.Empty(problems);
            Assert.NotNull(layout);
            Assert.Equal("home", layout!.Surface);
            Assert.Equal(new[] { "default", "tv" }, layout.Variants.Keys.OrderBy(k => k));

            var root = layout.Variants["default"];
            Assert.Equal("grid", root.Type);
            Assert.Equal(File, root.File);
            Assert.Equal("$.variants.default", root.Path);
            Assert.Equal("row", root.FocusStart);
            Assert.Equal(new[] { "*", "auto" }, root.Properties["rows"].Items.Select(i => i.Text));
            Assert.Equal(new[] { 24.0, 12.0 }, root.Placement.Margin!.Items.Select(i => i.Number));
            Assert.Equal(2, root.Children.Count);

            var hero = root.Children[0];
            Assert.Equal(("part", "home.hero.buttons", "hero"), (hero.Type, hero.Name, hero.Id));
            Assert.Equal(0, hero.Placement.Row);
            Assert.Equal("bottomLeft", hero.Placement.Align);
            Assert.Equal(new[] { "row" }, hero.Moves["down"].Select(t => t.Id));
            Assert.Equal("$.variants.default.children[0]", hero.Path);

            var row = root.Children[1];
            Assert.Equal(1, row.Placement.Row);
            Assert.Equal(2, row.Placement.ColumnSpan);
            Assert.Equal(300, row.Placement.Width!.Number);
            Assert.Equal(new[] { "resume", "hero" }, row.Moves["up"].Select(t => t.Id));
            Assert.Equal("home.games", row.Text("items"));
            Assert.Equal("home.open", row.Text("activate"));
            Assert.Equal("home.quick-resume.placement", row.When!.Feed);
            Assert.Equal("Strip", row.When.Is!.Text);
            Assert.Equal("$.variants.default.children[1].when", row.When.Path);
            Assert.False(row.Properties.ContainsKey("up"));
        }

        [Fact]
        public void AGoodTemplateIsReadIntoTheModel()
        {
            var problems = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate("templates/game-list-row.json", """
                {
                  "name": "game-list-row",
                  "root": { "type": "stack", "orientation": "horizontal", "children": [
                    { "type": "image", "field": "art.cover", "width": 48 },
                    { "type": "text", "id": "title", "field": "title", "size": "body", "color": "textSecondary" } ] },
                  "states": {
                    "focused": { "duration": "durationFast", "set": { "title": { "color": "accent" } } }
                  }
                }
                """, problems);

            Assert.Empty(problems);
            Assert.Equal("game-list-row", template!.Name);
            Assert.Equal("stack", template.Root!.Type);
            Assert.Equal("title", template.Root.Children[1].Id);
            var focused = template.States["focused"];
            Assert.Equal("durationFast", focused.Duration!.Text);
            var change = Assert.Single(focused.Changes);
            Assert.Equal(("title", "color", "accent"), (change.Target, change.Property, change.Value.Text));
            Assert.Equal("$.states.focused.set.title.color", change.Path);
        }

        [Fact]
        public void AGoodThemeDefinitionIsReadIntoTheModel()
        {
            var problems = new List<LayoutProblem>();
            var theme = LayoutParser.ParseTheme("theme.json", """
                {
                  "apiVersion": 1,
                  "base": "scarlett.default",
                  "colors": { "accent": "#E0313B" },
                  "type": { "body": 15 },
                  "templates": { "home-tile": "builtIn", "game-list-row": "templates/game-list-row.json" },
                  "layouts": { "home": "layouts/home.json" }
                }
                """, problems);

            Assert.Empty(problems);
            Assert.Equal(1, theme!.ApiVersion);
            Assert.Equal("scarlett.default", theme.Base);
            Assert.Equal("#E0313B", theme.Tokens["colors"]["accent"].Text);
            Assert.Equal(15, theme.Tokens["type"]["body"].Number);
            Assert.Equal(ThemeDefinition.BuiltIn, theme.Templates["home-tile"]);
            Assert.Equal("templates/game-list-row.json", theme.Templates["game-list-row"]);
            Assert.Equal("layouts/home.json", theme.Layouts["home"]);
        }

        [Fact]
        public void AGoodManifestIsReadIntoTheModel()
        {
            var problems = new List<LayoutProblem>();
            var manifest = LayoutParser.ParseManifest("manifest.json", """
                { "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "example.midnight", "name": "Midnight",
                  "version": "1.0.0", "theme": "theme.json" }
                """, problems);

            Assert.Empty(problems);
            Assert.Equal(1, manifest!.SchemaVersion);
            Assert.Equal("theme", manifest.Kind);
            Assert.Equal(1, manifest.ApiVersion);
            Assert.Equal(("example.midnight", "Midnight", "1.0.0", "theme.json"), (manifest.Id, manifest.Name, manifest.Version, manifest.Theme));
        }

        [Fact]
        public void TheAuthorAndDescriptionAreReadAsPlainTextAndNeverRejectTheTheme()
        {
            var problems = new List<LayoutProblem>();
            var manifest = LayoutParser.ParseManifest("manifest.json", """
                { "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "example.midnight", "name": "Midnight",
                  "version": "1.0.0", "theme": "theme.json", "author": "  Ada‮\tLovelace\n ", "description": "Dark\r\n\r\nand calm." }
                """, problems);

            Assert.Empty(problems);
            Assert.Equal("Ada Lovelace", manifest!.Author);
            Assert.Equal("Dark and calm.", manifest.Description);

            manifest = LayoutParser.ParseManifest("manifest.json", $$"""
                { "author": 5, "description": "{{new string('x', PackageManifest.MaxDescriptionLength + 10)}}" }
                """, problems);
            Assert.Null(manifest!.Author);
            Assert.Equal(PackageManifest.MaxDescriptionLength, manifest.Description!.Length);
            Assert.Equal(2, problems.Count);
            Assert.All(problems, p => Assert.False(p.IsError));
            Assert.True(Has(problems, "$.author", ProblemSeverity.Warning, "manifest.json"), Report(problems));
            Assert.True(Has(problems, "$.description", ProblemSeverity.Warning, "manifest.json"), Report(problems));

            Assert.Null(PackageManifest.DisplayText(" ⁦⁩ \n"));
            Assert.Equal("a\U0001F600", PackageManifest.Cut("a\U0001F600b", 3));
            Assert.Equal("a", PackageManifest.Cut("a\U0001F600b", 2));
        }

        [Fact]
        public void MalformedJsonIsAProblemNotAnException()
        {
            var problems = new List<LayoutProblem>();
            Assert.Null(LayoutParser.ParseLayout(File, "{ \"surface\": \"home\", \"variants\": { ", problems));
            var problem = Assert.Single(problems);
            Assert.True(problem.IsError);
            Assert.Equal(File, problem.File);
            Assert.StartsWith("$", problem.Path);

            problems.Clear();
            Assert.Null(LayoutParser.ParseTheme("theme.json", "not json at all", problems));
            Assert.Equal("theme.json", Assert.Single(problems).File);

            problems.Clear();
            Assert.Null(LayoutParser.ParseManifest("manifest.json", "[1, 2]", problems));
            Assert.True(Has(problems, "$", file: "manifest.json"), Report(problems));
        }

        [Fact]
        public void ValuesOfTheWrongKindAreReportedWhereTheyAre()
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, """
                {
                  "surface": 7,
                  "variants": {
                    "default": { "type": "grid", "row": "one", "rowSpan": 0, "id": 5, "up": 3, "down": [], "when": "home.hero",
                      "focus": { "start": true }, "children": [ { "type": 4 }, "text", { "type": "stack", "children": {} } ] }
                  }
                }
                """, problems);

            Assert.Null(layout); // no surface it can use
            foreach (var path in new[]
            {
                "$.surface", "$.variants.default.row", "$.variants.default.rowSpan", "$.variants.default.id", "$.variants.default.up",
                "$.variants.default.down", "$.variants.default.when", "$.variants.default.focus.start", "$.variants.default.children[0].type",
                "$.variants.default.children[1]", "$.variants.default.children[2].children",
            })
                Assert.True(Has(problems, path), $"Expected a problem at {path}:\n{Report(problems)}");
        }

        [Fact]
        public void ANodeWithoutATypeIsLeftOutAndTheRestIsKept()
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, """
                { "surface": "home", "variants": { "default": { "type": "stack", "children": [ { "id": "lost" }, { "type": "spacer" } ] } } }
                """, problems);

            Assert.True(Has(problems, "$.variants.default.children[0].type"), Report(problems));
            Assert.Equal("spacer", Assert.Single(layout!.Variants["default"].Children).Type);
        }

        [Fact]
        public void ANameGivenTwiceIsReportedAndTheLaterOneIsUsed()
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, """
                { "surface": "home", "variants": { "default": { "type": "stack", "id": "a", "id": "b" } } }
                """, problems);

            Assert.True(Has(problems, "$.variants.default.id"), Report(problems));
            Assert.Equal("b", layout!.Variants["default"].Id);
        }

        [Fact]
        public void JsonNestedTooDeeplyIsAProblemNotAnException()
        {
            int depth = LayoutLimits.MaxJsonDepth + 10;
            string json = "{ \"surface\": \"home\", \"variants\": { \"default\": { \"type\": \"text\", \"text\": "
                + new string('[', depth) + new string(']', depth) + " } } }";
            var problems = new List<LayoutProblem>();

            Assert.Null(LayoutParser.ParseLayout(File, json, problems));
            var problem = Assert.Single(problems);
            Assert.True(problem.IsError);
            Assert.Equal(File, problem.File);
        }

        [Fact]
        public void AFileThatIsTooLargeIsNotRead()
        {
            var big = new StringBuilder("{ \"surface\": \"home\", \"variants\": { \"default\": { \"type\": \"text\", \"text\": \"");
            big.Append('x', LayoutLimits.MaxFileBytes);
            big.Append("\" } } }");
            var problems = new List<LayoutProblem>();

            Assert.Null(LayoutParser.ParseLayout(File, big.ToString(), problems));
            Assert.True(Has(problems, "$"), Report(problems));
        }

        [Fact]
        public void AByteOrderMarkIsAllowed()
        {
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("""{ "surface": "home", "variants": {} }""")).ToArray();
            var problems = new List<LayoutProblem>();

            Assert.Equal("home", LayoutParser.ParseLayout(File, bytes, problems)!.Surface);
            Assert.Empty(problems);
        }
    
        [Fact]
        public void AMovesTargetCanAskAWhenAndBIsTheMoveBack()
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, """
                { "surface": "home", "variants": { "default": { "type": "layer",
                  "focus": { "start": "row", "enter": { "down": [ { "id": "hero", "when": { "feed": "home.hero" } }, "row" ] } },
                  "children": [
                    { "type": "part", "name": "home.hero.buttons", "id": "hero", "back": "row" },
                    { "type": "carousel", "id": "row", "up": { "id": "hero", "when": { "feed": "home.on-game", "not": true } } } ] } } }
                """, problems);
            Assert.Empty(problems);
            var root = layout!.Variants["default"];
            Assert.Equal("row", root.FocusStart);
            var enter = root.FocusEnter["down"];
            Assert.Equal(new[] { "hero", "row" }, enter.Select(t => t.Id));
            Assert.Equal("home.hero", enter[0].When!.Feed);
            Assert.Null(enter[1].When);
            Assert.Equal(new[] { "row" }, root.Children[0].Moves["back"].Select(t => t.Id));
            var up = Assert.Single(root.Children[1].Moves["up"]);
            Assert.Equal(("hero", "home.on-game", true), (up.Id, up.When!.Feed, up.When.Not));
            Assert.Equal("$.variants.default.children[1].up.when", up.When.Path);
        }

        [Fact]
        public void ATargetWithoutAnIdOrWithAnUnknownFieldIsReported()
        {
            var problems = new List<LayoutProblem>();
            LayoutParser.ParseLayout(File, """
                { "surface": "home", "variants": { "default": { "type": "layer", "focus": { "start": "row", "later": 1 }, "children": [
                    { "type": "carousel", "id": "row", "up": [ { "when": { "feed": "home.hero" } }, { "id": "hero", "speed": 2 } ] } ] } } }
                """, problems);
            Assert.True(Has(problems, "$.variants.default.children[0].up[0].id"), Report(problems));
            Assert.True(Has(problems, "$.variants.default.children[0].up[1].speed", ProblemSeverity.Warning), Report(problems));
            Assert.True(Has(problems, "$.variants.default.focus.later", ProblemSeverity.Warning), Report(problems));
        }
}
}
