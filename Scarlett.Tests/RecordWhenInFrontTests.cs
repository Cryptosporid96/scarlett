using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class RecordWhenInFrontTests
    {
        [Theory]
        [InlineData(false, 0)]
        [InlineData(true, 0)]
        [InlineData(true, 100000)]
        public void AGameInFrontSendsAtOnce(bool menuClosed, long waitedMs) =>
            Assert.Equal(RecordStep.Send, RecordWhenInFront.Next(FrontWindow.Other, menuClosed, waitedMs));

        [Fact]
        public void HomeInFrontWithNoMenuClosedIsNothingToRecordAndNeverWaits()
        {
            Assert.Equal(RecordStep.NothingToRecord, RecordWhenInFront.Next(FrontWindow.Scarlett, menuClosed: false, waitedMs: 0));
            Assert.Equal(RecordStep.NothingToRecord, RecordWhenInFront.Next(FrontWindow.Scarlett, menuClosed: false, waitedMs: RecordWhenInFront.WaitMs));
        }

        [Fact]
        public void AfterAMenuClosedItWaitsWhileScarlettIsInFrontThenSendsOnceTheGameIs()
        {
            Assert.Equal(RecordStep.Wait, RecordWhenInFront.Next(FrontWindow.Scarlett, menuClosed: true, waitedMs: 0));
            Assert.Equal(RecordStep.Wait, RecordWhenInFront.Next(FrontWindow.Scarlett, menuClosed: true, waitedMs: RecordWhenInFront.WaitMs - 1));
            Assert.Equal(RecordStep.Send, RecordWhenInFront.Next(FrontWindow.Other, menuClosed: true, waitedMs: RecordWhenInFront.PollMs));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NoWindowInFrontWaits(bool menuClosed)
        {
            Assert.Equal(RecordStep.Wait, RecordWhenInFront.Next(FrontWindow.None, menuClosed, waitedMs: 0));
            Assert.Equal(RecordStep.Wait, RecordWhenInFront.Next(FrontWindow.None, menuClosed, waitedMs: RecordWhenInFront.WaitMs - 1));
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        public void AtTheBoundItGivesUpAndNeverSends(bool noWindow, bool menuClosed)
        {
            // The enum is internal, so the theory takes a bool (a public test can't take an internal type).
            var front = noWindow ? FrontWindow.None : FrontWindow.Scarlett;
            Assert.Equal(RecordStep.GaveUp, RecordWhenInFront.Next(front, menuClosed, RecordWhenInFront.WaitMs));
            Assert.Equal(RecordStep.GaveUp, RecordWhenInFront.Next(front, menuClosed, RecordWhenInFront.WaitMs * 10L));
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
            Assert.Equal("[Record] not sent: Scarlett is in front and there is no game to record",
                RecordWhenInFront.Reason(RecordStep.NothingToRecord, FrontWindow.Scarlett, 0));
            Assert.Equal("[Record] not sent: the game wasn't back in front after 1500 ms (Scarlett's own window still in front)",
                RecordWhenInFront.Reason(RecordStep.GaveUp, FrontWindow.Scarlett, 1500));
            Assert.Equal("[Record] not sent: the game wasn't back in front after 1510 ms (no window in front)",
                RecordWhenInFront.Reason(RecordStep.GaveUp, FrontWindow.None, 1510));
            Assert.Null(RecordWhenInFront.Reason(RecordStep.Send, FrontWindow.Other, 0));
            Assert.Null(RecordWhenInFront.Reason(RecordStep.Wait, FrontWindow.Scarlett, 0));
        }
    }
}
