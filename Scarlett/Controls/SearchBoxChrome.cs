using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Scarlett.Controls
{
    /// <summary>
    /// A text box drawn inside one of Scarlett's search pills (the Library's and Game Pass's <see cref="CatalogSearchBar"/>,
    /// the Store's box): the pill is its frame and its focus ring, so the box's own WinUI frame is left out in every state.
    /// Setting Background and BorderThickness on the box only covers its resting state: the default template's PointerOver
    /// and Focused states paint their own fill, border and accent underline over those, which showed as a grey rectangle
    /// under the mouse and a dark box with a coloured line inside the pill while typing (a desktop report: a controller
    /// never hovers). These are the template's own resources, looked up from the box first, so the box's states use them.
    /// </summary>
    internal static class SearchBoxChrome
    {
        private static readonly string[] FillKeys =
        [
            "TextControlBackground",
            "TextControlBackgroundPointerOver",
            "TextControlBackgroundFocused",
            "TextControlBorderBrush",
            "TextControlBorderBrushPointerOver",
            "TextControlBorderBrushFocused",
        ];

        public static void Apply(TextBox box)
        {
            var none = new SolidColorBrush(Colors.Transparent);
            foreach (var key in FillKeys) box.Resources[key] = none;
            box.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
            box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
            // Typed names of games aren't words: no red underlines or suggestions from a physical keyboard.
            box.IsSpellCheckEnabled = false;
            box.IsTextPredictionEnabled = false;
        }
    }
}
