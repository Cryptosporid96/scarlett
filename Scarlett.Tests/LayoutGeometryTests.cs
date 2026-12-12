using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The on-screen check (docs/layout-renderer.md, sections 7 and 8), on plain rectangles: a showing region that carries
    /// a Required action must take room inside the surface, and in a spatial variant the cursor must reach it from where
    /// it starts by the named moves and the spatial rule. Each failure is an error at the region's path.
    /// </summary>
    public sealed class LayoutGeometryTests
    {
        private static readonly FocusRect Screen = new(0, 0, 1280, 720);

        private static IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves(params (string Move, string To)[] moves) =>
            moves.ToDictionary(m => m.Move, m => (IReadOnlyList<MoveTarget>)new[] { new MoveTarget(m.To) });

        private static PlanRegion Region(string id, IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>>? moves = null, params string[] carries) =>
            new(id, "button", null, "$.variants.default " + id, moves ?? LayoutNode.NoMoves, new Dictionary<string, string>(), carries);

        /// <summary>Home's Required actions without Quick Resume: on one region they are all carried.</summary>
        private static readonly string[] HomeRequired = { "home.previous", "home.next", "home.open", "home.close", "home.library" };

        private static LayoutPlan Plan(bool spatial, string start, params PlanRegion[] regions) =>
            new("layouts/home.json", "home", LayoutFile.DefaultVariant, new PlanNode("layer", "$.variants.default"))
            {
                FocusStart = start,
                FocusSpatial = spatial,
                Regions = regions,
            };

        private static List<LayoutProblem> Check(LayoutPlan plan, params (bool Showing, FocusRect Rect)[] measured) =>
            LayoutGeometry.Check(plan, plan.Regions.Select((r, i) => new MeasuredRegion(r, measured[i].Showing, measured[i].Rect)).ToList(), Screen);

        [Fact]
        public void ARegionInsideTheScreenPasses()
        {
            var plan = Plan(false, "games", Region("games", null, HomeRequired));
            Assert.Empty(Check(plan, (true, new FocusRect(48, 64, 420, 560))));
        }

        [Fact]
        public void ARequiredRegionThatTakesNoRoomIsAnError()
        {
            var plan = Plan(false, "games", Region("games", null, HomeRequired));
            var problem = Assert.Single(Check(plan, (true, new FocusRect(48, 64, 0, 560))));
            Assert.True(problem.IsError);
            Assert.Equal("$.variants.default games", problem.Path);
        }

        [Fact]
        public void ARequiredRegionPartlyOffTheScreenIsAnError()
        {
            var plan = Plan(false, "games", Region("games", null, HomeRequired));
            var problem = Assert.Single(Check(plan, (true, new FocusRect(1000, 64, 420, 560))));
            Assert.True(problem.IsError);
            Assert.Contains("outside the screen", problem.Message);
            // Half a pixel of rounding is allowed.
            Assert.Empty(Check(plan, (true, new FocusRect(860.4, 0, 420, 720.4))));
        }

        [Fact]
        public void AHiddenRegionOrOneWithNoRequiredActionIsNotChecked()
        {
            var plan = Plan(false, "games", Region("games", null, HomeRequired), Region("extra", null, "home.select"));
            Assert.Empty(Check(plan, (false, default), (true, new FocusRect(2000, 0, 10, 10))));
        }

        [Fact]
        public void AVariantThatIsNotSpatialIsNotWalked()
        {
            // "b" carries a Required action and no move leads to it: the validator's walk says so, not this check.
            var plan = Plan(false, "a", Region("a"), Region("b", null, HomeRequired));
            Assert.Empty(Check(plan, (true, new FocusRect(100, 100, 100, 100)), (true, new FocusRect(400, 100, 100, 100))));
        }

        [Fact]
        public void ASpatialVariantReachesARegionByTheNearestOneOnScreen()
        {
            var plan = Plan(true, "a", Region("a"), Region("b", null, HomeRequired));
            Assert.Empty(Check(plan, (true, new FocusRect(100, 100, 100, 100)), (true, new FocusRect(400, 100, 100, 100))));
        }

        [Fact]
        public void ASpatialVariantWhoseCursorCannotReachARequiredRegionIsAnError()
        {
            // a names Right to c, so its Right isn't spatial; c names every direction back to a; b, right of a, is never reached.
            var all = Moves(("up", "a"), ("down", "a"), ("left", "a"), ("right", "a"));
            var plan = Plan(true, "a", Region("a", Moves(("right", "c"))), Region("b", null, HomeRequired), Region("c", all));
            var problems = Check(plan,
                (true, new FocusRect(100, 100, 100, 100)), (true, new FocusRect(400, 100, 100, 100)), (true, new FocusRect(100, 500, 100, 100)));
            var problem = Assert.Single(problems);
            Assert.True(problem.IsError);
            Assert.Equal("$.variants.default b", problem.Path);
            Assert.Contains("can't reach it from \"a\"", problem.Message);
        }

        [Fact]
        public void TheWalkFollowsNamedMovesAndEntries()
        {
            var plan = Plan(true, "a", Region("a", Moves(("right", "c"))), Region("b", null, HomeRequired), Region("c", Moves(("down", "b"))));
            Assert.Empty(Check(plan,
                (true, new FocusRect(100, 100, 100, 100)), (true, new FocusRect(400, 100, 100, 100)), (true, new FocusRect(100, 500, 100, 100))));

            var entered = Plan(true, "a", Region("a", Moves(("up", "a"), ("down", "a"), ("left", "a"), ("right", "a"))), Region("b", null, HomeRequired))
                with { FocusEnter = Moves(("down", "b")) };
            Assert.Empty(Check(entered, (true, new FocusRect(100, 100, 100, 100)), (true, new FocusRect(400, 100, 100, 100))));
        }

        [Fact]
        public void TheDevelopmentThemeOnScreenPasses()
        {
            // The development theme's Home at the Ally's 1280 by 720, as its layout places the list and the buttons.
            var loaded = ThemeLoader.LoadAndValidate(new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
                id => id == ThemeLoader.DefaultId ? new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()) : null);
            var plan = HomeLayout.ResolveTheme(loaded).Plan!;
            var rects = new Dictionary<string, FocusRect>
            {
                ["games"] = new(56, 72, 404, 536), ["buttons"] = new(508, 330, 300, 56),
                ["strip"] = new(508, 402, 700, 120), ["dock"] = new(508, 402, 420, 220),
            };
            var measured = plan.Regions.Select(r => new MeasuredRegion(r, r.Id != "dock", rects[r.Id!])).ToList();
            Assert.Empty(LayoutGeometry.Check(plan, measured, Screen).Select(p => p.ToString()));
        }
    }
}
