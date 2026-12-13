using Microsoft.UI.Dispatching;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Pages;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System;
using System.Diagnostics;
using System.Linq;

namespace Scarlett
{
    // The theme preview and the Keep theme prompt (docs/theme-packages.md, sections 4 and 5), on top of the live rebuild
    // (MainWindow.Rebuild.cs). Both are trials: the theme is drawn but not selected. A preview writes nothing to the
    // index; Apply notes the theme as pending, and only Keep selects it. The theme is loaded and checked before anything
    // is torn down, so one that can't be used changes nothing on screen. The page draws the bar, the dialog and the
    // prompt (ShellPage.Preview.cs); this keeps what outlives a page: the theme drawn before, where to put the player back,
    // the preview's timeout and the prompt's countdown.
    public sealed partial class MainWindow
    {
        /// <summary>How often the preview's timeout and the prompt's countdown look at the clock.</summary>
        private static readonly TimeSpan ThemeClockLook = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// How a rebuild for a preview or the Keep theme prompt goes. <paramref name="Next"/> is the theme to draw, loaded
        /// and checked already; <paramref name="Fallback"/> the theme a rebuild that throws falls back to (the one drawn
        /// before the trial began, which is the one selected). <paramref name="Land"/> turns where the player was into
        /// where the new page puts them; <paramref name="Saved"/> hears where they were; <paramref name="Done"/> runs once
        /// the new page is up; <paramref name="FallbackState"/> says where a failed rebuild's restart puts the player.
        /// </summary>
        private sealed record ThemeTrial(
            ThemeStartState Next,
            ThemeStartState Fallback,
            Func<ShellState, ShellState>? Land = null,
            Action<ShellState>? Saved = null,
            Action<ShellPage>? Done = null,
            Func<ShellState?>? FallbackState = null);

        /// <summary>The Keep theme prompt up: the theme pending, its name, the theme drawn before, where Go back puts the player, and the countdown.</summary>
        private sealed record KeepAsk(string ThemeId, string Name, ThemeStartState Previous, ShellState? Return, KeepPromptClock Clock);

        /// <summary>The theme drawn before the preview began: what Leave draws again. Null with no preview.</summary>
        private ThemeStartState? _beforePreview;

        /// <summary>Where the player was when the preview began (the theme's page in Settings): where Leave puts them back.</summary>
        private ShellState? _previewReturn;

        private readonly PreviewIdle _previewIdle = new();
        private KeepAsk? _keep;
        private DispatcherQueueTimer? _themeClock;
        /// <summary>The Stopwatch time of the clock's last look, so input since then counts as a press.</summary>
        private long _themeClockLooked;

        /// <summary>The constructor: the hooks the preview's gate, Settings' rows and the page's dialog call.</summary>
        private void InitThemePreview()
        {
            ThemePreview.Starter = StartPreview;
            ThemePreview.HeldBack = gate =>
            {
                DebugLogger.Log($"[Theme] preview held back: {gate}");
                ShellPageControl.ShowPreviewToast(L10n.Get("NotWhilePreviewing"), NoticeKind.Info);
            };
            ThemeChange.Proposer = ProposeTheme;
            ThemeChange.ApplyPreview = ApplyPreview;
            ThemeChange.LeavePreview = () => LeavePreview(timedOut: false);
            ThemeChange.Abandon = AbandonThemeTrial;
        }

        /// <summary>
        /// The theme with this ID loaded and checked (ThemeStart.ForRebuild) before anything is torn down: its state, or why
        /// it can't be used, in the words its row on the Themes page uses.
        /// </summary>
        private static (ThemeStartState? Next, string? Why) CheckTheme(string themeId)
        {
            if (themeId == ThemeLoader.DefaultId) return (ThemeStartState.ScarlettDefault, null);
            ThemeLoadResult load;
            try
            {
                load = ActiveTheme.Store.Load(themeId);
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Theme] {themeId} couldn't be read ({e.Message}); nothing changed");
                return (null, L10n.Get("ThemeNotApplied"));
            }
            var next = ThemeStart.ForRebuild(themeId, load);
            if (next.NotUsedId == null) return (next, null);
            string why = ExtensionsSettingsRows.HealthText(ThemePage.HealthOf(load), load.Problems.Count(p => p.IsError)) ?? L10n.Get("ThemeNotApplied");
            DebugLogger.Log($"[Theme] {themeId} can't be used ({why}); nothing changed");
            return (null, why);
        }

        // ── The preview ──────────────────────────────────────────────────

