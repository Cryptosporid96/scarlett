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
    /// The <c>carousel</c> on any feed of items (docs/layout-renderer.md): Home's own row stays Home's, any other carousel
    /// is drawn from a template, the validator holds it to a feed of items and the surface's own actions, the resolver
    /// plans it, the arithmetic says where it scrolls and which tiles it builds, and the development theme draws Quick
    /// Resume's games with one.
    /// </summary>
    public sealed class LayoutCarouselTests
    {
        private const string File = "layouts/test.json";

        private static TemplateFile ParseTemplate(string name, string root)
        {
            var problems = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate($"templates/{name}.json", $$"""
                { "name": "{{name}}", "root": {{root}},
                  "states": { "focused": { "duration": "durationFast", "set": { "title": { "color": "textStrong" } } } } }
                """, problems);
            Assert.Empty(problems);
            return template!;
        }

        /// <summary>A tile 160 wide and 90 high: the art and the name.</summary>
        private static readonly TemplateFile Tile = ParseTemplate("tile",
            """{ "type": "layer", "width": 160, "height": 90, "children": [ { "type": "image", "field": "art.wide" }, { "type": "text", "id": "title", "field": "title" } ] }""");

        /// <summary>The same with no width on its root.</summary>
        private static readonly TemplateFile Unsized = ParseTemplate("unsized",
            """{ "type": "layer", "children": [ { "type": "text", "id": "title", "field": "title" } ] }""");

        /// <summary>A carousel of Quick Resume's games, with Quick Resume's own actions.</summary>
        private const string Cards = """
            { "type": "carousel", "id": "cards", "row": 2, "spacing": 12, "items": "home.quick-resume", "selected": "home.quick-resume.selected",
              "tile": "tile", "previous": "home.quick-resume.previous", "next": "home.quick-resume.next",
              "activate": "home.quick-resume.open", "y": "home.quick-resume.close", "up": "row" }
            """;

        /// <summary>Home's row, its buttons and <paramref name="cards"/> below the row, every region reached.</summary>
        private static string Home(string cards) => $$"""
            { "surface": "home", "variants": { "default": {
              "type": "grid", "rows": ["*", "auto", "auto"], "focus": { "start": "row" }, "children": [
                { "type": "part", "name": "home.hero.buttons", "id": "hero", "down": "row" },
                { "type": "carousel", "id": "row", "row": 1, "items": "home.games", "previous": "home.previous", "next": "home.next",
                  "activate": "home.open", "x": "home.close", "y": "home.suspend", "tile": "home-tile", "up": "hero", "down": "cards" },
                {{cards}} ] } } }
            """;

        private static LayoutFile Parse(string json)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, json, parsed);
            Assert.Empty(parsed);
            return layout!;
        }

        private static List<LayoutProblem> Validate(string json)
        {
            var fromJson = new[] { Tile.Name, Unsized.Name };
            return LayoutValidator.ValidateLayout(Parse(json), LayoutCatalog.BuiltInTemplates.Concat(fromJson).ToList(), fromJson);
        }

        private static (LayoutPlan? Plan, List<LayoutProblem> Problems) Resolve(string json)
        {
            var problems = new List<LayoutProblem>();
            var templates = new Dictionary<string, TemplateFile>(StringComparer.Ordinal) { [Tile.Name] = Tile, [Unsized.Name] = Unsized };
            return (LayoutResolver.Resolve(Parse(json), LayoutFile.DefaultVariant, problems, templates), problems);
        }

        private static void AssertOnlyError(List<LayoutProblem> problems, string path)
        {
            Assert.True(problems.Any(p => p.IsError && p.Path == path), $"Expected an error at {path}:\n{string.Join("\n", problems)}");
            Assert.All(problems, p => Assert.Equal(path, p.Path));
        }

        private const string At = "$.variants.default.children[2]";

        // ── The catalog ──────────────────────────────────────────────────────

        [Fact]
        public void HomesFeedsOfGamesAreItsTwoListsOfGames()
        {
            var home = LayoutCatalog.Surfaces["home"];
            Assert.Equal(new[] { "home.games", "home.quick-resume" },
                home.Feeds.Where(f => LayoutCatalog.ShapeOf(f) == FeedShape.Items && LayoutCatalog.ItemsOf(f) == ItemKind.Game).OrderBy(f => f, StringComparer.Ordinal));
            // The carousel takes a spacing between its tiles, besides what Home's row takes.
            Assert.True(LayoutCatalog.NodeTypes["carousel"].Properties.ContainsKey("spacing"));
            Assert.False(LayoutCatalog.NodeTypes["carousel"].Availability!["home"].ContainsKey("spacing"));
        }

        [Theory]
        [InlineData("home", "home.games", true)]
        [InlineData("home", null, true)]
        [InlineData("home", "home.quick-resume", false)]
        [InlineData("library", "home.games", false)]
        [InlineData("library", null, false)]
        public void OnlyACarouselOnHomesGamesOnHomeIsHomesRow(string surface, string? items, bool row)
        {
            Assert.Equal(row, LayoutCatalog.IsHomeRow(surface, items));
        }

        // ── The validator ────────────────────────────────────────────────────

        [Fact]
        public void ACarouselOnAnotherFeedOfGamesWithATemplateIsAccepted()
        {
            Assert.Empty(Validate(Home(Cards)));
            // Without a pick or a spacing too: it keeps its own pick then, and steps it without a previous or next.
            Assert.Empty(Validate(Home(Cards.Replace("\"spacing\": 12, ", "").Replace("\"selected\": \"home.quick-resume.selected\",", "")
                .Replace("\"previous\": \"home.quick-resume.previous\", \"next\": \"home.quick-resume.next\",", ""))));
        }

        [Fact]
        public void ACarouselNeedsAFeedOfItemsAndSaysWhichWouldDo()
        {
            var problems = Validate(Home(Cards.Replace("\"items\": \"home.quick-resume\"", "\"items\": \"home.hero\"")));
            AssertOnlyError(problems, At + ".items");
            Assert.Contains("The feeds of items on home are \"home.games\", \"home.quick-resume\"", problems[0].Message);

            // A surface with none is told so, and one with no feed named too.
            foreach (var items in new[] { "\"items\": \"settings.categories\", ", "" })
            {
                var settings = Validate($$"""
                    { "surface": "settings", "variants": { "default": { "type": "carousel", "id": "main", {{items}}"tile": "tile",
                      "focus": { "start": "main" } } } }
                    """);
                var error = Assert.Single(settings, p => p.IsError && p.Path == "$.variants.default.items");
                Assert.Contains("settings has no feed of items.", error.Message);
            }
        }

        [Fact]
        public void ACarouselsPickTileAndActionsAreChecked()
        {
            // The pick is a place in the carousel.
            AssertOnlyError(Validate(Home(Cards.Replace("\"selected\": \"home.quick-resume.selected\"", "\"selected\": \"home.hero\""))), At + ".selected");
            // A template from JSON draws its tiles: not one that is built in, nor none.
            AssertOnlyError(Validate(Home(Cards.Replace("\"tile\": \"tile\"", "\"tile\": \"home-tile\""))), At + ".tile");
            AssertOnlyError(Validate(Home(Cards.Replace("\"tile\": \"tile\", ", ""))), At + ".tile");
            AssertOnlyError(Validate(Home(Cards.Replace("\"tile\": \"tile\"", "\"tile\": \"tiel\""))), At + ".tile");
            // Only Home's row grows its pick.
            AssertOnlyError(Validate(Home(Cards.Replace("\"spacing\": 12", "\"focusScale\": 1.1, \"spacing\": 12"))), At + ".focusScale");
            // Its actions are the surface's own.
            AssertOnlyError(Validate(Home(Cards.Replace("\"activate\": \"home.quick-resume.open\"", "\"activate\": \"library.open\""))), At + ".activate");
        }

        [Fact]
        public void ACarouselOnHomesGamesStaysHomesOwnRow()
        {
            // Home's row takes only Home's own values: it isn't drawn from a template, however it is written.
            var row = Cards.Replace("\"items\": \"home.quick-resume\"", "\"items\": \"home.games\"");
            var problems = Validate(Home(row));
            Assert.Contains(problems, p => p.IsError && p.Path == At + ".tile");
            Assert.Contains(problems, p => p.IsError && p.Path == At + ".spacing");
        }

        // ── The resolver ─────────────────────────────────────────────────────

        [Fact]
        public void TheResolverPlansACarouselWithItsTileSpacingBindsAndRegion()
        {
            var (plan, problems) = Resolve(Home(Cards));
            Assert.Empty(problems);
            var cards = plan!.Find("cards")!;
            Assert.Equal(("carousel", "tile", 12d), (cards.Type, cards.Template, cards.Spacing));
            Assert.Equal(("home.quick-resume", "home.quick-resume.selected"), (cards.Binds["items"], cards.Binds["selected"]));
            Assert.True(cards.TakesCursor);
            Assert.Equal(160d, plan.Templates["tile"].Root.Placement.Width);

            var region = plan.Regions.Single(r => r.Id == "cards");
            Assert.Equal(
                new[] { ("activate", "home.quick-resume.open"), ("next", "home.quick-resume.next"), ("previous", "home.quick-resume.previous"), ("y", "home.quick-resume.close") },
                region.Buttons.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value)));
            Assert.Equal(new[] { "row" }, region.Moves["up"].Select(t => t.Id));

            // Home's row keeps no template: Home draws it.
            var row = plan.Find("row")!;
            Assert.Null(row.Template);
            Assert.True(HomeLayout.IsRow(row));
            Assert.False(HomeLayout.IsRow(cards));
            Assert.False(HomeLayout.IsGames(cards));
        }

        [Fact]
        public void ACarouselsTileMustSayHowWideItIs()
        {
            var (_, problems) = Resolve(Home(Cards.Replace("\"tile\": \"tile\"", "\"tile\": \"unsized\"")));
            Assert.Equal(At + ".tile", Assert.Single(problems).Path);
            Assert.Contains("gives its root no \"width\"", problems[0].Message);
        }

        // ── Where it scrolls and what it builds ──────────────────────────────

        /// <summary>Tiles 200 wide, 16 apart, with 5 of room for the ring at each end.</summary>
        private static readonly CarouselWindow Window = new(200, 16, 5);

        [Fact]
        public void TilesSitOneStepApartAfterTheRoomForTheRing()
        {
            Assert.Equal(216, Window.Step);
            Assert.Equal(5, Window.Left(0));
            Assert.Equal(653, Window.Left(3));
            Assert.Equal(858, Window.Extent(4));
            Assert.Equal(0, Window.Extent(0));
            Assert.Equal(358, Window.MaxScroll(4, 500));
            Assert.Equal(0, Window.MaxScroll(2, 500));
        }

        [Fact]
        public void ThePickIsKeptWholeInViewWithAsLittleScrollAsItTakes()
        {
            // Moving right scrolls only once the pick and its ring would leave the view.
            Assert.Equal(0, Window.ScrollFor(0, 10, 0, 500));
            Assert.Equal(0, Window.ScrollFor(1, 10, 0, 500));
            Assert.Equal(142, Window.ScrollFor(2, 10, 0, 500));
            // Moving back left leaves the scroll while the pick is in view, then brings the pick's left edge in.
            Assert.Equal(142, Window.ScrollFor(1, 10, 142, 500));
            Assert.Equal(0, Window.ScrollFor(0, 10, 142, 500));
            // The last tile ends the row; no pick, or one outside the row, keeps the scroll within the row.
            Assert.Equal(1654, Window.ScrollFor(9, 10, 0, 500));
            Assert.Equal(1654, Window.ScrollFor(-1, 10, 5000, 500));
            Assert.Equal(0, Window.ScrollFor(12, 10, -20, 500));
            // On a whole screen pixel.
            Assert.Equal(215 / 1.5, Window.ScrollFor(2, 10, 0, 499, scale: 1.5), 6);
        }

        [Fact]
        public void OnlyTheTilesInViewAndOneMoreAtEachSideAreBuilt()
        {
            // At the start: tiles 0 to 2 show, and the next one is built ahead.
            Assert.Equal((0, 4), Window.Realized(0, 0, 500, 10));
            Assert.Equal((0, 3), Window.Realized(0, 0, 500, 10, slack: 0));
            // On the way to a scroll: every tile shown between the two.
            Assert.Equal((0, 4), Window.Realized(0, 142, 500, 10));
            Assert.Equal((0, 5), Window.Realized(0, 300, 500, 10));
            // At the end.
            Assert.Equal((7, 10), Window.Realized(1654, 1654, 500, 10, slack: 0));
            Assert.Equal((6, 10), Window.Realized(1654, 1654, 500, 10));
            // Nothing before the view is laid out, or in an empty row.
            Assert.Equal((0, 0), Window.Realized(0, 0, 0, 10));
            Assert.Equal((0, 0), Window.Realized(0, 0, 500, 0));
        }

        [Fact]
        public void ALongRowBuildsOnlyAFewTilesWhereverItIs()
        {
            const int count = 1000;
            for (int pick = 0; pick < count; pick += 37)
            {
                double scroll = Window.ScrollFor(pick, count, 0, 1280);
                var (first, end) = Window.Realized(scroll, scroll, 1280, count);
                Assert.InRange(pick, first, end - 1);
                // The view holds at most seven of these tiles; one more at each side.
                Assert.InRange(end - first, 1, 9);
            }
        }

        // ── The development theme ────────────────────────────────────────────

        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DevHome()
        {
            var result = HomeLayout.BuildTheme(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        [Fact]
        public void TheDevelopmentHomeDrawsQuickResumesGamesWithACarousel()
        {
            var plan = DevHome();
            var strip = plan.Find("strip")!;
            Assert.Equal(("carousel", "game-carousel-tile", 12d), (strip.Type, strip.Template, strip.Spacing));
            Assert.Equal(("home.quick-resume", "home.quick-resume.selected"), (strip.Binds["items"], strip.Binds["selected"]));
            Assert.Equal("home.quick-resume", strip.When!.Feed);
            Assert.False(HomeLayout.IsGames(strip));
            Assert.Equal(176d, plan.Templates["game-carousel-tile"].Root.Placement.Width);

            // It shows only in the strip's position, inside a stack that says so.
            var holder = plan.Root.DescendantsAndSelf().Single(n => n.Children.Contains(strip));
            Assert.Equal(("home.quick-resume.placement", "strip"), (holder.When!.Feed, holder.When.Is!.Text));

            // Home drives it as Quick Resume's strip: across, with Quick Resume's actions.
            var regions = new HomeRegions(plan);
            Assert.Equal("strip", regions.Strip);
            Assert.True(regions.IsQuickResume("strip"));
            Assert.Equal(("previous", "next"), (regions.Inside("strip", PadButton.Left), regions.Inside("strip", PadButton.Right)));
            Assert.Equal("games", regions.Main);
            var region = plan.Regions.Single(r => r.Id == "strip");
            Assert.Equal(new[] { "home.quick-resume.close", "home.quick-resume.next", "home.quick-resume.open", "home.quick-resume.previous",
                    "home.quick-resume.suspend" },
                region.Carries.Distinct().OrderBy(a => a, StringComparer.Ordinal));

            // Home runs a drawn strip's own bindings, so it binds every press Home's strip answers: A opens, X closes, Y suspends.
            Assert.True(region.Generic);
            Assert.Equal("home.quick-resume.open", region.Buttons[region.ButtonFor(PadButton.A)!]);
            Assert.Equal("home.quick-resume.close", region.Buttons[region.ButtonFor(PadButton.X)!]);
            Assert.Equal("home.quick-resume.suspend", region.Buttons[region.ButtonFor(PadButton.Y)!]);
        }

        [Fact]
        public void TheDevelopmentHomesCarouselIsInTheCursorsReach()
        {
            var plan = DevHome();
            var state = FocusManagerTests.State("Strip", cards: true, onGame: true, fromQuickResume: false);
            var reached = LayoutProofTests.Walk(FocusManagerTests.Cursor(FocusManagerTests.HomeGraph(plan, state)));
            Assert.Contains(new FocusSpot(false, "strip"), reached);

            // Elsewhere it doesn't show, so the cursor never lands on it.
            foreach (var position in new[] { "Row", "Dock" })
            {
                var other = FocusManagerTests.State(position, cards: true, onGame: true, fromQuickResume: false);
                Assert.DoesNotContain(new FocusSpot(false, "strip"), LayoutProofTests.Walk(FocusManagerTests.Cursor(FocusManagerTests.HomeGraph(plan, other))));
            }
        }
    }
}
