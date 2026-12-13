using Scarlett.Extensions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Stands for the network: answers set by the test, every call recorded, and an optional hold to make calls overlap.</summary>
    internal sealed class FakeCatalogueTransport : ICatalogueTransport
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, byte[]> _answers = new(StringComparer.Ordinal);
        private readonly List<(string Url, long MaxBytes)> _calls = new();

        /// <summary>While set, every call waits for it before answering.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public void Answer(string url, byte[]? body)
        {
            lock (_gate)
            {
                if (body == null) _answers.Remove(url);
                else _answers[url] = body;
            }
        }

        public (string Url, long MaxBytes)[] Calls
        {
            get
            {
                lock (_gate)
                {
                    return _calls.ToArray();
                }
            }
        }

        public int CallsTo(string url) => Calls.Count(c => c.Url == url);

        public async Task<byte[]?> GetAsync(string url, long maxBytes, CancellationToken token)
        {
            TaskCompletionSource? hold;
            lock (_gate)
            {
                _calls.Add((url, maxBytes));
                hold = Hold;
            }
            if (hold != null) await hold.Task;
            lock (_gate)
            {
                return _answers.TryGetValue(url, out var body) && body.Length <= maxBytes ? body : null;
            }
        }
    }

    /// <summary>The catalogue service (ThemeCatalogue): the saved index, when it asks again, downloads and the picture cache.</summary>
    public sealed class ThemeCatalogueTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-catalogue-" + Guid.NewGuid().ToString("N"));
        private readonly FakeCatalogueTransport _transport = new();
        private DateTimeOffset _now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        private ThemeCatalogue Catalogue() => new(_root, _transport, () => _now);

        private void Publish(JsonObject index) => _transport.Answer(CatalogueRules.IndexUrl, CatalogueJson.Bytes(index));

        private int IndexCalls => _transport.CallsTo(CatalogueRules.IndexUrl);

        private string PicturesFolder => Path.Combine(_root, ThemeCatalogue.PicturesFolder);

        // ── The index ────────────────────────────────────────────────────────

        [Fact]
        public async Task NothingSavedAndNoNetworkIsEmpty()
        {
            var catalogue = Catalogue();
            Assert.Equal(CatalogueSource.None, catalogue.Current.Source);
            Assert.Same(CatalogueIndex.Empty, catalogue.Current.Index);
            Assert.Null(catalogue.Current.Fetched);

            var snapshot = await catalogue.GetAsync(refresh: false);
            Assert.Equal(CatalogueSource.None, snapshot.Source);
            Assert.Equal(0, snapshot.Index.Sequence);
            Assert.Equal(1, IndexCalls);
            Assert.Equal(CatalogueIndex.MaxBytes, _transport.Calls[0].MaxBytes);
        }

        [Fact]
        public async Task AFetchedIndexIsSavedAndReadByTheNextStart()
        {
            Publish(CatalogueJson.Index(3, CatalogueJson.Entry()));
            var snapshot = await Catalogue().GetAsync(refresh: false);
            Assert.Equal((CatalogueSource.Fresh, 3L, (DateTimeOffset?)_now), (snapshot.Source, snapshot.Index.Sequence, snapshot.Fetched));
            Assert.Equal("example.midnight", Assert.Single(snapshot.Index.Themes).Id);

            var again = Catalogue();
            Assert.Equal((CatalogueSource.Saved, 3L, (DateTimeOffset?)_now), (again.Current.Source, again.Current.Index.Sequence, again.Current.Fetched));
            // Fetched a moment ago, so the next start doesn't ask.
            var next = await again.GetAsync(refresh: false);
            Assert.Equal(CatalogueSource.Saved, next.Source);
            Assert.Equal(1, IndexCalls);
        }

        [Fact]
        public async Task TheCatalogueIsAskedAgainOnlyAfterSixHoursUnlessRefreshed()
        {
            Publish(CatalogueJson.Index(1));
            var catalogue = Catalogue();
            await catalogue.GetAsync(refresh: false);
            _now += TimeSpan.FromHours(6) - TimeSpan.FromMinutes(1);
            await catalogue.GetAsync(refresh: false);
            Assert.Equal(1, IndexCalls);

            await catalogue.GetAsync(refresh: true);
            Assert.Equal(2, IndexCalls);

            _now += TimeSpan.FromHours(6) + TimeSpan.FromMinutes(1);
            await catalogue.GetAsync(refresh: false);
            Assert.Equal(3, IndexCalls);
            // A new instance knows the last fetch too.
            await Catalogue().GetAsync(refresh: false);
            Assert.Equal(3, IndexCalls);
        }

        [Fact]
        public async Task ALowerSequenceIsNotTaken()
        {
            Publish(CatalogueJson.Index(5, CatalogueJson.Entry()));
            var catalogue = Catalogue();
            await catalogue.GetAsync(refresh: true);
            Publish(CatalogueJson.Index(4));
            var snapshot = await catalogue.GetAsync(refresh: true);
            Assert.Equal(2, IndexCalls);
            Assert.Equal(5, snapshot.Index.Sequence);
            Assert.Single(snapshot.Index.Themes);
            Assert.Equal(5, Catalogue().Current.Index.Sequence);
        }

        [Fact]
        public async Task GarbageIsNotTaken()
        {
            Publish(CatalogueJson.Index(5));
            var catalogue = Catalogue();
            await catalogue.GetAsync(refresh: true);
            _transport.Answer(CatalogueRules.IndexUrl, Encoding.UTF8.GetBytes("<html>Not found</html>"));
            Assert.Equal(5, (await catalogue.GetAsync(refresh: true)).Index.Sequence);
            Assert.Equal(5, Catalogue().Current.Index.Sequence);
        }

        [Fact]
        public async Task ASavedIndexThatIsDamagedIsNothing()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, ThemeCatalogue.IndexFile), "{ \"schema\": 1, \"seq");
            var catalogue = Catalogue();
            Assert.Equal(CatalogueSource.None, catalogue.Current.Source);
            // Nothing saved counts as never fetched.
            Publish(CatalogueJson.Index(2));
            Assert.Equal(2, (await catalogue.GetAsync(refresh: false)).Index.Sequence);
        }

        [Fact]
        public async Task ChangedIsRaisedOnlyWhenTheSequenceGoesUp()
        {
            var catalogue = Catalogue();
            int changed = 0;
            catalogue.Changed += () => changed++;

            Publish(CatalogueJson.Index(1));
            await catalogue.GetAsync(refresh: true);
            Assert.Equal(1, changed);

            var same = await catalogue.GetAsync(refresh: true);
            Assert.Equal(1, changed);
            Assert.Equal(CatalogueSource.Fresh, same.Source);

            Publish(CatalogueJson.Index(2));
            await catalogue.GetAsync(refresh: true);
            Assert.Equal(2, changed);
        }

        [Fact]
        public async Task AFailedFetchIsNotRetriedForFiveMinutesUnlessRefreshed()
        {
            var catalogue = Catalogue();
            await catalogue.GetAsync(refresh: false);
            await catalogue.GetAsync(refresh: false);
            Assert.Equal(1, IndexCalls);

            _now += TimeSpan.FromMinutes(4);
            await catalogue.GetAsync(refresh: false);
            Assert.Equal(1, IndexCalls);

            await catalogue.GetAsync(refresh: true);
            Assert.Equal(2, IndexCalls);

            _now += TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1);
            Publish(CatalogueJson.Index(1));
            var snapshot = await catalogue.GetAsync(refresh: false);
            Assert.Equal(3, IndexCalls);
            Assert.Equal(CatalogueSource.Fresh, snapshot.Source);
        }

        [Fact]
        public async Task ACancelledFetchGivesWhatIsHeld()
        {
            Publish(CatalogueJson.Index(2));
            var catalogue = Catalogue();
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            var snapshot = await catalogue.GetAsync(refresh: true, cancel.Token);
            Assert.Equal(CatalogueSource.None, snapshot.Source);
        }

        // ── Downloads ────────────────────────────────────────────────────────

        private static CatalogueEntry EntryFor(byte[] file) => CatalogueJson.Only(CatalogueJson.Entry(file: file))!;

        [Fact]
        public async Task ADownloadMatchingTheEntryIsDone()
        {
            byte[] file = CatalogueJson.File();
            var entry = EntryFor(file);
            _transport.Answer(entry.File.Url, file);
            var download = await Catalogue().DownloadAsync(entry);
            Assert.Equal(DownloadResult.Done, download.Result);
            Assert.Equal(file, download.Bytes);
            Assert.Equal((entry.File.Url, (long)file.Length), Assert.Single(_transport.Calls));
            Assert.False(Directory.Exists(_root) && Directory.EnumerateFileSystemEntries(_root).Any());
        }

        [Fact]
        public async Task NoAnswerIsUnreachable()
        {
            var download = await Catalogue().DownloadAsync(EntryFor(CatalogueJson.File()));
            Assert.Equal(DownloadResult.Unreachable, download.Result);
            Assert.Null(download.Bytes);
        }

        [Fact]
        public async Task OtherBytesAreNotAsListed()
        {
            byte[] file = CatalogueJson.File();
            var entry = EntryFor(file);
            byte[] changed = (byte[])file.Clone();
            changed[0] ^= 1;
            _transport.Answer(entry.File.Url, changed);
            Assert.Equal(DownloadResult.NotAsListed, (await Catalogue().DownloadAsync(entry)).Result);

            var shorter = entry with { File = entry.File with { Size = file.Length + 1 } };
            _transport.Answer(entry.File.Url, file);
            var download = await Catalogue().DownloadAsync(shorter);
            Assert.Equal(DownloadResult.NotAsListed, download.Result);
            Assert.Null(download.Bytes);
        }

        [Fact]
        public async Task AnEntryTheRulesDontAllowNeverReachesTheNetwork()
        {
            byte[] file = CatalogueJson.File();
            var entry = EntryFor(file);
            var elsewhere = entry with { File = entry.File with { Url = "https://example.com/scarlett-catalogue/x.scarlett-theme" } };
            _transport.Answer(elsewhere.File.Url, file);
            Assert.Equal(DownloadResult.NotAsListed, (await Catalogue().DownloadAsync(elsewhere)).Result);
            Assert.Equal(DownloadResult.NotAsListed, (await Catalogue().DownloadAsync(entry with { File = entry.File with { Size = 0 } })).Result);
            Assert.Equal(DownloadResult.NotAsListed,
                (await Catalogue().DownloadAsync(entry with { File = entry.File with { Size = CatalogueRules.MaxThemeBytes + 1 } })).Result);
            Assert.Empty(_transport.Calls);
        }

        // ── Pictures ─────────────────────────────────────────────────────────

        private static readonly byte[] PictureA = Encoding.UTF8.GetBytes("picture a"), PictureB = Encoding.UTF8.GetBytes("picture b");

        private CataloguePicture Picture(byte[] bytes, string name)
        {
            var picture = new CataloguePicture($"{CatalogueRules.Origin}shots/{name}", 640, 400, CatalogueJson.Hash(bytes));
            _transport.Answer(picture.Url, bytes);
            return picture;
        }

        [Fact]
        public async Task APictureIsFetchedOnceAndThenCached()
        {
            var picture = Picture(PictureA, "a.webp");
            var catalogue = Catalogue();
            string? path = await catalogue.PictureAsync(picture, thumb: true);
            Assert.Equal(Path.Combine(PicturesFolder, picture.Sha256 + ".webp"), path);
            Assert.Equal(PictureA, File.ReadAllBytes(path!));
            Assert.Equal(CatalogueRules.MaxThumbBytes, _transport.Calls[0].MaxBytes);

            Assert.Equal(path, await catalogue.PictureAsync(picture, thumb: true));
            Assert.Equal(path, await Catalogue().PictureAsync(picture, thumb: false));
            Assert.Single(_transport.Calls);
        }

        [Fact]
        public async Task AScreenshotIsFetchedWithTheLargerLimit()
        {
            var picture = Picture(PictureA, "a.webp");
            await Catalogue().PictureAsync(picture, thumb: false);
            Assert.Equal(CatalogueRules.MaxScreenshotBytes, Assert.Single(_transport.Calls).MaxBytes);
        }

        [Fact]
        public async Task APictureWithTheWrongHashIsNotKept()
        {
            var picture = Picture(PictureA, "a.webp");
            _transport.Answer(picture.Url, PictureB);
            Assert.Null(await Catalogue().PictureAsync(picture, thumb: true));
            Assert.False(Directory.Exists(PicturesFolder) && Directory.EnumerateFiles(PicturesFolder).Any());
        }

        [Fact]
        public async Task ADamagedCachedPictureIsFetchedAgain()
        {
            var picture = Picture(PictureA, "a.webp");
            Directory.CreateDirectory(PicturesFolder);
            string cached = Path.Combine(PicturesFolder, picture.Sha256 + ".webp");
            File.WriteAllBytes(cached, PictureB);

            Assert.Equal(cached, await Catalogue().PictureAsync(picture, thumb: true));
            Assert.Equal(PictureA, File.ReadAllBytes(cached));
            Assert.Single(_transport.Calls);
        }

        [Fact]
        public async Task APictureOutsideTheCatalogueIsRefused()
        {
            var picture = Picture(PictureA, "a.webp") with { Url = "https://example.com/a.webp" };
            Assert.Null(await Catalogue().PictureAsync(picture, thumb: true));
            Assert.Empty(_transport.Calls);
        }

        [Fact]
        public async Task TwoCallsForOnePictureMakeOneRequest()
        {
            var picture = Picture(PictureA, "a.webp");
            var catalogue = Catalogue();
            _transport.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = catalogue.PictureAsync(picture, thumb: true);
            var second = catalogue.PictureAsync(picture, thumb: true);
            _transport.Hold.SetResult();
            var paths = await Task.WhenAll(first, second);
            Assert.NotNull(paths[0]);
            Assert.Equal(paths[0], paths[1]);
            Assert.Single(_transport.Calls);
            Assert.Equal(PictureA, File.ReadAllBytes(paths[0]!));
        }

        [Fact]
        public async Task DifferentPicturesLoadTogether()
        {
            var a = Picture(PictureA, "a.webp");
            var b = Picture(PictureB, "b.webp");
            var catalogue = Catalogue();
            _transport.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = catalogue.PictureAsync(a, thumb: true);
            var second = catalogue.PictureAsync(b, thumb: true);
            // Both asked before either answered.
            Assert.Equal(2, _transport.Calls.Length);
            _transport.Hold.SetResult();
            var paths = await Task.WhenAll(first, second);
            Assert.Equal(PictureA, File.ReadAllBytes(paths[0]!));
            Assert.Equal(PictureB, File.ReadAllBytes(paths[1]!));
        }

        [Fact]
        public async Task PicturesNoLongerInTheIndexArePruned()
        {
            var thumb = Picture(PictureA, "thumb.webp");
            var shot = Picture(PictureB, "1.webp");
            var entry = CatalogueJson.Entry();
            entry["thumb"] = CatalogueJson.Picture(PictureA, "thumb.webp");
            entry["screenshots"] = new JsonArray(CatalogueJson.Picture(PictureB, "1.webp"));
            Publish(CatalogueJson.Index(1, entry));

            var catalogue = Catalogue();
            await catalogue.GetAsync(refresh: true);
            string? thumbPath = await catalogue.PictureAsync(thumb, thumb: true);
            string? shotPath = await catalogue.PictureAsync(shot, thumb: false);
            Assert.True(File.Exists(thumbPath));
            Assert.True(File.Exists(shotPath));

            var newer = CatalogueJson.Entry();
            newer["thumb"] = CatalogueJson.Picture(PictureA, "thumb.webp");
            Publish(CatalogueJson.Index(2, newer));
            await catalogue.GetAsync(refresh: true);
            Assert.True(File.Exists(thumbPath));
            Assert.False(File.Exists(shotPath));
        }
    }
}
