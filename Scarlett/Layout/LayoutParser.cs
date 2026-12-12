using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Scarlett.Layout
{
    /// <summary>
    /// Reads a theme package's JSON files (layouts, templates, <c>theme.json</c> and <c>manifest.json</c>) into the
    /// model with <see cref="JsonDocument"/>, by hand, so nothing is deserialized by reflection. It never throws on bad
    /// input: it returns what it could read and adds a problem, with the file and the JSON path, for everything else.
    /// File size and JSON depth are bounded while reading (<see cref="LayoutLimits"/>).
    /// </summary>
    internal static class LayoutParser
    {
        /// <summary>
        /// The field an author adds at the top of a file to point an editor at its schema (docs/theme-schema). Scarlett
        /// reads nothing from it, so it is skipped without a word in every kind of file.
        /// </summary>
        public const string SchemaKey = "$schema";

        public static LayoutFile? ParseLayout(string file, string json, List<LayoutProblem> problems) =>
            ParseLayout(file, Encoding.UTF8.GetBytes(json), problems);

        public static LayoutFile? ParseLayout(string file, byte[] utf8, List<LayoutProblem> problems) =>
            Read(file, utf8, problems, root =>
            {
                if (!IsObject(root, file, "$", "A layout file", problems)) return null;
                string? surface = null;
                var variants = new Dictionary<string, LayoutNode>(StringComparer.Ordinal);
                bool sawVariants = false;
                foreach (var p in Properties(root, file, "$", problems))
                {
                    string path = "$." + p.Name;
                    switch (p.Name)
                    {
                        case "surface":
                            surface = String(p.Value, file, path, problems);
                            break;
                        case SchemaKey:
                            break;
                        case "variants":
                            sawVariants = true;
                            if (!IsObject(p.Value, file, path, "\"variants\"", problems)) break;
                            foreach (var v in Properties(p.Value, file, path, problems))
                                if (ParseNode(v.Value, file, path + "." + v.Name, problems) is { } node) variants[v.Name] = node;
                            break;
                        default:
                            problems.Add(LayoutProblem.Warning(file, path,
                                $"\"{p.Name}\" isn't a field of a layout file, so it is ignored. A layout has \"surface\" and \"variants\"."));
                            break;
                    }
                }
                if (surface == null)
                    problems.Add(LayoutProblem.Error(file, "$.surface", "The layout doesn't say which surface it lays out. Add \"surface\", for example \"home\"."));
                if (!sawVariants)
                    problems.Add(LayoutProblem.Error(file, "$.variants", "The layout has no \"variants\". Add one named \"default\"."));
                return surface == null ? null : new LayoutFile(file, surface, variants);
            });

        public static TemplateFile? ParseTemplate(string file, string json, List<LayoutProblem> problems) =>
            ParseTemplate(file, Encoding.UTF8.GetBytes(json), problems);

        public static TemplateFile? ParseTemplate(string file, byte[] utf8, List<LayoutProblem> problems) =>
            Read(file, utf8, problems, root =>
            {
                if (!IsObject(root, file, "$", "A template file", problems)) return null;
                string? name = null;
                LayoutNode? tree = null;
                var states = new Dictionary<string, TemplateState>(StringComparer.Ordinal);
                foreach (var p in Properties(root, file, "$", problems))
                {
                    string path = "$." + p.Name;
                    switch (p.Name)
                    {
                        case "name":
                            name = String(p.Value, file, path, problems);
                            break;
                        case "root":
                            tree = ParseNode(p.Value, file, path, problems);
                            break;
                        case SchemaKey:
                            break;
                        case "states":
                            if (!IsObject(p.Value, file, path, "\"states\"", problems)) break;
                            foreach (var s in Properties(p.Value, file, path, problems))
                                if (ParseState(s.Name, s.Value, file, path + "." + s.Name, problems) is { } state) states[s.Name] = state;
                            break;
                        default:
                            problems.Add(LayoutProblem.Warning(file, path,
                                $"\"{p.Name}\" isn't a field of a template file, so it is ignored. A template has \"name\", \"root\" and \"states\"."));
                            break;
                    }
                }
                if (name == null)
                    problems.Add(LayoutProblem.Error(file, "$.name", "The template has no \"name\". Add the name layouts use for it, for example \"game-card\"."));
                if (tree == null)
                    problems.Add(LayoutProblem.Error(file, "$.root", "The template has no \"root\" node. Add one, for example a \"stack\"."));
                return name == null ? null : new TemplateFile(file, name, tree, states);
            });

        public static ThemeDefinition? ParseTheme(string file, string json, List<LayoutProblem> problems) =>
            ParseTheme(file, Encoding.UTF8.GetBytes(json), problems);

        public static ThemeDefinition? ParseTheme(string file, byte[] utf8, List<LayoutProblem> problems) =>
            Read(file, utf8, problems, root =>
            {
                if (!IsObject(root, file, "$", "theme.json", problems)) return null;
                int? api = null;
                string? baseId = null, listCursor = null;
                var tokens = new Dictionary<string, IReadOnlyDictionary<string, LayoutValue>>(StringComparer.Ordinal);
                var templates = new Dictionary<string, string>(StringComparer.Ordinal);
                var layouts = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in Properties(root, file, "$", problems))
                {
                    string path = "$." + p.Name;
                    switch (p.Name)
                    {
                        case "apiVersion":
                            api = Int(p.Value, file, path, problems, minimum: 1);
                            break;
                        case "base":
                            baseId = String(p.Value, file, path, problems);
                            break;
                        case "listCursor":
                            listCursor = String(p.Value, file, path, problems);
                            break;
                        case "templates":
                            StringMap(p.Value, file, path, templates, problems);
                            break;
                        case "layouts":
                            StringMap(p.Value, file, path, layouts, problems);
                            break;
                        case SchemaKey:
                            break;
                        default:
                            // Every other object is a token section; the validator says which sections and names it knows.
                            if (p.Value.ValueKind == JsonValueKind.Object)
                            {
                                var section = new Dictionary<string, LayoutValue>(StringComparer.Ordinal);
                                foreach (var t in Properties(p.Value, file, path, problems)) section[t.Name] = Value(t.Value);
                                tokens[p.Name] = section;
                            }
                            else
                            {
                                problems.Add(LayoutProblem.Warning(file, path,
                                    $"\"{p.Name}\" isn't something this version of Scarlett reads from theme.json, so it is ignored."));
                            }
                            break;
                    }
                }
                return new ThemeDefinition(file) { ApiVersion = api, Base = baseId, ListCursor = listCursor, Tokens = tokens, Templates = templates, Layouts = layouts };
            });

        public static PackageManifest? ParseManifest(string file, string json, List<LayoutProblem> problems) =>
            ParseManifest(file, Encoding.UTF8.GetBytes(json), problems);

        public static PackageManifest? ParseManifest(string file, byte[] utf8, List<LayoutProblem> problems) =>
            Read(file, utf8, problems, root =>
            {
                if (!IsObject(root, file, "$", "manifest.json", problems)) return null;
                var manifest = new PackageManifest(file);
                foreach (var p in Properties(root, file, "$", problems))
                {
                    string path = "$." + p.Name;
                    manifest = p.Name switch
                    {
                        "schemaVersion" => manifest with { SchemaVersion = Int(p.Value, file, path, problems, minimum: 1) },
                        "kind" => manifest with { Kind = String(p.Value, file, path, problems) },
                        "apiVersion" => manifest with { ApiVersion = Int(p.Value, file, path, problems, minimum: 1) },
                        "id" => manifest with { Id = String(p.Value, file, path, problems) },
                        "name" => manifest with { Name = String(p.Value, file, path, problems) },
                        "version" => manifest with { Version = String(p.Value, file, path, problems) },
                        "theme" => manifest with { Theme = String(p.Value, file, path, problems) },
                        "author" => manifest with { Author = DisplayText(p.Value, file, path, PackageManifest.MaxAuthorLength, problems) },
                        "description" => manifest with { Description = DisplayText(p.Value, file, path, PackageManifest.MaxDescriptionLength, problems) },
                        SchemaKey => manifest,
                        _ => Ignored(manifest, file, path, p.Name, problems),
                    };
                }
                return manifest;
            });

        /// <summary>
        /// Text that is only shown (a manifest's author and description): never an error, since nothing depends on it. Text
        /// of another kind is ignored and text longer than <paramref name="max"/> characters is cut, each with a warning.
        /// </summary>
        private static string? DisplayText(JsonElement e, string file, string path, int max, List<LayoutProblem> problems)
        {
            if (e.ValueKind != JsonValueKind.String)
            {
                problems.Add(LayoutProblem.Warning(file, path, $"This must be text, not {Kind(e)}, so it is ignored."));
                return null;
            }
            string? text = PackageManifest.DisplayText(e.GetString());
            if (text == null || text.Length <= max) return text;
            problems.Add(LayoutProblem.Warning(file, path, $"This is longer than {max} characters, so Settings shows only the first {max}."));
            return PackageManifest.Cut(text, max);
        }

        private static PackageManifest Ignored(PackageManifest manifest, string file, string path, string name, List<LayoutProblem> problems)
        {
            problems.Add(LayoutProblem.Warning(file, path, $"\"{name}\" isn't a field of a theme's manifest.json, so it is ignored."));
            return manifest;
        }

        // ── Nodes ────────────────────────────────────────────────────────────

        /// <summary>Reads one node and its children; null when it isn't an object or has no type.</summary>
        internal static LayoutNode? ParseNode(JsonElement e, string file, string path, List<LayoutProblem> problems)
        {
            if (!IsObject(e, file, path, "A node", problems)) return null;
            string? type = null, id = null, name = null, focusStart = null;
            IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> focusEnter = LayoutNode.NoMoves;
            bool focusSpatial = false;
            LayoutWhen? when = null;
            var placement = new NodePlacement();
            var moves = new Dictionary<string, IReadOnlyList<MoveTarget>>(StringComparer.Ordinal);
            var properties = new Dictionary<string, LayoutValue>(StringComparer.Ordinal);
            var children = new List<LayoutNode>();
            LayoutNode? trailing = null;

            foreach (var p in Properties(e, file, path, problems))
            {
                string at = path + "." + p.Name;
                switch (p.Name)
                {
                    case LayoutNode.TypeKey: type = String(p.Value, file, at, problems); break;
                    case LayoutNode.IdKey: id = String(p.Value, file, at, problems); break;
                    case LayoutNode.NameKey: name = String(p.Value, file, at, problems); break;
                    case "row": placement = placement with { Row = Int(p.Value, file, at, problems, minimum: 0) }; break;
                    case "column": placement = placement with { Column = Int(p.Value, file, at, problems, minimum: 0) }; break;
                    case "rowSpan": placement = placement with { RowSpan = Int(p.Value, file, at, problems, minimum: 1) }; break;
                    case "columnSpan": placement = placement with { ColumnSpan = Int(p.Value, file, at, problems, minimum: 1) }; break;
                    case "align": placement = placement with { Align = String(p.Value, file, at, problems) }; break;
                    case "alignX": placement = placement with { AlignX = String(p.Value, file, at, problems) }; break;
                    case "alignY": placement = placement with { AlignY = String(p.Value, file, at, problems) }; break;
                    case LayoutNode.MarginKey: placement = placement with { Margin = Value(p.Value) }; break;
                    case "width": placement = placement with { Width = Value(p.Value) }; break;
                    case "height": placement = placement with { Height = Value(p.Value) }; break;
                    case "minWidth": placement = placement with { MinWidth = Value(p.Value) }; break;
                    case "maxWidth": placement = placement with { MaxWidth = Value(p.Value) }; break;
                    case "minHeight": placement = placement with { MinHeight = Value(p.Value) }; break;
                    case "maxHeight": placement = placement with { MaxHeight = Value(p.Value) }; break;
                    case LayoutNode.WhenKey: when = ParseWhen(p.Value, file, at, problems); break;
                    case "up" or "down" or "left" or "right" or "back":
                        if (ParseMove(p.Value, file, at, problems) is { } targets) moves[p.Name] = targets;
                        break;
                    case LayoutNode.FocusKey:
                        (focusStart, focusEnter, focusSpatial) = ParseFocus(p.Value, file, at, problems);
                        break;
                    case LayoutNode.TrailingKey:
                        trailing = ParseNode(p.Value, file, at, problems);
                        break;
                    case LayoutNode.ChildrenKey:
                        if (p.Value.ValueKind != JsonValueKind.Array)
                        {
                            problems.Add(LayoutProblem.Error(file, at, $"\"children\" must be a list of nodes, not {Kind(p.Value)}."));
                            break;
                        }
                        int i = 0;
                        foreach (var child in p.Value.EnumerateArray())
                        {
                            if (ParseNode(child, file, $"{at}[{i}]", problems) is { } node) children.Add(node);
                            i++;
                        }
                        break;
                    default:
                        properties[p.Name] = Value(p.Value);
                        break;
                }
            }

            if (type == null)
            {
                problems.Add(LayoutProblem.Error(file, path + ".type",
                    "The node has no \"type\", so it and everything under it is left out. Add one, for example \"stack\"."));
                return null;
            }
            return new LayoutNode(type, file, path)
            {
                Id = id,
                Name = name,
                Placement = placement,
                When = when,
                Moves = moves,
                FocusStart = focusStart,
                FocusEnter = focusEnter,
                FocusSpatial = focusSpatial,
                Properties = properties,
                Children = children,
                Trailing = trailing,
            };
        }

        private static LayoutWhen? ParseWhen(JsonElement e, string file, string path, List<LayoutProblem> problems)
        {
            if (!IsObject(e, file, path, "\"when\"", problems)) return null;
            string? feed = null, field = null;
            LayoutValue? @is = null;
            bool not = false;
            foreach (var p in Properties(e, file, path, problems))
            {
                string at = path + "." + p.Name;
                switch (p.Name)
                {
                    case "feed":
                        feed = String(p.Value, file, at, problems);
                        break;
                    case "field":
                        field = String(p.Value, file, at, problems);
                        break;
                    case "is":
                        if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                            problems.Add(LayoutProblem.Error(file, at, "\"is\" compares with one value: text, a number, true or false."));
                        else
                            @is = Value(p.Value);
                        break;
                    case "not":
                        if (p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) not = p.Value.GetBoolean();
                        else problems.Add(LayoutProblem.Error(file, at, $"\"not\" is true or false, not {Kind(p.Value)}."));
                        break;
                    default:
                        problems.Add(LayoutProblem.Warning(file, at,
                            $"\"{p.Name}\" isn't part of a \"when\", so it is ignored. A \"when\" has a \"feed\" (or, in a template, a \"field\"), optionally the value it \"is\", and \"not\"."));
                        break;
                }
            }
            if (feed != null && field != null)
            {
                problems.Add(LayoutProblem.Error(file, path, "A \"when\" compares one thing: give a \"feed\" or a \"field\", not both."));
                return null;
            }
            if (feed == null && field == null)
            {
                problems.Add(LayoutProblem.Error(file, path + ".feed", "The \"when\" doesn't name a \"feed\" to compare, so the node always shows."));
                return null;
            }
            return new LayoutWhen(feed, @is, path) { Field = field, Not = not };
        }

        /// <summary>
        /// A named move: one target, or a list of them tried in order. A target is a node's ID, or an object with the
        /// ID and a <c>when</c> the move asks of the surface's feeds (<c>{ "id": "buttons", "when": { "feed": "home.on-game" } }</c>).
        /// </summary>
        private static IReadOnlyList<MoveTarget>? ParseMove(JsonElement e, string file, string path, List<LayoutProblem> problems)
        {
            if (e.ValueKind != JsonValueKind.Array)
                return ParseTarget(e, file, path, problems) is { } single ? new[] { single } : null;
            var targets = new List<MoveTarget>();
            int i = 0;
            foreach (var item in e.EnumerateArray())
            {
                if (ParseTarget(item, file, $"{path}[{i}]", problems) is { } target) targets.Add(target);
                i++;
            }
            if (targets.Count > 0) return targets;
            if (i == 0) problems.Add(LayoutProblem.Error(file, path, "The move's list is empty. Name at least one node by its \"id\"."));
            return null;
        }

        private static MoveTarget? ParseTarget(JsonElement e, string file, string path, List<LayoutProblem> problems)
        {
            if (e.ValueKind == JsonValueKind.String) return new MoveTarget(e.GetString()!);
            if (e.ValueKind != JsonValueKind.Object)
            {
                problems.Add(LayoutProblem.Error(file, path,
                    $"A move names a node by its \"id\" as text, or as {{ \"id\": ..., \"when\": ... }}, or a list of them to try in order, not {Kind(e)}."));
                return null;
            }
            string? id = null;
            LayoutWhen? when = null;
            foreach (var p in Properties(e, file, path, problems))
            {
                string at = path + "." + p.Name;
                switch (p.Name)
                {
                    case LayoutNode.IdKey: id = String(p.Value, file, at, problems); break;
                    case LayoutNode.WhenKey: when = ParseWhen(p.Value, file, at, problems); break;
                    default:
                        problems.Add(LayoutProblem.Warning(file, at,
                            $"\"{p.Name}\" isn't part of a move's target, so it is ignored. A target has \"id\" and, optionally, \"when\"."));
                        break;
                }
            }
            if (id != null) return new MoveTarget(id, when);
            problems.Add(LayoutProblem.Error(file, path + ".id", "The move's target doesn't name a node. Add its \"id\"."));
            return null;
        }

        /// <summary>
        /// A variant's <c>focus</c>: the node the cursor starts on, where it lands coming in from the frame, by move, and
        /// whether a move a region doesn't name goes to the nearest region on screen in that direction.
        /// </summary>
        private static (string? Start, IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Enter, bool Spatial) ParseFocus(JsonElement e, string file,
            string path, List<LayoutProblem> problems)
        {
            if (!IsObject(e, file, path, "\"focus\"", problems)) return (null, LayoutNode.NoMoves, false);
            string? start = null;
            Dictionary<string, IReadOnlyList<MoveTarget>>? enter = null;
            bool spatial = false;
            foreach (var p in Properties(e, file, path, problems))
            {
                string at = path + "." + p.Name;
                switch (p.Name)
                {
                    case "start":
                        start = String(p.Value, file, at, problems);
                        break;
                    case "enter":
                        if (!IsObject(p.Value, file, at, "\"enter\"", problems)) break;
                        enter = new Dictionary<string, IReadOnlyList<MoveTarget>>(StringComparer.Ordinal);
                        foreach (var m in Properties(p.Value, file, at, problems))
                            if (ParseMove(m.Value, file, at + "." + m.Name, problems) is { } targets) enter[m.Name] = targets;
                        break;
                    case "spatial":
                        if (p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) spatial = p.Value.GetBoolean();
                        else problems.Add(LayoutProblem.Error(file, at, $"\"spatial\" is true or false, not {Kind(p.Value)}."));
                        break;
                    default:
                        problems.Add(LayoutProblem.Warning(file, at,
                            $"\"{p.Name}\" isn't part of \"focus\", so it is ignored. \"focus\" has \"start\", the node the cursor starts on, \"enter\", where it lands coming in from the frame, and \"spatial\", whether a move a region doesn't name goes to the nearest region in that direction."));
                        break;
                }
            }
            return (start, enter ?? LayoutNode.NoMoves, spatial);
        }

        private static TemplateState? ParseState(string name, JsonElement e, string file, string path, List<LayoutProblem> problems)
        {
            if (!IsObject(e, file, path, "A visual state", problems)) return null;
            LayoutValue? duration = null;
            var changes = new List<StateChange>();
            foreach (var p in Properties(e, file, path, problems))
            {
                string at = path + "." + p.Name;
                switch (p.Name)
                {
                    case "duration":
                        duration = Value(p.Value);
                        break;
                    case "set":
                        if (!IsObject(p.Value, file, at, "\"set\"", problems)) break;
                        foreach (var target in Properties(p.Value, file, at, problems))
                        {
                            string targetPath = at + "." + target.Name;
                            if (!IsObject(target.Value, file, targetPath, "A state's changes to a node", problems)) continue;
                            foreach (var change in Properties(target.Value, file, targetPath, problems))
                                changes.Add(new StateChange(target.Name, change.Name, Value(change.Value), targetPath + "." + change.Name));
                        }
                        break;
                    default:
                        problems.Add(LayoutProblem.Warning(file, at,
                            $"\"{p.Name}\" isn't part of a visual state, so it is ignored. A state has \"duration\" and \"set\"."));
                        break;
                }
            }
            return new TemplateState(name, path, duration, changes);
        }

        // ── Reading and values ───────────────────────────────────────────────

        /// <summary>Opens the document within the size and depth bounds and hands its root to <paramref name="read"/>.</summary>
        private static T? Read<T>(string file, byte[] utf8, List<LayoutProblem> problems, Func<JsonElement, T?> read) where T : class
        {
            if (utf8.Length > LayoutLimits.MaxFileBytes)
            {
                problems.Add(LayoutProblem.Error(file, "$",
                    $"The file is {utf8.Length:N0} bytes; a theme's files may be at most {LayoutLimits.MaxFileBytes:N0} bytes. Split it or make it smaller."));
                return null;
            }
            // A byte order mark is allowed at the start of a UTF-8 file; the reader itself doesn't skip it.
            var bytes = utf8.AsMemory();
            if (bytes.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF) bytes = bytes[3..];
            try
            {
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = LayoutLimits.MaxJsonDepth });
                return read(document.RootElement);
            }
            catch (JsonException e)
            {
                string where = e.LineNumber is long line ? $" near line {line + 1}" : "";
                problems.Add(LayoutProblem.Error(file, string.IsNullOrEmpty(e.Path) ? "$" : e.Path,
                    $"The file can't be read as JSON{where}, or it nests deeper than {LayoutLimits.MaxJsonDepth} levels. Fix the JSON and try again."));
                return null;
            }
        }

        /// <summary>An object's properties; a name that appears twice is reported, and the later one is used.</summary>
        private static IEnumerable<JsonProperty> Properties(JsonElement e, string file, string path, List<LayoutProblem> problems)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject())
            {
                if (!seen.Add(p.Name))
                    problems.Add(LayoutProblem.Error(file, path + "." + p.Name, $"\"{p.Name}\" appears twice here. Keep one; the later one is used."));
                yield return p;
            }
        }

        private static bool IsObject(JsonElement e, string file, string path, string what, List<LayoutProblem> problems)
        {
            if (e.ValueKind == JsonValueKind.Object) return true;
            problems.Add(LayoutProblem.Error(file, path, $"{what} must be a JSON object, not {Kind(e)}."));
            return false;
        }

        private static string? String(JsonElement e, string file, string path, List<LayoutProblem> problems)
        {
            if (e.ValueKind == JsonValueKind.String) return e.GetString();
            problems.Add(LayoutProblem.Error(file, path, $"This must be text, not {Kind(e)}."));
            return null;
        }

        private static int? Int(JsonElement e, string file, string path, List<LayoutProblem> problems, int minimum)
        {
            if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int value) && value >= minimum) return value;
            problems.Add(LayoutProblem.Error(file, path, $"This must be a whole number of at least {minimum}, not {Kind(e)}."));
            return null;
        }

        private static void StringMap(JsonElement e, string file, string path, Dictionary<string, string> into, List<LayoutProblem> problems)
        {
            if (!IsObject(e, file, path, $"\"{path[2..]}\"", problems)) return;
            foreach (var p in Properties(e, file, path, problems))
                if (String(p.Value, file, path + "." + p.Name, problems) is { } text) into[p.Name] = text;
        }

        /// <summary>Copies a JSON value into the model. Depth is already bounded by the reader.</summary>
        internal static LayoutValue Value(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => LayoutValue.Of(e.GetString()!),
            JsonValueKind.Number => e.TryGetDouble(out double number) ? LayoutValue.Of(number) : LayoutValue.Null,
            JsonValueKind.True => LayoutValue.Of(true),
            JsonValueKind.False => LayoutValue.Of(false),
            JsonValueKind.Array => LayoutValue.ListOf(Items(e)),
            JsonValueKind.Object => LayoutValue.ObjectOf(Fields(e)),
            _ => LayoutValue.Null,
        };

        private static List<LayoutValue> Items(JsonElement e)
        {
            var items = new List<LayoutValue>(e.GetArrayLength());
            foreach (var item in e.EnumerateArray()) items.Add(Value(item));
            return items;
        }

        /// <summary>An object's fields; a name given twice keeps its later value (the parser reports it where it reads objects itself).</summary>
        private static Dictionary<string, LayoutValue> Fields(JsonElement e)
        {
            var fields = new Dictionary<string, LayoutValue>(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject()) fields[p.Name] = Value(p.Value);
            return fields;
        }

        /// <summary>What kind of JSON value this is, as a message says it.</summary>
        private static string Kind(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object => "an object",
            JsonValueKind.Array => "a list",
            JsonValueKind.String => "text",
            JsonValueKind.Number => "the number " + e.GetRawText(),
            JsonValueKind.True or JsonValueKind.False => e.GetRawText(),
            _ => "null",
        };
    }
}
