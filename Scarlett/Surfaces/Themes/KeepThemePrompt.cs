using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using Scarlett.Surfaces.Recovery;
using System;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// The Keep theme prompt (docs/theme-packages.md, section 5), shown once the shell is built in a theme just applied:
    /// "Keep &lt;name&gt;?", Keep and Go back, and "Going back in 15 s" counting down (the window's
    /// <see cref="KeepPromptClock"/> ticks it). The cursor starts on Keep; B, Esc and a tap beside the card are Go back.
    /// Scarlett's own card (<see cref="RecoveryCard"/>, drawn from RecoveryLook), above every panel and below the recovery
    /// panel, so holding View and ≡ still opens that over it. Touch and a mouse work too. UI thread only.
    /// </summary>
    internal sealed class KeepThemePrompt
    {
        private readonly RecoveryCard _card;

        /// <param name="root">The shell's root grid.</param>
        public KeepThemePrompt(Grid root) => _card = new RecoveryCard(root, RecoveryCard.PreviewLayer);

        /// <summary>The prompt is up.</summary>
        public bool IsOpen => _card.IsOpen;

        /// <summary>Asks whether to keep the theme with this name, with <paramref name="seconds"/> left.</summary>
        public void Show(string name, int seconds, Action keep, Action goBack)
        {
            _card.Show(fullScreen: false, L10n.Format("KeepTheme0", name), Countdown(seconds), new[]
            {
                new RecoveryChoice(L10n.Get("KeepThemeKeep"), null, keep),
                new RecoveryChoice(L10n.Get("KeepThemeGoBack"), null, goBack),
            }, back: goBack);
        }

        /// <summary>The countdown moved on: "Going back in 12 s".</summary>
        public void ShowSeconds(int seconds) => _card.SetBody(Countdown(seconds));

        /// <summary>A press while the prompt is up: it takes every one.</summary>
        public void Press(PadButton button) => _card.Press(button);

        /// <summary>Takes the prompt down.</summary>
        public void Close() => _card.Close();

        private static string Countdown(int seconds) => L10n.Format("GoingBackIn0", seconds);
    }
}
