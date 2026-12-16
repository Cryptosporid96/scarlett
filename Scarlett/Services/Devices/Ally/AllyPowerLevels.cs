using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The power levels on an Ally whose ASUS modes aren't Scarlett's fixed 13 / 17 / 25 W (<see cref="AllyModel.HasOwnLevels"/>:
    /// the original Ally's 10 / 15 / 25 W). One preset, ASUS's own watts for this model; each level can be set apart in
    /// Settings → Performance (rules: <see cref="PowerLevelRules"/>). Through LevelWatts the in-game menu, the widget and
    /// the profiles set to a level follow these watts; the first start with them keeps the levels already chosen, so a
    /// profile on Silent goes from 13 W to 10 W and one in Manual stays as it is (PowerService.MigrateLevels). The limit
    /// is written as any other (AllyPower). Kept in ScarlettSettingsData.PowerLevelWatts. UI thread.
    /// </summary>
    internal sealed class AllyPowerLevels : IPowerLevels
    {
        internal const string Asus = "asus";
        private static readonly string[] OnlyPreset = { Asus };

        private readonly AllyModel _model;

        internal AllyPowerLevels(AllyModel model) => _model = model;

        private int[] Own => new[] { _model.SilentWatts, _model.PerformanceWatts, _model.TurboWatts };
        private static IReadOnlyDictionary<string, int> SavedWatts => SettingsStore.Data.PowerLevelWatts ?? new Dictionary<string, int>();
        private int[] All() => PowerLevelRules.Watts(Own, SavedWatts, _model.MinWatts, _model.MaxWatts);

        public string[] Presets => OnlyPreset;
        public string Preset => Asus;
        public string PresetKey(string preset) => "PowerLevelsAsus";
        public string DescriptionKey => "AllyPowerLevelsDescription";

        public int? Watts(string level)
        {
            int i = PowerLevelRules.IndexOf(level);
            return i < 0 ? null : All()[i];
        }

        public (int Min, int Max) Range(string level) => PowerLevelRules.Range(level, All(), _model.MinWatts, _model.MaxWatts);

        public bool Changed => PowerLevelRules.Changed(Own, SavedWatts, _model.MinWatts, _model.MaxWatts);

        /// <summary>The only preset, chosen again: every level back to it.</summary>
        public void SetPreset(string preset) => Reset();

        public IReadOnlyList<int> PresetWatts(string preset) => PowerLevelRules.Watts(Own, null, _model.MinWatts, _model.MaxWatts);

        public void SetWatts(string level, int watts)
        {
            if (Watts(level) is not int now) return;
            var (low, high) = Range(level);
            watts = Math.Clamp(watts, low, high);
            if (watts == now) return;
            SettingsStore.Data.PowerLevelWatts = PowerLevelRules.WithLevel(SavedWatts, level, watts, Own);
            SettingsStore.Save();
            DebugLogger.Log($"[Power] level {level} set to {watts} W: {Describe()}{(Changed ? " (changed)" : "")}");
            PowerService.Reapply();
        }

        public void Reset()
        {
            if (SavedWatts.Count == 0) return;
            SettingsStore.Data.PowerLevelWatts = new();
            SettingsStore.Save();
            DebugLogger.Log($"[Power] power levels back to ASUS's for the {_model.Name}: {Describe()}");
            PowerService.Reapply();
        }

        /// <summary>A level is written as its watts, like any limit: nothing to say under its row.</summary>
        public string? LevelNoteKey(string level) => null;

        private string Describe()
        {
            var watts = All();
            return $"Silent {watts[0]} W, Performance {watts[1]} W, Turbo {watts[2]} W";
        }
    }
}
