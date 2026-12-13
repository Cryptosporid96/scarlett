namespace Scarlett.Surfaces
{
    /// <summary>Why the shell can't be built again now (docs/theme-packages.md, section 3, "When"), or <see cref="None"/>.</summary>
    internal enum ShellRebuildBlock
    {
        /// <summary>It can be built again now.</summary>
        None,
        /// <summary>The launcher isn't on screen and in front (a game, another app or desktop mode has the screen).</summary>
        NotInFront,
        /// <summary>A game is starting: the loading screen is up.</summary>
        GameStarting,
        /// <summary>The control switch is running, or showing how it went.</summary>
        ControlSwitch,
        /// <summary>A store sign-in is in progress.</summary>
        SignIn,
        /// <summary>Scarlett's menu, or Quick access, is over a game.</summary>
        MenuOverGame,
        /// <summary>The device is going to sleep or waking.</summary>
        Asleep,
        /// <summary>A rebuild is running already.</summary>
        Rebuilding,
        /// <summary>Scarlett's update is downloading or its Setup starting, which closes Scarlett.</summary>
        Updating,
    }

    /// <summary>What the shell is doing, as the rule below reads it.</summary>
    internal readonly record struct ShellRebuildFacts(
        bool LauncherInFront,
        bool GameStarting,
        bool ControlSwitchRunning,
        bool SignInOpen,
        bool MenuOverGame,
        bool Asleep,
        bool Rebuilding,
        bool Updating = false);

    /// <summary>
    /// When the shell may be torn down and built again in a new theme: only with the launcher in front and nothing in
    /// flight, Scarlett's own update included. Games frozen in Quick Resume, game downloads, the frame counter overlay and the widget don't stop it: none of
    /// them belongs to the shell page. Free of WinUI.
    /// </summary>
    internal static class ShellRebuildRules
    {
        /// <summary>The first reason the shell can't be built again now, or <see cref="ShellRebuildBlock.None"/>.</summary>
        public static ShellRebuildBlock Check(ShellRebuildFacts facts)
        {
            if (facts.Rebuilding) return ShellRebuildBlock.Rebuilding;
            // Setup will close Scarlett: no preview, prompt or new theme is begun that it would cut short.
            if (facts.Updating) return ShellRebuildBlock.Updating;
            if (facts.Asleep) return ShellRebuildBlock.Asleep;
            // A game starting or the menu over a game is the more useful thing to say, though Scarlett isn't in front then.
            if (facts.GameStarting) return ShellRebuildBlock.GameStarting;
            if (facts.MenuOverGame) return ShellRebuildBlock.MenuOverGame;
            if (facts.ControlSwitchRunning) return ShellRebuildBlock.ControlSwitch;
            if (facts.SignInOpen) return ShellRebuildBlock.SignIn;
            if (!facts.LauncherInFront) return ShellRebuildBlock.NotInFront;
            return ShellRebuildBlock.None;
        }
    }
}
