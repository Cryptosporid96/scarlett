using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Layout
{
    /// <summary>Home's layout as resolved for drawing, or null when it can't be used, with every problem found on the way.</summary>
    internal sealed record HomeLayoutResult(LayoutPlan? Plan, IReadOnlyList<LayoutProblem> Problems);

    /// <summary>
    /// What Home's code needs of its layout, free of XAML: its parts by name, the container its code adjusts, the
    /// checks a plan must pass before Home is drawn from it, and the last-resort arrangement used when it can't be.
    /// </summary>
    internal static class HomeLayout
    {
        public const string Surface = "home";

        public const string Dock = LayoutCatalog.QuickResumeDock, Source = "home.hero.source", Title = "home.hero.title", Meta = "home.hero.meta",
            Friends = "home.hero.friends", Buttons = "home.hero.buttons", Stats = "home.hero.stats", Strip = LayoutCatalog.QuickResumeStrip,
            JumpLabel = "home.jumpLabel", Empty = "home.empty";

        /// <summary>Every Home part, in the order today's Home stacks them (back to front).</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Dock, Source, Title, Meta, Friends, Buttons, Stats, Strip, JumpLabel, Empty };

        /// <summary>
        /// The ID of the stack that holds the hero's lines. Home's code fits it to the screen (its top margin and its
        /// spacing shrink on a short screen, and the hero moves up for the strip), so a layout must have it.
        /// </summary>
        public const string HeroStack = "hero";

        /// <summary>
        /// Loads Scarlett Default, validates it and resolves Home's variant for the load's device. The plan is null when anything is
        /// an error; warnings alone don't stop it. <paramref name="timings"/>, when given, gets each stage's time.
        /// </summary>
        public static HomeLayoutResult Build(IPackageFiles scarlettDefault, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(scarlettDefault, id => id == ThemeLoader.DefaultId ? scarlettDefault : null, timings), timings);

        /// <summary>As <see cref="Build"/>, from Scarlett Default already loaded and validated (the shell loads it once at start-up).</summary>
        public static HomeLayoutResult Resolve(ThemeLoadResult scarlettDefault, LayoutTimings? timings = null)
        {
            var built = SurfaceLayout.Resolve(scarlettDefault, Surface, timings);
            var problems = new List<LayoutProblem>(built.Problems);
            if (built.Plan == null) return new HomeLayoutResult(null, problems);
            Check(built.Plan, problems);
            return new HomeLayoutResult(SurfaceLayout.HasError(problems, built.Problems.Count) ? null : built.Plan, problems);
        }

        /// <summary>What Home's code needs beyond what the validator checks: the hero's stack and exactly one row.</summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            var hero = plan.Find(HeroStack);
            if (hero == null || hero.Type != "stack")
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}",
                    $"Home's layout needs a \"stack\" with the id \"{HeroStack}\" for the hero's lines: Home fits it to the screen."));
            var rows = plan.Root.DescendantsAndSelf().FindAll(IsRow);
            if (rows.Count != 1)
                problems.Add(LayoutProblem.Error(plan.File, rows.Count == 0 ? $"$.variants.{plan.Variant}" : rows[1].Path,
                    "Home's layout places its row, the \"carousel\", exactly once."));
        }

        /// <summary>
        /// Loads any theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves Home's
        /// variant for the load's device, with Home's own checks: <see cref="Check"/> when the layout is Scarlett Default's (the theme's
        /// own or inherited), <see cref="CheckOther"/> otherwise. The plan is null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult BuildTheme(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            ResolveTheme(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="BuildTheme"/>, from a theme already loaded and validated (a development switch loads it once for the frame and Home).</summary>
        public static SurfaceLayoutResult ResolveTheme(ThemeLoadResult loaded, LayoutTimings? timings = null)
        {
            var built = SurfaceLayout.Resolve(loaded, Surface, timings);
            if (built.Plan == null) return built;
            var problems = new List<LayoutProblem>(built.Problems);
            if (IsScarlettDefaults(built.Plan, built.Theme!)) Check(built.Plan, problems);
            else CheckOther(built.Plan, problems);
            return built with { Plan = SurfaceLayout.HasError(problems, built.Problems.Count) ? null : built.Plan, Problems = problems };
        }

        /// <summary>Whether a theme's Home layout is Scarlett Default's: the theme is Scarlett Default, or it inherits Home's layout from it.</summary>
        public static bool IsScarlettDefaults(LayoutPlan plan, LoadedTheme theme) =>
            theme.Id == ThemeLoader.DefaultId || plan.File.StartsWith(ThemeLoader.DefaultId + "/", StringComparison.Ordinal);

        /// <summary>Whether a node is the place Home shows its games in: the carousel that is Home's row, or a list on <c>home.games</c>.</summary>
        public static bool IsGames(PlanNode node) =>
            IsRow(node) || node.Type == "list" && node.Binds.TryGetValue("items", out var items) && items == GamesFeed;

        /// <summary>
        /// Whether a node is Home's own row: a carousel on <c>home.games</c> (or on nothing, as the last resort writes it).
        /// A carousel on another feed of games is drawn from its template, not by Home's row code.
        /// </summary>
        public static bool IsRow(PlanNode node) => node.Type == "carousel" && LayoutCatalog.IsHomeRow(Surface, node.Binds.GetValueOrDefault("items"));

        /// <summary>Whether Home's layout places its native row, regardless of whether XAML has attached it yet.</summary>
        public static bool HasNativeRow(LayoutPlan plan) => plan.Root.DescendantsAndSelf().Any(IsRow);

        public const string GamesFeed = "home.games";

        /// <summary>
        /// What Home's code needs of a layout other than Scarlett Default's: exactly one place for its games, which is
        /// the cursor's main region. The hero's stack isn't needed: Home fits only Scarlett Default's to the screen.
        /// </summary>
        public static void CheckOther(LayoutPlan plan, List<LayoutProblem> problems)
        {
            var places = plan.Root.DescendantsAndSelf().FindAll(IsGames);
            if (places.Count != 1)
                problems.Add(LayoutProblem.Error(plan.File, places.Count == 0 ? $"$.variants.{plan.Variant}" : places[1].Path,
                    $"Home's layout has exactly one place for its games: the \"carousel\" (Home's row) or a \"list\" on \"{GamesFeed}\"."));
            else if (places[0].Id == null)
                problems.Add(LayoutProblem.Error(plan.File, places[0].Path + ".id",
                    "Home's place for its games needs an \"id\": the cursor finds the region it is on by its id."));
        }

        /// <summary>How many times each Home part and the row are placed in a plan, by part name and "carousel".</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan)
        {
            var counts = Parts.Append("carousel").ToDictionary(p => p, _ => 0, StringComparer.Ordinal);
            foreach (var node in plan.Root.DescendantsAndSelf())
            {
                string? key = IsRow(node) ? "carousel" : node.Type == "part" ? node.Name : null;
                if (key != null) counts[key] = counts.GetValueOrDefault(key) + 1;
            }
            return counts;
        }

        /// <summary>
        /// A plain arrangement for when Home's layout can't be used, so Home still works: the panel at the top right,
        /// the hero's lines in a stack at the top left, the strip, label and row at the bottom and the empty text in the
        /// middle. It has none of the layout's margins; the row keeps its height, which its code draws within. Its
        /// regions, moves, start and entries are Scarlett Default's exactly (<see cref="Moves"/>), so the cursor moves as
        /// it does with the layout; the tests hold the two equal.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            const string at = "(built in)";
            var moves = Moves(at);
            PlanNode Part(string name, PlanPlacement? placement = null) => new("part", at) { Name = name, Placement = placement ?? PlanPlacement.None };
            // Each region has a path of its own: the renderer finds a node's region by its path.
            PlanNode Region(PlanNode node, string id) =>
                node with { Id = id, Path = $"{at} {id}", TakesCursor = true, Moves = moves.GetValueOrDefault(id, LayoutNode.NoMoves) };
            var root = new PlanNode("layer", at)
            {
                Children = new[]
                {
                    Region(Part(Dock, new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Top }), "dock"),
                    new PlanNode("stack", at)
                    {
                        Id = HeroStack,
                        Placement = new PlanPlacement { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Top },
                        Children = new[]
                        {
                            Part(Source), Part(Title), Part(Meta), Part(Friends),
                            new PlanNode("stack", at) { Orientation = PlanOrientation.Horizontal, Children = new[] { Region(Part(Buttons), "buttons"), Part(Stats) } },
                        },
                    },
                    new PlanNode("stack", at)
                    {
                        Placement = new PlanPlacement { AlignY = PlanAlignY.Bottom },
                        Children = new[]
                        {
                            Region(Part(Strip), "strip"), Part(JumpLabel),
                            Region(new PlanNode("carousel", at) { Placement = new PlanPlacement { Height = 232 } }, "row"),
                        },
                    },
                    Part(Empty, new PlanPlacement { AlignX = PlanAlignX.Center, AlignY = PlanAlignY.Center }),
                },
            };
            return new LayoutPlan(at, Surface, LayoutFile.DefaultVariant, root)
            {
                FocusStart = "row",
                FocusEnter = new Dictionary<string, IReadOnlyList<MoveTarget>>(StringComparer.Ordinal)
                {
                    ["down"] = new[] { new MoveTarget("buttons", new LayoutWhen(HomeViewModel.HeroFeed, null, at)), new MoveTarget("row") },
                    ["back"] = new[] { new MoveTarget("buttons", new LayoutWhen(HomeViewModel.HeroFeed, null, at)), new MoveTarget("row") },
                },
                Regions = LayoutResolver.RegionsOf(root, LayoutCatalog.Surfaces[Surface]),
            };
        }

        /// <summary>The named moves of Scarlett Default's Home by region ID, as its layout writes them, for the last resort.</summary>
        private static Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>>> Moves(string at)
        {
            MoveTarget To(string id) => new(id);
            MoveTarget OnGame(string id) => new(id, new LayoutWhen(HomeViewModel.OnGameFeed, null, at));
            IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Named(params (string Move, MoveTarget[] To)[] moves)
            {
                var named = new Dictionary<string, IReadOnlyList<MoveTarget>>(StringComparer.Ordinal);
                foreach (var (move, to) in moves) named[move] = to;
                return named;
            }
            return new(StringComparer.Ordinal)
            {
                ["dock"] = Named(("left", new[] { To("buttons") }), ("down", new[] { To("row") }), ("back", new[] { To("row") })),
                ["buttons"] = Named(("down", new[] { To("strip"), To("row") }), ("right", new[] { To("dock") }), ("back", new[] { To("row") })),
                ["strip"] = Named(("up", new[] { OnGame("buttons") }), ("down", new[] { To("row") }), ("back", new[] { To("row") })),
                ["row"] = Named(("up", new[] { To("strip"), OnGame("buttons") })),
            };
        }
    }
}
