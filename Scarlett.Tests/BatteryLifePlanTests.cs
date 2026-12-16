using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class BatteryLifePlanTests
    {
        private const int Floor = 5, Max = 30;
        private static readonly DateTime Start = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);

        private static TimeSpan Min(double minutes) => TimeSpan.FromMinutes(minutes);

        [Fact]
        public void ATimeThatCannotBeReachedHoldsTheFloor()
        {
            // 40 Wh over 4 h is 10 W for the whole device; 6 W of it is the rest, so 4 W for the chip: below the floor.
            Assert.Equal((5, false), BatteryLifePlan.Ceiling(40, TimeSpan.FromHours(4), 6, Floor, Max));
        }

        [Fact]
        public void AReachableTimeGivesTheBudgetLessTheRest()
        {
            Assert.Equal((14, true), BatteryLifePlan.Ceiling(40, TimeSpan.FromHours(2), 6, Floor, Max));
            // 40 Wh over 2.5 h is 16 W; less 6 is 10.
            Assert.Equal((10, true), BatteryLifePlan.Ceiling(40, TimeSpan.FromHours(2.5), 6, Floor, Max));
        }

        [Fact]
        public void ABudgetAboveTheMaximumIsTheMaximum() =>
            Assert.Equal((30, true), BatteryLifePlan.Ceiling(40, TimeSpan.FromHours(1), 6, Floor, Max));

        [Fact]
        public void NoTimeLeftIsTheMaximum()
        {
            Assert.Equal((30, true), BatteryLifePlan.Ceiling(40, TimeSpan.Zero, 6, Floor, Max));
            Assert.Equal((30, true), BatteryLifePlan.Ceiling(40, Min(-5), 6, Floor, Max));
            Assert.Equal(double.MaxValue, BatteryLifePlan.ChipBudget(40, TimeSpan.Zero, 6));
        }

        [Theory]
        // 40 Wh over 2 h: a 20 W budget for the whole device.
        [InlineData(1.0, 19, true)]
        [InlineData(4.0, 16, true)]
        [InlineData(6.0, 14, true)]
        [InlineData(8.0, 12, true)]
        [InlineData(15.0, 5, true)]
        [InlineData(16.0, 5, false)]   // the floor, and the time can't be reached
        public void MoreDrawFromTheRestOfTheDeviceLowersTheCeiling(double rest, int ceiling, bool reachable)
        {
            var left = TimeSpan.FromHours(2);
            Assert.Equal((ceiling, reachable), BatteryLifePlan.Ceiling(40, left, rest, Floor, Max));
            double budget = BatteryLifePlan.ChipBudget(40, left, rest);
            Assert.Equal(20 - rest, budget);
            Assert.Equal(ceiling, BatteryLifePlan.Settle(0, budget, Floor, Max));
        }

        [Fact]
        public void LessDrawFromTheRestOfTheDeviceRaisesTheCeilingUpToTheMaximum()
        {
            // 40 Wh over 1 h 15: a 32 W budget for the whole device.
            var left = Min(75);
            Assert.Equal((26, true), BatteryLifePlan.Ceiling(40, left, 6, Floor, Max));
            Assert.Equal((30, true), BatteryLifePlan.Ceiling(40, left, 2, Floor, Max));
            Assert.Equal((30, true), BatteryLifePlan.Ceiling(40, left, 1, Floor, Max));
            Assert.Equal(30, BatteryLifePlan.Settle(0, BatteryLifePlan.ChipBudget(40, left, 1), Floor, Max));
        }

        [Theory]
        [InlineData(14, 14.0, 14)]
        [InlineData(14, 13.75, 14)]  // the band's lower edge
        [InlineData(14, 15.2, 14)]
        [InlineData(14, 15.25, 15)]  // out above
        [InlineData(14, 13.7, 13)]   // out below
        [InlineData(14, 9.75, 9)]
        [InlineData(14, 22.5, 22)]
        [InlineData(0, 14.75, 14)]   // none yet: rounded down
        [InlineData(-1, 14.75, 14)]
        [InlineData(14, 2.0, 5)]     // the floor
        [InlineData(14, 45.0, 30)]   // the maximum
        [InlineData(30, 30.9, 30)]
        [InlineData(5, 4.75, 5)]
        public void SettleHoldsInsideTheBandAndMovesOutsideIt(int current, double budget, int expected) =>
            Assert.Equal(expected, BatteryLifePlan.Settle(current, budget, Floor, Max));

        [Fact]
        public void CeilingAgreesWithBudgetAndSettle()
        {
            foreach (double energy in new[] { 5.0, 20.0, 37.5, 60.0, 80.0 })
                foreach (int minutes in new[] { 15, 50, 90, 135, 240, 600 })
                    foreach (double rest in new[] { 1.0, 4.5, 6.0, 9.0 })
                    {
                        var left = Min(minutes);
                        double budget = BatteryLifePlan.ChipBudget(energy, left, rest);
                        var (ceiling, reachable) = BatteryLifePlan.Ceiling(energy, left, rest, Floor, Max);
                        Assert.Equal(BatteryLifePlan.Settle(0, budget, Floor, Max), ceiling);
                        Assert.Equal(budget >= Floor, reachable);
                        Assert.InRange(ceiling, Floor, Max);
                    }
        }

        [Fact]
        public void RangeIsRoundedInward()
        {
            // 40 Wh: 66.7 min at 36 W (30 + 6) rounds up to 75; 218.2 min at 11 W (5 + 6) rounds down to 210.
            Assert.Equal((Min(75), Min(210)), BatteryLifePlan.Range(40, 6, Floor, Max));
            // 45 Wh: exactly 75 min at 36 W stays 75; 245.5 min at 11 W rounds down to 240.
            Assert.Equal((Min(75), Min(240)), BatteryLifePlan.Range(45, 6, Floor, Max));
        }

        [Fact]
        public void ARangeThatRoundingCrossesIsTheLongestTimeInWholeMinutes()
        {
            // 2 Wh: 3.3 min at 36 W rounds up to 15, 10.9 min at 11 W rounds down to 0: both 10 min.
            Assert.Equal((Min(10), Min(10)), BatteryLifePlan.Range(2, 6, Floor, Max));
        }

        [Theory]
        [InlineData(100, 1, 105)]   // off the grid: the next mark up
        [InlineData(100, -1, 90)]   // and down
        [InlineData(105, 1, 120)]
        [InlineData(105, -1, 90)]
        [InlineData(200, 1, 210)]
        [InlineData(210, 1, 210)]   // stops at the longest
        [InlineData(80, -1, 75)]
        [InlineData(75, -1, 75)]    // stops at the shortest
        [InlineData(300, -1, 210)]  // outside the range: back inside
        public void SteppedMovesByQuarterHours(double left, int dir, double expected) =>
            Assert.Equal(Min(expected), BatteryLifePlan.Stepped(Min(left), dir, (Min(75), Min(210))));

        [Fact]
        public void SteppedStaysInsideACrossedRange()
        {
            Assert.Equal(Min(10), BatteryLifePlan.Stepped(Min(10), 1, (Min(10), Min(10))));
            Assert.Equal(Min(10), BatteryLifePlan.Stepped(Min(10), -1, (Min(10), Min(10))));
        }

        [Theory]
        [InlineData(14, 120)]   // 40 Wh at 20 W: 2 h
        [InlineData(10, 150)]   // at 16 W: 2 h 30
        [InlineData(12, 135)]   // at 18 W: 133.3 min, the nearest mark
        [InlineData(30, 75)]    // 66.7 min is under the shortest
        [InlineData(5, 210)]    // 218.2 min rounds to 225, over the longest
        public void StartIsWhatTheLimitInForceGives(int watts, double expected) =>
            Assert.Equal(Min(expected), BatteryLifePlan.Start(40, 6, watts, (Min(75), Min(210))));

        [Fact]
        public void RestOfDeviceIsTheDefaultWithNoSamples() =>
            Assert.Equal(BatteryLifePlan.DefaultRestWatts, new RestOfDevice().Watts);

        [Fact]
        public void RestOfDeviceIsTheDefaultWithoutAnApuReading()
        {
            var rest = new RestOfDevice();
            for (double t = 0; t <= 20; t += 0.5) rest.Add(Start.AddSeconds(t), 20, null);
            Assert.Equal(BatteryLifePlan.DefaultRestWatts, rest.Watts);
            rest.Add(Start.AddSeconds(22), null, 12);
            Assert.Equal(BatteryLifePlan.DefaultRestWatts, rest.Watts);
        }

        [Fact]
        public void RestOfDeviceStartsAtTheFirstPairAndTakesTheFirstChange()
        {
            var rest = new RestOfDevice();
            rest.Add(Start, 20, 12);
            Assert.Equal(8.0, rest.Watts);
            Assert.False(rest.Learned);
            // The APU moves while the battery's reading stays: nothing is learned from that.
            rest.Add(Start.AddSeconds(1), 20, 9);
            Assert.Equal(8.0, rest.Watts);
            // The reading changes 2 s in: the figure is the new reading less the APU's mean since the first pair (9, 12).
            rest.Add(Start.AddSeconds(2), 22, 12);
            Assert.Equal(11.5, rest.Watts, 6);
            Assert.True(rest.Learned);
            // The same reading given twice (the shared metrics are up to 0.8 s old) changes nothing.
            rest.Add(Start.AddSeconds(2), 30, 12);
            Assert.Equal(11.5, rest.Watts, 6);
        }

        [Fact]
        public void RestOfDeviceIsTheDefaultAgainAfterALongSilence()
        {
            var rest = new RestOfDevice();
            rest.Add(Start, 15, 10);
            Assert.Equal(5.0, rest.Watts);
            // A reading that is missing still moves time on.
            rest.Add(Start.AddSeconds(9), 15, null);
            Assert.Equal(5.0, rest.Watts);
            rest.Add(Start.AddSeconds(11), 15, null);
            Assert.Equal(BatteryLifePlan.DefaultRestWatts, rest.Watts);
        }

        /// <summary>Pairs every 0.5 s from <paramref name="from"/> to <paramref name="to"/> s (both in), as Battery life's samples take them.</summary>
        private static void Feed(RestOfDevice rest, double from, double to, double device, double apu)
        {
            for (double t = from; t <= to; t += 0.5) rest.Add(Start.AddSeconds(t), device, apu);
        }

        [Fact]
        public void RestOfDeviceDoesNotRunAwayWhenTheLimitDropsBetweenSlowBatteryUpdates()
        {
            // A Go 2's battery reading changes every 30 s or so. The rest of the device draws 5 W throughout.
            var rest = new RestOfDevice();
            Feed(rest, 0, 29.5, 19.0, 14);
            Feed(rest, 30, 40, 19.1, 14);
            Assert.Equal(5.1, rest.Watts, 6);
            // The limit drops from 14 to 8 W at 40 s: the APU follows at once, the battery's reading stays at 19.1 W until
            // 60 s. Read as a pair, that would be 11.1 W for the rest of the device (and a lower ceiling, and a lower limit).
            rest.LimitMoved(Start.AddSeconds(40));
            for (double t = 40.5; t < 60; t += 0.5)
            {
                rest.Add(Start.AddSeconds(t), 19.1, 8);
                Assert.Equal(5.1, rest.Watts, 6);
            }
            // The reading follows: 13.1 W. Against the APU's 30 s (a third at 14 W) that is 3.1 W, against its last 2 s
            // 5.1 W; which one suits this battery is not known yet, so their mean, 4.1 W, and a third of the way to it.
            rest.Add(Start.AddSeconds(60), 13.1, 8);
            Assert.Equal(5.1 - 1.0 / 3, rest.Watts, 6);
            Feed(rest, 60.5, 89.5, 13.1, 8);
            Assert.Equal(5.1 - 1.0 / 3, rest.Watts, 6);
            // The next change is all at 8 W: back towards 5.
            Feed(rest, 90, 95, 13.0, 8);
            Assert.InRange(rest.Watts, 4.8, 4.9);
        }

        [Fact]
        public void ABrightnessStepIsFollowedWithinTwoChangesOfTheBatterysReading()
        {
            var rest = new RestOfDevice();
            // 5 W for the rest of the device, the reading changing every 30 s (15.0 / 15.1 W over a 10 W APU).
            Feed(rest, 0, 29.5, 15.0, 10);
            for (int k = 1; k <= 5; k++) Feed(rest, 30 * k, 30 * k + 29.5, k % 2 == 1 ? 15.1 : 15.0, 10);
            double before = rest.Watts;
            Assert.InRange(before, 5.0, 5.1);
            // The screen brightens: 2 W more. The first change lets in 1.5 W of it, a third of that...
            Feed(rest, 180, 209.5, 17.0, 10);
            Assert.Equal(before + 0.5, rest.Watts, 6);
            // ...and the second, agreeing with it, takes the step at once.
            Feed(rest, 210, 215, 17.1, 10);
            Assert.Equal(7.05, rest.Watts, 6);
        }

        [Fact]
        public void OneOddReadingMovesItByAtMostAThirdOfAStep()
        {
            var rest = new RestOfDevice();
            Feed(rest, 0, 29.5, 14.0, 10);
            for (int k = 1; k <= 3; k++) Feed(rest, 30 * k, 30 * k + 29.5, k % 2 == 1 ? 14.1 : 14.0, 10);
            double before = rest.Watts;
            // One reading 3 W out: half a watt in the figure.
            Feed(rest, 120, 149.5, 17.1, 10);
            double odd = rest.Watts;
            Assert.Equal(before + RestOfDevice.Share * RestOfDevice.StepWatts, odd, 6);
            // The next one doesn't agree: not a step, and the figure goes back.
            Feed(rest, 150, 179.5, 14.0, 10);
            Assert.True(rest.Watts < odd);
            Feed(rest, 180, 185, 14.1, 10);
            Assert.InRange(rest.Watts, 4.0, 4.35);
        }

        [Fact]
        public void AChangeSoonAfterAnotherCountsForLess()
        {
            var rest = new RestOfDevice();
            Feed(rest, 0, 29.5, 15.0, 10);
            for (int k = 1; k <= 3; k++) Feed(rest, 30 * k, 30 * k + 29.5, k % 2 == 1 ? 15.1 : 15.0, 10);
            Feed(rest, 120, 120.5, 15.0, 10);
            double before = rest.Watts;
            // Changes come every 30 s; one a second after the last stands for a thirtieth of that.
            rest.Add(Start.AddSeconds(121), 18.0, 10);
            Assert.InRange(rest.Watts - before, 0.01, 0.02);
        }

        [Fact]
        public void HowOftenTheBatterysReadingChangesIsKnownAfterAFewChanges()
        {
            var rest = new RestOfDevice();
            // Sampled every 0.5 s, the reading changes every 2 s.
            for (int i = 0; i <= 24; i++)
            {
                if (i < 21) Assert.Null(rest.DrawChangeSeconds);
                rest.Add(Start.AddSeconds(i * 0.5), 20 + i / 4, 12);
            }
            Assert.Equal(2.0, rest.DrawChangeSeconds!.Value, 6);
        }

        [Fact]
        public void RestOfDeviceIsNeverBelowTheMinimum()
        {
            var rest = new RestOfDevice();
            rest.Add(Start, 10, 10.5);
            Assert.Equal(RestOfDevice.MinRestWatts, rest.Watts);
        }

        [Fact]
        public void RestOfDeviceResetForgets()
        {
            var rest = new RestOfDevice();
            rest.Add(Start, 20, 10);
            rest.Reset();
            Assert.Equal(BatteryLifePlan.DefaultRestWatts, rest.Watts);
        }
    }
}
