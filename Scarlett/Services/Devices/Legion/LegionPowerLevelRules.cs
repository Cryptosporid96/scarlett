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

        internal const string Silent = "silent", Performance = "perf", Turbo = "turbo";
        /// <summary>The levels, lowest first: the in-game menu's mode ids (GameMenuState.MenuModes).</summary>
        internal static readonly string[] Levels = { Silent, Performance, Turbo };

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
        internal static int IndexOf(string? level) => level == null ? -1 : Array.IndexOf(Levels, level);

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
        internal static int[] Watts(string? preset, IReadOnlyDictionary<string, int>? set, IReadOnlyList<int>? firmware, int min, int max)
        {
            var watts = PresetWatts(preset, firmware);
            for (int i = 0; i < watts.Length; i++)
            {
                if (set != null && set.TryGetValue(Levels[i], out int own)) watts[i] = own;
                watts[i] = Math.Clamp(watts[i], min, Math.Max(min, max));
            }
            return watts;
        }

        /// <summary>A level is set apart from its preset: the preset reads as changed.</summary>
        internal static bool Changed(string? preset, IReadOnlyDictionary<string, int>? set, IReadOnlyList<int>? firmware, int min, int max)
        {
            var now = Watts(preset, set, firmware, min, max);
            var own = Watts(preset, null, firmware, min, max);
            for (int i = 0; i < now.Length; i++) if (now[i] != own[i]) return true;
            return false;
        }

        /// <summary>
        /// The range one level can be set in: the device's (<paramref name="min"/>–<paramref name="max"/>), kept between
        /// its neighbours' watts (<paramref name="watts"/>, from <see cref="Watts"/>) so the levels stay apart and in order.
        /// </summary>
        internal static (int Min, int Max) Range(string level, IReadOnlyList<int> watts, int min, int max)
        {
            int i = IndexOf(level);
            if (i < 0) return (min, max);
            int low = i > 0 ? Math.Max(min, watts[i - 1] + 1) : min;
            int high = i < watts.Count - 1 ? Math.Min(max, watts[i + 1] - 1) : max;
            // Neighbours already closer than a watt apart (a firmware table with two equal modes): the level stays put.
            return high < low ? (watts[i], watts[i]) : (low, high);
        }

        /// <summary>
        /// The values set apart from the preset after one level is set to <paramref name="watts"/>: a level set back to
        /// the preset's own value is no longer kept, so the preset reads as unchanged again. A new dictionary.
        /// </summary>
        internal static Dictionary<string, int> WithLevel(IReadOnlyDictionary<string, int>? set, string level, int watts, string? preset, IReadOnlyList<int>? firmware)
        {
            var result = set == null ? new Dictionary<string, int>() : new Dictionary<string, int>(set);
            int i = IndexOf(level);
            if (i < 0) return result;
            if (PresetWatts(preset, firmware)[i] == watts) result.Remove(level);
            else result[level] = watts;
            return result;
        }
    }
}
