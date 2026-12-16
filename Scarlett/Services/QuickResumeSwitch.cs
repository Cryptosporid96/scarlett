using Scarlett.Models;

namespace Scarlett.Services
{
    /// <summary>
    /// "Suspend when switching games" (Settings → Quick Resume): which game goes into Quick Resume when another is
    /// started or woken from Scarlett. Starting a game (LaunchSurface) and waking one (ResumeTransition, whichever screen
    /// asked: Home, the game's page, Library, Quick access after Back to Scarlett) ask this first, through
    /// HomeFeed.SuspendRunningOtherThan.
    /// </summary>
    internal static class QuickResumeSwitch
    {
        /// <summary>
        /// The game running behind Scarlett that is suspended before <paramref name="next"/> comes up, or null: the
        /// setting is off, nothing runs, it is that same game, or it is an app (Quick Resume holds games).
        /// </summary>
        internal static Game? ToSuspend(bool suspendOnSwitch, Game? running, Game next) =>
            suspendOnSwitch && running != null && running.Key != next.Key && !running.IsApp ? running : null;
    }
}
