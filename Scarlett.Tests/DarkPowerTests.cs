using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class DarkLimitTests
    {
        [Fact]
        public void SevenWattsWithoutTheFile()
        {
            var (watts, log) = DarkLimit.Choose(null);
            Assert.Equal(7, watts);
            Assert.Equal("no dev-dark-watts file: using 7 W", log);
        }

        [Theory]
        [InlineData("3", 3)]
        [InlineData("4\r\n", 4)]
        [InlineData(" 6 ", 6)]
        [InlineData("7", 7)]
        public void TheFileChoosesFromThreeToSeven(string text, int expected)
        {
            var (watts, log) = DarkLimit.Choose(text);
            Assert.Equal(expected, watts);
            Assert.Equal($"dev-dark-watts says {expected}: using {expected} W", log);
        }

        [Theory]
        [InlineData("2")]
        [InlineData("8")]
        [InlineData("0")]
        [InlineData("-4")]
        [InlineData("4.5")]
        [InlineData("5 W")]
        [InlineData("")]
        [InlineData("five")]
        public void AnythingElseIsTheDefault(string text)
        {
            var (watts, log) = DarkLimit.Choose(text);
            Assert.Equal(7, watts);
            Assert.Equal($"dev-dark-watts holds '{text.Trim()}', not a whole number of watts from 3 to 7: using 7 W", log);
        }

        [Fact]
        public void AnUnreadableFileIsTheDefault() =>
            Assert.Equal((7, "dev-dark-watts unreadable (access denied): using 7 W"), DarkLimit.Choose(null, "access denied"));

        [Fact]
        public void OnlyTheDarkFloorGoesBelowSevenWatts()
        {
            var ally = AllyModel.Models[3]; // the ROG Ally X: 7 W is its lowest manual limit
            Assert.Equal((7, 7, 7), ally.PowerLimits(5));            // everywhere else: Scarlett's floor
            Assert.Equal((5, 5, 5), ally.PowerLimits(5, floor: 5));  // the dark override
            Assert.Equal((3, 3, 3), ally.PowerLimits(3, floor: 3));
            Assert.Equal((12, 12, 12), ally.PowerLimits(12, floor: 3));
            Assert.Equal((7, 7, 7), ally.PowerLimits(5, floor: 9));  // a floor never lifts the minimum
        }
    }

    public sealed class LimitWriteTests
    {
        [Fact]
        public void AcceptedWhenAllThreeAnswerOne()
        {
            var write = new LimitWrite(5, 5, 5, 5, 1, 1, 1);
            Assert.True(write.Accepted);
            Assert.Equal("written 5/5/5, accepted", write.Describe());
        }

        [Fact]
        public void AnyOtherAnswerIsARejection()
        {
            var write = new LimitWrite(4, 4, 4, 4, 1, 0, null);
            Assert.False(write.Accepted);
            Assert.Equal("written 4/4/4, firmware answered 1/0/none", write.Describe());
        }
    }

    public sealed class DarkPowerReportTests
    {
        private const long MiB = 1024 * 1024;

        private static WattStats Stats(params double[] watts)
        {
            var s = new WattStats();
            foreach (var w in watts) s.Add(w);
            return s;
        }

        private static IntervalSpeed Speed(double mbPerSecond, int seconds = 15, string measure = "steam download bytes", long? writtenMiB = null) =>
            new((long)(mbPerSecond * MiB * seconds), TimeSpan.FromSeconds(seconds), measure, writtenMiB * MiB, true);

        private static DownloadSnapshot Downloads(long done = 38, long total = 100) => new(1, done, total, Array.Empty<JobSample>());

        [Fact]
        public void StatsAverageAndRange()
        {
            var s = Stats(4.5, 5.1, 4.8);
            Assert.Equal(4.8, s.Average!.Value, 6);
            Assert.Equal(4.5, s.Min);
            Assert.Equal(5.1, s.Max);
            Assert.Null(new WattStats().Average);

            var total = Stats(6);
            total.Add(s);
            total.Add(new WattStats());
            Assert.Equal(4, total.Count);
            Assert.Equal(5.1, total.Average!.Value, 6);
            Assert.Equal(6, total.Max);
        }

        [Fact]
        public void AnIntervalLine()
        {
            var s = new DarkPowerSummary { Before = Speed(11.9, 12), BeforeWatts = 15 };
            var processor = Stats(4.5, 5.1, 4.8);
            var battery = new BatteryReading(false, -9.4);
            var speed = Speed(11.2, writtenMiB: 300);
            var dip = s.AddInterval(processor, battery, speed);
            Assert.Null(dip);
            var line = DarkPowerReport.Line(DarkPowerReport.Limit(5, null, new LimitWrite(5, 5, 5, 5, 1, 1, 1)), processor, battery,
                Downloads(), speed, s, dip, TimeSpan.FromSeconds(135));
            // 168 MB in 15 s: 4.8 W × 15 s = 0.02 Wh over 0.164 GB.
            Assert.Equal("[Sleep] power: limit 5 W (written 5/5/5, accepted) · processor 4.8 W (4.5–5.1) · battery draw 9.4 W · "
                + "downloads 11.2 MB/s (steam download bytes, 94% of before dark), written 20.0 MB/s, 38% · "
                + "0.12 Wh/GB by processor, 0.24 Wh/GB by battery · dark 2 min 15 s", line);
        }

        [Fact]
        public void UnknownsAreSaidPlainly()
        {
            var s = new DarkPowerSummary();
            var speed = new IntervalSpeed(0, TimeSpan.FromSeconds(15), "nothing measured", null, false);
            s.AddInterval(new WattStats(), null, speed);
            var line = DarkPowerReport.Line(DarkPowerReport.Limit(null, null, null), new WattStats(), null, DownloadSnapshot.None, speed, s, null, TimeSpan.FromSeconds(15));
            Assert.Equal("[Sleep] power: limit not set by Scarlett · processor unknown · battery unknown · downloads none · dark 15 s", line);
        }

        [Fact]
        public void EpicShowsItsOwnRawAndDecompressedSpeeds()
        {
            var d = new DownloadSnapshot(1, 0, 0, Array.Empty<JobSample>(), (10.5 * MiB, 24.8 * MiB, 24.1 * MiB));
            var line = DarkPowerReport.Line("limit 5 W", Stats(5), null, d, Speed(10.4, measure: "epic download bytes", writtenMiB: 372), new DarkPowerSummary(), null, TimeSpan.FromSeconds(15));
            Assert.Equal("[Sleep] power: limit 5 W · processor 5.0 W (5.0–5.0) · battery unknown · downloads 10.4 MB/s (epic download bytes), written 24.8 MB/s, 0 KB done · "
                + "epic raw 10.5 / decompressed 24.8 / disk write 24.1 MB/s · dark 15 s", line);
        }

        [Fact]
        public void ARejectedLimitAndItsFallback()
        {
            Assert.Equal("limit 7 W (4 W rejected, written 7/7/7, accepted)",
                DarkPowerReport.Limit(7, 4, new LimitWrite(7, 7, 7, 7, 1, 1, 1)));
            // A write for another limit (still queued from before) isn't shown against this one.
            Assert.Equal("limit 7 W (4 W rejected)", DarkPowerReport.Limit(7, 4, new LimitWrite(4, 4, 4, 4, 0, 0, 0)));
            Assert.Equal("limit 7 W", DarkPowerReport.Limit(7, null, null));
        }

        [Fact]
        public void PluggedInTheDrawCantBeKnown()
        {
            Assert.Equal("plugged in (charging 12.0 W), device draw unknown", DarkPowerReport.Battery(new BatteryReading(true, 12)));
            Assert.Equal("plugged in, device draw unknown", DarkPowerReport.Battery(new BatteryReading(true, 0)));
            Assert.Equal("plugged in, device draw unknown", DarkPowerReport.Battery(new BatteryReading(true, null)));
            Assert.Null(new BatteryReading(true, -3).DrawWatts);
            Assert.Equal("on battery, draw unknown", DarkPowerReport.Battery(new BatteryReading(false, null)));
            Assert.Equal("battery unknown", DarkPowerReport.Battery(new BatteryReading(null, -5)));
        }

        [Fact]
        public void BeforeDark()
        {
            Assert.Equal("[Sleep] power: speed before dark: 11.9 MB/s (steam download bytes) over 12 s at 15 W",
                DarkPowerReport.BeforeDark(Speed(11.9, 12), 15));
            Assert.Equal("[Sleep] power: speed before dark: 10.0 MB/s (epic download bytes) over 12 s at the normal limit (not set by Scarlett), written 25.0 MB/s",
                DarkPowerReport.BeforeDark(Speed(10, 12, "epic download bytes", 300), -1));
            Assert.Equal("[Sleep] power: speed before dark: unknown (not measured long enough) at 15 W", DarkPowerReport.BeforeDark(null, 15));
        }

        [Theory]
        [InlineData(0, "0 s")]
        [InlineData(45, "45 s")]
        [InlineData(60, "1 min 0 s")]
        [InlineData(3 * 3600 + 125, "3 h 2 min")]
        public void Durations(int seconds, string expected) =>
            Assert.Equal(expected, DarkPowerReport.Duration(TimeSpan.FromSeconds(seconds)));

        [Fact]
        public void SpeedComesFromEachJobsCounterAcrossJobsThatComeAndGo()
        {
            object a = new(), b = new();
            var meter = new DownloadMeter();
            var t = TimeSpan.FromSeconds(10);
            JobSample Job(object job, long bytes, string kind = "xbox download bytes") => new(job, kind, bytes, 999, null, true);
            meter.Update(new[] { Job(a, 100) }, TimeSpan.Zero);                // baseline: what was done before
            var first = meter.Update(new[] { Job(a, 300), Job(b, 0) }, t);     // b starts
            Assert.Equal(200, first.Bytes);
            Assert.Equal(20, first.BytesPerSecond);
            Assert.Equal("xbox download bytes", first.Measure);
            Assert.Equal(50, meter.Update(new[] { Job(b, 50) }, t).Bytes);    // a finished and left the queue
            Assert.Equal(0, meter.Update(new[] { Job(b, 20) }, t).Bytes);     // b restarted: nothing taken off
            Assert.Equal(50, meter.Update(new[] { Job(b, 70) }, t).Bytes);
            // Steam switching from its remote figures to disk writes: a new counter, not a jump.
            var switched = meter.Update(new[] { Job(b, 5000, "steam disk writes") }, t);
            Assert.Equal(0, switched.Bytes);
            Assert.Equal("steam disk writes", switched.Measure);
        }

        [Fact]
        public void WithoutACounterTheJobsOwnRateIsUsedAndSaid()
        {
            object a = new(), b = new();
            var meter = new DownloadMeter();
            var jobs = new[] { new JobSample(a, null, null, 1000, null, true), new JobSample(b, "xbox download bytes", 0, 0, null, true) };
            meter.Update(jobs, TimeSpan.Zero);
            jobs[1] = jobs[1] with { Bytes = 5000 };
            var speed = meter.Update(jobs, TimeSpan.FromSeconds(10));
            Assert.Equal(10_000 + 5000, speed.Bytes);
            Assert.Equal("job rate + xbox download bytes", speed.Measure);
            // A job that isn't downloading adds nothing at its stale rate.
            Assert.Equal(0, meter.Update(new[] { new JobSample(a, null, null, 1000, null, false) }, TimeSpan.FromSeconds(10)).Bytes);
        }

        [Fact]
        public void WrittenBytesAreMeasuredWhereTheStoreGivesThem()
        {
            object a = new();
            var meter = new DownloadMeter();
            meter.Update(new[] { new JobSample(a, "epic download bytes", 100, 0, 1000, true) }, TimeSpan.Zero);
            var speed = meter.Update(new[] { new JobSample(a, "epic download bytes", 600, 0, 3000, true) }, TimeSpan.FromSeconds(10));
            Assert.Equal(500, speed.Bytes);
            Assert.Equal(2000, speed.Written);
            Assert.Equal(200, speed.WrittenPerSecond);
            Assert.Null(meter.Update(new[] { new JobSample(a, "epic download bytes", 600, 0, null, true) }, TimeSpan.FromSeconds(10)).Written);
        }

        [Fact]
        public void ADipIsMarkedAgainstTheRunningAverage()
        {
            var s = new DarkPowerSummary();
            Assert.Null(s.AddInterval(Stats(5), null, Speed(10)));
            Assert.Null(s.AddInterval(Stats(5), null, Speed(2)));        // under 30 s of history: no judgement yet
            Assert.Null(s.AddInterval(Stats(5), null, Speed(6)));        // 6 is 100% of the 6 MB/s average
            var dip = s.AddInterval(Stats(5), null, Speed(3));           // 3 of 6: 50%
            Assert.Equal((50.0, 6.0 * MiB), (Math.Round(dip!.Value.Percent, 6), Math.Round(dip.Value.AverageBytesPerSecond, 3)));
            Assert.Equal(1, s.Dips);
            Assert.Equal("dip 50% of the 6.0 MB/s average so far",
                DarkPowerReport.Line("l", Stats(5), null, Downloads(), Speed(3), s, dip, TimeSpan.Zero).Split(" · ")[^1]);
            // Not while nothing is downloading (installing, waiting for a game).
            Assert.Null(s.AddInterval(Stats(5), null, Speed(0) with { Downloading = false }));
        }

        [Fact]
        public void TheSummaryComparesRuns()
        {
            var s = new DarkPowerSummary { Before = Speed(12.5, 12), BeforeWatts = 15 };
            s.AddInterval(Stats(4.5, 5.1, 4.8), new BatteryReading(false, -9.0), Speed(10, 30, writtenMiB: 600));
            s.AddInterval(Stats(5.2), new BatteryReading(true, 10.0), Speed(10, 30, writtenMiB: 600));
            s.AddInterval(Stats(5.0), new BatteryReading(false, -10.0), Speed(10, 30, writtenMiB: 600));
            // 900 MB in 90 s. Processor: 4.8, 5.2, 5.0 W × 30 s each = 0.125 Wh over 0.879 GB; samples average 4.92 W.
            // Battery: 9 and 10 W × 30 s = 0.158 Wh over the 600 MB downloaded on battery.
            var line = DarkPowerReport.Summary("limit 5 W", s, TimeSpan.FromSeconds(90));
            Assert.Equal("[Sleep] power: summary · limit 5 W · dark 1 min 30 s · 900.0 MB downloaded, 1.8 GB written · "
                + "10.0 MB/s average (80% of 12.5 MB/s before dark at 15 W) · processor 4.9 W average · "
                + "battery draw 9.5 W average (2 of 3 readings) · 0.14 Wh/GB by processor · 0.27 Wh/GB by battery · 0 dips", line);
        }

        [Fact]
        public void ASummaryPluggedInThroughout()
        {
            var s = new DarkPowerSummary();
            s.AddInterval(new WattStats(), new BatteryReading(true, 5), new IntervalSpeed(0, TimeSpan.FromSeconds(5), "nothing measured", null, false));
            Assert.Equal("[Sleep] power: summary · limit 5 W · dark 5 s · 0 KB downloaded · 0.0 MB/s average (no speed before dark) · processor unknown · "
                + "plugged in throughout, device draw unknown · Wh/GB by processor unknown · Wh/GB by battery unknown · 0 dips",
                DarkPowerReport.Summary("limit 5 W", s, TimeSpan.FromSeconds(5)));
        }
    }

    public sealed class LegendaryStatusTests
    {
        private const double MiB = 1024 * 1024;

        [Fact]
        public void ReadsDownloadedAndWrittenTotals()
        {
            Assert.True(LegendaryStatus.TryTotals("[DLManager] INFO:  - Downloaded: 812.40 MiB, Written: 1650.12 MiB", out long downloaded, out long written));
            Assert.InRange(downloaded, 812.40 * MiB - 1, 812.40 * MiB + 1);
            Assert.InRange(written, 1650.12 * MiB - 1, 1650.12 * MiB + 1);
            Assert.False(LegendaryStatus.TryTotals("[cli] INFO: Download size: 15.20 GiB (Compression savings: 40.1%)", out _, out _));
        }

        [Fact]
        public void ReadsRawDecompressedAndDiskSpeeds()
        {
            Assert.True(LegendaryStatus.TryNetwork("[DLManager] INFO:  + Download\t- 10.52 MiB/s (raw) / 24.80 MiB/s (decompressed)", out double raw, out double decompressed));
            Assert.Equal(10.52 * MiB, raw, 3);
            Assert.Equal(24.80 * MiB, decompressed, 3);
            Assert.True(LegendaryStatus.TryDiskWrite("[DLManager] INFO:  + Disk\t- 24.10 MiB/s (write) / 0.00 MiB/s (read)", out double write));
            Assert.Equal(24.10 * MiB, write, 3);
            Assert.False(LegendaryStatus.TryNetwork("[DLManager] INFO: = Progress: 12.34% (123/1000), Running for 00:01:00, ETA: 00:05:00", out _, out _));
        }
    }
}
