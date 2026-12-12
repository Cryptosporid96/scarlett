using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's loading screen layout to today's: the stage, the bar, the prompt and the hint in a column 12
    /// apart, as GpLaunch stacked them in ShellPage.xaml, the prompt 8 further down; one region, the prompt, carrying every
    /// Required action; no problems; and the last resort the same.
    /// </summary>
    public sealed class LaunchLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultLaunch()
        {
            var result = LaunchLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        [Fact]
        public void TheLoadingScreenIsArrangedAsTodaysXamlWas()
        {
            var plan = DefaultLaunch();
            Assert.Equal("layouts/launch.json", plan.File);
            var root = plan.Root;
            // A column inside GpLaunch (which the game page's layout places), 12 apart, as GpLaunch's own stack was.
            Assert.Equal("stack", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Null(root.Orientation);
            Assert.Equal(12.0, root.Spacing);
            Assert.Equal(new[] { LaunchLayout.Stage, LaunchLayout.Progress, LaunchLayout.Prompt, LaunchLayout.Hint }, root.Children.Select(c => c.Name));
            Assert.All(root.Children, c => Assert.Equal("part", c.Type));
            Assert.Equal(new PlanPlacement { Margin = new PlanThickness(0, 8, 0, 0) }, root.Children[2].Placement);
            Assert.All(new[] { 0, 1, 3 }, i => Assert.Equal(PlanPlacement.None, root.Children[i].Placement));
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.When == null && n.Padding == null));
        }

        [Fact]
        public void ThePromptIsTheOneRegionAndCarriesEveryRequiredAction()
        {
            var plan = DefaultLaunch();
            Assert.Equal(LaunchLayout.PromptRegion, plan.FocusStart);
            var region = Assert.Single(plan.Regions);
            Assert.Equal((LaunchLayout.PromptRegion, LaunchLayout.Prompt), (region.Id, region.Name));
            Assert.Empty(region.Moves);
            var required = LayoutCatalog.Surfaces[LaunchLayout.Surface].Actions.Where(a => a.Required).Select(a => a.Id);
            Assert.Equal(required.OrderBy(a => a, StringComparer.Ordinal), region.Carries.OrderBy(a => a, StringComparer.Ordinal));
        }

        [Fact]
        public void TheLastResortIsTheLayoutAndBothPlaceEachPartOnce()
        {
            var lastResort = LaunchLayout.LastResort();
            GamePageLayoutTests.AssertSamePlan(DefaultLaunch(), lastResort);
            var problems = new List<LayoutProblem>();
            LaunchLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
            foreach (var plan in new[] { DefaultLaunch(), lastResort })
                Assert.All(LaunchLayout.Placed(plan), kv => Assert.Equal(1, kv.Value));
        }

        [Fact]
        public void APlanWithoutThePromptOrStartingElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/launch.json", "launch", "default", new PlanNode("stack", at)
            {
                Children = new[] { new PlanNode("part", at + ".children[0]") { Name = LaunchLayout.Stage } },
            }) { FocusStart = "stage" };
            var problems = new List<LayoutProblem>();
            LaunchLayout.Check(plan, problems);
            Assert.All(problems, p => Assert.True(p.IsError));
            // The bar, the prompt and the hint left out, and the start.
            Assert.Equal(4, problems.Count);
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsLoadingScreen()
        {
            var result = LaunchLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/launch.json", result.Plan!.File);
        }

        [Fact]
        public void TheCatalogKnowsTheLoadingScreensParts()
        {
            var launch = LayoutCatalog.Surfaces[LaunchLayout.Surface];
            Assert.Equal(LaunchLayout.Parts.OrderBy(p => p, StringComparer.Ordinal), launch.Parts.Keys.OrderBy(p => p, StringComparer.Ordinal));
            Assert.Equal(new[] { LaunchLayout.Prompt }, launch.Parts.Values.Where(p => p.TakesCursor).Select(p => p.Name));
        }

        [Fact]
        public void APackageIsReadOnceForThePageItsViewerAndItsLoadingScreen()
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(loaded.Problems);
            Assert.Equal("layouts/game-page.json", GamePageLayout.Resolve(loaded).Plan!.File);
            Assert.Equal("layouts/media-viewer.json", MediaViewerLayout.Resolve(loaded).Plan!.File);
            Assert.Equal("layouts/launch.json", LaunchLayout.Resolve(loaded).Plan!.File);
        }
    }
}
