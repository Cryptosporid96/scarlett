using Scarlett.Layout;
using Scarlett.Plugins;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Authoring
{
    /// <summary>
    /// theme-check's plugin side (docs/plugins.md, "The package"): a plugin's folder or <c>.scarlett-plugin</c> checked
    /// with Scarlett's own import checks (<see cref="PluginPackage"/>) and what can be seen of its script without running
    /// it (<see cref="ApiUse"/>), and a folder packed into a <c>.scarlett-plugin</c> that passes them.
    /// </summary>
    internal static class PluginTool
    {
        /// <summary>
        /// Checks a plugin's folder as an import checks the archive packing it would make: the files a plugin may hold
        /// (<see cref="Contents"/>), the others left out. Then what its script calls against what its manifest asks for.
        /// </summary>
        public static PluginCheck CheckFolder(string folder)
        {
            var files = new FolderPackageFiles(folder);
            return WithApiUse(PluginPackage.Validate(files, Contents(folder).Files.ToList()), files);
        }

        /// <summary>An import's check, with <see cref="ApiUse"/>'s warnings after its own problems when the manifest read.</summary>
        public static PluginCheck WithApiUse(PluginCheck check, IPackageFiles files)
        {
            if (check.Manifest is not { } manifest || PluginPackage.ReadScript(files, manifest.Main) is not { } script) return check;
            var use = ApiUse(script, manifest);
            return use.Count == 0 ? check : check with { Problems = check.Problems.Concat(use).ToList() };
        }

        /// <summary>
        /// What the script's text calls, by each permission's calls and events (<see cref="Uses"/>), against the manifest's
        /// permissions: a call whose permission the manifest doesn't ask for (it throws when the plugin runs), and a
        /// permission nothing in the script uses (the player is asked to approve more than the plugin does). Warnings: the
        /// script is read as text, not run, so a call in a comment counts as a call.
        /// </summary>
        public static IReadOnlyList<LayoutProblem> ApiUse(string script, PluginManifest manifest)
        {
            var problems = new List<LayoutProblem>();
            foreach (var (permission, calls) in Uses)
            {
                string? used = calls.FirstOrDefault(script.Contains);
                bool asked = manifest.Has(permission);
                if (used != null && !asked)
                    problems.Add(LayoutProblem.Warning(manifest.Main, "$",
                        $"It uses {Shown(used)}, which needs the \"{permission}\" permission in the manifest; without it, the call throws."));
                else if (used == null && asked)
                    problems.Add(LayoutProblem.Warning(PluginManifest.FileName, "$.permissions",
                        $"It asks for \"{permission}\", but {manifest.Main} never uses {Shown(calls[0])}: the player is asked to approve more than the plugin does."));
            }
            return problems;
        }

        private static string Shown(string call) =>
            call[0] is '"' or '\'' ? $"the {call.Trim('"', '\'')} event" : "scarlett." + call.TrimEnd('(') + "()";

        /// <summary>
        /// Each permission with what in a script uses it: the calls it opens (as written after <c>scarlett.</c>) and, for
        /// library.read, the game events by name (in quotes).
        /// </summary>
        public static readonly IReadOnlyList<(string Permission, string[] Calls)> Uses = new (string, string[])[]
        {
            (PluginPermissions.LibraryRead, new[] { "library.games(", "library.get(", "\"game.started\"", "\"game.exited\"",
                "\"game.suspended\"", "\"game.resumed\"", "'game.started'", "'game.exited'", "'game.suspended'", "'game.resumed'" }),
            (PluginPermissions.QuickAccessTab, new[] { "quickAccess.addTab(" }),
            (PluginPermissions.SettingsPage, new[] { "settings.addPage(" }),
            (PluginPermissions.GameAction, new[] { "gameActions.add(" }),
            (PluginPermissions.HomeShelf, new[] { "home.addShelf(" }),
            (PluginPermissions.LibraryCollection, new[] { "library.addCollection(" }),
        };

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
