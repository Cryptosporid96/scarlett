using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>A game as Home's main button and Quick Resume see it.</summary>
    internal enum GameRunState { Closed, Running, Suspended }

    /// <summary>
    /// What Home shares with the game page, the game menu and the living-room menus: which games are in Quick Resume, a
    /// game's state, the game Scarlett paused before going Home, and going back to a game or suspending the one in the
    /// background. QuickResume and PowerService stay the source of truth; this only reads them and asks them. Lives on the
    /// UI thread.
    /// </summary>
    internal sealed class HomeFeed
    {
        private readonly Action<string> _showToast;

        /// <param name="showToast">Shows an error notification (Return to game couldn't find the game's window, a game couldn't be suspended before a switch).</param>
        public HomeFeed(Action<string> showToast) => _showToast = showToast;

        /// <summary>Game that Scarlett paused with Esc before going Home (Return to game presses Esc again).</summary>
        public string? PausedKey { get; set; }

        /// <summary>Where Home shows the games in Quick Resume (Settings → Quick Resume → Position).</summary>
        public static QuickResumePlacement Placement => SettingsStore.Data.HomeQuickResume switch
        {
            "row" => QuickResumePlacement.Row,
            "dock" => QuickResumePlacement.Dock,
            _ => QuickResumePlacement.Strip,
        };

        /// <summary>
        /// Drops what is listed as open but has gone: running games whose processes have ended (through the handles
        /// Scarlett holds, PowerService.DropGone) and suspended games whose processes have (QuickResume.Prune). Called where
        /// that state is read for display or acted on (Home coming up, Play / Resume / Return to game, the game page,
        /// Quick access's lists and its presses), never on a timer; a few process queries, nothing scanned. UI thread.
        /// </summary>
        public static void ConfirmOpen()
        {
            QuickResume.Prune();
            PowerService.DropGone();
        }

        public static GameRunState RunState(Game g) =>
            QuickResume.IsSuspended(g.Key) ? GameRunState.Suspended
            : PowerService.ForegroundGame?.Key == g.Key ? GameRunState.Running
            : GameRunState.Closed;

        /// <summary>Running game first, then suspended ones (most recent first).</summary>
        public static List<Game> QuickResumeGames()
        {
            var list = new List<Game>();
            if (PowerService.ForegroundGame is Game running && !running.IsApp) list.Add(running);
            foreach (var s in QuickResume.Games.OrderByDescending(x => x.At))
                if (LibraryService.Games.FirstOrDefault(x => x.Key == s.Key) is Game g && list.All(x => x.Key != g.Key)) list.Add(g);
            return list;
        }

        public void ReturnToRunning(Game g)
        {
            if (!TryReturnToRunning(g)) _showToast(L10n.Format("CouldnTFind0SWindow", g.Name));
        }

        /// <summary>
        /// Return to game: its window to the front (Esc pressed again when Scarlett paused it). False when it has no window
        /// to bring up (it closed since it was listed): the caller starts it instead (OpenNowRules.SwitchTo).
        /// </summary>
        public bool TryReturnToRunning(Game g)
        {
            var hwnd = GameSession.MainWindow(g);
            if (!OpenNowRules.SwitchTo(hwnd != IntPtr.Zero))
            {
                DebugLogger.Log($"[Running] {g.Name} is listed as running but has no window");
                return false;
            }
            bool unpause = PausedKey == g.Key;
            PausedKey = null;
            LaunchMonitor.BringToFront(hwnd);
            if (unpause)
                _ = Task.Delay(250).ContinueWith(_ => { if (GameSession.IsForeground(hwnd)) GameSession.TapKey(GameSession.VkEscape); });
            return true;
        }

        /// <summary>
        /// Starting or resuming another game: suspend the one running in the background first (QuickResumeSwitch). When
        /// it can't be (anti-cheat, Windows refused), the switch goes on and a notification says why, rather than the
        /// game being left running unseen.
        /// </summary>
        public void SuspendRunningOtherThan(Game g)
        {
            if (QuickResumeSwitch.ToSuspend(SettingsStore.Data.AutoSuspendOnSwitch, PowerService.ForegroundGame, g) is not Game running) return;
            var error = QuickResume.Suspend(running, paused: PausedKey == running.Key);
            if (error != null)
            {
                DebugLogger.Log($"[QuickResume] couldn't suspend {running.Name} before switching: {error}");
                _showToast(L10n.Format("CantSuspend0Details1", running.Name, error));
            }
            else if (PausedKey == running.Key) PausedKey = null;
        }
    }
}
