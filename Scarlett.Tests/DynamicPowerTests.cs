using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using Xunit;
using static Scarlett.Tests.DynamicReplayPlants;

namespace Scarlett.Tests
{
    /// <summary>
    /// Dynamic's rule against replays of two devices (DynamicReplay.cs) and against its contract. "Capped" runs are the
    /// main case: the caller sets the driver's frame cap to the target while Dynamic runs, so room shows only in the GPU
    /// reading and in one-watt trials. Uncapped runs are the fallback, where surplus frames show room.
    /// </summary>
    public class DynamicPowerTests
    {
        // ---- the scenes ----

        private static DynamicReplayRun StepTo40(int seed, bool capped)
            => DynamicReplay.Run(Go2Plant(noise: 1.0, capped: capped), _ => 40, 30, 120, Go2Settle, (ulong)seed);

        private static DynamicReplayRun TargetChanges(int seed, bool capped)
            => DynamicReplay.Run(Go2Plant(noise: 1.0, capped: capped), t => t < 60 ? 40 : t < 180 ? 30 : 40, 30, 300, Go2Settle, (ulong)seed);

        private static DynamicReplayRun Sawtooth(int seed, bool capped)
            => DynamicReplay.Run(Go2Plant(Drift(seed * 0.37 % 1.0), noise: 1.5, capped: capped), _ => 30, 20, 300, Go2Settle, (ulong)seed);

        private static DynamicReplayRun CantReach(int seed)
            => DynamicReplay.Run(Go2Plant(_ => 0.9, noise: 1.0, top: 43.0, capped: true), _ => 60, 21, 300, Go2Settle, (ulong)seed);

        private static DynamicReplayRun Ally(int target, int startIndex)
            => DynamicReplay.Run(AllyPlant(true), _ => target, 25, 300, AllySettle, 7, startTime: Seconds[startIndex]);

        private static DynamicReplayRun SceneChange(int seed)
            => DynamicReplay.Run(Go2Plant(t => t < 60 || t >= 120 ? 1.15 : 0.85, noise: 1.0, capped: true), _ => 40, 20, 180, Go2Settle, (ulong)seed);

        private static DynamicReplayRun Steady(int seed, bool gpuRoom)
            => DynamicReplay.Run(new DynamicReplayPlant
            {
                Free = (t, w) => Go2At(w),
                Gpu = gpuRoom ? Go2Gpu : Busy,
                Noise = 0.03,
                Relative = true,
                Cap = true,
                CapNoise = 0.9,
            }, _ => 30, 20, 360, Go2Settle, (ulong)seed);

        private static DynamicReplayRun CpuBound(int seed)
            => DynamicReplay.Run(new DynamicReplayPlant
            {
                Free = (t, w) => w >= 12 ? 70.0 : 70.0 - 6.0 * (12 - w),
                Gpu = (t, w, fps, free, noise) => 60.0,
                Noise = 4.0,
            }, _ => 120, 25, 300, AllySettle, (ulong)seed);

