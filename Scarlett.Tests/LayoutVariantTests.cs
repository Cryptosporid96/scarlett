using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Which variant of a layout a device gets (docs/layout-renderer.md, section 1): <c>tv</c> on a living-room PC when the
    /// layout has one, otherwise <c>default</c>, asked in one place for every surface, a layout inherited from Scarlett
    /// Default too. Scarlett Default has no <c>tv</c> variant, so a living-room PC is arranged exactly as a handheld; the
    /// development theme's frame has one.
    /// </summary>
    public sealed class LayoutVariantTests
    {
        private const string DevId = "scarlett.dev.list-home";

        private static IPackageFiles? Find(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(Path.Combine(Path.GetDirectoryName(LayoutCatalogTests.DefaultPackageFolder())!, DevId)),
            _ => null,
        };

        private static ThemeLoadResult Load(string id, LayoutDevice device)
        {
            var loaded = ThemeLoader.LoadAndValidate(Find(id)!, Find) with { Device = device };
            Assert.Empty(loaded.Problems.Select(p => p.ToString()));
            return loaded;
        }

        private static LayoutFile Layout(bool tv) => new("layouts/home.json", "home", tv
            ? new Dictionary<string, LayoutNode> { ["default"] = new("layer", "f", "$"), ["tv"] = new("layer", "f", "$") }
            : new Dictionary<string, LayoutNode> { ["default"] = new("layer", "f", "$") });

        [Theory]
        [InlineData(false, false, "default")]
        [InlineData(false, true, "default")]
        [InlineData(true, false, "default")]
        [InlineData(true, true, "tv")]
        public void ALivingRoomPcGetsTheTvVariantWhenThereIsOne(bool livingRoom, bool hasTv, string expected) =>
            Assert.Equal(expected, SurfaceLayout.VariantFor(Layout(hasTv), livingRoom ? LayoutDevice.LivingRoom : LayoutDevice.Handheld));

        [Fact]
        public void ALoadIsForAHandheldUnlessTheShellSaysOtherwise() =>
            Assert.Equal(LayoutDevice.Handheld, ThemeLoader.LoadAndValidate(Find(ThemeLoader.DefaultId)!, Find).Device);

        /// <summary>Every surface Scarlett Default lays out, by how its screen resolves it and its last resort.</summary>
        private static readonly Dictionary<string, (Func<ThemeLoadResult, LayoutPlan?> Resolve, Func<LayoutPlan> LastResort)> Screens = new (string Surface, Func<ThemeLoadResult, LayoutPlan?> Resolve, Func<LayoutPlan> LastResort)[]
        {
            ("shell", l => ShellLayout.Resolve(l).Plan, ShellLayout.LastResort),
            ("home", l => HomeLayout.Resolve(l).Plan, HomeLayout.LastResort),
            ("library", l => LibraryLayout.Resolve(l).Plan, LibraryLayout.LastResort),
            ("friends", l => FriendsLayout.Resolve(l).Plan, FriendsLayout.LastResort),
            ("store", l => StoreLayout.Resolve(l).Plan, StoreLayout.LastResort),
            ("game-pass", l => GamePassLayout.Resolve(l).Plan, GamePassLayout.LastResort),
            ("game-page", l => GamePageLayout.Resolve(l).Plan, GamePageLayout.LastResort),
            ("media-viewer", l => MediaViewerLayout.Resolve(l).Plan, MediaViewerLayout.LastResort),
            ("launch", l => LaunchLayout.Resolve(l).Plan, LaunchLayout.LastResort),
            ("settings", l => SettingsLayout.Resolve(l).Plan, SettingsLayout.LastResort),
            ("panel", l => PanelLayout.Resolve(l).Plan, PanelLayout.LastResort),
            ("game-menu", l => GameMenuLayout.Resolve(l).Plan, GameMenuLayout.LastResort),
            ("quick-access", l => QuickAccessLayout.Resolve(l).Plan, QuickAccessLayout.LastResort),
        }.ToDictionary(s => s.Surface, s => (s.Resolve, s.LastResort));

        public static IEnumerable<object[]> Surfaces() => Screens.Keys.Select(s => new object[] { s });

        private static string[] Shape(LayoutPlan plan) =>
            plan.Root.DescendantsAndSelf().Select(n => $"{n.Type} {n.Name} {n.Id} {n.Placement}").ToArray();

        [Theory]
        [MemberData(nameof(Surfaces))]
        public void ScarlettDefaultArrangesALivingRoomPcExactlyAsAHandheld(string surface)
        {
            var (resolve, lastResort) = Screens[surface];
            // No Scarlett Default layout has a tv variant: a living-room PC differs only in behaviour and tokens.
            Assert.False(Load(ThemeLoader.DefaultId, LayoutDevice.Handheld).Theme!.Layouts[surface].Variants.ContainsKey(LayoutFile.TvVariant));
            var handheld = resolve(Load(ThemeLoader.DefaultId, LayoutDevice.Handheld))!;
            var livingRoom = resolve(Load(ThemeLoader.DefaultId, LayoutDevice.LivingRoom))!;
            Assert.Equal(LayoutFile.DefaultVariant, livingRoom.Variant);
            Assert.Equal(handheld.File, livingRoom.File);
            Assert.Equal(Shape(handheld), Shape(livingRoom));
            Assert.Equal(handheld.Regions.Select(r => r.Id), livingRoom.Regions.Select(r => r.Id));
            // The last resort, used on either device when the layout can't be, is the default arrangement.
            Assert.Equal(LayoutFile.DefaultVariant, lastResort().Variant);
        }

        [Fact]
        public void TheDevelopmentFrameHasATvVariantForALivingRoomPc()
        {
            var handheld = ShellLayout.Resolve(Load(DevId, LayoutDevice.Handheld));
            var livingRoom = ShellLayout.Resolve(Load(DevId, LayoutDevice.LivingRoom));
            Assert.Empty(livingRoom.Problems.Select(p => p.ToString()));
            Assert.Equal(LayoutFile.DefaultVariant, handheld.Plan!.Variant);
            Assert.Equal(LayoutFile.TvVariant, livingRoom.Plan!.Variant);
            Assert.Equal(88.0, handheld.Plan.Find("header")!.Placement.Height);
            Assert.Equal(96.0, livingRoom.Plan.Find("header")!.Placement.Height);
            // Both variants place the whole frame and name the same regions.
            Assert.Equal(handheld.Plan.Regions.Select(r => r.Id), livingRoom.Plan.Regions.Select(r => r.Id));
        }

        [Fact]
        public void ALayoutWithoutATvVariantGivesALivingRoomPcItsDefault()
        {
            // The development theme's Home and Store have no tv variant; its Friends is Scarlett Default's, inherited, asked
            // the same way.
            var home = HomeLayout.ResolveTheme(Load(DevId, LayoutDevice.LivingRoom));
            Assert.Equal(LayoutFile.DefaultVariant, home.Plan!.Variant);
            Assert.Equal("layouts/home.json", home.Plan.File);
            var store = StoreLayout.Resolve(Load(DevId, LayoutDevice.LivingRoom));
            Assert.Equal(LayoutFile.DefaultVariant, store.Plan!.Variant);
            Assert.Equal("layouts/store.json", store.Plan.File);
            var friends = FriendsLayout.Resolve(Load(DevId, LayoutDevice.LivingRoom));
            Assert.Equal(LayoutFile.DefaultVariant, friends.Plan!.Variant);
            Assert.Equal("scarlett.default/layouts/friends.json", friends.Plan.File);
        }

        [Fact]
        public void BothVariantsAreValidated()
        {
            var layout = LayoutParser.ParseLayout("layouts/library.json", """
                { "surface": "library", "variants": {
                  "default": { "type": "grid" },
                  "tv": { "type": "gird" } } }
                """, new List<LayoutProblem>());
            var problems = LayoutValidator.ValidateLayout(layout!, Array.Empty<string>());
            Assert.Contains(problems, p => p.IsError && p.Path.StartsWith("$.variants.tv", StringComparison.Ordinal));
            Assert.DoesNotContain(problems, p => p.IsError && p.Path.StartsWith("$.variants.default", StringComparison.Ordinal));
        }
    }
}
