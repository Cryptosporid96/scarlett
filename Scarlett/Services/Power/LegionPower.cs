using Microsoft.Win32;
using Scarlett.Services.Devices;
using System;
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

        private static LegionPower? _instance;

        private LegionPower(LegionModel model)
        {
            _model = model;
            _maxWatts = model.MaxWatts;
            _instance = this;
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
        /// A limit asked for is not in force until the helper has written it and read it back (about a second): a way of
        /// control (Dynamic, Battery life) waits for that before it judges the frame rate, then makes its next move, so
        /// its moves follow one another as fast as the firmware confirms them. Never for longer than
        /// <see cref="PendingAtMost"/> after the last request: a queue that stopped must not hold the way still for good.
        /// </summary>
        public bool WritePending =>
            Volatile.Read(ref _finished) != Volatile.Read(ref _newest)
            && Stopwatch.GetElapsedTime(Volatile.Read(ref _queuedAt)) < PendingAtMost;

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
            if (LegionLink.Ready)
            {
                long asked = Stopwatch.GetTimestamp();
                Queue(() =>
                {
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

        /// <summary>Read the firmware's range and modes again when the power source changed (or they weren't read yet).</summary>
        private void ReadCaps(PowerSource source)
        {
            if (_rangeSource == source && _range != null)
            {
                // The link changed since (the handoff renewed the helper): the lowest limit may have too.
                if (Lowest != _limitRangeLowest) SetLimitRange();
                return;
            }
            var caps = LegionHelperProtocol.Values(LegionLink.Call("caps"));
            uint? min = LegionHelperProtocol.Number(caps, "splmin"), max = LegionHelperProtocol.Number(caps, "splmax");
            _range = min is uint lo && max is uint hi ? (lo, hi, 1u) : null;
            _rangeSource = _range == null ? null : source;
            SetLimitRange();
            int? Mode(string name) => LegionHelperProtocol.Number(caps, name) is uint w and > 0 ? (int)w : null;
            var presets = _model.PresetsFrom(Mode("quiet"), Mode("balanced"), Mode("performance"));
            _firmwarePresets = ReferenceEquals(presets, _model.Presets) ? null : presets;
            DebugLogger.Log($"[Lenovo] firmware range for the sustained limit {PowerService.SourceName(source)}: "
                + (_range is { } r ? $"{r.Min}–{r.Max} W" : "unknown")
                + $"; Lenovo's modes: {string.Join(", ", Array.ConvertAll(Presets, p => $"{p.Name} {p.Watts} W"))}"
                + (_firmwarePresets == null ? " (this model's table)" : " (from the firmware)"));
        }

        /// <summary>The limits Scarlett writes, from its range and the firmware's as last read. Runs on the firmware queue.</summary>
        private void SetLimitRange()
        {
            int lowest = Lowest;
            _limitRangeLowest = lowest;
            _limitRange = Tuple.Create(LegionModel.Clamp(lowest, lowest, _maxWatts, _range), LegionModel.Clamp(_maxWatts, lowest, _maxWatts, _range));
        }

        /// <summary>Put a limit in force (<see cref="Write(int, PowerSource, bool)"/>). Runs on the firmware queue.</summary>
        private void Write(Target target, bool verify) => Write(target.Watts, target.Source, verify);

        /// <summary>
        /// Write the limit (Custom mode first), or with <paramref name="verify"/> only when the firmware no longer has it.
        /// Runs on the firmware queue.
        /// </summary>
        private void Write(int watts, PowerSource source, bool verify)
        {
            ReadCaps(source);
            int target = LegionModel.Clamp(watts, Lowest, _maxWatts, _range);
            if (target != watts && !verify) DebugLogger.Log($"[Lenovo] {watts} W is outside the firmware's range {PowerService.SourceName(source)}: writing {target} W");
            if (verify)
            {
                var state = LegionHelperProtocol.Values(LegionLink.Call("state"));
                uint? mode = LegionHelperProtocol.Number(state, "mode"), spl = LegionHelperProtocol.Number(state, "spl");
                if (mode == LenovoFirmware.ModeCustom && spl == (uint)target)
                {
                    LegionFirmware.CheckFullSpeed(LegionHelperProtocol.Number(state, "full"));
                    FanAgain(switched: false, "Scarlett took control");
                    return;
                }
                if (mode == null) return; // nothing answered: nothing to compare, try again at the next check
                DebugLogger.Log($"[Lenovo] the firmware no longer has Scarlett's limit (mode {mode}, sustained limit {spl?.ToString() ?? "?"}): writing {target} W again");
            }
            string? answer = LegionLink.Call($"watts {target}");
            _unconfirmed.Sent(watts, answered: answer != null);
            var values = LegionHelperProtocol.Values(answer);
            uint? was = LegionHelperProtocol.Number(values, "was");
            uint? readSpl = LegionHelperProtocol.Number(values, "spl"), readSppt = LegionHelperProtocol.Number(values, "sppt"), readFppt = LegionHelperProtocol.Number(values, "fppt");
            bool confirmed = readSpl == (uint)target && readSppt >= readSpl && readFppt >= readSppt;
            DebugLogger.Log($"[Lenovo] {target} W: {(answer == null ? "no answer" : !LegionHelperProtocol.IsOk(answer) ? answer
                : $"mode was {was}, reads {readSpl}/{readSppt}/{readFppt} W{(confirmed ? "" : " (not what was written)")}")}");
            if (!LegionHelperProtocol.IsOk(answer)) return;
            bool switched = was is uint before && before != LenovoFirmware.ModeCustom;
            if (switched && was is >= LenovoFirmware.ModeQuiet and <= LenovoFirmware.ModePerformance) _modeBefore ??= was;
            PowerService.MarkApplied();
            FanAgain(switched, switched ? $"mode {was} → Custom" : "Scarlett took control");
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
                DebugLogger.Log($"[Lenovo] the firmware switched to mode {value} by itself: back to Custom");
                Queue(() => Write(last, verify: false));
            }
            else if (kind == "resume")
                Queue(() =>
                {
                    // A moment for the firmware to finish waking, as GoPilot's ResumeWatcher gives it.
                    Thread.Sleep(3000);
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