        // ---- 1. Go 2 step response ----

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void StepTo40Capped(int seed)
        {
            DynamicReplayRun run = StepTo40(seed, true);
            var (entry, way) = run.Entry(40, 0);
            // 30 W gives 48: the GPU reads about 83 %, so the first step is three watts (half the 8 fps it could give over
            // a slope of 0.7 × 48 ÷ 30), then the GPU and one-watt trials take it to 17 W, about one move a settle: 13 W
            // in some ten moves of 1.9 s each. The port gives 11–15 s over 200 seeds.
            Assert.NotNull(entry);
            Assert.True(entry <= 20, $"in the band after {entry} s");
            // Never under the band on the way down: every step stops above the knee.
            Assert.True(way >= 40 - 1.2, $"lowest on the way {way}");
            // With the cap the rate never goes over the target.
            Assert.Equal(0.0, run.Above);
            // Once there, given-back trials are the only time under the band: one settle and one reading each, and the
            // doubling waits allow about four in two minutes. The port gives 6–8 s.
            Assert.True(run.Below <= 12, $"below {run.Below} s");
            Assert.True(run.Watts - run.OracleWatts <= 1.0, $"{run.Watts:F2} W against {run.OracleWatts:F2}");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void StepTo40Uncapped(int seed)
        {
            DynamicReplayRun run = StepTo40(seed, false);
            var (entry, _) = run.Entry(40, 0);
            // The surplus (48 against 40) is seen at once: half of it over the slope, then single watts within 10 %.
            Assert.NotNull(entry);
            Assert.True(entry <= 15, $"in the band after {entry} s");
            // Over the target only on the way down: a few settles. The port gives 3–9 s.
            Assert.True(run.Above <= 12, $"above {run.Above} s");
            Assert.True(run.Watts - run.OracleWatts <= 1.0, $"{run.Watts:F2} W against {run.OracleWatts:F2}");
        }

        // ---- 2. target changes ----

        [Theory]
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(3, true)]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(3, false)]
        public void TargetChangesBothWays(int seed, bool capped)
        {
            DynamicReplayRun run = TargetChanges(seed, capped);
            var (down, wayDown) = run.Entry(30, 60);
            var (up, _) = run.Entry(40, 180, up: true);
            // 40 → 30: a surplus of about 17 fps (uncapped: seen; capped: the GPU drops to about 64 %), but half of it over
            // the steepest slope seen (the knee's) is about a watt, so the rule steps a watt a settle: 17 W to 14 W in
            // three moves. The port gives 2–6.5 s.
            Assert.NotNull(down);
            Assert.True(down <= 10, $"40 → 30 took {down} s");
            Assert.True(wayDown >= 30 - 1, $"lowest on the way down {wayDown}");
            // The knee: 14 W gives 32 and 13 W gives 24. A one-watt trial to 13 W is the only way to learn that 14 W
            // is the floor here; it costs one settle and one reading at 24 fps before the give-back, once per wait. Nothing
            // goes lower than that one watt.
            Assert.True(run.LowestBetween(61, 180) >= 24, $"lowest at 30 {run.LowestBetween(61, 180)}");
            // 30 → 40: 14 W gives 32, eight short, far under: a raise at once on the slope known near 14 W, and a second
            // one settle later. The port gives 2–4 s.
            Assert.NotNull(up);
            Assert.True(up <= 6, $"30 → 40 took {up} s");
            Assert.True(run.LowestBetween(181, 300) >= 32, $"lowest at 40 {run.LowestBetween(181, 300)}");
            if (capped) Assert.Equal(0.0, run.Above);
            Assert.True(run.Watts - run.OracleWatts <= 0.5, $"{run.Watts:F2} W against {run.OracleWatts:F2}");
        }

