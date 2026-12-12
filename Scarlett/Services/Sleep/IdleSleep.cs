using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Sleep when idle: with Enhanced sleep on, the device goes to sleep by itself after the chosen time without input
    /// (<see cref="UserActivity"/>), on battery and plugged in separately. 30 seconds before, a notice counts down over
    /// everything; any input cancels it and the idle time starts again. At 0 the normal Enhanced sleep flow runs
    /// (<see cref="SleepCoordinator.Request(string)"/>): games frozen, download mode as its setting has it. Something
    /// asking Windows to keep the screen on (a video) holds it off, except while a game runs. Windows' own screen and
    /// sleep timers are left alone. Decisions: <see cref="IdleSleepRules"/>. UI thread only.
    /// </summary>
    internal static class IdleSleep
    {
        private static readonly TimeSpan Look = TimeSpan.FromSeconds(5), CountdownLook = TimeSpan.FromMilliseconds(250);
        /// <summary>A controller press this soon after it cancelled the notice only cancelled it: Scarlett doesn't act on it too.</summary>
        private static readonly TimeSpan PressAfterCancel = TimeSpan.FromMilliseconds(600);

        private static DispatcherQueue? _ui;
        private static DispatcherQueueTimer? _timer, _countdown;
        private static readonly IdleSleepNotice Notice = new();
        // Stopwatch timestamps: the idle time counts from no earlier than _restartedAt (Scarlett starting, a wake, a
        // sleep flow ending); _noticeAt is when the notice began (0: none); _cancelledAt when input last cancelled it.
        private static long _restartedAt, _noticeAt, _cancelledAt, _lastLook;
        private static DateTime _lastLookWall;
        private static bool _heldByDisplay;
        private static bool _watching;
        // The screen is off (Windows' own timeout, or on the way into standby): nothing is counted or shown.
        private static bool _screenOff;

        public static void Start(DispatcherQueue ui)
        {
            if (_ui != null) return;
            _ui = ui;
            UserActivity.Init(ui);
            UserActivity.Input += OnInput;
            ForegroundMonitor.Changed += UpdateControllerWatch;
            _restartedAt = _lastLook = Stopwatch.GetTimestamp();
            _lastLookWall = DateTime.UtcNow;
            _timer = ui.CreateTimer();
            _timer.Interval = Look;
            _timer.IsRepeating = true;
            _timer.Tick += (_, _) => Safely(Tick);
            _timer.Start();
            _countdown = ui.CreateTimer();
            _countdown.Interval = CountdownLook;
            _countdown.IsRepeating = true;
            _countdown.Tick += (_, _) => Safely(CountdownTick);
        }

        /// <summary>
        /// The screen turned on or off (OverlayService's power notifications, any thread). Off: no notice and no sleep
        /// from here, Windows has it. On again: the idle time starts from then, as after a wake.
        /// </summary>
        public static void OnDisplay(bool on) => _ui?.TryEnqueue(() =>
        {
            if (on == !_screenOff) return;
            _screenOff = !on;
            if (on) DebugLogger.Log("[Sleep] idle sleep: the screen is back on; counting idle time from now");
            Restart(Stopwatch.GetTimestamp());
        });

        /// <summary>
        /// A controller press reached Scarlett's own screens (ShellPage.OnPad): true when it only cancels the notice (or
        /// just did), so it isn't also taken as a press on Home.
        /// </summary>
        public static bool TakesPadPress()
        {
            if (_noticeAt != 0)
            {
                Cancel("controller");
                return true;
            }
            return _cancelledAt != 0 && Stopwatch.GetElapsedTime(_cancelledAt) < PressAfterCancel;
        }

        /// <summary>The minutes chosen for the power source now; 0 when idle sleep is off or Enhanced sleep is.</summary>
        private static int MinutesNow()
        {
            if (!PowerButtonService.Enabled) return 0;
            var d = SettingsStore.Data;
            bool battery = PowerService.Source == PowerSource.Battery;
            return IdleSleepRules.MinutesFor(battery ? d.IdleSleepBattery : d.IdleSleepPlugged, battery);
        }

        private static void Tick()
        {
            long now = Stopwatch.GetTimestamp();
            var wall = DateTime.UtcNow;
            bool woke = IdleSleepRules.IsWake(wall - _lastLookWall, Stopwatch.GetElapsedTime(_lastLook, now), Look);
            _lastLook = now;
            _lastLookWall = wall;
            if (woke)
            {
                // Scarlett stood still: the device slept. The idle time starts again from the wake.
                DebugLogger.Log("[Sleep] idle sleep: the device was away; counting idle time from now");
                Restart(now);
                return;
            }
            if (SleepCoordinator.Active || _screenOff || Drivers.DriverUpdates.Installing)
            {
                // A sleep flow runs, the screen is off, or a driver installs in the background: nothing to count, and the
                // idle time starts from when it's over.
                Restart(now);
                return;
            }

            int minutes = MinutesNow();
            UpdateControllerWatch();
            if (minutes == 0)
            {
                if (_noticeAt != 0) Cancel("idle sleep is off now");
                return;
            }
            if (_noticeAt != 0) return;

            var limit = IdleSleepRules.Limit(true, minutes);
            var idle = Stopwatch.GetElapsedTime(IdleSleepRules.CountFrom(UserActivity.LastInputTimestamp, _restartedAt), now);
            // The screen request is only asked about once it could matter.
            var step = IdleSleepRules.Decide(limit, idle, flowActive: false, displayHolds: false);
            if (step == IdleSleepStep.Wait) return;
            if (DisplayHolds())
            {
                if (!_heldByDisplay) DebugLogger.Log($"[Sleep] idle sleep: {idle.TotalMinutes:0} min idle, held off: something asks Windows to keep the screen on");
                _heldByDisplay = true;
                return;
            }
            if (_heldByDisplay) DebugLogger.Log("[Sleep] idle sleep: nothing asks to keep the screen on any more");
            _heldByDisplay = false;
            StartNotice(idle, minutes);
        }

        private static void StartNotice(TimeSpan idle, int minutes)
        {
            DebugLogger.Log($"[Sleep] idle sleep: {idle.TotalMinutes:0.#} min without input ({minutes} min {PowerService.SourceName(PowerService.Source)}); "
                + $"sleeping in {IdleSleepRules.Warning.TotalSeconds:0} s unless something is pressed");
            _noticeAt = Stopwatch.GetTimestamp();
            Notice.Show(IdleSleepRules.SecondsLeft(TimeSpan.Zero));
            _countdown?.Start();
        }

        private static void CountdownTick()
        {
            if (_noticeAt == 0) { _countdown?.Stop(); return; }
            // A touch or a key only shows in Windows' last-input time, which is otherwise looked at once a second.
            UserActivity.LookNow();
            if (UserActivity.InputSince(_noticeAt)) { Cancel("input"); return; }
            if (SleepCoordinator.Active) { Cancel("a sleep started"); return; }
            if (_screenOff) { Cancel("the screen went off"); return; }
            if (MinutesNow() == 0) { Cancel("idle sleep is off now"); return; }
            int left = IdleSleepRules.SecondsLeft(Stopwatch.GetElapsedTime(_noticeAt));
            if (left > 0)
            {
                Notice.Show(left);
                return;
            }
            // Time is up. Something may have started keeping the screen on meanwhile (a video started by itself).
            if (DisplayHolds())
            {
                _heldByDisplay = true;
                Cancel("something asks Windows to keep the screen on now");
                return;
            }
            Stop();
            _restartedAt = Stopwatch.GetTimestamp();
            DebugLogger.Log("[Sleep] idle sleep: nothing was pressed; going to sleep");
            if (!SleepCoordinator.Request("idle sleep"))
                DebugLogger.Log("[Sleep] idle sleep: the sleep flow didn't start");
        }

        private static void OnInput()
        {
            if (_noticeAt != 0) Cancel("input");
        }

        private static void Cancel(string why)
        {
            if (_noticeAt == 0) return;
            DebugLogger.Log($"[Sleep] idle sleep cancelled: {why}");
            Stop();
            _cancelledAt = Stopwatch.GetTimestamp();
            // Input moved the idle time on by itself; anything else starts it again too, so the notice doesn't come straight back.
            _restartedAt = _cancelledAt;
        }

        private static void Stop()
        {
            _noticeAt = 0;
            _countdown?.Stop();
            Notice.Hide();
        }

        private static void Restart(long now)
        {
            _restartedAt = now;
            _heldByDisplay = false;
            if (_noticeAt != 0) Stop();
        }

        /// <summary>
        /// Whether a request to keep the screen on holds idle sleep off (IdleSleepRules.DisplayRequestHolds). Windows
        /// only says whether anyone holds one, not who: a running game's (many keep one all session) and Scarlett's own
        /// (download mode's) can't be told from a video's.
        /// </summary>
        private static bool DisplayHolds()
        {
            if (!DisplayRequired()) return false;
            bool gameRunning = PowerService.ForegroundGame != null
                || PowerService.GameForForegroundProcess(GameSession.ForegroundProcessId) != null;
            return IdleSleepRules.DisplayRequestHolds(true, gameRunning, StayAwakeRequest.AnyHeld);
        }

        private static bool _stateFailed;

        /// <summary>Anyone asks Windows to keep the display on (ES_DISPLAY_REQUIRED in the system's execution state).</summary>
        private static bool DisplayRequired()
        {
            if (_stateFailed) return false;
            try
            {
                int status = CallNtPowerInformation(16 /* SystemExecutionState */, IntPtr.Zero, 0, out uint state, sizeof(uint));
                if (status == 0) return (state & 0x2 /* ES_DISPLAY_REQUIRED */) != 0;
                _stateFailed = true;
                DebugLogger.Log($"[Sleep] idle sleep: the system's execution state can't be read ({status:X}); only input counts");
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _stateFailed = true;
                DebugLogger.Log($"[Sleep] idle sleep: the system's execution state can't be read ({ex.Message}); only input counts");
            }
            return false;
        }

        /// <summary>
        /// While another window is in front, the controller's raw reports are watched when its use matters: idle sleep
        /// applies, a sleep flow runs, or a game frozen for a sleep waits for the first input to come back
        /// (SleepCoordinator). XInput and Windows.Gaming.Input don't reach Scarlett then. In front, Scarlett's own
        /// controller reading sees it. UI thread.
        /// </summary>
        internal static void UpdateControllerWatch()
        {
            bool watch = (MinutesNow() > 0 || SleepCoordinator.Active || SleepCoordinator.ResumePending) && !GameSession.IsForeground(App.MainHwnd);
            if (watch == _watching) return;
            _watching = watch;
            BackgroundGamepad.SetIdleWatch(watch);
        }

        private static void Safely(Action action)
        {
            try { action(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] idle sleep: {ex}"); }
        }

        /// <summary>Windows' own screen-off and sleep timeouts for a power source in the active plan, in seconds (0 = never); null when unreadable.</summary>
        internal static (uint ScreenOff, uint Sleep)? WindowsTimeouts(bool battery)
        {
            try
            {
                var screen = new WindowsPowerPlans(VideoSubgroup, VideoIdle);
                if (screen.ActivePlan() is not Guid plan) return null;
                var screenOff = screen.Read(plan);
                var sleep = new WindowsPowerPlans(SleepSubgroup, StandbyIdle).Read(plan);
                if (screenOff == null && sleep == null) return null;
                uint Pick((uint Ac, uint Dc)? values) => values is { } v ? (battery ? v.Dc : v.Ac) : 0;
                return (Pick(screenOff), Pick(sleep));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] idle sleep: Windows' timeouts can't be read: {ex.Message}");
                return null;
            }
        }

        private static readonly Guid VideoSubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99"),
            VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e"),
            SleepSubgroup = new("238c9fa8-0aad-41ed-83f4-97be242c8f20"),
            StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");

        [DllImport("powrprof.dll")]
        private static extern int CallNtPowerInformation(int level, IntPtr input, uint inputLength, out uint output, uint outputLength);
    }
}
