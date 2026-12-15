using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Scarlett.Theming;
using System;
using System.Numerics;
using Windows.Foundation;

namespace Scarlett.Controls
{
    /// <summary>What a <see cref="FitText"/> does with words that don't fit on its line.</summary>
    internal enum TextOverflow
    {
        /// <summary>One line, ending in "…" (as every row's text did before).</summary>
        Trim,
        /// <summary>Wraps onto more lines (<see cref="FitText.MaxLines"/>, 0 for no limit), ending in "…" past them.</summary>
        Wrap,
        /// <summary>
        /// One line that scrolls sideways when it doesn't fit: it waits <see cref="Motion.MarqueeDelay"/>, moves at
        /// <see cref="Motion.MarqueeSpeed"/> until its end shows, holds there <see cref="Motion.MarqueeHold"/>, jumps back
        /// to the start, and goes again. With motion off (<see cref="Motion.Scale"/> 0) it wraps instead.
        /// </summary>
        Scroll,
    }

    /// <summary>
    /// A row's (or a tile's) title or description that never hides what it says for good: one line with "…" while its
    /// row doesn't have the cursor, and its whole text while it does, wrapped (<see cref="TextOverflow.Wrap"/>) or
    /// scrolled sideways (<see cref="TextOverflow.Scroll"/>). Every menu row builds its words with this part, so a theme
    /// changes how they behave in one place: the <c>marqueeDelay</c>, <c>marqueeSpeed</c> and <c>marqueeHold</c> tokens,
    /// and a layout text node's <c>overflow</c> and <c>focusOnly</c> (docs/layout-renderer.md).
    /// The words are <see cref="Block"/>'s: set its size, weight and color there. Opacity is the part's own.
    /// </summary>
    internal sealed class FitText : Panel
    {
        private TextOverflow _overflow = TextOverflow.Trim;
        private bool _focusOnly = true;
        private bool _focused;
        private int _maxLines;
        /// <summary>The words' width on one line, measured while scrolling.</summary>
        private double _natural;
        /// <summary>How far the words move: how much wider than the part they are (0: they fit, or aren't scrolling).</summary>
        private float _travel;
        private bool _shown;
        /// <summary>Holds the words (measured whole while they scroll, when <see cref="_window"/> draws them instead).</summary>
        private readonly Border _holder = new();
        // While scrolling: a window onto the words (a visual surface whose source offset moves), drawn through a mask that
        // fades the cut edges. Made once, kept for the next scroll.
        private CompositionVisualSurface? _surface;
        private SpriteVisual? _window;
        private CompositionLinearGradientBrush? _fade;
        private CompositionColorGradientStop? _leftEdge, _rightEdge;

        public FitText()
        {
            Block = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            _holder.Child = Block;
            Children.Add(_holder);
            Loaded += (_, _) =>
            {
                if (_shown) return; // Loaded again without Unloaded (moved in the tree): already listening
                _shown = true;
                Motion.Changed += Apply;
                Apply();
            };
            Unloaded += (_, _) =>
            {
                // Moved in the tree: WinUI can raise the new place's Loaded before the old place's Unloaded.
                if (!_shown || IsLoaded) return;
                _shown = false;
                Motion.Changed -= Apply;
                Stop();
            };
        }

        /// <summary>The words, drawn by this TextBlock: set its font, color and alignment there.</summary>
        public TextBlock Block { get; }

        public string Text
        {
            get => Block.Text;
            set
            {
                if (Block.Text == value) return;
                Block.Text = value;
                InvalidateMeasure();
            }
        }

        /// <summary>What happens to words that don't fit, while the part shows them whole (see <see cref="FocusOnly"/>).</summary>
        public TextOverflow Overflow
        {
            get => _overflow;
            set { if (_overflow != value) { _overflow = value; Apply(); } }
        }

