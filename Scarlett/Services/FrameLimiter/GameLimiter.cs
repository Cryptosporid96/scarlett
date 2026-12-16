using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.FrameLimiter
{
    /// <summary>
    /// Scarlett's own frame limiter, for the one game in front: a switch, on by default (LimiterDecision.OnByDefault). While it is off
    /// nothing here runs (no file copied, no thread, no process opened): the handlers below return at once. On, at a
    /// change of game in front, of the limit or of the switch (never on a timer of its own) it gathers the facts,
    /// decides (<see cref="LimiterDecision"/>) and acts off the UI thread, one request at a time, the last one asked
    /// for winning (as FrameLimit.ApplySoon). It keeps one shared block per game process it loaded the library into,
    /// and writes there the player's frame limit for the game (FrameLimit's target, never Dynamic's) and its own process
    /// id. A limit switched off, or the switch turned off, writes 0: the library passes straight through and is never
    /// unloaded. A game hooked by an earlier Scarlett (a frozen Quick Resume game outlives a restart) gets its block
    /// opened again by name and its library woken. <see cref="Front"/> is the state for the game in front; <see
    /// cref="Changed"/> says it changed (FrameLimit then writes the driver's limit again, off while the library limits).
    /// </summary>
    internal static class GameLimiter
    {
        private static readonly object Gate = new();
        private static DispatcherQueue? _ui;
        private static bool _started;
        private static volatile bool _on;
        // Something was done while on that turning off has to undo (blocks to write 0 into).
        private static volatile bool _undo;

        /// <summary>The switch, as other threads read it.</summary>
        public static bool On => _on;

        /// <summary>The state for the game in front changed (raised on the UI thread).</summary>
        public static event Action? Changed;

        private sealed class FrontNow
        {
            public readonly LimiterFront Value;
            public FrontNow(LimiterFront value) => Value = value;
        }

        private static volatile FrontNow _front = new(LimiterFront.Off);

        /// <summary>Scarlett's limiter for the game in front: off, waiting, hooked with its limit, or refused with why. Any thread.</summary>
        public static LimiterFront Front => _front.Value;

        /// <summary>What a decision is asked for, as the UI thread saw it.</summary>
        private sealed record Ask(bool On, Game? Game, int Pid, int Limit, bool Mark);

        private static Ask? _wanted;

        // The game in front and its process, as last seen in front (UI thread). The process stays the game's while
        // Scarlett's menu or another window is over it; it is forgotten when the game changes.
        private static string? _frontKey;
        private static int _frontPid;

        public static void Start(DispatcherQueue dispatcher)
        {
            if (_started) return;
            _started = true;
            _ui = dispatcher;
            _on = SettingsStore.Data.OwnFrameLimiter;
            PowerService.Changed += Request;
            PowerService.ControlChanged += _ => Request();
            ForegroundMonitor.Changed += OnForeground;
            if (_on)
            {
                DebugLogger.Log("[Limiter] Scarlett's frame limiter is on");
                Request();
            }
        }

        /// <summary>The switch in Settings. UI thread.</summary>
        public static void SetOn(bool on)
        {
            if (SettingsStore.Data.OwnFrameLimiter == on && _on == on) return;
            SettingsStore.Data.OwnFrameLimiter = on;
            SettingsStore.Save();
            _on = on;
            DebugLogger.Log($"[Limiter] Scarlett's frame limiter turned {(on ? "on" : "off")}");
            Request();
        }

        private static void OnForeground()
        {
            if (!_on) return;
            int before = _frontPid;
            Track();
            if (_frontPid != before) Request();
        }

        /// <summary>Notes the process of the game in front, when the window in front is one of the game's. UI thread.</summary>
        private static void Track()
        {
            var game = PowerService.ForegroundGame;
            if (game == null)
            {
                _frontKey = null;
                _frontPid = 0;
                return;
            }
            if (game.Key != _frontKey)
            {
                _frontKey = game.Key;
                _frontPid = 0;
            }
            int pid = GameSession.ForegroundProcessId;
            if (pid > 4 && pid != Environment.ProcessId && PowerService.IsProcessOf(game, pid)) _frontPid = pid;
        }

        /// <summary>
        /// Decide again: the game in front, the limit or the switch changed. Any thread (the facts the UI thread keeps
        /// are read there). Off, with nothing to undo, it returns at once.
        /// </summary>
        public static void Request()
        {
            if (!_on && !_undo) return;
            if (_ui is not { } ui) return;
            if (!ui.HasThreadAccess)
            {
                ui.TryEnqueue(Request);
                return;
            }
            Ask ask;
            if (_on)
            {
                Track();
                var game = PowerService.ForegroundGame;
                ask = new Ask(true, game, game != null ? _frontPid : 0, FrameLimit.TargetNow, game != null && SettingsStore.Data.NoSuspend.Contains(game.Key));
            }
            else ask = new Ask(false, null, 0, 0, false);
            Volatile.Write(ref _wanted, ask);
            RunSoon();
        }

        private static void RunSoon() => Task.Run(() =>
        {
            lock (Gate)
            {
                if (Volatile.Read(ref _wanted) is not { } ask) return;
                try { Act(ask); }
                catch (Exception ex) { Say("failed", $"[Limiter] {ex.GetType().Name}: {ex.Message}"); }
            }
        });

        // ── Under Gate, off the UI thread ─────────────────────────

        private sealed class Hooked
        {
            public required LimiterBlock Block;
            public required long Started;
            public LimiterStatus Seen;
        }

        private static readonly Dictionary<int, Hooked> Blocks = new();
        // Loads that failed, by process (and its start, as ids are used again): never tried again for that process.
        private static readonly Dictionary<int, (long Started, LimiterReason Reason)> Failed = new();
        private static readonly HashSet<string> Said = new();

        /// <summary>What the overlay's tick looks at between requests: the game's block, or that it waits for frames.</summary>
        private sealed record Watch(int Pid, Hooked? Entry, bool ForFrames);
        private static volatile Watch? _watch;

        private static void Act(Ask ask)
        {
            Prune();
            if (!ask.On)
            {
                TurnOff();
                Show(LimiterFront.Off);
                return;
            }
            _undo = true;
            if (ask.Game is not { } game || ask.Pid <= 0)
            {
                Decided(ask, new(LimiterAction.Nothing, LimiterReason.NoGame), null);
                _watch = null;
                Show(LimiterFront.Off);
                return;
            }
            int pid = ask.Pid;
            long started = LimiterInjector.StartOf(pid);
            bool ours = started != 0 && Blocks.TryGetValue(pid, out var entry) && entry.Started == started;
            var facts = new LimiterFacts { SwitchOn = true, GameInFront = true, Pid = pid, Limit = ask.Limit, OursAlready = ours };
            if (!ours && ask.Limit > 0) facts = Gather(facts, ask, game, pid, started);
            // Ended, or not even a look allowed: nothing to open.
            if (started == 0) facts = facts with { Opened = false };
            Decide(ask, game, pid, started, facts);
        }

        /// <summary>The facts known before the game's process is opened.</summary>
        private static LimiterFacts Gather(LimiterFacts facts, Ask ask, Game game, int pid, long started)
        {
            bool inBuild = LimiterFiles.InThisBuild;
            bool sac = inBuild && SmartAppControl.On;
            string? folder = GameIdentity.Folder(game);
            string? program = ProgramOf(pid);
            var processes = LaunchMonitor.RunningProcesses().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var antiCheat = AntiCheatCheck.Decide(new AntiCheatFacts
            {
                Source = game.Source, SourceId = game.SourceId, Program = program, Folder = folder,
                Files = AntiCheatCheck.ScanFolder(folder), Processes = processes, PlayerMark = ask.Mark,
            });
            return facts with
            {
                LibraryInBuild = inBuild,
                SmartAppControlOn = sac,
                AntiCheat = antiCheat,
                Api = FpsService.ApiOf(pid),
                FailedBefore = Failed.TryGetValue(pid, out var failed) && failed.Started == started ? failed.Reason : null,
            };
        }

        private static void Decide(Ask ask, Game game, int pid, long started, LimiterFacts facts)
        {
            var choice = LimiterDecision.Decide(facts);
            if (choice.Action == LimiterAction.Open)
            {
                var look = LimiterInjector.Inspect(pid);
                facts = facts with { Opened = look.Opened, Is64Bit = look.Bitness == LimiterInjector.Bits.Unknown ? null : look.Bitness == LimiterInjector.Bits.X64 };
                if (look.Modules is { } modules)
                {
                    facts = facts with
                    {
                        LoadedThere = modules.Any(m => m.Equals(LimiterFiles.FileName, StringComparison.OrdinalIgnoreCase)),
                        OtherLimiter = modules.Any(m => m.Equals("RTSSHooks64.dll", StringComparison.OrdinalIgnoreCase) || m.Equals("SpecialK64.dll", StringComparison.OrdinalIgnoreCase)),
                    };
                    var withModules = AntiCheatCheck.Decide(new AntiCheatFacts
                    {
                        Source = game.Source, SourceId = game.SourceId, Program = ProgramOf(pid), Folder = GameIdentity.Folder(game),
                        Files = AntiCheatCheck.ScanFolder(GameIdentity.Folder(game)), PlayerMark = ask.Mark, Modules = modules,
                    });
                    if (withModules.Refuse) facts = facts with { AntiCheat = withModules };
                }
                if (look.Error != null) Say($"{game.Key}|{pid}|look", $"[Limiter] {game.Name} (process {pid}): {look.Error}");
                choice = LimiterDecision.Decide(facts);
            }
            Decided(ask, choice, facts, game, pid);
            switch (choice.Action)
            {
                case LimiterAction.Write:
                    WriteLimit(game, pid, started, ask.Limit);
                    return;
                case LimiterAction.Load:
                    Load(game, pid, started, ask.Limit);
                    return;
                case LimiterAction.Wait:
                    _watch = new Watch(pid, null, ForFrames: true);
                    Show(LimiterDecision.FromChoice(choice));
                    return;
                default:
                    _watch = null;
                    Show(LimiterDecision.FromChoice(choice));
                    return;
            }
        }

        /// <summary>Writes the limit into the game's block, opening it again (and waking its library) when it is an earlier Scarlett's.</summary>
        private static void WriteLimit(Game game, int pid, long started, int limit)
        {
            if (!Blocks.TryGetValue(pid, out var entry) || entry.Started != started)
            {
                LimiterBlock block;
                try { block = LimiterBlock.OpenOrCreate(pid); }
                catch (Exception ex)
                {
                    Say($"{game.Key}|{pid}|block", $"[Limiter] {game.Name} (process {pid}): its block couldn't be opened ({ex.Message})");
                    Show(new LimiterFront(LimiterShown.Refused, 0, LimiterReason.LibraryFailed));
                    return;
                }
                entry = Blocks[pid] = new Hooked { Block = block, Started = started };
                block.Write(limit);
                bool woken = block.Wake();
                DebugLogger.Log($"[Limiter] {game.Name} (process {pid}): already has the library; block {(block.Existed ? "opened again" : "made")}, limit {Limit(limit)}{(woken ? ", library woken" : "")}");
            }
            else if (entry.Block.LimitFps != Math.Max(0, limit))
            {
                entry.Block.Write(limit);
                DebugLogger.Log($"[Limiter] {game.Name}: limit {Limit(limit)}");
            }
            Report(game, entry, limit);
        }

        private static void Load(Game game, int pid, long started, int limit)
        {
            var (path, error) = LimiterFiles.Prepare();
            LimiterBlock? block = null;
            if (path != null)
            {
                try
                {
                    // The control half is written before the library loads, as the block's contract says.
                    block = LimiterBlock.OpenOrCreate(pid);
                    block.Write(limit);
                    error = LimiterInjector.Load(pid, path);
                }
                catch (Exception ex) { error = $"{ex.GetType().Name}: {ex.Message}"; }
            }
            if (error != null)
            {
                block?.Dispose();
                Failed[pid] = (started, LimiterReason.LoadFailed);
                DebugLogger.Log($"[Limiter] {game.Name} (process {pid}): not loaded: {error}; not tried again for this process");
                _watch = null;
                Show(new LimiterFront(LimiterShown.Refused, 0, LimiterReason.LoadFailed));
                return;
            }
            var entry = Blocks[pid] = new Hooked { Block = block!, Started = started };
            DebugLogger.Log($"[Limiter] {game.Name} (process {pid}): library loaded, limit {Limit(limit)}");
            Report(game, entry, limit);
        }

        /// <summary>The library's own report for the game in front: logged when it changes, and shown.</summary>
        private static void Report(Game game, Hooked entry, int limit)
        {
            LimiterStatus status;
            try { status = entry.Block.Status; }
            catch (ObjectDisposedException) { return; }
            if (status.State != entry.Seen.State || status.Error != entry.Seen.Error || (entry.Seen.FramesSeen == 0 && status.FramesSeen > 0))
                DebugLogger.Log($"[Limiter] {game.Name}: library reports {status}");
            entry.Seen = status;
            _watch = new Watch(entry.Block.Pid, entry, ForFrames: false);
            Show(LimiterDecision.FromReport(status, Math.Max(0, limit)));
        }

        /// <summary>Each decision once per game, process and outcome, not every time it is asked.</summary>
        private static void Decided(Ask ask, LimiterChoice choice, LimiterFacts? facts, Game? game = null, int pid = 0)
        {
            if (choice.Action is LimiterAction.Write) return; // the write itself is logged when it changes something
            string what = choice.Reason == LimiterReason.AntiCheat && facts != null ? $"{choice} {facts.AntiCheat}" : choice.ToString();
            string name = game?.Name ?? ask.Game?.Name ?? "no game";
            Say($"{game?.Key ?? ask.Game?.Key}|{pid}|{what}|{ask.Limit}", $"[Limiter] {name}{(pid > 0 ? $" (process {pid})" : "")}: {what}, limit {Limit(ask.Limit)}");
        }

        private static void Show(LimiterFront front)
        {
            if (_front.Value == front) return;
            _front = new FrontNow(front);
            DebugLogger.Log($"[Limiter] game in front: {front}");
            if (_ui is { } ui) ui.TryEnqueue(() => Changed?.Invoke());
        }

        /// <summary>The switch went off: every block gets limit 0 (the library passes straight through, it isn't unloaded) and is let go.</summary>
        private static void TurnOff()
        {
            foreach (var (pid, entry) in Blocks)
            {
                try { entry.Block.Write(0); }
                catch (Exception ex) { DebugLogger.Log($"[Limiter] process {pid}: limit 0 not written: {ex.Message}"); }
                entry.Block.Dispose();
            }
            if (Blocks.Count > 0) DebugLogger.Log($"[Limiter] off: {Blocks.Count} game(s) pass straight through");
            Blocks.Clear();
            Failed.Clear();
            _watch = null;
            _undo = false;
        }

        /// <summary>Lets go of the blocks of games that ended.</summary>
        private static void Prune()
        {
            foreach (var pid in Blocks.Keys.ToArray())
            {
                if (!LimiterInjector.Ended(pid, Blocks[pid].Started)) continue;
                Blocks[pid].Block.Dispose();
                Blocks.Remove(pid);
            }
            foreach (var pid in Failed.Keys.ToArray())
                if (LimiterInjector.Ended(pid, Failed[pid].Started)) Failed.Remove(pid);
        }

        // ── The overlay's tick ────────────────────────────────────

        private static long _lastLook;

        /// <summary>
        /// From the overlay's existing tick (it already feeds FrameLimitCheck): while the switch is on and the game in
        /// front waits for its first frames or for the library's report, looks at most once a second whether that came,
        /// and only then decides again. Off, it returns at once. Overlay thread.
        /// </summary>
        public static void Look()
        {
            if (!_on || _watch is not { } watch) return;
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref _lastLook) < 1000) return;
            Volatile.Write(ref _lastLook, now);
            try
            {
                if (watch.ForFrames)
                {
                    if (FpsService.ApiOf(watch.Pid) != PresentApi.NoneYet) RunSoon();
                    return;
                }
                if (watch.Entry is not { } entry) return;
                var status = entry.Block.Status;
                // Also the first frame through the hook: only then does the library count as limiting the game.
                if (status.State != entry.Seen.State || status.Error != entry.Seen.Error || (entry.Seen.FramesSeen == 0 && status.FramesSeen > 0)) RunSoon();
            }
            catch (ObjectDisposedException) { }
        }

        // ── Helpers ───────────────────────────────────────────────

        private static string? ProgramOf(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.ProcessName + ".exe";
            }
            catch { return null; }
        }

        private static string Limit(int fps) => fps > 0 ? $"{fps} FPS" : "off (passes through)";

        private static void Say(string key, string line)
        {
            lock (Said)
                if (!Said.Add(key)) return;
            DebugLogger.Log(line);
        }
    }
}
