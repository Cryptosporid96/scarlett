namespace Scarlett.Services.FrameLimiter
{
    /// <summary>What the frame counter saw the game present through.</summary>
    internal enum PresentApi
    {
        /// <summary>The frame counter isn't reading (not set up, or not wanted now): the library's own report decides.</summary>
        NotCounted,
        /// <summary>The frame counter reads, but the game hasn't presented yet: wait for it.</summary>
        NoneYet,
        /// <summary>DirectX 10, 11 or 12: what this phase limits.</summary>
        Dxgi,
        /// <summary>DirectX 9: not in this phase.</summary>
        D3D9,
        /// <summary>Only kernel presents: Vulkan or OpenGL, not in this phase.</summary>
        Other,
    }

    internal enum LimiterAction
    {
        /// <summary>Nothing to do: the switch is off, no game is in front, or no limit is on and nothing is loaded.</summary>
        Nothing,
        /// <summary>Not yet: the frame counter hasn't seen the game present.</summary>
        Wait,
        /// <summary>Open the game's process to look inside (bitness, loaded libraries) before deciding to load.</summary>
        Open,
        /// <summary>Load the library into the game.</summary>
        Load,
        /// <summary>The library is in the game already: write the limit (0 passes straight through; it is never unloaded).</summary>
        Write,
        /// <summary>The library isn't loaded, for <see cref="LimiterChoice.Reason"/>.</summary>
        Refuse,
    }

    internal enum LimiterReason
    {
        None,
        SwitchOff,
        NoGame,
        LimitOff,
        /// <summary>The library isn't in this build of Scarlett.</summary>
        NotInBuild,
        SmartAppControl,
        AntiCheat,
        /// <summary>The game's folder isn't known or can't be read, so it can't be checked for anti-cheat: left alone, but not called anti-cheat.</summary>
        Unchecked,
        /// <summary>The game's process can't be opened (it runs as administrator, or is protected) or read.</summary>
        CantOpen,
        /// <summary>A 32-bit game (or one of another kind): only 64-bit games in this phase.</summary>
        NotX64,
        /// <summary>Not DirectX 10, 11 or 12, as the frame counter or the library saw it.</summary>
        Api,
        /// <summary>RivaTuner's or Special K's limiter is in the game already.</summary>
        OtherLimiter,
        /// <summary>The library couldn't be put in place or Windows didn't load it (blocked, timed out): not tried again for this process.</summary>
        LoadFailed,
        /// <summary>The library loaded but reported a failure of its own.</summary>
        LibraryFailed,
    }

    internal readonly record struct LimiterChoice(LimiterAction Action, LimiterReason Reason = LimiterReason.None)
    {
        public override string ToString() => Reason == LimiterReason.None ? Action.ToString() : $"{Action} ({Reason})";
    }

    /// <summary>
    /// The facts one decision is made from. Those that need the game's process opened (<see cref="Opened"/> and after)
    /// are null until it has been: the decision then asks for the open first.
    /// </summary>
    internal sealed record LimiterFacts
    {
        public bool SwitchOn { get; init; }
        /// <summary>The player's frame limit in force for this game (FrameLimit's target), 0 = off. Never Dynamic's target.</summary>
        public int Limit { get; init; }
        public bool GameInFront { get; init; }
        public int Pid { get; init; }
        public bool LibraryInBuild { get; init; }
        public bool SmartAppControlOn { get; init; }
        public AntiCheatVerdict AntiCheat { get; init; } = AntiCheatVerdict.Allow;
        public PresentApi Api { get; init; } = PresentApi.NotCounted;
        /// <summary>Scarlett has this process's block from a load or a re-attach this run: the library is in it.</summary>
        public bool OursAlready { get; init; }
        /// <summary>An earlier load into this very process failed, and why: never tried again.</summary>
        public LimiterReason? FailedBefore { get; init; }
        /// <summary>Null until the open was tried; then whether the process could be opened and read.</summary>
        public bool? Opened { get; init; }
        /// <summary>Null when not known; false for a 32-bit game or one of another kind.</summary>
        public bool? Is64Bit { get; init; }
        /// <summary>The library is loaded in the game (by an earlier Scarlett), as its loaded libraries show.</summary>
        public bool LoadedThere { get; init; }
        /// <summary>RivaTuner's or Special K's library is loaded in the game.</summary>
        public bool OtherLimiter { get; init; }
    }

    /// <summary>
    /// Whether to load Scarlett's frame limiter into the game in front, write its limit, wait or leave it alone, and
    /// why. Free of Windows calls: GameLimiter gathers the facts and acts. The order is the order of the checks: the
    /// switch, a game, a library already in the game (whose limit is always written, 0 passing straight through: it is
    /// never unloaded), the limit, this build, Smart App Control, anti-cheat, the API seen, then what opening the
    /// process tells (can't be opened, not 64-bit, the library already there, another limiter there, an earlier failure).
    /// </summary>
    internal static class LimiterDecision
    {
        /// <summary>
        /// The switch's default: on. Settings saved without it (new installs, and every install before the limiter) read
        /// as on; a value the player saved is kept. On does nothing until a frame limit is on for the game in front
        /// (<see cref="LimiterReason.LimitOff"/>), and every check below still stands.
        /// </summary>
        public const bool OnByDefault = true;

        public static LimiterChoice Decide(LimiterFacts f)
        {
            if (!f.SwitchOn) return new(LimiterAction.Nothing, LimiterReason.SwitchOff);
            if (!f.GameInFront || f.Pid <= 0) return new(LimiterAction.Nothing, LimiterReason.NoGame);
            if (f.OursAlready) return new(LimiterAction.Write);
            if (f.Limit <= 0) return new(LimiterAction.Nothing, LimiterReason.LimitOff);
            if (!f.LibraryInBuild) return new(LimiterAction.Refuse, LimiterReason.NotInBuild);
            if (f.SmartAppControlOn) return new(LimiterAction.Refuse, LimiterReason.SmartAppControl);
            if (f.AntiCheat.Refuse)
                return new(LimiterAction.Refuse, f.AntiCheat.Fact is AntiCheatFact.FolderUnknown or AntiCheatFact.FolderUnreadable
                    ? LimiterReason.Unchecked : LimiterReason.AntiCheat);
            if (f.Api is PresentApi.D3D9 or PresentApi.Other) return new(LimiterAction.Refuse, LimiterReason.Api);
            if (f.FailedBefore is LimiterReason failed) return new(LimiterAction.Refuse, failed);
            if (f.Api == PresentApi.NoneYet) return new(LimiterAction.Wait);
            if (f.Opened == null) return new(LimiterAction.Open);
            if (f.Opened == false || f.Is64Bit == null) return new(LimiterAction.Refuse, LimiterReason.CantOpen);
            if (f.Is64Bit == false) return new(LimiterAction.Refuse, LimiterReason.NotX64);
            if (f.LoadedThere) return new(LimiterAction.Write);
            if (f.OtherLimiter) return new(LimiterAction.Refuse, LimiterReason.OtherLimiter);
            return new(LimiterAction.Load);
        }

        /// <summary>
        /// The API the frame counter saw from the game's own frames: DirectX 10–12 wins (a DirectX game also makes kernel
        /// presents), then DirectX 9, then kernel presents alone (Vulkan, OpenGL).
        /// </summary>
        public static PresentApi ApiFrom(bool counting, bool dxgi, bool d3d9, bool kernel) =>
            !counting ? PresentApi.NotCounted : dxgi ? PresentApi.Dxgi : d3d9 ? PresentApi.D3D9 : kernel ? PresentApi.Other : PresentApi.NoneYet;

        /// <summary>What the library's own report says about the game in front.</summary>
        public static LimiterFront FromReport(LimiterStatus status, int limitFps) => status.State switch
        {
            // Hooked, but not one frame has come through the hook: the game may not present through DirectX at all (a
            // Vulkan game can have dxgi.dll loaded and never call Present). Until a frame is seen the library limits
            // nothing, so the driver's limit stays as it is.
            LimiterState.Hooked when status.FramesSeen == 0 => new(LimiterShown.Waiting, 0),
            LimiterState.Hooked => new(LimiterShown.Hooked, limitFps),
            LimiterState.Failed => new(LimiterShown.Refused, 0, status.Error == LimiterError.NoDxgi ? LimiterReason.Api : LimiterReason.LibraryFailed),
            // Loaded and not hooked yet, made but not yet read by the library, or idle until it reads the wake.
            _ => new(LimiterShown.Waiting, 0),
        };

        /// <summary>What a decision that didn't load or write leaves the game in front at.</summary>
        public static LimiterFront FromChoice(LimiterChoice choice) => choice.Action switch
        {
            LimiterAction.Refuse => new(LimiterShown.Refused, 0, choice.Reason),
            LimiterAction.Wait or LimiterAction.Open or LimiterAction.Load or LimiterAction.Write => new(LimiterShown.Waiting, 0),
            _ => LimiterFront.Off,
        };
    }

    internal enum LimiterShown { Off, Waiting, Hooked, Refused }

    /// <summary>Scarlett's frame limiter for the game in front: off, waiting, hooked (with the limit it paces to) or refused (with why).</summary>
    internal readonly record struct LimiterFront(LimiterShown State, int LimitFps = 0, LimiterReason Reason = LimiterReason.None)
    {
        public static readonly LimiterFront Off = new(LimiterShown.Off);

        /// <summary>Hooked, pacing to a limit: the library has the limit in force, so the driver's goes off.</summary>
        public bool Limiting => State == LimiterShown.Hooked && LimitFps > 0;

        public override string ToString() => State switch
        {
            LimiterShown.Hooked => $"hooked at {LimitFps} FPS",
            LimiterShown.Refused => $"refused ({Reason})",
            _ => State.ToString().ToLowerInvariant(),
        };
    }

    /// <summary>The second line of the Frame rate limit tile and row, by what it says.</summary>
    internal enum FrameLimitLine
    {
        None,
        /// <summary>"Can't limit games: Smart App Control is on".</summary>
        SmartAppControl,
        /// <summary>"Can't limit this game: anti-cheat".</summary>
        AntiCheat,
        /// <summary>"Can't limit this game": its files couldn't be checked, 32-bit, elevated, an API this phase lacks, library blocked or failed, another limiter in it.</summary>
        CantLimit,
        /// <summary>"Not limiting this game": a limit is on and the game presents over it.</summary>
        NotLimiting,
    }

    /// <summary>
    /// Which second line the tile shows, and the code the bridge carries it in. Smart App Control first (it stops the
    /// limiter for every game), then anti-cheat, then any other refusal, and only then the check that the cap acts:
    /// a refusal says why the cap may not act, which is more than the check can. Only with a limit on, over a game.
    /// </summary>
    internal static class FrameLimitLines
    {
        /// <summary>The bridge's code for a refusal ("sac", "ac", "no"), or null: nothing to say about Scarlett's limiter.</summary>
        public static string? Code(LimiterFront front) => front.State != LimiterShown.Refused ? null : front.Reason switch
        {
            LimiterReason.SmartAppControl => "sac",
            LimiterReason.AntiCheat => "ac",
            LimiterReason.Unchecked or LimiterReason.CantOpen or LimiterReason.NotX64 or LimiterReason.Api
                or LimiterReason.OtherLimiter or LimiterReason.LoadFailed or LimiterReason.LibraryFailed => "no",
            // Not in this build: Settings says so on the switch; the tile keeps today's line.
            _ => null,
        };

        public static FrameLimitLine Line(bool overGame, int limit, string? code, bool notLimiting)
        {
            if (!overGame || limit <= 0) return FrameLimitLine.None;
            return code switch
            {
                "sac" => FrameLimitLine.SmartAppControl,
                "ac" => FrameLimitLine.AntiCheat,
                "no" => FrameLimitLine.CantLimit,
                _ => notLimiting ? FrameLimitLine.NotLimiting : FrameLimitLine.None,
            };
        }
    }

    /// <summary>
    /// Which limiter writes what (ruling: one limiter at a time). While Scarlett's limiter has the game in front hooked
    /// and pacing, AMD's driver limit is off; otherwise the driver gets exactly what it gets today. With the switch off
    /// nothing here changes today's behaviour. What the driver had is not lost: FrameLimit keeps the target and writes it
    /// again through its usual path once the game is no longer hooked or in front.
    /// </summary>
    internal static class LimitWriters
    {
        /// <summary>
        /// What FrameLimit writes to the driver: its <paramref name="target"/> (null leaves the driver alone, as today),
        /// except 0 (off) while the library limits the game in front.
        /// </summary>
        public static int? Driver(int? target, bool switchOn, LimiterFront front) =>
            target is int t && t > 0 && switchOn && front.Limiting ? 0 : target;

        /// <summary>
        /// The limit in force on the game in front, for the check that the cap acts (FrameLimitCheck): the library's while
        /// it limits the game, otherwise the driver's as last seen.
        /// </summary>
        public static int InForce(int driverSeen, bool switchOn, LimiterFront front) =>
            switchOn && front.Limiting ? front.LimitFps : driverSeen;

        /// <summary>What the menu and the widget show as the limit now: the library's while it limits the game in front (the driver's is off then).</summary>
        public static (bool On, int Fps) Shown(bool driverOn, int driverFps, bool switchOn, LimiterFront front) =>
            switchOn && front.Limiting ? (true, front.LimitFps) : (driverOn, driverFps);
    }
}
