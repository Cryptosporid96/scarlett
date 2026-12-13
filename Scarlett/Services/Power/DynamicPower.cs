using System;
using System.Collections.Generic;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// One look: the game's frame rate (null: nothing is presenting, e.g. a loading screen) and how busy the GPU is
    /// (0–100, null: no reading).
    /// </summary>
    internal readonly record struct DynamicSample(double? Fps, double? GpuPercent);

    /// <summary>
    /// Dynamic's rule: the fewest watts that hold a frame rate target. Time is in seconds and comes from the caller, which
    /// calls once a settled reading is in (a second of frames at the limit in force, after the limit's settle time).
    /// <para>
    /// The band: no move while the rate is within target ± band. The band is 3 % of the rate (at least 1 fps), widened to
    /// twice the typical spread of readings at one limit when the game wobbles more than that, to at most twice the base.
    /// </para>
    /// <para>
    /// Raising: under the band for a second (two independent seconds of frames), or at once 10 % under. The step is the
    /// shortfall over the slope (fps per watt) seen near this limit, or a prior of 0.7 × fps ÷ watts before any, capped by
    /// how much the slope is worth (2 W on the prior, 4 W on one slope, 8 W on more). Every raise is judged at its first
    /// settled reading: no gain of a band means watts do not help here, so it is undone at once and the limit it started
    /// from is marked. A mark stops raises past it until a shortfall is deeper than any seen there or lasts more than
    /// twice as long; while the target cannot be reached, a probe of 2 W past it is tried after 30 s, doubling to 5 min.
    /// </para>
    /// <para>
    /// Lowering: over the band, half the surplus over the steepest slope seen lately (single watts within 10 % of the
    /// target). In the band, one replaceable judgement (Room) says whether to try lower: with the GPU under 90 %, the rate
    /// it could give sets the step; with the GPU busy or unknown, a 1 W trial after 5 quiet seconds. Every lowering is
    /// judged at its first settled reading and given back at once if the rate left the band; trying that limit again then
    /// waits 10 s, doubling to 5 min. No raise is trusted for long: trials go back down past it, and arriving back at the
    /// limit a raise started from with the rate in the band marks that limit, as a raise with no gain would.
    /// </para>
    /// <para>
    /// Can't reach: while a mark stands where the game gives less than the target, the rule works to what the game gives
    /// there, goes down by trials to the fewest watts that still give it, and reports it in Reachable.
    /// </para>
    /// No Windows calls and no clock.
    /// </summary>
    internal sealed class DynamicPower
    {
        /// <summary>The band's base: 3 % of the rate, never under 1 fps. Frame counts over a second wobble by about that.</summary>
        internal const double BaseBandShare = 0.03, MinBandFps = 1;
        /// <summary>
        /// The band is at least SpreadBand × the typical relative spread of one reading (two sigmas: one reading in twenty
        /// outside it by noise alone), but no more than MaxBandFactor × its base share and never over MaxBandShare.
        /// </summary>
        internal const double SpreadBand = 2, MaxBandFactor = 2, MaxBandShare = 0.12;
        /// <summary>The spread is a running mean over about this many pairs of readings 1–3 s apart at one limit.</summary>
        internal const int SpreadPairs = 16;
        /// <summary>A reading this share under the working rate raises at once, over the target lowers at once: far off is not noise.</summary>
        internal const double DeepShare = 0.10;
        /// <summary>Within this share over the target, lowerings go one watt at a time: the last watts are the risky ones.</summary>
        internal const double LastShare = 0.10;
        /// <summary>No step bigger than this, up or down: a slope learned elsewhere on the curve can be badly wrong.</summary>
        internal const int MaxStep = 8;
        /// <summary>Before any slope is seen: fps per watt ≈ PriorShare × fps ÷ watts, a little flatter than proportional.</summary>
        internal const double PriorShare = 0.7;
        /// <summary>Slopes are forgotten after this long (the scene moves), and only the last MaxSlopes are kept.</summary>
        internal const double SlopeSeconds = 60;
        internal const int MaxSlopes = 8;
        /// <summary>A slope counts as near a limit when its pair of limits comes within SlopeNear watts of it.</summary>
        internal const int SlopeNear = 2;
        /// <summary>A slope is never taken as flatter than this, so a step is never huge.</summary>
        internal const double MinSlope = 0.1;
        /// <summary>A slope near the limit under FlatShare × the prior says watts gave next to nothing: no step past ProbeStep on its word.</summary>
        internal const double FlatShare = 0.25;
        /// <summary>A probe past a mark, and a raise out of a dip at a mark, is this many watts.</summary>
        internal const int ProbeStep = 2;
        /// <summary>The first probe past a mark waits this long; each probe that gives nothing doubles it, to MaxWaitSeconds.</summary>
        internal const double ProbeSeconds = 30;
        /// <summary>Trying a lowering again after it was given back waits this long, doubling each time, to MaxWaitSeconds.</summary>
        internal const double LowerWaitSeconds = 10, MaxWaitSeconds = 300;
        /// <summary>No lowering within this long of a raise; a trial with no other sign of room only after this long in the band.</summary>
        internal const double QuietSeconds = 5;
        /// <summary>A GPU reading under this has room: the rate it could give is about fps × 100 ÷ GPU.</summary>
        internal const double GpuBusyPercent = 90;
        /// <summary>What the game gives at a mark follows the readings with this time constant.</summary>
        internal const double RateSeconds = 10;
        /// <summary>A mark's dip is taken as at least this long when judging "more than twice as long".</summary>
        internal const double MinDipSeconds = 2;
        /// <summary>Widen() doubles the band and the waits' starting values; it counts at most this many times.</summary>
        internal const int MaxWiden = 2;
        /// <summary>
        /// A lowering is kept only if the rate is at least the working rate − KeepShare × band: the limit kept is then not
        /// on the band's edge, where noise alone would soon raise it again.
        /// </summary>
        internal const double KeepShare = 0.75;
        /// <summary>Under or over the band must last this long (two independent seconds of frames) before a move.</summary>
        internal const double RunSeconds = 1;

        private enum Kind { Raise, Probe, Lower, Trial, Undo }

        /// <summary>A move waiting for its first settled reading.</summary>
        private sealed class Move
        {
            internal Kind Kind;
            internal int From, To;
            internal double Before;
            /// <summary>A raise past a mark, out of a dip deeper or longer than any seen there.</summary>
            internal bool Lifted;
            /// <summary>The lift came from the dip's length: the game may give less now.</summary>
            internal bool Long;
            /// <summary>The rate a raise worked to.</summary>
            internal double Aim;
            /// <summary>A lowering of more than one watt on the GPU's word.</summary>
            internal bool GpuStep;
            /// <summary>The rate a lowering was judged on: seen, or what the GPU said could be given.</summary>
            internal double Est;

            internal Move(Kind kind, int from, int to, double before, bool lifted = false, double aim = 0)
            {
                Kind = kind; From = from; To = to; Before = before; Lifted = lifted; Aim = aim; Est = before;
            }
        }

        /// <summary>A lower limit the rule went to: when trying it again may happen, and what it cost then.</summary>
        private sealed class Wait
        {
            internal double Until, Length, Rate, Fell;
            /// <summary>The last lowering to it was given back.</summary>
            internal bool Failed;
        }

        /// <summary>A limit past which watts did not help: what the game gives there, its worst dip, and the probe wait.</summary>
        private sealed class Mark
        {
            internal int Limit;
            internal double Rate, Depth, Dip, ProbeWait, ProbeAt, AboveSince = double.NaN, Since;
        }

        /// <summary>Where the current shortfall's raises started, to mark it if trials come back to it in the band.</summary>
        private sealed class Origin
        {
            internal int Limit;
            internal double Depth, Length = double.NaN;
        }

        private readonly record struct Slope(int Lo, int Hi, double Value, double At);

        private int? _last;
        private int _target;
        private Move? _pending;
        private double _belowSince, _aboveSince, _inBandSince, _raisedAt, _shortSince, _shortMin;
        private readonly List<Slope> _slopes = new();
        private readonly Dictionary<int, Wait> _waits = new();
        private Mark? _mark;
        private Origin? _origin;
        private double _anchorFps, _anchorAt;
        private int _anchorLimit;
        private double _spreadSq;
        private int _spreadN;
        private double _readAt, _lastFps;
        private int _widen;
        private bool _atCeiling, _chain, _gpuDoubt, _liftedLong;
        private double _est;

        internal DynamicPower() => Reset();

        /// <summary>Forget everything, Widen() included.</summary>
        internal void Reset()
        {
            _last = null; _target = 0; _pending = null;
            _belowSince = double.NaN; _aboveSince = double.NaN;
            _inBandSince = double.NaN; _raisedAt = double.NegativeInfinity;
            _shortSince = double.NaN; _shortMin = 0;
            _slopes.Clear(); _waits.Clear();
            _mark = null; _origin = null;
            _anchorFps = double.NaN; _anchorAt = 0; _anchorLimit = 0;
            _spreadSq = 0; _spreadN = 0;
            _readAt = double.NaN; _lastFps = double.NaN;
            _widen = 0;
            _atCeiling = false; _chain = false; _gpuDoubt = false; _liftedLong = false;
            _est = 0;
        }

        /// <summary>
        /// The caller saw moves that never stop. Each call (up to MaxWiden) doubles the band's base share and its 1 fps
        /// floor (and so its cap) and the starting value of every wait: the quiet time after a raise and before a trial,
        /// the wait after a give-back, and the first probe wait. The 5 min cap on waits stays. Lasts until Reset().
        /// </summary>
        internal void Widen()
        {
            if (_widen < MaxWiden) _widen++;
        }

        private double Factor => 1 << _widen;

        /// <summary>
        /// What the game gives where more watts stopped helping, while that is clearly short of the target; null while the
        /// target is met and while the rule is still climbing. It stands through the probes and trials made from there
        /// (a line on the tile that came and went with each of them would flicker), and ends when the game reaches the
        /// target or a probe gains.
        /// </summary>
        internal int? Reachable
        {
            get
            {
                if (double.IsNaN(_lastFps) || _target <= 0) return null;
                double t = _target;
                double b = Band(t);
                if (_mark != null && _mark.Rate < t - b) return (int)Math.Round(_mark.Rate);
                if (_pending == null && _atCeiling && _lastFps < t - b) return (int)Math.Round(_lastFps);
                return null;
            }
        }

        // ---- the band ----

        private double Share()
        {
            double baseShare = BaseBandShare * Factor;
            double share = baseShare;
            if (_spreadN > 0)
            {
                double sigma = Math.Sqrt(_spreadSq / 2.0);
                share = Math.Max(baseShare, Math.Min(SpreadBand * sigma, MaxBandFactor * baseShare));
            }
            return Math.Min(share, MaxBandShare);
        }

        private double Band(double rate) => Math.Max(Share() * rate, MinBandFps * Factor);

        /// <summary>
        /// Two readings 1–3 s apart at one limit differ by the game's wobble alone (their difference has twice the variance
        /// of one reading, hence the ÷ 2 in Share). Readings under a second apart share frames and are skipped.
        /// </summary>
        private void Spread(double now, int limit, double fps)
        {
            if (!double.IsNaN(_anchorFps) && _anchorLimit == limit && now - _anchorAt <= 3.0)
            {
                if (now - _anchorAt < 1.0) return;
                double mean = (fps + _anchorFps) / 2.0;
                if (mean > 0)
                {
                    double d = (fps - _anchorFps) / mean;
                    if (_spreadN < SpreadPairs) _spreadN++;
                    _spreadSq += (d * d - _spreadSq) / _spreadN;
                }
            }
            _anchorFps = fps; _anchorAt = now; _anchorLimit = limit;
        }

        // ---- slopes ----

        private void Learn(int lo, int hi, double rateLo, double rateHi, double now)
        {
            if (hi <= lo) return;
            _slopes.Add(new Slope(lo, hi, (rateHi - rateLo) / (hi - lo), now));
            if (_slopes.Count > MaxSlopes) _slopes.RemoveAt(0);
        }

        private void ForgetSlopes(double now)
        {
            int i = 0;
            while (i < _slopes.Count)
            {
                if (now - _slopes[i].At > SlopeSeconds) _slopes.RemoveAt(i);
                else i++;
            }
        }

        /// <summary>Two readings in the band say nothing about the slope: a frame cap may hold both.</summary>
        private static bool BothInBand(double x, double y, double t, double b) => Math.Abs(x - t) <= b && Math.Abs(y - t) <= b;

        private static double Prior(double fps, int limit) => Math.Max(MinSlope, PriorShare * fps / limit);

        // ---- entry ----

        /// <summary>
        /// The next limit. now: seconds on the caller's clock; current: the limit in force; floor and ceiling bound it. A
        /// current the rule did not return (the caller or the user moved it) drops the move being judged.
        /// </summary>
        internal int Next(double now, int current, int targetFps, DynamicSample sample, int floor, int ceiling)
        {
            if (ceiling < floor) ceiling = floor;
            int limit = Math.Clamp(current, floor, ceiling);
            if (targetFps != _target)
            {
                ClearForTarget();
                _target = targetFps;
            }
            if (limit != current)
            {
                Moved();
                _last = limit;
                return limit;
            }
            if (_last != current) Moved();
            _atCeiling = limit >= ceiling;
            if (sample.Fps is not double fps || !(fps >= 0) || targetFps <= 0)
            {
                _last = limit;
                return limit;
            }
            double dt = double.IsNaN(_readAt) ? 0.0 : Math.Clamp(now - _readAt, 0.0, 2.0);
            _readAt = now;
            Spread(now, limit, fps);
            ForgetSlopes(now);
            _chain = false;
            int next = Decide(now, limit, targetFps, fps, sample.GpuPercent, floor, ceiling, dt);
            _lastFps = fps;
            _last = next;
            if (next != limit)
            {
                _inBandSince = double.NaN;
                if (next > limit) _raisedAt = now;
            }
            return next;
        }

        /// <summary>A new target: what was learned about limits no longer holds; slopes and the spread still do.</summary>
        private void ClearForTarget()
        {
            _pending = null; _waits.Clear(); _mark = null; _origin = null;
            _belowSince = double.NaN; _aboveSince = double.NaN; _inBandSince = double.NaN; _raisedAt = double.NegativeInfinity;
            _shortSince = double.NaN; _lastFps = double.NaN;
        }

        private void Moved()
        {
            _pending = null; _origin = null;
            _belowSince = double.NaN; _aboveSince = double.NaN; _inBandSince = double.NaN;
            _shortSince = double.NaN;
        }

        // ---- decisions ----

        private int Decide(double now, int limit, double t, double fps, double? gpu, int floor, int ceiling, double dt)
        {
            double b = Band(t);

            // 1. The move waiting for its first settled reading.
            if (_pending != null)
            {
                Move m = _pending;
                _pending = null;
                if (m.Kind == Kind.Undo)
                {
                    if (!BothInBand(fps, m.Before, t, b)) Learn(m.To, m.From, fps, m.Before, now);
                    // The undo is judged too: clearly less back down means the watts did give frames (the scene got
                    // heavier while the raise was judged), so the mark that undo left is wrong.
                    if (fps < m.Before - 2 * Band(m.Before) && _mark != null && _mark.Limit == m.To) _mark = null;
                }
                else if (m.Kind == Kind.Raise || m.Kind == Kind.Probe)
                {
                    if (!BothInBand(fps, m.Before, t, b)) Learn(m.From, m.To, m.Before, fps, now);
                    bool gained = fps - m.Before >= Band(m.Before);
                    if (m.Kind == Kind.Probe && _mark != null)
                    {
                        // Watts must lift the rate past what the game gave at the mark, or to the target.
                        gained = gained && fps >= Math.Min(t - b, _mark.Rate + Band(_mark.Rate));
                    }
                    else if (m.Lifted && _mark != null && m.Aim < t)
                    {
                        // Out of a dip at a mark: at least back to what the game gave there, or a dip that ends by
                        // itself would be credited to the watts.
                        gained = gained && fps >= Math.Min(t - b, _mark.Rate - Band(_mark.Rate));
                    }
                    else if (m.Aim < t && fps >= m.Aim - Band(m.Aim))
                    {
                        gained = true; // back to what the game gives at the mark: the watts were needed
                    }
                    if (!gained && fps < t - b)
                    {
                        // No gain: undo at once and mark the limit it started from.
                        NoGain(m, fps, now);
                        _belowSince = double.NaN; _aboveSince = double.NaN;
                        _pending = new Move(Kind.Undo, m.To, m.From, fps);
                        return m.From;
                    }
                    if (m.Kind == Kind.Probe || m.Lifted) _mark = null;
                }
                else
                {
                    if (!BothInBand(fps, m.Before, t, b)) Learn(m.To, m.From, fps, m.Before, now);
                    double working = Working(t, b, fps);
                    if (fps < working - KeepShare * Band(working))
                    {
                        GiveBack(m, fps, now);
                        _belowSince = double.NaN; _aboveSince = double.NaN;
                        return m.From;
                    }
                    if (_waits.TryGetValue(m.To, out Wait? kept))
                    {
                        kept.Rate = Math.Max(m.Est, m.Before); kept.Fell = fps; kept.Failed = false;
                    }
                    else _waits[m.To] = new Wait { Until = now, Length = 0, Rate = Math.Max(m.Est, m.Before), Fell = fps, Failed = false };
                    // A kept trial in the band lets the next one follow without a new quiet wait.
                    if (m.Kind == Kind.Trial && fps <= t + b) _chain = true;
                    if (_origin != null)
                    {
                        if (m.To == _origin.Limit && fps <= t + b) MarkOrigin(fps, now);
                        else if (m.To < _origin.Limit) _origin = null;
                    }
                }
            }

            // 2. What the game gives at a mark.
            if (_mark != null)
            {
                Mark mk = _mark;
                if (fps >= t - b)
                {
                    if (fps > mk.Rate) mk.Rate = fps;
                    mk.AboveSince = double.NaN;
                }
                else if (mk.Rate < t - b && fps > mk.Rate + Band(mk.Rate))
                {
                    // The game gives clearly more than where watts stopped helping: after a second of that, follow it.
                    if (double.IsNaN(mk.AboveSince)) mk.AboveSince = now;
                    else if (now - mk.AboveSince >= RunSeconds)
                    {
                        mk.Rate = fps; mk.AboveSince = double.NaN;
                    }
                }
                else
                {
                    mk.AboveSince = double.NaN;
                    if (limit >= mk.Limit && fps >= mk.Rate - Band(mk.Rate))
                        mk.Rate += Math.Min(1.0, dt / RateSeconds) * (fps - mk.Rate);
                }
            }

            double work = Working(t, b, fps);
            double bw = Band(work);
            bool under = fps < work - bw;

            // 3. The run of readings under the band: how deep and how long a dip lasted, for the mark and the origin.
            if (under)
            {
                if (double.IsNaN(_shortSince))
                {
                    _shortSince = now; _shortMin = fps;
                }
                else if (fps < _shortMin) _shortMin = fps;
            }
            else if (!double.IsNaN(_shortSince))
            {
                double length = now - _shortSince;
                if (_mark != null && limit >= _mark.Limit)
                {
                    _mark.Dip = Math.Max(_mark.Dip, length);
                    _mark.Depth = Math.Min(_mark.Depth, _shortMin);
                }
                if (_origin != null && double.IsNaN(_origin.Length))
                {
                    _origin.Length = length;
                    _origin.Depth = Math.Min(_origin.Depth, _shortMin);
                }
                _shortSince = double.NaN;
            }

            // 4. Under the band: raise after a second of it, at once when far under.
            if (under)
            {
                _aboveSince = double.NaN;
                if (double.IsNaN(_belowSince)) _belowSince = now;
                _inBandSince = double.NaN;
                if (!(fps < work * (1 - DeepShare) || now - _belowSince >= RunSeconds)) return limit;
                return Raise(now, limit, t, work, bw, fps, ceiling);
            }

            // 5. Over the band: lower on the surplus after a second of it, at once when far over.
            if (fps > t + b)
            {
                _belowSince = double.NaN;
                if (double.IsNaN(_aboveSince)) _aboveSince = now;
                _inBandSince = double.NaN;
                if (!(fps > t * (1 + DeepShare) || now - _aboveSince >= RunSeconds)) return limit;
                return LowerOnSurplus(now, limit, t, b, fps, floor);
            }
            _belowSince = double.NaN; _aboveSince = double.NaN;

            // 6. In the band.
            if (work < t && fps > work + bw)
            {
                // More than the game gave where watts stopped helping: no trial until what it gives is known again.
                _inBandSince = double.NaN;
                return limit;
            }
            if (double.IsNaN(_inBandSince)) _inBandSince = _chain ? now - QuietSeconds * Factor : now;
            if (_mark != null && work < t && now >= _mark.ProbeAt && limit < ceiling) return Probe(now, limit, fps, ceiling);
            int n = Room(now, limit, t, fps, gpu);
            if (n <= 0 || limit <= floor) return limit;
            int to = Allowed(now, limit, Math.Max(limit - n, floor), _est, t, b);
            if (to >= limit) return limit;
            _pending = new Move(Kind.Trial, limit, to, fps) { Est = _est, GpuStep = limit - to > 1 };
            return to;
        }

        /// <summary>The rate the rule works to: what the game gives at a mark while that is short of the target, else the target.</summary>
        private double Working(double t, double b, double fps)
        {
            if (_mark != null && _mark.Rate < t - b && fps < t - b) return _mark.Rate;
            return t;
        }

        /// <summary>
        /// Is there room to lower with no surplus in sight (the rate is in the band, perhaps held there by a frame limit)?
        /// Watts to try, 0: no. This is the one place that judges it. With the GPU under GpuBusyPercent, the rate it could
        /// give (fps × 100 ÷ GPU) is lowered for as a surplus would be: one watt within LastShare of the target, or once a
        /// GPU step of several watts was given back. With the GPU busy or unknown, one watt after QuietSeconds in the band.
        /// Never within QuietSeconds of a raise. Sets est, the rate the lowering is judged on.
        /// </summary>
        private int Room(double now, int limit, double t, double fps, double? gpu)
        {
            _est = fps;
            if (now - _raisedAt < QuietSeconds * Factor) return 0;
            if (gpu is double g && g < GpuBusyPercent && g > 0)
            {
                double could = fps * 100.0 / g;
                _est = could;
                if (could <= t * (1 + LastShare) || _gpuDoubt) return 1;
                return SurplusStep(could, t, limit);
            }
            if (now - _inBandSince >= QuietSeconds * Factor) return 1;
            return 0;
        }

        private int Raise(double now, int limit, double t, double work, double bw, double fps, int ceiling)
        {
            if (limit >= ceiling)
            {
                // Nothing to raise: the ceiling is where watts stop, as a raise that gave nothing would show.
                if (_mark == null)
                {
                    double wait = ProbeSeconds * Factor;
                    _mark = new Mark { Limit = limit, Rate = fps, Depth = fps, Dip = 0, ProbeWait = wait, ProbeAt = now + wait, Since = now };
                }
                else if (_mark.Limit > limit) _mark.Limit = limit;
                _origin = null;
                return limit;
            }
            int top = ceiling;
            bool lifted = false;
            if (_mark != null)
            {
                Mark mk = _mark;
                bool cant = work < t;
                if (limit >= mk.Limit)
                {
                    double run = double.IsNaN(_shortSince) ? 0.0 : now - _shortSince;
                    bool longer = _shortSince > mk.Since && run > 2 * Math.Max(mk.Dip, MinDipSeconds);
                    if (fps < mk.Depth - bw || longer)
                    {
                        // Deeper, or more than twice as long, as any dip seen here: something new, watts may help.
                        lifted = true;
                        _liftedLong = longer;
                    }
                    else if (cant && now >= mk.ProbeAt) return Probe(now, limit, fps, ceiling);
                    else return limit;
                }
                else if (cant) top = Math.Min(top, mk.Limit);
            }
            if (top <= limit) return limit;
            var (slope, k) = SlopeNearLimit(limit, fps);
            int n = (int)Math.Ceiling((work - fps) / slope);
            int cap = k == 0 ? 2 : k == 1 ? 4 : MaxStep;
            // A slope seen here that is close to flat says more watts gave next to nothing: no big step on its word.
            if (k > 0 && slope < FlatShare * Prior(fps, limit)) cap = ProbeStep;
            n = Math.Clamp(n, 1, lifted ? ProbeStep : cap);
            int to = Math.Min(limit + n, top);
            if (_origin == null || !double.IsNaN(_origin.Length)) _origin = new Origin { Limit = limit, Depth = fps };
            if (_waits.TryGetValue(limit, out Wait? w))
            {
                // A raise from a limit the rule lowered to undoes that lowering: trying it again waits, doubling.
                w.Fell = fps;
                Lengthen(w, now);
            }
            _pending = new Move(Kind.Raise, limit, to, fps, lifted, work) { Long = lifted && _liftedLong };
            return to;
        }

        private int Probe(double now, int limit, double fps, int ceiling)
        {
            Mark mk = _mark!;
            mk.ProbeAt = now + mk.ProbeWait; // in case the verdict is dropped
            int to = Math.Min(limit + ProbeStep, ceiling);
            _pending = new Move(Kind.Probe, limit, to, fps);
            return to;
        }

        /// <summary>The latest slope seen within SlopeNear watts of the limit and how many there are; the prior if none.</summary>
        private (double Slope, int Count) SlopeNearLimit(int limit, double fps)
        {
            double? found = null;
            int k = 0;
            foreach (Slope s in _slopes)
            {
                if (s.Lo <= limit + SlopeNear && s.Hi >= limit - SlopeNear)
                {
                    found = s.Value;
                    k++;
                }
            }
            if (found is not double value) return (Prior(fps, limit), 0);
            return (Math.Max(value, MinSlope), k);
        }

        private double Steepest(double fps, int limit)
        {
            double steepest = double.NegativeInfinity;
            foreach (Slope s in _slopes)
                if (s.Value > steepest) steepest = s.Value;
            return double.IsNegativeInfinity(steepest) ? Prior(fps, limit) : Math.Max(steepest, MinSlope);
        }

        /// <summary>
        /// Watts to lower for a rate (seen, or what the GPU could give) over the target: half the surplus over the steepest
        /// slope seen lately, so the step falls short on the steep part of the curve; single watts within LastShare.
        /// </summary>
        private int SurplusStep(double rate, double t, int limit)
        {
            if (rate <= t * (1 + LastShare)) return 1;
            return Math.Clamp((int)Math.Floor(0.5 * (rate - t) / Steepest(rate, limit)), 1, MaxStep);
        }

        private int LowerOnSurplus(double now, int limit, double t, double b, double fps, int floor)
        {
            if (limit <= floor) return limit;
            int n = SurplusStep(fps, t, limit);
            int to = Allowed(now, limit, Math.Max(limit - n, floor), fps, t, b);
            if (to >= limit) return limit;
            if (_mark != null && to < _mark.Limit) _mark = null;
            _pending = new Move(Kind.Lower, limit, to, fps) { Est = fps };
            return to;
        }

        /// <summary>
        /// Where a lowering from limit toward to may go. A step of several watts stops above any limit given back before
        /// (one watt at a time from there); one watt to a limit still waiting goes only if the rate now (seen, or what the
        /// GPU could give) is so much higher than at the give-back that the same fall would stay in the band.
        /// </summary>
        private int Allowed(double now, int limit, int to, double rate, double t, double b)
        {
            if (to < limit - 1)
            {
                for (int l = limit - 1; l >= to; l--)
                {
                    if (_waits.TryGetValue(l, out Wait? failed) && failed.Failed)
                    {
                        to = l + 1;
                        break;
                    }
                }
                if (to >= limit) to = limit - 1;
            }
            if (to == limit - 1 && _waits.TryGetValue(to, out Wait? w) && now < w.Until && !(rate * (w.Fell / w.Rate) >= t - b))
                return limit;
            return to;
        }

        /// <summary>
        /// Starts a wait at LowerWaitSeconds (× the Widen factor) or doubles it, to MaxWaitSeconds. A wait that ran out
        /// more than MaxWaitSeconds ago starts over.
        /// </summary>
        private void Lengthen(Wait w, double now)
        {
            if (w.Length <= 0 || now - w.Until > MaxWaitSeconds) w.Length = LowerWaitSeconds * Factor;
            else w.Length = Math.Min(w.Length * 2, MaxWaitSeconds);
            w.Until = now + w.Length;
        }

        private void GiveBack(Move m, double fps, double now)
        {
            if (m.GpuStep) _gpuDoubt = true;
            _origin = null;
            if (!_waits.TryGetValue(m.To, out Wait? w))
            {
                w = new Wait();
                _waits[m.To] = w;
            }
            w.Rate = Math.Max(m.Est, m.Before); w.Fell = fps; w.Failed = true;
            Lengthen(w, now);
        }

        private void NoGain(Move m, double fps, double now)
        {
            if (m.Kind == Kind.Probe)
            {
                if (_mark == null) return;
                _mark.ProbeWait = Math.Min(_mark.ProbeWait * 2, MaxWaitSeconds);
                _mark.ProbeAt = now + _mark.ProbeWait;
                if (m.From < _mark.Limit) _mark.Limit = m.From;
                return;
            }
            double run = double.IsNaN(_shortSince) ? 0.0 : now - _shortSince;
            double depth = Math.Min(m.Before, fps);
            if (!double.IsNaN(_shortSince)) depth = Math.Min(depth, _shortMin);
            if (_mark != null)
            {
                Mark mk = _mark;
                mk.Limit = m.From;
                mk.Depth = Math.Min(mk.Depth, depth);
                mk.Dip = Math.Max(mk.Dip, run);
                mk.Since = now;
                // A shortfall that outlasted every dip seen here and still got nothing from watts: the game gives less
                // now. Otherwise the mark keeps the higher of the two, so one dip does not lower what it says the game gives.
                if (m.Lifted && m.Long) mk.Rate = (m.Before + fps) / 2.0;
                else if (!m.Lifted) mk.Rate = Math.Max(mk.Rate, (m.Before + fps) / 2.0);
            }
            else
            {
                double wait = ProbeSeconds * Factor;
                _mark = new Mark { Limit = m.From, Rate = (m.Before + fps) / 2.0, Depth = depth, Dip = run, ProbeWait = wait, ProbeAt = now + wait, Since = now };
            }
            _origin = null;
        }

        /// <summary>Trials came back to where a raise started with the rate in the band: the raise was for nothing.</summary>
        private void MarkOrigin(double fps, double now)
        {
            Origin o = _origin!;
            _origin = null;
            double dip = double.IsNaN(o.Length) ? 0.0 : o.Length;
            if (_mark != null)
            {
                _mark.Limit = Math.Min(_mark.Limit, o.Limit);
                _mark.Depth = Math.Min(_mark.Depth, o.Depth);
                _mark.Dip = Math.Max(_mark.Dip, dip);
            }
            else
            {
                double wait = ProbeSeconds * Factor;
                _mark = new Mark { Limit = o.Limit, Rate = fps, Depth = o.Depth, Dip = dip, ProbeWait = wait, ProbeAt = now + wait, Since = now };
            }
        }
    }
}
