using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's media viewer layout to today's viewer: the stage filling the screen and the hints where
    /// ShellPage.xaml put them, one region carrying the stepping through the media, no problems, and the last resort the same.
    /// </summary>
    public sealed class MediaViewerLayoutTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(LayoutCatalogTests.ListFixtureFolder()),
            _ => null,
        };

        private static LayoutPlan DefaultViewer()
        {
            var result = MediaViewerLayout.Build(Find(ThemeLoader.DefaultId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        [Fact]
        public void TheViewerIsArrangedAsTodaysXamlWas()
        {
            var plan = DefaultViewer();
            Assert.Equal("layouts/media-viewer.json", plan.File);
            var root = plan.Root;
            // MediaViewer itself: the stage (the picture and the trailer's host) filling it, the hints at the bottom right.
            Assert.Equal(("layer", PlanPlacement.None), (root.Type, root.Placement));
            Assert.Equal(2, root.Children.Count);
            Assert.Equal(("part", MediaViewerLayout.Stage, PlanPlacement.None), (root.Children[0].Type, root.Children[0].Name, root.Children[0].Placement));
            Assert.Equal("hints", root.Children[1].Type);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(40, 0, 40, 24) },
                root.Children[1].Placement);
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Orientation == null && n.Spacing == null && n.When == null && n.Padding == null));
        }

        [Fact]
        public void TheStageIsTheOneRegionAndStepsThroughTheMedia()
        {
            var plan = DefaultViewer();
            Assert.Equal(MediaViewerLayout.StageRegion, plan.FocusStart);
            var region = Assert.Single(plan.Regions);
            Assert.Equal((MediaViewerLayout.StageRegion, MediaViewerLayout.Stage), (region.Id, region.Name));
            Assert.Empty(region.Moves);
            Assert.Equal(new[] { "gamepage.media.next", "gamepage.media.previous" }, region.Carries.OrderBy(a => a, StringComparer.Ordinal));
        }

        [Fact]
        public void TheLastResortIsTheLayoutAndBothPlaceEachPieceOnce()
        {
            var lastResort = MediaViewerLayout.LastResort();
            GamePageLayoutTests.AssertSamePlan(DefaultViewer(), lastResort);
            var problems = new List<LayoutProblem>();
            MediaViewerLayout.Check(lastResort, problems);
            Assert.Empty(problems.Select(p => p.ToString()));
            foreach (var plan in new[] { DefaultViewer(), lastResort })
                Assert.All(MediaViewerLayout.Placed(plan), kv => Assert.Equal(1, kv.Value));
        }

        [Fact]
        public void APlanWithoutTheStageOrStartingElsewhereCantBeUsed()
        {
            var at = "$.variants.default";
            var plan = new LayoutPlan("layouts/media-viewer.json", "media-viewer", "default", new PlanNode("layer", at)
            {
                Children = new[] { new PlanNode("hints", at + ".children[0]") },
            });
            var problems = new List<LayoutProblem>();
            MediaViewerLayout.Check(plan, problems);
            Assert.Equal(2, problems.Count(p => p.IsError));
            Assert.Contains(problems, p => p.Message.Contains(MediaViewerLayout.Stage, StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Path == at + ".focus.start");
        }

        [Fact]
        public void TheDevelopmentThemeGetsScarlettDefaultsViewer()
        {
            var result = MediaViewerLayout.Build(Find(DevId)!, Find);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.Equal("scarlett.default/layouts/media-viewer.json", result.Plan!.File);
        }

        [Fact]
        public void TheCatalogKnowsTheStage()
        {
            var viewer = LayoutCatalog.Surfaces[MediaViewerLayout.Surface];
            var stage = Assert.Single(viewer.Parts.Values);
            Assert.Equal(MediaViewerLayout.Stage, stage.Name);
            Assert.True(stage.TakesCursor);
            Assert.Equal(new[] { "gamepage.media.next", "gamepage.media.previous" }, stage.Carries.OrderBy(a => a, StringComparer.Ordinal));
        }
    }
}
