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
    /// The frame rate is not capped: frames over the target are waste and are lowered for, frames under it are a
    /// shortfall and are raised for. A frame limit the player set at or under the target hides any surplus; for that
    /// case only, the GPU reading and cautious one-watt trials find room.
    /// <para>
    /// Means, not single readings. Every reading at the limit in force goes into a window. The scene's own spread is
    /// measured as how far one reading strays from the mean at one limit (Scene). Inside the far share (10 %, or three
    /// times that spread when it is wider) a move is decided on means: the mean over the last few seconds against
    /// twice the scene's spread, or the mean over the last 10 s against once that spread, and never inside the band.
    /// Beyond the far share one reading acts at once. A move is judged on the mean of the readings after it against
    /// the mean it was made on, over up to 3 s (one reading when the scene is steady, at once when the difference is
    /// beyond the far share), and a slope is learned only from two means further apart than the spread. How long a
    /// mean needs grows with the square of the scene's spread over the base band's share.
    /// </para>
    /// <para>
    /// The band: no move while the rate is within target ± band. The band is 3 % of the rate (at least 1 fps), widened to
    /// twice the typical spread of readings a second or two apart when the game wobbles more than that, to at most twice
    /// the base.
    /// </para>
    /// <para>
    /// The device's answer: a write takes time to show in the frame rate (the Legion Go 2 has it in force about 0.9 s
    /// after the call and the rate moves over about 2 s more). Readings taken less than ResponseSeconds after the rule's
    /// own move still show the old limit: they are neither judged nor windowed, and the limit holds.
    /// </para>
    /// <para>
    /// Raising: the step is the shortfall over the slope (fps per watt) seen near this limit, or the prior fps ÷ (watts −
    /// PriorOffset) before any, capped by how much the slope is worth (2 W on the prior, 4 W on one slope, 8 W on more),
    /// and one watt within LastShare of the rate worked to. A raise is judged against the ten-second mean at the limit
    /// it left (in a swinging scene the reading that set it off is low by selection, and the swing's return would pass
    /// for a gain). A raise whose mean gains less than twice the
    /// scene's spread (at least a band) is undone and the limit it started from is marked with the conditions seen there
    /// (frame rate and GPU load); an undo after which the rate falls back to where it set the raise off goes back up.
    /// A raise under a third of the target with the GPU busy or unread stands regardless. Only a raise kept by its
    /// verdict lengthens the wait before lowering to its limit again.
    /// </para>
    /// <para>
    /// Marks: a mark holds back raises from its limit only while the readings are in its conditions. Readings clearly
    /// outside them for a second (or far outside at once) drop it, and the shortfall is raised for as a new one; a
    /// raise that then comes back into the dropped mark's conditions was the dip ending by itself, and the mark stands
    /// again. While a mark holds a raise back, a retry of ProbeStep watts runs on a clock: RetrySeconds, doubling with
    /// each retry that gains nothing, to MaxWaitSeconds (DeepWaitSeconds while the rate there is under a third of the
    /// target). When the rate is back in the band the mark goes to sleep: it
    /// then holds back only a new shortfall in its conditions, which wakes it, and is forgotten after AsleepSeconds.
    /// Trials coming back to where a raise started with the rate in the band leave such a sleeping mark too.
    /// </para>
    /// <para>
    /// Lowering: over the band, the whole surplus over the prior slope, rounded down so the rate foretold stays at or
    /// over the target; twice that when the last lowering, to this limit, lost under GrowShare of what the slope
    /// foretold (the curve is flatter here); single watts within 10 %. A lowering is given back only on its mean, never
    /// on a far reading alone. A lower target lowers at once on the rate last held under the old one. In the band, with the player's frame limit at the target or the ten-second mean near it (a frame limit
    /// may be holding the rate), one replaceable judgement
    /// (Room) says whether to try lower: with the GPU under 90 %, the rate it could give sets the step; with the GPU
    /// busy or unknown, a 1 W trial after 5 quiet seconds. Every lowering is given back if its mean left the band by
    /// more than the scene's spread; trying that limit again then waits 10 s, doubling to 5 min. A kept trial or
    /// lowering lets the next follow at once.
    /// </para>
    /// <para>
    /// Can't reach: a raise that gains nothing against the ten-second mean at the limit it left (less than half what a
    /// gain needs, in one scene: the reading and short mean that set it off agree with that mean) is one verdict, and
    /// one noisy verdict is not enough. A second, from a raise or a retry within PlateauConfirmSeconds, whose mean
    /// agrees with the first (within half what a gain needs), makes the lower of the two limits a plateau, enough for
    /// now. Reaching the ceiling still short of the target on the ten-second mean is itself a failed climb: the plateau
    /// forms on that one verdict, at that mean and the lowest limit whose mean over the last two minutes came within
    /// the scene's spread of it. The plateau keeps the best mean seen and the lowest limit that gave it. While the best
    /// mean is short of the target the rule works to it, not to the target (to what an awake mark gives, when that is
    /// less): the next trial in the band goes straight to the plateau's limit (at most MaxStep watts), trials then go
    /// down by watts while the ten-second mean stays within its spread of it, and from the plateau's limit or above a
    /// new raise comes only for a ten-second mean clearly under the best one (by twice the scene's spread, at most the
    /// far share), never for one swing or a far reading. Swings that drop a mark leave the plateau. A ten-second mean
    /// in the target's band at the plateau's limit or above ends it at once: the target was within reach there. The
    /// plateau it ends stays a candidate, so one more failed raise or retry not clearly over its mean brings it back.
    /// With no plateau and the GPU idle on a raise or retry and after it, one that gained nothing is a verdict whatever
    /// it lost (a CPU-bound game's swing). Under a plateau formed with the GPU idle, raises stop at its limit and trials
    /// are held to the lower of its mean and the mean they left.
    /// A plateau that holds the ten-second mean under the band is retried: PlateauRetrySeconds after it forms or comes
    /// back, ProbeStep watts over the limit, the wait doubling to PlateauRetryMaxSeconds. A retry whose mean meets the
    /// band ends the plateau as a reach does; one short of it goes back down and changes nothing else, so out of reach
    /// a retry costs a few seconds at two more watts. Out of reach the limit can still settle well over the knee: with
    /// no plateau on, a raise in a swinging scene stands when its mean gains on a dip, and only trials in the band
    /// (reached on a swing) take watts back; a plateau's limit is where the verdicts that made it came from.
    /// It also goes with a change of scene (the GPU load off a mark's, a far reading under the best mean, both means
    /// far over it), with a raise that gains clearly more than the best mean, and with a new target. What the game
    /// gives there is reported in Reachable.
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
        /// <summary>The scene's spread is a running mean over about this many readings.</summary>
        internal const int ScenePairs = 32;
        /// <summary>The scene's spread is taken as no more than this many times the spread of readings 1–3 s apart.</summary>
        internal const double SceneCap = 2;
        /// <summary>One reading's deviation counts for at most SceneClip × the scene's spread so far, and at least SceneClipFloor.</summary>
        internal const double SceneClip = 3, SceneClipFloor = 0.06;
        /// <summary>Far: a reading this share off acts at once, or FarSigmas × the scene's spread when that is wider.</summary>
        internal const double DeepShare = 0.10, FarSigmas = 3;
        /// <summary>
        /// Within this share of the target, lowerings go one watt at a time (the last watts are the risky ones), and so
        /// do raises within it under the rate worked to.
        /// </summary>
        internal const double LastShare = 0.10;
        /// <summary>
        /// A lowering that lost under this share of what its slope foretold shows a curve flatter than the prior: the next
        /// lowering from where it landed is twice the size (a flat top is left in two or three steps, not one watt a
        /// decision).
        /// </summary>
        internal const double GrowShare = 0.3;
        /// <summary>No step bigger than this, up or down: a slope learned elsewhere on the curve can be badly wrong.</summary>
        internal const int MaxStep = 8;
        /// <summary>
        /// The prior slope: fps per watt ≈ PriorShare × fps ÷ (watts − PriorOffset), a line through the rate seen and
        /// about nothing at PriorOffset watts. The Go 2 in Haste (9–12 W: 39.8, 49.9, 56.2, 60.4) sits close to it, and a
        /// surplus lowered over it lands near the target in one step; learned slopes are steep by selection (two means
        /// far enough apart to count) and are not used to size lowerings.
        /// </summary>
        internal const double PriorShare = 1.0, PriorOffset = 4;
        /// <summary>
        /// The ResponseSeconds of a device that doesn't say (and the tests' default): the Legion Go 2 has a write in force about 0.9 s after the call and its frame rate
        /// moves over about 2 s more; a one-second reading is clear of the old limit from about 3.5 s after the move.
        /// </summary>
        internal const double DefaultResponseSeconds = 3.5;
        /// <summary>Slopes are forgotten after this long (the scene moves), and only the last MaxSlopes are kept.</summary>
        internal const double SlopeSeconds = 60;
        internal const int MaxSlopes = 8;
        /// <summary>A slope counts as near a limit when its pair of limits comes within SlopeNear watts of it.</summary>
        internal const int SlopeNear = 2;
        /// <summary>A slope is never taken as flatter than this, so a step is never huge.</summary>
        internal const double MinSlope = 0.1;
        /// <summary>A slope near the limit under FlatShare × the prior says watts gave next to nothing: no step past ProbeStep on its word.</summary>
        internal const double FlatShare = 0.25;
        /// <summary>
        /// Under this share of the target, with the GPU busy or unread, a raise that shows no gain still stands and marks
        /// nothing.
        /// </summary>
        internal const double DeepUnder = 1.0 / 3.0;
        /// <summary>A mark whose rate is under this share of the target retries at least every DeepWaitSeconds (× the Widen factor).</summary>
        internal const double DeepWaitShare = 1.0 / 3.0, DeepWaitSeconds = 20;
        /// <summary>Far is at least this many band shares, so it stays well outside the band at every Widen level.</summary>
        internal const double FarBands = 2.5;
        /// <summary>Until the scene's spread has this many readings it is not known, and every mean needs its longest time.</summary>
        internal const int SceneKnown = 4;
        /// <summary>The scene's spread is sampled once a limit has stood this long.</summary>
        internal const double SceneSpan = 2;
        /// <summary>
        /// A raise or retry is judged against the long mean at the limit it left once the window there covers this long;
        /// under it, against the reading or short mean that set it off.
        /// </summary>
        internal const double MinBeforeSeconds = 2;
        /// <summary>A raise's mean must gain GainSigmas × the scene's spread on what it is judged against (at least the band).</summary>
        internal const double GainSigmas = 2;
        /// <summary>
        /// With no known frame limit, trials need the long mean at least the target − HeldAtBand × the band (out of reach:
        /// the rate worked to, less its long band) and no more than the target + the band.
        /// </summary>
        internal const double HeldAtBand = 0.5;
        /// <summary>Both means over the plateau's best mean by more than the far share: another scene, and the plateau goes.</summary>
        internal const double PlateauUpFars = 1;
        /// <summary>
        /// A raise makes a plateau only if it gained less than PlateauGainShare × what a gain needs: one between that and
        /// a gain is put down like any other, but says too little to hold raises back.
        /// </summary>
        internal const double PlateauGainShare = 0.5;
        /// <summary>From the plateau's limit up, a raise needs the ten-second mean under its best mean by PlateauDropSigmas × the scene's spread (at most the far share).</summary>
        internal const double PlateauDropSigmas = 2;
        /// <summary>
        /// Two failed verdicts agree when the means they were judged against are within PlateauAgreeGains × what a gain
        /// needs, and the second comes within PlateauConfirmSeconds of the first.
        /// </summary>
        internal const double PlateauAgreeGains = 0.5, PlateauConfirmSeconds = 120;
        /// <summary>
        /// The mean of every reading at a limit counts for the ceiling's plateau once it has MeanReadings readings; one
        /// not added to for MeansSeconds starts over.
        /// </summary>
        internal const double MeansSeconds = 120;
        internal const int MeanReadings = 10;
        /// <summary>
        /// A plateau that holds the ten-second mean under the band retries a raise over it PlateauRetrySeconds after it
        /// forms; each retry short of the band doubles the wait, to PlateauRetryMaxSeconds.
        /// </summary>
        internal const double PlateauRetrySeconds = 30, PlateauRetryMaxSeconds = 120;
        /// <summary>
        /// A GPU reading under IdleGpuPercent is idle: the game is waiting on the CPU (or itself), not the GPU, and over
        /// the knee more watts buy next to no frames. With the GPU idle on a raise (or a retry past a mark) that gained
        /// nothing and after it, that one verdict forms the plateau. A plateau formed so is not dropped on frame rate
        /// alone until the GPU is clearly busy: one reading at or over BusyGpuPercent (a loading screen ended, a scene
        /// the GPU holds back), or readings all at or over IdleGpuPercent for BusySeconds. That ends it and gives back
        /// the watts taken on its word. A lone reading of 40–55 % is not enough: the Go 2 in a CPU-bound game (Schedule
        /// I, 514 decisions) read 40–47 % on one decision in twenty, alone or two in a row and once four (12–16 s),
        /// 50–55 % twice, never 60, while the game stayed CPU-bound. BusySeconds is over that run of four; ten seconds
        /// let runs like it end the plateau and cost a watt on the mean in the replay. Its retry ends it on a gain of
        /// IdleRetryGains × what a gain needs over its mean: it was formed under the knee.
        /// </summary>
        internal const double IdleGpuPercent = 40, BusyGpuPercent = 60, BusySeconds = 20, IdleRetryGains = 0.5;
        /// <summary>A retry past a mark is this many watts.</summary>
        internal const int ProbeStep = 2;
        /// <summary>The first retry past a mark that holds a raise back waits this long; each that gains nothing doubles it, to MaxWaitSeconds.</summary>
        internal const double RetrySeconds = 5;
        /// <summary>Readings are out of a mark's conditions beyond max(CondShare, twice the band's share) of its frame rates.</summary>
        internal const double CondShare = 0.10;
        /// <summary>Or beyond this many points of its GPU loads, when both are known.</summary>
        internal const double GpuOffPoints = 15;
        /// <summary>More than FarFactor × either drops a mark at once.</summary>
        internal const double FarFactor = 2;
        /// <summary>A mark asleep (the rate came back) is forgotten after this long without a shortfall in its conditions.</summary>
        internal const double AsleepSeconds = 60;
        /// <summary>Trying a lowering again after it was given back waits this long, doubling each time, to MaxWaitSeconds.</summary>
        internal const double LowerWaitSeconds = 10, MaxWaitSeconds = 300;
        /// <summary>No lowering within this long of a raise; a trial with no other sign of room only after this long in the band.</summary>
        internal const double QuietSeconds = 5;
        /// <summary>A GPU reading under this has room: the rate it could give is about fps × 100 ÷ GPU.</summary>
        internal const double GpuBusyPercent = 90;
        /// <summary>What the game gives at a mark follows the readings with this time constant.</summary>
        internal const double RateSeconds = 10;
        /// <summary>Widen() doubles the band and the waits' starting values; it counts at most this many times.</summary>
        internal const int MaxWiden = 2;
        /// <summary>
        /// A lowering is kept only if its mean is at least the working rate − KeepShare × the long band: the limit kept is
        /// then not on the band's edge, where the scene alone would soon raise it again.
        /// </summary>
        internal const double KeepShare = 0.75;
        /// <summary>A mark's conditions must be left, or the band reached, for this long; and the least span of a decision's mean is one more.</summary>
        internal const double RunSeconds = 1;
        /// <summary>Inside the far share, a move is decided on the mean of up to this many seconds of readings at the limit.</summary>
        internal const double DecideSeconds = 3;
        /// <summary>A move is judged on the mean of up to this many seconds of readings after it.</summary>
        internal const double JudgeSeconds = 3;
        /// <summary>The long mean: over this many seconds, against once the scene's spread.</summary>
        internal const double LongSeconds = 10;
        /// <summary>The short mean moves the limit beyond ShortSigmas × the scene's spread, the long one beyond LongSigmas ×.</summary>
        internal const double ShortSigmas = 2, LongSigmas = 1;
        /// <summary>Readings older than this are dropped from the window.</summary>
        private const double WindowSeconds = 30;

        private enum Kind { Raise, Probe, Lower, Trial, Undo }

        /// <summary>A move being judged: the mean it was made on, and the readings after it so far.</summary>
        private sealed class Move
        {
            internal Kind Kind;
            internal int From, To;
            internal double Before;
            /// <summary>The rate a raise worked to.</summary>
            internal double Aim;
            /// <summary>The GPU reading a raise or a retry past a mark was made on.</summary>
            internal double? Gpu;
            /// <summary>A lowering of more than one watt on the GPU's word.</summary>
            internal bool GpuStep;
            /// <summary>The first lowering for a lower target.</summary>
            internal bool Carried;
            /// <summary>An undo of a retry that reached the band, or that gained but was put down to the scene.</summary>
            internal bool Reached;
            /// <summary>
            /// An undo of a raise that was put down only because it was judged against the long mean: it did gain on the
            /// reading that set it off. Trig is that reading.
            /// </summary>
            internal bool Doubt;
            internal double Trig;
            /// <summary>A raise made on a long mean of one scene: the reading and the short mean that set it off agree with it.</summary>
            internal bool Steady = true;
            /// <summary>A plateau's own retry: it stands only on the band, and teaches nothing else.</summary>
            internal bool Retry;
            /// <summary>The rate a lowering was judged on: seen, or what the GPU said could be given.</summary>
            internal double Est;
            internal double Sum, First = double.NaN;
            internal int Count;

            internal Move(Kind kind, int from, int to, double before, double aim = 0, double? gpu = null)
            {
                Kind = kind; From = from; To = to; Before = before; Aim = aim; Gpu = gpu; Est = before; Trig = before;
            }
        }

        /// <summary>A lower limit the rule went to: when trying it again may happen, and what it cost then.</summary>
        private sealed class Wait
        {
            internal double Until, Length, Rate, Fell;
            /// <summary>The last lowering to it was given back.</summary>
            internal bool Failed;
        }

        /// <summary>
        /// A limit past which watts did not help, in the conditions seen there: the frame rates (Lo..Hi) and GPU loads
        /// (GpuLo..GpuHi, null: unknown). Rate is what the game gives there; the retry clock; asleep once the rate came back.
        /// </summary>
        private sealed class Mark
        {
            internal int Limit;
            internal double Rate, Lo, Hi, Wait, RetryAt, OffSince = double.NaN, BackSince = double.NaN, AsleepAt = double.NaN;
            internal double? GpuLo, GpuHi;
            internal bool Asleep;

            internal Mark(int limit, double rate, double? gpu, double wait, double now)
            {
                Limit = limit; Rate = rate; Lo = rate; Hi = rate; GpuLo = gpu; GpuHi = gpu; Wait = wait; RetryAt = now + wait;
            }

            /// <summary>Adds a reading's conditions.</summary>
            internal void Seen(double fps, double? gpu)
            {
                if (fps < Lo) Lo = fps;
                if (fps > Hi) Hi = fps;
                if (gpu is double g)
                {
                    if (GpuLo is not double lo) { GpuLo = g; GpuHi = g; }
                    else
                    {
                        if (g < lo) GpuLo = g;
                        if (g > GpuHi!.Value) GpuHi = g;
                    }
                }
            }
        }

        /// <summary>Where the current shortfall's raises started and in what conditions, to mark it if trials come back to it in the band.</summary>
        private sealed class Origin
        {
            internal int Limit;
            internal double Fps, Length = double.NaN;
            internal double? Gpu;
        }

        private readonly record struct Slope(int Lo, int Hi, double Value, double At);

        /// <summary>
        /// A failed verdict waiting for a second one: the limit, the mean it was judged against, when. Kept: a plateau a
        /// reach ended, which any failed verdict not clearly over its mean brings back.
        /// </summary>
        private readonly record struct Candidate(int Limit, double Rate, double At, bool Kept);

        private int? _last;
        private int _target;
        private Move? _pending;
        private double _inBandSince, _raisedAt, _shortSince;
        private readonly List<Slope> _slopes = new();
        private readonly Dictionary<int, Wait> _waits = new();
        private readonly List<(double T, double Fps)> _window = new();
        private Mark? _mark, _dropped;
        private Origin? _origin;
        private double _anchorFps, _anchorAt;
        private int _anchorLimit;
        private double _spreadSq, _sceneSq;
        private int _spreadN, _sceneN;
        private double _readAt, _lastMean, _lastFps;
        /// <summary>The plateau: the lowest limit that gave the best mean seen out of reach, and that mean (NaN: none).</summary>
        private int _plateauLimit;
        private double _plateauRate;
        /// <summary>When the plateau's next retry may come, and the wait after it.</summary>
        private double _plateauRetryAt, _plateauWait;
        /// <summary>
        /// The plateau formed with the GPU idle (see IdleGpuPercent); the GPU clearly busy since (it ends at the next
        /// decision); since when the readings have all been at or over IdleGpuPercent (NaN: the last was not).
        /// </summary>
        private bool _plateauIdle, _idleOut;
        private double _busySince;
        private Candidate? _candidate;
        /// <summary>Every reading at each settled limit lately: their sum and count, and when the last came.</summary>
        private readonly Dictionary<int, (double Sum, int Count, double At)> _means = new();
        private int _widen;
        private bool _atCeiling, _chain, _gpuDoubt;
        private double _est;
        private int _carryLimit;
        private double _carryRate;
        /// <summary>The player's frame rate limit in force (0: none or unknown), the clock at the last call, when the conditions last changed, and the rate worked to.</summary>
        private int _frameLimit;
        private double _now, _changedAt, _work;
        /// <summary>The GPU reading at the last call (null: unknown).</summary>
        private double? _gpu;
        /// <summary>When the rule last moved the limit.</summary>
        private double _movedAt;
        /// <summary>
        /// The last lowering while its limit stands: from, to, the rate it was made on and the slope that sized it (null:
        /// none, or not sized on a slope).
        /// </summary>
        private (int From, int To, double Rate, double Slope)? _lastLower;
        /// <summary>The slope SurplusStep sized this decision's step on (null: none).</summary>
        private double? _stepSlope;

        internal DynamicPower() => Reset();

        /// <summary>
        /// How long after the rule's own move the frame rate shows it (see DefaultResponseSeconds). A setting of the
        /// device, not something learned: Reset() and StartOver() keep it. Unset, it is the device's
        /// (<see cref="DeviceResponseSeconds"/>).
        /// </summary>
        internal double ResponseSeconds { get => _responseSeconds ?? DeviceResponseSeconds; set => _responseSeconds = value; }
        private double? _responseSeconds;

        /// <summary>
        /// The device's answer to a write (IPowerBackend.FrameResponseSeconds), set by PowerService when it finds the
        /// device: about 1.25 s where a write takes milliseconds (the Ally: the rule then waits as long as before),
        /// DefaultResponseSeconds on the Legion Go. Read at each decision, so a rule made before the device was found
        /// still gets it.
        /// </summary>
        internal static double DeviceResponseSeconds { get; set; } = DefaultResponseSeconds;

        /// <summary>
        /// Forget what was learned about this game and its limits. Widen() stays: the calming the hunting guard asked
        /// for holds through a start over within the same run (StartOver() clears it too).
        /// </summary>
        internal void Reset()
        {
            _last = null; _target = 0; _pending = null;
            _inBandSince = double.NaN; _raisedAt = double.NegativeInfinity;
            _shortSince = double.NaN;
            _slopes.Clear(); _waits.Clear(); _window.Clear();
            _mark = null; _dropped = null; _origin = null;
            _anchorFps = double.NaN; _anchorAt = 0; _anchorLimit = 0;
            _spreadSq = 0; _spreadN = 0; _sceneSq = 0; _sceneN = 0;
            _readAt = double.NaN; _lastMean = double.NaN; _lastFps = double.NaN;
            _plateauLimit = 0; _plateauRate = double.NaN;
            _plateauRetryAt = 0; _plateauWait = 0;
            _candidate = null; _means.Clear();
            _atCeiling = false; _chain = false; _gpuDoubt = false;
            _est = 0;
            _carryLimit = 0; _carryRate = double.NaN;
            _frameLimit = 0; _now = 0; _changedAt = double.NegativeInfinity; _work = 0;
            _plateauIdle = false; _idleOut = false; _busySince = double.NaN; _gpu = null;
            _movedAt = double.NegativeInfinity; _lastLower = null; _stepSlope = null;
        }

        /// <summary>
        /// The caller held the limit (a pause, a menu, a hold of any kind): nothing on either side of the gap is compared.
        /// Drops the window, the move being judged, the spread anchor, the carried rate and the shortfall's start; keeps
        /// what was learned (marks, waits, slopes, the spreads, Widen) and the rate last held at this limit: no verdict
        /// uses it, "can't reach" stands on it through the hold, and a target lowered in the menu (a hold) lowers on it.
        /// </summary>
        internal void Paused()
        {
            _pending = null; _window.Clear(); _origin = null; _chain = false;
            _anchorFps = double.NaN; _readAt = double.NaN;
            _inBandSince = double.NaN; _shortSince = double.NaN;
            _carryLimit = 0; _carryRate = double.NaN;
            foreach (Mark? mk in new[] { _mark, _dropped })
            {
                if (mk == null) continue;
                mk.OffSince = double.NaN; mk.BackSince = double.NaN;
            }
        }

        /// <summary>Forget everything, Widen() included: another game, or the way switched off.</summary>
        internal void StartOver()
        {
            Reset();
            _widen = 0;
        }

        /// <summary>
        /// The caller saw moves that never stop. Each call (up to MaxWiden) doubles the band's base share and its 1 fps
        /// floor (and so its cap) and the starting value of every wait: the quiet time after a raise and before a trial,
        /// the wait after a give-back, and the first retry wait. The 5 min cap on waits stays. Lasts through Reset() and
        /// a target change, until StartOver().
        /// </summary>
        internal void Widen()
        {
            if (_widen < MaxWiden) _widen++;
        }

        private double Factor => 1 << _widen;

        /// <summary>
        /// What the game gives where more watts stopped helping, while that is clearly short of the target; null while the
        /// target is met and while the rule is still climbing. It stands through the retries and trials made from there
        /// (a line on the tile that came and went with each of them would flicker), and ends when the mark is dropped or
        /// goes to sleep (the conditions changed, the rate came back, a retry gained). With no awake mark, a plateau short
        /// of the target shows its best mean while the rate is under the band.
        /// </summary>
        internal int? Reachable
        {
            get
            {
                if (double.IsNaN(_lastMean) || _target <= 0) return null;
                double t = _target;
                double b = Band(t);
                if (_mark != null && !_mark.Asleep && _mark.Rate < t - b) return (int)Math.Round(_mark.Rate);
                if (PlateauOn(t, b) && _lastMean < t - b) return (int)Math.Round(_plateauRate);
                if (_pending == null && _atCeiling && _lastMean < t - b) return (int)Math.Round(_lastMean);
                return null;
            }
        }

        /// <summary>The plateau's limit while a plateau holds the rule under the target's band; null otherwise.</summary>
        internal int? PlateauAt => _target > 0 && PlateauOn(_target, Band(_target)) ? _plateauLimit : null;

        // ---- the band and the spreads ----

        private double Sigma() => _spreadN > 0 ? Math.Sqrt(_spreadSq / 2.0) : 0.0;

        private double Share()
        {
            double baseShare = BaseBandShare * Factor;
            double share = baseShare;
            if (_spreadN > 0) share = Math.Max(baseShare, Math.Min(SpreadBand * Sigma(), MaxBandFactor * baseShare));
            return Math.Min(share, MaxBandShare);
        }

        private double Band(double rate) => Math.Max(Share() * rate, MinBandFps * Factor);

        /// <summary>
        /// The scene's own spread: how far one reading strays from the mean at one limit, as a share. No more than
        /// SceneCap × what readings a second or two apart differ by: one change of scene (a dip that steps down and back)
        /// strays far from the mean but is not the readings' spread.
        /// </summary>
        private double Scene() => _sceneN == 0 ? 0.0 : Math.Min(Math.Sqrt(_sceneSq), SceneCap * Sigma());

        private double FarShare() => Math.Max(Math.Max(DeepShare, FarSigmas * Scene()), FarBands * Share());

        /// <summary>
        /// Seconds of readings a mean needs: the least when the scene's spread is within the base band's share, growing
        /// with its square (the readings a mean needs to be as steady), to most.
        /// </summary>
        private double Need(double least, double most)
        {
            // A spread not yet measured is not a steady scene: until it is known, a mean needs its longest time.
            if (_sceneN < SceneKnown) return most;
            double r = Scene() / BaseBandShare;
            return Math.Clamp(r * r, least, most);
        }

        private double ShortBand(double rate) => Math.Max(Band(rate), ShortSigmas * Scene() * rate);

        private double LongBand(double rate) => Math.Max(Band(rate), LongSigmas * Scene() * rate);

        /// <summary>A difference of two means beyond this is more than the scene's spread.</summary>
        private double Beyond(double rate) => Math.Max(Band(rate), SpreadBand * Scene() * rate);

        /// <summary>
        /// Two readings 1–3 s apart at one limit differ by the game's wobble alone (their difference has twice the variance
        /// of one reading, hence the ÷ 2 in Sigma). Readings under a second apart share frames and are skipped.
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

        /// <summary>A reading against the long mean at this limit, once the limit has stood DecideSeconds.</summary>
        private void SceneSpread(double now, double fps)
        {
            if (Span(now) < SceneSpan - 1e-9) return;
            double x = MeanLast(now, LongSeconds);
            if (!(x > 0)) return;
            double d = (fps - x) / x;
            // One reading counts for no more than SceneClip × the spread so far (at least SceneClipFloor): a window that
            // spans a change of scene strays far from its mean once, and that is not the scene's spread.
            double c = Math.Max(SceneClipFloor, SceneClip * Scene());
            d = Math.Clamp(d, -c, c);
            if (_sceneN < ScenePairs) _sceneN++;
            _sceneSq += (d * d - _sceneSq) / _sceneN;
        }

        // ---- the window: readings at the limit in force since it settled ----

        /// <summary>The mean of the readings covering the last seconds (a reading covers the second before it).</summary>
        private double MeanLast(double now, double seconds)
        {
            double total = 0;
            int n = 0;
            foreach (var (t, f) in _window)
            {
                if (t >= now - seconds + 1.0 - 1e-9)
                {
                    total += f;
                    n++;
                }
            }
            return n > 0 ? total / n : double.NaN;
        }

        /// <summary>Seconds of frames the window covers.</summary>
        private double Span(double now) => _window.Count > 0 ? now - _window[0].T + 1.0 : 0.0;

        // ---- slopes ----

        /// <summary>A slope only from two means further apart than the spread, and not both in the band (a frame limit may hold both).</summary>
        private void Learn(int lo, int hi, double rateLo, double rateHi, double now, double t, double b)
        {
            if (hi <= lo) return;
            if (Math.Abs(rateHi - rateLo) <= Beyond(Math.Max(rateLo, rateHi))) return;
            if (Math.Abs(rateLo - t) <= b && Math.Abs(rateHi - t) <= b) return;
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

        private static double Prior(double fps, int limit) => Math.Max(MinSlope, PriorShare * fps / Math.Max(limit - PriorOffset, 1.0));

        // ---- entry ----

        /// <summary>
        /// The next limit. now: seconds on the caller's clock; current: the limit in force; floor and ceiling bound it. A
        /// current the rule did not return (the caller or the user moved it) drops the move being judged. frameLimit: the
        /// player's frame rate limit in force (0: none or unknown); at or under the target + the band it answers whether the
        /// rate may be held there, so trials and the GPU route may run. The limit may not act on the game at all, so a
        /// surplus that shows is still lowered for. Within ResponseSeconds of the rule's own move the limit holds and the
        /// reading is not used.
        /// </summary>
        internal int Next(double now, int current, int targetFps, DynamicSample sample, int floor, int ceiling, int frameLimit = 0)
        {
            _frameLimit = frameLimit;
            _now = now;
            _gpu = sample.GpuPercent;
            // Every reading counts toward the GPU being clearly busy, the ones taken while a move is judged too: a
            // loading screen's end may come then.
            if (sample.GpuPercent is double gpuRead && gpuRead >= IdleGpuPercent)
            {
                if (double.IsNaN(_busySince)) _busySince = now;
                if ((gpuRead >= BusyGpuPercent || now - _busySince >= BusySeconds) && HasPlateau && _plateauIdle) _idleOut = true;
            }
            else _busySince = double.NaN;
            if (ceiling < floor) ceiling = floor;
            int limit = Math.Clamp(current, floor, ceiling);
            if (targetFps != _target)
            {
                ClearForTarget(targetFps);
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
            if (now - _movedAt < ResponseSeconds - 1e-9)
            {
                // The frame rate has not answered the rule's move yet: the reading still shows the old limit.
                _last = limit;
                return limit;
            }
            if (sample.Fps is not double fps || !(fps >= 0) || targetFps <= 0)
            {
                _last = limit;
                return limit;
            }
            double dt = double.IsNaN(_readAt) ? 0.0 : Math.Clamp(now - _readAt, 0.0, 2.0);
            _readAt = now;
            Spread(now, limit, fps);
            ForgetSlopes(now);
            _window.Add((now, fps));
            Gather(now, limit, fps);
            while (_window.Count > 0 && _window[0].T < now - WindowSeconds) _window.RemoveAt(0);
            SceneSpread(now, fps);
            _chain = false;
            _stepSlope = null;
            // A verdict may return a limit over a ceiling that dropped meanwhile.
            int next = Math.Clamp(Decide(now, limit, targetFps, fps, sample.GpuPercent, floor, ceiling, dt), floor, ceiling);
            _lastMean = _window.Count > 0 ? MeanLast(now, DecideSeconds) : fps;
            _lastFps = fps;
            _last = next;
            if (next != limit)
            {
                _inBandSince = double.NaN;
                _window.Clear();
                if (next > limit)
                {
                    _raisedAt = now;
                    _lastLower = null;
                }
                _movedAt = now;
            }
            return next;
        }

        /// <summary>
        /// A new target: what was learned about limits no longer holds; slopes and the spreads still do. A lower target
        /// carries the rate last held at this limit as a surplus over it, known before any reading at the new one.
        /// </summary>
        private void ClearForTarget(int target)
        {
            if (_target > 0 && target < _target && _pending == null && _last is int last && !double.IsNaN(_lastMean))
            {
                _carryLimit = last; _carryRate = _lastMean;
            }
            else
            {
                _carryLimit = 0; _carryRate = double.NaN;
            }
            _pending = null; _waits.Clear(); _mark = null; _origin = null; _dropped = null;
            _inBandSince = double.NaN; _raisedAt = double.NegativeInfinity;
            _shortSince = double.NaN; _lastMean = double.NaN; _lastFps = double.NaN;
            DropPlateau();
            _candidate = null; _means.Clear();
            _window.Clear();
        }

        private void Moved()
        {
            _pending = null; _origin = null; _dropped = null;
            _inBandSince = double.NaN; _shortSince = double.NaN;
            _carryLimit = 0; _carryRate = double.NaN;
            _window.Clear();
        }

        // ---- decisions ----

        private int Decide(double now, int limit, double t, double fps, double? gpu, int floor, int ceiling, double dt)
        {
            double b = Band(t);
            // A lower target's carried surplus: only at the first reading after the change, at the limit it was seen at.
            double carry = _carryLimit == limit ? _carryRate : double.NaN;
            _carryLimit = 0; _carryRate = double.NaN;
            double fs = FarShare();

            // 1. The move being judged: the mean of the readings after it against the mean it was made on.
            if (_pending != null)
            {
                Move m = _pending;
                m.Sum += fps; m.Count++;
                if (double.IsNaN(m.First)) m.First = now;
                double after = m.Sum / m.Count;
                if (now - m.First + 1.0 < Need(1.0, JudgeSeconds) - 1e-9 && !Early(m, after, fs))
                    return limit;
                _pending = null;
                if (Verdict(m, now, t, b, after, gpu) is int back) return back;
            }

            double ds = Need(1.0 + RunSeconds, DecideSeconds);
            double x = MeanLast(now, ds);
            double span = Span(now);
            bool full = span >= ds - 1e-9;
            double xl = MeanLast(now, LongSeconds);
            bool longFull = span >= LongSeconds - 1e-9;

            // The GPU clearly busy (see BusyGpuPercent) ends a plateau formed with it idle: watts may buy frames again.
            // The watts taken under that plateau on the idle GPU's word come back at once (after a loading screen, the
            // scene that follows may need all of them, and from a low limit a raise of a watt or two may show nothing).
            if (HasPlateau && _plateauIdle && _idleOut)
            {
                int idleLimit = _plateauLimit;
                DropPlateau();
                if (limit < idleLimit)
                {
                    _inBandSince = double.NaN;
                    return Math.Min(idleLimit, ceiling);
                }
            }

            // 2. A mark holds only in the conditions it was made in.
            if (_mark != null) Conditions(now, limit, t, b, x, gpu, dt);
            // Both means far over the plateau's best one: another scene (a loading screen ended), and the plateau goes.
            // Not while a plateau formed with the GPU idle holds it idle: there a swing is all frame rate shows.
            if (HasPlateau && longFull && Math.Min(x, xl) > _plateauRate * (1 + PlateauUpFars * fs) && !IdleHold) DropPlateau();
            // The ten-second mean in the target's band at the plateau's limit or above: the target was within reach, and
            // the plateau goes at once. It stays a candidate: one more failed verdict not clearly over its mean brings it
            // back.
            if (HasPlateau && limit >= _plateauLimit && longFull && xl >= t - b)
            {
                _candidate = new Candidate(_plateauLimit, _plateauRate, now, true);
                DropPlateau();
            }
            // At the ceiling and still short on the ten-second mean: the climb failed, and that is the plateau at once.
            if (limit >= ceiling && longFull && now - _changedAt >= LongSeconds && xl < t - b && !HasPlateau)
                CeilingPlateau(now, limit, xl);
            if (x >= t - b) _dropped = null;

            double work = Working(t, b, x);
            _work = work;
            double bw = Band(work);
            bool farUnder = fps < work * (1 - fs);
            bool farOver = fps > t * (1 + fs);
            bool shortUnder = full && x < work - ShortBand(work);
            // The long mean only confirms what the short one shows: a mean still holding a dip that has ended does not move the limit.
            bool longUnder = longFull && xl < work - LongBand(work) && x < work - bw;
            bool shortOver = full && x > t + ShortBand(t);
            bool longOver = longFull && xl > t + LongBand(t) && x > t + b;
            bool under = farUnder || shortUnder || longUnder;
            // A plateau that holds the ten-second mean under the band is retried on a back-off: a plateau formed under
            // the knee, or brought back by one noisy verdict, would otherwise hold the limit there for good.
            if (!under && PlateauOn(t, b) && longFull && xl < t - b && now >= _plateauRetryAt && limit < ceiling
                && (_mark == null || _mark.Asleep))
            {
                _plateauWait = Math.Min(2 * _plateauWait, PlateauRetryMaxSeconds);
                _plateauRetryAt = now + _plateauWait;
                _inBandSince = double.NaN;
                int up = Math.Min(limit + ProbeStep, ceiling);
                _pending = new Move(Kind.Probe, limit, up, xl) { Retry = true };
                return up;
            }
            if (under && PlateauOn(t, b) && limit >= _plateauLimit)
            {
                // Out of reach at the plateau's limit or over it: a raise only for a ten-second mean clearly under the
                // best one, not for a swing or a far reading; the plateau then goes. A plateau formed with the GPU idle
                // holds while the GPU stays idle: a mean under its best one is the scene's.
                if (longFull && xl < _plateauRate - PlateauDrop() && !IdleHold) DropPlateau();
                else under = false;
            }
            bool over = !under && (farOver || shortOver || longOver);
            double v = farUnder || farOver ? fps : shortUnder || shortOver ? x : xl;
            bool carried = !double.IsNaN(carry);

            // 3. The end of a shortfall closes the origin's.
            if (under)
            {
                if (double.IsNaN(_shortSince)) _shortSince = now;
            }
            else if (!double.IsNaN(_shortSince) && (full || over))
            {
                if (_origin != null && double.IsNaN(_origin.Length)) _origin.Length = now - _shortSince;
                _shortSince = double.NaN;
            }

            // 4. Under the band: raise.
            if (under)
            {
                _inBandSince = double.NaN;
                return Raise(now, limit, t, work, v, gpu, ceiling);
            }

            // 5. Over the band: lower on the surplus (at the first reading after a lower target too).
            if (over || (carried && fps > t + b))
            {
                _inBandSince = double.NaN;
                return LowerOnSurplus(now, limit, t, b, v, floor, carried);
            }

            // 6. In the band, once the window is full. A kept trial's verdict is itself the window for the next one, and
            // a lower target's carried surplus acts at once.
            bool carriedSurplus = carried && carry > t + b;
            if (!full && !_chain && !carriedSurplus) return limit;
            if (work < t && x > work + bw)
            {
                // More than the game gave where watts stopped helping: no trial until what it gives is known again.
                _inBandSince = double.NaN;
                return limit;
            }
            if (double.IsNaN(_inBandSince)) _inBandSince = _chain ? now - QuietSeconds * Factor : now;
            if (_mark != null && !_mark.Asleep && work < t && now >= _mark.RetryAt && limit < ceiling) return Probe(now, limit, x, gpu, ceiling);
            int n;
            if (carriedSurplus)
            {
                // The rate held under the higher target is a surplus over this one: lowered for at once, as a seen one.
                n = SurplusStep(carry, t, limit);
                _est = carry;
            }
            else n = Room(now, limit, t, x, gpu);
            if (n <= 0 || limit <= floor) return limit;
            int to = Allowed(now, limit, Math.Max(limit - n, floor), _est, t, b);
            if (to >= limit) return limit;
            _pending = new Move(Kind.Trial, limit, to, x) { Est = _est, GpuStep = limit - to > 1 && !carriedSurplus, Carried = carriedSurplus };
            _lastLower = _stepSlope is double slope ? (limit, to, _est, slope) : null;
            return to;
        }

        /// <summary>
        /// A verdict before its mean is complete: only when the mean after is far from the one before, and only in the
        /// direction the move can explain (a raise cannot lower the rate, nor a lowering raise it; a far reading the other
        /// way is the scene's). Never for an undo, nor for a lowering on the surplus: it was sized to land at the
        /// target, and one far reading after it is as likely the scene's swing (a one-watt trial still goes back on one:
        /// under the knee a watt is a far fall).
        /// </summary>
        private bool Early(Move m, double after, double fs)
        {
            if (!(Math.Abs(after - m.Before) > fs * m.Before)) return false;
            if (m.Kind == Kind.Undo || m.Kind == Kind.Lower) return false;
            if (m.Kind == Kind.Raise || m.Kind == Kind.Probe) return after > m.Before;
            return after < m.Before;
        }

        /// <summary>
        /// What a raise or retry is judged against: the long mean at the limit it leaves, not the reading or short mean
        /// that set it off (in a swinging scene that is low by selection, and the return to the mean would pass for a
        /// gain). A window under MinBeforeSeconds (the first reading after a move) says too little to stand for the
        /// limit, and a window that spans a change of conditions mixes two scenes: then the trigger.
        /// </summary>
        private double BeforeMean(double now, double v)
        {
            if (Span(now) < MinBeforeSeconds - 1e-9) return v;
            if (now - _changedAt < LongSeconds) return v;
            return MeanLast(now, LongSeconds);
        }

        /// <summary>The gain a raise's mean must show: GainSigmas × the scene's spread, at least the band.</summary>
        private double GainNeed(double rate) => Math.Max(Band(rate), GainSigmas * Scene() * rate);

        /// <summary>A move's verdict on the mean after it: the limit to go back to, or null to go on deciding.</summary>
        private int? Verdict(Move m, double now, double t, double b, double after, double? gpu)
        {
            if (m.Kind == Kind.Undo)
            {
                Learn(m.To, m.From, after, m.Before, now, t, b);
                bool here = _mark != null && _mark.Limit == m.To;
                // A raise put down only against the long mean, and back down the rate falls clearly, to where it set the
                // raise off: the watts gave those frames (a real change, not a dip that ended). Back up; the mark goes.
                if (m.Doubt && after < m.Before - Band(m.Before) && after <= m.Trig + Band(m.Trig) && after < t - b)
                {
                    if (here) _mark = null;
                    _dropped = null;
                    return m.From;
                }
                // A retry that reached the band (or gained and was put down to the scene) and falls back by a band when
                // undone: the watts gave those frames, and the mark goes.
                if (m.Reached && here && after < m.Before - Band(m.Before)) _mark = null;
                // Otherwise clearly less back down means the watts did give frames: the mark that undo left is wrong. A
                // fall that stays in the mark's own conditions is the scene's; otherwise the mark is kept aside, as for a
                // change.
                else if (here && after < m.Before - 2 * Band(m.Before) && Differs(_mark!, after, gpu, false)) DropMark();
                return null;
            }
            if (m.Retry)
            {
                // A plateau's retry: the band met over it ends the plateau, which stays a kept candidate; short of the
                // band, back down, with nothing learnt.
                if (after >= t - b)
                {
                    if (HasPlateau)
                    {
                        _candidate = new Candidate(_plateauLimit, _plateauRate, now, true);
                        DropPlateau();
                    }
                    return null;
                }
                // Over a plateau formed with the GPU idle, a clear gain says the watts bought frames after all: it was
                // formed under the knee (the GPU idles there too when the CPU is short of watts), and it goes. The gain
                // is on the higher of its mean and the mean the retry left: a retry from a swing's top shows the swing.
                if (HasPlateau && _plateauIdle && after >= Math.Max(m.Before, _plateauRate) + IdleRetryGains * GainNeed(_plateauRate))
                {
                    DropPlateau();
                    return null;
                }
                _pending = new Move(Kind.Undo, m.To, m.From, after);
                return m.From;
            }
            if (m.Kind == Kind.Raise || m.Kind == Kind.Probe)
            {
                Learn(m.From, m.To, m.Before, after, now, t, b);
                // The conditions changed under a retry (a loading screen ended): it says nothing about the mark, which
                // goes, and the retry stands.
                if (m.Kind == Kind.Probe && _mark != null && Differs(_mark, after, gpu, false))
                {
                    bool scene = GpuOff(_mark, gpu);
                    DropMark();
                    Changed(scene);
                }
                Mark? was = _dropped;
                _dropped = null;
                // The gain must be more than the scene's spread: in a swinging scene a dip's end looks like a gain of a band.
                bool gained = after - m.Before >= GainNeed(m.Before);
                // More watts gave clearly more than the plateau's best mean: the plateau was wrong.
                if (gained && HasPlateau && after >= _plateauRate + GainNeed(_plateauRate)) DropPlateau();
                if (m.Kind == Kind.Probe && _mark != null)
                {
                    // Watts must lift the rate past what the game gave at the mark, or to the target. What it gave
                    // just before the retry counts when that is less: a rate remembered too high would turn down
                    // every retry.
                    double held = Math.Min(_mark.Rate, m.Before);
                    gained = gained && after >= Math.Min(t - b, held + GainNeed(held));
                }
                else if (m.Aim < t && after >= m.Aim - Band(m.Aim))
                {
                    gained = true; // back to what the game gives at the mark: the watts were needed
                }
                // Back in the conditions of the mark (a retry's, or the one the shortfall dropped): the dip ended by
                // itself or nothing changed, not the watts.
                Mark? about = m.Kind == Kind.Probe ? _mark : was;
                bool same = about != null && !Differs(about, after, gpu, false);
                // Judged against the long mean, a raise's gain is not a dip ending by itself: the conditions do not
                // overrule it.
                if (same && gained && m.Kind == Kind.Raise && m.Before != m.Trig) same = false;
                bool overruled = same && gained && m.Kind == Kind.Probe;
                if (same) gained = false;
                // Deep under the target with the GPU busy or unread, "no gain" is not believed: readings that low are
                // too coarse to tell, and a mark there would leave the game crawling. The raise stands, whatever the
                // conditions say.
                if (!gained && m.Kind == Kind.Raise && after < t * DeepUnder && !(gpu is double load && load < GpuBusyPercent))
                {
                    gained = true;
                    same = false;
                }
                if (!gained && (after < t - b || same))
                {
                    NoGain(m, after, gpu, now, was, t);
                    _pending = new Move(Kind.Undo, m.To, m.From, after)
                    {
                        Reached = (m.Kind == Kind.Probe && after >= t - b) || overruled,
                        Doubt = m.Kind == Kind.Raise && m.Trig < m.Before && after - m.Trig >= Band(m.Trig),
                        Trig = m.Trig,
                    };
                    return m.From;
                }
                if (m.Kind == Kind.Probe) _mark = null;
                // A raise from a limit the rule lowered to, kept by its verdict, undoes that lowering: trying it again
                // waits, doubling. (Not at the launch: a raise that is undone says nothing against the lower limit.)
                if (m.Kind == Kind.Raise && _waits.TryGetValue(m.From, out Wait? left))
                {
                    left.Fell = m.Trig;
                    Lengthen(left, now);
                }
                return null;
            }
            double work = Working(t, b, after);
            Learn(m.To, m.From, after, m.Before, now, t, b);
            // Under a plateau formed with the GPU idle, a trial goes back only for a loss a raise would need to count as
            // a gain, on the lower of the rate worked to and the mean it was made on: the watts it takes back were not
            // shown to buy anything, and a trial made in a swing's trough is not held to the plateau's best mean.
            double lose = KeepShare * LongBand(work);
            double keep = work;
            if (m.Kind == Kind.Trial && IdleHold)
            {
                lose = Math.Max(lose, GainNeed(work));
                keep = Math.Min(work, m.Before);
            }
            if (after < keep - lose)
            {
                GiveBack(m, after, now);
                return m.From;
            }
            if (_waits.TryGetValue(m.To, out Wait? kept))
            {
                kept.Rate = Math.Max(m.Est, m.Before); kept.Fell = after; kept.Failed = false;
            }
            else _waits[m.To] = new Wait { Until = now, Length = 0, Rate = Math.Max(m.Est, m.Before), Fell = after, Failed = false };
            // A kept trial or lowering in the band lets the next one follow at once: the verdict's readings are its window.
            if ((m.Kind == Kind.Trial || m.Kind == Kind.Lower || m.Carried) && after <= t + b) _chain = true;
            if (_origin != null)
            {
                if (m.To == _origin.Limit && after <= t + b) MarkOrigin(now);
                else if (m.To < _origin.Limit) _origin = null;
            }
            return null;
        }

        // ---- marks ----

        /// <summary>
        /// The reading is out of the mark's conditions: the frame rate beyond max(CondShare, twice the band's share) of the
        /// rates seen there, or the GPU load beyond GpuOffPoints of the loads seen there (both known); far: FarFactor ×.
        /// </summary>
        private bool Differs(Mark mk, double fps, double? gpu, bool far)
        {
            double f = far ? FarFactor : 1.0;
            double k = f * Math.Max(CondShare, 2 * Share());
            if (fps < mk.Lo * (1 - k) || fps > mk.Hi * (1 + k)) return true;
            double g = f * GpuOffPoints;
            return gpu is double load && mk.GpuLo is double lo && (load < lo - g || load > mk.GpuHi!.Value + g);
        }

        /// <summary>
        /// A mark holds only in its conditions. Asleep, it wakes for a shortfall in them and is forgotten after
        /// AsleepSeconds. Awake, readings out of them for RunSeconds (far out: at once) drop it; the rate back in the band
        /// for RunSeconds puts it to sleep; in between, what the game gives there follows the readings.
        /// </summary>
        private void Conditions(double now, int limit, double t, double b, double x, double? gpu, double dt)
        {
            Mark mk = _mark!;
            if (mk.Asleep)
            {
                if (now - mk.AsleepAt >= AsleepSeconds)
                {
                    _mark = null;
                    return;
                }
                if (!(x < t - b))
                {
                    mk.OffSince = double.NaN;
                    return;
                }
                if (!Differs(mk, x, gpu, false))
                {
                    // A new shortfall in the mark's conditions: it holds raises back again, on its retry clock.
                    mk.Asleep = false; mk.OffSince = double.NaN; mk.BackSince = double.NaN;
                    mk.RetryAt = now + mk.Wait;
                    return;
                }
            }
            if (Differs(mk, x, gpu, true))
            {
                // Far out: a change of scene, unless the game still gives about the plateau's best mean, or the plateau
                // was formed with the GPU idle and it still is (a swing then, not another scene).
                bool scene = GpuOff(mk, gpu) || (!IdleHold && (!HasPlateau || x < _plateauRate * (1 - FarShare())));
                DropMark();
                Changed(scene);
                return;
            }
            if (Differs(mk, x, gpu, false))
            {
                if (double.IsNaN(mk.OffSince)) mk.OffSince = now;
                else if (now - mk.OffSince >= RunSeconds)
                {
                    // Out of the mark's frame rates for a second is a swing; out of its GPU loads, another scene.
                    bool scene = GpuOff(mk, gpu);
                    DropMark();
                    Changed(scene);
                    return;
                }
            }
            else mk.OffSince = double.NaN;
            if (mk.Asleep) return;
            if (x >= t - b)
            {
                if (double.IsNaN(mk.BackSince)) mk.BackSince = now;
                else if (now - mk.BackSince >= RunSeconds)
                {
                    mk.Asleep = true; mk.AsleepAt = now; mk.BackSince = double.NaN; mk.OffSince = double.NaN;
                }
                return;
            }
            mk.BackSince = double.NaN;
            if (limit >= mk.Limit && x >= mk.Rate - Band(mk.Rate))
                mk.Rate += Math.Min(1.0, dt / RateSeconds) * (x - mk.Rate);
        }

        /// <summary>
        /// The conditions changed: slopes seen in the old ones (a loading screen's flat one) say nothing about the new, and
        /// for a long window from now its mean spans two scenes. A change of scene ends the plateau; a mark lost to a
        /// swing does not.
        /// </summary>
        private void Changed(bool scene)
        {
            _slopes.Clear();
            _changedAt = _now;
            if (scene)
            {
                DropPlateau();
                _candidate = null; _means.Clear();
            }
        }

        /// <summary>The GPU load is beyond GpuOffPoints of the loads seen at the mark (both known).</summary>
        private static bool GpuOff(Mark mk, double? gpu) =>
            gpu is double load && mk.GpuLo is double lo && (load < lo - GpuOffPoints || load > mk.GpuHi!.Value + GpuOffPoints);

        // ---- the plateau ----

        private bool HasPlateau => !double.IsNaN(_plateauRate);

        /// <summary>A plateau holds raises back while its best mean is short of the target.</summary>
        private bool PlateauOn(double t, double b) => HasPlateau && _plateauRate < t - b;

        private void DropPlateau()
        {
            _plateauLimit = 0; _plateauRate = double.NaN; _plateauIdle = false; _idleOut = false;
        }

        /// <summary>A GPU reading under IdleGpuPercent (unknown is not idle).</summary>
        private static bool Idle(double? gpu) => gpu is double load && load < IdleGpuPercent;

        /// <summary>A plateau formed with the GPU idle, and the GPU not clearly busy since: frame rate alone does not end it.</summary>
        private bool IdleHold => HasPlateau && _plateauIdle && !_idleOut;

        /// <summary>How far under the best mean the ten-second mean must be for a raise from the plateau's limit or over it.</summary>
        private double PlateauDrop() => Math.Min(PlateauDropSigmas * Beyond(_plateauRate), FarShare() * _plateauRate);

        /// <summary>
        /// A raise from limit gained nothing against the long mean there: limit is enough for now. The plateau keeps the
        /// best mean seen and the lowest limit that gave it.
        /// </summary>
        private void Plateau(int limit, double rate)
        {
            if (HasPlateau)
            {
                _plateauRate = Math.Max(_plateauRate, rate);
                if (limit < _plateauLimit) _plateauLimit = limit;
            }
            else
            {
                _plateauLimit = limit; _plateauRate = rate; _plateauIdle = Idle(_gpu); _idleOut = false;
                RetryLater(_now);
            }
        }

        /// <summary>A plateau that forms (or comes back) waits PlateauRetrySeconds for its first retry.</summary>
        private void RetryLater(double now)
        {
            _plateauWait = PlateauRetrySeconds; _plateauRetryAt = now + PlateauRetrySeconds;
        }

        /// <summary>A raise or retry that gained nothing against the steady mean it left, and did not clearly lose either.</summary>
        private bool FlatVerdict(Move m, double after) =>
            m.Steady && after >= m.Before - Beyond(m.Before) && after - m.Before < PlateauGainShare * GainNeed(m.Before);

        /// <summary>
        /// With no plateau and the GPU idle on the move and after it, a raise or retry from a steady mean that gained
        /// nothing fails whatever it lost: a CPU-bound game's swing after it is not a heavier scene the GPU holds back.
        /// </summary>
        private bool IdleFlat(Move m, double after) =>
            !HasPlateau && Idle(m.Gpu) && Idle(_gpu) && m.Steady && after - m.Before < PlateauGainShare * GainNeed(m.Before);

        /// <summary>
        /// A failed verdict. With a plateau, a raise's adds to it. Without, it makes one only if it agrees with the
        /// candidate (or is not clearly over a kept one), or at once with the GPU idle on the move and after it; a
        /// raise's that does not becomes the candidate.
        /// </summary>
        private void Failed(Move m, double now)
        {
            if (!HasPlateau && Idle(m.Gpu) && Idle(_gpu))
            {
                // The game is not waiting on the GPU: one verdict is enough. A second would take a minute or two of
                // raises on swings, each standing on a lucky reading, and a CPU-bound game swings as much as any.
                Plateau(m.From, m.Before);
                _candidate = null;
                return;
            }
            if (HasPlateau)
            {
                if (m.Kind == Kind.Raise) Plateau(m.From, m.Before);
                return;
            }
            if (_candidate is Candidate c && (c.Kept
                ? m.Before <= c.Rate + GainNeed(c.Rate)
                : now - c.At <= PlateauConfirmSeconds && Math.Abs(m.Before - c.Rate) <= PlateauAgreeGains * GainNeed(c.Rate)))
            {
                _candidate = null;
                // A plateau a reach ended comes back as it was, at the lower of the two limits.
                if (c.Kept)
                {
                    _plateauLimit = Math.Min(m.From, c.Limit); _plateauRate = c.Rate; _plateauIdle = Idle(_gpu); _idleOut = false;
                    RetryLater(now);
                }
                else Plateau(Math.Min(m.From, c.Limit), Math.Max(m.Before, c.Rate));
                return;
            }
            if (m.Kind == Kind.Raise) _candidate = new Candidate(m.From, m.Before, now, false);
        }

        /// <summary>
        /// The ceiling's ten-second mean xl is short of the target: the plateau is that mean, at the lowest limit whose
        /// mean over the last MeansSeconds (MeanReadings readings at least) came within the scene's spread of it.
        /// </summary>
        private void CeilingPlateau(double now, int limit, double xl)
        {
            double least = xl - Beyond(xl);
            int low = limit;
            foreach (var (l, m) in _means)
                if (now - m.At <= MeansSeconds && m.Count >= MeanReadings && m.Sum / m.Count >= least && l < low) low = l;
            _plateauLimit = low; _plateauRate = xl; _candidate = null; _plateauIdle = Idle(_gpu); _idleOut = false;
            RetryLater(now);
        }

        /// <summary>Every reading at a settled limit (out of a change's long window) goes into that limit's mean.</summary>
        private void Gather(double now, int limit, double fps)
        {
            if (now - _changedAt < LongSeconds) return;
            if (!_means.TryGetValue(limit, out var m) || now - m.At > MeansSeconds) m = (0, 0, now);
            _means[limit] = (m.Sum + fps, m.Count + 1, now);
        }

        /// <summary>Other conditions: the shortfall is a new one. The mark is kept aside to judge the raise that follows.</summary>
        private void DropMark()
        {
            _dropped = _mark;
            _dropped!.OffSince = double.NaN; _dropped.BackSince = double.NaN;
            _mark = null;
        }

        /// <summary>
        /// The rate the rule works to: out of reach, the plateau's best mean (or what the game gives at an awake mark,
        /// when that is less); else what the game gives at an awake mark while that is short of the target; else the target.
        /// </summary>
        private double Working(double t, double b, double x)
        {
            if (PlateauOn(t, b))
            {
                if (_mark != null && !_mark.Asleep && _mark.Rate < _plateauRate && x < t - b) return _mark.Rate;
                return _plateauRate;
            }
            if (_mark != null && !_mark.Asleep && _mark.Rate < t - b && x < t - b) return _mark.Rate;
            return t;
        }

        /// <summary>
        /// May the rate be held at the target by a frame limit, so that a surplus would not show? Known when the player's
        /// limit is at or under the target + the band. Otherwise judged on means (a game's own limiter is invisible): ten
        /// seconds of readings at this limit (a kept trial's or lowering's verdict stands for them), and their mean no more
        /// than the target + the band and at least the target − HeldAtBand × the band (out of reach: the rate worked to,
        /// less its long band). Single readings over the band in a swinging scene do not count against it.
        /// </summary>
        private bool Held(double now, double t, double b)
        {
            if (_frameLimit > 0 && _frameLimit <= t + b) return true;
            if (!_chain && Span(now) < LongSeconds - 1e-9) return false;
            double xl = MeanLast(now, LongSeconds);
            if (xl < (_work >= t ? t - HeldAtBand * b : _work - LongBand(_work))) return false;
            return !(xl > t + b);
        }

        /// <summary>
        /// Is there room to lower with no surplus in sight (the rate is in the band and looks held there by a frame
        /// limit)? Watts to try, 0: no. This is the one place that judges it. With the GPU under GpuBusyPercent, the rate
        /// it could give (mean × 100 ÷ GPU) is lowered for as a surplus would be: one watt within LastShare of the target,
        /// or once a GPU step of several watts was given back. With the GPU busy or unknown, one watt after QuietSeconds
        /// in the band. Never within QuietSeconds of a raise. Sets est, the rate the lowering is judged on.
        /// </summary>
        private int Room(double now, int limit, double t, double x, double? gpu)
        {
            _est = x;
            if (now - _raisedAt < QuietSeconds * Factor) return 0;
            if (!Held(now, t, Band(t))) return 0;
            // Over the plateau's limit: it gave the best mean, so the trial goes straight to it.
            if (PlateauOn(t, Band(t)) && limit > _plateauLimit) return Math.Min(limit - _plateauLimit, MaxStep);
            if (gpu is double g && g < GpuBusyPercent && g > 0)
            {
                double could = x * 100.0 / g;
                _est = could;
                if (could <= t * (1 + LastShare) || _gpuDoubt) return 1;
                return SurplusStep(could, t, limit);
            }
            if (now - _inBandSince >= QuietSeconds * Factor) return 1;
            return 0;
        }

        private int Raise(double now, int limit, double t, double work, double v, double? gpu, int ceiling)
        {
            if (limit >= ceiling)
            {
                // Nothing to raise: the ceiling is where watts stop, as a raise that gave nothing would show.
                if (_mark == null || _mark.Asleep) _mark = new Mark(limit, v, gpu, RetrySeconds * Factor, now);
                else if (_mark.Limit > limit) _mark.Limit = limit;
                _origin = null;
                return limit;
            }
            int top = ceiling;
            if (_mark != null && !_mark.Asleep)
            {
                Mark mk = _mark;
                if (limit >= mk.Limit)
                {
                    // In the conditions the mark was made in more watts gave nothing here: a retry on its clock.
                    if (now >= mk.RetryAt) return Probe(now, limit, v, gpu, ceiling);
                    return limit;
                }
                if (work < t) top = Math.Min(top, mk.Limit);
            }
            // Under a plateau formed with the GPU idle, its limit already gave the best mean: a raise goes no further.
            if (IdleHold && limit < _plateauLimit) top = Math.Min(top, _plateauLimit);
            if (top <= limit) return limit;
            var (slope, k) = SlopeNearLimit(limit, v);
            int n = (int)Math.Ceiling((work - v) / slope);
            int cap = k == 0 ? 2 : k == 1 ? 4 : MaxStep;
            // With the GPU idle a step past the knee buys nothing: no more than a retry's.
            if (Idle(gpu)) cap = Math.Min(cap, ProbeStep);
            // A slope seen here that is close to flat says more watts gave next to nothing: no big step on its word.
            if (k > 0 && slope < FlatShare * Prior(v, limit)) cap = ProbeStep;
            // Within LastShare of the rate worked to, one watt: on the steep part of the curve a watt is a band or more.
            if (v >= work * (1 - LastShare)) cap = 1;
            n = Math.Clamp(n, 1, cap);
            int to = Math.Min(limit + n, top);
            if (_origin == null || !double.IsNaN(_origin.Length)) _origin = new Origin { Limit = limit, Fps = v, Gpu = gpu };
            // The lowering to this limit waits longer only if the verdict keeps the raise (see Verdict).
            double before = BeforeMean(now, v);
            // The long mean at the old limit is one scene only when the trigger and the latest reading agree with it.
            bool steady = Math.Abs(v - before) <= Beyond(before) && Math.Abs(_lastFps - before) <= before * FarShare();
            _pending = new Move(Kind.Raise, limit, to, before, work, gpu) { Trig = v, Steady = steady };
            return to;
        }

        private int Probe(double now, int limit, double v, double? gpu, int ceiling)
        {
            Mark mk = _mark!;
            mk.RetryAt = now + mk.Wait; // in case the verdict is dropped
            int to = Math.Min(limit + ProbeStep, ceiling);
            // A retry that gains is not trusted for long either: trials coming back here in the band mark it again.
            if (_origin == null || !double.IsNaN(_origin.Length)) _origin = new Origin { Limit = limit, Fps = v, Gpu = gpu };
            double before = BeforeMean(now, v);
            bool steady = Math.Abs(v - before) <= Beyond(before) && Math.Abs(_lastFps - before) <= before * FarShare();
            _pending = new Move(Kind.Probe, limit, to, before, 0, gpu) { Trig = v, Steady = steady };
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

        /// <summary>
        /// Watts to lower for a rate (seen, or what the GPU could give) over the target: the whole surplus over the prior
        /// slope, rounded down, so the rate foretold stays at or over the target and one step lands near it (from 17 fps
        /// over 40 at 11 W in Haste, 9 W). Twice that when the last lowering, to this limit, lost under GrowShare of what
        /// its slope foretold: a flat top. Single watts within LastShare. Sets the slope the step was sized on.
        /// </summary>
        private int SurplusStep(double rate, double t, int limit)
        {
            if (rate <= t * (1 + LastShare)) return 1;
            double slope = Prior(rate, limit);
            int n = (int)Math.Floor((rate - t) / slope);
            if (_lastLower is { } last && last.To == limit && last.Rate - rate < GrowShare * (last.From - last.To) * last.Slope) n *= 2;
            _stepSlope = slope;
            return Math.Clamp(n, 1, MaxStep);
        }

        private int LowerOnSurplus(double now, int limit, double t, double b, double v, int floor, bool carried)
        {
            if (limit <= floor) return limit;
            int n = SurplusStep(v, t, limit);
            int to = Allowed(now, limit, Math.Max(limit - n, floor), v, t, b);
            if (to >= limit) return limit;
            if (_mark != null && to < _mark.Limit) _mark = null;
            _pending = new Move(Kind.Lower, limit, to, v) { Carried = carried };
            _lastLower = _stepSlope is double slope ? (limit, to, v, slope) : null;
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

        private void GiveBack(Move m, double after, double now)
        {
            if (m.GpuStep) _gpuDoubt = true;
            _origin = null;
            if (!_waits.TryGetValue(m.To, out Wait? w))
            {
                w = new Wait();
                _waits[m.To] = w;
            }
            w.Rate = Math.Max(m.Est, m.Before); w.Fell = after; w.Failed = true;
            Lengthen(w, now);
        }

        /// <summary>
        /// The longest a retry wait at this mark may grow to. Far under the target (DeepWaitShare) retries stay frequent:
        /// a scene starved by something else (a loading screen) ends, and the limit must not be left low for minutes.
        /// </summary>
        private double WaitCap(Mark mk, double t)
        {
            if (mk.Rate < t * DeepWaitShare) return Math.Min(MaxWaitSeconds, Math.Max(DeepWaitSeconds * Factor, RetrySeconds * Factor));
            return MaxWaitSeconds;
        }

        private void NoGain(Move m, double after, double? gpu, double now, Mark? was, double t)
        {
            if (was != null && _mark == null && !Differs(was, after, gpu, false))
            {
                // Back in the conditions of the mark the shortfall dropped: it stands again with these added, and the
                // raise counts as a retry. Out of them, the shortfall is a new one and gets a new mark below.
                _mark = was;
                was.Limit = Math.Min(was.Limit, m.From);
                was.Seen(after, gpu);
                was.Wait = Math.Min(was.Wait * 2, WaitCap(was, t));
                was.RetryAt = now + was.Wait;
                _origin = null;
                return;
            }
            Mark? mk = _mark;
            if (m.Kind == Kind.Probe)
            {
                if (FlatVerdict(m, after) || IdleFlat(m, after)) Failed(m, now);
                if (mk == null) return;
                mk.Wait = Math.Min(mk.Wait * 2, WaitCap(mk, t));
                mk.RetryAt = now + mk.Wait;
                if (m.From < mk.Limit) mk.Limit = m.From;
                mk.Seen(after, gpu);
                return;
            }
            double rate = (m.Before + after) / 2.0;
            // A raise that gained nothing counts toward a plateau; one that lost clearly is a heavier scene, not a plateau.
            if (m.Kind == Kind.Raise && (FlatVerdict(m, after) || IdleFlat(m, after))) Failed(m, now);
            if (mk != null && !mk.Asleep)
            {
                // A raise under the mark that gave nothing: the mark moves to where it started, with these conditions.
                mk.Limit = m.From;
                mk.Rate = Math.Max(mk.Rate, rate);
                mk.OffSince = double.NaN; mk.BackSince = double.NaN;
                mk.Seen(after, gpu);
            }
            else _mark = new Mark(m.From, rate, gpu, RetrySeconds * Factor, now) { Lo = after, Hi = after };
            _origin = null;
        }

        /// <summary>
        /// Trials came back to where a raise started with the rate in the band: the raise was for nothing. That limit is
        /// marked asleep, in the conditions of the dip the raise was made in, as a memory of it.
        /// </summary>
        private void MarkOrigin(double now)
        {
            Origin o = _origin!;
            _origin = null;
            Mark? mk = _mark;
            if (mk != null && !mk.Asleep)
            {
                mk.Limit = Math.Min(mk.Limit, o.Limit);
                return;
            }
            if (mk == null) mk = _mark = new Mark(o.Limit, o.Fps, o.Gpu, RetrySeconds * Factor, now);
            else
            {
                mk.Limit = Math.Min(mk.Limit, o.Limit);
                mk.Seen(o.Fps, o.Gpu);
            }
            mk.Asleep = true; mk.AsleepAt = now;
        }
    }
}
