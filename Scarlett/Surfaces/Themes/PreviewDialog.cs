using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using Scarlett.Surfaces.Recovery;
using System;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// The theme preview's dialog (docs/theme-packages.md, section 4), which View opens while a preview is on: Apply (goes
    /// on to the Keep theme prompt), Keep looking (B too, and a tap beside the card) and Leave (the theme in use again, back
    /// on the theme's page). Scarlett's own card (<see cref="RecoveryCard"/>, drawn from RecoveryLook), above every panel
    /// and below the recovery panel, so holding View and ≡ still opens that over it. Up and Down move, A presses; touch and
    /// a mouse work too. UI thread only.
    /// </summary>
    internal sealed class PreviewDialog
    {
        private readonly RecoveryCard _card;

        /// <param name="root">The shell's root grid.</param>
        public PreviewDialog(Grid root) => _card = new RecoveryCard(root, RecoveryCard.PreviewLayer);

        /// <summary>The dialog is up.</summary>
        public bool IsOpen => _card.IsOpen;

        /// <summary>Opens the dialog for the theme previewed, the cursor on Apply.</summary>
        public void Show(string name, Action apply, Action leave)
        {
            _card.Show(fullScreen: false, L10n.Format("PreviewingTheme0", name), L10n.Get("PreviewDialogBody"), new[]
            {
                new RecoveryChoice(L10n.Get("ApplyTheme"), L10n.Get("PreviewApplyDetail"), () => { Close(); apply(); }),
                new RecoveryChoice(L10n.Get("PreviewKeepLooking"), null, Close),
                new RecoveryChoice(L10n.Get("PreviewLeave"), L10n.Get("PreviewLeaveDetail"), () => { Close(); leave(); }),
            }, back: Close);
        }

        /// <summary>A press while the dialog is up: it takes every one.</summary>
        public void Press(PadButton button) => _card.Press(button);

        /// <summary>Takes the dialog down (Keep looking).</summary>
        public void Close() => _card.Close();
    }
}
