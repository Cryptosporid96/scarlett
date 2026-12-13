using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class RecordWhenInFrontTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(30)]
        [InlineData(100000)]
        public void TheGamesWindowInFrontSends(long waitedMs) =>
            Assert.Equal(RecordStep.Send, RecordWhenInFront.Next(hasTarget: true, targetInFront: true, menuOpen: false, waitedMs));

        [Theory]
        [InlineData(false, false, 0)]
        [InlineData(true, false, 0)]
        [InlineData(false, true, 0)]
        [InlineData(false, false, 100000)]
        public void WithNoWindowNotedThereIsNothingToRecordAndNothingWaits(bool targetInFront, bool menuOpen, long waitedMs) =>
            Assert.Equal(RecordStep.NothingToRecord, RecordWhenInFront.Next(hasTarget: false, targetInFront, menuOpen, waitedMs));

        [Fact]
        public void AfterAMenuClosedItWaitsUntilTheGamesWindowIsInFront()
        {
            Assert.Equal(RecordStep.Wait, RecordWhenInFront.Next(true, targetInFront: false, menuOpen: false, waitedMs: 0));
            Assert.Equal(RecordStep.Wait, RecordWhenInFront.Next(true, targetInFront: false, menuOpen: false, waitedMs: RecordWhenInFront.WaitMs - 1));
            Assert.Equal(RecordStep.Send, RecordWhenInFront.Next(true, targetInFront: true, menuOpen: false, waitedMs: RecordWhenInFront.PollMs));
        }

        // The desktop, a browser or any other window in front in the game's place is "not the game's window": the rule
        // is only ever told whether the window noted at the press is in front, so nothing else can be sent to.
        [Theory]
        [InlineData(0)]
        [InlineData(30)]
        [InlineData(1499)]
        public void AnotherWindowInFrontIsNeverSentTo(long waitedMs) =>
            Assert.NotEqual(RecordStep.Send, RecordWhenInFront.Next(true, targetInFront: false, menuOpen: false, waitedMs));

        [Theory]
        [InlineData(false, 0)]
        [InlineData(false, 300)]
        [InlineData(true, 300)]
        [InlineData(true, 100000)]
        public void AMenuOpenedAgainDropsThePress(bool targetInFront, long waitedMs) =>
            Assert.Equal(RecordStep.MenuOpened, RecordWhenInFront.Next(true, targetInFront, menuOpen: true, waitedMs));

        [Fact]
        public void AtTheBoundItGivesUpAndNeverSends()
        {
            Assert.Equal(RecordStep.GaveUp, RecordWhenInFront.Next(true, targetInFront: false, menuOpen: false, RecordWhenInFront.WaitMs));
            Assert.Equal(RecordStep.GaveUp, RecordWhenInFront.Next(true, targetInFront: false, menuOpen: false, RecordWhenInFront.WaitMs * 10L));
        }

        [Fact]
        public void TheBoundIsTheRecordTiles()
        {
            Assert.Equal(QuickMenu.BackToFrontWaitMs, RecordWhenInFront.WaitMs);
            Assert.Equal(QuickMenu.BackToFrontPollMs, RecordWhenInFront.PollMs);
            // It outlasts the hand-back's own wait for a held button: a hold still has one down when the menu closes.
            Assert.True(RecordWhenInFront.WaitMs > QuickMenu.HandBackGiveUpMs);
        }

        [Fact]
        public void TheReasonNamesTheCause()
        {
            Assert.Equal("[Record] not sent: there is no game in front to record", RecordWhenInFront.Reason(RecordStep.NothingToRecord, 0));
            Assert.Equal("[Record] not sent: a menu opened 240 ms after the press, before the game was back in front",
                RecordWhenInFront.Reason(RecordStep.MenuOpened, 240));
            Assert.Equal("[Record] not sent: the game's window wasn't back in front after 1500 ms", RecordWhenInFront.Reason(RecordStep.GaveUp, 1500));
            Assert.Null(RecordWhenInFront.Reason(RecordStep.Send, 0));
            Assert.Null(RecordWhenInFront.Reason(RecordStep.Wait, 0));
        }
    }
}
