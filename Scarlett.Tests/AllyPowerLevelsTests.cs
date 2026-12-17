using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Each Ally's Silent / Performance / Turbo, editable on every Ally: the original Ally (Z1 and Z1 Extreme, both RC71L)
    /// has ASUS's 10 / 15 / 25 W rather than the Ally X's 13 / 17 / 25 W (Naoya's report), and profiles saved on the old
    /// values follow the new ones unless they were set by hand (Manual); on the other Allys nothing moves.
    /// </summary>
    public sealed class AllyPowerLevelsTests
    {
        private const string Asustek = "ASUSTeK COMPUTER INC.";
        private static readonly int[] Fixed = { 13, 17, 25 };

        private static AllyModel Model(string product, string board) => AllyModel.Match(Asustek, Asustek, product, board)!;
        private static AllyModel Original => Model("ROG Ally RC71L_RC71L", "RC71L");
        private static int[] Own(AllyModel m) => new[] { m.SilentWatts, m.PerformanceWatts, m.TurboWatts };

        [Fact]
        public void TheOriginalAllyHasAsusOwn10_15_25()
        {
            Assert.Equal(new[] { 10, 15, 25 }, Own(Original));
            Assert.Equal(new[] { ("Silent", 10), ("Performance", 15), ("Turbo", 25) }, Original.Presets);
        }

        // Every other Ally's preset: the Ally X's 13 / 17 / 25 W, inside the model's range (the Xbox Ally's Turbo at its 20 W).
        [Theory]
        [InlineData("ROG Ally X RC72LA_RC72LA_000123206", "RC72LA", 25)]
        [InlineData("ROG Xbox Ally X RC73XA_RC73XA", "RC73XA", 25)]
        [InlineData("ROG Xbox Ally RC73YA_RC73YA", "RC73YA", 20)]
        [InlineData("ROG XBOX Ally X RC74XA RC74XA", "RC74XA", 25)]
        public void TheOtherAllysPresetIsTheAllyXs(string product, string board, int turbo)
        {
            var model = Model(product, board);
            Assert.Equal(Fixed, Own(model));
            Assert.Equal(new[] { 13, 17, turbo }, PowerLevelRules.Watts(Own(model), null, model.MinWatts, model.MaxWatts));
        }

        [Fact]
        public void ANewerAllyHasTheAllyXsPresetInsideItsSafeRange()
        {
            var newer = AllyModel.MatchUnrecognized(Asustek, Asustek, "ROG Ally RC79ZA", "RC79ZA")!;
            Assert.Equal(new[] { 13, 17, 20 }, PowerLevelRules.Watts(Own(newer), null, newer.MinWatts, newer.MaxWatts));
        }

        [Theory]
        [InlineData("ROG Ally X RC72LA_RC72LA_000123206", "RC72LA", 13, 13)]
        [InlineData("ROG Ally X RC72LA_RC72LA_000123206", "RC72LA", 17, 17)]
        [InlineData("ROG Xbox Ally X RC73XA_RC73XA", "RC73XA", 25, 25)]
        [InlineData("ROG Xbox Ally RC73YA_RC73YA", "RC73YA", 25, 20)] // was written as 20 W already (the model's maximum)
        public void OnTheOtherAllysASavedLevelKeepsItsWatts(string product, string board, int saved, int runs)
        {
            var model = Model(product, board);
            var level = PowerLevelRules.KeptLevel(saved, manual: false, Fixed)!;
            Assert.Equal(runs, PowerLevelRules.Watts(Own(model), null, model.MinWatts, model.MaxWatts)[PowerLevelRules.IndexOf(level)]);
        }

        [Fact]
        public void ALevelSetApartOnTheAllyXStaysBetweenItsNeighbours()
        {
            var allyX = Model("ROG Ally X RC72LA_RC72LA_000123206", "RC72LA");
            var set = PowerLevelRules.WithLevel(null, "perf", 20, Fixed);
            var watts = PowerLevelRules.Watts(Fixed, set, allyX.MinWatts, allyX.MaxWatts);
            Assert.Equal(new[] { 13, 20, 25 }, watts);
            Assert.True(PowerLevelRules.Changed(Fixed, set, allyX.MinWatts, allyX.MaxWatts));
            Assert.Equal((21, 35), PowerLevelRules.Range("turbo", watts, allyX.MinWatts, allyX.MaxWatts));
        }

        [Fact]
        public void TheLevelsFollowTheOriginalAllysValuesUntilOneIsSetApart()
        {
            var own = Own(Original);
            Assert.Equal(new[] { 10, 15, 25 }, PowerLevelRules.Watts(own, null, Original.MinWatts, Original.MaxWatts));
            Assert.False(PowerLevelRules.Changed(own, null, Original.MinWatts, Original.MaxWatts));

            var set = PowerLevelRules.WithLevel(null, "silent", 12, own);
            Assert.Equal(new[] { 12, 15, 25 }, PowerLevelRules.Watts(own, set, Original.MinWatts, Original.MaxWatts));
            Assert.True(PowerLevelRules.Changed(own, set, Original.MinWatts, Original.MaxWatts));

            // Back at ASUS's value: no longer set apart.
            Assert.Empty(PowerLevelRules.WithLevel(set, "silent", 10, own));
        }

        [Fact]
        public void ALevelStaysInsideTheOriginalAllysRangeAndBetweenItsNeighbours()
        {
            var watts = PowerLevelRules.Watts(Own(Original), null, Original.MinWatts, Original.MaxWatts);
            Assert.Equal((7, 14), PowerLevelRules.Range("silent", watts, Original.MinWatts, Original.MaxWatts));
            Assert.Equal((11, 24), PowerLevelRules.Range("perf", watts, Original.MinWatts, Original.MaxWatts));
            Assert.Equal((16, 30), PowerLevelRules.Range("turbo", watts, Original.MinWatts, Original.MaxWatts));
        }

        [Theory]
        [InlineData(13, false, "silent")]  // the old Silent: now 10 W
        [InlineData(17, false, "perf")]    // the old Performance: now 15 W
        [InlineData(25, false, "turbo")]
        [InlineData(13, true, null)]       // 13 W chosen in Manual stays 13 W
        [InlineData(14, false, null)]      // watts that were no level's stay as they are
        [InlineData(0, false, null)]       // Windows / not set
        public void SavedProfilesKeepTheirLevelUnlessManual(int watts, bool manual, string? kept) =>
            Assert.Equal(kept, PowerLevelRules.KeptLevel(watts, manual, Fixed));

        [Fact]
        public void AProfileOnTheOldSilentRunsAtTheOriginalAllysSilent()
        {
            var level = PowerLevelRules.KeptLevel(13, manual: false, Fixed)!;
            var watts = PowerLevelRules.Watts(Own(Original), new Dictionary<string, int>(), Original.MinWatts, Original.MaxWatts);
            Assert.Equal(10, watts[PowerLevelRules.IndexOf(level)]);
        }
    }
}
