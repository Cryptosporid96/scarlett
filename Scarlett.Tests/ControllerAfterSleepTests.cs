using Scarlett.Services;
using Scarlett.Services.Devices;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The controller after a sleep with a Steam game frozen: what Steam's controller log says (SteamInputLogLines), whether
    /// a resumed game still needs the controller reconnected (ControllerReturnRules), and when a Legion's failed
    /// switch-on is tried again (LegionSwitchOnRetry). Log lines as a Legion Go 2 wrote them on 2026-12-13.
    /// </summary>
    public sealed class ControllerAfterSleepTests
    {
        private const string Activation = "[2026-12-13 18:15:28] Queueing activation for controller: 0 app: 1796470";
        private const string ClosedAfterFailure = "[2026-12-13 18:39:50] Controller device closed after hid_read failure";
        private const string PollOff = "[2026-12-13 18:39:50] Controller PollState Changed from 1 to 0";
        private const string Found = "[2026-12-13 18:40:25] Local Device Found";
        private const string DeviceOpened = "[2026-12-13 18:40:25] !! Steam controller device opened for index 0.";
        private const string PollOn = "[2026-12-13 18:40:25] Controller PollState Changed from 0 to 1";

        private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

        // ── Steam's log ─────────────────────────────────────────────────

        [Fact]
        public void AnActivationAloneIsNotTheControllerOpened()
        {
            // Steam writes it at every focus change to the game, with no device change.
            var text = Lines(Activation);
            Assert.False(SteamInputLogLines.ShowsOpened(text));
            Assert.True(SteamInputLogLines.ShowsActivation(text, "1796470"));
            Assert.False(SteamInputLogLines.ShowsActivation(text, "1145360"));
        }

        [Fact]
        public void PollStateZeroToOneIsTheControllerOpened()
        {
            Assert.True(SteamInputLogLines.ShowsOpened(Lines(Found, DeviceOpened, PollOn)));
            Assert.True(SteamInputLogLines.IsOpened(PollOn));
            // The lines before it don't count on their own.
            Assert.False(SteamInputLogLines.ShowsOpened(Lines(Found, DeviceOpened)));
        }

        [Fact]
        public void ClosedLinesAreTheControllerLost()
        {
            Assert.True(SteamInputLogLines.IsClosed(ClosedAfterFailure));
            Assert.True(SteamInputLogLines.IsClosed(PollOff));
            Assert.False(SteamInputLogLines.IsOpened(PollOff));
            Assert.False(SteamInputLogLines.IsClosed(PollOn));
            Assert.True(SteamInputLogLines.ShowsClosed(Lines(Activation, ClosedAfterFailure)));
            Assert.False(SteamInputLogLines.ShowsClosed(Lines(Activation, Found, PollOn)));
        }

        [Fact]
        public void ActivationAppIsReadFromItsLineOnly()
        {
            Assert.Equal("1796470", SteamInputLogLines.ActivationApp(Activation));
            Assert.Null(SteamInputLogLines.ActivationApp(PollOn));
            Assert.Null(SteamInputLogLines.ActivationApp(""));
        }

        [Fact]
        public void WindowsLineEndingsReadTheSame()
        {
            var text = string.Join("\r\n", Activation, PollOn) + "\r\n";
            Assert.True(SteamInputLogLines.ShowsOpened(text));
            Assert.True(SteamInputLogLines.ShowsActivation(text, "1796470"));
        }

        // ── Whether to reconnect ────────────────────────────────────────

        [Fact]
        public void BackInFrontNeedsNoReconnect()
        {
            Assert.Equal(ControllerReturnRules.Return.InFront, ControllerReturnRules.Decide(true, false, null));
            Assert.Equal(ControllerReturnRules.Return.InFront, ControllerReturnRules.Decide(true, true, TimeSpan.FromMilliseconds(380)));
        }

        [Fact]
        public void SteamOpeningItAfterTheThawNeedsNoReconnect()
        {
            Assert.Equal(ControllerReturnRules.Return.SteamFound, ControllerReturnRules.Decide(false, true, null));
            // Scarlett's own sighting came after the thaw: that is the arrival Steam logged.
            Assert.Equal(ControllerReturnRules.Return.SteamFound, ControllerReturnRules.Decide(false, true, TimeSpan.FromMilliseconds(-900)));
            // Long before the thaw (the sleep before last, say): not this arrival.
            Assert.Equal(ControllerReturnRules.Return.SteamFound, ControllerReturnRules.Decide(false, true, TimeSpan.FromMinutes(20)));
        }

        [Fact]
        public void SteamsLineForAnArrivalJustBeforeTheThawIsLate()
        {
            // The Go 2 at 18:40: back at 24.79, thawed at 25.17, Steam's line stamped 25.
            Assert.Equal(ControllerReturnRules.Return.SteamLate, ControllerReturnRules.Decide(false, true, TimeSpan.FromMilliseconds(380)));
        }

        [Fact]
        public void TheLagWindowsEdges()
        {
            Assert.Equal(ControllerReturnRules.Return.SteamLate, ControllerReturnRules.Decide(false, true, ControllerReturnRules.SteamLogLag));
            Assert.Equal(ControllerReturnRules.Return.SteamFound,
                ControllerReturnRules.Decide(false, true, ControllerReturnRules.SteamLogLag + TimeSpan.FromMilliseconds(1)));
            Assert.Equal(ControllerReturnRules.Return.SteamLate, ControllerReturnRules.Decide(false, true, TimeSpan.FromMilliseconds(1)));
            // At the thaw itself it isn't before it.
            Assert.Equal(ControllerReturnRules.Return.SteamFound, ControllerReturnRules.Decide(false, true, TimeSpan.Zero));
            Assert.Equal(TimeSpan.FromSeconds(3), ControllerReturnRules.SteamLogLag);
        }

        [Fact]
        public void NoSignOfTheControllerComingBackReconnects()
        {
            Assert.Equal(ControllerReturnRules.Return.Reconnect, ControllerReturnRules.Decide(false, false, null));
            Assert.Equal(ControllerReturnRules.Return.Reconnect, ControllerReturnRules.Decide(false, false, TimeSpan.FromMilliseconds(380)));
        }

        // ── Whose controller Steam opened ───────────────────────────────

        private const string TypeBuiltIn = "  type: 17ef 61eb";
        private const string TypeOther = "  type: 2dc8 310b";
        private static bool Go2(ushort vid, ushort pid) => vid == 0x17EF && pid == 0x61EB;

        [Fact]
        public void TheDeviceSteamFoundIsReadFromItsTypeLine()
        {
            Assert.Equal(((ushort)0x17EF, (ushort)0x61EB), SteamInputLogLines.FoundDevice(TypeBuiltIn));
            Assert.Equal(((ushort)0x2DC8, (ushort)0x310B), SteamInputLogLines.FoundDevice(TypeOther + "\r"));
            Assert.Null(SteamInputLogLines.FoundDevice(Found));
            Assert.Null(SteamInputLogLines.FoundDevice("  path: sdl://17"));
            Assert.Null(SteamInputLogLines.FoundDevice("[2026-12-13 18:40:25] SDL Mapping for 17ef/61eb: 0300fa67"));
        }

        [Fact]
        public void AnotherControllersOpeningIsNotTheBuiltInOneBack()
        {
            Assert.True(SteamInputLogLines.ShowsOpened(Lines(Found, TypeBuiltIn, DeviceOpened, PollOn), Go2));
            Assert.False(SteamInputLogLines.ShowsOpened(Lines(Found, TypeOther, DeviceOpened, PollOn), Go2));
            // The other pad first, then the built-in one: the built-in one's opening counts.
            Assert.True(SteamInputLogLines.ShowsOpened(Lines(Found, TypeOther, DeviceOpened, PollOn, Found, TypeBuiltIn, DeviceOpened, PollOn), Go2));
            Assert.False(SteamInputLogLines.ShowsOpened(Lines(Found, TypeBuiltIn, DeviceOpened, Found, TypeOther, DeviceOpened, PollOn), Go2));
            // No device named before it (the mark fell in between): nothing says whose it is, so it counts.
            Assert.True(SteamInputLogLines.ShowsOpened(Lines(DeviceOpened, PollOn), Go2));
            // Without a check every opening counts, as before.
            Assert.True(SteamInputLogLines.ShowsOpened(Lines(Found, TypeOther, DeviceOpened, PollOn)));
            // The opening that wasn't counted is named, for the log.
            Assert.False(SteamInputLogLines.ShowsOpened(Lines(Found, TypeOther, DeviceOpened, PollOn), Go2, out var other));
            Assert.Equal(((ushort)0x2DC8, (ushort)0x310B), other);
            Assert.True(SteamInputLogLines.ShowsOpened(Lines(Found, TypeBuiltIn, DeviceOpened, PollOn), Go2, out other));
            Assert.Null(other);
        }

        // ── A Legion's switch-on tried again ────────────────────────────

        private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

        [Fact]
        public void NothingFailedNothingToLookAt()
        {
            var retry = new LegionSwitchOnRetry();
            Assert.False(retry.Notice());
            Assert.Equal(LegionSwitchOnRetry.Kind.Skip, retry.Next(At(0), flagThere: true, xboxMode: true).Kind);
        }

        [Fact]
        public void AFailureThenANoticeInXboxModeTries()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            Assert.True(retry.Notice());
            Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(0), flagThere: true, xboxMode: true).Kind);
            Assert.Equal(1, retry.Tries);
            retry.Tried(on: true);
            Assert.False(retry.Failed);
            Assert.False(retry.LookEnded());
            Assert.False(retry.Notice());
        }

        [Fact]
        public void NotInXboxModeWaitsForTheNextNotice()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            Assert.True(retry.Notice());
            var step = retry.Next(At(0), flagThere: true, xboxMode: false);
            Assert.Equal(LegionSwitchOnRetry.Kind.Skip, step.Kind);
            Assert.Contains("Xbox mode", step.Why);
            Assert.Equal(0, retry.Tries);
            Assert.False(retry.LookEnded());
            // The controller switched back to Xbox mode: Windows says devices changed.
            Assert.True(retry.Notice());
            Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(1), flagThere: true, xboxMode: true).Kind);
        }

        [Fact]
        public void ANoticeDuringALookIsLookedAtWhenItEnds()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            Assert.True(retry.Notice());
            Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(0), flagThere: true, xboxMode: true).Kind);
            // Came while the try ran: not a second look at once.
            Assert.False(retry.Notice());
            retry.Tried(on: false);
            Assert.True(retry.LookEnded());
            // The look again, spaced from the try before.
            var step = retry.Next(At(1), flagThere: true, xboxMode: true);
            Assert.Equal(LegionSwitchOnRetry.Kind.Wait, step.Kind);
            Assert.Equal(TimeSpan.FromSeconds(2), step.Wait);
            Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(3), flagThere: true, xboxMode: true).Kind);
            retry.Tried(on: true);
            Assert.False(retry.LookEnded());
        }

        [Fact]
        public void ANoticeDuringALookThatWorkedIsDropped()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            Assert.True(retry.Notice());
            retry.Next(At(0), flagThere: true, xboxMode: true);
            Assert.False(retry.Notice());
            retry.Tried(on: true);
            Assert.False(retry.LookEnded());
        }

        [Fact]
        public void SwitchingOffClearsTheFailure()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            retry.SwitchingOff();
            Assert.False(retry.Failed);
            Assert.False(retry.Notice());
        }

        [Fact]
        public void SwitchingOffDuringALookStopsIt()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            Assert.True(retry.Notice());
            retry.SwitchingOff();
            Assert.Equal(LegionSwitchOnRetry.Kind.Skip, retry.Next(At(0), flagThere: true, xboxMode: true).Kind);
            Assert.False(retry.Notice());
            Assert.False(retry.LookEnded());
        }

        [Fact]
        public void AFlagThatIsGoneEndsTheRetry()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            Assert.True(retry.Notice());
            Assert.Equal(LegionSwitchOnRetry.Kind.Skip, retry.Next(At(0), flagThere: false, xboxMode: true).Kind);
            Assert.False(retry.Failed);
        }

        [Fact]
        public void TriesAreSpacedApart()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            Assert.True(retry.Notice());
            Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(10), flagThere: true, xboxMode: true).Kind);
            retry.Tried(on: false);
            Assert.False(retry.LookEnded());
            Assert.True(retry.Notice());
            var step = retry.Next(At(10.5), flagThere: true, xboxMode: true);
            Assert.Equal(LegionSwitchOnRetry.Kind.Wait, step.Kind);
            Assert.Equal(TimeSpan.FromSeconds(2.5), step.Wait);
            Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(10) + LegionSwitchOnRetry.Spacing, flagThere: true, xboxMode: true).Kind);
        }

        [Fact]
        public void TriesStopAtTheBound()
        {
            var retry = new LegionSwitchOnRetry();
            retry.SwitchOnFailed();
            for (int i = 0; i < LegionSwitchOnRetry.MaxTries; i++)
            {
                Assert.True(retry.Notice());
                Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(i * 10), flagThere: true, xboxMode: true).Kind);
                retry.Tried(on: false);
                Assert.False(retry.LookEnded());
            }
            Assert.Equal(LegionSwitchOnRetry.MaxTries, retry.Tries);
            Assert.True(retry.Notice());
            var step = retry.Next(At(1000), flagThere: true, xboxMode: true);
            Assert.Equal(LegionSwitchOnRetry.Kind.Skip, step.Kind);
            Assert.StartsWith("gave up", step.Why);
            Assert.False(retry.LookEnded());
            Assert.False(retry.Notice());

            // A new failed switch-on (the next sleep's) starts over.
            retry.SwitchOnFailed();
            Assert.Equal(0, retry.Tries);
            Assert.True(retry.Notice());
            Assert.Equal(LegionSwitchOnRetry.Kind.Try, retry.Next(At(2000), flagThere: true, xboxMode: true).Kind);
        }
    }
}
