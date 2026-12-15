using Microsoft.Win32;
using Scarlett.Models;
using System;
using System.Diagnostics;
using System.IO;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// GOG Galaxy: the client that starts GOG games, syncs their cloud saves and checks their updates first. Scarlett
    /// starts games through it when the player turned that on (<see cref="ScarlettSettingsData.LaunchGogViaGalaxy"/>);
    /// without Galaxy installed, a game starts through its own program, as it always did.
    /// </summary>
    internal static class GogGalaxy
    {
        /// <summary>Where Inno Setup (Galaxy's installer) writes its uninstall entries, in both registry views.</summary>
        private static readonly (RegistryHive Hive, string Path)[] UninstallHives =
        {
            (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        };

        /// <summary>
        /// GalaxyClient.exe's full path, or null when Galaxy isn't installed (or Windows wouldn't say where it is):
        /// Galaxy's own uninstall entry gives the install folder, GOG's registry key the client's file name.
        /// </summary>
        internal static string? ClientPath()
        {
            string client = ClientName();
            foreach (var (hive, path) in UninstallHives)
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                    using var uninstall = root.OpenSubKey(path);
                    if (uninstall == null) continue;
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using var entry = uninstall.OpenSubKey(name);
                        if (entry?.GetValue("DisplayName") is not string display || !IsGalaxy(display)) continue;
                        if (entry.GetValue("InstallLocation") is not string { Length: > 0 } location) continue;
                        string exe = Path.Combine(location, client);
                        if (File.Exists(exe)) return exe;
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[GOG] Galaxy lookup failed: {ex.Message}"); }
            }
            return null;
        }

        /// <summary>
        /// Whether a game starts through Galaxy now: the player turned it on and Galaxy is installed
        /// (<paramref name="clientPath"/>), and the game is a GOG title Scarlett can start by its id. A game with
        /// launch arguments of its own (from GOG's registry) starts through its program instead: Galaxy can't pass
        /// those on. Arguments entered in Scarlett (Game options) are dropped for that launch — Galaxy can't pass
        /// those on either; the caller logs that.
        /// </summary>
        internal static bool Launches(Game game, string? clientPath) =>
            game.Source == GameSource.Gog && game.LaunchKind == LaunchKind.Exe
            && clientPath != null && game.SourceId.Length > 0 && string.IsNullOrEmpty(game.LaunchArgs);

        /// <summary>
        /// The arguments that start a game in Galaxy: its id, and its install folder — trimmed of a trailing
        /// backslash, so the quote after it doesn't escape — so Galaxy picks the right install and syncs its
        /// cloud saves.
        /// </summary>
        internal static string RunGameArguments(string gameId, string? installDir)
        {
            string args = $"/command=runGame /gameId={gameId}";
            return installDir is { Length: > 0 } dir ? args + $" /path=\"{dir.TrimEnd('\\')}\"" : args;
        }

        /// <summary>Opens Galaxy itself (Store setup); false when Windows wouldn't start it.</summary>
        internal static bool Open(string clientPath)
        {
            try
            {
                Process.Start(new ProcessStartInfo(clientPath) { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[GOG] Galaxy didn't start: {ex.Message}");
                return false;
            }
        }

        /// <summary>True for the display name of Galaxy's own uninstall entry ("GOG GALAXY").</summary>
        internal static bool IsGalaxy(string? displayName) =>
            displayName?.Trim().Equals("GOG GALAXY", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>The client's file name, from GOG's own registry key; "GalaxyClient.exe" unless it says otherwise.</summary>
        private static string ClientName()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\GalaxyClient");
                if (key?.GetValue("clientExecutable") is string name && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileName(name);
            }
            catch { /* GOG's key is a nicety: the default name is the one Galaxy has always used. */ }
            return "GalaxyClient.exe";
        }
    }
}