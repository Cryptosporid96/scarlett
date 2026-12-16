using System;
using System.Collections.Generic;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Whether Dynamic's "Can't reach" line is shown, and the frame rate it names. The rule's own verdict
    /// (DynamicPower.Reachable) comes and goes with each retry and each swing of the scene (on a Legion Go 2 in Schedule I
    /// it came and went 43 times in an hour), so the line follows it only to come on: once the rule has said so for
    /// ShowSeconds. It then stays until a ten-second average of the frame rate reaches the target's band, or the
    /// target or the profile (game, power source) changes. While shown, the rate it names is that ten-second average.
    /// No Windows calls and no clock: time comes from the caller.
    /// </summary>
    internal sealed class ReachNotice
    {
        /// <summary>The rule must say "can't reach" this long before the line comes on: a heavy moment that passes is not a game that can't reach its target.</summary>
        internal const double ShowSeconds = 10;
        /// <summary>The average that clears the line and that the line names covers this long.</summary>
        internal const double MeanSeconds = 10;

        private readonly List<(double T, double Fps)> _window = new();
        private string? _key;
        private int _target;
        private double _since = double.NaN;
        private bool _shown;
        private int _gives;

        /// <summary>The line is shown.</summary>
        internal bool Shown => _shown;

        /// <summary>
        /// One sample. key: the profile in use (game and power source); target: Dynamic's frame rate target; ruleSays:
        /// DynamicPower.Reachable (null: the rule doesn't say "can't reach" now); fps: the game's frame rate over the last
        /// second (null: no frame). Returns the frame rate to name while the line is shown, else null.
        /// </summary>
        internal int? Sample(double now, string key, int target, int? ruleSays, double? fps)
        {
            if (key != _key || target != _target)
            {
                Clear();
                _key = key;
                _target = target;
            }
            if (fps is double f && f >= 0) _window.Add((now, f));
            while (_window.Count > 0 && _window[0].T <= now - MeanSeconds) _window.RemoveAt(0);

            if (!_shown)
            {
                if (ruleSays == null) _since = double.NaN;
                else if (double.IsNaN(_since)) _since = now;
                if (ruleSays != null && now - _since >= ShowSeconds - 1e-9)
                {
                    _shown = true;
                    _gives = Mean() is double m ? (int)Math.Round(m) : ruleSays.Value;
                }
                return _shown ? _gives : null;
            }

            if (Mean() is double mean)
            {
                if (Covered(now) && mean >= target - Band(target))
                {
                    _shown = false;
                    _since = double.NaN;
                    return null;
                }
                _gives = (int)Math.Round(mean);
            }
            return _gives;
        }

        /// <summary>Forget it all: the way stopped, or the line no longer applies.</summary>
        internal void Clear()
        {
            _window.Clear();
            _key = null;
            _target = 0;
            _since = double.NaN;
            _shown = false;
            _gives = 0;
        }

        /// <summary>The target's band, as Dynamic's rule has it at its base: 3 % of the target, at least 1 fps.</summary>
        internal static double Band(int target) => Math.Max(DynamicPower.BaseBandShare * target, DynamicPower.MinBandFps);

        private double? Mean()
        {
            if (_window.Count == 0) return null;
            double total = 0;
            foreach (var (_, f) in _window) total += f;
            return total / _window.Count;
        }

        /// <summary>The readings cover the whole ten seconds (a reading covers the second before it).</summary>
        private bool Covered(double now) => _window.Count > 0 && now - _window[0].T + 1.0 >= MeanSeconds - 1e-9;
    }
}
