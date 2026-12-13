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
            // A rule each: with one rule the third check would judge the raise to 30 (55 then 45 fps: no gain) and go back.
            Assert.Equal(30, Step(new DynamicPower(), 28, FarBelow));
            Assert.Equal(30, Step(new DynamicPower(), 29, Below));
            var rule = new DynamicPower();
            Assert.Equal(30, Step(rule, 30, FarBelow));
            // At the ceiling there is nothing to raise: no verdict, no reachable rate.
            Assert.Equal(30, Step(rule, 30, FarBelow));
            Assert.Null(rule.Reachable);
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

        // ---- Gain-aware raising ----

        private const int HighTarget = 120, SimFloor = 5, SimCeiling = 35;

        /// <summary>
        /// Runs <paramref name="rule"/> for <paramref name="checks"/> checks against a game that gives (fps, GPU %) at a
        /// limit, feeding each returned limit back in. Returns the limit after each check and the reachable rate then.
        /// </summary>
        private static (List<int> Limits, List<int?> Reachable) Run(DynamicPower rule, Func<int, (double Fps, double Gpu)> game,
            int target, int start, int checks)
        {
            var limits = new List<int>();
            var reachable = new List<int?>();
            int limit = start;
            for (int i = 0; i < checks; i++)
            {
                var (fps, gpu) = game(limit);
                limit = rule.Next(limit, target, new DynamicSample(fps, gpu), SimFloor, SimCeiling);
                limits.Add(limit);
                reachable.Add(rule.Reachable);
            }
            return (limits, reachable);
        }

        /// <summary>
        /// A game held back by its CPU at <paramref name="cap"/> fps: 6 fps per watt below that, the GPU busy (99 %) while
        /// the watts are what holds it back and at 60 % once they are not.
        /// </summary>
        private static Func<int, (double Fps, double Gpu)> CpuBound(double cap) =>
            watts => (Math.Min(cap, 6.0 * watts), 6.0 * watts < cap ? 99 : 60);

        /// <summary>Checks at which the limit went up, counting the first check against <paramref name="start"/>.</summary>
        private static List<int> Raises(int start, List<int> limits)
        {
            var raises = new List<int>();
            for (int i = 0; i < limits.Count; i++)
                if (limits[i] > (i == 0 ? start : limits[i - 1])) raises.Add(i);
            return raises;
        }

        [Fact]
        public void ACpuBoundGameDoesNotKeepTheWattsItCannotUse()
        {
            // Target 120, the game stops at 70 (12 W gives 72, so 70). 70 is far below 120: 15 → 19 W, which gives 70 again,
            // so the rule goes back to 15 and works to 70. It lowers to 11 W (66 fps: clearly below 70), raises to 13 and
            // from there sits at 13 W, lowering to 12 and 11 less and less often, with a 2 W probe now and then.
            var (limits, reachable) = Run(new DynamicPower(), CpuBound(70), HighTarget, 15, 600);

            // The only 4 W raise is the first; every later raise is 2 W from 15 W or less (probes from the plateau, or
            // 11 → 13 when 11 W proves too few), so nothing goes past 19.
            Assert.Equal(15 + DynamicPower.BigRaiseStep, limits[0]);
            Assert.Equal(15, limits[1]);
            Assert.Equal(15 + DynamicPower.BigRaiseStep, limits.Max());

            // After the first 60 checks: 14 W or less, except single probe steps that are taken back at once.
            for (int i = 60; i < limits.Count; i++)
            {
                if (limits[i] <= 14) continue;
                Assert.Equal(limits[i - 1] + DynamicPower.RaiseStep, limits[i]);
                if (i + 1 < limits.Count) Assert.True(limits[i + 1] < limits[i], $"check {i}: {limits[i]} W held");
            }

            Assert.InRange(limits[^1], 12 - 1, 12 + 1);
            Assert.Equal(70, reachable[^1]);

            // Probes (and the 11 W tries) get rarer.
            var raises = Raises(15, limits);
            int early = raises.Count(i => i < 150), late = raises.Count(i => i >= limits.Count - 150);
            Assert.True(late < early, $"{early} raises in the first 150 checks, {late} in the last 150");
            Assert.True(late <= 2, $"{late} raises in the last 150 checks");
        }

        [Fact]
        public void AGpuBoundGameThatKeepsGainingClimbsToTheCeiling()
        {
            // 3 fps per watt, GPU busy: 15 → 19 → 23 → 27 → 31 → 35 W (45 → 105 fps, every step a clear gain, all far
            // below 120 until 31 W). 105 fps is still clearly below 120 but there is nothing left to raise.
            var (limits, reachable) = Run(new DynamicPower(), w => (3.0 * w, 99), HighTarget, 15, 300);
            Assert.Equal(new[] { 19, 23, 27, 31, 35 }, limits.Take(5));
            Assert.All(limits.Skip(4), limit => Assert.Equal(SimCeiling, limit));
            Assert.All(reachable, r => Assert.Null(r));
        }

        [Fact]
        public void AGpuBoundGameWithShrinkingGainsStopsWhereAStepGainsTooLittle()
        {
            // 20 × √W, GPU busy. Gains per step: 15 → 19 → 23 → 27 W are 4 W steps (77.5 → 103.9 fps), then 2 W steps:
            // 29 W 107.7 (needs 107.0), 31 W 111.4 (needs 110.9), 33 W 114.9 (needs 114.7), 35 W 118.32, which needs
            // 114.89 + 3.45 = 118.34: under 3 % is no gain, so it goes back to 33 W and probes 35 W less and less often.
            var (limits, reachable) = Run(new DynamicPower(), w => (20 * Math.Sqrt(w), 99), HighTarget, 15, 600);
            Assert.Equal(new[] { 19, 23, 27, 29, 31, 33, 35, 33 }, limits.Take(8));
            for (int i = 8; i < limits.Count; i++)
            {
                if (limits[i] == 33) continue;
                Assert.Equal(35, limits[i]);
                Assert.Equal(33, limits[i - 1]);
                if (i + 1 < limits.Count) Assert.Equal(33, limits[i + 1]);
            }
            Assert.True(limits.Skip(300).Count(l => l == 35) <= 2);
            Assert.Equal(118, reachable[^1]);
        }

        [Fact]
        public void AReachableTargetSettlesAtTheLowestLimitThatHoldsItWithNoReachableRate()
        {
            // 6 fps per watt (60 fps at 10 W), up to 200; the GPU at 99 % up to the target's watts, less with more headroom.
            // 5 → 9 → 11 W (30, 54, 66 fps: each a gain), then down to 10 W (60 fps, GPU busy) after the hold.
            var (limits, reachable) = Run(new DynamicPower(),
                w => (Math.Min(200, 6.0 * w), Math.Min(99, 100 * 60 / (6.0 * w))), Target, 5, 400);
            Assert.Equal(new[] { 9, 11 }, limits.Take(2));
            Assert.All(limits.Skip(100), limit => Assert.Equal(10, limit));
            Assert.All(reachable, r => Assert.Null(r));
        }

        [Fact]
        public void AHeavierSceneBringsTheLimitDownToWhatTheLowerRateNeeds()
        {
            var rule = new DynamicPower();
            var (before, _) = Run(rule, CpuBound(70), HighTarget, 15, 300);
            // Now the game stops at 50: the next raise gives 50 again, so the rule goes back and works to 50. 9 W gives 54
            // (so 50); 8 W gives 48, within the 2 fps margin of 50, so 8 W counts as holding it too.
            var (limits, reachable) = Run(rule, CpuBound(50), HighTarget, before[^1], 600);
            Assert.All(limits.Skip(300), limit => Assert.True(limit <= 10, $"{limit} W"));
            Assert.InRange(limits[^1], 9 - 1, 9 + 1);
            Assert.Equal(50, reachable[^1]);
        }

        [Fact]
        public void ALighterSceneKeepsItsWattsAndTheNextProbeFindsTheHigherRate()
        {
            var rule = new DynamicPower();
            var (before, _) = Run(rule, CpuBound(70), HighTarget, 15, 300);
            int start = before[^1];
            // Now the game stops at 100. At the old limit it runs faster than 70: the reachable rate follows it up, so
            // the rule does not lower for it. The next probe gains, the climb runs to where 100 stops rising.
            var (limits, reachable) = Run(rule, CpuBound(100), HighTarget, start, 600);
            Assert.True(reachable[0] > 70, $"reachable {reachable[0]}");
            int firstRaise = Raises(start, limits)[0];
            Assert.All(limits.Take(firstRaise), limit => Assert.True(limit >= start, $"{limit} W below {start} W"));
            Assert.InRange(limits[^1], 17 - 1, 17 + 1);
            Assert.Equal(100, reachable[^1]);
        }

        [Fact]
        public void AVerdictWaitsThroughACheckWithoutFrameData()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            Assert.Equal(12, Step(rule, 12, new DynamicSample(null, 20)));
            // 55 fps again after the raise: no gain, back to 10 W.
            Assert.Equal(10, Step(rule, 12, Below));
            Assert.Equal(55, rule.Reachable);
        }

        [Fact]
        public void SkipStartsTheCalmCountOver()
        {
            var rule = new DynamicPower();
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            rule.Skip();
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(10, Step(rule, 10, AtTargetFree));
            Assert.Equal(9, Step(rule, 10, AtTargetFree));
        }

        [Fact]
        public void SkipAdvancesTheHoldAfterARaise()
        {
            var rule = new DynamicPower();
            int limit = Step(rule, 10, Below);
            for (int i = 0; i < DynamicPower.HoldChecks; i++) rule.Skip();
            // The hold has run out while skipped: only the calm checks are left.
            Assert.Equal(DynamicPower.CalmChecks, ChecksUntilLowered(rule, ref limit));
        }

        [Fact]
        public void SkipKeepsAWaitingVerdictAndAdvancesTheProbeWait()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            rule.Skip();
            Assert.Equal(10, Step(rule, 12, Below));   // judged after the skip: no gain
            Assert.Equal(55, rule.Reachable);
            for (int i = 1; i < DynamicPower.HoldChecks; i++) rule.Skip();
            // HoldChecks checks since the verdict: the next check probes.
            Assert.Equal(12, Step(rule, 10, Below));
        }

        [Fact]
        public void TheReachableRateIsSetAfterNoGainAndClearedAtTheTarget()
        {
            var rule = new DynamicPower();
            Assert.Equal(19, rule.Next(15, HighTarget, new DynamicSample(70, 99), SimFloor, SimCeiling));
            Assert.Null(rule.Reachable);
            Assert.Equal(15, rule.Next(19, HighTarget, new DynamicSample(70, 99), SimFloor, SimCeiling));
            Assert.Equal(70, rule.Reachable);
            // 118 is not clearly below 120 (that is under 116.4).
            Assert.Equal(15, rule.Next(15, HighTarget, new DynamicSample(118, 99), SimFloor, SimCeiling));
            Assert.Null(rule.Reachable);
        }

        [Fact]
        public void TheProbeWaitDoublesUpToMaxHoldChecks()
        {
            // 70 fps whatever the watts, GPU busy: at the reachable rate the rule holds, so only probes move the limit.
            var rule = new DynamicPower();
            var stuck = new DynamicSample(70, 99);
            int Next(int limit) => rule.Next(limit, HighTarget, stuck, SimFloor, SimCeiling);
            Assert.Equal(19, Next(15));
            Assert.Equal(15, Next(19));
            foreach (int wait in new[] { 15, 30, 60, 120, DynamicPower.MaxHoldChecks, DynamicPower.MaxHoldChecks })
            {
                int checks = 0, limit;
                do { limit = Next(15); checks++; } while (limit == 15 && checks < 1000);
                Assert.Equal(wait, checks);
                Assert.Equal(17, limit);
                Assert.Equal(15, Next(17));            // the probe gave nothing: back
                Assert.Equal(70, rule.Reachable);
            }
        }

        [Fact]
        public void AVerdictIsDroppedWhenTheLimitIsNotTheRaisedOne()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            // Someone else set 11 W: the raise to 12 is not judged, and 11 W at 55 fps raises as usual.
            Assert.Equal(13, Step(rule, 11, Below));
            // The climb started over at 11 W: no gain goes back to 11, not 10.
            Assert.Equal(11, Step(rule, 13, Below));
            Assert.Equal(55, rule.Reachable);
        }

        [Fact]
        public void ACeilingThatComesDownMidClimbDropsTheVerdict()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            Assert.Equal(11, rule.Next(12, Target, Below, Floor, 11));
            // At the ceiling and still below the target: nothing to raise, nothing to judge.
            Assert.Equal(11, rule.Next(11, Target, Below, Floor, 11));
            Assert.Equal(11, rule.Next(11, Target, Below, Floor, 11));
            Assert.Null(rule.Reachable);
        }

        [Fact]
        public void ResetForgetsTheReachableRate()
        {
            var rule = new DynamicPower();
            Step(rule, 10, Below);
            Step(rule, 12, Below);
            Assert.Equal(55, rule.Reachable);
            rule.Reset();
            Assert.Null(rule.Reachable);
            Assert.Equal(12, Step(rule, 10, Below));   // clearly below 60 again: raises
        }
    }
}
