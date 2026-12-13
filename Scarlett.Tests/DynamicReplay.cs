using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Tests
{
    /// <summary>
    /// A seeded noise source (SplitMix64): the same numbers on every machine, so a replay gives the same figures every
    /// run, and the same as the Python port the figures in the report came from.
    /// </summary>
    internal sealed class DynamicReplayNoise
    {
        private ulong state;

        internal DynamicReplayNoise(ulong seed) => state = seed;

        internal double NextDouble()
        {
            unchecked
            {
                state += 0x9E3779B97F4A7C15UL;
                ulong z = state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                z ^= z >> 31;
                return (z >> 11) * (1.0 / 9007199254740992.0);
            }
        }

        /// <summary>Evenly spread in −a..a.</summary>
        internal double Between(double a) => (NextDouble() * 2.0 - 1.0) * a;
    }

    /// <summary>
    /// A game on a device: what each limit gives over time. Free(t, w) is the rate at time t and limit w with no frame
    /// cap and no noise. With Cap the driver holds the game at the target: the rate is min(target, Free), with noise of
    /// ± CapNoise while held there and ± Noise (a share of the rate when Relative) below it. Gpu gives the GPU reading
    /// at a call (null: none); it may draw on the noise source.
    /// </summary>
    internal sealed class DynamicReplayPlant
    {
        internal required Func<double, int, double> Free { get; init; }
        /// <summary>(t, limit, fps read, what the limit could give, the noise source) → the GPU reading.</summary>
        internal required Func<double, int, double, double, DynamicReplayNoise, double?> Gpu { get; init; }
        internal double Noise { get; init; }
        internal bool Relative { get; init; }
        internal bool Cap { get; init; }
        internal double CapNoise { get; init; } = 0.3;
        internal int Lo { get; init; } = 5;
        internal int Hi { get; init; } = 35;
        internal double Target { get; set; }

        internal double Rate(double t, int w)
        {
            double f = Free(t, w);
            return Cap ? Math.Min(f, Target) : f;
        }

        /// <summary>The most the game can do at time t, whatever the watts.</summary>
        internal double Top(double t)
        {
            double top = double.NegativeInfinity;
            for (int w = Lo; w <= Hi; w++) top = Math.Max(top, Free(t, w));
            return top;
        }

        /// <summary>
        /// The oracle: the lowest limit whose uncapped rate holds the target (within 3 %, at least 1 fps), or, when no
        /// limit does, the lowest that gives the most the game can do.
        /// </summary>
        internal int Oracle(double t, double target)
        {
            double tol = Math.Max(DynamicPower.BaseBandShare * target, DynamicPower.MinBandFps);
            for (int w = Lo; w <= Hi; w++)
                if (Free(t, w) >= target - tol) return w;
            double top = Top(t);
            for (int w = Lo; w <= Hi; w++)
                if (Free(t, w) >= top - Math.Max(DynamicPower.BaseBandShare * top, DynamicPower.MinBandFps)) return w;
            return Hi;
        }
    }

    /// <summary>The two device plants and the scenes the tests replay. Every number here is written down in the report.</summary>
    internal static class DynamicReplayPlants
    {
        internal const double Go2Settle = 1.9, AllySettle = 1.25;

        /// <summary>
        /// Legion Go 2, AC Black Flag, from the log lines: fps at 5..35 W. A knee at 12–14 W (8 fps a watt), 2.5 fps a
        /// watt over 14–18 W, flattening to about 50 toward 35 W. 30 fps needs 14 W (32 fps; 13 W gives 24).
        /// </summary>
        internal static readonly double[] Go2 =
        {
            3.0, 3.5, 4.0, 4.5, 5.0, 6.0, 10.0, 16.0, 24.0, 32.0, 34.5, 37.0, 39.5, 42.0, 43.5, 45.0, 46.0, 46.8, 47.4, 47.8,
            48.2, 48.5, 48.8, 49.0, 49.2, 49.4, 49.5, 49.6, 49.7, 49.8, 49.9,
        };

        internal static double Go2At(int w) => Go2[Math.Clamp(w, 5, 35) - 5];

        /// <summary>A smooth wave with period 1 and values in −1..1, from +, − and × only (no Math.Sin, so it is the same everywhere).</summary>
        internal static double Wave(double x)
        {
            x -= Math.Floor(x);
            if (x < 0.5)
            {
                double t = x * 2.0;
                return -1.0 + 2.0 * (t * t * (3.0 - 2.0 * t));
            }
            double u = (x - 0.5) * 2.0;
            return 1.0 - 2.0 * (u * u * (3.0 - 2.0 * u));
        }

        /// <summary>The scene's load drifts by ±15 % with a period of 70 s.</summary>
        internal static Func<double, double> Drift(double phase) => t => 1.0 + 0.15 * Wave(t / 70.0 + phase);

        /// <summary>A GPU always busy: the Ally's Forza, and any game with no frame cap.</summary>
        internal static double? Busy(double t, int w, double fps, double free, DynamicReplayNoise noise) => 98.0;

        /// <summary>Go 2 held at the target: GPU = 100 × fps ÷ what the limit could give, at most 100, ± 3.</summary>
        internal static double? Go2Gpu(double t, int w, double fps, double free, DynamicReplayNoise noise)
        {
            double g = 100.0 * fps / free;
            if (g > 100.0) g = 100.0;
            return g + noise.Between(3.0);
        }

        /// <summary>Plant B: Go2 × the scene's load m(t), at most top, ± noise fps.</summary>
        internal static DynamicReplayPlant Go2Plant(Func<double, double>? m = null, double noise = 1.5, double? top = null, bool capped = false)
        {
            Func<double, double> load = m ?? (_ => 1.0);
            return new DynamicReplayPlant
            {
                Free = (t, w) =>
                {
                    double r = Go2At(w) * load(t);
                    if (top is double cap && r > cap) r = cap;
                    return r;
                },
                Gpu = capped ? Go2Gpu : Busy,
                Noise = noise,
                Cap = capped,
            };
        }

        // Plant A: Xbox Ally X, Forza Horizon 6 cut-scene, game capped at 60 by itself. 99 readings, one every 3 s,
        // recorded 19:24:22–19:29:19; the recording wraps around every 300 s.
        internal static readonly int[] Seconds =
        {
            0, 3, 6, 9, 12, 15, 18, 21, 24, 27, 30, 33, 36, 39, 42, 45, 48, 51, 54, 57, 60, 63, 66, 69, 72, 75, 79, 82, 85, 88,
            91, 94, 97, 100, 103, 106, 109, 112, 115, 118, 121, 124, 127, 130, 133, 136, 139, 142, 145, 148, 151, 154, 157, 160,
            163, 166, 169, 172, 176, 179, 182, 185, 188, 191, 194, 197, 200, 203, 206, 209, 212, 215, 218, 221, 224, 227, 230,
            233, 236, 239, 242, 245, 248, 251, 254, 257, 260, 263, 266, 270, 273, 276, 279, 282, 285, 288, 291, 294, 297,
        };

        internal static readonly int[] Fps =
        {
            56, 60, 60, 60, 60, 51, 51, 55, 54, 57, 60, 59, 60, 60, 60, 60, 57, 51, 55, 59, 60, 60, 54, 51, 57, 57, 59, 60, 60,
            60, 60, 60, 60, 59, 59, 58, 59, 61, 60, 53, 53, 57, 60, 59, 60, 60, 60, 60, 60, 60, 60, 60, 60, 60, 60, 60, 54, 55,
            59, 60, 59, 60, 60, 60, 60, 60, 60, 60, 60, 59, 60, 60, 60, 60, 54, 54, 59, 58, 60, 60, 60, 60, 60, 60, 60, 60, 59,
            61, 60, 60, 60, 52, 56, 60, 58, 58, 60, 60, 60,
        };

        internal static readonly int[] GpuPercent =
        {
            99, 97, 97, 97, 100, 98, 99, 99, 100, 98, 98, 98, 97, 97, 97, 99, 99, 97, 98, 99, 99, 99, 97, 98, 99, 100, 100, 92,
            100, 100, 100, 100, 97, 97, 99, 96, 100, 91, 89, 98, 99, 100, 97, 99, 87, 91, 97, 90, 90, 92, 98, 99, 98, 97, 93,
            94, 97, 100, 100, 98, 98, 91, 93, 95, 89, 85, 97, 96, 100, 99, 100, 99, 86, 93, 99, 97, 99, 97, 90, 94, 96, 87, 88,
            97, 100, 100, 100, 100, 98, 87, 93, 97, 100, 100, 99, 93, 93, 93, 84,
        };

        internal const double AllyPeriod = 300;

        /// <summary>What a limit can give on the Ally, from a descent in the same log: 60 from 25 W up, 5 fps less a watt below 13 W.</summary>
        internal static double AllyCan(int w) => w switch
        {
            >= 25 => 60,
            24 => 57, 23 => 55, 22 => 53, 21 => 53, 20 => 52, 19 => 50, 18 => 48, 17 => 47, 16 => 45, 15 => 40, 14 => 32, 13 => 27,
            _ => Math.Max(5.0, 27.0 - 5 * (13 - w)),
        };

        internal static int AllyIndex(double t)
        {
            t -= Math.Floor(t / AllyPeriod) * AllyPeriod;
            int i = 0;
            while (i + 1 < Seconds.Length && Seconds[i + 1] <= t) i++;
            return i;
        }

        /// <summary>Plant A: min(the recorded rate, what the limit can give); the GPU as recorded.</summary>
        internal static DynamicReplayPlant AllyPlant(bool capped) => new()
        {
            Free = (t, w) => Math.Min(Fps[AllyIndex(t)], AllyCan(w)),
            Gpu = (t, w, fps, free, noise) => GpuPercent[AllyIndex(t)],
            Noise = 0,
            Cap = capped,
            CapNoise = capped ? 0.3 : 0.0,
        };
    }

    /// <summary>One replay's record and figures.</summary>
    internal sealed class DynamicReplayRun
    {
        internal readonly List<(double T, int Limit)> Changes = new();
        internal readonly List<(double T, double Fps, int Limit, int? Reachable)> Readings = new();
        /// <summary>Given-back lowerings: a raise right after a lowering, with the rate the lower limit gave.</summary>
        internal readonly List<(double T, double Rate)> Backs = new();
        /// <summary>Seconds with the noiseless rate more than 5 % over the target.</summary>
        internal double Above;
        /// <summary>Seconds with the noiseless rate under what can be reached (the target, or the game's top) − its tolerance.</summary>
        internal double Below;
        internal double Lowest = double.PositiveInfinity;
        internal double Watts, OracleWatts;
        internal int Start, End;
        internal double Seconds;
        internal required DynamicReplayPlant Plant;
        internal required Func<double, int> TargetAt;
        internal required DynamicPower Rule;

        internal int? FinalReachable => Readings[^1].Reachable;

        internal double LowestBack
        {
            get
            {
                double low = 99;
                foreach (var (_, rate) in Backs) low = Math.Min(low, rate);
                return low;
            }
        }

        internal int LimitAt(double t)
        {
            int l = Start;
            foreach (var (at, limit) in Changes)
            {
                if (at <= t) l = limit;
                else break;
            }
            return l;
        }

        internal int WritesBetween(double a, double b)
        {
            int n = 0;
            foreach (var (at, _) in Changes)
                if (a <= at && at < b) n++;
            return n;
        }

        /// <summary>Seconds the limit was above w.</summary>
        internal double SecondsAbove(int w)
        {
            double s = 0;
            for (int k = 0; k < (int)Math.Round(Seconds / 0.5); k++)
                if (LimitAt(k * 0.5) > w) s += 0.5;
            return s;
        }

        /// <summary>
        /// Seconds from after until the rate is in (target − tolerance at a limit no higher than the oracle's, or at most
        /// the larger of target + tolerance and the oracle's own rate without a cap; going up: once at target − tolerance),
        /// and the lowest noiseless rate on the way.
        /// </summary>
        internal (double? Seconds, double Lowest) Entry(double target, double after, bool up = false)
        {
            DynamicReplayPlant p = Plant;
            double tol = Math.Max(DynamicPower.BaseBandShare * target, DynamicPower.MinBandFps);
            double t = after, lo = double.PositiveInfinity;
            while (t < Seconds)
            {
                p.Target = TargetAt(t);
                int l = LimitAt(t);
                double r = p.Rate(t, l);
                int o = p.Oracle(t, target);
                if (up && r >= target - tol) return (t - after, lo);
                if (r >= target - tol && l <= o || (r >= target - tol && r <= Math.Max(target + tol, p.Rate(t, o)) && !p.Cap))
                    return (t - after, lo);
                lo = Math.Min(lo, r);
                t += 0.5;
            }
            return (null, lo);
        }

        internal double LowestBetween(double a, double b)
        {
            double t = a, lo = double.PositiveInfinity;
            while (t < b)
            {
                Plant.Target = TargetAt(t);
                lo = Math.Min(lo, Plant.Rate(t, LimitAt(t)));
                t += 0.5;
            }
            return lo;
        }
    }

    /// <summary>
    /// The harness. Time moves in 0.5 s slots; a slot's rate is the plant's at the slot's start, at the limit in force,
    /// plus noise. A call reads the mean of the last two slots (one second). After a move, no call until the settle time
    /// has passed; otherwise a call every slot. Figures use the plant's rate without noise.
    /// </summary>
    internal static class DynamicReplay
    {
        internal static DynamicReplayRun Run(DynamicReplayPlant plant, Func<double, int> targetAt, int start, double seconds, double settle,
            ulong seed, int floor = 5, int ceiling = 35, double startTime = 0, DynamicPower? rule = null)
        {
            rule ??= new DynamicPower();
            var noise = new DynamicReplayNoise(seed);
            var run = new DynamicReplayRun { Plant = plant, TargetAt = targetAt, Rule = rule, Start = start, Seconds = seconds };
            int limit = start;
            double prev = double.NaN;
            bool lowered = false;
            double nextCall = 1.0;
            double wattSum = 0, oracleSum = 0;
            int total = (int)Math.Round(seconds / 0.5);
            for (int k = 0; k < total;)
            {
                double ts = startTime + k * 0.5;
                plant.Target = targetAt(k * 0.5);
                double baseRate = plant.Rate(ts, limit);
                bool capped = plant.Cap && plant.Free(ts, limit) >= plant.Target;
                double nz = noise.Between(capped ? plant.CapNoise : plant.Noise);
                if (plant.Relative && !capped) nz *= baseRate;
                double rate = baseRate + nz;
                if (rate < 0.0) rate = 0.0;
                k++;
                double t = k * 0.5;
                double target = targetAt(t - 0.5);
                double reach = Math.Min(target, plant.Top(ts));
                if (baseRate > target * 1.05) run.Above += 0.5;
                if (baseRate < reach - Math.Max(DynamicPower.BaseBandShare * reach, DynamicPower.MinBandFps)) run.Below += 0.5;
                if (t > 10.0 && baseRate < run.Lowest) run.Lowest = baseRate;
                wattSum += limit;
                oracleSum += plant.Oracle(ts, target);
                if (t >= nextCall && !double.IsNaN(prev))
                {
                    double fps = (prev + rate) / 2.0;
                    int callTarget = targetAt(t);
                    double? gpu = plant.Gpu(ts, limit, fps, plant.Free(ts, limit), noise);
                    int next = rule.Next(t, limit, callTarget, new DynamicSample(fps, gpu), floor, ceiling);
                    run.Readings.Add((t, fps, limit, rule.Reachable));
                    if (next != limit)
                    {
                        if (next > limit && lowered) run.Backs.Add((t, plant.Rate(ts, limit)));
                        lowered = next < limit;
                        run.Changes.Add((t, next));
                        limit = next;
                        nextCall = t + settle;
                    }
                    else
                    {
                        lowered = false;
                        nextCall = t + 0.5;
                    }
                }
                prev = rate;
            }
            run.Watts = wattSum / total;
            run.OracleWatts = oracleSum / total;
            run.End = limit;
            return run;
        }
    }
}
