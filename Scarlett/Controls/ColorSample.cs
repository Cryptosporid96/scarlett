using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Layout.Rendering;
using Scarlett.Services;
using Scarlett.Theming;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// A small picture of a color choice, drawn with that choice's colors without applying it (Palette.Resolve): a game
    /// tile with the highlight ring around it, and a running dot, a switch that is on and a progress bar in the accent,
    /// on a surface, and for the Background row, on the background, both in that choice's colours. Settings → System →
    /// Colors and the Colors page of the update screen and setup show it.
    /// </summary>
    internal static class ColorSample
    {
        // The picture is drawn at this size and scaled to the space it gets.
        private const double Width = 320, Height = 180;

        /// <param name="background">A background choice to draw the sample on (BackgroundChoice), or null for the surface in use.</param>
        internal static FrameworkElement Create(string accent, string highlight, string? background = null)
        {
            // The Theme entry gives the theme's colours (Appearance.Resolve, PackageTokens.BackgroundOf).
            Appearance.Resolve(accent, highlight, out Color accentColor, out _, out _, out Color ring);
            var family = background == null ? null : PackageTokens.BackgroundOf(background);

            var stage = new Grid { Width = Width, Height = Height,
                Background = Palette.Paint(family == null ? Palette.Surface : Palette.Argb(family["surface"])),
                CornerRadius = Shape.CornerMedium, Padding = new Thickness(18) };
            stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stage.ColumnSpacing = 18;

            // The focused game tile: the ring sits RingGap outside the tile, as on Home.
            var tile = new Border
            {
                CornerRadius = Shape.CornerMedium,
                Background = new ImageBrush { ImageSource = new BitmapImage(ShellPreview.SampleGameArt), Stretch = Stretch.UniformToFill },
            };
            var ringBorder = new Border
            {
                BorderBrush = Palette.Paint(ring), BorderThickness = Shape.FocusRingThicknessLarge,
                CornerRadius = new CornerRadius(Shape.RingAround(Shape.RadiusMedium)),
                Padding = new Thickness(Shape.RingGap), VerticalAlignment = VerticalAlignment.Center,
                Height = 100, Child = tile,
            };
            stage.Children.Add(ringBorder);

            var column = new StackPanel { Spacing = 16, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(column, 1);
            stage.Children.Add(column);

            // The running game: a dot in the accent beside its name.
            var running = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            running.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = Shape.PillCorner(8),
                Background = Palette.Paint(accentColor), VerticalAlignment = VerticalAlignment.Center });
            running.Children.Add(new TextBlock { Text = ShellPreview.GameName, FontSize = TypeRamp.BodySmall,
                Foreground = Palette.Paint(Palette.TextStrong), TextTrimming = TextTrimming.CharacterEllipsis });
            column.Children.Add(running);

            // A switch that is on: an accent track with a dark knob on the right, like Settings draws it.
            var track = new Grid { Width = 44, Height = 22, HorizontalAlignment = HorizontalAlignment.Left };
            track.Children.Add(new Border { CornerRadius = Shape.PillCorner(22), Background = Palette.Paint(accentColor) });
            track.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = Shape.PillCorner(14), Margin = new Thickness(0, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Right, Background = Palette.Paint(Palette.TextOnAccent) });
            column.Children.Add(track);

            // A progress bar two-thirds along.
            var bar = new Grid { Height = 6 };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var trackBack = new Border { CornerRadius = Shape.PillCorner(6), Background = Palette.Paint(Palette.LightAt(Opacity.Fill)) };
            Grid.SetColumnSpan(trackBack, 2);
            bar.Children.Add(trackBack);
            bar.Children.Add(new Border { CornerRadius = Shape.PillCorner(6), Background = Palette.Paint(accentColor) });
            column.Children.Add(bar);

            // A background choice: the surface sits on the background, as a panel sits on a screen.
            FrameworkElement picture = family == null ? stage : new Border
            {
                Background = Palette.Paint(Palette.Argb(family["background"])), CornerRadius = Shape.CornerLarge,
                Padding = new Thickness(18), Child = stage,
            };
            return new Viewbox { Child = picture, Stretch = Stretch.Uniform, MaxWidth = Width * 2 };
        }
    }
}
