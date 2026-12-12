using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>When Scarlett offers to hand the device to Armoury Crate because its app was opened (ArmouryCrateApp).</summary>
    public sealed class ArmouryCrateAppTests
    {
        private const long LongAgo = long.MaxValue / 4;

        private static bool Offer(string? program = "ArmouryCrateSE", bool scarlett = true, bool ally = true, bool switching = false,
            int pid = 1234, int offeredTo = 0, long sinceKept = LongAgo) =>
            ArmouryCrateApp.Offer(scarlett, ally, switching, program, pid, offeredTo, sinceKept);

        [Theory]
        [InlineData("ArmouryCrateSE")]
        [InlineData("armourycratese")]
        [InlineData("ArmouryCrate")]
        public void TheAppIsRecognisedByItsProgram(string program) => Assert.True(ArmouryCrateApp.IsApp(program));

        [Theory]
        [InlineData(null)]
        [InlineData("ArmouryCrateSE.Service")]
        [InlineData("ArmouryCrateSE.UserSessionHelper")]
        [InlineData("explorer")]
        public void ItsServicesAndOtherProgramsAreNot(string? program) => Assert.False(ArmouryCrateApp.IsApp(program));

        [Fact]
        public void OfferedWhenItOpensWhileScarlettHasTheDevice() => Assert.True(Offer());

        [Fact]
        public void NotOfferedWhenArmouryCrateHasTheDevice() => Assert.False(Offer(scarlett: false));

        [Fact]
        public void NotOfferedOnADeviceArmouryCrateIsNotFor() => Assert.False(Offer(ally: false));

        [Fact]
        public void NotOfferedDuringASwitch() => Assert.False(Offer(switching: true));

        [Fact]
        public void NotOfferedForAnotherProgram() => Assert.False(Offer(program: "msedge"));

        [Fact]
        public void OfferedOncePerProcess()
        {
            Assert.False(Offer(pid: 1234, offeredTo: 1234));
            Assert.True(Offer(pid: 5678, offeredTo: 1234));
        }

        [Fact]
        public void ItsReopeningIsLetBeForAWhileAfterKeepingScarlett()
        {
            Assert.False(Offer(pid: 5678, offeredTo: 1234, sinceKept: ArmouryCrateApp.KeepQuietMs - 1));
            Assert.True(Offer(pid: 5678, offeredTo: 1234, sinceKept: ArmouryCrateApp.KeepQuietMs));
        }

        [Fact]
        public void NoProcessNoOffer() => Assert.False(Offer(pid: 0));
    }
}
