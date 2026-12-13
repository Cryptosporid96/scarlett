using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;

namespace Scarlett.Controls
{
    /// <summary>
    /// A soft glow in the art's colour behind a card. The element takes the card's own slot, behind the card, and the
    /// glow draws past it on every side. It is one stretched picture of a blurred square tinted with the colour, so a
    /// page full of them costs the same as a page full of small images. Only a scroller, a rounded corner or a clip
    /// above it cuts the glow off.
    /// </summary>
    internal sealed class CardGlow
    {
        // How far the glow reaches past the card, and how far it sits below centre so more of it shows under the card.
        internal const float Spread = 40;
        private const float Drop = 6;
        internal const float BottomBleed = Spread + Drop;
        // The mask picture: its square's edge is 64 pixels in from the picture's edge, and the picture is 256 wide.
        private const float MaskMargin = 64, MaskInset = 127;
        private static double Resting => Effects.CardGlowResting;
        private static double Focused => Effects.CardGlowFocused;
        // Grey art still gets a faint glow so its card doesn't look switched off beside the others.
        private const double GreyLevel = 0.3;

        private static LoadedImageSurface? _mask;
        private static CompositionNineGridBrush? _shape;

        private readonly Grid _element = new() { IsHitTestVisible = false, Opacity = 0 };
        // The glow's visual hangs off a child of its own: an element that fades or moves through its XAML
        // properties (as this one does, and the Home row's does) can't also hand out its composition visual.
        private readonly Canvas _host = new();
        private CompositionColorBrush? _colour;
        private SpriteVisual? _visual;
        private ExpressionAnimation? _followSize;
        private string? _path;
        private ArtTone? _tone;
        private bool _focused;
        private double _intensity = 1;

        internal CardGlow()
        {
            _element.Children.Add(_host);
            _element.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
        }

        internal FrameworkElement Element => _element;

        /// <summary>A theme-specific multiplier; zero hides the glow.</summary>
        internal void SetIntensity(double intensity)
        {
            intensity = Math.Clamp(intensity, 0, 1);
            if (_intensity == intensity) return;
            _intensity = intensity;
            Apply();
        }

        /// <summary>Lets a compositor-sized tile drive the glow instead of its XAML host's layout size.</summary>
        internal void FollowSize(ExpressionAnimation size)
        {
            _followSize = size;
            if (_visual != null)
            {
                _visual.RelativeSizeAdjustment = Vector2.Zero;
                _visual.StartAnimation("Size", size);
            }
        }

        /// <summary>The local art file the colour comes from. Null hides the glow.</summary>
        internal void SetArt(string? path)
        {
            if (path == _path) return;
            _path = path;
            if (path == null) { _tone = null; Apply(); }
            else if (ArtTones.Cached(path) is ArtTone tone) { _tone = tone; Apply(); }
            else _ = LoadAsync(path);
        }

        /// <summary>Stronger while the card has focus.</summary>
        internal void SetFocused(bool focused)
        {
            if (_focused == focused) return;
            _focused = focused;
            Apply();
        }

        private async Task LoadAsync(string path)
        {
            var tone = await ArtTones.GetAsync(path);
            // The card may have been given other art, or recycled, while this one was being sampled.
            if (path != _path) return;
            _tone = tone;
            Apply();
        }

        private void Apply()
        {
            if (_tone is not ArtTone tone || _intensity <= 0) { _element.Opacity = 0; return; }
            try
            {
                if (_colour == null && !Attach()) return;
                _colour!.Color = tone.Glow;
                _element.Opacity = _intensity * (_focused ? Focused : Resting) * (GreyLevel + (1 - GreyLevel) * Math.Clamp(tone.Strength, 0, 1));
            }
            catch (Exception ex) { DebugLogger.Log($"[Glow] {ex.Message}"); }
        }

        /// <summary>Builds the glow's visual the first time there is a colour to show.</summary>
        private bool Attach()
        {
            var compositor = ElementCompositionPreview.GetElementVisual(_host).Compositor;
            if (_shape == null)
            {
                var picture = typeof(CardGlow).Assembly.GetManifestResourceStream("Scarlett.CardGlow.png");
                if (picture == null) return false;
                _mask = LoadedImageSurface.StartLoadFromStream(picture.AsRandomAccessStream());
                var surface = compositor.CreateSurfaceBrush(_mask);
                surface.Stretch = CompositionStretch.Fill;
                // Corners and edges keep their size and only the middle stretches, so the falloff is the same width
                // around a wide tile, a tall cover and the big feature tile.
                _shape = compositor.CreateNineGridBrush();
                _shape.Source = surface;
                _shape.SetInsets(MaskInset);
                _shape.SetInsetScales(Spread / MaskMargin);
            }
            _colour = compositor.CreateColorBrush();
            var tinted = compositor.CreateMaskBrush();
            tinted.Source = _colour;
            tinted.Mask = _shape;
            var visual = _visual = compositor.CreateSpriteVisual();
            visual.Brush = tinted;
            // The card's size plus the spread on every side, whatever size the card is given later.
            visual.Size = new Vector2(Spread * 2);
            visual.Offset = new Vector3(-Spread, -Spread + Drop, 0);
            if (_followSize == null) visual.RelativeSizeAdjustment = Vector2.One;
            else visual.StartAnimation("Size", _followSize);
            ElementCompositionPreview.SetElementChildVisual(_host, visual);
            return true;
        }
    }
}
