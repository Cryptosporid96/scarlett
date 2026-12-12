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
    /// Spatial moves (docs/layout-renderer.md, section 7): in a variant that says <c>"focus": { "spatial": true }</c>, a
    /// move a region doesn't name goes to the nearest showing region on screen in that direction, one sharing the
    /// cursor's row or column first. A named move still wins, <c>back</c> is never spatial, and without the setting a move
    /// that names nothing goes where it did. The rule is given rectangles as plain values.
    /// </summary>
    public sealed class SpatialMoveTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static FocusRect R(double x, double y, double w, double h) => new(x, y, w, h);

        // ── The rule on rectangles ───────────────────────────────────────

        [Fact]
        public void ARegionSharingTheRowComesBeforeANearerOneOutsideIt()
        {
            var from = R(100, 100, 100, 50);
            var candidates = new[] { ("near", R(210, 200, 50, 50)), ("row", R(400, 120, 50, 50)) };
            Assert.Equal("row", SpatialMove.Pick(from, FocusManager.Right, candidates));
        }

        [Fact]
        public void WithoutOneInTheRowTheNearestWins()
        {
            var from = R(100, 100, 100, 50);
            var candidates = new[] { ("far", R(500, 400, 50, 50)), ("near", R(210, 200, 50, 50)) };
            Assert.Equal("near", SpatialMove.Pick(from, FocusManager.Right, candidates));
        }

        [Theory]
        [InlineData(FocusManager.Up, "above")]
        [InlineData(FocusManager.Down, "below")]
        [InlineData(FocusManager.Left, "left")]
        [InlineData(FocusManager.Right, "right")]
        public void EachDirectionFindsItsNeighbour(string move, string expected)
        {
            var from = R(300, 300, 100, 100);
            var candidates = new[]
            {
                ("above", R(300, 100, 100, 100)), ("below", R(300, 500, 100, 100)),
                ("left", R(100, 300, 100, 100)), ("right", R(500, 300, 100, 100)),
            };
            Assert.Equal(expected, SpatialMove.Pick(from, move, candidates));
        }

        [Fact]
        public void TheClosestAcrossTheMoveBreaksATieAndThenTheFirst()
        {
            var from = R(0, 100, 100, 100);
            Assert.Equal("level", SpatialMove.Pick(from, FocusManager.Right, new[] { ("high", R(200, 60, 50, 50)), ("level", R(200, 125, 50, 50)) }));
            Assert.Equal("first", SpatialMove.Pick(from, FocusManager.Right, new[] { ("first", R(200, 125, 50, 50)), ("second", R(200, 125, 50, 50)) }));
        }

        [Fact]
        public void NothingThatWayAnEmptyRectangleOrBackGoesNowhere()
        {
            var from = R(300, 300, 100, 100);
            Assert.Null(SpatialMove.Pick(from, FocusManager.Right, new[] { ("left", R(0, 300, 100, 100)) }));
            Assert.Null(SpatialMove.Pick(from, FocusManager.Right, new[] { ("empty", R(500, 300, 0, 100)) }));
            Assert.Null(SpatialMove.Pick(from, FocusManager.Back, new[] { ("right", R(500, 300, 100, 100)) }));
        }

        [Fact]
        public void ARegionAroundTheCursorIsNotInAnyDirection()
        {
            // The frame's content fills the screen behind a header: from the header, it is neither above nor below.
            var header = R(0, 624, 1280, 96);
            var content = R(0, 0, 1280, 720);
            Assert.Null(SpatialMove.Pick(header, FocusManager.Down, new[] { ("content", content) }));
            Assert.Null(SpatialMove.Pick(header, FocusManager.Left, new[] { ("content", content) }));
        }

        // ── Through the focus manager ────────────────────────────────────

        private static IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves(params (string Move, string To)[] moves) =>
            moves.ToDictionary(m => m.Move, m => (IReadOnlyList<MoveTarget>)new[] { new MoveTarget(m.To) });

        /// <summary>A frame whose content goes Up to Power and back, as Scarlett Default's.</summary>
        private static FocusGraph Frame() => new(new[]
        {
            new FocusRegion("content", ShellLayout.Content, Moves(("up", "power"))),
            new FocusRegion("power", ShellLayout.Power, Moves(("down", "content"), ("back", "content"))),
        }, "content");

        // A screen of three regions in a row and one under the first: a | b | c, and d under a.
        private static readonly Dictionary<string, FocusRect> Screen = new()
        {
            ["a"] = R(100, 100, 200, 100), ["b"] = R(400, 100, 200, 100), ["c"] = R(700, 100, 200, 100), ["d"] = R(100, 400, 200, 100),
        };

        private static FocusManager Cursor(bool spatial, Func<string, bool>? showing = null, IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>>? aMoves = null)
        {
            var screen = new FocusGraph(new[]
            {
                new FocusRegion("a", null, aMoves ?? Moves(("right", "c"))),
                new FocusRegion("b", null, LayoutNode.NoMoves),
                new FocusRegion("c", null, LayoutNode.NoMoves),
                new FocusRegion("d", null, LayoutNode.NoMoves),
            }, "a", showing: showing, spatial: spatial, bounds: id => Screen.TryGetValue(id, out var r) ? r : null);
            var focus = new FocusManager(Frame());
            focus.Show(screen);
            return focus;
        }

        private static string Go(FocusManager focus, string from, string move) =>
            focus.Find(new FocusSpot(false, from), move) is { } to ? to.ToString() : "stay";

        [Fact]
        public void ANamedMoveStillWins() => Assert.Equal("c", Go(Cursor(spatial: true), "a", FocusManager.Right));

        [Fact]
        public void ADirectionARegionDoesNotNameGoesToTheNearestRegionThatWay()
        {
            var focus = Cursor(spatial: true);
            Assert.Equal("b", Go(focus, "c", FocusManager.Left));
            Assert.Equal("c", Go(focus, "b", FocusManager.Right));
            Assert.Equal("d", Go(focus, "a", FocusManager.Down));
            Assert.Equal("a", Go(focus, "d", FocusManager.Up));
            // Up from d is a; from b nothing on screen lies down that shares its column, so the nearest one does.
            Assert.Equal("d", Go(focus, "b", FocusManager.Down));
        }

        [Fact]
        public void AHiddenRegionIsPassedOver() =>
            Assert.Equal("a", Go(Cursor(spatial: true, showing: id => id != "b"), "c", FocusManager.Left));

        [Fact]
        public void WithNothingThatWayTheMoveGoesOnToTheFrame()
        {
            var focus = Cursor(spatial: true);
            Assert.Equal("power", Go(focus, "b", FocusManager.Up));
            Assert.Equal("stay", Go(focus, "c", FocusManager.Right));
        }

        [Fact]
        public void BackIsNeverSpatial() => Assert.Equal("stay", Go(Cursor(spatial: true), "b", FocusManager.Back));

        [Fact]
        public void ANamedMoveWhoseTargetsCannotBeTakenIsNotFilledSpatially()
        {
            // a names Right to c, which is hidden: the move goes on to the frame (which has no Right), not to b.
            Assert.Equal("stay", Go(Cursor(spatial: true, showing: id => id != "c"), "a", FocusManager.Right));
        }

        [Fact]
        public void WithoutSpatialAMoveThatNamesNothingGoesWhereItDid()
        {
            var focus = Cursor(spatial: false);
            Assert.Equal("stay", Go(focus, "c", FocusManager.Left));
            Assert.Equal("stay", Go(focus, "a", FocusManager.Down));
            Assert.Equal("power", Go(focus, "b", FocusManager.Up));
        }

        [Fact]
        public void ASpatialGraphWithoutRectanglesMovesOnlyByName()
        {
            var screen = new FocusGraph(new[] { new FocusRegion("a", null, LayoutNode.NoMoves), new FocusRegion("b", null, LayoutNode.NoMoves) }, "a", spatial: true);
            Assert.Null(screen.Nearest("a", FocusManager.Right));
        }

        // ── The layouts ──────────────────────────────────────────────────

        [Fact]
        public void NoScarlettDefaultLayoutMovesSpatially()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.NotEmpty(loaded.Theme!.Layouts);
            foreach (var layout in loaded.Theme.Layouts.Values)
                foreach (var (variant, root) in layout.Variants)
                    Assert.False(root.FocusSpatial, $"{layout.File} {variant}");
        }

        [Fact]
        public void TheParserReadsSpatialAndRefusesAnythingButTrueOrFalse()
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/home.json",
                """{ "surface": "home", "variants": { "default": { "type": "layer", "focus": { "start": "row", "spatial": true } } } }""", problems);
            Assert.True(layout!.Variants["default"].FocusSpatial);
            Assert.Empty(problems);

            LayoutParser.ParseLayout("layouts/home.json",
                """{ "surface": "home", "variants": { "default": { "type": "layer", "focus": { "spatial": "yes" } } } }""", problems);
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.focus.spatial");
        }

        /// <summary>The development theme's frame on a living-room PC: the header's buttons name no Left or Right.</summary>
        private static FocusManager DevTvFrame(bool downloads)
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(DevId)!, Find) with { Device = LayoutDevice.LivingRoom };
            var plan = ShellLayout.Resolve(loaded).Plan!;
            Assert.True(plan.FocusSpatial);
            // The header at the bottom of a 1280 by 720 screen, its buttons in a row at the right.
            var rects = new Dictionary<string, FocusRect>
            {
                ["content"] = R(0, 0, 1280, 720), ["downloads"] = R(1000, 652, 32, 32), ["settings"] = R(1130, 652, 32, 32),
                ["power"] = R(1182, 652, 32, 32),
            };
            var frame = FocusGraph.FromPlan(plan, showing: id => id != "downloads" || downloads, bounds: id => rects.TryGetValue(id, out var r) ? r : null);
            var focus = new FocusManager(frame);
            focus.Show(ScreenRegions.Plain);
            return focus;
        }

        private static string Header(FocusManager focus, string from, PadButton button) =>
            focus.Find(new FocusSpot(true, from), FocusManager.MoveOf(button)!) is { } to ? to.ToString() : "stay";

        [Fact]
        public void TheDevelopmentTvFrameStepsAlongTheHeaderSpatially()
        {
            var focus = DevTvFrame(downloads: true);
            Assert.Equal("settings", Header(focus, "power", PadButton.Left));
            Assert.Equal("downloads", Header(focus, "settings", PadButton.Left));
            Assert.Equal("settings", Header(focus, "downloads", PadButton.Right));
            Assert.Equal("power", Header(focus, "settings", PadButton.Right));
            Assert.Equal("stay", Header(focus, "power", PadButton.Right));
            // Up and B are still named: into the showing tab.
            Assert.Equal(ScreenRegions.Main, Header(focus, "power", PadButton.Up));
            Assert.Equal(ScreenRegions.Main, Header(focus, "settings", PadButton.B));
            // Nothing lies under the header, and the content behind it is in no direction.
            Assert.Equal("stay", Header(focus, "power", PadButton.Down));

            var quiet = DevTvFrame(downloads: false);
            Assert.Equal("stay", Header(quiet, "settings", PadButton.Left));
        }
    }
}
