using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using System;
using Windows.Foundation;

namespace Scarlett.Controls
{
    /// <summary>
    /// The root of each Scarlett window. It lays its content out in a space smaller or larger than the window and
    /// draws it scaled to fill the window exactly (see <see cref="InterfaceScale"/>), so every screen inside works
    /// in the same units whatever the display.
    /// </summary>
    public sealed class InterfaceScaleHost : Panel
    {
        private readonly ScaleTransform _transform = new();

        public InterfaceScaleHost()
        {
            Loaded += (_, _) => SettingsStore.Changed += OnSettingsChanged;
            Unloaded += (_, _) => SettingsStore.Changed -= OnSettingsChanged;
        }

        /// <summary>
        /// For a window smaller than its display (a pop-up over a game): the display's size, in Windows' scaled units, so
        /// the content is drawn at the size it would have in a window filling the display. Null: the window's own size.
        /// </summary>
        public Size? ScaleBasis { get; set; }

        /// <summary>
        /// The window whose display decides whether the content is fitted to it (see <see cref="InterfaceScale.Fits"/>):
        /// Scarlett's own window, or the game's for a pop-up over it. When zero, the window this host is in.
        /// </summary>
        public IntPtr ScaleWindow { get; set; }

        /// <summary>The space the content is laid out in, in Scarlett's design units (the window's size over the scale).</summary>
        public Size LayoutSize { get; private set; }

        // The device profile or the Interface size may have changed.
        private void OnSettingsChanged() => DispatcherQueue.TryEnqueue(InvalidateMeasure);

        private bool _fits;
        private string? _logged;

        private double ScaleFor(Size window)
        {
            var basis = ScaleBasis ?? window;
            _fits = InterfaceScale.Fits(FitWindow());
            return InterfaceScale.For(basis.Width, basis.Height, _fits, SettingsStore.Data.InterfaceSize);
        }

        /// <summary>Log the space the content is laid out in when it changes ("layout 1720x720 at 2x, fitted to the display").</summary>
        private void LogLayout(Size window, double scale)
        {
            if (window.Width <= 0 || window.Height <= 0) return;
            string line = $"{(ScaleBasis != null ? "pop-up" : "window")} {window.Width:0}x{window.Height:0}: layout {LayoutSize.Width:0}x{LayoutSize.Height:0}"
                + $" at {scale:0.##}x, {(_fits ? "fitted to the display" : "following Windows' scaling")}, Interface size {SettingsStore.Data.InterfaceSize}%";
            if (line == _logged) return;
            _logged = line;
            DebugLogger.Log("[Scale] " + line);
        }

        private IntPtr FitWindow()
        {
            if (ScaleWindow != IntPtr.Zero) return ScaleWindow;
            try
            {
                var id = XamlRoot?.ContentIslandEnvironment?.AppWindowId;
                return id is { Value: not 0 } window ? Win32Interop.GetWindowFromWindowId(window) : IntPtr.Zero;
            }
            catch { return IntPtr.Zero; }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double scale = ScaleFor(availableSize);
            var inner = new Size(availableSize.Width / scale, availableSize.Height / scale);
            foreach (var child in Children) child.Measure(inner);
            return double.IsInfinity(availableSize.Width) || double.IsInfinity(availableSize.Height) ? new Size(0, 0) : availableSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double scale = ScaleFor(finalSize);
            _transform.ScaleX = _transform.ScaleY = scale;
            var inner = new Rect(0, 0, finalSize.Width / scale, finalSize.Height / scale);
            LayoutSize = new Size(inner.Width, inner.Height);
            LogLayout(finalSize, scale);
            foreach (var child in Children)
            {
                if (!ReferenceEquals(child.RenderTransform, _transform)) child.RenderTransform = _transform;
                child.Arrange(inner);
            }
            return finalSize;
        }
    }
}
