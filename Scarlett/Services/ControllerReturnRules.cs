using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Whether a resumed Steam game, frozen while the built-in controller went away and came back, still needs the
    /// controller reconnected for it (QuickResume). Steam Input in the game only picks the controller up from a reconnect
    /// it sees while running, so the question is whether the controller came back after the game was unfrozen. Pure: the
    /// tests check it.
    /// </summary>
    internal static class ControllerReturnRules
    {
        /// <summary>
        /// How far Steam's controller log can trail the controller's real arrival. On a Legion Go 2 (2026-12-13) Scarlett
        /// saw the controller come back at 18:40:24.79 and unfroze the game at 18:40:25.17, and Steam wrote "Local Device
        /// Found" and "PollState Changed from 0 to 1" stamped 18:40:25: after the mark taken before the thaw, although
        /// the controller had returned while the game was still frozen. Steam's "opened" line right after the mark is
        /// therefore not trusted when Scarlett saw the controller arrive at most this long before the thaw.
        /// </summary>
        internal static readonly TimeSpan SteamLogLag = TimeSpan.FromSeconds(3);

        internal enum Return
        {
            /// <summary>The controller came back with the game running in front: nothing to do.</summary>
            InFront,
            /// <summary>Steam opened the controller after the game was unfrozen: nothing to do.</summary>
            SteamFound,
            /// <summary>
            /// Steam's log shows the controller opened after the thaw, but Scarlett saw it arrive shortly before: the line
            /// is that earlier arrival written late, which the frozen game missed. Reconnect.
            /// </summary>
            SteamLate,
            /// <summary>No sign the game saw the controller come back: reconnect.</summary>
            Reconnect,
        }

        /// <param name="returnedInFront">Scarlett saw the built-in controller arrive with the game's window in front, after it was brought there.</param>
        /// <param name="steamOpened">Steam's controller log shows the controller opened since the mark taken right before the thaw.</param>
        /// <param name="arrivalBeforeThaw">
        /// How long before the thaw Scarlett last saw the built-in controller arrive (negative: after it), or null when it
        /// never did.
        /// </param>
        internal static Return Decide(bool returnedInFront, bool steamOpened, TimeSpan? arrivalBeforeThaw)
        {
            if (returnedInFront) return Return.InFront;
            if (!steamOpened) return Return.Reconnect;
            if (arrivalBeforeThaw is { } before && before > TimeSpan.Zero && before <= SteamLogLag) return Return.SteamLate;
            return Return.SteamFound;
        }
    }
}
