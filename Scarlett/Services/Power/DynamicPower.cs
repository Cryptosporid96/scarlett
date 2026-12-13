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
    /// Frame rates wobble from one check to the next, so the rule keeps the last few readings at the limit in force and
    /// judges on their average. The wobble it has seen (how far apart readings at one limit lie) is part of every margin:
    /// a change smaller than the wobble is not a change.
    /// Every raise is judged once a few readings at the new limit are in. Clearly better than before: it helped, and the
    /// rule carries on. Clearly worse: the scene got heavier while the raise was judged, so the raise tells nothing; the
    /// rule keeps it and carries on from the new rate. Neither: more watts do not help (the game is held back by its CPU
    /// or its own limit). The rule then goes back to the lowest limit of the climb that gave the same rate and takes the
    /// average rate as the reachable rate. While a reachable rate is set the rule works to it: it lowers to the fewest
    /// watts that hold it (a lowering that costs frames is taken back, and the next one waits twice as long), it follows
    /// the game's average slowly, and it drops it as soon as the average falls clearly below (a heavier scene: raising
    /// resumes at once) or reaches the target. Now and then it probes with one raise past the reachable rate to see
    /// whether watts help again; each probe that does not help doubles the wait before the next one.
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
        /// A raise gained when the average rate after it is at least the rate before it plus max(GainFps, GainShare × that
        /// rate, the wobble). Two rates within that margin count as the same rate.
        /// </summary>
        internal const double GainShare = 0.03, GainFps = 2;
        /// <summary>
        /// Readings averaged at one limit: three checks (6 s) are enough to see through a wobble of a few frames and few
        /// enough that a climb takes three checks a step.
        /// </summary>
        internal const int AverageChecks = 3;
        /// <summary>
        /// The wobble seen is the largest spread (highest minus lowest reading) of the last AverageChecks readings at one
        /// limit, shrinking by this factor at each later window unless a window shows as much again.
        /// </summary>
        internal const double WobbleKeep = 0.97;
        /// <summary>The reachable rate moves this fraction (1 / PlateauChecks) of the way to the average at each check.</summary>
        internal const int PlateauChecks = 10;

        private const int Never = int.MaxValue;

        private int _calm;
        private int _sinceRaise = Never;
        private int _sinceLower = Never;
        private int _hold = HoldChecks;

        // The last AverageChecks readings at _readingsAt (the limit they were read at), oldest first.
        private readonly List<double> _readings = new();
        private int? _readingsAt;
        // The wobble seen, in frames per second.
        private double _wobble;

        // The raise waiting for its verdict: the limit it raised to, the rate it is judged against and how many readings
        // that rate is the average of, whether it was a probe (and from a lowering still on trial), and the checks since
        // the raise before it (so a raise taken back for no gain does not start the hold).
        private bool _judging;
        private int _raisedTo;
        private double _before;
        private int _beforeCount;
        private bool _probing;
        private bool _probeFromLowered;
        private int _sinceRaiseBefore = Never;

        // The climb: each limit visited since the climb began, with its average rate and how many readings that is of.
        private readonly List<(int Limit, double Fps, int Count)> _climb = new();

        // The average rate the game reached when watts stopped helping; null when none.
        private double? _reachable;
        // The rule's own lowering to this limit, while a reachable rate is set and the limit has not been left: if the
        // average here falls clearly below the reachable rate, it was the lowering, and it is taken back.
        private int? _loweredTo;
        // Checks since the last verdict of no gain, and the wait before the next probe. This wait is kept apart from
        // _hold: _hold delays lowering after a raise and doubles when the rule's own lowering is undone; _probeChecks
        // delays raising past the reachable rate and doubles when a probe is taken back. A probe is not counted as a raise
        // that undoes a lowering, and going back after a probe (or after any raise that did not help) is not counted as a
        // lowering. A raise that is taken back for no gain leaves the hold as it was before the raise, so probing does not
        // keep the rule from lowering. Without a reachable rate, a lowering is undone by the immediate raise below the
        // target (BounceChecks); with one, by the average falling clearly below it; either way the hold doubles.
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
                _readings.Clear();
                _readingsAt = null;
                _loweredTo = null;
                return limit;
            }
            // Someone else moved the limit since the raise: the raise cannot be judged.
            if (_judging && current != _raisedTo) EndClimb();
            if (_readingsAt != limit)
            {
                _readings.Clear();
                _readingsAt = limit;
                if (_loweredTo != limit) _loweredTo = null;
            }
            if (sample.Fps is not double fps || targetFps <= 0)
            {
                _calm = 0;
                return limit;
            }

            _readings.Add(fps);
            if (_readings.Count > AverageChecks) _readings.RemoveAt(0);
            bool full = _readings.Count == AverageChecks;
            int next = Decide(limit, targetFps, fps, sample.GpuPercent, floor, ceiling, full);
            // A window that led to a raise may hold the very drop that caused it, so only the others measure the wobble.
            if (full && next <= limit) _wobble = Math.Max(Spread(), _wobble * WobbleKeep);
            return next;
        }

        private int Decide(int limit, int targetFps, double fps, double? gpuPercent, int floor, int ceiling, bool full)
        {
            if (_judging)
            {
                // The verdict waits for a full window at the raised limit.
                if (!full)
                {
                    _calm = 0;
                    return limit;
                }
                _judging = false;
                double after = Mean();
                double wobble = Math.Max(_wobble, Spread());
                // A rate before the raise of fewer readings is less sure, so the margin grows with √(AverageChecks / count).
                double noise = Math.Max(Margin(_before), wobble) * Math.Sqrt((double)AverageChecks / _beforeCount);
                if (after >= _before + noise || !(after < targetFps - BelowMargin(targetFps)))
                {
                    // Gained, or reached the target: carry on.
                    _climb.Add((limit, after, AverageChecks));
                    if (_probing) EndReachable();
                }
                else if (after <= _before - noise)
                {
                    // Clearly worse: the scene got heavier while the raise was judged. Keep the raise, no reachable rate,
                    // and carry on from the rate now.
                    _climb.Clear();
                    _climb.Add((limit, after, AverageChecks));
                    if (_reachable is not null) EndReachable();
                }
                else
                {
                    // More watts did not raise the frame rate: back to the lowest limit of the climb that gave the same
                    // rate, and work to that rate from now on.
                    int back = limit;
                    foreach (var (visited, rate, count) in _climb)
                        if (rate >= after - Math.Max(Margin(after), wobble) * Math.Sqrt((double)AverageChecks / count) && visited < back)
                            back = visited;
                    int start = _climb[0].Limit;
                    _climb.Clear();
                    if (!_probing) _reachable = (_before * _beforeCount + after * AverageChecks) / (_beforeCount + AverageChecks);
                    _sinceRaise = _sinceRaiseBefore == Never ? Never : _sinceRaiseBefore + _sinceRaise;
                    if (_probing) _probeChecks = Math.Min(_probeChecks * 2, MaxHoldChecks);
                    _sinceNoGain = 0;
                    _calm = 0;
                    back = Math.Clamp(back, floor, ceiling);
                    // A probe from a lowering still on trial goes back to that trial.
                    if (_probing && _probeFromLowered && back == start) _loweredTo = back;
                    return back;
                }
            }

            if (_reachable is double reached && full)
            {
                double average = Mean();
                double margin = Math.Max(BelowMargin(reached), Math.Max(_wobble, Spread()));
                if (!(average < targetFps - BelowMargin(targetFps)))
                {
                    EndReachable();
                }
                else if (average <= reached - margin)
                {
                    if (_loweredTo == limit)
                    {
                        // The rule's own lowering cost frames: take it back and wait twice as long before the next one.
                        _loweredTo = null;
                        _hold = Math.Min(_hold * 2, MaxHoldChecks);
                        _sinceRaise = 0;
                        _calm = 0;
                        return Math.Min(limit + LowerStep, ceiling);
                    }
                    // A heavier scene: the old reachable rate no longer says anything, raising resumes at once.
                    EndReachable();
                }
                else if (_loweredTo != limit)
                {
                    _reachable = reached + (average - reached) / PlateauChecks;
                }
            }

            double target;
            if (_reachable is double reachable)
            {
                target = Math.Min(targetFps, reachable);
            }
            else
            {
                // Without a reachable rate, a reading clearly below the target raises at once.
                target = targetFps;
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
                        StartVerdict(limit, raised, probing: false);
                    }
                    return raised;
                }
            }
            // At the target the rule works to: the climb is over.
            _climb.Clear();

            if (_reachable is not null && full && _sinceNoGain >= _probeChecks && limit < ceiling)
            {
                // A probe: one raise past the reachable rate (a reachable rate left standing means the game is still clearly
                // below the real target), judged against the reachable rate. The wait starts over here too, in case the
                // probe's verdict is dropped.
                _calm = 0;
                _sinceNoGain = 0;
                int probe = Math.Min(limit + RaiseStep, ceiling);
                StartVerdict(limit, probe, probing: true);
                return probe;
            }

            bool room = fps > target * (1 + AboveShare) || gpuPercent is not double gpu || gpu < GpuBusyPercent;
            if (!room)
            {
                _calm = 0;
                return limit;
            }
            if (_calm < CalmChecks) _calm++;
            if (_calm < CalmChecks || _sinceRaise <= _hold || limit <= floor) return limit;
            _calm = 0;
            int lowered = Math.Max(limit - LowerStep, floor);
            if (_reachable is null) _sinceLower = 0;
            else _loweredTo = lowered;
            return lowered;
        }

        /// <summary>
        /// A check passed with no decision (the caller had not yet written the last limit): time moves on, the calm count
        /// starts over, a waiting verdict keeps waiting and nothing else changes (no reading is taken).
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
            _readings.Clear();
            _readingsAt = null;
            _wobble = 0;
            EndClimb();
            _sinceRaiseBefore = Never;
            _reachable = null;
            _loweredTo = null;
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

        /// <summary>
        /// A raise from <paramref name="from"/> to <paramref name="to"/>: starts the hold and waits for its verdict. A probe
        /// is judged against the reachable rate (an average of many readings), any other raise against the readings here.
        /// </summary>
        private void StartVerdict(int from, int to, bool probing)
        {
            double rate = Mean();
            if (_climb.Count == 0 || _climb[^1].Limit != from)
            {
                _climb.Clear();
                _climb.Add((from, rate, _readings.Count));
            }
            _sinceRaiseBefore = _sinceRaise;
            _sinceRaise = 0;
            _judging = true;
            _raisedTo = to;
            _before = probing && _reachable is double reachable ? reachable : rate;
            _beforeCount = probing ? AverageChecks : _readings.Count;
            _probing = probing;
            _probeFromLowered = probing && _loweredTo == from;
            _loweredTo = null;
        }

        /// <summary>The reachable rate ends (a heavier scene, the target reached, or a probe that helped).</summary>
        private void EndReachable()
        {
            _reachable = null;
            _sinceNoGain = Never;
            _probeChecks = HoldChecks;
            _loweredTo = null;
            _hold = HoldChecks;
        }

        private void EndClimb()
        {
            _judging = false;
            _climb.Clear();
        }

        private double Mean()
        {
            double sum = 0;
            foreach (double reading in _readings) sum += reading;
            return sum / _readings.Count;
        }

        private double Spread()
        {
            double low = _readings[0], high = _readings[0];
            foreach (double reading in _readings)
            {
                if (reading < low) low = reading;
                if (reading > high) high = reading;
            }
            return high - low;
        }

        private static double Margin(double fps) => Math.Max(GainFps, GainShare * fps);

        private static double BelowMargin(double target) => Math.Max(BelowFps, BelowShare * target);
    }
}