        /// <summary>
        /// True (the default): <see cref="Overflow"/> applies only while <see cref="Focused"/>; otherwise one line with
        /// "…". False: it always applies (a wrapped text that isn't in a row).
        /// </summary>
        public bool FocusOnly
        {
            get => _focusOnly;
            set { if (_focusOnly != value) { _focusOnly = value; Apply(); } }
        }

        /// <summary>The row or tile the words are on has the cursor.</summary>
        public bool Focused
        {
            get => _focused;
            set { if (_focused != value) { _focused = value; Apply(); } }
        }

        /// <summary>
        /// While <see cref="Overflow"/> doesn't apply (not focused): this many lines with "…" (1, the default, is one line;
        /// a tile's name that has room for two can rest on two).
        /// </summary>
        public int RestingLines
        {
            get => _restingLines;
            set { if (_restingLines != value) { _restingLines = Math.Max(1, value); Apply(); } }
        }
        private int _restingLines = 1;

        /// <summary>Wrapped words: at most this many lines (0: no limit).</summary>
        public int MaxLines
        {
            get => _maxLines;
            set { if (_maxLines != value) { _maxLines = value; Apply(); } }
        }

        /// <summary>What the words do now: <see cref="Overflow"/> while it applies, scrolling as wrapping with motion off.</summary>
        private TextOverflow Now
        {
            get
            {
                if (_focusOnly && !_focused) return TextOverflow.Trim;
                return _overflow == TextOverflow.Scroll && Motion.Scale <= 0 ? TextOverflow.Wrap : _overflow;
            }
        }

        private void Apply()
        {
            var now = Now;
            bool resting = now == TextOverflow.Trim && _focusOnly && !_focused && _restingLines > 1;
            Block.TextWrapping = now == TextOverflow.Wrap || resting ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap;
            Block.MaxLines = now == TextOverflow.Wrap ? _maxLines : resting ? _restingLines : 1;
            // Scrolled words are drawn whole and clipped by the part; the others end in "…" where they stop.
            Block.TextTrimming = now == TextOverflow.Scroll ? TextTrimming.None : TextTrimming.CharacterEllipsis;
            if (now != TextOverflow.Scroll) Stop();
            InvalidateMeasure();
            InvalidateArrange();
        }

        protected override Size MeasureOverride(Size available)
        {
            if (Now == TextOverflow.Scroll)
            {
                // The words' own width, then as much of it as there is room for.
                _holder.Measure(new Size(double.PositiveInfinity, available.Height));
                _natural = _holder.DesiredSize.Width;
                return new Size(Math.Min(_natural, available.Width), _holder.DesiredSize.Height);
            }
            _holder.Measure(available);
            return _holder.DesiredSize;
        }

        protected override Size ArrangeOverride(Size final)
        {
            bool scrolling = Now == TextOverflow.Scroll;
            double width = scrolling ? Math.Max(_natural, final.Width) : final.Width;
            _holder.Arrange(new Rect(0, 0, width, final.Height));
            var bounds = new Rect(0, 0, final.Width, final.Height);
            if (Clip == null || Clip.Rect != bounds) Clip = new RectangleGeometry { Rect = bounds };
            float travel = scrolling ? (float)Math.Max(0, Math.Ceiling(_natural - final.Width)) : 0;
            if (travel != _travel)
            {
                _travel = travel;
                if (travel > 0) Start(travel, new Vector2((float)final.Width, (float)final.Height)); else Stop();
            }
            return final;
        }

