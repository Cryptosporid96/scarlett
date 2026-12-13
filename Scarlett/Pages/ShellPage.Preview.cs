using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using System;

namespace Scarlett.Pages
{
    // The page's wiring for the theme preview and the Keep theme prompt (docs/theme-packages.md, sections 4 and 5). The
    // screens are Surfaces/Themes/PreviewScreens.cs and the decisions MainWindow.Preview.cs and ThemeTrialFlow. What stays
    // on the page is what only the page has: its root grid, the controller reader (View on its own, and whether a press
    // came from the pad), the place in its input chain below the recovery panel (RecoveryInput), whether a rebuild holds
    // its input, its teardown, and its toast.
    public sealed partial class ShellPage
    {
        private PreviewScreens? _preview;

        /// <summary>InitRecovery, once the controller reader is made: View on its own, and the bar following the preview.</summary>
        private void InitPreview()
        {
            _preview = new PreviewScreens(Root, () => _inputHeld || _recoveryCard?.IsOpen == true);
            _input.ViewReleasedAlone += OnViewAlone;
            Lifetime.On(() => ThemePreview.Changed += OnPreviewChanged, () => ThemePreview.Changed -= OnPreviewChanged, "ThemePreview.Changed");
            // A page built for a preview comes up with the bar.
            if (ThemePreview.Active) OnPreviewChanged();
        }

        private void OnPreviewChanged() => _preview?.PreviewChanged();

        /// <summary>A press below the recovery panel (RecoveryInput): the prompt's, the dialog's, or View during a preview.</summary>
        private bool PreviewInput(PadButton b) => _preview?.Input(b, fromController: _input.Delivering) == true;

        /// <summary>View pressed on its own and let go.</summary>
        private void OnViewAlone()
        {
            if (!_inputHeld) _preview?.ViewAlone(Services.Sleep.SleepCoordinator.Active);
        }

        // ── For MainWindow ───────────────────────────────────────────────

        /// <summary>The Keep theme prompt for the theme with this name, the cursor on Keep, with this many seconds left.</summary>
        internal void ShowKeepPrompt(string name, int seconds, Action keep, Action goBack) => _preview?.ShowKeepPrompt(name, seconds, keep, goBack);

        /// <summary>The preview's dialog (Preview pressed again on the theme being previewed).</summary>
        internal void OpenPreviewDialog() => _preview?.OpenDialog();

        /// <summary>The prompt's countdown moved on.</summary>
        internal void ShowKeepSeconds(int seconds) => _preview?.ShowKeepSeconds(seconds);

        /// <summary>Takes the prompt down (Keep, Go back, or the recovery panel's Reset theme).</summary>
        internal void CloseKeepPrompt() => _preview?.CloseKeepPrompt();

        /// <summary>A toast of this kind: the preview's "Not while previewing", the prompt's outcome.</summary>
        internal void ShowPreviewToast(string text, NoticeKind kind) => ShowToast(text, kind);

        /// <summary>The selection changed (Keep): the Themes rows and the theme's page showing, again.</summary>
        internal void RefreshThemeSettings() => _extensionsSettings?.RefreshThemePage();
    }
}
