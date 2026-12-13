using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The power limit while download mode is dark. Lower than Scarlett's standard floor (PowerService.StandardMinWatts, 7 W):
    /// measured at 7 W the download uses everything the limit allows, so this is where lower limits get tried. Only the
    /// dark override goes this low, and only on the Ally backend. A developer file in LocalState can pick another value.
    /// </summary>
    internal static class DarkLimit
    {
        // 7 W: measured on the ROG Xbox Ally X (2026-12-05), a download in the dark draws about 4.1 W at the processor
        // whether the limit is 3 or 7 (the firmware accepts 3 but doesn't hold it there) at the same speed, so a lower
        // limit saves nothing; it only makes the panel switch slower (17.6 s at 3 W, 4.9 s at 7 W) and could throttle
        // a faster or more compressed download.
        public const int Default = 7, Lowest = 3, Highest = 7;
        /// <summary>Read each time download mode goes dark and left in place (unlike dev-steam-remote).</summary>
        public const string FileName = "dev-dark-watts";

        /// <summary>
        /// The watts to use from the file's text (null: no file) or the error reading it, with a log line saying what was
        /// found and what is used. Anything but a whole number from <see cref="Lowest"/> to <see cref="Highest"/> is the default.
        /// </summary>
        public static (int Watts, string Log) Choose(string? text, string? readError = null)
        {
            if (readError != null) return (Default, $"{FileName} unreadable ({readError}): using {Default} W");
            if (text == null) return (Default, $"no {FileName} file: using {Default} W");
            var value = text.Trim();
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int watts) && watts is >= Lowest and <= Highest)
                return (watts, $"{FileName} says {watts}: using {watts} W");
            string shown = value.Length > 20 ? value[..20] + "…" : value;
            return (Default, $"{FileName} holds '{shown}', not a whole number of watts from {Lowest} to {Highest}: using {Default} W");
        }
    }

    /// <summary>
    /// One write of the three limits and what the firmware answered to each (1 is accepted; null: no answer, the call
    /// itself failed). The firmware has no read-back for these limits, so this is all that is known about what it took.
    /// </summary>
    internal sealed record LimitWrite(int Asked, int Sustained, int SlowBoost, int FastBoost, int? SustainedAnswer, int? SlowBoostAnswer, int? FastBoostAnswer)
    {
        public bool Accepted => SustainedAnswer == 1 && SlowBoostAnswer == 1 && FastBoostAnswer == 1;

        /// <summary>"written 5/5/5, accepted" or "written 5/5/5, firmware answered 1/0/none".</summary>
        public string Describe()
        {
            static string A(int? answer) => answer?.ToString(CultureInfo.InvariantCulture) ?? "none";
            string written = $"written {Sustained}/{SlowBoost}/{FastBoost}";
            return Accepted ? written + ", accepted" : $"{written}, firmware answered {A(SustainedAnswer)}/{A(SlowBoostAnswer)}/{A(FastBoostAnswer)}";
        }
    }

    /// <summary>Average, lowest and highest of a run of watt samples.</summary>
    internal sealed class WattStats
    {
        public int Count { get; private set; }
        public double Sum { get; private set; }
        public double Min { get; private set; } = double.PositiveInfinity;
        public double Max { get; private set; } = double.NegativeInfinity;
        public double? Average => Count > 0 ? Sum / Count : null;

        public void Add(double watts)
        {
            Count++;
            Sum += watts;
            Min = Math.Min(Min, watts);
            Max = Math.Max(Max, watts);
        }

        public void Add(WattStats other)
        {
            if (other.Count == 0) return;
            Count += other.Count;
            Sum += other.Sum;
            Min = Math.Min(Min, other.Min);
            Max = Math.Max(Max, other.Max);
        }
    }

    /// <summary>
    /// The battery at one moment. <paramref name="RateWatts"/>: negative while discharging (the whole device's draw),
    /// positive while charging, null when the battery doesn't say. Plugged null: unknown.
    /// </summary>
    internal readonly record struct BatteryReading(bool? Plugged, double? RateWatts)
    {
        /// <summary>The whole device's draw, known only on battery.</summary>
        public double? DrawWatts => Plugged == false && RateWatts is double r && r < 0 ? -r : null;
    }

    /// <summary>
    /// One job at one moment. <paramref name="Bytes"/>: the counter its speed is measured by, of <paramref name="Kind"/>
    /// (null: none, its own <paramref name="Rate"/> is used while it downloads). <paramref name="Written"/>: decompressed
    /// bytes on disk, where the store reports them apart.
    /// </summary>
    internal readonly record struct JobSample(object Job, string? Kind, long? Bytes, double Rate, long? Written, bool Downloading);

    /// <summary>The downloads at one moment, taken on the UI thread (which owns the job list).</summary>
    internal sealed record DownloadSnapshot(int Active, long BytesDone, long BytesTotal, IReadOnlyList<JobSample> Jobs,
        (double Raw, double Decompressed, double DiskWrite)? EpicRates = null)
    {
        public static readonly DownloadSnapshot None = new(0, 0, 0, Array.Empty<JobSample>());
    }

    /// <summary>What the downloads did over one interval, measured from the change in their counters.</summary>
    internal readonly record struct IntervalSpeed(long Bytes, TimeSpan Elapsed, string Measure, long? Written, bool Downloading)
    {
        public double BytesPerSecond => Elapsed.TotalSeconds > 0 ? Bytes / Elapsed.TotalSeconds : 0;
        public double? WrittenPerSecond => Written is long w && Elapsed.TotalSeconds > 0 ? w / Elapsed.TotalSeconds : null;
    }

    /// <summary>
    /// Measures download speed from the change in each job's own byte counter between snapshots, rather than from the
    /// jobs' rates (smoothed differently per store, and 0 for some). Jobs leave the queue when they finish, so each job's
    /// growth is added up separately. A counter going backwards (a restart, the next package of a bundle) or switching
    /// kind (Steam between its remote figures and disk writes) starts over from there. A job without a counter that is
    /// downloading counts at its own rate, and the measure says so.
    /// </summary>
    internal sealed class DownloadMeter
    {
        private readonly Dictionary<object, (string? Kind, long? Bytes, long? Written)> _last = new(ReferenceEqualityComparer.Instance);

        public IntervalSpeed Update(IReadOnlyList<JobSample> jobs, TimeSpan elapsed)
        {
            long bytes = 0, written = 0;
            bool writtenKnown = false, downloading = false;
            var measures = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var job in jobs)
            {
                downloading |= job.Downloading;
                bool seen = _last.TryGetValue(job.Job, out var before);
                bool sameKind = seen && before.Kind == job.Kind;
                if (job.Bytes is long now)
                {
                    measures.Add(job.Kind ?? "bytes done");
                    if (sameKind && before.Bytes is long then && now > then) bytes += now - then;
                }
                else if (job.Downloading && job.Rate > 0)
                {
                    measures.Add("job rate");
                    bytes += (long)(job.Rate * Math.Max(0, elapsed.TotalSeconds));
                }
                if (job.Written is long w && sameKind && before.Written is long wasWritten)
                {
                    writtenKnown = true;
                    if (w > wasWritten) written += w - wasWritten;
                }
                _last[job.Job] = (job.Kind, job.Bytes, job.Written);
            }
            return new(bytes, elapsed, measures.Count == 0 ? "nothing measured" : string.Join(" + ", measures), writtenKnown ? written : null, downloading);
        }
    }

    /// <summary>
    /// Everything the summary at the end of a dark period needs, and the running figures each line shows. Energy per
    /// amount downloaded is what compares limits: a lower limit that slows the download can cost more in total, since
    /// the device stays awake longer. Updated on the UI thread.
    /// </summary>
    internal sealed class DarkPowerSummary
    {
        /// <summary>An interval below this share of the running average is marked as a dip (logging only).</summary>
        public const double DipShare = 0.6;
        /// <summary>Energy per amount downloaded is shown only once this much was downloaded.</summary>
        public const long EnoughBytes = 64L * 1024 * 1024;
        private const double GB = 1024.0 * 1024 * 1024;

        public WattStats Processor { get; } = new();
        /// <summary>Battery draw, only from readings taken on battery.</summary>
        public WattStats Battery { get; } = new();
        public int Readings { get; private set; }
        public int PluggedReadings { get; private set; }
        public DownloadMeter Meter { get; } = new();
        /// <summary>The speed just before going dark, at the normal limit (<see cref="BeforeWatts"/>, 0 or less: not set by Scarlett).</summary>
        public IntervalSpeed? Before { get; set; }
        public int BeforeWatts { get; set; }
        public long Bytes { get; private set; }
        public long? Written { get; private set; }
        public TimeSpan Measured { get; private set; }
        public int Dips { get; private set; }
        private double _processorWh, _batteryWh;
        private long _processorBytes, _batteryBytes;

        public double? AverageBytesPerSecond => Measured.TotalSeconds > 0 ? Bytes / Measured.TotalSeconds : null;
        /// <summary>Processor energy (average watts × time) per GB, over the intervals where the processor was read.</summary>
        public double? ProcessorWhPerGB => _processorBytes >= EnoughBytes ? _processorWh / (_processorBytes / GB) : null;
        /// <summary>Whole-device energy from the battery's discharge rate per GB, over the intervals read on battery.</summary>
        public double? BatteryWhPerGB => _batteryBytes >= EnoughBytes ? _batteryWh / (_batteryBytes / GB) : null;
        /// <summary>A speed as a percentage of the one before dark, when that is known.</summary>
        public double? PercentOfBefore(double bytesPerSecond) =>
            Before is { BytesPerSecond: > 0 } b ? 100 * bytesPerSecond / b.BytesPerSecond : null;

        /// <summary>
        /// Add one interval. Returns the dip, if this interval's speed fell below <see cref="DipShare"/> of the average so
        /// far (needs 30 s of history, and a job still downloading): its percentage of that average, and the average.
        /// </summary>
        public (double Percent, double AverageBytesPerSecond)? AddInterval(WattStats processor, BatteryReading? battery, IntervalSpeed speed)
        {
            (double, double)? dip = null;
            if (Measured >= TimeSpan.FromSeconds(30) && Bytes > 0 && speed.Downloading && speed.Elapsed >= TimeSpan.FromSeconds(10)
                && AverageBytesPerSecond is double average && speed.BytesPerSecond < DipShare * average)
            {
                dip = (100 * speed.BytesPerSecond / average, average);
                Dips++;
            }
            Processor.Add(processor);
            if (battery is { } b)
            {
                Readings++;
                if (b.Plugged == true) PluggedReadings++;
                if (b.DrawWatts is double draw) Battery.Add(draw);
            }
            Bytes += speed.Bytes;
            if (speed.Written is long w) Written = (Written ?? 0) + w;
            Measured += speed.Elapsed;
            double hours = speed.Elapsed.TotalHours;
            if (processor.Average is double p) { _processorWh += p * hours; _processorBytes += speed.Bytes; }
            if (battery?.DrawWatts is double d) { _batteryWh += d * hours; _batteryBytes += speed.Bytes; }
            return dip;
        }
    }

    /// <summary>The "[Sleep] power:" lines written while download mode is dark, one every interval and a summary at the end.</summary>
    internal static class DarkPowerReport
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const double MB = 1024 * 1024;

        /// <summary>"limit 5 W (written 5/5/5, accepted)", "limit 7 W (5 W rejected, written 7/7/7, accepted)", "limit not set by Scarlett".</summary>
        public static string Limit(int? watts, int? rejected, LimitWrite? write)
        {
            if (watts is not int w) return "limit not set by Scarlett";
            var notes = new List<string>();
            if (rejected is int r) notes.Add($"{r} W rejected");
            if (write != null && write.Asked == w) notes.Add(write.Describe());
            return notes.Count == 0 ? $"limit {w} W" : $"limit {w} W ({string.Join(", ", notes)})";
        }

        /// <summary>"processor 4.8 W (4.5–5.1)", or "processor unknown" without samples.</summary>
        public static string Processor(WattStats stats) =>
            stats.Average is double avg ? $"processor {W(avg)} W ({W(stats.Min)}–{W(stats.Max)})" : "processor unknown";

        /// <summary>"battery draw 9.4 W" on battery; plugged in the device's draw can't be known, and the line says so.</summary>
        public static string Battery(BatteryReading? reading)
        {
            if (reading is not { } b || b.Plugged == null) return "battery unknown";
            if (b.Plugged == true)
                return b.RateWatts is double c && c > 0 ? $"plugged in (charging {W(c)} W), device draw unknown" : "plugged in, device draw unknown";
            return b.DrawWatts is double d ? $"battery draw {W(d)} W" : "on battery, draw unknown";
        }

        /// <summary>
        /// "downloads 11.2 MB/s (steam download bytes, 94% of before dark), written 20.3 MB/s, 38%": the interval's speed,
        /// what it was measured by, the share of the speed before dark, decompressed bytes where known, and progress.
        /// </summary>
        public static string Downloads(DownloadSnapshot d, IntervalSpeed speed, double? percentOfBefore)
        {
            if (d.Active == 0 && speed.Bytes == 0) return "downloads none";
            string text = $"downloads {W(speed.BytesPerSecond / MB)} MB/s ({speed.Measure}"
                + (percentOfBefore is double p ? $", {p.ToString("0", Inv)}% of before dark)" : ")");
            if (speed.WrittenPerSecond is double written) text += $", written {W(written / MB)} MB/s";
            if (d.BytesTotal > 0) text += $", {(int)Math.Floor(100.0 * Math.Min(d.BytesDone, d.BytesTotal) / d.BytesTotal)}%";
            else if (d.Active > 0) text += $", {Bytes(d.BytesDone)} done";
            return text;
        }

        /// <summary>Legendary's own figures: "epic raw 10.5 / decompressed 24.8 / disk write 24.1 MB/s".</summary>
        public static string? EpicRates((double Raw, double Decompressed, double DiskWrite)? rates) =>
            rates is { } r ? $"epic raw {W(r.Raw / MB)} / decompressed {W(r.Decompressed / MB)} / disk write {W(r.DiskWrite / MB)} MB/s" : null;

        /// <summary>"1.62 Wh/GB by processor, 3.10 Wh/GB by battery", only what is known; null before enough was downloaded.</summary>
        public static string? Energy(DarkPowerSummary s)
        {
            var parts = new List<string>();
            if (s.ProcessorWhPerGB is double p) parts.Add($"{p.ToString("0.00", Inv)} Wh/GB by processor");
            if (s.BatteryWhPerGB is double b) parts.Add($"{b.ToString("0.00", Inv)} Wh/GB by battery");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        /// <summary>One interval's line. <paramref name="s"/> already includes this interval.</summary>
        public static string Line(string limit, WattStats processor, BatteryReading? battery, DownloadSnapshot downloads, IntervalSpeed speed,
            DarkPowerSummary s, (double Percent, double AverageBytesPerSecond)? dip, TimeSpan dark)
        {
            var parts = new List<string> { limit, Processor(processor), Battery(battery), Downloads(downloads, speed, s.PercentOfBefore(speed.BytesPerSecond)) };
            if (EpicRates(downloads.EpicRates) is string epic) parts.Add(epic);
            if (Energy(s) is string energy) parts.Add(energy);
            parts.Add($"dark {Duration(dark)}");
            if (dip is { } d) parts.Add($"dip {d.Percent.ToString("0", Inv)}% of the {W(d.AverageBytesPerSecond / MB)} MB/s average so far");
            return "[Sleep] power: " + string.Join(" · ", parts);
        }

        /// <summary>Once, on going dark: the speed at the normal limit, to compare the dark intervals with.</summary>
        public static string BeforeDark(IntervalSpeed? before, int watts)
        {
            string limit = watts > 0 ? $"{watts} W" : "the normal limit (not set by Scarlett)";
            if (before is not { } b) return $"[Sleep] power: speed before dark: unknown (not measured long enough) at {limit}";
            return $"[Sleep] power: speed before dark: {W(b.BytesPerSecond / MB)} MB/s ({b.Measure}) over {b.Elapsed.TotalSeconds.ToString("0", Inv)} s at {limit}"
                + (b.WrittenPerSecond is double w ? $", written {W(w / MB)} MB/s" : "");
        }

        /// <summary>
        /// The line when dark mode ends, made to be set next to another run's: the limit, time dark, what was downloaded,
        /// average speed against the speed before dark, average processor and battery watts, energy per GB both ways, dips.
        /// </summary>
        public static string Summary(string limit, DarkPowerSummary s, TimeSpan dark)
        {
            string downloaded = $"{Bytes(s.Bytes)} downloaded" + (s.Written is long w ? $", {Bytes(w)} written" : "");
            double average = s.AverageBytesPerSecond ?? 0;
            string speed = $"{W(average / MB)} MB/s average" + (s.Before is { } b && s.PercentOfBefore(average) is double p
                ? $" ({p.ToString("0", Inv)}% of {W(b.BytesPerSecond / MB)} MB/s before dark at {(s.BeforeWatts > 0 ? s.BeforeWatts + " W" : "the normal limit")})"
                : " (no speed before dark)");
            string processor = s.Processor.Average is double pw ? $"processor {W(pw)} W average" : "processor unknown";
            string battery = s.Battery.Average is double bw ? $"battery draw {W(bw)} W average ({s.Battery.Count} of {s.Readings} readings)"
                : s.Readings == 0 ? "battery not read"
                : s.PluggedReadings == s.Readings ? "plugged in throughout, device draw unknown"
                : "battery draw unknown";
            string byProcessor = s.ProcessorWhPerGB is double pe ? $"{pe.ToString("0.00", Inv)} Wh/GB by processor" : "Wh/GB by processor unknown";
            string byBattery = s.BatteryWhPerGB is double be ? $"{be.ToString("0.00", Inv)} Wh/GB by battery" : "Wh/GB by battery unknown";
            return $"[Sleep] power: summary · {limit} · dark {Duration(dark)} · {downloaded} · {speed} · {processor} · {battery} · {byProcessor} · {byBattery} · {s.Dips} dip{(s.Dips == 1 ? "" : "s")}";
        }

        /// <summary>"45 s", "2 min 15 s", "1 h 3 min".</summary>
        public static string Duration(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes} min";
            if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes} min {t.Seconds} s";
            return $"{t.Seconds} s";
        }

        /// <summary>"512 KB", "38.5 MB", "1.2 GB".</summary>
        public static string Bytes(long bytes)
        {
            if (bytes >= 1024 * MB) return $"{W(bytes / (1024 * MB))} GB";
            if (bytes >= MB) return $"{W(bytes / MB)} MB";
            return $"{(bytes / 1024).ToString(Inv)} KB";
        }

        private static string W(double value) => value.ToString("0.0", Inv);
    }
}
