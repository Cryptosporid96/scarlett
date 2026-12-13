using Scarlett.Models;
using Scarlett.Surfaces.Themes;
using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The ways of control beside Manual, per profile (the running game's Game preset while it is on, else the default; on
    /// battery and plugged in): Dynamic holds a frame rate target with the fewest watts (<see cref="DynamicPower"/>), and
    /// Battery life works out a ceiling for the chip from the energy left and the end time asked for
    /// (<see cref="BatteryLifePlan"/>), recalculated on every check from what the rest of the device draws now, with
    /// Dynamic running under it when frame times can be read and the limit simply at the ceiling when they can't.
    ///
    /// <see cref="PowerService"/>'s 2 s tick asks <see cref="Limit"/> for the limit to apply (UI thread). While a way runs,
    /// one sample at a time is taken on a pool thread (frame rate, the shared metrics, the battery's energy) and handled
    /// back on the UI thread, which decides the next limit and asks PowerService to apply it at once when it moved.
    /// A profile on Manual costs one settings read per tick: no timer, no frame trace, no sensor read.
    /// </summary>
    internal static class DynamicPowerControl
    {
        /// <summary>The first sample after the game comes back to the front (or a way starts) is not judged: its frames are from before.</summary>
        private static readonly TimeSpan AfterHold = TimeSpan.FromMilliseconds(1500);
        /// <summary>Samples are about 2 s apart: the tick's interval, less some slack so every timer tick takes one.</summary>
        private static readonly TimeSpan SampleGap = TimeSpan.FromMilliseconds(1800);
        /// <summary>How often the screen's refresh rate and the driver's own frame rate limit are read again while a way runs.</summary>
        private const long ContextMs = 30_000;

        // UI thread only. The way's own state between ticks is WayRun's (testable); here are the readings around it.
        private static readonly WayRun Run = new();
        private static readonly WayGuard Guard = new();
        // The state last written to the log, so each change is one line and a tick that changes nothing writes none.
        private static (string Profile, PowerWay Way, PowerWayState State, WayReason Why)? _noted;
        private static readonly RestOfDevice Rest = new();
        private static Game? _game;
        private static PowerSource _source;
        private static DateTime _lastSample;

        // Any thread.
        private static int _sampling;
        private static volatile Shown? _shown;
        private static double _restWatts = BatteryLifePlan.DefaultRestWatts;
        private static int _hz, _driverLimit;
        private static long _hzAt = long.MinValue, _driverLimitAt = long.MinValue;

        /// <summary>What the bridge's state says about the way at work: for which profile and way, its state, and the frame rate last sampled.</summary>
        private sealed record Shown(string Profile, PowerWay Way, PowerWayState State, int? Fps, bool Quiet);

        /// <summary>What one sample read, off the UI thread.</summary>
        private readonly record struct Reading(DateTime At, bool Frames, double? Fps, double? Gpu, double? Apu, double? Draw, double? EnergyWh);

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
        }

        /// <summary>
        /// The battery should last this long from now, kept inside what can be asked for now (BatteryLifePlan.Range). The
        /// ceiling is worked out afresh at the next sample. UI thread.
        /// </summary>
        internal static void SetBatteryLeft(TimeSpan left)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return;
            if (EnergyWh() is not double energy)
            {
                DebugLogger.Log("[Power] battery life: no battery reading, the time asked for is not set");
                return;
            }
            var (shortest, longest) = BatteryLifePlan.Range(energy, RestWatts, PowerService.MinWatts, PowerService.MaxWatts);
            if (left < shortest) left = shortest;
            if (left > longest) left = longest;
            SettingsStore.Data.BatteryLifeUntilUtc = DateTime.UtcNow + left;
            SettingsStore.Save();
            Run.Ceiling = 0;
            DebugLogger.Log($"[Power] battery life: to last {Hours(left)} ({energy:0.0} Wh)");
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
                Run.RanFor(profile), shell);
            Note(game, source, profile, way, state, why);
            if (state == PowerWayState.Off)
            {
                Halt();
                return null;
            }

            // Another game or power source starts over from the profile's limit; another way keeps the limit; a short
            // hold keeps what the rule learned (WayRun.Step).
            int chosen = Run.Step(profile, way, state, frames, profileWatts, PowerService.MinWatts, PowerService.MaxWatts, DateTime.UtcNow);
            _game = game;
            _source = source;
            // The trace only while a way runs and uses frame times (Battery life without them needs none: its limit is
            // the ceiling).
            FpsService.WantedByPower = Run.TraceWanted;
            if (state == PowerWayState.Hold)
            {
                Show(profile, way, state, null, false);
                return chosen;
            }
            if (_shown is not { } shown || shown.Profile != profile || shown.Way != way || shown.State != state) Show(profile, way, state, null, false);
            var now = DateTime.UtcNow;
            if (now - _lastSample >= SampleGap && Interlocked.CompareExchange(ref _sampling, 1, 0) == 0)
            {
                _lastSample = now;
                StartSample(Run.Generation, game, frames, way == PowerWay.BatteryLife, front);
            }
            return chosen;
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
            if (!Run.Stop() && _shown == null) return;
            FpsService.WantedByPower = Run.TraceWanted;
            _game = null;
            _shown = null;
        }

        /// <summary>The way's state and the reason for it, to the log: one line per change, none per tick.</summary>
        private static void Note(Game? game, PowerSource source, string profile, PowerWay way, PowerWayState state, WayReason why)
        {
            if (_noted is { } n && n.Profile == profile && n.Way == way && n.State == state && n.Why == why) return;
            _noted = (profile, way, state, why);
            DebugLogger.Log($"[Power] {PowerWays.Id(way)} [{game?.Name ?? "no game"}, {(source == PowerSource.Battery ? "battery" : "plugged")}]: {PowerWays.Say(state, why)}");
        }

        private static string ProfileKey(Game? game, PowerSource source) => (game?.Key ?? "") + "|" + (source == PowerSource.Plugged ? "plugged" : "battery");

        private static void Show(string profile, PowerWay way, PowerWayState state, int? fps, bool quiet)
        {
            if (_shown is { } s && s.Profile == profile && s.Way == way && s.State == state && s.Fps == fps && s.Quiet == quiet) return;
            _shown = new Shown(profile, way, state, fps, quiet);
        }

        /// <summary>
        /// One look, on a pool thread: the game's own frame rate (when frame times are wanted; never another program's), the GPU, APU and whole-device
        /// draw from the metrics the overlay and the widget share (at most 0.8 s old), and for Battery life the battery's
        /// energy; every <see cref="ContextMs"/> also the refresh rate and the driver's own frame rate limit. Handled back
        /// on the UI thread (<see cref="OnSample"/>).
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
                    double? energy = battery ? EnergyWh() : null;
                    RefreshHz();
                    if (driverLimit) DriverLimit();
                    var reading = new Reading(DateTime.UtcNow, frames, fps, (double?)m["gpu"], (double?)m["apu"], (double?)m["draw"], energy);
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
            int floor = PowerService.MinWatts, max = PowerService.MaxWatts;
            bool batteryLife = Run.Way == PowerWay.BatteryLife;
            // The whole device's draw exists only on battery, where Battery life runs.
            if (_source == PowerSource.Battery)
            {
                Rest.Add(r.At, r.Draw, r.Apu);
                Volatile.Write(ref _restWatts, Rest.Watts);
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
            int next;
            if (!frames)
            {
                // Battery life with neither frame times nor a ceiling yet (no battery reading): the limit stays where it is.
                next = batteryLife && Run.Ceiling <= 0 ? Run.Chosen : Math.Clamp(ceiling, floor, Math.Max(floor, max));
            }
            else if (PowerService.DynamicLimitStands(Run.Chosen, r.At) && r.At - Run.RunSince >= AfterHold)
                next = Run.Rule.Next(Run.Chosen, target, new DynamicSample(r.Fps, r.Gpu), floor, ceiling);
            else
            {
                // The limit last chosen is not written yet (a Legion's gap between writes), or only just, or the game
                // has only just come back to the front: the frame rate read is not that limit's in play, so the rule
                // waits. One decision per write; the ceiling still counts at once.
                Run.Rule.Skip();
                next = Math.Clamp(Run.Chosen, floor, Math.Max(floor, ceiling));
            }
            // The trace is on and none of the game's known processes presents (a launcher's window in front, a
            // process the watch doesn't have): the rule can only hold. Said once, here and on the tile.
            if (frames && Run.Presented(r.Fps != null))
                DebugLogger.Log(Run.Quiet
                    ? $"[Power] {PowerWays.Id(Run.Way)}: running, but none of the game's known processes presents frames: holding {next} W"
                    : $"[Power] {PowerWays.Id(Run.Way)}: the game presents frames again");
            Show(profile, Run.Way, Run.State, r.Fps is double now ? (int?)(int)Math.Round(now) : null, frames && Run.Quiet);
            bool moved = next != Run.Chosen;
            if (moved || (batteryLife && Run.Ceiling != ceilingBefore))
            {
                string fpsPart = frames
                    ? $"{target} fps target, {(r.Fps is double f ? $"{f:0} fps" : "the game is not presenting")}, GPU {(r.Gpu is double g ? $"{g:0} %" : "?")}"
                        + (Run.Rule.Reachable is int reach ? $", more watts did not raise it: working to {reach} fps" : "")
                    : "";
                DebugLogger.Log(batteryLife
                    ? $"[Power] battery life: {Hours(left)} left, {(r.EnergyWh is double e ? $"{e:0.0} Wh" : "no battery reading")}, rest {Rest.Watts:0.0} W"
                        + $"{(chip < floor ? " (can't last that long)" : "")}{(fpsPart.Length > 0 ? ", " + fpsPart : "")} → ceiling {ceiling} W, limit {next} W"
                    : $"[Power] dynamic: {fpsPart} → {next} W");
            }
            if (!moved) return;
            Run.Chosen = next;
            // Applied now rather than at the next 2 s tick, so a raise isn't late; that tick takes no new sample
            // (SampleGap), as this one is less than a second old.
            PowerService.DynamicMoved();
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
            };
            if (way != PowerWay.BatteryLife) return o;
            var now = DateTime.UtcNow;
            var left = SettingsStore.Data.BatteryLifeUntilUtc is DateTime until && until > now ? until - now : TimeSpan.Zero;
            o["left"] = (int)Math.Round(left.TotalMinutes);
            if (EnergyWh() is double energy)
            {
                double rest = RestWatts;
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
        /// Battery life is being switched on (UI thread): take what the rest of the device draws from the last readings
        /// the menu or the overlay took (whole-device draw − APU draw, a few seconds old at most), so the first end time
        /// and ceiling come from a real figure. Without one, what the samples last worked out, else the default.
        /// </summary>
        private static double SeedRest(DateTime now)
        {
            var last = CommandCenterBridge.Metrics.LastDraw;
            bool fresh = last != null && now - last.At <= RestOfDevice.Window;
            // A missing reading still moves time on, so readings older than the window leave.
            Rest.Add(now, fresh ? last!.Device : null, fresh ? last!.Apu : null);
            double rest = Rest.Watts;
            Volatile.Write(ref _restWatts, rest);
            return rest;
        }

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
                var limit = AmdGraphics.Read().FrameLimit;
                Volatile.Write(ref _driverLimit, limit.Supported && limit.On ? limit.Fps : 0);
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] dynamic: the driver's frame rate limit not read: {ex.Message}"); }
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
