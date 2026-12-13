namespace Scarlett.Services
{
    /// <summary>What a button set to Record what happened does now (<see cref="RecordWhenInFront.Next"/>).</summary>
    internal enum RecordStep
    {
        /// <summary>The game's window is in front: the keys go now.</summary>
        Send,
        /// <summary>The game's window isn't in front yet: look again after <see cref="RecordWhenInFront.PollMs"/>.</summary>
        Wait,
        /// <summary>There was no game's window to record at the press (Home in front, or a menu over Home): nothing is sent.</summary>
        NothingToRecord,
        /// <summary>Dropped: a menu opened again before the game's window was back in front.</summary>
        MenuOpened,
        /// <summary>The game's window wasn't back in front within <see cref="RecordWhenInFront.WaitMs"/>: nothing is sent.</summary>
        GaveUp,
    }

    /// <summary>
    /// A device button set to Record what happened (a hold, a press, a secondary function, a Desktop map button). Game
    /// Bar records the window in front, and a press that closes Scarlett's menu only starts handing the focus back to
    /// the game (Quick access waits until the controller's buttons are let go). So the window to record is noted at the
    /// press, before the menu closes (the window the menu is over, or with no menu the window in front if it isn't
    /// Scarlett's), and the keys go only once that very window is in front, as the Quick access Record tile does
    /// (QuickMenu.AfterClose): never to whatever else came to the front meanwhile. Free of Windows calls so it can be
    /// tested; MainWindow notes the window, looks at what is in front and sends.
    /// </summary>
    internal static class RecordWhenInFront
    {
        /// <summary>How often it looks for the game's window in front again: as the Record tile.</summary>
        public const int PollMs = QuickMenu.BackToFrontPollMs;

        /// <summary>How long it looks at most: as the Record tile, which outlasts the hand-back's own wait for a held button.</summary>
        public const int WaitMs = QuickMenu.BackToFrontWaitMs;

        /// <summary>
        /// No window was noted at the press (<paramref name="hasTarget"/> false): nothing to record, nothing waits. A menu
        /// is open (<paramref name="menuOpen"/>; the press closed the one that was, so this one opened since): dropped.
        /// The noted window is in front (<paramref name="targetInFront"/>): send. Otherwise wait, up to
        /// <see cref="WaitMs"/> (<paramref name="waitedMs"/>), then give up: another window in front is never recorded
        /// in its place.
        /// </summary>
        public static RecordStep Next(bool hasTarget, bool targetInFront, bool menuOpen, long waitedMs)
        {
            if (!hasTarget) return RecordStep.NothingToRecord;
            if (menuOpen) return RecordStep.MenuOpened;
            if (targetInFront) return RecordStep.Send;
            return waitedMs < WaitMs ? RecordStep.Wait : RecordStep.GaveUp;
        }

        /// <summary>The log line for a press that sent nothing; null for <see cref="RecordStep.Send"/> and <see cref="RecordStep.Wait"/>.</summary>
        public static string? Reason(RecordStep step, long waitedMs) => step switch
        {
            RecordStep.NothingToRecord => "[Record] not sent: there is no game in front to record",
            RecordStep.MenuOpened => $"[Record] not sent: a menu opened {waitedMs} ms after the press, before the game was back in front",
            RecordStep.GaveUp => $"[Record] not sent: the game's window wasn't back in front after {waitedMs} ms",
            _ => null,
        };
    }
}
