using System;
using System.IO;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The built-in controller held off for another controller (ExternalControllerSwitch). While the hold is on, the
    /// device's controller switch as everyone else gets it (<see cref="Handheld.Current"/>'s ControllerPower) says the
    /// controller is off and switches nothing, so a sleep, a wake, Quick Resume's resume or the start-up check can't
    /// bring the built-in back behind it; only the hold's owner switches the real one (<see cref="Real"/>). The hold is a
    /// flag file next to the sleep's own (Sleep.ControlsPower's), so a hold left by a run that crashed or was ended by
    /// an update is still there at the next start, where its owner decides whether it stays.
    /// </summary>
    internal static class ControllerPowerHold
    {
        private const string FileName = "external-controller-hold";
        private static readonly object Gate = new();
        // Read from the file once, then kept here: IsOff is asked often.
        private static bool? _active;

        /// <summary>The built-in controller is held off for another controller (the flag file is there).</summary>
        internal static bool Active
        {
            get
            {
                lock (Gate)
                {
                    if (_active is bool known) return known;
                    try { _active = File.Exists(StateFile); }
                    catch { _active = false; }
                    return _active.Value;
                }
            }
        }

        /// <summary>Take the hold: the flag file is written first, so a crash from here on still finds it. False when it couldn't be.</summary>
        internal static bool Take(string why)
        {
            lock (Gate)
            {
                try { File.WriteAllText(StateFile, DateTime.UtcNow.ToString("O")); }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[ExternalController] hold not taken (flag not written): {ex.Message}");
                    return false;
                }
                _active = true;
            }
            DebugLogger.Log($"[ExternalController] built-in controls held off: {why}");
            return true;
        }

        /// <summary>Let go of the hold. The controller is the caller's to switch on first.</summary>
        internal static void Release(string why)
        {
            lock (Gate)
            {
                if (_active == false) return;
                try { File.Delete(StateFile); }
                catch (Exception ex) { DebugLogger.Log($"[ExternalController] couldn't remove the hold's flag: {ex.Message}"); }
                _active = false;
            }
            DebugLogger.Log($"[ExternalController] hold released: {why}");
        }

        /// <summary><paramref name="handheld"/> with its controller switch behind the hold (as it is where it has none).</summary>
        internal static IHandheld Guard(IHandheld handheld) =>
            handheld.ControllerPower is { } power ? new HoldingHandheld(handheld, new HeldControllerPower(power)) : handheld;

        /// <summary>The device's own switch behind <paramref name="power"/>, for the hold's owner alone.</summary>
        internal static IControllerPower? Real(IControllerPower? power) => power is HeldControllerPower held ? held.Inner : power;

        private static string StateFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);
    }

    /// <summary>
    /// A device's controller switch as everyone but the hold's owner gets it: the device's own while there is no hold;
    /// while there is (<see cref="ControllerPowerHold.Active"/>), the controller counts as off, switching it off does
    /// nothing more and says it went, and nothing switches it on or restarts it.
    /// </summary>
    internal sealed class HeldControllerPower : IControllerPower
    {
        internal HeldControllerPower(IControllerPower inner) => Inner = inner;

        /// <summary>The device's own switch.</summary>
        internal IControllerPower Inner { get; }

        public bool Present => Inner.Present;
        public bool IsOff => ControllerPowerHold.Active || Inner.IsOff;

        public bool TurnOff()
        {
            if (ControllerPowerHold.Active) return true;
            return Inner.TurnOff();
        }

        public void TurnOn(Action<Action>? post)
        {
            if (ControllerPowerHold.Active)
            {
                DebugLogger.Log("[ExternalController] built-in controls left off: held for another controller");
                return;
            }
            Inner.TurnOn(post);
        }

        public bool RestartTasksAvailable => Inner.RestartTasksAvailable;
        public bool RestartTasksInstalled => Inner.RestartTasksInstalled;

        public bool StartRestart()
        {
            if (ControllerPowerHold.Active)
            {
                DebugLogger.Log("[ExternalController] built-in gamepad not restarted: held off for another controller");
                return false;
            }
            return Inner.StartRestart();
        }

        public IWindowsGamepad? WindowsGamepad => Inner.WindowsGamepad;
        public string? RestartNoteKey => Inner.RestartNoteKey;
        public bool OffersGamepadOnly => Inner.OffersGamepadOnly;
        public bool OffersModeSwitch => Inner.OffersModeSwitch;
        public bool ModeSwitchChosen => Inner.ModeSwitchChosen;
        public void ChooseModeSwitch(bool on) => Inner.ChooseModeSwitch(on);

        public bool TurnOffForFreeze()
        {
            if (ControllerPowerHold.Active) return true;
            return Inner.TurnOffForFreeze();
        }

        public void TurnOnBeforeExit(Action<Action>? post)
        {
            if (ControllerPowerHold.Active)
            {
                DebugLogger.Log("[ExternalController] built-in controls left off: held for another controller");
                return;
            }
            Inner.TurnOnBeforeExit(post);
        }
        public bool HasWholeSwitch => Inner.HasWholeSwitch;

        public bool ReconnectWhole()
        {
            if (ControllerPowerHold.Active)
            {
                DebugLogger.Log("[ExternalController] built-in controller not reconnected: held off for another controller");
                return false;
            }
            return Inner.ReconnectWhole();
        }

        /// <summary>Nothing while the hold is on: the device's own follow-up (a Legion's switch-on retry) would bring the built-in back.</summary>
        public void DevicesChanged()
        {
            if (ControllerPowerHold.Active) return;
            Inner.DevicesChanged();
        }

        /// <summary>Passed on while held too: the device decides what a hold allows (an Ally's lights, never a switch-on).</summary>
        public void Woke() => Inner.Woke();
    }

    /// <summary>A handheld as it is, but for its controller switch, which goes through the hold (<see cref="HeldControllerPower"/>).</summary>
    internal sealed class HoldingHandheld : IHandheld
    {
        private readonly IHandheld _inner;

        internal HoldingHandheld(IHandheld inner, IControllerPower power)
        {
            _inner = inner;
            ControllerPower = power;
        }

        public string Name => _inner.Name;
        public HandheldFamily Family => _inner.Family;
        public bool Experimental => _inner.Experimental;
        public string? OemSoftware => _inner.OemSoftware;
        public IThermalControl? Thermal => _inner.Thermal;
        public IChargeLimit? ChargeLimit => _inner.ChargeLimit;
        public IGraphicsMemory? GraphicsMemory => _inner.GraphicsMemory;
        public ISensorReadings? Sensors => _inner.Sensors;
        public IControllerPower? ControllerPower { get; }
        public IPowerButton? PowerButton => _inner.PowerButton;
        public IStickLighting? Lighting => _inner.Lighting;
        public IPowerLight? PowerLight => _inner.PowerLight;
        public IControllerConfig? ControllerConfig => _inner.ControllerConfig;
        public IDeviceButtons? DeviceButtons => _inner.DeviceButtons;
        public IPowerLevels? PowerLevels => _inner.PowerLevels;
    }
}
