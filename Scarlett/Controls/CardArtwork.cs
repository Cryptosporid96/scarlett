using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Controls
{
    /// <summary>Loads artwork while its card is realized and releases the image when it leaves the view.</summary>
    /// <param name="decodeWidth">The width to decode at; with <paramref name="fill"/>, only when the exact size can't be worked out.</param>
    /// <param name="shareImages">
    /// Take the picture from <see cref="SharedImages"/> (the cover grids): a tile made again for a cover it showed a moment
    /// ago gets the picture already decoded. Off for cards that try another file when theirs can't be decoded.
    /// </param>
    /// <param name="fill">
    /// The slot the picture fills (UniformToFill), in view pixels, and the screen's scale; null while it isn't laid out.
    /// Given, the picture is decoded at exactly the size it is drawn at (<see cref="ArtDecode.Fill"/>) rather than at
    /// <paramref name="decodeWidth"/>: the same picture on screen, with fewer pixels to decode and to upload in the frame
    /// it first shows. Its file's pixel size is read once, off the UI thread (<see cref="ArtPixelSizes"/>).
    /// </param>
    internal sealed class CardArtwork(Func<Task<string?>> lookup, int decodeWidth, Action<ImageSource?> apply, bool shareImages = false,
        Func<(double Width, double Height, double Scale)?>? fill = null)
    {
        private CancellationTokenSource? _request;
        private string? _path;
        private bool _visible, _resolved;

        /// <summary>The local art file once the lookup has finished; null before that or when nothing was found.</summary>
        internal string? Path => _path;
        /// <summary>Raised on the UI thread each time a lookup finishes, found or not.</summary>
        internal event Action? Resolved;
        /// <summary>The lookup has finished, with art or without.</summary>
        internal bool IsResolved => _resolved;

        internal void Show()
        {
            if (_visible) return;
            _visible = true;
            if (_resolved) ApplyImage();
            else _ = LoadAsync();
        }

        internal void Hide()
        {
            if (!_visible) return;
            _visible = false;
            _request?.Cancel();
            _request = null;
            apply(null);
        }

        internal void Reload()
        {
            if (!_visible) return;
            Hide();
            if (shareImages && _path != null) SharedImages.Remove(_path, decodeWidth);
            _resolved = false;
            _path = null;
            Show();
        }

        private async Task LoadAsync()
        {
            using var request = new CancellationTokenSource();
            _request = request;
            try
            {
                // No queue here. Art that is already on disk comes back at once; what has to be searched for or downloaded
                // is limited where that work is done (ArtworkService), and may share a fetch with other cards. A queue
                // here made every cover on screen wait behind the few that were being looked up, which held their
                // places for as long as the network took.
                string? path = await lookup();
                if (request.IsCancellationRequested) return;
                // The file's pixel size, for the exact decode size: read off the UI thread, once per file.
                if (fill != null && path != null && !ArtPixelSizes.TryGet(path, out _))
                {
                    await ArtPixelSizes.LoadAsync(path);
                    if (request.IsCancellationRequested) return;
                }
                long t = FrameProbe.Stamp();
                _path = path;
                _resolved = true;
                ApplyImage();
                Resolved?.Invoke();
                FrameProbe.AddWorkSince("art:apply", t);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { DebugLogger.Log($"[Art] card artwork failed: {ex.Message}"); }
            finally { if (_request == request) _request = null; }
        }

        private void ApplyImage()
        {
            if (_path == null) return;
            if (shareImages && SharedImages.Get(_path, decodeWidth) is { } kept)
            {
                apply(kept);
                return;
            }
            if (Uri.TryCreate(_path, UriKind.Absolute, out var uri))
            {
                try
                {
                    var image = new BitmapImage();
                    FrameProbe.AddWork("img:new", 0);
                    if (FillSize(_path) is (int width, int height))
                    {
                        if (width > 0) image.DecodePixelWidth = width;
                        else image.DecodePixelHeight = height;
                    }
                    else image.DecodePixelWidth = decodeWidth;
                    image.UriSource = uri;
                    if (shareImages) SharedImages.Put(_path, decodeWidth, image);
                    apply(image);
                }
                catch (Exception ex) { DebugLogger.Log($"[Art] card image failed: {ex.Message}"); }
            }
        }

        /// <summary>
        /// A slot's size as drawn, for <c>fill</c>: in view pixels with every scale above it applied (the interface size's
        /// included, which the screen's scale doesn't count), and the screen's scale. Null before it is laid out in a window.
        /// </summary>
        internal static (double Width, double Height, double Scale)? Slot(FrameworkElement element)
        {
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0 || element.XamlRoot is not XamlRoot root) return null;
            try
            {
                var drawn = element.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
                return drawn.Width > 0 && drawn.Height > 0 ? (drawn.Width, drawn.Height, root.RasterizationScale) : null;
            }
            catch (Exception) { return null; }   // not in the window's tree after all
        }

        /// <summary>The exact decode size for the slot (see <c>fill</c>); null when the slot or the file's size isn't known.</summary>
        private (int Width, int Height)? FillSize(string path)
        {
            if (fill?.Invoke() is not (double width, double height, double scale)) return null;
            if (!ArtPixelSizes.TryGet(path, out var size) || size is not (int pixelWidth, int pixelHeight)) return null;
            return ArtDecode.Fill(width, height, scale, pixelWidth, pixelHeight);
        }
    }

    /// <summary>
    /// Art files' pixel sizes, read from the start of each file (<see cref="ArtDecode.ReadSize"/>) on a pool thread, for
    /// <see cref="CardArtwork"/>'s exact decode sizes. A file whose size isn't written in a way ArtDecode reads is kept as
    /// unknown (null), and its cards decode at their fixed width as before.
    /// Invalidation: everything goes when ArtworkService replaces or deletes an art file (<see cref="ArtworkService.FilesChanged"/>),
    /// as the same name may then hold another picture; and when there are more than <see cref="Capacity"/> files, so it stays small.
    /// Thread-safe: read on pool threads, looked up on the UI thread.
    /// </summary>
    internal static class ArtPixelSizes
    {
        private const int Capacity = 4000;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Width, int Height)?> Sizes = new(StringComparer.OrdinalIgnoreCase);
        private static int _filesChanged;

        /// <summary>Whether the file's size has been read: <paramref name="size"/> is it, or null when it couldn't be.</summary>
        internal static bool TryGet(string path, out (int Width, int Height)? size)
        {
            Fresh();
            return Sizes.TryGetValue(path, out size);
        }

        /// <summary>Reads the file's size, off the calling thread; afterwards <see cref="TryGet"/> has it.</summary>
        internal static Task LoadAsync(string path) => Task.Run(() =>
        {
            int changed = ArtworkService.FilesChanged;
            (int Width, int Height)? size = null;
            try
            {
                using var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                    System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete, 4096, System.IO.FileOptions.None);
                size = ArtDecode.ReadSize(stream);
            }
            // Can't be opened now (still being written, say): nothing is kept, so a later show reads it again; this
            // time the card decodes at its fixed width.
            catch (Exception) { return; }
            // A file replaced while it was being read: what was read may be the old picture's.
            if (changed != ArtworkService.FilesChanged) return;
            Fresh();
            if (Sizes.Count >= Capacity) Sizes.Clear();
            Sizes[path] = size;
        });

        private static void Fresh()
        {
            int changed = ArtworkService.FilesChanged;
            if (Volatile.Read(ref _filesChanged) == changed) return;
            Sizes.Clear();
            Volatile.Write(ref _filesChanged, changed);
        }
    }

    /// <summary>
    /// The cover grids' decoded pictures, by file and decode width, the most recently shown kept (<see cref="Capacity"/>).
    /// A grid makes its tiles for what is in view and drops the rest: scrolling back, or coming back to a tab whose grid
    /// dropped its tiles while it was hidden (ShellPage.TabFar), made every tile decode its file again. A tile now takes
    /// the same picture back, already decoded, and shows it in its first frame.
    /// Invalidation: everything goes when ArtworkService replaces or deletes an art file (<see cref="ArtworkService.FilesChanged"/>,
    /// as a refresh or a new pick writes the same file name again), when a grid lets its covers go (<see cref="Clear"/>:
    /// Scarlett left the front), one file when it couldn't be decoded or its card loads it again.
    /// One cache per UI thread, as pictures belong to the thread that made them.
    /// </summary>
    internal static class SharedImages
    {
        // About a screen and a half of covers past what the grids hold realized, so leaving a tab and coming back finds them.
        private const int Capacity = 96;

        [ThreadStatic] private static RecentCache<(string Path, int Width), BitmapImage>? _cache;
        [ThreadStatic] private static int _filesChanged;

        internal static BitmapImage? Get(string path, int width) => Cache().TryGet((path, width), out var image) ? image : null;

        internal static void Put(string path, int width, BitmapImage image)
        {
            Cache().Put((path, width), image);
            // A file that can't be decoded isn't kept: the next tile tries it again, as it always has.
            image.ImageFailed += (_, _) =>
            {
                if (_cache != null && _cache.TryGet((path, width), out var kept) && ReferenceEquals(kept, image)) _cache.Remove((path, width));
            };
        }

        internal static void Remove(string path, int width) => _cache?.Remove((path, width));

        internal static void Clear() => _cache?.Clear();

        private static RecentCache<(string, int), BitmapImage> Cache()
        {
            var cache = _cache ??= new RecentCache<(string, int), BitmapImage>(Capacity);
            int changed = ArtworkService.FilesChanged;
            if (changed != _filesChanged)
            {
                cache.Clear();
                _filesChanged = changed;
            }
            return cache;
        }
    }
}
