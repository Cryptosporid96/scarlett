using Scarlett.Layout;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's Settings and side panel layouts to today's code: the numbers SettingsView and PadPanel
    /// set before they were drawn from their layouts, in the same containers and order, every piece placed once, the
    /// regions their code reads by ID, and no problems; the last-resort arrangements to the same; the moves Settings made
    /// between its rail, its page and its tiles; and Settings' model to its change notice.
    /// </summary>
    public sealed class SettingsLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultSettings()
        {
            var result = SettingsLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        private static LayoutPlan DefaultPanel()
        {
            var result = PanelLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        private static PlanNode Child(PlanNode parent, int index, string type, string? name = null)
        {
            var node = parent.Children[index];
            Assert.Equal((type, name), (node.Type, node.Name));
            return node;
        }

        private static readonly PlanLength Auto = new(PlanLengthKind.Auto, 1);
        private static PlanLength Star(double share) => new(PlanLengthKind.Star, share);

        private static string[] Sorted(IEnumerable<string> names) => names.OrderBy(n => n, StringComparer.Ordinal).ToArray();

        // ── Settings ─────────────────────────────────────────────────────────

        [Fact]
        public void ScarlettDefaultsSettingsLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultSettings();
            Assert.Equal("layouts/settings.json", plan.File);
            Assert.Equal(("settings", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void SettingsIsArrangedAsTodaysCodeWas()
        {
            // Below the head, which is SettingsView's own. Before, the rail was the first of three columns of one grid, 236
            // wide and 18 from the next (its ColumnSpacing), and the rows and preview had the other two, which are the
            // page's own grid now. A column as wide as the rail (236, and 18 of margin) gives the page the same room, and
            // with the rail left out (the hub) the page and the tiles have it all, as they had.
            var root = DefaultSettings().Root;
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { Auto, Star(1) }, root.Columns);
            Assert.Null(root.Rows);
            Assert.Null(root.ColumnSpacing);
            Assert.Null(root.RowSpacing);
            Assert.Equal(3, root.Children.Count);

            Assert.Equal(new PlanPlacement { Width = 236, Margin = new PlanThickness(0, 0, 18, 0) }, Child(root, 0, "part", SettingsLayout.Rail).Placement);
            Assert.Equal(new PlanPlacement { Column = 1 }, Child(root, 1, "part", SettingsLayout.Page).Placement);
            // The tiles in the page's place, over it, as they were over it before.
            Assert.Equal(new PlanPlacement { Column = 1 }, Child(root, 2, "part", SettingsLayout.Hub).Placement);
            Assert.All(root.Children, n => Assert.True(n.When == null && n.Padding == null && n.Children.Count == 0));
        }

        [Fact]
        public void SettingsRegionsMovesAndActionsAreTheOnesItsCodeReads()
        {
            var plan = DefaultSettings();
            Assert.Equal(SettingsLayout.RailId, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            Assert.Equal(new[] { ("rail", SettingsLayout.Rail), ("page", SettingsLayout.Page), ("hub", SettingsLayout.Hub) },
                plan.Regions.Select(r => (r.Id!, r.Name!)));
            var regions = plan.Regions.ToDictionary(r => r.Id!);

            // The rail: → (and A) into the page. B closes Settings, so it names no move.
            Assert.Equal(new[] { "right" }, regions["rail"].Moves.Keys);
            Assert.Equal(new[] { "page" }, HomeLayoutTests.Targets(regions["rail"].Moves["right"]));
            // The page: ← to the rail, B to the rail or, in the hub layout, the tiles.
            Assert.Equal(new[] { "back", "left" }, Sorted(regions["page"].Moves.Keys));
            Assert.Equal(new[] { "rail" }, HomeLayoutTests.Targets(regions["page"].Moves["left"]));
            Assert.Equal(new[] { "rail", "hub" }, HomeLayoutTests.Targets(regions["page"].Moves["back"]));
            // The tiles: A opens a category (its page then has the cursor); B closes Settings.
            Assert.Empty(regions["hub"].Moves);

            // LB / RB step the categories on the rail and on a page; the rail's and the tiles' picks open one.
            Assert.Equal(new[] { "settings.category.next", "settings.category.previous", "settings.category.select" }, Sorted(regions["rail"].Carries));
            Assert.Equal(new[] { "settings.category.next", "settings.category.previous" }, Sorted(regions["page"].Carries));
            Assert.Equal(new[] { "settings.category.select" }, regions["hub"].Carries);
        }

        /// <summary>
        /// Today's moves between Settings' regions, written down from SettingsView before it read them from its layout:
        /// region, press, the hub layout or not, whether the category's page can take the cursor, and where it went
        /// (null: it stayed, and the press did what it did before: B on the rail or the tiles closes Settings, ← on a hub
        /// page does nothing).
        /// </summary>
        public static readonly TheoryData<string, string, bool, bool, string?> TodaysMoves = new()
        {
            // The rail layout.
            { "rail", "right", false, true, "page" },
            { "rail", "right", false, false, null },   // A category whose rows can't be used keeps the cursor on the rail.
            { "rail", "back", false, true, null },
            { "rail", "left", false, true, null },
            { "rail", "up", false, true, null },
            { "rail", "down", false, true, null },
            { "page", "left", false, true, "rail" },
            { "page", "back", false, true, "rail" },
            { "page", "right", false, true, null },
            { "page", "up", false, true, null },
            { "page", "down", false, true, null },
            // The hub layout.
            { "page", "back", true, true, "hub" },
            { "page", "left", true, true, null },
            { "page", "right", true, true, null },
            { "hub", "back", true, true, null },
            { "hub", "right", true, true, null },
            { "hub", "left", true, true, null },
            { "hub", "up", true, true, null },
            { "hub", "down", true, true, null },
        };

        [Theory]
        [MemberData(nameof(TodaysMoves))]
        public void SettingsMovesBetweenItsRegionsAsItDidBefore(string from, string move, bool hub, bool pageTakesCursor, string? to)
        {
            foreach (var plan in new[] { DefaultSettings(), SettingsLayout.LastResort() })
                Assert.Equal(to, SettingsLayout.Move(SettingsLayout.Focus(plan, hub, () => pageTakesCursor), from, move));
        }

        [Fact]
        public void EverySettingsPartIsPlacedExactlyOnce()
        {
            var placed = SettingsLayout.Placed(DefaultSettings());
            Assert.Equal(SettingsLayout.Parts.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(SettingsLayout.Placed(SettingsLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void SettingsLastResortIsTheLayout()
        {
            var layout = DefaultSettings();
            var lastResort = SettingsLayout.LastResort();
            AssertSamePlan(layout, lastResort);
            var problems = new List<LayoutProblem>();
            SettingsLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
        }

        [Fact]
        public void ASettingsPlanThatLeavesOutAPartRenamesARegionOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/settings.json", "settings", "default", new PlanNode("grid", at)
            {
                Children = new[]
                {
                    new PlanNode("part", at + ".children[0]") { Name = SettingsLayout.Rail, Id = "categories" },
                    new PlanNode("part", at + ".children[1]") { Name = SettingsLayout.Page, Id = "page" },
                },
            }) { FocusStart = "page" };
            var problems = new List<LayoutProblem>();
            SettingsLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The hub left out, the rail's id and the start.
            Assert.Equal(3, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains(SettingsLayout.Hub, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".children[0].id" && p.Message.Contains("\"rail\"", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsSettings()
        {
            // The development theme has no settings.json: it inherits Scarlett Default's, with no problems. Its panels are
            // its own (ThemeLayoutSourcesTests).
            var settings = SettingsLayout.Build(Find(DevId)!, Find);
            Assert.Empty(settings.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/settings.json", settings.Plan!.File);
            AssertSamePlan(DefaultSettings(), settings.Plan);
        }

        [Fact]
        public void ThePackageIsReadOnceForSettingsAndThePanelsToo()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            Assert.Equal("layouts/settings.json", SettingsLayout.Resolve(loaded).Plan!.File);
            Assert.Equal("layouts/panel.json", PanelLayout.Resolve(loaded).Plan!.File);
        }

        // ── Side panels ──────────────────────────────────────────────────────

        [Fact]
        public void ScarlettDefaultsPanelLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultPanel();
            Assert.Equal("layouts/panel.json", plan.File);
            Assert.Equal(("panel", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void APanelIsArrangedAsTodaysCodeWas()
        {
            // PadPanel itself (its padding, width and side are its own): four rows, all as tall as they need but the
            // list's, which takes the rest.
            var root = DefaultPanel().Root;
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { Auto, Auto, Star(1), Auto }, root.Rows);
            Assert.Null(root.Columns);
            Assert.Null(root.RowSpacing);
            Assert.Null(root.ColumnSpacing);
            Assert.Equal(4, root.Children.Count);

            Assert.Equal(new PlanPlacement { Margin = new PlanThickness(16, 0, 0, 20) }, Child(root, 0, "part", PanelLayout.Title).Placement);
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(root, 1, "part", PanelLayout.Extra).Placement);
            var list = Child(root, 2, PanelLayout.List);
            Assert.Equal(new PlanPlacement { Row = 2 }, list.Placement);
            Assert.Equal(PanelLayout.ListId, list.Id);
            Assert.Empty(list.Binds);
            Assert.Equal(new PlanPlacement { Row = 3, Margin = new PlanThickness(16, 12, 0, 0) }, Child(root, 3, "part", PanelLayout.Hints).Placement);

            // What the panel's code reads: the rows it resizes in an embedded page, and the list's place, which a body takes.
            var frame = PanelLayout.FrameOf(DefaultPanel());
            Assert.Equal((1, 2), (frame.ExtraRow, frame.ListRow));
            Assert.Equal(new PlanPlacement { Row = 2 }, frame.ListNode.Placement);
        }

        [Fact]
        public void APanelHasOneRegionItsList()
        {
            var plan = DefaultPanel();
            Assert.Equal(PanelLayout.ListId, plan.FocusStart);
            var region = Assert.Single(plan.Regions);
            Assert.Equal((PanelLayout.ListId, PanelLayout.List), (region.Id!, region.Type));
            Assert.Empty(region.Moves);
            Assert.Empty(region.Carries);
        }

        [Fact]
        public void EveryPanelPieceIsPlacedExactlyOnceAndTheLastResortIsTheLayout()
        {
            var placed = PanelLayout.Placed(DefaultPanel());
            Assert.Equal(PanelLayout.Parts.Count + PanelLayout.Smart.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));

            var lastResort = PanelLayout.LastResort();
            AssertSamePlan(DefaultPanel(), lastResort);
            var problems = new List<LayoutProblem>();
            PanelLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
            var frame = PanelLayout.FrameOf(lastResort);
            Assert.Equal((1, 2), (frame.ExtraRow, frame.ListRow));
            Assert.Equal(new PlanPlacement { Row = 2 }, frame.ListNode.Placement);
        }

        [Fact]
        public void APanelPlanAPanelCantDrawCantBeUsed()
        {
            var at = "$.variants.default";
            PlanNode Piece(int i, string type, string? name, PlanPlacement placement, string? id = null) =>
                new(type, $"{at}.children[{i}]") { Name = name, Placement = placement, Id = id };
            var rows = new[] { Auto, Auto, Star(1), Auto };

            // A stack around the title, the extra content in the list's row, and the list under another id.
            var plan = new LayoutPlan("layouts/panel.json", "panel", "default", new PlanNode("grid", at)
            {
                Rows = rows,
                Children = new[]
                {
                    new PlanNode("stack", at + ".children[0]") { Children = new[] { new PlanNode("part", at + ".children[0].children[0]") { Name = PanelLayout.Title } } },
                    Piece(1, "part", PanelLayout.Extra, new PlanPlacement { Row = 2 }),
                    Piece(2, PanelLayout.List, null, new PlanPlacement { Row = 2 }, "rows"),
                    Piece(3, "part", PanelLayout.Hints, new PlanPlacement { Row = 3 }),
                },
            }) { FocusStart = "rows" };
            var problems = new List<LayoutProblem>();
            PanelLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            Assert.Contains(problems, p => p.Path == at + ".children[0]");
            Assert.Contains(problems, p => p.Path == at + ".children[1].row");
            Assert.Contains(problems, p => p.Path == at + ".children[2].id");
            Assert.Contains(problems, p => p.Path == at + ".focus.start");

            // A list in a row the grid hasn't, and a root with padding of its own.
            problems.Clear();
            PanelLayout.Check(plan with
            {
                Root = new PlanNode("grid", at)
                {
                    Rows = rows,
                    Children = new[]
                    {
                        Piece(0, "part", PanelLayout.Title, PlanPlacement.None),
                        Piece(1, "part", PanelLayout.Extra, new PlanPlacement { Row = 1 }),
                        Piece(2, PanelLayout.List, null, new PlanPlacement { Row = 4 }, PanelLayout.ListId),
                        Piece(3, "part", PanelLayout.Hints, new PlanPlacement { Row = 3 }),
                    },
                },
                FocusStart = PanelLayout.ListId,
            }, problems);
            Assert.Equal(new[] { at + ".children[2].row" }, problems.Select(p => p.Path));
            problems.Clear();
            PanelLayout.Check(plan with { Root = PanelLayout.LastResort().Root with { Path = at, Padding = new PlanThickness(1, 1, 1, 1) }, FocusStart = PanelLayout.ListId },
                problems);
            Assert.Equal(new[] { at }, problems.Select(p => p.Path));
        }

        // ── What the validator says about the panels' list ──────────────────

        private static List<LayoutProblem> Validate(string surface, string variant)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/test.json", $$"""{ "surface": "{{surface}}", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            return LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
        }

        [Fact]
        public void ThePadListIsOnlyAPanelsOwnForNow()
        {
            var elsewhere = Validate("store", """{ "type": "layer", "children": [ { "type": "padList" } ] }""");
            Assert.Contains(elsewhere, p => p.IsError && p.Path == "$.variants.default.children[0].type" && p.Message.Contains("panel", StringComparison.Ordinal));

            var bound = Validate("panel", """
                { "type": "grid", "focus": { "start": "list" }, "children": [ { "type": "padList", "id": "list", "items": "settings.categories" } ] }
                """);
            Assert.Contains(bound, p => p.IsError && p.Path == "$.variants.default.children[0].items");
        }

        // ── Settings' change notice ─────────────────────────────────────────

        [Fact]
        public void SettingsFeedChangedNamesEachChangedFeedOnceAndNothingElse()
        {
            var model = new SettingsViewModel();
            var told = new List<string>();
            model.FeedChanged += told.Add;
            var rail = new[] { "home", "performance", "system" };
            var hub = new[] { "home", "sleep", "performance", "system" };

            void Check(string what, Action call, params string[] expected)
            {
                told.Clear();
                call();
                Assert.True(told.Count == told.Distinct().Count(), $"{what}: a feed was announced twice: {string.Join(", ", told)}");
                Assert.True(Sorted(expected).SequenceEqual(Sorted(told)), $"{what}: expected {string.Join(", ", expected)}; announced {string.Join(", ", told)}");
            }

            Check("open on the rail", () => model.Open(false, rail, null, null, (_, _) => false),
                SettingsViewModel.CategoriesFeed, SettingsViewModel.CategoryFeed);
            Check("next", () => model.Run(SettingsViewModel.NextCategory), SettingsViewModel.CategoryFeed);
            Check("previous", () => model.Run(SettingsViewModel.PreviousCategory), SettingsViewModel.CategoryFeed);
            Check("select the one open", () => model.Run(SettingsViewModel.SelectCategory, "home"));
            Check("select one not shown", () => model.Run(SettingsViewModel.SelectCategory, "sleep"));
            // The view moving onto the category the model picked says nothing more.
            model.Moved = index => model.Show(index);
            Check("select System", () => model.Run(SettingsViewModel.SelectCategory, "system"), SettingsViewModel.CategoryFeed);
            Check("the view shows Home", () => model.Show(0), SettingsViewModel.CategoryFeed);
            Check("the view shows Home again", () => model.Show(0));
            Check("rebuilt the same", () => model.Rebuilt(new[] { "home", "performance", "system" }));
            Check("rebuilt without Home", () => model.Rebuilt(new[] { "performance", "system" }), SettingsViewModel.CategoriesFeed, SettingsViewModel.CategoryFeed);
            Check("switched to the hub at System", () => model.Open(true, hub, "system", null, (_, _) => false),
                SettingsViewModel.LayoutFeed, SettingsViewModel.CategoriesFeed, SettingsViewModel.CategoryFeed);
        }

        [Fact]
        public void SettingsModelWorksTheSameWithNothingListening()
        {
            var model = new SettingsViewModel();
            Assert.Equal(1, model.Open(false, new[] { "home", "system" }, "system", null, (_, _) => false));
            Assert.True(model.Run(SettingsViewModel.NextCategory));
            Assert.Equal("home", model.Selected);
            Assert.Equal((0, true), model.Rebuilt(new[] { "home" }));
        }

        // ── Helpers ─────────────────────────────────────────────────────────

        private static void AssertSamePlan(LayoutPlan expected, LayoutPlan actual)
        {
            AssertSame(expected.Root, actual.Root);
            Assert.Equal(expected.FocusStart, actual.FocusStart);
            Assert.Equal(expected.Regions.Select(r => (r.Id, r.Type, r.Name)), actual.Regions.Select(r => (r.Id, r.Type, r.Name)));
            for (int i = 0; i < expected.Regions.Count; i++)
            {
                Assert.Equal(expected.Regions[i].Buttons.OrderBy(kv => kv.Key), actual.Regions[i].Buttons.OrderBy(kv => kv.Key));
                Assert.Equal(Sorted(expected.Regions[i].Carries), Sorted(actual.Regions[i].Carries));
            }
        }

        private static void AssertSame(PlanNode expected, PlanNode actual)
        {
            Assert.Equal((expected.Type, expected.Name, expected.Id), (actual.Type, actual.Name, actual.Id));
            Assert.Equal(expected.Placement, actual.Placement);
            Assert.Equal(expected.Padding, actual.Padding);
            Assert.Equal(expected.When, actual.When);
            Assert.Equal(expected.Rows, actual.Rows);
            Assert.Equal(expected.Columns, actual.Columns);
            Assert.Equal(expected.RowSpacing, actual.RowSpacing);
            Assert.Equal(expected.ColumnSpacing, actual.ColumnSpacing);
            Assert.Equal(expected.TakesCursor, actual.TakesCursor);
            Assert.Equal(expected.Binds.OrderBy(kv => kv.Key), actual.Binds.OrderBy(kv => kv.Key));
            Assert.Equal(Sorted(expected.Moves.Keys), Sorted(actual.Moves.Keys));
            foreach (var (move, targets) in expected.Moves) Assert.Equal(HomeLayoutTests.Targets(targets), HomeLayoutTests.Targets(actual.Moves[move]));
            Assert.Equal(expected.Children.Count, actual.Children.Count);
            for (int i = 0; i < expected.Children.Count; i++) AssertSame(expected.Children[i], actual.Children[i]);
        }
    }
}
