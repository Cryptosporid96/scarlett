using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
            NormalPowerChanged(); // presets whose power follows the normal settings take them as they are now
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
            // A limit of its own: the power there no longer follows the normal settings ("Use normal" in the editor).
            if (watts >= 0)
            {
                if (s == PowerSource.Plugged) preset.NormalPowerPlugged = false;
                else preset.NormalPowerBattery = false;
            }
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
            var (preset, created) = GamePresetRules.TurnOn(PresetOf(g), () => NewPreset(NormalNow()));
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

        /// <summary>A new preset as Game preset starts one: a copy of the normal settings (<paramref name="normal"/>, power and frame rate limit with them). Not saved.</summary>
        private static GamePreset NewPreset(PresetValues normal)
        {
            var d = SettingsStore.Data;
            return GamePresetRules.StartFrom(normal, PowerService.DefaultWatts(PowerSource.Battery), PowerService.DefaultWatts(PowerSource.Plugged),
                d.DefaultFrameLimit, d.DefaultPowerWayBattery, d.DefaultPowerWayPlugged, d.DefaultDynamicFpsBattery, d.DefaultDynamicFpsPlugged);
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
        private static void Update() => Update(again: false);

        /// <param name="again">Write it even when it is what is in force (the preset in force was just edited from Home).</param>
        private static void Update(bool again)
        {
            if (_stopping) return;
            var d = SettingsStore.Data;
            // The power of presets that follow the normal settings, as they are now, before anything reads it.
            if (SyncNormalPower())
            {
                SettingsStore.Save();
                Changed?.Invoke();
            }
            var game = PowerService.ForegroundGame;
            string? want = GamePresetRules.Wanted(InForceHere, game?.Key, game == null ? null : PresetOf(game));
            if (want == null && !_ready) return;
            // The preset's values as they are now: the worker doesn't read the presets, which the UI thread changes.
            var values = want != null && d.GamePresets.TryGetValue(want, out var p) ? p.Values.Copy() : null;
            var job = new Job(values, game?.Name ?? want);
            lock (Gate)
            {
                if (_stopping || !Queue().Request(want, job, again)) return;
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
            var choices = job.Values == null ? null : Choices(live);
            PresetValues target;
            lock (StateGate)
            {
                var normal = GamePresetRules.Normal(d.GamePresetApplied, d.GamePresetNormal, live, d.GamePresetUnfinished);
                // What the device can't be set to now (a mode the display doesn't list, a fan mode it doesn't have) is the normal one.
                target = GamePresetRules.Target(job.Values == null ? null : GamePresetEdits.Usable(job.Values, choices!, normal), normal);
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
        private static PresetValues ReadLive(bool shown = false)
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
                    // The editor reads as the menus show it, never waiting on the driver for a switch under way.
                    var amd = shown ? AmdGraphics.Shown() : AmdGraphics.Read();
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

        // ── Editing from Home (≡ Options → Game preset) ─────────────────
        // A preset can be changed without its game running: each change is saved into the preset only, and reaches the
        // device only while that preset is in force now (InForceNow), then the same way a switch does. The first change
        // to a game whose preset is off (or that has none) turns it on, a new one as a copy of the normal settings, and
        // says so (PresetChange.TurnedOn) for the editor's notice. The rules are GamePresetEdits'.

        /// <summary>What a change from Home did: it turned the game's preset on first (the editor says so), and an error to show, or null.</summary>
        internal readonly record struct PresetChange(bool TurnedOn, string? Error = null);

        /// <summary>What a change reaches while the preset is in force: the power limit and its way, the frame rate limit, the other values.</summary>
        [Flags]
        private enum Reach { None = 0, Power = 1, FrameLimit = 2, Values = 4, All = Power | FrameLimit | Values }

        /// <summary>A game's saved preset, on or off; null when it never had one.</summary>
        public static GamePreset? Saved(Game g) => PresetOf(g);

        /// <summary>
        /// What the editor shows for a game: its saved preset (on or off: what turning it on brings back), or with none
        /// what turning it on would make, a copy of the normal settings (<paramref name="normal"/> when the caller has just
        /// read them; not saved). UI thread.
        /// </summary>
        public static GamePreset View(Game g, PresetValues? normal = null) => PresetOf(g) ?? NewPreset(normal ?? NormalValues());

        /// <summary>
        /// The game's preset is the one in force now: it is on, presets are in force here, this isn't a safe start, and its
        /// game is the one running (PowerService.ForegroundGame).
        /// </summary>
        public static bool InForceNow(Game g) =>
            InForceHere && !SafeStart.Active && IsOn(g) && PowerService.ForegroundGame?.Key == g.Key;

        /// <summary>
        /// The normal settings now, for the editor and the summary: those kept while a preset is in force, otherwise what
        /// the device has, read as the menus show it (AmdGraphics.Shown), so never waiting on a switch under way. UI thread.
        /// </summary>
        public static PresetValues NormalValues() => KeptNormal() ?? ReadLive(shown: true);

        /// <summary>The normal settings kept while a preset is in force (or a switch didn't finish), else null: the device has them.</summary>
        private static PresetValues? KeptNormal()
        {
            var d = SettingsStore.Data;
            lock (StateGate)
                return (d.GamePresetApplied != null || d.GamePresetUnfinished) && d.GamePresetNormal is { } kept ? kept.Copy() : null;
        }

        /// <summary>
        /// The normal settings now (<see cref="NormalValues"/>) and what this device can be set to (PresetChoices), in one
        /// read of the device, as the menus show it: for the editor, on a pool thread once it has opened from what was
        /// last read (<see cref="LastSeen"/>), and for the summaries' read. It asks the display for its modes and the
        /// graphics driver for its features, which can take tens of milliseconds on a handheld at a low power limit: on
        /// the UI thread only when nothing was ever read. Any thread.
        /// </summary>
        public static (PresetValues Normal, PresetChoices Choices) ReadNow()
        {
            var live = ReadLive(shown: true);
            var read = (KeptNormal() ?? live, Choices(live));
            Volatile.Write(ref _seen, new Seen(read.Item1, read.Item2, Environment.TickCount64));
            return read;
        }

        // The normal settings and what can be set here as summaries read them (GamePresetText): read on a pool thread at
        // most every SeenForMs, so drawing a summary (≡ Options' row, also built ahead while Scarlett is idle) never waits
        // on a driver.
        private sealed record Seen(PresetValues Normal, PresetChoices Choices, long At);
        private static Seen? _seen;
        private static int _seeing;
        private const long SeenForMs = 10_000;

        /// <summary>
        /// The normal settings and what this device can be set to, as last read (at most 10 s ago, else read again in the
        /// background): null until the first read is done, when <see cref="Changed"/> says so. Never waits. UI thread.
        /// </summary>
        public static (PresetValues Normal, PresetChoices Choices)? SeenForSummary()
        {
            var seen = Volatile.Read(ref _seen);
            if ((seen == null || Environment.TickCount64 - seen.At > SeenForMs) && Interlocked.Exchange(ref _seeing, 1) == 0)
            {
                bool first = seen == null;
                Task.Run(() =>
                {
                    try { ReadNow(); }
                    catch (Exception ex) { DebugLogger.Log($"[GamePreset] reading the settings for a summary failed: {ex.Message}"); }
                    finally { Volatile.Write(ref _seeing, 0); }
                    // Summaries drawn before the first read lacked what differs from the normal settings: drawn again.
                    if (first && !_stopping) _ui?.TryEnqueue(() => Changed?.Invoke());
                });
            }
            return seen == null ? null : (seen.Normal, seen.Choices);
        }

        /// <summary>
        /// The normal settings and what this device can be set to as last read (<see cref="ReadNow"/>, here or for the
        /// summaries), however old: null before the first read. Starts no read and never waits, unlike
        /// <see cref="SeenForSummary"/>: for the Game preset editor, which opens from it and reads again in the background
        /// itself. Each read makes a new Normal, so the same Normal object is the same read; it is shared, not to be
        /// changed (copy it). Any thread.
        /// </summary>
        public static (PresetValues Normal, PresetChoices Choices)? LastSeen()
        {
            var seen = Volatile.Read(ref _seen);
            return seen == null ? null : (seen.Normal, seen.Choices);
        }

        /// <summary>
        /// What can be set here, from what the device has (<paramref name="live"/>: a value that can't be read there isn't
        /// held), the display modes it lists and the fan modes it has. Any thread.
        /// </summary>
        private static PresetChoices Choices(PresetValues live)
        {
            IReadOnlyList<(int W, int H, int Hz)>? modes = null;
            try
            {
                var listed = CommandCenterBridge.DisplayModes();
                if (listed.Count > 0) modes = listed;
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePreset] display modes not read: {ex.Message}"); }
            IReadOnlyList<string>? fans = null;
            if (live.FanMode != null && Handheld.Current.Thermal is { Available: true } thermal)
                fans = thermal.Choices.Select(c => c.Id).ToList();
            return new PresetChoices(modes, live.Rsr != null, live.Fsr4 != null, live.FrameGen != null, live.CpuBoost != null, fans);
        }

        /// <summary>A preset's values as they would apply here: what the device can't be set to now is the normal one (GamePresetEdits.Usable).</summary>
        public static PresetValues Usable(GamePreset preset, PresetChoices choices, PresetValues normal) =>
            GamePresetEdits.Usable(preset.Values ?? new PresetValues(), choices, normal);

        /// <summary>
        /// A game of the library other than <paramref name="g"/> has a saved preset (on or off): whether
        /// <see cref="GamesWithPresets"/> would list any, without listing and sorting them. The editor asks it for its
        /// "Copy another game's preset" row on every press.
        /// </summary>
        public static bool AnyPresetBesides(Game g)
        {
            var presets = SettingsStore.Data.GamePresets;
            if (presets.Count == 0 || (presets.Count == 1 && presets.ContainsKey(g.Key))) return false;
            return LibraryService.Games.Any(x => x.Key != g.Key && presets.ContainsKey(x.Key));
        }

        /// <summary>The games of the library with a saved preset (on or off), by name; <paramref name="except"/> left out.</summary>
        public static List<Game> GamesWithPresets(Game? except = null)
        {
            var presets = SettingsStore.Data.GamePresets;
            return LibraryService.Games.Where(x => presets.ContainsKey(x.Key) && x.Key != except?.Key)
                .GroupBy(x => x.Key).Select(group => group.First())
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// The game's power on a source as the editor and the summary show it (GamePresetEdits.PowerOf): its preset's
        /// (on or off), or for a game with none the normal settings'. A limit is the one that would be written (a power
        /// level's watts as they are now).
        /// </summary>
        public static PowerView PowerOf(Game g, PowerSource s)
        {
            var d = SettingsStore.Data;
            bool plugged = s == PowerSource.Plugged;
            string? way = plugged ? d.DefaultPowerWayPlugged : d.DefaultPowerWayBattery;
            int fps = plugged ? d.DefaultDynamicFpsPlugged : d.DefaultDynamicFpsBattery;
            int normalWatts = PowerService.DefaultWatts(s);
            if (PresetOf(g) is not { } preset) return NormalPower(s);
            var view = GamePresetEdits.PowerOf(preset, plugged, way, fps, normalWatts);
            if (!view.Normal && preset.On && PowerService.GameWatts(g, s) is int own && own >= 0) view = view with { Watts = own };
            return view;
        }

        /// <summary>The normal settings' power on a source: what a game without an on preset plays with.</summary>
        private static PowerView NormalPower(PowerSource s)
        {
            var d = SettingsStore.Data;
            bool plugged = s == PowerSource.Plugged;
            return GamePresetEdits.PowerOf(new GamePreset { NormalPowerBattery = true, NormalPowerPlugged = true }, plugged,
                plugged ? d.DefaultPowerWayPlugged : d.DefaultPowerWayBattery, plugged ? d.DefaultDynamicFpsPlugged : d.DefaultDynamicFpsBattery,
                PowerService.DefaultWatts(s)) with { Normal = false };
        }

        /// <summary>
        /// The game's power on a source as it is put in force when the game is in front: its preset's while that is on
        /// (<see cref="PowerOf"/>), else the normal settings' (a preset that is off is kept, not used).
        /// </summary>
        public static PowerView PowerInForce(Game g, PowerSource s) => IsOn(g) ? PowerOf(g, s) : NormalPower(s);

        /// <summary>
        /// Dynamic's target for the game on a source, as <see cref="DynamicTargetOf"/> works it out, for what is drawn on
        /// every move or press (Home's hero line and button, the game page's strip, every preset summary, the editor's
        /// power rows and Settings' side pane): the normal refresh rate is the one kept while a
        /// preset is in force, else the one last read for summaries (<see cref="SeenForSummary"/>), so neither the display
        /// nor a driver is asked. <paramref name="inForce"/>: the target put in force (<see cref="PowerInForce"/>: the
        /// normal one while the preset is off); otherwise the preset's, on or off, as the editor shows it.
        /// </summary>
        public static int DynamicTargetSeen(Game g, PowerSource s, bool inForce = false)
        {
            var preset = (inForce && !IsOn(g) ? null : PresetOf(g)) ?? new GamePreset();
            var power = inForce ? PowerInForce(g, s) : PowerOf(g, s);
            int hz = preset.Values?.RefreshRate ?? NormalRefreshSeen();
            int limit = FrameRateLimits.Target(preset.FrameLimit, SettingsStore.Data.DefaultFrameLimit) ?? AmdGraphics.FrameLimitSeen;
            return DynamicTarget.Effective(power.Fps, limit, hz);
        }

        /// <summary>The normal refresh rate as <see cref="DynamicTargetSeen"/> takes it (Hz, 0 unknown): kept, or last read; never read here.</summary>
        private static int NormalRefreshSeen()
        {
            var d = SettingsStore.Data;
            lock (StateGate)
                if (d.GamePresetApplied != null && d.GamePresetNormal?.RefreshRate is int kept) return kept;
            return SeenForSummary()?.Normal.RefreshRate ?? 0;
        }

        /// <summary>
        /// Dynamic's target for the game on a source as it would apply, and the highest that can be chosen: the saved one
        /// (or where one never chosen starts) inside what the preset's own frame rate limit and refresh rate allow
        /// (DynamicTarget.Effective), the normal ones where the preset follows them. Asks Windows for the saved display
        /// mode when the preset follows the normal refresh rate: for deciding a change (the editor's ←/→ on a Dynamic
        /// row), not for drawing one (<see cref="DynamicTargetSeen"/>).
        /// </summary>
        public static (int Fps, int Highest) DynamicTargetOf(Game g, PowerSource s)
        {
            var preset = PresetOf(g) ?? new GamePreset();
            int hz = preset.Values?.RefreshRate ?? NormalRefreshHz();
            int highest = GamePresetEdits.DynamicHighest(preset, SettingsStore.Data.DefaultFrameLimit, AmdGraphics.FrameLimitSeen, hz);
            int limit = FrameRateLimits.Target(preset.FrameLimit, SettingsStore.Data.DefaultFrameLimit) ?? AmdGraphics.FrameLimitSeen;
            return (DynamicTarget.Effective(PowerOf(g, s).Fps, limit, hz), highest);
        }

        /// <summary>The normal refresh rate (Hz, 0 unknown): the one kept while a preset is in force, else the one Windows keeps.</summary>
        private static int NormalRefreshHz()
        {
            var d = SettingsStore.Data;
            lock (StateGate)
                if (d.GamePresetApplied != null && d.GamePresetNormal?.RefreshRate is int kept) return kept;
            try { return CommandCenterBridge.SavedDisplayMode().Hz; }
            catch { return 0; }
        }

        /// <summary>The frame rate limit the game would have (0 = off, null: Scarlett leaves the driver's own alone), as FrameLimit puts it in force.</summary>
        public static int? FrameLimitOf(Game g) =>
            FrameRateLimits.Target((PresetOf(g) ?? new GamePreset()).FrameLimit, SettingsStore.Data.DefaultFrameLimit);

        /// <summary>
        /// Game preset on or off for a game from Home, whether it runs or not (≡ Options → Game preset). On: the saved one,
        /// or a new copy of the normal settings; off: kept. Put in force (or the normal settings back) only when its game
        /// is the one running. Saved even on a safe start, applied after it.
        /// </summary>
        public static PresetChange SetOnFromHome(Game g, bool on)
        {
            if (on == IsOn(g) || ThemePreview.Holds(PreviewGate.SaveSetting)) return default;
            bool running = InForceHere && !SafeStart.Active && PowerService.ForegroundGame?.Key == g.Key;
            if (on) TurnOn(g);
            else PresetOf(g)!.On = false;
            if (on) SyncNormalPower(PresetOf(g)!);
            DebugLogger.Log($"[GamePreset] {g.Name}: {(on ? "on" : "off")} (from Home{(running ? ", its game is running" : "")})");
            SettingsStore.Save();
            if (running)
            {
                _ready = true; // the player is acting on what runs now
                PowerService.Reapply();
                Power.FrameLimit.Apply();
                Update();
            }
            Changed?.Invoke();
            return new PresetChange(on);
        }

        /// <summary>
        /// The way of control for the game on a source (X in the editor): Manual, Dynamic (needs the frame counter's
        /// setup) or Battery life (on battery only, starting with a play time of 3 h). Both need Scarlett's power control.
        /// </summary>
        public static PresetChange SetPowerWay(Game g, PowerSource s, PowerWay way)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return default;
            if (way != PowerWay.Manual)
            {
                if (!PowerService.Supported || !PowerService.ScarlettControl)
                    return new PresetChange(false, PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance2")));
                if (way == PowerWay.BatteryLife && s != PowerSource.Battery) return new PresetChange(false, L10n.Get("PowerWayBatteryOnly"));
                if (way == PowerWay.Dynamic && !FramesReadable()) return new PresetChange(false, L10n.Get("PowerWayNeedsFrameCounter"));
            }
            bool plugged = s == PowerSource.Plugged;
            return Edit(g, $"{Src(s)} way → {PowerWays.Id(way)}", p =>
            {
                GamePresetEdits.OwnPower(p, plugged, PowerService.DefaultWatts(s));
                string? id = way == PowerWay.Manual ? null : PowerWays.Id(way); // Manual is saved as nothing, as DynamicPowerControl does
                if (plugged) p.WayPlugged = id;
                else p.WayBattery = id;
                if (way != PowerWay.BatteryLife) return;
                if (p.PlayMinutes <= 0) p.PlayMinutes = GamePresetEdits.PlayTimeStart;
                // Chosen for the game in force now with no end time ahead: its play time from now, as if it started now.
                bool endAhead = SettingsStore.Data.BatteryLifeUntilUtc is DateTime until && until > DateTime.UtcNow;
                if (!endAhead && InForceNow(g)) DynamicPowerControl.SetBatteryLeft(TimeSpan.FromMinutes(p.PlayMinutes));
            }, Reach.Power);
        }

        /// <summary>The game's own power limit on a source (Manual's watts, W), chosen from Home; the way there becomes Manual.</summary>
        public static PresetChange SetPowerWatts(Game g, PowerSource s, int watts)
        {
            if (ThemePreview.Holds(PreviewGate.Power) || ThemePreview.Holds(PreviewGate.SaveSetting)) return default;
            bool turnedOn = !IsOn(g);
            if (turnedOn)
            {
                TurnOn(g);
                SyncNormalPower(PresetOf(g)!);
            }
            // Saved as a limit chosen for the game (its power level remembered, the way to Manual); written only while in force.
            PowerService.SetGameWatts(g, s, Math.Max(0, watts), apply: InForceNow(g));
            DebugLogger.Log($"[GamePreset] {g.Name}: {Src(s)} limit {watts} W (saved from Home)");
            if (turnedOn) PutInForce(g, Reach.FrameLimit | Reach.Values);
            return new PresetChange(turnedOn);
        }

        /// <summary>Dynamic's frame rate target for the game on a source (FPS), chosen from Home. The caller keeps it inside DynamicTargetOf's highest.</summary>
        public static PresetChange SetDynamicTarget(Game g, PowerSource s, int fps)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return default;
            bool plugged = s == PowerSource.Plugged;
            return Edit(g, $"{Src(s)} dynamic target {fps} fps", p =>
            {
                GamePresetEdits.OwnPower(p, plugged, PowerService.DefaultWatts(s));
                if (plugged) p.DynamicFpsPlugged = Math.Max(0, fps);
                else p.DynamicFpsBattery = Math.Max(0, fps);
            }, Reach.Power);
        }

        /// <summary>
        /// Battery life's play time for the game (minutes, kept inside 30 min..10 h): from its next start the battery
        /// should last that long (Launching). The end time of a game already running isn't moved.
        /// </summary>
        public static PresetChange SetPlayTime(Game g, int minutes)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return default;
            int play = Math.Clamp(minutes, GamePresetEdits.PlayTimeShortest, GamePresetEdits.PlayTimeLongest);
            return Edit(g, $"battery life play time {play} min", p =>
            {
                GamePresetEdits.OwnPower(p, false, PowerService.DefaultWatts(PowerSource.Battery));
                p.PlayMinutes = play;
            }, Reach.None);
        }

        /// <summary>
        /// The game's own frame rate limit (FPS, 0 = off), chosen from Home. Until a limit was ever chosen in Scarlett the
        /// driver's own is left alone (FrameRateLimits.Target): as FrameLimit.Set does for a game's limit, the driver's
        /// limit now becomes the normal one, so the game's ends with the game.
        /// </summary>
        public static PresetChange SetFrameLimitFromHome(Game g, int fps)
        {
            if (ThemePreview.Holds(PreviewGate.Performance)) return default;
            return Edit(g, $"frame rate limit {(fps > 0 ? fps + " FPS" : "off")}", p =>
            {
                p.FrameLimit = Math.Max(0, fps);
                var d = SettingsStore.Data;
                if (d.DefaultFrameLimit == null && AmdGraphics.Shown().FrameLimit is { Supported: true } driver)
                    d.DefaultFrameLimit = FrameRateLimits.DefaultAfter(null, driver.On ? driver.Fps : 0, fps, forGame: true);
            }, Reach.FrameLimit);
        }

        /// <summary>The game's resolution, chosen from Home (one the display lists).</summary>
        public static PresetChange SetResolution(Game g, int width, int height) =>
            EditValues(g, $"resolution {width}×{height}", v => { v.Width = width; v.Height = height; });

        /// <summary>The game's refresh rate (Hz), chosen from Home (one the display lists).</summary>
        public static PresetChange SetRefreshRate(Game g, int hz) => EditValues(g, $"refresh rate {hz} Hz", v => v.RefreshRate = hz);

        /// <summary>RSR for the game, chosen from Home.</summary>
        public static PresetChange SetRsr(Game g, bool on) => EditValues(g, "RSR " + (on ? "on" : "off"), v => v.Rsr = on);

        /// <summary>RSR's sharpness for the game (the driver's scale), chosen from Home.</summary>
        public static PresetChange SetRsrSharpness(Game g, int sharpness) => EditValues(g, $"RSR sharpness {sharpness}", v => v.RsrSharpness = sharpness);

        /// <summary>FSR 4 for the game, chosen from Home.</summary>
        public static PresetChange SetFsr4(Game g, bool on) => EditValues(g, "FSR 4 " + (on ? "on" : "off"), v => v.Fsr4 = on);

        /// <summary>AFMF for the game, chosen from Home.</summary>
        public static PresetChange SetFrameGen(Game g, bool on) => EditValues(g, "AFMF " + (on ? "on" : "off"), v => v.FrameGen = on);

        /// <summary>CPU boost for the game, chosen from Home.</summary>
        public static PresetChange SetCpuBoost(Game g, bool on) =>
            ThemePreview.Holds(PreviewGate.Power) ? default : EditValues(g, "CPU boost " + (on ? "on" : "off"), v => v.CpuBoost = on);

        /// <summary>The game's fan mode (an id of IThermalControl.Choices), chosen from Home.</summary>
        public static PresetChange SetFanMode(Game g, string id) =>
            ThemePreview.Holds(PreviewGate.Power) ? default : EditValues(g, $"fan mode {id}", v => v.FanMode = id);

        /// <summary>A row back to the normal setting (Y in the editor): the power rows follow the normal way, target and limit from now on.</summary>
        public static PresetChange UseNormal(Game g, PresetRow row) =>
            GamePresetEdits.ValueRows.Contains(row) ? Edit(g, $"{row} → normal", p => GamePresetEdits.UseNormal(p, row), ReachOf(row)) : default;

        /// <summary>
        /// Every row of the game's preset back to the normal settings (Reset to normal settings). On or off stays as it is;
        /// nothing for a game with no preset.
        /// </summary>
        public static void Reset(Game g)
        {
            if (PresetOf(g) is not { } preset || ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            GamePresetEdits.Reset(preset);
            SyncNormalPower(preset);
            SettingsStore.Save();
            DebugLogger.Log($"[GamePreset] {g.Name}: reset to the normal settings (from Home)");
            if (preset.On) PutInForce(g, Reach.All);
            Changed?.Invoke();
        }

        /// <summary>
        /// <paramref name="from"/>'s preset copied into <paramref name="g"/>'s (Copy another game's preset), on; its power
        /// levels with it. What <paramref name="g"/> had is replaced. TurnedOn: g's preset wasn't on before.
        /// </summary>
        public static PresetChange CopyFrom(Game g, Game from)
        {
            if (from.Key == g.Key || PresetOf(from) is not { } source || ThemePreview.Holds(PreviewGate.SaveSetting)) return default;
            bool turnedOn = !IsOn(g);
            var copy = GamePresetEdits.CopyOf(source);
            SettingsStore.Data.GamePresets[g.Key] = copy;
            PowerService.CopyProfile(from, g);
            SyncNormalPower(copy);
            SettingsStore.Save();
            DebugLogger.Log($"[GamePreset] {g.Name}: {from.Name}'s preset copied in (from Home)");
            PutInForce(g, Reach.All);
            Changed?.Invoke();
            return new PresetChange(turnedOn);
        }

        /// <summary>The game's preset copied to <paramref name="to"/> (Copy to another game), on there. TurnedOn: <paramref name="to"/>'s wasn't on before.</summary>
        public static PresetChange CopyTo(Game g, Game to) => CopyFrom(to, g);

        /// <summary>
        /// The game is being started (the loading screen's Play, not a game woken from Quick Resume, which keeps its end
        /// time): when its preset's way on battery is Battery life with a play time, the device's end time becomes now plus
        /// that time, kept inside what can be reached now (DynamicPowerControl.SetBatteryLeft, which needs a battery
        /// reading). Set whatever the power source is now, so unplugging later finds the time counted from the start.
        /// UI thread.
        /// </summary>
        public static void Launching(Game g)
        {
            if (SafeStart.Active) return;
            try
            {
                if (GamePresetEdits.PlayTimeAtLaunch(PresetOf(g), PowerService.Supported && PowerService.ScarlettControl) is not TimeSpan play) return;
                DebugLogger.Log($"[GamePreset] {g.Name} starts: battery life to last its play time, {(int)play.TotalMinutes} min from now");
                DynamicPowerControl.SetBatteryLeft(play);
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePreset] {g.Name}: battery life's play time not set: {ex.Message}"); }
        }

        /// <summary>
        /// The running game's own way or Dynamic target was just chosen on Command Center (scope "game",
        /// CommandCenterBridge): its power there no longer follows the normal settings.
        /// </summary>
        public static void OwnPower(Game g, PowerSource s)
        {
            if (PresetOf(g) is not { On: true } preset) return;
            bool plugged = s == PowerSource.Plugged;
            if (plugged ? !preset.NormalPowerPlugged : !preset.NormalPowerBattery) return;
            GamePresetEdits.OwnPower(preset, plugged, PowerService.DefaultWatts(s));
            SettingsStore.Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// The normal way of control, Dynamic target or limit just changed (Command Center over Home, the widget, Settings):
        /// presets whose power follows the normal settings take them now. Whatever changes the normal way or target
        /// calls this. UI thread.
        /// </summary>
        public static void NormalPowerChanged()
        {
            if (!SyncNormalPower()) return;
            SettingsStore.Save();
            Changed?.Invoke();
        }

        /// <summary>Every preset following the normal power takes the normal way and target as they are now (GamePresetEdits.FollowNormalPower). True when one changed; not saved.</summary>
        private static bool SyncNormalPower()
        {
            bool changed = false;
            foreach (var preset in SettingsStore.Data.GamePresets.Values) changed |= SyncNormalPower(preset);
            return changed;
        }

        private static bool SyncNormalPower(GamePreset preset)
        {
            var d = SettingsStore.Data;
            return GamePresetEdits.FollowNormalPower(preset, d.DefaultPowerWayBattery, d.DefaultPowerWayPlugged, d.DefaultDynamicFpsBattery, d.DefaultDynamicFpsPlugged);
        }

        /// <summary>
        /// One change from Home: the game's preset turned on first when it isn't (a new one copied from the normal
        /// settings), changed, saved, and put in force when its game is the one running (all of it when this turned it on).
        /// </summary>
        private static PresetChange Edit(Game g, string what, Action<GamePreset> change, Reach reach)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return default;
            bool turnedOn = !IsOn(g);
            if (turnedOn) TurnOn(g);
            var preset = PresetOf(g)!;
            preset.Values ??= new PresetValues();
            change(preset);
            SyncNormalPower(preset);
            SettingsStore.Save();
            DebugLogger.Log($"[GamePreset] {g.Name}: {what} (saved from Home{(turnedOn ? ", preset turned on" : "")})");
            PutInForce(g, turnedOn ? Reach.All : reach);
            Changed?.Invoke();
            return new PresetChange(turnedOn);
        }

        private static PresetChange EditValues(Game g, string what, Action<PresetValues> set) =>
            ThemePreview.Holds(PreviewGate.Performance) ? default : Edit(g, what, p => set(p.Values), Reach.Values);

        /// <summary>
        /// A change to a game's preset reaches the device only while that preset is in force now: the power limit through
        /// PowerService (which reads the preset), the frame rate limit through FrameLimit, the other values as a switch
        /// writes them, once more (only what differs is written).
        /// </summary>
        private static void PutInForce(Game g, Reach reach)
        {
            if (!InForceNow(g)) return;
            if (reach.HasFlag(Reach.Power) && PowerService.Supported) PowerService.Reapply();
            if (reach.HasFlag(Reach.FrameLimit)) Power.FrameLimit.Apply();
            if (reach.HasFlag(Reach.Values)) Update(again: true);
        }

        private static Reach ReachOf(PresetRow row) => row switch
        {
            PresetRow.Battery or PresetRow.Plugged => Reach.Power,
            PresetRow.FrameLimit => Reach.FrameLimit,
            _ => Reach.Values,
        };

        /// <summary>Dynamic can be chosen (X in the editor goes through it): frame times can be read.</summary>
        public static bool DynamicOffered() => FramesReadable();

        /// <summary>Frame times can be read for Dynamic (as DynamicPowerControl asks on a press): the frame counter is set up, and this isn't a safe start.</summary>
        private static bool FramesReadable() =>
            PowerWays.FramesUsable(FpsService.MayTraceSeen ?? FpsService.Status == "ok", SafeStart.Active);

        private static string Src(PowerSource s) => s == PowerSource.Plugged ? "plugged in" : "battery";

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
