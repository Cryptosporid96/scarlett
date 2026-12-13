using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Surfaces.Themes;
using System;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The ways of control beside Manual, per profile (the running game's Game preset while it is on, else the default; on
    /// battery and plugged in): Dynamic holds a frame rate target with the fewest watts (<see cref="DynamicPower"/>), and
    /// Battery life works out a ceiling for the chip from the energy left and the end time asked for
    /// (<see cref="BatteryLifePlan"/>), recalculated at every sample from what the rest of the device draws now, with
    /// Dynamic running under it when frame times can be read and the limit simply at the ceiling when they can't.
    ///
    /// <see cref="PowerService"/>'s 2 s tick asks <see cref="Limit"/> for the limit to apply (UI thread) and settles
    /// whether the way runs, holds or is off. While it runs (the game in front), a timer of its own takes a sample
    /// twice a second, one at a time, on a pool thread (the game's frame rate over its last second, the shared metrics,
    /// the battery's energy); each is handled back on the UI thread, which decides the next limit and asks PowerService
    /// to apply it at once when it moved. The rule is asked only once the last move is in force and a full second of
    /// frames lies after it (PowerService.DynamicLimitStands), so its moves follow one another as fast as the device
    /// takes them: about 1.3 s apart where a write takes milliseconds, a helper's confirmed write longer.
    ///
    /// While the rule is at work for a game (running or holding), its frame rate target is also the graphics driver's
    /// frame rate limit (FrameLimit.Cap), so no frame above the target is drawn from the first moment and a lowered
    /// target shows at once; the rule then finds the fewest watts that hold it. The player's own limit comes back when
    /// the way is off for any reason. Where the driver does not hold the cap, the rule works from the frames above the
    /// target, as it would without one.
    /// A profile on Manual costs one settings read per tick: no timer, no frame trace, no sensor read; a way that
    /// holds or is off has no timer either.
    /// </summary>
    internal static class DynamicPowerControl
    {
        /// <summary>The first sample after the game comes back to the front (or a way starts) is not judged: its frames are from before.</summary>
        private static readonly TimeSpan AfterHold = TimeSpan.FromMilliseconds(1500);
        /// <summary>
        /// While a way runs a sample is taken this often: short enough that a fall of the frame rate is seen and
        /// answered within the second, and no shorter, since each sample is the last second of frames anyway.
        /// </summary>
        private static readonly TimeSpan SampleEvery = TimeSpan.FromMilliseconds(500);
        /// <summary>The battery's energy moves slowly: read at most this often while Battery life runs (ms).</summary>
        private const long EnergyMs = 5_000;
        /// <summary>A whole-device reading older than this is not "what the rest of the device draws now" for a tile that is being shown.</summary>
        private static readonly TimeSpan FreshDraw = TimeSpan.FromSeconds(3);
        /// <summary>How often the screen's refresh rate and the driver's own frame rate limit are read again while a way runs.</summary>
        private const long ContextMs = 30_000;

        // UI thread only. The way's own state between ticks is WayRun's (testable); here are the readings around it.
        private static readonly WayRun Run = new();
        private static readonly WayGuard Guard = new();
        // The state last written to the log, so each change is one line and a tick that changes nothing writes none.
        private static (string Profile, PowerWay Way, PowerWayState State, WayReason Why)? _noted;
        private static readonly RestOfDevice Rest = new();
        private static readonly WriteRate Moves = new();
        private static Game? _game;
        private static PowerSource _source;
        // The timer behind the samples: made at the first run, running only while a way runs.
        private static DispatcherQueueTimer? _fast;
        // Whether the way at work uses frame times, as the last tick found.
        private static bool _frames;
        // The limit change the rest-of-device figure last heard of (PowerService.LimitSince).
        private static DateTime _restMoved;
        // The way held because the chip was not at the limit asked for; cleared by the first sample after (UI thread).
        private static bool _limitWasOff;
        // Said once each: how often the battery's draw reading changes, and that the target can't be reached.
        private static bool _drawPaceSaid, _reachSaid;
        // Since when the game has run above the target although the driver holds the cap (the rule's clock; NaN: it
        // doesn't), and whether that was said.
        private static double _overCapSince = double.NaN;
        private static bool _overCapSaid;
        // Since when the rule has said the target can't be reached (its clock; NaN: it doesn't).
        private static double _reachSince = double.NaN;
        /// <summary>"Can't reach" is shown and logged after the rule has said so for this long (s).</summary>
        private const double ReachSeconds = 5;
        /// <summary>A game still well above its target after this long under the cap is one the driver's limit does not act on (s).</summary>
        private const double OverCapSeconds = 10;

        // Any thread.
        private static int _sampling;
        private static volatile Shown? _shown;
        private static double _restWatts = BatteryLifePlan.DefaultRestWatts;
        private static int _hz, _driverLimit;
        private static long _hzAt = long.MinValue, _driverLimitAt = long.MinValue, _energyAt = long.MinValue, _capCheckedAt = long.MinValue;
        private static double _energyWh = double.NaN;

        /// <summary>
        /// What the bridge's state says about the way at work: for which profile and way, its state, the frame rate last
        /// sampled, and the frame rate the game gives when Dynamic's target can't be reached (else null).
        /// </summary>
        private sealed record Shown(string Profile, PowerWay Way, PowerWayState State, int? Fps, bool Quiet, int? Reach);

        /// <summary>
        /// What one sample read, off the UI thread. <paramref name="Seconds"/> is the same moment on a clock that only
        /// goes forward (the rule's waits are counted on it); the draw pair has its own time, as the shared metrics are
        /// up to 0.8 s old.
        /// </summary>
        private readonly record struct Reading(DateTime At, double Seconds, bool Frames, double? Fps, double? Gpu,
            DateTime DrawAt, double? Apu, double? Draw, double? EnergyWh);

        // ── The profile's choices ──────────────────────────────────────

        /// <summary>The game's preset while it is on (its profile is the one in use), else null: the default profile.</summary>
        private static GamePreset? Preset(Game? game) =>
            game != null && SettingsStore.Data.GamePresets.TryGetValue(game.Key, out var p) && p.On ? p : null;

        private static string? SavedId(Game? game, PowerSource source)
        {
            bool battery = source == PowerSource.Battery;
            if (Preset(game) is { } p) return battery ? p.WayBattery : p.WayPlugged;
            var d = SettingsStore.Data;
            return battery ? d.DefaultPowerWayBattery : d.DefaultPowerWayPlugged;
        }

        /// <summary>The saved way of a profile, resolved (an end time that passed makes Battery life Dynamic). Any thread.</summary>
        internal static PowerWay Way(Game? game, PowerSource source)
        {
            // Nothing saved is Manual: the common case reads one field and stops.
            if (SavedId(game, source) is not string id) return PowerWay.Manual;
            var saved = PowerWays.Parse(id);
            if (saved == PowerWay.Manual) return saved;
            return PowerWays.Resolve(saved, source == PowerSource.Battery, SettingsStore.Data.BatteryLifeUntilUtc, DateTime.UtcNow);
        }

        /// <summary>
        /// Choose a way for a profile. Returns a resource key saying why not, or null. Dynamic needs the frame counter's
        /// setup; Battery life does not (its ceiling comes from the battery alone) but exists only for the battery profile;
        /// both need Scarlett's power control on a supported device. UI thread.
        /// </summary>
        internal static string? SetWay(Game? game, PowerSource source, PowerWay way)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return "NotWhilePreviewing";
            if (way != PowerWay.Manual)
            {
                if (!PowerService.Supported || !PowerService.ScarlettControl) return "ArmouryCrateControlSwitchScarlettPerformance2";
                if (way == PowerWay.BatteryLife && source != PowerSource.Battery) return "PowerWayBatteryOnly";
                if (way == PowerWay.Dynamic && !FramesReadable(ask: true)) return "PowerWayNeedsFrameCounter";
            }
            var d = SettingsStore.Data;
            // Manual is saved as nothing, as settings from before the ways have it.
            string? id = way == PowerWay.Manual ? null : PowerWays.Id(way);
            bool battery = source == PowerSource.Battery;
            if (Preset(game) is { } preset)
            {
                if (battery) preset.WayBattery = id;
                else preset.WayPlugged = id;
            }
            else if (battery) d.DefaultPowerWayBattery = id;
            else d.DefaultPowerWayPlugged = id;
            string end = "";
            var now = DateTime.UtcNow;
            if (way == PowerWay.BatteryLife && (d.BatteryLifeUntilUtc is not DateTime until || until <= now))
            {
                // No end time ahead: what the battery gives at the limit in force now, so switching it on changes little.
                if (EnergyWh() is double energy)
                {
                    // What the rest of the device draws now, not the default: the first ceiling then stands when the
                    // samples start, rather than jumping a few watts ten seconds later.
                    double rest = SeedRest(now);
                    var range = BatteryLifePlan.Range(energy, rest, PowerService.MinWatts, PowerService.MaxWatts);
                    int watts = PowerService.AppliedWatts > 0 ? PowerService.AppliedWatts : WayRun.StartWatts;
                    var left = BatteryLifePlan.Start(energy, rest, watts, range);
                    d.BatteryLifeUntilUtc = now + left;
                    end = $", to last {Hours(left)} ({energy:0.0} Wh at {watts} W, rest {rest:0.0} W)";
                }
                else end = ", no battery reading: no end time set";
            }
            SettingsStore.Save();
            DebugLogger.Log($"[Power] {(Preset(game) != null ? game!.Name : "default")} {PowerService.SourceName(source)}: way → {PowerWays.Id(way)}{end}");
            PowerService.Reapply();
            return null;
        }

        /// <summary>Dynamic's frame rate target for a profile: the one saved, inside what makes sense now (DynamicTarget). Any thread.</summary>
        internal static int FpsTarget(Game? game, PowerSource source)
        {
            bool battery = source == PowerSource.Battery;
            int saved = Preset(game) is { } p
                ? (battery ? p.DynamicFpsBattery : p.DynamicFpsPlugged)
                : (battery ? SettingsStore.Data.DefaultDynamicFpsBattery : SettingsStore.Data.DefaultDynamicFpsPlugged);
            return DynamicTarget.Effective(saved, FrameLimitNow(game), RefreshHz());
        }

        /// <summary>Save Dynamic's frame rate target for a profile (kept inside Lowest..Highest as they are now). UI thread.</summary>
        internal static void SetFpsTarget(Game? game, PowerSource source, int fps)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return;
            int highest = DynamicTarget.Highest(FrameLimitNow(game), RefreshHz());
            fps = Math.Clamp(fps, Math.Min(DynamicTarget.Lowest, highest), highest);
            bool battery = source == PowerSource.Battery;
            if (Preset(game) is { } p)
            {
                if (battery) p.DynamicFpsBattery = fps;
                else p.DynamicFpsPlugged = fps;
            }
            else if (battery) SettingsStore.Data.DefaultDynamicFpsBattery = fps;
            else SettingsStore.Data.DefaultDynamicFpsPlugged = fps;
            SettingsStore.Save();
            DebugLogger.Log($"[Power] {(Preset(game) != null ? game!.Name : "default")} {PowerService.SourceName(source)}: dynamic target {fps} fps");
            // The rule is at work: the cap moves with the target now, not at the next sample.
            if (Run.Active && Run.State != PowerWayState.Off && _frames && CapReady(_game)) FrameLimit.Cap(FpsTarget(_game, _source));
        }

        /// <summary>
        /// The battery should last this long from now, kept inside what can be asked for now (BatteryLifePlan.Range: the
        /// longest is what the model's lowest limit gives with what the rest of the device draws now). While Battery life
        /// is at work the ceiling is worked out here and applied in the same call, not at the next sample. UI thread.
        /// </summary>
        internal static void SetBatteryLeft(TimeSpan left)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return;
            if (EnergyWh() is not double energy)
            {
                DebugLogger.Log("[Power] battery life: no battery reading, the time asked for is not set");
                return;
            }
            var now = DateTime.UtcNow;
            bool atWork = Run.Active && Run.Way == PowerWay.BatteryLife && Run.State != PowerWayState.Off;
            // While it runs the samples keep the figure; otherwise a reading the menu just took, where there is one.
            double rest = atWork && Run.State == PowerWayState.Run ? RestWatts : SeedRest(now);
            int floor = PowerService.MinWatts, max = PowerService.MaxWatts;
            var (shortest, longest) = BatteryLifePlan.Range(energy, rest, floor, max);
            if (left < shortest) left = shortest;
            if (left > longest) left = longest;
            SettingsStore.Data.BatteryLifeUntilUtc = now + left;
            SettingsStore.Save();
            Run.Ceiling = 0;
            string applied = "";
            if (atWork)
            {
                Run.Ceiling = BatteryLifePlan.Settle(0, BatteryLifePlan.ChipBudget(energy, left, rest), floor, max);
                // Without frame times the limit is the ceiling; with them Dynamic works under it, and raises by itself
                // when a higher ceiling leaves room.
                int next = _frames ? Math.Min(Run.Chosen, Run.Ceiling) : Run.Ceiling;
                applied = $" → ceiling {Run.Ceiling} W, limit {next} W";
                if (next != Run.Chosen)
                {
                    Run.Chosen = next;
                    PowerService.DynamicMoved();
                }
            }
            DebugLogger.Log($"[Power] battery life: to last {Hours(left)} ({energy:0.0} Wh, rest {rest:0.0} W){applied}");
        }

        /// <summary>
        /// A limit was set by hand for a profile (LT / RT, a level, the watt slider): that profile goes back to Manual.
        /// Saves when it changed something. UI thread. A game whose preset is off has no way of its own: nothing changes.
        /// </summary>
        internal static void ToManual(Game? game, PowerSource source)
        {
            bool battery = source == PowerSource.Battery;
            var d = SettingsStore.Data;
            if (game != null)
            {
                if (Preset(game) is not { } p) return;
                if (PowerWays.Parse(battery ? p.WayBattery : p.WayPlugged) == PowerWay.Manual) return;
                if (battery) p.WayBattery = null;
                else p.WayPlugged = null;
            }
            else
            {
                if (PowerWays.Parse(battery ? d.DefaultPowerWayBattery : d.DefaultPowerWayPlugged) == PowerWay.Manual) return;
                if (battery) d.DefaultPowerWayBattery = null;
                else d.DefaultPowerWayPlugged = null;
            }
            SettingsStore.Save();
            DebugLogger.Log($"[Power] {game?.Name ?? "default"} {PowerService.SourceName(source)}: way → manual (a limit was chosen by hand)");
        }

        // ── At work ─────────────────────────────────────────────────────

        /// <summary>
        /// PowerService.Tick, UI thread, only under Scarlett control on a supported device with no override: the limit to
        /// apply now, or null while the way is Off (the profile's own limit applies). <paramref name="profileWatts"/> is
        /// the limit the profile would have: where a way starts from.
        /// </summary>
        internal static int? Limit(Game? game, PowerSource source, int profileWatts) =>
            Guard.Limit(() => LimitNow(game, source, profileWatts), Failed, LogFault);

        /// <summary>The way's work failed (WayGuard): off until Scarlett is started again, the profile's own limit from the next tick on.</summary>
        private static void Failed()
        {
            FpsService.WantedByPower = false;
            Halt();
            _noted = null;
        }

        private static void LogFault(string what) =>
            DebugLogger.Log($"[Power] dynamic / battery life: {PowerWays.Say(PowerWayState.Off, WayReason.Fault)}: {what}");

        private static int? LimitNow(Game? game, PowerSource source, int profileWatts)
        {
            var way = Way(game, source);
            if (way == PowerWay.Manual)
            {
                // Said once, and only after a way was at work or was said to wait: a profile that is always on Manual
                // pays one null check here.
                if (_noted is { } before)
                {
                    _noted = null;
                    // The profile in use is another one now. Why: the game the way worked for was frozen or closed (a
                    // frozen game is no longer the running game, so Home's profile is the one in use), or the profile
                    // itself was put on Manual.
                    var was = _game;
                    var left = PowerWays.WhyLeft(was != null, was != null && QuickResume.IsSuspended(was.Key), was != null && game?.Key == was.Key);
                    DebugLogger.Log($"[Power] {PowerWays.Id(before.Way)}: {PowerWays.Say(PowerWayState.Off, left)}");
                }
                Halt();
                return null;
            }
            // Read only for a game that runs: over Home every way is Off whatever they say.
            bool frozen = game != null && QuickResume.IsSuspended(game.Key);
            bool frames = game != null && FramesReadable(ask: false);
            // In front: the window the player is playing is one of the game's processes. That sees through Quick access
            // (the sidebar or card in its own window beside a live game: GameSession.PlayerForeground), so the limit keeps
            // moving while the player watches it there. Home or the full menu in front (Scarlett's own window), or
            // anything else (a browser, a launcher), holds.
            int front = game != null ? GameSession.ForegroundProcessId : 0;
            bool inFront = game != null && PowerService.IsProcessOf(game, front);
            string profile = ProfileKey(game, source);
            // Scarlett's own window in front (Home, the full menu) is named apart from another program, for the log.
            bool shell = game != null && !inFront && GameSession.IsForeground(App.MainHwnd);
            // A game that has not been in front since the way came into force for it has no limit of the way's to hold:
            // Off until it has run once (the profile's own limit and plan stay), Hold afterwards.
            var (state, why) = PowerWays.Status(way, true, game != null, frozen, inFront, !Sleep.SleepCoordinator.Active, frames,
                Run.RanFor(profile), shell, !LimitUncertain);
            Note(game, source, profile, way, state, why);
            if (state == PowerWayState.Off)
            {
                Halt();
                return null;
            }

            // Another game or power source starts over from the profile's limit; another way keeps the limit; a short
            // hold keeps what the rule learned (WayRun.Step).
            int chosen = Run.Step(profile, way, state, frames, profileWatts, PowerService.MinWatts, PowerService.MaxWatts, DateTime.UtcNow);
            // The chip was not at the limit asked for: whatever the rule was judging, and what it learned from the last
            // readings, may be about another limit. It starts over when the limit is in force again.
            if (why == WayReason.LimitNotApplied)
            {
                Run.Rule.Reset();
                _limitWasOff = true;
            }
            _game = game;
            _source = source;
            // The trace only while a way runs and uses frame times (Battery life without them needs none: its limit is
            // the ceiling).
            FpsService.WantedByPower = Run.TraceWanted;
            _frames = frames;
            // The rule's target is the driver's frame rate limit while it is at work for this game, in Battery life too
            // when Dynamic runs under its ceiling. It stays through a hold: the game is still the running game, as its
            // own frame rate limit stays while Home is in front, and the menu opening and closing costs no driver write.
            FrameLimit.Cap(frames && CapReady(game) ? FpsTarget(game, source) : 0);
            if (state == PowerWayState.Hold)
            {
                StopSampling();
                Show(profile, way, state, null, false, null);
                return chosen;
            }
            if (_shown is not { } shown || shown.Profile != profile || shown.Way != way || shown.State != state) Show(profile, way, state, null, false, null);
            StartSampling();
            return chosen;
        }

        /// <summary>
        /// The way runs: samples every <see cref="SampleEvery"/> from now on, the first one at once. Without a
        /// dispatcher to make the timer on, each of PowerService's ticks takes one instead. UI thread.
        /// </summary>
        private static void StartSampling()
        {
            if (_fast == null && DispatcherQueue.GetForCurrentThread() is { } ui)
            {
                _fast = ui.CreateTimer();
                _fast.Interval = SampleEvery;
                _fast.Tick += (_, _) => Guard.Step(Sample, Failed, LogFault);
            }
            if (_fast is { IsRunning: true }) return;
            _fast?.Start();
            Sample();
        }

        private static void StopSampling()
        {
            if (_fast is { IsRunning: true } fast) fast.Stop();
        }

        /// <summary>
        /// Whether the chip is not at the limit asked for right now (a Legion Go's firmware that drops limit writes after
        /// a resume from hibernate, or the recovery from that under way). While true the ways hold, with the reason in
        /// the log, and read nothing.
        ///
        /// SEAM FOR PR #250 (legion-limit-recovery), which adds PowerService.LimitUncertain: until that is in main this
        /// is always false. When both are in one tree, the body becomes <c>PowerService.LimitUncertain</c> and nothing
        /// else changes: everything that holds the way is already built on this.
        /// </summary>
        private static bool LimitUncertain => false;

        /// <summary>
        /// The timer's tick (UI thread): start one sample, unless the last is still being read, the way no longer runs,
        /// or the game has just left the front (the next tick of PowerService then holds the way).
        /// </summary>
        private static void Sample()
        {
            if (!Run.Active || Run.State != PowerWayState.Run)
            {
                StopSampling();
                return;
            }
            if (LimitUncertain)
            {
                // Found between two of PowerService's ticks: have it look now, which puts the way on hold (LimitNow).
                PowerService.DynamicMoved();
                return;
            }
            int front = GameSession.ForegroundProcessId;
            if (_game is { } game && !PowerService.IsProcessOf(game, front)) return;
            if (Interlocked.CompareExchange(ref _sampling, 1, 0) != 0) return;
            StartSample(Run.Generation, _game, _frames, Run.Way == PowerWay.BatteryLife, front);
        }

        /// <summary>
        /// PowerService.Tick's own ways out while a way was in force (no control, the override): the way is off, said once
        /// with the reason. UI thread.
        /// </summary>
        internal static void Stop(WayReason why)
        {
            Halt();
            if (_noted is not { } before || before.State == PowerWayState.Off) return;
            _noted = before with { State = PowerWayState.Off, Why = why };
            DebugLogger.Log($"[Power] {PowerWays.Id(before.Way)}: {PowerWays.Say(PowerWayState.Off, why)}");
        }

        /// <summary>
        /// The way is off: forget everything, and the frame trace is no longer wanted (WayRun.Stop). UI thread; nothing to
        /// do while no way was at work.
        /// </summary>
        private static void Halt()
        {
            StopSampling();
            if (!Run.Stop() && _shown == null) return;
            FpsService.WantedByPower = Run.TraceWanted;
            _game = null;
            _shown = null;
            _reachSaid = false;
            _reachSince = double.NaN;
            _overCapSince = double.NaN;
            _overCapSaid = false;
            Moves.Reset();
            // The player's own frame rate limit comes back (FrameLimit.EndCap); nothing to do when no cap was asked for.
            FrameLimit.Cap(0);
        }

        /// <summary>
        /// Whether the highest target is known, so a cap can't be put above the player's own limit: a limit was chosen in
        /// Scarlett, or the driver's own one has been read by a sample (the first is taken as the way starts).
        /// </summary>
        private static bool CapReady(Game? game) => ScarlettFrameLimit(game) != null || Volatile.Read(ref _driverLimitAt) != long.MinValue;

        /// <summary>The way's state and the reason for it, to the log: one line per change, none per tick.</summary>
        private static void Note(Game? game, PowerSource source, string profile, PowerWay way, PowerWayState state, WayReason why)
        {
            if (_noted is { } n && n.Profile == profile && n.Way == way && n.State == state && n.Why == why) return;
            _noted = (profile, way, state, why);
            DebugLogger.Log($"[Power] {PowerWays.Id(way)} [{game?.Name ?? "no game"}, {(source == PowerSource.Battery ? "battery" : "plugged")}]: {PowerWays.Say(state, why)}");
        }

        private static string ProfileKey(Game? game, PowerSource source) => (game?.Key ?? "") + "|" + (source == PowerSource.Plugged ? "plugged" : "battery");

        private static void Show(string profile, PowerWay way, PowerWayState state, int? fps, bool quiet, int? reach)
        {
            if (_shown is { } s && s.Profile == profile && s.Way == way && s.State == state && s.Fps == fps && s.Quiet == quiet && s.Reach == reach) return;
            _shown = new Shown(profile, way, state, fps, quiet, reach);
        }

        /// <summary>
        /// One look, on a pool thread: the game's own frame rate over its last second (when frame times are wanted; never
        /// another program's), the GPU, APU and whole-device draw from the metrics the overlay and the widget share (at
        /// most 0.8 s old), and for Battery life the battery's energy (every <see cref="EnergyMs"/>); every
        /// <see cref="ContextMs"/> also the refresh rate and the driver's own frame rate limit. Handled back on the UI
        /// thread (<see cref="OnSample"/>).
        /// </summary>
        private static void StartSample(int generation, Game? game, bool frames, bool battery, int front)
        {
            // Only when Scarlett has never chosen a frame rate limit does the driver's own one count.
            bool driverLimit = ScarlettFrameLimit(game) == null;
            // The game's processes as the running-games watch has them now: only their frames count as the game's.
            var pids = frames && game != null ? PowerService.ProcessIdsOf(game) : null;
            _ = Task.Run(() =>
            {
                try
                {
                    double? fps = pids != null ? FpsService.RateOf(pids, front) : null;
                    var m = CommandCenterBridge.Metrics.Latest();
                    // The pair as that reading took it, with its time (the same reading can come back for two samples).
                    var draw = CommandCenterBridge.Metrics.LastDraw;
                    double? energy = battery ? EnergyCached() : null;
                    RefreshHz();
                    if (driverLimit) DriverLimit();
                    if (frames) CheckCap();
                    var at = DateTime.UtcNow;
                    var reading = new Reading(at, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, frames, fps, (double?)m["gpu"],
                        draw?.At ?? at, draw?.Apu, draw?.Device, energy);
                    PowerService.OnUi(() => OnSample(generation, reading));
                }
                catch (Exception ex) { DebugLogger.Log($"[Power] dynamic sample failed: {ex.Message}"); }
                finally { Volatile.Write(ref _sampling, 0); }
            });
        }

        /// <summary>A sample is back (UI thread): the ceiling, the next limit, and the limit applied at once when it moved. A fault turns the ways off (WayGuard).</summary>
        private static void OnSample(int generation, Reading r) =>
            Guard.Step(() => HandleSample(generation, r), Failed, LogFault);

        private static void HandleSample(int generation, Reading r)
        {
            if (generation != Run.Generation || !Run.Active || Run.State != PowerWayState.Run || Run.Profile is not string profile) return;
            // A sample read while the chip was not at the limit asked for: neither the rule nor the rest-of-device figure
            // takes it. The next tick holds the way.
            if (LimitUncertain) return;
            int floor = PowerService.MinWatts, max = PowerService.MaxWatts;
            bool batteryLife = Run.Way == PowerWay.BatteryLife;
            // The whole device's draw exists only on battery, where Battery life runs.
            if (_source == PowerSource.Battery)
            {
                // The limit is in force again after a stretch where it was not: the battery's reading still has that
                // stretch in it, so the pairs wait as they do after a write.
                if (_limitWasOff)
                {
                    _limitWasOff = false;
                    Rest.LimitMoved(r.At);
                }
                // A limit written or confirmed since the last sample: the pairs wait for the battery's reading to follow it.
                if (PowerService.LimitSince is var since && since != _restMoved)
                {
                    _restMoved = since;
                    Rest.LimitMoved(since);
                }
                Rest.Add(r.DrawAt, r.Draw, r.Apu);
                Volatile.Write(ref _restWatts, Rest.Watts);
                if (!_drawPaceSaid && Rest.DrawChangeSeconds is double pace)
                {
                    // Battery life's ceiling cannot follow the device faster than this reading moves.
                    _drawPaceSaid = true;
                    DebugLogger.Log($"[Power] the battery's draw reading changes about every {pace:0.0} s here (sampled every {SampleEvery.TotalSeconds:0.0} s)");
                }
            }
            int ceiling = max;
            int ceilingBefore = Run.Ceiling;
            TimeSpan left = TimeSpan.Zero;
            double chip = double.MaxValue;
            if (batteryLife)
            {
                if (SettingsStore.Data.BatteryLifeUntilUtc is DateTime until) left = until - r.At;
                if (r.EnergyWh is double energy)
                {
                    chip = BatteryLifePlan.ChipBudget(energy, left, Rest.Watts);
                    Run.Ceiling = BatteryLifePlan.Settle(Run.Ceiling, chip, floor, max);
                }
                ceiling = Run.Ceiling > 0 ? Run.Ceiling : max;
            }
            // Frame times were read for this sample: Dynamic's rule decides under the ceiling; otherwise the limit is the ceiling.
            bool frames = r.Frames;
            int target = FpsTarget(_game, _source);
            if (frames)
            {
                // The target may have moved without a press (another frame rate limit, another refresh rate).
                if (CapReady(_game)) FrameLimit.Cap(target);
                NoteOverCap(r, target);
            }
            int next;
            if (!frames)
            {
                // Battery life with neither frame times nor a ceiling yet (no battery reading): the limit stays where it is.
                next = batteryLife && Run.Ceiling <= 0 ? Run.Chosen : Math.Clamp(ceiling, floor, Math.Max(floor, max));
            }
            else if (PowerService.DynamicLimitStands(Run.Chosen, r.At) && r.At - Run.RunSince >= AfterHold)
                next = Run.Rule.Next(r.Seconds, Run.Chosen, target, new DynamicSample(r.Fps, r.Gpu), floor, ceiling);
            else
            {
                // The limit last chosen is not in force yet (a helper's write on its way), or has not stood for a full
                // second of frames, or the game has only just come back to the front: the frame rate read is not that
                // limit's in play, so the rule is not asked. One decision per settled write; the ceiling still counts at once.
                next = Math.Clamp(Run.Chosen, floor, Math.Max(floor, ceiling));
            }
            // The trace is on and none of the game's known processes presents (a launcher's window in front, a
            // process the watch doesn't have): the rule can only hold. Said once, here and on the tile.
            if (frames && Run.Presented(r.Fps != null))
                DebugLogger.Log(Run.Quiet
                    ? $"[Power] {PowerWays.Id(Run.Way)}: running, but none of the game's known processes presents frames: holding {next} W"
                    : $"[Power] {PowerWays.Id(Run.Way)}: the game presents frames again");
            // More watts don't bring the game to the target: Dynamic holds the lowest limit that gives what it can do.
            // Said on the tile and in the log only once it has stood for a few seconds: a dip of the scene that watts
            // don't fix is over before then.
            int? reach = frames && !batteryLife ? Run.Rule.Reachable : null;
            if (reach == null) _reachSince = double.NaN;
            else if (double.IsNaN(_reachSince)) _reachSince = r.Seconds;
            if (reach != null && r.Seconds - _reachSince < ReachSeconds) reach = null;
            Show(profile, Run.Way, Run.State, r.Fps is double now ? (int?)(int)Math.Round(now) : null, frames && Run.Quiet, reach);
            bool moved = next != Run.Chosen;
            if (moved || (batteryLife && Run.Ceiling != ceilingBefore))
            {
                string fpsPart = frames
                    ? $"{target} fps target, {(r.Fps is double f ? $"{f:0.0} fps" : "the game is not presenting")}, GPU {(r.Gpu is double g ? $"{g:0} %" : "?")}"
                        + (Run.Rule.Reachable is int gives ? $", more watts don't raise it past {gives} fps" : "")
                    : "";
                DebugLogger.Log(batteryLife
                    ? $"[Power] battery life: {Hours(left)} left, {(r.EnergyWh is double e ? $"{e:0.0} Wh" : "no battery reading")}, rest {Rest.Watts:0.0} W"
                        + $"{(chip < floor ? " (can't last that long)" : "")}{(fpsPart.Length > 0 ? ", " + fpsPart : "")} → ceiling {ceiling} W, limit {next} W"
                    : $"[Power] dynamic: {fpsPart} → {next} W");
            }
            if ((reach != null) != _reachSaid)
            {
                _reachSaid = reach != null;
                DebugLogger.Log(reach is int most
                    ? $"[Power] dynamic: can't reach {target} fps, the game gives {most} fps whatever the limit: holding {next} W"
                    : $"[Power] dynamic: {target} fps is within reach again");
            }
            // A limit that follows the game moves in bursts; one that moves all the time, minute after minute, hunts.
            if (Moves.Sample(r.Seconds, moved) is { } minute)
            {
                if (minute.Moves > 0) DebugLogger.Log($"[Power] {PowerWays.Id(Run.Way)}: {minute.Moves} limit changes in the last minute");
                if (minute.Hunting)
                {
                    Run.Rule.Widen();
                    DebugLogger.Log($"[Power] {PowerWays.Id(Run.Way)}: more than {WriteRate.Many} limit changes a minute for {WriteRate.Minutes} minutes: the limit is hunting, the rule waits longer between moves from here on");
                }
            }
            if (!moved) return;
            Run.Chosen = next;
            // Applied now rather than at PowerService's next tick.
            PowerService.DynamicMoved();
        }

        /// <summary>
        /// The driver holds the cap and the game still presents well above the target for <see cref="OverCapSeconds"/>:
        /// the driver's limit does not act on this game. Said once; the rule lowers by the frames above the target, as it
        /// does without a cap.
        /// </summary>
        private static void NoteOverCap(Reading r, int target)
        {
            if (!FrameLimit.CapHeld || r.Fps is not double fps || fps <= target * 1.05)
            {
                _overCapSince = double.NaN;
                return;
            }
            if (double.IsNaN(_overCapSince)) _overCapSince = r.Seconds;
            if (_overCapSaid || r.Seconds - _overCapSince < OverCapSeconds) return;
            _overCapSaid = true;
            DebugLogger.Log($"[Power] {PowerWays.Id(Run.Way)}: the game presents {fps:0} fps under a frame rate limit of {target}: the driver's limit does not act on it, the limit is lowered by the frames above the target instead");
        }

        // ── For the Command Center bridge ───────────────────────────────

        /// <summary>
        /// The way of the profile in use for the bridge's state, or null while it is Manual (nothing else read then).
        /// Any thread: the bridge builds its state on a pool thread.
        /// </summary>
        internal static JsonObject? State(Game? game, PowerSource source)
        {
            var way = Way(game, source);
            if (way == PowerWay.Manual) return null;
            var shown = _shown;
            bool mine = shown != null && shown.Profile == ProfileKey(game, source) && shown.Way == way;
            var state = mine ? shown!.State : PowerWayState.Off;
            var o = new JsonObject
            {
                ["way"] = PowerWays.Id(way),
                ["state"] = state switch { PowerWayState.Run => "run", PowerWayState.Hold => "hold", _ => "off" },
                ["fps"] = FpsTarget(game, source),
                ["fpsMax"] = DynamicTarget.Highest(FrameLimitNow(game), RefreshHz()),
                ["now"] = state == PowerWayState.Run ? shown!.Fps : null,
                ["left"] = null,
                ["leftMin"] = null,
                ["leftMax"] = null,
                ["short"] = false,
                // Running with the frame trace on, and no frame from the game's processes: the limit only holds.
                ["quiet"] = state == PowerWayState.Run && shown!.Quiet,
                // Dynamic's target can't be reached: the frame rate the game gives at the limit held.
                ["reach"] = state == PowerWayState.Run ? shown!.Reach : null,
            };
            if (way != PowerWay.BatteryLife) return o;
            var now = DateTime.UtcNow;
            var left = SettingsStore.Data.BatteryLifeUntilUtc is DateTime until && until > now ? until - now : TimeSpan.Zero;
            o["left"] = (int)Math.Round(left.TotalMinutes);
            if (EnergyWh() is double energy)
            {
                // While it runs, the samples' figure; otherwise what the reading taken for this very state shows.
                double rest = state == PowerWayState.Run ? RestWatts : RestShown(now);
                var (shortest, longest) = BatteryLifePlan.Range(energy, rest, PowerService.MinWatts, PowerService.MaxWatts);
                o["leftMin"] = (int)Math.Round(shortest.TotalMinutes);
                o["leftMax"] = (int)Math.Round(longest.TotalMinutes);
                o["short"] = BatteryLifePlan.ChipBudget(energy, left, rest) < PowerService.MinWatts;
            }
            return o;
        }

        // ── Readings ────────────────────────────────────────────────────

        private static int _askedFrames;

        /// <summary>
        /// Whether the ways may use frame times (PowerWays.FramesUsable): the frame counter's setup as FpsService last
        /// found it, read without its lock (the overlay's thread holds that while a trace starts, and this is asked on the
        /// UI thread every 2 s), and never on a safe start, where the trace doesn't run. While nobody has asked FpsService
        /// yet: <paramref name="ask"/> asks it here (a press, which may wait a moment); otherwise it is asked once on a
        /// pool thread and the answer counts from the next tick.
        /// </summary>
        private static bool FramesReadable(bool ask)
        {
            if (SafeStart.Active) return false;
            var seen = FpsService.MayTraceSeen;
            if (seen == null)
            {
                if (ask) seen = FpsService.Status == "ok";
                else if (Interlocked.Exchange(ref _askedFrames, 1) == 0) _ = Task.Run(() => FpsService.Status);
            }
            return PowerWays.FramesUsable(seen, SafeStart.Active);
        }

        /// <summary>
        /// Battery life is being switched on, or its time changed while it is not running (UI thread): take what the rest
        /// of the device draws from the last readings the menu or the overlay took (whole-device draw − APU draw, a few
        /// seconds old at most), so the end time, the range offered and the ceiling come from a real figure. Without one,
        /// what the samples last worked out, else the default.
        /// </summary>
        private static double SeedRest(DateTime now)
        {
            // Time moves on even without a reading: a figure from long ago is forgotten first.
            Rest.Add(now, null, null);
            if (CommandCenterBridge.Metrics.LastDraw is { } last && now - last.At <= RestOfDevice.Stale) Rest.Add(last.At, last.Device, last.Apu);
            double rest = Rest.Watts;
            Volatile.Write(ref _restWatts, rest);
            return rest;
        }

        /// <summary>
        /// What the rest of the device draws, for a tile shown while Battery life is not running (any thread): the pair
        /// the menu's own readings just took, so the longest time offered is what the lowest limit gives right now; else
        /// what was last worked out.
        /// </summary>
        private static double RestShown(DateTime now) =>
            CommandCenterBridge.Metrics.LastDraw is { Device: double device, Apu: double apu } last && now - last.At <= FreshDraw
                ? Math.Max(RestOfDevice.MinRestWatts, device - apu)
                : RestWatts;

        /// <summary>What the rest of the device draws, as last worked out (the default until there is a pair of readings). Any thread.</summary>
        private static double RestWatts => Volatile.Read(ref _restWatts);

        /// <summary>The battery's remaining energy (Wh), or null without a reading. A Windows call: never on the Manual path.</summary>
        private static double? EnergyWh()
        {
            try
            {
                return Windows.Devices.Power.Battery.AggregateBattery.GetReport().RemainingCapacityInMilliwattHours is int mwh && mwh > 0
                    ? mwh / 1000.0 : null;
            }
            catch { return null; }
        }

        /// <summary>The battery's energy as read at most <see cref="EnergyMs"/> ago (a sample takes it twice a second). Off the UI thread.</summary>
        private static double? EnergyCached()
        {
            long now = Environment.TickCount64;
            long at = Volatile.Read(ref _energyAt);
            if (at == long.MinValue || now - at >= EnergyMs)
            {
                Volatile.Write(ref _energyAt, now);
                Volatile.Write(ref _energyWh, EnergyWh() ?? double.NaN);
            }
            double energy = Volatile.Read(ref _energyWh);
            return double.IsNaN(energy) ? null : energy;
        }

        /// <summary>The frame rate limit Scarlett keeps for the profile in use (FrameLimit's rule), or null while none was ever chosen in Scarlett.</summary>
        private static int? ScarlettFrameLimit(Game? game) =>
            FrameRateLimits.Target(GamePresetRules.FrameLimit(Preset(game)), SettingsStore.Data.DefaultFrameLimit);

        /// <summary>The frame rate limit in force (0 = none): Scarlett's, else the driver's own as last read by a sample.</summary>
        private static int FrameLimitNow(Game? game) => ScarlettFrameLimit(game) ?? Volatile.Read(ref _driverLimit);

        /// <summary>The driver's own frame rate limit, read at most every <see cref="ContextMs"/>. Off the UI thread (a driver call).</summary>
        private static void DriverLimit()
        {
            long now = Environment.TickCount64;
            long at = Volatile.Read(ref _driverLimitAt);
            if (at != long.MinValue && now - at < ContextMs) return;
            Volatile.Write(ref _driverLimitAt, now);
            try
            {
                // Under Dynamic's own cap, what the driver had before it: the cap is not the player's limit.
                var limit = FrameLimit.Own(AmdGraphics.Read().FrameLimit);
                Volatile.Write(ref _driverLimit, limit.Supported && limit.On ? limit.Fps : 0);
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] dynamic: the driver's frame rate limit not read: {ex.Message}"); }
        }

        /// <summary>Whether the driver holds the cap, looked at again at most every <see cref="ContextMs"/> (FrameLimit.CheckCap). Off the UI thread.</summary>
        private static void CheckCap()
        {
            long now = Environment.TickCount64;
            long at = Volatile.Read(ref _capCheckedAt);
            if (at != long.MinValue && now - at < ContextMs) return;
            Volatile.Write(ref _capCheckedAt, now);
            FrameLimit.CheckCap();
        }

        /// <summary>The screen's refresh rate (0: unknown), read at most every <see cref="ContextMs"/> (one display call). Any thread.</summary>
        private static int RefreshHz()
        {
            long now = Environment.TickCount64;
            long at = Volatile.Read(ref _hzAt);
            if (at != long.MinValue && now - at < ContextMs) return Volatile.Read(ref _hz);
            Volatile.Write(ref _hzAt, now);
            int hz = 0;
            try { hz = CommandCenterBridge.CurrentRefreshHz(); }
            catch { }
            Volatile.Write(ref _hz, hz);
            return hz;
        }

        private static string Hours(TimeSpan t) => t.TotalMinutes < 60 ? $"{Math.Max(0, (int)t.TotalMinutes)} min" : $"{(int)t.TotalHours} h {t.Minutes:00}";
    }
}
