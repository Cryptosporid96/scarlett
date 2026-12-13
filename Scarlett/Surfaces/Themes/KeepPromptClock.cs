using System;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// The Keep theme prompt's countdown (docs/theme-packages.md, section 5, decision 8): <see cref="Seconds"/> seconds,
    /// then the prompt goes back. Fed with a clock in milliseconds at each look (a few times a second) and whether the
    /// device is asleep. Time asleep doesn't count: while Scarlett's sleep runs the countdown stands, and a jump between
    /// two looks longer than <see cref="SleptAfterMs"/> (Windows slept the device under Scarlett, which then stood still)
    /// counts for nothing, so after a wake the prompt resumes with the time it had left. Free of WinUI and of the clock,
    /// so the tests drive it.
    /// </summary>
    internal sealed class KeepPromptClock
    {
        /// <summary>How long the prompt waits before it goes back: 15 seconds.</summary>
        public const int Seconds = 15;

        /// <summary>A gap between two looks longer than this is a sleep, not time the player had.</summary>
        public const long SleptAfterMs = 5000;

        private long _leftMs = Seconds * 1000L;
        private long _lastLook = -1;

        /// <summary>The whole seconds left, as the prompt shows them ("Going back in 15 s"): rounded up, so 0 only at the end.</summary>
        public int SecondsLeft => (int)Math.Ceiling(_leftMs / 1000.0);

        /// <summary>The countdown reached 0.</summary>
        public bool Expired => _leftMs <= 0;

        /// <summary>The prompt is up from this time.</summary>
        public void Start(long nowMs)
        {
            _leftMs = Seconds * 1000L;
            _lastLook = nowMs;
        }

        /// <summary>
        /// A look at the clock: the time since the last one comes off the countdown unless the device is asleep or the gap
        /// is a sleep. Returns true when the seconds shown changed (or the countdown ran out).
        /// </summary>
        public bool Look(long nowMs, bool asleep)
        {
            int shown = SecondsLeft;
            long since = _lastLook < 0 ? 0 : nowMs - _lastLook;
            _lastLook = nowMs;
            if (!asleep && since > 0 && since <= SleptAfterMs) _leftMs = Math.Max(0, _leftMs - since);
            return SecondsLeft != shown;
        }
    }
}
