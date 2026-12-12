using Scarlett.Layout;
using Scarlett.Plugins;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Authoring
{
    /// <summary>
    /// theme-check's plugin side (docs/plugins.md, "The package"): a plugin's folder or <c>.scarlett-plugin</c> checked
    /// with Scarlett's own import checks (<see cref="PluginPackage"/>), and a folder packed into a
    /// <c>.scarlett-plugin</c> that passes them.
    /// </summary>
    internal static class PluginTool
    {
        /// <summary>
        /// Checks a plugin's folder as an import checks the archive packing it would make: the files a plugin may hold
        /// (<see cref="Contents"/>), the others left out.
        /// </summary>
        public static PluginCheck CheckFolder(string folder) =>
            PluginPackage.Validate(new FolderPackageFiles(folder), Contents(folder).Files.ToList());

        /// <summary>The line after the problems: how many there are, or that there are none.</summary>
        public static string Summary(PluginCheck check)
        {
            int errors = check.Problems.Count(p => p.IsError), warnings = check.Problems.Count - errors;
            string plugin = check.Manifest is { } m ? $"{m.Name} ({m.Id} {m.Version})" : "The plugin";
            if (errors == 0 && warnings == 0) return $"{plugin}: no problems.";
            return $"{plugin}: {Count(errors, "error")}, {Count(warnings, "warning")}.";
        }

        private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

        /// <summary>
        /// The files a plugin's package holds: every file in the folder of a kind a plugin may hold, and the others, left
        /// out with why. Hidden files (a name starting with a dot) are passed over, as Scarlett does.
        /// </summary>
        public static (IReadOnlyList<string> Files, IReadOnlyList<(string Path, string Why)> LeftOut) Contents(string folder)
        {
            var files = new List<string>();
            var leftOut = new List<(string, string)>();
            foreach (var path in PluginPackage.FolderFiles(folder))
            {
                if (PluginPackage.Rules.TypeOf(path) == null)
                    leftOut.Add((path, $"A plugin can't hold this kind of file. It may hold {PluginPackage.Rules.Extensions()} files."));
                else files.Add(path);
            }
            return (files, leftOut);
        }

        /// <summary>
        /// Writes the files to a <c>.scarlett-plugin</c> at <paramref name="output"/>, the same files always giving the
        /// same archive and so the same payload hash, kept only when an import's checks find no error in it. Gives why it
        /// couldn't be written, and what the checks found.
        /// </summary>
        public static (string? Failure, PluginCheck? Reopened) Pack(string folder, IReadOnlyList<string> files, string output)
        {
            PluginCheck? reopened = null;
            string? failure = ThemeCheck.WriteChecked(new FolderPackageFiles(folder), files, output,
                path => PluginPackage.Rules.TypeOf(path)?.MaxBytes ?? PluginLimits.FileBytes, "plugin",
                stream => !(reopened = PluginPackage.Check(stream)).HasErrors);
            return (failure, reopened);
        }
    }
}
