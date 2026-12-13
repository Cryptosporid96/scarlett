using System;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// One look, every 2 s: the game's frame rate (null: nothing is presenting, e.g. a loading screen) and how busy the
    /// GPU is (0–100, null: no reading).
    /// </summary>
    internal readonly record struct DynamicSample(double? Fps, double? GpuPercent);

    /// <summary>
    /// Dynamic's rule: the fewest watts that hold a frame rate target. Below the target it raises at once; at the target
    /// with room to spare it lowers by one watt only after a few calm checks, and never soon after a raise, so the limit
    /// does not saw up and down. When the rule's own lowering is followed at once by a raise (the watt it took was
    /// needed), the wait after that raise doubles, so a game that sits on the edge is tried less and less often.
    /// Takes samples, returns the next limit. No Windows calls and no clock: time is counted in checks.
    /// </summary>
    internal sealed class DynamicPower
    {
        /// <summary>"Clearly below" = fps &lt; target − max(BelowFps, BelowShare × target): frame counts wobble by a frame or two.</summary>
        internal const double BelowShare = 0.03, BelowFps = 2;
        /// <summary>fps &lt; target × (1 − FarBelowShare) raises by BigRaiseStep, so a heavy scene catches up quickly.</summary>
        internal const double FarBelowShare = 0.15;
        internal const int RaiseStep = 2, BigRaiseStep = 4, LowerStep = 1;
        /// <summary>
        /// fps &gt; target × (1 + AboveShare) counts as room to lower whatever the GPU says: a game with no frame limit keeps
        /// the GPU at 100 % while far over the target.
        /// </summary>
        internal const double AboveShare = 0.05;
        /// <summary>"The GPU is not busy" = a reading below this. No reading counts as not busy.</summary>
        internal const double GpuBusyPercent = 90;
        /// <summary>Checks in a row at the target with room, before lowering by LowerStep.</summary>
        internal const int CalmChecks = 3;
        /// <summary>No lowering for this many checks after a raise (30 s at one check every 2 s).</summary>
        internal const int HoldChecks = 15;
        /// <summary>A raise this many checks or fewer after the rule's own lowering doubles the hold, up to MaxHoldChecks.</summary>
        internal const int BounceChecks = 5;
        internal const int MaxHoldChecks = 150;

        private const int Never = int.MaxValue;

        private int _calm;
        private int _sinceRaise = Never;
        private int _sinceLower = Never;
        private int _hold = HoldChecks;

        /// <summary>
        /// The next limit for <paramref name="current"/> (the limit in force). Always inside floor..ceiling (ceiling below
        /// floor: floor). current outside that comes to it at once. No frame data: hold, and the calm count starts over.
        /// </summary>
        internal int Next(int current, int targetFps, DynamicSample sample, int floor, int ceiling)
        {
            if (ceiling < floor) ceiling = floor;
            if (_sinceRaise != Never) _sinceRaise++;
            if (_sinceLower != Never && ++_sinceLower > BounceChecks)
            {
                // The last lowering held: the game did not need that watt, so the wait goes back to normal.
                _sinceLower = Never;
                _hold = HoldChecks;
            }

            int limit = Math.Clamp(current, floor, ceiling);
            if (limit != current)
            {
                _calm = 0;
                return limit;
            }
            if (sample.Fps is not double fps || targetFps <= 0)
            {
                _calm = 0;
                return limit;
            }

            double target = targetFps;
            if (fps < target - Math.Max(BelowFps, BelowShare * target))
            {
                _calm = 0;
                int raised = Math.Min(limit + (fps < target * (1 - FarBelowShare) ? BigRaiseStep : RaiseStep), ceiling);
                if (raised > limit)
                {
                    if (_sinceLower != Never)
                    {
                        _hold = Math.Min(_hold * 2, MaxHoldChecks);
                        _sinceLower = Never;
                    }
                    _sinceRaise = 0;
                }
                return raised;
            }

            bool room = fps > target * (1 + AboveShare) || sample.GpuPercent is not double gpu || gpu < GpuBusyPercent;
            if (!room)
            {
                _calm = 0;
                return limit;
            }
            if (_calm < CalmChecks) _calm++;
            if (_calm < CalmChecks || _sinceRaise <= _hold || limit <= floor) return limit;
            _calm = 0;
            _sinceLower = 0;
            return Math.Max(limit - LowerStep, floor);
        }

        internal void Reset()
        {
            _calm = 0;
            _sinceRaise = Never;
            _sinceLower = Never;
            _hold = HoldChecks;
        }
    }
}
