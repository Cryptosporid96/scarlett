using Xunit;
using R = Scarlett.Services.ControllerReconnectSetupRules;

namespace Scarlett.Tests
{
    public sealed class ControllerReconnectSetupRulesTests
    {
        [Fact]
        public void TheSetUpIsForALegionGoUsedAsAHandheld()
        {
            Assert.True(R.CanRun(legion: true, livingRoom: false, hasControllerPower: true, offered: true));
            Assert.False(R.CanRun(legion: false, livingRoom: false, hasControllerPower: true, offered: true));
            Assert.False(R.CanRun(legion: true, livingRoom: true, hasControllerPower: true, offered: true));
            Assert.False(R.CanRun(legion: true, livingRoom: false, hasControllerPower: false, offered: true));
        }

        [Fact]
        public void NoPageWhereGamepadOnlyIsNotOffered()
        {
            Assert.False(R.CanRun(legion: true, livingRoom: false, hasControllerPower: true, offered: false));
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: true, preview: false, offered: false));
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: true, preview: true, offered: false));
        }

        [Fact]
        public void ALegionGoWithoutTheTasksIsAskedOnceThatIsKnown()
        {
            Assert.True(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: true, preview: false, offered: true));
            // Still being checked: not yet, so the page doesn't come and go again.
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: false, preview: false, offered: true));
        }

        [Fact]
        public void NobodyIsAskedWhereTheTasksAreInPlaceOrCannotBeSetUp()
        {
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: true, known: true, preview: false, offered: true));
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: false, tasksInstalled: false, known: true, preview: false, offered: true));
        }

        [Fact]
        public void OnlyALegionGoUsedAsAHandheldIsAsked()
        {
            // An Ally has a switch for the whole controller, so the setting alone is enough there.
            Assert.False(R.AskOnUpdate(legion: false, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: true, preview: false, offered: true));
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: true, tasksAvailable: true, tasksInstalled: false, known: true, preview: false, offered: true));
        }

        [Fact]
        public void TheDevPreviewAlwaysShowsThePage()
        {
            Assert.True(R.AskOnUpdate(legion: false, livingRoom: true, tasksAvailable: false, tasksInstalled: true, known: false, preview: true, offered: true));
        }

        [Fact]
        public void TheStateIsKnownOnceTheTasksAreFoundOrStayedMissing()
        {
            Assert.True(R.Known(tasksInstalled: true, readingsWithoutTasks: 0));
            Assert.False(R.Known(tasksInstalled: false, readingsWithoutTasks: 0));
            Assert.False(R.Known(tasksInstalled: false, readingsWithoutTasks: R.ReadingsToSettle - 1));
            Assert.True(R.Known(tasksInstalled: false, readingsWithoutTasks: R.ReadingsToSettle));
        }

        [Fact]
        public void ReadingStopsOnceTheTasksAreFoundOrAfterTheLongestCheck()
        {
            Assert.True(R.StopReading(tasksInstalled: true, readings: 1));
            Assert.False(R.StopReading(tasksInstalled: false, readings: R.MostReadings - 1));
            Assert.True(R.StopReading(tasksInstalled: false, readings: R.MostReadings));
            // Three task queries of up to 5 s each fit in the time read.
            Assert.True(R.MostReadings * R.ReadIntervalMs >= 15_000);
            Assert.True(R.ReadingsToSettle < R.MostReadings);
        }

        [Fact]
        public void ThePageStaysUnseenUntilItsStateWasKnownOnAHandheldLegion()
        {
            // Off a Legion Go the page never applies: seen at once, whatever else.
            Assert.True(R.SeenWhenDone(legion: false, livingRoom: false, known: false, wanted: false, shown: false));
            Assert.True(R.SeenWhenDone(legion: false, livingRoom: true, known: false, wanted: true, shown: false));
            // The screen closed before the check at start answered: offered after the next update.
            Assert.False(R.SeenWhenDone(legion: true, livingRoom: false, known: false, wanted: false, shown: false));
            // Known and not wanted (the tasks are set up): nothing to offer, seen.
            Assert.True(R.SeenWhenDone(legion: true, livingRoom: false, known: true, wanted: false, shown: false));
            // Docked as a console the page never showed, whatever is known.
            Assert.False(R.SeenWhenDone(legion: true, livingRoom: true, known: true, wanted: false, shown: false));
        }

        [Fact]
        public void AWantedPageIsOnlySeenOnceItWasShown()
        {
            // The answer came after the player had passed the page's place: wanted, never on screen.
            Assert.False(R.SeenWhenDone(legion: true, livingRoom: false, known: true, wanted: true, shown: false));
            Assert.True(R.SeenWhenDone(legion: true, livingRoom: false, known: true, wanted: true, shown: true));
            // Shown and set up there: no longer wanted, seen.
            Assert.True(R.SeenWhenDone(legion: true, livingRoom: false, known: true, wanted: false, shown: true));
        }
    }
}
