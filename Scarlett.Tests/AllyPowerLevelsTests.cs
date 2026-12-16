using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Each Ally's Silent / Performance / Turbo: the original Ally (Z1 and Z1 Extreme, both RC71L) has ASUS's 10 / 15 / 25 W
    /// rather than the Ally X's 13 / 17 / 25 W (Naoya's report), and profiles saved on the old values follow the new ones
    /// unless they were set by hand (Manual).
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
            Assert.True(Original.HasOwnLevels);
        }

        [Theory]
        [InlineData("ROG Ally X RC72LA_RC72LA_000123206", "RC72LA")]
        [InlineData("ROG Xbox Ally X RC73XA_RC73XA", "RC73XA")]
        [InlineData("ROG Xbox Ally RC73YA_RC73YA", "RC73YA")]
        [InlineData("ROG XBOX Ally X RC74XA RC74XA", "RC74XA")]
        public void TheOtherAllysKeepScarlettsFixedLevels(string product, string board)
        {
            var model = Model(product, board);
            Assert.Equal(Fixed, Own(model));
            Assert.False(model.HasOwnLevels);
        }

        [Fact]
        public void ANewerAllyKeepsTheFixedLevels() =>
            Assert.False(AllyModel.MatchUnrecognized(Asustek, Asustek, "ROG Ally RC79ZA", "RC79ZA")!.HasOwnLevels);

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
