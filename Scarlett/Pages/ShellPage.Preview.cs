using Microsoft.UI.Xaml;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using System;

namespace Scarlett.Pages
{
    // The page's side of the theme preview and the Keep theme prompt (docs/theme-packages.md, sections 4 and 5;
    // MainWindow.Preview.cs runs them): the bar along the top while a preview is on, View on its own opening the preview's
    // dialog, and the prompt the window shows after Apply. All three are Scarlett's own, drawn from RecoveryLook on layers
    // of this page's root below the recovery panel, so holding View and ≡ still opens it over them.
    public sealed partial class ShellPage
    {
        private PreviewBar? _previewBar;
        private PreviewDialog? _previewDialog;
        private KeepThemePrompt? _keepPrompt;

        /// <summary>InitRecovery, once the controller reader is made: View on its own, and the bar following the preview.</summary>
        private void InitPreview()
        {
            _input.ViewReleasedAlone += OnViewAlone;
            Lifetime.On(() => ThemePreview.Changed += OnPreviewChanged, () => ThemePreview.Changed -= OnPreviewChanged, "ThemePreview.Changed");
            // A page built for a preview comes up with the bar.
            if (ThemePreview.Active) OnPreviewChanged();
        }

        /// <summary>A preview began (or moved to another theme) or ended: the bar shows its name, or goes with the dialog.</summary>
        private void OnPreviewChanged()
        {
            if (ThemePreview.Active)
            {
                (_previewBar ??= new PreviewBar(Root, OpenPreviewDialog))
                    .Show(L10n.Format("PreviewingTheme0", ThemePreview.PreviewingName), L10n.Get("PreviewBarHint"));
                return;
            }
            _previewBar?.Hide();
            _previewDialog?.Close();
        }

        /// <summary>
        /// A press, after the recovery panel has had its chance (RecoveryInput): the Keep theme prompt and the preview's
        /// dialog take every press while up. While a preview is on, View does nothing else: from a controller the dialog
        /// opens as View is let go on its own (<see cref="OnViewAlone"/>), so View held with ≡ for the recovery panel never
        /// opens it; from the keyboard it opens at once.
        /// </summary>
        private bool PreviewInput(PadButton b)
        {
            if (_keepPrompt is { IsOpen: true } prompt)
            {
                prompt.Press(b);
                return true;
            }
            if (_previewDialog is { IsOpen: true } dialog)
            {
                dialog.Press(b);
                return true;
            }
            if (!ThemePreview.Active || b != PadButton.View) return false;
            if (!_input.Delivering) OpenPreviewDialog();
            return true;
        }

        /// <summary>View pressed on its own and let go: the preview's dialog, while a preview is on and nothing of Scarlett's own is up.</summary>
        private void OnViewAlone()
        {
            if (_inputHeld || Services.Sleep.SleepCoordinator.Active) return;
            OpenPreviewDialog();
        }

        /// <summary>The preview's dialog: Apply, Keep looking, Leave (View, a tap on the bar, V on the keyboard).</summary>
        private void OpenPreviewDialog()
        {
            if (!ThemePreview.Active || _inputHeld || _previewDialog?.IsOpen == true || _keepPrompt?.IsOpen == true || _recoveryCard?.IsOpen == true) return;
            UiSound.Play(ElementSoundKind.Show);
            (_previewDialog ??= new PreviewDialog(Root)).Show(ThemePreview.PreviewingName,
                apply: () => ThemeChange.ApplyPreview?.Invoke(),
                leave: () => ThemeChange.LeavePreview?.Invoke());
        }

        // ── For MainWindow ───────────────────────────────────────────────

        /// <summary>The Keep theme prompt for the theme with this name, the cursor on Keep, with this many seconds left.</summary>
        internal void ShowKeepPrompt(string name, int seconds, Action keep, Action goBack)
        {
            UiSound.Play(ElementSoundKind.Show);
            (_keepPrompt ??= new KeepThemePrompt(Root)).Show(name, seconds, keep, goBack);
        }

        /// <summary>The prompt's countdown moved on.</summary>
        internal void ShowKeepSeconds(int seconds) => _keepPrompt?.ShowSeconds(seconds);

        /// <summary>Takes the prompt down (Keep, Go back, or the recovery panel's Reset theme).</summary>
        internal void CloseKeepPrompt() => _keepPrompt?.Close();

        /// <summary>A toast of this kind: the preview's "Not while previewing", the prompt's outcome.</summary>
        internal void ShowPreviewToast(string text, NoticeKind kind) => ShowToast(text, kind);

        /// <summary>The selection changed (Keep): the Themes rows and the theme's page showing, again.</summary>
        internal void RefreshThemeSettings() => _extensionsSettings?.RefreshThemePage();
    }
}
