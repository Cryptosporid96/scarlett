using Scarlett.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Extensions
{
    /// <summary>How Scarlett reaches the catalogue. The app's is <see cref="HttpCatalogueTransport"/>; tests and the dev switch give others.</summary>
    internal interface ICatalogueTransport
    {
        /// <summary>
        /// The body, or null for anything else: no answer in time, not 200, a redirect, more than <paramref name="maxBytes"/>.
        /// <paramref name="progress"/>, when given, gets the number of body bytes read so far each time a block is read
        /// (not throttled), on whatever thread read it.
        /// </summary>
        Task<byte[]?> GetAsync(string url, long maxBytes, CancellationToken token, IProgress<long>? progress = null);
    }

    /// <summary>Where a snapshot's index came from: fetched in this run, the copy saved by an earlier fetch, or nothing at all.</summary>
    internal enum CatalogueSource { Fresh, Saved, None }

    /// <summary>The index held now, where it came from and when it was last fetched (null when it never was).</summary>
    internal sealed record CatalogueSnapshot(CatalogueIndex Index, CatalogueSource Source, DateTimeOffset? Fetched);

    /// <summary>How a theme's download ended: the bytes, no answer, bytes that aren't the file the entry lists, or stopped by the caller.</summary>
    internal enum DownloadResult { Done, Unreachable, NotAsListed, Cancelled }

    /// <summary>A theme's download: how it ended and, when Done, the file's bytes (checked against the entry).</summary>
    internal sealed record CatalogueDownload(DownloadResult Result, byte[]? Bytes);

    /// <summary>
    /// The theme catalogue on this device. Under its folder: <c>index.json</c>, the last index taken, as the bytes were
    /// fetched; <c>fetched.txt</c>, when it was fetched, so a restart doesn't ask again within <see cref="RefreshEvery"/>;
    /// and <c>pictures\&lt;sha256&gt;.webp</c>, the pictures shown, each named by its hash and checked against it. Every
    /// file is written to a temporary file and moved into place, so a crash never leaves half a file. Nothing here reads
    /// a file, hashes or parses on the caller's thread: <see cref="Current"/> only gives what is held in memory, and every
    /// asynchronous member does all its work on the thread pool, so the UI thread is never held up by the disk. No member
    /// throws for trouble with the disk or the network: it logs one line and gives the "nothing" answer. No XAML or
    /// WinRT: linked into the tests.
    /// </summary>
    internal sealed class ThemeCatalogue
    {
        public static readonly TimeSpan RefreshEvery = TimeSpan.FromHours(6);

        /// <summary>How long a failed fetch keeps Scarlett from asking again (unless asked to refresh), so an offline device doesn't ask on every call.</summary>
        internal static readonly TimeSpan FailureHold = TimeSpan.FromMinutes(5);

        internal const string IndexFile = "index.json", FetchedFile = "fetched.txt", PicturesFolder = "pictures", PictureExtension = ".webp";

        private const string Tag = "[Catalogue]";
        private const string TemporaryExtension = ".tmp";

        private static readonly CatalogueSnapshot Nothing = new(CatalogueIndex.Empty, CatalogueSource.None, null);

        private readonly string _folder;
        private readonly ICatalogueTransport _transport;
        private readonly Func<DateTimeOffset> _now;

        private readonly object _gate = new();
        private CatalogueSnapshot? _current;
        // The one read of the saved copy, started by the first LoadAsync.
        private Task<CatalogueSnapshot>? _loading;

        // One fetch of the index at a time; the failure hold is read and written only while holding it.
        private readonly SemaphoreSlim _fetching = new(1, 1);
        private DateTimeOffset? _failed;

        // One lock per picture, so a screenful of pictures loads together and one picture is never fetched twice at once.
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _pictureLocks = new(StringComparer.Ordinal);
        // Pictures whose cached file was checked against its hash in this run.
        private readonly ConcurrentDictionary<string, bool> _checked = new(StringComparer.Ordinal);
        // Pictures whose listed bytes Scarlett won't show (CatalogueRules.IsUsablePicture), so they aren't fetched again in this run.
        private readonly ConcurrentDictionary<string, bool> _refused = new(StringComparer.Ordinal);

        public ThemeCatalogue(string folder, ICatalogueTransport transport, Func<DateTimeOffset>? now = null)
        {
            _folder = Path.GetFullPath(folder);
            _transport = transport;
            _now = now ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>A newer index was saved. Raised on the thread the fetch finished on (not the UI thread).</summary>
        public event Action? Changed;

        /// <summary>
        /// What is held in memory now. Never touches the disk and never throws: until the saved copy has been read
        /// (<see cref="LoadAsync"/>, which <see cref="GetAsync"/> also does first) it is Empty / None.
        /// </summary>
        public CatalogueSnapshot Current
        {
            get
            {
                lock (_gate)
                {
                    return _current ?? Nothing;
                }
            }
        }

        private string PicturesPath => Path.Combine(_folder, PicturesFolder);

        // ── The index ────────────────────────────────────────────────────────

        /// <summary>
        /// Reads the saved copy on the thread pool, once: every call gets the same task, so calls at the same time read it
        /// once. Once it completes, <see cref="Current"/> gives the saved copy, or Empty / None when nothing usable is
        /// saved (missing, damaged or too large). An index fetched in the meantime is kept over the saved one. Never throws.
        /// </summary>
        public Task<CatalogueSnapshot> LoadAsync()
        {
            lock (_gate)
            {
                return _loading ??= Task.Run(Load);
            }
        }

        private CatalogueSnapshot Load()
        {
            CatalogueSnapshot saved;
            try
            {
                saved = ReadSaved();
            }
            catch (Exception e)
            {
                DebugLogger.Log($"{Tag} the saved index can't be read: {e.GetType().Name}");
                saved = Nothing;
            }
            lock (_gate)
            {
                return _current ??= saved;
            }
        }

        /// <summary>
        /// The index, worked out on the thread pool once the saved copy is read (<see cref="LoadAsync"/>). With
        /// <paramref name="refresh"/> false the catalogue is asked only when nothing was fetched in the last
        /// <see cref="RefreshEvery"/> and no attempt failed in the last <see cref="FailureHold"/>. A fetched index
        /// replaces the saved one only when it parses and its sequence isn't lower; then pictures no entry names any more
        /// are deleted, and <see cref="Changed"/> is raised when the sequence went up. When the fetch fails, or the token
        /// is cancelled, the copy held is returned (Saved), or Empty / None. Never throws.
        /// </summary>
        public Task<CatalogueSnapshot> GetAsync(bool refresh, CancellationToken token = default) =>
            Task.Run(() => GetCoreAsync(refresh, token));

        private async Task<CatalogueSnapshot> GetCoreAsync(bool refresh, CancellationToken token)
        {
            await LoadAsync().ConfigureAwait(false);
            try
            {
                await _fetching.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Current;
            }
            try
            {
                var held = Current;
                var now = _now();
                if (!refresh && (Within(held.Fetched, now, RefreshEvery) || Within(_failed, now, FailureHold))) return held;

                byte[]? bytes;
                try
                {
                    bytes = await _transport.GetAsync(CatalogueRules.IndexUrl, CatalogueIndex.MaxBytes, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return held;
                }
                catch (Exception e)
                {
                    bytes = null;
                    DebugLogger.Log($"{Tag} index fetch failed: {e.GetType().Name}");
                }
                if (token.IsCancellationRequested) return held;

                var index = bytes == null ? null : CatalogueIndex.Parse(bytes);
                if (index == null || index.Sequence < held.Index.Sequence)
                {
                    _failed = now;
                    DebugLogger.Log(bytes == null ? $"{Tag} the index couldn't be fetched"
                        : index == null ? $"{Tag} the fetched index isn't one; the saved copy is kept"
                        : $"{Tag} the fetched index is older ({index.Sequence}) than the saved one ({held.Index.Sequence}); kept the saved one");
                    return held;
                }

                _failed = null;
                Save(bytes!, now);
                var fresh = new CatalogueSnapshot(index, CatalogueSource.Fresh, now);
                lock (_gate)
                {
                    _current = fresh;
                }
                Prune(index);
                if (index.Sequence > held.Index.Sequence)
                {
                    DebugLogger.Log($"{Tag} index {index.Sequence} taken ({index.Themes.Count} themes)");
                    try
                    {
                        Changed?.Invoke();
                    }
                    catch (Exception e)
                    {
                        DebugLogger.Log($"{Tag} a Changed handler failed: {e.Message}");
                    }
                }
                return fresh;
            }
            finally
            {
                _fetching.Release();
            }
        }

        private static bool Within(DateTimeOffset? since, DateTimeOffset now, TimeSpan span) =>
            since is { } at && now >= at && now - at < span;

        private CatalogueSnapshot ReadSaved()
        {
            try
            {
                var info = new FileInfo(Path.Combine(_folder, IndexFile));
                if (!info.Exists) return Nothing;
                if (info.Length > CatalogueIndex.MaxBytes)
                {
                    DebugLogger.Log($"{Tag} the saved index is too large; ignored");
                    return Nothing;
                }
                var index = CatalogueIndex.Parse(File.ReadAllBytes(info.FullName));
                if (index == null)
                {
                    DebugLogger.Log($"{Tag} the saved index can't be read; ignored");
                    return Nothing;
                }
                return new CatalogueSnapshot(index, CatalogueSource.Saved, ReadFetched());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"{Tag} the saved index can't be read: {e.Message}");
                return Nothing;
            }
        }

        private DateTimeOffset? ReadFetched()
        {
            try
            {
                var info = new FileInfo(Path.Combine(_folder, FetchedFile));
                if (!info.Exists || info.Length > 100) return null;
                string text = File.ReadAllText(info.FullName).Trim();
                return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) ? when : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // The index first: a crash between the two leaves an older time, which only means asking again.
        private void Save(byte[] bytes, DateTimeOffset fetched)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                PackageFolders.WriteIndex(Path.Combine(_folder, IndexFile), bytes, null);
                PackageFolders.WriteIndex(Path.Combine(_folder, FetchedFile),
                    Encoding.UTF8.GetBytes(fetched.ToString("o", CultureInfo.InvariantCulture)), null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"{Tag} the index couldn't be saved: {e.Message}");
            }
        }

        /// <summary>Deletes the cached pictures no entry of the index names. Best effort: one that can't be deleted is left.</summary>
        private void Prune(CatalogueIndex index)
        {
            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in index.Themes)
            {
                if (entry.Thumb != null) keep.Add(entry.Thumb.Sha256 + PictureExtension);
                foreach (var shot in entry.Screenshots) keep.Add(shot.Sha256 + PictureExtension);
            }
            try
            {
                if (!Directory.Exists(PicturesPath)) return;
                foreach (var path in Directory.GetFiles(PicturesPath))
                {
                    string name = Path.GetFileName(path);
                    // A picture being written now is <hash>.webp.tmp: left alone while its picture is still named.
                    string picture = name.EndsWith(TemporaryExtension, StringComparison.Ordinal) ? name[..^TemporaryExtension.Length] : name;
                    if (keep.Contains(picture)) continue;
                    _checked.TryRemove(Path.GetFileNameWithoutExtension(picture), out _);
                    PackageFolders.TryDeleteFile(path, Tag);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"{Tag} old pictures couldn't be cleared: {e.Message}");
            }
        }

        // ── Themes ───────────────────────────────────────────────────────────

        /// <summary>
        /// The theme file, checked against the entry's size and SHA-256, all on the thread pool. Nothing is written to
        /// disk. An entry whose address or size the rules don't allow is refused without asking the network. A cancelled
        /// token gives Cancelled whenever it is seen, even once the bytes are in. <paramref name="progress"/>, when given,
        /// gets the bytes read so far as the transport reads them, on the thread that read them (a
        /// <see cref="Progress{T}"/> made on the UI thread brings them back there). Never throws.
        /// </summary>
        public Task<CatalogueDownload> DownloadAsync(CatalogueEntry entry, CancellationToken token = default, IProgress<long>? progress = null) =>
            Task.Run(() => DownloadCoreAsync(entry, token, progress));

        private async Task<CatalogueDownload> DownloadCoreAsync(CatalogueEntry entry, CancellationToken token, IProgress<long>? progress)
        {
            var cancelled = new CatalogueDownload(DownloadResult.Cancelled, null);
            if (token.IsCancellationRequested) return cancelled;
            if (!CatalogueRules.AllowedUrl(entry.File.Url) || entry.File.Size < 1 || entry.File.Size > CatalogueRules.MaxThemeBytes)
            {
                DebugLogger.Log($"{Tag} {entry.Id} {entry.Version} refused: its file isn't one the catalogue may list");
                return new CatalogueDownload(DownloadResult.NotAsListed, null);
            }
            byte[]? bytes;
            try
            {
                bytes = await _transport.GetAsync(entry.File.Url, entry.File.Size, token, progress).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return cancelled;
            }
            catch (Exception e)
            {
                DebugLogger.Log($"{Tag} {entry.Id} {entry.Version} download failed: {e.GetType().Name}");
                return new CatalogueDownload(DownloadResult.Unreachable, null);
            }
            if (token.IsCancellationRequested) return cancelled;
            if (bytes == null)
            {
                DebugLogger.Log($"{Tag} {entry.Id} {entry.Version} couldn't be downloaded");
                return new CatalogueDownload(DownloadResult.Unreachable, null);
            }
            bool listed = CatalogueRules.IsListedFile(entry, bytes);
            if (token.IsCancellationRequested) return cancelled;
            if (!listed)
            {
                DebugLogger.Log($"{Tag} {entry.Id} {entry.Version} refused: the download isn't the file the index lists");
                return new CatalogueDownload(DownloadResult.NotAsListed, null);
            }
            return new CatalogueDownload(DownloadResult.Done, bytes);
        }

        // ── Pictures ─────────────────────────────────────────────────────────

        /// <summary>
        /// The full path of the picture's file in the cache, fetched first when it isn't there, or null; all of it, the
        /// look at the cache and the hash check included, on the thread pool. A cached file is checked against its hash
        /// and <see cref="CatalogueRules.IsUsablePicture"/> the first time this run uses it: fetched again when the hash
        /// doesn't match, deleted and refused when the picture isn't usable. A fetched file is kept only when its SHA-256
        /// matches and the picture is usable, so nothing too large is ever handed to a decoder; a picture refused as not
        /// usable isn't asked for again in this run. A cancelled token gives null, at any step, and nothing is written
        /// after it is seen. Calls for different pictures run together; calls for one picture wait for each other, so it
        /// is fetched once. Never throws.
        /// </summary>
        public Task<string?> PictureAsync(CataloguePicture picture, bool thumb, CancellationToken token = default) =>
            Task.Run(() => PictureCoreAsync(picture, thumb, token));

        private async Task<string?> PictureCoreAsync(CataloguePicture picture, bool thumb, CancellationToken token)
        {
            string? hash = CatalogueIndex.NormalHash(picture.Sha256);
            if (hash == null || !CatalogueRules.AllowedUrl(picture.Url) || token.IsCancellationRequested) return null;
            if (_refused.ContainsKey(hash)) return null;
            long max = thumb ? CatalogueRules.MaxThumbBytes : CatalogueRules.MaxScreenshotBytes;
            string path = Path.Combine(PicturesPath, hash + PictureExtension);

            var gate = _pictureLocks.GetOrAdd(hash, _ => new SemaphoreSlim(1, 1));
            try
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            try
            {
                if (token.IsCancellationRequested || _refused.ContainsKey(hash)) return null;
                if (IsCached(path, hash)) return token.IsCancellationRequested ? null : path;
                if (token.IsCancellationRequested || _refused.ContainsKey(hash)) return null;

                byte[]? bytes;
                try
                {
                    bytes = await _transport.GetAsync(picture.Url, max, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
                catch (Exception e)
                {
                    DebugLogger.Log($"{Tag} a picture's fetch failed: {e.GetType().Name}");
                    return null;
                }
                if (token.IsCancellationRequested || bytes == null) return null;
                if (bytes.LongLength > max || CatalogueRules.Sha256Hex(bytes) != hash)
                {
                    DebugLogger.Log($"{Tag} a picture didn't match its hash; not kept");
                    return null;
                }
                if (!CatalogueRules.IsUsablePicture(bytes))
                {
                    _refused[hash] = true;
                    DebugLogger.Log($"{Tag} a picture isn't a still WebP of at most {CatalogueRules.MaxPictureSide} px a side; not kept");
                    return null;
                }
                if (token.IsCancellationRequested) return null;
                try
                {
                    Directory.CreateDirectory(PicturesPath);
                    PackageFolders.WriteIndex(path, bytes, null);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    DebugLogger.Log($"{Tag} a picture couldn't be saved: {e.Message}");
                    return null;
                }
                _checked[hash] = true;
                return path;
            }
            finally
            {
                gate.Release();
            }
        }

        // Whether the picture's file is in the cache, whole and usable. A damaged one is deleted so it is fetched again; a
        // whole one that isn't usable is deleted and refused for the rest of the run.
        private bool IsCached(string path, string hash)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return false;
                if (_checked.ContainsKey(hash)) return true;
                byte[]? bytes = info.Length <= CatalogueRules.MaxScreenshotBytes ? File.ReadAllBytes(path) : null;
                if (bytes != null && CatalogueRules.Sha256Hex(bytes) == hash)
                {
                    if (CatalogueRules.IsUsablePicture(bytes))
                    {
                        _checked[hash] = true;
                        return true;
                    }
                    _refused[hash] = true;
                    DebugLogger.Log($"{Tag} a cached picture isn't a still WebP of at most {CatalogueRules.MaxPictureSide} px a side; deleted");
                    PackageFolders.TryDeleteFile(path, Tag);
                    return false;
                }
                DebugLogger.Log($"{Tag} a cached picture didn't match its hash; fetching it again");
                PackageFolders.TryDeleteFile(path, Tag);
                return false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"{Tag} a cached picture couldn't be read: {e.Message}");
                return false;
            }
        }
    }
}
