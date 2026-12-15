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
        private Visual? _visual;
        private bool _shown;

        public FitText()
        {
            Block = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            Children.Add(Block);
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
            Block.TextWrapping = now == TextOverflow.Wrap ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap;
            Block.MaxLines = now == TextOverflow.Wrap ? _maxLines : 1;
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
                Block.Measure(new Size(double.PositiveInfinity, available.Height));
                _natural = Block.DesiredSize.Width;
                return new Size(Math.Min(_natural, available.Width), Block.DesiredSize.Height);
            }
            Block.Measure(available);
            return Block.DesiredSize;
        }

        protected override Size ArrangeOverride(Size final)
        {
            bool scrolling = Now == TextOverflow.Scroll;
            double width = scrolling ? Math.Max(_natural, final.Width) : final.Width;
            Block.Arrange(new Rect(0, 0, width, final.Height));
            var bounds = new Rect(0, 0, final.Width, final.Height);
            if (Clip == null || Clip.Rect != bounds) Clip = new RectangleGeometry { Rect = bounds };
            float travel = scrolling ? (float)Math.Max(0, Math.Ceiling(_natural - final.Width)) : 0;
            if (travel != _travel || (travel > 0 && _visual == null))
            {
                _travel = travel;
                if (travel > 0) Start(travel); else Stop();
            }
            return final;
        }

        /// <summary>Scrolls the words <paramref name="travel"/> to the left and back, again and again, from the start.</summary>
        private void Start(float travel)
        {
            if (!_shown) return;
            _visual ??= ElementCompositionPreview.GetElementVisual(Block);
            ElementCompositionPreview.SetIsTranslationEnabled(Block, true);
            var compositor = _visual.Compositor;
            double delay = Motion.MarqueeDelay.TotalMilliseconds, hold = Motion.MarqueeHold.TotalMilliseconds;
            double run = travel / Motion.MarqueeSpeed * 1000;
            double total = delay + run + hold;
            var linear = compositor.CreateLinearEasingFunction();
            var scroll = compositor.CreateScalarKeyFrameAnimation();
            scroll.InsertKeyFrame(0, 0, linear);
            scroll.InsertKeyFrame((float)(delay / total), 0, linear);
            scroll.InsertKeyFrame((float)((delay + run) / total), -travel, linear);
            scroll.InsertKeyFrame(1, -travel, linear);
            scroll.Duration = TimeSpan.FromMilliseconds(total);
            scroll.IterationBehavior = AnimationIterationBehavior.Forever;
            _visual.StartAnimation("Translation.X", scroll);
        }

        /// <summary>The words back at their start, still.</summary>
        private void Stop()
        {
            _travel = 0;
            if (_visual == null) return;
            _visual.StopAnimation("Translation.X");
            _visual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
    }
}
