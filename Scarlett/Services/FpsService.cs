using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Frame rate of the game in front, read from Windows' graphics events by Scarlett's own trace (<see cref="FrameTrace"/>),
    /// which runs only while the overlay shows frames or a way of control of the power limit (Dynamic, Battery life) wants
    /// them. Windows lets an ordinary account read them once the one-time setup gave it the trace's rights
    /// (<see cref="FpsSetup.TraceFragment"/>), which counts at once; the same setup
    /// still adds it to "Performance Log Users", which Enhanced sleep needs and which works from the next sign-in.
    /// Whether this account may trace is observed (the reader runs, or a probe passed), never guessed from the group.
    /// </summary>
    public static class FpsService
    {
        private static readonly object Gate = new();
        private static FrameTrace? _trace;
        private static DateTime _retryAt;
        private static int _lastFailure;
        private static volatile bool _endedOnItsOwn;
        private static bool _closed;
        // Whether this account may trace now, as last observed; null until first asked.
        private static bool? _mayTrace;
        // What MayTrace last answered, for readers that must not wait on Gate (0 not asked yet, 1 yes, 2 no).
        private static int _mayTraceSeen;
        private static readonly Dictionary<int, string> Names = new();

        /// <summary>Why there is no frame rate (null when it works or hasn't been tried).</summary>
        public static string? Problem { get; private set; }

        // Presenters that are never "the game".
        private static readonly string[] Ignore =
        {
            "dwm.exe", "Scarlett.exe", "GameBar.exe", "ScarlettWidget.exe", "explorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
            "msedgewebview2.exe", "msedge.exe", "TextInputHost.exe", "SearchHost.exe", "steamwebhelper.exe", "EpicWebHelper.exe", "XboxPcApp.exe", "XboxPcAppCE.exe", "GameBarFTServer.exe",
        };

        private const string PerfLogUsers = FpsSetup.PerfLogUsers;

        /// <summary>
        /// This sign-in is an administrator's or in "Performance Log Users" (its token, so from sign-in on). Enhanced sleep
        /// reads it; the frame counter goes by what it observes instead (<see cref="Status"/>).
        /// </summary>
        public static bool Ready { get; } = CheckReady();

        private static bool CheckReady()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var p = new System.Security.Principal.WindowsPrincipal(id);
                return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)
                    || id.Groups?.Any(g => g.Value == PerfLogUsers) == true;
            }
            catch { return false; }
        }

        // Whether the account is in the group now (sign-in or not), read once and again after a setup; null when unknown.
        private static bool? _member;
        private static bool _memberRead;

        /// <summary>
        /// ok (this account may read frame times now) / signin (in the group, or set up before: it counts from the next
        /// sign-in, and one more approval turns it on now) / setup (the one-time admin step is needed). The first time
        /// it is asked, and after a setup, a probe tells (a few system calls).
        /// </summary>
        public static string Status => FpsSetup.Status(MayTrace(), MemberNow, SettingsStore.Data.FpsSetupDone);

        /// <summary>Whether this account may trace now: the reader runs, or the last observation said so; probed when unknown.</summary>
        private static bool MayTrace()
        {
            lock (Gate)
            {
                bool may = _trace?.Running == true || (_mayTrace ?? ProbeLocked());
                Volatile.Write(ref _mayTraceSeen, may ? 1 : 2);
                return may;
            }
        }

        /// <summary>
        /// Whether this account may trace, as <see cref="Status"/> last found it ("ok"), or null while nobody has asked
        /// yet. Reads one field and never waits on <see cref="Gate"/>, which the overlay's thread holds while a trace
        /// starts: for the UI thread (the power limit's ways of control ask every 2 s).
        /// </summary>
        internal static bool? MayTraceSeen => Volatile.Read(ref _mayTraceSeen) switch { 1 => true, 2 => false, _ => null };

        private static FrameTrace Trace()
        {
            if (_trace != null) return _trace;
            _trace = new FrameTrace();
            _trace.Ended += _ => _endedOnItsOwn = true; // on the trace's thread: no lock here
            return _trace;
        }

        /// <summary>Start, turn on and stop the trace once, and remember what Windows said. Under <see cref="Gate"/>.</summary>
        private static bool ProbeLocked()
        {
            var (outcome, error) = Trace().Probe();
            _mayTrace = outcome == FrameTraceOutcome.Running;
            DebugLogger.Log(outcome switch
            {
                FrameTraceOutcome.Running => "[FPS] this account may read the graphics events",
                FrameTraceOutcome.NoAccess => "[FPS] this account may not read the graphics events yet (5)",
                _ => $"[FPS] couldn't try the graphics events ({error})",
            });
            return _mayTrace.Value;
        }

        /// <summary>Whether the account is in "Performance Log Users" now (read once, and again after a setup); null when unknown.</summary>
        internal static bool? MemberNow
        {
            get
            {
                if (!_memberRead) { _member = IsMember(); _memberRead = true; }
                return _member;
            }
        }

        /// <summary>
        /// The group and the trace rules may have changed outside the setup (a device-control handoff carries both): read
        /// the group again next time, and ask again whether this account may trace.
        /// </summary>
        internal static void ForgetMembership()
        {
            _memberRead = false;
            lock (Gate)
            {
                if (_trace?.Running != true) _mayTrace = null;
                _retryAt = DateTime.MinValue;
            }
        }

        private static int _setupRunning;

        /// <summary>Whether a setup is waiting on its admin prompt or running.</summary>
        public static bool SetupRunning => Volatile.Read(ref _setupRunning) != 0;

        /// <summary>
        /// One-time setup (Windows asks for admin): give this account the trace's rights, which work at once, and add it
        /// to "Performance Log Users"; then probe the trace, which decides. The account is named by its identifier, read
        /// here unelevated: whoever approves the prompt, it is the player who is let in. On the ROG Allys whose power
        /// button only Windows' power events show, the same prompt also lets Enhanced sleep follow the button
        /// (PowerButtonAccess); that part failing is logged, and is not the frame counter's failure. Null when a setup
        /// is already running.
        /// </summary>
        public static async Task<FpsSetupResult?> SetupAsync()
        {
            bool grant = Sleep.PowerButtonAccessService.GrantWanted;
            if (await RunAccessSetupAsync(grant) is not { } run) return null;
            var (startError, exitCode) = run;
            bool mayTrace = startError != FpsSetup.PromptDeclined && await Task.Run(() => { lock (Gate) return ProbeLocked(); });
            var result = FpsSetup.Result(startError, exitCode, mayTrace, MemberNow);
            if (exitCode == FpsSetup.GrantFailedExit) DebugLogger.Log("[FPS] setup: the account is in the group, but the power button permission for Enhanced sleep couldn't be given");
            DebugLogger.Log($"[FPS] setup: {result}{(grant ? " (with the power button permission)" : "")}");
            if (grant && startError == null && exitCode == FpsSetup.MemberExit)
                Sleep.PowerButtonAccessService.AccessChanged("the frame counter's setup let this sign-in follow the power button");
            return result;
        }

        /// <summary>
        /// The one elevated script behind both the frame counter's setup and Enhanced sleep's (PowerButtonAccess.SetupScript):
        /// the group, the trace's rights, and the power button permission when <paramref name="grant"/>. Returns the
        /// Windows error when it couldn't start (1223: the prompt was declined) or its exit code; null when a setup is
        /// already running. Afterwards the group is read again, a setup that put the account there is remembered, and
        /// whether this account may trace is asked again (the next <see cref="Status"/> or <see cref="Ensure"/> finds out).
        /// </summary>
        internal static async Task<(int? StartError, int? ExitCode)?> RunAccessSetupAsync(bool grant)
        {
            if (Interlocked.Exchange(ref _setupRunning, 1) != 0) return null;
            try
            {
                var outcome = await RunScriptAsync(grant);
                bool memberByScript = outcome.StartError == null && outcome.ExitCode is FpsSetup.MemberExit or FpsSetup.GrantFailedExit;
                _member = IsMember() ?? (memberByScript ? true : _member);
                _memberRead = true;
                if (memberByScript && _member != false)
                {
                    SettingsStore.Data.FpsSetupDone = true;
                    SettingsStore.Save();
                }
                lock (Gate)
                {
                    if (_trace?.Running != true) _mayTrace = null;
                    _retryAt = DateTime.MinValue;
                }
                return outcome;
            }
            finally { Volatile.Write(ref _setupRunning, 0); }
        }

        private static async Task<(int? StartError, int? ExitCode)> RunScriptAsync(bool grant)
        {
            string? sid;
            try { sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value; }
            catch (Exception ex) { DebugLogger.Log("[FPS] couldn't read this account: " + ex.Message); return (-1, null); }
            if (!FpsSetup.IsSid(sid)) { DebugLogger.Log("[FPS] couldn't read this account's identifier"); return (-1, null); }
            // Enhanced sleep's prompt also sets up download mode's screen-off where it's wanted: one prompt, not two.
            string part = grant ? Sleep.PanelOffSetup.RideAlongScript() : "";
            try
            {
                string script = Sleep.PowerButtonAccess.SetupScript(sid!, grant, part);
                string? arguments = ElevatedCommand.Arguments(script);
                if (arguments == null && part.Length > 0)
                {
                    DebugLogger.Log($"[FPS] the setup script with the screen-off set-up ({script.Length} characters) is too long for Windows to start; asking without it");
                    script = Sleep.PowerButtonAccess.SetupScript(sid!, grant);
                    arguments = ElevatedCommand.Arguments(script);
                }
                if (arguments == null)
                {
                    DebugLogger.Log($"[FPS] the setup script ({script.Length} characters) is too long for Windows to start, even compressed");
                    return (-1, null);
                }
                return await RunElevatedAsync(arguments, grant);
            }
            finally { if (part.Length > 0) Sleep.PanelOffSetup.RodeAlong(); }
        }

        private static async Task<(int? StartError, int? ExitCode)> RunElevatedAsync(string arguments, bool grant)
        {
            DebugLogger.Log($"[FPS] asking for admin to let this account read the graphics events and add it to Performance Log Users{(grant ? " and let it follow the power button" : "")}");
            try
            {
                // Off the UI thread (the widget's command arrives there): Process.Start waits for the admin prompt.
                using var p = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", arguments)
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                }));
                if (p == null) return (-1, null);
                await p.WaitForExitAsync();
                DebugLogger.Log($"[FPS] setup script exited with {p.ExitCode}");
                return (null, p.ExitCode);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                DebugLogger.Log(ex.NativeErrorCode == FpsSetup.PromptDeclined ? "[FPS] admin prompt declined" : $"[FPS] couldn't start the setup ({ex.NativeErrorCode}: {ex.Message})");
                return (ex.NativeErrorCode, null);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[FPS] setup failed: " + ex.Message);
                return (-1, null);
            }
        }

        /// <summary>
        /// Whether this account is in "Performance Log Users" now, read unelevated (any signed-in user may list a local
        /// group's members); null when it can't be read. Unlike <see cref="Ready"/> this sees a change made since sign-in.
        /// </summary>
        private static bool? IsMember()
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                if (me == null) return null;
                string group = new System.Security.Principal.SecurityIdentifier(PerfLogUsers)
                    .Translate(typeof(System.Security.Principal.NTAccount)).Value.Split('\\')[^1];
                int status = NetLocalGroupGetMembers(null, group, 0, out buffer, -1, out int read, out _, IntPtr.Zero);
                if (status != 0) { DebugLogger.Log($"[FPS] couldn't list the group's members ({status})"); return null; }
                for (int i = 0; i < read; i++)
                {
                    var sid = Marshal.ReadIntPtr(buffer, i * IntPtr.Size);
                    if (sid != IntPtr.Zero && new System.Security.Principal.SecurityIdentifier(sid) == me) return true;
                }
                return false;
            }
            catch (Exception ex) { DebugLogger.Log("[FPS] couldn't read the group: " + ex.Message); return null; }
            finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetLocalGroupGetMembers(string? server, string group, int level, out IntPtr buffer, int maxLength,
            out int entriesRead, out int totalEntries, IntPtr resumeHandle);

        [DllImport("netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);

        /// <summary>
        /// The power limit's ways of control want frame times: Dynamic, or Battery life where they can be read, at work
        /// with a game in front (Power.DynamicPowerControl, UI thread). False for anyone who leaves the ways alone.
        /// </summary>
        internal static volatile bool WantedByPower;

        /// <summary>
        /// Keep the reader running while the overlay shows frames (<paramref name="wanted"/>) or the power limit's ways of
        /// control want them (<see cref="WantedByPower"/>), stopped otherwise. Called on every overlay tick, which runs
        /// whether or not the overlay shows, so it must not hammer Windows: without access it tries again every 10
        /// seconds (a setup run makes it try at once), after another failure every 5, and a failure is logged once until
        /// it changes.
        /// </summary>
        public static void Ensure(bool wanted)
        {
            wanted |= WantedByPower;
            lock (Gate)
            {
                // Never on a safe start (SafeStart): the graphics events aren't read at all.
                if (!wanted || _closed || SafeStart.Active) { StopLocked(); return; }
                var trace = Trace();
                if (trace.Running) return;
                var now = DateTime.UtcNow;
                if (_endedOnItsOwn)
                {
                    _endedOnItsOwn = false;
                    _retryAt = now.AddSeconds(5);
                }
                if (now < _retryAt) return;
                var (outcome, error) = trace.Start();
                switch (outcome)
                {
                    case FrameTraceOutcome.Running:
                        _mayTrace = true;
                        Volatile.Write(ref _mayTraceSeen, 1);
                        Problem = null;
                        _lastFailure = 0;
                        DebugLogger.Log("[FPS] reading the graphics events");
                        break;
                    case FrameTraceOutcome.NoAccess:
                        _mayTrace = false;
                        Volatile.Write(ref _mayTraceSeen, 2);
                        Problem = "no access to the graphics events";
                        _retryAt = now.AddSeconds(10);
                        if (_lastFailure != error) DebugLogger.Log("[FPS] Windows didn't let this account read the graphics events (5); the one-time setup is needed");
                        _lastFailure = error;
                        break;
                    default:
                        Problem = $"the graphics events couldn't be read ({error})";
                        _retryAt = now.AddSeconds(5);
                        if (_lastFailure != error) DebugLogger.Log($"[FPS] couldn't start reading the graphics events ({error})");
                        _lastFailure = error;
                        break;
                }
            }
        }

        /// <summary>Stop the reader for good: Scarlett is closing. A session left running would only be stopped by the next start.</summary>
        public static void Shutdown()
        {
            lock (Gate)
            {
                _closed = true; // the overlay may tick once more before the app is gone
                StopLocked();
            }
        }

        private static void StopLocked()
        {
            if (_trace?.Running == true)
            {
                _trace.Stop();
                DebugLogger.Log($"[FPS] stopped reading the graphics events ({_trace.ReadSummary})");
            }
            Names.Clear();
        }

        /// <summary>A process's file name ("game.exe"), by its id, remembered while it presents; "&lt;unknown&gt;" when it can't be read.</summary>
        private static string NameOf(int pid)
        {
            if (Names.TryGetValue(pid, out var name)) return name;
            try
            {
                using var p = Process.GetProcessById(pid);
                name = p.ProcessName + ".exe";
            }
            catch { name = "<unknown>"; }
            Names[pid] = name;
            return name;
        }

        /// <summary>
        /// What the trace holds now, per process with frames in the last two seconds: its name, its frame times of the
        /// last two seconds and every kept one (oldest first). Names of processes that stopped presenting are forgotten
        /// (a process id can be used again).
        /// </summary>
        private static List<(int Pid, string Name, IReadOnlyList<double> Recent, IReadOnlyList<double> All)> Presenters()
        {
            lock (Gate)
            {
                if (_trace is not { } trace || !trace.Running) return new();
                long now = Stopwatch.GetTimestamp();
                var frames = trace.Read(t =>
                {
                    t.Prune(now);
                    return t.Processes(now).Select(pid => (Pid: pid, Recent: t.RecentFramesOf(pid, now), All: t.FramesOf(pid, now))).ToList();
                });
                foreach (var pid in Names.Keys.Where(pid => !frames.Any(f => f.Pid == pid)).ToList()) Names.Remove(pid);
                return frames.Select(f => (f.Pid, NameOf(f.Pid), f.Recent, f.All)).ToList();
            }
        }
        /// <summary>
        /// Lossless Scaling presents its scaled (and generated) frames from its own window: never "the game", even though
        /// it presents the most frames while it generates them. Its own rate is <see cref="LosslessFps"/>.
        /// </summary>
        private const string LosslessApp = "LosslessScaling.exe";

        /// <summary>Frames per second Lossless Scaling put on screen over the last two seconds, or null when it isn't presenting.</summary>
        public static int? LosslessFps()
        {
            var frames = Presenters().Where(e => string.Equals(e.Name, LosslessApp, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Recent).OrderByDescending(f => f.Count).FirstOrDefault();
            if (frames == null || frames.Count < 5) return null;
            var last = frames.Skip(Math.Max(0, frames.Count - 120)).ToList();
            return (int)Math.Round(1000 / last.Average());
        }

        /// <summary>The frames a way of control judges the power limit by: the game's last second of them.</summary>
        internal static readonly TimeSpan PowerWindow = TimeSpan.FromSeconds(1);

        /// <summary>
        /// The frame rate of a game known by its processes (<paramref name="pids"/>), over its frames of the last
        /// <see cref="PowerWindow"/> (so a change of the power limit shows a second later, whatever the frame rate): the
        /// process that owns the window in front (<paramref name="front"/>) when it presents, else the busiest of them.
        /// Null when none of them presents: whatever else is on screen (a browser, a launcher) is never taken for the
        /// game. For the power limit's ways of control (Power.DynamicPowerControl).
        /// </summary>
        internal static double? RateOf(IReadOnlyCollection<int> pids, int front)
        {
            if (pids.Count == 0) return null;
            lock (Gate)
            {
                if (_trace is not { } trace || !trace.Running) return null;
                long now = Stopwatch.GetTimestamp();
                return trace.Read<double?>(t =>
                {
                    t.Prune(now);
                    (double Rate, int Frames)? best = null;
                    foreach (int pid in pids)
                    {
                        if (t.RateOf(pid, now, PowerWindow, 5) is not { } rate) continue;
                        if (pid == front) return rate.Rate;
                        if (best == null || rate.Frames > best.Value.Frames) best = rate;
                    }
                    return best?.Rate;
                });
            }
        }

        /// <summary>
        /// What a process presents through, as the frame counter saw it over the last two seconds; NotCounted when the
        /// counter isn't reading. For Scarlett's frame limiter, which reads it only at a decision, never on a timer.
        /// </summary>
        internal static FrameLimiter.PresentApi ApiOf(int pid)
        {
            lock (Gate)
            {
                if (_trace is not { } trace || !trace.Running) return FrameLimiter.PresentApi.NotCounted;
                long now = Stopwatch.GetTimestamp();
                var (dxgi, d3d9, kernel) = trace.Read(t => t.SourcesOf(pid, now));
                return FrameLimiter.LimiterDecision.ApiFrom(true, dxgi, d3d9, kernel);
            }
        }

        /// <summary>
        /// FPS and 1% low of the game: among the processes with at least 5 frames in the last two seconds (never
        /// Windows' own presenters or Lossless Scaling), the one that owns the window in front, else the busiest. Null
        /// if nothing is presenting. The rate is from the last 60 frame times, the 1% low from all kept ones.
        /// </summary>
        public static (int Fps, int Low, double FrameMs, string App)? Current()
        {
            if (Game() is not { } best) return null;
            var all = best.All;
            var last = all.Skip(Math.Max(0, all.Count - 60)).ToList();
            double avg = last.Average();
            var sorted = all.OrderByDescending(x => x).ToList();
            double worst = sorted[Math.Min(sorted.Count - 1, Math.Max(0, sorted.Count / 100))];
            return ((int)Math.Round(1000 / avg), (int)Math.Round(1000 / worst), avg, best.Name);
        }

        /// <summary>
        /// The game's frame times of the last two seconds, oldest first, in ms: the same presenter <see cref="Current"/>
        /// reports on. Null if nothing is presenting. For the overlay's frame time graph (FrameTimeGraph).
        /// </summary>
        public static IReadOnlyList<double>? CurrentFrameTimes() => Game()?.Recent;

        /// <summary>
        /// The presenter taken for the game: among the processes with at least 5 frames in the last two seconds (never
        /// Windows' own presenters or Lossless Scaling), the one that owns the window in front, else the busiest.
        /// </summary>
        private static (int Pid, string Name, IReadOnlyList<double> Recent, IReadOnlyList<double> All)? Game()
        {
            var candidates = Presenters()
                .Where(e => e.Recent.Count >= 5 && !string.Equals(e.Name, LosslessApp, StringComparison.OrdinalIgnoreCase)
                    && !Ignore.Contains(e.Name, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (candidates.Count == 0) return null;
            int front = 0;
            try { front = GameSession.ForegroundProcessId; } catch { }
            var best = candidates.FirstOrDefault(e => e.Pid == front);
            if (best.All == null) best = candidates.OrderByDescending(e => e.Recent.Count).First();
            return best;
        }
    }
}
