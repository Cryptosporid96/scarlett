using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// The progress of handing the device to another control app (or to Scarlett): a card centred over a dimmed Scarlett
    /// with one line per step, done steps ticked, the current one with a spinning ring, later ones dimmed, and a helper
    /// line under the list for the current step. A switch can take half a minute and starts with an admin prompt that
    /// names Windows PowerShell, so it shows where it is. While it runs it takes every button (the host sends them to
    /// <see cref="Handle"/>) and every tap, and it cannot be dismissed: nothing behind it can be changed half way. It
    /// closes by itself after a success; after a failure A or B (or a tap) closes it.
    /// </summary>
    internal sealed class ControlSwitchWindow : Grid
    {
        private enum StepState { Pending, Current, Done, Failed }

        private static Color Accent => Palette.Accent;
        private static Color Failure => Palette.DangerText;
        private static SolidColorBrush Muted => Palette.SharedPaint(Palette.TextTertiary);

        private readonly (string Label, string? Help)[] _steps;
        private readonly List<(Grid Icon, TextBlock Text)> _lines = new();
        private readonly TextBlock _help = new()
        {
            FontSize = TypeRamp.Body, Foreground = Muted, TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 20,
            Visibility = Visibility.Collapsed,
        };
        /// <summary>Shown under the help once a step (past the approval) has run for <see cref="SlowAfter"/>.</summary>
        private readonly TextBlock _slow = new()
        {
            FontSize = TypeRamp.Body, Foreground = Muted, TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 20,
            Visibility = Visibility.Collapsed,
        };
        private static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(8);
        private readonly int _slowFrom;
        /// <summary>Counts step starts, so a slow note waiting for an earlier step doesn't show for a later one.</summary>
        private int _stepToken;
        private readonly StackPanel _result = new() { Orientation = Orientation.Horizontal, Spacing = 10, Visibility = Visibility.Collapsed };
        private readonly FontIcon _resultIcon = new() { FontSize = TypeRamp.TitleSmall, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _resultText = new()
        {
            FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly StackPanel _hints = new() { Orientation = Orientation.Horizontal, Spacing = 10, Visibility = Visibility.Collapsed };
        private int _current = -1;
        private bool _finished, _closeable, _closed;

        /// <summary>Called once, when the window has gone (after a success, or after A / B on a failure).</summary>
        public event Action? Closed;

        /// <param name="title">"Switching to G-Helper".</param>
        /// <param name="steps">Every planned step in order: its line, and the helper text shown while it is the current one.</param>
        /// <param name="slowNote">Shown under the list when a step runs long ("This is taking longer than usual…").</param>
        /// <param name="slowFrom">
        /// The first step that gets the slow note. Steps before it (the approval) wait for the person, not for Scarlett,
        /// and have help of their own.
        /// </param>
        public ControlSwitchWindow(string title, IReadOnlyList<(string Label, string? Help)> steps, string slowNote, int slowFrom = 0)
        {
            _slow.Text = slowNote;
            _slowFrom = slowFrom;
            _steps = new (string, string?)[steps.Count];
            for (int i = 0; i < steps.Count; i++) _steps[i] = steps[i];

            // The dim takes every tap, so nothing behind it can be touched while the switch runs.
            Background = new SolidColorBrush(Palette.ShadeAt(Theming.Opacity.Scrim));
            IsHitTestVisible = true;
            RequestedTheme = ElementTheme.Dark;
            Tapped += (_, e) =>
            {
                e.Handled = true;
                if (_closeable) Close();
            };

            var list = new StackPanel { Spacing = 12, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var (label, _) in _steps)
            {
                var icon = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
                var text = new TextBlock { Text = label, FontSize = TypeRamp.Subtitle, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center };
                var line = new Grid { ColumnSpacing = 14 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.Children.Add(icon);
                SetColumn(text, 1);
                line.Children.Add(text);
                list.Children.Add(line);
                _lines.Add((icon, text));
            }

            var hintText = new TextBlock { Text = L10n.Get("Close"), FontSize = TypeRamp.BodySmall, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
            _hints.Children.Add(PadPanel.Glyph("A"));
            _hints.Children.Add(new TextBlock { Text = "/", FontSize = TypeRamp.BodySmall, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
            _hints.Children.Add(PadPanel.Glyph("B"));
            _hints.Children.Add(hintText);
            _hints.Margin = new Thickness(0, 6, 0, 0);

            _result.Children.Add(_resultIcon);
            _result.Children.Add(_resultText);
            _result.Margin = new Thickness(0, 4, 0, 0);

            var card = new Border
            {
                Width = 540,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Palette.Alpha(Palette.Surface, 0xF5)),
                BorderBrush = new SolidColorBrush(Palette.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = Theming.Shape.CornerXXL,
                Padding = new Thickness(28, 22, 28, 22),
                Child = new StackPanel
                {
                    Spacing = 14,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = L10n.Get("PerformanceControl"), FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold,
                            CharacterSpacing = TypeRamp.OverlineSpacing, Foreground = Muted,
                        },
                        new TextBlock { Text = title, FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, -8, 0, 0) },
                        list,
                        _help,
                        _slow,
                        _result,
                        _hints,
                    },
                },
            };
            Children.Add(card);

            for (int i = 0; i < _lines.Count; i++) Draw(i, StepState.Pending);
            Opacity = 0;
            OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            card.Translation = new Vector3(0, 12, 0);
            card.TranslationTransition = new Vector3Transition { Duration = Motion.Normal };
            Loaded += (_, _) =>
            {
                Opacity = 1;
                card.Translation = Vector3.Zero;
            };
        }

        /// <summary>Step <paramref name="index"/> started: the ones before it are done. Ignored once finished.</summary>
        public void SetCurrent(int index)
        {
            if (_finished || index < 0 || index >= _lines.Count || index == _current) return;
            _current = index;
            for (int i = 0; i < _lines.Count; i++)
                Draw(i, i < index ? StepState.Done : i == index ? StepState.Current : StepState.Pending);
            string? help = _steps[index].Help;
            _help.Text = help ?? "";
            _help.Visibility = help == null ? Visibility.Collapsed : Visibility.Visible;
            _slow.Visibility = Visibility.Collapsed;
            int token = ++_stepToken;
            if (index >= _slowFrom) _ = ShowSlowLaterAsync(token);
        }

        /// <summary>Any step past the approval that is still the current one after a while says it is still working.</summary>
        private async Task ShowSlowLaterAsync(int token)
        {
            await Task.Delay(SlowAfter);
            if (token == _stepToken && !_finished && !_closed) _slow.Visibility = Visibility.Visible;
        }

        /// <summary>Everything ticked and <paramref name="result"/> shown; closes by itself after about a second.</summary>
        public async void Succeed(string result)
        {
            if (_finished) return;
            _finished = true;
            for (int i = 0; i < _lines.Count; i++) Draw(i, StepState.Done);
            _help.Visibility = Visibility.Collapsed;
            _slow.Visibility = Visibility.Collapsed;
            ShowResult("", Accent, result);
            UiSound.Play(ElementSoundKind.Invoke);
            await Task.Delay(1100);
            Close();
        }

        /// <summary>The current step marked failed and <paramref name="message"/> shown; A or B closes it.</summary>
        public void Fail(string message)
        {
            if (_finished) return;
            _finished = true;
            int failed = _current >= 0 ? _current : 0;
            for (int i = 0; i < _lines.Count; i++)
                Draw(i, i < failed ? StepState.Done : i == failed ? StepState.Failed : StepState.Pending);
            _help.Visibility = Visibility.Collapsed;
            _slow.Visibility = Visibility.Collapsed;
            ShowResult("", Failure, message);
            _hints.Visibility = Visibility.Visible;
            _closeable = true;
        }

        /// <summary>Every button while the window is up: only A or B, after a failure, do anything (close it).</summary>
        public bool Handle(PadButton button)
        {
            if (_closeable && button is PadButton.A or PadButton.B)
            {
                UiSound.Play(ElementSoundKind.Hide);
                Close();
            }
            return true;
        }

        private void ShowResult(string glyph, Color color, string text)
        {
            _resultIcon.Glyph = glyph;
            _resultIcon.Foreground = new SolidColorBrush(color);
            _resultText.Text = text;
            _result.Visibility = Visibility.Visible;
        }

        private async void Close()
        {
            if (_closed) return;
            _closed = true;
            _closeable = false;
            Opacity = 0;
            IsHitTestVisible = false;
            Closed?.Invoke();
            await Task.Delay(220);
            if (Parent is Panel host) host.Children.Remove(this);
        }

        private void Draw(int index, StepState state)
        {
            var (icon, text) = _lines[index];
            foreach (var child in icon.Children)
                if (child is ProgressRing ring) ring.IsActive = false;
            icon.Children.Clear();
            switch (state)
            {
                case StepState.Current:
                    icon.Children.Add(new ProgressRing { Width = 20, Height = 20, IsActive = true, Foreground = new SolidColorBrush(Palette.Text) });
                    break;
                case StepState.Done:
                    icon.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.Subtitle, Foreground = new SolidColorBrush(Accent) });
                    break;
                case StepState.Failed:
                    icon.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.BodyLarge, Foreground = new SolidColorBrush(Failure) });
                    break;
                default:
                    icon.Children.Add(new Ellipse
                    {
                        Width = 8, Height = 8, Fill = new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    });
                    break;
            }
            text.FontWeight = state is StepState.Current or StepState.Failed ? TypeRamp.SemiBold : TypeRamp.Regular;
            text.Opacity = state switch { StepState.Pending => 0.45, StepState.Done => 0.75, _ => 1 };
        }
    }
}
