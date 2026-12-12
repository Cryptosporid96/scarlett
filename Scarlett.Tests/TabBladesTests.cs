using Scarlett.Extensions;
using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A tab strip drawn as blades and the open tab's panel: the catalog's and the resolver's side, the shell's checks,
    /// Blades' own frame, and where the blades and the panel go (TabBladeLayout).
    /// </summary>
    public sealed class TabBladesTests
    {
        private const string File = "layouts/shell.json";

        private static List<LayoutProblem> Validate(string surface, string children)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File,
                $$"""{ "surface": "{{surface}}", "variants": { "default": { "type": "layer", "children": [ {{children}} ] } } }""", parsed);
            Assert.Empty(parsed);
            return LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
        }

        /// <summary>A whole frame with <paramref name="tabs"/> as its tab strip and the content in <paramref name="content"/>, resolved and checked as the shell checks it.</summary>
        private static (LayoutPlan? Plan, List<LayoutProblem> Problems) Frame(string tabs, string content = """{ "type": "part", "name": "shell.content" }""")
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, $$"""
                { "surface": "shell", "variants": { "default": { "type": "layer", "children": [
                  { "type": "part", "name": "shell.backdrop" }, {{content}},
                  { "type": "part", "name": "shell.profile" }, { "type": "part", "name": "shell.downloads" },
                  { "type": "part", "name": "shell.settings" }, { "type": "part", "name": "shell.power" },
                  { "type": "statusArea" }, { "type": "clock" }, { "type": "hints" }, {{tabs}} ] } } }
                """, problems);
            Assert.Empty(problems);
            problems.AddRange(LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates));
            var plan = LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, problems, new Dictionary<string, TemplateFile>());
            if (plan != null) ShellLayout.Check(plan, problems);
            return (plan, problems);
        }

        // ── The catalog and the resolver ─────────────────────────────────────

        [Fact]
        public void TheTabStripIsIconsUnlessTheFrameSaysBlades()
        {
            var (icons, iconProblems) = Frame("""{ "type": "tabStrip" }""");
            Assert.Empty(iconProblems);
            Assert.False(icons!.Root.DescendantsAndSelf().Single(n => n.Type == "tabStrip").Blades);
            Assert.False(ShellLayout.HasBlades(icons));
            Assert.False(Frame("""{ "type": "tabStrip", "style": "icons" }""").Plan!.Root.DescendantsAndSelf().Single(n => n.Type == "tabStrip").Blades);

            var (blades, problems) = Frame("""{ "type": "tabStrip", "style": "blades" }""", """{ "type": "tabPanel", "children": [ { "type": "part", "name": "shell.content" } ] }""");
            Assert.Empty(problems);
            Assert.True(blades!.Root.DescendantsAndSelf().Single(n => n.Type == "tabStrip").Blades);
            Assert.True(ShellLayout.HasBlades(blades));
            // The panel holds its children as a layer does; it has no feed and no region of its own.
            var panel = blades.Root.DescendantsAndSelf().Single(n => n.Type == "tabPanel");
            Assert.Equal(ShellLayout.Content, Assert.Single(panel.Children).Name);
        }

        [Fact]
        public void TheTabStripKeepsScarlettsOrderUnlessItGivesOne()
        {
            Assert.Null(ShellLayout.TabOrder(Frame("""{ "type": "tabStrip" }""").Plan));
            var (plan, problems) = Frame("""{ "type": "tabStrip", "order": ["store", "home"] }""");
            Assert.Empty(problems);
            Assert.Equal(new[] { "store", "home" }, ShellLayout.TabOrder(plan));
        }

        [Fact]
        public void AnOrderWithATabScarlettDoesntHaveOrOneTwiceIsAnError()
        {
            Assert.Contains(Validate("shell", """{ "type": "tabStrip", "order": ["home", "news"] }"""), p => p.IsError && p.Path.EndsWith(".order[1]", StringComparison.Ordinal));
            Assert.Contains(Validate("shell", """{ "type": "tabStrip", "order": ["home", "library", "home"] }"""), p => p.IsError && p.Path.EndsWith(".order[2]", StringComparison.Ordinal));
            Assert.Contains(Validate("shell", """{ "type": "tabStrip", "order": "home" }"""), p => p.IsError && p.Path.EndsWith(".order", StringComparison.Ordinal));
            Assert.Empty(Validate("shell", """{ "type": "tabStrip", "order": ["friends", "library", "home", "game-pass", "store"] }"""));
        }

        [Fact]
        public void AStyleTheTabStripDoesntKnowIsAnError()
        {
            Assert.Contains(Validate("shell", """{ "type": "tabStrip", "style": "ribbons" }"""), p => p.IsError && p.Path.EndsWith(".style", StringComparison.Ordinal));
        }

        [Fact]
        public void BladesHaveNoDotAndSayWhenOneIsGiven()
        {
            var problems = Validate("shell", """{ "type": "tabStrip", "style": "blades", "dot": "above" }""");
            var warning = Assert.Single(problems);
            Assert.False(warning.IsError);
            Assert.EndsWith(".dot", warning.Path, StringComparison.Ordinal);
            // The dot with icons is as it was.
            Assert.Empty(Validate("shell", """{ "type": "tabStrip", "style": "icons", "dot": "above" }"""));
        }

        [Fact]
        public void TheTabPanelAndTheBladesAreTheShellsOnly()
        {
            Assert.Empty(Validate("shell", """{ "type": "tabPanel", "padding": 8, "children": [ { "type": "part", "name": "shell.content" } ] }"""));
            Assert.Contains(Validate("home", """{ "type": "tabPanel" }"""), p => p.IsError && p.Path.EndsWith(".type", StringComparison.Ordinal));
            Assert.Contains(Validate("library", """{ "type": "tabStrip", "style": "blades" }"""), p => p.IsError);
        }

        // ── The shell's checks ───────────────────────────────────────────────

        [Fact]
        public void TheShellHasOneTabPanelAndPartsMayBeInsideIt()
        {
            const string twice = """{ "type": "tabPanel", "children": [ { "type": "part", "name": "shell.content" } ] }, { "type": "tabPanel" }""";
            var (_, problems) = Frame("""{ "type": "tabStrip", "style": "blades" }""", twice);
            var error = Assert.Single(problems, p => p.IsError);
            Assert.Contains("second \"tabPanel\"", error.Message);
        }

        [Fact]
        public void BladesWithoutATabPanelAreAWarning()
        {
            var (plan, problems) = Frame("""{ "type": "tabStrip", "style": "blades" }""");
            Assert.NotNull(plan);
            var warning = Assert.Single(problems);
            Assert.False(warning.IsError);
            Assert.Contains("tabPanel", warning.Message);
            // A tab panel beside icons is fine: it fills its place as a layer does.
            Assert.Empty(Frame("""{ "type": "tabStrip" }""", """{ "type": "tabPanel", "children": [ { "type": "part", "name": "shell.content" } ] }""").Problems);
        }

        // ── Blades' own frame ────────────────────────────────────────────────

        private static IPackageFiles? Find(string id) => PackageArchiveTests.Official(id);

        [Fact]
        public void BladesFrameHasTheBackdropContentHeaderAndHintsInItsPanelAndTheBladesOverIt()
        {
            var result = ShellLayout.Build(Find(OfficialThemes.BladesId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            var root = result.Plan!.Root;
            Assert.EndsWith("layouts/shell.json", result.Plan.File, StringComparison.Ordinal);
            Assert.False(result.Plan.File.StartsWith(ThemeLoader.DefaultId + "/", StringComparison.Ordinal));
            Assert.Equal(new[] { "tabPanel", "tabStrip" }, root.Children.Select(c => c.Type));
            var tabs = root.Children[1];
            Assert.True(tabs.Blades);
            Assert.False(tabs.DotAbove);
            // Home in the middle, the order LB and RB follow.
            Assert.Equal(new[] { "friends", "library", "home", "game-pass", "store" }, tabs.TabOrder);
            Assert.Equal(tabs.TabOrder, ShellLayout.TabOrder(result.Plan));
            var panel = root.Children[0];
            // The backdrop is in the panel too, so Home's art fits the room between the blades rather than the window.
            Assert.Equal(ShellLayout.Backdrop, panel.Children[0].Name);
            Assert.Equal(ShellLayout.Content, panel.Children[1].Name);
            Assert.Equal("content", panel.Children[1].Id);
            Assert.Equal("header", panel.Children[2].Id);
            Assert.Equal("hints", panel.Children[3].Type);
            // The header has no tab strip: the blades are the tabs.
            Assert.DoesNotContain(panel.Children[2].DescendantsAndSelf(), n => n.Type == ShellLayout.Tabs);
            Assert.False(ShellLayout.IsScarlettDefaults(ThemeLoader.LoadAndValidate(Find(OfficialThemes.BladesId)!, Find).Theme!));
        }

        [Fact]
        public void BladesKeepsScarlettDefaultsOtherScreensAndAccent()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(OfficialThemes.BladesId)!, Find);
            Assert.Empty(loaded.Problems.Select(p => p.ToString()));
            var theme = loaded.Theme!;
            Assert.Equal(("scarlett.blades", "Blades"), (theme.Id, theme.Packages[0].Manifest.Name));
            Assert.Equal(ThemeLoader.DefaultId, theme.Packages[^1].Manifest.Id);
            foreach (var (surface, layout) in theme.Layouts)
                if (surface != ShellLayout.Surface)
                    Assert.StartsWith(ThemeLoader.DefaultId + "/", layout.File, StringComparison.Ordinal);
            Assert.False(theme.Tokens.TryGetValue("colors", out var colors) && colors.ContainsKey("accent"));
        }

        // ── Where the blades go ──────────────────────────────────────────────

        private static readonly int[] Five = { 0, 1, 2, 3, 4 };

        [Fact]
        public void BladesStackAtTheirSidesInTabOrderAroundThePanel()
        {
            // 1920 wide, 64 a blade, five tabs, the third open: two blades at the left, two at the right.
            var at = TabBladeLayout.Arrange(1920, 64, Five, 2);
            Assert.Equal(new[] { 0, 1, 3, 4 }, at.Blades.Select(b => b.Tab));
            Assert.Equal(new[] { 0.0, 64, 1920 - 128, 1920 - 64 }, at.Blades.Select(b => b.X));
            Assert.Equal(new[] { true, true, false, false }, at.Blades.Select(b => b.Left));
            Assert.Equal(new[] { 1, 0, 0, 1 }, at.Blades.Select(b => b.Depth));
            Assert.Equal(new[] { false, true, true, false }, at.Blades.Select(b => b.Adjacent));
            Assert.Equal(new[] { true, false, false, true }, at.Blades.Select(b => b.Outermost));
            Assert.Equal(128, at.PanelX);
            Assert.Equal(1920 - 4 * 64, at.PanelWidth);
            Assert.Null(at.Of(2));
            Assert.Equal(1920 - 128, at.Of(3)!.Value.X);
        }

        [Fact]
        public void ThePanelKeepsItsWidthAndOnlyMovesFromTabToTab()
        {
            for (int open = 0; open < Five.Length; open++)
            {
                var at = TabBladeLayout.Arrange(1920, 64, Five, open);
                Assert.Equal(1920 - 4 * 64, at.PanelWidth);
                Assert.Equal(open * 64, at.PanelX);
                Assert.Equal(4, at.Blades.Count);
                // The blades tile the frame's edges: none overlaps the panel or another.
                Assert.All(at.Blades, b => Assert.True(b.X + 64 <= at.PanelX || b.X >= at.PanelX + at.PanelWidth));
                Assert.Equal(at.Blades.Count, at.Blades.Select(b => b.X).Distinct().Count());
            }
            // The first tab open: every blade at the right, the last outermost; the last open: every one at the left.
            var first = TabBladeLayout.Arrange(1920, 64, Five, 0);
            Assert.All(first.Blades, b => Assert.False(b.Left));
            Assert.Equal(new[] { 0, 1, 2, 3 }, first.Blades.Select(b => b.Depth));
            Assert.Equal(1, first.Blades.Count(b => b.Adjacent));
            var last = TabBladeLayout.Arrange(1920, 64, Five, 4);
            Assert.All(last.Blades, b => Assert.True(b.Left));
            Assert.Equal(new[] { 3, 2, 1, 0 }, last.Blades.Select(b => b.Depth));
        }

        [Fact]
        public void HiddenTabsHaveNoBladeAndGiveTheirRoomToThePanel()
        {
            // Tabs 1 and 3 hidden: three shown, the fifth open.
            var at = TabBladeLayout.Arrange(1920, 64, new[] { 0, 2, 4 }, 4);
            Assert.Equal(new[] { 0, 2 }, at.Blades.Select(b => b.Tab));
            Assert.Equal(new[] { 0.0, 64 }, at.Blades.Select(b => b.X));
            Assert.Equal(128, at.PanelX);
            Assert.Equal(1920 - 128, at.PanelWidth);
            Assert.Null(at.Of(1));
            // An open tab that isn't shown is taken as the first shown one (the shell opens Home next).
            Assert.Equal(0, TabBladeLayout.Arrange(1920, 64, new[] { 0, 2, 4 }, 3).PanelX);
            // One tab shown: no blades, the whole width; none shown: the same.
            var one = TabBladeLayout.Arrange(1920, 64, new[] { 0 }, 0);
            Assert.Empty(one.Blades);
            Assert.Equal((0.0, 1920.0), (one.PanelX, one.PanelWidth));
            Assert.Equal(1920, TabBladeLayout.Arrange(1920, 64, Array.Empty<int>(), 0).PanelWidth);
            // A frame too narrow for its blades leaves the panel no width rather than less than none.
            Assert.Equal(0, TabBladeLayout.Arrange(100, 64, Five, 2).PanelWidth);
        }

        [Fact]
        public void FillsStepOutFromThePanelAndTheEdgeBowsByTheCurve()
        {
            Assert.Equal(new[] { 0, 1 / 3.0, 2 / 3.0, 1, 1 }, Enumerable.Range(0, 5).Select(TabBladeLayout.FillStep));
            Assert.Equal(0, TabBladeLayout.Bulge(0, 1200, 14));
            Assert.Equal(0, TabBladeLayout.Bulge(1200, 1200, 14));
            Assert.Equal(14, TabBladeLayout.Bulge(600, 1200, 14), 9);
            Assert.True(TabBladeLayout.Bulge(300, 1200, 14) < 14);
            // A quadratic edge bows half as far as its control point is out.
            Assert.Equal(28, TabBladeLayout.ControlOffset(14));
        }
    }
}
