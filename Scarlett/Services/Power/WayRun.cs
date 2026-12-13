using System;
using System.Collections.Generic;
using System.Linq;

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
                    // Readings from before and after the hold are never compared: the move being judged and the window go.
                    Rule.Paused();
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
            Rule.StartOver();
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

    /// <summary>
    /// What the frame rate did in the seconds after a limit change, for one log line per change: how fast the game
    /// answers a move on this device (the write's own time, then the chip's) can only be read from that, and the rule's
    /// settle time rests on it. Kept only while a way runs and reads frame times. No Windows calls.
    /// </summary>
    internal sealed class MoveTrace
    {
        /// <summary>Readings kept per change: four seconds at two samples a second.</summary>
        internal const int Readings = 8;

        private readonly List<(double After, double? Fps)> _seen = new();
        private bool _open;
        private int _from, _to;
        private double _at;
        private double? _before, _inForce;

        /// <summary>The limit moved at <paramref name="now"/>: the line of the change before it, if that was still open.</summary>
        internal string? Moved(double now, int from, int to, double? before)
        {
            string? line = Line();
            _open = true;
            _from = from; _to = to; _at = now; _before = before; _inForce = null;
            _seen.Clear();
            return line;
        }

        /// <summary>
        /// A reading at <paramref name="now"/>; <paramref name="inForce"/>: how long after the change the limit was in
        /// force (the helper's read-back), once known. The line once <see cref="Readings"/> are in.
        /// </summary>
        internal string? Sample(double now, double? fps, double? inForce)
        {
            if (!_open) return null;
            _inForce ??= inForce;
            _seen.Add((now - _at, fps));
            return _seen.Count >= Readings ? Line() : null;
        }

        /// <summary>The way stopped or holds: what was open is dropped.</summary>
        internal void Drop()
        {
            _open = false;
            _seen.Clear();
        }

        private string? Line()
        {
            if (!_open) return null;
            _open = false;
            if (_seen.Count == 0) return null;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string readings = string.Join(", ", _seen.Select(r => r.After.ToString("0.0", inv) + " s " + (r.Fps is double f ? f.ToString("0.0", inv) : "–")));
            _seen.Clear();
            return $"after {_from} → {_to} W ({(_before is double b ? b.ToString("0.0", inv) + " fps" : "no reading")} before"
                + (_inForce is double i ? ", in force after " + i.ToString("0.0", inv) + " s" : "") + "): " + readings;
        }
    }
}
