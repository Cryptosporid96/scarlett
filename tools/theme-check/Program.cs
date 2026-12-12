using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Scarlett.Authoring
{
    /// <summary>
    /// theme-check: checks a Scarlett theme's folder or <c>.scarlett-theme</c> with the app's own loader, validator and
    /// import checks, packs a theme folder into a <c>.scarlett-theme</c>, and writes the JSON Schemas for a theme's files (docs/theme-packages.md, "The authoring
    /// kit"). Exits 0 when there are no errors (warnings are allowed), 1 when the theme has errors, and 2 when it couldn't
    /// do what was asked.
    /// </summary>
    internal static class Program
    {
        private const int Passed = 0, ThemeErrors = 1, Failed = 2;

        private const string Usage = """
            theme-check: checks and packs Scarlett themes.

              theme-check <folder>                      Checks the theme in the folder, as an import will.
              theme-check <file.scarlett-theme>         Checks a packed theme as Scarlett's import does.
              theme-check pack <folder> [--out <file>]  Checks the theme, then writes it as a .scarlett-theme
                                                        (by default <id>.scarlett-theme in the current folder).
              theme-check schemas <folder>              Writes the JSON Schemas for a theme's files into the folder.

            Each problem is one line: file: $.path: error|warning: what is wrong. The exit code is 0 when there are no
            errors, 1 when the theme has errors, and 2 when theme-check couldn't do what was asked.
            """;

        /// <summary>
        /// The official themes a theme can build on, bundled in this program as they are in Scarlett and listed as
        /// Extensions/OfficialThemes.cs lists them: Scarlett Default and Blades.
        /// </summary>
        private static readonly string[] OfficialIds = { ThemeLoader.DefaultId, "scarlett.blades" };

        private static readonly Dictionary<string, EmbeddedPackageFiles> Bundled = OfficialIds.ToDictionary(
            id => id, id => new EmbeddedPackageFiles(typeof(Program).Assembly, $"Scarlett.Themes.{id}/"), StringComparer.Ordinal);

        private static IPackageFiles? Official(string id) => Bundled.TryGetValue(id, out var files) && files.HasFiles ? files : null;

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length == 0)
            {
                Console.Error.WriteLine(Usage);
                return Failed;
            }
            switch (args[0])
            {
                case "--help" or "-h" or "/?":
                    Console.WriteLine(Usage);
                    return Passed;
                case "pack":
                    if (args.Length == 2) return Pack(args[1], null);
                    if (args.Length == 4 && args[2] == "--out") return Pack(args[1], args[3]);
                    break;
                case "schemas":
                    if (args.Length == 2) return Schemas(args[1]);
                    break;
                default:
                    if (args.Length == 1 && !args[0].StartsWith('-')) return Check(args[0]);
                    break;
            }
            Console.Error.WriteLine(Usage);
            return Failed;
        }

        private static int Check(string path)
        {
            ThemeLoadResult result;
            if (Directory.Exists(path))
                result = ThemeCheck.CheckFolder(path, Official);
            else if (File.Exists(path) && path.EndsWith(ThemeCheck.Extension, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    result = ThemeCheck.CheckArchive(stream, Official).Load;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"{path} couldn't be read: {e.Message}");
                    return Failed;
                }
            }
            else
            {
                Console.Error.WriteLine(File.Exists(path) || Directory.Exists(path)
                    ? $"{path} is neither a folder nor a {ThemeCheck.Extension} file."
                    : $"There is no folder or file at {path}.");
                return Failed;
            }
            Report(result);
            return result.Theme == null || result.HasErrors ? ThemeErrors : Passed;
        }

        private static int Pack(string folder, string? output)
        {
            if (!Directory.Exists(folder))
            {
                Console.Error.WriteLine($"{folder} isn't a folder. theme-check packs a theme's folder.");
                return Failed;
            }
            var result = ThemeCheck.CheckFolder(folder, Official);
            Report(result);
            if (result.Theme == null || result.HasErrors)
            {
                Console.Error.WriteLine("Not packed: fix the errors first.");
                return ThemeErrors;
            }

            var contents = ThemeCheck.Contents(folder, result.Theme);
            foreach (var (path, why) in contents.LeftOut) Console.WriteLine($"{path}: left out: {why}");
            if (contents.Refused.Count > 0)
            {
                foreach (var problem in contents.Refused) Console.WriteLine(ThemeCheck.Line(problem));
                Console.Error.WriteLine("Not packed: theme.json names files a theme package can't hold.");
                return ThemeErrors;
            }
            output ??= Path.Combine(Environment.CurrentDirectory, result.Theme.Id + ThemeCheck.Extension);
            var packed = ThemeCheck.Pack(new FolderPackageFiles(folder), contents.Files, output, Official);
            if (packed.Failure != null)
            {
                Console.Error.WriteLine($"Not packed: {packed.Failure}");
                return Failed;
            }
            if (!packed.Packed)
            {
                // The archive as written didn't pass an import's checks, so it was deleted.
                Console.WriteLine("The packed archive, checked as an import:");
                Report(packed.Reopened!.Load);
                Console.Error.WriteLine("Not packed: the archive doesn't pass an import's checks.");
                return ThemeErrors;
            }
            Console.WriteLine($"Packed {contents.Files.Count} files into {Path.GetFullPath(output)}, which passes an import's checks.");
            return Passed;
        }

        private static int Schemas(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                foreach (var (file, json) in ThemeSchemas.All())
                {
                    string path = Path.Combine(folder, file);
                    File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    Console.WriteLine($"Wrote {Path.GetFullPath(path)}.");
                }
                return Passed;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"The schemas couldn't be written: {e.Message}");
                return Failed;
            }
        }

        private static void Report(ThemeLoadResult result)
        {
            foreach (var problem in result.Problems) Console.WriteLine(ThemeCheck.Line(problem));
            Console.WriteLine(ThemeCheck.Summary(result));
        }
    }
}
