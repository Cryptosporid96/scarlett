using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What a way of control at work keeps between ticks (WayRun), and whose process a window in front is (ProcessDescent).</summary>
    public class WayRunTests
    {
        private const int Floor = 5, Max = 35;
        private static readonly DateTime T0 = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);
        private static DateTime At(double seconds) => T0.AddSeconds(seconds);

        private static int Step(WayRun run, PowerWay way, PowerWayState state, double at, bool frames = true, string profile = "game|battery", int profileWatts = 17) =>
            run.Step(profile, way, state, frames, profileWatts, Floor, Max, At(at));

        [Fact]
        public void StopClearsTheTraceRequestAndEverythingElse()
        {
            var run = new WayRun();
            Assert.Equal(17, Step(run, PowerWay.Dynamic, PowerWayState.Run, 0));
            Assert.True(run.TraceWanted);
            Assert.True(run.Active);
            run.Chosen = 11;
            int generation = run.Generation;

            Assert.True(run.Stop());
            Assert.False(run.TraceWanted);
            Assert.False(run.Active);
            Assert.Null(run.Profile);
            Assert.Equal(PowerWayState.Off, run.State);
            Assert.Equal(0, run.Chosen);
            Assert.NotEqual(generation, run.Generation); // a sample still under way is dropped
            // Nothing left to stop.
            Assert.False(run.Stop());
            // The next start is from the profile's limit again.
            Assert.Equal(17, Step(run, PowerWay.Dynamic, PowerWayState.Run, 10));
        }

        [Fact]
        public void AHoldDropsTheTraceRequestAndKeepsTheLimit()
        {
            var run = new WayRun();
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 0);
            run.Chosen = 9;
            // Home in front, or the device going to sleep.
            Assert.Equal(9, Step(run, PowerWay.Dynamic, PowerWayState.Hold, 2));
            Assert.False(run.TraceWanted);
            Assert.True(run.Active);
            // Back in front: the same limit, and the trace again.
            Assert.Equal(9, Step(run, PowerWay.Dynamic, PowerWayState.Run, 6));
            Assert.True(run.TraceWanted);
            Assert.Equal(At(6), run.RunSince);
        }

        [Fact]
        public void BatteryLifeWithoutFrameTimesNeverAsksForTheTrace()
        {
            var run = new WayRun();
            Step(run, PowerWay.BatteryLife, PowerWayState.Run, 0, frames: false);
            Assert.False(run.TraceWanted);
            Step(run, PowerWay.BatteryLife, PowerWayState.Run, 2, frames: true);
            Assert.True(run.TraceWanted);
        }

        [Fact]
        public void AWayStartsFromTheProfilesLimitInsideTheRange()
        {
            Assert.Equal(17, Step(new WayRun(), PowerWay.Dynamic, PowerWayState.Run, 0, profileWatts: 17));
            Assert.Equal(WayRun.StartWatts, Step(new WayRun(), PowerWay.Dynamic, PowerWayState.Run, 0, profileWatts: 0)); // Windows decides
            Assert.Equal(Max, Step(new WayRun(), PowerWay.Dynamic, PowerWayState.Run, 0, profileWatts: 50));
            Assert.Equal(Floor, Step(new WayRun(), PowerWay.Dynamic, PowerWayState.Hold, 0, profileWatts: 3));
        }

        [Fact]
        public void AnotherProfileStartsOverAndAnotherWayKeepsTheLimit()
        {
            var run = new WayRun();
            Step(run, PowerWay.BatteryLife, PowerWayState.Run, 0);
            run.Chosen = 8;
            run.Ceiling = 10;
            int generation = run.Generation;
            // Battery life's end time passed: Dynamic from here on, at the same limit, with no ceiling.
            Assert.Equal(8, Step(run, PowerWay.Dynamic, PowerWayState.Run, 2));
            Assert.Equal(0, run.Ceiling);
            Assert.NotEqual(generation, run.Generation);
            // Another game, or the charger: from that profile's own limit.
            Assert.Equal(20, Step(run, PowerWay.Dynamic, PowerWayState.Run, 4, profile: "other|battery", profileWatts: 20));
        }

        // A game held back by its CPU at 70 fps whatever the watts, under a target of 120: the rule finds out that more
        // watts don't help and remembers the rate (Reachable).
        private static void LearnThePlateau(WayRun run)
        {
            for (int i = 0; i < 200 && run.Rule.Reachable == null; i++)
                run.Chosen = run.Rule.Next(i * 2.0, run.Chosen, 120, new DynamicSample(70, 50), Floor, Max);
            Assert.NotNull(run.Rule.Reachable);
        }

        [Fact]
        public void AShortHoldKeepsWhatTheRuleLearned()
        {
            var run = new WayRun();
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 0);
            LearnThePlateau(run);
            // The full menu for ten seconds.
            Step(run, PowerWay.Dynamic, PowerWayState.Hold, 100);
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 110);
            Assert.NotNull(run.Rule.Reachable);
        }

        [Fact]
        public void ALongHoldOrAnotherWayStartsTheRuleOver()
        {
            var run = new WayRun();
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 0);
            LearnThePlateau(run);
            Step(run, PowerWay.Dynamic, PowerWayState.Hold, 100);
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 100 + WayRun.ShortHold.TotalSeconds);
            Assert.Null(run.Rule.Reachable);

            LearnThePlateau(run);
            Step(run, PowerWay.BatteryLife, PowerWayState.Run, 400);
            Assert.Null(run.Rule.Reachable);

            // A hold that began under another way does not count as this way's short hold.
            LearnThePlateau(run);
            Step(run, PowerWay.BatteryLife, PowerWayState.Hold, 500);
            Step(run, PowerWay.Dynamic, PowerWayState.Hold, 502);
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 504);
            Assert.Null(run.Rule.Reachable);
        }

        [Theory]
        [InlineData(10, true, true)]
        [InlineData(59, true, true)]
        [InlineData(60, true, false)]    // a minute or more: the game may be somewhere else
        [InlineData(10, false, false)]   // the limit was changed meanwhile
        [InlineData(-5, true, false)]
        public void WhatAHoldKeeps(double seconds, bool sameLimit, bool expected) =>
            Assert.Equal(expected, WayRun.KeepsWhatWasLearned(TimeSpan.FromSeconds(seconds), sameLimit));

        // ── Has it run, and does the game present ───────────────────────

        [Fact]
        public void AWayHasRunOnceItsGameWasInFront()
        {
            var run = new WayRun();
            Assert.False(run.RanFor("game|battery"));
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 0);
            Assert.True(run.RanFor("game|battery"));
            Assert.False(run.RanFor("other|battery"));
            // Behind Home: still the game the way has run for, so its limit is held.
            Step(run, PowerWay.Dynamic, PowerWayState.Hold, 2);
            Assert.True(run.RanFor("game|battery"));
            // Frozen, closed, or the charger: over.
            run.Stop();
            Assert.False(run.RanFor("game|battery"));
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 4);
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 6, profile: "game|plugged");
            Assert.False(run.RanFor("game|battery"));
            Assert.True(run.RanFor("game|plugged"));
        }

        [Fact]
        public void AGameThatPresentsNothingIsSaidOnceAfterAFewSamples()
        {
            var run = new WayRun();
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 0);
            Assert.False(run.Presented(true));
            for (int i = 1; i < PowerWays.QuietChecks; i++) Assert.False(run.Presented(false)); // a loading screen
            Assert.False(run.Quiet);
            Assert.True(run.Presented(false));   // said now
            Assert.True(run.Quiet);
            Assert.False(run.Presented(false));  // and not again
            Assert.True(run.Presented(true));    // frames again: said once
            Assert.False(run.Quiet);
            Assert.False(run.Presented(true));
            // A sample with frames in between starts the count over.
            for (int i = 1; i < PowerWays.QuietChecks; i++) Assert.False(run.Presented(false));
            Assert.False(run.Presented(true));
            for (int i = 1; i < PowerWays.QuietChecks; i++) Assert.False(run.Presented(false));
            Assert.False(run.Quiet);
            // A hold ends it: back in front the count starts over.
            Assert.True(run.Presented(false));
            Step(run, PowerWay.Dynamic, PowerWayState.Hold, 10);
            Assert.False(run.Quiet);
        }

        // ── How often a way moves the limit ─────────────────────────────

        /// <summary>One minute of samples every half second from <paramref name="from"/>, the first <paramref name="moves"/> of them moving the limit; what the samples gave back.</summary>
        private static List<(int Moves, bool Hunting)> Minute(WriteRate rate, double from, int moves)
        {
            var ended = new List<(int, bool)>();
            for (int i = 0; i < 120; i++)
                if (rate.Sample(from + i * 0.5, i < moves) is { } end) ended.Add(end);
            return ended;
        }

        [Fact]
        public void ASceneChangeIsNotHunting()
        {
            var rate = new WriteRate();
            // Eight moves in a row, then none: the minute is counted when it ends, and nothing more is said.
            Assert.Empty(Minute(rate, 0, 8));
            Assert.Equal(new[] { (8, false) }, Minute(rate, 60, 0));
            Assert.Equal(new[] { (0, false) }, Minute(rate, 120, 0));
        }

        [Fact]
        public void ThreeBusyMinutesInARowAreHunting()
        {
            var rate = new WriteRate();
            Assert.Empty(Minute(rate, 0, 25));
            Assert.Equal(new[] { (25, false) }, Minute(rate, 60, 25));
            Assert.Equal(new[] { (25, false) }, Minute(rate, 120, 25));
            // The third busy minute ends: said, and the count of busy minutes starts over.
            Assert.Equal(new[] { (25, true) }, Minute(rate, 180, 25));
            Assert.Equal(new[] { (25, false) }, Minute(rate, 240, 25));
            Assert.Equal(new[] { (25, false) }, Minute(rate, 300, 25));
            Assert.Equal(new[] { (25, true) }, Minute(rate, 360, 0));
        }

        [Fact]
        public void AMinuteAtOrUnderTheBoundStartsTheCountOver()
        {
            var rate = new WriteRate();
            Minute(rate, 0, 25);
            Minute(rate, 60, 25);
            // Twenty is not more than twenty.
            Assert.Equal(new[] { (25, false) }, Minute(rate, 120, WriteRate.Many));
            Assert.Equal(new[] { (WriteRate.Many, false) }, Minute(rate, 180, 25));
            Assert.Equal(new[] { (25, false) }, Minute(rate, 240, 25));
            Assert.Equal(new[] { (25, false) }, Minute(rate, 300, 25));
            Assert.Equal(new[] { (25, true) }, Minute(rate, 360, 0));
        }

        [Fact]
        public void ALongPauseStartsEverythingOver()
        {
            var rate = new WriteRate();
            Minute(rate, 0, 25);
            Minute(rate, 60, 25);
            Minute(rate, 120, 25);
            // The game left the front for three minutes in the third busy minute: nothing is said about it afterwards.
            Assert.Empty(Minute(rate, 360, 25));
            Assert.Equal(new[] { (25, false) }, Minute(rate, 420, 0));
            rate.Reset();
            Assert.Empty(Minute(rate, 480, 25));
        }

        // ── A fault in the way's work ───────────────────────────────────

        [Fact]
        public void ARuleThatThrowsTurnsTheWayOffAndIsLoggedOnce()
        {
            var run = new WayRun();
            var guard = new WayGuard();
            var log = new List<string>();
            int stops = 0;
            void Stop() { stops++; run.Stop(); }
            // The tick's part: the limit the way gives.
            int? Tick() => guard.Limit(() => Step(run, PowerWay.Dynamic, PowerWayState.Run, 0), Stop, log.Add);
            // A sample's part: the rule decides. This rule throws.
            void Sample(Func<int> rule) => guard.Step(() => run.Chosen = rule(), Stop, log.Add);

            Assert.Equal(17, Tick());
            Assert.True(run.TraceWanted);
            Sample(() => run.Rule.Next(0, run.Chosen, 120, new DynamicSample(50, 99), Floor, Max));
            Assert.False(guard.Faulted);

            Sample(() => throw new InvalidOperationException("the rule broke"));
            Assert.True(guard.Faulted);
            Assert.Equal(1, stops);
            Assert.False(run.Active);
            Assert.False(run.TraceWanted);
            Assert.Single(log);
            Assert.Contains("the rule broke", log[0]);

            // From here on no way is at work (the caller applies the profile's own limit), and nothing more is run or logged.
            Assert.Null(Tick());
            Sample(() => throw new InvalidOperationException("again"));
            Assert.Null(Tick());
            Assert.Equal(1, stops);
            Assert.Single(log);
            Assert.False(run.Active);
        }

        [Fact]
        public void AFaultInTheTickItselfGivesNoLimitAndDoesNotEscape()
        {
            var guard = new WayGuard();
            var log = new List<string>();
            Assert.Null(guard.Limit(() => throw new NullReferenceException(), () => throw new InvalidOperationException("stop failed too"), log.Add));
            Assert.True(guard.Faulted);
            Assert.Single(log);
            // A log that throws does not escape either.
            var other = new WayGuard();
            other.Step(() => throw new Exception("x"), () => { }, _ => throw new Exception("log failed"));
            Assert.True(other.Faulted);
        }

        // ── Whose process is in front ───────────────────────────────────

        [Fact]
        public void AProgramStartedByAListedProgramIsFound()
        {
            // 100 is the launcher listed for a game added by hand; it started 200 (a helper), which started 300 (the game).
            var parents = new Dictionary<int, int> { [100] = 50, [200] = 100, [300] = 200, [400] = 50, [50] = 4 };
            var listed = new[] { 100 };
            Assert.Equal(100, ProcessDescent.AncestorAmong(200, parents, listed));
            Assert.Equal(100, ProcessDescent.AncestorAmong(300, parents, listed));
            Assert.Equal(0, ProcessDescent.AncestorAmong(400, parents, listed));   // a sibling: something else
            Assert.Equal(0, ProcessDescent.AncestorAmong(100, parents, listed));   // not its own ancestor
            Assert.Equal(0, ProcessDescent.AncestorAmong(999, parents, listed));   // unknown
            Assert.Equal(0, ProcessDescent.AncestorAmong(300, parents, Array.Empty<int>()));
            // The nearest listed one.
            Assert.Equal(200, ProcessDescent.AncestorAmong(300, parents, new[] { 100, 200 }));
        }

        [Fact]
        public void TheWalkEndsOnALoopAndAfterAFewParents()
        {
            var loop = new Dictionary<int, int> { [10] = 11, [11] = 12, [12] = 10 };
            Assert.Equal(0, ProcessDescent.AncestorAmong(10, loop, new[] { 99 }));
            // A chain longer than MaxDepth: an ancestor that far up is not followed.
            var chain = new Dictionary<int, int>();
            for (int pid = 1000; pid < 1000 + ProcessDescent.MaxDepth + 2; pid++) chain[pid + 1] = pid;
            int last = 1000 + ProcessDescent.MaxDepth + 2;
            Assert.Equal(1000 + 2, ProcessDescent.AncestorAmong(last, chain, new[] { 1000 + 2 }));
            Assert.Equal(0, ProcessDescent.AncestorAmong(last, chain, new[] { 1000 }));
        }

        // ── The frame rate after a limit change ─────────────────────────

        [Fact]
        public void AMoveIsFollowedForFourSecondsAndSaidInOneLine()
        {
            var trace = new MoveTrace();
            Assert.Null(trace.Sample(0.5, 30, null));   // nothing moved yet
            Assert.Null(trace.Moved(10, 17, 16, 30.9));
            string? line = null;
            for (int i = 1; i <= MoveTrace.Readings; i++)
            {
                Assert.Null(line);
                // In force after 0.9 s, known from the second reading on; later values don't replace it.
                line = trace.Sample(10 + i * 0.5, i == 3 ? null : 31.0 - i, i < 2 ? null : 0.9 + i);
            }
            Assert.Equal("after 17 → 16 W (30.9 fps before, in force after 2.9 s): 0.5 s 30.0, 1.0 s 29.0, 1.5 s –, 2.0 s 27.0, 2.5 s 26.0, 3.0 s 25.0, 3.5 s 24.0, 4.0 s 23.0", line);
            Assert.Null(trace.Sample(15, 30, null));    // said: closed
        }

        [Fact]
        public void TheNextMoveClosesTheOneBeforeAndAHoldDropsIt()
        {
            var trace = new MoveTrace();
            trace.Moved(10, 17, 16, 30.9);
            trace.Sample(10.5, 27.0, null);
            Assert.Equal("after 17 → 16 W (30.9 fps before): 0.5 s 27.0", trace.Moved(11, 16, 17, 27.0));
            // Nothing read before the next move: no line.
            Assert.Null(trace.Moved(11.5, 17, 18, null));
            trace.Sample(12, 28.0, 0.8);
            trace.Drop();
            Assert.Null(trace.Moved(20, 18, 17, 31.0));
        }
    }
}
