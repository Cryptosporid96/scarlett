using System;
using System.Collections.Generic;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Battery life's arithmetic: how much the chip may draw for the battery to last a given time, and which times can be
    /// asked for. Free of Windows calls so it can be tested.
    /// </summary>
    internal static class BatteryLifePlan
    {
        /// <summary>The rest of the device (screen, memory, storage, fan, radios) where the APU's own power cannot be read.</summary>
        internal const double DefaultRestWatts = 6;
        internal static readonly TimeSpan Step = TimeSpan.FromMinutes(15);
        /// <summary>
        /// How far the budget may wander around the ceiling in use before the ceiling moves (W): enough that a budget
        /// sitting on a whole watt doesn't move the limit at every sample, and no more, so the ceiling follows the rest
        /// of the device's draw as soon as that has moved a quarter of a watt past the next whole one.
        /// </summary>
        internal const double SettleBand = 0.25;

        private const double StepMinutes = 15;

        /// <summary>
        /// Whole-device budget = energyWh ÷ hours left; the chip's ceiling = budget − restWatts, rounded down, kept inside
        /// floor..max. Reachable is false when budget − rest is below floor (the time cannot be reached even at the floor:
        /// the caller holds the floor and says so). left &lt;= 0: (max, true).
        /// </summary>
        internal static (int Ceiling, bool Reachable) Ceiling(double energyWh, TimeSpan left, double restWatts, int floor, int max)
        {
            double budget = ChipBudget(energyWh, left, restWatts);
            return (Settle(0, budget, floor, max), budget >= floor);
        }

        /// <summary>What the chip may draw for the battery to last: energyWh ÷ hours left − restWatts, not rounded or clamped. left &lt;= 0: double.MaxValue.</summary>
        internal static double ChipBudget(double energyWh, TimeSpan left, double restWatts) =>
            left <= TimeSpan.Zero ? double.MaxValue : energyWh / left.TotalHours - restWatts;

        /// <summary>
        /// The ceiling to use now, given the one in use (0 or less: none yet). It is the budget rounded down and kept inside
        /// floor..max, but it stays where it is while the budget is within SettleBand of its whole-watt band
        /// [current − 0.25, current + 1.25), so a budget hovering at a whole watt does not move the limit on every sample.
        /// </summary>
        internal static int Settle(int current, double chipBudget, int floor, int max)
        {
            if (max < floor) max = floor;
            if (current > 0 && chipBudget >= current - SettleBand && chipBudget < current + 1 + SettleBand)
                return Math.Clamp(current, floor, max);
            if (double.IsNaN(chipBudget)) return floor;
            return (int)Math.Clamp(Math.Floor(chipBudget), floor, max);
        }

        /// <summary>
        /// What can be asked for now: shortest = energy ÷ (max + rest), longest = energy ÷ (floor + rest), in 15 min steps
        /// rounded inward (shortest up, longest down). When rounding crosses them, both are the longest unrounded time
        /// rounded down to a whole minute.
        /// </summary>
        internal static (TimeSpan Shortest, TimeSpan Longest) Range(double energyWh, double restWatts, int floor, int max)
        {
            if (max < floor) max = floor;
            if (energyWh <= 0 || floor + restWatts <= 0) return (TimeSpan.Zero, TimeSpan.Zero);
            double shortest = energyWh / (max + restWatts) * 60, longest = energyWh / (floor + restWatts) * 60;
            double up = Math.Ceiling(Marks(shortest)) * StepMinutes, down = Math.Floor(Marks(longest)) * StepMinutes;
            if (up > down)
            {
                var whole = TimeSpan.FromMinutes(Math.Floor(Math.Round(longest, 6)));
                return (whole, whole);
            }
            return (TimeSpan.FromMinutes(up), TimeSpan.FromMinutes(down));
        }

        /// <summary>Left / Right: the next 15 min mark below / above <paramref name="left"/>, kept inside the range.</summary>
        internal static TimeSpan Stepped(TimeSpan left, int dir, (TimeSpan Shortest, TimeSpan Longest) range)
        {
            double marks = Marks(left.TotalMinutes);
            var next = dir > 0 ? TimeSpan.FromMinutes((Math.Floor(marks) + 1) * StepMinutes)
                : dir < 0 ? TimeSpan.FromMinutes((Math.Ceiling(marks) - 1) * StepMinutes)
                : left;
            return Inside(next, range);
        }

        /// <summary>
        /// The time asked for when Battery life is first switched on: what the battery gives at the limit in force now
        /// (energy ÷ (watts + rest)), on the nearest 15 min mark, inside the range. So switching it on changes little by itself.
        /// </summary>
        internal static TimeSpan Start(double energyWh, double restWatts, int watts, (TimeSpan Shortest, TimeSpan Longest) range)
        {
            if (watts + restWatts <= 0) return range.Longest;
            double minutes = energyWh / (watts + restWatts) * 60;
            var mark = TimeSpan.FromMinutes(Math.Round(Marks(minutes), MidpointRounding.AwayFromZero) * StepMinutes);
            return Inside(mark, range);
        }

        /// <summary>Minutes counted in 15 min marks, rounded to six places so a whole mark worked out in doubles stays whole.</summary>
        private static double Marks(double minutes) => Math.Round(minutes / StepMinutes, 6);

        private static TimeSpan Inside(TimeSpan value, (TimeSpan Shortest, TimeSpan Longest) range)
        {
            if (value > range.Longest) value = range.Longest;
            if (value < range.Shortest) value = range.Shortest;
            return value;
        }
    }

    /// <summary>
    /// Rest-of-device draw: whole-device draw − APU draw. DefaultRestWatts until there is a pair of readings, and again
    /// after <see cref="Stale"/> without one (no APU meter, plugged in). Never below MinRestWatts (sensor noise can make
    /// the difference tiny or negative).
    ///
    /// The battery's reading is the only whole-device one, and on some devices it changes rarely: on a Legion Go 2 every
    /// 27–56 s, now and then two or three changes a second apart. The APU's reading follows every change of the power
    /// limit at once. A difference taken between two changes of the battery's reading pairs an old battery figure with
    /// the APU now: after the limit drops, the APU falls, the battery's figure stays high, the rest seems to grow, Battery
    /// life's ceiling drops and the limit with it. So the figure learns only when the battery's reading changes:
    ///   sample = the new reading − the APU's mean over the time that reading stands for: the time since the previous
    ///   change (at least the usual time between changes, so a reading in a burst is still set against the time it
    ///   averages over), kept within <see cref="ShortestWindow"/>..<see cref="LongestWindow"/>.
    /// A reading may be the device's draw at that moment rather than an average: then the APU's mean over the last
    /// <see cref="ShortestWindow"/> is the better match. Both samples are taken at each change: for the first few changes
    /// their mean is used, after that the one that has been spread less around the figure.
    /// The first change sets the figure; each one after it moves the figure a third of the way (<see cref="Share"/>), less
    /// for a change that comes much sooner than usual (it stands for less time). A sample more than
    /// <see cref="StepWatts"/> off is let in by that much only, unless the next one agrees: a step seen twice in a row
    /// (the screen brightened) is taken at once. Where the reading changes every second, a third a change is about as
    /// quick and as steady as the 2 s smoothing it replaces.
    /// </summary>
    internal sealed class RestOfDevice
    {
        internal static readonly TimeSpan Stale = TimeSpan.FromSeconds(10);
        internal const double MinRestWatts = 1;
        /// <summary>How many changes of the battery's reading are watched before <see cref="DrawChangeSeconds"/> is given.</summary>
        internal const int ChangesWatched = 6;
        /// <summary>The window a change of the battery's reading stands for (s): at least this, at most <see cref="LongestWindow"/>.</summary>
        internal const double ShortestWindow = 2, LongestWindow = 60;
        /// <summary>How far one change's sample moves the figure.</summary>
        internal const double Share = 1.0 / 3;
        /// <summary>A sample this far off the figure (W) is let in by this much only, unless the next change agrees.</summary>
        internal const double StepWatts = 1.5;
        /// <summary>How fast the spread of the two samples (long and short window) is learned, and after how many changes it is used.</summary>
        private const double SpreadShare = 0.1;
        private const int SpreadAfter = 5;
        /// <summary>How fast the usual time between changes is learned.</summary>
        private const double PaceShare = 0.25;
        /// <summary>APU readings kept: <see cref="LongestWindow"/> at two a second (the samples come at most that often).</summary>
        private const int Kept = 128;

        private readonly long[] _apuAt = new long[Kept];
        private readonly double[] _apu = new double[Kept];
        private int _head, _count;
        private double? _watts;
        private DateTime _at, _firstAt;
        private double? _device;
        private DateTime? _lastChange;
        private int _learned;
        private double? _step;
        private double _stepFrom;
        private double _spreadLong, _spreadShort;
        private double? _pace;
        private int _changes;
        private DateTime _firstChange, _lastChangeSeen;

        /// <summary>
        /// The power limit was changed at <paramref name="at"/>. Nothing to do: the figure learns only at changes of the
        /// battery's reading, from the APU's mean over the time the reading stands for, which has the limit's moves in it.
        /// Leaving changes out after a move (as the 2 s smoothing did) left out a good share of a Go 2's few changes, where
        /// Dynamic moves the limit every few seconds, and made no difference in the replays where the reading changes every second.
        /// </summary>
        internal void LimitMoved(DateTime at) { }

        /// <summary>
        /// Take a pair read at <paramref name="at"/>. A missing reading is not counted, but time still moves on: after
        /// <see cref="Stale"/> without a pair the figure is the default again. A pair no later than the last one (the
        /// shared metrics are up to 0.8 s old, so the same reading can come twice) changes nothing.
        /// </summary>
        internal void Add(DateTime at, double? deviceWatts, double? apuWatts)
        {
            if (_watts != null && at - _at > Stale) Forget();
            if (deviceWatts is not double device || apuWatts is not double apu) return;
            if (_count > 0 && at <= _at) return;
            _at = at;
            _apuAt[_head] = at.Ticks;
            _apu[_head] = apu;
            _head = (_head + 1) % Kept;
            if (_count < Kept) _count++;
            if (_device is not double before)
            {
                // A first figure from the pair as it is, until the battery's reading changes.
                _device = device;
                _firstAt = at;
                _watts = device - apu;
                return;
            }
            if (device == before) return;
            _device = device;
            if (_changes == 0) _firstChange = at;
            _lastChangeSeen = at;
            _changes++;
            bool first = _lastChange == null;
            double span = Math.Min(LongestWindow, (at - (_lastChange ?? _firstAt)).TotalSeconds);
            _lastChange = at;
            double weight = 1, window = span;
            // The first change: when the reading before it was taken is not known, so it does not tell the usual time.
            if (!first)
            {
                if (_pace is double pace)
                {
                    weight = Math.Min(1, span / pace);
                    window = Math.Max(span, pace);
                }
                _pace = _pace is double p ? p + PaceShare * (span - p) : span;
            }
            window = Math.Clamp(window, ShortestWindow, LongestWindow);
            double sampleLong = device - MeanApu(at, window), sampleShort = device - MeanApu(at, ShortestWindow);
            if (_learned == 0)
            {
                // Which of the two suits this battery is not known yet: their mean, half the miss of the wrong one.
                _watts = (sampleLong + sampleShort) / 2;
                _learned = 1;
                return;
            }
            double watts = _watts!.Value;
            _spreadLong += SpreadShare * weight * ((sampleLong - watts) * (sampleLong - watts) - _spreadLong);
            _spreadShort += SpreadShare * weight * ((sampleShort - watts) * (sampleShort - watts) - _spreadShort);
            bool known = _learned >= SpreadAfter;
            double sample = !known ? (sampleLong + sampleShort) / 2 : _spreadShort < _spreadLong ? sampleShort : sampleLong;
            _learned++;
            if (_step is double step)
            {
                _step = null;
                double off = sample - _stepFrom;
                // Not before the spreads are known: two early samples can miss the same way.
                if (known && Math.Abs(off) > StepWatts && (step - _stepFrom) * off > 0 && Math.Abs(sample - step) <= StepWatts)
                {
                    // The same step in two changes in a row: taken at once.
                    _watts = (sample + step) / 2;
                    return;
                }
            }
            double d = sample - watts;
            if (Math.Abs(d) > StepWatts)
            {
                _step = sample;
                _stepFrom = watts;
                d = Math.Clamp(d, -StepWatts, StepWatts);
            }
            _watts = watts + Share * weight * d;
        }

        /// <summary>The APU's mean over the <paramref name="seconds"/> up to <paramref name="at"/> (the reading at <paramref name="at"/> is always in).</summary>
        private double MeanApu(DateTime at, double seconds)
        {
            long from = at.Ticks - (long)(seconds * TimeSpan.TicksPerSecond);
            double sum = 0;
            int n = 0;
            for (int k = 0, i = _head; k < _count; k++)
            {
                i = (i + Kept - 1) % Kept;
                if (_apuAt[i] <= from) break;
                sum += _apu[i];
                n++;
            }
            return sum / n;
        }

        internal double Watts => _watts is double watts ? Math.Max(MinRestWatts, watts) : BatteryLifePlan.DefaultRestWatts;

        /// <summary>Whether the figure has been learned from at least one change of the battery's reading (not only a first pair).</summary>
        internal bool Learned => _learned > 0;

        /// <summary>The usual time between changes of the battery's reading (s), once two have been seen; null before.</summary>
        internal double? ChangeSeconds => _pace;

        /// <summary>
        /// How often the battery's draw reading changes (s), from the first <see cref="ChangesWatched"/> changes seen;
        /// null until then. The ceiling cannot follow the device faster than this, whatever the smoothing.
        /// </summary>
        internal double? DrawChangeSeconds =>
            _changes >= ChangesWatched ? (_lastChangeSeen - _firstChange).TotalSeconds / (_changes - 1) : null;

        internal void Reset()
        {
            Forget();
            _spreadLong = _spreadShort = 0;
            _pace = null;
            _changes = 0;
        }

        /// <summary>A gap without pairs (plugged in, no APU meter): the figure and the readings start over.</summary>
        private void Forget()
        {
            _watts = null;
            _device = null;
            _lastChange = null;
            _learned = 0;
            _step = null;
            _head = _count = 0;
        }
    }
}
