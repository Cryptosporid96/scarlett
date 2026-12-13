using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A Legion Go's power limit put in force and recovered when the firmware stops taking it (a Go 2 after a resume from
    /// hibernate kept reading 35 / 37 / 45 W in Custom mode whatever was written).
    /// </summary>
    public sealed class LegionLimitRecoveryTests
    {
        private static readonly DateTime Start = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);

        /// <summary>
        /// A firmware behind the helper's protocol, with a clock that the waits move on. Healthy unless told otherwise:
        /// <see cref="Lag"/> reports the old limits in the "watts" answer and the new ones to a read a second later;
        /// <see cref="Latched"/> takes no write in Custom mode, and entering Custom from another mode puts the Custom rows'
        /// top (35 / 37 / 45 W) in force first; <see cref="CurableByMode"/> clears the latch when Custom mode is left;
        /// <see cref="RestartCures"/> clears it when the helper is started again.
        /// </summary>
        private sealed class FakeFirmware
        {
            internal DateTime Now = Start;
            internal uint Mode = LenovoFirmware.ModeCustom;
            internal uint Spl = 7, Sppt = 7, Fppt = 7, Full;
            internal bool Lag, Latched, CurableByMode, RestartCures;
            /// <summary>Answers this many requests in all, then none.</summary>
            internal int? SilentAfter;
            internal readonly List<string> Requests = new();
            internal readonly List<double> Seconds = new();
            /// <summary>"watts" requests that entered Custom mode from another mode.</summary>
            internal int CustomEntries;
            internal int Restarts;
            private uint? _pending;
            private DateTime _pendingAt;

            internal static FakeFirmware Healthy(uint watts = 7) => new() { Spl = watts, Sppt = watts, Fppt = watts };
            internal static FakeFirmware LatchedOn(bool curableByMode) =>
                new() { Latched = true, CurableByMode = curableByMode, Spl = 35, Sppt = 37, Fppt = 45 };

            internal string? Call(string request)
            {
                Requests.Add(request);
                Seconds.Add((Now - Start).TotalSeconds);
                if (SilentAfter is int n && Requests.Count > n) return null;
                var words = request.Split(' ');
                switch (words[0])
                {
                    case "state":
                        if (_pending is uint pending && Now - _pendingAt >= TimeSpan.FromSeconds(1))
                        {
                            Spl = Sppt = Fppt = pending;
                            _pending = null;
                        }
                        return $"ok state mode {Mode} spl {Spl} sppt {Sppt} fppt {Fppt} full {Full}";
                    case "mode":
                        uint to = uint.Parse(words[1]);
                        if (Mode == LenovoFirmware.ModeCustom && CurableByMode) Latched = false;
                        Mode = to;
                        // Lenovo's own mode brings its own limits (a Go 2's Quiet: 7 W sustained, 15 W and 20 W boosts).
                        (Spl, Sppt, Fppt) = to switch { 1 => (7u, 15u, 20u), 2 => (15u, 20u, 25u), _ => (20u, 25u, 30u) };
                        return $"ok mode now {Mode}";
                    case "watts":
                        uint watts = uint.Parse(words[1]);
                        uint was = Mode;
                        if (Mode != LenovoFirmware.ModeCustom)
                        {
                            Mode = LenovoFirmware.ModeCustom;
                            CustomEntries++;
                            (Spl, Sppt, Fppt) = (35u, 37u, 45u);
                        }
                        if (!Latched)
                        {
                            if (Lag) { _pending = watts; _pendingAt = Now; }
                            else Spl = Sppt = Fppt = watts;
                        }
                        return $"ok watts asked {watts} was {was} spl {Spl} sppt {Sppt} fppt {Fppt}";
                }
                return "error unknown request";
            }

            internal void Wait(int ms) => Now = Now.AddMilliseconds(ms);

            /// <summary>The clock at <paramref name="seconds"/> after the start, unless the waits already took it past.</summary>
            internal void At(double seconds)
            {
                var at = Start.AddSeconds(seconds);
                if (at > Now) Now = at;
            }

            internal bool Restart()
            {
                Restarts++;
                if (RestartCures) Latched = false;
                return true;
            }

            internal void Clear()
            {
                Requests.Clear();
                Seconds.Clear();
            }

            internal int Count(string verb) => Requests.Count(r => r.StartsWith(verb + " ", StringComparison.Ordinal));
        }

        private sealed class Rig
        {
            internal readonly FakeFirmware Firmware;
            internal readonly List<string> Log = new();
            internal readonly LegionLimitRecovery Recovery;

            internal Rig(FakeFirmware firmware)
            {
                Firmware = firmware;
                Recovery = new LegionLimitRecovery(firmware.Call, firmware.Wait, () => firmware.Now, Log.Add);
            }

            internal LimitResult Put(int target = 7, uint fallback = LenovoFirmware.ModeQuiet, bool verify = false,
                Func<bool>? superseded = null, Func<bool>? restart = null) =>
                Recovery.Put(target, fallback, verify, superseded ?? (() => false), restart);
        }

        [Fact]
        public void AWriteTheFirmwareTakesIsHeldAtOnce()
        {
            var rig = new Rig(FakeFirmware.Healthy(15));
            var result = rig.Put(7);
            Assert.Equal(LimitOutcome.Held, result.Outcome);
            Assert.Equal(new[] { "watts 7" }, rig.Firmware.Requests);
            Assert.True(result.Wrote);
            Assert.True(result.Answered);
            Assert.Equal(LenovoFirmware.ModeCustom, result.Was);
            Assert.False(result.EnteredCustom);
        }

        [Fact]
        public void ACheckThatFindsTheLimitInPlaceOnlyReads()
        {
            var firmware = FakeFirmware.Healthy(7);
            firmware.Full = 1;
            var rig = new Rig(firmware);
            var result = rig.Put(7, verify: true);
            Assert.Equal(LimitOutcome.Held, result.Outcome);
            Assert.Equal(new[] { "state" }, firmware.Requests);
            Assert.False(result.Wrote);
            Assert.Equal(1u, result.Full);
        }

        [Fact]
        public void ACheckThatFindsAnotherLimitWritesOnce()
        {
            var rig = new Rig(FakeFirmware.Healthy(9));
            var result = rig.Put(7, verify: true);
            Assert.Equal(LimitOutcome.Held, result.Outcome);
            Assert.Equal(new[] { "state", "watts 7" }, rig.Firmware.Requests);
            Assert.True(result.Wrote);
        }

        [Fact]
        public void ALaggingReadBackIsSettledByTheSecondRead()
        {
            var firmware = FakeFirmware.Healthy(9);
            firmware.Lag = true;
            var rig = new Rig(firmware);
            var result = rig.Put(7);
            Assert.Equal(LimitOutcome.Held, result.Outcome);
            Assert.Equal(new[] { "watts 7", "state" }, firmware.Requests);
            Assert.Contains("7 W: the read-back caught up", rig.Log);
        }

        [Fact]
        public void ALatchedFirmwareIsCuredByLeavingCustomModeAndEnteringItAgain()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            var result = rig.Put(7);
            Assert.Equal(LimitOutcome.Held, result.Outcome);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 7" }, rig.Firmware.Requests);
            Assert.True(result.Wrote);
            Assert.True(result.Answered);
            // The first write found Custom mode; the one after Quiet entered it anew (the fan curve has to be written again).
            Assert.Equal(LenovoFirmware.ModeCustom, result.Was);
            Assert.False(result.OwnMode);
            Assert.True(result.EnteredCustom);
            Assert.False(rig.Recovery.NotApplied);
            Assert.Equal(LenovoFirmware.ModeCustom, rig.Firmware.Mode);
            Assert.Equal(7u, rig.Firmware.Spl);
            Assert.Contains("7 W took after leaving Custom mode for Quiet and entering it again", rig.Log);
            // The firmware's event for Quiet is Scarlett's own echo for a while, and only Quiet's.
            Assert.True(rig.Recovery.IsOwnMode(LenovoFirmware.ModeQuiet));
            Assert.False(rig.Recovery.IsOwnMode(LenovoFirmware.ModePerformance));
            Assert.False(rig.Recovery.IsOwnMode(null));
            rig.Firmware.Wait(11_000);
            Assert.False(rig.Recovery.IsOwnMode(LenovoFirmware.ModeQuiet));
        }

        [Fact]
        public void AFirmwareLatchedForGoodEndsInLenovosModeAndIsAnnounced()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            var result = rig.Put(7);
            Assert.Equal(LimitOutcome.NotApplied, result.Outcome);
            Assert.True(result.Announce);
            Assert.Equal(LenovoFirmware.ModeQuiet, result.FallbackMode);
            Assert.Equal((35u, 37u, 45u), (result.Spl!.Value, result.Sppt!.Value, result.Fppt!.Value));
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 7", "state", "state", "mode 1" },
                rig.Firmware.Requests);
            Assert.Equal(LenovoFirmware.ModeQuiet, rig.Firmware.Mode);
            Assert.True(rig.Recovery.NotApplied);
            Assert.Equal(LenovoFirmware.ModeQuiet, rig.Recovery.FallbackMode);

            // With a helper to start again: started once, then Custom mode is left and entered once more.
            var withHelper = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            var again = withHelper.Put(7, restart: withHelper.Firmware.Restart);
            Assert.Equal(LimitOutcome.NotApplied, again.Outcome);
            Assert.True(again.Announce);
            Assert.Equal(1, withHelper.Firmware.Restarts);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 7", "state", "state",
                "state", "mode 1", "watts 7", "state", "state", "mode 1" }, withHelper.Firmware.Requests);
            Assert.Equal(LenovoFirmware.ModeQuiet, withHelper.Firmware.Mode);
        }

        [Fact]
        public void WhileWaitingChecksSendNothingAndANewLimitOnlyMovesTheMode()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            rig.Put(7);
            rig.Firmware.Clear();

            var check = rig.Put(7, verify: true);
            Assert.Equal(LimitOutcome.NotApplied, check.Outcome);
            Assert.False(check.Announce);
            Assert.Empty(rig.Firmware.Requests);

            var sameMode = rig.Put(9, LenovoFirmware.ModeQuiet);
            Assert.Equal(LimitOutcome.NotApplied, sameMode.Outcome);
            Assert.Empty(rig.Firmware.Requests);

            var otherMode = rig.Put(20, LenovoFirmware.ModePerformance);
            Assert.Equal(LimitOutcome.NotApplied, otherMode.Outcome);
            Assert.False(otherMode.Announce);
            Assert.Equal(new[] { "mode 3" }, rig.Firmware.Requests);
            Assert.Equal(LenovoFirmware.ModePerformance, otherMode.FallbackMode);
            Assert.Equal(LenovoFirmware.ModePerformance, rig.Firmware.Mode);
        }

        [Fact]
        public void RetriesBackOffAfterOneThenFiveThenEveryFifteenMinutes()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            var first = rig.Put(7);
            Assert.True(first.Announce);
            int announced = 0;
            for (int t = 15; t <= 3600; t += 15)
            {
                rig.Firmware.At(t);
                var check = rig.Put(7, verify: true);
                Assert.Equal(LimitOutcome.NotApplied, check.Outcome);
                if (check.Announce) announced++;
            }
            Assert.Equal(0, announced);
            // The first recovery wrote three times (0, 1 and 2.5 s in) and ended 4 s in. Each retry then runs at the first
            // check after its wait: 4 s + 1 min → 75 s; it ends 1.5 s later, + 5 min → 390 s; + 15 min → 1305, 2220, 3135 s.
            var watts = rig.Firmware.Requests.Select((r, i) => (r, i)).Where(x => x.r.StartsWith("watts ", StringComparison.Ordinal))
                .Select(x => rig.Firmware.Seconds[x.i]).ToArray();
            Assert.Equal(new[] { 0, 1, 2.5, 75, 390, 1305, 2220, 3135 }, watts);
        }

        [Fact]
        public void UrgentLetsAWaitingRetryRunAtOnceAndDoesNothingOtherwise()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            rig.Put(7);
            rig.Firmware.At(20);
            rig.Firmware.Clear();
            rig.Recovery.Urgent("a wake");
            Assert.Contains("the waiting retry may run now: a wake", rig.Log);
            rig.Put(7, verify: true);
            Assert.Equal(1, rig.Firmware.Count("watts"));

            var healthy = new Rig(FakeFirmware.Healthy(7));
            healthy.Recovery.Urgent("a wake");
            Assert.False(healthy.Recovery.NotApplied);
            Assert.Empty(healthy.Log);
            var check = healthy.Put(7, verify: true);
            Assert.Equal(LimitOutcome.Held, check.Outcome);
            Assert.Equal(new[] { "state" }, healthy.Firmware.Requests);
        }

        [Fact]
        public void ARetryTheFirmwareTakesEndsTheEpisodeAndALaterFailureStartsANewOne()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            rig.Put(7);
            rig.Firmware.Latched = false;
            rig.Firmware.At(65);
            var retry = rig.Put(7, verify: true);
            Assert.Equal(LimitOutcome.Held, retry.Outcome);
            Assert.False(rig.Recovery.NotApplied);
            Assert.Null(rig.Recovery.FallbackMode);
            Assert.Contains("the firmware takes the limit again", rig.Log);
            Assert.Equal(LenovoFirmware.ModeCustom, rig.Firmware.Mode);

            // Latched again later: a new episode, told again, and the first wait is a minute again.
            rig.Firmware.Latched = true;
            rig.Firmware.At(130);
            var failed = rig.Put(9);
            Assert.Equal(LimitOutcome.NotApplied, failed.Outcome);
            Assert.True(failed.Announce);
            // It ended 134 s in: nothing before 194 s, a retry after.
            rig.Firmware.At(190);
            rig.Firmware.Clear();
            rig.Put(9, verify: true);
            Assert.Empty(rig.Firmware.Requests);
            rig.Firmware.At(195);
            rig.Put(9, verify: true);
            Assert.Equal(1, rig.Firmware.Count("watts"));
        }

        [Fact]
        public void AStaleHelperIsCuredByStartingItAgainOncePerEpisode()
        {
            var firmware = FakeFirmware.LatchedOn(curableByMode: false);
            firmware.RestartCures = true;
            var rig = new Rig(firmware);
            var result = rig.Put(7, restart: firmware.Restart);
            Assert.Equal(LimitOutcome.Held, result.Outcome);
            Assert.Equal(1, firmware.Restarts);
            Assert.Contains("7 W took after the helper was started again", rig.Log);

            // A helper whose restart doesn't help: started once, and the retries of that episode don't start it again.
            var stuck = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            stuck.Put(7, restart: stuck.Firmware.Restart);
            Assert.Equal(1, stuck.Firmware.Restarts);
            stuck.Firmware.At(80);
            Assert.Equal(LimitOutcome.NotApplied, stuck.Put(7, verify: true, restart: stuck.Firmware.Restart).Outcome);
            stuck.Firmware.At(400);
            Assert.Equal(LimitOutcome.NotApplied, stuck.Put(7, verify: true, restart: stuck.Firmware.Restart).Outcome);
            Assert.Equal(1, stuck.Firmware.Restarts);
            // Four writes in the first recovery (the last after the restart), then one per retry.
            Assert.Equal(6, stuck.Firmware.Count("watts"));
        }

        [Fact]
        public void ANewerLimitStopsTheRecoveryButNeverLeavesLenovosModeInForce()
        {
            // Superseded before the recovery: nothing more is sent.
            var before = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            var dropped = before.Put(7, superseded: () => before.Firmware.Requests.Count >= 2);
            Assert.Equal(LimitOutcome.Superseded, dropped.Outcome);
            Assert.Equal(new[] { "watts 7", "state" }, before.Firmware.Requests);
            Assert.Equal(0, before.Firmware.Count("mode"));

            // Superseded once Custom mode was left: the write still goes out, so the firmware is back in Custom mode.
            var after = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            var result = after.Put(7, superseded: () => after.Firmware.Requests.Contains("mode 1"));
            Assert.Equal(LimitOutcome.Held, result.Outcome);
            Assert.Equal("watts 7", after.Firmware.Requests[^1]);
            Assert.Equal(LenovoFirmware.ModeCustom, after.Firmware.Mode);
        }

        [Fact]
        public void RecoveriesAreSpacedAMinuteApart()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            Assert.Equal(LimitOutcome.Held, rig.Put(7).Outcome);

            rig.Firmware.Latched = true;
            rig.Firmware.At(30);
            rig.Firmware.Clear();
            var soon = rig.Put(9);
            Assert.Equal(LimitOutcome.Unsettled, soon.Outcome);
            Assert.Equal(new[] { "watts 9", "state" }, rig.Firmware.Requests);

            rig.Firmware.At(70);
            rig.Firmware.Clear();
            var later = rig.Put(9);
            Assert.Equal(LimitOutcome.Held, later.Outcome);
            Assert.Contains("mode 1", rig.Firmware.Requests);
        }

        [Fact]
        public void ALimitThatKeepsMovingCausesNoRequestStorm()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            for (int t = 0; t <= 600; t += 6)
            {
                rig.Firmware.At(t);
                rig.Put(t / 6 % 2 == 0 ? 7 : 9, LenovoFirmware.ModeQuiet);
            }
            // The first recovery, then the retries at about 1 and 6 minutes.
            Assert.Equal(3, rig.Firmware.CustomEntries);
            Assert.Equal(4, rig.Firmware.Count("mode"));
            Assert.True(rig.Firmware.Requests.Count <= 20, $"{rig.Firmware.Requests.Count} requests");
        }

        [Fact]
        public void NoAnswerPartWayIsNotAFailure()
        {
            var firmware = FakeFirmware.LatchedOn(curableByMode: true);
            firmware.SilentAfter = 3;
            var rig = new Rig(firmware);
            var result = rig.Put(7);
            Assert.Equal(LimitOutcome.NoAnswer, result.Outcome);
            Assert.False(rig.Recovery.NotApplied);
            Assert.Equal(0, firmware.Count("mode"));

            firmware.SilentAfter = null;
            firmware.At(70);
            Assert.Equal(LimitOutcome.Held, rig.Put(7).Outcome);
            Assert.Equal(7u, firmware.Spl);
        }

        [Fact]
        public void TheFallbackIsLenovosModeNearestAtOrBelowTheLimit()
        {
            Assert.Equal(LenovoFirmware.ModeQuiet, LegionLimitRecovery.FallbackFor(7, 7, 15, 20));
            Assert.Equal(LenovoFirmware.ModeQuiet, LegionLimitRecovery.FallbackFor(14, 7, 15, 20));
            Assert.Equal(LenovoFirmware.ModeBalanced, LegionLimitRecovery.FallbackFor(15, 7, 15, 20));
            Assert.Equal(LenovoFirmware.ModeBalanced, LegionLimitRecovery.FallbackFor(19, 7, 15, 20));
            Assert.Equal(LenovoFirmware.ModePerformance, LegionLimitRecovery.FallbackFor(20, 7, 15, 20));
            Assert.Equal(LenovoFirmware.ModePerformance, LegionLimitRecovery.FallbackFor(35, 7, 15, 20));
            Assert.Equal(LenovoFirmware.ModeQuiet, LegionLimitRecovery.FallbackFor(5, 7, 15, 20));
        }

        [Fact]
        public void AGapInTheChecksLooksLikeAWake()
        {
            Assert.False(LegionLimitRecovery.LooksLikeAWake(default, Start));
            Assert.False(LegionLimitRecovery.LooksLikeAWake(Start, Start.AddSeconds(15)));
            Assert.True(LegionLimitRecovery.LooksLikeAWake(Start, Start.AddSeconds(46)));
        }

        [Fact]
        public void ResetForgetsALimitNotApplied()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            rig.Put(7);
            Assert.True(rig.Recovery.NotApplied);
            rig.Recovery.Reset();
            Assert.False(rig.Recovery.NotApplied);
            Assert.Null(rig.Recovery.FallbackMode);
            Assert.False(rig.Recovery.IsOwnMode(LenovoFirmware.ModeQuiet));
            // No waiting any more: a check reads the firmware again.
            rig.Firmware.At(10);
            rig.Firmware.Clear();
            rig.Put(7, verify: true);
            Assert.Equal("state", rig.Firmware.Requests[0]);
        }
    }
}
