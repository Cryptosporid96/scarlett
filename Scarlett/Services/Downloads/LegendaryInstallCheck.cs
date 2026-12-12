using System;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Whether a finished `legendary install` really installed the game. Legendary can exit with 0 without installing
    /// anything (another legendary holds its install lock and it just prints a CRITICAL line), so the exit code alone
    /// isn't trusted: the game must also be in legendary's installed.json with a folder that exists. No WinUI here.
    /// </summary>
    internal static class LegendaryInstallCheck
    {
        public const string LockText = "Failed to acquire installed data lock";
        public const string LockMessage = "Another Epic download is already running";
        public const string NotInstalledMessage = "The Epic downloader stopped before the game was installed";

        /// <summary>Legendary refused because another legendary is installing, importing or moving a game.</summary>
        public static bool IsLockMessage(string? output) =>
            output != null && output.Contains(LockText, StringComparison.OrdinalIgnoreCase);

        /// <summary>The app is in installed.json with an install_path that exists.</summary>
        public static bool IsInstalled(string? installedJson, string appName, Func<string, bool> folderExists)
        {
            if (string.IsNullOrWhiteSpace(installedJson)) return false;
            try
            {
                using var doc = JsonDocument.Parse(installedJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                if (!doc.RootElement.TryGetProperty(appName, out var app) || app.ValueKind != JsonValueKind.Object) return false;
                return app.TryGetProperty("install_path", out var path) && path.ValueKind == JsonValueKind.String
                    && path.GetString() is { Length: > 0 } folder && folderExists(folder);
            }
            catch (JsonException) { return false; }
        }

        /// <summary>
        /// The app is in installed.json at all, whether or not its folder is still there: the one thing `legendary
        /// uninstall` can act on. For a game it doesn't have (one the new Epic launcher installed, which Legendary's
        /// egl-sync can't take over) it prints "not installed, cannot uninstall!" and exits with 0, as if it had worked.
        /// </summary>
        public static bool Knows(string? installedJson, string appName) => IsInstalled(installedJson, appName, _ => true);

        /// <summary>Null when the install worked; otherwise the short message the failed job shows.</summary>
        public static string? Failure(int code, string stdout, string stderr, string? installedJson, string appName, Func<string, bool> folderExists)
        {
            if (IsLockMessage(stderr) || IsLockMessage(stdout)) return LockMessage;
            if (DiskSpace(stdout, stderr) is string full) return full;
            if (code != 0) return LastLine(stderr) ?? LastLine(stdout) ?? $"Legendary exited with {code}";
            return IsInstalled(installedJson, appName, folderExists) ? null : NotInstalledMessage;
        }

        /// <summary>Legendary refused for lack of disk space: the clean message (with the figures it gave), else null.</summary>
        public static string? DiskSpace(string? stdout, string? stderr) => DownloadFailures.FromLegendary(stderr, stdout);

        private static string? LastLine(string text) =>
            text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
    }
}
