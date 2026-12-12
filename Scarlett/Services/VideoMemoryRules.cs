using System;
using System.Globalization;

namespace Scarlett.Services
{
    /// <summary>How Settings shows video memory sizes, and when it says a size waits for a restart.</summary>
    internal static class VideoMemoryRules
    {
        /// <summary>Sizes this close (MB) are the same: what Windows reports can be a little off the size set aside.</summary>
        private const long SameSizeMargin = 128;

        /// <summary>"4 GB", "1.5 GB", "512 MB" (0 is Auto, which is the caller's to name).</summary>
        internal static string Size(long megabytes, IFormatProvider? culture = null)
        {
            culture ??= CultureInfo.CurrentCulture;
            if (megabytes < 1024) return string.Format(culture, "{0} MB", megabytes);
            if (megabytes % 1024 == 0) return string.Format(culture, "{0} GB", megabytes / 1024);
            return string.Format(culture, "{0} GB", (megabytes / 1024.0).ToString("0.#", culture));
        }

        /// <summary>
        /// The stored size is not the one in use now, so it only applies after a restart: it differs from what was stored
        /// when Scarlett first read it this run (Scarlett, or another app, changed it since), or both it and what Windows
        /// reports in use are sizes and they differ. Auto against a size can't be told apart, so that alone says nothing.
        /// </summary>
        internal static bool AppliesAfterRestart(long? storedMb, long? storedAtFirstReadMb, long? inUseMb)
        {
            if (storedMb is not long stored) return false;
            if (storedAtFirstReadMb is long first && first != stored) return true;
            return stored > 0 && inUseMb is long used && Math.Abs(stored - used) > SameSizeMargin;
        }
    }
}
