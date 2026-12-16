using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

// Pure: no settings, no firmware, so the tests can check every rule (Scarlett.Tests/LegionPowerLevelRulesTests.cs).
namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The power levels on a Legion Go: Silent, Performance and Turbo (the in-game menu's ids) take the sustained limit
    /// the firmware gives Lenovo's own Quiet, Balanced and Performance modes by default, or the ROG Ally's 13 / 17 / 25 W
    /// (the ASUS preset). Each level can be set apart from its preset. Every level runs in Lenovo's Custom mode with its
    /// watts as all three limits (LegionPower): Lenovo's own modes let the APU boost well past their sustained limit
    /// (Quiet: 7 W sustained, 15 W slow and 20 W fast boost on a Go 2), so "7 W" there wasn't 7 W.
    /// </summary>
    internal static class LegionPowerLevelRules
    {
        internal const string Lenovo = "lenovo", Asus = "asus";
        /// <summary>The presets, Lenovo's (the default) first.</summary>
        internal static readonly string[] Presets = { Lenovo, Asus };

        internal const string Silent = PowerLevelRules.Silent, Performance = PowerLevelRules.Performance, Turbo = PowerLevelRules.Turbo;
        /// <summary>The levels, lowest first: the in-game menu's mode ids (GameMenuState.MenuModes).</summary>
        internal static readonly string[] Levels = PowerLevelRules.Levels;

        /// <summary>The ASUS preset: the ROG Ally's Silent, Performance and Turbo.</summary>
        internal static readonly int[] AsusWatts = { 13, 17, 25 };
        /// <summary>
        /// Lenovo's sustained limit in Quiet, Balanced and Performance when the firmware's capability table can't be read:
        /// the Go 2's own table (read on a Go 2, 2026-12-11).
        /// </summary>
        internal static readonly int[] LenovoFallback = { 7, 15, 20 };

        /// <summary>A saved preset as one of <see cref="Presets"/>: Lenovo's for anything unknown or missing.</summary>
        internal static string PresetOf(string? saved) => saved == Asus ? Asus : Lenovo;

        /// <summary>The level's place in <see cref="Levels"/>, or -1 for anything else (Windows, Manual, null).</summary>
        internal static int IndexOf(string? level) => PowerLevelRules.IndexOf(level);

        /// <summary>Lenovo's name for one of its modes, for the log.</summary>
        internal static string ModeName(uint mode) => mode switch
        {
            LenovoFirmware.ModeQuiet => "Quiet",
            LenovoFirmware.ModeBalanced => "Balanced",
            LenovoFirmware.ModePerformance => "Performance",
            LenovoFirmware.ModeCustom => "Custom",
            _ => $"mode {mode}",
        };

        /// <summary>
        /// Lenovo's own watts for the three levels: <paramref name="firmware"/> (its Quiet, Balanced and Performance, as
        /// read) when it has three that don't fall from mode to mode, otherwise <see cref="LenovoFallback"/>. A new array.
        /// </summary>
        internal static int[] LenovoWatts(IReadOnlyList<int>? firmware) =>
            firmware is { Count: 3 } f && f[0] > 0 && f[0] <= f[1] && f[1] <= f[2] ? new[] { f[0], f[1], f[2] } : (int[])LenovoFallback.Clone();

        /// <summary>A preset's own watts for the three levels. A new array.</summary>
        internal static int[] PresetWatts(string? preset, IReadOnlyList<int>? firmware) =>
            PresetOf(preset) == Asus ? (int[])AsusWatts.Clone() : LenovoWatts(firmware);

        /// <summary>
        /// The watts each level stands for now: the preset's, or the value set for it in <paramref name="set"/> (by level
        /// id), inside <paramref name="min"/>–<paramref name="max"/>. A new array, in <see cref="Levels"/>' order.
        /// </summary>
        internal static int[] Watts(string? preset, IReadOnlyDictionary<string, int>? set, IReadOnlyList<int>? firmware, int min, int max) =>
            PowerLevelRules.Watts(PresetWatts(preset, firmware), set, min, max);

        /// <summary>A level is set apart from its preset: the preset reads as changed.</summary>
        internal static bool Changed(string? preset, IReadOnlyDictionary<string, int>? set, IReadOnlyList<int>? firmware, int min, int max) =>
            PowerLevelRules.Changed(PresetWatts(preset, firmware), set, min, max);

        /// <summary>The range one level can be set in (<see cref="PowerLevelRules.Range"/>).</summary>
        internal static (int Min, int Max) Range(string level, IReadOnlyList<int> watts, int min, int max) =>
            PowerLevelRules.Range(level, watts, min, max);

        /// <summary>
        /// The values set apart from the preset after one level is set to <paramref name="watts"/>: a level set back to
        /// the preset's own value is no longer kept, so the preset reads as unchanged again. A new dictionary.
        /// </summary>
        internal static Dictionary<string, int> WithLevel(IReadOnlyDictionary<string, int>? set, string level, int watts, string? preset, IReadOnlyList<int>? firmware) =>
            PowerLevelRules.WithLevel(set, level, watts, PresetWatts(preset, firmware));
    }
}
