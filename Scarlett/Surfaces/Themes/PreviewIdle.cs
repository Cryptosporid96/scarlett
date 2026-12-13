namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// The theme preview's timeout (docs/theme-packages.md, section 4): two minutes without a press leaves the preview, as
    /// Leave does. Fed with a clock in milliseconds at each look (a few times a second), whether there was input since the
    /// last look (any press, touch, key or mouse) and whether the device is asleep. A sleep counts as a press, and so does
    /// the wake after it: while Scarlett's sleep runs, and at a jump between two looks longer than
    /// <see cref="SleptAfterMs"/> (Windows slept the device under Scarlett), the two minutes start again, so a player who
    /// wakes the device finds the preview still up. Free of WinUI and of the clock, so the tests drive it.
    /// </summary>
    internal sealed class PreviewIdle
    {
        /// <summary>How long without a press before the preview is left: two minutes.</summary>
        public const long LeaveAfterMs = 120_000;

        /// <summary>A gap between two looks longer than this is a sleep.</summary>
        public const long SleptAfterMs = 5000;

        private long _since = -1, _lastLook = -1;

        /// <summary>The preview began at this time: the two minutes start.</summary>
        public void Start(long nowMs)
        {
            _since = nowMs;
            _lastLook = nowMs;
        }

        /// <summary>A look at the clock. Returns true when two minutes have gone by without a press: leave the preview.</summary>
        public bool Look(long nowMs, bool pressed, bool asleep)
        {
            if (_since < 0) Start(nowMs);
            bool slept = _lastLook >= 0 && nowMs - _lastLook > SleptAfterMs;
            _lastLook = nowMs;
            if (pressed || asleep || slept) _since = nowMs;
            return nowMs - _since >= LeaveAfterMs;
        }
    }
}
