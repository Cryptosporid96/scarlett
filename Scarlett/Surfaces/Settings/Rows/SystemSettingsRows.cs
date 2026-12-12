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
    /// Settings → System: the colours, then the device (its profile, the language, sizes and layouts, the power button
    /// light where Scarlett can switch it, how Scarlett starts and how to leave it), a group of rows each; stick lighting
    /// follows them (<see cref="StickLightingSettingsRows"/>).
    /// The Language page opens inside Settings.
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
            AddRows("system.colors", SettingsViewModel.SystemId, 0, ColorRows);
            AddRows("system.device", SettingsViewModel.SystemId, 100, DeviceRows);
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

        /// <summary>
        /// The accent, highlight and background colours (system.colors): the accent one pick for every theme, the
        /// highlight and background the theme in use's own (ThemeColorPicks). While the theme in use gives one of them,
        /// its row offers a Theme entry first (decision 3, ThemeColorChoice).
        /// </summary>
        private PadRow[] ColorRows()
        {
            string[] accents = ColorChoices.AccentOptions(), highlights = ColorChoices.HighlightOptions(), backgrounds = ColorChoices.BackgroundOptions();
            return
            [
                // Colors: applied at once everywhere (Appearance), so stepping through them with ←/→ shows each one.
                PadRow.Section(L10n.Get("Colors")),
                new() { Label = L10n.Get("AccentColor"), Glyph = "\uE790", Detail = L10n.Get("AccentColorDescription"),
                    Options = accents.Select(ColorChoices.Name).ToArray(),
                    Selected = () => ColorChoices.IndexOf(accents, Appearance.Accent, Palette.WindowsAccentChoice),
                    Preview = () => ColorSample.Create(Appearance.Accent, Appearance.Highlight),
                    PreviewOption = i => ColorSample.Create(accents[i], Appearance.Highlight),
                    Choose = i => Appearance.Choose(accent: accents[i]) },
                new() { Label = L10n.Get("HighlightColor"), Glyph = "\uE7E6", Detail = L10n.Get("HighlightColorDescription"),
                    Options = highlights.Select(ColorChoices.Name).ToArray(),
                    Selected = () => ColorChoices.IndexOf(highlights, Appearance.Highlight, Palette.WhiteHighlight),
                    Preview = () => ColorSample.Create(Appearance.Accent, Appearance.Highlight),
                    PreviewOption = i => ColorSample.Create(Appearance.Accent, highlights[i]),
                    Choose = i => Appearance.Choose(highlight: highlights[i]) },
                // The background is read as screens are built, so a choice builds the shell again: a choice list, so that
                // stepping through it doesn't build it for every one on the way.
                new() { Label = L10n.Get("BackgroundColor"), Glyph = "\uE771", Detail = L10n.Get("BackgroundColorDescription"),
                    Options = backgrounds.Select(ColorChoices.Name).ToArray(), ChoiceList = true,
                    Selected = () => ColorChoices.IndexOf(backgrounds, Appearance.Background, BackgroundChoice.Scarlett),
                    Preview = () => ColorSample.Create(Appearance.Accent, Appearance.Highlight, Appearance.Background),
                    PreviewOption = i => ColorSample.Create(Appearance.Accent, Appearance.Highlight, backgrounds[i]),
                    Choose = i => ChooseBackground(backgrounds[i]) },
            ];
        }

        /// <summary>
        /// Saves the background for the theme in use and builds the shell again in that theme, as Apply theme does, so it
        /// shows everywhere; the player stays on this row. When the shell can't be built now, nothing is saved and a toast
        /// says why.
        /// </summary>
        private void ChooseBackground(string background)
        {
            string? why = Host.ApplyTheme(ActiveTheme.InUseId, () =>
            {
                Appearance.ChooseBackground(background);
                return null;
            });
            if (why != null) Host.ShowToast(why, NoticeKind.Error);
        }

        /// <summary>The device, the language, sizes and layouts, starting at sign-in, and leaving for the desktop (system.device).</summary>
        private PadRow[] DeviceRows()
        {
            var d = SettingsStore.Data;
            var detectedDevice = DeviceProfile.Detected;
            var rows = new List<PadRow>
            {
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
                new() { Label = L10n.Get("Language"), Glyph = "", OpensPage = true, Detail = L10n.Get("LanguageDescription"),
                    Value = () => AppLanguage.Override is { Length: > 0 } tag ? AppLanguage.Name(tag) : L10n.Get("WindowsDefaultLanguage"),
                    Invoke = OpenLanguagePage },
                new() { Label = L10n.Get("InterfaceSize"), Glyph = "",
                    Detail = InterfaceScale.Fits(App.MainHwnd) ? L10n.Get("InterfaceSizeLivingRoomDescription") : L10n.Get("InterfaceSizeDescription"),
                    Value = () => $"{d.InterfaceSize}%", Stepper = true,
                    Adjust = dir => { d.InterfaceSize = InterfaceScale.Step(d.InterfaceSize, dir); Saved(nameof(d.InterfaceSize)); } },
                new() { Label = L10n.Get("SettingsLayout"), Glyph = "", Detail = L10n.Get("SettingsLayoutDescription"),
                    Options = new[] { L10n.Get("Sidebar"), L10n.Get("Tiles") },
                    Selected = () => SettingsSurface.HubLayout ? 1 : 0,
                    Preview = () => SettingsHub.Schematic(SettingsSurface.HubLayout),
                    PreviewOption = i => SettingsHub.Schematic(i == 1),
                    Choose = i => Settings.SetLayout(i == 1) },
                new() { Label = L10n.Get("MenuLayout"), Glyph = "\uE8A9", Detail = L10n.Get("MenuLayoutDescription"),
                    Options = new[] { L10n.Get("TopBar"), L10n.Get("SideRail") },
                    Selected = () => GameMenuSurface.GameMenuRailLayout ? 1 : 0,
                    Preview = () => GameMenuSchematic.Draw(GameMenuSurface.GameMenuRailLayout),
                    PreviewOption = i => GameMenuSchematic.Draw(i == 1),
                    Choose = i => GameMenuSurface.SaveGameMenuLayout(i == 1 ? MenuLayout.SideRail : MenuLayout.TopBar) },
                new() { Label = L10n.Get("NavigationSounds"), Glyph = "", Detail = L10n.Get("NavigationSoundsDescription"),
                    IsOn = () => d.Sounds, Adjust = _ => { d.Sounds = !d.Sounds; Saved(nameof(d.Sounds)); } },
                DeviceProfile.IsLivingRoom
                    ? new() { Label = L10n.Get("StartScarlettAtSignIn"), Glyph = "",
                        Detail = L10n.Get("StartScarlettAtSignInDescription"), Enabled = _livingRoomStartup != null,
                        IsOn = () => _livingRoomStartup?.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy,
                        Adjust = _ => ToggleLivingRoomStartup() }
                    : new() { Label = L10n.Get("StartInXboxModeAtSignIn"), Glyph = "", Detail = L10n.Get("WindowsFullScreenExperienceSetting"),
                        IsOn = () => StartupToXboxMode, Adjust = _ => StartupToXboxMode = !StartupToXboxMode },
                new() { Label = L10n.Get("ScarlettIsTheHomeApp"), Glyph = "", Fact = true, Detail = L10n.Get("ScarlettIsTheHomeAppDescription"),
                    Value = () => XboxMode.IsScarlettHomeApp ? L10n.Get("Yes") : L10n.Get("No") },
                DesktopModeRow(),
            };
            // Before the desktop mode row, which stays last of the device's own.
            if (PowerLightRow() is { } powerLight) rows.Insert(rows.Count - 1, powerLight);
            // The living-room Quick Settings page, opened from here too.
            if (DeviceProfile.IsLivingRoom)
                rows.Add(new() { Label = L10n.Get("LauncherDisplay"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("ChooseWhichDisplayScarlettOpensOn"),
                    Value = _livingRoom.LauncherDisplayName, Invoke = _livingRoom.OpenLauncherDisplays });
            return rows.ToArray();
        }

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
        /// Switch to desktop mode: Scarlett leaves Xbox mode and stays in the background for Quick access (DesktopMode).
        /// Where it can't (a living-room PC, the dev modes: DesktopModeRules.PowerRow) the row only ever closed Scarlett,
        /// and is named Close Scarlett. Settings is in Scarlett's window, so it is never seen in desktop mode itself.
        /// </summary>
        private PadRow DesktopModeRow() => Host.DesktopModeRow == DesktopPowerRow.CloseOnly
            ? new PadRow { Label = L10n.Get("CloseScarlett"), Glyph = "\uE711", OpensPage = true, Detail = L10n.Get("CloseScarlettDescription"),
                Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("CloseScarlettQuestion"), L10n.Get("CloseScarlett"), Host.ExitToDesktop) }
            : new PadRow { Label = L10n.Get("SwitchToDesktopMode"), Glyph = "\uE7F4", OpensPage = true, Detail = L10n.Get("DesktopModeKeepsScarlettRunning2"),
                Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("SwitchToDesktopMode2"), L10n.Get("SwitchToDesktop"), Host.ExitToDesktop) };

        /// <summary>"ROG Ally X · 100%".</summary>
        private static string SystemSummary()
        {
            var d = SettingsStore.Data;
            return $"{DeviceProfile.Get(d.DeviceProfile).DisplayName} · {d.InterfaceSize}%";
        }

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
