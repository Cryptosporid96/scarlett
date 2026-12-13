using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;

namespace Scarlett.Pages
{
    // Panels: the panel stack, the catalog grid and confirmations.
    public sealed partial class ShellPage
    {
        /// <summary>The panels, over every screen while one is open (the panel layer of <see cref="_surfaces"/>).</summary>
        private readonly PanelStack _panels;
        private (PadPanel Panel, CoverGrid Grid)? _catalogBehindGame;

        // ── Panel stack ─────────────────────────────────────────────────

        private void Push(PadPanel p, Grid? host = null) => _panels.Push(p, host);

        private void Pop() => _panels.Pop();

        /// <summary>
        /// The last panel closed: the keyboard focus goes back to the screen on top of the stack, the menu's own overlay
        /// when the menu is open (over a game it is a window of its own), Scarlett's page for every other screen.
        /// </summary>
        private void FocusTopScreen()
        {
            if (_surfaces.Contains(_gameMenu)) _gameMenu.Overlay.Focus(FocusState.Programmatic);
            else Focus(FocusState.Programmatic);
        }

        private void OpenCatalogGrid<T>(string eyebrow, string title, IEnumerable<CoverItem> items, Action<T> open)
        {
            var grid = new CoverGrid { WidensWithScreen = true }; // a full-screen panel
            grid.SetColumns(6, 150, 232);
            grid.SetItems(items, L10n.Get("NothingHere"));
            var panel = new PadPanel(PanelSide.Full, eyebrow, title);
            // Give the scroll viewer the space between the header and the footer.
            panel.SetBody(grid);
            panel.ExtraInput = button => button != PadButton.B && grid.Handle(button);
            panel.SetHints(("A", L10n.Get("Open")), ("B", L10n.Get("Back")));
            grid.Activated += item =>
            {
                if (item.Tag is not T game || _panels.Count == 0 || _panels[^1] != panel) return;
                _panels.TakeTop();
                // Keep the grid laid out so Back can reveal the same scroll offset, covers and selection.
                _catalogBehindGame = (panel, grid);
                panel.IsHitTestVisible = false;
                panel.Opacity = 0;
                grid.SetActive(false, keepArtwork: true);
                CloseAllPanels();
                _panels.UpdateScrim();
                Focus(FocusState.Programmatic);
                open(game);
            };
            Push(panel);
            Focus(FocusState.Programmatic);
        }

        private void FinishCatalogGame(bool goBack)
        {
            if (_catalogBehindGame is not { } catalog) return;
            _catalogBehindGame = null;
            if (!goBack)
            {
                PanelHost.Children.Remove(catalog.Panel);
                return;
            }

            _panels.PutBack(catalog.Panel);
            catalog.Panel.Show();
            catalog.Grid.SetActive(true);
            Focus(FocusState.Programmatic);
        }

        private void CloseAllPanels() => _panels.CloseAll();

        private void Confirm(PanelSide side, string question, string yes, Action action)
        {
            // Every question here comes before something that can't be undone (closing, removing, uninstalling, leaving
            // Scarlett): a theme preview doesn't ask it (docs/theme-packages.md, section 4).
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            bool inSettings = ActiveSettings != null;
            var p = new PadPanel(side, L10n.Get("AreYouSure"), question, 360, settingsRows: inSettings);
            p.List.SetRows(new[]
            {
                new PadRow { Label = yes, Glyph = "", Invoke = () =>
                    {
                        if (inSettings) p.Back?.Invoke();
                        else CloseAllPanels();
                        action();
                    } },
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "", Invoke = () => p.Back?.Invoke() },
            }, inSettings ? 1 : 0);
            PushSettingsPage(p, L10n.Get("Confirm"), question);
        }
    }
}
