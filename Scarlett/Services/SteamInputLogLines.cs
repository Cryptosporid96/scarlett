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
    /// device change at all, so it says nothing about the controller coming back. Pure: the tests check it.
    /// </summary>
    internal static class SteamInputLogLines
    {
        private static readonly Regex Activation = new(@"Queueing activation for controller: \d+ app: (\d+)", RegexOptions.CultureInvariant);

        /// <summary>The line says Steam opened the controller (it started polling it).</summary>
        internal static bool IsOpened(string line) => line.Contains("PollState Changed from 0 to 1", StringComparison.Ordinal);

        /// <summary>The line says Steam lost or closed the controller.</summary>
        internal static bool IsClosed(string line) =>
            line.Contains("Controller device closed", StringComparison.Ordinal)
            || line.Contains("PollState Changed from 1 to 0", StringComparison.Ordinal);

        /// <summary>The app Steam Input queued the controller's activation for on this line, or null when it isn't such a line.</summary>
        internal static string? ActivationApp(string line) => Activation.Match(line) is { Success: true } m ? m.Groups[1].Value : null;

        /// <summary>Some line of <paramref name="text"/> says Steam opened the controller. Activations don't count.</summary>
        internal static bool ShowsOpened(string text)
        {
            foreach (var line in text.Split('\n'))
                if (IsOpened(line)) return true;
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
