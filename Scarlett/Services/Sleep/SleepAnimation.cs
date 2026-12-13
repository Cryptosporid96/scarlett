using System;
using System.Collections.Generic;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// What the sleep screen plays for "Going to sleep" and "Entering download mode" (Settings → Sleep → Sleep animation).
    /// Each is a pair: the download mode one is the sleep one's sibling.
    /// </summary>
    internal enum SleepAnimation
    {
        /// <summary>The picture closes to a bright line; in download mode the line becomes the download bar.</summary>
        LightsOut,
        /// <summary>A soft light breathes in and out; in download mode it turns green and stays by the heading.</summary>
        Breathe,
        /// <summary>A disc sets behind a horizon; in download mode green streaks keep falling into it.</summary>
        Sundown,
        /// <summary>Black pours out of the power button's corner.</summary>
        Button,
        /// <summary>A crescent moon with stars; an arrow dropping into a tray for download mode.</summary>
        Moon,
    }

    /// <summary>The animations' saved names and their order in Settings. Free of WinUI so it can be tested on its own.</summary>
    internal static class SleepAnimations
    {
        public const SleepAnimation Default = SleepAnimation.LightsOut;

        /// <summary>In the order Settings steps through them.</summary>
        public static readonly IReadOnlyList<SleepAnimation> All = new[]
        {
            SleepAnimation.LightsOut, SleepAnimation.Breathe, SleepAnimation.Sundown, SleepAnimation.Button, SleepAnimation.Moon,
        };

        /// <summary>The name kept in the settings file.</summary>
        public static string Id(this SleepAnimation animation) => animation switch
        {
            SleepAnimation.Breathe => "breathe",
            SleepAnimation.Sundown => "sundown",
            SleepAnimation.Button => "button",
            SleepAnimation.Moon => "moon",
            _ => "lights-out",
        };

        /// <summary>The animation saved under this name; the default for a missing or unknown one.</summary>
        public static SleepAnimation FromId(string? id)
        {
            foreach (var animation in All)
                if (string.Equals(animation.Id(), id, StringComparison.OrdinalIgnoreCase)) return animation;
            return Default;
        }

        /// <summary>The animation's name in Settings, as a string resource key.</summary>
        public static string NameKey(this SleepAnimation animation) => animation switch
        {
            SleepAnimation.Breathe => "SleepAnimationBreathe",
            SleepAnimation.Sundown => "SleepAnimationSundown",
            SleepAnimation.Button => "SleepAnimationButton",
            SleepAnimation.Moon => "SleepAnimationMoon",
            _ => "SleepAnimationLightsOut",
        };

        /// <summary>The one after (direction 1) or before (-1) this one, going round at the ends.</summary>
        public static SleepAnimation Step(SleepAnimation from, int direction)
        {
            int at = 0;
            for (int i = 0; i < All.Count; i++) if (All[i] == from) at = i;
            return All[(at + (direction < 0 ? All.Count - 1 : 1)) % All.Count];
        }
    }
}
