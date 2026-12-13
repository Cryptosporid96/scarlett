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

    /// <summary>
    /// What one tick does with the limit it wants. <see cref="Write"/>: the backend is called (or, for a limit of 0,
    /// power is given back). <see cref="Changed"/>: it differs from what is applied (the watts, the power source, the
    /// level, or whether a way of control chose it); false is the periodic re-write of the same limit.
    /// <see cref="Move"/>: a way of control moved its own limit, nothing else changed. <see cref="Entering"/>: the first
    /// write of a way, or its first on another power source, which goes the backend's full way once.
    /// </summary>
    internal readonly record struct ApplyStep(bool Write, bool Changed, bool Move, bool Entering);

    /// <summary>PowerService.Tick's decision about writing the limit, free of Windows calls so it can be tested.</summary>
    internal static class PowerApply
    {
        /// <summary>
        /// <paramref name="dynamic"/>: a way of control (Dynamic, Battery life) chose <paramref name="target"/>. Leaving a
        /// way (applied by one, now not) is a change even at the same watts, so the profile's limit goes the full way
        /// (the plan, the fan mode). A move inside a way waits while the backend's gap since the way's last write has
        /// not passed (<paramref name="dynamicGap"/>: a Legion's helper), and a later tick writes the latest limit;
        /// entering a way never waits. The same limit is written again every <paramref name="enforce"/>.
        /// </summary>
        internal static ApplyStep Decide(int target, bool sameSource, bool sameLevel, bool dynamic, int applied, bool appliedDynamic,
            TimeSpan sinceApply, TimeSpan sinceDynamicWrite, TimeSpan enforce, TimeSpan dynamicGap)
        {
            bool changed = target != applied || !sameSource || !sameLevel || dynamic != appliedDynamic;
            bool move = changed && dynamic && appliedDynamic && sameSource;
            if (move && sinceDynamicWrite < dynamicGap) return default;
            if (!changed && (target <= 0 || sinceApply < enforce)) return default;
            return new ApplyStep(true, changed, move, dynamic && (!appliedDynamic || !sameSource));
        }
    }
}
