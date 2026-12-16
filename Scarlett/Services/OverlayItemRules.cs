using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// The overlay's rules that need no Windows call or resource: which items the Full style gains in an update, what the
    /// power status line says, whether the frame rate limit is known, and the arithmetic of clock speed and video
    /// memory. OverlayService and OverlayExtras read through these, so they can be tested.
    /// </summary>
    internal static class OverlayItemRules
    {
        /// <summary>Items added to the catalogue after the Full style's list was first saved: added to that list once (<see cref="WithAdded"/>).</summary>
        public static readonly string[] AddedToFull = { "framelimit", "preset", "clock", "power", "vram", "frozen" };

        /// <summary>
        /// <paramref name="items"/> with <paramref name="added"/> put in, all in <paramref name="order"/>'s order (the
        /// catalogue). Ids the catalogue doesn't have are dropped; what was already there stays.
        /// </summary>
        public static List<string> WithAdded(IEnumerable<string> items, IEnumerable<string> added, IReadOnlyList<string> order)
        {
            var all = new HashSet<string>(items);
            all.UnionWith(added);
            return order.Where(all.Contains).ToList();
        }

        /// <summary>What the line under the power limit says, if anything.</summary>
        public enum PowerStatus { None, CantReach, NoFrames, CantLast }

        /// <summary>
        /// The line under the limit, as the in-game menu's Power tile decides it (GameMenuSurface.MenuWayLine): Battery
        /// life short of time first, then a way that reads no frame from the game, then Dynamic's target out of reach.
        /// Only with a limit in force, except for Battery life's (the floor is held then).
        /// </summary>
        public static PowerStatus Status(string? way, bool shortOfTime, bool quiet, int? reach, int applied)
        {
            if (way == Power.PowerWays.BatteryId && shortOfTime) return PowerStatus.CantLast;
            if (applied <= 0) return PowerStatus.None;
            if (quiet) return PowerStatus.NoFrames;
            if (way == Power.PowerWays.DynamicId && reach != null) return PowerStatus.CantReach;
            return PowerStatus.None;
        }

        /// <summary>
        /// The frame rate limit to show: the driver's as last seen (<paramref name="seen"/>, 0: off or not read yet this
        /// run), or 0 (off) when Scarlett keeps a limit and it is off. Null when it isn't known: nothing read yet and no
        /// limit chosen in Scarlett, so a 0 can't be told from "not read".
        /// </summary>
        public static int? FrameLimitShown(int seen, int? scarlettTarget)
        {
            if (seen > 0) return seen;
            if (scarlettTarget is int target) return target > 0 ? target : 0;
            return null;
        }

        /// <summary>
        /// The fan mode in force: the Game preset's while it is on for the game in front and holds one (it is written at
        /// the game switch, so the saved choice may not have caught up yet), else the saved choice.
        /// </summary>
        public static string? FanModeInForce(bool presetInForce, string? presetFanMode, string? saved) =>
            presetInForce && !string.IsNullOrEmpty(presetFanMode) ? presetFanMode : saved;

        /// <summary>
        /// The CPU's clock speed in GHz, as Task Manager works it out: its nominal frequency (MHz) times its performance
        /// as a share of that (%, over 100 while it boosts). Null without both or with nonsense.
        /// </summary>
        public static double? ClockGhz(double? nominalMhz, double? performancePercent)
        {
            if (nominalMhz is not double mhz || performancePercent is not double pct) return null;
            if (mhz <= 0 || pct <= 0 || double.IsNaN(mhz) || double.IsNaN(pct)) return null;
            double ghz = mhz * pct / 100 / 1000;
            return ghz is > 0.1 and < 10 ? Math.Round(ghz, 1) : null;
        }

        /// <summary>Bytes as GB with one decimal; null for nothing or less.</summary>
        public static double? Gigabytes(long? bytes) => bytes is long b && b > 0 ? Math.Round(b / 1073741824.0, 1) : null;

        /// <summary>A time in minutes as hours and minutes (never below zero).</summary>
        public static (int Hours, int Minutes) HoursMinutes(int minutes)
        {
            minutes = Math.Max(0, minutes);
            return (minutes / 60, minutes % 60);
        }
    }
}
