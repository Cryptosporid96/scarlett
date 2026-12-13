using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.IO;
using Windows.Storage;

namespace Scarlett.Extensions
{
    // The live rebuild (docs/theme-packages.md, section 3): the theme the next shell draws, and the file a rebuild that
    // failed leaves for the restart after it.
    internal static partial class ActiveTheme
    {
        /// <summary>
        /// The theme the shell is built again in, loaded and validated from the store (<see cref="ThemeStart.ForRebuild"/>),
        /// becomes the one every arrangement takes from here (<see cref="Start"/>). Whether this start's marker still
        /// waits to be cleared is kept: a rebuild isn't a start. Returns the new state.
        /// </summary>
        public static ThemeStartState UseForRebuild(string themeId)
        {
            ThemeStartState next;
            try
            {
                next = ThemeStart.ForRebuild(Store, themeId);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[Themes] {themeId}: the store couldn't be read ({e.Message}); Scarlett Default");
                next = new ThemeStartState(Layout.ThemeLoader.DefaultId, null, themeId, ThemeStartNote.CantBeUsed, false);
            }
            Start = next with { Marked = Start.Marked };
            return Start;
        }

        /// <summary>
        /// The theme the shell is built again in, loaded and checked already (the theme preview, Apply and the Keep theme
        /// prompt check it before anything is torn down), or a state saved before (the theme drawn before a preview or a
        /// prompt, drawn again), becomes the one every arrangement takes. As with <see cref="UseForRebuild(string)"/>, this
        /// start's marker is kept as it is. Returns the new state.
        /// </summary>
        public static ThemeStartState UseChecked(ThemeStartState next)
        {
            Start = next with { Marked = Start.Marked };
            return Start;
        }

        /// <summary>Puts a state saved before a rebuild back (the rebuild failed and the previous theme is drawn again).</summary>
        public static void UseAgain(ThemeStartState state) => Start = state;

        private static bool _startFinishedEarly;

        /// <summary>
        /// A theme other than this start's is about to be drawn (a preview, or Apply with the Keep theme prompt) before the
        /// shell's ten seconds are up: the player has used the shell, so this start finished, and its marker goes now. A
        /// crash while the other theme is on screen is then counted against no theme: not against the theme previewed or
        /// pending, which the marker never names, nor against the one selected, which started properly. UI thread; one
        /// small file deleted, once.
        /// </summary>
        public static void FinishStartEarly()
        {
            if (!Start.Marked || _startFinishedEarly) return;
            _startFinishedEarly = true;
            try
            {
                Store.ShellInteractive();
                DebugLogger.Log("[Themes] start marker cleared early: another theme is drawn before the ten seconds were up");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log("[Themes] start marker not cleared early: " + e.Message);
            }
        }

        /// <summary><c>LocalState\shell-state.json</c>: what a rebuild that failed leaves for the restart after it (<see cref="ShellStateFile"/>).</summary>
        public static string ShellStateFilePath => Path.Combine(ApplicationData.Current.LocalFolder.Path, ShellStateFile.Name);
    }
}
