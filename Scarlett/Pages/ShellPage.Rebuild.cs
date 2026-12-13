using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Pages
{
    // The page's side of a live rebuild in a new theme (docs/theme-packages.md, section 3; MainWindow.RebuildShell does
    // the steps): whether it can happen now, where the player is (ShellState), tearing this page down so nothing of it is
    // left listening, and putting the player back on the page built after it.
    public sealed partial class ShellPage
    {
        /// <summary>What the rule for a rebuild reads (<see cref="ShellRebuildRules"/>), as this page sees it.</summary>
        internal ShellRebuildFacts RebuildFacts() => new(
            LauncherInFront: LauncherIsActive && Visibility == Visibility.Visible,
            GameStarting: GameStarting || _launch.Launching || _launch.LoadingOverGame,
            ControlSwitchRunning: _controlSwitch.Window != null,
            SignInOpen: _signIn.Busy,
            MenuOverGame: GameMenuOverGame || QuickMenuOpen,
            Asleep: Services.Sleep.SleepCoordinator.Active,
            Rebuilding: false,
            Updating: _installingUpdate);

        /// <summary>The sentence a toast says for a rebuild that can't happen now.</summary>
        internal static string BlockText(ShellRebuildBlock block) => block switch
        {
            ShellRebuildBlock.GameStarting => L10n.Get("ThemeApplyWaitGame"),
            ShellRebuildBlock.MenuOverGame => L10n.Get("ThemeApplyCloseMenu"),
            ShellRebuildBlock.ControlSwitch => L10n.Get("ThemeApplyWaitSwitch"),
            ShellRebuildBlock.SignIn => L10n.Get("ThemeApplyWaitSignIn"),
            ShellRebuildBlock.Updating => L10n.Get("ThemeApplyWaitUpdate"),
            _ => L10n.Get("ThemeApplyNotNow"),
        };

        string? IShellHost.ApplyTheme(string themeId, Func<string?>? beforeBuild)
        {
            var block = _session.CanRebuild?.Invoke() ?? ShellRebuildBlock.NotInFront;
            if (block != ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId} not applied now: {block}");
                return BlockText(block);
            }
            if (beforeBuild?.Invoke() is { } refused) return refused;
            block = _session.Rebuild?.Invoke(themeId) ?? ShellRebuildBlock.NotInFront;
            return block == ShellRebuildBlock.None ? null : BlockText(block);
        }

        void IShellHost.ConfirmRestart(string question, string yes, Action restart)
        {
            if (RunningGamesText() is { } games) question += "\n\n" + L10n.Format("RestartKeepsGames0", games);
            Confirm(PanelSide.Full, question, yes, restart);
        }

        /// <summary>
        /// The games running or frozen in Quick Resume, by name, or null when there are none: what a restart question
        /// mentions. Scarlett closing doesn't touch them (their processes go on, and Quick Resume's list is in the
        /// settings file, which the next start reads), so the question says they aren't closed.
        /// </summary>
        private static string? RunningGamesText()
        {
            HomeFeed.ConfirmOpen();
            var names = new List<string>();
            foreach (var game in PowerService.RunningGames())
                if (!game.IsApp && !names.Contains(game.Name)) names.Add(game.Name);
            foreach (var frozen in QuickResume.Games)
                if (!names.Contains(frozen.Name)) names.Add(frozen.Name);
            return names.Count > 0 ? string.Join(", ", names) : null;
        }

        // ── Saving where the player is ───────────────────────────────────

        /// <summary>
        /// Where the player is, by ID (<see cref="ShellState"/>): the tab, the cursor, each tab's pick, the Library's
        /// section, sort, filter and search, the game page, the media viewer and the menu over Home, and Settings with
        /// the theme's page.
        /// </summary>
        internal ShellState SaveState()
        {
            var at = _focus.Cursor;
            var tab = ShowingTab;
            string? item = tab == _homeSurface ? _homeSurface.SaveCursor().Item : tab.FocusId;
            var picks = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var t in _tabs)
                if (t.Value.Surface.FocusId is { } id) picks[t.Id] = id;
            var overlays = new List<OverlayState>();
            if (_gamePage.IsOpen)
                overlays.Add(new OverlayState(Overlays.GamePage, _gamePage.LaunchGame?.Name ?? _gamePage.Product?.Title, _gamePage.LaunchGame?.Key,
                    _gamePage.LaunchGame == null ? _gamePage.Product?.Key : null));
            if (_gamePage.Viewer.IsOpen) overlays.Add(new OverlayState(Overlays.MediaViewer, Index: MediaIndex(_gamePage.Viewer.FocusId)));
            if (HomeMenuOpen) overlays.Add(new OverlayState(Overlays.HomeMenu));
            SettingsState? settings = null;
            if (ActiveSettings is { } open)
            {
                var where = open.Where();
                settings = new SettingsState(where.Id, where.Row, where.InCategory, new Dictionary<string, string>(where.Rows),
                    _extensionsSettings?.ThemePageShowing, _extensionsSettings?.BrowseShowing);
            }
            return new ShellState
            {
                ThemeId = Extensions.ActiveTheme.InUseId,
                Tab = tab.Id,
                Cursor = new CursorState(at.InFrame, at.Region, at.Place, at.InFrame ? null : item),
                Picks = picks,
                Library = _librarySurface.SavePick(),
                Overlays = overlays,
                Settings = settings,
            };
        }

        private static int? MediaIndex(string? focusId) =>
            focusId != null && focusId.StartsWith(GamePageViewModel.MediaFocusPrefix, StringComparison.Ordinal)
            && int.TryParse(focusId.AsSpan(GamePageViewModel.MediaFocusPrefix.Length), out int index) ? index : null;

        // ── Tearing down ─────────────────────────────────────────────────

        // Set once a rebuild has saved where the player is: no press reaches this page any more.
        private bool _inputHeld;

        /// <summary>The rebuild has saved where the player is: the controller stops, and no press or key reaches this page again.</summary>
        internal void HoldInput()
        {
            _inputHeld = true;
            _input.Stop();
        }

        /// <summary>
        /// Tears this page down before a new one takes its place: the controller stopped first (two pages listening would
        /// double every press), panels, the tour, the toast, the recovery panel and the theme preview's screens closed,
        /// the loading screen's and the menu's own windows closed, then every subscription, timer and static callback the
        /// page and its screens hold released through <see cref="Lifetime"/>, every rendered layout disposed, and
        /// Scarlett's own contributions taken out of the session's registry so the next page registers them again.
        /// Returns how many releases failed.
        /// </summary>
        internal int TearDown()
        {
            _input.Stop();
            _input.Pressed -= OnPad;
            _input.RecoveryHeld -= OpenRecoveryPanel;
            _input.RecoveryHoldAllowed = null;
            _input.ViewReleasedAlone -= OnViewAlone;
            _input.Dispose();
            _recoveryCard?.Close();
            _preview?.Close();
            _notice.Hide();
            // A trailer playing in the media viewer stops with it; the page itself goes with the old view.
            if (_gamePage.Viewer.IsOpen) _gamePage.Viewer.Close();
            Deactivate();
            _launch.CloseLoadingSurface();
            KeyDown -= OnKeyDown;

            int failed = Lifetime.Release();
            foreach (var tab in _tabs)
                if (tab.Value.Surface is ILayoutSurface { Drawn: { } drawn }) drawn.Dispose();
            _shellArranged.Layout?.Dispose();
            _homeArranged.Layout?.Dispose();
            int removed = _contributions.RemoveOwner(ContributionRegistry.ScarlettOwner);
            DebugLogger.Log($"[Shell] page torn down: {removed} contributions taken out{(failed > 0 ? $", {failed} releases failed" : "")}");
            return failed;
        }

        // ── Putting the player back ──────────────────────────────────────

        /// <summary>
        /// A page built for a rebuild comes up: as <see cref="Activate"/> does, without what only the first time in front
        /// does (the update check, the control apps' prompts, the tour, Home's last game first), which the page before
        /// already did.
        /// </summary>
        internal void ActivateRebuilt()
        {
            _shellActive = true;
            SetLauncherForeground(GameSession.IsForeground(App.MainHwnd));
            UpdateStatus();
            Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// Puts the player back where <paramref name="state"/> says, by ID: the tab (Home when it is hidden or gone), the
        /// Library's pick, the cursor (the same region and place, and on Home the same game, or where the new layout starts
        /// when it has no such region), the game page and the menu over Home, then Settings at the same category and row
        /// with the theme's page. Returns what couldn't be put back, for the log.
        /// </summary>
        internal List<string> RestoreState(ShellState state)
        {
            var missed = new List<string>();
            if (state.Library is { } library) _librarySurface.RestorePick(library);
            var tab = _tabs.FirstOrDefault(t => t.Id == state.Tab && t.IsVisible(SettingsStore.Data))?.Value.Surface;
            if (tab == null) missed.Add("tab " + state.Tab);
            tab ??= _homeSurface;
            if (tab != ShowingTab) ShowTab(tab);
            RestoreCursor(state.Cursor, missed);

            foreach (var overlay in state.Overlays)
                switch (overlay.Id)
                {
                    case Overlays.GamePage when overlay.Key != null && LibraryService.Games.FirstOrDefault(g => g.Key == overlay.Key) is { } game:
                        _gamePage.OpenGame(game);
                        break;
                    case Overlays.GamePage when overlay.StoreKey != null:
                        _gamePage.OpenStoreProduct(new StoreGame { Key = overlay.StoreKey, Title = overlay.Title ?? "" });
                        break;
                    case Overlays.HomeMenu:
                        OpenHomeMenu();
                        break;
                    default:
                        missed.Add(overlay.Id);
                        break;
                }

            if (state.Settings is { } settings)
            {
                // A theme's page and Browse themes are opened over Appearance, the themes' category, whatever was saved under it.
                string? category = settings.ThemePage != null || settings.Browse != null ? SettingsViewModel.AppearanceId : settings.Category;
                OpenSettingsAt(new Controls.SettingsView.Position(category, settings.Row, settings.InCategory, settings.Rows));
                if (settings.Browse is { } browse && ActiveSettings != null) _extensionsSettings?.ShowBrowse(browse);
                if (settings.ThemePage is { } theme && ActiveSettings != null) _extensionsSettings?.ShowThemePage(theme);
            }
            UpdateFooter();
            return missed;
        }

        private void RestoreCursor(CursorState? cursor, List<string> missed)
        {
            if (cursor == null) return;
            FocusSpot? spot = null;
            if (cursor.InFrame) spot = _frameParts.ContainsKey(cursor.Region) ? new FocusSpot(true, cursor.Region) : null;
            else if (ShowingTab == _homeSurface) spot = _homeSurface.RestoreCursor(cursor.Region, cursor.Place, cursor.Item);
            else if (_focus.Screen?.Region(cursor.Region) != null) spot = new FocusSpot(false, cursor.Region, cursor.Place);
            if (spot is not { } to)
            {
                missed.Add("cursor " + cursor.Region);
                return;
            }
            CursorTo(to, sound: false);
        }
    }
}
