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
    /// Dynamic's rule: the fewest watts that hold a frame rate target. Frame rates wobble from one check to the next, so
    /// the rule keeps the last few readings at the limit in force and judges on their average. The typical wobble (how
    /// far apart readings at one limit usually lie) is part of every margin: a change smaller than that is not a change.
    /// It raises when the average is clearly below the target, or at once on a single reading far below it; at the target
    /// with room to spare it lowers by one watt only after a few calm checks, and never soon after a raise, so the limit
    /// does not saw up and down. Each of its own lowerings is on trial for its first few readings: if the average there
    /// falls clearly below, the watt is given back and the wait after that (the hold) doubles, so a game that sits on the
    /// edge is tried less and less often. A run of lowerings is one descent: the hold goes back to normal only once the
    /// descent's last limit has held for the whole hold, and a raise during a descent doubles it. A reading far below
    /// after readings that were fine is a heavier scene, not the lowering's fault: the rule raises as usual and blames
    /// no lowering.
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
        /// <summary>
        /// A single reading under target × (1 − FarBelowShare) raises at once, by BigRaiseStep, so a heavy scene catches up
        /// quickly; an average that far below raises by BigRaiseStep too.
        /// </summary>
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
        /// <summary>
        /// No lowering for this many checks after a raise (30 s at one check every 2 s). The hold doubles, up to
        /// MaxHoldChecks, when a lowering of the rule's own is given back or a raise comes during a descent.
        /// </summary>
        internal const int HoldChecks = 15;
        /// <summary>
        /// A lowering of the rule's own is on trial for the first TrialChecks readings at the lower limit (the first three
        /// windows): what a watt less costs shows at once.
        /// </summary>
        internal const int TrialChecks = 5;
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
        /// The typical wobble is a running mean of the spread (highest minus lowest reading) of every full window of
        /// AverageChecks readings at one limit: the plain mean while fewer than WobbleChecks windows are in, then each
        /// window moves it 1 / WobbleChecks of the way.
        /// </summary>
        internal const int WobbleChecks = 20;
        /// <summary>
        /// "Clearly below" (the target, to raise; the reachable rate, to drop it) also needs the average to be more than
        /// WobbleShare × the typical wobble below. While a lowering is on trial, TrialWobbleShare × the typical wobble.
        /// A verdict on a raise uses the typical wobble itself.
        /// </summary>
        internal const double WobbleShare = 1.25, TrialWobbleShare = 0.75;
        /// <summary>The reachable rate moves this fraction (1 / PlateauChecks) of the way to the average at each check.</summary>
        internal const int PlateauChecks = 10;

        private const int Never = int.MaxValue;

        private int _calm;
        private int _sinceRaise = Never;
        // Checks since the last lowering of the descent in progress; Never when no descent is in progress.
        private int _sinceLower = Never;
        private int _hold = HoldChecks;

        // The last AverageChecks readings at _readingsAt (the limit they were read at), oldest first, and how many readings
        // have been taken at that limit in all.
        private readonly List<double> _readings = new();
        private int? _readingsAt;
        private int _readingsHere;
        // The typical wobble, in frames per second, and how many windows are in it (counted up to WobbleChecks).
        private double _wobble;
        private int _windows;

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
        // The rule's own lowering to this limit, while the limit has not been left. On trial for the first TrialChecks
        // readings here; with a reachable rate set, the reachable rate does not follow the average down here and an
        // average clearly below it gives the watt back whenever it comes.
        private int? _loweredTo;
        // Checks since the last verdict of no gain, and the wait before the next probe. This wait is kept apart from
        // _hold: _hold delays lowering after a raise and doubles when the rule's own lowering is undone; _probeChecks
        // delays raising past the reachable rate and doubles when a probe is taken back. A probe is not counted as a raise
        // that undoes a lowering, and going back after a probe (or after any raise that did not help) is not counted as a
        // lowering. A raise that is taken back for no gain leaves the hold as it was before the raise, so probing does not
        // keep the rule from lowering.
        private int _sinceNoGain = Never;
        private int _probeChecks = HoldChecks;

        /// <summary>The reachable rate, rounded, for the log; null when none.</summary>
        internal int? Reachable => _reachable is double reachable ? (int)Math.Round(reachable) : null;

        /// <summary>The hold in force, in checks: how long no lowering may follow a raise. For tests.</summary>
        internal int Hold => _hold;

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
                _readingsHere = 0;
                if (_loweredTo != limit) _loweredTo = null;
            }
            if (sample.Fps is not double fps || targetFps <= 0)
            {
                _calm = 0;
                return limit;
            }

            _readings.Add(fps);
            _readingsHere++;
            if (_readings.Count > AverageChecks) _readings.RemoveAt(0);
            bool full = _readings.Count == AverageChecks;
            int next = Decide(limit, targetFps, fps, sample.GpuPercent, floor, ceiling, full);
            if (full)
            {
                if (_windows < WobbleChecks) _windows++;
                _wobble += (Spread() - _wobble) / _windows;
            }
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
                double wobble = _windows > 0 ? _wobble : Spread();
                // A rate before the raise of fewer readings is less sure, so the margin grows with √(AverageChecks / count).
                double noise = Math.Max(Margin(_before), wobble) * Math.Sqrt((double)AverageChecks / _beforeCount);
                if (after >= _before + noise || !(after < targetFps - BelowMargin(targetFps)))
                {
                    // Gained, or reached the target: carry on.
                    _climb.Add((limit, after, AverageChecks));
                    if (_probing) EndReachable();
                }
                else if (after <= _before - noise && !_probing)
                {
                    // Clearly worse: the scene got heavier while the raise was judged. Keep the raise, no reachable rate,
                    // and carry on from the rate now. (A probe that reads clearly worse goes back as one that did not
                    // help; if the scene did get heavier, the average at the reachable rate's limit says so next.)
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

            bool scene = SceneChange(targetFps, fps);
            bool trial = _loweredTo == limit && _readingsHere <= TrialChecks;
            if (_reachable is double working && fps < Math.Min(targetFps, working) * (1 - FarBelowShare))
            {
                // Far below the rate worked to. On the first reading after the rule's own lowering (or after readings
                // already below), that lowering is to blame; otherwise a heavier scene: the reachable rate ends and the
                // rule raises below as usual, blaming no lowering.
                if (trial && !scene) return GiveBack(limit, ceiling);
                EndReachable();
            }
            if (_reachable is double reached && full)
            {
                double average = Mean();
                double margin = Math.Max(BelowMargin(reached), (trial ? TrialWobbleShare : WobbleShare) * _wobble);
                if (!(average < targetFps - BelowMargin(targetFps)))
                {
                    EndReachable();
                }
                else if (average <= reached - margin)
                {
                    // The rule's own lowering cost frames: give the watt back.
                    if (_loweredTo == limit) return GiveBack(limit, ceiling);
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
                // Without a reachable rate: the average clearly below the target raises (a single reading far below it, at
                // once). Before the window is full only a reading far below can raise.
                target = targetFps;
                bool far = fps < target * (1 - FarBelowShare);
                double rate = full ? Mean() : fps;
                // The rule's own lowering on trial, and what is read here is clearly below the target (a reading far below
                // with no fine reading before it counts too): the watt was needed, give it back.
                if (trial && !scene && (far || (full && rate < target - Math.Max(BelowMargin(target), TrialWobbleShare * _wobble))))
                    return GiveBack(limit, ceiling);
                if (far || (full && rate < target - Math.Max(BelowMargin(target), WobbleShare * _wobble)))
                {
                    _calm = 0;
                    int raised = Math.Min(limit + (far || rate < target * (1 - FarBelowShare) ? BigRaiseStep : RaiseStep), ceiling);
                    if (raised > limit)
                    {
                        // A raise during a descent undoes a step of it: the hold doubles. Not for a heavier scene.
                        if (_sinceLower != Never && !scene) _hold = Math.Min(_hold * 2, MaxHoldChecks);
                        _sinceLower = Never;
                        StartVerdict(limit, raised, probing: false);
                    }
                    return raised;
                }
            }
            // At the target the rule works to: the climb is over.
            _climb.Clear();

            if (_reachable is not null && full && _sinceNoGain >= _probeChecks && limit < ceiling && !trial)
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
            if (_reachable is null) _sinceLower = 0;   // starts a descent, or carries one on
            _loweredTo = lowered;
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
            _readingsHere = 0;
            _wobble = 0;
            _windows = 0;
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
            if (_sinceLower != Never && ++_sinceLower > _hold)
            {
                // The descent's last limit has held for the whole hold with no raise: the descent is over and the game
                // did not need those watts, so the wait goes back to normal.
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
            // A probe starts from the reachable rate, not from the few readings here.
            double rate = probing && _reachable is double reachable ? reachable : Mean();
            int count = probing ? AverageChecks : _readings.Count;
            if (_climb.Count == 0 || _climb[^1].Limit != from)
            {
                _climb.Clear();
                _climb.Add((from, rate, count));
            }
            _sinceRaiseBefore = _sinceRaise;
            _sinceRaise = 0;
            _judging = true;
            _raisedTo = to;
            _before = rate;
            _beforeCount = count;
            _probing = probing;
            _probeFromLowered = probing && _loweredTo == from;
            _loweredTo = null;
        }

        /// <summary>
        /// The rule's own lowering cost frames: the watt goes back, the descent (if any) is over and the hold doubles.
        /// </summary>
        private int GiveBack(int limit, int ceiling)
        {
            _loweredTo = null;
            _sinceLower = Never;
            _hold = Math.Min(_hold * 2, MaxHoldChecks);
            _sinceRaise = 0;
            _calm = 0;
            return Math.Min(limit + LowerStep, ceiling);
        }

        /// <summary>
        /// A heavier scene rather than the limit: <paramref name="fps"/> is far below the rate worked to (the target, or the
        /// reachable rate if lower) while the readings before it at this limit were not clearly below. With no reading
        /// before it here, it cannot be told from what the limit itself gives, so it is not one.
        /// </summary>
        private bool SceneChange(int targetFps, double fps)
        {
            double target = _reachable is double reachable ? Math.Min(targetFps, reachable) : targetFps;
            if (!(fps < target * (1 - FarBelowShare)) || _readings.Count < 2) return false;
            double before = (Mean() * _readings.Count - fps) / (_readings.Count - 1);
            return !(before < target - BelowMargin(target));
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
