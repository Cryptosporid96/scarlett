using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// What the overlay shows beside the shared metrics (CommandCenterBridge.Metrics): the power limit and its way of
    /// control, Game preset, the frame rate limit, the fan mode, frozen games, the CPU's clock speed and video memory in
    /// use. Read on the overlay's thread only for the items chosen, at most once a second (<see cref="Read"/>), and only
    /// through what the owners already expose: nothing here sets anything, and Dynamic's and Battery life's state comes
    /// from <see cref="DynamicPowerControl.State"/> as the Command Center bridge has it. Counters that take a while to
    /// set up (clock speed, video memory) are made on a pool thread; until then they read as unknown.
    /// </summary>
    internal static class OverlayExtras
    {
        /// <summary>
        /// One reading, compared whole by the overlay to decide whether to repaint (a record: equal values, equal
        /// readings). Null fields are not shown.
        /// </summary>
        internal sealed record Snapshot(
            PowerLine? Power,
            int? FrameLimit, bool NotLimiting,
            bool? Preset,
            string? FanMode,
            int Frozen,
            double? CpuGhz,
            double? VramGb, double? VramTotalGb);

        /// <summary>
        /// The power limit while Scarlett controls it: the way's id (PowerWays), Dynamic's target (fps), Battery life's
        /// time left to the end time asked for (min), the limit in force (W, 0: not known yet), and the line under it.
        /// </summary>
        internal sealed record PowerLine(string Way, int? Target, int? Left, int Applied, OverlayItemRules.PowerStatus Status, int? Reach, int Floor);

        private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);
        private static Snapshot? _last;
        private static DateTime _lastAt;
        private static string _lastFor = "";

        /// <summary>The extras for the chosen items, read again at most once a second (or when the items change). Overlay thread.</summary>
        public static Snapshot Read(IReadOnlyCollection<string> chosen, bool full)
        {
            string forKey = (full ? "full:" : "") + string.Join(",", chosen);
            var now = DateTime.UtcNow;
            if (_last != null && forKey == _lastFor && now - _lastAt < Every) return _last;
            _lastFor = forKey;
            _lastAt = now;
            bool Has(string id) => chosen.Contains(id);
            var game = PowerService.ForegroundGame;
            int? frameLimit = Has("framelimit") ? FrameLimitNow(game) : null;
            return _last = new Snapshot(
                Has("power") ? PowerNow(game) : null,
                frameLimit, frameLimit > 0 && FrameLimitCheck.NotLimiting,
                Has("preset") && game != null && GamePresets.InForceHere ? GamePresets.IsOn(game) : null,
                // The fan's mode has a row in Full only (Row and Compact show the fan's speed alone).
                full && Has("fan") ? FanModeNow(game) : null,
                Has("frozen") ? QuickResume.Games.Count : 0,
                Has("clock") ? Clock.Ghz() : null,
                Has("vram") ? Vram.UsedGb() : null,
                Has("vram") ? Vram.TotalGb() : null);
        }

        /// <summary>The frame rate limit: the driver's as last seen (no driver call), or Scarlett's own choice while it is off.</summary>
        private static int? FrameLimitNow(Game? game)
        {
            // The game's preset holds its own limit while it is on (FrameLimit's rule); otherwise the default.
            // TODO(#304): with Scarlett's own frame limiter merged, read what is in force through
            // FrameLimiter.LimitWriters.Shown and GameLimiter.Front, as the bridge's "frtc" does there.
            int? gameLimit = game != null && GamePresets.InForceHere && PowerService.HasProfile(game) ? GamePresets.FrameLimit(game) : null;
            return OverlayItemRules.FrameLimitShown(AmdGraphics.FrameLimitSeen, FrameRateLimits.Target(gameLimit, SettingsStore.Data.DefaultFrameLimit));
        }

        /// <summary>The power limit and its way, while Scarlett controls performance on this device; else null.</summary>
        private static PowerLine? PowerNow(Game? game)
        {
            if (!PowerService.Supported || !PowerService.ScarlettControl) return null;
            int applied = Math.Max(0, PowerService.AppliedWatts);
            // Null while the profile in use is Manual (DynamicPowerControl.State): the limit alone then.
            var dyn = DynamicPowerControl.State(game, PowerService.Source);
            string way = (string?)dyn?["way"] ?? PowerWays.ManualId;
            int? target = Int(dyn, "fps");
            int? left = Int(dyn, "left");
            int? reach = Int(dyn, "reach");
            bool quiet = Bool(dyn, "quiet"), shortOfTime = Bool(dyn, "short");
            var status = OverlayItemRules.Status(way, shortOfTime, quiet, reach, applied);
            return new PowerLine(way, way == PowerWays.DynamicId ? target : null, way == PowerWays.BatteryId ? left : null,
                applied, status, reach, PowerService.MinWatts);
        }

        private static int? Int(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        private static bool Bool(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

        /// <summary>The fan mode's label, where the device has fan profiles: the one in force, with the game's preset (as the frame limit).</summary>
        private static string? FanModeNow(Game? game)
        {
            if (!PowerService.Supported || Handheld.Current.Thermal is not { Available: true } thermal) return null;
            bool preset = game != null && GamePresets.InForceHere && PowerService.HasProfile(game);
            string? presetFan = preset && SettingsStore.Data.GamePresets.TryGetValue(game!.Key, out var p) ? p.Values.FanMode : null;
            string label = L10n.Get(thermal.KeyFor(OverlayItemRules.FanModeInForce(preset, presetFan, SettingsStore.Data.FanMode)));
            return label.Length > 0 ? label : null;
        }

        // ── Clock speed ─────────────────────────────────────────────────

        /// <summary>The CPU's clock speed from Windows' processor counters (what Task Manager shows as its speed).</summary>
        private static class Clock
        {
            private static PerformanceCounter? _performance, _frequency;
            private static int _making;

            public static double? Ghz()
            {
                if (_performance is not { } performance || _frequency is not { } frequency)
                {
                    if (Interlocked.Exchange(ref _making, 1) == 0) _ = Task.Run(Make);
                    return null;
                }
                try { return OverlayItemRules.ClockGhz(frequency.NextValue(), performance.NextValue()); }
                catch { return null; }
            }

            private static void Make()
            {
                try
                {
                    var performance = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", readOnly: true);
                    var frequency = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total", readOnly: true);
                    performance.NextValue(); // a rate: its first reading has nothing to compare with
                    frequency.NextValue();
                    _frequency = frequency;
                    _performance = performance;
                    DebugLogger.Log("[Overlay] clock speed counters ready");
                }
                catch (Exception ex) { DebugLogger.Log($"[Overlay] no clock speed: {ex.Message}"); } // _making stays set: not tried again
            }
        }

        // ── Video memory ────────────────────────────────────────────────

        /// <summary>
        /// The graphics' dedicated memory in use, from Windows' GPU adapter memory counters (Task Manager's "Dedicated GPU
        /// memory"), against what the graphics has (on an Ally, what the firmware set aside: GpuMemoryInUse). The
        /// adapters are listed again every 30 s on a pool thread; the busiest is the one shown.
        /// </summary>
        private static class Vram
        {
            private static volatile List<PerformanceCounter>? _counters;
            private static DateTime _listed;
            private static int _listing;

            public static double? UsedGb()
            {
                if (DateTime.UtcNow - _listed > TimeSpan.FromSeconds(30) && Interlocked.Exchange(ref _listing, 1) == 0)
                {
                    _listed = DateTime.UtcNow;
                    _ = Task.Run(List);
                }
                if (_counters is not { Count: > 0 } counters) return null;
                long most = 0;
                foreach (var c in counters)
                {
                    try { most = Math.Max(most, (long)c.NextValue()); } catch { }
                }
                return OverlayItemRules.Gigabytes(most);
            }

            public static double? TotalGb() => GpuMemoryInUse.Megabytes is long mb ? OverlayItemRules.Gigabytes(mb * 1024 * 1024) : null;

            private static void List()
            {
                try
                {
                    var category = new PerformanceCounterCategory("GPU Adapter Memory");
                    var fresh = category.GetInstanceNames()
                        .Select(n => new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", n, readOnly: true)).ToList();
                    var old = _counters;
                    _counters = fresh;
                    if (old != null) foreach (var c in old) c.Dispose();
                }
                catch (Exception ex)
                {
                    if (_counters == null) DebugLogger.Log($"[Overlay] no video memory reading: {ex.Message}");
                }
                finally { Volatile.Write(ref _listing, 0); }
            }
        }
    }
}
