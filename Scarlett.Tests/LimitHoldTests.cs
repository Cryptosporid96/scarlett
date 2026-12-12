using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class LimitHoldTests
    {
        private static readonly DateTime Start = new(2026, 12, 12, 20, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime Settled = Start - TimeSpan.FromMinutes(1);

        private static LimitVerdict? Feed(LimitHold hold, int seconds, Func<int, double?> apu, Func<int, double?>? device = null,
            int limit = 13, DateTime? since = null, Func<int, bool>? eligible = null)
        {
            LimitVerdict? last = null;
            for (int t = 0; t <= seconds; t += 2)
                if (hold.Add(new DrawSample(Start.AddSeconds(t), limit, since ?? Settled, eligible?.Invoke(t) ?? true, apu(t), device?.Invoke(t))) is { } v)
                    last = v;
            return last;
        }

        [Fact]
        public void AnApuWellOverTheLimitIsNotHolding()
        {
            var verdict = Feed(new LimitHold(), 30, _ => 31.0);
            Assert.NotNull(verdict);
            Assert.False(verdict!.Value.Holding);
            Assert.Equal(DrawKind.Apu, verdict.Value.Kind);
            Assert.Equal(31.0, verdict.Value.Average);
        }

        [Fact]
        public void AnApuAtTheLimitIsHolding()
        {
            var verdict = Feed(new LimitHold(), 30, t => 12.5 + (t % 4 == 0 ? 0.8 : -0.4));
            Assert.True(verdict!.Value.Holding);
        }

        [Fact]
        public void ShortSpikesAboveTheMarginDoNotAlarm()
        {
            // A few samples far over the limit (loading, a boost) among ones at it.
            var verdict = Feed(new LimitHold(), 30, t => t % 10 == 0 ? 40 : 13);
            Assert.True(verdict!.Value.Holding);
        }

        [Fact]
        public void NoVerdictBeforeAFullWindow()
        {
            Assert.Null(Feed(new LimitHold(), 20, _ => 31.0));
        }

        [Fact]
        public void NothingIsSaidWhileTheLimitSettles()
        {
            // The limit changed at the start: the first 20 s can't count, so 30 s in there is no full window yet.
            Assert.Null(Feed(new LimitHold(), 30, _ => 31.0, since: Start));
        }

        [Fact]
        public void AMomentThatCantTellStartsTheWatchOver()
        {
            // Plugged in, Scarlett in front or a mode switch at 16 s: the window starts again after it.
            Assert.Null(Feed(new LimitHold(), 40, _ => 31.0, eligible: t => t != 16));
        }

        [Fact]
        public void ALimitChangeStartsTheWatchOver()
        {
            var hold = new LimitHold();
            LimitVerdict? last = null;
            for (int t = 0; t <= 30; t += 2)
                last = hold.Add(new DrawSample(Start.AddSeconds(t), t < 16 ? 13 : 25, Settled, true, 31.0, null)) ?? last;
            Assert.Null(last);
        }

        [Fact]
        public void WithoutAnApuReadingTheWholeDeviceIsUsedWithALargerMargin()
        {
            // 25 W for the whole device on a 13 W limit is a screen and the rest on top: holding. 39 W is not.
            Assert.True(Feed(new LimitHold(), 30, _ => null, _ => 25.0)!.Value.Holding);
            var verdict = Feed(new LimitHold(), 30, _ => null, _ => 39.0)!.Value;
            Assert.False(verdict.Holding);
            Assert.Equal(DrawKind.Device, verdict.Kind);
        }

        [Fact]
        public void NoReadingAtAllSaysNothing()
        {
            Assert.Null(Feed(new LimitHold(), 40, _ => null, _ => null));
        }
    }
}
