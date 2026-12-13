using Microsoft.UI.Dispatching;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Recovery;
using System;
using System.Collections.Generic;

namespace Scarlett.Pages
{
    // Getting back from a broken theme (docs/theme-packages.md, section 6): the start marker cleared once the shell has
    // been interactive for ten seconds, the toast when the picked theme wasn't drawn, safe mode's page, and the recovery
    // panel that holding View and ≡ for three seconds opens anywhere in the launcher. The page and the panel are
    // Scarlett's own (RecoveryCard, drawn from RecoveryLook), never a theme's.
    public sealed partial class ShellPage
    {
        /// <summary>How long the shell is interactive before a start counts as finished.</summary>
        private static readonly TimeSpan FinishedAfter = TimeSpan.FromSeconds(10);

        private RecoveryCard? _recoveryCard;
        private DispatcherQueueTimer? _startFinished;

        private RecoveryCard Recovery => _recoveryCard ??= new RecoveryCard(Root);

        /// <summary>
        /// The constructor, once the controller reader is made: the hold that opens the recovery panel, and the theme
        /// preview's own input and bar (ShellPage.Preview.cs).
        /// </summary>
        private void InitRecovery()
        {
            _input.RecoveryHoldAllowed = RecoveryHoldAllowed;
            _input.RecoveryHeld += OpenRecoveryPanel;
            InitPreview();
        }

        /// <summary>
        /// The first time the shell comes to the front: the start marker's ten seconds begin, the player hears why the
        /// picked theme isn't drawn or that this is a safe start, and safe mode shows its page.
        /// </summary>
        private void OnShellStarted()
        {
            // Once for the app (the session's): a page built again for a theme doesn't begin the marker's ten seconds again.
            if (_session.ShellStarted) return;
            _session.ShellStarted = true;
            // Not released with the page: one tick, which touches only the theme store, so a rebuild within the ten
            // seconds still ends the start marker.
            _startFinished = DispatcherQueue.CreateTimer();
            _startFinished.Interval = FinishedAfter;
            _startFinished.IsRepeating = false;
            _startFinished.Tick += (_, _) => ActiveTheme.ShellInteractive();
            _startFinished.Start();

            // A safe start (Services.SafeStart) is said once, over the game it started behind, in safe mode too.
            if (SafeStart.Active)
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ShowToast(SafeStart.NoticeText()));

