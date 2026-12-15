using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Layout.Rendering;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Scarlett.Controls
{
    public enum PanelSide { Left, Right, Full }

    /// <summary>
    /// A sliding panel holding a title, optional extra content and a <see cref="PadList"/>.
    /// The shell keeps a stack of these; the top one receives controller input. Its side and width are its own; what is
    /// inside it is arranged from Scarlett Default's panel layout (Themes/scarlett.default/layouts/panel.json, drawn by
    /// <see cref="PanelArrangement"/>).
    /// </summary>
    public sealed class PadPanel : Grid
    {
        public PadList List { get; }
        public PanelSide Side { get; }
        private readonly TextBlock _title = new() { FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold, TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2 };
        private readonly TextBlock _eyebrow = new() { FontSize = TypeRamp.BodySmall, Opacity = 0.65 };
        private readonly ContentPresenter _extra = new();
        private readonly StackPanel _head = new() { Spacing = 4 };
        private readonly StackPanel _hints = new() { Orientation = Orientation.Horizontal, Spacing = 20 };
        /// <summary>The panel layout this panel was drawn from: the rows it resizes and the place a body takes.</summary>
        private readonly PanelArrangement.Drawing _layout;

        /// <summary>B pressed. Default: close this panel.</summary>
        public Action? Back { get; set; }
        /// <summary>Extra buttons for this panel (X, Y, LT, RT...). Return true if handled.</summary>
        public Func<PadButton, bool>? ExtraInput { get; set; }
        /// <summary>Inside Settings: drawn in the preview pane when the page has no list row of its own.</summary>
        public Func<UIElement>? Preview { get; set; }
        /// <summary>Inside Settings: button hints for this page instead of the defaults.</summary>
        public (string Glyph, string Label)[]? SettingsHints { get; set; }
        /// <summary>
        /// Inside Settings, for a page whose body draws its own focus (a category page with a body of its own): called
        /// with true when the page gets the controller focus, false when the sidebar takes it.
        /// </summary>
        public Action<bool>? FocusChanged { get; set; }
        /// <summary>The body was touched: the host should give this page the controller focus (see <see cref="RequestFocus"/>).</summary>
        public event Action? FocusRequested;
        public event Action? Closed;

        private float HiddenOffset => Side switch { PanelSide.Left => -440, PanelSide.Right => 440, _ => 0 };

        public PadPanel(PanelSide side, string eyebrow, string title, double width = 400, bool settingsRows = false)
        {
            List = new PadList(settingsRows);
            Side = side;
            Background = new SolidColorBrush(Palette.Alpha(Palette.Surface, 0xF5));
            Padding = side == PanelSide.Full ? new Thickness(120, 56, 120, 32) : new Thickness(24, 40, 24, 28);
            if (side != PanelSide.Full)
            {
                Width = width;
                HorizontalAlignment = side == PanelSide.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            }

            _eyebrow.Text = eyebrow;
            if (string.IsNullOrEmpty(eyebrow)) _eyebrow.Visibility = Visibility.Collapsed;
            _title.Text = title;
            _head.Children.Add(_eyebrow);
            _head.Children.Add(_title);
            // The title, the extra content, the list and the hints, where the panel layout puts them.
            _layout = PanelArrangement.Arrange(this, _head, _extra, List, _hints);
            SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));

            Opacity = 0;
            Translation = new Vector3(HiddenOffset, side == PanelSide.Full ? 30 : 0, 0);
            OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            TranslationTransition = new Vector3Transition { Duration = Motion.Normal };
        }

        public string Title { get => _title.Text; set => _title.Text = value; }

        public UIElement? Extra { get => _extra.Content as UIElement; set => _extra.Content = value; }
        public FrameworkElement? Body { get; private set; }

        /// <summary>The panel's body instead of its list, in the list's place; a second call replaces the body set before.</summary>
        public void SetBody(FrameworkElement body)
        {
            if (Body != null) Children.Remove(Body);
            Body = body;
            Children.Remove(List);
            PanelArrangement.Place(body, _layout.Frame.ListNode.Placement);
            Children.Add(body);
            _hints.HorizontalAlignment = HorizontalAlignment.Right;
        }

        /// <summary>A body of its own was touched: ask the host (Settings) to move the controller focus to this page.</summary>
        public void RequestFocus() => FocusRequested?.Invoke();

        public void SetListPreview(FrameworkElement preview)
        {
            var columns = new Grid { ColumnSpacing = 24 };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            SetBody(columns);
            columns.Children.Add(List);
            SetRow(List, 0);
            SetColumn(preview, 1);
            columns.Children.Add(preview);
        }

        /// <summary>Leave the eyebrow and title out (a body that draws its own head, like Settings).</summary>
        public void HideHead() => _head.Visibility = Visibility.Collapsed;

        public void Embed()
        {
            OpacityTransition = null;
            TranslationTransition = null;
            Padding = new Thickness(0);
            Background = null;
            _head.Visibility = Visibility.Collapsed;
            _hints.Visibility = Visibility.Collapsed;
            // With its list hidden, the extra content gets the room the list had.
            if (List.Visibility == Visibility.Collapsed)
            {
                RowDefinitions[_layout.Frame.ExtraRow].Height = new GridLength(1, GridUnitType.Star);
                RowDefinitions[_layout.Frame.ListRow].Height = GridLength.Auto;
            }
            Show();
        }

        public void SetHints(params (string Glyph, string Label)[] hints)
        {
            _hints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                sp.Children.Add(Glyph(g));
                sp.Children.Add(new TextBlock { Text = l, FontSize = TypeRamp.BodySmall, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center });
                _hints.Children.Add(IsBackGlyph(g) ? BackHint(sp) : sp);
            }
        }

        /// <summary>A hint for B, alone or as one of its keys ("← / B", "A / B").</summary>
        internal static bool IsBackGlyph(string glyph)
        {
            foreach (var part in glyph.Split('/'))
                if (part.Trim() == "B") return true;
            return false;
        }

        /// <summary>
        /// The B hint (Back, Close settings, Done, Not now...) can be clicked or touched: it does what B does here. With a
        /// mouse and keyboard there is otherwise nothing to click to leave a full-screen panel such as Settings, which
        /// covers the shade a click outside a side panel closes it with.
        /// </summary>
        private Border BackHint(UIElement content)
        {
            var rest = new SolidColorBrush(Colors.Transparent);
            var hover = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Subtle));
            var hint = new Border
            {
                Child = content,
                CornerRadius = Shape.CornerXXL,
                Padding = Metrics.Hint.ChipInset,
                Margin = Metrics.Hint.ChipOutset,
                // Transparent rather than none, so the whole chip takes the click and not only the glyph and the text.
                Background = rest,
            };
            hint.PointerEntered += (_, _) => hint.Background = hover;
            hint.PointerExited += (_, _) => hint.Background = rest;
            hint.Tapped += (_, e) =>
            {
                e.Handled = true;
                // As a B press on the panel stack: this panel's own B first (Settings goes back a page), then Back.
                if (!Handle(PadButton.B)) Back?.Invoke();
            };
            return hint;
        }

        /// <summary>A white outline controller glyph (A, B, X, Y as circles; LB/RB/LT/RT as pills) —
        /// the PlayStation pad's own faces while one is connected (see <see cref="PadFace"/>).</summary>
        public static FrameworkElement Glyph(string g)
        {
            if (PadFace.PlayStation) g = PadFace.RemapText(g);
            bool round = g.Length == 1;
            var border = new Border
            {
                BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Glyph)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = round ? Shape.PillCorner(22) : Shape.CornerSmall,
                Height = 22,
                MinWidth = round ? 22 : 32,
                Padding = new Thickness(round ? 0 : 6, 0, round ? 0 : 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            border.Child = PlayStationGlyphs.Face(g) ?? PlayStationGlyphs.Symbol(g)
                ?? (g == "≡"
                ? new FontIcon { Glyph = "", FontSize = TypeRamp.Caption }
                : g == "⊞" ? new FontIcon { Glyph = "\uE9E9", FontSize = TypeRamp.Caption } // Command Center (Segoe Fluent: Equalizer)
                : g == "⧉" ? new FontIcon { Glyph = "", FontSize = TypeRamp.Caption }
                : new TextBlock { Text = g, FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight });
            return border;
        }

        public void Show()
        {
            List.ResumeIcons();
            Opacity = 1;
            Translation = Vector3.Zero;
            IsHitTestVisible = true;
        }

        public void Hide()
        {
            Opacity = 0;
            Translation = new Vector3(HiddenOffset, Side == PanelSide.Full ? 30 : 0, 0);
            IsHitTestVisible = false;
            List.CancelIcons();
            Closed?.Invoke();
        }

        public bool Handle(PadButton b)
        {
            // A row picked up to be moved has every press until it is put down (B puts it back: PadList.RowHeld).
            if (List.RowHeld)
            {
                List.Handle(b);
                return true;
            }
            if (ExtraInput?.Invoke(b) == true) return true;
            if (b == PadButton.B) { if (Back != null) Back(); else return false; return true; }
            return List.Handle(b);
        }
    }
}
