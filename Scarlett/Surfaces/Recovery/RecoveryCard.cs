using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using Windows.UI;

namespace Scarlett.Surfaces.Recovery
{
    /// <summary>One button of a recovery card: what it says, a line under it, and what it does.</summary>
    internal sealed record RecoveryChoice(string Label, string? Detail, Action Invoke);

    /// <summary>
    /// Scarlett's own card for getting back from a broken theme (docs/theme-packages.md, sections 4 to 6): safe mode's
    /// page, which fills the screen, and the recovery panel, the theme preview's dialog and the Keep theme prompt, each over
    /// a shade. Built in code from <see cref="RecoveryLook"/> only,
    /// never from a layout, the token statics or the application's resources, so a theme can't move, hide or recolour
    /// it. It sits above everything in the shell's root and takes every press while it is open: Up and Down move
    /// between its buttons, A presses one, B is <c>back</c> when the card has one. Touch and a mouse work too. UI
    /// thread only.
    /// </summary>
    internal sealed class RecoveryCard
    {
        /// <summary>The layer safe mode's page and the recovery panel sit on: above everything, the preview's screens included.</summary>
        public const int TopLayer = 100000;

        /// <summary>The layer the theme preview's dialog and the Keep theme prompt sit on: above every panel, below the recovery panel.</summary>
        public const int PreviewLayer = 95000;

        private readonly Grid _root;
        private readonly int _zIndex;
        private TextBlock? _body;
        private Grid? _layer;
        private readonly List<Border> _buttons = new();
        private IReadOnlyList<RecoveryChoice> _choices = Array.Empty<RecoveryChoice>();
        private Action? _back;
        private int _cursor;

        private static readonly FontFamily Font = new("Segoe UI Variable");

        /// <param name="root">The shell's root grid: the card goes on top of all of it.</param>
        /// <param name="zIndex">Its layer in <paramref name="root"/>: <see cref="TopLayer"/>, or <see cref="PreviewLayer"/> for the preview's screens.</param>
        public RecoveryCard(Grid root, int zIndex = TopLayer)
        {
            _root = root;
            _zIndex = zIndex;
        }

        /// <summary>The card is up.</summary>
        public bool IsOpen => _layer != null;

        /// <summary>
        /// Shows the card, or puts new content in the one showing: <paramref name="fullScreen"/> for safe mode's page
        /// (an opaque screen), otherwise a panel over a shade. The cursor starts on the first button.
        /// </summary>
        public void Show(bool fullScreen, string title, string body, IReadOnlyList<RecoveryChoice> choices, Action? back)
        {
            Close();
            _choices = choices;
            _back = back;
            _cursor = 0;

            var stack = new StackPanel { Spacing = RecoveryLook.Gap };
            stack.Children.Add(new TextBlock
            {
                Text = title, FontFamily = Font, FontSize = RecoveryLook.TitleSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Paint(RecoveryLook.Text), TextWrapping = TextWrapping.WrapWholeWords, IsTextScaleFactorEnabled = false,
            });
            stack.Children.Add(_body = new TextBlock
            {
                Text = body, FontFamily = Font, FontSize = RecoveryLook.BodySize, Foreground = Paint(RecoveryLook.TextSecondary),
                TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, 0, 0, RecoveryLook.Gap), IsTextScaleFactorEnabled = false,
            });
            _buttons.Clear();
            for (int i = 0; i < choices.Count; i++)
            {
                var button = Button(choices[i]);
                int index = i;
                button.Tapped += (_, e) => { e.Handled = true; Choose(index); };
                button.PointerEntered += (_, _) => MoveTo(index);
                _buttons.Add(button);
                stack.Children.Add(button);
            }

            var card = new Border
            {
                Background = Paint(RecoveryLook.Surface), CornerRadius = new CornerRadius(RecoveryLook.CardRadius), Padding = new Thickness(RecoveryLook.Padding),
                Width = RecoveryLook.CardWidth, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = stack,
            };
            card.Tapped += (_, e) => e.Handled = true;
            _layer = new Grid
            {
                Background = fullScreen ? Paint(RecoveryLook.Background) : Paint(RecoveryLook.Shade, RecoveryLook.ScrimAlpha),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                Children = { card },
            };
            // A tap on the shade is Cancel, as B is; nothing behind the card can be reached.
            _layer.Tapped += (_, _) => { if (!fullScreen) _back?.Invoke(); };
            Canvas.SetZIndex(_layer, _zIndex);
            _root.Children.Add(_layer);
            Repaint();
        }

        /// <summary>Takes the card down.</summary>
        public void Close()
        {
            if (_layer == null) return;
            _root.Children.Remove(_layer);
            _layer = null;
            _body = null;
            _buttons.Clear();
        }

        /// <summary>Puts new text under the title of the card showing (the Keep theme prompt's countdown).</summary>
        public void SetBody(string body)
        {
            if (_body != null) _body.Text = body;
        }

        /// <summary>A press while the card is up: it takes every one.</summary>
        public void Press(PadButton button)
        {
            switch (button)
            {
                case PadButton.Up: MoveTo(Math.Max(0, _cursor - 1), sound: true); break;
                case PadButton.Down: MoveTo(Math.Min(_buttons.Count - 1, _cursor + 1), sound: true); break;
                case PadButton.A: Choose(_cursor); break;
                case PadButton.B: _back?.Invoke(); break;
            }
        }

        private void Choose(int index)
        {
            if (index < 0 || index >= _choices.Count) return;
            UiSound.Play(ElementSoundKind.Invoke);
            _choices[index].Invoke();
        }

        private void MoveTo(int index, bool sound = false)
        {
            if (index == _cursor || index < 0 || index >= _buttons.Count) return;
            _cursor = index;
            if (sound) UiSound.Play(ElementSoundKind.Focus);
            Repaint();
        }

        /// <summary>The focused button in the focused colours with the ring; the others plain, with a ring as wide in nothing, so nothing moves.</summary>
        private void Repaint()
        {
            for (int i = 0; i < _buttons.Count; i++)
            {
                bool focused = i == _cursor;
                _buttons[i].Background = Paint(focused ? RecoveryLook.SurfaceFocused : RecoveryLook.SurfaceRaised);
                _buttons[i].BorderBrush = focused ? Paint(RecoveryLook.FocusRing) : Paint(RecoveryLook.SurfaceRaised, 0);
            }
        }

        private static Border Button(RecoveryChoice choice)
        {
            var lines = new StackPanel { Spacing = 2 };
            lines.Children.Add(new TextBlock
            {
                Text = choice.Label, FontFamily = Font, FontSize = RecoveryLook.ButtonSize, Foreground = Paint(RecoveryLook.Text),
                TextWrapping = TextWrapping.WrapWholeWords, IsTextScaleFactorEnabled = false,
            });
            if (!string.IsNullOrEmpty(choice.Detail))
                lines.Children.Add(new TextBlock
                {
                    Text = choice.Detail, FontFamily = Font, FontSize = RecoveryLook.DetailSize, Foreground = Paint(RecoveryLook.TextSecondary),
                    TextWrapping = TextWrapping.WrapWholeWords, IsTextScaleFactorEnabled = false,
                });
            var button = new Border
            {
                CornerRadius = new CornerRadius(RecoveryLook.ButtonRadius), BorderThickness = new Thickness(RecoveryLook.FocusRingWidth),
                Padding = new Thickness(16, 12, 16, 12), Child = lines,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, choice.Label);
            return button;
        }

        private static SolidColorBrush Paint(uint argb, byte? alpha = null) =>
            new(Color.FromArgb(alpha ?? (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
    }
}
