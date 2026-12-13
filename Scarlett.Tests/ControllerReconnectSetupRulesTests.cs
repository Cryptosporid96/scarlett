using Xunit;
using R = Scarlett.Services.ControllerReconnectSetupRules;

namespace Scarlett.Tests
{
    public sealed class ControllerReconnectSetupRulesTests
    {
        [Fact]
        public void TheSetUpIsForALegionGoUsedAsAHandheld()
        {
            Assert.True(R.CanRun(legion: true, livingRoom: false, hasControllerPower: true));
            Assert.False(R.CanRun(legion: false, livingRoom: false, hasControllerPower: true));
            Assert.False(R.CanRun(legion: true, livingRoom: true, hasControllerPower: true));
            Assert.False(R.CanRun(legion: true, livingRoom: false, hasControllerPower: false));
        }

        [Fact]
        public void ALegionGoWithoutTheTasksIsAskedOnceThatIsKnown()
        {
            Assert.True(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: true, preview: false));
            // Still being checked: not yet, so the page doesn't come and go again.
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: false, preview: false));
        }

        [Fact]
        public void NobodyIsAskedWhereTheTasksAreInPlaceOrCannotBeSetUp()
        {
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: true, tasksInstalled: true, known: true, preview: false));
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: false, tasksAvailable: false, tasksInstalled: false, known: true, preview: false));
        }

        [Fact]
        public void OnlyALegionGoUsedAsAHandheldIsAsked()
        {
            // An Ally has a switch for the whole controller, so the setting alone is enough there.
            Assert.False(R.AskOnUpdate(legion: false, livingRoom: false, tasksAvailable: true, tasksInstalled: false, known: true, preview: false));
            Assert.False(R.AskOnUpdate(legion: true, livingRoom: true, tasksAvailable: true, tasksInstalled: false, known: true, preview: false));
        }

        [Fact]
        public void TheDevPreviewAlwaysShowsThePage()
        {
            Assert.True(R.AskOnUpdate(legion: false, livingRoom: true, tasksAvailable: false, tasksInstalled: true, known: false, preview: true));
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
            // Off a Legion Go the page never applies: seen at once, known or not.
            Assert.True(R.SeenWhenDone(legion: false, livingRoom: false, known: false));
            Assert.True(R.SeenWhenDone(legion: false, livingRoom: true, known: false));
            // The screen closed before the check at start answered: offered after the next update.
            Assert.False(R.SeenWhenDone(legion: true, livingRoom: false, known: false));
            Assert.True(R.SeenWhenDone(legion: true, livingRoom: false, known: true));
            // Docked as a console the page never showed, whatever is known.
            Assert.False(R.SeenWhenDone(legion: true, livingRoom: true, known: true));
        }
    }
}
