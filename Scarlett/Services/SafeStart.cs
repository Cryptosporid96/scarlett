using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    /// start decides afresh. The hold ends in place, without a restart, once that game has closed and no game is in front
    /// (<see cref="WatchForClose"/>): what was held starts then (<see cref="Lifted"/>). The list stays, so another unclean
    /// exit behind that game within the window is a safe start again. A clean exit empties the list, as the loop is over then.
    /// </summary>
    internal static class SafeStart
    {
        private const string MarkerName = "run-marker", ListName = "unclean-starts.json";

        /// <summary>
        /// This run holds back the optional in-game work. Set in Program.Main, before anything reads it; turned off once,
        /// on the UI thread, when the game has closed (<see cref="Lift"/>); read anywhere, on any thread.
        /// </summary>
        public static bool Active => _active;

        // Volatile: it changes while the guards run, on the UI thread, the overlay's thread and the workers, so each read
        // sees the latest value rather than one kept in a register. It only ever goes from on to off after the start. A
        // guard that still reads it on once, as it turns off, holds back that one tick or write, and the next one does it;
        // what wouldn't come again by itself is started or written once at the lift (MainWindow.StartWhatSafeStartHeld).
        private static volatile bool _active;

        /// <summary>The program in front when this run started, as counted (SafeStartRules.GameKey): "" for no game.</summary>
        public static string Game { get; private set; } = "";

        private static string? _program;
        private static int _frontPid;
        private static SafeStartDecision _decision;
        private static int _ended;

        // The watch for the game closing (a safe start only). The handle on the process that was in front is opened in
        // Begin, so a process id Windows hands out again later isn't taken for the game. Under WatchGate.
        private static readonly object WatchGate = new();
        private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(5);
        private static IntPtr _process;
        private static int _followed;
        private static ProcessWait? _processWait;
        private static RegisteredWaitHandle? _wait;
        private static Timer? _poll;
        private static DispatcherQueue? _ui;
        private static int _closed, _lifted;
        private static bool _waitSaid; // UI thread

        /// <summary>The hold was lifted (<see cref="Lift"/>): once, on the UI thread, with <see cref="Active"/> already off.</summary>
        public static event Action? Lifted;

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
                _active = _decision.On;
                // Waited on for the lift (WatchForClose). Null where Windows won't give one: looked for every PollEvery then.
                if (_active) _process = OpenProcess(Synchronize | QueryLimited, false, (uint)pid);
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

        /// <summary>
        /// MainWindow, once its services have started (UI thread): on a safe start, wait for the game it began behind to
        /// close, then lift the hold as soon as no game is in front (<see cref="TryLift"/>). Nothing otherwise.
        /// </summary>
        public static void WatchForClose(DispatcherQueue ui)
        {
            if (!_active || _ui != null || _program == null) return;
            _ui = ui;
            // The game may close while another program is in front: the lift waits for Scarlett, or nothing, in front.
            ForegroundMonitor.Changed += OnForegroundChanged;
            lock (WatchGate)
            {
                var process = _process;
                _process = IntPtr.Zero; // the wait owns it now
                Follow(process, _frontPid);
            }
        }

        /// <summary>
        /// Wait for this process to end: on its handle (a process frozen by Quick Resume hasn't ended, so this doesn't
        /// fire for it), or, without one, by looking again after <see cref="PollEvery"/>. Under WatchGate.
        /// </summary>
        private static void Follow(IntPtr process, int pid)
        {
            _followed = pid;
            if (process != IntPtr.Zero)
            {
                _processWait = new ProcessWait(process);
                _wait = ThreadPool.RegisterWaitForSingleObject(_processWait, (_, _) => Look(exited: true), null, Timeout.Infinite, executeOnlyOnce: true);
            }
            else _poll = new Timer(_ => Look(exited: false), null, PollEvery, Timeout.InfiniteTimeSpan);
        }

        private static void StopFollowing()
        {
            _wait?.Unregister(null);
            _wait = null;
            _processWait?.Dispose(); // closes the process handle
            _processWait = null;
            _poll?.Dispose();
            _poll = null;
        }

        /// <summary>
        /// The process followed ended (<paramref name="exited"/>), or the look without a handle is due (a pool thread). Only
        /// now are the running processes listed: the game has closed unless one of them is the same program, which is
        /// followed in its place.
        /// </summary>
        private static void Look(bool exited)
        {
            try
            {
                lock (WatchGate)
                {
                    if (_closed != 0 || _program is not { } game) return;
                    StopFollowing();
                    var running = SameName(game);
                    bool alive = !exited && running.Any(r => r.Pid == _followed && SafeStartRules.IsSameProgram(r.Process, game));
                    if (!SafeStartRules.GameClosed(alive, game, running.Select(r => r.Process)))
                    {
                        var next = running.First(r => SafeStartRules.IsSameProgram(r.Process, game));
                        Follow(OpenProcess(Synchronize, false, (uint)next.Pid), next.Pid);
                        return;
                    }
                    _closed = 1;
                }
                _ui?.TryEnqueue(TryLift);
            }
            catch (Exception ex)
            {
                // Looked for again later rather than given up on: the hold stays meanwhile.
                DebugLogger.Log($"[SafeStart] looking for {Exe} failed: {ex.Message}");
                lock (WatchGate) if (_closed == 0 && _poll == null && _wait == null) Follow(IntPtr.Zero, _followed);
            }
        }

        /// <summary>The processes Windows lists under the game's file name, with their paths where they can be read.</summary>
        private static List<(int Pid, RunningProcess Process)> SameName(string game)
        {
            string file = Path.GetFileName(game), bare = Path.GetFileNameWithoutExtension(game);
            var found = new List<(int, RunningProcess)>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    string name;
                    try { name = p.ProcessName; }
                    catch (InvalidOperationException) { continue; } // ended meanwhile
                    if (!string.Equals(name, bare, StringComparison.OrdinalIgnoreCase) && !string.Equals(name, file, StringComparison.OrdinalIgnoreCase)) continue;
                    found.Add((p.Id, new RunningProcess(name, PathOf((uint)p.Id))));
                }
            }
            return found;
        }

        private static void OnForegroundChanged()
        {
            if (Volatile.Read(ref _closed) != 0) TryLift();
        }

        /// <summary>
        /// The game has closed (UI thread: from the look, and from each change of the window in front after it): lift the
        /// hold if no game is in front. With one in front, once Scarlett or nothing is.
        /// </summary>
        private static void TryLift()
        {
            if (Volatile.Read(ref _closed) == 0 || Volatile.Read(ref _lifted) != 0) return;
            var (program, pid) = ProgramInFront();
            if (!SafeStartRules.NoGameInFront(program, pid, Environment.ProcessPath ?? "", Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
            {
                if (!_waitSaid) DebugLogger.Log($"[SafeStart] {Exe} closed; lifting once Scarlett is in front");
                _waitSaid = true;
                return;
            }
            Lift();
        }

        /// <summary>
        /// The hold ends, once (UI thread): <see cref="Active"/> goes off and <see cref="Lifted"/> starts what was held. The
        /// list of unclean starts is kept: another unclean exit behind this game within the window is a safe start again.
        /// </summary>
        private static void Lift()
        {
            if (Interlocked.Exchange(ref _lifted, 1) != 0) return;
            ForegroundMonitor.Changed -= OnForegroundChanged;
            _active = false;
            DebugLogger.Log($"[SafeStart] off: {Exe} closed; starting what was held");
            try { Lifted?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[SafeStart] starting what was held failed: {ex.Message}"); }
        }

        /// <summary>The game's program file, for the log.</summary>
        private static string Exe => Path.GetFileName(_program ?? Game);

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
            return (PathOf(pid), (int)pid);
        }

        /// <summary>A process's program file, or null when it can't be read.</summary>
        private static string? PathOf(uint pid)
        {
            var h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return QueryFullProcessImageName(h, 0, path, ref length) ? path.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>A process handle to wait on (it is signalled when the process ends).</summary>
        private sealed class ProcessWait : WaitHandle
        {
            public ProcessWait(IntPtr process) => SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: true);
        }

        private const uint QueryLimited = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION
        private const uint Synchronize = 0x00100000; // SYNCHRONIZE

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
