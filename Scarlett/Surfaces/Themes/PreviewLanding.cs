using System.Collections.Generic;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// Where a preview puts the player (docs/theme-packages.md, section 4): the state saved before the rebuild, with Settings
    /// closed and nothing open over the tab, on Home where its layout starts. Each tab's own pick and the Library's are
    /// kept, so moving to them shows what the player left there. The state as saved is kept separately: Leave, the timeout
    /// and the Keep prompt's Go back put the player back there (the theme's page in Settings). Free of WinUI.
    /// </summary>
    internal static class PreviewLanding
    {
        /// <summary>The state a preview's rebuild puts back.</summary>
        public static ShellState Of(ShellState saved) => saved with
        {
            Tab = ShellTabs.Home,
            Cursor = null,
            Overlays = new List<OverlayState>(),
            Settings = null,
        };
    }
}
