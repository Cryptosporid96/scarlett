using System;
using System.Collections.Generic;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The Armoury Crate app opened while Scarlett controls the device. Scarlett's handoff leaves Armoury Crate's services
    /// disabled (<see cref="ServiceScripts.Stop"/>), and the app then keeps asking for administrator approval to start them,
    /// which can't work while they are disabled, and asks again each time it is reopened. So when its window comes to the
    /// front, Scarlett offers to hand the device to Armoury Crate (the normal handoff, which turns its services back on)
    /// or to keep it. Kept free of Windows calls so it can be tested.
    /// </summary>
    internal static class ArmouryCrateApp
    {
        /// <summary>
        /// The app's programs, without ".exe": Armoury Crate SE on the ROG Ally family (also ended by the handoff,
        /// <see cref="ArmouryCrateScripts.Processes"/>), and the full Armoury Crate of ROG laptops, should an Ally have it.
        /// </summary>
        internal static readonly IReadOnlySet<string> Programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ArmouryCrateSE", "ArmouryCrate",
        };

        /// <summary>After "Keep Scarlett", how long a new Armoury Crate window (the app reopening itself) is let be.</summary>
        internal const long KeepQuietMs = 60_000;

        internal static bool IsApp(string? program) => program != null && Programs.Contains(program);

        /// <summary>
        /// Whether to offer the handover for the window in front: Scarlett controls a device Armoury Crate is the maker's
        /// software for, no switch is running, the window is Armoury Crate's, and it is a process not offered for yet.
        /// <paramref name="sinceKeptMs"/> is the time since the player last chose to keep Scarlett.
        /// </summary>
        internal static bool Offer(bool scarlettControl, bool armouryCrateDevice, bool switching, string? program, int processId,
            int offeredTo, long sinceKeptMs) =>
            scarlettControl && armouryCrateDevice && !switching && IsApp(program)
            && processId > 4 && processId != offeredTo && sinceKeptMs >= KeepQuietMs;
    }
}
