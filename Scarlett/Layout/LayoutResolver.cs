using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Layout
{
    /// <summary>Where a node sits across its parent's slot. Left out of a plan, the element keeps its own default (stretch).</summary>
    internal enum PlanAlignX { Left, Center, Right, Stretch }

    /// <summary>Where a node sits down its parent's slot. Left out of a plan, the element keeps its own default (stretch).</summary>
    internal enum PlanAlignY { Top, Center, Bottom, Stretch }

    internal enum PlanOrientation { Vertical, Horizontal }

    /// <summary>A margin in pixels: left, top, right, bottom.</summary>
    internal readonly record struct PlanThickness(double Left, double Top, double Right, double Bottom);

    internal enum PlanLengthKind { Auto, Star, Pixels }

    /// <summary>A grid row's or column's length: <c>auto</c>, a share of what is left (<c>*</c>, <c>2*</c>) or pixels.</summary>
    internal readonly record struct PlanLength(PlanLengthKind Kind, double Value);

    internal enum PlanValueKind { Number, Color, Token, Word, Text }

    /// <summary>
    /// One of a generic node's own values as the plan keeps it: a number, a color literal (ARGB), a token's name (looked
    /// up in the current tokens when the node is built), one of a property's words, or literal text.
    /// </summary>
    internal readonly record struct PlanValue(PlanValueKind Kind, double Number = 0, string? Text = null, uint Argb = 0)
    {
        public static PlanValue Of(double number) => new(PlanValueKind.Number, number);

        public static PlanValue Color(uint argb) => new(PlanValueKind.Color, Argb: argb);

        public static PlanValue Token(string name) => new(PlanValueKind.Token, Text: name);

        public static PlanValue Word(string word) => new(PlanValueKind.Word, Text: word);

        public static PlanValue Literal(string text) => new(PlanValueKind.Text, Text: text);
    }

    /// <summary>A node's <c>when</c>, resolved: the feed (or, in a template, the item field) it compares, the value it is compared with, and whether the answer is turned round.</summary>
    internal sealed record PlanWhen(string? Feed, string? Field, LayoutValue? Is, bool Not);

    /// <summary>
    /// A node's place in its parent with every value resolved to a number or an alignment. A null field wasn't written,
    /// so the renderer leaves that property at the element's own value.
    /// </summary>
    internal sealed record PlanPlacement
    {
        public static readonly PlanPlacement None = new();

        public int? Row { get; init; }
        public int? Column { get; init; }
        public int? RowSpan { get; init; }
        public int? ColumnSpan { get; init; }
        public PlanAlignX? AlignX { get; init; }
        public PlanAlignY? AlignY { get; init; }
        public PlanThickness? Margin { get; init; }
        public double? Width { get; init; }
        public double? Height { get; init; }
        public double? MinWidth { get; init; }
        public double? MaxWidth { get; init; }
        public double? MinHeight { get; init; }
        public double? MaxHeight { get; init; }
    }

    /// <summary>
    /// One node of a resolved layout: its type, its ID, the part or template it places (by name), its place in its parent,
    /// a container's own values (a stack's orientation and spacing, a grid's rows, columns and spacings) as numbers, and
    /// a generic node's bindings and values. A carousel is Home's own row, which Home supplies, or one the renderer
    /// draws from its tile template (<see cref="LayoutCatalog.IsHomeRow"/>).
    /// </summary>
    internal sealed record PlanNode(string Type, string Path)
    {
        private static readonly IReadOnlyDictionary<string, string> NoBinds = new Dictionary<string, string>();
        private static readonly IReadOnlyDictionary<string, PlanValue> NoStyle = new Dictionary<string, PlanValue>();

        public string? Id { get; init; }
        public string? Name { get; init; }
        public PlanPlacement Placement { get; init; } = PlanPlacement.None;
        public PlanOrientation? Orientation { get; init; }
        public double? Spacing { get; init; }
        public IReadOnlyList<PlanLength>? Rows { get; init; }
        public IReadOnlyList<PlanLength>? Columns { get; init; }
        public double? RowSpacing { get; init; }
        public double? ColumnSpacing { get; init; }

        /// <summary>The room a container (or the shell's hints) keeps inside its own edges; null leaves the element's own.</summary>
        public PlanThickness? Padding { get; init; }
        public IReadOnlyList<PlanNode> Children { get; init; } = Array.Empty<PlanNode>();

        /// <summary>Shows the node only while this holds; null when it always shows.</summary>
        public PlanWhen? When { get; init; }

        /// <summary>Feeds and actions by the property that binds them (<c>feed</c>, <c>items</c>, <c>selected</c>, <c>data</c>, <c>activate</c>, <c>next</c>…).</summary>
        public IReadOnlyDictionary<string, string> Binds { get; init; } = NoBinds;

        /// <summary>The item field a text or an image shows.</summary>
        public string? Field { get; init; }

        /// <summary>A generic node's own values by property name (<c>size</c>, <c>color</c>, <c>text</c>, <c>radius</c>…).</summary>
        public IReadOnlyDictionary<string, PlanValue> Style { get; init; } = NoStyle;

        /// <summary>The named moves by name (<c>up</c>, <c>down</c>, <c>left</c>, <c>right</c>, <c>back</c>), as written.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves { get; init; } = LayoutNode.NoMoves;

        /// <summary>The template a <c>template</c> node places, a <c>list</c> draws each item with, or a drawn <c>carousel</c> its tiles with.</summary>
        public string? Template { get; init; }

        /// <summary>A built-in template drawn by a surface's own control, rather than from a JSON <see cref="TemplatePlan"/>.</summary>
        public string? NativeTemplate { get; init; }

        /// <summary>A list's node after its items.</summary>
        public PlanNode? Trailing { get; init; }

        /// <summary>
        /// A list's cursor is one ring that slides between its items (<c>glide</c>); false, each item lights up in its
        /// template's <c>focused</c> state (<c>snap</c>). False for every other node.
        /// </summary>
        public bool Glides { get; init; }

        /// <summary>A tabStrip's dot sits over the tabs' icons (<c>dot: above</c>) rather than under them. False for every other node.</summary>
        public bool DotAbove { get; init; }

        /// <summary>A tabStrip draws the tabs as blades along the screen's edges (<c>style: blades</c>) rather than icons in a row. False for every other node.</summary>
        public bool Blades { get; init; }

        /// <summary>Home's row grows its tiles downward when the carousel says <c>tileAlign: top</c>.</summary>
        public bool TileAlignTop { get; init; }

        /// <summary>A tabStrip's <c>order</c>: the built-in tabs' IDs in the order the frame shows them, or null to keep Scarlett's. Null for every other node.</summary>
        public IReadOnlyList<string>? TabOrder { get; init; }

        /// <summary>The node is a region the cursor can be on.</summary>
        public bool TakesCursor { get; init; }

        /// <summary>This node and every node under it (a list's trailing node too), parents before their children.</summary>
        public List<PlanNode> DescendantsAndSelf()
        {
            var all = new List<PlanNode>();
            Collect(this, all);
            return all;
        }

        private static void Collect(PlanNode node, List<PlanNode> into)
        {
            into.Add(node);
            for (int i = 0; i < node.Children.Count; i++) Collect(node.Children[i], into);
            if (node.Trailing != null) Collect(node.Trailing, into);
        }
    }

    /// <summary>A property change of a template's visual state, on the node with the ID <see cref="Target"/>.</summary>
    internal sealed record PlanStateChange(string Target, string Property, PlanValue Value);

    /// <summary>A template's visual state: what it changes and over how long (null: at once).</summary>
    internal sealed record PlanState(string Name, PlanValue? Duration, IReadOnlyList<PlanStateChange> Changes);

    /// <summary>A template resolved for drawing: its tree and its states, in the order they apply.</summary>
    internal sealed record TemplatePlan(string Name, string File, PlanNode Root, IReadOnlyList<PlanState> States);

    /// <summary>
    /// A region of a resolved layout: a node the cursor can be on, its named moves, the actions its buttons run (button
    /// → action: <c>activate</c>, <c>x</c>, <c>y</c>, <c>menu</c>, and a list's <c>previous</c> and <c>next</c>) and every
    /// action it carries (a part's own too).
    /// </summary>
    internal sealed record PlanRegion(string? Id, string Type, string? Name, string Path, IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves,
        IReadOnlyDictionary<string, string> Buttons, IReadOnlyList<string> Carries)
    {
        /// <summary>
        /// A region the renderer draws itself (a button, a list, a carousel drawn from its tile;
        /// <see cref="LayoutCatalog.IsGeneric"/>): its bound actions run when the layout's host presses them.
        /// </summary>
        public bool Generic { get; init; }

        /// <summary>
        /// The button (<c>activate</c>, <c>x</c>, <c>y</c>, <c>menu</c>) a press of A, X, Y or ≡ runs on a generic region,
        /// or null when the press isn't one of those or the region binds nothing to it.
        /// </summary>
        public string? ButtonFor(Scarlett.Services.PadButton press)
        {
            if (!Generic) return null;
            string? button = press switch
            {
                Scarlett.Services.PadButton.A => "activate",
                Scarlett.Services.PadButton.X => "x",
                Scarlett.Services.PadButton.Y => "y",
                Scarlett.Services.PadButton.Menu => "menu",
                _ => null,
            };
            return button != null && Buttons.ContainsKey(button) ? button : null;
        }
    }

    /// <summary>A variant of a surface's layout resolved for drawing: the file it came from, its tree, the templates it draws and its regions.</summary>
    internal sealed record LayoutPlan(string File, string Surface, string Variant, PlanNode Root)
    {
        /// <summary>The templates the layout draws from JSON, by name, nested ones included.</summary>
        public IReadOnlyDictionary<string, TemplatePlan> Templates { get; init; } = new Dictionary<string, TemplatePlan>();

        /// <summary>The region the cursor starts on, by ID.</summary>
        public string? FocusStart { get; init; }

        /// <summary>Where the cursor lands coming in from the frame, by the move's name (<c>focus.enter</c>); a move not named lands on the start.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> FocusEnter { get; init; } = LayoutNode.NoMoves;

        /// <summary>Whether a move a region doesn't name goes to the nearest region on screen in that direction (<c>focus.spatial</c>).</summary>
        public bool FocusSpatial { get; init; }

        /// <summary>The regions in the layout, in the tree's order.</summary>
        public IReadOnlyList<PlanRegion> Regions { get; init; } = Array.Empty<PlanRegion>();

        /// <summary>The node with this ID, or null.</summary>
        public PlanNode? Find(string id)
        {
            foreach (var node in Root.DescendantsAndSelf())
                if (node.Id == id) return node;
            return null;
        }
    }

    /// <summary>
    /// Turns a validated variant of a layout into a <see cref="LayoutPlan"/>: every length, margin and alignment as a
    /// number or an enum, a generic node's values as numbers, colors, words or token names, the templates it draws and
    /// its regions with their moves and actions, so the XAML renderer only applies values and the tests can hold a layout
    /// to exact numbers. A measure token where a place, a spacing or a padding goes is read here, once, from the theme's
    /// token values. Anything that can't be drawn (a node type not drawn yet, a template that is built in or missing, a
    /// token of another kind where pixels go) is reported as an error with the file and path, never skipped silently.
    /// </summary>
    internal static class LayoutResolver
    {
        /// <summary>The node types the renderer draws so far.</summary>
        public static readonly IReadOnlyList<string> Drawn = new[]
        {
            "layer", "stack", "grid", "spacer", "part", "carousel", "tabStrip", "statusArea", "clock", "hints", "rail", "searchBar", "coverGrid",
            "shelves", "text", "image", "shape", "scroll", "button", "template", "list",
            "padList", "tabPanel",
        };

        /// <summary>
        /// The smart primitives a surface supplies its own element for, which the renderer places like a part: Home's row
        /// (a carousel that isn't Home's row is drawn from its template instead),
        /// the shell's tab strip, status area, clock and hints, the Library's rail, search bar and cover grid (the
        /// search bar also the Store's and Game Pass's), the Store's and Game Pass's shelves, and a side panel's list.
        /// </summary>
        public static readonly IReadOnlyList<string> Supplied = new[] { "carousel", "tabStrip", "statusArea", "clock", "hints", "rail", "searchBar", "coverGrid", "shelves",
            "padList" };

        private static readonly HashSet<string> DrawnTypes = new(Drawn, StringComparer.Ordinal);

        private static readonly Func<TokenValues> NoTokens = () => TokenValues.None;

        /// <summary>The generic nodes whose own values are kept in <see cref="PlanNode.Style"/> (tokens allowed, looked up when built).</summary>
        private static readonly HashSet<string> Styled = new(StringComparer.Ordinal) { "text", "image", "shape", "button" };

        /// <summary>
        /// Resolves one variant; null when the file has no such variant. <paramref name="templates"/> are the theme's
        /// templates from JSON, which <c>template</c> and <c>list</c> nodes draw; <paramref name="listCursor"/> is how the
        /// cursor travels inside a list that doesn't say (the theme's <c>listCursor</c>); <paramref name="tokens"/> gives the
        /// theme's token values over Scarlett Default's (<see cref="LoadedTheme.Values"/>), asked for only when a measure
        /// token is written where a place, a spacing or a padding goes, so a layout written in numbers (Scarlett
        /// Default's) never reads them. <paramref name="builtInTemplates"/> are the built-in template names in the
        /// loaded theme chain. Problems are added to <paramref name="problems"/>.
        /// </summary>
        public static LayoutPlan? Resolve(LayoutFile layout, string variant, List<LayoutProblem> problems,
            IReadOnlyDictionary<string, TemplateFile>? templates = null, string listCursor = LayoutCatalog.Glide, Func<TokenValues>? tokens = null,
            IReadOnlyCollection<string>? builtInTemplates = null)
        {
            if (!layout.Variants.TryGetValue(variant, out var root))
            {
                problems.Add(LayoutProblem.Error(layout.File, "$.variants", $"The layout has no \"{variant}\" variant."));
                return null;
            }
            LayoutCatalog.Surfaces.TryGetValue(layout.Surface, out var surface);
            var resolution = new Resolution(surface, templates, builtInTemplates, problems, listCursor, tokens ?? NoTokens);
            var tree = resolution.Node(root, null, inTemplate: false);
            return new LayoutPlan(layout.File, layout.Surface, variant, tree)
            {
                Templates = resolution.Plans,
                FocusStart = root.FocusStart,
                FocusEnter = root.FocusEnter,
                FocusSpatial = root.FocusSpatial,
                Regions = RegionsOf(tree, surface),
            };
        }

        /// <summary>The state of one resolution: the parts placed so far and the templates resolved or being resolved.</summary>
        private sealed class Resolution
        {
            private readonly SurfaceSpec? _surface;
            private readonly IReadOnlyDictionary<string, TemplateFile>? _templates;
            private readonly IReadOnlyCollection<string>? _builtInTemplates;
            private readonly List<LayoutProblem> _problems;
            private readonly Dictionary<string, string> _parts = new(StringComparer.Ordinal);
            private readonly HashSet<string> _resolving = new(StringComparer.Ordinal);
            private readonly string _listCursor;
            private readonly Func<TokenValues> _tokens;

            public readonly Dictionary<string, TemplatePlan> Plans = new(StringComparer.Ordinal);

            public Resolution(SurfaceSpec? surface, IReadOnlyDictionary<string, TemplateFile>? templates, IReadOnlyCollection<string>? builtInTemplates,
                List<LayoutProblem> problems, string listCursor, Func<TokenValues> tokens)
            {
                _surface = surface;
                _templates = templates;
                _builtInTemplates = builtInTemplates;
                _problems = problems;
                _listCursor = listCursor;
                _tokens = tokens;
            }

            public PlanNode Node(LayoutNode node, string? parentType, bool inTemplate)
            {
                void Error(string path, string message) => _problems.Add(LayoutProblem.Error(node.File, path, message));

                if (!DrawnTypes.Contains(node.Type))
                    Error(node.Path + ".type", $"Scarlett doesn't draw a \"{node.Type}\" yet. The node types drawn so far are {List(Drawn)}.");
                if (node.Type == "part" && node.Name != null)
                {
                    if (_parts.TryGetValue(node.Name, out var first))
                        Error(node.Path + ".name", $"\"{node.Name}\" is already placed at {first}. A part is one element, so it can be placed once.");
                    else
                        _parts[node.Name] = node.Path;
                }

                LayoutCatalog.NodeTypes.TryGetValue(node.Type, out var spec);
                var result = new PlanNode(node.Type, node.Path)
                {
                    Id = node.Id,
                    Name = node.Name,
                    Placement = Placement(node, parentType, _tokens, Error),
                    When = node.When is { } when ? new PlanWhen(when.Feed, when.Field, when.Is, when.Not) : null,
                    Moves = node.Moves,
                    Field = node.Text("field"),
                    TileAlignTop = node.Text("tileAlign") == LayoutCatalog.TileAlignTop,
                    TakesCursor = !inTemplate && _surface != null && LayoutValidator.TakesCursor(node, _surface),
                };
                if (spec != null)
                {
                    Dictionary<string, string>? binds = null;
                    Dictionary<string, PlanValue>? style = null;
                    foreach (var (name, value) in node.Properties)
                    {
                        if (!spec.Properties.TryGetValue(name, out var property)) continue;
                        if (property.Kind is PropertyKind.Feed or PropertyKind.Action)
                        {
                            if (value.IsString) (binds ??= new Dictionary<string, string>(StringComparer.Ordinal))[name] = value.Text!;
                        }
                        else if (Styled.Contains(node.Type) && StyleValue(value, property.Kind) is PlanValue planValue)
                        {
                            (style ??= new Dictionary<string, PlanValue>(StringComparer.Ordinal))[name] = planValue;
                        }
                    }
                    if (binds != null) result = result with { Binds = binds };
                    if (style != null) result = result with { Style = style };
                }

                switch (node.Type)
                {
                    case "stack":
                        result = result with { Orientation = Orientation(node), Spacing = Number(node, "spacing", _tokens, Error) };
                        break;
                    case "grid":
                        result = result with
                        {
                            Rows = Lengths(node, "rows", _tokens, Error),
                            Columns = Lengths(node, "columns", _tokens, Error),
                            RowSpacing = Number(node, "rowSpacing", _tokens, Error),
                            ColumnSpacing = Number(node, "columnSpacing", _tokens, Error),
                        };
                        break;
                    case "scroll":
                        result = result with { Orientation = Orientation(node) };
                        break;
                    case "template":
                        if (node.Name != null) Template(node.Name, node.File, node.Path + ".name");
                        result = result with { Template = node.Name };
                        break;
                    case "tabStrip":
                        result = result with
                        {
                            DotAbove = node.Text("dot") == LayoutCatalog.DotAbove,
                            Blades = node.Text("style") == LayoutCatalog.TabBlades,
                            TabOrder = node.Properties.TryGetValue("order", out var order) && order.Kind == ValueKind.Array
                                ? order.Items.Where(item => item.IsString).Select(item => item.Text!).ToList()
                                : null,
                        };
                        break;
                    case "list":
                        string? itemTemplate = node.Text("itemTemplate");
                        if (itemTemplate != null) Template(itemTemplate, node.File, node.Path + ".itemTemplate");
                        else Error(node.Path + ".itemTemplate", "A \"list\" draws each item with a template. Name it with \"itemTemplate\".");
                        result = result with
                        {
                            Orientation = Orientation(node),
                            Spacing = Number(node, "spacing", _tokens, Error),
                            Template = itemTemplate,
                            Trailing = node.Trailing != null ? Node(node.Trailing, node.Type, inTemplate) : null,
                            Glides = (node.Text("cursor") ?? _listCursor) == LayoutCatalog.Glide,
                        };
                        break;
                    case "carousel" when _surface != null && !LayoutCatalog.IsHomeRow(_surface.Id, node.Text("items")):
                        // Drawn here from its tile template, whose root must say how wide a tile is: the carousel works out
                        // which tiles are in view from that, without building the others.
                        string? tile = node.Text("tile");
                        if (tile != null) Template(tile, node.File, node.Path + ".tile");
                        else Error(node.Path + ".tile", "A carousel draws each game with a template. Name it with \"tile\".");
                        if (tile != null && Plans.TryGetValue(tile, out var tilePlan) && tilePlan.Root.Placement.Width == null)
                            Error(node.Path + ".tile", $"The template \"{tile}\" gives its root no \"width\". A carousel's tiles are all as wide as their template's root says, so it can tell which are in view without building the rest.");
                        result = result with { Spacing = Number(node, "spacing", _tokens, Error), Template = tile };
                        break;
                    case "carousel" when _surface != null && LayoutCatalog.IsHomeRow(_surface.Id, node.Text("items")):
                        // Home's own row draws its built-in tile control; keep that source explicit so rendering never
                        // mistakes it for a JSON template and Home can apply the player's Tile Style.
                        string? nativeTile = node.Text("tile");
                        if (nativeTile != null && _builtInTemplates?.Contains(nativeTile) == true)
                            result = result with { NativeTemplate = nativeTile };
                        break;
                }

                // A container's padding (and the shell's hints'), in pixels or measure tokens like a margin.
                if (spec != null && spec.Properties.ContainsKey("padding") && node.Properties.TryGetValue("padding", out var padding))
                    result = result with { Padding = Thickness(padding, node.Path + ".padding", _tokens, Error) };

                if (node.Children.Count > 0)
                {
                    var children = new PlanNode[node.Children.Count];
                    for (int i = 0; i < children.Length; i++) children[i] = Node(node.Children[i], node.Type, inTemplate);
                    result = result with { Children = children };
                }
                return result;
            }

            /// <summary>Resolves a template a node draws from JSON, once, reporting one that is built in, missing or places itself.</summary>
            private void Template(string name, string file, string path)
            {
                if (Plans.ContainsKey(name)) return;
                if (_resolving.Contains(name))
                {
                    _problems.Add(LayoutProblem.Error(file, path, $"The template \"{name}\" places itself, so it would never end. Take the \"template\" node out of it."));
                    return;
                }
                if (_templates == null || !_templates.TryGetValue(name, out var template) || template.Root == null)
                {
                    bool builtIn = Contains(LayoutCatalog.BuiltInTemplates, name);
                    _problems.Add(LayoutProblem.Error(file, path, builtIn
                        ? $"\"{name}\" is drawn by Scarlett's own control, so it can't be drawn here. Define a template of your own in theme.json's \"templates\"."
                        : $"There's no template named \"{name}\" to draw. Define it in theme.json's \"templates\"."));
                    return;
                }

                _resolving.Add(name);
                var root = Node(template.Root, null, inTemplate: true);
                _resolving.Remove(name);

                var types = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var node in template.Root.DescendantsAndSelf())
                    if (node.Id != null) types.TryAdd(node.Id, node.Type);
                var states = new List<PlanState>();
                foreach (var stateName in LayoutCatalog.States)
                {
                    if (!template.States.TryGetValue(stateName, out var state)) continue;
                    var changes = new List<PlanStateChange>();
                    foreach (var change in state.Changes)
                    {
                        if (!types.TryGetValue(change.Target, out var type) || !LayoutCatalog.NodeTypes.TryGetValue(type, out var spec)) continue;
                        if (!spec.Properties.TryGetValue(change.Property, out var property)) continue;
                        if (!LayoutCatalog.StateProperties.Contains(change.Property)) continue;
                        if (StyleValue(change.Value, property.Kind) is PlanValue value) changes.Add(new PlanStateChange(change.Target, change.Property, value));
                    }
                    PlanValue? duration = state.Duration != null ? StyleValue(state.Duration, PropertyKind.Duration) : null;
                    states.Add(new PlanState(stateName, duration, changes));
                }
                Plans[name] = new TemplatePlan(name, template.File, root, states);
            }
        }

        /// <summary>A generic node's value kept as written: a number, a color literal or a token, a word, or text.</summary>
        internal static PlanValue? StyleValue(LayoutValue value, PropertyKind kind)
        {
            switch (kind)
            {
                case PropertyKind.Color:
                    if (!value.IsString) return null;
                    return LayoutValues.TryParseColor(value.Text, out uint argb) ? PlanValue.Color(argb) : PlanValue.Token(value.Text!);
                case PropertyKind.Number or PropertyKind.TypeSize or PropertyKind.Radius or PropertyKind.Duration:
                    if (value.IsNumber) return PlanValue.Of(value.Number);
                    return value.IsString ? PlanValue.Token(value.Text!) : null;
                case PropertyKind.Word:
                    return value.IsString ? PlanValue.Word(value.Text!) : null;
                case PropertyKind.Text:
                    return value.IsString ? PlanValue.Literal(value.Text!) : null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// The regions in a resolved tree, in order: the nodes marked as taking the cursor, with their moves and the
        /// actions they carry. The last-resort plans written in code get theirs here too.
        /// </summary>
        public static List<PlanRegion> RegionsOf(PlanNode root, SurfaceSpec? surface)
        {
            var regions = new List<PlanRegion>();
            Regions(root, surface, regions);
            return regions;
        }

        /// <summary>The regions in a tree, in order. A template's or a list's trailing nodes aren't regions of their own.</summary>
        private static void Regions(PlanNode node, SurfaceSpec? surface, List<PlanRegion> into)
        {
            if (node.TakesCursor)
            {
                var buttons = new Dictionary<string, string>(StringComparer.Ordinal);
                var carries = new List<string>();
                string? items = node.Binds.GetValueOrDefault("items");
                bool generic = surface != null && LayoutCatalog.IsGeneric(node.Type, surface.Id, items);
                // A generic region's actions are carried only where something presses them; elsewhere they are kept as
                // its buttons but run nowhere, so nothing counts them as reachable.
                bool runs = surface == null || LayoutCatalog.RunsBoundActions(node.Type, surface.Id, items);
                if (LayoutCatalog.NodeTypes.TryGetValue(node.Type, out var spec))
                    foreach (var (name, action) in node.Binds)
                        if (spec.Properties.TryGetValue(name, out var property) && property.Kind == PropertyKind.Action)
                        {
                            buttons[name] = action;
                            if (runs) carries.Add(action);
                        }
                if (node.Type == "part" && node.Name != null && surface != null && surface.Parts.TryGetValue(node.Name, out var part))
                    carries.AddRange(part.Carries);
                into.Add(new PlanRegion(node.Id, node.Type, node.Name, node.Path, node.Moves, buttons, carries) { Generic = generic });
            }
            for (int i = 0; i < node.Children.Count; i++) Regions(node.Children[i], surface, into);
        }

        private static PlanOrientation? Orientation(LayoutNode node) => node.Text("orientation") switch
        {
            "horizontal" => PlanOrientation.Horizontal,
            "vertical" => PlanOrientation.Vertical,
            _ => null,
        };

        private static PlanPlacement Placement(LayoutNode node, string? parentType, Func<TokenValues> tokens, Action<string, string> error)
        {
            var p = node.Placement;
            if ((p.Row ?? p.Column ?? p.RowSpan ?? p.ColumnSpan) != null && parentType != "grid")
                error(node.Path, "\"row\", \"column\", \"rowSpan\" and \"columnSpan\" place a node in a grid, and this node's parent isn't one. Leave them out.");
            if (p == NodePlacement.None) return PlanPlacement.None;

            PlanAlignX? x = null;
            PlanAlignY? y = null;
            if (p.Align != null)
            {
                x = p.Align switch
                {
                    "topLeft" or "left" or "bottomLeft" => PlanAlignX.Left,
                    "top" or "center" or "bottom" => PlanAlignX.Center,
                    "topRight" or "right" or "bottomRight" => PlanAlignX.Right,
                    "stretch" => PlanAlignX.Stretch,
                    _ => null,
                };
                y = p.Align switch
                {
                    "topLeft" or "top" or "topRight" => PlanAlignY.Top,
                    "left" or "center" or "right" => PlanAlignY.Center,
                    "bottomLeft" or "bottom" or "bottomRight" => PlanAlignY.Bottom,
                    "stretch" => PlanAlignY.Stretch,
                    _ => null,
                };
            }
            if (p.AlignX != null)
                x = p.AlignX switch { "left" => PlanAlignX.Left, "center" => PlanAlignX.Center, "right" => PlanAlignX.Right, "stretch" => PlanAlignX.Stretch, _ => null };
            if (p.AlignY != null)
                y = p.AlignY switch { "top" => PlanAlignY.Top, "center" => PlanAlignY.Center, "bottom" => PlanAlignY.Bottom, "stretch" => PlanAlignY.Stretch, _ => null };

            var placement = new PlanPlacement
            {
                Row = p.Row,
                Column = p.Column,
                RowSpan = p.RowSpan,
                ColumnSpan = p.ColumnSpan,
                AlignX = x,
                AlignY = y,
                Margin = p.Margin != null ? Thickness(p.Margin, node.Path + "." + LayoutNode.MarginKey, tokens, error) : null,
                Width = Size(p.Width, node.Path + ".width", tokens, error),
                Height = Size(p.Height, node.Path + ".height", tokens, error),
                MinWidth = Size(p.MinWidth, node.Path + ".minWidth", tokens, error),
                MaxWidth = Size(p.MaxWidth, node.Path + ".maxWidth", tokens, error),
                MinHeight = Size(p.MinHeight, node.Path + ".minHeight", tokens, error),
                MaxHeight = Size(p.MaxHeight, node.Path + ".maxHeight", tokens, error),
            };
            // Nothing that sets a value: the same as no placement, so a root drawn into its host is still recognised.
            return placement == new PlanPlacement() ? PlanPlacement.None : placement;
        }

        // ── Values ───────────────────────────────────────────────────────────

        private static double? Number(LayoutNode node, string property, Func<TokenValues> tokens, Action<string, string> error) =>
            node.Properties.TryGetValue(property, out var value) ? Size(value, node.Path + "." + property, tokens, error) : null;

        /// <summary>
        /// A place's size or margin, a container's spacing or padding, or a grid length, in pixels: a number, or a measure
        /// token (theme.json's <c>measures</c>) read from <paramref name="tokens"/> now, so the plan holds the number and
        /// the renderer never looks a token up for a place. (A generic node's own values keep their token names and are
        /// looked up when the node is built.)
        /// </summary>
        private static double? Size(LayoutValue? value, string path, Func<TokenValues> tokens, Action<string, string> error)
        {
            if (value == null) return null;
            if (value.IsNumber && value.Number >= 0) return value.Number;
            if (!value.IsString)
            {
                error(path, $"This must be a number of pixels or a measure token, not {value.Describe()}.");
                return null;
            }
            string name = value.Text!;
            if (!LayoutCatalog.Tokens.TryGetValue(name, out var kind))
                error(path, $"\"{name}\" isn't a token. A place, a margin, a spacing or a padding is a number of pixels or a measure token (theme.json's \"measures\").");
            else if (kind != TokenKind.Measure)
                error(path, $"\"{name}\" is a {KindName(kind)} token, so it can't give a place, a margin, a spacing or a padding. Use a measure token (theme.json's \"measures\") or a number of pixels.");
            else if (tokens().Numbers.TryGetValue(name, out double pixels))
                return pixels;
            else
                error(path, $"The measure token \"{name}\" has no value in this theme or any theme it builds on. Give it one in theme.json's \"measures\", or write the number.");
            return null;
        }

        private static string KindName(TokenKind kind) => kind switch
        {
            TokenKind.Color => "color",
            TokenKind.TypeSize => "type size",
            TokenKind.Radius => "radius",
            TokenKind.Duration => "duration",
            _ => "measure",
        };

        private static PlanThickness? Thickness(LayoutValue value, string path, Func<TokenValues> tokens, Action<string, string> error)
        {
            if (value.Kind != ValueKind.Array)
                return Size(value, path, tokens, error) is double all ? new PlanThickness(all, all, all, all) : null;
            var sides = new double[value.Items.Count];
            for (int i = 0; i < sides.Length; i++)
            {
                if (Size(value.Items[i], $"{path}[{i}]", tokens, error) is not double side) return null;
                sides[i] = side;
            }
            switch (sides.Length)
            {
                case 2: return new PlanThickness(sides[0], sides[1], sides[0], sides[1]);
                case 4: return new PlanThickness(sides[0], sides[1], sides[2], sides[3]);
                default:
                    error(path, "A margin is one value, or a list of two (sides, then top and bottom) or four (left, top, right, bottom).");
                    return null;
            }
        }

        private static IReadOnlyList<PlanLength>? Lengths(LayoutNode node, string property, Func<TokenValues> tokens, Action<string, string> error)
        {
            if (!node.Properties.TryGetValue(property, out var value)) return null;
            string path = node.Path + "." + property;
            if (value.Kind != ValueKind.Array)
            {
                error(path, $"This is a list of lengths, such as [\"*\", \"auto\"], not {value.Describe()}.");
                return null;
            }
            var lengths = new List<PlanLength>(value.Items.Count);
            for (int i = 0; i < value.Items.Count; i++)
            {
                var item = value.Items[i];
                if (item.IsString && item.Text == "auto") lengths.Add(new PlanLength(PlanLengthKind.Auto, 1));
                else if (item.IsString && LayoutValues.TryParseStar(item.Text, out double share)) lengths.Add(new PlanLength(PlanLengthKind.Star, share));
                else if (Size(item, $"{path}[{i}]", tokens, error) is double pixels) lengths.Add(new PlanLength(PlanLengthKind.Pixels, pixels));
                else return null;
            }
            return lengths;
        }

        private static bool Contains(IEnumerable<string> names, string name)
        {
            foreach (var n in names)
                if (n == name) return true;
            return false;
        }

        private static string List(IEnumerable<string> names) => "\"" + string.Join("\", \"", names) + "\"";
    }
}
