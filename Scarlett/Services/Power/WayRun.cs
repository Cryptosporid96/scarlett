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

        /// <summary>
        /// Whether the way has run for the profile it is active for (the game was in front with the way in force): from
        /// then on a game that leaves the front is held at the limit last chosen (PowerWays.Status).
        /// </summary>
        internal bool Ran { get; private set; }
        internal bool RanFor(string profile) => Active && Ran && profile == Profile;

        /// <summary>
        /// The way runs with the frame trace on and none of the game's known processes has presented a frame for
        /// PowerWays.QuietChecks samples in a row (<see cref="Presented"/>): Dynamic can only hold its limit.
        /// </summary>
        internal bool Quiet { get; private set; }

        private DateTime _heldAt;
        private int _heldLimit;
        private int _quiet;

        /// <summary>One sample taken with the trace on: whether the game presented frames. True when <see cref="Quiet"/> changed.</summary>
        internal bool Presented(bool frames)
        {
            if (frames)
            {
                _quiet = 0;
                if (!Quiet) return false;
                Quiet = false;
                return true;
            }
            if (Quiet || ++_quiet < PowerWays.QuietChecks) return false;
            Quiet = true;
            return true;
        }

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
                if (state == PowerWayState.Run)
                {
                    RunSince = now;
                    Ran = true;
                }
                _quiet = 0;
                Quiet = false;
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
            Ran = false;
            Quiet = false;
            _quiet = 0;
            _heldAt = default;
            _heldLimit = 0;
            Rule.Reset();
        }
    }

    /// <summary>
    /// Counts a way's limit changes minute by minute, to tell a limit that follows the game from one that hunts: a way
    /// may move once per settled write for a few seconds when the scene changes, but more than <see cref="Many"/>
    /// changes in each of <see cref="Minutes"/> minutes running is the limit going up and down without end. The caller
    /// then makes the rule calmer (DynamicPower.Widen) and says so once. No clock of its own: the caller gives the time
    /// in seconds.
    /// </summary>
    internal sealed class WriteRate
    {
        internal const int Many = 20, Minutes = 3;
        private const double Minute = 60;

        private double _since = double.NaN;
        private int _moves, _busy;

        /// <summary>
        /// One sample at <paramref name="now"/>; <paramref name="moved"/>: it changed the limit. When a minute ends: how
        /// many changes it had, and whether that makes <see cref="Minutes"/> busy minutes in a row (the count of busy
        /// minutes then starts over). Otherwise null. A pause of two minutes or more (a hold) starts everything over.
        /// </summary>
        internal (int Moves, bool Hunting)? Sample(double now, bool moved)
        {
            (int, bool)? ended = null;
            if (double.IsNaN(_since) || now - _since >= 2 * Minute || now < _since)
            {
                Reset();
                _since = now;
            }
            else if (now - _since >= Minute)
            {
                _busy = _moves > Many ? _busy + 1 : 0;
                bool hunting = _busy >= Minutes;
                if (hunting) _busy = 0;
                ended = (_moves, hunting);
                _moves = 0;
                _since = now;
            }
            if (moved) _moves++;
            return ended;
        }

        internal void Reset()
        {
            _since = double.NaN;
            _moves = 0;
            _busy = 0;
        }
    }

    /// <summary>
    /// Keeps a fault in a way's work from ending the app: that work runs in dispatcher callbacks (PowerService's tick, a
    /// sample handled back on the UI thread), where an exception nobody catches does. The first one turns the ways off
    /// until Scarlett is started again (the profile's own limit applies by the full path, as under Manual) and is logged
    /// once; the saved choice is left alone.
    /// </summary>
    internal sealed class WayGuard
    {
        /// <summary>The ways are off for this run of the app.</summary>
        internal bool Faulted { get; private set; }

        /// <summary>
        /// The limit <paramref name="limit"/> gives, or null (no way at work) once faulted. On an exception:
        /// <paramref name="stop"/> (forget the way, drop the trace request), then <paramref name="log"/> with what failed.
        /// </summary>
        internal int? Limit(Func<int?> limit, Action stop, Action<string> log)
        {
            if (Faulted) return null;
            try { return limit(); }
            catch (Exception ex)
            {
                Fail(ex, stop, log);
                return null;
            }
        }

        /// <summary>One step of the way's work that gives no limit back (a sample's decision); skipped once faulted.</summary>
        internal void Step(Action step, Action stop, Action<string> log)
        {
            if (Faulted) return;
            try { step(); }
            catch (Exception ex) { Fail(ex, stop, log); }
        }

        private void Fail(Exception ex, Action stop, Action<string> log)
        {
            Faulted = true;
            try { stop(); } catch { }
            try { log($"{ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }
}
