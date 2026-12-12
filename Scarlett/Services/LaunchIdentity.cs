using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// How Scarlett recognises a title's processes: by install folder, by package family for packaged (Store / Xbox)
    /// titles, and for titles added by hand by the exact programs they run as. Kept free of Windows calls so it can be
    /// tested; <see cref="GameIdentity"/> supplies the shortcut reader and the folders of this PC.
    /// </summary>
    public static class LaunchIdentity
    {
        /// <summary>
        /// The package family of a packaged title, or null. Xbox games keep it as their store id; apps added from
        /// "Store apps" are launched by AppUserModelID ("Family!App"), so it's the part before the '!'.
        /// </summary>
        public static string? PackageFamily(Game game)
        {
            if (game.Source == GameSource.Xbox) return string.IsNullOrEmpty(game.SourceId) ? null : game.SourceId;
            if (game.LaunchKind != LaunchKind.Aumid) return null;
            int bang = game.LaunchTarget.IndexOf('!');
            return bang > 0 ? game.LaunchTarget[..bang] : null;
        }

        /// <summary>True when the launch target is a Windows shortcut, whose own folder says nothing about the program.</summary>
        public static bool IsShortcut(string target) => target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The Steam app a steam://rungameid/ link starts, or null. Shortcuts to non-Steam games use 64-bit ids that no
        /// Steam folder belongs to, so only real app ids (below 2^32) count.
        /// </summary>
        public static string? SteamAppId(Game game)
        {
            const string prefix = "steam://rungameid/";
            if (game.LaunchKind != LaunchKind.Uri || !game.LaunchTarget.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var id = new string(game.LaunchTarget[prefix.Length..].TakeWhile(char.IsDigit).ToArray());
            return ulong.TryParse(id, out var n) && n > 0 && n <= uint.MaxValue ? n.ToString() : null;
        }

        /// <summary>
        /// The folder the title's processes run from, with a trailing backslash, or null when it isn't known or is too broad
        /// (a drive root, or a folder many programs share such as the desktop). <paramref name="resolveShortcut"/> turns a
        /// .lnk into the program it points at; <paramref name="steamFolder"/> gives the install folder of a Steam app, for
        /// Steam shortcuts added by hand; <paramref name="shared"/> says whether a folder is one many programs share.
        /// </summary>
        public static string? InstallDir(Game game, Func<string, string?>? resolveShortcut = null,
            Func<string, string?>? steamFolder = null, Func<string, bool>? shared = null)
        {
            string? dir = game.InstallDir;
            if (dir == null && game.LaunchKind == LaunchKind.Exe)
            {
                var target = game.LaunchTarget;
                if (IsShortcut(target)) target = resolveShortcut?.Invoke(target) ?? "";
                dir = target.Length > 0 ? Path.GetDirectoryName(target) : null;
            }
            if (dir == null && game.Source == GameSource.Manual && SteamAppId(game) is string app) dir = steamFolder?.Invoke(app);
            if (string.IsNullOrEmpty(dir) || dir.TrimEnd('\\').Length <= 3) return null;
            dir = dir.TrimEnd('\\') + "\\";
            return shared?.Invoke(dir) == true ? null : dir;
        }

        /// <summary>
        /// The exact programs a title added by hand runs as: the program it starts (a shortcut followed to its target) and
        /// the one Scarlett saw it run as (<see cref="Game.RunsAs"/>). Empty for store games, which are known by folder.
        /// </summary>
        public static IReadOnlyList<string> Programs(Game game, Func<string, string?>? resolveShortcut = null)
        {
            if (game.Source != GameSource.Manual) return Array.Empty<string>();
            var programs = new List<string>(2);
            if (game.LaunchKind == LaunchKind.Exe)
            {
                var target = game.LaunchTarget;
                if (IsShortcut(target)) target = resolveShortcut?.Invoke(target) ?? "";
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) programs.Add(target);
            }
            if (!string.IsNullOrEmpty(game.RunsAs) && !programs.Contains(game.RunsAs, StringComparer.OrdinalIgnoreCase))
                programs.Add(game.RunsAs);
            return programs;
        }

        /// <summary>
        /// Whether a process (its program path and package family) belongs to the title. <paramref name="directory"/> and
        /// <paramref name="programs"/> come from <see cref="InstallDir"/> and <see cref="Programs"/>.
        /// </summary>
        /// <param name="exactManual">
        /// For a title added by hand, count only its exact programs, not everything in its folder: the folder is wherever
        /// the player pointed, which can hold other programs. Used where a wrong match does harm (force closing, deciding
        /// which game is in front).
        /// </param>
        public static bool Matches(Game game, string? directory, IReadOnlyList<string> programs, string? path, string? family, bool exactManual = false)
        {
            if (family != null && PackageFamily(game) is string own && own.Equals(family, StringComparison.OrdinalIgnoreCase)) return true;
            if (path == null) return false;
            for (int i = 0; i < programs.Count; i++)
                if (path.Equals(programs[i], StringComparison.OrdinalIgnoreCase)) return true;
            if (exactManual && game.Source == GameSource.Manual) return false;
            return directory != null && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True when the program a launch started went on to start a process the folder match doesn't know — an
        /// external launcher (The Witcher 3's and Cyberpunk 2077's REDlauncher, installed under %LOCALAPPDATA%) or an
        /// installer. Such a process is kept like the title's folder launcher, but is never taken for the game itself.
        /// A title added by hand has none: there, the processes it starts are how the game is found.
        /// </summary>
        /// <param name="followChildren">Whether the title's started processes are taken for the game (a title added by hand).</param>
        /// <param name="tracked">Whether the launch is following the process (the folder match knows it, or it was started by what it follows).</param>
        /// <param name="matchesGame">Whether the folder match (or an exact program) knows the process as the title itself.</param>
        public static bool IsSidekick(bool followChildren, bool tracked, bool matchesGame) =>
            !followChildren && tracked && !matchesGame;

        /// <summary>
        /// True for a folder many unrelated programs run from: one of <paramref name="sharedFolders"/> itself (the
        /// desktop, Downloads, Program Files...), or anything inside <paramref name="windowsFolder"/>. A game in a folder
        /// of its own inside one of the shared folders is fine.
        /// </summary>
        public static bool IsSharedFolder(string dir, IEnumerable<string> sharedFolders, string? windowsFolder)
        {
            var folder = dir.TrimEnd('\\');
            if (!string.IsNullOrEmpty(windowsFolder))
            {
                var windows = windowsFolder.TrimEnd('\\');
                if (folder.Equals(windows, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (var shared in sharedFolders)
                if (shared.Length > 0 && folder.Equals(shared.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
