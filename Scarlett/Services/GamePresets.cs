using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Game preset: a game's own settings (power limits for both power sources and the mode, frame rate limit, the
    /// screen's resolution and refresh rate, RSR and its sharpness, FSR 4, AFMF, CPU boost and the fan mode), put in force
    /// whenever that game is the one running (PowerService.ForegroundGame, as the power limit has always followed it), the
    /// normal settings put back when it leaves. Turned on the first time, a preset starts as a copy of the settings in use,
    /// so nothing changes; after that, turning it on brings the saved one back, and turning it off keeps it. While it is in
    /// force, a change made on Command Center (the quick access board, the in-game menu's matching rows, the Game Bar
    /// widget) is saved into it (<see cref="Keep"/>).
    ///
    /// The power and frame rate limits already follow the running game (PowerService.Tick, FrameLimit): this keeps the
    /// game's own values for them. The other settings are each one for the whole device, so this writes them at the
    /// change of game, through the same calls the menus use, and keeps the normal ones in the settings until they are put
    /// back (also after Scarlett closed in between). What this device can't read or set is skipped and logged; a game
    /// switch is never held up by it. The rules are GamePresetRules'.
    ///
    /// Which preset should be in force is decided on the UI thread; reading what the device has and writing the switch
    /// happen on one worker of their own (<see cref="Work"/>), one switch after another, the newest asked for winning
    /// (PresetWriteQueue). The writes go through the display driver, the graphics driver and Windows' power plans, and
    /// any of them can take seconds: on the UI thread they held up the game being brought forward at a resume, and the
    /// buttons with it. Everything else here is on the UI thread.
    /// </summary>
    internal static class GamePresets
    {
        /// <summary>A preset was turned on or off, changed, or put in force or back. On the UI thread.</summary>
        public static event Action? Changed;

        /// <summary>
        /// Presets are put in force on this device (GamePresetRules.InForceHere): where Scarlett has performance control,
        /// while it has it; on a PC without, always, with only the display mode and the frame rate limit in them.
        /// </summary>
        public static bool InForceHere => GamePresetRules.InForceHere(PowerService.Supported, PowerService.ScarlettControl);

        private static DispatcherQueue? _ui;
        // What PowerService.Start passed on a safe start, for the start once the hold is lifted (StartHeld).
        private static DispatcherQueue? _heldUi;
        // Until Scarlett has had time to find the games that run, a preset left in force when it last closed stays: the
        // game may still be running, and putting the normal display mode back only to change it again would flicker.
        private static bool _ready;
        private static bool _updateQueued;
        private static DispatcherQueueTimer? _settle; // held here so it isn't collected before it fires

        /// <summary>Earlier versions' power profiles become presets, then presets follow the running game. From PowerService.Start.</summary>
        public static void Start(DispatcherQueue ui)
        {
            if (_ui != null) return;
            // A safe start (SafeStart): presets aren't followed until the hold is lifted; the device keeps the settings it has.
            if (SafeStart.Active) { _heldUi = ui; return; }
            _heldUi = null;
            _ui = ui;
            Migrate();
            PowerService.Changed += Soon;
            PowerService.ControlChanged += _ => Soon();
            _settle = ui.CreateTimer();
            _settle.Interval = TimeSpan.FromSeconds(20);
            _settle.IsRepeating = false;
            _settle.Tick += (_, _) => { _ready = true; Update(); };
            _settle.Start();
        }

        /// <summary>
        /// A safe start was lifted (SafeStart; UI thread): the start it held runs now, as PowerService.Start would have run
        /// it. Nothing when it wasn't held (PowerService hadn't started yet, or it already runs). As at start, a preset left
        /// in force stays until the settle has passed; no game is in front by then (SafeStart lifts only then).
        /// </summary>
        public static void StartHeld()
        {
            if (_heldUi is { } ui) Start(ui);
        }

        // ── What a game has ─────────────────────────────────────────────

        private static GamePreset? PresetOf(Game g) => SettingsStore.Data.GamePresets.TryGetValue(g.Key, out var p) ? p : null;

        /// <summary>Game preset is on for this game.</summary>
        public static bool IsOn(Game g) => PresetOf(g)?.On == true;

        /// <summary>The game's own power limit for a power source (W, 0 = Windows decides), or -1: the normal one applies.</summary>
        public static int Watts(Game g, PowerSource s) => GamePresetRules.Watts(PresetOf(g), s == PowerSource.Plugged);

        /// <summary>The game's own frame rate limit (FPS, 0 = off), or null: the normal one applies.</summary>
        public static int? FrameLimit(Game g) => GamePresetRules.FrameLimit(PresetOf(g));

        /// <summary>
        /// The game's power limit for a power source (-1: the normal one). A limit chosen for a game whose preset is off
        /// turns the preset on first (as choosing a game's own limit turned Game profile on). Saved; the caller applies it.
        /// </summary>
        public static void SetWatts(Game g, PowerSource s, int watts)
        {
            if (!IsOn(g))
            {
                if (watts < 0) return;
                TurnOn(g);
            }
            var preset = PresetOf(g)!;
            if (s == PowerSource.Plugged) preset.WattsPlugged = Math.Max(-1, watts);
            else preset.WattsBattery = Math.Max(-1, watts);
            SettingsStore.Save();
            Soon(); // a preset just turned on goes in force if its game is running
            Changed?.Invoke();
        }

        /// <summary>The running game's frame rate limit, chosen while its preset is on (FrameLimit.Set). The caller saves.</summary>
        public static void SetFrameLimit(Game g, int fps)
        {
            if (PresetOf(g) is { On: true } preset) preset.FrameLimit = fps;
        }

        // ── On and off ──────────────────────────────────────────────────

        /// <summary>
        /// Game preset on or off for a game (the Command Center switch, the in-game menu's row, the widget's tile). On, the
        /// saved preset is put in force, or a new one copied from the settings in use; off, the normal settings come back
        /// and the preset is kept. Returns an error to show, or null.
        /// </summary>
        public static string? SetOn(Game g, bool on)
        {
            if (!InForceHere || SafeStart.Active) return null;
            if (on == IsOn(g)) return null;
            _ready = true; // the player is acting on what runs now
            if (on) TurnOn(g);
            else PresetOf(g)!.On = false;
            DebugLogger.Log($"[GamePreset] {g.Name}: {(on ? "on" : "off")}");
            SettingsStore.Save();
            PowerService.Reapply();
            Power.FrameLimit.Apply();
            Update();
            Changed?.Invoke();
            return null;
        }

        /// <summary>
        /// The game's preset on: the saved one, or a new one copied from the normal settings with the normal manual power
        /// modes (as Game profile started from the defaults). Not saved or applied here.
        /// </summary>
        private static void TurnOn(Game g)
        {
            var d = SettingsStore.Data;
            var (preset, created) = GamePresetRules.TurnOn(PresetOf(g), () => GamePresetRules.StartFrom(NormalNow(),
                PowerService.DefaultWatts(PowerSource.Battery), PowerService.DefaultWatts(PowerSource.Plugged), d.DefaultFrameLimit,
                d.DefaultPowerWayBattery, d.DefaultPowerWayPlugged, d.DefaultDynamicFpsBattery, d.DefaultDynamicFpsPlugged));
            d.GamePresets[g.Key] = preset;
            if (!created) return;
            foreach (var source in new[] { PowerSource.Battery, PowerSource.Plugged })
            {
                PowerService.SetManual(g, source, PowerService.IsManual(null, source));
                if (PowerService.LastManual(null, source) is int last and > 0) PowerService.RememberManual(g, source, last);
                PowerService.CopyLevel(g, source); // on a device with power levels of its own, the level follows its watts there too
            }
            DebugLogger.Log($"[GamePreset] {g.Name}: new preset from the settings in use ({GamePresetRules.Describe(preset.Values)})");
        }

        // ── Changes made while a preset is in force ─────────────────────

        /// <summary>
        /// A setting was just changed (<paramref name="parts"/>) on Command Center, the in-game menu or the widget. While a
        /// preset is in force the change is kept: in the preset (<paramref name="forGame"/>), or over Home, where the menu
        /// changes the normal settings, in the normal settings it will put back. With no preset in force the device's own
        /// settings are the normal ones, and nothing needs keeping.
        /// </summary>
        public static void Keep(PresetPart parts, bool forGame = true)
        {
            var d = SettingsStore.Data;
            if (parts == PresetPart.None || d.GamePresetApplied is not string key || SafeStart.Active) return;
            // Read here, on the UI thread: this follows a change the player just made in a menu, never a resume.
            var live = ReadLive();
            if (forGame)
            {
                if (!d.GamePresets.TryGetValue(key, out var preset) || !preset.On) return;
                preset.Values = GamePresetRules.With(preset.Values, parts, live);
                DebugLogger.Log($"[GamePreset] {key}: kept {parts} ({GamePresetRules.Describe(preset.Values)})");
            }
            else
            {
                // The worker keeps the normal settings too, as a switch starts and ends.
                lock (StateGate) d.GamePresetNormal = GamePresetRules.With(d.GamePresetNormal ?? live, parts, live);
                DebugLogger.Log($"[GamePreset] normal settings: kept {parts}");
            }
            SettingsStore.Save();
            Changed?.Invoke();
        }

        // ── Putting presets in force ────────────────────────────────────

        // A part, the read or a whole switch taking longer than this is logged with its time.
        private const long SlowMs = 250;
        // How long Scarlett's closing waits for a switch under way, and the worker for the UI thread to write the fan mode.
        private static readonly TimeSpan ShutDownWait = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan UiWait = TimeSpan.FromSeconds(2);

        /// <summary>A switch as it was asked for: the preset's values then (null for the normal settings), and the game's name for the log.</summary>
        private sealed record Job(PresetValues? Values, string? Name);

        // Gate: the queue, the worker and _stopping. StateGate: GamePresetApplied, GamePresetNormal and
        // GamePresetUnfinished as the worker and Keep change them.
        private static readonly object Gate = new();
        private static readonly object StateGate = new();
        private static PresetWriteQueue<Job>? _queue; // made at the first switch asked for, from what the settings say
        private static Task _worker = Task.CompletedTask;
        private static volatile bool _stopping;
        private static volatile bool _paceResetOwed;

        /// <summary>
        /// A switch into a game's preset changed the refresh rate, and Scarlett's window hasn't had its frame pace reset
        /// since (RefreshPaceRules, MainWindow.ResetFramePaceIfOwed). Read on the UI thread, set by the worker.
        /// </summary>
        internal static bool PaceResetOwed => _paceResetOwed;

        /// <summary>The window's frame pace was reset (UI thread).</summary>
        internal static void PaceResetDone() => _paceResetOwed = false;

        /// <summary>A switch is waiting or being written.</summary>
        internal static bool SwitchBusy
        {
            get { lock (Gate) return _queue?.Running == true; }
        }

        /// <summary>A game's preset is in force (or being put in force): its settings, not the normal ones, are on the device.</summary>
        internal static bool GamePresetInForce
        {
            get { lock (StateGate) return SettingsStore.Data.GamePresetApplied != null; }
        }

        private static void Soon()
        {
            if (_ui == null || _updateQueued || _stopping) return;
            _updateQueued = true;
            if (!_ui.TryEnqueue(() => { _updateQueued = false; Update(); })) _updateQueued = false;
        }

        /// <summary>
        /// The preset that should be in force now, put in force if it isn't: the running game's while its preset is on and
        /// Scarlett controls performance, or none (the normal settings). Decided here, on the UI thread, and handed to the
        /// worker, which reads what the device has and writes only what differs (<see cref="Switch"/>). Asking for what
        /// is already in force, or on its way, does nothing.
        /// </summary>
        private static void Update()
        {
            if (_stopping) return;
            var d = SettingsStore.Data;
            var game = PowerService.ForegroundGame;
            string? want = GamePresetRules.Wanted(InForceHere, game?.Key, game == null ? null : PresetOf(game));
            if (want == null && !_ready) return;
            // The preset's values as they are now: the worker doesn't read the presets, which the UI thread changes.
            var values = want != null && d.GamePresets.TryGetValue(want, out var p) ? p.Values.Copy() : null;
            var job = new Job(values, game?.Name ?? want);
            lock (Gate)
            {
                if (_stopping || !Queue().Request(want, job)) return;
                _worker = Task.Run(Work);
            }
        }

        /// <summary>The queue, made the first time from the settings: under <see cref="Gate"/>.</summary>
        private static PresetWriteQueue<Job> Queue()
        {
            if (_queue != null) return _queue;
            var d = SettingsStore.Data;
            if (d.GamePresetUnfinished)
                DebugLogger.Log($"[GamePreset] the last switch ({(d.GamePresetApplied != null ? d.GamePresetApplied + "'s preset" : "normal settings back")}) didn't finish before Scarlett closed: it is written once more");
            return _queue = new PresetWriteQueue<Job>(d.GamePresetApplied, known: !d.GamePresetUnfinished);
        }

        /// <summary>
        /// The worker: the newest switch asked for, one after another, until none waits. Menus showing what applies hear
        /// of each one finished on the UI thread (<see cref="Changed"/>).
        /// </summary>
        private static void Work()
        {
            while (true)
            {
                string? want;
                Job job;
                lock (Gate)
                {
                    if (_stopping) _queue!.Drop();
                    if (!_queue!.TakeNext(out want, out var next)) return;
                    job = next!; // every request carries one
                }
                var run = Stopwatch.StartNew();
                try { Switch(want, job); }
                catch (Exception ex) { DebugLogger.Log($"[GamePreset] switching settings failed: {ex.Message}"); }
                if (run.ElapsedMilliseconds > SlowMs)
                    DebugLogger.Log($"[GamePreset] switching to {(want != null ? (job.Name ?? want) + "'s preset" : "the normal settings")} took {run.ElapsedMilliseconds} ms");
                if (!_stopping) _ui?.TryEnqueue(() => Changed?.Invoke());
            }
        }

        /// <summary>
        /// One switch, on the worker: <paramref name="want"/>'s preset (<paramref name="job"/>'s values) in force, or the
        /// normal settings back (null).
        ///
        /// What the settings say is in force stays honest if Scarlett is closed or ended in the middle: before the first
        /// write, the target and the normal settings are saved with <see cref="ScarlettSettingsData.GamePresetUnfinished"/>
        /// set, and only after the last one is it cleared (and, back to normal, the kept normal settings dropped). The next
        /// start that finds it set doesn't take the target as done: it writes it once more (PresetWriteQueue, not known),
        /// from the normal settings kept, which survive either way. If that one is cut short too, the start after tries
        /// once again; within one run a switch is never retried.
        /// </summary>
        private static void Switch(string? want, Job job)
        {
            var d = SettingsStore.Data;
            var read = Stopwatch.StartNew();
            var live = ReadLive();
            if (read.ElapsedMilliseconds > SlowMs) DebugLogger.Log($"[GamePreset] reading the settings in use took {read.ElapsedMilliseconds} ms");
            PresetValues target;
            lock (StateGate)
            {
                var normal = GamePresetRules.Normal(d.GamePresetApplied, d.GamePresetNormal, live, d.GamePresetUnfinished);
                target = GamePresetRules.Target(job.Values, normal);
                d.GamePresetApplied = want;
                d.GamePresetNormal = normal.Copy(); // kept while the normal settings are written back too, until they are
                d.GamePresetUnfinished = true;
            }
            SettingsStore.Save();
            DebugLogger.Log(want != null
                ? $"[GamePreset] {job.Name ?? want}'s preset in force ({GamePresetRules.Describe(target)})"
                : $"[GamePreset] normal settings back ({GamePresetRules.Describe(target)})");
            bool refreshChanged = Write(GamePresetRules.Changes(target, live));
            bool owed = RefreshPaceRules.OwedAfterSwitch(_paceResetOwed, toGamePreset: want != null, refreshChanged);
            if (owed && !_paceResetOwed)
                DebugLogger.Log("[GamePreset] the refresh rate changed under a game: Scarlett's window gets its frame pace back when it is next in front");
            _paceResetOwed = owed;
            lock (StateGate)
            {
                d.GamePresetUnfinished = false;
                if (want == null) d.GamePresetNormal = null;
            }
            SettingsStore.Save();
        }

        /// <summary>
        /// Scarlett is closing (MainWindow.ShutDown, UI thread). Nothing is put back here: the normal settings stay saved
        /// while a preset is in force, and the next start puts them back once no game of it is running (after the settle).
        /// So no new switch starts, one waiting is dropped, and one under way is waited for up to
        /// <see cref="ShutDownWait"/>, so it isn't cut short by the exit; if it still is, the next start writes it again.
        /// </summary>
        internal static void ShutDown()
        {
            Task running;
            bool dropped;
            lock (Gate)
            {
                if (_stopping) return;
                _stopping = true;
                dropped = _queue?.Drop() == true;
                running = _worker;
            }
            _settle?.Stop();
            if (dropped) DebugLogger.Log("[GamePreset] Scarlett is closing: a switch of settings not started yet is dropped");
            if (running.IsCompleted) return;
            try
            {
                if (!running.Wait(ShutDownWait))
                    DebugLogger.Log("[GamePreset] a switch of settings is still being written as Scarlett closes; the next start writes it again");
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePreset] closing: {ex.Message}"); }
        }

        /// <summary>The normal settings: those kept while a preset is in force, otherwise what the device has.</summary>
        private static PresetValues NormalNow()
        {
            var d = SettingsStore.Data;
            return (d.GamePresetApplied != null || d.GamePresetUnfinished) && d.GamePresetNormal is { } kept ? kept.Copy() : ReadLive();
        }

        /// <summary>
        /// What the device has now, as a preset holds it: the display mode Windows keeps (a game's own full-screen mode
        /// isn't it), the graphics driver's features, and under Scarlett's control CPU boost and the fan mode. What this
        /// device doesn't have or can't report is null.
        /// </summary>
        private static PresetValues ReadLive()
        {
            var values = new PresetValues();
            try
            {
                var (w, h, hz) = CommandCenterBridge.SavedDisplayMode();
                if (w > 0 && h > 0) { values.Width = w; values.Height = h; }
                if (hz > 0) values.RefreshRate = hz;
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePreset] display mode not read: {ex.Message}"); }
            if (!DeviceProfile.IsLivingRoom)
            {
                try
                {
                    var amd = AmdGraphics.Read();
                    if (amd.Rsr.Supported) { values.Rsr = amd.Rsr.On; values.RsrSharpness = amd.Rsr.Sharpness; }
                    if (amd.Fsr4.Supported) values.Fsr4 = amd.Fsr4.On;
                    if (amd.FrameGen.Supported) values.FrameGen = amd.FrameGen.On;
                }
                catch (Exception ex) { DebugLogger.Log($"[GamePreset] graphics driver not read: {ex.Message}"); }
            }
            if (PowerService.Supported && PowerService.ScarlettControl)
            {
                try { values.CpuBoost = CpuBoost.Get(); }
                catch (Exception ex) { DebugLogger.Log($"[GamePreset] CPU boost not read: {ex.Message}"); }
                if (Handheld.Current.Thermal is { Available: true } thermal) values.FanMode = thermal.Normalize(SettingsStore.Data.FanMode);
            }
            return values;
        }

        /// <summary>
        /// Writes <paramref name="changes"/> (GamePresetRules.Changes: only what differs) the way the menus do, on the
        /// worker. Each part on its own: one the device refuses is logged and the rest still go; one that takes long is
        /// logged with its time. The fan mode is the UI thread's (<see cref="OnUi"/>). True when the refresh rate was among
        /// the changes and the display took it (RefreshPaceRules).
        /// </summary>
        private static bool Write(PresetValues changes)
        {
            if (GamePresetRules.IsEmpty(changes)) return false;
            bool Part(string what, Func<string?> write)
            {
                var sw = Stopwatch.StartNew();
                bool written = false;
                try
                {
                    if (write() is { } error) DebugLogger.Log($"[GamePreset] {what} not changed: {error}");
                    else written = true;
                }
                catch (Exception ex) { DebugLogger.Log($"[GamePreset] {what} not changed: {ex.Message}"); }
                if (sw.ElapsedMilliseconds > SlowMs) DebugLogger.Log($"[GamePreset] {what} took {sw.ElapsedMilliseconds} ms");
                return written;
            }
            bool refreshChanged = false;
            if ((changes.Width != null && changes.Height != null) || changes.RefreshRate != null)
                // On a living-room PC the mode is one the player confirmed on that display (the menu's Keep, or the mode
                // it had when the preset was made), written to the display Scarlett is on (CommandCenterBridge.SetDisplayMode).
                refreshChanged = Part("display mode", () => CommandCenterBridge.SetDisplayMode(changes.Width ?? 0, changes.Height ?? 0, changes.RefreshRate ?? 0))
                    && changes.RefreshRate != null;
            if (changes.Rsr != null || changes.RsrSharpness != null) Part("RSR", () => AmdGraphics.SetRsr(changes.Rsr, changes.RsrSharpness));
            if (changes.Fsr4 is bool fsr4) Part("FSR 4", () => AmdGraphics.SetFsr4(fsr4));
            if (changes.FrameGen is bool frameGen) Part("AFMF", () => AmdGraphics.SetFrameGen(frameGen));
            if (changes.CpuBoost is bool boost)
                Part("CPU boost", () => PowerService.ScarlettControl ? CpuBoost.Set(boost) : "Scarlett doesn't control performance");
            if (changes.FanMode is string fans)
                Part("fan mode", () => OnUi(() => Handheld.Current.Thermal is { Available: true } thermal ? thermal.Set(fans) : "no fan modes here"));
            return refreshChanged;
        }

        /// <summary>
        /// Runs <paramref name="write"/> on the UI thread and waits for it up to <see cref="UiWait"/>. The fan mode is
        /// saved there and, on an Ally, written with the power limits (PowerService.Reapply), which are the UI thread's;
        /// both are quick. Waited for so the next switch reads the mode it left; if the UI thread is late, it still runs,
        /// in order, after any earlier one. Not once Scarlett is closing.
        /// </summary>
        private static string? OnUi(Func<string?> write)
        {
            var ui = _ui;
            if (ui == null || ui.HasThreadAccess) return write();
            // Closing waits on this worker from the UI thread: asking that thread for anything now would only wait out UiWait.
            if (_stopping) return "Scarlett is closing";
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!ui.TryEnqueue(() =>
                {
                    if (_stopping) { done.TrySetResult("Scarlett is closing"); return; }
                    try { done.TrySetResult(write()); }
                    catch (Exception ex) { done.TrySetException(ex); }
                }))
                return "Scarlett is closing";
            if (Task.WhenAny(done.Task, Task.Delay(UiWait)).GetAwaiter().GetResult() != done.Task)
            {
                DebugLogger.Log($"[GamePreset] fan mode: the UI thread didn't take it within {UiWait.TotalSeconds:0} s; it is written when it does");
                return null;
            }
            return done.Task.GetAwaiter().GetResult();
        }

        // ── Earlier versions ────────────────────────────────────────────

        /// <summary>
        /// Game profile becomes Game preset: every game with a power limit of its own gets a preset that is on, with those
        /// limits and its frame rate limit, and the settings in use now for the rest (GamePresetRules.FromProfiles). The
        /// old lists are emptied after, so this runs once.
        /// </summary>
        private static void Migrate()
        {
            var d = SettingsStore.Data;
            d.GamePresets ??= new();
            if (d.GameWattsBattery.Count == 0 && d.GameWattsPlugged.Count == 0 && d.GameFrameLimit.Count == 0) return;
            try
            {
                var added = GamePresetRules.FromProfiles(d.GameWattsBattery, d.GameWattsPlugged, d.GameFrameLimit, d.GamePresets, NormalNow());
                foreach (var (key, preset) in added) d.GamePresets[key] = preset;
                d.GameWattsBattery.Clear();
                d.GameWattsPlugged.Clear();
                d.GameFrameLimit.Clear();
                SettingsStore.Save();
                DebugLogger.Log($"[GamePreset] {added.Count} game profile(s) moved to Game preset");
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePreset] moving game profiles failed: {ex.Message}"); }
        }
    }
}
