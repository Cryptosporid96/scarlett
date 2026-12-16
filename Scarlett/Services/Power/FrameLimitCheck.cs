using System;
using System.Collections.Generic;
using System.Diagnostics;
using Scarlett.Services.FrameLimiter;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Feeds <see cref="FrameLimitWatch"/> from what Scarlett already reads: the frame counter (FpsService, running only
    /// while the overlay shows frames) and the limit as last seen in the driver (<see cref="AmdGraphics.FrameLimitSeen"/>,
    /// so it says nothing until the limit has been read or written once this run), or, while Scarlett's own limiter has
    /// the game in front hooked, the limit the library paces to (the driver's is off then): the check is always against
    /// the limit in force (LimitWriters.InForce). It starts no trace and no timer: the
    /// overlay's tick calls <see cref="Look"/>, which does nothing past two checks unless the frame counter runs and a
    /// limit is on, and then looks at most once a second. Only the running game's own frames count, and only while it is
    /// in front. Overlay thread only; <see cref="NotLimiting"/> is read from any thread.
    /// </summary>
    internal static class FrameLimitCheck
    {
        private static readonly FrameLimitWatch Watch = new();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static double _lastLook = double.NegativeInfinity;
        // The process in front, what it is (its game's key, or null) and its file name, read again only when it changes.
        private static int _pid;
        private static string? _pidGame, _pidName;
        private static readonly HashSet<string> Logged = new();
        private static volatile bool _notLimiting;
        private static bool _failed;

        /// <summary>The running game presents over the frame rate limit: the limit in force (the driver's, or Scarlett's limiter's) doesn't act on it.</summary>
        public static bool NotLimiting => _notLimiting;

        /// <param name="counting">The frame counter is wanted (the overlay shows frames).</param>
        public static void Look(bool counting)
        {
            try
            {
                var limiter = GameLimiter.Front;
                bool ours = GameLimiter.On && limiter.Limiting;
                int limit = LimitWriters.InForce(AmdGraphics.FrameLimitSeen, GameLimiter.On, limiter);
                if (!counting || limit <= 0) { Reset(); return; }
                double now = Clock.Elapsed.TotalSeconds;
                if (now - _lastLook < 1) return;
                _lastLook = now;
                if (PowerService.ForegroundGame is not { } game) { Reset(); return; }
                int front = GameSession.ForegroundProcessId;
                // Scarlett in front is the in-game menu over the game (it takes the focus over a running game): what was
                // seen holds while the player reads the tile. Of this game only: one that closed behind the menu takes
                // its state with it (the watch starts over on another key, with no reading too).
                if (front == Environment.ProcessId)
                {
                    Watch.Look(now, limit, null, game.Key);
                    _notLimiting = Watch.NotLimiting;
                    return;
                }
                if (front != _pid)
                {
                    _pid = front;
                    _pidGame = PowerService.GameForForegroundProcess(front)?.Key;
                    _pidName = NameOf(front);
                }
                if (_pidGame != game.Key) { Reset(); return; }
                // Current() falls back to the busiest presenter: only the front process's own frames are the game's.
                var f = FpsService.Current();
                int? fps = f is { } r && string.Equals(r.App, _pidName, StringComparison.OrdinalIgnoreCase) ? r.Fps : null;
                bool started = Watch.Look(now, limit, fps, game.Key);
                _notLimiting = Watch.NotLimiting;
                if (started && Logged.Add(game.Key + "|" + limit + (ours ? "|own" : "")))
                    DebugLogger.Log($"[FrameLimit] {game.Name} presents {fps} fps under a limit of {limit}: {(ours ? "Scarlett's frame limiter" : "the driver's limit")} does not act on it");
            }
            catch (Exception ex)
            {
                // Said once: this runs every second while a limit is on and frames are counted.
                if (!_failed) DebugLogger.Log("[FrameLimit] check failed: " + ex.Message);
                _failed = true;
                Reset();
            }
        }

        private static void Reset()
        {
            Watch.Reset();
            _notLimiting = false;
            _pid = 0;
            _pidGame = _pidName = null;
        }

        // As FpsService names presenters ("game.exe").
        private static string? NameOf(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.ProcessName + ".exe";
            }
            catch { return null; }
        }
    }
}
