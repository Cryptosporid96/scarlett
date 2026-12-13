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
        /// <summary>How far the budget may wander around the ceiling in use before the ceiling moves (W).</summary>
        internal const double SettleBand = 0.5;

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
        /// [current − 0.5, current + 1.5), so a budget hovering at a whole watt does not move the limit on every check.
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
    /// Rest-of-device draw: whole-device draw − APU draw, averaged over <see cref="Window"/> (10 s: a change such as the
    /// screen's brightness shows in Battery life's ceiling within about 10 s, and five samples at one every 2 s keep it
    /// from jittering on every check). DefaultRestWatts while there is no pair of readings in the window (no APU meter,
    /// plugged in, or nothing sampled yet). Never below MinRestWatts (sensor noise can make the difference tiny or negative).
    /// </summary>
    internal sealed class RestOfDevice
    {
        internal static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
        internal const double MinRestWatts = 1;

        private readonly List<(DateTime At, double Watts)> _samples = new();

        /// <summary>Take a reading. A missing one is not counted, but time still moves on, so old readings leave the window.</summary>
        internal void Add(DateTime at, double? deviceWatts, double? apuWatts)
        {
            _samples.RemoveAll(s => at - s.At > Window);
            if (deviceWatts is double device && apuWatts is double apu)
                _samples.Add((at, device - apu));
        }

        internal double Watts
        {
            get
            {
                if (_samples.Count == 0) return BatteryLifePlan.DefaultRestWatts;
                double sum = 0;
                foreach (var s in _samples) sum += s.Watts;
                return Math.Max(MinRestWatts, sum / _samples.Count);
            }
        }

        internal void Reset() => _samples.Clear();
    }
}
