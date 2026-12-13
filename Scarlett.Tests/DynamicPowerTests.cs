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
        /// the watts are what holds it back and at 60 % once they are not. <paramref name="noise"/> adds a wobble to every
        /// reading.
        /// </summary>
        private static Func<int, (double Fps, double Gpu)> CpuBound(double cap, Wobble? noise = null) =>
            watts => (Math.Min(cap, 6.0 * watts) + (noise?.Next(4) ?? 0), 6.0 * watts < cap ? 99 : 60);

        /// <summary>Checks at which the limit went up, counting the first check against <paramref name="start"/>.</summary>
        private static List<int> Raises(int start, List<int> limits)
        {
            var raises = new List<int>();
            for (int i = 0; i < limits.Count; i++)
                if (limits[i] > (i == 0 ? start : limits[i - 1])) raises.Add(i);
            return raises;
        }

        /// <summary>Checks at which the limit changed, counting the first check against <paramref name="start"/>.</summary>
        private static List<int> Changes(int start, List<int> limits)
        {
            var changes = new List<int>();
            for (int i = 0; i < limits.Count; i++)
                if (limits[i] != (i == 0 ? start : limits[i - 1])) changes.Add(i);
            return changes;
        }

        /// <summary>
        /// A fixed, repeatable wobble: a linear congruential generator (the Numerical Recipes constants) started from a
        /// scrambled seed, giving a uniform value in −amplitude..+amplitude per call.
        /// </summary>
        private sealed class Wobble
        {
            private uint _state;
            public Wobble(int seed) => _state = unchecked((uint)seed * 2654435761u);
            public double Next(double amplitude)
            {
                _state = unchecked(_state * 1664525u + 1013904223u);
                return (_state / 4294967296.0 * 2.0 - 1.0) * amplitude;
            }
        }

        [Fact]
        public void ACpuBoundGameDoesNotKeepTheWattsItCannotUse()
        {
            // Target 120, the game stops at 70 (12 W gives 72, so 70). 70 is far below 120: 15 → 19 W, three checks to
            // judge it, 70 again, so back to 15 W, working to 70. Down a watt every three checks to 11 W (66 fps), which
            // is taken back once its three readings are in: from then on 12 W, with a 2 W probe and an 11 W try now and
            // then, each less often.
            var (limits, reachable) = Run(new DynamicPower(), CpuBound(70), HighTarget, 15, 600);

            Assert.Equal(new[] { 19, 19, 19, 15 }, limits.Take(4));
            Assert.Equal(15 + DynamicPower.BigRaiseStep, limits.Max());
            // After the first 60 checks: 14 W or less (12 W plus a 2 W probe at most).
            Assert.All(limits.Skip(60), limit => Assert.True(limit <= 14, $"{limit} W"));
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
            // 3 fps per watt, GPU busy: 15 → 19 → 23 → 27 → 31 → 35 W, each raise judged after three checks and the next
            // raise on the same check. 105 fps is still clearly below 120 but there is nothing left to raise.
            var (limits, reachable) = Run(new DynamicPower(), w => (3.0 * w, 99), HighTarget, 15, 300);
            Assert.Equal(new[] { 19, 19, 19, 23, 23, 23, 27, 27, 27, 31, 31, 31, 35 }, limits.Take(13));
            Assert.All(limits.Skip(12), limit => Assert.Equal(SimCeiling, limit));
            Assert.All(reachable, r => Assert.Null(r));
        }

        [Fact]
        public void AGpuBoundGameWithShrinkingGainsClimbsUntilItIsAtTheTarget()
        {
            // 20 × √W, GPU busy: 15 → 19 → 23 → 27 W (77.5 → 103.9 fps, 4 W steps), then 2 W steps: 29 W 107.7,
            // 31 W 111.4, 33 W 114.9, 35 W 118.3. The last step gains under 3 %, but 118.3 is not clearly below 120
            // (that is under 116.4): the target is reached, so the rule keeps 35 W.
            var (limits, reachable) = Run(new DynamicPower(), w => (20 * Math.Sqrt(w), 99), HighTarget, 15, 600);
            Assert.Equal(new[] { 19, 19, 19, 23, 23, 23, 27, 27, 27, 29, 29, 29, 31, 31, 31, 33, 33, 33, 35 }, limits.Take(19));
            Assert.All(limits.Skip(18), limit => Assert.Equal(SimCeiling, limit));
            Assert.All(reachable, r => Assert.Null(r));
        }

        [Fact]
        public void AReachableTargetSettlesAtTheLowestLimitThatHoldsItWithNoReachableRate()
        {
            // 6 fps per watt (60 fps at 10 W), up to 200; the GPU at 99 % up to the target's watts, less with more headroom.
            // 5 → 9 → 11 W (30, 54, 66 fps: each a gain), then down to 10 W (60 fps, GPU busy) after the hold.
            var (limits, reachable) = Run(new DynamicPower(),
                w => (Math.Min(200, 6.0 * w), Math.Min(99, 100 * 60 / (6.0 * w))), Target, 5, 400);
            Assert.Equal(new[] { 9, 9, 9, 11 }, limits.Take(4));
            Assert.All(limits.Skip(100), limit => Assert.Equal(10, limit));
            Assert.All(reachable, r => Assert.Null(r));
        }

        [Fact]
        public void AHeavierSceneBringsTheLimitDownToWhatTheLowerRateNeeds()
        {
            var rule = new DynamicPower();
            var (before, _) = Run(rule, CpuBound(70), HighTarget, 15, 300);
            // Now the game stops at 50: clearly below the reachable 70, so it is dropped and the rule raises, which gives
            // 50 again: back, working to 50, and down to 9 W (54, so 50); 8 W (48) is taken back.
            var (limits, reachable) = Run(rule, CpuBound(50), HighTarget, before[^1], 600);
            Assert.All(limits.Skip(300), limit => Assert.True(limit <= 11, $"{limit} W"));
            Assert.InRange(limits[^1], 9 - 1, 9 + 1);
            Assert.Equal(50, reachable[^1]);
        }

        [Fact]
        public void ALighterSceneKeepsItsWattsAndTheNextProbeFindsTheHigherRate()
        {
            var rule = new DynamicPower();
            var (before, _) = Run(rule, CpuBound(70), HighTarget, 15, 300);
            int start = before[^1];
            // Now the game stops at 100. At 12 W it runs 72 with the GPU busy: no room, so the rule does not lower, and
            // the reachable rate creeps up with the average rather than jumping. The next probe gains and the climb runs
            // to where 100 stops rising.
            var (limits, reachable) = Run(rule, CpuBound(100), HighTarget, start, 600);
            Assert.Equal(70, reachable[0]);
            int firstRaise = Raises(start, limits)[0];
            Assert.All(limits.Take(firstRaise), limit => Assert.True(limit >= start, $"{limit} W below {start} W"));
            Assert.InRange(limits[^1], 17 - 1, 17 + 1);
            Assert.Equal(100, reachable[^1]);
        }

        // ---- Noise ----

        public static readonly TheoryData<int> Seeds = new() { 1, 2, 3 };

        [Theory]
        [MemberData(nameof(Seeds))]
        public void ANoisyCpuBoundGameSettlesWithoutHunting(int seed)
        {
            // 70 ± 4 fps above 12 W (6 fps per watt ± 4 below), target 120, six minutes.
            var (limits, reachable) = Run(new DynamicPower(), CpuBound(70, new Wobble(seed)), HighTarget, 15, 180);

            Assert.All(limits, limit => Assert.True(limit <= 15 + DynamicPower.BigRaiseStep, $"{limit} W"));
            // After the first minute: the first no-gain verdict comes at check 3, so probes are due about 15 + 3, then
            // 30 + 3, 60 + 3 and 120 + 3 checks after the one before: two of them (checks ~51 and ~114) fall in checks
            // 30..179, two changes each. The tries at 11 W follow the hold (30, then 60, then 120 checks after the last
            // one was taken back): two of them, two changes each, plus the taking back of the first try when its 66 fps
            // is only seen as clearly below 70 after check 30. So at most 9 changes.
            int late = Changes(15, limits).Count(i => i >= 30);
            Assert.True(late <= 9, $"{late} changes after the first minute");
            Assert.All(reachable.Skip(30), r => Assert.InRange(r ?? 0, 70 - 2, 70 + 2));
        }

        [Theory]
        [MemberData(nameof(Seeds))]
        public void ANoisyGpuBoundGameClimbsToTheCeilingAndStays(int seed)
        {
            var noise = new Wobble(seed);
            var (limits, _) = Run(new DynamicPower(), w => (3.0 * w + noise.Next(4), 99), HighTarget, 15, 180);
            int reached = limits.IndexOf(SimCeiling);
            Assert.InRange(reached, 0, 12);
            Assert.All(limits.Skip(reached), limit => Assert.Equal(SimCeiling, limit));
        }

        [Theory]
        [MemberData(nameof(Seeds))]
        public void ANoisyReachableTargetSettlesNearTheLimitThatHoldsIt(int seed)
        {
            // 6 fps per watt ± 4 up to 200, target 60 (10 W), the GPU at 99 % below 60 fps and 60 % above.
            var noise = new Wobble(seed);
            var (limits, _) = Run(new DynamicPower(),
                w => (Math.Min(200, 6.0 * w) + noise.Next(4), 6.0 * w < 60 ? 99 : 60), Target, 15, 180);
            // After the first minute, each try below 12 W is a step at a time (12 → 11 → 10, sometimes 9) and one raise
            // back, at most four changes, and the hold doubles each time (30, then 60, then 120 checks): two tries.
            int late = Changes(15, limits).Count(i => i >= 30);
            Assert.True(late <= 8, $"{late} changes after the first minute");
            // Never sits below 10 W: a check below it is followed by a raise.
            for (int i = 30; i + 1 < limits.Count; i++)
                Assert.False(limits[i] < 10 && limits[i + 1] < 10, $"checks {i} and {i + 1} below 10 W");
        }

        [Theory]
        [InlineData(3)]
        [InlineData(4)]
        public void AHeavierSceneRightAfterARaiseIsNotReadAsWattsNotHelping(int dropChecks)
        {
            // Target 60, 15 W at 50 fps: raise to 19 W. The game then runs 45 whatever the watts for dropChecks checks,
            // then 3 fps per watt again. The raise is judged on 45 against 50: clearly worse, so it is kept, no
            // reachable rate, and the rule raises again from 45 (to 23 W, 69 fps).
            var rule = new DynamicPower();
            int limit = 15;
            var limits = new List<int>();
            for (int i = 0; i < 40; i++)
            {
                double fps = i == 0 ? 50 : i <= dropChecks ? 45 : 3.0 * limit;
                limit = rule.Next(limit, Target, new DynamicSample(fps, 99), SimFloor, SimCeiling);
                limits.Add(limit);
                Assert.Null(rule.Reachable);
            }
            Assert.All(limits, l => Assert.True(l >= 19, $"back to {l} W"));
            Assert.Equal(23, limits[3]);
        }

        [Fact]
        public void AReachableRateIsDroppedAtOnceWhenTheAverageFallsClearlyBelowIt()
        {
            var rule = new DynamicPower();
            int Next(int limit, double fps) => rule.Next(limit, HighTarget, new DynamicSample(fps, 99), SimFloor, SimCeiling);
            // 70 fps whatever the watts: 15 → 19, three checks, back to 15 at 70.
            Assert.Equal(19, Next(15, 70));
            Assert.Equal(19, Next(19, 70));
            Assert.Equal(19, Next(19, 70));
            Assert.Equal(15, Next(19, 70));
            Assert.Equal(70, rule.Reachable);
            // A probe that gives nothing doubles the probe wait to 30.
            int checks = 0;
            while (Next(15, 70) == 15) checks++;
            Assert.Equal(DynamicPower.HoldChecks - 1, checks);
            Assert.Equal(17, Next(17, 70));
            Assert.Equal(17, Next(17, 70));
            Assert.Equal(15, Next(17, 70));
            // A heavier scene: once three readings at 15 W average 60, the reachable rate is gone and the rule raises at
            // once against 120.
            Assert.Equal(15, Next(15, 60));
            Assert.Equal(15, Next(15, 60));
            Assert.Equal(19, Next(15, 60));
            Assert.Null(rule.Reachable);
            // 60 whatever the watts: a new reachable rate, and the probe wait is back to HoldChecks, not 30.
            Assert.Equal(19, Next(19, 60));
            Assert.Equal(19, Next(19, 60));
            Assert.Equal(15, Next(19, 60));
            Assert.Equal(60, rule.Reachable);
            checks = 0;
            while (Next(15, 60) == 15) checks++;
            Assert.Equal(DynamicPower.HoldChecks - 1, checks);
        }

        [Fact]
        public void AVerdictWaitsForAFullWindow()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            // 55 fps again after the raise: no gain, but only once AverageChecks readings at 12 W are in.
            for (int i = 1; i < DynamicPower.AverageChecks; i++) Assert.Equal(12, Step(rule, 12, Below));
            Assert.Equal(10, Step(rule, 12, Below));
            Assert.Equal(55, rule.Reachable);
        }

        [Fact]
        public void SkippedChecksAndChecksWithoutFrameDataDoNotCountTowardsTheWindow()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            rule.Skip();
            Assert.Equal(12, Step(rule, 12, new DynamicSample(null, 20)));
            Assert.Equal(12, Step(rule, 12, Below));
            rule.Skip();
            Assert.Equal(12, Step(rule, 12, Below));
            Assert.Equal(10, Step(rule, 12, Below));   // the third reading at 12 W
            Assert.Equal(55, rule.Reachable);
        }

        [Fact]
        public void AClearlyWorseVerdictKeepsTheRaiseAndSetsNoReachableRate()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            Assert.Equal(12, Step(rule, 12, FarBelow));
            Assert.Equal(12, Step(rule, 12, FarBelow));
            // 45 after 55: the scene got heavier. The raise stays, and 45 is far below 60, so up by four.
            Assert.Equal(16, Step(rule, 12, FarBelow));
            Assert.Null(rule.Reachable);
        }

        [Fact]
        public void TheReachableRateMovesWithTheAverageNotWithOneHighReading()
        {
            var rule = new DynamicPower();
            int Next(int limit, double fps) => rule.Next(limit, HighTarget, new DynamicSample(fps, 99), SimFloor, SimCeiling);
            int limit = Next(15, 70);
            for (int i = 0; i < 3; i++) limit = Next(limit, 70);
            Assert.Equal(15, limit);
            Assert.Equal(70, rule.Reachable);
            limit = Next(limit, 70);
            limit = Next(limit, 70);
            limit = Next(limit, 80);                    // one high reading: the average is 73.3, a tenth of the way
            Assert.Equal(70, rule.Reachable);
            var seen = new List<int?>();
            for (int i = 0; i < 8; i++)
            {
                limit = Next(limit, 73);
                seen.Add(rule.Reachable);
            }
            Assert.Equal(15, limit);
            Assert.Equal(new int?[] { 71, 71, 71, 72, 72, 72, 72, 72 }, seen);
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
            // The hold ran out while skipped: what is left is the verdict's window (its last check is the first calm one)
            // and the calm checks.
            Assert.Equal(DynamicPower.AverageChecks - 1 + DynamicPower.CalmChecks, ChecksUntilLowered(rule, ref limit));
        }

        [Fact]
        public void SkipAdvancesTheProbeWait()
        {
            var rule = new DynamicPower();
            Assert.Equal(12, Step(rule, 10, Below));
            for (int i = 1; i < DynamicPower.AverageChecks; i++) Assert.Equal(12, Step(rule, 12, Below));
            Assert.Equal(10, Step(rule, 12, Below));   // no gain: reachable 55, the probe wait starts
            for (int i = 1; i < DynamicPower.AverageChecks; i++) Assert.Equal(10, Step(rule, 10, Below));
            for (int i = DynamicPower.AverageChecks; i < DynamicPower.HoldChecks; i++) rule.Skip();
            // HoldChecks checks since the verdict and a full window at 10 W: the next check probes.
            Assert.Equal(12, Step(rule, 10, Below));
        }

        [Fact]
        public void TheReachableRateIsSetAfterNoGainAndClearedAtTheTarget()
        {
            var rule = new DynamicPower();
            int Next(int limit, double fps) => rule.Next(limit, HighTarget, new DynamicSample(fps, 99), SimFloor, SimCeiling);
            Assert.Equal(19, Next(15, 70));
            Assert.Null(rule.Reachable);
            Assert.Equal(19, Next(19, 70));
            Assert.Equal(19, Next(19, 70));
            Assert.Equal(15, Next(19, 70));
            Assert.Equal(70, rule.Reachable);
            // 118 is not clearly below 120 (that is under 116.4): cleared once three readings average that.
            Assert.Equal(15, Next(15, 118));
            Assert.Equal(15, Next(15, 118));
            Assert.Equal(70, rule.Reachable);
            Assert.Equal(15, Next(15, 118));
            Assert.Null(rule.Reachable);
        }

        [Fact]
        public void TheProbeWaitDoublesUpToMaxHoldChecks()
        {
            // 70 fps whatever the watts, GPU busy: at the reachable rate the rule holds, so only probes move the limit.
            var rule = new DynamicPower();
            int Next(int limit) => rule.Next(limit, HighTarget, new DynamicSample(70, 99), SimFloor, SimCeiling);
            Assert.Equal(19, Next(15));
            Assert.Equal(19, Next(19));
            Assert.Equal(19, Next(19));
            Assert.Equal(15, Next(19));
            foreach (int wait in new[] { 15, 30, 60, 120, DynamicPower.MaxHoldChecks, DynamicPower.MaxHoldChecks })
            {
                int checks = 0, limit;
                do { limit = Next(15); checks++; } while (limit == 15 && checks < 1000);
                Assert.Equal(wait, checks);
                Assert.Equal(17, limit);
                Assert.Equal(17, Next(17));
                Assert.Equal(17, Next(17));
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
            Assert.Equal(13, Step(rule, 13, Below));
            Assert.Equal(13, Step(rule, 13, Below));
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
            for (int i = 0; i < 5; i++) Assert.Equal(11, rule.Next(11, Target, Below, Floor, 11));
            Assert.Null(rule.Reachable);
        }

        [Fact]
        public void ResetForgetsTheReachableRate()
        {
            var rule = new DynamicPower();
            Step(rule, 10, Below);
            for (int i = 0; i < DynamicPower.AverageChecks; i++) Step(rule, 12, Below);
            Assert.Equal(55, rule.Reachable);
            rule.Reset();
            Assert.Null(rule.Reachable);
            Assert.Equal(12, Step(rule, 10, Below));   // clearly below 60 again: raises
        }
    }
}
