using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Quick Resume: freeze a game's processes and push their memory out to the page file, so the RAM is
    /// free for the game you play next. Resuming unfreezes it; Windows reads the memory back as the game
    /// touches it. Survives sleep (and hibernate), not a restart.
    /// How many fit depends on memory, not a count: a frozen game still holds its memory commitment
    /// (RAM + page file). Scarlett keeps <see cref="ReserveBytes"/> of that free for the game you play next;
    /// when it would drop below, the oldest suspended games are unfrozen and asked to quit (they save).
    /// </summary>
    /// <remarks>
    /// The list of suspended games is changed on the UI thread, under <see cref="_gate"/>; anything that reads it from
    /// another thread takes the lock too.
    /// </remarks>
    public static class QuickResume
    {
        /// <summary>Commit kept free for the next game (big games commit 8–10 GB).</summary>
        public const long ReserveBytes = 10L << 30;

        /// <summary>
        /// How long a game closed to make room gets to save and end. It first reads its memory back from the page file,
        /// which for a big game takes a while on its own.
        /// </summary>
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(30);

        /// <summary>How long a resumed game gets to answer again (its memory comes back from the page file first).</summary>
        private static readonly TimeSpan RespondTimeout = TimeSpan.FromSeconds(10);

        /// <summary>
        /// How long a resumed game runs, from answering again, before the built-in controller is reconnected for it
        /// (see <see cref="ReconnectController"/>): time to handle the device changes it missed while frozen.
        /// </summary>
        private static readonly TimeSpan ReconnectSettle = TimeSpan.FromSeconds(2);

        /// <summary>
        /// How often the controller is reconnected for a resumed Steam game at most: once, and once more only when Steam
        /// clearly gave it to another app. Every reconnect shows as the controller connecting again.
        /// </summary>
        private const int ReconnectAttempts = 2;

        /// <summary>How long the controller must stay open in Steam, with no activation for the game, to count as settled.</summary>
        private static readonly TimeSpan SteamQuiet = TimeSpan.FromSeconds(4);

        /// <summary>
        /// How long Steam is followed after a reconnect. Steam can take far longer to activate the controller (20 s right
        /// after wake, 2026-12-08, likely while the network came back), so running out of time is no reason to reconnect again.
        /// </summary>
        private static readonly TimeSpan SteamSettleLimit = TimeSpan.FromSeconds(8);

        public static event Action? Changed;

        private static readonly object _gate = new();
        private static Microsoft.UI.Dispatching.DispatcherQueue? _ui;
        // A pending device notification per game. True means the built-in controller needs to be reconnected (Steam games).
        private static readonly Dictionary<string, bool> _missedDevices = new();
        private static bool _displayOff;
        private static long? _wakeAt;
        private static (IntPtr Window, long At) _lastBuiltInArrival;
        // When the built-in controller last arrived, whatever was in front (Stopwatch timestamp; 0: never). UI thread.
        private static long _lastBuiltInReturn;
        private static readonly TimeSpan WakeDeviceWindow = TimeSpan.FromSeconds(3);

        private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _watch;

        /// <summary>
        /// Also starts watching suspended games: one that ends without Scarlett (Windows or the game's own launcher closed
        /// it, it crashed…) leaves Quick Resume within a few seconds instead of lingering there.
        /// </summary>
        public static void Init(Microsoft.UI.Dispatching.DispatcherQueue ui)
        {
            _ui = ui;
            if (_watch != null) return;
            Gamepad.GamepadAdded += (_, gamepad) => OnGamepadChanged(gamepad, arrived: true);
            Gamepad.GamepadRemoved += (_, gamepad) => OnGamepadChanged(gamepad, arrived: false);
            _watch = ui.CreateTimer();
            _watch.Interval = TimeSpan.FromSeconds(3);
            _watch.IsRepeating = true;
            _watch.Tick += (_, _) =>
            {
                if (SettingsStore.Data.Suspended.Count == 0) return;
                Prune();
                FrozenGameTrace.CheckAll(Snapshot());
            };
            _watch.Start();
        }

        /// <summary>Generic device changes only need a window notification, except around standby.</summary>
        public static void OnDevicesChanged()
        {
            _ui?.TryEnqueue(() =>
            {
                // Modern Standby can deliver device notifications on either side of display wake.
                bool waking = _displayOff || (_wakeAt is long wake && Stopwatch.GetElapsedTime(wake) < WakeDeviceWindow);
                MarkMissedDevices(reconnect: waking);
            });
        }

        public static void OnSystemWake() => _ui?.TryEnqueue(() =>
        {
            _wakeAt = Stopwatch.GetTimestamp();
            FrozenGameTrace.CheckAll(Snapshot(), "wake");
        });

        private static void OnGamepadChanged(Gamepad gamepad, bool arrived)
        {
            var at = Stopwatch.GetTimestamp();
            var foreground = arrived ? LaunchMonitor.Foreground : IntPtr.Zero;
            bool builtIn = IsBuiltIn(gamepad);
            _ui?.TryEnqueue(() =>
            {
                if (arrived && builtIn)
                {
                    _lastBuiltInArrival = (foreground, at);
                    _lastBuiltInReturn = at;
                }
                // External and virtual gamepads should never trigger a reset of the built-in controller.
                MarkMissedDevices(reconnect: builtIn);
            });
        }

        /// <summary>
        /// The device's own listener saw the built-in controller come back with its XInput gamepad (any thread). On a
        /// Legion Go 2 Windows.Gaming.Input has gone silent after a wake while the controller's own reports still came,
        /// so this is how a resume learns the controller arrived before the game was unfrozen (see
        /// <see cref="ControllerReturnRules"/>). Only noted: it marks no game, as Windows' own notices do that.
        /// </summary>
        public static void OnBuiltInControllerBack()
        {
            var at = Stopwatch.GetTimestamp();
            _ui?.TryEnqueue(() => { if (at > _lastBuiltInReturn) _lastBuiltInReturn = at; });
        }

        private static bool IsBuiltIn(Gamepad gamepad)
        {
            try
            {
                var raw = RawGameController.FromGameController(gamepad);
                return raw != null && Handheld.Current.ControllerConfig?.IsBuiltInGamepad(raw.HardwareVendorId, raw.HardwareProductId) == true;
            }
            catch (Exception ex) { DebugLogger.Log($"[QuickResume] could not identify a changed gamepad: {ex.Message}"); return false; }
        }

        /// <summary>USB ids of the handheld's own gamepad (never throws): for Steam's log, where another pad's opening doesn't count.</summary>
        private static bool IsBuiltInIds(ushort vendorId, ushort productId)
        {
            try { return Handheld.IsBuiltInGamepad(vendorId, productId) || Handheld.Current.ControllerConfig?.IsBuiltInGamepad(vendorId, productId) == true; }
            catch { return true; }
        }

        private static void MarkMissedDevices(bool reconnect)
        {
            foreach (var key in Snapshot().Select(s => s.Key))
            {
                if (reconnect) _missedDevices[key] = true;
                else _missedDevices.TryAdd(key, false);
            }
        }

        /// <summary>
        /// The Steam game was frozen while the controller disconnected and came back (sleep). Steam Input, which runs
        /// inside the game, doesn't recover from missing that: the game ignores the controller until it sees a reconnect
        /// while running. So with the game in front, reconnect the built-in controller once, then follow Steam's
        /// controller log (<paramref name="log"/>) for Steam Input taking it. Only when Steam clearly gave it to another
        /// app is the game brought to the front and the controller reconnected once more. Without Steam's log, once.
        /// <paramref name="afterFirst"/> runs after the first reconnect (the game is uncovered and unpaused).
        /// </summary>
        private static async Task ReconnectController(SuspendedGame entry, string steamApp, IntPtr hwnd, SteamInputLog? log, Func<Task> afterFirst)
        {
            if (log == null) DebugLogger.Log($"[QuickResume] Steam's controller log not found: reconnecting the controller for {entry.Name} once, unchecked");
            for (int attempt = 1; ; attempt++)
            {
                if (attempt > 1)
                {
                    if (!AnyAlive(entry)) { DebugLogger.Log($"[QuickResume] {entry.Name} ended; no more controller reconnects for it"); return; }
                    if (hwnd != IntPtr.Zero && !GameSession.IsForeground(hwnd))
                    {
                        LaunchMonitor.BringToFront(hwnd);
                        await Task.Delay(400);
                    }
                }
                bool reconnected = await ReconnectOnce(entry);
                if (attempt == 1) await afterFirst();
                if (!reconnected) { NudgeDevices(entry); return; }
                if (log == null) return;

                var waited = Stopwatch.StartNew();
                var result = await log.WaitForActivationAsync(steamApp, SteamQuiet, SteamSettleLimit);
                switch (result.Outcome)
                {
                    case SteamInputLog.Outcome.Took:
                        DebugLogger.Log($"[QuickResume] Steam Input took the controller for {entry.Name} {waited.ElapsedMilliseconds} ms after reconnect {attempt}");
                        return;
                    case SteamInputLog.Outcome.OtherApp:
                        DebugLogger.Log($"[QuickResume] Steam Input took the controller for app {result.App}, not {entry.Name} ({steamApp}), after reconnect {attempt}");
                        break;
                    case SteamInputLog.Outcome.Settled:
                        DebugLogger.Log($"[QuickResume] the controller settled in Steam {waited.ElapsedMilliseconds} ms after reconnect {attempt}, with no activation for {entry.Name} ({steamApp}) yet; not reconnecting again");
                        return;
                    default:
                        DebugLogger.Log($"[QuickResume] no activation for {entry.Name} ({steamApp}) in Steam's log {SteamSettleLimit.TotalSeconds:0} s after reconnect {attempt}; not reconnecting again");
                        return;
                }
                if (attempt == ReconnectAttempts)
                {
                    DebugLogger.Log($"[QuickResume] gave up reconnecting the controller for {entry.Name} after {attempt} tries");
                    return;
                }
            }
        }

        /// <summary>
        /// Reconnect the built-in controller once: restart only the gamepad (<see cref="GamepadRestart"/>), when that is
        /// set up and works, else switch the whole controller off and on where the device can
        /// (<see cref="IControllerPower.HasWholeSwitch"/>: the Ally's chip, which loses its mapping, written again).
        /// False when neither found the controller, or the device has neither.
        /// </summary>
        private static async Task<bool> ReconnectOnce(SuspendedGame entry)
        {
            // Held off for another controller (ExternalControllerSwitch): a reconnect would switch the built-in controls on behind it.
            if (ControllerPowerHold.Active)
            {
                DebugLogger.Log($"[QuickResume] the built-in controller is held off for another controller: not reconnecting it for {entry.Name}");
                return false;
            }
            var power = Handheld.Current.ControllerPower;
            if (power == null || (!power.RestartTasksInstalled && !power.HasWholeSwitch))
            {
                DebugLogger.Log($"[QuickResume] nothing can reconnect the controller for {entry.Name} on this device until Gamepad only is set up (Settings, Controller reconnect after sleep)");
                return false;
            }
            var sw = Stopwatch.StartNew();
            var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Gamepad.GamepadAdded += GamepadAdded;
            try
            {
                if (power.RestartTasksInstalled && await Task.Run(power.StartRestart))
                {
                    // Only the arrival is waited for: a removed gamepad can no longer be identified as the built-in one.
                    if (await Within(added.Task, 6000))
                    {
                        DebugLogger.Log($"[QuickResume] restarted the gamepad for {entry.Name} in {sw.ElapsedMilliseconds} ms");
                        return true;
                    }
                    DebugLogger.Log(power.HasWholeSwitch
                        ? "[QuickResume] the gamepad didn't come back within 6 s of starting its restart; switching the controller off and on"
                        : "[QuickResume] the gamepad didn't come back within 6 s of starting its restart");
                    added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                if (power.HasWholeSwitch && await Task.Run(power.ReconnectWhole))
                {
                    // The firmware acknowledges enabling the controller before Windows finishes adding the gamepad.
                    await Within(added.Task, 1000);
                    GameControllerMapping.Rewrite();
                    DebugLogger.Log($"[QuickResume] switched the controller off and on for {entry.Name} in {sw.ElapsedMilliseconds} ms");
                    return true;
                }
                return false;
            }
            finally { Gamepad.GamepadAdded -= GamepadAdded; }

            void GamepadAdded(object? sender, Gamepad gamepad) { if (IsBuiltIn(gamepad)) added.TrySetResult(); }
            static async Task<bool> Within(Task task, int ms) => await Task.WhenAny(task, Task.Delay(ms)) == task;
        }

        /// <summary>Repeat "devices changed" to every window of the game (also its hidden message windows).</summary>
        private static void NudgeDevices(SuspendedGame entry)
        {
            var pids = new HashSet<uint>(entry.Pids.Select(p => (uint)p));
            int n = 0;
            EnumWindows((h, _) => { if (Owned(h)) { PostMessage(h, 0x0219, (IntPtr)0x0007, IntPtr.Zero); n++; } return true; }, IntPtr.Zero);
            IntPtr child = IntPtr.Zero;
            while ((child = FindWindowEx((IntPtr)(-3) /*HWND_MESSAGE*/, child, null, null)) != IntPtr.Zero)
                if (Owned(child)) { PostMessage(child, 0x0219, (IntPtr)0x0007, IntPtr.Zero); n++; }
            DebugLogger.Log($"[QuickResume] {entry.Name} missed a device change while frozen; told {n} of its windows that devices changed");

            bool Owned(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return pids.Contains(pid); }
        }

        public static void OnDisplay(bool on)
        {
            _ui?.TryEnqueue(() =>
            {
                if (on && _displayOff) _wakeAt = Stopwatch.GetTimestamp();
                if (on == _displayOff) FrozenGameTrace.CheckAll(Snapshot(), on ? "screen on" : "screen off");
                _displayOff = !on;
            });
        }

        /// <summary>Freeze the processes of an entry that were unfrozen, and page them out again.</summary>
        private static void Refreeze(SuspendedGame entry)
        {
            for (int i = 0; i < entry.Pids.Count; i++)
            {
                if (!SameProcess(entry.Pids[i], entry.Starts.ElementAtOrDefault(i))) continue;
                var h = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION, false, (uint)entry.Pids[i]);
                if (h == IntPtr.Zero) continue;
                try { if (NtSuspendProcess(h) == 0) EmptyWorkingSet(h); }
                finally { CloseHandle(h); }
            }
        }

        public static IReadOnlyList<SuspendedGame> Games => SettingsStore.Data.Suspended;
        internal static bool HasSuspendedGames => Snapshot().Any(GameAlive);

        public static bool IsSuspended(string key)
        {
            lock (_gate) return SettingsStore.Data.Suspended.Any(s => s.Key == key);
        }

        private static List<SuspendedGame> Snapshot()
        {
            lock (_gate) return SettingsStore.Data.Suspended.ToList();
        }

        /// <summary>
        /// Processes Quick Resume holds frozen (still running ones), except those of <paramref name="exceptKey"/>. Games
        /// that run as the same program, like two games on one emulator, must not freeze, find or close each other's.
        /// </summary>
        internal static HashSet<int> HeldPids(string? exceptKey = null)
        {
            var held = new HashSet<int>();
            foreach (var s in Snapshot())
            {
                if (s.Key == exceptKey) continue;
                for (int i = 0; i < s.Pids.Count; i++)
                    if (SameProcess(s.Pids[i], s.Starts.ElementAtOrDefault(i))) held.Add(s.Pids[i]);
            }
            return held;
        }

        /// <summary>
        /// Drop entries whose game is gone (Scarlett restarted after a reboot, game killed…): every process gone, or the one
        /// with the game's window (OpenNowRules.SuspendedAlive). Its helpers still frozen then are let go, so none is left
        /// frozen for good. Cheap (a process query or two per entry): the watch runs it every few seconds while a game is
        /// suspended, and Home, Quick access and a resume run it as they read or act on Quick Resume.
        /// </summary>
        public static void Prune()
        {
            if (DevPreview.FrozenHome) return; // demo recording: the suspended games aren't running on this PC
            int removed;
            var gone = new List<SuspendedGame>();
            lock (_gate)
            {
                var list = SettingsStore.Data.Suspended;
                int before = list.Count;
                var seen = new HashSet<string>();
                list.RemoveAll(s => !seen.Add(s.Key)); // one entry per game (older builds could add a game twice)
                list.RemoveAll(s =>
                {
                    if (GameAlive(s)) return false;
                    gone.Add(s);
                    return true;
                });
                removed = before - list.Count;
            }
            foreach (var s in gone)
            {
                int helpers = s.Pids.Where((p, i) => SameProcess(p, s.Starts.ElementAtOrDefault(i))).Count();
                if (helpers > 0)
                {
                    Unfreeze(s); // a crash handler or launcher stub of the game, frozen with it: it ends once let go
                    DebugLogger.Log($"[QuickResume] {s.Name} ended while suspended (its window's process {s.WindowPid} is gone, not by Scarlett); let go of {helpers} helper processes and removed it from Quick Resume");
                }
                else DebugLogger.Log($"[QuickResume] {s.Name} ended while suspended (not by Scarlett); removed from Quick Resume");
            }
            foreach (var s in gone) OnUi(() => _missedDevices.Remove(s.Key));
            if (removed > 0) { SettingsStore.Save(); Changed?.Invoke(); }
            foreach (var s in gone) HostApi.HostEvents.GameExited(s.Key, s.Name);
        }

        /// <summary>Why this game can't be suspended, or null if it can.</summary>
        public static string? Blocker(Game g)
        {
            if (SettingsStore.Data.NoSuspend.Contains(g.Key)) return L10n.Get("YouTurnedQuickResumeOffForThisGame");
            var dir = g.InstallDir;
            if (dir != null && Directory.Exists(dir))
            {
                try
                {
                    foreach (var d in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
                    {
                        var n = Path.GetFileName(d);
                        if (n.Contains("EasyAntiCheat", StringComparison.OrdinalIgnoreCase) || n.Contains("BattlEye", StringComparison.OrdinalIgnoreCase))
                            return L10n.Get("ItUsesAntiCheatFrozenGameAsTampering");
                    }
                }
                catch { }
            }
            return null;
        }

        /// <summary>Freeze the game and page it out. Returns an error, or null on success. UI thread.</summary>
        public static string? Suspend(Game g, bool paused)
        {
            if (IsSuspended(g.Key)) return null;
            Prune();
            var (entry, error) = Freeze(g, paused, forSleep: false, inFront: true, HeldPids(exceptKey: g.Key));
            if (entry != null) Add(entry);
            return error;
        }

        /// <summary>
        /// Freeze a game because the device is going to sleep (Enhanced sleep). Like <see cref="Suspend(Game, bool)"/>, but
        /// its memory stays in RAM: paging 8–10 GB out on every sleep wastes battery and makes waking slow. The entry is
        /// marked <see cref="SuspendedGame.FrozenForSleep"/> and shows in Quick Resume like any other. Only the game in
        /// front gets a clip, since the recorder only has frames of the game in front.
        /// The freezing runs on a pool thread; the entry joins Quick Resume on the UI thread.
        /// </summary>
        public static async Task<string?> FreezeForSleepAsync(Game g, bool inFront)
        {
            if (IsSuspended(g.Key)) return null;
            Prune();
            var held = HeldPids(exceptKey: g.Key);
            var (entry, error) = await Task.Run(() => Freeze(g, paused: false, forSleep: true, inFront, held));
            if (entry != null) await OnUi(() => Add(entry));
            return error;
        }

        /// <summary>
        /// Freeze the game's processes (all but <paramref name="held"/>, which another suspended game holds) and keep its
        /// still and clip. Touches no shared state, so it may run on any thread. Returns the entry, or an error.
        /// </summary>
        /// <remarks>
        /// A freeze that misses the process with the game's window is undone: the game would keep running unseen, behind a
        /// Quick Resume entry. Other processes Windows won't let Scarlett freeze (helpers) are left running and logged.
        /// </remarks>
        private static (SuspendedGame? Entry, string? Error) Freeze(Game g, bool paused, bool forSleep, bool inFront, HashSet<int> held)
        {
            if (Blocker(g) is string why) return (null, why);
            var pids = PowerService.GameProcessIds(g);
            pids.RemoveAll(held.Contains);
            if (pids.Count == 0) return (null, L10n.Get("TheGameIsNotRunning"));

            // Fullscreen games often keep their window "always on top". A frozen game can't let go of that, so
            // it would stay over Scarlett: ask it to drop it first (asynchronously, never blocking Scarlett).
            var top = GameSession.MainWindow(new HashSet<int>(pids));
            uint windowPid = 0;
            if (top != IntPtr.Zero)
            {
                GetWindowThreadProcessId(top, out windowPid);
                if ((GetWindowLong(top, -20 /*GWL_EXSTYLE*/) & 0x8 /*WS_EX_TOPMOST*/) != 0)
                {
                    SetWindowPos(top, (IntPtr)(-2) /*HWND_NOTOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x4000 /*NOSIZE|NOMOVE|NOACTIVATE|ASYNCWINDOWPOS*/);
                    System.Threading.Thread.Sleep(150);
                }
            }

            var sw = Stopwatch.StartNew();
            var entry = new SuspendedGame { Key = g.Key, Name = g.Name, At = DateTime.Now, Paused = paused, FrozenForSleep = forSleep };
            var missed = new List<int>();
            long before = 0, after = 0;
            foreach (var pid in pids)
            {
                var h = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_INFORMATION | PROCESS_SET_QUOTA, false, (uint)pid);
                if (h == IntPtr.Zero)
                {
                    if (StartTicks(pid) != 0) missed.Add(pid); // still running, but Windows didn't let Scarlett open it
                    continue;
                }
                try
                {
                    long workingSet = WorkingSet(h), commit = Commit(h);
                    if (NtSuspendProcess(h) != 0) { missed.Add(pid); continue; }
                    before += workingSet;
                    entry.CommitBytes += commit; // only what is frozen counts as held by Quick Resume
                    if (!forSleep) EmptyWorkingSet(h); // hand the pages to Windows' modified/standby lists → written to the page file
                    after += WorkingSet(h);
                    entry.Pids.Add(pid);
                    entry.Starts.Add(StartTicks(pid));
                    // The process with the game's window decides whether the game is still there (GameAlive), when its
                    // start time could be read to tell it from a later process given the same ID.
                    if (pid == windowPid && entry.Starts[^1] != 0) (entry.WindowPid, entry.WindowStart) = (pid, entry.Starts[^1]);
                }
                finally { CloseHandle(h); }
            }
            bool windowFrozen = windowPid == 0 || entry.Pids.Contains((int)windowPid);
            if (entry.Pids.Count == 0 || !windowFrozen)
            {
                if (entry.Pids.Count > 0)
                {
                    Unfreeze(entry);
                    DebugLogger.Log($"[QuickResume] couldn't freeze {g.Name}'s process {windowPid} (it has the game's window); unfroze the other {entry.Pids.Count}");
                }
                return (null, L10n.Get("WindowsDidnTAllowScarlettToFreeze"));
            }
            if (missed.Count > 0)
                DebugLogger.Log($"[QuickResume] {g.Name}: Windows didn't let Scarlett freeze {missed.Count} of its processes ({string.Join(", ", missed)}); they keep running");
            entry.FreedBytes = Math.Max(0, before - after);
            entry.Thumb = KeepFrame(g.Key, ClipRecorder.LatestFrame(pids));
            entry.Clip = inFront ? ClipRecorder.SaveClip(g.Key) : null;
            entry.HeroFrame = entry.Thumb != null ? BlurFrame(entry.Thumb) : null;
            DebugLogger.Log($"[QuickResume] {(forSleep ? "froze for sleep" : "suspended")} {g.Name}: {entry.Pids.Count} processes, working set {before / 1048576} MB → {after / 1048576} MB, commit {entry.CommitBytes / 1048576} MB, in {sw.ElapsedMilliseconds} ms");
            return (entry, null); // nothing to make room for yet: that happens when the next game launches
        }

        /// <summary>Put a frozen game in Quick Resume. UI thread.</summary>
        private static void Add(SuspendedGame entry)
        {
            bool added;
            lock (_gate)
            {
                added = !SettingsStore.Data.Suspended.Any(s => s.Key == entry.Key);
                if (added) SettingsStore.Data.Suspended.Add(entry);
            }
            if (!added)
            {
                // Already there (suspended twice at once): this freeze came on top of the first, so undo it.
                Unfreeze(entry);
                DebugLogger.Log($"[QuickResume] {entry.Name} was already suspended; undid the second freeze");
                return;
            }
            SettingsStore.Save();
            FrozenGameTrace.Started(entry);
            Changed?.Invoke();
            HostApi.HostEvents.GameSuspended(entry.Key, entry.Name);
        }

        /// <summary>Take an entry out of Quick Resume. Returns false if it was no longer there.</summary>
        private static bool Remove(SuspendedGame entry)
        {
            lock (_gate) if (!SettingsStore.Data.Suspended.Remove(entry)) return false;
            SettingsStore.Save();
            Changed?.Invoke();
            return true;
        }

        /// <summary>Run on the UI thread (inline when already there, or before Init).</summary>
        private static Task OnUi(Action action)
        {
            var ui = _ui;
            if (ui == null || ui.HasThreadAccess) { action(); return Task.CompletedTask; }
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!ui.TryEnqueue(() =>
            {
                try { action(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
            }))
            {
                action();
                return Task.CompletedTask;
            }
            return done.Task;
        }

        /// <summary>
        /// Memory Windows can still promise (bytes): RAM + the page file at the size it can grow to, minus what
        /// everything holds. A Windows-managed page file grows on its own up to 3× RAM (and 1/8 of the drive),
        /// as long as there's free space on the drive, so its current size isn't the limit.
        /// </summary>
        public static long FreeCommit()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref m)) return long.MaxValue;
            long used = (long)(m.ullTotalPageFile - m.ullAvailPageFile);
            long limit = (long)m.ullTotalPageFile;
            if (AutoPageFile.Value)
            {
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                    long ram = (long)m.ullTotalPhys;
                    long pfNow = Math.Max(0, (long)m.ullTotalPageFile - ram);
                    long pfMax = Math.Min(3 * ram, drive.TotalSize / 8);
                    pfMax = Math.Min(pfMax, pfNow + Math.Max(0, drive.AvailableFreeSpace - (2L << 30))); // keep 2 GB of disk free
                    limit = ram + Math.Max(pfNow, pfMax);
                }
                catch { }
            }
            return limit - used;
        }

        private static readonly Lazy<bool> AutoPageFile = new(() =>
        {
            try
            {
                using var q = new System.Management.ManagementObjectSearcher("SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem");
                foreach (System.Management.ManagementObject o in q.Get()) return o["AutomaticManagedPagefile"] is bool b && b;
            }
            catch { }
            return false;
        });

        /// <summary>
        /// Keep enough memory free for the game you play next: close the oldest suspended games (they're unfrozen and
        /// asked to quit, so they save) until the reserve is met. Waits for each to end, so the next game doesn't start
        /// while the old one is still reading its memory back and saving. Called before launching a game. UI thread.
        /// </summary>
        public static async Task MakeRoomAsync()
        {
            Prune();
            var oldestFirst = Snapshot().OrderBy(s => s.At).ToList();
            if (oldestFirst.Count == 0) return;
            long free = await Task.Run(FreeCommit);
            DebugLogger.Log($"[QuickResume] before launch: {free / 1048576} MB can still be promised ({oldestFirst.Count} suspended)");
            foreach (var oldest in oldestFirst)
            {
                if (free >= ReserveBytes) break;
                DebugLogger.Log($"[QuickResume] only {free / 1048576} MB of memory left; closing {oldest.Name} ({oldest.CommitBytes / 1048576} MB)");
                if (await CloseSuspendedAsync(oldest)) free = await Task.Run(FreeCommit);
            }
        }

        /// <summary>
        /// Unfreeze a suspended game, ask it to quit (it saves through its own exit) and wait for it to end. Returns false
        /// when it didn't end in time (still saving, or asking "Are you sure?"): it is then frozen again and goes back to
        /// Quick Resume, so it never keeps running unseen behind the next game.
        /// </summary>
        private static async Task<bool> CloseSuspendedAsync(SuspendedGame entry)
        {
            if (!Remove(entry)) return true;
            var sw = Stopwatch.StartNew();
            FrozenGameTrace.Stopped(entry, "unfrozen to close");
            Unfreeze(entry);
            if (_missedDevices.Remove(entry.Key)) NudgeDevices(entry);
            int asked = await Task.Run(() => AskToQuit(entry, CloseTimeout));
            while (sw.Elapsed < CloseTimeout && AnyAlive(entry)) await Task.Delay(250);
            if (!AnyAlive(entry))
            {
                DebugLogger.Log($"[QuickResume] closed {entry.Name} to make room ({asked} windows asked) in {sw.ElapsedMilliseconds} ms");
                HostApi.HostEvents.GameExited(entry.Key, entry.Name);
                return true;
            }
            await Task.Run(() => Refreeze(entry));
            DebugLogger.Log($"[QuickResume] {entry.Name} didn't end within {CloseTimeout.TotalSeconds:0} s of being asked to close ({asked} windows asked); froze it again and kept it in Quick Resume");
            Add(entry);
            return false;
        }

        /// <summary>
        /// Post WM_CLOSE to the game once it answers again. A game frozen for a while has its real window hidden by Windows
        /// behind a "Not responding" stand-in until it does, so a close sent right after unfreezing would reach no visible
        /// window. Returns how many windows were asked. Blocks: run it on a pool thread.
        /// </summary>
        private static int AskToQuit(SuspendedGame entry, TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            var pids = new HashSet<int>(entry.Pids.Where((p, i) => SameProcess(p, entry.Starts.ElementAtOrDefault(i))));
            if (pids.Count == 0) return 0;
            var any = GameSession.MainWindow(pids, includeHidden: true);
            // No SMTO_ABORTIFHUNG: right after unfreezing, the window still counts as hung until it reads its messages.
            if (any != IntPtr.Zero)
                SendMessageTimeout(any, 0 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero, 0x0000 /*SMTO_NORMAL*/, (uint)timeout.TotalMilliseconds, out _);
            // Answering again, Windows shows the real window shortly after.
            var showBy = sw.Elapsed + TimeSpan.FromSeconds(5);
            while (sw.Elapsed < showBy && sw.Elapsed < timeout && GameSession.MainWindow(pids) == IntPtr.Zero)
                System.Threading.Thread.Sleep(200);
            int asked = GameSession.RequestClose(pids);
            if (asked == 0 && any != IntPtr.Zero && PostMessage(any, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero)) asked = 1; // last resort
            return asked;
        }

        /// <summary>Unfreeze and bring it back to the front. Returns how long the window took to respond (ms), or null.</summary>
        /// <param name="minShow">Keep the game behind Scarlett at least this long (for the Quick Resume screen).</param>
        /// <param name="controllerOff">The controller was switched off before the game was frozen for sleep
        /// (SleepCoordinator): switch it on once the game runs, instead of any reconnect.</param>
        public static async Task<long?> ResumeAsync(string key, TimeSpan minShow = default, bool controllerOff = false)
        {
            var entry = Snapshot().FirstOrDefault(s => s.Key == key);
            if (entry == null) return null;
            // Ended since it was listed (killed from outside, or only a helper of it left): nothing to wake or wait for.
            if (!GameAlive(entry))
            {
                DebugLogger.Log($"[QuickResume] {entry.Name} is gone: not resuming it");
                Prune();
                return null;
            }
            var sw = Stopwatch.StartNew();
            FrozenGameTrace.Stopped(entry, "resumed");
            bool missedDevices = _missedDevices.Remove(entry.Key, out bool reconnect);
            // Marked before unfreezing: whatever Steam logs from here on, the game is running for.
            var steamLog = reconnect ? SteamInputLog.Open() : null;
            long thawAt = Stopwatch.GetTimestamp();
            Unfreeze(entry);
            Remove(entry);
            HostApi.HostEvents.GameResumed(entry.Key, entry.Name);

            var game = LibraryService.Games.FirstOrDefault(x => x.Key == key);
            // Only Steam Input needs the reconnect. Other games (Xbox, Epic…) find the controller through Windows on their
            // own; their windows are only told again that devices changed.
            string? steamApp = game == null ? null : game.Source == GameSource.Steam ? game.SourceId : LaunchIdentity.SteamAppId(game);
            if (reconnect && steamApp == null) DebugLogger.Log($"[QuickResume] {entry.Name} isn't a Steam game: no controller reconnect for it");
            long? responsive = null;
            IntPtr hwnd = IntPtr.Zero;
            if (game != null)
            {
                // A game frozen for more than a few seconds has its window hidden by Windows behind a
                // "Not responding" placeholder. Wait for the game to answer again (its memory comes back
                // from the SSD first), then for Windows to show the real window, and bring that to the front.
                // No SMTO_ABORTIFHUNG: right after unfreezing the window still counts as hung until it reads its
                // messages, so that flag gave up at once and the game was never seen answering.
                await Task.Run(async () =>
                {
                    var deadline = DateTime.UtcNow.AddSeconds(30);
                    var any = GameSession.MainWindow(game, includeHidden: true);
                    if (any != IntPtr.Zero &&
                        SendMessageTimeout(any, 0 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero, 0x0000 /*SMTO_NORMAL*/, (uint)RespondTimeout.TotalMilliseconds, out _) != IntPtr.Zero)
                        responsive = sw.ElapsedMilliseconds;
                    while (DateTime.UtcNow < deadline)
                    {
                        hwnd = GameSession.MainWindow(game);
                        if (hwnd != IntPtr.Zero) break;
                        // It ended as it woke (or only a helper of it was left): no window is coming.
                        if (!GameAlive(entry))
                        {
                            DebugLogger.Log($"[QuickResume] {entry.Name} ended while being resumed: not waiting for its window");
                            break;
                        }
                        await Task.Delay(200);
                    }
                    if (hwnd == IntPtr.Zero) hwnd = any; // last resort: show it ourselves
                });
            }

            // Steam Input needs the game running with focus. Keep Scarlett's transition above it while the
            // controller comes back, and let that work overlap the transition's minimum display time.
            var cover = reconnect && steamApp != null && hwnd != IntPtr.Zero && minShow > TimeSpan.Zero && GameSession.IsForeground(App.MainHwnd)
                ? App.MainHwnd : IntPtr.Zero;
            if (hwnd != IntPtr.Zero && cover == IntPtr.Zero) await WaitForTransition();
            bool raisedCover = cover != IntPtr.Zero && (GetWindowLong(cover, -20 /*GWL_EXSTYLE*/) & 0x8 /*WS_EX_TOPMOST*/) == 0;
            if (raisedCover) LaunchMonitor.SetTopmost(cover, true);
            bool released = false;
            try
            {
                long focusAttempt = Stopwatch.GetTimestamp();
                if (hwnd != IntPtr.Zero)
                {
                    LaunchMonitor.BringToFront(hwnd);
                    await Task.Delay(400);
                    if (!GameSession.IsForeground(hwnd)) LaunchMonitor.BringToFront(hwnd);
                }
                if (controllerOff && (hwnd != IntPtr.Zero || AnyAlive(entry)))
                {
                    // The game took the controller going away while it ran, before sleep; now it gets it back, running.
                    await Settle("switching the controller on");
                    var on = Stopwatch.StartNew();
                    await Task.Run(() => Handheld.Current.ControllerPower?.TurnOn(DispatcherPost.To(_ui)));
                    DebugLogger.Log($"[QuickResume] switched the controller on for {entry.Name} in {on.ElapsedMilliseconds} ms (off since before sleep)");
                }
                else if (reconnect && steamApp is { } app && (hwnd != IntPtr.Zero || AnyAlive(entry)))
                {
                    // Let the game handle the device changes it missed while frozen before the controller is reconnected.
                    // Unity games (Silksong, Haste) crashed inside Windows.Gaming.Input when the reset came about half a
                    // second after unfreezing, on top of the reconnect queued from the sleep.
                    if (!SawArrival()) await Settle("reconnecting the controller");
                    // The controller may have come back on its own meanwhile, with the game running: then no reset. After a
                    // short standby it does, about a second after wake, and the reset only made it connect two more times.
                    bool inFront = SawArrival();
                    // Steam's log is only read when needed: it moves the mark ReconnectController follows Steam from.
                    bool steamOpened = !inFront && steamLog?.OpenedSinceMark(IsBuiltInIds) == true;
                    TimeSpan? arrivalBeforeThaw = _lastBuiltInReturn != 0 ? Stopwatch.GetElapsedTime(_lastBuiltInReturn, thawAt) : null;
                    switch (ControllerReturnRules.Decide(inFront, steamOpened, arrivalBeforeThaw))
                    {
                        case ControllerReturnRules.Return.InFront:
                            DebugLogger.Log($"[QuickResume] {entry.Name} had focus when the controller came back");
                            break;
                        case ControllerReturnRules.Return.SteamFound:
                            DebugLogger.Log($"[QuickResume] Steam found the controller again after {entry.Name} was unfrozen: no reconnect");
                            break;
                        case ControllerReturnRules.Return.SteamLate:
                            DebugLogger.Log($"[QuickResume] Steam's log shows the controller found after {entry.Name} was unfrozen, but it came back {arrivalBeforeThaw.GetValueOrDefault().TotalMilliseconds:0} ms before that: reconnecting");
                            await ReconnectController(entry, app, hwnd, steamLog, Release);
                            break;
                        default:
                            await ReconnectController(entry, app, hwnd, steamLog, Release);
                            break;
                    }
                }
                else if (missedDevices) NudgeDevices(entry);

                bool SawArrival() => hwnd != IntPtr.Zero && _lastBuiltInArrival.Window == hwnd && _lastBuiltInArrival.At >= focusAttempt;
                await Release();
            }
            finally { if (raisedCover) LaunchMonitor.SetTopmost(cover, false); }
            DebugLogger.Log($"[QuickResume] resumed {entry.Name}: responding after {responsive?.ToString() ?? "?"} ms, window 0x{hwnd.ToInt64():X} in front={GameSession.IsForeground(hwnd)} after {sw.ElapsedMilliseconds} ms (suspended {(DateTime.Now - entry.At).TotalMinutes:0} min)");
            return hwnd != IntPtr.Zero ? responsive ?? sw.ElapsedMilliseconds : null;

            // Let the game run ReconnectSettle from answering again.
            async Task Settle(string before)
            {
                var settle = ReconnectSettle - (sw.Elapsed - TimeSpan.FromMilliseconds(responsive ?? 0));
                if (settle <= TimeSpan.Zero) return;
                DebugLogger.Log($"[QuickResume] {entry.Name}: letting it settle {settle.TotalMilliseconds:0} ms before {before}");
                await Task.Delay(settle);
            }

            Task WaitForTransition()
            {
                var wait = minShow - sw.Elapsed;
                return wait > TimeSpan.Zero ? Task.Delay(wait) : Task.CompletedTask;
            }

            // Hand the game to the player: stop covering it and unpause it. Runs after the first controller reconnect, so
            // further tries happen in plain sight, and a late Esc can't pause a game the player has already unpaused.
            async Task Release()
            {
                if (released) return;
                released = true;
                if (cover != IntPtr.Zero) await WaitForTransition();
                if (raisedCover) { LaunchMonitor.SetTopmost(cover, false); raisedCover = false; }
                if (hwnd != IntPtr.Zero && entry.Paused)
                {
                    await Task.Delay(300);
                    if (GameSession.IsForeground(hwnd)) await Task.Run(() => GameSession.TapKey(GameSession.VkEscape));
                }
            }
        }

        /// <summary>
        /// X: end a suspended game right away (no save). Its processes are killed while still frozen. Returns false when
        /// Windows didn't let Scarlett end it: the game then stays frozen in Quick Resume rather than lingering unseen.
        /// </summary>
        public static async Task<bool> ForceCloseSuspendedAsync(SuspendedGame entry)
        {
            FrozenGameTrace.Stopped(entry, "force closed");
            await Task.Run(() =>
            {
                for (int i = 0; i < entry.Pids.Count; i++)
                {
                    if (!SameProcess(entry.Pids[i], entry.Starts.ElementAtOrDefault(i))) continue;
                    try
                    {
                        using var p = System.Diagnostics.Process.GetProcessById(entry.Pids[i]);
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                    }
                    catch (Exception ex) { DebugLogger.Log($"[QuickResume] couldn't end {entry.Name}'s process {entry.Pids[i]}: {ex.Message}"); }
                }
            });
            if (AnyAlive(entry))
            {
                DebugLogger.Log($"[QuickResume] couldn't force close {entry.Name}: some of its processes are still running; it stays frozen in Quick Resume");
                FrozenGameTrace.Started(entry); // still frozen: keep watching it
                return false;
            }
            _missedDevices.Remove(entry.Key);
            Remove(entry);
            DebugLogger.Log($"[QuickResume] force closed {entry.Name}");
            HostApi.HostEvents.GameExited(entry.Key, entry.Name);
            return true;
        }

        private static void Unfreeze(SuspendedGame entry)
        {
            for (int i = 0; i < entry.Pids.Count; i++)
            {
                if (!SameProcess(entry.Pids[i], entry.Starts.ElementAtOrDefault(i))) continue;
                var h = OpenProcess(PROCESS_SUSPEND_RESUME, false, (uint)entry.Pids[i]);
                if (h == IntPtr.Zero) continue;
                try { NtResumeProcess(h); }
                finally { CloseHandle(h); }
            }
        }

        private static bool AnyAlive(SuspendedGame s) => s.Pids.Where((p, i) => SameProcess(p, s.Starts.ElementAtOrDefault(i))).Any();

        /// <summary>The game is still there: the process with its window, when known, or else any of its processes (OpenNowRules.SuspendedAlive).</summary>
        private static bool GameAlive(SuspendedGame s) =>
            OpenNowRules.SuspendedAlive(s.WindowPid != 0, s.WindowPid != 0 && SameProcess(s.WindowPid, s.WindowStart), AnyAlive(s));

        private static bool SameProcess(int pid, long startTicks)
        {
            long now = StartTicks(pid);
            if (now == 0) return false;                 // gone (or not readable at all)
            if (startTicks == 0) return true;           // recorded by an older build that couldn't read it
            return Math.Abs(now - startTicks) < TimeSpan.TicksPerSecond; // same process, not a reused id
        }

        /// <summary>
        /// When the process started (UTC ticks), read with the limited query right so it also works for Store
        /// games (Process.StartTime needs more access and failed for Forza, which made Scarlett think the
        /// still-frozen game was gone and suspend it a second time).
        /// </summary>
        /// <remarks>
        /// A process that has ended stays readable while anything still holds a handle to it (Scarlett, Gaming Services,
        /// Game Bar…), start time included, so an ended game read as still suspended. It counts as gone once it has an
        /// exit code. Called from any thread.
        /// </remarks>
        private static long StartTicks(int pid)
        {
            var h = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, (uint)pid);
            if (h == IntPtr.Zero) return 0;
            try
            {
                if (GetExitCodeProcess(h, out uint code) && code != 259 /*STILL_ACTIVE*/)
                {
                    bool first;
                    lock (_loggedExits) first = _loggedExits.Add(pid); // also used while freezing for sleep, off the UI thread
                    if (first) DebugLogger.Log($"[QuickResume] process {pid} has ended (exit code 0x{code:X8}) {FrozenGameTrace.Ended(pid, h)}");
                    return 0;
                }
                return GetProcessTimes(h, out var created, out _, out _, out _) ? DateTime.FromFileTimeUtc(created).Ticks : 0;
            }
            finally { CloseHandle(h); }
        }

        private static readonly HashSet<int> _loggedExits = new();

        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);

        private static string? KeepFrame(string key, byte[]? image)
        {
            if (image == null) return null;
            try
            {
                var dir = Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "quickresume");
                Directory.CreateDirectory(dir);
                var name = string.Concat(key.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + ".jpg";
                var dst = Path.Combine(dir, name);
                File.WriteAllBytes(dst, image);
                return dst;
            }
            catch { return null; }
        }

        /// <summary>A soft blur of the still for the hero background (shrink, then scale back up smoothly).</summary>
        private static string? BlurFrame(string sharp)
        {
            try
            {
                var dst = Path.ChangeExtension(sharp, null) + "-hero.jpg";
                using var src = new System.Drawing.Bitmap(sharp);
                using var small = new System.Drawing.Bitmap(160, 90);
                using (var g = System.Drawing.Graphics.FromImage(small)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, 160, 90); }
                using var big = new System.Drawing.Bitmap(1280, 720);
                using (var g = System.Drawing.Graphics.FromImage(big))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(small, new System.Drawing.Rectangle(-6, -6, 1292, 732));
                }
                big.Save(dst, System.Drawing.Imaging.ImageFormat.Jpeg);
                return dst;
            }
            catch { return null; }
        }

        private static long Commit(IntPtr h)
        {
            var c = new PROCESS_MEMORY_COUNTERS { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>() };
            return GetProcessMemoryInfo(h, ref c, c.cb) ? (long)c.PagefileUsage : 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        private static long WorkingSet(IntPtr h)
        {
            var c = new PROCESS_MEMORY_COUNTERS { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>() };
            return GetProcessMemoryInfo(h, ref c, c.cb) ? (long)c.WorkingSetSize : 0;
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private const uint PROCESS_SUSPEND_RESUME = 0x0800, PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_SET_QUOTA = 0x0100;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS
        {
            public uint cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")] private static extern bool EmptyWorkingSet(IntPtr h);
        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")] private static extern bool GetProcessMemoryInfo(IntPtr h, ref PROCESS_MEMORY_COUNTERS c, uint cb);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    }
}
