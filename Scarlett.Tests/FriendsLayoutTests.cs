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
    /// Holds Scarlett Default's Friends layout to today's Friends tab: the numbers FriendsSurface's page had before it was
    /// drawn from the layout, in the same containers and order, with every part placed once, the region the shell's code
    /// reads by ID and no problems; the last-resort arrangement to the same; the moves to the ones the plain tab made
    /// before (Up from the top of the list on to the header, nothing else); and the catalog's Friends parts.
    /// </summary>
    public sealed class FriendsLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultFriends()
        {
            var result = FriendsLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        private static PlanNode Child(PlanNode parent, int index, string type, string? name = null)
        {
            var node = parent.Children[index];
            Assert.Equal((type, name), (node.Type, node.Name));
            return node;
        }

        private static string[] Sorted(IEnumerable<string> ids) => ids.OrderBy(id => id, StringComparer.Ordinal).ToArray();

        [Fact]
        public void ScarlettDefaultsFriendsLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultFriends();
            Assert.Equal("layouts/friends.json", plan.File);
            Assert.Equal(("friends", "default"), (plan.Surface, plan.Variant));
            Assert.Empty(plan.Templates);
        }

        [Fact]
        public void TheTabIsArrangedAsItsPageWasBuilt()
        {
            var root = DefaultFriends().Root;

            // FriendsView itself (its margins stay in the XAML): a 430-pixel column and the rest, 28 apart.
            Assert.Equal("grid", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Padding);
            Assert.Null(root.When);
            Assert.Equal(new[] { new PlanLength(PlanLengthKind.Pixels, 430), new PlanLength(PlanLengthKind.Star, 1) }, root.Columns);
            Assert.Null(root.Rows);
            Assert.Equal(28.0, root.ColumnSpacing);
            Assert.Null(root.RowSpacing);
            Assert.Equal(2, root.Children.Count);

            // The first column: the chips in a row as tall as they need, centred down it, 12 over the list.
            var left = Child(root, 0, "grid");
            Assert.Equal(PlanPlacement.None, left.Placement);
            Assert.Equal(new[] { new PlanLength(PlanLengthKind.Auto, 1), new PlanLength(PlanLengthKind.Star, 1) }, left.Rows);
            Assert.Null(left.Columns);
            Assert.Equal(12.0, left.RowSpacing);
            Assert.Null(left.ColumnSpacing);
            Assert.Equal(2, left.Children.Count);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Center }, Child(left, 0, "part", FriendsLayout.Filters).Placement);
            Assert.Equal(new PlanPlacement { Row = 1 }, Child(left, 1, "part", FriendsLayout.List).Placement);

            // The panel in the second column.
            Assert.Equal(new PlanPlacement { Column = 1 }, Child(root, 1, "part", FriendsLayout.Spotlight).Placement);

            // Nothing else sets a stack's values, a padding or a "when".
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null && n.Padding == null));
        }

        [Fact]
        public void TheListIsTheOneRegionWithTheActionsTheTabRuns()
        {
            var plan = DefaultFriends();
            Assert.Equal(ScreenRegions.Main, plan.FocusStart);
            Assert.Empty(plan.FocusEnter);
            var region = Assert.Single(plan.Regions);
            Assert.Equal((ScreenRegions.Main, "part", FriendsLayout.List), (region.Id, region.Type, region.Name));
            // No move of its own: Up from the top of the list goes on to the header, and nothing else leaves it.
            Assert.Empty(region.Moves);
            Assert.Equal(new[]
                {
                    "friends.filter.next", "friends.filter.previous", "friends.play", "friends.profile", "friends.select", "friends.select.next",
                    "friends.select.previous",
                },
                Sorted(region.Carries));
        }

        [Fact]
        public void EveryPartIsPlacedExactlyOnce()
        {
            var placed = FriendsLayout.Placed(DefaultFriends());
            Assert.Equal(FriendsLayout.Parts.Count, placed.Count);
            Assert.All(placed, kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            Assert.All(FriendsLayout.Placed(FriendsLayout.LastResort()), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void TheLastResortIsTheLayout()
        {
            // When the layout can't be used, the tab is still arranged, moves and starts exactly as the layout has it.
            var layout = DefaultFriends();
            var lastResort = FriendsLayout.LastResort();
            AssertSame(layout.Root, lastResort.Root);
            Assert.Equal(layout.FocusStart, lastResort.FocusStart);
            Assert.Equal(layout.Regions.Select(r => (r.Id, r.Type, r.Name)), lastResort.Regions.Select(r => (r.Id, r.Type, r.Name)));
            for (int i = 0; i < layout.Regions.Count; i++)
            {
                Assert.Equal(layout.Regions[i].Buttons.OrderBy(kv => kv.Key), lastResort.Regions[i].Buttons.OrderBy(kv => kv.Key));
                Assert.Equal(layout.Regions[i].Carries.OrderBy(a => a), lastResort.Regions[i].Carries.OrderBy(a => a));
                Assert.Empty(lastResort.Regions[i].Moves);
            }
            // And it passes the tab's own check.
            var problems = new List<LayoutProblem>();
            FriendsLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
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
            Assert.Equal(expected.Children.Count, actual.Children.Count);
            for (int i = 0; i < expected.Children.Count; i++) AssertSame(expected.Children[i], actual.Children[i]);
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsFriends()
        {
            // The development theme has no friends.json: it inherits Scarlett Default's, with no problems.
            var result = FriendsLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal(DevId, result.Theme!.Id);
            Assert.Equal("scarlett.default/layouts/friends.json", result.Plan!.File);
            AssertSame(DefaultFriends().Root, result.Plan.Root);
        }

        [Fact]
        public void ThePackageIsReadOnceForTheShellAndTheTabs()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            Assert.NotNull(ShellLayout.Resolve(loaded).Plan);
            var friends = FriendsLayout.Resolve(loaded);
            Assert.Empty(friends.Problems);
            Assert.Equal("layouts/friends.json", friends.Plan!.File);
        }

        [Fact]
        public void APlanThatLeavesOutAPieceRenamesTheListOrStartsElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/friends.json", "friends", "default", new PlanNode("grid", at)
            {
                Children = new[]
                {
                    new PlanNode("part", at + ".children[0]") { Name = FriendsLayout.List, Id = "friends", TakesCursor = true },
                    new PlanNode("part", at + ".children[1]") { Name = FriendsLayout.Spotlight },
                },
            }) { FocusStart = "friends" };
            var problems = new List<LayoutProblem>();
            FriendsLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The chips left out, the list's id and the start.
            Assert.Equal(3, problems.Count);
            Assert.Contains(problems, p => p.Message.Contains(FriendsLayout.Filters, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".children[0].id" && p.Message.Contains("\"main\"", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        // ── The moves ────────────────────────────────────────────────────────

        private static string Go(FocusManager focus, FocusSpot from, PadButton button) =>
            focus.Find(from, FocusManager.MoveOf(button)!) is { } to ? to.ToString() : "stay";

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheListGoesUpToTheHeaderAndNowhereElseAsThePlainTabDid(bool downloads)
        {
            // Written down from FriendsSurface.HandleInput before the change: Up past the first friend asked the shell
            // (it went on to the header's last button, Power); Down past the last stayed; B went Home itself; Left and
            // Right weren't used. From the header, Down and B came back to the list.
            var focus = FocusManagerTests.Cursor(FriendsLayout.Focus(DefaultFriends()), downloads);
            var main = new FocusSpot(false, ScreenRegions.Main);
            Assert.Equal(main, focus.Start);
            Assert.Equal("power", Go(focus, main, PadButton.Up));
            foreach (var button in new[] { PadButton.Down, PadButton.Left, PadButton.Right, PadButton.B })
                Assert.Equal("stay", Go(focus, main, button));
            foreach (var header in downloads ? new[] { "downloads", "settings", "power" } : new[] { "settings", "power" })
            {
                Assert.Equal(ScreenRegions.Main, Go(focus, new FocusSpot(true, header), PadButton.Down));
                Assert.Equal(ScreenRegions.Main, Go(focus, new FocusSpot(true, header), PadButton.B));
            }

            // The same answers as the plain tab's graph Friends had before.
            var plain = FocusManagerTests.Cursor(ScreenRegions.Plain, downloads);
            foreach (var button in new[] { PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right, PadButton.B })
                Assert.Equal(Go(plain, main, button), Go(focus, main, button));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheListAndTheHeaderAreInTheCursorsReach(bool downloads)
        {
            var plan = DefaultFriends();
            var reached = LayoutProofTests.Walk(FocusManagerTests.Cursor(FriendsLayout.Focus(plan), downloads));
            Assert.Equal(
                (downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" }).Concat(new[] { ScreenRegions.Main }),
                reached.OrderBy(s => !s.InFrame).ThenBy(s => s.Region, StringComparer.Ordinal).Select(s => s.Region));

            // Every Required action of the tab is on a region the walk reaches, through the frame and the tab together.
            var regions = plan.Regions.ToDictionary(r => r.Id!);
            var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
            var required = LayoutCatalog.Surfaces["friends"].Actions.Where(a => a.Required).Select(a => a.Id).ToList();
            Assert.Equal(3, required.Count);
            Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach."));
        }

        // ── The catalog ──────────────────────────────────────────────────────

        [Fact]
        public void TheFriendsPartsAreTheOnesItsLayoutPlaces()
        {
            var friends = LayoutCatalog.Surfaces["friends"];
            Assert.Equal(new[] { "friends.filters", "friends.list", "friends.spotlight" }, Sorted(friends.Parts.Keys));
            Assert.Equal(Sorted(FriendsLayout.Parts), Sorted(friends.Parts.Keys));
            Assert.All(friends.Parts.Values, p => Assert.False(p.Later));
            // Only the list takes the cursor, and every action it carries is one of the tab's.
            Assert.Equal(new[] { "friends.list" }, Sorted(friends.Parts.Values.Where(p => p.TakesCursor).Select(p => p.Name)));
            Assert.All(friends.Parts["friends.list"].Carries, action => Assert.True(friends.HasAction(action), action));
            Assert.Empty(friends.Parts["friends.filters"].Carries);
            Assert.Empty(friends.Parts["friends.spotlight"].Carries);
            Assert.Same(friends, LayoutCatalog.SurfaceOfPart("friends.list"));
        }

        [Fact]
        public void TheFriendsPartsArentAvailableOnOtherScreens()
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/test.json",
                """{ "surface": "store", "variants": { "default": { "type": "layer", "children": [ { "type": "part", "name": "friends.list" } ] } } }""", parsed);
            Assert.Empty(parsed);
            var problems = LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates);
            Assert.Contains(problems, p => p.IsError && p.Path.StartsWith("$.variants.default.children[0]", StringComparison.Ordinal));
        }
    }
}
