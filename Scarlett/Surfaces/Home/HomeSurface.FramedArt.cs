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
            /// <summary>Shown, or fading in: the slide on screen. A slide still waiting for its picture isn't.</summary>
            public bool Shown;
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
            var root = new Grid { Background = new SolidColorBrush(Palette.Background), Opacity = 0 };
            root.Children.Add(tint);
            root.Children.Add(card);
            return new FramedSlide { Root = root, TintTop = top, Card = card };
        }

        /// <summary>
        /// Puts <paramref name="path"/> up in the card, fading in over the last game; null fades it out. A cross-fade
        /// with nothing between: the last game stays fully shown underneath until the new one has faded in over it
        /// (both are opaque), the new one fades only once its picture is open and its tint is known, and the card keeps
        /// its size until then. Fading the last game out at once had left Home's bare background showing for as long
        /// as the new picture took to open.
        /// </summary>
        private async void ShowFramedArtFor(string? path)
        {
            if (!_framedArt || _framedFront == null || _framedBack == null) return;
            if (path != null && path == _framedFront.Path) return;
            if (path != null && !_framedFront.Shown && _framedBack.Shown && path == _framedBack.Path)
            {
                // Back to the game still on screen before the next one opened: that one is dropped, nothing fades.
                HideAtOnce(_framedFront);
                _framedFront.Path = null;
                (_framedFront, _framedBack) = (_framedBack, _framedFront);
                FitHero();
                return;
            }
            // The new game goes in the slide not on screen. When the front slide is still waiting for its picture (a
            // quick second move), the back one is what's showing, so the front is used again and the back stays.
            if (_framedFront.Shown || !_framedBack.Shown) (_framedFront, _framedBack) = (_framedBack, _framedFront);
            var last = _framedBack;
            var slide = _framedFront;
            if (path == null)
            {
                // No art: the last game fades out, and the other slide stays hidden.
                HideAtOnce(slide);
                slide.Path = null;
                slide.Card.Background = null;
                last.Root.Opacity = 0;
                last.Shown = false;
                return;
            }

            // The slide coming in may still show a game from two switches ago: hidden at once, never faded out on top.
            HideAtOnce(slide);
            Canvas.SetZIndex(slide.Root, 1);
            Canvas.SetZIndex(last.Root, 0);
            slide.Path = path;
            slide.Aspect = last.Path != null ? last.Aspect : slide.Aspect; // the card keeps its shape until the picture is open
            slide.TintTop.Color = Colors.Transparent;
            FitHero();

            long asked = System.Diagnostics.Stopwatch.GetTimestamp();
            var tone = ArtTones.GetAsync(path); // sampled off the UI thread, once per file
            // Decoded in full before the slide shows: a BitmapImage is "opened" before it is decoded, and a slide faded in
            // then showed its dark background without the art for the first frames, a dark wash over the last game.
            // Never waited on for long: a decode that hangs (or fails) falls back to the picture opened as before.
            var decoding = DecodeFramedArtAsync(path);
            bool decodedInTime = await System.Threading.Tasks.Task.WhenAny(decoding, System.Threading.Tasks.Task.Delay(HomeFramedArt.DecodeWaitMs)) == decoding;
            if (slide.Path != path) return;
            var (picture, pixelWidth, pixelHeight) = decodedInTime ? decoding.Result : (null, 0, 0);
            string how = picture != null ? "decoded" : decodedInTime ? "decode failed, opened" : "decode slow, opened";
            if (picture == null)
            {
                var opened = new System.Threading.Tasks.TaskCompletionSource<bool>();
                var image = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 1920 };
                image.ImageOpened += (_, _) => opened.TrySetResult(true);
                image.ImageFailed += (_, _) => opened.TrySetResult(false);
                slide.Card.Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
                await System.Threading.Tasks.Task.WhenAny(opened.Task, System.Threading.Tasks.Task.Delay(HomeFramedArt.DecodeWaitMs));
                if (slide.Path != path) return;
                (pixelWidth, pixelHeight) = (image.PixelWidth, image.PixelHeight);
            }
            else slide.Card.Background = new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill };
            if (pixelHeight > 0)
            {
                slide.Aspect = (double)pixelWidth / pixelHeight;
                FitHero();
            }
            // One frame drawn with the art in place (still hidden) before the fade starts.
            await System.Threading.Tasks.Task.WhenAny(NextFrameAsync(), System.Threading.Tasks.Task.Delay(100));
            if (slide.Path != path) return;
            // The tint fades in with the art rather than after it: a tone not sampled yet is waited for briefly.
            await System.Threading.Tasks.Task.WhenAny(tone, System.Threading.Tasks.Task.Delay(HomeFramedArt.TintWaitMs));
            if (slide.Path != path) return;
            if (tone.IsCompletedSuccessfully && tone.Result is { } shown)
                slide.TintTop.Color = Palette.Alpha(shown.Glow, HomeFramedArt.TintAlpha(shown.Strength));
            slide.Root.OpacityTransition = _framedFade;
            slide.Root.Opacity = 1;
            slide.Shown = true;
            DebugLogger.Log(FormattableString.Invariant(
                $"[Home] framed art: fading in over {(last.Shown ? "the last game" : "nothing")} after {System.Diagnostics.Stopwatch.GetElapsedTime(asked).TotalMilliseconds:F0} ms ({how} {pixelWidth}x{pixelHeight}, tint {(tone.IsCompletedSuccessfully ? "ready" : "late")})"));
            if (!tone.IsCompleted)
            {
                var late = await tone;
                if (late != null && slide.Path == path) slide.TintTop.Color = Palette.Alpha(late.Glow, HomeFramedArt.TintAlpha(late.Strength));
            }
        }

        private readonly ScalarTransition _framedFade = new() { Duration = Motion.Slow };

        /// <summary>
        /// The picture at <paramref name="path"/> decoded (at most 1920 wide) into a source that draws at once, with its
        /// own pixel size; nothing when it can't be read.
        /// </summary>
        private static async System.Threading.Tasks.Task<(SoftwareBitmapSource? Picture, int Width, int Height)> DecodeFramedArtAsync(string path)
        {
            try
            {
                var bitmap = await System.Threading.Tasks.Task.Run(async () =>
                {
                    // Opened by Scarlett itself, not through StorageFile: in the installed app Scarlett's own folder is the
                    // package's private copy, which a StorageFile (opened outside the app) doesn't see.
                    using var file = System.IO.File.OpenRead(path);
                    using var stream = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(file);
                    var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                    uint width = decoder.OrientedPixelWidth, height = decoder.OrientedPixelHeight;
                    var transform = new Windows.Graphics.Imaging.BitmapTransform();
                    if (width > 1920 && height > 0)
                    {
                        transform.ScaledWidth = 1920;
                        transform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * 1920.0 / width));
                        transform.InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant;
                    }
                    var decoded = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                        Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, transform,
                        Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
                    return (decoded, (int)width, (int)height);
                });
                var source = new SoftwareBitmapSource();
                await source.SetBitmapAsync(bitmap.decoded);
                bitmap.decoded.Dispose();
                return (source, bitmap.Item2, bitmap.Item3);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Home] framed art: couldn't decode {System.IO.Path.GetFileName(path)}: {ex.Message}");
                return (null, 0, 0);
            }
        }

        /// <summary>Completes once XAML has drawn the next frame.</summary>
        private static System.Threading.Tasks.Task NextFrameAsync()
        {
            var drawn = new System.Threading.Tasks.TaskCompletionSource();
            EventHandler<object>? handler = null;
            int frames = 0;
            handler = (_, _) =>
            {
                if (++frames < 2) return; // the frame after the one the art was set in
                CompositionTarget.Rendering -= handler;
                drawn.TrySetResult();
            };
            CompositionTarget.Rendering += handler;
            return drawn.Task;
        }

        /// <summary>Takes <paramref name="slide"/> off screen with no fade: it is under the shown slide, or out of date.</summary>
        private static void HideAtOnce(FramedSlide slide)
        {
            slide.Root.OpacityTransition = null;
            slide.Root.Opacity = 0;
            slide.Shown = false;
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
