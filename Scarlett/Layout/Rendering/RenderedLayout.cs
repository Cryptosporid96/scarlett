using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// A layout drawn for a surface (<see cref="LayoutRenderer.Render"/>): its elements by node ID, its regions with their
    /// named moves and actions, which region has the cursor, and what it redraws when the surface's model announces a
    /// changed feed. <see cref="Dispose"/> unsubscribes from the model, releases images and detaches the surface's parts
    /// and smart elements, so the tree can be built again from another layout. A layout that binds no feed (Scarlett
    /// Default's Home) never subscribes, so it adds no work to a button press.
    /// </summary>
    internal sealed class RenderedLayout : IDisposable
    {
        private readonly Grid _host;
        private readonly SurfaceBinding _binding;
        private readonly Dictionary<string, List<FeedWatch>> _watches = new(StringComparer.Ordinal);
        private readonly List<RenderedRegion> _regions = new();
        private readonly Dictionary<string, RenderedRegion> _regionsById = new(StringComparer.Ordinal);
        private bool _subscribed, _disposed;
        private int _redrawing;

        /// <summary>What the layout's tree owns (images, templates, lists), released by <see cref="Dispose"/>.</summary>
        internal readonly Scope Root = new();

        /// <summary>What placing the surface's own elements changed on them, to give back in <see cref="Dispose"/>.</summary>
        internal readonly List<PlacedValue> Undo = new();

        /// <summary>
        /// The panels and scrolls this drawing made for the layout's containers. They are emptied when the layout is
        /// taken down, which is what frees a part nested in one: asking the part for its parent finds nothing until
        /// the shell is on screen, and the first switch can come before that.
        /// </summary>
        internal readonly List<Panel> Containers = new();
        internal readonly List<ScrollViewer> Scrolls = new();

        /// <summary>The elements drawn for the layout's nodes, by node ID (a root drawn into the host is the host).</summary>
        internal readonly Dictionary<string, FrameworkElement> ById = new(StringComparer.Ordinal);

        /// <summary>The shell's open tab panel as drawn (a <c>tabPanel</c> node), or null when the layout has none.</summary>
        public Grid? TabPanel { get; internal set; }

        internal RenderedLayout(LayoutPlan plan, Grid host, SurfaceBinding binding)
        {
            Plan = plan;
            _host = host;
            _binding = binding;
        }

        public LayoutPlan Plan { get; }

        /// <summary>The elements by node ID, for code that needs a container (Home fits its <c>hero</c> stack to the screen).</summary>
        public IReadOnlyDictionary<string, FrameworkElement> Elements => ById;

        /// <summary>The regions the cursor can be on, in the tree's order.</summary>
        public IReadOnlyList<RenderedRegion> Regions => _regions;

        /// <summary>The region the cursor starts on (<c>focus.start</c>), or null when the layout names none.</summary>
        public RenderedRegion? Start => Plan.FocusStart != null ? Region(Plan.FocusStart) : null;

        /// <summary>The region showing the cursor, or null.</summary>
        public RenderedRegion? Cursor { get; private set; }

        internal SurfaceModel? Model => _binding.Model;

        /// <summary>A region by its node ID, or null.</summary>
        public RenderedRegion? Region(string id) => _regionsById.TryGetValue(id, out var region) ? region : null;

        /// <summary>
        /// A press of A, X, Y or ≡ with the cursor on <paramref name="regionId"/>: when that is a region the layout draws
        /// itself (a button, a list, a carousel from its tile) and it binds an action to the press, the action runs on the
        /// surface's model and the press is used (true), whether or not the action had anything to do. Anything else is
        /// left to the screen (false). Allocates nothing.
        /// </summary>
        public bool Press(string? regionId, Scarlett.Services.PadButton press)
        {
            if (regionId == null || Region(regionId) is not { } region || region.Plan.ButtonFor(press) is not string button) return false;
            region.Run(button);
            return true;
        }

        /// <summary>
        /// Shows the cursor on <paramref name="region"/> (null: on none of this layout's regions): a button's ring, and a
        /// list's picked item in its template's <c>focused</c> state. Parts and smart primitives draw their own focus.
        /// </summary>
        public void ShowCursor(RenderedRegion? region)
        {
            if (Cursor == region) return;
            if (Cursor != null)
            {
                Cursor.HasCursor = false;
                Cursor.ShowFocus?.Invoke(false);
            }
            Cursor = region;
            if (region != null)
            {
                region.HasCursor = true;
                region.ShowFocus?.Invoke(true);
            }
        }

        /// <summary>As <see cref="ShowCursor(RenderedRegion?)"/>, by the region's ID.</summary>
        public void ShowCursor(string? regionId) => ShowCursor(regionId != null ? Region(regionId) : null);

        internal void AddRegion(RenderedRegion region)
        {
            _regions.Add(region);
            if (region.Id != null) _regionsById.TryAdd(region.Id, region);
        }

        /// <summary>Redraws <paramref name="refresh"/> whenever <paramref name="feed"/> changes, for as long as <paramref name="scope"/> lives.</summary>
        internal void Watch(string feed, Scope scope, Action refresh)
        {
            var watch = new FeedWatch(refresh);
            if (!_watches.TryGetValue(feed, out var list)) _watches[feed] = list = new List<FeedWatch>();
            list.Add(watch);
            scope.Add(watch);
        }

        /// <summary>Starts listening to the model, once the tree is built, and only when something in it is bound to a feed.</summary>
        internal void Begin()
        {
            if (_watches.Count == 0 || Model == null || _subscribed) return;
            Model.FeedChanged += OnFeedChanged;
            _subscribed = true;
        }

        private void OnFeedChanged(string feed)
        {
            if (_disposed) return;
            if (!_binding.Dispatcher.HasThreadAccess)
            {
                _binding.Dispatcher.TryEnqueue(() => OnFeedChanged(feed));
                return;
            }
            if (!_watches.TryGetValue(feed, out var list)) return;
            // A redraw can replace a template and with it the watches it had; those added now are already current.
            _redrawing++;
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count; i++)
                if (list[i].Alive) list[i].Refresh();
            _redrawing--;
            if (_redrawing == 0) list.RemoveAll(w => !w.Alive);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_subscribed) Model!.FeedChanged -= OnFeedChanged;
            ShowCursor((RenderedRegion?)null);
            Root.Dispose();
            _watches.Clear();
            foreach (var panel in Containers) panel.Children.Clear();
            foreach (var scroll in Scrolls) scroll.Content = null;
            Containers.Clear();
            Scrolls.Clear();
            TabPanel = null;
            foreach (var part in _binding.Parts.Values) LayoutRenderer.Detach(part);
            foreach (var element in _binding.Smart.Values) LayoutRenderer.Detach(element);
            // The parts and the row get back the place their XAML gave them, so the next layout starts from that.
            for (int i = Undo.Count - 1; i >= 0; i--)
            {
                var (element, property, value) = Undo[i];
                if (value == DependencyProperty.UnsetValue) element.ClearValue(property);
                else element.SetValue(property, value);
            }
            Undo.Clear();
            _host.Children.Clear();
        }
    }

    /// <summary>Where an element is on screen, as the focus manager's spatial rule and the on-screen check read it.</summary>
    internal static class LayoutBounds
    {
        /// <summary>
        /// The element's rectangle in the window, or null while it isn't in a window. Each call makes one transform
        /// object, which is why it is asked only for a spatial move or the check after a theme's layout is drawn.
        /// </summary>
        public static FocusRect? Of(FrameworkElement element)
        {
            if (element.XamlRoot == null) return null;
            try
            {
                var box = element.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
                return new FocusRect(box.X, box.Y, box.Width, box.Height);
            }
            catch (ArgumentException)
            {
                // Between being taken out of the tree and its XamlRoot going, an element can't be placed.
                return null;
            }
        }

        /// <summary>
        /// The on-screen check of a theme's layout just drawn into <paramref name="host"/> (<see cref="LayoutGeometry"/>):
        /// lays out what changed since the last layout pass (nothing, as the shell runs it after one), measures the
        /// layout's regions and the host, and returns the problems found. Null
        /// when the host has no size yet, so nothing can be told. Run once per arrangement of a layout that isn't
        /// Scarlett Default's; it allocates the list of regions and a transform per region.
        /// </summary>
        public static List<LayoutProblem>? Check(RenderedLayout drawn, FrameworkElement host)
        {
            host.UpdateLayout();
            if (Of(host) is not { IsEmpty: false } surface) return null;
            var measured = new List<MeasuredRegion>(drawn.Regions.Count);
            foreach (var region in drawn.Regions)
                measured.Add(new MeasuredRegion(region.Plan, region.IsShowing, Of(region.Element) ?? default));
            return LayoutGeometry.Check(drawn.Plan, measured, surface);
        }
    }

    /// <summary>A property a layout set on one of the surface's own elements, with the value it had before.</summary>
    internal readonly record struct PlacedValue(FrameworkElement Element, DependencyProperty Property, object Value);

    /// <summary>
    /// A region of a drawn layout: the element the cursor can be on, its named moves, and the actions its buttons run on
    /// the surface's model (<see cref="Run"/>). Part B of the proof drives the cursor through these.
    /// </summary>
    internal sealed class RenderedRegion
    {
        private readonly RenderedLayout _layout;

        internal RenderedRegion(PlanRegion plan, FrameworkElement element, RenderedLayout layout)
        {
            Plan = plan;
            Element = element;
            _layout = layout;
        }

        public PlanRegion Plan { get; }
        public string? Id => Plan.Id;
        public string Type => Plan.Type;
        public FrameworkElement Element { get; }

        /// <summary>The named moves by name (<c>up</c>, <c>down</c>, <c>left</c>, <c>right</c>, <c>back</c>), each a list tried in order.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves => Plan.Moves;

        /// <summary>The actions its buttons run: <c>activate</c> (A), <c>x</c>, <c>y</c>, <c>menu</c>, and a list's <c>previous</c> and <c>next</c>.</summary>
        public IReadOnlyDictionary<string, string> Buttons => Plan.Buttons;

        /// <summary>Every action the region carries, a part's own included (a part runs those itself).</summary>
        public IReadOnlyList<string> Carries => Plan.Carries;

        public bool HasCursor { get; internal set; }

        /// <summary>Shows or hides the cursor on the region; null for a part or a smart primitive, which draw their own.</summary>
        internal Action<bool>? ShowFocus { get; set; }

        /// <summary>Whether the region and everything around it is showing (a <c>when</c> or the part's own code can hide it).</summary>
        public bool IsShowing
        {
            get
            {
                for (DependencyObject? e = Element; e != null; e = (e as FrameworkElement)?.Parent)
                    if (e is UIElement { Visibility: not Visibility.Visible }) return false;
                return true;
            }
        }

        /// <summary>A list's or a carousel's buttons whose action takes its picked item; null when none does.</summary>
        internal IReadOnlySet<string>? ItemButtons { get; set; }

        /// <summary>The list's or carousel's picked item, read when a button in <see cref="ItemButtons"/> is pressed.</summary>
        internal Func<object?>? Picked { get; set; }

        /// <summary>The axis a list or a drawn carousel steps along (<see cref="RegionSteps"/>); null for any other region.</summary>
        internal PlanOrientation? Axis { get; set; }

        /// <summary>
        /// For a list or a drawn carousel that keeps its own pick (it binds no <c>selected</c> feed): moves it one item back
        /// (-1) or on (1), scrolling it into view, and says whether it moved. Null when the screen keeps the pick.
        /// </summary>
        internal Func<int, bool>? OwnStep { get; set; }

        /// <summary>The step a press makes along the region (<c>previous</c> or <c>next</c>), or null for a press across it or a region that isn't a row of items.</summary>
        public string? StepFor(Scarlett.Services.PadButton press) => Axis is PlanOrientation axis ? RegionSteps.Along(axis, press) : null;

        /// <summary>
        /// Steps along the region: a list or carousel that keeps its own pick moves it; any other runs its bound
        /// <c>previous</c> or <c>next</c> on the surface's model. False at an end, or when nothing is bound.
        /// </summary>
        public bool Step(string step) => OwnStep != null ? OwnStep(step == RegionSteps.Next ? 1 : -1) : Run(step);

        /// <summary>
        /// Runs the action bound to a button on the surface's model, with the picked item when the action takes it (a list
        /// of the Library's tiles opens its pick with <c>library.open</c>); false when none is bound or it had nothing to do.
        /// </summary>
        public bool Run(string button)
        {
            if (!Buttons.TryGetValue(button, out var action) || _layout.Model is not { } model) return false;
            object? item = ItemButtons != null && ItemButtons.Contains(button) ? Picked?.Invoke() : null;
            return model.Run(action, item);
        }
    }

    /// <summary>One redraw bound to a feed, live while the piece of the tree it belongs to is.</summary>
    internal sealed class FeedWatch
    {
        public FeedWatch(Action refresh) => Refresh = refresh;

        public Action Refresh { get; }
        public bool Alive { get; set; } = true;
    }

    /// <summary>What a piece of a drawn tree owns: its feed watches and what it releases with it (images, templates, lists).</summary>
    internal sealed class Scope : IDisposable
    {
        private List<FeedWatch>? _watches;
        private List<IDisposable>? _owned;

        public void Add(FeedWatch watch) => (_watches ??= new List<FeedWatch>()).Add(watch);

        public void Own(IDisposable owned) => (_owned ??= new List<IDisposable>()).Add(owned);

        public void Dispose()
        {
            if (_watches != null)
                foreach (var watch in _watches) watch.Alive = false;
            if (_owned != null)
                for (int i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
            _watches = null;
            _owned = null;
        }
    }
}
