using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What the game page's code needs of its layout, free of XAML: its parts, the regions its code reads by ID, the check
    /// a plan must pass before the page is drawn from it, the last-resort arrangement used when it can't be, and the small
    /// graph of its regions the page asks where a move between its rows goes. The page isn't a tab: while it is open it has
    /// the controller, and the launcher's one cursor isn't asked.
    /// </summary>
    internal static class GamePageLayout
    {
        public const string Surface = "game-page";

        /// <summary>
        /// The art behind everything (with its two scrims), Back, the title block (chips, logo or name, status), the buttons,
        /// the download in their place, the loading screen, the Performance strip (the game's preset as tiles), the
        /// screenshots and trailers, and the description.
        /// </summary>
        public const string Art = "gamepage.art", Back = "gamepage.back", Title = "gamepage.title", Buttons = "gamepage.buttons",
            Download = "gamepage.download", Launch = "gamepage.launch", Performance = "gamepage.performance", Media = "gamepage.media",
            Description = "gamepage.description";

        /// <summary>The page's own hint bar, placed as the smart primitive "hints".</summary>
        public const string Hints = "hints";

        /// <summary>
        /// The page's rows as regions, by the IDs its code reads: the buttons (where the page opens), the Performance
        /// strip, the screenshots and trailers, and the description.
        /// </summary>
        public const string ButtonsRegion = "buttons", PerformanceRegion = "performance", MediaRegion = "media", AboutRegion = "about";

        /// <summary>The parts a game page layout can place.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Art, Back, Title, Buttons, Download, Launch, Performance, Description, Media };

        /// <summary>
        /// The parts a game page layout may leave out: the Performance strip came after themes could have a game page of
        /// their own, so a layout without it is still whole, and the page then shows no strip. Placed, it is placed once.
        /// </summary>
        public static readonly IReadOnlyList<string> OptionalParts = new[] { Performance };

        /// <summary>The parts every game page layout places.</summary>
        private static readonly IReadOnlyList<string> RequiredParts = Without(Parts, OptionalParts);

        /// <summary>The smart primitives a game page layout places, each the page's own element.</summary>
        public static readonly IReadOnlyList<string> Smart = new[] { Hints };

        /// <summary>The region each part that takes the cursor must be, by its ID.</summary>
        public static readonly IReadOnlyList<(string Part, string Id)> Regions = new[]
        {
            (Buttons, ButtonsRegion), (Performance, PerformanceRegion), (Media, MediaRegion), (Description, AboutRegion),
        };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves the game
        /// page's variant for the load's device with the page's own checks. A package with no <c>game-page.json</c> inherits its base's.
        /// The plan is null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What the page's code needs beyond what the validator checks: every part but the optional ones and the hints
        /// placed exactly once (the resolver reports a part placed twice, the optional ones too), each row the region with
        /// the ID the page's code knows it by, and the cursor starting on the buttons.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, RequiredParts, Smart, "The game page's", problems);
            foreach (var node in plan.Root.DescendantsAndSelf())
                foreach (var (part, id) in Regions)
                    if (node.Type == "part" && node.Name == part && node.Id != id)
                        problems.Add(LayoutProblem.Error(plan.File, node.Path + ".id",
                            $"The game page's code finds \"{part}\" by the id \"{id}\". Give it that id."));
            if (plan.FocusStart != ButtonsRegion)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"The game page opens on its buttons: its \"focus\" needs \"start\": \"{ButtonsRegion}\"."));
        }

        /// <summary>How many times each game page part and the hints are placed in a plan, by name or node type.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Smart);

        /// <summary>
        /// The page's regions from its drawn plan: the buttons, the Performance strip (when the layout places it), which
        /// counts as showing only while <paramref name="performanceShowing"/> says so (none: never; a store game, an app or
        /// a device where presets aren't in force skip the row), the screenshots and trailers, which count as showing only
        /// while <paramref name="mediaShowing"/> says so (a game without any skips the row), and the description.
        /// </summary>
        public static FocusGraph Focus(LayoutPlan plan, Func<bool> mediaShowing, Func<bool>? performanceShowing = null) =>
            FocusGraph.FromPlan(plan, showing: id => id switch
            {
                MediaRegion => mediaShowing(),
                PerformanceRegion => performanceShowing?.Invoke() == true,
                _ => true,
            });

        /// <summary>The plan places the Performance strip (as its region): without it the page has no strip.</summary>
        public static bool PlacesPerformance(LayoutPlan plan)
        {
            foreach (var region in plan.Regions)
                if (region.Name == Performance) return true;
            return false;
        }

        /// <summary>
        /// Where <paramref name="move"/> goes from the region <paramref name="from"/>: the first of its targets that is
        /// showing, or null when it names none (the cursor stays). Nothing goes on to the frame: the page covers it.
        /// </summary>
        public static string? Next(FocusGraph graph, string from, string move)
        {
            if (graph.Region(from) is not { } region || !region.Moves.TryGetValue(move, out var targets)) return null;
            for (int i = 0; i < targets.Count; i++)
                if (graph.Takes(targets[i])) return targets[i].Id;
            return null;
        }

        /// <summary>
        /// The game page as Scarlett Default's layout arranges it, written in code for when that layout can't be used, so
        /// it looks and works as it does with it: the art filling the page; Back 56 in and 26 down; the title block 72 in
        /// and 100 down, 680 wide; the buttons 72 in and 352 down, and the download 340 down, 580 wide, in their place; the
        /// loading screen at the bottom left, 72 in at each side and 76 up, 660 wide; at the bottom, 72 in and 56 from the
        /// right and the bottom, the Performance strip over the description and the media, 14 apart, those two in a
        /// 460-pixel column and the rest, 40 apart, the media at the column's foot; the hints at the bottom right, 56 in
        /// and 16 up. Its regions, their moves and actions and the start are the layout's too. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            static PlanPlacement TopLeft(double left, double top, double? width = null) =>
                new() { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Top, Margin = new PlanThickness(left, top, 0, 0), Width = width };
            var buttons = Region(Part(Buttons, TopLeft(72, 352)), ButtonsRegion);
            var performance = Region(Part(Performance), PerformanceRegion, ("up", ButtonsRegion));
            var about = Region(Part(Description), AboutRegion);
            var media = Region(Part(Media, new PlanPlacement { Column = 1, AlignY = PlanAlignY.Bottom }), MediaRegion, ("down", AboutRegion));
            var root = new PlanNode("layer", At)
            {
                Children = new[]
                {
                    Part(Art),
                    Part(Back, TopLeft(56, 26)),
                    Part(Title, TopLeft(72, 100, 680)),
                    buttons with { Moves = Moves(("down", new[] { PerformanceRegion, MediaRegion, AboutRegion })) },
                    Part(Download, TopLeft(72, 340, 580)),
                    Part(Launch, new PlanPlacement { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(72, 0, 72, 76), Width = 660 }),
                    new PlanNode("stack", At)
                    {
                        Placement = new PlanPlacement { AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(72, 0, 56, 56) },
                        Spacing = 14,
                        Children = new[]
                        {
                            performance with { Moves = Moves(("up", new[] { ButtonsRegion }), ("down", new[] { MediaRegion, AboutRegion })) },
                            new PlanNode("grid", At)
                            {
                                Columns = new[] { new PlanLength(PlanLengthKind.Pixels, 460), new PlanLength(PlanLengthKind.Star, 1) },
                                ColumnSpacing = 40,
                                Children = new[]
                                {
                                    about with { Moves = Moves(("up", new[] { MediaRegion, PerformanceRegion, ButtonsRegion })) },
                                    media with { Moves = Moves(("up", new[] { PerformanceRegion, ButtonsRegion }), ("down", new[] { AboutRegion })) },
                                },
                            },
                        },
                    },
                    Supplied(Hints, new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(0, 0, 56, 16) }),
                },
            };
            return Plan(Surface, root, ButtonsRegion);
        }

        /// <summary><paramref name="all"/> without the names in <paramref name="left"/>, in order.</summary>
        private static IReadOnlyList<string> Without(IReadOnlyList<string> all, IReadOnlyList<string> left)
        {
            var kept = new List<string>(all.Count);
            foreach (var name in all)
            {
                bool leftOut = false;
                foreach (var other in left) leftOut |= other == name;
                if (!leftOut) kept.Add(name);
            }
            return kept;
        }

        /// <summary>Named moves, each to a list of targets tried in order.</summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves(params (string Move, string[] To)[] moves)
        {
            var named = new Dictionary<string, IReadOnlyList<MoveTarget>>(StringComparer.Ordinal);
            foreach (var (move, to) in moves)
            {
                var targets = new MoveTarget[to.Length];
                for (int i = 0; i < to.Length; i++) targets[i] = new MoveTarget(to[i]);
                named[move] = targets;
            }
            return named;
        }
    }
}
