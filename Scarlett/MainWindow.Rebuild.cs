using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Extensions;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Pages;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Scarlett
{
    // Applying a theme while Scarlett runs (docs/theme-packages.md, section 3): the launcher is made in code, and a new
    // one takes its place in the same window, with the session (feeds, registry) kept and the player put back by ID.
    public sealed partial class MainWindow
    {
        /// <summary>What outlives a shell page: the feeds, the contribution registry, the toast.</summary>
        private readonly ShellSession _session = new();

        /// <summary>The launcher now: replaced by a live rebuild, so read it each time rather than keep it.</summary>
        internal ShellPage ShellPageControl { get; private set; }

        private bool _rebuilding;
        private Task _rebuildTask = Task.CompletedTask;

        /// <summary>Makes a shell page with the session, as start-up does, beneath the other pages, with MainWindow's subscriptions to it.</summary>
        private ShellPage CreateShell()
        {
            var page = new ShellPage(_session) { Visibility = Visibility.Collapsed };
            RootGrid.Children.Insert(0, page);
            page.ExitToDesktopRequested += OnShellExitToDesktop;
            page.FullMenuRequested += OnFullMenuRequested;
            page.QuickMenuFailed += OnQuickMenuFailed;
            return page;
        }

        private void OnShellExitToDesktop(object? sender, EventArgs e) => LeaveToDesktop();

        private void OnFullMenuRequested(Game game, IntPtr hwnd) => OpenGameMenu(game, hwnd, preferKeyboard: false);

        /// <summary>Why the shell can't be built again now (<see cref="ShellRebuildRules"/>), or <see cref="ShellRebuildBlock.None"/>.</summary>
        private ShellRebuildBlock CanRebuildShell()
        {
            if (_rebuilding) return ShellRebuildBlock.Rebuilding;
            if (_shuttingDown || DesktopMode.Active || ShellPageControl.Visibility != Visibility.Visible) return ShellRebuildBlock.NotInFront;
            return ShellRebuildRules.Check(ShellPageControl.RebuildFacts());
        }

        /// <summary>
        /// Builds the shell again in the theme with this ID, without restarting (docs/theme-packages.md, section 3), or
        /// says why it can't now. The steps run from here and finish a frame or two later (the picture over the window is
        /// taken first); a step that throws falls back to a restart (<see cref="RebuildFailed"/>).
        /// </summary>
        internal ShellRebuildBlock RebuildShell(string themeId) => RebuildShell(themeId, null);

        /// <summary>
        /// The same, for the theme preview and the Keep theme prompt (<see cref="ThemeTrial"/>, MainWindow.Preview.cs): the
        /// theme loaded and checked already, where the player lands, and what follows once the new page is up.
        /// </summary>
        private ShellRebuildBlock RebuildShell(string themeId, ThemeTrial? trial)
        {
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId}: not built now ({block})");
                return block;
            }
            _rebuilding = true;
            _rebuildTask = RebuildShellAsync(themeId, trial);
            return ShellRebuildBlock.None;
        }

        private async Task RebuildShellAsync(string themeId, ThemeTrial? trial)
        {
            var old = ShellPageControl;
            var previous = ActiveTheme.Start;
            ShellState? state = null;
            FrameworkElement? cover = null;
            ShellPage? built = null;
            long started = Stopwatch.GetTimestamp(), lap = started;
            double Lap()
            {
                long now = Stopwatch.GetTimestamp();
                double ms = Stopwatch.GetElapsedTime(lap, now).TotalMilliseconds;
                lap = now;
                return ms;
            }
            try
            {
                // 1. Where the player is, then a picture of the screen over everything, so nothing flashes. No press
                //    reaches the old page from here on.
                state = old.SaveState();
                trial?.Saved?.Invoke(state);
                old.HoldInput();
                var before = SubscriberCounts.Take(SessionFeeds());
                int heldBefore = ShellLifetime.Alive;
                cover = await CoverAsync();
                double save = Lap();

                // 2. Every token back to its compiled value, then the new theme's (decision 3 for the accent family, which
                //    the new page applies as start-up does), and the XAML resources again.
                // A preview's or a prompt's theme was loaded and checked before anything was torn down.
                var next = trial != null ? ActiveTheme.UseChecked(trial.Next) : ActiveTheme.UseForRebuild(themeId);
                int changed = PackageTokens.ApplyLive(next.Loaded);
                TokenResources.Install(Application.Current.Resources);
                double tokens = Lap();

                // 3. The old page torn down: controller first, then everything it holds.
                old.ExitToDesktopRequested -= OnShellExitToDesktop;
                old.FullMenuRequested -= OnFullMenuRequested;
                old.QuickMenuFailed -= OnQuickMenuFailed;
                old.TearDown();
                RootGrid.Children.Remove(old);
                int left = ShellLifetime.Alive;

                // 4. The new page, as start-up makes it, with the session; then the player put back.
                var page = ShellPageControl = CreateShell();
                page.Visibility = Visibility.Visible;
                page.ActivateRebuilt();
                double build = Lap();
                var missed = page.RestoreState(trial?.Land?.Invoke(state) ?? state);
                double restore = Lap();

                DebugLogger.Log($"[Theme] {next.ThemeId} applied in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms " +
                    $"(save {save:0.0}, tokens {tokens:0.0}, build {build:0.0}, restore {restore:0.0}); {changed} token values changed" +
                    (missed.Count > 0 ? "; not put back: " + string.Join(", ", missed) : ""));
#if DEBUG
                DebugLogger.Log($"[Shell] rebuild: page subscriptions {heldBefore} before, {left} left after the teardown, {ShellLifetime.Alive} now; " +
                    SubscriberCounts.Compare(before, SubscriberCounts.Take(SessionFeeds())));
#endif
                // The theme picked couldn't be used: Scarlett Default is drawn, and the player is told, as at start. (A
                // trial's theme was checked first, and the theme drawn again after one was drawn before without a word.)
                if (next.TellsPlayer && trial == null) page.ShowShellToast(ShellPage.NotUsedText(next.NotUsedId!, next.Note));

                // 5. The picture fades out over the new theme's durationNormal.
                FadeOut(cover);
                cover = null;
                built = page;
            }
            catch (Exception ex)
            {
                RebuildFailed(themeId, state, previous, cover, ex, trial);
            }
            finally
            {
                _rebuilding = false;
            }
            if (built != null) trial?.Done?.Invoke(built);
        }

        /// <summary>The session's feeds by name, for the Debug count of their subscribers.</summary>
        private IEnumerable<(string, object)> SessionFeeds() => new (string, object)[]
        {
            ("HomeFeed", _session.HomeFeed), ("LibraryFeed", _session.LibraryFeed), ("StoreFeed", _session.StoreFeed),
            ("GamePassFeed", _session.GamePassFeed), ("FriendsFeed", _session.FriendsFeed),
        };

        /// <summary>
        /// A picture of the window as it is, above everything in it, taking the touches. When the picture can't be taken
        /// (a part drawn outside XAML), the background colour covers the window instead.
        /// </summary>
        private async Task<FrameworkElement> CoverAsync()
        {
            var cover = new Border { Background = new SolidColorBrush(Palette.Background), IsHitTestVisible = true };
            try
            {
                var picture = new RenderTargetBitmap();
                await picture.RenderAsync(RootGrid);
                cover.Child = new Image { Source = picture, Stretch = Stretch.Fill };
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Theme] the picture of the screen couldn't be taken ({ex.Message}); the background covers it");
            }
            RootGrid.Children.Add(cover);
            return cover;
        }

        /// <summary>Fades the cover out over durationNormal (the theme just applied's), then takes it away.</summary>
        private void FadeOut(FrameworkElement cover)
        {
            var fade = Motion.Normal;
            cover.IsHitTestVisible = false;
            cover.OpacityTransition = new ScalarTransition { Duration = fade };
            cover.Opacity = 0;
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = fade + TimeSpan.FromMilliseconds(50);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => RootGrid.Children.Remove(cover);
            timer.Start();
        }

        /// <summary>
        /// A step of the rebuild threw. With no game running or frozen in Quick Resume, Scarlett writes where the player
        /// was and the theme drawn before to <c>LocalState\shell-state.json</c> and restarts (App.RestartApp), and the next
        /// start puts the player back: the same path the language change uses, so a failed rebuild still ends on a working
        /// screen. With a game running or frozen, the player can't be asked first (there may be no working screen to ask
        /// on), so Scarlett tries once to build the shell again in the theme drawn before, selected again, and says the
        /// theme wasn't applied; only if that fails too does it restart. A restart closes no game either way: a running
        /// game goes on, and Quick Resume's list is in the settings file the next start reads. A preview or a Keep theme
        /// prompt (<paramref name="trial"/>) ends first, its pending entry dropped, and falls back to the theme drawn before
        /// it began, which is the one selected, without selecting anything: a preview writes nothing.
        /// </summary>
        private void RebuildFailed(string themeId, ShellState? state, ThemeStartState previous, FrameworkElement? cover, Exception ex, ThemeTrial? trial)
        {
            DebugLogger.Log($"[Theme] {themeId}: building the shell again failed: {ex}");
            if (trial != null)
            {
                state = trial.FallbackState?.Invoke() ?? state;
                previous = trial.Fallback;
                AbandonThemeTrial();
            }
            if (HasRunningOrFrozenGame() && TryRebuildPrevious(previous, state, select: trial == null))
            {
                if (cover != null) FadeOut(cover);
                ShellPageControl.ShowShellToast(L10n.Get("ThemeNotApplied"));
                return;
            }
            var purpose = trial?.Purpose ?? RebuildPurpose.Apply;
            ShellStateFile.Write(ActiveTheme.ShellStateFilePath, state ?? new ShellState { ThemeId = previous.ThemeId }, previous.ThemeId, purpose);
            DebugLogger.Log($"[Theme] restarting after the rebuild for {themeId} failed ({purpose}; drawn before: {previous.ThemeId})");
            App.RestartApp();
        }

        private static bool HasRunningOrFrozenGame()
        {
            try
            {
                HomeFeed.ConfirmOpen();
                return QuickResume.HasSuspendedGames || Services.Power.PowerService.RunningGames().Length > 0;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Theme] couldn't tell whether a game runs ({ex.Message}); assuming one does");
                return true;
            }
        }

        /// <summary>
        /// The fallback's second chance: the theme drawn before, selected again (<paramref name="select"/>; a preview's or
        /// a prompt's is selected still), on a new page. False when that fails too.
        /// </summary>
        private bool TryRebuildPrevious(ThemeStartState previous, ShellState? state, bool select)
        {
            try
            {
                if (select) ActiveTheme.Store.Select(previous.ThemeId);
                ActiveTheme.UseAgain(previous);
                PackageTokens.ApplyLive(previous.Loaded);
                TokenResources.Install(Application.Current.Resources);
                var broken = ShellPageControl;
                if (broken.Parent != null)
                {
                    broken.ExitToDesktopRequested -= OnShellExitToDesktop;
                    broken.FullMenuRequested -= OnFullMenuRequested;
                    broken.QuickMenuFailed -= OnQuickMenuFailed;
                    try { broken.TearDown(); } catch (Exception ex) { DebugLogger.Log($"[Theme] tearing the failed page down: {ex.Message}"); }
                    RootGrid.Children.Remove(broken);
                }
                var page = ShellPageControl = CreateShell();
                page.Visibility = Visibility.Visible;
                page.ActivateRebuilt();
                if (state != null) page.RestoreState(state);
                DebugLogger.Log($"[Theme] {previous.ThemeId} drawn again after the failed rebuild");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Theme] drawing {previous.ThemeId} again failed too: {ex}");
                return false;
            }
        }

        // ── After a restart ──────────────────────────────────────────────

        /// <summary>The state a failed rebuild left before restarting, read once and deleted (null when there is none).</summary>
        private ShellState? TakeSavedShellState()
        {
            if (ShellStateFile.Take(ActiveTheme.ShellStateFilePath) is not { } saved) return null;
            DebugLogger.Log($"[Theme] restarted after a failed rebuild ({saved.Purpose}; drawn before: {saved.PreviousThemeId}); putting the player back");
            _restartNote = (saved.Purpose, saved.PreviousThemeId);
            return saved.State;
        }

        /// <summary>What the failed rebuild before this start was for, and the theme drawn before it: what RestoreSavedShellState says.</summary>
        private (RebuildPurpose Purpose, string PreviousThemeId)? _restartNote;

        /// <summary>The first time the shell shows after such a restart: the player is put back and told why Scarlett restarted.</summary>
        private void RestoreSavedShellState()
        {
            if (_session.RestoreAtStart is not { } state) return;
            _session.RestoreAtStart = null;
            var missed = ShellPageControl.RestoreState(state);
            if (missed.Count > 0) DebugLogger.Log("[Theme] not put back after the restart: " + string.Join(", ", missed));
            var (purpose, previousId) = _restartNote ?? (RebuildPurpose.Apply, ActiveTheme.InUseId);
            _restartNote = null;
            ShellPageControl.ShowShellToast(L10n.Format(ThemeTrialFlow.RestartNoteKey(purpose), ActiveTheme.NameOf(previousId)));
        }

        // ── The leak check ───────────────────────────────────────────────

        /// <summary>
        /// Debug builds (F10 on the launcher): builds the shell again <paramref name="times"/> times in a row in the theme
        /// in use, each after the last has finished, and logs the managed memory, the process's handles, the page
        /// subscriptions and the static events' subscribers before and after, which should come back to where they
        /// started.
        /// </summary>
        private async Task RebuildRepeatedlyAsync(int times)
        {
#if DEBUG
            if (_rebuilding) return;
            using var process = Process.GetCurrentProcess();
            long memory = Settled();
            int handles = process.HandleCount, held = ShellLifetime.Alive;
            var counts = SubscriberCounts.Take(SessionFeeds());
            DebugLogger.Log($"[Shell] {times} rebuilds in a row: {memory / 1024} KB, {handles} handles, {held} page subscriptions");
            for (int i = 0; i < times; i++)
            {
                var block = RebuildShell(ActiveTheme.InUseId);
                if (block != ShellRebuildBlock.None)
                {
                    DebugLogger.Log($"[Shell] rebuild {i + 1} not run: {block}");
                    break;
                }
                await _rebuildTask;
                await Task.Delay(400);
            }
            memory = Settled();
            process.Refresh();
            DebugLogger.Log($"[Shell] after the rebuilds: {memory / 1024} KB, {process.HandleCount} handles ({process.HandleCount - handles:+0;-0;0}), " +
                $"{ShellLifetime.Alive} page subscriptions ({ShellLifetime.Alive - held:+0;-0;0}); " + SubscriberCounts.Compare(counts, SubscriberCounts.Take(SessionFeeds())));

            static long Settled()
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                return GC.GetTotalMemory(forceFullCollection: true);
            }
#else
            await Task.CompletedTask;
#endif
        }
    }
}
