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
        public void RestOfDeviceStartsAtTheFirstPairAndSmoothsTheNext()
        {
            var rest = new RestOfDevice();
            rest.Add(Start, 20, 12);
            Assert.Equal(8.0, rest.Watts);
            // 2 s later (one time constant) a pair 2 W higher: 63 % of the way there.
            rest.Add(Start.AddSeconds(2), 22, 12);
            Assert.Equal(8 + 2 * (1 - Math.Exp(-1)), rest.Watts, 6);
            // The same reading given twice (the shared metrics are up to 0.8 s old) changes nothing.
            double before = rest.Watts;
            rest.Add(Start.AddSeconds(2), 30, 12);
            Assert.Equal(before, rest.Watts);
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

        [Fact]
        public void RestOfDeviceFollowsAStepWithinSeconds()
        {
            var rest = new RestOfDevice();
            for (double t = -10; t <= 0; t += 0.5) rest.Add(Start.AddSeconds(t), 14, 10);
            Assert.Equal(4.0, rest.Watts, 6);
            // The screen brightened: 4 W more. Two thirds of it shows after 2 s, nearly all after 5 s.
            for (double t = 0.5; t <= 5; t += 0.5) rest.Add(Start.AddSeconds(t), 18, 10);
            Assert.InRange(rest.Watts, 7.6, 8.0);
            var early = new RestOfDevice();
            early.Add(Start, 14, 10);
            for (double t = 0.5; t <= 2; t += 0.5) early.Add(Start.AddSeconds(t), 18, 10);
            Assert.InRange(early.Watts, 6.4, 6.7);
        }

        [Fact]
        public void OneOddReadingMovesItLittle()
        {
            var rest = new RestOfDevice();
            for (double t = 0; t <= 5; t += 0.5) rest.Add(Start.AddSeconds(t), 14, 10);
            // 3 W out for one sample: under 0.7 W in the figure, and under 0.25 W again 2.5 s later.
            rest.Add(Start.AddSeconds(5.5), 17, 10);
            Assert.InRange(rest.Watts, 4.0, 4.7);
            for (double t = 6; t <= 8; t += 0.5) rest.Add(Start.AddSeconds(t), 14, 10);
            Assert.InRange(rest.Watts, 4.0, 4.25);
        }

        [Fact]
        public void AfterALimitMoveThePairsWaitForTheBatterysReading()
        {
            var rest = new RestOfDevice();
            for (double t = 0; t <= 5; t += 0.5) rest.Add(Start.AddSeconds(t), 20, 14);
            Assert.Equal(6.0, rest.Watts, 6);
            // The limit drops 4 W at 5 s. The APU reads 10 W at once; the battery's reading stays at 20 until 7.5 s.
            rest.LimitMoved(Start.AddSeconds(5));
            for (double t = 5.5; t <= 7; t += 0.5)
            {
                rest.Add(Start.AddSeconds(t), 20, 10);
                // Not 10 W: the limit's own move is not the rest of the device.
                Assert.Equal(6.0, rest.Watts, 6);
            }
            rest.Add(Start.AddSeconds(7.5), 16, 10);
            Assert.Equal(6.0, rest.Watts, 6);
        }

        [Fact]
        public void ABatteryReadingThatStaysTheSameCountsAgainAfterTheLongestLag()
        {
            var rest = new RestOfDevice();
            for (double t = 0; t <= 5; t += 0.5) rest.Add(Start.AddSeconds(t), 20, 14);
            // The limit moved by so little that the battery's reading reads the same: its pairs count again after 4 s.
            rest.LimitMoved(Start.AddSeconds(5));
            for (double t = 5.5; t < 9; t += 0.5) rest.Add(Start.AddSeconds(t), 20, 13);
            Assert.Equal(6.0, rest.Watts, 6);
            rest.Add(Start.AddSeconds(9), 20, 13);
            Assert.InRange(rest.Watts, 6.1, 7.0);
        }

        [Fact]
        public void AChangedBatteryReadingStillWaitsOutTheShortestLag()
        {
            var rest = new RestOfDevice();
            for (double t = 0; t <= 5; t += 0.5) rest.Add(Start.AddSeconds(t), 20, 14);
            rest.LimitMoved(Start.AddSeconds(5));
            // A reading that changed half a second after the move may have been taken before the chip followed.
            rest.Add(Start.AddSeconds(5.5), 19, 10);
            Assert.Equal(6.0, rest.Watts, 6);
            rest.Add(Start.AddSeconds(6), 16, 10);
            Assert.Equal(6.0, rest.Watts, 6);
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
