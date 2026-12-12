using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's in-game menu layout to the full menu's top bar as its code built it before: the bar in a
    /// row as tall as it is (the bar keeps the top bar's token as its height) and the page (the tab's contents and the
    /// hints) in the rest, each placed once, with the page as the one region, where the cursor starts, carrying every
    /// Required action, and no problems; and the last-resort arrangement to the same. The menu's cursor moved on screen
    /// among the page's items before and still does, so there is no move between regions to hold.
    /// </summary>
    public sealed class GameMenuLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        internal static LayoutPlan DefaultMenu()
        {
            var result = GameMenuLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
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
        private static readonly PlanLength Star = new(PlanLengthKind.Star, 1);

        [Fact]
        public void ScarlettDefaultsMenuLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultMenu();
            Assert.Equal("layouts/gamemenu.json", plan.File);
            Assert.Equal(("game-menu", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void TheFullMenuIsArrangedAsItsTopBarWas()
        {
            var root = DefaultMenu().Root;

            // The frame's grid itself (the host the menu's code makes): the bar's row, then the rest.
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { Auto, Star }, root.Rows);
            Assert.Null(root.Columns);
            Assert.Null(root.RowSpacing);
            Assert.Null(root.ColumnSpacing);
            Assert.Equal(2, root.Children.Count);

            Assert.Equal(PlanPlacement.None, Child(root, 0, "part", GameMenuLayout.Tabs).Placement);
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(root, 1, "part", GameMenuLayout.Page).Placement);
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null && n.Padding == null));
        }

        [Fact]
        public void ThePageIsTheOneRegionAndCarriesEveryRequiredAction()
        {
            var plan = DefaultMenu();
            Assert.Equal(GameMenuLayout.PageRegion, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            var region = Assert.Single(plan.Regions);
            Assert.Equal((GameMenuLayout.PageRegion, "part", GameMenuLayout.Page), (region.Id, region.Type, region.Name));
            // No move between regions: the menu's cursor moves on screen among the page's items, LB / RB step the tabs.
            Assert.Empty(region.Moves);
            var surface = LayoutCatalog.Surfaces[GameMenuLayout.Surface];
            Assert.All(surface.Actions.Where(a => a.Required), a => Assert.Contains(a.Id, region.Carries));
        }

        [Fact]
        public void EveryPartIsPlacedExactlyOnce()
        {
            var placed = GameMenuLayout.Placed(DefaultMenu());
            Assert.Equal(GameMenuLayout.Parts.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(GameMenuLayout.Placed(GameMenuLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheLastResortIsTheLayout()
        {
            AssertLastResort(DefaultMenu(), GameMenuLayout.LastResort(), GameMenuLayout.Check);
        }

        internal static void AssertLastResort(LayoutPlan layout, LayoutPlan lastResort, Action<LayoutPlan, List<LayoutProblem>> check)
        {
            AssertSame(layout.Root, lastResort.Root);
            Assert.Equal(layout.FocusStart, lastResort.FocusStart);
            Assert.Equal(layout.Regions.Select(r => (r.Id, r.Type, r.Name)), lastResort.Regions.Select(r => (r.Id, r.Type, r.Name)));
            for (int i = 0; i < layout.Regions.Count; i++)
            {
                Assert.Equal(layout.Regions[i].Buttons.OrderBy(kv => kv.Key), lastResort.Regions[i].Buttons.OrderBy(kv => kv.Key));
                Assert.Equal(layout.Regions[i].Carries.OrderBy(a => a), lastResort.Regions[i].Carries.OrderBy(a => a));
                Assert.Empty(lastResort.Regions[i].Moves);
            }
            var problems = new List<LayoutProblem>();
            check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
        }

        private static void AssertSame(PlanNode expected, PlanNode actual)
        {
            Assert.Equal((expected.Type, expected.Name, expected.Id), (actual.Type, actual.Name, actual.Id));
            Assert.Equal(expected.Placement, actual.Placement);
            Assert.Equal(expected.Padding, actual.Padding);
            Assert.Equal(expected.Rows, actual.Rows);
            Assert.Equal(expected.Columns, actual.Columns);
            Assert.Equal(expected.RowSpacing, actual.RowSpacing);
            Assert.Equal(expected.ColumnSpacing, actual.ColumnSpacing);
            Assert.Equal(expected.TakesCursor, actual.TakesCursor);
            Assert.Equal(expected.Moves.Keys.OrderBy(k => k), actual.Moves.Keys.OrderBy(k => k));
            Assert.Equal(expected.Children.Count, actual.Children.Count);
            for (int i = 0; i < expected.Children.Count; i++) AssertSame(expected.Children[i], actual.Children[i]);
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsMenu()
        {
            var result = GameMenuLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/gamemenu.json", result.Plan!.File);
            AssertSame(DefaultMenu().Root, result.Plan.Root);
        }

        [Fact]
        public void ThePackageIsReadOnceForTheShellAndTheMenu()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            var menu = GameMenuLayout.Resolve(loaded);
            Assert.Empty(menu.Problems);
            Assert.Equal("layouts/gamemenu.json", menu.Plan!.File);
        }

        [Fact]
        public void APlanThatLeavesOutAPartAddsARegionOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/gamemenu.json", "game-menu", "default", new PlanNode("grid", at)
            {
                Children = new[]
                {
                    new PlanNode("part", at + ".children[0]") { Name = GameMenuLayout.Page, Id = "rows", TakesCursor = true },
                    new PlanNode("button", at + ".children[1]") { Id = "extra", TakesCursor = true },
                },
            }) { FocusStart = "rows" };
            var problems = new List<LayoutProblem>();
            GameMenuLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The tab bar left out, the page's id, the button that would take the cursor, and the start.
            Assert.Equal(4, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains(GameMenuLayout.Tabs, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".children[0].id");
            Assert.Contains(problems, p => p.Path == at + ".children[1]");
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        [Fact]
        public void TheMenusPartsAreTheOnesItsLayoutPlaces()
        {
            var menu = LayoutCatalog.Surfaces[GameMenuLayout.Surface];
            Assert.Equal(new[] { "gamemenu.page", "gamemenu.tabs", "gamemenu.tileGrid" }, menu.Parts.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(GameMenuLayout.Parts.OrderBy(k => k, StringComparer.Ordinal),
                menu.Parts.Values.Where(p => !p.Later).Select(p => p.Name).OrderBy(k => k, StringComparer.Ordinal));
            // The page takes the cursor and carries every action; the bar is only shown (LB / RB are the menu's own).
            Assert.True(menu.Parts[GameMenuLayout.Page].TakesCursor);
            Assert.Equal(menu.Actions.Select(a => a.Id).OrderBy(a => a, StringComparer.Ordinal),
                menu.Parts[GameMenuLayout.Page].Carries.OrderBy(a => a, StringComparer.Ordinal));
            Assert.False(menu.Parts[GameMenuLayout.Tabs].TakesCursor);
            Assert.Empty(menu.Parts[GameMenuLayout.Tabs].Carries);
        }


        // ── Quick access, the card ───────────────────────────────────────────

        internal static LayoutPlan DefaultCard()
        {
            var result = QuickAccessLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        [Fact]
        public void ScarlettDefaultsCardLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultCard();
            Assert.Equal("layouts/quickaccess.json", plan.File);
            Assert.Equal(("quick-access", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void TheCardsInsideIsArrangedAsItsCodeDidIt()
        {
            var root = DefaultCard().Root;

            // The card's own grid (its padding stays the card's): four rows, the page's taking the rest.
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { Auto, Star, Auto, Auto }, root.Rows);
            Assert.Null(root.Columns);
            Assert.Null(root.RowSpacing);
            Assert.Equal(4, root.Children.Count);

            // The tab strip 10 over the page, the Full menu row, and the foot 12 under what is above it.
            Assert.Equal(new PlanPlacement { Margin = new PlanThickness(0, 0, 0, 10) }, Child(root, 0, "part", QuickAccessLayout.Tabs).Placement);
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(root, 1, "part", QuickAccessLayout.Page).Placement);
            Assert.Equal(new PlanPlacement { Row = 2 }, Child(root, 2, "part", QuickAccessLayout.FullMenu).Placement);
            Assert.Equal(new PlanPlacement { Row = 3, Margin = new PlanThickness(0, 12, 0, 0) }, Child(root, 3, "part", QuickAccessLayout.Foot).Placement);
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null && n.Padding == null));
        }

        [Fact]
        public void TheCardsPageIsItsOneRegionAndCarriesEveryRequiredAction()
        {
            var plan = DefaultCard();
            Assert.Equal(QuickAccessLayout.PageRegion, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            var region = Assert.Single(plan.Regions);
            Assert.Equal((QuickAccessLayout.PageRegion, "part", QuickAccessLayout.Page), (region.Id, region.Type, region.Name));
            // No move between regions: the Full menu row is one of the page's items to the card's cursor (and Y from anywhere).
            Assert.Empty(region.Moves);
            var surface = LayoutCatalog.Surfaces[QuickAccessLayout.Surface];
            Assert.All(surface.Actions.Where(a => a.Required), a => Assert.Contains(a.Id, region.Carries));
        }

        [Fact]
        public void EveryCardPartIsPlacedExactlyOnce()
        {
            var placed = QuickAccessLayout.Placed(DefaultCard());
            Assert.Equal(QuickAccessLayout.Parts.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(QuickAccessLayout.Placed(QuickAccessLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheCardsLastResortIsTheLayout()
        {
            AssertLastResort(DefaultCard(), QuickAccessLayout.LastResort(), QuickAccessLayout.Check);
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsCard()
        {
            var result = QuickAccessLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/quickaccess.json", result.Plan!.File);
            AssertSame(DefaultCard().Root, result.Plan.Root);
        }

        [Fact]
        public void TheCardIsResolvedFromTheShellsLoad()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            var card = QuickAccessLayout.Resolve(loaded);
            Assert.Empty(card.Problems);
            Assert.Equal("layouts/quickaccess.json", card.Plan!.File);
        }

        [Fact]
        public void ACardPlanThatLeavesOutAPartOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/quickaccess.json", "quick-access", "default", new PlanNode("grid", at)
            {
                Children = new[]
                {
                    new PlanNode("part", at + ".children[0]") { Name = QuickAccessLayout.Page, Id = "page", TakesCursor = true },
                    new PlanNode("part", at + ".children[1]") { Name = QuickAccessLayout.Tabs },
                },
            }) { FocusStart = "tabs" };
            var problems = new List<LayoutProblem>();
            QuickAccessLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The Full menu row and the foot left out, and the start.
            Assert.Equal(3, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains(QuickAccessLayout.FullMenu, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Message.Contains(QuickAccessLayout.Foot, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        [Fact]
        public void TheCardsPartsAreTheOnesItsLayoutPlaces()
        {
            var card = LayoutCatalog.Surfaces[QuickAccessLayout.Surface];
            Assert.Equal(QuickAccessLayout.Parts.OrderBy(k => k, StringComparer.Ordinal),
                card.Parts.Values.Where(p => !p.Later).Select(p => p.Name).OrderBy(k => k, StringComparer.Ordinal));
            // What is built per tab or per item, and the dim part over Home outside the card, is named for later.
            Assert.Equal(17, card.Parts.Values.Count(p => p.Later));
            Assert.All(card.Parts.Keys, name => Assert.StartsWith("quickaccess.", name, StringComparison.Ordinal));
            Assert.True(card.Parts[QuickAccessLayout.Page].TakesCursor);
            Assert.Equal(card.Actions.Select(a => a.Id).OrderBy(a => a, StringComparer.Ordinal),
                card.Parts[QuickAccessLayout.Page].Carries.OrderBy(a => a, StringComparer.Ordinal));
            Assert.All(card.Parts.Values.Where(p => p.Name != QuickAccessLayout.Page), p => Assert.False(p.TakesCursor));
            // The card is drawn from the in-game menu's model: the same feeds and actions.
            var menu = LayoutCatalog.Surfaces[GameMenuLayout.Surface];
            Assert.Equal(menu.Feeds, card.Feeds);
            Assert.Equal(menu.Actions, card.Actions);
        }
    }
}
