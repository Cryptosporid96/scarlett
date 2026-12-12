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
    /// Holds Scarlett Default's Store layout to today's Store: the numbers ShellPage.xaml had before the Store was drawn
    /// from the layout, in the same containers and order, with every part and smart primitive placed once, the regions the
    /// shell's code reads by ID, and no problems; the last-resort arrangement to the same; the moves the old code made
    /// (the old ScreenRegions.Searchable, as FocusManagerTests holds them too); and the walk through the frame and the Store.
    /// </summary>
    public sealed class StoreLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultStore() => FocusManagerTests.DefaultStore();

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
        public void ScarlettDefaultsStoreLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultStore();
            Assert.Equal("layouts/store.json", plan.File);
            Assert.Equal(("store", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void TheStoreIsArrangedAsTodaysXamlWas()
        {
            var root = DefaultStore().Root;

            // StoreView itself (its margins stay in the XAML): a row 44 high over the shelves, 10 apart. The rail the XAML
            // had in a column 0 wide, collapsed and never filled, is gone: nothing showed it.
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { Px(44), Star(1) }, root.Rows);
            Assert.Null(root.Columns);
            Assert.Equal(10.0, root.RowSpacing);
            Assert.Null(root.ColumnSpacing);
            Assert.Equal(2, root.Children.Count);

            // The row: what is left and 360, 18 apart.
            var top = Child(root, 0, "grid");
            Assert.Equal(PlanPlacement.None, top.Placement);
            Assert.Equal(new[] { Star(1), Px(360) }, top.Columns);
            Assert.Null(top.Rows);
            Assert.Equal(18.0, top.ColumnSpacing);
            Assert.Equal(2, top.Children.Count);

            // The title and the status line at the top of columns of what the title needs and the rest, 12 apart, the two
            // centred down the row.
            var heading = Child(top, 0, "grid");
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Center }, heading.Placement);
            Assert.Equal(new[] { Auto, Star(1) }, heading.Columns);
            Assert.Equal(12.0, heading.ColumnSpacing);
            Assert.Equal(2, heading.Children.Count);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Top }, Child(heading, 0, "part", StoreLayout.Title).Placement);
            Assert.Equal(new PlanPlacement { Column = 1, AlignY = PlanAlignY.Top }, Child(heading, 1, "part", StoreLayout.Status).Placement);

            // The search box's frame, 360 wide in the second column (its height is its own, in the XAML).
            Assert.Equal(new PlanPlacement { Column = 1, Width = 360 }, Child(top, 1, StoreLayout.Search).Placement);

            // The shelves below.
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(root, 1, StoreLayout.Shelves).Placement);

            // Nothing else sets a stack's values, a padding or a "when".
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null && n.Padding == null));
        }

        [Fact]
        public void TheRegionsMovesAndActionsAreTheOnesTheShellsCodeReads()
        {
            var plan = DefaultStore();
            Assert.Equal(ScreenRegions.Main, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            Assert.Equal(new[] { (ScreenRegions.Search, "searchBar"), (ScreenRegions.Main, "shelves") }, plan.Regions.Select(r => (r.Id!, r.Type)));
            var regions = plan.Regions.ToDictionary(r => r.Id!);

            // The shelves: Up from the top shelf to the search box; nothing else (Left, Right, Down and B go nowhere).
            Assert.Equal(new[] { "up" }, regions["main"].Moves.Keys);
            Assert.Equal(new[] { "search" }, HomeLayoutTests.Targets(regions["main"].Moves["up"]));
            // The search box: Down and B back to the shelves; Up goes on to the header.
            Assert.Equal(new[] { "back", "down" }, Sorted(regions["search"].Moves.Keys));
            Assert.All(regions["search"].Moves.Values, targets => Assert.Equal(new[] { "main" }, HomeLayoutTests.Targets(targets)));

            // What each carries: A on a tile opens it; Enter searches at once and typing once it pauses.
            Assert.Equal(new[] { "store.open" }, regions["main"].Carries);
            Assert.Equal(new[] { "store.search", "store.search.typed" }, Sorted(regions["search"].Carries));
        }

        [Fact]
        public void EveryPartAndSmartPrimitiveIsPlacedExactlyOnce()
        {
            var placed = StoreLayout.Placed(DefaultStore());
            Assert.Equal(StoreLayout.Parts.Count + StoreLayout.Smart.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(StoreLayout.Placed(StoreLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheLastResortIsTheLayout()
        {
            // When the layout can't be used, the Store is still arranged, moves and starts exactly as the layout has it.
            var layout = DefaultStore();
            var lastResort = StoreLayout.LastResort();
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
            StoreLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
        }

        // ── The development theme's Store ─────────────────────────────────────

        /// <summary>
        /// The development theme draws the Store's games as a carousel of its own between the search bar and the shelves,
        /// from a small JSON tile (the name, the price, the wide art), keeping its own pick, with A opening the game.
        /// </summary>
        [Fact]
        public void TheDevelopmentStoreDrawsItsGamesAsACarouselAboveTheShelves()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(DevId)!, Find);
            Assert.Empty(loaded.Problems.Select(p => p.ToString()));
            var result = StoreLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            var plan = result.Plan!;
            Assert.Equal("layouts/store.json", plan.File);

            // The header row, the carousel's row as tall as its tiles, and the shelves; every piece once, under the IDs the
            // shell's code reads, starting on the shelves (StoreLayout.Check, which Build ran).
            Assert.Equal(new[] { Px(44), Auto, Star(1) }, plan.Root.Rows);
            Assert.All(StoreLayout.Placed(plan), placed => Assert.Equal(1, placed.Value));
            Assert.Equal(new[] { ScreenRegions.Search, "games", ScreenRegions.Main }, plan.Regions.Select(r => r.Id));
            Assert.Equal(ScreenRegions.Main, plan.FocusStart);

            var games = plan.Find("games")!;
            Assert.Equal(("carousel", 1, "store-game-tile", 14d), (games.Type, games.Placement.Row, games.Template, games.Spacing));
            Assert.Equal("store.games", games.Binds["items"]);
            Assert.False(games.Binds.ContainsKey("selected")); // the Store keeps no place for it: the carousel keeps its own pick
            Assert.Equal("store.games", games.When!.Feed);
            var tile = plan.Templates["store-game-tile"];
            Assert.Equal((240d, 135d), (tile.Root.Placement.Width, tile.Root.Placement.Height));

            // A on the carousel opens its picked game: the shell runs store.open with it.
            var region = plan.Regions.Single(r => r.Id == "games");
            Assert.True(region.Generic);
            Assert.Equal("activate", region.ButtonFor(PadButton.A));
            Assert.Equal(new[] { "activate" }, LayoutCatalog.ItemTakers(StoreLayout.Surface, "store.games", region.Buttons));
            Assert.Contains("store.open", region.Carries);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheDevelopmentStoresMovesGoBetweenTheSearchBarTheCarouselAndTheShelves(bool carousel)
        {
            var plan = StoreLayout.Build(Find(DevId)!, Find).Plan!;
            // The carousel shows only while the Store has games to show; without it the moves go past it.
            var focus = FocusManagerTests.Cursor(FocusGraph.FromPlan(plan, showing: id => id != "games" || carousel));
            var main = new FocusSpot(false, ScreenRegions.Main);
            var games = new FocusSpot(false, "games");
            var search = new FocusSpot(false, ScreenRegions.Search);

            Assert.Equal(carousel ? "games" : ScreenRegions.Search, Go(focus, main, PadButton.Up));
            Assert.Equal(carousel ? "games" : ScreenRegions.Main, Go(focus, search, PadButton.Down));
            Assert.Equal(ScreenRegions.Main, Go(focus, search, PadButton.B));
            if (carousel)
            {
                Assert.Equal(ScreenRegions.Search, Go(focus, games, PadButton.Up));
                Assert.Equal(ScreenRegions.Main, Go(focus, games, PadButton.Down));
                // Past the carousel's ends nothing is named: it stays (B is the Store's own: it clears a search or goes Home).
                Assert.Equal("stay", Go(focus, games, PadButton.Left));
                Assert.Equal("stay", Go(focus, games, PadButton.Right));
            }
            // Up from the search bar goes on to the header, as Scarlett Default's does.
            Assert.Equal("power", Go(focus, search, PadButton.Up));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheDevelopmentStoresRequiredActionsAndTheHeaderAreInReachInsideItsFrame(bool downloads)
        {
            var frame = ShellLayout.Build(Find(DevId)!, Find).Plan!;
            var plan = StoreLayout.Build(Find(DevId)!, Find).Plan!;
            var focus = new FocusManager(FocusGraph.FromPlan(frame, showing: id => id != "downloads" || downloads));
            focus.Show(StoreLayout.Focus(plan));

            var reached = LayoutProofTests.Walk(focus);
            Assert.Equal(
                (downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" })
                    .Concat(new[] { "games", ScreenRegions.Main, ScreenRegions.Search }),
                reached.OrderBy(s => !s.InFrame).ThenBy(s => s.Region, StringComparer.Ordinal).Select(s => s.Region));
            var regions = plan.Regions.ToDictionary(r => r.Id!);
            var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
            var required = LayoutCatalog.Surfaces[StoreLayout.Surface].Actions.Where(a => a.Required).Select(a => a.Id).ToList();
            Assert.NotEmpty(required);
            Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach."));
            // The carousel's own store.open counts, now that the Store runs what a region it doesn't supply binds.
            Assert.Contains("store.open", regions["games"].Carries);
        }

        [Fact]
        public void ThePackageIsReadOnceForTheShellAndTheStore()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            var store = StoreLayout.Resolve(loaded);
            Assert.Empty(store.Problems);
            Assert.Equal("layouts/store.json", store.Plan!.File);
        }

        [Fact]
        public void APlanThatLeavesOutAPieceRenamesARegionOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/store.json", "store", "default", new PlanNode("grid", at)
            {
                Children = new[]
                {
                    new PlanNode("shelves", at + ".children[0]") { Id = "rows" },
                    new PlanNode("shelves", at + ".children[1]") { Id = "main" },
                    new PlanNode("part", at + ".children[2]") { Name = StoreLayout.Title },
                },
            }) { FocusStart = "rows" };
            var problems = new List<LayoutProblem>();
            StoreLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The status line and the search bar left out, the shelves placed twice, the first shelves' id and the start.
            Assert.Equal(5, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains("\"shelves\" 2 times", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Message.Contains(StoreLayout.Status, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Message.Contains("\"searchBar\"", StringComparison.Ordinal));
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
            // The old ScreenRegions.Searchable, as the Store had it: Up from the shelves onto the box, which always shows; Down and
            // B back; Up from the box to the header's last button; nothing else leaves the shelves but Up.
            var focus = FocusManagerTests.Cursor(FocusManagerTests.StoreGraph(), downloads);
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
            // From the header, Down and B go into the Store where it starts.
            Assert.Equal("main", Go(focus, new FocusSpot(true, "settings"), PadButton.Down));
            Assert.Equal("main", Go(focus, new FocusSpot(true, "power"), PadButton.B));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheStoresRegionsAndTheHeaderAreInTheCursorsReach(bool downloads)
        {
            var plan = DefaultStore();
            var reached = LayoutProofTests.Walk(FocusManagerTests.Cursor(StoreLayout.Focus(plan), downloads));
            Assert.Equal(
                (downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" })
                    .Concat(new[] { ScreenRegions.Main, ScreenRegions.Search }),
                reached.OrderBy(s => !s.InFrame).ThenBy(s => s.Region, StringComparer.Ordinal).Select(s => s.Region));

            var regions = plan.Regions.ToDictionary(r => r.Id!);
            var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
            var required = LayoutCatalog.Surfaces["store"].Actions.Where(a => a.Required).Select(a => a.Id).ToList();
            Assert.Equal(new[] { "store.open" }, required);
            Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach."));
        }

        // ── The catalog and the validator ───────────────────────────────────

        [Fact]
        public void TheStoresPartsAreTheOnesItsLayoutPlaces()
        {
            var store = LayoutCatalog.Surfaces["store"];
            Assert.Equal(new[] { "store.status", "store.title" }, Sorted(store.Parts.Keys));
            Assert.Equal(Sorted(StoreLayout.Parts), Sorted(store.Parts.Keys));
            Assert.All(store.Parts.Values, p => Assert.False(p.TakesCursor || p.Later));
            Assert.All(store.Parts.Values, p => Assert.Empty(p.Carries));
        }

        [Fact]
        public void TheSearchBarAndTheShelvesAreTheStoresOwnThere()
        {
            var store = LayoutCatalog.Surfaces["store"];
            var expected = new Dictionary<string, string[]>
            {
                ["searchBar"] = new[] { "search=store.search", "typed=store.search.typed" },
                ["shelves"] = new[] { "activate=store.open", "items=store.sections" },
            };
            foreach (var (type, values) in expected)
            {
                var spec = LayoutCatalog.NodeTypes[type];
                Assert.True(spec.TakesCursor);
                Assert.Equal(values, Sorted(spec.Availability!["store"].Select(kv => $"{kv.Key}={kv.Value}")));
                Assert.All(spec.Availability["store"].Values, only => Assert.True(store.HasFeed(only!) || store.HasAction(only!), only));
                Assert.Contains(type, LayoutResolver.Supplied);
                Assert.Contains(type, LayoutResolver.Drawn);
                Assert.Equal(1, StoreLayout.Smart.Count(t => t == type));
            }
        }

        private static List<LayoutProblem> Validate(string surface, string variant)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/test.json", $$"""{ "surface": "{{surface}}", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            return LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
        }

        [Fact]
        public void TheShelvesArentAvailableOnScreensThatDontHaveThem()
        {
            var problems = Validate("friends", """{ "type": "layer", "children": [ { "type": "shelves" } ] }""");
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].type" && p.Message.Contains("store", StringComparison.Ordinal));
            // Each screen's shelves take only its own feed: the Store's can't show Game Pass's.
            problems = Validate("store", """{ "type": "layer", "children": [ { "type": "shelves", "items": "gamepass.shelves" } ] }""");
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].items");
        }

        [Fact]
        public void TheStoresControlsTakeOnlyTheStoresOwnFeedsAndActions()
        {
            var problems = Validate("store", """
                { "type": "layer", "focus": { "start": "main" }, "children": [
                  { "type": "shelves", "id": "main", "items": "store.front", "activate": "store.open", "x": "store.open", "up": "search" },
                  { "type": "searchBar", "id": "search", "typed": "store.search", "down": "main" } ] }
                """);
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].items" && p.Message.Contains("store.sections", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[0].x");
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.children[1].typed" && p.Message.Contains("store.search.typed", StringComparison.Ordinal));
            Assert.DoesNotContain(problems, p => p.IsError && p.Path.StartsWith("$.variants.default.children[0].activate", StringComparison.Ordinal));
        }
    }
}
