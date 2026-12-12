using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Scarlett.Controls
{
    /// <summary>A blurred, darkened wash of game art behind a page, crossfading as the game changes.</summary>
    public sealed class AmbientBackdrop : Grid
    {
        // Scrim over the art in the theme's artWash: light behind the header and feature, near-flat at the shelves.
        private const byte ScrimTop = 0x58, ScrimMid = 0x88, ScrimBottom = 0xF0;
        private const double ScrimMidOffset = 0.45;
        private const int CrossfadeMs = 500;
        // Held directions move focus faster than this, so the wash only changes once the user settles.
        private const int SettleMs = 180;

        private readonly Image _a, _b;
        private readonly GradientStop _top, _mid, _bottom;
        private bool _onA;
        private string? _shownPath, _pendingPath;
        private DispatcherQueueTimer? _timer;

        public AmbientBackdrop()
        {
            IsHitTestVisible = false;
            _a = MakeImage();
            _b = MakeImage();
            _top = new GradientStop { Offset = 0 };
            _mid = new GradientStop { Offset = ScrimMidOffset };
            _bottom = new GradientStop { Offset = 1 };
            PaintScrim();
            var scrim = new Rectangle
            {
                Fill = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops = { _top, _mid, _bottom },
                },
            };
            Children.Add(_a);
            Children.Add(_b);
            Children.Add(scrim);
            // The wash takes the colours in use whenever they change (the scrim may have been painted before a change).
            Loaded += (_, _) =>
            {
                Palette.Changed += PaintScrim;
                PaintScrim();
            };
            Unloaded += (_, _) =>
            {
                Palette.Changed -= PaintScrim;
                _timer?.Stop();
            };
        }

        private void PaintScrim()
        {
            var wash = Palette.ArtWash;
            _top.Color = ColorHelper.FromArgb(ScrimTop, wash.R, wash.G, wash.B);
            _mid.Color = ColorHelper.FromArgb(ScrimMid, wash.R, wash.G, wash.B);
            _bottom.Color = ColorHelper.FromArgb(ScrimBottom, wash.R, wash.G, wash.B);
        }

        private static Image MakeImage() => new()
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(CrossfadeMs) },
        };

        /// <summary>Show this art file's wash. Null keeps what is showing. Rapid calls settle on the last one.</summary>
        internal void Show(string? artPath)
        {
            if (artPath == null) return;
            if (artPath == (_pendingPath ?? _shownPath)) return;
            _pendingPath = artPath;
            if (_timer == null)
            {
                _timer = DispatcherQueue.CreateTimer();
                _timer.Interval = TimeSpan.FromMilliseconds(SettleMs);
                _timer.IsRepeating = false;
                _timer.Tick += (_, _) => _ = ApplyAsync();
            }
            _timer.Stop();
            _timer.Start();
        }

        private async System.Threading.Tasks.Task ApplyAsync()
        {
            string? path = _pendingPath;
            if (path == null) return;
            var tone = await ArtTones.GetAsync(path);
            if (path != _pendingPath) return; // another game was focused meanwhile; its own tick applies it
            _pendingPath = null;
            if (tone == null || path == _shownPath) return;

            var bitmap = new WriteableBitmap(tone.Width, tone.Height);
            using (var stream = bitmap.PixelBuffer.AsStream())
                stream.Write(tone.Backdrop, 0, Math.Min(tone.Backdrop.Length, tone.Width * tone.Height * 4));
            bitmap.Invalidate();

            var front = _onA ? _b : _a;
            var back = _onA ? _a : _b;
            _onA = !_onA;
            front.Source = bitmap;
            front.Opacity = 1;
            back.Opacity = 0;
            _shownPath = path;
        }
    }
}
