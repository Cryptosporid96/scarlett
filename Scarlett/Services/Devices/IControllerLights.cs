namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A controller's own way to set its stick lights: the Ally's Aura reports, the Legion's MCU commands. AllyLighting
    /// decides when and how the lights are written on every device (who has them, Windows Dynamic Lighting, download
    /// mode's dark screen) and hands the writing on the controller to this. Each device's <see cref="IStickLighting"/>
    /// gives its own (<see cref="IStickLighting.Controller"/>).
    /// </summary>
    internal interface IControllerLights
    {
        /// <summary>Scarlett knows how to set this model's lights on the controller.</summary>
        bool Supported { get; }
        /// <summary>Whether a Windows Dynamic Lighting device (a LampArray's PnP interface path) is this controller's lights.</summary>
        bool IsOwnLampArray(string deviceId);
        /// <summary>The way to the lights until the user picks one, on a controller that is a Dynamic Lighting device.</summary>
        StickLightingMode DefaultMode { get; }
        /// <summary>Whether the controller's own brightness dims this effect (otherwise Settings says the controller sets it).</summary>
        bool BrightnessDims(string? effect);
        /// <summary>
        /// Shows the lighting on the controller (off or dark: the lights off). <paramref name="user"/>: the user just
        /// changed it, so it is written even if the same look went out a moment ago. Blocks for a few milliseconds per
        /// report (off the UI thread), logs what it sent with [Lighting] or its own tag, and never throws.
        /// </summary>
        void Send(StickLighting lighting, bool dark, string why, bool user);
        /// <summary>Something else may have changed the lights, or the way to them changed: the next send writes everything.</summary>
        void Forget();
        /// <summary>
        /// Where the controller keeps apart whether the lights are lit while asleep, at boot and shut down (the Ally's
        /// power-state mask), sends that for this lighting: lit then too unless it is off. Sent before the look, on
        /// every write and whichever way the look goes (the controller or Windows Dynamic Lighting); the download-mode
        /// dark doesn't change it. Nothing where the controller has no such setting. Blocks and logs as <see cref="Send"/>.
        /// </summary>
        void SendLitStates(StickLighting lighting, string why) { }
    }
}
