using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    public enum PowerSource { Battery, Plugged }

    /// <summary>
    /// Per-game performance, separately on battery and plugged in, in one of two modes (Settings):
    /// - Maker's control (Armoury Crate, Legion Space): each value is one of its modes; Scarlett leaves power alone.
    /// - Scarlett control (below): custom watts, with the maker's services stopped.
    /// Scarlett's own TDP controller. Scarlett decides the limit (per game, separately on battery and plugged in) and
    /// the device's <see cref="IPowerBackend"/> writes and keeps it. Applies while a library game runs (in front or
    /// not); the default comes back when it closes. 0 W = leave everything to the firmware.
    /// </summary>
    public static class PowerService
    {
        /// <summary>
        /// The floor every supported device takes (7 W): what is used over Home while games are frozen, and download
        /// mode's fall-back.
        /// </summary>
        public const int StandardMinWatts = AllyModel.StandardMinWatts;
        /// <summary>
        /// Lowest manual limit on this model: 5 W on the Z2 Extreme Allys and on a Legion Go 2 whose firmware allows it,
        /// else <see cref="StandardMinWatts"/>.
        /// </summary>
        public static int MinWatts => Backend?.MinWatts ?? StandardMinWatts;
        /// <summary>Highest limit this model supports (35 W when power control is unavailable; nothing is written then).</summary>
        public static int MaxWatts => Backend?.MaxWatts ?? 35;

        /// <summary>How this device's limits are written: null on a device Scarlett has no power control for.</summary>
        internal static IPowerBackend? Backend => DetectedBackend.Value;
        private static readonly Lazy<IPowerBackend?> DetectedBackend = new(() =>
        {
            IPowerBackend? found = (IPowerBackend?)AllyPower.Detect() ?? LegionPower.Detect();
            // Dynamic waits as long as this device takes to show a new limit in the frame rate.
            if (found != null) DynamicPower.DeviceResponseSeconds = found.FrameResponseSeconds;
            return found;
        });
        private static readonly (string Name, int Watts)[] AllyPresets = { ("Silent", 13), ("Performance", 17), ("Turbo", 25) };
        /// <summary>The maker's own modes and the limit each stands for (the Ally's where there is no power control).</summary>
        public static (string Name, int Watts)[] Presets => Backend?.Presets ?? AllyPresets;
        /// <summary>
        /// The software that has the device when Scarlett doesn't, or that gets it back: the maker's own (Armoury Crate,
        /// Legion Space) or a third-party app found in its place (G-Helper…). From the last look (<see cref="ControlApps"/>).
        /// </summary>
        internal static ControlAppState ControlOwner => ControlSoftware.Owner(ControlApps.Current, SettingsStore.Data.DeviceControlApp, Kept);

        /// <summary>The ids of the control apps the user keeps running beside whatever is in control. Never null.</summary>
        private static IReadOnlyCollection<string> Kept => SettingsStore.Data.DeviceControlKeep ?? (IReadOnlyCollection<string>)Array.Empty<string>();

        /// <summary>Whether the user can keep this app running beside whatever is in control: any app but the maker's own.</summary>
        internal static bool CanKeep(ControlAppState app) => ControlSoftware.CanKeep(app);

        internal static bool IsKept(string id) => Kept.Contains(id) && !IsMakersId(id);

        private static bool IsMakersId(string id) =>
            id is ControlSoftware.ArmouryCrate or ControlSoftware.LegionSpace || ControlApps.Current.Any(app => app.Id == id && app.Maker);

        /// <summary>
        /// Keep an app running beside whatever is in control, or stop keeping it: switches then leave it alone, and it
        /// no longer counts as having taken the device back. The maker's own is ignored. Saves, and announces the status
        /// when this changed something. On the UI thread.
        /// </summary>
        internal static void SetKept(string id, bool keep)
        {
            if (IsMakersId(id) || IsKept(id) == keep) return;
            // Replaced, never changed in place: other threads read it.
            var kept = (SettingsStore.Data.DeviceControlKeep ?? new List<string>()).Where(k => k != id).ToList();
            if (keep) kept.Add(id);
            SettingsStore.Data.DeviceControlKeep = kept;
            SettingsStore.Save();
            DebugLogger.Log($"[Power] {(keep ? "keeping" : "no longer keeping")} {id} beside whatever is in control");
            CheckControlStatus(switched: true);
        }

        /// <summary>The apps a Settings row can offer to keep: every one that can be kept and is installed, running or kept now.</summary>
        internal static IReadOnlyList<ControlAppState> KeepChoices =>
            ControlApps.Current.Where(app => CanKeep(app) && (app.Installed || app.Running || IsKept(app.Id))).ToList();

        /// <summary>
        /// Who is in control, every other control app that runs, and where they overlap (<see cref="ControlSoftware.Status"/>).
        /// From the last look: never blocks.
        /// </summary>
        internal static ControlStatus ControlStatus =>
            ControlSoftware.Status(ScarlettControl, ControlApps.Current, SettingsStore.Data.DeviceControlApp, ControlApps.GHelperControllerMode, Kept);

        /// <summary>On the UI dispatcher, when <see cref="ControlStatus"/> says something else than before.</summary>
        public static event Action? ControlStatusChanged;
        private static string? _controlStatusSeen;
        private static bool _watchingControlStatus;

        /// <summary>
        /// Compare the status with the last one seen; log and announce it when it changed, or anyway after a switch
        /// (<paramref name="switched"/>). On the UI thread.
        /// </summary>
        private static void CheckControlStatus(bool switched = false)
        {
            var status = ControlStatus;
            UpdateButtonRule(status);
            string seen = status.Describe();
            if (seen == _controlStatusSeen && !switched) return;
            if (seen != _controlStatusSeen) DebugLogger.Log($"[Power] device control: {seen}");
            _controlStatusSeen = seen;
            ControlStatusChanged?.Invoke();
        }

        private static volatile bool _thirdPartyButtons;

        /// <summary>
        /// The app in control handles the Library button and the controller's button mapping itself, so Scarlett leaves
        /// both alone (<see cref="ControlSoftware.ThirdPartyHasButtons"/>). From the last status seen; read on any thread.
        /// </summary>
        internal static bool ThirdPartyHasButtons => _thirdPartyButtons;

        private static void UpdateButtonRule(ControlStatus status)
        {
            bool now = ControlSoftware.ThirdPartyHasButtons(status);
            if (now == _thirdPartyButtons) return;
            _thirdPartyButtons = now;
            DebugLogger.Log(now
                ? $"[Power] {status.Owner.Name} is in control: the Library button and the button mapping are left to it"
                : "[Power] the Library button and the button mapping are Scarlett's again");
            // Scarlett's mapping goes back on the controller; while the app had it, nothing was written.
            if (!now) GameControllerMapping.Rewrite();
        }

        private static bool _launcherInFront;
        private static DateTime _lastGamepadReassert;

        /// <summary>
        /// Scarlett's window came to the front or left it. While Scarlett is in control and an app beside it takes the
        /// controller too (G-Helper in Auto mode turns it into a mouse outside games), coming to the front puts the
        /// controls back in gamepad mode and Scarlett's mapping back. At most every 10 s, never during a switch. UI thread.
        /// </summary>
        internal static void LauncherInFront(bool inFront)
        {
            bool came = inFront && !_launcherInFront;
            _launcherInFront = inFront;
            if (!came || AllyModel.Current == null || ControlChange.CurrentCount == 0) return;
            if (DateTime.UtcNow - _lastGamepadReassert < TimeSpan.FromSeconds(10)) return;
            var status = ControlStatus;
            if (!ControlSoftware.ReassertsGamepad(status)) return;
            _lastGamepadReassert = DateTime.UtcNow;
            var beside = status.Conflicts.First(c => c.Resource == ControlResource.Controller).Apps.Where(name => name != "Scarlett");
            _ = ResetAllyControlsAsync($"Scarlett is in front beside {string.Join(", ", beside)}");
        }

        public static string OemSoftware => ControlOwner.Name;
        /// <summary>Scarlett's power texts name Armoury Crate; they name the software that has this device instead (or <paramref name="name"/>).</summary>
        public static string Oem(string text, string? name = null) => (name ?? OemSoftware) is var software && software != "Armoury Crate" ? text.Replace("Armoury Crate", software) : text;

        /// <summary>The apps the device can be handed to besides Scarlett, the maker's first.</summary>
        internal static IReadOnlyList<ControlAppState> ControlChoices => ControlSoftware.Choices(ControlApps.Current);

        /// <summary>What first-run setup's Device control page offers beside Scarlett (<see cref="ControlSoftware.SetupChoices"/>).</summary>
        internal static IReadOnlyList<ControlAppState> SetupControlChoices => ControlSoftware.SetupChoices(ControlApps.Current, ControlOwner);

        /// <summary>
        /// What Scarlett hands the device back to: the app that has it or had it last. One Scarlett can't start itself
        /// only counts while it runs; otherwise the maker's.
        /// </summary>
        internal static string HandBackTarget
        {
            get
            {
                var apps = ControlApps.Current;
                var owner = ControlSoftware.Owner(apps, SettingsStore.Data.DeviceControlApp, Kept);
                if (owner.Scripted || owner.Running) return owner.Id;
                foreach (var app in apps) if (app.Maker) return app.Id;
                return owner.Id;
            }
        }

        /// <summary>
        /// The app that must be closed by hand before the device can go to <paramref name="target"/> (null = Scarlett),
        /// as shown to the user, or null when nothing is in the way.
        /// </summary>
        internal static async Task<string?> SwitchBlockedByAsync(string? target) =>
            ControlSoftware.Blocking(await ControlApps.RefreshAsync(), target, Kept)?.Name;

        private static DispatcherQueueTimer? _timer;
        private static int _applied = -1;
        /// <summary>The power level the limit applied stands for (LevelFor), or null.</summary>
        private static string? _appliedLevel;
        private static PowerSource _appliedSource;
        private static DateTime _lastApply;
        /// <summary>The limit applied was chosen by a way of control (DynamicPowerControl), not by the profile.</summary>
        private static bool _appliedDynamic;
        /// <summary>A way of control was at work at the last tick: Tick's other paths stop it (no call on the common path).</summary>
        private static bool _wayInForce;
        private static readonly SemaphoreSlim ControlChange = new(1, 1);

        internal static bool HardwareSupported { get; private set; }
        public static bool Supported => HardwareSupported && !DeviceProfile.IsLivingRoom;
        /// <summary>Why power control is off on this device (shown in place of the setting), or null when it's supported.</summary>
        public static string? UnavailableReason { get; private set; }
        /// <summary>The game currently running (the most recently played one if several), if any.</summary>
        public static Game? ForegroundGame { get; private set; }
        public static int AppliedWatts => _applied;
        public static event Action? Changed;
        public static event Action<bool>? ControlChanged;

        public static PowerSource Source =>
            Windows.System.Power.PowerManager.PowerSupplyStatus == Windows.System.Power.PowerSupplyStatus.NotPresent
                ? PowerSource.Battery : PowerSource.Plugged;

        public static string SourceName(PowerSource s) => s == PowerSource.Battery ? L10n.Get("OnBatteryLower") : L10n.Get("PluggedInLower");

        public static void Start(DispatcherQueue dispatcher)
        {
            // Only on models Scarlett knows the safe range of: other machines from the same makers expose the
            // same interfaces with different ranges.
            UnavailableReason = Backend == null ? L10n.Get("PowerUnavailableNotAnAlly") : Backend.Unavailable();
            HardwareSupported = UnavailableReason == null;
            DebugLogger.Log($"[Power] model: {Backend?.DeviceName ?? "no power control for this device"}, power limits supported: {Supported}, range {MinWatts}–{MaxWatts} W");
            // Whether the firmware offers fan profiles: checked (and logged) once, here, rather than by the first menu that asks.
            if (Backend is AllyPower) _ = AllyPower.FanProfilesAvailable;
            MigrateOldSettings();
            GamePresets.Start(dispatcher); // earlier versions' per-game limits become presets before anything reads them
            MigrateLevels();
            if (!_watchingControlStatus)
            {
                _watchingControlStatus = true;
                ControlApps.Refreshed += () => (_gameDispatcher ?? dispatcher).TryEnqueue(() => CheckControlStatus());
            }
            _ = ControlApps.RefreshAsync();
            if (_gameDispatcher != null) return;
            _gameDispatcher = dispatcher;
            _scanTimer = dispatcher.CreateTimer();
            _scanTimer.Interval = TimeSpan.FromSeconds(15);
            _scanTimer.Tick += (_, _) =>
            {
                ScanRunningGames();
                // Control apps get started and closed behind Scarlett's back: look again (off the UI thread).
                _ = ControlApps.RefreshAsync();
            };
            _scanTimer.Start();
            ForegroundMonitor.Changed += OnForegroundChanged;
            LibraryService.Changed += () => dispatcher.TryEnqueue(RefreshGameCatalog);
            QuickResume.Changed += () => dispatcher.TryEnqueue(() => { SelectRunningGame(); OnForegroundChanged(); });
            RefreshGameCatalog();
            FrameLimit.Start();
            FrameLimiter.GameLimiter.Start(dispatcher); // does nothing while its switch is off
            if (!HardwareSupported) return;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Tick += (_, _) => { Tick(); WatchLimit(); };
            _timer.Start();
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged += (_, _) =>
                dispatcher.TryEnqueue(() => { _applied = -1; Tick(); });
            Tick();
        }

        /// <summary>Earlier versions had one limit per game; use it for both power sources.</summary>
        private static void MigrateOldSettings()
        {
            var d = SettingsStore.Data;
            if (d.GameWatts.Count == 0 && d.DefaultWatts == 0) return;
            foreach (var (k, w) in d.GameWatts)
            {
                d.GameWattsBattery.TryAdd(k, w);
                d.GameWattsPlugged.TryAdd(k, w);
            }
            if (d.DefaultWattsBattery == 0) d.DefaultWattsBattery = d.DefaultWatts;
            if (d.DefaultWattsPlugged == 0) d.DefaultWattsPlugged = d.DefaultWatts;
            d.GameWatts.Clear();
            d.DefaultWatts = 0;
            SettingsStore.Save();
        }

        /// <summary>
        /// The first start on a device with power levels of its own (LevelWatts.Device, a Legion Go's or an Ally's):
        /// the profiles set to one of Scarlett's fixed levels before (13 / 17 / 25 W, not Manual) keep that level, so they
        /// follow its watts on this device (an original Ally's Silent: 13 W becomes 10 W; on the other Allys nothing
        /// moves); Manual and other watts stay as saved (PowerLevelRules.KeptLevel). Once; after that every limit chosen records its level (RecordLevel).
        /// </summary>
        private static void MigrateLevels()
        {
            var d = SettingsStore.Data;
            if (d.PowerLevelOf != null || LevelWatts.Device == null) return;
            var levels = new Dictionary<string, string>();
            void Take(string? gameKey, PowerSource source, int watts)
            {
                string key = ProfileKey(gameKey, source);
                if (Devices.PowerLevelRules.KeptLevel(watts, d.ManualPower.Contains(key), LevelWatts.FixedWatts) is { } level) levels[key] = level;
            }
            Take(null, PowerSource.Battery, d.DefaultWattsBattery);
            Take(null, PowerSource.Plugged, d.DefaultWattsPlugged);
            foreach (var (key, preset) in d.GamePresets)
            {
                Take(key, PowerSource.Battery, preset.WattsBattery);
                Take(key, PowerSource.Plugged, preset.WattsPlugged);
            }
            d.PowerLevelOf = levels;
            SettingsStore.Save();
            DebugLogger.Log($"[Power] this device has power levels of its own (Silent {LevelWatts.Of("silent")} W, Performance {LevelWatts.Of("perf")} W, Turbo {LevelWatts.Of("turbo")} W): {levels.Count} profile(s) keep the level chosen before");
        }

        /// <summary>True when Scarlett owns power (custom watts); false when it only switches Armoury Crate's modes.</summary>
        public static bool ScarlettControl => SettingsStore.Data.ScarlettPowerControl;

        /// <summary>The maker's mode for a value (values are stored as watts; modes map to their wattage).</summary>
        public static string ModeFor(int watts) => ModeFor(watts, Presets);

        internal static string ModeFor(int watts, (string Name, int Watts)[] presets)
        {
            foreach (var (name, limit) in presets) if (watts <= limit) return name;
            return presets[^1].Name;
        }

        /// <summary>The backend finished writing a limit later than it was asked to: count the re-check interval from now.</summary>
        internal static void MarkApplied() => _lastApply = _limitSince = DateTime.UtcNow;

        /// <summary>Switch who controls power. Taking over stops the software that has it (admin prompt); handing back restarts it.</summary>
        public static Task<bool> SetScarlettControlAsync(bool scarlett) => SwitchControlAsync(scarlett ? null : HandBackTarget);

        /// <summary>
        /// Hand the device to Scarlett (null) or to one of the control apps (a <see cref="ControlSoftware"/> id). One
        /// admin prompt: everything else that Scarlett can switch is switched off, the target is switched on.
        /// <paramref name="progress"/> hears each step of <see cref="PlanSwitchAsync"/> as it starts.
        /// </summary>
        /// <param name="again">See <see cref="PrepareSwitchAsync"/>: the app in control, chosen again to turn off the others.</param>
        public static async Task<bool> SwitchControlAsync(string? target, IProgress<ControlSwitchStep>? progress = null, bool again = false)
        {
            await ControlChange.WaitAsync();
            try { return await SwitchAsync(target, force: false, progress, again); }
            finally { ControlChange.Release(); }
        }

        /// <summary>
        /// The steps a switch to <paramref name="target"/> (null = Scarlett) will go through, in order, from a fresh look.
        /// Empty when the switch would change nothing (the device is already there) or can't run. <paramref name="retake"/>:
        /// the switch <see cref="RetakeControlAsync"/> runs instead.
        /// </summary>
        internal static async Task<IReadOnlyList<ControlSwitchStep>> PlanSwitchAsync(string? target, bool retake = false, bool again = false)
        {
            if (retake && !CanRetake) return Array.Empty<ControlSwitchStep>();
            if (retake) target = null;
            var prepared = await PrepareSwitchAsync(target, force: retake, again);
            return prepared.Plan is { } plan ? StepsFor(plan, target) : Array.Empty<ControlSwitchStep>();
        }

        /// <summary>What a switch found before its handoff: the apps on this PC, the one that has the device, and the one getting it (default for Scarlett).</summary>
        private sealed record SwitchPlan(ControlAppState[] Apps, ControlAppState Owner, ControlAppState Into);

        /// <summary>
        /// Look again and decide whether a switch to <paramref name="target"/> goes ahead. When it doesn't, Plan is null,
        /// Result is what the switch returns (true: the device is already there) and Refusal, when set, says why for the log.
        /// </summary>
        /// <param name="force">Go ahead even when the setting already names the target (it didn't hold).</param>
        /// <param name="again">The app already in control was chosen again on purpose: go ahead when other apps Scarlett
        /// can switch run beside it, to turn those off. Never on by default: keeping what is in control (setup, the
        /// widget, handing back) must leave everything that runs as it is.</param>
        private static async Task<(SwitchPlan? Plan, bool Result, string? Refusal)> PrepareSwitchAsync(string? target, bool force, bool again = false)
        {
            bool scarlett = target == null;
            // A living-room PC leaves power to Windows: taking control is blocked, handing it back is not.
            if (scarlett && DeviceProfile.IsLivingRoom) return (null, false, null);
            var apps = await ControlApps.RefreshAsync();
            var owner = ControlSoftware.Owner(apps, SettingsStore.Data.DeviceControlApp, Kept);
            // Already there: nothing to do, unless it was chosen again to turn off what runs beside it, or to renew the
            // helper the handoff installs (HelperNeedsRenewal).
            bool othersToTurnOff = again && !scarlett && apps.Any(app => app.Id != target && app.Running && app.Scripted && !ControlSoftware.IsKept(app, Kept));
            bool renew = scarlett && HelperNeedsRenewal;
            if (!force && scarlett == ScarlettControl && (scarlett || owner.Id == target) && !othersToTurnOff && !renew) return (null, true, null);
            // Taking over would switch the other software off with nothing in its place. Handing back is always allowed.
            if (scarlett && !Supported) return (null, false, $"[Power] not taking control: {UnavailableReason}");
            ControlAppState into = default;
            if (!scarlett)
            {
                int index = Array.FindIndex(apps, app => app.Id == target);
                // An app Scarlett can't start can only be handed the device while it runs.
                if (index < 0 || (!apps[index].Scripted && !apps[index].Running))
                    return (null, false, $"[Power] can't hand control to {target}: not found here");
                into = apps[index];
            }
            if (ControlSoftware.Blocking(apps, target, Kept) is { } blocking)
                return (null, false, $"[Power] not switching control: {blocking.Name} is running and has to be closed by hand");
            return (new SwitchPlan(apps, owner, into), false, null);
        }

        private static IReadOnlyList<ControlSwitchStep> StepsFor(SwitchPlan plan, string? target) =>
            ControlSoftware.Steps(plan.Apps, target, allyControls: AllyModel.Current != null, Kept);

        private static async Task<bool> SwitchAsync(string? target, bool force, IProgress<ControlSwitchStep>? progress = null, bool again = false)
        {
            var (plan, result, refusal) = await PrepareSwitchAsync(target, force, again);
            if (plan == null)
            {
                if (refusal != null) DebugLogger.Log(refusal);
                return result;
            }
            bool scarlett = target == null;
            var (apps, owner, into) = plan;
            var steps = new SwitchSteps(StepsFor(plan, target), progress);

            // The maker's software is the backend's to switch; the third-party apps ride along in the same prompt.
            var (others, endsGHelper) = ControlSoftware.OthersScript(apps, target, ControlApps.UserSid, Kept);
            // Taking the device also gives the access the frame counter and Enhanced sleep need (the player into
            // Performance Log Users, and on the Allys without an Xbox button the power button permission), so whoever
            // takes device control is never asked again for those. It can't fail the handoff (see HandoffScript).
            string access = scarlett ? Sleep.PowerButtonAccessService.HandoffScript() : "";
            string script = access.Length == 0 ? others : others.Length == 0 ? access : others + "\n" + access;
            bool makerOn = !scarlett && into.Maker;
            DebugLogger.Log($"[Power] handing control from {(ScarlettControl ? "Scarlett" : owner.Name)} to {(scarlett ? "Scarlett" : into.Name)}");
            steps.Reach(ControlSwitchStep.Approve);
            void OnStep(string marker) { if (ControlSoftware.StepFor(marker) is { } step) steps.Reach(step); }
            // Handing back works without a backend too: only Armoury Crate was ever switched off on such a device.
            if (!await (Backend?.SetOemSoftwareEnabledAsync(makerOn, scarlett, script, OnStep)
                ?? ArmouryCrateServices.SetEnabledAsync(makerOn, scarlettWidget: !makerOn, script, OnStep))) return false;
            if (target == ControlSoftware.GHelper)
            {
                // Still G-Helper's step: the handoff only asked its task to start it.
                steps.Reach(ControlSwitchStep.GHelperOn);
                await Task.Run(() => ControlApps.StartGHelperAsync());
            }
            if (endsGHelper && AllyModel.Current != null)
            {
                steps.Reach(ControlSwitchStep.Controls);
                await ResetAllyControlsAsync("G-Helper was ended");
            }
            steps.Reach(ControlSwitchStep.Finish);
            SettingsStore.Data.ScarlettPowerControl = scarlett;
            // With Scarlett in control: what it took the device from, so handing back goes there.
            SettingsStore.Data.DeviceControlApp = scarlett ? owner.Id : target;
            SettingsStore.Save();
            Backend?.ControlChanged();
            if (access.Length > 0) Sleep.PowerButtonAccessService.AccessChanged("Scarlett took device control");
            // CPU boost is Scarlett's only while it controls performance: the power plans get their own values back.
            if (!scarlett) CpuBoost.Release();
            await ControlApps.RefreshAsync();
            Reapply();
            ControlChanged?.Invoke(scarlett);
            _gameDispatcher?.TryEnqueue(() => CheckControlStatus(switched: true));
            return true;
        }

        /// <summary>
        /// Reports a switch's planned steps in order, each once, as they start. Reaching a step first reports the planned
        /// steps before it that weren't (a marker read too late, or a step with nothing to do), so every step shows, if
        /// only briefly. A step that isn't in the plan, or comes after one already reported, is ignored.
        /// </summary>
        private sealed class SwitchSteps
        {
            private readonly IReadOnlyList<ControlSwitchStep> _plan;
            private readonly IProgress<ControlSwitchStep>? _progress;
            private int _next;

            public SwitchSteps(IReadOnlyList<ControlSwitchStep> plan, IProgress<ControlSwitchStep>? progress)
            {
                _plan = plan;
                _progress = progress;
            }

            public void Reach(ControlSwitchStep step)
            {
                int index = -1;
                for (int i = _next; i < _plan.Count; i++) if (_plan[i] == step) { index = i; break; }
                for (; _next <= index; _next++) _progress?.Report(_plan[_next]);
            }
        }

        /// <summary>
        /// G-Helper was ended, or runs beside Scarlett and took the controller: an Ally's controls stay the way it left
        /// them (in mouse mode when no game was in front, with its own button mapping). Make them a gamepad again and
        /// write Scarlett's mapping. Logs one line, saying <paramref name="why"/>.
        /// </summary>
        private static async Task ResetAllyControlsAsync(string why)
        {
            if (AllyModel.Current == null) return;
            await Task.Run(() =>
            {
                try
                {
                    bool ok = AllyController.SetGamepadMode();
                    DebugLogger.Log($"[Power] {why}: controls back to gamepad mode {(ok ? "written" : "not written, controller not found")}");
                }
                catch (Exception ex) { DebugLogger.Log($"[Power] {why}: gamepad mode failed: {ex.Message}"); }
            });
            _gameDispatcher?.TryEnqueue(GameControllerMapping.Rewrite);
        }

        /// <summary>
        /// With Scarlett in control: why the other software is no longer switched off, or null when it still is. The
        /// maker's software can be switched back on behind Scarlett's back, and a third-party app can simply be started.
        /// Not on the UI thread.
        /// </summary>
        public static string? TakenBackReason()
        {
            var apps = ControlApps.Refresh();
            return Backend?.TakenBackReason()
                ?? (ControlSoftware.RunningThirdParty(apps, Kept) is { } app ? $"{app.Name} is running" : null);
        }

        /// <summary>
        /// Scarlett controls the device but the helper its handoff installed is an older one or gone (a Legion Go updated
        /// from Scarlett 0.2.4): choosing Scarlett again under Performance control runs the handoff again to renew it.
        /// </summary>
        internal static bool HelperNeedsRenewal => Supported && ScarlettControl && Backend?.HelperOutdated == true;

        /// <summary>Retaking control only makes sense while Scarlett has it, on a device it can control.</summary>
        private static bool CanRetake => Supported && ScarlettControl;

        /// <summary>
        /// Scarlett is still in control but something switched the other software back on: switch it off again (admin
        /// prompt), the same way taking control does. <paramref name="progress"/> as for <see cref="SwitchControlAsync"/>.
        /// </summary>
        public static async Task<bool> RetakeControlAsync(IProgress<ControlSwitchStep>? progress = null)
        {
            await ControlChange.WaitAsync();
            try
            {
                if (!Supported) return false;
                if (!ScarlettControl) return true;
                return await SwitchAsync(null, force: true, progress);
            }
            finally { ControlChange.Release(); }
        }

        /// <summary>
        /// The setting says Armoury Crate is in control, but it is switched off: a switch to Scarlett that didn't finish
        /// (Scarlett closed while the admin prompt was up). Nothing controls performance then. Only while the maker's
        /// software is the one that should have the device: under G-Helper or Handheld Companion it is off on purpose.
        /// Not on the UI thread.
        /// </summary>
        public static bool SwitchUnfinished()
        {
            if (!Supported) return false;
            var owner = ControlSoftware.Owner(ControlApps.Refresh(), SettingsStore.Data.DeviceControlApp, Kept);
            return owner.Maker && UnfinishedSwitch.NothingInControl(ScarlettControl, Backend?.OemSoftwareSwitchedOff() == true);
        }

        /// <summary>
        /// Finish a switch to Scarlett that didn't: Armoury Crate is already off, so only the setting changes (no admin
        /// prompt). Refuses unless Armoury Crate is still switched off.
        /// </summary>
        public static async Task<bool> FinishScarlettControlAsync()
        {
            await ControlChange.WaitAsync();
            try
            {
                if (ScarlettControl) return true;
                if (!Supported || Backend is not { } backend || !await Task.Run(() => SwitchUnfinished()))
                {
                    DebugLogger.Log("[Power] not finishing the switch: " + (Supported ? $"{OemSoftware} is no longer off" : UnavailableReason ?? "living-room PC"));
                    return false;
                }
                DebugLogger.Log($"[Power] finishing the switch: {OemSoftware} is already off, Scarlett takes control");
                // As a finished switch leaves it (SwitchAsync): handing back goes to the software the device was taken from.
                SettingsStore.Data.DeviceControlApp = ControlOwner.Id;
                SettingsStore.Data.ScarlettPowerControl = true;
                SettingsStore.Save();
                backend.ControlChanged();
                await ControlApps.RefreshAsync();
                Reapply();
                ControlChanged?.Invoke(true);
                _gameDispatcher?.TryEnqueue(() => CheckControlStatus(switched: true));
                return true;
            }
            finally { ControlChange.Release(); }
        }

        /// <summary>
        /// Switch Armoury Crate back on (admin prompt) after a switch that didn't finish. The setting already says it is
        /// in control, so <see cref="SetScarlettControlAsync"/> would do nothing; this runs the hand-back anyway: only
        /// the maker's software is switched on and gets its widget back, no other app is touched.
        /// </summary>
        public static async Task<bool> TurnOemSoftwareBackOnAsync()
        {
            await ControlChange.WaitAsync();
            try
            {
                if (ScarlettControl) return false;
                bool ok = await (Backend?.SetOemSoftwareEnabledAsync(true, scarlett: false, others: "")
                    ?? ArmouryCrateServices.SetEnabledAsync(true, scarlettWidget: false));
                DebugLogger.Log($"[Power] turning {OemSoftware} back on after an unfinished switch: {(ok ? "done" : "failed")}");
                if (!ok) return false;
                Backend?.ControlChanged();
                await ControlApps.RefreshAsync();
                Reapply();
                ControlChanged?.Invoke(false);
                _gameDispatcher?.TryEnqueue(() => CheckControlStatus(switched: true));
                return true;
            }
            finally { ControlChange.Release(); }
        }

        private static string ManualKey(Game? g, PowerSource s) => ProfileKey(g?.Key, s);

        /// <summary>A profile: a game's (by key) or the default (null), on one power source ("default|battery", "&lt;game key&gt;|plugged").</summary>
        private static string ProfileKey(string? gameKey, PowerSource s) => (gameKey ?? "default") + "|" + (s == PowerSource.Plugged ? "plugged" : "battery");

        // ── Power levels ────────────────────────────────────────────────
        // On a device with power levels of its own (LevelWatts.Device), a profile set to Silent, Performance or Turbo keeps
        // that level (ScarlettSettingsData.PowerLevelOf), and its limit is the level's watts as they are now: changing the
        // levels' preset or one level's watts in Settings moves every profile set to it. Elsewhere nothing here applies:
        // the limits are the watts saved, as always.

        /// <summary>A profile's saved limit (<paramref name="watts"/>) as it applies: its level's watts now, while it has one and isn't Manual.</summary>
        private static int Resolved(string? gameKey, PowerSource s, int watts)
        {
            if (watts <= 0 || LevelWatts.Device == null) return watts;
            string key = ProfileKey(gameKey, s);
            var levels = SettingsStore.Data.PowerLevelOf;
            if (levels == null || SettingsStore.Data.ManualPower.Contains(key) || !levels.TryGetValue(key, out var level)) return watts;
            return LevelWatts.Of(level) is int now and > 0 ? now : watts;
        }

        /// <summary>
        /// A profile's limit was just chosen: remember the level it stands for (none for Manual, Windows, or watts that are
        /// no level's). Saved by the caller.
        /// </summary>
        private static void RecordLevel(string? gameKey, PowerSource s, int watts)
        {
            if (LevelWatts.Device == null) return;
            string key = ProfileKey(gameKey, s);
            var levels = SettingsStore.Data.PowerLevelOf ??= new();
            string? level = watts > 0 && !SettingsStore.Data.ManualPower.Contains(key) ? LevelWatts.LevelAt(watts) : null;
            if (level != null) levels[key] = level;
            else levels.Remove(key);
        }

        /// <summary>A new Game preset starts from the normal limits: the game's profiles take the level the normal one has. Saved by the caller.</summary>
        internal static void CopyLevel(Game g, PowerSource s)
        {
            if (SettingsStore.Data.PowerLevelOf is not { } levels) return;
            if (levels.TryGetValue(ProfileKey(null, s), out var level)) levels[ProfileKey(g.Key, s)] = level;
            else levels.Remove(ProfileKey(g.Key, s));
        }

        /// <summary>
        /// A game preset copied to another game (GamePresets.CopyFrom): the copy's profiles take the power levels, Manual
        /// marks and last manual limits <paramref name="from"/>'s have, for both power sources. Saved by the caller.
        /// </summary>
        internal static void CopyProfile(Game from, Game to)
        {
            var d = SettingsStore.Data;
            foreach (var s in new[] { PowerSource.Battery, PowerSource.Plugged })
            {
                string source = ProfileKey(from.Key, s), target = ProfileKey(to.Key, s);
                if (d.PowerLevelOf is { } levels)
                {
                    if (levels.TryGetValue(source, out var level)) levels[target] = level;
                    else levels.Remove(target);
                }
                if (d.ManualPower.Contains(source)) { if (!d.ManualPower.Contains(target)) d.ManualPower.Add(target); }
                else d.ManualPower.Remove(target);
                if (d.LastManualWatts.TryGetValue(source, out var last)) d.LastManualWatts[target] = last;
            }
        }

        /// <summary>
        /// The power level the limit in force stands for: the one its profile was set to, else the one at its watts. Null
        /// for Manual, Windows (0), or a device without levels of its own (the backend then just writes the watts).
        /// </summary>
        private static string? LevelFor(Game? g, PowerSource s, int watts)
        {
            if (watts <= 0 || LevelWatts.Device == null) return null;
            string key = ProfileKey(g != null && GameWatts(g, s) >= 0 ? g.Key : null, s);
            if (SettingsStore.Data.ManualPower.Contains(key)) return null;
            var levels = SettingsStore.Data.PowerLevelOf;
            if (levels != null && levels.TryGetValue(key, out var level) && LevelWatts.Of(level) == watts) return level;
            return LevelWatts.LevelAt(watts);
        }

        /// <summary>The profile is in Manual mode (watts chosen by hand, even if they match a preset).</summary>
        public static bool IsManual(Game? g, PowerSource s) => SettingsStore.Data.ManualPower.Contains(ManualKey(g, s));

        public static void SetManual(Game? g, PowerSource s, bool manual)
        {
            var key = ManualKey(g, s);
            var list = SettingsStore.Data.ManualPower;
            if (manual == list.Contains(key)) return;
            if (manual) list.Add(key); else list.Remove(key);
            SettingsStore.Save();
        }

        /// <summary>The watts last chosen in Manual for this profile (0 if never).</summary>
        public static int LastManual(Game? g, PowerSource s) =>
            SettingsStore.Data.LastManualWatts.TryGetValue(ManualKey(g, s), out var w) ? w : 0;

        public static void RememberManual(Game? g, PowerSource s, int watts)
        {
            if (watts <= 0 || LastManual(g, s) == watts) return;
            SettingsStore.Data.LastManualWatts[ManualKey(g, s)] = watts;
            SettingsStore.Save();
        }

        private static string PresetName(string name) => name switch { "Silent" => L10n.Get("Silent"), "Performance" => L10n.Get("Performance"), "Turbo" => L10n.Get("Turbo"), _ => name };

        /// <summary>"Armoury Crate", "Silent · 13 W", "21 W"… (in Armoury Crate mode: just the mode name).</summary>
        public static string Describe(int watts)
        {
            if (watts <= 0) return ScarlettControl ? L10n.Get("NotSet") : "Don't change";
            if (!ScarlettControl) return ModeFor(watts);
            // A device with power levels of its own names them by Scarlett's levels: its maker's modes aren't what they are.
            if (LevelWatts.Device != null) return LevelWatts.LevelAt(watts) is { } level ? $"{L10n.Get(LevelWatts.NameKey(level))} · {watts} W" : $"{watts} W";
            foreach (var (name, w) in Presets) if (w == watts) return $"{PresetName(name)} · {w} W";
            return $"{watts} W";
        }

        /// <summary>Step through 0 (not set), then this model's range (<see cref="MinWatts"/>…<see cref="MaxWatts"/>) — or, in Armoury Crate mode, its modes (Silent / Performance / Turbo).</summary>
        public static int Step(int watts, int dir)
        {
            if (!ScarlettControl)
            {
                int[] modes = Presets.Select(preset => preset.Watts).Prepend(0).ToArray();
                int i = Array.FindLastIndex(modes, m => m <= Math.Max(0, watts));
                return modes[Math.Clamp(i + dir, 0, modes.Length - 1)];
            }
            return PowerLimitRules.Step(watts, dir, MinWatts, MaxWatts);
        }

        /// <summary>Step a per-game value: -1 (use default) → 0 (Armoury Crate) → this model's range of watts.</summary>
        public static int StepGame(int watts, int dir) =>
            watts < 0 ? (dir > 0 ? 0 : -1) : watts == 0 ? (dir > 0 ? Step(0, 1) : -1) : Step(watts, dir);

        /// <summary>
        /// The game's own limit for a power source (its Game preset's, while that is on), or -1 to use the default. One
        /// saved below this model's floor (on a model with a lower one) is the floor: what is written for it.
        /// </summary>
        public static int GameWatts(Game g, PowerSource s) =>
            PowerLimitRules.AsApplied(Resolved(g.Key, s, GamePresets.Watts(g, s)), MinWatts);

        /// <summary>The default limit for a power source; one saved below this model's floor is the floor, as <see cref="GameWatts"/>.</summary>
        public static int DefaultWatts(PowerSource s) =>
            PowerLimitRules.AsApplied(Resolved(null, s, s == PowerSource.Battery ? SettingsStore.Data.DefaultWattsBattery : SettingsStore.Data.DefaultWattsPlugged), MinWatts);

        /// <summary>What actually applies for this game on this power source.</summary>
        public static int EffectiveWatts(Game? g, PowerSource s) =>
            g != null && GameWatts(g, s) is int w && w >= 0 ? w : DefaultWatts(s);

        /// <summary>Game preset is on for this game: its own settings apply while it runs (GamePresets).</summary>
        public static bool HasProfile(Game g) => GamePresets.IsOn(g);

        /// <summary>
        /// The game's own limit for a power source, kept in its Game preset (-1: the default there). A limit for a game whose
        /// preset is off turns it on. The frame rate limit that applies now may be another after that. Without
        /// <paramref name="apply"/> it is only saved (a preset edited from Home while its game isn't in force).
        /// </summary>
        public static void SetGameWatts(Game g, PowerSource s, int watts, bool apply = true)
        {
            // The player's own change, held back in a theme preview (docs/theme-packages.md, section 4); what Scarlett
            // applies by itself (Reapply) goes on.
            if (ThemePreview.Holds(PreviewGate.Power)) return;
            // The level the limit stands for: before it is saved for a preset that is on, after for one this turns on (its
            // new profiles take the normal levels first, GamePresets.TurnOn). A preset that stays off is left as it is.
            bool wasOn = GamePresets.IsOn(g);
            if (wasOn) RecordLevel(g.Key, s, watts);
            GamePresets.SetWatts(g, s, watts);
            if (!wasOn && GamePresets.IsOn(g))
            {
                RecordLevel(g.Key, s, watts);
                SettingsStore.Save();
            }
            // A limit chosen by hand puts the profile back to Manual at that limit (a new preset copied the default's way).
            DynamicPowerControl.ToManual(g, s);
            if (!apply) return;
            Reapply();
            FrameLimit.Apply();
        }

        public static void SetDefaultWatts(PowerSource s, int watts)
        {
            if (ThemePreview.Holds(PreviewGate.Power)) return;
            if (s == PowerSource.Battery) SettingsStore.Data.DefaultWattsBattery = watts;
            else SettingsStore.Data.DefaultWattsPlugged = watts;
            RecordLevel(null, s, watts);
            SettingsStore.Save();
            // A limit chosen by hand puts the profile back to Manual at that limit.
            DynamicPowerControl.ToManual(null, s);
            GamePresets.NormalPowerChanged(); // presets whose power follows the normal settings follow it to Manual
            Reapply();
        }

        /// <summary>"15 W · 25 W plugged in", "Default", …</summary>
        public static string Summary(Game g)
        {
            if (!ScarlettControl) return OemSoftware;
            int b = GameWatts(g, PowerSource.Battery), p = GameWatts(g, PowerSource.Plugged);
            if (b < 0 && p < 0) return L10n.Get("Default");
            string B(int w) => w < 0 ? L10n.Get("Default").ToLowerInvariant() : Describe(w);
            return b == p ? Describe(b) : $"{B(b)} {L10n.Get("OnBatteryLower")} · {B(p)} {L10n.Get("PluggedInLower")}";
        }

        /// <summary>
        /// The whole device's draw as the power rows show it, beside the limit Scarlett applies when it controls power:
        /// "Limit 13 W · device 21.4 W", else "21.4 W" ("≈21.4" for an estimate). Null without a reading (plugged in). UI thread.
        /// </summary>
        internal static string? DrawText(double? draw, bool estimated = false) =>
            draw is not double d ? null
            : ScarlettControl && Supported && _applied > 0 ? L10n.Format("Limit0Device1", _applied, DrawNumber(d, estimated))
            : $"{DrawNumber(d, estimated)} W";

        /// <summary><see cref="DrawText(double?, bool)"/> for <see cref="DeviceDrawEstimate"/>. UI thread.</summary>
        internal static string? DeviceDrawText() => DeviceDrawEstimate is { } d ? DrawText(d.Watts, d.Estimated) : null;

        /// <summary>A whole-device draw as shown: "14.2", or "≈14.2" where it is an estimate (APU + rest of the device).</summary>
        internal static string DrawNumber(double watts, bool estimated) => (estimated ? "≈" : "") + watts.ToString("0.0");

        /// <summary>
        /// The whole device's draw as the overlay shows it: the estimate the shared metrics last worked out (APU now + the
        /// rest of the device, see DeviceDraw) while they are being read (the overlay or the menu open, a way of control
        /// running), else the battery's own reading. Null without a reading (plugged in). Any thread.
        /// While the metrics are being read they took the battery's reading too, about a second ago: that one is shown
        /// rather than asking the battery again, which the menu's rows did on the UI thread every second (a call into the
        /// battery driver, up to a few ms at 7 W). The figure is the same (rounded to 0.1 W, as it is shown).
        /// </summary>
        internal static (double Watts, bool Estimated)? DeviceDrawEstimate =>
            CommandCenterBridge.Metrics.LastDraw is { } last && DateTime.UtcNow - last.At <= EstimateFresh
                ? last.Estimate is double e ? (e, true) : last.Device is double device ? (device, false) : null
                : SystemDrawWatts is double raw ? (raw, false) : null;

        /// <summary>How old the metrics' estimate may be for <see cref="DeviceDrawEstimate"/> (they are read about once a second while in use).</summary>
        private static readonly TimeSpan EstimateFresh = TimeSpan.FromSeconds(3);

        /// <summary>Whole-device power draw from the battery sensor (only while on battery). The raw reading: see <see cref="DeviceDrawEstimate"/> for what is shown.</summary>
        public static double? SystemDrawWatts
        {
            get
            {
                try
                {
                    var r = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                    return r.ChargeRateInMilliwatts is int mw && mw < 0 ? -mw / 1000.0 : null;
                }
                catch { return null; }
            }
        }

        public static void Reapply()
        {
            if (SentToUi(Reapply)) return;
            _applied = -1;
            // The next apply goes the full way, also into a way of control (fan mode and control changes rely on it).
            _appliedDynamic = false;
            Tick();
        }

        /// <summary>
        /// DynamicPowerControl chose another limit (UI thread): apply it now rather than at the next 2 s tick.
        /// </summary>
        internal static void DynamicMoved() => Tick();

        /// <summary>
        /// How long a way's limit must have been in force before Dynamic's rule judges it: the frame rate is read over
        /// the last second of frames (FrameWindow), and a quarter of a second is left for the chip to follow the write.
        /// </summary>
        internal static readonly TimeSpan DynamicSettle = TimeSpan.FromMilliseconds(1250);

        /// <summary>
        /// Whether <paramref name="chosen"/>, the limit a way last chose, is in force and has stood long enough at
        /// <paramref name="at"/> for the frame rate read then to be its own (PowerWays.MayDecide). Not while the backend
        /// is still applying it: a plan switch under way, or a write the helper has not answered (after a read-back as
        /// written MarkApplied starts the time over), and not after a write that was not read back as written, until a
        /// later check finds the limit in place. UI thread.
        /// </summary>
        internal static bool DynamicLimitStands(int chosen, DateTime at) =>
            LimitInForce
            && PowerWays.MayDecide(chosen, _applied, at - _limitSince, DynamicSettle);

        /// <summary>The limit asked for is the chip's now: no plan switch under way, no write on its way, and read back where the backend reads back.</summary>
        internal static bool LimitInForce => Backend is { Busy: false, WritePending: false, LimitConfirmed: true };

        /// <summary>When the limit in force was last written or confirmed (UI thread): readings from before it are the old limit's.</summary>
        internal static DateTime LimitSince => _limitSince;

        /// <summary>
        /// The process in front when it is not a listed program of a game added by hand but was started by one (the
        /// launcher stays open while another program draws the game): that process and the game's key. Worked out when
        /// the foreground changes (OnForegroundChanged), never per tick. UI thread.
        /// </summary>
        private static (int Pid, string Key)? _frontChild;

        /// <summary>
        /// Whether process <paramref name="pid"/> is one of <paramref name="game"/>'s: as the running-games watch has it,
        /// or the process in front that a hand-added game's listed program started. UI thread.
        /// </summary>
        internal static bool IsProcessOf(Game game, int pid) =>
            (Running.TryGetValue(pid, out var entry) && Array.Exists(entry.Games, g => g.Key == game.Key))
            || (_frontChild is { } child && child.Pid == pid && child.Key == game.Key);

        /// <summary>The processes of <paramref name="game"/> known now (as <see cref="IsProcessOf"/> counts them). UI thread.</summary>
        internal static HashSet<int> ProcessIdsOf(Game game)
        {
            var pids = new HashSet<int>();
            foreach (var (pid, entry) in Running)
                if (Array.Exists(entry.Games, g => g.Key == game.Key)) pids.Add(pid);
            if (_frontChild is { } child && child.Key == game.Key) pids.Add(child.Pid);
            return pids;
        }

        /// <summary>Run <paramref name="action"/> on the UI thread (DynamicPowerControl's samples come back this way). False once there is none.</summary>
        internal static bool OnUi(Action action) => _gameDispatcher is { } ui && ui.TryEnqueue(() => action());

        private static int? _overrideWatts, _overrideRejected;
        // What was last said about the override's writes: logged again only when the firmware's answer changes.
        private static string? _overrideReported;
        private static volatile Sleep.LimitWrite? _lastLimitWrite;

        /// <summary>The override in force (UI thread), and the lower one the firmware rejected before it, if any.</summary>
        internal static int? OverrideWatts => _overrideWatts;
        internal static int? OverrideRejectedWatts => _overrideRejected;
        /// <summary>The backend's last write of the limits and the firmware's answers (Ally only; any thread).</summary>
        internal static Sleep.LimitWrite? LastLimitWrite => _lastLimitWrite;

        /// <summary>
        /// A limit that wins over every other while set (per-game and default limits, battery or plugged in, the idle
        /// limit with suspended games, the periodic re-write): Enhanced sleep's download mode holds the device low with the
        /// screen off. Only this override may go below <see cref="StandardMinWatts"/>, and only on a backend with
        /// <see cref="IPowerBackend.LowerDarkLimit"/>; elsewhere it is raised to <see cref="StandardMinWatts"/>. Null goes back to
        /// normal. Only applies under Scarlett control.
        /// </summary>
        internal static void SetOverrideWatts(int? watts)
        {
            if (SentToUi(() => SetOverrideWatts(watts))) return;
            if (watts is int low && low < StandardMinWatts)
                watts = Backend?.LowerDarkLimit == true ? Math.Max(low, Sleep.DarkLimit.Lowest) : StandardMinWatts;
            if (_overrideWatts == watts) return;
            _overrideWatts = watts;
            _overrideRejected = null;
            _overrideReported = null;
            DebugLogger.Log($"[Power] override: {(watts is int w ? w + " W" : "off")}");
            Reapply();
        }

        /// <summary>
        /// The backend wrote the limits (its write thread). While the override is set: say once what the firmware answered
        /// to it, call out a rejection, and fall back to <see cref="StandardMinWatts"/> for the rest of the override when a value
        /// below it is rejected (the periodic re-write would otherwise keep asking for it).
        /// </summary>
        internal static void LimitWritten(Sleep.LimitWrite write)
        {
            _lastLimitWrite = write;
            if (_overrideWatts == null)
            {
                ReportLowWrite(write);
                return;
            }
            if (_gameDispatcher is not { } ui) return;
            ui.TryEnqueue(() =>
            {
                try { OnOverrideWritten(write); }
                catch (Exception ex) { DebugLogger.Log($"[Power] handling a limit write failed: {ex.Message}"); }
            });
        }

        // What was last said about a manual limit below the standard floor; null while the limit is at or above it.
        private static string? _lowWriteReported;

        /// <summary>
        /// A manual limit below <see cref="StandardMinWatts"/> (5 or 6 W on a Z2 Extreme Ally) was written: say what the
        /// firmware answered, once per answer and again each time such a limit is chosen anew. There is no read-back, so
        /// this line is all that tells whether the firmware took it. On the backend's write thread; nothing is done for a
        /// limit at or above the standard floor.
        /// </summary>
        private static void ReportLowWrite(Sleep.LimitWrite write)
        {
            if (write.Asked >= StandardMinWatts)
            {
                _lowWriteReported = null;
                return;
            }
            string said = $"{write.Asked} W, {write.Describe()}";
            if (said == _lowWriteReported) return;
            _lowWriteReported = said;
            // Asked below what this model takes (a limit from a model with a lower floor): what was written is its floor.
            DebugLogger.Log(write.Sustained > write.Asked
                ? $"[Power] asked {write.Asked} W, below this model's lowest: raised to it, {write.Describe()}"
                : $"[Power] a limit below {StandardMinWatts} W: asked {said}{(write.Accepted ? "" : " (the firmware did not take it)")}");
        }

        private static void OnOverrideWritten(Sleep.LimitWrite write)
        {
            if (_overrideWatts is not int asked || write.Asked != asked) return;
            if (write.Accepted || asked >= StandardMinWatts)
            {
                string said = write.Describe();
                if (_overrideReported == said) return;
                _overrideReported = said;
                DebugLogger.Log(write.Accepted
                    ? $"[Sleep] power: asked {asked} W, {said} (no read-back: the firmware's answer is all there is)"
                    : $"[Sleep] power: the firmware rejected {asked} W ({said})");
                return;
            }
            DebugLogger.Log($"[Sleep] power: the firmware rejected {asked} W ({write.Describe()}); using {StandardMinWatts} W until download mode ends");
            _overrideWatts = StandardMinWatts;
            _overrideReported = null;
            _overrideRejected = asked;
            Reapply();
        }

        /// <summary>
        /// What is applied, the way in force and everything DynamicPowerControl keeps are read and written without locks,
        /// on the UI thread. Every caller is on it today (the timer, the foreground and Quick Resume notices through the
        /// dispatcher, the sleep flow, the menu and the widget's commands); this sends a call from anywhere else there,
        /// so a later caller can't break that by accident. True when it did: the caller returns.
        /// </summary>
        private static bool SentToUi(Action action)
        {
            if (_gameDispatcher is not { HasThreadAccess: false } ui) return false;
            ui.TryEnqueue(() => action());
            return true;
        }

        /// <summary>
        /// Scarlett is closing (MainWindow.ShutDown, UI thread, after sleep's way out of download mode has cleared its
        /// override): the limit asked for last is written on the backend's own thread, and the exit would otherwise cut
        /// it, leaving download mode's dark limit in the firmware until the next start. Waits for it up to
        /// <paramref name="limit"/>; a write still under way then is left to the next start, which writes the limit anyway.
        /// </summary>
        internal static void WaitForWrite(TimeSpan limit)
        {
            if (Backend is not { } backend) return;
            try
            {
                var pending = backend.PendingWrite;
                if (pending.IsCompleted) return;
                var waited = System.Diagnostics.Stopwatch.StartNew();
                if (pending.Wait(limit)) DebugLogger.Log($"[Power] Scarlett is closing: the limit's write finished after {waited.ElapsedMilliseconds} ms");
                else DebugLogger.Log($"[Power] Scarlett is closing: the limit is still being written after {limit.TotalSeconds:0.#} s; the next start writes it again");
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] closing: {ex.Message}"); }
        }

        private static void Tick()
        {
            if (SentToUi(Tick)) return;
            if (Backend is not { Busy: false } backend) return;
            if (!Supported)
            {
                // The living-room profile on a device with power control: give back what was applied and stay out.
                if (_applied > 0) backend.Restore();
                _applied = -1;
                _appliedDynamic = false;
                if (_wayInForce) { _wayInForce = false; DynamicPowerControl.Stop(WayReason.NoControl); }
                return;
            }
            var source = Source;
            if (!ScarlettControl)
            {
                // Armoury Crate is in charge. It can't be switched from outside (it ignores power-plan changes and
                // its settings), so Scarlett doesn't touch power at all here; per-game limits need Scarlett control.
                if (_applied > 0) { DebugLogger.Log($"[Power] {backend.OemSoftware} in charge"); backend.Restore(); }
                _applied = -1;
                _appliedDynamic = false;
                if (_wayInForce) { _wayInForce = false; DynamicPowerControl.Stop(WayReason.NoControl); }
                return;
            }
            int target = EffectiveWatts(ForegroundGame, source);
            // The level it stands for, if any: a device with levels of its own may run one differently (in its maker's mode).
            string? level = LevelFor(ForegroundGame, source, target);
            // A suspended game no longer owns its per-game limit. Keep the handheld at idle power while
            // Scarlett is in front, and go back to the normal profile when another app takes the screen. Not on a device
            // whose power levels hold over Home (IPowerLevels.HoldsOverHome): there the level chosen over Home is what the
            // player sees (the Legion's power button takes its colour from it), so it applies over Home too.
            if (ForegroundGame == null && GameSession.IsForeground(App.MainHwnd) && QuickResume.HasSuspendedGames && LevelWatts.Device is not { HoldsOverHome: true })
            {
                target = StandardMinWatts;
                level = null;
            }
            // A way of control (Dynamic, Battery life) chooses the limit itself while it is at work. A profile on Manual
            // costs one settings read here. Held off while the override is set.
            bool dynamic = false;
            if (_overrideWatts == null)
            {
                if (DynamicPowerControl.Limit(ForegroundGame, source, target) is int moved) { target = moved; level = null; dynamic = true; }
                _wayInForce = dynamic;
            }
            else if (_wayInForce) { _wayInForce = false; DynamicPowerControl.Stop(WayReason.Override); }
            // The lowest limit written is this model's; only the override may go below it (SetOverrideWatts allows that
            // only where the backend can).
            int floor = MinWatts;
            if (_overrideWatts is int forced) { target = forced; floor = Math.Min(forced, MinWatts); level = null; }
            // Whether to write, and how (PowerApply.Decide): a move inside a way waits for the backend's gap between such
            // writes (_applied stays, so a later tick tries again), and leaving a way goes the full way.
            var at = DateTime.UtcNow;
            var step = PowerApply.Decide(target, source == _appliedSource, level == _appliedLevel, dynamic, _applied, _appliedDynamic,
                at - _lastApply, backend.Enforce);
            if (!step.Write) return;
            bool changed = step.Changed, move = step.Move;

            if (target > 0)
            {
                if (dynamic) backend.ApplyDynamic(target, source, step.Entering, changed, floor);
                else backend.Apply(target, source, changed, floor, level);
            }
            else if (_applied > 0)
            {
                DebugLogger.Log($"[Power] back to {backend.OemSoftware}");
                backend.Restore();
            }
            _applied = target;
            _appliedSource = source;
            _appliedLevel = level;
            _appliedDynamic = dynamic;
            _lastApply = DateTime.UtcNow;
            if (changed)
            {
                // LimitHold starts over at every limit, moves inside a way too: its window needs the same limit for 20 s
                // + 30 s, which is what keeps it from raising false alarms while Dynamic or Battery life moves the limit.
                _limitSince = DateTime.UtcNow;
                // A finding about another limit says nothing about this one.
                if (LimitNotHolding is { } finding && finding.Limit != WrittenLimit(target)) LimitNotHolding = null;
                // A move inside a way is DynamicPowerControl's to log, and nothing else changes for those listening.
                if (!move)
                {
                    DebugLogger.Log($"[Power] {(ForegroundGame?.Name ?? "default")} {SourceName(source)}: {Describe(target)}{(dynamic ? " (set by " + PowerWays.Id(DynamicPowerControl.Way(ForegroundGame, source)) + ")" : "")}");
                    Changed?.Invoke();
                }
            }
        }

        // ── Is the limit held? ──────────────────────────────────────────

        /// <summary>When the limit applied (or its mode or power source) last changed, or a mode switch finished.</summary>
        private static DateTime _limitSince = DateTime.UtcNow;
        private static readonly LimitHold Hold = new();
        private static int _holdSampling;
        private static PerformanceCounter? _apuCounter;
        private static bool _apuCounterMissing;

        /// <summary>
        /// The limit Scarlett writes was found not to hold (LimitHold): what was drawn instead, for the Performance card
        /// to say. Null until then, after a window where it held, and when the limit changes.
        /// </summary>
        internal static LimitVerdict? LimitNotHolding { get; private set; }

        /// <summary>
        /// The firmware isn't taking the limit (a Legion Go after a resume from hibernate), or holds it at the edge of a range
        /// it narrowed by itself (<see cref="LimitRefusal.Restricted"/>): for the Power card. Null while it takes the limit.
        /// </summary>
        internal static LimitRefusal? LimitNotApplied { get; private set; }

        /// <summary>
        /// The limit asked for is not what the chip runs at right now (a Legion Go's firmware doesn't take it, or a recovery
        /// is under way). For a way that moves the limit (Dynamic, Battery life): hold while true. Any thread.
        /// </summary>
        internal static bool LimitUncertain => Backend?.LimitUncertain ?? false;

        /// <summary>
        /// The limit was found not applied, once per episode, or held lower or higher after the firmware's range changed,
        /// once per held value (UI thread): for a notification.
        /// </summary>
        internal static event Action<LimitRefusal>? LimitRefused;

        /// <summary>The finding last handed to <see cref="SetLimitNotApplied"/>, before the UI thread has taken it. Under <see cref="RefusalGate"/>.</summary>
        private static LimitRefusal? _refusalAsked;
        private static readonly object RefusalGate = new();

        /// <summary>
        /// The backend's finding, from any thread: null when the limit is applied again or no longer wanted. Taken on the
        /// UI thread, as the limit check's verdicts are, in the order the findings were handed in; the same finding again
        /// changes nothing unless it is to be announced. Only a finding that appears, goes, names another mode or another
        /// held limit (which also covers a restriction turning into a refusal and back) is logged and raises
        /// <see cref="Changed"/>: one that differs only in watts, the range or the limits read replaces it quietly, since a
        /// limit can move every 2 s and everything listening would redraw at each move.
        /// </summary>
        internal static void SetLimitNotApplied(LimitRefusal? refusal, bool announce)
        {
            void Set()
            {
                var had = LimitNotApplied;
                LimitNotApplied = refusal;
                bool changed = (had == null) != (refusal == null)
                    || (had != null && refusal != null && (had.Mode != refusal.Mode || had.Held != refusal.Held));
                if (changed)
                {
                    DebugLogger.Log(refusal is not { } r ? "[Power] the limit is applied again"
                        : r.Restricted
                            ? $"[Power] the {r.Watts} W limit is held at {r.Held} W: the firmware allows {r.RangeMin?.ToString() ?? "?"}–{r.RangeMax?.ToString() ?? "?"} W now"
                            : $"[Power] the {r.Watts} W limit is not applied: the firmware reads {r.Sustained?.ToString() ?? "?"}/{r.SlowBoost?.ToString() ?? "?"}/{r.FastBoost?.ToString() ?? "?"} W, "
                                + (r.Mode != null ? $"the maker's {r.Mode} mode is in force" : "the maker's mode couldn't be set either"));
                    Changed?.Invoke();
                }
                if (announce && refusal != null) LimitRefused?.Invoke(refusal);
            }
            // Compared with the last finding handed in, not the one the UI thread has taken so far, and queued under the
            // lock: a clear that follows a finding still on its way is not dropped, and they arrive in order.
            lock (RefusalGate)
            {
                if (Equals(refusal, _refusalAsked) && !(announce && refusal != null)) return;
                _refusalAsked = refusal;
                if (_gameDispatcher is { } ui) ui.TryEnqueue(Set);
                else Set();
            }
        }

        /// <summary>
        /// Every 2 s (UI thread): whether the limit written is held, on the Allys and the Legion Go line-up while Scarlett
        /// controls power and a game is in front, on battery or plugged in. Both write all three limits equal (AllyPower,
        /// LegionPower in Lenovo's Custom mode), so the APU stays near the limit when it holds; Windows' "Apu Power" energy
        /// meter reads on a Go 2 as on an Ally. Plugged in only the APU meter counts: the battery then gives only what the
        /// charger doesn't, so without the meter there is nothing to check. The readings are taken off the UI thread (the
        /// energy meter's first read can be slow).
        /// </summary>
        private static void WatchLimit()
        {
            if (Backend is not ({ } backend and (AllyPower or LegionPower))) return;
            var now = DateTime.UtcNow;
            bool eligible = Supported && ScarlettControl && !backend.Busy && _applied > 0 && _overrideWatts == null
                && ForegroundGame != null && !GameSession.IsForeground(App.MainHwnd);
            if (!eligible)
            {
                lock (Hold) Hold.Reset();
                return;
            }
            if (Interlocked.Exchange(ref _holdSampling, 1) == 1) return;
            // The limit as the backend wrote it: what the draw is held to, should the one asked for be outside the range.
            int limit = WrittenLimit(_applied);
            bool onBattery = Source == PowerSource.Battery;
            var since = _limitSince;
            var ui = _gameDispatcher;
            _ = Task.Run(() =>
            {
                try
                {
                    var sample = new DrawSample(now, limit, since, true, ApuWatts(), onBattery ? SystemDrawWatts : null);
                    LimitVerdict? verdict;
                    lock (Hold) verdict = Hold.Add(sample);
                    if (verdict is { } v) ui?.TryEnqueue(() => OnLimitVerdict(v));
                }
                catch (Exception ex) { DebugLogger.Log($"[Power] limit check failed: {ex.Message}"); }
                finally { Volatile.Write(ref _holdSampling, 0); }
            });
        }

        /// <summary>
        /// The limit the backend writes for <paramref name="watts"/>: inside this model's range (a limit saved on another
        /// model, or the frozen-games 7 W, is never below this model's floor here, but the top end differs by model too).
        /// </summary>
        private static int WrittenLimit(int watts) => PowerLimitRules.Written(watts, MinWatts, MaxWatts);

        /// <summary>The APU's power from Windows' energy meter (W), or null where it has none. Off the UI thread.</summary>
        private static double? ApuWatts()
        {
            if (_apuCounterMissing) return null;
            try
            {
                _apuCounter ??= new PerformanceCounter("Energy Meter", "Power", "apu power", readOnly: true);
                return _apuCounter.NextValue() / 1000.0;
            }
            catch (Exception ex)
            {
                _apuCounterMissing = true;
                _apuCounter = null;
                DebugLogger.Log($"[Power] no APU power reading ({ex.Message}): the limit check uses the whole device's draw");
                return null;
            }
        }

        private static void OnLimitVerdict(LimitVerdict verdict)
        {
            // A verdict about a limit no longer applied says nothing.
            if (verdict.Limit != WrittenLimit(_applied)) return;
            string what = verdict.Kind == DrawKind.Apu ? "the APU" : "the whole device";
            if (!verdict.Holding)
            {
                bool first = LimitNotHolding is not { } had || had.Limit != verdict.Limit;
                LimitNotHolding = verdict;
                if (first)
                {
                    DebugLogger.Log($"[Power] the {verdict.Limit} W limit isn't holding: {what} averaged {verdict.Average:0.0} W over "
                        + $"{LimitHold.Window.TotalSeconds:0} s ({verdict.Samples} samples); last write: {_lastLimitWrite?.Describe() ?? "none seen"}");
                    Changed?.Invoke();
                }
            }
            else if (LimitNotHolding != null)
            {
                LimitNotHolding = null;
                DebugLogger.Log($"[Power] the {verdict.Limit} W limit is holding again: {what} averaged {verdict.Average:0.0} W");
                Changed?.Invoke();
            }
        }

        /// <summary>Restores a temporary Windows plan left by a previous living-room preview.</summary>
        internal static void RestoreDesktopPreviewPlan()
        {
            const string key = "DesktopPowerPlanRestore";
            try
            {
                var values = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                if (!values.TryGetValue(key, out var saved) || saved is not string text) return;
                var ids = text.Split('/');
                if (ids.Length == 2 && Guid.TryParse(ids[0], out var previous) && Guid.TryParse(ids[1], out var applied))
                {
                    if (AllyPower.ActivePlan() is not Guid current) return;
                    if (current == applied && !AllyPower.SetActivePlan(previous)) return;
                }
                values.Remove(key);
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] Desktop preview plan recovery failed: {ex.Message}"); }
        }

        // ── Which game is running? ──────────────────────────────────────

        private static DispatcherQueue? _gameDispatcher;
        private static DispatcherQueueTimer? _scanTimer;
        /// <summary>Every game with how its processes are recognised: its folder, and for games added by hand their exact programs.</summary>
        private static (Game Game, string? Directory, IReadOnlyList<string> Programs)[] _gameCatalog = Array.Empty<(Game, string?, IReadOnlyList<string>)>();
        private static HashSet<string> _gameKeys = new();
        private static readonly Dictionary<int, RunningEntry> Running = new();

        /// <summary>
        /// A game process Scarlett watches. A real <see cref="Process"/> when its handle could be opened (an Exited event
        /// removes it the moment it ends); a light handle only when the full one was denied — a game running above
        /// Scarlett's integrity (an anti-cheat launch) — checked through its exit code instead.
        /// </summary>
        private sealed class RunningEntry
        {
            public Process? Process;
            public IntPtr Handle;
            public Game[] Games = Array.Empty<Game>();

            public bool HasExited
            {
                get
                {
                    if (Process != null)
                    {
                        try { return Process.HasExited; }
                        catch (Exception) { return false; } // not readable: the scan and the exit event decide
                    }
                    if (Handle == IntPtr.Zero) return true;
                    return OpenNowRules.Ended(GetExitCodeProcess(Handle, out uint code), code);
                }
            }

            public void Dispose()
            {
                Process?.Dispose();
                if (Handle != IntPtr.Zero) { CloseHandle(Handle); Handle = IntPtr.Zero; }
            }
        }

        /// <summary>
        /// The library games running now. Each process is checked first through the handle Scarlett already holds on it
        /// (<see cref="DropGone"/>), so a game that ended since (its exit not handled yet) isn't listed. UI thread; read when
        /// Quick access's Game tab is built, not polled.
        /// </summary>
        internal static Game[] RunningGames()
        {
            DropGone();
            return Running.Values.SelectMany(entry => entry.Games)
                .Where(game => _gameKeys.Contains(game.Key) && !QuickResume.IsSuspended(game.Key))
                .DistinctBy(game => game.Key).OrderByDescending(game => game.LastPlayed).ToArray();
        }

        /// <summary>
        /// Drops the running games whose processes have ended, read through the handles Scarlett holds on them (one call
        /// each, no scan): their exit events normally do it, this covers one not handled yet. Called where running is read
        /// for display or acted on (Quick access's lists, Home's Play / Return to game, a press that would switch to a
        /// game), never on a timer. UI thread.
        /// </summary>
        internal static void DropGone()
        {
            List<int>? gone = null;
            foreach (var (pid, entry) in Running)
            {
                bool exited;
                try { exited = entry.HasExited; }
                catch (Exception) { exited = false; } // not readable: the scan and the exit event decide, as before
                if (exited) (gone ??= new()).Add(pid);
            }
            if (gone == null) return;
            foreach (var pid in gone)
            {
                DebugLogger.Log($"[Running] dropped {string.Join(", ", Running[pid].Games.Select(g => g.Name))} (process {pid}): process gone");
                RemoveRunning(pid);
            }
            SelectRunningGame();
        }
        /// <summary>
        /// Every library app with how its processes are recognised, as games are (<see cref="_gameCatalog"/>): the same
        /// scan finds them, so knowing which apps run costs no timer or scan of its own.
        /// </summary>
        private static (Game Game, string? Directory, IReadOnlyList<string> Programs)[] _appCatalog = Array.Empty<(Game, string?, IReadOnlyList<string>)>();
        private static HashSet<string> _appKeys = new();
        /// <summary>Library apps' processes as the last scan found them, with what each was when found (to tell it still runs).</summary>
        private static Dictionary<int, (string? Path, string? Family, Game[] Apps)> _runningAppProcesses = new();

        /// <summary>
        /// The library apps running now, as the game scan last found them (every 15 s), by name. A process found then is
        /// checked to be still running and still the same program before its app counts (DescribeProcess reads an ended
        /// process as nothing, even while something still holds it open), so an app closed since isn't listed, and its
        /// process is forgotten until the next scan finds it again. UI thread; for Quick access's Resume list, read when
        /// its Game tab is built, not polled.
        /// </summary>
        internal static Game[] RunningApps()
        {
            var found = new List<Game>();
            var confirmed = new HashSet<string>();
            List<int>? gone = null;
            foreach (var (pid, entry) in _runningAppProcesses)
            {
                var apps = entry.Apps.Where(app => _appKeys.Contains(app.Key) && !confirmed.Contains(app.Key)).ToArray();
                if (apps.Length == 0) continue;
                var (path, family) = DescribeProcess(pid);
                bool same = (entry.Path != null && string.Equals(path, entry.Path, StringComparison.OrdinalIgnoreCase))
                    || (entry.Path == null && entry.Family != null && string.Equals(family, entry.Family, StringComparison.OrdinalIgnoreCase));
                if (!same)
                {
                    (gone ??= new()).Add(pid);
                    continue;
                }
                foreach (var app in apps)
                    if (confirmed.Add(app.Key)) found.Add(app);
            }
            if (gone != null)
                foreach (var pid in gone)
                    if (_runningAppProcesses.Remove(pid, out var entry))
                        DebugLogger.Log($"[Running] dropped {string.Join(", ", entry.Apps.Select(a => a.Name))} (process {pid}): process gone");
            return found.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        private static readonly ConcurrentDictionary<int, ProcessDescription> Descriptions = new();
        private readonly record struct ProcessDescription(string Name, string? Path, string? Family, long Expires);
        private static bool _scanning, _scanAgain;
        private static int _foregroundProbe;

        private static void RefreshGameCatalog()
        {
            _gameCatalog = LibraryService.Games.Select(game => (game, GameIdentity.Folder(game), GameIdentity.Programs(game))).ToArray();
            _gameKeys = _gameCatalog.Select(entry => entry.Game.Key).ToHashSet();
            _appCatalog = LibraryService.Apps.Select(app => (app, GameIdentity.Folder(app), GameIdentity.Programs(app))).ToArray();
            _appKeys = _appCatalog.Select(entry => entry.Game.Key).ToHashSet();
            SelectRunningGame();
            ScanRunningGames();
            OnForegroundChanged();
        }

        private static async void ScanRunningGames()
        {
            if (_scanning) { _scanAgain = true; return; }
            _scanning = true;
            var catalog = _gameCatalog;
            var appCatalog = _appCatalog;
            try
            {
                if (catalog.Length == 0 && appCatalog.Length == 0) return;
                var appMatches = new Dictionary<int, (string? Path, string? Family, Game[] Apps)>();
                var found = await Task.Run(() =>
                {
                    var matches = new Dictionary<int, Game[]>();
                    var alive = new HashSet<int>();
                    foreach (var process in Process.GetProcesses())
                    {
                        using (process)
                        {
                            int pid = process.Id;
                            if (pid <= 4 || pid == Environment.ProcessId) continue;
                            alive.Add(pid);
                            var (path, family) = DescribeCached(process);
                            var games = MatchGames(path, family, catalog);
                            if (games.Length > 0) matches.Add(pid, games);
                            // Library apps, from the same description of the process (Quick access's Resume list).
                            var apps = MatchApps(path, family, appCatalog);
                            if (apps.Length > 0) appMatches.Add(pid, (path, family, apps));
                        }
                    }
                    foreach (var pid in Descriptions.Keys)
                        if (!alive.Contains(pid)) Descriptions.TryRemove(pid, out _);
                    return matches;
                });
                if (catalog != _gameCatalog || appCatalog != _appCatalog) return;
                _runningAppProcesses = appMatches;
                // Exited handlers remove dead processes. A foreground probe may have added a newer
                // process during this scan, so an absent PID is only removed if its handle has exited.
                foreach (var pid in Running.Keys.Where(pid => !found.ContainsKey(pid)).ToArray())
                    if (Running[pid].HasExited) RemoveRunning(pid);
                foreach (var (pid, games) in found) WatchGame(pid, games, catalog);
                SelectRunningGame();
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] game scan failed: {ex.Message}"); }
            finally
            {
                _scanning = false;
                if (_scanAgain) { _scanAgain = false; ScanRunningGames(); }
            }
        }

        private static async void OnForegroundChanged()
        {
            Tick(); // also covers entering or leaving Scarlett while all games are suspended
            int request = ++_foregroundProbe;
            int pid = GameSession.ForegroundProcessId;
            if (_frontChild is { } was && was.Pid != pid) _frontChild = null;
            if (pid <= 4 || pid == Environment.ProcessId || Running.ContainsKey(pid) || _gameCatalog.Length == 0) return;
            if (_frontChild != null) return; // the same process is still in front
            var catalog = _gameCatalog;
            // The running processes of games added by hand: one of them may have started the process in front.
            Dictionary<int, string>? byHand = null;
            foreach (var (running, entry) in Running)
                foreach (var game in entry.Games)
                    if (game.Source == GameSource.Manual) (byHand ??= new())[running] = game.Key;
            try
            {
                var (games, parent) = await Task.Run(() =>
                {
                    var (path, family) = DescribeProcess(pid);
                    var matched = MatchGames(path, family, catalog);
                    if (matched.Length > 0 || byHand == null) return (matched, 0);
                    // Not a game by itself: who started it (one process snapshot, only on this path).
                    var parents = new Dictionary<int, int>();
                    foreach (var p in LaunchMonitor.RunningProcesses()) parents[(int)p.Pid] = (int)p.Parent;
                    return (matched, ProcessDescent.AncestorAmong(pid, parents, byHand.Keys));
                });
                if (request != _foregroundProbe || pid != GameSession.ForegroundProcessId) return;
                if (games.Length == 0)
                {
                    if (parent != 0 && byHand != null && byHand.TryGetValue(parent, out var key) && Running.ContainsKey(parent))
                    {
                        _frontChild = (pid, key);
                        DebugLogger.Log($"[Power] the program in front (process {pid}) was started by a listed program of a game added by hand: it counts as that game's");
                        Tick();
                    }
                    return;
                }
                WatchGame(pid, games, catalog);
                SelectRunningGame();
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] foreground lookup failed: {ex.Message}"); }
        }

        private static Game[] MatchGames(string? path, string? family, (Game Game, string? Directory, IReadOnlyList<string> Programs)[] catalog)
        {
            if (path == null && family == null) return Array.Empty<Game>();
            // Emulated games share their emulator: of those, only the one started last is the one running.
            return Emulators.RunningOnly(catalog.Where(entry => LaunchIdentity.Matches(entry.Game, entry.Directory, entry.Programs, path, family, exactManual: true))
                .Select(entry => entry.Game)).ToArray();
        }

        private static Game[] MatchApps(string? path, string? family, (Game Game, string? Directory, IReadOnlyList<string> Programs)[] catalog)
        {
            if (catalog.Length == 0 || (path == null && family == null)) return Array.Empty<Game>();
            return catalog.Where(entry => LaunchIdentity.Matches(entry.Game, entry.Directory, entry.Programs, path, family, exactManual: true))
                .Select(entry => entry.Game).ToArray();
        }

        private static void WatchGame(int pid, Game[] games, (Game Game, string? Directory, IReadOnlyList<string> Programs)[] catalog)
        {
            if (Running.TryGetValue(pid, out var existing))
            {
                if (!existing.HasExited) { existing.Games = games; return; }
                RemoveRunning(pid);
            }
            // The handle is opened first and the process checked through it after: a PID from an earlier scan may
            // already have been reused, and a held handle keeps Windows from handing the PID out again meanwhile.
            // The full handle (for the Exited event) needs rights a game running above Scarlett's integrity denies;
            // only then does a light handle watch the exit code instead, which the scan's own checks pick up. A
            // process that has ended is not watched at all: its PID may belong to something else by now.
            var entry = new RunningEntry();
            Process? full = null;
            try
            {
                full = Process.GetProcessById(pid);
                Process watched = full;
                watched.Exited += (_, _) => _gameDispatcher?.TryEnqueue(() =>
                {
                    if (!Running.TryGetValue(pid, out var running) || running.Process != watched) return;
                    RemoveRunning(pid);
                    SelectRunningGame();
                });
                watched.EnableRaisingEvents = true;
                entry.Process = watched;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Access denied: the game runs above Scarlett's integrity.
                full?.Dispose();
                entry.Handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
                if (entry.Handle == IntPtr.Zero) return; // nothing to watch it with: the scan re-checks each round
            }
            catch (Exception)
            {
                full?.Dispose(); // ended before the handle could be acquired (ArgumentException, InvalidOperationException)
                return;
            }
            var (path, family) = DescribeProcess(pid);
            var confirmed = MatchGames(path, family, catalog);
            if (confirmed.Length == 0 || entry.HasExited) { entry.Dispose(); return; }
            entry.Games = confirmed;
            Running[pid] = entry;
        }

        private static void RemoveRunning(int pid)
        {
            if (Running.Remove(pid, out var entry)) entry.Dispose();
        }

        private static void SelectRunningGame()
        {
            var before = ForegroundGame?.Key;
            ForegroundGame = Running.Values.SelectMany(entry => entry.Games)
                .Where(game => _gameKeys.Contains(game.Key) && !QuickResume.IsSuspended(game.Key))
                .MaxBy(game => game.LastPlayed);
            if (ForegroundGame?.Key != before) Changed?.Invoke();
            Tick();
        }

        /// <summary>
        /// Processes that belong to this game: by install folder, by package family for packaged games, and for a game
        /// added by hand by the programs it runs as. <paramref name="exactManual"/>: only those programs, not its folder.
        /// </summary>
        public static List<int> GameProcessIds(Game g, bool exactManual = false)
        {
            var ids = new List<int>();
            var dir = GameIdentity.Folder(g);
            var programs = GameIdentity.Programs(g);
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    int pid = proc.Id;
                    if (pid <= 4 || pid == Environment.ProcessId) continue;
                    var (path, family) = DescribeCached(proc);
                    if (!LaunchIdentity.Matches(g, dir, programs, path, family, exactManual)) continue;
                    (path, family) = DescribeProcess(pid);
                    if (LaunchIdentity.Matches(g, dir, programs, path, family, exactManual)) ids.Add(pid);
                }
            }
            return ids;
        }

        internal static Game? GameForForegroundProcess(int pid) => LibraryEntryForProcess(pid, LibraryService.Games);

        /// <summary>
        /// The library game or app a process belongs to. Apps count here and nowhere else: the device buttons' maps
        /// apply to them too, while performance, the in-game menu and the controller chip only follow games.
        /// </summary>
        internal static Game? GameOrAppForForegroundProcess(int pid) =>
            LibraryEntryForProcess(pid, LibraryService.Games) ?? LibraryEntryForProcess(pid, LibraryService.Apps);

        private static Game? LibraryEntryForProcess(int pid, IReadOnlyList<Game> candidates)
        {
            if (pid <= 4 || pid == Environment.ProcessId) return null;
            var (path, family) = DescribeProcess(pid);
            if (path == null && family == null) return null;
            // An emulated game is its emulator only while that emulator runs it: started for it or since
            // (Emulators.StartedForGame). An emulator opened on its own is not the game played last in it.
            var started = new Lazy<long?>(() => ProcessStartUnix(pid));
            // A game added by hand is the program it runs as (an exact match), which beats any folder it happens to sit in.
            return Emulators.RunningOnly(candidates
                .Where(game => !QuickResume.IsSuspended(game.Key)))
                .Select(game => (game, directory: GameIdentity.Folder(game)))
                .Where(entry => LaunchIdentity.Matches(entry.game, entry.directory, GameIdentity.Programs(entry.game), path, family, exactManual: true))
                .Where(entry => entry.game.Source != GameSource.Emulated || Emulators.StartedForGame(started.Value, entry.game.LastPlayed))
                .OrderByDescending(entry => entry.game.Source == GameSource.Manual ? int.MaxValue : entry.directory?.Length ?? 0)
                .Select(entry => entry.game)
                .FirstOrDefault();
        }

        /// <summary>When a process started, in Unix seconds, or null when that can't be read.</summary>
        private static long? ProcessStartUnix(int pid)
        {
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                if (!GetProcessTimes(h, out long created, out _, out _, out _) || created <= 0) return null;
                return DateTimeOffset.FromFileTime(created).ToUnixTimeSeconds();
            }
            catch (ArgumentOutOfRangeException) { return null; }
            finally { CloseHandle(h); }
        }

        private static (string? Path, string? Family) DescribeCached(Process process)
        {
            string name;
            try { name = process.ProcessName; }
            catch (InvalidOperationException) { return default; }
            int pid = process.Id;
            long now = Environment.TickCount64;
            if (Descriptions.TryGetValue(pid, out var cached) && cached.Name == name && cached.Expires > now)
                return (cached.Path, cached.Family);
            var (path, family) = DescribeProcess(pid);
            Descriptions[pid] = new(name, path, family, now + 30_000);
            return (path, family);
        }

        /// <summary>
        /// The program a process runs (its path, and its package family for a packaged one), or nothing when it can't be
        /// read or has ended: an ended process stays readable while anything holds a handle to it (Scarlett's scan, Gaming
        /// Services, Game Bar…), so its exit code is read too (OpenNowRules.Ended), and one that has ended is nothing.
        /// </summary>
        private static (string? Path, string? Family) DescribeProcess(int pid)
        {
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
            if (h == IntPtr.Zero) return (null, null);
            try
            {
                bool codeRead = GetExitCodeProcess(h, out uint code);
                if (OpenNowRules.Ended(codeRead, code)) return (null, null);
                string? path = null, family = null;
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref len)) path = sb.ToString();
                uint flen = 256;
                var fsb = new StringBuilder((int)flen);
                if (GetPackageFamilyName(h, ref flen, fsb) == 0) family = fsb.ToString();
                return (path, family);
            }
            finally { CloseHandle(h); }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr h, ref uint len, StringBuilder name);
    }
}
