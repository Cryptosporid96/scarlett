using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A Lenovo Legion Go (<see cref="LegionModel"/>), supported as experimental: its extra buttons, the stick lights,
    /// the controller's vibration strength, the fan (full speed, and curve presets on the Go S), the charge limit, the
    /// power button light, video memory where the BIOS has the setting (<see cref="LegionGraphicsMemory"/>) and the APU's
    /// temperature, and Enhanced sleep: the power button (<see cref="LegionPowerButton"/>) and the gamepad
    /// switched off around sleep (<see cref="LegionControllerPower"/>); power limits are PowerService's (LegionPower), with
    /// power levels of its own (<see cref="LegionPowerLevels"/>: the watts of Lenovo's modes by default).
    /// </summary>
    internal sealed class LegionHandheld : IHandheld
    {
        private readonly LegionModel _model;

        internal LegionHandheld(LegionModel model)
        {
            _model = model;
            GraphicsMemory = new LegionGraphicsMemory(model);
            Thermal = new LegionThermal(model);
            Sensors = new LegionSensors(model);
            PowerLevels = new LegionPowerLevels(model);
        }

        public string Name => _model.Name;
        public HandheldFamily Family => Handheld.FamilyFor(null, _model);
        public bool Experimental => true;
        public string? OemSoftware => "Legion Space";
        public IThermalControl? Thermal { get; }
        public IChargeLimit? ChargeLimit { get; } = new LegionChargeLimit();
        public IGraphicsMemory? GraphicsMemory { get; }
        public ISensorReadings? Sensors { get; }
        public IControllerPower? ControllerPower => LegionControllerPower.For(_model);
        public IPowerButton? PowerButton => LegionPowerButton.For(_model);
        public IStickLighting? Lighting { get; } = new LegionStickLighting();
        public IPowerLight? PowerLight { get; } = new LegionPowerLight();
        public IControllerConfig? ControllerConfig { get; } = new LegionControllerConfig();
        public IDeviceButtons? DeviceButtons { get; } = new LegionDeviceButtons();
        public IPowerLevels? PowerLevels { get; }
    }
}