        // ---- 3. the sawtooth ----

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void SawtoothCapped(int seed)
        {
            DynamicReplayRun run = Sawtooth(seed, true);
            Assert.Equal(0.0, run.Above);
            // The load drifts by ±15 % every 70 s, so the limit that holds 30 moves between 13 and 15 W; the rule
            // follows within a raise when the scene gets heavier, and its trials find the lower limit when it gets
            // lighter. Under the band: the drift's rises before a raise, plus given-back trials. The port gives
            // 18–84 s of 300 over 200 seeds.
            Assert.True(run.Below <= 100, $"below {run.Below} s");
            Assert.True(Math.Abs(run.Watts - run.OracleWatts) <= 0.75, $"{run.Watts:F2} W against {run.OracleWatts:F2}");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void SawtoothUncapped(int seed)
        {
            // The knee makes 5 % over unavoidable: at the scene's middle load 14 W gives 32 (6.7 % over 30) and 13 W gives
            // 24, so the fewest watts that hold 30 sit more than 5 % over it. One watt is the finest step there is.
            Assert.True(Go2At(14) > 30 * 1.05 && Go2At(13) < 30 - 1);
            DynamicReplayRun run = Sawtooth(seed, false);
            // So the time over 5 % is about the share of the drift during which 14 W is the answer (the port gives 154–198 s
            // of 300), while the watts stay on the oracle's.
            Assert.True(run.Above >= 100 && run.Above <= 220, $"above {run.Above} s");
            Assert.True(run.Below <= 60, $"below {run.Below} s");
            Assert.True(Math.Abs(run.Watts - run.OracleWatts) <= 0.5, $"{run.Watts:F2} W against {run.OracleWatts:F2}");
        }

        // ---- 4. can't reach ----

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void CantReach60(int seed)
        {
            DynamicReplayRun run = CantReach(seed);
            // The game tops out at 43 from 21 W up (0.9 × the table): a raise past it gains nothing, is undone and marks
            // the limit; trials then go down to the fewest watts that still give what the game does, within its band.
            // The oracle is 21 W; the port ends at 19–23 W over 200 seeds.
            Assert.InRange(run.End, 19, 23);
            Assert.NotNull(run.FinalReachable);
            Assert.InRange(run.FinalReachable!.Value, 39, 44);
            // Writes after the first minute: probes (30 s doubling), the dips the noise makes under what the game gives,
            // and given-back trials, each on its own doubling wait. The port gives 8–35 over 200 seeds.
            Assert.True(run.WritesBetween(60, 300) <= 40, $"{run.WritesBetween(60, 300)} writes after the first minute");
        }

        // ---- 5. the Ally replay ----

        [Theory]
        [InlineData(120)]
        [InlineData(60)]
        [InlineData(30)]
        public void AllyFromEveryTenthStart(int target)
        {
            for (int start = 0; start < Seconds.Length; start += 10)
            {
                DynamicReplayRun run = Ally(target, start);
                // 25 W gives everything this scene has (60, dips included); the dips are the scene's own, so raises in
                // them gain nothing and are undone at once. Above 27 W only during raises and probes being judged: the
                // port gives at most 12.5 s from any of the 99 starts.
                Assert.True(run.SecondsAbove(27) <= 15, $"start {start}: {run.SecondsAbove(27)} s above 27 W");
                // Ends at the oracle (25 W, or 14 W for a 30 target where 14 W gives 32) or a watt under it.
                Assert.True(run.End <= (target == 30 ? 14 : 25), $"start {start}: ends at {run.End} W");
                if (target == 120)
                {
                    Assert.NotNull(run.FinalReachable);
                    Assert.InRange(run.FinalReachable!.Value, 57, 60);
                }
                else Assert.Null(run.FinalReachable);
                // Writes over five minutes: trials and their give-backs on doubling waits, and raises in the scene's
                // dips that are undone. The port gives at most 37.
                Assert.True(run.Changes.Count <= 45, $"start {start}: {run.Changes.Count} writes");
            }
        }

        // ---- 6. scene changes ----

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void SceneChangesBothWays(int seed)
        {
            DynamicReplayRun run = SceneChange(seed);
            DynamicReplayPlant p = run.Plant;
            // Light → heavy at 60 s: the rate falls by about a quarter, far under: a raise at once, judged one settle
            // later, and the next one sized on the slope that raise showed. Back in the band within two to three
            // settles; the port gives 2.5–8.5 s for 90 % of 200 seeds (27.5 s at worst).
            var (up, _) = run.Entry(40, 60, up: true);
            Assert.NotNull(up);
            Assert.True(up <= 10, $"back in the band after {up} s");
            int over = 0;
            for (int k = 0; k < 60; k++) over = Math.Max(over, run.LimitAt(60 + k * 0.5));
            over -= p.Oracle(61, 40);
            // A step is capped by what the slope is worth and by MaxStep; the port overshoots by 0–4 W for 99 % of seeds.
            Assert.True(over <= 4, $"{over} W over the oracle");
            // Heavy → light at 120 s: the GPU reading drops (capped) and the surplus step follows. The port gives
            // 2.5–12.5 s to come within a watt of the oracle.
            double down = 0;
            while (120 + down < 180 && run.LimitAt(120 + down) > p.Oracle(121, 40) + 1) down += 0.5;
            Assert.True(down <= 15, $"down within a watt after {down} s");
        }

        // ---- 7. stability ----

        [Theory]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(3, false)]
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(3, true)]
        public void SteadySceneWritesAreBoundedByTheWaits(int seed, bool gpuRoom)
        {
            DynamicReplayRun run = Steady(seed, gpuRoom);
            // Held at 30 by the cap, ±3 %: the rule ends at 14 W and the trial to 13 W (24 fps) is given back each time.
            // The waits double from 10 s (10, 20, 40, 80, 160, 300), one trial and one give-back per wait, so from the
            // 60 s mark on only the waits of 40, 80 and 160 s (and perhaps one more) end in the five minutes: at most
            // four pairs. The port gives 6 for nearly every seed, 8 at most.
            Assert.True(run.WritesBetween(60, 360) <= 8, $"{run.WritesBetween(60, 360)} writes in the last five minutes");
            Assert.Equal(14, run.End);
        }

        // ---- 8. CPU-bound ----

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void CpuBoundSettlesAtTheLowestLimitThatGivesItsTop(int seed)
        {
            DynamicReplayRun run = CpuBound(seed);
            // 70 fps from 12 W up: raises gain nothing and are undone, trials go down to 12 W, and the 11 W trial
            // (64 fps) is given back. The port ends at 12 W for 99 % of 200 seeds (14 W at most).
            Assert.InRange(run.End, 12, 13);
            Assert.NotNull(run.FinalReachable);
            Assert.InRange(run.FinalReachable!.Value, 66, 74);
            // ±4 fps of noise on 70 puts readings under what the game gives often; each such dip is a raise that is
            // undone, and the waits double. The port gives 9–49 writes after the first minute.
            Assert.True(run.WritesBetween(60, 300) <= 50, $"{run.WritesBetween(60, 300)} writes after the first minute");
        }

        // ---- 9. the contract ----

        /// <summary>A game: calls every dt seconds from t0 to t1, the rate given by fps(limit). Returns every (time, limit, next).</summary>
        private static List<(double T, int Limit, int Next, int? Reachable)> Play(DynamicPower rule, Func<int, double> fps, ref int limit,
            double t0, double t1, int target = 60, double gpu = 99)
        {
            var log = new List<(double, int, int, int?)>();
            for (double t = t0; t <= t1 + 1e-9; t += 2.0)
            {
                int next = rule.Next(t, limit, target, new DynamicSample(fps(limit), gpu), 5, 35);
                log.Add((t, limit, next, rule.Reachable));
                limit = next;
            }
            return log;
        }

        private static double Edge(int limit) => limit >= 20 ? 60.0 : 50.0;

        [Fact]
        public void NoFrameDataHolds()
        {
            var rule = new DynamicPower();
            foreach (double t in new[] { 1.0, 3.0, 5.0, 7.0 })
                Assert.Equal(20, rule.Next(t, 20, 60, new DynamicSample(null, 50), 5, 35));
        }

        [Fact]
        public void ClampsToFloorAndCeiling()
        {
            var rule = new DynamicPower();
            Assert.Equal(35, rule.Next(1, 40, 60, new DynamicSample(60, 99), 5, 35));
            Assert.Equal(5, rule.Next(3, 3, 60, new DynamicSample(60, 99), 5, 35));
            // A ceiling under the floor counts as the floor.
            Assert.Equal(10, rule.Next(5, 20, 60, new DynamicSample(60, 99), 10, 8));
        }

        [Fact]
        public void LoweringIsGivenBackAtTheFirstSettledReadingAndItsWaitDoublesToFiveMinutes()
        {
            // 20 W gives 60, 19 W gives 50: every trial to 19 W is given back at its first reading.
            var rule = new DynamicPower();
            int limit = 20;
            var log = Play(rule, Edge, ref limit, 1, 1300);
            var moves = log.FindAll(e => e.Next != e.Limit);
            for (int i = 0; i < moves.Count; i += 2)
            {
                Assert.Equal((20, 19), (moves[i].Limit, moves[i].Next));
                // Given back at the very next call.
                Assert.Equal((19, 20), (moves[i + 1].Limit, moves[i + 1].Next));
                Assert.Equal(moves[i].T + 2, moves[i + 1].T);
            }
            // The first trial after 5 quiet seconds; then each wait twice the last, from 10 s, up to 300 s.
            var trials = new List<double>();
            for (int i = 0; i < moves.Count; i += 2) trials.Add(moves[i].T);
            Assert.Equal(new[] { 7.0, 19, 41, 83, 165, 327, 629, 931, 1233 }, trials);
        }

        [Fact]
        public void RaiseWithNoGainIsUndoneAtOnceAndReachableIsSetThenCleared()
        {
            // 50 fps whatever the watts, against a 60 target.
            var rule = new DynamicPower();
            int limit = 20;
            var log = Play(rule, _ => 50.0, ref limit, 1, 9);
            Assert.Equal((20, 22), (log[0].Limit, log[0].Next)); // far under: a raise at once, two watts on the prior
            Assert.Null(log[0].Reachable);                         // climbing
            Assert.Equal((22, 20), (log[1].Limit, log[1].Next)); // no gain: undone at the first settled reading
            Assert.Equal(50, log[1].Reachable);                    // known from the verdict on, also while the undo is judged
            Assert.Equal(50, log[2].Reachable);                    // settled: what the game gives
            Assert.Equal(50, log[4].Reachable);
            Assert.Equal(20, log[4].Next);
            // The game reaches the target again: cleared.
            rule.Next(11, 20, 60, new DynamicSample(60, 99), 5, 35);
            Assert.Null(rule.Reachable);
        }

        [Fact]
        public void CurrentTheRuleDidNotReturnDropsWhatWasWaiting()
        {
            var rule = new DynamicPower();
            int limit = 20;
            Play(rule, Edge, ref limit, 1, 7); // a trial to 19 W at 7 s
            Assert.Equal(19, limit);
            // The user sets 25 W instead. 50 fps there would have given the trial back to 20 W; with the trial
            // dropped it is a reading far under the target at 25 W, and the rule raises from 25.
            Assert.Equal(27, rule.Next(9, 25, 60, new DynamicSample(50, 99), 5, 35));
        }

        [Fact]
        public void ChangedTargetActsAtOnce()
        {
            var rule = new DynamicPower();
            int limit = 20;
            Play(rule, Edge, ref limit, 1, 11);
            Assert.Equal(20, limit);
            // 60 fps against a new target of 40 is far over: a lowering at the first call.
            Assert.Equal(19, rule.Next(13, 20, 40, new DynamicSample(60, 99), 5, 35));
        }

        [Fact]
        public void ChangedTargetClearsTheWaits()
        {
            // The trial to 19 W was given back at 9 s, so 19 W waits until 19 s. With the same target the trial at
            // 18.5 s is held; with a new target (59, still in the band at 60) the wait is gone and the trial goes.
            foreach (int target in new[] { 60, 59 })
            {
                var rule = new DynamicPower();
                int limit = 20;
                Play(rule, Edge, ref limit, 1, 11);
                int last = 0;
                foreach (double t in new[] { 13.0, 15, 17, 18.5 }) last = rule.Next(t, 20, target, new DynamicSample(60, 99), 5, 35);
                Assert.Equal(target == 60 ? 20 : 19, last);
            }
        }

        [Fact]
        public void ResetForgetsEverything()
        {
            var used = new DynamicPower();
            int limit = 20;
            Play(used, _ => 50.0, ref limit, 1, 13);
            used.Widen();
            used.Reset();
            int a = 20, b = 20;
            var fromUsed = Play(used, Edge, ref a, 1, 61);
            var fromNew = Play(new DynamicPower(), Edge, ref b, 1, 61);
            Assert.Equal(fromNew, fromUsed);
        }

        [Fact]
        public void WidenDoublesTheBand()
        {
            // 58 against 60: under the 1.8 fps band, so a raise after a second of it; Widen() makes the band 3.6.
            var plain = new DynamicPower();
            int a = 20;
            Assert.Contains(Play(plain, _ => 58.0, ref a, 1, 7), e => e.Next > e.Limit);
            var wide = new DynamicPower();
            wide.Widen();
            int b = 20;
            Assert.DoesNotContain(Play(wide, _ => 58.0, ref b, 1, 7), e => e.Next != e.Limit);
        }

        [Fact]
        public void WidenDoublesTheQuietBeforeATrial()
        {
            var plain = new DynamicPower();
            int a = 20;
            Assert.Equal(7.0, Play(plain, _ => 60.0, ref a, 1, 13).Find(e => e.Next != e.Limit).T);
            var wide = new DynamicPower();
            wide.Widen();
            int b = 20;
            Assert.Equal(11.0, Play(wide, _ => 60.0, ref b, 1, 13).Find(e => e.Next != e.Limit).T);
        }
    }
}
