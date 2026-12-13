using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Storage: free space on each drive and the Epic install folder, and the installed store games by size or
    /// last played, each one uninstallable from here, a group of rows each. The order and the drive filter last for the
    /// session (no saved setting). The figures come from StorageService; the decisions (order, filter, totals, drive names) from
    /// StorageCatalog. The uninstall itself is ≡ Options' (<see cref="GameOptionsPanels.UninstallGame"/>).
    /// </summary>
    internal sealed class StorageSettingsRows : SettingsRowsBase
    {
        /// <summary>≡ Options' panels, which uninstall a game with the toasts saying how it goes.</summary>
        private readonly GameOptionsPanels _gameOptions;

        /// <summary>The shell's thread, where measured sizes refresh the open Settings view.</summary>
        private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

        private static readonly StorageSort[] StorageSorts = { StorageSort.Size, StorageSort.LastPlayed, StorageSort.Name };
        private StorageSort _storageSort = StorageSort.Size;
        /// <summary>The drive the game list is narrowed to ("D:"), or null for all of them.</summary>
        private string? _storageDrive;
        private bool _storageHooked;

        public StorageSettingsRows(SettingsRowsContext context, GameOptionsPanels gameOptions) : base(context) => _gameOptions = gameOptions;

        public override void Register()
        {
            AddCategory(SettingsViewModel.StorageId, rail: 600, hub: 900,
                () => new(L10n.Get("Storage"), "\uEDA2", StorageSummary, Opened: MeasureStorage));
            AddRows("storage.drives", SettingsViewModel.StorageId, 0, DriveRows);
            AddRows("storage.installedGames", SettingsViewModel.StorageId, 100, GameRows);
        }

        /// <summary>To free up space (Downloads): the games largest first, on every drive, when Settings opens at Storage.</summary>
        public void ShowAllLargestFirst()
        {
            _storageSort = StorageSort.Size;
            _storageDrive = null;
        }

        /// <summary>
        /// The games Storage lists: every installed game the uninstaller handles (Steam, Xbox, Epic, GOG), hidden ones
        /// included since they take room too. Games added by hand and emulated games are left out.
        /// </summary>
        private static List<Game> StorageGames() => LibraryService.Games.Where(Uninstaller.CanUninstall).ToList();

        /// <summary>The Storage page is showing: measure the games again in the background (largest known first).</summary>
        private void MeasureStorage()
        {
            HookStorage();
            StorageService.Measure(StorageCatalog.Sort(StorageGames(), StorageSort.Size, StorageService.SizeOf));
        }

        /// <summary>
        /// Once: each measured size refreshes the open Settings view's values, and the end of a batch rebuilds it (while
        /// Storage is showing) so the Size order and the drive totals are right. Nothing happens once Settings is closed.
        /// </summary>
        private void HookStorage()
        {
            if (_storageHooked) return;
            _storageHooked = true;
            Action measured = () => _dispatcher.TryEnqueue(() => Settings.Refresh());
            Host.Lifetime.On(() => StorageService.SizeMeasured += measured, () => StorageService.SizeMeasured -= measured, "StorageService.SizeMeasured");
            // Only while Storage is the category showing: a rebuild ends a value being edited, which mustn't happen to
            // someone who has moved on to another category. (Storage's rows are then in the old order until its next rebuild.)
            Action finished = () => _dispatcher.TryEnqueue(() =>
            {
                if (Settings.Active is { } settings && settings.Where().Id == SettingsViewModel.StorageId) settings.Rebuild();
            });
            Host.Lifetime.On(() => StorageService.MeasuringFinished += finished, () => StorageService.MeasuringFinished -= finished, "StorageService.MeasuringFinished");
        }

        /// <summary>Each drive with its free space and what the listed games take on it, then the Epic install folder (storage.drives).</summary>
        private PadRow[] DriveRows()
        {
            var drives = StorageService.Drives();
            var games = StorageGames();
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("StorageDrives")) };
            foreach (var drive in drives)
            {
                string letter = drive.Letter;
                rows.Add(new PadRow
                {
                    Label = StorageDriveName(drive), Glyph = "", Fact = true,
                    Value = () => StorageDriveNow(letter) is { } now
                        ? L10n.Format("StorageFreeOf01", DownloadJob.Size(now.Free), DownloadJob.Size(now.Total)) : "",
                    Fraction = () => StorageDriveNow(letter)?.Used ?? 0,
                    Note = () => StorageGamesOn(games, letter),
                });
            }
            // Where Epic games are installed.
            rows.Add(new() { Label = L10n.Get("EpicInstallFolder"), Glyph = "", Fact = true, Value = () => Legendary.InstallBase });
            return rows.ToArray();
        }

        /// <summary>The installed games, with their order and drive filter (storage.installedGames).</summary>
        private PadRow[] GameRows()
        {
            var drives = StorageService.Drives();
            var games = StorageGames();
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("StorageInstalledGames")) };
            if (games.Count == 0)
            {
                rows.Add(new PadRow { Label = L10n.Get("StorageNoGames"), Glyph = "", Fact = true, Detail = L10n.Get("StorageNoGamesDescription") });
                return rows.ToArray();
            }

            rows.Add(new PadRow
            {
                Label = L10n.Get("SortBy"), Glyph = "",
                Options = new[] { L10n.Get("Size"), L10n.Get("LastPlayed"), L10n.Get("SortByName") },
                Selected = () => Math.Max(0, Array.IndexOf(StorageSorts, _storageSort)),
                Choose = i => { _storageSort = StorageSorts[i]; Settings.Rebuild(); },
            });
            var gameDrives = StorageCatalog.Drives(games);
            if (_storageDrive != null && !gameDrives.Contains(_storageDrive, StringComparer.OrdinalIgnoreCase)) _storageDrive = null;
            if (gameDrives.Count > 1)
            {
                var options = new List<string> { L10n.Get("StorageAllDrives") };
                options.AddRange(gameDrives.Select(letter => drives.FirstOrDefault(d => d.Letter == letter) is { } known ? StorageDriveName(known) : letter));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("Drive"), Glyph = "",
                    Options = options,
                    Selected = () => _storageDrive == null ? 0 : gameDrives.FindIndex(d => string.Equals(d, _storageDrive, StringComparison.OrdinalIgnoreCase)) + 1,
                    Choose = i => { _storageDrive = i == 0 ? null : gameDrives[i - 1]; Settings.Rebuild(); },
                });
            }
            var shown = StorageCatalog.Sort(StorageCatalog.OnDrive(games, _storageDrive), _storageSort, StorageService.SizeOf);
            rows.AddRange(shown.Select(StorageGameRow));
            return rows.ToArray();
        }

        /// <summary>A game: its size, where it is and when it was last played; A asks, then uninstalls it.</summary>
        private PadRow StorageGameRow(Game game)
        {
            var detail = new List<string> { L10n.SourceLabel(game) };
            if (StorageCatalog.DriveOf(game) is { } letter) detail.Add(letter);
            detail.Add(game.LastPlayed > 0 ? L10n.Format("Played0", RelativeTime.AgoLower(DateTimeOffset.FromUnixTimeSeconds(game.LastPlayed))) : L10n.Get("NeverPlayed"));
            return new PadRow
            {
                Label = game.Name, Glyph = "",
                Detail = string.Join(" · ", detail),
                Value = () => StorageSizeText(game),
                Preview = () => StorageCover(game),
                Invoke = () =>
                {
                    string question = StorageService.SizeOf(game) is long bytes
                        ? L10n.Format("UninstallFrees01", game.Name, DownloadJob.Size(bytes))
                        : L10n.Format("Uninstall0", game.Name);
                    Host.Confirm(PanelSide.Full, question, L10n.Get("Uninstall"), () => _gameOptions.UninstallGame(game));
                },
            };
        }

        /// <summary>"42.1 GB"; "Measuring…" until the first figure arrives; "Unknown size" when measuring found nothing.</summary>
        private static string StorageSizeText(Game game) =>
            StorageService.SizeOf(game) is long bytes ? DownloadJob.Size(bytes)
            : StorageService.FoundNothing(game) ? L10n.Get("StorageUnknownSize")
            : L10n.Get("StorageMeasuring");

        /// <summary>"Games: 380 GB" under a drive, once every listed game on it has been measured (or has a known size).</summary>
        private static string? StorageGamesOn(List<Game> games, string letter)
        {
            var here = StorageCatalog.OnDrive(games, letter);
            if (here.Count == 0 || here.Any(g => StorageService.SizeOf(g) == null && !StorageService.FoundNothing(g))) return null;
            return StorageCatalog.TotalsByDrive(here, StorageService.SizeOf).TryGetValue(letter, out var bytes)
                ? L10n.Format("StorageGamesSize0", DownloadJob.Size(bytes)) : null;
        }

        private static StorageDrive? StorageDriveNow(string letter) =>
            StorageService.Drives().FirstOrDefault(d => string.Equals(d.Letter, letter, StringComparison.OrdinalIgnoreCase));

        /// <summary>"Internal SSD (C:)", "microSD card (D:)", "Games (E:)" (a fixed drive by its volume label).</summary>
        private static string StorageDriveName(StorageDrive drive)
        {
            string name = StorageCatalog.NameKind(drive.System, drive.MicroSd, drive.Removable, drive.Label, DeviceProfile.IsLivingRoom) switch
            {
                DriveNameKind.InternalSsd => L10n.Get("StorageInternalSsd"),
                DriveNameKind.SystemDrive => L10n.Get("StorageSystemDrive"),
                DriveNameKind.MicroSd => L10n.Get("StorageMicroSd"),
                DriveNameKind.Removable => L10n.Get("StorageRemovableDrive"),
                DriveNameKind.Label => drive.Label!.Trim(),
                _ => L10n.Get("Drive"),
            };
            return L10n.Format("StorageDriveName01", name, drive.Letter);
        }

        /// <summary>"212 GB free", with the microSD card's when one is in: "212 GB free · microSD 98 GB free".</summary>
        private static string StorageSummary()
        {
            var (system, card) = StorageCatalog.SummaryFigures(StorageService.Drives());
            var parts = new List<string>();
            if (system is long free) parts.Add(L10n.Format("StorageFree0", DownloadJob.Size(free)));
            if (card is long cardFree) parts.Add(L10n.Format("StorageMicroSdFree0", DownloadJob.Size(cardFree)));
            return string.Join(" · ", parts);
        }

        /// <summary>The game's cover for the preview column, filled in once the artwork is found.</summary>
        private static UIElement StorageCover(Game game)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            _ = ShowCoverAsync(image, game);
            return new Border
            {
                Width = 180, Height = 270, CornerRadius = Shape.CornerMedium,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Palette.ArtPlaceholder),
                Child = image,
            };

            static async Task ShowCoverAsync(Image image, Game game)
            {
                try
                {
                    if (await LibraryFeed.CoverArtAsync(game) is { } path)
                        image.Source = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 360 };
                }
                catch (Exception ex) { DebugLogger.Log($"[Storage] cover for {game.Key}: {ex.Message}"); }
            }
        }
    }
}
