using Scarlett.Layout;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's Game Pass layout to today's Game Pass: the numbers ShellPage.xaml had before Game Pass was
    /// drawn from the layout, in the same containers and order, with every part and smart primitive placed once, the
    /// regions the shell's code reads by ID, and no problems; the last-resort arrangement to the same; the moves the old
    /// code made (the old ScreenRegions.Searchable, as FocusManagerTests holds them too); and the walk through the frame
    /// and Game Pass.
    /// </summary>
    public sealed class GamePassLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultGamePass() => FocusManagerTests.DefaultGamePass();

        private static PlanNode Child(PlanNode parent, int index, string type, string? name = null)
        {
            var node = parent.Children[index];
            Assert.Equal((type, name), (node.Type, node.Name));
            return node;
        }

        private static PlanLength Px(double pixels) => new(PlanLengthKind.Pixels, pixels);
        private static PlanLength Star(double share) => new(PlanLengthKind.Star, share);
        private static readonly PlanLength Auto = new(PlanLengthKind.Auto, 1);

        private static string[] Sorted(IEnumerable<string> ids) => ids.OrderBy(id => id, StringComparer.Ordinal).ToArray();

        [Fact]
        public void ScarlettDefaultsGamePassLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultGamePass();
            Assert.Equal("layouts/game-pass.json", plan.File);
            Assert.Equal(("game-pass", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void GamePassIsArrangedAsTodaysXamlWas()
        {
            var root = DefaultGamePass().Root;

            // GamePassView itself (its margins stay in the XAML): a row 44 high over the shelves, 10 apart.
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { Px(44), Star(1) }, root.Rows);
            Assert.Null(root.Columns);
            Assert.Equal(10.0, root.RowSpacing);
            Assert.Null(root.ColumnSpacing);
            Assert.Equal(4, root.Children.Count);

            // The row: what is left, what All games needs and 360, 18 apart.
            var top = Child(root, 0, "grid");
            Assert.Equal(PlanPlacement.None, top.Placement);
            Assert.Equal(new[] { Star(1), Auto, Px(360) }, top.Columns);
            Assert.Null(top.Rows);
            Assert.Equal(18.0, top.ColumnSpacing);
            Assert.Equal(3, top.Children.Count);

            // The title and the count in a row, 12 apart, the title centred down it.
            var heading = Child(top, 0, "stack");
            Assert.Equal(PlanPlacement.None, heading.Placement);
            Assert.Equal(PlanOrientation.Horizontal, heading.Orientation);
            Assert.Equal(12.0, heading.Spacing);
            Assert.Equal(2, heading.Children.Count);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Center }, Child(heading, 0, "part", GamePassLayout.Title).Placement);
            Assert.Equal(PlanPlacement.None, Child(heading, 1, "part", GamePassLayout.Count).Placement);

            // X All games, centred down the row; the search bar, 360 wide.
            Assert.Equal(new PlanPlacement { Column = 1, AlignY = PlanAlignY.Center }, Child(top, 1, "part", GamePassLayout.AllGames).Placement);
            Assert.Equal(new PlanPlacement { Column = 2, Width = 360 }, Child(top, 2, GamePassLayout.Search).Placement);

            // The shelves, and the search results over them in the same place.
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(root, 1, GamePassLayout.Shelves).Placement);
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(root, 2, "part", GamePassLayout.Results).Placement);

            // The loading spinner over both rows, in the middle. (The XAML also spanned two columns of a grid with one,
            // which changed nothing.)
            Assert.Equal(new PlanPlacement { RowSpan = 2, AlignX = PlanAlignX.Center, AlignY = PlanAlignY.Center },
                Child(root, 3, "part", GamePassLayout.Loading).Placement);

            // Nothing else sets a stack's values, a padding or a "when".
            Assert.All(root.DescendantsAndSelf().Where(n => !ReferenceEquals(n, heading)),
                n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null && n.Padding == null));
            Assert.True(heading.When == null && heading.Padding == null);
        }

        [Fact]
        public void TheRegionsMovesAndActionsAreTheOnesTheShellsCodeReads()
        {
            var plan = DefaultGamePass();
            Assert.Equal(ScreenRegions.Main, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            Assert.Equal(new[] { (ScreenRegions.Search, "searchBar"), (ScreenRegions.Main, "shelves") }, plan.Regions.Select(r => (r.Id!, r.Type)));
            var regions = plan.Regions.ToDictionary(r => r.Id!);

            // The shelves (and the results in their place): Up from the top onto the search bar; nothing else.
            Assert.Equal(new[] { "up" }, regions["main"].Moves.Keys);
            Assert.Equal(new[] { "search" }, HomeLayoutTests.Targets(regions["main"].Moves["up"]));
            // The search bar: Down and B back; Up goes on to the header.
            Assert.Equal(new[] { "back", "down" }, Sorted(regions["search"].Moves.Keys));
            Assert.All(regions["search"].Moves.Values, targets => Assert.Equal(new[] { "main" }, HomeLayoutTests.Targets(targets)));

            // What each carries: A on a tile opens it and X opens every game; typing filters the catalog.
            Assert.Equal(new[] { "gamepass.all", "gamepass.open" }, Sorted(regions["main"].Carries));
            Assert.Equal(new[] { "gamepass.search" }, regions["search"].Carries);
        }

        [Fact]
        public void EveryPartAndSmartPrimitiveIsPlacedExactlyOnce()
        {
            var placed = GamePassLayout.Placed(DefaultGamePass());
            Assert.Equal(GamePassLayout.Parts.Count + GamePassLayout.Smart.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(GamePassLayout.Placed(GamePassLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheLastResortIsTheLayout()
        {
            var layout = DefaultGamePass();
            var lastResort = GamePassLayout.LastResort();
            LibraryLayoutTests.AssertSame(layout.Root, lastResort.Root);
            Assert.Equal(layout.FocusStart, lastResort.FocusStart);
            Assert.Equal(layout.Regions.Select(r => (r.Id, r.Type, r.Name)), lastResort.Regions.Select(r => (r.Id, r.Type, r.Name)));
            Assert.Equal(lastResort.Regions.Count, lastResort.Regions.Select(r => r.Path).Distinct().Count());
            for (int i = 0; i < layout.Regions.Count; i++)
            {
                Assert.Equal(layout.Regions[i].Buttons.OrderBy(kv => kv.Key), lastResort.Regions[i].Buttons.OrderBy(kv => kv.Key));
                Assert.Equal(layout.Regions[i].Carries.OrderBy(a => a), lastResort.Regions[i].Carries.OrderBy(a => a));
            }
            var problems = new List<LayoutProblem>();
            GamePassLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsGamePass()
        {
            var result = GamePassLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal(DevId, result.Theme!.Id);
            Assert.Equal("scarlett.default/layouts/game-pass.json", result.Plan!.File);
            LibraryLayoutTests.AssertSame(DefaultGamePass().Root, result.Plan.Root);
        }

        [Fact]
        public void ThePackageIsReadOnceForTheShellAndGamePass()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            var gamePass = GamePassLayout.Resolve(loaded);
            Assert.Empty(gamePass.Problems);
            Assert.Equal("layouts/game-pass.json", gamePass.Plan!.File);
        }

        [Fact]
        public void APlanThatLeavesOutAPieceRenamesARegionOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/game-pass.json", "game-pass", "default", new PlanNode("grid", at)
            {
                Children = new[]
                {
                    new PlanNode("shelves", at + ".children[0]") { Id = "rows" },
                    new PlanNode("searchBar", at + ".children[1]") { Id = "search" },
                    new PlanNode("searchBar", at + ".children[2]") { Id = "search" },
                    new PlanNode("part", at + ".children[3]") { Name = GamePassLayout.Title },
                    new PlanNode("part", at + ".children[4]") { Name = GamePassLayout.Count },
                    new PlanNode("part", at + ".children[5]") { Name = GamePassLayout.AllGames },
                    new PlanNode("part", at + ".children[6]") { Name = GamePassLayout.Results },
                },
            }) { FocusStart = "rows" };
            var problems = new List<LayoutProblem>();
            GamePassLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The loading spinner left out, the search bar placed twice, the shelves' id and the start.
            Assert.Equal(4, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains("\"searchBar\" 2 times", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Message.Contains(GamePassLayout.Loading, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".children[0].id" && p.Message.Contains("\"main\"", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        // ── Moves and reach ─────────────────────────────────────────────────

        private static string Go(FocusManager focus, FocusSpot from, PadButton button) =>
            focus.Find(from, FocusManager.MoveOf(button)!) is { } to ? to.Region : "stay";

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheMovesAreTheOldCodes(bool downloads)
        {
            // The old ScreenRegions.Searchable, as Game Pass had it: Up from the shelves (or the results) onto the bar,
            // which always shows; Down and B back; Up from the bar to the header's last button. Nothing else leaves the
            // content: B there is Game Pass's own (it clears a search, or goes Home).
            var focus = FocusManagerTests.Cursor(FocusManagerTests.GamePassGraph(), downloads);
            var main = new FocusSpot(false, ScreenRegions.Main);
            var search = new FocusSpot(false, ScreenRegions.Search);
            Assert.Equal(main, focus.Start);
            Assert.Equal("search", Go(focus, main, PadButton.Up));
            foreach (var button in new[] { PadButton.Down, PadButton.Left, PadButton.Right, PadButton.B })
                Assert.Equal("stay", Go(focus, main, button));
            Assert.Equal("power", Go(focus, search, PadButton.Up));
            Assert.Equal("main", Go(focus, search, PadButton.Down));
            Assert.Equal("main", Go(focus, search, PadButton.B));
            Assert.Equal("stay", Go(focus, search, PadButton.Left));
            Assert.Equal("stay", Go(focus, search, PadButton.Right));
            Assert.Equal("main", Go(focus, new FocusSpot(true, "settings"), PadButton.Down));
            Assert.Equal("main", Go(focus, new FocusSpot(true, "power"), PadButton.B));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void GamePasssRegionsAndTheHeaderAreInTheCursorsReach(bool downloads)
        {
            var plan = DefaultGamePass();
            var reached = LayoutProofTests.Walk(FocusManagerTests.Cursor(GamePassLayout.Focus(plan), downloads));
            Assert.Equal(
                (downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" })
                    .Concat(new[] { ScreenRegions.Main, ScreenRegions.Search }),
                reached.OrderBy(s => !s.InFrame).ThenBy(s => s.Region, StringComparer.Ordinal).Select(s => s.Region));

            var regions = plan.Regions.ToDictionary(r => r.Id!);
            var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
            var required = LayoutCatalog.Surfaces["game-pass"].Actions.Where(a => a.Required).Select(a => a.Id).ToList();
            Assert.Equal(new[] { "gamepass.all", "gamepass.open" }, Sorted(required));
            Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach."));
        }

        // ── The catalog and the validator ───────────────────────────────────

        [Fact]
        public void GamePasssPartsAreTheOnesItsLayoutPlaces()
        {
            var gamePass = LayoutCatalog.Surfaces["game-pass"];
            Assert.Equal(new[] { "gamepass.allGames", "gamepass.count", "gamepass.loading", "gamepass.results", "gamepass.title" }, Sorted(gamePass.Parts.Keys));
            Assert.Equal(Sorted(GamePassLayout.Parts), Sorted(gamePass.Parts.Keys));
            // None takes the cursor or carries an action: the shelves' region is the cursor's while the results show, and
            // X (All games) is the shelves'.
            Assert.All(gamePass.Parts.Values, p => Assert.False(p.TakesCursor || p.Later));
            Assert.All(gamePass.Parts.Values, p => Assert.Empty(p.Carries));
        }

        [Fact]
        public void TheSearchBarAndTheShelvesAreGamePasssOwnThere()
        {
            var gamePass = LayoutCatalog.Surfaces["game-pass"];
            var expected = new Dictionary<string, string[]>
            {
                ["searchBar"] = new[] { "typed=gamepass.search" },
                ["shelves"] = new[] { "activate=gamepass.open", "items=gamepass.shelves", "x=gamepass.all" },
            };
            foreach (var (type, values) in expected)
            {
                var spec = LayoutCatalog.NodeTypes[type];
                Assert.True(spec.TakesCursor);
                Assert.Equal(values, Sorted(spec.Availability!["game-pass"].Select(kv => $"{kv.Key}={kv.Value}")));
                Assert.All(spec.Availability["game-pass"].Values, only => Assert.True(gamePass.HasFeed(only!) || gamePass.HasAction(only!), only));
                Assert.Contains(type, LayoutResolver.Supplied);
                Assert.Equal(1, GamePassLayout.Smart.Count(t => t == type));
            }
            Assert.Equal(new[] { "game-pass", "store" }, Sorted(LayoutCatalog.NodeTypes["shelves"].Availability!.Keys));
            // The search results are a part in the shelves' place, not a cover grid of their own: the cover grid stays the Library's.
            Assert.Equal(new[] { "library" }, LayoutCatalog.NodeTypes["coverGrid"].Availability!.Keys);
        }

        [Fact]
        public void GamePasssControlsTakeOnlyItsOwnFeedsAndActions()
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/test.json", """
                { "surface": "game-pass", "variants": { "default": { "type": "layer", "focus": { "start": "main" }, "children": [
                  { "type": "shelves", "id": "main", "items": "gamepass.search.results", "activate": "gamepass.open", "x": "gamepass.all", "up": "search" },
                  { "type": "searchBar", "id": "search", "typed": "gamepass.search", "search": "gamepass.search", "down": "main" } ] } } }
                """, parsed);
            Assert.Empty(parsed);
            var problems = LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].items" && p.Message.Contains("gamepass.shelves", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[1].search");
            Assert.DoesNotContain(problems, p => p.IsError && (p.Path.EndsWith(".x", StringComparison.Ordinal) || p.Path.EndsWith(".typed", StringComparison.Ordinal)));
        }
    }
}
