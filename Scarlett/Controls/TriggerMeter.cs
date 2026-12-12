using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Gaming.Input;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// A live picture of both triggers for choosing their actuation points. Each bar fills as far as you physically
    /// pull the trigger (the chip is told to report the whole travel while the meter is on screen), a line marks the
    /// actuation point, and the bar turns green once you're past it — the point where games will see a full press.
    /// Crossing the point gives a short click in that trigger's motor and its side of the grip, and the bar pops and flashes.
    /// </summary>
    internal sealed class TriggerMeter : Grid
    {
        private static SolidColorBrush PullBrush => Palette.SharedPaint(Palette.Text);
        private static SolidColorBrush MutedBrush => Palette.SharedPaint(Palette.TextTertiary);
        private static SolidColorBrush FullBrush => Palette.AccentBrush;
        private readonly Bar _left, _right;
        private readonly Func<(int Left, int Right)> _points;
        private bool _rendering;
        private readonly double _height;
        private bool _raw;
        private readonly bool _leftSelected, _bothSelected;

        private sealed class Bar
        {
            public required Border Fill, Marker, Frame, Flash;
            public required TextBlock Pull, Point;
            public required bool Left;
            public bool Pressed;
            public DateTime PopUntil;
        }

        private static SolidColorBrush FrameBrush => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.Strong));
        private static SolidColorBrush SelectedBrush => Palette.FocusRingBrush;
        private DateTime _buzzUntil;

        /// <param name="selected">The trigger being changed (highlighted); null for neither.</param>
        /// <param name="points">The actuation points to mark, read every frame so changes show straight away.</param>
        public TriggerMeter(bool? selected, Func<(int Left, int Right)> points, double height = 220, bool hint = true)
        {
            _points = points;
            _height = height;
            _leftSelected = selected != false;
            _bothSelected = selected == null;
            ColumnSpacing = 48;
            RowSpacing = 12;
            HorizontalAlignment = HorizontalAlignment.Center;
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _left = MakeBar("LT", 0, selected != false);
            _right = MakeBar("RT", 1, selected != true);
            if (hint)
            {
                var text = new TextBlock
                {
                    Text = L10n.Get("PullTriggerBarShowsHowFar"),
                    FontSize = TypeRamp.BodySmall, TextWrapping = TextWrapping.WrapWholeWords, MaxWidth = 320, TextAlignment = TextAlignment.Center, Foreground = MutedBrush,
                };
                SetRow(text, 1);
                SetColumnSpan(text, 2);
                Children.Add(text);
            }
            // Redrawn every display frame (up to 120 a second on the Ally), so quick taps show as they happen.
            Loaded += (_, _) =>
            {
                if (!_raw) { _raw = true; GameControllerMapping.ShowRawTriggers(true); }
                Update();
                if (!_rendering) { _rendering = true; CompositionTarget.Rendering += OnFrame; }
            };
            Unloaded += (_, _) =>
            {
                if (_rendering) { _rendering = false; CompositionTarget.Rendering -= OnFrame; }
                Vibrate(0, 0, 0, 0);
                if (_raw) { _raw = false; GameControllerMapping.ShowRawTriggers(false); }
            };
        }

        private Bar MakeBar(string name, int column, bool selected)
        {
            var stack = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Opacity = selected ? 1 : 0.55 };
            stack.Children.Add(new TextBlock { Text = name, FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            var fill = new Border { VerticalAlignment = VerticalAlignment.Top, CornerRadius = Shape.CornerSmall, Background = PullBrush, Height = 0 };
            // The marker sits across the bar at the actuation point. Pulling fills downwards, like the trigger's travel.
            var marker = new Border { VerticalAlignment = VerticalAlignment.Top, Height = 3, Margin = new Thickness(-10, 0, -10, 0), Background = FullBrush, CornerRadius = Shape.PillCorner(3) };
            // A green flash over the bar when it crosses the actuation point (fades out by itself).
            var flash = new Border
            {
                CornerRadius = Shape.CornerSmall, Background = FullBrush, Opacity = 0, IsHitTestVisible = false,
                OpacityTransition = new ScalarTransition { Duration = Motion.Slow },
            };
            var frame = new Border
            {
                Width = 64, Height = _height, CornerRadius = Shape.CornerLarge, Padding = new Thickness(4),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                BorderBrush = selected ? SelectedBrush : FrameBrush, BorderThickness = new Thickness(2),
                Child = new Grid { Children = { fill, marker, flash } },
                ScaleTransition = new Vector3Transition { Duration = Motion.Fast },
                CenterPoint = new Vector3(32, (float)_height / 2, 0),
            };
            stack.Children.Add(frame);
            var pull = new TextBlock { FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var point = new TextBlock { FontSize = TypeRamp.Label, HorizontalAlignment = HorizontalAlignment.Center, Foreground = MutedBrush };
            stack.Children.Add(pull);
            stack.Children.Add(point);
            SetColumn(stack, column);
            Children.Add(stack);
            return new Bar { Fill = fill, Marker = marker, Frame = frame, Flash = flash, Pull = pull, Point = point, Left = column == 0 };
        }

        private void OnFrame(object? sender, object e) => Update();

        private void Update()
        {
            // Each trigger on its own: XInput and Windows.Gaming.Input, while Scarlett is in front. Whichever reaches us
            // reads highest; the other reads zero.
            double lt = 0, rt = 0;
            for (uint slot = 0; slot < 4; slot++)
                if (XInputGetState(slot, out var x) == 0) { lt = Math.Max(lt, x.LeftTrigger / 255.0); rt = Math.Max(rt, x.RightTrigger / 255.0); }
            foreach (var pad in Gamepad.Gamepads)
            {
                var r = pad.GetCurrentReading();
                lt = Math.Max(lt, r.LeftTrigger); rt = Math.Max(rt, r.RightTrigger);
            }
            // A PlayStation pad reads from its own reports, whatever is in front (DualSenseInput), as everywhere else.
            var dualsense = DualSenseInput.Current;
            lt = Math.Max(lt, dualsense.LeftTrigger); rt = Math.Max(rt, dualsense.RightTrigger);
            // Behind a game (the in-game menu) only the controller's raw reports reach Scarlett, and they share one axis
            // between the triggers, so both pressed reads as neither. XInput and GameInput don't reach Scarlett there (tested).
            if (lt == 0 && rt == 0) { var raw = BackgroundGamepad.Current; lt = raw.LeftTrigger; rt = raw.RightTrigger; }
            var (lp, rp) = _points();
            Show(_left, lt, lp);
            Show(_right, rt, rp);
            if (_buzzUntil != default && DateTime.UtcNow >= _buzzUntil) { _buzzUntil = default; Vibrate(0, 0, 0, 0); }
        }

        /// <summary>The trigger just crossed its actuation point: a click in its motor and its side of the grip, and a pop.</summary>
        private void Actuated(Bar bar)
        {
            if (bar.Left) Vibrate(0.35, 0, 0.8, 0); else Vibrate(0, 0.35, 0, 0.8);
            _buzzUntil = DateTime.UtcNow.AddMilliseconds(70);
            bar.Flash.Opacity = 0.55;
            bar.Frame.Scale = new Vector3(1.08f, 1.08f, 1);
            bar.PopUntil = DateTime.UtcNow.AddMilliseconds(150);
        }

        /// <summary>
        /// Grip motors and trigger motors. Windows.Gaming.Input reaches the trigger motors while Scarlett is in front;
        /// over a game (the in-game menu) only XInput's grip motors are reachable, so the grip side still clicks.
        /// </summary>
        private static void Vibrate(double leftGrip, double rightGrip, double leftTrigger, double rightTrigger)
        {
            try
            {
                foreach (var pad in Gamepad.Gamepads)
                    pad.Vibration = new GamepadVibration { LeftMotor = leftGrip, RightMotor = rightGrip, LeftTrigger = leftTrigger, RightTrigger = rightTrigger };
                var v = new XInputVibration { Left = (ushort)(Math.Max(leftGrip, leftTrigger * 0.5) * 65535), Right = (ushort)(Math.Max(rightGrip, rightTrigger * 0.5) * 65535) };
                for (uint slot = 0; slot < 4; slot++) XInputSetState(slot, ref v);
            }
            catch (Exception ex) { DebugLogger.Log("[Triggers] vibration failed: " + ex.Message); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct XInputVibration { public ushort Left, Right; }
        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LX, LY, RX, RY; }
        [DllImport("xinput1_4.dll")] private static extern int XInputGetState(uint slot, out XInputState state);
        [DllImport("xinput1_4.dll")] private static extern int XInputSetState(uint slot, ref XInputVibration vibration);

        private void Show(Bar bar, double pull, int point)
        {
            double inner = _height - 12;
            pull = Math.Clamp(pull, 0, 1);
            // A little give on the way back out, so resting right at the line doesn't click over and over; never below
            // the trigger's resting noise, so a released trigger always lets go.
            double at = Scarlett.Models.TriggerRange.Effective(point) - 0.5;
            double release = Math.Max(at - 3, at * 0.6);
            bool pressed = bar.Pressed ? pull * 100 >= release : pull * 100 >= at;
            if (pressed && !bar.Pressed) Actuated(bar);
            if (bar.PopUntil != default && DateTime.UtcNow >= bar.PopUntil)
            {
                bar.PopUntil = default;
                bar.Flash.Opacity = 0;
                bar.Frame.Scale = Vector3.One;
            }
            if (pressed != bar.Pressed)
            {
                bar.Pressed = pressed;
                bar.Frame.BorderBrush = pressed ? FullBrush : bar.Left == _leftSelected || _bothSelected ? SelectedBrush : FrameBrush;
                bar.Frame.BorderThickness = new Thickness(pressed ? 3 : 2);
            }
            bar.Fill.Height = inner * pull;
            bar.Fill.Background = pressed ? FullBrush : PullBrush;
            bar.Marker.Margin = new Thickness(-10, Math.Clamp(inner * Scarlett.Models.TriggerRange.Effective(point) / 100.0 - 1.5, 0, inner - 3), -10, 0);
            // What the game receives: the pull scaled so the actuation point is 100%.
            double output = Math.Min(1, pull * 100 / Scarlett.Models.TriggerRange.Effective(point));
            bar.Pull.Text = pressed ? "100%" : $"{Math.Min(output * 100, 99):0}%";
            bar.Pull.Foreground = pressed ? FullBrush : PullBrush;
            bar.Point.Text = L10n.Get("ActuatesAt") + Scarlett.Models.TriggerRange.Describe(point);
        }
    }
}
