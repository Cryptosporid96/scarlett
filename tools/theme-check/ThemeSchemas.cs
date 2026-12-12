using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scarlett.Authoring
{
    /// <summary>
    /// Writes the JSON Schemas for a theme's files (docs/theme-packages.md, "The authoring kit") from
    /// <see cref="LayoutCatalog"/> and the fields <see cref="LayoutParser"/> reads, so editors complete names and flag
    /// unknown ones as an author types. Nothing in them is written by hand for one node type, surface, feed, action, part
    /// or token: a step that adds one to the catalog changes the schemas with it, and a test fails until the files in
    /// docs/theme-schema are written again. The schemas say what an editor can check from one file; the validator still
    /// decides, with the whole theme in hand (which surface a feed belongs to, reachability, a template's name).
    /// What the parser warns about and ignores is left out, so an editor flags it as the validator would.
    /// </summary>
    internal static class ThemeSchemas
    {
        public const string ManifestSchema = "manifest.schema.json", ThemeSchema = "theme.schema.json",
            LayoutSchema = "layout.schema.json", TemplateSchema = "template.schema.json";

        /// <summary>The fields of manifest.json, as <see cref="LayoutParser.ParseManifest(string, string, List{LayoutProblem})"/> reads them.</summary>
        internal static readonly IReadOnlyList<string> ManifestFields = new[] { "schemaVersion", "kind", "apiVersion", "id", "name", "version", "theme", "author", "description" };

        /// <summary>The fields every manifest.json has; the author and description are optional.</summary>
        private static readonly IReadOnlyList<string> RequiredManifestFields = ManifestFields.Take(7).ToArray();

        /// <summary>The fields of theme.json besides its token sections, as the parser reads them.</summary>
        internal static readonly IReadOnlyList<string> ThemeFields = new[] { "apiVersion", "base", "templates", "layouts" };

        /// <summary>The fields of a layout file, as the parser reads them.</summary>
        internal static readonly IReadOnlyList<string> LayoutFields = new[] { "surface", "variants" };

        /// <summary>The fields of a template file, as the parser reads them.</summary>
        internal static readonly IReadOnlyList<string> TemplateFields = new[] { "name", "root", "states" };

        /// <summary>The fields of a visual state, as the parser reads them.</summary>
        internal static readonly IReadOnlyList<string> StateFields = new[] { "duration", "set" };

        /// <summary>The fields of a <c>when</c>, as the parser reads them.</summary>
        internal static readonly IReadOnlyList<string> WhenFields = new[] { "feed", "field", "is", "not" };

        /// <summary>The grid cell and spans a node takes in its parent, whole numbers of at least the value given.</summary>
        internal static readonly IReadOnlyList<(string Name, int Minimum)> CellFields =
            new[] { ("row", 0), ("column", 0), ("rowSpan", 1), ("columnSpan", 1) };

        /// <summary>The sizes a node can be held to, each a number or a measure token.</summary>
        internal static readonly IReadOnlyList<string> SizeFields = new[] { "width", "height", "minWidth", "maxWidth", "minHeight", "maxHeight" };

        /// <summary>A package ID as <see cref="ThemeLoader.IsPackageId"/> accepts it; a test holds the two together.</summary>
        internal const string PackageIdPattern = "^[a-z0-9]+(-[a-z0-9]+)*(\\.[a-z0-9]+(-[a-z0-9]+)*)+$";

        /// <summary>A color literal as <see cref="LayoutValues.TryParseColor"/> reads it.</summary>
        internal const string ColorPattern = "^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$";

        /// <summary>A star length as <see cref="LayoutValues.TryParseStar"/> reads it.</summary>
        internal const string StarPattern = "^([0-9]+(\\.[0-9]+)?)?\\*$";

        private const string Draft = "http://json-schema.org/draft-07/schema#";

        /// <summary>Every schema by its file name, as the files in docs/theme-schema hold them.</summary>
        public static IReadOnlyList<(string File, string Json)> All() => new[]
        {
            (ManifestSchema, Write(Manifest())),
            (ThemeSchema, Write(Theme())),
            (LayoutSchema, Write(Layout())),
            (TemplateSchema, Write(Template())),
        };

        private static string Write(JsonObject schema) =>
            schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";

        // ── The four files ───────────────────────────────────────────────────

        private static JsonObject Manifest()
        {
            var properties = new JsonObject();
            foreach (var field in ManifestFields)
            {
                properties[field] = field switch
                {
                    "schemaVersion" => Const(LayoutLimits.SchemaVersion, "The manifest format. This Scarlett reads 1."),
                    "kind" => Const(PackageManifest.ThemeKind, "What the package is."),
                    "apiVersion" => ApiVersion("The theme contract the package is written for."),
                    "id" => PackageId("The theme's ID: a lowercase reverse-DNS name, such as \"example.midnight\"."),
                    "name" => NonEmptyText("The theme's name, shown in Settings."),
                    "version" => NonEmptyText("The theme's version, such as \"1.0.0\"."),
                    "theme" => PackagePath("The theme definition's path in the package, usually \"theme.json\"."),
                    "author" => ShownText($"Who made the theme, shown in Settings. At most {PackageManifest.MaxAuthorLength} characters.", PackageManifest.MaxAuthorLength),
                    "description" => ShownText($"What the theme is, shown on its page in Settings. At most {PackageManifest.MaxDescriptionLength} characters.", PackageManifest.MaxDescriptionLength),
                    _ => throw new InvalidOperationException("No schema for the manifest field " + field),
                };
            }
            return FileSchema("Scarlett theme manifest", "manifest.json at the root of a Scarlett theme package.", properties, RequiredManifestFields);
        }

        private static JsonObject Theme()
        {
            var properties = new JsonObject();
            foreach (var field in ThemeFields)
            {
                properties[field] = field switch
                {
                    "apiVersion" => ApiVersion("The theme contract the definition is written for."),
                    "base" => PackageId($"The theme this one builds on, inheriting what it doesn't define. Left out, it is \"{ThemeLoader.DefaultId}\"."),
                    "templates" => Templates(),
                    "layouts" => Layouts(),
                    _ => throw new InvalidOperationException("No schema for the theme.json field " + field),
                };
            }
            foreach (var (section, kind) in LayoutCatalog.TokenSections)
            {
                var tokens = new JsonObject();
                foreach (var (name, tokenKind) in LayoutCatalog.Tokens)
                    if (tokenKind == kind) tokens[name] = TokenValue(kind);
                properties[section] = new JsonObject
                {
                    ["description"] = $"The theme's {Describe(kind)} tokens, by name.",
                    ["type"] = "object",
                    ["properties"] = tokens,
                    ["additionalProperties"] = false,
                };
            }
            return FileSchema("Scarlett theme definition", "theme.json: the theme's tokens and the files of its templates and layouts.", properties, new[] { "apiVersion" });
        }

        private static JsonObject Layout()
        {
            var variants = new JsonObject();
            foreach (var variant in LayoutCatalog.Variants) variants[variant] = Ref("node");
            var properties = new JsonObject();
            foreach (var field in LayoutFields)
            {
                properties[field] = field switch
                {
                    "surface" => Words("The surface the file lays out.", LayoutCatalog.Surfaces.Keys),
                    "variants" => new JsonObject
                    {
                        ["description"] = "The layout's variants by name, each a tree of nodes: \"default\", and \"tv\" for a living-room PC.",
                        ["type"] = "object",
                        ["properties"] = variants,
                        ["required"] = JsonList(LayoutFile.DefaultVariant),
                        ["additionalProperties"] = false,
                    },
                    _ => throw new InvalidOperationException("No schema for the layout field " + field),
                };
            }
            var schema = FileSchema("Scarlett theme layout", "A layout file: one surface's variants, each a tree of nodes.", properties, LayoutFields);
            schema["definitions"] = Definitions(template: false);
            return schema;
        }

        private static JsonObject Template()
        {
            var states = new JsonObject();
            foreach (var state in LayoutCatalog.States) states[state] = Ref("state");
            var properties = new JsonObject();
            foreach (var field in TemplateFields)
            {
                properties[field] = field switch
                {
                    "name" => NonEmptyText("The name theme.json and layouts give the template, such as \"game-card\"."),
                    "root" => Ref("node"),
                    "states" => new JsonObject
                    {
                        ["description"] = "Changes the template makes to its own nodes in a visual state, applied in the order " +
                            string.Join(", ", LayoutCatalog.States) + ".",
                        ["type"] = "object",
                        ["properties"] = states,
                        ["additionalProperties"] = false,
                    },
                    _ => throw new InvalidOperationException("No schema for the template field " + field),
                };
            }
            var schema = FileSchema("Scarlett theme template", "A component template: a tree of basic primitives drawn for one item, and its visual states.",
                properties, new[] { "name", "root" });
            var definitions = Definitions(template: true);
            var changes = new JsonObject();
            foreach (var property in LayoutCatalog.StateProperties.OrderBy(p => p, StringComparer.Ordinal))
                changes[property] = new JsonObject { ["type"] = JsonList("string", "number", "boolean") };
            var stateProperties = new JsonObject();
            foreach (var field in StateFields)
            {
                stateProperties[field] = field switch
                {
                    "duration" => Ref("duration"),
                    "set" => new JsonObject
                    {
                        ["description"] = "The template's nodes by their \"id\", each with the properties the state changes.",
                        ["type"] = "object",
                        ["additionalProperties"] = new JsonObject { ["type"] = "object", ["properties"] = changes, ["additionalProperties"] = false },
                    },
                    _ => throw new InvalidOperationException("No schema for the state field " + field),
                };
            }
            definitions["state"] = new JsonObject { ["type"] = "object", ["properties"] = stateProperties, ["additionalProperties"] = false };
            schema["definitions"] = definitions;
            return schema;
        }

        /// <summary>
        /// A file's schema: its fields, led by the <c>$schema</c> field the parser skips, so an author can point an editor
        /// at the schema from the file itself.
        /// </summary>
        private static JsonObject FileSchema(string title, string description, JsonObject properties, IEnumerable<string> required)
        {
            var fields = new JsonObject
            {
                [LayoutParser.SchemaKey] = new JsonObject { ["description"] = "The schema an editor checks this file with. Scarlett ignores it.", ["type"] = "string" },
            };
            foreach (var name in properties.Select(p => p.Key).ToList())
            {
                var value = properties[name];
                properties.Remove(name);
                fields[name] = value;
            }
            return new JsonObject
            {
                ["$schema"] = Draft,
                ["title"] = title,
                ["description"] = description,
                ["type"] = "object",
                ["properties"] = fields,
                ["required"] = JsonList(required.ToArray()),
                ["additionalProperties"] = false,
            };
        }

        private static JsonObject Templates()
        {
            var builtIn = new JsonObject();
            foreach (var name in LayoutCatalog.BuiltInTemplates)
                builtIn[name] = new JsonObject
                {
                    ["anyOf"] = JsonList(Const(ThemeDefinition.BuiltIn, "Drawn by Scarlett's own control."), PackagePath("The template's file in the package.")),
                };
            return new JsonObject
            {
                ["description"] = $"The theme's templates by name: the file each is in, or \"{ThemeDefinition.BuiltIn}\" for one Scarlett draws.",
                ["type"] = "object",
                ["properties"] = builtIn,
                ["additionalProperties"] = new JsonObject
                {
                    ["allOf"] = JsonList(PackagePath("The template's file in the package."),
                        new JsonObject { ["not"] = new JsonObject { ["const"] = ThemeDefinition.BuiltIn } }),
                },
            };
        }

        private static JsonObject Layouts()
        {
            var surfaces = new JsonObject();
            foreach (var surface in LayoutCatalog.Surfaces.Keys) surfaces[surface] = PackagePath($"The file that lays out {surface}.");
            return new JsonObject
            {
                ["description"] = "The theme's layouts by the surface each lays out.",
                ["type"] = "object",
                ["properties"] = surfaces,
                ["additionalProperties"] = false,
            };
        }

        // ── Nodes ────────────────────────────────────────────────────────────

        /// <summary>
        /// The node and everything a node's values refer to. A template's nodes are its basic primitives only, and choose no
        /// cursor start; a layout's are every node type.
        /// </summary>
        private static JsonObject Definitions(bool template)
        {
            var types = LayoutCatalog.NodeTypes.Values.Where(t => !template || t.Kind == NodeKind.Basic).ToList();
            var branches = new JsonArray();
            foreach (var type in types) branches.Add(NodeBranch(type, template));
            var definitions = new JsonObject
            {
                ["node"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = CommonFields(types, template),
                    ["required"] = JsonList(LayoutNode.TypeKey),
                    ["allOf"] = branches,
                },
                ["when"] = When(),
                ["target"] = new JsonObject
                {
                    ["anyOf"] = JsonList(
                        new JsonObject { ["description"] = "A node by its \"id\".", ["type"] = "string" },
                        new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject { [LayoutNode.IdKey] = new JsonObject { ["type"] = "string" }, [LayoutNode.WhenKey] = Ref("when") },
                            ["required"] = JsonList(LayoutNode.IdKey),
                            ["additionalProperties"] = false,
                        }),
                },
                ["move"] = new JsonObject
                {
                    ["description"] = "Where the move goes: a node by its \"id\", one with a \"when\", or a list of them tried in order.",
                    ["anyOf"] = JsonList(Ref("target"), new JsonObject { ["type"] = "array", ["items"] = Ref("target"), ["minItems"] = 1 }),
                },
            };
            if (!template) definitions["focus"] = Focus();

            definitions["feed"] = Owned("A feed of the surface.", LayoutCatalog.Surfaces.Values.SelectMany(s => s.Feeds.Select(f => (f, s.Id))));
            definitions["action"] = Owned("An action of the surface.", LayoutCatalog.Surfaces.Values.SelectMany(s => s.Actions.Select(a => (a.Id, s.Id))));
            if (!template)
                definitions["part"] = Owned("A part of the surface.",
                    LayoutCatalog.Surfaces.Values.SelectMany(s => s.Parts.Values.Where(p => !p.Later).Select(p => (p.Name, s.Id))));
            definitions["template"] = new JsonObject
            {
                ["description"] = "A template's name: one of the theme's own or a built-in one.",
                ["anyOf"] = JsonList(new JsonObject { ["enum"] = JsonList(LayoutCatalog.BuiltInTemplates.ToArray()) }, new JsonObject { ["type"] = "string" }),
            };
            definitions["field"] = Words("A field of the item a template is drawn for.", LayoutCatalog.ItemFieldKinds.Keys);
            definitions["number"] = NumberOrToken(TokenKind.Measure, "A number of pixels, or a measure token.");
            definitions["typeSize"] = NumberOrToken(TokenKind.TypeSize, "A font size in pixels, or a type token.");
            definitions["radius"] = NumberOrToken(TokenKind.Radius, "A corner radius in pixels, or a radius token.");
            definitions["duration"] = NumberOrToken(TokenKind.Duration, "A duration in milliseconds, or a duration token.");
            definitions["color"] = new JsonObject
            {
                ["description"] = "A color: \"#RRGGBB\", \"#AARRGGBB\" or a color token.",
                ["anyOf"] = JsonList(new JsonObject { ["type"] = "string", ["pattern"] = ColorPattern }, TokenNames(TokenKind.Color)),
            };
            definitions["length"] = new JsonObject
            {
                ["description"] = "A grid length: \"auto\", a share such as \"*\" or \"2*\", a number of pixels, or a measure token.",
                ["anyOf"] = JsonList(new JsonObject { ["const"] = "auto" }, new JsonObject { ["type"] = "string", ["pattern"] = StarPattern }, Ref("number")),
            };
            definitions["lengths"] = new JsonObject { ["type"] = "array", ["items"] = Ref("length") };
            definitions["thickness"] = new JsonObject
            {
                ["description"] = "A margin: one value for every side, or a list of two (sides, then top and bottom) or four (left, top, right, bottom).",
                ["anyOf"] = JsonList(Ref("number"), Sides(2), Sides(4)),
            };
            return definitions;
        }

        /// <summary>
        /// The fields a node can have whatever its type, as the parser reads them itself: its type, ID, place, <c>when</c>
        /// and moves, and where its type allows them its children, a list's trailing node and a variant root's cursor
        /// start. Which of them a type takes is its branch's to say.
        /// </summary>
        private static JsonObject CommonFields(IEnumerable<NodeTypeSpec> types, bool template)
        {
            var fields = new JsonObject { [LayoutNode.TypeKey] = Words("The node's type.", types.Select(t => t.Type)) };
            fields[LayoutNode.IdKey] = new JsonObject { ["description"] = "The node's ID, unique in its variant or template.", ["type"] = "string" };
            foreach (var (name, minimum) in CellFields) fields[name] = new JsonObject { ["type"] = "integer", ["minimum"] = minimum };
            fields["align"] = Words("Where the node sits on both axes.", LayoutCatalog.Alignments);
            fields["alignX"] = Words("Where the node sits across.", LayoutCatalog.HorizontalAlignments);
            fields["alignY"] = Words("Where the node sits down.", LayoutCatalog.VerticalAlignments);
            fields[LayoutNode.MarginKey] = Ref("thickness");
            foreach (var name in SizeFields) fields[name] = Ref("number");
            fields[LayoutNode.WhenKey] = Ref("when");
            foreach (var move in LayoutNode.MoveNames) fields[move] = Ref("move");
            if (!template) fields[LayoutNode.FocusKey] = Ref("focus");
            fields[LayoutNode.ChildrenKey] = new JsonObject { ["type"] = "array", ["items"] = Ref("node") };
            fields[LayoutNode.TrailingKey] = Ref("node");
            return fields;
        }

        /// <summary>
        /// What a node of one type takes: its own properties and, for a part or a template node, the name it places, with
        /// the names of every field it may have, so an editor flags any other.
        /// </summary>
        private static JsonObject NodeBranch(NodeTypeSpec spec, bool template)
        {
            var properties = new JsonObject();
            if (spec.Kind == NodeKind.Part) properties[LayoutNode.NameKey] = Ref("part");
            else if (spec.Type == "template") properties[LayoutNode.NameKey] = Ref("template");
            foreach (var (name, value) in OwnProperties(spec)) properties[name] = value;
            if (spec.Kind == NodeKind.Part)
                foreach (var part in LayoutCatalog.Surfaces.Values.SelectMany(s => s.Parts.Values).Where(p => !p.Later))
                    foreach (var parameter in part.Parameters.Values)
                        properties[parameter.Name] = Value(parameter);

            var names = new List<string> { LayoutNode.TypeKey, LayoutNode.IdKey };
            names.AddRange(CellFields.Select(c => c.Name));
            names.AddRange(new[] { "align", "alignX", "alignY", LayoutNode.MarginKey });
            names.AddRange(SizeFields);
            names.Add(LayoutNode.WhenKey);
            names.AddRange(LayoutNode.MoveNames);
            if (!template) names.Add(LayoutNode.FocusKey);
            if (spec.HoldsChildren) names.Add(LayoutNode.ChildrenKey);
            if (spec.Type == "list") names.Add(LayoutNode.TrailingKey);
            foreach (var (name, _) in properties) if (!names.Contains(name)) names.Add(name);

            var then = new JsonObject();
            if (properties.Count > 0) then["properties"] = properties;
            then["propertyNames"] = new JsonObject { ["enum"] = JsonList(names.ToArray()) };
            return new JsonObject
            {
                ["if"] = new JsonObject
                {
                    ["properties"] = new JsonObject { [LayoutNode.TypeKey] = new JsonObject { ["const"] = spec.Type } },
                    ["required"] = JsonList(LayoutNode.TypeKey),
                },
                ["then"] = then,
            };
        }

        /// <summary>
        /// A node type's own properties. A type that is available only on some surfaces for now takes only the properties
        /// those surfaces allow, and where every one of them allows a single value, only that value. A carousel's
        /// availability holds only for Home's own row (<see cref="LayoutCatalog.IsHomeRow"/>, which needs the layout's
        /// surface and the node's feed together); any other carousel takes every property, so the schema leaves them all
        /// open and the validator checks the row.
        /// </summary>
        private static IEnumerable<(string Name, JsonNode Value)> OwnProperties(NodeTypeSpec spec)
        {
            foreach (var property in spec.Properties.Values)
            {
                if (spec.Availability == null || spec.Type == "carousel")
                {
                    yield return (property.Name, Value(property));
                    continue;
                }
                var allowed = spec.Availability.Values.Where(v => v.ContainsKey(property.Name)).Select(v => v[property.Name]).ToList();
                if (allowed.Count == 0) continue;
                if (allowed.Any(v => v == null))
                    yield return (property.Name, Value(property));
                else
                {
                    var only = allowed.Select(v => v!).Distinct(StringComparer.Ordinal).ToArray();
                    yield return (property.Name, only.Length == 1 ? new JsonObject { ["const"] = only[0] } : new JsonObject { ["enum"] = JsonList(only) });
                }
            }
        }

        /// <summary>What a property's value may be, by its kind.</summary>
        private static JsonNode Value(PropertySpec property) => property.Kind switch
        {
            PropertyKind.Feed => Ref("feed"),
            PropertyKind.Action => Ref("action"),
            PropertyKind.Template => Ref("template"),
            PropertyKind.Number => Ref("number"),
            PropertyKind.Length => Ref("length"),
            PropertyKind.Lengths => Ref("lengths"),
            PropertyKind.Thickness => Ref("thickness"),
            PropertyKind.Color => Ref("color"),
            PropertyKind.TypeSize => Ref("typeSize"),
            PropertyKind.Radius => Ref("radius"),
            PropertyKind.Duration => Ref("duration"),
            PropertyKind.Word => new JsonObject { ["enum"] = JsonList(property.Words!.ToArray()) },
            PropertyKind.Words => new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["enum"] = JsonList(property.Words!.ToArray()) },
                ["uniqueItems"] = true,
            },
            PropertyKind.Field => Ref("field"),
            PropertyKind.Text => new JsonObject { ["type"] = "string" },
            _ => throw new InvalidOperationException("No schema for the property kind " + property.Kind),
        };

        private static JsonObject When()
        {
            var properties = new JsonObject();
            foreach (var field in WhenFields)
            {
                properties[field] = field switch
                {
                    "feed" => Ref("feed"),
                    "field" => Ref("field"),
                    "is" => new JsonObject { ["description"] = "The value compared with; left out, any value that isn't empty, false or zero.", ["type"] = JsonList("string", "number", "boolean", "null") },
                    "not" => new JsonObject { ["description"] = "Shows the node while the comparison is false instead.", ["type"] = "boolean" },
                    _ => throw new InvalidOperationException("No schema for the when field " + field),
                };
            }
            // A feed whose value is one of a few words compares with one of them.
            var words = new JsonArray();
            foreach (var (feed, values) in LayoutCatalog.FeedWords)
                words.Add(new JsonObject
                {
                    ["if"] = new JsonObject { ["properties"] = new JsonObject { ["feed"] = new JsonObject { ["const"] = feed } }, ["required"] = JsonList("feed") },
                    ["then"] = new JsonObject
                    {
                        ["properties"] = new JsonObject
                        {
                            ["is"] = new JsonObject { ["anyOf"] = JsonList(new JsonObject { ["enum"] = JsonList(values.ToArray()) }, new JsonObject { ["type"] = JsonList("number", "boolean", "null") }) },
                        },
                    },
                });
            var when = new JsonObject
            {
                ["description"] = "Shows the node only while a feed (or, in a template, a field of the item) has a value, or the one given in \"is\".",
                ["type"] = "object",
                ["properties"] = properties,
                ["additionalProperties"] = false,
                ["oneOf"] = JsonList(new JsonObject { ["required"] = JsonList("feed") }, new JsonObject { ["required"] = JsonList("field") }),
            };
            if (words.Count > 0) when["allOf"] = words;
            return when;
        }

        private static JsonObject Focus()
        {
            var enter = new JsonObject();
            foreach (var move in LayoutNode.MoveNames) enter[move] = Ref("move");
            return new JsonObject
            {
                ["description"] = "On a variant's root: the node the cursor starts on, where it lands coming in from the frame, by move, " +
                    "and whether a move a node doesn't name goes to the nearest node on screen that way.",
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["start"] = new JsonObject { ["type"] = "string" },
                    ["enter"] = new JsonObject { ["type"] = "object", ["properties"] = enter, ["additionalProperties"] = false },
                    ["spatial"] = new JsonObject { ["type"] = "boolean" },
                },
                ["additionalProperties"] = false,
            };
        }

        // ── Values ───────────────────────────────────────────────────────────

        /// <summary>
        /// Names that belong to a surface, each listed once, with the surfaces it belongs to as the description editors show
        /// beside it. The validator checks the name belongs to the layout's own surface.
        /// </summary>
        private static JsonObject Owned(string description, IEnumerable<(string Name, string Surface)> names)
        {
            var owners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var (name, surface) in names)
            {
                if (!owners.TryGetValue(name, out var list))
                {
                    owners[name] = list = new List<string>();
                    order.Add(name);
                }
                if (!list.Contains(surface)) list.Add(surface);
            }
            return new JsonObject
            {
                ["description"] = description,
                ["enum"] = JsonList(order.ToArray()),
                ["enumDescriptions"] = JsonList(order.Select(n => "On " + string.Join(", ", owners[n]) + ".").ToArray()),
            };
        }

        private static JsonObject NumberOrToken(TokenKind kind, string description) => new()
        {
            ["description"] = description,
            ["anyOf"] = JsonList(new JsonObject { ["type"] = "number", ["minimum"] = 0 }, TokenNames(kind)),
        };

        private static JsonObject TokenNames(TokenKind kind) =>
            new() { ["enum"] = JsonList(LayoutCatalog.Tokens.Where(t => t.Value == kind).Select(t => t.Key).ToArray()) };

        private static JsonObject TokenValue(TokenKind kind) => kind == TokenKind.Color
            ? new JsonObject { ["type"] = "string", ["pattern"] = ColorPattern }
            : new JsonObject { ["type"] = "number", ["minimum"] = 0 };

        private static JsonObject Sides(int count) =>
            new() { ["type"] = "array", ["items"] = Ref("number"), ["minItems"] = count, ["maxItems"] = count };

        private static JsonObject PackageId(string description) =>
            new() { ["description"] = description, ["type"] = "string", ["pattern"] = PackageIdPattern };

        private static JsonObject PackagePath(string description) =>
            new() { ["description"] = description + " Relative, with forward slashes.", ["type"] = "string", ["minLength"] = 1 };

        private static JsonObject ShownText(string description, int maxLength) =>
            new() { ["description"] = description, ["type"] = "string", ["maxLength"] = maxLength };

        private static JsonObject NonEmptyText(string description) =>
            new() { ["description"] = description, ["type"] = "string", ["pattern"] = "\\S" };

        /// <summary>The theme contract versions this Scarlett reads; a newer one needs a newer Scarlett.</summary>
        private static JsonObject ApiVersion(string description) => new()
        {
            ["description"] = description,
            ["type"] = "integer",
            ["minimum"] = LayoutLimits.MinApiVersion,
            ["maximum"] = LayoutLimits.ApiVersion,
        };

        private static JsonObject Const(int value, string description) => new() { ["description"] = description, ["const"] = value };

        private static JsonObject Const(string value, string description) => new() { ["description"] = description, ["const"] = value };

        private static JsonObject Words(string description, IEnumerable<string> values) =>
            new() { ["description"] = description, ["enum"] = JsonList(values.ToArray()) };

        private static JsonObject Ref(string definition) => new() { ["$ref"] = "#/definitions/" + definition };

        private static JsonArray JsonList(params string[] values)
        {
            var array = new JsonArray();
            foreach (var value in values) array.Add(value);
            return array;
        }

        private static JsonArray JsonList(params JsonNode[] nodes)
        {
            var array = new JsonArray();
            foreach (var node in nodes) array.Add(node);
            return array;
        }

        private static string Describe(TokenKind kind) => kind switch
        {
            TokenKind.Color => "color",
            TokenKind.TypeSize => "type size",
            TokenKind.Radius => "radius",
            TokenKind.Duration => "duration",
            _ => "measure",
        };
    }
}
