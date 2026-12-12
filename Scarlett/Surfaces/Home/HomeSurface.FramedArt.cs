using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using Windows.UI;

namespace Scarlett.Surfaces
{
    // Home's art framed (Blades): between the blades Home is much narrower than the screen, and art cut to fill it lost a
    // large part of each side. There the art is shown whole instead, as a rounded card across the top of Home, with the
    // game's logo on its lower left over a shade, the line and the buttons under it, and Home's background behind it
    // tinted from the art's own colour. The shell turns it on for a frame that draws its tabs as blades (ShowFramedArt);
    // everywhere else Home's art is the banner it always was.
    internal sealed partial class HomeSurface
    {
        /// <summary>The art is drawn as a framed card (a blades frame), rather than as the banner.</summary>
        private bool _framedArt;

        private Grid? _framedHost;
        private FramedSlide? _framedFront, _framedBack;
        private Microsoft.UI.Xaml.Shapes.Rectangle? _heroLegibility;

        /// <summary>One game's look: the tinted background and the card. Two of them take turns, so a new game fades in over the last.</summary>
        private sealed class FramedSlide
        {
            public required Grid Root;
            public required GradientStop TintTop;
            public required Border Card;
            public double Aspect = HomeFramedArt.DefaultAspect; // width / height, the picture's own once it's open
            public string? Path;
        }

        /// <summary>
        /// Shows Home's art as a framed card over a tinted background (<paramref name="framed"/>), or as the banner it
        /// otherwise is. The shell calls this for each frame it draws: on with a blades frame.
        /// </summary>
        public void ShowFramedArt(bool framed)
        {
            if (framed == _framedArt) return;
            _framedArt = framed;
            if (framed) MakeFramedArt();
            if (_framedHost != null) _framedHost.Visibility = framed ? Visibility.Visible : Visibility.Collapsed;
            HeroA.Visibility = HeroB.Visibility = framed ? Visibility.Collapsed : Visibility.Visible;
            // The banner's darkening behind the hero's text would darken the card's left side: the card has its own shade.
            if (_heroLegibility != null) _heroLegibility.Visibility = framed ? Visibility.Collapsed : Visibility.Visible;
            DebugLogger.Log($"[Home] art: {(framed ? "framed" : "banner")}");
            if (framed) ShowFramedArtFor(_heroPath);
            FitHero();
        }

        private void MakeFramedArt()
        {
            if (_framedHost != null) return;
            _framedHost = new Grid { IsHitTestVisible = false };
            _framedFront = MakeSlide();
            _framedBack = MakeSlide();
            _framedHost.Children.Add(_framedBack.Root);
            _framedHost.Children.Add(_framedFront.Root);
            // After the banner's pictures, so a Quick Resume clip (put in just after them) plays behind the card, not over it.
            HeroHost.Children.Insert(HeroHost.Children.IndexOf(HeroB) + 1, _framedHost);
            _heroLegibility = (HeroHost.Parent as FrameworkElement)?.FindName("HeroLegibility") as Microsoft.UI.Xaml.Shapes.Rectangle;
        }

        private FramedSlide MakeSlide()
        {
            var top = new GradientStop { Color = Colors.Transparent, Offset = 0 };
            var tint = new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops = { top, new GradientStop { Color = Colors.Transparent, Offset = HomeFramedArt.TintReach } },
                },
            };
            var card = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = Shape.CornerXL,
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(Palette.Alpha(Colors.White, 150)),
                // The logo's shade: dark at the card's left, clear by its middle.
                Child = new Border
                {
                    CornerRadius = Shape.CornerXL,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Color = Palette.Alpha(Palette.Background, 190), Offset = 0 },
                            new GradientStop { Color = Palette.Alpha(Palette.Background, 90), Offset = 0.22 },
                            new GradientStop { Color = Palette.Alpha(Palette.Background, 0), Offset = 0.5 },
                        },
                    },
                },
            };
            // Opaque, so a Quick Resume clip playing behind doesn't show through.
            var root = new Grid { Background = new SolidColorBrush(Palette.Background), Opacity = 0, OpacityTransition = new ScalarTransition { Duration = Motion.Slow } };
            root.Children.Add(tint);
            root.Children.Add(card);
            return new FramedSlide { Root = root, TintTop = top, Card = card };
        }

        /// <summary>Puts <paramref name="path"/> up in the card, fading in over the last game; null fades it out.</summary>
        private async void ShowFramedArtFor(string? path)
        {
            if (!_framedArt || _framedFront == null || _framedBack == null) return;
            if (path != null && path == _framedFront.Path) return;
            (_framedFront, _framedBack) = (_framedBack, _framedFront);
            var slide = _framedFront;
            Canvas.SetZIndex(slide.Root, 1);
            Canvas.SetZIndex(_framedBack.Root, 0);
            _framedBack.Root.Opacity = 0;
            slide.Path = path;
            slide.Root.Opacity = 0;
            if (path == null) { slide.Card.Background = null; return; }

            var picture = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 1920 };
            picture.ImageOpened += (_, _) =>
            {
                if (slide.Path != path || picture.PixelHeight <= 0) return;
                slide.Aspect = (double)picture.PixelWidth / picture.PixelHeight;
                FitHero();
                slide.Root.Opacity = 1;
            };
            picture.ImageFailed += (_, _) => { if (slide.Path == path) slide.Root.Opacity = 1; };
            slide.Card.Background = new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill };
            slide.TintTop.Color = Colors.Transparent;
            FitHero();

            // The background takes the art's own colour, faintly, from the top: sampled off the UI thread, once per file.
            var tone = await ArtTones.GetAsync(path);
            if (tone != null && slide.Path == path)
                slide.TintTop.Color = Palette.Alpha(tone.Glow, HomeFramedArt.TintAlpha(tone.Strength));
        }

        /// <summary>
        /// Lays the card out for a Home <paramref name="across"/> wide on a screen <paramref name="height"/> tall, with
        /// <paramref name="under"/> taken by the lines under the card (HomeFramedArt.Card). Returns the shown card's size.
        /// </summary>
        private (double Width, double Height) FitFramedArt(double across, double height, double under)
        {
            (double, double) shown = (0, 0);
            foreach (var slide in new[] { _framedFront, _framedBack })
            {
                if (slide == null) continue;
                var (w, h) = HomeFramedArt.Card(across, height, slide.Aspect, under);
                slide.Card.Width = w;
                slide.Card.Height = h;
                slide.Card.Margin = new Thickness(HomeFramedArt.Side, HomeFramedArt.Top, 0, 0);
                if (slide == _framedFront) shown = (w, h);
            }
            return shown;
        }
    }
}
