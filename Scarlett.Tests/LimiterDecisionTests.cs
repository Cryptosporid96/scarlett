using Scarlett.Services.FrameLimiter;
using Xunit;

namespace Scarlett.Tests
{
    public class LimiterDecisionTests
    {
        /// <summary>A 64-bit DirectX 11 game in front, opened and clean, with a 40 FPS limit: everything says load.</summary>
        private static LimiterFacts Good() => new()
        {
            SwitchOn = true, Limit = 40, GameInFront = true, Pid = 4242, LibraryInBuild = true, Api = PresentApi.Dxgi,
            Opened = true, Is64Bit = true,
        };

        private static LimiterChoice Decide(LimiterFacts f) => LimiterDecision.Decide(f);

        [Fact]
        public void AllClearLoads() => Assert.Equal(new LimiterChoice(LimiterAction.Load), Decide(Good()));

        [Fact]
        public void SwitchOffDoesNothingWhateverElseHolds()
        {
            Assert.Equal(new LimiterChoice(LimiterAction.Nothing, LimiterReason.SwitchOff), Decide(Good() with { SwitchOn = false }));
            Assert.Equal(new LimiterChoice(LimiterAction.Nothing, LimiterReason.SwitchOff), Decide(Good() with { SwitchOn = false, OursAlready = true }));
        }

        [Fact]
        public void NoGameInFrontDoesNothing()
        {
            Assert.Equal(LimiterReason.NoGame, Decide(Good() with { GameInFront = false }).Reason);
            Assert.Equal(LimiterReason.NoGame, Decide(Good() with { Pid = 0 }).Reason);
        }