        /// <summary>
        /// Preview (a theme's page, after an install, <see cref="ThemePreview.Start"/>): the shell built again in the theme,
        /// on Home, with the gate on and nothing written. While a preview is on, previewing another theme moves to it and
        /// Leave still goes back to where the first began. Null when it began, or why it couldn't.
        /// </summary>
        private string? StartPreview(string themeId)
        {
            if (_keep != null) return ShellPage.BlockText(ShellRebuildBlock.Rebuilding);
            if (ThemePreview.PreviewingId == themeId || (!ThemePreview.Active && themeId == ActiveTheme.InUseId)) return null;
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId} not previewed now: {block}");
                return ShellPage.BlockText(block);
            }
            var (next, why) = CheckTheme(themeId);
            if (next == null) return why;

            ActiveTheme.FinishStartEarly();
            bool first = !ThemePreview.Active;
            if (first)
            {
                _beforePreview = ActiveTheme.Start;
                _previewReturn = null;
            }
            var before = _beforePreview!;
            // The gate is on before the page is torn down, so the page built in the theme comes up with the bar.
            ThemePreview.Begin(themeId, ActiveTheme.NameOf(themeId));
            block = RebuildShell(themeId, new ThemeTrial(next, before,
                Land: PreviewLanding.Of,
                Saved: state => _previewReturn ??= state,
                Done: _ =>
                {
                    DebugLogger.Log($"[Theme] previewing {themeId}");
                    _previewIdle.Start(Environment.TickCount64);
                    StartThemeClock();
                },
                FallbackState: () => _previewReturn));
            if (block == ShellRebuildBlock.None) return null;
            if (first) EndPreviewState();
            return ShellPage.BlockText(block);
        }

        /// <summary>
        /// Leave (the dialog, or two minutes without a press): the theme drawn before built again, the player back where
        /// the preview began (the theme's page). When the shell can't be built now, Leave from the dialog says why; the
        /// timeout tries again at the clock's next look.
        /// </summary>
        private void LeavePreview(bool timedOut)
        {
            if (!ThemePreview.Active || _beforePreview is not { } before) return;
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                if (!timedOut) ShellPageControl.ShowPreviewToast(ShellPage.BlockText(block), NoticeKind.Error);
                return;
            }
            var back = _previewReturn;
            DebugLogger.Log($"[Theme] leaving the preview of {ThemePreview.PreviewingId}{(timedOut ? " after two minutes without a press" : "")}");
            EndPreviewState();
            RebuildShell(before.ThemeId, new ThemeTrial(before, before, Land: state => back ?? state, FallbackState: () => back));
        }

        /// <summary>
        /// Apply, from the preview's dialog: the theme previewed is noted as pending and the Keep theme prompt asks. The
        /// shell is drawn in it already, so nothing is built again; Go back puts the player where the preview began.
        /// </summary>
        private void ApplyPreview()
        {
            if (ThemePreview.PreviewingId is not { } id || _beforePreview is not { } before) return;
            if (ActiveTheme.Store.Propose(id) != StoreResult.Done)
            {
                ShellPageControl.ShowPreviewToast(L10n.Get("ThemeNotApplied"), NoticeKind.Error);
                return;
            }
            string name = ThemePreview.PreviewingName;
            var back = _previewReturn;
            DebugLogger.Log($"[Theme] {id} applied from its preview; asking to keep it");
            EndPreviewState();
            AskToKeep(id, name, before, back);
        }

        /// <summary>The preview is over: the gate off, the bar down, nothing kept of it.</summary>
        private void EndPreviewState()
        {
            ThemePreview.End();
            _beforePreview = null;
            _previewReturn = null;
        }

        // ── The Keep theme prompt ────────────────────────────────────────

        /// <summary>
        /// Apply and Reset theme: the theme noted as pending, the shell built again in it where the player is, then "Keep
        /// it?". Nothing is selected until Keep, so Scarlett ending meanwhile starts with the theme selected before. Null
        /// when it began, or why it couldn't (nothing written then).
        /// </summary>
        private string? ProposeTheme(string themeId)
        {
            if (ThemePreview.Active || _keep != null) return ShellPage.BlockText(ShellRebuildBlock.Rebuilding);
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId} not applied now: {block}");
                return ShellPage.BlockText(block);
            }
            var (next, why) = CheckTheme(themeId);
            if (next == null) return why;

            ActiveTheme.FinishStartEarly();
            if (ActiveTheme.Store.Propose(themeId) != StoreResult.Done) return L10n.Get("ThemeNotApplied");
            var before = ActiveTheme.Start;
            string name = ActiveTheme.NameOf(themeId);
            ShellState? back = null;
            block = RebuildShell(themeId, new ThemeTrial(next, before,
                Saved: state => back = state,
                Done: _ => AskToKeep(themeId, name, before, back)));
            if (block == ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId} pending; building the shell in it");
                return null;
            }
            ActiveTheme.Store.GoBack();
            return ShellPage.BlockText(block);
        }

        /// <summary>The prompt up, the cursor on Keep, the countdown started.</summary>
        private void AskToKeep(string themeId, string name, ThemeStartState previous, ShellState? back)
        {
            var clock = new KeepPromptClock();
            clock.Start(Environment.TickCount64);
            _keep = new KeepAsk(themeId, name, previous, back, clock);
            ShellPageControl.ShowKeepPrompt(name, clock.SecondsLeft, KeepTheme, () => GoBackFromKeep(timedOut: false));
            StartThemeClock();
        }

        /// <summary>Keep: the theme pending becomes the selection, and a short toast says so. A failed write goes back.</summary>
        private void KeepTheme()
        {
            if (_keep is not { } ask) return;
            var result = ActiveTheme.Store.Keep();
            DebugLogger.Log($"[Theme] {ask.ThemeId} kept: {result}");
            if (result != StoreResult.Done)
            {
                ShellPageControl.ShowPreviewToast(L10n.Get("ThemeNotApplied"), NoticeKind.Error);
                GoBackFromKeep(timedOut: false);
                return;
            }
            _keep = null;
            ShellPageControl.CloseKeepPrompt();
            ShellPageControl.ShowPreviewToast(L10n.Format("ThemeKept0", ask.Name), NoticeKind.Info);
            ShellPageControl.RefreshThemeSettings();
        }

        /// <summary>
        /// Go back (the button, B, Esc) or the countdown at 0: the pending entry dropped, the theme drawn before built
        /// again, the player back on the theme's page; after the countdown a toast names the theme gone back to. When the
        /// shell can't be built now, the button says why and the prompt stays; the countdown tries again at the next look.
        /// </summary>
        private void GoBackFromKeep(bool timedOut)
        {
            if (_keep is not { } ask) return;
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                if (!timedOut) ShellPageControl.ShowPreviewToast(ShellPage.BlockText(block), NoticeKind.Error);
                return;
            }
            _keep = null;
            ShellPageControl.CloseKeepPrompt();
            var result = ActiveTheme.Store.GoBack();
            string previousName = ActiveTheme.NameOf(ask.Previous.ThemeId);
            DebugLogger.Log($"[Theme] {ask.ThemeId} not kept{(timedOut ? " (the countdown ran out)" : "")}: {result}; back to {ask.Previous.ThemeId}");
            RebuildShell(ask.Previous.ThemeId, new ThemeTrial(ask.Previous, ask.Previous,
                Land: state => ask.Return ?? state,
                Done: page => { if (timedOut) page.ShowPreviewToast(L10n.Format("WentBackToTheme0", previousName), NoticeKind.Info); },
                FallbackState: () => ask.Return));
        }

        /// <summary>
        /// The recovery panel's Reset theme selected Scarlett Default (which drops a pending entry) and builds the shell in
        /// it: a preview or a prompt still up ends here, building nothing itself. A rebuild of a trial that failed ends it the
        /// same way, and drops its pending entry.
        /// </summary>
        private void AbandonThemeTrial()
        {
            if (_keep != null)
            {
                _keep = null;
                ShellPageControl.CloseKeepPrompt();
            }
            if (ThemePreview.Active) EndPreviewState();
            try
            {
                if (ActiveTheme.Store.PendingId != null) ActiveTheme.Store.GoBack();
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Theme] the pending theme couldn't be dropped: {e.Message}");
            }
            _themeClock?.Stop();
        }

        // ── The clock ────────────────────────────────────────────────────

        private void StartThemeClock()
        {
            if (_themeClock == null)
            {
                _themeClock = DispatcherQueue.CreateTimer();
                _themeClock.Interval = ThemeClockLook;
                _themeClock.IsRepeating = true;
                _themeClock.Tick += (_, _) => LookAtThemeClock();
            }
            _themeClockLooked = Stopwatch.GetTimestamp();
            _themeClock.Start();
        }

        /// <summary>
        /// A few times a second while a preview or the prompt is up: the prompt's countdown, which Scarlett's sleep and a
        /// sleep under it pause, or the preview's two minutes, which any input, a sleep and a wake start again.
        /// </summary>
        private void LookAtThemeClock()
        {
            long now = Environment.TickCount64;
            bool asleep = Services.Sleep.SleepCoordinator.Active;
            bool input = UserActivity.InputSince(_themeClockLooked);
            _themeClockLooked = Stopwatch.GetTimestamp();
            if (_keep is { } ask)
            {
                if (ask.Clock.Look(now, asleep)) ShellPageControl.ShowKeepSeconds(ask.Clock.SecondsLeft);
                if (ask.Clock.Expired) GoBackFromKeep(timedOut: true);
            }
            else if (ThemePreview.Active)
            {
                if (_previewIdle.Look(now, input, asleep)) LeavePreview(timedOut: true);
            }
            else _themeClock?.Stop();
        }
    }
}
