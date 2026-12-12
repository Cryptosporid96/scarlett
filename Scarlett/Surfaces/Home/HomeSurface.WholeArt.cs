using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Numerics;

namespace Scarlett.Surfaces
{
    // Home's art shown whole (Blades): between the blades Home is much narrower than the screen, so the art cut to fill
    // its height lost a large part of each side. There the whole art spans Home's width at the top and its lower edge
    // fades into a blurred, darkened copy of itself that fills the rest of Home. The shell turns it on for a frame that
    // draws its tabs as blades (ShowWholeArt); everywhere else Home's art is as it was.
    internal sealed partial class HomeSurface
    {
        /// <summary>The art is drawn whole, fading into its own blur (a blades frame), rather than cut to fill the banner.</summary>
        private bool _wholeArt;

        // Behind: the art decoded small and stretched to fill Home, under in-app acrylic, which blurs and darkens it.
        private Image? _wholeBlur;
        private Border? _wholeTint;
        // In front: the art itself, a sprite per picture so a new one fades in over the last, each masked to fade out at its foot.
        private Grid? _wholeHost;
        private ContainerVisual? _wholeSprites;
        private WholeArt? _wholeFront;
        private WholeArt? _wholeBack;

        /// <summary>One picture shown whole: its sprite and the surface it draws, with the picture's own proportions once loaded.</summary>
        private sealed class WholeArt(SpriteVisual sprite, LoadedImageSurface surface)
        {
            public SpriteVisual Sprite { get; } = sprite;
            public LoadedImageSurface Surface { get; } = surface;
            public double Aspect { get; set; } // height / width; 0 until loaded
        }

        // The art's foot fades out over its lower part, easing: clear most of the way, thinning near the edge.
        private const float FadeFrom = 0.62f;

        /// <summary>
        /// Shows Home's art whole, fading into its blur (<paramref name="whole"/>), or as the banner it otherwise is. The shell
        /// calls this for each frame it draws: on with a blades frame.
        /// </summary>
        public void ShowWholeArt(bool whole)
        {
            if (whole == _wholeArt) return;
            _wholeArt = whole;
            if (whole) MakeWholeArt();
            if (_wholeHost != null)
            {
                var shown = whole ? Visibility.Visible : Visibility.Collapsed;
                _wholeBlur!.Visibility = _wholeTint!.Visibility = _wholeHost.Visibility = shown;
            }
            HeroA.Visibility = HeroB.Visibility = whole ? Visibility.Collapsed : Visibility.Visible;
            DebugLogger.Log($"[Home] art: {(whole ? "whole, fading into its blur" : "banner")}");
            if (whole) ShowWholeArtFor(_heroPath);
            FitHero();
        }

        private void MakeWholeArt()
        {
            if (_wholeHost != null) return;
            _wholeBlur = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = Motion.Slow } };
            _wholeTint = new Border
            {
                IsHitTestVisible = false,
                Background = new AcrylicBrush
                {
                    TintColor = Palette.Background, TintOpacity = 0.55, TintLuminosityOpacity = 0.65,
                    FallbackColor = Palette.Alpha(Palette.Background, 0xD0),
                },
            };
            _wholeHost = new Grid { IsHitTestVisible = false };
            // Behind the banner's own pictures (hidden while the art is whole), so the Quick Resume clip still plays over it.
            int at = HeroHost.Children.IndexOf(HeroA);
            HeroHost.Children.Insert(at, _wholeHost);
            HeroHost.Children.Insert(at, _wholeTint);
            HeroHost.Children.Insert(at, _wholeBlur);
            var visual = ElementCompositionPreview.GetElementVisual(_wholeHost);
            _wholeSprites = visual.Compositor.CreateContainerVisual();
            ElementCompositionPreview.SetElementChildVisual(_wholeHost, _wholeSprites);
            _wholeHost.SizeChanged += (_, _) => SizeWholeArt();
        }

        /// <summary>Puts <paramref name="path"/> up whole, fading in over the last picture; null fades the art out.</summary>
        private void ShowWholeArtFor(string? path)
        {
            if (!_wholeArt || _wholeSprites == null) return;
            _wholeBlur!.Source = path != null ? new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 96 } : null;
            _wholeBlur.Opacity = path != null ? 1 : 0;

            var compositor = _wholeSprites.Compositor;
            if (_wholeBack != null) Drop(_wholeBack);
            _wholeBack = _wholeFront;
            _wholeFront = null;
            if (_wholeBack != null) FadeTo(_wholeBack.Sprite, 0);
            if (path == null) return;

            var surface = LoadedImageSurface.StartLoadFromUri(new Uri(path));
            var art = new WholeArt(compositor.CreateSpriteVisual(), surface);
            var picture = compositor.CreateSurfaceBrush(surface);
            picture.Stretch = CompositionStretch.Fill;
            var foot = compositor.CreateLinearGradientBrush();
            foot.StartPoint = new Vector2(0, 0);
            foot.EndPoint = new Vector2(0, 1);
            foot.ColorStops.Add(compositor.CreateColorGradientStop(0, Colors.White));
            foot.ColorStops.Add(compositor.CreateColorGradientStop(FadeFrom, Colors.White));
            foot.ColorStops.Add(compositor.CreateColorGradientStop(FadeFrom + (1 - FadeFrom) * 0.45f, Windows.UI.Color.FromArgb(150, 255, 255, 255)));
            foot.ColorStops.Add(compositor.CreateColorGradientStop(1, Windows.UI.Color.FromArgb(0, 255, 255, 255)));
            var masked = compositor.CreateMaskBrush();
            masked.Source = picture;
            masked.Mask = foot;
            art.Sprite.Brush = masked;
            art.Sprite.Opacity = 0;
            _wholeSprites.Children.InsertAtTop(art.Sprite);
            _wholeFront = art;
            surface.LoadCompleted += (s, e) =>
            {
                if (e.Status != LoadedImageSourceLoadStatus.Success || s.DecodedSize.Width <= 0) return;
                art.Aspect = s.DecodedSize.Height / s.DecodedSize.Width;
                SizeWholeArt();
                if (art == _wholeFront) FadeTo(art.Sprite, 1);
            };
        }

        /// <summary>Each picture as wide as Home and as tall as its proportions make it, from the top.</summary>
        private void SizeWholeArt()
        {
            if (_wholeHost == null) return;
            float width = (float)_wholeHost.ActualWidth;
            foreach (var art in new[] { _wholeFront, _wholeBack })
                if (art is { Aspect: > 0 }) art.Sprite.Size = new Vector2(width, (float)(width * art.Aspect));
        }

        private static void FadeTo(Visual visual, float opacity)
        {
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, opacity);
            fade.Duration = Motion.Slow;
            visual.StartAnimation(nameof(Visual.Opacity), fade);
        }

        private void Drop(WholeArt art)
        {
            _wholeSprites?.Children.Remove(art.Sprite);
            art.Sprite.Brush?.Dispose();
            art.Sprite.Dispose();
            art.Surface.Dispose();
        }
    }
}
