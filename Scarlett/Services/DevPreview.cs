using Scarlett.Services.Power;
using System;
using System.IO;

namespace Scarlett.Services
{
    /// <summary>
    /// Development only: look at Scarlett as it appears on a handheld, on a PC that isn't one. A file named
    /// dev-device in the app's LocalState folder makes Scarlett detect that model. It holds an ROG Ally's board code
    /// ("RC71L", "RC72L", "RC73X"…) or Lenovo's product id for a Legion Go ("83E1", "83N0", "83L3"…). Nothing is sent
    /// to the hardware and the maker's software is left alone: power control only logs what it would do. F1 and F2
    /// stand in for the Library and Command Center buttons (Legion R and Legion L).
    /// </summary>
    internal static class DevPreview
    {
        /// <summary>A dev preview (a previewed device or the demo home) is running on a desktop PC: skip the Xbox mode checks.</summary>
        internal static bool Active => LegionModel.PreviewProduct != null || AllyModel.PreviewBoard != null || FrozenHome;

        /// <summary>
        /// Development only, for demo recordings: a file named dev-demo-home in LocalState keeps Home exactly as the
        /// copied library.json and Quick Resume entries describe it. The stores aren't re-scanned and suspended games
        /// whose processes don't exist on this PC stay in Quick Resume. Also lets dev-sleep-screen be dropped in at any
        /// time (see SleepCoordinator.DevPreview). Stays on until the file is deleted. The file may hold a size such as
        /// "2560x1440": Scarlett and its sleep screens then fill that area at the top left instead of the whole display,
        /// to record another device's layout on a PC whose display has a different shape.
        /// </summary>
        internal static bool FrozenHome { get; private set; }

        /// <summary>The demo area from dev-demo-home, or null for the whole display.</summary>
        internal static Windows.Graphics.RectInt32? DemoBounds { get; private set; }

        /// <summary>
        /// Development only: a file named dev-update-screen in LocalState shows the "Scarlett updated" screen (UpdatePage)
        /// at every start, with the Unreleased notes and the steps an update from that version would offer, whatever the
        /// device: those that came after it, never the setup-only ones, and the Discord invitation unless it was turned off
        /// (UpdateFlow.Offered, SeenBy). Finishing it doesn't mark the update as seen, but the answers given are applied
        /// like any setting (on an Ally, "Turn on" turns Enhanced sleep on), except the invitation's "Don't ask again". The
        /// file may hold the version to show it as updated from ("0.1.8"); empty means 0.1.9. Null when the file isn't there.
        /// </summary>
        internal static string? UpdateScreenFrom { get; private set; }

        /// <summary>
        /// Development only, Debug builds: a file named dev-theme in LocalState names a bundled theme package to apply at
        /// start ("scarlett.blades"; empty or "scarlett.default" for Scarlett Default). While the file exists F9
        /// switches between Scarlett Default and that package (or Blades when the file names Scarlett Default), and writing another name into the file applies that one (<see cref="ThemeFileChanged"/>). Only Home is drawn from the package (docs/layout-renderer.md, "The
        /// proof"). Null when the file isn't there or this isn't a Debug build.
        /// </summary>
        internal static string? Theme { get; private set; }

        /// <summary>The dev-theme file exists, so the theme can be switched while Scarlett runs.</summary>
        internal static bool ThemeSwitching => Theme != null;

        /// <summary>Told when the dev-theme file names another package (on a thread pool thread, once per change of its content).</summary>
        internal static Action<string>? ThemeFileChanged { get; set; }

#if DEBUG
        /// <summary>
        /// Development only, Debug builds: a file named dev-network in LocalState stands in for what Windows says of the
        /// network (QuickStatusStrip.NetworkNow), to look at the status icons without that network: "wifi", "ethernet",
        /// "other" or "offline", then optionally the Wi-Fi's bars (0 to 5) and "vpn", as in "wifi 2 vpn". Read at
        /// start. Null when the file isn't there.
        /// </summary>
        internal static (NetworkLink Link, int? Bars, bool Vpn)? Network { get; private set; }

        private static FileSystemWatcher? _themeWatcher;
#endif

