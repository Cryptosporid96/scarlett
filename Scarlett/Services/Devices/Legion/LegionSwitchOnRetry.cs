using System;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// When to try again to switch a Legion's gamepad on after a switch-on failed (LegionControllerPower). A switch-on
    /// fails when the Xbox-mode controller isn't there: it is in another mode (FPS mode is 17EF:61EE, with no XInput
    /// gamepad), or right after a wake it hasn't come back yet (on a Go 2 it returns 1.6 to 4.4 s after the screen turns
    /// on). Before this the gamepad then stayed switched off in Windows until Scarlett's next start.
    /// Each "devices changed" notice from Windows is a reason to look (<see cref="Notice"/>); one look runs at a time, off
    /// the notice's thread, and a notice that comes while one runs is looked at when it ends (<see cref="LookEnded"/>).
    /// A look tries only while a switch-on failed and none has worked since, nothing switched the controller off again,
    /// the off flag is still there and the controller is in Xbox mode (<see cref="Next"/>); tries are at least
    /// <see cref="Spacing"/> apart and at most <see cref="MaxTries"/> per failure. Thread-safe. Pure: the tests check it.
    /// </summary>
    internal sealed class LegionSwitchOnRetry
    {
        /// <summary>The least time from one try to the next: a switch-on waits up to 5 s for the gamepad on its own.</summary>
        internal static readonly TimeSpan Spacing = TimeSpan.FromSeconds(3);

        /// <summary>Tries after one failed switch-on before giving up until the next start (or the next failure).</summary>
        internal const int MaxTries = 10;

        internal enum Kind
        {
            /// <summary>Try switching the gamepad on now (<see cref="Tried"/> afterwards).</summary>
            Try,
            /// <summary>Not yet: look again after <see cref="Step.Wait"/>.</summary>
            Wait,
            /// <summary>Nothing to do on this look.</summary>
            Skip,
        }

        /// <param name="Why">For the log: why a look did nothing.</param>
        internal readonly record struct Step(Kind Kind, TimeSpan Wait = default, string Why = "");

        private readonly object _gate = new();
        private bool _failed, _running, _pending, _gaveUp;
        private int _tries;
        private TimeSpan? _lastTry;

        /// <summary>A switch-on failed and none has worked since.</summary>
        internal bool Failed { get { lock (_gate) return _failed; } }

        /// <summary>Tries since the last failed switch-on that wasn't a retry.</summary>
        internal int Tries { get { lock (_gate) return _tries; } }

        /// <summary>A switch-on that wasn't a retry failed (TurnOn's own): retries start over.</summary>
        internal void SwitchOnFailed()
        {
            lock (_gate)
            {
                _failed = true;
                _gaveUp = false;
                _tries = 0;
                _lastTry = null;
            }
        }

        /// <summary>A switch-on worked: nothing more to retry.</summary>
        internal void SwitchedOn()
        {
            lock (_gate) { _failed = false; _gaveUp = false; }
        }

        /// <summary>The controller is being switched off again (TurnOff): it is meant to be off, so no retry.</summary>
        internal void SwitchingOff()
        {
            lock (_gate) { _failed = false; _gaveUp = false; _tries = 0; _lastTry = null; }
        }

        /// <summary>
        /// Windows said devices changed (any thread). True: start a look now (the caller queues it and calls
        /// <see cref="LookEnded"/> when it is over). False: nothing failed, or a look is running and will look again.
        /// </summary>
        internal bool Notice()
        {
            lock (_gate)
            {
                if (!_failed || _gaveUp) return false;
                if (_running) { _pending = true; return false; }
                _running = true;
                return true;
            }
        }

        /// <summary>
        /// Inside a look: whether to try now. <paramref name="now"/> is a monotonic clock; <paramref name="flagThere"/> the
        /// off flag; <paramref name="xboxMode"/> the controller is in Xbox mode. A <see cref="Kind.Try"/> counts as a try
        /// from here.
        /// </summary>
        internal Step Next(TimeSpan now, bool flagThere, bool xboxMode)
        {
            lock (_gate)
            {
                // Switched on meanwhile, or switched off on purpose: nothing to say.
                if (!_failed) return new(Kind.Skip);
                if (!flagThere)
                {
                    // Switched on some other way (a later TurnOn, the sign-in task): nothing left to do.
                    _failed = false;
                    return new(Kind.Skip, Why: "the gamepad isn't marked off any more");
                }
                if (_gaveUp) return new(Kind.Skip, Why: "gave up");
                if (_tries >= MaxTries)
                {
                    _gaveUp = true;
                    return new(Kind.Skip, Why: $"gave up after {MaxTries} tries");
                }
                if (!xboxMode) return new(Kind.Skip, Why: "the controller isn't in Xbox mode");
                if (_lastTry is { } last && now - last < Spacing) return new(Kind.Wait, Spacing - (now - last));
                _tries++;
                _lastTry = now;
                return new(Kind.Try);
            }
        }

        /// <summary>What the try <see cref="Next"/> asked for did.</summary>
        internal void Tried(bool on)
        {
            lock (_gate) { if (on) { _failed = false; _gaveUp = false; } }
        }

        /// <summary>
        /// The look is over. True: a notice came meanwhile and there is still something to retry, so look again at once
        /// (the look stays running). False: the next notice starts the next look.
        /// </summary>
        internal bool LookEnded()
        {
            lock (_gate)
            {
                bool again = _pending && _failed && !_gaveUp;
                _pending = false;
                _running = again;
                return again;
            }
        }
    }
}
