using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;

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
    /// switch is never held up by it. The rules are GamePresetRules'. UI thread throughout.
    /// </summary>
    internal static class GamePresets
    {
        /// <summary>A preset was turned on or off, changed, or put in force or back. On the UI thread.</summary>
        public static event Action? Changed;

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
            if (!PowerService.Supported || SafeStart.Active) return null;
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
                PowerService.DefaultWatts(PowerSource.Battery), PowerService.DefaultWatts(PowerSource.Plugged), d.DefaultFrameLimit));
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
            var live = ReadLive();
            if (forGame)
            {
                if (!d.GamePresets.TryGetValue(key, out var preset) || !preset.On) return;
                preset.Values = GamePresetRules.With(preset.Values, parts, live);
                DebugLogger.Log($"[GamePreset] {key}: kept {parts} ({GamePresetRules.Describe(preset.Values)})");
            }
            else
            {
                d.GamePresetNormal = GamePresetRules.With(d.GamePresetNormal ?? live, parts, live);
                DebugLogger.Log($"[GamePreset] normal settings: kept {parts}");
            }
            SettingsStore.Save();
            Changed?.Invoke();
        }

        // ── Putting presets in force ────────────────────────────────────

        private static void Soon()
        {
            if (_ui == null || _updateQueued) return;
            _updateQueued = true;
            if (!_ui.TryEnqueue(() => { _updateQueued = false; Update(); })) _updateQueued = false;
        }

        /// <summary>
        /// The preset that should be in force now, put in force if it isn't: the running game's while its preset is on and
        /// Scarlett controls performance, or none (the normal settings). Only what differs from what the device has is written.
        /// </summary>
        private static void Update()
        {
            var d = SettingsStore.Data;
            var game = PowerService.ForegroundGame;
            string? want = GamePresetRules.Wanted(PowerService.Supported && PowerService.ScarlettControl, game?.Key, game == null ? null : PresetOf(game));
            string? applied = d.GamePresetApplied;
            if (want == applied) return;
            if (want == null && !_ready) return;
            try
            {
                var live = ReadLive();
                var normal = GamePresetRules.Normal(applied, d.GamePresetNormal, live);
                var preset = want != null && d.GamePresets.TryGetValue(want, out var p) ? p.Values : null;
                var target = GamePresetRules.Target(preset, normal);
                d.GamePresetApplied = want;
                d.GamePresetNormal = want != null ? normal.Copy() : null;
                SettingsStore.Save();
                DebugLogger.Log(want != null
                    ? $"[GamePreset] {game?.Name ?? want}'s preset in force ({GamePresetRules.Describe(target)})"
                    : $"[GamePreset] normal settings back ({GamePresetRules.Describe(target)})");
                Write(GamePresetRules.Changes(target, live));
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePreset] switching settings failed: {ex.Message}"); }
            Changed?.Invoke();
        }

        /// <summary>The normal settings: those kept while a preset is in force, otherwise what the device has.</summary>
        private static PresetValues NormalNow()
        {
            var d = SettingsStore.Data;
            return d.GamePresetApplied != null && d.GamePresetNormal != null ? d.GamePresetNormal.Copy() : ReadLive();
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
        /// Writes <paramref name="changes"/> (GamePresetRules.Changes: only what differs) the way the menus do. Each part on
        /// its own: one the device refuses is logged and the rest still go.
        /// </summary>
        private static void Write(PresetValues changes)
        {
            if (GamePresetRules.IsEmpty(changes)) return;
            void Part(string what, Func<string?> write)
            {
                try
                {
                    if (write() is { } error) DebugLogger.Log($"[GamePreset] {what} not changed: {error}");
                }
                catch (Exception ex) { DebugLogger.Log($"[GamePreset] {what} not changed: {ex.Message}"); }
            }
            if ((changes.Width != null && changes.Height != null) || changes.RefreshRate != null)
                Part("display mode", () => DeviceProfile.IsLivingRoom ? "living-room PC" : CommandCenterBridge.SetDisplayMode(changes.Width ?? 0, changes.Height ?? 0, changes.RefreshRate ?? 0));
            if (changes.Rsr != null || changes.RsrSharpness != null) Part("RSR", () => AmdGraphics.SetRsr(changes.Rsr, changes.RsrSharpness));
            if (changes.Fsr4 is bool fsr4) Part("FSR 4", () => AmdGraphics.SetFsr4(fsr4));
            if (changes.FrameGen is bool frameGen) Part("AFMF", () => AmdGraphics.SetFrameGen(frameGen));
            if (changes.CpuBoost is bool boost)
                Part("CPU boost", () => PowerService.ScarlettControl ? CpuBoost.Set(boost) : "Scarlett doesn't control performance");
            if (changes.FanMode is string fans)
                Part("fan mode", () => Handheld.Current.Thermal is { Available: true } thermal ? thermal.Set(fans) : "no fan modes here");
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
