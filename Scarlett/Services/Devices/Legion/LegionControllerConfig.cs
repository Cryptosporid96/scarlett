using Scarlett.Models;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What a Legion's controller takes from Scarlett (experimental): no gamepad button remapping, trigger ranges or dead
    /// zones (no open protocol for them), and vibration strength, the touchpad switch and back buttons sent as
    /// controller buttons on the Go and Go 2 (none of these commands is known on the Go S). Gyro aiming as mouse
    /// needs nothing here: on the Go 2 Windows lists the tablet's own gyroscope, which gyro aiming reads, so it follows
    /// the tablet rather than a detached controller. Gyro as right stick is the right controller's own (LegionGyroStick),
    /// on the Go 2 only, where its commands were found: it follows the right controller, attached or not.
    /// </summary>
    internal sealed class LegionControllerConfig : IControllerConfig
    {
        private readonly LegionVibrationStrength _vibration = new();
        private readonly LegionTouchpad _touchpad = new();
        private readonly LegionBackButtonRemap _backButtons = new();
        private readonly LegionGyroStick _gyroStick = new();

        /// <summary>The Go S, with built-in controls (the Go and Go 2 share their detachable controllers).</summary>
        private static bool GoS => Handheld.Current.Family == HandheldFamily.LegionGoS;

        public bool HardwareRemapping => false;
        public bool TriggerRanges => false;
        public bool Feel => false;
        // The bridge every device answers through until the Legion's back buttons get maps of their own.
        public bool IsBackButton(GamepadInputId id) => Handheld.IsBackButton(id);
        public bool IsBuiltInGamepad(ushort vendorId, ushort productId) => LegionButtons.IsBuiltInGamepad(vendorId, productId);
        public IVibrationStrength? Vibration => GoS ? null : _vibration;
        public ITouchpadSwitch? Touchpad => GoS ? null : _touchpad;
        public IBackButtonRemap? BackButtons => GoS ? null : _backButtons;
        public IGyroStick? GyroStick => Power.LegionModel.Current?.Id == "legion-go-2" ? _gyroStick : null;
    }
}
