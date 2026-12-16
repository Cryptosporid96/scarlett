using Scarlett.Services.Devices;
using System.Text.Json.Nodes;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The watts each power level stands for on this device (Silent, Performance, Turbo: the in-game menu's "silent",
    /// "perf" and "turbo"): its own levels where it has them (<see cref="IPowerLevels"/>, a Legion Go's or an Ally's), Scarlett's
    /// fixed 13 / 17 / 25 W on a device without (one Scarlett has no power control for). The one place Scarlett asks, so nothing outside the device takes the fixed
    /// ones for granted. The in-game menu and the Command Center widget read the device's from Command Center's state
    /// ("levels", <see cref="State"/>).
    /// </summary>
    internal static class LevelWatts
    {
        /// <summary>Scarlett's own levels (ASUS's on the Ally X): as GameMenuState.MenuModes and the widget's Modes have them.</summary>
        internal static readonly (string Id, int Watts)[] Fixed = { ("silent", 13), ("perf", 17), ("turbo", 25) };
        /// <summary><see cref="Fixed"/>' watts, lowest level first.</summary>
        internal static readonly int[] FixedWatts = System.Array.ConvertAll(Fixed, level => level.Watts);

        /// <summary>This device's own levels, or null where they are <see cref="Fixed"/>.</summary>
        internal static IPowerLevels? Device => Handheld.Current.PowerLevels;

        /// <summary>The watts a level stands for here, or 0 for an id that isn't one of the levels.</summary>
        internal static int Of(string level)
        {
            if (Device is { } device) return device.Watts(level) ?? 0;
            foreach (var (id, watts) in Fixed) if (id == level) return watts;
            return 0;
        }

        /// <summary>The level at exactly these watts here (the lowest, should two share them), or null.</summary>
        internal static string? LevelAt(int watts)
        {
            if (watts <= 0) return null;
            foreach (var (id, _) in Fixed) if (Of(id) == watts) return id;
            return null;
        }

        /// <summary>A level's name, as a resource key.</summary>
        internal static string NameKey(string level) => level switch { "silent" => "Silent", "perf" => "Performance", "turbo" => "Turbo", _ => "Manual" };

        /// <summary>
        /// The levels' watts for Command Center's state ({ "silent": 7, "perf": 15, "turbo": 20 }), only on a device with
        /// levels of its own: without it the menu and the widget use the fixed ones, as before.
        /// </summary>
        internal static JsonObject? State() => Device == null ? null : new JsonObject
        {
            ["silent"] = Of("silent"),
            ["perf"] = Of("perf"),
            ["turbo"] = Of("turbo"),
        };
    }
}
