using System;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What to do when an Ally's controller may have come back (a wake, Windows saying devices changed): looked at once the
    /// notices have settled, by <see cref="AllyControllerReturn"/>. Two things it watches for:
    /// <list type="bullet">
    /// <item>The gamepad is there again after it was missing, or after a wake: the chip has restarted, and it forgets the
    /// X20's Xbox button light (and any rings Scarlett set) when it does. The lights are sent again then, rather than only
    /// at a fixed 3 s after the wake, which a chip still coming back misses.</item>
    /// <item>The chip is there but its gamepad isn't (AllyController.LeftOff), and nothing of Scarlett's holds it off: the
    /// controller was left switched off. After <see cref="LeftOffFor"/> it is switched on, as every start already does,
    /// at most <see cref="MaxSwitchOns"/> times until the gamepad is seen again.</item>
    /// </list>
    /// Pure: the tests check it. Times are any monotonic clock.
    /// </summary>
    internal static class AllyControllerReturnRules
    {
        /// <summary>How long after the last notice the controller is looked at: the chip comes back in a burst of device changes.</summary>
        internal static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(1500);

        /// <summary>
        /// How long the chip must be there without its gamepad before it is switched on. Longer than a wake takes to bring
        /// the gamepad back by itself (about a second after the chip), and than Quick Resume's gamepad restart waits (6 s).
        /// </summary>
        internal static readonly TimeSpan LeftOffFor = TimeSpan.FromSeconds(8);

        /// <summary>Switch-ons tried until the gamepad is seen again.</summary>
        internal const int MaxSwitchOns = 2;

        internal enum Kind
        {
            /// <summary>Nothing to do.</summary>
            Nothing,
            /// <summary>The gamepad is back: send the lights again.</summary>
            LightsAgain,
            /// <summary>Look again after <see cref="Step.After"/>.</summary>
            LookAgain,
            /// <summary>Switch the controller on.</summary>
            SwitchOn,
        }

        internal readonly record struct Step(Kind Kind, TimeSpan After = default, string Why = "");

        /// <summary>What was seen at earlier looks. <see cref="Had"/>: the gamepad at the last look (null: never looked).</summary>
        internal sealed class State
        {
            public bool? Had;
            /// <summary>Since when the chip has been there without its gamepad (null: it isn't).</summary>
            public TimeSpan? LeftOffSince;
            public int SwitchOns;

            /// <summary>The device woke: the chip has restarted, so the lights are owed once the gamepad is seen.</summary>
            public void Woke() => Had = false;
        }

        /// <param name="gamepad">Windows has the built-in gamepad (AllyController.GamepadPresent).</param>
        /// <param name="leftOff">The chip is there and its gamepad isn't (AllyController.LeftOff).</param>
        /// <param name="heldOff">Scarlett has it off on purpose (its switch-off flag, the hold for another controller), or another app has the controller.</param>
        internal static Step Decide(State state, TimeSpan now, bool gamepad, bool leftOff, bool heldOff)
        {
            if (gamepad)
            {
                // The first look after start is only a baseline: start sends the lights itself.
                bool back = state.Had == false;
                state.Had = true;
                state.LeftOffSince = null;
                state.SwitchOns = 0;
                return back ? new Step(Kind.LightsAgain, Why: "the gamepad is back") : new Step(Kind.Nothing);
            }
            state.Had = false;
            if (!leftOff || heldOff)
            {
                // Gone with its chip (standby, re-enumerating), or off on purpose: nothing to bring back.
                state.LeftOffSince = null;
                return new Step(Kind.Nothing);
            }
            if (state.LeftOffSince is not { } since)
            {
                state.LeftOffSince = now;
                return new Step(Kind.LookAgain, LeftOffFor, "the chip is there without its gamepad");
            }
            var waited = now - since;
            if (waited < LeftOffFor) return new Step(Kind.LookAgain, LeftOffFor - waited, "the chip is there without its gamepad");
            if (state.SwitchOns >= MaxSwitchOns) return new Step(Kind.Nothing, Why: "switched on twice and still no gamepad");
            state.SwitchOns++;
            state.LeftOffSince = now;
            return new Step(Kind.SwitchOn, LeftOffFor, $"the chip has been there without its gamepad for {waited.TotalSeconds:0} s and nothing holds it off");
        }
    }
}
