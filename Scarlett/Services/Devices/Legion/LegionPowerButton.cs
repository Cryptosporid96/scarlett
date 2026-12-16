using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A Legion Go's power button, for Enhanced sleep (experimental). It is a plain ACPI power button, as on the ROG Ally
    /// and Ally X: on a Go 2 (2026-12-11) Windows lists an "ACPI Power Button" (ACPI\PNP0C0C), and its System log holds a
    /// Kernel-Power 507 with Reason 1 (woken by the power button). The original Go's is the same PNP0C0C button in a
    /// Linux device dump (https://gist.github.com/appsforartists/4741ea0fe0339d7125077c23f54958ab), and Handheld
    /// Daemon's power-button plugin has nothing Legion-specific
    /// (https://github.com/hhd-dev/hhd/tree/master/src/hhd/plugins/powerbutton); the Go S is taken to be the same. Raw
    /// input can't see such a button, so Scarlett hears it through Windows' power events (Kernel-Power 555/506/507) as on
    /// the ROG Ally and Ally X, which needs the one-time Performance Log Users grant (<see cref="NeedsTraceFamily"/>).
    /// Not yet heard through Scarlett's daemon on any Legion, so <see cref="HasXboxButton"/> is null: the daemon treats
    /// every Legion as a model it doesn't know, listening first and taking the button only after it has heard a press.
    /// </summary>
    internal sealed class LegionPowerButton : IPowerButton
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LegionPowerButton> ByModel = new();

        /// <summary>
        /// The model's button: the hint follows the edge it is on (<see cref="LegionSleepFacts.PowerButtonOnLeft"/>), where
        /// along it, and how wide the round button is (<see cref="LegionSleepFacts.HintInset"/>).
        /// </summary>
        internal static LegionPowerButton For(LegionModel model) => ByModel.GetOrAdd(model.Id, _ => new LegionPowerButton(model));

        private readonly bool _experimental;

        private LegionPowerButton(LegionModel model)
        {
            _experimental = model.IsExperimental;
            HintEdgeSide = LegionSleepFacts.PowerButtonOnLeft(model) ? HintSide.Left : HintSide.Right;
            HintInset = LegionSleepFacts.HintInset(model);
            HintRoundDiameter = LegionSleepFacts.ButtonDiameter(model);
        }

        public bool CanRun => true;
        public bool? HasXboxButton => null;
        public bool NeedsTraceFamily => true;
        public double HintInset { get; }
        public HintSide HintEdgeSide { get; }
        public double? HintRoundDiameter { get; }
        public string? NoteKey => _experimental ? "EnhancedSleepExperimentalNote" : null;
        public string NeedsApprovalKey => "EnhancedSleepNeedsApprovalHandheld";
        public string SetUpDescriptionKey => "SetUpEnhancedSleepDescriptionHandheld";
    }
}
