using System;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// Developer frame probe only: why each garbage collection started, from the runtime's own events, so frames lost to
    /// collections can be traced to what set them off (large buffers, asked for, the normal allocation budget).
    /// </summary>
    internal sealed class FrameProbeGcReasons : EventListener
    {
        private static readonly string[] Reasons =
        {
            "budget", "asked", "low memory", "empty", "large buffer", "out of space", "out of large space", "asked (not forced)",
            "internal", "asked (low memory)", "asked (compacting)", "low memory (host)", "provisional", "low memory (host, blocking)",
        };

        private readonly ConcurrentDictionary<string, int> _counts = new();
        private readonly ConcurrentDictionary<string, long> _allocs = new();
        private bool _enabled;
        // The UI thread's Windows id, so a collection asked for on it (by the UI framework or Scarlett's UI code) can be told apart.
        internal static long UiOsThread;

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                _enabled = true;
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1); // GC keyword, with allocation samples (one per ~100 KB)
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (!_enabled || e.EventName == null || e.Payload == null) return;
            if (e.EventName.StartsWith("GCAllocationTick"))
            {
                string type = "?"; long amount = 0; bool large = false;
                for (int i = 0; i < e.Payload.Count && i < (e.PayloadNames?.Count ?? 0); i++)
                {
                    switch (e.PayloadNames![i])
                    {
                        case "TypeName": type = e.Payload[i] as string ?? "?"; break;
                        case "AllocationAmount64": amount = Convert.ToInt64(e.Payload[i]); break;
                        case "AllocationKind": large = Convert.ToInt32(e.Payload[i]) != 0; break;
                    }
                }
                string sample = $"{type}{(large ? " (large)" : "")} {(e.OSThreadId == UiOsThread ? "ui" : "bg")}";
                _allocs.AddOrUpdate(sample, amount, (_, n) => n + amount);
                return;
            }
            if (!e.EventName.StartsWith("GCStart")) return;
            int depth = -1, reason = -1;
            for (int i = 0; i < e.Payload.Count && i < (e.PayloadNames?.Count ?? 0); i++)
            {
                if (e.PayloadNames![i] == "Depth") depth = Convert.ToInt32(e.Payload[i]);
                else if (e.PayloadNames[i] == "Reason") reason = Convert.ToInt32(e.Payload[i]);
            }
            string where = reason is 1 or 7 or 10 ? (e.OSThreadId == UiOsThread ? " on ui" : " off ui") : "";
            string key = $"gen{depth} {(reason >= 0 && reason < Reasons.Length ? Reasons[reason] : "reason " + reason)}{where}";
            _counts.AddOrUpdate(key, 1, (_, n) => n + 1);
        }

        /// <summary>The most allocated types since the last call (sampled), by type and thread.</summary>
        internal string TakeAllocations()
        {
            var top = _allocs.ToArray().OrderByDescending(a => a.Value).Take(10).ToList();
            _allocs.Clear();
            return string.Join(", ", top.Where(a => a.Value >= 512 * 1024).Select(a => $"{a.Key} {a.Value / 1048576.0:F1} MB"));
        }

        /// <summary>The collections since the last call, by generation and reason.</summary>
        internal string Take()
        {
            var parts = _counts.Keys.OrderBy(k => k).Select(k => _counts.TryRemove(k, out int n) ? $"{k} x{n}" : null).Where(p => p != null);
            return string.Join(", ", parts);
        }
    }
}