            if (ActiveTheme.SafeMode)
            {
                ShowSafeModePage();
                return;
            }
            // The plugins that are on start a few seconds from now, never on the way to the first frame (safe mode: none).
            _session.Plugins.StartSoon();
            if (ActiveTheme.NotUsedAtStart is { } notUsed)
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ShowToast(NotUsedText(notUsed.Id, notUsed.Why), NoticeKind.Error));
        }

        /// <summary>
        /// Each time the shell reads whether it is in front: the start marker hears it, so a start that began behind a
        /// game (Scarlett started again after a crash, or by Xbox mode, while the game kept the screen) doesn't count
        /// against the theme until Scarlett comes to the front. Only once the shell is shown (<see cref="Activate"/>):
        /// before that the window shows nothing of the theme. No window in front at all is no answer either way: Windows
        /// reports that for a moment while it hands Scarlett the foreground, and a start in front must keep counting.
        /// </summary>
        private void NoteStartInFront()
        {
            if (!_shellActive) return;
            if (LauncherIsActive) ActiveTheme.ShellInFront(true);
            else if (LaunchMonitor.Foreground != IntPtr.Zero) ActiveTheme.ShellInFront(false);
        }

        /// <summary>What the toast says about a picked theme this start doesn't draw.</summary>
        internal static string NotUsedText(string id, ThemeStartNote why)
        {
            string name = ActiveTheme.NameOf(id);
            return why switch
            {
                ThemeStartNote.FellBack => L10n.Format("ThemeFellBackToast", name, ActiveTheme.NameOf(ActiveTheme.InUseId)),
                ThemeStartNote.NeedsNewerScarlett => L10n.Format("ThemeNeedsNewerToast", name),
                _ => L10n.Format("ThemeCantBeUsedToast", name),
            };
        }

        /// <summary>
        /// A press while safe mode's page or the recovery panel is up: theirs, and nothing behind them gets it. Below them,
        /// Scarlett's other own screens: the Keep theme prompt and the theme preview's dialog, and View during a preview
        /// (<see cref="PreviewInput"/>).
        /// </summary>
        private bool RecoveryInput(PadButton b)
        {
            if (_recoveryCard is not { IsOpen: true } card) return PreviewInput(b);
            card.Press(b);
            return true;
        }

        // ── Safe mode ────────────────────────────────────────────────────────

        /// <summary>
        /// Safe mode's page: Scarlett Default is in use whatever is selected. Reset theme (select Scarlett Default, the
        /// theme stays installed), Remove the theme (an imported one, after asking), Continue in safe mode (B too) and
        /// Restart normally.
        /// </summary>
        internal void ShowSafeModePage()
        {
            string selected = ActiveTheme.Store.SelectedId;
            bool picked = selected != ThemeLoader.DefaultId;
            string name = picked ? ActiveTheme.NameOf(selected) : "";
            var choices = new List<RecoveryChoice>();
            if (picked)
                choices.Add(new RecoveryChoice(L10n.Get("RecoveryResetTheme"), L10n.Format("SafeModeResetDetail", name), () =>
                {
                    if (!ActiveTheme.ResetToDefault()) { ShowToast(L10n.Get("ThemeResetFailed"), NoticeKind.Error); return; }
                    Recovery.Close();
                    ShowToast(L10n.Get("ThemeResetDone"));
                }));
            if (ActiveTheme.SelectedImported() is { } imported)
                choices.Add(new RecoveryChoice(L10n.Get("SafeModeRemoveTheme"), L10n.Format("SafeModeRemoveDetail", name), () => AskRemove(imported, name)));
            choices.Add(new RecoveryChoice(L10n.Get("SafeModeContinue"), L10n.Get("SafeModeContinueDetail"), Recovery.Close));
            choices.Add(new RecoveryChoice(L10n.Get("SafeModeRestart"), L10n.Get("SafeModeRestartDetail"), AskRestartNormally));
            Recovery.Show(fullScreen: true, L10n.Get("SafeModeTitle"),
                picked ? L10n.Format("SafeModeBodyTheme", name) : L10n.Get("SafeModeBodyNoTheme"), choices, back: Recovery.Close);
            DebugLogger.Log($"[Themes] safe mode's page (selected: {selected})");
        }

        /// <summary>
        /// Restart normally, from safe mode's page: at once, unless a game is running or frozen in Quick Resume; then the page
        /// asks first, saying the game isn't closed.
        /// </summary>
        private void AskRestartNormally()
        {
            if (RunningGamesText() is not { } games)
            {
                ActiveTheme.RestartNormally();
                return;
            }
            Recovery.Show(fullScreen: true, L10n.Get("SafeModeRestart"), L10n.Format("RestartKeepsGames0", games), new[]
            {
                new RecoveryChoice(L10n.Get("RestartNow"), null, ActiveTheme.RestartNormally),
                new RecoveryChoice(L10n.Get("Cancel"), null, ShowSafeModePage),
            }, back: ShowSafeModePage);
        }

        /// <summary>Remove the theme, from safe mode's page: asks first, as removing does everywhere, and says it can't be undone.</summary>
        private void AskRemove(string id, string name)
        {
            Recovery.Show(fullScreen: true, L10n.Format("Remove0", name), L10n.Get("SafeModeRemoveConfirmBody"), new[]
            {
                new RecoveryChoice(L10n.Get("Remove"), null, () =>
                {
                    var result = ActiveTheme.Store.Remove(id);
                    DebugLogger.Log($"[Themes] {id} removed from safe mode's page: {result}");
                    if (result != StoreResult.Done) { ShowToast(L10n.Get("ThemeRemoveFailed"), NoticeKind.Error); return; }
                    Recovery.Close();
                    ShowToast(L10n.Format("ThemeRemovedToast", name));
                }),
                new RecoveryChoice(L10n.Get("Cancel"), null, ShowSafeModePage),
            }, back: ShowSafeModePage);
        }

        // ── The recovery panel ───────────────────────────────────────────────

        /// <summary>
        /// The hold may open the panel: the launcher is in front and nothing is over a game, starting, switching the
        /// controls or asleep, and the panel isn't up already. The menu over Home and panels don't stop it: it closes them.
        /// </summary>
        private bool RecoveryHoldAllowed() =>
            LauncherIsActive && _recoveryCard?.IsOpen != true && !GameMenuOverGame && !QuickMenuOpen && !_launch.LoadingOverGame
            && !GameStarting && _controlSwitch.Window == null && !Services.Sleep.SleepCoordinator.Active;

        /// <summary>
        /// View and ≡ held for three seconds: the recovery panel, over whatever the launcher shows. The presses that began
        /// the hold opened the menu over Home or a panel: those close first, so the panel is all there is.
        /// </summary>
        private void OpenRecoveryPanel()
        {
            if (!RecoveryHoldAllowed()) return;
            if (HomeMenuOpen) _gameMenu.HideGameMenu();
            CloseAllPanels();
            UiSound.Play(Microsoft.UI.Xaml.ElementSoundKind.Show);

            string selected = ActiveTheme.Store.SelectedId;
            string inUse = ActiveTheme.InUseId;
            // The theme to reset: the one drawn, or one picked that this start couldn't draw.
            string? theme = inUse != ThemeLoader.DefaultId ? inUse : selected != ThemeLoader.DefaultId ? selected : null;
            var choices = new List<RecoveryChoice>();
            string body;
            if (theme != null)
            {
                string name = ActiveTheme.NameOf(theme);
                body = L10n.Format(inUse != ThemeLoader.DefaultId ? "RecoveryBody" : "RecoveryBodyNotDrawn", name);
                choices.Add(new RecoveryChoice(L10n.Get("RecoveryResetTheme"), null, () =>
                {
                    if (!ActiveTheme.ResetToDefault())
                    {
                        ShowToast(L10n.Get("ThemeResetFailed"), NoticeKind.Error);
                        return;
                    }
                    Recovery.Close();
                    // A theme preview or a Keep theme prompt up ends: Scarlett Default is selected, which the prompt's
                    // pending entry gave way to in the same write.
                    Surfaces.Themes.ThemeChange.Abandon?.Invoke();
                    // Scarlett Default is drawn already when the theme in use is it: nothing to build again.
                    if (inUse == ThemeLoader.DefaultId) ShowToast(L10n.Get("ThemeResetDone"));
                    else if (((IShellHost)this).ApplyTheme(ThemeLoader.DefaultId) is { } why) ShowToast(why, NoticeKind.Error);
                }));
            }
            else body = L10n.Get("RecoveryBodyDefault");
            choices.Add(new RecoveryChoice(L10n.Get("Cancel"), null, CloseRecoveryPanel));
            Recovery.Show(fullScreen: false, L10n.Get("RecoveryTitle"), body, choices, back: CloseRecoveryPanel);
            DebugLogger.Log($"[Themes] recovery panel (in use: {inUse}, selected: {selected})");
        }

        private void CloseRecoveryPanel()
        {
            Recovery.Close();
            RefreshFocusVisuals();
        }
    }
}
