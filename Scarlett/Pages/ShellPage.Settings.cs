using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage : ISettingsHost
    {
        /// <summary>Settings' view while Settings is the top panel, otherwise null.</summary>
        private SettingsView? ActiveSettings => _settings.Active;
        /// <summary>The Sleep rows, told when Settings opens (made by <see cref="RegisterSettingsCategories"/>).</summary>
        private SleepSettingsRows? _sleepSettings;
        /// <summary>The Performance rows, told when Settings opens and closes (made by <see cref="RegisterSettingsCategories"/>).</summary>
        private PerformanceSettingsRows? _performanceSettings;
        /// <summary>The Storage rows, set to the games largest first by <see cref="OpenStorageToFreeSpace"/> (made by <see cref="RegisterSettingsCategories"/>).</summary>
        private StorageSettingsRows? _storageSettings;
        /// <summary>The themes' and plugins' rows: a file opened from outside and a live rebuild open their pages (made by <see cref="RegisterSettingsCategories"/>).</summary>
        private ExtensionsSettingsRows? _extensionsSettings;
        /// <summary>The In game rows, which open the Arrange tabs page (made by <see cref="RegisterSettingsCategories"/>).</summary>
        private InGameSettingsRows? _inGameSettings;
        /// <summary>The System rows, asked to look up the startup task when Settings opens (made by <see cref="RegisterSettingsCategories"/>).</summary>
        private SystemSettingsRows? _systemSettings;

        private void PushSettingsPage(PadPanel panel, string name, string? detail = null, bool wide = false) =>
            _settings.OpenPage(panel, name, detail, wide);

        /// <summary>
        /// The holds first-run setup and the update screen offer, where one can work (MainWindow.HasHoldShortcut), left
        /// button first; Settings → Controller has them per map, with the presses (ControllerMap.DeviceButtonList).
        /// The same two buttons have different names on the two generations. The Allys without an Xbox button have
        /// Command Center on the left and Armoury Crate on the right; the Xbox Allys have Armoury Crate on the left
        /// (where Command Center was) and Library on the right. The left one's hold opens the quick menu and the right
        /// one's Task View until changed (HoldShortcuts.Default). The right button's hold code on the older Allys counts
        /// always; the holds the Xbox Allys' chip types as keys only count while Scarlett is in charge: Armoury Crate
        /// acts on those keys otherwise. The older Allys' left button (Command Center) has no hold here at all: held for
        /// about three seconds, the device itself types Ctrl+Alt+Del, which no app can catch (HoldShortcuts.SlotCanHold).
        /// </summary>
        internal static (string Slot, string Label, string Detail)[] HoldShortcutSlots() =>
            HoldShortcutSlots(DeviceProfile.IsLivingRoom, PowerService.ScarlettControl);

        /// <summary>For choices not saved yet: first-run setup asks before it saves the device it was told about.</summary>
        internal static (string Slot, string Label, string Detail)[] HoldShortcutSlots(bool livingRoom, bool scarlettControl)
        {
            if (livingRoom || AllyModel.Current is not { } ally) return [];
            if (ally.HasXboxButton) return scarlettControl ? XboxAllyHoldSlots() : [];
            return [(HoldShortcuts.LibrarySlot, L10n.Get("HoldArmouryCrate"), L10n.Get("HoldArmouryCrateDescription"))];
        }

        /// <summary>The Xbox Allys' two holds: Armoury Crate (their name for the left button) and Library.</summary>
        internal static (string Slot, string Label, string Detail)[] XboxAllyHoldSlots() =>
        [
            (HoldShortcuts.CommandCenterSlot, L10n.Get("HoldArmouryCrate"), L10n.Get("HoldArmouryCrateDescription")),
            (HoldShortcuts.LibrarySlot, L10n.Get("HoldLibrary"), L10n.Get("HoldLibraryDescription")),
        ];

        internal static string HoldActionName(string action) => action switch
        {
            HoldShortcuts.TaskView => L10n.Get("HoldActionTaskView"),
            HoldShortcuts.QuickMenu => L10n.Get("HoldActionQuickMenu"),
            HoldShortcuts.GameBar => L10n.Get("HoldActionGameBar"),
            HoldShortcuts.Screenshot => L10n.Get("HoldActionScreenshot"),
            HoldShortcuts.Record => L10n.Get("HoldActionRecord"),
            HoldShortcuts.Keyboard => L10n.Get("HoldActionKeyboard"),
            HoldShortcuts.TaskManager => L10n.Get("HoldActionTaskManager"),
            HoldShortcuts.DesktopControls => L10n.Get("HoldActionDesktopControls"),
            _ => L10n.Get("HoldActionNothing"),
        };

        /// <summary>
        /// The built-in Settings categories (settings.category), with their places in the rail and among the hub's tiles, a
        /// hundred apart so a plugin's can go between two, and the groups of rows of each (settings.rows), a hundred apart
        /// within their category. Each registers itself (Scarlett/Surfaces/Settings/Rows); Controller and Desktop controls
        /// come last and are given the controller map editor (<see cref="ControllerPages"/>), whose pages share their rows.
        /// Sleep is a category of its own in both layouts, shown where its rows apply.
        /// Each is built again on every build of Settings (<see cref="SettingsView.Rebuild"/>); categories without rows are
        /// left out by SettingsView. Called by the constructor, after the living room's menus (the System rows open one of
        /// them), ≡ Options' panels (Storage uninstalls through them), the text entry page and the sign-ins (Accounts opens
        /// them), and the controller map editor are made.
        /// </summary>
        private void RegisterSettingsCategories()
        {
            // Each category registers itself (Scarlett/Surfaces/Settings/Rows).
            var context = new SettingsRowsContext(this, this, _settings, _contributions);
            new HomeSettingsRows(context).Register();
            // Its first group, the themes, is the Extensions rows' (below); its summary starts with the theme in use.
            new AppearanceSettingsRows(context, () => _extensionsSettings?.ThemeInUseName() ?? global::Scarlett.Layout.ThemeLoader.DefaultId).Register();
            _inGameSettings = new InGameSettingsRows(context, _session.Plugins);
            _inGameSettings.Register();
            new QuickResumeSettingsRows(context).Register();
            _sleepSettings = new SleepSettingsRows(context);
            _sleepSettings.Register();
            _performanceSettings = new PerformanceSettingsRows(context, _controlSwitchFlow, _gameOptions);
            _performanceSettings.Register();
            new OverlaySettingsRows(context).Register();
            new LibrarySettingsRows(context).Register();
            _storageSettings = new StorageSettingsRows(context, _gameOptions);
            _storageSettings.Register();
            new AccountsSettingsRows(context, _textEntry, _signIn).Register();
            _systemSettings = new SystemSettingsRows(context, _livingRoom);
            _systemSettings.Register();
            new StickLightingSettingsRows(context).Register();
            new ConnectionsSettingsRows(context, _livingRoom).Register();
            new UpdatesSettingsRows(context).Register();
            // The themes (Appearance's first group) and Plugins, both imported through the add-game file browser.
            _extensionsSettings = new ExtensionsSettingsRows(context, _addGame, _session.Plugins);
            _extensionsSettings.Register();
            // A .scarlett-theme file opened from outside (step 6's file type association) opens its import page.
            Lifetime.On(() => Extensions.ActiveTheme.ImportRequested += OpenThemeFile, () => Extensions.ActiveTheme.ImportRequested -= OpenThemeFile,
                "ActiveTheme.ImportRequested");

            // The controller map editor's categories, whose pages share their rows. Controller has no rows: its page is
            // the picture of the controller.
            new ControllerSettingsRows(context, _controllerPages).Register();
            new DesktopControlsSettingsRows(context, _controllerPages).Register();
        }

        /// <summary>
        /// A setting changed in Settings (setting.changed) is applied here first: this is subscribed before the screens
        /// are made, and handlers run in the order they subscribed. Called by the constructor.
        /// </summary>
        private void ApplyChangedSettings() => Lifetime.Add(HostEvents.Bus.Subscribe<SettingChanged>(_ => ApplySettings()), "setting.changed");

        /// <summary>
        /// What the shell does for a setting changed in Settings, after the screens have followed it themselves (Home and
        /// the Library subscribe as they are made; this is subscribed after them): the frame's own parts (the tabs, the
        /// name, the update dot), and laying every screen out again where a setting changes what they list. Called by
        /// the constructor.
        /// </summary>
        private void FollowChangedSettings()
        {
            Lifetime.Add(HostEvents.Bus.Subscribe<SettingChanged>(e => OnSettingChanged(e.Setting)), "setting.changed");
            // Home has let go of the hero's art by now.
            Lifetime.Add(HostEvents.Bus.Subscribe<ArtworkCleared>(_ => Rebuild()), "artwork.cleared");
        }

        private void OnSettingChanged(string setting)
        {
            switch (setting)
            {
                case nameof(ScarlettSettingsData.HideGamePass):
                case nameof(ScarlettSettingsData.HideStore):
                case nameof(ScarlettSettingsData.HideFriends):
                    ApplyVisibleTabs();
                    break;
                // What Home and the Library list, or how: laid out again.
                case nameof(ScarlettSettingsData.HomeTileStyle):
                case nameof(ScarlettSettingsData.RecentCount):
                case nameof(ScarlettSettingsData.AchievementPopups):
                case nameof(ScarlettSettingsData.HomeQuickResume):
                case nameof(ScarlettSettingsData.HideEmulatedCartridges):
                    Rebuild();
                    break;
                // Art that wasn't found without a key is looked for again.
                case nameof(ScarlettSettingsData.SteamGridDbApiKey):
                    ArtworkService.ClearMisses();
                    Rebuild();
                    break;
                case nameof(ScarlettSettingsData.ProfileName):
                    ApplyProfileName();
                    break;
                case nameof(ScarlettSettingsData.UpdateNotify):
                    UpdateUpdateDot();
                    break;
                case nameof(ScarlettSettingsData.AutoUpdate):
                    if (SettingsStore.Data.AutoUpdate) _ = AnnounceUpdateAsync();
                    break;
                // Stable or Experimental: the update check asks again on the new channel's releases, and what the
                // experimental features add (in-game menu rows, Quick access tiles, Home's lists) is laid out again.
                case nameof(ScarlettSettingsData.UpdateChannel):
                    _ = UpdateChannelChangedAsync();
                    RefreshGameMenuPerformance();
                    Rebuild();
                    break;
                case nameof(ScarlettSettingsData.DeviceProfile):
                    _controlSwitchFlow.ScheduleLivingRoomPowerHandBack();
                    break;
            }
        }

        /// <summary>After a change of update channel: GitHub is asked again at once, and the update dot and Settings follow.</summary>
        private async Task UpdateChannelChangedAsync()
        {
            await UpdateCheck.ChannelChangedAsync();
            UpdateUpdateDot();
            ActiveSettings?.Refresh();
        }

        void ISettingsHost.RefreshGameMenuPerformance() => RefreshGameMenuPerformance();

        /// <summary>Fill the in-game menu's Performance tab again, after a setup changed what it offers.</summary>
        private void RefreshGameMenuPerformance() => _gameMenu.RefillTab(MenuTab.Performance);

        void ISettingsHost.RefreshStoreLists() => RefreshStoreLists();

        /// <summary>Settings → Library → Refresh store lists: the Game Pass and Store lists load again, at once on the tab showing.</summary>
        private void RefreshStoreLists()
        {
            _gamePassFeed.Invalidate();
            _storeFeed.Invalidate();
            if (ShowingTab == _gamePassSurface) _gamePassFeed.Load(force: true);
            if (ShowingTab == _storeSurface) _storeFeed.Load(force: true);
        }

        // Both end in Scarlett's installer, which a theme preview holds back (docs/theme-packages.md, section 4).
        void ISettingsHost.CheckForUpdate()
        {
            if (!ThemePreview.Holds(PreviewGate.Install)) CheckForUpdate();
        }

        void ISettingsHost.RepairScarlett()
        {
            if (!ThemePreview.Holds(PreviewGate.Install)) RepairScarlett();
        }

        void ISettingsHost.RestartWelcomeTour() => RestartWelcomeTour();

        /// <summary>
        /// Run the frame counter's setup (Settings → Overlay, the in-game menu's overlay card) and say how it went: on,
        /// set up (sign out and back in), the admin prompt declined, or not done. The rows that offered it follow the new status.
        /// </summary>
        private async void RunFpsSetup()
        {
            if (FpsService.SetupRunning) return;
            ShowToast(L10n.Get("ApproveAdminPromptFrameCounter"), NoticeKind.Working);
            FpsSetupResult? result;
            try { result = await FpsService.SetupAsync(); }
            catch (Exception ex) { DebugLogger.Log("[FPS] setup crashed: " + ex.Message); result = FpsSetupResult.Failed; }
            if (result is not FpsSetupResult r) { _notice.Hide(); return; }
            ShowToast(CommandCenterBridge.FpsSetupMessage(r) ?? L10n.Get("FrameCounterSetUpSignOutOrRestart"), r == FpsSetupResult.Failed ? NoticeKind.Error : NoticeKind.Info);
            ActiveSettings?.Rebuild();
            RefreshGameMenuPerformance();
        }

        private void OpenSettings() => OpenSettingsAt(null);

        /// <summary>
        /// A theme or plugin file opened from outside Scarlett: Settings → Appearance for a theme, Settings → Plugins for a
        /// plugin, then the file's import page.
        /// </summary>
        private void OpenThemeFile(string path)
        {
            DebugLogger.Log($"[Extensions] opened from outside: {System.IO.Path.GetFileName(path)}");
            string category = path.EndsWith(global::Scarlett.Plugins.PluginPackage.Extension, StringComparison.OrdinalIgnoreCase)
                ? SettingsViewModel.PluginsId : SettingsViewModel.AppearanceId;
            OpenSettingsAt(new SettingsView.Position(category, null, InCategory: true, new Dictionary<string, string>()));
            _extensionsSettings?.ImportFile(path);
        }

        /// <summary>
        /// Settings → In game → Arrange tabs, from Quick access's System tab: Settings opens at In game (on its Arrange
        /// tabs row) when it isn't open, and the page opens over it, so B goes back to In game.
        /// </summary>
        private void OpenQuickTabsSettings()
        {
            if (ActiveSettings == null)
                OpenSettingsAt(new SettingsView.Position(SettingsViewModel.InGameId, L10n.Get("ArrangeTabs"), InCategory: true, new Dictionary<string, string>()));
            _inGameSettings?.OpenTabsPage();
        }

        /// <summary>Settings → Free up space from Downloads: Storage, largest games first, on every drive.</summary>
        private void OpenStorageToFreeSpace()
        {
            _storageSettings?.ShowAllLargestFirst();
            OpenSettingsAt(new SettingsView.Position(SettingsViewModel.StorageId, null, InCategory: true, new Dictionary<string, string>()));
        }

        /// <summary>The place <see cref="GoTo"/> takes for Settings → Controller on the Desktop map.</summary>
        private const string DesktopMapPlace = "desktopControls";

        /// <summary>"Change the layout" on the layout card (raised on the UI thread): Scarlett to the front on the Desktop map.</summary>
        private void OnDesktopLayoutRequested() => App.ShowTabFromRedirect(DesktopMapPlace);

        /// <summary>
        /// Settings → Controller with the Desktop map on the picture page. Called by <see cref="GoTo"/> after it closed
        /// every panel, so Settings opens fresh (and its closing puts the map underneath back, as always).
        /// </summary>
        private void OpenDesktopMapSettings()
        {
            ControllerMap.EditingDesktop = true;
            OpenSettingsAt(new SettingsView.Position(SettingsViewModel.ControllerId, null, true, new Dictionary<string, string>()));
        }

        /// <summary>Open Settings at <paramref name="start"/> (a category, possibly entered), or at the top.</summary>
        private async void OpenSettingsAt(SettingsView.Position? start)
        {
            if (ActiveSettings != null) return;
            _sleepSettings?.SettingsOpened();

            var panel = _settings.Create(start);
            // Storage measures game folders only while Settings is open.
            panel.Closed += StorageService.CancelPending;
            // Control apps that start or stop while Settings is open show in the Performance control row.
            _performanceSettings?.SettingsOpened();
            panel.Closed += () => _performanceSettings?.SettingsClosed();
            // The Desktop map is only ever chosen in Settings: leaving Settings goes back to the map underneath.
            panel.Closed += () => ControllerMap.EditingDesktop = false;
            Push(panel);
            Focus(FocusState.Programmatic);

            try
            {
                // The living-room Start at sign-in row can only be used once the startup task is known.
                // (ActiveSettings, not the view made above: the layout may have been switched meanwhile.)
                if (_systemSettings is { } system && await system.FindStartupTaskAsync() && _panels.Count > 0 && _panels[^1] == panel)
                    ActiveSettings?.Rebuild();
            }
            catch (Exception ex) { DebugLogger.Log($"[Startup] {ex.Message}"); }
            await _signIn.CheckEpicSignInAsync(panel);
        }
    }
}
