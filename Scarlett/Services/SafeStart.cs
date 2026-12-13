using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// The loop breaker. When Scarlett ends without closing properly (a crash, or ended from outside) it is started again
    /// by the power button daemon or Windows' Xbox mode, behind the game that was running. If something Scarlett does for
    /// that game brings it down again, that repeats for as long as the game runs. So each run leaves a marker
    /// (LocalState\run-marker) that every clean exit removes; a start that finds one notes the game in front in
    /// LocalState\unclean-starts.json, and once that has happened <see cref="SafeStartRules.Needed"/> times within
    /// <see cref="SafeStartRules.Window"/> with the same game in front, this run is a safe start: the optional work done
    /// for the game in front (the frame counter and overlay, game presets, the AMD driver features, the external
    /// controller switch, the live achievement checks, the controller's mapping and lighting writes) is held back, each at
    /// its own entry point, which reads <see cref="Active"/>. The player keeps the game, Scarlett stays up, and one
    /// notice says so. Decided once in Program.Main, before anything else starts, and never saved to the settings: the next
    /// start decides afresh. A clean exit also empties the list, as the loop is over then.
    /// </summary>
    internal static class SafeStart
    {
        private const string MarkerName = "run-marker", ListName = "unclean-starts.json";

        /// <summary>This run holds back the optional in-game work. Set once in Program.Main; read anywhere.</summary>
        public static bool Active { get; private set; }

        /// <summary>The program in front when this run started, as counted (SafeStartRules.GameKey): "" for no game.</summary>
        public static string Game { get; private set; } = "";

        private static string? _program;
        private static int _frontPid;
        private static SafeStartDecision _decision;
        private static int _ended;

        private static string Folder => Windows.Storage.ApplicationData.Current.LocalFolder.Path;

        /// <summary>
        /// Program.Main, in the one running instance, before the app starts: this run's marker goes down first (so a run
        /// ended from here on is caught), then the run before is looked at. Small files only; never throws.
        /// </summary>
        public static void Begin()
        {
            try
            {
                string marker = Path.Combine(Folder, MarkerName);
                string version = Version();
                bool unclean = File.Exists(marker);
                var left = unclean ? SafeStartRules.ReadMarker(ReadText(marker)) : null;
                File.WriteAllText(marker, SafeStartRules.WriteMarker(new RunMarker(Environment.ProcessId, DateTime.UtcNow, version)));
                if (!unclean) return;
                string list = Path.Combine(Folder, ListName);
                if (SafeStartRules.EndedForUpdate(left, version))
                {
                    DebugLogger.Log($"[SafeStart] the last run ({left?.Version}) ended for an update to {version}; not counted");
                    File.Delete(list);
                    return;
                }

                var (program, pid) = ProgramInFront();
                _program = program;
                _frontPid = pid;
                Game = SafeStartRules.GameKey(program, Environment.ProcessPath ?? "", Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                var now = DateTime.UtcNow;
                var starts = SafeStartRules.Add(SafeStartRules.ReadList(ReadText(list)), new UncleanStart(now, Game));
                File.WriteAllText(list, SafeStartRules.WriteList(starts));
                _decision = SafeStartRules.Decide(starts, now, Game);
                Active = _decision.On;
                // A safe start says what it holds once the device is known (LogHeld); anything less is said here.
                if (!Active)
                    DebugLogger.Log($"[SafeStart] last run ended uncleanly (game in front: {(Game.Length > 0 ? Game : "none")}); "
                        + $"{SafeStartRules.Recent(starts, now)} in the last {SafeStartRules.Window.TotalMinutes:0} min");
            }
            catch (Exception ex) { DebugLogger.Log($"[SafeStart] the start check failed: {ex.Message}"); }
        }

        /// <summary>
        /// A clean exit (MainWindow.ShutDown, App.ExitApp and RestartApp, Windows ending the session, Scarlett Setup
        /// taking over for an update): the marker goes, and with it the list of unclean starts. Once per run; never throws.
        /// </summary>
        public static void EndRun(string why)
        {
            if (Interlocked.Exchange(ref _ended, 1) == 1) return;
            try
            {
                File.Delete(Path.Combine(Folder, MarkerName));
                File.Delete(Path.Combine(Folder, ListName));
                DebugLogger.Log($"[SafeStart] clean exit: {why}");
            }
            catch (Exception ex) { DebugLogger.Log($"[SafeStart] the run marker couldn't be removed ({why}): {ex.Message}"); }
        }

        /// <summary>
        /// MainWindow, before the services start: the one log line of a safe start, naming what is held on this device.
        /// </summary>
        public static void LogHeld()
        {
            if (!Active) return;
            var held = new List<string> { "frame counter", "overlay", "game presets", "ADLX" };
            if (ExternalControllerSwitch.Available) held.Add("external controller switch");
            held.Add("live achievements");
            var config = Handheld.Current.ControllerConfig;
            if (GameControllerMapping.HardwareRemappingAvailable || config?.Vibration != null) held.Add("controller chip writes");
            if (config?.BackButtons != null) held.Add("controller back button writes");
            if (AllyLighting.Supported || XboxButtonLight.Supported) held.Add("lighting writes");
            DebugLogger.Log($"[SafeStart] on: {_decision.Count} unclean exits in {_decision.Span.TotalMinutes:0.0} min with {Game} in front; "
                + $"held: {string.Join(", ", held)}");
        }

        /// <summary>The notice for a safe start, with the game's name: the library's when it is a library game, else its program's.</summary>
        public static string NoticeText()
        {
            string? name = null;
            try { name = _frontPid > 4 ? PowerService.GameForForegroundProcess(_frontPid)?.Name : null; }
            catch (Exception ex) { DebugLogger.Log($"[SafeStart] the game in front wasn't looked up: {ex.Message}"); }
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(_program ?? Game);
            return L10n.Format("SafeStartNotice", name);
        }

        private static string? ReadText(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static string Version()
        {
            try
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
            }
            catch (Exception) { return ""; }
        }

        /// <summary>
        /// The program whose window is in front, and its process (a Store app's window is a frame of ApplicationFrameHost:
        /// the app inside it, as DesktopControlsService reads it). Null when there's no window or it can't be read. A
        /// window that doesn't answer still counts as its program: a game that is slow, or not answering, just after a
        /// resume is when restarts like these happen, so leaving it out would leave out the case this is for. For the same
        /// reason the window Windows shows in place of one that doesn't answer (its "not responding" ghost, which belongs
        /// to Windows) counts as the window it stands for. (The power button daemon doesn't put a window that doesn't
        /// answer back in front; that is about what Scarlett shows, and doesn't change what is counted here.)
        /// </summary>
        private static (string? Program, int Pid) ProgramInFront()
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return (null, 0);
            var cls = new StringBuilder(256);
            string name = GetClassName(window, cls, cls.Capacity) > 0 ? cls.ToString() : "";
            if (name == "Ghost")
            {
                try
                {
                    var hung = HungWindowFromGhostWindow(window);
                    if (hung != IntPtr.Zero) window = hung;
                }
                catch (EntryPointNotFoundException) { }
            }
            GetWindowThreadProcessId(window, out uint pid);
            if (name == "ApplicationFrameWindow")
            {
                var core = FindWindowEx(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (core != IntPtr.Zero && GetWindowThreadProcessId(core, out uint hosted) != 0 && hosted != 0) pid = hosted;
            }
            if (pid <= 4) return (null, 0);
            var h = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
            if (h == IntPtr.Zero) return (null, (int)pid);
            try
            {
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return (QueryFullProcessImageName(h, 0, path, ref length) ? path.ToString() : null, (int)pid);
            }
            finally { CloseHandle(h); }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr HungWindowFromGhostWindow(IntPtr ghost);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
