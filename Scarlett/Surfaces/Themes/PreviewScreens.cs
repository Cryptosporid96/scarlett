using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// The theme preview's and the Keep theme prompt's screens on one page (docs/theme-packages.md, sections 4 and 5): the
    /// bar along the top while a preview is on, the preview's dialog, and the prompt the window shows after Apply. All three
    /// are Scarlett's own, drawn from RecoveryLook on layers of the page's root below the recovery panel, so holding View
    /// and ≡ still opens that over them. The page passes its presses and View on its own here (ShellPage.Preview.cs);
    /// MainWindow.Preview.cs decides when the prompt shows. UI thread only.
    /// </summary>
    internal sealed class PreviewScreens
    {
        private readonly Grid _root;
        private readonly Func<bool> _otherScreenUp;
        private PreviewBar? _bar;
        private PreviewDialog? _dialog;
        private KeepThemePrompt? _prompt;

        /// <param name="root">The page's root grid.</param>
        /// <param name="otherScreenUp">Something of Scarlett's own is up that the dialog mustn't open over (the recovery panel, a rebuild holding the input).</param>
        public PreviewScreens(Grid root, Func<bool> otherScreenUp)
        {
            _root = root;
            _otherScreenUp = otherScreenUp;
        }

        /// <summary>A preview began (or moved to another theme) or ended: the bar shows its name, or goes with the dialog.</summary>
        public void PreviewChanged()
        {
            if (ThemePreview.Active)
            {
                (_bar ??= new PreviewBar(_root, OpenDialog)).Show(L10n.Format("PreviewingTheme0", ThemePreview.PreviewingName), L10n.Get("PreviewBarHint"));
                return;
            }
            _bar?.Hide();
            _dialog?.Close();
        }

        /// <summary>
        /// A press, after the recovery panel has had its chance: the Keep theme prompt and the preview's dialog take every
        /// press while up. While a preview is on, View does nothing else: from a controller the dialog opens as View is let
        /// go on its own (<see cref="ViewAlone"/>), so View held with ≡ for the recovery panel never opens it; from the
        /// keyboard it opens at once. True when the press was taken.
        /// </summary>
        public bool Input(PadButton b, bool fromController)
        {
            if (_prompt is { IsOpen: true } prompt)
            {
                prompt.Press(b);
                return true;
            }
            if (_dialog is { IsOpen: true } dialog)
            {
                dialog.Press(b);
                return true;
            }
            if (!ThemePreview.Active || b != PadButton.View) return false;
            if (!fromController) OpenDialog();
            return true;
        }

        /// <summary>View pressed on its own and let go: the preview's dialog, unless Scarlett is asleep.</summary>
        public void ViewAlone(bool asleep)
        {
            if (!asleep) OpenDialog();
        }

        /// <summary>The preview's dialog: Apply, Keep looking, Leave (View, a tap on the bar, V on the keyboard).</summary>
        public void OpenDialog()
        {
            if (!ThemePreview.Active || _otherScreenUp() || _dialog?.IsOpen == true || _prompt?.IsOpen == true) return;
            UiSound.Play(ElementSoundKind.Show);
            (_dialog ??= new PreviewDialog(_root)).Show(ThemePreview.PreviewingName,
                apply: () => ThemeChange.ApplyPreview?.Invoke(),
                leave: () => ThemeChange.LeavePreview?.Invoke());
        }

        /// <summary>The Keep theme prompt for the theme with this name, the cursor on Keep, with this many seconds left.</summary>
        public void ShowKeepPrompt(string name, int seconds, Action keep, Action goBack)
        {
            UiSound.Play(ElementSoundKind.Show);
            (_prompt ??= new KeepThemePrompt(_root)).Show(name, seconds, keep, goBack);
        }

        /// <summary>The prompt's countdown moved on.</summary>
        public void ShowKeepSeconds(int seconds) => _prompt?.ShowSeconds(seconds);

        /// <summary>Takes the prompt down (Keep, Go back, or the recovery panel's Reset theme).</summary>
        public void CloseKeepPrompt() => _prompt?.Close();

        /// <summary>The page is torn down: every screen goes.</summary>
        public void Close()
        {
            _dialog?.Close();
            _prompt?.Close();
            _bar?.Hide();
        }
    }
}
