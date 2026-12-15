using Microsoft.UI.Dispatching;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Polls controllers at ~60 Hz and turns them into button presses, with auto-repeat for
    /// directions. Fires on the UI thread. The non-activating in-game menu leaves the game's window in the
    /// foreground, where XInput and Windows.Gaming.Input don't reach us: it reads the controller's raw HID
    /// reports instead (BackgroundGamepad), plus XInput in case the system does deliver it.
    /// </summary>
    public sealed class ControllerInput : IDisposable
    {
        private const double StickThreshold = 0.55;
        private const double TriggerThreshold = 0.5;
        private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(380);
        private static readonly TimeSpan RepeatRate = TimeSpan.FromMilliseconds(95);
        // Left / right adjust sliders: holding them speeds up, so crossing a long range doesn't crawl.
        private static readonly TimeSpan RepeatRateFast = TimeSpan.FromMilliseconds(45), FastAfter = TimeSpan.FromMilliseconds(1100);
        private readonly Dictionary<PadButton, DateTime> _heldSince = new();

        private readonly DispatcherQueueTimer _timer;
        private readonly Dictionary<PadButton, DateTime> _held = new();
        private readonly HashSet<PadButton> _prev = new(), _current = new();
        private bool _priming = true;
        private bool _background;
        /// <summary>The left stick moved the focus at the last poll (see <see cref="StickNavigation"/>).</summary>
        private bool _sticksNavigated = true;

        // In front, Windows.Gaming.Input is the reading. It has listed a controller and read nothing from it while the
        // controller's own reports showed presses (a Legion Go 2, after a sleep): the raw reports are watched next to it,
        // and stand in for it from the moment they show a press it doesn't, until it reads the controller again.
        private static int _frontWatchers;
        private bool _frontWatch, _rawStandsIn;
        private long _rawAloneSince;
        private BackgroundGamepad.Reading _rawAloneShowed;
        // The reports at the last poll, so a press is told from a button that was down all along.
        private bool _ownSeen, _ownPressing;
        private GamepadButtons _ownButtons;
        /// <summary>A press only the raw reports show for this long is one Windows.Gaming.Input isn't going to deliver.</summary>
        private const long RawAloneMs = 60;
        // What the log says when presses stop arriving, once each time: still waiting for a held button to be let go,
        // a press handler that never returned, the first press after a start.
        private long _startedAt, _pollingSince;
        private bool _saidPriming, _saidPolling, _saidFirstPress;
        private PadButton? _delivering;
        private const long StuckMs = 3000;

        public event Action<PadButton>? Pressed;

        /// <summary>
        /// View and ≡ have been held together for three seconds while <see cref="RecoveryHoldAllowed"/> said yes, never
        /// while this reads the controller over a game (Surfaces.Recovery.RecoveryHold): the recovery panel. Once per hold.
        /// </summary>
        internal event Action? RecoveryHeld;

        /// <summary>Whether the hold may open the recovery panel now; only the launcher's shell sets it, so other screens never do.</summary>
        internal Func<bool>? RecoveryHoldAllowed { get; set; }

        private readonly Surfaces.Recovery.RecoveryHold _recoveryHold = new();

        /// <summary>
        /// View was pressed on its own and let go (Surfaces.Themes.ViewAlone): no other button was down while it was, so
        /// never View and ≡ together, the recovery panel's hold. Never while this reads the controller over a game. The
        /// theme preview opens its dialog with it; the View press itself is still a <see cref="Pressed"/> as it went down.
        /// </summary>
        internal event Action? ViewReleasedAlone;

        private readonly Surfaces.Themes.ViewAlone _viewAlone = new();

        /// <summary>
        /// True while a <see cref="Pressed"/> handler runs for a press read from a controller; false for a press that comes
        /// from elsewhere (a key on the keyboard handed to the same handler).
        /// </summary>
        internal bool Delivering { get; private set; }

        public ControllerInput(DispatcherQueue dispatcher)
        {
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.IsRepeating = true;
            _timer.Tick += (_, _) => Poll();
        }

        public void Start()
        {
            if (_timer.IsRunning) return;
            // Ignore whatever is held at the moment we start (e.g. the A that opened this screen).
            _priming = true;
            _startedAt = Environment.TickCount64;
            _saidPriming = _saidFirstPress = false;
            _rawAloneSince = 0;
            _ownSeen = false;
            _recoveryHold.Reset(); // a hold counts only while this reads
            _viewAlone.Reset();
            WatchFront(true);
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            WatchFront(false);
        }

        /// <summary>The raw reports are decoded while any reader runs (BackgroundGamepad.SetFrontWatch).</summary>
        private void WatchFront(bool on)
        {
            if (_frontWatch == on) return;
            _frontWatch = on;
            if (!on && _rawStandsIn) { _rawStandsIn = false; _rawAloneSince = 0; }
            BackgroundGamepad.SetFrontWatch((on ? System.Threading.Interlocked.Increment(ref _frontWatchers) : System.Threading.Interlocked.Decrement(ref _frontWatchers)) > 0);
        }

        /// <summary>True while the button is down (as of the last poll).</summary>
        public bool IsHeld(PadButton button) => _prev.Contains(button);

        public void Dispose() => Stop();

        internal void UseBackgroundController(bool enabled)
        {
            if (_background == enabled) return;
            DebugLogger.Log($"[Input] background controller {(enabled ? "on" : "off")}");
            BackgroundGamepad.SetActive(enabled);
            _background = enabled;
            _priming = true;
            _held.Clear();
            _viewAlone.Reset();
        }

        private bool _polling;

        /// <summary>
        /// One poll at a time. A Pressed handler that waits on the UI thread lets this timer fire again inside it; the
        /// inner poll then cleared the set the outer one was still walking ("Collection was modified"), which ended the
        /// app with nothing in the log. An error in a handler is logged instead of ending the app, too.
        /// </summary>
        private void Poll()
        {
            if (_polling)
            {
                // A handler that never comes back holds every later press: say so, once.
                if (!_saidPolling && Environment.TickCount64 - _pollingSince > StuckMs)
                {
                    _saidPolling = true;
                    DebugLogger.Log($"[Input] the handler of {_delivering?.ToString() ?? "a press"} hasn't returned for {(Environment.TickCount64 - _pollingSince) / 1000.0:F1} s: no press is read until it does");
                }
                return;
            }
            _polling = true;
            _pollingSince = Environment.TickCount64;
            _saidPolling = false;
            try { PollOnce(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[CRASH] controller input: {ex}");
                // Don't deliver the same press again on the next poll.
                _prev.Clear();
                _prev.UnionWith(_current);
            }
            finally { _polling = false; }
        }

        private void PollOnce()
        {
            var now = _current;
            now.Clear();
            // A page testing the sticks (the dead zones page) holds them off: then only the D-pad moves the focus.
            bool sticks = StickNavigation.Active;
            bool sticksBack = sticks && !_sticksNavigated;
            _sticksNavigated = sticks;
            bool used = false;
            if (_background)
            {
                for (uint slot = 0; slot < 4; slot++)
                {
                    if (XInputGetState(slot, out var state) != 0) continue;
                    var b = (GamepadButtons)(((state.Buttons & 0x000F) << 6)
                        | ((state.Buttons & 0x0030) >> 4) | ((state.Buttons & 0x0300) << 2)
                        | ((state.Buttons & 0xF000) >> 10));
                    used |= InUse(b, state.LeftX / 32768.0, state.LeftY / 32768.0, state.RightX / 32768.0, state.RightY / 32768.0,
                        state.LeftTrigger / 255.0, state.RightTrigger / 255.0);
                    AddReading(b, state.LeftX / 32768.0, state.LeftY / 32768.0, state.LeftTrigger / 255.0, state.RightTrigger / 255.0);
                    NoteUsed(false, b, state.LeftX / 32768.0, state.LeftY / 32768.0, state.RightX / 32768.0, state.RightY / 32768.0, state.LeftTrigger / 255.0, state.RightTrigger / 255.0);
                }
                // XInput only reaches the app in front, and the game is in front: the controller's raw HID reports do reach us.
                // (BackgroundGamepad tells UserActivity about them itself.)
                var raw = BackgroundGamepad.Current;
                AddReading(raw.Buttons, raw.X, raw.Y, raw.LeftTrigger, raw.RightTrigger);
                NoteUsed(false, raw.Buttons, raw.X, raw.Y, raw.RightX, raw.RightY, raw.LeftTrigger, raw.RightTrigger);
            }
            else
            {
                int listed = 0;
                bool pressed = false;
                foreach (var pad in Gamepad.Gamepads)
                {
                    var r = pad.GetCurrentReading();
                    listed++;
                    pressed |= Pressing(r.Buttons, r.LeftThumbstickX, r.LeftThumbstickY, r.LeftTrigger, r.RightTrigger);
                    used |= InUse(r.Buttons, r.LeftThumbstickX, r.LeftThumbstickY, r.RightThumbstickX, r.RightThumbstickY, r.LeftTrigger, r.RightTrigger);
                    AddReading(r.Buttons, r.LeftThumbstickX, r.LeftThumbstickY, r.LeftTrigger, r.RightTrigger);
                    NoteUsed(false, r.Buttons, r.LeftThumbstickX, r.LeftThumbstickY, r.RightThumbstickX, r.RightThumbstickY, r.LeftTrigger, r.RightTrigger);
                }
                // The controller's own reports, next to it (see _rawStandsIn). Only a press that begins while this
                // watches counts: a switch left on (a wheel, a flight stick) never does.
                var own = BackgroundGamepad.Current;
                bool ownPressing = Pressing(GamepadButtons.None, own.X, own.Y, own.LeftTrigger, own.RightTrigger);
                bool began = _ownSeen && ((own.Buttons & ~_ownButtons) != 0 || (ownPressing && !_ownPressing));
                _ownSeen = true;
                _ownButtons = own.Buttons;
                _ownPressing = ownPressing;
                long tick = Environment.TickCount64;
                if (pressed)
                {
                    _rawAloneSince = 0;
                    if (_rawStandsIn)
                    {
                        _rawStandsIn = false;
                        DebugLogger.Log("[Input] Windows.Gaming.Input reads the controller again");
                    }
                }
                else if (!_rawStandsIn)
                {
                    if (_rawAloneSince == 0 && began) { _rawAloneSince = tick; _rawAloneShowed = own; }
                    else if (_rawAloneSince != 0 && tick - _rawAloneSince >= RawAloneMs)
                    {
                        // A tap already over counts too: Windows.Gaming.Input had its time to show it.
                        _rawStandsIn = true;
                        _rawAloneSince = 0;
                        var showed = _rawAloneShowed;
                        DebugLogger.Log($"[Input] the controller's own reports showed {showed.Buttons} (stick {showed.X:F2},{showed.Y:F2}, triggers {showed.LeftTrigger:F2},{showed.RightTrigger:F2}) and Windows.Gaming.Input read nothing from its {listed} gamepad(s): reading the reports until it does");
                    }
                }
                if (_rawStandsIn)
                {
                    used |= InUse(own.Buttons, own.X, own.Y, own.RightX, own.RightY, own.LeftTrigger, own.RightTrigger);
                    AddReading(own.Buttons, own.X, own.Y, own.LeftTrigger, own.RightTrigger);
                    NoteUsed(false, own.Buttons, own.X, own.Y, own.RightX, own.RightY, own.LeftTrigger, own.RightTrigger);
                }
            }
            // A PlayStation pad (DualSenseInput's raw HID reports, whatever is in front; it tells UserActivity itself).
            var dualsense = DualSenseInput.Current;
            AddReading(dualsense.Buttons, dualsense.X, dualsense.Y, dualsense.LeftTrigger, dualsense.RightTrigger);
            NoteUsed(true, dualsense.Buttons, dualsense.X, dualsense.Y, dualsense.RightX, dualsense.RightY, dualsense.LeftTrigger, dualsense.RightTrigger);
            // Sleep when idle: any use of the controller counts, the right stick and small movements too.
            if (used) UserActivity.Note();

            void AddReading(GamepadButtons b, double x, double y, double lt, double rt)
            {
                if (!sticks) x = y = 0;
                if ((b & GamepadButtons.DPadUp) != 0 || y > StickThreshold) now.Add(PadButton.Up);
                if ((b & GamepadButtons.DPadDown) != 0 || y < -StickThreshold) now.Add(PadButton.Down);
                if ((b & GamepadButtons.DPadLeft) != 0 || x < -StickThreshold) now.Add(PadButton.Left);
                if ((b & GamepadButtons.DPadRight) != 0 || x > StickThreshold) now.Add(PadButton.Right);
                if ((b & GamepadButtons.A) != 0) now.Add(PadButton.A);
                if ((b & GamepadButtons.B) != 0) now.Add(PadButton.B);
                if ((b & GamepadButtons.X) != 0) now.Add(PadButton.X);
                if ((b & GamepadButtons.Y) != 0) now.Add(PadButton.Y);
                if ((b & GamepadButtons.LeftShoulder) != 0) now.Add(PadButton.LB);
                if ((b & GamepadButtons.RightShoulder) != 0) now.Add(PadButton.RB);
                if ((b & GamepadButtons.Menu) != 0) now.Add(PadButton.Menu);
                if ((b & GamepadButtons.View) != 0) now.Add(PadButton.View);
                if (lt > TriggerThreshold) now.Add(PadButton.LT);
                if (rt > TriggerThreshold) now.Add(PadButton.RT);
            }

            // A dialog Windows shows for Scarlett is in front (File Explorer's program picker): desktop controls drive it
            // as an app, so the screen behind it takes nothing from the controller (see below).
            bool dialog = ScarlettScreens.DialogInFront();

            // View and ≡ held together (docs/theme-packages.md, decision 5): counted before the priming below, so a hold
            // begun before this reader started counts too. Asked of the shell only while both are down. Not while a
            // dialog is in front: the panel would open unseen behind it, and the hold starts over.
            bool bothMenuButtons = now.Contains(PadButton.View) && now.Contains(PadButton.Menu);
            if (_recoveryHold.Update(bothMenuButtons, bothMenuButtons && !dialog && !_background && RecoveryHoldAllowed?.Invoke() == true, Environment.TickCount64))
            {
                DebugLogger.Log("[Input] View and Menu held for three seconds: recovery panel");
                RecoveryHeld?.Invoke();
            }

            if (_priming)
            {
                if (now.Count == 0) _priming = false;
                else if (!_saidPriming && Environment.TickCount64 - _startedAt > StuckMs)
                {
                    // Held since the reader started, or a reading stuck down: nothing is a press until it is let go.
                    _saidPriming = true;
                    DebugLogger.Log($"[Input] {string.Join(", ", now)} held since the reader started {(Environment.TickCount64 - _startedAt) / 1000.0:F1} s ago: no press counts until let go (PlayStation pad shows {dualsense.Buttons}, background {_background})");
                }
                _prev.Clear();
                _prev.UnionWith(now);
                return;
            }

            // With a dialog in front the screen behind it takes no press. What is held then doesn't count, nor repeat, once
            // it closes.
            if (dialog)
            {
                foreach (var btn in now) _held[btn] = DateTime.MaxValue;
                _prev.Clear();
                _prev.UnionWith(now);
                return;
            }

            // View on its own, let go (the theme preview's dialog): any other button down meanwhile, ≡ above all, spoils it.
            bool viewDown = now.Contains(PadButton.View);
            if (_viewAlone.Update(viewDown, now.Count > (viewDown ? 1 : 0), counting: !_background))
                ViewReleasedAlone?.Invoke();

            // The sticks navigate again (the dead zones page was left): a stick still held from testing is not a press,
            // and doesn't repeat, until it is let go.
            if (sticksBack)
                foreach (var btn in now)
                    if (IsDirection(btn) && _prev.Add(btn)) _held[btn] = DateTime.MaxValue;

            var t = DateTime.UtcNow;
            foreach (var btn in now)
            {
                if (!_prev.Contains(btn))
                {
                    _held[btn] = t + RepeatDelay;
                    _heldSince[btn] = t;
                    PointerHider.ControllerUsed(); // controller first: no mouse pointer over Scarlett
                    Deliver(btn);
                }
                else if (IsDirection(btn) && _held.TryGetValue(btn, out var next) && t >= next)
                {
                    bool fast = btn is PadButton.Left or PadButton.Right && _heldSince.TryGetValue(btn, out var since) && t - since > FastAfter;
                    _held[btn] = t + (fast ? RepeatRateFast : RepeatRate);
                    PointerHider.ControllerUsed();
                    Deliver(btn);
                }
            }
            _prev.Clear();
            _prev.UnionWith(now);
        }

        private void Deliver(PadButton button)
        {
            if (!_saidFirstPress)
            {
                // Dates when the controller last worked in Scarlett's screens: one line per start.
                _saidFirstPress = true;
                DebugLogger.Log($"[Input] first press since the reader started: {button}{(_rawStandsIn ? " (from the controller's own reports)" : "")}");
            }
            _delivering = button;
            Delivering = true;
            try { Pressed?.Invoke(button); }
            finally { Delivering = false; }
        }

        /// <summary>A button down, a trigger pulled past the press, or the left stick past where it moves the focus.</summary>
        private static bool Pressing(GamepadButtons b, double x, double y, double lt, double rt) =>
            b != GamepadButtons.None || lt > TriggerThreshold || rt > TriggerThreshold || Math.Abs(x) > StickThreshold || Math.Abs(y) > StickThreshold;

        /// <summary>Past these a stick or trigger is being used, not resting (a stick's drift stays under them).</summary>
        private const double ActivityStick = 0.15, ActivityTrigger = 0.2;

        /// <summary>The controller is in use: a button down, or a stick or trigger off its rest.</summary>
        internal static bool InUse(GamepadButtons b, double lx, double ly, double rx, double ry, double lt, double rt) =>
            b != GamepadButtons.None || lt > ActivityTrigger || rt > ActivityTrigger
            || Math.Abs(lx) > ActivityStick || Math.Abs(ly) > ActivityStick || Math.Abs(rx) > ActivityStick || Math.Abs(ry) > ActivityStick;

        /// <summary>
        /// A controller showed a button, a trigger pulled past the press, or a stick pushed past the point
        /// where it moves the focus: the button faces become that pad's (PadFace), whichever kind it is —
        /// the prompts follow the pad being used, not whichever is connected. A pad at rest can drift, but
        /// drift stays far under the navigation threshold, so it can never take the faces from the pad in use.
        /// </summary>
        private static void NoteUsed(bool playStation, GamepadButtons b, double lx, double ly, double rx, double ry, double lt, double rt)
        {
            if (b != GamepadButtons.None || lt > TriggerThreshold || rt > TriggerThreshold
                || Math.Abs(lx) > StickThreshold || Math.Abs(ly) > StickThreshold
                || Math.Abs(rx) > StickThreshold || Math.Abs(ry) > StickThreshold)
                PadFace.Used(playStation);
        }

        private static bool IsDirection(PadButton b) =>
            b is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right;

        /// <summary>View and Menu are pressed together, or were since the last call (a DualSense's Create + Options).</summary>
        internal static bool IsMenuChordDown()
        {
            const ushort viewAndMenu = 0x0030;
            bool down = BackgroundGamepad.TakeMenuChord() || DualSenseInput.TakeMenuChord();
            for (uint slot = 0; slot < 4; slot++)
                if (XInputGetState(slot, out var state) == 0 && (state.Buttons & viewAndMenu) == viewAndMenu) down = true;
            return down;
        }

        /// <summary>
        /// A button of any controller is down, as a game would read it (sticks and triggers don't count). The in-game
        /// menu waits for this to clear before it unfreezes the game, so the game doesn't take the press that closed it.
        /// </summary>
        internal static bool IsAnyButtonDown()
        {
            for (uint slot = 0; slot < 4; slot++)
                if (XInputGetState(slot, out var state) == 0 && state.Buttons != 0) return true;
            return DualSenseInput.AnyButtonDown;
        }

        /// <summary>
        /// A controller's Xbox button is down. The documented XInputGetState leaves that button out; the unnamed
        /// export next to it reports it.
        /// </summary>
        internal static bool IsXboxButtonDown()
        {
            const ushort guide = 0x0400;
            if (!_guideReadable) return false;
            try
            {
                for (uint slot = 0; slot < 4; slot++)
                    if (XInputGetStateEx(slot, out var state) == 0 && (state.Buttons & guide) != 0) return true;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                _guideReadable = false;
                DebugLogger.Log($"[Input] the Xbox button can't be read on this PC: {ex.Message}");
            }
            return false;
        }

        private static bool _guideReadable = true;

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputStateEx
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
            public uint Reserved;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint index, out XInputState state);

        [DllImport("xinput1_4.dll", EntryPoint = "#100")]
        private static extern uint XInputGetStateEx(uint index, out XInputStateEx state);
    }
}
