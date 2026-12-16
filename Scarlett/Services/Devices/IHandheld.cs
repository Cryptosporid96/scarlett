namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The handheld Scarlett runs on (<see cref="Handheld.Current"/>): who it is, and what it can do. Pages and
    /// generic services ask this instead of checking for a model, so a device that gains a feature only needs its own
    /// capability, not a new check at every caller. A capability that is null is one the device doesn't have at all:
    /// its rows stay hidden. One that is there may still be unavailable for now (see each capability's own
    /// availability), which is checked when asked, as before.
    /// </summary>
    internal interface IHandheld
    {
        /// <summary>The model's name, as its maker writes it ("ROG Ally X", "Lenovo Legion Go S"). For logs.</summary>
        string Name { get; }
        HandheldFamily Family { get; }
        /// <summary>Scarlett recognizes this device but hasn't been confirmed on it by its author (the Legion Go line-up).</summary>
        bool Experimental { get; }
        /// <summary>The maker's control software, as shown to the user ("Armoury Crate", "Legion Space"), or null for none.</summary>
        string? OemSoftware { get; }

        /// <summary>The firmware's fan profiles.</summary>
        IThermalControl? Thermal { get; }
        /// <summary>A battery charge limit Scarlett can set.</summary>
        IChargeLimit? ChargeLimit { get; }
        /// <summary>The memory the firmware sets aside for the graphics, chosen in Settings; it applies after a restart.</summary>
        IGraphicsMemory? GraphicsMemory { get; }
        /// <summary>Temperatures and fan speed, for the Command Center widget.</summary>
        ISensorReadings? Sensors { get; }
        /// <summary>The built-in controller switched off and on around sleep and download mode.</summary>
        IControllerPower? ControllerPower { get; }
        /// <summary>The power button as Enhanced sleep sees it.</summary>
        IPowerButton? PowerButton { get; }
        /// <summary>The lights around the sticks.</summary>
        IStickLighting? Lighting { get; }
        /// <summary>The power button's light, on or off.</summary>
        IPowerLight? PowerLight { get; }
        /// <summary>What the built-in controller's own chip takes from Scarlett.</summary>
        IControllerConfig? ControllerConfig { get; }
        /// <summary>The device's extra front buttons, as far as Scarlett handles them.</summary>
        IDeviceButtons? DeviceButtons { get; }
        /// <summary>Power levels of the device's own (a Legion Go's, an original Ally's); null where they are Scarlett's fixed 13 / 17 / 25 W.</summary>
        IPowerLevels? PowerLevels { get; }
    }
}
