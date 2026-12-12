namespace Scarlett.Surfaces.Recovery
{
    /// <summary>
    /// The controller route to the recovery panel (docs/theme-packages.md, section 6, decision 5): View and ≡ held
    /// together for <see cref="HoldMs"/> anywhere in the launcher. Fed once per controller poll with whether both are
    /// down and whether the panel may open now (the launcher is in front, nothing runs over a game); it says yes once,
    /// at the poll the hold reaches three seconds. Letting either button go starts it over, and a hold that has opened
    /// the panel opens it again only after both are let go. Time the hold can't count (over a game, while something
    /// else has the controller) starts it over too, so three seconds always means three seconds in the launcher. The
    /// presses themselves still do what they do (View opens the menu over Home, ≡ the Options panel): the panel closes
    /// what they opened. Free of WinUI and of the clock, so the tests drive it.
    /// </summary>
    internal sealed class RecoveryHold
    {
        /// <summary>How long both buttons are held: three seconds.</summary>
        public const long HoldMs = 3000;

        private long _since = -1;
        private bool _fired;

        /// <summary>The time the current hold began, or -1 when none is counting.</summary>
        public long Since => _since;

        /// <summary>Forgets the hold: the reader stopped, so time not read can't count.</summary>
        public void Reset()
        {
            _since = -1;
            _fired = false;
        }

        /// <param name="bothDown">View and ≡ are both down at this poll.</param>
        /// <param name="allowed">The panel may open now.</param>
        /// <param name="nowMs">A clock in milliseconds (Environment.TickCount64 in the app).</param>
        /// <returns>True at the one poll the hold reaches <see cref="HoldMs"/>.</returns>
        public bool Update(bool bothDown, bool allowed, long nowMs)
        {
            if (!bothDown)
            {
                _since = -1;
                _fired = false;
                return false;
            }
            if (_fired) return false;
            if (!allowed)
            {
                _since = -1;
                return false;
            }
            if (_since < 0)
            {
                _since = nowMs;
                return false;
            }
            if (nowMs - _since < HoldMs) return false;
            _fired = true;
            _since = -1;
            return true;
        }
    }
}
