using System;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// The two triggers, each on its own, while a game is in front. Then XInput and GameInput give Scarlett nothing, and
    /// the gamepad's raw reports (BackgroundGamepad) put both triggers on one axis, Z: the left trigger pushes it one way
    /// and the right one the other, so pulling both brings it back to the middle and reads as pulling neither
    /// (<see cref="FromSharedAxis"/>). That is why gyro aiming held on LT stopped as soon as RT was pulled too.
    /// A device whose own reports have a bit per trigger reports them here (a Legion Go's controller, through
    /// AllyButtons' Legion listener: LegionButtons.DecodeTriggers), and readers OR them in. Nothing reports on a device
    /// without such a report, and then the shared axis is all there is. One writer thread, any reader thread.
    /// </summary>
    internal sealed class SeparateTriggers
    {
        /// <summary>The device's reader: one per process.</summary>
        public static readonly SeparateTriggers Current = new();

        /// <summary>
        /// A report older than this (milliseconds) counts for nothing: the Legion controllers report about 40 times a
        /// second whatever is touched, so a quarter of a second without one is a controller gone or asleep, and a
        /// trigger it last showed pulled must not stay pulled.
        /// </summary>
        public const long FreshMs = 250;

        // When (TickCount64) and what, packed into one value so a reader never sees one without the other:
        // time << 2 | left 1 | right 2. 0: nothing reported, or forgotten.
        private long _state;

        /// <summary>The device's latest report: whether each trigger is pulled, at <paramref name="now"/> (Environment.TickCount64).</summary>
        public void Report(bool left, bool right, long now) =>
            Volatile.Write(ref _state, (Math.Max(now, 1) << 2) | (left ? 1L : 0) | (right ? 2L : 0));

        /// <summary>The controller went away or was let go: nothing is pulled until it reports again.</summary>
        public void Forget() => Volatile.Write(ref _state, 0);

        /// <summary>The triggers pulled at <paramref name="now"/>, as XInput-style bits (<see cref="GyroAim.LeftTriggerBit"/>, <see cref="GyroAim.RightTriggerBit"/>); 0 when nothing recent was reported.</summary>
        public uint PressedMask(long now)
        {
            long state = Volatile.Read(ref _state);
            if (state == 0 || now - (state >> 2) > FreshMs) return 0;
            return ((state & 1) != 0 ? GyroAim.LeftTriggerBit : 0) | ((state & 2) != 0 ? GyroAim.RightTriggerBit : 0);
        }

        /// <summary>
        /// The triggers (0–1 each) as a shared axis gives them: Z in -1–1, the left trigger pushing it up and the right
        /// one down. Only the difference survives, so both pulled alike read as neither.
        /// </summary>
        public static (double Left, double Right) FromSharedAxis(double z) => (Math.Max(0, z), Math.Max(0, -z));
    }
}
