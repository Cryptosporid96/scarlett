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
    /// The proof of docs/layout-renderer.md: the development package (Home as a list with a details pane) loads, validates
    /// and resolves cleanly, every Required action and the header are in the one cursor's reach in each Quick Resume
    /// position (Scarlett Default's too), and the cursor walks it as its named moves say. FocusManagerTests holds Scarlett
    /// Default's moves to the ones the shell made before.
    /// </summary>
    public sealed class LayoutProofTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static string DevPackageFolder() => LayoutCatalogTests.ListFixtureFolder();

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(DevPackageFolder()),
            _ => null,
        };

        private static SurfaceLayoutResult DevHome()
        {
            var result = HomeLayout.BuildTheme(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.NotNull(result.Plan);
            return result;
        }

        private static LayoutPlan DefaultHome()
        {
            var result = HomeLayout.Build(new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()));
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        // ── The package ──────────────────────────────────────────────────────

        [Fact]
        public void TheDevelopmentPackageLoadsValidatesAndResolvesWithNoProblems()
        {
            var result = DevHome();
            var theme = result.Theme!;
            Assert.Equal(DevId, theme.Id);
            Assert.Equal(new[] { DevId, ThemeLoader.DefaultId }, theme.Packages.Select(p => p.Manifest.Id));
            Assert.False(HomeLayout.IsScarlettDefaults(result.Plan!, theme));
            Assert.Equal(new[] { "game-carousel-tile", "game-details-pane", "game-list-row" }, result.Plan!.Templates.Keys.OrderBy(k => k, StringComparer.Ordinal));
            // Everything else is inherited: Scarlett Default's built-in templates are still built in.
            Assert.Equal(LayoutCatalog.BuiltInTemplates.OrderBy(n => n), theme.BuiltInTemplates.OrderBy(n => n));

            // A different accent, applied live; its other values (ThemeTokenValuesTests) apply at start-up, over the
            // ones it inherits from Scarlett Default.
            var tokens = TokenValues.From(theme.Tokens);
            Assert.Equal(0xFFFFB547u, tokens.Color("accent"));
            Assert.Equal(0xFF120E1Au, tokens.Color("background"));
            Assert.Equal(0xFF0A0A0Au, TokenValues.From(theme.Packages[1].Definition.Tokens).Color("background"));
        }

        [Fact]
        public void ItsHomeIsAListOfGamesWithADetailsPaneAndQuickResume()
        {
            var plan = DevHome().Plan!;
            var list = plan.Find("games")!;
            Assert.Equal("list", list.Type);
            Assert.True(HomeLayout.IsGames(list));
            Assert.Equal(("home.games", "home.selected"), (list.Binds["items"], list.Binds["selected"]));
            Assert.Equal("game-list-row", list.Template);
            Assert.NotNull(list.Trailing);
            Assert.Equal("games", plan.FocusStart);

            var nodes = plan.Root.DescendantsAndSelf();
            var pane = Assert.Single(nodes, n => n.Type == "template");
            Assert.Equal(("game-details-pane", "home.hero"), (pane.Template, pane.Binds["data"]));
            Assert.Equal("home.hero", pane.When!.Feed);
            Assert.Single(nodes, n => n.When is { Feed: "home.hero", Not: true });

            // The parts it places, once each; the row, the hero's title lines and the jump label are left out, and so is
            // Quick Resume's strip, whose place is a carousel of Quick Resume's games drawn from a template (LayoutCarouselTests).
            var placed = HomeLayout.Placed(plan);
            foreach (var part in new[] { HomeLayout.Buttons, HomeLayout.Stats, HomeLayout.Dock, HomeLayout.Empty })
                Assert.Equal(1, placed[part]);
            foreach (var part in new[] { "carousel", HomeLayout.Strip, HomeLayout.Source, HomeLayout.Title, HomeLayout.Meta, HomeLayout.Friends, HomeLayout.JumpLabel })
                Assert.Equal(0, placed[part]);
            // Home's code fits only Scarlett Default's hero stack.
            Assert.Null(plan.Find(HomeLayout.HeroStack));
        }

        [Fact]
        public void TheAppShipsNoDevelopmentPackage()
        {
            // The list Home lives with the tests only: no build of the app, Debug included, carries or offers it.
            string themes = Path.GetDirectoryName(LayoutCatalogTests.DefaultPackageFolder())!;
            Assert.Empty(Directory.GetDirectories(themes, ThemeLoader.DevelopmentPrefix + "*"));
            string project = File.ReadAllText(Path.Combine(Path.GetDirectoryName(themes)!, "Scarlett.csproj"));
            Assert.DoesNotContain("Themes\\" + ThemeLoader.DevelopmentPrefix, project, StringComparison.Ordinal);
        }

        [Fact]
        public void ALayoutOtherThanScarlettDefaultsHasOnePlaceForItsGames()
        {
            var problems = new List<LayoutProblem>();
            var plan = new LayoutPlan("layouts/home.json", "home", "default", new PlanNode("layer", "$.variants.default"));
            HomeLayout.CheckOther(plan, problems);
            Assert.Contains(problems, p => p.IsError);

            problems.Clear();
            HomeLayout.CheckOther(DevHome().Plan!, problems);
            Assert.Empty(problems);
        }

        // ── Reach ────────────────────────────────────────────────────────────

        /// <summary>
        /// Every place the cursor reaches from where Home starts, through the frame too: each named move from each place
        /// reached, and the other places of a region with more than one (Home moves between Play and Options itself).
        /// </summary>
        internal static HashSet<FocusSpot> Walk(FocusManager focus)
        {
            var reached = new HashSet<FocusSpot> { focus.Start!.Value };
            var queue = new Queue<FocusSpot>(reached);
            while (queue.Count > 0)
            {
                var at = queue.Dequeue();
                var next = new List<FocusSpot>();
                foreach (var move in LayoutNode.MoveNames)
                    if (focus.Find(at, move) is { } to) next.Add(to);
                var graph = at.InFrame ? focus.Frame : focus.Screen!;
                for (int place = 0; place < graph.Places(at.Region); place++) next.Add(at with { Place = place });
                foreach (var to in next)
                    if (reached.Add(to)) queue.Enqueue(to);
            }
            return reached;
        }

        public static IEnumerable<object[]> Packages() =>
            from package in new[] { ThemeLoader.DefaultId, DevId }
            from placement in new[] { "Row", "Strip", "Dock" }
            select new object[] { package, placement };

        [Theory]
        [MemberData(nameof(Packages))]
        public void EveryRequiredActionAndEveryHeaderButtonIsInTheCursorsReachInEachQuickResumePosition(string package, string position)
        {
            // With a game picked: the walk doesn't step along the row, so the row's pick stays where it is.
            var plan = package == DevId ? DevHome().Plan! : DefaultHome();
            var state = FocusManagerTests.State(position, cards: true, onGame: true, fromQuickResume: false);
            foreach (bool downloads in new[] { true, false })
            {
                var focus = FocusManagerTests.Cursor(FocusManagerTests.HomeGraph(plan, state), downloads);
                var reached = Walk(focus);

                // The header's buttons that show, all of them.
                var header = reached.Where(s => s.InFrame).Select(s => s.Region).OrderBy(r => r, StringComparer.Ordinal);
                Assert.Equal(downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" }, header);

                // Quick Resume's actions are needed where Quick Resume has a part of its own; in the row position its games are in the row.
                var regions = plan.Regions.Where(r => r.Id != null).ToDictionary(r => r.Id!);
                var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
                var required = LayoutCatalog.Surfaces["home"].Actions
                    .Where(a => a.Required && (a.RequiredWith == null || state.Placement != QuickResumePlacement.Row))
                    .Select(a => a.Id).ToList();
                Assert.NotEmpty(required);
                Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach ({package}, {state})."));
                // Both of the hero's buttons, while Options shows.
                Assert.Contains(new FocusSpot(false, "buttons", 1), reached);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheLibrarysRegionsAndTheHeaderAreInTheCursorsReach(bool downloads)
        {
            var plan = FocusManagerTests.DefaultLibrary();
            var reached = Walk(FocusManagerTests.Cursor(LibraryLayout.Focus(plan, () => true), downloads));
            Assert.Equal(
                (downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" })
                    .Concat(new[] { ScreenRegions.Main, ScreenRegions.Rail, ScreenRegions.Search }),
                reached.OrderBy(s => !s.InFrame).ThenBy(s => s.Region, StringComparer.Ordinal).Select(s => s.Region));

            // Every Required action of the Library is on a region the walk reaches, through the frame and the Library together.
            var regions = plan.Regions.ToDictionary(r => r.Id!);
            var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
            var required = LayoutCatalog.Surfaces["library"].Actions.Where(a => a.Required).Select(a => a.Id).ToList();
            Assert.Equal(4, required.Count);
            Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach."));
        }

        // ── The walk ─────────────────────────────────────────────────────────

        [Theory]
        [InlineData("Row")]
        [InlineData("Strip")]
        [InlineData("Dock")]
        public void TheCursorWalksTheDevelopmentLayoutAsItsMovesSay(string position)
        {
            var plan = DevHome().Plan!;
            var regions = new HomeRegions(plan);
            var state = FocusManagerTests.State(position, cards: true, onGame: true, fromQuickResume: false);
            var focus = FocusManagerTests.Cursor(FocusManagerTests.HomeGraph(plan, state));
            Assert.Equal("games", regions.Main);
            Assert.Equal(new FocusSpot(false, "games"), focus.Start);
            string Go(string from, PadButton button, int place = 0) =>
                focus.Find(new FocusSpot(false, from, place), FocusManager.MoveOf(button)!) is { } to ? to.ToString() : "stay";

            // The list steps itself along its axis; past its first game Up goes on to the header, B goes nowhere.
            Assert.Equal(("previous", "next"), (regions.Inside("games", PadButton.Up), regions.Inside("games", PadButton.Down)));
            Assert.Null(regions.Inside("games", PadButton.Right));
            Assert.Equal("power", Go("games", PadButton.Up));
            Assert.Equal("stay", Go("games", PadButton.Down));
            Assert.Equal("stay", Go("games", PadButton.Left));
            Assert.Equal("stay", Go("games", PadButton.B));

            // Right to the buttons; Home moves between Play and Options itself. Left from Play back to the list, Up on to
            // the header, B back to the list.
            Assert.Equal("buttons", Go("games", PadButton.Right));
            Assert.Null(regions.Inside("buttons", PadButton.Right));
            Assert.Equal("games", Go("buttons", PadButton.Left));
            Assert.Equal("power", Go("buttons", PadButton.Up));
            Assert.Equal("stay", Go("buttons", PadButton.Right, place: 1));
            Assert.Equal("games", Go("buttons", PadButton.B));

            // Down to Quick Resume (or back to the list when it is in the list) and back.
            switch (state.Placement)
            {
                case QuickResumePlacement.Row:
                    Assert.Equal("games", Go("buttons", PadButton.Down));
                    break;
                case QuickResumePlacement.Strip:
                    Assert.Equal("strip", Go("buttons", PadButton.Down));
                    Assert.Equal(("previous", "next"), (regions.Inside("strip", PadButton.Left), regions.Inside("strip", PadButton.Right)));
                    Assert.Equal("stay", Go("strip", PadButton.Right));
                    Assert.Equal("games", Go("strip", PadButton.Left));
                    Assert.Equal("buttons", Go("strip", PadButton.Up));
                    Assert.Equal("stay", Go("strip", PadButton.Down));
                    Assert.Equal("games", Go("strip", PadButton.B));
                    break;
                case QuickResumePlacement.Dock:
                    Assert.Equal("dock", Go("buttons", PadButton.Down));
                    Assert.Equal(("previous", "next"), (regions.Inside("dock", PadButton.Up), regions.Inside("dock", PadButton.Down)));
                    Assert.Equal("stay", Go("dock", PadButton.Down));
                    Assert.Equal("buttons", Go("dock", PadButton.Up));
                    Assert.Equal("games", Go("dock", PadButton.Left));
                    Assert.Equal("games", Go("dock", PadButton.B));
                    break;
            }

            // From the header, Down and B land on the buttons while the hero shows a game, otherwise on the list.
            Assert.Equal("buttons", focus.Find(new FocusSpot(true, "settings"), FocusManager.Down).ToString());
            var empty = FocusManagerTests.Cursor(FocusManagerTests.HomeGraph(plan, FocusManagerTests.State(position, cards: false, onGame: false, fromQuickResume: false)));
            Assert.Equal("games", empty.Find(new FocusSpot(true, "settings"), FocusManager.Back).ToString());
            // With Quick Resume empty, Down from the buttons goes back to the list.
            Assert.Equal("games", empty.Find(new FocusSpot(false, "buttons"), FocusManager.Down).ToString());
        }
    }
}
