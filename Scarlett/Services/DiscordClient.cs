using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// The player's own Discord app, for Quick access's Discord tiles: whether it is installed, whether it runs, its window,
    /// starting it, and pressing the keys the player set for its keybinds (DiscordRules). Nothing here talks to Discord
    /// or reads its data: the tiles do only what the player could do with Discord's window and a keyboard.
    /// </summary>
    internal static class DiscordClient
    {
        private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        /// <summary>
        /// The program of the first Discord build that is installed (Stable, then PTB, then Canary), in its newest app
        /// folder; null when none is. A few folder reads: asked where the tiles can show (GameMenuViewModel.ReadsDiscord)
        /// and when one is pressed.
        /// </summary>
        public static string? ProgramPath()
        {
            foreach (var build in DiscordRules.Builds)
            {
                try
                {
                    var folder = Path.Combine(LocalAppData, build);
                    if (!Directory.Exists(folder)) continue;
                    var app = DiscordRules.NewestAppFolder(Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OfType<string>());
                    if (app == null) continue;
                    var exe = Path.Combine(folder, app, build + ".exe");
                    if (File.Exists(exe)) return exe;
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Discord] {build} can't be looked at: {ex.Message}");
                }
            }
            return null;
        }

        private sealed record InstalledRead(bool Value, long At);
        private static volatile InstalledRead? _installed;

        /// <summary>
        /// Discord is installed (see <see cref="ProgramPath"/>), as looked at in the last 30 seconds: the card's tiles
        /// ask each time they are built.
        /// </summary>
        public static bool Installed
        {
            get
            {
                long now = Environment.TickCount64;
                if (_installed is { } read && now - read.At < 30_000) return read.Value;
                bool value = ProgramPath() != null;
                _installed = new InstalledRead(value, now);
                return value;
            }
        }

        /// <summary>The processes of every Discord build that runs.</summary>
        private static HashSet<int> ProcessIds()
        {
            var pids = new HashSet<int>();
            foreach (var build in DiscordRules.Builds)
            {
                Process[] found;
                try { found = Process.GetProcessesByName(build); }
                catch { continue; }
                foreach (var p in found)
                {
                    pids.Add(p.Id);
                    p.Dispose();
                }
            }
            return pids;
        }

        /// <summary>Discord runs: on screen, or kept in the tray.</summary>
        public static bool Running => ProcessIds().Count > 0;

        /// <summary>
        /// Discord's app window while it is shown (the biggest, if there are more), or zero: not running, kept in the
        /// tray, or only its overlay showing (DiscordRules.IsAppWindow).
        /// </summary>
        public static IntPtr Window()
        {
            var pids = ProcessIds();
            if (pids.Count == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (!pids.Contains((int)pid)) return true;
                if (!DiscordRules.IsAppWindow((uint)GetWindowLong(h, -20 /* GWL_EXSTYLE */), GetWindowTextLength(h))) return true;
                GetWindowRect(h, out var r);
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea) { bestArea = area; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        /// <summary>
        /// Start Discord, or, while it runs in the tray, have it show its window: a second start hands over to the
        /// running one, which comes up. Started through Explorer, as if opened from the desktop: a program Scarlett
        /// starts itself runs in Scarlett's package context, where Windows keeps new files it writes under AppData in a
        /// private copy, and Discord's must stay its own (as LosslessScaling.StartAsync does). False when it isn't
        /// installed or Explorer couldn't be asked.
        /// </summary>
        public static bool Start()
        {
            var exe = ProgramPath();
            if (exe == null)
            {
                DebugLogger.Log("[Discord] not installed; nothing to start");
                return false;
            }
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = true })?.Dispose();
                DebugLogger.Log($"[Discord] started {Path.GetFileName(exe)} through Explorer");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Discord] starting it failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Discord's window to the front if it is shown, else <see cref="Start"/> it (which brings a tray Discord up). For
        /// Settings, where Scarlett is in front and may hand the foreground on.
        /// </summary>
        public static void Show()
        {
            var window = Window();
            if (window != IntPtr.Zero) LaunchMonitor.BringToFront(window);
            else Start();
        }

        /// <summary>
        /// Press <paramref name="key"/> (DiscordRules.MuteKey and the others): Discord reacts to it wherever the focus
        /// is, as it does to any key set for a keybind. Whether Discord was muted before isn't known, so neither is what
        /// it is now.
        /// </summary>
        public static void Press(ushort key)
        {
            bool sent = CommandCenterBridge.Keys.SendWithScanCode(key, DiscordRules.ScanCode(key));
            DebugLogger.Log($"[Discord] pressed {DiscordRules.KeyName(key)}{(sent ? "" : " (Windows refused it)")}");
        }

        /// <summary>
        /// Whether Windows drops keys Scarlett presses while <paramref name="window"/> is in front: its program runs as
        /// administrator and Scarlett doesn't (Windows lets a program press keys only into programs at its own level or
        /// below). Only a program read as running as administrator counts (as Task Manager's Elevated column reads it):
        /// one whose elevation can't be read, as some anti-cheat makes a game, is pressed into as before. False for no
        /// window, or when Scarlett itself runs as administrator.
        /// </summary>
        public static bool RefusesKeys(IntPtr window)
        {
            if (window == IntPtr.Zero || Elevated(GetCurrentProcess(), out _) == true) return false;
            GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
            var process = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
            if (process == IntPtr.Zero) return false;
            try
            {
                bool? elevated = Elevated(process, out int error);
                if (elevated == null) DebugLogger.Log($"[Discord] elevation of process {pid} unread ({error})");
                return elevated == true;
            }
            finally { CloseHandle(process); }
        }

        /// <summary>The process's token's elevation (TokenElevation); null when the token can't be opened or read.</summary>
        private static bool? Elevated(IntPtr process, out int error)
        {
            error = 0;
            if (!OpenProcessToken(process, 0x0008 /*TOKEN_QUERY*/, out var token)) { error = Marshal.GetLastWin32Error(); return null; }
            try
            {
                if (!GetTokenInformation(token, 20 /*TokenElevation*/, out int elevation, sizeof(int), out _))
                {
                    error = Marshal.GetLastWin32Error();
                    return null;
                }
                return elevation != 0;
            }
            finally { CloseHandle(token); }
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        // GetWindowLong rather than GetWindowLongPtr: the extended style fits in 32 bits, and the x86 build has no ...Ptr export.
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
    }
}
