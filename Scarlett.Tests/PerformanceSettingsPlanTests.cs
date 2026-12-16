using Scarlett.Surfaces;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Settings → Performance (PerformanceSettingsPlan): the Game presets section's lines, its tags, and the normal power's steps.</summary>
    public class PerformanceSettingsPlanTests
    {
        private static PresetListLine[] Kinds(IReadOnlyList<PerformanceSettingsPlan.Line> lines) => lines.Select(l => l.Kind).ToArray();

        // ── The Game presets section ────────────────────────────────

        [Fact]
        public void NoPresets_HeadingTheExplanationAndTheMakeLine()
        {
            var lines = PerformanceSettingsPlan.PresetLines(inForceHere: true, new List<(string, bool)>());
            Assert.Equal(new[] { PresetListLine.Heading, PresetListLine.Empty, PresetListLine.Make }, Kinds(lines));
            Assert.Equal(0, lines[0].Count);
        }

        [Fact]
        public void SomePresets_OneLinePerGameInTheOrderGiven_OnAndOffKept_ThenTheMakeLine()
        {
            var lines = PerformanceSettingsPlan.PresetLines(true, new List<(string, bool)> { ("steam:1", true), ("steam:2", false), ("xbox:3", true) });
            Assert.Equal(new[] { PresetListLine.Heading, PresetListLine.Game, PresetListLine.Game, PresetListLine.Game, PresetListLine.Make }, Kinds(lines));
            Assert.Equal(3, lines[0].Count);
            Assert.Equal(new[] { "steam:1", "steam:2", "xbox:3" }, lines.Where(l => l.Kind == PresetListLine.Game).Select(l => l.Key));
            Assert.Equal(new[] { true, false, true }, lines.Where(l => l.Kind == PresetListLine.Game).Select(l => l.On));
            Assert.DoesNotContain(lines, l => l.Kind == PresetListLine.Empty);
        }

        [Fact]
        public void NotInForceHere_SaysSoInPlaceOfTheList_AndCountsWhatIsKept()
        {
            var lines = PerformanceSettingsPlan.PresetLines(inForceHere: false, new List<(string, bool)> { ("steam:1", true), ("steam:2", false) });
            Assert.Equal(new[] { PresetListLine.Heading, PresetListLine.NotInForce }, Kinds(lines));
            Assert.Equal(2, lines[0].Count);
            Assert.Equal(2, lines[1].Count);
        }

        [Fact]
        public void NotInForceHere_WithNoPresets_StillSaysSo()
        {
            var lines = PerformanceSettingsPlan.PresetLines(false, new List<(string, bool)>());
            Assert.Equal(new[] { PresetListLine.Heading, PresetListLine.NotInForce }, Kinds(lines));
        }

        [Fact]
        public void Tags_OnOrOffKept()
        {
            Assert.Equal("GamePresetTagOn", PerformanceSettingsPlan.TagKey(true));
            Assert.Equal("GamePresetTagOffKept", PerformanceSettingsPlan.TagKey(false));
        }

        [Fact]
        public void Shape_ChangesWithTheGamesAndWhetherPresetsAreInForce()
        {
            string some = PerformanceSettingsPlan.Shape(true, new[] { "a", "b" });
            Assert.Equal(some, PerformanceSettingsPlan.Shape(true, new[] { "a", "b" }));
            Assert.NotEqual(some, PerformanceSettingsPlan.Shape(true, new[] { "a" }));
            Assert.NotEqual(some, PerformanceSettingsPlan.Shape(true, new[] { "a", "c" }));
            Assert.NotEqual(some, PerformanceSettingsPlan.Shape(false, new[] { "a", "b" }));
            Assert.NotEqual(PerformanceSettingsPlan.Shape(true, System.Array.Empty<string>()), PerformanceSettingsPlan.Shape(false, System.Array.Empty<string>()));
        }

        // ── The normal power's steps ────────────────────────────────

        [Theory]
        [InlineData(60, 120, +1, 65)]
        [InlineData(60, 120, -1, 55)]
        [InlineData(62, 120, -1, 60)]   // back onto the 5 fps marks
        [InlineData(140, 144, +1, 144)] // the highest is a stop even off the marks
        public void DynamicTarget_StepsOfFive_InsideItsRange(int fps, int highest, int dir, int next) =>
            Assert.Equal(next, PerformanceSettingsPlan.StepTarget(fps, highest, dir));

        [Theory]
        [InlineData(30, 120, -1)]  // the lowest target
        [InlineData(120, 120, +1)] // the highest: the frame rate limit or the screen
        public void DynamicTarget_AtAnEnd_Nothing(int fps, int highest, int dir) =>
            Assert.Null(PerformanceSettingsPlan.StepTarget(fps, highest, dir));

        [Fact]
        public void BatteryLife_StepsOfFifteenMinutes_InsideWhatCanBeAskedFor()
        {
            Assert.Equal(135, PerformanceSettingsPlan.StepBatteryLeft(120, 60, 300, +1));
            Assert.Equal(105, PerformanceSettingsPlan.StepBatteryLeft(120, 60, 300, -1));
            // A time left between marks goes to the next mark.
            Assert.Equal(120, PerformanceSettingsPlan.StepBatteryLeft(128, 60, 300, -1));
            Assert.Equal(135, PerformanceSettingsPlan.StepBatteryLeft(128, 60, 300, +1));
        }

        [Fact]
        public void BatteryLife_AtAnEndOrWithoutABatteryReading_Nothing()
        {
            Assert.Null(PerformanceSettingsPlan.StepBatteryLeft(300, 60, 300, +1));
            Assert.Null(PerformanceSettingsPlan.StepBatteryLeft(60, 60, 300, -1));
            Assert.Null(PerformanceSettingsPlan.StepBatteryLeft(120, null, null, +1));
        }

        [Fact]
        public void BatteryLife_PastTheLongest_ComesBackInside()
        {
            // The battery drained since the end time was set: the next step is inside what can be asked for now.
            Assert.Equal(300, PerformanceSettingsPlan.StepBatteryLeft(400, 60, 300, -1));
        }
    }
}
