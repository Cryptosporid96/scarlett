using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Windows.Gaming.Input;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// Displays the active controller, selected input, and mapping output.
    /// </summary>
    internal static class ControllerMapPreview
    {
        // Read when a drawing is built, so it's in the accent the user has chosen.
        internal static Color Accent => Palette.Accent;
        internal static readonly Color AccentDark = Palette.TextOnAccent;
        private static readonly ISet<GamepadInputId> EmptyMap = new HashSet<GamepadInputId>();

        public static bool HasExternalController()
        {
            try
            {
                bool? real360 = null;
                foreach (var controller in RawGameController.RawGameControllers)
                {
                    var vid = controller.HardwareVendorId;
                    var pid = controller.HardwareProductId;
                    if (vid == 0x045E && pid == 0x028E) real360 ??= Xbox360Pads.ExternalCount() > 0;
                    if (ExternalControllerRules.IsOtherController(vid, pid, Handheld.IsBuiltInGamepad(vid, pid), real360 == true)
                        && Gamepad.FromGameController(controller) != null) return true;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Controller] enumeration failed: {ex.Message}"); }
            return false;
        }

        /// <summary>
        /// The device with one button picked out and what it sends. Without a device (a living-room PC, or a
        /// controller connected to a handheld) it is the Xbox controller.
        /// </summary>
        public static FrameworkElement Create(DeviceProfile? device, GamepadInputId? selected = null,
            string? buttonName = null, string? key = null, ISet<GamepadInputId>? mapped = null)
        {
            mapped ??= EmptyMap;
            FrameworkElement Controller() => XboxControllerDrawing.Create(selected, mapped, buttonName, key);
            FrameworkElement model = device?.Ally is { } ally
                ? AllyPhotoPreview.Create(ally.BoardPrefix, selected, mapped, buttonName, key, Controller)
                : LegionDrawing.Create(device?.Id, selected, mapped, buttonName, key) ?? Controller();
            return new Viewbox { Child = model, Stretch = Stretch.Uniform, MaxHeight = 300 };
        }

        // ------------------------------------------------------------------ helpers

        internal static Border KeyCap(string? key, double fontSize, double minWidth, double height) => new()
        {
            MinWidth = minWidth, Height = height,
            Padding = new Thickness(fontSize * 0.55, 0, fontSize * 0.55, 0),
            CornerRadius = new CornerRadius(height * 0.18),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Palette.LightAt(Opacity.Hairline)),
            BorderBrush = key != null ? Palette.AccentBrush : new SolidColorBrush(Palette.TextTertiary),
            BorderThickness = new Thickness(Math.Max(2, fontSize / 16)),
            Child = new TextBlock
            {
                Text = key ?? L10n.Get("Unmapped"), FontSize = fontSize, FontWeight = TypeRamp.Bold,
                Foreground = key != null ? Palette.AccentBrush : new SolidColorBrush(Palette.TextTertiary),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };

        internal static Path Shape(string data, Brush? fill, Brush? stroke = null, double thickness = 0, bool round = false)
        {
            var path = (Path)XamlReader.Load($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}' />");
            path.Fill = fill;
            if (stroke != null) { path.Stroke = stroke; path.StrokeThickness = thickness; path.StrokeLineJoin = PenLineJoin.Round; }
            if (round) { path.StrokeStartLineCap = path.StrokeEndLineCap = PenLineCap.Round; }
            path.IsHitTestVisible = false;
            return path;
        }

        internal static string Circle(double cx, double cy, double r) =>
            Inv($"M{cx - r},{cy} A{r},{r} 0 1 0 {cx + r},{cy} A{r},{r} 0 1 0 {cx - r},{cy} Z");

        /// <summary>Mirrors an absolute M/L/C/Q path left to right.</summary>
        internal static string Mirror(string data, double width)
        {
            int n = 0;
            return Regex.Replace(data, @"-?\d+(\.\d+)?", m =>
                n++ % 2 == 0 ? (width - double.Parse(m.Value, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture) : m.Value);
        }

        internal static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
        internal static void Add(Canvas canvas, UIElement element) => canvas.Children.Add(element);
    }
}
