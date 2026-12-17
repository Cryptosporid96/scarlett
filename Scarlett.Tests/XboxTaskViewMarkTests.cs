using System;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Which ShellHost frame is the Task View Scarlett opened (XboxTaskViewMark).</summary>
    public sealed class XboxTaskViewMarkTests
    {
        private static readonly IntPtr Frame = new(0x101FC), Game = new(0x5000);

        [Fact]
        public void NothingBeforeScarlettOpensTaskView()
        {
            var mark = new XboxTaskViewMark();
            Assert.False(mark.Update(Frame, shellFrame: true, now: 1000));
        }

        [Fact]
        public void TheFrameThatComesUpAfterWinTabIsTaskViewUntilSomethingElseIsInFront()
        {
            var mark = new XboxTaskViewMark();
            mark.Sent(1000);
            Assert.True(mark.Update(Frame, shellFrame: true, now: 1400));
            // Still Task View while it stays in front (looked at again every two seconds).
            Assert.True(mark.Update(Frame, shellFrame: true, now: 9000));
            // Task View closed: the game is in front. The same frame later (Quick settings) is not Task View.
            Assert.False(mark.Update(Game, shellFrame: false, now: 9500));
            Assert.False(mark.Update(Frame, shellFrame: true, now: 12000));
        }

        [Fact]
        public void TheFrameMustComeUpSoonAfterWinTab()
        {
            var mark = new XboxTaskViewMark();
            mark.Sent(1000);
            Assert.False(mark.Update(Game, shellFrame: false, now: 1200));
            Assert.False(mark.Update(Frame, shellFrame: true, now: 1000 + XboxTaskViewMark.WindowMs + 1));
        }

        [Fact]
        public void AFrameAlreadyInFrontCountsOnceWinTabIsSent()
        {
            // Quick settings open, then Task View from a hold: no foreground change, the look shortly after finds it.
            var mark = new XboxTaskViewMark();
            Assert.False(mark.Update(Frame, shellFrame: true, now: 500));
            mark.Sent(1000);
            Assert.True(mark.Update(Frame, shellFrame: true, now: 1700));
        }

        [Fact]
        public void NothingInFrontForgetsIt()
        {
            var mark = new XboxTaskViewMark();
            mark.Sent(1000);
            Assert.True(mark.Update(Frame, shellFrame: true, now: 1100));
            Assert.False(mark.Update(IntPtr.Zero, shellFrame: false, now: 1200));
            Assert.False(mark.Update(Frame, shellFrame: true, now: 5000));
        }
    }
}
