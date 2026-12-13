namespace Scarlett.Models
{
    /// <summary>
    /// A game's own settings (Game preset), kept by game key in <see cref="ScarlettSettingsData.GamePresets"/>. While it is
    /// on, Scarlett puts these in force whenever the game is the one running, and puts the normal settings back when it
    /// leaves; changes made on Command Center while it is on are saved here. Off, it is kept as it is, so turning it on
    /// again brings it back. Services.GamePresetRules has the rules, Services.GamePresets applies them.
    /// </summary>
    public sealed class GamePreset
    {
        /// <summary>The game uses this preset. Off: it uses the normal settings, and the preset waits.</summary>
        public bool On { get; set; }
        /// <summary>Power limit (W) on battery: 0 = Windows decides, -1 = the normal limit.</summary>
        public int WattsBattery { get; set; } = -1;
        /// <summary>Power limit (W) plugged in: 0 = Windows decides, -1 = the normal limit.</summary>
        public int WattsPlugged { get; set; } = -1;
        /// <summary>Frame rate limit (FPS, 0 = off); null = the normal limit.</summary>
        public int? FrameLimit { get; set; }
        /// <summary>The way of control on battery (a Services.Power.PowerWays id); null = Manual.</summary>
        public string? WayBattery { get; set; }
        /// <summary>The way of control plugged in (a Services.Power.PowerWays id); null = Manual.</summary>
        public string? WayPlugged { get; set; }
        /// <summary>Dynamic's frame rate target on battery (FPS); 0 = never chosen.</summary>
        public int DynamicFpsBattery { get; set; }
        /// <summary>Dynamic's frame rate target plugged in (FPS); 0 = never chosen.</summary>
        public int DynamicFpsPlugged { get; set; }
        /// <summary>The screen, the graphics driver's features, CPU boost and the fan mode. Never null.</summary>
        public PresetValues Values { get; set; } = new();
    }

    /// <summary>
    /// The settings a game preset holds besides its power and frame rate limits, each one device-wide: the screen's
    /// resolution and refresh rate, RSR and its sharpness, FSR 4, AFMF, CPU boost and the fan mode. Also how the normal
    /// settings are kept while a preset is in force (<see cref="ScarlettSettingsData.GamePresetNormal"/>). Null: not
    /// held (the device doesn't have it, or it couldn't be read), so nothing is written for it.
    /// </summary>
    public sealed class PresetValues
    {
        public int? Width { get; set; }
        public int? Height { get; set; }
        /// <summary>Hz.</summary>
        public int? RefreshRate { get; set; }
        public bool? Rsr { get; set; }
        /// <summary>RSR's sharpness, on the driver's own scale.</summary>
        public int? RsrSharpness { get; set; }
        public bool? Fsr4 { get; set; }
        /// <summary>AMD Fluid Motion Frames (the driver's frame generation).</summary>
        public bool? FrameGen { get; set; }
        public bool? CpuBoost { get; set; }
        /// <summary>A fan mode id of the device's (IThermalControl.Choices).</summary>
        public string? FanMode { get; set; }

        public PresetValues Copy() => (PresetValues)MemberwiseClone();
    }
}
