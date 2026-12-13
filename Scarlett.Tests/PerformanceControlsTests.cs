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

        // ── After an earlier build's cap ────────────────────────────────

        [Fact]
        public void AfterAnEarlierBuildsCapTheDriverGetsWhatItWouldHaveHad()
        {
            // Nothing chosen in Scarlett: exactly what the driver had, off with its old rate included (the Go 2 that
            // ran the build with the cap: off, 60).
            Assert.Equal(new FrameRateLimits.Before(false, 60), FrameRateLimits.AfterCap(null, new FrameRateLimits.Before(false, 60)));
            Assert.Equal(new FrameRateLimits.Before(true, 40), FrameRateLimits.AfterCap(null, new FrameRateLimits.Before(true, 40)));
            // Chosen in Scarlett: that, as it is now.
            Assert.Equal(new FrameRateLimits.Before(true, 45), FrameRateLimits.AfterCap(45, new FrameRateLimits.Before(true, 60)));
            Assert.Equal(new FrameRateLimits.Before(false, 60), FrameRateLimits.AfterCap(0, new FrameRateLimits.Before(true, 60)));
        }

        [Fact]
        public void AnEarlierBuildsCapIsWrittenOverOnlyWhileTheDriverStillHasIt()
        {
            var before = new FrameRateLimits.Before(false, 60);
            int[] caps = { 30, 0 }; // a target of 30, and one never chosen (60)
            // The cap is still there: write the player's limit (off, with its old rate).
            Assert.Equal((FrameRateLimits.OldCap.Write, before), FrameRateLimits.AfterOldCap(true, true, 30, null, before, caps));
            // Read again after a write the driver turned down: still to write, so the saved value is kept.
            Assert.Equal(FrameRateLimits.OldCap.Write, FrameRateLimits.AfterOldCap(true, true, 30, null, before, caps).What);
            // The driver can't be read: wait, keep the saved value.
            Assert.Equal(FrameRateLimits.OldCap.Wait, FrameRateLimits.AfterOldCap(false, false, 0, null, before, caps).What);
            // The driver has the player's limit (off; whatever rate it keeps): done.
            Assert.Equal(FrameRateLimits.OldCap.Back, FrameRateLimits.AfterOldCap(true, false, 30, null, before, caps).What);
            // The player set another limit in AMD's software since: not the cap, left alone.
            Assert.Equal(FrameRateLimits.OldCap.Changed, FrameRateLimits.AfterOldCap(true, true, 45, null, before, caps).What);
            // A target never chosen was 60.
            Assert.Equal(FrameRateLimits.OldCap.Write, FrameRateLimits.AfterOldCap(true, true, 60, null, new FrameRateLimits.Before(true, 40), caps).What);
            // A limit chosen in Scarlett is what goes back, and counts as back once the driver has it.
            Assert.Equal((FrameRateLimits.OldCap.Write, new FrameRateLimits.Before(true, 45)), FrameRateLimits.AfterOldCap(true, true, 30, 45, before, caps));
            Assert.Equal(FrameRateLimits.OldCap.Back, FrameRateLimits.AfterOldCap(true, true, 45, 45, before, caps).What);
        }
    }
}
