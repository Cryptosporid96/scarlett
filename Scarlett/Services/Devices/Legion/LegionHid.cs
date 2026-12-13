using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion controller's configuration collection over HID: found, opened for one batch of commands, written with
    /// output reports, and read for the replies the 2025 firmware and the Go S send. The reports themselves come from
    /// <see cref="LegionControllerReports"/>; this only frames, sends, reads and logs them ([Legion]).
    /// <list type="bullet">
    /// <item>Go and Go 2 (17EF:6182–6185, 61EB–61EE): the vendor collection, usage page 0xFFA0 usage 1, the one
    /// LegionButtons reads the Legion buttons from (Handheld Daemon and Handheld Companion open the same one). Reports
    /// go as they are built, report id 0x05 first.</item>
    /// <item>Go S (1A86:E310, E311): the 0xFFA0 collection with 65-byte reports (Handheld Companion's check), on USB
    /// interface 3 (MI_03), the configuration interface; the buttons are on interface 6. The Go S has no report ids,
    /// so Windows wants a zero in front of the 64 bytes.</item>
    /// </list>
    /// Written with WriteFile, as Handheld Companion (HidLibrary) and LegionGoRemapper (hidapi) do and as the kernel's
    /// hid_hw_output_report does on the interrupt endpoint; HidD_SetOutputReport is tried when WriteFile is refused.
    /// Replies come back as input reports on the same collection, among the Go's button reports, so the queue is
    /// flushed before each command and reports are read until the one that answers it, or a short timeout.
    /// Every call blocks for a few milliseconds per command: call off the UI thread. Never throws.
    /// </summary>
    internal static class LegionHid
    {
        private static readonly object _lock = new();
        /// <summary>
        /// How long to wait for a reply. The kernel waits 50 ms on the Go and 5 ms on the Go S; Windows adds its own
        /// delivery time, so a little more.
        /// </summary>
        private const int ReplyTimeoutMs = 150, WriteTimeoutMs = 500;
        private static string? _lastFound;

        /// <summary>What one command did: written, and the reply's data bytes (null when none came or none was expected).</summary>
        internal readonly record struct Result(bool Sent, byte[]? Reply);

        /// <summary>One exchange: the protocol the controller found speaks (by its product id), and each command's result.</summary>
        internal sealed record Exchange(LegionProtocol Device, Result[] Results);

        private sealed record Found(string Path, LegionProtocol Protocol, ushort ProductId, int OutputLength, int InputLength, SafeFileHandle Handle);

        /// <summary>
        /// The one sender: finds and opens the controller, builds the commands for the protocol it speaks
        /// (<paramref name="build"/>), sends each, reads the replies it expects, and logs every command and its result.
        /// Null when the controller wasn't found.
        /// </summary>
        internal static Exchange? Send(string what, Func<LegionProtocol, IReadOnlyList<LegionCommand>> build)
        {
            lock (_lock)
            {
                Found? found = null;
                try
                {
                    found = Open();
                    if (found == null)
                    {
                        DebugLogger.Log($"[Legion] {what}: the controller's configuration collection wasn't found (are the controllers attached and on?)");
                        return null;
                    }
                    var commands = build(found.Protocol);
                    var results = new Result[commands.Count];
                    for (int i = 0; i < commands.Count; i++)
                    {
                        results[i] = SendOne(found, commands[i]);
                        var c = commands[i];
                        string outcome = !results[i].Sent ? "refused"
                            : !c.ExpectsReply ? "sent (no reply expected)"
                            : results[i].Reply is { } reply ? $"reply {LegionControllerReports.Hex(reply, 8)}"
                            : "sent, no reply";
                        DebugLogger.Log($"[Legion] {what}: {c.Name} [{LegionControllerReports.Hex(c.Bytes)}]: {outcome}");
                    }
                    return new Exchange(found.Protocol, results);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Legion] {what} failed: {ex.Message}");
                    return null;
                }
                finally { found?.Handle.Dispose(); }
            }
        }

        private static Result SendOne(Found found, LegionCommand command)
        {
            var report = Frame(found, command.Bytes);
            if (report == null) return new Result(false, null);
            if (command.ExpectsReply) HidD_FlushQueue(found.Handle);
            bool sent = Io(found.Handle, write: true, report, WriteTimeoutMs, out _);
            if (!sent)
            {
                int error = Marshal.GetLastWin32Error();
                sent = HidD_SetOutputReport(found.Handle, report, report.Length);
                DebugLogger.Log($"[Legion] WriteFile refused the report (error {error}); HidD_SetOutputReport {(sent ? "took it" : $"refused it too (error {Marshal.GetLastWin32Error()})")}");
            }
            if (!sent || !command.ExpectsReply) return new Result(sent, null);
            return new Result(true, ReadReply(found, command));
        }

        /// <summary>The report as Windows takes it: the Go S's with a zero report id in front; padded to the collection's output length.</summary>
        private static byte[]? Frame(Found found, byte[] bytes)
        {
            int prefix = found.Protocol == LegionProtocol.GoS ? 1 : 0;
            if (bytes.Length + prefix > found.OutputLength)
            {
                // Trailing zeros may go; anything else must fit.
                int used = bytes.Length;
                while (used > 0 && bytes[used - 1] == 0) used--;
                if (used + prefix > found.OutputLength)
                {
                    DebugLogger.Log($"[Legion] a {bytes.Length}-byte report doesn't fit the collection's {found.OutputLength}-byte output report");
                    return null;
                }
            }
            var report = new byte[found.OutputLength];
            Array.Copy(bytes, 0, report, prefix, Math.Min(bytes.Length, found.OutputLength - prefix));
            return report;
        }

        /// <summary>Reads input reports until one answers the command, or the timeout. Its data bytes, or null.</summary>
        private static byte[]? ReadReply(Found found, LegionCommand command)
        {
            long deadline = Environment.TickCount64 + ReplyTimeoutMs;
            var buffer = new byte[Math.Max(found.InputLength, LegionControllerReports.Length + 1)];
            for (int reads = 0; reads < 256; reads++)
            {
                int left = (int)(deadline - Environment.TickCount64);
                if (left <= 0) return null;
                Array.Clear(buffer);
                if (!Io(found.Handle, write: false, buffer, left, out int got) || got <= 0) return null;
                var report = buffer.AsSpan(0, got);
                if (LegionControllerReports.IsReply(found.Protocol, report, command))
                    return LegionControllerReports.ReplyData(found.Protocol, report);
            }
            return null;
        }

        /// <summary>
        /// One overlapped write or read with a timeout (the handle is opened overlapped): the I/O is cancelled when the
        /// time runs out, and waited for before its memory is freed.
        /// </summary>
        private static bool Io(SafeFileHandle h, bool write, byte[] data, int timeoutMs, out int transferred)
        {
            transferred = 0;
            IntPtr buffer = Marshal.AllocHGlobal(data.Length);
            IntPtr overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
            using var done = new ManualResetEvent(false);
            try
            {
                if (write) Marshal.Copy(data, 0, buffer, data.Length);
                Marshal.StructureToPtr(new NativeOverlapped { EventHandle = done.SafeWaitHandle.DangerousGetHandle() }, overlapped, false);
                bool ok = write
                    ? WriteFile(h, buffer, data.Length, IntPtr.Zero, overlapped)
                    : ReadFile(h, buffer, data.Length, IntPtr.Zero, overlapped);
                if (!ok && Marshal.GetLastWin32Error() != ErrorIoPending) return false;
                if (!done.WaitOne(timeoutMs))
                {
                    CancelIoEx(h, overlapped);
                    GetOverlappedResult(h, overlapped, out _, true);
                    return false;
                }
                if (!GetOverlappedResult(h, overlapped, out transferred, false)) return false;
                if (!write) Marshal.Copy(buffer, data, 0, Math.Min(transferred, data.Length));
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(overlapped);
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>
        /// Finds the configuration collection (see the class notes) and opens it for overlapped reading and writing.
        /// Logs what it found when that changes.
        /// </summary>
        private static Found? Open()
        {
            Found? fallback = null;
            foreach (var path in DevicePaths())
            {
                if (LegionControllerReports.ParsePath(path) is not { } ids) continue;
                if (LegionControllerReports.ProtocolFor(ids.Vid, ids.Pid) is not LegionProtocol protocol) continue;
                var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, FileFlagOverlapped, IntPtr.Zero);
                if (h.IsInvalid) { h.Dispose(); continue; }
                HidCaps caps = default;
                bool read = false;
                if (HidD_GetPreparsedData(h, out var pd))
                {
                    HidP_GetCaps(pd, out caps);
                    HidD_FreePreparsedData(pd);
                    read = true;
                }
                bool vendor = read && caps.UsagePage == 0xFFA0;
                bool match = protocol == LegionProtocol.GoS
                    // Handheld Companion picks the Go S's 0xFFA0 collection with 65-byte input and output reports.
                    ? vendor && caps.OutputReportByteLength == LegionControllerReports.Length + 1 && caps.InputReportByteLength == LegionControllerReports.Length + 1
                    : vendor && caps.Usage == 0x0001 && caps.OutputReportByteLength >= LegionControllerReports.Length;
                if (!match) { h.Dispose(); continue; }
                var found = new Found(path, protocol, ids.Pid, caps.OutputReportByteLength, caps.InputReportByteLength, h);
                // The Go S's configuration interface is 3: another matching collection is only kept in case it is missing.
                if (protocol == LegionProtocol.GoS && ids.Interface != 3)
                {
                    if (fallback == null) fallback = found;
                    else h.Dispose();
                    continue;
                }
                fallback?.Handle.Dispose();
                LogFound(found);
                return found;
            }
            if (fallback != null) LogFound(fallback);
            return fallback;
        }

        private static void LogFound(Found found)
        {
            string line = $"{found.Protocol} on {found.ProductId:X4} ({found.Path}), output {found.OutputLength} bytes, input {found.InputLength} bytes";
            if (line == _lastFound) return;
            _lastFound = line;
            DebugLogger.Log($"[Legion] controller configuration: {line}");
        }

        /// <summary>
        /// Some HID interface of a controller with these USB ids is present in Windows. On a Go or Go 2 the product id
        /// says the mode, so with <see cref="LegionSleepFacts.Gamepad"/>'s ids this says the controller is in Xbox mode
        /// even while its XInput gamepad is switched off (the vendor collection, interface 2, stays). A few milliseconds;
        /// opens nothing. Never throws.
        /// </summary>
        internal static bool AnyPresent(GamepadInterfaceIds ids)
        {
            try
            {
                foreach (var path in DevicePaths())
                    if (LegionControllerReports.ParsePath(path) is { } found && ids.Matches(found.Vid, found.Pid)) return true;
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] couldn't list the controller's HID interfaces: {ex.Message}"); }
            return false;
        }

        private static IEnumerable<string> DevicePaths()
        {
            HidD_GetHidGuid(out var guid);
            var set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x12);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) yield break;
            try
            {
                for (int i = 0; ; i++)
                {
                    var did = new DeviceInterfaceData { cbSize = Marshal.SizeOf<DeviceInterfaceData>() };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref did)) break;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                    var buf = Marshal.AllocHGlobal(size);
                    string? path = null;
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref did, buf, size, out _, IntPtr.Zero))
                            path = Marshal.PtrToStringUni(buf + 4);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                    if (path != null && (path.Contains("vid_17ef", StringComparison.OrdinalIgnoreCase)
                                         || path.Contains("vid_1a86", StringComparison.OrdinalIgnoreCase))) yield return path;
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        private const int ErrorIoPending = 997;
        private const uint FileFlagOverlapped = 0x40000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInterfaceData { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        private struct HidCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] private static extern bool HidD_FlushQueue(SafeFileHandle h);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, string? e, IntPtr p, int f);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr d, ref Guid g, int i, ref DeviceInterfaceData did);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref DeviceInterfaceData did, IntPtr buf, int size, out int req, IntPtr d);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int transferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);
    }
}
