using Scarlett.Controls;
using Scarlett.Extensions;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Appearance: how Scarlett looks, a group of rows each. The themes come first (appearance.theme, registered
    /// by <see cref="ExtensionsSettingsRows"/>, which also holds the themes' pages and import), then the colours, then the
    /// look of Home (its tile style, the game logos, the minimal header, the clock), then the interface size and the
    /// Settings and menu layouts. Each row writes the same setting it always has; only where it shows is this category's.
    /// </summary>
    internal sealed class AppearanceSettingsRows : SettingsRowsBase
    {
        /// <summary>The name of the theme in use, as the themes' rows have it (for the summary).</summary>
        private readonly Func<string> _themeInUse;

        public AppearanceSettingsRows(SettingsRowsContext context, Func<string> themeInUse) : base(context) => _themeInUse = themeInUse;

        public override void Register()
        {
            AddCategory(SettingsViewModel.AppearanceId, rail: 25, hub: 25, () => new(L10n.Get("Appearance"), "", AppearanceSummary));
            // appearance.theme (0) is the themes' group, ExtensionsSettingsRows.
            AddRows("appearance.colors", SettingsViewModel.AppearanceId, 100, ColorRows);
            AddRows("appearance.home", SettingsViewModel.AppearanceId, 200, HomeRows);
            AddRows("appearance.layout", SettingsViewModel.AppearanceId, 300, LayoutRows);
        }

        /// <summary>"Scarlett Default · 100%".</summary>
        private string AppearanceSummary() => $"{_themeInUse()} · {SettingsStore.Data.InterfaceSize}%";

        /// <summary>
        /// The accent, highlight and background colours (appearance.colors): the accent one pick for every theme, the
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
                new() { Label = L10n.Get("AccentColor"), Glyph = "", Detail = L10n.Get("AccentColorDescription"),
                    Options = accents.Select(ColorChoices.Name).ToArray(),
                    Selected = () => ColorChoices.IndexOf(accents, Appearance.Accent, Palette.WindowsAccentChoice),
                    Preview = () => ColorSample.Create(Appearance.Accent, Appearance.Highlight),
                    PreviewOption = i => ColorSample.Create(accents[i], Appearance.Highlight),
                    Choose = i => Appearance.Choose(accent: accents[i]) },
                new() { Label = L10n.Get("HighlightColor"), Glyph = "", Detail = L10n.Get("HighlightColorDescription"),
                    Options = highlights.Select(ColorChoices.Name).ToArray(),
                    Selected = () => ColorChoices.IndexOf(highlights, Appearance.Highlight, Palette.WhiteHighlight),
                    Preview = () => ColorSample.Create(Appearance.Accent, Appearance.Highlight),
                    PreviewOption = i => ColorSample.Create(Appearance.Accent, highlights[i]),
                    Choose = i => Appearance.Choose(highlight: highlights[i]) },
                // The background is read as screens are built, so a choice builds the shell again: a choice list, so that
                // stepping through it doesn't build it for every one on the way.
                new() { Label = L10n.Get("BackgroundColor"), Glyph = "", Detail = L10n.Get("BackgroundColorDescription"),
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

        /// <summary>
        /// The look of Home (appearance.home): the tiles' style, the game logos, the minimal header and the clock. Home, the
        /// Library and the header follow a change by themselves (setting.changed).
        /// </summary>
        private PadRow[] HomeRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("Home")),
                new() { Label = L10n.Get("TileStyle"), Glyph = "",
                    PreviewDetail = L10n.Get("ThemeDescription"),
                    Options = HomeTheme.All.Select(theme => theme.Title).ToArray(),
                    Selected = () => Array.IndexOf(HomeTheme.All, HomeTheme.FromId(d.HomeTileStyle)),
                    Choose = i => { d.HomeTileStyle = HomeTheme.All[i].Id; Saved(nameof(d.HomeTileStyle)); },
                    Preview = () => HomeSettingsRows.HomePreview(d.HomeQuickResume, HomeTheme.FromId(d.HomeTileStyle)),
                    PreviewOption = i => HomeSettingsRows.HomePreview(d.HomeQuickResume, HomeTheme.All[i]) },
                new() { Label = L10n.Get("GameLogos"), Glyph = "",
                    Detail = L10n.Get("GameLogosDescription"),
                    IsOn = () => !d.HideHomeGameLogos,
                    Adjust = _ => { d.HideHomeGameLogos = !d.HideHomeGameLogos; Saved(nameof(d.HideHomeGameLogos)); } },
                new() { Label = L10n.Get("MinimalUi"), Glyph = "",
                    Detail = L10n.Get("MinimalUiDescription"),
                    IsOn = () => d.MinimalHomeUi,
                    Adjust = _ => { d.MinimalHomeUi = !d.MinimalHomeUi; Saved(nameof(d.MinimalHomeUi)); } },
                new() { Label = L10n.Get("Clock"), Glyph = "", Detail = L10n.Get("ChooseTheTimeFormatInTheLauncherHeader"),
                    Options = new[] { L10n.Get("Text12Hour"), L10n.Get("Text24Hour") },
                    Selected = () => d.Clock24h ? 1 : 0,
                    Choose = i => { d.Clock24h = i == 1; Saved(nameof(d.Clock24h)); } },
            ];
        }

        /// <summary>The interface size, and how Settings and the menu over a game lay out their sections (appearance.layout).</summary>
        private PadRow[] LayoutRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("LayoutAndSize")),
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
                new() { Label = L10n.Get("MenuLayout"), Glyph = "", Detail = L10n.Get("MenuLayoutDescription"),
                    Options = new[] { L10n.Get("TopBar"), L10n.Get("SideRail") },
                    Selected = () => GameMenuSurface.GameMenuRailLayout ? 1 : 0,
                    Preview = () => GameMenuSchematic.Draw(GameMenuSurface.GameMenuRailLayout),
                    PreviewOption = i => GameMenuSchematic.Draw(i == 1),
                    Choose = i => GameMenuSurface.SaveGameMenuLayout(i == 1 ? MenuLayout.SideRail : MenuLayout.TopBar) },
            ];
        }
    }
}
