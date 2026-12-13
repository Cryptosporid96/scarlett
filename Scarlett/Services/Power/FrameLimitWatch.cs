namespace Scarlett.Services.Power
{
    /// <summary>
    /// Whether the frame rate limit acts on the game in front. AMD's limit only acts on games in exclusive full screen:
    /// in a borderless or windowed game the driver reads back "on, 30 FPS" while the game presents 39. The watch says
    /// "not limiting" once the game has presented more than <see cref="Margin"/> over the limit for
    /// <see cref="StartAfter"/> seconds without a break, and stops saying it once the rate has been at or under that for
    /// <see cref="EndAfter"/> seconds, when the limit changes or goes off, or when the caller resets it (another game, the
    /// game not in front, the frame counter off). A look with no reading neither starts nor ends it: a game frozen under
    /// the in-game menu keeps what was seen. Readings more than <see cref="MaxGap"/> seconds apart are a break: the run
    /// being counted starts over. Free of Windows calls and of the clock, so it can be tested; FrameLimitCheck feeds it.
    /// </summary>
    internal sealed class FrameLimitWatch
    {
        /// <summary>Over the limit by more than this share counts as over (30 FPS: 32 and up).</summary>
        internal const double Margin = 0.05;
        /// <summary>Seconds over the limit before it says so, and seconds at or under it before it stops.</summary>
        internal const double StartAfter = 10, EndAfter = 3;
        /// <summary>Readings further apart than this (seconds) don't make one run: the feeder looks every second.</summary>
        internal const double MaxGap = 3;

        private int _limit;
        private string? _game;
        private double? _overSince, _underSince, _lastReading;

        /// <summary>The game presents over the limit in force: the driver's limit doesn't act on it.</summary>
        internal bool NotLimiting { get; private set; }

        /// <summary>
        /// One look: <paramref name="seconds"/> on any steady clock, the limit in force (0: none) and the game's frame
        /// rate (null: no reading). True when this look started "not limiting" (for the caller's log line).
        /// <paramref name="game"/> is whose frames these are: what was seen of one game says nothing about another,
        /// so another key starts over, also on a look with no reading.
        /// </summary>
        internal bool Look(double seconds, int limit, int? fps, string? game = null)
        {
            if (limit <= 0) { Reset(); return false; }
            if (limit != _limit || game != _game) { Reset(); _limit = limit; _game = game; }
            if (fps is not int rate) return false;
            if (_lastReading is double last && seconds - last > MaxGap) _overSince = _underSince = null;
            _lastReading = seconds;
            bool over = rate > limit * (1 + Margin);
            if (!NotLimiting)
            {
                if (!over) { _overSince = null; return false; }
                _overSince ??= seconds;
                if (seconds - _overSince < StartAfter) return false;
                NotLimiting = true;
                _underSince = null;
                return true;
            }
            if (over) { _underSince = null; return false; }
            _underSince ??= seconds;
            if (seconds - _underSince >= EndAfter)
            {
                NotLimiting = false;
                _overSince = _underSince = null;
            }
            return false;
        }

        /// <summary>Forget everything: another game, the game not in front, the frame counter off.</summary>
        internal void Reset()
        {
            NotLimiting = false;
            _limit = 0;
            _game = null;
            _overSince = _underSince = _lastReading = null;
        }
    }
}
