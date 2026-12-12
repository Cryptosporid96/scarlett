using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// Whether a window is on the device's own screen (not a TV or monitor). The tour only points at the handheld's
    /// physical buttons from the built-in screen: on an external display, "over there" means nothing. A handheld fits
    /// its screens to an external display (see <see cref="InterfaceScale"/>).
    /// </summary>
    internal static class BuiltInDisplay
    {
        private const uint QdcOnlyActivePaths = 2, MonitorDefaultToNearest = 2;
        private const int GetSourceName = 1, PathSize = 72, ModeSize = 64;
        private const uint TechInternal = 0x80000000, TechDisplayPortEmbedded = 11, TechUdiEmbedded = 13;

        /// <summary>True when the window's monitor is an internal panel. False when unsure.</summary>
        public static bool Contains(IntPtr hwnd) => Internal(hwnd) == true;

        /// <summary>True when the window's monitor is known to be an external one (a monitor or TV). False when unsure.</summary>
        public static bool IsExternal(IntPtr hwnd) => Internal(hwnd) == false;

        // The last monitor looked up (its device name and rectangle) and what it was. Layout asks on every measure of
        // the window's root, so the display configuration is only queried again when the window is on another monitor
        // or that monitor changed size (docked, undocked, another mode).
        private static readonly object CacheLock = new();
        private static (string Device, int L, int T, int R, int B)? _cachedMonitor;
        private static bool? _cachedInternal;

        /// <summary>Whether the window's monitor is an internal panel: null when it can't be told.</summary>
        private static bool? Internal(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            try
            {
                var monitor = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
                if (!GetMonitorInfo(MonitorFromWindow(hwnd, MonitorDefaultToNearest), ref monitor)) return null;
                var key = (monitor.Device, monitor.L1, monitor.T1, monitor.R1, monitor.B1);
                lock (CacheLock)
                {
                    if (_cachedMonitor == key) return _cachedInternal;
                }
                bool? found = Query(monitor.Device);
                DebugLogger.Log($"[Display] {monitor.Device} ({monitor.R1 - monitor.L1}x{monitor.B1 - monitor.T1}) is "
                    + (found switch { true => "the built-in screen", false => "an external display", _ => "not found among the active displays" }));
                lock (CacheLock)
                {
                    _cachedMonitor = key;
                    _cachedInternal = found;
                }
                return found;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Display] built-in check failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Whether the GDI display <paramref name="device"/> shows on an internal panel: null when it isn't among the
        /// active paths. A duplicated desktop shows one source on several targets: any internal one makes it the built-in screen.
        /// </summary>
        private static bool? Query(string device)
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0) return null;
            var paths = new byte[pathCount * PathSize];
            var modes = new byte[modeCount * ModeSize];
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return null;

            bool? found = null;
            for (int i = 0; i < pathCount; i++)
            {
                int at = i * PathSize;
                var name = new SourceDeviceName
                {
                    Type = GetSourceName,
                    Size = Marshal.SizeOf<SourceDeviceName>(),
                    AdapterLow = BitConverter.ToUInt32(paths, at),
                    AdapterHigh = BitConverter.ToInt32(paths, at + 4),
                    Id = BitConverter.ToUInt32(paths, at + 8),
                };
                if (DisplayConfigGetDeviceInfo(ref name) != 0) continue;
                if (!string.Equals(name.GdiName, device, StringComparison.OrdinalIgnoreCase)) continue;
                uint technology = BitConverter.ToUInt32(paths, at + 20 + 16); // targetInfo.outputTechnology
                if (technology is TechInternal or TechDisplayPortEmbedded or TechUdiEmbedded) return true;
                found = false;
            }
            return found;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public int Size;
            public int L1, T1, R1, B1, L2, T2, R2, B2;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SourceDeviceName
        {
            public int Type, Size;
            public uint AdapterLow;
            public int AdapterHigh;
            public uint Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
        }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
        [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, byte[] paths, ref uint modeCount, byte[] modes, IntPtr topology);
        [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName request);
    }
}
