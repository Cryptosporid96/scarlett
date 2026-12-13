namespace Scarlett.Services
{
    /// <summary>What is in front when a button asks Windows to record what happened (<see cref="RecordWhenInFront.Next"/>).</summary>
    internal enum FrontWindow
    {
        /// <summary>A window of another process: the game or app to record.</summary>
        Other,
        /// <summary>One of Scarlett's own windows: Home, or a menu over a game.</summary>
        Scarlett,
        /// <summary>No window: Windows reports none for a moment while the focus changes hands.</summary>
        None,
    }

    /// <summary>What a button set to Record what happened does now (<see cref="RecordWhenInFront.Next"/>).</summary>
    internal enum RecordStep
    {
        /// <summary>The game is in front: the keys go now.</summary>
        Send,
        /// <summary>The game isn't in front yet: look again after <see cref="RecordWhenInFront.PollMs"/>.</summary>
        Wait,
        /// <summary>Scarlett is in front and no menu was closed for the press: there is no game to record.</summary>
        NothingToRecord,
        /// <summary>The game wasn't back in front within <see cref="RecordWhenInFront.WaitMs"/>: nothing is sent.</summary>
        GaveUp,
    }

    /// <summary>
    /// A device button set to Record what happened (a hold, a press, a secondary function, a Desktop map button). Game
    /// Bar records the window in front, and a press that closes Scarlett's menu only starts handing the focus back to
    /// the game (Quick access waits until the controller's buttons are let go), so the keys wait until the game is in
    /// front again, as the Quick access Record tile does (QuickMenu.AfterClose). Free of Windows calls so it can be
    /// tested; MainWindow looks at what is in front and sends.
    /// </summary>
    internal static class RecordWhenInFront
    {
        /// <summary>How often it looks for the game in front again: as the Record tile.</summary>
        public const int PollMs = QuickMenu.BackToFrontPollMs;

        /// <summary>How long it looks at most: as the Record tile, which outlasts the hand-back's own wait for a held button.</summary>
        public const int WaitMs = QuickMenu.BackToFrontWaitMs;

        /// <summary>
        /// Another window in front: send, at once. Scarlett in front with no menu closed for this press: Home is in front
        /// and there is nothing to record, so nothing waits. Otherwise (a menu was just closed and the focus is on its way
        /// back, or no window is in front for a moment) wait, up to <see cref="WaitMs"/>
        /// (<paramref name="waitedMs"/>); after that give up rather than record the wrong window.
        /// </summary>
        public static RecordStep Next(FrontWindow front, bool menuClosed, long waitedMs)
        {
            if (front == FrontWindow.Other) return RecordStep.Send;
            if (front == FrontWindow.Scarlett && !menuClosed) return RecordStep.NothingToRecord;
            return waitedMs < WaitMs ? RecordStep.Wait : RecordStep.GaveUp;
        }

        /// <summary>
        /// The log line for a press that sent nothing (<see cref="RecordStep.NothingToRecord"/>,
        /// <see cref="RecordStep.GaveUp"/>, which names what was still in front); null for the others.
        /// </summary>
        public static string? Reason(RecordStep step, FrontWindow front, long waitedMs) => step switch
        {
            RecordStep.NothingToRecord => "[Record] not sent: Scarlett is in front and there is no game to record",
            RecordStep.GaveUp => $"[Record] not sent: the game wasn't back in front after {waitedMs} ms ("
                + (front == FrontWindow.None ? "no window in front" : "Scarlett's own window still in front") + ")",
            _ => null,
        };
    }
}
