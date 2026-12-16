using Scarlett.Layout;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LayoutValidatorTests
    {
        private const string File = "layouts/test.json";

        /// <summary>Parses a layout written in the test (with no parse problems) and validates it with the built-in templates.</summary>
        private static List<LayoutProblem> Validate(string json)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, json, parsed);
            Assert.Empty(parsed);
            return LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
        }

        /// <summary>A Home layout whose default variant is <paramref name="variant"/>.</summary>
        private static List<LayoutProblem> Home(string variant) =>
            Validate($$"""{ "surface": "home", "variants": { "default": {{variant}} } }""");

        /// <summary>The row and the hero's buttons, linked both ways: every always-Required Home action is reachable.</summary>
        private const string Row = """
            { "type": "carousel", "id": "row", "row": 1, "items": "home.games", "previous": "home.previous", "next": "home.next",
              "activate": "home.open", "x": "home.close", "y": "home.suspend", "tile": "home-tile", "up": "hero" }
            """;

        private const string Hero = """{ "type": "part", "name": "home.hero.buttons", "id": "hero", "down": "row" }""";

        private static string Grid(params string[] children) =>
            $$"""{ "type": "grid", "rows": ["*", "auto"], "focus": { "start": "row" }, "children": [ {{string.Join(", ", children)}} ] }""";

        private static void AssertOnly(List<LayoutProblem> problems, string path, ProblemSeverity severity = ProblemSeverity.Error)
        {
            Assert.True(Has(problems, path, severity), $"Expected a {severity} at {path}:\n{string.Join("\n", problems)}");
            Assert.All(problems, p => Assert.Equal(path, p.Path));
        }

        [Fact]
        public void AGoodLayoutHasNoProblems()
        {
            Assert.Empty(Home(Grid(Hero, Row)));
        }

        [Fact]
        public void AnUnknownNodeTypeIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "grdi" }""")), "$.variants.default.children[2].type");
        }

        [Fact]
        public void APartOfAnotherSurfaceOrNoSurfaceIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "part", "name": "shell.power" }""")), "$.variants.default.children[2].name");
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "part", "name": "home.hero.nothing" }""")), "$.variants.default.children[2].name");
        }

        [Fact]
        public void AnUnknownSurfaceIsAnError()
        {
            var problems = Validate("""{ "surface": "kitchen", "variants": { "default": { "type": "stack" } } }""");
            AssertOnly(problems, "$.surface");
        }

        [Fact]
        public void AnUnknownFeedIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "text", "feed": "home.weather" }""")), "$.variants.default.children[2].feed");
        }

        [Fact]
        public void AnUnknownActionIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row.Replace("\"x\": \"home.close\"", "\"x\": \"library.open\""))),
                "$.variants.default.children[1].x");
        }

        [Fact]
        public void AnUnknownTemplateIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row.Replace("home-tile", "poster-tile"))), "$.variants.default.children[1].tile");
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "template", "name": "game-details-pane", "data": "home.hero" }""")),
                "$.variants.default.children[2].name");
        }

        [Fact]
        public void AnUnknownTokenOrOneOfAnotherKindIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "text", "color": "accentBright" }""")), "$.variants.default.children[2].color");
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "text", "size": "accent" }""")), "$.variants.default.children[2].size");
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "spacer", "margin": ["homeRow.rowLeft", "home.margin"] }""")),
                "$.variants.default.children[2].margin[1]");
        }

        [Fact]
        public void TokensAndLiteralsOfTheRightKindAreAccepted()
        {
            Assert.Empty(Home(Grid(Hero, Row,
                """{ "type": "text", "row": 0, "color": "#CCFFFFFF", "size": "titleLarge", "weight": "semiBold", "margin": [8, "homeRow.rowLeft", 8, 0] }""",
                """{ "type": "shape", "fill": "surface", "radius": "radiusMedium", "width": "homeRow.focusHeight" }""")));
        }

        [Fact]
        public void ChildrenUnderANodeThatHoldsNoneAreAnError()
        {
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "text", "children": [ { "type": "spacer" } ] }""")),
                "$.variants.default.children[2].children");
        }

        [Fact]
        public void ADuplicateIdInAVariantIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "spacer", "id": "row" }""")), "$.variants.default.children[2].id");
        }

        [Fact]
        public void AMoveToNoNodeOrToOneThatTakesNoCursorIsAnError()
        {
            AssertOnly(Home(Grid(Hero.Replace("\"down\": \"row\"", "\"down\": [\"strip\", \"row\"]"), Row)), "$.variants.default.children[0].down[0]");
            AssertOnly(Home(Grid(Hero.Replace("\"down\": \"row\"", "\"down\": [\"label\", \"row\"]"), Row,
                """{ "type": "part", "name": "home.jumpLabel", "id": "label" }""")), "$.variants.default.children[0].down[0]");
        }

        [Fact]
        public void AFocusStartAtNoNodeOrAtOneThatTakesNoCursorIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row).Replace("\"start\": \"row\"", "\"start\": \"rwo\"")), "$.variants.default.focus.start");
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "text", "id": "label" }""").Replace("\"start\": \"row\"", "\"start\": \"label\"")),
                "$.variants.default.focus.start");
        }

        [Fact]
        public void AWhenOnAnUnknownFeedIsAnError()
        {
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "spacer", "when": { "feed": "home.quick-resume.place", "is": "Strip" } }""")),
                "$.variants.default.children[2].when.feed");
        }

        [Fact]
        public void AMissingDefaultVariantIsAnError()
        {
            var problems = Validate($$"""{ "surface": "home", "variants": { "tv": {{Grid(Hero, Row)}} } }""");
            AssertOnly(problems, "$.variants");
        }

        [Fact]
        public void ARequiredActionNoReachableRegionCarriesIsAnError()
        {
            // Without the hero's buttons nothing opens the Library.
            var problems = Home(Grid(Row.Replace(", \"up\": \"hero\"", "")));
            AssertOnly(problems, "$.variants.default");
            Assert.Contains("home.library", Assert.Single(problems).Message);

            // The hero's buttons are there, but no move leads to them from the row.
            problems = Home(Grid(Hero, Row.Replace(", \"up\": \"hero\"", "")));
            AssertOnly(problems, "$.variants.default");
            Assert.Contains("home.library", Assert.Single(problems).Message);
        }

        [Theory]
        [InlineData("home.quickResume.strip")]
        [InlineData("home.quickResume.dock")]
        public void QuickResumesActionsAreRequiredOnlyWithEitherOfItsParts(string part)
        {
            // Without the strip or the panel, nothing of Quick Resume's is required.
            Assert.Empty(Home(Grid(Hero, Row)));

            // With either but out of the cursor's way, each of its Required actions is missing.
            var problems = Home(Grid(Hero, Row, $$"""{ "type": "part", "name": "{{part}}", "id": "resume" }"""));
            Assert.All(problems, p => Assert.Equal("$.variants.default", p.Path));
            Assert.Equal(
                new[] { "home.quick-resume.close", "home.quick-resume.next", "home.quick-resume.open", "home.quick-resume.previous" },
                problems.Select(p => p.Message.Split('"')[1]).OrderBy(id => id));
            Assert.All(problems, p => Assert.Contains("home.quickResume.strip or home.quickResume.dock", p.Message));

            // Linked in, it carries them itself.
            Assert.Empty(Home(Grid(Hero.Replace("\"down\": \"row\"", "\"down\": [\"resume\", \"row\"]"), Row,
                $$"""{ "type": "part", "name": "{{part}}", "id": "resume", "up": "hero", "down": "row" }""")));
        }

        [Fact]
        public void ACarouselOnHomesGamesIsHomesOwnRow()
        {
            // Home's row, as the default layout writes it, is fine.
            Assert.Empty(Home(Grid(Hero, Row)));

            // Another action or template, or a property not available on the row yet, is an error at that property.
            AssertOnly(Home(Grid(Hero, Row.Replace("\"y\": \"home.suspend\"", "\"y\": \"home.quick-resume.close\""))), "$.variants.default.children[1].y");
            AssertOnly(Home(Grid(Hero, Row.Replace("\"tile\"", "\"focusScale\": 1.1, \"tile\""))), "$.variants.default.children[1].focusScale");
            AssertOnly(Home(Grid(Hero, Row.Replace("\"tile\"", "\"spacing\": 8, \"tile\""))), "$.variants.default.children[1].spacing");
            AssertOnly(Home(Grid(Hero, Row.Replace("\"tile\": \"home-tile\"", "\"tile\": \"game-card\""))), "$.variants.default.children[1].tile");
            Assert.Empty(Home(Grid(Hero, Row.Replace("\"tile\"", "\"tileAlign\": \"bottom\", \"tile\""))));
            Assert.Empty(Home(Grid(Hero, Row.Replace("\"tile\"", "\"tileAlign\": \"top\", \"tile\""))));
            AssertOnly(Home(Grid(Hero, Row.Replace("\"tile\"", "\"tileAlign\": \"middle\", \"tile\""))), "$.variants.default.children[1].tileAlign");

            // On another feed of items it is drawn from a template, so Home's built-in tile can't be its tile
            // (LayoutCarouselTests holds the rest). It follows that feed's pick, so its previous and next run.
            AssertOnly(Home(Grid(Hero, Row.Replace("\"home.games\"", "\"home.quick-resume\", \"selected\": \"home.quick-resume.selected\""))),
                "$.variants.default.children[1].tile");
            var otherCarousel = Home(Grid(Hero, Row.Replace("\"home.games\"", "\"home.quick-resume\", \"selected\": \"home.quick-resume.selected\"")
                .Replace("\"tile\"", "\"tileAlign\": \"top\", \"tile\"")));
            Assert.Contains(otherCarousel, p => p.Path == "$.variants.default.children[1].tileAlign");

            // A surface with no feed of items has nothing a carousel can draw, and says so.
            var problems = Validate("""
                { "surface": "settings", "variants": { "default": { "type": "carousel", "items": "settings.categories" } } }
                """);
            Assert.True(Has(problems, "$.variants.default.items"), string.Join("\n", problems));
            Assert.Contains("settings has no feed of items", problems.Single(p => p.Path == "$.variants.default.items").Message);
        }

        [Fact]
        public void AlignmentsAreCheckedPerAxis()
        {
            Assert.Empty(Home(Grid(Hero, Row, """{ "type": "spacer", "alignX": "left", "alignY": "bottom" }""")));
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "spacer", "alignX": "top" }""")), "$.variants.default.children[2].alignX");
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "spacer", "alignY": "left" }""")), "$.variants.default.children[2].alignY");
            AssertOnly(Home(Grid(Hero, Row, """{ "type": "spacer", "align": "center", "alignY": "top" }""")), "$.variants.default.children[2].align");
        }

        [Fact]
        public void AMovesOwnWhenComparesAFeedOfTheSurface()
        {
            Assert.Empty(Home(Grid(Hero, Row.Replace("\"up\": \"hero\"", "\"up\": { \"id\": \"hero\", \"when\": { \"feed\": \"home.on-game\" } }"))));
            AssertOnly(Home(Grid(Hero, Row.Replace("\"up\": \"hero\"", "\"up\": { \"id\": \"hero\", \"when\": { \"feed\": \"home.on-gaem\" } }"))),
                "$.variants.default.children[1].up.when.feed");
            AssertOnly(Home(Grid(Hero, Row.Replace("\"up\": \"hero\"", "\"up\": { \"id\": \"hero\", \"when\": { \"field\": \"name\" } }"))),
                "$.variants.default.children[1].up.when.field");
        }

        [Fact]
        public void WhereTheCursorLandsComingInIsCheckedAndCountsForReach()
        {
            // Entering on the hero's buttons reaches them, though no move from the row leads there.
            var entered = Grid(Hero, Row.Replace(", \"up\": \"hero\"", ""))
                .Replace("\"focus\": { \"start\": \"row\" }", "\"focus\": { \"start\": \"row\", \"enter\": { \"down\": [ { \"id\": \"hero\", \"when\": { \"feed\": \"home.hero\" } }, \"row\" ] } }");
            Assert.Empty(Home(entered));
            // An entry to no node is an error; one under a name that isn't a move is never used.
            var wrong = Grid(Hero, Row)
                .Replace("\"focus\": { \"start\": \"row\" }", "\"focus\": { \"start\": \"row\", \"enter\": { \"down\": [ { \"id\": \"heor\" }, \"row\" ] } }");
            AssertOnly(Home(wrong), "$.variants.default.focus.enter.down[0]");
            var problems = Home(entered.Replace("\"enter\": { \"down\"", "\"enter\": { \"sideways\": \"row\", \"down\""));
            AssertOnly(problems, "$.variants.default.focus.enter.sideways", ProblemSeverity.Warning);
        }

        [Fact]
        public void BackIsAMoveTheWalkFollows()
        {
            // B from the row to the buttons is a move like any other: the walk reaches the buttons by it.
            Assert.Empty(Home(Grid(Hero, Row.Replace("\"up\": \"hero\"", "\"back\": \"hero\""))));
            AssertOnly(Home(Grid(Hero.Replace("\"down\": \"row\"", "\"back\": \"rwo\""), Row)), "$.variants.default.children[0].back");
        }

        [Fact]
        public void AVariantWithNoNamedMovesIsLeftToTheSpatialCheckWithAWarning()
        {
            var problems = Home(Grid(Hero.Replace(", \"down\": \"row\"", ""), Row.Replace(", \"up\": \"hero\"", "")));
            AssertOnly(problems, "$.variants.default", ProblemSeverity.Warning);
        }

        [Fact]
        public void TooDeepATreeIsAnError()
        {
            string nested = """{ "type": "spacer" }""";
            for (int i = 0; i < LayoutLimits.MaxNodeDepth; i++) nested = $$"""{ "type": "stack", "children": [ {{nested}} ] }""";
            var problems = Home(Grid(Hero, Row, nested));
            Assert.Single(problems);
            Assert.True(problems[0].IsError);
            Assert.EndsWith("children[0]", problems[0].Path);

            // One level less is within the limit (the grid is the first level).
            nested = """{ "type": "spacer" }""";
            for (int i = 0; i < LayoutLimits.MaxNodeDepth - 2; i++) nested = $$"""{ "type": "stack", "children": [ {{nested}} ] }""";
            Assert.Empty(Home(Grid(Hero, Row, nested)));
        }

        [Fact]
        public void TooManyNodesIsAnError()
        {
            string spacers = string.Join(", ", Enumerable.Repeat("""{ "type": "spacer" }""", LayoutLimits.MaxLayoutNodes));
            var problems = Home(Grid(Hero, Row, $$"""{ "type": "stack", "children": [ {{spacers}} ] }"""));
            Assert.True(Assert.Single(problems).IsError);
        }

        [Fact]
        public void AnUnknownPropertyIsAWarning()
        {
            AssertOnly(Home(Grid(Hero, Row.Replace("\"tile\"", "\"glow\": 2, \"tile\""))), "$.variants.default.children[1].glow", ProblemSeverity.Warning);
        }

        [Fact]
        public void AnUnknownVariantNameIsAWarning()
        {
            var problems = Validate($$"""{ "surface": "home", "variants": { "default": {{Grid(Hero, Row)}}, "portrait": {{Grid(Hero, Row)}} } }""");
            AssertOnly(problems, "$.variants.portrait", ProblemSeverity.Warning);
        }

        // ── Templates ────────────────────────────────────────────────────────

        private static List<LayoutProblem> Template(string root, string states = "{}")
        {
            var parsed = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate("templates/row.json", $$"""{ "name": "row", "root": {{root}}, "states": {{states}} }""", parsed);
            Assert.Empty(parsed);
            return LayoutValidator.ValidateTemplate(template!, LayoutCatalog.BuiltInTemplates);
        }

        [Fact]
        public void AGoodTemplateHasNoProblems()
        {
            Assert.Empty(Template(
                """{ "type": "stack", "children": [ { "type": "image", "field": "art.cover" }, { "type": "text", "id": "title", "field": "title" } ] }""",
                """{ "focused": { "duration": "durationFast", "set": { "title": { "color": "accent", "size": "titleSmall" } } } }"""));
        }

        [Fact]
        public void ATemplateIsBuiltFromBasicPrimitivesOnly()
        {
            var problems = Template("""{ "type": "stack", "children": [ { "type": "carousel", "items": "home.games" } ] }""");
            Assert.Equal("$.root.children[0].type", Assert.Single(problems).Path);
        }

        [Fact]
        public void ATemplateStateChangesItsOwnNodesWithKnownValues()
        {
            var problems = Template("""{ "type": "text", "id": "title", "field": "nickname" }""",
                """{ "focused": { "set": { "subtitle": { "color": "accent" }, "title": { "color": "glow" } } }, "hovered": {} }""");
            Assert.True(Has(problems, "$.root.field", file: "templates/row.json"), string.Join("\n", problems));
            Assert.True(Has(problems, "$.states.focused.set.subtitle.color", file: "templates/row.json"), string.Join("\n", problems));
            Assert.True(Has(problems, "$.states.focused.set.title.color", file: "templates/row.json"), string.Join("\n", problems));
            Assert.True(Has(problems, "$.states.hovered", ProblemSeverity.Warning, "templates/row.json"), string.Join("\n", problems));
        }

        [Fact]
        public void TooManyNodesInATemplateIsAnError()
        {
            string texts = string.Join(", ", Enumerable.Repeat("""{ "type": "text" }""", LayoutLimits.MaxTemplateNodes));
            var problems = Template($$"""{ "type": "stack", "children": [ {{texts}} ] }""");
            Assert.True(Assert.Single(problems).IsError);
        }

        private static bool Has(List<LayoutProblem> problems, string path, ProblemSeverity severity = ProblemSeverity.Error, string file = File) =>
            LayoutParserTests.Has(problems, path, severity, file);
    }
}
