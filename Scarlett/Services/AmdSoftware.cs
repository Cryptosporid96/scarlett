using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using Scarlett.Services.Library;

namespace Scarlett.Services
{
    /// <summary>
    /// AMD Software's background: AMDRSServ.exe, started by RadeonSoftware.exe. Some drivers only take a 3D setting
    /// change through it. On the Legion Go 2 (Lenovo's driver 32.0.23033.5002, AMD Software from the Microsoft Store),
    /// ADLX turned AFMF down with ADLX_FAIL (3) while AMD Software wasn't running, and took it while it was
    /// (2026-12-12). There AMD Software only stays running once it has been opened: its sign-in start ends again.
    /// <see cref="AmdGraphics"/> starts it here, without a window, when the driver turns a change down.
    /// </summary>
    internal static class AmdSoftware
    {
        /// <summary>The Microsoft Store package's app (what Start shows as "AMD Software").</summary>
        internal const string StoreApp = "AdvancedMicroDevicesInc-2.AMDRadeonSoftware_0a9344xs7nr4m!AMDRadeonsoftwareUWP";

        /// <summary>The Store package's execution alias: present while the package is installed for this user.</summary>
        private const string StoreAlias = "launcherrsxruntimeuwp.exe";

        /// <summary>
        /// What Windows' sign-in start passes RadeonSoftware.exe (the Store package's LauncherRSXRuntime runs
        /// "Radeonsoftware.exe atlogon rebootstartup"; desktop installs start it the same way): no window.
        /// </summary>
        internal const string QuietSwitch = "atlogon";

        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

        internal enum Install { None, Desktop, Store }

        /// <summary>AMDRSServ.exe in this session.</summary>
        internal static bool ServiceRunning => Running("AMDRSServ");

        /// <summary>
        /// Which AMD Software there is: the desktop install (Adrenalin from AMD or the device maker, as on the ROG Ally)
        /// wins over the Store one when both are there.
        /// </summary>
        internal static Install Installed(out string? desktopExe)
        {
            desktopExe = DesktopExe();
            if (desktopExe != null) return Install.Desktop;
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", StoreAlias);
            return File.Exists(alias) ? Install.Store : Install.None;
        }

        /// <summary>
        /// Starts AMD Software without a window or focus and waits up to 10 seconds for AMDRSServ. Blocks: call it off the
        /// UI thread. True once the service runs.
        /// </summary>
        internal static bool StartQuietly()
        {
            if (ServiceRunning) return true;
            var install = Installed(out var exe);
            var started = Stopwatch.StartNew();
            try
            {
                switch (install)
                {
                    case Install.Desktop:
                        using (Process.Start(new ProcessStartInfo(exe!, QuietSwitch) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })) { }
                        break;
                    case Install.Store:
                        GameLaunchOptions.ActivatePackagedApp(StoreApp, QuietSwitch, quiet: true);
                        break;
                    default:
                        DebugLogger.Log("[AMD] AMD Software isn't installed: nothing to start");
                        return false;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[AMD] starting AMD Software ({install}) failed: {ex.Message}");
                return false;
            }
            while (started.Elapsed < Wait)
            {
                if (ServiceRunning)
                {
                    DebugLogger.Log($"[AMD] AMD Software ({install}) started; its service ran after {started.ElapsedMilliseconds} ms");
                    Thread.Sleep(Settle); // the service's own start-up before it answers the driver
                    return true;
                }
                Thread.Sleep(250);
            }
            DebugLogger.Log($"[AMD] AMD Software ({install}) started, but its service didn't run within {Wait.TotalSeconds:0} s (RadeonSoftware {(Running("RadeonSoftware") ? "running" : "not running")})");
            return false;
        }

        /// <summary>RadeonSoftware.exe of a desktop install, from AMD's install key or the usual folder.</summary>
        private static string? DesktopExe()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ATI Technologies\Install\CNext");
                if (key?.GetValue("InstallDir") is string dir && !string.IsNullOrWhiteSpace(dir))
                {
                    string exe = Path.Combine(dir, "RadeonSoftware.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
            catch { }
            string usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AMD", "CNext", "CNext", "RadeonSoftware.exe");
            return File.Exists(usual) ? usual : null;
        }

        private static bool Running(string name)
        {
            var found = Process.GetProcessesByName(name);
            try
            {
                int session = Process.GetCurrentProcess().SessionId;
                foreach (var p in found)
                {
                    try { if (p.SessionId == session) return true; }
                    catch { }
                }
                return false;
            }
            finally { foreach (var p in found) p.Dispose(); }
        }
    }
}
