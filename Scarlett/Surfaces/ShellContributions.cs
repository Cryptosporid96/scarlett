using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The contribution points the shell fills from the registry (docs/modular-architecture.md, "Contribution registry"), with
    /// what their contributions carry. Scarlett's own tabs, Settings categories and rows, ≡ Options rows, Library collections
    /// and the game page's buttons are registered on them at startup, the way plugins' will be.
    /// </summary>
    internal static class ShellContributions
    {
        /// <summary>The header's tabs. Visible for the settings (the Hide* settings hide Game Pass, the Store and Friends).</summary>
        public static readonly ContributionPoint<NavTab, ScarlettSettingsData> Tabs = new(ShellTabs.PointId);

        /// <summary>Settings' categories. Visible for the layout (true: the hub's tiles; false: the rail).</summary>
        public static readonly ContributionPoint<SettingsCategoryContribution<SettingsCategoryHead>, bool> SettingsCategories =
            new(SettingsViewModel.PointId);

        /// <summary>The groups of rows of Settings' categories. Visible for the layout, as the categories are.</summary>
        public static readonly ContributionPoint<SettingsRowGroup<PadRow>, bool> SettingsRows = new(SettingsViewModel.RowsPointId);

        /// <summary>The rows of ≡ Options above its details. Visible for what it's open for.</summary>
        public static readonly ContributionPoint<GameAction, GameActionTarget> GameActions = new("game.action");

        /// <summary>
        /// The Library rail's collections. Visible for the rail's context (how many games and apps are hidden). Declared beside
        /// the Library's model so the tests reach it.
        /// </summary>
        public static readonly ContributionPoint<LibraryCollection, LibraryRailContext> LibraryCollections =
            Scarlett.Surfaces.LibraryCollections.Point;

        /// <summary>
        /// The game page's buttons after the main one, each with its element on the page. Visible for the copy picked and
        /// whether it downloads.
        /// </summary>
        public static readonly ContributionPoint<GamePageAction<Border>, GamePageState> GamePageActions = new(GamePageViewModel.PointId);

        /// <summary>
        /// The tiles of the game page's Performance strip, each with its element on the page. Visible for the game the
        /// page shows, its preset and what the device can set (GamePerformanceStrip).
        /// </summary>
        public static readonly ContributionPoint<GamePerformanceTile<Border>, GamePerformanceState> GamePagePerformanceTiles = new(GamePerformanceStrip.PointId);
    }

    /// <summary>
    /// nav.tab: a tab along the header, the screen it shows (its ID is the tab's), its name and its icon (a glyph of
    /// the symbol font). The header shows the icon; the name is what a screen reader says and what Settings lists.
    /// </summary>
    /// <param name="Glyph">The tab's icon, from the icon font.</param>
    /// <param name="Words">
    /// Instead of <paramref name="Glyph"/>: the icon spelled out in small capitals, a line break between its lines
    /// ("GAME\nPASS"), for a tab that no plain symbol says and whose own mark isn't Scarlett's to use.
    /// </param>
    internal sealed record NavTab(ISurface Surface, string Label, string Glyph, string? Words = null);

    /// <summary>
    /// settings.category: what a Settings category shows apart from its rows (settings.rows): its name, its icon and the
    /// line under its name on the hub.
    /// </summary>
    /// <param name="Summary">The line under the name on the hub's tile, read each time it's drawn.</param>
    /// <param name="CustomPage">For a category without rows: the page it opens (Controller's picture of the controller).</param>
    /// <param name="Opened">
    /// Called whenever the category's page is shown (again after a rebuild), for work only worth doing once someone looks
    /// at it (Storage measures game folders then). Must be cheap to call again.
    /// </param>
    internal sealed record SettingsCategoryHead(string Name, string Glyph, Func<string>? Summary = null,
        Func<PadPanel>? CustomPage = null, Action? Opened = null);

    /// <summary>
    /// What ≡ Options is open for: a game of the library, or a game of a store with the copy installed and its download, if
    /// any (looked up once, as the menu opens).
    /// </summary>
    internal sealed record GameActionTarget(Game? Game, StoreItem? Item, Game? Installed, DownloadJob? Job);

    /// <summary>game.action: a row of ≡ Options, built for what the menu is open for each time it opens.</summary>
    internal sealed record GameAction(Func<GameActionTarget, PadRow> Row);
}
