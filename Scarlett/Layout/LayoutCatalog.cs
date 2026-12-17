using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Layout
{
    /// <summary>The three kinds of node a layout is made of (docs/layout-renderer.md, "What a layout is made of").</summary>
    internal enum NodeKind { Basic, Smart, Part }

    /// <summary>What a property's value must be.</summary>
    internal enum PropertyKind
    {
        /// <summary>A feed ID of the layout's surface.</summary>
        Feed,
        /// <summary>An action ID of the layout's surface.</summary>
        Action,
        /// <summary>A template name: one of the theme's or a built-in one.</summary>
        Template,
        /// <summary>A number, or a measure token.</summary>
        Number,
        /// <summary>A grid length: <c>auto</c>, <c>*</c>, <c>2*</c>, a number, or a measure token.</summary>
        Length,
        /// <summary>A list of grid lengths.</summary>
        Lengths,
        /// <summary>A margin: one number or measure token for every side, or a list of two (sides, top and bottom) or four (left, top, right, bottom).</summary>
        Thickness,
        /// <summary>A color literal (<c>#RRGGBB</c> or <c>#AARRGGBB</c>), or a color token.</summary>
        Color,
        /// <summary>A font size in pixels, or a type token.</summary>
        TypeSize,
        /// <summary>A corner radius in pixels, or a radius token.</summary>
        Radius,
        /// <summary>A duration in milliseconds, or a duration token.</summary>
        Duration,
        /// <summary>One of a few words.</summary>
        Word,
        /// <summary>A list of words, each one of a few and none twice.</summary>
        Words,
        /// <summary>Free text, shown as written.</summary>
        Text,
        /// <summary>A field of the item a template is drawn for (<see cref="LayoutCatalog.ItemFieldKinds"/>).</summary>
        Field,
    }

    /// <summary>The kinds of design token (docs/design-tokens.md), by what a token's value is.</summary>
    internal enum TokenKind { Color, TypeSize, Radius, Duration, Measure }

    /// <summary>
    /// What a feed's value is, as far as a layout's generic nodes care: a list of items (a <c>list</c> draws it), one
    /// item or none (a <c>template</c> draws it), the place picked in a list, or any other value (a <c>text</c> shows it
    /// and a <c>when</c> compares it).
    /// </summary>
    internal enum FeedShape { Value, Items, Item, Index }

    /// <summary>What an item field gives: text a <c>text</c> shows, a yes or no a <c>when</c> tests, or art an <c>image</c> shows.</summary>
    internal enum ItemFieldKind { Text, Flag, Art }

    /// <summary>
    /// What the items of a feed are, which says the fields a template drawn for one of them can read
    /// (<see cref="LayoutCatalog.FieldsOf"/>): a game of the library (Home's row, the Library's tiles), a game a store
    /// sells (the Store's and Game Pass's), or a friend.
    /// </summary>
    internal enum ItemKind { Game, StoreGame, Friend }

    /// <summary>
    /// What an action takes as its argument (docs/surface-contracts.md's Argument column): nothing (it acts on what the
    /// model has picked), a place in a list, an item of a kind (<see cref="ActionSpec.Item"/>), or something else (text, a
    /// sort, an ID).
    /// </summary>
    internal enum ActionArgument { None, Place, Item, Other }

    /// <summary>A property a node type knows, with the kind of value it takes and, for a word, the words.</summary>
    internal sealed record PropertySpec(string Name, PropertyKind Kind, IReadOnlyList<string>? Words = null);

    /// <summary>
    /// A node type: its kind, whether it can hold children, whether it takes the cursor (is a focus region) and the
    /// properties it knows besides the ones every node has.
    /// </summary>
    internal sealed record NodeTypeSpec(string Type, NodeKind Kind, bool HoldsChildren, bool TakesCursor, IReadOnlyDictionary<string, PropertySpec> Properties)
    {
        /// <summary>
        /// Where a node type can be used for now, when not everywhere: surface → the only value each of its properties
        /// may have there (null: any value). A property the surface's entry doesn't list isn't available there yet. Null
        /// means the type is available on every surface with any of its properties' values.
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? Availability { get; init; }
    }

    /// <summary>
    /// A surface's action. <see cref="Required"/> actions must be on a region the cursor can reach; one with
    /// <see cref="RequiredWith"/> only while any of those parts is in the layout (the contract's "with the strip or
    /// panel").
    /// </summary>
    internal sealed record ActionSpec(string Id, bool Required = false, IReadOnlyList<string>? RequiredWith = null)
    {
        /// <summary>What the action takes: a list or a carousel runs it with nothing, or with its picked item when it takes one of the list's kind.</summary>
        public ActionArgument Takes { get; init; }

        /// <summary>The kind of item it takes, when <see cref="Takes"/> is <see cref="ActionArgument.Item"/>.</summary>
        public ItemKind? Item { get; init; }
    }

    /// <summary>
    /// A part of a surface that Scarlett builds itself: whether it takes the cursor, the surface's actions it carries
    /// itself (its own buttons run them) and the parameters a layout can set on it.
    /// </summary>
    internal sealed record PartSpec(string Name, bool TakesCursor, IReadOnlyList<string> Carries, IReadOnlyDictionary<string, PropertySpec> Parameters)
    {
        /// <summary>
        /// Named in the design, but not placed by a layout yet: it comes with a step of its own and stays where Scarlett
        /// puts it until then. A layout that places it is told so, and nothing demands it.
        /// </summary>
        public bool Later { get; init; }
    }

    /// <summary>What a layout for one surface may refer to: its feeds, its actions and its parts.</summary>
    internal sealed record SurfaceSpec(string Id, IReadOnlyList<string> Feeds, IReadOnlyList<ActionSpec> Actions, IReadOnlyDictionary<string, PartSpec> Parts)
    {
        private readonly HashSet<string> _feeds = new(Feeds, StringComparer.Ordinal);
        private readonly HashSet<string> _actions = ActionIds(Actions);

        public bool HasFeed(string id) => _feeds.Contains(id);

        public bool HasAction(string id) => _actions.Contains(id);

        /// <summary>The action with this ID, or null.</summary>
        public ActionSpec? Action(string id)
        {
            foreach (var action in Actions)
                if (action.Id == id) return action;
            return null;
        }

        private static HashSet<string> ActionIds(IReadOnlyList<ActionSpec> actions)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var action in actions) ids.Add(action.Id);
            return ids;
        }
    }

    /// <summary>
    /// Everything a theme's layouts and templates may refer to: the node types and their properties, each surface's
    /// feeds, actions and parts, the token names by kind, the built-in templates, the item fields and the visual states.
    /// The feeds and actions are docs/surface-contracts.md's; the tests hold them to the view models. Names only:
    /// applying token values comes with the renderer.
    /// </summary>
    internal static class LayoutCatalog
    {
        // ── Node types ───────────────────────────────────────────────────────

        private static readonly string[] Orientations = { "vertical", "horizontal" };

        /// <summary>How the cursor travels inside a <c>list</c>: one ring that slides between its items, or each item lighting up.</summary>
        public const string Glide = "glide", Snap = "snap";

        /// <summary>Where a tabStrip's dot under the current tab sits: under the icons (the default) or over them.</summary>
        public const string DotBelow = "below", DotAbove = "above";

        /// <summary>
        /// How a tabStrip draws the tabs: LB, the icons and RB in a row (the default), or every tab but the open one
        /// folded into a tall blade at the screen's edge, those before it at the left and those after it at the right.
        /// </summary>
        public const string TabIcons = "icons", TabBlades = "blades";

        /// <summary>
        /// The tokens a <c>text</c> node (and a <c>button</c>'s own text) is drawn with when it gives no <c>size</c> or
        /// <c>color</c>: the theme's body size and primary text color, so a theme's text follows the theme.
        /// </summary>
        public const string TextSize = "body", TextColor = "text";

        /// <summary>
        /// A <c>text</c> node's <c>overflow</c>: what it does with words that don't fit while its row has the cursor (one
        /// line with "…", wrapped, or scrolled sideways), as Controls/FitText.cs's TextOverflow.
        /// </summary>
        public const string TextTrim = "trim", TextWrap = "wrap", TextScroll = "scroll";

        /// <summary>
        /// The words a list's <c>cursor</c> and theme.json's <c>listCursor</c> take. <see cref="Glide"/> is the default: a
        /// list that says neither, in a theme that says neither, glides.
        /// </summary>
        public static readonly IReadOnlyList<string> ListCursors = new[] { Glide, Snap };

        /// <summary>
        /// The alignments a node can take in its parent with <c>align</c>, which sets both axes: a corner or an edge's
        /// middle (<c>top</c> is centred horizontally, <c>left</c> vertically), <c>center</c>, or <c>stretch</c> on both.
        /// </summary>
        public static readonly IReadOnlyList<string> Alignments =
            new[] { "topLeft", "top", "topRight", "left", "center", "right", "bottomLeft", "bottom", "bottomRight", "stretch" };

        /// <summary>The alignments <c>alignX</c> takes, for the horizontal axis only.</summary>
        public static readonly IReadOnlyList<string> HorizontalAlignments = new[] { "left", "center", "right", "stretch" };

        /// <summary>The alignments <c>alignY</c> takes, for the vertical axis only.</summary>
        public static readonly IReadOnlyList<string> VerticalAlignments = new[] { "top", "center", "bottom", "stretch" };

        /// <summary>
        /// The fields of each kind of item a template is drawn for, in the order the docs list them, with what each gives
        /// (docs/layout-renderer.md, "Item fields"). A game: its name, its state line, its art by shape (an app's own icon
        /// too), its Quick Resume badge, whether it is installed, the store it comes from, its time played and when it was
        /// played last. A store's game: its name, its price, the badge its shelf tile shows (the price or where the player
        /// stands with it), whether it is installed, its cover and wide art. A friend: their name, the line under it,
        /// the game they play or played last, the service, whether they are online, and their picture. No field gives a
        /// path, a launch target or an account ID.
        /// </summary>
        private static readonly (ItemKind Kind, (string Name, ItemFieldKind Gives)[] Fields)[] KindFields =
        {
            (ItemKind.Game, new[]
            {
                ("title", ItemFieldKind.Text), ("subtitle", ItemFieldKind.Text), ("art.cover", ItemFieldKind.Art), ("art.wide", ItemFieldKind.Art),
                ("art.square", ItemFieldKind.Art), ("art.logo", ItemFieldKind.Art), ("art.icon", ItemFieldKind.Art), ("badge", ItemFieldKind.Text),
                ("installed", ItemFieldKind.Flag), ("store", ItemFieldKind.Text), ("playTime", ItemFieldKind.Text), ("lastPlayed", ItemFieldKind.Text),
            }),
            (ItemKind.StoreGame, new[]
            {
                ("title", ItemFieldKind.Text), ("price", ItemFieldKind.Text), ("badge", ItemFieldKind.Text), ("installed", ItemFieldKind.Flag),
                ("art.cover", ItemFieldKind.Art), ("art.wide", ItemFieldKind.Art),
            }),
            (ItemKind.Friend, new[]
            {
                ("name", ItemFieldKind.Text), ("status", ItemFieldKind.Text), ("game", ItemFieldKind.Text), ("service", ItemFieldKind.Text),
                ("online", ItemFieldKind.Flag), ("art.avatar", ItemFieldKind.Art),
            }),
        };

        /// <summary>
        /// Every item field of every kind, with what it gives. A name gives the same kind of value in every kind that has
        /// it (<c>title</c> is text, <c>installed</c> a yes or no), so a template's fields can be checked before it is
        /// known which feed it is drawn for.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, ItemFieldKind> ItemFieldKinds = AllFields();

        /// <summary>The fields' names of each kind of item, in the order the docs list them.</summary>
        public static readonly IReadOnlyDictionary<ItemKind, IReadOnlyList<string>> ItemKindFields = FieldsByKind();

        /// <summary>The fields an item of this kind has, in order.</summary>
        public static IReadOnlyList<string> FieldsOf(ItemKind kind) => ItemKindFields[kind];

        /// <summary>Whether an item of this kind has the field.</summary>
        public static bool HasField(ItemKind kind, string field)
        {
            foreach (var name in ItemKindFields[kind])
                if (name == field) return true;
            return false;
        }

        /// <summary>How the docs and the validator's messages name the items of a kind.</summary>
        public static string Describe(ItemKind kind) => kind switch
        {
            ItemKind.Game => "games",
            ItemKind.StoreGame => "store games",
            _ => "friends",
        };

        private static Dictionary<string, ItemFieldKind> AllFields()
        {
            var fields = new Dictionary<string, ItemFieldKind>(StringComparer.Ordinal);
            foreach (var (_, kindFields) in KindFields)
                foreach (var (name, gives) in kindFields) fields.TryAdd(name, gives);
            return fields;
        }

        private static Dictionary<ItemKind, IReadOnlyList<string>> FieldsByKind()
        {
            var byKind = new Dictionary<ItemKind, IReadOnlyList<string>>();
            foreach (var (kind, kindFields) in KindFields)
            {
                var names = new string[kindFields.Length];
                for (int i = 0; i < names.Length; i++) names[i] = kindFields[i].Name;
                byKind[kind] = names;
            }
            return byKind;
        }

        /// <summary>
        /// The shape of each feed a generic node can draw from; a feed not listed is a <see cref="FeedShape.Value"/>.
        /// Every feed of items, or of one item, says what its items are in <see cref="FeedItems"/>.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, FeedShape> FeedShapes = new Dictionary<string, FeedShape>(StringComparer.Ordinal)
        {
            ["home.games"] = FeedShape.Items,
            ["home.selected"] = FeedShape.Index,
            ["home.hero"] = FeedShape.Item,
            ["home.quick-resume"] = FeedShape.Items,
            ["home.quick-resume.selected"] = FeedShape.Index,
            ["library.tiles"] = FeedShape.Items,
            ["store.front"] = FeedShape.Items,
            ["store.games"] = FeedShape.Items,
            ["gamepass.front"] = FeedShape.Items,
            ["gamepass.games"] = FeedShape.Items,
            ["gamepass.search.results"] = FeedShape.Items,
            ["friends.people"] = FeedShape.Items,
            ["friends.playing"] = FeedShape.Items,
            ["friends.online"] = FeedShape.Items,
            ["friends.offline"] = FeedShape.Items,
            ["friends.selected"] = FeedShape.Item,
            ["friends.selected.place"] = FeedShape.Index,
        };

        /// <summary>
        /// What the items of each feed of items (or of one item) are. The Library's tiles are games (its extra tiles,
        /// Recent unlocks and the Add tiles, have a title and nothing else); the Store's and Game Pass's featured block,
        /// the games their rows show and Game Pass's search results are store games; the friends are friends.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, ItemKind> FeedItems = new Dictionary<string, ItemKind>(StringComparer.Ordinal)
        {
            ["home.games"] = ItemKind.Game,
            ["home.hero"] = ItemKind.Game,
            ["home.quick-resume"] = ItemKind.Game,
            ["library.tiles"] = ItemKind.Game,
            ["store.front"] = ItemKind.StoreGame,
            ["store.games"] = ItemKind.StoreGame,
            ["gamepass.front"] = ItemKind.StoreGame,
            ["gamepass.games"] = ItemKind.StoreGame,
            ["gamepass.search.results"] = ItemKind.StoreGame,
            ["friends.people"] = ItemKind.Friend,
            ["friends.playing"] = ItemKind.Friend,
            ["friends.online"] = ItemKind.Friend,
            ["friends.offline"] = ItemKind.Friend,
            ["friends.selected"] = ItemKind.Friend,
        };

        /// <summary>What a feed's items are, or null for a feed that isn't of items.</summary>
        public static ItemKind? ItemsOf(string feed) => FeedItems.TryGetValue(feed, out var kind) ? kind : null;

        /// <summary>
        /// Of a list's or a carousel's buttons (button → action), those whose action takes the item it acts on, of the
        /// kind the list's <paramref name="items"/> feed gives: they are run with the list's pick.
        /// </summary>
        public static IReadOnlySet<string> ItemTakers(string surface, string items, IReadOnlyDictionary<string, string> buttons)
        {
            var takers = new HashSet<string>(StringComparer.Ordinal);
            if (ItemsOf(items) is not ItemKind kind || !Surfaces.TryGetValue(surface, out var spec)) return takers;
            foreach (var (button, action) in buttons)
                if (spec.Action(action) is { Takes: ActionArgument.Item } taken && taken.Item == kind) takers.Add(button);
            return takers;
        }

        /// <summary>The words a feed whose value is one of a few can have, as a <c>when</c>'s <c>is</c> names them.</summary>
        public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> FeedWords = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["home.quick-resume.placement"] = new[] { "row", "strip", "dock" },
        };

        /// <summary>The shape of a feed's value.</summary>
        public static FeedShape ShapeOf(string feed) => FeedShapes.TryGetValue(feed, out var shape) ? shape : FeedShape.Value;

        /// <summary>The feed of Home's own row: a carousel on it on Home is that row, drawn by Home's own code.</summary>
        public const string HomeRowFeed = "home.games";

        /// <summary>
        /// Whether a carousel is Home's own row, which Home supplies and draws with its own code (the built-in tile, its
        /// motion, its ring): on Home, with <c>items</c> <c>home.games</c> or none (the last resort writes none). Any
        /// other carousel is drawn by the renderer from a template, on any feed of items.
        /// </summary>
        public static bool IsHomeRow(string surface, string? items) => surface == "home" && (items == null || items == HomeRowFeed);

        /// <summary>The Home row's tile alignment; bottom keeps the row's existing baseline.</summary>
        public const string TileAlignBottom = "bottom", TileAlignTop = "top";

        /// <summary>
        /// Whether a node is a region the renderer draws itself and whose bound actions only run when something presses
        /// them through the layout: a <c>button</c>, a <c>list</c>, or a <c>carousel</c> drawn from its tile (not Home's
        /// row). A part or a control a screen supplies runs its own actions.
        /// </summary>
        public static bool IsGeneric(string type, string surface, string? items) =>
            type is "button" or "list" || (type == "carousel" && !IsHomeRow(surface, items));

        /// <summary>
        /// The surfaces whose generic regions (<see cref="IsGeneric"/>) have their bound actions run: those whose cursor
        /// is the launcher's and whose drawn layout the shell is handed (the shell runs A, X, Y and ≡ there, the screen
        /// the steps along a list or carousel): Home and the four tabs, each when it is drawn from a theme's layout
        /// (<c>ILayoutSurface</c>). The screens with input of their own (the game page, Settings, the in-game menu, the
        /// panels) would each need their input code to ask their drawn layout the same way. On any other surface a generic
        /// region's bound actions run nowhere, so the reachability walk doesn't count them.
        /// </summary>
        public static readonly IReadOnlySet<string> RunsGenericActions = new HashSet<string>(StringComparer.Ordinal)
        {
            "home", "library", "store", "game-pass", "friends",
        };

        /// <summary>Whether a region of this type on this surface really runs the actions it binds.</summary>
        public static bool RunsBoundActions(string type, string surface, string? items) =>
            !IsGeneric(type, surface, items) || RunsGenericActions.Contains(surface);

        private static PropertySpec P(string name, PropertyKind kind) => new(name, kind);

        private static PropertySpec W(string name, params string[] words) => new(name, PropertyKind.Word, words);

        private static PropertySpec Ws(string name, params string[] words) => new(name, PropertyKind.Words, words);

        /// <summary>The built-in tabs' IDs, which a tabStrip's <c>order</c> may name (Surfaces/ShellTabs.cs).</summary>
        public static readonly string[] TabIds = { "home", "library", "game-pass", "store", "friends" };

        /// <summary>The buttons a focusable node can bind: A, and optionally X, Y and ≡.</summary>
        private static readonly PropertySpec[] Buttons =
            { P("activate", PropertyKind.Action), P("x", PropertyKind.Action), P("y", PropertyKind.Action), P("menu", PropertyKind.Action) };

        /// <summary>The moves a smart primitive runs itself inside its region.</summary>
        private static readonly PropertySpec[] Steps = { P("previous", PropertyKind.Action), P("next", PropertyKind.Action) };

        private static NodeTypeSpec Node(string type, NodeKind kind, bool children, bool cursor, params IEnumerable<PropertySpec>[] groups) =>
            new(type, kind, children, cursor, groups.SelectMany(g => g).ToDictionary(p => p.Name, StringComparer.Ordinal));

        private static PropertySpec[] Props(params PropertySpec[] specs) => specs;

        /// <summary>A container's room inside its own edges, as a margin is written: one number, two or four.</summary>
        private static readonly PropertySpec Padding = P("padding", PropertyKind.Thickness);

        /// <summary>
        /// For a smart primitive that is for now only the shell's own element, placed where the layout puts it with none
        /// of its properties available (or only the ones listed, with any value).
        /// </summary>
        private static Dictionary<string, IReadOnlyDictionary<string, string?>> ShellOnly(params string[] anyValue)
        {
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var name in anyValue) values[name] = null;
            return new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.Ordinal) { ["shell"] = values };
        }

        /// <summary>
        /// For a smart primitive that is for now only the Library's own control, drawn by the Library's code: the
        /// properties it takes there, each with the only value it can have.
        /// </summary>
        private static Dictionary<string, IReadOnlyDictionary<string, string?>> LibraryOnly(params (string Property, string Only)[] values) =>
            OwnControl(("library", values));

        /// <summary>
        /// For a smart primitive that is for now only some screens' own controls, each drawn by its screen's own code: by
        /// surface, the properties it takes there, each with the only value it can have.
        /// </summary>
        private static Dictionary<string, IReadOnlyDictionary<string, string?>> OwnControl(params (string Surface, (string Property, string Only)[] Values)[] surfaces)
        {
            var availability = new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.Ordinal);
            foreach (var (surface, values) in surfaces)
            {
                var only = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var (property, value) in values) only[property] = value;
                availability[surface] = only;
            }
            return availability;
        }

        /// <summary>
        /// <paramref name="availability"/>, and on each of <paramref name="surfaces"/> the same element only placed, with
        /// none of its properties: the game page's and the media viewer's own hint bars are "hints" too.
        /// </summary>
        private static Dictionary<string, IReadOnlyDictionary<string, string?>> AlsoPlacedOn(
            Dictionary<string, IReadOnlyDictionary<string, string?>> availability, params string[] surfaces)
        {
            foreach (var surface in surfaces) availability[surface] = new Dictionary<string, string?>(StringComparer.Ordinal);
            return availability;
        }

        /// <summary>Every node type by its name.</summary>
        public static readonly IReadOnlyDictionary<string, NodeTypeSpec> NodeTypes = new[]
        {
            // Basic primitives.
            Node("grid", NodeKind.Basic, true, false,
                Props(P("rows", PropertyKind.Lengths), P("columns", PropertyKind.Lengths), P("rowSpacing", PropertyKind.Number), P("columnSpacing", PropertyKind.Number),
                    Padding)),
            Node("stack", NodeKind.Basic, true, false, Props(W("orientation", Orientations), P("spacing", PropertyKind.Number), Padding)),
            Node("layer", NodeKind.Basic, true, false, Props(Padding)),
            // Scrolls its one child in one direction.
            Node("scroll", NodeKind.Basic, true, false, Props(W("orientation", Orientations))),
            // Shows a literal ("text"), a feed's value ("feed"), or a text field of an item ("field": the template's item,
            // or the one a "feed" of one item gives). "overflow" makes it the rows' own words part (Controls/FitText.cs): one
            // line with "…" until its button or item has the cursor, then wrapped or scrolled whole; "focusOnly" "false"
            // keeps the overflow on all the time. A theme has no true or false value yet, so it is written as a word.
            Node("text", NodeKind.Basic, false, false,
                Props(P("text", PropertyKind.Text), P("feed", PropertyKind.Feed), P("field", PropertyKind.Field), P("size", PropertyKind.TypeSize),
                    W("weight", "regular", "medium", "semiBold", "bold", "display"), P("color", PropertyKind.Color), P("opacity", PropertyKind.Number),
                    W("textAlign", "left", "center", "right"), W("wrap", "none", "wrap"), P("maxLines", PropertyKind.Number),
                    W("overflow", TextTrim, TextWrap, TextScroll), W("focusOnly", "true", "false"))),
            // Shows an art field of an item, on "placeholder" until it is in. "source" is listed only so a layout that
            // names a file is told it can't: a layout never gives a path.
            Node("image", NodeKind.Basic, false, false,
                Props(P("source", PropertyKind.Text), P("feed", PropertyKind.Feed), P("field", PropertyKind.Field),
                    W("stretch", "none", "fill", "uniform", "uniformToFill"), P("radius", PropertyKind.Radius), P("opacity", PropertyKind.Number),
                    P("placeholder", PropertyKind.Color))),
            Node("shape", NodeKind.Basic, false, false,
                Props(P("fill", PropertyKind.Color), P("stroke", PropertyKind.Color), P("strokeWidth", PropertyKind.Number),
                    P("radius", PropertyKind.Radius), P("opacity", PropertyKind.Number))),
            Node("spacer", NodeKind.Basic, false, false),
            // A region the cursor can be on, drawn as its children (and "text") with the highlight's ring around it while
            // it has the cursor; "radius" is the ring's corners.
            Node("button", NodeKind.Basic, true, true, Buttons, Props(P("text", PropertyKind.Text), P("radius", PropertyKind.Radius))),
            // Places a component template for one item: the value of "data", a feed of one item (or, inside a template,
            // the template's own item when "data" is left out). The template is its "name".
            Node("template", NodeKind.Basic, false, false, Props(P("data", PropertyKind.Feed))),

            // Smart primitives: each wraps a control Scarlett already has, with its motion and controller input.
            // A row of tiles that scrolls across. On Home, on "home.games", it is Home's own row (IsHomeRow), drawn by Home's
            // own code with Home's own actions and the built-in tile: the values in Availability. Anywhere else it is drawn
            // by the renderer on any feed of items (FeedItems), a "tile" from JSON each (its root gives its "width"),
            // "spacing" apart, with only the tiles in view built and the Home row's scrolling ease. "focusScale" and
            // "tileAlign" is available only on Home's own row.
            Node("carousel", NodeKind.Smart, false, true,
                Props(P("items", PropertyKind.Feed), P("selected", PropertyKind.Feed), P("tile", PropertyKind.Template), P("focusScale", PropertyKind.Number),
                    P("spacing", PropertyKind.Number), W("tileAlign", TileAlignBottom, TileAlignTop)),
                Steps, Buttons) with
            {
                Availability = new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.Ordinal)
                {
                    ["home"] = new Dictionary<string, string?>(StringComparer.Ordinal)
                    {
                        ["items"] = "home.games", ["selected"] = "home.selected", ["previous"] = "home.previous", ["next"] = "home.next",
                        ["activate"] = "home.open", ["x"] = "home.close", ["y"] = "home.suspend", ["tile"] = "home-tile", ["tileAlign"] = null,
                    },
                },
            },
            // For now the cover grid, the rail and the search bar are only the Library's own controls (its CoverGrid, its rail
            // of sections and its CatalogSearchBar), drawn by its own code with its own feeds and actions, and the search bar
            // also the Store's and Game Pass's: binding them to any feed comes later.
            Node("coverGrid", NodeKind.Smart, false, true,
                Props(P("items", PropertyKind.Feed), P("selected", PropertyKind.Feed), P("tile", PropertyKind.Template)), Buttons)
                with { Availability = LibraryOnly(("items", "library.tiles"), ("activate", "library.open"), ("x", "library.sort.set")) },
            // For now the shelves are only the Store's and Game Pass's own ShelfViews, each drawn by its own code with its own
            // feed and actions.
            Node("shelves", NodeKind.Smart, false, true, Props(P("items", PropertyKind.Feed), P("tile", PropertyKind.Template)), Buttons)
                with
                {
                    Availability = OwnControl(("store", new[] { ("items", "store.sections"), ("activate", "store.open") }),
                        ("game-pass", new[] { ("items", "gamepass.shelves"), ("activate", "gamepass.open"), ("x", "gamepass.all") })),
                },
            // A list of items drawn with a template each, and an optional "trailing" node after them that is picked when
            // "selected" equals the number of items (Home's Full library place). "cursor" says how the cursor travels
            // along it (ListCursors), and when it is left out the theme's "listCursor" does.
            Node("list", NodeKind.Smart, false, true,
                Props(P("items", PropertyKind.Feed), P("selected", PropertyKind.Feed), P("itemTemplate", PropertyKind.Template), W("orientation", Orientations),
                    P("spacing", PropertyKind.Number), W("cursor", Glide, Snap)),
                Steps, Buttons),
            // For now the pad list is only a side panel's own list (PadList), drawn by the panel's code and placed like a
            // part: none of its properties is available yet.
            Node("padList", NodeKind.Smart, false, true,
                Props(P("items", PropertyKind.Feed), P("selected", PropertyKind.Feed), P("itemTemplate", PropertyKind.Template)), Steps, Buttons)
                with
                {
                    Availability = new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.Ordinal)
                    {
                        ["panel"] = new Dictionary<string, string?>(StringComparer.Ordinal),
                    },
                },
            Node("rail", NodeKind.Smart, false, true,
                Props(P("items", PropertyKind.Feed), P("selected", PropertyKind.Feed), P("activate", PropertyKind.Action)), Steps)
                with
                {
                    Availability = LibraryOnly(("items", "library.sections"), ("selected", "library.section"),
                        ("previous", "library.section.previous"), ("next", "library.section.next")),
                },
            Node("searchBar", NodeKind.Smart, false, true, Props(P("search", PropertyKind.Action), P("typed", PropertyKind.Action), P("placeholder", PropertyKind.Text)))
                with
                {
                    // The Store's is its own box in a frame: typing searches once it pauses, Enter searches at once.
                    Availability = OwnControl(("library", new[] { ("typed", "library.search") }),
                        ("store", new[] { ("search", "store.search"), ("typed", "store.search.typed") }),
                        ("game-pass", new[] { ("typed", "gamepass.search") })),
                },
            // The tabs: LB / RB switch them wherever the cursor is, so the strip isn't a region of its own. For now the
            // tab strip, the clock, the status area and the hints are only the shell's own elements (LB, the tabs' icons
            // with their dot and RB; the clock; the battery; the footer's hints), drawn by the shell's code and placed by
            // its layout like a part: binding them to a feed or styling them comes later. The hints take a padding, the
            // room they keep inside their own edges; the tab strip's "dot" puts the current tab's dot under the icons
            // (below, the default) or over them (above), for a tab bar at the bottom of the screen. Its "style" draws the
            // tabs as icons in a row (the default) or as blades along the screen's edges, with no dot. Its "order" lists the
            // built-in tabs in the order the frame shows them and LB / RB step through them; tabs it leaves out follow in
            // their own order. Home stays the tab Scarlett opens on wherever it is.
            Node("tabStrip", NodeKind.Smart, false, false, Props(P("items", PropertyKind.Feed), W("dot", DotBelow, DotAbove), W("style", TabIcons, TabBlades),
                    Ws("order", TabIds)))
                with { Availability = ShellOnly("dot", "style", "order") },
            // The open tab's panel: holds children as a layer does and doesn't take the cursor. Beside a blades tab strip it
            // is as wide as the frame less one blade per other tab, and moves sideways with the blades when the tab
            // changes; otherwise it fills its place like a layer. The shell's only.
            Node("tabPanel", NodeKind.Smart, true, false, Props(Padding)) with { Availability = ShellOnly("padding") },
            Node("clock", NodeKind.Smart, false, false, Props(P("size", PropertyKind.TypeSize), P("color", PropertyKind.Color))) with { Availability = ShellOnly() },
            Node("statusArea", NodeKind.Smart, false, false, Props(P("size", PropertyKind.TypeSize), P("color", PropertyKind.Color))) with { Availability = ShellOnly() },
            Node("hints", NodeKind.Smart, false, false, Props(P("size", PropertyKind.TypeSize), P("color", PropertyKind.Color), Padding))
                with { Availability = AlsoPlacedOn(ShellOnly("padding"), "game-page", "media-viewer") },

            // A part of a surface, by its "name"; its parameters are the part's own (PartSpec.Parameters).
            Node("part", NodeKind.Part, false, false),
        }.ToDictionary(n => n.Type, StringComparer.Ordinal);

        // ── Surfaces ─────────────────────────────────────────────────────────

        private static ActionSpec Required(string id) => new(id, true);

        private static ActionSpec Optional(string id) => new(id);

        /// <summary>An action that takes a place in a list (a pointer's or a touch's pick).</summary>
        private static ActionSpec Place(string id) => new(id) { Takes = ActionArgument.Place };

        /// <summary>An action that takes something other than a place or an item: text, a sort, a store, an ID.</summary>
        private static ActionSpec Other(string id) => new(id) { Takes = ActionArgument.Other };

        /// <summary>An action that takes the item it acts on, of this kind: a list or a carousel of such items runs it on its pick.</summary>
        private static ActionSpec On(ItemKind kind, ActionSpec action) => action with { Takes = ActionArgument.Item, Item = kind };

        private static PartSpec Part(string name, bool cursor = false, params string[] carries) =>
            new(name, cursor, carries, new Dictionary<string, PropertySpec>(StringComparer.Ordinal));

        private static PartSpec Later(string name) => Part(name) with { Later = true };

        private static SurfaceSpec Surface(string id, string[] feeds, ActionSpec[] actions, params PartSpec[] parts) =>
            new(id, feeds, actions, parts.ToDictionary(p => p.Name, StringComparer.Ordinal));

        /// <summary>Quick Resume's two parts: the strip above the row and the panel beside the hero. Each shows itself only when the player's setting picks it.</summary>
        public const string QuickResumeStrip = "home.quickResume.strip", QuickResumeDock = "home.quickResume.dock";

        private static readonly string[] QuickResumeParts = { QuickResumeStrip, QuickResumeDock };

        private static readonly string[] QuickResumeActions =
        {
            "home.quick-resume.previous", "home.quick-resume.next", "home.quick-resume.select", "home.quick-resume.open", "home.quick-resume.close",
            "home.quick-resume.suspend",
        };

        private static readonly string[] GamePageFeeds =
        {
            "gamepage.title", "gamepage.copies", "gamepage.copy", "gamepage.main-button", "gamepage.actions", "gamepage.zone",
            "gamepage.action", "gamepage.performance", "gamepage.performance.selected", "gamepage.media", "gamepage.media.selected",
        };

        // The game page's actions and, in the media viewer, which of them are Required there.
        private static ActionSpec[] GamePageActions(bool viewer) => new[]
        {
            new ActionSpec("gamepage.primary", !viewer),
            new ActionSpec("gamepage.options", !viewer),
            // "Yes, with more than one copy" and "Yes, while it downloads" depend on the game, not on the layout.
            new ActionSpec("gamepage.store", !viewer),
            new ActionSpec("gamepage.download.pause", !viewer),
            new ActionSpec("gamepage.download.cancel", !viewer),
            new ActionSpec("gamepage.activate", !viewer),
            new ActionSpec("gamepage.previous", !viewer),
            new ActionSpec("gamepage.next", !viewer),
            new ActionSpec("gamepage.up", !viewer),
            new ActionSpec("gamepage.down", !viewer),
            Place("gamepage.copy.select"),
            Place("gamepage.media.select"),
            // "Yes, with media": the media viewer steps through it, and the page does whenever the game has any.
            Required("gamepage.media.previous"),
            Required("gamepage.media.next"),
        };

        /// <summary>
        /// Every surface by its ID. The parts are filled for Home, the shell and the Library (docs/layout-renderer.md, "Parts per
        /// screen"); the other surfaces' parts are added as each surface is converted to its layout, so a layout for
        /// one of them can use smart and basic primitives only until then.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, SurfaceSpec> Surfaces = new[]
        {
            // The frame around every tab. It has no view model yet, so no feeds or actions; its header buttons are its
            // regions, and so is the content, where the showing tab's own regions are (a move into it lands in the tab,
            // and a move a tab doesn't name goes on from it). The backdrop holds the plain backdrop, the ambient wash and
            // Home's hero art, which sits behind every tab; the content holds the tabs' views. The tab strip, the battery, the clock and the hints are the smart
            // primitives "tabStrip", "statusArea", "clock" and "hints", which are the shell's own for now. The overlays
            // and the toast stay where Scarlett puts them until their own steps.
            Surface("shell", Array.Empty<string>(), Array.Empty<ActionSpec>(),
                Part("shell.backdrop"), Part("shell.content", cursor: true), Part("shell.profile"), Part("shell.downloads", cursor: true),
                Part("shell.settings", cursor: true), Part("shell.power", cursor: true), Later("shell.overlays"), Later("shell.toast")),

            Surface("home",
                new[]
                {
                    "home.games", "home.selected", "home.on-game", "home.hero", "home.quick-resume.in-row", "home.quick-resume.placement",
                    "home.quick-resume", "home.quick-resume.selected",
                },
                new[]
                {
                    Required("home.previous"), Required("home.next"), Place("home.select"), Required("home.open"), Required("home.close"),
                    Optional("home.suspend"), Required("home.library"),
                    // Required with the strip or the panel: while either Quick Resume part is in the layout.
                    new ActionSpec("home.quick-resume.previous", true, QuickResumeParts),
                    new ActionSpec("home.quick-resume.next", true, QuickResumeParts),
                    Place("home.quick-resume.select"),
                    new ActionSpec("home.quick-resume.open", true, QuickResumeParts),
                    new ActionSpec("home.quick-resume.close", true, QuickResumeParts),
                    Optional("home.quick-resume.suspend"),
                },
                Part(QuickResumeDock, true, QuickResumeActions),
                Part("home.hero.source"), Part("home.hero.title"), Part("home.hero.meta"), Part("home.hero.friends"),
                // Play (or Resume) and Options: A plays or opens the Library from the Full library tile, X closes the game and
                // Y suspends it while it runs.
                Part("home.hero.buttons", true, "home.open", "home.close", "home.suspend", "home.library"),
                Part("home.hero.stats"),
                Part(QuickResumeStrip, true, QuickResumeActions),
                Part("home.jumpLabel"), Part("home.empty")),

            // The Library's rail, search bar and grid are the smart primitives "rail", "searchBar" and "coverGrid", its own
            // controls for now. Its parts: the count above the grid, X Sort and filter beside the search bar, and Downloads'
            // list, which shows in the grid's place while Downloads is picked (the cursor is then on the grid's region).
            Surface("library",
                new[] { "library.sections", "library.section", "library.counts", "library.tiles", "library.sort", "library.store", "library.stores" },
                new[]
                {
                    Required("library.section.previous"), Required("library.section.next"), Place("library.section.select"),
                    // A tile of library.tiles: a list or carousel of them opens its pick.
                    On(ItemKind.Game, Required("library.open")), Required("library.sort.set") with { Takes = ActionArgument.Other },
                    Other("library.store.set"), Other("library.search"),
                },
                Part("library.count"), Part("library.sort"), Part("library.downloads")),

            // Game Pass's search bar and shelves are the smart primitives "searchBar" and "shelves", its own controls for now.
            // Its parts: the title, the count beside it, the All games button, the search results' grid, which shows in the
            // shelves' place while something is searched (the cursor is then on the shelves' region), and the loading
            // spinner over the whole tab.
            Surface("game-pass",
                new[] { "gamepass.loading", "gamepass.front", "gamepass.shelves", "gamepass.games", "gamepass.search.results" },
                new[] { On(ItemKind.StoreGame, Required("gamepass.open")), Required("gamepass.all"), Other("gamepass.search") },
                Part("gamepass.title"), Part("gamepass.count"), Part("gamepass.allGames"), Part("gamepass.results"), Part("gamepass.loading")),

            // The Store's search bar and shelves are the smart primitives "searchBar" and "shelves", its own controls for now.
            // Its parts: the title and the status line beside it (what the search is doing, or what the Store is).
            Surface("store",
                new[] { "store.loading", "store.front", "store.sections", "store.games", "store.search.status" },
                new[] { On(ItemKind.StoreGame, Required("store.open")), Other("store.search"), Other("store.search.typed") },
                Part("store.title"), Part("store.status")),

            Surface("friends",
                new[]
                {
                    "friends.people", "friends.playing", "friends.online", "friends.offline", "friends.filters", "friends.filter", "friends.selected",
                    "friends.selected.place",
                },
                new[]
                {
                    Required("friends.select.previous"), Required("friends.select.next"), Place("friends.select"), Required("friends.play"),
                    Optional("friends.profile"), Optional("friends.filter.previous"), Optional("friends.filter.next"), Other("friends.filter.set"),
                },
                // The service chips above the list, the list (its own sections, rows and scrolling), and the panel beside it
                // with the friend's game and who they are, or the message while nobody is picked. The list is where the
                // cursor is: Up and Down step the friends, A opens the game, Y the profile, LT and RT the filter.
                Part("friends.filters"),
                Part("friends.list", true, "friends.select.previous", "friends.select.next", "friends.select", "friends.play", "friends.profile",
                    "friends.filter.previous", "friends.filter.next"),
                Part("friends.spotlight")),

            // The game page. Its rows take the cursor: the buttons (Play and the gamepage.action buttons, or Pause and
            // Cancel while the download shows in their place), the Performance strip (the game's preset as tiles, on
            // gamepage.performance.tile; a layout may leave it out), the screenshots and trailers, and the description. The
            // loading screen is a surface of its own ("launch"), drawn inside the page's gamepage.launch.
            Surface("game-page", GamePageFeeds, GamePageActions(viewer: false),
                Part("gamepage.art"), Part("gamepage.back"), Part("gamepage.title"),
                Part("gamepage.buttons", true, "gamepage.primary", "gamepage.store", "gamepage.options", "gamepage.download.pause",
                    "gamepage.download.cancel", "gamepage.activate", "gamepage.previous", "gamepage.next", "gamepage.up", "gamepage.down"),
                Part("gamepage.download"), Part("gamepage.launch"),
                Part("gamepage.performance", true, "gamepage.activate", "gamepage.previous", "gamepage.next", "gamepage.up", "gamepage.down"),
                Part("gamepage.media", true, "gamepage.previous", "gamepage.next", "gamepage.up", "gamepage.down", "gamepage.media.select",
                    "gamepage.media.previous", "gamepage.media.next"),
                Part("gamepage.description", true, "gamepage.up", "gamepage.down")),

            // The media viewer is drawn from the game page's model; there only stepping through the media is Required.
            // Its stage (the picture, or the trailer's player) has the controller; its hint bar is "hints".
            Surface("media-viewer", GamePageFeeds, GamePageActions(viewer: true),
                Part("mediaviewer.stage", true, "gamepage.media.previous", "gamepage.media.next")),

            // The loading screen a game shows while it starts (LaunchViewModel), inside the game page: the stage, its bar,
            // a launcher's prompt relayed with its buttons, and the hint under it. It has the controller as a whole: its
            // one region is the prompt, whose buttons are the only ones on it, and B (cancel) and Y (show a launcher's
            // window, and come back from it) are carried there too.
            Surface("launch",
                new[] { "launch.stage", "launch.progress", "launch.prompt", "launch.prompt.button", "launch.window" },
                new[]
                {
                    // "With a prompt", "when offered" and "while it shows" depend on the launch, not on the layout.
                    Required("launch.cancel"), Required("launch.prompt.previous"), Required("launch.prompt.next"),
                    Required("launch.prompt.answer"), Required("launch.window.show"), Required("launch.window.back"),
                },
                Part("launch.stage"), Part("launch.progress"),
                Part("launch.prompt", true, "launch.prompt.previous", "launch.prompt.next", "launch.prompt.answer", "launch.cancel",
                    "launch.window.show", "launch.window.back"),
                Part("launch.hint")),

            // Settings' frame below its head: the categories in a column (the rail layout) or as tiles (the hub layout), each
            // showing only in its own layout, and the page, the rows with the preview beside them. Its rows are the page's,
            // built by Settings' code. LB / RB step the categories on the rail and on a page; the rail's and the tiles'
            // picks open one.
            Surface("settings",
                new[] { "settings.layout", "settings.categories", "settings.category" },
                new[] { Required("settings.category.previous"), Required("settings.category.next"), Other("settings.category.select") },
                Part("settings.rail", true, "settings.category.previous", "settings.category.next", "settings.category.select"),
                Part("settings.page", true, "settings.category.previous", "settings.category.next"),
                Part("settings.hub", true, "settings.category.select")),

            // The side panels (Settings, ≡ Options, Sort and filter, confirmations, pickers…). They have no view model: the
            // title, the extra content above the list and the hints are parts, and the list is the smart primitive
            // "padList", the panel's own. A panel's side and width are its own, given by whoever opens it.
            Surface("panel", Array.Empty<string>(), Array.Empty<ActionSpec>(),
                Part("panel.title"), Part("panel.extra"), Part("panel.hints")),

            // The full menu over a game. Its tab bar and its page (the tab's contents with the hints along the foot) are
            // its parts; the page is its one region, since the menu's cursor moves on screen among the page's items and LB /
            // RB, B and Y are the menu's own buttons wherever it is. What is inside the page is built per tab, in code.
            Surface("game-menu", GameMenuFeeds(), GameMenuActions(),
                Part("gamemenu.tabs"), Part("gamemenu.page", true, GameMenuActionIds()), Later("gamemenu.tileGrid")),

            // Quick access, the card, beside a game or app and over Home: drawn from the in-game menu's model, as the
            // media viewer is from the game page's, so it has the same feeds and actions. Its tab strip, its page (the
            // tab's rows), the Full menu row (beside a game or app only) and its foot are its parts; the page is its one
            // region, as on the full menu. The other pieces are built per tab or per item, in code, and are named for later.
            Surface("quick-access", GameMenuFeeds(), GameMenuActions(),
                Part("quickaccess.tabs"), Part("quickaccess.page", true, GameMenuActionIds()), Part("quickaccess.fullMenu"),
                Part("quickaccess.foot"), Later("quickaccess.homeDim"), Later("quickaccess.game.header"), Later("quickaccess.game.actions"),
                Later("quickaccess.listHeading"), Later("quickaccess.openNow"), Later("quickaccess.recent"), Later("quickaccess.listRow"),
                Later("quickaccess.appsRow"), Later("quickaccess.appTile"), Later("quickaccess.rowPicture"), Later("quickaccess.listsEmpty"),
                Later("quickaccess.tileBoard"), Later("quickaccess.quickTile"), Later("quickaccess.sliderTile"),
                Later("quickaccess.powerSliderTile"), Later("quickaccess.addTile"), Later("quickaccess.editRow")),

            // Tokens only in the first theme release, so nothing is required of a layout yet.
            Surface("livingroom",
                new[] { "livingroom.quick-settings", "livingroom.running-games", "livingroom.running-game.actions", "livingroom.display" },
                new[]
                {
                    "livingroom.quick-settings.open", "livingroom.running-games.open", "livingroom.running-game.open", "livingroom.audio-output",
                    "livingroom.launcher-display", "livingroom.wifi", "livingroom.bluetooth", "livingroom.controllers", "livingroom.game.return",
                    "livingroom.game.ask-close", "livingroom.game.force-close", "livingroom.display.select", "livingroom.checkout.open",
                }.Select(Optional).ToArray()),

            Surface("tour",
                new[] { "tour.stops", "tour.stop", "tour.progress", "tour.target", "tour.button" },
                new[] { Optional("tour.next"), Optional("tour.open-menu"), Optional("tour.skip") }),
        }.ToDictionary(s => s.Id, StringComparer.Ordinal);

        private static Dictionary<string, SurfaceSpec>? _partOwners;

        /// <summary>The surface a part belongs to, or null for a name that is no surface's part.</summary>
        public static SurfaceSpec? SurfaceOfPart(string part)
        {
            if (_partOwners == null)
            {
                var owners = new Dictionary<string, SurfaceSpec>(StringComparer.Ordinal);
                foreach (var surface in Surfaces.Values)
                    foreach (var name in surface.Parts.Keys) owners[name] = surface;
                _partOwners = owners;
            }
            return _partOwners.TryGetValue(part, out var owner) ? owner : null;
        }

        /// <summary>The in-game menu's feeds, which Quick access's card shares (both are drawn from GameMenuViewModel).</summary>
        private static string[] GameMenuFeeds() => new[]
        {
            "gamemenu.context", "gamemenu.tabs", "gamemenu.tab", "gamemenu.cursor", "gamemenu.actions", "gamemenu.tiles",
            "gamemenu.switch-to", "gamemenu.power-mode",
            // Quick access, the card: its Game tab's sections and the lists in them.
            "gamemenu.game.sections", "gamemenu.open-now", "gamemenu.recent", "gamemenu.apps",
        };

        /// <summary>The in-game menu's actions, which Quick access's card shares.</summary>
        private static ActionSpec[] GameMenuActions() => new[]
        {
            // "Yes, over a game" depends on where the menu is open, not on the layout.
            Required("gamemenu.resume"), Required("gamemenu.home"), Required("gamemenu.suspend"), Required("gamemenu.close-game"),
            Required("gamemenu.close"), Required("gamemenu.tab.previous"), Required("gamemenu.tab.next"), Other("gamemenu.tab.select"),
            Place("gamemenu.select"), Other("gamemenu.switch-to.select"), Optional("gamemenu.power.previous"),
            Optional("gamemenu.power.next"), Optional("gamemenu.back-to-scarlett"),
            Other("gamemenu.open-now.running.select"), Other("gamemenu.recent.start"), Optional("gamemenu.full-menu"),
        };

        /// <summary>Every action of the menu: its page carries them all, being its one region.</summary>
        private static string[] GameMenuActionIds() => GameMenuActions().Select(a => a.Id).ToArray();

        // ── Templates, variants and states ───────────────────────────────────

        /// <summary>
        /// The templates Scarlett Default lists, drawn by Scarlett's own controls unless a package defines a template of
        /// the same name.
        /// </summary>
        public static readonly IReadOnlyList<string> BuiltInTemplates = new[] { "home-tile", "game-card", "pad-row", "panel", "toast", "empty-state" };

        /// <summary>The variants a layout can have: <c>default</c> (required) and <c>tv</c> (a living-room PC).</summary>
        public static readonly IReadOnlyList<string> Variants = new[] { LayoutFile.DefaultVariant, LayoutFile.TvVariant };

        public const string Focused = "focused", Selected = "selected", Pressed = "pressed", Disabled = "disabled";

        /// <summary>
        /// A template's visual states, in the order they are applied: a later one's change wins over an earlier one's on
        /// the same property. Scarlett sets <c>focused</c> and <c>selected</c>; <c>pressed</c> and <c>disabled</c> are read
        /// and checked but not set yet.
        /// </summary>
        public static readonly IReadOnlyList<string> States = new[] { Selected, Focused, Pressed, Disabled };

        /// <summary>The properties a state can change, and of those the one that moves over the state's duration; the rest change at once.</summary>
        public static readonly IReadOnlySet<string> StateProperties =
            new HashSet<string>(StringComparer.Ordinal) { "opacity", "color", "size", "weight", "text", "fill", "stroke", "strokeWidth", "radius" };

        /// <summary>The one property a state change animates (over the state's duration, on the compositor); every other one switches at once.</summary>
        public const string AnimatedStateProperty = "opacity";

        // ── Tokens ───────────────────────────────────────────────────────────

        /// <summary>The <c>theme.json</c> section each kind of token is set in.</summary>
        public static readonly IReadOnlyDictionary<string, TokenKind> TokenSections = new Dictionary<string, TokenKind>(StringComparer.Ordinal)
        {
            ["colors"] = TokenKind.Color,
            ["type"] = TokenKind.TypeSize,
            ["radii"] = TokenKind.Radius,
            ["durations"] = TokenKind.Duration,
            ["measures"] = TokenKind.Measure,
        };

        private static readonly string[] ColorTokens =
        {
            "background", "backgroundPlain", "artWash", "surfaceSunken", "surface", "surfaceRaised", "surfaceFocused", "artPlaceholder", "gameBarChrome",
            "divider", "border", "text", "textStrong", "textBody", "textSecondary", "textTertiary", "textDim", "textOnLight", "textOnAccent",
            "overlayLight", "shade", "black", "focusRing", "focusFill", "accent", "accentMuted", "accentDim", "xboxGreen", "buttonPrimary",
            "selection", "danger", "dangerText", "warning", "callout",
        };

        private static readonly string[] TypeTokens =
        {
            "caption", "label", "bodySmall", "body", "bodyLarge", "subtitle", "titleSmall", "title", "titleLarge", "headline", "spotlight",
            "display", "hero", "heroLarge",
        };

        private static readonly string[] RadiusTokens = { "radiusSmall", "radiusMedium", "radiusLarge", "radiusXL", "radiusXXL", "focusRingRadius" };

        // Milliseconds, scaled like every other motion: the four steps, and how long a row's words that don't fit wait before
        // they scroll and hold at their end (Controls/FitText.cs).
        private static readonly string[] DurationTokens =
            { "durationQuick", "durationFast", "durationNormal", "durationSlow", "marqueeDelay", "marqueeHold" };

        // Plain numbers: ring widths, letter spacing, the Home row's speeds and the scrolling words' (pixels per second),
        // effects and the shared components' measurements (Theming/SharedTokens.cs and Tokens.cs), the components' named by
        // their Metrics class.
        private static readonly string[] MeasureTokens =
        {
            "focusRingWidth", "focusRingWidthLarge", "ringGap", "overlineSpacing", "tileSpeed", "ringSpeed", "scrollSpeed", "marqueeSpeed", "motionScale",
            "menuBlur", "menuBlurRecorded", "heroFrost", "cardGlowResting", "cardGlowFocused", "homeRow.glow",
            "homeRow.focusHeight", "homeRow.wideTileHeight", "homeRow.tileSquare", "homeRow.portraitTileHeight", "homeRow.tileGap",
            "homeRow.rowLeft", "homeRow.ringPad", "homeRow.cartridgeLift", "homeRow.groupGap",
            "shelf.tileWidth", "shelf.tileHeight", "shelf.coverWidth", "shelf.coverHeight", "shelf.tileGap", "shelf.bleed", "shelf.glowTop",
            "shelf.glowBottom",
            "coverGrid.cardInsets", "coverGrid.sideBleed", "coverGrid.topBleed", "coverGrid.tileMinWidth", "coverGrid.iconSize",
            "coverGrid.iconTileHeight",
            "list.rowHeight", "list.headerHeight", "list.indentWidth",
            "settings.railPlainRow", "settings.railSummaryRow", "settings.railMinRow", "settings.railMaxRow", "settings.hubCompactRow",
            "libraryRail.row", "libraryRail.gap", "libraryRail.header",
            "gameMenu.pad", "gameMenu.railWidth", "gameMenu.topBarHeight", "gameMenu.railTopLine", "gameMenu.footerHeight",
            "gameMenu.sidebarMinWidth", "gameMenu.sidebarMaxWidth", "gameMenu.sidebarInset", "gameMenu.resumeHeight",
            "gameMenu.actionTileHeight", "gameMenu.quickTileGap", "gameMenu.boardMinColumn", "gameMenu.boardMaxColumn",
            "gameMenu.boardColumnGap", "gameMenu.boardCardGap", "gameMenu.cardPadX", "gameMenu.cardPadY", "gameMenu.settingsDetailHeight",
            "gameMenu.settingsTopPad", "gameMenu.quickAppIconSize", "gameMenu.quickAppTileWidth", "gameMenu.quickPowerTileHeight",
            "gameMenu.quickSliderKnobSize", "gameMenu.quickSliderBarHeight",
            "achievementPopup.edge", "achievementPopup.side",
            "keyPicker.keySize", "keyPicker.gap",
            "shell.contentTop", "shell.contentBottom", "shell.bladeWidth", "shell.bladeCurve",
        };

        /// <summary>Every token name with its kind.</summary>
        public static readonly IReadOnlyDictionary<string, TokenKind> Tokens = TokenTable();

        private static Dictionary<string, TokenKind> TokenTable()
        {
            var tokens = new Dictionary<string, TokenKind>(StringComparer.Ordinal);
            foreach (var name in ColorTokens) tokens.Add(name, TokenKind.Color);
            foreach (var name in TypeTokens) tokens.Add(name, TokenKind.TypeSize);
            foreach (var name in RadiusTokens) tokens.Add(name, TokenKind.Radius);
            foreach (var name in DurationTokens) tokens.Add(name, TokenKind.Duration);
            foreach (var name in MeasureTokens) tokens.Add(name, TokenKind.Measure);
            return tokens;
        }
    }
}
