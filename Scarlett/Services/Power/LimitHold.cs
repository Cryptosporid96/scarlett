using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>What a power reading measures: the APU alone (Windows' energy meter) or the whole device (the battery sensor).</summary>
    internal enum DrawKind { Apu, Device }

    /// <summary>One look at the power draw, every couple of seconds.</summary>
    /// <param name="At">When it was taken.</param>
    /// <param name="Limit">The limit Scarlett has written and keeps writing (W).</param>
    /// <param name="LimitSince">When that limit (or the mode or power source with it) was last changed.</param>
    /// <param name="Eligible">
    /// Whether this moment can say anything: Scarlett controls power (an Ally or a Legion Go), a game is in front, no
    /// override (download mode) and no mode switch under way. Anything else starts the watch over.
    /// </param>
    /// <param name="Apu">The APU's power (W), when Windows' energy meter has it.</param>
    /// <param name="Device">The whole device's draw (W) from the battery sensor, on battery only (plugged in, the charger supplies part).</param>
    internal readonly record struct DrawSample(DateTime At, int Limit, DateTime LimitSince, bool Eligible, double? Apu, double? Device);

    /// <summary>A verdict over a full window: the limit is held, or what was drawn instead.</summary>
    internal readonly record struct LimitVerdict(bool Holding, int Limit, DrawKind Kind, double Average, int Samples);

    /// <summary>
    /// Whether the power limit Scarlett writes is really held (Callum's X20 drew about 39 W on a 13 W limit). Watches the
    /// draw over a <see cref="Window"/> and gives a verdict only when every sample in it could tell: a game in front, a
    /// reading (the APU's, plugged in or not; the whole device's on battery), the limit unchanged and settled for <see cref="Settle"/> (a mode switch, its plan and the first writes take
    /// a few seconds), and the same kind of reading throughout. The limit's boosts equal the sustained limit (Allys, Legion Go),
    /// so there is no boost window above it; short spikes are allowed by asking for most samples
    /// (<see cref="OverShare"/>) and the average to be over the limit by a margin: <see cref="ApuMargin"/> for the APU,
    /// <see cref="DeviceMargin"/> for the whole device (screen, memory, storage, fan and radios on top of the APU).
    /// Free of Windows calls so it can be tested; PowerService feeds it.
    /// </summary>
    internal sealed class LimitHold
    {
        internal static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
        internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(20);
        internal const double ApuMargin = 6, DeviceMargin = 15, OverShare = 0.8;
        /// <summary>A window needs at least this many samples (one every 2 s gives 15).</summary>
        internal const int MinSamples = 10;

        private readonly List<(DateTime At, double Watts)> _samples = new();
        private int _limit;
        private DrawKind? _kind;

        /// <summary>
        /// Take a sample. Returns a verdict once a full window of samples that can tell is in: holding, or not (then the
        /// window starts over, so the next verdict is about the next 30 s). Null while the window fills, or when the sample
        /// can't tell (and the watch starts over).
        /// </summary>
        internal LimitVerdict? Add(DrawSample sample)
        {
            var kind = sample.Apu != null ? DrawKind.Apu : sample.Device != null ? DrawKind.Device : (DrawKind?)null;
            if (!sample.Eligible || sample.Limit <= 0 || kind == null || sample.At - sample.LimitSince < Settle)
            {
                Reset();
                return null;
            }
            if (sample.Limit != _limit || kind != _kind) Reset();
            _limit = sample.Limit;
            _kind = kind;
            _samples.Add((sample.At, kind == DrawKind.Apu ? sample.Apu!.Value : sample.Device!.Value));
            _samples.RemoveAll(s => sample.At - s.At > Window);
            if (_samples.Count < MinSamples || sample.At - _samples[0].At < Window - TimeSpan.FromSeconds(3)) return null;

            double threshold = _limit + (kind == DrawKind.Apu ? ApuMargin : DeviceMargin);
            double average = _samples.Average(s => s.Watts);
            int over = _samples.Count(s => s.Watts > threshold);
            var verdict = new LimitVerdict(!(average > threshold && over >= OverShare * _samples.Count), _limit, kind.Value,
                Math.Round(average, 1), _samples.Count);
            _samples.Clear();
            return verdict;
        }

        internal void Reset()
        {
            _samples.Clear();
            _kind = null;
            _limit = 0;
        }
    }
}
