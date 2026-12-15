using System;
using Scarlett.Services.Sleep;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Ally's controller switched off and on: <see cref="ControlsPower"/> (the chip's switch, or only the gamepad's
    /// with <see cref="GamepadRestart"/> set up), found through <see cref="AllyController"/>.
    /// </summary>
    internal sealed class AllyControllerPower : IControllerPower
    {
        public bool Present => AllyController.Present;
        public bool IsOff => ControlsPower.IsOff;
        public bool TurnOff() => ControlsPower.TurnOff();
        public void TurnOn(Action<Action>? post) => ControlsPower.TurnOn(post);
        public bool RestartTasksAvailable => GamepadRestart.Available;
        public bool RestartTasksInstalled => GamepadRestart.Installed;
        public bool StartRestart() => GamepadRestart.Start();
        public IWindowsGamepad? WindowsGamepad { get; } = new AllyWindowsGamepad();
        /// <summary>The chip's "controller disabled" switch, which Quick Resume always fell back on here.</summary>
        public bool HasWholeSwitch => true;
        public bool ReconnectWhole() => AllyController.Reconnect();
        /// <summary>The lights sent again once the gamepad is back, and a controller left off brought back (<see cref="AllyControllerReturn"/>).</summary>
        public void DevicesChanged() => AllyControllerReturn.Notice();
        public void Woke() => AllyControllerReturn.Woke();
    }

    /// <summary>The Ally's gamepad as GamepadRestart always found it: <see cref="AllyController"/>'s checks, unchanged.</summary>
    internal sealed class AllyWindowsGamepad : IWindowsGamepad
    {
        public bool ControllerPresent => AllyController.Present;
        public bool GamepadPresent() => AllyController.GamepadPresent();
        public GamepadInterfaceIds Ids => GamepadInterfaceIds.Ally;
    }
}
