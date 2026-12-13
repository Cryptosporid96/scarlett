using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // The pages for features that need a choice, shown by two screens: the "Scarlett updated" screen (UpdatePage) to
    // people who had Scarlett before the feature, and first-run setup (OnboardingPage) to everyone else. Each screen
    // hosts them through IFeatureStepHost and keeps its own FeatureSteps for the answers.
    //
    // The update screen shows only what is new: which steps it offers is UpdateFlow.Offered's call, by each step's
    // screen in FeatureStepIds.Introduced (no WinUI there, so the tests hold it to the rule).
    //
    // To add a step for a future release, add a Step to Catalogue below, in the order the update screen should show it
    // (before Discord, which always ends it):
    //  - a new Id that is never reused or renamed (it is saved in SeenUpdateSteps once offered);
    //  - its entry in FeatureStepIds.Introduced: the release it comes in (the update screen's dev preview goes by it),
    //    and its screen. StepScreen.Update when it is news to people updating: offered once per install, also to
    //    someone who skipped the release it came in. StepScreen.SetupOnly when it isn't (0.2.0's steps, whose update
    //    screen has been and gone): never on the update screen, whatever was seen. StepScreen.EveryUpdate is the
    //    Discord invitation's alone;
    //  - AppliesHere: whether the feature exists on this device, asked once when the update screen opens;
    //  - Wanted: whether the page still belongs in the update screen given the earlier answers (usually always);
    //  - Render: the page, built from the host's helpers, with the answer kept in a field filled from settings in Load;
    //    Heading adds "New in this update" after an update, and _setup picks setup's wording where it differs;
    //  - Apply: saves that answer. It runs only after the last page, so going Back or closing Scarlett changes nothing.
    // A fresh install marks every step as seen, so a step only the update screen has is never asked of someone who
    // installs that version or a later one. Give it a place in first-run setup too, unless it only matters to those
    // updating: a page in SetupFlow.Step and SetupFlow.Order (with a fact only if the page depends on the device or an
    // answer, one that stays true while the page might still come, so the page count never grows), filled in
    // OnboardingPage.FactsFor and mapped to the Id in OnboardingPage.FeatureId. Features that need no decision belong in
    // the changelog only: its notes are the update screen's first page.

    /// <summary>What a screen gives the feature pages: its buttons, hint, Back and Next, and how it shows previews.</summary>
    internal interface IFeatureStepHost
    {
        /// <summary>The answers are for a living-room PC (in setup, the device chosen there, not saved yet).</summary>
        bool LivingRoom { get; }
        /// <summary>Scarlett controls performance, which some holds need. Setup says yes until its Device control page is answered.</summary>
        bool ScarlettControl { get; }
        /// <summary>The page on screen is the last one, so its button finishes.</summary>
        bool OnLastPage { get; }
        Control? InitialFocus { set; }
        /// <summary>A list whose preview follows the selection; Up and Down move through it, A picks the selected one.</summary>
        List<(Button Button, Action ShowPreview)> Browse { get; }
        int BrowseFocus { set; }
        Button AddAction(string label, Action action, bool primary = false);
        void AddBack();
        Button MakeButton(object content, Action action, bool primary = false);
        /// <summary><paramref name="badge"/>: a word beside the name ("Recommended").</summary>
        Button Choice(string label, string? description, bool selected, Action action, string? badge = null);
        void SetHint(string text);
        void Next();
        /// <summary>Left and Right on <paramref name="button"/> step its value (A steps it forward).</summary>
        void AddCycle(Button button, Action<int> cycle);
        /// <summary>Runs <paramref name="show"/> once the selection has rested for a moment (see UpdatePage.ShowPreviewSoon).</summary>
        void ShowPreviewSoon(Action show);
        /// <summary>The step with this id is on screen.</summary>
        bool IsOnScreen(string id);
        /// <summary>A step may have come or gone (the emulator search finished): count the pages again.</summary>
        void PagesChanged();
    }

    internal sealed partial class FeatureSteps
    {
        internal sealed record Step(
            string Id,
            Func<FeatureSteps, bool> AppliesHere,
            Func<FeatureSteps, bool> Wanted,
            Func<FeatureSteps, UIElement> Render,
            Action<FeatureSteps> Apply);

        internal const string EnhancedSleepId = FeatureStepIds.EnhancedSleep, SleepAnimationId = FeatureStepIds.SleepAnimation,
            HoldShortcutsId = FeatureStepIds.HoldShortcuts, EmulatedGamesId = FeatureStepIds.EmulatedGames,
            SettingsLayoutId = FeatureStepIds.SettingsLayout, DiscordId = FeatureStepIds.Discord, HibernateId = FeatureStepIds.Hibernate,
            EnhancedSleepCompatId = FeatureStepIds.EnhancedSleepCompat, AchievementPopupsId = FeatureStepIds.AchievementPopups,
            ColorsId = FeatureStepIds.Colors, QuickAccessId = FeatureStepIds.QuickAccess, PanelOffId = FeatureStepIds.PanelOff,
            LegionControlId = FeatureStepIds.LegionControl, LegionPowerLevelsId = FeatureStepIds.LegionPowerLevels,
            LegionSleepId = FeatureStepIds.LegionEnhancedSleep, LegionControllerReconnectId = FeatureStepIds.LegionControllerReconnect;

        internal static readonly Step[] Catalogue =
        {
            // 0.2.0: first-run setup only from 0.2.1 on (FeatureStepIds.Introduced).
            new(EnhancedSleepId, steps => steps.SleepCanRun(steps._host.LivingRoom), _ => true,
                steps => steps.RenderEnhancedSleep(), steps => steps.ApplyEnhancedSleep()),
            new(HoldShortcutsId, steps => steps.HoldSlots().Length > 0, _ => true,
                steps => steps.RenderHoldShortcuts(), steps => steps.ApplyHoldShortcuts()),
            // The Library's Emulated section is on every device. Left out once the search finds no emulator and no game.
            new(EmulatedGamesId, _ => true, steps => steps.WantsEmulatedGames,
                steps => steps.RenderEmulatedGames(), steps =>
                {
                    steps.OpenEmulatedGames = steps._findEmulated;
                    steps.GetLaunchBox = steps._setup && steps._launchBox;
                }),
            // The tile layout for Settings, or the sidebar; in setup simply the choice between the two.
            new(SettingsLayoutId, _ => true, _ => true, steps => steps.RenderSettingsLayout(), steps => steps.ApplySettingsLayout()),
            // 0.2.2: the accent and highlight colors, the update screen's first page after the notes (in setup, right
            // after the device pages: SetupFlow), so the pages after it already show the colors chosen. Every device.
            // Shown everywhere as they are chosen, saved in Apply; PutBackColors undoes the showing if the screen goes
            // away unfinished.
            new(ColorsId, _ => true, _ => true, steps => steps.RenderColors(), steps => steps.ApplyColors()),
            // 0.2.5, the Legion Go line-up (FeatureSteps.Legion.cs), in this order: Scarlett control, offered where Legion
            // Space still has the device or an older Scarlett's helper is in place; then the power levels' preset, once
            // Scarlett is in control or about to be. Update screen only: first-run setup has its Device control page.
            new(LegionControlId, steps => steps.LegionControlCanRun(steps._host.LivingRoom), steps => steps.WantsLegionControl,
                steps => steps.RenderLegionControl(), _ => { }),
            new(LegionPowerLevelsId, steps => steps.LegionPowerLevelsCanRun(steps._host.LivingRoom), steps => steps.WantsLegionPowerLevels,
                steps => steps.RenderLegionPowerLevels(), steps => steps.ApplyLegionPowerLevels()),
            // 0.2.1: the Enhanced sleep compatibility update, on the Allys without an Xbox button (the ROG Ally and Ally
            // X), whose power button 0.2.0's Enhanced sleep left doing nothing. Update screen only: setup's Enhanced sleep
            // page says the same. Shown whether Enhanced sleep is on or off (those who turned it off should hear that it
            // works now), with its one administrator approval, which runs on A, not in Apply.
            // It replaces the "enhanced-sleep-approval" page of 0.2.1's test builds (FeatureStepIds.EnhancedSleepApproval).
            new(EnhancedSleepCompatId, steps => steps.SleepCompatCanRun(steps._host.LivingRoom), _ => true,
                steps => steps.RenderSleepCompat(), steps => steps.ApplySleepCompat()),
            // 0.2.5: Enhanced sleep on the Legion Go line-up, walked through to the first press of the power button
            // (FeatureSteps.Legion.cs). Update screen only, where it isn't on and following the button already: setup has
            // its own Enhanced sleep page. Hibernate follows it (StepScreen.AfterSleepCompat, WantsHibernate).
            new(LegionSleepId, steps => steps.LegionSleepCanRun(steps._host.LivingRoom), steps => steps.WantsLegionSleep,
                steps => steps.RenderLegionSleep(), steps => steps.ApplyLegionSleep()),
            // 0.2.0's sleep animation and Hibernate pages (in setup, after Enhanced sleep: SetupFlow). On the update screen
            // only right after the compatibility page, when it turns Enhanced sleep on for someone who didn't have it on
            // (StepScreen.AfterSleepCompat, WantsSleepAnimation): the animation first, then Hibernate, where the PC can hibernate.
            new(SleepAnimationId, steps => steps.SleepCanRun(steps._host.LivingRoom), steps => steps.WantsSleepAnimation,
                steps => steps.RenderSleepAnimation(), steps => steps.ApplySleepAnimation()),
            new(HibernateId, steps => steps.HibernateCanRun(steps._host.LivingRoom), steps => steps.WantsHibernate,
                steps => steps.RenderHibernate(), steps => steps.ApplyHibernate()),
            // 0.2.5: download mode can switch the screen off, after a one-time set-up with an admin prompt. Update screen
            // only, for people who already use download mode where the set-up is missing or out of date
            // (PanelOffSetupRules.AskOnUpdate); in setup it rides along with Enhanced sleep's own prompt. The state is
            // read in the background, so the page comes or goes once it is known (WatchPanelOff). The set-up runs on
            // A, not in Apply.
            new(PanelOffId, steps => steps.SleepCanRun(steps._host.LivingRoom), steps => steps.WantsPanelOff,
                steps => steps.RenderPanelOff(), _ => { }),
            // 0.2.8: on the Legion Go line-up only switching the gamepad (Gamepad only, one admin prompt) brings the
            // controller back to a game frozen through a sleep (FeatureSteps.Legion.cs). After the sleep pages, as it is
            // about what happens after a sleep. Update screen only, where it isn't set up yet: first-run setup leaves it to
            // Settings. The tasks' state is read in the background, so the page comes once it is known
            // (WatchControllerReconnect). The set-up runs on A, not in Apply.
            new(LegionControllerReconnectId, steps => steps.LegionControllerReconnectCanRun(steps._host.LivingRoom),
                steps => steps.WantsLegionControllerReconnect, steps => steps.RenderLegionControllerReconnect(), _ => { }),
            // Achievements are new: whether pop-ups show over games, their style and position. Every device.
            new(AchievementPopupsId, _ => true, _ => true, steps => steps.RenderAchievementPopups(), steps => steps.ApplyAchievementPopups()),
            // 0.2.4: Quick access in place of Game Bar, recommended. On a handheld with buttons that open Game Bar (the
            // switch changes nothing anywhere else).
            new(QuickAccessId, steps => steps.QuickAccessCanRun(steps._host.LivingRoom), _ => true,
                steps => steps.RenderQuickAccess(), steps => steps.ApplyQuickAccess()),
            // Not a setting, and not a once-per-install step: the invitation to the Discord server ends every update
            // screen until "Don't ask again" (StepScreen.EveryUpdate, ScarlettSettingsData.DiscordInviteOff), and setup.
            new(DiscordId, _ => true, _ => true, steps => steps.RenderDiscord(), steps => steps.ApplyDiscord()),
        };

        internal static Step Get(string id) => Catalogue.First(step => step.Id == id);

        private readonly IFeatureStepHost _host;
        /// <summary>Shown in first-run setup rather than after an update: nothing is "new" there.</summary>
        private readonly bool _setup;
        private readonly string _log;

        internal FeatureSteps(IFeatureStepHost host, bool setup)
        {
            _host = host;
            _setup = setup;
            _log = setup ? "[Onboarding]" : "[Update]";
        }

        // The answers, applied in Finish.
        private bool _enhancedSleep;
        private bool? _sleepAnswer;
        private bool _asksEnhancedSleep;
        /// <summary>The update screen has the compatibility page (see <see cref="WantsSleepAnimation"/>).</summary>
        private bool _asksSleepCompat;
        /// <summary>Enhanced sleep was on before the update screen (always off in its dev preview, to show the whole way).</summary>
        private bool _sleepWasOn;
        /// <summary>
        /// Where Enhanced sleep's one-time approval stood when the compatibility page was first shown (or after it ran
        /// here); null until then.
        /// </summary>
        private PowerButtonAccessState? _access;
        private SleepAnimation _sleepAnimation;
        /// <summary>Off, standard or adaptive (HibernatePlanner).</summary>
        private string _hibernate = HibernatePlanner.Off;
        private Dictionary<string, string>? _holds;
        private Dictionary<string, string>? _holdsBefore;
        private bool _findEmulated;
        private bool? _findEmulatedAnswer;
        /// <summary>Settings in tiles (SettingsPlaces.HubLayout) rather than the sidebar.</summary>
        private bool _settingsHub;
        /// <summary>The update screen's dev preview: its steps whatever the device.</summary>
        private bool _preview;
        /// <summary>Null until the emulator search has finished (or when it failed, which says nothing either way).</summary>
        private bool? _emulatorsFound;

        /// <summary>After the screen has finished: open "Add emulated games" over Home.</summary>
        internal bool OpenEmulatedGames { get; private set; }
        /// <summary>Setup's emulated games page asked for LaunchBox's database (MainWindow turns it on after setup).</summary>
        internal bool GetLaunchBox { get; private set; }
        /// <summary>The LaunchBox switch on the emulated games page: off until turned on (a download of a few hundred MB).</summary>
        private bool _launchBox;

        /// <summary>
        /// Start from the current settings, before the first page. <paramref name="asksEnhancedSleep"/>: the Enhanced
        /// sleep page is among the pages (see <see cref="WantsSleepAnimation"/>). <paramref name="asksSleepCompat"/>: the
        /// update screen has the Enhanced sleep compatibility page. <paramref name="asksLegionSleep"/>: the update screen
        /// offers the Legion Go's Enhanced sleep set-up.
        /// </summary>
        internal void Load(ScarlettSettingsData settings, bool asksEnhancedSleep, bool preview = false, bool asksSleepCompat = false,
            bool asksLegionSleep = false)
        {
            PutBackColors();
            LoadLegion(settings, preview, asksLegionSleep);
            _enhancedSleep = settings.EnhancedSleep;
            _sleepAnswer = null;
            _asksEnhancedSleep = asksEnhancedSleep;
            _asksSleepCompat = asksSleepCompat;
            _sleepWasOn = settings.EnhancedSleep && !preview;
            _access = null;
            _sleepAnimation = SleepAnimations.FromId(settings.SleepAnimation);
            _hibernate = HibernatePlanner.ModeFor(settings.Hibernate);
            _holds = _holdsBefore = DeviceButtons.SetupHolds(settings.DeviceButtons);
            _findEmulated = false;
            _findEmulatedAnswer = null;
            _settingsHub = SettingsPlaces.IsHub(settings.SettingsLayout);
            _preview = preview;
            _emulatorsFound = null;
            _popups = AchievementPopupRule.ModeFor(settings.AchievementPopups);
            _popupStyle = AchievementPopupLook.StyleFor(settings.AchievementPopupStyle);
            _popupPosition = AchievementPopupLook.PositionFor(settings.AchievementPopupPosition);
            _inviteOff = settings.DiscordInviteOff;
            _quickAccess = null;
            _quickAccessBefore = settings.QuickAccessReplacesGameBar;
            _accent = _accentAtStart = ColorChoices.Accents[ColorChoices.IndexOf(ColorChoices.Accents, Appearance.Accent)];
            _highlight = _highlightAtStart = ColorChoices.Highlights[ColorChoices.IndexOf(ColorChoices.Highlights, Appearance.Highlight)];
            OpenEmulatedGames = false;
            GetLaunchBox = false;
            _launchBox = false;
        }

        internal UIElement Render(string id) => Get(id).Render(this);

        /// <summary>The heading of a step's page, with "New in this update" above it after an update.</summary>
        private StackPanel Heading(string title, string body) =>
            OnboardingPage.Heading(title, body, _setup ? null : L10n.Get("NewInThisUpdate"));

        // ── Enhanced sleep ──────────────────────────────────────────────

        /// <summary>
        /// Where Enhanced sleep can work (PowerButtonService.CanRun), for a device that may not be saved yet. Setup
        /// also shows it in a dev preview of a handheld it runs on, to be looked at in a VM; the service does nothing there.
        /// </summary>
        internal bool SleepCanRun(bool livingRoom) =>
            PowerButtonService.CanRunAs(livingRoom) || (_setup && !livingRoom && PreviewHasSleep);

        /// <summary>A dev preview of an Ally or a Legion Go (DevPreview), whose handheld has Enhanced sleep's power button.</summary>
        private static bool PreviewHasSleep =>
            (AllyModel.PreviewBoard != null || LegionModel.PreviewProduct != null) && Handheld.Current.PowerButton?.CanRun == true;

        /// <summary>Where the Sleep rows are, for the hints: "Settings → Sleep", in both Settings layouts.</summary>
        private static string SleepSettingsPlace() => SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get("Sleep"));

        private UIElement RenderEnhancedSleep()
        {
            var page = Heading(L10n.Get("EnhancedSleep"), L10n.Get("UpdateSleepBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateSleepSuspend"), L10n.Get("UpdateSleepSuspendDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateSleepDownloads"), L10n.Format("UpdateSleepDownloadsDescription", SleepSettingsPlace())));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateSleepChanges"), L10n.Get("UpdateSleepChangesDescription")));

            // As on first-run setup's Device control page: the current setting (or the answer given) is the filled button.
            bool wasOn = SettingsStore.Data.EnhancedSleep;
            bool on = _sleepAnswer ?? true;
            var turnOn = _host.AddAction(wasOn ? L10n.Get("UpdateSleepKeepOn") : L10n.Get("UpdateSleepTurnOn"), () => AnswerSleep(true), primary: on);
            var turnOff = _host.AddAction(wasOn ? L10n.Get("UpdateSleepTurnOff") : L10n.Get("NotNow"), () => AnswerSleep(false), primary: !on);
            _host.InitialFocus = on ? turnOn : turnOff;
            _host.AddBack();
            // Where the power button only Windows' power events show, it needs one approval first: said up front.
            var button = Handheld.Current.PowerButton;
            if (ApprovalNeeded) page.Children.Add(OnboardingPage.Text(L10n.Get(button?.NeedsApprovalKey ?? "EnhancedSleepNeedsApproval"), TypeRamp.Body, OnboardingPage.Muted));
            // Where it is experimental (the Legion Go line-up), said too.
            if (button?.NoteKey is string note) page.Children.Add(OnboardingPage.Text(L10n.Get(note), TypeRamp.Body, OnboardingPage.Muted));
            _host.SetHint(L10n.Format("UpdateSleepLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, ShellPreview.Device(SleepScreen.Preview(_sleepAnimation)));
        }

        /// <summary>This device needs Enhanced sleep's one-time setup, and it isn't done (PowerButtonAccessService).</summary>
        private static bool ApprovalNeeded
        {
            get
            {
                try { return PowerButtonAccessService.NeedsTrace && PowerButtonAccessService.State == PowerButtonAccessState.NeedsSetup; }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] couldn't tell whether Enhanced sleep needs its setup: {ex.Message}"); return false; }
            }
        }

        private void AnswerSleep(bool on)
        {
            _sleepAnswer = on;
            _enhancedSleep = on;
            DebugLogger.Log($"{_log} Enhanced sleep: {(on ? "on" : "off")}");
            _host.Next();
        }

        /// <summary>
        /// The animation page counts from the start while "Turn on" is the suggested answer, so the page count doesn't
        /// grow after it; "Not now" or "Turn off" takes it out. Without the Enhanced sleep page, it goes by the current
        /// setting. On the update screen it follows the compatibility page instead, and only for someone who didn't have
        /// Enhanced sleep on: they never chose an animation or a Hibernate setting.
        /// </summary>
        internal bool WantsSleepAnimation => _setup
            ? _sleepAnswer ?? (_enhancedSleep || _asksEnhancedSleep)
            : _asksSleepCompat && !_sleepWasOn && (_sleepAnswer ?? true);

        /// <summary>
        /// As the Enhanced sleep row in Settings does it, setup included: first-run setup turning it on where its
        /// one-time setup is still needed starts it now (the admin prompt comes as the launcher opens; the launcher says
        /// how it went). Checked only now, so a device-control handoff chosen earlier in setup, which gives the same
        /// access, isn't asked again. (This page is setup's only; the update screen's compatibility page asks on A
        /// instead: <see cref="RenderSleepCompat"/>.)
        /// </summary>
        private void ApplyEnhancedSleep()
        {
            SaveEnhancedSleep();
            if (_setup && _enhancedSleep && ApprovalNeeded)
            {
                DebugLogger.Log($"{_log} Enhanced sleep needs its one-time setup: asking now");
                _ = PowerButtonAccessService.SetupAsync();
            }
        }

        /// <summary>The Enhanced sleep answer, as the Enhanced sleep row in Settings saves it (also the compatibility page's Apply).</summary>
        private void SaveEnhancedSleep()
        {
            var settings = SettingsStore.Data;
            if (settings.EnhancedSleep == _enhancedSleep) return;
            settings.EnhancedSleep = _enhancedSleep;
            SettingsStore.Save();
            PowerButtonService.Apply();
        }

        // ── Enhanced sleep compatibility update (0.2.1) ─────────────────

        private bool _approvalRunning;

        /// <summary>
        /// Where the compatibility page belongs: Enhanced sleep can run here, and this is a model whose power button only
        /// Windows' power events show (the ROG Ally and Ally X), whether the approval is done or not. Only an Ally: the
        /// page is about what 0.2.0 did on one, and Enhanced sleep on any other handheld came later.
        /// </summary>
        internal bool SleepCompatCanRun(bool livingRoom)
        {
            try { return Handheld.Current.Family == HandheldFamily.Ally && PowerButtonService.CanRunAs(livingRoom) && PowerButtonAccessService.NeedsTrace; }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} couldn't tell whether this device needs Enhanced sleep's power events: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Where the approval stands, read the first time the page is shown (the registry and the group), not every time
        /// the pages are counted. The dev preview shows it as needed; its button never asks for admin there (ApproveAsync).
        /// </summary>
        private PowerButtonAccessState Access => _access ??= _preview ? PowerButtonAccessState.NeedsSetup : AccessState();

        private PowerButtonAccessState AccessState()
        {
            try { return PowerButtonAccessService.State; }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} couldn't tell where Enhanced sleep's setup stands: {ex.Message}");
                return PowerButtonAccessState.NotNeeded;
            }
        }

        /// <summary>
        /// What 0.2.0 got wrong on this Ally and what this update does instead: what Enhanced sleep does, the one
        /// approval and the sign-out after it. Off now: Turn on and set up (the admin prompt, right away) or Not now. On:
        /// Set up now or Turn off. With the approval already done (the device-control handoff gives it too), no prompt:
        /// Turn on or Not now, Keep on or Turn off. Done goes on to the next page and the launcher says how it went;
        /// declined or failed stays here and says so. The answer is saved in Apply, as the Enhanced sleep page's.
        /// </summary>
        private UIElement RenderSleepCompat()
        {
            var page = Heading(L10n.Get("EnhancedSleepCompatTitle"), L10n.Get("EnhancedSleepCompatBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("EnhancedSleepCompatWhat"), L10n.Get("EnhancedSleepCompatWhatDescription")));
            var access = Access;
            bool approve = access == PowerButtonAccessState.NeedsSetup;
            if (approve)
            {
                page.Children.Add(OnboardingPage.Benefit(L10n.Get("EnhancedSleepCompatApproval"), L10n.Get("EnhancedSleepCompatApprovalDescription")));
                page.Children.Add(OnboardingPage.Text(L10n.Get("EnhancedSleepCompatFinish"), 14, OnboardingPage.Muted));
            }
            else if (access == PowerButtonAccessState.NeedsSignOut)
                page.Children.Add(OnboardingPage.Text(L10n.Get("EnhancedSleepSetUpSignOut"), 14, OnboardingPage.Muted));
            else if (access == PowerButtonAccessState.Ready)
                page.Children.Add(OnboardingPage.Text(L10n.Get("EnhancedSleepCompatAlreadySetUp"), 14, OnboardingPage.Muted));

            bool wasOn = _sleepWasOn;
            bool on = _sleepAnswer ?? true;
            string onLabel = approve
                ? L10n.Get(wasOn ? "SetUpNow" : "EnhancedSleepCompatTurnOnAndSetUp")
                : L10n.Get(wasOn ? "UpdateSleepKeepOn" : "UpdateSleepTurnOn");
            var turnOn = _host.AddAction(onLabel, () => AnswerSleepCompat(true, approve), primary: on);
            // On already, approval still needed: keep it on and set it up later (also the way on after a declined prompt).
            if (approve && wasOn) _host.AddAction(L10n.Get("NotNow"), () => AnswerSleepCompat(true, approve: false));
            var turnOff = _host.AddAction(L10n.Get(wasOn ? "UpdateSleepTurnOff" : "NotNow"), () => AnswerSleepCompat(false, approve: false), primary: !on);
            _host.InitialFocus = on ? turnOn : turnOff;
            _host.AddBack();
            _host.SetHint(L10n.Format(approve ? "EnhancedSleepApprovalLater" : "UpdateSleepLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, ShellPreview.Device(SleepScreen.Preview(_sleepAnimation)));
        }

        /// <summary>The on or off answer, saved as the Enhanced sleep row does it; never from the dev preview, which pretends it was off.</summary>
        private void ApplySleepCompat()
        {
            if (_preview) DebugLogger.Log($"{_log} dev preview: Enhanced sleep left as it was");
            else SaveEnhancedSleep();
        }

        private void AnswerSleepCompat(bool on, bool approve)
        {
            _sleepAnswer = on;
            _enhancedSleep = on;
            DebugLogger.Log($"{_log} Enhanced sleep (compatibility update): {(on ? "on" : "off")}");
            if (approve) _ = ApproveAsync();
            else _host.Next();
        }

        private async Task ApproveAsync()
        {
            if (_approvalRunning) return;
            _approvalRunning = true;
            try
            {
                if (_preview)
                {
                    // Only ever seen by a developer: never an admin prompt or a registry change from a preview.
                    DebugLogger.Log($"{_log} dev preview: would ask for admin to set up Enhanced sleep");
                    _host.Next();
                    return;
                }
                _host.SetHint(L10n.Get("ApproveAdminPromptEnhancedSleep"));
                DebugLogger.Log($"{_log} Enhanced sleep setup: asking for admin");
                if (await PowerButtonAccessService.SetupAsync(announce: false) is not { } outcome) return;
                var (result, state) = outcome;
                DebugLogger.Log($"{_log} Enhanced sleep setup: {result}");
                _access = state;
                if (result == PowerButtonAccessResult.Done)
                {
                    PowerButtonAccessService.Announce(result, state);
                    if (_host.IsOnScreen(EnhancedSleepCompatId)) _host.Next();
                }
                else if (_host.IsOnScreen(EnhancedSleepCompatId)) _host.SetHint(PowerButtonAccessService.Message(result, state));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} Enhanced sleep setup crashed: {ex.Message}");
                if (_host.IsOnScreen(EnhancedSleepCompatId)) _host.SetHint(L10n.Get("EnhancedSleepSetupFailed"));
            }
            finally { _approvalRunning = false; }
        }

        // ── Download mode turns the screen off (0.2.5) ──────────────────

        private bool _panelOffRunning;
        private Action? _panelOffChanged;

        /// <summary>
        /// The page belongs in the update screen: Enhanced sleep on (the answer so far, so the compatibility page counts)
        /// with download mode in use, and the screen-off set-up missing or out of date. Always in the dev preview.
        /// </summary>
        internal bool WantsPanelOff =>
            _preview || PanelOffSetupRules.AskOnUpdate(PanelOffState(), _enhancedSleep, SettingsStore.Data.DownloadMode);

        private PanelOffSetupState PanelOffState()
        {
            try { return PanelOffSetup.State; }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} couldn't tell where the screen-off set-up stands: {ex.Message}");
                return PanelOffSetupState.NotOffered;
            }
        }

        /// <summary>
        /// Reads the screen-off set-up's state again and counts the pages again each time it changes, so the page comes
        /// or goes once the state is known. Call on the UI thread when the screen opens; <see cref="StopWatchingPanelOff"/>
        /// when it goes away.
        /// </summary>
        internal void WatchPanelOff()
        {
            StopWatchingPanelOff();
            var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            // Raised on any thread.
            _panelOffChanged = () => ui?.TryEnqueue(() => _host.PagesChanged());
            PanelOffSetup.Changed += _panelOffChanged;
            try { PanelOffSetup.Refresh(); }
            catch (Exception ex) { DebugLogger.Log($"{_log} couldn't read the screen-off set-up again: {ex.Message}"); }
            // The Legion Go's gamepad set-up is also known only a moment after start; started and stopped with this
            // watch, as the update screen opens and goes.
            WatchControllerReconnect();
        }

        internal void StopWatchingPanelOff()
        {
            StopWatchingControllerReconnect();
            if (_panelOffChanged == null) return;
            PanelOffSetup.Changed -= _panelOffChanged;
            _panelOffChanged = null;
        }

        /// <summary>
        /// What changes (the screen switched off completely rather than a black screen at the lowest brightness), what
        /// gets installed and the one approval, and that the screen may flicker once. Set up now runs the set-up here
        /// (its admin prompt); done goes on to the next page, anything else stays and says why. Not now leaves download
        /// mode as it is.
        /// </summary>
        private UIElement RenderPanelOff()
        {
            var page = Heading(L10n.Get("PanelOffTitle"), L10n.Get("PanelOffBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("PanelOffWhat"), L10n.Get("PanelOffWhatDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("PanelOffApproval"), L10n.Get("PanelOffApprovalDescription")));
            page.Children.Add(OnboardingPage.Text(L10n.Get("PanelOffFlicker"), TypeRamp.Body, OnboardingPage.Muted));

            var setUp = _host.AddAction(L10n.Get("SetUpNow"), () => _ = SetUpPanelOffAsync(), primary: true);
            _host.AddAction(L10n.Get("NotNow"), () =>
            {
                DebugLogger.Log($"{_log} screen-off set-up: not now");
                _host.Next();
            });
            _host.InitialFocus = setUp;
            _host.AddBack();
            _host.SetHint(_panelOffRunning ? L10n.Get("PanelOffApprovePrompt") : L10n.Format("PanelOffLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, ShellPreview.Device(SleepScreen.Preview(_sleepAnimation, downloadMode: true)));
        }

        private async Task SetUpPanelOffAsync()
        {
            if (_panelOffRunning) return;
            _panelOffRunning = true;
            try
            {
                if (_preview)
                {
                    // Only ever seen by a developer: never an admin prompt or a driver install from a preview.
                    DebugLogger.Log($"{_log} dev preview: would ask for admin to set up the screen-off set-up");
                    _host.Next();
                    return;
                }
                _host.SetHint(L10n.Get("PanelOffApprovePrompt"));
                DebugLogger.Log($"{_log} screen-off set-up: asking for admin");
                var result = await PanelOffSetup.SetUpAsync();
                DebugLogger.Log($"{_log} screen-off set-up: {result}");
                if (!_host.IsOnScreen(PanelOffId)) return;
                if (result == PanelOffSetupResult.Done) _host.Next();
                else _host.SetHint(PanelOffSetup.SetUpMessage(result));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"{_log} screen-off set-up crashed: {ex.Message}");
                if (_host.IsOnScreen(PanelOffId)) _host.SetHint(L10n.Get("PanelOffSetupFailed"));
            }
            finally { _panelOffRunning = false; }
        }

        // ── Hibernate ───────────────────────────────────────────────────

        /// <summary>
        /// Where the Hibernate setting can be used: Enhanced sleep can run and Windows can hibernate this PC. Setup's
        /// dev preview of a handheld it runs on shows it too (a VM usually can't hibernate).
        /// </summary>
        internal bool HibernateCanRun(bool livingRoom) =>
            SleepCanRun(livingRoom) && (PowerActions.CanHibernate || (_setup && PreviewHasSleep));

        /// <summary>
        /// The Hibernate page comes and goes with Enhanced sleep's answer, like the animation page; on a Legion Go it
        /// follows the Enhanced sleep set-up page instead (without the animation page).
        /// </summary>
        internal bool WantsHibernate => WantsSleepAnimation || (!_setup && WantsLegionSleep && _asksLegionSleep && (_sleepAnswer ?? true));

        /// <summary>
        /// Off, Standard and Adaptive, with the selected one spelled out on the right as beside the setting's own
        /// choices. Starts on the current setting, which is Off.
        /// </summary>
        private UIElement RenderHibernate()
        {
            var page = Heading(L10n.Get("HibernateExperimental"), L10n.Get("HibernateDescription"));
            var preview = new Border
            {
                Padding = new Thickness(28), CornerRadius = Shape.CornerXL, VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = OnboardingPage.Outline, BorderThickness = new Thickness(1),
            };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            int previewed = -1;
            void ShowPreview(string mode, int index)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                // A paragraph of text, so it is swapped straight away (no ShowPreviewSoon).
                preview.Child = SleepSettingsRows.HibernateInfo(mode);
            }

            foreach (var (mode, label) in new[]
            {
                (HibernatePlanner.Off, L10n.Get("Off")),
                (HibernatePlanner.Standard, L10n.Get("HibernateStandard")),
                (HibernatePlanner.Adaptive, L10n.Get("HibernateAdaptive")),
            })
            {
                int index = browse.Count;
                // After the Legion Go's Enhanced sleep set-up, Adaptive is the suggestion.
                string? badge = AdaptiveSuggested && mode == HibernatePlanner.Adaptive ? L10n.Get("Recommended") : null;
                var button = _host.Choice(label, null, false, () =>
                {
                    _hibernate = mode;
                    DebugLogger.Log($"{_log} Hibernate: {mode}");
                    _host.Next();
                }, badge);
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(mode, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);
            string first = AdaptiveSuggested && _hibernate == HibernatePlanner.Off ? HibernatePlanner.Adaptive : _hibernate;
            int start = Math.Max(0, Array.IndexOf(HibernatePlanner.Modes, first));
            _host.InitialFocus = browse[start].Button;
            ShowPreview(first, start);
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   " + L10n.Format("UpdateHibernateLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, preview);
        }

        /// <summary>As the Hibernate row in Settings does it.</summary>
        private void ApplyHibernate()
        {
            var settings = SettingsStore.Data;
            if (HibernatePlanner.ModeFor(settings.Hibernate) == _hibernate) return;
            settings.Hibernate = _hibernate;
            SettingsStore.Save();
            Hibernation.Apply();
        }

        // ── Sleep animation ─────────────────────────────────────────────

        /// <summary>The five animations, with the selected one playing on the right (as first-run setup's theme page).</summary>
        private UIElement RenderSleepAnimation()
        {
            var page = Heading(L10n.Get("UpdateSleepAnimationTitle"), L10n.Get("SleepAnimationDescription"));
            var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            int previewed = -1;
            void ShowPreview(SleepAnimation animation, int index, bool now)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                void Show()
                {
                    if (_host.IsOnScreen(SleepAnimationId)) preview.Content = ShellPreview.Device(SleepScreen.Preview(animation));
                }
                if (now) preview.Content = ShellPreview.Device(SleepScreen.Preview(animation));
                else _host.ShowPreviewSoon(Show);
            }

            foreach (var animation in SleepAnimations.All)
            {
                int index = browse.Count;
                var button = _host.Choice(L10n.Get(animation.NameKey()), null, false, () =>
                {
                    _sleepAnimation = animation;
                    DebugLogger.Log($"{_log} sleep animation: {animation.Id()}");
                    _host.Next();
                });
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(animation, index, now: false);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);
            int start = Math.Max(0, SleepAnimations.All.ToList().IndexOf(_sleepAnimation));
            _host.InitialFocus = browse[start].Button;
            ShowPreview(_sleepAnimation, start, now: true);
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   " + L10n.Format("UpdateSleepAnimationLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, preview);
        }

        private void ApplySleepAnimation() => SettingsStore.Data.SleepAnimation = _sleepAnimation.Id();

        // ── Button shortcuts (the holds) ────────────────────────────────

        internal (string Slot, string Label, string Detail)[] HoldSlots() =>
            ShellPage.HoldShortcutSlots(_host.LivingRoom, _host.ScarlettControl);

        /// <summary>
        /// Each hold this device has, with what it does; Left and Right (or A) step through the Windows actions a
        /// device button can have in Settings → Controller. Only the holds: a press keeps doing what it does (on a
        /// handheld the Command Center press is the only way into the in-game menu), and is changed in Settings. In
        /// the dev preview on a PC without the Ally's buttons, the Xbox Allys' two are shown.
        /// </summary>
        private UIElement RenderHoldShortcuts()
        {
            // "Short presses work as before" reads as after an update; setup says it without the "before".
            var page = Heading(L10n.Get("UpdateHoldTitle"), L10n.Get(_setup ? "SetupHoldBody" : "UpdateHoldBody"));
            var slots = HoldSlots();
            if (slots.Length == 0)
            {
                // Only ever seen by a developer, so not translated.
                page.Children.Add(OnboardingPage.Text("Dev preview: this PC has no Ally buttons. These are the ROG Xbox Ally's holds.", TypeRamp.Body, OnboardingPage.Muted));
                slots = ShellPage.XboxAllyHoldSlots();
            }
            var rows = new StackPanel { Spacing = 7, Margin = new Thickness(0, 8, 0, 0) };
            Button? lastRow = null;
            foreach (var (slot, label, detail) in slots)
            {
                var value = OnboardingPage.Text(ShellPage.HoldActionName(HoldShortcuts.ActionFor(slot, _holds)), TypeRamp.Subtitle, strong: true);
                value.VerticalAlignment = VerticalAlignment.Center;
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                content.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.Label, Foreground = OnboardingPage.Muted });
                content.Children.Add(value);
                content.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.Label, Foreground = OnboardingPage.Muted });
                var button = _host.MakeButton(content, () => Cycle(1));
                button.MinWidth = 210;
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                AutomationProperties.SetName(button, label);
                void Cycle(int direction)
                {
                    // A new map every time: the button listener reads the saved one on its own thread.
                    _holds = HoldShortcuts.With(_holds, slot, HoldShortcuts.Step(slot, _holds, direction));
                    value.Text = ShellPage.HoldActionName(HoldShortcuts.ActionFor(slot, _holds));
                }
                _host.AddCycle(button, Cycle);
                lastRow = button;
                rows.Children.Add(OnboardingPage.DetailRow(label, detail, "", button));
            }
            page.Children.Add(rows);
            // The Allys without an Xbox button have no Command Center hold (HoldShortcuts.SlotCanHold): say why.
            if (AllyModel.Current is { HasXboxButton: false })
                page.Children.Add(OnboardingPage.Text(L10n.Get("HoldCommandCenterCtrlAltDel"), TypeRamp.Body, OnboardingPage.Muted));
            // Continue has the focus: the holds already do something sensible, and A on a row changes it.
            var done = _host.AddAction(L10n.Get("Continue"), () =>
            {
                DebugLogger.Log($"{_log} hold shortcuts: {string.Join(", ", slots.Select(s => $"{s.Slot}={HoldShortcuts.ActionFor(s.Slot, _holds)}"))}");
                _host.Next();
            }, primary: true);
            _host.InitialFocus = done;
            // Down from the rows goes to Continue. Left to itself it lands on Back, which sits nearer under them.
            if (lastRow != null) lastRow.XYFocusDown = done;
            _host.AddBack();
            _host.SetHint(L10n.Get("UpdateHoldLater"));

            var icon = new FontIcon { Glyph = "", FontSize = 120, Height = 220, Foreground = OnboardingPage.Muted }; // tokens: local (illustration size)
            var picture = DeviceProfile.Detected is { } device ? OnboardingPage.DeviceImage(device, 300, icon) ?? icon : icon;
            return OnboardingPage.Split(page, ShellPreview.Device(picture));
        }

        /// <summary>
        /// A hold changed here applies everywhere, so it goes into the device buttons' Global map and the In games map
        /// follows it; a game's own map keeps its own. Replaces the saved maps, never changes them in place.
        /// </summary>
        private void ApplyHoldShortcuts() =>
            SettingsStore.Data.DeviceButtons = DeviceButtons.WithSetupHolds(SettingsStore.Data.DeviceButtons, _holdsBefore, _holds);

        // ── Emulated games ──────────────────────────────────────────────

        /// <summary>Until the search has found nothing, the page counts (so the page count doesn't grow when it finishes).</summary>
        internal bool WantsEmulatedGames => _preview || _emulatorsFound != false;

        private UIElement RenderEmulatedGames()
        {
            // After setup the welcome tour comes first, and the panel waits for it (ShellPage.OpenAddEmulatedGamesAfterTour).
            bool tour = _setup && !SettingsStore.Data.WelcomeTourCompleted;
            var page = Heading(L10n.Get("UpdateEmulatedTitle"), L10n.Get(tour ? "SetupEmulatedBody" : "UpdateEmulatedBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateEmulatedWhere"), L10n.Get("UpdateEmulatedWhereDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateEmulatedHow"), L10n.Get("UpdateEmulatedHowDescription")));
            // Descriptions and artwork for them from LaunchBox's games database: off unless turned on, as it is a large
            // download, which starts once setup is over (MainWindow, ShellPage.GetLaunchBoxMetadata). Setup only: this
            // page is never on the update screen, where Settings → Library → Game details and art has it.
            if (_setup && !SettingsStore.Data.LaunchBoxMetadataEnabled)
            {
                var launchBox = OnboardingPage.DetailRow(L10n.Get("SetupLaunchBoxTitle"), L10n.Get("SetupLaunchBoxDetail"), "\ue8f1",
                    OnboardingPage.Switch(L10n.Get("SetupLaunchBoxTitle"), _launchBox, on => _launchBox = on));
                launchBox.Margin = new Thickness(0, 10, 0, 0);
                page.Children.Add(launchBox);
            }
            bool look = _findEmulatedAnswer ?? true;
            var lookNow = _host.AddAction(L10n.Get("UpdateEmulatedLook"), () => AnswerEmulated(true), primary: look);
            var notNow = _host.AddAction(L10n.Get("NotNow"), () => AnswerEmulated(false), primary: !look);
            _host.InitialFocus = look ? lookNow : notNow;
            _host.AddBack();
            _host.SetHint(L10n.Get("UpdateEmulatedLater"));
            // The empty drawings emulated games are shown in, as in the Library.
            var drawings = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var (drawing, height) in new[] { ("snes", 150.0), ("gba", 120.0), ("case-blue", 210.0) })
                drawings.Children.Add(new Image
                {
                    Source = new BitmapImage(new Uri($"ms-appx:///Assets/Cartridges/{drawing}.png")) { DecodePixelHeight = (int)(height * 2) },
                    Height = height, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                });
            return OnboardingPage.Split(page, ShellPreview.Device(new Viewbox { Child = drawings, StretchDirection = StretchDirection.DownOnly }, padding: 24));
        }

        private void AnswerEmulated(bool look)
        {
            _findEmulatedAnswer = look;
            _findEmulated = look;
            DebugLogger.Log($"{_log} emulated games: {(look ? "look now" : "not now")}");
            _host.Next();
        }

        /// <summary>
        /// The search "Add emulated games" runs, started when the screen opens. Its result is kept, so the panel opens
        /// on it if asked for; when it finds no emulator and no game, the step is left out. Call on the UI thread.
        /// </summary>
        internal void LookForEmulators()
        {
            var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            _ = EmulatedLibrary.ScanAsync().ContinueWith(task =>
            {
                bool? found = task.IsCompletedSuccessfully ? task.Result.Emulators.Count > 0 || task.Result.Games.Count > 0 : null;
                ui.TryEnqueue(() =>
                {
                    _emulatorsFound = found;
                    if (found == false) DebugLogger.Log($"{_log} no emulators or emulated games on this device: leaving that step out");
                    _host.PagesChanged();
                });
            }, TaskScheduler.Default);
        }

        // ── Settings layout ─────────────────────────────────────────────

        /// <summary>
        /// The sidebar or the tiles, with a drawing of the selected one on the right (as on the Settings layout row).
        /// After an update the tiles are what is new; in setup it is a plain choice. The current layout is selected.
        /// </summary>
        private UIElement RenderSettingsLayout()
        {
            var page = Heading(L10n.Get(_setup ? "SetupSettingsLayoutTitle" : "UpdateSettingsLayoutTitle"),
                L10n.Get(_setup ? "SetupSettingsLayoutBody" : "UpdateSettingsLayoutBody"));
            var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            int previewed = -1;
            void ShowPreview(bool hub, int index)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                // Only a few rectangles, so it is swapped straight away (no ShowPreviewSoon).
                preview.Content = ShellPreview.Device(new Viewbox { Child = SettingsHub.Schematic(hub), Stretch = Stretch.Uniform, MaxHeight = 300 }, padding: 24);
            }

            foreach (var (hub, label, detail) in new[]
            {
                (false, L10n.Get("Sidebar"), L10n.Get("SettingsLayoutSidebarDescription")),
                (true, L10n.Get("Tiles"), L10n.Get("SettingsLayoutTilesDescription")),
            })
            {
                int index = browse.Count;
                var button = _host.Choice(label, detail, false, () =>
                {
                    _settingsHub = hub;
                    DebugLogger.Log($"{_log} Settings layout: {SettingsPlaces.Layout(hub)}");
                    _host.Next();
                });
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(hub, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);
            int start = _settingsHub ? 1 : 0;
            _host.InitialFocus = browse[start].Button;
            ShowPreview(_settingsHub, start);
            var place = SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get("Appearance"), L10n.Get("SettingsLayout"));
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   " + L10n.Format("SettingsLayoutLater", place));
            return OnboardingPage.Split(page, preview);
        }

        /// <summary>As the Settings layout row does it.</summary>
        private void ApplySettingsLayout() => SettingsSurface.SaveLayout(_settingsHub);

        // ── Achievement pop-ups (0.2.1) ─────────────────────────────────

        /// <summary>The preview's screen in design units: an Ally's 1920 × 1080 at 150 %, as the sleep animations' preview.</summary>
        private const double ScreenWidth = 1280, ScreenHeight = 720;

        /// <summary>The answers: AchievementPopupRule.Modes, AchievementPopupLook.Styles and .Positions.</summary>
        private string _popups = AchievementPopupRule.Auto, _popupStyle = AchievementPopupLook.Capsule, _popupPosition = AchievementPopupLook.Bottom;

        /// <summary>
        /// Achievements are new (Library → Achievements, unlocks noticed as they happen): whether Scarlett's pop-up shows
        /// over games, its style and its position, as in Settings → Home. Three rows that Left and Right (or A) step
        /// through, as on the hold shortcuts page, with a sample pop-up on the right over a game, in the chosen style at
        /// the chosen spot. Off dims the sample and says so. Saved in Apply.
        /// </summary>
        private UIElement RenderAchievementPopups()
        {
            var page = Heading(L10n.Get("AchievementPopups"), L10n.Get(_setup ? "SetupAchievementPopupsBody" : "UpdateAchievementPopupsBody"));

            // A game to show the sample over, the real pop-up built without its window (AchievementPopup.Sample).
            var sampleHolder = new Grid();
            var stage = new Grid { Width = ScreenWidth, Height = ScreenHeight };
            stage.Children.Add(new Border { Background = new ImageBrush { ImageSource = new BitmapImage(ShellPreview.SampleGameArt), Stretch = Stretch.UniformToFill } });
            stage.Children.Add(sampleHolder);
            var offNote = OnboardingPage.Text(L10n.Get("AchievementPopupsOffNote"), 14, OnboardingPage.Muted);
            var lookRows = new List<UIElement>();
            void ShowSample()
            {
                bool off = _popups == AchievementPopupRule.Off;
                var sample = AchievementPopup.Sample(_popupStyle, _popupPosition, ShellPreview.GameName, L10n.Get("AchievementSampleName"), (7, 24));
                sample.Opacity = off ? 0.25 : 1;
                sampleHolder.Children.Clear();
                sampleHolder.Children.Add(sample);
                offNote.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
                foreach (var row in lookRows) row.Opacity = off ? 0.5 : 1;
            }

            var rows = new StackPanel { Spacing = 7, Margin = new Thickness(0, 8, 0, 0) };
            Button AddRow(string label, string detail, string glyph, bool look, Func<string> valueText, Action<int> step)
            {
                var (row, button) = CyclingRow(label, detail, glyph, valueText, direction =>
                {
                    step(direction);
                    ShowSample();
                });
                if (look) lookRows.Add(row);
                rows.Children.Add(row);
                return button;
            }

            string[] modeNames = { L10n.Get("Off"), L10n.Get("AchievementPopupsAuto"), L10n.Get("AchievementPopupsAlways") };
            string[] styleNames =
            {
                L10n.Get("AchievementPopupCapsule"), L10n.Get("AchievementPopupCard"), L10n.Get("AchievementPopupChip"), L10n.Get("AchievementPopupTile"),
            };
            string[] positionNames =
            {
                L10n.Get("TopLeft"), L10n.Get("Top"), L10n.Get("TopRight"), L10n.Get("BottomLeft"), L10n.Get("Bottom"), L10n.Get("BottomRight"),
            };
            AddRow(L10n.Get("ShowAchievementPopups"), L10n.Get("ShowAchievementPopupsDetail"), "\uEA8F", false,
                () => NameFor(AchievementPopupRule.Modes, modeNames, _popups),
                direction => _popups = Cycled(AchievementPopupRule.Modes, _popups, direction));
            AddRow(L10n.Get("AchievementPopupStyle"), L10n.Get("AchievementPopupStyleDetail"), "\uE771", true,
                () => NameFor(AchievementPopupLook.Styles, styleNames, _popupStyle),
                direction => _popupStyle = Cycled(AchievementPopupLook.Styles, _popupStyle, direction));
            var lastRow = AddRow(L10n.Get("AchievementPopupPosition"), L10n.Get("AchievementPopupPositionDetail"), "\uE8A0", true,
                () => NameFor(AchievementPopupLook.Positions, positionNames, _popupPosition),
                direction => _popupPosition = Cycled(AchievementPopupLook.Positions, _popupPosition, direction));
            page.Children.Add(rows);
            page.Children.Add(offNote);
            ShowSample();

            // Continue has the focus, as on the hold shortcuts page: the defaults are sensible, and Up reaches the rows.
            var done = _host.AddAction(L10n.Get(_host.OnLastPage ? "GoToHome" : "Continue"), () =>
            {
                DebugLogger.Log($"{_log} achievement pop-ups: {_popups}, {_popupStyle}, {_popupPosition}");
                _host.Next();
            }, primary: true);
            _host.InitialFocus = done;
            // Down from the rows goes to Continue. Left to itself it lands on Back, which sits nearer under them.
            lastRow.XYFocusDown = done;
            _host.AddBack();
            var place = SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get("Home"), L10n.Get("AchievementPopups"));
            _host.SetHint(L10n.Format("AchievementPopupsLater", place));

            var preview = new Viewbox { Child = stage, StretchDirection = StretchDirection.DownOnly, IsHitTestVisible = false };
            return OnboardingPage.Split(page, ShellPreview.Device(preview));

            static string NameFor(string[] values, string[] names, string value) => names[Math.Max(0, Array.IndexOf(values, value))];
        }

        /// <summary>The value after <paramref name="value"/> in <paramref name="values"/> (before it for -1), wrapping round.</summary>
        private static string Cycled(string[] values, string value, int direction)
        {
            int at = Math.Max(0, Array.IndexOf(values, value));
            return values[((at + direction) % values.Length + values.Length) % values.Length];
        }

        /// <summary>
        /// A row whose value Left and Right (or A) step through, shown between ‹ and ›, as on the hold shortcuts page:
        /// <paramref name="step"/> moves the answer by one either way, then the value is read again.
        /// </summary>
        private (Border Row, Button Button) CyclingRow(string label, string detail, string glyph, Func<string> valueText, Action<int> step)
        {
            var value = OnboardingPage.Text(valueText(), 16, strong: true);
            value.VerticalAlignment = VerticalAlignment.Center;
            value.TextAlignment = TextAlignment.Center;
            value.MaxWidth = 210;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            content.Children.Add(new FontIcon { Glyph = "\uE76B", FontSize = TypeRamp.Label, Foreground = OnboardingPage.Muted, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(value);
            content.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = TypeRamp.Label, Foreground = OnboardingPage.Muted, VerticalAlignment = VerticalAlignment.Center });
            var button = _host.MakeButton(content, () => Cycle(1));
            button.MinWidth = 230;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetName(button, label);
            void Cycle(int direction)
            {
                step(direction);
                value.Text = valueText();
            }
            _host.AddCycle(button, Cycle);
            return (OnboardingPage.DetailRow(label, detail, glyph, button), button);
        }

        /// <summary>As the three Achievement pop-up rows in Settings → Home save them.</summary>
        private void ApplyAchievementPopups()
        {
            var settings = SettingsStore.Data;
            if (settings.AchievementPopups == _popups && settings.AchievementPopupStyle == _popupStyle && settings.AchievementPopupPosition == _popupPosition) return;
            settings.AchievementPopups = _popups;
            settings.AchievementPopupStyle = _popupStyle;
            settings.AchievementPopupPosition = _popupPosition;
            SettingsStore.Save();
        }

        // ── Colors (0.2.2) ──────────────────────────────────────────────

        /// <summary>The answers: ids from ColorChoices.Accents and .Highlights, starting from the saved ones.</summary>
        private string _accent = Palette.WindowsAccentChoice, _highlight = Palette.WhiteHighlight;
        /// <summary>
        /// The answers the page started from. A saved Theme choice isn't on this page's lists and starts as the first
        /// entry, so a colour is saved only when the player stepped to another: Continue alone keeps a Theme accent.
        /// </summary>
        private string _accentAtStart = Palette.WindowsAccentChoice, _highlightAtStart = Palette.WhiteHighlight;
        /// <summary>The screen shows the answers rather than the saved colors (Appearance.Preview) until Apply or PutBackColors.</summary>
        private bool _colorsShown;

        /// <summary>
        /// The accent and the highlight, as in Settings → Appearance → Colors: two rows that Left and Right (or A) step through,
        /// as on the achievement pop-ups page, with a sample of the two on the right. Each step shows the colors on the whole
        /// screen at once (Appearance.Preview), this page's focus ring and the background included, without saving them;
        /// Apply saves them once the screen is done.
        /// </summary>
        private UIElement RenderColors()
        {
            var page = Heading(L10n.Get("Colors"), L10n.Get(_setup ? "SetupColorsBody" : "UpdateColorsBody"));
            var sample = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsTabStop = false,
            };
            void ShowColors()
            {
                sample.Content = ColorSample.Create(_accent, _highlight);
                // Nothing chosen yet: the saved colors are the ones on screen.
                if (!_colorsShown && _accent == _accentAtStart && _highlight == _highlightAtStart) return;
                _colorsShown = true;
                Appearance.Preview(_accent, _highlight);
            }

            var rows = new StackPanel { Spacing = 7, Margin = new Thickness(0, 8, 0, 0) };
            Button AddRow(string label, string detail, string glyph, Func<string> value, Action<int> step)
            {
                var (row, button) = CyclingRow(label, detail, glyph, value, direction =>
                {
                    step(direction);
                    ShowColors();
                });
                rows.Children.Add(row);
                return button;
            }
            AddRow(L10n.Get("AccentColor"), L10n.Get("ColorsAccentDetail"), "\uE790", () => ColorChoices.Name(_accent),
                direction => _accent = Cycled(ColorChoices.Accents, _accent, direction));
            var lastRow = AddRow(L10n.Get("HighlightColor"), L10n.Get("HighlightColorDescription"), "\uE7E6", () => ColorChoices.Name(_highlight),
                direction => _highlight = Cycled(ColorChoices.Highlights, _highlight, direction));
            page.Children.Add(rows);
            ShowColors();

            // Continue has the focus, as on the achievement pop-ups page: the colors Scarlett has are a fine answer, and Up
            // reaches the rows.
            var done = _host.AddAction(L10n.Get(_host.OnLastPage ? "GoToHome" : "Continue"), () =>
            {
                DebugLogger.Log($"{_log} colors: accent {_accent}, highlight {_highlight}");
                _host.Next();
            }, primary: true);
            _host.InitialFocus = done;
            // Down from the rows goes to Continue. Left to itself it lands on Back, which sits nearer under them.
            lastRow.XYFocusDown = done;
            _host.AddBack();
            _host.SetHint(L10n.Get("ColorsHint"));
            return OnboardingPage.Split(page, ShellPreview.Device(sample, padding: 24));
        }

        /// <summary>As the two Colors rows in Settings → System save them, and shown everywhere from now on.</summary>
        private void ApplyColors()
        {
            _colorsShown = false;
            string? accent = _accent == _accentAtStart ? null : _accent, highlight = _highlight == _highlightAtStart ? null : _highlight;
            // The saved colors kept: nothing to save, and they go back on screen in place of the last preview.
            if (accent == null && highlight == null)
            {
                Appearance.Apply();
                return;
            }
            Appearance.Choose(accent, highlight);
        }

        /// <summary>
        /// The screen went away without finishing (Scarlett's own setup screen took over, or the update screen failed):
        /// the colors shown on the way go, and the saved ones come back. Nothing to do once Apply has run.
        /// </summary>
        internal void PutBackColors()
        {
            if (!_colorsShown) return;
            _colorsShown = false;
            Appearance.Apply();
        }

        // ── Quick access in place of Game Bar (0.2.4) ───────────────────

        /// <summary>The answer; null until the page is answered, and Apply then leaves the setting alone.</summary>
        private bool? _quickAccess;
        /// <summary>ScarlettSettingsData.QuickAccessReplacesGameBar as it was when the screen opened.</summary>
        private bool _quickAccessBefore;

        /// <summary>
        /// Where the switch changes something: a handheld with device buttons, the only buttons that can be set to Game
        /// Bar (DeviceButtons.EffectiveAction). Judged by the device chosen in setup, which isn't saved until it finishes.
        /// </summary>
        internal bool QuickAccessCanRun(bool livingRoom) => !livingRoom && Handheld.Current.DeviceButtons?.Family != null;

        /// <summary>
        /// Quick access where a button would open Game Bar (Settings → In game), recommended: two choices, each drawn
        /// over a game on the right as it is browsed. Game Bar is drawn as a labelled bar only. On a device whose system
        /// button Windows still takes, one line says that button stays with Game Bar, as the Settings row does.
        /// </summary>
        private UIElement RenderQuickAccess()
        {
            var page = Heading(L10n.Get(_setup ? "SetupQuickAccessTitle" : "UpdateQuickAccessTitle"),
                L10n.Get(_setup ? "SetupQuickAccessBody" : "UpdateQuickAccessBody"));
            var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            int previewed = -1;
            void ShowPreview(bool quickAccess, int index)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                // A handful of shapes, so it is swapped straight away (no ShowPreviewSoon).
                preview.Content = ShellPreview.Device(ShellPreview.OverGame(quickAccess), padding: 24);
            }

            foreach (var (on, label, detail, badge) in new[]
            {
                (true, L10n.Get("UseQuickAccess"), L10n.Get("UseQuickAccessDescription"), L10n.Get("Recommended")),
                (false, L10n.Get("KeepGameBar"), L10n.Get("KeepGameBarDescription"), (string?)null),
            })
            {
                int index = browse.Count;
                var button = _host.Choice(label, detail, false, () =>
                {
                    _quickAccess = on;
                    DebugLogger.Log($"{_log} Quick access in place of Game Bar: {(on ? "on" : "off")}");
                    _host.Next();
                }, badge);
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(on, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);

            // The system button Windows still takes (an Xbox Ally without the driver that keeps its Xbox button from
            // Windows): read as Scarlett starts, so the line follows it if this page is up before the answer.
            if (Handheld.Current.DeviceButtons?.SystemButton is { } systemButton)
            {
                var note = OnboardingPage.Text(L10n.Format("QuickAccessSystemButtonStaysWithWindows0", L10n.Get(systemButton.NameKey)), TypeRamp.Body, OnboardingPage.Muted);
                note.Margin = new Thickness(0, 6, 0, 0);
                void Show() => note.Visibility = systemButton.Block is SystemButtonBlock.None or SystemButtonBlock.Checking ? Visibility.Collapsed : Visibility.Visible;
                void Changed() => note.DispatcherQueue.TryEnqueue(Show);
                note.Loaded += (_, _) => { systemButton.Changed -= Changed; systemButton.Changed += Changed; Show(); };
                note.Unloaded += (_, _) => systemButton.Changed -= Changed;
                Show();
                page.Children.Add(note);
            }

            // The answer given on this screen, when coming back to the page; otherwise the recommended choice.
            int start = _quickAccess == false ? 1 : 0;
            _host.InitialFocus = browse[start].Button;
            ShowPreview(start == 0, start);
            var place = SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get("InGame"));
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   " + L10n.Format("SettingsLayoutLater", place));
            return OnboardingPage.Split(page, preview);
        }

        /// <summary>As the switch in Settings → In game saves it: the buttons read it when one runs, nothing else to tell.</summary>
        private void ApplyQuickAccess()
        {
            if (_quickAccess is not { } on || on == _quickAccessBefore) return;
            SettingsStore.Data.QuickAccessReplacesGameBar = on;
            SettingsStore.Save();
        }

        // ── Discord ─────────────────────────────────────────────────────

        /// <summary>"Don't ask again" on the invitation: saved in Apply (<see cref="ScarlettSettingsData.DiscordInviteOff"/>).</summary>
        private bool _inviteOff;

        /// <summary>
        /// The invitation (see <see cref="DiscordInvite"/>): scan it, open it here, go on, or don't be asked again (it
        /// ends every update screen until then: UpdateFlow.Offered).
        /// </summary>
        private UIElement RenderDiscord()
        {
            var page = DiscordInvite.Words();
            _host.AddAction(L10n.Get(_host.OnLastPage ? "GoToHome" : "Continue"), () =>
            {
                _inviteOff = SettingsStore.Data.DiscordInviteOff;
                _host.Next();
            }, primary: true);
            _host.AddAction(L10n.Get("OpenOnThisPC"), () => _ = OpenDiscordAsync());
            _host.AddAction(L10n.Get("DiscordDontAskAgain"), () =>
            {
                _inviteOff = true;
                DebugLogger.Log($"{_log} Discord invitation: don't ask again");
                _host.Next();
            });
            _host.AddBack();
            _host.SetHint(L10n.Get("DiscordLater"));
            return OnboardingPage.Split(page, ShellPreview.Device(DiscordInvite.Code(), padding: 24));
        }

        /// <summary>
        /// Saves "Don't ask again". Not in the dev preview, which would otherwise lose the page for good: it goes by the
        /// setting, like an update does.
        /// </summary>
        private void ApplyDiscord()
        {
            var settings = SettingsStore.Data;
            if (!_inviteOff || settings.DiscordInviteOff) return;
            if (_preview)
            {
                DebugLogger.Log($"{_log} dev preview: would stop asking to join the Discord");
                return;
            }
            settings.DiscordInviteOff = true;
            SettingsStore.Save();
        }

        private async Task OpenDiscordAsync()
        {
            if (await DiscordInvite.OpenAsync()) return;
            if (_host.IsOnScreen(DiscordId)) _host.SetHint(L10n.Format("DiscordCouldntOpen", DiscordInvite.ShortLink));
        }
    }
}
