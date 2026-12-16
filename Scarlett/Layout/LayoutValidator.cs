using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Layout
{
    /// <summary>
    /// Checks a theme's layouts, templates and token sections against <see cref="LayoutCatalog"/> before anything is
    /// built from them (docs/layout-renderer.md, "Loading and validating a package"). Errors stop a layout from being
    /// used; warnings don't, so a newer optional field doesn't break an older Scarlett. Controller reachability is
    /// checked here from the named moves only (each variant is walked from <c>focus.start</c>); a spatial variant's walk
    /// needs the screen laid out, so it is done once the variant is drawn (<see cref="LayoutGeometry"/>).
    /// </summary>
    internal static class LayoutValidator
    {
        /// <summary>Checks everything a loaded theme will use: its definitions, every layout and every template.</summary>
        public static List<LayoutProblem> Validate(LoadedTheme theme)
        {
            var problems = new List<LayoutProblem>();
            foreach (var package in theme.Packages) ValidateDefinition(package.Definition, problems);
            // A theme for a newer Scarlett names things this one doesn't know; calling each one unknown would mislead.
            if (problems.Any(p => p.NeedsNewerScarlett)) return problems;
            var templates = theme.TemplateNames;
            var fromJson = new HashSet<string>(theme.Templates.Keys, StringComparer.Ordinal);
            foreach (var layout in theme.Layouts.Values) problems.AddRange(ValidateLayout(layout, templates, fromJson, theme.Templates));
            foreach (var template in theme.Templates.Values) problems.AddRange(ValidateTemplate(template, templates, fromJson));
            CheckContrast(theme, problems);
            return problems;
        }

        // ── Contrast ─────────────────────────────────────────────────────────

        /// <summary>
        /// The color tokens the contrast check reads when no package in the chain sets them: Scarlett Default's compiled
        /// values (Theming/Palette.cs), as ARGB.
        /// </summary>
        private static readonly IReadOnlyDictionary<string, uint> CompiledColors = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["background"] = 0xFF0A0A0A,
            ["surface"] = 0xFF1C1C1C,
            ["surfaceRaised"] = 0xFF282828,
            ["text"] = 0xFFFFFFFF,
            ["textSecondary"] = 0xFFC5C5C5,
            ["focusRing"] = 0xFFFFFFFF,
        };

        /// <summary>
        /// The pairs of color tokens that must stay readable, with the least contrast each needs (docs/theme-packages.md,
        /// "New validator checks"): Settings, the Themes page and every row are drawn with them, so a theme that fails
        /// one could hide the way back.
        /// </summary>
        internal static readonly IReadOnlyList<(string Foreground, string Background, double Minimum)> ContrastPairs = new[]
        {
            ("text", "background", 4.5), ("text", "surface", 4.5), ("text", "surfaceRaised", 4.5),
            ("textSecondary", "background", 3.0), ("textSecondary", "surface", 3.0), ("textSecondary", "surfaceRaised", 3.0),
            ("focusRing", "background", 3.0),
        };

        /// <summary>
        /// Checks the contrast between the color tokens as merged with the bases. A pair below its minimum is reported at
        /// the theme.json nearest the theme that sets one of the two.
        /// </summary>
        private static void CheckContrast(LoadedTheme theme, List<LayoutProblem> problems)
        {
            theme.Tokens.TryGetValue("colors", out var colors);
            uint Color(string name) =>
                colors != null && colors.TryGetValue(name, out var value) && value.IsString && LayoutValues.TryParseColor(value.Text, out uint argb)
                    ? argb
                    : CompiledColors[name];

            foreach (var (foreground, background, minimum) in ContrastPairs)
            {
                double ratio = Contrast(Color(foreground), Color(background));
                if (ratio >= minimum) continue;
                string file = theme.Packages[0].Definition.File, path = "$.colors." + foreground;
                foreach (var package in theme.Packages)
                {
                    if (!package.Definition.Tokens.TryGetValue("colors", out var own)) continue;
                    if (own.ContainsKey(foreground)) { (file, path) = (package.Definition.File, "$.colors." + foreground); break; }
                    if (own.ContainsKey(background)) { (file, path) = (package.Definition.File, "$.colors." + background); break; }
                }
                problems.Add(LayoutProblem.Error(file, path,
                    $"\"{foreground}\" on \"{background}\" has a contrast of {Math.Floor(ratio * 100) / 100:0.##}:1, and it needs at least {minimum:0.#}:1 so Settings and the way back from a theme stay readable. Make one lighter or the other darker."));
            }
        }

        /// <summary>
        /// The contrast ratio between two colors as WCAG 2 measures it. A foreground that isn't opaque is drawn over the
        /// background first, and a background that isn't opaque over black, as the window behind is.
        /// </summary>
        internal static double Contrast(uint foreground, uint background)
        {
            uint back = Over(background, 0xFF000000);
            uint front = Over(foreground, back);
            double a = Luminance(front), b = Luminance(back);
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        private static uint Over(uint top, uint bottom)
        {
            double alpha = (top >> 24) / 255.0;
            uint Mix(int shift) => (uint)Math.Round(((top >> shift) & 0xFF) * alpha + ((bottom >> shift) & 0xFF) * (1 - alpha));
            return 0xFF000000 | Mix(16) << 16 | Mix(8) << 8 | Mix(0);
        }

        private static double Luminance(uint argb)
        {
            static double Channel(uint value)
            {
                double c = value / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel((argb >> 16) & 0xFF) + 0.7152 * Channel((argb >> 8) & 0xFF) + 0.0722 * Channel(argb & 0xFF);
        }

        // ── theme.json ───────────────────────────────────────────────────────

        /// <summary>Checks a theme.json: its version, its token sections and what its templates and layouts name.</summary>
        public static void ValidateDefinition(ThemeDefinition definition, List<LayoutProblem> problems)
        {
            string file = definition.File;
            if (definition.ApiVersion is not int api)
                problems.Add(LayoutProblem.Error(file, "$.apiVersion", $"theme.json doesn't say which theme API it is written for. Add \"apiVersion\": {LayoutLimits.ApiVersion}."));
            else if (api > LayoutLimits.ApiVersion)
                problems.Add(LayoutProblem.NeedsNewer(file, "$.apiVersion", $"This theme needs a newer Scarlett: it is written for theme API version {api}, and this Scarlett reads up to {LayoutLimits.ApiVersion}."));
            else if (api < LayoutLimits.MinApiVersion)
                problems.Add(LayoutProblem.Error(file, "$.apiVersion", $"This Scarlett reads {ThemeLoader.ApiVersions}, not {api}."));

            if (definition.ListCursor is string listCursor && !Contains(LayoutCatalog.ListCursors, listCursor))
                problems.Add(LayoutProblem.Error(file, "$.listCursor",
                    $"\"{listCursor}\" isn't one of {List(LayoutCatalog.ListCursors)}: how the cursor travels inside a list that doesn't say."));

            foreach (var (section, tokens) in definition.Tokens)
            {
                string sectionPath = "$." + section;
                if (!LayoutCatalog.TokenSections.TryGetValue(section, out var kind))
                {
                    problems.Add(LayoutProblem.Warning(file, sectionPath,
                        $"\"{section}\" isn't a token section this version of Scarlett reads, so it is ignored. The sections are {List(LayoutCatalog.TokenSections.Keys)}."));
                    continue;
                }
                foreach (var (name, value) in tokens)
                {
                    string path = sectionPath + "." + name;
                    if (!LayoutCatalog.Tokens.TryGetValue(name, out var tokenKind) || tokenKind != kind)
                    {
                        problems.Add(LayoutProblem.Error(file, path, $"\"{name}\" isn't a {Describe(kind)} token.{Hint(name, kind)}"));
                        continue;
                    }
                    bool fits = kind == TokenKind.Color ? value.IsString && LayoutValues.TryParseColor(value.Text, out _) : value.IsNumber && value.Number >= 0;
                    if (!fits)
                        problems.Add(LayoutProblem.Error(file, path, kind == TokenKind.Color
                            ? $"A color token's value is \"#RRGGBB\" or \"#AARRGGBB\", not {value.Describe()}."
                            : $"A {Describe(kind)} token's value is a number of zero or more, not {value.Describe()}."));
                }
            }

            foreach (var (name, source) in definition.Templates)
            {
                if (source == ThemeDefinition.BuiltIn && !Contains(LayoutCatalog.BuiltInTemplates, name))
                    problems.Add(LayoutProblem.Error(file, "$.templates." + name,
                        $"Scarlett has no built-in template named \"{name}\". The built-in ones are {List(LayoutCatalog.BuiltInTemplates)}; give a file for any other."));
            }

            foreach (var surface in definition.Layouts.Keys)
            {
                if (!LayoutCatalog.Surfaces.ContainsKey(surface))
                    problems.Add(LayoutProblem.Error(file, "$.layouts." + surface,
                        $"\"{surface}\" isn't a surface a theme can lay out. The surfaces are {List(LayoutCatalog.Surfaces.Keys)}."));
            }
        }

        // ── Layouts ──────────────────────────────────────────────────────────

        /// <summary>
        /// Checks one layout file against the catalog, with the template names the theme has. <paramref name="fromJson"/>
        /// are the ones defined in JSON, which generic nodes can draw; the others are built in and drawn only by
        /// Scarlett's own controls (none, when it is left out). <paramref name="files"/> are those templates themselves, so the
        /// fields a template reads are checked against the items of the feed a list, a carousel or a template node draws it
        /// for (none checked, when it is left out).
        /// </summary>
        public static List<LayoutProblem> ValidateLayout(LayoutFile layout, IReadOnlyCollection<string> templates, IReadOnlyCollection<string>? fromJson = null,
            IReadOnlyDictionary<string, TemplateFile>? files = null)
        {
            var problems = new List<LayoutProblem>();
            if (!LayoutCatalog.Surfaces.TryGetValue(layout.Surface, out var surface))
            {
                problems.Add(LayoutProblem.Error(layout.File, "$.surface",
                    $"\"{layout.Surface}\" isn't a surface a theme can lay out. The surfaces are {List(LayoutCatalog.Surfaces.Keys)}."));
                return problems;
            }
            if (!layout.Variants.ContainsKey(LayoutFile.DefaultVariant))
                problems.Add(LayoutProblem.Error(layout.File, "$.variants",
                    "The layout has no \"default\" variant. Every layout needs one; \"tv\" is optional and used on a living-room PC."));

            foreach (var (name, root) in layout.Variants)
            {
                if (!Contains(LayoutCatalog.Variants, name))
                    problems.Add(LayoutProblem.Warning(layout.File, "$.variants." + name,
                        $"This Scarlett doesn't know the variant \"{name}\", so it is never used. The variants are {List(LayoutCatalog.Variants)}."));
                var context = new Context(layout.File, surface, templates, fromJson, false, problems) { Files = files };
                CheckTree(root, context, LayoutLimits.MaxLayoutNodes, "variant");
                CheckFocus(root, context);
            }
            return problems;
        }

        // ── Templates ────────────────────────────────────────────────────────

        /// <summary>
        /// Checks a template: a tree of basic primitives within the template limits, bound to item fields, and visual
        /// states that change properties of its own nodes. A template is drawn on any surface, so its feeds and actions
        /// are checked against every surface's.
        /// </summary>
        public static List<LayoutProblem> ValidateTemplate(TemplateFile template, IReadOnlyCollection<string> templates, IReadOnlyCollection<string>? fromJson = null)
        {
            var problems = new List<LayoutProblem>();
            if (template.Root == null) return problems;
            var context = new Context(template.File, null, templates, fromJson, true, problems);
            CheckTree(template.Root, context, LayoutLimits.MaxTemplateNodes, "template");
            if (template.Root.FocusStart != null || template.Root.FocusSpatial)
                problems.Add(LayoutProblem.Warning(template.File, template.Root.Path + ".focus",
                    "A template doesn't choose where the cursor starts; the layout that places it does. \"focus\" is ignored here."));

            var byId = new Dictionary<string, LayoutNode>(StringComparer.Ordinal);
            foreach (var node in template.Root.DescendantsAndSelf())
                if (node.Id != null) byId.TryAdd(node.Id, node);
            foreach (var state in template.States.Values)
            {
                if (!Contains(LayoutCatalog.States, state.Name))
                    problems.Add(LayoutProblem.Warning(template.File, state.Path,
                        $"This Scarlett doesn't know the state \"{state.Name}\", so it never applies. The states are {List(LayoutCatalog.States)}."));
                if (state.Duration != null)
                    CheckValue(state.Duration, PropertyKind.Duration, null, state.Path + ".duration", context);
                foreach (var change in state.Changes)
                {
                    if (!byId.TryGetValue(change.Target, out var target))
                    {
                        problems.Add(LayoutProblem.Error(template.File, change.Path,
                            $"No node in this template has the id \"{change.Target}\". A state changes the template's own nodes, by their \"id\"."));
                        continue;
                    }
                    if (!LayoutCatalog.NodeTypes.TryGetValue(target.Type, out var spec)) continue;
                    if (!spec.Properties.TryGetValue(change.Property, out var property))
                    {
                        problems.Add(LayoutProblem.Warning(template.File, change.Path,
                            $"A \"{target.Type}\" has no property \"{change.Property}\", so the change is ignored.{Known(spec)}"));
                        continue;
                    }
                    if (!LayoutCatalog.StateProperties.Contains(change.Property))
                    {
                        problems.Add(LayoutProblem.Warning(template.File, change.Path,
                            $"A state doesn't change \"{change.Property}\" yet, so the change is ignored. A state changes {List(LayoutCatalog.StateProperties.OrderBy(p => p, StringComparer.Ordinal))}."));
                        continue;
                    }
                    CheckValue(change.Value, property.Kind, property.Words, change.Path, context);
                }
            }
            return problems;
        }

        // ── The tree ─────────────────────────────────────────────────────────

        /// <summary>What a tree is checked against, and where its problems go.</summary>
        private sealed record Context(string File, SurfaceSpec? Surface, IReadOnlyCollection<string> Templates, IReadOnlyCollection<string>? FromJson,
            bool InTemplate, List<LayoutProblem> Problems)
        {
            /// <summary>The theme's templates from JSON, to check the fields they read against the items they are drawn for.</summary>
            public IReadOnlyDictionary<string, TemplateFile>? Files { get; init; }

            /// <summary>Whether a template is drawn by Scarlett's own control, so a generic node can't draw it.</summary>
            public bool IsBuiltIn(string template) => FromJson == null || !Contains(FromJson, template);

            public void Error(string path, string message) => Problems.Add(LayoutProblem.Error(File, path, message));

            public void Warning(string path, string message) => Problems.Add(LayoutProblem.Warning(File, path, message));
        }

        private static void CheckTree(LayoutNode root, Context context, int maxNodes, string what)
        {
            var ids = new Dictionary<string, LayoutNode>(StringComparer.Ordinal);
            int count = 0;
            bool tooDeep = false, tooMany = false;

            void Walk(LayoutNode node, int depth, string? insideRegion)
            {
                count++;
                if (count > maxNodes && !tooMany)
                {
                    tooMany = true;
                    context.Error(node.Path, $"A {what} may have at most {maxNodes} nodes; this one has more. Use fewer, or a template for repeated pieces.");
                }
                if (depth > LayoutLimits.MaxNodeDepth && !tooDeep)
                {
                    tooDeep = true;
                    context.Error(node.Path, $"Nodes may nest at most {LayoutLimits.MaxNodeDepth} deep; this one is {depth} deep. Flatten the tree.");
                }
                if (node.Id != null)
                {
                    if (ids.TryGetValue(node.Id, out var first))
                        context.Error(node.Path + ".id", $"The id \"{node.Id}\" is already used at {first.Path}. Each id must be unique in a {what}.");
                    else
                        ids[node.Id] = node;
                }
                CheckNode(node, context, depth == 1);

                bool region = IsRegion(node, context);
                if (region && insideRegion != null)
                    context.Error(node.Path + ".type", context.InTemplate
                        ? $"A template can't hold a \"{node.Type}\" yet: the cursor moves between the layout's regions, not inside an item. Place it in the layout."
                        : $"A \"{node.Type}\" takes the cursor, and it is inside {insideRegion}, which takes it already. Place it beside that, not in it.");
                string? inside = insideRegion ?? (region ? $"the \"{node.Type}\" at {node.Path}" : null);
                foreach (var child in node.Children) Walk(child, depth + 1, inside);
                // A list's trailing node is drawn inside the list's region.
                if (node.Trailing != null) Walk(node.Trailing, depth + 1, inside ?? $"the list at {node.Path}");
            }

            // Inside a template everything is part of the item the region draws, so no node there takes the cursor itself.
            Walk(root, 1, context.InTemplate ? "a template" : null);
        }

        private static void CheckNode(LayoutNode node, Context context, bool isRoot)
        {
            if (!LayoutCatalog.NodeTypes.TryGetValue(node.Type, out var spec))
            {
                context.Error(node.Path + ".type", $"\"{node.Type}\" isn't a node type.{Suggest(node.Type, LayoutCatalog.NodeTypes.Keys)} The types are {List(LayoutCatalog.NodeTypes.Keys)}.");
                return;
            }
            if (context.InTemplate && spec.Kind != NodeKind.Basic)
                context.Error(node.Path + ".type",
                    $"A template is built from basic primitives, and \"{node.Type}\" isn't one. Use {List(LayoutCatalog.NodeTypes.Values.Where(t => t.Kind == NodeKind.Basic).Select(t => t.Type))}.");

            IReadOnlyDictionary<string, PropertySpec> properties = spec.Properties;
            if (spec.Kind == NodeKind.Part) properties = CheckPart(node, context);
            else if (node.Type == "template") CheckTemplateName(node, context);
            else if (node.Name != null)
                context.Warning(node.Path + ".name", $"\"name\" is for a part or a template; a \"{node.Type}\" ignores it.");

            if (node.Children.Count > 0 && !spec.HoldsChildren)
                context.Error(node.Path + ".children",
                    $"A \"{node.Type}\" can't hold children. Put them in a \"grid\", \"stack\" or \"layer\" beside it, or in a template it draws.");

            if ((node.FocusStart != null || node.FocusEnter.Count > 0 || node.FocusSpatial) && !isRoot)
                context.Warning(node.Path + ".focus", "Only a variant's root says where the cursor starts and lands, so this \"focus\" is ignored.");

            if (node.When != null) CheckWhen(node.When, context);
            if (node.Trailing != null && node.Type != "list")
                context.Warning(node.Path + ".trailing", $"Only a \"list\" has a \"trailing\" node; a \"{node.Type}\" ignores it.");

            CheckPlacement(node, context);
            if (spec.Availability != null && !context.InTemplate && !IsDrawnCarousel(node, context)) CheckAvailability(node, spec, context);

            foreach (var (name, value) in node.Properties)
            {
                string path = node.Path + "." + name;
                if (!properties.TryGetValue(name, out var property))
                {
                    context.Warning(path, $"A \"{node.Type}\" has no property \"{name}\", so it is ignored.{Known(spec, properties)}");
                    continue;
                }
                CheckValue(value, property.Kind, property.Words, path, context);
            }
            CheckGeneric(node, context);
        }

        /// <summary>
        /// Checks what a generic node binds makes sense together: what a text shows, that an image shows art and never a
        /// file, that a template node and a list have items to draw and a template drawn from JSON to draw them with, that
        /// a scroll holds one child, and that a tab strip drawn as blades isn't given a dot it wouldn't draw.
        /// </summary>
        private static void CheckGeneric(LayoutNode node, Context context)
        {
            string? feed = node.Text("feed"), field = node.Text("field");
            switch (node.Type)
            {
                case "text":
                    if (node.Properties.ContainsKey("text") && (feed != null || field != null))
                        context.Error(node.Path, "A text shows one thing: its own \"text\", a \"feed\"'s value, or an item's \"field\". Keep one.");
                    else if (feed != null && field == null && Shape(feed, context) is FeedShape.Items or FeedShape.Item)
                        context.Error(node.Path + ".feed", $"\"{feed}\" gives {Describe(Shape(feed, context))}, which a text can't show as it is. Show one of its fields with \"field\", such as \"title\".");
                    CheckField(node, field, ItemFieldKind.Text, feed, context);
                    break;
                case "image":
                    if (node.Properties.ContainsKey("source"))
                        context.Error(node.Path + ".source", "A layout can't name a picture's file. Show an item's art with \"field\", such as \"art.cover\".");
                    if (field == null)
                        context.Error(node.Path + ".field", $"An image shows an item's art. Name which with \"field\": {List(ArtFields())}.");
                    CheckField(node, field, ItemFieldKind.Art, feed, context);
                    break;
                case "template":
                    string? data = node.Text("data");
                    if (data == null && !context.InTemplate)
                        context.Error(node.Path + ".data", "A template is drawn for one item. Name a feed of one item with \"data\", such as \"home.hero\".");
                    else if (data != null && Known(data, context) && Shape(data, context) != FeedShape.Item)
                        context.Error(node.Path + ".data", $"A template is drawn for one item, and \"{data}\" gives {Describe(Shape(data, context))}. Use a feed of one item, such as \"home.hero\".");
                    else if (data != null && !context.InTemplate && Known(data, context))
                        CheckTemplateFields(node, "name", node.Name, data, context);
                    if (node.Name != null && Contains(context.Templates, node.Name) && context.IsBuiltIn(node.Name))
                        context.Error(node.Path + ".name", $"\"{node.Name}\" is drawn by Scarlett's own control, so a template node can't place it. Define a template of your own in theme.json's \"templates\".");
                    break;
                case "list":
                    string? items = node.Text("items"), selected = node.Text("selected"), itemTemplate = node.Text("itemTemplate");
                    if (items == null)
                        context.Error(node.Path + ".items", "A list draws a feed of items. Name it with \"items\", such as \"home.games\".");
                    else if (Known(items, context) && Shape(items, context) != FeedShape.Items)
                        context.Error(node.Path + ".items", $"A list draws a feed of items, and \"{items}\" gives {Describe(Shape(items, context))}.");
                    if (selected != null && Known(selected, context) && Shape(selected, context) != FeedShape.Index)
                        context.Error(node.Path + ".selected", $"\"selected\" is the place picked in the list, and \"{selected}\" gives {Describe(Shape(selected, context))}.");
                    if (itemTemplate == null)
                        context.Error(node.Path + ".itemTemplate", "A list draws each item with a template. Name it with \"itemTemplate\".");
                    else if (Contains(context.Templates, itemTemplate) && context.IsBuiltIn(itemTemplate))
                        context.Error(node.Path + ".itemTemplate", $"\"{itemTemplate}\" is drawn by Scarlett's own control, so a list can't draw its items with it. Define a template of your own in theme.json's \"templates\".");
                    if (items != null && Known(items, context) && Shape(items, context) == FeedShape.Items)
                    {
                        CheckTemplateFields(node, "itemTemplate", itemTemplate, items, context);
                        CheckItemActions(node, items, context);
                    }
                    break;
                case "carousel" when IsDrawnCarousel(node, context):
                    CheckCarousel(node, context);
                    break;
                case "tabStrip":
                    if (node.Text("style") == LayoutCatalog.TabBlades && node.Properties.ContainsKey("dot"))
                        context.Warning(node.Path + ".dot", "A tab strip drawn as blades has no dot: the open tab's panel shows which tab is open. Leave \"dot\" out.");
                    break;
                case "scroll":
                    if (node.Children.Count > 1)
                        context.Error(node.Path + ".children", $"A scroll holds one child, and this one has {node.Children.Count}. Put them in a \"stack\" inside it.");
                    break;
            }
        }

        /// <summary>
        /// A carousel the renderer draws from a template: any carousel that isn't Home's own row (on Home, on
        /// <c>home.games</c>: <see cref="LayoutCatalog.IsHomeRow"/>), which keeps the values its Availability gives.
        /// </summary>
        private static bool IsDrawnCarousel(LayoutNode node, Context context) =>
            node.Type == "carousel" && context.Surface != null && !LayoutCatalog.IsHomeRow(context.Surface.Id, node.Text("items"));

        /// <summary>
        /// Checks a carousel the renderer draws: a feed of games of its surface to draw, the place picked in it, and a
        /// template from JSON for its tiles. Its actions are checked as every node's are, against the surface's own.
        /// </summary>
        private static void CheckCarousel(LayoutNode node, Context context)
        {
            string? items = node.Text("items"), selected = node.Text("selected"), tile = node.Text("tile");
            bool drawable = false;
            if (items == null)
                context.Error(node.Path + ".items", $"A carousel draws a feed of items. Name it with \"items\".{ItemFeedHint(context)}");
            else if (Known(items, context) && (Shape(items, context) != FeedShape.Items || LayoutCatalog.ItemsOf(items) == null))
                context.Error(node.Path + ".items", $"A carousel draws a feed of items, and \"{items}\" isn't one.{ItemFeedHint(context)}");
            else
                drawable = Known(items, context);
            if (selected != null && Known(selected, context) && Shape(selected, context) != FeedShape.Index)
                context.Error(node.Path + ".selected", $"\"selected\" is the place picked in the carousel, and \"{selected}\" gives {Describe(Shape(selected, context))}.");
            if (tile == null)
                context.Error(node.Path + ".tile", "A carousel draws each game with a template. Name it with \"tile\".");
            else if (Contains(context.Templates, tile) && context.IsBuiltIn(tile))
                context.Error(node.Path + ".tile", $"\"{tile}\" is drawn by Scarlett's own control, so a carousel can't draw its tiles with it. Define a template of your own in theme.json's \"templates\".");
            if (node.Properties.ContainsKey("focusScale"))
                context.Error(node.Path + ".focusScale", "Only Home's own row grows its picked tile for now. Leave \"focusScale\" out, or show the pick with the template's \"focused\" state.");
            if (node.Properties.ContainsKey("tileAlign"))
                context.Error(node.Path + ".tileAlign", "Only Home's own row can set \"tileAlign\".");
            if (drawable)
            {
                CheckTemplateFields(node, "tile", tile, items!, context);
                CheckItemActions(node, items!, context);
            }
        }

        /// <summary>The feeds of items a carousel on this surface could draw, or that it has none.</summary>
        private static string ItemFeedHint(Context context)
        {
            var own = new List<string>();
            foreach (var feed in context.Surface!.Feeds)
                if (Shape(feed, context) == FeedShape.Items && LayoutCatalog.ItemsOf(feed) != null) own.Add(feed);
            own.Sort(StringComparer.Ordinal);
            return own.Count > 0 ? $" The feeds of items on {context.Surface.Id} are {List(own)}." : $" {context.Surface.Id} has no feed of items.";
        }

        /// <summary>
        /// Checks the fields a template from JSON reads from its item (a <c>text</c>'s or an <c>image</c>'s <c>field</c>, a
        /// <c>when</c>'s, and those of a template it places for the same item) are fields of the items of
        /// <paramref name="feed"/>, which <paramref name="node"/> draws it for. Those that aren't are one error at the node's
        /// <paramref name="property"/>, naming them and the fields those items have.
        /// </summary>
        private static void CheckTemplateFields(LayoutNode node, string property, string? template, string feed, Context context)
        {
            if (template == null || context.Files == null || LayoutCatalog.ItemsOf(feed) is not ItemKind kind) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var missing = new List<string>();
            void Walk(string name)
            {
                if (!seen.Add(name) || !context.Files.TryGetValue(name, out var file) || file.Root == null) return;
                foreach (var inner in file.Root.DescendantsAndSelf())
                {
                    // A field read with a feed of its own is that feed's item's, checked where the template is checked.
                    if (inner.Text("feed") == null && inner.Text("field") is string field) Check(name, field);
                    if (inner.When?.Field is string compared) Check(name, compared);
                    if (inner.Type == "template" && inner.Text("data") == null && inner.Name != null) Walk(inner.Name);
                }
            }
            void Check(string name, string field)
            {
                // A name that is no item's field at all is reported in the template itself.
                if (!LayoutCatalog.ItemFieldKinds.ContainsKey(field) || LayoutCatalog.HasField(kind, field)) return;
                string shown = name == template ? $"\"{field}\"" : $"\"{field}\" (in \"{name}\")";
                if (!missing.Contains(shown)) missing.Add(shown);
            }
            Walk(template);
            if (missing.Count == 0) return;
            string kinds = LayoutCatalog.Describe(kind);
            context.Error(node.Path + "." + property,
                $"The items of \"{feed}\" are {kinds}, and the template \"{template}\" reads {string.Join(", ", missing)}, which {kinds} don't have. The fields of {kinds} are {List(LayoutCatalog.FieldsOf(kind))}.");
        }

        /// <summary>
        /// Checks the actions a list or a drawn carousel runs suit it. Its buttons run their action with nothing (the
        /// action acts on what the model has picked, as Home's do) or with its picked item, so each must take nothing or an
        /// item of the kind the list draws; its <c>previous</c> and <c>next</c> must take nothing. Without a
        /// <c>selected</c> feed the list keeps its own pick, steps it itself and hands it to an action that takes the item,
        /// so a <c>previous</c> or <c>next</c> it binds then is never run (a warning).
        /// </summary>
        private static void CheckItemActions(LayoutNode node, string items, Context context)
        {
            if (context.Surface == null || LayoutCatalog.ItemsOf(items) is not ItemKind kind) return;
            bool ownPick = node.Text("selected") == null;
            foreach (var button in ItemButtons)
            {
                if (node.Text(button) is not string id || context.Surface.Action(id) is not { } action) continue;
                bool step = button is "previous" or "next";
                if (step && ownPick)
                {
                    context.Warning(node.Path + "." + button,
                        $"The {node.Type} has no \"selected\" feed, so it keeps its own pick and steps it itself: \"{id}\" is never run. Bind \"selected\" to follow the screen's pick, or leave \"{button}\" out.");
                    continue;
                }
                if (action.Takes == ActionArgument.None) continue;
                bool fits = !step && action.Takes == ActionArgument.Item && action.Item == kind;
                if (!fits)
                    context.Error(node.Path + "." + button, step
                        ? $"\"{id}\" takes {Takes(action)}, and a {node.Type} steps with an action that takes nothing. Bind one that moves the pick itself, or leave \"{button}\" out."
                        : $"\"{id}\" takes {Takes(action)}, and a {node.Type} runs its buttons with nothing (the action acts on what the screen has picked) or with its picked item, one of the {LayoutCatalog.Describe(kind)} of \"{items}\". Bind an action that takes one of those.");
            }
        }

        private static readonly string[] ItemButtons = { "activate", "x", "y", "menu", "previous", "next" };

        /// <summary>What an action takes, as a message names it.</summary>
        private static string Takes(ActionSpec action) => action.Takes switch
        {
            ActionArgument.Place => "a place in a list",
            ActionArgument.Item => $"one of the {LayoutCatalog.Describe(action.Item!.Value)}",
            _ => "something a list can't give (text, a sort, an ID)",
        };

        /// <summary>Every art field of every kind of item, in the catalog's order.</summary>
        private static List<string> ArtFields()
        {
            var art = new List<string>();
            foreach (var (name, kind) in LayoutCatalog.ItemFieldKinds)
                if (kind == ItemFieldKind.Art) art.Add(name);
            return art;
        }

        /// <summary>Checks an item field is of the kind the node shows and that the node has an item to read it from.</summary>
        private static void CheckField(LayoutNode node, string? field, ItemFieldKind kind, string? feed, Context context)
        {
            if (field == null || !LayoutCatalog.ItemFieldKinds.TryGetValue(field, out var actual)) return;
            if (actual != kind)
            {
                context.Error(node.Path + ".field", kind == ItemFieldKind.Art
                    ? $"\"{field}\" isn't art, so an image can't show it. The art fields are {List(ArtFields())}."
                    : $"\"{field}\" isn't text, so a text can't show it.{(actual == ItemFieldKind.Flag ? " Test it in a \"when\" instead." : " Show it with an \"image\".")}");
                return;
            }
            if (feed != null)
            {
                if (Known(feed, context) && Shape(feed, context) != FeedShape.Item)
                    context.Error(node.Path + ".feed", $"A field is read from one item, and \"{feed}\" gives {Describe(Shape(feed, context))}. Use a feed of one item, such as \"home.hero\", or draw the items with a \"list\".");
                else if (Known(feed, context) && LayoutCatalog.ItemsOf(feed) is ItemKind items && !LayoutCatalog.HasField(items, field))
                    context.Error(node.Path + ".field",
                        $"\"{feed}\" gives one of the {LayoutCatalog.Describe(items)}, which have no \"{field}\". The fields of {LayoutCatalog.Describe(items)} are {List(LayoutCatalog.FieldsOf(items))}.");
            }
            else if (!context.InTemplate)
            {
                context.Error(node.Path + ".field",
                    "\"field\" reads the item a template is drawn for, and this node isn't in a template. Give it a \"feed\" of one item too, such as \"home.hero\".");
            }
        }

        /// <summary>Checks a <c>when</c>'s feed or field, and the word it compares with when the feed's value is one of a few.</summary>
        private static void CheckWhen(LayoutWhen when, Context context)
        {
            if (when.Field != null)
            {
                if (!context.InTemplate)
                    context.Error(when.Path + ".field", "A \"when\" compares an item's field only in a template, which is drawn for an item. Compare a \"feed\" here.");
                else if (!LayoutCatalog.ItemFieldKinds.TryGetValue(when.Field, out var kind))
                    context.Error(when.Path + ".field", $"\"{when.Field}\" isn't an item field. The fields are {List(LayoutCatalog.ItemFieldKinds.Keys)}.");
                else if (kind == ItemFieldKind.Art)
                    context.Error(when.Path + ".field", $"\"{when.Field}\" is art, which isn't known until it is loaded, so a \"when\" can't compare it. Compare a text or yes-or-no field.");
                return;
            }
            string feed = when.Feed!;
            if (context.Surface != null ? !context.Surface.HasFeed(feed) : !AnySurfaceHasFeed(feed))
            {
                context.Error(when.Path + ".feed", $"\"{feed}\" isn't a feed of {SurfaceName(context)}.{FeedHint(feed, context)}");
                return;
            }
            if (when.Is is { IsString: true } @is && LayoutCatalog.FeedWords.TryGetValue(feed, out var words) && !Contains(words, @is.Text!))
                context.Error(when.Path + ".is", $"\"{feed}\" is one of {List(words)}, never \"{@is.Text}\".");
        }

        private static FeedShape Shape(string feed, Context context) => LayoutCatalog.ShapeOf(feed);

        /// <summary>Whether a feed is one the layout can bind; an unknown one is reported where it is named.</summary>
        private static bool Known(string feed, Context context) => context.Surface != null ? context.Surface.HasFeed(feed) : AnySurfaceHasFeed(feed);

        private static bool AnySurfaceHasFeed(string feed)
        {
            foreach (var surface in LayoutCatalog.Surfaces.Values)
                if (surface.HasFeed(feed)) return true;
            return false;
        }

        private static string Describe(FeedShape shape) => shape switch
        {
            FeedShape.Items => "a list of items",
            FeedShape.Item => "one item",
            FeedShape.Index => "a place in a list",
            _ => "a value that isn't an item",
        };

        /// <summary>Whether a node takes the cursor: a region of the surface, or a button or smart primitive in a template.</summary>
        private static bool IsRegion(LayoutNode node, Context context)
        {
            if (context.Surface != null) return TakesCursor(node, context.Surface);
            // In a template only the basic primitives are allowed at all; a smart one is reported as that already.
            return LayoutCatalog.NodeTypes.TryGetValue(node.Type, out var spec) && spec.Kind == NodeKind.Basic && spec.TakesCursor;
        }

        /// <summary>Checks a part's name against its surface and returns the parameters it takes.</summary>
        private static IReadOnlyDictionary<string, PropertySpec> CheckPart(LayoutNode node, Context context)
        {
            var none = new Dictionary<string, PropertySpec>();
            if (node.Name == null)
            {
                context.Error(node.Path + ".name", "A part needs a \"name\", such as \"home.hero.buttons\".");
                return none;
            }
            if (context.Surface == null) return none;
            if (context.Surface.Parts.TryGetValue(node.Name, out var part))
            {
                if (part.Later)
                    context.Error(node.Path + ".name",
                        $"\"{node.Name}\" isn't placed by a layout yet: it comes with a step of its own, and Scarlett keeps it where it is until then. Leave it out.");
                return part.Parameters;
            }
            var owner = LayoutCatalog.SurfaceOfPart(node.Name);
            context.Error(node.Path + ".name", owner != null
                ? $"\"{node.Name}\" is a part of {owner.Id}, and a part only works on its own surface. Build this region from primitives instead."
                : $"\"{node.Name}\" isn't a part of {context.Surface.Id}.{Suggest(node.Name, context.Surface.Parts.Keys)} Its parts are {List(context.Surface.Parts.Keys)}.");
            return none;
        }

        private static void CheckTemplateName(LayoutNode node, Context context)
        {
            if (node.Name == null)
                context.Error(node.Path + ".name", "A \"template\" node needs the \"name\" of the template it places.");
            else if (!Contains(context.Templates, node.Name))
                context.Error(node.Path + ".name", $"There's no template named \"{node.Name}\".{Suggest(node.Name, context.Templates)} Define it in theme.json's \"templates\".");
        }

        /// <summary>
        /// Checks a node type that is only available on some surfaces for now (the carousel, which is Home's row; the
        /// tab strip, clock, status area and hints, which are the shell's; the rail, search bar and cover grid, which are
        /// the Library's) is used where it is, with the only values its
        /// properties can have there.
        /// </summary>
        private static void CheckAvailability(LayoutNode node, NodeTypeSpec spec, Context context)
        {
            if (context.Surface == null) return;
            if (!spec.Availability!.TryGetValue(context.Surface.Id, out var values))
            {
                context.Error(node.Path + ".type",
                    $"A \"{node.Type}\" isn't available on {context.Surface.Id} yet. For now it is only {List(spec.Availability.Keys)}'s own; using it anywhere comes later.");
                return;
            }
            foreach (var (name, value) in node.Properties)
            {
                if (!spec.Properties.ContainsKey(name)) continue;
                if (!values.TryGetValue(name, out var only))
                    context.Error(node.Path + "." + name,
                        $"A \"{node.Type}\" on {context.Surface.Id} can't take \"{name}\" yet. For now it is {context.Surface.Id}'s own and takes " +
                        (values.Count == 0 ? "none of its properties: it is only placed." : $"only {List(values.Keys)}."));
                else if (only != null && (!value.IsString || value.Text != only))
                    context.Error(node.Path + "." + name,
                        $"A \"{node.Type}\" on {context.Surface.Id} is {context.Surface.Id}'s own for now, so its \"{name}\" can only be \"{only}\", not {value.Describe()}.");
            }
        }

        private static void CheckPlacement(LayoutNode node, Context context)
        {
            var placement = node.Placement;
            if (placement.Align != null && !Contains(LayoutCatalog.Alignments, placement.Align))
                context.Error(node.Path + ".align", $"\"{placement.Align}\" isn't an alignment. Use {List(LayoutCatalog.Alignments)}.");
            if (placement.AlignX != null && !Contains(LayoutCatalog.HorizontalAlignments, placement.AlignX))
                context.Error(node.Path + ".alignX", $"\"{placement.AlignX}\" isn't a horizontal alignment. Use {List(LayoutCatalog.HorizontalAlignments)}.");
            if (placement.AlignY != null && !Contains(LayoutCatalog.VerticalAlignments, placement.AlignY))
                context.Error(node.Path + ".alignY", $"\"{placement.AlignY}\" isn't a vertical alignment. Use {List(LayoutCatalog.VerticalAlignments)}.");
            if (placement.Align != null && (placement.AlignX != null || placement.AlignY != null))
                context.Error(node.Path + ".align",
                    "\"align\" sets both axes, so it can't be given with \"alignX\" or \"alignY\". Use \"align\" alone, or \"alignX\" and \"alignY\".");
            foreach (var (name, value) in placement.Sizes())
                CheckValue(value, name == LayoutNode.MarginKey ? PropertyKind.Thickness : PropertyKind.Number, null, node.Path + "." + name, context);
        }

        // ── Values ───────────────────────────────────────────────────────────

        private static void CheckValue(LayoutValue value, PropertyKind kind, IReadOnlyList<string>? words, string path, Context context)
        {
            switch (kind)
            {
                case PropertyKind.Feed:
                    if (!Text(value, path, context, "a feed ID")) return;
                    if (context.Surface != null ? !context.Surface.HasFeed(value.Text!) : !AnySurfaceHasFeed(value.Text!))
                        context.Error(path, $"\"{value.Text}\" isn't a feed of {SurfaceName(context)}.{FeedHint(value.Text!, context)}");
                    return;
                case PropertyKind.Action:
                    if (!Text(value, path, context, "an action ID")) return;
                    if (context.Surface != null ? !context.Surface.HasAction(value.Text!) : !LayoutCatalog.Surfaces.Values.Any(s => s.HasAction(value.Text!)))
                        context.Error(path, $"\"{value.Text}\" isn't an action of {SurfaceName(context)}.{ActionHint(value.Text!, context)}");
                    return;
                case PropertyKind.Template:
                    if (!Text(value, path, context, "a template name")) return;
                    if (!Contains(context.Templates, value.Text!))
                        context.Error(path, $"There's no template named \"{value.Text}\".{Suggest(value.Text!, context.Templates)} Define it in theme.json's \"templates\".");
                    return;
                case PropertyKind.Number:
                    NumberOrToken(value, TokenKind.Measure, path, context);
                    return;
                case PropertyKind.TypeSize:
                    NumberOrToken(value, TokenKind.TypeSize, path, context);
                    return;
                case PropertyKind.Radius:
                    NumberOrToken(value, TokenKind.Radius, path, context);
                    return;
                case PropertyKind.Duration:
                    NumberOrToken(value, TokenKind.Duration, path, context);
                    return;
                case PropertyKind.Length:
                    if (value.IsString && (value.Text == "auto" || LayoutValues.TryParseStar(value.Text, out _))) return;
                    NumberOrToken(value, TokenKind.Measure, path, context, "\"auto\", \"*\", \"2*\", ");
                    return;
                case PropertyKind.Lengths:
                    if (value.Kind != ValueKind.Array)
                    {
                        context.Error(path, $"This is a list of lengths, such as [\"*\", \"auto\"], not {value.Describe()}.");
                        return;
                    }
                    for (int i = 0; i < value.Items.Count; i++) CheckValue(value.Items[i], PropertyKind.Length, null, $"{path}[{i}]", context);
                    return;
                case PropertyKind.Thickness:
                    if (value.Kind != ValueKind.Array)
                    {
                        NumberOrToken(value, TokenKind.Measure, path, context);
                        return;
                    }
                    if (value.Items.Count is not (2 or 4))
                    {
                        context.Error(path, "A margin is one value, or a list of two (sides, then top and bottom) or four (left, top, right, bottom).");
                        return;
                    }
                    for (int i = 0; i < value.Items.Count; i++) NumberOrToken(value.Items[i], TokenKind.Measure, $"{path}[{i}]", context);
                    return;
                case PropertyKind.Color:
                    if (value.IsString && LayoutValues.TryParseColor(value.Text, out _)) return;
                    if (!Text(value, path, context, "a color (\"#RRGGBB\", \"#AARRGGBB\" or a color token)")) return;
                    Token(value.Text!, TokenKind.Color, path, context);
                    return;
                case PropertyKind.Word:
                    if (!Text(value, path, context, "one of " + List(words!))) return;
                    if (!Contains(words!, value.Text!))
                        context.Error(path, $"\"{value.Text}\" isn't one of {List(words!)}.");
                    return;
                case PropertyKind.Words:
                    if (value.Kind != ValueKind.Array)
                    {
                        context.Error(path, $"This is a list of words, each one of {List(words!)}, not {value.Describe()}.");
                        return;
                    }
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < value.Items.Count; i++)
                    {
                        var item = value.Items[i];
                        CheckValue(item, PropertyKind.Word, words, $"{path}[{i}]", context);
                        if (item.IsString && Contains(words!, item.Text!) && !seen.Add(item.Text!))
                            context.Error($"{path}[{i}]", $"\"{item.Text}\" is in the list twice.");
                    }
                    return;
                case PropertyKind.Field:
                    if (!Text(value, path, context, "an item field")) return;
                    if (!LayoutCatalog.ItemFieldKinds.ContainsKey(value.Text!))
                        context.Error(path, $"\"{value.Text}\" isn't an item field. The fields are {List(LayoutCatalog.ItemFieldKinds.Keys)}.");
                    return;
                case PropertyKind.Text:
                    Text(value, path, context, "text");
                    return;
            }
        }

        private static bool Text(LayoutValue value, string path, Context context, string what)
        {
            if (value.IsString) return true;
            context.Error(path, $"This must be {what}, not {value.Describe()}.");
            return false;
        }

        private static void NumberOrToken(LayoutValue value, TokenKind kind, string path, Context context, string alsoAllowed = "")
        {
            if (value.IsNumber)
            {
                if (value.Number < 0) context.Error(path, $"This can't be negative ({value.Describe()}).");
                return;
            }
            if (value.IsString)
            {
                Token(value.Text!, kind, path, context);
                return;
            }
            context.Error(path, $"This must be {alsoAllowed}a number or a {Describe(kind)} token, not {value.Describe()}.");
        }

        private static void Token(string name, TokenKind kind, string path, Context context)
        {
            if (LayoutCatalog.Tokens.TryGetValue(name, out var actual) && actual == kind) return;
            context.Error(path, $"\"{name}\" isn't a {Describe(kind)} token.{Hint(name, kind)}");
        }

        // ── Focus and reachability ───────────────────────────────────────────

        /// <summary>
        /// Checks the named moves, <c>focus.start</c> and <c>focus.enter</c> point at regions (and that a move's own
        /// <c>when</c> compares one of the surface's feeds), then walks the moves from the start and from every place the
        /// cursor can land coming in from the frame (a list of targets counts every target, as any of them may be the one
        /// taken) and reports a Required action that no region the cursor reaches carries, and a region no move leads to.
        /// A move the surface doesn't name goes on from the frame's content (the shell's header), which isn't in this
        /// file: the walk of the shell's own layout covers that.
        /// </summary>
        private static void CheckFocus(LayoutNode root, Context context)
        {
            var nodes = root.DescendantsAndSelf();
            var byId = new Dictionary<string, LayoutNode>(StringComparer.Ordinal);
            foreach (var node in nodes)
                if (node.Id != null) byId.TryAdd(node.Id, node);

            bool anyMoves = false;
            foreach (var node in nodes)
                foreach (var move in LayoutNode.MoveNames)
                {
                    if (!node.Moves.TryGetValue(move, out var targets)) continue;
                    anyMoves = true;
                    CheckTargets(targets, $"{node.Path}.{move}", byId, context, $"The move {move}");
                }

            var entries = new List<LayoutNode>();
            foreach (var (move, targets) in root.FocusEnter)
            {
                string path = $"{root.Path}.focus.enter.{move}";
                if (!Contains(LayoutNode.MoveNames, move))
                {
                    context.Warning(path, $"\"{move}\" isn't a move, so where the cursor lands with it is never used. The moves are {List(LayoutNode.MoveNames)}.");
                    continue;
                }
                anyMoves = true;
                entries.AddRange(CheckTargets(targets, path, byId, context, $"focus.enter.{move}"));
            }

            LayoutNode? start = null;
            if (root.FocusStart != null) start = CheckRegion(root.FocusStart, byId, root.Path + ".focus.start", context, "focus.start");
            // Nothing more to say when focus.start is already reported as wrong.
            if (root.FocusStart != null && start == null) return;

            var surface = context.Surface!;
            var regions = new List<LayoutNode>();
            var parts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                if (TakesCursor(node, surface)) regions.Add(node);
                if (node.Type == "part" && node.Name != null) parts.Add(node.Name);
            }
            var required = new List<ActionSpec>();
            foreach (var action in surface.Actions)
                if (action.Required && (action.RequiredWith == null || action.RequiredWith.Any(parts.Contains))) required.Add(action);

            // A Required action no region carries at all can't be used however the cursor moves. The walk below reports
            // it; where the walk is left to the on-screen check (no start, no moves, or spatial moves), say it here, as
            // the on-screen check only looks at the regions that carry one.
            bool walks = start != null && (anyMoves || regions.Count <= 1) && !root.FocusSpatial;
            if (!walks)
            {
                var carriedAnywhere = new HashSet<string>(StringComparer.Ordinal);
                foreach (var region in regions) carriedAnywhere.UnionWith(Carries(region, surface));
                foreach (var action in required.Where(a => !carriedAnywhere.Contains(a.Id)).ToList())
                {
                    context.Error(root.Path, $"The Required action \"{action.Id}\"{RequiredWhile(action)} isn't on any region of this variant, so the player can't use it. Bind it on a region the cursor can reach.");
                    required.Remove(action);
                }
            }

            if (start == null || (!anyMoves && regions.Count > 1 && !root.FocusSpatial))
            {
                // The on-screen check, which lays the screen out, decides these; nothing can be said from the file alone.
                if (required.Count > 0)
                    context.Warning(root.Path, start == null
                        ? "The variant doesn't say where the cursor starts (\"focus\": { \"start\": id }), so whether its Required actions can be reached is left to the on-screen check."
                        : "The variant names no moves, so whether its Required actions can be reached is left to the on-screen check. Name \"up\", \"down\", \"left\" and \"right\" to check it here.");
                return;
            }
            // In a spatial variant a move a region doesn't name goes to the nearest region on screen, so what the named
            // moves don't reach can only be told once the variant is drawn: the on-screen check walks it then.
            if (root.FocusSpatial) return;

            var reached = new HashSet<LayoutNode>(ReferenceEqualityComparer.Instance) { start };
            var queue = new Queue<LayoutNode>();
            queue.Enqueue(start);
            foreach (var entry in entries)
                if (reached.Add(entry)) queue.Enqueue(entry);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                foreach (var targets in node.Moves.Values)
                    foreach (var target in targets)
                        if (byId.TryGetValue(target.Id, out var next) && TakesCursor(next, surface) && reached.Add(next)) queue.Enqueue(next);
            }

            var carried = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in reached) carried.UnionWith(Carries(node, surface));
            var named = new HashSet<LayoutNode>(ReferenceEqualityComparer.Instance);
            foreach (var action in required)
            {
                if (carried.Contains(action.Id)) continue;
                string why = RequiredWhile(action);
                var on = regions.Where(r => !reached.Contains(r) && Carries(r, surface).Contains(action.Id, StringComparer.Ordinal)).ToList();
                named.UnionWith(on);
                context.Error(root.Path, on.Count == 0
                    ? $"The Required action \"{action.Id}\"{why} isn't on any region the cursor can reach from \"{start.Id}\". Bind it on a region the moves lead to."
                    : $"The Required action \"{action.Id}\"{why} is only on {string.Join(" and ", on.Select(Describe))}, which no named move from \"{start.Id}\" leads to. Name a move to it from a region the cursor reaches.");
            }

            // A region nothing leads to, whose actions weren't reported above already: shown, but out of the cursor's way.
            foreach (var region in regions)
                if (!reached.Contains(region) && !named.Contains(region))
                    context.Warning(region.Path,
                        $"No named move leads to {Describe(region)} from \"{start.Id}\", so the cursor can't reach it. Name a move to it from a region the cursor reaches, or let the variant move spatially (\"focus\": {{ \"spatial\": true }}).");
        }

        /// <summary>Checks a move's (or an entry's) targets: each a region, each <c>when</c> on a feed of the surface. Returns the regions.</summary>
        private static List<LayoutNode> CheckTargets(IReadOnlyList<MoveTarget> targets, string path, Dictionary<string, LayoutNode> byId, Context context, string what)
        {
            var found = new List<LayoutNode>();
            for (int i = 0; i < targets.Count; i++)
            {
                string at = targets.Count == 1 ? path : $"{path}[{i}]";
                if (CheckRegion(targets[i].Id, byId, at, context, what) is { } region) found.Add(region);
                if (targets[i].When is { } when) CheckWhen(when, context);
            }
            return found;
        }

        private static string Describe(LayoutNode region) =>
            region.Id != null ? $"\"{region.Id}\"" : $"the \"{region.Type}\"{(region.Name != null ? $" ({region.Name})" : "")} at {region.Path}";

        private static LayoutNode? CheckRegion(string id, Dictionary<string, LayoutNode> byId, string path, Context context, string what)
        {
            if (!byId.TryGetValue(id, out var target))
            {
                context.Error(path, $"{what} names \"{id}\", but no node in this variant has that id.{Suggest(id, byId.Keys)}");
                return null;
            }
            if (!TakesCursor(target, context.Surface!))
            {
                context.Error(path, $"{what} names \"{id}\", a \"{target.Type}\"{(target.Name != null ? $" ({target.Name})" : "")} that doesn't take the cursor. Name a region: a button, a smart primitive like a carousel, or a part that takes the cursor.");
                return null;
            }
            return target;
        }

        /// <summary>Whether a node is a region the cursor can be on.</summary>
        internal static bool TakesCursor(LayoutNode node, SurfaceSpec surface)
        {
            if (!LayoutCatalog.NodeTypes.TryGetValue(node.Type, out var spec)) return false;
            if (spec.Kind == NodeKind.Part)
                return node.Name != null && surface.Parts.TryGetValue(node.Name, out var part) && part.TakesCursor;
            return spec.TakesCursor;
        }

        /// <summary>" (it is Required while … is in the layout)" for an action Required only with a part, otherwise "".</summary>
        private static string RequiredWhile(ActionSpec action) =>
            action.RequiredWith != null ? $" (it is Required while {string.Join(" or ", action.RequiredWith)} is in the layout)" : "";

        /// <summary>
        /// The actions a region runs: those its properties bind, and a part's own. A generic region's bound actions count
        /// only on a surface where something presses them (<see cref="LayoutCatalog.RunsBoundActions"/>).
        /// </summary>
        internal static IEnumerable<string> Carries(LayoutNode node, SurfaceSpec surface)
        {
            if (!LayoutCatalog.NodeTypes.TryGetValue(node.Type, out var spec)) yield break;
            if (spec.Kind == NodeKind.Part)
            {
                if (node.Name != null && surface.Parts.TryGetValue(node.Name, out var part))
                    foreach (var action in part.Carries) yield return action;
                yield break;
            }
            if (!LayoutCatalog.RunsBoundActions(node.Type, surface.Id, node.Text("items"))) yield break;
            foreach (var (name, value) in node.Properties)
                if (spec.Properties.TryGetValue(name, out var property) && property.Kind == PropertyKind.Action && value.IsString)
                    yield return value.Text!;
        }

        // ── Messages ─────────────────────────────────────────────────────────

        private static string SurfaceName(Context context) => context.Surface?.Id ?? "any surface";

        private static string FeedHint(string id, Context context) =>
            context.Surface != null ? Suggest(id, context.Surface.Feeds) : "";

        private static string ActionHint(string id, Context context) =>
            context.Surface != null ? Suggest(id, context.Surface.Actions.Select(a => a.Id)) : "";

        private static string Describe(TokenKind kind) => kind switch
        {
            TokenKind.Color => "color",
            TokenKind.TypeSize => "type size",
            TokenKind.Radius => "radius",
            TokenKind.Duration => "duration",
            _ => "measure",
        };

        /// <summary>A hint when a token name is one of another kind, or close to one of this kind.</summary>
        private static string Hint(string name, TokenKind kind)
        {
            if (LayoutCatalog.Tokens.TryGetValue(name, out var other) && other != kind) return $" It is a {Describe(other)} token.";
            return Suggest(name, LayoutCatalog.Tokens.Where(t => t.Value == kind).Select(t => t.Key));
        }

        private static string Known(NodeTypeSpec spec, IReadOnlyDictionary<string, PropertySpec>? properties = null)
        {
            var names = (properties ?? spec.Properties).Keys.ToList();
            return names.Count == 0 ? $" A \"{spec.Type}\" takes only the fields every node has." : $" It knows {List(names)}.";
        }

        /// <summary>" Did you mean …?" for the closest name, when one is close.</summary>
        private static string Suggest(string name, IEnumerable<string> candidates)
        {
            string? best = null;
            int bestDistance = int.MaxValue;
            foreach (var candidate in candidates)
            {
                int d = Distance(name.ToLowerInvariant(), candidate.ToLowerInvariant());
                if (d < bestDistance) (best, bestDistance) = (candidate, d);
            }
            return best != null && bestDistance <= Math.Max(2, name.Length / 4) ? $" Did you mean \"{best}\"?" : "";
        }

        private static int Distance(string a, string b)
        {
            var row = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) row[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int diagonal = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int above = row[j];
                    row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                    diagonal = above;
                }
            }
            return row[b.Length];
        }

        private static string List(IEnumerable<string> names) =>
            string.Join(", ", names.Select(n => "\"" + n + "\""));

        /// <summary>Whether a short list of names has this one: a loop, so checking a layout builds no lookup tables.</summary>
        private static bool Contains(IEnumerable<string> names, string name)
        {
            if (names is ISet<string> set) return set.Contains(name);
            if (names is IReadOnlySet<string> readOnlySet) return readOnlySet.Contains(name);
            foreach (var n in names)
                if (string.Equals(n, name, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
