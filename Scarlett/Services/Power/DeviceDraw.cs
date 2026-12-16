using System;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The whole device's draw as the overlay and the menus show it. The battery's reading is the only whole-device one,
    /// and on some devices it changes only every half minute or so (a Legion Go 2's), while the APU's follows the game at
    /// once. So, once the rest of the device has been learned from a change of the battery's reading (RestOfDevice), the
    /// total shown is the APU's reading now + that rest: an estimate, shown with "≈". Before that, and wherever there is
    /// no APU reading, it is the battery's own reading. Null without a battery reading (plugged in).
    ///
    /// Fed by the shared metrics' readings, with a RestOfDevice of its own, so it works without Battery life; Battery
    /// life's own figure still learns from the raw reading. Free of Windows calls so it can be tested.
    /// </summary>
    internal sealed class DeviceDraw
    {
        private readonly RestOfDevice _rest = new();
        private bool _said;

        /// <summary>
        /// Take a reading made at <paramref name="at"/> (the battery's draw and the APU's, W; null where there is none)
        /// and give the total to show, and whether it is an estimate.
        /// </summary>
        internal (double Watts, bool Estimated)? Take(DateTime at, double? battery, double? apu)
        {
            _rest.Add(at, battery, apu);
            if (battery is not double raw) return null;
            if (apu is not double now || !_rest.Learned) return (raw, false);
            double watts = now + _rest.Watts;
            // Said once, when the battery's pace is known, so a device's log shows where the total shown comes from.
            if (!_said && _rest.ChangeSeconds is double pace)
            {
                _said = true;
                DebugLogger.Log($"[Power] total draw shown as APU + rest of the device ({_rest.Watts:0.0} W, learned from the battery's reading, which changes about every {pace:0.0} s here); battery reads {raw:0.0} W");
            }
            return (watts, true);
        }
    }
}
