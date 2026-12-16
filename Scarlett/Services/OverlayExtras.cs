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
    /// use. Only for the items chosen, and only through what the owners already expose: nothing here sets anything, and
    /// Dynamic's and Battery life's state comes from <see cref="DynamicPowerControl.State"/>.
    ///
    /// What the settings say (Game presets, the fan mode, the way of control, Quick Resume's list) is read on the UI
    /// thread, which is the one that writes those collections, at most once a second while the overlay is up
    /// (<see cref="OverlayRefreshGate"/>), and handed to the overlay's thread as one immutable record. The counters
    /// (clock speed, video memory) are read on the overlay's thread through a PDH query each, kept open and made on a
    /// pool thread the first time their item is chosen: an item that is off makes and reads nothing.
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

        /// <summary>What the UI thread last read from the settings, for the items it was asked for.</summary>
        private sealed record FromSettings(string For, PowerLine? Power, int? FrameLimit, bool NotLimiting, bool? Preset, string? FanMode, int Frozen);

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly OverlayRefreshGate Gate = new();
        private static volatile FromSettings? _settings;
        private static Snapshot? _last;
        private static double _countersAt = double.NegativeInfinity;
        private static string _countersFor = "";
        private static (double? Ghz, double? Vram) _counters;

        /// <summary>The extras for the chosen items. Overlay thread: reads only what is already at hand, and asks for the rest.</summary>
        public static Snapshot Read(IReadOnlyCollection<string> chosen, bool full)
        {
            string forKey = (full ? "full:" : "") + string.Join(",", chosen);
            double now = Clock.Elapsed.TotalSeconds;
            bool Has(string id) => chosen.Contains(id);
            // Nothing chosen that the settings answer (only metrics): no ask, no work on the UI thread.
            bool needsSettings = Has("power") || Has("framelimit") || Has("preset") || (full && Has("fan")) || Has("frozen");
            if (needsSettings && Gate.Ask(now, forKey))
            {
                var items = new HashSet<string>(chosen);
                if (!PowerService.OnUi(() => Refresh(forKey, items, full))) Gate.Answered();
            }
            // The counters once a second (they move slowly), and at once for another set of items.
            if (now - _countersAt >= 1 || forKey != _countersFor)
            {
                _countersAt = now;
                _countersFor = forKey;
                _counters = (Has("clock") ? Counters.Ghz() : null, Has("vram") ? Counters.VramUsedGb() : null);
            }
            // Until the UI thread has answered for these items, what it said for others would be wrong: nothing then.
            var st = _settings is { } got && got.For == forKey ? got : null;
            var next = new Snapshot(
                st?.Power, st?.FrameLimit, st?.NotLimiting ?? false, st?.Preset, st?.FanMode, st?.Frozen ?? 0,
                _counters.Ghz, _counters.Vram, Has("vram") ? Counters.VramTotalGb() : null);
            // The same record while nothing changed (the overlay compares them whole).
            return _last = next == _last ? _last! : next;
        }

        /// <summary>
        /// Reads the settings for the chosen items and hands them to the overlay. UI thread: the one that writes them.
        /// Battery life's state reads the battery (DynamicPowerControl.State asks for its energy), which is not for the UI
        /// thread (the in-game menu and Quick access run on it over a game): that part is read on a pool thread after,
        /// as the Command Center bridge reads it, and the record goes out once it is in.
        /// </summary>
        private static void Refresh(string forKey, HashSet<string> chosen, bool full)
        {
            try
            {
                var game = PowerService.ForegroundGame;
                bool batteryLife = chosen.Contains("power") && Controlled()
                    && DynamicPowerControl.Way(game, PowerService.Source) == PowerWay.BatteryLife;
                var st = ReadSettings(forKey, chosen, full, game, power: !batteryLife);
                if (!batteryLife)
                {
                    _settings = st;
                    Gate.Answered();
                    return;
                }
                _ = Task.Run(() =>
                {
                    try { _settings = st with { Power = PowerNow(game) }; }
                    catch (Exception ex) { DebugLogger.Log($"[Overlay] Battery life state not read: {ex.Message}"); _settings = st; }
                    finally { Gate.Answered(); }
                });
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Overlay] settings not read: {ex.Message}");
                Gate.Answered();
            }
        }

        /// <summary>Scarlett controls the power limit on this device.</summary>
        private static bool Controlled() => PowerService.Supported && PowerService.ScarlettControl;

        /// <summary>What the settings say for the chosen items (the power line only with <paramref name="power"/>). UI thread.</summary>
        private static FromSettings ReadSettings(string forKey, HashSet<string> chosen, bool full, Game? game, bool power)
        {
            bool Has(string id) => chosen.Contains(id);
            int? frameLimit = Has("framelimit") ? FrameLimitNow(game) : null;
            return new FromSettings(forKey,
                Has("power") && power ? PowerNow(game) : null,
                frameLimit, frameLimit > 0 && FrameLimitCheck.NotLimiting,
                Has("preset") && game != null && GamePresets.InForceHere ? GamePresets.IsOn(game) : null,
                // The fan's mode has a row in Full only (Row and Compact show the fan's speed alone).
                full && Has("fan") ? FanModeNow(game) : null,
                Has("frozen") ? QuickResume.Games.Count : 0);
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

        /// <summary>
        /// The power limit and its way, while Scarlett controls performance on this device; else null. UI thread, except
        /// under Battery life (a pool thread: <see cref="Refresh"/>).
        /// </summary>
        private static PowerLine? PowerNow(Game? game)
        {
            if (!Controlled()) return null;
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

        // ── Counters ────────────────────────────────────────────────────

        /// <summary>
        /// The CPU's clock speed (Task Manager's "Speed": nominal frequency × % Processor Performance) and the graphics'
        /// dedicated memory in use (Task Manager's "Dedicated GPU memory", the busiest adapter), each through a PDH query
        /// of its own, made on a pool thread the first time it is asked for. Overlay thread.
        /// </summary>
        private static class Counters
        {
            private static readonly string[] ClockPaths =
                { @"\Processor Information(_Total)\Processor Frequency", @"\Processor Information(_Total)\% Processor Performance" };
            private const string VramPath = @"\GPU Adapter Memory(*)\Dedicated Usage";
            private static volatile PdhReading? _clock, _vram;
            private static int _clockMade, _vramMade;

            public static double? Ghz()
            {
                if (_clock is not { } q)
                {
                    Make(ref _clockMade, () => _clock = PdhReading.Open(ClockPaths), "clock speed");
                    return null;
                }
                return q.Collect() ? OverlayItemRules.ClockGhz(q.Value(0), q.Value(1)) : null;
            }

            public static double? VramUsedGb()
            {
                if (_vram is not { } q)
                {
                    Make(ref _vramMade, () => _vram = PdhReading.Open(VramPath), "video memory");
                    return null;
                }
                return q.Collect() && q.Largest(0) is double bytes ? OverlayItemRules.Gigabytes((long)bytes) : null;
            }

            /// <summary>What the graphics has (read once by GpuMemoryInUse).</summary>
            public static double? VramTotalGb() => GpuMemoryInUse.Megabytes is long mb ? OverlayItemRules.Gigabytes(mb * 1024 * 1024) : null;

            /// <summary>Makes a query once, off the overlay's thread (loading PDH's providers can take a moment); a refusal is logged and not tried again.</summary>
            private static void Make(ref int made, Func<PdhReading?> open, string what)
            {
                if (Interlocked.Exchange(ref made, 1) != 0) return;
                _ = Task.Run(() =>
                {
                    try { DebugLogger.Log(open() != null ? $"[Overlay] {what} counters ready" : $"[Overlay] no {what} counters"); }
                    catch (Exception ex) { DebugLogger.Log($"[Overlay] no {what} counters: {ex.Message}"); }
                });
            }
        }
    }
}
