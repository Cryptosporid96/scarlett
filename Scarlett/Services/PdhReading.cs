using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// One Windows performance data (PDH) query kept open, with its counters added once: each <see cref="Collect"/>
    /// asks only those counters' providers for a new sample. A .NET PerformanceCounter reads its whole counter category
    /// through the registry at every NextValue instead. A wildcard counter ("\GPU Adapter Memory(*)\Dedicated Usage")
    /// follows instances that come and go by itself. Made and used by one thread at a time; <see cref="Dispose"/> closes it.
    /// </summary>
    internal sealed class PdhReading : IDisposable
    {
        private IntPtr _query;
        private readonly IntPtr[] _counters;

        private PdhReading(IntPtr query, IntPtr[] counters) { _query = query; _counters = counters; }

        /// <summary>A query for these counter paths (English names), collected once so rate counters have a first sample; null if any path is refused.</summary>
        public static PdhReading? Open(params string[] paths)
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out var query) != 0) return null;
            var counters = new IntPtr[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                if (PdhAddEnglishCounter(query, paths[i], IntPtr.Zero, out counters[i]) != 0)
                {
                    PdhCloseQuery(query);
                    return null;
                }
            }
            PdhCollectQueryData(query);
            return new PdhReading(query, counters);
        }

        /// <summary>A new sample of every counter. False when PDH refused it.</summary>
        public bool Collect() => _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;

        /// <summary>Counter <paramref name="index"/>'s value from the last sample (percentages not capped at 100); null without a valid one.</summary>
        public double? Value(int index)
        {
            if (_query == IntPtr.Zero) return null;
            uint status = PdhGetFormattedCounterValue(_counters[index], FmtDouble | FmtNoCap100, IntPtr.Zero, out var value);
            return status == 0 && value.CStatus is 0 or 1 /*PDH_CSTATUS_VALID_DATA, NEW_DATA*/ ? value.Double : null;
        }

        /// <summary>The largest value among a wildcard counter's instances in the last sample; null without one.</summary>
        public double? Largest(int index)
        {
            if (_query == IntPtr.Zero) return null;
            uint size = 0;
            uint status = PdhGetFormattedCounterArray(_counters[index], FmtDouble, ref size, out _, IntPtr.Zero);
            if (status != MoreData || size == 0) return null;
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(_counters[index], FmtDouble, ref size, out uint count, buffer) != 0) return null;
                int stride = Marshal.SizeOf<FmtValueItem>();
                double? most = null;
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<FmtValueItem>(buffer + i * stride);
                    if (item.Value.CStatus is 0 or 1) most = Math.Max(most ?? double.MinValue, item.Value.Double);
                }
                return most;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }

        // ── PDH ─────────────────────────────────────────────────────────

        private const uint FmtDouble = 0x00000200, FmtNoCap100 = 0x00008000;
        private const uint MoreData = 0x800007D2; // PDH_MORE_DATA

        // PDH_FMT_COUNTERVALUE: a status, then the value's union (8-byte aligned).
        [StructLayout(LayoutKind.Explicit)]
        private struct FmtValue
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double Double;
        }

        // PDH_FMT_COUNTERVALUE_ITEM_W: the instance's name, then its value.
        [StructLayout(LayoutKind.Sequential)]
        private struct FmtValueItem
        {
            public IntPtr Name;
            public FmtValue Value;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out FmtValue value);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    }
}