        /// <summary>Called first thing at startup, before anything asks which device this is.</summary>
        internal static void Load()
        {
            LoadTheme();
#if DEBUG
            try
            {
                string network = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-network");
                if (File.Exists(network))
                {
                    var words = File.ReadAllText(network).Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var link = Array.IndexOf(words, "wifi") >= 0 ? NetworkLink.WiFi
                        : Array.IndexOf(words, "ethernet") >= 0 ? NetworkLink.Ethernet
                        : Array.IndexOf(words, "other") >= 0 ? NetworkLink.Other : NetworkLink.Offline;
                    int? bars = null;
                    foreach (string word in words)
                        if (int.TryParse(word, out int b)) bars = b;
                    Network = (link, bars, link != NetworkLink.Offline && Array.IndexOf(words, "vpn") >= 0);
                    DebugLogger.Log($"[Dev] network shown as {Network}, whatever Windows says");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Dev] network preview not loaded: {ex.Message}"); }
#endif
            try
            {
                string demo = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-demo-home");
                FrozenHome = File.Exists(demo);
                if (FrozenHome)
                {
                    var size = File.ReadAllText(demo).Trim().Split('x');
                    if (size.Length == 2 && int.TryParse(size[0], out int w) && int.TryParse(size[1], out int h) && w > 0 && h > 0)
                        DemoBounds = new Windows.Graphics.RectInt32(0, 0, w, h);
                    DebugLogger.Log($"[Dev] demo home: library and Quick Resume are frozen as stored, area {(DemoBounds is { } b ? $"{b.Width}x{b.Height}" : "full display")}");
                }
            }
            catch { }
            try
            {
                string update = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-update-screen");
                if (File.Exists(update))
                {
                    UpdateScreenFrom = File.ReadAllText(update).Trim();
                    DebugLogger.Log($"[Dev] update screen at every start, as updated from {(UpdateScreenFrom.Length > 0 ? UpdateScreenFrom : "0.1.9")}; not marked as seen when finished, but its answers are applied");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Dev] update screen preview not loaded: {ex.Message}"); }
            try
            {
                string file = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-device");
                if (!File.Exists(file)) return;
                string device = File.ReadAllText(file).Trim();
                if (device.Length == 0) return;
                if (device.StartsWith("RC7", StringComparison.OrdinalIgnoreCase)) AllyModel.PreviewBoard = device.ToUpperInvariant();
                else LegionModel.PreviewProduct = device;
                DebugLogger.Log($"[Dev] previewing device '{device}': hardware calls are logged, not made");
            }
            catch (Exception ex) { DebugLogger.Log($"[Dev] device preview not loaded: {ex.Message}"); }
        }

        /// <summary>Reads dev-theme and watches it for changes, in Debug builds only.</summary>
        private static void LoadTheme()
        {
#if DEBUG
            try
            {
                string folder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                string file = Path.Combine(folder, "dev-theme");
                if (!File.Exists(file)) return;
                Theme = File.ReadAllText(file).Trim();
                DebugLogger.Log($"[Dev] theme '{(Theme.Length > 0 ? Theme : "scarlett.default")}' at start; F9 switches, and the file is watched");
                // A file written from outside raises several events; only a change of what it names is passed on.
                _themeWatcher = new FileSystemWatcher(folder, "dev-theme") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
                _themeWatcher.Changed += (_, _) => ReadThemeFile(file);
                _themeWatcher.Created += (_, _) => ReadThemeFile(file);
                _themeWatcher.Renamed += (_, _) => ReadThemeFile(file);
                _themeWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { DebugLogger.Log($"[Dev] theme not loaded: {ex.Message}"); }
#endif
        }

#if DEBUG
        private static readonly object ThemeLock = new();

        private static void ReadThemeFile(string file)
        {
            string text;
            try { text = File.ReadAllText(file).Trim(); }
            catch (IOException) { return; } // still being written: the next event reads it
            catch (UnauthorizedAccessException) { return; }
            lock (ThemeLock)
            {
                if (text == Theme) return;
                Theme = text;
            }
            ThemeFileChanged?.Invoke(text);
        }
#endif
    }
}
