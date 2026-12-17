using Microsoft.Win32;
using Scarlett.Services.Devices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Power control on the Legion Go models: put Lenovo's firmware in its Custom mode (in any other mode it ignores
    /// written limits), then write the limits, all equal so the setting is what the handheld draws. Giving power back
    /// means leaving Custom mode. The write discipline is GoPilot's (https://github.com/dlavia/GoPilot,
    /// src/GoSPanel.Service/LenovoWmi.cs SetTdp): Custom mode first, the limits in the order that never has a lower one
    /// above a higher one, then read back; it runs in the helper (LegionScripts.HelperScript) or, where Windows allows
    /// Scarlett to call the firmware itself, in LegionDirect. Lenovo's own modes and the firmware's range come from its
    /// capability table when it can be read, and from <see cref="LegionModel"/> otherwise.
    /// Calls go through <see cref="LegionLink"/>; with an older Scarlett's one-shot helper (LegionLinkKind.OldHelper),
    /// still only the limit and Lenovo's modes, one PowerShell start each, as before.
    /// The fan and the charge limit are <see cref="LegionFirmware"/>'s; this class tells it when Custom mode is back.
    /// Every limit runs in Custom, the power levels' too (<see cref="LegionPowerLevels"/>): Lenovo's own modes let the APU
    /// boost well past their sustained limit (a Go 2's Quiet: 7 W sustained, 15 W slow and 20 W fast boost), so a level
    /// there didn't draw what it said. The power button's light shows Lenovo's purple in Custom; its colour can't be set
    /// any other way (a Go 2 takes only on or off for it).
    /// The read-back decides whether a limit is in force (<see cref="LegionLimitRecovery"/>): a Go 2's firmware was seen,
    /// after a resume from hibernate, to keep reporting Custom mode while dropping every limit written. A limit that
    /// doesn't read back is written again, then Custom mode is left for one of Lenovo's modes and entered again; if the
    /// firmware still doesn't take it, Lenovo's mode nearest at or below the limit stays in force, the player is told
    /// (<see cref="PowerService.LimitNotApplied"/>), and it is tried again some minutes later or when something changes.
    /// The firmware's range is read again before a read-back is judged, at each 5-point battery step and after a wake: a
    /// Go 2 at about 20 % battery read 25 / 25 / 30 W for every limit. A limit outside the range as it is now is held at
    /// its nearest edge, and the Power card says so (a restriction, not a fault: no recovery, no mode change).
    /// Experimental: checked read-only on a Go 2, no write made by the author on any Legion Go.
    /// </summary>
    internal sealed class LegionPower : IPowerBackend
    {
        private readonly LegionModel _model;
        private int _newest;
        private int _requestId = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 100_000_000);
        private readonly int _maxWatts;
        /// <summary>
        /// The firmware's range for the sustained limit and its own modes, and the power source they were read on. The
        /// firmware states a different range on battery and plugged in (the Linux driver reads it again on every charger
        /// change: https://github.com/torvalds/linux/blob/master/drivers/platform/x86/lenovo/wmi-capdata.c), so it is read
        /// again whenever the source changes. Only touched on the firmware queue.
        /// </summary>
        private (uint Min, uint Max, uint Step)? _range;
        private PowerSource? _rangeSource;
        /// <summary>When the range was last read (firmware queue).</summary>
        private DateTime _rangeReadAt;
        /// <summary>A range held for a restricted limit is read again this long after the last read, at the next write.</summary>
        private static readonly TimeSpan RestrictedReread = TimeSpan.FromSeconds(60);
        /// <summary>
        /// The widest range the firmware has stated on each power source since Scarlett started: its usual one. A limit is
        /// called restricted only when the range as it is now holds it somewhere else than this one would, so a limit that
        /// is simply past the firmware's usual range (40 W asked where it allows 35) is fitted without a word, as before.
        /// Firmware queue.
        /// </summary>
        private readonly Dictionary<PowerSource, (uint Min, uint Max, uint Step)> _usualRange = new();
        /// <summary>The limit written is held lower or higher than asked, at the edge of the firmware's range.</summary>
        private volatile bool _restricted;
        /// <summary>The held limit a restriction was last said for (PowerService); 0: none.</summary>
        private volatile int _restrictedSaid;
        /// <summary>The battery level at the last write, to see a 5-point step (firmware queue).</summary>
        private int? _batterySeen;
        /// <summary>The device woke: the next write reads the firmware's range again (firmware queue).</summary>
        private bool _rereadNext;
        /// <summary>The limits Scarlett writes (its range narrowed by the firmware's), as the last read left it: read on any thread.</summary>
        private volatile Tuple<int, int>? _limitRange;
        /// <summary>The lowest limit (<see cref="Lowest"/>) that <see cref="_limitRange"/> was worked out with. Firmware queue only.</summary>
        private int _limitRangeLowest;
        private volatile (string Name, int Watts)[]? _firmwarePresets;
        /// <summary>Lenovo's mode before Scarlett switched to Custom: where giving power back returns to.</summary>
        private uint? _modeBefore;
        /// <summary>The limit last applied, to write it again when the firmware drops it. Null while power is given back.</summary>
        private volatile Target? _last;
        /// <summary>A limit as applied: its watts and power source.</summary>
        private sealed record Target(int Watts, PowerSource Source);
        /// <summary>A limit the helper didn't answer (starved, or gone): sent once more when it answers again.</summary>
        private readonly LegionUnconfirmedLimit _unconfirmed = new();
        /// <summary>Scarlett just took control: the fan choice made on this device is written again with the first limit.</summary>
        private volatile bool _fanAgain;
        /// <summary>Development preview on a PC that isn't a Legion Go: say what would be done, do nothing.</summary>
        private readonly bool _preview = LegionModel.PreviewProduct != null;
        /// <summary>Writes the limit and checks the firmware took it, recovering when it didn't. Used on the firmware queue.</summary>
        private readonly LegionLimitRecovery _recovery;
        /// <summary>The power source of the last limit written (firmware queue): a change may have cleared a refusal.</summary>
        private PowerSource? _sourceWritten;
        /// <summary>
        /// When a limit was last asked for (ticks, UTC), to tell a wake from the gap in the 15 s checks. Only Apply touches
        /// it, and Apply's one caller is PowerService.Tick on the UI thread; read and written with Interlocked all the same,
        /// so a call from elsewhere stays safe.
        /// </summary>
        private long _lastAsked;

        private static LegionPower? _instance;

        private LegionPower(LegionModel model)
        {
            _model = model;
            _maxWatts = model.MaxWatts;
            _instance = this;
            _recovery = new LegionLimitRecovery(LegionLink.Call, Thread.Sleep, () => DateTime.UtcNow, text => DebugLogger.Log("[Lenovo] " + text));
            LegionLink.FirmwareEvent += OnFirmwareEvent;
            LegionLink.HelperAnswering += OnHelperAnswering;
        }

        internal static LegionPower? Detect() => LegionModel.Current is { } model ? new LegionPower(model) : null;

        public string DeviceName => _model.Name;
        public string OemSoftware => "Legion Space";
        public int MaxWatts => _maxWatts;
        /// <summary>Lenovo's modes with the firmware's own sustained limit for each, once read; the model's table until then.</summary>
        public (string Name, int Watts)[] Presets => _firmwarePresets ?? _model.Presets;
        /// <summary>The lowest and highest limit Scarlett writes here: the model's range, narrowed by the firmware's once read.</summary>
        internal (int Min, int Max) LimitRange => _limitRange is { } range ? (range.Item1, range.Item2) : (LegionModel.MinWatts, _maxWatts);
        /// <summary>
        /// The lowest manual limit: below <see cref="LegionModel.MinWatts"/> only once the firmware's range on the power source
        /// in use has been read and goes lower (a Legion Go 2's can), never above it (writes are clamped to the firmware's).
        /// </summary>
        public int MinWatts => Math.Min(LegionModel.MinWatts, LimitRange.Min);

        /// <summary>
        /// The lowest limit that may be asked for: the model's own (<see cref="LegionModel.LowestWatts"/>) where the link to the
        /// firmware takes it, Scarlett's standard <see cref="LegionModel.MinWatts"/> through an older helper, which answers
        /// anything lower with "error bad request".
        /// </summary>
        private int Lowest => LegionLink.HelperAtLeast(LegionHelperProtocol.LowFloorVersion) ? _model.LowestWatts : LegionModel.MinWatts;
        /// <summary>
        /// The firmware keeps custom limits by itself; this catches what it dropped behind Scarlett's back (a mode change
        /// whose event was missed, sleep). Through the current helper or directly it is a cheap read.
        /// </summary>
        public TimeSpan Enforce => TimeSpan.FromSeconds(15);
        public bool Busy => false;

        /// <summary>
        /// The limit asked for is not what the chip runs at: the firmware doesn't take it, or a recovery is under way
        /// (<see cref="LegionLimitRecovery.Uncertain"/>).
        /// </summary>
        public bool LimitUncertain => !_preview && _recovery.Uncertain;

        /// <summary>
        /// A limit asked for is not in force until the helper has written it and read it back (about a second): a way of
        /// control (Dynamic, Battery life) waits for that before it judges the frame rate, then makes its next move, so
        /// its moves follow one another as fast as the firmware confirms them. Never for longer than
        /// <see cref="PendingAtMost"/> after the last request: a queue that stopped must not hold the way still for good.
        /// </summary>
        public bool WritePending =>
            Volatile.Read(ref _finished) != Volatile.Read(ref _newest)
            && Stopwatch.GetElapsedTime(Volatile.Read(ref _queuedAt)) < PendingAtMost;

        /// <summary>
        /// The last limit asked for was read back as written (or found in place by a check). Not from the moment another
        /// limit is asked for until its own read-back, whatever became of the write. True through the older helper, which
        /// gives no read-back to go by.
        /// </summary>
        /// <summary>The Go 2's write is in force about 0.9 s after the call and its frame rate moves over about 2 s more.</summary>
        public double FrameResponseSeconds => DynamicPower.DefaultResponseSeconds;

        public bool LimitConfirmed => _preview || !LegionLink.Ready || (_last is { } wanted && wanted == _readBack);

        // The limit a read-back last showed in the firmware, while it was still the one wanted (Write); null: none, or
        // the last write was not read back as written. A record, compared by value: the same limit asked for again at
        // a check stays confirmed.
        private volatile Target? _readBack;
        // A gap between two requests said the device slept, and nothing has been written since (1: yes).
        private int _woke;
        private static readonly TimeSpan PendingAtMost = TimeSpan.FromSeconds(5);
        private int _finished;
        private long _queuedAt;
        // How long the last changed limit took from the request to the helper's answer, as last logged (s; 0: never).
        private double _tookLogged;

        /// <summary>Scarlett controls the device, but the helper it needs is an older Scarlett's or missing: the handoff should run again.</summary>
        public bool HelperOutdated => !_preview && PowerService.ScarlettControl
            && (LegionLink.Kind is LegionLinkKind.OldHelper or LegionLinkKind.None || (LegionLink.Kind == LegionLinkKind.Helper && LegionLink.HelperBehind));

        private static string RequestPath
        {
            get
            {
                string folder;
                try { folder = Windows.Storage.ApplicationData.Current.LocalFolder.Path; }
                catch { folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scarlett"); }
                return Path.Combine(folder, LegionScripts.RequestFile);
            }
        }

        public string? Unavailable()
        {
            if (_preview) { LegionLink.Start(_model, direct: false, preview: true); return null; }
            var probe = LenovoWmi.GetMode(out uint mode);
            if (probe == LenovoWmi.Outcome.Missing) return L10n.Get("PowerUnavailableNoLenovoInterface");
            bool direct = probe == LenovoWmi.Outcome.Ok;
            if (direct) DebugLogger.Log($"[Lenovo] firmware interface reachable from Scarlett, mode {mode}, Scarlett's range {LegionModel.MinWatts}–{_maxWatts} W"
                + (_model.LowestWatts < LegionModel.MinWatts ? $", down to {_model.LowestWatts} W where the firmware's own range goes that low" : ""));
            else DebugLogger.Log($"[Lenovo] firmware interface not reachable from Scarlett ({probe}): it goes through the helper");
            LegionLink.Start(_model, direct, preview: false);
            return null;
        }

        /// <summary>Download mode stays at 7 W here: lower limits are untried on the Legion Go's firmware.</summary>
        public bool LowerDarkLimit => false;

        /// <summary>The limit, in Custom mode with all three limits at <paramref name="watts"/>.</summary>
        public void Apply(int watts, PowerSource source, bool changed, int floor)
        {
            watts = Math.Clamp(watts, Lowest, _maxWatts);
            var target = new Target(watts, source);
            _last = target;
            if (_preview)
            {
                if (changed) DebugLogger.Log($"[Lenovo] preview: would switch to Custom mode and write {watts} W");
                return;
            }
            // PowerService asks every 15 s (Enforce) while a limit is applied, so a gap over LegionLimitRecovery.WakeGap
            // means the device slept (or no limit was applied for that long, where waiting costs nothing). The helper's
            // own "resume" event didn't arrive once in seven wakes on a Go 2 (2026-12-13), so the 3 s it was meant to give
            // the firmware never happened and the first write went out the moment the device woke; the gap needs nothing
            // from the helper.
            var now = DateTime.UtcNow;
            var previous = new DateTime(Interlocked.Exchange(ref _lastAsked, now.Ticks), DateTimeKind.Utc);
            bool woke = LegionLimitRecovery.LooksLikeAWake(previous, now);
            if (woke)
            {
                DebugLogger.Log($"[Lenovo] the limit checks paused for {(now - previous).TotalSeconds:0} s (sleep): waiting 3 s for the firmware before the first one");
                // Kept until a write goes out: a newer request can overtake this one in the queue (Queue skips it), and
                // the wait is for whatever is written first after the wake.
                Volatile.Write(ref _woke, 1);
            }
            if (LegionLink.Ready)
            {
                long asked = Stopwatch.GetTimestamp();
                Queue(() =>
                {
                    if (Interlocked.Exchange(ref _woke, 0) == 1)
                    {
                        Thread.Sleep(3000);
                        _recovery.Urgent("the checks paused (sleep)");
                        // The firmware may state another range after sleep: read with the next write, whichever it is.
                        _rereadNext = true;
                        // Another limit asked for during the wait is queued behind this one: left to it.
                        if (!ReferenceEquals(_last, target)) return;
                        Write(target, verify: !changed);
                        return;
                    }
                    Write(target, verify: !changed);
                    if (changed) Took(asked);
                });
            }
            else if (LegionLink.Kind == LegionLinkKind.OldHelper && changed) Queue(() => AskOldHelper("watts", watts));
            else if (changed) DebugLogger.Log($"[Lenovo] {watts} W not written: Scarlett's helper isn't installed");
        }

        public void Restore()
        {
            _last = null;
            _unconfirmed.Forget();
            // No limit is wanted: a refusal of the last one no longer stands, and its fallback mode gives way below.
            _recovery.Reset();
            ForgetRestriction();
            PowerService.SetLimitNotApplied(null, announce: false);
            if (_preview) DebugLogger.Log("[Lenovo] preview: would leave Custom mode");
            else if (LegionLink.Ready)
                Queue(() =>
                {
                    uint mode = _modeBefore is uint before and >= LenovoFirmware.ModeQuiet and <= LenovoFirmware.ModePerformance ? before : LenovoFirmware.ModeBalanced;
                    DebugLogger.Log($"[Lenovo] back to mode {mode}: {LegionLink.Call($"mode {mode}") ?? "no answer"}");
                    _modeBefore = null;
                });
            // Handing control back already removed the helper, after leaving Custom mode itself.
            else if (LegionLink.Kind == LegionLinkKind.OldHelper) Queue(() => AskOldHelper("mode", (int)LenovoFirmware.ModeBalanced));
        }

        public void ControlChanged()
        {
            _modeBefore = null;
            _recovery.Reset();
            ForgetRestriction();
            PowerService.SetLimitNotApplied(null, announce: false);
            // The handoff may have renewed or removed the helper.
            if (!_preview) LegionLink.Refresh("device control changed");
            // Taking control: Legion Space may have set its own fan meanwhile, so the choice made here is written again
            // with the first limit.
            if (PowerService.ScarlettControl) _fanAgain = true;
        }

        // No third-party app is switched by script on a Legion Go yet: "others" only carries what Scarlett adds when it
        // takes the device (the frame counter's access, PowerService.SwitchAsync).
        public Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null)
        {
            // Stepping back for an app that is already running (Handheld Companion): Legion Space stays off, and
            // Scarlett only stops writing limits. No prompt.
            if (!enabled && !scarlett) return Task.FromResult(true);
            if (!_preview) return HandOffAsync(enabled, others, onStep);
            DebugLogger.Log($"[Lenovo] preview: would switch Legion Space {(enabled ? "back on" : "off")} (admin prompt)");
            return Task.FromResult(true);
        }

        /// <summary>
        /// The handoff stops the helper (and installs the current one when Scarlett takes the device), so nothing reconnects
        /// to it meanwhile. Handing back turns full fan speed off inside it if Scarlett turned it on.
        /// </summary>
        private async Task<bool> HandOffAsync(bool enabled, string others, Action<string>? onStep)
        {
            bool fullFanOff = enabled && LegionFirmware.FullFanOffOnHandBack;
            LegionLink.Pause();
            bool ok = false;
            try { ok = await LegionSpace.SetEnabledAsync(enabled, _model, onStep, others, fullFanOff); }
            finally
            {
                if (ok && enabled) LegionFirmware.HandedBack();
                LegionLink.Refresh(ok ? (enabled ? "handed back to Legion Space" : "Scarlett took the device") : "the handoff didn't go through");
            }
            return ok;
        }

        public string? TakenBackReason() => _preview ? null : LegionSpace.TakenBackReason(helperNeeded: LegionLink.Kind != LegionLinkKind.Direct);

        /// <summary>
        /// Not detected here: finishing a switch without a prompt also needs Scarlett's power helper, and whether it is
        /// registered can't always be read without admin rights (<see cref="LegionSpace.HelperInstalled"/> assumes it is).
        /// </summary>
        public bool OemSoftwareSwitchedOff() => false;

        /// <summary>Every limit goes through the firmware queue (<see cref="Queue"/>), so its work is the write's.</summary>
        public Task PendingWrite => LegionLink.Pending;

        /// <summary>A request that a newer one has already replaced is skipped. Runs on the firmware queue.</summary>
        private void Queue(Action action)
        {
            Volatile.Write(ref _queuedAt, Stopwatch.GetTimestamp());
            int mine = Interlocked.Increment(ref _newest);
            LegionLink.Queue(() =>
            {
                // Overtaken by a newer request: that one runs, and marks the end.
                if (mine != Volatile.Read(ref _newest)) return;
                try { action(); }
                finally { Volatile.Write(ref _finished, mine); }
            });
        }

        /// <summary>
        /// A changed limit took this long from the request to the helper's answer with the read-back: said in the log the
        /// first time and whenever it is half as long again or as short again as last said, since it sets how fast a way
        /// of control can move here. Runs on the firmware queue.
        /// </summary>
        private void Took(long asked)
        {
            double took = Stopwatch.GetElapsedTime(asked).TotalSeconds;
            if (_tookLogged > 0 && took < _tookLogged * 1.5 && took > _tookLogged / 1.5) return;
            _tookLogged = took;
            DebugLogger.Log($"[Lenovo] a limit takes {took:0.00} s from the request to the helper's read-back");
        }

        /// <summary>
        /// Read the firmware's range and modes again when the power source changed (or they weren't read yet), or with
        /// <paramref name="force"/> also on the same source: the firmware was seen to change what it takes by itself at low
        /// battery. True when the range is known afterwards. A forced read that gets no range keeps the one read before.
        /// Firmware queue.
        /// </summary>
        private bool ReadCaps(PowerSource source, bool force = false)
        {
            bool known = _rangeSource == source && _range != null;
            if (known && !force)
            {
                // The link changed since (the handoff renewed the helper): the lowest limit may have too.
                if (Lowest != _limitRangeLowest) SetLimitRange();
                return true;
            }
            var caps = LegionHelperProtocol.Values(LegionLink.Call("caps"));
            uint? min = LegionHelperProtocol.Number(caps, "splmin"), max = LegionHelperProtocol.Number(caps, "splmax");
            (uint Min, uint Max, uint Step)? read = min is uint lo && max is uint hi ? (lo, hi, 1u) : null;
            _rangeReadAt = DateTime.UtcNow;
            // No answer this time: the range read before still stands.
            if (known && read == null) return false;
            var before = _range;
            _range = read;
            if (read is { } got)
                _usualRange[source] = _usualRange.TryGetValue(source, out var usual) ? (Math.Min(usual.Min, got.Min), Math.Max(usual.Max, got.Max), 1u) : got;
            _rangeSource = _range == null ? null : source;
            SetLimitRange();
            int? Mode(string name) => LegionHelperProtocol.Number(caps, name) is uint w and > 0 ? (int)w : null;
            var presets = _model.PresetsFrom(Mode("quiet"), Mode("balanced"), Mode("performance"));
            _firmwarePresets = ReferenceEquals(presets, _model.Presets) ? null : presets;
            if (known)
            {
                // Read again on the same source: said only when it differs.
                if (!Nullable.Equals(before, _range) && before is { } was && _range is { } now)
                    DebugLogger.Log($"[Lenovo] the firmware's range for the sustained limit {PowerService.SourceName(source)} changed: "
                        + $"{was.Min}–{was.Max} → {now.Min}–{now.Max} W");
                return true;
            }
            DebugLogger.Log($"[Lenovo] firmware range for the sustained limit {PowerService.SourceName(source)}: "
                + (_range is { } r ? $"{r.Min}–{r.Max} W" : "unknown")
                + $"; Lenovo's modes: {string.Join(", ", Array.ConvertAll(Presets, p => $"{p.Name} {p.Watts} W"))}"
                + (_firmwarePresets == null ? " (this model's table)" : " (from the firmware)"));
            return _range != null;
        }

        /// <summary>The limits Scarlett writes, from its range and the firmware's as last read. Runs on the firmware queue.</summary>
        private void SetLimitRange()
        {
            int lowest = Lowest;
            _limitRangeLowest = lowest;
            _limitRange = Tuple.Create(LegionModel.Clamp(lowest, lowest, _maxWatts, _range), LegionModel.Clamp(_maxWatts, lowest, _maxWatts, _range));
        }

        /// <summary>Put a limit in force (<see cref="Write(int, PowerSource, bool, bool)"/>). Runs on the firmware queue.</summary>
        private void Write(Target target, bool verify) => Write(target.Watts, target.Source, verify);

        /// <summary>
        /// Write the limit (Custom mode first), or with <paramref name="verify"/> only when the firmware no longer has it, and
        /// act on what the read-back says (<see cref="LegionLimitRecovery"/>). <paramref name="again"/>: the write that
        /// follows a range found changed, once. Runs on the firmware queue.
        /// </summary>
        private void Write(int watts, PowerSource source, bool verify, bool again = false)
        {
            // The firmware's range is read again at each 5-point battery step, after a wake, and every minute while a limit
            // is held at its edge (it may widen again).
            int? battery = BatteryPercent();
            bool stepped = LegionLimitRecovery.BatteryStep(_batterySeen, battery);
            if (battery != null) _batterySeen = battery;
            bool force = stepped || _rereadNext || (_restricted && DateTime.UtcNow - _rangeReadAt >= RestrictedReread);
            _rereadNext = false;
            ReadCaps(source, force);
            if (stepped) _recovery.Urgent("the battery level changed");
            var wanted = Wanted(watts);
            int target = wanted.Target;
            if (target != watts && !verify) DebugLogger.Log($"[Lenovo] {watts} W is outside the firmware's range {PowerService.SourceName(source)}: writing {target} W");
            if (_sourceWritten is { } before && before != source) _recovery.PowerSourceChanged();
            _sourceWritten = source;
            // Every write of a recovery takes the limit wanted at that moment; null once none is wanted any more.
            var result = _recovery.Put(target, wanted.Fallback, verify, rangeKnown: _range != null,
                newest: () => PowerService.ScarlettControl && _last is { } last ? ((int Target, uint Fallback)?)Wanted(last.Watts) : null,
                restartHelper: LegionLink.Kind == LegionLinkKind.Helper ? new Func<bool>(LegionLink.RestartHelper) : null,
                rereadRange: () =>
                {
                    // True only when the range differs: a limit the player moved meanwhile is not a range that changed.
                    var before = _range;
                    ReadCaps(source, force: true);
                    return !Nullable.Equals(before, _range);
                });
            if (result.Wrote) _unconfirmed.Sent(watts, answered: result.Answered);
            // The range changed under the limit: the limit fitted to it goes out now, not at the next check.
            if (result.RangeMoved && !again)
            {
                Write(watts, source, verify: false, again: true);
                return;
            }
            // For a way of control (LimitConfirmed): only a limit the firmware has is judged by the frame rate. The
            // read-back is about the limit this call wrote last (result.Target), which confirms the limit wanted now
            // only if that is still the same one: a newer limit asked for meanwhile waits for its own read-back.
            _readBack = result.Outcome == LimitOutcome.Held && _last is { } still && still.Source == source
                && Wanted(still.Watts).Target == result.Target ? still : null;
            // What was asked for before the firmware's range was applied: the newest limit when the result is about it.
            int asked = _last is { } l && Wanted(l.Watts).Target == result.Target ? l.Watts : watts;
            // Where the firmware's usual range on this source would hold it: only a difference from that is a restriction.
            int usual = LegionModel.Clamp(asked, Lowest, _maxWatts, _usualRange.TryGetValue(source, out var wide) ? wide : _range);
            var followUp = LegionLimitRecovery.FollowUp(result, wanted: PowerService.ScarlettControl && _last != null, usual: usual);
            if (followUp.Forget)
            {
                // Power was given back, or control changed, while the recovery ran: that limit no longer stands.
                _recovery.Reset();
                _restricted = false;
                _restrictedSaid = 0;
                ClearNotApplied();
                DebugLogger.Log("[Lenovo] no limit is wanted any more: the recovery stops");
                return;
            }
            if (followUp.CheckFan) LegionFirmware.CheckFullSpeed(result.Full);
            // The mode Scarlett switched from is where giving power back returns to: never the recovery's own.
            if (followUp.ModeBefore is uint modeBefore) _modeBefore ??= modeBefore;
            // Only a limit read back as taken counts as applied: an unconfirmed rewrite every 15 s kept restarting
            // LimitHold's settle time, so the limit check never gave a verdict.
            if (followUp.Applied) PowerService.MarkApplied();
            // Also when no mode was switched: a fan choice owed since Scarlett took control (_fanAgain) is written here.
            if (result.Outcome == LimitOutcome.Held) FanAgain(followUp.FanAgain, followUp.FanWhy);
            if (followUp.Restricted)
            {
                // Held at the edge of a range narrower than the firmware's usual one: said on the Power card, and announced
                // once per held value.
                _restricted = true;
                PowerService.SetLimitNotApplied(new LimitRefusal(asked, (int?)result.Spl, (int?)result.Sppt, (int?)result.Fppt, Mode: null,
                    Held: result.Target, RangeMin: (int?)_range?.Min, RangeMax: (int?)_range?.Max),
                    announce: _restrictedSaid != result.Target);
                _restrictedSaid = result.Target;
            }
            if (followUp.Cleared)
            {
                ClearNotApplied();
                ForgetRestriction();
            }
            if (followUp.Refused)
                PowerService.SetLimitNotApplied(new LimitRefusal(result.Target, (int?)result.Spl, (int?)result.Sppt, (int?)result.Fppt,
                    result.FallbackMode is uint mode ? LegionPowerLevelRules.ModeName(mode) : null), result.Announce);
            // NoAnswer and Unsettled: the next check writes again.
        }

        /// <summary>
        /// A limit as written here: fitted to the model's and the firmware's range, with Lenovo's mode nearest at or below
        /// it (Quiet, Balanced and Performance with their sustained watts, lowest first). Firmware queue.
        /// </summary>
        private (int Target, uint Fallback) Wanted(int watts)
        {
            // The same lowest limit the helper fits to, so a 5 W limit reads back as what was asked.
            int target = LegionModel.Clamp(watts, Lowest, _maxWatts, _range);
            var presets = Presets;
            uint fallback = presets.Length == 3
                ? LegionLimitRecovery.FallbackFor(target, presets[0].Watts, presets[1].Watts, presets[2].Watts)
                : LenovoFirmware.ModeBalanced;
            return (target, fallback);
        }

        /// <summary>The limit is in force (or none is wanted): the Power card's notice goes.</summary>
        private static void ClearNotApplied() => PowerService.SetLimitNotApplied(null, announce: false);

        /// <summary>No limit is held at the edge of the firmware's range any more. Any thread: plain writes of volatile fields.</summary>
        private void ForgetRestriction()
        {
            _restricted = false;
            _restrictedSaid = 0;
        }

        /// <summary>The battery's charge in percent, or null without a battery or when it can't be read.</summary>
        private static int? BatteryPercent()
        {
            try
            {
                if (Windows.System.Power.PowerManager.BatteryStatus == Windows.System.Power.BatteryStatus.NotPresent) return null;
                return Windows.System.Power.PowerManager.RemainingChargePercent;
            }
            catch { return null; }
        }

        /// <summary>
        /// Write the fan choice made on this device again, now that Custom mode is in force: after Scarlett took control,
        /// or after Custom mode was left behind its back (the firmware drops the fan curve on a mode change).
        /// </summary>
        private void FanAgain(bool switched, string why)
        {
            if (!switched && !_fanAgain) return;
            _fanAgain = false;
            LegionFirmware.FanAgainNow(why);
        }

        /// <summary>
        /// Write the last limit again, now, on the firmware queue (the caller is on it): entering Custom mode again to put
        /// the factory fan curve back may reset the limits.
        /// </summary>
        internal static void WriteAgainNow(string why)
        {
            if (_instance is not { } power || power._last is not { } last || !PowerService.ScarlettControl) return;
            DebugLogger.Log($"[Lenovo] limit written again: {why}");
            power.Write(last, verify: false);
        }

        /// <summary>
        /// The firmware changed mode behind Scarlett's back (Legion L + Y cycles it) or the device woke: put Scarlett's limit
        /// and fan back at once, instead of at the next 15 s check. Only while Scarlett applies a limit.
        /// </summary>
        private void OnFirmwareEvent(string kind, uint? value)
        {
            if (_preview || !PowerService.ScarlettControl || _last is not { } last) return;
            if (kind == "mode" && value != LenovoFirmware.ModeCustom)
            {
                // Scarlett's own change during a recovery, or its fallback mode being put in force: nothing to undo.
                if (_recovery.IsOwnMode(value)) return;
                _recovery.Urgent("the firmware changed mode");
                DebugLogger.Log($"[Lenovo] the firmware switched to mode {value} by itself: back to Custom");
                Queue(() => Write(last, verify: false));
            }
            else if (kind == "resume")
                Queue(() =>
                {
                    // A moment for the firmware to finish waking, as GoPilot's ResumeWatcher gives it.
                    Thread.Sleep(3000);
                    _recovery.Urgent("resume from sleep");
                    Write(last, verify: true);
                    LegionFirmware.FanAgainNow("resume from sleep");
                });
        }

        /// <summary>
        /// The helper answers again after a limit got no answer: send the latest wanted limit once more, unless a newer one
        /// has been asked for since (that one is on its way, or is the one remembered here).
        /// </summary>
        private void OnHelperAnswering()
        {
            if (_preview || !PowerService.ScarlettControl) return;
            _recovery.Urgent("the helper answers again");
            if (_unconfirmed.Take() is not int watts || _last is not { } last || last.Watts != watts) return;
            DebugLogger.Log($"[Lenovo] the helper answers again: {watts} W, which got no answer, written again");
            Queue(() => Write(last, verify: false));
        }

        /// <summary>Hand one request to an older Scarlett's one-shot helper (a PowerShell start each) and log its answer.</summary>
        private void AskOldHelper(string verb, int value)
        {
            int id = Interlocked.Increment(ref _requestId);
            File.WriteAllText(RequestPath, $"{id} {verb} {value}");
            using (var start = Process.Start(new ProcessStartInfo("schtasks.exe", $"/run /tn {LegionScripts.HelperTask}")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            }))
            {
                if (start == null) { DebugLogger.Log("[Lenovo] helper: schtasks could not be started"); return; }
                string error = start.StandardError.ReadToEnd().Trim();
                start.WaitForExit(10000);
                if (start.ExitCode != 0)
                {
                    DebugLogger.Log($"[Lenovo] helper not started for '{verb} {value}' (exit {start.ExitCode}): {error}");
                    return;
                }
            }
            string prefix = id + " ";
            for (int waited = 0; waited < 15000; waited += 250)
            {
                Thread.Sleep(250);
                if (OldAnswer() is { } answer && answer.StartsWith(prefix, StringComparison.Ordinal))
                {
                    DebugLogger.Log($"[Lenovo] older helper, {verb} {value}: {answer[prefix.Length..]}");
                    PowerService.MarkApplied();
                    return;
                }
            }
            DebugLogger.Log($"[Lenovo] older helper gave no answer for '{verb} {value}' (last answer: {OldAnswer() ?? "none"})");
        }

        private static string? OldAnswer()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(LegionScripts.ResultKey);
                return key?.GetValue(LegionScripts.ResultValue) as string;
            }
            catch { return null; }
        }
    }
}
