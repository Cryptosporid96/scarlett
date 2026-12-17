using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services
{
    /// <summary>
    /// Link between Scarlett and its Game Bar widget (the Command Center). The widget is sandboxed, so Scarlett does
    /// the hardware work. They share the publisher folder "ScarlettShared":
    ///   widget-alive      touched by the widget every second while it's open
    ///   state.json        written by Scarlett (only while the widget is open): metrics, power, display, system
    ///   cmd-*.json        written by the widget, executed and deleted by Scarlett (a "hello" as the widget opens
    ///                     only wakes the watcher, so fresh state is written at once instead of on the next tick)
    /// </summary>
    public static class CommandCenterBridge
    {
        private static string? _dir;
        private static DispatcherQueue? _ui;
        private static DispatcherQueueTimer? _timer;
        private static FileSystemWatcher? _watcher;
        private static string? _lastError;

        // Settings the hardware can't report back, remembered here
        private static int _chargeLimit = 100;
        private static int? _brightness;
        private static DateTime _brightnessRead;
        private static int _brightnessSet; // counts the widget's changes, so a slow read doesn't put back the value from before one

        private static volatile WidgetTheme? _theme;

        /// <summary>
        /// A theme's values for the widget (Theming/WidgetTheme.cs), or null while no theme gives any. Written into
        /// state.json as its "theme" block by the writes that happen anyway, never causing one; null writes no block, so
        /// the file is as it was under Scarlett Default. Set on the UI thread when a theme's values are applied.
        /// </summary>
        internal static WidgetTheme? Theme
        {
            get => _theme;
            set => _theme = value;
        }

        /// <summary>Raised by the "menu" command: acts like a Command Center button press.</summary>
        public static event Action? MenuRequested;

        /// <summary>
        /// Game Bar came on screen: the widget says hello the moment Game Bar shows it, whichever tab is up. Raised on
        /// the UI thread. Windows itself gives no sign of it: Game Bar doesn't become the window in front.
        /// </summary>
        internal static event Action? GameBarShown;

        private static long _widgetLookedAt = long.MinValue;
        private static bool _widgetRunning;

        /// <summary>Raised by the "quickmenu" action (any thread): Scarlett's quick menu over what is in front, or closed.</summary>
        public static event Action? QuickMenuRequested;

        public static void Start(DispatcherQueue ui)
        {
            try
            {
                _dir = ApplicationData.Current.GetPublisherCacheFolder("ScarlettShared").Path;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Widget] shared folder unavailable: {ex.Message}");
                return;
            }
            _ui = ui;
            _chargeLimit = SettingsStore.Data.ChargeLimit is int c and > 0 ? c : 100;

            _watcher = new FileSystemWatcher(_dir, "cmd-*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, EnableRaisingEvents = true };
            _watcher.Created += (_, _) => ui.TryEnqueue(ProcessCommands);
            _watcher.Renamed += (_, _) => ui.TryEnqueue(ProcessCommands);
            _watcher.Changed += (_, _) => ui.TryEnqueue(ProcessCommands); // a file written in place is still open on Created

            _timer = ui.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
            ProcessCommands();
            DebugLogger.Log($"[Widget] bridge ready at {_dir}");
        }

        /// <summary>
        /// Game Bar is on screen, as far as the widget tells: it reports every second while Game Bar is up and stops
        /// when Game Bar hides, so this stays true for up to <see cref="WidgetPress.ReportFreshMs"/> after it closed.
        /// </summary>
        internal static bool GameBarOnScreen => WidgetPress.GameBarShowing((DateTime.UtcNow - LastWidgetHeartbeat).TotalMilliseconds);

        /// <summary>
        /// The widget's program is running, so Game Bar coming on screen will be heard of (<see cref="GameBarShown"/>).
        /// Game Bar starts it with itself. Looked up at most every 5 s. UI thread.
        /// </summary>
        internal static bool WidgetRunning
        {
            get
            {
                long now = Environment.TickCount64;
                if (_widgetLookedAt != long.MinValue && now - _widgetLookedAt < 5000) return _widgetRunning;
                _widgetLookedAt = now;
                try
                {
                    var found = System.Diagnostics.Process.GetProcessesByName("ScarlettWidget");
                    _widgetRunning = found.Length > 0;
                    foreach (var p in found) p.Dispose();
                }
                catch { _widgetRunning = false; }
                return _widgetRunning;
            }
        }

        /// <summary>Whether the widget is open: it touched widget-alive within the last 5 s.</summary>
        internal static bool WidgetOpen => DateTime.UtcNow - LastWidgetHeartbeat < TimeSpan.FromSeconds(5);

        /// <summary>When the widget last touched widget-alive (UTC); DateTime.MinValue when never or unreadable.</summary>
        internal static DateTime LastWidgetHeartbeat
        {
            get
            {
                if (_dir == null) return DateTime.MinValue;
                try
                {
                    var file = Path.Combine(_dir, "widget-alive");
                    return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
                }
                catch { return DateTime.MinValue; }
            }
        }

        private static void Tick()
        {
            if (!WidgetOpen) return;
            _ = Task.Run(WriteState);
        }

        // ── Commands from the widget ────────────────────────────────────

        private static void ProcessCommands()
        {
            if (_dir == null) return;
            foreach (var file in Directory.EnumerateFiles(_dir, "cmd-*.json").OrderBy(f => f).ToList())
            {
                string text;
                try { text = File.ReadAllText(file); File.Delete(file); }
                catch { continue; } // still being written; the next event picks it up
                try
                {
                    if (JsonNode.Parse(text) is JsonObject cmd) Execute(cmd);
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    DebugLogger.Log($"[Widget] command failed: {ex.Message} ({text})");
                }
            }
            _ = Task.Run(WriteState);
        }

        private static void Execute(JsonObject c)
        {
            string type = (string?)c["t"] ?? "";
            // The widget says hello as it opens, only to wake this watcher: ProcessCommands then writes the state at once
            // instead of on the next tick. Nothing to do, log or clear.
            if (type == "hello")
            {
                _widgetRunning = true;
                _widgetLookedAt = Environment.TickCount64;
                GameBarShown?.Invoke();
                return;
            }
            DebugLogger.Log($"[Widget] {c.ToJsonString()}");
            _lastError = null;
            // A theme preview holds back every change the widget asks for (power, performance, the screen and sound, Quick
            // Resume); only the menu button's press goes on (docs/theme-packages.md, section 4).
            if (type != "menu" && ThemePreview.Holds(type is "gfx" or "lossless" or "preset" ? PreviewGate.Performance : PreviewGate.Power))
            {
                _lastError = L10n.Get("NotWhilePreviewing");
                return;
            }
            switch (type)
            {
                case "watts":
                {
                    if (!PowerService.Supported) break;
                    var src = (string?)c["src"] == "plugged" ? PowerSource.Plugged : PowerSource.Battery;
                    int w = (int?)c["w"] ?? 0;
                    bool? manual = c["manual"] is JsonValue mv && mv.TryGetValue<bool>(out var mb) ? mb : null;
                    if ((string?)c["scope"] == "game" && PowerService.ForegroundGame is Game g)
                    {
                        // The game's preset (GamePresets). A limit for a game whose preset is off turns it on; the widget
                        // turns it off the way it turned Game profile off, -1 for both power sources.
                        if (w < 0 && !GamePresets.IsOn(g)) break;
                        if (w >= 0 && !GamePresets.IsOn(g)) GamePresets.SetOn(g, true);
                        if (manual is bool m1) PowerService.SetManual(g, src, m1 && w > 0);
                        if (manual == true) PowerService.RememberManual(g, src, w);
                        PowerService.SetGameWatts(g, src, w);
                        if (w < 0 && GamePresetRules.OffByWatts(SettingsStore.Data.GamePresets.GetValueOrDefault(g.Key))) GamePresets.SetOn(g, false);
                    }
                    else
                    {
                        if (manual is bool m2) PowerService.SetManual(null, src, m2 && w > 0);
                        if (manual == true) PowerService.RememberManual(null, src, w);
                        PowerService.SetDefaultWatts(src, w);
                    }
                    break;
                }
                // The power limit's way of control for a profile (DynamicPowerControl): "scope" "game" is the running game
                // while its preset is on, anything else the default; "src" "battery" or "plugged"; "way" a PowerWays id.
                case "way":
                {
                    if (!PowerService.Supported) break;
                    var src = (string?)c["src"] == "plugged" ? PowerSource.Plugged : PowerSource.Battery;
                    var profile = ProfileGame(c);
                    if (DynamicPowerControl.SetWay(profile, src, PowerWays.Parse((string?)c["way"])) is string why)
                        _lastError = PowerService.Oem(L10n.Get(why));
                    else PowerChosen(profile, src);
                    break;
                }
                case "dynFps": // Dynamic's frame rate target for a profile ("scope", "src" as for "way")
                {
                    if (!PowerService.Supported) break;
                    var src = (string?)c["src"] == "plugged" ? PowerSource.Plugged : PowerSource.Battery;
                    var profile = ProfileGame(c);
                    DynamicPowerControl.SetFpsTarget(profile, src, (int?)c["fps"] ?? 0);
                    PowerChosen(profile, src);
                    break;
                }
                case "batteryLeft": // Battery life: how many minutes from now the battery should last
                    if (PowerService.Supported) DynamicPowerControl.SetBatteryLeft(TimeSpan.FromMinutes(Math.Max(0, (int?)c["min"] ?? 0)));
                    break;
                case "preset": // Game preset on or off for the running game (GamePresets)
                    if (PowerService.ForegroundGame is Game pg) _lastError = GamePresets.SetOn(pg, (bool?)c["on"] ?? !GamePresets.IsOn(pg));
                    break;
                case "scarlettControl":
                    _ = PowerService.SetScarlettControlAsync((bool?)c["on"] ?? true); // refuses to take control on a living-room PC
                    break;
                case "display":
                    // Living-room PCs change the game's display only through the in-game menu, which reverts unconfirmed modes.
                    if (DeviceProfile.IsLivingRoom) { _lastError = "Change the display from Scarlett's in-game menu"; break; }
                    _lastError = Display.Set((int?)c["w"] ?? 0, (int?)c["h"] ?? 0, (int?)c["hz"] ?? 0);
                    if (_lastError == null)
                        Keep(((int?)c["w"] > 0 && (int?)c["h"] > 0 ? PresetPart.Resolution : PresetPart.None) | ((int?)c["hz"] > 0 ? PresetPart.RefreshRate : PresetPart.None), c);
                    break;
                case "brightness":
                    if (DeviceProfile.IsLivingRoom || _brightness == null) break;
                    _brightness = Math.Clamp((int?)c["v"] ?? 50, 0, 100);
                    Interlocked.Increment(ref _brightnessSet);
                    _ = Task.Run(() => ScreenBrightness.Set(_brightness.Value));
                    break;
                case "volume":
                    Audio.SetVolume(Math.Clamp((int?)c["v"] ?? 50, 0, 100) / 100f);
                    break;
                case "mute":
                    Audio.SetMute((bool?)c["on"] ?? false);
                    break;
                case "micMute": // the default recording device, muted or not (Quick access's Microphone tile)
                    Audio.SetMicMute((bool?)c["on"] ?? false);
                    break;
                case "charge":
                {
                    if (!PowerService.Supported) break;
                    int v = (int?)c["v"] ?? 100;
                    if (Handheld.Current.ChargeLimit?.Set(v) == true) { _chargeLimit = v; SettingsStore.Data.ChargeLimit = v; SettingsStore.Save(); }
                    else _lastError = "Couldn't set the charge limit";
                    break;
                }
                case "boost":
                    // Like the power limits, only Scarlett's while it controls performance.
                    if (PowerService.Supported) _lastError = PowerService.ScarlettControl ? CpuBoost.Set((bool?)c["on"] ?? true) : "CPU boost needs Scarlett to control performance";
                    if (PowerService.Supported && _lastError == null) Keep(PresetPart.CpuBoost, c);
                    break;
                case "fanMode":
                    if (PowerService.Supported) _lastError = Handheld.Current.Thermal is { } thermal ? thermal.Set((string?)c["v"]) : "This device doesn't offer fan profiles";
                    if (PowerService.Supported && _lastError == null) Keep(PresetPart.FanMode, c);
                    break;
                case "lighting": // the stick lights: any of "on", "brightness" (1-3), "colour", "effect"
                    _lastError = SetLighting(c);
                    break;
                case "lossless": // Lossless Scaling, as the in-game menu's card: "op" scale / scaleOnStart (with "on") / frameGen (with "x": 0, 2, 3, 4) / open
                    _lastError = RunLossless(c);
                    break;
                case "action":
                    RunAction((string?)c["name"] ?? "");
                    break;
                case "desktop": // desktop controls on or off for the app behind Game Bar (DesktopControlsService.Toggle)
                    DesktopControlsService.Toggle();
                    break;
                case "qr": // Quick Resume test hook: suspend the running game / resume a suspended one
                {
                    if ((string?)c["op"] == "suspend" && PowerService.ForegroundGame is Game sg) { _lastError = QuickResume.Suspend(sg, false); App.ShowTabFromRedirect("home"); }
                    else if ((string?)c["op"] == "resume" && QuickResume.Games.LastOrDefault() is { } last) _ = QuickResume.ResumeAsync(last.Key);
                    break;
                }
                case "menu": // same as pressing the Command Center button (for testing without the device in hand)
                    MenuRequested?.Invoke();
                    break;
                case "fpsSetup": // the widget's Set up frame counter: the result shows as the state's "ov.fps", or as its error
                    _ = Task.Run(async () =>
                    {
                        var result = await FpsService.SetupAsync();
                        // Working now shows as the setup row going away, not in the widget's error line.
                        if (result is FpsSetupResult r && r != FpsSetupResult.Ready && FpsSetupMessage(r) is { } message) _lastError = message;
                        WriteState();
                    });
                    break;
                case "overlay":
                {
                    var d = SettingsStore.Data;
                    if ((string?)c["style"] is string style) d.OverlayStyle = style;
                    if ((string?)c["pos"] is string pos) d.OverlayPos = pos;
                    if ((string?)c["size"] is string size) d.OverlaySize = size;
                    if ((string?)c["toggle"] is string item) { OverlayService.Toggle((string?)c["for"] ?? d.OverlayStyle, item); break; }
                    SettingsStore.Save();
                    OverlayService.Changed();
                    break;
                }
                // AMD driver features: rsr / fsr4 / framegen / sharpen / frtc, with "on" and/or "sharp". The frame rate limit
                // (frtc, with "fps") is kept by Scarlett for the running game or as the default (FrameLimit); "scope":
                // "default" asks for the default whatever is running.
                case "gfx":
                {
                    bool? on = c["on"] is JsonValue ov && ov.TryGetValue<bool>(out var ob) ? ob : null;
                    int? sharp = (int?)c["sharp"];
                    _lastError = (string?)c["what"] switch
                    {
                        "rsr" => AmdGraphics.SetRsr(on, sharp),
                        "fsr4" => on is bool f4 ? AmdGraphics.SetFsr4(f4) : null,
                        "framegen" => on is bool f ? AmdGraphics.SetFrameGen(f) : null,
                        "sharpen" => AmdGraphics.SetSharpening(on, sharp),
                        // On without a rate is the driver's last one, as before.
                        "frtc" => on == null && c["fps"] == null ? null
                            : FrameLimit.Set(on == false ? 0 : (int?)c["fps"] ?? AmdGraphics.Read().FrameLimit.Fps, (string?)c["scope"] == "default"),
                        _ => null,
                    };
                    if (_lastError == null)
                        Keep((string?)c["what"] switch
                        {
                            "rsr" => (on != null ? PresetPart.Rsr : PresetPart.None) | (sharp != null ? PresetPart.RsrSharpness : PresetPart.None),
                            "fsr4" => PresetPart.Fsr4,
                            "framegen" => PresetPart.FrameGen,
                            _ => PresetPart.None, // the frame rate limit keeps itself (FrameLimit); image sharpening isn't in a preset
                        }, c);
                    break;
                }
            }
        }

        /// <summary>
        /// A setting a game preset holds was changed by a command: kept in the preset in force, if any (GamePresets.Keep).
        /// "scope": "default" (the menu over Home) keeps it in the normal settings instead.
        /// </summary>
        private static void Keep(PresetPart parts, JsonObject c) => GamePresets.Keep(parts, forGame: (string?)c["scope"] != "default");

        /// <summary>
        /// The game whose profile a power command is for: the running game while its preset is on and "scope" is "game";
        /// otherwise null, the default. A preset that is off is not turned on by these commands.
        /// </summary>
        private static Game? ProfileGame(JsonObject c) =>
            (string?)c["scope"] == "game" && PowerService.ForegroundGame is Game g && GamePresets.IsOn(g) ? g : null;

        /// <summary>
        /// A way or Dynamic target was just chosen for a profile: the game's own (its preset's power there no longer
        /// follows the normal settings), or the normal one (presets that follow it take it: GamePresets).
        /// </summary>
        private static void PowerChosen(Game? game, PowerSource source)
        {
            if (game != null) GamePresets.OwnPower(game, source);
            else GamePresets.NormalPowerChanged();
        }

        /// <summary>What the player is told after the frame counter's setup (null when it waits for a sign-out: the caller says that its own way).</summary>
        internal static string? FpsSetupMessage(FpsSetupResult result) => result switch
        {
            FpsSetupResult.Ready => L10n.Get("FrameCounterOn"),
            FpsSetupResult.Declined => L10n.Get("FrameCounterSetupDeclined"),
            FpsSetupResult.Failed => L10n.Get("FrameCounterSetupNoAccess"),
            _ => null,
        };

        private static JsonObject Gfx()
        {
            var g = AmdGraphics.Read();
            static JsonObject F(AmdGraphics.Feature f) => new() { ["sup"] = f.Supported, ["on"] = f.On, ["sharp"] = f.Sharpness, ["min"] = f.Min, ["max"] = f.Max };
            var l = g.FrameLimit;
            // While Scarlett's own limiter paces the game in front the driver's limit is off: the limit shown is the library's.
            var limiter = FrameLimiter.GameLimiter.Front;
            var (on, fps) = FrameLimiter.LimitWriters.Shown(l.On, l.Fps, FrameLimiter.GameLimiter.On, limiter);
            return new JsonObject
            {
                ["rsr"] = F(g.Rsr), ["fsr4"] = F(g.Fsr4), ["framegen"] = F(g.FrameGen), ["sharpen"] = F(g.Sharpening),
                // "on" and "fps" are the limit that applies now (the running game's, or the default); "def" is the default.
                ["frtc"] = new JsonObject { ["sup"] = l.Supported, ["on"] = on, ["fps"] = fps, ["min"] = l.Min, ["max"] = l.Max, ["def"] = FrameLimit.Default(l) },
                // The running game presents over that limit: the limit in force doesn't act on it (FrameLimitCheck).
                ["frtcNl"] = FrameLimitCheck.NotLimiting,
                // Why Scarlett's own limiter isn't in the game in front ("sac", "ac", "no"), or null (FrameLimitLines).
                ["frtcLim"] = FrameLimiter.GameLimiter.On ? FrameLimiter.FrameLimitLines.Code(limiter) : null,
            };
        }

        // ── Stick lighting ──────────────────────────────────────────────

        /// <summary>
        /// A change to the stick lighting, as the Settings rows make it (StickLightingSettingsRows): from what is shown
        /// (the defaults before the first change), saved, then written. Refused, like the rows, while another app has the lights.
        /// </summary>
        private static string? SetLighting(JsonObject c)
        {
            if (Handheld.Current.Lighting?.Supported != true) return null;
            if (AllyLighting.HeldBy() is { } held)
                return held.InControl ? $"The stick lighting is set by {held.Name}: it needs Scarlett performance control"
                                      : $"The stick lighting is set by {held.Name}, which is running beside Scarlett";
            var d = SettingsStore.Data;
            var next = (d.StickLighting ?? new StickLighting()).Copy();
            if ((bool?)c["on"] is bool on) next.On = on;
            if ((int?)c["brightness"] is int level) next.Brightness = Math.Clamp(level, 1, StickLightingReports.MaxLevel);
            if ((string?)c["colour"] is string colour)
            {
                var normalized = StickLightingReports.ColourOf(colour).Id;
                next.Colour = normalized;
                if (StickLightingReports.IsCustom(normalized))
                    d.LastCustomStickColour = normalized;
            }
            if ((string?)c["effect"] is string effect) next.Effect = StickLightingReports.Effects[StickLightingReports.EffectIndex(effect)].Id;
            d.StickLighting = next;
            SettingsStore.Save();
            AllyLighting.Changed();
            return null;
        }

        /// <summary>The stick lighting as Settings shows it, and who has the lights instead of Scarlett; null where Scarlett can't set them.</summary>
        private static JsonObject? Lighting()
        {
            if (Handheld.Current.Lighting?.Supported != true) return null;
            var saved = SettingsStore.Data.StickLighting;
            var l = saved ?? new StickLighting();
            var held = AllyLighting.HeldBy();
            return new JsonObject
            {
                ["on"] = l.On, ["brightness"] = StickLightingReports.Level(l),
                ["colour"] = StickLightingReports.ColourOf(l.Colour).Id,
                ["lastCustomColour"] = SettingsStore.Data.LastCustomStickColour ?? StickLightingReports.CustomId(255, 255, 255),
                ["effect"] = StickLightingReports.Effects[StickLightingReports.EffectIndex(l.Effect)].Id,
                ["set"] = saved != null, // false: Scarlett has never written them (Settings says so)
                ["heldBy"] = held?.Name, ["heldInControl"] = held?.InControl,
            };
        }

        // ── Lossless Scaling ────────────────────────────────────────────

        /// <summary>
        /// The in-game menu card's actions (ShellPage.LosslessScaling.cs) for the game Scarlett is tracking. Game Bar has
        /// the front when the widget sends these: Ask puts the game back in front (which dismisses Game Bar) before it
        /// presses the shortcut, and Open brings Lossless Scaling's window up over both.
        /// </summary>
        private static string? RunLossless(JsonObject c)
        {
            if (!LosslessScaling.Installed) return "Lossless Scaling wasn't found";
            string op = (string?)c["op"] ?? "";
            if (op == "open")
            {
                LosslessScaling.Open(TimeSpan.FromMilliseconds(300));
                return null;
            }
            if (PowerService.ForegroundGame is not Game game) return "No game is running";
            switch (op)
            {
                case "scale":
                {
                    var shortcut = LosslessScaling.Shortcut;
                    if (shortcut.Combo == 0)
                        return $"Scarlett can't press Lossless Scaling's shortcut ({shortcut.Raw}). Set a letter, number or F key for it in Lossless Scaling.";
                    // A moment for the widget's press to finish; then back to the game and press (off the UI thread).
                    LosslessScaling.Ask(game, GameWindow(game), auto: false, TimeSpan.FromMilliseconds(400));
                    return null;
                }
                case "scaleOnStart":
                    LosslessScaling.SetScalesOnStart(game, (bool?)c["on"] ?? !LosslessScaling.ScalesOnStart(game));
                    return null;
                case "frameGen":
                {
                    if (!LosslessScaling.SettingsEditable) return "Scarlett can't change Lossless Scaling's settings file. Open Lossless Scaling once, then try again.";
                    var window = GameWindow(game);
                    int x = (int?)c["x"] ?? LosslessScalingRules.ToggledFrameGen(LosslessScaling.ActiveFrameGen(game, window));
                    var shortcut = LosslessScaling.Shortcut;
                    if (x > 0 && shortcut.Combo == 0)
                        return $"Scarlett can't press Lossless Scaling's shortcut ({shortcut.Raw}). Set a letter, number or F key for it in Lossless Scaling.";
                    // Applied once the choices stop (each one restarts Lossless Scaling), off the UI thread.
                    LosslessScaling.SetFrameGen(game, window, x, TimeSpan.Zero);
                    return null;
                }
            }
            return null;
        }

        private static readonly object GameWindowGate = new();
        private static (string? Key, IntPtr Hwnd, DateTime At) _gameWindow;

        /// <summary>The game's main window, looked up at most every 10 s (it walks every process): the state asks every second.</summary>
        private static IntPtr GameWindow(Game game)
        {
            (string? Key, IntPtr Hwnd, DateTime At) cached;
            lock (GameWindowGate) cached = _gameWindow;
            if (cached.Key == game.Key && DateTime.UtcNow - cached.At < TimeSpan.FromSeconds(10)
                && (cached.Hwnd == IntPtr.Zero || LaunchMonitor.IsAlive(cached.Hwnd))) return cached.Hwnd;
            var hwnd = GameSession.MainWindow(game);
            lock (GameWindowGate) _gameWindow = (game.Key, hwnd, DateTime.UtcNow);
            return hwnd;
        }

        /// <summary>Lossless Scaling where it is installed: what Scarlett last did for the game in front, as the in-game menu shows it.</summary>
        private static JsonObject? Lossless(Game? game)
        {
            LosslessScaling.Refresh(); // at most every 30 s, off this thread
            if (!LosslessScaling.Installed) return null;
            var shortcut = LosslessScaling.Shortcut;
            var o = new JsonObject
            {
                ["running"] = LosslessScaling.Running,
                // Its own text for the shortcut (null: its default), and whether Scarlett can press it.
                ["shortcut"] = shortcut.Raw ?? "Ctrl + Alt + S", ["canPress"] = shortcut.Combo != 0,
            };
            if (game != null)
            {
                var (outcome, toScale) = LosslessScaling.LastFor(game, GameWindow(game));
                o["status"] = outcome switch
                {
                    LosslessOutcome.Asked => toScale ? "asked-scale" : "asked-stop",
                    LosslessOutcome.DidNotStart => "did-not-start",
                    LosslessOutcome.NotInFront => "not-in-front",
                    LosslessOutcome.NoShortcut => "no-shortcut",
                    LosslessOutcome.AlreadyScaling => "looks-scaled",
                    _ => null,
                };
                o["scaleOnStart"] = LosslessScaling.ScalesOnStart(game);
                // Frame generation: what Scarlett has on for the game now (0: off, as far as it knows), and a switch in
                // progress ("switching" to fgTarget, shown as that value) or how the last one failed.
                o["fg"] = LosslessScaling.ActiveFrameGen(game, GameWindow(game));
                if (LosslessScaling.FrameGenStatusFor(game) is { } fs)
                {
                    o["fgTarget"] = fs.Target;
                    o["fgStatus"] = fs.Busy ? "switching" : fs.Problem switch
                    {
                        LosslessFrameGenProblem.CouldNotClose => "could-not-close",
                        LosslessFrameGenProblem.SettingsUnchanged => "settings-unchanged",
                        LosslessFrameGenProblem.DidNotStart => "did-not-start",
                        LosslessFrameGenProblem.NotInFront => "not-in-front",
                        LosslessFrameGenProblem.NoShortcut => "no-shortcut",
                        _ => null,
                    };
                }
            }
            o["editable"] = LosslessScaling.SettingsEditable;
            return o;
        }

        /// <summary>The <see cref="RunAction"/> name that starts a recording of the window in front, or stops the one running.</summary>
        internal const string RecordingAction = "recording";

        /// <summary>A system action by name: the widget's buttons, the in-game menu and the Ally's hold shortcuts run these.</summary>
        internal static void RunAction(string name)
        {
            switch (name)
            {
                case "gamebar": Keys.Send(Keys.Win, 0x47 /* G */); break;
                case "taskview": DesktopControlsService.TaskViewSent(); Keys.Send(Keys.Win, 0x09 /* Tab */); break;
                case "screenshot": Keys.Send(Keys.Win, Keys.Alt, Keys.PrintScreen); break;
                case "record": Keys.Send(Keys.Win, Keys.Alt, 0x47 /* G */); break;
                // Game Bar's start / stop recording, for the window in front (Quick access's Record tile). "record" above
                // saves the last moments instead, which only does anything while Windows records in the background.
                case RecordingAction: Keys.Send(Keys.Win, Keys.Alt, 0x52 /* R */); break;
                case "taskmgr": Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); break;
                case "keyboard": OnScreenKeyboard.Toggle(); break;
                case "desktop": DesktopControlsService.Toggle(); break;
                case "sleep": if (!Sleep.SleepCoordinator.Request()) PowerActions.Sleep(); break;
                case "scarlett": App.ShowTabFromRedirect("home"); break;
                // Scarlett's quick menu over what is in front: MainWindow decides where it goes, on the UI thread.
                case "quickmenu": QuickMenuRequested?.Invoke(); break;
            }
        }

        // ── State for the widget ────────────────────────────────────────

        private static readonly object WriteGate = new();

        /// <summary>Run a Command Center command from inside Scarlett (the in-game menu uses the same commands as the widget).</summary>
        public static string? Run(JsonObject cmd)
        {
            try { Execute(cmd); }
            catch (Exception ex) { _lastError = ex.Message; DebugLogger.Log($"[Widget] command failed: {ex.Message}"); }
            _ = Task.Run(WriteState);
            return _lastError;
        }

        internal static string? PreviewDisplayMode(IntPtr window, int w, int h, int hz, out Func<bool, string?>? finish) =>
            Display.Preview(window, w, h, hz, out finish);

        /// <summary>
        /// The display mode Windows keeps (a game's own full-screen mode doesn't change it): what a game preset holds. The
        /// built-in screen's; on a living-room PC the display Scarlett is on.
        /// </summary>
        internal static (int W, int H, int Hz) SavedDisplayMode() => Display.Saved();

        /// <summary>The main display's refresh rate now (Hz, 0 when it can't be read): one display call.</summary>
        internal static int CurrentRefreshHz() => Display.CurrentHz();

        /// <summary>
        /// Every mode the display a game preset's mode is written to lists (SetDisplayMode's: the built-in screen, on a
        /// living-room PC the display Scarlett is on), at least 800 wide: width, height, refresh rate. Empty when it can't
        /// be read. Any thread.
        /// </summary>
        internal static List<(int W, int H, int Hz)> DisplayModes() => Display.Modes();

        /// <summary>
        /// Change the display mode, as the "display" command does (0 keeps a value): the built-in screen's, or on a
        /// living-room PC the display Scarlett is on (only for a game preset's mode, one the player confirmed there).
        /// Returns an error, or null.
        /// </summary>
        internal static string? SetDisplayMode(int w, int h, int hz) => Display.Set(w, h, hz);

        /// <summary>
        /// The same state the widget sees (metrics, power, display, system, overlay). With <paramref name="microphone"/>
        /// it also says whether the default recording device is muted (sys.micMute): only the menu asks, and only while
        /// its Microphone tile can show (GameMenuViewModel.ReadsMicrophone), so nobody else pays for the read.
        /// </summary>
        public static JsonObject Snapshot(IntPtr displayWindow = default, bool microphone = false)
        {
            // Round-trip through text: values built in memory (JsonValue<int>) can't be read back as double,
            // parsed ones can be read as any number type (the widget always got parsed JSON).
            lock (WriteGate) return (JsonObject)JsonNode.Parse(BuildState(displayWindow, microphone).ToJsonString())!;
        }

        /// <summary>Whether the default recording device is muted, read now; null while there is none (as sys.micMute says it).</summary>
        internal static bool? MicrophoneMuted() => Audio.GetMicMute();

        private static void WriteState()
        {
            if (_dir == null) return;
            lock (WriteGate)
            {
                try
                {
                    var state = BuildState();
                    var tmp = Path.Combine(_dir, "state.tmp");
                    File.WriteAllText(tmp, state.ToJsonString());
                    File.Move(tmp, Path.Combine(_dir, "state.json"), overwrite: true);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Widget] state write failed: {ex.Message}");
                }
            }
        }

        private static JsonObject BuildState(IntPtr displayWindow = default, bool microphone = false)
        {
                    var game = PowerService.ForegroundGame;
                    var watts = new JsonObject
                    {
                        ["default"] = new JsonObject { ["battery"] = PowerService.DefaultWatts(PowerSource.Battery), ["plugged"] = PowerService.DefaultWatts(PowerSource.Plugged) },
                    };
                    if (game != null)
                        watts["game"] = new JsonObject { ["battery"] = PowerService.GameWatts(game, PowerSource.Battery), ["plugged"] = PowerService.GameWatts(game, PowerSource.Plugged) };
                    watts["manual"] = new JsonObject
                    {
                        ["default"] = new JsonObject { ["battery"] = PowerService.IsManual(null, PowerSource.Battery), ["plugged"] = PowerService.IsManual(null, PowerSource.Plugged) },
                        ["game"] = game == null ? null : new JsonObject { ["battery"] = PowerService.IsManual(game, PowerSource.Battery), ["plugged"] = PowerService.IsManual(game, PowerSource.Plugged) },
                    };
                    // Whether the ways may use frame times (Dynamic is offered only then): the frame counter is set up and
                    // this is not a safe start.
                    watts["frames"] = PowerWays.FramesUsable(FpsService.Status == "ok", SafeStart.Active);
                    // The way of control of each profile, resolved (PowerWays ids); settings reads only.
                    watts["way"] = new JsonObject
                    {
                        ["default"] = new JsonObject { ["battery"] = PowerWays.Id(DynamicPowerControl.Way(null, PowerSource.Battery)), ["plugged"] = PowerWays.Id(DynamicPowerControl.Way(null, PowerSource.Plugged)) },
                        ["game"] = game == null ? null : new JsonObject { ["battery"] = PowerWays.Id(DynamicPowerControl.Way(game, PowerSource.Battery)), ["plugged"] = PowerWays.Id(DynamicPowerControl.Way(game, PowerSource.Plugged)) },
                    };
                    watts["lastManual"] = new JsonObject
                    {
                        ["default"] = new JsonObject { ["battery"] = PowerService.LastManual(null, PowerSource.Battery), ["plugged"] = PowerService.LastManual(null, PowerSource.Plugged) },
                        ["game"] = game == null ? null : new JsonObject { ["battery"] = PowerService.LastManual(game, PowerSource.Battery), ["plugged"] = PowerService.LastManual(game, PowerSource.Plugged) },
                    };

                    var m = Metrics.Latest();
                    var (w, h, hz, modes, rates) = Display.Current(displayWindow);
                    bool livingRoom = DeviceProfile.IsLivingRoom;
                    // The widget can't confirm a display mode, so on a living-room PC it only shows the current one.
                    bool displayLocked = livingRoom && displayWindow == IntPtr.Zero;
                    if (displayLocked) { modes = new(); rates = new(); }
                    if (!livingRoom && (_brightness == null || DateTime.UtcNow - _brightnessRead > TimeSpan.FromSeconds(30)))
                    {
                        _brightnessRead = DateTime.UtcNow;
                        if (_brightness == null) _brightness = ScreenBrightness.Get(); // the first time: the widget's brightness row depends on it
                        else
                        {
                            // A WMI query (tens to hundreds of ms): off this write, so the state the widget waits for on
                            // opening isn't held up. This write keeps the last value; the next one has the new.
                            int seen = _brightnessSet;
                            _ = Task.Run(() =>
                            {
                                var now = ScreenBrightness.Get();
                                if (now != null && seen == Volatile.Read(ref _brightnessSet)) _brightness = now;
                            });
                        }
                    }
                    var control = PowerService.ControlStatus;
                    var state = new JsonObject
                    {
                        ["v"] = 1,
                        // The accent choice (one for every theme) and the highlight of the theme in use, so the
                        // widget's highlight matches Scarlett's (Theming.Palette.ApplyChoices).
                        ["accent"] = Appearance.Accent,
                        ["highlight"] = Appearance.Highlight,
                        ["scarlett"] = PowerService.ScarlettControl,
                        // Game presets are put in force here (GamePresets.InForceHere): also on a PC without power control.
                        ["presets"] = GamePresets.InForceHere,
                        ["owner"] = control.Owner.Name, // what has the device when Scarlett doesn't
                        // The other control apps that run (beside the one in control, or under Scarlett control).
                        ["also"] = new JsonArray(control.AlsoRunning.Select(app => (JsonNode)JsonValue.Create(app.Name)!).ToArray()),
                        ["supported"] = PowerService.Supported,
                        ["minW"] = PowerService.MinWatts,
                        ["maxW"] = PowerService.MaxWatts,
                        ["src"] = PowerService.Source == PowerSource.Plugged ? "plugged" : "battery",
                        ["game"] = game == null ? null : new JsonObject { ["key"] = game.Key, ["name"] = game.Name },
                        // Game preset for the running game (GamePresets): on or off.
                        ["preset"] = game == null ? null : new JsonObject { ["on"] = GamePresets.IsOn(game) },
                        ["watts"] = watts,
                        // The watts Silent, Performance and Turbo stand for, on a device with power levels of its own (LevelWatts).
                        ["levels"] = LevelWatts.State(),
                        ["applied"] = PowerService.AppliedWatts,
                        // The way of control of the profile in use now, null while it is Manual (DynamicPowerControl.State).
                        ["dyn"] = DynamicPowerControl.State(game, PowerService.Source),
                        ["m"] = m,
                        ["disp"] = new JsonObject
                        {
                            ["w"] = w, ["h"] = h, ["hz"] = hz, ["bright"] = livingRoom ? null : _brightness, ["locked"] = displayLocked,
                            ["modes"] = new JsonArray(modes.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                            ["rates"] = new JsonArray(rates.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                        },
                        ["sys"] = new JsonObject
                        {
                            ["vol"] = (int)Math.Round((Audio.GetVolume() ?? 0) * 100), ["mute"] = Audio.GetMute() ?? false,
                            ["charge"] = PowerService.Supported ? _chargeLimit : null, ["boost"] = PowerService.Supported ? CpuBoost.Get() : null,
                            ["fanMode"] = PowerService.Supported && Handheld.Current.Thermal is { Available: true } thermal ? thermal.Normalize(SettingsStore.Data.FanMode) : null,
                            // The device's own choices for the widget, where they aren't the Ally's it knows (a Legion Go's).
                            ["fanChoices"] = PowerService.Supported && Handheld.Current.Thermal is { Available: true } fans && fans.Choices != FanProfiles.Choices
                                ? new JsonArray(fans.Choices.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["label"] = L10n.Get(x.Key) }).ToArray()) : null,
                            ["fanNote"] = PowerService.Supported && Handheld.Current.Thermal is { Available: true } note
                                && note.DescriptionKey != "FanModeDescription" ? L10n.Get(note.DescriptionKey) : null,
                            ["chargeChoices"] = PowerService.Supported && Handheld.Current.ChargeLimit is { } charge
                                ? new JsonArray(charge.Choices.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()) : null,
                            ["chargeNote"] = PowerService.Supported && Handheld.Current.ChargeLimit is { } chargeNote
                                && chargeNote.DescriptionKey != "60Percent80Percent100PercentLowerIsKinder" ? L10n.Get(chargeNote.DescriptionKey) : null,
                        },
                        ["ov"] = new JsonObject
                        {
                            ["fps"] = FpsService.Status,
                            ["style"] = SettingsStore.Data.OverlayStyle, ["pos"] = SettingsStore.Data.OverlayPos, ["size"] = SettingsStore.Data.OverlaySize,
                            ["styleItems"] = new JsonObject(OverlayService.Styles.Where(x => x.Id != "off").Select(x =>
                                new KeyValuePair<string, JsonNode?>(x.Id, new JsonArray(OverlayService.ItemsFor(x.Id).Select(i => (JsonNode)JsonValue.Create(i)!).ToArray())))),
                        },
                        ["gfx"] = Gfx(),
                        ["lighting"] = Lighting(),
                        ["lossless"] = Lossless(game),
                        ["desk"] = DesktopState(),
                        ["err"] = _lastError,
                    };
                    // A theme's values, already resolved against the player's choices. Older widgets don't read it and
                    // keep following "accent" and "highlight" above.
                    if (_theme is { } theme) state["theme"] = theme.ToJson();
                    // Only when the menu asks (Snapshot): the default recording device is muted, null while there is
                    // none (no Microphone tile then). The widget's state never has it, so its ticks never read it.
                    if (microphone && state["sys"] is JsonObject sys) sys["micMute"] = Audio.GetMicMute();
                    return state;
        }

        /// <summary>
        /// Desktop controls for the widget's tile: the app or library game they would be turned on or off for (the one
        /// behind Game Bar) and whether they are set to be on there. Null while there is none (none seen yet).
        /// </summary>
        private static JsonObject? DesktopState()
        {
            if (DesktopControlsService.LastApp is not { } app) return null;
            return new JsonObject { ["app"] = app.Name, ["on"] = app.On, ["active"] = DesktopControlsService.Active };
        }

        // ── Metrics ─────────────────────────────────────────────────────

        internal static class Metrics
        {
            private static readonly object Gate = new();
            private static string? _last;
            private static DateTime _lastAt;

            /// <summary>The latest readings (at most ~0.8 s old), shared by the widget and the overlay.</summary>
            public static JsonObject Latest()
            {
                lock (Gate)
                {
                    if (_last == null || DateTime.UtcNow - _lastAt > TimeSpan.FromMilliseconds(800))
                    {
                        var read = Read();
                        _last = read.ToJsonString();
                        _lastAt = DateTime.UtcNow;
                        _lastDraw = new Draw(_lastAt, _readDraw, (double?)read["apu"], read["drawEst"] != null ? (double?)read["draw"] : null);
                    }
                    return (JsonObject)JsonNode.Parse(_last)!;
                }
            }

            /// <summary>
            /// What the whole device and the APU drew at a reading, and when. Device is the battery's own reading (Battery
            /// life learns the rest of the device from it); Estimate the total shown instead, where there is one (DeviceDraw).
            /// </summary>
            internal sealed record Draw(DateTime At, double? Device, double? Apu, double? Estimate = null);
            private static volatile Draw? _lastDraw;
            /// <summary>The total the overlay and the menus show (under <see cref="Gate"/>).</summary>
            private static readonly DeviceDraw ShownDraw = new();
            /// <summary>The battery's reading at the last <see cref="Read"/>, as read (under <see cref="Gate"/>).</summary>
            private static double? _readDraw;

            /// <summary>
            /// The draw figures of the last readings taken (null: none yet), without reading anything or waiting for a
            /// reading under way: for the UI thread. While the menu or the overlay is open they are about a second old.
            /// </summary>
            internal static Draw? LastDraw => _lastDraw;

            private static long _idle, _kernel, _user;
            private static PerformanceCounter? _apu;
            private static List<PerformanceCounter> _gpu = new();
            private static DateTime _gpuRefreshed;
            private static bool _gpuRefreshing;

            private static JsonObject Read()
            {
                var o = new JsonObject();
                o["cpu"] = CpuPercent();
                o["gpu"] = GpuPercent();
                double? apu = ApuWatts();
                o["apu"] = apu;
                _readDraw = PowerService.SystemDrawWatts is double d ? Math.Round(d, 1) : null;
                // The total shown: APU now + the rest of the device where that has been learned (drawEst), else the battery's reading.
                if (ShownDraw.Take(DateTime.UtcNow, _readDraw, apu) is { } shown)
                {
                    o["draw"] = Math.Round(shown.Watts, 1);
                    if (shown.Estimated) o["drawEst"] = true;
                }
                else o["draw"] = null;
                var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref mem))
                {
                    o["ram"] = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0, 1);
                    o["ramTotal"] = Math.Round(mem.ullTotalPhys / 1073741824.0, 0);
                }
                try
                {
                    var report = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                    if (report.FullChargeCapacityInMilliwattHours is int full && report.RemainingCapacityInMilliwattHours is int rem && full > 0)
                    {
                        o["bat"] = (int)Math.Round(rem * 100.0 / full);
                        bool charging = report.Status == Windows.System.Power.BatteryStatus.Charging || report.Status == Windows.System.Power.BatteryStatus.Idle;
                        o["charging"] = charging;
                        if (!charging && report.ChargeRateInMilliwatts is int rate && rate < -500)
                            o["leftMin"] = (int)(rem / (double)-rate * 60);
                    }
                }
                catch { }
                var sensors = Handheld.Current.Sensors;
                o["cpuT"] = sensors?.CpuTemperature;
                o["gpuT"] = sensors?.GpuTemperature;
                o["fan"] = sensors?.FanRpm;
                return o;
            }

            private static int? CpuPercent()
            {
                if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
                long di = idle - _idle, dk = kernel - _kernel, du = user - _user;
                bool first = _kernel == 0;
                (_idle, _kernel, _user) = (idle, kernel, user);
                long total = dk + du;
                return first || total <= 0 ? null : (int)Math.Round(100.0 * (total - di) / total);
            }

            private static double? ApuWatts()
            {
                try
                {
                    _apu ??= new PerformanceCounter("Energy Meter", "Power", "apu power", readOnly: true);
                    return Math.Round(_apu.NextValue() / 1000.0, 1);
                }
                catch { _apu = null; return null; }
            }

            /// <summary>Under <see cref="Gate"/>. Until the first list of counters is ready: null.</summary>
            private static int? GpuPercent()
            {
                try
                {
                    // The list of 3D engines is renewed every 10 s (processes come and go) in the background: listing
                    // them walks every process's engines and can take a few hundred ms, which held up the state the
                    // widget waits for on opening. Meanwhile the current counters keep reading.
                    if (DateTime.UtcNow - _gpuRefreshed > TimeSpan.FromSeconds(10) && !_gpuRefreshing)
                    {
                        _gpuRefreshing = true;
                        _ = Task.Run(RefreshGpuCounters);
                    }
                    if (_gpu.Count == 0) return null;
                    float sum = 0;
                    foreach (var c in _gpu) { try { sum += c.NextValue(); } catch { } }
                    return (int)Math.Round(Math.Min(100, sum));
                }
                catch { return null; }
            }

            private static void RefreshGpuCounters()
            {
                List<PerformanceCounter>? fresh = null;
                try
                {
                    var cat = new PerformanceCounterCategory("GPU Engine");
                    fresh = cat.GetInstanceNames().Where(n => n.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase))
                               .Select(n => new PerformanceCounter("GPU Engine", "Utilization Percentage", n, readOnly: true)).ToList();
                    foreach (var c in fresh) c.NextValue(); // a counter's first reading is always 0: the next one is real
                }
                catch { }
                lock (Gate)
                {
                    if (fresh != null)
                    {
                        foreach (var c in _gpu) c.Dispose();
                        _gpu = fresh;
                    }
                    _gpuRefreshed = DateTime.UtcNow;
                    _gpuRefreshing = false;
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
            [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
            [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        }

        // ── Display: resolution and refresh rate ────────────────────────

        private static class Display
        {
            public static (int W, int H, int Hz, List<string> Modes, List<int> Rates) Current(IntPtr window)
            {
                string? device = DeviceName(window);
                var dm = NewMode();
                if (!EnumDisplaySettings(device, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) || dm.dmPelsHeight <= 0)
                    return (0, 0, 0, new(), new());
                var all = new List<DEVMODE>();
                for (int i = 0; ; i++)
                {
                    var m = NewMode();
                    if (!EnumDisplaySettings(device, i, ref m)) break;
                    if (m.dmBitsPerPel == 32) all.Add(m);
                }
                var modes = all.Where(m => m.dmPelsWidth >= 800)
                               .Select(m => (m.dmPelsWidth, m.dmPelsHeight)).Distinct()
                               .Where(r => Math.Abs((double)r.dmPelsWidth / r.dmPelsHeight - (double)dm.dmPelsWidth / dm.dmPelsHeight) < 0.02)
                               .OrderByDescending(r => r.dmPelsWidth).Select(r => $"{r.dmPelsWidth}x{r.dmPelsHeight}").ToList();
                var rates = all.Where(m => m.dmPelsWidth == dm.dmPelsWidth && m.dmPelsHeight == dm.dmPelsHeight)
                               .Select(m => m.dmDisplayFrequency).Distinct().OrderByDescending(r => r).ToList();
                return (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency, modes, rates);
            }

            public static List<(int W, int H, int Hz)> Modes()
            {
                string? device = DeviceName(IntPtr.Zero);
                var modes = new List<(int W, int H, int Hz)>();
                for (int i = 0; ; i++)
                {
                    var m = NewMode();
                    if (!EnumDisplaySettings(device, i, ref m)) break;
                    if (m.dmBitsPerPel == 32 && m.dmPelsWidth >= 800 && m.dmPelsHeight > 0 && m.dmDisplayFrequency > 0)
                        modes.Add((m.dmPelsWidth, m.dmPelsHeight, m.dmDisplayFrequency));
                }
                return modes.Distinct().ToList();
            }

            public static int CurrentHz()
            {
                var dm = NewMode();
                return EnumDisplaySettings(null, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) && dm.dmPelsHeight > 0 ? dm.dmDisplayFrequency : 0;
            }

            /// <summary>
            /// The mode Windows keeps in the registry for the main display, on a living-room PC the one Scarlett is on (the
            /// current one where that can't be read); zeros when neither can.
            /// </summary>
            public static (int W, int H, int Hz) Saved()
            {
                string? device = DeviceName(IntPtr.Zero);
                var dm = NewMode();
                if (EnumDisplaySettings(device, -2 /* ENUM_REGISTRY_SETTINGS */, ref dm) && dm.dmPelsHeight > 0) return (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency);
                dm = NewMode();
                return EnumDisplaySettings(device, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) && dm.dmPelsHeight > 0 ? (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency) : (0, 0, 0);
            }

            /// <summary>Change resolution and/or refresh rate (0 keeps the current value). Returns an error or null.</summary>
            public static string? Set(int w, int h, int hz)
            {
                // A living-room PC's menu goes through Preview so an unconfirmed mode reverts; this is for a game preset's
                // mode there, one the player confirmed on the display Scarlett is on (DeviceName: null on a handheld).
                string? device = DeviceName(IntPtr.Zero);
                var dm = NewMode();
                if (!EnumDisplaySettings(device, -1, ref dm)) return "Couldn’t read the current display mode";
                int result = ChangeMode(device, ref dm, w, h, hz, 0x01 /* CDS_UPDATEREGISTRY */);
                return result == 0 ? null : $"The display didn't accept {w}x{h} @ {hz} Hz ({result})";
            }

            public static string? Preview(IntPtr window, int w, int h, int hz, out Func<bool, string?>? finish)
            {
                finish = null;
                string? device = DeviceName(window);
                if (device == null) return "The game’s display is unavailable";
                var previous = NewMode();
                if (!EnumDisplaySettings(device, -1, ref previous)) return "Couldn’t read the current display mode";
                previous.dmFields = 0x80000 | 0x100000 | 0x400000;
                var mode = previous;
                int result = ChangeMode(device, ref mode, w, h, hz, 0); // temporary until the player confirms
                if (result != 0) return $"The display didn't accept {w}x{h} @ {hz} Hz ({result})";
                var actual = NewMode();
                if (!EnumDisplaySettings(device, -1, ref actual))
                {
                    ApplyMode(device, ref previous, 0);
                    return "Couldn’t read the new display mode";
                }
                actual.dmFields = previous.dmFields;
                finish = keep =>
                {
                    var current = NewMode();
                    if (!EnumDisplaySettings(device, -1, ref current)
                        || current.dmPelsWidth != actual.dmPelsWidth || current.dmPelsHeight != actual.dmPelsHeight
                        || current.dmDisplayFrequency != actual.dmDisplayFrequency) return null;
                    if (keep && ApplyMode(device, ref actual, 0x01 /* CDS_UPDATEREGISTRY */) == 0) return null;
                    int restore = ApplyMode(device, ref previous, 0);
                    if (restore != 0) return $"Couldn’t restore the previous display mode ({restore})";
                    return keep ? "The display mode could not be saved" : null;
                };
                return null;
            }

            private static int ChangeMode(string? device, ref DEVMODE dm, int w, int h, int hz, uint flags)
            {
                if (w > 0 && h > 0) { dm.dmPelsWidth = w; dm.dmPelsHeight = h; }
                if (hz > 0) dm.dmDisplayFrequency = hz;
                dm.dmFields = 0x80000 | 0x100000 | 0x400000; // width, height, frequency
                int r = ApplyMode(device, ref dm, flags);
                if (r != 0 && hz > 0 && w > 0)
                {
                    // That rate isn't available at the new resolution: keep the resolution, let Windows pick the rate.
                    dm.dmFields = 0x80000 | 0x100000;
                    r = ApplyMode(device, ref dm, flags);
                }
                return r;
            }

            private static int ApplyMode(string? device, ref DEVMODE mode, uint flags)
            {
                int result = ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, 0x02 /* CDS_TEST */, IntPtr.Zero);
                return result == 0 ? ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, (int)flags, IntPtr.Zero) : result;
            }

            private static string? DeviceName(IntPtr window)
            {
                if (!DeviceProfile.IsLivingRoom) return null;
                if (window == IntPtr.Zero) window = App.MainHwnd;
                if (window == IntPtr.Zero || !IsWindow(window)) return null;
                var monitor = MonitorFromWindow(window, 2 /* MONITOR_DEFAULTTONEAREST */);
                var info = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>() };
                return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) ? info.DeviceName : null;
            }

            private static DEVMODE NewMode() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct MONITORINFOEX
            {
                public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct DEVMODE
            {
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
                public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
                public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
                public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
                public short dmLogPixels;
                public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
                public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
            }
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE dm);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string? device, ref DEVMODE dm, IntPtr hwnd, int flags, IntPtr param);
            [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
            [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
        }

        // ── Keys (Game Bar capture shortcuts, Discord's keybinds: DiscordClient.Press) ──

        internal static class Keys
        {
            public const ushort Win = 0x5B, Alt = 0x12, PrintScreen = 0x2C;

            public static void Send(params ushort[] keys)
            {
                var inputs = new List<INPUT>();
                foreach (var k in keys) inputs.Add(Key(k, false));
                foreach (var k in keys.Reverse()) inputs.Add(Key(k, true));
                SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
            }

            /// <summary>
            /// Press and let go of <paramref name="vk"/> as a keyboard's own key does, carrying its scan code as well
            /// (Send leaves it 0). False when Windows took neither (SendInput's count; a press into a program running as
            /// administrator is dropped without this saying so).
            /// </summary>
            public static bool SendWithScanCode(ushort vk, ushort scan)
            {
                var inputs = new[]
                {
                    new INPUT { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan } } },
                    new INPUT { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = 0x0002 } } },
                };
                return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
            }

            private static INPUT Key(ushort vk, bool up) => new()
            {
                type = 1,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? 0x0002u : 0) | (vk == Win || vk == PrintScreen ? 0x0001u : 0) } },
            };

            [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion U; }
            [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public MOUSEINPUT mi; }
            [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
            [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
            [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        }

        // ── Volume (Core Audio) ─────────────────────────────────────────

        private static class Audio
        {
            [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }

            [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceEnumerator
            {
                int NotImpl1();
                [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            }

            [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDevice
            {
                [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            }

            [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioEndpointVolume
            {
                int RegisterControlChangeNotify(IntPtr n);
                int UnregisterControlChangeNotify(IntPtr n);
                int GetChannelCount(out int c);
                int SetMasterVolumeLevel(float db, ref Guid ctx);
                int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
                int GetMasterVolumeLevel(out float db);
                int GetMasterVolumeLevelScalar(out float level);
                int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
                int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
                int GetChannelVolumeLevel(uint ch, out float db);
                int GetChannelVolumeLevelScalar(uint ch, out float level);
                int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
                int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
            }

            /// <summary>
            /// The default device's volume control: the one that plays, or with <paramref name="capture"/> the one that
            /// records (Windows' default device, as Settings → Sound shows it; not the default communications device,
            /// where the player has set another). Null while there is none.
            /// </summary>
            private static IAudioEndpointVolume? Endpoint(bool capture = false)
            {
                try
                {
                    var e = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                    if (e.GetDefaultAudioEndpoint(capture ? 1 /* capture */ : 0 /* render */, 1 /* multimedia */, out var dev) != 0) return null;
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    return dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) == 0 ? o as IAudioEndpointVolume : null;
                }
                catch { return null; }
            }

            public static float? GetVolume() => Endpoint() is IAudioEndpointVolume v && v.GetMasterVolumeLevelScalar(out var l) == 0 ? l : null;
            public static bool? GetMute() => Endpoint() is IAudioEndpointVolume v && v.GetMute(out var m) == 0 ? m : null;
            public static void SetVolume(float level) { var g = Guid.Empty; Endpoint()?.SetMasterVolumeLevelScalar(level, ref g); }
            public static void SetMute(bool mute) { var g = Guid.Empty; Endpoint()?.SetMute(mute, ref g); }
            /// <summary>
            /// Whether the default recording device is muted; null while there is no recording device, or it can't be read
            /// (a headset on its way out): the state it is part of is still built.
            /// </summary>
            public static bool? GetMicMute()
            {
                try { return Endpoint(capture: true) is IAudioEndpointVolume v && v.GetMute(out var m) == 0 ? m : null; }
                catch { return null; }
            }
            public static void SetMicMute(bool mute) { var g = Guid.Empty; Endpoint(capture: true)?.SetMute(mute, ref g); }
        }
    }
}
