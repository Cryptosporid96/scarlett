using System;
using System.Text.RegularExpressions;

namespace Scarlett.Services
{
    /// <summary>
    /// What lines of Steam's controller log (logs\controller.txt) say about the controller, for <see cref="SteamInputLog"/>.
    /// Each line starts with a "[2026-12-13 18:15:28] " stamp; only the text after it matters here. Seen on a Legion Go 2
    /// (2026-12-13) around a sleep: "Controller device closed after hid_read failure" and "Controller PollState Changed
    /// from 1 to 0" as the controller went, "Local Device Found", "!! Steam controller device opened for index 0." and
    /// "Controller PollState Changed from 0 to 1" as it came back. "Queueing activation for controller: 0 app: 1796470"
    /// comes when Steam Input takes the controller for a game, but also at every focus change to that game with no
    /// device change at all, so it says nothing about the controller coming back. Before it opens a controller Steam
    /// names it: "Local Device Found", then unstamped lines "  type: 17ef 61eb", "  path: sdl://17". In the same log an
    /// external pad (2dc8 310b) was opened as index 1 three times with no PollState line, which only came with index 0;
    /// a pad that is the only controller would be index 0, so the ids are what tell it from the built-in one. Pure: the
    /// tests check it.
    /// </summary>
    internal static class SteamInputLogLines
    {
        private static readonly Regex Activation = new(@"Queueing activation for controller: \d+ app: (\d+)", RegexOptions.CultureInvariant);
        // Under "Local Device Found": "  type: 17ef 61eb" (USB vendor and product, hex, no stamp).
        private static readonly Regex DeviceType = new(@"^\s*type: ([0-9a-fA-F]{4}) ([0-9a-fA-F]{4})\s*$", RegexOptions.CultureInvariant);

        /// <summary>The line says Steam opened the controller (it started polling it).</summary>
        internal static bool IsOpened(string line) => line.Contains("PollState Changed from 0 to 1", StringComparison.Ordinal);

        /// <summary>The line says Steam lost or closed the controller.</summary>
        internal static bool IsClosed(string line) =>
            line.Contains("Controller device closed", StringComparison.Ordinal)
            || line.Contains("PollState Changed from 1 to 0", StringComparison.Ordinal);

        /// <summary>The app Steam Input queued the controller's activation for on this line, or null when it isn't such a line.</summary>
        internal static string? ActivationApp(string line) => Activation.Match(line) is { Success: true } m ? m.Groups[1].Value : null;

        /// <summary>The USB ids on a "  type: 17ef 61eb" line (what Steam found, written under "Local Device Found"), or null.</summary>
        internal static (ushort Vid, ushort Pid)? FoundDevice(string line) =>
            DeviceType.Match(line) is { Success: true } m
                ? (Convert.ToUInt16(m.Groups[1].Value, 16), Convert.ToUInt16(m.Groups[2].Value, 16))
                : null;

        /// <summary>
        /// Some line of <paramref name="text"/> says Steam opened the controller. Activations don't count. With
        /// <paramref name="builtIn"/>, neither does an opening that follows Steam finding some other controller: Steam
        /// names what it found ("  type: 2dc8 310b" for a pad that isn't the handheld's own) a few lines before it opens
        /// it. An opening with no device named before it in <paramref name="text"/> counts, as nothing says whose it is.
        /// </summary>
        internal static bool ShowsOpened(string text, Func<ushort, ushort, bool>? builtIn = null) => ShowsOpened(text, builtIn, out _);

        /// <summary>As above; <paramref name="otherOpened"/> is the last other controller whose opening wasn't counted (for the log).</summary>
        internal static bool ShowsOpened(string text, Func<ushort, ushort, bool>? builtIn, out (ushort Vid, ushort Pid)? otherOpened)
        {
            otherOpened = null;
            (ushort Vid, ushort Pid)? other = null;
            foreach (var line in text.Split('\n'))
            {
                if (builtIn != null && FoundDevice(line) is { } found) other = builtIn(found.Vid, found.Pid) ? null : found;
                else if (IsOpened(line))
                {
                    if (other == null) return true;
                    otherOpened = other;
                }
            }
            return false;
        }

        /// <summary>Some line of <paramref name="text"/> says Steam lost or closed the controller.</summary>
        internal static bool ShowsClosed(string text)
        {
            foreach (var line in text.Split('\n'))
                if (IsClosed(line)) return true;
            return false;
        }

        /// <summary>Some line of <paramref name="text"/> queues the controller's activation for <paramref name="appId"/>.</summary>
        internal static bool ShowsActivation(string text, string appId)
        {
            foreach (var line in text.Split('\n'))
                if (ActivationApp(line) == appId) return true;
            return false;
        }
    }
}
