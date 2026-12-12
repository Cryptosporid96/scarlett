using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's shell layout to today's frame: the numbers ShellPage.xaml had before the frame was drawn
    /// from the layout, in the same containers and order (backdrop, content, header, hints), with every part and smart
    /// primitive of the frame placed once and no problems; and the last-resort arrangement to the same.
    /// </summary>
    public sealed class ShellLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultShell()
        {
            var result = ShellLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.NotNull(result.Plan);
            return result.Plan!;
        }

        private static PlanNode Child(PlanNode parent, int index, string type, string? name = null)
        {
            var node = parent.Children[index];
            Assert.Equal((type, name), (node.Type, node.Name));
            return node;
        }

        [Fact]
        public void ScarlettDefaultsShellLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultShell();
            Assert.Equal("layouts/shell.json", plan.File);
            Assert.Equal(("shell", "default"), (plan.Surface, plan.Variant));
        }

        [Fact]
        public void TheFrameIsArrangedAsTodaysXamlWas()
        {
            var root = DefaultShell().Root;

            // ShellFrame: one cell filling the screen, back to front the backdrop, the content, the header and the hints,
            // as Root held them before the overlays.
            Assert.Equal("layer", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Equal(4, root.Children.Count);

            // The backdrop and the content fill the frame: nothing placed, so they stretch as the backdrops and the views did.
            var backdrop = Child(root, 0, "part", ShellLayout.Backdrop);
            Assert.Equal(PlanPlacement.None, backdrop.Placement);
            Assert.Null(backdrop.Padding);
            var content = Child(root, 1, "part", ShellLayout.Content);
            Assert.Equal(PlanPlacement.None, content.Placement);
            Assert.Null(content.Padding);

            // The header: one cell, 72 high at the top (stretched across), 40 of padding at the left and the right.
            var header = Child(root, 2, "layer");
            Assert.Equal("header", header.Id);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Top, Height = 72 }, header.Placement);
            Assert.Equal(new PlanThickness(40, 0, 40, 0), header.Padding);
            Assert.Equal(3, header.Children.Count);

            // The profile at the left, the tab strip in the middle, each centred down the header. Their spacings (10 and
            // 22) are inside the parts, in ShellPage.xaml.
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Center }, Child(header, 0, "part", ShellLayout.Profile).Placement);
            var tabs = Child(header, 1, ShellLayout.Tabs);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Center, AlignY = PlanAlignY.Center }, tabs.Placement);
            Assert.Null(tabs.Padding);

            // The right-hand group: a horizontal stack, 14 apart, at the right and centred down the header.
            var status = Child(header, 2, "stack");
            Assert.Equal("status", status.Id);
            Assert.Equal(PlanOrientation.Horizontal, status.Orientation);
            Assert.Equal(14.0, status.Spacing!.Value);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Center }, status.Placement);
            Assert.Null(status.Padding);
            Assert.Equal(5, status.Children.Count);
            Assert.Equal(PlanPlacement.None, Child(status, 0, "part", ShellLayout.Downloads).Placement);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Center }, Child(status, 1, ShellLayout.Status).Placement);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Center, Margin = new PlanThickness(0, 0, 6, 0) }, Child(status, 2, ShellLayout.Clock).Placement);
            Assert.Equal(PlanPlacement.None, Child(status, 3, "part", ShellLayout.Settings).Placement);
            Assert.Equal(PlanPlacement.None, Child(status, 4, "part", ShellLayout.Power).Placement);

            // The hints: 48 high at the bottom right, 40 of padding at the left and the right.
            var hints = Child(root, 3, ShellLayout.Hints);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Bottom, Height = 48 }, hints.Placement);
            Assert.Equal(new PlanThickness(40, 0, 40, 0), hints.Padding);

            // Nothing else sets a grid's rows, columns or spacings, a padding, or a "when".
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Rows == null && n.Columns == null && n.RowSpacing == null && n.ColumnSpacing == null));
            Assert.All(root.DescendantsAndSelf().Where(n => !ReferenceEquals(n, header) && !ReferenceEquals(n, hints)), n => Assert.Null(n.Padding));
            Assert.All(root.DescendantsAndSelf(), n => Assert.Null(n.When));
        }

        [Fact]
        public void EveryPartAndSmartPrimitiveOfTheFrameIsPlacedExactlyOnce()
        {
            var placed = ShellLayout.Placed(DefaultShell());
            Assert.Equal(ShellLayout.Parts.Count + ShellLayout.Smart.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(ShellLayout.Placed(ShellLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheLastResortIsTheLayoutsArrangement()
        {
            // When the layout can't be used, the frame is still arranged exactly as Scarlett Default's layout has it.
            AssertSameArrangement(DefaultShell().Root, ShellLayout.LastResort().Root);
        }

        private static void AssertSameArrangement(PlanNode expected, PlanNode actual)
        {
            Assert.Equal((expected.Type, expected.Name, expected.Id), (actual.Type, actual.Name, actual.Id));
            Assert.Equal(expected.Placement, actual.Placement);
            Assert.Equal(expected.Padding, actual.Padding);
            Assert.Equal(expected.Orientation, actual.Orientation);
            Assert.Equal(expected.Spacing, actual.Spacing);
            Assert.Equal(expected.Children.Count, actual.Children.Count);
            for (int i = 0; i < expected.Children.Count; i++) AssertSameArrangement(expected.Children[i], actual.Children[i]);
        }

        [Fact]
        public void TheFramesRegionsAndMovesAreAsWritten()
        {
            var plan = DefaultShell();
            // The regions are the content, where the showing tab is, and the header's buttons, left to right.
            Assert.Equal(new[] { "content", "downloads", "settings", "power" }, plan.Regions.Select(r => r.Id));
            Assert.Equal(new[] { ShellLayout.Content, ShellLayout.Downloads, ShellLayout.Settings, ShellLayout.Power }, plan.Regions.Select(r => r.Name));
            var moves = plan.Regions.ToDictionary(r => r.Id!, r => r.Moves);
            // Left and Right step between the buttons showing; Downloads shows only while something downloads, and from
            // Settings Left goes nowhere while it is hidden.
            Assert.Equal(new[] { "settings" }, HomeLayoutTests.Targets(moves["downloads"]["right"]));
            Assert.Equal(new[] { "downloads" }, HomeLayoutTests.Targets(moves["settings"]["left"]));
            Assert.Equal(new[] { "power" }, HomeLayoutTests.Targets(moves["settings"]["right"]));
            Assert.Equal(new[] { "settings" }, HomeLayoutTests.Targets(moves["power"]["left"]));
            Assert.False(moves["downloads"].ContainsKey("left"));
            Assert.False(moves["power"].ContainsKey("right"));
            // Down and B from each button go into the showing tab; Up goes nowhere.
            foreach (var button in new[] { "downloads", "settings", "power" })
            {
                Assert.Equal(new[] { "content" }, HomeLayoutTests.Targets(moves[button]["down"]));
                Assert.Equal(new[] { "content" }, HomeLayoutTests.Targets(moves[button]["back"]));
                Assert.False(moves[button].ContainsKey("up"));
            }
            // Up from a tab that names no move of its own goes to Power, the header's last button; nothing else goes on.
            Assert.Equal(new[] { "up" }, moves["content"].Keys);
            Assert.Equal(new[] { "power" }, HomeLayoutTests.Targets(moves["content"]["up"]));
            Assert.Equal("content", plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
        }

        [Fact]
        public void TheLastResortHasTheLayoutsRegionsMovesAndStart()
        {
            var layout = DefaultShell();
            var lastResort = ShellLayout.LastResort();
            Assert.Equal(layout.FocusStart, lastResort.FocusStart);
            Assert.Equal(layout.Regions.Select(r => (r.Id, r.Type, r.Name)), lastResort.Regions.Select(r => (r.Id, r.Type, r.Name)));
            // The renderer finds a node's region by its path, so each has its own.
            Assert.Equal(lastResort.Regions.Count, lastResort.Regions.Select(r => r.Path).Distinct().Count());
            for (int i = 0; i < layout.Regions.Count; i++)
            {
                var (expected, actual) = (layout.Regions[i].Moves, lastResort.Regions[i].Moves);
                Assert.Equal(expected.Keys.OrderBy(k => k), actual.Keys.OrderBy(k => k));
                foreach (var (move, targets) in expected) Assert.Equal(HomeLayoutTests.Targets(targets), HomeLayoutTests.Targets(actual[move]));
            }
        }

        [Fact]
        public void APackageWithoutAShellLayoutGetsScarlettDefaults()
        {
            // A package that defines no layout at all gets both of Scarlett Default's, as every package inherits the
            // layouts it doesn't define from its base, and still loads with no problems.
            var bare = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = """{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "example.bare", "name": "Bare", "version": "1.0.0", "theme": "theme.json" }""",
                ["theme.json"] = """{ "apiVersion": 1 }""",
            });
            var loaded = ThemeLoader.LoadAndValidate(bare, Find);
            Assert.Empty(loaded.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/shell.json", loaded.Theme!.Layouts["shell"].File);
            Assert.Equal("scarlett.default/layouts/home.json", loaded.Theme.Layouts["home"].File);
            Assert.True(ShellLayout.IsScarlettDefaults(loaded.Theme));
            var result = ShellLayout.Resolve(loaded);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/shell.json", result.Plan!.File);
            AssertSameArrangement(DefaultShell().Root, result.Plan.Root);

            // The development theme has a frame of its own (DevelopmentShellTests); Scarlett Default's is its own too.
            Assert.False(ShellLayout.IsScarlettDefaults(ShellLayout.Build(Find(DevId)!, Find).Theme!));
            Assert.True(ShellLayout.IsScarlettDefaults(ThemeLoader.Load(Find(ThemeLoader.DefaultId)!, Find).Theme!));
        }

        [Fact]
        public void ThePackageIsReadOnceForTheShellAndHome()
        {
            // At start-up the shell loads Scarlett Default and Home is resolved from the same load.
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            Assert.NotNull(ShellLayout.Resolve(loaded).Plan);
            var home = HomeLayout.Resolve(loaded);
            Assert.Empty(home.Problems);
            Assert.Equal("layouts/home.json", home.Plan!.File);
        }

        [Fact]
        public void APlanThatLeavesOutAPieceOfTheFrameOrPlacesTheHintsTwiceCantBeUsed()
        {
            var problems = new List<LayoutProblem>();
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/shell.json", "shell", "default", new PlanNode("layer", at)
            {
                Children = new[] { new PlanNode("hints", at + ".children[0]"), new PlanNode("hints", at + ".children[1]") },
            });
            ShellLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // One problem for each part and each other smart primitive, which are missing, and one for the hints, which
            // are there twice.
            Assert.Equal(ShellLayout.Parts.Count + ShellLayout.Smart.Count, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains("\"hints\" 2 times", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Message.Contains(ShellLayout.Content, StringComparison.Ordinal));
        }

        // ── What the validator says about the frame's pieces ────────────────

        private static List<LayoutProblem> Validate(string surface, string variant)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/test.json", $$"""{ "surface": "{{surface}}", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            return LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
        }

        [Fact]
        public void TheOverlaysAndTheToastArentPlacedByALayoutYet()
        {
            foreach (var part in new[] { "shell.overlays", "shell.toast" })
            {
                var problems = Validate("shell", $$"""{ "type": "layer", "children": [ { "type": "part", "name": "{{part}}" } ] }""");
                var problem = Assert.Single(problems);
                Assert.True(problem.IsError);
                Assert.Equal("$.variants.default.children[0].name", problem.Path);
            }
        }

        [Fact]
        public void TheFramesSmartPrimitivesAreTheShellsOwnForNow()
        {
            // Placed on the shell with only the place every node has, and padding on the hints: fine.
            Assert.Empty(Validate("shell", """
                { "type": "layer", "padding": 4, "children": [ { "type": "tabStrip", "align": "center" }, { "type": "clock" }, { "type": "statusArea" },
                  { "type": "hints", "padding": [40, 0] } ] }
                """));
            // Not on another surface, and not bound or styled yet.
            Assert.Contains(Validate("home", """{ "type": "layer", "children": [ { "type": "clock" } ] }"""),
                p => p.IsError && p.Path == "$.variants.default.children[0].type");
            Assert.Contains(Validate("shell", """{ "type": "layer", "children": [ { "type": "tabStrip", "items": "home.games" } ] }"""),
                p => p.IsError && p.Path == "$.variants.default.children[0].items");
            Assert.Contains(Validate("shell", """{ "type": "layer", "children": [ { "type": "hints", "size": "body" } ] }"""),
                p => p.IsError && p.Path == "$.variants.default.children[0].size");
        }

        [Fact]
        public void PaddingIsResolvedToPixelsLikeAMargin()
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/test.json", """
                { "surface": "shell", "variants": { "default": { "type": "layer", "children": [
                  { "type": "stack", "padding": 3 }, { "type": "grid", "padding": [1, 2, 3, 4] }, { "type": "layer", "padding": "ringGap" } ] } } }
                """, parsed);
            Assert.Empty(parsed);
            var problems = new List<LayoutProblem>();
            var plan = LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, problems)!;
            Assert.Equal(new PlanThickness(3, 3, 3, 3), plan.Root.Children[0].Padding);
            Assert.Equal(new PlanThickness(1, 2, 3, 4), plan.Root.Children[1].Padding);
            // A token is a pixel value's place for now, as in a margin.
            var problem = Assert.Single(problems);
            Assert.Equal("$.variants.default.children[2].padding", problem.Path);
        }
    }
}
