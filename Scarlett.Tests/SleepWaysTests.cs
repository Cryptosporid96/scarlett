using Scarlett.Services.Sleep;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SleepWaysTests
    {
        [Fact]
        public void ModernStandbyTurnsTheScreenOffAsBefore() =>
            Assert.Equal(SleepWay.ScreenOff, SleepWays.For(modernStandby: true, s3: false));

        [Fact]
        public void S3WithoutModernStandbySuspends() =>
            Assert.Equal(SleepWay.Suspend, SleepWays.For(modernStandby: false, s3: true));

        [Fact]
        public void ModernStandbyWinsEvenIfS3IsReported() =>
            Assert.Equal(SleepWay.ScreenOff, SleepWays.For(modernStandby: true, s3: true));

        [Fact]
        public void NoKnownStandbyKeepsTheScreenOffWay() =>
            Assert.Equal(SleepWay.ScreenOff, SleepWays.For(modernStandby: false, s3: false));

        [Fact]
        public void UnreadableStatesKeepTheScreenOffWay() =>
            Assert.Equal(SleepWay.ScreenOff, SleepWays.For(modernStandby: null, s3: true));
    }
}
