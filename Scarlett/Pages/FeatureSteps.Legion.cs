using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // The update screen's pages for the Legion Go line-up (0.2.5), in this order:
    //  1. Scarlett control: offered where Legion Space still has the device (turn on), or where an older Scarlett's
    //     helper is in place (update it). One administrator prompt, the handoff Settings runs, which also gives
    //     Enhanced sleep its permission.
    //  2. The power levels' preset, Lenovo (the default) or ASUS, once Scarlett is in control or about to be.
    //  3. Enhanced sleep, walked through as the setup guide over Settings does it (EnhancedSleepGuide): the approval
    //     where it is still needed, then the first press of the power button, which Windows still sleeps on, ticked
    //     off as each happens. Hibernate follows (WantsHibernate), with Adaptive suggested.
    //  4. (0.2.7, after the sleep pages and the screen-off set-up) Gamepad only: the one-time set-up that lets Scarlett
    //     switch only the gamepad, the only switch there is on a Legion Go, so a game frozen through a sleep gets its
    //     controller back.
    internal sealed partial class FeatureSteps
    {
        /// <summary>A Legion Go, Go 2 or Go S.</summary>
        private static bool IsLegion
        {
            get
            {
                try { return Handheld.Current.Family is HandheldFamily.LegionGo or HandheldFamily.LegionGoS; }
                catch { return false; }
            }
        }

        /// <summary>Where Scarlett was in control when the screen opened (never in the dev preview, to show the whole way).</summary>
        private bool _controlWasOn;
        /// <summary>Scarlett was in control through an older Scarlett's helper when the screen opened.</summary>
        private bool _helperBehind;
        /// <summary>Null until the control page is answered; true once Scarlett is in control from it, false for Not now.</summary>
        private bool? _controlAnswer;
        private bool _controlRunning;
        private readonly List<Button> _controlButtons = new();
        /// <summary>The preset picked on the power levels page, or null.</summary>
        private string? _powerPreset;
        /// <summary>The update screen offers the Enhanced sleep set-up page (Load).</summary>
        private bool _asksLegionSleep;
        /// <summary>Enhanced sleep was on and had the power button when the screen opened: nothing to set up.</summary>
        private bool _legionSleepReady;
        /// <summary>"Turn on and set up" was chosen: Enhanced sleep is on, and the page follows the set-up.</summary>
        private bool _legionSleepStarted;
        private EnhancedSleepGuideViewModel? _sleepGuide;
        private DispatcherQueueTimer? _sleepTimer;
        /// <summary>The dev preview: the screen went off since the page started waiting, and on again (any thread).</summary>
        private volatile bool _previewScreenOff, _previewWoke;
        private Action<bool>? _previewDisplay;
        private StackPanel? _sleepLines;
        private TextBlock? _sleepHelp;
        private Button? _sleepPrimary, _sleepSecondary;

        private void LoadLegion(ScarlettSettingsData settings, bool preview, bool asksLegionSleep)
        {
            StopWatchingLegionSleep();
            _controlWasOn = !preview && PowerService.ScarlettControl;
            try { _helperBehind = !preview && PowerService.HelperNeedsRenewal; }
            catch { _helperBehind = false; }
            _controlAnswer = null;
            _powerPreset = null;
            _asksLegionSleep = asksLegionSleep;
            _legionSleepReady = !preview && settings.EnhancedSleep && SleepButtonOwned();
            _legionSleepStarted = false;
            _sleepGuide = null;
            StopWatchingControllerReconnect();
            _reconnectKnown = false;
            _reconnectShown = false;
            _reconnectReadings = _reconnectWithoutTasks = 0;
        }

        /// <summary>Enhanced sleep has the power button, or has heard it before and takes it as soon as its daemon starts.</summary>
        private static bool SleepButtonOwned()
        {
            try { return PowerButtonService.DaemonState is PowerButtonDaemonState.Trace or PowerButtonDaemonState.Hid || PowerButtonService.SourceSaved; }
            catch { return false; }
        }

        /// <summary>Where Performance control and Power levels are in Settings, for the hints.</summary>
        private static string PerformanceSettingsPlace() => SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get("Performance"));

        // ── Scarlett control ────────────────────────────────────────────

        /// <summary>A Legion Go used as a handheld, where Scarlett can control performance.</summary>
        internal bool LegionControlCanRun(bool livingRoom) => !livingRoom && IsLegion && PowerService.HardwareSupported;

        /// <summary>Legion Space has the device, or Scarlett has it through an older Scarlett's helper. Always in the dev preview.</summary>
        internal bool WantsLegionControl => _preview || !_controlWasOn || _helperBehind;

        /// <summary>
        /// Off: what Scarlett control brings on a Legion Go, and its one approval; Turn on runs the handoff here (its admin
        /// prompt) and goes on once Scarlett has the device. On through an older helper: what the new one brings; Update
        /// now runs the same handoff, which renews it. Anything but done stays here and says why. Not now changes nothing.
        /// </summary>
        private UIElement RenderLegionControl()
        {
            _controlButtons.Clear();
            bool renew = _controlWasOn && _helperBehind;
            StackPanel page;
            if (renew)
            {
                page = Heading(L10n.Get("LegionHelperTitle"), L10n.Get("LegionHelperBody"));
                page.Children.Add(OnboardingPage.Benefit(L10n.Get("LegionHelperFast"), L10n.Get("LegionHelperFastDescription")));
                page.Children.Add(OnboardingPage.Benefit(L10n.Get("PowerButtonLight"), L10n.Get("LegionHelperLightDescription")));
            }
            else
            {
                page = Heading(L10n.Get("LegionControlTitle"), L10n.Get(LegionModel.CurrentIsExperimental ? "LegionControlBody" : "LegionControlSupportedBody"));
                page.Children.Add(OnboardingPage.Benefit(L10n.Get("PowerLevels"), L10n.Get("LegionControlLevelsDescription")));
                page.Children.Add(OnboardingPage.Benefit(L10n.Get("LegionControlFan"), L10n.Get("LegionControlFanDescription")));
            }
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("LegionControlApproval"),
                L10n.Get(renew ? "LegionHelperApprovalDescription" : "LegionControlApprovalDescription")));
            page.Children.Add(OnboardingPage.Text(L10n.Get("SwitchStepApproveHelp"), TypeRamp.Body, OnboardingPage.Muted));

            // Back here after the handoff went through: nothing left to do but go on.
            bool done = !_preview && _controlAnswer == true && PowerService.ScarlettControl && !PowerService.HelperNeedsRenewal;
            var go = done ? _host.AddAction(L10n.Get("Continue"), _host.Next, primary: true)
                : _host.AddAction(L10n.Get(renew ? "UpdateNow" : "EnableScarlettControl"), () => _ = TakeLegionControlAsync(), primary: true);
            var notNow = _host.AddAction(L10n.Get("NotNow"), () =>
            {
                if (_controlRunning) return;
                // Already in control through the older helper: still in control, the power levels page stays.
                _controlAnswer = renew;
                DebugLogger.Log($"{_log} Legion Go: {(renew ? "helper update" : "Scarlett control")}: not now");
                _host.PagesChanged();
                _host.Next();
            });
            _controlButtons.Add(go);
            _controlButtons.Add(notNow);
            SetControlButtonsEnabled(!_controlRunning);
            _host.InitialFocus = go;
            _host.AddBack();
            _host.SetHint(_controlRunning ? L10n.Get("WaitingForWindowsApproval")
                : L10n.Format("LegionControlLater", SettingsPlaces.Path(PerformanceSettingsPlace(), L10n.Get("PerformanceControl"))));
            return OnboardingPage.Split(page, ShellPreview.GameMenu(GameMenuSurface.MenuTabs));
        }

        private void SetControlButtonsEnabled(bool enabled)
        {
            foreach (var button in _controlButtons) button.IsEnabled = enabled;
        }

        /// <summary>Hand the device to Scarlett (or renew its helper) as Settings' Performance control does, then go on.</summary>
        private async Task TakeLegionControlAsync()
        {
            if (_controlRunning) return;
            _controlRunning = true;
            SetControlButtonsEnabled(false);
            try
            {
                if (_preview)
                {
                    // Only ever seen by a developer: never an admin prompt or a handoff from a preview.
                    DebugLogger.Log($"{_log} dev preview: would hand the Legion Go to Scarlett");
                    _controlAnswer = true;
                    _host.Next();
                    return;
                }
                _host.SetHint(L10n.Get("WaitingForWindowsApproval"));
                DebugLogger.Log($"{_log} Legion Go: handing control to Scarlett{(_controlWasOn ? " again, to renew the helper" : "")}");
                if (await PowerService.SwitchBlockedByAsync(null) is { } blocking)
                {
                    if (_host.IsOnScreen(LegionControlId)) _host.SetHint(L10n.Format("CloseAppToSwitchDeviceControl", blocking));
                    return;
                }
                bool done = await PowerService.SwitchControlAsync(null);
                DebugLogger.Log($"{_log} Legion Go: handoff {(done ? "done" : "not done")}");
                if (done)
                {
                    _controlAnswer = true;
                    // The handoff also gives Enhanced sleep its permission: read where it stands again.
                    _access = null;
                    _host.PagesChanged();
                    if (_host.IsOnScreen(LegionControlId)) _host.Next();
                }
                else if (_host.IsOnScreen(LegionControlId)) _host.SetHint(L10n.Get("DeviceControlStayedAsItWas"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} Legion Go: handoff failed: {ex.Message}");
                if (_host.IsOnScreen(LegionControlId)) _host.SetHint(L10n.Get("CouldntChangeDeviceControlChooseAgain"));
            }
            finally
            {
                _controlRunning = false;
                SetControlButtonsEnabled(true);
            }
        }

        // ── Power levels ────────────────────────────────────────────────

        /// <summary>As the control page, on a device with power levels of its own.</summary>
        internal bool LegionPowerLevelsCanRun(bool livingRoom) => LegionControlCanRun(livingRoom) && Handheld.Current.PowerLevels != null;

        /// <summary>
        /// Scarlett is in control, or will be: counted from the start while the control page's suggested answer is to
        /// turn it on, so the page count doesn't grow; Not now there takes it out.
        /// </summary>
        internal bool WantsLegionPowerLevels => _preview || _controlWasOn || _controlAnswer != false;

        /// <summary>
        /// Lenovo (recommended, the watts of Lenovo's own modes) or ASUS (the ROG Ally's watts), each level's watts shown on the right
        /// as the choices are browsed. Starts on the preset in use, which is Lenovo's unless it was changed.
        /// </summary>
        private UIElement RenderLegionPowerLevels()
        {
            var levels = Handheld.Current.PowerLevels;
            var page = Heading(L10n.Get("LegionPowerLevelsTitle"), L10n.Get(LegionModel.CurrentIsExperimental ? "LegionPowerLevelsBody" : "LegionPowerLevelsSupportedBody"));
            var preview = new Border
            {
                Padding = new Thickness(28), CornerRadius = Shape.CornerXL, VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = OnboardingPage.Outline, BorderThickness = new Thickness(1),
            };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            string[] presets = levels?.Presets ?? LegionPowerLevelRules.Presets;
            int previewed = -1;
            void ShowPreview(string preset, int index)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                preview.Child = PowerLevelsPreview(levels, preset);
            }

            foreach (var preset in presets)
            {
                int index = browse.Count;
                bool lenovo = preset == LegionPowerLevelRules.Lenovo;
                string name = L10n.Get(levels?.PresetKey(preset) ?? (lenovo ? "PowerLevelsLenovo" : "PowerLevelsAsus"));
                var button = _host.Choice(name, L10n.Get(lenovo ? "LegionPowerLevelsLenovoChoice" : "LegionPowerLevelsAsusChoice"), false, () =>
                {
                    _powerPreset = preset;
                    DebugLogger.Log($"{_log} Legion Go power levels: {preset}");
                    _host.Next();
                }, lenovo ? L10n.Get("Recommended") : null);
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(preset, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);
            string first = _powerPreset ?? levels?.Preset ?? LegionPowerLevelRules.Lenovo;
            int start = Math.Max(0, Array.IndexOf(presets, first));
            _host.InitialFocus = browse[start].Button;
            ShowPreview(presets[start], start);
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   "
                + L10n.Format("LegionPowerLevelsLater", SettingsPlaces.Path(PerformanceSettingsPlace(), L10n.Get("PowerLevels"))));
            return OnboardingPage.Split(page, preview);
        }

        /// <summary>Silent, Performance and Turbo with the watts <paramref name="preset"/> gives them, and what that runs as.</summary>
        private static UIElement PowerLevelsPreview(IPowerLevels? levels, string preset)
        {
            IReadOnlyList<int> watts;
            try { watts = levels?.PresetWatts(preset) ?? LegionPowerLevelRules.PresetWatts(preset, null); }
            catch { watts = LegionPowerLevelRules.PresetWatts(preset, null); }
            var column = new StackPanel { Spacing = 14 };
            for (int i = 0; i < LegionPowerLevelRules.Levels.Length && i < watts.Count; i++)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(OnboardingPage.Text(L10n.Get(LevelWatts.NameKey(LegionPowerLevelRules.Levels[i])), TypeRamp.Subtitle, strong: true));
                var value = OnboardingPage.Text($"{watts[i]} W", TypeRamp.Subtitle);
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                column.Children.Add(row);
            }
            column.Children.Add(OnboardingPage.Text(L10n.Get("LegionPowerLevelsPreview"),
                TypeRamp.Body, OnboardingPage.Muted));
            return column;
        }

        /// <summary>As the Power levels row in Settings does it; the preset in use chosen again keeps any watts set apart.</summary>
        private void ApplyLegionPowerLevels()
        {
            if (_powerPreset is not { } preset || Handheld.Current.PowerLevels is not { } levels) return;
            if (_preview) { DebugLogger.Log($"{_log} dev preview: power levels left as they were ({preset} picked)"); return; }
            if (levels.Preset == preset) return;
            levels.SetPreset(preset);
            HostEvents.SettingChanged(nameof(ScarlettSettingsData.PowerLevelPreset));
        }

        // ── Enhanced sleep, walked through ──────────────────────────────

        /// <summary>A Legion Go where Enhanced sleep can work (a handheld).</summary>
        internal bool LegionSleepCanRun(bool livingRoom) => IsLegion && SleepCanRun(livingRoom);

        /// <summary>Enhanced sleep isn't on and following the power button yet. Always in the dev preview.</summary>
        internal bool WantsLegionSleep => _preview || !_legionSleepReady;

        /// <summary>Hibernate's suggestion is Adaptive: the page follows the Legion Go's Enhanced sleep set-up.</summary>
        private bool AdaptiveSuggested => !_setup && _asksLegionSleep && WantsLegionSleep;

        /// <summary>
        /// What Enhanced sleep does, and the set-up's lines (approve the prompt where it is needed, sign out where Windows
        /// needs it, press the power button once, ready). Turn on and set up turns it on at once and starts the set-up;
        /// the lines tick off as each step happens (read about once a second). Continue goes on whenever: Enhanced sleep
        /// stays on and takes the button after its first press. Not now leaves it off.
        /// </summary>
        private UIElement RenderLegionSleep()
        {
            _sleepGuide ??= new EnhancedSleepGuideViewModel(_ => false);
            var page = Heading(L10n.Get("SetUpEnhancedSleep"), L10n.Get("LegionSleepBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateSleepSuspend"), L10n.Get("UpdateSleepSuspendDescription")));
            _sleepLines = new StackPanel { Spacing = 12, Margin = new Thickness(0, 10, 0, 0) };
            _sleepHelp = new TextBlock
            {
                FontSize = TypeRamp.Body, Foreground = OnboardingPage.Muted, TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 20,
            };
            page.Children.Add(_sleepLines);
            page.Children.Add(_sleepHelp);
            if (Handheld.Current.PowerButton?.NoteKey is string note) page.Children.Add(OnboardingPage.Text(L10n.Get(note), TypeRamp.Body, OnboardingPage.Muted));

            _sleepPrimary = _host.AddAction("", SleepPrimary, primary: true);
            _sleepSecondary = _host.AddAction(L10n.Get("NotNow"), () =>
            {
                // Off again if this page turned it on; left on if it was on before (only the set-up waits).
                DebugLogger.Log($"{_log} Legion Go Enhanced sleep: not now{(_legionSleepStarted && !_sleepWasOn ? " (turned off again)" : "")}");
                _sleepAnswer = false;
                _enhancedSleep = _sleepWasOn;
                if (_legionSleepStarted && !_preview) SaveEnhancedSleep();
                _legionSleepStarted = false;
                StopWatchingLegionSleep();
                _host.PagesChanged();
                _host.Next();
            });
            _host.InitialFocus = _sleepPrimary;
            _host.AddBack();
            _host.SetHint(L10n.Format("UpdateSleepLater", SleepSettingsPlace()));
            if (_legionSleepStarted) WatchLegionSleep();
            else ReadLegionSleep();
            DrawLegionSleep();
            return OnboardingPage.Split(page, ShellPreview.Device(SleepScreen.Preview(_sleepAnimation)));
        }

        /// <summary>A: start, try the approval again, or go on.</summary>
        private void SleepPrimary()
        {
            if (!_legionSleepStarted) { _ = StartLegionSleepAsync(); return; }
            if (_sleepGuide?.View.A == EnhancedSleepGuideA.RunSetup) { _ = RunLegionSleepSetupAsync(); return; }
            DebugLogger.Log($"{_log} Legion Go Enhanced sleep: continue ({(_sleepGuide?.View.Complete == true ? "set up" : "the first press still to come")})");
            _host.Next();
        }

        /// <summary>Turn Enhanced sleep on now, as its switch in Settings does, wait for the daemon's word, and set up what it needs.</summary>
        private async Task StartLegionSleepAsync()
        {
            if (_legionSleepStarted) return;
            _legionSleepStarted = true;
            _sleepAnswer = true;
            _enhancedSleep = true;
            DebugLogger.Log($"{_log} Legion Go Enhanced sleep: turn on and set up");
            if (_preview)
            {
                // Only ever seen by a developer: the page as it looks waiting for the first press, nothing turned on. Any
                // sleep and wake of the device (the real Scarlett's, or Windows') stands in for the press (ReadLegionSleep).
                _sleepGuide?.Update(PowerButtonAccessState.Ready, PowerButtonDaemonState.Listening, setupRunning: false);
                DrawLegionSleep();
                WatchLegionSleep();
                return;
            }
            // On at once (not in Apply): the daemon has to run to hear the first press while this page waits for it.
            SaveEnhancedSleep();
            Hibernation.Apply();
            WatchLegionSleep();
            try
            {
                for (int i = 0; i < EnhancedSleepGuide.DaemonAnswerTries && PowerButtonService.DaemonState == PowerButtonDaemonState.Unknown; i++)
                {
                    await Task.Delay(EnhancedSleepGuide.DaemonAnswerStepMs);
                    if (!_legionSleepStarted) return;
                }
                var state = PowerButtonAccessService.State;
                DebugLogger.Log($"{_log} Legion Go Enhanced sleep on: the daemon says {PowerButtonService.DaemonState}, access {state}");
                ReadLegionSleep();
                DrawLegionSleep();
                if (state == PowerButtonAccessState.NeedsSetup) await RunLegionSleepSetupAsync();
            }
            catch (Exception ex) { DebugLogger.Log($"{_log} Legion Go Enhanced sleep: after turning on: {ex.Message}"); }
        }

        /// <summary>Enhanced sleep's one-time setup (its administrator prompt), followed on the page's lines.</summary>
        private async Task RunLegionSleepSetupAsync()
        {
            if (_sleepGuide == null || _approvalRunning) return;
            _approvalRunning = true;
            try
            {
                _sleepGuide.SetupStarted();
                DrawLegionSleep();
                DebugLogger.Log($"{_log} Legion Go Enhanced sleep setup: asking for admin");
                if (await PowerButtonAccessService.SetupAsync(announce: false) is not { } outcome) return;
                DebugLogger.Log($"{_log} Legion Go Enhanced sleep setup: {outcome.Result}, now {outcome.State}");
                _access = outcome.State;
                _sleepGuide.SetupFinished(outcome.Result, outcome.State);
                DrawLegionSleep();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} Legion Go Enhanced sleep setup crashed: {ex.Message}");
                if (_host.IsOnScreen(LegionSleepId)) _host.SetHint(L10n.Get("EnhancedSleepSetupFailed"));
            }
            finally { _approvalRunning = false; }
        }

        /// <summary>Read where the set-up stands about once a second while the page is on screen.</summary>
        private void WatchLegionSleep()
        {
            if (_sleepTimer == null)
            {
                _sleepTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
                // As the guide over Settings: often enough to tick a step soon after it happens, not every frame.
                _sleepTimer.Interval = TimeSpan.FromSeconds(1);
                _sleepTimer.Tick += (_, _) =>
                {
                    if (!_host.IsOnScreen(LegionSleepId)) { StopWatchingLegionSleep(); return; }
                    bool wasComplete = _sleepGuide?.View.Complete == true;
                    if (!ReadLegionSleep()) return;
                    DrawLegionSleep();
                    if (!wasComplete && _sleepGuide?.View.Complete == true)
                    {
                        DebugLogger.Log($"{_log} Legion Go Enhanced sleep: now handles the power button");
                        UiSound.Play(ElementSoundKind.Invoke);
                    }
                };
            }
            if (_preview && _previewDisplay == null)
            {
                // The preview hears no power button: the screen going off and on again (any sleep of the device, the
                // real Scarlett's or Windows') stands in for the first press.
                _previewScreenOff = _previewWoke = false;
                _previewDisplay = on =>
                {
                    if (!on) _previewScreenOff = true;
                    else if (_previewScreenOff) _previewWoke = true;
                };
                OverlayService.DisplayChanged += _previewDisplay;
            }
            if (!_sleepTimer.IsRunning) _sleepTimer.Start();
        }

        /// <summary>Stop reading (the page went, or the screen did).</summary>
        internal void StopWatchingLegionSleep()
        {
            _sleepTimer?.Stop();
            if (_previewDisplay != null) OverlayService.DisplayChanged -= _previewDisplay;
            _previewDisplay = null;
        }

        /// <summary>A fresh reading for the lines; true when what they show changed. Before the start, as things stand now.</summary>
        private bool ReadLegionSleep()
        {
            if (_sleepGuide == null) return false;
            if (_preview)
            {
                if (!_legionSleepStarted) return _sleepGuide.Update(PowerButtonAccessState.NeedsSetup, PowerButtonDaemonState.Unknown, false);
                if (!_previewWoke || _sleepGuide.View.Complete) return false;
                DebugLogger.Log($"{_log} dev preview: the screen went off and on again; counted as the first press");
                return _sleepGuide.Update(PowerButtonAccessState.Ready, PowerButtonDaemonState.Trace, false);
            }
            try
            {
                return _sleepGuide.Update(PowerButtonAccessService.State, PowerButtonService.DaemonState, PowerButtonAccessService.SetupRunning);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} couldn't read where Enhanced sleep's set-up stands: {ex.Message}");
                return false;
            }
        }

        /// <summary>The lines, the help under them and the buttons' words, as things stand.</summary>
        private void DrawLegionSleep()
        {
            if (_sleepGuide == null || _sleepLines == null || _sleepHelp == null || !_host.IsOnScreen(LegionSleepId)) return;
            var view = _sleepGuide.View;
            _sleepLines.Children.Clear();
            foreach (var line in view.Lines)
            {
                // Before the start nothing is under way: what is still to do shows as waiting, not spinning.
                var shown = !_legionSleepStarted && line.Status is EnhancedSleepStepStatus.Current or EnhancedSleepStepStatus.Failed
                    ? line with { Status = EnhancedSleepStepStatus.Waiting } : line;
                _sleepLines.Children.Add(EnhancedSleepGuideCard.Line(shown));
            }
            var focus = view.Focus;
            _sleepHelp.Text = !_legionSleepStarted ? L10n.Get("LegionSleepBefore")
                : focus.Step == EnhancedSleepGuideStep.PressButton && !view.ButtonFailed && focus.Status == EnhancedSleepStepStatus.Current
                    ? L10n.Get("LegionSleepPressNow")
                    : EnhancedSleepGuideCard.Help(focus, view);
            _sleepHelp.Foreground = _legionSleepStarted && focus.Status == EnhancedSleepStepStatus.Failed
                ? new SolidColorBrush(Palette.DangerText) : OnboardingPage.Muted;
            if (_sleepPrimary != null)
                _sleepPrimary.Content = !_legionSleepStarted ? L10n.Get(_sleepWasOn ? "SetUpNow" : "EnhancedSleepCompatTurnOnAndSetUp")
                    : view.A == EnhancedSleepGuideA.RunSetup ? L10n.Get("Retry")
                    : L10n.Get("Continue");
            if (_sleepSecondary != null) _sleepSecondary.Visibility = view.Complete && _legionSleepStarted ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>The answer, saved as the Enhanced sleep row does it (already on if the set-up started); never from the dev preview.</summary>
        private void ApplyLegionSleep()
        {
            if (_preview) DebugLogger.Log($"{_log} dev preview: Enhanced sleep left as it was");
            else SaveEnhancedSleep();
        }

        // ── Gamepad only (0.2.7) ────────────────────────────────────────

        private bool _reconnectRunning;
        /// <summary>The gamepad tasks' state has settled since the screen opened (ControllerReconnectSetupRules.Known).</summary>
        private bool _reconnectKnown;
        /// <summary>The page was put on screen since the screen opened.</summary>
        private bool _reconnectShown;
        /// <summary>Readings taken since the screen opened, and readings in a row with the gamepad found and no tasks.</summary>
        private int _reconnectReadings, _reconnectWithoutTasks;
        /// <summary>Whether the page was wanted at the last reading, so the pages are counted again only when that changes.</summary>
        private bool _reconnectWanted;
        private DispatcherQueueTimer? _reconnectTimer;

        /// <summary>A Legion Go used as a handheld, with a controller Scarlett can switch.</summary>
        internal bool LegionControllerReconnectCanRun(bool livingRoom)
        {
            try
            {
                var power = Handheld.Current.ControllerPower;
                return ControllerReconnectSetupRules.CanRun(IsLegion, livingRoom, power != null, power?.OffersGamepadOnly == true);
            }
            catch { return false; }
        }

        /// <summary>
        /// The tasks can be set up here and aren't, once that is known (<see cref="WatchControllerReconnect"/>). Always in
        /// the dev preview.
        /// </summary>
        internal bool WantsLegionControllerReconnect
        {
            get
            {
                var (available, installed) = ReconnectTasks();
                bool offered;
                try { offered = Handheld.Current.ControllerPower?.OffersGamepadOnly == true; }
                catch { offered = false; }
                return ControllerReconnectSetupRules.AskOnUpdate(IsLegion, _host.LivingRoom, available, installed, _reconnectKnown, _preview, offered);
            }
        }

        /// <summary>
        /// The update screen may record the page as offered (ControllerReconnectSetupRules.SeenWhenDone): always off a
        /// Legion Go; on one, only once the tasks' state was read here with the device used as a handheld, and the page
        /// was shown if it was wanted.
        /// </summary>
        internal bool LegionControllerReconnectSettled
        {
            get
            {
                try { return ControllerReconnectSetupRules.SeenWhenDone(IsLegion, _host.LivingRoom, _reconnectKnown, WantsLegionControllerReconnect, _reconnectShown); }
                catch { return true; }
            }
        }

        /// <summary>Where the gamepad tasks stand as far as is known now (both false while the check at start is still running).</summary>
        private (bool Available, bool Installed) ReconnectTasks()
        {
            try
            {
                var power = Handheld.Current.ControllerPower;
                return (power?.RestartTasksAvailable == true, power?.RestartTasksInstalled == true);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} couldn't tell where the gamepad set-up stands: {ex.Message}");
                return (false, false);
            }
        }

        /// <summary>
        /// The tasks are looked for in the background at start (GamepadRestart.Init), and nothing says when that is done:
        /// read their state twice a second for a short while, and count the pages again whenever the answer changes, so
        /// the page comes once the state is known. Only on a Legion Go, never in setup or the dev preview (which always
        /// has the page). Call on the UI thread when the screen opens.
        /// </summary>
        private void WatchControllerReconnect()
        {
            StopWatchingControllerReconnect();
            if (_setup || _preview || !IsLegion || !LegionControllerReconnectCanRun(_host.LivingRoom)) return;
            var ui = DispatcherQueue.GetForCurrentThread();
            if (ui == null) return;
            _reconnectReadings = _reconnectWithoutTasks = 0;
            _reconnectWanted = WantsLegionControllerReconnect;
            _reconnectTimer = ui.CreateTimer();
            _reconnectTimer.Interval = TimeSpan.FromMilliseconds(ControllerReconnectSetupRules.ReadIntervalMs);
            _reconnectTimer.Tick += (_, _) => ReadControllerReconnect();
            _reconnectTimer.Start();
        }

        private void StopWatchingControllerReconnect()
        {
            _reconnectTimer?.Stop();
            _reconnectTimer = null;
        }

        private void ReadControllerReconnect()
        {
            var (available, installed) = ReconnectTasks();
            _reconnectReadings++;
            _reconnectWithoutTasks = available && !installed ? _reconnectWithoutTasks + 1 : 0;
            if (ControllerReconnectSetupRules.Known(installed, _reconnectWithoutTasks)) _reconnectKnown = true;
            bool wanted = WantsLegionControllerReconnect;
            if (wanted != _reconnectWanted)
            {
                _reconnectWanted = wanted;
                DebugLogger.Log($"{_log} Legion Go gamepad set-up: {(wanted ? "not set up, page offered" : "page not wanted")}");
                _host.PagesChanged();
            }
            if (ControllerReconnectSetupRules.StopReading(installed, _reconnectReadings)) StopWatchingControllerReconnect();
        }

        /// <summary>Where the setting is, for the hints: Settings → Sleep → Controller reconnect after sleep.</summary>
        private static string ControllerReconnectPlace() => SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get("Sleep"), L10n.Get("ControllerReconnect"));

        /// <summary>
        /// What goes wrong after a sleep, what Scarlett does about it, what it leaves alone, and the one approval. Set up
        /// now runs the set-up here (its admin prompt); done goes on to the next page, anything else stays and says why.
        /// Not now leaves the controller as it is.
        /// </summary>
        private UIElement RenderLegionControllerReconnect()
        {
            _reconnectShown = true;
            var page = Heading(L10n.Get("LegionReconnectTitle"), L10n.Get("LegionReconnectBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("LegionReconnectWhat"), L10n.Get("LegionReconnectWhatDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("PanelOffApproval"), L10n.Get("PanelOffApprovalDescription")));
            if (LegionModel.CurrentIsExperimental)
                page.Children.Add(OnboardingPage.Text(L10n.Get("LegionReconnectExperimental"), TypeRamp.Body, OnboardingPage.Muted));

            var setUp = _host.AddAction(L10n.Get("SetUpNow"), () => _ = SetUpControllerReconnectAsync(), primary: true);
            _host.AddAction(L10n.Get("NotNow"), () =>
            {
                if (_reconnectRunning) return;
                DebugLogger.Log($"{_log} Legion Go gamepad set-up: not now");
                _host.Next();
            });
            _host.InitialFocus = setUp;
            _host.AddBack();
            _host.SetHint(_reconnectRunning ? L10n.Get("LegionReconnectApprovePrompt")
                : L10n.Format("LegionReconnectLater", ControllerReconnectPlace(), L10n.Get("GamepadOnly")));
            return OnboardingPage.Split(page, ShellPreview.QuickResumeRow(suspended: true));
        }

        private async Task SetUpControllerReconnectAsync()
        {
            if (_reconnectRunning) return;
            _reconnectRunning = true;
            try
            {
                if (_preview)
                {
                    // Only ever seen by a developer: never an admin prompt from a preview.
                    DebugLogger.Log($"{_log} dev preview: would ask for admin to set up the gamepad tasks");
                    _host.Next();
                    return;
                }
                _host.SetHint(L10n.Get("LegionReconnectApprovePrompt"));
                DebugLogger.Log($"{_log} Legion Go gamepad set-up: asking for admin");
                var result = await GamepadRestart.SetUpAsync();
                DebugLogger.Log($"{_log} Legion Go gamepad set-up: {result}");
                if (!_host.IsOnScreen(LegionControllerReconnectId)) return;
                switch (result)
                {
                    case GamepadRestart.SetupResult.Done: _host.Next(); break;
                    case GamepadRestart.SetupResult.Declined:
                        _host.SetHint(L10n.Format("LegionReconnectDeclined", ControllerReconnectPlace(), L10n.Get("GamepadOnly"))); break;
                    case GamepadRestart.SetupResult.NoGamepad: _host.SetHint(L10n.Get("LegionReconnectNoGamepad")); break;
                    default: _host.SetHint(L10n.Get("CouldntSetUpTheGamepadRestart")); break;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} Legion Go gamepad set-up crashed: {ex.Message}");
                if (_host.IsOnScreen(LegionControllerReconnectId)) _host.SetHint(L10n.Get("CouldntSetUpTheGamepadRestart"));
            }
            finally { _reconnectRunning = false; }
        }
    }
}
