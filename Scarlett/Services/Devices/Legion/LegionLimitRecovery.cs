using Scarlett.Services.Power;
using System;

// Pure: the firmware, the clock, the waits and the log are handed in, so the tests can drive every step (Scarlett.Tests/LegionLimitRecoveryTests.cs).
namespace Scarlett.Services.Devices
{
    /// <summary>What became of one limit handed to <see cref="LegionLimitRecovery.Put"/>.</summary>
    internal enum LimitOutcome
    {
        /// <summary>The firmware has the limit: read back, or already there on a check.</summary>
        Held,
        /// <summary>The firmware (the helper) didn't answer or refused a request: nothing is known, the next check tries again.</summary>
        NoAnswer,
        /// <summary>No limit is wanted any more (power given back, control lost): the flow stopped part-way.</summary>
        Superseded,
        /// <summary>
        /// The read-back differs and no recovery runs for it now (one ran less than a minute ago, the firmware's range isn't
        /// known, the reading is below the limit, a newer limit judges itself, or the firmware's range changed and the limit
        /// is to be fitted to it, <see cref="LimitResult.RangeMoved"/>): the next check writes again.
        /// </summary>
        Unsettled,
        /// <summary>The recovery ran out: the firmware doesn't take the limit, and Lenovo's own mode is in force meanwhile.</summary>
        NotApplied,
    }

    /// <summary>One outcome of <see cref="LegionLimitRecovery.Put"/>.</summary>
    /// <param name="Outcome">What became of the limit.</param>
    /// <param name="Target">
    /// The limit this outcome is about: the last one written in the call (a newer limit can be taken part-way), the one
    /// the recovery gave up on, or the one given when nothing was written.
    /// </param>
    /// <param name="Wrote">At least one "watts" request was sent.</param>
    /// <param name="Answered">The last "watts" request sent got an answer line (ok or error); false when none was sent.</param>
    /// <param name="Was">The mode before the first "watts" request of this call, from its answer.</param>
    /// <param name="OwnMode">That mode was one the recovery itself had set (its fallback mode), not the player's or Lenovo's.</param>
    /// <param name="EnteredCustom">
    /// Custom mode was entered anew (the firmware dropped the fan curve): in this call, or by the recovery earlier without
    /// a result that said so (an answer that was lost).
    /// </param>
    /// <param name="Full">Full fan speed from the read of a check that found the limit in place, else null.</param>
    /// <param name="Spl">The sustained limit last read.</param>
    /// <param name="Sppt">The slow boost limit last read.</param>
    /// <param name="Fppt">The fast boost limit last read.</param>
    /// <param name="FallbackMode">With NotApplied: Lenovo's mode in force (read back), or null when it couldn't be set.</param>
    /// <param name="Announce">With NotApplied: the first time in this episode, so the player is told once.</param>
    /// <param name="RangeMoved">
    /// With Unsettled: the firmware's range, read again, no longer holds the limit; the limit fitted to the new range is
    /// to be written at once, not judged against the old one.
    /// </param>
    internal readonly record struct LimitResult(
        LimitOutcome Outcome,
        int Target,
        bool Wrote,
        bool Answered,
        uint? Was,
        bool OwnMode,
        bool EnteredCustom,
        uint? Full,
        uint? Spl, uint? Sppt, uint? Fppt,
        uint? FallbackMode,
        bool Announce,
        bool RangeMoved);

    /// <summary>What LegionPower does with a result: kept here so the tests can check it.</summary>
    /// <param name="Applied">Count the limit as applied (PowerService.MarkApplied).</param>
    /// <param name="CheckFan">A check found the limit in place: compare full fan speed (LegionFirmware.CheckFullSpeed).</param>
    /// <param name="FanAgain">Custom mode was entered from another mode: the fan choice has to be written again.</param>
    /// <param name="FanWhy">Why, for the log.</param>
    /// <param name="ModeBefore">Lenovo's mode the player (or Lenovo) had before Scarlett switched to Custom, to remember; null for nothing.</param>
    /// <param name="Refused">Tell PowerService the limit is not applied.</param>
    /// <param name="Cleared">Tell PowerService the limit is applied (the notice goes).</param>
    /// <param name="Forget">The result is about a limit no longer wanted: reset the recovery and clear the notice.</param>
    /// <param name="Restricted">
    /// The firmware holds the limit somewhere else than its usual range would, because it narrowed the range by itself:
    /// tell PowerService (not a fault, and the notice stays).
    /// </param>
    internal readonly record struct LimitFollowUp(
        bool Applied,
        bool CheckFan,
        bool FanAgain,
        string FanWhy,
        uint? ModeBefore,
        bool Refused,
        bool Cleared,
        bool Forget,
        bool Restricted);

