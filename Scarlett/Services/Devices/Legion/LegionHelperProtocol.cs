using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

// What Scarlett and its elevated Legion helper (LegionScripts.HelperScript) say to each other, and the values it writes
// for the fan, the charge limit, the power button light, video memory and the readings. Pure: no WMI, no pipe, so the
// tests can check every line.
// The helper's design (a service answering one line per request on a named pipe, the firmware's mode-change event, the
// fan table's layout and the Go S's factory curve) follows GoPilot by Daniel Lavía, MIT:
// https://github.com/dlavia/GoPilot (src/GoSPanel.Service: PipeServer.cs, CommandRouter.cs, LenovoWmi.cs, FanCurve.cs).
namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The helper's protocol, version <see cref="Version"/>. One line each way, ASCII words separated by single spaces:
    /// <code>
    /// on connecting      helper:  hello scarlett-legion-helper 6
    /// a request          Scarlett: 17 state
    /// its answer         helper:  17 ok state mode 255 spl 15 sppt 15 fppt 15 full 0     ("17 error …" when refused)
    /// a firmware event   helper:  event mode 3   /   event resume
    /// </code>
    /// An answer is "ok", the request's verb, then name/value pairs ("-" for a value that couldn't be read). The requests:
    /// <list type="table">
    /// <item><term>version</term><description>ok version is 6 (the helper's own version)</description></item>
    /// <item><term>state</term><description>mode, the three limits, full fan speed</description></item>
    /// <item><term>caps</term><description>the sustained limit's range in Custom, and its default in Quiet, Balanced and Performance</description></item>
    /// <item><term>mode [1|2|3]</term><description>read, or set one of Lenovo's own modes (never Custom: that is "watts")</description></item>
    /// <item><term>watts N</term><description>Custom mode, then the three limits to N (this model's range, narrowed by the firmware's; below 7 W only since 5: <see cref="LowFloorVersion"/>)</description></item>
    /// <item><term>fanfull 0|1</term><description>full fan speed off or on</description></item>
    /// <item><term>fanget</term><description>full fan speed and the fan table as read</description></item>
    /// <item><term>fantable s0,…,s9</term><description>a fan curve, only on a model with a known scale, never below its floor, never falling</description></item>
    /// <item><term>fanreset</term><description>the factory curve back (Custom mode entered again), same models only</description></item>
    /// <item><term>charge 0|1</term><description>the 80% charge limit off or on</description></item>
    /// <item><term>light [0|1]</term><description>read, or switch off or on and read back, the power button light (since 4: <see cref="LegionLight"/>)</description></item>
    /// <item><term>vram [N]</term><description>read the video memory index and the BIOS's sizes, or store index N (one of those sizes, from the next start) and read it back (since 6: <see cref="LegionVideoMemory"/>)</description></item>
    /// <item><term>sensors</term><description>APU temperature and fan speed</description></item>
    /// <item><term>quit</term><description>the helper ends</description></item>
    /// </list>
    /// </summary>
    internal static class LegionHelperProtocol
    {
        /// <summary>
        /// The current helper. Every version from <see cref="FirstPipeVersion"/> on answers the requests of the ones
        /// before it in the same words, a newer one only adding to them:
        /// <list type="bullet">
        /// <item>2: the first to serve the pipe.</item>
        /// <item>3: runs at normal task priority and above-normal process priority, and keeps its firmware objects.</item>
        /// <item>4: "light", the power button light (<see cref="LightVersion"/>).</item>
        /// <item>5: the lowest limit is the model's own (5 W on a Legion Go 2 where the firmware's range goes that low; <see cref="LowFloorVersion"/>).</item>
        /// <item>6: "vram", the BIOS's video memory size (<see cref="VideoMemoryVersion"/>).</item>
        /// </list>
        /// A device with an older pipe helper keeps using it for what it takes and is offered the handoff again, which
        /// renews it; a request it lacks waits until then (LegionLink.UnavailableReasonKeyFor).
        /// </summary>
        internal const int Version = 6;
        /// <summary>The first helper that answers "light".</summary>
        internal const int LightVersion = 4;
        /// <summary>The first helper that takes "watts" below 7 W (an older one answers "error bad request").</summary>
        internal const int LowFloorVersion = 5;
        /// <summary>The first helper that answers "vram".</summary>
        internal const int VideoMemoryVersion = 6;
        /// <summary>The first helper that serves the pipe: every version from it on speaks this protocol.</summary>
        internal const int FirstPipeVersion = 2;
        internal const string PipeName = "ScarlettLegionHelper";
        /// <summary>The helper file's first line, followed by its version: how Scarlett tells the pipe helper from 0.2.4's one-shot one.</summary>
        internal const string Marker = "# Scarlett Legion helper, protocol ";
        internal const string Greeting = "hello scarlett-legion-helper ";
        /// <summary>Seconds the helper waits for a client before it ends by itself.</summary>
        internal const int IdleSeconds = 60;
        /// <summary>Longest request line the helper reads (answers aren't limited: "vram" answers with the BIOS's whole list).</summary>
        internal const int MaxLine = 200;

        /// <summary>
        /// The version of the helper whose file starts with <paramref name="firstLine"/>: null for no file, 1 for 0.2.4's
        /// one-shot helper (no marker), otherwise the number after the marker (0 when it doesn't read as one).
        /// </summary>
        internal static int? VersionOf(string? firstLine)
        {
            if (firstLine == null) return null;
            string line = firstLine.TrimStart('﻿').Trim();
            if (!line.StartsWith(Marker, StringComparison.Ordinal)) return 1;
            return int.TryParse(line[Marker.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : 0;
        }

        /// <summary>The version in the helper's greeting, or null when the line isn't one.</summary>
        internal static int? GreetingVersion(string? line) =>
            line != null && line.StartsWith(Greeting, StringComparison.Ordinal)
            && int.TryParse(line[Greeting.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : null;

        internal static string Request(int id, string command) => id.ToString(CultureInfo.InvariantCulture) + " " + command;

        /// <summary>An answer line: its request id and the rest ("ok …" / "error …"), or null for anything else.</summary>
        internal static (int Id, string Answer)? ParseReply(string line)
        {
            int space = line.IndexOf(' ');
            if (space <= 0 || space > 9) return null;
            if (!int.TryParse(line.AsSpan(0, space), NumberStyles.None, CultureInfo.InvariantCulture, out int id)) return null;
            return (id, line[(space + 1)..]);
        }

        /// <summary>An event line ("event mode 3", "event resume"): its kind and value, or null for anything else.</summary>
        internal static (string Kind, uint? Value)? ParseEvent(string line)
        {
            if (!line.StartsWith("event ", StringComparison.Ordinal)) return null;
            var words = line.Split(' ');
            if (words.Length == 2 && words[1] == "resume") return ("resume", null);
            if (words.Length == 3 && words[1] == "mode" && uint.TryParse(words[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint mode))
                return ("mode", mode);
            return null;
        }

        internal static bool IsOk(string? answer) => answer != null && answer.StartsWith("ok ", StringComparison.Ordinal);

        /// <summary>The name/value pairs of an "ok verb name value …" answer; empty for an error or no answer.</summary>
        internal static Dictionary<string, string> Values(string? answer)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!IsOk(answer)) return values;
            var words = answer!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 2; i + 1 < words.Length; i += 2) values[words[i]] = words[i + 1];
            return values;
        }

        /// <summary>One value of an answer as a number, or null when it is missing or "-".</summary>
        internal static uint? Number(Dictionary<string, string> values, string name) =>
            values.TryGetValue(name, out var text) && uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint v) ? v : null;
    }

    /// <summary>
    /// The fan curve Fan_Set_Table takes: speed in percent at 10, 20 … 100 °C. Only written on a model whose scale is
    /// known (<see cref="Power.LegionModel.FanCurveFloor"/>), and never below that floor.
    /// </summary>
    internal static class LegionFanTable
    {
        internal const int Points = 10;
        internal static readonly int[] Temperatures = { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };

        /// <summary>Ten speeds of 0–100 that never fall as the temperature rises.</summary>
        internal static bool Valid(IReadOnlyList<int>? speeds) =>
            speeds is { Count: Points } && speeds.All(s => s is >= 0 and <= 100) && Enumerable.Range(1, Points - 1).All(i => speeds[i] >= speeds[i - 1]);

        /// <summary>A curve <see cref="Valid"/> and nowhere below <paramref name="floor"/>: what the helper takes.</summary>
        internal static bool Allowed(IReadOnlyList<int>? speeds, IReadOnlyList<int>? floor) =>
            floor is { Count: Points } && Valid(speeds) && Enumerable.Range(0, Points).All(i => speeds![i] >= floor[i]);

        /// <summary>
        /// The bytes Fan_Set_Table takes, as GoPilot builds them (verified on a Go S; LenovoWmi.SetFanTable in
        /// https://github.com/dlavia/GoPilot): FSTM 0, FSID 0, FSTL 10 (u32), ten speeds (u16), SSID 0, STL 10 (u32), ten
        /// temperatures (u16), 0. 52 bytes, or zero-padded to <paramref name="length"/>: the Legion Go 2's firmware takes
        /// the table only as a fixed 64-byte array (<see cref="PaddedLength"/>; its WMI method says Max=64, and 52 bytes get
        /// "Invalid parameter"), read back exactly at every value from 1 to 100 (Go 2, 2026-12-16).
        /// </summary>
        internal static byte[] Bytes(IReadOnlyList<int> speeds, int length = Length)
        {
            if (!Valid(speeds)) throw new ArgumentException("A fan curve is ten rising speeds from 0 to 100.", nameof(speeds));
            var bytes = new List<byte> { 0, 0, Points, 0, 0, 0 };
            foreach (int speed in speeds) { bytes.Add((byte)speed); bytes.Add(0); }
            bytes.AddRange(new byte[] { 0, Points, 0, 0, 0 });
            foreach (int t in Temperatures) { bytes.Add((byte)t); bytes.Add(0); }
            bytes.Add(0);
            if (length < Length || length > PaddedLength) throw new ArgumentOutOfRangeException(nameof(length));
            while (bytes.Count < length) bytes.Add(0);
            return bytes.ToArray();
        }

        /// <summary>The table as GoPilot sends it, which the Go S takes.</summary>
        internal const int Length = 52;
        /// <summary>The table as the Go 2's firmware takes it: the same bytes, zero-padded.</summary>
        internal const int PaddedLength = 64;

        internal static string Format(IReadOnlyList<int> speeds) => string.Join(",", speeds);

        /// <summary>
        /// The presets on a model with a floor: Quiet is the floor itself (the Go S's factory curve), Balanced and
        /// Performance add to it through the range a game spends most of its time in, Performance reaching full speed at
        /// 90 °C. Scarlett's own choice of numbers, not Lenovo's; never below the floor whatever it is.
        /// </summary>
        internal static int[] Preset(string choice, IReadOnlyList<int> floor)
        {
            int[] add = choice switch
            {
                LegionFanChoices.Balanced => new[] { 5, 6, 6, 8, 9, 11, 12, 15, 19, 21 },
                LegionFanChoices.Performance => new[] { 10, 13, 14, 18, 21, 27, 31, 37, 41, 36 },
                _ => new int[Points],
            };
            var curve = new int[Points];
            for (int i = 0; i < Points; i++) curve[i] = Math.Clamp(floor[i] + add[i], floor[i], 100);
            for (int i = 1; i < Points; i++) curve[i] = Math.Max(curve[i], curve[i - 1]);
            return curve;
        }
    }

    /// <summary>
    /// The fan choices on a Legion Go. Their ids carry "legion-" so a choice saved on an Ally (silent, performance, turbo)
    /// is never taken for one here, and the other way round; Automatic is the same id as the Ally's.
    /// </summary>
    internal static class LegionFanChoices
    {
        internal const string Automatic = "auto";
        internal const string Quiet = "legion-quiet", Balanced = "legion-balanced", Performance = "legion-performance", FullSpeed = "legion-full";

        private static readonly (string Id, string Mode, string Key)[] WithCurves =
        {
            (Automatic, "", "FanModeAutomatic"),
            (Quiet, "Quiet", "Silent"),
            (Balanced, "Balanced", "FanBalanced"),
            (Performance, "Performance", "Turbo"),
            (FullSpeed, "Full speed", "FanFullSpeed"),
        };

        private static readonly (string Id, string Mode, string Key)[] FullSpeedOnly =
        {
            (Automatic, "", "FanModeAutomatic"),
            (FullSpeed, "Full speed", "FanFullSpeed"),
        };

        /// <summary>The choices on a model with fan curves (<paramref name="curves"/>) or without.</summary>
        internal static (string Id, string Mode, string Key)[] For(bool curves) => curves ? WithCurves : FullSpeedOnly;

        internal static string Normalize(string? id, bool curves) => For(curves).Any(c => c.Id == id) ? id! : Automatic;

        internal static bool IsCurve(string? id) => id is Quiet or Balanced or Performance;
    }

    /// <summary>The Legion's charge limit: long-life charging, which stops at 80%, on or off.</summary>
    internal static class LegionCharge
    {
        internal static readonly int[] Percentages = { 80, 100 };

        /// <summary>The value written for a limit, or null for one the firmware doesn't have.</summary>
        internal static uint? ValueFor(int percent) => percent switch { 80 => 1u, 100 => 0u, _ => null };
    }

    /// <summary>
    /// The power button's light, switched as Legion Space switches it (SetPowerButtonLight): LENOVO_LIGHTING_METHOD's
    /// Set_Lighting_Current_Status with Lighting_ID 3 and state 1 on or 0 off, the brightness written back as read (the
    /// firmware ignores it for this light). Seen on a Go 2 (2026-12-11): it reads brightness 0, state 1; other ids ignore a
    /// write, any other state turns the light off. Its colour isn't Scarlett's: the firmware shows Lenovo's mode with it.
    /// <code>
    /// light      ok light power 1
    /// light 0    ok light power 0 was 1      (the state read back after the write, then the one before; "-" for none)
    /// </code>
    /// </summary>
    internal static class LegionLight
    {
        internal const string Class = "LENOVO_LIGHTING_METHOD";
        internal const byte PowerButtonId = 3;
        internal const uint StateOff = 0, StateOn = 1;
        /// <summary>The error the helper and LegionDirect answer when the firmware has no lighting interface at all.</summary>
        internal const string NoInterface = "no lighting interface";

        /// <summary>"light" reads the light; "light 1" / "light 0" switches it on or off, then reads it back.</summary>
        internal static string Request(bool? on) => on switch { true => "light 1", false => "light 0", null => "light" };

        /// <summary>The answer to "light": the state read.</summary>
        internal static string ReadAnswer(uint state) => "ok light power " + Text(state);

        /// <summary>The answer to "light 0|1": the state read back (null: not read) and the one before.</summary>
        internal static string SwitchAnswer(uint? state, uint was) => $"ok light power {Text(state)} was {Text(was)}";

        private static string Text(uint? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

        /// <summary>The light on (state 1) or off (any other state) in an answer to "light", or null when it gave none.</summary>
        internal static bool? PowerOf(string? answer) =>
            answer != null && answer.StartsWith("ok light ", StringComparison.Ordinal)
            && LegionHelperProtocol.Number(LegionHelperProtocol.Values(answer), "power") is uint state ? (bool?)(state == StateOn) : null;

        /// <summary>The firmware said it has no lighting interface: this device has no light Scarlett can switch.</summary>
        internal static bool Missing(string? answer) => answer == "error " + NoInterface;
    }

    /// <summary>
    /// The BIOS's video memory (UMA frame buffer) on a Legion Go, as Legion Space sets it (traced on a Go 2, BIOS RRCN16WW,
    /// 2026-12-12): LENOVO_OTHER_METHOD's GetFeatureValue / SetFeatureValue with feature
    /// <see cref="Power.LenovoFirmware.UmaFrameBufferSize"/>, whose value is an index into the sizes (MB, Option_value)
    /// of the <see cref="ListClass"/> row with that Setup_ID; a Go 2 lists 18, 512 MB to 24 GB, and no Auto. A stored
    /// index applies at the next start. Only an index of that list, as the firmware gives it when asked, is ever written.
    /// <code>
    /// vram       ok vram index 12 sizes 512,1024,2048,…,16384,24576
    /// vram 11    ok vram index 11 was 12 sizes 512,1024,2048,…,16384,24576    (the index read back after the write, then the one before)
    /// </code>
    /// "-" for an index that couldn't be read. The firmware without the row answers "error no video memory setting".
    /// </summary>
    internal static class LegionVideoMemory
    {
        /// <summary>The data class whose row lists the sizes, Setup_ID = the feature id.</summary>
        internal const string ListClass = "LENOVO_REPORT_DIRECT_BIOS_DATA";
        /// <summary>The error the helper and LegionDirect answer when the firmware has no video memory setting.</summary>
        internal const string NoSetting = "no video memory setting";
        /// <summary>Largest index a request carries (two digits): what the helper takes.</summary>
        internal const int MaxIndex = 99;

        /// <summary>What an answer to "vram" says: the index stored (null: not read), the sizes in MB in the firmware's order, and the index before a write.</summary>
        internal sealed record Reading(uint? Index, IReadOnlyList<long> Megabytes, uint? Was);

        /// <summary>"vram" reads; "vram N" stores index N, then reads it back.</summary>
        internal static string Request(int? index) =>
            index is int i ? "vram " + i.ToString(CultureInfo.InvariantCulture) : "vram";

        /// <summary>The answer to "vram": the index read (null: not read) and the sizes.</summary>
        internal static string ReadAnswer(uint? index, IReadOnlyList<long> megabytes) =>
            $"ok vram index {Text(index)} sizes {Sizes(megabytes)}";

        /// <summary>The answer to "vram N": the index read back (null: not read), the one before, and the sizes.</summary>
        internal static string SetAnswer(uint? index, uint was, IReadOnlyList<long> megabytes) =>
            $"ok vram index {Text(index)} was {Text(was)} sizes {Sizes(megabytes)}";

        private static string Text(uint? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

        private static string Sizes(IReadOnlyList<long> megabytes) =>
            megabytes.Count == 0 ? "-" : string.Join(",", megabytes.Select(mb => mb.ToString(CultureInfo.InvariantCulture)));

        /// <summary>
        /// An answer to "vram" or "vram N", or null for anything else (an error, no answer). Its sizes are empty when the
        /// list doesn't read as whole positive numbers.
        /// </summary>
        internal static Reading? Parse(string? answer)
        {
            if (answer == null || !answer.StartsWith("ok vram ", StringComparison.Ordinal)) return null;
            var values = LegionHelperProtocol.Values(answer);
            return new Reading(LegionHelperProtocol.Number(values, "index"),
                values.TryGetValue("sizes", out var list) ? ParseSizes(list) : Array.Empty<long>(),
                LegionHelperProtocol.Number(values, "was"));
        }

        private static long[] ParseSizes(string list)
        {
            var parts = list.Split(',');
            var sizes = new long[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out sizes[i]) || sizes[i] <= 0)
                    return Array.Empty<long>();
            return sizes;
        }

        /// <summary>The firmware said it has no video memory setting: the row isn't offered on this device.</summary>
        internal static bool Missing(string? answer) => answer == "error " + NoSetting;

        /// <summary>The row's reason on a model known to have the setting when the firmware was asked but gave no sizes.</summary>
        internal const string NotReadableKey = "VideoMemoryNotReadable";

        /// <summary>
        /// Why the row shows greyed instead of usable, or null (shown usable when <paramref name="available"/>, otherwise
        /// hidden). Only on a model known to have the setting, never in a preview: Scarlett not in control, then the helper
        /// too old (<paramref name="helperNeeded"/>), then a read that came back without the sizes (an error, no answer, or
        /// the BIOS's row not found). Before the first answer there is no reason yet.
        /// </summary>
        internal static string? UnavailableReason(bool knownToHave, bool preview, bool scarlettControl, string? helperNeeded,
            bool available, bool readFailed)
        {
            if (!knownToHave || preview || available) return null;
            if (!scarlettControl) return "NeedsScarlettPerformanceControl";
            if (helperNeeded != null) return helperNeeded;
            return readFailed ? NotReadableKey : null;
        }

        /// <summary>The size (MB) at a stored index, or null when the index isn't one of the list's.</summary>
        internal static long? MegabytesAt(IReadOnlyList<long> megabytes, uint? index) =>
            index is uint i && i < megabytes.Count ? megabytes[(int)i] : null;

        /// <summary>The index to write for a size: its place in the list the firmware gave, or null when it isn't one of them.</summary>
        internal static int? IndexFor(IReadOnlyList<long> megabytes, long size)
        {
            for (int i = 0; i < megabytes.Count && i <= MaxIndex; i++)
                if (megabytes[i] == size) return i;
            return null;
        }

        /// <summary>
        /// An index the firmware takes, as the helper checks it: one of its list's (<paramref name="count"/> sizes) and inside
        /// the row's own Min_Value..Max_Value.
        /// </summary>
        internal static bool ValidIndex(int index, int count, uint min, uint max) =>
            index >= 0 && index <= MaxIndex && index < count && index >= min && index <= max;
    }

    /// <summary>Readings that make sense; anything else is no reading.</summary>
    internal static class LegionSensorValues
    {
        internal static int? Temperature(uint? raw) => raw is >= 1 and <= 120 ? (int)raw : null;
        internal static int? FanRpm(uint? raw) => raw is <= 10000 ? (int)raw : null;
    }
}
