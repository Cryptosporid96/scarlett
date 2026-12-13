using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class DynamicPowerTests
    {
        private const int Target = 60, Floor = 5, Ceiling = 30;

        // 60 fps target: clearly below is under 58, far below under 51, well above over 63.
        private static readonly DynamicSample Below = new(55, 99);
        private static readonly DynamicSample FarBelow = new(45, 99);
        private static readonly DynamicSample AtTargetBusy = new(59, 99);
        private static readonly DynamicSample AtTargetFree = new(60, 50);
        private static readonly DynamicSample WellAbove = new(70, 100);

        private static int Step(DynamicPower rule, int limit, DynamicSample sample) => rule.Next(limit, Target, sample, Floor, Ceiling);

        /// <summary>Calm checks until the rule lowers the limit; returns how many it took.</summary>
        private static int ChecksUntilLowered(DynamicPower rule, ref int limit)
        {
            for (int n = 1; n <= 1000; n++)
            {
                int next = Step(rule, limit, AtTargetFree);
                if (next < limit)
                {
                    Assert.Equal(limit - DynamicPower.LowerStep, next);
                    limit = next;
                    return n;
                }
                Assert.Equal(limit, next);
            }
            throw new Xunit.Sdk.XunitException("The limit never came down.");
        }

        [Fact]
        public void ClearlyBelowRaisesByTwo() => Assert.Equal(12, Step(new DynamicPower(), 10, Below));

        [Fact]
        public void FarBelowRaisesByFour() => Assert.Equal(14, Step(new DynamicPower(), 10, FarBelow));

        [Fact]
        public void ARaiseNeverGoesPastTheCeiling()
        {
            var rule = new DynamicPower();
            Assert.Equal(30, Step(rule, 28, FarBelow));
            Assert.Equal(30, Step(rule, 29, Below));
            Assert.Equal(30, Step(rule, 30, FarBelow));
        }

        [Fact]
        public void AtTargetWithABusyGpuHolds()
        {
            var rule = new DynamicPower();
            for (int i = 0; i < 50; i++) Assert.Equal(10, Step(rule, 10, AtTargetBusy));
        }

        [Fact]
        public void AtTargetWithAFreeGpuLowersByOneAfterCalmChecks()
        {
            var rule = new DynamicPower();
            for (int i = 1; i < DynamicPower.CalmChecks; i++) Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(9, Step(rule, 10, AtTargetFree));
            // The calm count starts over after a lowering.
            for (int i = 1; i < DynamicPower.CalmChecks; i++) Assert.Equal(9, Step(rule, 9, AtTargetFree));
            Assert.Equal(8, Step(rule, 9, AtTargetFree));
        }

        [Fact]
        public void ABusyCheckStartsTheCalmCountOver()
        {
            var rule = new DynamicPower();
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetBusy));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(9, Step(rule, 10, AtTargetFree));
        }

        [Fact]
        public void NoGpuReadingCountsAsNotBusy()
        {
            var rule = new DynamicPower();
            var sample = new DynamicSample(60, null);
            Assert.Equal(10, Step(rule, 10, sample));
            Assert.Equal(10, Step(rule, 10, sample));
            Assert.Equal(9, Step(rule, 10, sample));
        }

        [Fact]
        public void NoFrameRateHoldsAndStartsTheCalmCountOver()
        {
            var rule = new DynamicPower();
            var loading = new DynamicSample(null, 20);
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, loading));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(9, Step(rule, 10, AtTargetFree));
            for (int i = 0; i < 20; i++) Assert.Equal(9, Step(rule, 9, loading));
        }

        [Fact]
        public void WellAboveTheTargetLowersEvenWithTheGpuAtFull()
        {
            var rule = new DynamicPower();
            Assert.Equal(10, Step(rule, 10, WellAbove));
            Assert.Equal(10, Step(rule, 10, WellAbove));
            Assert.Equal(9, Step(rule, 10, WellAbove));
        }

        [Fact]
        public void NoLoweringForHoldChecksAfterARaise()
        {
            var rule = new DynamicPower();
            int limit = Step(rule, 10, Below);
            Assert.Equal(12, limit);
            Assert.Equal(DynamicPower.HoldChecks + 1, ChecksUntilLowered(rule, ref limit));
            Assert.Equal(11, limit);
        }

        [Fact]
        public void TheHoldDoublesWhenARaiseFollowsTheRulesOwnLowering()
        {
            var rule = new DynamicPower();
            int limit = 12;
            // Nothing raised yet: the first lowering needs only the calm checks.
            Assert.Equal(DynamicPower.CalmChecks, ChecksUntilLowered(rule, ref limit));
            foreach (int hold in new[] { 30, 60, 120, DynamicPower.MaxHoldChecks, DynamicPower.MaxHoldChecks })
            {
                // The watt taken was needed: raised on the very next check.
                int raised = Step(rule, limit, Below);
                Assert.Equal(limit + DynamicPower.RaiseStep, raised);
                limit = raised;
                Assert.Equal(hold + 1, ChecksUntilLowered(rule, ref limit));
            }
        }

        [Fact]
        public void ARaiseLaterThanBounceChecksDoesNotDoubleTheHold()
        {
            var rule = new DynamicPower();
            int limit = 12;
            ChecksUntilLowered(rule, ref limit);
            for (int i = 0; i < DynamicPower.BounceChecks; i++) Assert.Equal(limit, Step(rule, limit, AtTargetBusy));
            limit = Step(rule, limit, Below);
            Assert.Equal(DynamicPower.HoldChecks + 1, ChecksUntilLowered(rule, ref limit));
        }

        [Fact]
        public void TheHoldGoesBackToNormalAfterALoweringThatSticks()
        {
            var rule = new DynamicPower();
            int limit = 12;
            ChecksUntilLowered(rule, ref limit);
            limit = Step(rule, limit, Below);                               // bounce: hold 30
            Assert.Equal(31, ChecksUntilLowered(rule, ref limit));
            limit = Step(rule, limit, Below);                               // bounce: hold 60
            Assert.Equal(61, ChecksUntilLowered(rule, ref limit));
            // This lowering holds: more than BounceChecks checks at the target with nothing to raise for.
            for (int i = 0; i <= DynamicPower.BounceChecks; i++) Assert.Equal(limit, Step(rule, limit, AtTargetBusy));
            limit = Step(rule, limit, Below);
            Assert.Equal(DynamicPower.HoldChecks + 1, ChecksUntilLowered(rule, ref limit));
        }

        [Fact]
        public void AboveTheCeilingComesDownAtOnce()
        {
            Assert.Equal(12, new DynamicPower().Next(25, Target, FarBelow, Floor, 12));
            Assert.Equal(12, new DynamicPower().Next(25, Target, AtTargetFree, Floor, 12));
            Assert.Equal(12, new DynamicPower().Next(25, Target, new DynamicSample(null, null), Floor, 12));
        }

        [Fact]
        public void ACeilingBelowTheFloorGivesTheFloor()
        {
            Assert.Equal(Floor, new DynamicPower().Next(10, Target, FarBelow, Floor, 3));
            Assert.Equal(Floor, new DynamicPower().Next(3, Target, new DynamicSample(null, null), Floor, Ceiling));
        }

        [Fact]
        public void NeverBelowTheFloor()
        {
            var rule = new DynamicPower();
            for (int i = 0; i < 20; i++) Assert.Equal(Floor, Step(rule, Floor, WellAbove));
        }

        [Fact]
        public void ResetForgets()
        {
            var rule = new DynamicPower();
            Step(rule, 10, AtTargetFree);
            Step(rule, 10, AtTargetFree);
            rule.Reset();
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(9, Step(rule, 10, AtTargetFree));

            // A raise's hold is forgotten too.
            rule = new DynamicPower();
            int limit = Step(rule, 10, Below);
            rule.Reset();
            Assert.Equal(DynamicPower.CalmChecks, ChecksUntilLowered(rule, ref limit));
        }

        /// <summary>
        /// A game that makes 6 fps per watt (60 fps needs 10 W), optionally capped by a frame limit, with or without a GPU
        /// reading. The GPU's share is the frame rate drawn over the frame rate the watts could give.
        /// </summary>
        private static List<int> Simulate(double fpsPerWatt, double? cap, bool gpuReading, int start, int checks = 400)
        {
            var rule = new DynamicPower();
            var limits = new List<int>();
            int limit = start;
            for (int i = 0; i < checks; i++)
            {
                double could = fpsPerWatt * limit;
                double fps = cap is double c ? Math.Min(c, could) : could;
                limit = Step(rule, limit, new DynamicSample(fps, gpuReading ? 100 * fps / could : null));
                limits.Add(limit);
            }
            return limits;
        }

        [Theory]
        [InlineData(6.0, 60.0, true, 25, 10)]    // capped at the target, GPU read
        [InlineData(6.0, 60.0, false, 25, 10)]   // capped, no GPU reading: tries a watt lower now and then
        [InlineData(6.0, null, true, 25, 10)]    // no frame limit: the GPU stays at 100 %
        [InlineData(4.0, null, true, 8, 15)]     // starts too low and climbs
        public void ASimulatedGameSettlesNearTheLowestLimitThatHoldsTheTarget(double fpsPerWatt, double? cap, bool gpuReading,
            int start, int lowestHolding)
        {
            var settled = Simulate(fpsPerWatt, cap, gpuReading, start).Skip(100).ToList();
            Assert.InRange(settled.Min(), lowestHolding - 1, lowestHolding + 2);
            Assert.InRange(settled.Max(), lowestHolding - 1, lowestHolding + 2);
            Assert.True(settled.Max() - settled.Min() <= 2, $"{settled.Min()}..{settled.Max()} W");
        }

        [Fact]
        public void AGameOnTheEdgeIsTriedLessAndLessOften()
        {
            // Capped at 60 with no GPU reading: 10 W holds, 9 W does not, so every lowering to 9 W bounces back.
            var limits = Simulate(6.0, 60.0, false, 10, 1000);
            var bounces = new List<int>();
            for (int i = 1; i < limits.Count; i++)
                if (limits[i] > limits[i - 1]) bounces.Add(i);
            Assert.True(bounces.Count >= 3);
            for (int i = 2; i < bounces.Count; i++)
                Assert.True(bounces[i] - bounces[i - 1] >= bounces[i - 1] - bounces[i - 2]);
            Assert.True(bounces[^1] - bounces[^2] > DynamicPower.MaxHoldChecks);
        }
    }
}
