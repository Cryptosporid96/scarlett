using Scarlett.Services.Power;
using System;
using System.Globalization;
using System.Linq;
using System.Management;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The helper's requests (<see cref="LegionHelperProtocol"/>), answered inside Scarlett itself: for when Windows lets
    /// this process call Lenovo's firmware interface (it usually doesn't, see <see cref="LenovoWmi"/>). Same requests, same
    /// checks and same answers as the helper script, so the rest of Scarlett doesn't care which one answers.
    /// </summary>
    internal sealed class LegionDirect
    {
        private readonly LegionModel _model;
        private ManagementEventWatcher? _modeWatcher, _powerWatcher;
        private DateTime _lastResume = DateTime.MinValue;

        internal LegionDirect(LegionModel model) => _model = model;

        /// <summary>A firmware event, as the helper sends it ("mode 3", "resume"), on a WMI thread.</summary>
        internal event Action<string>? EventLine;

        internal string Call(string command)
        {
            var words = command.Split(' ');
            try
            {
                return words[0] switch
                {
                    "version" when words.Length == 1 => $"ok version is {LegionHelperProtocol.Version}",
                    "state" when words.Length == 1 =>
                        $"ok state mode {Mode()} spl {Feature(LenovoFirmware.SustainedLimit)} sppt {Feature(LenovoFirmware.SlowBoostLimit)} fppt {Feature(LenovoFirmware.FastBoostLimit)} full {Feature(LenovoFirmware.FanFullSpeed)}",
                    "caps" when words.Length == 1 => Caps(),
                    "mode" when words.Length == 1 => $"ok mode now {Mode()}",
                    "mode" when words.Length == 2 && words[1] is "1" or "2" or "3" => SetMode(uint.Parse(words[1], CultureInfo.InvariantCulture)),
                    "watts" when words.Length == 2 && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out int w)
                        && words[1].Length <= 2 && w >= _model.LowestWatts && w <= _model.MaxWatts => Watts(w),
                    "fanfull" when words.Length == 2 && words[1] is "0" or "1" => SetFeature("fanfull", LenovoFirmware.FanFullSpeed, words[1]),
                    "charge" when words.Length == 2 && words[1] is "0" or "1" => SetFeature("charge", LenovoFirmware.ChargeLongLife, words[1]),
                    "light" when words.Length == 1 => Light(null),
                    "light" when words.Length == 2 && words[1] is "0" or "1" => Light(words[1] == "1"),
                    "vram" when words.Length == 1 => VideoMemory(null),
                    "vram" when words.Length == 2 && words[1].Length is 1 or 2 && words[1].All(char.IsAsciiDigit) =>
                        VideoMemory(int.Parse(words[1], NumberStyles.None, CultureInfo.InvariantCulture)),
                    "fanget" when words.Length == 1 => FanGet(),
                    "fantable" => FanTable(words),
                    "fanreset" when words.Length == 1 => FanReset(),
                    "sensors" when words.Length == 1 => $"ok sensors apu {Feature(LenovoFirmware.ApuTemperature)} fan {Feature(LenovoFirmware.FanSpeed)}",
                    "quit" when words.Length == 1 => "ok quit",
                    _ => "error bad request",
                };
            }
            catch (Exception ex) { return "error " + ex.Message.Replace('\n', ' ').Replace('\r', ' '); }
        }

        private static uint Mode() => LenovoWmi.GetMode(out uint mode) == LenovoWmi.Outcome.Ok ? mode : throw new InvalidOperationException("mode not readable");

        private static string Feature(uint id) => LenovoWmi.GetFeature(id, out uint v) == LenovoWmi.Outcome.Ok ? v.ToString(CultureInfo.InvariantCulture) : "-";

        private static void Write(uint id, uint value)
        {
            var outcome = LenovoWmi.SetFeature(id, value);
            if (outcome != LenovoWmi.Outcome.Ok) throw new InvalidOperationException($"0x{id:X8} not written ({outcome})");
        }

        private static string SetMode(uint mode)
        {
            LenovoWmi.SetMode(mode);
            return $"ok mode now {Mode()}";
        }

        private string Caps()
        {
            var rows = LenovoWmi.CapabilityRows();
            string Row(uint id, Func<(uint Min, uint Max, uint Default), uint> field) =>
                rows != null && rows.TryGetValue(id, out var row) ? field(row).ToString(CultureInfo.InvariantCulture) : "-";
            uint spl = LenovoFirmware.SustainedLimit;
            return $"ok caps splmin {Row(spl, r => r.Min)} splmax {Row(spl, r => r.Max)}"
                + $" quiet {Row(LenovoFirmware.LimitInMode(spl, LenovoFirmware.ModeQuiet), r => r.Default)}"
                + $" balanced {Row(LenovoFirmware.LimitInMode(spl, LenovoFirmware.ModeBalanced), r => r.Default)}"
                + $" performance {Row(LenovoFirmware.LimitInMode(spl, LenovoFirmware.ModePerformance), r => r.Default)}";
        }

        /// <summary>As the helper's Set-Watts: each limit in its own firmware range, never a lower one above a higher one.</summary>
        private string Watts(int watts)
        {
            var rows = LenovoWmi.CapabilityRows();
            int Fit(int w, uint id) => LegionModel.Clamp(w, _model.LowestWatts, _model.MaxWatts,
                rows != null && rows.TryGetValue(id, out var r) ? (r.Min, r.Max, 1u) : null);
            int spl = Fit(watts, LenovoFirmware.SustainedLimit);
            int sppt = Fit(Math.Max(watts, spl), LenovoFirmware.SlowBoostLimit);
            int fppt = Fit(Math.Max(watts, sppt), LenovoFirmware.FastBoostLimit);
            if (sppt < spl) spl = sppt;
            if (fppt < sppt) { sppt = fppt; spl = Math.Min(spl, sppt); }
            uint before = Mode();
            if (before != LenovoFirmware.ModeCustom) LenovoWmi.SetMode(LenovoFirmware.ModeCustom);
            bool raising = LenovoWmi.GetFeature(LenovoFirmware.SustainedLimit, out uint current) == LenovoWmi.Outcome.Ok && spl > current;
            var order = raising
                ? new[] { (LenovoFirmware.FastBoostLimit, fppt), (LenovoFirmware.SlowBoostLimit, sppt), (LenovoFirmware.SustainedLimit, spl) }
                : new[] { (LenovoFirmware.SustainedLimit, spl), (LenovoFirmware.SlowBoostLimit, sppt), (LenovoFirmware.FastBoostLimit, fppt) };
            foreach (var (id, value) in order) Write(id, (uint)value);
            return $"ok watts asked {watts} was {before} spl {Feature(LenovoFirmware.SustainedLimit)} sppt {Feature(LenovoFirmware.SlowBoostLimit)} fppt {Feature(LenovoFirmware.FastBoostLimit)}";
        }

        private static string SetFeature(string verb, uint id, string value)
        {
            string was = Feature(id);
            Write(id, uint.Parse(value, CultureInfo.InvariantCulture));
            return $"ok {verb} to {value} was {was} reads {Feature(id)}";
        }

        /// <summary>As the helper's 'light': read the power button light, or switch it with the brightness read, then read it back.</summary>
        private static string Light(bool? on)
        {
            var outcome = LenovoWmi.GetLight(LegionLight.PowerButtonId, out uint brightness, out uint was);
            if (outcome == LenovoWmi.Outcome.Missing) throw new InvalidOperationException(LegionLight.NoInterface);
            if (outcome != LenovoWmi.Outcome.Ok) throw new InvalidOperationException($"light not readable ({outcome})");
            if (on is not bool wanted) return LegionLight.ReadAnswer(was);
            outcome = LenovoWmi.SetLight(LegionLight.PowerButtonId, brightness, wanted ? LegionLight.StateOn : LegionLight.StateOff);
            if (outcome != LenovoWmi.Outcome.Ok) throw new InvalidOperationException($"light not written ({outcome})");
            return LegionLight.SwitchAnswer(LenovoWmi.GetLight(LegionLight.PowerButtonId, out _, out uint now) == LenovoWmi.Outcome.Ok ? (uint?)now : null, was);
        }

        /// <summary>
        /// As the helper's 'vram': read the stored video memory index and the BIOS's sizes, or store an index of that list
        /// (read from the firmware now, inside its Min_Value..Max_Value) and read it back. Never restarts anything.
        /// </summary>
        private static string VideoMemory(int? index)
        {
            uint id = LenovoFirmware.UmaFrameBufferSize;
            var row = LenovoWmi.DirectBiosRow(id) ?? throw new InvalidOperationException(LegionVideoMemory.NoSetting);
            uint? Stored() => LenovoWmi.GetFeature(id, out uint v) == LenovoWmi.Outcome.Ok ? (uint?)v : null;
            if (index is not int asked) return LegionVideoMemory.ReadAnswer(Stored(), row.Values);
            if (!LegionVideoMemory.ValidIndex(asked, row.Values.Length, row.Min, row.Max)) return "error bad request";
            if (Stored() is not uint was) throw new InvalidOperationException("video memory not readable");
            Write(id, (uint)asked);
            return LegionVideoMemory.SetAnswer(Stored(), was, row.Values);
        }

        private static string FanGet()
        {
            string table = LenovoWmi.GetFanTable(out uint[]? read) == LenovoWmi.Outcome.Ok && read != null ? string.Join(",", read) : "-";
            return $"ok fanget full {Feature(LenovoFirmware.FanFullSpeed)} table {table}";
        }

        private string FanTable(string[] words)
        {
            if (_model.FanCurveFloor is not { } floor) return "error fan tables are not written on this model";
            if (words.Length != 2) return "error bad request";
            var parts = words[1].Split(',');
            if (parts.Length != LegionFanTable.Points || parts.Any(p => p.Length is 0 or > 3 || !p.All(char.IsAsciiDigit))) return "error bad request";
            var speeds = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            if (!LegionFanTable.Allowed(speeds, floor)) return "error bad request";
            if (Mode() != LenovoFirmware.ModeCustom) return "error not in Custom mode";
            // GoPilot's 52 bytes first (the Go S takes them), else the same zero-padded to 64 (all the Go 2 takes).
            var outcome = LenovoWmi.SetFanTable(LegionFanTable.Bytes(speeds));
            if (outcome != LenovoWmi.Outcome.Ok) outcome = LenovoWmi.SetFanTable(LegionFanTable.Bytes(speeds, LegionFanTable.PaddedLength));
            return outcome == LenovoWmi.Outcome.Ok ? $"ok fantable to {words[1]}" : $"error fan table not written ({outcome})";
        }

        private string FanReset()
        {
            if (_model.FanCurveFloor == null) return "error fan tables are not written on this model";
            if (Mode() != LenovoFirmware.ModeCustom) return "error not in Custom mode";
            LenovoWmi.SetMode(LenovoFirmware.ModeCustom);
            return "ok fanreset";
        }

        /// <summary>
        /// Listen for the firmware's mode changes (LENOVO_GAMEZONE_THERMAL_MODE_EVENT, property "mode", as GoPilot's
        /// ThermalModeWatcher does) and for resume from sleep. Optional: where Windows won't let Scarlett listen, the 15 s
        /// re-check is all there is.
        /// </summary>
        internal void Watch()
        {
            if (_modeWatcher != null) return;
            try
            {
                _modeWatcher = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new WqlEventQuery("SELECT * FROM LENOVO_GAMEZONE_THERMAL_MODE_EVENT"));
                _modeWatcher.EventArrived += (_, e) =>
                {
                    try { EventLine?.Invoke("mode " + Convert.ToUInt32(e.NewEvent["mode"]).ToString(CultureInfo.InvariantCulture)); }
                    catch (Exception ex) { DebugLogger.Log($"[Lenovo] mode event not read: {ex.Message}"); }
                };
                _modeWatcher.Start();
                _powerWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_PowerManagementEvent"));
                _powerWatcher.EventArrived += (_, e) =>
                {
                    try
                    {
                        int type = Convert.ToInt32(e.NewEvent["EventType"]);
                        if (type is not (7 or 18) || (DateTime.UtcNow - _lastResume).TotalSeconds < 10) return;
                        _lastResume = DateTime.UtcNow;
                        EventLine?.Invoke("resume");
                    }
                    catch (Exception ex) { DebugLogger.Log($"[Lenovo] power event not read: {ex.Message}"); }
                };
                _powerWatcher.Start();
                DebugLogger.Log("[Lenovo] listening for firmware mode changes and resume");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lenovo] can't listen for firmware mode changes ({ex.GetType().Name} {ex.Message}): the 15 s check only");
            }
        }
    }
}
