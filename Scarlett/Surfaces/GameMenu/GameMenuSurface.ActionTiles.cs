using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using System;
using System.Text.Json.Nodes;
using static Scarlett.Surfaces.GameMenuState;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Three of the card's tiles the board offers to add: Microphone, Keyboard and Record.
    ///
    /// Microphone shows On or Muted for Windows' default recording device and A turns it the other way, as the Mute row
    /// does for the sound. The microphone is read with the rest of Command Center's state, but only for the menu and only
    /// while the tile can show (GameMenuViewModel.ReadsMicrophone: on the card's board, or offered while the board is
    /// edited): never while the card is closed, never for the Game Bar widget, and for someone who hasn't added it only
    /// while they edit the board.
    ///
    /// Keyboard and Record are for the game or app the card is beside, and neither can do its work under the card: the
    /// card's window has the focus, so what the touch keyboard types would go to the card, and Windows' recorder would
    /// record the card's window. So A closes the card first, as B does, and what it was beside gets the focus back once
    /// the controller's buttons are let go (CloseQuickMenu); the keyboard opens, or the recording starts or stops, once
    /// that window is in front again (<see cref="BackToFrontThen"/>).
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>The Microphone, Keyboard or Record tile, by its ID.</summary>
        private QuickTileSpec ActionTileSpec(string id) => id switch
        {
            GameMenuViewModel.MicrophoneTile => new("\uE720", L10n.Get("Microphone"),
                st => MenuMicMuted(st) is bool muted ? L10n.Get(muted ? "Muted" : "On") : "—", (L10n.Get("On"), null),
                Enabled: st => MenuMicMuted(st) != null, Toggle: MenuToggleMicMute),
            // Open while the keyboard is down, Close while it is up (as far as Windows says: OnScreenKeyboard.WindowShowing).
            GameMenuViewModel.KeyboardTile => new("\uE765", L10n.Get("Keyboard"),
                st => L10n.Get(OnScreenKeyboard.WindowShowing(out _) ? "Close" : "Open"), (L10n.Get("Open"), null), Toggle: MenuToggleKeyboard),
            // Windows doesn't say whether it is recording, so the tile can't either: its value says what A does.
            _ => new("\uE7C8", L10n.Get("Record"), _ => L10n.Get("RecordStartOrStop"), (L10n.Get("RecordStartOrStop"), null), Toggle: MenuToggleRecording),
        };

        /// <summary>
        /// Whether the default recording device is muted, as the state has it; null while there is no recording device,
        /// or while the state wasn't asked (GameMenuViewModel.ReadsMicrophone).
        /// </summary>
        private static bool? MenuMicMuted(JsonObject? st) => Bool(Obj(st, "sys"), "micMute");

        /// <summary>
        /// The Microphone tile: the default recording device muted or back on, sent as a Command Center command and shown
        /// once that is done. A command that is refused (a theme preview holds every change back, and says so itself:
        /// ThemePreview.Holds) or fails leaves the tile as it is (GameMenuState.Toggled); a failure is shown.
        /// </summary>
        private void MenuToggleMicMute()
        {
            if (MenuMicMuted(_menuState) is not bool muted) return;
            string? refused = null;
            var now = Toggled(muted, on => refused = CommandCenterBridge.Run(new JsonObject { ["t"] = "micMute", ["on"] = on }));
            if (now is not bool shown)
            {
                DebugLogger.Log($"[GameMenu] microphone not changed: {refused}");
                if (!ThemePreview.Active && refused != null) ShowToast(refused, NoticeKind.Error);
                return;
            }
            Local(s2 => Sub(s2, "sys")["micMute"] = shown);
            DebugLogger.Log($"[GameMenu] microphone {(shown ? "muted" : "on")}");
        }

        /// <summary>
        /// As the board's edit starts: whether there is a recording device, for the panel to offer Microphone or not.
        /// Nothing has read it while the tile is off the board, so it is read here, once; the state has it from the next
        /// read on, for as long as the board is edited or the tile is on it.
        /// </summary>
        private void ReadMicrophoneForBoardEdit()
        {
            if (!_model.ReadsMicrophone || _menuState is not { } st || Sub(st, "sys").ContainsKey("micMute")) return;
            Sub(st, "sys")["micMute"] = CommandCenterBridge.MicrophoneMuted();
        }

        /// <summary>
        /// The Keyboard tile: the card closes and the touch keyboard opens for what it was beside (or closes, if it is up),
        /// with the toggle a button shortcut uses: a back paddle held meanwhile is waited out, as its key coming up would
        /// close the keyboard again (OnScreenKeyboard.ToggleOnceKeysAreUp). The keyboard isn't tied to a window, so it
        /// opens even if that window didn't come back to the front.
        /// </summary>
        private void MenuToggleKeyboard() =>
            BackToFrontThen("keyboard", needsFront: false, () => OnScreenKeyboard.ToggleOnceKeysAreUp(() => GameControllerMapping.StandInKeyDown));

        /// <summary>
        /// The Record tile: the card closes and Windows' recorder is asked to start recording what it was beside, or to
        /// stop the recording that runs (CommandCenterBridge.RecordingAction). Windows records the window in front, so
        /// nothing is sent unless that is the one the card was beside.
        /// </summary>
        private void MenuToggleRecording() =>
            BackToFrontThen("record", needsFront: true, () => CommandCenterBridge.RunAction(CommandCenterBridge.RecordingAction));

        /// <summary>
        /// Close the card and run <paramref name="then"/> once what it was beside is in front again. Beside a game or app
        /// the focus goes back as it does for B (at once after a tap, or when the controller's buttons are let go), and
        /// <paramref name="then"/> waits for it, at most QuickMenu.BackToFrontWaitMs: after that it still runs, unless
        /// it <paramref name="needsFront"/> (QuickMenu.AfterClose). Over Home, or with no window under the card, it runs
        /// as the card closes. Dropped if a menu opens meanwhile, or another tile asks before it has run.
        /// </summary>
        private void BackToFrontThen(string why, bool needsFront, Action then)
        {
            var over = _menuHwnd;
            bool beside = QuickOpen && over != IntPtr.Zero;
            ResumeFromMenu(unpause: false);
            if (!beside)
            {
                then();
                return;
            }
            _backToFront = (over, why, needsFront, then, Environment.TickCount64);
            if (_backToFrontTimer == null)
            {
                var timer = DispatcherQueue.CreateTimer();
                _host.Lifetime.Defer(timer.Stop, "a tile's wait for the window under the card");
                timer.Interval = TimeSpan.FromMilliseconds(QuickMenu.BackToFrontPollMs);
                timer.IsRepeating = true;
                timer.Tick += (_, _) => BackToFrontTick();
                _backToFrontTimer = timer;
            }
            _backToFrontTimer.Start();
        }

        // What a tile that closed the card waits to do (BackToFrontThen): the window the card was beside, which tile, whether
        // it needs that window in front, what to run and since when; and the timer that looks. Null: nothing waits.
        private (IntPtr Over, string Why, bool NeedsFront, Action Then, long Since)? _backToFront;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _backToFrontTimer;

        private void BackToFrontTick()
        {
            if (_backToFront is not { } wait)
            {
                _backToFrontTimer?.Stop();
                return;
            }
            long waited = Environment.TickCount64 - wait.Since;
            // The hand-back still waiting (a button is down) means the card's window has the focus yet.
            bool front = !_menuOpen && _quickHandBackTo == IntPtr.Zero && GameSession.IsForeground(wait.Over);
            var next = QuickMenu.AfterClose(_menuOpen, front, wait.NeedsFront, waited);
            if (next == QuickAfterClose.Wait) return;
            _backToFront = null;
            _backToFrontTimer?.Stop();
            if (next == QuickAfterClose.MenuOpened)
            {
                DebugLogger.Log($"[QuickMenu] {wait.Why}: a menu opened {waited} ms after the card closed: dropped");
                return;
            }
            if (next == QuickAfterClose.NotInFront)
            {
                DebugLogger.Log($"[QuickMenu] {wait.Why}: the window the card was beside isn't in front after {waited} ms: not done");
                return;
            }
            DebugLogger.Log($"[QuickMenu] {wait.Why}: {(front ? "back in front" : "not back in front")} after {waited} ms");
            try { wait.Then(); }
            catch (Exception ex) { DebugLogger.Log($"[QuickMenu] {wait.Why} failed: {ex.Message}"); }
        }
    }
}
