using Scarlett.Extensions;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>Where a theme trial is: none, a preview, or the Keep theme prompt (from Apply's rebuild until Keep or Go back).</summary>
    internal enum TrialStage { None, Previewing, Asking }

    /// <summary>What a Preview press should do: build the shell in the theme, nothing (it is shown already), or say why not.</summary>
    internal enum PreviewAsk { Build, AlreadyShown, Busy }

    /// <summary>What the trial's clock asks for at a look.</summary>
    internal enum TrialTick { Nothing, ShowSeconds, LeavePreview, GoBack, Stop }

    /// <summary>What a rebuild that failed and restarted Scarlett was for: what the next start tells the player.</summary>
    /// <remarks><see cref="WayBack"/>: Leave's or Go back's rebuild, to the theme selected all along.</remarks>
    internal enum RebuildPurpose { Apply, Preview, KeepPrompt, WayBack }

    /// <summary>
    /// Who is in front, as the trial's clock reads it. <see cref="Scarlett"/>: a window of Scarlett's own process, Quick
    /// access over Home included. <see cref="Game"/>: a library game. <see cref="Other"/>: anything else (Quick Settings,
    /// Windows' Game Bar, a maker's overlay, a Steam pop-up, a consent prompt, the desktop).
    /// </summary>
    internal enum TrialFront { Scarlett, Game, Other }

    /// <summary>
    /// A way out of a trial: the theme to draw again (the one drawn, and selected, before the trial began), where the
    /// player lands, whether the pending entry is dropped, and whether a toast then names the theme gone back to.
    /// </summary>
    internal sealed record TrialExit(ThemeStartState Draw, ShellState? Land, bool DropPending, bool SayWentBack);

    /// <summary>
    /// The decisions of the theme preview and the Keep theme prompt (docs/theme-packages.md, sections 4 and 5): which state
    /// follows which event, and what each way out does. MainWindow.Preview.cs carries them out (the rebuilds, the store's
    /// writes, the page's bar and prompt); this holds the state that outlives a page: the theme drawn before the trial,
    /// where the player goes back to, the preview's two minutes and the prompt's countdown. Free of XAML; UI thread.
    /// </summary>
    internal sealed class ThemeTrialFlow
    {
        private readonly PreviewIdle _idle = new();
        private KeepPromptClock? _clock;

        public TrialStage Stage { get; private set; }

        /// <summary>The theme drawn before the trial began, which is the one selected: what every way out draws again.</summary>
        public ThemeStartState? Before { get; private set; }

        /// <summary>Where the player was when the trial began (a preview: the theme's page): where Leave and Go back put them.</summary>
        public ShellState? Return { get; private set; }

        /// <summary>The theme the Keep theme prompt asks about, and its name.</summary>
        public string? AskingId { get; private set; }

        public string AskingName { get; private set; } = "";

        /// <summary>The prompt's seconds left (0 before the prompt shows).</summary>
        public int SecondsLeft => _clock?.SecondsLeft ?? 0;

        /// <summary>
        /// A game came to the front during the preview: the preview ends as soon as Scarlett is in front again. Another
        /// program's window for a while (Quick Settings, an overlay, a pop-up) doesn't do this.
        /// </summary>
        public bool LeaveWhenInFront { get; private set; }

        /// <summary>A trial is on: nothing may close Scarlett now (the automatic update waits).</summary>
        public bool Busy => Stage != TrialStage.None;

        // ── The preview ──────────────────────────────────────────────────

        /// <summary>
        /// Preview pressed for <paramref name="themeId"/>: busy while the prompt is up; nothing when that theme is shown
        /// already (previewed now, or in use with no preview on); otherwise build. Another theme while in a preview moves to it.
        /// </summary>
        public PreviewAsk AskPreview(string themeId, string? previewingId, string inUseId) =>
            Stage == TrialStage.Asking ? PreviewAsk.Busy
            : themeId == previewingId || (Stage == TrialStage.None && themeId == inUseId) ? PreviewAsk.AlreadyShown
            : PreviewAsk.Build;

        /// <summary>
        /// A preview is being built. The first keeps the theme drawn now as the one to go back to; moving to another theme
        /// keeps the first's, and where it began. True when this is the first.
        /// </summary>
        public bool PreviewBuilding(ThemeStartState drawnNow)
        {
            bool first = Stage == TrialStage.None;
            if (first)
            {
                Before = drawnNow;
                Return = null;
                LeaveWhenInFront = false;
            }
            Stage = TrialStage.Previewing;
            return first;
        }

        /// <summary>The rebuild saved where the player was: kept the first time only (later rebuilds start from the preview).</summary>
        public void PlaceSaved(ShellState place) => Return ??= place;

        /// <summary>The page in the theme is up: the two minutes start.</summary>
        public void PreviewShown(long nowMs) => _idle.Start(nowMs);

        /// <summary>The preview's rebuild couldn't start: the first leaves no trial behind; a move to another theme keeps the one on.</summary>
        public void PreviewNotBuilt(bool first)
        {
            if (first) Reset();
        }

        /// <summary>
        /// Leave (the dialog, the two minutes, Scarlett back in front after a game): the theme from before. The dialog's
        /// Leave and the two minutes put the player where the preview began (the theme's page); back from a game, the
        /// player stays where they came back to (Home, after the Home button).
        /// </summary>
        public TrialExit? Leave()
        {
            if (Stage != TrialStage.Previewing || Before is not { } before) return null;
            var exit = new TrialExit(before, LeaveWhenInFront ? null : Return, DropPending: false, SayWentBack: false);
            Reset();
            return exit;
        }

        /// <summary>
        /// The menu button over a game, or Quick access's Home, during a preview: no menu opens over the game; Scarlett comes
        /// to the front instead, and the preview ends there. True when the press is taken this way.
        /// </summary>
        public bool BackToScarlett()
        {
            if (Stage != TrialStage.Previewing) return false;
            LeaveWhenInFront = true;
            return true;
        }

        // ── The Keep theme prompt ────────────────────────────────────────

        /// <summary>Whether Apply or Reset theme may start a prompt now (no preview or prompt is on).</summary>
        public bool CanPropose => Stage == TrialStage.None;

        /// <summary>Apply or Reset theme: the theme pending, the shell being built in it; the prompt shows once it is up (<see cref="Ask"/>).</summary>
        public void Proposing(string themeId, string name, ThemeStartState drawnNow)
        {
            Stage = TrialStage.Asking;
            Before = drawnNow;
            Return = null;
            AskingId = themeId;
            AskingName = name;
            _clock = null;
            LeaveWhenInFront = false;
        }

        /// <summary>
        /// Apply from the preview's dialog: the theme previewed is pending and already drawn, so the prompt asks at once;
        /// Go back draws the theme from before the preview and puts the player where it began.
        /// </summary>
        public bool ApplyPreview(string themeId, string name, long nowMs)
        {
            if (Stage != TrialStage.Previewing) return false;
            Stage = TrialStage.Asking;
            AskingId = themeId;
            AskingName = name;
            LeaveWhenInFront = false;
            Ask(nowMs);
            return true;
        }

        /// <summary>The prompt is up: the countdown starts.</summary>
        public void Ask(long nowMs)
        {
            _clock = new KeepPromptClock();
            _clock.Start(nowMs);
        }

        /// <summary>Keep, written: the trial is over, nothing drawn again.</summary>
        public void Kept() => Reset();

        /// <summary>
        /// Go back (the button, B, Esc) or the countdown at 0: the pending entry dropped, the theme from before drawn again,
        /// the player back where the trial began; after the countdown, a toast names the theme gone back to.
        /// </summary>
        public TrialExit? GoBack(bool timedOut)
        {
            if (Stage != TrialStage.Asking || Before is not { } before) return null;
            var exit = new TrialExit(before, Return, DropPending: true, SayWentBack: timedOut);
            Reset();
            return exit;
        }

        /// <summary>The recovery panel's Reset theme, or a trial's rebuild that failed: the trial ends here, drawing nothing itself.</summary>
        public void Abandon() => Reset();

        // ── The clock ────────────────────────────────────────────────────

        /// <summary>
        /// A look at the clock (a few times a second while a trial is on). The prompt counts down, paused while Scarlett or
        /// the device sleeps, and goes back at 0. The preview leaves after two minutes without a press in Scarlett (input
        /// while another window is in front doesn't count), and as soon as Scarlett is in front again after another window
        /// was a game. A way out the window can't take now is asked for again at the next look.
        /// </summary>
        /// <param name="input">Input since the last look.</param>
        /// <param name="asleep">Scarlett's sleep is on.</param>
        /// <param name="front">Who is in front (<see cref="Front"/>).</param>
        public TrialTick Look(long nowMs, bool input, bool asleep, TrialFront front)
        {
            bool inFront = front == TrialFront.Scarlett;
            switch (Stage)
            {
                case TrialStage.Asking:
                    if (_clock is not { } clock) return TrialTick.Nothing;
                    bool moved = clock.Look(nowMs, asleep);
                    return clock.Expired ? TrialTick.GoBack : moved ? TrialTick.ShowSeconds : TrialTick.Nothing;
                case TrialStage.Previewing:
                    if (front == TrialFront.Game) LeaveWhenInFront = true;
                    bool idle = _idle.Look(nowMs, input && inFront, asleep);
                    return idle || (LeaveWhenInFront && inFront) ? TrialTick.LeavePreview : TrialTick.Nothing;
                default:
                    return TrialTick.Stop;
            }
        }

        /// <summary>
        /// Who is in front: <paramref name="pid"/> is the process the player has in front (the program under Quick access
        /// while that is open over it, GameSession.ForegroundProcessId), <paramref name="isGame"/> whether a process is a
        /// library game's.
        /// </summary>
        public static TrialFront Front(int pid, int ownPid, System.Func<int, bool> isGame) =>
            pid == ownPid ? TrialFront.Scarlett : pid > 4 && isGame(pid) ? TrialFront.Game : TrialFront.Other;

        // ── After a restart ──────────────────────────────────────────────

        /// <summary>
        /// The string the next start shows after a rebuild that failed and restarted Scarlett: a preview's or a prompt's
        /// says the theme wasn't applied and the one from before is back ({0}: its name); any other rebuild's says Scarlett
        /// restarted to finish applying the theme (a way back's too: the theme selected all along is drawn).
        /// </summary>
        public static string RestartNoteKey(RebuildPurpose purpose) => purpose switch
        {
            RebuildPurpose.Preview => "PreviewNotShownRestarted0",
            RebuildPurpose.KeepPrompt => "ThemeNotAppliedRestarted0",
            _ => "ThemeAppliedAfterRestart",
        };

        private void Reset()
        {
            Stage = TrialStage.None;
            Before = null;
            Return = null;
            AskingId = null;
            AskingName = "";
            _clock = null;
            LeaveWhenInFront = false;
        }
    }

    /// <summary>
    /// Whether there was input since the last look, from the latest input time (UserActivity.LastInputTimestamp). Windows'
    /// last-input time (touch, mouse, keyboard) is read up to a second late and dated when the input happened, so a look
    /// that only asked "input after my last look?" missed it whenever it had looked in between; a change in the latest
    /// time is never missed. Free of WinUI.
    /// </summary>
    internal sealed class InputMark
    {
        private long _seen;

        /// <summary>Starts from this latest input time: what came before isn't new.</summary>
        public void Reset(long latest) => _seen = latest;

        /// <summary>True when the latest input time moved on since the last look.</summary>
        public bool Moved(long latest)
        {
            if (latest <= _seen) return false;
            _seen = latest;
            return true;
        }
    }
}
