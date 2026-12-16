using Xunit;
using R = Scarlett.Services.RefreshPaceRules;

namespace Scarlett.Tests
{
    public sealed class RefreshPaceRulesTests
    {
        [Fact]
        public void GamePresetThatChangedTheRefreshRateOwesAReset() =>
            Assert.True(R.OwedAfterSwitch(owed: false, toGamePreset: true, refreshChanged: true));

        [Fact]
        public void GamePresetWithoutARefreshChangeOwesNothing() =>
            Assert.False(R.OwedAfterSwitch(owed: false, toGamePreset: true, refreshChanged: false));

        [Fact]
        public void NormalSettingsBackOweNothingOfTheirOwn() =>
            // The 144 Hz coming back while Scarlett is in front: on its own it never stuck.
            Assert.False(R.OwedAfterSwitch(owed: false, toGamePreset: false, refreshChanged: true));

        [Fact]
        public void AnOwedResetStaysOwedThroughLaterSwitches()
        {
            Assert.True(R.OwedAfterSwitch(owed: true, toGamePreset: false, refreshChanged: true));
            Assert.True(R.OwedAfterSwitch(owed: true, toGamePreset: true, refreshChanged: false));
        }

        [Fact]
        public void ResetWhenInFrontWithTheNormalSettingsBack() =>
            Assert.True(Now());

        [Fact]
        public void NothingWhenNoneIsOwed() =>
            Assert.False(Now(owed: false));

        [Fact]
        public void WaitsWhileAGameOrItsMenuIsInFront() =>
            // The see-through menu and the sidebar are their own windows: the main window isn't in front then.
            Assert.False(Now(inFront: false));

        [Fact]
        public void WaitsForTheSwitchBeingWritten() =>
            // Back from a frozen game the normal settings are still being written as Scarlett comes in front.
            Assert.False(Now(busy: true));

        [Fact]
        public void WaitsWhileTheGamesPresetIsInForce() =>
            // A Scarlett page opened from the sidebar over a running game: still the game's 30 Hz.
            Assert.False(Now(inForce: true));

        [Fact]
        public void WaitsForTheSleepFlowDesktopModeAndClosing()
        {
            Assert.False(Now(sleepIdle: false));
            Assert.False(Now(desktop: true));
            Assert.False(Now(closing: true));
        }

        private static bool Now(bool owed = true, bool inFront = true, bool busy = false, bool inForce = false,
            bool sleepIdle = true, bool desktop = false, bool closing = false) =>
            R.ResetNow(owed, inFront, busy, inForce, sleepIdle, desktop, closing);
    }
}
