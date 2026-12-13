using Scarlett.Services.Power;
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
    }
}
