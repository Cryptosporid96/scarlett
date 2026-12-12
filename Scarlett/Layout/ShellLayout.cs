using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What the shell's code needs of its layout, free of XAML: the frame's parts and smart primitives by name, the check
    /// a plan must pass before the frame is drawn from it, and the last-resort arrangement used when it can't be.
    /// </summary>
    internal static class ShellLayout
    {
        public const string Surface = "shell";

        public const string Backdrop = "shell.backdrop", Content = "shell.content", Profile = "shell.profile", Downloads = "shell.downloads",
            Settings = "shell.settings", Power = "shell.power";

        /// <summary>The shell's own elements that its layout places as smart primitives, by node type.</summary>
        public const string Tabs = "tabStrip", Status = "statusArea", Clock = "clock", Hints = "hints";

        /// <summary>
        /// The key the shell hands its blades under (<c>SurfaceBinding.Smart</c>): the element a tabStrip with
        /// <c>style: blades</c> is drawn with, in place of the one under <see cref="Tabs"/>.
        /// </summary>
        public const string Blades = "tabStrip.blades";

        /// <summary>The open tab's panel, a container the shell moves beside a blades tab strip.</summary>
        public const string TabPanel = "tabPanel";

        /// <summary>The parts a shell layout places, back to front as today's frame stacks them.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Backdrop, Content, Profile, Downloads, Settings, Power };

        /// <summary>The smart primitives a shell layout places, each the shell's own element.</summary>
        public static readonly IReadOnlyList<string> Smart = new[] { Tabs, Status, Clock, Hints };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves the
        /// shell's variant for the load's device, then checks it places the whole frame. A package with no <c>shell.json</c> inherits
        /// its base's, so every chain ends at Scarlett Default's. The plan is null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated.</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// Whether a theme's frame is Scarlett Default's: the theme is Scarlett Default, or no package in its chain before
        /// Scarlett Default has a <c>shell.json</c>, so it inherits Scarlett Default's.
        /// </summary>
        public static bool IsScarlettDefaults(LoadedTheme theme) =>
            theme.Id == ThemeLoader.DefaultId
            || !theme.Layouts.TryGetValue(Surface, out var layout)
            || layout.File.StartsWith(ThemeLoader.DefaultId + "/", StringComparison.Ordinal);

        /// <summary>
        /// What the shell's code needs beyond what the validator checks: every part and smart primitive of the frame
        /// placed exactly once, since one left out would leave that piece off the screen; at most one tab panel, since the
        /// shell moves one; and, as a warning, a tab panel beside a blades tab strip, without which the blades cover the
        /// edges of the open tab. Parts and smart primitives may be inside the tab panel.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Smart, "The shell's", problems);
            int panels = 0;
            foreach (var node in plan.Root.DescendantsAndSelf())
                if (node.Type == TabPanel && ++panels == 2)
                    problems.Add(LayoutProblem.Error(plan.File, node.Path,
                        "The shell's layout has a second \"tabPanel\". The open tab has one panel, so place it once."));
            if (panels == 0 && HasBlades(plan))
                problems.Add(LayoutProblem.Warning(plan.File, $"$.variants.{plan.Variant}",
                    "The tab strip is drawn as blades, but there's no \"tabPanel\" for the open tab, so the blades cover its edges. Put \"shell.content\" in a \"tabPanel\"."));
        }

        /// <summary>The frame's tab order (its tabStrip's <c>order</c>), or null when it keeps Scarlett's.</summary>
        public static IReadOnlyList<string>? TabOrder(LayoutPlan? plan)
        {
            if (plan == null) return null;
            foreach (var node in plan.Root.DescendantsAndSelf())
                if (node.Type == Tabs) return node.TabOrder;
            return null;
        }

        /// <summary>Whether the frame draws the tabs as blades (a tabStrip with <c>style: blades</c>).</summary>
        public static bool HasBlades(LayoutPlan plan)
        {
            foreach (var node in plan.Root.DescendantsAndSelf())
                if (node.Type == Tabs && node.Blades) return true;
            return false;
        }

        /// <summary>How many times each of the frame's parts and smart primitives is placed in a plan, by name or node type.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Smart);

        /// <summary>
        /// The frame as Scarlett Default's layout arranges it, written in code for when that layout can't be used, so the
        /// shell looks and works as it does with it: the backdrop and the content filling the screen; the header 72 high
        /// at the top with 40 of padding at each side, holding the profile at the left, the tab strip in the middle and
        /// the right-hand group (14 apart, the clock 6 in from the settings button) at the right, each centred down it;
        /// and the hints 48 high at the bottom right with 40 of padding at each side. Its regions (the content and the
        /// header's three buttons), their moves and the start are the layout's too. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            const string at = At;
            var centreDown = new PlanPlacement { AlignY = PlanAlignY.Center };
            var root = new PlanNode("layer", at)
            {
                Children = new[]
                {
                    Part(Backdrop),
                    Region(Part(Content), "content", ("up", "power")),
                    new PlanNode("layer", at)
                    {
                        Id = "header",
                        Placement = new PlanPlacement { AlignY = PlanAlignY.Top, Height = 72 },
                        Padding = new PlanThickness(40, 0, 40, 0),
                        Children = new[]
                        {
                            Part(Profile, new PlanPlacement { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Center }),
                            Supplied(Tabs, new PlanPlacement { AlignX = PlanAlignX.Center, AlignY = PlanAlignY.Center }),
                            new PlanNode("stack", at)
                            {
                                Id = "status",
                                Orientation = PlanOrientation.Horizontal,
                                Spacing = 14,
                                Placement = new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Center },
                                Children = new[]
                                {
                                    Region(Part(Downloads), "downloads", ("right", "settings"), ("down", "content"), ("back", "content")),
                                    Supplied(Status, centreDown),
                                    Supplied(Clock, centreDown with { Margin = new PlanThickness(0, 0, 6, 0) }),
                                    Region(Part(Settings), "settings", ("left", "downloads"), ("right", "power"), ("down", "content"), ("back", "content")),
                                    Region(Part(Power), "power", ("left", "settings"), ("down", "content"), ("back", "content")),
                                },
                            },
                        },
                    },
                    new PlanNode(Hints, at)
                    {
                        Placement = new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Bottom, Height = 48 },
                        Padding = new PlanThickness(40, 0, 40, 0),
                    },
                },
            };
            return Plan(Surface, root, "content");
        }
    }
}
