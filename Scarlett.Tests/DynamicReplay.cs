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
        /// <summary>
        /// The game caps itself (the Ally's Forza at 60): the rule is not told of it. Any other cap is the player's frame
        /// limit at the target, and Run passes it to the rule unless told not to.
        /// </summary>
        internal bool OwnCap { get; init; }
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
            OwnCap = true,
            CapNoise = capped ? 0.3 : 0.0,
        };

        /// <summary>
        /// The game on the Legion Go 2 from the device run (Dynamic at 30 fps): fps at 9..25 W with no load. A knee under
        /// 14 W, about 0.3–1.3 fps a watt above it, 37 at 25 W and 0.15 fps a watt beyond.
        /// </summary>
        internal static readonly double[] Game =
        {
            5.0, 7.0, 11.0, 17.0, 24.0, 30.5, 31.8, 32.8, 33.6, 34.3, 34.9, 35.4, 35.8, 36.2, 36.5, 36.8, 37.0,
        };

        internal static double GameAt(int w) => w <= 9 ? 5.0 : w <= 25 ? Game[w - 9] : 37.0 + 0.15 * (w - 25);

        /// <summary>
        /// The game's scene load: 1 + a fast term (time constant 3 s, sd 14 %) + a slow one (30 s, 6 %), at least 0.5. The
        /// readings then wander ±15–20 % over seconds, as on the device.
        /// </summary>
        internal const double FastTau = 3.0, FastSd = 0.14, SlowTau = 30.0, SlowSd = 0.06, GameNoise = 0.6;

        /// <summary>The load draws on its own noise source (seed ^ LoadSeed), so it is the same whatever the rule does.</summary>
        internal const ulong LoadSeed = 0x5DEECE66DUL;

        private const double Sqrt3 = 1.7320508075688772;

        /// <summary>An Ornstein–Uhlenbeck term on 0.5 s steps (Euler: a = 1 − 0.5 ÷ tau) with unit-variance uniform kicks.</summary>
        private static double[] Ou(DynamicReplayNoise noise, int n, double tau, double sd)
        {
            double a = 1.0 - 0.5 / tau;
            double k = sd * Math.Sqrt(1.0 - a * a);
            double x = noise.Between(Sqrt3) * sd;
            var xs = new double[n];
            for (int i = 0; i < n; i++)
            {
                xs[i] = x;
                x = a * x + k * noise.Between(Sqrt3);
            }
            return xs;
        }

        internal static double[] GameLoad(ulong seed, double seconds, double slowSd = SlowSd, double fastSd = FastSd)
        {
            int n = (int)Math.Round(seconds / 0.5) + 2;
            var noise = new DynamicReplayNoise(seed ^ LoadSeed);
            double[] fast = Ou(noise, n, FastTau, fastSd);
            double[] slow = Ou(noise, n, SlowTau, slowSd);
            var load = new double[n];
            for (int i = 0; i < n; i++) load[i] = Math.Max(0.5, 1.0 + fast[i] + slow[i]);
            return load;
        }

        /// <summary>
        /// Plant C: the game × its load × scene(t), ± 0.6 fps. No frame cap: the GPU reads 98.5 ± 1.5. Capped (the side
        /// case): held at the target, the GPU at 100 × fps ÷ what the limit could give, ± 1.5.
        /// </summary>
        internal static DynamicReplayPlant GamePlant(ulong seed, double seconds, bool capped = false, Func<double, double>? scene = null)
        {
            double[] load = GameLoad(seed, seconds);
            Func<double, double> m = scene ?? (_ => 1.0);
            return new DynamicReplayPlant
            {
                Free = (t, w) =>
                {
                    int i = Math.Clamp((int)Math.Floor(t / 0.5), 0, load.Length - 1);
                    return GameAt(w) * load[i] * m(t);
                },
                Gpu = (t, w, fps, free, noise) =>
                {
                    if (!capped) return 98.5 + noise.Between(1.5);
                    double g = Math.Min(100.0 * fps / free, 100.0);
                    return g + noise.Between(1.5);
                },
                Noise = GameNoise,
                Cap = capped,
                CapNoise = 0.3,
            };
        }

        /// <summary>
        /// The flat game: within 1 fps of flat from 15 W up (0.05 fps a watt), 6 fps a watt steeper below, × the game
        /// plant's load, ± 0.6 fps. 15 W is the lowest limit that gives the flat rate. No frame cap: the GPU reads
        /// 98.5 ± 1.5. Here a raise gains nothing past 15 W, and any rule judging raises on readings low by selection
        /// would climb.
        /// </summary>
        internal static double FlatAt(int w, double flat, int knee = 15) =>
            w >= knee ? flat + 0.05 * (w - knee) : Math.Max(1.0, flat - 6.0 * (knee - w));

        /// <summary>
        /// The game plant's swing on a curve flat from the knee up. From changeAt on (if given) another scene: flat2 from
        /// knee2 up, a lighter or a heavier one.
        /// </summary>
        internal static DynamicReplayPlant FlatPlant(ulong seed, double seconds, double flat = 40, int knee = 15,
            double? changeAt = null, double flat2 = 40, int knee2 = 15)
        {
            double[] load = GameLoad(seed, seconds);
            return new DynamicReplayPlant
            {
                Free = (t, w) =>
                {
                    int i = Math.Clamp((int)Math.Floor(t / 0.5), 0, load.Length - 1);
                    if (changeAt is double at && t >= at) return FlatAt(w, flat2, knee2) * load[i];
                    return FlatAt(w, flat, knee) * load[i];
                },
                Gpu = (t, w, fps, free, noise) => 98.5 + noise.Between(1.5),
                Noise = GameNoise,
                CapNoise = 0.3,
            };
        }

        /// <summary>
        /// A CPU-bound game on the Legion Go 2, from Schedule I on battery (dev 0.2.8.65, 2026-12-16): flat about 32 fps
        /// from a knee at 9.5 W (0.05 fps a watt), 3.5 fps a watt less under it (8 W gives 26.8 on the device and 26.75
        /// here), at least 3.
        /// </summary>
        internal const double CpuFlat = 32, CpuKnee = 9.5;

        internal static double CpuAt(int w) =>
            w >= CpuKnee ? CpuFlat + 0.05 * (w - CpuKnee) : Math.Max(3.0, CpuFlat - 3.5 * (CpuKnee - w));

        /// <summary>The GPU's excursions draw on their own noise source (seed ^ SpikeSeed), the same whatever the rule does.</summary>
        internal const ulong SpikeSeed = 0x2545F4914F6CDD1DUL;

        /// <summary>
        /// The device's GPU excursions in the CPU-bound game, on 4 s blocks: one starts with probability 0.035 and goes
        /// on with 1/3 (about 5.7 % of the time, mostly one block, about one run in nine three blocks or more); it
        /// reads 40–47 %, one in ten 50–55 %, never 60. −1: none. The device: one decision in twenty at 40–47 %, alone
        /// or two in a row and once four, 50–55 % twice.
        /// </summary>
        internal static double[] CpuSpikes(ulong seed, double seconds)
        {
            var noise = new DynamicReplayNoise(seed ^ SpikeSeed);
            int n = (int)(seconds / 4.0) + 2;
            var spikes = new double[n];
            bool high = false;
            for (int i = 0; i < n; i++)
            {
                double u = noise.NextDouble(), v = noise.NextDouble();
                high = u < (high ? 1.0 / 3.0 : 0.035);
                spikes[i] = !high ? -1.0 : v < 0.1 ? 50.0 + 50.0 * v : 40.0 + 7.0 * (v - 0.1) / 0.9;
            }
            return spikes;
        }

        /// <summary>
        /// The CPU-bound game × the game plant's load with a slow term of 8 % (about 16 % one by one; the device's
        /// readings stray 4–5 fps of 32 and the scene swings 25–40 fps), ± 0.6 fps. The GPU reads 27 ± 8 % whatever the
        /// watts (the device's: median 26 %, 90th percentile 35 %, under 9 W as over it), with CpuSpikes over it unless
        /// spikes is false; gpuAt(t), where not null, reads instead.
        /// </summary>
        internal static DynamicReplayPlant CpuPlant(ulong seed, double seconds, bool spikes = true, Func<double, double?>? gpuAt = null)
        {
            double[] load = GameLoad(seed, seconds, 0.08);
            double[]? high = spikes ? CpuSpikes(seed, seconds) : null;
            return new DynamicReplayPlant
            {
                Free = (t, w) =>
                {
                    int i = Math.Clamp((int)Math.Floor(t / 0.5), 0, load.Length - 1);
                    return CpuAt(w) * load[i];
                },
                Gpu = (t, w, fps, free, noise) =>
                {
                    double g = 27.0 + noise.Between(8.0);
                    if (gpuAt?.Invoke(t) is double set) return set;
                    if (high != null)
                    {
                        double h = high[Math.Clamp((int)Math.Floor(t / 4.0), 0, high.Length - 1)];
                        if (h > 0) return h;
                    }
                    return g;
                },
                Noise = GameNoise,
                CapNoise = 0.3,
            };
        }

        /// <summary>
        /// The Legion Go 2's answer to a write, from its 2026-12-16 Haste log: the write in force Go2Delay after the
        /// call, the frame rate moving Go2Lag after that (a one-second reading is halfway about 2 s after the write takes
        /// effect, as measured), and the next call Go2Call after the write takes effect.
        /// </summary>
        internal const double Go2Delay = 0.9, Go2Lag = 1.5, Go2Call = 1.0;

        /// <summary>
        /// Haste on the Legion Go 2 (2026-12-16 log): fps at 5..16 W with no load, GPU-bound. About 10 fps a watt from
        /// 9 to 10 W, 6 from 10 to 11 and 4 from 11 to 12 (the device: 39.8, 49.9, 56.2 and 60.4), flattening to 0.5
        /// fps a watt from 16 W.
        /// </summary>
        internal static readonly double[] Haste = { 6.0, 13.0, 21.5, 30.5, 39.8, 49.9, 56.2, 60.4, 63.0, 65.0, 66.5, 67.5 };

        internal static double HasteAt(int w) => w <= 5 ? Haste[0] : w <= 16 ? Haste[w - 5] : 67.5 + 0.5 * (w - 16);

        /// <summary>
        /// Haste × the game plant's load with a fast term of 8 % and a slow one of 7 % (the device's readings at a steady
        /// limit: 2.3 % one second to the next, 9–12 % over time), ± 1 fps. The GPU reads 91 ± 4 (the device: about 91).
        /// </summary>
        internal static DynamicReplayPlant HastePlant(ulong seed, double seconds)
        {
            double[] load = GameLoad(seed, seconds, 0.07, 0.08);
            return new DynamicReplayPlant
            {
                Free = (t, w) =>
                {
                    int i = Math.Clamp((int)Math.Floor(t / 0.5), 0, load.Length - 1);
                    return HasteAt(w) * load[i];
                },
                Gpu = (t, w, fps, free, noise) => 91.0 + noise.Between(4.0),
                Noise = 1.0,
            };
        }
    }

    /// <summary>One replay's record and figures.</summary>
    internal sealed class DynamicReplayRun
    {
        internal readonly List<(double T, int Limit)> Changes = new();
        internal readonly List<(double T, double Fps, int Limit, int? Reachable)> Readings = new();
        /// <summary>For each reading: the limit the call returned, and the plateau's limit after it while one was on.</summary>
        internal readonly List<(int Next, int? Plateau)> Calls = new();
        /// <summary>Given-back lowerings: a raise right after a lowering, with the rate the lower limit gave.</summary>
        internal readonly List<(double T, double Rate)> Backs = new();
        /// <summary>The noiseless rate of every 0.5 s slot.</summary>
        internal readonly List<double> Slots = new();
        /// <summary>The rate of every 0.5 s slot with its noise: what the frame counter saw.</summary>
        internal readonly List<double> Rates = new();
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

        /// <summary>Changes a minute from a to b.</summary>
        internal double ChangesPerMinute(double a, double b) => WritesBetween(a, b) * 60.0 / (b - a);

        /// <summary>
        /// Shares of the time from a to the end with the noiseless rate, as a mean over each second, within ±10 % of the
        /// target, above it and below it.
        /// </summary>
        internal (double In, double Above, double Below) Shares(double target, double a)
        {
            int n = 0, inside = 0, above = 0, below = 0;
            for (int k = Math.Max(1, (int)(a / 0.5)); k < Slots.Count; k++)
            {
                double r = (Slots[k - 1] + Slots[k]) / 2.0;
                n++;
                if (r > target * 1.1) above++;
                else if (r < target * 0.9) below++;
                else inside++;
            }
            return (100.0 * inside / n, 100.0 * above / n, 100.0 * below / n);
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
    /// has passed; otherwise a call every slot. Figures use the plant's rate without noise. The rule is a DynamicPower,
    /// or the rule before (DynamicPowerBefore) when one is given, to compare the two on the same plant and seed. A capped
    /// plant that does not cap itself is a player's frame limit at the target: it is passed to the rule (capKnown),
    /// unless frameLimit says otherwise.
    /// <para>
    /// With no lag the plant answers a write at once, and the first call after a move (delay + settle later) already
    /// reads the new limit: a rule made here waits that long (its ResponseSeconds), as a device's setting would say.
    /// With a lag (the Go 2: Go2Delay, Go2Lag, Go2Call) the frame rate moves lag seconds after the write takes effect,
    /// calls still come settle seconds after it, and the rule keeps its default ResponseSeconds.
    /// </para>
    /// </summary>
    internal static class DynamicReplay
    {
        internal static DynamicReplayRun Run(DynamicReplayPlant plant, Func<double, int> targetAt, int start, double seconds, double settle,
            ulong seed, int floor = 5, int ceiling = 35, double startTime = 0, DynamicPower? rule = null, double delay = 0,
            Func<double, int>? frameLimit = null, bool capKnown = true, DynamicPowerBefore? before = null, double lag = 0)
        {
            rule ??= lag > 0 ? new DynamicPower() : new DynamicPower { ResponseSeconds = delay + settle };
            var noise = new DynamicReplayNoise(seed);
            var run = new DynamicReplayRun { Plant = plant, TargetAt = targetAt, Rule = rule, Start = start, Seconds = seconds };
            // limit: in force on the plant; chosen: written. With a delay, a write takes effect delay seconds after the
            // call (the device confirms it about 0.9 s later), and the settle time runs from there. With a lag the plant
            // feels it lag seconds later still; writes then queue, as a call may come before the last one is felt.
            int limit = start, chosen = start;
            double applyAt = double.PositiveInfinity;
            var felt = new Queue<(double At, int Limit)>();
            double prev = double.NaN;
            bool lowered = false;
            double nextCall = 1.0;
            double wattSum = 0, oracleSum = 0;
            int total = (int)Math.Round(seconds / 0.5);
            for (int k = 0; k < total;)
            {
                double ts = startTime + k * 0.5;
                if (k * 0.5 >= applyAt)
                {
                    limit = chosen;
                    applyAt = double.PositiveInfinity;
                }
                while (felt.Count > 0 && k * 0.5 >= felt.Peek().At) limit = felt.Dequeue().Limit;
                plant.Target = targetAt(k * 0.5);
                double baseRate = plant.Rate(ts, limit);
                bool capped = plant.Cap && plant.Free(ts, limit) >= plant.Target;
                double nz = noise.Between(capped ? plant.CapNoise : plant.Noise);
                if (plant.Relative && !capped) nz *= baseRate;
                double rate = baseRate + nz;
                if (rate < 0.0) rate = 0.0;
                run.Slots.Add(baseRate);
                run.Rates.Add(rate);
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
                    var sample = new DynamicSample(fps, gpu);
                    int next;
                    int? reachable, plateau = null;
                    if (before != null)
                    {
                        // The rule before has no frame limit parameter.
                        next = before.Next(t, chosen, callTarget, sample, floor, ceiling);
                        reachable = before.Reachable;
                    }
                    else
                    {
                        int known = frameLimit?.Invoke(t) ?? (capKnown && plant.Cap && !plant.OwnCap ? callTarget : 0);
                        next = rule.Next(t, chosen, callTarget, sample, floor, ceiling, known);
                        reachable = rule.Reachable;
                        plateau = rule.PlateauAt;
                    }
                    run.Readings.Add((t, fps, limit, reachable));
                    run.Calls.Add((next, plateau));
                    // Against the limit written: with a lag the one the plant feels may still be an older one.
                    if (next != chosen)
                    {
                        if (next > chosen && lowered) run.Backs.Add((t, plant.Rate(ts, limit)));
                        lowered = next < chosen;
                        run.Changes.Add((t + delay, next));
                        chosen = next;
                        if (lag > 0) felt.Enqueue((t + delay + lag, next));
                        else if (delay <= 0) limit = next;
                        else applyAt = t + delay;
                        nextCall = t + delay + settle;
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
            run.End = chosen;
            return run;
        }
    }
}
