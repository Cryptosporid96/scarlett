namespace Scarlett.Services
{
    /// <summary>
    /// When Scarlett's window gets its frame pace back after a game preset changed the refresh rate.
    ///
    /// Seen on the Legion Go 2 (2026-12-16): a game's preset put the screen at 30 Hz while the game covered Scarlett, and
    /// after the normal 144 Hz came back Scarlett's own window kept presenting at exactly 30 frames a second, until it
    /// restarted. Taking the window out of full screen and back didn't help; minimising and restoring it did. A refresh
    /// rate changed while Scarlett itself was in front never stuck. So a switch into a game's preset that changed the
    /// refresh rate leaves a reset owed (<see cref="OwedAfterSwitch"/>), and the window is minimised and restored once,
    /// without animation, when Scarlett is next in front with the normal settings back (<see cref="ResetNow"/>).
    /// Free of WinUI so it can be tested on its own.
    /// </summary>
    internal static class RefreshPaceRules
    {
        /// <summary>
        /// Whether a reset is owed after a switch: one already owed stays owed until it is done; a new one only when the
        /// switch went into a game's preset (<paramref name="toGamePreset"/>: the game is about to cover Scarlett) and
        /// actually changed the refresh rate (<paramref name="refreshChanged"/>: written, and different from before).
        /// Putting the normal settings back never makes one owed: Scarlett is in front or coming there.
        /// </summary>
        internal static bool OwedAfterSwitch(bool owed, bool toGamePreset, bool refreshChanged) =>
            owed || (toGamePreset && refreshChanged);

        /// <summary>
        /// Whether to minimise and restore Scarlett's window now: a reset is owed, Scarlett's main window is the one in
        /// front (not a game, not the menu or the sidebar over one), no preset switch is waiting or being written, no
        /// game's preset is in force (the game's refresh rate is still on, so Scarlett would only be reset again at the
        /// next change), the sleep flow is idle and Scarlett isn't closing. Desktop mode keeps the window hidden, so it
        /// waits too.
        /// </summary>
        internal static bool ResetNow(bool owed, bool scarlettInFront, bool switchBusy, bool presetInForce, bool sleepIdle,
            bool desktopMode, bool closing) =>
            owed && scarlettInFront && !switchBusy && !presetInForce && sleepIdle && !desktopMode && !closing;
    }
}
