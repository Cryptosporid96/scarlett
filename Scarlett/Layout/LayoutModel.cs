using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Layout
{
    /// <summary>How bad a problem in a theme package is: an error stops a layout from being used, a warning doesn't.</summary>
    internal enum ProblemSeverity { Error, Warning }

    /// <summary>
    /// One thing wrong with a theme package: where it is (the file and the JSON path inside it) and a sentence a theme
    /// author can act on.
    /// </summary>
    internal sealed record LayoutProblem(ProblemSeverity Severity, string File, string Path, string Message)
    {
        public bool IsError => Severity == ProblemSeverity.Error;

        /// <summary>
        /// Whether the package is written for a newer Scarlett than this one, so it is shown as "needs a newer Scarlett"
        /// rather than as broken. Always an error.
        /// </summary>
        public bool NeedsNewerScarlett { get; init; }

        public override string ToString() => $"{Severity}: {File} {Path}: {Message}";

        public static LayoutProblem Error(string file, string path, string message) => new(ProblemSeverity.Error, file, path, message);

        public static LayoutProblem NeedsNewer(string file, string path, string message) =>
            new(ProblemSeverity.Error, file, path, message) { NeedsNewerScarlett = true };

        public static LayoutProblem Warning(string file, string path, string message) => new(ProblemSeverity.Warning, file, path, message);
    }

    /// <summary>The JSON kinds a value read from a package can have.</summary>
    internal enum ValueKind { Null, Bool, Number, String, Array, Object }

    /// <summary>
    /// A JSON value copied out of the parsed document, so the model doesn't hold on to the document's buffers. Only one
    /// of <see cref="Text"/>, <see cref="Number"/>, <see cref="Bool"/>, <see cref="Items"/> and <see cref="Fields"/> is
    /// meaningful, by <see cref="Kind"/>.
    /// </summary>
    internal sealed record LayoutValue(ValueKind Kind)
    {
        public string? Text { get; init; }
        public double Number { get; init; }
        public bool Bool { get; init; }
        public IReadOnlyList<LayoutValue> Items { get; init; } = Array.Empty<LayoutValue>();
        public IReadOnlyDictionary<string, LayoutValue> Fields { get; init; } = Empty;

        private static readonly IReadOnlyDictionary<string, LayoutValue> Empty = new Dictionary<string, LayoutValue>();

        public static readonly LayoutValue Null = new(ValueKind.Null);

        public static LayoutValue Of(string text) => new(ValueKind.String) { Text = text };

        public static LayoutValue Of(double number) => new(ValueKind.Number) { Number = number };

        public static LayoutValue Of(bool value) => new(ValueKind.Bool) { Bool = value };

        public static LayoutValue ListOf(IReadOnlyList<LayoutValue> items) => new(ValueKind.Array) { Items = items };

        public static LayoutValue ObjectOf(IReadOnlyDictionary<string, LayoutValue> fields) => new(ValueKind.Object) { Fields = fields };

        public bool IsString => Kind == ValueKind.String;

        public bool IsNumber => Kind == ValueKind.Number;

        /// <summary>The value as an author would write it, for messages.</summary>
        public string Describe() => Kind switch
        {
            ValueKind.Null => "null",
            ValueKind.Bool => Bool ? "true" : "false",
            ValueKind.Number => Number.ToString(CultureInfo.InvariantCulture),
            ValueKind.String => "\"" + Text + "\"",
            ValueKind.Array => "a list",
            _ => "an object",
        };

        /// <summary>Whether two scalar values are the same, as a <c>when</c> compares them.</summary>
        public bool SameScalar(LayoutValue other) => Kind == other.Kind && Kind switch
        {
            ValueKind.String => string.Equals(Text, other.Text, StringComparison.Ordinal),
            ValueKind.Number => Number.Equals(other.Number),
            ValueKind.Bool => Bool == other.Bool,
            ValueKind.Null => true,
            _ => false,
        };
    }

    /// <summary>
    /// A node's place in its parent: the grid cell and spans, the alignment, the margin and the size limits. Sizes and
    /// the margin stay as written (a number or a token) for the validator to check and the renderer to resolve.
    /// </summary>
    internal sealed record NodePlacement
    {
        public static readonly NodePlacement None = new();

        public int? Row { get; init; }
        public int? Column { get; init; }
        public int? RowSpan { get; init; }
        public int? ColumnSpan { get; init; }
        /// <summary>Both axes at once: <c>topLeft</c> … <c>bottomRight</c>, <c>center</c> or <c>stretch</c>.</summary>
        public string? Align { get; init; }

        /// <summary>The horizontal axis only (<c>left</c>, <c>center</c>, <c>right</c>, <c>stretch</c>); the other keeps its default.</summary>
        public string? AlignX { get; init; }

        /// <summary>The vertical axis only (<c>top</c>, <c>center</c>, <c>bottom</c>, <c>stretch</c>); the other keeps its default.</summary>
        public string? AlignY { get; init; }
        public LayoutValue? Margin { get; init; }
        public LayoutValue? Width { get; init; }
        public LayoutValue? Height { get; init; }
        public LayoutValue? MinWidth { get; init; }
        public LayoutValue? MaxWidth { get; init; }
        public LayoutValue? MinHeight { get; init; }
        public LayoutValue? MaxHeight { get; init; }

        /// <summary>The size limits and the margin by their property names, for checking them alike.</summary>
        public IEnumerable<(string Name, LayoutValue Value)> Sizes()
        {
            if (Margin != null) yield return (LayoutNode.MarginKey, Margin);
            if (Width != null) yield return ("width", Width);
            if (Height != null) yield return ("height", Height);
            if (MinWidth != null) yield return ("minWidth", MinWidth);
            if (MaxWidth != null) yield return ("maxWidth", MaxWidth);
            if (MinHeight != null) yield return ("minHeight", MinHeight);
            if (MaxHeight != null) yield return ("maxHeight", MaxHeight);
        }
    }

    /// <summary>
    /// Shows a node only while a feed (or, in a template, a field of the item it is drawn for) has a value: equal to
    /// <see cref="Is"/> when that is given, otherwise any value that isn't empty, false or zero. <see cref="Not"/> turns
    /// the answer round. One comparison with one feed or field, nothing more.
    /// </summary>
    internal sealed record LayoutWhen(string? Feed, LayoutValue? Is, string Path)
    {
        /// <summary>The item field compared instead of a feed; only in a template.</summary>
        public string? Field { get; init; }

        /// <summary>Shows the node while the comparison is false instead.</summary>
        public bool Not { get; init; }
    }

    /// <summary>
    /// One place a named move can lead: a node by its ID, and optionally a <c>when</c> that must hold for the move to
    /// go there (<c>{ "id": "buttons", "when": { "feed": "home.on-game" } }</c>). Without one it goes there whenever
    /// the node is showing. The condition is the move's, not the node's: two moves to the same node can ask different
    /// things of the surface's feeds.
    /// </summary>
    internal sealed record MoveTarget(string Id, LayoutWhen? When = null)
    {
        public override string ToString() => Id;
    }

    /// <summary>
    /// One node of a layout or template tree. Besides its type it has the fields every node can have (an ID, a name for
    /// a part or a template, its place, a <c>when</c>, named moves and, on a variant's root, where the cursor starts and
    /// where it lands coming in from the frame), its other properties as written, and its children. It remembers the
    /// file and the JSON path it came from.
    /// </summary>
    internal sealed record LayoutNode(string Type, string File, string Path)
    {
        public const string TypeKey = "type", IdKey = "id", NameKey = "name", WhenKey = "when", FocusKey = "focus",
            ChildrenKey = "children", MarginKey = "margin", TrailingKey = "trailing";

        /// <summary>The named moves: the four directions, then <c>back</c> (the B button), in the order they are checked.</summary>
        public static readonly IReadOnlyList<string> MoveNames = new[] { "up", "down", "left", "right", "back" };

        public string? Id { get; init; }

        /// <summary>The part's name (<c>home.hero.buttons</c>) or the template's name (<c>game-card</c>).</summary>
        public string? Name { get; init; }

        public NodePlacement Placement { get; init; } = NodePlacement.None;

        public LayoutWhen? When { get; init; }

        /// <summary>
        /// The named moves by name (<see cref="MoveNames"/>). Each is a list of targets in order: the cursor goes to the
        /// first one that is showing and whose own <c>when</c> holds, so a move can pass over a node hidden by its
        /// <c>when</c> or one the move only takes in some states.
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves { get; init; } = NoMoves;

        /// <summary>The node the cursor starts on, by ID; only a variant's root has one.</summary>
        public string? FocusStart { get; init; }

        /// <summary>
        /// Where the cursor lands when a move from the frame (the shell's header) comes into the surface, by the move's
        /// name, each a list of targets as a move's is; a move it doesn't name lands on <see cref="FocusStart"/>. Only a
        /// variant's root has it.
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> FocusEnter { get; init; } = NoMoves;

        /// <summary>
        /// Whether a move a region doesn't name goes to the nearest showing region in that direction on screen
        /// (<c>"focus": { "spatial": true }</c>); without it such a move goes nowhere. Only a variant's root has it.
        /// </summary>
        public bool FocusSpatial { get; init; }

        internal static readonly IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> NoMoves = new Dictionary<string, IReadOnlyList<MoveTarget>>();

        /// <summary>The other properties as written, by name.</summary>
        public IReadOnlyDictionary<string, LayoutValue> Properties { get; init; } = new Dictionary<string, LayoutValue>();

        public IReadOnlyList<LayoutNode> Children { get; init; } = Array.Empty<LayoutNode>();

        /// <summary>A list's <c>trailing</c> node, drawn after its items (Home's Full library place); null for any other node.</summary>
        public LayoutNode? Trailing { get; init; }

        /// <summary>This node and every node under it (a list's trailing node too), parents before their children.</summary>
        public List<LayoutNode> DescendantsAndSelf()
        {
            var all = new List<LayoutNode>();
            Collect(this, all);
            return all;
        }

        private static void Collect(LayoutNode node, List<LayoutNode> into)
        {
            into.Add(node);
            for (int i = 0; i < node.Children.Count; i++) Collect(node.Children[i], into);
            if (node.Trailing != null) Collect(node.Trailing, into);
        }

        /// <summary>A property's value as text, or null when it is missing or not text.</summary>
        public string? Text(string property) => Properties.TryGetValue(property, out var v) && v.IsString ? v.Text : null;
    }

    /// <summary>A surface's layout file: the surface it lays out and its variants by name (<c>default</c>, <c>tv</c>).</summary>
    internal sealed record LayoutFile(string File, string Surface, IReadOnlyDictionary<string, LayoutNode> Variants)
    {
        public const string DefaultVariant = "default", TvVariant = "tv";
    }

    /// <summary>A property change a template's visual state makes on one of its nodes.</summary>
    internal sealed record StateChange(string Target, string Property, LayoutValue Value, string Path);

    /// <summary>
    /// A template's visual state (<c>focused</c>, <c>selected</c>, <c>pressed</c>, <c>disabled</c>): the property changes
    /// it makes and the duration token or milliseconds they take.
    /// </summary>
    internal sealed record TemplateState(string Name, string Path, LayoutValue? Duration, IReadOnlyList<StateChange> Changes);

    /// <summary>A component template: its name, its tree of basic primitives and its visual states.</summary>
    internal sealed record TemplateFile(string File, string Name, LayoutNode? Root, IReadOnlyDictionary<string, TemplateState> States);

    /// <summary>
    /// A theme's <c>theme.json</c>: the contract version, the theme it builds on, how the cursor travels inside its lists,
    /// its token sections (section → token
    /// name → value), its templates (name → file, or <see cref="BuiltIn"/> for one drawn by Scarlett's own controls)
    /// and its layouts (surface → file).
    /// </summary>
    internal sealed record ThemeDefinition(string File)
    {
        /// <summary>The value that marks a template as drawn by Scarlett's own controls rather than from a file.</summary>
        public const string BuiltIn = "builtIn";

        public int? ApiVersion { get; init; }
        public string? Base { get; init; }

        /// <summary>How the cursor travels inside the theme's lists that don't say (<c>listCursor</c>); null when it doesn't say either.</summary>
        public string? ListCursor { get; init; }
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, LayoutValue>> Tokens { get; init; } =
            new Dictionary<string, IReadOnlyDictionary<string, LayoutValue>>();
        public IReadOnlyDictionary<string, string> Templates { get; init; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string> Layouts { get; init; } = new Dictionary<string, string>();
    }

    /// <summary>A package's <c>manifest.json</c>, as extension-design.md has it for a theme.</summary>
    internal sealed record PackageManifest(string File)
    {
        public const string ThemeKind = "theme";

        public int? SchemaVersion { get; init; }
        public string? Kind { get; init; }
        public int? ApiVersion { get; init; }
        public string? Id { get; init; }
        public string? Name { get; init; }
        public string? Version { get; init; }

        /// <summary>The theme definition's path inside the package (<c>theme.json</c>).</summary>
        public string? Theme { get; init; }

        /// <summary>The most characters of <see cref="Author"/> and <see cref="Description"/> shown; the rest is cut.</summary>
        public const int MaxAuthorLength = 60, MaxDescriptionLength = 300;

        /// <summary>Who made the theme, as plain text for Settings (<see cref="DisplayText"/>), or null when it doesn't say.</summary>
        public string? Author { get; init; }

        /// <summary>What the theme is, as plain text for Settings (<see cref="DisplayText"/>), or null when it doesn't say.</summary>
        public string? Description { get; init; }

        /// <summary>
        /// Text from a package made fit to show (docs/theme-packages.md, section 1): control characters become spaces,
        /// bidirectional overrides and marks are removed, runs of spaces become one, and the ends are trimmed. Null when
        /// nothing is left.
        /// </summary>
        public static string? DisplayText(string? text)
        {
            if (text == null) return null;
            var kept = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (IsBidiControl(c)) continue;
                char shown = char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c;
                if (shown == ' ' && (kept.Length == 0 || kept[^1] == ' ')) continue;
                kept.Append(shown);
            }
            string result = kept.ToString().TrimEnd();
            return result.Length == 0 ? null : result;
        }

        /// <summary>Cuts display text to at most <paramref name="max"/> characters, never between the halves of a surrogate pair.</summary>
        public static string Cut(string text, int max)
        {
            if (text.Length <= max) return text;
            int end = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
            return text[..end].TrimEnd();
        }

        // Marks and embeddings, overrides and isolates: they can make text read as something else.
        private static bool IsBidiControl(char c) =>
            c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
    }

    /// <summary>One package of a loaded theme's chain: its manifest, its definition and how its files are named in problems.</summary>
    internal sealed record LoadedPackage(PackageManifest Manifest, ThemeDefinition Definition, string Label);

    /// <summary>
    /// A theme with its bases resolved: the layouts, templates and tokens it defines, and from its bases the ones it
    /// doesn't. <see cref="Packages"/> is the chain, the theme first and Scarlett Default last.
    /// </summary>
    internal sealed record LoadedTheme(
        IReadOnlyList<LoadedPackage> Packages,
        IReadOnlyDictionary<string, LayoutFile> Layouts,
        IReadOnlyDictionary<string, TemplateFile> Templates,
        IReadOnlyCollection<string> BuiltInTemplates,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, LayoutValue>> Tokens)
    {
        public string Id => Packages[0].Manifest.Id ?? "";

        /// <summary>
        /// How the cursor travels inside a list that doesn't say: the nearest <c>listCursor</c> in the chain, or
        /// <see cref="LayoutCatalog.Glide"/> when none says.
        /// </summary>
        public string ListCursor { get; init; } = LayoutCatalog.Glide;

        private HashSet<string>? _templateNames;
        private TokenValues? _values;

        /// <summary>
        /// The token values the theme's chain gives (each over its base's, so ending in Scarlett Default's), read once
        /// when first asked: a measure token written where a place goes is resolved from these.
        /// </summary>
        public TokenValues Values => _values ??= TokenValues.From(Tokens);

        /// <summary>Every template name a layout of this theme may use: its own, its bases' and Scarlett's built-in ones.</summary>
        public IReadOnlyCollection<string> TemplateNames
        {
            get
            {
                if (_templateNames != null) return _templateNames;
                var names = new HashSet<string>(Templates.Keys, StringComparer.Ordinal);
                names.UnionWith(BuiltInTemplates);
                names.UnionWith(LayoutCatalog.BuiltInTemplates);
                return _templateNames = names;
            }
        }
    }
}
