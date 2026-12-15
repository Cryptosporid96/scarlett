using Microsoft.UI.Dispatching;
using Scarlett.Extensions;
using Scarlett.Services;
using System;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Scarlett.Theming
{
    /// <summary>
    /// The accent, highlight and background choices (Settings → Appearance → Colors, and the Colors page of the update screen
    /// and setup): the accent one pick for every theme, the highlight and background each theme's own
    /// (<see cref="ThemeColorPicks"/>). Applies the saved ones at launch, follows Windows' accent while that is the choice,
    /// and saves new ones, the highlight and background for the theme in use. Every change of the accent or the highlight
    /// raises <see cref="Palette.Changed"/> on the UI thread, which the shared brushes
    /// (TokenResources) and anything that keeps its own copy of a color listen to. The background family is set when the
    /// shell is built (PackageTokens), as every other token is.
    /// </summary>
    internal static class Appearance
    {
        private static DispatcherQueue? _ui;
        // Kept alive: ColorValuesChanged stops when the UISettings is collected.
        private static UISettings? _windows;

        /// <summary>At launch, on the UI thread, before any window is built.</summary>
        internal static void Start()
        {
            _ui = DispatcherQueue.GetForCurrentThread();
            Apply();
            try
            {
                _windows = new UISettings();
                // Raised on a background thread, also for changes that aren't the accent; ApplyChoices only raises
                // Palette.Changed when a color really changed.
                _windows.ColorValuesChanged += (_, _) => _ui?.TryEnqueue(Apply);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Appearance] can't follow Windows' accent: {ex.Message}");
            }
            // Windows' Animation effects: off turns Scarlett's motion off too (Motion.Scale 0).
            try
            {
                if (_windows != null)
                {
                    Motion.WindowsAnimations = _windows.AnimationsEnabled;
                    _windows.AnimationsEnabledChanged += (settings, _) => _ui?.TryEnqueue(() => Motion.WindowsAnimations = settings.AnimationsEnabled);
                    if (!Motion.WindowsAnimations) DebugLogger.Log("[Appearance] Windows' animation effects are off: no motion");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Appearance] can't follow Windows' animation effects: {ex.Message}");
            }
        }

        /// <summary>The picks saved for the theme drawn since this start (or the last live rebuild), or null.</summary>
        private static ColorPicks? Picks => ThemeColorPicks.For(SettingsStore.Data.ThemeColors, ActiveTheme.InUseId);

        /// <summary>
        /// The accent choice: one pick for every theme, so applying or leaving a theme doesn't change it. The theme's own
        /// accent shows only where it is the Theme entry.
        /// </summary>
        internal static string Accent => SettingsStore.Data.AccentColor ?? Palette.WindowsAccentChoice;

        /// <summary>The choices of the theme in use: the player's picks for it, or its own colours where it gives them.</summary>
        internal static string Highlight => ThemeColorChoice.Pick(Picks?.Highlight, ThemeGivesHighlight, Palette.WhiteHighlight);
        internal static string Background => ThemeColorChoice.Pick(Picks?.Background, ThemeGivesBackground, BackgroundChoice.Scarlett);

        /// <summary>
        /// Saves a new choice, the accent for every theme and the highlight for the theme in use, and shows it everywhere.
        /// Null keeps that one as it is.
        /// </summary>
        internal static void Choose(string? accent = null, string? highlight = null)
        {
            if (accent != null) SettingsStore.Data.AccentColor = accent;
            if (highlight != null) ThemeColorPicks.Edit(SettingsStore.Data.ThemeColors, ActiveTheme.InUseId).Highlight = highlight;
            SettingsStore.Save();
            DebugLogger.Log($"[Appearance] {ActiveTheme.InUseId}: accent {Accent}, highlight {Highlight}");
            Apply();
            // Whether the theme's colours or the player's show changed: the widget is sent the ones that show.
            Layout.Rendering.PackageTokens.ChoicesChanged();
        }

        /// <summary>
        /// Saves a new background for the theme in use. It shows once the shell is built again (Settings → System builds
        /// it again in the theme in use), since the background family is read when a screen is built.
        /// </summary>
        internal static void ChooseBackground(string background)
        {
            ThemeColorPicks.Edit(SettingsStore.Data.ThemeColors, ActiveTheme.InUseId).Background = background;
            SettingsStore.Save();
            DebugLogger.Log($"[Appearance] {ActiveTheme.InUseId}: background {background}");
        }

        /// <summary>Whether the theme in use sets an accent: Settings → Appearance → Accent colour then offers a Theme entry (<see cref="ThemeColorChoice"/>).</summary>
        internal static bool ThemeGivesAccent => _themeAccent != null;

        /// <summary>Whether the theme in use sets the highlight (<c>focusRing</c>): Highlight colour then offers a Theme entry.</summary>
        internal static bool ThemeGivesHighlight => _themeRing != null;

        /// <summary>Whether the theme's accent family shows: the player's accent choice is Theme and the theme gives one.</summary>
        internal static bool ThemeAccentShows => ThemeColorChoice.Shows(Accent, ThemeGivesAccent);

        /// <summary>Whether the theme's highlight shows: the player's highlight choice is Theme and the theme gives one.</summary>
        internal static bool ThemeHighlightShows => ThemeColorChoice.Shows(Highlight, ThemeGivesHighlight);

        /// <summary>
        /// Whether the theme in use sets any of the background family (<see cref="BackgroundChoice.Tokens"/>): Background
        /// then offers a Theme entry. Scarlett Default doesn't count: its background is the Scarlett entry. Set by
        /// PackageTokens as the theme's values are applied, at start and in a live rebuild.
        /// </summary>
        internal static bool ThemeGivesBackground { get; set; }

        /// <summary>Whether the theme's background family shows: the player's background choice is Theme and the theme gives one.</summary>
        internal static bool ThemeBackgroundShows => ThemeColorChoice.Shows(Background, ThemeGivesBackground);

        /// <summary>
        /// Shows a choice everywhere without saving it: the update screen and setup preview a color as it is selected, and
        /// save only when they finish. <see cref="Apply"/> puts the saved choices back.
        /// </summary>
        internal static void Preview(string? accent, string? highlight) => Show(accent ?? Accent, highlight ?? Highlight);

        /// <summary>Shows the saved choices (under the applied theme's colors, where it gives any).</summary>
        internal static void Apply() => Show(Accent, Highlight);

        // The applied theme's accent family and highlight, each null where the theme leaves the player's choice.
        private static Color? _themeAccent, _themeMuted, _themeDim, _themeRing;

        /// <summary>
        /// The applied theme's values for the accent family and the highlight (Layout/Rendering/PackageTokens.cs). They show
        /// where the Theme entry is the choice (decision 3, <see cref="ThemeColorChoice"/>): the accent family when the
        /// one accent pick is Theme, the highlight when the theme's highlight choice is, which it is for a theme the player
        /// picked no highlight for; otherwise the player's choice shows. Null gives the player's choice back. Scarlett Default gives
        /// none, so applying it again shows the player's choices.
        /// </summary>
        internal static void UseThemeColors(Color? accent, Color? muted, Color? dim, Color? ring)
        {
            _themeAccent = accent;
            _themeMuted = muted;
            _themeDim = dim;
            _themeRing = ring;
            Apply();
        }

        private static void Show(string accent, string highlight)
        {
            Resolve(accent, highlight, out Color accentColor, out Color muted, out Color dim, out Color ring);
            Palette.SetAccentColors(accentColor, muted, dim, ring);
        }

        /// <summary>
        /// The colours a choice gives, as <see cref="Palette.Resolve"/> does, with the Theme entry giving the theme's
        /// colours: for previews of a choice not made yet (ColorSample).
        /// </summary>
        internal static void Resolve(string accent, string highlight, out Color accentColor, out Color muted, out Color dim, out Color ring)
        {
            Palette.Resolve(accent, highlight, out accentColor, out muted, out dim, out ring);
            if (ThemeColorChoice.Shows(accent, _themeAccent != null))
            {
                accentColor = _themeAccent!.Value;
                muted = _themeMuted ?? muted;
                dim = _themeDim ?? dim;
                // "Same as accent" follows the accent that shows.
                if (highlight == Palette.AccentHighlight) ring = accentColor;
            }
            if (ThemeColorChoice.Shows(highlight, _themeRing != null)) ring = _themeRing!.Value;
        }
    }
}
