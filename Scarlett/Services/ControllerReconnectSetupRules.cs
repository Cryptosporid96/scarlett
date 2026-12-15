namespace Scarlett.Services
{
    /// <summary>
    /// The decisions of the update screen's Gamepad only set-up page on the Legion Go line-up (Go, Go 2, Go S), free of
    /// Windows calls so they can be tested. A Legion Go has no switch for the whole controller: only the gamepad's,
    /// which needs GamepadRestart's tasks (one admin approval). Without them nothing brings the controller back to a
    /// game frozen through a sleep, so the update screen offers the set-up as well as Settings.
    /// </summary>
    internal static class ControllerReconnectSetupRules
    {
        /// <summary>How often the update screen reads the tasks' state while it may still be being checked, in milliseconds.</summary>
        public const int ReadIntervalMs = 500;

        /// <summary>
        /// How many readings the update screen takes at most. The check at start runs three task queries of up to 5 s
        /// each, so 16 s covers even the slowest one.
        /// </summary>
        public const int MostReadings = 32;

        /// <summary>
        /// Readings in a row with the gamepad found and no tasks before that counts as known. The check marks the
        /// gamepad found before it looks for the tasks, so for a moment "no tasks" only means "not looked yet".
        /// </summary>
        public const int ReadingsToSettle = 3;

        /// <summary>
        /// The page can exist here: a Legion Go used as a handheld, whose controller Scarlett can switch, where Gamepad
        /// only is offered (IControllerPower.OffersGamepadOnly, false on the Legion Go line-up since 2026-12-15, so the
        /// page no longer shows; it stays unseen, so it can come back once the switch works there).
        /// </summary>
        public static bool CanRun(bool legion, bool livingRoom, bool hasControllerPower, bool offered) => legion && !livingRoom && hasControllerPower && offered;

        /// <summary>
        /// The update screen asks: a Legion Go used as a handheld where the tasks can be set up and are not, once that is
        /// known (<see cref="Known"/>). Always in the dev preview, but never where Gamepad only isn't offered
        /// (<paramref name="offered"/>), the dev preview included: the page is retired there, not only hidden.
        /// </summary>
        public static bool AskOnUpdate(bool legion, bool livingRoom, bool tasksAvailable, bool tasksInstalled, bool known, bool preview, bool offered) =>
            offered && (preview || (legion && !livingRoom && tasksAvailable && !tasksInstalled && known));

        /// <summary>
        /// Whether the tasks' state can be trusted: they were found, or the gamepad has been found without them for
        /// <see cref="ReadingsToSettle"/> readings in a row (<paramref name="readingsWithoutTasks"/>).
        /// </summary>
        public static bool Known(bool tasksInstalled, int readingsWithoutTasks) => tasksInstalled || readingsWithoutTasks >= ReadingsToSettle;

        /// <summary>
        /// When the update screen is done, the page counts as offered for good: always off a Legion Go (it never applies
        /// there); on one, only when the tasks' state was known while the device was used as a handheld, and the page
        /// was then either not wanted (the tasks are set up, or can't be) or really shown. Otherwise the screen closed
        /// before the check at start had answered, the answer came after the player had passed the page's place, or the
        /// device was docked as a console, and the page stays to be offered after the next update.
        /// </summary>
        public static bool SeenWhenDone(bool legion, bool livingRoom, bool known, bool wanted, bool shown) =>
            !legion || (!livingRoom && known && (!wanted || shown));

        /// <summary>The update screen stops reading: the tasks were found (that never changes back on its own), or it has read long enough.</summary>
        public static bool StopReading(bool tasksInstalled, int readings) => tasksInstalled || readings >= MostReadings;
    }
}
