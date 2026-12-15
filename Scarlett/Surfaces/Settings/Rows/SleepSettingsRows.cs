using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Sleep;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Sleep, a category of its own in both layouts: Enhanced sleep and the rows under it, only where Scarlett
    /// can take over the power button (the handheld's IPowerButton, used as a handheld), then how the controller comes
    /// back after sleep, where the handheld has a gamepad to switch.
    /// </summary>
    internal sealed class SleepSettingsRows : SettingsRowsBase
    {
        /// <summary>The shell's thread, where a finished setup's toast and rows are shown.</summary>
        private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

        /// <summary>
        /// Settings: the sleep animation previews show "Entering download mode" instead of "Going to sleep" (both screens
        /// use the chosen animation). Flipped with Y on the Enhanced sleep and Sleep animation rows; reset when Settings opens.
        /// </summary>
        private bool _sleepPreviewDownload;

        private bool _settingUpGamepadRestart;

        public SleepSettingsRows(SettingsRowsContext context) : base(context) { }

        public override void Register()
        {
            AddCategory(SettingsViewModel.SleepId, rail: 450, hub: 200, () => new(L10n.Get("Sleep"), "\uE708", SleepSummary));
            AddRows("sleep", SettingsViewModel.SleepId, 0, SleepRows);
            AddRows("sleep.controllerReconnect", SettingsViewModel.SleepId, 100, ControllerReconnectRows);
            // A setup from Settings or from first-run setup's answer; the rows live as long as the shell page.
            Host.Lifetime.On(() => PowerButtonAccessService.Finished += OnEnhancedSleepSetupFinished,
                () => PowerButtonAccessService.Finished -= OnEnhancedSleepSetupFinished, "PowerButtonAccessService.Finished");
            // Development only: the setup guide on a PC, where the Sleep rows are hidden (dev-sleep-guide).
            EnhancedSleepGuidePreview.StartIfAsked(Host, _dispatcher);
            // The screen-off set-up's rows follow its state (read in the background, set up or removed from here, from
            // the update screen or along with Enhanced sleep's setup).
            Host.Lifetime.On(() => PanelOffSetup.Changed += OnPanelOffChanged, () => PanelOffSetup.Changed -= OnPanelOffChanged, "PanelOffSetup.Changed");
        }

        /// <summary>
        /// Settings opened: the animation previews start on "Going to sleep" again, and the screen-off set-up's state is
        /// read again (its rows follow when it changes: <see cref="OnPanelOffChanged"/>).
        /// </summary>
        public void SettingsOpened()
        {
            _sleepPreviewDownload = false;
            try { PanelOffSetup.Refresh(); }
            catch (Exception ex) { DebugLogger.Log("[Sleep] couldn't read the screen-off set-up again: " + ex.Message); }
        }

        /// <summary>The Sleep rows, only where Scarlett can take over the power button (PowerButtonService.CanRun) (sleep).</summary>
        private PadRow[] SleepRows()
        {
            if (!PowerButtonService.CanRun) return Array.Empty<PadRow>();
            var d = SettingsStore.Data;
            PadRow[] rows =
            [
                new() { Label = L10n.Get("EnhancedSleep"), Glyph = "",
                    Detail = L10n.Get("EnhancedSleepDescription"),
                    Note = () => Services.Devices.Handheld.Current.PowerButton?.NoteKey is string note ? L10n.Get(note) : null,
                    IsOn = () => d.EnhancedSleep,
                    Adjust = _ => { d.EnhancedSleep = !d.EnhancedSleep; SettingsStore.Save(); PowerButtonService.Apply(); Hibernation.Apply(); EnhancedSleepSwitched(); },
                    Preview = () => SleepPreview(SleepAnimations.FromId(d.SleepAnimation)),
                    ExtraLabel = SleepPreviewSwitchLabel, ExtraAction = SwitchSleepPreview },
                .. EnhancedSleepAccessRows(),
                new() { Label = L10n.Get("DownloadMode"), Glyph = "", Indent = true,
                    Detail = L10n.Get("DownloadModeDescription"),
                    Blocked = () => d.EnhancedSleep ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep")),
                    Options = new[] { L10n.Get("DownloadModeOn"), L10n.Get("DownloadModeOnlyOnCharger"), L10n.Get("DownloadModeOff") },
                    Selected = () => Array.IndexOf(SleepModeDecision.DownloadModes, SleepModeDecision.DownloadModeFor(d.DownloadMode)),
                    Choose = i => { d.DownloadMode = SleepModeDecision.DownloadModes[i]; SettingsStore.Save(); DownloadModeChosen(); } },
                .. PanelOffRows(),
                IdleSleepRow(battery: true),
                IdleSleepRow(battery: false),
                new() { Label = L10n.Get("HibernateExperimental"), Glyph = "\uE708", Indent = true,
                    Detail = L10n.Get("HibernateDescription"),
                    Blocked = () => !d.EnhancedSleep ? L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep"))
                        : !Hibernation.Available ? L10n.Get("HibernateUnavailable") : null,
                    Note = () => Hibernation.AdaptiveMinutesNow is int minutes ? L10n.Format("HibernateAdaptiveNow0", minutes) : null,
                    Options = new[] { L10n.Get("Off"), L10n.Get("HibernateStandard"), L10n.Get("HibernateAdaptive") },
                    Selected = () => Array.IndexOf(HibernatePlanner.Modes, HibernatePlanner.ModeFor(d.Hibernate)),
                    Choose = i => { d.Hibernate = HibernatePlanner.Modes[i]; SettingsStore.Save(); Hibernation.Apply(); },
                    Preview = HibernateChoicesInfo,
                    PreviewOption = i => HibernateInfo(HibernatePlanner.Modes[i]) },
                new() { Label = L10n.Get("HibernateBudget"), Glyph = "\uE83F", Indent = true,
                    Detail = L10n.Get("HibernateBudgetDescription"),
                    Blocked = () => d.EnhancedSleep && Hibernation.Available && HibernatePlanner.ModeFor(d.Hibernate) == HibernatePlanner.Adaptive
                        ? null : L10n.Format("UsedWith0", L10n.Get("HibernateAdaptive")),
                    Note = () => Hibernation.AdaptiveMinutesNow is int minutes ? L10n.Format("HibernateAdaptiveNow0", minutes) : null,
                    Options = HibernatePlanner.Budgets.Select(budget => L10n.Format("BatteryPercent", budget.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture))).ToArray(),
                    Selected = () => Array.IndexOf(HibernatePlanner.Budgets, HibernatePlanner.BudgetFor(d.HibernateBudget)),
                    Choose = i => { d.HibernateBudget = HibernatePlanner.Budgets[i]; SettingsStore.Save(); Hibernation.Apply(); } },
                new() { Label = L10n.Get("SleepAnimation"), Glyph = "", Indent = true,
                    PreviewDetail = L10n.Get("SleepAnimationDescription"),
                    Note = () => d.EnhancedSleep ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep")),
                    Options = SleepAnimations.All.Select(animation => L10n.Get(animation.NameKey())).ToArray(),
                    Selected = () => IndexOf(SleepAnimations.FromId(d.SleepAnimation)),
                    Choose = i => { d.SleepAnimation = SleepAnimations.All[i].Id(); SettingsStore.Save(); },
                    Preview = () => SleepPreview(SleepAnimations.FromId(d.SleepAnimation)),
                    PreviewOption = i => SleepPreview(SleepAnimations.All[i]),
                    ExtraLabel = SleepPreviewSwitchLabel, ExtraAction = SwitchSleepPreview },
            ];
            return rows;

            static int IndexOf(SleepAnimation animation)
            {
                for (int i = 0; i < SleepAnimations.All.Count; i++) if (SleepAnimations.All[i] == animation) return i;
                return 0;
            }
        }

        /// <summary>
        /// Sleep when idle for one power source (see IdleSleep): Off or a time. Windows' own timers are left alone: when
        /// its screen-off or sleep timeout for that power source comes first, a note under the row says so.
        /// </summary>
        private static PadRow IdleSleepRow(bool battery)
        {
            var d = SettingsStore.Data;
            return new()
            {
                Label = L10n.Get(battery ? "SleepWhenIdleOnBattery" : "SleepWhenIdlePluggedIn"), Glyph = battery ? "\uE859" : "\uE83E", Indent = true,
                Detail = L10n.Get("SleepWhenIdleDescription"),
                Blocked = () => d.EnhancedSleep ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep")),
                Note = () => IdleSleepWindowsNote(battery, IdleSleepRules.MinutesFor(battery ? d.IdleSleepBattery : d.IdleSleepPlugged, battery)),
                Options = IdleSleepRules.Choices.Select(IdleSleepChoiceLabel).ToArray(),
                Selected = () => Array.IndexOf(IdleSleepRules.Choices, IdleSleepRules.MinutesFor(battery ? d.IdleSleepBattery : d.IdleSleepPlugged, battery)),
                Choose = i =>
                {
                    if (battery) d.IdleSleepBattery = IdleSleepRules.Choices[i];
                    else d.IdleSleepPlugged = IdleSleepRules.Choices[i];
                    SettingsStore.Save();
                },
            };
        }

        private static string IdleSleepChoiceLabel(int minutes) =>
            minutes == 0 ? L10n.Get("Off") : IdleSleepDuration((uint)minutes * 60);

        /// <summary>A time from Windows' timers or the setting's choices: "45 s", "15 min", "1 h".</summary>
        private static string IdleSleepDuration(uint seconds) =>
            seconds < 60 ? L10n.Format("IdleSleepSeconds0", seconds)
            : seconds % 3600 == 0 ? L10n.Format("IdleSleepHours0", seconds / 3600)
            : L10n.Format("IdleSleepMinutes0", (int)Math.Round(seconds / 60.0));

        /// <summary>"Windows turns the screen off after 15 min plugged in, before this", or null when Windows' timers come later (or can't be read).</summary>
        private static string? IdleSleepWindowsNote(bool battery, int minutes)
        {
            if (minutes == 0 || IdleSleep.WindowsTimeouts(battery) is not { } windows) return null;
            var (timer, seconds) = IdleSleepRules.WindowsFirst(minutes, windows.ScreenOff, windows.Sleep);
            string? key = timer switch
            {
                WindowsTimer.ScreenOff => battery ? "IdleSleepWindowsScreenOffBattery0" : "IdleSleepWindowsScreenOffPlugged0",
                WindowsTimer.Sleep => battery ? "IdleSleepWindowsSleepBattery0" : "IdleSleepWindowsSleepPlugged0",
                _ => null,
            };
            return key == null ? null : L10n.Format(key, IdleSleepDuration(seconds));
        }

        /// <summary>
        /// Under Enhanced sleep, on the handhelds whose power button only Windows' power events show
        /// (PowerButtonAccessService.NeedsTrace) while it is on: the one-time setup while it is needed, a fact while it
        /// waits for a sign-out, while the daemon waits for its first power-button sleep or wake, or when it couldn't
        /// follow the button; nothing once it owns the button. Built with the page: Settings rebuilds after a setup.
        /// </summary>
        private IEnumerable<PadRow> EnhancedSleepAccessRows()
        {
            if (!SettingsStore.Data.EnhancedSleep || !PowerButtonAccessService.NeedsTrace) yield break;
            var state = PowerButtonAccessService.State;
            var daemon = PowerButtonService.DaemonState;
            if (state == PowerButtonAccessState.NeedsSetup)
                yield return new() { Label = L10n.Get("SetUpEnhancedSleep"), Glyph = "\uE7EF", Indent = true,
                    Detail = L10n.Get(Services.Devices.Handheld.Current.PowerButton?.SetUpDescriptionKey ?? "SetUpEnhancedSleepDescription"),
                    Invoke = () => OpenEnhancedSleepGuide(startSetup: true) };
            else if (state == PowerButtonAccessState.NeedsSignOut)
                yield return Fact("EnhancedSleepSignOutNeeded", "EnhancedSleepSetUpSignOut");
            else if (state == PowerButtonAccessState.Ready && daemon == PowerButtonDaemonState.Listening)
                yield return Fact("PowerButtonWaitingForFirstPress", "PowerButtonListeningDescription");
            else if (state == PowerButtonAccessState.Ready && daemon is PowerButtonDaemonState.Failed or PowerButtonDaemonState.NoAccess)
                yield return Fact("PowerButtonWindowsHandlesIt", "PowerButtonFailedDescription");

            static PadRow Fact(string value, string detail) => new()
            {
                Label = L10n.Get("PowerButton"), Glyph = "\uE7E8", Indent = true, Fact = true,
                Value = () => L10n.Get(value), Detail = L10n.Get(detail),
            };
        }

        /// <summary>
        /// Enhanced sleep was switched on or off in Settings: the rows under it follow, and switched on where the one-time
        /// setup is still needed, the setup starts right away (its admin prompt) rather than waiting to be found.
        /// </summary>
        private void EnhancedSleepSwitched()
        {
            int turn = ++_enhancedSleepTurn;
            _dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    Settings.Rebuild();
                    if (!SettingsStore.Data.EnhancedSleep || !PowerButtonAccessService.NeedsTrace) return;
                    // The daemon has only just been started. Where the permission can't be read without admin rights, it
                    // is the daemon being refused that says the setup is needed, half a second later (a Legion Go 2:
                    // asked at once, the state read as ready, no prompt came, and the first sleeps were Windows' own).
                    for (int i = 0; i < EnhancedSleepGuide.DaemonAnswerTries && PowerButtonService.DaemonState == PowerButtonDaemonState.Unknown; i++)
                    {
                        await System.Threading.Tasks.Task.Delay(EnhancedSleepGuide.DaemonAnswerStepMs);
                        if (turn != _enhancedSleepTurn || !SettingsStore.Data.EnhancedSleep) return;
                    }
                    var daemon = PowerButtonService.DaemonState;
                    var state = PowerButtonAccessService.State;
                    DebugLogger.Log($"[Sleep] Enhanced sleep switched on: the daemon says {daemon}, access {state}");
                    Settings.Rebuild();
                    // The guide walks the player through what is left, over Settings; Settings closed meanwhile, the
                    // setup still starts, with its toasts.
                    if (Settings.Active != null && EnhancedSleepGuide.Opens(state, daemon)) OpenEnhancedSleepGuide(startSetup: true);
                    else if (state == PowerButtonAccessState.NeedsSetup) RunEnhancedSleepSetup();
                }
                catch (Exception ex) { DebugLogger.Log("[Sleep] after switching Enhanced sleep: " + ex.Message); }
            });
        }

        /// <summary>Counts the switch's presses, so an earlier press's wait for the daemon gives way to the latest.</summary>
        private int _enhancedSleepTurn;

        /// <summary>
        /// Run Enhanced sleep's one-time setup (the Set up Enhanced sleep row, or switching it on where it is needed). How
        /// it went is shown by <see cref="OnEnhancedSleepSetupFinished"/>, which every announced setup reaches.
        /// </summary>
        /// <remarks>While the setup guide is up it says how the setup goes, so the toasts would only say it twice.</remarks>
        private async void RunEnhancedSleepSetup()
        {
            if (PowerButtonAccessService.SetupRunning) return;
            if (GuideOpen) _guide!.SetupStarted();
            else Host.ShowToast(L10n.Get("ApproveAdminPromptEnhancedSleep"), NoticeKind.Working);
            try
            {
                if (await PowerButtonAccessService.SetupAsync() == null && !GuideOpen) Host.ShowToast(L10n.Get("ApproveAdminPromptEnhancedSleep"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Sleep] Enhanced sleep setup crashed: " + ex.Message);
                if (GuideOpen) { _guide!.SetupFinished(PowerButtonAccessResult.Failed, PowerButtonAccessService.State); Host.HideToast(); }
                else Host.ShowToast(L10n.Get("EnhancedSleepSetupFailed"), NoticeKind.Error);
            }
        }

        /// <summary>A setup for Enhanced sleep finished (from Settings or from first-run setup's answer): say how, and rebuild the rows.</summary>
        private void OnEnhancedSleepSetupFinished(PowerButtonAccessResult result, PowerButtonAccessState state) => _dispatcher.TryEnqueue(() =>
        {
            // The guide may have opened while the spinner was up: it says the result, so the spinner just goes.
            if (GuideOpen) { _guide!.SetupFinished(result, state); Host.HideToast(); }
            else Host.ShowToast(PowerButtonAccessService.Message(result, state),
                result is PowerButtonAccessResult.Done or PowerButtonAccessResult.Declined ? NoticeKind.Info : NoticeKind.Error);
            Settings.Rebuild();
            Shell.RefreshGameMenuPerformance();
        });

        /// <summary>Enhanced sleep's setup guide, made the first time it opens.</summary>
        private EnhancedSleepGuideCard? _guide;

        private bool GuideOpen => _guide?.IsOpen == true;

        /// <summary>
        /// The setup guide over Settings, at the step where things stand; with <paramref name="startSetup"/> and the
        /// setup still needed, its administrator prompt comes at once.
        /// </summary>
        private void OpenEnhancedSleepGuide(bool startSetup)
        {
            if (_guide == null)
            {
                _guide = new EnhancedSleepGuideCard(Host, RunEnhancedSleepSetup);
                // Settings isn't rebuilt while the card covers it: the rows catch up with the setup once it closes.
                _guide.Closed += () => Settings.Rebuild();
            }
            DebugLogger.Log($"[Sleep] opening the Enhanced sleep setup guide{(startSetup ? ", starting the setup where needed" : "")}");
            _guide.Open(startSetup);
        }

        // ── Download mode turns the screen off ──────────────────────────

        /// <summary>The screen-off set-up's state the rows were last built with, so only a change builds them again.</summary>
        private PanelOffSetupState? _panelOffShown;

        private static PanelOffSetupState PanelOffState()
        {
            try { return PanelOffSetup.State; }
            catch (Exception ex)
            {
                DebugLogger.Log("[Sleep] couldn't tell where the screen-off set-up stands: " + ex.Message);
                return PanelOffSetupState.NotOffered;
            }
        }

        /// <summary>
        /// Under Download mode, while Enhanced sleep is on, download mode is in use and the screen-off set-up is offered
        /// here (PanelOffSetupState.NotOffered: no panel to switch off, or someone else's virtual display): whether
        /// download mode switches the screen off, which sets it up (or brings it up to date) on A or Y, and once it is
        /// in place, its removal. Built with the page: Settings rebuilds when the state changes.
        /// </summary>
        private IEnumerable<PadRow> PanelOffRows()
        {
            var d = SettingsStore.Data;
            var state = PanelOffState();
            _panelOffShown = state;
            if (!d.EnhancedSleep || SleepModeDecision.DownloadModeFor(d.DownloadMode) == SleepModeDecision.DownloadModeOff
                || state == PanelOffSetupState.NotOffered) yield break;

            // Set up, or brought up to date, on A or Y (with the action's name on Y); a fact once it is in place.
            bool wanted = PanelOffSetupRules.Wanted(state);
            string? action = !wanted ? null : L10n.Get(state == PanelOffSetupState.NeedsUpdate ? "PanelOffUpdate" : "PanelOffSetUp");
            yield return new()
            {
                Label = L10n.Get("PanelOffRow"), Glyph = "\uE7F4", Indent = true, Fact = !wanted,
                Value = () => L10n.Get(state switch
                {
                    PanelOffSetupState.SetUp => "PanelOffStateSetUp",
                    PanelOffSetupState.NeedsUpdate => "PanelOffStateUpdate",
                    _ => "PanelOffStateNotSetUp",
                }),
                Detail = L10n.Get(state switch
                {
                    PanelOffSetupState.SetUp => "PanelOffRowSetUpDescription",
                    PanelOffSetupState.NeedsUpdate => "PanelOffRowUpdateDescription",
                    _ => "PanelOffRowNotSetUpDescription",
                }),
                Invoke = wanted ? new Action(RunPanelOffSetup) : null,
                ExtraLabel = () => action,
                ExtraAction = wanted ? new Action(RunPanelOffSetup) : null,
            };
            if (PanelOffSetupRules.Usable(state))
                yield return new()
                {
                    Label = L10n.Get("PanelOffRemove"), Glyph = "\uE74D", Indent = true,
                    Detail = L10n.Get("PanelOffRemoveDescription"),
                    Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("PanelOffRemoveQuestion"), L10n.Get("Remove"), RunPanelOffRemoval),
                };
        }

        /// <summary>Download mode was chosen: the screen-off rows come or go with it (only where they are offered).</summary>
        private void DownloadModeChosen()
        {
            if (PanelOffState() != PanelOffSetupState.NotOffered) _dispatcher.TryEnqueue(() => Settings.Rebuild());
        }

        /// <summary>
        /// The screen-off set-up's state changed (raised on any thread): Settings is built again when it shows something
        /// else now. Rows that weren't built since the last change are left alone.
        /// </summary>
        private void OnPanelOffChanged() => _dispatcher.TryEnqueue(() =>
        {
            if (_panelOffShown is not { } shown || shown == PanelOffState()) return;
            Settings.Rebuild();
        });

        /// <summary>The set-up (or its update), one admin prompt; how it went in a toast, as Enhanced sleep's setup says it.</summary>
        private async void RunPanelOffSetup()
        {
            if (PanelOffSetup.Running)
            {
                Host.ShowToast(PanelOffSetup.SetUpMessage(PanelOffSetupResult.AlreadyRunning));
                return;
            }
            Host.ShowToast(L10n.Get("PanelOffApprovePrompt"), NoticeKind.Working);
            PanelOffSetupResult result;
            try { result = await PanelOffSetup.SetUpAsync(); }
            catch (Exception ex)
            {
                DebugLogger.Log("[Sleep] screen-off set-up crashed: " + ex.Message);
                result = PanelOffSetupResult.Failed;
            }
            DebugLogger.Log($"[Sleep] screen-off set-up from Settings: {result}");
            Host.ShowToast(PanelOffSetup.SetUpMessage(result), PanelOffFailed(result) ? NoticeKind.Error : NoticeKind.Info);
        }

        /// <summary>The removal, once confirmed: one admin prompt, how it went in a toast.</summary>
        private async void RunPanelOffRemoval()
        {
            if (PanelOffSetup.Running)
            {
                Host.ShowToast(PanelOffSetup.SetUpMessage(PanelOffSetupResult.AlreadyRunning));
                return;
            }
            Host.ShowToast(L10n.Get("PanelOffRemoveApprovePrompt"), NoticeKind.Working);
            PanelOffSetupResult result;
            try { result = await PanelOffSetup.RemoveAsync(); }
            catch (Exception ex)
            {
                DebugLogger.Log("[Sleep] screen-off removal crashed: " + ex.Message);
                result = PanelOffSetupResult.Failed;
            }
            DebugLogger.Log($"[Sleep] screen-off removal from Settings: {result}");
            Host.ShowToast(PanelOffSetup.RemoveMessage(result), PanelOffFailed(result) ? NoticeKind.Error : NoticeKind.Info);
        }

        /// <summary>Whether a screen-off set-up or removal failed, rather than being done, declined or already running.</summary>
        private static bool PanelOffFailed(PanelOffSetupResult result) => result is PanelOffSetupResult.CouldNotStart or PanelOffSetupResult.Failed;

        /// <summary>
        /// Where the handheld has a gamepad to switch (IControllerPower): how Scarlett switches the controller around sleep
        /// (and reconnects it for a resumed Steam game) (sleep.controllerReconnect). Switching the whole controller needs
        /// nothing; switching only the gamepad needs one admin approval (<see cref="GamepadRestart"/>). A device where that
        /// works differently says so under the row (IControllerPower.RestartNoteKey: a Legion Go has only the gamepad's
        /// switch).
        /// </summary>
        private PadRow[] ControllerReconnectRows()
        {
            var power = Services.Devices.Handheld.Current.ControllerPower;
            if (power == null) return [];
            // Switch controller mode (a Legion Go 2): the controller's own mode, no set-up needed.
            PadRow[] mode = power.OffersModeSwitch ? [ModeSwitchRow()] : [];
            if (power.RestartTasksAvailable != true) return mode;
            if (!power.OffersGamepadOnly)
            {
                // Not offered here (a Legion Go): no choice to show. Where it was set up before, one row takes it away
                // (one admin prompt); until then GamepadRestart's check switches the gamepad on if Windows leaves it off.
                if (!power.RestartTasksInstalled) return mode;
                return
                [
                    .. mode,
                    new() { Label = L10n.Get("GamepadOnlySwitchBack"), Glyph = "\uE7FC",
                        Detail = L10n.Get("GamepadOnlySwitchBackDescription"),
                        Invoke = () => _ = ChangeGamepadRestartAsync(false) },
                ];
            }
            return
            [
                new() { Label = L10n.Get("ControllerReconnect"), Glyph = "\uE7FC",
                    Detail = L10n.Get("ControllerReconnectDescription"),
                    Note = () => Services.Devices.Handheld.Current.ControllerPower?.RestartNoteKey is string note ? L10n.Get(note) : null,
                    Options = new[] { L10n.Get("WholeController"), L10n.Get("GamepadOnly") },
                    Selected = () => Services.Devices.Handheld.Current.ControllerPower?.RestartTasksInstalled == true ? 1 : 0,
                    Choose = i => { if ((i == 1) != (Services.Devices.Handheld.Current.ControllerPower?.RestartTasksInstalled == true)) _ = ChangeGamepadRestartAsync(i == 1); } },
            ];
        }

        /// <summary>
        /// Switch controller mode (experimental, off by default): before a game is frozen for sleep the controller switches
        /// to DirectInput, so the game sees its gamepad leave while it still runs, and back once the game runs again
        /// (IControllerPower.TurnOffForFreeze). Used with Enhanced sleep and Quick Resume's freezing on switch.
        /// </summary>
        private PadRow ModeSwitchRow()
        {
            var d = SettingsStore.Data;
            return new()
            {
                Label = L10n.Get("ControllerModeSwitch"), Glyph = "\uE7FC",
                Detail = L10n.Get("ControllerModeSwitchDescription"),
                // Only for a game frozen for sleep: Quick Resume's freezing on switch is what freezes it.
                Blocked = () => !d.EnhancedSleep ? L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep"))
                    : !d.AutoSuspendOnSwitch ? L10n.Format("UsedWhen0IsOn", L10n.Get("SuspendWhenSwitchingGames")) : null,
                IsOn = () => Services.Devices.Handheld.Current.ControllerPower?.ModeSwitchChosen == true,
                Adjust = _ =>
                {
                    if (Services.Devices.Handheld.Current.ControllerPower is { } power) power.ChooseModeSwitch(!power.ModeSwitchChosen);
                },
            };
        }

        private async Task ChangeGamepadRestartAsync(bool install)
        {
            if (_settingUpGamepadRestart) return;
            _settingUpGamepadRestart = true;
            try
            {
                if (install)
                {
                    switch (await GamepadRestart.SetUpAsync())
                    {
                        case GamepadRestart.SetupResult.Done: Host.ShowToast(L10n.Get("ScarlettNowSwitchesOnlyTheGamepad")); break;
                        case GamepadRestart.SetupResult.NoGamepad: Host.ShowToast(L10n.Get("ScarlettCouldntFindTheBuiltInGamepad"), NoticeKind.Error); break;
                        case GamepadRestart.SetupResult.Failed: Host.ShowToast(L10n.Get("CouldntSetUpTheGamepadRestart"), NoticeKind.Error); break;
                    }
                }
                else if (!await GamepadRestart.RemoveAsync()) Host.ShowToast(L10n.Get("CouldntRemoveTheGamepadRestart"), NoticeKind.Error);
                else if (Services.Devices.Handheld.Current.ControllerPower?.OffersGamepadOnly == false) Host.ShowToast(L10n.Get("BackToWholeController"));
            }
            finally { _settingUpGamepadRestart = false; }
            // Settings' rows built again, so the switch shows what is set up now (it was drawn before the admin prompt),
            // and a Legion's switch-back row goes once it is done.
            Settings.Rebuild();
        }

        /// <summary>Settings → Sleep summary: "Enhanced sleep off", or "Enhanced sleep on · Lights out".</summary>
        private static string SleepSummary()
        {
            var d = SettingsStore.Data;
            return d.EnhancedSleep
                ? L10n.Format("EnhancedSleepOn0", L10n.Get(SleepAnimations.FromId(d.SleepAnimation).NameKey()))
                : L10n.Get("EnhancedSleepOff");
        }

        /// <summary>
        /// One Hibernate choice spelled out: beside its option on the setting's choices page, and on the Hibernate page
        /// of setup and the update screen (FeatureSteps).
        /// </summary>
        internal static UIElement HibernateInfo(string mode) => new TextBlock
        {
            Text = L10n.Get(HibernateWhatKey(mode)), FontSize = TypeRamp.Subtitle, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Palette.Text),
        };

        private static string HibernateWhatKey(string mode) => mode switch
        {
            HibernatePlanner.Standard => "HibernateStandardWhat",
            HibernatePlanner.Adaptive => "HibernateAdaptiveWhat",
            _ => "HibernateOffWhat",
        };

        /// <summary>Beside the Hibernate row itself, under its description: what Standard and Adaptive each do, by name.</summary>
        private static UIElement HibernateChoicesInfo()
        {
            var panel = new StackPanel { Spacing = 12 };
            foreach (var (mode, name) in new[] { (HibernatePlanner.Standard, "HibernateStandard"), (HibernatePlanner.Adaptive, "HibernateAdaptive") })
            {
                var text = new TextBlock { FontSize = TypeRamp.BodyLarge, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Palette.Text) };
                text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L10n.Get(name), FontWeight = TypeRamp.SemiBold });
                text.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
                text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L10n.Get(HibernateWhatKey(mode)) });
                panel.Children.Add(text);
            }
            return panel;
        }

        private string SleepPreviewSwitchLabel() => L10n.Get(_sleepPreviewDownload ? "ShowSleep" : "ShowDownloadMode");

        private void SwitchSleepPreview() => _sleepPreviewDownload = !_sleepPreviewDownload;

        /// <summary>The real sleep screen playing this animation, in the variant chosen with Y, with a line saying which it is.</summary>
        private UIElement SleepPreview(SleepAnimation animation) => new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = L10n.Get(_sleepPreviewDownload ? "PreviewDownloadMode" : "PreviewGoingToSleep"),
                    FontSize = TypeRamp.Body, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Palette.Text),
                },
                SleepScreen.Preview(animation, _sleepPreviewDownload),
            },
        };
    }
}
