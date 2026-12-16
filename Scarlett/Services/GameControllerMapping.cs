using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    internal sealed class GameControllerMapping : IDisposable
    {
        internal static readonly (GamepadInputId Id, string Label, uint Mask)[] Buttons =
        {
            (GamepadInputId.A, "A", 0x1000), (GamepadInputId.B, "B", 0x2000),
            (GamepadInputId.X, "X", 0x4000), (GamepadInputId.Y, "Y", 0x8000),
            (GamepadInputId.LB, "LB", 0x0100), (GamepadInputId.RB, "RB", 0x0200),
            (GamepadInputId.LT, "LT", 1 << 16), (GamepadInputId.RT, "RT", 1 << 17),
            (GamepadInputId.LS, "Left stick click", 0x0040), (GamepadInputId.RS, "Right stick click", 0x0080),
            (GamepadInputId.DPadUp, "D-pad up", 0x0001), (GamepadInputId.DPadDown, "D-pad down", 0x0002),
            (GamepadInputId.DPadLeft, "D-pad left", 0x0004), (GamepadInputId.DPadRight, "D-pad right", 0x0008),
            (GamepadInputId.BackLeft, "Left back button", 0), (GamepadInputId.BackRight, "Right back button", 0),
        };

        // The chip mapping protocol (from the Linux hid-asus Ally driver, written first for the original Ally) on the
        // Ally X and Xbox Allys' controller (0B05:1B4C) and the original ROG Ally's (0B05:1ABE). Not the X20: Scarlett
        // doesn't open its controller (see ControllerFeel.Supports).
        internal static bool HardwareRemappingAvailable => AllyModel.Current?.BoardPrefix is "RC71L" or "RC72L" or "RC73X" or "RC73Y";

        /// <summary>
        /// A button's name for people. The letters and letters-plus-number names (A, LB, LT) read the same everywhere;
        /// the ones that are words go through the resources, so they can be translated.
        /// </summary>
        internal static string LabelOf(GamepadInputId id) => id switch
        {
            GamepadInputId.LS => L10n.Get("LeftStickClick"),
            GamepadInputId.RS => L10n.Get("RightStickClick"),
            GamepadInputId.DPadUp => L10n.Get("DPadUp"),
            GamepadInputId.DPadDown => L10n.Get("DPadDown"),
            GamepadInputId.DPadLeft => L10n.Get("DPadLeft"),
            GamepadInputId.DPadRight => L10n.Get("DPadRight"),
            GamepadInputId.BackLeft => L10n.Get("LeftBackButton"),
            GamepadInputId.BackRight => L10n.Get("RightBackButton"),
            _ => Buttons.First(b => b.Id == id).Label,
        };

        /// <summary>The controller output a button produces in a map (game = null: the default map). Missing = itself.</summary>
        internal static GamepadInputId OutputOf(Game? game, GamepadInputId id, bool inherit = true)
        {
            var self = AllyController.IsBackButton(id) ? GamepadInputId.Nothing : id;
            if (!HardwareRemappingAvailable) return self;
            var settings = SettingsStore.Data;
            if (game != null && settings.GamePadRemaps.TryGetValue(game.Key, out var own) && own.TryGetValue(id, out var o)) return o;
            if ((game == null || inherit) && settings.DefaultPadRemap.TryGetValue(id, out var d)) return d;
            return self;
        }

        /// <summary>On supported controllers, the chip is queried before trigger ranges are written.</summary>
        internal static bool TriggerRangesAvailable => HardwareRemappingAvailable;

        /// <summary>A map's trigger ranges (game = null: the default). A game without its own uses the default when inherit is set.</summary>
        internal static TriggerRange? TriggersOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameTriggers.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultTriggers : null;
        }

        /// <summary>Stick dead zones and vibration strength: on the Allys whose chip takes them (see ControllerFeel.Supports).</summary>
        internal static bool ControllerFeelAvailable => ControllerFeel.Supports(AllyModel.Current?.BoardPrefix);

        /// <summary>A map's stick dead zones as stored (game = null: the default). A game without its own uses the default when inherit is set.</summary>
        internal static StickDeadZones? DeadZonesOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameDeadZones.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultDeadZones : null;
        }

        /// <summary>A map's vibration strength as stored, by the same rule as <see cref="DeadZonesOf"/>.</summary>
        internal static int? VibrationOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameVibration.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultVibration : null;
        }

        /// <summary>
        /// What to write to the chip for a map: nothing on other hardware, while the app in control has the mapping (the
        /// same rule as the buttons), or before either setting was ever changed here.
        /// </summary>
        private static ChipFeel? FeelFor(Game? map)
        {
            if (!ControllerFeelAvailable || PowerService.ThirdPartyHasButtons) return null;
            var settings = SettingsStore.Data;
            var zones = ControllerFeel.DeadZonesFor(map != null && settings.GameDeadZones.TryGetValue(map.Key, out var z) ? z : null,
                settings.DefaultDeadZones, settings.GameDeadZones.Count > 0);
            var strength = ControllerFeel.VibrationFor(map != null && settings.GameVibration.TryGetValue(map.Key, out var v) ? v : (int?)null,
                settings.DefaultVibration, settings.GameVibration.Count > 0);
            if (zones == null && strength == null) return null;
            return new ChipFeel(zones, strength, ControllerFeel.SetsTriggerMotors(AllyModel.Current?.BoardPrefix));
        }

        /// <summary>The vibration strength for a map by <see cref="FeelFor"/>'s rule (null: never set, the device's own).</summary>
        private static int? VibrationFor(Game? map)
        {
            var settings = SettingsStore.Data;
            return ControllerFeel.VibrationFor(map != null && settings.GameVibration.TryGetValue(map.Key, out var v) ? v : (int?)null,
                settings.DefaultVibration, settings.GameVibration.Count > 0);
        }

        private static int _feelPreview;

        /// <summary>
        /// While the stick and vibration settings are on screen: the chip carries the map being edited (ControllerMap.PadMap)
        /// rather than the one in front, so a game's dead zones show on the stick picture and its vibration is felt. Calls
        /// nest; the last one off puts the context's own values back.
        /// </summary>
        internal static void PreviewFeel(bool on)
        {
            _feelPreview = Math.Max(0, _feelPreview + (on ? 1 : -1));
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
        }

        /// <summary>The keyboard key a button types in a map (0 = none).</summary>
        internal static int KeyOf(Game? game, GamepadInputId id)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameControllerMaps.TryGetValue(game.Key, out var own) && own.TryGetValue(id, out var k)) return k;
            return settings.DefaultControllerMap.GetValueOrDefault(id);
        }

        /// <summary>
        /// The secondary functions in effect in a map (game = null: the Global map's): a game's own over the Global map's
        /// per button, a game's own nothing leaving the button out (SecondaryLayer.InEffect).
        /// </summary>
        internal static Dictionary<GamepadInputId, SecondaryFunction> SecondariesOf(Game? game)
        {
            var settings = SettingsStore.Data;
            return SecondaryLayer.InEffect(settings.SecondaryFunctions,
                game != null && settings.GameSecondaryFunctions.TryGetValue(game.Key, out var own) ? own : null);
        }

        private static GameControllerMapping? _instance;
        private static int _rawTriggers;

        /// <summary>
        /// While the trigger settings are on screen: the chip reports the triggers' whole travel (no actuation point), so
        /// the meter shows how far you really pull. Calls nest; the last one off puts the actuation points back.
        /// </summary>
        internal static void ShowRawTriggers(bool on)
        {
            _rawTriggers = Math.Max(0, _rawTriggers + (on ? 1 : -1));
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
        }

        /// <summary>The controller was reconnected (see <see cref="AllyController.Reconnect"/>): write the chip's mapping again, and the lighting.</summary>
        internal static void Rewrite()
        {
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
            AllyLighting.Reapply("controller reset");
        }

        /// <summary>
        /// A safe start was lifted (SafeStart; UI thread): the chip is written for the window in front now, as at start,
        /// rather than at the next change of context or the next upkeep.
        /// </summary>
        internal static void WriteAfterSafeStart() => _instance?.RefreshContext(force: true);

        private Game? _chipGame;
        private bool _chipInGame;
        /// <summary>The chip was last written with the back paddles typing for desktop controls (see <see cref="DesktopPaddle"/>).</summary>
        private bool _chipDesktop;

        /// <summary>Desktop controls are on for the app in front (DesktopControlsService says so). UI thread.</summary>
        private static bool _desktop;

        /// <summary>
        /// Desktop controls switched on or off. While they are on, the back paddles type their stand-in keys for
        /// DesktopControlsService, which presses each paddle's Desktop map function (see <see cref="DesktopPaddle"/>),
        /// and this class types nothing of its own for them. That holds in a game they were turned on for too: the chip
        /// is then written as outside games, not with the game's map (see <see cref="RefreshContext(bool)"/>). Off puts
        /// everything back as it was. UI thread.
        /// </summary>
        internal static void SetDesktop(bool on)
        {
            if (_desktop == on) return;
            _desktop = on;
            _instance?.RefreshContext(force: true);
        }

        /// <summary>
        /// What the chip sends for a back paddle while desktop controls are on: its stand-in key when its Desktop map
        /// function does something (DesktopControlsService watches the key and presses the function), nothing otherwise.
        /// Secondary-function paddles are left out by the caller: they keep their stand-in key everywhere.
        /// </summary>
        private static AllyController.Output DesktopPaddle(GamepadInputId id) =>
            DesktopMap.KindOf(DesktopMap.Get(SettingsStore.Data.DesktopControls ?? new DesktopControlsSettings(), id)) != DesktopFunctionKind.Nothing
                ? new AllyController.Output(GamepadInputId.Nothing, SentinelOf(id))
                : new AllyController.Output(GamepadInputId.Nothing, 0);
        private DateTime _chipAt, _lastTick;

        /// <summary>
        /// Write the controller chip's mapping: a game's (or the default) map while a game is in front; outside games
        /// every button is itself except the back buttons, which keep the default map's setting. A back paddle set to
        /// Secondary function types only its stand-in key, everywhere.
        /// </summary>
        private void ApplyChip(Game? game, bool inGame, bool force = false)
        {
            // A safe start (SafeStart): the chip keeps what the run before wrote. Nothing is recorded as written either,
            // so the paddles' keep-back (which needs it) stays off; the write at exit is skipped too (RestoreChipForExit).
            if (_exited || SafeStart.Active) return;
            if (!force && inGame == _chipInGame && game?.Key == _chipGame?.Key) return;
            _chipGame = game; _chipInGame = inGame; _chipAt = DateTime.UtcNow;
            // Triggers: the game's own (or the default) while it's in front; the default everywhere else.
            var triggers = !TriggerRangesAvailable ? null
                : _rawTriggers > 0 ? new TriggerRange()
                : (TriggersOf(inGame ? game : null) ?? new TriggerRange()).Copy();
            // Dead zones and vibration: like the triggers, or the map being edited while its settings are on screen.
            var feel = FeelFor(_feelPreview > 0 ? ControllerMap.PadMap : inGame ? game : null);
            // A controller that takes vibration strength alone (the Legion Go's): the same values and context, through the
            // device's own capability, which writes only values picked on that device, and only when they change.
            if (Devices.Handheld.Current.ControllerConfig?.Vibration is { } vibration)
                vibration.Apply(VibrationFor(_feelPreview > 0 ? ControllerMap.PadMap : inGame ? game : null));
            // A third-party app in control (G-Helper, Handheld Companion) writes its own button mapping: only the trigger
            // ranges are Scarlett's then (PowerService.ThirdPartyHasButtons). Rewritten when that ends.
            if (!HardwareRemappingAvailable || PowerService.ThirdPartyHasButtons)
            {
                if (HardwareRemappingAvailable)
                    LogOnce(ref _paddleLog, "[Keys] another app is in control of the controller: the paddles aren't written, so "
                        + "secondary functions and paddle keys can't work while it runs");
                if (triggers != null || feel != null)
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { AllyController.Apply(null, triggers, force, feel); }
                        catch (Exception ex) { DebugLogger.Log("[Ally] trigger ranges failed: " + ex.Message); }
                    });
                _chipOutputs = null;
                EndSilence();
                return;
            }
            bool desktop = _desktop && !inGame;
            _chipDesktop = desktop;
            var snapshot = AllyController.Remappable.Concat(new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight }).Distinct()
                .ToDictionary(id => id, id =>
                {
                    if (!inGame && !AllyController.IsBackButton(id)) return new AllyController.Output(id, 0);
                    if (IsSecondaryPaddle(id)) return new AllyController.Output(GamepadInputId.Nothing, SentinelOf(id));
                    if (desktop) return DesktopPaddle(id);
                    var map = inGame ? game : null;
                    return new AllyController.Output(OutputOf(map, id), AllyController.IsBackButton(id) ? ChipKey(map, id) : 0);
                });
            LogOnce(ref _paddleLog, $"[Keys] paddles written: left {PaddleText(snapshot[GamepadInputId.BackLeft])}, "
                + $"right {PaddleText(snapshot[GamepadInputId.BackRight])}");
            _chipOutputs = snapshot;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { AllyController.Apply(id => snapshot[id], triggers, force, feel); }
                catch (Exception ex) { DebugLogger.Log("[Ally] mapping failed: " + ex.Message); }
            });
            // A hold in progress ends with the context: the buttons are written as this map has them (above), and the
            // next poll starts keeping them back again if the paddle is still held.
            EndSilence();
            _silenceAsked = false;
        }

        // ------------------------------------------------------------------ keeping a button's own press back (SecondarySilence)

        /// <summary>What ApplyChip last wrote to the chip for each button (null: Scarlett isn't writing it). Read by the silence writer.</summary>
        private volatile IReadOnlyDictionary<GamepadInputId, AllyController.Output>? _chipOutputs;
        /// <summary>The buttons kept back while the paddle is held in the map in front, and their stand-in keys.</summary>
        private volatile IReadOnlyDictionary<GamepadInputId, ushort> _silencePlan = new Dictionary<GamepadInputId, ushort>();
        /// <summary>The chip should have the buttons kept back (UI thread writes; the silence writer reads).</summary>
        private volatile bool _silenceWanted;
        /// <summary>What the silence writer last wrote: the buttons kept back, or the map.</summary>
        private volatile bool _silenceWritten;
        /// <summary>The silence writer is running (1), so a change is picked up by it rather than starting another.</summary>
        private int _silenceWriter;
        /// <summary>SecondaryKeyHook's token for the hold in progress (or the last one), ended once the chip has its map back.</summary>
        private volatile int _silenceToken;
        /// <summary>Whether the buttons can be kept back was asked for this press of the paddle (once per press: see UpdateSilence).</summary>
        private bool _silenceAsked;
        private string? _silenceBlockedLog;
        private int _silenceLogs;
        private const int SilenceLogBudget = 12;

        /// <summary>
        /// Keep the buttons back while a Secondary-function paddle is held, and give them back when it is let go (see
        /// <see cref="SecondarySilence"/>). UI thread, on every poll.
        /// </summary>
        private void UpdateSilence(bool layerHeld)
        {
            if (!layerHeld) _silenceAsked = false;
            if (layerHeld && !_silenceWanted && !_silenceAsked)
            {
                _silenceAsked = true;
                var plan = _silencePlan;
                // Asked once per press of the paddle: the frozen-game check looks at the frozen processes.
                string? blocked = SecondarySilence.Blocked(SettingsStore.Data.SecondaryHidesOwnPress, plan.Count, _chipOutputs != null,
                    SecondaryKeyHook.Ready, QuickResume.HasSuspendedGames);
                if (blocked != null)
                {
                    if (_silenceBlockedLog != blocked && plan.Count > 0)
                        DebugLogger.Log($"[Keys] the buttons' own presses still reach the game while the paddle is held: {blocked}");
                    _silenceBlockedLog = blocked;
                    _silenceWanted = false;
                    return;
                }
                _silenceBlockedLog = null;
                _silenceToken = SecondaryKeyHook.Use(plan.Values);
                _silenceWanted = true;
                WriteSilence();
            }
            else if (!layerHeld && _silenceWanted) EndSilence();
        }

        /// <summary>Give the buttons back to the map, if they are kept back. The hook keeps taking their keys until the chip has the map again.</summary>
        private void EndSilence()
        {
            if (!_silenceWanted && !_silenceWritten) return;
            _silenceWanted = false;
            WriteSilence();
        }

        /// <summary>
        /// Bring the chip to what <see cref="_silenceWanted"/> says, off the UI thread, one write at a time: a change
        /// made while a write is under way is picked up when it ends, so the last one wins and the map always comes back.
        /// Only the pairs that differ from what the chip has are written (AllyController.Apply).
        /// </summary>
        private void WriteSilence()
        {
            if (Interlocked.Exchange(ref _silenceWriter, 1) == 1) return;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                while (true)
                {
                    bool want = _silenceWanted;
                    int token = _silenceToken;
                    var normal = _chipOutputs;
                    try
                    {
                        if (normal != null)
                        {
                            var outputs = want ? SecondarySilence.Outputs(normal, _silencePlan, key => new AllyController.Output(GamepadInputId.Nothing, key)) : normal.ToDictionary(e => e.Key, e => e.Value);
                            var watch = System.Diagnostics.Stopwatch.StartNew();
                            bool ok = AllyController.Apply(id => outputs.TryGetValue(id, out var o) ? o : new AllyController.Output(id, 0));
                            if (_silenceLogs < SilenceLogBudget)
                            {
                                _silenceLogs++;
                                DebugLogger.Log(want
                                    ? $"[Keys] kept back from the game while the paddle is held: {string.Join(", ", _silencePlan.Keys)} ({watch.ElapsedMilliseconds} ms{(ok ? "" : ", NOT WRITTEN")})"
                                    : $"[Keys] the buttons are the map's again ({watch.ElapsedMilliseconds} ms{(ok ? "" : ", NOT WRITTEN")})");
                            }
                        }
                    }
                    catch (Exception ex) { DebugLogger.Log("[Keys] keeping the buttons back failed: " + ex.Message); }
                    _silenceWritten = want && normal != null;
                    // The keys stop being taken only once the chip no longer types them (a press in between would reach the game).
                    if (!want) SecondaryKeyHook.Stop(token);
                    Volatile.Write(ref _silenceWriter, 0);
                    if (_silenceWanted == want || Interlocked.Exchange(ref _silenceWriter, 1) == 1) break;
                }
            });
        }
        // ------------------------------------------------------------------ log
        // What each step of a button key or secondary function did, so a report of "nothing happens" shows which step
        // stopped: what the paddles were written as, which context and bindings are live, the press as each source saw
        // it, and what SendInput took. Repeated states are logged once; presses only up to PressLogBudget per run.

        private static string? _paddleLog, _contextLog;
        private const int PressLogBudget = 400;
        private int _pressLogs;
        private uint _lastPressed;
        private string _lastBacks = "";

        private static void LogOnce(ref string? last, string line)
        {
            if (line == last) return;
            last = line;
            DebugLogger.Log(line);
        }

        private static string PaddleText(AllyController.Output o) =>
            o.Pad != GamepadInputId.Nothing ? o.Pad.ToString()
            : o.Key == 0x7C ? "F13 stand-in" : o.Key == 0x7D ? "F14 stand-in"
            : o.Key != 0 ? $"key 0x{o.Key:X2}" : "nothing";

        private static string KeysText(IReadOnlyList<ushort> keys) => string.Join("+", keys.Select(k => $"0x{k:X2}"));

        /// <summary>A change in the paddles held or in the mapped buttons pressed (others don't matter here).</summary>
        private void LogPress(bool layerHeld, uint xinput, uint raw)
        {
            uint mapped = 0;
            foreach (var mask in _bindings.Keys) mapped |= mask;
            foreach (var chord in _chords) mapped |= chord.Mask;
            uint pressed = (xinput | raw) & mapped;
            var backs = _backsDown.Count == 0 ? "none" : string.Join(",", _backsDown);
            if (pressed == _lastPressed && backs == _lastBacks) return;
            _lastPressed = pressed; _lastBacks = backs;
            if (_pressLogs >= PressLogBudget) return;
            if (++_pressLogs == PressLogBudget) DebugLogger.Log("[Keys] press log limit reached for this run");
            DebugLogger.Log($"[Keys] mapped buttons 0x{pressed:X5} (XInput saw 0x{xinput & mapped:X5}, raw reports 0x{raw & mapped:X5}), "
                + $"paddles held: {backs}, layer {(layerHeld ? "held" : "off")}");
        }

        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _timer, _maintenance;
        private readonly Func<bool> _menuOpen;
        /// <summary>Keys Scarlett holds down, in the order they were pressed (released in reverse).</summary>
        private readonly List<ushort> _held = new();
        private readonly List<ushort> _desired = new();
        /// <summary>XInput button mask → the keys it presses (modifiers first).</summary>
        private readonly Dictionary<uint, IReadOnlyList<ushort>> _bindings = new();
        /// <summary>A back button whose chip types a stand-in key → the keys Scarlett presses while it's down.</summary>
        private readonly Dictionary<GamepadInputId, IReadOnlyList<ushort>> _sentinels = new();
        /// <summary>Secondary functions: hold a Secondary-function paddle, press another button (see <see cref="SecondaryLayer"/>).</summary>
        private readonly List<SecondaryLayer.Chord> _chords = new();
        private readonly HashSet<GamepadInputId> _backsDown = new();
        /// <summary>XInput masks whose secondary Windows action already ran during this press.</summary>
        private uint _actionsFired;
        private int _pid;
        private bool _ready, _exited;

        /// <summary>
        /// A secondary function's Windows action (a HoldShortcuts action id) should run now. Raised on the UI thread;
        /// MainWindow runs it the way a hold shortcut runs.
        /// </summary>
        internal static event Action<string>? ActionRequested;

        public GameControllerMapping(DispatcherQueue dispatcher, Func<bool> menuOpen)
        {
            _menuOpen = menuOpen;
            _dispatcher = dispatcher;
            _instance = this;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += (_, _) => PollMappings();
            _maintenance = dispatcher.CreateTimer();
            _maintenance.Interval = TimeSpan.FromSeconds(2);
            _maintenance.Tick += (_, _) => Maintain();
            var data = SettingsStore.Data;
            if (!data.BackButtonsSeeded)
            {
                data.DefaultPadRemap.TryAdd(GamepadInputId.BackLeft, GamepadInputId.DPadLeft);
                data.DefaultPadRemap.TryAdd(GamepadInputId.BackRight, GamepadInputId.DPadRight);
                data.BackButtonsSeeded = true;
                SettingsStore.Save();
            }
            SettingsStore.Changed += Reload;
            ForegroundMonitor.Changed += RefreshContext;
            Reload();
            _lastTick = DateTime.UtcNow;
            _maintenance.Start();
        }

        internal static void MenuContextChanged()
        {
            _instance?.RefreshContext();
            GyroAimService.MenuContextChanged();
            DesktopControlsService.MenuContextChanged();
        }

        private void Reload()
        {
            if (_dispatcher.HasThreadAccess) RefreshContext(force: true);
            else _dispatcher.TryEnqueue(() => { if (_instance == this) RefreshContext(force: true); });
        }

        private void Maintain()
        {
            var now = DateTime.UtcNow;
            // A gap in the upkeep is a wake: the chip may have come up again in its own mode (AllyChipWrites).
            if (HardwareRemappingAvailable && now - _lastTick > TimeSpan.FromSeconds(5)) AllyController.ForgetMode();
            if (TriggerRangesAvailable && (now - _lastTick > TimeSpan.FromSeconds(5) || now - _chipAt > TimeSpan.FromMinutes(2)))
                RefreshContext(force: true);
            else if (_chipGame == null && _pid > 4 && _pid != Environment.ProcessId)
                RefreshContext(); // the foreground game may have appeared in the library since the last lookup
            _lastTick = now;
        }

        private int ContextPid => _menuOpen() ? Environment.ProcessId : GameSession.ForegroundProcessId;
        private void RefreshContext() => RefreshContext(force: false);

        private void RefreshContext(bool force)
        {
            int pid = ContextPid;
            // Desktop controls on (outside games, or in a game they were turned on for): the controller is mouse and
            // keyboard there, so the chip and the keys are as outside games, not the game's own map.
            var game = _desktop ? null : PowerService.GameForForegroundProcess(pid);
            if (!force && pid == _pid && game?.Key == _chipGame?.Key) return;
            // Outside games the bindings don't depend on which window is in front: moving between the desktop, Scarlett
            // and other apps keeps the back buttons' keys held rather than cutting a combination short.
            if (!force && game == null && _chipGame == null && !_chipInGame && _pid != 0) { _pid = pid; return; }

            Release();
            _pid = pid;
            if (pid != Environment.ProcessId) { _rawTriggers = 0; _feelPreview = 0; }
            ApplyChip(game, game != null, force);
            _bindings.Clear();
            _sentinels.Clear();
            _chords.Clear();
            // With desktop controls on, the paddles are DesktopControlsService's (see SetDesktop): the default map's key
            // for them isn't typed as well.
            bool desktop = _desktop && game == null && HardwareRemappingAvailable && !PowerService.ThirdPartyHasButtons;
            // Outside games the chip keeps the default map's back buttons (see ApplyChip), so their stand-in keys follow it.
            foreach (var (button, _, _) in Buttons)
            {
                // A Secondary-function paddle only switches the layer: its own button and key wait until the role is removed.
                if (IsSecondaryPaddle(button)) continue;
                if (desktop && AllyController.IsBackButton(button)) continue;
                int key = KeyOf(game, button);
                if (key <= 0) continue;
                var output = OutputOf(game, button);
                if (output == GamepadInputId.Nothing)
                {
                    // A back button that sends no controller button has the chip type its key, or a stand-in key that
                    // Scarlett turns into the combination (in games and everywhere else).
                    if (UsesSentinel(game, button)) _sentinels[button] = KeyCombo.Keys(key);
                    continue;
                }
                // Keys alongside controller buttons are typed only while a game is in front.
                if (game == null) continue;
                uint mask = Buttons.FirstOrDefault(b => b.Id == output).Mask;
                if (mask != 0) _bindings[mask] = KeyCombo.Keys(key);
            }
            // Secondary functions follow the map in front, as the primaries do: a game's own over the Global map's while
            // it is in front, the Global map's everywhere else. They do nothing while no paddle has the role. The button
            // is seen on the controller as what the chip sends for it: the game's map while a game is in front, the
            // button itself everywhere else.
            if (SecondaryLayerActive)
                _chords.AddRange(SecondaryLayer.Build(SecondariesOf(game),
                    other => Buttons.FirstOrDefault(b => b.Id == (game != null ? OutputOf(game, other) : other)).Mask));
            // The buttons to keep back while the paddle is held (only where Scarlett writes the chip), and the hook that
            // takes their stand-in keys, set while there are any.
            _silencePlan = HardwareRemappingAvailable && !PowerService.ThirdPartyHasButtons && SettingsStore.Data.SecondaryHidesOwnPress
                ? SecondarySilence.Plan(_chords, AllyController.Remappable) : new Dictionary<GamepadInputId, ushort>();
            SecondaryKeyHook.Arm(_silencePlan.Count > 0);
            // XInput gave Scarlett nothing on the Ally, with a game in front and with Scarlett itself in front: the
            // controller's raw reports reach Scarlett either way (BackgroundGamepad, as gyro aim and desktop controls).
            BackgroundGamepad.SetMappingActive(_bindings.Count > 0 || _chords.Count > 0);
            LogOnce(ref _contextLog, $"[Keys] {(game != null ? "game " + game.Name : pid == Environment.ProcessId ? "Scarlett" : "outside games")}: "
                + $"{_bindings.Count} button keys, {_sentinels.Count} paddle keys, {_chords.Count} secondary functions"
                + (SecondaryLayerActive ? "" : " (no paddle or back button set to Secondary function)")
                + string.Concat(_chords.Select(c => $"; {c.Button} → {(c.Action ?? KeysText(c.Keys))}")));
            if (_bindings.Count == 0 && _sentinels.Count == 0 && _chords.Count == 0) _timer.Stop();
            else if (!_timer.IsRunning) _timer.Start();
        }

        /// <summary>
        /// The chip can type only one key, and only the ones in its table: a back button sending a combination (or a key
        /// the chip can't type) has it type F13 (left) or F14 (right) instead, which Scarlett watches for. A paddle set to
        /// Secondary function always does.
        /// </summary>
        private static bool UsesSentinel(Game? map, GamepadInputId id)
        {
            if (IsSecondaryPaddle(id)) return true;
            if (!HardwareRemappingAvailable || !AllyController.IsBackButton(id) || OutputOf(map, id) != GamepadInputId.Nothing) return false;
            int key = KeyOf(map, id);
            return key > 0 && (KeyCombo.IsCombo(key) || !AllyController.CanType(key));
        }

        private static readonly GamepadInputId[] BackButtons = { GamepadInputId.BackLeft, GamepadInputId.BackRight };

        internal static int SentinelOf(GamepadInputId id) => id == GamepadInputId.BackLeft ? 0x7C : 0x7D;

        /// <summary>
        /// Whether a back button is held: the only sign of it is the stand-in key the chip types (the back buttons report
        /// nothing Scarlett can read otherwise), so this works only while it uses one (<see cref="UsesSentinel"/>).
        /// </summary>
        internal static bool BackDown(GamepadInputId id) => (GetAsyncKeyState(SentinelOf(id)) & 0x8000) != 0;

        /// <summary>
        /// Whether a back paddle is set to Secondary function (global), on hardware where Scarlett writes the chip. It
        /// then sends nothing by itself, only its stand-in key, and its own primary waits until the role is removed.
        /// </summary>
        internal static bool IsSecondaryPaddle(GamepadInputId id) =>
            HardwareRemappingAvailable && SecondaryLayer.IsPaddle(id) && SettingsStore.Data.SecondaryPaddles.Contains(id);

        /// <summary>
        /// Whether the secondary layer is on: this hardware has it and at least one paddle is set to Secondary function,
        /// or, on a device whose own back buttons hold the layer (<see cref="DeviceLayerAvailable"/>), at least one of
        /// those has the role.
        /// </summary>
        internal static bool SecondaryLayerActive =>
            (HardwareRemappingAvailable && SecondaryLayer.HasPaddle(SettingsStore.Data.SecondaryPaddles)) || DeviceLayerActive;

        /// <summary>
        /// Whether a Secondary-function paddle is held right now, asked at the moment a device button's press arrives
        /// (the press is handled in software, so nothing polls for it). The chip types the paddle's stand-in key
        /// everywhere, in and outside games. Where the device's back buttons hold the layer, whether one with the role
        /// is down (AllyButtons reads them).
        /// </summary>
        internal static bool SecondaryLayerHeld =>
            HardwareRemappingAvailable ? SecondaryLayerActive && BackButtons.Any(back => IsSecondaryPaddle(back) && BackDown(back))
            : DeviceLayerActive && AllyButtons.DeviceLayerHeld;

        /// <summary>
        /// The secondary layer is held by the device's own back buttons rather than the chip's paddles: a Legion Go or
        /// Go 2 (DeviceButtons.HasLayerButtons), where Scarlett handles device buttons. Never where the chip has paddles.
        /// The buttons with a secondary function then run it in software beside their own press, which still reaches the
        /// game: nothing sits between the controller and the game.
        /// </summary>
        internal static bool DeviceLayerAvailable =>
            !HardwareRemappingAvailable && ControllerMap.DeviceFamily is { } family && DeviceButtons.HasLayerButtons(family);

        /// <summary>The device's back buttons hold the layer and at least one has the Secondary function role.</summary>
        internal static bool DeviceLayerActive =>
            DeviceLayerAvailable && ControllerMap.DeviceFamily is { } family
            && DeviceButtons.LayerButtonsOn(SettingsStore.Data.DeviceButtons, family).Count > 0;

        /// <summary>
        /// How long after a Secondary-function paddle was let go a device button's click still counts as pressed with it.
        /// The chip reports a device button's click when the button comes up (a hold sends no click at all, so it can't
        /// be when it goes down), and two buttons let go together come up in either order.
        /// </summary>
        internal const int LayerReleaseGraceMs = 200;

        /// <summary>
        /// <see cref="SecondaryLayerHeld"/> for a device button's click, asked as the click arrives (on the button
        /// listener's thread, which also hears the paddles' stand-in keys): a paddle is held, or was let go within
        /// <see cref="LayerReleaseGraceMs"/>.
        /// </summary>
        internal static bool SecondaryLayerHeldForClick =>
            SecondaryLayerActive && BackButtons.Any(back => IsSecondaryPaddle(back)
                && (BackDown(back) || AllyButtons.StandInReleasedWithin((ushort)SentinelOf(back), LayerReleaseGraceMs, Environment.TickCount64)));

        /// <summary>
        /// Whether a back paddle's stand-in key (F13 / F14) is down, whatever the paddle is set to. To Windows that is a
        /// key held on a hardware keyboard: the touch keyboard closes when it is let go (see OnScreenKeyboard).
        /// </summary>
        internal static bool StandInKeyDown => HardwareRemappingAvailable && BackButtons.Any(BackDown);

        /// <summary>The key the chip types for a back button: its own key, or the stand-in for one Scarlett sends.</summary>
        private static int ChipKey(Game? map, GamepadInputId id) => UsesSentinel(map, id) ? SentinelOf(id) : KeyOf(map, id);

        private void PollMappings()
        {
            if (_pid != ContextPid) { RefreshContext(); return; }

            _backsDown.Clear();
            if (_sentinels.Count > 0 || _chords.Count > 0)
                foreach (var back in BackButtons)
                    if (BackDown(back)) _backsDown.Add(back);
            // Either Secondary-function paddle (or both) holds the one shared layer; on a device whose back buttons hold
            // it, any of those with the role (read by AllyButtons as the controller reports them).
            bool layerHeld = _chords.Count > 0 && (HardwareRemappingAvailable ? _backsDown.Any(IsSecondaryPaddle) : AllyButtons.DeviceLayerHeld);
            if (HardwareRemappingAvailable) UpdateSilence(layerHeld);
            uint xinput = 0, raw = 0;
            // XInput where Windows delivers it (on the Ally it gave nothing, even with Scarlett in front), OR-ed with the
            // controller's raw reports, which arrive whatever is in front. A trigger counts past half travel.
            if (_bindings.Count > 0 || layerHeld)
            {
                for (uint slot = 0; slot < 4; slot++)
                    if (XInputGetState(slot, out var state) == 0)
                    {
                        xinput |= state.Buttons;
                        if (state.LeftTrigger > 127) xinput |= 1 << 16;
                        if (state.RightTrigger > 127) xinput |= 1 << 17;
                    }
                var reading = BackgroundGamepad.Current;
                raw = GyroAimService.XInputButtons(reading.Buttons);
                if (reading.LeftTrigger > 0.5) raw |= 1 << 16;
                if (reading.RightTrigger > 0.5) raw |= 1 << 17;
            }
            uint pressed = xinput | raw;
            // Buttons kept back from the game type stand-in keys instead, which the hook takes and reports.
            if (_silenceWanted) pressed |= SecondarySilence.PressedMask(_chords, _silencePlan, SecondaryKeyHook.IsDown);
            LogPress(layerHeld, xinput, raw);

            _desired.Clear();
            _desired.AddRange(SecondaryLayer.Wanted(_bindings, _sentinels, _chords, layerHeld, _backsDown, pressed));
            var actions = SecondaryLayer.ActionsToRun(_chords, layerHeld, pressed, ref _actionsFired);
            if (!_ready)
            {
                // A button held while leaving the editor must be released before it can type into the game.
                _ready = _desired.Count == 0 && (pressed & _actionsFired) == 0;
                return;
            }
            // A key two held bindings share stays down until neither wants it.
            for (int i = _held.Count - 1; i >= 0; i--)
                if (!_desired.Contains(_held[i]))
                {
                    LogSent(_held[i], down: false, GameSession.SetMappedKey(_held[i], down: false));
                    _held.RemoveAt(i);
                }
            foreach (ushort key in _desired)
                if (!_held.Contains(key))
                {
                    LogSent(key, down: true, GameSession.SetMappedKey(key, down: true));
                    _held.Add(key);
                }
            if (actions.Count > 0 && _pressLogs < PressLogBudget)
            {
                _pressLogs++;
                DebugLogger.Log($"[Keys] running {string.Join(", ", actions)}");
            }
            foreach (var action in actions) ActionRequested?.Invoke(action);
        }

        private void LogSent(ushort key, bool down, bool sent)
        {
            if (_pressLogs >= PressLogBudget) return;
            _pressLogs++;
            DebugLogger.Log($"[Keys] key 0x{key:X2} {(down ? "down" : "up")}" + (sent ? "" : " NOT SENT (SendInput took nothing)"));
        }

        private void Release()
        {
            for (int i = _held.Count - 1; i >= 0; i--) GameSession.SetMappedKey(_held[i], down: false);
            _held.Clear();
            _ready = false;
        }

        /// <summary>
        /// Scarlett is closing: a back paddle whose chip types a stand-in key (Secondary function, a combination, or the
        /// paddles while desktop controls were on) would keep typing F13 / F14 with nothing listening, so it goes back to its controller button from the default
        /// map, or a single key the chip can type itself, or nothing. Other buttons are put back to themselves, as
        /// outside games. Written on this thread (a few milliseconds) so it's done before the process ends.
        /// </summary>
        private void RestoreChipForExit()
        {
            if (SafeStart.Active || !HardwareRemappingAvailable || PowerService.ThirdPartyHasButtons
                || (!_chipDesktop && !_silenceWanted && !_silenceWritten && !BackButtons.Any(b => UsesSentinel(null, b)))) return;
            var snapshot = AllyController.Remappable.Concat(BackButtons).Distinct().ToDictionary(id => id, id =>
            {
                if (!AllyController.IsBackButton(id)) return new AllyController.Output(id, 0);
                var output = OutputOf(null, id);
                int key = KeyOf(null, id);
                bool chipTypes = output == GamepadInputId.Nothing && key > 0 && !KeyCombo.IsCombo(key) && AllyController.CanType(key);
                return new AllyController.Output(output, chipTypes ? key : 0);
            });
            try { AllyController.Apply(id => snapshot[id]); }
            catch (Exception ex) { DebugLogger.Log("[Ally] restoring the back buttons failed: " + ex.Message); }
        }

        public void Dispose()
        {
            SettingsStore.Changed -= Reload;
            ForegroundMonitor.Changed -= RefreshContext;
            _maintenance.Stop();
            _timer.Stop();
            BackgroundGamepad.SetMappingActive(false);
            if (_instance == this) _instance = null;
            Release();
            // A keep-back write under way finishes first, so the one below is the chip's last.
            _silenceWanted = false;
            for (int i = 0; i < 50 && Volatile.Read(ref _silenceWriter) != 0; i++) Thread.Sleep(10);
            RestoreChipForExit();
            _exited = true;
            SecondaryKeyHook.Arm(false);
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

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);
    }
}
