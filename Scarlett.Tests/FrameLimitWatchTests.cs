using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class FrameLimitWatchTests
    {
        /// <summary>One look a second from <paramref name="from"/> to <paramref name="to"/> (inclusive); true if any started it.</summary>
        private static bool Feed(FrameLimitWatch watch, int from, int to, Func<int, int?> fps, int limit = 30)
        {
            bool started = false;
            for (int t = from; t <= to; t++) started |= watch.Look(t, limit, fps(t));
            return started;
        }

        [Fact]
        public void TenSecondsOverTheLimitIsNotLimiting()
        {
            var watch = new FrameLimitWatch();
            Assert.False(Feed(watch, 0, 9, _ => 39));
            Assert.False(watch.NotLimiting);
            Assert.True(watch.Look(10, 30, 39));
            Assert.True(watch.NotLimiting);
        }

        [Fact]
        public void ItStartsOnceOnly()
        {
            var watch = new FrameLimitWatch();
            Assert.True(Feed(watch, 0, 10, _ => 39));
            Assert.False(Feed(watch, 11, 60, _ => 39));
            Assert.True(watch.NotLimiting);
        }

        [Fact]
        public void WithinTheMarginIsLimiting()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 60, _ => 31); // 30 FPS + 5 % = 31.5
            Assert.False(watch.NotLimiting);
        }

        [Fact]
        public void OneLookAtTheLimitStartsTheCountOver()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 15, t => t == 8 ? 30 : 39);
            Assert.False(watch.NotLimiting); // over again from 9: 6 s so far
            Feed(watch, 16, 19, _ => 39);
            Assert.True(watch.NotLimiting);
        }

        [Fact]
        public void ThreeSecondsAtTheLimitEndIt()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 10, _ => 39);
            Feed(watch, 11, 13, _ => 30);
            Assert.True(watch.NotLimiting); // under since 11: 2 s
            watch.Look(14, 30, 30);
            Assert.False(watch.NotLimiting);
        }

        [Fact]
        public void ShortDipsDoNotEndIt()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 10, _ => 39);
            Feed(watch, 11, 40, t => t % 3 == 0 ? 39 : 30);
            Assert.True(watch.NotLimiting);
        }

        [Fact]
        public void NoReadingHoldsTheState()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 10, _ => 39);
            Feed(watch, 11, 300, _ => null); // a game frozen under the in-game menu
            Assert.True(watch.NotLimiting);
        }

        [Fact]
        public void AGapInReadingsIsABreak()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 6, _ => 39);
            Feed(watch, 7, 12, _ => null);
            Feed(watch, 13, 20, _ => 39); // counted from 13: 7 s
            Assert.False(watch.NotLimiting);
            Feed(watch, 21, 23, _ => 39);
            Assert.True(watch.NotLimiting);
        }

        [Fact]
        public void ALimitChangeEndsIt()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 10, _ => 39);
            watch.Look(11, 40, 39);
            Assert.False(watch.NotLimiting);
            Assert.False(Feed(watch, 12, 30, _ => 39, limit: 40));
        }

        [Fact]
        public void TheLimitTurnedOffEndsIt()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 10, _ => 39);
            watch.Look(11, 0, 39);
            Assert.False(watch.NotLimiting);
        }

        [Fact]
        public void NoLimitSaysNothing()
        {
            var watch = new FrameLimitWatch();
            Assert.False(Feed(watch, 0, 60, _ => 120, limit: 0));
            Assert.False(watch.NotLimiting);
        }

        [Fact]
        public void ResetForgetsIt()
        {
            var watch = new FrameLimitWatch();
            Feed(watch, 0, 10, _ => 39);
            watch.Reset();
            Assert.False(watch.NotLimiting);
            Assert.False(Feed(watch, 11, 19, _ => 39));
            Assert.True(watch.Look(21, 30, 39));
        }

        [Fact]
        public void WhatWasSeenOfOneGameIsNotCarriedToAnother()
        {
            var watch = new FrameLimitWatch();
            for (int t = 0; t <= 10; t++) watch.Look(t, 30, 39, "a");
            Assert.True(watch.NotLimiting);
            // The same game with no reading (the menu over it): kept.
            watch.Look(11, 30, null, "a");
            Assert.True(watch.NotLimiting);
            // Another game, before it has any reading: nothing is known about it.
            watch.Look(12, 30, null, "b");
            Assert.False(watch.NotLimiting);
            // And it has to earn the state itself.
            for (int t = 13; t < 23; t++) Assert.False(watch.Look(t, 30, 39, "b"));
            Assert.True(watch.Look(23, 30, 39, "b"));
        }
    }
}
