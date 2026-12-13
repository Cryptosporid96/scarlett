using System;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// A power limit against the model's range (PowerService.MinWatts to MaxWatts): how a saved one applies, how it is
    /// stepped, and what is written for it. The floor differs by model (5 W on the Z2 Extreme Allys, 7 W elsewhere), so
    /// a limit saved on one device, or before a Legion Go 2's firmware range was read, can be below the floor of the
    /// device it is loaded on. No Windows calls, so it can be tested; PowerService uses it.
    /// </summary>
    internal static class PowerLimitRules
    {
        /// <summary>
        /// A saved limit as it applies here: one below the model's floor is the floor, which is what gets written for
        /// it, so it is also what is shown and stepped from. 0 (Windows decides) and -1 (the normal limit) stay.
        /// </summary>
        internal static int AsApplied(int watts, int min) => watts > 0 && watts < min ? min : watts;

        /// <summary>
        /// One step from <paramref name="watts"/>: 0 (not set), then the model's range. A limit below the floor steps
        /// from the floor: up to the watt above it, down to 0.
        /// </summary>
        internal static int Step(int watts, int dir, int min, int max)
        {
            if (watts <= 0) return dir > 0 ? min : 0;
            int next = Math.Max(watts, min) + dir;
            return next < min ? 0 : Math.Min(next, max);
        }

        /// <summary>The limit written for one asked for: inside the model's range, as the backends clamp it. 0 and below stay.</summary>
        internal static int Written(int watts, int min, int max) => watts <= 0 ? watts : Math.Clamp(watts, min, Math.Max(min, max));
    }
}
