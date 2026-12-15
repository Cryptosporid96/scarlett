using System;
using System.Threading;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Follows an Ally's controller as it comes back (a wake, Windows saying devices changed) and does what
    /// <see cref="AllyControllerReturnRules"/> decides: the lights sent again once the gamepad is back (the X20's Xbox
    /// button light is lost whenever the chip restarts), or a controller left switched off brought back on. Every notice
    /// returns at once; the looks run on a pool thread, one at a time, each a few milliseconds (a switch-on up to 10 s).
    /// </summary>
    internal static class AllyControllerReturn
    {
        private static readonly object Gate = new();
        private static readonly AllyControllerReturnRules.State State = new();
        private static Timer? _timer;
        private static string _lastSaid = "";

        /// <summary>The device woke (any thread): the chip has restarted, so the lights are owed once the gamepad is back.</summary>
        public static void Woke()
        {
            lock (Gate) State.Woke();
            LookIn(AllyControllerReturnRules.Settle);
        }

        /// <summary>Windows said devices changed (any thread): look once the notices settle.</summary>
        public static void Notice() => LookIn(AllyControllerReturnRules.Settle);

        private static void LookIn(TimeSpan after)
        {
            lock (Gate)
            {
                _timer ??= new Timer(_ => Look());
                _timer.Change(after, Timeout.InfiniteTimeSpan);
            }
        }

        private static void Look()
        {
            try
            {
                AllyControllerReturnRules.Step step;
                // Whole looks one at a time: a switch-on blocks, and the notices it causes queue the next look behind it.
                lock (State)
                {
                    bool gamepad = AllyController.GamepadPresent();
                    bool leftOff = !gamepad && AllyController.LeftOff();
                    bool heldOff = ControlsPower.IsOff || ControllerPowerHold.Active || PowerService.ThirdPartyHasButtons;
                    lock (Gate) step = AllyControllerReturnRules.Decide(State, TimeSpan.FromMilliseconds(Environment.TickCount64), gamepad, leftOff, heldOff);
                    if (step.Why.Length > 0 && step.Why != _lastSaid) DebugLogger.Log($"[Ally] controller: {step.Why}");
                    _lastSaid = step.Why;
                    switch (step.Kind)
                    {
                        case AllyControllerReturnRules.Kind.LightsAgain:
                            // A moment for the chip to finish coming up; the light goes first, then any rings Scarlett set.
                            AllyLighting.Reapply("the controller came back", 500);
                            break;
                        case AllyControllerReturnRules.Kind.SwitchOn:
                            DebugLogger.Log("[Ally] controller left off: switching it on");
                            // Through the hold (Handheld.Current), so nothing is switched on behind another controller.
                            Handheld.Current.ControllerPower?.TurnOn(null);
                            break;
                    }
                }
                if (step.Kind is AllyControllerReturnRules.Kind.LookAgain or AllyControllerReturnRules.Kind.SwitchOn) LookIn(step.After);
            }
            catch (Exception ex) { DebugLogger.Log($"[Ally] looking at the controller failed: {ex.Message}"); }
        }
    }
}
