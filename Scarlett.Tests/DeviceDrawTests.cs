using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public class DeviceDrawTests
    {
        private static readonly DateTime Start = new(2026, 12, 16, 16, 0, 0, DateTimeKind.Utc);

        private static (double Watts, bool Estimated) Shown(DeviceDraw draw, double seconds, double? battery, double? apu)
        {
            var shown = draw.Take(Start.AddSeconds(seconds), battery, apu);
            Assert.NotNull(shown);
            return shown!.Value;
        }

        [Fact]
        public void TheBatterysReadingIsShownUntilTheRestHasBeenLearnedFromAChange()
        {
            var draw = new DeviceDraw();
            Assert.Equal((15.0, false), Shown(draw, 0, 15, 10));
            // The APU moves and the battery's reading has not changed yet: still the reading as it is.
            for (double t = 0.5; t < 30; t += 0.5) Assert.Equal((15.0, false), Shown(draw, t, 15, 8));
        }

        [Fact]
        public void TheEstimateIsTheApuNowPlusTheRestOnceLearned()
        {
            var draw = new DeviceDraw();
            for (double t = 0; t < 30; t += 0.5) Shown(draw, t, 15, 10);
            // The battery's reading changes: the rest is 16 − 10 W, and the total shown is the APU's reading + that.
            Assert.Equal((16.0, true), Shown(draw, 30, 16, 10));
            // The limit drops: the total follows the APU at once, while the battery's reading still says 16 W.
            var (watts, estimated) = Shown(draw, 31, 16, 7);
            Assert.True(estimated);
            Assert.Equal(13.0, watts, 6);
        }

        [Fact]
        public void WithoutAnApuReadingOrABatteryReadingThereIsNoEstimate()
        {
            var draw = new DeviceDraw();
            for (double t = 0; t < 30; t += 0.5) Shown(draw, t, 15, 10);
            Assert.True(Shown(draw, 30, 16, 10).Estimated);
            // No APU meter reading: the battery's own.
            Assert.Equal((16.0, false), Shown(draw, 31, 16, null));
            // Plugged in: nothing, as before.
            Assert.Null(draw.Take(Start.AddSeconds(32), null, 9));
            // Back on battery after a while: the reading as it is until it changes again.
            Assert.Equal((16.5, false), Shown(draw, 45, 16.5, 9));
        }

        // ── Replay: Battery life over a Dynamic stand-in on a Go 2-like plant (scratchpad bde/sim.py, made smaller) ──

        /// <summary>
        /// 30 min of Battery life (48.9 Wh, 2 h 58 to last) over a limit = min(ceiling, a demand wandering 8–14 W). The APU
        /// draws the limit ± 0.5 W at once; the rest of the device 5 W. The battery's reading changes every 27–56 s, now
        /// and then two or three changes 1–3 s apart, as a snapshot of the total or its mean over the last 30 s. Readings
        /// are taken every second (the shared metrics), Battery life's samples every 0.5 s.
        /// </summary>
        private static (int CeilingLow, int CeilingHigh, double RestLow, double RestHigh, double ShownP90, double RawP90) Replay(int seed, bool averaged)
        {
            var rnd = new Random(seed);
            const double dt = 0.5, restTrue = 5;
            const int floor = 5, max = 30;
            double energy = 48.9, energyRead = energy;
            double until = 178 * 60;
            var rest = new RestOfDevice();
            var draw = new DeviceDraw();
            int demand = 11, limit = 11, ceiling = 0;
            double nextDemand = 3 + rnd.NextDouble() * 5;
            var due = new List<double> { rnd.NextDouble() * 40 };
            double? reading = null;
            double lastRead = -10;
            double? readDevice = null, readApu = null;
            var readAt = Start;
            var last30 = new Queue<(double T, double W)>();
            double sum30 = 0;
            int ceilingLow = int.MaxValue, ceilingHigh = 0;
            double restLow = double.MaxValue, restHigh = 0;
            var shownErr = new List<double>();
            var rawErr = new List<double>();
            for (double t = 0; t < 30 * 60; t += dt)
            {
                double apu = limit + rnd.NextDouble() - 0.5, total = apu + restTrue;
                energy -= total * dt / 3600;
                last30.Enqueue((t, total));
                sum30 += total;
                while (last30.Peek().T <= t - 30) sum30 -= last30.Dequeue().W;
                while (due.Count > 0 && due[0] <= t)
                {
                    double u = due[0];
                    due.RemoveAt(0);
                    reading = Math.Round(averaged ? sum30 / last30.Count : total, 1);
                    energyRead = energy;
                    if (due.Count > 0) continue;
                    double next = u + 27 + rnd.NextDouble() * 29;
                    due.Add(next);
                    if (rnd.NextDouble() < 0.3)
                        for (int b = rnd.Next(1, 3); b > 0; b--) due.Add(next += 0.8 + rnd.NextDouble() * 2.2);
                }
                if (t - lastRead > 0.8)
                {
                    lastRead = t;
                    readAt = Start.AddSeconds(t);
                    readDevice = reading;
                    readApu = Math.Round(apu, 1);
                    var shown = draw.Take(readAt, readDevice, readApu);
                    if (t >= 120 && shown is { } s && readDevice is double raw)
                    {
                        shownErr.Add(Math.Abs(s.Watts - total));
                        rawErr.Add(Math.Abs(raw - total));
                    }
                }
                rest.Add(readAt, readDevice, readApu);
                double chip = BatteryLifePlan.ChipBudget(energyRead, TimeSpan.FromSeconds(until - t), rest.Watts);
                ceiling = BatteryLifePlan.Settle(ceiling, chip, floor, max);
                if (t >= nextDemand)
                {
                    demand = Math.Clamp(demand + (rnd.Next(2) == 0 ? -1 : 1), 8, 14);
                    nextDemand = t + 3 + rnd.NextDouble() * 5;
                }
                int wanted = Math.Min(ceiling, demand);
                if (wanted != limit)
                {
                    limit = wanted;
                    rest.LimitMoved(Start.AddSeconds(t));
                }
                if (t >= 600)
                {
                    ceilingLow = Math.Min(ceilingLow, ceiling);
                    ceilingHigh = Math.Max(ceilingHigh, ceiling);
                    restLow = Math.Min(restLow, rest.Watts);
                    restHigh = Math.Max(restHigh, rest.Watts);
                }
            }
            return (ceilingLow, ceilingHigh, restLow, restHigh, P90(shownErr), P90(rawErr));
        }

        private static double P90(List<double> values)
        {
            values.Sort();
            return values[(int)(0.9 * (values.Count - 1))];
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(3, false)]
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(3, true)]
        public void OnASlowBatteryTheCeilingHoldsAndTheTotalShownFollowsTheDevice(int seed, bool averaged)
        {
            var r = Replay(seed, averaged);
            // 48.9 Wh over 2 h 58 is 16.5 W for the device, 11.5 W for the chip. The 2 s smoothing ran 5–15 W here.
            Assert.InRange(r.CeilingLow, 10, 12);
            Assert.InRange(r.CeilingHigh, 10, 12);
            Assert.InRange(r.RestLow, 4, 6);
            Assert.InRange(r.RestHigh, 4, 6);
            // The total shown: within 0.75 W of the device's nine times in ten, where the battery's reading is not.
            Assert.True(r.ShownP90 < 0.75, $"shown p90 {r.ShownP90:0.00} W");
            Assert.True(r.RawP90 > 2 * r.ShownP90, $"raw p90 {r.RawP90:0.00} W, shown p90 {r.ShownP90:0.00} W");
        }
    }
}
