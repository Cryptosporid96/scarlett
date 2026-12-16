using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using Xunit;
using static Scarlett.Tests.DynamicReplayPlants;

namespace Scarlett.Tests
{
    /// <summary>
    /// Dynamic's rule against replays of three device models (DynamicReplay.cs) and against its contract. Dynamic does
    /// not cap the frame rate, so uncapped runs are the main case: surplus frames show room. "Capped" runs are the side
    /// case of a frame limit the player set at the target, where room shows only in the GPU reading and in one-watt trials.
    /// The figures quoted are the Python port's (the same rule) over the seeds named.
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
            // 30 W gives 48: the GPU reads about 83 %, so the first step is the whole 8 fps it could give (20 % over)
            // over the prior slope, 48 ÷ (30 − 4): 4 W. The GPU then shows almost nothing lost (the curve is flat up
            // there), so the next step is twice the size, and the GPU and one-watt trials take it to 17 W. The port
            // gives 10 s for seeds 1–3 (round 7: 6–8 s on a prior of 0.7 × 48 ÷ 30, flatter than this curve's top
            // and so a bigger first step; without the doubling 14–16 s).
            Assert.NotNull(entry);
            Assert.True(entry <= 10, $"in the band after {entry} s");
            // Never under the band on the way down: every step stops above the knee.
            Assert.True(way >= 40 - 1.2, $"lowest on the way {way}");
            // With the cap the rate never goes over the target.
            Assert.Equal(0.0, run.Above);
            // Once there, given-back trials are the only time under the band: one settle and one reading each, and the
            // doubling waits allow about four in two minutes. The port gives 8 s.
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
            // The surplus (49.7 against 40) is seen at once: 9.7 fps over the prior slope, 49.7 ÷ (30 − 4) = 1.9 fps a
            // watt, is 5 W; 25 W still gives 48.3, so the next step is twice the size (6 W, to 19 W); then single watts
            // within 10 %.
            Assert.NotNull(entry);
            // The port gives 11 s, each lowering waiting for a mean of the readings after it (round 7: 8 s; its prior,
            // 0.7 × fps ÷ watts, is flatter than this curve's top above 20 W, and its first step was MaxStep). Moved from
            // 10 s in round 8: the offset prior fits Haste's 9–12 W, where the Go 2 spends its time, and overestimates
            // the slope of a top this flat (0.1–1.5 fps a watt over 17 W); the doubling wins back most of it.
            Assert.True(entry <= 12, $"in the band after {entry} s");
            // Over the target only on the way down: a few settles. The port gives 8 s (round 7: 5 s; moved from 7 s with
            // the entry).
            Assert.True(run.Above <= 9, $"above {run.Above} s");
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
            // three moves (uncapped, the rate held at 40 is carried as a surplus over 30 and lowered for at the first
            // reading). The port gives 0 s: the first lowering already lands in the band, never under it.
            Assert.NotNull(down);
            Assert.True(down <= 2, $"40 → 30 took {down} s");
            Assert.True(wayDown >= 30 - 1, $"lowest on the way down {wayDown}");
            // The knee: 14 W gives 32 and 13 W gives 24. A one-watt trial to 13 W is the only way to learn that 14 W
            // is the floor here; it costs one settle and one reading at 24 fps before the give-back, once per wait. Nothing
            // goes lower than that one watt.
            Assert.True(run.LowestBetween(61, 180) >= 24, $"lowest at 30 {run.LowestBetween(61, 180)}");
            // 30 → 40: 14 W gives 32, eight short, far under: a raise at once on the slope known near 14 W, and a second
            // one settle later. The port gives 2–3 s.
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
            // 23.5–40.5 s of 300 for seeds 1–3.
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
            // the limit, and a second verdict like it (a retry or another raise) makes it a plateau; trials then go down to the fewest
            // watts that still give what the game does, within its band.
            // The oracle is 21 W; the port ends at 22–24 W for seeds 1–3 (round 5: 22–23; a plateau's retry over it
            // moves seed 1's last trials), and the plateau's best mean (43–44) is what Reachable shows once the mark
            // has gone.
            Assert.InRange(run.End, 19, 24);
            Assert.NotNull(run.FinalReachable);
            Assert.InRange(run.FinalReachable!.Value, 39, 44);
            // Writes after the first minute: retries (from 5 s, doubling), the dips the noise makes under what the game
            // gives, and given-back trials, each on its own doubling wait. The port gives 12–51 for seeds 1–3 (round 3:
            // 51–63; over 200 seeds the median is 43 against 49, p90 55 against 64). With the frame limit known,
            // trials run on every full window.
            Assert.True(run.WritesBetween(60, 300) <= 66, $"{run.WritesBetween(60, 300)} writes after the first minute");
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
                // them gain nothing and are undone. Above 27 W during raises and retries being judged, and when a dip
                // ends just as a retry is judged (it then stands until trials bring the limit down). The port gives at
                // most 67 s at 120, 16 s at 60 and 0 s at 30 from these ten starts (round 4: 60, 3 and 0; round 3: 67,
                // 16 and 0); over all 99 starts the median is 0 s at both. This is a known cost of marks that hold only
                // in their conditions.
                Assert.True(run.SecondsAbove(27) <= 70, $"start {start}: {run.SecondsAbove(27)} s above 27 W");
                // Ends at the oracle (25 W, or 14 W for a 30 target where 14 W gives 32), a watt under it, or (one start
                // each at 60 and 120 in the port) two watts over it, with a retry's raise standing at the end.
                Assert.True(run.End <= (target == 30 ? 14 : 27), $"start {start}: ends at {run.End} W");
                if (target == 120)
                {
                    Assert.NotNull(run.FinalReachable);
                    Assert.InRange(run.FinalReachable!.Value, 57, 60);
                }
                else if (target == 30) Assert.Null(run.FinalReachable);
                // At 60 a run may end inside one of the scene's dips, with the mark it made awake: what the game gives
                // there (55–56 in the port) is shown until the dip ends.
                else if (run.FinalReachable is int r) Assert.InRange(r, 51, 58);
                // Writes over five minutes: trials and their give-backs on doubling waits, raises in the scene's dips
                // that are undone, and retries on their clock. The port gives at most 55 (40 at 60; round 3: 53).
                Assert.True(run.Changes.Count <= 55, $"start {start}: {run.Changes.Count} writes");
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
            // settles; the port gives 6.5–10 s for seeds 1–3 (a raise is judged against the long mean at the old limit,
            // and the long mean there still holds the light scene).
            var (up, _) = run.Entry(40, 60, up: true);
            Assert.NotNull(up);
            Assert.True(up <= 12, $"back in the band after {up} s");
            int over = 0;
            for (int k = 0; k < 60; k++) over = Math.Max(over, run.LimitAt(60 + k * 0.5));
            over -= p.Oracle(61, 40);
            // A step is capped by what the slope is worth and by MaxStep; the port overshoots by 1–3 W.
            Assert.True(over <= 4, $"{over} W over the oracle");
            // Heavy → light at 120 s: the GPU reading drops (capped) and the surplus step follows. The port gives
            // 8.5–11 s to come within a watt of the oracle.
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

        // ---- 9. the game on the Legion Go 2 (plant C, uncapped: the main case) ----

        /// <summary>
        /// The game plant as on the device run: writes confirmed 1 s after the call, then 1.25 s to settle. Capped, the
        /// cap is the game's own (unknown to the rule) unless frameLimit says it is the player's.
        /// </summary>
        private static DynamicReplayRun Game(int seed, Func<double, int> targetAt, int start = 17, double seconds = 300, bool capped = false,
            Func<double, double>? scene = null, Func<double, int>? frameLimit = null, DynamicReplayPlant? plant = null,
            DynamicPowerBefore? before = null)
            => DynamicReplay.Run(plant ?? GamePlant((ulong)seed, seconds, capped, scene), targetAt, start, seconds, AllySettle, (ulong)seed,
                delay: 1.0, frameLimit: frameLimit, capKnown: false, before: before);

