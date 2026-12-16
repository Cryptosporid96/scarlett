using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LayoutResolverTests
    {
        private const string File = "layouts/test.json";

        /// <summary>Parses a Home layout whose default variant is <paramref name="variant"/> and resolves it.</summary>
        private static (LayoutPlan? Plan, List<LayoutProblem> Problems) Resolve(string variant)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, $$"""{ "surface": "home", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            var problems = new List<LayoutProblem>();
            return (LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, problems), problems);
        }

        private static void AssertOnlyError(List<LayoutProblem> problems, string path)
        {
            Assert.True(problems.Count > 0, "Expected a problem at " + path);
            Assert.All(problems, p =>
            {
                Assert.True(p.IsError, p.ToString());
                Assert.Equal(File, p.File);
                Assert.Equal(path, p.Path);
            });
        }

        [Fact]
        public void PlacementAndValuesAreResolvedToNumbers()
        {
            var (plan, problems) = Resolve("""
                { "type": "grid", "rows": ["*", "auto", 40, "2*"], "columns": ["auto"], "rowSpacing": 4, "columnSpacing": 6, "children": [
                  { "type": "stack", "orientation": "horizontal", "spacing": 10, "row": 1, "column": 0, "rowSpan": 2, "columnSpan": 1,
                    "align": "bottomRight", "margin": [1, 2, 3, 4], "width": 10, "height": 20, "minWidth": 1, "maxWidth": 100,
                    "minHeight": 2, "maxHeight": 200 },
                  { "type": "spacer", "row": 3, "alignX": "center", "margin": [8, 2] },
                  { "type": "spacer", "row": 3, "alignY": "stretch", "margin": 5 },
                  { "type": "layer", "row": 0, "align": "top" } ] }
                """);

            Assert.Empty(problems);
            var root = plan!.Root;
            Assert.Equal(new[] { new PlanLength(PlanLengthKind.Star, 1), new PlanLength(PlanLengthKind.Auto, 1), new PlanLength(PlanLengthKind.Pixels, 40),
                new PlanLength(PlanLengthKind.Star, 2) }, root.Rows);
            Assert.Equal(new[] { new PlanLength(PlanLengthKind.Auto, 1) }, root.Columns);
            Assert.Equal(4.0, root.RowSpacing!.Value);
            Assert.Equal(6.0, root.ColumnSpacing!.Value);

            var stack = root.Children[0];
            Assert.Equal(PlanOrientation.Horizontal, stack.Orientation);
            Assert.Equal(10.0, stack.Spacing!.Value);
            Assert.Equal(new PlanPlacement
            {
                Row = 1, Column = 0, RowSpan = 2, ColumnSpan = 1, AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Bottom,
                Margin = new PlanThickness(1, 2, 3, 4), Width = 10, Height = 20, MinWidth = 1, MaxWidth = 100, MinHeight = 2, MaxHeight = 200,
            }, stack.Placement);

            // One axis only: the other is left to the element's own default.
            Assert.Equal(new PlanPlacement { Row = 3, AlignX = PlanAlignX.Center, Margin = new PlanThickness(8, 2, 8, 2) }, root.Children[1].Placement);
            Assert.Equal(new PlanPlacement { Row = 3, AlignY = PlanAlignY.Stretch, Margin = new PlanThickness(5, 5, 5, 5) }, root.Children[2].Placement);
            // "top" is the top edge's middle.
            Assert.Equal(new PlanPlacement { Row = 0, AlignX = PlanAlignX.Center, AlignY = PlanAlignY.Top }, root.Children[3].Placement);
            // Nothing written, nothing set: the root has no placement, and a stack without "orientation" keeps the default.
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Children[1].Orientation);
        }

        [Theory]
        [InlineData("bottom", false)]
        [InlineData("top", true)]
        public void HomeRowResolvesItsTileAlignment(string alignment, bool top)
        {
            var (plan, problems) = Resolve($$"""
                { "type": "carousel", "items": "home.games", "tileAlign": "{{alignment}}" }
                """);

            Assert.Empty(problems);
            Assert.Equal(top, plan!.Root.TileAlignTop);
        }

        [Fact]
        public void HomeRowDefaultsToBottomTileAlignment()
        {
            var (plan, problems) = Resolve("""{ "type": "carousel", "items": "home.games" }""");

            Assert.Empty(problems);
            Assert.False(plan!.Root.TileAlignTop);
        }

        // Every node type the catalog knows is drawn now that each screen has its layout, so no layout is refused for
        // using one that isn't.
        [Fact]
        public void EveryNodeTypeIsDrawn()
        {
            Assert.Equal(LayoutCatalog.NodeTypes.Keys.OrderBy(t => t, StringComparer.Ordinal), LayoutResolver.Drawn.OrderBy(t => t, StringComparer.Ordinal));
        }

        [Fact]
        public void AWhenIsResolvedWithItsFeedValueAndNot()
        {
            var (plan, problems) = Resolve("""
                { "type": "layer", "children": [
                  { "type": "part", "name": "home.quickResume.strip", "when": { "feed": "home.quick-resume.placement", "is": "strip" } },
                  { "type": "spacer", "when": { "feed": "home.quick-resume", "not": true } } ] }
                """);
            Assert.Empty(problems);
            var strip = plan!.Root.Children[0].When!;
            Assert.Equal("home.quick-resume.placement", strip.Feed);
            Assert.Equal("strip", strip.Is!.Text);
            Assert.False(strip.Not);
            var spacer = plan.Root.Children[1].When!;
            Assert.Null(spacer.Is);
            Assert.True(spacer.Not);
        }

        /// <summary>Measure token values, as a theme's chain gives them.</summary>
        private static TokenValues Measures(params (string Name, double Value)[] values) =>
            TokenValues.From(new Dictionary<string, IReadOnlyDictionary<string, LayoutValue>>
            {
                ["measures"] = values.ToDictionary(v => v.Name, v => LayoutValue.Of(v.Value), StringComparer.Ordinal),
                ["radii"] = new Dictionary<string, LayoutValue> { ["radiusMedium"] = LayoutValue.Of(10) },
            });

        private static (LayoutPlan? Plan, List<LayoutProblem> Problems) Resolve(string variant, TokenValues tokens)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, $$"""{ "surface": "home", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            var problems = new List<LayoutProblem>();
            return (LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, problems, tokens: () => tokens), problems);
        }

        // Sizes take measure tokens (sections 1 and 8): a place's sizes and margin, a container's spacing and padding and
        // a grid's lengths are read from the theme's values when the plan is built, so the plan holds pixels.
        [Fact]
        public void AMeasureTokenWhereAPlaceGoesIsReadFromTheThemesValues()
        {
            var tokens = Measures(("homeRow.rowLeft", 64), ("homeRow.tileGap", 12), ("gameMenu.topBarHeight", 56), ("homeRow.focusHeight", 232));
            var (plan, problems) = Resolve("""
                { "type": "grid", "rows": ["gameMenu.topBarHeight", "*"], "rowSpacing": "homeRow.tileGap", "padding": "homeRow.tileGap", "children": [
                  { "type": "stack", "spacing": "homeRow.tileGap", "margin": ["homeRow.rowLeft", 0, 8, "homeRow.tileGap"],
                    "height": "homeRow.focusHeight", "minWidth": "homeRow.rowLeft", "maxHeight": "homeRow.focusHeight" },
                  { "type": "spacer", "row": 1, "width": "homeRow.rowLeft", "margin": "homeRow.tileGap" } ] }
                """, tokens);

            Assert.Empty(problems);
            var root = plan!.Root;
            Assert.Equal(new[] { new PlanLength(PlanLengthKind.Pixels, 56), new PlanLength(PlanLengthKind.Star, 1) }, root.Rows);
            Assert.Equal(12.0, root.RowSpacing);
            Assert.Equal(new PlanThickness(12, 12, 12, 12), root.Padding);
            var stack = root.Children[0];
            Assert.Equal(12.0, stack.Spacing);
            Assert.Equal(new PlanPlacement { Margin = new PlanThickness(64, 0, 8, 12), Height = 232, MinWidth = 64, MaxHeight = 232 }, stack.Placement);
            Assert.Equal(new PlanPlacement { Row = 1, Width = 64, Margin = new PlanThickness(12, 12, 12, 12) }, root.Children[1].Placement);
        }

        [Fact]
        public void ATokenOfAnotherKindWhereAPlaceGoesIsAnError()
        {
            var tokens = Measures(("homeRow.rowLeft", 64));
            var (_, problems) = Resolve("""{ "type": "layer", "children": [ { "type": "spacer", "width": "radiusMedium" } ] }""", tokens);
            AssertOnlyError(problems, "$.variants.default.children[0].width");
            Assert.Contains("is a radius token", problems[0].Message);

            (_, problems) = Resolve("""{ "type": "layer", "children": [ { "type": "spacer", "margin": [8, "accent"] } ] }""", tokens);
            AssertOnlyError(problems, "$.variants.default.children[0].margin[1]");
            Assert.Contains("is a color token", problems[0].Message);

            (_, problems) = Resolve("""{ "type": "stack", "spacing": "noSuchToken" }""", tokens);
            AssertOnlyError(problems, "$.variants.default.spacing");
            Assert.Contains("isn't a token", problems[0].Message);
        }

        [Fact]
        public void AMeasureTokenWithNoValueIsAnError()
        {
            // Without the theme's values (a resolve that isn't given them) a measure token has nothing to give.
            var (_, problems) = Resolve("""{ "type": "layer", "children": [ { "type": "spacer", "width": "homeRow.focusHeight" } ] }""");
            AssertOnlyError(problems, "$.variants.default.children[0].width");
            Assert.Contains("has no value", problems[0].Message);
        }

        // The values are the theme's over its base's: a package that sets a measure gives its own, and one that doesn't
        // gets its base's, ending in Scarlett Default's.
        [Fact]
        public void AMeasureTokenTakesThePackagesValueOverItsBases()
        {
            static string Manifest(string id) =>
                $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "{{id}}", "name": "{{id}}", "version": "1.0.0", "theme": "theme.json" }""";
            const string home = """
                { "surface": "home", "variants": { "default": { "type": "grid", "focus": { "start": "row" }, "children": [
                  { "type": "part", "name": "home.hero.buttons", "id": "hero", "margin": ["homeRow.rowLeft", "homeRow.tileGap"], "down": "row" },
                  { "type": "carousel", "id": "row", "items": "home.games", "previous": "home.previous", "next": "home.next",
                    "activate": "home.open", "x": "home.close", "y": "home.suspend", "tile": "home-tile", "up": "hero" } ] } } }
                """;
            var defaults = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest(ThemeLoader.DefaultId),
                ["theme.json"] = """
                    { "apiVersion": 1, "measures": { "homeRow.rowLeft": 64, "homeRow.tileGap": 12 },
                      "templates": { "home-tile": "builtIn" }, "layouts": { "home": "layouts/home.json" } }
                    """,
                ["layouts/home.json"] = home,
            });
            var theme = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("test.measures"),
                ["theme.json"] = """{ "apiVersion": 1, "measures": { "homeRow.rowLeft": 40 } }""",
            });
            IPackageFiles? Find(string id) => id == ThemeLoader.DefaultId ? defaults : null;

            var own = SurfaceLayout.Build(theme, Find, "home");
            Assert.DoesNotContain(own.Problems, p => p.IsError);
            Assert.Equal(new PlanThickness(40, 12, 40, 12), own.Plan!.Root.Children[0].Placement.Margin);

            var inherited = SurfaceLayout.Build(defaults, Find, "home");
            Assert.Equal(new PlanThickness(64, 12, 64, 12), inherited.Plan!.Root.Children[0].Placement.Margin);
        }

        // Scarlett Default writes every measure out, so a theme built on it always has a value for one.
        [Fact]
        public void ScarlettDefaultGivesEveryMeasureAValue()
        {
            var loaded = ThemeLoader.LoadAndValidate(new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()), _ => null);
            foreach (var (name, kind) in LayoutCatalog.Tokens)
                if (kind == TokenKind.Measure) Assert.True(loaded.Theme!.Values.Numbers.ContainsKey(name), $"Scarlett Default gives {name} no value.");
        }

        [Fact]
        public void APartPlacedTwiceIsAnError()
        {
            var (_, problems) = Resolve("""
                { "type": "layer", "children": [ { "type": "part", "name": "home.jumpLabel" }, { "type": "part", "name": "home.jumpLabel" } ] }
                """);
            AssertOnlyError(problems, "$.variants.default.children[1].name");
        }

        [Fact]
        public void AGridPlaceOutsideAGridIsAnError()
        {
            var (_, problems) = Resolve("""{ "type": "stack", "children": [ { "type": "spacer", "row": 1 } ] }""");
            AssertOnlyError(problems, "$.variants.default.children[0]");
        }

        [Fact]
        public void AMissingVariantIsAnError()
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, """{ "surface": "home", "variants": { "default": { "type": "layer" } } }""", parsed);
            var problems = new List<LayoutProblem>();
            Assert.Null(LayoutResolver.Resolve(layout!, LayoutFile.TvVariant, problems));
            AssertOnlyError(problems, "$.variants");
        }
    }
}
