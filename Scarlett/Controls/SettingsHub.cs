using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// The tiles of the Settings hub: one per category, four to a row in reading order (a short last row stays
    /// left-aligned so the tiles keep their columns). Each tile shows the category's glyph, name and live summary.
    /// The rows share the height they get, so the grid never scrolls; below <see cref="CompactRow"/> per row the tiles
    /// switch to tighter padding and smaller type (larger interface sizes).
    /// </summary>
    internal sealed class SettingsHub : Grid
    {
        internal const int Columns = 4;
        private static double CompactRow => Metrics.Settings.HubCompactRow;
        private static SolidColorBrush TileBackground => Palette.SharedPaint(Palette.Surface);
        private static SolidColorBrush FocusedBackground => Palette.SharedPaint(Palette.SurfaceFocused);

        private sealed record Tile(Border Card, FontIcon Glyph, FitText Name, TextBlock Summary, Grid Content);

        private readonly List<Tile> _tiles = new();
        private bool _compact;
        /// <summary>The column ↑/↓ aim for: the column of the last ←/→ move, kept across a short last row.</summary>
        private int _column;

        public int Index { get; private set; } = -1;

        /// <summary>The tiles are on screen (a category page isn't open over them): only then does the focused name scroll.</summary>
        public bool Shown
        {
            get => _shown;
            set
            {
                _shown = value;
                if (Index >= 0 && Index < _tiles.Count) _tiles[Index].Name.Focused = value;
            }
        }
        private bool _shown = true;
        public int Count => _tiles.Count;
        /// <summary>A tile was tapped (after it took the focus): open it.</summary>
        public event Action<int>? TileInvoked;

        public SettingsHub()
        {
            SizeChanged += (_, _) => Fit();
        }

        /// <summary>Lay the tiles out again: name, glyph and summary per tile, the focus on <paramref name="focus"/>.</summary>
        public void SetTiles(IReadOnlyList<(string Name, string Glyph, string Summary)> tiles, int focus)
        {
            Children.Clear();
            RowDefinitions.Clear();
            ColumnDefinitions.Clear();
            _tiles.Clear();
            for (int c = 0; c < Columns; c++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int rows = Math.Max(1, (tiles.Count + Columns - 1) / Columns);
            for (int r = 0; r < rows; r++) RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < tiles.Count; i++)
            {
                var tile = MakeTile(tiles[i].Name, tiles[i].Glyph);
                SetSummary(tile, tiles[i].Summary);
                SetRow(tile.Card, i / Columns);
                SetColumn(tile.Card, i % Columns);
                int index = i;
                tile.Card.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    Focus(index, sound: false);
                    TileInvoked?.Invoke(index);
                };
                _tiles.Add(tile);
                Children.Add(tile.Card);
            }
            Index = -1;
            ApplyCompact(_compact, force: true);
            Focus(Math.Clamp(focus, 0, Math.Max(0, tiles.Count - 1)), sound: false);
        }

        public void SetSummary(int i, string summary)
        {
            if (i >= 0 && i < _tiles.Count) SetSummary(_tiles[i], summary);
        }

        private static void SetSummary(Tile tile, string summary)
        {
            string text = Wrappable(summary);
            if (tile.Summary.Text == text) return;
            tile.Summary.Text = text;
            tile.Summary.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>
        /// A summary ("On · Pauses games · Hold: Task View") made to wrap only between its parts: spaces inside a part
        /// become non-breaking (except after a comma, so a long list can still wrap), and the separator sticks to the
        /// part before it.
        /// </summary>
        private static string Wrappable(string summary)
        {
            if (string.IsNullOrEmpty(summary)) return "";
            var parts = summary.Split(" · ").Select(part => part.Replace(", ", ",\u0001").Replace(' ', ' ').Replace('\u0001', ' '));
            return string.Join(" · ", parts);
        }

        private Tile MakeTile(string name, string glyph)
        {
            var icon = new FontIcon { Glyph = glyph, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            // One line with "…"; on the focused tile a name that doesn't fit scrolls (the tile can't grow).
            var title = new FitText { Overflow = TextOverflow.Scroll };
            title.Block.Text = name;
            title.Block.FontWeight = TypeRamp.SemiBold;
            var summary = new TextBlock
            {
                Opacity = 0.72, MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 4, Children = { title, summary } };
            var content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(icon);
            SetRow(text, 1);
            content.Children.Add(text);
            var card = new Border
            {
                Background = TileBackground,
                CornerRadius = Shape.CornerLarge,
                BorderThickness = Shape.FocusRingThickness,
                BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = content,
            };
            return new Tile(card, icon, title, summary, content);
        }

        /// <summary>Tighter tiles when the rows get short (125 % interface size on a 720p-class screen).</summary>
        private void Fit()
        {
            if (ActualHeight <= 0 || RowDefinitions.Count == 0) return;
            double row = (ActualHeight - RowSpacing * (RowDefinitions.Count - 1)) / RowDefinitions.Count;
            ApplyCompact(row < CompactRow);
        }

        private void ApplyCompact(bool compact, bool force = false)
        {
            if (compact == _compact && !force) return;
            _compact = compact;
            RowSpacing = ColumnSpacing = compact ? 10 : 16;
            foreach (var tile in _tiles)
            {
                tile.Content.Margin = compact ? new Thickness(14, 10, 12, 10) : new Thickness(20, 18, 18, 18);
                tile.Glyph.FontSize = compact ? TypeRamp.Title : TypeRamp.TitleLarge;
                tile.Name.Block.FontSize = compact ? TypeRamp.Subtitle : TypeRamp.TitleSmall;
                tile.Summary.FontSize = compact ? TypeRamp.Label : TypeRamp.Body;
            }
        }

        /// <summary>Move the focus to tile <paramref name="i"/> (its column becomes the one ↑/↓ keep).</summary>
        public void Focus(int i, bool sound = true) => Focus(i, i % Columns, sound);

        private void Focus(int i, int column, bool sound)
        {
            if (i < 0 || i >= _tiles.Count) return;
            _column = column;
            if (i == Index) return;
            if (Index >= 0 && Index < _tiles.Count) Draw(_tiles[Index], false);
            Index = i;
            Draw(_tiles[i], true);
            if (sound) UiSound.Play(ElementSoundKind.Focus);
        }

        private void Draw(Tile tile, bool focused)
        {
            tile.Card.Background = focused ? FocusedBackground : TileBackground;
            tile.Card.BorderBrush = focused ? Palette.FocusRingBrush : new SolidColorBrush(Colors.Transparent);
            tile.Glyph.Foreground = focused ? Palette.AccentBrush : new SolidColorBrush(Palette.Text);
            tile.Name.Focused = focused && _shown;
        }

        /// <summary>A small drawing of a Settings layout (Settings → Appearance → Settings layout): the sidebar or the tiles.</summary>
        internal static FrameworkElement Schematic(bool hub)
        {
            static Border Block(double opacity, bool focused = false, double radius = 3) => new()
            {
                CornerRadius = new CornerRadius(radius),
                Background = new SolidColorBrush(ColorHelper.FromArgb((byte)(255 * opacity), 46, 52, 48)), // tokens: local (schematic block grey, not in the token tables)
                BorderBrush = focused ? Palette.FocusRingBrush : new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(focused ? 1.5 : 0),
            };
            var screen = new Grid { RowSpacing = 8 };
            screen.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            screen.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var title = Block(1);
            title.Width = 46;
            title.HorizontalAlignment = HorizontalAlignment.Left;
            title.Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Text));
            screen.Children.Add(title);

            var body = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
            SetRow(body, 1);
            screen.Children.Add(body);
            if (hub)
            {
                for (int c = 0; c < Columns; c++) body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int r = 0; r < 3; r++) body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                for (int i = 0; i < 12; i++)
                {
                    var tile = Block(1, focused: i == 0, radius: 4);
                    var icon = new Border
                    {
                        Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(6), // tokens: local (schematic drawing geometry)
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                        Background = i == 0 ? Palette.AccentBrush : new SolidColorBrush(Palette.LightAt(Theming.Opacity.Half)),
                    };
                    tile.Child = icon;
                    SetRow(tile, i / Columns);
                    SetColumn(tile, i % Columns);
                    body.Children.Add(tile);
                }
            }
            else
            {
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.55, GridUnitType.Star) });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });
                var rail = new StackPanel { Spacing = 5 };
                for (int i = 0; i < 8; i++)
                {
                    var entry = Block(i == 0 ? 1 : 0.55, focused: i == 0);
                    entry.Height = 11;
                    rail.Children.Add(entry);
                }
                body.Children.Add(rail);
                var rows = new StackPanel { Spacing = 5 };
                for (int i = 0; i < 6; i++)
                {
                    var row = Block(1);
                    row.Height = 15;
                    rows.Children.Add(row);
                }
                SetColumn(rows, 1);
                body.Children.Add(rows);
                var preview = Block(0.7, radius: 4);
                SetColumn(preview, 2);
                body.Children.Add(preview);
            }
            return new Border
            {
                Width = 300, Height = 176, Padding = new Thickness(12),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = Shape.CornerMedium,
                Background = new SolidColorBrush(Palette.SurfaceSunken),
                BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Stronger)),
                BorderThickness = new Thickness(1),
                Child = screen,
            };
        }

        /// <summary>
        /// The D-pad in two dimensions: ←/→ stay in the row and stop at its ends; ↑/↓ keep the column. ↓ into a short
        /// last row from a column it doesn't reach lands on its last tile, and ↑ from there goes back to that column.
        /// </summary>
        public bool Handle(PadButton button)
        {
            if (Index < 0) return false;
            int row = Index / Columns, col = Index % Columns, rows = (_tiles.Count + Columns - 1) / Columns;
            switch (button)
            {
                case PadButton.Left:
                    if (col > 0) Focus(Index - 1);
                    return true;
                case PadButton.Right:
                    if (col < Columns - 1 && Index + 1 < _tiles.Count) Focus(Index + 1);
                    return true;
                case PadButton.Up:
                case PadButton.Down:
                    int target = row + (button == PadButton.Up ? -1 : 1);
                    if (target < 0 || target >= rows) return true;
                    int i = Math.Min(target * Columns + _column, _tiles.Count - 1);
                    Focus(i, _column, sound: true);
                    return true;
            }
            return false;
        }
    }
}
