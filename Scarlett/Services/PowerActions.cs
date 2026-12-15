using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Scarlett.Services.Sleep;

namespace Scarlett.Services
{
    /// <summary>Sleep / restart / shut down.</summary>
    public static class PowerActions
    {
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
        private const uint WM_SYSCOMMAND = 0x0112;
        private static readonly IntPtr SC_MONITORPOWER = new(0xF170);

        /// <summary>
        /// Sleep the way this PC sleeps (<see cref="Way"/>). With Modern Standby (the handhelds) turning the display off
        /// is what the power button does, and lets Windows drop into its low-power sleep state. A PC with S3 standby
        /// instead (many desktops) is asked to suspend: there the display off alone leaves it awake.
        /// </summary>
        public static void Sleep()
        {
            if (Way == SleepWay.Suspend)
            {
                // A second press while the first is on its way, or the press that woke the PC (focus still on the Sleep
                // tile), would put it straight back to sleep.
                if (Interlocked.Exchange(ref _suspending, 1) == 1)
                {
                    DebugLogger.Log("[Power] sleep ignored: already suspending, or the PC has only just woken");
                    return;
                }
                DebugLogger.Log("[Power] sleep (S3 standby: suspending)");
                // SetSuspendState only returns once the PC is awake again: never on the UI thread.
                _ = Task.Run(Suspend);
                return;
            }
            DebugLogger.Log("[Power] sleep");
            SendMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));
        }

        /// <summary>How Sleep puts this PC to sleep, from the sleep states Windows reports (read once, logged once).</summary>
        internal static SleepWay Way => _way.Value;

        private static readonly Lazy<SleepWay> _way = new(() =>
        {
            var (modernStandby, s3) = SleepStates();
            var way = SleepWays.For(modernStandby, s3);
            string known(bool? b) => b switch { true => "yes", false => "no", null => "unknown" };
            DebugLogger.Log($"[Power] sleep states: Modern Standby {known(modernStandby)}, S3 {known(modernStandby == null ? (bool?)null : s3)}; Sleep {(way == SleepWay.Suspend ? "suspends" : "turns the screen off")}");
            return way;
        });

        /// <summary>
        /// Modern Standby (AoAc) and S3 (SystemS3) from GetPwrCapabilities, as <c>powercfg /a</c> lists them; null and
        /// false when they can't be read. Read from SYSTEM_POWER_CAPABILITIES by offset: SystemS3 is byte 5, AoAc byte 20.
        /// </summary>
        private static (bool? ModernStandby, bool S3) SleepStates()
        {
            var caps = Marshal.AllocHGlobal(PowerCapabilitiesSize);
            try
            {
                for (int i = 0; i < PowerCapabilitiesSize; i++) Marshal.WriteByte(caps, i, 0);
                if (!GetPwrCapabilities(caps))
                {
                    DebugLogger.Log($"[Power] couldn't read the sleep states ({Marshal.GetLastWin32Error()})");
                    return (null, false);
                }
                return (Marshal.ReadByte(caps, 20) != 0, Marshal.ReadByte(caps, 5) != 0);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] couldn't read the sleep states: {ex.Message}");
                return (null, false);
            }
            finally { Marshal.FreeHGlobal(caps); }
        }

        /// <summary>
        /// S3 standby. Back here once the PC wakes. If Windows refuses (a hypervisor holding it off, say), the screen
        /// goes off as Sleep did before, bounded: a frozen game must not hold the request up.
        /// </summary>
        private static void Suspend()
        {
            try { SuspendOnce(); }
            finally
            {
                // As the handheld flow's WakePressGuard: a press this soon after waking is the wake press itself.
                Thread.Sleep(WakePressGuard);
                Volatile.Write(ref _suspending, 0);
            }
        }

        private static int _suspending;
        private static readonly TimeSpan WakePressGuard = TimeSpan.FromMilliseconds(1500);

        private static void SuspendOnce()
        {
            try
            {
                EnableShutdownPrivilege();
                if (SetSuspendState(false, false, false))
                {
                    DebugLogger.Log("[Power] woke from S3 standby");
                    return;
                }
                DebugLogger.Log($"[Power] suspending failed ({Marshal.GetLastWin32Error()}); turning the screen off instead");
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] suspending failed: {ex.Message}; turning the screen off instead"); }
            SleepBounded(TimeSpan.FromMilliseconds(2500));
        }

        /// <summary>SetSuspendState needs the shutdown privilege switched on in Scarlett's own token (users have it, off).</summary>
        private static void EnableShutdownPrivilege()
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0020 /*TOKEN_ADJUST_PRIVILEGES*/ | 0x0008 /*TOKEN_QUERY*/, out var token)) return;
            try
            {
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out long luid)) return;
                var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 0x00000002 /*SE_PRIVILEGE_ENABLED*/ };
                AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(token); }
        }

        /// <summary>SYSTEM_POWER_CAPABILITIES is 76 bytes; room to spare.</summary>
        private const int PowerCapabilitiesSize = 128;

        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool GetPwrCapabilities(IntPtr capabilities);

        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool wakeupEventsDisabled);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TokenPrivileges
        {
            public uint Count;
            public long Luid;
            public uint Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, uint length, IntPtr previous, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>
        /// The same request, posted to one of Scarlett's own windows instead of broadcast to every window. A game frozen
        /// by Quick Resume can't answer a broadcast: it would hold the broadcast up, and act on it (sleeping the device
        /// again) the moment it is resumed.
        /// </summary>
        public static bool SleepFrom(IntPtr ownWindow)
        {
            if (ownWindow == IntPtr.Zero) return false;
            DebugLogger.Log("[Power] sleep (own window)");
            return PostMessage(ownWindow, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));
        }

        /// <summary>
        /// The broadcast, but never stuck: a hung window is skipped and none holds it longer than <paramref name="perWindow"/>.
        /// Still not for when games are frozen: a frozen game keeps the request even after the wait for it is over, and
        /// acts on it when it is resumed. Off the UI thread.
        /// </summary>
        public static void SleepBounded(TimeSpan perWindow)
        {
            DebugLogger.Log("[Power] sleep (every window, bounded)");
            SendMessageTimeout(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2), 0x0002 /*SMTO_ABORTIFHUNG*/, (uint)perWindow.TotalMilliseconds, out _);
        }

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        /// <summary>Whether this PC can hibernate at all (the hibernation file exists and the firmware supports it).</summary>
        public static bool CanHibernate
        {
            get
            {
                try { return IsPwrHibernateAllowed(); }
                catch { return false; }
            }
        }

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool IsPwrHibernateAllowed();

        public static void Restart() => Shutdown("/r /t 0");

        public static void ShutDown() => Shutdown("/s /hybrid /t 0");

        private static void Shutdown(string args)
        {
            DebugLogger.Log($"[Power] shutdown {args}");
            Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });
        }
    }
}
