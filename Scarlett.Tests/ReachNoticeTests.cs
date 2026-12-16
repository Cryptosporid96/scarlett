using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Dynamic's "Can't reach" line (ReachNotice): when it comes on, what keeps it, what clears it, and the rate it names.</summary>
    public class ReachNoticeTests
    {
        private const string Game = "schedule-i|battery";
        private const double Every = 0.5;

        /// <summary>Samples every half second from <paramref name="from"/> to <paramref name="to"/> (exclusive); returns the last answer.</summary>
        private static int? Run(ReachNotice n, double from, double to, Func<double, double?> fps, Func<double, int?> rule, int target = 45, string key = Game)
        {
            int? last = null;
            for (double t = from; t < to - 1e-9; t += Every) last = n.Sample(t, key, target, rule(t), fps(t));
            return last;
        }

        [Fact]
        public void ComesOnOnlyOnceTheRuleHasSaidSoForTenSeconds()
        {
            var n = new ReachNotice();
            Assert.Null(Run(n, 0, 9.5, _ => 30, _ => 30));
            Assert.False(n.Shown);
            Assert.Equal(30, n.Sample(10, Game, 45, 30, 30));
            Assert.True(n.Shown);
        }

        [Fact]
        public void ARuleThatComesAndGoesBeforeTenSecondsNeverShowsIt()
        {
            var n = new ReachNotice();
            // Says so for 6 s, then not for 1 s, over and over.
            Run(n, 0, 60, _ => 30, t => t % 7 < 6 ? 30 : null);
            Assert.False(n.Shown);
        }

        [Fact]
        public void StaysThroughTheRulesRetriesAndTheScenesSwings()
        {
            // Schedule I on a Legion Go 2 (2026-12-16): the rule's verdict came and went every few seconds while the game
            // gave 25–40 fps against a 45 fps target. Once on, the line stays on the whole time.
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            Assert.True(n.Shown);
            for (double t = 10.5; t < 600; t += Every)
            {
                double fps = 32 + 8 * Math.Sin(t / 3); // 24..40
                int? rule = (int)t % 9 < 4 ? null : 30;
                Assert.NotNull(n.Sample(t, Game, 45, rule, fps));
            }
        }

        [Fact]
        public void NamesTheTenSecondAverageAsItMoves()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            Assert.Equal(36, Run(n, 10.5, 30, _ => 36, _ => null));
        }

        [Fact]
        public void AFewReadingsAtTheTargetDoNotClearIt()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            // Three seconds at 46 fps, the rest of the ten at 30: the average is short of the target.
            Assert.NotNull(Run(n, 10.5, 30, t => t % 10 < 3 ? 46 : 30, _ => null));
            Assert.True(n.Shown);
        }

        [Fact]
        public void ATenSecondAverageInTheTargetsBandClearsIt()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            // 44 fps is within the band of 45 (3 %, 1.35 fps): cleared once ten seconds of it are in.
            int? last = 0;
            double clearedAt = double.NaN;
            for (double t = 10.5; t < 30; t += Every)
            {
                last = n.Sample(t, Game, 45, null, 44);
                if (last == null && double.IsNaN(clearedAt)) clearedAt = t;
            }
            Assert.Null(last);
            Assert.False(n.Shown);
            Assert.InRange(clearedAt, 18.5, 20.5);
        }

        [Fact]
        public void AnAverageJustUnderTheBandKeepsIt()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            Assert.NotNull(Run(n, 10.5, 60, _ => 43.5, _ => null));
        }

        [Fact]
        public void ANewTargetClearsIt()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            Assert.Null(n.Sample(11, Game, 30, null, 30));
            Assert.False(n.Shown);
            // And it needs another ten seconds of the rule's word at the new target.
            Assert.Null(Run(n, 11.5, 20, _ => 25, _ => 25, target: 30));
            Assert.Equal(25, Run(n, 20, 22, _ => 25, _ => 25, target: 30));
        }

        [Fact]
        public void AnotherGameOrPowerSourceClearsIt()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            Assert.Null(n.Sample(11, "schedule-i|plugged", 45, 30, 30));
            Assert.Null(n.Sample(11.5, "haste|battery", 45, 30, 30));
            Assert.False(n.Shown);
        }

        [Fact]
        public void ClearForgetsEverything()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            n.Clear();
            Assert.False(n.Shown);
            Assert.Null(n.Sample(11, Game, 45, 30, 30));
        }

        [Fact]
        public void NoFramesKeepTheLastRateNamed()
        {
            var n = new ReachNotice();
            Run(n, 0, 10.5, _ => 30, _ => 30);
            // The game stops presenting for a while (a loading screen): the line stays, naming the last average.
            Assert.Equal(30, Run(n, 10.5, 40, _ => null, _ => null));
        }

        [Theory]
        [InlineData(30, 1.0)]
        [InlineData(45, 1.35)]
        [InlineData(60, 1.8)]
        public void TheBandIsTheRulesBase(int target, double band) =>
            Assert.Equal(band, ReachNotice.Band(target), 6);
    }
}
