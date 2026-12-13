using Microsoft.UI.Dispatching;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// The built-in controls switched off while another controller is connected, so a game that only listens to the
    /// first controller hears that one (Settings → Controller, on by default; the Command Center tile "Built-in controls"
    /// for one connection). Another controller is a gamepad Windows lists that isn't a handheld's own or a virtual one
    /// (<see cref="ExternalControllerRules.IsOtherController"/>); a DualSense isn't one, as Windows doesn't list it as a
    /// gamepad. Nor is a controller Windows lists only as a generic game controller (an 8BitDo pad over Bluetooth in its
    /// plain mode), which most games and Scarlett can't use: the player is told once how to connect it instead. The
    /// switch is the device's own (IControllerPower: the Ally's chip, or only its gamepad with Gamepad only set up; a
    /// Legion Go's gamepad), and while it is off for this the hold (<see cref="ControllerPowerHold"/>) keeps
    /// sleep, Quick Resume and the start-up check from switching it on behind it.
    /// When the last other controller goes, the built-in controls come back on after <see cref="ExternalControllerRules.Debounce"/>
    /// (a Bluetooth blip), and after a wake once the other controller has had <see cref="ExternalControllerRules.WakeGrace"/>
    /// to connect again, whatever else is going on: no one is left without controls. Switching off waits while Scarlett is
    /// in front with a game frozen in Quick Resume (a controller change while a game is frozen can crash it once it runs;
    /// a game frozen in the background while another one is played doesn't hold it back) and while Enhanced
    /// sleep's flow runs. What to do is decided in <see cref="ExternalControllerRules"/>; the switching, which blocks for
    /// up to about 10 s, runs on one worker, one step after another. A switch-off that fails is logged and left on, and
    /// isn't tried again for that connection. A hold left by a run that crashed stays only if another controller is
    /// there at the next start; closing Scarlett switches the built-in controls on. Every step is logged with
    /// [ExternalController].
    /// </summary>
    internal static class ExternalControllerSwitch
    {
        /// <summary>How long the start waits for another controller to show up: Windows lists gamepads a moment after an app starts.</summary>
        private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(3);
        /// <summary>How long closing waits for the built-in controls to come back on.</summary>
        private static readonly TimeSpan ShutDownWait = TimeSpan.FromSeconds(5);
        /// <summary>How often the built-in gamepad is switched off again for one connection when something else switched it on.</summary>
        private const int MaxOffAgain = 3;

        private static readonly object Gate = new();
        private static DispatcherQueue? _ui;
        private static Action<string>? _say;
        // The device's own switch, behind the hold everyone else goes through.
        private static IControllerPower? _power;
        // One step at a time: each evaluation and switch runs after the one before (see Request).
        private static Task _work = Task.CompletedTask;
        private static bool _queued;
        private static Timer? _later;
        private static volatile bool _started, _stopping, _switching, _screenOff, _otherConnected;
        // The gamepads, the setting and Quick Resume are followed (Follow): at start, or once a safe start is lifted. UI thread.
        private static bool _following;
        // For the connection now: the player's choice (true: built-in off), a switch-off that failed, and how often the
        // built-in gamepad came back while held and was switched off again. Under Gate.
        private static bool? _choice;
        private static bool _offFailed;
        private static int _offAgain;
        private static volatile bool _builtInBack;
        // Stopwatch timestamps; 0: not in this run.
        private static long _removedAt, _wokeAt, _quickResumeAt;
        private static string? _otherName, _lastWhy;
        // Generic game controllers (USB ids) the player has been told about in this run. Under Gate.
        private static readonly HashSet<string> _hinted = new();
        // The loop guard: the USB ids counted when the built-in controls last went off, and when that switch ended
        // (Stopwatch; 0: none under way or ended). A "controller" that is gone within TiedWindow of it went with the
        // built-in controls: it is part of them (a handheld whose own gamepad Windows shows under other ids), and its
        // ids don't count again in this run (_tied). On the worker only.
        private static readonly TimeSpan TiedWindow = TimeSpan.FromSeconds(5);
        private static HashSet<string> _offFor = new();
        private static long _offEndedAt;
        private static readonly HashSet<string> _tied = new();
        // The "built-in controls off" toast waits out TiedWindow, so a controller that turns out to be the built-in
        // controls themselves never shows it. On the worker only.
        private static bool _announce;

        /// <summary>The device has built-in controls Scarlett can switch: the setting's row is shown.</summary>
        internal static bool Available => Handheld.Current.ControllerPower != null;

        /// <summary>Another controller is connected and the built-in controls can be switched: the Command Center tile shows.</summary>
        internal static bool Offered => _power != null && _otherConnected;

        /// <summary>The built-in controls are held off for another controller now.</summary>
        internal static bool BuiltInOff => ControllerPowerHold.Active;

        /// <summary>
        /// Once, at start (UI thread): follow the gamepads, the setting, Quick Resume and sleep. <paramref name="say"/>
        /// shows a toast (UI thread). The first look waits up to <see cref="StartWait"/> for another controller to show
        /// up; a hold left by an earlier run is kept then only if one has.
        /// </summary>
        internal static void Start(DispatcherQueue ui, Action<string> say)
        {
            if (_ui != null) return;
            _ui = ui;
            _say = say;
            _power = ControllerPowerHold.Real(Handheld.Current.ControllerPower);
            if (_power == null)
            {
                // A hold from a run on another device profile: nothing here to switch, and nothing to keep off.
                if (ControllerPowerHold.Active) ControllerPowerHold.Release("this device has no built-in controls to switch");
                return;
            }
            if (SafeStart.Active)
            {
                // A safe start: the switch doesn't run until the hold is lifted (StartHeld), so nothing would let go of a
                // hold the run before left. The built-in controls go on and the hold goes now, as when Scarlett closes: no
                // one is left without controls.
                if (ControllerPowerHold.Active && _power is { } power)
                    lock (Gate) _work = Task.Run(() => TurnOn(power, "a safe start doesn't switch the built-in controls"));
                return;
            }
            Follow();
        }

        /// <summary>
        /// A safe start was lifted (SafeStart; UI thread): what Start held back starts now, after the switch-on the safe
        /// start began, if that is still under way. Nothing when Start hasn't run (it does it all then), on a device with
        /// nothing to switch, or once it runs.
        /// </summary>
        internal static void StartHeld()
        {
            if (_ui == null || _power == null || _stopping) return;
            Follow();
        }

        /// <summary>Follow the gamepads, the setting and Quick Resume, and make the first look. Once; UI thread.</summary>
        private static void Follow()
        {
            if (_following) return;
            _following = true;
            _later = new Timer(_ => Request("a wait ended"));
            Gamepad.GamepadAdded += (_, pad) => OnGamepad(pad, arrived: true);
            Gamepad.GamepadRemoved += (_, pad) => OnGamepad(pad, arrived: false);
            // A generic game controller isn't a gamepad: only this says it connected (for the hint).
            RawGameController.RawGameControllerAdded += (_, _) => Request("a game controller connected");
            QuickResume.Changed += OnQuickResumeChanged;
            HostEvents.Bus.Subscribe<SettingChanged>(e =>
            {
                if (e.Setting != nameof(ScarlettSettingsData.BuiltInControlsOffForOtherController)) return;
                // The setting decides again: a choice made on the tile for this connection gives way to it.
                lock (Gate) { _choice = null; _offFailed = false; _offAgain = 0; }
                Request("the setting changed");
            });
            // After the step under way (a safe start's switch-on); at a normal start there is none, and this is Task.Run.
            lock (Gate) _work = _work.ContinueWith(_ => StartUpAsync(), TaskScheduler.Default).Unwrap();
        }

        private static async Task StartUpAsync()
        {
            try
            {
                var waited = Stopwatch.StartNew();
                while (waited.Elapsed < StartWait && OtherControllers().Count == 0) await Task.Delay(250);
                if (ControllerPowerHold.Active)
                {
                    DebugLogger.Log("[ExternalController] a hold was left by an earlier run");
                    // Switched on while Scarlett was gone (a restart, the gamepad's sign-in task): off again if the hold stays.
                    _builtInBack = BuiltInGamepadPresent();
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] start: {ex.Message}"); }
            _started = true;
            Evaluate("start");
        }

        /// <summary>
        /// Scarlett is closing (UI thread): the built-in controls back on, after any step under way, waiting up to
        /// <see cref="ShutDownWait"/>. Whatever is left is finished at the next start.
        /// </summary>
        internal static void ShutDown()
        {
            if (_power is not { } power || _ui == null || _stopping) return;
            _stopping = true;
            _later?.Dispose();
            QuickResume.Changed -= OnQuickResumeChanged;
            var ui = _ui;
            Task release;
            lock (Gate)
                release = _work = _work.ContinueWith(_ =>
                {
                    if (!ControllerPowerHold.Active) return;
                    DebugLogger.Log("[ExternalController] Scarlett is closing: switching the built-in controls on");
                    try { power.TurnOn(DispatcherPost.To(ui)); }
                    catch (Exception ex) { DebugLogger.Log($"[ExternalController] switching the built-in controls on failed: {ex.Message}"); }
                    ControllerPowerHold.Release("Scarlett is closing");
                }, TaskScheduler.Default);
            try
            {
                if (!release.Wait(ShutDownWait))
                    DebugLogger.Log("[ExternalController] the built-in controls are still being switched on as Scarlett closes; the next start finishes it");
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] closing: {ex.Message}"); }
        }

        /// <summary>
        /// The Command Center tile (UI thread): the built-in controls the other way from how they are now, for as long as
        /// this other controller stays connected. When it goes they come back on whatever was chosen.
        /// </summary>
        internal static void Toggle()
        {
            if (_power == null || !_otherConnected) return;
            bool off = !ControllerPowerHold.Active;
            lock (Gate) { _choice = off; _offFailed = false; _offAgain = 0; }
            DebugLogger.Log($"[ExternalController] the player turned the built-in controls {(off ? "off" : "on")} for this connection");
            Request("the player switched them");
        }

        /// <summary>The screen turned on or off (OverlayService's power notifications, any thread).</summary>
        internal static void OnDisplay(bool on)
        {
            if (_power == null) return;
            _screenOff = !on;
            if (!on) return;
            Interlocked.Exchange(ref _wokeAt, Stopwatch.GetTimestamp());
            Request("the screen turned on");
        }

        /// <summary>The system resumed from sleep (OverlayService's power notifications, any thread).</summary>
        internal static void OnSystemWake()
        {
            if (_power == null) return;
            Interlocked.Exchange(ref _wokeAt, Stopwatch.GetTimestamp());
            Request("the device woke");
        }

        private static void OnQuickResumeChanged()
        {
            Interlocked.Exchange(ref _quickResumeAt, Stopwatch.GetTimestamp());
            Request("Quick Resume changed");
        }

        private static void OnGamepad(Gamepad pad, bool arrived)
        {
            // A gamepad that has gone can no longer be told apart (QuickResume.ReconnectOnce): any departure counts.
            if (!arrived) Interlocked.Exchange(ref _removedAt, Stopwatch.GetTimestamp());
            else if (ControllerPowerHold.Active && !_switching && IsBuiltIn(pad)) _builtInBack = true;
            Request(arrived ? "a gamepad connected" : "a gamepad disconnected");
        }

        /// <summary>Look again, after the step under way (any thread). Requests that come in the meantime are one look.</summary>
        private static void Request(string why)
        {
            if (_power == null || _stopping) return;
            lock (Gate)
            {
                if (_queued) return;
                _queued = true;
                _work = _work.ContinueWith(_ =>
                {
                    lock (Gate) _queued = false;
                    Evaluate(why);
                }, TaskScheduler.Default);
            }
        }

        /// <summary>One look: what is connected and what is going on, the rules' decision, and the step. On the worker.</summary>
        private static void Evaluate(string why)
        {
            if (!_started || _stopping || _power is not { } power) return;
            try
            {
                var others = OtherControllers();
                _otherConnected = others.Count > 0;
                if (others.Count > 0) _otherName = others[0].Name;
                bool held = ControllerPowerHold.Active;
                // The loop guard: the controller counted went with the built-in controls when they went off, so it was
                // them. Back on at once, and those ids no longer count in this run.
                if (held && !_otherConnected && _offFor.Count > 0 && _offEndedAt != 0 && Stopwatch.GetElapsedTime(_offEndedAt) < TiedWindow)
                {
                    foreach (var id in _offFor) _tied.Add(id);
                    DebugLogger.Log($"[ExternalController] {string.Join(", ", _offFor)} went with the built-in controls: part of them, not counted again in this run");
                    _offFor = new();
                    _offEndedAt = 0;
                    _announce = false;
                    TurnOn(power, "the other controller was the built-in controls");
                    Forget();
                    Say(() => L10n.Get("BuiltInControlsBackOn"));
                    return;
                }
                bool chosen, wanted, offFailed;
                int offAgain;
                lock (Gate)
                {
                    chosen = _choice != null;
                    wanted = _choice ?? SettingsStore.Data.BuiltInControlsOffForOtherController;
                    offFailed = _offFailed;
                    offAgain = _offAgain;
                }
                var facts = new ExternalControllerFacts(_otherConnected, held, wanted, chosen, _screenOff, SleepCoordinator.Active,
                    // Only asked when it matters: it looks at each frozen game's processes.
                    GameFrozen: _otherConnected && wanted && ScarlettInFront() && QuickResume.HasSuspendedGames,
                    Since(ref _removedAt), Since(ref _wokeAt), Since(ref _quickResumeAt), offFailed,
                    BuiltInBack: _builtInBack && offAgain < MaxOffAgain);
                if (!_screenOff && SettingsStore.Data.BuiltInControlsOffForOtherController) HintGenericControllers();
                if (_announce && held && _otherConnected && _offEndedAt != 0 && Stopwatch.GetElapsedTime(_offEndedAt) >= TiedWindow)
                {
                    _announce = false;
                    SayOff();
                }
                var decision = ExternalControllerRules.Decide(facts);
                if (decision.Step is BuiltInStep.Nothing or BuiltInStep.Wait)
                {
                    if (decision.Why != _lastWhy) DebugLogger.Log($"[ExternalController] {decision.Why} ({why}; {Describe(others)})");
                    _lastWhy = decision.Why;
                    if (decision.Step == BuiltInStep.Wait) _later?.Change(decision.After + TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
                    return;
                }
                _lastWhy = null;
                DebugLogger.Log($"[ExternalController] {decision.Step}: {decision.Why} ({why}; {Describe(others)})");
                switch (decision.Step)
                {
                    case BuiltInStep.Forget:
                        Forget();
                        break;
                    case BuiltInStep.TurnOff:
                        TurnOff(power, again: held, announce: !chosen);
                        break;
                    case BuiltInStep.TurnOn:
                        TurnOn(power, decision.Why);
                        if (!_otherConnected)
                        {
                            Forget();
                            Say(() => L10n.Get("BuiltInControlsBackOn"));
                        }
                        break;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] failed: {ex}"); }
        }

        /// <summary>The connection is over: what was chosen or failed for it no longer counts.</summary>
        private static void Forget()
        {
            lock (Gate) { _choice = null; _offFailed = false; _offAgain = 0; }
        }

        /// <summary>
        /// Take the hold and switch the built-in controls off, or (<paramref name="again"/>) switch them off once more
        /// under the hold. Left on, and not tried again for this connection, when that fails.
        /// </summary>
        private static void TurnOff(IControllerPower power, bool again, bool announce)
        {
            if (!again)
            {
                if (!power.Present)
                {
                    DebugLogger.Log("[ExternalController] the built-in controller wasn't found: left as it is");
                    lock (Gate) _offFailed = true;
                    return;
                }
                if (!ControllerPowerHold.Take($"{_otherName ?? "another controller"} is connected"))
                {
                    lock (Gate) _offFailed = true;
                    return;
                }
                // Already off for something else (a frozen game's sleep, a crash): the hold keeps it off from here.
                if (power.IsOff)
                {
                    _builtInBack = false;
                    DebugLogger.Log("[ExternalController] the built-in controls were already off; kept off");
                    if (announce) SayOff();
                    return;
                }
            }
            else lock (Gate) _offAgain++;
            bool off = false;
            _offFor = new HashSet<string>(OtherControllers().ConvertAll(o => o.Id));
            _offEndedAt = 0;
            _switching = true;
            try { off = power.TurnOff(); }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] switching the built-in controls off failed: {ex.Message}"); }
            finally { _switching = false; _offEndedAt = Stopwatch.GetTimestamp(); }
            _builtInBack = false;
            if (!off)
            {
                // The device's switch leaves the controller on after a switch-off that didn't take.
                ControllerPowerHold.Release("the built-in controls didn't switch off");
                _offFor = new();
                _offEndedAt = 0;
                lock (Gate) _offFailed = true;
                DebugLogger.Log("[ExternalController] the built-in controls stay on; not trying again while this controller is connected");
                return;
            }
            DebugLogger.Log((again ? "[ExternalController] built-in controls off again" : "[ExternalController] built-in controls off") + $"; XInput slots in use: {XInputSlots()}");
            if (!again && announce)
            {
                // Told once the loop guard's window has passed with the other controller still there (Evaluate).
                _announce = true;
                _ = Task.Delay(TiedWindow + TimeSpan.FromMilliseconds(100)).ContinueWith(_ => Request("the built-in controls have stayed off"), TaskScheduler.Default);
            }
        }

        /// <summary>Switch the built-in controls on (the device's own switch) and let go of the hold, whether or not that worked.</summary>
        private static void TurnOn(IControllerPower power, string why)
        {
            _switching = true;
            try { power.TurnOn(DispatcherPost.To(_ui)); }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] switching the built-in controls on failed: {ex.Message}"); }
            finally { _switching = false; }
            // Released even when the switch failed: the device's own checks (each start, after sleep) try again then.
            ControllerPowerHold.Release(why);
            _builtInBack = false;
            _offFor = new();
            _offEndedAt = 0;
            if (power.IsOff) DebugLogger.Log("[ExternalController] the built-in controls didn't come back on; the next start tries again");
            else DebugLogger.Log($"[ExternalController] built-in controls on; XInput slots in use: {XInputSlots()}");
        }

        /// <summary>"Built-in controls off while Xbox Wireless Controller is connected", by its name where Windows has one.</summary>
        private static void SayOff()
        {
            var name = _otherName;
            Say(() => L10n.Format("BuiltInControlsOffWhile0IsConnected", string.IsNullOrWhiteSpace(name) ? L10n.Get("AnotherController") : name));
        }

        /// <summary>A toast, its text made on the UI thread.</summary>
        private static void Say(Func<string> text)
        {
            var say = _say;
            if (say == null || _stopping) return;
            _ui?.TryEnqueue(() =>
            {
                try { say(text()); }
                catch (Exception ex) { DebugLogger.Log($"[ExternalController] toast: {ex.Message}"); }
            });
        }

        /// <summary>
        /// The other controllers Windows lists now, by USB ids and name (see <see cref="ExternalControllerRules.IsOtherController"/>),
        /// leaving out ids that went with the built-in controls earlier in this run (the loop guard). Pads shown as a
        /// wired Xbox 360 controller (045E:028E) count only as often as such devices are plugged in from outside
        /// (<see cref="Xbox360Pads.ExternalCount"/>), so a handheld whose own gamepad Windows shows that way isn't one.
        /// </summary>
        private static List<(string Id, string Name)> OtherControllers()
        {
            var found = new List<(string Id, string Name)>();
            try
            {
                int? external360 = null;
                foreach (var pad in Gamepad.Gamepads)
                {
                    var raw = RawGameController.FromGameController(pad);
                    if (raw == null) continue;
                    ushort vid = raw.HardwareVendorId, pid = raw.HardwareProductId;
                    string id = $"{vid:X4}:{pid:X4}";
                    if (_tied.Contains(id)) continue;
                    bool xbox360 = vid == 0x045E && pid == 0x028E;
                    // 045E:028E is a real pad's, a virtual one's or a handheld's own: the devices say which (asked once per look).
                    if (xbox360) external360 ??= Xbox360Pads.ExternalCount();
                    if (!ExternalControllerRules.IsOtherController(vid, pid, IsBuiltIn(vid, pid), real360: external360 > 0)) continue;
                    if (xbox360 && external360-- <= 0) continue;
                    found.Add((id, raw.DisplayName ?? ""));
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] couldn't list the gamepads: {ex.Message}"); }
            return found;
        }

        /// <summary>The XInput slots (players 1 to 4) with a controller in them, for the log: "1, 2", or "none".</summary>
        private static string XInputSlots()
        {
            var used = new List<string>();
            for (uint slot = 0; slot < 4; slot++)
                if (XInputGetState(slot, out _) == 0) used.Add((slot + 1).ToString());
            return used.Count == 0 ? "none" : string.Join(", ", used);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LX, LY, RX, RY; }
        [DllImport("xinput1_4.dll")] private static extern uint XInputGetState(uint index, out XInputState state);

        /// <summary>
        /// Tell the player, once a run per controller and while Scarlett is in front to show it, about a controller
        /// Windows lists only as a generic game controller (<see cref="ExternalControllerRules.IsGenericController"/>):
        /// the built-in controls stay on for it, as most games and Scarlett can't use it, and it should be connected
        /// in its Xbox mode or through its USB adapter instead.
        /// </summary>
        private static void HintGenericControllers()
        {
            try
            {
                foreach (var raw in RawGameController.RawGameControllers)
                {
                    ushort vid = raw.HardwareVendorId, pid = raw.HardwareProductId;
                    if (!ExternalControllerRules.IsGenericController(vid, IsBuiltIn(vid, pid), Gamepad.FromGameController(raw) != null)) continue;
                    string id = $"{vid:X4}:{pid:X4}", name = raw.DisplayName ?? "";
                    lock (Gate) if (_hinted.Contains(id)) continue;
                    if (!ScarlettInFront()) return;
                    lock (Gate) _hinted.Add(id);
                    DebugLogger.Log($"[ExternalController] {(name.Length == 0 ? "a controller" : name)} ({id}) is a generic game controller, not a gamepad: built-in controls left on");
                    // Not by name: Windows names such a controller only "HID-compliant game controller".
                    Say(() => L10n.Get("GenericControllerConnected"));
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] couldn't list the game controllers: {ex.Message}"); }
        }

        /// <summary>Windows lists the built-in gamepad now (it is switched on).</summary>
        private static bool BuiltInGamepadPresent()
        {
            try
            {
                foreach (var pad in Gamepad.Gamepads)
                    if (IsBuiltIn(pad)) return true;
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] couldn't list the gamepads: {ex.Message}"); }
            return false;
        }

        private static bool IsBuiltIn(Gamepad pad)
        {
            try { return RawGameController.FromGameController(pad) is { } raw && IsBuiltIn(raw.HardwareVendorId, raw.HardwareProductId); }
            catch { return false; }
        }

        /// <summary>A handheld's own controls: this device's, or any handheld's Scarlett knows.</summary>
        private static bool IsBuiltIn(ushort vid, ushort pid) =>
            Handheld.IsBuiltInGamepad(vid, pid) || Handheld.Current.ControllerConfig?.IsBuiltInGamepad(vid, pid) == true;

        /// <summary>Scarlett's own window is in front (Home, or a menu over a game), not a game.</summary>
        private static bool ScarlettInFront()
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return true;
            GetWindowThreadProcessId(window, out uint process);
            return process == (uint)Environment.ProcessId;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

                private static TimeSpan Since(ref long stamp) => Interlocked.Read(ref stamp) is var at && at != 0 ? Stopwatch.GetElapsedTime(at) : TimeSpan.MaxValue;

        private static string Describe(List<(string Id, string Name)> others) =>
            others.Count == 0 ? "no other controller" : $"other controllers: {string.Join(", ", others.ConvertAll(o => $"{(o.Name.Length == 0 ? "unnamed" : o.Name)} ({o.Id})"))}";
    }
}
