using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class PowerWayTests
    {
        private static readonly DateTime Now = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(PowerWay.Manual, "manual")]
        [InlineData(PowerWay.Dynamic, "dynamic")]
        [InlineData(PowerWay.BatteryLife, "battery")]
        public void IdsRoundTrip(PowerWay way, string id)
        {
            Assert.Equal(id, PowerWays.Id(way));
            Assert.Equal(way, PowerWays.Parse(id));
        }

        [Theory]
        [InlineData((string?)null)]
        [InlineData("")]
        [InlineData("turbo")]
        [InlineData("Dynamic ")]
        public void AnythingUnknownIsManual(string? id) => Assert.Equal(PowerWay.Manual, PowerWays.Parse(id));

        [Fact]
        public void ManualAndDynamicResolveToThemselves()
        {
            foreach (bool battery in new[] { true, false })
            {
                Assert.Equal(PowerWay.Manual, PowerWays.Resolve(PowerWay.Manual, battery, Now.AddHours(1), Now));
                Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.Dynamic, battery, null, Now));
            }
        }

        [Fact]
        public void BatteryLifeWithAnEndTimeAheadStays() =>
            Assert.Equal(PowerWay.BatteryLife, PowerWays.Resolve(PowerWay.BatteryLife, true, Now.AddMinutes(1), Now));

        [Fact]
        public void BatteryLifeWithNoEndTimeOrOneThatPassedIsDynamic()
        {
            Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.BatteryLife, true, null, Now));
            Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.BatteryLife, true, Now, Now));
            Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.BatteryLife, true, Now.AddMinutes(-1), Now));
        }

        [Fact]
        public void BatteryLifePluggedInIsManual() =>
            Assert.Equal(PowerWay.Manual, PowerWays.Resolve(PowerWay.BatteryLife, false, Now.AddHours(1), Now));

        [Theory]
        // frame times and battery: every way.
        [InlineData(PowerWay.Manual, true, true, PowerWay.Dynamic)]
        [InlineData(PowerWay.Dynamic, true, true, PowerWay.BatteryLife)]
        [InlineData(PowerWay.BatteryLife, true, true, PowerWay.Manual)]
        // frame times, plugged in: no Battery life.
        [InlineData(PowerWay.Manual, false, true, PowerWay.Dynamic)]
        [InlineData(PowerWay.Dynamic, false, true, PowerWay.Manual)]
        [InlineData(PowerWay.BatteryLife, false, true, PowerWay.Manual)]
        // no frame times, battery: no Dynamic.
        [InlineData(PowerWay.Manual, true, false, PowerWay.BatteryLife)]
        [InlineData(PowerWay.Dynamic, true, false, PowerWay.BatteryLife)]
        [InlineData(PowerWay.BatteryLife, true, false, PowerWay.Manual)]
        // no frame times, plugged in: nothing to switch to.
        [InlineData(PowerWay.Manual, false, false, PowerWay.Manual)]
        [InlineData(PowerWay.Dynamic, false, false, PowerWay.Manual)]
        [InlineData(PowerWay.BatteryLife, false, false, PowerWay.Manual)]
        public void NextCyclesThroughTheWaysOffered(PowerWay current, bool onBattery, bool frames, PowerWay expected) =>
            Assert.Equal(expected, PowerWays.Next(current, onBattery, frames));

        // way, control, gameRunning, frozen, gameInFront, awake, frames
        [Theory]
        [InlineData(PowerWay.Manual, true, true, false, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.Dynamic, false, true, false, true, true, true, PowerWayState.Off)]   // not in control
        [InlineData(PowerWay.Dynamic, true, false, false, true, true, true, PowerWayState.Off)]   // no game
        [InlineData(PowerWay.Dynamic, true, true, true, true, true, true, PowerWayState.Off)]     // frozen
        [InlineData(PowerWay.Dynamic, true, true, false, true, true, false, PowerWayState.Off)]   // no frame times
        [InlineData(PowerWay.Dynamic, true, true, false, false, true, true, PowerWayState.Hold)]  // not in front
        [InlineData(PowerWay.Dynamic, true, true, false, true, false, true, PowerWayState.Hold)]  // going to sleep
        [InlineData(PowerWay.Dynamic, true, true, false, true, true, true, PowerWayState.Run)]
        [InlineData(PowerWay.BatteryLife, false, true, false, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.BatteryLife, true, false, false, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.BatteryLife, true, true, true, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.BatteryLife, true, true, false, false, true, true, PowerWayState.Hold)]
        [InlineData(PowerWay.BatteryLife, true, true, false, true, false, false, PowerWayState.Hold)]
        [InlineData(PowerWay.BatteryLife, true, true, false, true, true, true, PowerWayState.Run)]
        [InlineData(PowerWay.BatteryLife, true, true, false, true, true, false, PowerWayState.Run)]  // runs without frame times
        [InlineData(PowerWay.Manual, true, true, false, true, true, false, PowerWayState.Off)]
        public void StateFollowsTheRules(PowerWay way, bool control, bool gameRunning, bool frozen, bool gameInFront, bool awake,
            bool frames, PowerWayState expected) =>
            Assert.Equal(expected, PowerWays.State(way, control, gameRunning, frozen, gameInFront, awake, frames));

        [Theory]
        [InlineData(60, 120, 60)]   // a frame limit wins over the screen
        [InlineData(0, 144, 144)]   // no frame limit: the screen
        [InlineData(0, 0, 60)]      // neither known
        [InlineData(-1, -1, 60)]
        public void HighestTarget(int frameLimit, int refreshHz, int expected) =>
            Assert.Equal(expected, DynamicTarget.Highest(frameLimit, refreshHz));

        [Theory]
        [InlineData(0, 0, 120, 120)]   // never chosen: the highest
        [InlineData(45, 0, 120, 45)]
        [InlineData(90, 60, 120, 60)]  // above the frame limit: the limit
        [InlineData(10, 0, 120, 20)]   // below the lowest
        [InlineData(45, 0, 15, 15)]    // a refresh rate below the lowest: that rate
        [InlineData(0, 15, 0, 15)]
        public void EffectiveTarget(int saved, int frameLimit, int refreshHz, int expected) =>
            Assert.Equal(expected, DynamicTarget.Effective(saved, frameLimit, refreshHz));

        [Theory]
        [InlineData(57, 1, 120, 60)]    // off the grid: snaps to the next multiple up
        [InlineData(57, -1, 120, 55)]   // and down
        [InlineData(60, 1, 120, 65)]
        [InlineData(60, -1, 120, 55)]
        [InlineData(20, -1, 120, 20)]   // stops at the lowest
        [InlineData(22, -1, 120, 20)]
        [InlineData(120, 1, 120, 120)]  // stops at the highest
        [InlineData(140, 1, 144, 144)]  // a highest that is not a multiple of 5 is a stop
        [InlineData(144, -1, 144, 140)]
        [InlineData(144, 1, 144, 144)]
        [InlineData(55, 1, 59, 59)]
        [InlineData(45, 0, 120, 45)]
        [InlineData(30, 1, 15, 15)]     // highest below the lowest: highest
        public void SteppedTarget(int current, int dir, int highest, int expected) =>
            Assert.Equal(expected, DynamicTarget.Stepped(current, dir, highest));
    }
}