        [Fact]
        public void LimitOffWithNothingLoadedDoesNothing() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Nothing, LimiterReason.LimitOff), Decide(Good() with { Limit = 0 }));

        [Fact]
        public void LimitOffWithTheLibraryInTheGamePassesThroughNeverUnloads()
        {
            // Ours from this run, or an earlier Scarlett's found among the game's libraries: the limit (0) is written.
            Assert.Equal(new LimiterChoice(LimiterAction.Write), Decide(Good() with { Limit = 0, OursAlready = true }));
            Assert.Equal(new LimiterChoice(LimiterAction.Write), Decide(Good() with { LoadedThere = true }));
            foreach (LimiterAction action in System.Enum.GetValues<LimiterAction>())
                Assert.DoesNotContain("Unload", action.ToString());
        }

        [Fact]
        public void NotInThisBuildRefuses() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.NotInBuild), Decide(Good() with { LibraryInBuild = false }));

        [Fact]
        public void SmartAppControlRefuses() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.SmartAppControl), Decide(Good() with { SmartAppControlOn = true }));

        [Fact]
        public void AntiCheatRefuses() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.AntiCheat),
                Decide(Good() with { AntiCheat = new AntiCheatVerdict(true, "BattlEye", AntiCheatFact.Files) }));

        [Theory]
        [InlineData((int)AntiCheatFact.FolderUnknown)]
        [InlineData((int)AntiCheatFact.FolderUnreadable)]
        public void FilesThatCantBeCheckedRefuseWithoutCallingItAntiCheat(int fact) =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.Unchecked),
                Decide(Good() with { AntiCheat = new AntiCheatVerdict(true, null, (AntiCheatFact)fact) }));

        [Theory]
        [InlineData((int)PresentApi.D3D9)]
        [InlineData((int)PresentApi.Other)]
        public void AnApiThisPhaseLacks(int api) =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.Api), Decide(Good() with { Api = (PresentApi)api }));

        [Fact]
        public void NoFramesYetWaits() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Wait), Decide(Good() with { Api = PresentApi.NoneYet }));

        [Fact]
        public void WithoutTheFrameCounterItGoesByTheLibrarysReport() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Load), Decide(Good() with { Api = PresentApi.NotCounted }));

        [Fact]
        public void NotOpenedYetAsksToOpen() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Open), Decide(Good() with { Opened = null, Is64Bit = null }));

        [Fact]
        public void CantBeOpened()
        {
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.CantOpen), Decide(Good() with { Opened = false }));
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.CantOpen), Decide(Good() with { Is64Bit = null }));
        }

        [Fact]
        public void ThirtyTwoBit() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.NotX64), Decide(Good() with { Is64Bit = false }));

        [Fact]
        public void AnotherLimiterIsAlreadyThere() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.OtherLimiter), Decide(Good() with { OtherLimiter = true }));

        [Fact]
        public void AFailedLoadIsNeverTriedAgain() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Refuse, LimiterReason.LoadFailed), Decide(Good() with { FailedBefore = LimiterReason.LoadFailed }));

        [Fact]
        public void TheApiFromTheFrameCounter()
        {
            Assert.Equal(PresentApi.NotCounted, LimiterDecision.ApiFrom(false, true, false, true));
            Assert.Equal(PresentApi.Dxgi, LimiterDecision.ApiFrom(true, true, false, true)); // DirectX games make kernel presents too
            Assert.Equal(PresentApi.D3D9, LimiterDecision.ApiFrom(true, false, true, true));
            Assert.Equal(PresentApi.Other, LimiterDecision.ApiFrom(true, false, false, true));
            Assert.Equal(PresentApi.NoneYet, LimiterDecision.ApiFrom(true, false, false, false));
        }

        [Fact]
        public void TheLibrarysReport()
        {
            static LimiterStatus S(LimiterState state, LimiterError error = LimiterError.None, ulong frames = 0) => new(state, error, 0, 1, frames, 0, 0, 0);
            Assert.Equal(new LimiterFront(LimiterShown.Hooked, 40), LimiterDecision.FromReport(S(LimiterState.Hooked, frames: 1), 40));
            // Hooked with no frame through the hook yet (a game that never calls Present): not limiting, the driver's limit stays.
            Assert.Equal(new LimiterFront(LimiterShown.Waiting), LimiterDecision.FromReport(S(LimiterState.Hooked), 40));
            Assert.False(LimiterDecision.FromReport(S(LimiterState.Hooked), 40).Limiting);
            Assert.Equal(new LimiterFront(LimiterShown.Waiting), LimiterDecision.FromReport(S(LimiterState.Loaded), 40));
            Assert.Equal(new LimiterFront(LimiterShown.Waiting), LimiterDecision.FromReport(S(LimiterState.None), 40));
            Assert.Equal(new LimiterFront(LimiterShown.Refused, 0, LimiterReason.Api), LimiterDecision.FromReport(S(LimiterState.Failed, LimiterError.NoDxgi), 40));
            Assert.Equal(new LimiterFront(LimiterShown.Refused, 0, LimiterReason.LibraryFailed), LimiterDecision.FromReport(S(LimiterState.Failed, LimiterError.Hook), 40));
            Assert.False(LimiterDecision.FromReport(S(LimiterState.Hooked, frames: 1), 0).Limiting); // passing straight through
        }

        // ── The tile's second line ───────────────────────────────

        [Theory]
        [InlineData((int)LimiterReason.SmartAppControl, "sac")]
        [InlineData((int)LimiterReason.AntiCheat, "ac")]
        [InlineData((int)LimiterReason.Unchecked, "no")]
        [InlineData((int)LimiterReason.CantOpen, "no")]
        [InlineData((int)LimiterReason.NotX64, "no")]
        [InlineData((int)LimiterReason.Api, "no")]
        [InlineData((int)LimiterReason.OtherLimiter, "no")]
        [InlineData((int)LimiterReason.LoadFailed, "no")]
        [InlineData((int)LimiterReason.LibraryFailed, "no")]
        [InlineData((int)LimiterReason.NotInBuild, null)]
        public void EachRefusalHasItsLine(int reason, string? code) =>
            Assert.Equal(code, FrameLimitLines.Code(new LimiterFront(LimiterShown.Refused, 0, (LimiterReason)reason)));

        [Fact]
        public void OnlyRefusalsHaveACode()
        {
            Assert.Null(FrameLimitLines.Code(new LimiterFront(LimiterShown.Hooked, 30)));
            Assert.Null(FrameLimitLines.Code(new LimiterFront(LimiterShown.Waiting)));
            Assert.Null(FrameLimitLines.Code(LimiterFront.Off));
        }

        [Fact]
        public void LinePrecedence()
        {
            Assert.Equal(FrameLimitLine.SmartAppControl, FrameLimitLines.Line(true, 30, "sac", notLimiting: true));
            Assert.Equal(FrameLimitLine.AntiCheat, FrameLimitLines.Line(true, 30, "ac", notLimiting: true));
            Assert.Equal(FrameLimitLine.CantLimit, FrameLimitLines.Line(true, 30, "no", notLimiting: true));
            Assert.Equal(FrameLimitLine.NotLimiting, FrameLimitLines.Line(true, 30, null, notLimiting: true));
            Assert.Equal(FrameLimitLine.None, FrameLimitLines.Line(true, 30, null, notLimiting: false));
            // Only over a game, with a limit on.
            Assert.Equal(FrameLimitLine.None, FrameLimitLines.Line(false, 30, "ac", notLimiting: true));
            Assert.Equal(FrameLimitLine.None, FrameLimitLines.Line(true, 0, "ac", notLimiting: true));
        }

        [Fact]
        public void SmartAppControlIsOnOnlyAtOne()
        {
            Assert.True(SmartAppControl.IsEnforcing(1));
            Assert.False(SmartAppControl.IsEnforcing(2)); // evaluation
            Assert.False(SmartAppControl.IsEnforcing(0));
            Assert.False(SmartAppControl.IsEnforcing(null));
            Assert.False(SmartAppControl.IsEnforcing("1"));
        }
    }
}
