using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Surfaces.Recovery;
using System;
using Windows.UI;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// The theme preview's bar (docs/theme-packages.md, section 4): a strip along the top edge of the shell, "Previewing
    /// &lt;name&gt;" at the left and "View: Apply or leave" at the right, shown on every tab and over every overlay and
    /// panel while a preview is on. Scarlett draws it, never the theme: built in code from <see cref="RecoveryLook"/>
    /// only, on its own layer of the shell's root, below the preview's dialog, the Keep theme prompt and the recovery panel.
    /// A tap or a click on it opens the preview's dialog, as View does. UI thread only.
    /// </summary>
    internal sealed class PreviewBar
    {
        /// <summary>The bar's layer in the shell's root: above every panel and overlay, below Scarlett's own cards.</summary>
        public const int Layer = 90000;

        private static readonly FontFamily Font = new("Segoe UI Variable");

        private readonly Grid _root;
        private readonly Action _open;
        private Grid? _bar;

        /// <param name="root">The shell's root grid.</param>
        /// <param name="open">Opens the preview's dialog (a tap or a click on the bar).</param>
        public PreviewBar(Grid root, Action open)
        {
            _root = root;
            _open = open;
        }

        /// <summary>The bar is up.</summary>
        public bool IsShown => _bar != null;

        /// <summary>Shows the bar with these two texts ("Previewing Midnight", "View: Apply or leave"), in place of the one showing.</summary>
        public void Show(string previewing, string hint)
        {
            Hide();
            _bar = new Grid
            {
                Height = RecoveryLook.BarHeight, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = Paint(RecoveryLook.Surface), Padding = new Thickness(RecoveryLook.BarPadding, 0, RecoveryLook.BarPadding, 0),
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            var name = Text(previewing, RecoveryLook.Text);
            name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var help = Text(hint, RecoveryLook.TextSecondary);
            help.Margin = new Thickness(RecoveryLook.Gap, 0, 0, 0);
            Grid.SetColumn(help, 1);
            _bar.Children.Add(name);
            _bar.Children.Add(help);
            _bar.Tapped += (_, e) =>
            {
                e.Handled = true;
                _open();
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_bar, previewing + ". " + hint);
            Canvas.SetZIndex(_bar, Layer);
            // The shell moves down by the bar's height, so the theme's own top edge (its tabs, a title) shows below the bar
            // rather than under it; the bar takes the strip the padding leaves.
            _bar.Margin = new Thickness(0, -RecoveryLook.BarHeight, 0, 0);
            _root.Padding = new Thickness(0, RecoveryLook.BarHeight, 0, 0);
            _root.Children.Add(_bar);
        }

        /// <summary>Takes the bar down.</summary>
        public void Hide()
        {
            if (_bar == null) return;
            _root.Padding = new Thickness(0);
            _root.Children.Remove(_bar);
            _bar = null;
        }

        private static TextBlock Text(string text, uint argb) => new()
        {
            Text = text, FontFamily = Font, FontSize = RecoveryLook.DetailSize, Foreground = Paint(argb),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, IsTextScaleFactorEnabled = false,
        };

        private static SolidColorBrush Paint(uint argb) =>
            new(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
    }
}
