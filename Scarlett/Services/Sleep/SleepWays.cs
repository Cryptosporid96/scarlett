namespace Scarlett.Services.Sleep
{
    /// <summary>How Scarlett's Sleep puts this PC to sleep (PowerActions.Sleep).</summary>
    internal enum SleepWay
    {
        /// <summary>
        /// Turn the screen off. With Modern Standby (S0 low power idle: the handhelds, many laptops) that is what the
        /// power button does, and Windows drops into standby by itself.
        /// </summary>
        ScreenOff,

        /// <summary>
        /// Ask Windows to suspend (SetSuspendState): S3 standby, what many desktop PCs have instead of Modern Standby.
        /// There a screen turned off is only a screen turned off: the PC stays awake.
        /// </summary>
        Suspend,
    }

    /// <summary>Which <see cref="SleepWay"/> fits the sleep states Windows reports, kept free of Windows so it can be tested.</summary>
    internal static class SleepWays
    {
        /// <summary>
        /// <paramref name="modernStandby"/> and <paramref name="s3"/> as GetPwrCapabilities reports them (AoAc, SystemS3);
        /// null when it couldn't be read. Modern Standby, or nothing known, keeps the screen-off way Sleep always had; only a
        /// PC that says it has S3 and no Modern Standby suspends.
        /// </summary>
        public static SleepWay For(bool? modernStandby, bool s3) =>
            modernStandby == false && s3 ? SleepWay.Suspend : SleepWay.ScreenOff;
    }
}
