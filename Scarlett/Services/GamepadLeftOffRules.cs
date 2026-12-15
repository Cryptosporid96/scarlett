using System.Net;
using System.Text.RegularExpressions;

namespace Scarlett.Services
{
    /// <summary>
    /// When Windows has left the built-in gamepad switched off that nothing of Scarlett's means off (GamepadRestart).
    /// A switch-off that a program refuses (it has the gamepad open: Scarlett itself, File Explorer, a game) is not
    /// dropped: Windows keeps it as "disable at the next start" and applies it when the controller next comes back on
    /// the bus, such as after standby, long after Scarlett switched the gamepad on again (the Go 2, 2026-12-15: Kernel-PnP
    /// 1000 "vetoed", 1065 "requires the system to be rebooted", then problem 22 after the next wake). A switch-off that
    /// only takes longer than Scarlett waits ends the same way. Either way the gamepad is then off with nothing to bring
    /// it back but the sign-in task. Pure, so the tests hold it.
    /// </summary>
    internal static class GamepadLeftOffRules
    {
        /// <summary>CM_PROB_DISABLED: the device is switched off in Windows (Device Manager's "disabled").</summary>
        internal const uint ProblemDisabled = 22;

        /// <summary>Switch-ons in a row that may find the gamepad still off, before Scarlett stops until it is seen on.</summary>
        internal const int MaxTries = 3;

        internal enum InterfaceState { Unknown, Running, Disabled, Absent }

        internal enum Kind { Nothing, SwitchOn, GiveUp }

        /// <summary>The interface's state from cfgmgr32: found or not, and its problem code (0 for none).</summary>
        internal static InterfaceState FromStatus(bool found, uint problem) =>
            !found ? InterfaceState.Absent : problem == ProblemDisabled ? InterfaceState.Disabled : InterfaceState.Running;

        /// <summary>
        /// One look. <paramref name="meantOff"/>: Scarlett has it off on purpose (for sleep, or behind another
        /// controller), or is switching it right now. <paramref name="tries"/>: switch-ons since it was last seen on.
        /// </summary>
        internal static Kind Decide(InterfaceState state, bool installed, bool meantOff, int tries)
        {
            if (!installed || meantOff || state != InterfaceState.Disabled) return Kind.Nothing;
            return tries < MaxTries ? Kind.SwitchOn : Kind.GiveUp;
        }

        private static readonly Regex EnableArgument = new(@"/enable-device\s+""([^""]+)""", RegexOptions.IgnoreCase);

        /// <summary>
        /// The gamepad's interface from the switch-on task as schtasks /query /xml shows it (the setup wrote the instance
        /// id into the task's arguments), or null.
        /// </summary>
        internal static string? InterfaceFromTaskXml(string xml)
        {
            if (string.IsNullOrEmpty(xml)) return null;
            var match = EnableArgument.Match(WebUtility.HtmlDecode(xml));
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }
    }
}
