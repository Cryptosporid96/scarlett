using Microsoft.UI.Dispatching;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Pages;
using Scarlett.Services;
using Scarlett.Services.Power;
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
        /// before the trial began, which is the one selected); <paramref name="Purpose"/> what the restart after such a
        /// rebuild tells the player. <paramref name="Land"/> turns where the player was into where the new page puts them;
        /// <paramref name="Saved"/> hears where they were; <paramref name="Done"/> runs once the new page is up;
        /// <paramref name="FallbackState"/> says where a failed rebuild's restart puts the player.
        /// </summary>
        private sealed record ThemeTrial(
            ThemeStartState Next,
            ThemeStartState Fallback,
            RebuildPurpose Purpose,
            Func<ShellState, ShellState>? Land = null,
            Action<ShellState>? Saved = null,
            Action<ShellPage>? Done = null,
            Func<ShellState?>? FallbackState = null);

        /// <summary>The preview's and the prompt's decisions and state (Surfaces/Themes/ThemeTrialFlow.cs).</summary>
        private readonly ThemeTrialFlow _trial = new();
        private DispatcherQueueTimer? _themeClock;
        /// <summary>The latest input time the clock has seen, so input since then counts as a press.</summary>
        private readonly InputMark _themeInput = new();

        /// <summary>The constructor: the hooks the preview's gate, Settings' rows and the page's dialog call.</summary>
        private void InitThemePreview()
        {
            ThemePreview.Starter = StartPreview;
            ThemePreview.HeldBack = gate =>
            {
                DebugLogger.Log($"[Theme] preview held back: {gate}");
                ShellPageControl.ShowPreviewToast(L10n.Get("NotWhilePreviewing"), NoticeKind.Info);
            };
            ThemeChange.Proposer = id => ProposeTheme(id);
            ThemeChange.UpdateProposer = (id, install) => ProposeTheme(id, install);
            ThemeChange.ApplyPreview = ApplyPreview;
            ThemeChange.LeavePreview = () => LeavePreview(timedOut: false);
            ThemeChange.Abandon = AbandonThemeTrial;
            ThemeChange.Busy = () => _trial.Busy;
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
            switch (_trial.AskPreview(themeId, ThemePreview.PreviewingId, ActiveTheme.InUseId))
            {
                case PreviewAsk.Busy: return ShellPage.BlockText(ShellRebuildBlock.Rebuilding);
                case PreviewAsk.AlreadyShown:
                    // Preview on the theme being previewed: its dialog (Apply, Keep looking, Leave), as View opens it.
                    if (ThemePreview.Active) ShellPageControl.OpenPreviewDialog();
                    return null;
            }
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId} not previewed now: {block}");
                return ShellPage.BlockText(block);
            }
            var (next, why) = CheckTheme(themeId);
            if (next == null) return why;

            ActiveTheme.SetStartAside();
            bool first = _trial.PreviewBuilding(ActiveTheme.Start);
            var before = _trial.Before!;
            // The gate is on before the page is torn down, so the page built in the theme comes up with the bar.
            ThemePreview.Begin(themeId, ActiveTheme.NameOf(themeId));
            block = RebuildShell(themeId, new ThemeTrial(next, before, RebuildPurpose.Preview,
                Land: PreviewLanding.Of,
                Saved: _trial.PlaceSaved,
                Done: _ =>
                {
                    DebugLogger.Log($"[Theme] previewing {themeId}");
                    _trial.PreviewShown(Environment.TickCount64);
                    StartThemeClock();
                },
                FallbackState: () => _trial.Return));
            if (block == ShellRebuildBlock.None) return null;
            _trial.PreviewNotBuilt(first);
            if (first) ThemePreview.End();
            return ShellPage.BlockText(block);
        }

        /// <summary>
        /// Leave (the dialog, two minutes without a press, Scarlett in front again after another window): the theme drawn
        /// before built again, the player back where the preview began (the theme's page). When the shell can't be built
        /// now, Leave from the dialog says why; the others try again at the clock's next look.
        /// </summary>
        private void LeavePreview(bool timedOut)
        {
            if (_trial.Stage != TrialStage.Previewing) return;
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                if (!timedOut) ShellPageControl.ShowPreviewToast(ShellPage.BlockText(block), NoticeKind.Error);
                return;
            }
            bool afterElsewhere = _trial.LeaveWhenInFront;
            DebugLogger.Log($"[Theme] leaving the preview of {ThemePreview.PreviewingId}{(afterElsewhere ? " (Scarlett is in front again after another window)" : timedOut ? " after two minutes without a press" : "")}");
            var exit = _trial.Leave()!;
            ThemePreview.End();
            string name = ActiveTheme.NameOf(exit.Draw.ThemeId);
            RebuildShell(exit.Draw.ThemeId, new ThemeTrial(exit.Draw, exit.Draw, RebuildPurpose.WayBack,
                Land: state => exit.Land ?? state,
                Done: page => { if (afterElsewhere) page.ShowPreviewToast(L10n.Format("WentBackToTheme0", name), NoticeKind.Info); },
                FallbackState: () => exit.Land));
        }

        /// <summary>
        /// Apply, from the preview's dialog: the theme previewed is noted as pending and the Keep theme prompt asks. The
        /// shell is drawn in it already, so nothing is built again; Go back puts the player where the preview began.
        /// </summary>
        private void ApplyPreview()
        {
            if (ThemePreview.PreviewingId is not { } id || _trial.Stage != TrialStage.Previewing) return;
            if (ActiveTheme.Store.Propose(id) != StoreResult.Done)
            {
                ShellPageControl.ShowPreviewToast(L10n.Get("ThemeNotApplied"), NoticeKind.Error);
                return;
            }
            string name = ThemePreview.PreviewingName;
            DebugLogger.Log($"[Theme] {id} applied from its preview; asking to keep it");
            ThemePreview.End();
            _trial.ApplyPreview(id, name, Environment.TickCount64);
            ShowKeepPrompt();
        }

        /// <summary>
        /// The menu button over a game, during a preview: Scarlett comes to the front on Home instead of a menu opening
        /// over the game, and the preview ends there (ThemeTrialFlow.BackToScarlett). False with no preview on.
        /// </summary>
        private bool BackToScarlettFromPreview()
        {
            if (!_trial.BackToScarlett()) return false;
            DebugLogger.Log("[Theme] the menu button during a preview: back to Scarlett, where the preview ends");
            App.ForceForeground();
            return true;
        }

        // ── The Keep theme prompt ────────────────────────────────────────

        /// <summary>
        /// Apply and Reset theme: the theme noted as pending, the shell built again in it where the player is, then "Keep
        /// it?". Nothing is selected until Keep, so Scarlett ending meanwhile starts with the theme selected before. Null
        /// when it began, or why it couldn't (nothing written then).
        /// </summary>
        /// <param name="beforeBuild">
        /// An update of the theme in use (<see cref="ThemeChange.ProposeUpdate"/>): runs once the shell can be built again
        /// and before anything is checked or written, installing the new version on trial; null, or why it couldn't (then
        /// nothing else happens). From then on, a way out before the prompt asks (the new version can't be used, the
        /// pending entry isn't written, the rebuild can't start) makes the version before it current again
        /// (<see cref="ThemeStore.GoBack"/>), as Go back and the countdown do.
        /// </param>
        private string? ProposeTheme(string themeId, Func<string?>? beforeBuild = null)
        {
            if (!_trial.CanPropose) return ShellPage.BlockText(ShellRebuildBlock.Rebuilding);
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId} not applied now: {block}");
                return ShellPage.BlockText(block);
            }
            if (beforeBuild?.Invoke() is { } notInstalled) return notInstalled;

            var (next, why) = CheckTheme(themeId);
            if (next == null)
            {
                if (beforeBuild != null) EndThemeUpdate(themeId);
                return why;
            }

            if (ActiveTheme.Store.Propose(themeId) != StoreResult.Done)
            {
                if (beforeBuild != null) EndThemeUpdate(themeId);
                return L10n.Get("ThemeNotApplied");
            }
            ActiveTheme.SetStartAside();
            var before = ActiveTheme.Start;
            _trial.Proposing(themeId, ActiveTheme.NameOf(themeId), before);
            block = RebuildShell(themeId, new ThemeTrial(next, before, RebuildPurpose.KeepPrompt,
                Saved: _trial.PlaceSaved,
                Done: _ =>
                {
                    _trial.Ask(Environment.TickCount64);
                    ShowKeepPrompt();
                }));
            if (block == ShellRebuildBlock.None)
            {
                DebugLogger.Log($"[Theme] {themeId} pending; building the shell in it");
                return null;
            }
            _trial.Abandon();
            ActiveTheme.Store.GoBack();
            return ShellPage.BlockText(block);
        }

        /// <summary>An update of the theme in use was installed on trial but the prompt won't ask: the version before it is current again.</summary>
        private static void EndThemeUpdate(string themeId)
        {
            var result = ActiveTheme.Store.GoBack();
            DebugLogger.Log($"[Theme] the update of {themeId} not applied; back to the version before it: {result}");
        }

        /// <summary>The prompt up, the cursor on Keep, the countdown started.</summary>
        private void ShowKeepPrompt()
        {
            ShellPageControl.ShowKeepPrompt(_trial.AskingName, _trial.SecondsLeft, KeepTheme, () => GoBackFromKeep(timedOut: false));
            StartThemeClock();
        }

        /// <summary>
        /// Keep: the theme pending becomes the selection, and a short toast says so (for an update of the theme in use,
        /// that it was updated, and to which version). A failed write goes back.
        /// </summary>
        private void KeepTheme()
        {
            if (_trial.Stage != TrialStage.Asking) return;
            string id = _trial.AskingId!, name = _trial.AskingName;
            string? updatedTo = ActiveTheme.Store.TrialId == id ? VersionOf(id) : null;
            var result = ActiveTheme.Store.Keep();
            DebugLogger.Log($"[Theme] {id} kept: {result}");
            if (result != StoreResult.Done)
            {
                ShellPageControl.ShowPreviewToast(L10n.Get("ThemeNotApplied"), NoticeKind.Error);
                GoBackFromKeep(timedOut: false);
                return;
            }
            _trial.Kept();
            ShellPageControl.CloseKeepPrompt();
            ShellPageControl.ShowPreviewToast(
                updatedTo != null ? L10n.Format("ThemeUpdatedTo01", name, updatedTo) : L10n.Format("ThemeKept0", name), NoticeKind.Info);
            ShellPageControl.RefreshThemeSettings();
        }

        /// <summary>The version of an imported theme that is current in the store, or null.</summary>
        private static string? VersionOf(string themeId) =>
            ActiveTheme.Store.Index.Themes.TryGetValue(themeId, out var theme) ? theme.Current.Version : null;

        /// <summary>
        /// Go back (the button, B, Esc) or the countdown at 0: the pending entry dropped, the theme drawn before built
        /// again, the player back where the trial began; after the countdown a toast names the theme gone back to. When the
        /// shell can't be built now, the button says why and the prompt stays; the countdown tries again at the next look.
        /// </summary>
        private void GoBackFromKeep(bool timedOut)
        {
            if (_trial.Stage != TrialStage.Asking) return;
            var block = CanRebuildShell();
            if (block != ShellRebuildBlock.None)
            {
                if (!timedOut) ShellPageControl.ShowPreviewToast(ShellPage.BlockText(block), NoticeKind.Error);
                return;
            }
            string id = _trial.AskingId!;
            var exit = _trial.GoBack(timedOut)!;
            ShellPageControl.CloseKeepPrompt();
            bool update = ActiveTheme.Store.TrialId == id;
            var result = exit.DropPending ? ActiveTheme.Store.GoBack() : StoreResult.Done;
            string previousName = ActiveTheme.NameOf(exit.Draw.ThemeId);
            // An update not kept goes back to the same theme: the toast names the version it is at again.
            if (update && VersionOf(exit.Draw.ThemeId) is { } version) previousName += " " + version;
            DebugLogger.Log($"[Theme] {id} not kept{(timedOut ? " (the countdown ran out)" : "")}: {result}; back to {exit.Draw.ThemeId}");
            RebuildShell(exit.Draw.ThemeId, new ThemeTrial(exit.Draw, exit.Draw, RebuildPurpose.WayBack,
                Land: state => exit.Land ?? state,
                Done: page => { if (exit.SayWentBack) page.ShowPreviewToast(L10n.Format("WentBackToTheme0", previousName), NoticeKind.Info); },
                FallbackState: () => exit.Land));
        }

        /// <summary>
        /// The recovery panel's Reset theme selected Scarlett Default (which drops a pending entry and ends a version's
        /// trial) and builds the shell in it: a preview or a prompt still up ends here, building nothing itself. A rebuild of
        /// a trial that failed ends it the same way, drops its pending entry, and makes the version before one on trial
        /// current again.
        /// </summary>
        private void AbandonThemeTrial()
        {
            if (_trial.Stage == TrialStage.Asking) ShellPageControl.CloseKeepPrompt();
            _trial.Abandon();
            ThemePreview.End();
            try
            {
                if (ActiveTheme.Store.PendingId != null || ActiveTheme.Store.TrialId != null) ActiveTheme.Store.GoBack();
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
            _themeInput.Reset(UserActivity.LastInputTimestamp);
            _themeClock.Start();
        }

        private int _frontPid = -1;
        private bool _frontIsGame;

        /// <summary>Who the player has in front (ThemeTrialFlow.Front); a process is looked up only when it changes.</summary>
        private TrialFront WhoIsInFront() => ThemeTrialFlow.Front(GameSession.ForegroundProcessId, Environment.ProcessId, pid =>
        {
            if (pid != _frontPid)
            {
                _frontPid = pid;
                _frontIsGame = PowerService.GameForForegroundProcess(pid) != null;
            }
            return _frontIsGame;
        });

        /// <summary>
        /// Scarlett is what the player has in front: any of its own windows, Quick access over Home included (over a game,
        /// the game under it counts). What a theme preview holds only while Scarlett is in front reads this.
        /// </summary>
        private static bool ScarlettInFront => GameSession.ForegroundProcessId == Environment.ProcessId;

        /// <summary>A few times a second while a trial is on: what the flow asks for (ThemeTrialFlow.Look).</summary>
        private void LookAtThemeClock()
        {
            // Windows' last-input time (touch, mouse, keyboard) read now rather than at its once-a-second look.
            UserActivity.LookNow();
            bool input = _themeInput.Moved(UserActivity.LastInputTimestamp);
            switch (_trial.Look(Environment.TickCount64, input, Services.Sleep.SleepCoordinator.Active, WhoIsInFront()))
            {
                case TrialTick.ShowSeconds: ShellPageControl.ShowKeepSeconds(_trial.SecondsLeft); break;
                case TrialTick.GoBack: GoBackFromKeep(timedOut: true); break;
                case TrialTick.LeavePreview: LeavePreview(timedOut: true); break;
                case TrialTick.Stop: _themeClock?.Stop(); break;
            }
        }
    }
}
