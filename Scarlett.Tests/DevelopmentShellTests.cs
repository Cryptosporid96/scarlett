using Scarlett.Layout;
using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The development theme's frame (docs/layout-renderer.md, choice 10): its <c>shell.json</c> puts the header at the
    /// bottom of the screen, so the cursor reaches it from the content by Down, purely from the layout's moves. Its
    /// moves through the one cursor, the reach of both packages' Home inside it, and a switch of frame there and back.
    /// </summary>
    public sealed class DevelopmentShellTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(Path.Combine(Path.GetDirectoryName(LayoutCatalogTests.DefaultPackageFolder())!, DevId)),
            _ => null,
        };

        private static LayoutPlan DevShell()
        {
            var result = ShellLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        private static LayoutPlan DevHome()
        {
            var result = HomeLayout.BuildTheme(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        /// <summary>The frame's regions as the shell gives them to the cursor: Downloads shows only while something downloads.</summary>
        private static FocusGraph Frame(LayoutPlan plan, bool downloads) => FocusGraph.FromPlan(plan, showing: id => id != "downloads" || downloads);

        private static FocusManager Cursor(LayoutPlan frame, FocusGraph screen, bool downloads = false)
        {
            var focus = new FocusManager(Frame(frame, downloads));
            focus.Show(screen);
            return focus;
        }

        private static string Go(FocusManager focus, FocusSpot from, PadButton button) =>
            focus.Find(from, FocusManager.MoveOf(button)!) is { } to ? to.ToString() : "stay";

        private static FocusSpot OnScreen(string region, int place = 0) => new(false, region, place);
        private static FocusSpot OnHeader(string region) => new(true, region);

        [Fact]
        public void TheDevelopmentFramePlacesTheHeaderAtTheBottomAndTheHintsAtTheTop()
        {
            var plan = DevShell();
            Assert.Equal("layouts/shell.json", plan.File);
            Assert.All(ShellLayout.Placed(plan), placed => Assert.Equal(1, placed.Value));
            Assert.Equal(PlanAlignY.Bottom, plan.Find("header")!.Placement.AlignY);
            Assert.Equal(88, plan.Find("header")!.Placement.Height);
            var hints = Assert.Single(plan.Root.DescendantsAndSelf(), n => n.Type == "hints");
            Assert.Equal((PlanAlignX.Right, PlanAlignY.Top), (hints.Placement.AlignX, hints.Placement.AlignY));
            // The same regions as Scarlett Default's frame, so a switch keeps a cursor on the header where it is.
            Assert.Equal(new[] { "content", "downloads", "settings", "power" }, plan.Regions.Select(r => r.Id));
            Assert.Equal("content", plan.FocusStart);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void FromTheContentTheHeaderIsDownAndFromTheHeaderTheContentIsUp(bool downloads)
        {
            var focus = Cursor(DevShell(), ScreenRegions.Plain, downloads);
            var main = OnScreen(ScreenRegions.Main);
            Assert.Equal("power", Go(focus, main, PadButton.Down));
            foreach (var button in new[] { PadButton.Up, PadButton.Left, PadButton.Right, PadButton.B })
                Assert.Equal("stay", Go(focus, main, button));

            var buttons = downloads ? new[] { "downloads", "settings", "power" } : new[] { "settings", "power" };
            for (int i = 0; i < buttons.Length; i++)
            {
                var from = OnHeader(buttons[i]);
                Assert.Equal(i > 0 ? buttons[i - 1] : "stay", Go(focus, from, PadButton.Left));
                Assert.Equal(i < buttons.Length - 1 ? buttons[i + 1] : "stay", Go(focus, from, PadButton.Right));
                Assert.Equal("main", Go(focus, from, PadButton.Up));
                Assert.Equal("main", Go(focus, from, PadButton.B));
                Assert.Equal("stay", Go(focus, from, PadButton.Down));
            }

            // The Library's grid past its bottom edge reaches the header too; Up from its search bar goes nowhere now.
            var library = Cursor(DevShell(), FocusManagerTests.LibraryGraph(searchShowing: true), downloads);
            Assert.Equal("power", Go(library, main, PadButton.Down));
            Assert.Equal("search", Go(library, main, PadButton.Up));
            Assert.Equal("stay", Go(library, OnScreen(ScreenRegions.Search), PadButton.Up));
        }

        [Theory]
        [InlineData("Row")]
        [InlineData("Strip")]
        [InlineData("Dock")]
        public void TheDevelopmentHomeInItsOwnFrameReachesTheHeaderByDown(string position)
        {
            var plan = DevHome();
            var state = FocusManagerTests.State(position, cards: true, onGame: true, fromQuickResume: false);
            var focus = Cursor(DevShell(), FocusManagerTests.HomeGraph(plan, state));

            // Past the list's last place Down goes on to the header; Up past its first goes nowhere.
            Assert.Equal("power", Go(focus, OnScreen("games"), PadButton.Down));
            Assert.Equal("stay", Go(focus, OnScreen("games"), PadButton.Up));
            // The buttons name their own Down, so they keep it; their Up isn't named and the frame's content has none.
            Assert.NotEqual("power", Go(focus, OnScreen("buttons"), PadButton.Down));
            Assert.Equal("stay", Go(focus, OnScreen("buttons"), PadButton.Up));
            // From the header Up lands where Home starts, B where Home's entry for it says.
            Assert.Equal("games", Go(focus, OnHeader("settings"), PadButton.Up));
            Assert.Equal("buttons", Go(focus, OnHeader("settings"), PadButton.B));
        }

        public static IEnumerable<object[]> Packages() =>
            from package in new[] { ThemeLoader.DefaultId, DevId }
            from placement in new[] { "Row", "Strip", "Dock" }
            select new object[] { package, placement };

        [Theory]
        [MemberData(nameof(Packages))]
        public void InTheDevelopmentFrameEveryRequiredActionAndHeaderButtonIsInReach(string package, string position)
        {
            var plan = package == DevId ? DevHome() : FocusManagerTests.DefaultHome();
            var state = FocusManagerTests.State(position, cards: true, onGame: true, fromQuickResume: false);
            foreach (bool downloads in new[] { true, false })
            {
                var reached = LayoutProofTests.Walk(Cursor(DevShell(), FocusManagerTests.HomeGraph(plan, state), downloads));
                var header = reached.Where(s => s.InFrame).Select(s => s.Region).OrderBy(r => r, StringComparer.Ordinal);
                Assert.Equal(downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" }, header);

                var regions = plan.Regions.Where(r => r.Id != null).ToDictionary(r => r.Id!);
                var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
                var required = LayoutCatalog.Surfaces["home"].Actions
                    .Where(a => a.Required && (a.RequiredWith == null || state.Placement != QuickResumePlacement.Row))
                    .Select(a => a.Id).ToList();
                Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach ({package}, {state})."));
            }
        }

        [Fact]
        public void SwitchingTheFrameThereAndBackKeepsTheCursor()
        {
            var home = FocusManagerTests.HomeGraph(DevHome(), FocusManagerTests.State("Strip", true, true, false));
            var defaultFrame = FocusManagerTests.DefaultShell();
            var devFrame = DevShell();
            var focus = Cursor(defaultFrame, home, downloads: true);

            // On the header: the same button in the other frame, and back.
            foreach (var button in new[] { "downloads", "settings", "power" })
            {
                focus.Put(OnHeader(button));
                focus.Reframe(Frame(devFrame, downloads: true));
                Assert.Equal(OnHeader(button), focus.Cursor);
                Assert.Equal("games", Go(focus, focus.Cursor, PadButton.Up));
                focus.Reframe(Frame(defaultFrame, downloads: true));
                Assert.Equal(OnHeader(button), focus.Cursor);
                Assert.Equal("buttons", Go(focus, focus.Cursor, PadButton.Down));
            }

            // A button the new frame doesn't show: where the showing tab starts.
            focus.Put(OnHeader("downloads"));
            focus.Reframe(Frame(devFrame, downloads: false));
            Assert.Equal(OnScreen("games"), focus.Cursor);

            // On the tab: it isn't moved, and the moves out of the content are the new frame's.
            focus.Put(OnScreen("buttons", 1));
            focus.Reframe(Frame(devFrame, downloads: false));
            Assert.Equal(OnScreen("buttons", 1), focus.Cursor);
            Assert.Equal("power", Go(focus, OnScreen("games"), PadButton.Down));
            focus.Reframe(Frame(defaultFrame, downloads: false));
            Assert.Equal(OnScreen("buttons", 1), focus.Cursor);
            Assert.Equal("stay", Go(focus, OnScreen("games"), PadButton.Down));
            Assert.Equal("power", Go(focus, OnScreen("games"), PadButton.Up));
        }
    }
}
