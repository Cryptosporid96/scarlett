using Scarlett.Layout;
using Scarlett.Services;
using System;

namespace Scarlett.Extensions
{
    /// <summary>Why the theme the player picked isn't the one this start draws (docs/theme-packages.md, section 6).</summary>
    internal enum ThemeStartNote
    {
        /// <summary>The picked theme is in use (or Scarlett Default is picked).</summary>
        None,
        /// <summary>Two starts in a row with it ended before the shell had been up for ten seconds: the previous selection, or Scarlett Default, is selected now.</summary>
        FellBack,
        /// <summary>It is missing, unreadable or fails validation: Scarlett Default for this start, the selection kept.</summary>
        CantBeUsed,
        /// <summary>It was written for a newer Scarlett: Scarlett Default for this start, the selection kept.</summary>
        NeedsNewerScarlett,
        /// <summary>Scarlett started with <c>--safe-mode</c>: Scarlett Default whatever is selected.</summary>
        SafeMode,
    }

    /// <summary>
    /// The theme a start draws, decided once before the shell is built: its ID, its load (null for Scarlett Default,
    /// which the shell loads itself), the theme that was picked but isn't drawn and why, and whether the start marker
    /// was written (so the shell clears it once it has been up for ten seconds).
    /// </summary>
    internal sealed record ThemeStartState(string ThemeId, ThemeLoadResult? Loaded, string? NotUsedId, ThemeStartNote Note, bool Marked)
    {
        /// <summary>Scarlett Default, nothing else asked for: what a start with nothing imported gets.</summary>
        public static readonly ThemeStartState ScarlettDefault = new(ThemeLoader.DefaultId, null, null, ThemeStartNote.None, false);

        /// <summary>Whether the player should be told (a toast at start, the theme's row in Settings): the picked theme isn't drawn, for a reason other than safe mode.</summary>
        public bool TellsPlayer => NotUsedId != null && Note is ThemeStartNote.FellBack or ThemeStartNote.CantBeUsed or ThemeStartNote.NeedsNewerScarlett;

        /// <summary>
        /// Where every screen takes its layout from this start: Scarlett Default as the shell loaded it (with the
        /// device) and this start's theme, with the same device, when it isn't Scarlett Default.
        /// </summary>
        public LayoutSources Sources(ThemeLoadResult scarlettDefault) =>
            new(scarlettDefault, Loaded is { } loaded ? loaded with { Device = scarlettDefault.Device } : null);
    }

    /// <summary>
    /// Decides the theme a start draws (docs/theme-packages.md, section 6), free of WinUI so the tests run it as the app
    /// does. In order: safe mode draws Scarlett Default and touches nothing; a Debug build's development theme
    /// (<c>dev-theme</c>) wins over the store, as it always has, and leaves the store alone; a store that has never
    /// had an index (nothing ever imported or selected) or whose selection is Scarlett Default with nothing pending
    /// draws Scarlett Default with no file written, so such a start does no more than before; otherwise the store's
    /// <see cref="ThemeStore.BeginStart"/> picks the theme (falling back after two unfinished starts) and writes the
    /// marker, and the theme is loaded and validated again. One that can't be used gives Scarlett Default for this
    /// start and keeps the selection.
    /// </summary>
    internal static class ThemeStart
    {
        /// <param name="store">The theme store (ActiveTheme.Store in the app); asked only when needed.</param>
        /// <param name="safeMode">Scarlett started with <c>--safe-mode</c>.</param>
        /// <param name="devTheme">The development theme's ID (Debug builds with a dev-theme file only), or null.</param>
        /// <param name="bundled">Finds a bundled package by ID, development ones included, for the development theme.</param>
        public static ThemeStartState Choose(Func<ThemeStore> store, bool safeMode, string? devTheme, Func<string, IPackageFiles?> bundled)
        {
            if (safeMode)
            {
                string selected = store().SelectedId;
                return new ThemeStartState(ThemeLoader.DefaultId, null, selected == ThemeLoader.DefaultId ? null : selected, ThemeStartNote.SafeMode, false);
            }
            if (!string.IsNullOrEmpty(devTheme) && devTheme != ThemeLoader.DefaultId) return Development(devTheme, bundled);

            var themes = store();
            if (themes.IndexState == IndexState.Missing || (themes.SelectedId == ThemeLoader.DefaultId && themes.PendingId == null && themes.TrialId == null))
                return ThemeStartState.ScarlettDefault;

            var plan = themes.BeginStart();
            string? fellBackFrom = plan.FellBackFrom;
            var note = fellBackFrom != null ? ThemeStartNote.FellBack : ThemeStartNote.None;
            if (plan.ThemeId == ThemeLoader.DefaultId) return new ThemeStartState(ThemeLoader.DefaultId, null, fellBackFrom, note, true);

            var loaded = themes.Load(plan.ThemeId);
            if (loaded.Theme != null && !loaded.Rejected) return new ThemeStartState(plan.ThemeId, loaded, fellBackFrom, note, true);

            DebugLogger.Log($"[Themes] {plan.ThemeId} can't be used ({loaded.Problems.Count} problem{(loaded.Problems.Count == 1 ? "" : "s")}); Scarlett Default this start, the selection is kept");
            foreach (var problem in loaded.Problems)
                if (problem.IsError) DebugLogger.Log("[Themes] " + problem);
            // A fallback that can't be used either: the player hears about the theme they picked.
            if (fellBackFrom != null) return new ThemeStartState(ThemeLoader.DefaultId, null, fellBackFrom, ThemeStartNote.FellBack, true);
            return new ThemeStartState(ThemeLoader.DefaultId, null, plan.ThemeId,
                loaded.NeedsNewerScarlett ? ThemeStartNote.NeedsNewerScarlett : ThemeStartNote.CantBeUsed, true);
        }