        private static (int Lo, int Hi) LimitRange(DynamicReplayRun run, double a)
        {
            int lo = int.MaxValue, hi = int.MinValue;
            for (int k = 0; k < (int)Math.Round((run.Seconds - a) / 0.5); k++)
            {
                int l = run.LimitAt(a + k * 0.5);
                lo = Math.Min(lo, l);
                hi = Math.Max(hi, l);
            }
            return (lo, hi);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void GameAt30ComesToRest(int seed)
        {
            // The game wanders ±15–20 % over seconds whatever the watts. The rule before this one hunted at 9.5 changes a
            // minute (median of 200 seeds; 11–13 on the device), limit 13–20 W. Decided on means, it moves about four
            // five times a minute within 3–5 W. The port gives 5.25–6.75 changes a minute after the first minute, a
            // range of 3–5 W, 46.9–49.2 % of the time within ±10 % (an oracle that knows the load and moves once a
            // settle: 52 % median, the best fixed limit: 49 %), and 1.07–1.65 W under the oracle's mean.
            DynamicReplayRun run = Game(seed, _ => 30);
            var (inside, above, below) = run.Shares(30, 60);
            Assert.True(inside >= 38, $"{inside:F1} % within ±10 %");
            Assert.True(above <= 42, $"{above:F1} % above");
            Assert.True(below <= 34, $"{below:F1} % below");
            double perMinute = run.WritesBetween(60, double.MaxValue) * 60.0 / (run.Seconds - 60);
            Assert.True(perMinute <= 7, $"{perMinute:F2} changes a minute");
            var (lo, hi) = LimitRange(run, 60);
            Assert.True(hi - lo <= 6, $"limit {lo}–{hi} W");
            Assert.True(run.Watts - run.OracleWatts <= 0.5, $"{run.Watts:F2} W against {run.OracleWatts:F2}");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void GameAt40(int seed)
        {
            // 40 is at or past the top of the curve for much of the time (37 at 25 W, 0.15 fps a watt beyond), so the
            // limit spreads wider and the time under the band is the game's. Out of reach, two raises that gain nothing
            // make a plateau and the rule works to what the game gives there until a ten-second mean meets the band,
            // so it sits lower than the rule before round 4 (seeds 1–3: limit 15–28 W against 18–35 W, 2.8–3.2 W
            // under the oracle's mean): 31.7–56.2 % within ±10 % in the port (round 5: 31.5–54.4 %; round 4:
            // 26.5–48.5 %; before it: 39.6–57.7 %; oracles: 52 %), 7–7.25 changes a minute (round 5: 6.25–7.5; round 4:
            // 1.5–6.25; before it: 7.25–8).
            DynamicReplayRun run = Game(seed, _ => 40);
            var (inside, _, _) = run.Shares(40, 60);
            Assert.True(inside >= 24, $"{inside:F1} % within ±10 %");
            double perMinute = run.WritesBetween(60, double.MaxValue) * 60.0 / (run.Seconds - 60);
            Assert.True(perMinute <= 9, $"{perMinute:F2} changes a minute");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void GameCappedSideCase(int seed)
        {
            // A frame limit at 30 the rule is not told of: no surplus shows, the GPU and one-watt trials find room (on
            // the ten-second mean, which the limit holds at the target). The port gives 70–80 % within ±10 % (82–90 %
            // with half-surplus steps: a whole-surplus step from the GPU's word lands under the knee more often),
            // 4–9.25 changes a minute and never over.
            DynamicReplayRun run = Game(seed, _ => 30, capped: true);
            var (inside, above, _) = run.Shares(30, 60);
            Assert.True(inside >= 65, $"{inside:F1} % within ±10 %");
            Assert.Equal(0.0, above);
            double perMinute = run.WritesBetween(60, double.MaxValue) * 60.0 / (run.Seconds - 60);
            Assert.True(perMinute <= 11, $"{perMinute:F2} changes a minute");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void GameSurplusAt22WattsComesOff(int seed)
        {
            // The device's stretch: 22 W while the game gave 37–39 against 30. The whole surplus over the prior slope,
            // on means, and kept lowerings chain; within 10 % of the target single watts. The port reaches 15 W or under
            // after 14–25 s (seeds 1–3; round 7: 2–15.5 s, on half the surplus over learned slopes). Moved from 18 s in
            // round 8: seed 3's first step lands at 17 W, where the game gives about 33 (within 10 % of 30), and the
            // last two watts go one a decision; seeds 1 and 2 reach 12 W on the way (14 and 17.5 s). The rule before
            // went one watt each 2.5 s.
            DynamicReplayRun run = Game(seed, _ => 30, start: 22, seconds: 60);
            double at = double.PositiveInfinity;
            foreach (var (t, l) in run.Changes)
            {
                if (l <= 15)
                {
                    at = t;
                    break;
                }
            }
            Assert.True(at <= 26, $"15 W after {at} s");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void GameTargetDown40To30(int seed)
        {
            // The rate last held at 40 is carried as a surplus over 30 and lowered for at once (unless a move was being
            // judged at the change), then on means, the whole surplus while more than 15 % over. A slope learned from
            // two means in the swinging scene (6.7 fps a watt near 30 W for seed 2) counts for no more than 1.5 × the
            // prior. The port is at 14 W at 90 s for seeds 1–3 (at 80 s: 14, 14 and 15 W).
            DynamicReplayRun run = Game(seed, t => t < 60 ? 40 : 30, start: 22, seconds: 120);
            Assert.True(run.LimitAt(90) <= 16, $"{run.LimitAt(90)} W at 90 s");
        }

        [Fact]
        public void GameTargetDown40To30WithinFortyFiveSeconds()
        {
            // Seeds 1–10: the first limit of 16 W or under comes 5.5–40 s after the change in the port (median 19.5 s;
            // 60 seeds over 150 s: 10 s median, 23.5 s at the 90th percentile; round 4: 7.5 and 22.5, its plateaus
            // at 40 often held the limit lower before the change; the rule before round 3: 28.5 and 57).
            for (int seed = 1; seed <= 10; seed++)
            {
                DynamicReplayRun run = Game(seed, t => t < 60 ? 40 : 30, start: 22, seconds: 120);
                double at = double.PositiveInfinity;
                foreach (var (t, l) in run.Changes)
                {
                    if (t >= 60 && l <= 16)
                    {
                        at = t - 60;
                        break;
                    }
                }
                Assert.True(at <= 45, $"seed {seed}: 16 W or under {at} s after the change");
            }
        }

        // ---- 9b. the flat game: raises judged on means do not ratchet the limit up ----

        /// <summary>The highest limit after the first minute.</summary>
        private static int HighestAfter(DynamicReplayRun run, double a) => LimitRange(run, a).Hi;

        [Theory]
        [InlineData(1, 40, 18, 14)]
        [InlineData(2, 40, 23, 15)]
        [InlineData(3, 40, 20, 15)]
        [InlineData(1, 36, 17, 15)]
        [InlineData(2, 36, 16, 15)]
        [InlineData(3, 36, 18, 15)]
        public void FlatGameDoesNotClimb(int seed, int target, int highest, int end)
        {
            // Within 1 fps of 40 from 15 W up, with the game plant's swing, for ten minutes. A raise judged against the
            // reading that set it off sees the swing's return as a gain and stands, and each one lengthens the wait for
            // the limit under it: the rule before round 4 climbed to 21–26 W at 40 (24 W median over 200 seeds, 34
            // at the 90th percentile; end 17 W, 25 at p90). Judged against the long mean at the old limit and kept
            // only for a gain of twice the scene's spread, the port's highest limit after the first minute and its end
            // limit are these, against the 15 W that give the flat rate. Round 8 moved them seed by seed (round 7: 19/16,
            // 19/15, 20/15, 17/15, 16/14, 17/13) but not over 100 seeds at 40: highest 20 W median, 25 at the 90th
            // percentile, 29 at most (round 7 the same), end 15 W median, 17 at p90 (round 7: 18), 19 at most.
            DynamicReplayRun run = Game(seed, _ => target, start: 20, seconds: 600, plant: FlatPlant((ulong)seed, 600));
            Assert.True(HighestAfter(run, 60) <= highest, $"highest {HighestAfter(run, 60)} W");
            Assert.True(run.End <= end, $"ends at {run.End} W");
            Assert.True(HighestAfter(run, 60) <= 15 + 8);
            Assert.True(run.End <= 15 + 1);
        }

        [Theory]
        [InlineData(40)]
        [InlineData(36)]
        public void FlatGameReachablePlateauEndsAtTheTarget(int target)
        {
            // 40 is the flat rate from 15 W up and 36 is under it: both within reach, but the game's swing makes single
            // raises look like no gain. A plateau must not hold the rule under the band: any ten-second mean of the
            // rule's own window at the plateau's limit or above that meets the target's band ends it on that reading.
            // The check takes the band at its base share (3 %), the narrowest it can be, so a mean over that line is in
            // the band whatever the spread. Seeds 1–20, ten minutes, from 20 W. The port: no plateau outlives such a
            // window (21 checked at 40, none at 36, where plateaus hardly form); more than 10 % under the target
            // 42.4 % of the time at most and 29.3 % median at 40 (round 5: 38.9 % and 29.3 %, seed 6 moved from 38.9 to
            // 42.4; over 200 seeds the 90th percentile went from 38.9 to 38.1 and the worst from 69.7 to 48.8; round
            // 4: 65.6 % and 37.6 %), 38.6 % and 20.9 % at 36 (round 4: 87.2 % and 27.9 %); under the knee (15 W) after
            // the first minute 168 s at most and 87.5 s median at 40 (round 5: 168 s and 77 s; round 4: 540 s and 165
            // s), 416.5 s and 229 s at 36 (round 4: 540 s and 349 s). Round 8: no plateau outlives such a window (28
            // checked at 40, 2 at 36); 40.4 % and 30.5 % at 40, 32.2 % and 20.8 % at 36; under the knee 191 s and 108 s
            // at 40, 308 s and 197.5 s at 36. The bounds under the knee at 40 moved from 180 s and 90 s with these
            // twenty seeds, not with the rule's spread: over 100 seeds at 40 the median is 73 s (round 7: 70 s), the
            // 90th percentile 145 s (150 s), the most 206 s (293 s).
            double reach = target * (1 - DynamicPower.BaseBandShare);
            var belows = new List<double>();
            var underKnee = new List<double>();
            int checks = 0;
            for (int seed = 1; seed <= 20; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => target, start: 20, seconds: 600, plant: FlatPlant((ulong)seed, 600));
                var readings = run.Readings;
                int first = 0;
                for (int i = 1; i < readings.Count; i++)
                {
                    // A call that moved the limit starts the rule's window over.
                    if (run.Calls[i - 1].Next != readings[i - 1].Limit) first = i;
                    if (run.Calls[i - 1].Plateau is not int plateau || readings[i].Limit < plateau) continue;
                    double now = readings[i].T;
                    if (now - readings[first].T + 1.0 < DynamicPower.LongSeconds - 1e-9) continue;
                    double total = 0;
                    int n = 0;
                    for (int j = first; j <= i; j++)
                    {
                        if (readings[j].T < now - DynamicPower.LongSeconds + 1.0 - 1e-9) continue;
                        total += readings[j].Fps;
                        n++;
                    }
                    if (total / n < reach) continue;
                    checks++;
                    Assert.True(run.Calls[i].Plateau == null, $"seed {seed}: a plateau at {plateau} W outlived a ten-second mean of {total / n:F1} at {readings[i].Limit} W ({now} s)");
                }
                belows.Add(run.Shares(target, 60).Below);
                double knee = 0;
                for (int k = 120; k < 1200; k++)
                    if (run.LimitAt(k * 0.5) < 15) knee += 0.5;
                underKnee.Add(knee);
            }
            if (target == 40) Assert.True(checks > 0, "no window met the band under a plateau: the check did not run");
            belows.Sort();
            underKnee.Sort();
            Assert.True(belows[^1] <= 43, $"{belows[^1]:F1} % of the time more than 10 % under at most");
            Assert.True(belows[10] <= (target == 40 ? 31 : 22), $"{belows[10]:F1} % of the time more than 10 % under (median)");
            Assert.True(underKnee[^1] <= (target == 40 ? 200 : 430), $"{underKnee[^1]} s under the knee at most");
            Assert.True(underKnee[10] <= (target == 40 ? 115 : 240), $"{underKnee[10]} s under the knee (median)");
        }

        [Theory]
        [InlineData(40)]
        [InlineData(36)]
        public void FlatGamePlateauUnderTheBandIsRetried(int target)
        {
            // Within reach, a plateau formed under the knee (or brought back by one noisy verdict) holds the ten-second
            // mean under the band, and no reach can end it there. It is retried: PlateauRetrySeconds after it forms or
            // comes back, then on a wait doubling to PlateauRetryMaxSeconds. A stretch is the run of readings after
            // which a plateau is on and the rule's own window, once it covers ten seconds, has its mean under the
            // target's band at its base share. The bound: a retry comes at most PlateauRetryMaxSeconds into a stretch,
            // once the window is full again (LongSeconds), and its verdict takes the write's settle and JudgeSeconds
            // (under ten seconds); a retry that meets the band ends the stretch. Seeds 84–103, the twenty consecutive
            // seeds holding round 5's longest stretches over seeds 1–200 (243 s at 40, seed 103; 373.5 s at 36, seed
            // 91). The port: 70.5 s at most at 40, 43.5 s at 36 (over seeds 1–200: 96 s and 43.5 s).
            double bound = DynamicPower.PlateauRetryMaxSeconds + DynamicPower.LongSeconds + 10;
            double reach = target * (1 - DynamicPower.BaseBandShare);
            double longest = 0;
            for (int seed = 84; seed <= 103; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => target, start: 20, seconds: 600, plant: FlatPlant((ulong)seed, 600));
                var readings = run.Readings;
                int first = 0;
                double since = double.NaN;
                for (int i = 0; i < readings.Count; i++)
                {
                    // A call that moved the limit starts the rule's window over.
                    if (i > 0 && run.Calls[i - 1].Next != readings[i - 1].Limit) first = i;
                    double now = readings[i].T;
                    bool under = false;
                    if (run.Calls[i].Plateau != null)
                    {
                        if (now - readings[first].T + 1.0 < DynamicPower.LongSeconds - 1e-9) under = !double.IsNaN(since);
                        else
                        {
                            double total = 0;
                            int n = 0;
                            for (int j = first; j <= i; j++)
                            {
                                if (readings[j].T < now - DynamicPower.LongSeconds + 1.0 - 1e-9) continue;
                                total += readings[j].Fps;
                                n++;
                            }
                            under = total / n < reach;
                        }
                    }
                    if (!under)
                    {
                        since = double.NaN;
                        continue;
                    }
                    if (double.IsNaN(since)) since = now;
                    longest = Math.Max(longest, now - since);
                    Assert.True(now - since <= bound, $"seed {seed}: a plateau held the ten-second mean under the band for {now - since} s ({now} s)");
                }
            }
            Assert.True(longest > 0, "no plateau held the mean under the band: the check did not run");
        }

        /// <summary>The median limit from a time to the end, on the half-second grid.</summary>
        private static double MedianLimitAfter(DynamicReplayRun run, double a)
        {
            int n = (int)Math.Round((run.Seconds - a) / 0.5);
            var limits = new List<int>(n);
            for (int k = 0; k < n; k++) limits.Add(run.LimitAt(a + k * 0.5));
            limits.Sort();
            return n % 2 == 1 ? limits[n / 2] : (limits[n / 2 - 1] + limits[n / 2]) / 2.0;
        }

        [Fact]
        public void CpuBoundGameDoesNotClimbForNothing()
        {
            // The Go 2 in Schedule I: about 32 fps from 9.5 W up whatever the watts, 45 out of reach, the GPU idle (27 ±
            // 8 %, 40–55 % about one reading in eighteen), the readings straying about a sixth one by one. Main's rule
            // climbed on swings there: raises on a lucky reading stood, two failed verdicts that agreed came seldom, and
            // the plateau went on frame rate alone; on the device the limit spent minutes at 25–31 W for nothing. With
            // the GPU idle one failed verdict forms the plateau, frame rate alone does not end it, raises step two
            // watts, and trials under it are kept unless they lose what a gain would need. Seeds 1–20, from 60 s on.
            // The port: median limits 8–17 W (median 11), at most 26 % of a run at 20 W or more (10 runs never),
            // 2.2–8.0 changes a minute (median 6.5). Main's rule: 8–34 W (median 13; seven runs at 23 W or more), up to
            // 100 % at 20 W or more, 5.2–9.6 changes a minute (median 7.7). With the plateau ended by any reading at
            // 40 % or more (round 7): 8–23 W (median 16.5), up to 87 % at 20 W or more. Round 8 (an idle raise that
            // fails forms the plateau whatever it lost, a raise under an idle plateau stops at its limit, its trials
            // are held to the mean they left): median limits 7–13 W (median 10), at most 22 % at 20 W or more (13 runs
            // never), 0.9–8.6 changes a minute (median 5.9), 2.55 fps given up (median; 7b: 2.2).
            var medians = new List<double>();
            var changes = new List<double>();
            for (int seed = 1; seed <= 20; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => 45, start: 17, seconds: 600, plant: CpuPlant((ulong)seed, 600));
                double median = MedianLimitAfter(run, 60);
                medians.Add(median);
                changes.Add(run.ChangesPerMinute(60, 600));
                Assert.True(median <= 18, $"seed {seed}: median limit {median} W");
                double high = 0;
                for (int k = 0; k < 1080; k++)
                    if (run.LimitAt(60 + k * 0.5) >= 20) high += 0.5;
                Assert.True(high <= 0.3 * 540, $"seed {seed}: {high} s at 20 W or more");
            }
            medians.Sort();
            changes.Sort();
            Assert.True((medians[9] + medians[10]) / 2 <= 12, $"median limit {(medians[9] + medians[10]) / 2} W (median of the runs)");
            Assert.True((changes[9] + changes[10]) / 2 <= 7, $"{(changes[9] + changes[10]) / 2:F2} changes a minute (median of the runs)");
            Assert.True(changes[^1] <= 9, $"{changes[^1]:F2} changes a minute at most");
        }

        [Fact]
        public void CpuBoundGameStillClimbsFromLowWatts()
        {
            // Under the knee the GPU idles too (29.5 % median on the device's raises from under 9 W, which gained 28 %):
            // the GPU alone does not say watts buy nothing. From 6 W (20 fps here) raises gain and stand; a plateau that
            // one noisy verdict forms under the knee is ended by its retry's gain. Seeds 1–20, 45 out of reach. The port:
            // 9 W or more within 4.5 s (14 s for one run); mean limits after 60 s 8.2–19.0 W (round 7: 8.8–16.7 W).
            // Main's rule: the same first climb, 10.3–31.7 W after it. The bound on the mean moved from 8.5 W in round
            // 8: seed 15 holds 8.2 W, its trials under an idle plateau judged against the trough they left (without that
            // rule, 8.5 W or more in all twenty runs, at 0.5 W more on the Schedule I replay's mean).
            for (int seed = 1; seed <= 20; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => 45, start: 6, seconds: 300, plant: CpuPlant((ulong)seed, 300));
                double reached = double.NaN;
                foreach (var (at, limit) in run.Changes)
                {
                    if (limit < 9) continue;
                    reached = at;
                    break;
                }
                Assert.True(reached <= 20, $"seed {seed}: 9 W first at {reached} s");
                double mean = MeanLimitAfter(run, 60);
                Assert.True(mean >= 8.0, $"seed {seed}: mean limit {mean:F1} W after 60 s");
            }
        }

        /// <summary>
        /// Calls from a to b that took the limit straight up to the plateau's limit, more than a retry's step, as the
        /// plateau ended: the watts an idle plateau's trials took given back.
        /// </summary>
        private static int GivenBack(DynamicReplayRun run, double a, double b)
        {
            int n = 0;
            for (int i = 1; i < run.Calls.Count; i++)
            {
                double t = run.Readings[i].T;
                if (t < a || t >= b) continue;
                int? before = run.Calls[i - 1].Plateau;
                int limit = run.Readings[i].Limit;
                if (before is int p && limit < p && run.Calls[i].Next == p && run.Calls[i].Plateau == null && p - limit > DynamicPower.ProbeStep) n++;
            }
            return n;
        }

        [Fact]
        public void CpuBoundGameIdlePlateauHoldsThroughGpuSpikes()
        {
            // The CPU-bound Go 2 game with the GPU at 45 % or 55 % for a second every 15 s (more often than the
            // device's spikes, which come about once a minute): a lone reading of 40–55 % is not the GPU busy, and no
            // idle plateau ends on it with its watts given back. Seeds 1–20. The port: none. Ended by any reading at
            // 40 % or more (round 7): 8 in these runs, and the plateau on for about a third as many calls.
            int given = 0;
            int on = 0;
            static double? Spike(double t) => t % 15.0 < 1.0 ? (int)(t / 15) % 2 == 0 ? 45.0 : 55.0 : null;
            for (int seed = 1; seed <= 20; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => 45, start: 17, seconds: 600,
                    plant: CpuPlant((ulong)seed, 600, spikes: false, gpuAt: Spike));
                given += GivenBack(run, 0, 600);
                foreach (var call in run.Calls)
                    if (call.Plateau != null) on++;
            }
            Assert.Equal(0, given);
            Assert.True(on >= 10000, $"a plateau on for {on} calls");
        }

