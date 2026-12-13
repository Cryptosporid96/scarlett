using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// A tab of Scarlett's full-screen menu (GameMenuSurface). <see cref="Plugin"/> stands for every plugin's tab: which
    /// one shows is GameMenuViewModel.PluginTab, so built-in tabs can be added here without touching plugins'.
    /// </summary>
    internal enum MenuTab { Game, Achievements, Performance, Controller, System, Plugin = 100 }

    /// <summary>
    /// How the menu over a game shows its tabs (ScarlettSettingsData.GameMenuLayout): along a bar at the top, or down a
    /// rail on the left. The menu over Home is a sidebar either way.
    /// </summary>
    internal enum MenuLayout { TopBar, SideRail }

    /// <summary>How the menu over a game is shown (GameMenuSurface), decided as it opens (<see cref="ScarlettMenu.Presentation"/>).</summary>
    internal enum MenuPresentation
    {
        /// <summary>
        /// The game is frozen, under the menu's own window, which never takes the focus: the game's last frame shows
        /// through the menu, darkened.
        /// </summary>
        OverFrozenGame,
        /// <summary>
        /// The game is not frozen and shows through the menu, still running (or paused by its own Escape): the menu's
        /// window takes the focus, so the game stops reading the controller while it is open.
        /// </summary>
        OverRunningGame,
        /// <summary>
        /// In Scarlett's own window, brought to the front, over a blurred copy of the game: for a game in exclusive full
        /// screen, which no window can be shown over.
        /// </summary>
        InScarlett,
    }

    /// <summary>What a press of the menu button (Command Center, Legion L, View + Menu, the keyboard shortcut) does now.</summary>
    internal enum MenuRequestStep
    {
        /// <summary>Scarlett's menu is open (the full menu, over Home, or the quick menu): the press closes it (over a game, the game resumes).</summary>
        CloseMenu,
        /// <summary>A game is starting and the press came from the device's own button: wait for the game.</summary>
        Ignore,
        /// <summary>A recognized game is in front: the menu opens over it.</summary>
        OpenGameMenu,
        /// <summary>Scarlett itself is in front: the menu opens over Home, without a game.</summary>
        OpenHomeMenu,
        /// <summary>The quick menu (QuickMenu): a sidebar over whatever is in front, which keeps running. It took the Command Center widget's place.</summary>
        OpenQuickMenu,
        /// <summary>Another app is in front on a living-room PC: back to Scarlett's Home.</summary>
        ReturnHome,
    }

    /// <summary>
    /// One menu, in its contexts. Over a game it has every tab and opens on the game. Over Home (Scarlett in front, no
    /// game) it is Quick access's card in Scarlett's window: every tab too, opening on the Game tab's lists of what is open
    /// and what was played lately. The tabs themselves, in each context, are the menu's entries (Surfaces.GameMenuEntries).
    /// </summary>
    internal static class ScarlettMenu
    {
        /// <summary>The saved value for the top bar (the default).</summary>
        public const string TopBarValue = "top";
        /// <summary>The saved value for the side rail.</summary>
        public const string SideRailValue = "rail";

        /// <summary>The layout a saved value stands for: "rail" is the side rail; anything else, or nothing, the top bar.</summary>
        public static MenuLayout LayoutFor(string? saved) => saved == SideRailValue ? MenuLayout.SideRail : MenuLayout.TopBar;

        /// <summary>The value saved for a layout.</summary>
        public static string LayoutValue(MenuLayout layout) => layout == MenuLayout.SideRail ? SideRailValue : TopBarValue;

        /// <summary>
        /// How the menu over a game is shown. A game in exclusive full screen hides every window over it, so the menu goes
        /// in Scarlett's window. Otherwise it goes in a window of its own over the game, which shows through it: frozen
        /// under a window that leaves the game the focus when the menu pauses by freezing, or running under one that
        /// takes the focus (the pause setting off, a game paused with Escape, or the menu asked for from the keyboard,
        /// whose keys must reach the menu).
        /// </summary>
        /// <param name="freeze">The pause setting is on and the game can be frozen.</param>
        /// <param name="exclusiveFullScreen">The game holds the display in exclusive full screen.</param>
        /// <param name="preferKeyboard">The menu was asked for from the keyboard (a living-room PC's shortcut).</param>
        public static MenuPresentation Presentation(bool freeze, bool exclusiveFullScreen, bool preferKeyboard)
        {
            if (exclusiveFullScreen) return MenuPresentation.InScarlett;
            return freeze && !preferKeyboard ? MenuPresentation.OverFrozenGame : MenuPresentation.OverRunningGame;
        }

        /// <summary>A quick tile's percent (brightness, volume) after a press: 5 a step, within 0–100.</summary>
        public static int StepPercent(int current, int dir) => Math.Clamp(current + 5 * Math.Sign(dir), 0, 100);

        /// <summary>A tile that cycles (the overlay's style): the next choice, back to the first after the last. An unknown one counts as the first.</summary>
        public static int NextInCycle(int count, int index) => count <= 0 ? -1 : (Math.Clamp(index, 0, count - 1) + 1) % count;

        /// <summary>
        /// How many columns of cards the settings tabs have (full screen): as many as fit across <paramref name="width"/>
        /// at <paramref name="minColumn"/> wide or more with <paramref name="gap"/> between, from one to <paramref name="max"/>.
        /// </summary>
        public static int BoardColumns(double width, double minColumn, double gap, int max = 3)
        {
            if (double.IsNaN(width) || minColumn <= 0) return 1;
            return Math.Clamp((int)Math.Floor((width + gap) / (minColumn + gap)), 1, Math.Max(1, max));
        }

        /// <summary>A column's width: the columns share <paramref name="width"/>, but none grows past <paramref name="maxColumn"/>.</summary>
        public static double BoardColumnWidth(double width, int columns, double gap, double maxColumn)
        {
            columns = Math.Max(1, columns);
            return Math.Max(0, Math.Min(maxColumn, (width - gap * (columns - 1)) / columns));
        }

        /// <summary>
        /// Which column each card goes in, in order: the next card goes to the shortest of the columns so far (the first of
        /// equals). When even that one has no room left under <paramref name="room"/> for it, it starts a column of its own
        /// past the last, and the board pages sideways. A card is never split; one taller than the room has a column to itself.
        /// </summary>
        public static int[] PlaceCards(IReadOnlyList<double> heights, int columns, double room, double gap)
        {
            var used = new List<double>();
            for (int c = 0; c < Math.Max(1, columns); c++) used.Add(0);
            var place = new int[heights.Count];
            for (int i = 0; i < heights.Count; i++)
            {
                int c = 0;
                for (int j = 1; j < used.Count; j++)
                    if (used[j] < used[c]) c = j;
                if (used[c] > 0 && used[c] + gap + heights[i] > room)
                {
                    used.Add(0);
                    c = used.Count - 1;
                }
                used[c] += (used[c] > 0 ? gap : 0) + Math.Max(0, heights[i]);
                place[i] = c;
            }
            return place;
        }

        /// <summary>
        /// The tab the menu opens on: the Game tab, over a game and over Home alike (over Home it holds the card's lists of
        /// what is open and what was played lately). A caller that asks for a tab (the header's power button, the tour's
        /// System stop) gets that one instead.
        /// </summary>
        public static MenuTab Opening(bool home) => MenuTab.Game;

        /// <summary>
        /// The place in a strip of <paramref name="count"/> tabs LB (-1) or RB (+1) moves to from <paramref name="at"/>:
        /// round the ends, as on Home. From no place (-1), the first; in an empty strip, none (-1).
        /// </summary>
        public static int Next(int count, int at, int dir)
        {
            if (count <= 0) return -1;
            if (at < 0 || at >= count) return 0;
            return ((at + dir) % count + count) % count;
        }

        /// <summary>
        /// The first of <paramref name="shown"/> tabs a window over a strip of <paramref name="count"/> shows so the tab at
        /// <paramref name="index"/> is in it: where it was (<paramref name="first"/>; -1 before it was placed) if the tab
        /// already is, else moved by the least that brings it in, so going round the ends jumps to the other end.
        /// </summary>
        public static int WindowStart(int first, int index, int count, int shown)
        {
            if (count <= shown) return 0;
            if (first < 0) first = 0;
            if (index < first) first = index;
            else if (index >= first + shown) first = index - shown + 1;
            return Math.Clamp(first, 0, count - shown);
        }

        /// <summary>
        /// What a menu button press does, in this order: an open menu closes; while a game starts, a press from the
        /// device's button opens Quick access over the loading screen (the full menu waits for the game's window), and
        /// other presses do what they did before the menu came to Home; a recognized game in front gets the menu when the
        /// in-game menu is on; Scarlett in front gets the menu
        /// over Home, whatever the setting and the device; anything else (another game, an app, the desktop) gets the
        /// quick menu or, on a living-room PC, goes Home.
        /// </summary>
        /// <param name="quickMenuOutside">The press came from the device's Command Center button (the quick menu is its fallback).</param>
        public static MenuRequestStep Decide(bool menuOpen, bool gameStarting, bool inGameMenu, bool gameInFront,
            bool scarlettInFront, bool quickMenuOutside)
        {
            if (menuOpen) return MenuRequestStep.CloseMenu;
            if (gameStarting)
            {
                if (quickMenuOutside) return MenuRequestStep.OpenQuickMenu;
                return scarlettInFront ? MenuRequestStep.Ignore : MenuRequestStep.ReturnHome;
            }
            if (inGameMenu && gameInFront) return MenuRequestStep.OpenGameMenu;
            if (scarlettInFront) return MenuRequestStep.OpenHomeMenu;
            return quickMenuOutside ? MenuRequestStep.OpenQuickMenu : MenuRequestStep.ReturnHome;
        }
    }
}
