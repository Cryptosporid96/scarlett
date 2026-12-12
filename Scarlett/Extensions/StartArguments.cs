using System;
using System.Collections.Generic;

namespace Scarlett.Extensions
{
    /// <summary>
    /// What a start of Scarlett is asked for on its command line (docs/theme-packages.md, section 6): <c>--safe-mode</c>,
    /// which starts with Scarlett Default whatever the theme index says. The switch reaches Scarlett from
    /// <c>App.RestartApp</c> (Settings' Restart in safe mode, the running instance restarting itself for a second launch
    /// that asked for it) and from any launch that carries it. Anything else on the line is left alone. Free of WinUI,
    /// so the tests read it as Program.Main does.
    /// </summary>
    internal readonly record struct StartArguments(bool SafeMode)
    {
        /// <summary>The switch, as written on a command line and passed to a restart.</summary>
        public const string SafeModeSwitch = "--safe-mode";

        /// <summary>The file type a theme package is, as Windows hands it over when one is opened from File Explorer.</summary>
        public const string ThemeFileType = ".scarlett-theme", PluginFileType = ".scarlett-plugin";

        /// <summary>
        /// Reads a command line split into its arguments (Main's) and, when given, the arguments Windows hands a
        /// packaged app that was started or restarted with some (a launch's <c>Arguments</c>, one string). The switch
        /// counts in either, in any letter case, and also written with one dash or a slash, as Windows commands often are.
        /// </summary>
        public static StartArguments Parse(IEnumerable<string>? args, string? launchArguments = null)
        {
            bool safe = false;
            if (args != null)
                foreach (var arg in args)
                    safe |= IsSafeMode(arg);
            if (!string.IsNullOrWhiteSpace(launchArguments))
                foreach (var arg in Split(launchArguments))
                    safe |= IsSafeMode(arg);
            return new StartArguments(safe);
        }

        /// <summary>The arguments a restart passes for a start like this one (empty for a normal start).</summary>
        public string ForRestart => SafeMode ? SafeModeSwitch : "";

        private static bool IsSafeMode(string? arg)
        {
            if (string.IsNullOrEmpty(arg)) return false;
            string text = arg.Trim().Trim('"');
            if (text.StartsWith("--", StringComparison.Ordinal)) text = text[2..];
            else if (text.StartsWith('-') || text.StartsWith('/')) text = text[1..];
            else return false;
            return text.Equals("safe-mode", StringComparison.OrdinalIgnoreCase) || text.Equals("safemode", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A launch's arguments, one string, split at spaces outside quotes.</summary>
        internal static List<string> Split(string text)
        {
            var parts = new List<string>();
            var current = new System.Text.StringBuilder();
            bool quoted = false;
            foreach (char c in text)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (current.Length > 0) { parts.Add(current.ToString()); current.Clear(); }
                    continue;
                }
                current.Append(c);
            }
            if (current.Length > 0) parts.Add(current.ToString());
            return parts;
        }

        /// <summary>
        /// A path Windows handed over that names a theme or a plugin package: its extension is <see cref="ThemeFileType"/>
        /// or <see cref="PluginFileType"/>. Settings → Extensions tells them apart by the same extensions.
        /// </summary>
        public static bool IsPackageFile(string? path) =>
            !string.IsNullOrWhiteSpace(path)
            && (path.EndsWith(ThemeFileType, StringComparison.OrdinalIgnoreCase) || path.EndsWith(PluginFileType, StringComparison.OrdinalIgnoreCase));
    }
}
