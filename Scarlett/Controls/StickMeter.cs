using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Gaming.Input;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// A live picture of the sticks for choosing their dead zones, drawn like the trigger meter: each stick is a circle
    /// with a ring at the inner dead zone and one at the outer, and a dot where the stick is as games see it. While it is
    /// on screen the chip carries the dead zones of the map being edited (GameControllerMapping.PreviewFeel), so the dot
    /// stays centred inside the inner ring and reaches the edge once the stick passes the outer one.
    /// </summary>
    internal sealed class StickMeter : Grid
    {
        private static SolidColorBrush AccentBrush => Palette.AccentBrush;
        private static SolidColorBrush DotBrush => Palette.SharedPaint(Palette.Text);
        private static SolidColorBrush RingBrush => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.FocusDim));
        private static SolidColorBrush FrameBrush => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.Strong));
        private readonly Pad? _left, _right;
        private readonly Func<StickDeadZones> _zones;
        private readonly Func<(bool Left, bool Outer)?>? _emphasis;
        private readonly Action<bool, double, double, (int Inner, int Outer)>? _sticks;
        private (bool Left, bool Outer)? _shownEmphasis;
        private bool _emphasisDrawn;
        private readonly double _size;
        private bool _rendering, _previewing;

        private sealed class Pad
        {
            public required StackPanel Stack;
            public required Ellipse Inner, Outer, Dot;
            public required TextBlock Reading;
        }

        /// <param name="selected">The stick being changed (the only one drawn); null for both.</param>
        /// <param name="zones">The dead zones to draw, read every frame so changes show straight away.</param>
        /// <param name="emphasis">
        /// The value being changed, read every frame: its stick stays bright (the other is dimmed) and its ring is drawn
        /// bolder. Null (or returning null): both sticks as they are.
        /// </param>
        /// <param name="sticks">Every frame, for each stick drawn: left or right, its reading (as games see it) and its dead zones.</param>
        public StickMeter(bool? selected, Func<StickDeadZones> zones, double size = 150, Func<(bool Left, bool Outer)?>? emphasis = null,
            Action<bool, double, double, (int Inner, int Outer)>? sticks = null)
        {
            _zones = zones;
            _emphasis = emphasis;
            _sticks = sticks;
            _size = size;
            ColumnSpacing = Math.Round(size / 3);
            HorizontalAlignment = HorizontalAlignment.Center;
            int column = 0;
            if (selected != false) _left = MakePad("LS", column++);
            if (selected != true) _right = MakePad("RS", column++);
            for (int i = 0; i < column; i++) ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // Redrawn every display frame, like the trigger meter, so quick flicks show as they happen.
            Loaded += (_, _) =>
            {
                if (!_previewing) { _previewing = true; GameControllerMapping.PreviewFeel(true); }
                Update();
                if (!_rendering) { _rendering = true; CompositionTarget.Rendering += OnFrame; }
            };
            Unloaded += (_, _) =>
            {
                if (_rendering) { _rendering = false; CompositionTarget.Rendering -= OnFrame; }
                if (_previewing) { _previewing = false; GameControllerMapping.PreviewFeel(false); }
            };
        }

        private Pad MakePad(string name, int column)
        {
            var stack = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new TextBlock { Text = name, FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            var outer = new Ellipse { Stroke = AccentBrush, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var inner = new Ellipse
            {
                Stroke = RingBrush, StrokeThickness = 2, Fill = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var dot = new Ellipse
            {
                Width = 16, Height = 16, Fill = DotBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = new TranslateTransform(),
            };
            var frame = new Border
            {
                Width = _size, Height = _size, CornerRadius = Theming.Shape.PillCorner(_size), Padding = new Thickness(4),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                BorderBrush = FrameBrush, BorderThickness = new Thickness(2),
                Child = new Grid { Children = { outer, inner, dot } },
            };
            stack.Children.Add(frame);
            var reading = new TextBlock { FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(reading);
            SetColumn(stack, column);
            Children.Add(stack);
            return new Pad { Stack = stack, Inner = inner, Outer = outer, Dot = dot, Reading = reading };
        }

        private void OnFrame(object? sender, object e) => Update();

        private void Update()
        {
            // As the trigger meter reads them: XInput and Windows.Gaming.Input while Scarlett is in front, whichever is further out.
            double lx = 0, ly = 0, rx = 0, ry = 0;
            for (uint slot = 0; slot < 4; slot++)
                if (XInputGetState(slot, out var x) == 0)
                {
                    Further(ref lx, ref ly, x.LX / 32767.0, x.LY / 32767.0);
                    Further(ref rx, ref ry, x.RX / 32767.0, x.RY / 32767.0);
                }
            foreach (var pad in Gamepad.Gamepads)
            {
                var r = pad.GetCurrentReading();
                Further(ref lx, ref ly, r.LeftThumbstickX, r.LeftThumbstickY);
                Further(ref rx, ref ry, r.RightThumbstickX, r.RightThumbstickY);
            }
            // A PlayStation pad reads from its own reports, whatever is in front (DualSenseInput), as everywhere else.
            var dualsense = DualSenseInput.Current;
            Further(ref lx, ref ly, dualsense.X, dualsense.Y);
            Further(ref rx, ref ry, dualsense.RightX, dualsense.RightY);
            // Behind a game (the in-game menu) only the controller's raw reports reach Scarlett, and only the left stick
            // is decoded from them; the right stick then stays centred.
            if (lx == 0 && ly == 0) { var raw = BackgroundGamepad.Current; lx = raw.X; ly = raw.Y; }
            var zones = _zones();
            if (_left != null) { Show(_left, lx, ly, zones.Of(true)); _sticks?.Invoke(true, lx, ly, zones.Of(true)); }
            if (_right != null) { Show(_right, rx, ry, zones.Of(false)); _sticks?.Invoke(false, rx, ry, zones.Of(false)); }
            var emphasis = _emphasis?.Invoke();
            if (!_emphasisDrawn || !Nullable.Equals(emphasis, _shownEmphasis))
            {
                _emphasisDrawn = true;
                _shownEmphasis = emphasis;
                Emphasise(_left, true, emphasis);
                Emphasise(_right, false, emphasis);
            }
        }

        /// <summary>The stick of the value being changed stays bright with that ring bolder; the other stick is dimmed.</summary>
        private static void Emphasise(Pad? pad, bool left, (bool Left, bool Outer)? emphasis)
        {
            if (pad == null) return;
            bool picked = emphasis is { } e && e.Left == left;
            bool outer = emphasis is { Outer: true };
            pad.Stack.Opacity = emphasis == null || picked ? 1 : 0.45;
            pad.Outer.StrokeThickness = picked && outer ? 4 : 2;
            pad.Inner.StrokeThickness = picked && !outer ? 4 : 2;
            pad.Inner.Stroke = picked && !outer ? DotBrush : RingBrush;
        }

        private static void Further(ref double x, ref double y, double nx, double ny)
        {
            if (nx * nx + ny * ny > x * x + y * y) { x = nx; y = ny; }
        }

        private void Show(Pad pad, double x, double y, (int Inner, int Outer) zone)
        {
            double inner = _size - 12;
            double length = Math.Sqrt(x * x + y * y);
            // A stick reads a little past 1 in its corners; the picture keeps the dot on the circle.
            if (length > 1) { x /= length; y /= length; length = 1; }
            pad.Outer.Width = pad.Outer.Height = Math.Max(4, inner * zone.Outer / 100.0);
            pad.Inner.Width = pad.Inner.Height = Math.Max(0, inner * zone.Inner / 100.0);
            pad.Inner.Visibility = zone.Inner > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (pad.Dot.RenderTransform is TranslateTransform t)
            {
                double radius = (inner - pad.Dot.Width) / 2;
                t.X = x * radius;
                t.Y = -y * radius;
            }
            // Full tilt as the dead zones page's pulse counts it, so the dot turns as the controller pulses.
            bool full = length >= StickRingTracker.FullTilt;
            pad.Dot.Fill = full ? AccentBrush : DotBrush;
            pad.Reading.Text = $"{Math.Round(length * 100):0}%";
            pad.Reading.Foreground = full ? AccentBrush : DotBrush;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LX, LY, RX, RY; }
        [DllImport("xinput1_4.dll")] private static extern int XInputGetState(uint slot, out XInputState state);
    }

    /// <summary>
    /// Short pulses in one grip for the stick dead zones page: the left grip motor for the left stick, the right for the
    /// right. Each pulse stops itself (on a timer, not on frames, so it ends even if the page goes); overlapping pulses
    /// keep the stronger and the later end. Sent through XInput, as SliderMotion's clicks are, so it reaches the
    /// controller with a game in front too and the chip's vibration strength scales it.
    /// </summary>
    internal static class StickPulse
    {
        private static readonly object Lock = new();
        private static double _left, _right;
        private static long _leftUntil, _rightUntil;

        /// <summary>A pulse of <paramref name="strength"/> (0–1 of a full request) for <paramref name="ms"/> milliseconds in one grip.</summary>
        public static void Pulse(bool left, double strength, int ms)
        {
            long now = Environment.TickCount64;
            lock (Lock)
            {
                if (left)
                {
                    _left = now < _leftUntil ? Math.Max(_left, strength) : strength;
                    _leftUntil = Math.Max(_leftUntil, now + ms);
                }
                else
                {
                    _right = now < _rightUntil ? Math.Max(_right, strength) : strength;
                    _rightUntil = Math.Max(_rightUntil, now + ms);
                }
                Send(now);
            }
            _ = Task.Delay(ms + 5).ContinueWith(_ => Expire());
        }

        /// <summary>Both grips off now (the page was left).</summary>
        public static void Stop()
        {
            lock (Lock)
            {
                _left = _right = 0;
                _leftUntil = _rightUntil = 0;
                Write(0, 0);
            }
        }

        private static void Expire()
        {
            long now = Environment.TickCount64;
            lock (Lock)
            {
                Send(now);
                // A later pulse still running has its own timer; this one only makes sure nothing is left on.
                long next = Math.Max(_leftUntil, _rightUntil) - now;
                if (next > 0) _ = Task.Delay((int)Math.Min(next + 5, 1000)).ContinueWith(_ => Expire());
            }
        }

        private static void Send(long now)
        {
            double l = now < _leftUntil ? _left : 0, r = now < _rightUntil ? _right : 0;
            Write(l, r);
        }

        private static void Write(double left, double right)
        {
            var v = new XInputVibration { Left = (ushort)(Math.Clamp(left, 0, 1) * 65535), Right = (ushort)(Math.Clamp(right, 0, 1) * 65535) };
            for (uint slot = 0; slot < 4; slot++) XInputSetState(slot, ref v);
        }

        [StructLayout(LayoutKind.Sequential)] private struct XInputVibration { public ushort Left, Right; }
        [DllImport("xinput1_4.dll")] private static extern int XInputSetState(uint slot, ref XInputVibration vibration);
    }
}
