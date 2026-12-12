using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's Library layout to today's Library: the numbers ShellPage.xaml had before the Library was
    /// drawn from the layout, in the same containers and order, with every part and smart primitive placed once, the
    /// regions the shell's code reads by ID, and no problems; and the last-resort arrangement to the same. The moves are
    /// held to the old code's in FocusManagerTests, and the walk through the frame and the Library in LayoutProofTests.
    /// </summary>
    public sealed class LibraryLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultLibrary() => FocusManagerTests.DefaultLibrary();

        private static PlanNode Child(PlanNode parent, int index, string type, string? name = null)
        {
            var node = parent.Children[index];
            Assert.Equal((type, name), (node.Type, node.Name));
            return node;
        }

        private static PlanLength Px(double pixels) => new(PlanLengthKind.Pixels, pixels);
        private static PlanLength Star(double share) => new(PlanLengthKind.Star, share);
        private static readonly PlanLength Auto = new(PlanLengthKind.Auto, 1);

        [Fact]
        public void ScarlettDefaultsLibraryLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultLibrary();
            Assert.Equal("layouts/library.json", plan.File);
            Assert.Equal(("library", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void TheLibraryIsArrangedAsTodaysXamlWas()
        {
            var root = DefaultLibrary().Root;

            // LibraryView itself (its margins stay in the XAML): two columns, the rail's 190 wide, 32 apart.
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { Px(190), Star(1) }, root.Columns);
            Assert.Null(root.Rows);
            Assert.Equal(32.0, root.ColumnSpacing);
            Assert.Null(root.RowSpacing);
            Assert.Equal(2, root.Children.Count);

            // The rail in the first column, as its stack was (its own spacing and header are in the XAML).
            var rail = Child(root, 0, LibraryLayout.Rail);
            Assert.Equal(PlanPlacement.None, rail.Placement);

            // The second column: the row above the grid (as tall as it needs), 10 over the grid.
            var right = Child(root, 1, "grid");
            Assert.Equal(new PlanPlacement { Column = 1 }, right.Placement);
            Assert.Equal(new[] { Auto, Star(1) }, right.Rows);
            Assert.Null(right.Columns);
            Assert.Equal(10.0, right.RowSpacing);
            Assert.Equal(3, right.Children.Count);

            // Above the grid: 6 of padding at each side, the count, the search bar and X Sort and filter in columns of one
            // share, two shares and what it needs.
            var top = Child(right, 0, "grid");
            Assert.Equal(PlanPlacement.None, top.Placement);
            Assert.Equal(new[] { Star(1), Star(2), Auto }, top.Columns);
            Assert.Null(top.Rows);
            Assert.Equal(new PlanThickness(6, 0, 6, 0), top.Padding);
            Assert.Equal(PlanPlacement.None, Child(top, 0, "part", LibraryLayout.Count).Placement);
            Assert.Equal(new PlanPlacement { Column = 1, MaxWidth = 420, Margin = new PlanThickness(12, 0, 12, 0) }, Child(top, 1, LibraryLayout.Search).Placement);
            Assert.Equal(new PlanPlacement { Column = 2, AlignX = PlanAlignX.Right }, Child(top, 2, "part", LibraryLayout.Sort).Placement);

            // The grid and Downloads' list in the same place below, the list over the grid.
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(right, 1, LibraryLayout.Grid).Placement);
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(right, 2, "part", LibraryLayout.Downloads).Placement);

            // Nothing else sets a stack's values, a padding or a "when".
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null));
            Assert.All(root.DescendantsAndSelf().Where(n => !ReferenceEquals(n, top)), n => Assert.Null(n.Padding));
        }

        [Fact]
        public void TheRegionsMovesAndActionsAreTheOnesTheShellsCodeReads()
        {
            var plan = DefaultLibrary();
            Assert.Equal(ScreenRegions.Main, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            Assert.Equal(new[] { (ScreenRegions.Rail, "rail"), (ScreenRegions.Search, "searchBar"), (ScreenRegions.Main, "coverGrid") },
                plan.Regions.Select(r => (r.Id!, r.Type)));
            var regions = plan.Regions.ToDictionary(r => r.Id!);

            // The grid: Up to the search bar, Left to the rail; nothing else (Up goes on to the header while the bar hides).
            Assert.Equal(new[] { "left", "up" }, regions["main"].Moves.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "search" }, HomeLayoutTests.Targets(regions["main"].Moves["up"]));
            Assert.Equal(new[] { "rail" }, HomeLayoutTests.Targets(regions["main"].Moves["left"]));
            // The search bar: Down and B back to the grid; Up goes on to the header.
            Assert.Equal(new[] { "back", "down" }, regions["search"].Moves.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.All(regions["search"].Moves.Values, targets => Assert.Equal(new[] { "main" }, HomeLayoutTests.Targets(targets)));
            // The rail: Right (and A, which the shell sends as Right) and B back to the grid.
            Assert.Equal(new[] { "back", "right" }, regions["rail"].Moves.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.All(regions["rail"].Moves.Values, targets => Assert.Equal(new[] { "main" }, HomeLayoutTests.Targets(targets)));

            // What each carries: A on a tile opens it and X is Sort and filter; the rail steps the sections; typing searches.
            Assert.Equal(new[] { "library.open", "library.sort.set" }, regions["main"].Carries.OrderBy(a => a, StringComparer.Ordinal));
            Assert.Equal(new[] { "library.section.next", "library.section.previous" }, regions["rail"].Carries.OrderBy(a => a, StringComparer.Ordinal));
            Assert.Equal(new[] { "library.search" }, regions["search"].Carries);
        }

        [Fact]
        public void EveryPartAndSmartPrimitiveIsPlacedExactlyOnce()
        {
            var placed = LibraryLayout.Placed(DefaultLibrary());
            Assert.Equal(LibraryLayout.Parts.Count + LibraryLayout.Smart.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(LibraryLayout.Placed(LibraryLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheLastResortIsTheLayout()
        {
            // When the layout can't be used, the Library is still arranged, moves and starts exactly as the layout has it.
            var layout = DefaultLibrary();
            var lastResort = LibraryLayout.LastResort();
            AssertSame(layout.Root, lastResort.Root);
            Assert.Equal(layout.FocusStart, lastResort.FocusStart);
            Assert.Equal(layout.Regions.Select(r => (r.Id, r.Type, r.Name)), lastResort.Regions.Select(r => (r.Id, r.Type, r.Name)));
            // The renderer finds a node's region by its path, so each has its own.
            Assert.Equal(lastResort.Regions.Count, lastResort.Regions.Select(r => r.Path).Distinct().Count());
            for (int i = 0; i < layout.Regions.Count; i++)
            {
                Assert.Equal(layout.Regions[i].Buttons.OrderBy(kv => kv.Key), lastResort.Regions[i].Buttons.OrderBy(kv => kv.Key));
                Assert.Equal(layout.Regions[i].Carries.OrderBy(a => a), lastResort.Regions[i].Carries.OrderBy(a => a));
            }
            // And it passes the Library's own check.
            var problems = new List<LayoutProblem>();
            LibraryLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
        }

        internal static void AssertSame(PlanNode expected, PlanNode actual)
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
        public void APackageWithoutALibraryLayoutGetsScarlettDefaults()
        {
            // A package with no library.json inherits Scarlett Default's, with no problems. (The development theme has a
            // Library of its own: ThemeLayoutSourcesTests.)
            var bare = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = """{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "example.bare", "name": "Bare", "version": "1.0.0", "theme": "theme.json" }""",
                ["theme.json"] = """{ "apiVersion": 1 }""",
            });
            var result = LibraryLayout.Build(bare, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal("example.bare", result.Theme!.Id);
            Assert.Equal("scarlett.default/layouts/library.json", result.Plan!.File);
            AssertSame(DefaultLibrary().Root, result.Plan.Root);
        }

        [Fact]
        public void ThePackageIsReadOnceForTheShellHomeAndTheLibrary()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            Assert.NotNull(ShellLayout.Resolve(loaded).Plan);
            Assert.NotNull(HomeLayout.Resolve(loaded).Plan);
            var library = LibraryLayout.Resolve(loaded);
            Assert.Empty(library.Problems);
            Assert.Equal("layouts/library.json", library.Plan!.File);
        }

        [Fact]
        public void APlanThatLeavesOutAPieceRenamesARegionOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/library.json", "library", "default", new PlanNode("grid", at)
            {
                Children = new[]
                {
                    new PlanNode("coverGrid", at + ".children[0]") { Id = "tiles" },
                    new PlanNode("rail", at + ".children[1]") { Id = "rail" },
                    new PlanNode("rail", at + ".children[2]") { Id = "rail" },
                },
            }) { FocusStart = "tiles" };
            var problems = new List<LayoutProblem>();
            LibraryLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The three parts and the search bar left out, the rail placed twice, the grid's id and the start.
            Assert.Equal(7, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains("\"rail\" 2 times", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Message.Contains(LibraryLayout.Downloads, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".children[0].id" && p.Message.Contains("\"main\"", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        // ── What the validator says about the Library's controls ────────────

        private static List<LayoutProblem> Validate(string surface, string variant)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/test.json", $$"""{ "surface": "{{surface}}", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            return LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
        }

        [Fact]
        public void TheLibrarysControlsArentAvailableOnOtherScreensYet()
        {
            foreach (var type in new[] { "rail", "searchBar", "coverGrid" })
            {
                var problems = Validate("friends", $$"""{ "type": "layer", "children": [ { "type": "{{type}}" } ] }""");
                Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].type" && p.Message.Contains("library", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void TheLibrarysControlsTakeOnlyTheLibrarysOwnFeedsAndActions()
        {
            var problems = Validate("library", """
                { "type": "layer", "focus": { "start": "main" }, "children": [
                  { "type": "coverGrid", "id": "main", "items": "library.sections", "activate": "library.open", "x": "library.sort.set",
                    "selected": "library.section", "left": "rail" },
                  { "type": "rail", "id": "rail", "previous": "library.section.previous", "next": "library.section.next", "right": "main" } ] }
                """);
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].items" && p.Message.Contains("library.tiles", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].selected");
            Assert.DoesNotContain(problems, p => p.IsError && p.Path.StartsWith("$.variants.default.children[1]", StringComparison.Ordinal));
        }
    }
}
