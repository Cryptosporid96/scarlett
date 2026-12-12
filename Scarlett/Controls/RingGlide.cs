using System;

namespace Scarlett.Controls
{
    /// <summary>
    /// The cover grid's focus ring gliding to the next cover, as one compositor animation. The ring has always eased in by
    /// the same fraction of the way left on every frame (Motion.RingSpeed per second: 1 - e^(-speed·t) of the way after t
    /// seconds) and stopped once less than <see cref="Settle"/> of a pixel was left. That is the compositor's exponential
    /// ease-out with exponent k = ln(distance / Settle) over k / speed seconds: (1 - e^(-k·τ)) / (1 - e^(-k)) at τ of the
    /// way through, the same curve, scaled by at most <see cref="Settle"/> so that it ends on the cover rather than
    /// stopping just short of it. Both axes go by the longer move, so they keep together as before.
    /// The UI thread keeps the plan to know where the ring is when the next press comes, without asking the compositor.
    /// WinUI-free, so the curve can be tested against the old frame-by-frame steps.
    /// </summary>
    internal readonly record struct RingGlide(double FromX, double FromY, double ToX, double ToY, double Seconds, double Exponent)
    {
        /// <summary>Closer than this (in pixels) and the ring is there.</summary>
        internal const double Settle = 0.3;

        /// <summary>Shorter than this (seconds) and the ring is put there: the compositor refuses a zero duration.</summary>
        internal const double Shortest = 0.001;

        /// <summary>Already at its place: nothing to animate.</summary>
        internal static RingGlide At(double x, double y) => new(x, y, x, y, 0, 0);

        /// <summary>From where the ring is to the cover's place, at <paramref name="speed"/> (Motion.RingSpeed).</summary>
        internal static RingGlide Plan(double fromX, double fromY, double toX, double toY, double speed)
        {
            double distance = Math.Max(Math.Abs(toX - fromX), Math.Abs(toY - fromY));
            if (distance < Settle || speed <= 0 || double.IsInfinity(speed)) return At(toX, toY);
            double k = Math.Log(distance / Settle), seconds = k / speed;
            if (seconds < Shortest) return At(toX, toY);
            return new RingGlide(fromX, fromY, toX, toY, seconds, k);
        }

        /// <summary>Nothing to animate: the ring is put at its place.</summary>
        internal bool Jumps => Seconds <= 0;

        /// <summary>How far along the way the ring is <paramref name="elapsed"/> seconds after it set off, 0 to 1.</summary>
        internal double Progress(double elapsed)
        {
            if (Jumps || elapsed >= Seconds) return 1;
            if (elapsed <= 0) return 0;
            double tau = elapsed / Seconds;
            return (1 - Math.Exp(-Exponent * tau)) / (1 - Math.Exp(-Exponent));
        }

        /// <summary>Where the ring is <paramref name="elapsed"/> seconds after it set off.</summary>
        internal (double X, double Y) Position(double elapsed)
        {
            double p = Progress(elapsed);
            return (FromX + (ToX - FromX) * p, FromY + (ToY - FromY) * p);
        }
    }
}
