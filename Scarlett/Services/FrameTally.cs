using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>Which graphics event a frame was read from (<see cref="FrameEvents"/>).</summary>
    internal enum FrameSource : byte
    {
        /// <summary>Microsoft-Windows-DXGI's Present start: Direct3D 10, 11 and 12 games.</summary>
        Dxgi,
        /// <summary>Microsoft-Windows-D3D9's Present start: Direct3D 9 games.</summary>
        D3D9,
        /// <summary>Microsoft-Windows-DxgKrnl's Present_Info, the end of every present the kernel sees: the only one Vulkan and OpenGL games raise.</summary>
        Kernel,
    }

    /// <summary>
    /// The fixed identifiers behind the frame counter's own event trace (<c>FrameTrace</c>): its session, the three
    /// graphics providers with the one event read from each (IDs and keywords as PresentMon uses them), and the rights
    /// Windows' trace access rules must give the player for them. Kept apart from the reader so the elevated setup
    /// (<see cref="FpsSetup.TraceFragment"/>) and the tests use the very same values.
    /// </summary>
    internal static class FrameEvents
    {
        /// <summary>
        /// The session's own identifier (<c>Wnode.Guid</c>). A session started without one falls under Windows' default
        /// trace rule, which only counts a change after a restart; a rule on this identifier counts at once.
        /// </summary>
        public const string SessionGuid = "5c2f6d0e-8a41-4f7b-b9d3-6e1a27c4f0a9";
        /// <summary>Windows' default trace rule, which applies to any identifier without a rule of its own.</summary>
        public const string DefaultRuleGuid = "0811c1af-7a07-4a06-82ed-869455cdf713";

        public const string DxgiGuid = "ca11c036-0102-4a2d-a6ad-f03cfed5d3c9";
        public const string D3D9Guid = "783aca0a-790e-4d7f-8451-aa850511c6b9";
        public const string DxgKrnlGuid = "802ec45a-1e99-4b83-9920-87c98277ba9d";

        public const ushort DxgiPresentStart = 42, D3D9PresentStart = 1, DxgKrnlPresentInfo = 184;
        public const ulong DxgiKeyword = 0x8000000000000002, D3D9Keyword = 0x8000000000000002, DxgKrnlKeyword = 0x4000000008000001;

        /// <summary>
        /// What the session's rule must allow the player: query (0x1), create a real-time session (0x20), enable
        /// providers on it (0x80) and read it in real time (0x400). Measured: without the enable right StartTrace says 5.
        /// </summary>
        public const int SessionRights = 0x4A1;
        /// <summary>What each provider's rule must allow the player: turn it on (WMIGUID_NOTIFICATION, 0x80).</summary>
        public const int ProviderRights = 0x80;

        public static readonly IReadOnlyList<string> ProviderGuids = new[] { DxgiGuid, D3D9Guid, DxgKrnlGuid };
    }

    /// <summary>
    /// The frame counter's bookkeeping, without Windows: frames arrive as (process, source, swap chain, time stamp) and
    /// the overlay asks for a process's frame times. Time stamps and "now" are on one clock of <c>frequency</c> ticks a
    /// second (the performance counter in the app), passed in so this can be checked without a game.
    /// A process's frames are those of its busiest Direct3D swap chain while any had frames in the last
    /// <see cref="Recent"/>, else its kernel presents: a Direct3D game also produces kernel presents, and they must not
    /// count twice. Not thread-safe: the reader locks around it.
    /// </summary>
    internal sealed class FrameTally
    {
        /// <summary>Kept per stream, as PresentMon's output was: at most this many frames, none older than <see cref="Kept"/>.</summary>
        public const int MaxFrames = 2000;
        public static readonly TimeSpan Kept = TimeSpan.FromSeconds(20);
        /// <summary>What "frames now" means: the overlay's window, and how long Direct3D frames win over kernel presents.</summary>
        public static readonly TimeSpan Recent = TimeSpan.FromSeconds(2);
        /// <summary>
        /// A gap longer than this is a pause (a menu, the game in the background), not a frame: it starts the stream
        /// again instead of turning one second of the counter into a single very long frame.
        /// </summary>
        public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(1);

        private sealed class Stream
        {
            public long Last, LastFrame;
            public readonly Queue<(long At, double Ms)> Frames = new();
        }

        private readonly long _frequency;
        private readonly Dictionary<(int Pid, FrameSource Source, ulong Chain), Stream> _streams = new();

        public FrameTally(long frequency)
        {
            if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
            _frequency = frequency;
        }

        private long Ticks(TimeSpan span) => (long)(span.TotalSeconds * _frequency);

        /// <summary>
        /// One present. The time between it and the stream's previous one is a frame; the first of a stream only starts
        /// it. Kernel presents are one stream per process whatever <paramref name="chain"/> says. A time stamp that is
        /// not later than the stream's last (events can arrive out of order) is dropped.
        /// </summary>
        public void Add(int pid, FrameSource source, ulong chain, long timestamp)
        {
            var key = (pid, source, source == FrameSource.Kernel ? 0UL : chain);
            if (!_streams.TryGetValue(key, out var stream))
            {
                _streams[key] = new Stream { Last = timestamp };
                return;
            }
            if (timestamp <= stream.Last) return;
            long gap = timestamp - stream.Last;
            stream.Last = timestamp;
            if (gap > Ticks(MaxGap)) return;
            stream.Frames.Enqueue((timestamp, gap * 1000.0 / _frequency));
            stream.LastFrame = timestamp;
            while (stream.Frames.Count > MaxFrames) stream.Frames.Dequeue();
        }

        /// <summary>Forget frames older than <see cref="Kept"/>, and streams with nothing left that haven't presented since.</summary>
        public void Prune(long now)
        {
            long oldest = now - Ticks(Kept);
            List<(int, FrameSource, ulong)>? gone = null;
            foreach (var (key, stream) in _streams)
            {
                while (stream.Frames.Count > 0 && stream.Frames.Peek().At < oldest) stream.Frames.Dequeue();
                if (stream.Frames.Count == 0 && stream.Last < oldest) (gone ??= new()).Add(key);
            }
            if (gone != null) foreach (var key in gone) _streams.Remove(key);
        }

        public void Clear() => _streams.Clear();

        private int RecentCount(Stream stream, long now)
        {
            long since = now - Ticks(Recent);
            int count = 0;
            foreach (var frame in stream.Frames) if (frame.At > since) count++;
            return count;
        }

        /// <summary>
        /// The stream that stands for a process now (see the class): its busiest Direct3D swap chain with recent frames,
        /// else its kernel presents; when nothing is recent, whichever presented last. Null when it has none.
        /// </summary>
        private Stream? Chosen(int pid, long now)
        {
            Stream? best = null;
            int bestCount = 0;
            foreach (var (key, stream) in _streams)
            {
                if (key.Pid != pid || key.Source == FrameSource.Kernel) continue;
                int count = RecentCount(stream, now);
                if (count > bestCount) { best = stream; bestCount = count; }
            }
            if (best != null) return best;
            if (_streams.TryGetValue((pid, FrameSource.Kernel, 0UL), out var kernel) && RecentCount(kernel, now) > 0) return kernel;
            // Nothing recent: the stream that presented last, so its kept frames can still be read.
            foreach (var (key, stream) in _streams)
                if (key.Pid == pid && stream.Frames.Count > 0 && (best == null || stream.LastFrame > best.LastFrame)) best = stream;
            return best;
        }

        /// <summary>Every kept frame time (ms) of the process, oldest first; empty when it has none.</summary>
        public IReadOnlyList<double> FramesOf(int pid, long now) =>
            Chosen(pid, now) is { } stream ? stream.Frames.Select(f => f.Ms).ToList() : Array.Empty<double>();

        /// <summary>The process's frame times (ms) of the last <see cref="Recent"/>, oldest first.</summary>
        public IReadOnlyList<double> RecentFramesOf(int pid, long now)
        {
            if (Chosen(pid, now) is not { } stream) return Array.Empty<double>();
            long since = now - Ticks(Recent);
            return stream.Frames.Where(f => f.At > since).Select(f => f.Ms).ToList();
        }

        /// <summary>
        /// The process's frame rate over its frames of the last <paramref name="window"/> (frames ÷ the time they took)
        /// and how many they were. Null with fewer than <paramref name="atLeast"/> of them: stalled, loading, or not
        /// presenting. A short window follows a change at once, which a count of frames (the last 60) does not at 30 fps.
        /// </summary>
        public (double Rate, int Frames)? RateOf(int pid, long now, TimeSpan window, int atLeast)
        {
            if (Chosen(pid, now) is not { } stream) return null;
            long since = now - Ticks(window);
            int count = 0;
            double sum = 0;
            foreach (var frame in stream.Frames)
                if (frame.At > since) { count++; sum += frame.Ms; }
            return count >= atLeast && sum > 0 ? (1000 * count / sum, count) : null;
        }

        /// <summary>
        /// Which graphics events the process presented through in the last <see cref="Recent"/>: what Scarlett's frame
        /// limiter goes by (it limits DirectX 10–12 games only), without touching the game.
        /// </summary>
        public (bool Dxgi, bool D3D9, bool Kernel) SourcesOf(int pid, long now)
        {
            bool dxgi = false, d3d9 = false, kernel = false;
            foreach (var (key, stream) in _streams)
            {
                if (key.Pid != pid || RecentCount(stream, now) == 0) continue;
                switch (key.Source)
                {
                    case FrameSource.Dxgi: dxgi = true; break;
                    case FrameSource.D3D9: d3d9 = true; break;
                    case FrameSource.Kernel: kernel = true; break;
                }
            }
            return (dxgi, d3d9, kernel);
        }

        /// <summary>The processes with at least one frame in the last <see cref="Recent"/>.</summary>
        public IReadOnlyList<int> Processes(long now)
        {
            long since = now - Ticks(Recent);
            return _streams.Where(s => s.Value.Frames.Count > 0 && s.Value.LastFrame > since)
                .Select(s => s.Key.Pid).Distinct().ToList();
        }
    }
}
