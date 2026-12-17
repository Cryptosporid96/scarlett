using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's game page layout to today's game page: the numbers ShellPage.xaml had before the page was
    /// drawn from the layout, in the same order, with every part and the hints placed once, the regions the page's code
    /// reads by ID, the moves between its rows that its code made, and no problems; and the last-resort arrangement to the
    /// same. The model's own tests walk the rows through this layout too (GamePageViewModelTests). The Performance strip
    /// came later: it sits over the old details grid, and a layout without it (a theme's own game page) still passes, with
    /// the rows moving as before.
    /// </summary>
    public sealed class GamePageLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        /// <summary>Scarlett Default's game page, resolved and checked, with no problems.</summary>
        internal static LayoutPlan DefaultGamePage()
        {
            var result = GamePageLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        private static PlanNode Child(PlanNode parent, int index, string type, string? name = null)
        {
            var node = parent.Children[index];
            Assert.Equal((type, name), (node.Type, node.Name));
            return node;
        }

        private static PlanPlacement TopLeft(double left, double top, double? width = null) =>
            new() { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Top, Margin = new PlanThickness(left, top, 0, 0), Width = width };

        [Fact]
        public void ScarlettDefaultsGamePageLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultGamePage();
            Assert.Equal("layouts/game-page.json", plan.File);
            Assert.Equal(("game-page", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void ThePageIsArrangedAsTodaysXamlWas()
        {
            var root = DefaultGamePage().Root;

            // GamePageOverlay itself, back to front as its children were.
            Assert.Equal("layer", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(8, root.Children.Count);

            Assert.Equal(PlanPlacement.None, Child(root, 0, "part", GamePageLayout.Art).Placement);
            Assert.Equal(TopLeft(56, 26), Child(root, 1, "part", GamePageLayout.Back).Placement);
            Assert.Equal(TopLeft(72, 100, 680), Child(root, 2, "part", GamePageLayout.Title).Placement);
            Assert.Equal(TopLeft(72, 352), Child(root, 3, "part", GamePageLayout.Buttons).Placement);
            Assert.Equal(TopLeft(72, 340, 580), Child(root, 4, "part", GamePageLayout.Download).Placement);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(72, 0, 72, 76), Width = 660 },
                Child(root, 5, "part", GamePageLayout.Launch).Placement);

            // At the bottom, 72 in, 56 from the right and the bottom: the Performance strip over the old GpDetails grid, 14 apart.
            var bottom = Child(root, 6, "stack");
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(72, 0, 56, 56) }, bottom.Placement);
            Assert.Equal(14.0, bottom.Spacing);
            Assert.Null(bottom.Orientation);
            Assert.Equal(2, bottom.Children.Count);
            Assert.Equal(PlanPlacement.None, Child(bottom, 0, "part", GamePageLayout.Performance).Placement);
            // The old GpDetails grid: a 460-pixel column and the rest, 40 apart.
            var details = Child(bottom, 1, "grid");
            Assert.Equal(PlanPlacement.None, details.Placement);
            Assert.Equal(new[] { new PlanLength(PlanLengthKind.Pixels, 460), new PlanLength(PlanLengthKind.Star, 1) }, details.Columns);
            Assert.Null(details.Rows);
            Assert.Equal(40.0, details.ColumnSpacing);
            Assert.Null(details.RowSpacing);
            Assert.Equal(PlanPlacement.None, Child(details, 0, "part", GamePageLayout.Description).Placement);
            Assert.Equal(new PlanPlacement { Column = 1, AlignY = PlanAlignY.Bottom }, Child(details, 1, "part", GamePageLayout.Media).Placement);

            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(0, 0, 56, 16) },
                Child(root, 7, GamePageLayout.Hints).Placement);

            // Nothing else sets a stack's values, a padding or a "when": the parts keep their own spacings in the XAML.
            Assert.All(root.DescendantsAndSelf().Where(n => n != bottom),
                n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null && n.Padding == null));
        }

        [Fact]
        public void TheRowsAreTheRegionsThePagesCodeReads()
        {
            var plan = DefaultGamePage();
            Assert.Equal(GamePageLayout.ButtonsRegion, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            Assert.Equal(new[]
                {
                    ("buttons", GamePageLayout.Buttons), ("performance", GamePageLayout.Performance), ("about", GamePageLayout.Description),
                    ("media", GamePageLayout.Media),
                },
                plan.Regions.Select(r => (r.Id!, r.Name!)));
            var regions = plan.Regions.ToDictionary(r => r.Id!);
            Assert.Equal(new[] { "down" }, regions["buttons"].Moves.Keys);
            Assert.Equal(new[] { "performance", "media", "about" }, HomeLayoutTests.Targets(regions["buttons"].Moves["down"]));
            Assert.Equal(new[] { "down", "up" }, regions["performance"].Moves.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "buttons" }, HomeLayoutTests.Targets(regions["performance"].Moves["up"]));
            Assert.Equal(new[] { "media", "about" }, HomeLayoutTests.Targets(regions["performance"].Moves["down"]));
            Assert.Equal(new[] { "up" }, regions["about"].Moves.Keys);
            Assert.Equal(new[] { "media", "performance", "buttons" }, HomeLayoutTests.Targets(regions["about"].Moves["up"]));
            Assert.Equal(new[] { "down", "up" }, regions["media"].Moves.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "performance", "buttons" }, HomeLayoutTests.Targets(regions["media"].Moves["up"]));
            Assert.Equal(new[] { "about" }, HomeLayoutTests.Targets(regions["media"].Moves["down"]));

            // The buttons carry the page's buttons (the gamepage.action ones among them); the media its stepping.
            Assert.Contains("gamepage.primary", regions["buttons"].Carries);
            Assert.Contains("gamepage.download.cancel", regions["buttons"].Carries);
            Assert.Contains("gamepage.media.next", regions["media"].Carries);
            Assert.Contains("gamepage.activate", regions["performance"].Carries);
            Assert.Contains("gamepage.next", regions["performance"].Carries);
        }

        /// <summary>
        /// The moves between the rows, written down from the model's code before the page was drawn from its layout
        /// (gamepage.up and gamepage.down): Down from the buttons to the media, or the description when there is none; Down
        /// from the media to the description; Up from the description to the media, or the buttons when there is none; Up
        /// from the media to the buttons. Nothing else leaves a row: Left and Right step inside it, and B closes the page.
        /// So they still move without the Performance strip (a game it doesn't show for, or a layout without it).
        /// </summary>
        [Theory]
        [InlineData(true, "buttons", "down", "media")]
        [InlineData(false, "buttons", "down", "about")]
        [InlineData(true, "buttons", "up", null)]
        [InlineData(false, "buttons", "up", null)]
        [InlineData(true, "media", "up", "buttons")]
        [InlineData(true, "media", "down", "about")]
        [InlineData(true, "about", "up", "media")]
        [InlineData(false, "about", "up", "buttons")]
        [InlineData(true, "about", "down", null)]
        [InlineData(false, "about", "down", null)]
        public void TheRowsMoveAsTheOldCodeDid(bool media, string from, string move, string? to)
        {
            foreach (var plan in new[] { DefaultGamePage(), GamePageLayout.LastResort() })
            {
                var graph = GamePageLayout.Focus(plan, () => media);
                Assert.Equal(to, GamePageLayout.Next(graph, from, move));
                foreach (var other in new[] { "left", "right", "back" })
                    Assert.Null(GamePageLayout.Next(graph, from, other));
            }
        }

        /// <summary>
        /// With the Performance strip showing, it is the row between the buttons and the rest: Down from the buttons, Up
        /// from the media (or from the description without media), and Down from it to the media or the description.
        /// </summary>
        [Theory]
        [InlineData(true, "buttons", "down", "performance")]
        [InlineData(false, "buttons", "down", "performance")]
        [InlineData(true, "performance", "up", "buttons")]
        [InlineData(true, "performance", "down", "media")]
        [InlineData(false, "performance", "down", "about")]
        [InlineData(true, "media", "up", "performance")]
        [InlineData(true, "media", "down", "about")]
        [InlineData(true, "about", "up", "media")]
        [InlineData(false, "about", "up", "performance")]
        [InlineData(true, "about", "down", null)]
        public void ThePerformanceStripIsTheRowUnderTheButtons(bool media, string from, string move, string? to)
        {
            foreach (var plan in new[] { DefaultGamePage(), GamePageLayout.LastResort() })
            {
                var graph = GamePageLayout.Focus(plan, () => media, () => true);
                Assert.Equal(to, GamePageLayout.Next(graph, from, move));
                foreach (var other in new[] { "left", "right", "back" })
                    Assert.Null(GamePageLayout.Next(graph, from, other));
            }
        }

        /// <summary>Scarlett Default's game page as it was before the Performance strip: what a theme's own game page may still be.</summary>
        private const string GamePageWithoutStrip = """
            { "surface": "game-page", "variants": { "default": { "type": "layer", "focus": { "start": "buttons" }, "children": [
              { "type": "part", "name": "gamepage.art" },
              { "type": "part", "name": "gamepage.back", "align": "topLeft", "margin": [56, 26, 0, 0] },
              { "type": "part", "name": "gamepage.title", "align": "topLeft", "margin": [72, 100, 0, 0], "width": 680 },
              { "type": "part", "name": "gamepage.buttons", "id": "buttons", "align": "topLeft", "margin": [72, 352, 0, 0], "down": ["media", "about"] },
              { "type": "part", "name": "gamepage.download", "align": "topLeft", "margin": [72, 340, 0, 0], "width": 580 },
              { "type": "part", "name": "gamepage.launch", "align": "bottomLeft", "margin": [72, 0, 72, 76], "width": 660 },
              { "type": "grid", "alignY": "bottom", "margin": [72, 0, 56, 56], "columns": [460, "*"], "columnSpacing": 40, "children": [
                { "type": "part", "name": "gamepage.description", "id": "about", "up": ["media", "buttons"] },
                { "type": "part", "name": "gamepage.media", "id": "media", "column": 1, "alignY": "bottom", "up": "buttons", "down": "about" } ] },
              { "type": "hints", "align": "bottomRight", "margin": [0, 0, 56, 16] } ] } } }
            """;

        /// <summary>A theme with its own game page: Scarlett Default's as it was before the strip, or that with the strip placed twice.</summary>
        private static SurfaceLayoutResult ThemeGamePage(string layout)
        {
            var theme = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = """{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "example.oldpage", "name": "Old page", "version": "1.0.0", "theme": "theme.json" }""",
                ["theme.json"] = """{ "apiVersion": 1, "layouts": { "game-page": "layouts/game-page.json" } }""",
                ["layouts/game-page.json"] = layout,
            });
            return GamePageLayout.Build(theme, id => id == ThemeLoader.DefaultId ? Find(id) : null);
        }

        [Fact]
        public void AGamePageWithoutThePerformanceStripStillPassesAndHasNoStrip()
        {
            var result = ThemeGamePage(GamePageWithoutStrip);
            Assert.Empty(result.Problems.Where(p => p.IsError).Select(p => p.ToString()));
            var plan = result.Plan!;
            // The theme's own (Scarlett Default's inherited would be "scarlett.default/layouts/game-page.json").
            Assert.Equal("layouts/game-page.json", plan.File);
            Assert.False(GamePageLayout.PlacesPerformance(plan));
            Assert.True(GamePageLayout.PlacesPerformance(DefaultGamePage()));
            Assert.Equal(0, GamePageLayout.Placed(plan)[GamePageLayout.Performance]);
            // The strip would show if it were there: without it the rows move as before.
            foreach (var media in new[] { true, false })
            {
                var graph = GamePageLayout.Focus(plan, () => media, () => true);
                Assert.Equal(media ? "media" : "about", GamePageLayout.Next(graph, "buttons", "down"));
                Assert.Equal(media ? "media" : "buttons", GamePageLayout.Next(graph, "about", "up"));
                Assert.Null(GamePageLayout.Next(graph, "buttons", "up"));
            }
        }

        [Fact]
        public void ThePerformanceStripPlacedTwiceOrUnderAnotherIdCantBeUsed()
        {
            string strip = """{ "type": "part", "name": "gamepage.performance", "id": "performance" },""";
            var twice = ThemeGamePage(GamePageWithoutStrip.Replace("""{ "type": "part", "name": "gamepage.art" },""",
                """{ "type": "part", "name": "gamepage.art" },""" + strip + strip, StringComparison.Ordinal));
            Assert.Null(twice.Plan);
            Assert.Contains(twice.Problems, p => p.IsError && p.Message.Contains("performance", StringComparison.Ordinal));
            var renamed = ThemeGamePage(GamePageWithoutStrip.Replace("""{ "type": "part", "name": "gamepage.art" },""",
                """{ "type": "part", "name": "gamepage.art" },{ "type": "part", "name": "gamepage.performance", "id": "tiles" },""", StringComparison.Ordinal));
            Assert.Null(renamed.Plan);
            Assert.Contains(renamed.Problems, p => p.IsError && p.Message.Contains("\"performance\"", StringComparison.Ordinal));
        }

        [Fact]
        public void EveryPartAndTheHintsArePlacedExactlyOnce()
        {
            var placed = GamePageLayout.Placed(DefaultGamePage());
            Assert.Equal(GamePageLayout.Parts.Count + GamePageLayout.Smart.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(GamePageLayout.Placed(GamePageLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheLastResortIsTheLayout()
        {
            var layout = DefaultGamePage();
            var lastResort = GamePageLayout.LastResort();
            AssertSamePlan(layout, lastResort);
            var problems = new List<LayoutProblem>();
            GamePageLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
        }

        /// <summary>Two plans arrange, move and start alike: the same tree, numbers, regions, moves and actions.</summary>
        internal static void AssertSamePlan(LayoutPlan expected, LayoutPlan actual)
        {
            AssertSame(expected.Root, actual.Root);
            Assert.Equal(expected.FocusStart, actual.FocusStart);
            Assert.Equal(expected.Regions.Select(r => (r.Id, r.Type, r.Name)), actual.Regions.Select(r => (r.Id, r.Type, r.Name)));
            // The renderer finds a node's region by its path, so each has its own.
            Assert.Equal(actual.Regions.Count, actual.Regions.Select(r => r.Path).Distinct().Count());
            for (int i = 0; i < expected.Regions.Count; i++)
            {
                Assert.Equal(expected.Regions[i].Buttons.OrderBy(kv => kv.Key), actual.Regions[i].Buttons.OrderBy(kv => kv.Key));
                Assert.Equal(expected.Regions[i].Carries.OrderBy(a => a), actual.Regions[i].Carries.OrderBy(a => a));
            }
        }

        private static void AssertSame(PlanNode expected, PlanNode actual)
        {
            Assert.Equal((expected.Type, expected.Name, expected.Id), (actual.Type, actual.Name, actual.Id));
            Assert.Equal(expected.Placement, actual.Placement);
            Assert.Equal(expected.Padding, actual.Padding);
            Assert.Equal(expected.Orientation, actual.Orientation);
            Assert.Equal(expected.Spacing, actual.Spacing);
            Assert.Equal(expected.Rows, actual.Rows);
            Assert.Equal(expected.Columns, actual.Columns);
            Assert.Equal(expected.RowSpacing, actual.RowSpacing);
            Assert.Equal(expected.ColumnSpacing, actual.ColumnSpacing);
            Assert.Equal(expected.TakesCursor, actual.TakesCursor);
            Assert.Equal(expected.Binds.OrderBy(kv => kv.Key), actual.Binds.OrderBy(kv => kv.Key));
            Assert.Equal(expected.Moves.Keys.OrderBy(k => k), actual.Moves.Keys.OrderBy(k => k));
            foreach (var (move, targets) in expected.Moves) Assert.Equal(HomeLayoutTests.Targets(targets), HomeLayoutTests.Targets(actual.Moves[move]));
            Assert.Equal(expected.Children.Count, actual.Children.Count);
            for (int i = 0; i < expected.Children.Count; i++) AssertSame(expected.Children[i], actual.Children[i]);
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsGamePage()
        {
            var result = GamePageLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/game-page.json", result.Plan!.File);
            AssertSamePlan(DefaultGamePage(), result.Plan);
        }

        [Fact]
        public void APlanThatLeavesOutAPieceRenamesARowOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/game-page.json", "game-page", "default", new PlanNode("layer", at)
            {
                Children = new[]
                {
                    new PlanNode("part", at + ".children[0]") { Name = GamePageLayout.Buttons, Id = "row" },
                    new PlanNode("hints", at + ".children[1]"),
                    new PlanNode("hints", at + ".children[2]"),
                },
            }) { FocusStart = "row" };
            var problems = new List<LayoutProblem>();
            GamePageLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // Seven parts left out, the hints placed twice, the buttons' id and the start.
            Assert.Equal(10, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains("\"hints\" 2 times", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Message.Contains(GamePageLayout.Media, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".children[0].id" && p.Message.Contains("\"buttons\"", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        [Fact]
        public void TheCatalogKnowsThePagesParts()
        {
            var page = LayoutCatalog.Surfaces[GamePageLayout.Surface];
            Assert.Equal(GamePageLayout.Parts.OrderBy(p => p, StringComparer.Ordinal), page.Parts.Keys.OrderBy(p => p, StringComparer.Ordinal));
            Assert.Equal(new[] { GamePageLayout.Buttons, GamePageLayout.Description, GamePageLayout.Media, GamePageLayout.Performance },
                page.Parts.Values.Where(p => p.TakesCursor).Select(p => p.Name).OrderBy(p => p, StringComparer.Ordinal));
            Assert.All(page.Parts.Values, p => Assert.False(p.Later));
            // The loading screen's feeds and actions are its own surface's now.
            Assert.DoesNotContain(page.Feeds, f => f.StartsWith("launch.", StringComparison.Ordinal));
            Assert.DoesNotContain(page.Actions, a => a.Id.StartsWith("launch.", StringComparison.Ordinal));
        }

        [Fact]
        public void ThePagesHintsArePlacedOnlyAndNowhereElseButTheShell()
        {
            static List<LayoutProblem> Validate(string surface, string children)
            {
                var parsed = new List<LayoutProblem>();
                var layout = LayoutParser.ParseLayout("layouts/test.json",
                    $$"""{ "surface": "{{surface}}", "variants": { "default": { "type": "layer", "children": [ {{children}} ] } } }""", parsed);
                Assert.Empty(parsed);
                return LayoutGenericTests.WithoutUnplacedActions(LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates));
            }
            Assert.DoesNotContain(Validate("game-page", """{ "type": "hints", "align": "bottomRight" }"""), p => p.IsError);
            Assert.Contains(Validate("game-page", """{ "type": "hints", "padding": 4 }"""),
                p => p.IsError && p.Path == "$.variants.default.children[0].padding");
            Assert.Contains(Validate("friends", """{ "type": "hints" }"""), p => p.IsError && p.Path == "$.variants.default.children[0].type");
        }
    }
}
