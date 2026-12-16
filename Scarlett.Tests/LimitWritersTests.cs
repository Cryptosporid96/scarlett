using Scarlett.Services.FrameLimiter;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Which limiter writes what: the driver's limit while Scarlett's limiter has the game in front, and not.</summary>
    public class LimitWritersTests
    {
        private static readonly LimiterFront Hooked40 = new(LimiterShown.Hooked, 40);

        [Fact]
        public void HookedTurnsTheDriversLimitOff()
        {
            Assert.Equal(0, LimitWriters.Driver(40, switchOn: true, Hooked40));
            Assert.Equal(40, LimitWriters.InForce(0, switchOn: true, Hooked40));
            Assert.Equal((true, 40), LimitWriters.Shown(false, 40, switchOn: true, Hooked40));
        }

        [Theory]
        [InlineData((int)LimiterShown.Off)]
        [InlineData((int)LimiterShown.Waiting)]
        [InlineData((int)LimiterShown.Refused)]
        public void NotHookedTheDriverGetsWhatItGetsToday(int shown)
        {
            var state = (LimiterShown)shown;
            var front = new LimiterFront(state, 0, state == LimiterShown.Refused ? LimiterReason.AntiCheat : LimiterReason.None);
            Assert.Equal(40, LimitWriters.Driver(40, switchOn: true, front));
            Assert.Equal(0, LimitWriters.Driver(0, switchOn: true, front));
            Assert.Null(LimitWriters.Driver(null, switchOn: true, front));
            Assert.Equal(40, LimitWriters.InForce(40, switchOn: true, front));
            Assert.Equal((true, 40), LimitWriters.Shown(true, 40, switchOn: true, front));
        }

        [Fact]
        public void SwitchOffIsExactlyToday()
        {
            // Even with a stale "hooked" left over: off, nothing here changes what the driver gets.
            foreach (int? target in new int?[] { null, 0, 30, 60 })
                Assert.Equal(target, LimitWriters.Driver(target, switchOn: false, Hooked40));
            Assert.Equal(30, LimitWriters.InForce(30, switchOn: false, Hooked40));
            Assert.Equal((true, 30), LimitWriters.Shown(true, 30, switchOn: false, Hooked40));
            Assert.Equal((false, 30), LimitWriters.Shown(false, 30, switchOn: false, Hooked40));
        }

        [Fact]
        public void NothingChosenInScarlettLeavesTheDriverAlone() =>
            Assert.Null(LimitWriters.Driver(null, switchOn: true, Hooked40));

        [Fact]
        public void PassingThroughIsNotLimiting()
        {
            // Hooked at limit 0 (the limit was switched off): the driver gets the target (off), as today.
            var through = new LimiterFront(LimiterShown.Hooked, 0);
            Assert.False(through.Limiting);
            Assert.Equal(0, LimitWriters.Driver(0, switchOn: true, through));
            Assert.Equal(0, LimitWriters.InForce(0, switchOn: true, through));
        }
    }
}
