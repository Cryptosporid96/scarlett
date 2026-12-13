using System;
using System.Collections.Generic;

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
    /// Every raise is judged at the next check with a frame rate: if the frame rate did not clearly go up, more watts do
    /// not help (the game is held back by its CPU or its own limit). The rule then goes back to the lowest limit of the
    /// climb that gave the same frame rate and takes that rate as the reachable rate: until it is cleared, the rule works
    /// to the lower of the target and the reachable rate, so it lowers to the fewest watts that hold what the game can
    /// do and raises again only when the game falls clearly below that. The reachable rate follows the game up when a
    /// lighter scene runs clearly faster, and is cleared when the game reaches the real target. Now and then the rule
    /// probes with one raise past the reachable rate to see whether watts help again; each probe that does not help
    /// doubles the wait before the next one.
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
        /// <summary>The longest the hold after a raise and the wait between probes past the reachable rate can grow to (5 min).</summary>
        internal const int MaxHoldChecks = 150;
        /// <summary>
        /// A raise gained when the frame rate after it is at least the rate before it plus max(GainFps, GainShare × that
        /// rate). Two frame rates within that margin count as the same rate.
        /// </summary>
        internal const double GainShare = 0.03, GainFps = 2;

        private const int Never = int.MaxValue;

        private int _calm;
        private int _sinceRaise = Never;
        private int _sinceLower = Never;
        private int _hold = HoldChecks;

        // The raise waiting for its verdict: the limit it raised to, the frame rate it is judged against, whether it was a
        // probe, and the checks since the raise before it (so a raise taken back for no gain does not start the hold).
        private bool _judging;
        private int _raisedTo;
        private double _raisedFps;
        private bool _probing;
        private int _sinceRaiseBefore = Never;

        // The climb: each limit visited since the climb began, with the frame rate seen there.
        private readonly List<(int Limit, double Fps)> _climb = new();

        // The frame rate the game reached when watts stopped helping; null when none.
        private double? _reachable;
        // Checks since the last verdict of no gain, and the wait before the next probe. This wait is kept apart from
        // _hold: _hold delays lowering after a raise and doubles when the rule's own lowering is undone by a raise;
        // _probeChecks delays raising past the reachable rate and doubles when a probe is taken back. A probe is not
        // counted as a raise that undoes a lowering, and going back after a probe (or after any raise that did not help)
        // is not counted as a lowering. A raise that is taken back for no gain, probe or not, leaves the hold as it was
        // before the raise, so probing does not keep the rule from lowering.
        private int _sinceNoGain = Never;
        private int _probeChecks = HoldChecks;

        /// <summary>The reachable rate, rounded, for the log; null when none.</summary>
        internal int? Reachable => _reachable is double reachable ? (int)Math.Round(reachable) : null;

        /// <summary>
        /// The next limit for <paramref name="current"/> (the limit in force). Always inside floor..ceiling (ceiling below
        /// floor: floor). current outside that comes to it at once, and a raise waiting for its verdict is dropped. No
        /// frame data: hold, the calm count starts over and a waiting verdict keeps waiting.
        /// </summary>
        internal int Next(int current, int targetFps, DynamicSample sample, int floor, int ceiling)
        {
            if (ceiling < floor) ceiling = floor;
            Tick();

            int limit = Math.Clamp(current, floor, ceiling);
            if (limit != current)
            {
                _calm = 0;
                EndClimb();
                return limit;
            }
            // Someone else moved the limit since the raise: the raise cannot be judged.
            if (_judging && current != _raisedTo) EndClimb();
            if (sample.Fps is not double fps || targetFps <= 0)
            {
                _calm = 0;
                return limit;
            }

            if (_judging)
            {
                _judging = false;
                _climb.Add((limit, fps));
                if (fps < _raisedFps + Margin(_raisedFps))
                {
                    // More watts did not raise the frame rate: back to the lowest limit of the climb that gave the same
                    // rate, and work to that rate from now on.
                    int back = limit;
                    foreach (var (visited, rate) in _climb)
                        if (rate >= fps - Margin(fps) && visited < back) back = visited;
                    _climb.Clear();
                    _reachable = fps;
                    _sinceRaise = _sinceRaiseBefore == Never ? Never : _sinceRaiseBefore + _sinceRaise;
                    if (_probing) _probeChecks = Math.Min(_probeChecks * 2, MaxHoldChecks);
                    _sinceNoGain = 0;
                    _calm = 0;
                    return Math.Clamp(back, floor, ceiling);
                }
                if (_probing)
                {
                    // Watts help again: climb as normal.
                    _reachable = null;
                    _sinceNoGain = Never;
                    _probeChecks = HoldChecks;
                }
            }

            if (_reachable is double reached)
            {
                if (!(fps < targetFps - BelowMargin(targetFps)))
                {
                    _reachable = null;
                    _sinceNoGain = Never;
                    _probeChecks = HoldChecks;
                }
                else if (fps >= reached + Margin(reached))
                {
                    // A lighter scene runs clearly faster than the old plateau: keep the watts that give it.
                    _reachable = fps;
                }
            }

            double target = _reachable is double reachable ? Math.Min(targetFps, reachable) : targetFps;
            if (fps < target - BelowMargin(target))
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
                    StartVerdict(limit, raised, fps, fps, probing: false);
                }
                return raised;
            }
            // At the target the rule works to: the climb is over.
            _climb.Clear();

            if (_reachable is double plateau && _sinceNoGain >= _probeChecks && limit < ceiling)
            {
                // A probe: one raise past the reachable rate (a reachable rate left standing means the game is still clearly
                // below the real target). It is judged against the reachable rate as well as the rate now, so a limit that
                // sits a frame or two under the plateau does not count the step back up to it as a gain. The wait starts
                // over here too, in case the probe's verdict is dropped.
                _calm = 0;
                _sinceNoGain = 0;
                int probe = Math.Min(limit + RaiseStep, ceiling);
                StartVerdict(limit, probe, fps, Math.Max(fps, plateau), probing: true);
                return probe;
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

        /// <summary>
        /// A check passed with no decision (the caller had not yet written the last limit): time moves on, the calm count
        /// starts over, a waiting verdict keeps waiting and nothing else changes.
        /// </summary>
        internal void Skip()
        {
            Tick();
            _calm = 0;
        }

        internal void Reset()
        {
            _calm = 0;
            _sinceRaise = Never;
            _sinceLower = Never;
            _hold = HoldChecks;
            EndClimb();
            _sinceRaiseBefore = Never;
            _reachable = null;
            _sinceNoGain = Never;
            _probeChecks = HoldChecks;
        }

        /// <summary>One check's worth of time for every count kept in checks.</summary>
        private void Tick()
        {
            if (_sinceRaise != Never) _sinceRaise++;
            if (_sinceLower != Never && ++_sinceLower > BounceChecks)
            {
                // The last lowering held: the game did not need that watt, so the wait goes back to normal.
                _sinceLower = Never;
                _hold = HoldChecks;
            }
            if (_sinceNoGain != Never) _sinceNoGain++;
        }

        /// <summary>A raise from <paramref name="from"/> to <paramref name="to"/>: starts the hold and waits for its verdict.</summary>
        private void StartVerdict(int from, int to, double fps, double judgeFrom, bool probing)
        {
            if (_climb.Count == 0 || _climb[^1].Limit != from)
            {
                _climb.Clear();
                _climb.Add((from, fps));
            }
            _sinceRaiseBefore = _sinceRaise;
            _sinceRaise = 0;
            _judging = true;
            _raisedTo = to;
            _raisedFps = judgeFrom;
            _probing = probing;
        }

        private void EndClimb()
        {
            _judging = false;
            _climb.Clear();
        }

        private static double Margin(double fps) => Math.Max(GainFps, GainShare * fps);

        private static double BelowMargin(double target) => Math.Max(BelowFps, BelowShare * target);
    }
}
