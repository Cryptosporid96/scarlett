using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>What a line of Settings → Performance's Game presets section is.</summary>
    internal enum PresetListLine
    {
        /// <summary>"Game presets · 3": the section's heading, with how many games have one.</summary>
        Heading,
        /// <summary>A game with a saved preset, on or off.</summary>
        Game,
        /// <summary>Presets aren't in force on this device now (another app controls performance): said in place of the list.</summary>
        NotInForce,
        /// <summary>No game has a preset yet: one line saying what a preset is.</summary>
        Empty,
        /// <summary>"Make a preset for another game": a game picked from the library, then its editor.</summary>
        Make,
    }

    /// <summary>
    /// Settings → Performance, free of XAML (PerformanceSettingsRows draws it): the lines of the Game presets section, the
    /// tag each game's line carries, and how ←/→ steps the normal power's Dynamic target and Battery life's time left,
    /// as the Command Center tile steps them.
    /// </summary>
    internal static class PerformanceSettingsPlan
    {
        /// <summary>One line of the Game presets section: a game's (by key, with its preset on or off) or another kind.</summary>
        internal readonly record struct Line(PresetListLine Kind, string? Key = null, bool On = false, int Count = 0);

        /// <summary>
        /// The Game presets section: its heading with the count, then where presets are in force here every game with a
        /// preset (in the order given: by name) or, with none, a line saying what one is, and last the line that makes one
        /// for another game. Where they aren't in force, a line saying so in place of the list: the presets are kept.
        /// </summary>
        internal static IReadOnlyList<Line> PresetLines(bool inForceHere, IReadOnlyList<(string Key, bool On)> presets)
        {
            var lines = new List<Line> { new(PresetListLine.Heading, Count: presets.Count) };
            if (!inForceHere)
            {
                lines.Add(new Line(PresetListLine.NotInForce, Count: presets.Count));
                return lines;
            }
            if (presets.Count == 0) lines.Add(new Line(PresetListLine.Empty));
            foreach (var (key, on) in presets) lines.Add(new Line(PresetListLine.Game, key, on));
            lines.Add(new Line(PresetListLine.Make));
            return lines;
        }

        /// <summary>
        /// What decides which rows the section has (whether presets are in force here, and which games have one, in order):
        /// Settings is built again when it changes, and only read again otherwise (on or off is read on every refresh).
        /// </summary>
        internal static string Shape(bool inForceHere, IEnumerable<string> keys) => (inForceHere ? "1" : "0") + "\u001f" + string.Join("\u001f", keys);

        /// <summary>A game's tag: "ON", or "OFF · KEPT" for a preset that is off (it is kept, not in force). A resource key.</summary>
        internal static string TagKey(bool on) => on ? "GamePresetTagOn" : "GamePresetTagOffKept";

        /// <summary>
        /// ←/→ on the normal Dynamic target: the next 5 fps step (DynamicTarget.Stepped, inside 30..<paramref name="highest"/>),
        /// or null at an end (the row knocks).
        /// </summary>
        internal static int? StepTarget(int fps, int highest, int dir)
        {
            int next = DynamicTarget.Stepped(fps, dir, highest);
            return next == fps ? null : next;
        }

        /// <summary>
        /// ←/→ on Battery life's time left (minutes): the next 15 min mark inside what can be asked for now
        /// (<paramref name="shortest"/>..<paramref name="longest"/>, BatteryLifePlan.Range), or null at an end or without a
        /// battery reading (no range).
        /// </summary>
        internal static int? StepBatteryLeft(int left, int? shortest, int? longest, int dir)
        {
            if (shortest is not int lo || longest is not int hi) return null;
            var next = BatteryLifePlan.Stepped(TimeSpan.FromMinutes(Math.Max(0, left)), dir, (TimeSpan.FromMinutes(lo), TimeSpan.FromMinutes(hi)));
            int minutes = (int)Math.Round(next.TotalMinutes);
            return minutes == left ? null : minutes;
        }
    }
}
