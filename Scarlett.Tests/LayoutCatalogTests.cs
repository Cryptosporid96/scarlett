using Scarlett.HostApi;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds the layout catalog to the code and the contract: each surface's feeds and actions are exactly its view
    /// model's, built the way that model's own tests build it, and the Required actions are surface-contracts.md's.
    /// Also checks that the Scarlett Default package in the repository loads and validates cleanly.
    /// </summary>
    public sealed class LayoutCatalogTests
    {
        internal static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Scarlett.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }

        internal static string DefaultPackageFolder() => Path.Combine(RepoRoot(), "Scarlett", "Themes", ThemeLoader.DefaultId);

        internal static string BladesPackageFolder() => Path.Combine(RepoRoot(), "Scarlett", "Themes", OfficialThemes.BladesId);

        /// <summary>
        /// A development package that lives only with the tests (Fixtures/Themes): Home as a list with a details pane,
        /// a layout of each page of its own, colours, templates. It proves what a theme other than Scarlett Default can
        /// do; the app ships no development package.
        /// </summary>
        internal static string ListFixtureFolder() => Path.Combine(RepoRoot(), "Scarlett.Tests", "Fixtures", "Themes", ListFixtureId);

        internal const string ListFixtureId = "scarlett.dev.list-home";

        // ── Scarlett Default ─────────────────────────────────────────────────

        [Fact]
        public void ScarlettDefaultLoadsAndValidatesWithNoProblems()
        {
            var package = new FolderPackageFiles(DefaultPackageFolder());
            var result = ThemeLoader.LoadAndValidate(package, id => id == ThemeLoader.DefaultId ? package : null);

            Assert.Empty(result.Problems.Select(p => p.ToString()));
            var theme = result.Theme!;
            Assert.Equal(ThemeLoader.DefaultId, theme.Id);
            Assert.Equal("Scarlett Default", theme.Packages[0].Manifest.Name);
            Assert.Single(theme.Packages);
            Assert.Equal(new[] { "friends", "game-menu", "game-page", "game-pass", "home", "launch", "library", "media-viewer", "panel", "quick-access", "settings", "shell", "store" }, Sorted(theme.Layouts.Keys));
            Assert.Equal(LayoutCatalog.BuiltInTemplates.OrderBy(n => n), theme.BuiltInTemplates.OrderBy(n => n));
            Assert.Empty(theme.Templates);
            // Every token section, holding the compiled values (ThemeTokenValuesTests).
            Assert.Equal(Sorted(LayoutCatalog.TokenSections.Keys), Sorted(theme.Tokens.Keys));
        }

        // ── The catalog against the view models ──────────────────────────────

        private static string[] Sorted(IEnumerable<string> ids) => ids.OrderBy(id => id, StringComparer.Ordinal).ToArray();

        private static void AssertSurface(string surface, SurfaceModel model, params SurfaceModel[] more)
        {
            var spec = LayoutCatalog.Surfaces[surface];
            Assert.Equal(Sorted(more.Prepend(model).SelectMany(m => m.FeedIds)), Sorted(spec.Feeds));
            Assert.Equal(Sorted(more.Prepend(model).SelectMany(m => m.ActionIds)), Sorted(spec.Actions.Select(a => a.Id)));
        }

        private static HomeViewModel HomeModel() =>
            new(() => new List<Game>(), () => new List<Game>(), () => 10, () => QuickResumePlacement.Row, new ContributionRegistry(), _ => { }, _ => { }, _ => { }, () => { });

        private static LibraryViewModel LibraryModel()
        {
            var games = new List<Game>();
            var hidden = new List<Game>();
            var owned = new Dictionary<GameSource, List<StoreItem>>();
            var registry = new ContributionRegistry();
            LibraryCollections.Register(registry, LibraryCollections.Point, () => LibraryCatalog.Build(games, hidden, owned), () => new List<Game>(),
                () => hidden, _ => null, key => key);
            return new LibraryViewModel(registry, LibraryCollections.Point, () => LibraryCatalog.Build(games, hidden, owned), () => hidden,
                () => new List<(Game Game, AchievementGameSummary Summary)>(), () => 0, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, () => { });
        }

        private static GamePageViewModel GamePageModel()
        {
            var registry = new ContributionRegistry();
            var point = new ContributionPoint<GamePageAction<string>, GamePageState>(GamePageViewModel.PointId);
            GamePageAction<string> Button(string id) => new(id, () => { });
            GamePageViewModel.AddBuiltInButtons(registry, point, Button(GamePageViewModel.ChooseStore), Button(GamePageViewModel.Options),
                Button(GamePageViewModel.PauseDownload), Button(GamePageViewModel.CancelDownload));
            return new GamePageViewModel(() => new List<LibraryEntry>(), _ => false, _ => false, () => false, () => { },
                GamePageViewModel.Buttons(registry, point), GamePageLayout.LastResort());
        }

        private static LaunchViewModel LaunchModel() => new(() => null, () => false, () => false, _ => true);

        [Fact]
        public void EachSurfacesFeedsAndActionsAreExactlyItsViewModels()
        {
            AssertSurface("home", HomeModel());
            AssertSurface("library", LibraryModel());
            AssertSurface("game-pass", new GamePassViewModel(() => new List<StoreItem>(), () => new List<StoreItem>(),
                () => new Dictionary<string, List<string>>(), Array.Empty<string>(), () => false, () => true, () => new List<Game>(), title => title,
                _ => { }, _ => { }));
            AssertSurface("store", new StoreViewModel(() => new List<(string Title, List<StoreGame> Games)>(), () => false,
                new Dictionary<string, StoreGame>(), _ => Task.FromResult(new List<StoreGame>()), _ => { }, _ => { }));
            AssertSurface("friends", new FriendsViewModel(() => new List<Person>(), _ => { }, _ => { }));
            AssertSurface("game-page", GamePageModel());
            // The loading screen is drawn inside the game page, from a layout of its own.
            AssertSurface("launch", LaunchModel());
            // The media viewer is drawn from the game page's model.
            AssertSurface("media-viewer", GamePageModel());
            AssertSurface("settings", new SettingsViewModel());
            AssertSurface("game-menu", new GameMenuViewModel(() => new List<SuspendedGame>(), () => (JsonObject?)null, () => true, (_, _) => { }));
            // Quick access's card is drawn from the in-game menu's model.
            AssertSurface("quick-access", new GameMenuViewModel(() => new List<SuspendedGame>(), () => (JsonObject?)null, () => true, (_, _) => { }));
            AssertSurface("livingroom", new LivingRoomViewModel(() => Array.Empty<Game>(), () => 0UL, _ => { }, (_, _) => { }));
            AssertSurface("tour", new WelcomeTourViewModel(() => true, _ => true));

            // The shell has no view model yet: no feeds or actions, only parts. Nor have the side panels.
            Assert.Empty(LayoutCatalog.Surfaces["shell"].Feeds);
            Assert.Empty(LayoutCatalog.Surfaces["shell"].Actions);
            Assert.Empty(LayoutCatalog.Surfaces["panel"].Feeds);
            Assert.Empty(LayoutCatalog.Surfaces["panel"].Actions);
            Assert.Equal(new[] { "friends", "game-menu", "game-page", "game-pass", "home", "launch", "library", "livingroom", "media-viewer", "panel", "quick-access", "settings", "shell", "store", "tour" },
                Sorted(LayoutCatalog.Surfaces.Keys));
        }

        [Fact]
        public void EveryRequiredActionInTheContractIsMarkedSo()
        {
            // The actions tables of surface-contracts.md: | `id`, `id` | argument | does | Yes… or No |.
            var required = new HashSet<string>(StringComparer.Ordinal);
            var optional = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in File.ReadLines(Path.Combine(RepoRoot(), "docs", "surface-contracts.md")))
            {
                if (!line.StartsWith("| `", StringComparison.Ordinal)) continue;
                var cells = line.Split('|').Select(c => c.Trim()).ToArray();
                if (cells.Length != 6) continue;
                bool yes = cells[4].StartsWith("Yes", StringComparison.Ordinal);
                if (!yes && cells[4] != "No") continue;
                foreach (Match id in Regex.Matches(cells[1], "`([^`]+)`")) (yes ? required : optional).Add(id.Groups[1].Value);
            }
            Assert.NotEmpty(required);

            // The media viewer is the game page's model with only stepping required, so it is left out here, and Quick
            // access's card has the in-game menu's actions, so it is left out too.
            var actions = LayoutCatalog.Surfaces.Values.Where(s => s.Id is not ("media-viewer" or "quick-access")).SelectMany(s => s.Actions).ToList();
            Assert.Equal(Sorted(required), Sorted(actions.Where(a => a.Required).Select(a => a.Id)));
            foreach (var id in optional)
                Assert.Contains(actions, a => a.Id == id && !a.Required);

            // "Yes, with the strip or panel": only while either of Quick Resume's parts is in the layout.
            Assert.Equal(
                new[] { "home.quick-resume.close", "home.quick-resume.next", "home.quick-resume.open", "home.quick-resume.previous" },
                Sorted(LayoutCatalog.Surfaces["home"].Actions
                    .Where(a => a.RequiredWith != null && Sorted(a.RequiredWith).SequenceEqual(new[] { "home.quickResume.dock", "home.quickResume.strip" }))
                    .Select(a => a.Id)));
            Assert.All(LayoutCatalog.Surfaces.Values.SelectMany(s => s.Actions).Where(a => a.RequiredWith != null),
                a => Assert.Equal(2, a.RequiredWith!.Count));
            Assert.Equal(new[] { "gamepage.media.next", "gamepage.media.previous" },
                Sorted(LayoutCatalog.Surfaces["media-viewer"].Actions.Where(a => a.Required).Select(a => a.Id)));
        }

        [Fact]
        public void APartsActionsAreItsSurfaces()
        {
            foreach (var surface in LayoutCatalog.Surfaces.Values)
                foreach (var part in surface.Parts.Values)
                    Assert.All(part.Carries, action => Assert.True(surface.HasAction(action), $"{part.Name} carries {action}, which {surface.Id} hasn't"));
            // A part is one surface's only.
            var names = LayoutCatalog.Surfaces.Values.SelectMany(s => s.Parts.Keys).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
        }

        [Fact]
        public void HomesPartsAreTheOnesItsLayoutPlaces()
        {
            var home = LayoutCatalog.Surfaces["home"];
            Assert.Equal(
                new[]
                {
                    "home.empty", "home.hero.buttons", "home.hero.friends", "home.hero.meta", "home.hero.source", "home.hero.stats", "home.hero.title",
                    "home.jumpLabel", "home.quickResume.dock", "home.quickResume.strip",
                },
                Sorted(home.Parts.Keys));
            Assert.Equal(Sorted(HomeLayout.Parts), Sorted(home.Parts.Keys));
            // The hero's buttons and both Quick Resume parts take the cursor; the rest are only shown.
            Assert.Equal(new[] { "home.hero.buttons", "home.quickResume.dock", "home.quickResume.strip" },
                Sorted(home.Parts.Values.Where(p => p.TakesCursor).Select(p => p.Name)));
            var quickResume = new[] { "home.quick-resume.close", "home.quick-resume.next", "home.quick-resume.open", "home.quick-resume.previous", "home.quick-resume.select", "home.quick-resume.suspend" };
            Assert.Equal(quickResume, Sorted(home.Parts["home.quickResume.strip"].Carries));
            Assert.Equal(quickResume, Sorted(home.Parts["home.quickResume.dock"].Carries));
            Assert.Equal(new[] { "home.close", "home.library", "home.open", "home.suspend" }, Sorted(home.Parts["home.hero.buttons"].Carries));
        }

        [Fact]
        public void TheCarouselIsOnlyAvailableAsHomesOwnRow()
        {
            var availability = LayoutCatalog.NodeTypes["carousel"].Availability!;
            Assert.Equal(new[] { "home" }, availability.Keys);
            Assert.Equal("home.games", availability["home"]["items"]);
            Assert.Equal("home-tile", availability["home"]["tile"]);
            Assert.Null(availability["home"]["tileAlign"]);
            // Every fixed value it allows is one of Home's feeds or actions, or a built-in template.
            var home = LayoutCatalog.Surfaces["home"];
            Assert.All(availability["home"], kv => Assert.True(kv.Value == null || home.HasFeed(kv.Value) || home.HasAction(kv.Value) || LayoutCatalog.BuiltInTemplates.Contains(kv.Value),
                $"{kv.Key}: {kv.Value}"));
            // The other node types are available everywhere, except the shell's own, the Library's own and the panels' (below).
            Assert.All(LayoutCatalog.NodeTypes.Values.Where(t => t.Type is not ("carousel" or "tabStrip" or "statusArea" or "clock" or "hints"
                    or "tabPanel" or "rail" or "searchBar" or "coverGrid" or "shelves" or "padList")),
                t => Assert.Null(t.Availability));
        }

        [Fact]
        public void TheTabStripStatusAreaClockAndHintsAreOnlyTheShellsOwnForNow()
        {
            // Each is the shell's own element, placed like a part: none of its properties is available, but for the
            // tab strip's dot and style and the hints' padding, which take any of their values.
            foreach (var type in new[] { "tabStrip", "statusArea", "clock" })
            {
                var availability = LayoutCatalog.NodeTypes[type].Availability!;
                Assert.Equal(new[] { "shell" }, availability.Keys);
                if (type == "tabStrip") Assert.Equal(new[] { "dot", "order", "style" }, Sorted(availability["shell"].Keys));
                else Assert.Empty(availability["shell"]);
                Assert.False(LayoutCatalog.NodeTypes[type].TakesCursor);
            }
            Assert.Null(LayoutCatalog.NodeTypes["tabStrip"].Availability!["shell"]["dot"]);
            Assert.Null(LayoutCatalog.NodeTypes["tabStrip"].Availability!["shell"]["style"]);
            Assert.Equal(new[] { LayoutCatalog.TabIcons, LayoutCatalog.TabBlades }, LayoutCatalog.NodeTypes["tabStrip"].Properties["style"].Words);
            // The open tab's panel is the shell's too: a container, with its padding, that doesn't take the cursor and isn't supplied.
            var tabPanel = LayoutCatalog.NodeTypes["tabPanel"];
            Assert.Equal(new[] { "shell" }, tabPanel.Availability!.Keys);
            Assert.Equal(new[] { "padding" }, tabPanel.Availability["shell"].Keys);
            Assert.True(tabPanel.HoldsChildren);
            Assert.False(tabPanel.TakesCursor);
            Assert.DoesNotContain("tabPanel", LayoutResolver.Supplied);
            Assert.Contains("tabPanel", LayoutResolver.Drawn);
            var hints = LayoutCatalog.NodeTypes["hints"].Availability!;
            Assert.Equal(new[] { "game-page", "media-viewer", "shell" }, Sorted(hints.Keys));
            Assert.Equal(new[] { "padding" }, hints["shell"].Keys);
            Assert.Null(hints["shell"]["padding"]);
            // The game page's and the media viewer's own hint bars are "hints" too, only placed there.
            Assert.Empty(hints["game-page"]);
            Assert.Empty(hints["media-viewer"]);
            // The renderer places each as the element the surface supplies, as it places Home's row and the Library's controls.
            Assert.Equal(new[] { "carousel", "clock", "coverGrid", "hints", "padList", "rail", "searchBar", "shelves", "statusArea", "tabStrip" }, Sorted(LayoutResolver.Supplied));
            Assert.All(LayoutResolver.Supplied, type => Assert.Contains(type, LayoutResolver.Drawn));
            // Padding: the containers' and the hints'.
            Assert.Equal(new[] { "grid", "hints", "layer", "stack", "tabPanel" },
                Sorted(LayoutCatalog.NodeTypes.Values.Where(t => t.Properties.ContainsKey("padding")).Select(t => t.Type)));
        }

        [Fact]
        public void TheRailSearchBarAndCoverGridAreOnlyTheLibrarysOwnForNow()
        {
            // Each is the Library's own control, drawn by its code, with its own feeds and actions as the only values. The
            // search bar is also the Store's and Game Pass's own (StoreLayoutTests, GamePassLayoutTests).
            var library = LayoutCatalog.Surfaces["library"];
            var expected = new Dictionary<string, string[]>
            {
                ["rail"] = new[] { "items=library.sections", "next=library.section.next", "previous=library.section.previous", "selected=library.section" },
                ["searchBar"] = new[] { "typed=library.search" },
                ["coverGrid"] = new[] { "activate=library.open", "items=library.tiles", "x=library.sort.set" },
            };
            foreach (var (type, values) in expected)
            {
                var spec = LayoutCatalog.NodeTypes[type];
                Assert.True(spec.TakesCursor);
                Assert.Equal(type == "searchBar" ? new[] { "game-pass", "library", "store" } : new[] { "library" }, Sorted(spec.Availability!.Keys));
                Assert.Equal(values, Sorted(spec.Availability["library"].Select(kv => $"{kv.Key}={kv.Value}")));
                Assert.All(spec.Availability["library"].Values, only => Assert.True(library.HasFeed(only!) || library.HasAction(only!), only));
                Assert.Contains(type, LayoutResolver.Supplied);
                Assert.Equal(1, LibraryLayout.Smart.Count(t => t == type));
            }
        }

        [Fact]
        public void TheLibrarysPartsAreTheOnesItsLayoutPlaces()
        {
            var library = LayoutCatalog.Surfaces["library"];
            Assert.Equal(new[] { "library.count", "library.downloads", "library.sort" }, Sorted(library.Parts.Keys));
            Assert.Equal(Sorted(LibraryLayout.Parts), Sorted(library.Parts.Keys));
            // None takes the cursor or carries an action: the grid's region is the cursor's while Downloads shows, and X
            // (Sort and filter) is the grid's.
            Assert.All(library.Parts.Values, p => Assert.False(p.TakesCursor || p.Later));
            Assert.All(library.Parts.Values, p => Assert.Empty(p.Carries));
        }

        [Fact]
        public void SettingsAndThePanelsPartsAreTheOnesTheirLayoutsPlace()
        {
            // Settings: the rail, the page and the hub's tiles, each a region carrying the category actions its buttons run.
            var settings = LayoutCatalog.Surfaces["settings"];
            Assert.Equal(Sorted(SettingsLayout.Parts), Sorted(settings.Parts.Keys));
            Assert.All(settings.Parts.Values, p => Assert.True(p.TakesCursor && !p.Later));
            Assert.Equal(new[] { "settings.category.next", "settings.category.previous", "settings.category.select" }, Sorted(settings.Parts["settings.rail"].Carries));
            Assert.Equal(new[] { "settings.category.next", "settings.category.previous" }, Sorted(settings.Parts["settings.page"].Carries));
            Assert.Equal(new[] { "settings.category.select" }, settings.Parts["settings.hub"].Carries);

            // The panels: the title, the extra content and the hints are only shown; the list, their own, is the one region.
            var panel = LayoutCatalog.Surfaces["panel"];
            Assert.Equal(new[] { "panel.extra", "panel.hints", "panel.title" }, Sorted(panel.Parts.Keys));
            Assert.Equal(Sorted(PanelLayout.Parts), Sorted(panel.Parts.Keys));
            Assert.All(panel.Parts.Values, p => Assert.False(p.TakesCursor || p.Later || p.Carries.Count > 0));
            var padList = LayoutCatalog.NodeTypes["padList"];
            Assert.True(padList.TakesCursor);
            Assert.Equal(new[] { "panel" }, padList.Availability!.Keys);
            Assert.Empty(padList.Availability["panel"]);
            Assert.Contains("padList", LayoutResolver.Supplied);
            Assert.Equal(new[] { "padList" }, PanelLayout.Smart);
        }

        [Fact]
        public void TheShellsPartsAreTheOnesItsLayoutPlaces()
        {
            var shell = LayoutCatalog.Surfaces["shell"];
            Assert.Equal(
                new[] { "shell.backdrop", "shell.content", "shell.downloads", "shell.overlays", "shell.power", "shell.profile", "shell.settings", "shell.toast" },
                Sorted(shell.Parts.Keys));
            // The overlays and the toast come with steps of their own: a layout doesn't place them yet, so nothing demands them.
            Assert.Equal(new[] { "shell.overlays", "shell.toast" }, Sorted(shell.Parts.Values.Where(p => p.Later).Select(p => p.Name)));
            Assert.Equal(Sorted(ShellLayout.Parts), Sorted(shell.Parts.Values.Where(p => !p.Later).Select(p => p.Name)));
            Assert.Equal(new[] { "clock", "hints", "statusArea", "tabStrip" }, Sorted(ShellLayout.Smart));
            // The content (where the showing tab's regions are) and the header's Downloads, Settings and Power take the
            // cursor; the rest are only shown.
            Assert.Equal(new[] { "shell.content", "shell.downloads", "shell.power", "shell.settings" },
                Sorted(shell.Parts.Values.Where(p => p.TakesCursor).Select(p => p.Name)));
            Assert.All(shell.Parts.Values, p => Assert.Empty(p.Carries));
            // Only Home's own parts are Home's: its hero art is inside the shell's backdrop part.
            Assert.All(LayoutCatalog.Surfaces.Values.SelectMany(s => s.Parts.Keys), name => Assert.NotEqual("home.hero.art", name));
        }

        [Fact]
        public void TheAppEmbedsScarlettDefault()
        {
            // HomeArrangement reads the package from the app's resources under this prefix.
            string project = File.ReadAllText(Path.Combine(RepoRoot(), "Scarlett", "Scarlett.csproj"));
            Assert.Contains("<EmbeddedResource Include=\"Themes\\scarlett.default\\**\\*.json\" LogicalName=\"Scarlett.Themes.scarlett.default/%(RecursiveDir)%(Filename)%(Extension)\" />",
                project);
        }

        [Fact]
        public void EveryPropertyNamedForATokenIsATokenOfThatKind()
        {
            // The type ramp, radii and durations the Theming code has, by the names design-tokens.md gives them.
            Assert.Equal(14, LayoutCatalog.Tokens.Count(t => t.Value == TokenKind.TypeSize));
            Assert.Equal(TokenKind.Color, LayoutCatalog.Tokens["accent"]);
            Assert.Equal(TokenKind.Radius, LayoutCatalog.Tokens["radiusXXL"]);
            Assert.Equal(TokenKind.Duration, LayoutCatalog.Tokens["durationSlow"]);
            Assert.Equal(TokenKind.Measure, LayoutCatalog.Tokens["homeRow.glow"]);
            Assert.Equal(TokenKind.Measure, LayoutCatalog.Tokens["homeRow.focusHeight"]);
            Assert.All(LayoutCatalog.TokenSections.Values, kind => Assert.Contains(kind, LayoutCatalog.Tokens.Values));
        }
    }
}
