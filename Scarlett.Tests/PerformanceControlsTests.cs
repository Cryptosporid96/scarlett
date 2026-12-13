using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The choices behind CPU boost, fan mode and the frame rate limit. The writes themselves need an Ally and its
    /// drivers; these check what gets written, and when.
    /// </summary>
    public sealed class PerformanceControlsTests
    {
        [Theory]
        [InlineData(null, "auto")]
        [InlineData("", "auto")]
        [InlineData("custom", "auto")] // a fan curve from a newer version: Automatic here
        [InlineData("silent", "silent")]
        [InlineData("turbo", "turbo")]
        public void UnknownFanChoicesAreAutomatic(string? saved, string expected) =>
            Assert.Equal(expected, FanProfiles.Normalize(saved));

        [Theory]
        [InlineData("silent", 2)]
        [InlineData("performance", 0)]
        [InlineData("turbo", 1)]
        public void FanChoicesUseTheFirmwaresModeValues(string choice, int policy) =>
            Assert.Equal(policy, FanProfiles.PolicyFor(choice));

        [Fact]
        public void AutomaticHoldsNoProfile()
        {
            Assert.Null(FanProfiles.PolicyFor(FanProfiles.Automatic));
            Assert.Null(FanProfiles.PolicyFor(null));
            Assert.Null(FanProfiles.PolicyForMode("Manual"));
        }

        [Fact]
        public void AutomaticWritesNothingByDefault() =>
            Assert.Null(FanProfiles.ToWrite(FanProfiles.Automatic, "Turbo", written: null));

        [Fact]
        public void AChosenProfileIsWrittenOnce()
        {
            Assert.Equal(2, FanProfiles.ToWrite("silent", "Turbo", written: null));
            Assert.Null(FanProfiles.ToWrite("silent", "Turbo", written: 2));
            Assert.Equal(1, FanProfiles.ToWrite("turbo", "Silent", written: 2));
        }

        [Fact]
        public void BackToAutomaticFollowsTheLimitsModeAgain()
        {
            Assert.Equal(1, FanProfiles.ToWrite(FanProfiles.Automatic, "Turbo", written: 2));
            Assert.Equal(0, FanProfiles.ToWrite(FanProfiles.Automatic, "Performance", written: 1));
        }

        [Fact]
        public void AChosenProfileIsWrittenAgainAfterAHandBack()
        {
            Assert.Equal(2, FanProfiles.ToWrite("silent", "Turbo", written: 2, stale: true));
            Assert.Equal(1, FanProfiles.ToWrite("turbo", "Silent", written: 2, stale: true));
        }

        [Fact]
        public void AutomaticAfterAHandBackStillUndoesAChosenProfile()
        {
            // Silent was written, power was handed back (nothing may have reset it), then Automatic was picked.
            Assert.Equal(1, FanProfiles.ToWrite(FanProfiles.Automatic, "Turbo", written: 2, stale: true));
            // Nothing chosen was ever written: Automatic still writes nothing.
            Assert.Null(FanProfiles.ToWrite(FanProfiles.Automatic, "Turbo", written: null, stale: true));
        }

        [Fact]
        public void EveryFanChoiceHasALabel()
        {
            foreach (var choice in FanProfiles.Choices)
            {
                Assert.False(string.IsNullOrEmpty(choice.Key));
                Assert.Equal(choice.Key, FanProfiles.KeyFor(choice.Id));
            }
            Assert.Equal(FanProfiles.Automatic, FanProfiles.Choices[0].Id); // the default comes first
        }

        [Fact]
        public void FrameRateStepsAreOffThenTheUsualCapsAndTheRefreshRate() =>
            Assert.Equal(new[] { 0, 30, 40, 45, 60, 120 }, FrameRateLimits.Steps(30, 300, 120, 0));

        [Fact]
        public void FrameRateStepsStayInsideTheDriversRange() =>
            Assert.Equal(new[] { 0, 40, 45, 60 }, FrameRateLimits.Steps(40, 100, 120, 0));

        [Fact]
        public void ARefreshRateAmongTheCapsIsListedOnce() =>
            Assert.Equal(new[] { 0, 30, 40, 45, 60 }, FrameRateLimits.Steps(30, 300, 60, 60));

        [Fact]
        public void ALimitSetElsewhereStaysAStep() =>
            Assert.Equal(new[] { 0, 30, 40, 45, 50, 60, 144 }, FrameRateLimits.Steps(30, 300, 144, 50));

        [Fact]
        public void NoRangeKeepsEveryStep() =>
            Assert.Equal(new[] { 0, 30, 40, 45, 60 }, FrameRateLimits.Steps(0, 0, 0, 0));

        [Fact]
        public void NothingIsWrittenUntilALimitIsChosenInScarlett()
        {
            Assert.Null(FrameRateLimits.Target(null, null));
            Assert.Null(FrameRateLimits.Target(40, null)); // a game's limit is never kept without a default beside it
        }

        [Fact]
        public void AGameWithItsOwnLimitGetsItAndEveryOtherGetsTheDefault()
        {
            Assert.Equal(40, FrameRateLimits.Target(40, 60));
            Assert.Equal(60, FrameRateLimits.Target(null, 60));
        }

        [Fact]
        public void AGamesLimitMayBeOffWhileTheDefaultIsNot()
        {
            Assert.Equal(0, FrameRateLimits.Target(0, 60));
            Assert.Equal(60, FrameRateLimits.Target(60, 0));
            Assert.Equal(0, FrameRateLimits.Target(null, 0));
        }

        [Fact]
        public void TheFirstLimitForAGameKeepsWhatTheDriverHadAsTheDefault()
        {
            Assert.Equal(60, FrameRateLimits.DefaultAfter(null, 60, 30, forGame: true));
            Assert.Equal(0, FrameRateLimits.DefaultAfter(null, 0, 30, forGame: true));
        }

        [Fact]
        public void ALimitForAGameLeavesTheDefaultAlone() =>
            Assert.Equal(45, FrameRateLimits.DefaultAfter(45, 30, 30, forGame: true));

        [Fact]
        public void ALimitChosenAsTheDefaultReplacesIt()
        {
            Assert.Equal(30, FrameRateLimits.DefaultAfter(45, 60, 30, forGame: false));
            Assert.Equal(0, FrameRateLimits.DefaultAfter(null, 60, 0, forGame: false));
        }

        [Fact]
        public void BoostValuesRoundTrip()
        {
            Assert.Equal("2,3", BoostIndex.Encode(2, 3));
            var decoded = BoostIndex.Decode("2,3");
            Assert.NotNull(decoded);
            Assert.Equal(2u, decoded!.Value.Ac);
            Assert.Equal(3u, decoded.Value.Dc);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("2")]
        [InlineData("a,b")]
        [InlineData("1,2,3")]
        public void UnreadableBoostValuesAreIgnored(string? text) => Assert.Null(BoostIndex.Decode(text));

        [Fact]
        public void TurningBoostOnPutsBackThePlansOwnValues() =>
            Assert.Equal(((uint)1, (uint)4), BoostIndex.Restored((1, 4)));

        [Fact]
        public void TurningBoostOnNeverPutsBackOff()
        {
            Assert.Equal(((uint)2, (uint)1), BoostIndex.Restored((0, 1)));
            Assert.Equal(((uint)2, (uint)2), BoostIndex.Restored(null));
        }

        [Fact]
        public void OnlyDisabledStopsBoost()
        {
            Assert.False(BoostIndex.IsOn(0));
            for (uint value = 1; value <= 6; value++) Assert.True(BoostIndex.IsOn(value));
        }

        // ── The cap of a way of control over the frame rate limit ───────

        [Fact]
        public void WithoutACapThePlayersLimitIsTheDrivers()
        {
            Assert.Equal(new FrameRateLimits.Before(true, 60), FrameRateLimits.Own(true, 60, 45, null));
            Assert.Equal(new FrameRateLimits.Before(false, 60), FrameRateLimits.Own(false, 60, null, null));
        }

        [Fact]
        public void UnderACapThePlayersLimitIsTheOneChosenOrWhatTheDriverHad()
        {
            var before = new FrameRateLimits.Before(true, 60);
            // The driver now has the cap (30): never taken for the player's limit.
            Assert.Equal(new FrameRateLimits.Before(true, 60), FrameRateLimits.Own(true, 30, null, before));
            // A limit chosen in Scarlett counts as it is now, also one changed under the cap.
            Assert.Equal(new FrameRateLimits.Before(true, 45), FrameRateLimits.Own(true, 30, 45, before));
            // Chosen off: off, with the rate the driver kept.
            Assert.Equal(new FrameRateLimits.Before(false, 60), FrameRateLimits.Own(true, 30, 0, before));
            // The driver's own limit was off before the cap.
            Assert.Equal(new FrameRateLimits.Before(false, 120), FrameRateLimits.Own(true, 30, null, new FrameRateLimits.Before(false, 120)));
        }

        [Fact]
        public void WhenTheCapEndsTheDriverGetsWhatItWouldHaveHad()
        {
            // Nothing chosen in Scarlett: exactly what the driver had, off with its old rate included.
            Assert.Equal(new FrameRateLimits.Before(false, 120), FrameRateLimits.AfterCap(null, new FrameRateLimits.Before(false, 120)));
            Assert.Equal(new FrameRateLimits.Before(true, 40), FrameRateLimits.AfterCap(null, new FrameRateLimits.Before(true, 40)));
            // Chosen in Scarlett: that, as it is when the cap ends.
            Assert.Equal(new FrameRateLimits.Before(true, 45), FrameRateLimits.AfterCap(45, new FrameRateLimits.Before(true, 60)));
            Assert.Equal(new FrameRateLimits.Before(false, 60), FrameRateLimits.AfterCap(0, new FrameRateLimits.Before(true, 60)));
        }

        [Theory]
        [InlineData(true, 30, 30, true)]
        [InlineData(false, 30, 30, false)]  // written, but the limit is off
        [InlineData(true, 40, 30, false)]   // the driver moved it into its own range, or turned the write down
        [InlineData(true, 30, 0, false)]    // no cap asked for
        public void TheCapIsHeldOnlyWhenTheDriverHasItOn(bool on, int fps, int cap, bool held) =>
            Assert.Equal(held, FrameRateLimits.CapHeld(on, fps, cap));
    }
}
