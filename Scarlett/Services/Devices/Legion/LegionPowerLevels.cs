using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The power levels on a Legion Go, experimental (rules: <see cref="LegionPowerLevelRules"/>): Silent, Performance and
    /// Turbo take the sustained watts the firmware gives Lenovo's own Quiet, Balanced and Performance modes by default,
    /// or the ROG Ally's 13 / 17 / 25 W; each level can be set apart in Settings → Performance. Every level runs in
    /// Lenovo's Custom mode at exactly its watts (LegionPower). Kept in ScarlettSettingsData.PowerLevelPreset and
    /// PowerLevelWatts. UI thread.
    /// </summary>
    internal sealed class LegionPowerLevels : IPowerLevels
    {
        private readonly LegionModel _model;

        internal LegionPowerLevels(LegionModel model) => _model = model;

        private static string SavedPreset => LegionPowerLevelRules.PresetOf(SettingsStore.Data.PowerLevelPreset);
        private static IReadOnlyDictionary<string, int> SavedWatts => SettingsStore.Data.PowerLevelWatts ?? new Dictionary<string, int>();

        /// <summary>Lenovo's own watts for Quiet, Balanced and Performance: the firmware's once LegionPower read them, this model's table until then.</summary>
        private int[] Firmware => Array.ConvertAll(PowerService.Backend is LegionPower power ? power.Presets : _model.Presets, preset => preset.Watts);

        /// <summary>
        /// The levels' range on this device: Scarlett's, narrowed by the firmware's once read. The levels never go below
        /// <see cref="LegionModel.MinWatts"/>, even where the firmware lets a manual limit go lower (a Legion Go 2's can).
        /// </summary>
        private (int Min, int Max) Limits => PowerService.Backend is LegionPower { LimitRange: var (min, max) }
            ? (Math.Max(LegionModel.MinWatts, min), max) : (LegionModel.MinWatts, _model.MaxWatts);

        private int[] All()
        {
            var (min, max) = Limits;
            return LegionPowerLevelRules.Watts(SavedPreset, SavedWatts, Firmware, min, max);
        }

        public string[] Presets => LegionPowerLevelRules.Presets;
        public string Preset => SavedPreset;
        public string PresetKey(string preset) => preset == LegionPowerLevelRules.Asus ? "PowerLevelsAsus" : "PowerLevelsLenovo";
        public string DescriptionKey => _model.IsExperimental ? "LegionPowerLevelsDescription" : "LegionPowerLevelsSupportedDescription";

        public int? Watts(string level)
        {
            int i = LegionPowerLevelRules.IndexOf(level);
            return i < 0 ? null : All()[i];
        }

        public (int Min, int Max) Range(string level)
        {
            var (min, max) = Limits;
            return LegionPowerLevelRules.Range(level, All(), min, max);
        }

        public bool Changed
        {
            get
            {
                var (min, max) = Limits;
                return LegionPowerLevelRules.Changed(SavedPreset, SavedWatts, Firmware, min, max);
            }
        }

        public void SetPreset(string preset)
        {
            var d = SettingsStore.Data;
            string chosen = LegionPowerLevelRules.PresetOf(preset);
            if (chosen == SavedPreset && SavedWatts.Count == 0) return;
            d.PowerLevelPreset = chosen;
            d.PowerLevelWatts = new();
            SettingsStore.Save();
            DebugLogger.Log($"[Legion] power levels → {chosen}: {Describe()} (experimental)");
            PowerService.Reapply();
        }

        public IReadOnlyList<int> PresetWatts(string preset)
        {
            var (min, max) = Limits;
            return LegionPowerLevelRules.Watts(preset, null, Firmware, min, max);
        }

        public void SetWatts(string level, int watts)
        {
            if (Watts(level) is not int now) return;
            var (low, high) = Range(level);
            watts = Math.Clamp(watts, low, high);
            if (watts == now) return;
            SettingsStore.Data.PowerLevelWatts = LegionPowerLevelRules.WithLevel(SavedWatts, level, watts, SavedPreset, Firmware);
            SettingsStore.Save();
            DebugLogger.Log($"[Legion] level {Name(level)} set to {watts} W: {Describe()}{(Changed ? $" ({SavedPreset}, changed)" : $" ({SavedPreset})")}");
            PowerService.Reapply();
        }

        public void Reset()
        {
            if (SavedWatts.Count == 0) return;
            SettingsStore.Data.PowerLevelWatts = new();
            SettingsStore.Save();
            DebugLogger.Log($"[Legion] power levels back to {SavedPreset}: {Describe()}");
            PowerService.Reapply();
        }

        /// <summary>The power button takes its colour from the level: it stays in force over Home with games frozen.</summary>
        public bool HoldsOverHome => true;

        /// <summary>Every level runs in Custom at its watts: nothing to say under a level's row.</summary>
        public string? LevelNoteKey(string level) => null;

        /// <summary>A level's name for the log: "Silent", "Performance", "Turbo".</summary>
        internal static string Name(string? level) => level switch
        {
            LegionPowerLevelRules.Silent => "Silent",
            LegionPowerLevelRules.Performance => "Performance",
            LegionPowerLevelRules.Turbo => "Turbo",
            _ => level ?? "none",
        };

        private string Describe()
        {
            var watts = All();
            return $"Silent {watts[0]} W, Performance {watts[1]} W, Turbo {watts[2]} W";
        }
    }
}
