using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Extensions
{
    /// <summary>Whether a theme can be applied: it can, it is written for a newer Scarlett, or its package can't be used at all.</summary>
    internal enum ThemeHealth { Fine, NeedsNewerScarlett, CantBeUsed }

    /// <summary>What a checked archive is, as the import page says it.</summary>
    internal enum ImportOutcome
    {
        /// <summary>The archive or the theme in it has errors.</summary>
        CantImport,
        /// <summary>The theme is written for a newer Scarlett than this one.</summary>
        NeedsNewerScarlett,
        /// <summary>This very archive is installed already.</summary>
        AlreadyInstalled,
        /// <summary>A theme that isn't installed.</summary>
        New,
        /// <summary>Another version of an installed theme, the same or newer by its number.</summary>
        OtherVersion,
        /// <summary>Another version of an installed theme, older than the installed one.</summary>
        OlderVersion,
    }

    /// <summary>One theme as the Themes page shows it: its listing, whether it is in use, what its manifest says and how its load went.</summary>
    internal sealed record ThemeEntry(
        ThemeListing Listing,
        bool InUse,
        string Name,
        string? Author,
        string? Description,
        ThemeHealth Health,
        IReadOnlyList<LayoutProblem> Problems)
    {
        public string Id => Listing.Id;

        public int Errors => Problems.Count(p => p.IsError);

        /// <summary>Apply is offered for every theme but the one in use, and does something only for one that can be used.</summary>
        public bool CanApply => !InUse && Health == ThemeHealth.Fine;

        /// <summary>Official themes can't be removed or rolled back.</summary>
        public bool CanRemove => !Listing.IsOfficial;

        public bool CanGoBack => !Listing.IsOfficial && Listing.PreviousVersion != null;
    }

    /// <summary>
    /// What Settings → Extensions → Themes shows, free of XAML (docs/theme-packages.md, section 2): the themes in their
    /// order with the one in use marked, each theme's state and problems, and what a checked archive is. The rows that
    /// draw it are <c>ExtensionsSettingsRows</c>.
    /// </summary>
    internal static class ThemePage
    {
        /// <summary>The most problems listed for an archive that can't be imported; the rest are counted.</summary>
        public const int MaxProblemsShown = 20;

        /// <summary>
        /// The themes as the page lists them: <paramref name="listings"/> in the store's order (official first, then
        /// imported by name), each with its load.
        /// </summary>
        public static List<ThemeEntry> Entries(IEnumerable<ThemeListing> listings, string selectedId, Func<ThemeListing, ThemeLoadResult> load) =>
            listings.Select(listing => Entry(listing, selectedId, load(listing))).ToList();

        public static ThemeEntry Entry(ThemeListing listing, string selectedId, ThemeLoadResult load)
        {
            var manifest = load.Theme?.Packages[0].Manifest;
            return new ThemeEntry(
                listing,
                listing.Id == selectedId,
                PackageManifest.DisplayText(listing.Name) ?? listing.Id,
                manifest?.Author,
                manifest?.Description,
                HealthOf(load),
                Ordered(load.Problems));
        }

        public static ThemeHealth HealthOf(ThemeLoadResult load) =>
            load.NeedsNewerScarlett ? ThemeHealth.NeedsNewerScarlett
            : load.Rejected ? ThemeHealth.CantBeUsed
            : ThemeHealth.Fine;

        /// <summary>Errors first, then warnings, each in the order they were found.</summary>
        public static List<LayoutProblem> Ordered(IEnumerable<LayoutProblem> problems) =>
            problems.Where(p => p.IsError).Concat(problems.Where(p => !p.IsError)).ToList();

        /// <summary>The problems shown for an archive (errors first, at most <see cref="MaxProblemsShown"/>) and how many more there are.</summary>
        public static (IReadOnlyList<LayoutProblem> Shown, int More) Shown(IEnumerable<LayoutProblem> problems)
        {
            var ordered = Ordered(problems);
            return ordered.Count <= MaxProblemsShown
                ? (ordered, 0)
                : (ordered.Take(MaxProblemsShown).ToList(), ordered.Count - MaxProblemsShown);
        }

        /// <summary>Where a problem is, in words: the file, and the field inside it when it is about one ("theme.json, colors.text").</summary>
        public static string Where(LayoutProblem problem)
        {
            string field = problem.Path.StartsWith("$.", StringComparison.Ordinal) ? problem.Path[2..]
                : problem.Path.StartsWith("$[", StringComparison.Ordinal) ? problem.Path[1..]
                : "";
            return field.Length == 0 ? problem.File : problem.File + ", " + field;
        }

        /// <summary>Reset theme is offered while a theme other than Scarlett Default is in use.</summary>
        public static bool ShowsReset(string selectedId) => selectedId != ThemeLoader.DefaultId;

        public static ImportOutcome OutcomeOf(ImportPlan plan) =>
            plan.Check.NeedsNewerScarlett ? ImportOutcome.NeedsNewerScarlett
            : plan.Check.HasErrors || plan.Check.Files == null ? ImportOutcome.CantImport
            : plan.Kind == ImportKind.SameArchive ? ImportOutcome.AlreadyInstalled
            : plan.Kind == ImportKind.New ? ImportOutcome.New
            : plan.IsOlder ? ImportOutcome.OlderVersion
            : ImportOutcome.OtherVersion;

        /// <summary>What a theme's own package changes: how many screens it lays out, how many templates it draws and how many token values it sets.</summary>
        public static (int Screens, int Templates, int Values) Changes(LoadedTheme theme)
        {
            var own = theme.Packages[0].Definition;
            int templates = own.Templates.Values.Count(path => path != ThemeDefinition.BuiltIn);
            int values = own.Tokens.Values.Sum(section => section.Count);
            return (own.Layouts.Count, templates, values);
        }
    }
}
