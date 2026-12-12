using Scarlett.Services.Devices;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>A Legion Go's power levels: the presets and a level set apart (every level runs in Custom at its watts).</summary>
    public sealed class LegionPowerLevelRulesTests
    {
        // The Go 2's capability table (read on a Go 2, 2026-12-11) and the range Scarlett writes there.
        private static readonly int[] Go2 = { 7, 15, 20 };
        private const int Min = 7, Max = 30;

        private static Dictionary<string, int> Set(string level, int watts) => new() { [level] = watts };

        [Fact]
        public void LenovosPresetIsTheDefaultAndFollowsTheFirmware()
        {
            Assert.Equal(LegionPowerLevelRules.Lenovo, LegionPowerLevelRules.PresetOf(null));
            Assert.Equal(LegionPowerLevelRules.Lenovo, LegionPowerLevelRules.PresetOf("something else"));
            Assert.Equal(LegionPowerLevelRules.Asus, LegionPowerLevelRules.PresetOf("asus"));
            Assert.Equal(new[] { 8, 15, 25 }, LegionPowerLevelRules.PresetWatts("lenovo", new[] { 8, 15, 25 }));
            Assert.Equal(new[] { 13, 17, 25 }, LegionPowerLevelRules.PresetWatts("asus", Go2));
        }

        [Fact]
        public void UnreadOrFallingFirmwareValuesFallBackToTheGo2s()
        {
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(null));
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(new[] { 15, 7, 20 }));
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(new[] { 0, 15, 20 }));
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(new[] { 7, 15 }));
        }

        [Fact]
        public void ALevelSetApartChangesThePresetAndBackAtItsValueItDoesNot()
        {
            var set = LegionPowerLevelRules.WithLevel(null, "silent", 9, "lenovo", Go2);
            Assert.Equal(new[] { 9, 15, 20 }, LegionPowerLevelRules.Watts("lenovo", set, Go2, Min, Max));
            Assert.True(LegionPowerLevelRules.Changed("lenovo", set, Go2, Min, Max));

            set = LegionPowerLevelRules.WithLevel(set, "silent", 7, "lenovo", Go2);
            Assert.Empty(set);
            Assert.False(LegionPowerLevelRules.Changed("lenovo", set, Go2, Min, Max));

            // ASUS's own values are the ones it is compared with.
            Assert.Empty(LegionPowerLevelRules.WithLevel(null, "turbo", 25, "asus", Go2));
            Assert.False(LegionPowerLevelRules.Changed("asus", null, Go2, Min, Max));
        }

        [Fact]
        public void LevelsStayInTheDevicesRangeAndBetweenTheirNeighbours()
        {
            int[] watts = { 7, 15, 20 };
            Assert.Equal((7, 14), LegionPowerLevelRules.Range("silent", watts, Min, Max));
            Assert.Equal((8, 19), LegionPowerLevelRules.Range("perf", watts, Min, Max));
            Assert.Equal((16, 30), LegionPowerLevelRules.Range("turbo", watts, Min, Max));
            // Neighbours a watt apart: the level stays put.
            Assert.Equal((15, 15), LegionPowerLevelRules.Range("perf", new[] { 14, 15, 16 }, Min, Max));
            // A saved value outside the range is brought inside it.
            Assert.Equal(new[] { 7, 15, 30 }, LegionPowerLevelRules.Watts("lenovo", Set("turbo", 40), Go2, Min, Max));
        }
    }
}
