using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace ScarlettSetup
{
    /// <summary>
    /// Lets a controller drive setup's buttons: the D-pad or left stick moves between them, A presses the focused one,
    /// B goes back where the page has a Back. Setup is a plain WPF window, which takes no controller input on its own, so
    /// with the handheld docked (no touch screen in reach) nothing could press Open Scarlett after an update.
    /// Reads XInput, which covers the handheld's own controls and Xbox pads. Acts only while setup is the active window,
    /// so a press meant for a game or another app never lands here.
    /// </summary>
    internal sealed class GamepadNavigation
    {
        private const ushort Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008, A = 0x1000, B = 0x2000;
        private const short StickThreshold = 16000;
        private const int Slots = 4;

        private readonly Window _window;
        private readonly Func<Button[]> _buttons;
        private readonly Func<bool> _back;
        private readonly DispatcherTimer _timer;
        private readonly bool[] _connected = new bool[Slots];
        private ushort _held;
        private bool _primed;
        private int _ticks;

        /// <param name="buttons">The current page's buttons, left to right; hidden and disabled ones are skipped.</param>
        /// <param name="back">Goes back a page if the current one has a Back; false where B does nothing.</param>
        public GamepadNavigation(Window window, Func<Button[]> buttons, Func<bool> back)
        {
            _window = window;
            _buttons = buttons;
            _back = back;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (s, e) => Poll(), window.Dispatcher);
            window.Closed += (s, e) => _timer.Stop();
            _timer.Start();
        }

        private void Poll()
        {
            ushort now;
            try { now = Read(); }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                Setup.Log("Controller input unavailable: " + ex.Message);
                _timer.Stop();
                return;
            }

            ushort pressed = (ushort)(now & ~_held);
            _held = now;
            // The first reading only learns what is already held: the A that started the update from Scarlett is often
            // still down when setup opens, and must not press setup's first button.
            if (!_primed) { _primed = true; return; }
            if (pressed == 0 || !_window.IsActive || _window.WindowState == WindowState.Minimized) return;

            if ((pressed & A) != 0) Press();
            else if ((pressed & B) != 0) _back();
            else if ((pressed & (Left | Up)) != 0) Move(-1);
            else if ((pressed & (Right | Down)) != 0) Move(1);
        }

        /// <summary>Buttons and stick directions held on any connected controller, as one mask.</summary>
        private ushort Read()
        {
            // Asking a slot with nothing in it is slow, so empty slots are looked at about once a second.
            bool rescan = _ticks++ % 33 == 0;
            ushort all = 0;
            for (int i = 0; i < Slots; i++)
            {
                if (!_connected[i] && !rescan) continue;
                _connected[i] = XInputGetState(i, out var state) == 0;
                if (!_connected[i]) continue;
                var pad = state.Gamepad;
                ushort b = pad.Buttons;
                if (pad.ThumbLX < -StickThreshold) b |= Left;
                if (pad.ThumbLX > StickThreshold) b |= Right;
                if (pad.ThumbLY > StickThreshold) b |= Up;
                if (pad.ThumbLY < -StickThreshold) b |= Down;
                all |= b;
            }
            return all;
        }

        private Button[] Usable() => _buttons().Where(b => b != null && b.IsVisible && b.IsEnabled).ToArray();

        private void Press()
        {
            var buttons = Usable();
            var focused = buttons.FirstOrDefault(b => b.IsKeyboardFocused);
            if (focused == null)
            {
                // Nothing of this page has the focus yet: show where A would land before it presses anything.
                buttons.FirstOrDefault()?.Focus();
                return;
            }
            focused.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, focused));
        }

        private void Move(int step)
        {
            var buttons = Usable();
            if (buttons.Length == 0) return;
            int at = Array.FindIndex(buttons, b => b.IsKeyboardFocused);
            int next = at < 0 ? 0 : Math.Max(0, Math.Min(buttons.Length - 1, at + step));
            buttons[next].Focus();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputGamepad
        {
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint PacketNumber;
            public XInputGamepad Gamepad;
        }

        [DllImport("xinput1_4.dll")]
        private static extern int XInputGetState(int userIndex, out XInputState state);
    }
}