        /// <summary>
        /// Scrolls the words <paramref name="travel"/> to the left and back, again and again, from the start: the window
        /// (<paramref name="size"/>) moves along them, faded at the right edge where words go on, and at the left edge too
        /// while some have scrolled out.
        /// </summary>
        private void Start(float travel, Vector2 size)
        {
            if (!_shown) return;
            var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
            if (_window == null)
            {
                _surface = compositor.CreateVisualSurface();
                _surface.SourceVisual = ElementCompositionPreview.GetElementVisual(Block);
                var words = compositor.CreateSurfaceBrush(_surface);
                words.Stretch = CompositionStretch.None;
                words.HorizontalAlignmentRatio = 0;
                words.VerticalAlignmentRatio = 0;
                _fade = compositor.CreateLinearGradientBrush();
                _fade.MappingMode = CompositionMappingMode.Absolute;
                var mask = compositor.CreateMaskBrush();
                mask.Source = words;
                mask.Mask = _fade;
                _window = compositor.CreateSpriteVisual();
                _window.Brush = mask;
            }
            // Each edge fades over as much of the words as is hidden past it, at most a letter or so (from the words' size,
            // so it follows a theme's type sizes): the right edge while words go on, the left once some have scrolled out,
            // and neither over words that are in fact all there (a title a few pixels too wide, the end of the scroll).
            float edge = (float)Math.Min(Block.FontSize * 1.25, size.X / 4);
            if (_leftEdge == null || _rightEdge == null)
            {
                _leftEdge = compositor.CreateColorGradientStop(0, Colors.White);
                _rightEdge = compositor.CreateColorGradientStop(1, Colors.White);
                _fade!.ColorStops.Add(compositor.CreateColorGradientStop(0, Colors.Transparent));
                _fade.ColorStops.Add(_leftEdge);
                _fade.ColorStops.Add(_rightEdge);
                _fade.ColorStops.Add(compositor.CreateColorGradientStop(1, Colors.Transparent));
            }
            _fade!.StartPoint = Vector2.Zero;
            _fade.EndPoint = new Vector2(size.X, 0);
            _surface!.SourceSize = size;
            _surface.SourceOffset = Vector2.Zero;
            _window.Size = size;
            ElementCompositionPreview.SetElementChildVisual(this, _window);
            // The words' own drawing is hidden at the composition level, not with XAML's Opacity: XAML doesn't draw an
            // element at Opacity 0 at all, and the window would show nothing.
            ElementCompositionPreview.GetElementVisual(Block).Opacity = 0;

            double delay = Motion.MarqueeDelay.TotalMilliseconds, hold = Motion.MarqueeHold.TotalMilliseconds;
            double run = travel / Motion.MarqueeSpeed * 1000;
            double total = delay + run + hold;
            float Key(double ms) => (float)(ms / total);
            var linear = compositor.CreateLinearEasingFunction();
            var scroll = compositor.CreateScalarKeyFrameAnimation();
            scroll.InsertKeyFrame(0, 0, linear);
            scroll.InsertKeyFrame(Key(delay), 0, linear);
            scroll.InsertKeyFrame(Key(delay + run), travel, linear);
            scroll.InsertKeyFrame(1, travel, linear);
            scroll.Duration = TimeSpan.FromMilliseconds(total);
            scroll.IterationBehavior = AnimationIterationBehavior.Forever;
            _surface.StartAnimation("SourceOffset.X", scroll);
            // The edges follow the scroll: how far it has gone (hidden on the left) and how far it has to go (on the right).
            var left = compositor.CreateExpressionAnimation("Min(s.SourceOffset.X, e) / w");
            var right = compositor.CreateExpressionAnimation("1 - Min(t - s.SourceOffset.X, e) / w");
            foreach (var edgeFollows in new[] { left, right })
            {
                edgeFollows.SetReferenceParameter("s", _surface);
                edgeFollows.SetScalarParameter("e", edge);
                edgeFollows.SetScalarParameter("w", size.X);
                edgeFollows.SetScalarParameter("t", travel);
            }
            _leftEdge.StartAnimation("Offset", left);
            _rightEdge.StartAnimation("Offset", right);
        }

        /// <summary>The words back at their start, still, drawn by their own TextBlock again.</summary>
        private void Stop()
        {
            _travel = 0;
            if (_window == null) return;
            _surface?.StopAnimation("SourceOffset.X");
            _leftEdge?.StopAnimation("Offset");
            _rightEdge?.StopAnimation("Offset");
            ElementCompositionPreview.SetElementChildVisual(this, null);
            ElementCompositionPreview.GetElementVisual(Block).Opacity = 1;
        }
    }
}
