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

        /// <summary>Puts a state saved before a rebuild back (the rebuild failed and the previous theme is drawn again).</summary>
        public static void UseAgain(ThemeStartState state) => Start = state;

        /// <summary><c>LocalState\shell-state.json</c>: what a rebuild that failed leaves for the restart after it (<see cref="ShellStateFile"/>).</summary>
        public static string ShellStateFilePath => Path.Combine(ApplicationData.Current.LocalFolder.Path, ShellStateFile.Name);
    }
}
