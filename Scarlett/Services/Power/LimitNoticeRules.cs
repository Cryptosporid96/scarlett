namespace Scarlett.Services.Power
{
    /// <summary>
    /// What the Power card and the notification say about a limit the firmware doesn't hold (<see cref="LimitRefusal"/>):
    /// the string and its values. Free of Windows, so the choice can be tested on its own (Scarlett.Tests/LimitNoticeRulesTests.cs).
    /// </summary>
    internal static class LimitNoticeRules
    {
        /// <summary>
        /// The Power card's note: a restriction says the range (or the one value it allows), a refusal what the firmware
        /// reads and Lenovo's mode in force, when it could be set.
        /// </summary>
        internal static (string Key, object?[] Values) Card(LimitRefusal r)
        {
            if (r.Restricted)
                return r.RangeMin == null || r.RangeMax == null || r.RangeMin == r.RangeMax
                    ? ("LimitRestrictedFixed01", new object?[] { r.Watts, r.Held })
                    : ("LimitRestricted0123", new object?[] { r.Watts, r.Held, r.RangeMin, r.RangeMax });
            return r.Mode != null
                ? ("LimitNotAppliedReads01234", new object?[] { r.Watts, r.Mode, Reads(r.Sustained), Reads(r.SlowBoost), Reads(r.FastBoost) })
                : ("LimitNotApplied0123", new object?[] { r.Watts, Reads(r.Sustained), Reads(r.SlowBoost), Reads(r.FastBoost) });
        }

        /// <summary>
        /// The notification, once when it is found: a restriction is information (the firmware did it, nothing failed), a
        /// refusal an error.
        /// </summary>
        internal static (string Key, object?[] Values, NoticeKind Kind) Toast(LimitRefusal r)
        {
            if (r.Restricted) return ("LimitRestrictedToast01", new object?[] { r.Watts, r.Held }, NoticeKind.Info);
            return r.Mode != null
                ? ("LimitNotAppliedReadsToast012", new object?[] { r.Watts, r.Mode, Reads(r.Sustained) }, NoticeKind.Error)
                : ("LimitNotAppliedReadsToast01", new object?[] { r.Watts, Reads(r.Sustained) }, NoticeKind.Error);
        }

        /// <summary>A limit as read, or "?" when it wasn't.</summary>
        private static string Reads(int? value) => value?.ToString() ?? "?";
    }
}
