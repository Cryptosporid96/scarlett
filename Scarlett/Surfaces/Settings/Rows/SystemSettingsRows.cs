using Microsoft.Win32;
using Scarlett.Controls;
using Scarlett.Extensions;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → System: the device and its profile, the language and the navigation sounds, how Scarlett starts, the
    /// lights (the stick lighting and the Xbox button light, from <see cref="StickLightingSettingsRows"/>, then the power
    /// button light where Scarlett can switch it), the Windows Settings app, then safe mode and how to leave Scarlett, a
    /// group of rows each. The colours, the interface size and the layouts are under Appearance
    /// (<see cref="AppearanceSettingsRows"/>). The Language page opens inside Settings.
    /// </summary>
    internal sealed class SystemSettingsRows : SettingsRowsBase
    {
        /// <summary>The living room's menus: its launcher display page is opened from here too.</summary>
        private readonly LivingRoomPanels _livingRoom;
        /// <summary>Scarlett's startup task on a living-room PC, once looked up (<see cref="FindStartupTaskAsync"/>).</summary>
        private StartupTask? _livingRoomStartup;
        private bool _changingStartup;
        /// <summary>The power button light's changes refresh Settings (subscribed once, at the first build with the row).</summary>
        private bool _watchingPowerLight;

        public SystemSettingsRows(SettingsRowsContext context, LivingRoomPanels livingRoom) : base(context) => _livingRoom = livingRoom;

        public override void Register()
        {
            AddCategory(SettingsViewModel.SystemId, rail: 1000, hub: 1100, () => new(L10n.Get("System"), "\uE713", SystemSummary));
            AddRows("system.device", SettingsViewModel.SystemId, 100, DeviceRows);
            AddRows("system.languageAndSound", SettingsViewModel.SystemId, 200, LanguageAndSoundRows);
            AddRows("system.startUp", SettingsViewModel.SystemId, 300, StartUpRows);
            // system.stickLighting (400), the Lights' stick lighting and Xbox button light, is StickLightingSettingsRows'.
            AddRows("system.powerLight", SettingsViewModel.SystemId, 450, PowerLightRows);
            AddRows("system.windows", SettingsViewModel.SystemId, 500, WindowsRows);
            AddRows("system.end", SettingsViewModel.SystemId, 600, EndRows);
        }

        /// <summary>
        /// Settings opened: look up Scarlett's startup task, which the living-room Start at sign-in row needs. True when
        /// it is known now and wasn't before on a living-room PC, so the rows should be built again. Throws when the
        /// lookup fails.
        /// </summary>
        public async Task<bool> FindStartupTaskAsync()
        {
            bool hadStartup = _livingRoomStartup != null;
            _livingRoomStartup = await StartupTask.GetAsync("ScarlettStartup");
            return !hadStartup && DeviceProfile.IsLivingRoom;
        }

        /// <summary>The hardware Scarlett found, and the device profile it goes by (system.device).</summary>
        private PadRow[] DeviceRows()
        {
            var d = SettingsStore.Data;
            var detectedDevice = DeviceProfile.Detected;
            return
            [
                PadRow.Section(L10n.Get("Device")),
                new() { Label = L10n.Get("HardwareDetected"), Glyph = "", Fact = true,
                    Value = () => detectedDevice?.DisplayName ?? AllyModel.Unrecognized?.Name ?? L10n.Get("OtherWindowsPC") },
                new() { Label = L10n.Get("DeviceProfile"), Glyph = "",
                    Detail = L10n.Get("DeviceProfileDescription"),
                    Options = DeviceProfile.All.Select(profile => profile.DisplayName).ToArray(),
                    Selected = () => Array.IndexOf(DeviceProfile.All, DeviceProfile.Get(d.DeviceProfile)),
                    Preview = () => ControllerMapPreview.Create(DeviceProfile.Get(d.DeviceProfile)),
                    PreviewOption = i => ControllerMapPreview.Create(DeviceProfile.All[i]),
                    Choose = i =>
                    {
                        d.DeviceProfile = DeviceProfile.All[i].Id;
                        // The shell hands power back on a living-room PC once the profile stops changing.
                        Saved(nameof(d.DeviceProfile));
                        // Categories and rows follow the profile (living-room rows, power, hold shortcuts, the controller).
                        Settings.Rebuild();
                    } },
            ];
        }

        /// <summary>Scarlett's language and its navigation sounds (system.languageAndSound).</summary>
        private PadRow[] LanguageAndSoundRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("LanguageAndSound")),
                new() { Label = L10n.Get("Language"), Glyph = "", OpensPage = true, Detail = L10n.Get("LanguageDescription"),
                    Value = () => AppLanguage.Override is { Length: > 0 } tag ? AppLanguage.Name(tag) : L10n.Get("WindowsDefaultLanguage"),
                    Invoke = OpenLanguagePage },
                new() { Label = L10n.Get("NavigationSounds"), Glyph = "", Detail = L10n.Get("NavigationSoundsDescription"),
                    IsOn = () => d.Sounds, Adjust = _ => { d.Sounds = !d.Sounds; Saved(nameof(d.Sounds)); } },
            ];
        }

        /// <summary>
        /// How Scarlett starts: at sign-in (Xbox mode, or Scarlett itself on a living-room PC), whether it is the home app,
        /// and on a living-room PC the display it opens on (system.startUp).
        /// </summary>
        private PadRow[] StartUpRows()
        {
            var rows = new List<PadRow>
            {
                PadRow.Section(L10n.Get("StartUp")),
                DeviceProfile.IsLivingRoom
                    ? new() { Label = L10n.Get("StartScarlettAtSignIn"), Glyph = "",
                        Detail = L10n.Get("StartScarlettAtSignInDescription"), Enabled = _livingRoomStartup != null,
                        IsOn = () => _livingRoomStartup?.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy,
                        Adjust = _ => ToggleLivingRoomStartup() }
                    : new() { Label = L10n.Get("StartInXboxModeAtSignIn"), Glyph = "", Detail = L10n.Get("WindowsFullScreenExperienceSetting"),
                        IsOn = () => StartupToXboxMode, Adjust = _ => StartupToXboxMode = !StartupToXboxMode },
                new() { Label = L10n.Get("ScarlettIsTheHomeApp"), Glyph = "", Fact = true, Detail = L10n.Get("ScarlettIsTheHomeAppDescription"),
                    Value = () => XboxMode.IsScarlettHomeApp ? L10n.Get("Yes") : L10n.Get("No") },
            };
            // The living-room Quick Settings page, opened from here too.
            if (DeviceProfile.IsLivingRoom)
                rows.Add(new() { Label = L10n.Get("LauncherDisplay"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("ChooseWhichDisplayScarlettOpensOn"),
                    Value = _livingRoom.LauncherDisplayName, Invoke = _livingRoom.OpenLauncherDisplays });
            return rows.ToArray();
        }

        /// <summary>
        /// The power button light, last of the Lights (system.powerLight), after the stick lighting and the Xbox button light
        /// (<see cref="StickLightingSettingsRows"/>), whose group has the Lights heading where it shows.
        /// </summary>
        private PadRow[] PowerLightRows()
        {
            if (PowerLightRow() is not { } powerLight) return [];
            return StickLightingSettingsRows.HasLights ? [powerLight] : [PadRow.Section(L10n.Get("Lights")), powerLight];
        }

        /// <summary>The Windows Settings app, over Scarlett (system.windows).</summary>
        private PadRow[] WindowsRows() =>
        [
            PadRow.Section(L10n.Get("Windows")),
            new() { Label = L10n.Get("WindowsSettings"), Glyph = "", Detail = L10n.Get("WindowsSettingsDescription"),
                Invoke = () => Host.OpenUri("ms-settings:") },
        ];

        /// <summary>Last: restart in safe mode, and leave for the desktop (system.end).</summary>
        private PadRow[] EndRows() => [SafeModeRow(), DesktopModeRow()];

        /// <summary>
        /// The power button light on or off, where the device has one Scarlett can switch (a Legion Go's): the switch shows
        /// what the light reads. Hidden once the firmware says it has no such light; blocked while Scarlett doesn't control
        /// the device or its helper is an older one (choosing Scarlett again renews it).
        /// </summary>
        private PadRow? PowerLightRow()
        {
            if (Services.Devices.Handheld.Current.PowerLight is not { Absent: false } light) return null;
            if (!_watchingPowerLight)
            {
                _watchingPowerLight = true;
                // The light is read off the UI thread: the row follows while Settings is open.
                var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                light.Changed += () => ui?.TryEnqueue(() => Settings.Refresh());
            }
            return new PadRow
            {
                Label = L10n.Get("PowerButtonLight"), Glyph = "\uE7E8",
                Detail = L10n.Get("PowerButtonLightDescription"),
                IsOn = () => light.On,
                Blocked = () => light.UnavailableReasonKey is { } reason ? L10n.Get(reason) : null,
                Note = () => light.NoteKey is { } note ? L10n.Get(note) : null,
                Adjust = _ => { if (light.Available) light.Set(!light.On); },
            };
        }

        /// <summary>
        /// Restart in safe mode: Scarlett starts with Scarlett Default without changing the selection, and with plugins off,
        /// to fix or remove a theme (docs/theme-packages.md, step 6).
        /// </summary>
        private PadRow SafeModeRow() => new()
        {
            Label = L10n.Get("RestartInSafeMode"), Glyph = "", Detail = L10n.Get("RestartInSafeModeDetail"),
            Invoke = () => Host.ConfirmRestart(L10n.Get("RestartInSafeModeQuestion"), L10n.Get("RestartNow"), ActiveTheme.RestartInSafeMode),
        };

        /// <summary>
        /// Switch to desktop mode: Scarlett leaves Xbox mode and stays in the background for Quick access (DesktopMode).
        /// Where it can't (a living-room PC, the dev modes: DesktopModeRules.PowerRow) the row only ever closed Scarlett,
        /// and is named Close Scarlett. Settings is in Scarlett's window, so it is never seen in desktop mode itself.
        /// </summary>
        private PadRow DesktopModeRow() => Host.DesktopModeRow == DesktopPowerRow.CloseOnly
            ? new PadRow { Label = L10n.Get("CloseScarlett"), Glyph = "\uE711", OpensPage = true, Detail = L10n.Get("CloseScarlettDescription"),
                Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("CloseScarlettQuestion"), L10n.Get("CloseScarlett"), Host.ExitToDesktop) }
            : new PadRow { Label = L10n.Get("SwitchToDesktopMode"), Glyph = "\uE7F4", OpensPage = true, Detail = L10n.Get("DesktopModeKeepsScarlettRunning2"),
                Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("SwitchToDesktopMode2"), L10n.Get("SwitchToDesktop"), Host.ExitToDesktop) };

        /// <summary>"ROG Ally X".</summary>
        private static string SystemSummary() => DeviceProfile.Get(SettingsStore.Data.DeviceProfile).DisplayName;

        private static bool StartupToXboxMode
        {
            get => Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration")?.GetValue("StartupToGamingHome") is int i && i != 0;
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration");
                k.SetValue("StartupToGamingHome", value ? 1 : 0, RegistryValueKind.DWord);
            }
        }

        private async void ToggleLivingRoomStartup()
        {
            if (_livingRoomStartup is not { } task || _changingStartup) return;
            _changingStartup = true;
            try
            {
                if (task.State == StartupTaskState.Enabled) task.Disable();
                else if (await task.RequestEnableAsync() != StartupTaskState.Enabled)
                    Host.ShowToast(L10n.Get("EnableScarlettInStartupApps"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Startup] {ex.Message}");
                Host.ShowToast(L10n.Get("EnableScarlettInStartupApps"));
            }
            finally
            {
                _changingStartup = false;
                Settings.Refresh();
            }
        }

        /// <summary>Settings → System → Language: Windows default or one of the languages Scarlett ships.</summary>
        private void OpenLanguagePage()
        {
            var p = new PadPanel(PanelSide.Full, L10n.Get("Language"), L10n.Get("LanguageDescription"), settingsRows: Settings.Active != null);
            string current = AppLanguage.Override;
            bool IsCurrent(string tag) => string.Equals(tag, current, StringComparison.OrdinalIgnoreCase);
            PadRow Choice(string tag, string label, string? detail = null) => new()
            {
                Label = label, Detail = detail,
                Value = () => IsCurrent(tag) ? "✓" : "",
                Invoke = () => PickLanguage(p, tag),
            };
            var rows = new List<PadRow> { Choice("", L10n.Get("WindowsDefaultLanguage"), L10n.Get("WindowsDefaultLanguageDescription")) };
            var languages = AppLanguage.Available
                .Select(tag => (Tag: tag, Name: AppLanguage.Name(tag)))
                .OrderBy(language => language.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            rows.AddRange(languages.Select(language => Choice(language.Tag, language.Name)));
            int selected = current.Length == 0 ? 0 : Math.Max(0, languages.FindIndex(language => IsCurrent(language.Tag)) + 1);
            p.List.SetRows(rows, selected);
            Settings.OpenPage(p, L10n.Get("Language"), L10n.Get("LanguageDescription"));
        }

        private void PickLanguage(PadPanel page, string tag)
        {
            if (!string.Equals(tag, AppLanguage.Override, StringComparison.OrdinalIgnoreCase) && !AppLanguage.Set(tag))
            {
                Host.ShowToast(L10n.Get("LanguageNotChanged"), NoticeKind.Error);
                return;
            }
            page.Back?.Invoke();
            Settings.Refresh();
            if (!AppLanguage.RestartNeeded) return;

            var p = new PadPanel(PanelSide.Full, L10n.Get("Language"), L10n.Get("RestartToChangeLanguage"), 360, settingsRows: Settings.Active != null);
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("RestartNow"), Glyph = "\uE72C", Invoke = App.RestartApp },
                new PadRow { Label = L10n.Get("Later"), Glyph = "", Invoke = () =>
                    {
                        p.Back?.Invoke();
                        Host.ShowToast(L10n.Get("LanguageChangesOnNextStart"));
                    } },
            });
            Settings.OpenPage(p, L10n.Get("Language"), L10n.Get("RestartToChangeLanguage"));
        }
    }
}
