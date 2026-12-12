using Microsoft.Win32;
using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The video memory the graphics has now, as Windows reports it: the dedicated memory of the graphics adapter that
    /// has the most (on an Ally, what the firmware set aside at this start). Read once, without administrator rights:
    /// through DXGI, else from the display adapters' driver keys. Null when neither says.
    /// </summary>
    internal static class GpuMemoryInUse
    {
        private static readonly Lazy<long?> Read = new(() =>
        {
            long? bytes = FromDxgi() ?? FromRegistry();
            DebugLogger.Log($"[VideoMemory] in use now: {(bytes is long b ? $"{b / (1024 * 1024)} MB" : "unknown")}");
            return bytes;
        });

        /// <summary>MB, or null when Windows didn't say.</summary>
        public static long? Megabytes => Read.Value is long bytes && bytes > 0 ? (bytes + 512 * 1024) / (1024 * 1024) : null;

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        /// <summary>IDXGIFactory1.</summary>
        private static Guid FactoryId = new("770aae78-f26f-4dba-a829-253c83d1b387");

        // Places in the COM interfaces' method tables (dxgi.h): IUnknown's three, IDXGIObject's four, then their own.
        private const int ReleaseSlot = 2;
        private const int EnumAdapters1Slot = 12; // IDXGIFactory1
        private const int GetDesc1Slot = 10;      // IDXGIAdapter1
        private const int NotFound = unchecked((int)0x887A0002); // DXGI_ERROR_NOT_FOUND: no more adapters
        private const uint SoftwareAdapter = 2; // DXGI_ADAPTER_FLAG_SOFTWARE

        /// <summary>The largest dedicated memory of a hardware adapter, in bytes.</summary>
        private static unsafe long? FromDxgi()
        {
            IntPtr factory = IntPtr.Zero;
            try
            {
                if (CreateDXGIFactory1(ref FactoryId, out factory) < 0 || factory == IntPtr.Zero) return null;
                var enumAdapters = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(factory, EnumAdapters1Slot);
                // DXGI_ADAPTER_DESC1: the name (128 wide characters), four 32-bit ids, three sizes, the LUID and the flags.
                int sizesAt = 256 + 16;
                int flagsAt = sizesAt + 3 * IntPtr.Size + 8;
                byte* desc = stackalloc byte[512];
                long? best = null;
                for (uint i = 0; i < 16; i++)
                {
                    IntPtr adapter;
                    int hr = enumAdapters(factory, i, &adapter);
                    if (hr == NotFound || hr < 0 || adapter == IntPtr.Zero) break;
                    try
                    {
                        var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Slot(adapter, GetDesc1Slot);
                        new Span<byte>(desc, 512).Clear();
                        if (getDesc(adapter, desc) < 0) continue;
                        uint flags = *(uint*)(desc + flagsAt);
                        long dedicated = IntPtr.Size == 8 ? *(long*)(desc + sizesAt) : *(uint*)(desc + sizesAt);
                        if ((flags & SoftwareAdapter) != 0 || dedicated <= 0) continue;
                        if (best is not long b || dedicated > b) best = dedicated;
                    }
                    finally { Release(adapter); }
                }
                return best;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[VideoMemory] DXGI read failed: {ex.Message}");
                return null;
            }
            finally
            {
                if (factory != IntPtr.Zero) Release(factory);
            }
        }

        private static unsafe IntPtr Slot(IntPtr com, int slot) => (*(IntPtr**)com)[slot];

        private static unsafe void Release(IntPtr com) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(com, ReleaseSlot))(com);

        /// <summary>The largest memory size a display adapter's driver key records, in bytes.</summary>
        private static long? FromRegistry()
        {
            const string displayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(displayClass);
                if (root == null) return null;
                long? best = null;
                foreach (var name in root.GetSubKeyNames())
                {
                    if (name.Length != 4 || !int.TryParse(name, out _)) continue;
                    try
                    {
                        using var key = root.OpenSubKey(name);
                        long? size = key?.GetValue("HardwareInformation.qwMemorySize") switch
                        {
                            long l => l,
                            byte[] { Length: >= 8 } raw => BitConverter.ToInt64(raw, 0),
                            _ => null,
                        };
                        if (size is long s && s > 0 && (best is not long b || s > b)) best = s;
                    }
                    catch { } // a key this user can't open
                }
                return best;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[VideoMemory] registry read failed: {ex.Message}");
                return null;
            }
        }
    }
}
