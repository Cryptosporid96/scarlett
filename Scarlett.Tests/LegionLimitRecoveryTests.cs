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
        /// <see cref="RestartCures"/> clears it when the helper is started again; <see cref="Ceiling"/> is the most a healthy
        /// firmware writes (it fits the limit to its rows); <see cref="Floor"/> is a range narrowed to its top (a Go 2 at
        /// low battery read 25 / 25 / 30 W for every limit).
        /// </summary>
        private sealed class FakeFirmware
        {
            internal DateTime Now = Start;
            internal uint Mode = LenovoFirmware.ModeCustom;
            internal uint Spl = 7, Sppt = 7, Fppt = 7, Full;
            internal bool Lag, Latched, CurableByMode, RestartCures;
            /// <summary>Answers this many requests in all, then none.</summary>
            internal int? SilentAfter;
            /// <summary>The most the firmware writes for the sustained limit, or null for whatever is asked.</summary>
            internal uint? Ceiling;
            /// <summary>The least the firmware writes: sustained and slow boost at least this, fast boost 5 W more.</summary>
            internal uint? Floor;
            /// <summary>The next this many "mode" requests get no answer and change nothing.</summary>
            internal int ModeFails;
            /// <summary>What starting the helper again returns.</summary>
            internal bool RestartAnswers = true;
            /// <summary>The "watts" request after a "mode" one is carried out, but its answer is lost.</summary>
            internal bool LoseWattsAnswerAfterMode;
            /// <summary>Called with every request as it arrives.</summary>
            internal Action<string>? OnRequest;
            internal readonly List<string> Requests = new();
            internal readonly List<double> Seconds = new();
            /// <summary>"watts" requests that entered Custom mode from another mode.</summary>
            internal int CustomEntries;
            internal int Restarts;
            private uint? _pending;
            private DateTime _pendingAt;
            private bool _loseNextWatts;

            internal static FakeFirmware Healthy(uint watts = 7) => new() { Spl = watts, Sppt = watts, Fppt = watts };
            internal static FakeFirmware LatchedOn(bool curableByMode) =>
                new() { Latched = true, CurableByMode = curableByMode, Spl = 35, Sppt = 37, Fppt = 45 };

            internal string? Call(string request)
            {
                Requests.Add(request);
                Seconds.Add((Now - Start).TotalSeconds);
                OnRequest?.Invoke(request);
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
                        if (ModeFails > 0)
                        {
                            ModeFails--;
                            return null;
                        }
                        uint to = uint.Parse(words[1]);
                        if (Mode == LenovoFirmware.ModeCustom && CurableByMode) Latched = false;
                        Mode = to;
                        // Lenovo's own mode brings its own limits (a Go 2's Quiet: 7 W sustained, 15 W and 20 W boosts).
                        (Spl, Sppt, Fppt) = to switch { 1 => (7u, 15u, 20u), 2 => (15u, 20u, 25u), _ => (20u, 25u, 30u) };
                        if (LoseWattsAnswerAfterMode) _loseNextWatts = true;
                        return $"ok mode now {Mode}";
                    case "watts":
                        uint watts = Ceiling is uint ceiling ? Math.Min(uint.Parse(words[1]), ceiling) : uint.Parse(words[1]);
                        uint was = Mode;
                        if (Mode != LenovoFirmware.ModeCustom)
                        {
                            Mode = LenovoFirmware.ModeCustom;
                            CustomEntries++;
                            (Spl, Sppt, Fppt) = (35u, 37u, 45u);
                        }
                        if (!Latched)
                        {
                            if (Floor is uint floor) (Spl, Sppt, Fppt) = (Math.Max(watts, floor), Math.Max(watts, floor), Math.Max(watts, floor + 5));
                            else if (Lag) { _pending = watts; _pendingAt = Now; }
                            else Spl = Sppt = Fppt = watts;
                        }
                        if (_loseNextWatts)
                        {
                            _loseNextWatts = false;
                            return null;
                        }
                        return $"ok watts asked {words[1]} was {was} spl {Spl} sppt {Sppt} fppt {Fppt}";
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
                return RestartAnswers;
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

            /// <summary>By default the limit given stays the newest one, the firmware's range is known and isn't read again.</summary>
            internal LimitResult Put(int target = 7, uint fallback = LenovoFirmware.ModeQuiet, bool verify = false, bool rangeKnown = true,
                Func<(int Target, uint Fallback)?>? newest = null, Func<bool>? restart = null, Func<bool>? reread = null) =>
                Recovery.Put(target, fallback, verify, rangeKnown, newest ?? (() => (target, fallback)), restart, reread);

            internal int Logged(string line) => Log.Count(l => l == line);
        }

        private static (int Target, uint Fallback)? Want(int target, uint fallback = LenovoFirmware.ModeQuiet) => (target, fallback);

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
        public void WhileWaitingChecksSendNothingAndANewLimitDoesNotMoveLenovosMode()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            rig.Put(7);
            rig.Firmware.Clear();

            var check = rig.Put(7, verify: true);
            Assert.Equal(LimitOutcome.NotApplied, check.Outcome);
            Assert.False(check.Announce);
            Assert.Empty(rig.Firmware.Requests);

            // Given up 4 s in: limits changed within 10 s of it wait, whatever Lenovo's mode for them.
            var sameMode = rig.Put(9, LenovoFirmware.ModeQuiet);
            Assert.Equal(LimitOutcome.NotApplied, sameMode.Outcome);
            var higher = rig.Put(20, LenovoFirmware.ModePerformance);
            Assert.Equal(LimitOutcome.NotApplied, higher.Outcome);
            Assert.Equal(LenovoFirmware.ModeQuiet, higher.FallbackMode);
            rig.Firmware.At(13);
            rig.Put(20, LenovoFirmware.ModePerformance);
            Assert.Empty(rig.Firmware.Requests);
            Assert.Equal(LenovoFirmware.ModeQuiet, rig.Firmware.Mode);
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

            // The fault again later: a new episode, told again, and the first wait is a minute again.
            rig.Firmware.Latched = true;
            (rig.Firmware.Spl, rig.Firmware.Sppt, rig.Firmware.Fppt) = (35u, 37u, 45u);
            rig.Firmware.At(130);
            var failed = rig.Put(7);
            Assert.Equal(LimitOutcome.NotApplied, failed.Outcome);
            Assert.True(failed.Announce);
            // It ended 134 s in: nothing before 194 s, a retry after.
            rig.Firmware.At(190);
            rig.Firmware.Clear();
            rig.Put(7, verify: true);
            Assert.Empty(rig.Firmware.Requests);
            rig.Firmware.At(195);
            rig.Put(7, verify: true);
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
        public void TheRecoveryTakesTheNewestLimitPartWay()
        {
            // A newer limit from the moment Custom mode is left: the write after it carries it, and it is judged by it.
            var cured = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            var held = cured.Put(7, newest: () => cured.Firmware.Requests.Contains("mode 1") ? Want(9) : Want(7));
            Assert.Equal(LimitOutcome.Held, held.Outcome);
            Assert.Equal(9, held.Target);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 9" }, cured.Firmware.Requests);
            Assert.Equal(9u, cured.Firmware.Spl);

            var stuck = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            var refused = stuck.Put(7, newest: () => stuck.Firmware.Requests.Contains("mode 1") ? Want(9) : Want(7));
            Assert.Equal(LimitOutcome.NotApplied, refused.Outcome);
            Assert.Equal(9, refused.Target);
            Assert.True(refused.Announce);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 9", "state", "state", "mode 1" },
                stuck.Firmware.Requests);

            // No limit wanted any more once Custom mode was left: nothing more is written, and nothing is held against it.
            var gone = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            var dropped = gone.Put(7, newest: () => gone.Firmware.Requests.Contains("mode 1") ? null : Want(7));
            Assert.Equal(LimitOutcome.Superseded, dropped.Outcome);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1" }, gone.Firmware.Requests);
            Assert.False(gone.Recovery.NotApplied);
        }

        [Fact]
        public void RecoveriesAreSpacedAMinuteApart()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            Assert.Equal(LimitOutcome.Held, rig.Put(9).Outcome);

            // Latched again at 9 W: 7 W reads above.
            rig.Firmware.Latched = true;
            rig.Firmware.At(30);
            rig.Firmware.Clear();
            var soon = rig.Put(7);
            Assert.Equal(LimitOutcome.Unsettled, soon.Outcome);
            Assert.Equal(new[] { "watts 7", "state" }, rig.Firmware.Requests);

            rig.Firmware.At(70);
            rig.Firmware.Clear();
            var later = rig.Put(7);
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
            // The first recovery (given up 4 s in: one Custom entry, two modes), then the timed retries at 66 and 372 s, and
            // after the first give-up and each timed retry three tries for the changed limit, each at least 10 s after the
            // try before (18, 36, 54; 84, 102, 120; 390, 408, 426 s): one Custom entry and one mode each, nothing else.
            Assert.Equal(12, rig.Firmware.CustomEntries);
            Assert.Equal(13, rig.Firmware.Count("mode"));
            Assert.All(rig.Firmware.Requests.Where(r => r.StartsWith("mode ", StringComparison.Ordinal)), r => Assert.Equal("mode 1", r));
            Assert.True(rig.Firmware.Requests.Count <= 65, $"{rig.Firmware.Requests.Count} requests");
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

        [Fact]
        public void AFallbackModeThatCouldNotBeSetIsTriedAgainTenSecondsLater()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            // Starting the helper again fails, and the mode asked for next gets no answer.
            var result = rig.Put(7, restart: () => { rig.Firmware.ModeFails = 1; return false; });
            Assert.Equal(LimitOutcome.NotApplied, result.Outcome);
            Assert.True(result.Announce);
            Assert.Null(result.FallbackMode);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 7", "state", "state", "mode 1" },
                rig.Firmware.Requests);
            Assert.Equal(LenovoFirmware.ModeCustom, rig.Firmware.Mode);

            // Given up 4 s in: a check 5 s later sends nothing, one 11 s later asks for Quiet again.
            rig.Firmware.Clear();
            rig.Firmware.At(9);
            Assert.Null(rig.Put(7, verify: true).FallbackMode);
            Assert.Empty(rig.Firmware.Requests);
            rig.Firmware.At(15);
            var again = rig.Put(7, verify: true);
            Assert.Equal(new[] { "mode 1" }, rig.Firmware.Requests);
            Assert.Equal(LenovoFirmware.ModeQuiet, again.FallbackMode);
            Assert.Equal(LenovoFirmware.ModeQuiet, rig.Firmware.Mode);
        }

        [Fact]
        public void ALimitThatMovesAtEveryStepDoesNotStarveTheRecovery()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            int next = 7;
            var result = rig.Put(7, newest: () => Want(next++));
            Assert.Equal(LimitOutcome.NotApplied, result.Outcome);
            Assert.True(result.Announce);
            // Each write carries the limit newest at its time; the give-up is about the newest of all.
            Assert.Equal(new[] { "watts 7", "state", "watts 8", "state", "state", "mode 1", "watts 10", "state", "state", "mode 1" },
                rig.Firmware.Requests);
            Assert.Equal(12, result.Target);
        }

        [Fact]
        public void AReadBackBelowTheLimitTwiceIsTheFirmwaresCeilingNotAFault()
        {
            const string Line = "30 W reads 25/25/25 W after two writes: taken as the most the firmware allows for this limit here "
                + "(its boost limits' ranges aren't known to Scarlett), not as a fault";
            var firmware = FakeFirmware.Healthy(7);
            firmware.Ceiling = 25;
            var rig = new Rig(firmware);
            var first = rig.Put(30, LenovoFirmware.ModePerformance);
            Assert.Equal(LimitOutcome.Held, first.Outcome);
            Assert.Equal(new[] { "watts 30", "state", "watts 30" }, firmware.Requests);
            Assert.Equal(1, rig.Logged(Line));

            firmware.Clear();
            Assert.Equal(LimitOutcome.Held, rig.Put(30, LenovoFirmware.ModePerformance, verify: true).Outcome);
            Assert.Equal(new[] { "state" }, firmware.Requests);

            firmware.Clear();
            Assert.Equal(LimitOutcome.Held, rig.Put(28, LenovoFirmware.ModePerformance).Outcome);
            Assert.Equal(new[] { "watts 28" }, firmware.Requests);

            firmware.Clear();
            Assert.Equal(LimitOutcome.Held, rig.Put(20, LenovoFirmware.ModePerformance).Outcome);
            Assert.Equal(new[] { "watts 20" }, firmware.Requests);
            Assert.Equal(20u, firmware.Spl);
            Assert.Equal(1, rig.Logged(Line));

            // Another power source, other rows: the ceiling is found again.
            rig.Recovery.PowerSourceChanged();
            firmware.Clear();
            Assert.Equal(LimitOutcome.Held, rig.Put(30, LenovoFirmware.ModePerformance).Outcome);
            Assert.Equal(new[] { "watts 30", "state", "watts 30" }, firmware.Requests);
            Assert.Equal(0, firmware.Count("mode"));
            Assert.False(rig.Recovery.NotApplied);
        }

        [Fact]
        public void ARetryTheFirmwareTakesButFitsLowerEndsTheEpisode()
        {
            // Not applied at 30 W; later the firmware takes limits again, but no more than 25 W here.
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            Assert.Equal(LimitOutcome.NotApplied, rig.Put(30, LenovoFirmware.ModePerformance).Outcome);
            rig.Firmware.Latched = false;
            rig.Firmware.Ceiling = 25;
            rig.Firmware.At(65);
            rig.Firmware.Clear();
            var retry = rig.Put(30, LenovoFirmware.ModePerformance, verify: true);
            Assert.Equal(LimitOutcome.Held, retry.Outcome);
            Assert.Equal(new[] { "state", "watts 30", "state", "state" }, rig.Firmware.Requests);
            Assert.False(rig.Recovery.NotApplied);
            Assert.False(rig.Recovery.Uncertain);
            Assert.Equal(1, rig.Logged("30 W reads 25/25/25 W after entering Custom mode again: taken as the most the firmware allows for this limit here "
                + "(its boost limits' ranges aren't known to Scarlett), not as a fault"));
            // The ceiling stands: the next check only reads.
            rig.Firmware.Clear();
            Assert.Equal(LimitOutcome.Held, rig.Put(30, LenovoFirmware.ModePerformance, verify: true).Outcome);
            Assert.Equal(new[] { "state" }, rig.Firmware.Requests);
        }

        [Fact]
        public void WithoutTheFirmwaresRangeALimitIsOnlyWrittenAgain()
        {
            const string Line = "the firmware's range for the limit isn't known (caps unread): a limit that doesn't read back is only written again, not recovered";
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            var result = rig.Put(7, rangeKnown: false);
            Assert.Equal(LimitOutcome.Unsettled, result.Outcome);
            Assert.Equal(new[] { "watts 7", "state" }, rig.Firmware.Requests);
            rig.Firmware.At(15);
            rig.Put(7, rangeKnown: false);
            rig.Firmware.At(30);
            rig.Put(7, rangeKnown: false);
            Assert.Equal(0, rig.Firmware.Count("mode"));
            Assert.False(rig.Recovery.NotApplied);
            Assert.Equal(1, rig.Logged(Line));
        }

        [Fact]
        public void TheLimitIsUncertainWhileARecoveryRunsAndWhileItIsNotApplied()
        {
            var healthy = new Rig(FakeFirmware.Healthy(15));
            healthy.Put(7);
            Assert.False(healthy.Recovery.Uncertain);

            var firmware = FakeFirmware.LatchedOn(curableByMode: true);
            Rig? rig = null;
            bool? duringLadder = null;
            firmware.OnRequest = request => { if (request == "mode 1") duringLadder = rig!.Recovery.Uncertain; };
            rig = new Rig(firmware);
            Assert.Equal(LimitOutcome.Held, rig.Put(7).Outcome);
            Assert.True(duringLadder);
            Assert.False(rig.Recovery.Uncertain);

            var stuck = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            stuck.Put(7);
            Assert.True(stuck.Recovery.Uncertain);
            stuck.Firmware.Latched = false;
            stuck.Firmware.At(65);
            Assert.Equal(LimitOutcome.Held, stuck.Put(7, verify: true).Outcome);
            Assert.False(stuck.Recovery.Uncertain);
        }

        [Fact]
        public void ALostAnswerAfterLeavingCustomModeStillWritesTheFanAgain()
        {
            var firmware = FakeFirmware.LatchedOn(curableByMode: true);
            firmware.LoseWattsAnswerAfterMode = true;
            var rig = new Rig(firmware);
            var lost = rig.Put(7);
            Assert.Equal(LimitOutcome.NoAnswer, lost.Outcome);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 7" }, firmware.Requests);

            firmware.Clear();
            var check = rig.Put(7, verify: true);
            Assert.Equal(LimitOutcome.Held, check.Outcome);
            Assert.Equal(new[] { "state" }, firmware.Requests);
            Assert.True(check.EnteredCustom);
            Assert.True(LegionLimitRecovery.FollowUp(check, wanted: true, usual: 7).FanAgain);

            var next = rig.Put(7, verify: true);
            Assert.False(next.EnteredCustom);
        }

        [Fact]
        public void FollowUpSaysWhatLegionPowerDoes()
        {
            var held = default(LimitResult) with { Outcome = LimitOutcome.Held, Target = 7, Wrote = true, Answered = true };

            var inPlace = LegionLimitRecovery.FollowUp(held with { Wrote = false, Answered = false }, wanted: true, usual: 7);
            Assert.True(inPlace.CheckFan);
            Assert.True(inPlace.Cleared);
            Assert.False(inPlace.Restricted);
            Assert.False(inPlace.Applied);
            Assert.False(inPlace.FanAgain);

            var fromCustom = LegionLimitRecovery.FollowUp(held with { Was = LenovoFirmware.ModeCustom }, wanted: true, usual: 7);
            Assert.True(fromCustom.Applied);
            Assert.True(fromCustom.Cleared);
            Assert.False(fromCustom.Restricted);
            Assert.Null(fromCustom.ModeBefore);
            Assert.False(fromCustom.FanAgain);
            Assert.Equal("Scarlett took control", fromCustom.FanWhy);

            var fromBalanced = LegionLimitRecovery.FollowUp(held with { Was = LenovoFirmware.ModeBalanced }, wanted: true, usual: 7);
            Assert.Equal(LenovoFirmware.ModeBalanced, fromBalanced.ModeBefore);
            Assert.True(fromBalanced.FanAgain);
            Assert.Equal("mode 2 → Custom", fromBalanced.FanWhy);

            var fromOwn = LegionLimitRecovery.FollowUp(held with { Was = LenovoFirmware.ModeQuiet, OwnMode = true, EnteredCustom = true }, wanted: true, usual: 7);
            Assert.Null(fromOwn.ModeBefore);
            Assert.True(fromOwn.FanAgain);
            Assert.Equal("Custom mode was entered again", fromOwn.FanWhy);

            var refused = default(LimitResult) with { Outcome = LimitOutcome.NotApplied, Target = 7, Announce = true };
            var told = LegionLimitRecovery.FollowUp(refused, wanted: true, usual: 7);
            Assert.True(told.Refused);
            Assert.False(told.Forget);
            Assert.False(told.Applied);

            var givenBack = LegionLimitRecovery.FollowUp(refused, wanted: false, usual: 7);
            Assert.True(givenBack.Forget);
            Assert.False(givenBack.Refused);

            var superseded = LegionLimitRecovery.FollowUp(default(LimitResult) with { Outcome = LimitOutcome.Superseded }, wanted: false, usual: 7);
            Assert.True(superseded.Forget);
            Assert.False(superseded.Refused);

            foreach (var outcome in new[] { LimitOutcome.NoAnswer, LimitOutcome.Unsettled })
            {
                var none = LegionLimitRecovery.FollowUp(default(LimitResult) with { Outcome = outcome, Wrote = true }, wanted: true, usual: 7);
                Assert.False(none.Applied || none.CheckFan || none.FanAgain || none.Refused || none.Cleared || none.Forget || none.Restricted);
                Assert.Null(none.ModeBefore);
            }
        }

        [Fact]
        public void ALimitOutsideARangeTheFirmwareNarrowedIsFittedNotRecovered()
        {
            // From some moment the firmware takes nothing under 25 W (25 / 25 / 30 W read), and its range read again says so.
            var firmware = FakeFirmware.Healthy(11);
            firmware.Floor = 25;
            var rig = new Rig(firmware);
            bool rangeRead = false;
            var moved = rig.Put(11, newest: () => Want(rangeRead ? 25 : 11), reread: () => { rangeRead = true; return true; });
            Assert.Equal(LimitOutcome.Unsettled, moved.Outcome);
            Assert.True(moved.RangeMoved);
            Assert.Equal(new[] { "watts 11", "state" }, firmware.Requests);
            Assert.Equal(0, firmware.Count("mode"));
            Assert.False(rig.Recovery.NotApplied);
            Assert.False(rig.Recovery.Uncertain);
            Assert.Equal(1, rig.Logged("the firmware's range changed: 11 W is outside it now, 25 W is the nearest it allows"));

            // The caller writes the fitted limit at once: held, and said as a restriction, not cleared.
            firmware.Clear();
            var held = rig.Put(25);
            Assert.Equal(LimitOutcome.Held, held.Outcome);
            Assert.Equal(new[] { "watts 25" }, firmware.Requests);
            Assert.False(held.RangeMoved);
            var followUp = LegionLimitRecovery.FollowUp(held, wanted: true, usual: 11);
            Assert.True(followUp.Restricted);
            Assert.False(followUp.Cleared);
            Assert.True(followUp.Applied);
            Assert.False(followUp.Refused);
            // A check that finds it in place says the same; the limit asked for held as asked clears it.
            var inPlace = LegionLimitRecovery.FollowUp(held with { Wrote = false }, wanted: true, usual: 11);
            Assert.True(inPlace.Restricted);
            Assert.False(inPlace.Cleared);
            var asAsked = LegionLimitRecovery.FollowUp(held, wanted: true, usual: 25);
            Assert.False(asAsked.Restricted);
            Assert.True(asAsked.Cleared);
        }

        [Fact]
        public void WhileNotAppliedLenovosModeStaysTheOneChosenFirst()
        {
            // Given up at 16 W (Balanced) 4 s in; the next timed retry is at 64 s.
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            var first = rig.Put(16, LenovoFirmware.ModeBalanced);
            Assert.Equal(LimitOutcome.NotApplied, first.Outcome);
            Assert.Equal(LenovoFirmware.ModeBalanced, first.FallbackMode);
            Assert.Equal(new[] { "watts 16", "state", "watts 16", "state", "state", "mode 2", "watts 16", "state", "state", "mode 2" },
                rig.Firmware.Requests);
            int count = rig.Firmware.Requests.Count;

            // Within 10 s of the give-up: nothing, whatever Lenovo's mode for the new limit.
            rig.Firmware.At(10);
            Assert.Equal(LenovoFirmware.ModeBalanced, rig.Put(25, LenovoFirmware.ModePerformance).FallbackMode);
            Assert.Equal(count, rig.Firmware.Requests.Count);

            // Three tries for the changed limits (20, 32 and 44 s), each back to Balanced; then nothing until the timed retry.
            rig.Firmware.At(20);
            rig.Put(13, LenovoFirmware.ModeQuiet);
            rig.Firmware.At(32);
            rig.Put(7, LenovoFirmware.ModeQuiet);
            rig.Firmware.At(44);
            rig.Put(25, LenovoFirmware.ModePerformance);
            count = rig.Firmware.Requests.Count;
            rig.Firmware.At(56);
            rig.Put(13, LenovoFirmware.ModeQuiet);
            rig.Firmware.At(60);
            rig.Put(7, LenovoFirmware.ModeQuiet);
            Assert.Equal(count, rig.Firmware.Requests.Count);

            // The timed retry at 70 s gives the budget back: three more tries (90, 110, 130 s), then nothing for minutes.
            rig.Firmware.At(70);
            rig.Put(20, LenovoFirmware.ModePerformance);
            rig.Firmware.At(90);
            rig.Put(7, LenovoFirmware.ModeQuiet);
            rig.Firmware.At(110);
            rig.Put(25, LenovoFirmware.ModePerformance);
            rig.Firmware.At(130);
            rig.Put(13, LenovoFirmware.ModeQuiet);
            count = rig.Firmware.Requests.Count;
            foreach (var (at, watts, mode) in new[] { (150, 7, LenovoFirmware.ModeQuiet), (200, 25, LenovoFirmware.ModePerformance), (300, 16, LenovoFirmware.ModeBalanced) })
            {
                rig.Firmware.At(at);
                Assert.Equal(LimitOutcome.NotApplied, rig.Put(watts, mode).Outcome);
            }
            Assert.Equal(count, rig.Firmware.Requests.Count);

            // The first recovery's two, then one per try: never another mode.
            Assert.Equal(9, rig.Firmware.Count("mode"));
            Assert.All(rig.Firmware.Requests.Where(r => r.StartsWith("mode ", StringComparison.Ordinal)), r => Assert.Equal("mode 2", r));
            Assert.Equal(8, rig.Firmware.CustomEntries);
            Assert.Equal(LenovoFirmware.ModeBalanced, rig.Firmware.Mode);
            Assert.Equal(LenovoFirmware.ModeBalanced, rig.Recovery.FallbackMode);
            Assert.True(rig.Recovery.NotApplied);
        }

        [Fact]
        public void AChangedLimitIsTriedAtOnceThreeTimesAtMostBetweenTimedRetries()
        {
            const string Line9 = "the limit changed to 9 W while not applied: trying it now", Line7 = "the limit changed to 7 W while not applied: trying it now";
            // Given up at 7 W 4 s in; the timed retry is at 64 s.
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            rig.Put(7);
            rig.Firmware.Clear();

            // Within 10 s of the give-up: nothing.
            rig.Firmware.At(6);
            Assert.Equal(LimitOutcome.NotApplied, rig.Put(9).Outcome);
            Assert.Empty(rig.Firmware.Requests);

            // The next call 10 s or more after it, a check here, tries the new limit.
            rig.Firmware.At(15);
            var tried = rig.Put(9, verify: true);
            Assert.Equal(LimitOutcome.NotApplied, tried.Outcome);
            Assert.False(tried.Announce);
            Assert.Equal(9, tried.Target);
            Assert.Equal(new[] { "state", "watts 9", "state", "state", "mode 1" }, rig.Firmware.Requests);
            Assert.Equal(new[] { 15, 15, 15.5, 16.5, 16.5 }, rig.Firmware.Seconds);
            Assert.True(rig.Recovery.NotApplied);

            // Two more (27 and 39 s); the fourth change waits for the timed retry, which the tries didn't move.
            rig.Firmware.At(27);
            rig.Put(7);
            rig.Firmware.At(39);
            rig.Put(9);
            int count = rig.Firmware.Requests.Count;
            rig.Firmware.At(51);
            rig.Put(7);
            rig.Firmware.At(63);
            rig.Put(7, verify: true);
            Assert.Equal(count, rig.Firmware.Requests.Count);
            rig.Firmware.At(64);
            rig.Put(7, verify: true);

            // The timed retry gives the budget back: three more (76, 88, 100 s), then nothing.
            rig.Firmware.At(76);
            rig.Put(9);
            rig.Firmware.At(88);
            rig.Put(7);
            rig.Firmware.At(100);
            rig.Put(9);
            count = rig.Firmware.Requests.Count;
            rig.Firmware.At(112);
            rig.Put(7);
            Assert.Equal(count, rig.Firmware.Requests.Count);

            // Something changed (Urgent): the waiting retry runs now, and the budget is back.
            rig.Recovery.Urgent("the battery level changed");
            rig.Put(7);
            rig.Firmware.At(124);
            rig.Put(9);

            var watts = rig.Firmware.Requests.Select((r, i) => (r, i)).Where(x => x.r.StartsWith("watts ", StringComparison.Ordinal)).ToArray();
            Assert.Equal(new[] { "watts 9", "watts 7", "watts 9", "watts 7", "watts 9", "watts 7", "watts 9", "watts 7", "watts 9" },
                watts.Select(x => x.r));
            Assert.Equal(new double[] { 15, 27, 39, 64, 76, 88, 100, 112, 124 }, watts.Select(x => rig.Firmware.Seconds[x.i]));
            Assert.All(rig.Firmware.Requests.Where(r => r.StartsWith("mode ", StringComparison.Ordinal)), r => Assert.Equal("mode 1", r));
            Assert.Equal(5, rig.Logged(Line9));
            Assert.Equal(2, rig.Logged(Line7));
        }

        [Fact]
        public void TheRangeIsReadAgainAtMostEveryTenSecondsAndBeforeARetry()
        {
            // Writes that don't read back, every 3 s and later 10 s apart: read again at 1, 13 and 26 s.
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: true));
            int rereads = 0;
            Func<bool> reread = () => { rereads++; return true; };
            foreach (int at in new[] { 0, 3, 6, 9, 12, 15, 25 })
            {
                rig.Firmware.At(at);
                Assert.Equal(LimitOutcome.Unsettled, rig.Put(7, rangeKnown: false, reread: reread).Outcome);
            }
            Assert.Equal(3, rereads);
            Assert.Equal(7, rig.Firmware.Count("watts"));
            Assert.Equal(0, rig.Firmware.Count("mode"));

            // Once before the recovery judged the first read-back, none while waiting, and once before the timed retry.
            var stuck = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            // When it was read, and how many requests had gone out since the last Clear.
            var calls = new List<(double, int)>();
            Func<bool> count = () => { calls.Add(((stuck.Firmware.Now - Start).TotalSeconds, stuck.Firmware.Requests.Count)); return true; };
            Assert.Equal(LimitOutcome.NotApplied, stuck.Put(7, reread: count).Outcome);
            stuck.Firmware.Clear();
            stuck.Firmware.At(30);
            stuck.Put(7, verify: true, reread: count);
            stuck.Firmware.At(64);
            stuck.Put(7, verify: true, reread: count);
            Assert.Equal(new[] { (1.0, 2), (64.0, 0) }, calls);
            Assert.Equal(new[] { "state", "watts 7", "state", "state", "mode 1" }, stuck.Firmware.Requests);
        }

        [Fact]
        public void ARangeReadAgainThatChangesNothingLeavesTheRecoveryAsItWas()
        {
            var rig = new Rig(FakeFirmware.LatchedOn(curableByMode: false));
            var result = rig.Put(7, reread: () => true);
            Assert.Equal(LimitOutcome.NotApplied, result.Outcome);
            Assert.True(result.Announce);
            Assert.False(result.RangeMoved);
            Assert.Equal(LenovoFirmware.ModeQuiet, result.FallbackMode);
            Assert.Equal(new[] { "watts 7", "state", "watts 7", "state", "state", "mode 1", "watts 7", "state", "state", "mode 1" },
                rig.Firmware.Requests);
            Assert.DoesNotContain(rig.Log, l => l.StartsWith("the firmware's range changed", StringComparison.Ordinal));
        }

        [Fact]
        public void ABatteryStepIsACrossingOfFivePoints()
        {
            Assert.False(LegionLimitRecovery.BatteryStep(null, 50));
            Assert.False(LegionLimitRecovery.BatteryStep(50, null));
            Assert.False(LegionLimitRecovery.BatteryStep(null, null));
            Assert.False(LegionLimitRecovery.BatteryStep(23, 21));
            Assert.False(LegionLimitRecovery.BatteryStep(24, 20));
            Assert.False(LegionLimitRecovery.BatteryStep(21, 20));
            Assert.True(LegionLimitRecovery.BatteryStep(20, 19));
            Assert.True(LegionLimitRecovery.BatteryStep(19, 20));
            Assert.False(LegionLimitRecovery.BatteryStep(99, 95));
            Assert.True(LegionLimitRecovery.BatteryStep(100, 99));
            Assert.True(LegionLimitRecovery.BatteryStep(100, 95));
            Assert.True(LegionLimitRecovery.BatteryStep(30, 12));
        }
    }
}
