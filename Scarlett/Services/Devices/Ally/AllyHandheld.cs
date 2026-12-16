using Scarlett.Services.Power;
using System.Linq;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A ROG Ally: one of <see cref="AllyModel.Models"/>, or a newer one Scarlett doesn't know yet
    /// (<see cref="AllyModel.Unrecognized"/>). Each capability wraps the Ally code that was there before, unchanged;
    /// where that code only counted a known model (the device buttons, the model's Xbox button), a newer one is
    /// left out here too.
    /// </summary>
    internal sealed class AllyHandheld : IHandheld
    {
        private readonly AllyModel _model;

        internal AllyHandheld(AllyModel model)
        {
            _model = model;
            // A newer Ally is a model made up from its board code, never one of the known ones.
            bool known = AllyModel.Models.Contains(model);
            PowerButton = new AllyPowerButton(model, known);
            DeviceButtons = known ? new AllyDeviceButtons(model) : null;
            PowerLevels = model.HasOwnLevels ? new AllyPowerLevels(model) : null;
        }

        public string Name => _model.Name;
        public HandheldFamily Family => HandheldFamily.Ally;
        public bool Experimental => false;
        public string? OemSoftware => "Armoury Crate";
        public IThermalControl? Thermal { get; } = new AllyThermal();
        public IChargeLimit? ChargeLimit { get; } = new AllyChargeLimit();
        /// <summary>Whichever video memory setting the firmware has (a newer Ally's too): none hides the row.</summary>
        public IGraphicsMemory? GraphicsMemory { get; } = new AllyGraphicsMemory();
        public ISensorReadings? Sensors => AsusAcpiSensors.Instance;
        public IControllerPower? ControllerPower { get; } = new AllyControllerPower();
        public IPowerButton? PowerButton { get; }
        public IStickLighting? Lighting { get; } = new AllyStickLighting();
        public IPowerLight? PowerLight => null;
        public IControllerConfig? ControllerConfig { get; } = new AllyControllerConfig();
        public IDeviceButtons? DeviceButtons { get; }
        /// <summary>
        /// ASUS's own Silent / Performance / Turbo where they aren't Scarlett's fixed 13 / 17 / 25 W (the original Ally's
        /// 10 / 15 / 25 W); null on the others, whose levels are those fixed ones (the Ally X's).
        /// </summary>
        public IPowerLevels? PowerLevels { get; }
    }
}
