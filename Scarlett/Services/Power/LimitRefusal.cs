namespace Scarlett.Services.Power
{
    /// <summary>
    /// The firmware doesn't take the limit Scarlett writes (LegionLimitRecovery ran out): what was asked, what the firmware
    /// reads for sustained / slow boost / fast boost, and the maker's own mode in force meanwhile (its name), or null when
    /// that couldn't be set either.
    /// </summary>
    internal sealed record LimitRefusal(int Watts, int? Sustained, int? SlowBoost, int? FastBoost, string? Mode);
}
