namespace Scarlett.Services.Power
{
    /// <summary>Why Scarlett's frame rate limit isn't offered here, or <see cref="None"/> when it is.</summary>
    internal enum FrameLimitBlock
    {
        None,
        /// <summary>The graphics driver has no frame rate limit: not AMD Radeon graphics, or AMD Software without one.</summary>
        NoDriverLimit,
        /// <summary>Scarlett doesn't control this device's performance (a living-room PC, a handheld it doesn't know).</summary>
        NoPerformanceControl,
    }

    /// <summary>
    /// Whether the in-game menu offers the frame rate limit, and if not, the line it shows in its place so the setting
    /// isn't simply missing (Muted-Green-2880's report: a PC with no limit anywhere and no word why). The limit is the AMD
    /// driver's own (FrameLimit, AmdGraphics), kept with the power limits where Scarlett controls performance.
    /// </summary>
    internal static class FrameLimitAvailability
    {
        /// <summary>The driver comes first: without its limit, performance control would change nothing.</summary>
        internal static FrameLimitBlock Why(bool driverHasLimit, bool performanceControl) =>
            !driverHasLimit ? FrameLimitBlock.NoDriverLimit
            : !performanceControl ? FrameLimitBlock.NoPerformanceControl
            : FrameLimitBlock.None;

        /// <summary>The resource key of the line said in the limit's place; null when the limit is offered.</summary>
        internal static string? ReasonKey(FrameLimitBlock block) => block switch
        {
            FrameLimitBlock.NoDriverLimit => "FrameLimitNeedsAmdDriver",
            FrameLimitBlock.NoPerformanceControl => "FrameLimitNeedsPerformanceControl",
            _ => null,
        };
    }
}
