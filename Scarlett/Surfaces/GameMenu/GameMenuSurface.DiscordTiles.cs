using Scarlett.Services;
using System;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Discord tiles the board offers to add while Discord is installed (docs/discord-integration.md, phase 1). None
    /// signs in to Discord or reads anything of it.
    ///
    /// Discord brings Discord's window up beside the game: at once if it is shown, else Discord is started (a Discord in
    /// the tray shows its window when started again) and the card stays open, saying so, until that window is there, so
    /// that Scarlett still has the focus to hand on to it.
    ///
    /// Discord mute, Discord deafen and Discord overlay press the keys the player set in Discord for those keybinds
    /// (DiscordRules; Settings → In game says which). Like Keyboard and Record they close the card first and press once
    /// what it was beside is in front again (BackToFrontThen): Discord's keybinds act wherever the focus is, and with the
    /// card gone the press also reaches Discord's own "Record keybind" when Discord is what the card was over, which is how
    /// a player without a keyboard sets the keys. Discord doesn't say whether it is muted, so the tiles show what A does,
    /// with a note that the state isn't shown.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>A Discord tile, by its ID.</summary>
        private QuickTileSpec DiscordTileSpec(string id) => id switch
        {
            GameMenuViewModel.DiscordTile => new("", "Discord", _ => L10n.Get("Open"), (L10n.Get("Open"), null), Toggle: MenuOpenDiscord),
            GameMenuViewModel.DiscordMuteTile => new("", L10n.Get("DiscordMute"), _ => L10n.Get("DiscordMuteOrUnmute"),
                (L10n.Get("DiscordMuteOrUnmute"), null), Toggle: () => MenuPressDiscordKey("discord mute", DiscordRules.MuteKey),
                Note: _ => L10n.Get("DiscordStateNotShown")),
            GameMenuViewModel.DiscordDeafenTile => new("", L10n.Get("DiscordDeafen"), _ => L10n.Get("DiscordDeafenOrUndeafen"),
                (L10n.Get("DiscordDeafenOrUndeafen"), null), Toggle: () => MenuPressDiscordKey("discord deafen", DiscordRules.DeafenKey),
                Note: _ => L10n.Get("DiscordStateNotShown")),
            _ => new("", L10n.Get("DiscordOverlay"), _ => L10n.Get("DiscordShowOrHide"), (L10n.Get("DiscordShowOrHide"), null),
                Toggle: () => MenuPressDiscordKey("discord overlay", DiscordRules.OverlayKey)),
        };

        // Which press of the Discord tile is waiting for Discord's window (MenuOpenDiscord); a newer press or the card
        // closing drops an older wait.
        private int _discordWait;

        /// <summary>
        /// The Discord tile: Discord's window to the front beside the game, the card closing as Switch to does (the focus
        /// handed from the card's window while it still has it). Not shown yet (not running, or in the tray): Discord is
        /// started and the card waits for its window, at most DiscordRules.StartWaitMs, saying so; a toast if it never
        /// comes. The wait is dropped when the card closes meanwhile.
        /// </summary>
        private async void MenuOpenDiscord()
        {
            int wait = ++_discordWait;
            var window = DiscordClient.Window();
            if (window == IntPtr.Zero)
            {
                if (!DiscordClient.Start())
                {
                    ShowToast(L10n.Get("DiscordDidNotStart"), NoticeKind.Error);
                    return;
                }
                ShowToast(L10n.Get("DiscordOpening"));
                long since = Environment.TickCount64;
                while (window == IntPtr.Zero && Environment.TickCount64 - since < DiscordRules.StartWaitMs)
                {
                    await Task.Delay(DiscordRules.StartPollMs);
                    if (wait != _discordWait || !_menuOpen || !_menuCard) return;
                    window = DiscordClient.Window();
                }
                if (window == IntPtr.Zero)
                {
                    DebugLogger.Log($"[Discord] no window after {DiscordRules.StartWaitMs} ms");
                    ShowToast(L10n.Get("DiscordDidNotStart"), NoticeKind.Error);
                    return;
                }
            }
            DebugLogger.Log($"[QuickMenu] switching to Discord (window 0x{window.ToInt64():X}, over Home={_menuHome})");
            HandFocusFromMenuWindow(window);
            HideGameMenu();
            if (!GameSession.IsForeground(window)) LaunchMonitor.BringToFront(window);
        }

        /// <summary>
        /// The Discord mute, deafen and overlay tiles: the card closes and <paramref name="key"/> is pressed once what it
        /// was beside is in front again (BackToFrontThen). With Discord not running nothing would hear it: the card stays
        /// and says so.
        /// </summary>
        private void MenuPressDiscordKey(string why, ushort key)
        {
            if (!DiscordClient.Running)
            {
                ShowToast(L10n.Get("DiscordNotRunning"));
                return;
            }
            BackToFrontThen(why, needsFront: false, () => DiscordClient.Press(key));
        }
    }
}
