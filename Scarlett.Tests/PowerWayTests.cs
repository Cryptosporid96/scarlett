using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class PowerWayTests
    {
        private static readonly DateTime Now = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(PowerWay.Manual, "manual")]
        [InlineData(PowerWay.Dynamic, "dynamic")]
        [InlineData(PowerWay.BatteryLife, "battery")]
        public void IdsRoundTrip(PowerWay way, string id)
        {
            Assert.Equal(id, PowerWays.Id(way));
            Assert.Equal(way, PowerWays.Parse(id));
        }

        [Theory]
        [InlineData((string?)null)]
        [InlineData("")]
        [InlineData("turbo")]
        [InlineData("Dynamic ")]
        public void AnythingUnknownIsManual(string? id) => Assert.Equal(PowerWay.Manual, PowerWays.Parse(id));

        [Fact]
        public void ManualAndDynamicResolveToThemselves()
        {
            foreach (bool battery in new[] { true, false })
            {
                Assert.Equal(PowerWay.Manual, PowerWays.Resolve(PowerWay.Manual, battery, Now.AddHours(1), Now));
                Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.Dynamic, battery, null, Now));
            }
        }

        [Fact]
        public void BatteryLifeWithAnEndTimeAheadStays() =>
            Assert.Equal(PowerWay.BatteryLife, PowerWays.Resolve(PowerWay.BatteryLife, true, Now.AddMinutes(1), Now));

        [Fact]
        public void BatteryLifeWithNoEndTimeOrOneThatPassedIsDynamic()
        {
            Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.BatteryLife, true, null, Now));
            Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.BatteryLife, true, Now, Now));
            Assert.Equal(PowerWay.Dynamic, PowerWays.Resolve(PowerWay.BatteryLife, true, Now.AddMinutes(-1), Now));
        }

        [Fact]
        public void BatteryLifePluggedInIsManual() =>
            Assert.Equal(PowerWay.Manual, PowerWays.Resolve(PowerWay.BatteryLife, false, Now.AddHours(1), Now));

        [Theory]
        // frame times and battery: every way.
        [InlineData(PowerWay.Manual, true, true, PowerWay.Dynamic)]
        [InlineData(PowerWay.Dynamic, true, true, PowerWay.BatteryLife)]
        [InlineData(PowerWay.BatteryLife, true, true, PowerWay.Manual)]
        // frame times, plugged in: no Battery life.
        [InlineData(PowerWay.Manual, false, true, PowerWay.Dynamic)]
        [InlineData(PowerWay.Dynamic, false, true, PowerWay.Manual)]
        [InlineData(PowerWay.BatteryLife, false, true, PowerWay.Manual)]
        // no frame times, battery: no Dynamic.
        [InlineData(PowerWay.Manual, true, false, PowerWay.BatteryLife)]
        [InlineData(PowerWay.Dynamic, true, false, PowerWay.BatteryLife)]
        [InlineData(PowerWay.BatteryLife, true, false, PowerWay.Manual)]
        // no frame times, plugged in: nothing to switch to.
        [InlineData(PowerWay.Manual, false, false, PowerWay.Manual)]
        [InlineData(PowerWay.Dynamic, false, false, PowerWay.Manual)]
        [InlineData(PowerWay.BatteryLife, false, false, PowerWay.Manual)]
        public void NextCyclesThroughTheWaysOffered(PowerWay current, bool onBattery, bool frames, PowerWay expected) =>
            Assert.Equal(expected, PowerWays.Next(current, onBattery, frames));

        // way, control, gameRunning, frozen, gameInFront, awake, frames
        [Theory]
        [InlineData(PowerWay.Manual, true, true, false, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.Dynamic, false, true, false, true, true, true, PowerWayState.Off)]   // not in control
        [InlineData(PowerWay.Dynamic, true, false, false, true, true, true, PowerWayState.Off)]   // no game
        [InlineData(PowerWay.Dynamic, true, true, true, true, true, true, PowerWayState.Off)]     // frozen
        [InlineData(PowerWay.Dynamic, true, true, false, true, true, false, PowerWayState.Off)]   // no frame times
        [InlineData(PowerWay.Dynamic, true, true, false, false, true, true, PowerWayState.Hold)]  // not in front
        [InlineData(PowerWay.Dynamic, true, true, false, true, false, true, PowerWayState.Hold)]  // going to sleep
        [InlineData(PowerWay.Dynamic, true, true, false, true, true, true, PowerWayState.Run)]
        [InlineData(PowerWay.BatteryLife, false, true, false, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.BatteryLife, true, false, false, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.BatteryLife, true, true, true, true, true, true, PowerWayState.Off)]
        [InlineData(PowerWay.BatteryLife, true, true, false, false, true, true, PowerWayState.Hold)]
        [InlineData(PowerWay.BatteryLife, true, true, false, true, false, false, PowerWayState.Hold)]
        [InlineData(PowerWay.BatteryLife, true, true, false, true, true, true, PowerWayState.Run)]
        [InlineData(PowerWay.BatteryLife, true, true, false, true, true, false, PowerWayState.Run)]  // runs without frame times
        [InlineData(PowerWay.Manual, true, true, false, true, true, false, PowerWayState.Off)]
        public void StateFollowsTheRules(PowerWay way, bool control, bool gameRunning, bool frozen, bool gameInFront, bool awake,
            bool frames, PowerWayState expected) =>
            Assert.Equal(expected, PowerWays.State(way, control, gameRunning, frozen, gameInFront, awake, frames));

        [Theory]
        [InlineData(60, 120, 60)]   // a frame limit wins over the screen
        [InlineData(0, 144, 144)]   // no frame limit: the screen
        [InlineData(0, 0, 60)]      // neither known
        [InlineData(-1, -1, 60)]
        public void HighestTarget(int frameLimit, int refreshHz, int expected) =>
            Assert.Equal(expected, DynamicTarget.Highest(frameLimit, refreshHz));

        [Fact]
        public void TheTargetStartsAt60ButStepsUpToTheScreensRate()
        {
            // No frame limit on a 120 Hz screen: starts at 60, and Right goes on to 120.
            int target = DynamicTarget.Effective(0, 0, 120);
            Assert.Equal(60, target);
            for (int i = 0; i < 20; i++) target = DynamicTarget.Stepped(target, 1, DynamicTarget.Highest(0, 120));
            Assert.Equal(120, target);
            for (int i = 0; i < 30; i++) target = DynamicTarget.Stepped(target, -1, DynamicTarget.Highest(0, 120));
            Assert.Equal(30, target);
        }

        [Theory]
        [InlineData(0, 0, 120, 60)]    // never chosen, no frame limit: 60 fps, not the screen's 120
        [InlineData(0, 0, 144, 60)]
        [InlineData(0, 0, 48, 48)]     // a screen below 60 Hz: its refresh rate
        [InlineData(0, 0, 0, 60)]      // nothing known
        [InlineData(0, 40, 120, 40)]   // never chosen, with a frame limit: the limit
        [InlineData(0, 90, 120, 90)]
        [InlineData(0, 120, 120, 60)]  // a limit at the screen's rate limits nothing the screen doesn't: 60 fps (the Ally, driver limit left at 120)
        [InlineData(0, 144, 120, 60)]  // or above it
        [InlineData(0, 60, 60, 60)]
        [InlineData(0, 48, 48, 48)]    // a 48 Hz screen with a limit at 48: its rate
        [InlineData(0, 120, 0, 120)]   // the screen's rate not known: the limit counts
        [InlineData(100, 120, 120, 100)] // a chosen target under such a limit is kept, up to the limit
        [InlineData(45, 0, 120, 45)]   // a target the player chose is kept
        [InlineData(100, 0, 120, 100)] // also above 60
        [InlineData(90, 60, 120, 60)]  // above the frame limit: the limit
        [InlineData(10, 0, 120, 30)]   // saved below the lowest: the lowest
        [InlineData(25, 0, 120, 30)]
        [InlineData(45, 0, 15, 15)]    // a refresh rate below the lowest: that rate
        [InlineData(0, 15, 0, 15)]
        [InlineData(0, 24, 120, 24)]   // a frame limit below the lowest: the limit, and no lower
        [InlineData(20, 24, 120, 24)]
        public void EffectiveTarget(int saved, int frameLimit, int refreshHz, int expected) =>
            Assert.Equal(expected, DynamicTarget.Effective(saved, frameLimit, refreshHz));

        [Theory]
        [InlineData(57, 1, 120, 60)]    // off the grid: snaps to the next multiple up
        [InlineData(57, -1, 120, 55)]   // and down
        [InlineData(60, 1, 120, 65)]
        [InlineData(60, -1, 120, 55)]
        [InlineData(30, -1, 120, 30)]   // stops at the lowest
        [InlineData(32, -1, 120, 30)]
        [InlineData(35, -1, 120, 30)]
        [InlineData(24, -1, 24, 24)]    // a frame limit below the lowest: it stays there
        [InlineData(24, 1, 24, 24)]
        [InlineData(120, 1, 120, 120)]  // stops at the highest
        [InlineData(140, 1, 144, 144)]  // a highest that is not a multiple of 5 is a stop
        [InlineData(144, -1, 144, 140)]
        [InlineData(144, 1, 144, 144)]
        [InlineData(55, 1, 59, 59)]
        [InlineData(45, 0, 120, 45)]
        [InlineData(30, 1, 15, 15)]     // highest below the lowest: highest
        public void SteppedTarget(int current, int dir, int highest, int expected) =>
            Assert.Equal(expected, DynamicTarget.Stepped(current, dir, highest));

        // ── The control paths around the rule ───────────────────────────

        [Fact]
        public void AFrozenGameGivesTheLimitBackAndSleepHoldsIt()
        {
            // Frozen by Quick Resume: Off, so the profile's own limit applies again (7 W over Home with frozen games, as before).
            Assert.Equal(PowerWayState.Off, PowerWays.State(PowerWay.Dynamic, true, true, frozen: true, true, true, true));
            Assert.Equal(PowerWayState.Off, PowerWays.State(PowerWay.BatteryLife, true, true, frozen: true, true, true, true));
            // On the way to sleep, and with the shell or another program in front: the last limit stays.
            Assert.Equal(PowerWayState.Hold, PowerWays.State(PowerWay.Dynamic, true, true, false, true, awake: false, true));
            Assert.Equal(PowerWayState.Hold, PowerWays.State(PowerWay.BatteryLife, true, true, false, true, awake: false, true));
            Assert.Equal(PowerWayState.Hold, PowerWays.State(PowerWay.Dynamic, true, true, false, gameInFront: false, true, true));
        }

        [Theory]
        [InlineData(true, false, true)]
        [InlineData(true, true, false)]    // a safe start: the trace never runs, whatever the setup says
        [InlineData(false, false, false)]
        [InlineData(null, false, false)]   // nobody has asked yet
        [InlineData(null, true, false)]
        public void FramesAreUsableOnlyWithAccessAndNotOnASafeStart(bool? mayTrace, bool safeStart, bool expected) =>
            Assert.Equal(expected, PowerWays.FramesUsable(mayTrace, safeStart));

        [Fact]
        public void OnASafeStartDynamicIsOffAndNotOfferedAndBatteryLifeStillRuns()
        {
            bool frames = PowerWays.FramesUsable(mayTrace: true, safeStart: true);
            Assert.Equal(PowerWayState.Off, PowerWays.State(PowerWay.Dynamic, true, true, false, true, true, frames));
            Assert.Equal(PowerWayState.Run, PowerWays.State(PowerWay.BatteryLife, true, true, false, true, true, frames));
            Assert.Equal(PowerWay.BatteryLife, PowerWays.Next(PowerWay.Manual, onBattery: true, frames));
            Assert.Equal(PowerWay.Manual, PowerWays.Next(PowerWay.Manual, onBattery: false, frames));
            // And no trace is asked for, though Battery life runs.
            Assert.False(PowerWays.TraceWanted(PowerWayState.Run, frames));
        }

        [Theory]
        [InlineData(PowerWayState.Run, true, true)]
        [InlineData(PowerWayState.Run, false, false)]   // Battery life from its ceiling alone
        [InlineData(PowerWayState.Hold, true, false)]   // behind the shell, going to sleep
        [InlineData(PowerWayState.Off, true, false)]    // stopped: Manual, no game, frozen, not in control
        public void TheTraceIsWantedOnlyWhileAWayRunsOnFrameTimes(PowerWayState state, bool frames, bool expected) =>
            Assert.Equal(expected, PowerWays.TraceWanted(state, frames));

        [Theory]
        [InlineData(12, 12, 2.0, 1.5, true)]
        [InlineData(12, 12, 1.0, 1.5, false)]   // written, but the frame rate read is still the old limit's
        [InlineData(16, 12, 9.0, 1.5, false)]   // chosen, not applied yet: the rule waits
        [InlineData(12, 12, 2.0, 3.0, false)]   // a helper's write needs longer
        [InlineData(12, 12, 3.0, 3.0, true)]
        public void TheRuleDecidesOncePerWrite(int chosen, int applied, double sinceWrite, double settle, bool expected) =>
            Assert.Equal(expected, PowerWays.MayDecide(chosen, applied, TimeSpan.FromSeconds(sinceWrite), TimeSpan.FromSeconds(settle)));

        // ── The state with its reason ───────────────────────────────────

        private static (PowerWayState, WayReason) Status(PowerWay way = PowerWay.Dynamic, bool control = true, bool game = true, bool frozen = false,
            bool inFront = true, bool awake = true, bool frames = true, bool ran = true, bool shell = false, bool applied = true) =>
            PowerWays.Status(way, control, game, frozen, inFront, awake, frames, ran, shell, applied);

        [Fact]
        public void AWayHoldsWhileItsLimitIsNotApplied()
        {
            // The chip is not at the limit asked for: a way that would run holds, with that reason.
            Assert.Equal((PowerWayState.Hold, WayReason.LimitNotApplied), Status(applied: false));
            Assert.Equal((PowerWayState.Hold, WayReason.LimitNotApplied), Status(way: PowerWay.BatteryLife, frames: false, applied: false));
            // Also for a game that has only just come to the front: the limit it starts from is asked for and held.
            Assert.Equal((PowerWayState.Hold, WayReason.LimitNotApplied), Status(ran: false, applied: false));
            // Every other reason for not running comes first.
            Assert.Equal((PowerWayState.Off, WayReason.Frozen), Status(frozen: true, applied: false));
            Assert.Equal((PowerWayState.Off, WayReason.NoFrameTimes), Status(frames: false, applied: false));
            Assert.Equal((PowerWayState.Hold, WayReason.ScarlettInFront), Status(inFront: false, shell: true, applied: false));
            Assert.Equal((PowerWayState.Hold, WayReason.Sleep), Status(awake: false, applied: false));
            Assert.Equal((PowerWayState.Off, WayReason.NotYetInFront), Status(inFront: false, ran: false, applied: false));
            Assert.Equal("hold (the limit is not applied)", PowerWays.Say(PowerWayState.Hold, WayReason.LimitNotApplied));
        }

        [Fact]
        public void EveryStateHasItsReason()
        {
            Assert.Equal((PowerWayState.Run, WayReason.Running), Status());
            Assert.Equal((PowerWayState.Off, WayReason.Manual), Status(way: PowerWay.Manual));
            Assert.Equal((PowerWayState.Off, WayReason.NoControl), Status(control: false));
            Assert.Equal((PowerWayState.Off, WayReason.NoGame), Status(game: false));
            Assert.Equal((PowerWayState.Off, WayReason.Frozen), Status(frozen: true));
            Assert.Equal((PowerWayState.Off, WayReason.NoFrameTimes), Status(frames: false));
            Assert.Equal((PowerWayState.Run, WayReason.Running), Status(way: PowerWay.BatteryLife, frames: false));
            Assert.Equal((PowerWayState.Hold, WayReason.ScarlettInFront), Status(inFront: false, shell: true));
            Assert.Equal((PowerWayState.Hold, WayReason.OtherInFront), Status(inFront: false));
            Assert.Equal((PowerWayState.Hold, WayReason.Sleep), Status(awake: false));
            Assert.Equal((PowerWayState.Hold, WayReason.Sleep), Status(inFront: false, awake: false, shell: true));
        }

        [Fact]
        public void UntilTheWayHasRunAGameBehindHomeIsOffNotHeld()
        {
            // A way saved, the game running behind Home, never in front since: the profile's own limit and plan stay.
            Assert.Equal((PowerWayState.Off, WayReason.NotYetInFront), Status(inFront: false, shell: true, ran: false));
            Assert.Equal((PowerWayState.Off, WayReason.NotYetInFront), Status(way: PowerWay.BatteryLife, inFront: false, ran: false));
            Assert.Equal((PowerWayState.Off, WayReason.NotYetInFront), Status(awake: false, ran: false));
            // In front: it runs, whether or not it has before.
            Assert.Equal((PowerWayState.Run, WayReason.Running), Status(ran: false));
            // Once it has run, leaving the front holds the limit it last chose.
            Assert.Equal((PowerWayState.Hold, WayReason.ScarlettInFront), Status(inFront: false, shell: true, ran: true));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void StatusAgreesWithStateOnceTheWayHasRun(bool shell)
        {
            foreach (var way in new[] { PowerWay.Manual, PowerWay.Dynamic, PowerWay.BatteryLife })
                for (int bits = 0; bits < 64; bits++)
                {
                    bool control = (bits & 1) != 0, game = (bits & 2) != 0, frozen = (bits & 4) != 0, inFront = (bits & 8) != 0, awake = (bits & 16) != 0, frames = (bits & 32) != 0;
                    Assert.Equal(PowerWays.State(way, control, game, frozen, inFront, awake, frames),
                        PowerWays.Status(way, control, game, frozen, inFront, awake, frames, ran: true, shell).State);
                }
        }

        [Fact]
        public void WhyAWayLeftWhenTheProfileInUseIsManual()
        {
            // The game was frozen: it is no longer the running game, so Home's profile (Manual) is the one in use.
            Assert.Equal(WayReason.Frozen, PowerWays.WhyLeft(hadGame: true, frozen: true, sameGame: false));
            // Closed, or another game took over: the profile in use now is simply on Manual.
            Assert.Equal(WayReason.Manual, PowerWays.WhyLeft(hadGame: true, frozen: false, sameGame: false));
            // Still the same game: its profile was put on Manual (a limit chosen by hand, X on the tile).
            Assert.Equal(WayReason.Manual, PowerWays.WhyLeft(hadGame: true, frozen: false, sameGame: true));
            Assert.Equal(WayReason.Manual, PowerWays.WhyLeft(hadGame: false, frozen: false, sameGame: false));
        }

        [Fact]
        public void TheLogNamesTheStateAndWhy()
        {
            Assert.Equal("running", PowerWays.Say(PowerWayState.Run, WayReason.Running));
            Assert.Equal("hold (Scarlett in front)", PowerWays.Say(PowerWayState.Hold, WayReason.ScarlettInFront));
            Assert.Equal("hold (another program in front)", PowerWays.Say(PowerWayState.Hold, WayReason.OtherInFront));
            Assert.Equal("off (game frozen)", PowerWays.Say(PowerWayState.Off, WayReason.Frozen));
            Assert.Equal("off (the game has not been in front yet)", PowerWays.Say(PowerWayState.Off, WayReason.NotYetInFront));
            // Every reason but Running has words.
            foreach (WayReason why in Enum.GetValues<WayReason>())
                if (why != WayReason.Running) Assert.Contains("(", PowerWays.Say(PowerWayState.Off, why));
        }
    }
}
