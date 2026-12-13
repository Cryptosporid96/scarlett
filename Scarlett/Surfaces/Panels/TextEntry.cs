using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using Windows.ApplicationModel.DataTransfer;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The page for entering text (a name, an API key, launch options, a description): typed with the keyboard, pasted
    /// or cleared, then saved. It opens inside Settings when Settings is open, otherwise as a panel of its own.
    /// </summary>
    internal sealed class TextEntry
    {
        private readonly IShellHost _host;

        /// <summary>Settings, which the page opens inside while it is open.</summary>
        private readonly SettingsSurface _settings;

        public TextEntry(IShellHost host, SettingsSurface settings)
        {
            _host = host;
            _settings = settings;
        }

        /// <summary>A page for entering text, saved with <paramref name="save"/> (null when left empty).</summary>
        /// <param name="multiline">A box for a paragraph or more (a description): Enter starts a new line.</param>
        internal void Edit(string title, string hint, string? current, Action<string?> save, bool multiline = false)
        {
            // Every page here saves what is typed (a name, a key, a game's details): a theme preview opens none of them.
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var box = new TextBox
            {
                Text = current ?? "",
                PlaceholderText = hint,
                FontSize = TypeRamp.TitleSmall,
                Margin = new Thickness(16, 0, 16, 16),
                IsSpellCheckEnabled = false,
            };
            if (multiline)
            {
                box.AcceptsReturn = true;
                box.TextWrapping = TextWrapping.Wrap;
                box.Height = 220;
                box.MaxLength = 4000;
                ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            }
            var p = new PadPanel(PanelSide.Full, L10n.Get("Enter"), title, settingsRows: true);
            p.Extra = box;
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("TypeWithTheKeyboard"), Detail = L10n.Get("TapTheBoxToBringUpTheTouchKeyboard"), Glyph = "", Invoke = () => { box.Focus(FocusState.Programmatic); OnScreenKeyboard.Show(); } },
                new PadRow { Label = L10n.Get("PasteFromClipboard"), Glyph = "", Invoke = async () =>
                    {
                        try
                        {
                            var data = Clipboard.GetContent();
                            if (data.Contains(StandardDataFormats.Text)) box.Text = (await data.GetTextAsync()).Trim();
                        }
                        catch (Exception ex) { DebugLogger.Log($"[Settings] paste failed: {ex.Message}"); }
                    } },
                new PadRow { Label = L10n.Get("Save"), Glyph = "\uE74E", Invoke = () =>
                    {
                        OnScreenKeyboard.Hide();
                        // A text box ends its lines with \r; keep plain \n so the text shows the same everywhere.
                        save(SettingsStore.Clean(multiline ? box.Text.Replace("\r\n", "\n").Replace('\r', '\n') : box.Text));
                        p.Back?.Invoke();
                        _host.ShowToast(L10n.Get("Saved"));
                    } },
                new PadRow { Label = L10n.Get("Clear"), Glyph = "", Invoke = () => box.Text = "" },
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "", Invoke = () => { OnScreenKeyboard.Hide(); p.Back?.Invoke(); } },
            });
            _settings.OpenPage(p, title, hint);
        }
    }
}
