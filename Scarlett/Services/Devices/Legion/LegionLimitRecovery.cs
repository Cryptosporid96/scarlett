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
        /// <summary>Another limit was asked for meanwhile (or none is wanted any more): this one was dropped part-way.</summary>
        Superseded,
        /// <summary>The read-back differs and a recovery isn't due (one ran less than a minute ago): the next check writes again.</summary>
        Unsettled,
        /// <summary>The recovery ran out: the firmware doesn't take the limit, and Lenovo's own mode is in force meanwhile.</summary>
        NotApplied,
    }

    /// <summary>One outcome of <see cref="LegionLimitRecovery.Put"/>.</summary>
    /// <param name="Outcome">What became of the limit.</param>
    /// <param name="Wrote">At least one "watts" request was sent.</param>
    /// <param name="Answered">The last "watts" request sent got an answer line (ok or error); false when none was sent.</param>
    /// <param name="Was">The mode before the first "watts" request of this call, from its answer.</param>
    /// <param name="OwnMode">That mode was one the recovery itself had set (its fallback mode), not the player's or Lenovo's.</param>
    /// <param name="EnteredCustom">Custom mode was entered anew during this call: the firmware dropped the fan curve.</param>
    /// <param name="Full">Full fan speed from the read of a check that found the limit in place, else null.</param>
    /// <param name="Spl">The sustained limit last read.</param>
    /// <param name="Sppt">The slow boost limit last read.</param>
    /// <param name="Fppt">The fast boost limit last read.</param>
    /// <param name="FallbackMode">With NotApplied: Lenovo's mode in force (read back), or null when it couldn't be set.</param>
    /// <param name="Announce">With NotApplied: the first time in this episode, so the player is told once.</param>
    internal readonly record struct LimitResult(
        LimitOutcome Outcome,
        bool Wrote,
        bool Answered,
        uint? Was,
        bool OwnMode,
        bool EnteredCustom,
        uint? Full,
        uint? Spl, uint? Sppt, uint? Fppt,
        uint? FallbackMode,
        bool Announce);

    /// <summary>
    /// Puts a power limit in force on a Legion Go and finds out whether the firmware really took it. After a resume from
    /// hibernate a Go 2's firmware was seen to keep reporting Custom mode while dropping every limit written (it read
    /// 35 / 37 / 45 W, the top of the Custom rows, with 7 W asked), so the read-back decides here: a limit that reads
    /// differently is read again after a second (the firmware can report old values for that long), written once more,
    /// and then Custom mode is left for one of Lenovo's own modes and entered again, which clears the same fault on Linux
    /// (panel-de-control PR #791, Go 2 83N0). Once per episode the helper is started again, for new firmware objects.
    /// If none of it works Lenovo's mode nearest at or below the limit stays in force (its own boosts, but not 35 W), and
    /// the recovery is tried again after 1, 5, then every 15 minutes, or at once when something changed
    /// (<see cref="Urgent"/>).
    /// <see cref="Put"/> and the rest of the flow run on LegionLink's firmware queue; <see cref="Urgent"/>,
    /// <see cref="Reset"/>, <see cref="IsOwnMode"/> and the two properties may be called from any thread: the state they
    /// share is kept under one lock, never held across a request or a wait.
    /// </summary>
    internal sealed class LegionLimitRecovery
    {
        /// <summary>At least this between two recoveries, so a limit that keeps moving can't make the device switch modes over and over.</summary>
        internal static readonly TimeSpan Spacing = TimeSpan.FromSeconds(60);
        /// <summary>The wait before trying again after the first, second, and third or later recovery that failed in a row.</summary>
        internal static readonly TimeSpan[] RetryAfter = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15) };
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
        private uint? _fallbackMode;
        /// <summary>The fallback mode last asked for, taken or not: it isn't asked for again while a retry waits.</summary>
        private uint? _fallbackAsked;
        private int _failures;
        private bool _restarted;
        private DateTime _nextRecovery;
        private uint? _ownMode;
        private DateTime _ownModeAt;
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

        /// <summary>What one call has seen, for its result.</summary>
        private sealed class Tally
        {
            internal bool Wrote, Answered, HasWas, OwnMode, EnteredCustom;
            internal uint? Was;
            /// <summary>The mode the firmware is in now is one the recovery set (its fallback mode, or one set in this call).</summary>
            internal bool InOwnMode;
        }

        private enum Reentry { Held, Differs, NoAnswer, Superseded }

        /// <summary>
        /// Put <paramref name="target"/> W in force, or with <paramref name="verify"/> (the periodic check) only when the
        /// firmware no longer has it. <paramref name="fallback"/> is Lenovo's mode to leave Custom mode for, and to stay in
        /// when the firmware doesn't take the limit. <paramref name="superseded"/> says another limit is wanted now: the
        /// flow stops there, except once it has left Custom mode (it never stays in Lenovo's mode because of that).
        /// <paramref name="restartHelper"/> starts the helper again (null where the firmware is reached another way).
        /// Runs on the firmware queue.
        /// </summary>
        internal LimitResult Put(int target, uint fallback, bool verify, Func<bool> superseded, Func<bool>? restartHelper)
        {
            var tally = new Tally();
            bool notApplied;
            uint? fallbackNow, fallbackAsked;
            DateTime next;
            lock (_gate)
            {
                notApplied = _notApplied;
                fallbackNow = _fallbackMode;
                fallbackAsked = _fallbackAsked;
                next = _nextRecovery;
            }
            tally.InOwnMode = notApplied && fallbackNow != null;

            if (notApplied)
            {
                DateTime now = _now();
                if (now < next)
                {
                    // Waiting for the next try: Lenovo's mode stays in force. A check sends nothing at all; a new limit
                    // only moves to the mode that suits it, asked for once (a limit that keeps moving never repeats it).
                    if (!verify && fallback != fallbackAsked)
                    {
                        SetFallback(fallback, tally);
                        if (FallbackMode is uint m) _log($"Lenovo's {ModeName(m)} mode in force for {target} W until the firmware takes limits again");
                    }
                    return Result(LimitOutcome.NotApplied, tally);
                }
                lock (_gate) _nextRecovery = now + Spacing;
                switch (Reenter(target, fallback, tally, superseded))
                {
                    case Reentry.Held:
                        Recovered();
                        return Result(LimitOutcome.Held, tally);
                    case Reentry.NoAnswer:
                        return Result(LimitOutcome.NoAnswer, tally);
                    case Reentry.Superseded:
                        return Result(LimitOutcome.Superseded, tally);
                }
                // Already said in this episode: not announced again.
                GiveUp(target, fallback, tally);
                return Result(LimitOutcome.NotApplied, tally);
            }

            if (verify)
            {
                var state = ReadState();
                if (!state.Answered || state.Mode == null) return Result(LimitOutcome.NoAnswer, tally);
                if (state.Mode == LenovoFirmware.ModeCustom && state.Spl == (uint)target) return Result(LimitOutcome.Held, tally, full: state.Full);
                _log($"the firmware no longer has Scarlett's limit (mode {state.Mode}, sustained limit {Text(state.Spl)}): writing {target} W again");
            }

            var first = Write(target, tally);
            if (!first.Ok) return Result(LimitOutcome.NoAnswer, tally);
            if (first.Held) return Result(LimitOutcome.Held, tally);

            // The read-back may only be late.
            if (superseded()) return Result(LimitOutcome.Superseded, tally);
            _wait(SettleMs);
            var settled = ReadState();
            if (!settled.Answered) return Result(LimitOutcome.NoAnswer, tally);
            if (InCustom(settled, target))
            {
                _log($"{target} W: the read-back caught up");
                return Result(LimitOutcome.Held, tally);
            }

            DateTime start = _now();
            lock (_gate)
            {
                if (start < _nextRecovery) return Result(LimitOutcome.Unsettled, tally);
                _nextRecovery = start + Spacing;
            }
            _log($"{target} W isn't taken: writing it once more, then leaving Custom mode and entering it again");

            if (superseded()) return Result(LimitOutcome.Superseded, tally);
            var second = Write(target, tally);
            if (!second.Ok) return Result(LimitOutcome.NoAnswer, tally);
            if (second.Held) return Result(LimitOutcome.Held, tally);
            _wait(SettleMs);
            var reread = ReadState();
            if (!reread.Answered) return Result(LimitOutcome.NoAnswer, tally);
            if (InCustom(reread, target)) return Result(LimitOutcome.Held, tally);

            switch (Reenter(target, fallback, tally, superseded))
            {
                case Reentry.Held:
                    _log($"{target} W took after leaving Custom mode for {ModeName(fallback)} and entering it again");
                    Recovered();
                    return Result(LimitOutcome.Held, tally);
                case Reentry.NoAnswer:
                    return Result(LimitOutcome.NoAnswer, tally);
                case Reentry.Superseded:
                    return Result(LimitOutcome.Superseded, tally);
            }

            // Last: a helper started anew asks the firmware through new objects. Once per episode.
            bool restart = false;
            if (restartHelper != null)
                lock (_gate)
                    if (!_restarted) { _restarted = true; restart = true; }
            if (restart)
            {
                _log("still not taken: starting the helper again (new firmware objects)");
                if (restartHelper!())
                {
                    switch (Reenter(target, fallback, tally, superseded))
                    {
                        case Reentry.Held:
                            _log($"{target} W took after the helper was started again");
                            Recovered();
                            return Result(LimitOutcome.Held, tally);
                        case Reentry.NoAnswer:
                            return Result(LimitOutcome.NoAnswer, tally);
                        case Reentry.Superseded:
                            return Result(LimitOutcome.Superseded, tally);
                    }
                }
                else _log("the helper didn't answer after starting it again");
            }

            GiveUp(target, fallback, tally);
            return Result(LimitOutcome.NotApplied, tally, announce: true);
        }

        /// <summary>
        /// Something changed that may have cleared the fault (a wake, a charger change, a mode change, the helper answering
        /// again): a retry that is waiting may run at the next request. Nothing while the limit is applied. Any thread.
        /// </summary>
        internal void Urgent(string why)
        {
            DateTime now = _now();
            lock (_gate)
            {
                if (!_notApplied) return;
                if (_nextRecovery > now) _nextRecovery = now;
            }
            _log($"the waiting retry may run now: {why}");
        }

        /// <summary>No limit is wanted any more (power given back, control changed): forget everything. Any thread.</summary>
        internal void Reset()
        {
            lock (_gate)
            {
                _notApplied = false;
                _fallbackMode = null;
                _fallbackAsked = null;
                _failures = 0;
                _restarted = false;
                _nextRecovery = default;
                _ownMode = null;
                _ownModeAt = default;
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
        /// Leave Custom mode for <paramref name="fallback"/> (unless it is already left), then enter it again with the
        /// limit and read back.
        /// </summary>
        private Reentry Reenter(int target, uint fallback, Tally tally, Func<bool> superseded)
        {
            if (superseded()) return Reentry.Superseded;
            var state = ReadState();
            if (!state.Answered) return Reentry.NoAnswer;
            bool modeSet = false;
            if (state.Mode == LenovoFirmware.ModeCustom)
            {
                uint? read = SetMode(fallback, tally);
                _log($"leaving Custom mode for {ModeName(fallback)}: {(read is uint m ? $"reads {ModeName(m)}" : "no answer")}");
                if (read == null) return Reentry.NoAnswer;
                modeSet = true;
                _wait(ModeMs);
            }
            // Once Custom mode was left, the write always goes out: never left in Lenovo's mode for a newer limit.
            if (!modeSet && superseded()) return Reentry.Superseded;
            var write = Write(target, tally);
            if (!write.Ok) return Reentry.NoAnswer;
            if (write.Held) return Reentry.Held;
            foreach (int ms in RereadMs)
            {
                _wait(ms);
                var again = ReadState();
                // Silence is not a refusal: nothing is known, the next check tries again.
                if (!again.Answered) return Reentry.NoAnswer;
                if (InCustom(again, target)) return Reentry.Held;
            }
            return Reentry.Differs;
        }

        /// <summary>The recovery ran out: Lenovo's mode in force, and the next try some minutes away.</summary>
        private void GiveUp(int target, uint fallback, Tally tally)
        {
            SetFallback(fallback, tally);
            DateTime now = _now();
            TimeSpan after;
            uint? mode;
            lock (_gate)
            {
                _notApplied = true;
                _failures++;
                after = RetryAfter[Math.Min(_failures, RetryAfter.Length) - 1];
                _nextRecovery = now + after;
                mode = _fallbackMode;
            }
            _log($"{target} W is not applied: the firmware reads {Text(_spl)}/{Text(_sppt)}/{Text(_fppt)} W in Custom mode whatever is written; "
                + (mode is uint m ? $"Lenovo's {ModeName(m)} mode is in force" : "Lenovo's mode couldn't be set either")
                + $"; next try in {after.TotalMinutes:0} min, or at once after a wake, a charger change or a mode change");
        }

        /// <summary>Lenovo's <paramref name="mode"/>, remembered as in force only when it reads back as set.</summary>
        private void SetFallback(uint mode, Tally tally)
        {
            uint? read = SetMode(mode, tally);
            lock (_gate)
            {
                _fallbackMode = read == mode ? mode : null;
                _fallbackAsked = mode;
            }
            if (read != mode) _log($"Lenovo's {ModeName(mode)} mode not set: reads {read?.ToString() ?? "no answer"}");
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
                _fallbackAsked = null;
                _failures = 0;
                _restarted = false;
            }
            if (was) _log("the firmware takes the limit again");
        }

        private (bool Answered, uint? Mode, uint? Spl, uint? Sppt, uint? Fppt, uint? Full) ReadState()
        {
            string? answer = _call("state");
            if (!LegionHelperProtocol.IsOk(answer)) return (false, null, null, null, null, null);
            var values = LegionHelperProtocol.Values(answer);
            uint? spl = LegionHelperProtocol.Number(values, "spl"), sppt = LegionHelperProtocol.Number(values, "sppt"), fppt = LegionHelperProtocol.Number(values, "fppt");
            Remember(spl, sppt, fppt);
            return (true, LegionHelperProtocol.Number(values, "mode"), spl, sppt, fppt, LegionHelperProtocol.Number(values, "full"));
        }

        /// <summary>One "watts" request (the helper enters Custom mode first when the firmware is in another), logged.</summary>
        private (bool Ok, bool Held) Write(int target, Tally tally)
        {
            string? answer = _call($"watts {target}");
            tally.Wrote = true;
            tally.Answered = answer != null;
            bool ok = LegionHelperProtocol.IsOk(answer);
            var values = LegionHelperProtocol.Values(answer);
            uint? was = LegionHelperProtocol.Number(values, "was");
            uint? spl = LegionHelperProtocol.Number(values, "spl"), sppt = LegionHelperProtocol.Number(values, "sppt"), fppt = LegionHelperProtocol.Number(values, "fppt");
            bool held = ok && Takes(target, spl, sppt, fppt);
            _log($"{target} W: {(answer == null ? "no answer" : !ok ? answer : $"mode was {was}, reads {spl}/{sppt}/{fppt} W{(held ? "" : " (not what was written)")}")}");
            if (!ok) return (false, false);
            Remember(spl, sppt, fppt);
            if (!tally.HasWas)
            {
                tally.HasWas = true;
                tally.Was = was;
                tally.OwnMode = tally.InOwnMode && was is uint own && own != LenovoFirmware.ModeCustom;
            }
            if (was is uint before && before != LenovoFirmware.ModeCustom) tally.EnteredCustom = true;
            // The helper is in Custom mode now, whatever it was in.
            tally.InOwnMode = false;
            return (true, held);
        }

        /// <summary>Set one of Lenovo's modes; the mode read back, or null for no answer or a refusal.</summary>
        private uint? SetMode(uint mode, Tally tally)
        {
            // Remembered before it is sent: the firmware's event for it can come before the answer.
            lock (_gate)
            {
                _ownMode = mode;
                _ownModeAt = _now();
            }
            tally.InOwnMode = true;
            string? answer = _call($"mode {mode}");
            return LegionHelperProtocol.IsOk(answer) ? LegionHelperProtocol.Number(LegionHelperProtocol.Values(answer), "now") : null;
        }

        private void Remember(uint? spl, uint? sppt, uint? fppt)
        {
            _spl = spl;
            _sppt = sppt;
            _fppt = fppt;
        }

        /// <summary>
        /// The limits read are the one written: the sustained limit exactly, the boosts at or above it (the helper may fit
        /// them up to a row's minimum).
        /// </summary>
        private static bool Takes(int target, uint? spl, uint? sppt, uint? fppt) => spl == (uint)target && sppt >= spl && fppt >= sppt;

        private static bool InCustom((bool Answered, uint? Mode, uint? Spl, uint? Sppt, uint? Fppt, uint? Full) state, int target) =>
            state.Answered && state.Mode == LenovoFirmware.ModeCustom && Takes(target, state.Spl, state.Sppt, state.Fppt);

        private LimitResult Result(LimitOutcome outcome, Tally tally, uint? full = null, bool announce = false) =>
            new(outcome, tally.Wrote, tally.Answered, tally.Was, tally.OwnMode, tally.EnteredCustom, full, _spl, _sppt, _fppt,
                outcome == LimitOutcome.NotApplied ? FallbackMode : null, announce && outcome == LimitOutcome.NotApplied);

        private static string ModeName(uint mode) => LegionPowerLevelRules.ModeName(mode);

        private static string Text(uint? value) => value?.ToString() ?? "?";
    }
}
