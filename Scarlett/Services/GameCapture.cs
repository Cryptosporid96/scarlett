using Microsoft.Win32;
using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Windows' own recorder (Game Bar's captures), which Quick access's Record tile starts and stops with its shortcut
    /// (CommandCenterBridge.RecordingAction: Win+Alt+R, for the window in front). It is part of Windows' Game Bar and stays
    /// when "Open Quick access instead of Game Bar" is on: that switch changes what Scarlett's buttons open, not Game
    /// Bar itself. It can be turned off in Windows, per user ("AppCaptureEnabled", the old Game DVR switch, which some
    /// tuning guides and tools still clear) or for the PC by policy ("AllowGameDVR"): the shortcut does nothing then, so
    /// the tile isn't offered. A Game Bar that has been uninstalled isn't told apart here.
    /// </summary>
    internal static class GameCapture
    {
        private const string UserKey = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
        private const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\GameDVR";

        /// <summary>Whether Windows' captures are on, as the registry has it now (two reads; asked when the card's tiles are built).</summary>
        public static bool Available => GameCaptureRules.Available(Read(Registry.CurrentUser, UserKey, "AppCaptureEnabled"),
            Read(Registry.LocalMachine, PolicyKey, "AllowGameDVR"));

        private static int? Read(RegistryKey root, string path, string name)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                return key?.GetValue(name) is int value ? value : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Capture] {name} can't be read: {ex.Message}");
                return null;
            }
        }
    }
}
