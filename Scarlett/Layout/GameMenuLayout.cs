using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What the in-game menu's code needs of its layout, free of XAML: its parts, the check a plan must pass before the
    /// full menu over a game is drawn from it, and the last-resort arrangement used when it can't be. The menu's cursor
    /// moves on screen among the page's items, as before, so the page is the layout's one region and nothing asks it for
    /// a move. The side rail (Settings → Appearance → Menu layout) is still arranged by the menu's code.
    /// </summary>
    internal static class GameMenuLayout
    {
        public const string Surface = "game-menu";

        /// <summary>
        /// The tab bar (the band, the pause chip, LB, the tabs' icons with their dot, RB, and the battery and time) and the
        /// page under it (the tab's contents, with the hints along the foot).
        /// </summary>
        public const string Tabs = "gamemenu.tabs", Page = "gamemenu.page";

        /// <summary>The page's region: the one the menu's cursor is on.</summary>
        public const string PageRegion = "page";

        /// <summary>The parts an in-game menu layout places.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Tabs, Page };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves the
        /// menu's variant for the load's device with the menu's own checks. A package with no <c>gamemenu.json</c> inherits its base's.
        /// The plan is null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What the menu's code needs beyond what the validator checks: both parts placed exactly once, the page the one
        /// region, with the ID <see cref="PageRegion"/>, and the cursor starting on it.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Array.Empty<string>(), "The in-game menu's", problems);
            CheckOneRegion(plan, Page, PageRegion, "The in-game menu's", problems);
        }

        /// <summary>
        /// A menu's cursor is its page's own: the page must be the region <paramref name="id"/> the cursor starts on, and
        /// no other node may take the cursor, as the menu's code would never give it one. Shared with Quick access's card.
        /// </summary>
        internal static void CheckOneRegion(LayoutPlan plan, string page, string id, string whose, List<LayoutProblem> problems)
        {
            foreach (var node in plan.Root.DescendantsAndSelf())
            {
                if (node.Type == "part" && node.Name == page)
                {
                    if (node.Id != id)
                        problems.Add(LayoutProblem.Error(plan.File, node.Path + ".id",
                            $"{whose} code finds its page by the id \"{id}\". Give it that id."));
                }
                else if (node.TakesCursor)
                {
                    problems.Add(LayoutProblem.Error(plan.File, node.Path,
                        $"{whose} cursor moves among its page's own items, so nothing else in its layout can take the cursor yet."));
                }
            }
            if (plan.FocusStart != id)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"{whose} cursor starts on its page: its \"focus\" needs \"start\": \"{id}\"."));
        }

        /// <summary>How many times each part is placed in a plan.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Array.Empty<string>());

        /// <summary>
        /// The full menu as Scarlett Default's layout arranges it, written in code for when that layout can't be used: the
        /// tab bar in a row as tall as it is (its height is the <c>gameMenu.topBarHeight</c> token, kept by the bar) and
        /// the page in the rest. The page is the one region and where the cursor starts. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            var root = new PlanNode("grid", At)
            {
                Rows = new[] { new PlanLength(PlanLengthKind.Auto, 1), new PlanLength(PlanLengthKind.Star, 1) },
                Children = new[]
                {
                    Part(Tabs),
                    Region(Part(Page, new PlanPlacement { Row = 1 }), PageRegion),
                },
            };
            return Plan(Surface, root, PageRegion);
        }
    }
}
