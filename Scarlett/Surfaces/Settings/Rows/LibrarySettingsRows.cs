using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Library: adding games, apps and emulated games by hand, the sources the library takes games from, what
    /// the Library shows, where game details and art come from, and its upkeep, a group of rows each. The Library follows
    /// a change by itself (setting.changed).
    /// </summary>
    internal sealed class LibrarySettingsRows : SettingsRowsBase
    {
        private static readonly string[] LibrarySources = { "Steam", "Xbox", "Epic", "GOG" };

        public LibrarySettingsRows(SettingsRowsContext context) : base(context) { }

        public override void Register()
        {
            AddCategory(SettingsViewModel.LibraryId, rail: 500, hub: 800, () => new(L10n.Get("Library"), "\uE8F1", LibrarySummary));
            AddRows("library.add", SettingsViewModel.LibraryId, 0, AddingRows);
            AddRows("library.sources", SettingsViewModel.LibraryId, 100, SourceRows);
            AddRows("library.display", SettingsViewModel.LibraryId, 200, DisplayRows);
            AddRows("library.metadata", SettingsViewModel.LibraryId, 250, MetadataRows);
            AddRows("library.maintenance", SettingsViewModel.LibraryId, 300, MaintenanceRows);
        }

        /// <summary>A switch for each source the library takes games from (library.sources).</summary>
        private static PadRow[] SourceRows()
        {
            var d = SettingsStore.Data;
            PadRow SourceToggle(string name) => new()
            {
                Label = name,
                Glyph = "",
                IsOn = () => !d.DisabledSources.Contains(name),
                Detail = L10n.Format("IncludeGamesFrom0InYourLibrary", name),
                Adjust = dir =>
                {
                    if (!d.DisabledSources.Remove(name)) d.DisabledSources.Add(name);
                    Saved(nameof(d.DisabledSources));
                    _ = LibraryService.ForceRefreshAsync();
                },
            };
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("Sources")) };
            foreach (var name in LibrarySources)
            {
                rows.Add(SourceToggle(name));
                // GOG's own option follows its switch: its games can start through Galaxy instead (GogGalaxy).
                if (name == "GOG") rows.Add(LaunchViaGogRow());
            }
            return [.. rows];
        }

        /// <summary>
        /// GOG's switch (an indented option of the GOG source): its games start through GOG Galaxy, which syncs their
        /// cloud saves and checks their updates first (GogGalaxy). Blocked while the GOG source is off, and it says
        /// so when Galaxy isn't installed — games then start through their own program either way.
        /// </summary>
        private static PadRow LaunchViaGogRow()
        {
            var d = SettingsStore.Data;
            return new()
            {
                Label = L10n.Get("LaunchViaGOG"), Glyph = "\ue8f1", Indent = true,
                Detail = L10n.Get("LaunchViaGOGDescription"),
                Blocked = () => d.DisabledSources.Contains("GOG") ? L10n.Format("UsedWhen0IsOn", "GOG") : null,
                Note = () => GogGalaxy.ClientPath() == null ? L10n.Get("GogGalaxyNotInstalled") : null,
                IsOn = () => d.LaunchGogViaGalaxy,
                Adjust = _ => { d.LaunchGogViaGalaxy = !d.LaunchGogViaGalaxy; Saved(nameof(d.LaunchGogViaGalaxy)); },
            };
        }

        /// <summary>Adding a game, an app or emulated games (library.add).</summary>
        private PadRow[] AddingRows()
        {
            return
            [
                PadRow.Section(L10n.Get("Add")),
                new() { Label = L10n.Get("AddAGame2"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("AddAGame2Description"), Invoke = () => Host.OpenAddProgram(false) },
                new() { Label = L10n.Get("AddAnApp2"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("AddAnApp2Description"), Invoke = () => Host.OpenAddProgram(true) },
                new() { Label = L10n.Get("AddEmulatedGames2"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("AddEmulatedGames2Description"), Invoke = Host.OpenAddEmulated },
            ];
        }

        /// <summary>What the Library shows (library.display).</summary>
        private static PadRow[] DisplayRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("Display")),
                new() { Label = L10n.Get("EmulatedCartridges"), Glyph = "",
                    Detail = L10n.Get("EmulatedCartridgesDescription"),
                    IsOn = () => !d.HideEmulatedCartridges,
                    Adjust = _ => { d.HideEmulatedCartridges = !d.HideEmulatedCartridges; Saved(nameof(d.HideEmulatedCartridges)); } },
            ];
        }

        /// <summary>
        /// Game details and art (library.metadata): LaunchBox's games database as a source of descriptions, screenshots and
        /// artwork for games no store describes, on or off, and downloading it again (the first time too); then the
        /// SteamGridDB key, which is kept with the other API keys under Accounts: its row here opens Accounts on it.
        /// </summary>
        private PadRow[] MetadataRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("GameDetailsAndArt")),
                new() { Label = L10n.Get("LaunchBoxMetadata"), Glyph = "\ue8f1",
                    Detail = L10n.Get("UseLaunchBoxMetadataForGames"),
                    IsOn = () => d.LaunchBoxMetadataEnabled,
                    Adjust = _ =>
                    {
                        d.LaunchBoxMetadataEnabled = !d.LaunchBoxMetadataEnabled;
                        Saved(nameof(d.LaunchBoxMetadataEnabled));
                        if (d.LaunchBoxMetadataEnabled) GameMetadataService.NotifyLaunchBoxChanged();
                    } },
                new() { Label = L10n.Get("UpdateLaunchBoxMetadata"), Glyph = "\ue72c",
                    Detail = L10n.Get("UpdateLaunchBoxMetadataDescription"),
                    Invoke = UpdateLaunchBoxMetadata },
                new() { Label = L10n.Get("SteamGridDBAPIKey"), Glyph = "\uE8D7", OpensPage = true,
                    Detail = L10n.Get("SteamGridDBKeyInAccountsDescription"),
                    Value = () => SettingsPlaces.Path(L10n.Get("Accounts"), L10n.Get("APIKeys")),
                    Invoke = () => Settings.GoTo(new SettingsView.Position(SettingsViewModel.AccountsId, L10n.Get("SteamGridDBAPIKey"),
                        InCategory: true, new Dictionary<string, string>())) },
            ];
        }

        /// <summary>Downloads the database and builds the index, with a toast while it runs (a few minutes) and when done.</summary>
        private void UpdateLaunchBoxMetadata() => _ = GameMetadataService.UpdateLaunchBoxWithNoticesAsync(Host.ShowToast);

        /// <summary>Scanning the sources again, the artwork and the store lists (library.maintenance).</summary>
        private PadRow[] MaintenanceRows()
        {
            return
            [
                PadRow.Section(L10n.Get("Maintenance")),
                new() { Label = L10n.Get("RefreshLibraryNow"), Glyph = "", Detail = L10n.Get("ScanYourSourcesForChanges"),
                    Invoke = () => { _ = LibraryService.ForceRefreshAsync(); Host.ShowToast(L10n.Get("RefreshingLibrary")); } },
                new() { Label = L10n.Get("ReDownloadAllArtwork"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("ReDownloadAllArtworkDescription"),
                    Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("DeleteAllCachedArtworkAndDownloadItAgain"), L10n.Get("ReDownload"), () => { ArtworkService.ClearAll(); HostEvents.ArtworkCleared(); Host.ShowToast(L10n.Get("DownloadingArtwork")); }) },
                new() { Label = L10n.Get("RefreshStoreLists"), Glyph = "", Detail = L10n.Get("ReloadTheStoreAndGamePassListings"),
                    Invoke = () => { Shell.RefreshStoreLists(); Host.ShowToast(L10n.Get("StoreListsWillRefresh")); } },
            ];
        }

        /// <summary>"All sources", "No sources", or the ones on ("Steam, Epic").</summary>
        private static string LibrarySummary()
        {
            var on = LibrarySources.Where(source => !SettingsStore.Data.DisabledSources.Contains(source)).ToList();
            return on.Count == LibrarySources.Length ? L10n.Get("AllSources")
                : on.Count == 0 ? L10n.Get("NoSources")
                : string.Join(", ", on);
        }
    }
}
