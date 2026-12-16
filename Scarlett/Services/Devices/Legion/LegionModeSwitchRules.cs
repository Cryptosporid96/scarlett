namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The rules of the Legion controller's mode switch for sleep (<see cref="LegionControllerPower"/>), apart for the
    /// tests: which models have it, what the flag file says, and when switching back is done or given up.
    /// </summary>
    internal static class LegionModeSwitchRules
    {
        /// <summary>
        /// The models it is offered on: only the Go 2, where it was tried (2026-12-15). The original Go has the same
        /// command once it runs the 2025 firmware (USB ids 61EB–61EE) and none known before; the Go S has its own. Each
        /// is added here once it has been tried on one.
        /// </summary>
        internal static bool OfferedOn(string modelId) => modelId == "legion-go-2";

        /// <summary>What the flag file holds: the gamepad's USB interface switched off in Windows, or the controller's mode.</summary>
        internal const string GamepadFlag = "gamepad", ModeFlag = "mode";

        internal enum Flag { None, Gamepad, Mode }

        /// <summary>
        /// What the flag file says was switched. A file from before the mode switch existed (any other text) is the
        /// gamepad's interface, the only switch there was.
        /// </summary>
        internal static Flag FlagOf(bool exists, string? content) =>
            !exists ? Flag.None : content?.Trim() == ModeFlag ? Flag.Mode : Flag.Gamepad;

        /// <summary>How many times XInput is written in one go, and again after Windows says devices changed, before it is left to the next start.</summary>
        internal const int MaxTries = 3;

        /// <summary>
        /// The controller is back in Xbox mode: it reads XInput and its XInput USB id (61EB) is on the bus. Windows.Gaming.Input
        /// is not asked here: on a Go 2 it went silent after a wake while the controller itself was there (QuickResume).
        /// </summary>
        internal static bool Back(bool? readXInput, bool xinputOnBus) => readXInput == true && xinputOnBus;

        internal enum Next { Done, TryAgain, GiveUp }

        /// <summary>After one try at switching back: done once it is <see cref="Back"/>; otherwise another try, up to <see cref="MaxTries"/>.</summary>
        internal static Next AfterTry(bool back, int tries) =>
            back ? Next.Done : tries >= MaxTries ? Next.GiveUp : Next.TryAgain;

        /// <summary>
        /// Whether a try writes XInput: not when the controller already reads XInput (then only its return to the bus is
        /// waited for), so the setting is written as little as it can be.
        /// </summary>
        internal static bool WriteXInput(bool? readXInput) => readXInput != true;

        internal enum Look { Nothing, ClearFlag, WriteXInput }

        /// <summary>
        /// Windows said devices changed while the flag says the mode was switched: the flag goes as soon as the controller
        /// is back in Xbox mode, whoever switched it (Scarlett, or the controller's own mode switch), even while a frozen
        /// game holds it off. Otherwise, unless it is held off for a frozen game, a controller that reads DirectInput is
        /// switched back, up to <see cref="MaxTries"/> writes until it is back.
        /// </summary>
        internal static Look AfterNotice(Flag flag, bool heldForFrozenGame, bool? readXInput, bool xinputOnBus, int writes)
        {
            if (flag != Flag.Mode) return Look.Nothing;
            if (Back(readXInput, xinputOnBus)) return Look.ClearFlag;
            if (heldForFrozenGame) return Look.Nothing;
            return readXInput == false && writes < MaxTries ? Look.WriteXInput : Look.Nothing;
        }

        /// <summary>
        /// The most the switch to DirectInput may hold up the sleep screen: the XInput gamepad leaving the bus and the
        /// DirectInput controller arriving (about 3 s on a Go 2). Past it, XInput is written back (the write only, no
        /// wait) and the device sleeps without the switch; the thaw's switch-on confirms it.
        /// </summary>
        internal static readonly System.TimeSpan SwitchOffBudget = System.TimeSpan.FromSeconds(8);

        internal enum AfterWrite { Wait, GiveUp }

        /// <summary>
        /// The DirectInput write's outcome: wait for the XInput gamepad to leave when it was taken, or when the controller
        /// reads DirectInput anyway; otherwise give up at once (no controller, no command for it, a refusal).
        /// </summary>
        internal static AfterWrite AfterDirectInputWrite(bool? taken, bool? readXInput) =>
            taken == true || (taken == false && readXInput == false) ? AfterWrite.Wait : AfterWrite.GiveUp;
    }
}
