using System;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// A kind of action a theme preview holds back (docs/theme-packages.md, section 4): each one leaves Scarlett or
    /// changes something (a game, the hardware, Windows, a store, a plugin, a saved file), so while the launcher only
    /// shows how a theme looks it doesn't happen, and the player is told so.
    /// </summary>
    internal enum PreviewGate
    {
        /// <summary>Starting a game (Home, the Library, the game page, search, a link).</summary>
        Launch,
        /// <summary>Waking a game from Quick Resume, from inside Scarlett or from outside (the Xbox button, a notification).</summary>
        Resume,
        /// <summary>Suspending a running game into Quick Resume.</summary>
        Suspend,
        /// <summary>Closing a game, running or suspended.</summary>
        Close,
        /// <summary>Installing or updating a game, a driver or Scarlett.</summary>
        Install,
        /// <summary>Uninstalling a game or freeing space.</summary>
        Uninstall,
        /// <summary>Buying, or opening a store's purchase.</summary>
        Buy,
        /// <summary>Signing in or out of a store or an account.</summary>
        SignIn,
        /// <summary>Power: power limits and modes, fans, charging, sleep and the screen.</summary>
        Power,
        /// <summary>Performance: frame limit, AMD settings, Lossless Scaling, video memory.</summary>
        Performance,
        /// <summary>The control switch (Scarlett taking over the controls, or giving them back).</summary>
        ControlSwitch,
        /// <summary>Opening the full in-game menu.</summary>
        GameMenu,
        /// <summary>Saving a setting, or changing Windows from Settings.</summary>
        SaveSetting,
        /// <summary>A change made from Quick access over Home (its own rows and plugin tabs' rows).</summary>
        QuickAccessChange,
        /// <summary>A plugin's row in a game's ≡ Options.</summary>
        PluginAction,
        /// <summary>Leaving Scarlett: desktop mode, closing or restarting Scarlett.</summary>
        LeaveScarlett,
    }

    /// <summary>
    /// Whether the launcher is showing a theme without having applied it (docs/theme-packages.md, section 4), and the gate
    /// every action <see cref="PreviewGate"/> lists passes: while a preview is on, <see cref="Holds"/> says no to it and
    /// the player hears why. The preview itself (the rebuild, the bar, the View dialog, the timeout) is the shell's; this
    /// is only its state and its gate, free of XAML so the tests can hold it. UI thread.
    /// </summary>
    internal static class ThemePreview
    {
        /// <summary>The theme shown while a preview is on, or null.</summary>
        public static string? PreviewingId { get; private set; }

        /// <summary>The name of the theme shown, for the bar and the dialog ("" when no preview is on).</summary>
        public static string PreviewingName { get; private set; } = "";

        /// <summary>Whether a preview is on: the launcher is drawn in a theme the player hasn't applied.</summary>
        public static bool Active => PreviewingId != null;

        /// <summary>A preview began or ended.</summary>
        public static event Action? Changed;

        /// <summary>
        /// Tells the player an action was held back ("Not while previewing"); set by the shell. Called with the gate, so
        /// the log can say which.
        /// </summary>
        public static Action<PreviewGate>? HeldBack { get; set; }

        /// <summary>
        /// Starts a preview of the installed theme with this ID, as the theme's Preview row does: null when it began, or
        /// why it couldn't (set by the shell). For other screens, such as a store's Browse page.
        /// </summary>
        public static Func<string, string?>? Starter { get; set; }

        /// <summary>Starts a preview of an installed theme: null when it began, or why it couldn't.</summary>
        public static string? Start(string themeId) => Starter is { } start ? start(themeId) : "No shell to preview in.";

        /// <summary>
        /// True when a preview is on, after telling the player the action is held back: the caller then does nothing.
        /// False, at no cost, when no preview is on.
        /// </summary>
        public static bool Holds(PreviewGate gate)
        {
            if (!Active) return false;
            HeldBack?.Invoke(gate);
            return true;
        }

        /// <summary>
        /// How the shell is drawn below the preview's bar (PreviewBar): the scale that fits its full height into the height
        /// under the bar, and where its top left corner goes (centred, below the bar), for a shell of this size. The shell
        /// is still laid out at its full size, so a theme's own spacing shows as it is, only smaller.
        /// </summary>
        public static (double Scale, double Left, double Top) BelowBar(double width, double height, double bar)
        {
            if (width <= 0 || height <= bar) return (1, 0, 0);
            double scale = (height - bar) / height;
            return (scale, width * (1 - scale) / 2, bar);
        }

        /// <summary>
        /// Whether a press on a list's row changes something, so a preview holds it back. A row without an action of its own
        /// steps its value when it has one; in a settings list every row's action changes something, but for one that opens
        /// a page or one marked as changing nothing (a theme's Preview, so another theme can be previewed from a preview).
        /// Plain lists' actions (panels, pickers) are gated where they lead.
        /// </summary>
        public static bool RowChanges(bool invoke, bool adjust, bool settingsRows, bool opensPage, bool changesNothing) =>
            invoke ? settingsRows && !opensPage && !changesNothing : adjust;

        /// <summary>The launcher now shows this theme without applying it.</summary>
        public static void Begin(string themeId, string name)
        {
            PreviewingId = themeId;
            PreviewingName = name;
            Changed?.Invoke();
        }

        /// <summary>The preview is over (Leave, Apply, the timeout, or a rebuild that failed).</summary>
        public static void End()
        {
            if (PreviewingId == null) return;
            PreviewingId = null;
            PreviewingName = "";
            Changed?.Invoke();
        }
    }
}
