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
    /// Rest-of-device draw: whole-device draw − APU draw, smoothed with a time constant of <see cref="Smoothing"/> (2 s:
    /// a change such as the screen's brightness is two thirds in Battery life's ceiling after 2 s and all but there after
    /// 5 s, while one odd reading moves it by a fifth). DefaultRestWatts while there is no pair of readings, or none for
    /// <see cref="Stale"/> (no APU meter, plugged in, nothing sampled yet). Never below MinRestWatts (sensor noise can
    /// make the difference tiny or negative).
    ///
    /// The two readings don't follow a change of the power limit in the same instant: the APU's does at once, the
    /// battery's at the firmware's next update. A pair taken in between would count the limit's own move as a change in
    /// the rest of the device, and the ceiling worked out from it would move the limit again. So after
    /// <see cref="LimitMoved"/> pairs are left out for <see cref="LagAtLeast"/>, and then until the battery's reading
    /// has changed, for <see cref="LagAtMost"/> at the longest (a reading that truly stays the same).
    /// </summary>
    internal sealed class RestOfDevice
    {
        internal static readonly TimeSpan Smoothing = TimeSpan.FromSeconds(2);
        internal static readonly TimeSpan Stale = TimeSpan.FromSeconds(10);
        internal static readonly TimeSpan LagAtLeast = TimeSpan.FromSeconds(1), LagAtMost = TimeSpan.FromSeconds(4);
        internal const double MinRestWatts = 1;
        /// <summary>How many changes of the battery's reading are watched before <see cref="DrawChangeSeconds"/> is given.</summary>
        internal const int ChangesWatched = 6;

        private double? _watts;
        private DateTime _at;
        private double? _device;
        private bool _moved;
        private DateTime _movedAt;
        private double? _deviceAtMove;
        private int _changes;
        private DateTime _firstChange, _lastChange;

        /// <summary>The power limit was changed at <paramref name="at"/>: the next pairs wait for the battery's reading to follow.</summary>
        internal void LimitMoved(DateTime at)
        {
            _moved = true;
            _movedAt = at;
            _deviceAtMove = _device;
        }

        /// <summary>
        /// Take a pair read at <paramref name="at"/>. A missing reading is not counted, but time still moves on: after
        /// <see cref="Stale"/> without a pair the figure is the default again.
        /// </summary>
        internal void Add(DateTime at, double? deviceWatts, double? apuWatts)
        {
            if (_watts != null && at - _at > Stale) _watts = null;
            if (deviceWatts is not double device || apuWatts is not double apu) return;
            if (_device is double before && device != before)
            {
                if (_changes == 0) _firstChange = at;
                _lastChange = at;
                _changes++;
            }
            _device = device;
            if (_moved)
            {
                var since = at - _movedAt;
                if (since < LagAtLeast || (device == _deviceAtMove && since < LagAtMost)) return;
                _moved = false;
            }
            double rest = device - apu;
            if (_watts is double watts)
            {
                double seconds = (at - _at).TotalSeconds;
                if (seconds <= 0) return;
                rest = watts + (1 - Math.Exp(-seconds / Smoothing.TotalSeconds)) * (rest - watts);
            }
            _watts = rest;
            _at = at;
        }

        internal double Watts => _watts is double watts ? Math.Max(MinRestWatts, watts) : BatteryLifePlan.DefaultRestWatts;

        /// <summary>
        /// How often the battery's draw reading changes (s), from the first <see cref="ChangesWatched"/> changes seen;
        /// null until then. The ceiling cannot follow the device faster than this, whatever the smoothing.
        /// </summary>
        internal double? DrawChangeSeconds =>
            _changes >= ChangesWatched ? (_lastChange - _firstChange).TotalSeconds / (_changes - 1) : null;

        internal void Reset()
        {
            _watts = null;
            _device = null;
            _moved = false;
            _deviceAtMove = null;
            _changes = 0;
        }
    }
}
