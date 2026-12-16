using System;
using System.Collections.Generic;

// Pure: no settings, no firmware, so the tests can check every rule (Scarlett.Tests/LegionPowerLevelRulesTests.cs,
// AllyPowerLevelsTests.cs).
namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What every device's power levels share (IPowerLevels: a Legion Go's, an original ROG Ally's): Silent, Performance
    /// and Turbo take a preset's watts, and each can be set apart from it, kept inside the device's range and between its
    /// neighbours. Only a level set apart is saved (level id → watts); one set back to the preset's value follows it again.
    /// </summary>
    internal static class PowerLevelRules
    {
        internal const string Silent = "silent", Performance = "perf", Turbo = "turbo";
        /// <summary>The levels, lowest first: the in-game menu's mode ids (GameMenuState.MenuModes).</summary>
        internal static readonly string[] Levels = { Silent, Performance, Turbo };

        /// <summary>The level's place in <see cref="Levels"/>, or -1 for anything else (Windows, Manual, null).</summary>
        internal static int IndexOf(string? level) => level == null ? -1 : Array.IndexOf(Levels, level);

        /// <summary>
        /// The watts each level stands for now: the preset's (<paramref name="preset"/>, lowest level first), or the value
        /// set for it in <paramref name="set"/> (by level id), inside <paramref name="min"/>–<paramref name="max"/>. A new
        /// array, in <see cref="Levels"/>' order.
        /// </summary>
        internal static int[] Watts(IReadOnlyList<int> preset, IReadOnlyDictionary<string, int>? set, int min, int max)
        {
            var watts = new int[Levels.Length];
            for (int i = 0; i < watts.Length; i++)
            {
                watts[i] = set != null && set.TryGetValue(Levels[i], out int own) ? own : preset[i];
                watts[i] = Math.Clamp(watts[i], min, Math.Max(min, max));
            }
            return watts;
        }

        /// <summary>A level is set apart from its preset: the preset reads as changed.</summary>
        internal static bool Changed(IReadOnlyList<int> preset, IReadOnlyDictionary<string, int>? set, int min, int max)
        {
            var now = Watts(preset, set, min, max);
            var own = Watts(preset, null, min, max);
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
        /// The level a profile saved before the device had levels of its own keeps (PowerService.MigrateLevels): the one
        /// whose watts it was at among <paramref name="before"/> (Scarlett's fixed 13 / 17 / 25 W), so it then follows that
        /// level's watts here; null for a profile in Manual (watts chosen by hand stay as they are), Windows (0) or watts
        /// that were no level's.
        /// </summary>
        internal static string? KeptLevel(int watts, bool manual, IReadOnlyList<int> before)
        {
            if (manual || watts <= 0) return null;
            for (int i = 0; i < Levels.Length && i < before.Count; i++) if (before[i] == watts) return Levels[i];
            return null;
        }

        /// <summary>
        /// The values set apart from the preset after one level is set to <paramref name="watts"/>: a level set back to
        /// the preset's own value is no longer kept, so the preset reads as unchanged again. A new dictionary.
        /// </summary>
        internal static Dictionary<string, int> WithLevel(IReadOnlyDictionary<string, int>? set, string level, int watts, IReadOnlyList<int> preset)
        {
            var result = set == null ? new Dictionary<string, int>() : new Dictionary<string, int>(set);
            int i = IndexOf(level);
            if (i < 0) return result;
            if (preset[i] == watts) result.Remove(level);
            else result[level] = watts;
            return result;
        }
    }
}
