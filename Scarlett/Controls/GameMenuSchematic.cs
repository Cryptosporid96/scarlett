using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Theming;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// A small drawing of the menu over a game (Settings → Appearance → Menu layout), in the style of
    /// <see cref="SettingsHub.Schematic"/>: tabs along a bar at the top, or down a rail on the left, over the Game tab
    /// (title, Resume with three action tiles under it, the quick tiles led by Power, and the Switch to shelf).
    /// </summary>
    internal static class GameMenuSchematic
    {
        internal static FrameworkElement Draw(bool rail)
        {
            static Border Block(double opacity, double radius = 3) => new()
            {
                CornerRadius = new CornerRadius(radius),
                Background = new SolidColorBrush(ColorHelper.FromArgb((byte)(255 * opacity), 46, 52, 48)), // tokens: local (schematic block grey, not in the token tables)
            };
            static Border Light(double width, double height, byte alpha = Theming.Opacity.Text) => new()
            {
                Width = width, Height = height, CornerRadius = Shape.PillCorner(height), HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Palette.LightAt(alpha)),
            };
            static Border Mark(double width, double height) => new()
            {
                Width = width, Height = height, CornerRadius = Shape.PillCorner(System.Math.Min(width, height)),
                Background = new SolidColorBrush(Palette.Text),
            };
            // Resume wide and green, with Home, Suspend and Close game as three tiles under it.
            static Grid Actions(double resume, double tile)
            {
                var grid = new Grid { ColumnSpacing = 3, RowSpacing = 3, VerticalAlignment = VerticalAlignment.Top };
                for (int c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(resume) });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(tile) });
                var go = Block(1);
                go.Background = Palette.AccentBrush;
                Grid.SetColumnSpan(go, 3);
                grid.Children.Add(go);
                for (int c = 0; c < 3; c++)
                {
                    var b = Block(0.8);
                    b.Child = new Border
                    {
                        Width = 5, Height = 5, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, // tokens: local (drawing geometry: a 5 px icon mark)
                        Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Half)),
                    };
                    Grid.SetRow(b, 1);
                    Grid.SetColumn(b, c);
                    grid.Children.Add(b);
                }
                return grid;
            }
            // The quick tiles, four across: Power first and two wide, with its four mode marks.
            static Grid Tiles(double height)
            {
                var grid = new Grid { ColumnSpacing = 3, RowSpacing = 3, VerticalAlignment = VerticalAlignment.Top };
                for (int c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
                for (int r = 0; r < 2; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
                var power = Block(0.75, 3);
                var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
                for (int m = 0; m < 4; m++)
                    marks.Children.Add(new Border
                    {
                        Width = 5, Height = 2, CornerRadius = Shape.PillCorner(2),
                        Background = m == 1 ? Palette.AccentBrush : new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)),
                    });
                power.Child = marks;
                Grid.SetColumnSpan(power, 2);
                grid.Children.Add(power);
                for (int i = 2; i < 7; i++)
                {
                    var tile = Block(0.75, 3);
                    tile.Child = new Border
                    {
                        Height = 2, Margin = new Thickness(3, 0, 3, 4), VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = Shape.PillCorner(2),
                        Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Half)),
                    };
                    Grid.SetColumn(tile, i % 4);
                    Grid.SetRow(tile, i / 4);
                    grid.Children.Add(tile);
                }
                return grid;
            }
            static StackPanel Shelf()
            {
                var shelf = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Bottom };
                for (int i = 0; i < 3; i++)
                {
                    var card = Block(i == 2 ? 0.55 : 0.85, 3);
                    card.Width = 40;
                    card.Height = 22;
                    shelf.Children.Add(card);
                }
                return shelf;
            }

            var screen = new Grid();
            if (!rail)
            {
                // The top bar: a chip, the tab icons with a dot under the current one, the clock.
                screen.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
                screen.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var bar = new Grid();
                bar.Children.Add(Light(20, 6, Theming.Opacity.FocusDim));
                var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, HorizontalAlignment = HorizontalAlignment.Center };
                for (int i = 0; i < 4; i++)
                {
                    var tab = new StackPanel { Spacing = 2 };
                    var icon = Light(8, 8, i == 0 ? (byte)0xF0 : Theming.Opacity.FocusDim);
                    icon.CornerRadius = new CornerRadius(2); // tokens: local (drawing geometry: an 8 px tab icon)
                    tab.Children.Add(icon);
                    var dot = Mark(3, 3);
                    dot.HorizontalAlignment = HorizontalAlignment.Center;
                    dot.Opacity = i == 0 ? 1 : 0;
                    tab.Children.Add(dot);
                    tabs.Children.Add(tab);
                }
                bar.Children.Add(tabs);
                var clock = Light(18, 5, Theming.Opacity.FocusDim);
                clock.HorizontalAlignment = HorizontalAlignment.Right;
                bar.Children.Add(clock);
                screen.Children.Add(bar);

                var body = new Grid { ColumnSpacing = 10, RowSpacing = 6, Margin = new Thickness(4, 8, 0, 0) };
                Grid.SetRow(body, 1);
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var title = Light(70, 8);
                Grid.SetColumnSpan(title, 2);
                body.Children.Add(title);
                var actions = Actions(16, 30);
                Grid.SetRow(actions, 1);
                body.Children.Add(actions);
                var tiles = Tiles(23);
                Grid.SetRow(tiles, 1);
                Grid.SetColumn(tiles, 1);
                body.Children.Add(tiles);
                var shelf = Shelf();
                Grid.SetRow(shelf, 2);
                Grid.SetColumnSpan(shelf, 2);
                body.Children.Add(shelf);
                screen.Children.Add(body);
            }
            else
            {
                // The side rail: the tabs stacked with a bar beside the current one; the top line and the tab beside it.
                screen.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                screen.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var railBack = new Border
                {
                    CornerRadius = new CornerRadius(4), // tokens: local (drawing geometry: the drawn rail's corner)
                    Background = new SolidColorBrush(Palette.Background),
                    BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)),
                    BorderThickness = new Thickness(0, 0, 1, 0),
                };
                screen.Children.Add(railBack);
                var icons = new StackPanel { Spacing = 7, Margin = new Thickness(0, 10, 0, 0) };
                for (int i = 0; i < 4; i++)
                {
                    var row = new Grid { Height = 12 };
                    var icon = Light(10, 8, i == 0 ? (byte)0xF0 : Theming.Opacity.FocusDim);
                    icon.HorizontalAlignment = HorizontalAlignment.Center;
                    icon.CornerRadius = new CornerRadius(2); // tokens: local (drawing geometry: an 8 px tab icon)
                    row.Children.Add(icon);
                    if (i == 0)
                    {
                        var bar = Mark(2, 12);
                        bar.HorizontalAlignment = HorizontalAlignment.Left;
                        row.Children.Add(bar);
                    }
                    icons.Children.Add(row);
                }
                screen.Children.Add(icons);
                var clock = Light(14, 4, Theming.Opacity.FocusDim);
                clock.HorizontalAlignment = HorizontalAlignment.Center;
                clock.VerticalAlignment = VerticalAlignment.Bottom;
                clock.Margin = new Thickness(0, 0, 0, 6);
                screen.Children.Add(clock);

                var main = new Grid { Margin = new Thickness(10, 0, 0, 0), RowSpacing = 6 };
                Grid.SetColumn(main, 1);
                main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
                main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                main.Children.Add(Light(46, 5, Theming.Opacity.FocusDim));

                var hero = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                var art = Block(1, 4);
                art.Width = 22;
                art.Height = 22;
                art.Background = new SolidColorBrush(ColorHelper.FromArgb(255, 56, 83, 66)); // tokens: local (sample game art)
                hero.Children.Add(art);
                var title = Light(58, 7);
                title.VerticalAlignment = VerticalAlignment.Center;
                hero.Children.Add(title);
                Grid.SetRow(hero, 1);
                main.Children.Add(hero);

                var body = new Grid { ColumnSpacing = 8 };
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                body.Children.Add(Actions(14, 26));
                var tiles = Tiles(20);
                Grid.SetColumn(tiles, 1);
                body.Children.Add(tiles);
                Grid.SetRow(body, 2);
                main.Children.Add(body);
                var shelf = Shelf();
                Grid.SetRow(shelf, 3);
                main.Children.Add(shelf);
                screen.Children.Add(main);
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
    }
}
