using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace Scarlett.Tests
{
    [JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(GyroSettings))]
    internal partial class GyroJsonContext : JsonSerializerContext { }

    /// <summary>Gyro aiming: the output maths (GyroOutput, GyroSmoother, GyroMotion), the right stick first (StickPrecedence) and when Scarlett listens and moves (GyroAim).</summary>
    public sealed class GyroAimTests
    {
        private static GyroSettings Settings(Action<GyroSettings>? change = null)
        {
            var s = new GyroSettings { Enabled = true };
            change?.Invoke(s);
            return s;
        }

        /// <summary>
        /// Output ticks every tickMs from 0 to durationMs, with the same angular velocity always freshly read, and gyro's
        /// strength at each tick (seconds → 0–1; full when null); the total movement.
        /// </summary>
        private static (int X, int Y) Run(GyroSettings s, double x, double y, double z, double tickMs, double durationMs, Func<double, double>? strength = null)
        {
            var output = new GyroOutput();
            int dx = 0, dy = 0;
            int ticks = (int)Math.Round(durationMs / tickMs);
            for (int i = 0; i <= ticks; i++)
            {
                double now = i * tickMs / 1000;
                var (mx, my) = output.Tick(new GyroSample(x, y, z, now), now, s, strength?.Invoke(now) ?? 1);
                dx += mx;
                dy += my;
            }
            return (dx, dy);
        }

        // ── Motion ──────────────────────────────────────────────────────

        [Fact]
        public void TheFirstTickMovesNothing()
        {
            var output = new GyroOutput();
            Assert.Equal((0, 0), output.Tick(new GyroSample(0, -90, 0, 0), 0, Settings()));
        }

        [Fact]
        public void TurningRightMovesTheMouseRight()
        {
            // Turning right about the up axis is clockwise seen from above: negative y.
            var (x, y) = Run(Settings(), 0, -30, 0, 2, 100);
            Assert.True(x > 0);
            Assert.Equal(0, y);
        }

        [Fact]
        public void TiltingTheTopTowardsYouLooksUp()
        {
            // Positive x: the top edge comes towards the player, the back of the device points up.
            var (x, y) = Run(Settings(), 30, 0, 0, 2, 100);
            Assert.Equal(0, x);
            Assert.True(y < 0);
        }

        [Fact]
        public void OneSecondAt30DegreesMoves300CountsAtFullSensitivity()
        {
            var (x, _) = Run(Settings(), 0, -30, 0, 2, 1000);
            Assert.InRange(x, 299, 300);
        }

        [Fact]
        public void SteadyTicksMoveAsFarAsOneMovePerReadingDid()
        {
            // The old way: one step per 10 ms reading. The new: a tick every 2 ms. A constant turn moves the same.
            var s = Settings();
            var motion = new GyroMotion();
            int perReading = 0;
            for (int i = 1; i <= 100; i++) perReading += motion.Step(0, -45, 0, 0.010, s).X;
            var (perTick, _) = Run(s, 0, -45, 0, 2, 1000);
            Assert.InRange(perReading, 449, 450);
            Assert.InRange(perTick, perReading - 1, perReading + 1);
        }

        [Fact]
        public void TheTickRateDoesNotChangeTheSpeed()
        {
            var fast = Run(Settings(), 0, -45, 0, 1, 1000);
            var slow = Run(Settings(), 0, -45, 0, 1000.0 / 120, 1000);
            Assert.InRange(fast.X, 449, 450);
            Assert.InRange(slow.X, 449, 450);
        }

        [Fact]
        public void UnevenTicksStillAddUp()
        {
            // The thread wakes a little late now and then: each tick moves for the time it really covers.
            var output = new GyroOutput();
            var s = Settings();
            var random = new Random(3);
            double now = 0;
            int total = 0;
            while (now < 1.0)
            {
                total += output.Tick(new GyroSample(0, -60, 0, now), now, s).X;
                now = Math.Min(1.0, now + 0.001 + random.NextDouble() * 0.006);
            }
            total += output.Tick(new GyroSample(0, -60, 0, 1.0), 1.0, s).X;
            Assert.InRange(total, 599, 600);
        }

        [Fact]
        public void EveryFrameGetsMovementAt100ReadingsAnd120Frames()
        {
            // Readings every 10 ms arriving up to 3 ms late, ticks every 2 ms, frames every 8.33 ms at 60 °/s:
            // about 5 counts a frame, and no frame without any (one move per reading left every sixth frame empty).
            var output = new GyroOutput();
            var s = Settings();
            var random = new Random(11);
            double nextReading = 0, frame = 1.0 / 120, nextFrame = frame;
            GyroSample? latest = null;
            int inFrame = 0;
            var frames = new System.Collections.Generic.List<int>();
            for (int i = 0; i <= 1000; i++)
            {
                double now = i * 0.002;
                while (nextReading <= now)
                {
                    latest = new GyroSample(0, -60, 0, nextReading);
                    nextReading += 0.010 + (random.NextDouble() - 0.5) * 0.006;
                }
                inFrame += output.Tick(latest, now, s).X;
                if (now >= nextFrame)
                {
                    frames.Add(inFrame);
                    inFrame = 0;
                    nextFrame += frame;
                }
            }
            Assert.True(frames.Count > 100);
            foreach (int counts in frames.GetRange(1, frames.Count - 1)) Assert.InRange(counts, 3, 7);
        }

        [Fact]
        public void SensitivityAndVerticalScaleMultiply()
        {
            var s = Settings(g => { g.Sensitivity = 200; g.VerticalScale = 50; });
            var (x, y) = Run(s, -20, -20, 0, 2, 1000);
            Assert.InRange(x, 399, 400);  // 20 °/s × 1 s × 10 × 2
            Assert.InRange(y, 199, 200);  // half of that, downwards (top edge away from the player)
        }

        [Fact]
        public void ARestingDeviceDoesNotDrift()
        {
            // Noise and a small offset under the dead zone, for a whole minute of 2 ms ticks.
            var output = new GyroOutput();
            var s = Settings();
            int total = 0;
            var random = new Random(7);
            for (int i = 0; i <= 30_000; i++)
            {
                double noise() => 0.4 + (random.NextDouble() - 0.5) * 0.4; // 0.2–0.6 °/s on each axis
                double now = i * 0.002;
                var (x, y) = output.Tick(new GyroSample(noise(), noise(), noise(), now), now, s);
                total += Math.Abs(x) + Math.Abs(y);
            }
            Assert.Equal(0, total);
        }

        [Fact]
        public void StartingToMoveRampsUpWithoutAJump()
        {
            // Just past the dead zone the motion is scaled down, reaching full speed at twice the dead zone.
            var nearEdge = Run(Settings(), 0, -(GyroMotion.DeadZone * 1.1), 0, 2, 1000);
            var full = Run(Settings(), 0, -(GyroMotion.DeadZone * 2), 0, 2, 1000);
            Assert.InRange(nearEdge.X, 0, 2);   // 1.1 °/s × 10 × 0.1
            Assert.InRange(full.X, 19, 20);     // 2 °/s × 10, unscaled
        }

        [Fact]
        public void SlowTurnsAreNotLostToRounding()
        {
            // 3 °/s at 25%: 0.015 counts per 2 ms tick, never a whole count in one tick.
            var s = Settings(g => g.Sensitivity = 25);
            var (x, _) = Run(s, 0, -3, 0, 2, 2000);
            Assert.InRange(x, 14, 15);
        }

        [Fact]
        public void ALongStepCountsAsTheLongestStep()
        {
            // Two seconds in one step (the thread held up by sleep): only MaxStep is moved, 100 × 0.05 × 10 = 50.
            var (x, _) = new GyroMotion().Step(0, -100, 0, 2.0, Settings());
            Assert.Equal(50, x);
        }

        [Fact]
        public void OneStepNeverMovesPastTheCap()
        {
            var motion = new GyroMotion();
            var s = Settings(g => g.Sensitivity = 500);
            var (x, y) = motion.Step(-5000, 5000, 0, 0.05, s);
            Assert.Equal(-GyroMotion.MaxCountsPerStep, x);
            Assert.Equal(GyroMotion.MaxCountsPerStep, y);
            // What was dropped isn't paid back later.
            Assert.Equal(0, motion.Step(0, 0, 0, 0.002, s).X);
        }

        [Fact]
        public void TimeStandingStillOrGoingBackMovesNothing()
        {
            var output = new GyroOutput();
            var s = Settings();
            output.Tick(new GyroSample(0, -50, 0, 0.100), 0.100, s);
            Assert.Equal((0, 0), output.Tick(new GyroSample(0, -50, 0, 0.100), 0.100, s));
            Assert.Equal((0, 0), output.Tick(new GyroSample(0, -50, 0, 0.100), 0.050, s));
            Assert.True(output.Tick(new GyroSample(0, -50, 0, 0.110), 0.110, s).X > 0);
        }

        [Fact]
        public void BrokenReadingsMoveNothing()
        {
            var output = new GyroOutput();
            var s = Settings();
            output.Tick(new GyroSample(0, 0, 0, 0), 0, s);
            Assert.Equal((0, 0), output.Tick(new GyroSample(double.NaN, -50, 0, 0.010), 0.010, s));
            Assert.Equal((0, 0), output.Tick(new GyroSample(0, double.PositiveInfinity, 0, 0.020), 0.020, s));
            Assert.Equal((0, 0), new GyroMotion().Step(0, -50, 0, double.NaN, s));
            // A good reading afterwards moves again: the broken ones didn't spoil the filter.
            Assert.True(output.Tick(new GyroSample(0, -50, 0, 0.030), 0.030, s).X > 0);
        }

        [Fact]
        public void ResetStartsANewStream()
        {
            var output = new GyroOutput();
            var s = Settings();
            output.Tick(new GyroSample(0, -50, 0, 0), 0, s);
            output.Reset();
            Assert.Equal((0, 0), output.Tick(new GyroSample(0, -50, 0, 0.010), 0.010, s));
        }

        [Fact]
        public void RollTurnsTheViewWhenChosen()
        {
            var roll = Settings(g => g.TurnAxis = GyroTurnAxis.Roll);
            // Tilting the right edge down (clockwise seen by the player) is negative z: turn right.
            Assert.True(Run(roll, 0, 0, -30, 2, 100).X > 0);
            // Yaw is then ignored.
            Assert.Equal(0, Run(roll, 0, -30, 0, 2, 100).X);
            // And with yaw chosen, roll is ignored.
            Assert.Equal(0, Run(Settings(), 0, 0, -30, 2, 100).X);
        }

        [Fact]
        public void InvertFlipsEachAxisOnItsOwn()
        {
            var plain = Run(Settings(), 30, -30, 0, 2, 100);
            var both = Run(Settings(g => { g.InvertHorizontal = true; g.InvertVertical = true; }), 30, -30, 0, 2, 100);
            var horizontal = Run(Settings(g => g.InvertHorizontal = true), 30, -30, 0, 2, 100);
            Assert.Equal((-plain.X, -plain.Y), both);
            Assert.Equal((-plain.X, plain.Y), horizontal);
        }

        // ── Smoothing and a stalled sensor ──────────────────────────────

        [Fact]
        public void SmoothingHasNoSteadyStateError()
        {
            var smoother = new GyroSmoother();
            Assert.Equal((10.0, -20.0, 5.0), smoother.Next(10, -20, 5, 0.002));   // the first value passes as it is
            for (int i = 0; i < 25; i++) smoother.Next(10, -20, 5, 0.002);
            var (x, y, z) = smoother.Next(10, -20, 5, 0.002);
            Assert.Equal(10, x, 9);
            Assert.Equal(-20, y, 9);
            Assert.Equal(5, z, 9);
        }

        [Fact]
        public void SmoothingCatchesUpWithinOneReading()
        {
            // A step from 0 to 60 °/s is 95% there within 10 ms (the gap between two readings): no perceptible lag.
            var smoother = new GyroSmoother();
            smoother.Next(0, 0, 0, 0.002);
            double y = 0;
            for (int i = 0; i < 5; i++) y = smoother.Next(0, 60, 0, 0.002).Y;
            Assert.True(y > 57, $"only {y} after 10 ms");
        }

        [Fact]
        public void AStaleSampleStopsTheView()
        {
            // One reading, then the sensor goes quiet: the view moves for StaleAfter (30 × 0.05 × 10 = 15), then stops
            // instead of turning on at the last speed.
            var output = new GyroOutput();
            var s = Settings();
            var only = new GyroSample(0, -30, 0, 0);
            int total = 0;
            for (int i = 0; i <= 100; i++) total += output.Tick(only, i * 0.002, s).X;
            Assert.InRange(total, 14, 15);
            Assert.True(output.Stale);
            // A fresh reading moves again.
            int after = 0;
            for (int i = 101; i <= 150; i++) after += output.Tick(new GyroSample(0, -30, 0, i * 0.002), i * 0.002, s).X;
            Assert.True(after > 0);
            Assert.False(output.Stale);
        }

        [Fact]
        public void NoReadingYetMovesNothing()
        {
            var output = new GyroOutput();
            output.Tick(null, 0, Settings());
            Assert.Equal((0, 0), output.Tick(null, 0.002, Settings()));
            Assert.True(output.Stale);
        }

        [Fact]
        public void PressingTheButtonBetweenReadingsMovesAtOnce()
        {
            // The button is polled on the output's clock: aiming starts on the next ticks with the reading already
            // there, without waiting for the sensor's next report (300 °/s × 2 ms × 10 = 6 counts).
            var output = new GyroOutput();
            var s = Settings();
            var reading = new GyroSample(0, -300, 0, 0);
            output.Reset();                                      // the button goes down at 3 ms
            Assert.Equal(0, output.Tick(reading, 0.003, s).X);   // starts the clock
            Assert.InRange(output.Tick(reading, 0.005, s).X, 5, 6);
        }

        // ── The right stick first ───────────────────────────────────────

        [Fact]
        public void StickMagnitudeIsRadialAndCapped()
        {
            Assert.Equal(0, GyroAim.StickMagnitude(0, 0));
            Assert.Equal(1, GyroAim.StickMagnitude(32767, 0), 6);
            Assert.Equal(1, GyroAim.StickMagnitude(-32768, -32768));
            Assert.Equal(0.5, GyroAim.StickMagnitude(0, -16384), 3);
        }

        [Fact]
        public void TheRawReportsStickIsMeasuredTheSameWay()
        {
            Assert.Equal(0, GyroAim.RawStickMagnitude(0, 0));
            Assert.Equal(1, GyroAim.RawStickMagnitude(-1, 0));
            Assert.Equal(1, GyroAim.RawStickMagnitude(1, 1));                 // capped
            Assert.Equal(0.5, GyroAim.RawStickMagnitude(0.3, -0.4), 6);
            Assert.Equal(0, GyroAim.RawStickMagnitude(double.NaN, 0));
        }

        [Fact]
        public void PauseGyroReadsTheControllerEvenWhenAlwaysOn()
        {
            // With the game in front the stick is only in the raw reports (XInput reads nothing on the Ally and the Go),
            // so Pause needs them decoded even with no hold button; Use both needs nothing.
            Assert.True(GyroAim.NeedsController(Settings(g => { g.HoldButton = GamepadInputId.Nothing; g.WithStick = GyroStickMode.Pause; })));
            Assert.False(GyroAim.NeedsController(Settings(g => { g.HoldButton = GamepadInputId.Nothing; g.WithStick = GyroStickMode.Both; })));
            Assert.True(GyroAim.NeedsController(Settings(g => g.WithStick = GyroStickMode.Both))); // LT
        }

        [Fact]
        public void TheStickFromTheRawReportsPausesGyroWhileXInputReadsNothing()
        {
            var stick = new StickPrecedence();
            double xinput = GyroAim.StickMagnitude(0, 0);                       // a game in front: XInput reads a centred stick
            double Pushed(double rx, double ry) => Math.Max(xinput, GyroAim.RawStickMagnitude(rx, ry));
            Assert.Equal(1, stick.Strength(Pushed(0, 0), 10.0, GyroStickMode.Pause));
            Assert.Equal(0, stick.Strength(Pushed(0.6, 0), 10.01, GyroStickMode.Pause)); // the stick turns the view: gyro stops
            Assert.Equal(0, stick.Strength(Pushed(0, 0), 10.02, GyroStickMode.Pause));   // let go: a moment before it comes back
            Assert.Equal(1, stick.Strength(Pushed(0, 0), 10.5, GyroStickMode.Pause));
            Assert.Equal(1, stick.Pauses);
        }

        [Fact]
        public void PushingTheStickPausesGyroAtOnce()
        {
            var stick = new StickPrecedence();
            Assert.Equal(1, stick.Strength(0, 0.000, GyroStickMode.Pause));
            Assert.Equal(1, stick.Strength(StickPrecedence.Engage - 0.01, 0.002, GyroStickMode.Pause)); // a resting or slightly worn stick
            Assert.Equal(0, stick.Strength(0.5, 0.004, GyroStickMode.Pause));
            Assert.Equal(1, stick.Pauses);
        }

        [Fact]
        public void TheStickHasToSettleBeforeGyroComesBack()
        {
            var stick = new StickPrecedence();
            stick.Strength(0.6, 0.000, GyroStickMode.Pause);
            // Hovering between Release and Engage stays paused (no flicker at the edge).
            Assert.Equal(0, stick.Strength(0.10, 0.050, GyroStickMode.Pause));
            // Let go at 0.1 s: still paused through the delay, even as it springs back through the centre.
            Assert.Equal(0, stick.Strength(0.02, 0.100, GyroStickMode.Pause));
            Assert.Equal(0, stick.Strength(0.05, 0.150, GyroStickMode.Pause));
            Assert.Equal(0, stick.Strength(0.00, 0.050 + StickPrecedence.ResumeDelay - 0.001, GyroStickMode.Pause));
            // Then it fades back in.
            double half = stick.Strength(0, 0.050 + StickPrecedence.ResumeDelay + StickPrecedence.FadeIn / 2, GyroStickMode.Pause);
            Assert.InRange(half, 0.45, 0.55);
            Assert.Equal(1, stick.Strength(0, 0.050 + StickPrecedence.ResumeDelay + StickPrecedence.FadeIn + 0.001, GyroStickMode.Pause));
            Assert.Equal(1, stick.Pauses);
        }

        [Fact]
        public void ABounceThroughTheCentreDoesNotFlipBackAndForth()
        {
            // A stick released and bouncing back past Engage a few times within the delay: gyro never comes back in
            // between, so the game sees one switch from stick to gyro, not several.
            var stick = new StickPrecedence();
            double[] bounce = { 0.8, 0.3, 0.0, 0.15, 0.0, 0.13, 0.0, 0.0 };
            double t = 0;
            foreach (double v in bounce)
            {
                Assert.Equal(0, stick.Strength(v, t, GyroStickMode.Pause));
                t += 0.02;
            }
        }

        [Fact]
        public void KeepingBothNeverHoldsGyroBack()
        {
            var stick = new StickPrecedence();
            Assert.Equal(1, stick.Strength(1, 0, GyroStickMode.Both));
            Assert.Equal(1, stick.Strength(1, 0.1, GyroStickMode.Both));
            Assert.Equal(0, stick.Pauses);
        }

        [Fact]
        public void MotionWhilePausedIsDroppedNotSavedUp()
        {
            // 30 °/s for 1 s with the stick pushed from 0.2 s to 0.5 s: paused 0.3 s, then the delay (0.15 s) and half
            // the fade (0.05 s) are lost too: 300 − 0.5 × 300 = 150.
            var stick = new StickPrecedence();
            var (x, _) = Run(Settings(), 0, -30, 0, 2, 1000,
                now => stick.Strength(now >= 0.2 && now <= 0.5 ? 0.5 : 0, now, GyroStickMode.Pause));
            Assert.InRange(x, 146, 152);
        }

        // ── When it listens and moves ───────────────────────────────────

        [Fact]
        public void ItIsOffByDefault()
        {
            Assert.False(new GyroSettings().Enabled);
            Assert.Equal(GamepadInputId.LT, new GyroSettings().HoldButton);
            Assert.False(GyroAim.ShouldListen(new GyroSettings(), sensorPresent: true, menuOpen: false, sleeping: false, controllerHolder: null));
        }

        [Fact]
        public void ItListensOnlyInAGameWithEverythingClear()
        {
            var on = Settings();
            Assert.True(GyroAim.ShouldListen(on, true, false, false, null));
            Assert.False(GyroAim.ShouldListen(null, true, false, false, null));             // no game in front
            Assert.False(GyroAim.ShouldListen(on, false, false, false, null));             // no sensor
            Assert.False(GyroAim.ShouldListen(on, true, true, false, null));               // in-game menu open
            Assert.False(GyroAim.ShouldListen(on, true, false, true, null));               // going to sleep
            Assert.False(GyroAim.ShouldListen(on, true, false, false, "Armoury Crate"));   // another app has the controller
        }

        [Fact]
        public void HoldingTheButtonMovesAndHoldingNothingDoesNot()
        {
            var lt = Settings();
            uint ltMask = GyroAim.LeftTriggerBit;
            Assert.True(GyroAim.Moving(lt, GyroAim.PressedMask(0, 0.6, 0), ltMask));
            Assert.False(GyroAim.Moving(lt, GyroAim.PressedMask(0, 0, 0), ltMask));
            Assert.False(GyroAim.Moving(lt, GyroAim.PressedMask(0, 0, 1), ltMask));      // the other trigger
            Assert.False(GyroAim.Moving(lt, GyroAim.PressedMask(0, 0.2, 0), ltMask));    // a trigger at rest
            Assert.False(GyroAim.Moving(lt, uint.MaxValue, 0));                          // a button that can't be seen
            var always = Settings(g => g.HoldButton = GamepadInputId.Nothing);
            Assert.True(GyroAim.Moving(always, 0, 0));
            Assert.False(GyroAim.NeedsButtons(always));
        }

        [Fact]
        public void BumpersShowUpAsTheirXInputBits()
        {
            const uint lb = 0x0100;
            var s = Settings(g => g.HoldButton = GamepadInputId.LB);
            Assert.True(GyroAim.Moving(s, GyroAim.PressedMask(0x0100, 0, 0), lb));
            Assert.False(GyroAim.Moving(s, GyroAim.PressedMask(0x0200, 0, 0), lb));
        }

        // ── Both triggers held ──────────────────────────────────────────
        // With a game in front XInput gives Scarlett nothing, and the gamepad's raw reports put both triggers on one axis
        // (LT minus RT). A Legion Go's controller also has a bit per trigger in its own report (SeparateTriggers).

        /// <summary>
        /// What gyro aiming sees held at one moment of a game: the triggers' travel (0–1) through the shared axis, the
        /// buttons, and, where the device reports them on their own, each trigger as its own bit.
        /// </summary>
        private static uint HeldInGame(double lt, double rt, ushort buttons = 0, SeparateTriggers? own = null, long now = 1000)
        {
            var (left, right) = SeparateTriggers.FromSharedAxis(lt - rt);
            uint pressed = GyroAim.PressedMask(buttons, left, right);
            if (own != null)
            {
                own.Report(lt > 0.05, rt > 0.05, now);
                pressed |= own.PressedMask(now);
            }
            return pressed;
        }

        private static uint MaskOf(GamepadInputId hold) => hold switch
        {
            GamepadInputId.LT => GyroAim.LeftTriggerBit,
            GamepadInputId.RT => GyroAim.RightTriggerBit,
            GamepadInputId.LB => 0x0100,
            GamepadInputId.RB => 0x0200,
            _ => 0,
        };

        [Fact]
        public void TheSharedAxisReadsBothTriggersAsNeither()
        {
            // The cause: LT held, then RT pulled as well, reads the same as nothing held.
            Assert.Equal((0.0, 0.0), SeparateTriggers.FromSharedAxis(1 - 1));
            Assert.Equal(0u, HeldInGame(1, 1));
            Assert.False(GyroAim.Moving(Settings(), HeldInGame(1, 1), GyroAim.LeftTriggerBit));
            // Each alone reads right.
            Assert.Equal(GyroAim.LeftTriggerBit, HeldInGame(1, 0));
            Assert.Equal(GyroAim.RightTriggerBit, HeldInGame(0, 1));
        }

        [Fact]
        public void HoldingLtKeepsAimingWhileRtIsPulledAndLetGo()
        {
            var own = new SeparateTriggers();
            var s = Settings(); // LT
            uint mask = GyroAim.LeftTriggerBit;
            long t = 1000;
            bool At(double lt, double rt) => GyroAim.Moving(s, HeldInGame(lt, rt, own: own, now: t += 10), mask);
            Assert.False(At(0, 0));
            Assert.True(At(1, 0));      // aim
            Assert.True(At(1, 0.5));    // drawing the bow
            Assert.True(At(1, 1));      // drawn: both held
            Assert.True(At(0.7, 1));    // LT eased off a little, still held
            Assert.True(At(1, 0));      // loosed: RT let go
            Assert.True(At(1, 1));      // drawn again
            Assert.False(At(0, 1));     // stopped aiming with RT still held
            Assert.False(At(0, 0));     // both let go
        }

        [Fact]
        public void PullingRtFirstThenLtAimsOnlyWhileLtIsHeld()
        {
            var own = new SeparateTriggers();
            var s = Settings();
            long t = 1000;
            bool At(double lt, double rt) => GyroAim.Moving(s, HeldInGame(lt, rt, own: own, now: t += 10), GyroAim.LeftTriggerBit);
            Assert.False(At(0, 1));
            Assert.True(At(1, 1));
            Assert.False(At(0, 1));
            Assert.True(At(1, 1));
            Assert.False(At(0, 0));     // both let go together
        }

        [Fact]
        public void HoldingRtKeepsAimingWhileLtIsPulled()
        {
            var own = new SeparateTriggers();
            var s = Settings(g => g.HoldButton = GamepadInputId.RT);
            long t = 1000;
            bool At(double lt, double rt) => GyroAim.Moving(s, HeldInGame(lt, rt, own: own, now: t += 10), GyroAim.RightTriggerBit);
            Assert.True(At(0, 1));
            Assert.True(At(1, 1));
            Assert.True(At(0, 1));
            Assert.False(At(1, 0));
            Assert.False(At(0, 0));
        }

        [Theory]
        [InlineData(GamepadInputId.LB)]
        [InlineData(GamepadInputId.RB)]
        public void ABumperKeepsAimingWhateverTheTriggersDo(GamepadInputId hold)
        {
            var s = Settings(g => g.HoldButton = hold);
            ushort bumper = (ushort)MaskOf(hold);
            foreach (var own in new[] { null, new SeparateTriggers() })
            {
                foreach (var (lt, rt) in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) })
                {
                    Assert.True(GyroAim.Moving(s, HeldInGame(lt, rt, bumper, own), MaskOf(hold)));
                    Assert.False(GyroAim.Moving(s, HeldInGame(lt, rt, 0, own), MaskOf(hold)));
                }
            }
        }

        [Fact]
        public void AlwaysOnAimsWhateverIsHeld()
        {
            var s = Settings(g => g.HoldButton = GamepadInputId.Nothing);
            Assert.True(GyroAim.Moving(s, HeldInGame(1, 1), 0));
            Assert.True(GyroAim.Moving(s, HeldInGame(0, 0), 0));
        }

        [Fact]
        public void SeparateTriggersGoStaleAndCanBeForgotten()
        {
            var own = new SeparateTriggers();
            Assert.Equal(0u, own.PressedMask(1000));                       // nothing reported yet
            own.Report(true, true, 1000);
            Assert.Equal(GyroAim.LeftTriggerBit | GyroAim.RightTriggerBit, own.PressedMask(1000 + SeparateTriggers.FreshMs));
            Assert.Equal(0u, own.PressedMask(1001 + SeparateTriggers.FreshMs)); // the controller went quiet
            own.Report(true, false, 2000);
            Assert.Equal(GyroAim.LeftTriggerBit, own.PressedMask(2000));
            own.Forget();
            Assert.Equal(0u, own.PressedMask(2000));
        }

        [Fact]
        public void NormalizedFixesOddValuesAndLeavesTheOriginal()
        {
            var odd = new GyroSettings { Enabled = true, HoldButton = GamepadInputId.A, Sensitivity = 9999, VerticalScale = 3, TurnAxis = (GyroTurnAxis)42, WithStick = (GyroStickMode)7 };
            var fixedUp = GyroAim.Normalized(odd);
            Assert.Equal(GamepadInputId.LT, fixedUp.HoldButton);
            Assert.Equal(500, fixedUp.Sensitivity);
            Assert.Equal(50, fixedUp.VerticalScale);
            Assert.Equal(GyroTurnAxis.Yaw, fixedUp.TurnAxis);
            Assert.Equal(GyroStickMode.Pause, fixedUp.WithStick);
            Assert.Equal(GyroStickMode.Both, GyroAim.Normalized(new GyroSettings { WithStick = GyroStickMode.Both }).WithStick);
            Assert.True(fixedUp.Enabled);
            Assert.Equal(9999, odd.Sensitivity);
            Assert.Equal(GamepadInputId.Nothing, GyroAim.Normalized(new GyroSettings { HoldButton = GamepadInputId.Nothing }).HoldButton);
            Assert.False(GyroAim.Normalized(null).Enabled);
        }

        [Fact]
        public void StepsStopAtTheEnds()
        {
            Assert.Equal(125, GyroAim.Step(GyroAim.SensitivitySteps, 100, +1));
            Assert.Equal(75, GyroAim.Step(GyroAim.SensitivitySteps, 100, -1));
            Assert.Equal(25, GyroAim.Step(GyroAim.SensitivitySteps, 25, -1));
            Assert.Equal(500, GyroAim.Step(GyroAim.SensitivitySteps, 500, +1));
            Assert.Equal(110, GyroAim.Step(GyroAim.VerticalSteps, 104, +1));
        }

        [Fact]
        public void SettingsSurviveTheSettingsFile()
        {
            var s = new GyroSettings { Enabled = true, HoldButton = GamepadInputId.Nothing, Sensitivity = 150, VerticalScale = 80, InvertVertical = true, TurnAxis = GyroTurnAxis.Roll, WithStick = GyroStickMode.Both };
            string json = JsonSerializer.Serialize(s, GyroJsonContext.Default.GyroSettings);
            Assert.Contains("\"Roll\"", json);
            Assert.Contains("\"Both\"", json);
            var back = JsonSerializer.Deserialize(json, GyroJsonContext.Default.GyroSettings)!;
            Assert.Equal((true, GamepadInputId.Nothing, 150, 80, false, true, GyroTurnAxis.Roll),
                (back.Enabled, back.HoldButton, back.Sensitivity, back.VerticalScale, back.InvertHorizontal, back.InvertVertical, back.TurnAxis));
            Assert.Equal(GyroStickMode.Both, back.WithStick);
            // Settings written before gyro aiming existed: off, LT, 100%, the right stick pausing gyro.
            var empty = JsonSerializer.Deserialize("{}", GyroJsonContext.Default.GyroSettings)!;
            Assert.False(empty.Enabled);
            Assert.Equal(GamepadInputId.LT, empty.HoldButton);
            Assert.Equal(100, empty.Sensitivity);
            Assert.Equal(GyroStickMode.Pause, empty.WithStick);
        }

        // ── Who has the controller ──────────────────────────────────────

        private static ControlAppState ArmouryCrate(bool running) =>
            new(ControlSoftware.ArmouryCrate, "Armoury Crate", true, running, Scripted: true, Maker: true);
        private static ControlAppState HandheldCompanion(bool running) =>
            new(ControlSoftware.HandheldCompanion, "Handheld Companion", running, running, Scripted: false);
        private static ControlAppState GHelper(bool running) =>
            new(ControlSoftware.GHelper, "G-Helper", true, running, Scripted: true);

        private static string? Holder(bool scarlett, int? gHelperMode, params ControlAppState[] apps) =>
            GyroAim.ControllerHolder(ControlSoftware.Status(scarlett, apps, remembered: null, gHelperMode), gHelperMode);

        [Fact]
        public void ScarlettInControlAloneMayUseTheController()
        {
            Assert.Null(Holder(true, null, ArmouryCrate(false), HandheldCompanion(false), GHelper(false)));
        }

        [Fact]
        public void ArmouryCrateInControlKeepsGyroOff()
        {
            Assert.Equal("Armoury Crate", Holder(false, null, ArmouryCrate(true), HandheldCompanion(false)));
        }

        [Fact]
        public void HandheldCompanionKeepsGyroOffInControlOrBeside()
        {
            Assert.Equal("Handheld Companion", Holder(false, null, ArmouryCrate(false), HandheldCompanion(true)));
            Assert.Equal("Handheld Companion", Holder(true, null, ArmouryCrate(false), HandheldCompanion(true)));
        }

        [Fact]
        public void GHelperOnlyCountsWhenItTakesTheController()
        {
            // Beside Scarlett in Gamepad mode it leaves the controller alone; in Auto it takes it.
            Assert.Null(Holder(true, GHelperScripts.ModeGamepad, ArmouryCrate(false), GHelper(true)));
            Assert.Equal("G-Helper", Holder(true, GHelperScripts.ModeAuto, ArmouryCrate(false), GHelper(true)));
            // In control it keeps the controller's buttons to itself, which is the secondary functions' rule too.
            Assert.Equal("G-Helper", Holder(false, GHelperScripts.ModeGamepad, ArmouryCrate(false), GHelper(true)));
        }

        [Fact]
        public void NoControlAppRunningMeansTheControllerIsFree()
        {
            // A handheld whose maker's software isn't running (or isn't there): nobody else has it.
            Assert.Null(Holder(false, null, ArmouryCrate(false)));
        }
    }
}
