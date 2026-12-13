using System;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// How a power profile's limit is chosen: by hand (a level or watts), by Dynamic (the fewest watts that hold a frame
    /// rate target), or by Battery life (a ceiling worked out from the energy left and the time the battery should last).
    /// </summary>
    public enum PowerWay { Manual, Dynamic, BatteryLife }

    /// <summary>
    /// Whether a way does its work now. Off: the profile's own limit applies, as under Manual. Hold: the limit it last
    /// chose stays and nothing is sampled. Run: it samples and moves the limit.
    /// </summary>
    public enum PowerWayState { Off, Hold, Run }

    /// <summary>Why a way is in the state it is in: for the log, one line per change (PowerWays.Say).</summary>
    public enum WayReason
    {
        Running,
        /// <summary>The profile in use is on Manual.</summary>
        Manual,
        /// <summary>Scarlett does not control power (the maker's software does, or the device is not supported).</summary>
        NoControl,
        /// <summary>A limit forced from elsewhere is in force (download mode).</summary>
        Override,
        NoGame,
        Frozen,
        /// <summary>Dynamic, and frame times cannot be read (no setup, or a safe start).</summary>
        NoFrameTimes,
        /// <summary>The game runs but has not been in front since the way came into force for it: nothing to hold yet.</summary>
        NotYetInFront,
        Sleep,
        ScarlettInFront,
        OtherInFront,
        /// <summary>
        /// The chip is not at the limit the way asked for (a Legion Go's firmware didn't take it, or a recovery is under
        /// way): frame rates and draw read meanwhile say nothing about that limit.
        /// </summary>
        LimitNotApplied,
        /// <summary>The way's part of the tick failed: off until Scarlett is started again.</summary>
        Fault,
    }

    /// <summary>The ways' ids as saved, and the rules for which way is in force. Free of Windows calls so it can be tested.</summary>
    internal static class PowerWays
    {
        internal const string ManualId = "manual", DynamicId = "dynamic", BatteryId = "battery";

        internal static string Id(PowerWay way) => way switch
        {
            PowerWay.Dynamic => DynamicId,
            PowerWay.BatteryLife => BatteryId,
            _ => ManualId,
        };

        /// <summary>null, empty or anything unknown is Manual, so old settings and stray values load as today's behaviour.</summary>
        internal static PowerWay Parse(string? id) => id switch
        {
            DynamicId => PowerWay.Dynamic,
            BatteryId => PowerWay.BatteryLife,
            _ => PowerWay.Manual,
        };

        /// <summary>
        /// The way a saved choice stands for now. BatteryLife on battery with an end time still ahead stays BatteryLife;
        /// with no end time or one that has passed it is Dynamic (once the time is up, the frame rate target still
        /// saves power); BatteryLife saved for plugged in (never offered there) is Manual. Manual and Dynamic are themselves.
        /// </summary>
        internal static PowerWay Resolve(PowerWay saved, bool onBattery, DateTime? untilUtc, DateTime nowUtc)
        {
            if (saved != PowerWay.BatteryLife) return saved;
            if (!onBattery) return PowerWay.Manual;
            return untilUtc is DateTime until && until > nowUtc ? PowerWay.BatteryLife : PowerWay.Dynamic;
        }

        /// <summary>
        /// X on the tile: the next way offered after <paramref name="current"/> in the order Manual, Dynamic, BatteryLife,
        /// ending at Manual. Dynamic is offered only when frame times can be read (<paramref name="frames"/>), Battery
        /// life only on battery. With neither offered Manual stays Manual (the caller says why).
        /// </summary>
        internal static PowerWay Next(PowerWay current, bool onBattery, bool frames)
        {
            if (current < PowerWay.Dynamic && frames) return PowerWay.Dynamic;
            if (current < PowerWay.BatteryLife && onBattery) return PowerWay.BatteryLife;
            return PowerWay.Manual;
        }

        /// <summary>
        /// Whether a way does its work now. Off (the profile's own limit applies, as today): the way is Manual, Scarlett is
        /// not in control, no game runs, the game is frozen, or the way is Dynamic and frame times cannot be read
        /// (Battery life works from the energy left and needs no frame times). Hold (keep the limit it last chose, no
        /// sampling, no frame trace): the game runs but is not in front, or the device is going to sleep. Run otherwise.
        /// </summary>
        internal static PowerWayState State(PowerWay way, bool control, bool gameRunning, bool frozen, bool gameInFront, bool awake, bool frames)
        {
            if (way == PowerWay.Manual || !control || !gameRunning || frozen) return PowerWayState.Off;
            if (way == PowerWay.Dynamic && !frames) return PowerWayState.Off;
            if (!gameInFront || !awake) return PowerWayState.Hold;
            return PowerWayState.Run;
        }

        /// <summary>
        /// How many samples in a row without a frame from the game's processes (with the trace on) before that is said in
        /// the log and on the tile: twelve, six seconds at two samples a second, so a loading screen of a few seconds
        /// says nothing.
        /// </summary>
        internal const int QuietChecks = 12;

        /// <summary>
        /// The way's state with the reason for it. As <see cref="State"/>, and one thing more: until the way has run for
        /// the game (<paramref name="ran"/>: it was in front with the way in force), a game that is not in front is Off,
        /// not Hold. There is no limit of the way's to hold yet, so the profile's own limit and plan stay; once it has
        /// run, Hold keeps the limit it last chose. <paramref name="shellInFront"/> only names who is in front.
        /// A way that would run holds while the limit it asked for is not in force (<paramref name="limitApplied"/>
        /// false): it keeps asking for the limit it last chose and judges nothing until the chip is at it again.
        /// </summary>
        internal static (PowerWayState State, WayReason Why) Status(PowerWay way, bool control, bool gameRunning, bool frozen,
            bool gameInFront, bool awake, bool frames, bool ran, bool shellInFront, bool limitApplied = true)
        {
            if (way == PowerWay.Manual) return (PowerWayState.Off, WayReason.Manual);
            if (!control) return (PowerWayState.Off, WayReason.NoControl);
            if (!gameRunning) return (PowerWayState.Off, WayReason.NoGame);
            if (frozen) return (PowerWayState.Off, WayReason.Frozen);
            if (way == PowerWay.Dynamic && !frames) return (PowerWayState.Off, WayReason.NoFrameTimes);
            if (gameInFront && awake)
                return limitApplied ? (PowerWayState.Run, WayReason.Running) : (PowerWayState.Hold, WayReason.LimitNotApplied);
            if (!ran) return (PowerWayState.Off, WayReason.NotYetInFront);
            if (!awake) return (PowerWayState.Hold, WayReason.Sleep);
            return (PowerWayState.Hold, shellInFront ? WayReason.ScarlettInFront : WayReason.OtherInFront);
        }

        /// <summary>
        /// Why a way stopped when the profile in use is on Manual now: the game it worked for (<paramref name="hadGame"/>)
        /// was frozen (a frozen game is no longer the running game, so another profile is in use), or simply that: the
        /// profile in use is on Manual (the game closed, another game took over, or its own profile was put on Manual,
        /// <paramref name="sameGame"/>).
        /// </summary>
        internal static WayReason WhyLeft(bool hadGame, bool frozen, bool sameGame) =>
            hadGame && !sameGame && frozen ? WayReason.Frozen : WayReason.Manual;

        /// <summary>A state and its reason as the log has them: "running", "hold (Scarlett in front)", "off (game frozen)".</summary>
        internal static string Say(PowerWayState state, WayReason why)
        {
            string reason = why switch
            {
                WayReason.Manual => "the profile in use is on Manual",
                WayReason.NoControl => "Scarlett does not control power",
                WayReason.Override => "another limit is forced",
                WayReason.NoGame => "no game running",
                WayReason.Frozen => "game frozen",
                WayReason.NoFrameTimes => "frame times can't be read",
                WayReason.NotYetInFront => "the game has not been in front yet",
                WayReason.Sleep => "going to sleep",
                WayReason.ScarlettInFront => "Scarlett in front",
                WayReason.OtherInFront => "another program in front",
                WayReason.LimitNotApplied => "the limit is not applied",
                WayReason.Fault => "it failed; off until Scarlett is started again",
                _ => "",
            };
            string name = state switch { PowerWayState.Run => "running", PowerWayState.Hold => "hold", _ => "off" };
            return reason.Length > 0 ? $"{name} ({reason})" : name;
        }

        /// <summary>
        /// Whether the ways may use frame times: this account may trace as last observed (null: nobody has asked yet),
        /// and this is not a safe start, on which the frame trace never runs. False means Dynamic is not offered and
        /// does not run, and Battery life works from its ceiling alone.
        /// </summary>
        internal static bool FramesUsable(bool? mayTrace, bool safeStart) => mayTrace == true && !safeStart;

        /// <summary>
        /// Whether the frame trace is wanted by the power limit: only while a way runs and uses frame times. Off and Hold
        /// (no game, frozen, behind the shell, going to sleep) never ask for it.
        /// </summary>
        internal static bool TraceWanted(PowerWayState state, bool frames) => state == PowerWayState.Run && frames;

        /// <summary>
        /// Whether Dynamic's rule may decide on a sample: only when the limit it last chose is the one applied, and was
        /// written at least <paramref name="settle"/> before the sample, so the frame rate read is the one that limit
        /// gives. Until then the rule waits (one decision per write): a backend that writes late would otherwise let the
        /// chosen limit run ahead of the hardware.
        /// </summary>
        internal static bool MayDecide(int chosen, int applied, TimeSpan sinceWrite, TimeSpan settle) =>
            chosen == applied && sinceWrite >= settle;
    }

    /// <summary>
    /// Which process started which. A game added by hand is known by the programs listed for it; when its launcher stays
    /// open and starts another program that draws the game, that program is the game's too.
    /// </summary>
    internal static class ProcessDescent
    {
        /// <summary>How many parents up a process is followed: a launcher, a helper it starts, the game.</summary>
        internal const int MaxDepth = 6;

        /// <summary>
        /// The nearest ancestor of <paramref name="pid"/> that is one of <paramref name="among"/>, or 0 when none is
        /// within <see cref="MaxDepth"/> parents. <paramref name="parents"/> maps each process to the one that started
        /// it. A process is not its own ancestor, and a loop in the map (an id used again) ends the walk.
        /// </summary>
        internal static int AncestorAmong(int pid, System.Collections.Generic.IReadOnlyDictionary<int, int> parents,
            System.Collections.Generic.IReadOnlyCollection<int> among)
        {
            if (among.Count == 0) return 0;
            int at = pid;
            for (int depth = 0; depth < MaxDepth; depth++)
            {
                if (!parents.TryGetValue(at, out int parent) || parent <= 4 || parent == at || parent == pid) return 0;
                foreach (int candidate in among)
                    if (candidate == parent) return parent;
                at = parent;
            }
            return 0;
        }
    }

    /// <summary>Dynamic's frame rate target.</summary>
    internal static class DynamicTarget
    {
        /// <summary>The lowest target offered, the steps Left / Right take, and where a target never chosen starts without a frame rate limit.</summary>
        internal const int Lowest = 30, Step = 5, Default = 60;

        /// <summary>
        /// The highest target that makes sense: the frame rate limit in force when one is set (above 0), else the
        /// screen's refresh rate, else 60. A target above the frame limit could never be met and would keep the limit at
        /// the maximum.
        /// </summary>
        internal static int Highest(int frameLimit, int refreshHz) =>
            frameLimit > 0 ? frameLimit : refreshHz > 0 ? refreshHz : 60;

        /// <summary>
        /// Where a target never chosen starts: the frame rate limit in force when one is set below the screen's refresh
        /// rate; otherwise 60 fps, or the refresh rate where that is lower. Not the refresh rate of a fast screen, and not
        /// a limit at or above it either (the driver's limit left at 120 on a 120 Hz screen holds the game to nothing the
        /// screen doesn't): a game that can't reach 120 would be given every watt. Such a limit is still the highest
        /// target that can be chosen (<see cref="Highest"/>).
        /// </summary>
        internal static int Start(int frameLimit, int refreshHz) =>
            frameLimit > 0 && (refreshHz <= 0 || frameLimit < refreshHz) ? frameLimit : Math.Min(Default, Highest(frameLimit, refreshHz));

        /// <summary>
        /// The target in use: the saved one (0 = never chosen: Start) kept inside Lowest..Highest, so one saved below
        /// Lowest is Lowest. When Highest is below Lowest (a frame rate limit under 30), Highest, and it can't go lower.
        /// </summary>
        internal static int Effective(int saved, int frameLimit, int refreshHz)
        {
            int highest = Highest(frameLimit, refreshHz);
            if (highest < Lowest) return highest;
            return Math.Clamp(saved <= 0 ? Start(frameLimit, refreshHz) : saved, Lowest, highest);
        }

        /// <summary>
        /// Left / Right: the next multiple of Step below / above current, inside Lowest..highest; highest itself is a stop
        /// even when it is not a multiple of Step (a 144 Hz screen or a 50 fps limit).
        /// </summary>
        internal static int Stepped(int current, int dir, int highest)
        {
            if (highest < Lowest) return highest;
            int next = current;
            if (dir > 0)
                next = (current / Step + 1) * Step;
            else if (dir < 0)
                next = current % Step == 0 ? current - Step : current - current % Step;
            return Math.Clamp(next, Lowest, highest);
        }
    }
}
