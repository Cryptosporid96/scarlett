using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Scarlett.Layout;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Numerics;
using Windows.Foundation;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace Scarlett.Controls
{
    /// <summary>A tab as its blade shows it: its name and a way to make its icon.</summary>
    internal sealed record BladeTab(string Label, Func<FrameworkElement> Icon);

    /// <summary>
    /// The tabs drawn as blades (a frame whose tabStrip has <c>style: blades</c>): every tab the player shows but the open
    /// one is a tall, narrow blade at the screen's edge, those before the open tab at the left and those after it at the
    /// right (<see cref="TabBladeLayout"/> says where), and the open tab's panel (the frame's <c>tabPanel</c>) fills the
    /// room between them. Each blade's edge facing the panel bows gently toward it; the two next to the panel stroke that
    /// edge with the accent and show LB or RB, which open them. Tapping a blade opens its tab.
    ///
    /// A tab change moves the panel and the blades sideways over <see cref="Motion.Normal"/>, on the compositor. Each
    /// element's place for XAML (layout, touches, where the cursor's spatial moves and the focus rings find things) is a
    /// RenderTransform set straight to where it ends, which lays nothing out again; the compositor then slides its visual
    /// from where it was to there (the views' own fade works the same way: LayerFade). So a switch costs a few property
    /// writes, the tabs' views are never laid out again, and everything reads the place it is going to. The panel's width
    /// changes only when a tab is hidden or shown, or the frame's size changes.
    /// </summary>
    internal sealed class TabBlades
    {
        // The edge facing the panel: the accent on the two blades next to it, the border colour on the others.
        private const double AccentStroke = 3, BorderStroke = 1.5;
        // A blade's name and icon away from the panel are dimmed, as the header's icons of the tabs not showing are.
        private const double Dimmed = 0.55;
        // Down the blade: the LB or RB keycap, the icon, and the name running up from near the bottom to below the icon.
        private const double GlyphTop = 24, IconTop = 60, LabelTop = 116, LabelFoot = 32, LabelHeight = 24;

        private readonly Canvas _host;
        private readonly Action<int> _open;
        private readonly List<Blade> _blades = new();
        private bool _on;
        private Grid? _panel;
        private TranslateTransform? _panelShift;
        private Visual? _panelVisual;
        private IReadOnlyList<int> _visible = Array.Empty<int>();
        private int _openTab;
        private double _width, _height;

        /// <param name="host">The shell's element for a blades tab strip: a canvas placed stretched over the frame.</param>
        /// <param name="open">Opens the tab at this place among all the tabs.</param>
        internal TabBlades(Canvas host, Action<int> open)
        {
            _host = host;
            _open = open;
            _host.SizeChanged += (_, e) =>
            {
                _width = e.NewSize.Width;
                _height = e.NewSize.Height;
                Arrange(animate: false);
            };
        }

        /// <summary>The tabs, hidden ones too, in their order; a blade is made for each, once.</summary>
        internal void SetTabs(IReadOnlyList<BladeTab> tabs)
        {
            _host.Children.Clear();
            _blades.Clear();
            for (int i = 0; i < tabs.Count; i++)
            {
                var blade = new Blade(tabs[i]);
                int tab = i;
                blade.Root.Tapped += (_, e) =>
                {
                    if (!blade.Shown) return;
                    e.Handled = true;
                    _open(tab);
                };
                _blades.Add(blade);
                _host.Children.Add(blade.Root);
            }
            Arrange(animate: false);
        }

        /// <summary>
        /// The frame drawn now: whether its tab strip is drawn as blades, and its tab panel (null when it has none). A
        /// frame without blades leaves the canvas out of the tree, so nothing here is drawn.
        /// </summary>
        internal void Attach(bool on, Grid? panel)
        {
            _on = on;
            if (!ReferenceEquals(panel, _panel))
            {
                _panel = on ? panel : null;
                _panelShift = null;
                _panelVisual = null;
                if (_panel != null)
                {
                    _panelShift = new TranslateTransform();
                    _panel.RenderTransform = _panelShift;
                    ElementCompositionPreview.SetIsTranslationEnabled(_panel, true);
                    _panelVisual = ElementCompositionPreview.GetElementVisual(_panel);
                }
            }
            if (on && _host.ActualWidth > 0)
            {
                _width = _host.ActualWidth;
                _height = _host.ActualHeight;
            }
            Arrange(animate: false);
        }

        /// <summary>
        /// The tabs the player shows (by their place among all the tabs, in order) and the open one. With
        /// <paramref name="animate"/> the panel and the blades slide to their new places; otherwise they are put there.
        /// </summary>
        internal void Show(IReadOnlyList<int> visible, int open, bool animate)
        {
            _visible = visible;
            _openTab = open;
            Arrange(animate);
        }

        /// <summary>The theme's colours changed (the accent follows by itself, the rest is painted again).</summary>
        internal void Repaint()
        {
            foreach (var blade in _blades) blade.Paint(force: true);
        }

        /// <summary>A PlayStation pad came or went: LB and RB are drawn again with its faces.</summary>
        internal void RefreshGlyphs()
        {
            foreach (var blade in _blades) blade.Glyph(force: true);
        }

        /// <summary>
        /// What the welcome tour points at for the tabs while the frame draws blades: the blade RB opens, or LB's when
        /// the open tab is the last; null while the frame has none.
        /// </summary>
        internal FrameworkElement? TourTarget
        {
            get
            {
                if (!_on) return null;
                Blade? left = null;
                foreach (var blade in _blades)
                    if (blade.Shown && blade.Place is { Adjacent: true } place)
                    {
                        if (!place.Left) return blade.Root;
                        left = blade;
                    }
                return left?.Root ?? _host;
            }
        }

        private void Arrange(bool animate)
        {
            if (!_on || _width <= 0 || _height <= 0) return;
            double width = Math.Max(0, Metrics.Shell.BladeWidth), curve = Math.Max(0, Metrics.Shell.BladeCurve);
            var next = TabBladeLayout.Arrange(_width, width, _visible, _openTab);
            if (_panel != null)
            {
                // Placed by its left edge and its width once the frame's width is known; its place moves by the transform alone.
                if (_panel.HorizontalAlignment != HorizontalAlignment.Left) _panel.HorizontalAlignment = HorizontalAlignment.Left;
                if (_panel.Width != next.PanelWidth) _panel.Width = next.PanelWidth;
                Slide(_panelVisual!, _panelShift!, next.PanelX, animate);
            }
            for (int i = 0; i < _blades.Count; i++)
            {
                var blade = _blades[i];
                bool shown = Contains(_visible, i);
                var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                if (blade.Root.Visibility != visibility) blade.Root.Visibility = visibility;
                if (!shown)
                {
                    blade.Fold(animate: false, width);
                    continue;
                }
                if (next.Of(i) is not { } place)
                {
                    // The open tab: its blade folds into the panel.
                    blade.Fold(animate, width);
                    continue;
                }
                blade.Draw(place, width, curve, _height);
                double origin = place.Left ? place.X : place.X + width - blade.Root.Width;
                if (blade.Shown) Slide(blade.Visual, blade.Shift, origin, animate);
                else blade.Unfold(origin, animate, width);
            }
        }

        private static bool Contains(IReadOnlyList<int> list, int value)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] == value) return true;
            return false;
        }

        /// <summary>
        /// Moves an element's place to <paramref name="x"/> at once, for XAML, and, with <paramref name="animate"/>, slides
        /// what is drawn there from where it was drawn. A slide under way goes on from where it has got to.
        /// </summary>
        private static void Slide(Visual visual, TranslateTransform shift, double x, bool animate)
        {
            double from = shift.X;
            if (from != x) shift.X = x;
            if (!animate)
            {
                visual.StopAnimation("Translation");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                return;
            }
            if (from == x) return;
            var compositor = visual.Compositor;
            var slide = compositor.CreateVector3KeyFrameAnimation();
            slide.InsertExpressionKeyFrame(0, "this.StartingValue + Vector3(d, 0, 0)");
            slide.InsertKeyFrame(1, Vector3.Zero, Ease(compositor));
            slide.SetScalarParameter("d", (float)(from - x));
            slide.Duration = Motion.Normal;
            visual.StartAnimation("Translation", slide);
        }

        private static CompositionEasingFunction Ease(Compositor compositor) =>
            compositor.CreateCubicBezierEasingFunction(new(0.2f, 0f), new(0f, 1f));

        /// <summary>One tab's blade: its shape and its curved edge, the LB or RB keycap, the icon and the name.</summary>
        private sealed class Blade
        {
            public readonly Canvas Root = new();
            public readonly TranslateTransform Shift = new();
            public readonly Visual Visual;
            private readonly XamlPath _fill = new();
            private readonly XamlPath _edge = new();
            private readonly Grid _glyph = new();
            private readonly Grid _iconBox = new();
            private readonly FrameworkElement _icon;
            private readonly TextBlock _label;
            // The name fades in this box: WinUI refuses an OpacityTransition on an element with a RenderTransform, and
            // the name has one to run up the blade.
            private readonly Canvas _labelBox = new() { IsHitTestVisible = false };
            private (bool Left, bool Outermost, double Width, double Curve, double Height)? _shape;
            private (int Depth, bool Left)? _painted;
            private bool? _glyphLeft;

            /// <summary>Drawn as a blade; false while its tab is open (or hidden), when it is folded away and can't be touched.</summary>
            public bool Shown { get; private set; } = true;

            /// <summary>Where it was last put.</summary>
            public BladePlace? Place { get; private set; }

            public Blade(BladeTab tab)
            {
                Root.RenderTransform = Shift;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, tab.Label);
                _icon = tab.Icon();
                _icon.HorizontalAlignment = HorizontalAlignment.Center;
                _icon.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
                _iconBox.Children.Add(_icon);
                _glyph.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
                _glyph.IsHitTestVisible = false;
                _label = new TextBlock
                {
                    Text = tab.Label,
                    FontSize = TypeRamp.Body,
                    FontWeight = TypeRamp.SemiBold,
                    CharacterSpacing = 40,
                    Height = LabelHeight,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsTextScaleFactorEnabled = false,
                    // Turned to run up the blade, read from the bottom.
                    RenderTransform = new RotateTransform { Angle = -90 },
                };
                _labelBox.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
                _labelBox.Children.Add(_label);
                Root.Children.Add(_fill);
                Root.Children.Add(_edge);
                Root.Children.Add(_glyph);
                Root.Children.Add(_iconBox);
                Root.Children.Add(_labelBox);
                ElementCompositionPreview.SetIsTranslationEnabled(Root, true);
                Visual = ElementCompositionPreview.GetElementVisual(Root);
            }

            /// <summary>Gives the blade its shape, its place's colours and its keycap for <paramref name="place"/>.</summary>
            public void Draw(BladePlace place, double width, double curve, double height)
            {
                Place = place;
                var shape = (place.Left, place.Outermost, width, curve, height);
                if (_shape != shape)
                {
                    _shape = shape;
                    Shape(place.Left, place.Outermost, width, curve, height);
                }
                Paint(force: false);
                Glyph(force: false);
                Canvas.SetZIndex(Root, 100 - place.Depth);
            }

            /// <summary>
            /// The blade's outline and its edge facing the panel, drawn for a blade at the left and turned round for one
            /// at the right. The edge is a quadratic curve bowing <paramref name="curve"/> toward the panel at mid-height.
            /// A blade further in starts where the one outside it ends, half the border's stroke beyond its curve, so
            /// that one's edge shows whole; the outermost blade's outer side is the screen's edge.
            /// </summary>
            private void Shape(bool left, bool outermost, double width, double curve, double height)
            {
                double reach = TabBladeLayout.ControlOffset(curve);
                double inset = outermost ? 0 : BorderStroke / 2;
                double size = width + curve + AccentStroke;
                Root.Width = size;
                Root.Height = height;

                var outline = new PathFigure { StartPoint = new Point(inset, 0), IsClosed = true, IsFilled = true };
                outline.Segments.Add(new LineSegment { Point = new Point(width, 0) });
                outline.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(width + reach, height / 2), Point2 = new Point(width, height) });
                outline.Segments.Add(new LineSegment { Point = new Point(inset, height) });
                if (!outermost)
                    outline.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(inset + reach, height / 2), Point2 = new Point(inset, 0) });
                var fill = new PathGeometry();
                fill.Figures.Add(outline);
                _fill.Data = fill;

                var line = new PathFigure { StartPoint = new Point(width, 0), IsClosed = false, IsFilled = false };
                line.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(width + reach, height / 2), Point2 = new Point(width, height) });
                var edge = new PathGeometry();
                edge.Figures.Add(line);
                _edge.Data = edge;

                // A blade at the right is the same shape turned round.
                Transform? mirror = left ? null : new ScaleTransform { ScaleX = -1, CenterX = size / 2 };
                _fill.RenderTransform = mirror;
                _edge.RenderTransform = left ? null : new ScaleTransform { ScaleX = -1, CenterX = size / 2 };

                // The keycap and the icon sit across the blade's top, the name down its middle, where the edge has bowed
                // furthest; a curved outer side moves the middle over as far as the edge.
                double Across(double y, double inside) =>
                    (outermost ? TabBladeLayout.Bulge(y, height, curve) / 2 : TabBladeLayout.Bulge(y, height, curve)) + inside;
                double Mirror(double x, double elementWidth) => left ? x : size - x - elementWidth;
                _glyph.Width = width;
                _iconBox.Width = width;
                Canvas.SetLeft(_glyph, Mirror(Across(GlyphTop, 0), width));
                Canvas.SetTop(_glyph, GlyphTop);
                Canvas.SetLeft(_iconBox, Mirror(Across(IconTop, 0), width));
                Canvas.SetTop(_iconBox, IconTop);
                double length = Math.Max(0, height - LabelTop - LabelFoot);
                _label.Width = length;
                double middle = Across(height / 2, width / 2);
                // Turned about its top left corner, the name runs up from (left, foot) and is LabelHeight across.
                Canvas.SetLeft(_label, (left ? middle : size - middle) - LabelHeight / 2);
                Canvas.SetTop(_label, height - LabelFoot);
            }

            /// <summary>
            /// The colours for its place: the fill a step from <c>surface</c> toward <c>surfaceRaised</c> per blade out
            /// from the panel, the edge in the accent next to the panel (the shared brush, which follows the accent) and
            /// the border colour further out, and the name and icon at full strength next to the panel, dimmed further out.
            /// </summary>
            public void Paint(bool force)
            {
                if (Place is not { } place) return;
                var key = (place.Depth, place.Left);
                if (!force && _painted == key) return;
                _painted = key;
                _fill.Fill = Palette.Paint(Palette.Mix(Palette.Surface, Palette.SurfaceRaised, TabBladeLayout.FillStep(place.Depth)));
                _edge.Stroke = place.Adjacent ? Palette.AccentBrush : Palette.Paint(Palette.Border);
                _edge.StrokeThickness = place.Adjacent ? AccentStroke : BorderStroke;
                var ink = Palette.Paint(place.Adjacent ? Palette.Text : Palette.TextSecondary);
                _label.Foreground = ink;
                switch (_icon)
                {
                    case IconElement icon: icon.Foreground = ink; break;
                    case TextBlock words: words.Foreground = ink; break;
                }
                double strength = place.Adjacent ? 1 : Dimmed;
                _labelBox.Opacity = strength;
                _icon.Opacity = strength;
                _glyph.Opacity = place.Adjacent ? 1 : 0;
            }

            /// <summary>The LB or RB keycap for its side, made again when the side changes or the pad's faces do.</summary>
            public void Glyph(bool force)
            {
                if (Place is not { } place || (!force && _glyphLeft == place.Left)) return;
                _glyphLeft = place.Left;
                _glyph.Children.Clear();
                var cap = PadPanel.Glyph(place.Left ? "LB" : "RB");
                cap.HorizontalAlignment = HorizontalAlignment.Center;
                _glyph.Children.Add(cap);
            }

            /// <summary>Comes out of the panel at <paramref name="origin"/>: from a little way toward the panel, fading in.</summary>
            public void Unfold(double origin, bool animate, double width)
            {
                Shown = true;
                Root.IsHitTestVisible = true;
                Shift.X = origin;
                if (!animate)
                {
                    Visual.StopAnimation("Translation");
                    Visual.StopAnimation("Opacity");
                    Visual.Properties.InsertVector3("Translation", Vector3.Zero);
                    Visual.Opacity = 1;
                    return;
                }
                var compositor = Visual.Compositor;
                var slide = compositor.CreateVector3KeyFrameAnimation();
                slide.InsertKeyFrame(0, new Vector3((float)Toward(width), 0, 0));
                slide.InsertKeyFrame(1, Vector3.Zero, Ease(compositor));
                slide.Duration = Motion.Normal;
                Visual.StartAnimation("Translation", slide);
                Visual.StartAnimation("Opacity", Fade(compositor, 1));
            }

            /// <summary>Folds into the panel: it slides a little way toward the panel and fades out, and can't be touched.</summary>
            public void Fold(bool animate, double width)
            {
                if (!Shown) return;
                Shown = false;
                Root.IsHitTestVisible = false;
                if (!animate)
                {
                    Visual.StopAnimation("Translation");
                    Visual.StopAnimation("Opacity");
                    Visual.Opacity = 0;
                    return;
                }
                var compositor = Visual.Compositor;
                var slide = compositor.CreateVector3KeyFrameAnimation();
                slide.InsertExpressionKeyFrame(0, "this.StartingValue");
                slide.InsertExpressionKeyFrame(1, "this.StartingValue + Vector3(d, 0, 0)", Ease(compositor));
                slide.SetScalarParameter("d", (float)Toward(width));
                slide.Duration = Motion.Normal;
                Visual.StartAnimation("Translation", slide);
                Visual.StartAnimation("Opacity", Fade(compositor, 0));
            }

            /// <summary>Half a blade toward the panel from this blade's side.</summary>
            private double Toward(double width) => Place is { Left: false } ? -width / 2 : width / 2;

            private static ScalarKeyFrameAnimation Fade(Compositor compositor, float to)
            {
                var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(1, to, Ease(compositor));
                fade.Duration = Motion.Normal;
                return fade;
            }
        }
    }
}
