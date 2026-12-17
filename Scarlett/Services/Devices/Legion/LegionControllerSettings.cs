namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What Scarlett keeps about a Legion controller between runs (ScarlettSettingsData.LegionController). The lighting
    /// and vibration values themselves are the shared settings the Ally uses too (StickLighting, DefaultVibration,
    /// GameVibration). A settings file copied from another device could hold vibration values: Scarlett only writes a
    /// strength on a Legion once the user picked one on it, which <see cref="VibrationSetOn"/> says (the handheld's
    /// name, as IHandheld.Name); the touchpad likewise (<see cref="TouchpadSetOn"/>). The lights follow AllyLighting's
    /// rule: nothing until a lighting row was changed.
    /// </summary>
    public sealed class LegionControllerSettings
    {
        /// <summary>The handheld the user last changed a vibration strength on. Vibration is only written where this is this device.</summary>
        public string? VibrationSetOn { get; set; }
        /// <summary>
        /// The lights as read before Scarlett's first write (LegionLightsRead.Describe), "unreadable" on firmware without
        /// a read command; null until the first write. Kept for the log: the lighting rows have no "leave as it was".
        /// </summary>
        public string? LightsOriginal { get; set; }
        /// <summary>The vibration strength (LegionVibration) read before Scarlett's first write; null when it couldn't be read.</summary>
        public int? VibrationOriginal { get; set; }
        /// <summary>Scarlett wrote a vibration strength and hasn't put the device's own back since.</summary>
        public bool VibrationWritten { get; set; }
        /// <summary>
        /// The handheld the user last switched the touchpad on (IHandheld.Name). The touchpad is only written where this
        /// is this device, so a settings file copied from another one writes nothing.
        /// </summary>
        public string? TouchpadSetOn { get; set; }
        /// <summary>The user's touchpad choice (on or off), sent again whenever the controller comes back.</summary>
        public bool TouchpadOn { get; set; } = true;
        /// <summary>
        /// The back buttons (device button ids, "y1") Scarlett has set inside the controller to send a controller button
        /// and not disabled since. Only these are ever written back to disabled, so a mapping made in Legion Space stays;
        /// handing the device back disables them all. Null: none.
        /// </summary>
        public System.Collections.Generic.List<string>? BackButtonsMapped { get; set; }
        /// <summary>
        /// Switch controller mode (experimental, off by default): before a game is frozen for sleep the controller goes to
        /// DirectInput, and back to XInput once the game runs (LegionControllerPower). Only used on models that have it.
        /// </summary>
        public bool ModeSwitchForSleep { get; set; }
        /// <summary>
        /// The right controller's gyro as it was before Scarlett set it to move the right stick (LegionGyroStick): its
        /// output, activation buttons and settings in hex, read before the first write. Put back, then cleared, when
        /// Scarlett turns it off (also at the next start after a run that ended with it on). Null: Scarlett hasn't
        /// changed the gyro, so it is left alone (Legion Space may have set it).
        /// </summary>
        public string? GyroStickOriginal { get; set; }
    }
}