    /// <summary>
    /// Puts a power limit in force on a Legion Go and finds out whether the firmware really took it. After a resume from
    /// hibernate a Go 2's firmware was seen to keep reporting Custom mode while dropping every limit written (it read
    /// 35 / 37 / 45 W, the top of the Custom rows, with 7 W asked), so the read-back decides here: a limit that reads
    /// higher is read again after a second (the firmware can report old values for that long), written once more, and
    /// then Custom mode is left for one of Lenovo's own modes and entered again, which clears the same fault on Linux
    /// (panel-de-control PR #791, Go 2 83N0). Once per episode the helper is started again, for new firmware objects.
    /// If none of it works Lenovo's mode nearest at or below the limit stays in force (its own boosts, but not 35 W), and
    /// the recovery is tried again after 1, 5, then every 15 minutes, or at once when something changed
    /// (<see cref="Urgent"/>). That mode is chosen once per episode and stays: a limit changed meanwhile doesn't switch
    /// Lenovo's mode (players saw Balanced and Performance take turns as they moved the limit), it is tried at once
    /// instead, at most <see cref="ChangeRetries"/> times between two timed retries.
    /// Before a read-back is judged the firmware's range is read again (<c>rereadRange</c>): a Go 2 at about 20 % battery
    /// read 25 / 25 / 30 W for every limit, which is either its range narrowed by itself or a fault that leaving Custom
    /// mode doesn't clear. A limit outside a narrowed range is fitted to it and written again, not recovered.
    /// A limit that reads lower than asked, the same after two writes, is the firmware fitting it to its rows (the helper
    /// can lower the sustained limit to a boost row's maximum, and those ranges aren't known to Scarlett): taken as the
    /// most it allows, not as a fault. Without the firmware's range nothing is recovered, only written again.
    /// The limit can move while a recovery runs: every write takes the newest one (<c>newest</c>), and the recovery
    /// always finishes, so a moving limit neither starves it nor makes it start over.
    /// <see cref="Put"/> and the rest of the flow run on LegionLink's firmware queue; <see cref="Urgent"/>,
    /// <see cref="PowerSourceChanged"/>, <see cref="Reset"/>, <see cref="IsOwnMode"/> and the properties may be called
    /// from any thread: the state they share is kept under one lock, never held across a request or a wait.
    /// </summary>
    internal sealed class LegionLimitRecovery
    {
        /// <summary>At least this between two recoveries, so a limit that keeps moving can't make the device switch modes over and over.</summary>
        internal static readonly TimeSpan Spacing = TimeSpan.FromSeconds(60);
        /// <summary>A recovery cut short by silence may run again this soon: silence says nothing about the firmware.</summary>
        internal static readonly TimeSpan SilenceSpacing = TimeSpan.FromSeconds(15);
        /// <summary>The wait before trying again after the first, second, and third or later recovery that failed in a row.</summary>
        internal static readonly TimeSpan[] RetryAfter = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15) };
        /// <summary>A fallback mode that couldn't be set is tried again this often.</summary>
        internal static readonly TimeSpan FallbackRetry = TimeSpan.FromSeconds(10);
        /// <summary>The firmware's range is read again at most this often (<see cref="Reread"/>).</summary>
        internal static readonly TimeSpan RereadSpacing = TimeSpan.FromSeconds(10);
        /// <summary>A limit changed while not applied is tried no sooner than this after the last try.</summary>
        internal static readonly TimeSpan ChangeSpacing = TimeSpan.FromSeconds(10);
        /// <summary>At most this many tries for changed limits between two timed retries.</summary>
        internal const int ChangeRetries = 3;
        /// <summary>The firmware can report the old values for about a second after a write (GoPilot, ModeLimits.cs).</summary>
        internal const int SettleMs = 1000;
        /// <summary>Time spent in Lenovo's mode before Custom mode is entered again.</summary>
        internal const int ModeMs = 500;
        /// <summary>The read-backs after entering Custom mode again, each this long after the one before.</summary>
        internal static readonly int[] RereadMs = { 500, 1000 };
        /// <summary>A firmware "mode" event this soon after the recovery set that mode is its own echo.</summary>
        internal static readonly TimeSpan OwnModeWindow = TimeSpan.FromSeconds(10);
        /// <summary>
        /// Limits are asked for every 15 s while one is applied (PowerService, the backend's Enforce): a longer gap between
        /// two means the device slept.
        /// </summary>
        internal static readonly TimeSpan WakeGap = TimeSpan.FromSeconds(45);

        private readonly Func<string, string?> _call;
        private readonly Action<int> _wait;
        private readonly Func<DateTime> _now;
        private readonly Action<string> _log;

        private readonly object _gate = new();
        // Under _gate: read or changed from other threads too.
        private bool _notApplied;
        /// <summary>A recovery or a retry is under way (<see cref="Uncertain"/>).</summary>
        private bool _recovering;
        /// <summary>Lenovo's mode in force while not applied, read back; null when it isn't set.</summary>
        private uint? _fallbackMode;
        /// <summary>When a fallback mode was last asked for, taken or not.</summary>
        private DateTime _fallbackTriedAt;
        /// <summary>
        /// Lenovo's mode chosen at the first give-up of this episode: every later give-up puts it back, whatever limit is
        /// asked for by then, so a limit that moves doesn't switch modes.
        /// </summary>
        private uint? _episodeMode;
        /// <summary>The limit the last give-up was about, and when it happened: a different limit is tried at once.</summary>
        private int? _triedTarget;
        private DateTime _triedAt;
        /// <summary>Tries for changed limits since the last timed retry (or <see cref="Urgent"/>).</summary>
        private int _changeRetries;
        /// <summary>When the firmware's range was last read again.</summary>
        private DateTime _rereadAt;
        private int _failures;
        private bool _restarted;
        private DateTime _nextRecovery;
        private uint? _ownMode;
        private DateTime _ownModeAt;
        /// <summary>The firmware was last put in one of Lenovo's modes by the recovery (cleared by any write it answers).</summary>
        private bool _inOwnMode;
        /// <summary>The recovery left Custom mode and no Held result has said so yet: the fan choice is owed.</summary>
        private bool _leftCustom;
        /// <summary>The most the firmware allows for a limit here, as read twice (on this power source); null when not known.</summary>
        private uint? _ceiling;
        /// <summary>The ceiling last logged, so each value is logged once.</summary>
        private uint? _ceilingSaid;
        /// <summary>The unknown range was logged since the last limit that held.</summary>
        private bool _rangeUnknownSaid;
        // The firmware queue's only: the limits last read.
        private uint? _spl, _sppt, _fppt;

        /// <param name="call">One helper request, answered in its protocol ("ok …" / "error …"), or null for no answer.</param>
        /// <param name="wait">Wait this many milliseconds.</param>
        /// <param name="now">The time (UTC).</param>
        /// <param name="log">A line for the log.</param>
        internal LegionLimitRecovery(Func<string, string?> call, Action<int> wait, Func<DateTime> now, Action<string> log)
        {
            _call = call;
            _wait = wait;
            _now = now;
            _log = log;
        }

        /// <summary>The firmware doesn't take the limit and Scarlett is waiting to try again. Any thread.</summary>
        internal bool NotApplied { get { lock (_gate) return _notApplied; } }

        /// <summary>Lenovo's mode in force while <see cref="NotApplied"/>, or null when it couldn't be set. Any thread.</summary>
        internal uint? FallbackMode { get { lock (_gate) return _fallbackMode; } }

        /// <summary>
        /// The limit asked for is not what the chip runs at: whoever steers by it (a way that moves the limit by frame
        /// rate) should hold. True while <see cref="NotApplied"/> and while a recovery or a retry runs. Any thread.
        /// </summary>
        internal bool Uncertain { get { lock (_gate) return _notApplied || _recovering; } }

        /// <summary>What one call has seen, for its result.</summary>
        private sealed class Tally
        {
            internal bool Wrote, Answered, HasWas, OwnMode, EnteredCustom;
            internal uint? Was;
            internal int Target;
        }

        private enum Reentry { Held, Differs, NoAnswer, Superseded }

        /// <summary>
        /// Put <paramref name="target"/> W in force, or with <paramref name="verify"/> (the periodic check) only when the
        /// firmware no longer has it. <paramref name="fallback"/> is Lenovo's mode for it (to leave Custom mode for, and to
        /// stay in when the firmware doesn't take limits); the flow takes the one <paramref name="newest"/> gives, and within
        /// an episode the one chosen at its first give-up. <paramref name="rangeKnown"/>: the firmware's range was read, so a
        /// reading above the limit can't be the helper fitting it. <paramref name="newest"/> gives the limit wanted right
        /// now with its fallback mode (fitted to the range), or null when none is wanted any more: every write of a recovery
        /// takes it. <paramref name="restartHelper"/> starts the helper again (null where the firmware is reached another
        /// way). <paramref name="rereadRange"/> reads the firmware's range again (true when it differs from the one read
        /// before), after which <paramref name="newest"/> gives the limit fitted to the fresh range; null where it can't be
        /// read again. Runs on the firmware queue.
        /// </summary>
        internal LimitResult Put(int target, uint fallback, bool verify, bool rangeKnown, Func<(int Target, uint Fallback)?> newest, Func<bool>? restartHelper,
            Func<bool>? rereadRange = null)
        {
            var tally = new Tally { Target = target };
            bool notApplied;
            lock (_gate) notApplied = _notApplied;

            if (notApplied)
            {
                DateTime now = _now();
                bool due, change = false;
                DateTime timed;
                lock (_gate)
                {
                    timed = _nextRecovery;
                    // The timed retry; or a limit other than the one last tried, once the last try is ChangeSpacing behind
                    // and the budget for changes isn't spent.
                    due = now >= timed;
                    if (due) _changeRetries = 0;
                    else if (target != _triedTarget && now - _triedAt >= ChangeSpacing && _changeRetries < ChangeRetries)
                    {
                        due = change = true;
                        _changeRetries++;
                    }
                    if (due)
                    {
                        _nextRecovery = now + Spacing;
                        _recovering = true;
                    }
                }
                if (!due)
                {
                    Waiting(target, now);
                    return Result(LimitOutcome.NotApplied, tally);
                }
                if (change) _log($"the limit changed to {target} W while not applied: trying it now");
                try
                {
                    // The retry's limit fitted to the firmware's range as it is now.
                    Reread(rereadRange);
                    switch (Reenter(newest, tally).Outcome)
                    {
                        case Reentry.Held:
                            Recovered();
                            return Result(LimitOutcome.Held, tally);
                        case Reentry.NoAnswer:
                            return Silence(tally);
                        case Reentry.Superseded:
                            return Result(LimitOutcome.Superseded, tally);
                    }
                    // No limit wanted: the state stays as it is, the caller resets it.
                    if (newest() is not { } cur) return Result(LimitOutcome.Superseded, tally);
                    // Already said in this episode: not announced again. A try for a changed limit leaves the timed
                    // retry where it was.
                    GiveUp(cur, tally, change ? timed : null);
                    return Result(LimitOutcome.NotApplied, tally);
                }
                finally
                {
                    lock (_gate) _recovering = false;
                }
            }

            if (verify)
            {
                var state = ReadState();
                if (!state.Answered || state.Mode == null) return Result(LimitOutcome.NoAnswer, tally);
                if (state.Mode == LenovoFirmware.ModeCustom && state.Spl == Expected(target)) return Result(LimitOutcome.Held, tally, full: state.Full);
                _log($"the firmware no longer has Scarlett's limit (mode {state.Mode}, sustained limit {Text(state.Spl)}): writing {target} W again");
            }

            var first = Write(target, tally);
            if (!first.Ok) return Result(LimitOutcome.NoAnswer, tally);
            if (first.Held) return Result(LimitOutcome.Held, tally);

            // The read-back may only be late.
            if (newest() == null) return Result(LimitOutcome.Superseded, tally);
            _wait(SettleMs);
            var settled = ReadState();
            if (!settled.Answered) return Result(LimitOutcome.NoAnswer, tally);
            if (InCustom(settled, target))
            {
                _log($"{target} W: the read-back caught up");
                return Result(LimitOutcome.Held, tally);
            }

            // The firmware's range may have changed by itself (a Go 2 at low battery read 25 / 25 / 30 W for every limit):
            // read again, a limit outside it is fitted and written at once by the caller, not taken for a fault.
            if (Reread(rereadRange))
            {
                if (newest() is not { } fitted) return Result(LimitOutcome.Superseded, tally);
                if (fitted.Target != target)
                {
                    _log($"the firmware's range changed: {target} W is outside it now, {fitted.Target} W is the nearest it allows");
                    return Result(LimitOutcome.Unsettled, tally, rangeMoved: true);
                }
            }

            uint expected = Expected(target);
            if (settled.Spl is uint low && low < expected) return Below(target, low, newest, tally);
            // Equal sustained limits with a boost below it: nothing a recovery would change.
            if (settled.Spl is not uint high || high <= expected) return Result(LimitOutcome.Unsettled, tally);
            if (!rangeKnown)
            {
                bool say;
                lock (_gate)
                {
                    say = !_rangeUnknownSaid;
                    _rangeUnknownSaid = true;
                }
                if (say) _log("the firmware's range for the limit isn't known (caps unread): a limit that doesn't read back is only written again, not recovered");
                return Result(LimitOutcome.Unsettled, tally);
            }

            DateTime start = _now();
            lock (_gate)
            {
                if (start < _nextRecovery) return Result(LimitOutcome.Unsettled, tally);
                _nextRecovery = start + Spacing;
                _recovering = true;
            }
            try { return Ladder(target, newest, restartHelper, tally); }
            finally
            {
                lock (_gate) _recovering = false;
            }
        }

        /// <summary>
        /// Something changed that may have cleared the fault (a wake, a charger change, a battery step, a mode change, the
        /// helper answering again): a retry that is waiting may run at the next request, and tries for changed limits are
        /// allowed again (<see cref="ChangeRetries"/>). Nothing while the limit is applied. Any thread.
        /// </summary>
        internal void Urgent(string why)
        {
            DateTime now = _now();
            lock (_gate)
            {
                if (!_notApplied) return;
                if (_nextRecovery > now) _nextRecovery = now;
                _changeRetries = 0;
            }
            _log($"the waiting retry may run now: {why}");
        }

        /// <summary>
        /// The power source changed: the firmware's rows differ on battery and plugged in, so a ceiling read on the other
        /// one no longer stands, and a waiting retry may run at once. Any thread.
        /// </summary>
        internal void PowerSourceChanged()
        {
            lock (_gate)
            {
                _ceiling = null;
                _ceilingSaid = null;
            }
            Urgent("the power source changed");
        }

        /// <summary>No limit is wanted any more (power given back, control changed): forget everything. Any thread.</summary>
        internal void Reset()
        {
            lock (_gate)
            {
                _notApplied = false;
                _fallbackMode = null;
                _fallbackTriedAt = default;
                _episodeMode = null;
                _triedTarget = null;
                _triedAt = default;
                _changeRetries = 0;
                _rereadAt = default;
                _failures = 0;
                _restarted = false;
                _nextRecovery = default;
                _ownMode = null;
                _ownModeAt = default;
                _inOwnMode = false;
                _leftCustom = false;
                _ceiling = null;
                _ceilingSaid = null;
                _rangeUnknownSaid = false;
            }
        }

        /// <summary>
        /// A firmware "mode" event is the echo of a mode the recovery set itself a moment ago: not a change made behind
        /// Scarlett's back. Any thread.
        /// </summary>
        internal bool IsOwnMode(uint? mode)
        {
            if (mode == null) return false;
            DateTime now = _now();
            lock (_gate) return _ownMode == mode && now - _ownModeAt <= OwnModeWindow;
        }

        /// <summary>
        /// Lenovo's mode for a limit Custom mode doesn't take: the highest of Performance, Balanced and Quiet whose
        /// sustained watts is at or below it, so the device never runs above what was asked for longer than its boosts;
        /// Quiet when the limit is below even Quiet's.
        /// </summary>
        internal static uint FallbackFor(int target, int quiet, int balanced, int performance) =>
            target >= performance ? LenovoFirmware.ModePerformance : target >= balanced ? LenovoFirmware.ModeBalanced : LenovoFirmware.ModeQuiet;

        /// <summary>The gap between two limit requests says the device slept (see <see cref="WakeGap"/>).</summary>
        internal static bool LooksLikeAWake(DateTime previous, DateTime now) => previous != default && now - previous > WakeGap;

        /// <summary>
        /// The battery level crossed a step of 5 points (bands 0–4, 5–9, … 95–99, and 100 on its own): the firmware was seen
        /// to change what it takes at about 20 %, and a retry and a fresh read of its range at each step cost nothing.
        /// False while either level isn't known.
        /// </summary>
        internal static bool BatteryStep(int? previous, int? now) => previous is int before && now is int after && before / 5 != after / 5;

        /// <summary>
        /// What LegionPower does with <paramref name="result"/>; <paramref name="wanted"/>: a limit is still wanted;
        /// <paramref name="usual"/>: where the firmware's usual range would hold the limit asked for (the limit itself when
        /// it is inside that range). A limit held anywhere else is held by a range the firmware narrowed.
        /// </summary>
        internal static LimitFollowUp FollowUp(LimitResult result, bool wanted, int usual)
        {
            const string TookControl = "Scarlett took control", EnteredAgain = "Custom mode was entered again";
            // Held, but at the edge of a range the firmware narrowed rather than where its usual range would hold it: said,
            // and not cleared.
            bool restricted = result.Outcome == LimitOutcome.Held && result.Target != usual;
            switch (result.Outcome)
            {
                case LimitOutcome.Held when !result.Wrote:
                    // A check found the limit in place; Custom mode may have been entered by a write whose answer was lost.
                    return new LimitFollowUp(Applied: false, CheckFan: true, FanAgain: result.EnteredCustom,
                        FanWhy: result.EnteredCustom ? EnteredAgain : TookControl, ModeBefore: null, Refused: false, Cleared: !restricted, Forget: false,
                        Restricted: restricted);
                case LimitOutcome.Held:
                {
                    bool switched = result.Was is uint was && was != LenovoFirmware.ModeCustom;
                    // The mode Scarlett switched from is where giving power back returns to: never the recovery's own.
                    bool lenovos = result.Was is >= LenovoFirmware.ModeQuiet and <= LenovoFirmware.ModePerformance;
                    uint? before = switched && !result.OwnMode && lenovos ? result.Was : null;
                    bool fan = switched || result.EnteredCustom;
                    string why = !fan ? TookControl : switched && !result.OwnMode ? $"mode {result.Was} → Custom" : EnteredAgain;
                    return new LimitFollowUp(Applied: true, CheckFan: false, FanAgain: fan, FanWhy: why, ModeBefore: before, Refused: false, Cleared: !restricted,
                        Forget: false, Restricted: restricted);
                }
                case LimitOutcome.NotApplied:
                    return new LimitFollowUp(false, false, false, "", null, Refused: wanted, Cleared: false, Forget: !wanted, Restricted: false);
                case LimitOutcome.Superseded:
                    return new LimitFollowUp(false, false, false, "", null, Refused: false, Cleared: false, Forget: !wanted, Restricted: false);
                default:
                    return new LimitFollowUp(false, false, false, "", null, false, false, false, false);
            }
        }

        /// <summary>
        /// While a retry waits: Lenovo's mode chosen for the episode that couldn't be set is tried again every
        /// <see cref="FallbackRetry"/>. Nothing else: a new limit never changes Lenovo's mode (it is tried instead, by
        /// <see cref="Put"/>), so a limit that moves can't make the device switch between modes.
        /// </summary>
        private void Waiting(int target, DateTime now)
        {
            uint? inForce, episode;
            DateTime triedAt;
            lock (_gate)
            {
                inForce = _fallbackMode;
                episode = _episodeMode;
                triedAt = _fallbackTriedAt;
            }
            if (inForce == null && episode is uint mode && now - triedAt >= FallbackRetry) SetFallback(mode, target, sayInForce: true);
        }

        /// <summary>
        /// Read the firmware's range again, at most every <see cref="RereadSpacing"/>: true when it changed (then
        /// <c>newest</c> gives the limit fitted to it). False without a way to read it.
        /// </summary>
        private bool Reread(Func<bool>? rereadRange)
        {
            if (rereadRange == null) return false;
            DateTime now = _now();
            lock (_gate)
            {
                if (now - _rereadAt < RereadSpacing) return false;
                _rereadAt = now;
            }
            return rereadRange();
        }

        /// <summary>
        /// The read-back is lower than the limit: perhaps the most the firmware allows for it here. Written once more; the
        /// same reading again is taken as that ceiling.
        /// </summary>
        private LimitResult Below(int target, uint settledSpl, Func<(int Target, uint Fallback)?> newest, Tally tally)
        {
            if (newest() is not { } cur) return Result(LimitOutcome.Superseded, tally);
            // A newer limit is on its way: its own write judges itself.
            if (cur.Target != target) return Result(LimitOutcome.Unsettled, tally);
            var again = Write(target, tally);
            if (!again.Ok) return Result(LimitOutcome.NoAnswer, tally);
            if (again.Held) return Result(LimitOutcome.Held, tally);
            if (again.Spl is not uint spl || spl != settledSpl) return Result(LimitOutcome.Unsettled, tally);
            TakeAsCeiling(target, spl, again.Sppt, again.Fppt, "after two writes");
            return Result(LimitOutcome.Held, tally);
        }

        /// <summary>The sustained limit read is the most the firmware allows for limits above it here; each value is logged once.</summary>
        private void TakeAsCeiling(int target, uint spl, uint? sppt, uint? fppt, string after)
        {
            bool say;
            lock (_gate)
            {
                _ceiling = spl;
                say = _ceilingSaid != spl;
                _ceilingSaid = spl;
            }
            if (say)
                _log($"{target} W reads {spl}/{Text(sppt)}/{Text(fppt)} W {after}: taken as the most the firmware allows "
                    + "for this limit here (its boost limits' ranges aren't known to Scarlett), not as a fault");
        }

        /// <summary>
        /// The recovery, once a reading above the limit is confirmed: write once more, leave Custom mode and enter it again,
        /// once start the helper again, and otherwise leave Lenovo's mode in force.
        /// </summary>
        private LimitResult Ladder(int target, Func<(int Target, uint Fallback)?> newest, Func<bool>? restartHelper, Tally tally)
        {
            _log($"{target} W isn't taken: writing it once more, then leaving Custom mode and entering it again");

            if (newest() is not { } cur) return Result(LimitOutcome.Superseded, tally);
            var second = Write(cur.Target, tally);
            if (!second.Ok) return Silence(tally);
            if (second.Held) return Result(LimitOutcome.Held, tally);
            _wait(SettleMs);
            var reread = ReadState();
            if (!reread.Answered) return Silence(tally);
            if (InCustom(reread, cur.Target)) return Result(LimitOutcome.Held, tally);

            var left = Reenter(newest, tally);
            switch (left.Outcome)
            {
                case Reentry.Held:
                    _log(left.Mode is uint m
                        ? $"{tally.Target} W took after leaving Custom mode for {ModeName(m)} and entering it again"
                        : $"{tally.Target} W took after entering Custom mode again");
                    Recovered();
                    return Result(LimitOutcome.Held, tally);
                case Reentry.NoAnswer:
                    return Silence(tally);
                case Reentry.Superseded:
                    return Result(LimitOutcome.Superseded, tally);
            }

            // Last: a helper started anew asks the firmware through new objects. Once per episode.
            if (newest() == null) return Result(LimitOutcome.Superseded, tally);
            bool restart = false;
            if (restartHelper != null)
                lock (_gate)
                    if (!_restarted) { _restarted = true; restart = true; }
            if (restart)
            {
                _log("still not taken: starting the helper again (new firmware objects)");
                if (restartHelper!())
                {
                    switch (Reenter(newest, tally).Outcome)
                    {
                        case Reentry.Held:
                            _log($"{tally.Target} W took after the helper was started again");
                            Recovered();
                            return Result(LimitOutcome.Held, tally);
                        case Reentry.NoAnswer:
                            return Silence(tally);
                        case Reentry.Superseded:
                            return Result(LimitOutcome.Superseded, tally);
                    }
                }
                else _log("the helper didn't answer after starting it again");
            }

            if (newest() is not { } last) return Result(LimitOutcome.Superseded, tally);
            GiveUp(last, tally);
            return Result(LimitOutcome.NotApplied, tally, announce: true);
        }

        /// <summary>
        /// Leave Custom mode for the newest limit's fallback mode (unless it is already left), then enter it again with the
        /// newest limit and read back. Also says the mode it left for, if any.
        /// </summary>
        private (Reentry Outcome, uint? Mode) Reenter(Func<(int Target, uint Fallback)?> newest, Tally tally)
        {
            var state = ReadState();
            if (!state.Answered) return (Reentry.NoAnswer, null);
            uint? left = null;
            if (state.Mode == LenovoFirmware.ModeCustom)
            {
                if (newest() is not { } cur) return (Reentry.Superseded, null);
                // Within an episode, the mode it chose: a limit moved meanwhile doesn't pick another.
                uint leave;
                lock (_gate) leave = _episodeMode ?? cur.Fallback;
                uint? read = SetMode(leave);
                _log($"leaving Custom mode for {ModeName(leave)}: {(read is uint m ? $"reads {ModeName(m)}" : "no answer")}");
                if (read == null) return (Reentry.NoAnswer, null);
                left = leave;
                _wait(ModeMs);
            }
            // No limit wanted: Lenovo's mode is where giving power back leaves the firmware anyway.
            if (newest() is not { } want) return (Reentry.Superseded, left);
            var write = Write(want.Target, tally);
            if (!write.Ok) return (Reentry.NoAnswer, left);
            if (write.Held) return (Reentry.Held, left);
            var last = ReadNone;
            foreach (int ms in RereadMs)
            {
                _wait(ms);
                last = ReadState();
                // Silence is not a refusal: nothing is known, the next check tries again.
                if (!last.Answered) return (Reentry.NoAnswer, left);
                if (InCustom(last, want.Target)) return (Reentry.Held, left);
            }
            // In Custom mode with a sustained limit below the one written, still so after the waits: the firmware took the
            // write and fitted it lower (the fault reads above). Its ceiling, not a refusal: otherwise a limit above what
            // the firmware allows would stay "not applied" for good.
            if (last.Mode == LenovoFirmware.ModeCustom && last.Spl is uint spl && spl < Expected(want.Target) && last.Sppt >= spl && last.Fppt >= last.Sppt)
            {
                TakeAsCeiling(want.Target, spl, last.Sppt, last.Fppt, "after entering Custom mode again");
                return (Reentry.Held, left);
            }
            return (Reentry.Differs, left);
        }

        /// <summary>
        /// The recovery ran out: Lenovo's mode in force (the one chosen for <paramref name="cur"/> at the episode's first
        /// give-up), and the next try some minutes away. <paramref name="timed"/>: a try for a changed limit gave up, the
        /// timed retry stays when it was and the failure isn't counted towards the back-off.
        /// </summary>
        private void GiveUp((int Target, uint Fallback) cur, Tally tally, DateTime? timed = null)
        {
            tally.Target = cur.Target;
            uint chosen;
            lock (_gate)
            {
                _episodeMode ??= cur.Fallback;
                chosen = _episodeMode.Value;
            }
            SetFallback(chosen, cur.Target, sayInForce: false);
            DateTime now = _now();
            TimeSpan after;
            uint? mode;
            lock (_gate)
            {
                _notApplied = true;
                if (timed is DateTime at)
                    _nextRecovery = at;
                else
                {
                    _failures++;
                    _nextRecovery = now + RetryAfter[Math.Min(_failures, RetryAfter.Length) - 1];
                }
                after = _nextRecovery > now ? _nextRecovery - now : TimeSpan.Zero;
                _triedTarget = cur.Target;
                _triedAt = now;
                mode = _fallbackMode;
            }
            _log($"{cur.Target} W is not applied: the firmware reads {Text(_spl)}/{Text(_sppt)}/{Text(_fppt)} W in Custom mode whatever is written; "
                + (mode is uint m ? $"Lenovo's {ModeName(m)} mode is in force" : "Lenovo's mode couldn't be set either")
                + $"; next try in {after.TotalMinutes:0} min, or at once after a wake, a charger change, a battery step, a mode change or a new limit");
        }

        /// <summary>Lenovo's <paramref name="mode"/>, remembered as in force only when it reads back as set.</summary>
        private void SetFallback(uint mode, int target, bool sayInForce)
        {
            uint? read = SetMode(mode);
            DateTime now = _now();
            lock (_gate)
            {
                _fallbackMode = read == mode ? mode : null;
                _fallbackTriedAt = now;
            }
            if (read != mode) _log($"Lenovo's {ModeName(mode)} mode not set: reads {read?.ToString() ?? "no answer"}");
            else if (sayInForce) _log($"Lenovo's {ModeName(mode)} mode in force for {target} W until the firmware takes limits again");
        }

        /// <summary>The firmware takes the limit again: the episode is over (the spacing between recoveries still holds).</summary>
        private void Recovered()
        {
            bool was;
            lock (_gate)
            {
                was = _notApplied;
                _notApplied = false;
                _fallbackMode = null;
                _fallbackTriedAt = default;
                _episodeMode = null;
                _changeRetries = 0;
                _failures = 0;
                _restarted = false;
            }
            if (was) _log("the firmware takes the limit again");
        }

        /// <summary>A recovery cut short by silence: it may run again soon, not a full minute later.</summary>
        private LimitResult Silence(Tally tally)
        {
            DateTime soon = _now() + SilenceSpacing;
            lock (_gate)
                if (soon < _nextRecovery) _nextRecovery = soon;
            return Result(LimitOutcome.NoAnswer, tally);
        }

        /// <summary>A read that got no answer.</summary>
        private static readonly (bool Answered, uint? Mode, uint? Spl, uint? Sppt, uint? Fppt, uint? Full) ReadNone = (false, null, null, null, null, null);

        private (bool Answered, uint? Mode, uint? Spl, uint? Sppt, uint? Fppt, uint? Full) ReadState()
        {
            string? answer = _call("state");
            if (!LegionHelperProtocol.IsOk(answer)) return ReadNone;
            var values = LegionHelperProtocol.Values(answer);
            uint? spl = LegionHelperProtocol.Number(values, "spl"), sppt = LegionHelperProtocol.Number(values, "sppt"), fppt = LegionHelperProtocol.Number(values, "fppt");
            Remember(spl, sppt, fppt);
            return (true, LegionHelperProtocol.Number(values, "mode"), spl, sppt, fppt, LegionHelperProtocol.Number(values, "full"));
        }

        /// <summary>One "watts" request (the helper enters Custom mode first when the firmware is in another), logged.</summary>
        private (bool Ok, bool Held, uint? Spl, uint? Sppt, uint? Fppt) Write(int target, Tally tally)
        {
            string? answer = _call($"watts {target}");
            tally.Wrote = true;
            tally.Answered = answer != null;
            tally.Target = target;
            bool ok = LegionHelperProtocol.IsOk(answer);
            var values = LegionHelperProtocol.Values(answer);
            uint? was = LegionHelperProtocol.Number(values, "was");
            uint? spl = LegionHelperProtocol.Number(values, "spl"), sppt = LegionHelperProtocol.Number(values, "sppt"), fppt = LegionHelperProtocol.Number(values, "fppt");
            if (ok) Remember(spl, sppt, fppt);
            bool held = ok && Takes(Expected(target), spl, sppt, fppt);
            _log($"{target} W: {(answer == null ? "no answer" : !ok ? answer : $"mode was {was}, reads {spl}/{sppt}/{fppt} W{(held ? "" : " (not what was written)")}")}");
            if (!ok) return (false, false, null, null, null);
            bool own;
            lock (_gate)
            {
                own = _inOwnMode;
                // The helper is in Custom mode now, whatever it was in.
                _inOwnMode = false;
            }
            if (!tally.HasWas)
            {
                tally.HasWas = true;
                tally.Was = was;
                tally.OwnMode = own && was is uint mine && mine != LenovoFirmware.ModeCustom;
            }
            if (was is uint before && before != LenovoFirmware.ModeCustom) tally.EnteredCustom = true;
            return (true, held, spl, sppt, fppt);
        }

        /// <summary>Set one of Lenovo's modes; the mode read back, or null for no answer or a refusal.</summary>
        private uint? SetMode(uint mode)
        {
            // Remembered before it is sent: the firmware's event for it can come before the answer.
            lock (_gate)
            {
                _ownMode = mode;
                _ownModeAt = _now();
            }
            string? answer = _call($"mode {mode}");
            uint? read = LegionHelperProtocol.IsOk(answer) ? LegionHelperProtocol.Number(LegionHelperProtocol.Values(answer), "now") : null;
            if (read != null)
                lock (_gate)
                {
                    _inOwnMode = true;
                    _leftCustom = true;
                }
            return read;
        }

        /// <summary>The limits as read; a sustained limit above the ceiling shows the ceiling was wrong.</summary>
        private void Remember(uint? spl, uint? sppt, uint? fppt)
        {
            _spl = spl;
            _sppt = sppt;
            _fppt = fppt;
            lock (_gate)
                if (spl > _ceiling) _ceiling = null;
        }

        /// <summary>The sustained limit a write of <paramref name="target"/> should read: the target, or the ceiling below it.</summary>
        private uint Expected(int target)
        {
            lock (_gate) return _ceiling is uint c && (uint)target > c ? c : (uint)target;
        }

        /// <summary>
        /// The limits read are the one expected: the sustained limit exactly, the boosts at or above it (the helper may fit
        /// them up to a row's minimum).
        /// </summary>
        private static bool Takes(uint expected, uint? spl, uint? sppt, uint? fppt) => spl == expected && sppt >= spl && fppt >= sppt;

        private bool InCustom((bool Answered, uint? Mode, uint? Spl, uint? Sppt, uint? Fppt, uint? Full) state, int target) =>
            state.Answered && state.Mode == LenovoFirmware.ModeCustom && Takes(Expected(target), state.Spl, state.Sppt, state.Fppt);

        /// <summary>The result; a Held one also reports Custom mode entered by the recovery earlier, once.</summary>
        private LimitResult Result(LimitOutcome outcome, Tally tally, uint? full = null, bool announce = false, bool rangeMoved = false)
        {
            bool entered = tally.EnteredCustom;
            uint? fallbackMode;
            lock (_gate)
            {
                if (outcome == LimitOutcome.Held)
                {
                    entered |= _leftCustom;
                    _leftCustom = false;
                    // In Custom mode with the limit, also when the write that entered it lost its answer.
                    _inOwnMode = false;
                    _rangeUnknownSaid = false;
                }
                fallbackMode = _fallbackMode;
            }
            return new LimitResult(outcome, tally.Target, tally.Wrote, tally.Answered, tally.Was, tally.OwnMode, entered, full, _spl, _sppt, _fppt,
                outcome == LimitOutcome.NotApplied ? fallbackMode : null, announce && outcome == LimitOutcome.NotApplied,
                rangeMoved && outcome == LimitOutcome.Unsettled);
        }

        private static string ModeName(uint mode) => LegionPowerLevelRules.ModeName(mode);

        private static string Text(uint? value) => value?.ToString() ?? "?";
    }
}
