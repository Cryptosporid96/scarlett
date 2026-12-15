using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using State = Scarlett.Services.Sleep.SleepFlowState;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// What a power button press (or Scarlett's own Sleep) does with Enhanced sleep on. Either "Going to sleep": a short
    /// animation, running games frozen, sleep, and after waking the game that was in front comes back with the first
    /// input (a wake nobody asked for, like the charger plugged in, leaves it frozen). Or, while
    /// downloads are running, download mode: the download screen for a few seconds, then the screen and the controls go
    /// "off" with the device at its lowest power limit, kept awake until the queue is done, then real sleep.
    /// Real sleep is standby; with the Hibernate setting Windows hibernates the device out of it (<see cref="Hibernation"/>).
    /// During the download screen a power press pauses the downloads and sleeps right away, and B cancels; while dark,
    /// a power press is the way back. "Off" is brightness 0 (<see cref="ScreenPower"/>) and, where a virtual display is
    /// set up, the built-in panel really powered off (<see cref="PanelOff"/>). Press decisions:
    /// <see cref="SleepModeDecision"/>. Runs on the UI thread.
    /// </summary>
    internal static partial class SleepCoordinator
    {
        /// <summary>Where the flow is. Anything but Idle means Scarlett ignores controller and Ally-button input.</summary>
        public static State Current { get; private set; }
        public static bool Active => Current != State.Idle;

        /// <summary>How long each way of asking for sleep gets to turn the screen off.</summary>
        private static readonly TimeSpan ScreenOffTimeout = TimeSpan.FromMilliseconds(2500);
        /// <summary>A press this soon after waking is the wake press itself, not a request to sleep again.</summary>
        private static readonly TimeSpan WakePressGuard = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan QueueRecheck = TimeSpan.FromSeconds(10);
        /// <summary>How long the hibernate plan may hold the sleep up (it writes the power plans, normally in milliseconds).</summary>
        private static readonly TimeSpan HibernatePlanWait = TimeSpan.FromSeconds(2);
        /// <summary>
        /// While asleep: Scarlett standing still for <see cref="StoodStill"/> between two looks at the clock means
        /// the device slept and is running again; the screen-on notice then gets <see cref="WakeNoticeGrace"/> to
        /// arrive before Scarlett asks for the screen's state itself.
        /// </summary>
        private static readonly TimeSpan WakeLook = TimeSpan.FromSeconds(1), StoodStill = TimeSpan.FromSeconds(5), WakeNoticeGrace = TimeSpan.FromSeconds(2);

        private static DispatcherQueue? _ui;
        private static DispatcherQueueTimer? _describeLater;
        private static GameSurfaceWindow? _surface;
        private static SleepScreen? _screen;
        private static CancellationTokenSource? _cancel, _sleepNow;
        // Downloads this flow paused before sleeping, resumed on wake.
        private static readonly List<DownloadJob> _pausedDownloads = new();
        private static bool _queueHeld;
        private static TaskCompletionSource? _screenOff, _screenOn, _queueChanged;
        private static bool _sawScreenOff, _darkScreenWentOff;
        // Stopwatch timestamps. The screen-off one is written on the notification's own thread: Windows freezes
        // Scarlett within milliseconds of the screen going off, often before the UI thread has seen the notice.
        private static long _screenOffTicks, _wokeTicks;
        private static Stopwatch? _flowClock;
        private static TimeSpan _screenOffAt;

        // Power saving while download mode is dark. Left through LeavePowerSaving only.
        private static bool _powerSaving, _wattsOverridden;
        private static StayAwakeRequest? _stayAwake;
        // Screen, panel and controls are switched on worker threads (WMI, the display configuration, the controller
        // chip), one after another in order. A slow panel switch-on is cancelled through this, so leaving never waits
        // behind it; the leave queued right after it then undoes whatever it got to.
        private static Task _hardwareWork = Task.CompletedTask;
        private static CancellationTokenSource? _panelCancel;
        /// <summary>How long leaving may take before Scarlett asks Windows to sleep: picture back, then the virtual display off.</summary>
        private static readonly TimeSpan LeaveBeforeSleep = TimeSpan.FromSeconds(10), VirtualOffBeforeSleep = TimeSpan.FromSeconds(25);
        private static IntPtr _surfaceOver;
        /// <summary>
        /// The game frozen for a sleep that woke without anyone using the device: it comes back with the first input
        /// after <see cref="_pendingSince"/> (a Stopwatch timestamp, when the device went to sleep). UI thread.
        /// </summary>
        private static string? _pendingResume;
        private static long _pendingSince;
        /// <summary>
        /// The controller is off for <see cref="_pendingResume"/>: it comes on with the game's resume, or as soon as the
        /// game won't be resumed (see ControllerOffBeforeFreezeAsync). UI thread.
        /// </summary>
        private static bool _pendingControllerOff;
        /// <summary>A game frozen for a sleep waits for the first input to come back (the controller is watched for it).</summary>
        internal static bool ResumePending => _pendingResume != null;

        /// <summary>
        /// The next input brings back the game frozen for a sleep (<see cref="OnUserInput"/>); read on any thread. A device
        /// button pressed now only does that, as the press that woke the device would (AllyButtons): with the controller
        /// held off for the game, it is the one button that still reports, and its own action would open over the game
        /// coming back.
        /// </summary>
        internal static bool NextInputResumes => Volatile.Read(ref _pendingResume) != null && !Active && !_previewing;

        public static void Init(DispatcherQueue ui)
        {
            if (_ui != null) return;
            _ui = ui;
            PowerButtonService.Pressed += OnPowerButton;
            PowerButtonService.Down += () => _screen?.SetPowerButtonPressed(true);
            GameSurfaceWindow.DisplayChanged += RefitAfterDisplayChange;
            DownloadManager.Changed += OnDownloadsChanged;
            UserActivity.Input += OnUserInput;
            QuickResume.Changed += OnQuickResumeChanged;
            try { PanelOff.Init(Windows.Storage.ApplicationData.Current.LocalFolder.Path); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: not available: {ex.Message}"); }
            // What the screen-off set-up finds installed decides whether PanelOff may use the virtual display.
            PanelOffSetup.Refresh();
            // Undo a dark download mode left behind by a crash (each does nothing if it wasn't left off): the picture on
            // the built-in panel first, then the controls and the brightness, then the virtual display off.
            _hardwareWork = Task.Run(() =>
            {
                var panel = PanelRestore.NotNeeded;
                Safely("putting the desktop back on the built-in panel", () => panel = PanelOff.RestoreLayout("left behind by an earlier run"));
                Safely("turning the screen on", ScreenPower.TurnOn);
                Safely("turning the controls on", () => Handheld.Current.ControllerPower?.TurnOn(DispatcherPost.To(ui)));
                if (panel == PanelRestore.NotNeeded) return;
                ui.TryEnqueue(RefitWindowsSoon);
                PanelOff.StartTurningOff("left behind by an earlier run");
            });
            StartDevPreviewIfAsked();
        }

        /// <summary>Scarlett's own Sleep (System panel, Command Center). False when Enhanced sleep is off: sleep as before.</summary>
        public static bool Request()
        {
            // A sleep already under way is this one: nothing more to do, and no sleeping around the flow.
            if (PowerButtonService.Enabled && _ui != null && (Active || _previewing)) return true;
            return Request("sleep from Scarlett");
        }

        /// <summary>
        /// Start the sleep flow, <paramref name="why"/> naming it in the log (Scarlett's Sleep, idle sleep). Any thread;
        /// the flow starts on the UI thread. False when Enhanced sleep is off or a flow is already running.
        /// </summary>
        public static bool Request(string why)
        {
            if (!PowerButtonService.Enabled || _ui == null || Active || _previewing) return false;
            _ui.TryEnqueue(() =>
            {
                if (Current == State.Idle && !_previewing) Begin(why);
            });
            return true;
        }

        /// <summary>The screen turned on or off (OverlayService's power notifications, any thread).</summary>
        public static void OnDisplay(bool on)
        {
            // Read here, on the notice's own thread: by the time the UI thread sees it, the switch may be over.
            bool duringSwitch = PanelOff.IgnoringDisplayNotices;
            if (!on) Interlocked.Exchange(ref _screenOffTicks, Stopwatch.GetTimestamp());
            // Nothing a device button holds down stays down through a sleep: the keys go up, and a Legion Go's held
            // buttons and timed presses or holds are let go (the layer with them).
            if (!on)
            {
                DeviceButtonKeys.ReleaseAll("the screen turned off");
                AllyButtons.LetGoLegionButtons();
            }
            _ui?.TryEnqueue(() =>
            {
                // A display coming back can leave Scarlett's window out of full screen (MainWindow.KeepFullScreen waits
                // for a switch in progress by itself).
                if (on) App.CheckMainWindowFullScreen("the screen turned on");
                if (Current == State.DownloadDark)
                {
                    // Moving the desktop to the virtual display and back can come with notices of its own; they say
                    // nothing about sleep. A real sleep and wake while dark comes well after a switch (and the power
                    // button still leaves download mode either way).
                    if (duringSwitch)
                    {
                        DebugLogger.Log($"[Sleep] panel: screen {(on ? "on" : "off")} notice during a display switch; ignored");
                        return;
                    }
                    // The screen is held on while dark, so off and on again means the device slept after all (Windows
                    // took a press because the daemon was gone). Whoever woke it must not be left behind a black
                    // screen with the controls off: leave download mode.
                    if (!on) _darkScreenWentOff = true;
                    else if (_darkScreenWentOff)
                    {
                        DebugLogger.Log("[Sleep] the device slept and woke while download mode was dark: leaving download mode");
                        _wokeTicks = Stopwatch.GetTimestamp();
                        _cancel?.Cancel();
                    }
                    return;
                }
                if (Current != State.Asleep) return;
                if (!on)
                {
                    _sawScreenOff = true;
                    _screenOff?.TrySetResult();
                }
                else if (_sawScreenOff) _screenOn?.TrySetResult();
            });
        }

        /// <summary>Scarlett is closing: never leave the screen dark or the power limit held down.</summary>
        public static void ShutDown()
        {
            UserActivity.Input -= OnUserInput;
            QuickResume.Changed -= OnQuickResumeChanged;
            if (_pendingResume is string waiting)
            {
                DebugLogger.Log($"[Sleep] Scarlett is closing: {FrozenName(waiting)} stays frozen in Quick Resume");
                _pendingResume = null;
            }
            _pendingControllerOff = false;
            _cancel?.Cancel();
            _ = LeavePowerSaving();
            // The controller never stays off without Scarlett (off for a frozen game, or by a sleep flow cut short).
            if (Handheld.Current.ControllerPower?.IsOff == true)
            {
                var ui = _ui;
                _hardwareWork = _hardwareWork.ContinueWith(_ => Safely("turning the controls on", () => Handheld.Current.ControllerPower?.TurnOnBeforeExit(DispatcherPost.To(ui))), TaskScheduler.Default);
            }
            ResumePausedDownloads();
            try { _hardwareWork.Wait(TimeSpan.FromSeconds(4)); } catch { }
            // Long enough to get the Off task started; it finishes on its own after Scarlett is gone, and anything left
            // over is finished at the next start (the marker stays until the virtual display is confirmed off).
            try { PanelOff.TurningOff.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }

        private static void OnPowerButton(long holdMs)
        {
            _screen?.SetPowerButtonPressed(false);
            if (_previewing) return;
            bool justWoke = _wokeTicks != 0 && Stopwatch.GetElapsedTime(_wokeTicks) < WakePressGuard;
            switch (SleepModeDecision.ForPowerButton(Current, holdMs, justWoke, _sawScreenOff))
            {
                case SleepPressAction.Start:
                    Begin("power button");
                    break;
                case SleepPressAction.PauseDownloadsAndSleep:
                    DebugLogger.Log("[Sleep] power button during the download screen: pausing downloads and sleeping now");
                    _sleepNow?.Cancel();
                    break;
                case SleepPressAction.LeaveDownloadMode:
                    DebugLogger.Log("[Sleep] power button: leaving download mode");
                    _cancel?.Cancel();
                    break;
                case SleepPressAction.Wake:
                    // We only run again after waking, so the screen-on notice was missed: don't stay stuck behind a black screen.
                    DebugLogger.Log("[Sleep] power button while asleep: no screen-on notice came; waking up");
                    _screenOn?.TrySetResult();
                    break;
                default:
                    DebugLogger.Log(justWoke && Current == State.Idle
                        ? "[Sleep] power button ignored: the device has only just woken"
                        : $"[Sleep] power button ignored ({Current})");
                    break;
            }
        }

        /// <summary>Controller input while the flow runs (ShellPage.OnPad): B cancels the download screen, nothing else does anything.</summary>
        public static void OnPadButton(PadButton button)
        {
            if (_previewing || !SleepModeDecision.PadCancelsDownloadMode(Current, button == PadButton.B)) return;
            DebugLogger.Log("[Sleep] B: leaving download mode");
            _cancel?.Cancel();
        }

        private static IReadOnlyList<DownloadJob> ActiveJobs() => DownloadManager.ActiveJobs.ToList();

        private static bool DownloadsWorking() => SleepModeDecision.IsDownloadMode(DownloadManager.Jobs.Select(job => job.State.ToString()));

        private static async void Begin(string why)
        {
            if (Current != State.Idle) return;
            // Download mode as the setting has it at this press (Only on charger: plugged in now). Without it, working
            // downloads are paused for the sleep as when download mode is skipped with a second press, and resumed on wake.
            var jobStates = DownloadManager.Jobs.Select(job => job.State.ToString()).ToList();
            bool download = SleepModeDecision.IsDownloadMode(jobStates, SettingsStore.Data.DownloadMode, PowerService.Source == PowerSource.Plugged);
            bool pauseDownloads = !download && SleepModeDecision.IsDownloadMode(jobStates);
            // Through the quick menu's sidebar, if it is up: the game beside it is the one to freeze and bring back.
            var frontWindow = GameSession.PlayerForeground;
            var frontGame = PowerService.GameForForegroundProcess(GameSession.ForegroundProcessId);
            var cancel = _cancel = new CancellationTokenSource();
            var sleepNow = _sleepNow = new CancellationTokenSource();
            var clock = _flowClock = Stopwatch.StartNew();
            // When the device went to sleep (Stopwatch timestamp); 0 while it hasn't, or if it never does.
            long sleptAt = 0;
            // The game in front, once frozen: resumed after the sleep.
            string? resumeKey = null;
            // The Hibernate setting plans this sleep now, while the animation runs: the battery as it is, the timeout
            // into the plans. Download mode can be hours long, so there it is planned when the sleep itself comes.
            var hibernate = download ? null : Hibernation.PrepareAsync();
            Current = download ? State.DownloadIntro : State.SleepAnimating;
            // The sleep screens belong to the power button and B: a tap on the controller's touchpad is a click that takes
            // the screen from them, and the performance overlay would then come up over the dark screen.
            Safely("holding the touchpad off", () => Handheld.Current.ControllerConfig?.Touchpad?.HoldOff(true));
            OverlayService.Changed();
            // The press that wakes the device must be seen even with a game in front.
            IdleSleep.UpdateControllerWatch();
            DebugLogger.Log($"[Sleep] {why}: {(download ? "download mode" : pauseDownloads ? "going to sleep, downloads paused (no download mode)" : "going to sleep")}, in front: {frontGame?.Name ?? "no game"}");

            SleepScreen screen;
            try { screen = Show(frontGame != null ? frontWindow : App.MainHwnd); }
            catch (Exception ex)
            {
                // Without the screen, at least sleep: the press was already taken from the daemon.
                DebugLogger.Log($"[Sleep] couldn't show the sleep screen: {ex}");
                Finish();
                _ = Task.Run(PowerActions.Sleep);
                return;
            }

            // A dark screen still takes touch: Windows' edge swipes (Task View from the bottom) stay off until the flow ends.
            try { EdgeSwipeBlock.Hold(_surface?.Handle ?? IntPtr.Zero, App.MainHwnd, frontGame != null ? frontWindow : IntPtr.Zero); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] holding the edge swipes off failed: {ex.Message}"); }

            bool controllerOff = false;
            // When the device was asked to sleep, for Windows' own record of the wake.
            var sleepUtc = DateTime.UtcNow;
            try
            {
                try
                {
                    if (download)
                    {
                        Safely("measuring the download speed", DarkPowerTracker.MarkBeforeDark);
                        screen.ShowDownloadMode(ActiveJobs());
                    }
                    else
                    {
                        if (pauseDownloads) PauseDownloadsForSleep();
                        screen.ShowGoingToSleep(downloadsPaused: pauseDownloads);
                        controllerOff = await ControllerOffBeforeFreezeAsync(frontGame);
                    }
                    resumeKey = await FreezeGamesAsync(frontGame);
                    if (download && await DownloadModeAsync(screen, clock, HoldControls(), cancel.Token, sleepNow.Token))
                    {
                        // Power press during the download screen: pause the downloads and sleep like the sleep path.
                        Current = State.SleepAnimating;
                        PauseDownloadsForSleep();
                        screen.ShowGoingToSleep(downloadsPaused: true);
                        await Task.Delay(SleepScreen.SleepTime);
                    }
                    else if (!download && SleepScreen.SleepTime - clock.Elapsed is var left && left > TimeSpan.Zero) await Task.Delay(left);
                    // The controller drops at standby and comes back at wake: never with a frozen game waiting and the
                    // controller on (download mode keeps it on for B until dark, a power press there sleeps at once).
                    // The plain switch: the game is frozen by now, and a controller mode switch is only for before the
                    // freeze (TurnOffForFreeze, at most once per sleep).
                    if (resumeKey != null && Handheld.Current.ControllerPower is { IsOff: false } controller) await Task.Run(() => Safely("turning the controls off", () => { if (controller.Present) controller.TurnOff(); }));
                    Current = State.Asleep;
                    await HibernatePlannedAsync(hibernate ?? Hibernation.PrepareAsync());
                    sleepUtc = DateTime.UtcNow;
                    HostApi.HostEvents.DeviceSleep();
                    sleptAt = await SleepUntilWakeAsync();
                    HostApi.HostEvents.DeviceWake(slept: sleptAt != 0);
                }
                catch (OperationCanceledException) { DebugLogger.Log("[Sleep] download mode cancelled"); }
                finally
                {
                    _ = LeavePowerSaving(HoldControls());
                    // Never asleep: the sleep's own hibernate timeout leaves the plans now. Awake again: it stays
                    // until someone uses the device, so a sleep Windows starts again by itself hibernates the same.
                    Hibernation.FlowOver(sleptAt);
                }
                ResumePausedDownloads();
                Current = State.Waking;
                await screen.FadeOutAsync();
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] sleep flow failed: {ex}"); }
            finally { Finish(); }

            // Power saving's own way back first (the controls stay off for a frozen game), so what's off is known.
            var back = LeavePowerSaving(HoldControls());
            if (await Task.WhenAny(back, Task.Delay(TimeSpan.FromSeconds(8))) != back) DebugLogger.Log("[Sleep] leaving power saving is taking long; going on anyway");
            bool controlsOff = controllerOff || Handheld.Current.ControllerPower?.IsOff == true || _pendingControllerOff;

            // The game that was in front comes back with the first input after the device went to sleep, which may
            // already have come (the press that woke it), or at once when it never slept. Otherwise it stays frozen
            // until someone uses the device (OnUserInput). A game still waiting from an earlier sleep waits on.
            var waiting = _pendingResume;
            _pendingResume = null;
            _pendingControllerOff = false;
            if (SleepModeDecision.ResumeAfterFlow(resumeKey, sleptAt, waiting, _pendingSince) is not var (key, since))
            {
                if (controlsOff) await TurnControlsOnAsync("no frozen game to resume");
                return;
            }
            // With the controller off, the press that woke the device is the only input there was, and Scarlett
            // doesn't see it: Windows' own record of the wake says whether it was the power button.
            if (since != 0 && controlsOff && !UserActivity.InputSince(since) && await WokenByPowerButtonAsync(sleepUtc)) UserActivity.Note();
            if (since != 0 && !UserActivity.InputSince(since))
            {
                _pendingResume = key;
                _pendingSince = since;
                // Off until the game runs again: it would get the controller's return as soon as it's unfrozen.
                _pendingControllerOff = controlsOff;
                IdleSleep.UpdateControllerWatch();
                DebugLogger.Log(sleptAt != 0
                    ? $"[Sleep] woke without anyone using the device: {FrozenName(key)} stays frozen until a button is pressed{(controlsOff ? " (the controller stays off)" : "")}"
                    : $"[Sleep] {FrozenName(key)} stays frozen until a button is pressed");
                return;
            }
            if (since != 0) DebugLogger.Log($"[Sleep] input after waking: resuming {FrozenName(key)}");
            await ResumeFrozenAsync(key, controlsOff);

            // Leaving power saving keeps the controls off while a frozen game waits for them (this flow's, or an earlier one's).
            bool HoldControls() => resumeKey != null || _pendingControllerOff;

            void Finish()
            {
                _ = LeavePowerSaving(HoldControls());
                // Every way out, also before the sleep screen was up: a sleep that never happened gives its hibernate
                // timeout back (does nothing when the flow already said how it ended).
                Hibernation.FlowOver(sleptAt);
                ResumePausedDownloads();
                try { _surface?.Hide(); if (_surface != null) _surface.Content = null; }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] hiding the sleep screen failed: {ex.Message}"); }
                _screen = null;
                _cancel = null;
                _sleepNow = null;
                cancel.Dispose();
                sleepNow.Dispose();
                _screenOff = _screenOn = _queueChanged = null;
                _sawScreenOff = _darkScreenWentOff = false;
                _flowClock = null;
                Current = State.Idle;
                Safely("giving the touchpad back", () => Handheld.Current.ControllerConfig?.Touchpad?.HoldOff(false));
                OverlayService.Changed();
                try { EdgeSwipeBlock.Release(); }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] giving the edge swipes back failed: {ex.Message}"); }
                // Checks of Scarlett's window are held while dark or asleep: look now that the flow is over.
                App.CheckMainWindowFullScreen("the sleep flow ended");
            }
        }

        /// <summary>A fresh screen in the reused surface, over the game in front or over Scarlett, covering the display.</summary>
        private static SleepScreen Show(IntPtr over)
        {
            _surface ??= new GameSurfaceWindow();
            var screen = new SleepScreen();
            _screen = screen;
            _surface.Content = screen;
            _surfaceOver = over != IntPtr.Zero ? over : App.MainHwnd;
            _surface.ShowOver(_surfaceOver);
            var b = _surface.Bounds;
            DebugLogger.Log($"[Sleep] sleep screen over the display at {b.X},{b.Y} {b.Width}x{b.Height}");
            // What is really there, now and once it has been laid out and drawn: the screen left a strip of the display
            // uncovered on a Legion Go 2 while this line said it covered all of it.
            var surface = _surface;
            DebugLogger.Log($"[Sleep] sleep screen as shown: {surface.Describe()}");
            // Kept in a field: a timer nothing holds may be collected before it fires.
            var later = _describeLater = _ui?.CreateTimer();
            if (later != null)
            {
                later.Interval = TimeSpan.FromMilliseconds(600);
                later.IsRepeating = false;
                later.Tick += (_, _) => { if (ReferenceEquals(_screen, screen)) DebugLogger.Log($"[Sleep] sleep screen after 600 ms: {surface.Describe()}"); };
                later.Start();
            }
            return screen;
        }

        /// <summary>
        /// Before the game in front is frozen for sleep: switch the Ally's controller off, and give the game a moment to
        /// take that while it runs. Otherwise the controller drops at standby and comes back at wake while the game is
        /// frozen, and Windows hands the game those changes right after it's unfrozen: Unity games crashed on exactly
        /// that (Haste, Silksong: a null read in UnityPlayer.dll under a Windows.Gaming.Input device event, 2026-12-08,
        /// with and without a controller reset by Scarlett). It stays off while the game waits for the first input after
        /// waking, and the resume switches it on again once the game runs, which is also the reconnect Steam Input needs:
        /// one connect. Not in download mode, where B on the controller cancels
        /// the download screen: there the controls go off when it goes dark (or right before standby), with the game
        /// already frozen, and stay off until it runs again. The game then only sees the controller gone, as it is.
        /// The one place a controller's mode is switched (IControllerPower.TurnOffForFreeze: a Legion Go 2 with Switch
        /// controller mode): once per sleep, before the freeze, never in download mode. True when it went off.
        /// </summary>
        private static async Task<bool> ControllerOffBeforeFreezeAsync(Game? front)
        {
            if (front == null || front.IsApp || !SettingsStore.Data.AutoSuspendOnSwitch || QuickResume.IsSuspended(front.Key)) return false;
            bool off = await Task.Run(() => Handheld.Current.ControllerPower is { Present: true } controls && controls.TurnOffForFreeze());
            if (off) await Task.Delay(ControllerOffSettle);
            return off;
        }

        /// <summary>How long a game runs after the controller went off, before it's frozen for sleep.</summary>
        private static readonly TimeSpan ControllerOffSettle = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// The display changed mode while the sleep screen is up (a game's own resolution giving way to the desktop's, or
        /// the screen coming back after sleep): fit it to the display again, so none of the game shows past its edge.
        /// A switch to or from the virtual display is left to <see cref="RefitWindowsSoon"/>. UI thread.
        /// </summary>
        private static void RefitAfterDisplayChange()
        {
            if (_screen == null || _surface == null || _previewing || PanelOff.IgnoringDisplayNotices) return;
            var display = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_surfaceOver), Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            var now = DevPreview.DemoBounds ?? display.OuterBounds;
            var was = _surface.Bounds;
            if (now.X == was.X && now.Y == was.Y && now.Width == was.Width && now.Height == was.Height) return;
            DebugLogger.Log($"[Sleep] the display changed under the sleep screen ({was.Width}x{was.Height} → {now.Width}x{now.Height}); fitting it again");
            try { _surface.ShowOver(_surfaceOver); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] fitting the sleep screen again failed: {ex.Message}"); }
        }

        /// <summary>
        /// With Quick Resume's auto-suspend on, freeze every running game (kept in RAM: see QuickResume.FreezeForSleepAsync).
        /// Returns the key of the game that was in front if it was frozen, to resume it once someone uses the device.
        /// A game already frozen (by Quick Resume, or by an earlier sleep and still waiting) is left as it is.
        /// </summary>
        private static async Task<string?> FreezeGamesAsync(Game? front)
        {
            if (!SettingsStore.Data.AutoSuspendOnSwitch) return null;
            string? frozenFront = null;
            foreach (var game in PowerService.RunningGames())
            {
                if (game.IsApp || QuickResume.IsSuspended(game.Key)) continue;
                bool inFront = game.Key == front?.Key;
                var error = await QuickResume.FreezeForSleepAsync(game, inFront);
                if (error != null) DebugLogger.Log($"[Sleep] {game.Name} not frozen: {error}");
                else if (inFront) frozenFront = game.Key;
            }
            return frozenFront;
        }

        /// <summary>
        /// The download screen and its countdown, then dark power saving until the queue is done. Returns true when a
        /// power press during the download screen asked to pause and sleep now; throws OperationCanceledException when
        /// download mode was left (B, or a press while dark).
        /// </summary>
        private static async Task<bool> DownloadModeAsync(SleepScreen screen, Stopwatch clock, bool holdControls, CancellationToken cancel, CancellationToken sleepNow)
        {
            using var screenUp = CancellationTokenSource.CreateLinkedTokenSource(cancel, sleepNow);
            try
            {
                _screenOffAt = SleepScreen.DownloadIntroTime + SleepScreen.DownloadScreenTime;
                while (true)
                {
                    screenUp.Token.ThrowIfCancellationRequested();
                    var left = _screenOffAt - clock.Elapsed;
                    if (left <= TimeSpan.Zero) break;
                    if (clock.Elapsed >= SleepScreen.DownloadIntroTime) Current = State.DownloadCountdown;
                    screen.UpdateDownloads(ActiveJobs(), left);
                    // Land on whole seconds of the countdown.
                    var step = TimeSpan.FromTicks(left.Ticks % TimeSpan.TicksPerSecond);
                    await Task.Delay(step > TimeSpan.FromMilliseconds(50) ? step : TimeSpan.FromSeconds(1), screenUp.Token);
                }
                Current = State.DownloadCountdown;
                screen.UpdateDownloads(ActiveJobs(), TimeSpan.Zero);
                screen.GoDark();
                await Task.Delay(SleepScreen.DarkTime, screenUp.Token);
            }
            catch (OperationCanceledException) when (sleepNow.IsCancellationRequested && !cancel.IsCancellationRequested)
            {
                return true;
            }

            Current = State.DownloadDark;
            if (DownloadsWorking()) EnterPowerSaving();
            while (DownloadsWorking())
            {
                var changed = _queueChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancel.Register(() => changed.TrySetResult()))
                    await Task.WhenAny(changed.Task, Task.Delay(QueueRecheck));
                cancel.ThrowIfCancellationRequested();
            }
            DebugLogger.Log("[Sleep] downloads finished: going to sleep");
            await LeaveBeforeSleepAsync(holdControls, cancel);
            return false;
        }

        /// <summary>
        /// Leave power saving and wait (bounded) until the desktop is back on the built-in panel and the virtual display
        /// is off, so the device never sleeps and wakes onto a display that isn't there. Without a panel switch this
        /// returns as soon as the screen and controls are back, as before. Throws OperationCanceledException (no sleep)
        /// when the panel isn't verified back.
        /// </summary>
        private static async Task LeaveBeforeSleepAsync(bool holdControls, CancellationToken cancel)
        {
            var leave = LeavePowerSaving(holdControls);
            if (await Task.WhenAny(leave, Task.Delay(LeaveBeforeSleep, cancel)) != leave && !cancel.IsCancellationRequested)
                DebugLogger.Log($"[Sleep] leaving power saving took over {LeaveBeforeSleep.TotalSeconds:0} s");
            cancel.ThrowIfCancellationRequested();
            var off = PanelOff.TurningOff;
            if (!off.IsCompleted)
            {
                DebugLogger.Log("[Sleep] panel: waiting for the virtual display to turn off before sleeping");
                if (await Task.WhenAny(off, Task.Delay(VirtualOffBeforeSleep, cancel)) != off && !cancel.IsCancellationRequested)
                    DebugLogger.Log($"[Sleep] panel: the virtual display isn't confirmed off after {VirtualOffBeforeSleep.TotalSeconds:0} s");
            }
            // Notices from the switch must not be taken for this sleep's own screen-off and screen-on.
            cancel.ThrowIfCancellationRequested();
            if (PanelOff.QuietLeft is var quiet && quiet > TimeSpan.Zero) await Task.Delay(quiet, cancel);
            if (!await Task.Run(PanelOff.SafeToSleep))
            {
                DebugLogger.Log("[Sleep] panel: the desktop isn't verified back on the built-in panel; not sleeping");
                throw new OperationCanceledException();
            }
        }

        /// <summary>Hold the queue and pause every download that can be paused; the ones paused here are resumed on wake.</summary>
        private static void PauseDownloadsForSleep()
        {
            DownloadManager.HoldQueue(true);
            _queueHeld = true;
            foreach (var job in DownloadManager.ActiveJobs.ToList())
            {
                if (!job.CanPause || job.State is not (DownloadState.Downloading or DownloadState.Starting)) continue;
                DownloadManager.Pause(job);
                if (job.State == DownloadState.Paused) _pausedDownloads.Add(job);
            }
            DebugLogger.Log($"[Sleep] paused {_pausedDownloads.Count} download(s) for sleep");
        }

        /// <summary>Resume exactly the downloads this flow paused, and let the queue move again. Safe to call any number of times.</summary>
        private static void ResumePausedDownloads()
        {
            if (_pausedDownloads.Count > 0) DebugLogger.Log($"[Sleep] resuming {_pausedDownloads.Count} download(s)");
            foreach (var job in _pausedDownloads)
            {
                try { if (job.State == DownloadState.Paused) DownloadManager.Resume(job); }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] resuming {job.Title} failed: {ex.Message}"); }
            }
            _pausedDownloads.Clear();
            if (_queueHeld)
            {
                _queueHeld = false;
                DownloadManager.HoldQueue(false);
            }
        }

        private static void OnDownloadsChanged()
        {
            if (_screen == null || _previewing) return;
            if (Current is State.DownloadIntro or State.DownloadCountdown && _flowClock != null)
            {
                var left = _screenOffAt - _flowClock.Elapsed;
                _screen.UpdateDownloads(ActiveJobs(), left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            else if (Current == State.DownloadDark) _queueChanged?.TrySetResult();
        }

        /// <summary>
        /// Give the Hibernate setting's plan for this sleep a moment to reach the power plans: Windows counts the
        /// hibernate timeout from them once the device is in standby, when Scarlett no longer runs.
        /// </summary>
        private static async Task HibernatePlannedAsync(Task<HibernatePlan?> planned)
        {
            try
            {
                if (await Task.WhenAny(planned, Task.Delay(HibernatePlanWait)) != planned)
                    DebugLogger.Log("[Sleep] hibernate: the plan isn't ready; sleeping without waiting for it");
                else await planned;
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] hibernate: planning failed: {ex.Message}"); }
        }

        /// <summary>
        /// Ask Windows to sleep and wait for the screen to come back on. Returns when the screen went off (Stopwatch
        /// timestamp), or 0 when it never did and Scarlett gave up.
        /// </summary>
        private static async Task<long> SleepUntilWakeAsync()
        {
            _sawScreenOff = false;
            var off = _screenOff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var on = _screenOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            long asked = Stopwatch.GetTimestamp();

            // First through Scarlett's own windows: a frozen game can't answer a broadcast (see PowerActions.SleepFrom).
            if (!PowerActions.SleepFrom(App.MainHwnd) || !await ScreenWentOffAsync())
            {
                // Then through the overlay's window: a plain window on its own thread, where Windows' default handling
                // turns the screen off (as for the power button daemon's window).
                DebugLogger.Log("[Sleep] the screen didn't turn off; asking through the overlay's window");
                if (!PowerActions.SleepFrom(OverlayService.Window) || !await ScreenWentOffAsync())
                {
                    // Every window only when no game is frozen: a frozen game keeps the request and would sleep the
                    // device again the moment it is resumed.
                    if (QuickResume.HasSuspendedGames)
                    {
                        DebugLogger.Log("[Sleep] the screen still didn't turn off, and games are frozen (no asking every window); giving up");
                        return 0;
                    }
                    // The way Scarlett's Sleep has always worked, bounded and off the UI thread: the broadcast can stall.
                    DebugLogger.Log("[Sleep] the screen still didn't turn off; asking every window");
                    _ = Task.Run(() => PowerActions.SleepBounded(ScreenOffTimeout));
                    if (!await ScreenWentOffAsync())
                    {
                        DebugLogger.Log("[Sleep] the screen still didn't turn off; giving up");
                        return 0;
                    }
                }
            }
            _sawScreenOff = true;
            // The notice's own timestamp: input from then on is someone using the device after it went to sleep.
            long offAt = Interlocked.Read(ref _screenOffTicks);
            long sleptAt = offAt > asked ? offAt : asked;
            await ScreenBackOnAsync(on.Task);
            _wokeTicks = Stopwatch.GetTimestamp();
            DebugLogger.Log("[Sleep] woke up");
            App.CheckMainWindowFullScreen("the device woke up");
            return sleptAt;

            // The UI thread may only hear of the screen going off after waking, so the notice's own timestamp counts too.
            async Task<bool> ScreenWentOffAsync() =>
                await Task.WhenAny(off.Task, Task.Delay(ScreenOffTimeout)) == off.Task || Interlocked.Read(ref _screenOffTicks) > asked;
        }

        /// <summary>
        /// Input from anyone (UserActivity, UI thread): the game a wake nobody asked for left frozen comes back. Looked
        /// at a moment later, so a power press that starts another sleep gets there first (that sleep keeps it waiting).
        /// </summary>
        private static void OnUserInput()
        {
            if (_pendingResume == null || _ui == null) return;
            _ui.TryEnqueue(() =>
            {
                if (_pendingResume is not string key || Active || _previewing || !UserActivity.InputSince(_pendingSince)) return;
                bool controlsOff = _pendingControllerOff;
                _pendingResume = null;
                _pendingControllerOff = false;
                DebugLogger.Log($"[Sleep] input after waking: resuming {FrozenName(key)}");
                _ = ResumeFrozenAsync(key, controlsOff);
            });
        }

        /// <summary>
        /// Quick Resume changed: if the game waiting for input left it (closed, ended, resumed from Quick Resume), there
        /// is nothing to resume, and a controller held off for it comes back on.
        /// </summary>
        private static void OnQuickResumeChanged()
        {
            if (_pendingResume == null || _ui == null) return;
            _ui.TryEnqueue(() =>
            {
                if (_pendingResume is not string key || QuickResume.IsSuspended(key)) return;
                bool controlsOff = _pendingControllerOff;
                _pendingResume = null;
                _pendingControllerOff = false;
                DebugLogger.Log($"[Sleep] {key} left Quick Resume while it waited for input; nothing to resume");
                if (controlsOff) _ = TurnControlsOnAsync("the frozen game left Quick Resume");
            });
        }

        /// <summary>
        /// Thaw the game frozen for a sleep and bring it to the front, unless Quick Resume already resumed or closed it.
        /// With the controller off for it, the resume switches it on once the game runs; any way that doesn't happen, it
        /// comes on here.
        /// </summary>
        private static async Task ResumeFrozenAsync(string key, bool controlsOff)
        {
            if (!QuickResume.IsSuspended(key))
                DebugLogger.Log($"[Sleep] {key} isn't frozen any more (resumed or closed from Quick Resume); nothing to resume");
            else
            {
                try { await QuickResume.ResumeAsync(key, controllerOff: controlsOff); }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] resuming after sleep failed: {ex.Message}"); }
            }
            if (controlsOff || Handheld.Current.ControllerPower?.IsOff == true) await TurnControlsOnAsync("after the resume");
        }

        /// <summary>The controller on again (does nothing if it's on), off the UI thread.</summary>
        private static Task TurnControlsOnAsync(string why)
        {
            if (Handheld.Current.ControllerPower?.IsOff != true) return Task.CompletedTask;
            DebugLogger.Log($"[Sleep] turning the controls on: {why}");
            var ui = _ui;
            return Task.Run(() => Safely("turning the controls on", () => Handheld.Current.ControllerPower?.TurnOn(DispatcherPost.To(ui))));
        }

        /// <summary>
        /// Whether the device last woke through the power button, from Windows' own record (Kernel-Power 507, leaving
        /// Modern Standby, with Reason 1; or 107, back from hibernate, which only the button does). The record may come
        /// a moment after the screen is back, so it is looked for a few times. True also when it can't be told (no record,
        /// the log unreadable): the game then comes back as it did before waiting for input. False only for a wake with
        /// another reason (the charger, a timer).
        /// </summary>
        private static async Task<bool> WokenByPowerButtonAsync(DateTime sleepUtc)
        {
            for (int look = 0; look < 3; look++)
            {
                if (look > 0) await Task.Delay(TimeSpan.FromMilliseconds(600));
                var xml = await Task.Run(() => Hibernation.QueryEventLog(SleepEvidence.WakeQueryArguments(sleepUtc.AddSeconds(-5))));
                if (xml == null) break;
                if (SleepEvidence.WakeByPowerButton(xml) is bool button)
                {
                    DebugLogger.Log(button ? "[Sleep] Windows says the power button woke the device" : "[Sleep] Windows says something other than the power button woke the device");
                    return button;
                }
            }
            DebugLogger.Log("[Sleep] Windows' record of the wake can't be read; taking it as the power button");
            return true;
        }

        private static string FrozenName(string key) => QuickResume.Games.FirstOrDefault(g => g.Key == key)?.Name ?? key;

        /// <summary>
        /// Wait for the screen-on notice. The device may come back from a hibernate (the Hibernate setting), and
        /// whether that notice always follows one isn't known, so the wall clock is watched as well: Scarlett doesn't
        /// run while the device sleeps, and a jump between two looks at the clock means it is running again. If the
        /// notice doesn't follow, Windows is asked for the screen's state, and "on" arrives like the notice would
        /// have. Standby lets Scarlett run for a moment now and then; the answer is "off" then and nothing happens.
        /// </summary>
        private static async Task ScreenBackOnAsync(Task on)
        {
            var last = DateTime.UtcNow;
            while (await Task.WhenAny(on, Task.Delay(WakeLook)) != on)
            {
                var now = DateTime.UtcNow;
                bool stoodStill = now - last >= StoodStill;
                last = now;
                if (!stoodStill) continue;
                if (await Task.WhenAny(on, Task.Delay(WakeNoticeGrace)) == on) return;
                DebugLogger.Log("[Sleep] running again and no screen-on notice yet; asking for the screen's state");
                OverlayService.AskDisplayState();
                last = DateTime.UtcNow;
            }
        }

        // ── Power saving while dark ───────────────────────────────────────

        private static void EnterPowerSaving()
        {
            if (_powerSaving) return;
            _powerSaving = true;
            DebugLogger.Log("[Sleep] download mode: screen and controls off, lowest power limit");
            _stayAwake = StayAwakeRequest.Create("Scarlett is finishing downloads with the screen off");
            var panelCancel = _panelCancel = new CancellationTokenSource();
            // Before the limit drops: the tracker takes the speed before dark at the normal limit.
            if (_ui != null && !_previewing) Safely("starting the power tracker", () => DarkPowerTracker.Start(_ui));
            if (PowerService.Supported && PowerService.ScarlettControl)
            {
                PowerService.SetOverrideWatts(DarkWatts());
                _wattsOverridden = true;
            }
            else DebugLogger.Log("[Sleep] the power limit can't be changed here (Scarlett isn't controlling power); leaving it");
            _hardwareWork = _hardwareWork.ContinueWith(_ =>
            {
                Safely("turning the screen off", ScreenPower.TurnOff);
                // The stick lights go dark with the screen, while the controller still listens (only lights Scarlett set).
                Safely("turning the lights off", () => Handheld.Current.Lighting?.SetDark(true));
                // Only where the controller was found: anywhere else the switch fails, and its failure path writes the
                // controller's mapping again for nothing.
                Safely("turning the controls off", () => { if (Handheld.Current.ControllerPower is { Present: true } controls) controls.TurnOff(); });
                // Brightness 0 is already there: the panel switch only goes further, and falls back to it.
                Safely("turning the panel off", () => PanelOff.Enter(panelCancel.Token));
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// The limit while dark: <see cref="DarkLimit.Default"/> (or the dev-dark-watts file's value) where the backend
        /// may go below <see cref="PowerService.StandardMinWatts"/>, else <see cref="PowerService.StandardMinWatts"/>. The file
        /// is read each time (a few bytes in LocalState) and left in place.
        /// </summary>
        private static int DarkWatts()
        {
            if (PowerService.Backend?.LowerDarkLimit != true)
            {
                DebugLogger.Log($"[Sleep] power: {PowerService.StandardMinWatts} W, the standard floor on this device");
                return PowerService.StandardMinWatts;
            }
            string? text = null, error = null;
            try
            {
                var file = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, DarkLimit.FileName);
                if (File.Exists(file)) text = File.ReadAllText(file);
            }
            catch (Exception ex) { error = ex.Message; }
            var (watts, log) = DarkLimit.Choose(text, error);
            DebugLogger.Log($"[Sleep] power: {log}");
            return watts;
        }

        /// <summary>
        /// The one way out of power saving. Safe to call any number of times, from every exit. Returns the hardware work
        /// that puts things back: the desktop on the built-in panel first, then the controls and the brightness, then
        /// (in the background, see <see cref="PanelOff.TurningOff"/>) the virtual display off. With
        /// <paramref name="holdControls"/> the controls stay off: a frozen game waits to get them back as it runs.
        /// </summary>
        private static Task LeavePowerSaving(bool holdControls = false)
        {
            if (!_powerSaving) return _hardwareWork;
            _powerSaving = false;
            DebugLogger.Log("[Sleep] leaving download mode's power saving");
            // Before the override goes, so the summary names the limit that was in force.
            Safely("stopping the power tracker", DarkPowerTracker.Stop);
            if (_wattsOverridden)
            {
                _wattsOverridden = false;
                try { PowerService.SetOverrideWatts(null); }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] clearing the power limit override failed: {ex.Message}"); }
            }
            // A panel switch-on still under way stops now instead of holding up the way back.
            var panelCancel = _panelCancel;
            _panelCancel = null;
            try { panelCancel?.Cancel(); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: cancelling the switch failed: {ex.Message}"); }
            // Kept until the picture is back: the system must not idle into standby with the panel out of the desktop.
            var stayAwake = _stayAwake;
            _stayAwake = null;
            var ui = _ui;
            return _hardwareWork = _hardwareWork.ContinueWith(_ =>
            {
                var panel = PanelRestore.NotNeeded;
                Safely("putting the desktop back on the built-in panel", () => panel = PanelOff.RestoreLayout("leaving download mode"));
                if (holdControls) DebugLogger.Log("[Sleep] the controls stay off until the frozen game has resumed");
                else Safely("turning the controls on", () => Handheld.Current.ControllerPower?.TurnOn(DispatcherPost.To(ui)));
                Safely("turning the lights on", () => Handheld.Current.Lighting?.SetDark(false));
                Safely("turning the screen on", ScreenPower.TurnOn);
                Safely("releasing the power request", () => stayAwake?.Dispose());
                panelCancel?.Dispose();
                if (panel == PanelRestore.NotNeeded) return;
                ui?.TryEnqueue(RefitWindowsSoon);
                PanelOff.StartTurningOff("leaving download mode");
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// After the desktop came back from the virtual display: Windows moves the windows back a moment later, sometimes
        /// at the virtual display's size or out of full screen. Fit Scarlett's window and the sleep screen to the panel
        /// again, and look at Scarlett's window once more a few seconds later: Windows keeps moving windows around for a
        /// couple of seconds after a layout change. UI thread.
        /// </summary>
        private static async void RefitWindowsSoon()
        {
            try
            {
                await Task.Delay(1500);
                App.RefitMainWindow();
                if (_screen != null && _surface != null)
                {
                    DebugLogger.Log("[Sleep] panel: fitting the sleep screen to the built-in panel again");
                    _surface.ShowOver(_surfaceOver);
                }
                await Task.Delay(4000);
                App.RefitMainWindow();
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: refitting the windows failed: {ex.Message}"); }
        }

        private static void Safely(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] {what} failed: {ex.Message}"); }
        }
    }
}
