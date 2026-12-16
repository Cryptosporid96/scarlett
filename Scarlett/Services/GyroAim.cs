using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// Gyro aiming's rules: when Scarlett listens to the gyroscope at all, when motion moves the view, and the choices the
    /// settings offer. GyroAimService reads the sensor and the controller and sends the mouse movement; GyroOutput,
    /// GyroMotion and StickPrecedence do the maths. Kept free of Windows calls so it can be tested.
    /// There is no virtual controller: motion becomes mouse movement, which works in games that accept mouse and
    /// controller together (most shooters on PC do; some switch their button prompts, a few ignore the mouse while a
    /// controller is in use, and many swap between the two on whichever moved last, which StickPrecedence works around).
    /// </summary>
    internal static class GyroAim
    {
        /// <summary>What "When" offers, in order: always while the game is in front (Nothing), or while one button is held.</summary>
        public static readonly GamepadInputId[] HoldChoices =
            { GamepadInputId.Nothing, GamepadInputId.LT, GamepadInputId.RT, GamepadInputId.LB, GamepadInputId.RB };

        /// <summary>Sensitivity steps in percent. Finer near 100, where most people end up; wide enough for slow and fast games.</summary>
        public static readonly int[] SensitivitySteps = { 25, 50, 75, 100, 125, 150, 175, 200, 250, 300, 400, 500 };

        /// <summary>Vertical speed steps in percent of the horizontal.</summary>
        public static readonly int[] VerticalSteps = { 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150 };

        /// <summary>
        /// How far a trigger is pulled before it counts as held for aiming: a quarter of its travel, so a light pull
        /// (the way many people aim down sights) already aims, while a trigger at rest never does.
        /// </summary>
        public const double TriggerHeld = 0.25;

        /// <summary>XInput's bits for the triggers (they have none of their own; the same values GameControllerMapping uses).</summary>
        public const uint LeftTriggerBit = 1 << 16, RightTriggerBit = 1 << 17;

        /// <summary>
        /// A value from the settings file made usable: a hold button "When" doesn't offer becomes LT, and the numbers move
        /// to the nearest step. Never changes the original.
        /// </summary>
        public static GyroSettings Normalized(GyroSettings? settings)
        {
            var s = settings?.Copy() ?? new GyroSettings();
            if (Array.IndexOf(HoldChoices, s.HoldButton) < 0) s.HoldButton = GamepadInputId.LT;
            s.Sensitivity = Nearest(SensitivitySteps, s.Sensitivity);
            s.VerticalScale = Nearest(VerticalSteps, s.VerticalScale);
            if (!Enum.IsDefined(s.TurnAxis)) s.TurnAxis = GyroTurnAxis.Yaw;
            if (!Enum.IsDefined(s.WithStick)) s.WithStick = GyroStickMode.Pause;
            if (!Enum.IsDefined(s.Target)) s.Target = GyroTarget.RightStick;
            return s;
        }

        /// <summary>The step nearest to value.</summary>
        public static int Nearest(int[] steps, int value) => steps.OrderBy(step => Math.Abs(step - value)).ThenBy(step => step).First();

        /// <summary>One step up (direction &gt; 0) or down from value, stopping at the ends.</summary>
        public static int Step(int[] steps, int value, int direction)
        {
            int index = Array.IndexOf(steps, Nearest(steps, value));
            return steps[Math.Clamp(index + Math.Sign(direction), 0, steps.Length - 1)];
        }

        /// <summary>
        /// Whether to listen to the gyroscope now. Only while a game is in front with gyro aiming on for it, the in-game
        /// menu closed, no sleep under way, and no other app in charge of the controller; and only where there is a sensor.
        /// Everything else (Home, the desktop, Scarlett's own screens) never reads it, which also saves battery.
        /// </summary>
        public static bool ShouldListen(GyroSettings? forGame, bool sensorPresent, bool menuOpen, bool sleeping, string? controllerHolder) =>
            forGame is { Enabled: true } && sensorPresent && !menuOpen && !sleeping && controllerHolder == null;

        /// <summary>
        /// Whether the controller should move the right stick with gyro now: the same moments as <see cref="ShouldListen"/>
        /// (no sensor of Windows needed: the controller uses its own), for settings that ask for the right stick, on a
        /// controller that can (<paramref name="controllerCan"/>). Off at every other moment, which also turns it off on
        /// Home, in the menu, for sleep and while another app has the controller.
        /// </summary>
        public static bool ShouldUseStick(GyroSettings? forGame, bool controllerCan, bool menuOpen, bool sleeping, string? controllerHolder) =>
            forGame is { Enabled: true, Target: GyroTarget.RightStick } && controllerCan && !menuOpen && !sleeping && controllerHolder == null;

        /// <summary>Whether these settings go to the right stick on this device (else mouse, as on a device whose controller can't).</summary>
        public static bool UsesStick(GyroSettings settings, bool controllerCan) => controllerCan && settings.Target == GyroTarget.RightStick;

        /// <summary>What the controller is asked for, from gyro aiming's settings.</summary>
        public static Devices.GyroStickWanted StickWanted(GyroSettings settings) =>
            new(settings.HoldButton, settings.Sensitivity, settings.InvertHorizontal);

        /// <summary>Whether "When" needs to know which buttons are held (anything but Always).</summary>
        public static bool NeedsButtons(GyroSettings settings) => settings.HoldButton != GamepadInputId.Nothing;

        /// <summary>
        /// Whether gyro aiming reads the controller at all while the game is in front: for the hold button, or for the
        /// right stick when it pauses gyro. The controller's raw reports are then decoded whole (BackgroundGamepad).
        /// </summary>
        public static bool NeedsController(GyroSettings settings) => NeedsButtons(settings) || settings.WithStick == GyroStickMode.Pause;

        /// <summary>
        /// Whether motion moves the view now. Always: yes. Hold a button: only while its bit is in pressed; holdMask is the
        /// bit the button shows up as in the game's map (0 when it can't be seen, for example a button set to send
        /// nothing), and then nothing moves, never everything.
        /// </summary>
        public static bool Moving(GyroSettings settings, uint pressed, uint holdMask) =>
            !NeedsButtons(settings) || (holdMask != 0 && (pressed & holdMask) != 0);

        /// <summary>XInput's buttons plus the trigger bits (triggers in 0–1) as one mask, the way GameControllerMapping reads them.</summary>
        public static uint PressedMask(ushort buttons, double leftTrigger, double rightTrigger) =>
            buttons
            | (leftTrigger >= TriggerHeld ? LeftTriggerBit : 0)
            | (rightTrigger >= TriggerHeld ? RightTriggerBit : 0);

        /// <summary>How far a stick is pushed, 0–1, from XInput's two axes (-32768–32767), in any direction.</summary>
        public static double StickMagnitude(short x, short y) => Math.Min(1.0, Math.Sqrt((double)x * x + (double)y * y) / 32767.0);

        /// <summary>How far a stick is pushed, 0–1, from two axes in -1–1 (the controller's raw reports, BackgroundGamepad).</summary>
        public static double RawStickMagnitude(double x, double y) =>
            double.IsFinite(x) && double.IsFinite(y) ? Math.Min(1.0, Math.Sqrt(x * x + y * y)) : 0;

        /// <summary>
        /// The app that has the controller instead of Scarlett, by name, or null when Scarlett may use it. It follows the
        /// rule the secondary functions use (a third-party app in control keeps the controller to itself,
        /// <see cref="ControlSoftware.ThirdPartyHasButtons"/>), and goes further: any running app that takes the controller
        /// counts, the maker's own software included (Armoury Crate and Handheld Companion have gyro aiming of their own,
        /// and two of them would move the view twice). An app that doesn't take the controller (G-Helper in Gamepad or
        /// Skip mode) doesn't count. Under no control app at all (a handheld without one), Scarlett may use it.
        /// </summary>
        public static string? ControllerHolder(ControlStatus status, int? gHelperControllerMode)
        {
            if (ControlSoftware.ThirdPartyHasButtons(status)) return status.Owner.Name;
            if (!status.Scarlett && status.Owner.Running && Takes(status.Owner)) return status.Owner.Name;
            foreach (var app in status.AlsoRunning)
                if (Takes(app)) return app.Name;
            return null;

            bool Takes(ControlAppState app) => (ControlSoftware.Claims(app, gHelperControllerMode) & ControlResource.Controller) != 0;
        }
    }

    /// <summary>The gyroscope's latest reading: angular velocity in degrees per second, and when it arrived (seconds on the output's clock).</summary>
    internal readonly record struct GyroSample(double X, double Y, double Z, double At);

    /// <summary>
    /// Gyro aiming's output, one tick at a time. The sensor only reports about 100 times a second, with some jitter in
    /// when the reports arrive, while the screen runs at up to 120 frames and games read the mouse once a frame: sending
    /// one movement per reading left some frames with none and others with two, which is stutter. So readings only
    /// replace the latest sample, and a steady output clock (GyroAimService's thread, a few hundred ticks a second)
    /// moves the view for the real time each tick covers, at the latest angular velocity. Each tick:
    /// 1. Time since the last tick (the first tick of a stream only starts the clock).
    /// 2. A sample older than <see cref="StaleAfter"/> moves nothing: a sensor that stops reporting must not keep
    ///    turning the view at its last speed.
    /// 3. A light low-pass (<see cref="GyroSmoother"/>) evens out the steps between readings.
    /// 4. <see cref="GyroMotion"/> turns it into whole mouse counts, times the strength (the right stick's precedence).
    /// Not thread-safe: one thread owns it.
    /// </summary>
    internal sealed class GyroOutput
    {
        /// <summary>Seconds without a new reading after which the view stops (five missed readings at 100 a second).</summary>
        public const double StaleAfter = 0.05;

        private readonly GyroSmoother _smoother = new();
        private readonly GyroMotion _motion = new();
        private double _last = double.NaN;

        /// <summary>The last tick found no recent reading.</summary>
        public bool Stale { get; private set; }

        /// <summary>Start a new stream: the next tick only starts the clock, nothing carried over.</summary>
        public void Reset()
        {
            _last = double.NaN;
            Stale = false;
            _smoother.Reset();
            _motion.Reset();
        }

        /// <summary>
        /// The mouse movement for the tick at <paramref name="now"/> (seconds, the same clock as the sample's At), with the
        /// latest sample (null: none yet) and gyro's strength (0–1). Positive X moves right, positive Y moves down.
        /// </summary>
        public (int X, int Y) Tick(GyroSample? sample, double now, GyroSettings settings, double strength = 1)
        {
            if (!double.IsFinite(now)) return (0, 0);
            if (double.IsNaN(_last))
            {
                _last = now;
                return (0, 0);
            }
            if (now <= _last) return (0, 0);
            double seconds = now - _last;
            _last = now;

            if (sample is not { } v || now - v.At > StaleAfter)
            {
                Stale = true;
                _smoother.Reset();
                _motion.Reset();
                return (0, 0);
            }
            Stale = false;
            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z)) return (0, 0);

            var (x, y, z) = _smoother.Next(v.X, v.Y, v.Z, seconds);
            if (!(strength > 0))
            {
                // Paused: what would have moved is dropped, not saved up for later.
                _motion.Reset();
                return (0, 0);
            }
            return _motion.Step(x, y, z, seconds, settings, strength);
        }
    }

    /// <summary>
    /// A one-pole low-pass on the angular velocity, with a time constant of a few milliseconds: it rounds off the step
    /// each new reading makes (and a single noisy reading) without perceptible lag (a third of a frame at 120 Hz), and
    /// at a steady speed its output equals its input, so nothing is lost. The first value after a reset passes as it is.
    /// </summary>
    internal sealed class GyroSmoother
    {
        /// <summary>Seconds.</summary>
        public const double TimeConstant = 0.003;

        private double _x, _y, _z;
        private bool _primed;

        public void Reset() => _primed = false;

        public (double X, double Y, double Z) Next(double x, double y, double z, double seconds)
        {
            if (!_primed)
            {
                (_x, _y, _z) = (x, y, z);
                _primed = true;
                return (x, y, z);
            }
            if (seconds > 0)
            {
                double a = 1 - Math.Exp(-seconds / TimeConstant);
                _x += (x - _x) * a;
                _y += (y - _y) * a;
                _z += (z - _z) * a;
            }
            return (_x, _y, _z);
        }
    }

    /// <summary>
    /// Angular velocity over a stretch of time in, mouse movement out. Not thread-safe (one output thread owns it).
    /// The steps, in order:
    /// 1. Time: the movement is for the given seconds, so the speed doesn't depend on how often it is asked. A stretch
    ///    longer than <see cref="MaxStep"/> counts as MaxStep: the output thread held up (Scarlett frozen by sleep)
    ///    must not turn into one big jump.
    /// 2. Axes: the Windows sensor frame (x right, y up along the screen, z out of the screen towards the player;
    ///    positive is anticlockwise about each axis). Turning left about y or tilting the top edge towards the player
    ///    about x are positive, while the mouse moves right and down for positive counts, so both are negated before the
    ///    invert settings.
    /// 3. Dead zone, on the speed of the motion as a whole so its direction is kept: nothing below
    ///    <see cref="DeadZone"/> degrees per second (a resting device's noise and the sensor's small offset), then a
    ///    ramp to full speed at twice that, so starting to move never jumps.
    /// 4. Scale: <see cref="CountsPerDegree"/> times the sensitivity, the vertical times its own scale, both times the
    ///    strength (0–1).
    /// 5. Sub-pixel rest: what doesn't make a whole count is carried to the next step, so slow, careful turns are not
    ///    lost to rounding.
    /// 6. Cap: at most <see cref="MaxCountsPerStep"/> counts per axis per step; anything past it is dropped (a knock or
    ///    a glitch, not aiming).
    /// </summary>
    internal sealed class GyroMotion
    {
        /// <summary>Degrees per second below which the device counts as still.</summary>
        public const double DeadZone = 1.0;
        /// <summary>Mouse counts per degree the device turns, at sensitivity 100%.</summary>
        public const double CountsPerDegree = 10;
        /// <summary>The longest time, in seconds, one step may stand for.</summary>
        public const double MaxStep = 0.05;
        /// <summary>The most counts one step may move on either axis.</summary>
        public const int MaxCountsPerStep = 300;

        private double _restX, _restY;

        /// <summary>Forget the carried rest.</summary>
        public void Reset()
        {
            _restX = 0;
            _restY = 0;
        }

        /// <summary>
        /// The mouse movement for <paramref name="seconds"/> at an angular velocity about the sensor's x, y and z axes in
        /// degrees per second. Positive X moves right, positive Y moves down.
        /// </summary>
        public (int X, int Y) Step(double x, double y, double z, double seconds, GyroSettings settings, double strength = 1)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return (0, 0);
            if (!(seconds > 0) || !(strength > 0)) return (0, 0);
            seconds = Math.Min(seconds, MaxStep);
            strength = Math.Min(strength, 1);

            double horizontal = -(settings.TurnAxis == GyroTurnAxis.Roll ? z : y);
            double vertical = -x;
            if (settings.InvertHorizontal) horizontal = -horizontal;
            if (settings.InvertVertical) vertical = -vertical;

            double speed = Math.Sqrt(horizontal * horizontal + vertical * vertical);
            double ramp = Math.Clamp((speed - DeadZone) / DeadZone, 0, 1);
            if (ramp == 0) return (0, 0);

            double scale = seconds * CountsPerDegree * settings.Sensitivity / 100.0 * ramp * strength;
            _restX += horizontal * scale;
            _restY += vertical * scale * settings.VerticalScale / 100.0;
            return (Take(ref _restX), Take(ref _restY));
        }

        /// <summary>The whole counts in rest, leaving the fraction for next time; past the cap, the cap and no rest.</summary>
        private static int Take(ref double rest)
        {
            double whole = Math.Truncate(rest);
            if (Math.Abs(whole) > MaxCountsPerStep)
            {
                rest = 0;
                return Math.Sign(whole) * MaxCountsPerStep;
            }
            rest -= whole;
            return (int)whole;
        }
    }

    /// <summary>
    /// The right stick before gyro. Scarlett has no virtual controller, so gyro reaches the game as the mouse while the
    /// stick stays a controller axis, and many games swap between their controller and mouse controls on whichever moved
    /// last: with both moving the view at once, it jumps between the two many times a second. So while the stick is
    /// pushed past <see cref="Engage"/> (just above the dead zone games commonly use, so a resting or slightly worn stick
    /// doesn't count), gyro stops at once; it stays stopped until the stick is back under <see cref="Release"/> (the gap
    /// keeps a stick hovering at the edge from flickering), waits <see cref="ResumeDelay"/> (a released stick springs
    /// back and can overshoot through the centre for a few tens of milliseconds, and the game needs a frame or two to
    /// see it at rest), then fades back in over <see cref="FadeIn"/> so a device already turning doesn't jerk the view.
    /// Under <see cref="GyroStickMode.Both"/> nothing is held back. Not thread-safe (one output thread owns it).
    /// </summary>
    internal sealed class StickPrecedence
    {
        public const double Engage = 0.12, Release = 0.08;
        /// <summary>Seconds.</summary>
        public const double ResumeDelay = 0.15, FadeIn = 0.10;

        private bool _held;
        private double _lastPushed = double.NegativeInfinity;

        /// <summary>How many times the stick has taken over since this was made.</summary>
        public int Pauses { get; private set; }

        /// <summary>A new stream: the stick counts as never pushed.</summary>
        public void Reset()
        {
            _held = false;
            _lastPushed = double.NegativeInfinity;
        }

        /// <summary>Gyro's strength now, 0–1, from how far the right stick is pushed (0–1) at <paramref name="now"/> (seconds).</summary>
        public double Strength(double stick, double now, GyroStickMode mode)
        {
            if (mode != GyroStickMode.Pause) return 1;
            if (stick >= Engage || (_held && stick > Release))
            {
                if (!_held) Pauses++;
                _held = true;
                _lastPushed = now;
                return 0;
            }
            _held = false;
            double back = now - _lastPushed - ResumeDelay;
            return back <= 0 ? 0 : Math.Min(1, back / FadeIn);
        }
    }
}
