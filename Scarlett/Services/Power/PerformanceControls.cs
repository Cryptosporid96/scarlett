using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Fan mode on the ROG Ally: which of the firmware's own fan profiles the fans follow. The firmware ties each
    /// profile to one of its operating modes (ASUS's "throttle thermal policy", <see cref="AsusAcpi.PerformanceMode"/>):
    /// 0 is the balanced mode Armoury Crate calls Performance, 1 is Turbo, 2 is Silent. Automatic writes nothing and
    /// leaves the mode to follow the power limit, as before; a chosen profile is written before the power limits,
    /// because writing the mode can make the firmware load that mode's own limits.
    /// </summary>
    internal static class FanProfiles
    {
        public const string Automatic = "auto";

        /// <summary>The choices in the order they are stepped through: the id saved in settings, the mode it stands for, its label's resource key.</summary>
        public static readonly (string Id, string Mode, string Key)[] Choices =
        {
            (Automatic, "", "FanModeAutomatic"),
            ("silent", "Silent", "Silent"),
            ("performance", "Performance", "Performance"),
            ("turbo", "Turbo", "Turbo"),
        };

        /// <summary>A saved choice, or Automatic for anything unknown (nothing saved yet, or a setting from a newer version).</summary>
        public static string Normalize(string? id) => Choices.Any(c => c.Id == id) ? id! : Automatic;

        public static string KeyFor(string? id) => Choices.First(c => c.Id == Normalize(id)).Key;

        /// <summary>The firmware's value for one of Armoury Crate's modes (<see cref="PowerService.ModeFor(int)"/> names them), or null for another name.</summary>
        public static int? PolicyForMode(string mode) => mode switch
        {
            "Silent" => 2,
            "Performance" => 0,
            "Turbo" => 1,
            _ => null,
        };

        /// <summary>The firmware value a choice holds the fans to, or null for Automatic.</summary>
        public static int? PolicyFor(string? choice)
        {
            string id = Normalize(choice);
            return id == Automatic ? null : PolicyForMode(Choices.First(c => c.Id == id).Mode);
        }

        /// <summary>
        /// What to write when Scarlett applies a power limit whose mode is <paramref name="limitMode"/>, given the value this
        /// session last wrote (<paramref name="written"/>, null when nothing was or Automatic is back in force). A chosen
        /// profile is written once, then only again when something else may have changed it (<paramref name="stale"/>:
        /// power was handed back or control changed hands since). Automatic writes nothing, except after a chosen profile:
        /// then the mode the limit stands for, so the fans follow the limit again. That holds across a hand-back too, so
        /// <paramref name="written"/> is kept then, not forgotten: otherwise a Silent profile would outlive going back to Automatic.
        /// </summary>
        public static int? ToWrite(string? choice, string limitMode, int? written, bool stale = false)
        {
            if (PolicyFor(choice) is int chosen) return chosen == written && !stale ? null : chosen;
            return written != null ? PolicyForMode(limitMode) : null;
        }
    }

    /// <summary>The steps of the frame rate limit: Off (0), then the common handheld caps and the panel's refresh rate.</summary>
    internal static class FrameRateLimits
    {
        private static readonly int[] Common = { 30, 40, 45, 60 };

        /// <summary>
        /// Off, then 30, 40, 45, 60 and <paramref name="refreshHz"/> inside the driver's range (<paramref name="min"/>..<paramref name="max"/>;
        /// no range known keeps them all), lowest first. A <paramref name="current"/> limit set elsewhere (Adrenalin) is kept
        /// as a step, so stepping starts from it instead of jumping to Off.
        /// </summary>
        public static List<int> Steps(int min, int max, int refreshHz, int current)
        {
            bool ranged = max > 0 && max >= min;
            var steps = Common.Append(refreshHz).Append(current)
                .Where(fps => fps > 0 && (!ranged || (fps >= min && fps <= max)))
                .Distinct().OrderBy(fps => fps).ToList();
            steps.Insert(0, 0);
            return steps;
        }

        /// <summary>
        /// The limit Scarlett writes to the driver (0 = off), or null to leave the driver alone: nothing has been chosen
        /// in Scarlett yet (<paramref name="defaultLimit"/> is null). <paramref name="gameLimit"/> is the running game's
        /// own limit, null for a game without one, with Game preset off, or with no game running.
        /// </summary>
        public static int? Target(int? gameLimit, int? defaultLimit) => defaultLimit == null ? null : gameLimit ?? defaultLimit;

        /// <summary>
        /// The default after a limit is chosen: the new one when it was chosen as the default (<paramref name="forGame"/>
        /// false). A limit for a game leaves the default as it is, and the first of them keeps what the driver has
        /// (<paramref name="driver"/>, 0 = off) as the default, so the game's limit ends with the game.
        /// </summary>
        public static int DefaultAfter(int? defaultLimit, int driver, int chosen, bool forGame) => forGame ? defaultLimit ?? driver : chosen;

        // ── The cap of a way of control (Dynamic's frame rate target) ───

        /// <summary>What the driver's limit was when a cap was put over it: on or off, and its rate (kept by the driver while off).</summary>
        public readonly record struct Before(bool On, int Fps);

        /// <summary>
        /// The player's own limit while a cap may be over it (0 = off): without a cap (<paramref name="before"/> null)
        /// what the driver has; under one, the limit chosen in Scarlett (<paramref name="chosen"/>: Target), else what
        /// the driver had before the cap. This is what the menu shows and what Dynamic's target may go up to, so the cap
        /// is never taken for the player's limit.
        /// </summary>
        public static Before Own(bool driverOn, int driverFps, int? chosen, Before? before) =>
            before is not { } was ? new Before(driverOn, driverFps)
            : chosen is int limit ? new Before(limit > 0, limit > 0 ? limit : was.Fps)
            : was;

        /// <summary>
        /// What to write when the cap ends, so the driver has what it would have had without it: the limit chosen in
        /// Scarlett as it is now (it may have changed under the cap), else exactly what the driver had before, off with
        /// its old rate included.
        /// </summary>
        public static Before AfterCap(int? chosen, Before before) => Own(before.On, before.Fps, chosen, before);

        /// <summary>
        /// Whether the driver holds the cap: on, at that rate. A rate the driver moved into its own range, or a write it
        /// turned down, is not the cap; the way then works from the frames above its target instead.
        /// </summary>
        public static bool CapHeld(bool driverOn, int driverFps, int cap) => cap > 0 && driverOn && driverFps == cap;
    }

    /// <summary>
    /// Processor performance boost mode values of a Windows power plan (Microsoft's "Processor performance boost mode"
    /// power setting): 0 is Disabled, every other value lets the processor boost (1 Enabled, 2 Aggressive, ...).
    /// </summary>
    internal static class BoostIndex
    {
        public const uint Disabled = 0;
        /// <summary>What "on" writes when there is nothing to put back: Aggressive, as before.</summary>
        public const uint Aggressive = 2;

        public static bool IsOn(uint value) => value != Disabled;

        /// <summary>A plan's values before boost was turned off, kept in settings as "ac,dc".</summary>
        public static string Encode(uint ac, uint dc) => $"{ac},{dc}";

        public static (uint Ac, uint Dc)? Decode(string? text)
        {
            var parts = text?.Split(',');
            return parts is { Length: 2 } && uint.TryParse(parts[0], out var ac) && uint.TryParse(parts[1], out var dc) ? (ac, dc) : null;
        }

        /// <summary>The values turning boost back on writes: the plan's own when they let it boost, otherwise Aggressive.</summary>
        public static (uint Ac, uint Dc) Restored((uint Ac, uint Dc)? before) =>
            (before is { } b && IsOn(b.Ac) ? b.Ac : Aggressive, before is { } d && IsOn(d.Dc) ? d.Dc : Aggressive);
    }
}
