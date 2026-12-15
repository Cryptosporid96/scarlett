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

        /// <summary>How many times switching back to XInput is tried in one go before it is left to the next start.</summary>
        internal const int MaxTries = 3;

        internal enum Next { Done, TryAgain, GiveUp }

        /// <summary>
        /// After one try at switching back: done once Windows has the XInput gamepad again (not just the controller's
        /// USB id); otherwise another try, up to <see cref="MaxTries"/>.
        /// </summary>
        internal static Next AfterTry(bool gamepadBack, int tries) =>
            gamepadBack ? Next.Done : tries >= MaxTries ? Next.GiveUp : Next.TryAgain;

        /// <summary>
        /// Whether a try writes XInput: not when the controller already reads XInput (then only its return to Windows is
        /// waited for), so the setting is written as little as it can be.
        /// </summary>
        internal static bool WriteXInput(bool? readXInput) => readXInput != true;
    }
}
