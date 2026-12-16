using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Quick access in desktop mode (DesktopMode: Xbox mode is off and Scarlett runs in the background with its window
    /// hidden). The card is the same; what differs is decided by DesktopModeRules and reached through the shell
    /// (<see cref="IShellHost.InDesktopMode"/>, <see cref="IShellHost.BackToScarlett"/>, <see cref="IShellHost.CloseScarlett"/>):
    /// Back to Scarlett stands where Home does, the header names the bare desktop, and anything that needs Scarlett's
    /// window goes Back to Scarlett first with that action waiting.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>The card is open beside the desktop or an app in desktop mode (the model's Desktop fact).</summary>
        private bool _menuOnDesktop => _model.Desktop;

        /// <summary>The card's header names the bare desktop ("Desktop") rather than a program (DesktopModeRules.HeaderIsDesktop).</summary>
        private bool _menuDesktopHeader;

        /// <summary>
        /// In desktop mode, an action that needs Scarlett's window (DesktopModeRules.ForCardAction) goes Back to Scarlett
        /// first: the card closes at once, Windows asks to enter Xbox mode, and <paramref name="then"/> runs once
        /// Scarlett's window is back (nothing happens if the user stays on the desktop). True when it went that way; false
        /// when the action runs where it is, as everywhere else.
        /// </summary>
        private bool BackToScarlettFirst(DesktopCardAction action, Action? then)
        {
            if (!_menuInQuickWindow || DesktopModeRules.ForCardAction(_host.InDesktopMode, action) != DesktopCardRoute.BackToScarlettFirst) return false;
            DebugLogger.Log($"[DesktopMode] Quick access: {action} needs Scarlett's window, going Back to Scarlett first");
            CloseQuickMenu("back to Scarlett", giveBack: false, atOnce: true);
            _host.BackToScarlett(then);
            return true;
        }

        /// <summary>The Back to Scarlett tile (and the Power card's row): the card closes and Scarlett comes back at Home.</summary>
        private void DesktopBackToScarlett()
        {
            DebugLogger.Log("[DesktopMode] Quick access: Back to Scarlett");
            if (_menuInQuickWindow) CloseQuickMenu("back to Scarlett", giveBack: false, atOnce: true);
            else HideGameMenu();
            _host.BackToScarlett(null);
        }

        /// <summary>
        /// Close Scarlett, after the menu's question: in desktop mode it closes for good (<paramref name="desktopMode"/>),
        /// elsewhere (a living-room PC, the dev modes) the old desktop mode path, which only ever closed it.
        /// </summary>
        private void MenuAskCloseScarlett(bool desktopMode) =>
            AskInMenu(L10n.Get("CloseScarlettQuestion"), L10n.Get("CloseScarlettDescription"), L10n.Get("CloseScarlett"), () =>
            {
                if (_menuHome) HideGameMenu();
                else ResumeFromMenu(unpause: false);
                if (desktopMode) _host.CloseScarlett();
                else _host.ExitToDesktop();
            });

        /// <summary>
        /// A suspended row of the Resume list after Back to Scarlett: woken behind the resume screen as Home's Resume does (a game
        /// running behind Home suspended first when Settings say so).
        /// </summary>
        private void ResumeAfterDesktop(string key)
        {
            if (LibraryService.Games.FirstOrDefault(x => x.Key == key) is not { } next)
            {
                _ = QuickResume.ResumeAsync(key, ResumeTransitionTime);
                return;
            }
            _ = _host.ResumeSuspendedAsync(next); // suspends a game running behind Home first, when Settings say so
        }

        /// <summary>Suspend after Back to Scarlett: the game goes into Quick Resume and Home shows it, as Suspend from the menu does.</summary>
        private void SuspendAfterDesktop(Game game)
        {
            var error = QuickResume.Suspend(game, paused: false);
            if (error != null) ShowToast(L10n.Format("CantSuspend0", error), NoticeKind.Error);
            else ShowSuspendedOnHome(game);
        }
    }
}
