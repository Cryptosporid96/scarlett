using System;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// What a way of control at work (Dynamic, Battery life) keeps between ticks: for which profile and way it runs, its
    /// state, the limit it last chose, Battery life's ceiling, Dynamic's rule, and whether it wants the frame trace.
    /// DynamicPowerControl feeds it on PowerService's tick and passes <see cref="TraceWanted"/> on to the frame trace.
    /// No Windows calls and no clock of its own (the caller gives the time), so it can be tested.
    /// </summary>
    internal sealed class WayRun
    {
        /// <summary>The limit a way starts from when its profile has none of its own (0, Windows decides).</summary>
        internal const int StartWatts = 15;

        /// <summary>
        /// A hold shorter than this (the full menu, Game Bar, a few seconds of Scarlett in front) keeps what the rule
        /// learned: the frame rate it found to be the most the game gives, and its waits. After a longer one the game may
        /// be somewhere else entirely, and the rule starts over.
        /// </summary>
        internal static readonly TimeSpan ShortHold = TimeSpan.FromMinutes(1);

        internal DynamicPower Rule { get; } = new();

        internal bool Active { get; private set; }
        /// <summary>The profile it runs for (the caller's key for the game and the power source); null while not active.</summary>
        internal string? Profile { get; private set; }
        internal PowerWay Way { get; private set; }
        internal PowerWayState State { get; private set; }
        /// <summary>The limit last chosen (0: none yet).</summary>
        internal int Chosen { get; set; }
        /// <summary>Battery life's ceiling in use (0: none yet; BatteryLifePlan.Settle starts afresh from it).</summary>
        internal int Ceiling { get; set; }
        /// <summary>Counts every change of profile, way or state: a sample started before one is dropped.</summary>
        internal int Generation { get; private set; }
        /// <summary>Whether the frame trace is wanted now (PowerWays.TraceWanted); false as soon as the way stops or holds.</summary>
        internal bool TraceWanted { get; private set; }
        /// <summary>When the way last began to run (after starting, or after a hold): the first sample after it is not judged.</summary>
        internal DateTime RunSince { get; private set; }

        private DateTime _heldAt;
        private int _heldLimit;

        /// <summary>
        /// One tick with a way that is not Off (<paramref name="state"/> Hold or Run): the limit to apply. Another profile
        /// starts over from <paramref name="profileWatts"/> (the limit the profile would have; 0 or less:
        /// <see cref="StartWatts"/>), inside <paramref name="floor"/>..<paramref name="max"/>. Another way keeps the
        /// limit and works the ceiling out afresh. The rule starts over at each of those, and after a hold of
        /// <see cref="ShortHold"/> or more; a shorter hold at the same limit keeps what it learned.
        /// </summary>
        internal int Step(string profile, PowerWay way, PowerWayState state, bool frames, int profileWatts, int floor, int max, DateTime now)
        {
            if (!Active || profile != Profile)
            {
                Forget();
                Active = true;
                Profile = profile;
            }
            if (way != Way || state != State)
            {
                bool sameWay = way == Way;
                if (!sameWay) Ceiling = 0;
                if (sameWay && State == PowerWayState.Run && state == PowerWayState.Hold)
                {
                    // Behind the shell or on the way to sleep: what the rule learned waits for the game to come back.
                    _heldAt = now;
                    _heldLimit = Chosen;
                }
                else if (!(sameWay && State == PowerWayState.Hold && state == PowerWayState.Run && KeepsWhatWasLearned(now - _heldAt, Chosen == _heldLimit)))
                    Rule.Reset();
                if (state == PowerWayState.Run) RunSince = now;
                Generation++;
                Way = way;
                State = state;
            }
            if (Chosen == 0)
            {
                int ceiling = way == PowerWay.BatteryLife && Ceiling > 0 ? Ceiling : max;
                Chosen = Math.Clamp(profileWatts > 0 ? profileWatts : StartWatts, floor, Math.Max(floor, ceiling));
            }
            TraceWanted = PowerWays.TraceWanted(state, frames);
            return Chosen;
        }

        /// <summary>
        /// The way is off (Manual, no game, frozen, no control, the override): everything is forgotten and the frame trace
        /// is no longer wanted. False when there was nothing to stop.
        /// </summary>
        internal bool Stop()
        {
            if (!Active && !TraceWanted) return false;
            Forget();
            return true;
        }

        /// <summary>Whether a hold that lasted <paramref name="held"/> keeps what the rule learned: a short one, with the limit as it was left.</summary>
        internal static bool KeepsWhatWasLearned(TimeSpan held, bool sameLimit) => sameLimit && held >= TimeSpan.Zero && held < ShortHold;

        private void Forget()
        {
            Active = false;
            Profile = null;
            Way = PowerWay.Manual;
            State = PowerWayState.Off;
            Chosen = 0;
            Ceiling = 0;
            Generation++;
            TraceWanted = false;
            _heldAt = default;
            _heldLimit = 0;
            Rule.Reset();
        }
    }
}
