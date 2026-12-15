namespace Scarlett.Services.Power
{
    /// <summary>
    /// The firmware doesn't hold the limit Scarlett writes, in one of two ways. Refused (LegionLimitRecovery ran out): what
    /// was asked, what the firmware reads for sustained / slow boost / fast boost, and the maker's own mode in force
    /// meanwhile (its name), or null when that couldn't be set either. Restricted (<see cref="Restricted"/>): the firmware's
    /// own range doesn't reach the limit asked for, so it is held at <see cref="Held"/>, the nearest the range allows
    /// (<see cref="RangeMin"/> to <see cref="RangeMax"/>, null when not known); no mode is changed for it.
    /// </summary>
    internal sealed record LimitRefusal(int Watts, int? Sustained, int? SlowBoost, int? FastBoost, string? Mode,
        int? Held = null, int? RangeMin = null, int? RangeMax = null)
    {
        /// <summary>The firmware's own range doesn't hold the limit asked: it is held at <see cref="Held"/> instead. Not a fault.</summary>
        internal bool Restricted => Held != null;
    }
}
