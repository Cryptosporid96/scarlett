using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.IO;
using System.Text.Json;
using Windows.Storage;

namespace Scarlett.Services
{
    /// <summary>Scarlett's own settings, kept in LocalState\scarlett-settings.json.</summary>
    public static class SettingsStore
    {
        private static readonly string PathOnDisk = Path.Combine(ApplicationData.Current.LocalFolder.Path, "scarlett-settings.json");
        private static ScarlettSettingsData? _data;

        public static event Action? Changed;

        public static ScarlettSettingsData Data
        {
            get
            {
                if (_data != null) return _data;
                bool hasSettings = File.Exists(PathOnDisk);
                try
                {
                    if (hasSettings)
                        _data = JsonSerializer.Deserialize(File.ReadAllText(PathOnDisk), ScarlettJsonContext.Default.ScarlettSettingsData);
                }
                catch (Exception ex) { DebugLogger.Log($"[Settings] read failed: {ex.Message}"); }
                _data ??= new ScarlettSettingsData();
                // Older settings without a clip preference still use the original default.
                if (!hasSettings) _data.QuickResumeClipsWhere = "off";
                MoveKeysToCredentialLocker(_data);
                if (DeviceProfile.UpgradeX20Selection(_data, AllyModel.Current)) Write(_data);
                // Back button shortcuts from an unreleased build become the secondary layer.
                _data.SecondaryPaddles ??= new();
                _data.SecondaryFunctions ??= new();
                if (SecondaryLayer.Migrate(_data.BackButtonShortcuts, _data.SecondaryPaddles, _data.SecondaryFunctions))
                {
                    _data.BackButtonShortcuts = null;
                    Write(_data);
                    DebugLogger.Log("[Settings] moved back button shortcuts to secondary functions");
                }
                // Button shortcuts from before the device buttons had maps applied everywhere: into both base maps.
                if (_data.PressShortcuts != null || _data.HoldShortcuts != null)
                {
                    _data.DeviceButtons = DeviceButtons.Migrate(_data.PressShortcuts, _data.HoldShortcuts, _data.DeviceButtons);
                    _data.PressShortcuts = null;
                    _data.HoldShortcuts = null;
                    Write(_data);
                    DebugLogger.Log("[Settings] moved button shortcuts to the device buttons' maps");
                }
                // The highlight from before each theme kept its own colours: Scarlett Default's pick. The accent from then
                // is still the one accent pick, and stays as it is.
                _data.ThemeColors ??= new();
                if (Theming.ThemeColorPicks.MigrateHighlight(_data.ThemeColors, Layout.ThemeLoader.DefaultId, _data.HighlightColor))
                {
                    _data.HighlightColor = null;
                    Write(_data);
                    DebugLogger.Log("[Settings] moved the highlight to Scarlett Default's colours");
                }
                // Accents a build kept for each theme: the selected theme's (else Scarlett Default's) is the one accent
                // pick again. The theme store is opened only when a theme has one.
                string? accent = _data.AccentColor;
                if (Theming.ThemeColorPicks.MigrateAccent(_data.ThemeColors, () => Extensions.ActiveTheme.Store.SelectedId,
                    Layout.ThemeLoader.DefaultId, ref accent))
                {
                    _data.AccentColor = accent;
                    Write(_data);
                    DebugLogger.Log($"[Settings] the accent is one pick for every theme again: {accent}");
                }
                // Device button maps from before the Global map (and, on a Legion Go, before Legion L and R swapped slots),
                // or from before each map had its own secondary functions (the old ones are the Global map's now).
                if (_data.DeviceButtons is { Version: < DeviceButtons.CurrentVersion } oldMaps)
                {
                    bool legionGo = LegionModel.Current != null;
                    int from = oldMaps.Version;
                    _data.DeviceButtons = DeviceButtons.Upgrade(oldMaps, legionGo);
                    Write(_data);
                    DebugLogger.Log($"[Settings] device button maps upgraded from version {from}: read as Global, In games and per game, "
                        + $"secondary functions in the Global map{(legionGo && from < 1 ? ", Legion L and R swapped" : "")}");
                }
                return _data;
            }
        }

        // The UI thread's queue (MainWindow, at start). Until then everything runs on the UI thread.
        private static Microsoft.UI.Dispatching.DispatcherQueue? _ui;

        /// <summary>
        /// From MainWindow as it starts: <see cref="Changed"/> is raised on this queue's thread from then on, whichever
        /// thread saved. Its listeners are menus and pages among others, which may only be touched there, and some saves
        /// come from workers (a game preset's switch, a power plan switch, the Command Center widget's commands).
        /// </summary>
        public static void UseDispatcher(Microsoft.UI.Dispatching.DispatcherQueue ui) => _ui = ui;

        public static void Save()
        {
            Write(Data);
            var ui = _ui;
            if (ui == null || ui.HasThreadAccess) Changed?.Invoke();
            // Off the UI thread: the file is written now, the listeners hear of it on their own thread. Nothing when the
            // queue is gone (Scarlett is closing).
            else ui.TryEnqueue(() => Changed?.Invoke());
        }

        // One save at a time: game presets save from their own worker while the UI thread may save too, and two writes of
        // the file at once would fail one of them.
        private static readonly object WriteGate = new();

        private static void Write(ScarlettSettingsData data)
        {
            lock (WriteGate)
            {
                try { File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(data, ScarlettJsonContext.Default.ScarlettSettingsData)); }
                catch (Exception ex) { DebugLogger.Log($"[Settings] save failed: {ex.Message}"); }
            }
        }

        /// <summary>Older versions saved API keys in the settings file; move them to the Credential Locker once.</summary>
        private static void MoveKeysToCredentialLocker(ScarlettSettingsData d)
        {
            if (d.LegacySteamGridDbApiKey == null && d.LegacyIsThereAnyDealKey == null) return;
            // A key leaves the file only once the Credential Locker holds it, so a failure never loses it.
            if (Move(d.LegacySteamGridDbApiKey, "SteamGridDB")) d.LegacySteamGridDbApiKey = null;
            if (Move(d.LegacyIsThereAnyDealKey, "IsThereAnyDeal")) d.LegacyIsThereAnyDealKey = null;
            Write(d);
            DebugLogger.Log("[Settings] moved API keys to the Credential Locker");

            static bool Move(string? legacy, string name) =>
                Clean(legacy) is not { } key || SecretStore.Get(name) != null || SecretStore.Set(name, key);
        }

        public static string? Clean(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }
}