        [Theory]
        [InlineData(65.0)]
        [InlineData(45.0)]
        public void CpuBoundGameGpuBusyAgainEndsTheIdlePlateau(double busy)
        {
            // The CPU-bound Go 2 game (no spikes) with the GPU at busy from 200 s: a scene the GPU now holds back. At
            // 60 % or more one reading ends the idle plateau, and at 40 % or more BusySeconds of them; the limit goes
            // back to the plateau's limit at once. Seeds 1–20, 19 with a plateau at 200 s. The port: at 65 % gone by
            // 200.5–210.5 s (the later ones end at the verdict of a move under way), the limit at the plateau's by
            // 204.5 s in 18 runs (one run's plateau went to a retry that gained first, and it stayed under); at 45 %
            // on until 220.5–228.5 s save one that a retry's gain ended at 204.5 s, the limit at the plateau's by
            // 227.5 s in 17 runs.
            double end = busy >= DynamicPower.BusyGpuPercent ? 211 : 230;
            int withPlateau = 0, restored = 0, early = 0;
            for (int seed = 1; seed <= 20; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => 45, start: 17, seconds: 300,
                    plant: CpuPlant((ulong)seed, 300, spikes: false, gpuAt: t => t >= 200 ? busy : (double?)null));
                int last = run.Readings.FindLastIndex(r => r.T < 200);
                if (run.Calls[last].Plateau is not int p) continue;
                withPlateau++;
                double? gone = null, back = null;
                for (int i = last + 1; i < run.Calls.Count; i++)
                {
                    double t = run.Readings[i].T;
                    if (gone == null && run.Calls[i].Plateau == null) gone = t;
                    if (back == null && run.Calls[i].Next >= p) back = t;
                }
                Assert.True(gone != null && gone < end, $"seed {seed}: the plateau went at {gone} s");
                if (back != null && back < end) restored++;
                if (busy < DynamicPower.BusyGpuPercent)
                {
                    if (gone < 200 + DynamicPower.BusySeconds - 0.5) early++;
                    Assert.Equal(0, GivenBack(run, 200, 200 + DynamicPower.BusySeconds - 0.5));
                }
            }
            Assert.True(withPlateau >= 15, $"{withPlateau} runs with a plateau at 200 s");
            Assert.True(restored >= withPlateau - 3, $"the plateau's limit restored in {restored} of {withPlateau} runs");
            Assert.True(early <= 2, $"{early} plateaus ended before BusySeconds at {busy} %");
        }

        /// <summary>The mean limit from a time to the end, on the half-second grid.</summary>
        private static double MeanLimitAfter(DynamicReplayRun run, double a)
        {
            int n = (int)Math.Round((run.Seconds - a) / 0.5);
            double total = 0;
            for (int k = 0; k < n; k++) total += run.LimitAt(a + k * 0.5);
            return total / n;
        }

        [Fact]
        public void FlatGameOutOfReachSettlesNearTheKnee()
        {
            // 44 is out of reach (41 at 35 W); 15 W gives the flat rate. Two raises or retries that gain nothing
            // against the ten-second mean, agreeing on it, make a plateau, and so does reaching the ceiling still short:
            // the rule then works to its best mean, the next trial goes straight to its limit, and a new raise needs the
            // ten-second mean clearly under that best mean. The game swings by about a tenth over ten seconds, so a
            // ten-second mean often meets the band at the plateau's limit, and that ends the plateau; so, now and then,
            // does a plateau's retry whose mean meets the band on a swing. Seeds 1–20, ten minutes. The port gives,
            // from 20 W: median end 22 W, the median of the mean limits after the first minute 21.2 W (round 5: 20 W and
            // 21.1 W; round 4: 15 W and 19.5 W; the rule before round 4: 22 W and 22.3 W); from 30 W: median end 22 W,
            // mean limit 24.9 W (round 5: 22 W and 23.0 W; round 4: 16 W and 22.1 W; before: 26 W and 24.8 W), and the
            // ceiling held after the first minute for 11.5 s median, 59 s at most (round 4: 0 s median, 104 s at most,
            // 8 of the 20 seeds there at some time; before: 30 s and 186.5 s). Over 200 seeds the retries cost 0.5 W
            // from 20 W and 0.65 W from 30 W on the mean limit (paired, seed by seed). Round 8: from 20 W median end 20 W,
            // mean limit 21.2 W; from 30 W 22 W and 26.3 W, the ceiling 9 s median and 92 s at most. The bounds from 30 W
            // moved (25.5 W and 60 s): out of reach, lowerings sized on the offset prior are smaller up there than on 0.7
            // × fps ÷ watts. Over 100 seeds from 30 W the mean limit is 26.5 W median (round 7: 24.9 W), 31.9 W at the
            // 90th percentile (32.1 W); the ceiling 107.5 s at p90 (127 s), 201.5 s at most (476 s). From 20 W: 21.7 W
            // median (21.2 W). This is the cost of the round: about half a watt to a watt and a half on a game that cannot
            // reach its target at all.
            foreach (int start in new[] { 20, 30 })
            {
                var ends = new List<int>();
                var means = new List<double>();
                var ceilingSeconds = new List<double>();
                for (int seed = 1; seed <= 20; seed++)
                {
                    DynamicReplayRun run = Game(seed, _ => 44, start: start, seconds: 600, plant: FlatPlant((ulong)seed, 600));
                    ends.Add(run.End);
                    means.Add(MeanLimitAfter(run, 60));
                    double atCeiling = 0;
                    for (int k = 0; k < 1080; k++)
                        if (run.LimitAt(60 + k * 0.5) >= 35) atCeiling += 0.5;
                    ceilingSeconds.Add(atCeiling);
                }
                ends.Sort();
                means.Sort();
                ceilingSeconds.Sort();
                Assert.True(ends[10] <= (start == 20 ? 22 : 23), $"from {start} W: median end {ends[10]} W");
                Assert.True(means[10] <= (start == 20 ? 22 : 27), $"from {start} W: median mean limit {means[10]:F1} W");
                if (start == 30)
                {
                    Assert.True(ceilingSeconds[10] <= 15, $"from 30 W: {ceilingSeconds[10]} s at the ceiling (median)");
                    Assert.True(ceilingSeconds[^1] <= 95, $"from 30 W: {ceilingSeconds[^1]} s at the ceiling at most");
                }
            }
        }

        [Fact]
        public void FlatGameOutOfReachThenLighter()
        {
            // Out of reach for five minutes (flat 40 against 44), then a lighter scene: 55 fps from 15 W up, so 44 holds
            // at 14 W (13 W gives 43, in the band). The plateau does not hold the limit up: over the band, surplus
            // lowerings and trials work to the target. The port, seeds 1–10: at 15 W or under for good (30 s on end)
            // 0–79 s after the change, 33 s for the sixth (round 5: 1.5–79 s; round 4: 0–41 s; the rule before it:
            // 0–79 s), ending at 13–15 W. The two slow seeds were at 29 and 35 W at the change.
            var times = new List<double>();
            for (int seed = 1; seed <= 10; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => 44, start: 20, seconds: 600,
                    plant: FlatPlant((ulong)seed, 600, changeAt: 300, flat2: 55, knee2: 15));
                double at = 300;
                while (at < 600 && !Settled(run, at)) at += 0.5;
                Assert.True(at - 300 <= 80, $"seed {seed}: 15 W or under for good {at - 300} s after the change");
                Assert.True(run.End <= 15, $"seed {seed}: ends at {run.End} W");
                times.Add(at - 300);
            }
            times.Sort();
            Assert.True(times[5] <= 35, $"15 W or under for good {times[5]} s after the change (the sixth of ten)");

            static bool Settled(DynamicReplayRun run, double a)
            {
                for (int k = 0; k < 30; k++)
                    if (run.LimitAt(a + k) > 15) return false;
                return true;
            }
        }

        [Fact]
        public void FlatGameOutOfReachThenHeavier()
        {
            // Out of reach on a curve flat from 15 W, then a heavier scene flat from 20 W (15 W now gives 10 fps): the
            // ten-second mean falls far under the plateau's best mean, the plateau goes, and the rule climbs past the new
            // knee. Out of reach the limit does not come back down by itself: with no plateau on, a raise made on a dip
            // stands when its mean gains on the dip, and only trials in the band (met on a swing) take watts back; a
            // plateau sits at the limit the verdicts that made it came from, often after such a climb. The port, seeds
            // 1–20, fifteen minutes: the mean limit from a minute after the change 20.6–33.6 W, 22.6 and 22.7 W for the
            // tenth and eleventh, 27.7 W for the sixteenth (round 5: 20.8–33.6 W, 22.7 and 22.8 W, 27.7 W; round 4:
            // 19.0–24.4 W, 20.1 and 20.6 W), ending at 19–35 W, 24 W for the eleventh (round 5: 19–35 W, 24 W; round 4:
            // 19–26 W, 20 W). Over 200 seeds the median mean limit is 23.4 W and the 90th percentile 29.8 W (round 5:
            // 22.6 and 28.6 W).
            var means = new List<double>();
            var ends = new List<int>();
            for (int seed = 1; seed <= 20; seed++)
            {
                DynamicReplayRun run = Game(seed, _ => 44, start: 20, seconds: 900,
                    plant: FlatPlant((ulong)seed, 900, changeAt: 300, flat2: 40, knee2: 20));
                double mean = MeanLimitAfter(run, 360);
                Assert.True(mean >= 18.5, $"seed {seed}: mean limit {mean:F1} W after the change");
                Assert.True(run.End >= 19, $"seed {seed}: ends at {run.End} W");
                means.Add(mean);
                ends.Add(run.End);
            }
            means.Sort();
            ends.Sort();
            Assert.True(means[10] <= 24, $"mean limit {means[10]:F1} W after the change (the eleventh of twenty)");
            Assert.True(means[15] <= 29, $"mean limit {means[15]:F1} W after the change (the sixteenth of twenty)");
            Assert.True(means[^1] <= 34.5, $"mean limit {means[^1]:F1} W after the change at most");
            Assert.True(ends[10] <= 26, $"ends at {ends[10]} W (the eleventh of twenty)");
        }

        [Fact]
        public void RuleBeforeHuntsMore()
        {
            // The same game plant and seeds at 30, both rules: changes a minute after the first minute and the limit's
            // range. The port gives, for seeds 1–10, 9.35 changes a minute (rule before) against 4.55 (2.05×), and a
            // range of 8.4 W against 3.7. At 40 the gap is smaller (about 1.3×), and the ratio for seeds 1–20 at 30 is
            // 1.94, so the assertion is on these ten seeds and leaves a margin under 2×.
            double before = 0, now = 0, rangeBefore = 0, rangeNow = 0;
            for (int seed = 1; seed <= 10; seed++)
            {
                DynamicReplayRun old = Game(seed, _ => 30, before: new DynamicPowerBefore());
                DynamicReplayRun run = Game(seed, _ => 30);
                before += old.WritesBetween(60, double.MaxValue) * 60.0 / (old.Seconds - 60);
                now += run.WritesBetween(60, double.MaxValue) * 60.0 / (run.Seconds - 60);
                var (lo0, hi0) = LimitRange(old, 60);
                var (lo1, hi1) = LimitRange(run, 60);
                rangeBefore += hi0 - lo0;
                rangeNow += hi1 - lo1;
            }
            Assert.True(before >= 1.8 * now, $"{before / 10:F2} against {now / 10:F2} changes a minute");
            Assert.True(rangeBefore > rangeNow, $"range {rangeBefore / 10:F1} against {rangeNow / 10:F1} W");
        }

        // ---- 9c. the Go 2's lag: Haste ----

        /// <summary>Haste on the Go 2 with its answer to a write (Go2Delay, Go2Lag, Go2Call) and the rule's default ResponseSeconds.</summary>
        private static DynamicReplayRun HasteRun(int seed, int target, double seconds = 600)
            => DynamicReplay.Run(HastePlant((ulong)seed, seconds), _ => target, 12, seconds, Go2Call, (ulong)seed, delay: Go2Delay, lag: Go2Lag);

        [Theory]
        [InlineData(40)]
        [InlineData(60)]
        public void HasteTracksTheTarget(int target)
        {
            // On the Go 2 (2026-12-16 Haste log) the rule judged moves on readings that still showed the old limit and
            // the limit cycled. Here, on the Go 2's lag, from 12 W, ten minutes, seeds 1–20, one-second readings from 30 s on: the median of
            // |fps − target| per run, its 90th percentile, the share within ±5 fps and changes a minute. The port at
            // 40: medians 3.0–8.0 (the tenth 4.0), 90th percentiles 8.1–16.4, within ±5 fps 57.7 % for the tenth
            // run, 1.7–3.7 changes a minute; main's rule (and round 7's): medians 3.3–26.1 (the tenth 8.7), 90th
            // percentiles 10.3–29.4, 22.8 %, 3.4–10.3 changes a minute. At 60: medians 3.8–5.4 (the tenth 4.2), 90th
            // percentiles 9.2–13.1, 57.4 %, 2.8–7.9 changes a minute; main's: 3.9–17.2 (5.4), 9.8–23.3, 44.8 %,
            // 3.0–7.3. An oracle that moves once a decision gets a median of about 4: a watt near 40 is about 10 fps.
            var medians = new List<double>();
            var within = new List<double>();
            for (int seed = 1; seed <= 20; seed++)
            {
                DynamicReplayRun run = HasteRun(seed, target);
                var errors = new List<double>();
                for (int k = 60; k < run.Rates.Count; k++) errors.Add(Math.Abs((run.Rates[k - 1] + run.Rates[k]) / 2.0 - target));
                errors.Sort();
                int n = errors.Count;
                double median = errors[n / 2], p90 = errors[9 * n / 10];
                double perMinute = run.WritesBetween(30, double.MaxValue) * 60.0 / (run.Seconds - 30);
                Assert.True(median <= (target == 40 ? 9 : 6.5), $"seed {seed}: median |fps − target| {median:F2}");
                Assert.True(p90 <= (target == 40 ? 17 : 14), $"seed {seed}: 90th percentile {p90:F2}");
                Assert.True(perMinute <= (target == 40 ? 5 : 9), $"seed {seed}: {perMinute:F2} changes a minute");
                medians.Add(median);
                within.Add(100.0 * errors.FindAll(e => e <= 5).Count / n);
            }
            medians.Sort();
            within.Sort();
            Assert.True(medians[9] <= (target == 40 ? 4.5 : 4.75), $"median |fps − target| {medians[9]:F2} (the tenth run)");
            Assert.True(within[9] >= 50, $"{within[9]:F1} % within ±5 fps (the tenth run)");
        }

        // ---- 10. a loading screen, a target change with no GPU, a high start ----

        /// <summary>
        /// Go 2 at 40: 0–30 s the scene (17 W holds 40), 30–60 s a loading screen at 15 fps whatever the watts with the
        /// GPU about 20 %, then the heavy scene (it needs four watts more: 21 W), directly or after 20 s of the first.
        /// </summary>
        private static DynamicReplayRun LoadingScreen(int seed, bool direct, bool gpuKnown, bool capped)
        {
            double heavyAt = direct ? 60 : 80;
            var plant = new DynamicReplayPlant
            {
                Free = (t, w) => t >= 30 && t < 60 ? 15.0 : t >= heavyAt ? Go2At(w - 4) : Go2At(w),
                Gpu = (t, w, fps, free, noise) =>
                {
                    if (!gpuKnown) return null;
                    if (t >= 30 && t < 60) return 20.0 + noise.Between(3.0);
                    return capped ? Go2Gpu(t, w, fps, free, noise) : 98.0;
                },
                Noise = 1.0,
                Cap = capped,
            };
            return DynamicReplay.Run(plant, _ => 40, 17, direct ? 180 : 200, Go2Settle, (ulong)seed);
        }

        [Theory]
        [InlineData(1, true, true, false, 12.0)]
        [InlineData(2, true, false, false, 12.0)]
        [InlineData(3, false, true, false, 12.0)]
        [InlineData(1, false, false, false, 12.0)]
        [InlineData(2, true, true, true, 12.0)]
        [InlineData(3, true, false, true, 12.0)]
        [InlineData(1, false, true, true, 12.0)]
        [InlineData(2, false, false, true, 12.0)]
        // Seeds that were left at 5 W after the loading screen before a raise deep under the target stood (26, 67) and
        // before a retry judged across the change of scene dropped its mark.
        [InlineData(26, true, true, false, 12.0)]
        [InlineData(67, true, true, true, 20.0)]
        public void LoadingScreenThenHeavyScene(int seed, bool direct, bool gpuKnown, bool capped, double most)
        {
            DynamicReplayRun run = LoadingScreen(seed, direct, gpuKnown, capped);
            // Raises in the loading screen gain nothing and are undone; its mark holds in its own conditions (15 fps, GPU
            // about 20 %) only, so the heavy scene is a new shortfall raised for at once; the loading screen's flat
            // slopes go with its mark. The port is back in the band 3.5–10.5 s after the heavy scene starts in these
            // variants, seed 67 apart: 18.5 s, its first raises in the heavy scene undone twice from 7 W (8.5 s before
            // the whole-surplus lowering step; over 200 seeds the figures did not move: 3.5–6.5 s median, 10.5–11.5 at
            // the 90th percentile). The rule before: 6.5 s median directly, 63 s after 20 s of the first scene. With the
            // GPU known the loading screen's plateau forms with the GPU idle (one verdict): the climb in it stops at
            // 19 W (22–24 before), trials take the limit down, and the GPU busy again gives those watts back at once.
            // The port then: 3.5–10.5 s in these variants, seed 67 15.5 s.
            var (back, _) = run.Entry(40, direct ? 60 : 80, up: true);
            Assert.NotNull(back);
            Assert.True(back <= most, $"back in the band after {back} s");
            int highest = 0;
            for (int k = 0; k < 60; k++) highest = Math.Max(highest, run.LimitAt(30 + k * 0.5));
            Assert.True(highest <= 25, $"{highest} W in the loading screen");
            // Never left at a low limit: the heavy scene needs 21 W.
            Assert.InRange(run.End, 19, 23);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void TargetDownWithNoGpuReading(int seed)
        {
            // Go 2 held at 40 by a frame limit, then 30, with the GPU busy (99 %) or unknown: no surplus shows and the
            // GPU says nothing; the rate held at 40 is carried as a surplus over 30 and the first lowering lands in the
            // band. The port gives 0 s.
            foreach (double? gpu in new double?[] { 99.0, null })
            {
                var plant = new DynamicReplayPlant { Free = (t, w) => Go2At(w), Gpu = (t, w, fps, free, noise) => gpu, Noise = 1.0, Cap = true };
                DynamicReplayRun run = DynamicReplay.Run(plant, t => t < 60 ? 40 : 30, 30, 120, Go2Settle, (ulong)seed);
                var (down, way) = run.Entry(30, 60);
                Assert.NotNull(down);
                Assert.True(down <= 8, $"40 → 30 took {down} s");
                Assert.True(way >= 29, $"lowest on the way {way}");
            }
        }

        [Theory]
        [InlineData(1.25)]
        [InlineData(1.9)]
        public void HighStartWithNoGpuReading(double settle)
        {
            // 31 fps from 15 W up, held at 30 by a frame limit, no GPU reading, started at 30 W: only kept one-watt trials
            // bring it down, each judged on its own mean. The port reaches 15 W at 29 s (settle 1.25 s) and 36 s (1.9 s).
            foreach (int seed in new[] { 1, 2, 3 })
            {
                var plant = new DynamicReplayPlant
                {
                    Free = (t, w) => w >= 15 ? 31.0 : 31.0 - 4.0 * (15 - w),
                    Gpu = (t, w, fps, free, noise) => null,
                    Noise = 1.0,
                    Cap = true,
                };
                DynamicReplayRun run = DynamicReplay.Run(plant, _ => 30, 30, 180, settle, (ulong)seed);
                double at = double.PositiveInfinity;
                foreach (var (t, l) in run.Changes)
                {
                    if (l <= 15)
                    {
                        at = t;
                        break;
                    }
                }
                Assert.True(at <= (settle < 1.5 ? 32 : 40), $"seed {seed}: 15 W after {at} s");
                Assert.Equal(15, run.End);
            }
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

        /// <summary>A rule for Play's games, which answer a write at once: no wait for the frame rate to show a move.</summary>
        private static DynamicPower Instant() => new() { ResponseSeconds = 0 };

        [Fact]
        public void NoFrameDataHolds()
        {
            var rule = Instant();
            foreach (double t in new[] { 1.0, 3.0, 5.0, 7.0 })
                Assert.Equal(20, rule.Next(t, 20, 60, new DynamicSample(null, 50), 5, 35));
        }

        [Fact]
        public void ClampsToFloorAndCeiling()
        {
            var rule = Instant();
            Assert.Equal(35, rule.Next(1, 40, 60, new DynamicSample(60, 99), 5, 35));
            Assert.Equal(5, rule.Next(3, 3, 60, new DynamicSample(60, 99), 5, 35));
            // A ceiling under the floor counts as the floor.
            Assert.Equal(10, rule.Next(5, 20, 60, new DynamicSample(60, 99), 10, 8));
        }

        [Fact]
        public void LoweringIsGivenBackAtTheFirstSettledReadingAndItsWaitDoublesToFiveMinutes()
        {
            // 20 W gives 60, 19 W gives 50: every trial to 19 W is given back at its first reading (10 fps is far).
            var rule = Instant();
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
            // The first trial once the window holds ten seconds of readings (the long mean says whether a frame limit may
            // be holding the rate); then each wait twice the last, from 10 s, up to 300 s, and the window full again.
            var trials = new List<double>();
            for (int i = 0; i < moves.Count; i += 2) trials.Add(moves[i].T);
            Assert.Equal(new[] { 11.0, 25, 47, 89, 171, 333, 635, 937, 1239 }, trials);
        }

        [Fact]
        public void RaiseWithNoGainIsUndoneAtOnceAndReachableIsSetThenCleared()
        {
            // 50 fps whatever the watts, against a 60 target.
            var rule = Instant();
            int limit = 20;
            var log = Play(rule, _ => 50.0, ref limit, 1, 7);
            Assert.Equal((20, 22), (log[0].Limit, log[0].Next)); // far under: a raise at once, two watts on the prior
            Assert.Null(log[0].Reachable);                         // climbing
            // The scene's spread is not known yet, so the raise's mean takes its longest time.
            Assert.Equal((22, 22), (log[1].Limit, log[1].Next));
            Assert.Equal((22, 20), (log[2].Limit, log[2].Next)); // no gain: undone
            Assert.Equal(50, log[2].Reachable);                    // known from the verdict on, also while the undo is judged
            Assert.Equal(50, log[3].Reachable);
            Assert.Equal(20, log[3].Next);
            // The game reaches the target again: once back in the band for a second the mark goes to sleep and the
            // line is cleared.
            var back = Play(rule, _ => 60.0, ref limit, 9, 13);
            Assert.Equal(51, back[0].Reachable);
            Assert.Null(back[^1].Reachable);
        }

        [Fact]
        public void CurrentTheRuleDidNotReturnDropsWhatWasWaiting()
        {
            var rule = Instant();
            int limit = 20;
            Play(rule, Edge, ref limit, 1, 11); // a trial to 19 W at 11 s
            Assert.Equal(19, limit);
            // The user sets 25 W instead. 50 fps there would have given the trial back to 20 W; with the trial
            // dropped it is a reading far under the target at 25 W, and the rule raises from 25.
            Assert.Equal(27, rule.Next(13, 25, 60, new DynamicSample(50, 99), 5, 35));
        }

        [Fact]
        public void ChangedTargetActsAtOnce()
        {
            var rule = Instant();
            int limit = 20;
            Play(rule, Edge, ref limit, 1, 9);
            Assert.Equal(20, limit);
            // 60 fps against a new target of 40 is far over: a lowering at the first call, the whole surplus over the
            // prior slope (60 ÷ (20 − 4) = 3.75 fps a watt: 20 over it is 5.3 W, rounded down). The prior before round 8
            // (0.7 × 60 ÷ 20) made it MaxStep, to 12 W.
            Assert.Equal(15, rule.Next(11, 20, 40, new DynamicSample(60, 99), 5, 35));
        }

        [Fact]
        public void ChangedTargetClearsTheWaits()
        {
            // Trials to 19 W given back at 13 s and 27 s: 19 W waits until 47 s. With the same target nothing moves by
            // 45 s; with a new target (59, still in the band at 60) the wait is gone and the trial goes once the window
            // holds ten seconds again, at 39 s.
            foreach (int target in new[] { 60, 59 })
            {
                var rule = Instant();
                int limit = 20;
                Play(rule, Edge, ref limit, 1, 27);
                var after = Play(rule, Edge, ref limit, 29, 45, target);
                var moves = after.FindAll(e => e.Next != e.Limit);
                if (target == 60) Assert.Empty(moves);
                else Assert.Equal((39.0, 20, 19), (moves[0].T, moves[0].Limit, moves[0].Next));
            }
        }

        [Fact]
        public void StartOverForgetsEverything()
        {
            var used = Instant();
            int limit = 20;
            Play(used, _ => 50.0, ref limit, 1, 13);
            used.Widen();
            used.StartOver();
            int a = 20, b = 20;
            var fromUsed = Play(used, Edge, ref a, 1, 61);
            var fromNew = Play(Instant(), Edge, ref b, 1, 61);
            Assert.Equal(fromNew, fromUsed);
        }

        [Fact]
        public void ResetKeepsWiden()
        {
            // Reset forgets what was learned but not the calming the hunting guard asked for.
            var used = Instant();
            int limit = 20;
            Play(used, _ => 50.0, ref limit, 1, 13);
            used.Widen();
            used.Reset();
            var widened = Instant();
            widened.Widen();
            int a = 20, b = 20, c = 20;
            var fromUsed = Play(used, Edge, ref a, 1, 61);
            Assert.Equal(Play(widened, Edge, ref b, 1, 61), fromUsed);
            Assert.NotEqual(Play(Instant(), Edge, ref c, 1, 61), fromUsed);
        }

        [Fact]
        public void WidenDoublesTheBand()
        {
            // 58 against 60: under the 1.8 fps band, so a raise once the mean shows it; Widen() makes the band 3.6.
            var plain = Instant();
            int a = 20;
            Assert.Contains(Play(plain, _ => 58.0, ref a, 1, 7), e => e.Next > e.Limit);
            var wide = Instant();
            wide.Widen();
            int b = 20;
            Assert.DoesNotContain(Play(wide, _ => 58.0, ref b, 1, 7), e => e.Next != e.Limit);
        }

        [Fact]
        public void WidenDoublesTheQuietBeforeATrial()
        {
            var plain = Instant();
            int a = 20;
            // Plain, the ten-second window decides (11 s); widened, the 10 s quiet time does (13 s).
            Assert.Equal(11.0, Play(plain, _ => 60.0, ref a, 1, 15).Find(e => e.Next != e.Limit).T);
            var wide = Instant();
            wide.Widen();
            int b = 20;
            Assert.Equal(13.0, Play(wide, _ => 60.0, ref b, 1, 15).Find(e => e.Next != e.Limit).T);
        }

        [Fact]
        public void MarkIsDroppedWhenTheGpuLoadChanges()
        {
            // 50 fps whatever the watts at a busy GPU: the raise is undone and 20 W marked (GPU 99). Then the GPU reads
            // 60: far out of the mark's conditions (more than twice 15 points), so the mark goes at once and the
            // shortfall is raised for as a new one, with no wait for the retry clock.
            var rule = Instant();
            int limit = 20;
            Play(rule, _ => 50.0, ref limit, 1, 7);
            Assert.Equal(50, rule.Reachable);
            var log = Play(rule, _ => 50.0, ref limit, 9, 9, gpu: 60);
            Assert.Equal((20, 22), (log[0].Limit, log[0].Next));
            Assert.Null(log[0].Reachable);
        }

        [Fact]
        public void MarkIsDroppedWhenTheFrameRateChanges()
        {
            // The mark was made at 50 fps. 40 is out of its conditions (more than 10 % under) but not far (20 %): it
            // holds for one reading, and after a second out of them the mark goes and the rule raises.
            var rule = Instant();
            int limit = 20;
            Play(rule, _ => 50.0, ref limit, 1, 7);
            var log = Play(rule, _ => 40.0, ref limit, 9, 11);
            Assert.Equal((20, 20), (log[0].Limit, log[0].Next));
            Assert.Equal((20, 22), (log[1].Limit, log[1].Next));
        }

        [Fact]
        public void RetryClockDoublesFromFiveSecondsAndStartsOverForANewShortfall()
        {
            // 50 fps whatever the watts: the mark at 5 s, retries 5, 10 and 20 s after each verdict (11, 25, 47 s; trials
            // down to the fewest watts that give 50 run in between).
            var rule = Instant();
            int limit = 20;
            var log = Play(rule, _ => 50.0, ref limit, 1, 80);
            var retries = log.FindAll(e => e.Next == e.Limit + DynamicPower.ProbeStep).ConvertAll(e => e.T);
            Assert.Equal(new[] { 1.0, 11, 25, 47 }, retries.GetRange(0, 4)); // 1 s is the first raise
            // 35 fps: a new shortfall in other conditions, raised for (the mark goes after a second out of them); its
            // mark retries 5 s and then 10 s on.
            var again = Play(rule, _ => 35.0, ref limit, 82, 110).FindAll(e => e.Next == e.Limit + DynamicPower.ProbeStep).ConvertAll(e => e.T);
            Assert.Equal(new[] { 84.0, 92, 104 }, again);
        }

        [Fact]
        public void PausedDropsTheMoveBeingJudged()
        {
            // A trial to 19 W at 11 s, then a hold of 20 s. Without Paused() the first reading after it (50 fps at 19 W)
            // is the trial's verdict and gives it back; with it the trial is forgotten and the reading is a new
            // shortfall at 19 W, raised for.
            foreach (bool paused in new[] { false, true })
            {
                var rule = Instant();
                int limit = 20;
                Play(rule, Edge, ref limit, 1, 11);
                Assert.Equal(19, limit);
                if (paused) rule.Paused();
                Assert.Equal(paused ? 21 : 20, rule.Next(31, 19, 60, new DynamicSample(50, 99), 5, 35));
            }
        }

        [Fact]
        public void PausedKeepsWhatWasLearned()
        {
            // 50 fps whatever the watts marks 20 W by 7 s. After Paused() the mark still holds the raise back (Reachable
            // stays 50); after StartOver() the same reading is raised for at once.
            var kept = Instant();
            int a = 20;
            Play(kept, _ => 50.0, ref a, 1, 7);
            kept.Paused();
            Assert.Equal(20, kept.Next(31, 20, 60, new DynamicSample(50, 99), 5, 35));
            Assert.Equal(50, kept.Reachable);
            var cleared = Instant();
            int b = 20;
            Play(cleared, _ => 50.0, ref b, 1, 7);
            cleared.StartOver();
            Assert.Equal(22, cleared.Next(31, 20, 60, new DynamicSample(50, 99), 5, 35));
            Assert.Null(cleared.Reachable);
        }

        [Fact]
        public void LoweredTargetLowersAtTheFirstReading()
        {
            // 2.4 fps a watt, 60 from 25 W; at 19 s the rule holds 25 W with nothing being judged. A new target of 56: 60
            // is 7 % over, inside the far share, so a reading at the new target alone would wait for a mean. The rate
            // last held is carried as a surplus instead: a one-watt lowering (within 10 % of the target) at the first
            // reading, and the next follows at the next reading, as kept lowerings chain. Without the carry the first
            // lowering would come at 23 s and the second at 33 s.
            var rule = Instant();
            int limit = 25;
            Play(rule, l => Math.Min(60.0, 2.4 * l), ref limit, 1, 19);
            Assert.Equal(25, limit);
            var log = Play(rule, l => Math.Min(60.0, 2.4 * l), ref limit, 21, 39, target: 56);
            var moves = log.FindAll(e => e.Next != e.Limit);
            Assert.Equal((21.0, 25, 24), (moves[0].T, moves[0].Limit, moves[0].Next));
            Assert.Equal((23.0, 24, 23), (moves[1].T, moves[1].Limit, moves[1].Next));
        }

        [Fact]
        public void NoReadingIsUsedWithinResponseSecondsOfAMove()
        {
            // Haste at 12 W (60.4) held at 60, then a target of 40: the carried surplus is lowered for at 11 s, to 10 W.
            // Readings come every half second. Those taken before 14.5 s (11 + ResponseSeconds) still show the old
            // limit on a device; here they are replaced by 5 fps or 200 fps, and nothing changes: the limit holds at
            // 10 W through them, and every call after is the same as with the true readings (the next move at 14.5 s).
            static List<(double T, int Limit, int Next)> Run(DynamicPower rule, double? junk)
            {
                var log = new List<(double, int, int)>();
                int limit = 12;
                foreach (double t in new[] { 1.0, 3.0, 5.0, 7.0, 9.0 })
                {
                    int next = rule.Next(t, limit, 60, new DynamicSample(HasteAt(limit), 91), 5, 35);
                    log.Add((t, limit, next));
                    limit = next;
                }
                for (double t = 11.0; t <= 40.0 + 1e-9; t += 0.5)
                {
                    double fps = junk is double j && t > 11.0 && t < 14.5 - 1e-9 ? j : HasteAt(limit);
                    int next = rule.Next(t, limit, 40, new DynamicSample(fps, 91), 5, 35);
                    log.Add((t, limit, next));
                    limit = next;
                }
                return log;
            }

            Assert.Equal(DynamicPower.DefaultResponseSeconds, new DynamicPower().ResponseSeconds);
            var truth = Run(new DynamicPower(), null);
            var low = Run(new DynamicPower(), 5.0);
            var high = Run(new DynamicPower(), 200.0);
            Assert.Equal(truth, low);
            Assert.Equal(truth, high);
            var moves = truth.FindAll(e => e.Next != e.Limit);
            Assert.Equal((11.0, 12, 10), (moves[0].T, moves[0].Limit, moves[0].Next));
            Assert.Equal(14.5, moves[1].T);
            foreach (var e in low)
                if (e.T > 11.0 && e.T < 14.5) Assert.Equal((10, 10), (e.Limit, e.Next));
            // With no wait the 5 fps readings are a shortfall far under the target, and the rule climbs on them.
            Assert.NotEqual(truth, Run(Instant(), 5.0));
        }

        [Fact]
        public void SurplusLandsNearTheTargetInOneStep()
        {
            // Haste + 0.8: 57 fps at 11 W against a target of 40, 17 fps over. The prior slope there is 57 ÷ (11 − 4) =
            // 8.1 fps a watt, so the whole surplus is two watts: 9 W, which gives 40.6, in the band. The prior before
            // round 8 (0.7 × 57 ÷ 11 = 3.6 fps a watt) went to 7 W (22.3 fps), and back up from there.
            var rule = Instant();
            int limit = 11;
            var moves = Play(rule, l => HasteAt(l) + 0.8, ref limit, 1, 21, target: 40).FindAll(e => e.Next != e.Limit);
            Assert.Equal((1.0, 11, 9), (moves[0].T, moves[0].Limit, moves[0].Next));
            Assert.InRange(HasteAt(9) + 0.8, 40 - DynamicPower.BaseBandShare * 40, 40 + DynamicPower.BaseBandShare * 40);
            // Nothing after it is more than a one-watt trial or its give-back.
            foreach (var e in moves) Assert.True(Math.Abs(e.Next - e.Limit) <= 2, $"{e.Limit} → {e.Next} W at {e.T} s");
        }
    }
}
