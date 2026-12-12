using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// Developer frame-time probe for the launcher UI. Off unless LocalState\dev-frame-probe exists at startup.
    /// While on, it keeps XAML rendering every frame and logs, per named segment, how far apart the UI thread's
    /// frames were: percentiles, the worst frame, and how many frames missed one or more vsyncs ("[Frame]" lines).
    /// A frame that took more than 25 ms is logged on its own with what was on screen.
    /// </summary>
    internal static class FrameProbe
    {
        private static readonly Stopwatch Clock = new();
        private static readonly List<double> Frames = new(4096);
        private static double _last;
        private static string _segment = "idle";
        private static Func<string>? _context;
        private static TimeSpan _lastRender;
        private static int _vsyncMisses;
        private static readonly List<string> Hitches = new();
        // How long after a frame starts the UI thread gets to idle work: that frame's layout, rendering and whatever else
        // ran on the UI thread. Large values mean the UI thread was the bottleneck; small ones with missed frames point
        // at the compositor or GPU.
        private static readonly List<double> Busy = new(4096);
        private static readonly Dictionary<string, List<double>> Work = new();
        private static Microsoft.UI.Dispatching.DispatcherQueue? _queue;
        // The frames right after a marked moment (a press), by how many frames after it: what each cost and how late it came.
        private const int After = 40;
        private static readonly List<double>[] AfterBusy = new List<double>[After], AfterGap = new List<double>[After];
        private static int _after = After;
        // The same frames split in two: up to XAML having drawn the frame (layout and rendering), and from there to the UI
        // thread going idle (whatever was queued behind the frame). With how many layout passes the frame had.
        private static readonly List<double>[] AfterDraw = new List<double>[After], AfterQueued = new List<double>[After];
        private static readonly List<int>[] AfterLayouts = new List<int>[After];
        private static double _frameStart, _frameDrawn;
        private static int _frameAfter = -1, _layouts;
        // Per press: from the press until the UI thread is through the first frame after it (what the eye waits for), and all the
        // UI-thread work it led to over the frames after it, the press's own handling included.
        private static readonly List<double> PressLatency = new(), PressWork = new();
        private static double _markAt, _pressWork = -1;
        private static bool _markFrameStarted;
        // Garbage collection pauses, counted as work for the frame they land before (any thread's collection stops this one).
        private static TimeSpan _lastPause;
        private static int _lastGen2;
        private static readonly List<string> GcNotes = new();
        private static long _allocatedAtSegment, _uiAllocatedAtSegment;
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [ThreadStatic] private static Dictionary<long, long>? _allocAt;
        private static readonly Dictionary<string, long> Allocated = new();
        private static int _uiThread;
        private static FrameProbeGcReasons? _gcReasons;

        internal static bool Enabled { get; private set; }

        /// <summary>Refresh interval of the display, in ms (120 Hz on the Ally X).</summary>
        internal static double VsyncMs { get; set; } = 1000.0 / 120;

        /// <summary>A rebuilt shell page: the probe, already running, names screens through its <paramref name="context"/>.</summary>
        internal static void UseContext(Func<string> context)
        {
            if (Enabled) _context = context;
        }

        internal static void StartIfRequested(Func<string> context)
        {
            try
            {
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-frame-probe");
                if (!File.Exists(flag)) return;
            }
            catch { return; }
            Enabled = true;
            _context = context;
            Clock.Start();
            _queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            _uiThread = Environment.CurrentManagedThreadId;
            FrameProbeGcReasons.UiOsThread = GetCurrentThreadId();
            _gcReasons = new FrameProbeGcReasons();
            CompositionTarget.Rendering += OnFrame;
            CompositionTarget.Rendered += OnDrawn;
            DebugLogger.Log("[Frame] probe on");
        }

        /// <summary>Starts a new measuring segment; the previous one is logged.</summary>
        internal static void Segment(string name)
        {
            if (!Enabled) return;
            Flush();
            _segment = name;
        }

        private static void OnFrame(object? sender, object e)
        {
            double now = Clock.Elapsed.TotalMilliseconds;
            if (e is RenderingEventArgs r)
            {
                // RenderingTime advances by whole vsyncs: a jump of two or more is a frame the compositor didn't get from us.
                if (_lastRender != default && (r.RenderingTime - _lastRender).TotalMilliseconds > VsyncMs * 1.5) _vsyncMisses++;
                _lastRender = r.RenderingTime;
            }
            if (_last > 0)
            {
                double dt = now - _last;
                Frames.Add(dt);
                // Logged with the segment, so writing the log doesn't land in the frames being measured.
                if (dt > 25 && Hitches.Count < 40) Hitches.Add(FormattableString.Invariant($"[Frame] hitch {dt:F1} ms at {now / 1000:F2} s in {_segment} ({_context?.Invoke()})"));
            }
            var pause = GC.GetTotalPauseDuration();
            double paused = (pause - _lastPause).TotalMilliseconds;
            _lastPause = pause;
            int gen2 = GC.CollectionCount(2);
            if (paused > 0.05)
            {
                // Named by the last collection's kind: its generation, background (bg) or blocking, compacting (c) or not.
                var gc = GC.GetGCMemoryInfo();
                AddWork(FormattableString.Invariant($"gc{gc.Generation}{(gc.Concurrent ? "bg" : "")}{(gc.Compacted ? "c" : "")}"), paused);
                if (gen2 != _lastGen2 && GcNotes.Count < 12)
                    GcNotes.Add(FormattableString.Invariant(
                        $"[Frame] gc gen2 in {_segment}: pause {paused:F1} ms, heap {gc.HeapSizeBytes / 1048576.0:F0} MB, promoted {gc.PromotedBytes / 1048576.0:F0} MB, memory load {gc.MemoryLoadBytes / 1048576.0:F0} of {gc.TotalAvailableMemoryBytes / 1048576.0:F0} MB (high at {gc.HighMemoryLoadThresholdBytes / 1048576.0:F0}), concurrent {gc.Concurrent}, compacted {gc.Compacted}"));
            }
            _lastGen2 = gen2;
            int after = _after < After ? _after++ : -1;
            if (after >= 0 && _last > 0) (AfterGap[after] ??= new()).Add(now - _last);
            _last = now;
            _frameStart = now;
            _frameDrawn = 0;
            _frameAfter = after;
            _layouts = 0;
            // The first frame after a press: the press is answered once the UI thread has got through it.
            double mark = 0;
            if (_markAt > 0 && !_markFrameStarted) { _markFrameStarted = true; mark = _markAt; }
            _queue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                double end = Clock.Elapsed.TotalMilliseconds, busy = end - now;
                Busy.Add(busy);
                if (mark > 0) PressLatency.Add(end - mark);
                if (after < 0) return;
                if (_pressWork >= 0) _pressWork += busy;
                (AfterBusy[after] ??= new()).Add(busy);
                // Only if this is still the frame OnDrawn answered for.
                if (_frameStart == now && _frameDrawn > 0) (AfterQueued[after] ??= new()).Add(end - _frameDrawn);
                // Counted here, once the frame's work is through: the page's LayoutUpdated can come after Rendered.
                if (_frameStart == now) (AfterLayouts[after] ??= new()).Add(_layouts);
            });
        }

        private static void OnDrawn(object? sender, RenderedEventArgs e)
        {
            _frameDrawn = Clock.Elapsed.TotalMilliseconds;
            if (_frameAfter < 0) return;
            (AfterDraw[_frameAfter] ??= new()).Add(_frameDrawn - _frameStart);
        }

        /// <summary>Counts a layout pass of the page, for the frame it lands in.</summary>
        internal static void NoteLayout()
        {
            if (Enabled) _layouts++;
        }

        /// <summary>
        /// Marks a moment (a press being handled): the frames that follow are also reported by their distance from it,
        /// which shows where the cost of one press lands.
        /// </summary>
        internal static void Mark()
        {
            if (!Enabled) return;
            // A second mark from inside the same press (the walk marks, then the tab switch it leads to marks again):
            // no frame has started since the first.
            if (_markAt > 0 && !_markFrameStarted) return;
            EndPress();
            _after = 0;
            _markAt = Clock.Elapsed.TotalMilliseconds;
            _markFrameStarted = false;
            _pressWork = 0;
        }

        /// <summary>The press's own handling, counted into its work (the walk times it around the handler).</summary>
        internal static void AddPressWork(double ms)
        {
            if (Enabled && _pressWork >= 0) _pressWork += ms;
        }

        private static void EndPress()
        {
            if (_pressWork >= 0) PressWork.Add(_pressWork);
            _pressWork = -1;
        }

        /// <summary>Times one piece of UI-thread work, reported per segment.</summary>
        internal static void AddWork(string name, double ms)
        {
            if (!Enabled) return;
            if (!Work.TryGetValue(name, out var list)) Work[name] = list = new List<double>();
            list.Add(ms);
        }

        internal static long Stamp()
        {
            if (!Enabled) return 0;
            long stamp = Stopwatch.GetTimestamp();
            var at = _allocAt ??= new();
            if (at.Count > 4096) at.Clear();
            at[stamp] = GC.GetAllocatedBytesForCurrentThread();
            return stamp;
        }

        internal static void AddWorkSince(string name, long stamp)
        {
            if (!Enabled || stamp == 0) return;
            AddWork(name, Stopwatch.GetElapsedTime(stamp).TotalMilliseconds);
            // What the piece of work allocated on this thread (laps inside it are counted in it too).
            if (_allocAt != null && _allocAt.Remove(stamp, out long before) && Environment.CurrentManagedThreadId == _uiThread)
                Allocated[name] = (Allocated.TryGetValue(name, out long sum) ? sum : 0) + GC.GetAllocatedBytesForCurrentThread() - before;
        }

        /// <summary>Logs the current segment's numbers and starts counting again.</summary>
        internal static void Flush()
        {
            if (!Enabled) return;
            foreach (var line in Hitches) DebugLogger.Log(line);
            Hitches.Clear();
            foreach (var line in GcNotes) DebugLogger.Log(line);
            GcNotes.Clear();
            long allocated = GC.GetTotalAllocatedBytes();
            if (_allocatedAtSegment > 0)
                DebugLogger.Log(FormattableString.Invariant(
                    $"[Frame] {_segment} memory: allocated {(allocated - _allocatedAtSegment) / 1048576.0:F1} MB ({(GC.GetAllocatedBytesForCurrentThread() - _uiAllocatedAtSegment) / 1048576.0:F1} on the UI thread), heap {GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0:F0} MB, collections gen0/1/2 {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}"));
            _allocatedAtSegment = allocated;
            _uiAllocatedAtSegment = GC.GetAllocatedBytesForCurrentThread();
            if (_gcReasons?.Take() is { Length: > 0 } reasons) DebugLogger.Log($"[Frame] {_segment} collections: {reasons}");
            if (_gcReasons?.TakeAllocations() is { Length: > 0 } types) DebugLogger.Log($"[Frame] {_segment} allocated types: {types}");
            var heavy = Allocated.Where(a => a.Value >= 256 * 1024).OrderByDescending(a => a.Value).Take(16).ToList();
            if (heavy.Count > 0)
                DebugLogger.Log(FormattableString.Invariant($"[Frame] {_segment} allocated by: {string.Join(", ", heavy.Select(a => FormattableString.Invariant($"{a.Key} {a.Value / 1048576.0:F1} MB")))}"));
            Allocated.Clear();
            if (Frames.Count < 2) { Frames.Clear(); Busy.Clear(); Work.Clear(); _vsyncMisses = 0; return; }
            var sorted = Frames.OrderBy(x => x).ToArray();
            double P(double q) => sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(q * sorted.Length))];
            double total = Frames.Sum();
            int late = Frames.Count(x => x > VsyncMs * 1.5), late2 = Frames.Count(x => x > VsyncMs * 2.5);
            DebugLogger.Log(FormattableString.Invariant(
                $"[Frame] {_segment}: n={Frames.Count} fps={Frames.Count * 1000 / total:F1} p50={P(0.5):F2} p95={P(0.95):F2} p99={P(0.99):F2} max={sorted[^1]:F1} ms, missed>=1: {late} ({100.0 * late / Frames.Count:F1}%), missed>=2: {late2}, compositor gaps: {_vsyncMisses}"));
            if (Busy.Count > 0)
            {
                var b = Busy.OrderBy(x => x).ToArray();
                string work = string.Concat(Work.Select(w => FormattableString.Invariant(
                    $", {w.Key} n={w.Value.Count} avg={w.Value.Average():F2} p50={w.Value.OrderBy(x => x).ElementAt(w.Value.Count / 2):F2} max={w.Value.Max():F1}")));
                DebugLogger.Log(FormattableString.Invariant(
                    $"[Frame] {_segment} ui: busy p50={b[b.Length / 2]:F2} p95={b[Math.Min(b.Length - 1, (int)(b.Length * 0.95))]:F2} p99={b[Math.Min(b.Length - 1, (int)(b.Length * 0.99))]:F2} max={b[^1]:F1} ms{work}"));
            }
            EndPress();
            if (PressLatency.Count > 0)
            {
                static string Stat(List<double> l) { var o = l.OrderBy(x => x).ToArray(); return FormattableString.Invariant($"p50={o[o.Length / 2]:F1} p95={o[Math.Min(o.Length - 1, (int)(o.Length * 0.95))]:F1} max={o[^1]:F1}"); }
                DebugLogger.Log($"[Frame] {_segment} per press (n={PressLatency.Count}): to first frame done {Stat(PressLatency)} ms; all UI work it led to {(PressWork.Count > 0 ? Stat(PressWork) : "-")} ms");
            }
            PressLatency.Clear();
            PressWork.Clear();
            _markAt = 0;
            if (AfterBusy[0] is { Count: > 0 })
            {
                static double Mid(List<double> list) => list.OrderBy(x => x).ElementAt(list.Count / 2);
                // Per frame after a press: typical and worst UI-thread work, and how many of them came late. Past the
                // first 8 frames only the ones with something in them are listed.
                var parts = Enumerable.Range(0, After).Where(i => AfterBusy[i] is { Count: > 0 } && (i < 8 || AfterBusy[i]!.Max() > 2 || (AfterGap[i]?.Any(x => x > VsyncMs * 1.5) ?? false))).Select(i => FormattableString.Invariant(
                    $"+{i}: {Mid(AfterBusy[i]!):F1}/{AfterBusy[i]!.Max():F1} late {AfterGap[i]?.Count(x => x > VsyncMs * 1.5) ?? 0}"));
                DebugLogger.Log($"[Frame] {_segment} after a press (busy p50/max ms, late frames of {AfterBusy[0]!.Count}): {string.Join(", ", parts)}");
            }
            if (AfterDraw[0] is { Count: > 0 })
            {
                var parts = Enumerable.Range(0, 6).Where(i => AfterDraw[i] is { Count: > 0 }).Select(i => FormattableString.Invariant(
                    $"+{i}: {AfterDraw[i]!.Max():F1} + {(AfterQueued[i] is { Count: > 0 } q ? q.Max() : 0):F1}, {(AfterLayouts[i] is { Count: > 0 } n ? n.Max() : 0)} layouts"));
                DebugLogger.Log($"[Frame] {_segment} frame parts (worst draw + queued ms): {string.Join("; ", parts)}");
            }
            foreach (var list in AfterDraw) list?.Clear();
            foreach (var list in AfterQueued) list?.Clear();
            foreach (var list in AfterLayouts) list?.Clear();
            foreach (var list in AfterBusy) list?.Clear();
            foreach (var list in AfterGap) list?.Clear();
            _after = After;
            Busy.Clear();
            Work.Clear();
            Frames.Clear();
            _vsyncMisses = 0;
        }
    }
}
