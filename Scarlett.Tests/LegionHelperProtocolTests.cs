using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What Scarlett and its Legion helper say to each other, and the fan curves it may write.</summary>
    public sealed class LegionHelperProtocolTests
    {
        private static readonly int[] GoSFloor = { 25, 27, 32, 36, 41, 45, 51, 55, 59, 64 };

        [Theory]
        [InlineData(null, null)]
        [InlineData("$request = 'C:\\x'", 1)] // 0.2.4's one-shot helper has no marker
        [InlineData("# Scarlett Legion helper, protocol 2", 2)]
        [InlineData("\uFEFF# Scarlett Legion helper, protocol 3", 3)]
        [InlineData("# Scarlett Legion helper, protocol 4", 4)]
        [InlineData("# Scarlett Legion helper, protocol 5", 5)]
        [InlineData("# Scarlett Legion helper, protocol x", 0)]
        public void TellsTheHelpersApartByTheirFirstLine(string? line, int? version) =>
            Assert.Equal(version, LegionHelperProtocol.VersionOf(line));

        [Fact]
        public void ReadsTheGreeting()
        {
            Assert.Equal(2, LegionHelperProtocol.GreetingVersion("hello scarlett-legion-helper 2"));
            Assert.Null(LegionHelperProtocol.GreetingVersion("hello someone-else 2"));
            Assert.Null(LegionHelperProtocol.GreetingVersion(null));
        }

        [Fact]
        public void MatchesAnswersToRequests()
        {
            Assert.Equal("17 state", LegionHelperProtocol.Request(17, "state"));
            Assert.Equal((17, "ok state mode 255"), LegionHelperProtocol.ParseReply("17 ok state mode 255"));
            Assert.Null(LegionHelperProtocol.ParseReply("event mode 3"));
            Assert.Null(LegionHelperProtocol.ParseReply("nonsense"));
        }

        [Fact]
        public void ReadsEvents()
        {
            Assert.Equal(("mode", (uint?)3), LegionHelperProtocol.ParseEvent("event mode 3"));
            Assert.Equal(("resume", (uint?)null), LegionHelperProtocol.ParseEvent("event resume"));
            Assert.Null(LegionHelperProtocol.ParseEvent("event mode x"));
            Assert.Null(LegionHelperProtocol.ParseEvent("17 ok state"));
        }

        [Fact]
        public void ReadsValuesOfAnAnswer()
        {
            var values = LegionHelperProtocol.Values("ok state mode 255 spl 15 sppt 15 fppt 15 full -");
            Assert.Equal(255u, LegionHelperProtocol.Number(values, "mode"));
            Assert.Equal(15u, LegionHelperProtocol.Number(values, "fppt"));
            Assert.Null(LegionHelperProtocol.Number(values, "full"));
            Assert.Null(LegionHelperProtocol.Number(values, "missing"));
            Assert.Empty(LegionHelperProtocol.Values("error bad request"));
            Assert.Empty(LegionHelperProtocol.Values(null));
        }

        [Fact]
        public void FanTableBytesAreGoPilotsLayout()
        {
            var bytes = LegionFanTable.Bytes(GoSFloor);
            Assert.Equal(52, bytes.Length);
            Assert.Equal(new byte[] { 0, 0, 10, 0, 0, 0, 25, 0, 27, 0 }, bytes[..10]);
            Assert.Equal(64, bytes[24]);
            Assert.Equal(new byte[] { 0, 10, 0, 0, 0, 10, 0, 20, 0 }, bytes[26..35]);
            Assert.Equal(100, bytes[49]);
            Assert.Equal(0, bytes[51]);
        }

        [Fact]
        public void FanCurvesNeverGoBelowTheFloorOrFall()
        {
            foreach (var choice in new[] { LegionFanChoices.Quiet, LegionFanChoices.Balanced, LegionFanChoices.Performance })
                Assert.True(LegionFanTable.Allowed(LegionFanTable.Preset(choice, GoSFloor), GoSFloor), choice);
            Assert.Equal(GoSFloor, LegionFanTable.Preset(LegionFanChoices.Quiet, GoSFloor));
            Assert.Equal(100, LegionFanTable.Preset(LegionFanChoices.Performance, GoSFloor)[^1]);
            var low = (int[])GoSFloor.Clone();
            low[3] = 30;
            Assert.False(LegionFanTable.Allowed(low, GoSFloor));
            Assert.False(LegionFanTable.Allowed(new[] { 30, 29, 32, 36, 41, 45, 51, 55, 59, 64 }, GoSFloor));
            Assert.False(LegionFanTable.Allowed(GoSFloor, null));
            Assert.Throws<ArgumentException>(() => LegionFanTable.Bytes(new[] { 1, 2, 3 }));
        }

        [Fact]
        public void FanChoicesFollowTheModel()
        {
            Assert.Equal(new[] { "auto", "legion-full" }, Array.ConvertAll(LegionFanChoices.For(false), c => c.Id));
            Assert.Equal(5, LegionFanChoices.For(true).Length);
            Assert.Equal("auto", LegionFanChoices.Normalize("legion-quiet", curves: false));
            Assert.Equal("auto", LegionFanChoices.Normalize("turbo", curves: true)); // an Ally's choice
            Assert.Equal("legion-full", LegionFanChoices.Normalize("legion-full", curves: false));
        }

        [Fact]
        public void FanTableBytesCanBePaddedForTheGo2()
        {
            var plain = LegionFanTable.Bytes(GoSFloor);
            var padded = LegionFanTable.Bytes(GoSFloor, LegionFanTable.PaddedLength);
            Assert.Equal(64, padded.Length);
            Assert.Equal(plain, padded[..52]);
            Assert.All(padded[52..], b => Assert.Equal(0, b));
            Assert.Throws<ArgumentOutOfRangeException>(() => LegionFanTable.Bytes(GoSFloor, 65));
        }

        [Fact]
        public void FanPresetsAreSilentBalancedTurboOnEveryDevice()
        {
            // Labels only: the saved ids stay as they were, so settings and game presets keep their choice.
            string[] Keys((string Id, string Mode, string Key)[] choices) =>
                Array.ConvertAll(Array.FindAll(choices, c => c.Id is not ("auto" or LegionFanChoices.FullSpeed)), c => c.Key);
            Assert.Equal(new[] { "Silent", "FanBalanced", "Turbo" }, Keys(LegionFanChoices.For(true)));
            Assert.Equal(new[] { "Silent", "FanBalanced", "Turbo" }, Keys(Scarlett.Services.Power.FanProfiles.Choices));
            Assert.Equal(new[] { "auto", "legion-quiet", "legion-balanced", "legion-performance", "legion-full" },
                Array.ConvertAll(LegionFanChoices.For(true), c => c.Id));
            Assert.Equal(new[] { "auto", "silent", "performance", "turbo" }, Array.ConvertAll(Scarlett.Services.Power.FanProfiles.Choices, c => c.Id));
        }

        [Fact]
        public void OnlyTheGoSHasAFanCurveScale()
        {
            foreach (var model in LegionModel.Models)
                Assert.Equal(model.Id == "legion-go-s", model.FanCurveFloor != null);
            Assert.Equal(GoSFloor, System.Linq.Enumerable.First(LegionModel.Models, m => m.Id == "legion-go-s").FanCurveFloor);
        }

        [Fact]
        public void ChargeLimitIsLongLifeChargingOnOrOff()
        {
            Assert.Equal(1u, LegionCharge.ValueFor(80));
            Assert.Equal(0u, LegionCharge.ValueFor(100));
            Assert.Null(LegionCharge.ValueFor(60));
        }

        [Fact]
        public void PowerButtonLightIsLegionSpacesSwitch()
        {
            Assert.Equal("light", LegionLight.Request(null));
            Assert.Equal("light 1", LegionLight.Request(true));
            Assert.Equal("light 0", LegionLight.Request(false));
            Assert.Equal((byte)3, LegionLight.PowerButtonId);
            Assert.Equal("ok light power 1", LegionLight.ReadAnswer(1));
            Assert.Equal("ok light power 0 was 1", LegionLight.SwitchAnswer(0, 1));
            Assert.Equal("ok light power - was 1", LegionLight.SwitchAnswer(null, 1));
        }

        [Fact]
        public void ReadsThePowerButtonLight()
        {
            Assert.True(LegionLight.PowerOf("ok light power 1"));
            Assert.False(LegionLight.PowerOf("ok light power 0 was 1"));
            Assert.False(LegionLight.PowerOf("ok light power 2")); // any other state is off
            Assert.Null(LegionLight.PowerOf("ok light power - was 1")); // not read back
            Assert.Null(LegionLight.PowerOf("ok charge to 1 was 0 reads 1"));
            Assert.Null(LegionLight.PowerOf("error bad request")); // an older helper
            Assert.Null(LegionLight.PowerOf(null));
            Assert.True(LegionLight.Missing("error no lighting interface"));
            Assert.False(LegionLight.Missing("error bad request"));
        }

        [Fact]
        public void TheLightCameWithProtocolFour()
        {
            Assert.Equal(4, LegionHelperProtocol.LightVersion);
            Assert.True(LegionHelperProtocol.Version >= LegionHelperProtocol.LightVersion);
        }

        [Fact]
        public void LimitsBelowSevenWattsCameWithProtocolFive()
        {
            Assert.Equal(5, LegionHelperProtocol.LowFloorVersion);
            Assert.True(LegionHelperProtocol.Version >= LegionHelperProtocol.LowFloorVersion);
        }

        [Fact]
        public void ReadingsThatMakeNoSenseAreNone()
        {
            Assert.Equal(54, LegionSensorValues.Temperature(54));
            Assert.Null(LegionSensorValues.Temperature(0)); // what unsupported readings give
            Assert.Null(LegionSensorValues.Temperature(null));
            Assert.Null(LegionSensorValues.FanRpm(70000));
        }

        [Fact]
        public void PresetsComeFromTheFirmwareWhenTheyMakeSense()
        {
            var go2 = LegionModel.Match("LENOVO", "LENOVO", "83N0")!;
            Assert.Equal(new[] { ("Quiet", 8), ("Balanced", 15), ("Performance", 25) }, go2.PresetsFrom(8, 15, 25));
            Assert.Same(go2.Presets, go2.PresetsFrom(20, 15, 25)); // falling: not believed
            Assert.Same(go2.Presets, go2.PresetsFrom(null, 15, 25));
            Assert.All(go2.PresetsFrom(1, 15, 200), p => Assert.InRange(p.Watts, LegionModel.MinWatts, go2.MaxWatts));
        }
    }
}
