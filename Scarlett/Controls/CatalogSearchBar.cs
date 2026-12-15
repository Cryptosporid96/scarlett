using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Scarlett.Theming;
using Windows.System;

namespace Scarlett.Controls
{
    public sealed class CatalogSearchBar : UserControl
    {
        private readonly TextBox _box = new()
        {
            FontSize = TypeRamp.Subtitle,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        private readonly Border _frame = new()
        {
            Height = 44,
            CornerRadius = Shape.PillCorner(44),
            BorderThickness = Shape.FocusRingThickness,
            Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
        };

        public string Placeholder { get => _box.PlaceholderText; set { _box.PlaceholderText = value; AutomationProperties.SetName(_box, value); } }
        public string Query => _box.Text.Trim();
        public bool IsEditing => _box.FocusState != FocusState.Unfocused;
        public event System.Action? QueryChanged;
        public event System.Action<bool>? ExitRequested;
        /// <summary>The box gained or lost focus (so the page can hide its own cursor while you type).</summary>
        public event System.Action? FocusChanged;

        private readonly Grid _row = new() { ColumnSpacing = 8, Padding = new Thickness(14, 0, 6, 0) };
        private FrameworkElement _hint;

        public CatalogSearchBar()
        {
            _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _row.ColumnDefinitions.Add(new ColumnDefinition());
            _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _row.Children.Add(new FontIcon { Glyph = "\uE721", FontSize = TypeRamp.BodyLarge, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(_box, 1);
            _row.Children.Add(_box);
            _hint = PadPanel.Glyph("Y");
            Grid.SetColumn(_hint, 2);
            _row.Children.Add(_hint);
            _frame.Child = _row;
            Content = _frame;
            SearchBoxChrome.Apply(_box);
            _box.GotFocus += (_, _) => { Highlight(); FocusChanged?.Invoke(); };
            _box.LostFocus += (_, _) => { Highlight(); FocusChanged?.Invoke(); };
            _box.TextChanged += (_, _) => QueryChanged?.Invoke();
            _box.KeyDown += OnKeyDown;
            // The bar outlives the shell it is built into, so the hint's keycap follows the pad's
            // faces as they flip, not only as the bar is drawn.
            Scarlett.Services.PadFace.Changed += OnPadFaceChanged;
            Unloaded += (_, _) => Scarlett.Services.PadFace.Changed -= OnPadFaceChanged;
        }

        /// <summary>The shell page this bar is in is torn down (a live rebuild): it stops following the pad's faces.</summary>
        public void Release() => Scarlett.Services.PadFace.Changed -= OnPadFaceChanged;

        /// <summary>Puts <paramref name="query"/> in the box, as if typed (the search a rebuilt shell puts back).</summary>
        public void SetQuery(string query) => _box.Text = query;

        /// <summary>The listener thread noticed the pad's faces flip; the hint is drawn on the UI thread's.</summary>
        private void OnPadFaceChanged() => DispatcherQueue.TryEnqueue(RefreshHint);

        private void RefreshHint()
        {
            int at = _row.Children.IndexOf(_hint);
            _hint = PadPanel.Glyph("Y");
            Grid.SetColumn(_hint, 2);
            _row.Children.RemoveAt(at);
            _row.Children.Insert(at, _hint);
        }

        public void Begin()
        {
            _box.Focus(FocusState.Keyboard);
            _box.SelectAll();
            Scarlett.Services.OnScreenKeyboard.Show();
        }

        public void Clear() => _box.Text = "";

        private bool _selected;

        /// <summary>The page's cursor is on the bar (not typing yet): ringed like a focused tile.</summary>
        public bool Selected
        {
            get => _selected;
            set { if (_selected == value) return; _selected = value; Highlight(); }
        }

        private void Highlight() => _frame.BorderBrush = _selected || IsEditing ? Palette.FocusRingBrush : new SolidColorBrush(Colors.Transparent);

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Enter or VirtualKey.Escape)) return;
            e.Handled = true;
            ExitRequested?.Invoke(e.Key == VirtualKey.Up);
        }
    }
}
