using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// Builds a resolved layout (<see cref="LayoutPlan"/>) out of XAML elements, once, when a surface is built. Layers,
    /// grids and the shell's tab panel become <see cref="Grid"/>s, stacks <see cref="StackPanel"/>s and spacers empty <see cref="Border"/>s;
    /// a part is the surface's own element, moved out of wherever the XAML declared it; Home's row (a carousel on its games), the
    /// shell's tab strip, status area, clock and hints, and the Library's rail, search bar and cover grid are the
    /// elements the surface supplies for them, placed the same way. The generic nodes (text, image, shape, scroll, button, template, list, and a carousel on any other feed of games) are built here, read their token
    /// values as they are built, and bind their feeds and actions once: afterwards they redraw only
    /// when the model announces a feed they show changed. Only the properties a node names are set, so everything else
    /// keeps WinUI's defaults (or the part's own XAML). Nothing here runs per frame.
    /// </summary>
    internal static class LayoutRenderer
    {
        /// <summary>
        /// Draws <paramref name="plan"/> into <paramref name="host"/> with what <paramref name="binding"/> hands it,
        /// replacing what the host held. The root, when it is a layer or a grid with no placement and no <c>when</c> of
        /// its own, is the host itself; anything else is placed in it. Returns the drawn layout, or null when something
        /// couldn't be drawn (each reason is added to <paramref name="problems"/>); the parts are then detached, for a
        /// second plan to place.
        /// </summary>
        public static RenderedLayout? Render(LayoutPlan plan, Grid host, SurfaceBinding binding, List<LayoutProblem> problems)
        {
            int before = Errors(problems);
            foreach (var part in binding.Parts.Values) Detach(part);
            foreach (var element in binding.Smart.Values) Detach(element);

            var layout = new RenderedLayout(plan, host, binding);
            var drawing = new Drawing(plan, binding, layout, problems);
            var root = plan.Root;
            var context = new Context(layout.Root, layout.ById, null, false, plan.File, null, null);
            bool intoHost = root.Type is "layer" or "grid" && root.Placement == PlanPlacement.None && root.When == null && root.Padding == null;
            host.Children.Clear();
            try
            {
                if (intoHost)
                {
                    if (root.Id != null) layout.ById[root.Id] = host;
                    // A plan drawn before this one may have given the host rows or columns.
                    host.RowDefinitions.Clear();
                    host.ColumnDefinitions.Clear();
                    ApplyGrid(host, root);
                    foreach (var child in root.Children)
                        if (drawing.Build(child, context) is { } element) host.Children.Add(element);
                }
                else if (drawing.Build(root, context) is { } element)
                {
                    host.Children.Add(element);
                }
                drawing.Done();
            }
            catch
            {
                // What was built so far still holds the parts it placed: taking it down frees them for the next plan.
                layout.Dispose();
                throw;
            }

            if (Errors(problems) > before)
            {
                layout.Dispose();
                return null;
            }
            layout.Begin();
            return layout;
        }

        /// <summary>
        /// As <see cref="Render"/>, but a failure while drawing is added to <paramref name="problems"/> (and where it
        /// happened logged) instead of thrown, so the surface can fall back to another arrangement.
        /// </summary>
        public static RenderedLayout? TryRender(LayoutPlan plan, Grid host, SurfaceBinding binding, List<LayoutProblem> problems)
        {
            try
            {
                return Render(plan, host, binding, problems);
            }
            catch (Exception e)
            {
                problems.Add(LayoutProblem.Error(plan.File, "$", $"Drawing the layout failed: {e.GetType().Name}: {e.Message}"));
                // Where it failed, for whoever reads the log: the message alone rarely says which element it was.
                DebugLogger.Log("[Layout] drawing failed at:\n" + e.StackTrace);
                return null;
            }
        }

        /// <summary>
        /// Adds a drawn node to its container. WinUI refuses an element that is still inside another one with an error
        /// that names neither, so the failure is reported here with the node's path and the element.
        /// </summary>
        private static void Add(Panel panel, FrameworkElement built, PlanNode child, Context c)
        {
            try { panel.Children.Add(built); }
            catch (Exception e)
            {
                throw new InvalidOperationException(
                    $"{child.Path}: the {built.GetType().Name} \"{built.Name}\" drawn for this \"{child.Type}\" couldn't be added to its container, most likely because it is still inside another one: {e.Message}", e);
            }
        }

        /// <summary>
        /// Takes an element out of the panel, border or scroll it is in, so it can be placed again. An element only
        /// knows its parent once it is on screen: while the shell is still being built this finds nothing, which is why
        /// a drawn layout also empties the containers it made itself (<see cref="RenderedLayout.Containers"/>).
        /// </summary>
        internal static void Detach(FrameworkElement element)
        {
            switch (element.Parent)
            {
                case Panel panel: panel.Children.Remove(element); break;
                case Border border when ReferenceEquals(border.Child, element): border.Child = null; break;
                case ScrollViewer scroll when ReferenceEquals(scroll.Content, element): scroll.Content = null; break;
            }
        }

        private static int Errors(List<LayoutProblem> problems)
        {
            int count = 0;
            foreach (var problem in problems)
                if (problem.IsError) count++;
            return count;
        }

        /// <summary>
        /// Where a node is built: what owns what is built (its feed watches, images and templates), where node IDs go,
        /// the item a template is drawn for, the file problems are reported against, and the template nodes and the
        /// texts with an overflow (<see cref="Controls.FitText"/>) a button, a list's trailing node or a template drawn
        /// for one item holds (their states, and whether the texts show their words whole, follow the cursor).
        /// </summary>
        private sealed record Context(Scope Scope, Dictionary<string, FrameworkElement> Ids, object? Item, bool HasItem, string File,
            List<TemplateHost>? Hosts, List<Controls.FitText>? Fits);

        /// <summary>One drawing of a plan: it builds every node and registers the regions, and reports what it can't draw.</summary>
        private sealed class Drawing
        {
            private readonly LayoutPlan _plan;
            private readonly SurfaceBinding _binding;
            private readonly RenderedLayout _layout;
            private readonly List<LayoutProblem> _problems;
            private readonly HashSet<FrameworkElement> _used = new(ReferenceEqualityComparer.Instance);
            private readonly Dictionary<string, PlanRegion> _regions = new(StringComparer.Ordinal);
            private readonly HashSet<string> _logged = new(StringComparer.Ordinal);
            private bool _building = true;

            public Drawing(LayoutPlan plan, SurfaceBinding binding, RenderedLayout layout, List<LayoutProblem> problems)
            {
                _plan = plan;
                _binding = binding;
                _layout = layout;
                _problems = problems;
                foreach (var region in plan.Regions) _regions[region.Path] = region;
            }

            /// <summary>The tree is built: what goes wrong later (a template drawn for a new item) is logged instead, once.</summary>
            public void Done() => _building = false;

            private void Report(string file, string path, string message)
            {
                var problem = LayoutProblem.Error(file, path, message);
                if (_building) _problems.Add(problem);
                else if (_logged.Add(problem.ToString())) DebugLogger.Log("[Layout] " + problem);
            }

            public FrameworkElement? Build(PlanNode node, Context c)
            {
                FrameworkElement? element;
                Action<bool>? focus = null;
                OwnPick? own = null;
                bool supplied = false;
                switch (node.Type)
                {
                    case "layer":
                        var layer = new Grid();
                        _layout.Containers.Add(layer);
                        element = layer;
                        break;
                    case "tabPanel":
                        // A layer the shell moves beside a blades tab strip (Controls/TabBlades.cs), handed to it here.
                        var tabPanel = new Grid();
                        _layout.Containers.Add(tabPanel);
                        _layout.TabPanel ??= tabPanel;
                        element = tabPanel;
                        break;
                    case "grid":
                        var grid = new Grid();
                        _layout.Containers.Add(grid);
                        ApplyGrid(grid, node);
                        element = grid;
                        break;
                    case "stack":
                        var stack = new StackPanel();
                        if (node.Orientation is PlanOrientation orientation)
                            stack.Orientation = orientation == PlanOrientation.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
                        if (node.Spacing is double spacing) stack.Spacing = spacing;
                        _layout.Containers.Add(stack);
                        element = stack;
                        break;
                    case "spacer":
                        element = new Border();
                        break;
                    case "part":
                        supplied = true;
                        element = node.Name != null && _binding.Parts.TryGetValue(node.Name, out var part) ? part : null;
                        if (element == null) Report(c.File, node.Path + ".name", $"This surface has no element for the part \"{node.Name}\".");
                        break;
                    // Home's built-in tile is drawn by its native row, not by a JSON TemplatePlan.
                    case "carousel" when node.NativeTemplate != "home-tile" &&
                        !LayoutCatalog.IsHomeRow(_plan.Surface, node.Binds.GetValueOrDefault("items")):
                        element = Carousel(node, c, out focus, out own);
                        break;
                    case "carousel" or "tabStrip" or "statusArea" or "clock" or "hints" or "rail" or "searchBar" or "coverGrid" or "shelves"
                        or "padList":
                        supplied = true;
                        // A tab strip drawn as blades is the shell's blades, which it hands over under a key of their own.
                        element = _binding.SmartFor(node.Type == ShellLayout.Tabs && node.Blades ? ShellLayout.Blades : node.Type);
                        if (element == null)
                            Report(c.File, node.Path + ".type", node.Type == "carousel"
                                ? "This surface has no row to draw the carousel with."
                                : $"This surface has no element of its own to place as the \"{node.Type}\".");
                        else Detach(element);
                        break;
                    case "text":
                        element = Text(node, c);
                        break;
                    case "image":
                        element = Image(node, c);
                        break;
                    case "shape":
                        element = Shape(node);
                        break;
                    case "scroll":
                        bool across = node.Orientation == PlanOrientation.Horizontal;
                        element = new ScrollViewer
                        {
                            IsTabStop = false,
                            HorizontalScrollMode = across ? ScrollMode.Enabled : ScrollMode.Disabled,
                            HorizontalScrollBarVisibility = across ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled,
                            VerticalScrollMode = across ? ScrollMode.Disabled : ScrollMode.Enabled,
                            VerticalScrollBarVisibility = across ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden,
                        };
                        break;
                    case "button":
                        element = Button(node, c, out focus);
                        break;
                    case "template":
                        element = Template(node, c);
                        break;
                    case "list":
                        element = List(node, c, out focus, out own);
                        break;
                    default:
                        Report(c.File, node.Path + ".type", $"Scarlett doesn't draw a \"{node.Type}\" yet.");
                        return null;
                }
                if (element == null) return null;
                if (supplied && !_used.Add(element))
                {
                    Report(c.File, node.Path, "This element is already placed elsewhere in the layout; an element can be placed once.");
                    return null;
                }

                // A part or the row hides and shows itself; a "when" on it hides a frame around it instead, so the two
                // never fight over its visibility.
                FrameworkElement placed = element;
                if (supplied && node.When != null)
                {
                    var frame = new Grid();
                    _layout.Containers.Add(frame);
                    frame.Children.Add(element);
                    placed = frame;
                }

                if (node.Id != null) c.Ids[node.Id] = element;
                Place(placed, node.Placement, supplied && ReferenceEquals(placed, element) ? _layout.Undo : null);
                if (node.Padding is PlanThickness padding) Pad(element, padding, supplied ? _layout.Undo : null);
                switch (element)
                {
                    case Panel panel when node.Type is "layer" or "grid" or "stack" or "tabPanel":
                        foreach (var child in node.Children)
                            if (Build(child, c) is { } built) Add(panel, built, child, c);
                        break;
                    case ScrollViewer scroll when node.Type == "scroll" && node.Children.Count > 0:
                        scroll.Content = Build(node.Children[0], c);
                        _layout.Scrolls.Add(scroll);
                        break;
                }
                if (node.When != null) When(node, placed, c);

                if (node.TakesCursor && _regions.TryGetValue(node.Path, out var region))
                {
                    var rendered = new RenderedRegion(region, element, _layout) { ShowFocus = focus };
                    if (node.Type is "list" or "carousel" && !supplied)
                    {
                        rendered.Axis = RegionSteps.AxisOf(node.Type, node.Orientation);
                        rendered.OwnStep = own?.Step;
                        Pick(node, rendered, own?.Pick);
                    }
                    _layout.AddRegion(rendered);
                }
                return placed;
            }

            /// <summary>
            /// For a list or a drawn carousel: the buttons whose action takes the item it acts on, of the kind the list
            /// draws (<see cref="LayoutCatalog.ItemTakers"/>), get the picked item when such a button is pressed: its own
            /// pick's (<paramref name="own"/>) when it binds no selected feed, otherwise read from the items and selected
            /// feeds. The others run with nothing, on what the model has picked.
            /// </summary>
            private void Pick(PlanNode node, RenderedRegion region, ListPick? own)
            {
                if (_binding.Model is not { } model || !node.Binds.TryGetValue("items", out var items)) return;
                node.Binds.TryGetValue("selected", out var selected);
                if (own == null && selected == null) return;
                var takers = LayoutCatalog.ItemTakers(_plan.Surface, items, region.Buttons);
                if (takers.Count == 0) return;
                region.ItemButtons = takers;
                region.Picked = own != null ? () => own.Item : () => LayoutValues.ItemAt(model.Read(items), model.Read(selected!));
            }

            /// <summary>The pick a list or a drawn carousel keeps itself when it binds no selected feed, and the step that moves it on screen.</summary>
            private sealed record OwnPick(ListPick Pick, Func<int, bool> Step);

            // ── Generic nodes ────────────────────────────────────────────────

            /// <summary>
            /// A text: a TextBlock, or, when it names an <c>overflow</c>, the rows' own words part (<see cref="Controls.FitText"/>),
            /// whose words show whole while the button or item it is in has the cursor. A text with no overflow is built
            /// as it always was, so a theme that doesn't use it looks the same.
            /// </summary>
            private FrameworkElement Text(PlanNode node, Context c)
            {
                Controls.FitText? fit = null;
                TextBlock text;
                if (node.Style.TryGetValue("overflow", out var overflow))
                {
                    fit = new Controls.FitText();
                    text = fit.Block;
                    StyleFit(fit, node.Style, overflow);
                    c.Fits?.Add(fit);
                }
                else
                {
                    text = new TextBlock();
                    StyleText(text, node.Style);
                }
                FrameworkElement element = fit != null ? fit : (FrameworkElement)text;
                // Through the part when there is one, so it measures the new words again.
                void Say(string words)
                {
                    if (fit != null) fit.Text = words;
                    else text.Text = words;
                }
                if (node.Style.TryGetValue("text", out var literal))
                {
                    Say(literal.Text ?? "");
                }
                else if (node.Binds.TryGetValue("feed", out var feed))
                {
                    if (!HasModel(node, c)) return element;
                    string? field = node.Field;
                    if (field != null && !HasItems(node, c)) return element;
                    var model = _binding.Model!;
                    void Show()
                    {
                        var value = model.Read(feed);
                        Say(field != null ? _binding.Items!.Text(value, field) : LayoutValues.Text(value));
                    }
                    Show();
                    _layout.Watch(feed, c.Scope, Show);
                }
                else if (node.Field != null && c.HasItem && HasItems(node, c))
                {
                    Say(_binding.Items!.Text(c.Item, node.Field));
                }
                return element;
            }

            /// <summary>
            /// A text's size and color when it gives none (<see cref="LayoutCatalog.TextSize"/>, <see cref="LayoutCatalog.TextColor"/>),
            /// so a theme's text follows the theme rather than WinUI's own defaults; read as a node that names them would.
            /// </summary>
            private static readonly PlanValue DefaultSize = PlanValue.Token(LayoutCatalog.TextSize), DefaultColor = PlanValue.Token(LayoutCatalog.TextColor);

            private static void StyleText(TextBlock text, IReadOnlyDictionary<string, PlanValue> style)
            {
                StyleWords(text, style);
                if (style.TryGetValue("opacity", out var opacity) && LayoutTokens.Number(opacity) is double alpha) text.Opacity = alpha;
                if (style.TryGetValue("wrap", out var wrap))
                {
                    bool wraps = wrap.Text == "wrap";
                    text.TextWrapping = wraps ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap;
                    // A line that doesn't wrap ends in an ellipsis rather than being cut off mid-letter.
                    if (!wraps) text.TextTrimming = TextTrimming.CharacterEllipsis;
                }
                if (style.TryGetValue("maxLines", out var lines) && LayoutTokens.Number(lines) is double maxLines)
                {
                    text.MaxLines = (int)maxLines;
                    text.TextTrimming = TextTrimming.CharacterEllipsis;
                }
            }

            /// <summary>A text's font, color and alignment, on a plain text and on a part's words alike.</summary>
            private static void StyleWords(TextBlock text, IReadOnlyDictionary<string, PlanValue> style)
            {
                if (LayoutTokens.Number(style.TryGetValue("size", out var size) ? size : DefaultSize) is double fontSize) text.FontSize = fontSize;
                if (style.TryGetValue("weight", out var weight) && LayoutTokens.Weight(weight) is { } fontWeight) text.FontWeight = fontWeight;
                if (LayoutTokens.Brush(style.TryGetValue("color", out var color) ? color : DefaultColor) is { } brush) text.Foreground = brush;
                if (style.TryGetValue("textAlign", out var align))
                    text.TextAlignment = align.Text switch { "center" => TextAlignment.Center, "right" => TextAlignment.Right, _ => TextAlignment.Left };
            }

            /// <summary>
            /// A text with an overflow: its words styled as any text's, its opacity on the part, and its wrapping left to the
            /// part, which switches it with the cursor (so "wrap" isn't read; "maxLines" is the wrapped words' limit).
            /// "focusOnly" "false" keeps the overflow on whether or not the text's row has the cursor.
            /// </summary>
            private static void StyleFit(Controls.FitText fit, IReadOnlyDictionary<string, PlanValue> style, PlanValue overflow)
            {
                StyleWords(fit.Block, style);
                if (style.TryGetValue("opacity", out var opacity) && LayoutTokens.Number(opacity) is double alpha) fit.Opacity = alpha;
                fit.Overflow = overflow.Text switch
                {
                    LayoutCatalog.TextWrap => Controls.TextOverflow.Wrap,
                    LayoutCatalog.TextScroll => Controls.TextOverflow.Scroll,
                    _ => Controls.TextOverflow.Trim,
                };
                if (style.TryGetValue("maxLines", out var lines) && LayoutTokens.Number(lines) is double maxLines) fit.MaxLines = (int)maxLines;
                fit.FocusOnly = !(style.TryGetValue("focusOnly", out var focusOnly) && focusOnly.Text == "false");
            }

            private Border Image(PlanNode node, Context c)
            {
                var placeholder = node.Style.TryGetValue("placeholder", out var fill) ? LayoutTokens.Brush(fill) : null;
                var frame = new Border { Background = placeholder ?? new SolidColorBrush(Palette.ArtPlaceholder) };
                var picture = new Border();
                frame.Child = picture;
                if (node.Style.TryGetValue("radius", out var radius) && LayoutTokens.Number(radius) is double corner)
                    frame.CornerRadius = picture.CornerRadius = new CornerRadius(corner);
                if (node.Style.TryGetValue("opacity", out var opacity) && LayoutTokens.Number(opacity) is double alpha) frame.Opacity = alpha;
                // Art fills its frame; a logo is shown whole, as Home shows logos.
                var stretch = node.Style.TryGetValue("stretch", out var how)
                    ? how.Text switch { "none" => Stretch.None, "fill" => Stretch.Fill, "uniform" => Stretch.Uniform, _ => Stretch.UniformToFill }
                    : node.Field == "art.logo" ? Stretch.Uniform : Stretch.UniformToFill;

                var slot = new ArtSlot(frame, picture, stretch, node.Placement.Width, node.Placement.Height);
                c.Scope.Own(slot);
                string? field = node.Field;
                if (field == null) return frame;
                if (node.Binds.TryGetValue("feed", out var feed))
                {
                    if (!HasModel(node, c) || !HasItems(node, c)) return frame;
                    var model = _binding.Model!;
                    void Show()
                    {
                        var item = model.Read(feed);
                        slot.Show(_binding.Items!.Art(item, field));
                    }
                    Show();
                    _layout.Watch(feed, c.Scope, Show);
                }
                else if (c.HasItem && HasItems(node, c))
                {
                    slot.Show(_binding.Items!.Art(c.Item, field));
                }
                return frame;
            }

            private static Border Shape(PlanNode node)
            {
                var shape = new Border();
                if (node.Style.TryGetValue("fill", out var fill)) shape.Background = LayoutTokens.Brush(fill);
                if (node.Style.TryGetValue("stroke", out var stroke)) shape.BorderBrush = LayoutTokens.Brush(stroke);
                if (node.Style.TryGetValue("strokeWidth", out var width) && LayoutTokens.Number(width) is double thickness)
                    shape.BorderThickness = new Thickness(thickness);
                if (node.Style.TryGetValue("radius", out var radius) && LayoutTokens.Number(radius) is double corner)
                    shape.CornerRadius = new CornerRadius(corner);
                if (node.Style.TryGetValue("opacity", out var opacity) && LayoutTokens.Number(opacity) is double alpha) shape.Opacity = alpha;
                return shape;
            }

            /// <summary>
            /// A button: its children (and its own text) with the highlight's ring around them while it has the cursor;
            /// template nodes inside it take the <c>focused</c> state then too, and texts with an overflow show their words
            /// whole. Its actions run through its region.
            /// </summary>
            private Grid Button(PlanNode node, Context c, out Action<bool> focus)
            {
                var button = new Grid();
                var hosts = new List<TemplateHost>();
                var fits = new List<Controls.FitText>();
                var inside = c with { Hosts = hosts, Fits = fits };
                foreach (var child in node.Children)
                    if (Build(child, inside) is { } built) button.Children.Add(built);
                if (node.Style.TryGetValue("text", out var literal))
                {
                    var label = new TextBlock
                    {
                        Text = literal.Text ?? "",
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    // A button's own text takes the theme's body size and text color, as a text node that names none does.
                    if (LayoutTokens.Number(DefaultSize) is double fontSize) label.FontSize = fontSize;
                    if (LayoutTokens.Brush(DefaultColor) is { } brush) label.Foreground = brush;
                    button.Children.Add(label);
                }
                double radius = node.Style.TryGetValue("radius", out var r) && LayoutTokens.Number(r) is double corner ? corner : Theming.Shape.RadiusMedium;
                var ring = LayoutStates.Ring(radius);
                button.Children.Add(ring);
                focus = on =>
                {
                    ring.BorderBrush = on ? Palette.FocusRingBrush : LayoutStates.NoRing;
                    foreach (var host in hosts) host.Set(LayoutCatalog.Focused, on);
                    foreach (var fit in fits) fit.Focused = on;
                };
                return button;
            }

            /// <summary>A template node: the template drawn for the item its <c>data</c> feed gives (or its template's own item), again when that changes.</summary>
            private Grid? Template(PlanNode node, Context c)
            {
                if (node.Template == null || !_plan.Templates.TryGetValue(node.Template, out var template))
                {
                    Report(c.File, node.Path + ".name", $"The template \"{node.Template}\" isn't drawn from JSON in this theme, so it can't be placed here.");
                    return null;
                }
                var host = new TemplateHost(item => Instance(template, item));
                c.Scope.Own(host);
                c.Hosts?.Add(host);
                if (node.Binds.TryGetValue("data", out var data))
                {
                    if (!HasModel(node, c)) return host.Element;
                    var model = _binding.Model!;
                    void Show() => host.Show(model.Read(data));
                    Show();
                    _layout.Watch(data, c.Scope, Show);
                }
                else
                {
                    host.Show(c.Item);
                }
                return host.Element;
            }

            /// <summary>
            /// A list: its items drawn again when the items feed changes, its pick moved when the selected feed does. A list
            /// that binds no selected feed keeps its own pick (<paramref name="own"/>), over the items it draws.
            /// </summary>
            private ScrollViewer? List(PlanNode node, Context c, out Action<bool>? focus, out OwnPick? own)
            {
                focus = null;
                own = null;
                if (node.Template == null || !_plan.Templates.TryGetValue(node.Template, out var template))
                {
                    Report(c.File, node.Path + ".itemTemplate", $"The template \"{node.Template}\" isn't drawn from JSON in this theme, so the list can't draw its items.");
                    return null;
                }
                var trailingHosts = new List<TemplateHost>();
                var trailingFits = new List<Controls.FitText>();
                var trailing = node.Trailing != null ? Build(node.Trailing, c with { Hosts = trailingHosts, Fits = trailingFits }) : null;
                var list = new LayoutList(node.Orientation, node.Spacing, node.Glides, item => Instance(template, item), trailing, trailingHosts,
                    trailingFits, node.Path);
                c.Scope.Own(list);
                focus = list.ShowCursor;
                if (!node.Binds.TryGetValue("items", out var items) || !HasModel(node, c)) return list.Element;

                var model = _binding.Model!;
                if (!node.Binds.TryGetValue("selected", out var selected))
                {
                    var pick = new ListPick(LayoutLimits.MaxListItems);
                    void Show()
                    {
                        var value = model.Read(items);
                        pick.Follow(value);
                        list.ShowItems(value, pick.Index);
                    }
                    Show();
                    _layout.Watch(items, c.Scope, Show);
                    own = new OwnPick(pick, by =>
                    {
                        if (!pick.Step(by)) return false;
                        list.SelectAt(pick.Index);
                        return true;
                    });
                    return list.Element;
                }
                list.ShowItems(model.Read(items));
                list.Select(model.Read(selected));
                _layout.Watch(items, c.Scope, () => list.ShowItems(model.Read(items)));
                _layout.Watch(selected, c.Scope, () => list.Select(model.Read(selected)));
                return list.Element;
            }

            /// <summary>
            /// A carousel that isn't Home's row: its tiles drawn from its template, only those near the view, again when the
            /// items feed changes; when the selected feed changes it scrolls to the pick and moves its states and ring. A
            /// carousel that binds no selected feed keeps its own pick (<paramref name="own"/>).
            /// </summary>
            private FrameworkElement? Carousel(PlanNode node, Context c, out Action<bool>? focus, out OwnPick? own)
            {
                focus = null;
                own = null;
                if (node.Template == null || !_plan.Templates.TryGetValue(node.Template, out var template) || template.Root.Placement.Width is not double width)
                {
                    Report(c.File, node.Path + ".tile", $"The template \"{node.Template}\" isn't drawn from JSON in this theme with a \"width\" on its root, so the carousel can't draw its tiles.");
                    return null;
                }
                var carousel = new LayoutCarousel(width, template.Root.Placement.Height, node.Spacing ?? 0, item => Instance(template, item));
                c.Scope.Own(carousel);
                focus = carousel.ShowCursor;
                if (!node.Binds.TryGetValue("items", out var items) || !HasModel(node, c)) return carousel.Element;

                var model = _binding.Model!;
                if (!node.Binds.TryGetValue("selected", out var selected))
                {
                    var pick = new ListPick();
                    void Show()
                    {
                        var value = model.Read(items);
                        pick.Follow(value);
                        carousel.ShowItems(value, pick.Index);
                    }
                    Show();
                    _layout.Watch(items, c.Scope, Show);
                    own = new OwnPick(pick, by =>
                    {
                        if (!pick.Step(by)) return false;
                        carousel.SelectAt(pick.Index);
                        return true;
                    });
                    return carousel.Element;
                }
                carousel.ShowItems(model.Read(items));
                carousel.Select(model.Read(selected));
                _layout.Watch(items, c.Scope, () => carousel.ShowItems(model.Read(items)));
                _layout.Watch(selected, c.Scope, () => carousel.Select(model.Read(selected)));
                return carousel.Element;
            }

            /// <summary>
            /// A template drawn for one item, with its own IDs and what it owns, or null when it couldn't be built. Its texts
            /// with an overflow show their words whole while the item has the cursor (its <c>focused</c> state).
            /// </summary>
            private TemplateInstance? Instance(TemplatePlan template, object? item)
            {
                var scope = new Scope();
                var ids = new Dictionary<string, FrameworkElement>(StringComparer.Ordinal);
                var fits = new List<Controls.FitText>();
                var root = Build(template.Root, new Context(scope, ids, item, true, template.File, null, fits));
                if (root == null)
                {
                    scope.Dispose();
                    return null;
                }
                return new TemplateInstance(template, root, ids, scope, fits);
            }

            /// <summary>Shows or collapses a node by its <c>when</c>: now, and again whenever the feed it compares changes.</summary>
            private void When(PlanNode node, FrameworkElement placed, Context c)
            {
                var when = node.When!;
                if (when.Field != null)
                {
                    if (!c.HasItem || !HasItems(node, c)) return;
                    object? value = LayoutCatalog.ItemFieldKinds.TryGetValue(when.Field, out var kind) && kind == ItemFieldKind.Flag
                        ? _binding.Items!.Flag(c.Item, when.Field)
                        : _binding.Items!.Text(c.Item, when.Field);
                    placed.Visibility = LayoutValues.Shows(when.Is, when.Not, value) ? Visibility.Visible : Visibility.Collapsed;
                    return;
                }
                if (when.Feed == null || !HasModel(node, c)) return;
                var model = _binding.Model!;
                string feed = when.Feed;
                void Show() => placed.Visibility = LayoutValues.Shows(when.Is, when.Not, model.Read(feed)) ? Visibility.Visible : Visibility.Collapsed;
                Show();
                _layout.Watch(feed, c.Scope, Show);
            }

            private bool HasModel(PlanNode node, Context c)
            {
                if (_binding.Model != null) return true;
                Report(c.File, node.Path, $"This surface hands its layout no view model, so the \"{node.Type}\" can't read its feed.");
                return false;
            }

            private bool HasItems(PlanNode node, Context c)
            {
                if (_binding.Items != null) return true;
                Report(c.File, node.Path, $"This surface hands its layout no item fields, so the \"{node.Type}\" can't show its item's field.");
                return false;
            }
        }

        // ── Containers and places ────────────────────────────────────────────

        /// <summary>Sets a grid's rows, columns and spacings, each only when the node gives it.</summary>
        private static void ApplyGrid(Grid grid, PlanNode node)
        {
            if (node.Rows != null)
                foreach (var length in node.Rows) grid.RowDefinitions.Add(new RowDefinition { Height = Length(length) });
            if (node.Columns != null)
                foreach (var length in node.Columns) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(length) });
            if (node.RowSpacing is double rowSpacing) grid.RowSpacing = rowSpacing;
            if (node.ColumnSpacing is double columnSpacing) grid.ColumnSpacing = columnSpacing;
        }

        /// <summary>
        /// Sets the room an element keeps inside its edges: a container's, or the hints' the shell supplies. For a
        /// surface's own element <paramref name="undo"/> gets the value from before, as <see cref="Place"/> does.
        /// </summary>
        private static void Pad(FrameworkElement element, PlanThickness p, List<PlacedValue>? undo)
        {
            DependencyProperty? property = element switch
            {
                Grid => Grid.PaddingProperty,
                StackPanel => StackPanel.PaddingProperty,
                Border => Border.PaddingProperty,
                Control => Control.PaddingProperty,
                _ => null,
            };
            if (property == null) return;
            undo?.Add(new PlacedValue(element, property, element.ReadLocalValue(property)));
            element.SetValue(property, new Thickness(p.Left, p.Top, p.Right, p.Bottom));
        }

        private static GridLength Length(PlanLength length) => length.Kind switch
        {
            PlanLengthKind.Auto => GridLength.Auto,
            PlanLengthKind.Star => new GridLength(length.Value, GridUnitType.Star),
            _ => new GridLength(length.Value, GridUnitType.Pixel),
        };

        /// <summary>
        /// Sets an element's place in its parent, each property only when the plan gives it. For a surface's own element
        /// (a part, the row) <paramref name="undo"/> gets each property's value from before, so the layout gives the
        /// element back as its XAML had it when it is disposed, for another layout to place.
        /// </summary>
        private static void Place(FrameworkElement element, PlanPlacement p, List<PlacedValue>? undo)
        {
            if (p == PlanPlacement.None) return;
            void Set(DependencyProperty property, object value)
            {
                undo?.Add(new PlacedValue(element, property, element.ReadLocalValue(property)));
                element.SetValue(property, value);
            }
            if (p.Row is int row) Set(Grid.RowProperty, row);
            if (p.Column is int column) Set(Grid.ColumnProperty, column);
            if (p.RowSpan is int rowSpan) Set(Grid.RowSpanProperty, rowSpan);
            if (p.ColumnSpan is int columnSpan) Set(Grid.ColumnSpanProperty, columnSpan);
            if (p.AlignX is PlanAlignX x)
                Set(FrameworkElement.HorizontalAlignmentProperty, x switch
                {
                    PlanAlignX.Left => HorizontalAlignment.Left,
                    PlanAlignX.Center => HorizontalAlignment.Center,
                    PlanAlignX.Right => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Stretch,
                });
            if (p.AlignY is PlanAlignY y)
                Set(FrameworkElement.VerticalAlignmentProperty, y switch
                {
                    PlanAlignY.Top => VerticalAlignment.Top,
                    PlanAlignY.Center => VerticalAlignment.Center,
                    PlanAlignY.Bottom => VerticalAlignment.Bottom,
                    _ => VerticalAlignment.Stretch,
                });
            if (p.Margin is PlanThickness m) Set(FrameworkElement.MarginProperty, new Thickness(m.Left, m.Top, m.Right, m.Bottom));
            if (p.Width is double width) Set(FrameworkElement.WidthProperty, width);
            if (p.Height is double height) Set(FrameworkElement.HeightProperty, height);
            if (p.MinWidth is double minWidth) Set(FrameworkElement.MinWidthProperty, minWidth);
            if (p.MaxWidth is double maxWidth) Set(FrameworkElement.MaxWidthProperty, maxWidth);
            if (p.MinHeight is double minHeight) Set(FrameworkElement.MinHeightProperty, minHeight);
            if (p.MaxHeight is double maxHeight) Set(FrameworkElement.MaxHeightProperty, maxHeight);
        }
    }
}
