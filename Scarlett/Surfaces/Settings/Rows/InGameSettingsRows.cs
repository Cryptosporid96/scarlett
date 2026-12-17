using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Plugins;
using Scarlett.Services;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → In game: the in-game menu, whether it pauses the game, and on a living-room PC the button that opens it;
    /// then Quick access in place of Game Bar, the page that arranges the tabs (InGameSettingsRows.Tabs.cs), and while
    /// Discord is installed the keys its Quick access tiles press.
    /// </summary>
    internal sealed partial class InGameSettingsRows : SettingsRowsBase
    {
        private readonly PluginHost _plugins;

        /// <param name="plugins">The session's plugins, whose Quick access tabs the Arrange tabs page lists with the menu's own.</param>
        public InGameSettingsRows(SettingsRowsContext context, PluginHost plugins) : base(context)
        {
            _plugins = plugins;
        }

        public override void Register()
        {
            AddCategory(SettingsViewModel.InGameId, rail: 200, hub: 300, () => new(L10n.Get("InGame"), "\uE7FC", InGameSummary));
            AddRows("inGame", SettingsViewModel.InGameId, 0, InGameRows);
            AddRows("inGame.quickAccess", SettingsViewModel.InGameId, 100, QuickAccessRows);
        }

        private PadRow[] InGameRows()
        {
            var d = SettingsStore.Data;
            var rows = new List<PadRow>();
            // A living-room PC has one menu button, and Windows' own shortcut on it is off while Scarlett runs
            // (MainWindow.ApplyWindowsShortcuts).
            if (DeviceProfile.IsLivingRoom)
                rows.Add(new() { Label = L10n.Get("MenuButton"), Glyph = "", Detail = L10n.Get("MenuButtonDescription"),
                    Options = MenuButtonOptions(),
                    Selected = () => d.XboxButtonMenu ? 1 : 0,
                    Choose = i =>
                    {
                        d.XboxButtonMenu = i == 1;
                        Saved(nameof(d.XboxButtonMenu));
                        Settings.Rebuild();
                    } });
            rows.Add(new() { Label = L10n.Get("InGameMenu"), Glyph = "",
                Detail = DeviceProfile.IsLivingRoom ? L10n.Format("LivingRoomGameMenuShortcut", LivingRoomPanels.MenuButtonName) : L10n.Get("InGameMenuDescription"),
                IsOn = () => d.InGameMenu, Adjust = _ => { d.InGameMenu = !d.InGameMenu; Saved(nameof(d.InGameMenu)); } });
            rows.Add(new() { Label = L10n.Get("PauseWhenTheMenuOpens"), Glyph = "", Indent = true,
                Detail = L10n.Get("PauseWhenTheMenuOpensDescription"),
                Note = () => d.InGameMenu ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("InGameMenu")),
                IsOn = () => d.InGameMenuPause, Adjust = _ => { d.InGameMenuPause = !d.InGameMenuPause; Saved(nameof(d.InGameMenuPause)); } });

            return rows.ToArray();
        }

        /// <summary>
        /// "Open Quick access instead of Game Bar": what opens Game Bar on a button opens Quick access. The
        /// buttons follow by themselves, reading the setting when one runs; the Controller panel names the choices by it
        /// as it is built. On a device whose system button isn't free (an Xbox Ally without the driver that keeps its Xbox
        /// button from Windows), one line says that button stays Windows'. On a living-room PC the button is the
        /// controller's Xbox button (LivingRoomXboxButton), so the description says so, and one line says when the menu
        /// button has it instead.
        /// </summary>
        private PadRow[] QuickAccessRows()
        {
            var d = SettingsStore.Data;
            var systemButton = ControllerMap.SystemButton;
            // A living-room PC's Xbox button only opens Quick access on the Experimental channel (MainWindow).
            bool pcXboxButton = DeviceProfile.IsLivingRoom && ExperimentalFeatures.IsOn(ExperimentalFeature.PcXboxButtonQuickAccess);
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("QuickAccessReplacesGameBar"), Glyph = "\uE700",
                    Detail = L10n.Get(pcXboxButton ? "QuickAccessReplacesGameBarLivingRoomDescription" : "QuickAccessReplacesGameBarDescription"),
                    Note = () => systemButton is { Free: false } ? L10n.Format("QuickAccessSystemButtonStaysWithWindows0", L10n.Get(systemButton.NameKey))
                        : pcXboxButton && d.XboxButtonMenu ? L10n.Get("QuickAccessXboxButtonIsMenuButton")
                        : null,
                    IsOn = () => d.QuickAccessReplacesGameBar,
                    Adjust = _ =>
                    {
                        d.QuickAccessReplacesGameBar = !d.QuickAccessReplacesGameBar;
                        Saved(nameof(d.QuickAccessReplacesGameBar));
                    } },
                new() { Label = L10n.Get("ArrangeTabs"), Glyph = GameMenuSurface.QuickTabsGlyph, OpensPage = true,
                    Detail = L10n.Get("ArrangeTabsDescription"),
                    Invoke = OpenTabsPage },
            };
            // While Discord is installed: the keys its tiles press, to set in Discord once; A brings Discord up for it.
            // Like the tiles, Experimental channel only (ExperimentalFeature.DiscordTiles).
            if (ExperimentalFeatures.IsOn(ExperimentalFeature.DiscordTiles) && DiscordClient.Installed)
                rows.Add(new() { Label = L10n.Get("DiscordKeys"), Glyph = "\uE8F2",
                    Detail = L10n.Format("DiscordKeysDescription", DiscordRules.KeyName(DiscordRules.MuteKey),
                        DiscordRules.KeyName(DiscordRules.DeafenKey), DiscordRules.KeyName(DiscordRules.OverlayKey)),
                    Invoke = DiscordClient.Show });
            return rows.ToArray();
        }

        private static string[] MenuButtonOptions() => new[] { L10n.Get("MenuButtonViewAndMenu"), L10n.Get("MenuButtonXbox") };

        /// <summary>"Menu on"; on a living-room PC "Menu on · View + Menu".</summary>
        private static string InGameSummary()
        {
            var d = SettingsStore.Data;
            var parts = new List<string> { L10n.Get(d.InGameMenu ? "MenuOn" : "MenuOff") };
            if (DeviceProfile.IsLivingRoom) parts.Add(MenuButtonOptions()[d.XboxButtonMenu ? 1 : 0]);
            return string.Join(" · ", parts);
        }
    }
}
