using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>Uninstalls games without opening their store app.</summary>
    public static class Uninstaller
    {
        public static bool CanUninstall(Game g) => !g.IsApp && g.Source is not (GameSource.Manual or GameSource.Emulated);

        public static async Task UninstallAsync(Game g)
        {
            DebugLogger.Log($"[Uninstall] {g.Key} ({g.Name})");
            switch (g.Source)
            {
                case GameSource.Steam: await SteamAsync(g); break;
                case GameSource.Epic: await EpicAsync(g); break;
                case GameSource.Xbox: await XboxAsync(g); break;
                case GameSource.Gog: await GogAsync(g); break;
                default: throw new InvalidOperationException(L10n.Get("ThisEntryCanOnlyBeRemovedFromTheLibrary"));
            }
            await LibraryService.ForceRefreshAsync();
        }

        /// <summary>Delete the game's files and manifest with Steam closed, then start Steam again silently.</summary>
        private static async Task SteamAsync(Game g)
        {
            if (SteamInstaller.RunningAppId() != 0) throw new InvalidOperationException(L10n.Get("CloseTheSteamGameYouRePlayingFirst"));
            var steam = GameSources.SteamPath() ?? throw new InvalidOperationException(L10n.Get("SteamIsnTInstalled"));
            var manifest = GameSources.SteamAppsFolders()
                .Select(d => Path.Combine(d, $"appmanifest_{g.SourceId}.acf"))
                .FirstOrDefault(File.Exists) ?? throw new InvalidOperationException(L10n.Get("SteamSRecordOfThisGameIsMissing"));

            bool steamWasRunning = Process.GetProcessesByName("steam").Length > 0;
            if (steamWasRunning)
            {
                Process.Start(new ProcessStartInfo(SteamInstaller.SteamExe(steam), "-shutdown") { UseShellExecute = false, CreateNoWindow = true });
                for (int i = 0; i < 60 && Process.GetProcessesByName("steam").Length > 0; i++) await Task.Delay(500);
            }
            await Task.Run(() =>
            {
                File.Delete(manifest);
                if (g.InstallDir != null && Directory.Exists(g.InstallDir)) Directory.Delete(g.InstallDir, recursive: true);
            });
            if (steamWasRunning) SteamInstaller.StartSteamSilently(steam);
        }

        private static async Task EpicAsync(Game g)
        {
            if (!File.Exists(Legendary.Exe) || !await Legendary.IsSignedInAsync())
                throw new InvalidOperationException(L10n.Get("SignInToEpicGamesInSettingsFirst"));
            await Legendary.RunAsync("-y egl-sync --one-shot"); // make sure Legendary knows games the Epic launcher installed
            // The new Epic launcher keeps its installs where egl-sync doesn't look, so Legendary never has those games,
            // and its uninstall then says "not installed" and exits with 0: Scarlett said the game was uninstalled while
            // every file stayed. Such a game is the launcher's to uninstall.
            if (!LegendaryInstallCheck.Knows(Legendary.ReadInstalledJson(), g.SourceId))
            {
                DebugLogger.Log($"[Uninstall] {g.Key}: Legendary doesn't have it (installed by the new Epic launcher?); not uninstalled");
                throw new InvalidOperationException(L10n.Get("UninstallItInTheEpicGamesLauncher"));
            }
            var (code, output) = await Legendary.RunAsync($"-y uninstall {g.SourceId}");
            if (code != 0) throw new InvalidOperationException(output.Trim().Split('\n')[^1].Trim());
            await Legendary.RunAsync("-y egl-sync --one-shot");
        }

        private static async Task XboxAsync(Game g)
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            var pkg = pm.FindPackagesForUser(string.Empty, g.SourceId).FirstOrDefault()
                      ?? throw new InvalidOperationException(L10n.Get("TheGameSPackageWasnTFound"));
            var result = await pm.RemovePackageAsync(pkg.Id.FullName);
            if (result.ExtendedErrorCode != null) throw new InvalidOperationException(result.ErrorText);
        }

        private static async Task GogAsync(Game g)
        {
            var uninstaller = g.InstallDir == null ? null : Directory.EnumerateFiles(g.InstallDir, "unins*.exe").FirstOrDefault();
            if (uninstaller == null) throw new InvalidOperationException(L10n.Get("GOGSUninstallerWasnTFound"));
            var p = Process.Start(new ProcessStartInfo(uninstaller, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
            if (p != null) await p.WaitForExitAsync();
        }
    }
}
