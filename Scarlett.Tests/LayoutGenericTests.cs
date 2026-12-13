using Scarlett.Layout;
using Scarlett.Models;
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
    /// The generic half of the layout renderer, free of XAML: generic nodes and templates as the resolver plans them,
    /// <c>when</c>, item fields, token values and the reachability walk (docs/layout-renderer.md).
    /// </summary>
    public sealed class LayoutGenericTests
    {
        private const string File = "layouts/test.json";

        private static TemplateFile ParseTemplate(string name, string root, string states = "{}")
        {
            var problems = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate($"templates/{name}.json", $$"""{ "name": "{{name}}", "root": {{root}}, "states": {{states}} }""", problems);
            Assert.Empty(problems);
            return template!;
        }

        private static readonly TemplateFile Card = ParseTemplate("card",
            """
            { "type": "stack", "children": [
              { "type": "image", "id": "art", "field": "art.cover", "radius": "radiusMedium", "width": 120, "height": 160 },
              { "type": "text", "id": "title", "field": "title", "size": "label", "opacity": 0.7 },
              { "type": "text", "field": "badge", "when": { "field": "badge" } } ] }
            """,
            """
            { "focused": { "duration": "durationFast", "set": { "title": { "opacity": 1, "color": "accent" } } },
              "selected": { "set": { "title": { "weight": "semiBold" } } },
              "pressed": { "set": { "art": { "opacity": 0.8 } } } }
            """);

        private static (LayoutPlan? Plan, List<LayoutProblem> Problems) Resolve(string variant, params TemplateFile[] templates)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, $$"""{ "surface": "home", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            var problems = new List<LayoutProblem>();
            var plan = LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, problems, templates.ToDictionary(t => t.Name, StringComparer.Ordinal));
            return (plan, problems);
        }

        private static List<LayoutProblem> Validate(string variant, params TemplateFile[] templates)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, $$"""{ "surface": "home", "variants": { "default": {{variant}} } }""", parsed);
            Assert.Empty(parsed);
            var all = LayoutCatalog.BuiltInTemplates.Concat(templates.Select(t => t.Name)).ToList();
            return WithoutUnplacedActions(LayoutValidator.ValidateLayout(layout!, all, templates.Select(t => t.Name).ToList()));
        }

        /// <summary>
        /// A fragment of a surface lays out none of its Required actions, which is an error of its own; left out where a
        /// test looks at something else, so an error it expects isn't met by that one.
        /// </summary>
        internal static List<LayoutProblem> WithoutUnplacedActions(List<LayoutProblem> problems) =>
            problems.Where(p => !p.Message.Contains("isn't on any region of this variant", StringComparison.Ordinal)).ToList();

        private static string Report(IEnumerable<LayoutProblem> problems) => string.Join("\n", problems);

        // ── Plans ────────────────────────────────────────────────────────────

        [Fact]
        public void GenericNodesKeepTheirValuesTokensAndBindings()
        {
            var (plan, problems) = Resolve("""
                { "type": "layer", "children": [
                  { "type": "text", "id": "label", "text": "Hello", "size": "title", "weight": "bold", "color": "#80FF0000", "maxLines": 2 },
                  { "type": "image", "id": "hero", "feed": "home.hero", "field": "art.wide", "placeholder": "artPlaceholder" },
                  { "type": "shape", "fill": "surface", "stroke": "accent", "strokeWidth": 2, "radius": 8 },
                  { "type": "scroll", "orientation": "horizontal", "children": [ { "type": "spacer" } ] } ] }
                """);
            Assert.Empty(problems);
            var text = plan!.Find("label")!;
            Assert.Equal(PlanValue.Literal("Hello"), text.Style["text"]);
            Assert.Equal(PlanValue.Token("title"), text.Style["size"]);
            Assert.Equal(PlanValue.Word("bold"), text.Style["weight"]);
            Assert.Equal(PlanValue.Color(0x80FF0000), text.Style["color"]);
            Assert.Equal(PlanValue.Of(2), text.Style["maxLines"]);

            var image = plan.Find("hero")!;
            Assert.Equal("home.hero", image.Binds["feed"]);
            Assert.Equal("art.wide", image.Field);
            Assert.Equal(PlanValue.Token("artPlaceholder"), image.Style["placeholder"]);

            var shape = plan.Root.Children[2];
            Assert.Equal(PlanValue.Token("accent"), shape.Style["stroke"]);
            Assert.Equal(PlanValue.Of(8), shape.Style["radius"]);
            Assert.Equal(PlanOrientation.Horizontal, plan.Root.Children[3].Orientation);
        }

        // A text that names no size or color is drawn with the theme's body size and text color, not WinUI's defaults, so
        // a theme's text follows the theme. Both are tokens of their kind, and Scarlett Default gives each a value.
        [Fact]
        public void ATextWithoutSizeOrColorTakesTheThemesBodyAndTextTokens()
        {
            Assert.Equal(TokenKind.TypeSize, LayoutCatalog.Tokens[LayoutCatalog.TextSize]);
            Assert.Equal(TokenKind.Color, LayoutCatalog.Tokens[LayoutCatalog.TextColor]);
            var loaded = ThemeLoader.LoadAndValidate(new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()), _ => null);
            Assert.True(loaded.Theme!.Values.Numbers.ContainsKey(LayoutCatalog.TextSize));
            Assert.NotNull(loaded.Theme.Values.Color(LayoutCatalog.TextColor));

            // The plan keeps only what the node gives; the defaults are the renderer's, read when the text is built.
            var (plan, problems) = Resolve("""{ "type": "text", "id": "plain", "text": "Hi" }""");
            Assert.Empty(problems);
            Assert.False(plan!.Root.Style.ContainsKey("size"));
            Assert.False(plan.Root.Style.ContainsKey("color"));
        }

        [Fact]
        public void AListIsARegionWithItsTemplateTrailingNodeMovesAndActions()
        {
            var (plan, problems) = Resolve("""
                { "type": "layer", "focus": { "start": "games" }, "children": [
                  { "type": "list", "id": "games", "items": "home.games", "selected": "home.selected", "itemTemplate": "card",
                    "orientation": "horizontal", "spacing": 12, "previous": "home.previous", "next": "home.next", "activate": "home.open",
                    "up": "more", "trailing": { "type": "text", "text": "Full library" } },
                  { "type": "button", "id": "more", "text": "More", "activate": "home.library", "down": "games" } ] }
                """, Card);
            Assert.Empty(problems);
            var list = plan!.Find("games")!;
            Assert.Equal("card", list.Template);
            Assert.Equal(12.0, list.Spacing);
            Assert.Equal(("home.games", "home.selected"), (list.Binds["items"], list.Binds["selected"]));
            Assert.Equal("text", list.Trailing!.Type);
            Assert.True(list.TakesCursor);
            Assert.Equal("games", plan.FocusStart);

            Assert.Equal(new[] { "games", "more" }, plan.Regions.Select(r => r.Id));
            var region = plan.Regions[0];
            Assert.Equal(new[] { "more" }, region.Moves["up"].Select(t => t.Id));
            Assert.Equal("home.next", region.Buttons["next"]);
            Assert.Equal("home.library", plan.Regions[1].Buttons["activate"]);
            Assert.True(plan.Templates.ContainsKey("card"));
        }

        // A button's (or a list's, or a drawn carousel's) bound actions run only where something presses them: on Home,
        // through the shell (A, X, Y and ≡) and Home (the steps). A press maps to the button it binds, and nothing else.
        [Fact]
        public void AGenericRegionRunsWhatItBindsToAXYAndMenu()
        {
            var (plan, problems) = Resolve("""
                { "type": "layer", "focus": { "start": "go" }, "children": [
                  { "type": "button", "id": "go", "text": "Go", "activate": "home.library", "y": "home.close", "menu": "home.open", "down": "buttons" },
                  { "type": "part", "name": "home.hero.buttons", "id": "buttons", "up": "go" } ] }
                """);
            Assert.Empty(problems);
            var go = plan!.Regions[0];
            Assert.True(go.Generic);
            Assert.Equal("activate", go.ButtonFor(PadButton.A));
            Assert.Equal("y", go.ButtonFor(PadButton.Y));
            Assert.Equal("menu", go.ButtonFor(PadButton.Menu));
            Assert.Null(go.ButtonFor(PadButton.X)); // not bound: left to Home
            Assert.Null(go.ButtonFor(PadButton.B));
            Assert.Null(go.ButtonFor(PadButton.Down));
            Assert.Equal(new[] { "home.library", "home.close", "home.open" }.OrderBy(a => a), go.Carries.OrderBy(a => a));

            // A part runs its own actions, so it has no buttons for the shell to press.
            var buttons = plan.Regions[1];
            Assert.False(buttons.Generic);
            Assert.Null(buttons.ButtonFor(PadButton.A));
        }

        // Every list and carousel the layout draws on Home steps along its own axis through its bound previous and next,
        // not only the games and Quick Resume's: a second list down, a carousel across.
        [Fact]
        public void EveryListAndCarouselOnHomeStepsAlongItsAxis()
        {
            var (plan, problems) = Resolve("""
                { "type": "layer", "focus": { "start": "games" }, "children": [
                  { "type": "list", "id": "games", "items": "home.games", "selected": "home.selected", "itemTemplate": "card",
                    "previous": "home.previous", "next": "home.next", "down": "more" },
                  { "type": "list", "id": "more", "items": "home.games", "selected": "home.selected", "itemTemplate": "card",
                    "previous": "home.previous", "next": "home.next", "menu": "home.close", "up": "games", "down": "cards" },
                  { "type": "carousel", "id": "cards", "items": "home.quick-resume", "selected": "home.quick-resume.selected", "tile": "tile",
                    "previous": "home.quick-resume.previous", "next": "home.quick-resume.next", "up": "more" } ] }
                """, Card, ParseTemplate("tile", """{ "type": "spacer", "width": 100 }"""));
            Assert.Empty(problems);
            var regions = new HomeRegions(plan!);
            Assert.Equal(("games", "cards"), (regions.Main, regions.Strip));
            Assert.Equal(("previous", "next"), (regions.Inside("more", PadButton.Up), regions.Inside("more", PadButton.Down)));
            Assert.Null(regions.Inside("more", PadButton.Left));
            Assert.Equal(("previous", "next"), (regions.Inside("cards", PadButton.Left), regions.Inside("cards", PadButton.Right)));

            // ≡ on a list runs its menu action, through the shell.
            var more = plan!.Regions.Single(r => r.Id == "more");
            Assert.Equal("menu", more.ButtonFor(PadButton.Menu));
            Assert.Null(plan.Regions.Single(r => r.Id == "games").ButtonFor(PadButton.Menu));
        }

        [Fact]
        public void GenericRegionsRunTheirBoundActionsOnHomeAndTheTabs()
        {
            Assert.True(LayoutCatalog.IsGeneric("button", "friends", null));
            Assert.True(LayoutCatalog.IsGeneric("list", "home", "home.games"));
            Assert.True(LayoutCatalog.IsGeneric("carousel", "home", "home.quick-resume"));
            Assert.False(LayoutCatalog.IsGeneric("carousel", "home", "home.games")); // Home's row, drawn and driven by Home
            Assert.False(LayoutCatalog.IsGeneric("part", "home", null));
            Assert.False(LayoutCatalog.IsGeneric("searchBar", "library", null));

            // Home and the four tabs hand the shell their drawing; the screens with input of their own don't.
            Assert.Equal(new[] { "friends", "game-pass", "home", "library", "store" }, LayoutCatalog.RunsGenericActions.OrderBy(s => s, StringComparer.Ordinal));
            Assert.True(LayoutCatalog.RunsBoundActions("button", "home", null));
            Assert.True(LayoutCatalog.RunsBoundActions("button", "friends", null));
            Assert.True(LayoutCatalog.RunsBoundActions("carousel", "store", "store.games"));
            Assert.True(LayoutCatalog.RunsBoundActions("list", "library", "library.tiles"));
            Assert.False(LayoutCatalog.RunsBoundActions("list", "game-page", "home.games"));
            Assert.False(LayoutCatalog.RunsBoundActions("button", "settings", null));
            Assert.True(LayoutCatalog.RunsBoundActions("coverGrid", "library", "library.tiles"));
        }

        // Reachability doesn't count an action nothing can run: a button on the game page, whose input is its own and
        // doesn't ask its drawn layout, carries nothing, so the page's Required actions are reported as out of reach.
        [Fact]
        public void ReachabilityDoesNotCountAButtonsActionsWhereNothingRunsThem()
        {
            const string page = """
                { "surface": "game-page", "variants": { "default": { "type": "layer", "focus": { "start": "b" }, "children": [
                  { "type": "button", "id": "b", "activate": "gamepage.primary", "x": "gamepage.media.next", "y": "gamepage.media.previous" } ] } } }
                """;
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, page, parsed);
            Assert.Empty(parsed);
            var found = LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates.ToList(), new List<string>());
            foreach (var action in new[] { "gamepage.primary", "gamepage.media.next", "gamepage.media.previous" })
                Assert.Contains(found, p => p.IsError && p.Message.Contains($"\"{action}\" isn't on any region"));

            var problems = new List<LayoutProblem>();
            var plan = LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, problems)!;
            var region = Assert.Single(plan.Regions);
            Assert.True(region.Generic);
            Assert.Empty(region.Carries);
            Assert.Equal("gamepage.primary", region.Buttons["activate"]);
        }

        // A variant that names no moves (or no start) leaves reachability to the on-screen check, which only looks at the
        // regions that carry a Required action: one that no region carries at all is reported from the file.
        [Fact]
        public void ARequiredActionNoRegionCarriesIsAnErrorEvenWithoutMoves()
        {
            const string page = """
                { "surface": "game-page", "variants": { "default": { "type": "layer", "children": [
                  { "type": "button", "id": "a", "activate": "gamepage.primary" },
                  { "type": "button", "id": "b", "activate": "gamepage.primary" } ] } } }
                """;
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, page, parsed);
            Assert.Empty(parsed);
            var found = LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates.ToList(), new List<string>());
            foreach (var action in new[] { "gamepage.media.next", "gamepage.media.previous" })
                Assert.Contains(found, p => p.IsError && p.Message.Contains($"\"{action}\" isn't on any region of this variant"));

            // With a start but no moves, the same; and an action a region does carry is left to the on-screen check.
            const string friends = """
                { "surface": "friends", "variants": { "default": { "type": "layer", "focus": { "start": "a" }, "children": [
                  { "type": "button", "id": "a", "activate": "friends.play", "x": "friends.select.next", "y": "friends.select.previous" },
                  { "type": "button", "id": "b", "activate": "friends.play" } ] } } }
                """;
            layout = LayoutParser.ParseLayout(File, friends, parsed);
            Assert.Empty(parsed);
            found = LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates.ToList(), new List<string>());
            foreach (var action in new[] { "friends.play", "friends.select.next", "friends.select.previous" })
                Assert.DoesNotContain(found, p => p.Message.Contains($"\"{action}\" isn't on any region"));
        }

        // On a tab a button's bound actions count now: a Friends button that plays and steps carries those actions.
        [Fact]
        public void ReachabilityCountsAButtonsActionsOnATab()
        {
            const string friends = """
                { "surface": "friends", "variants": { "default": { "type": "layer", "focus": { "start": "b" }, "children": [
                  { "type": "button", "id": "b", "activate": "friends.play", "x": "friends.select.next", "y": "friends.select.previous" } ] } } }
                """;
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, friends, parsed);
            Assert.Empty(parsed);
            var found = LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates.ToList(), new List<string>());
            foreach (var action in new[] { "friends.play", "friends.select.next", "friends.select.previous" })
                Assert.DoesNotContain(found, p => p.Message.Contains($"\"{action}\" isn't on any region"));

            var plan = LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, new List<LayoutProblem>())!;
            Assert.Equal(new[] { "friends.play", "friends.select.next", "friends.select.previous" }, Assert.Single(plan.Regions).Carries.OrderBy(a => a, StringComparer.Ordinal));
        }

        [Fact]
        public void ATemplatesStatesAreInTheCatalogsOrderWithTheirDurations()
        {
            var (plan, problems) = Resolve("""{ "type": "template", "name": "card", "data": "home.hero" }""", Card);
            Assert.Empty(problems);
            var card = plan!.Templates["card"];
            Assert.Equal(new[] { "selected", "focused", "pressed" }, card.States.Select(s => s.Name));
            var focused = card.States[1];
            Assert.Equal(PlanValue.Token("durationFast"), focused.Duration);
            Assert.Contains(new PlanStateChange("title", "opacity", PlanValue.Of(1)), focused.Changes);
            Assert.Contains(new PlanStateChange("title", "color", PlanValue.Token("accent")), focused.Changes);
            Assert.Equal("home.hero", plan.Root.Binds["data"]);
            Assert.Equal(LayoutCatalog.AnimatedStateProperty, "opacity");
            Assert.Contains("opacity", LayoutCatalog.StateProperties);
        }

        [Fact]
        public void AMissingBuiltInOrSelfPlacingTemplateIsAnError()
        {
            var (_, problems) = Resolve("""{ "type": "list", "items": "home.games", "itemTemplate": "nowhere" }""");
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.itemTemplate");

            (_, problems) = Resolve("""{ "type": "list", "items": "home.games", "itemTemplate": "home-tile" }""");
            Assert.Contains(problems, p => p.IsError && p.Path == "$.variants.default.itemTemplate" && p.Message.Contains("own control"));

            var loop = ParseTemplate("loop", """{ "type": "stack", "children": [ { "type": "template", "name": "loop" } ] }""");
            (_, problems) = Resolve("""{ "type": "template", "name": "loop", "data": "home.hero" }""", loop);
            Assert.Contains(problems, p => p.IsError && p.Message.Contains("places itself"));
        }

        // ── Validation ───────────────────────────────────────────────────────

        [Fact]
        public void GenericNodesAreCheckedForWhatTheyShow()
        {
            // An image never names a file, and needs a field.
            Assert.Contains(Validate("""{ "type": "image", "source": "C:/art.png", "field": "art.cover", "feed": "home.hero" }"""),
                p => p.IsError && p.Path == "$.variants.default.source");
            Assert.Contains(Validate("""{ "type": "image", "feed": "home.hero" }"""), p => p.IsError);
            // A text shows one thing.
            Assert.Contains(Validate("""{ "type": "text", "text": "a", "feed": "home.selected" }"""), p => p.IsError);
            // A field needs an item: a template's, or one a feed of one item gives.
            Assert.Contains(Validate("""{ "type": "text", "field": "title" }"""), p => p.IsError);
            Assert.DoesNotContain(Validate("""{ "type": "text", "feed": "home.hero", "field": "title" }"""), p => p.IsError);
            // A field of the wrong kind.
            Assert.Contains(Validate("""{ "type": "image", "feed": "home.hero", "field": "title" }"""), p => p.IsError);
            // A list's items are a feed of items, and its template one drawn from JSON.
            Assert.Contains(Validate("""{ "type": "list", "items": "home.selected", "itemTemplate": "card" }""", Card), p => p.IsError);
            Assert.Contains(Validate("""{ "type": "list", "items": "home.games", "itemTemplate": "home-tile" }"""), p => p.IsError);
            Assert.DoesNotContain(Validate("""{ "type": "list", "items": "home.games", "itemTemplate": "card" }""", Card), p => p.IsError);
            // A scroll scrolls one child.
            Assert.Contains(Validate("""{ "type": "scroll", "children": [ { "type": "spacer" }, { "type": "spacer" } ] }"""), p => p.IsError);
        }

        [Fact]
        public void AWhenIsCheckedAgainstItsFeedsWords()
        {
            Assert.DoesNotContain(Validate("""{ "type": "spacer", "when": { "feed": "home.quick-resume.placement", "is": "dock" } }"""), p => p.IsError);
            Assert.Contains(Validate("""{ "type": "spacer", "when": { "feed": "home.quick-resume.placement", "is": "sideways" } }"""),
                p => p.IsError && p.Path.StartsWith("$.variants.default.when", StringComparison.Ordinal));
            // An item's field is only in a template.
            Assert.Contains(Validate("""{ "type": "spacer", "when": { "field": "badge" } }"""), p => p.IsError);
        }

        [Fact]
        public void ATemplateMayNotHoldAButtonYet()
        {
            var problems = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate("templates/t.json",
                """{ "name": "t", "root": { "type": "stack", "children": [ { "type": "button", "text": "Go" } ] } }""", problems);
            Assert.Empty(problems);
            Assert.Contains(LayoutValidator.ValidateTemplate(template!, LayoutCatalog.BuiltInTemplates, new[] { "t" }), p => p.IsError);
        }

        [Fact]
        public void PressedAndDisabledAreParsedAndValidated()
        {
            var problems = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate("templates/t.json",
                """
                { "name": "t", "root": { "type": "text", "id": "label", "text": "a" },
                  "states": { "pressed": { "set": { "label": { "opacity": 0.5 } } }, "disabled": { "set": { "label": { "color": "textDim" } } } } }
                """, problems);
            Assert.Empty(problems);
            Assert.Empty(LayoutValidator.ValidateTemplate(template!, LayoutCatalog.BuiltInTemplates, new[] { "t" }));
        }

        // ── Reachability ─────────────────────────────────────────────────────

        private const string Hero = """{ "type": "part", "name": "home.hero.buttons", "id": "hero", "down": "row" }""";

        private const string Row = """
            { "type": "carousel", "id": "row", "items": "home.games", "previous": "home.previous", "next": "home.next",
              "activate": "home.open", "x": "home.close", "y": "home.suspend", "tile": "home-tile", "up": "hero" }
            """;

        [Fact]
        public void ARegionNoNamedMoveLeadsToIsAWarning()
        {
            var problems = Validate($$"""
                { "type": "layer", "focus": { "start": "row" }, "children": [ {{Hero}}, {{Row}},
                  { "type": "button", "id": "lost", "text": "Lost" } ] }
                """);
            var warning = Assert.Single(problems);
            Assert.False(warning.IsError);
            Assert.Equal("$.variants.default.children[2]", warning.Path);
            Assert.Contains("\"lost\"", warning.Message);

            // Linked in, it is reached.
            Assert.Empty(Validate($$"""
                { "type": "layer", "focus": { "start": "row" }, "children": [ {{Hero.Replace("\"down\": \"row\"", "\"down\": \"row\", \"up\": \"found\"")}}, {{Row}},
                  { "type": "button", "id": "found", "text": "Found", "down": "hero" } ] }
                """));
        }

        [Fact]
        public void ARequiredActionOnlyOnAnUnreachableRegionNamesIt()
        {
            var problems = Validate($$"""
                { "type": "layer", "focus": { "start": "row" }, "children": [ {{Row.Replace(", \"up\": \"hero\"", "")}}, {{Hero}} ] }
                """);
            var error = Assert.Single(problems);
            Assert.True(error.IsError);
            Assert.Equal("$.variants.default", error.Path);
            Assert.Contains("home.library", error.Message);
            Assert.Contains("\"hero\"", error.Message);
        }

        // ── when ─────────────────────────────────────────────────────────────

        [Fact]
        public void AWhenComparesAValueOrAsksIfThereIsOne()
        {
            Assert.True(LayoutValues.Shows(null, false, 3));
            Assert.False(LayoutValues.Shows(null, false, 0));
            Assert.False(LayoutValues.Shows(null, false, ""));
            Assert.False(LayoutValues.Shows(null, false, null));
            Assert.False(LayoutValues.Shows(null, false, Array.Empty<Game>()));
            Assert.True(LayoutValues.Shows(null, true, Array.Empty<Game>()));
            Assert.True(LayoutValues.Shows(null, false, QuickResumePlacement.Row));

            Assert.True(LayoutValues.Shows(LayoutValue.Of("strip"), false, QuickResumePlacement.Strip));
            Assert.False(LayoutValues.Shows(LayoutValue.Of("strip"), false, QuickResumePlacement.Dock));
            Assert.True(LayoutValues.Shows(LayoutValue.Of("strip"), true, QuickResumePlacement.Dock));
            Assert.True(LayoutValues.Shows(LayoutValue.Of(2), false, 2));
            Assert.True(LayoutValues.Shows(LayoutValue.Of(true), false, true));
        }

        [Fact]
        public void ColorsAndStarsAreReadWithoutPatterns()
        {
            Assert.True(LayoutValues.TryParseColor("#102030", out uint rgb));
            Assert.Equal(0xFF102030u, rgb);
            Assert.True(LayoutValues.TryParseColor("#80aabbcc", out uint argb));
            Assert.Equal(0x80AABBCCu, argb);
            Assert.False(LayoutValues.TryParseColor("#12345", out _));
            Assert.False(LayoutValues.TryParseColor("102030", out _));
            Assert.False(LayoutValues.TryParseColor("#GG0000", out _));

            Assert.True(LayoutValues.TryParseStar("*", out double one));
            Assert.Equal(1, one);
            Assert.True(LayoutValues.TryParseStar("2.5*", out double share));
            Assert.Equal(2.5, share);
            Assert.False(LayoutValues.TryParseStar("auto", out _));
        }

        // ── Item fields ──────────────────────────────────────────────────────

        private static GameProjection Projection() => new(
            store: g => "Steam", subtitle: g => "Last played 2 days ago", lastPlayed: g => "Last played 2 days ago", playTime: g => "12 hours",
            badge: g => null);

        [Fact]
        public void AGamesFieldsAreAClosedListOfKnownKinds()
        {
            Assert.Equal(
                new[] { "art.cover", "art.icon", "art.logo", "art.square", "art.wide", "badge", "installed", "lastPlayed", "playTime", "store", "subtitle", "title" },
                GameProjection.Fields.OrderBy(f => f, StringComparer.Ordinal));

            var game = new Game
            {
                Key = "steam:1", Source = GameSource.Steam, SourceId = "1", Name = "Alpha", InstallDir = @"C:\Games\Alpha",
                LaunchTarget = @"C:\Games\Alpha\alpha.exe", LocalCover = @"C:\Art\alpha.png",
            };
            var projection = Projection();
            foreach (var field in GameProjection.Fields)
            {
                switch (LayoutCatalog.ItemFieldKinds[field])
                {
                    case ItemFieldKind.Text:
                        string text = projection.Text(game, field);
                        Assert.False(Path.IsPathRooted(text), $"{field} gives a path: {text}");
                        Assert.DoesNotContain("://", text);
                        Assert.DoesNotContain(game.Key, text);
                        Assert.DoesNotContain(game.LaunchTarget, text);
                        break;
                    case ItemFieldKind.Art:
                        Assert.NotNull(projection.Art(game, field));
                        break;
                    case ItemFieldKind.Flag:
                        Assert.True(projection.Flag(game, field));
                        break;
                }
            }
            Assert.Equal("Alpha", projection.Text(game, "title"));
            Assert.Equal("", projection.Text(game, "badge"));
            Assert.Equal(new ArtSource(ItemArt.Wide, game), projection.Art(game, "art.wide"));
            Assert.Equal(new ArtSource(ItemArt.Icon, game), projection.Art(game, "art.icon"));
            // Not a game, or not a field: nothing.
            Assert.Equal("", projection.Text("not a game", "title"));
            Assert.Equal("", projection.Text(game, "launchTarget"));
            Assert.Null(projection.Art(game, "title"));
        }

        // ── Token values ─────────────────────────────────────────────────────

        [Fact]
        public void TokenValuesKeepOnlyValidEntriesAndSayWhichApplyLive()
        {
            var problems = new List<LayoutProblem>();
            var theme = LayoutParser.ParseTheme("theme.json", """
                {
                  "colors": { "accent": "#FF3366", "accentDim": "#40FF3366", "surface": "#101010", "bogus": "#000000", "text": "red" },
                  "radii": { "radiusMedium": 10 },
                  "type": { "title": "big" }
                }
                """, problems);
            Assert.DoesNotContain(problems, p => p.IsError && p.Path == "$");
            var values = TokenValues.From(theme!.Tokens);
            Assert.Equal(0xFFFF3366u, values.Color("accent"));
            Assert.Equal(0x40FF3366u, values.Color("accentDim"));
            Assert.Null(values.Color("bogus"));
            Assert.Null(values.Color("text"));
            Assert.Equal(new[] { "radiusMedium", "surface" }, values.AppliedAtStart());
            Assert.Equal(new[] { "accent", "accentMuted", "accentDim", "focusRing" }, TokenValues.AppliedLive);
            Assert.True(TokenValues.IsAppliedLive("focusRing"));
            Assert.False(TokenValues.IsAppliedLive("surface"));
            Assert.Same(TokenValues.None, TokenValues.From(new Dictionary<string, IReadOnlyDictionary<string, LayoutValue>>()));
        }

        // ── Loading ──────────────────────────────────────────────────────────

        [Theory]
        [InlineData("scarlett.default", true)]
        [InlineData("example.midnight-2", true)]
        [InlineData("a.b.c", true)]
        [InlineData("midnight", false)]
        [InlineData("Example.Midnight", false)]
        [InlineData("example..midnight", false)]
        [InlineData(".example", false)]
        [InlineData("example.", false)]
        [InlineData("example.mid night", false)]
        [InlineData("", false)]
        public void APackageIdIsALowercaseReverseDnsName(string id, bool valid) => Assert.Equal(valid, ThemeLoader.IsPackageId(id));

        [Fact]
        public void BuildingHomeTimesEachStage()
        {
            var timings = new LayoutTimings();
            var result = HomeLayout.Build(new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()), timings);
            Assert.NotNull(result.Plan);
            Assert.True(timings.Read >= 0 && timings.Parse + timings.Validate + timings.Resolve > 0);
            Assert.Equal(0, timings.Draw);
            Assert.StartsWith("read ", timings.ToString());
        }
    }
}
