using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Devices.Sensors;
using Windows.Foundation;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Gyro aiming while a game is in front: the gyroscope's angular velocity becomes mouse movement (GyroOutput), sent
    /// with SendInput the way the mapped keys are (GameSession). Built like the in-game keys and secondary functions
    /// (GameControllerMapping): Scarlett runs behind the game, follows the window in front (ForegroundMonitor, the
    /// in-game menu), and reads the controller from the background, through XInput and the controller's raw HID reports
    /// (BackgroundGamepad), to know whether the hold button is down and whether the right stick is moving.
    /// The sensor is Windows' own (Windows.Devices.Sensors.Gyrometer), so any handheld whose gyroscope Windows exposes
    /// works, and it is only subscribed to while gyro aiming is on for the game in front (GyroAim.ShouldListen); the
    /// rest of the time the sensor is left alone, which matters for the battery.
    /// Three threads: the decision to listen is made on the UI thread; readings arrive on a worker thread and only
    /// replace the latest sample; an output thread of its own, running only while listening, polls the controller and
    /// sends the movement on a steady high-resolution clock, independent of when readings arrive (see GyroOutput for
    /// why). Everything fails soft: no sensor, a sensor that goes quiet, input Windows refuses.
    /// </summary>
    internal sealed class GyroAimService : IDisposable
    {
        /// <summary>Without a reading this long while listening, the subscription is made again (after sleep it can go quiet).</summary>
        private const long QuietMs = 10_000, ResubscribeEveryMs = 30_000;

        /// <summary>
        /// The output tick while motion moves the view, in 100 ns units: 2 ms, 500 a second. At 120 frames a second every
        /// frame gets four or five ticks, so the movement a frame sees is within a quarter of a frame of the true motion
        /// (one movement per 10 ms reading was off by up to a whole frame: some frames got none, some two). Faster gains
        /// little a player can see and wakes the processor more; this only runs while aiming.
        /// </summary>
        private const long FastTick = 20_000;
        /// <summary>The tick while only waiting for the hold button: 8 ms, so aiming starts within a frame of the press.</summary>
        private const long IdleTick = 80_000;
        /// <summary>Seconds between controller polls while aiming (250 a second; XInput is the costly call per tick).</summary>
        private const double PadEvery = 0.004;
        /// <summary>Seconds between checks that the game is still in front.</summary>
        private const double ForegroundEvery = 0.016;
        /// <summary>Seconds between diagnostics lines while aiming.</summary>
        private const double StatsEvery = 10;

        private static Gyrometer? _sensor;
        private static long _lookedAt = long.MinValue;
        private static int _looks;
        private static int _thresholdLogged, _timerFailures;

        /// <summary>
        /// This device has a gyroscope Windows exposes. Looked for on first use (only when someone opens the Controller
        /// panel or turns gyro aiming on); found, it is kept. Not found, it is looked for again after a minute at most:
        /// the documentation says the lookup answers null at once while the system is in Connected Standby. UI thread.
        /// </summary>
        internal static bool SensorPresent
        {
            get
            {
                long now = Environment.TickCount64;
                if (_sensor != null || (_looks > 0 && now - _lookedAt < 60_000)) return _sensor != null;
                _lookedAt = now;
                _looks++;
                try { _sensor = Gyrometer.GetDefault(); }
                catch (Exception ex) { if (_looks == 1) DebugLogger.Log($"[Gyro] the gyroscope can't be opened: {ex.Message}"); }
                if (_sensor != null) DebugLogger.Log($"[Gyro] gyroscope found (fastest report every {_sensor.MinimumReportInterval} ms)");
                else if (_looks == 1) DebugLogger.Log("[Gyro] no gyroscope found");
                return _sensor != null;
            }
        }

        // ------------------------------------------------------------------ settings

        /// <summary>A map's gyro settings (game = null: the default). A game without its own uses the default when inherit is set.</summary>
        internal static GyroSettings? GyroOf(Game? game, bool inherit = true)
        {
            var data = SettingsStore.Data;
            if (game != null && data.GameGyro.TryGetValue(game.Key, out var own) && own != null) return own;
            return game == null || inherit ? data.DefaultGyro ?? new GyroSettings() : null;
        }

        /// <summary>Change a map's gyro settings (game = null: the default). A game's own copy is made from the default on its first change.</summary>
        internal static void Change(Game? game, Action<GyroSettings> change)
        {
            var settings = (GyroOf(game) ?? new GyroSettings()).Copy();
            change(settings);
            settings = GyroAim.Normalized(settings);
            var data = SettingsStore.Data;
            if (game != null) data.GameGyro[game.Key] = settings;
            else data.DefaultGyro = settings;
            SettingsStore.Save();
        }

        /// <summary>A game follows the default gyro settings again.</summary>
        internal static void UseDefault(Game game)
        {
            if (!SettingsStore.Data.GameGyro.Remove(game.Key)) return;
            SettingsStore.Save();
        }

        /// <summary>Whether gyro aiming is on anywhere: otherwise none of this runs at all.</summary>
        private static bool AnyEnabled()
        {
            var data = SettingsStore.Data;
            return data.DefaultGyro?.Enabled == true || data.GameGyro.Values.Any(g => g?.Enabled == true);
        }

        /// <summary>The app that has the controller instead of Scarlett (gyro aiming stays off), or null.</summary>
        internal static string? ControllerHolder => GyroAim.ControllerHolder(PowerService.ControlStatus, ControlApps.GHelperControllerMode);

        // ------------------------------------------------------------------ running

        private static GyroAimService? _instance;

        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _maintenance;
        private readonly Func<bool> _menuOpen;
        private readonly TypedEventHandler<Gyrometer, GyrometerReadingChangedEventArgs> _onReading;
        private bool _listening, _subscribed, _disposed;
        private string _state = Off("gyro aiming is off");
        private int _resolvedPid = -1;
        private Game? _resolvedGame;
        private long _resubscribedAt;
        private int _listenFailures;
        private Thread? _output;

        // Read by the output thread. The settings object is a normalized copy that is never changed once set here.
        private volatile GyroSettings? _active;
        private volatile bool _menu;
        private volatile int _gamePid;
        private volatile uint _holdMask;
        /// <summary>Bumped to start or stop the output thread: a thread runs while this still has the value it started with.</summary>
        private int _outputGeneration;
        private long _lastReading;
        private int _sendFailures, _errors;

        // The output thread's own.
        private long _slotsScannedAt;
        private int _slotsConnected = 0b1111;

        // The latest reading and the sensor's figures for the diagnostics, written on the sensor's thread.
        private readonly object _sampleLock = new();
        private GyroSample? _sample;
        private double _lastArrival = double.NaN, _longestGap, _stampSum;
        private DateTimeOffset? _lastStamp;
        private int _readings, _stampCount;

        public GyroAimService(DispatcherQueue dispatcher, Func<bool> menuOpen)
        {
            _dispatcher = dispatcher;
            _menuOpen = menuOpen;
            _instance = this;
            _onReading = OnReading;
            _maintenance = dispatcher.CreateTimer();
            _maintenance.Interval = TimeSpan.FromSeconds(2);
            _maintenance.Tick += (_, _) => Maintain();
            SettingsStore.Changed += OnSettingsChanged;
            ForegroundMonitor.Changed += Refresh;
            PowerService.ControlStatusChanged += Refresh;
            Refresh();
        }

        /// <summary>The in-game menu opened or closed: the view stops moving the moment it opens.</summary>
        internal static void MenuContextChanged() => _instance?.Refresh();

        private void OnSettingsChanged()
        {
            if (_dispatcher.HasThreadAccess) Refresh();
            else _dispatcher.TryEnqueue(() => { if (_instance == this) Refresh(); });
        }

        /// <summary>Decide whether to listen, for which game and with which settings. UI thread.</summary>
        private void Refresh()
        {
            if (_disposed) return;
            try { RefreshNow(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Gyro] off after an error: {ex.Message}");
                Stop("error");
            }
        }

        private void RefreshNow()
        {
            bool menu = _menuOpen();
            _menu = menu;
            if (!AnyEnabled())
            {
                _maintenance.Stop();
                Stick?.Want(null, "gyro aiming is off");
                Stop("gyro aiming is off");
                return;
            }
            if (!_maintenance.IsRunning) _maintenance.Start();

            int pid = GameSession.ForegroundProcessId;
            var game = menu ? null : GameInFront(pid);
            var settings = game != null ? GyroAim.Normalized(GyroOf(game)) : null;
            string? holder = settings is { Enabled: true } ? ControllerHolder : null;
            // Gyro as right stick is the controller's own: no sensor of Windows, no mouse. Asked for while the game is in
            // front, and turned off at every other moment (the controller keeps it until told).
            var stick = Stick;
            if (settings != null && game != null && GyroAim.UsesStick(settings, stick != null))
            {
                bool on = GyroAim.ShouldUseStick(settings, controllerCan: true, menu, SleepCoordinator.Active, holder);
                string why = on ? $"{game.Name} in front" : menu ? "menu open" : holder != null ? $"{holder} has the controller"
                    : SleepCoordinator.Active ? "sleep" : "gyro aiming is off for the game";
                stick!.Want(on ? GyroAim.StickWanted(settings) : null, why);
                Quiet();
                Announce(on ? $"on for {game.Name} as the right stick, by the controller ({(GyroAim.NeedsButtons(settings) ? "while holding " + settings.HoldButton : "always")}, {settings.Sensitivity}%)"
                    : Off(why));
                return;
            }
            stick?.Want(null, menu ? "menu open" : "no game with gyro as right stick in front");

            // The sensor is looked for only once gyro aiming is on for the game in front.
            bool present = settings is { Enabled: true } && SensorPresent;
            if (!GyroAim.ShouldListen(settings, present, menu, SleepCoordinator.Active, holder) || game == null || settings == null)
            {
                Stop(menu ? "menu open" : holder != null ? $"{holder} has the controller" : settings is { Enabled: true } && !present ? "no gyroscope"
                    : SleepCoordinator.Active ? "sleep" : "not in a game with gyro aiming on");
                return;
            }

            // The hold button is seen as what the controller sends for it in this game's map (as secondary functions are).
            var output = GameControllerMapping.OutputOf(game, settings.HoldButton);
            _holdMask = GameControllerMapping.Buttons.FirstOrDefault(b => b.Id == output).Mask;
            _gamePid = pid;
            _active = settings;
            BackgroundGamepad.SetGyroActive(GyroAim.NeedsController(settings));
            Listen(true);
            Announce($"on for {game.Name} ({(GyroAim.NeedsButtons(settings) ? "while holding " + settings.HoldButton : "always")}, {settings.Sensitivity}%, "
                + $"{(settings.WithStick == GyroStickMode.Pause ? "right stick pauses it" : "right stick alongside")})");
        }

        /// <summary>The game whose window is in front, looked up again only when the window's process changes.</summary>
        private Game? GameInFront(int pid)
        {
            if (pid != _resolvedPid)
            {
                _resolvedPid = pid;
                _resolvedGame = PowerService.GameForForegroundProcess(pid);
            }
            return _resolvedGame;
        }

        private void Stop(string why)
        {
            Quiet();
            Announce(Off(why));
        }

        /// <summary>No mouse movement: the sensor and the controller left alone.</summary>
        private void Quiet()
        {
            _active = null;
            BackgroundGamepad.SetGyroActive(false);
            Listen(false);
        }

        /// <summary>The controller's own gyro to right stick, where the device has it.</summary>
        private static Devices.IGyroStick? Stick => Devices.Handheld.Current.ControllerConfig?.GyroStick;

        private static string Off(string why) => $"off ({why})";

        /// <summary>Log when the state changes, not on every refresh.</summary>
        private void Announce(string state)
        {
            if (state == _state) return;
            _state = state;
            DebugLogger.Log("[Gyro] " + state);
        }

        private void Maintain()
        {
            // The library may have learned the game in front since the last look.
            if (_resolvedGame == null) _resolvedPid = -1;
            Refresh();
            if (!_listening || _sensor == null) return;
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastReading) < QuietMs || now - _resubscribedAt < ResubscribeEveryMs) return;
            // A sensor that went quiet (after sleep it can); listening again is cheap. The output thread keeps running and
            // moves nothing meanwhile, since its sample is stale.
            _resubscribedAt = now;
            Subscribe(false);
            Subscribe(true);
            if (!_subscribed)
            {
                StopOutput();
                _listening = false;
            }
        }

        /// <summary>Start listening (the sensor and the output thread) or stop both. UI thread.</summary>
        private void Listen(bool on)
        {
            if (on == _listening) return;
            if (on)
            {
                Subscribe(true);
                if (!_subscribed) return;
                StartOutput();
                _listening = true;
            }
            else
            {
                StopOutput();
                Subscribe(false);
                _listening = false;
            }
        }

        /// <summary>Subscribe to the sensor or let it go. Setting the interval back to 0 when done is what the documentation asks, for power.</summary>
        private void Subscribe(bool on)
        {
            if (on == _subscribed) return;
            var sensor = _sensor;
            if (sensor == null) { _subscribed = false; return; }
            try
            {
                if (on)
                {
                    // The fastest the sensor goes (never below its minimum: the documentation says that throws or
                    // behaves undefined). The output no longer depends on the rate, but fresher samples are closer to
                    // the hand.
                    sensor.ReportInterval = Math.Max(sensor.MinimumReportInterval, 1u);
                    ClearThreshold(sensor);
                    lock (_sampleLock)
                    {
                        _sample = null;
                        _lastArrival = double.NaN;
                        _lastStamp = null;
                    }
                    Interlocked.Exchange(ref _lastReading, Environment.TickCount64);
                    sensor.ReadingChanged += _onReading;
                }
                else
                {
                    sensor.ReadingChanged -= _onReading;
                    sensor.ReportInterval = 0;
                    lock (_sampleLock) _sample = null;
                }
                _subscribed = on;
            }
            catch (Exception ex)
            {
                if (++_listenFailures <= 3) DebugLogger.Log($"[Gyro] the gyroscope {(on ? "can't be read" : "didn't let go")}: {ex.Message}");
                try { sensor.ReadingChanged -= _onReading; } catch { }
                lock (_sampleLock) _sample = null;
                _subscribed = false;
            }
        }

        /// <summary>
        /// Ask for every reading, not only changes past the sensor's change sensitivity: a steady turn must keep
        /// reporting, or the output would see it as a stalled sensor and stop. Best effort; logged once per run.
        /// </summary>
        private static void ClearThreshold(Gyrometer sensor)
        {
            string result;
            try
            {
                var threshold = sensor.ReportThreshold;
                threshold.XAxisInDegreesPerSecond = 0;
                threshold.YAxisInDegreesPerSecond = 0;
                threshold.ZAxisInDegreesPerSecond = 0;
                result = "change threshold cleared";
            }
            catch (Exception ex) { result = $"change threshold can't be cleared: {ex.Message}"; }
            if (Interlocked.Exchange(ref _thresholdLogged, 1) == 0)
                DebugLogger.Log($"[Gyro] reading every {sensor.ReportInterval} ms, {result}");
        }

        /// <summary>One reading, on the sensor's thread: it only becomes the latest sample; the output thread does the rest.</summary>
        private void OnReading(Gyrometer sender, GyrometerReadingChangedEventArgs args)
        {
            try
            {
                double now = Now();
                Interlocked.Exchange(ref _lastReading, Environment.TickCount64);
                var reading = args.Reading;
                var sample = new GyroSample(reading.AngularVelocityX, reading.AngularVelocityY, reading.AngularVelocityZ, now);
                var stamp = reading.Timestamp;
                lock (_sampleLock)
                {
                    if (!double.IsNaN(_lastArrival)) _longestGap = Math.Max(_longestGap, now - _lastArrival);
                    _lastArrival = now;
                    if (_lastStamp is { } previous && stamp > previous)
                    {
                        _stampSum += (stamp - previous).TotalMilliseconds;
                        _stampCount++;
                    }
                    _lastStamp = stamp;
                    _readings++;
                    _sample = sample;
                }
            }
            catch (Exception ex)
            {
                if (Interlocked.Increment(ref _errors) <= 3) DebugLogger.Log($"[Gyro] reading failed: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ output thread

        /// <summary>Seconds on the high-resolution clock the samples and ticks share.</summary>
        private static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        private void StartOutput()
        {
            StopOutput();
            int generation = Interlocked.Increment(ref _outputGeneration);
            var thread = new Thread(() => RunOutput(generation)) { IsBackground = true, Name = "GyroAim", Priority = ThreadPriority.AboveNormal };
            _output = thread;
            thread.Start();
        }

        /// <summary>Stop the output thread and wait for it (at most one tick and a send). UI thread.</summary>
        private void StopOutput()
        {
            Interlocked.Increment(ref _outputGeneration);
            var thread = _output;
            _output = null;
            if (thread != null && thread != Thread.CurrentThread && !thread.Join(250))
                DebugLogger.Log("[Gyro] the output thread didn't stop in time");
        }

        private sealed class OutputStats
        {
            public double Since;
            public int PausesBefore, Engagements, Ticks, Moves, StaleStops;
            public long Counts;
            public double EngagedSeconds, HeldBackSeconds;
            public bool PadSeen;
        }

        private readonly record struct Pad(uint Pressed, double Stick, bool XInput);

        /// <summary>
        /// The output thread: while listening, polls the controller and, while motion moves the view, ticks every
        /// <see cref="FastTick"/> on a high-resolution waitable timer (sleeping in between, never spinning), turning the
        /// latest sample into mouse movement for the time since the last tick.
        /// </summary>
        private void RunOutput(int generation)
        {
            IntPtr timer = IntPtr.Zero;
            var output = new GyroOutput();
            var stick = new StickPrecedence();
            var stats = new OutputStats { Since = Now() };
            try
            {
                timer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
                if (timer == IntPtr.Zero && Interlocked.Increment(ref _timerFailures) == 1)
                    DebugLogger.Log($"[Gyro] no high-resolution timer ({Marshal.GetLastWin32Error()}); ticks follow the system timer");

                bool engaged = false, foreground = true;
                double last = Now(), padAt = double.NegativeInfinity, foregroundAt = double.NegativeInfinity;
                var pad = default(Pad);

                while (Volatile.Read(ref _outputGeneration) == generation)
                {
                    Wait(timer, engaged ? FastTick : IdleTick);
                    if (Volatile.Read(ref _outputGeneration) != generation) break;
                    double now = Now();
                    double elapsed = now - last;
                    last = now;
                    try
                    {
                        if (now - stats.Since >= StatsEvery)
                        {
                            LogStats(stats, now, stick.Pauses, "while aiming");
                            stats = new OutputStats { Since = now, PausesBefore = stick.Pauses };
                        }

                        var settings = _active;
                        bool needButtons = settings != null && GyroAim.NeedsButtons(settings);
                        bool needStick = settings?.WithStick == GyroStickMode.Pause;
                        // Checked here, not only on the focus events: the in-game menu leaves the game's window in front,
                        // and the view must stop the moment the menu opens, the game loses focus or sleep begins.
                        if (now - foregroundAt >= ForegroundEvery)
                        {
                            foregroundAt = now;
                            foreground = GameSession.ForegroundProcessId == _gamePid;
                        }
                        // The hold button is polled on this clock, not on the sensor's: every idle tick, every 4 ms while aiming.
                        if ((needButtons || needStick) && (!engaged || now - padAt >= PadEvery))
                        {
                            padAt = now;
                            pad = ReadPad(needButtons, needStick);
                            stats.PadSeen |= pad.XInput;
                        }

                        bool moving = settings != null && foreground && !_menu && !SleepCoordinator.Active
                            && GyroAim.Moving(settings, needButtons ? pad.Pressed : 0, _holdMask);
                        if (!moving || settings == null)
                        {
                            if (engaged)
                            {
                                engaged = false;
                                output.Reset();
                                stick.Reset();
                            }
                            continue;
                        }
                        if (!engaged)
                        {
                            // A new stream: this tick only starts the clock.
                            engaged = true;
                            output.Reset();
                            stick.Reset();
                            stats.Engagements++;
                        }
                        else
                        {
                            stats.Ticks++;
                            stats.EngagedSeconds += elapsed;
                        }

                        GyroSample? sample;
                        lock (_sampleLock) sample = _sample;
                        double strength = stick.Strength(needStick ? pad.Stick : 0, now, settings.WithStick);
                        if (strength < 1) stats.HeldBackSeconds += elapsed;
                        bool wasStale = output.Stale;
                        var (dx, dy) = output.Tick(sample, now, settings, strength);
                        if (output.Stale && !wasStale) stats.StaleStops++;
                        if (dx == 0 && dy == 0) continue;
                        if (GameSession.MoveMouse(dx, dy))
                        {
                            PointerHider.GyroMoved(); // this movement mustn't leave the pointer showing over Scarlett
                            stats.Moves++;
                            stats.Counts += Math.Abs(dx) + Math.Abs(dy);
                        }
                        else if (Interlocked.Increment(ref _sendFailures) == 1)
                            DebugLogger.Log("[Gyro] Windows refused the mouse movement; a game running as administrator doesn't take input from Scarlett");
                    }
                    catch (Exception ex)
                    {
                        if (Interlocked.Increment(ref _errors) <= 3) DebugLogger.Log($"[Gyro] output failed: {ex.Message}");
                        output.Reset();
                        engaged = false;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Gyro] output stopped after an error: {ex.Message}");
            }
            finally
            {
                if (timer != IntPtr.Zero) CloseHandle(timer);
                try { LogStats(stats, Now(), stick.Pauses, "stopped"); } catch { }
            }
        }

        /// <summary>
        /// One diagnostics line for the time since stats began, when gyro aimed in it: how often the sensor really
        /// reported (by arrival and by its own timestamps), the output's tick rate, what was sent, and how often the right
        /// stick held gyro back. The sensor's figures start again either way.
        /// </summary>
        private void LogStats(OutputStats stats, double now, int pauses, string when)
        {
            int readings, stamps;
            double longestGap, stampSum;
            lock (_sampleLock)
            {
                readings = _readings;
                longestGap = _longestGap;
                stamps = _stampCount;
                stampSum = _stampSum;
                _readings = 0;
                _longestGap = 0;
                _stampCount = 0;
                _stampSum = 0;
            }
            if (stats.Engagements == 0 && stats.EngagedSeconds <= 0) return;
            double window = Math.Max(now - stats.Since, 0.001);
            double tickRate = stats.EngagedSeconds > 0 ? stats.Ticks / stats.EngagedSeconds : 0;
            double stampMs = stamps > 0 ? stampSum / stamps : 0;
            DebugLogger.Log($"[Gyro] {when}: sensor {readings / window:0} readings/s (longest gap {longestGap * 1000:0} ms, timestamps {stampMs:0.0} ms apart); "
                + $"aimed {stats.EngagedSeconds:0.0} s in {stats.Engagements} goes at {tickRate:0} ticks/s; {stats.Counts} counts in {stats.Moves} moves; "
                + $"right stick took over {pauses - stats.PausesBefore} times ({stats.HeldBackSeconds:0.0} s held back); {stats.StaleStops} sensor stalls; "
                + $"controller {(stats.PadSeen ? "seen" : "not seen")} through XInput");
        }

        /// <summary>Sleep until the next tick: a relative high-resolution waitable timer, or a 1 ms sleep without one.</summary>
        private static void Wait(IntPtr timer, long hundredNanoseconds)
        {
            if (timer != IntPtr.Zero)
            {
                long due = -hundredNanoseconds; // negative: relative to now
                if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                {
                    WaitForSingleObject(timer, 50);
                    return;
                }
            }
            Thread.Sleep(1);
        }

        /// <summary>
        /// The buttons held now, as XInput bits (triggers included), and how far the right stick is pushed (0–1): XInput
        /// where Windows delivers it to Scarlett, and also the controller's raw reports, which reach Scarlett with the game
        /// in front. XInput gives nothing then on the Ally and the Legion Go, so with the stick read from XInput alone
        /// "Pause gyro" never paused there and gyro and the stick fought over the view. Empty slots are looked at again
        /// once a second only, since asking an empty one is the slow part of XInput. Output thread.
        /// </summary>
        private Pad ReadPad(bool buttons, bool stick)
        {
            long tick = Environment.TickCount64;
            bool rescan = tick - _slotsScannedAt > 1000;
            if (rescan) _slotsScannedAt = tick;
            uint pressed = 0;
            double right = 0;
            bool seen = false;
            for (uint slot = 0; slot < 4; slot++)
            {
                int bit = 1 << (int)slot;
                if (!rescan && (_slotsConnected & bit) == 0) continue;
                if (XInputGetState(slot, out var state) == 0)
                {
                    _slotsConnected |= bit;
                    seen = true;
                    pressed |= GyroAim.PressedMask(state.Buttons, state.LeftTrigger / 255.0, state.RightTrigger / 255.0);
                    right = Math.Max(right, GyroAim.StickMagnitude(state.RightX, state.RightY));
                }
                else _slotsConnected &= ~bit;
            }
            if (buttons || stick)
            {
                // The gamepad's raw reports share one axis between the two triggers (the Ally's, and the gamepad xusb22
                // makes of a Legion Go's controller), so with the game in front pulling both reads as neither, and where
                // Windows gives controller input only to the app in front (Microsoft GameInput's focus rule) there is
                // nothing else in them. A device that reports each trigger on its own (a Legion Go's controller) is
                // OR-ed in, so holding one trigger and pulling the other keeps aiming there.
                var raw = BackgroundGamepad.Current;
                if (buttons)
                    pressed |= GyroAim.PressedMask(XInputButtons(raw.Buttons), raw.LeftTrigger, raw.RightTrigger)
                        | SeparateTriggers.Current.PressedMask(tick);
                if (stick) right = Math.Max(right, GyroAim.RawStickMagnitude(raw.RightX, raw.RightY));
            }
            return new Pad(pressed, right, seen);
        }

        /// <summary>Windows.Gaming.Input's buttons as XInput's bits (the ones GameControllerMapping.Buttons uses).</summary>
        internal static ushort XInputButtons(GamepadButtons b)
        {
            ushort bits = 0;
            if ((b & GamepadButtons.DPadUp) != 0) bits |= 0x0001;
            if ((b & GamepadButtons.DPadDown) != 0) bits |= 0x0002;
            if ((b & GamepadButtons.DPadLeft) != 0) bits |= 0x0004;
            if ((b & GamepadButtons.DPadRight) != 0) bits |= 0x0008;
            if ((b & GamepadButtons.Menu) != 0) bits |= 0x0010;
            if ((b & GamepadButtons.View) != 0) bits |= 0x0020;
            if ((b & GamepadButtons.LeftThumbstick) != 0) bits |= 0x0040;
            if ((b & GamepadButtons.RightThumbstick) != 0) bits |= 0x0080;
            if ((b & GamepadButtons.LeftShoulder) != 0) bits |= 0x0100;
            if ((b & GamepadButtons.RightShoulder) != 0) bits |= 0x0200;
            if ((b & GamepadButtons.A) != 0) bits |= 0x1000;
            if ((b & GamepadButtons.B) != 0) bits |= 0x2000;
            if ((b & GamepadButtons.X) != 0) bits |= 0x4000;
            if ((b & GamepadButtons.Y) != 0) bits |= 0x8000;
            return bits;
        }

        public void Dispose()
        {
            _disposed = true;
            SettingsStore.Changed -= OnSettingsChanged;
            ForegroundMonitor.Changed -= Refresh;
            PowerService.ControlStatusChanged -= Refresh;
            _maintenance.Stop();
            _active = null;
            BackgroundGamepad.SetGyroActive(false);
            Listen(false);
            // The controller keeps gyro on the stick until told: off before Scarlett goes (and at the next start if not).
            try { Stick?.OffNow("Scarlett is closing"); } catch (Exception ex) { DebugLogger.Log($"[Gyro] right stick not turned off: {ex.Message}"); }
            if (_instance == this) _instance = null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint index, out XInputState state);

        private const uint CreateWaitableTimerHighResolution = 0x00000002, TimerAllAccess = 0x001F0003;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr argument, bool resume);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
