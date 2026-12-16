using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion Go line-up's charge limit, experimental: long-life charging, which stops at 80% (the firmware has no other
    /// limit), feature 0x03010001 as GoPilot writes it on the Go S. Unconfirmed on the Go 2 and the original Go: on a Go 2
    /// the feature reads (0) but nothing more is known. Written through the helper (<see cref="LegionFirmware"/>), so only
    /// while Scarlett controls performance.
    /// </summary>
    internal sealed class LegionChargeLimit : IChargeLimit
    {
        public int[] Choices => LegionCharge.Percentages;
        public bool Set(int percent) => LegionFirmware.SetCharge(percent);
        public string? UnsupportedReasonKey => !PowerService.ScarlettControl ? "NeedsScarlettPerformanceControl" : LegionLink.UnavailableReasonKey;
        public string DescriptionKey => LegionModel.CurrentIsExperimental ? "LegionChargeLimitDescription" : "LegionChargeLimitSupportedDescription";
    }
}
