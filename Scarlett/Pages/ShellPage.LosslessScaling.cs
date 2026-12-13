using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Pages
{
    // Lossless Scaling (the player's own copy of a separate app): the in-game menu's card on the Performance tab (its rows
    // in Settings → Performance are PerformanceSettingsRows'). Shown only where it is installed; the work is in
    // Services/LosslessScaling.cs.
    public sealed partial class ShellPage
    {
        /// <summary>The frame generation picked with ‹ › on the card, applied with A (each change restarts Lossless Scaling); null: none picked.</summary>
        private int? _lsMenuChoice;

        /// <summary>The card's rows, through the menu's own Row builder (label, value, A action, ← / → change, detail).</summary>
        private void FillLosslessScalingCard(StackPanel body, Game game, Func<string, Func<string>, Action?, Action<int>?, string?, Border> row)
        {
            _lsMenuChoice = null;
            // Frame generation through Lossless Scaling's settings, where Scarlett can change them.
            if (LosslessScaling.SettingsEditable)
                row(L10n.Get("LosslessFrameGeneration"), () => LosslessFrameGenValue(game), () => MenuLosslessFrameGen(game),
                    dir => _lsMenuChoice = LosslessScalingRules.SteppedFrameGen(_lsMenuChoice ?? LosslessScaling.ActiveFrameGen(game, _gameMenu.GameWindow), dir),
                    L10n.Get("LosslessFrameGenerationDescription"));
            var shortcut = LosslessScaling.Shortcut;
            row(L10n.Get("LosslessScaleThisGame"), () => LosslessValue(game), () => MenuLosslessScale(game), null,
                shortcut.Combo == 0
                    ? L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? "")
                    : L10n.Format("LosslessScaleThisGameDescription0", ControllerMap.KeyName(shortcut.Combo)));
            row(L10n.Format("LosslessScaleWhen0Starts", game.Name), () => L10n.Get(LosslessScaling.ScalesOnStart(game) ? "On" : "Off"), null,
                _ => LosslessScaling.SetScalesOnStart(game, !LosslessScaling.ScalesOnStart(game)),
                L10n.Get("LosslessScaleWhenStartsDescription"));
            row(L10n.Get("LosslessOpen"), () => "", MenuOpenLossless, null, L10n.Get("LosslessOpenMenuDescription"));
            // Driver frame generation on top of Lossless Scaling's generates frames twice over.
            if (AmdGraphics.Shown().FrameGen.On)
                body.Children.Add(new TextBlock { FontSize = TypeRamp.BodySmall, Foreground = Palette.Paint(Palette.Warning), TextWrapping = TextWrapping.WrapWholeWords,
                    Margin = new Thickness(6, 4, 0, 0), Text = L10n.Get("LosslessAndAfmf") });
        }

        private string LosslessValue(Game game) => LosslessMenuText.ScaleValue(game, _gameMenu.GameWindow);

        private string LosslessFrameGenValue(Game game) => LosslessMenuText.FrameGenValue(game, _gameMenu.GameWindow, _lsMenuChoice);

        /// <summary>
        /// A: the choice picked with ‹ ›, else Off to 2× or any multiplier to Off. Back to the game; Lossless Scaling is
        /// restarted with it once the menu has gone.
        /// </summary>
        private void MenuLosslessFrameGen(Game game)
        {
            // Toggled from what the row shows: a switch still under way counts as done.
            int shown = LosslessMenuText.ShownFrameGen(game, _gameMenu.GameWindow);
            int x = _lsMenuChoice ?? LosslessScalingRules.ToggledFrameGen(shown);
            _lsMenuChoice = null;
            var shortcut = LosslessScaling.Shortcut;
            if (x > 0 && shortcut.Combo == 0)
            {
                ShowToast(L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""), NoticeKind.Error);
                return;
            }
            var window = _gameMenu.GameWindow;
            ResumeFromMenu();
            LosslessScaling.SetFrameGen(game, window, x, TimeSpan.Zero); // applied 700 ms later, after the menu has gone
        }

        /// <summary>Back to the game, then press the shortcut once the menu is gone (and the game has had its Esc, when the menu paused it).</summary>
        private void MenuLosslessScale(Game game)
        {
            var shortcut = LosslessScaling.Shortcut;
            if (shortcut.Combo == 0)
            {
                ShowToast(L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""), NoticeKind.Error);
                return;
            }
            var window = _gameMenu.GameWindow;
            ResumeFromMenu();
            LosslessScaling.Ask(game, window, auto: false, TimeSpan.FromMilliseconds(700));
        }

        /// <summary>Its own window over the game, left paused: profiles, frame generation and scaling are chosen there.</summary>
        private void MenuOpenLossless()
        {
            ResumeFromMenu(unpause: false);
            LosslessScaling.Open(TimeSpan.FromMilliseconds(500));
        }
    }
}
