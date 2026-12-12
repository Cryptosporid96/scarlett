using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Swallows the stand-in keys the controller chip types for buttons kept back from the game while a
    /// Secondary-function paddle is held (see <see cref="SecondarySilence"/>), and says which of them are down, which is
    /// how Scarlett sees those buttons pressed then. A low-level keyboard hook on a thread of its own that does nothing
    /// else, since Windows calls it for every key pressed anywhere and drops a hook that answers late. It is set while
    /// the map in front has buttons to keep back (<see cref="Arm"/>), and takes only keys it was given for the current
    /// hold (<see cref="Use"/>) that no program sent (keys Scarlett itself presses pass), plus the key-up of a key it
    /// took the key-down of. It goes with Scarlett's process.
    /// </summary>
    internal static class SecondaryKeyHook
    {
        private const int WH_KEYBOARD_LL = 13;
        private const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_APP = 0x8000;
        private const int LLKHF_INJECTED = 0x10;

        private static readonly object Gate = new();
        private static readonly HookProc Proc = OnKey; // kept alive: Windows holds only a pointer to it
        private static Thread? _thread;
        private static uint _threadId;
        private static bool _armed, _failed;

        /// <summary>Per virtual key: 1 while it is a stand-in of the current hold. Read by the hook's thread.</summary>
        private static readonly int[] InUse = new int[256];
        /// <summary>Per virtual key: 1 while its key-down was taken and its key-up hasn't come. Written by the hook's thread.</summary>
        private static readonly int[] Down = new int[256];
        private static int _token, _swallowed;

        // The hook's thread only.
        private static IntPtr _hook;

        /// <summary>Set the hook (on) or take it away. Any thread; returns at once.</summary>
        internal static void Arm(bool on)
        {
            lock (Gate)
            {
                if (_armed == on) return;
                _armed = on;
                if (_failed) return;
                if (_thread == null)
                {
                    if (!on) return;
                    using var ready = new ManualResetEventSlim();
                    var thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "SecondaryKeyHook", Priority = ThreadPriority.AboveNormal };
                    thread.Start();
                    // The thread has to have its message queue before anything can be posted to it.
                    if (!ready.Wait(1000))
                    {
                        _failed = true;
                        DebugLogger.Log("[Keys] buttons can't be kept back from the game: the key hook's thread didn't start");
                        return;
                    }
                    _thread = thread;
                }
                if (!PostThreadMessage(_threadId, WM_APP, IntPtr.Zero, IntPtr.Zero))
                    DebugLogger.Log($"[Keys] the key hook's thread can't be reached ({Marshal.GetLastWin32Error()})");
            }
        }

        /// <summary>Whether the hook is set and working, so the chip may be given stand-in keys.</summary>
        internal static bool Ready => Volatile.Read(ref _hook) != IntPtr.Zero;

        /// <summary>
        /// A hold starts: take these keys from now on. Keys seen down before are forgotten (the chip may not have sent
        /// their key-up when the hold before ended). Returns a token for <see cref="Stop"/>.
        /// </summary>
        internal static int Use(IEnumerable<ushort> keys)
        {
            lock (Gate)
            {
                for (int i = 0; i < 256; i++) { Volatile.Write(ref InUse[i], 0); Volatile.Write(ref Down[i], 0); }
                foreach (var key in keys) Volatile.Write(ref InUse[key & 0xFF], 1);
                return ++_token;
            }
        }

        /// <summary>
        /// The hold <paramref name="token"/> started has ended and the chip has its map back: stop taking new key-downs.
        /// Nothing happens when another hold has started since. Key-ups of keys taken down are still taken.
        /// </summary>
        internal static void Stop(int token)
        {
            lock (Gate)
            {
                if (token != _token) return;
                for (int i = 0; i < 256; i++) Volatile.Write(ref InUse[i], 0);
            }
        }

        /// <summary>Whether a stand-in key is held now (its key-down was taken, its key-up hasn't come).</summary>
        internal static bool IsDown(ushort key) => Volatile.Read(ref Down[key & 0xFF]) != 0;

        private static void Run(ManualResetEventSlim ready)
        {
            _threadId = GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // makes the queue
            ready.Set();
            try
            {
                Apply();
                while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
                    if (message.Message == WM_APP) Apply();
            }
            catch (Exception ex) { DebugLogger.Log($"[Keys] key hook: {ex.GetType().Name} {ex.Message}"); }
            finally { Unhook(); }
        }

        /// <summary>Set the hook when armed, take it away when not. The hook's thread.</summary>
        private static void Apply()
        {
            bool wanted;
            lock (Gate) wanted = _armed;
            if (wanted && _hook == IntPtr.Zero)
            {
                _swallowed = 0;
                var hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero)
                    DebugLogger.Log($"[Keys] buttons can't be kept back from the game: the key hook was refused ({Marshal.GetLastWin32Error()})");
                Volatile.Write(ref _hook, hook);
            }
            else if (!wanted) Unhook();
        }

        private static void Unhook()
        {
            if (_hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_hook);
            Volatile.Write(ref _hook, IntPtr.Zero);
            for (int i = 0; i < 256; i++) Volatile.Write(ref Down[i], 0);
            if (_swallowed > 0) DebugLogger.Log($"[Keys] stand-in keys taken from the game: {_swallowed}");
        }

        /// <summary>Called by Windows on the hook's thread for every key event, before any program sees it.</summary>
        private static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0)
                {
                    int key = Marshal.ReadInt32(lParam) & 0xFF;            // KBDLLHOOKSTRUCT.vkCode
                    int flags = Marshal.ReadInt32(lParam, 8);              // KBDLLHOOKSTRUCT.flags
                    uint message = (uint)wParam.ToInt64();
                    if ((flags & LLKHF_INJECTED) == 0)
                    {
                        if (message is WM_KEYDOWN or WM_SYSKEYDOWN && (Volatile.Read(ref InUse[key]) != 0 || Volatile.Read(ref Down[key]) != 0))
                        {
                            Volatile.Write(ref Down[key], 1);
                            _swallowed++;
                            return (IntPtr)1;
                        }
                        if (message is WM_KEYUP or WM_SYSKEYUP && Volatile.Read(ref Down[key]) != 0)
                        {
                            Volatile.Write(ref Down[key], 0);
                            return (IntPtr)1;
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct Msg
        {
            public IntPtr Window;
            public uint Message;
            public IntPtr WParam, LParam;
            public uint Time;
            public int X, Y;
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, IntPtr window, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out Msg message, IntPtr window, uint min, uint max, uint remove);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool PostThreadMessage(uint thread, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }
}
