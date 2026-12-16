using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// ≡ Options for a game, and what its rows open: its Game preset, artwork, details, launch options, name, hiding it,
    /// its achievements and uninstalling it; with the newest unlocks across every game, refreshing a game's art and the
    /// offer to fix Xbox tile art. Its rows are the built-in <c>game.action</c> contributions, which it registers. They are
    /// panels on the shell's panel stack, reached through <see cref="IShellHost"/> with the rest of the shell (launching);
    /// text is typed on <see cref="TextEntry"/>, Change program picks with <see cref="AddGamePanels"/>, and the power
    /// preset hands performance to Scarlett with <see cref="ControlSwitchFlow"/>. Settings → Storage uninstalls through it too.
    /// </summary>
    internal sealed partial class GameOptionsPanels
    {
        private readonly IShellHost _host;

        /// <summary>Where the rows of ≡ Options are registered and looked up.</summary>
        private readonly ContributionRegistry _contributions;

        /// <summary>Settings, built again after an uninstall while it is open.</summary>
        private readonly SettingsSurface _settings;

        /// <summary>The game page: the game ≡ Options is for while it is open, and what follows a rename or new details.</summary>
        private readonly GamePageSurface _gamePage;

        /// <summary>Home: its hero art and line follow a rename, hiding, new art or a changed Game preset.</summary>
        private readonly HomeSurface _homeSurface;

        /// <summary>The library as titles: every copy of a game is renamed or hidden together.</summary>
        private readonly LibraryFeed _libraryFeed;

        /// <summary>The loading screen: Play on ≡ Options for the game page's game, and the Xbox art offer waits while a game starts.</summary>
        private readonly LaunchSurface _launch;

        /// <summary>The welcome tour: the Xbox art offer waits while it runs.</summary>
        private readonly WelcomeTourSurface _tour;

        /// <summary>The page launch options and a game's own description are typed on.</summary>
        private readonly TextEntry _textEntry;

        /// <summary>Adding games: Change program picks the program the same way.</summary>
        private readonly AddGamePanels _addGame;

        /// <summary>The control switch: the Game preset offers to hand performance to Scarlett while a control app has it.</summary>
        private readonly ControlSwitchFlow _controlSwitch;

        public GameOptionsPanels(IShellHost host, ContributionRegistry contributions, SettingsSurface settings, GamePageSurface gamePage,
            HomeSurface homeSurface, LibraryFeed libraryFeed, LaunchSurface launch, WelcomeTourSurface tour, TextEntry textEntry,
            AddGamePanels addGame, ControlSwitchFlow controlSwitch)
        {
            _host = host;
            _contributions = contributions;
            _settings = settings;
            _gamePage = gamePage;
            _homeSurface = homeSurface;
            _libraryFeed = libraryFeed;
            _launch = launch;
            _tour = tour;
            _textEntry = textEntry;
            _addGame = addGame;
            _controlSwitch = controlSwitch;
            // The game page's Performance strip and Home's Game preset button open the editor here; an edit made in it
            // redraws the strip. The three live as long as the shell, so nothing is taken off.
            gamePage.GamePresetRequested += OpenGamePreset;
            homeSurface.GamePresetRequested += g => OpenGamePreset(g);
            GamePresetEdited += gamePage.GamePresetEdited;
            // ≡ Options' panel is built ahead while Scarlett is idle after start (Warm), and again after its look changed.
            _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            _host.Lifetime.On(() => Scarlett.Theming.Palette.Changed += OptionsLookChanged, () => Scarlett.Theming.Palette.Changed -= OptionsLookChanged, "Palette.Changed");
            _host.Lifetime.On(() => PadFace.Changed += OptionsLookChanged, () => PadFace.Changed -= OptionsLookChanged, "PadFace.Changed");
            _host.WarmSoon(this);
        }

        /// <summary>
        /// ≡ Options for the game the game page shows, or else the one the tab has picked: the rows that apply to it
        /// (game.action, <see cref="RegisterGameActions"/>), in their order, then its details.
        /// </summary>
        internal void OpenOptions()
        {
            // The developer frame probe's laps (panel:options:*): the press, and its parts.
            long pressAt = FrameProbe.Stamp(), lap = pressAt;
            if (OptionsTarget() is not { } found) return; // nothing selected (e.g. the "Full library" tile): ≡ is game-only
            var (target, title) = found;
            var rows = OptionsRows(target);
            lap = OptionsLap("panel:options:rows", lap);
            // The panel last built (or built ahead) when its rows would come out the same; otherwise a new one.
            var p = ReusableOptionsPanel(rows, title);
            if (p != null) lap = OptionsLap("panel:options:reused", lap);
            else
            {
                p = NewOptionsPanel(rows, title);
                lap = OptionsLap("panel:options:panel", lap);
            }
            _host.OpenPanel(p);
            OptionsLap("panel:options:open", lap);
            FrameProbe.AddWorkSince("panel:options", pressAt);
        }

        /// <summary>
        /// What ≡ Options is for now, and its title: the game the game page shows, or else the one the tab has picked (a game
        /// of the library or of a store); null when that is nothing.
        /// </summary>
        private (GameActionTarget Target, string Title)? OptionsTarget()
        {
            object? focused = (object?)_gamePage.LaunchGame ?? _gamePage.VersionItem ?? _gamePage.Product?.Cheapest?.Item
                ?? (_host.ShowingTab as IOptionsSurface)?.OptionsItem;
            if (focused is Game g) return (new(g, null, null, null), g.Name);
            if (focused is StoreItem s) return (new(null, s, InstalledFor(s), DownloadManager.Find(s)), s.Title);
            return null;
        }

        /// <summary>≡ Options' rows for <paramref name="target"/>: the ones that apply to it (game.action), in their order, then its details.</summary>
        private List<PadRow> OptionsRows(GameActionTarget target)
        {
            var rows = _contributions.Visible(ShellContributions.GameActions, target).Select(action => action.Value.Row(target)).ToList();
            rows.AddRange(OptionsDetails(target));
            return rows;
        }

        /// <summary>A new panel for ≡ Options with <paramref name="rows"/>, kept to be shown again (<see cref="ReusableOptionsPanel"/>).</summary>
        private PadPanel NewOptionsPanel(List<PadRow> rows, string title)
        {
            int epoch = System.Threading.Volatile.Read(ref _optionsEpoch);
            var p = new PadPanel(PanelSide.Right, L10n.Get("Options"), title);
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Close")));
            KeepOptionsPanel(p, epoch);
            return p;
        }

        private static long OptionsLap(string name, long since)
        {
            FrameProbe.AddWorkSince(name, since);
            return FrameProbe.Stamp();
        }

        /// <summary>The library's copy of a store game, when it is installed.</summary>
        internal static Game? InstalledFor(StoreItem s) => LibraryService.Games.FirstOrDefault(g =>
            (s.Source == GameSource.Xbox && g.StoreId != null && g.StoreId.Equals(s.Id, StringComparison.OrdinalIgnoreCase)) ||
            (s.Source != GameSource.Xbox && g.Source == s.Source && g.SourceId == s.Id));

        /// <summary>
        /// The built-in rows of ≡ Options (game.action), top to bottom a hundred apart, so a plugin's can go between two: a
        /// library game's, then a store game's. Each shows only where it applies. Called once by the shell's constructor.
        /// </summary>
        internal void RegisterGameActions()
        {
            // A game of the library.
            AddGameAction("play", 0, null, g => new PadRow { Label = g.IsApp ? L10n.Get("Open") : L10n.Get("Play"), Glyph = "\uE768", Invoke = () => { _host.CloseAllPanels(); if (_gamePage.LaunchGame == g) _launch.Launch(); else _gamePage.OpenGame(g); } });
            // The game's preset (power, frame rate, display, graphics): its editor. Still "power" by id, the row it replaced,
            // so plugins placed around it stay where they were. On a PC without power control it holds the display mode
            // and the frame rate limit.
            AddGameAction("power", 100, g => !g.IsApp, g => new PadRow
            {
                Label = L10n.Get("GamePreset"),
                Detail = L10n.Format("GamePresetRowDetail0", g.Name),
                Glyph = "\uEC4A",
                Value = () => GamePresetText.RowValue(g),
                Invoke = () => OpenGamePreset(g),
            });
            // Desktop controls in place of the game's own controls: for a browser added to the Games tab, so Quick Resume can
            // switch to it. Apps have them on already (and off from the layout card).
            AddGameAction("desktopControls", 200, g => !g.IsApp, ControllerPages.DesktopInGameRow);
            // Apps get no game art.
            AddGameAction("artwork", 300, null, g => new PadRow { Label = L10n.Get("ChangeArtwork"), Detail = L10n.Get("PickCoverTileBannerOrLogo"), Glyph = "", Invoke = () => OpenArtMenu(g) });
            AddGameAction("details", 350, g => !g.IsApp, g => new PadRow { Label = L10n.Get("GameDetails"), Detail = L10n.Get("GameDetailsDescription"), Glyph = "\uE946", Invoke = () => OpenDetailsMenu(g) });
            AddGameAction("launchOptions", 400, g => GameLaunchOptions.Supports(g) || GameLaunchOptions.Get(g) != null, g => new PadRow
            {
                Label = L10n.Get("LaunchOptions"),
                Detail = L10n.Get("LaunchOptionsDescription"),
                Glyph = "",
                Value = () => GameLaunchOptions.Get(g) ?? L10n.Get("UseDefault"),
                Invoke = () => EditLaunchOptions(g),
            });
            AddGameAction("steamAccount", 450, SteamAccountSwitch.Applies, g => new PadRow
            {
                Label = L10n.Get("SteamAccount"),
                Detail = L10n.Get("SteamAccountGameDescription"),
                Glyph = "\uE77B",
                Value = () => SteamAccountName(g),
                Invoke = () => OpenSteamAccount(g),
            });
            AddGameAction("rename", 500, null, g => new PadRow
            {
                Label = L10n.Get("Rename"),
                Detail = GameNames.IsRenamed(g) ? L10n.Format("StoreName0", g.StoreName ?? g.Name) : L10n.Get("ChooseTheNameScarlettShows"),
                Glyph = "",
                Invoke = () => OpenRename(g),
            });
            // One added by hand starts whatever was picked for it; picking again keeps the entry (name, art, play time).
            AddGameAction("changeProgram", 550, g => g.Source == GameSource.Manual, g => new PadRow
            {
                Label = L10n.Get("ChangeProgram"),
                Detail = g.LaunchKind == LaunchKind.Exe ? g.LaunchTarget : L10n.Get("ChangeProgramDescription"),
                Glyph = "\uE8E5",
                Invoke = () => { _host.CloseAllPanels(); _addGame.OpenAddPicker(g.IsApp, g); },
            });
            AddGameAction("hide", 600, null, g =>
            {
                bool isHidden = LibraryService.IsHidden(g);
                return new PadRow
                {
                    Label = isHidden ? L10n.Get("ShowInLibrary") : L10n.Get("Hide"),
                    Detail = isHidden ? L10n.Get("BackOnHomeAndInTheLibrary") : L10n.Get("HidesItFromHomeAndTheLibrary"),
                    Glyph = isHidden ? "" : "",
                    Invoke = () => SetHidden(g, !isHidden),
                };
            });
            AddGameAction("achievements", 700, g => !g.IsApp && PlayStats.AchievementSummary(g) != null, g =>
            {
                var earned = PlayStats.AchievementSummary(g)!.Value;
                return new PadRow { Label = L10n.Get("Achievements"), Detail = L10n.Format("AchievementsSummary", earned.Unlocked, earned.Total), Glyph = "", Invoke = () => OpenAchievements(g) };
            });
            AddGameAction("refreshArtwork", 800, null, g => new PadRow { Label = L10n.Get("RefreshArtwork"), Detail = L10n.Get("FetchArtAgainYourPicksAreKept"), Glyph = "", Invoke = () => { _host.CloseAllPanels(); RefreshArt(g); } });
            AddGameAction("installFolder", 900, g => g.InstallDir != null && Directory.Exists(g.InstallDir), g => new PadRow { Label = L10n.Get("ShowInstallFolder"), Detail = g.InstallDir, Glyph = "\uE838", Invoke = () => { if (ThemePreview.Holds(PreviewGate.LeaveScarlett)) return; _host.CloseAllPanels(); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{g.InstallDir}\"") { UseShellExecute = true }); } });
            AddGameAction("remove", 1000, g => g.Source is GameSource.Manual or GameSource.Emulated, g => new PadRow { Label = L10n.Get("RemoveFromLibrary"), Glyph = "\uE74D", Invoke = () => _host.Confirm(PanelSide.Right, L10n.Format("Remove0", g.Name), L10n.Get("Remove"), () => { LibraryService.RemoveManual(g); _host.ShowToast(L10n.Format("Removed0", g.Name)); }) });
            AddGameAction("uninstall", 1100, Uninstaller.CanUninstall, g => new PadRow
            {
                Label = L10n.Get("Uninstall"),
                Detail = L10n.Get("DeletesTheGameFromThisDevice"),
                Glyph = "",
                Invoke = () => _host.Confirm(PanelSide.Right, L10n.Format("Uninstall0", g.Name), L10n.Get("Uninstall"), () => UninstallGame(g)),
            });

            // A game of a store: play the copy installed, follow its download, or get it.
            AddStoreAction("playInstalled", 0, t => t.Installed != null, t => new PadRow { Label = L10n.Get("Play"), Glyph = "", Invoke = () => { _host.CloseAllPanels(); _gamePage.OpenGame(t.Installed!); } });
            AddStoreAction("downloadStatus", 100, t => t.Installed == null && t.Job is { Active: true }, t => new PadRow { Label = L10n.Get("Status"), Value = () => t.Job!.Status });
            AddStoreAction("pauseDownload", 200, t => t.Installed == null && t.Job is { Active: true, CanPause: true }, t =>
            {
                var job = t.Job!;
                return new PadRow
                {
                    Label = L10n.Get(job.State == DownloadState.Paused ? "ResumeDownload" : "PauseDownload"),
                    Glyph = job.State == DownloadState.Paused ? "" : "",
                    Invoke = () =>
                    {
                        if (ThemePreview.Holds(PreviewGate.Install)) return;
                        if (job.State == DownloadState.Paused) DownloadManager.Resume(job); else DownloadManager.Pause(job);
                        _host.CloseAllPanels();
                    },
                };
            });
            AddStoreAction("cancelDownload", 300, t => t.Installed == null && t.Job is { Active: true }, t => new PadRow { Label = L10n.Get("CancelDownload"), Glyph = "", Invoke = () => _host.Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", t.Item!.Title), L10n.Get("CancelDownload"), () => DownloadManager.Cancel(t.Job!)) });
            AddStoreAction("install", 400, t => t.Installed == null && t.Job is not { Active: true }, t => new PadRow { Label = L10n.Get("DownloadAndInstall"), Detail = L10n.Get("InstallsHereInScarlett"), Glyph = "", Invoke = () => { _host.CloseAllPanels(); _ = _host.GetStoreItemAsync(t.Item!); } });
        }

        /// <summary>A row of ≡ Options for a game of the library, where <paramref name="applies"/> (always, when null).</summary>
        private void AddGameAction(string id, int order, Func<Game, bool>? applies, Func<Game, PadRow> row) =>
            _contributions.Add(ShellContributions.GameActions, id, new GameAction(t => row(t.Game!)), order,
                t => t.Game is { } g && (applies == null || applies(g)));

        /// <summary>A row of ≡ Options for a game of a store, where <paramref name="applies"/>.</summary>
        private void AddStoreAction(string id, int order, Func<GameActionTarget, bool> applies, Func<GameActionTarget, PadRow> row) =>
            _contributions.Add(ShellContributions.GameActions, id, new GameAction(row), order, t => t.Item != null && applies(t));

        /// <summary>≡ Options' Details, under its rows: where the game is from and, for a library game, when and how long it was played.</summary>
        private static IEnumerable<PadRow> OptionsDetails(GameActionTarget target)
        {
            yield return PadRow.Section(L10n.Get("Details"));
            if (target.Game is { } g)
            {
                yield return new PadRow { Label = L10n.Get("Source"), Value = () => L10n.SourceLabel(g), Enabled = true };
                if (g.Source == GameSource.Emulated)
                {
                    yield return new PadRow { Label = L10n.Get("Platform"), Value = () => EmuPlatforms.Get(g.Platform).Name };
                    yield return new PadRow { Label = L10n.Get("Emulator"), Value = () => EmulatedLibrary.Describe(g), Detail = g.SourceId, PreviewDetail = g.SourceId };
                }
                yield return new PadRow { Label = L10n.Get("LastPlayed"), Value = () => g.LastPlayed > 0 ? RelativeTime.Ago(g.LastPlayed) : L10n.Get("Never") };
                if (!g.IsApp) yield return new PadRow { Label = L10n.Get("TimePlayed"), Value = () => PlayStats.Describe(g) ?? L10n.Get("NoneRecorded") };
            }
            else if (target.Item is { } s)
                yield return new PadRow { Label = L10n.Get("Store"), Value = () => s.Source == GameSource.Xbox ? "Xbox / Game Pass" : s.Source.ToString() };
        }
    }
}
