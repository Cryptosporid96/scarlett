using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Extensions;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// A screenshot from the catalogue for Settings' preview pane (a catalogue theme's page): rounded like the other
    /// previews, collapsed until the picture is there and for good when it can't be fetched or decoded. It never blocks:
    /// the picture is fetched (or read from the cache) away from the UI thread and set on it, and a page closed meanwhile
    /// stops the fetch and leaves an element nothing shows.
    /// </summary>
    internal static class CataloguePictureView
    {
        /// <summary>The width a screenshot is decoded at: about the preview pane's width on a large screen.</summary>
        private const int DecodeWidth = 960;

        /// <param name="closing">Cancelled when the page the picture is for closes.</param>
        public static FrameworkElement Of(CataloguePicture picture, CancellationToken closing)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            var frame = new Border
            {
                CornerRadius = Shape.CornerMedium,
                Child = image,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            _ = LoadAsync(frame, image, picture, closing);
            return frame;
        }

        private static async Task LoadAsync(Border frame, Image image, CataloguePicture picture, CancellationToken closing)
        {
            // Called on the UI thread: the await comes back to it.
            string? path = await ActiveCatalogue.Service.PictureAsync(picture, thumb: false, closing);
            if (closing.IsCancellationRequested || path == null || !Uri.TryCreate(path, UriKind.Absolute, out var uri)) return;
            try
            {
                var bitmap = new BitmapImage { DecodePixelWidth = Math.Min(DecodeWidth, Math.Max(1, picture.Width)) };
                bitmap.ImageOpened += (_, _) => frame.Visibility = Visibility.Visible;
                bitmap.ImageFailed += (_, e) =>
                {
                    frame.Visibility = Visibility.Collapsed;
                    DebugLogger.Log($"[Catalogue] a screenshot couldn't be shown: {e.ErrorMessage}");
                };
                bitmap.UriSource = uri;
                image.Source = bitmap;
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Catalogue] a screenshot couldn't be shown: {e.Message}");
            }
        }
    }
}
