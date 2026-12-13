using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class PowerLimitRulesTests
    {
        [Theory]
        [InlineData(0, 1, 5)]    // not set: up to the floor
        [InlineData(0, -1, 0)]
        [InlineData(5, 1, 6)]
        [InlineData(5, -1, 0)]   // below the floor: not set
        [InlineData(6, -1, 5)]
        [InlineData(7, -1, 6)]
        [InlineData(34, 1, 35)]
        [InlineData(35, 1, 35)]  // the maximum is a stop
        public void StepsThroughARangeThatStartsAtFiveWatts(int watts, int dir, int expected) =>
            Assert.Equal(expected, PowerLimitRules.Step(watts, dir, 5, 35));

        [Theory]
        [InlineData(0, 1, 7)]
        [InlineData(7, -1, 0)]
        [InlineData(7, 1, 8)]
        [InlineData(30, 1, 30)]
        public void StepsThroughARangeThatStartsAtSevenWatts(int watts, int dir, int expected) =>
            Assert.Equal(expected, PowerLimitRules.Step(watts, dir, 7, 30));

        // A limit saved where the floor is 5 W, loaded where it is 7 W: it is written at 7 W, so it steps from there.
        [Theory]
        [InlineData(5, 1, 8)]
        [InlineData(6, 1, 8)]
        [InlineData(5, -1, 0)]
        [InlineData(6, -1, 0)]
        public void ALimitBelowTheFloorStepsFromTheFloor(int watts, int dir, int expected) =>
            Assert.Equal(expected, PowerLimitRules.Step(watts, dir, 7, 35));

        [Theory]
        [InlineData(5, 7, 7)]    // below the floor: the floor, as it is written
        [InlineData(6, 7, 7)]
        [InlineData(5, 5, 5)]
        [InlineData(7, 7, 7)]
        [InlineData(20, 7, 20)]
        [InlineData(0, 7, 0)]    // Windows decides
        [InlineData(-1, 7, -1)]  // the normal limit
        public void ASavedLimitAppliesAtTheFloorOrAbove(int watts, int min, int expected) =>
            Assert.Equal(expected, PowerLimitRules.AsApplied(watts, min));

        [Theory]
        [InlineData(5, 7, 35, 7)]
        [InlineData(5, 5, 35, 5)]
        [InlineData(40, 7, 30, 30)]
        [InlineData(15, 7, 30, 15)]
        [InlineData(0, 7, 30, 0)]
        [InlineData(-1, 7, 30, -1)]
        public void WhatIsWrittenStaysInsideTheRange(int watts, int min, int max, int expected) =>
            Assert.Equal(expected, PowerLimitRules.Written(watts, min, max));

        // ── PowerApply: what a tick writes ──────────────────────────────

        private static readonly TimeSpan Enforce = TimeSpan.FromSeconds(5), NoGap = TimeSpan.Zero, HelperGap = TimeSpan.FromSeconds(6);
        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

        private static ApplyStep Decide(int target, bool dynamic, int applied, bool appliedDynamic, double sinceApply = 1, double sinceDynamicWrite = 1,
            bool sameSource = true, bool sameLevel = true, TimeSpan? gap = null) =>
            PowerApply.Decide(target, sameSource, sameLevel, dynamic, applied, appliedDynamic, S(sinceApply), S(sinceDynamicWrite), Enforce, gap ?? NoGap);

        [Fact]
        public void LeavingAWayIsAFullApplyEvenAtTheSameWatts()
        {
            // Dynamic left the limit at 9 W; the profile's own limit is 9 W too. Still a change, and not a way's write:
            // PowerService then calls the backend's full Apply (the plan and the fan mode for 9 W).
            var step = Decide(target: 9, dynamic: false, applied: 9, appliedDynamic: true);
            Assert.Equal(new ApplyStep(Write: true, Changed: true, Move: false, Entering: false), step);
            // And at another limit.
            Assert.Equal(new ApplyStep(true, true, false, false), Decide(17, false, 9, true));
        }

        [Fact]
        public void EnteringAWayGoesTheFullWayOnce()
        {
            Assert.Equal(new ApplyStep(true, true, false, true), Decide(15, dynamic: true, applied: 15, appliedDynamic: false));
            // Another power source inside a way: the full way again, not a move.
            Assert.Equal(new ApplyStep(true, true, false, true), Decide(15, true, 15, true, sameSource: false));
            // After that a move writes the limit alone.
            Assert.Equal(new ApplyStep(true, true, true, false), Decide(13, true, 15, true));
        }

        [Fact]
        public void TheSameLimitIsWrittenAgainOnlyWhenItIsDue()
        {
            Assert.False(Decide(15, true, 15, true, sinceApply: 2).Write);
            Assert.Equal(new ApplyStep(true, false, false, false), Decide(15, true, 15, true, sinceApply: 5));
            Assert.False(Decide(15, false, 15, false, sinceApply: 2).Write);
            Assert.Equal(new ApplyStep(true, false, false, false), Decide(15, false, 15, false, sinceApply: 6));
            // Windows decides (0): nothing to write again.
            Assert.False(Decide(0, false, 0, false, sinceApply: 60).Write);
        }

        [Fact]
        public void AHelpersGapHoldsAMoveBackAndNothingElse()
        {
            // A Legion's helper: a way's moving limit is written at most every 6 s.
            Assert.False(Decide(13, true, 15, true, sinceDynamicWrite: 4, gap: HelperGap).Write);
            Assert.Equal(new ApplyStep(true, true, true, false), Decide(13, true, 15, true, sinceDynamicWrite: 6, gap: HelperGap));
            // Entering and leaving a way never wait for it.
            Assert.True(Decide(15, true, 15, false, sinceDynamicWrite: 1, gap: HelperGap).Entering);
            Assert.True(Decide(17, false, 13, true, sinceDynamicWrite: 1, gap: HelperGap).Write);
            // The periodic re-write of the same limit is not a move either.
            Assert.True(Decide(13, true, 13, true, sinceApply: 5, sinceDynamicWrite: 1, gap: HelperGap).Write);
        }

        [Fact]
        public void AManualChangeIsAsBefore()
        {
            Assert.Equal(new ApplyStep(true, true, false, false), Decide(17, false, 13, false));
            Assert.Equal(new ApplyStep(true, true, false, false), Decide(13, false, 13, false, sameLevel: false));
            Assert.Equal(new ApplyStep(true, true, false, false), Decide(0, false, 13, false)); // back to the maker's software
        }
    }
}
