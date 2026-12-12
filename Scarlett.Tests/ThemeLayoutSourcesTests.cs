using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Every screen is arranged at start-up from the active theme's own layout for it when that can be used, otherwise
    /// from Scarlett Default's (<see cref="LayoutSources"/>); an error costs only what it is in (a layout file its screen,
    /// a template file the screens that draw it, a token value that token), while one in a manifest or theme.json rejects
    /// the package; and the development theme proves it with a Library whose rail is on the right and panels whose hints
    /// are above the list.
    /// </summary>
    public sealed class ThemeLayoutSourcesTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static string DevFolder() => Path.Combine(Path.GetDirectoryName(LayoutCatalogTests.DefaultPackageFolder())!, DevId);

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(DevFolder()),
            _ => null,
        };

        private static ThemeLoadResult Load(string id) => ThemeLoader.LoadAndValidate(Find(id)!, Find);

        private static ThemeLoadResult Load(IPackageFiles package) => ThemeLoader.LoadAndValidate(package, Find);

        private static string DevFile(string path) => File.ReadAllText(Path.Combine(DevFolder(), path));

        private static string Manifest(string id) =>
            $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "{{id}}", "name": "Example", "version": "1.0.0", "theme": "theme.json" }""";

        /// <summary>A theme package in memory: its manifest, its theme.json and its other files by path.</summary>
        private static MemoryPackageFiles Package(string themeJson, params (string Path, string Text)[] files)
        {
            var all = new Dictionary<string, string> { ["manifest.json"] = Manifest("example.broken"), ["theme.json"] = themeJson };
            foreach (var (path, text) in files) all[path] = text;
            return new MemoryPackageFiles(all);
        }

        private static PlanLength Px(double pixels) => new(PlanLengthKind.Pixels, pixels);
        private static PlanLength Star(double share) => new(PlanLengthKind.Star, share);
        private static readonly PlanLength Auto = new(PlanLengthKind.Auto, 1);

        private static IEnumerable<string> Targets(PlanNode node, string move) => node.Moves[move].Select(t => t.Id);

        /// <summary>Every screen arranged through <see cref="LayoutSources"/>, with its own resolve.</summary>
        private static readonly (string Surface, Func<ThemeLoadResult, LayoutTimings?, SurfaceLayoutResult> Resolve)[] Screens =
        {
            (LibraryLayout.Surface, LibraryLayout.Resolve), (GamePassLayout.Surface, GamePassLayout.Resolve), (StoreLayout.Surface, StoreLayout.Resolve),
            (FriendsLayout.Surface, FriendsLayout.Resolve), (GamePageLayout.Surface, GamePageLayout.Resolve),
            (MediaViewerLayout.Surface, MediaViewerLayout.Resolve), (LaunchLayout.Surface, LaunchLayout.Resolve),
            (SettingsLayout.Surface, SettingsLayout.Resolve), (PanelLayout.Surface, PanelLayout.Resolve),
            (GameMenuLayout.Surface, GameMenuLayout.Resolve), (QuickAccessLayout.Surface, QuickAccessLayout.Resolve),
        };

        // ── The development theme's two layouts ──────────────────────────────

        [Fact]
        public void TheDevelopmentLibraryHasItsRailOnTheRight()
        {
            var result = LibraryLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            var plan = result.Plan!;
            Assert.Equal("layouts/library.json", plan.File);

            // The rail in a 190-pixel column at the right, the search bar, the grid and the rest in the column before it.
            Assert.Equal(new[] { Star(1), Px(190) }, plan.Root.Columns);
            var rail = plan.Find(ScreenRegions.Rail)!;
            Assert.Equal(1, rail.Placement.Column);
            Assert.Null(plan.Find(ScreenRegions.Main)!.Placement.Column);
            // Every piece once, the regions under the IDs the shell's code reads, starting on the grid (LibraryLayout.Check).
            Assert.All(LibraryLayout.Placed(plan), placed => Assert.Equal(1, placed.Value));
            Assert.Equal(new[] { ScreenRegions.Search, ScreenRegions.Main, ScreenRegions.Rail }, plan.Regions.Select(r => r.Id));
            Assert.Equal(ScreenRegions.Main, plan.FocusStart);

            // Right from the grid's last column to the rail; Left, B and Right (which A on the rail sends) back.
            Assert.Equal(new[] { ScreenRegions.Rail }, Targets(plan.Find(ScreenRegions.Main)!, "right"));
            Assert.False(plan.Find(ScreenRegions.Main)!.Moves.ContainsKey("left"));
            foreach (var move in new[] { "left", "right", "back" }) Assert.Equal(new[] { ScreenRegions.Main }, Targets(rail, move));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheDevelopmentLibrarysRequiredActionsAndTheHeaderAreInReachInsideItsFrame(bool downloads)
        {
            var frame = ShellLayout.Build(Find(DevId)!, Find).Plan!;
            var plan = LibraryLayout.Build(Find(DevId)!, Find).Plan!;
            var focus = new FocusManager(FocusGraph.FromPlan(frame, showing: id => id != "downloads" || downloads));
            focus.Show(LibraryLayout.Focus(plan, () => true));

            var reached = LayoutProofTests.Walk(focus);
            Assert.Equal(
                (downloads ? new[] { "downloads", "power", "settings" } : new[] { "power", "settings" })
                    .Concat(new[] { ScreenRegions.Main, ScreenRegions.Rail, ScreenRegions.Search }),
                reached.OrderBy(s => !s.InFrame).ThenBy(s => s.Region, StringComparer.Ordinal).Select(s => s.Region));
            var regions = plan.Regions.ToDictionary(r => r.Id!);
            var carried = reached.Where(s => !s.InFrame).SelectMany(s => regions[s.Region].Carries).ToHashSet(StringComparer.Ordinal);
            var required = LayoutCatalog.Surfaces[LibraryLayout.Surface].Actions.Where(a => a.Required).Select(a => a.Id).ToList();
            Assert.NotEmpty(required);
            Assert.All(required, action => Assert.True(carried.Contains(action), $"{action} is out of reach."));

            // The moves through the manager: the rail and back, and Down past the grid's bottom on to the header below.
            var main = new FocusSpot(false, ScreenRegions.Main);
            Assert.Equal(new FocusSpot(false, ScreenRegions.Rail), focus.Find(main, FocusManager.Right));
            Assert.Equal(main, focus.Find(new FocusSpot(false, ScreenRegions.Rail), FocusManager.Left));
            Assert.Equal(main, focus.Find(new FocusSpot(false, ScreenRegions.Rail), FocusManager.Back));
            Assert.Equal(new FocusSpot(true, "power"), focus.Find(main, FocusManager.Down));
        }

        [Fact]
        public void TheDevelopmentPanelsHaveTheirHintsAboveTheList()
        {
            var result = PanelLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            var plan = result.Plan!;
            Assert.Equal("layouts/panel.json", plan.File);
            Assert.Equal(new[] { Auto, Auto, Auto, Star(1) }, plan.Root.Rows);
            Assert.All(PanelLayout.Placed(plan), placed => Assert.Equal(1, placed.Value));

            // The hints in the row above the list, 12 over it; the title and the extra content as Scarlett Default has them.
            var hints = plan.Root.Children.Single(n => n.Name == PanelLayout.Hints);
            Assert.Equal(2, hints.Placement.Row);
            Assert.Equal(new PlanThickness(16, 0, 0, 12), hints.Placement.Margin);
            var frame = PanelLayout.FrameOf(plan);
            Assert.Equal((1, 3), (frame.ExtraRow, frame.ListRow));
            // The list is the one region, where the cursor starts; panels have no Required actions to reach.
            Assert.Equal(new[] { PanelLayout.ListId }, plan.Regions.Select(r => r.Id));
            Assert.Equal(PanelLayout.ListId, plan.FocusStart);
            Assert.DoesNotContain(LayoutCatalog.Surfaces[PanelLayout.Surface].Actions, a => a.Required);
        }

        // ── The choice ───────────────────────────────────────────────────────

        [Fact]
        public void EachScreenTakesTheThemesOwnLayoutOrScarlettDefaults()
        {
            var sources = new LayoutSources(Load(ThemeLoader.DefaultId), Load(DevId));
            foreach (var (surface, resolve) in Screens)
            {
                var result = sources.Resolve(surface, resolve);
                Assert.Empty(result.Problems.Select(p => p.ToString()));
                bool own = surface is "library" or "store" or "panel";
                Assert.Equal(own ? DevId : null, result.DrawnFrom);
                // A layout the theme inherits is taken from Scarlett Default's own load, named as Scarlett Default names it.
                Assert.False(result.Plan!.File.StartsWith(ThemeLoader.DefaultId + "/", StringComparison.Ordinal), surface);
                Assert.Equal(own ? DevId : ThemeLoader.DefaultId, result.Theme!.Id);
            }
        }

        [Fact]
        public void WithoutAThemeEveryScreenIsScarlettDefaultsAsBefore()
        {
            var scarlettDefault = Load(ThemeLoader.DefaultId);
            var sources = new LayoutSources(scarlettDefault);
            foreach (var (surface, resolve) in Screens)
            {
                var result = sources.Resolve(surface, resolve);
                var direct = resolve(scarlettDefault, null);
                Assert.Empty(result.Problems);
                Assert.Null(result.DrawnFrom);
                Assert.Same(direct.Theme, result.Theme);
                Assert.Equal(direct.Plan!.File, result.Plan!.File);
                Assert.Equal(direct.Plan.Regions.Select(r => r.Id), result.Plan.Regions.Select(r => r.Id));
            }
        }

        // ── A failure is that screen's alone ─────────────────────────────────

        [Fact]
        public void ABrokenLayoutCostsOnlyItsScreen()
        {
            // The Library's layout has a node type that doesn't exist; the panels' is the development theme's, which is fine.
            var package = Package("""{ "apiVersion": 1, "layouts": { "library": "layouts/library.json", "panel": "layouts/panel.json" } }""",
                ("layouts/library.json", DevFile("layouts/library.json").Replace("\"type\": \"rail\"", "\"type\": \"rial\"", StringComparison.Ordinal)),
                ("layouts/panel.json", DevFile("layouts/panel.json")));
            var loaded = Load(package);
            Assert.Contains(loaded.Problems, p => p.IsError && p.File == "layouts/library.json");
            Assert.False(loaded.Rejected);
            Assert.True(loaded.LayoutFails(LibraryLayout.Surface));
            Assert.False(loaded.LayoutFails(PanelLayout.Surface));

            var sources = new LayoutSources(Load(ThemeLoader.DefaultId), loaded);
            var library = sources.Resolve(LibraryLayout.Surface, LibraryLayout.Resolve);
            Assert.Null(library.DrawnFrom);
            Assert.Equal("layouts/library.json", library.Plan!.File);
            Assert.Equal(ThemeLoader.DefaultId, library.Theme!.Id);
            var fallback = Assert.Single(library.Problems);
            Assert.False(fallback.IsError);
            Assert.Equal("layouts/library.json", fallback.File);

            var panel = sources.Resolve(PanelLayout.Surface, PanelLayout.Resolve);
            Assert.Equal("example.broken", panel.DrawnFrom);
            Assert.Equal(3, panel.Plan!.Root.Children.Single(n => n.Type == PanelLayout.List).Placement.Row);
            // A screen the package has no layout for gets Scarlett Default's, with nothing to say.
            var store = sources.Resolve(StoreLayout.Surface, StoreLayout.Resolve);
            Assert.Null(store.DrawnFrom);
            Assert.Empty(store.Problems);
            Assert.Equal("layouts/store.json", store.Plan!.File);
        }

        [Fact]
        public void ALayoutThatFailsItsScreensOwnCheckFallsBackToScarlettDefaults()
        {
            // Valid to the validator, but the Library's code needs Downloads' list placed (LibraryLayout.Check).
            string library = DevFile("layouts/library.json").Replace(
                """{ "type": "part", "name": "library.downloads", "row": 1 }""", """{ "type": "spacer", "row": 1 }""", StringComparison.Ordinal);
            Assert.DoesNotContain("library.downloads", library, StringComparison.Ordinal);
            var loaded = Load(Package("""{ "apiVersion": 1, "layouts": { "library": "layouts/library.json" } }""", ("layouts/library.json", library)));
            Assert.Empty(loaded.Problems.Select(p => p.ToString()));

            var result = new LayoutSources(Load(ThemeLoader.DefaultId), loaded).Resolve(LibraryLayout.Surface, LibraryLayout.Resolve);
            Assert.Null(result.DrawnFrom);
            Assert.Equal(ThemeLoader.DefaultId, result.Theme!.Id);
            Assert.Contains(result.Problems, p => p.IsError && p.Message.Contains(LibraryLayout.Downloads, StringComparison.Ordinal));
            Assert.Contains(result.Problems, p => !p.IsError && p.File == "layouts/library.json" && p.Path == "$");
        }

        [Fact]
        public void AMissingLayoutFileCostsOnlyItsScreen()
        {
            var loaded = Load(Package("""{ "apiVersion": 1, "layouts": { "library": "layouts/nowhere.json", "panel": "layouts/panel.json" } }""",
                ("layouts/panel.json", DevFile("layouts/panel.json"))));
            var problem = Assert.Single(loaded.Problems);
            Assert.Equal(("theme.json", "$.layouts.library"), (problem.File, problem.Path));
            Assert.Equal(ProblemScope.Layout, ThemeLoader.ScopeOf(problem, loaded.Theme, out string? surface));
            Assert.Equal(LibraryLayout.Surface, surface);
            Assert.False(loaded.Rejected);
            Assert.Null(LibraryLayout.Resolve(loaded).Plan);
            Assert.NotNull(PanelLayout.Resolve(loaded).Plan);
        }

        [Fact]
        public void ABrokenTemplateCostsTheScreensThatDrawIt()
        {
            // The development Home with its row template broken: Home can't be drawn from it, the panels still can.
            string row = DevFile("templates/game-list-row.json").Replace("\"type\": \"text\"", "\"type\": \"txet\"", StringComparison.Ordinal);
            var loaded = Load(Package("""
                { "apiVersion": 1,
                  "templates": { "game-list-row": "templates/game-list-row.json", "game-details-pane": "templates/game-details-pane.json",
                    "game-carousel-tile": "templates/game-carousel-tile.json" },
                  "layouts": { "home": "layouts/home.json", "panel": "layouts/panel.json" } }
                """,
                ("templates/game-list-row.json", row),
                ("templates/game-details-pane.json", DevFile("templates/game-details-pane.json")),
                ("templates/game-carousel-tile.json", DevFile("templates/game-carousel-tile.json")),
                ("layouts/home.json", DevFile("layouts/home.json")),
                ("layouts/panel.json", DevFile("layouts/panel.json"))));
            Assert.False(loaded.Rejected);
            Assert.True(loaded.TemplateFails("game-list-row"));
            Assert.False(loaded.TemplateFails("game-details-pane"));
            Assert.False(loaded.LayoutFails(HomeLayout.Surface));

            var home = HomeLayout.ResolveTheme(loaded);
            Assert.Null(home.Plan);
            Assert.Contains(home.Problems, p => p.IsError && (p.File == "templates/game-list-row.json" || p.Message.Contains("game-list-row", StringComparison.Ordinal)));
            Assert.NotNull(PanelLayout.Resolve(loaded).Plan);
        }

        [Fact]
        public void AnErrorInTheManifestOrInThemeJsonRejectsThePackage()
        {
            var panel = ("layouts/panel.json", DevFile("layouts/panel.json"));
            // theme.json: a list cursor that doesn't exist.
            var badDefinition = Load(Package("""{ "apiVersion": 1, "listCursor": "zigzag", "layouts": { "panel": "layouts/panel.json" } }""", panel));
            Assert.True(badDefinition.Rejected);
            Assert.Null(PanelLayout.Resolve(badDefinition).Plan);
            var sources = new LayoutSources(Load(ThemeLoader.DefaultId), badDefinition);
            Assert.Null(sources.Resolve(PanelLayout.Surface, PanelLayout.Resolve).DrawnFrom);
            // A base that isn't installed.
            Assert.True(Load(Package("""{ "apiVersion": 1, "base": "example.nowhere", "layouts": { "panel": "layouts/panel.json" } }""", panel)).Rejected);
            // The manifest: a theme for another API version doesn't load at all.
            var files = new Dictionary<string, string>
            {
                ["manifest.json"] = Manifest("example.broken").Replace("\"apiVersion\": 1", "\"apiVersion\": 2", StringComparison.Ordinal),
                ["theme.json"] = """{ "apiVersion": 1 }""",
            };
            var badManifest = Load(new MemoryPackageFiles(files));
            Assert.Null(badManifest.Theme);
            Assert.True(badManifest.Rejected);
        }

        [Fact]
        public void ABadTokenValueFallsBackToScarlettDefaultsValueForThatTokenOnly()
        {
            var loaded = Load(Package("""
                { "apiVersion": 1, "colors": { "accent": "#E0313B", "surface": "blue" }, "radii": { "radiusMedium": -3 },
                  "layouts": { "panel": "layouts/panel.json" } }
                """, ("layouts/panel.json", DevFile("layouts/panel.json"))));

            // Each bad value is an error at its place in theme.json, logged with the load, and costs nothing else.
            foreach (var path in new[] { "$.colors.surface", "$.radii.radiusMedium" })
            {
                var problem = Assert.Single(loaded.Problems, p => p.Path == path);
                Assert.True(problem.IsError);
                Assert.Equal(ProblemScope.Token, ThemeLoader.ScopeOf(problem, loaded.Theme, out _));
            }
            Assert.False(loaded.Rejected);
            Assert.NotNull(PanelLayout.Resolve(loaded).Plan);

            // The good value is the theme's; each bad one is Scarlett Default's.
            var values = TokenValues.From(loaded.Theme!.Tokens);
            var scarlettDefault = TokenValues.From(Load(ThemeLoader.DefaultId).Theme!.Tokens);
            Assert.Equal(0xFFE0313Bu, values.Color("accent"));
            Assert.Equal(scarlettDefault.Color("surface"), values.Color("surface"));
            Assert.Equal(scarlettDefault.Numbers["radiusMedium"], values.Numbers["radiusMedium"]);
        }

        [Fact]
        public void APlainBackgroundAndTheArtWashFollowAThemesOwnBackgroundUnlessItSetsThem()
        {
            var onlyBackground = TokenValues.From(Load(Package("""
                { "apiVersion": 1, "colors": { "background": "#120E1A" }, "layouts": { "panel": "layouts/panel.json" } }
                """, ("layouts/panel.json", DevFile("layouts/panel.json")))).Theme!.Tokens);
            Assert.Equal(0xFF120E1Au, onlyBackground.Color("backgroundPlain"));
            Assert.Equal(0xFF120E1Au, onlyBackground.Color("artWash"));

            // A theme that sets one keeps it; one that doesn't set its background keeps Scarlett Default's for both.
            var ownWash = TokenValues.From(Load(Package("""
                { "apiVersion": 1, "colors": { "background": "#120E1A", "artWash": "#203040" }, "layouts": { "panel": "layouts/panel.json" } }
                """, ("layouts/panel.json", DevFile("layouts/panel.json")))).Theme!.Tokens);
            Assert.Equal(0xFF120E1Au, ownWash.Color("backgroundPlain"));
            Assert.Equal(0xFF203040u, ownWash.Color("artWash"));
            var scarlettDefault = TokenValues.From(Load(ThemeLoader.DefaultId).Theme!.Tokens);
            var accentOnly = TokenValues.From(Load(Package("""
                { "apiVersion": 1, "colors": { "accent": "#E0313B" }, "layouts": { "panel": "layouts/panel.json" } }
                """, ("layouts/panel.json", DevFile("layouts/panel.json")))).Theme!.Tokens);
            Assert.Equal(scarlettDefault.Color("backgroundPlain"), accentOnly.Color("backgroundPlain"));
            Assert.Equal(scarlettDefault.Color("artWash"), accentOnly.Color("artWash"));
        }
    }
}
