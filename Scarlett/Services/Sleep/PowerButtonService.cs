using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Scarlett's side of the power button: starts and supervises the daemon (<see cref="PowerButtonDaemon"/>) while
    /// Enhanced sleep is on, and raises <see cref="Pressed"/> on the UI thread for each press. The ack the daemon waits
    /// for is sent from the UI thread, so a hung Scarlett never acks and the daemon sleeps on its own. Every deliberate
    /// way out (closing, restarting, switching the setting off) says bye, which gives the button back to Windows.
    /// Nothing here waits on the pipe without a bound: lines go out through <see cref="PowerButtonPipe.Post"/>. The
    /// supervisor pings the daemon; its message loop answers, and a daemon that stops answering while Scarlett is
    /// running is killed, the button restored here, and a new one started within the restart budget.
    /// </summary>
    internal static class PowerButtonService
    {
        /// <summary>A press was released (hold time in ms). Raised on the UI thread, after the ack went out.</summary>
        public static event Action<long>? Pressed;
        /// <summary>The button went down (UI thread). Only for showing it: the release is what counts as a press.</summary>
        public static event Action? Down;

        /// <summary>A press that reaches the UI thread later than this is left to the daemon's fallback.</summary>
        private static readonly TimeSpan LateAck = TimeSpan.FromMilliseconds(400);
        private static readonly TimeSpan ByeWait = TimeSpan.FromMilliseconds(1500);

        private static readonly object Gate = new();
        // Held while a daemon is starting, until it holds its mutex, so a stop never misses one on its way up.
        private static readonly object LaunchGate = new();
        private static readonly RestartBudget Budget = new();
        private static DispatcherQueue? _ui;
        private static PowerButtonPipe? _channel;
        private static volatile int _daemonPid;
        // The daemon this process last started: known at once, before it connects and says which pid it is.
        private static volatile int _launchedPid;
        private static int _generation;
        private static bool _running, _gaveUp;
        // Scarlett is closing (Close): the daemon is not started again, whatever asks.
        private static volatile bool _closed;
        private static string? _aumid, _stateFolder;

        /// <summary>
        /// Where the feature can work: a handheld whose power button Scarlett knows (IPowerButton: the ROG Ally, where it
        /// was measured, and the Legion Go line-up, experimental), used as a handheld.
        /// </summary>
        public static bool CanRun => CanRunAs(DeviceProfile.IsLivingRoom);

        /// <summary>As <see cref="CanRun"/>, for a device choice not saved yet (first-run setup asks before it saves).</summary>
        public static bool CanRunAs(bool livingRoom) =>
            !livingRoom && !DevPreview.Active && Handheld.Current.PowerButton?.CanRun == true;

        /// <summary>On, and not switched off for this run after the daemon kept stopping.</summary>
        public static bool Enabled => SettingsStore.Data.EnhancedSleep && CanRun && !_gaveUp;

        private static string LogFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scarlett", "PowerButton.log");

        private static PowerButtonPlans Plans() =>
            new(new WindowsPowerPlans(), new PlanMarkerFile(Path.Combine(_stateFolder!, PowerButtonProtocol.MarkerFileName)));

        /// <summary>At startup: put a game back in front after a crash restart, then start or clean up.</summary>
        public static void Start(DispatcherQueue ui)
        {
            if (_ui != null) return;
            _ui = ui;
            try
            {
                _stateFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                _aumid = Windows.ApplicationModel.AppInfo.Current.AppUserModelId;
            }
            catch (Exception ex)
            {
                PowerButtonLog.Log($"not available: {ex.Message}");
                return;
            }
            RestoreFrontWindow();
            SettingsStore.Changed += () => ui.TryEnqueue(Apply);
            if (Enabled) Apply();
            else CleanUp("Enhanced sleep is off");
        }

        /// <summary>Start or stop to match the setting (and the device profile). Cheap when nothing changed.</summary>
        public static void Apply()
        {
            if (_stateFolder == null || _closed) return;
            bool want = Enabled;
            if (want == _running) return;
            if (want) StartSupervisor();
            else Stop("Enhanced sleep is off");
        }

        /// <summary>
        /// What the running daemon says it is doing about the button (PowerButtonProtocol.ReadDaemonState); Unknown
        /// when no daemon runs (the state file outlives the daemon that wrote it).
        /// </summary>
        public static PowerButtonDaemonState DaemonState =>
            _stateFolder is { } folder && DaemonRunning() ? PowerButtonProtocol.ReadDaemonState(folder) : PowerButtonDaemonState.Unknown;

        /// <summary>
        /// A daemon has heard the power button before and saved where its presses come from, so the next one takes the
        /// button as soon as it starts: Enhanced sleep's set-up is done here. False when that can't be read.
        /// </summary>
        public static bool SourceSaved
        {
            get
            {
                try { return _stateFolder is { } folder && File.Exists(Path.Combine(folder, PowerButtonProtocol.SourceFileName)); }
                catch { return false; }
            }
        }

        /// <summary>
        /// Windows has just allowed this sign-in to read its power events (PowerButtonAccessService): a daemon that was
        /// refused them, or failed to start them, is replaced at once rather than at its next recheck (a minute). The
        /// stop says bye like any other, which gives the button back to Windows first; the new daemon listens as usual.
        /// Off the calling thread (saying bye waits up to 1.5 s). Nothing happens while the daemon listens or owns the button.
        /// </summary>
        public static bool RetryTrace(string why)
        {
            if (_stateFolder == null || _ui == null || !_running || _closed) return false;
            if (DaemonState is not (PowerButtonDaemonState.NoAccess or PowerButtonDaemonState.Failed)) return false;
            var ui = _ui;
            string folder = _stateFolder;
            new Thread(() =>
            {
                try
                {
                    PowerButtonLog.Log($"restarting the daemon: {why}");
                    Stop(why);
                    // The refusal the old daemon wrote must not be read as the new one's answer before it reports.
                    try { File.Delete(Path.Combine(folder, PowerButtonProtocol.StateFileName)); } catch { }
                    ui.TryEnqueue(Apply);
                }
                catch (Exception ex) { PowerButtonLog.Log($"restarting the daemon failed: {ex.Message}"); }
            }) { IsBackground = true, Name = "Power button restart" }.Start();
            return true;
        }

        /// <summary>
        /// Scarlett is closing: stop for good. Closing saves settings (Windows' left edge swipe goes back), and the
        /// settings-changed handler from Start then asked Apply to match the setting again, which, with Enhanced sleep
        /// on, started a new daemon half a second after this one was told to stop. Nothing starts one after this.
        /// </summary>
        public static void Close(string why)
        {
            _closed = true;
            Stop(why);
        }

        /// <summary>Scarlett is closing or the feature was switched off: say bye, and put the button back if the daemon didn't.</summary>
        public static void Stop(string why)
        {
            if (_stateFolder == null) return;
            lock (Gate)
            {
                _running = false;
                _generation++;
            }
            CleanUp(why);
        }

        /// <summary>
        /// The plans are restored here only once no daemon is left: one still running (it didn't take the bye and
        /// couldn't be ended) would take the button again, and it gives the button back itself when it exits. A daemon
        /// just started counts too, before it connects or holds its mutex.
        /// </summary>
        private static void CleanUp(string why)
        {
            lock (LaunchGate) { }
            int launched = _launchedPid;
            bool Alive() => DaemonRunning() || IsDaemonProcess(launched);
            bool daemon = Alive();
            var plans = Plans();
            if (!daemon && !plans.HasMarker) { ClosePipe(); return; }
            PowerButtonLog.Log($"stopping ({why})");
            if (daemon)
            {
                SayBye();
                var waited = Stopwatch.StartNew();
                while (Alive() && waited.Elapsed < ByeWait) Thread.Sleep(50);
                if (Alive())
                {
                    PowerButtonLog.Log("the daemon didn't stop after bye; ending it");
                    int connected = _daemonPid;
                    KillDaemon(connected);
                    if (launched != connected) KillDaemon(launched);
                }
            }
            ClosePipe();
            if (Alive())
            {
                int known = _daemonPid > 0 ? _daemonPid : launched;
                PowerButtonLog.Log($"the daemon{(known > 0 ? $" ({known})" : "")} is still running; leaving the power button to it, it gives the button back when it exits");
                return;
            }
            if (plans.HasMarker) plans.Restore(why);
        }

        /// <summary>Bounded: a queued line on the open channel, or a one-off connection with a 1 s write.</summary>
        private static void SayBye()
        {
            PowerButtonPipe? channel;
            lock (Gate) channel = _channel;
            if (channel != null && channel.Post(PowerButtonProtocol.Bye)) return;
            try
            {
                using var pipe = PowerButtonPipe.Connect(PipeName, TimeSpan.FromSeconds(1));
                if (pipe == null) { PowerButtonLog.Log("couldn't reach the daemon to say bye"); return; }
                var bytes = new UTF8Encoding(false).GetBytes(PowerButtonProtocol.Bye + "\n");
                if (!pipe.WriteAsync(bytes, 0, bytes.Length).Wait(TimeSpan.FromSeconds(1))) PowerButtonLog.Log("saying bye timed out");
            }
            catch (Exception ex) { PowerButtonLog.Log($"couldn't reach the daemon to say bye: {ex.Message}"); }
        }

        private static void ClosePipe()
        {
            PowerButtonPipe? channel;
            lock (Gate)
            {
                channel = _channel;
                _channel = null;
            }
            channel?.Dispose();
        }

        // ── Supervising the daemon ────────────────────────────────────────

        private static string PipeName => PowerButtonProtocol.PipeName(Process.GetCurrentProcess().SessionId);

        private static bool IsCurrent(int generation) { lock (Gate) return _running && _generation == generation; }

        private static void StartSupervisor()
        {
            int generation;
            lock (Gate)
            {
                if (_closed) return;
                _running = true;
                generation = ++_generation;
            }
            new Thread(() => Supervise(generation)) { IsBackground = true, Name = "Power button service" }.Start();
        }

        /// <summary>Keep a daemon running and connected; restart it when it stops, within the restart budget.</summary>
        private static void Supervise(int generation)
        {
            bool first = true, saidWaiting = false;
            try
            {
                while (IsCurrent(generation))
                {
                    if (!DaemonRunning())
                    {
                        // The daemon gives the button back when Windows shuts down: don't take it again on the way out.
                        if (!first && GetSystemMetrics(0x2000 /*SM_SHUTTINGDOWN*/) != 0) { PowerButtonLog.Log("Windows is shutting down; not restarting the daemon"); return; }
                        if (!first && !Budget.TryConsume(DateTime.UtcNow)) { GiveUp(generation); return; }
                        var plans = Plans();
                        if (plans.HasMarker) plans.Restore(first ? "left over from an earlier run" : "the daemon stopped");
                        Launch(generation);
                    }
                    first = false;
                    var pipe = Connect();
                    if (pipe == null)
                    {
                        if (!saidWaiting) PowerButtonLog.Log("can't reach the daemon yet");
                        saidWaiting = true;
                        Thread.Sleep(500);
                        continue;
                    }
                    saidWaiting = false;
                    Talk(generation, pipe);
                    if (!IsCurrent(generation)) return;
                    PowerButtonLog.Log("lost the daemon");
                    Thread.Sleep(300);
                }
            }
            catch (Exception ex) { PowerButtonLog.Log($"supervisor stopped: {ex}"); }
        }

        private static void Launch(int generation)
        {
            lock (LaunchGate)
            {
                if (!IsCurrent(generation)) return;
                try
                {
                    var args = new PowerButtonProtocol.DaemonArgs(Environment.ProcessId, _aumid!, _stateFolder!, LogFile);
                    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                    foreach (var arg in PowerButtonProtocol.BuildArgs(args)) start.ArgumentList.Add(arg);
                    using var process = Process.Start(start);
                    _launchedPid = process?.Id ?? 0;
                    PowerButtonLog.Log($"started the daemon ({process?.Id})");
                    var waited = Stopwatch.StartNew();
                    while (process != null && !process.HasExited && !DaemonRunning() && waited.Elapsed < TimeSpan.FromSeconds(2)) Thread.Sleep(25);
                    if (process?.HasExited == true) _launchedPid = 0;
                }
                catch (Exception ex) { PowerButtonLog.Log($"couldn't start the daemon: {ex.Message}"); }
            }
        }

        private static NamedPipeClientStream? Connect() => PowerButtonPipe.Connect(PipeName, TimeSpan.FromSeconds(3));

        /// <summary>
        /// One connection, on the supervisor thread: hello, then pings every couple of seconds until the pipe closes.
        /// The daemon's loop answers pongs (and sends presses); when nothing comes back for
        /// <see cref="PowerButtonProtocol.PongTimeout"/> while this thread was demonstrably running (not standby), the
        /// daemon is hung: end it and restore the button here. The supervisor then starts a new one, within the budget.
        /// </summary>
        private static void Talk(int generation, NamedPipeClientStream pipe)
        {
            int pid = GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint serverPid) ? (int)serverPid : 0;
            var interval = TimeSpan.FromSeconds(1);
            var watch = new LivenessWatch(PowerButtonProtocol.PongTimeout, interval, Environment.TickCount64);
            PowerButtonPipe? channel = null;
            channel = new PowerButtonPipe(pipe, OnLine);
            lock (Gate)
            {
                if (!_running || _generation != generation) { channel.Dispose(); return; }
                _channel = channel;
                if (pid != 0) _daemonPid = pid;
            }
            bool stopped = false;
            try
            {
                channel.Post(PowerButtonProtocol.Hello(Environment.ProcessId));
                long lastPing = long.MinValue / 2;
                while (!channel.Closed.Wait(interval))
                {
                    if (!IsCurrent(generation)) { stopped = true; return; } // Stop says bye and closes the channel
                    long now = Environment.TickCount64;
                    if (now - lastPing >= (long)PowerButtonProtocol.PingInterval.TotalMilliseconds)
                    {
                        channel.Post(PowerButtonProtocol.Ping);
                        lastPing = now;
                    }
                    if (!watch.Check(now)) continue;
                    PowerButtonLog.Log($"the daemon ({_daemonPid}) hasn't answered for {watch.SinceBeatMs(now)} ms; ending it");
                    channel.Dispose();
                    KillDaemon(_daemonPid);
                    var plans = Plans();
                    if (!DaemonRunning() && plans.HasMarker) plans.Restore("the daemon stopped answering");
                    return;
                }
                if (!IsCurrent(generation)) stopped = true;
                else PowerButtonLog.Log($"pipe closed: {channel.Closed.Result}");
            }
            finally
            {
                if (!stopped)
                {
                    lock (Gate) if (_channel == channel) _channel = null;
                    channel.Dispose();
                }
            }

            void OnLine(string line)
            {
                var message = PowerButtonProtocol.Parse(line);
                watch.Beat(Environment.TickCount64); // everything the daemon sends shows it is alive
                switch (message.Kind)
                {
                    case PowerButtonProtocol.Kind.Ready:
                        if (message.Value > 0) _daemonPid = (int)message.Value;
                        PowerButtonLog.Log($"connected to the daemon ({message.Value})");
                        break;
                    case PowerButtonProtocol.Kind.Down:
                        _ui?.TryEnqueue(() => { if (IsCurrent(generation)) Down?.Invoke(); });
                        break;
                    case PowerButtonProtocol.Kind.Up:
                        OnUp(generation, () => channel, message.Value, message.Press);
                        break;
                }
            }
        }

        /// <summary>
        /// The ack goes out from the UI thread (queued, never waited on): a hung UI means no ack and the daemon sleeps.
        /// It echoes the press number, so a press skipped here never makes the daemon miss the ack of a later one.
        /// </summary>
        private static void OnUp(int generation, Func<PowerButtonPipe?> channel, long holdMs, int press)
        {
            long received = Stopwatch.GetTimestamp();
            _ui?.TryEnqueue(() =>
            {
                if (!IsCurrent(generation)) return;
                if (Stopwatch.GetElapsedTime(received) > LateAck)
                {
                    PowerButtonLog.Log($"a press reached the UI after {Stopwatch.GetElapsedTime(received).TotalMilliseconds:0} ms; left to the daemon");
                    return;
                }
                if (channel()?.Post(PowerButtonProtocol.Ack(press)) != true) return;
                Pressed?.Invoke(holdMs);
            });
        }

        /// <summary>End a daemon that no longer answers. Only a process of this same executable, so a reused pid is safe.</summary>
        private static void KillDaemon(int pid)
        {
            if (pid <= 0 || pid == Environment.ProcessId) return;
            try
            {
                using var process = Process.GetProcessById(pid);
                using var self = Process.GetCurrentProcess();
                if (!string.Equals(process.ProcessName, self.ProcessName, StringComparison.OrdinalIgnoreCase)) return;
                process.Kill();
                if (!process.WaitForExit(3000)) PowerButtonLog.Log($"the daemon ({pid}) didn't end in time");
                else PowerButtonLog.Log($"ended the daemon ({pid})");
            }
            catch (ArgumentException) { } // already gone
            catch (Exception ex) { PowerButtonLog.Log($"couldn't end the daemon ({pid}): {ex.Message}"); }
        }

        /// <summary>Whether the pid is a running process of this same executable (and not this one), so a reused pid never counts.</summary>
        private static bool IsDaemonProcess(int pid)
        {
            if (pid <= 0 || pid == Environment.ProcessId) return false;
            try
            {
                using var process = Process.GetProcessById(pid);
                using var self = Process.GetCurrentProcess();
                return !process.HasExited && string.Equals(process.ProcessName, self.ProcessName, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; } // gone, or can't be looked at
        }

        private static void GiveUp(int generation)
        {
            lock (Gate)
            {
                if (!_running || _generation != generation) return;
                _gaveUp = true;
                _running = false;
                _generation++;
            }
            PowerButtonLog.Log("the daemon keeps stopping; Enhanced sleep is off until Scarlett restarts");
            var plans = Plans();
            if (!DaemonRunning() && plans.HasMarker) plans.Restore("giving up on the daemon");
            PowerButtonNotice.ShowFeaturesOff(messageBoxFallback: false);
        }

        private static bool DaemonRunning()
        {
            try
            {
                if (!Mutex.TryOpenExisting(PowerButtonProtocol.MutexName, out var mutex)) return false;
                mutex.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
        }

        // ── After a crash restart ─────────────────────────────────────────

        /// <summary>
        /// The daemon restarted Scarlett after a crash and noted the window that was in front (usually a game): put it
        /// back once Scarlett's own window is up, so the restart doesn't pull the player out of the game.
        /// </summary>
        private static void RestoreFrontWindow()
        {
            IntPtr window;
            try
            {
                var flag = Path.Combine(_stateFolder!, PowerButtonProtocol.FrontFlagFileName);
                if (!File.Exists(flag)) return;
                bool recent = DateTime.UtcNow - File.GetLastWriteTimeUtc(flag) < TimeSpan.FromMinutes(1);
                string text = File.ReadAllText(flag).Trim();
                File.Delete(flag);
                if (!recent || !long.TryParse(text, out long value) || value == 0) return;
                window = new IntPtr(value);
            }
            catch (Exception ex)
            {
                PowerButtonLog.Log($"restart flag unreadable: {ex.Message}");
                return;
            }
            var timer = _ui!.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(1500);
            int tries = 0;
            timer.Tick += (_, _) =>
            {
                if (++tries >= 2) timer.Stop();
                // A window that doesn't answer is a frozen game (or its ghost): never put that in front of Scarlett.
                if (!IsWindow(window) || !IsWindowVisible(window) || IsHungAppWindow(window)) { timer.Stop(); return; }
                GetWindowThreadProcessId(window, out uint pid);
                if (pid == (uint)Environment.ProcessId || LaunchMonitor.Foreground == window) { timer.Stop(); return; }
                PowerButtonLog.Log($"restarted after a crash: putting 0x{window.ToInt64():X} back in front");
                LaunchMonitor.BringToFront(window);
            };
            timer.Start();
        }

        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }
}
