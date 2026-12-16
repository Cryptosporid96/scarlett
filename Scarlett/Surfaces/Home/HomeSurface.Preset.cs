using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;

namespace Scarlett.Surfaces
{
    // The hero's Game preset button and the power in its line. While the game picked has its preset on, a third button
    // after Play and Options shows the power that applies now (the summary where Scarlett doesn't control power) over a
    // small "Game preset on" with a green dot; A on it opens the Game preset editor (≡ Options' panels:
    // GamePresetRequested). It is 46 tall like Play and Options, so the framed card (Blades) leaves the same room under
    // it. Its text is read without waiting on a driver (GamePresetText.PowerSeen), as it is drawn on every move.
    internal sealed partial class HomeSurface
    {
        /// <summary>The hero's Game preset button was pressed: the editor for the game (GameOptionsPanels.OpenGamePreset).</summary>
        internal event Action<Game>? GamePresetRequested;

        private Border PresetButton => _ui.PresetButton;
        private TextBlock PresetButtonText => _ui.PresetButtonText;

        /// <summary>The hero's buttons there are now: Play, Options on a game, and the Game preset button while it shows.</summary>
        private int HeroButtonCount =>
            PresetButton.Visibility == Visibility.Visible ? 3 : OptionsButton.Visibility == Visibility.Visible ? 2 : 1;

        /// <summary>
        /// Set while a move along Home's row brings the hero up to date (OnHomeFocusChanged), which updates the footer
        /// itself right after: the button coming or going then leaves the footer to it rather than drawing it twice.
        /// </summary>
        private bool _footerFollows;

        /// <summary>
        /// The button shown or hidden for the hero's game (HomeViewModel.ShowsPresetButton), with the power that applies
        /// now on the power source in use. A cursor on it when it goes moves back to Options. While it shows, the
        /// achievements pill steps aside, so the buttons and the time played still fit the hero's width.
        /// <paramref name="statsFollow"/>: the hero's stats are placed right after for the same game (UpdateHeroMeta:
        /// ShowHeroStats reads the button's visibility for the pill), so the pill is left to them; called before them, so
        /// they see the button as it is for that game and not the one before.
        /// </summary>
        private void UpdatePresetButton(bool statsFollow = false)
        {
            var g = HeroGame;
            bool show = HomeViewModel.ShowsPresetButton(g, g != null && GamePresets.IsOn(g), GamePresets.InForceHere);
            if (show)
            {
                bool power = PowerService.Supported && PowerService.ScarlettControl;
                var text = power ? GamePresetText.PowerSeen(g!, PowerService.Source) : GamePresetText.Summary(g!);
                if (PresetButtonText.Text != text) PresetButtonText.Text = text;
            }
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (PresetButton.Visibility == visibility) return;
            PresetButton.Visibility = visibility;
            if (!show && HeroPlace == 2) _host.MoveCursor(_regions.Buttons, 1);
            if (!statsFollow && _achPill != null && _playedPill != null)
            {
                if (show) _achPill.Visibility = Visibility.Collapsed;
                HeroStats.Visibility = _playedPill.Visibility == Visibility.Visible || _achPill.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            }
            RefreshFocus();
            if (!_footerFollows) _host.UpdateFooter();
        }

        /// <summary>
        /// The hero line's power part: nothing while the game's preset is on (its button says it); otherwise, with
        /// Scarlett controlling power, the power that applies now on the source in use ("  ·  Power: 15 W on battery").
        /// Reads no driver.
        /// </summary>
        private static string HeroPowerLine(Game g)
        {
            bool preset = HomeViewModel.ShowsPresetButton(g, GamePresets.IsOn(g), GamePresets.InForceHere);
            if (preset || !PowerService.Supported || !PowerService.ScarlettControl) return "";
            var source = PowerService.Source;
            return L10n.Get("PowerColon") + GamePresetText.PowerSeen(g, source, inForce: true) + " " + PowerService.SourceName(source);
        }

        /// <summary>A on the Game preset button: the editor for the hero's game.</summary>
        private void OpenHeroPreset()
        {
            if (HeroGame is Game g) GamePresetRequested?.Invoke(g);
        }
    }
}
