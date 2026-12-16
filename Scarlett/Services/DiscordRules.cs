using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// Discord as Quick access's Discord tiles see it (docs/discord-integration.md, phase 1): which Discord builds there
    /// are and where they live, which of their folders holds the program, and the keys the tiles press for Discord's own
    /// keybinds. Scarlett never signs in to Discord and reads nothing of the player's account. Discord keeps its keybinds
    /// in its local storage, next to the account's token, so Scarlett doesn't read them either: the player sets these
    /// keys in Discord once (Settings → In game says how). No Windows calls: linked into the tests.
    /// </summary>
    internal static class DiscordRules
    {
        /// <summary>
        /// The keys the tiles press: F18 for Discord's Toggle Mute, F19 for Toggle Deafen and F20 for Toggle Overlay.
        /// Handhelds have no such keys and games don't use them, so pressing one over a game reaches only Discord. They
        /// aren't keys Scarlett's own hardware types either (a back paddle's stand-in F13 / F14, the Ally's held buttons
        /// F21 / F22).
        /// </summary>
        public const ushort MuteKey = 0x81, DeafenKey = 0x82, OverlayKey = 0x83;

        /// <summary>How long the Discord tile waits for Discord's window after starting it, before saying it didn't come up.</summary>
        public const int StartWaitMs = 12000;

        /// <summary>How often it looks for that window meanwhile.</summary>
        public const int StartPollMs = 250;

        /// <summary>
        /// The Discord builds, in the order they are looked for: Stable, PTB, Canary. Each installs under %LOCALAPPDATA%
        /// in a folder of its own, its program (Folder.exe) in an "app-&lt;version&gt;" folder inside it.
        /// </summary>
        public static readonly IReadOnlyList<string> Builds = new[] { "Discord", "DiscordPTB", "DiscordCanary" };

        /// <summary>
        /// A top-level window of Discord's is its app window, not its overlay or a helper: it has a title and isn't a tool
        /// window, click-through or one that never takes the focus (the overlay, drawn over games since 2025, is all of
        /// these). <paramref name="exStyle"/> is the window's extended style (GWL_EXSTYLE).
        /// </summary>
        public static bool IsAppWindow(long exStyle, int titleLength) =>
            titleLength > 0 && (exStyle & (ToolWindow | Transparent | NoActivate)) == 0;

        private const long ToolWindow = 0x80, Transparent = 0x20, NoActivate = 0x08000000;

        /// <summary>
        /// The scan code a keyboard's own F13–F24 key sends (set 1, as Windows reports it), sent with the key's code so
        /// that the press looks like a real key to whatever reads it: Discord's Record Keybind and its keybinds may go by
        /// either. 0 for a key outside that range.
        /// </summary>
        public static ushort ScanCode(ushort key) => key switch
        {
            >= 0x7C and <= 0x86 => (ushort)(0x64 + (key - 0x7C)), // F13 0x64 … F23 0x6E
            0x87 => 0x76,                                           // F24
            _ => 0,
        };

        /// <summary>What a Discord mute, deafen or overlay tile does when pressed (Press).</summary>
        public enum PressStep
        {
            /// <summary>Discord isn't running: nothing would hear the key. The card stays and says so.</summary>
            NotRunning,
            /// <summary>
            /// The first press ever: the card stays and says which key the tile presses and that Discord reacts to it only
            /// once it is set there. Discord's keybinds can't be read, so this is the one time Scarlett can say it where
            /// the player is looking; the next press goes through.
            /// </summary>
            Explain,
            /// <summary>
            /// What the card is over runs as administrator and Scarlett doesn't: Windows drops keys Scarlett presses
            /// there (and Discord, unless it too runs as administrator, doesn't see them). The card stays and says so.
            /// </summary>
            Blocked,
            /// <summary>The card closes and the key is pressed once what it was over is in front again.</summary>
            Press,
        }

        /// <summary>The step for a press, from whether Discord runs, whether the first-press note was shown, and whether
        /// what the card is over refuses Scarlett's keys.</summary>
        public static PressStep Press(bool running, bool explained, bool blocked) =>
            !running ? PressStep.NotRunning : !explained ? PressStep.Explain : blocked ? PressStep.Blocked : PressStep.Press;

        /// <summary>"F18" for 0x81: a function key's name, as Discord's keybind settings show it.</summary>
        public static string KeyName(ushort key) => key is >= 0x70 and <= 0x87 ? "F" + (key - 0x6F) : $"0x{key:X2}";

        /// <summary>
        /// The newest of a Discord build's "app-&lt;version&gt;" folders, by version (an update leaves the old one until the
        /// next start), from the names of the folders in its install folder; null when there is none.
        /// </summary>
        public static string? NewestAppFolder(IEnumerable<string> folderNames)
        {
            string? best = null;
            Version? bestVersion = null;
            foreach (var name in folderNames)
            {
                if (!name.StartsWith("app-", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Version.TryParse(name["app-".Length..], out var version)) continue;
                if (bestVersion == null || version > bestVersion) { best = name; bestVersion = version; }
            }
            return best;
        }
    }
}
