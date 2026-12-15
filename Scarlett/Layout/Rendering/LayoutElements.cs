using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.UI.Text;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// A template drawn for one item: its elements, the elements its states change (by node ID), and its visual states.
    /// Moving between states: <c>opacity</c> moves over the state's duration on the compositor (an opacity transition),
    /// every other property switches at once. When several states change one property, the last in
    /// <see cref="LayoutCatalog.States"/> that is on wins; with none on, the property is back at its own value.
    /// </summary>
    internal sealed class TemplateInstance : IDisposable
    {
        private readonly TemplatePlan _plan;
        private readonly Dictionary<string, FrameworkElement> _ids;
        private readonly Scope _scope;
        private readonly IReadOnlyList<Controls.FitText> _fits;
        private HashSet<string>? _on;
        private Dictionary<(string Target, string Property), object?>? _base;

        public TemplateInstance(TemplatePlan plan, FrameworkElement root, Dictionary<string, FrameworkElement> ids, Scope scope,
            IReadOnlyList<Controls.FitText> fits)
        {
            _plan = plan;
            Root = root;
            _ids = ids;
            _scope = scope;
            _fits = fits;
        }

        public FrameworkElement Root { get; }

        /// <summary>
        /// Turns a state on or off; nothing happens when it already was, or the template has no such state. Its texts with
        /// an overflow follow <c>focused</c> whether or not the template gives that state changes of its own.
        /// </summary>
        public void Set(string state, bool on)
        {
            if (state == LayoutCatalog.Focused)
                foreach (var fit in _fits) fit.Focused = on;
            PlanState? changed = null;
            foreach (var s in _plan.States)
                if (s.Name == state) changed = s;
            if (changed == null || changed.Changes.Count == 0) return;
            _on ??= new HashSet<string>(StringComparer.Ordinal);
            if (on ? !_on.Add(state) : !_on.Remove(state)) return;

            if (_base == null)
            {
                // The properties as the template drew them, to go back to when no state changes them.
                _base = new Dictionary<(string, string), object?>();
                foreach (var s in _plan.States)
                    foreach (var change in s.Changes)
                        if (_ids.TryGetValue(change.Target, out var element)) _base.TryAdd((change.Target, change.Property), LayoutStates.Get(element, change.Property));
            }

            var duration = changed.Duration is PlanValue d ? LayoutStates.Duration(d) : TimeSpan.Zero;
            foreach (var change in changed.Changes)
            {
                if (!_ids.TryGetValue(change.Target, out var element)) continue;
                PlanValue? value = null;
                foreach (var s in _plan.States)
                {
                    if (!_on.Contains(s.Name)) continue;
                    foreach (var c in s.Changes)
                        if (c.Target == change.Target && c.Property == change.Property) value = c.Value;
                }
                object? target = value is PlanValue v ? LayoutStates.Convert(change.Property, v) : _base.GetValueOrDefault((change.Target, change.Property));
                LayoutStates.Set(element, change.Property, target, duration);
            }
        }

        public void Dispose() => _scope.Dispose();
    }

    /// <summary>A <c>template</c> node: the template drawn for its item, drawn again when the item changes, keeping its states.</summary>
    internal sealed class TemplateHost : IDisposable
    {
        private readonly Func<object?, TemplateInstance?> _build;
        private readonly HashSet<string> _on = new(StringComparer.Ordinal);
        private TemplateInstance? _instance;

        public TemplateHost(Func<object?, TemplateInstance?> build) => _build = build;

        public Grid Element { get; } = new();

        public void Show(object? item)
        {
            _instance?.Dispose();
            Element.Children.Clear();
            _instance = _build(item);
            if (_instance == null) return;
            Element.Children.Add(_instance.Root);
            foreach (var state in _on) _instance.Set(state, true);
        }

        public void Set(string state, bool on)
        {
            if (on ? _on.Add(state) : _on.Remove(state)) _instance?.Set(state, on);
        }

        public void Dispose()
        {
            _instance?.Dispose();
            _instance = null;
        }
    }

    /// <summary>
    /// A <c>list</c>: its items drawn with a template each, in a scroll that keeps the picked one in view, and its
    /// trailing node after them. The items are drawn again when the items feed changes; a new pick only moves the
    /// <c>selected</c> and <c>focused</c> states. At most <see cref="LayoutLimits.MaxListItems"/> items are drawn: no
    /// virtualisation yet, as Home's row has at most 30 games.
    /// <para>
    /// How the cursor shows (docs/layout-renderer.md, choice 8): with <c>snap</c> only the picked item's <c>focused</c>
    /// state does (and the trailing node's own ring); with <c>glide</c> the list also draws one ring in the highlight's
    /// color over the picked item, which slides to the next pick as the settings lists' highlight does (a translation
    /// transition over <see cref="Motion.Fast"/>, run by the compositor). The ring is moved only when the pick or the
    /// items change, so it costs nothing while the cursor rests; it shows and hides at once, so between regions the
    /// cursor snaps.
    /// </para>
    /// </summary>
    internal sealed class LayoutList : IDisposable
    {
        private readonly StackPanel _panel;
        private readonly Func<object?, TemplateInstance?> _build;
        private readonly List<TemplateInstance> _items = new();
        private readonly FrameworkElement? _trailing;
        private readonly Border? _trailingRing;
        private readonly Border? _glideRing;
        // When the ring's current slide ends (Stopwatch ticks), or 0 when it isn't sliding.
        private long _slideEnds;
        private readonly IReadOnlyList<TemplateHost> _trailingHosts;
        private readonly IReadOnlyList<Controls.FitText> _trailingFits;
        private readonly string _where;
        private int _total, _selected = -1;
        private bool _cursor, _warned, _ringPlaced;

        public LayoutList(PlanOrientation? orientation, double? spacing, bool glide, Func<object?, TemplateInstance?> build, FrameworkElement? trailing,
            IReadOnlyList<TemplateHost> trailingHosts, IReadOnlyList<Controls.FitText> trailingFits, string where)
        {
            bool across = orientation == PlanOrientation.Horizontal;
            _panel = new StackPanel { Orientation = across ? Orientation.Horizontal : Orientation.Vertical };
            if (spacing is double gap) _panel.Spacing = gap;
            UIElement content = _panel;
            if (glide)
            {
                // The ring lies over the items, on the picked one's bounds, so the scroll never cuts it off.
                _glideRing = new Border
                {
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    BorderThickness = Shape.FocusRingThickness,
                    CornerRadius = new CornerRadius(Shape.RadiusMedium),
                    BorderBrush = Palette.FocusRingBrush,
                    Opacity = 0,
                    TranslationTransition = new Vector3Transition { Duration = Motion.Fast },
                };
                var layer = new Grid();
                layer.Children.Add(_panel);
                layer.Children.Add(_glideRing);
                // Placed again once the items are laid out (and whenever their sizes change), without the slide.
                _panel.SizeChanged += (_, _) => PlaceRing(animate: false);
                content = layer;
            }
            Element = new ScrollViewer
            {
                Content = content,
                IsTabStop = false,
                HorizontalScrollMode = across ? ScrollMode.Enabled : ScrollMode.Disabled,
                HorizontalScrollBarVisibility = across ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled,
                VerticalScrollMode = across ? ScrollMode.Disabled : ScrollMode.Enabled,
                VerticalScrollBarVisibility = across ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden,
            };
            Element.Loaded += (_, _) => BringIntoView(animate: false);
            _build = build;
            _trailingHosts = trailingHosts;
            _trailingFits = trailingFits;
            _where = where;
            if (trailing != null)
            {
                // The trailing node shows the highlight's ring when it is picked and the list has the cursor: its own
                // when the list snaps, the list's sliding one when it glides.
                var host = new Grid();
                host.Children.Add(trailing);
                if (!glide)
                {
                    _trailingRing = LayoutStates.Ring(Shape.RadiusMedium);
                    host.Children.Add(_trailingRing);
                }
                _trailing = host;
            }
        }

        public ScrollViewer Element { get; }

        /// <summary>Draws the items again from the items feed's value.</summary>
        public void ShowItems(object? value) => ShowItems(value, _selected);

        /// <summary>Draws the items again from the items feed's value, with the item at <paramref name="selected"/> picked (a list that keeps its own pick).</summary>
        public void ShowItems(object? value, int selected)
        {
            _selected = selected;
            foreach (var item in _items) item.Dispose();
            _items.Clear();
            _panel.Children.Clear();
            _total = 0;
            if (value is IEnumerable items and not string)
                foreach (var item in items)
                {
                    _total++;
                    if (_items.Count >= LayoutLimits.MaxListItems) continue;
                    if (_build(item) is not { } drawn) continue;
                    _items.Add(drawn);
                    _panel.Children.Add(drawn.Root);
                }
            if (_total > LayoutLimits.MaxListItems && !_warned)
            {
                _warned = true;
                DebugLogger.Log($"[Layout] the list at {_where} has {_total} items and shows the first {LayoutLimits.MaxListItems}: lists aren't virtualised yet.");
            }
            if (_trailing != null) _panel.Children.Add(_trailing);
            Mark(_selected, true);
            BringIntoView(animate: false);
            PlaceRing(animate: false);
        }

        /// <summary>Moves the pick to the selected feed's value (a place in the list, the item count for the trailing node).</summary>
        public void Select(object? value) => SelectAt(value is int i ? i : -1);

        /// <summary>Moves the pick to the item at <paramref name="index"/>: its states follow, it scrolls into view and the gliding ring slides to it.</summary>
        public void SelectAt(int index)
        {
            if (index == _selected) return;
            Mark(_selected, false);
            _selected = index;
            Mark(_selected, true);
            BringIntoView(animate: true);
            PlaceRing(animate: true);
        }

        /// <summary>The list has the cursor, or no longer: the picked item's <c>focused</c> state follows, and the gliding ring shows or hides at once.</summary>
        public void ShowCursor(bool on)
        {
            _cursor = on;
            Mark(_selected, true);
            PlaceRing(animate: false);
        }

        private void Mark(int index, bool picked)
        {
            if (index >= 0 && index < _items.Count)
            {
                _items[index].Set(LayoutCatalog.Selected, picked);
                _items[index].Set(LayoutCatalog.Focused, picked && _cursor);
            }
            else if (index == _total && _trailing != null)
            {
                if (_trailingRing != null) _trailingRing.BorderBrush = picked && _cursor ? Palette.FocusRingBrush : LayoutStates.NoRing;
                foreach (var host in _trailingHosts)
                {
                    host.Set(LayoutCatalog.Selected, picked);
                    host.Set(LayoutCatalog.Focused, picked && _cursor);
                }
                foreach (var fit in _trailingFits) fit.Focused = picked && _cursor;
            }
        }

        private FrameworkElement? Picked => _selected >= 0 && _selected < _items.Count ? _items[_selected].Root : _selected == _total ? _trailing : null;

        private void BringIntoView(bool animate)
        {
            var picked = Picked;
            if (picked == null || picked.XamlRoot == null) return;
            picked.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = animate });
        }

        /// <summary>
        /// Puts the gliding ring on the picked item: sliding there from where it was with <paramref name="animate"/> once
        /// it has been placed, otherwise at once. It shows only while the list has the cursor. Nothing happens for a list
        /// that snaps, or before the items are laid out (the panel's size change places it then).
        /// </summary>
        private void PlaceRing(bool animate)
        {
            if (_glideRing == null) return;
            var picked = Picked;
            bool laidOut = picked != null && picked.ActualHeight > 0;
            _glideRing.Opacity = _cursor && laidOut ? 1 : 0;
            if (!laidOut) return;
            Windows.Foundation.Point at;
            try { at = picked!.TransformToVisual(_panel).TransformPoint(default); }
            catch { return; } // not in the panel's tree yet
            _glideRing.Width = picked.ActualWidth;
            _glideRing.Height = picked.ActualHeight;
            var to = new System.Numerics.Vector3((float)at.X, (float)at.Y, 0);
            if (_glideRing.Translation == to) return;
            // A move that comes while the ring is still sliding (a held stick, quick presses) puts it there at once: each
            // slide would start again from wherever the ring is, so it would trail the pick by more and more.
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            bool sliding = now < _slideEnds;
            if (animate && _ringPlaced && !sliding)
            {
                _glideRing.Translation = to;
                _slideEnds = now + (long)(Motion.Fast.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
            }
            else
            {
                // Without its transition for this one change, so the ring is there at once.
                var slide = _glideRing.TranslationTransition;
                _glideRing.TranslationTransition = null;
                _glideRing.Translation = to;
                _glideRing.TranslationTransition = slide;
                _slideEnds = 0;
            }
            _ringPlaced = true;
        }

        public void Dispose()
        {
            foreach (var item in _items) item.Dispose();
            _items.Clear();
            _panel.Children.Clear();
        }
    }

    /// <summary>
    /// An <c>image</c> node's picture: an item's art, found through ArtworkService off the UI thread (a library game's by
    /// shape, a store's or a service's by its address, into the same cache) and decoded at the size the node is drawn
    /// at, over the placeholder color until it is in. Released (and anything still on its way dropped) when the node
    /// leaves the tree.
    /// </summary>
    internal sealed class ArtSlot : IDisposable
    {
        private readonly Border _frame, _picture;
        private readonly Stretch _stretch;
        private readonly double? _width, _height;
        private ArtSource? _art;
        private int _request;
        private bool _closed, _waiting;

        public ArtSlot(Border frame, Border picture, Stretch stretch, double? width, double? height)
        {
            _frame = frame;
            _picture = picture;
            _stretch = stretch;
            _width = width;
            _height = height;
        }

        /// <summary>Shows the art <paramref name="art"/> names, or only the placeholder when there is none to show.</summary>
        public void Show(ArtSource? art)
        {
            if (_closed) return;
            _request++;
            Clear();
            _art = art is { Game: not null } or { Url: not null } ? art : null;
            if (_art == null) return;
            if (DecodeSize() == null)
            {
                // Not laid out yet and no size written: load once the node has its size.
                if (!_waiting)
                {
                    _waiting = true;
                    _frame.SizeChanged += OnSized;
                }
                return;
            }
            Load();
        }

        private void OnSized(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width <= 0 && e.NewSize.Height <= 0) return;
            _frame.SizeChanged -= OnSized;
            _waiting = false;
            if (!_closed && _art != null) Load();
        }

        /// <summary>The node's size in screen pixels: as written, otherwise as laid out; null before either is known.</summary>
        private (int Width, int Height)? DecodeSize()
        {
            double width = _width ?? _frame.ActualWidth, height = _height ?? _frame.ActualHeight;
            if (width <= 0 && height <= 0) return null;
            double scale = _frame.XamlRoot?.RasterizationScale ?? 1;
            return ((int)Math.Ceiling(Math.Max(0, width) * scale), (int)Math.Ceiling(Math.Max(0, height) * scale));
        }

        private void Load() => _ = LoadAsync(_art!, _request, DecodeSize()!.Value);

        private static ArtKind KindOf(ItemArt art) => art switch
        {
            ItemArt.Cover => ArtKind.Cover,
            ItemArt.Wide => ArtKind.Landscape,
            ItemArt.Square => ArtKind.Square,
            ItemArt.Icon => ArtKind.Icon,
            _ => ArtKind.Logo,
        };

        /// <summary>Finds the file: a library game's art by shape, a friend's picture by its address, a store's art by its address or its name.</summary>
        private static Task<string?> Find(ArtSource art) => art switch
        {
            { Game: Game game } => ArtworkService.GetAsync(game, KindOf(art.Kind)),
            { Kind: ItemArt.Avatar, Url: string url } => ArtworkService.GetUrlAsync(url, art.CacheKey ?? url),
            { Url: string url } => ArtworkService.StoreArtAsync(url, art.Title ?? "", KindOf(art.Kind), art.CacheKey ?? url),
            _ => Task.FromResult<string?>(null),
        };

        private async Task LoadAsync(ArtSource art, int request, (int Width, int Height) size)
        {
            string what = art.Game?.Key ?? art.CacheKey ?? "an item";
            string? path;
            try
            {
                // Finding art can read the disk and the network: never on the UI thread.
                path = await Task.Run(() => Find(art));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Layout] art for {what} couldn't be found: {ex.Message}");
                return;
            }
            if (path == null) return;
            _frame.DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed || request != _request) return;
                try
                {
                    var bitmap = new BitmapImage();
                    // Decoded along the node's longer side, so the picture is sharp at the size it is drawn at.
                    if (size.Width >= size.Height) bitmap.DecodePixelWidth = size.Width;
                    else bitmap.DecodePixelHeight = size.Height;
                    bitmap.UriSource = new Uri(path);
                    _picture.Background = new ImageBrush { ImageSource = bitmap, Stretch = _stretch };
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Layout] art for {what} couldn't be shown: {ex.Message}");
                }
            });
        }

        private void Clear()
        {
            if (_picture.Background is ImageBrush brush) brush.ImageSource = null;
            _picture.Background = null;
        }

        public void Dispose()
        {
            _closed = true;
            _request++;
            if (_waiting) _frame.SizeChanged -= OnSized;
            _waiting = false;
            Clear();
        }
    }

    /// <summary>How a template's state reads, converts and sets the properties it changes.</summary>
    internal static class LayoutStates
    {
        public static readonly SolidColorBrush NoRing = new(Microsoft.UI.Colors.Transparent);

        /// <summary>A ring in the highlight's width around an element with corners of <paramref name="radius"/>, hidden until it is shown.</summary>
        public static Border Ring(double radius)
        {
            double outset = Shape.RingGap + Shape.FocusRingWidth;
            return new Border
            {
                IsHitTestVisible = false,
                BorderThickness = Shape.FocusRingThickness,
                CornerRadius = new CornerRadius(Shape.RingAround(radius) + Shape.FocusRingWidth),
                Margin = new Thickness(-outset),
                BorderBrush = NoRing,
            };
        }

        /// <summary>A state's duration: milliseconds (scaled like every other motion, so reduced motion stops it) or a duration token.</summary>
        public static TimeSpan Duration(PlanValue value) => value.Kind == PlanValueKind.Number
            ? Motion.Scaled(value.Number)
            : TimeSpan.FromMilliseconds(LayoutTokens.Number(value) ?? 0);

        /// <summary>A text's words: the element itself, or a text with an overflow's (<see cref="Controls.FitText.Block"/>).</summary>
        private static TextBlock? Words(FrameworkElement e) => e as TextBlock ?? (e as Controls.FitText)?.Block;

        public static object? Get(FrameworkElement e, string property) => property switch
        {
            "opacity" => e.Opacity,
            "color" => Words(e)?.Foreground,
            "size" => Words(e) is { } size ? size.FontSize : null,
            "weight" => Words(e) is { } weight ? weight.FontWeight : null,
            "text" => Words(e)?.Text,
            "fill" => (e as Border)?.Background,
            "stroke" => (e as Border)?.BorderBrush,
            "strokeWidth" => e is Border stroke ? stroke.BorderThickness : null,
            "radius" => e is Border corner ? corner.CornerRadius : null,
            _ => null,
        };

        public static object? Convert(string property, PlanValue value) => property switch
        {
            "opacity" or "size" => LayoutTokens.Number(value),
            "color" or "fill" or "stroke" => LayoutTokens.Brush(value),
            "weight" => LayoutTokens.Weight(value),
            "text" => value.Text,
            "strokeWidth" => LayoutTokens.Number(value) is double width ? new Thickness(width) : null,
            "radius" => LayoutTokens.Number(value) is double radius ? new CornerRadius(radius) : null,
            _ => null,
        };

        public static void Set(FrameworkElement e, string property, object? value, TimeSpan duration)
        {
            if (value == null) return;
            switch (property)
            {
                case LayoutCatalog.AnimatedStateProperty when value is double opacity:
                    // Opacity moves on the compositor over the state's duration; nothing runs per frame here.
                    if (duration > TimeSpan.Zero) e.OpacityTransition = new ScalarTransition { Duration = duration };
                    else e.OpacityTransition = null;
                    e.Opacity = opacity;
                    break;
                case "color" when Words(e) is { } text && value is Brush brush:
                    text.Foreground = brush;
                    break;
                case "size" when Words(e) is { } text && value is double size:
                    text.FontSize = size;
                    break;
                case "weight" when Words(e) is { } text && value is FontWeight weight:
                    text.FontWeight = weight;
                    break;
                // Through the part when there is one, so it measures the new words again.
                case "text" when e is Controls.FitText fit && value is string words:
                    fit.Text = words;
                    break;
                case "text" when e is TextBlock text && value is string words:
                    text.Text = words;
                    break;
                case "fill" when e is Border border && value is Brush fill:
                    border.Background = fill;
                    break;
                case "stroke" when e is Border border && value is Brush stroke:
                    border.BorderBrush = stroke;
                    break;
                case "strokeWidth" when e is Border border && value is Thickness thickness:
                    border.BorderThickness = thickness;
                    break;
                case "radius" when e is Border border && value is CornerRadius corners:
                    border.CornerRadius = corners;
                    // An image's picture sits in its frame and keeps the same corners.
                    if (border.Child is Border picture) picture.CornerRadius = corners;
                    break;
            }
        }
    }
}
