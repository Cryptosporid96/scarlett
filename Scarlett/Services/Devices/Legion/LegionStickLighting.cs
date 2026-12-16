namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The lights around a Legion's sticks (experimental): AllyLighting decides when and how they are written, as on
    /// the Ally, and <see cref="LegionControllerLights"/> writes them on the controller.
    /// </summary>
    internal sealed class LegionStickLighting : IStickLighting
    {
        public bool Supported => AllyLighting.Supported;
        public void SetDark(bool dark) => AllyLighting.SetDark(dark);
        public string? UnsupportedReasonKey => null;
        public string? NoteKey => Power.LegionModel.CurrentIsExperimental ? "LegionControllerExperimentalNote" : null;
        public IControllerLights? Controller { get; } = new LegionControllerLights();
    }
}
