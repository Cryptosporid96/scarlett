using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services.FrameLimiter
{
    /// <summary>
    /// The Windows calls of the frame limiter: looking inside a game's process and loading the library into it. Each
    /// step opens the process with only the rights it needs, and every failure comes back as a result, never an
    /// exception. A game that runs as administrator, or as a protected process, simply can't be opened: "Can't limit
    /// this game". A load is one remote thread calling LoadLibraryW, never retried here.
    /// </summary>
    internal static class LimiterInjector
    {
        private const uint QueryLimited = 0x1000, QueryInformation = 0x0400, VmRead = 0x0010, VmWrite = 0x0020,
            VmOperation = 0x0008, CreateThread = 0x0002, Synchronize = 0x00100000;
        private const ushort MachineUnknown = 0, MachineAmd64 = 0x8664, MachineI386 = 0x014c;
        private const uint WaitObject0 = 0, WaitTimeout = 0x102;
        private const uint MemCommit = 0x1000, MemReserve = 0x2000, MemRelease = 0x8000, PageReadWrite = 0x04;
        private const uint ListModulesAll = 0x03;

        /// <summary>How long a load may take before it is given up on (the library's own start does little).</summary>
        private const uint LoadTimeoutMs = 5000;

        internal enum Bits { Unknown, X64, X86, Other }

        /// <summary>What a look inside a game's process found. <see cref="Opened"/> false: it couldn't be opened or read.</summary>
        internal sealed record Look(bool Opened, Bits Bitness, long Started, IReadOnlyList<string>? Modules, string? Error);

        /// <summary>When a process started (FILETIME), or 0: tells a process from a later one given the same id.</summary>
        public static long StartOf(int pid)
        {
            IntPtr h = OpenProcess(QueryLimited, false, (uint)pid);
            if (h == IntPtr.Zero) return 0;
            try { return GetProcessTimes(h, out long created, out _, out _, out _) ? created : 0; }
            finally { CloseHandle(h); }
        }

        /// <summary>Whether the process has ended (or can't be looked at any more).</summary>
        public static bool Ended(int pid, long started)
        {
            if (started == 0) return true;
            return StartOf(pid) != started;
        }

        /// <summary>
        /// Bitness first, with the least right there is (query limited); then the names of the libraries it has loaded,
        /// with query and read. Either refused: not opened.
        /// </summary>
        public static Look Inspect(int pid)
        {
            IntPtr limited = OpenProcess(QueryLimited, false, (uint)pid);
            if (limited == IntPtr.Zero) return new(false, Bits.Unknown, 0, null, $"open for a look refused ({Marshal.GetLastWin32Error()})");
            Bits bits;
            long started;
            try
            {
                if (!GetProcessTimes(limited, out started, out _, out _, out _)) started = 0;
                if (!IsWow64Process2(limited, out ushort process, out ushort native))
                    return new(false, Bits.Unknown, started, null, $"bitness not read ({Marshal.GetLastWin32Error()})");
                // Not under WOW64 means native: 64-bit on an x64 machine. Under WOW64, a 32-bit x86 game.
                bits = process == MachineUnknown ? (native == MachineAmd64 ? Bits.X64 : Bits.Other)
                    : process == MachineI386 ? Bits.X86 : Bits.Other;
            }
            finally { CloseHandle(limited); }
            if (bits != Bits.X64) return new(true, bits, started, null, null);

            IntPtr read = OpenProcess(QueryInformation | VmRead, false, (uint)pid);
            if (read == IntPtr.Zero) return new(false, bits, started, null, $"open to list its libraries refused ({Marshal.GetLastWin32Error()})");
            try
            {
                var modules = Modules(read, out string? error);
                return modules == null ? new(false, bits, started, null, error) : new(true, bits, started, modules, null);
            }
            finally { CloseHandle(read); }
        }

        private static List<string>? Modules(IntPtr process, out string? error)
        {
            error = null;
            var handles = new IntPtr[512];
            for (int attempt = 0; attempt < 2; attempt++)
            {
                uint size = (uint)(handles.Length * IntPtr.Size);
                if (!K32EnumProcessModulesEx(process, handles, size, out uint needed, ListModulesAll))
                {
                    error = $"its libraries not listed ({Marshal.GetLastWin32Error()})";
                    return null;
                }
                if (needed > size)
                {
                    handles = new IntPtr[needed / IntPtr.Size + 64];
                    continue;
                }
                var names = new List<string>();
                var name = new StringBuilder(260);
                for (int i = 0; i < needed / IntPtr.Size; i++)
                {
                    name.Clear();
                    if (K32GetModuleBaseNameW(process, handles[i], name, (uint)name.Capacity) > 0) names.Add(name.ToString());
                }
                return names;
            }
            error = "its libraries kept changing while listed";
            return null;
        }

        /// <summary>
        /// Loads the library at <paramref name="path"/> into the process: the path written into the game's memory, one
        /// thread started there at LoadLibraryW, a wait of at most <see cref="LoadTimeoutMs"/>, the memory freed. Null
        /// when it loaded; otherwise what went wrong. A thread that doesn't finish in time keeps its memory (it may
        /// still read the path) and is reported as a failure.
        /// </summary>
        public static string? Load(int pid, string path)
        {
            IntPtr loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            if (loadLibrary == IntPtr.Zero) return "LoadLibraryW not found";
            IntPtr process = OpenProcess(CreateThread | VmOperation | VmWrite | VmRead | QueryInformation | Synchronize, false, (uint)pid);
            if (process == IntPtr.Zero) return $"open to load refused ({Marshal.GetLastWin32Error()})";
            IntPtr remote = IntPtr.Zero;
            IntPtr thread = IntPtr.Zero;
            bool free = true;
            try
            {
                byte[] bytes = Encoding.Unicode.GetBytes(path + "\0");
                remote = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)bytes.Length, MemCommit | MemReserve, PageReadWrite);
                if (remote == IntPtr.Zero) return $"memory in the game not allocated ({Marshal.GetLastWin32Error()})";
                if (!WriteProcessMemory(process, remote, bytes, (UIntPtr)bytes.Length, out UIntPtr written) || (int)written != bytes.Length)
                    return $"the path not written into the game ({Marshal.GetLastWin32Error()})";
                thread = CreateRemoteThread(process, IntPtr.Zero, UIntPtr.Zero, loadLibrary, remote, 0, out _);
                if (thread == IntPtr.Zero) return $"no thread started in the game ({Marshal.GetLastWin32Error()})";
                uint waited = WaitForSingleObject(thread, LoadTimeoutMs);
                if (waited == WaitTimeout)
                {
                    free = false;
                    return $"the load didn't finish in {LoadTimeoutMs / 1000} s";
                }
                if (waited != WaitObject0) return $"the load couldn't be waited on ({Marshal.GetLastWin32Error()})";
                // The thread's exit code is the low half of the module handle LoadLibraryW returned: 0 means it failed
                // (blocked by Windows' code integrity, a game's own policy, or the file unreadable to the game).
                if (!GetExitCodeThread(thread, out uint code)) return $"the load's result not read ({Marshal.GetLastWin32Error()})";
                return code == 0 ? "Windows didn't load the library in the game" : null;
            }
            finally
            {
                if (thread != IntPtr.Zero) CloseHandle(thread);
                if (remote != IntPtr.Zero && free) VirtualFreeEx(process, remote, UIntPtr.Zero, MemRelease);
                CloseHandle(process);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool K32EnumProcessModulesEx(IntPtr process, [Out] IntPtr[] modules, uint size, out uint needed, uint filter);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern uint K32GetModuleBaseNameW(IntPtr process, IntPtr module, StringBuilder name, uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint type);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, UIntPtr size, out UIntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateRemoteThread(IntPtr process, IntPtr attributes, UIntPtr stack, IntPtr start, IntPtr parameter, uint flags, out uint threadId);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeThread(IntPtr thread, out uint code);
    }
}
