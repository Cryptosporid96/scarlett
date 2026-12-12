using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using System;
using System.Numerics;

namespace Scarlett.Controls
{
    /// <summary>
    /// Shows and hides a whole layer of the page (a tab's view, the backdrop behind Home) on the compositor, leaving the
    /// element's own Opacity at 1. XAML stops drawing an element whose Opacity is 0 and draws all of it again in the one
    /// frame it comes back, which was 40–75 ms per tab switch on the Ally at 7 W; hidden this way the layer stays drawn
    /// and coming back costs nothing on the UI thread. The compositor doesn't draw a visual that isn't visible, so a
    /// hidden layer costs the GPU nothing either.
    ///
    /// The layer's slide is here too: Windows doesn't hand out the visual of an element that uses XAML's own
    /// TranslationTransition or OpacityTransition, so a layer faded here must not be given either.
    /// </summary>
    internal sealed class LayerFade
    {
        private readonly Visual _visual;
        private readonly Action? _onAway;
        private bool _shown;
        // Off the screen's drawing list: the fade out has ended.
        private bool _away;
        private Vector3 _at;
        // Asked to go and not yet gone.
        private bool _fadingOut;
        // Counts the changes: a fade out that ends after the layer was asked for again leaves it visible.
        private int _change;
        // The fades, the slide and their easing, made once and started again on each change: an animation is a template
        // that the compositor copies as it starts, so setting the slide's end for the next change leaves a running one
        // alone. Making them anew cost every tab switch a dozen calls into the compositor for each layer that moved.
        private ScalarKeyFrameAnimation? _fadeIn, _fadeOut;
        private Vector3KeyFrameAnimation? _slide;
        private CompositionEasingFunction? _ease;

        /// <param name="aside">Where the layer rests while hidden, from its place when shown.</param>
        /// <param name="away">Called when the layer has faded out and is off the screen.</param>
        internal LayerFade(UIElement layer, bool shown, Vector3 aside = default, Action? away = null)
        {
            _onAway = away;
            ElementCompositionPreview.SetIsTranslationEnabled(layer, true);
            _visual = ElementCompositionPreview.GetElementVisual(layer);
            _shown = shown;
            _away = !shown;
            _at = shown ? Vector3.Zero : aside;
            _visual.Opacity = shown ? 1 : 0;
            _visual.IsVisible = shown;
            _visual.Properties.InsertVector3("Translation", _at);
        }

        /// <summary>Fading out: asked to go, and still on the screen.</summary>
        internal bool FadingOut => _fadingOut;

        /// <summary>What the compositor has, for the developer's tab walk: "1.00 visible".</summary>
        internal string State => FormattableString.Invariant($"{_visual.Opacity:F2} {(_visual.IsVisible ? "visible" : "hidden")}");

        /// <summary>
        /// Fades the layer in to its place, or out to <paramref name="aside"/>. A layer that stays hidden only takes its
        /// new resting place, so it comes in from the right side the next time.
        /// </summary>
        /// <returns>Whether the layer started to fade out.</returns>
        internal bool Show(bool shown, TimeSpan duration, Vector3 aside = default)
        {
            var to = shown ? Vector3.Zero : aside;
            if (shown == _shown)
            {
                if (to != _at) Slide(to, duration);
                return false;
            }
            _shown = shown;
            int change = ++_change;
            var compositor = _visual.Compositor;
            _fadingOut = !shown;
            if (shown)
            {
                _visual.IsVisible = true;
                _away = false;
            }
            var fade = shown ? _fadeIn : _fadeOut;
            if (fade == null)
            {
                fade = compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(1, shown ? 1 : 0, Ease(compositor));
                if (shown) _fadeIn = fade;
                else _fadeOut = fade;
            }
            fade.Duration = AtLeastOne(duration);
            var batch = shown ? null : compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            _visual.StartAnimation("Opacity", fade);
            if (to != _at) Slide(to, duration);
            if (batch == null) return false;
            batch.Completed += (_, _) =>
            {
                if (change != _change) return;
                _fadingOut = false;
                _visual.IsVisible = false;
                _away = true;
                _onAway?.Invoke();
            };
            batch.End();
            return true;
        }

        private void Slide(Vector3 to, TimeSpan duration)
        {
            _at = to;
            if (_away)
            {
                // Nobody sees it move: put it there.
                _visual.StopAnimation("Translation");
                _visual.Properties.InsertVector3("Translation", to);
                return;
            }
            var compositor = _visual.Compositor;
            var slide = _slide ??= compositor.CreateVector3KeyFrameAnimation();
            // A key frame put in at the same place takes the place of the one there.
            slide.InsertKeyFrame(1, to, Ease(compositor));
            slide.Duration = AtLeastOne(duration);
            _visual.StartAnimation("Translation", slide);
        }

        private CompositionEasingFunction Ease(Compositor compositor) =>
            _ease ??= compositor.CreateCubicBezierEasingFunction(new(0.2f, 0f), new(0f, 1f));

        private static TimeSpan AtLeastOne(TimeSpan duration) =>
            duration < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : duration;
    }
}