        /// <summary>
        /// The theme a live rebuild draws (docs/theme-packages.md, section 3): the theme with this ID from the store,
        /// loaded and validated again, or Scarlett Default when it is Scarlett Default or can't be used (with why, for the
        /// theme's row and a toast, as at start). No start marker is written: the rebuild isn't a start.
        /// </summary>
        public static ThemeStartState ForRebuild(ThemeStore store, string id) =>
            id == ThemeLoader.DefaultId ? ThemeStartState.ScarlettDefault : ForRebuild(id, store.Load(id));

        /// <summary>
        /// The same, from a load already made (the theme preview and Apply load the theme first, so a theme that can't be
        /// used stops them before anything is torn down): the theme with this ID, or Scarlett Default with why.
        /// </summary>
        public static ThemeStartState ForRebuild(string id, ThemeLoadResult loaded)
        {
            if (id == ThemeLoader.DefaultId) return ThemeStartState.ScarlettDefault;
            if (loaded.Theme != null && !loaded.Rejected) return new ThemeStartState(id, loaded, null, ThemeStartNote.None, false);
            DebugLogger.Log($"[Themes] {id} can't be used ({loaded.Problems.Count} problem{(loaded.Problems.Count == 1 ? "" : "s")}); Scarlett Default drawn");
            return new ThemeStartState(ThemeLoader.DefaultId, null, id,
                loaded.NeedsNewerScarlett ? ThemeStartNote.NeedsNewerScarlett : ThemeStartNote.CantBeUsed, false);
        }

        /// <summary>The development theme, as the dev-theme file names it: a bundled package, or Scarlett Default when it isn't one or can't be used.</summary>
        private static ThemeStartState Development(string id, Func<string, IPackageFiles?> bundled)
        {
            var package = bundled(id);
            var loaded = package != null ? ThemeLoader.LoadAndValidate(package, bundled) : null;
            if (loaded?.Theme == null || loaded.Rejected)
            {
                DebugLogger.Log($"[Layout] tokens: \"{id}\" {(package == null ? "isn't bundled" : "can't be used")}; Scarlett's own values are kept");
                return ThemeStartState.ScarlettDefault;
            }
            return new ThemeStartState(id, loaded, null, ThemeStartNote.None, false);
        }

        /// <summary>Scarlett Default from the official themes, loaded and validated (no device yet: the shell gives it one).</summary>
        public static ThemeLoadResult LoadScarlettDefault(Func<string, IPackageFiles?> official, LayoutTimings? timings = null)
        {
            if (official(ThemeLoader.DefaultId) is not { } package)
                return new ThemeLoadResult(null, new[] { LayoutProblem.Error(ThemeLoader.ManifestFile, "$", "Scarlett Default isn't embedded in the app.") });
            return ThemeLoader.LoadAndValidate(package, official, timings);
        }
    }
}
