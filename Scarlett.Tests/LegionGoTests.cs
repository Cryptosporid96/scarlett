using Scarlett.Services;
using Scarlett.Services.Power;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Legion Go detection and button reports. Product ids, BIOS family and report layouts are the ones Handheld
    /// Companion and Handheld Daemon use for real devices.
    /// </summary>
    public sealed class LegionGoTests
    {
        [Theory]
        [InlineData("83E1", "Lenovo Legion Go", 30)]
        [InlineData("83N0", "Lenovo Legion Go 2", 35)]
        [InlineData("83N1", "Lenovo Legion Go 2", 35)]
        [InlineData("83L3", "Lenovo Legion Go S", 30)]
        [InlineData("83N6", "Lenovo Legion Go S", 30)]
        [InlineData("83Q2", "Lenovo Legion Go S", 30)]
        [InlineData(" 83q3 ", "Lenovo Legion Go S", 30)]
        public void RecognizesEachLegionGo(string product, string name, int maxWatts)
        {
            var model = LegionModel.Match("LENOVO", "LENOVO", product);
            Assert.Equal(name, model?.Name);
            Assert.Equal(maxWatts, model?.MaxWatts);
        }

        [Theory]
        [InlineData("", "N3CN29WW")]             // product name missing
        [InlineData("INVALID", "n3cn29ww_tdp02")]
        public void RecognizesTheOriginalGoFromItsBiosFamily(string product, string bios) =>
            Assert.Equal("legion-go", LegionModel.Match("LENOVO", "LENOVO", product, bios)?.Id);

        [Theory]
        [InlineData("LENOVO", "LENOVO", "82WQ", "M3CN41WW")]              // a Legion laptop: same interface, other limits
        [InlineData("LENOVO", "LENOVO", "83E10", "")]
        [InlineData("ASUSTeK COMPUTER INC.", "", "83E1", "N3CN29WW")]
        [InlineData("", "", "", "")]
        public void LeavesEverythingElseAlone(string maker, string boardMaker, string product, string bios) =>
            Assert.Null(LegionModel.Match(maker, boardMaker, product, bios));

        [Fact]
        public void ExperimentalProfilesUseTheSameModels()
        {
            Assert.Equal("legion-go-2", ExperimentalHandheld.Match("LENOVO", "LENOVO", "83N0")?.Id);
            Assert.Equal("legion-go", ExperimentalHandheld.Match("LENOVO", "LENOVO", "", "N3CN40WW")?.Id);
        }

        [Fact]
        public void EveryLimitScarlettOffersIsInsideEachModelsRange()
        {
            foreach (var model in LegionModel.Models)
                foreach (var (_, watts) in model.Presets)
                    Assert.InRange(watts, LegionModel.MinWatts, model.MaxWatts);
        }

        [Theory]
        [InlineData("83E1", 20)] // Handheld Daemon's performance_tdp for the original Go
        [InlineData("83N0", 20)]
        [InlineData("83L3", 25)]
        public void PerformanceIsTheModelsOwnLimit(string product, int watts) =>
            Assert.Equal(("Performance", watts), LegionModel.Match("LENOVO", "LENOVO", product)!.Presets[^1]);

        // The firmware's capability table may narrow what Scarlett writes on the current power source, never widen it.
        [Theory]
        [InlineData(25, 30, null, null, 25)]      // no firmware range: Scarlett's own
        [InlineData(35, 30, null, null, 30)]
        [InlineData(3, 30, null, null, 7)]
        [InlineData(30, 30, 5u, 25u, 25)]         // a lower ceiling on this source
        [InlineData(28, 30, 5u, 40u, 28)]         // Go S plugged in states 40 W: Scarlett's 30 W cap stays
        [InlineData(7, 30, 9u, 30u, 9)]           // a higher floor
        [InlineData(20, 30, 0u, 0u, 20)]          // an empty row is ignored
        [InlineData(20, 30, 40u, 10u, 20)]        // so is a range that makes no sense
        [InlineData(20, 30, 5u, 6u, 20)]          // or a ceiling under Scarlett's floor
        public void FirmwareRangeOnlyNarrows(int watts, int max, uint? min, uint? fwMax, int expected)
        {
            (uint, uint, uint)? range = min is uint lo && fwMax is uint hi ? (lo, hi, 1u) : null;
            Assert.Equal(expected, LegionModel.Clamp(watts, LegionModel.MinWatts, max, range));
        }

        // Below 7 W only where the firmware's own range goes lower, and never past the model's lowest.
        [Theory]
        [InlineData(5, 5, 5u, 35u, 5)]        // a Go 2 whose firmware range starts at 5 W
        [InlineData(3, 5, 4u, 35u, 5)]        // the firmware goes lower than the model: the model's lowest
        [InlineData(6, 5, 4u, 35u, 6)]
        [InlineData(5, 5, 7u, 35u, 7)]        // the firmware starts at 7 W
        [InlineData(5, 5, null, null, 7)]     // no firmware range: Scarlett's standard lowest
        [InlineData(5, 7, 5u, 30u, 7)]        // a model whose lowest is 7 W
        [InlineData(5, 5, 5u, 6u, 7)]         // a range under Scarlett's floor is ignored
        public void OnlyTheFirmwaresRangeOpensLowerLimits(int watts, int lowest, uint? min, uint? fwMax, int expected)
        {
            (uint, uint, uint)? range = min is uint lo && fwMax is uint hi ? (lo, hi, 1u) : null;
            Assert.Equal(expected, LegionModel.Clamp(watts, lowest, 35, range));
        }

        [Fact]
        public void OnlyTheGo2HasALowerLowest()
        {
            Assert.Equal(5, LegionModel.Models.Single(m => m.Id == "legion-go-2").LowestWatts);
            Assert.Equal(7, LegionModel.Models.Single(m => m.Id == "legion-go").LowestWatts);
            Assert.Equal(7, LegionModel.Models.Single(m => m.Id == "legion-go-s").LowestWatts);
        }

        [Theory]
        [InlineData(@"\\?\HID#VID_17EF&PID_6182&MI_02&Col01#8&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", "Detachable")]
        [InlineData(@"\\?\hid#vid_17ef&pid_61eb&mi_02#8&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", "Detachable")]
        [InlineData(@"\\?\HID#VID_1A86&PID_E310&MI_06#8&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", "BuiltIn")]
        public void FindsTheControllersButtonDevice(string path, string kind) =>
            Assert.Equal(kind, LegionButtons.Match(path)?.ToString());

        [Theory]
        [InlineData(@"\\?\HID#VID_1A86&PID_E310&MI_03#8&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}")] // the Go S's settings interface
        [InlineData(@"\\?\HID#VID_17EF&PID_60EE&MI_00#8&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}")] // some other Lenovo device
        [InlineData(@"\\?\HID#VID_0B05&PID_1B4C&MI_02&Col01#8&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}")]
        public void IgnoresOtherDevices(string path) => Assert.Null(LegionButtons.Match(path));

        [Theory]
        [InlineData(0x17EF, 0x6182, true)]   // Legion Go, Xbox mode
        [InlineData(0x17EF, 0x61EB, true)]   // Legion Go 2
        [InlineData(0x1A86, 0xE310, true)]   // Legion Go S
        [InlineData(0x17EF, 0x60EE, false)]  // some other Lenovo device
        [InlineData(0x045E, 0x0B13, false)]  // an Xbox controller plugged in
        [InlineData(0x0B05, 0x1B4C, false)]  // the Ally's own, handled by AllyController
        public void OwnControlsAreNotAnExternalController(int vendor, int product, bool builtIn) =>
            Assert.Equal(builtIn, LegionButtons.IsBuiltInGamepad((ushort)vendor, (ushort)product));

        // Report layouts as Windows' Raw Input delivers them (report id first), from InputPlumber's
        // legion_go/hid_report.rs and legion_go_s/hid_report.rs and Handheld Companion's Controllers/Lenovo.
        private static byte[] GoReport(byte front, byte id = 0x04, byte kind = 0x74)
        {
            var report = new byte[60];
            report[0] = id;
            report[1] = 0x3C; // the length the controller states
            report[2] = kind;
            report[18] = front;
            return report;
        }

        [Theory]
        [InlineData(0x00, "None")]
        [InlineData(0x80, "LegionL")]
        [InlineData(0x40, "LegionR")]
        [InlineData(0xC0, "LegionL, LegionR")]
        [InlineData(0x3F, "None")] // stick clicks and the D-pad share the byte
        public void ReadsTheDetachableControllersReport(byte front, string expected) =>
            Assert.Equal(expected, LegionButtons.Decode(LegionControllerKind.Detachable, GoReport(front))?.ToString());

        [Fact]
        public void SkipsDetachableReportsOfAnotherKind()
        {
            Assert.Null(LegionButtons.Decode(LegionControllerKind.Detachable, GoReport(0xC0, kind: 0x01))); // answer to a settings command
            Assert.Null(LegionButtons.Decode(LegionControllerKind.Detachable, GoReport(0xC0, id: 0x05)));
            Assert.Null(LegionButtons.Decode(LegionControllerKind.Detachable, new byte[] { 0x04, 0x3C, 0x74 }));
        }

        [Theory]
        [InlineData(0x80, "Y1")]
        [InlineData(0x40, "Y2")]
        [InlineData(0x20, "Y3")]
        [InlineData(0x10, "M1")]
        [InlineData(0x08, "M2")]
        [InlineData(0x04, "M3")]
        [InlineData(0x03, "None")] // View and Menu share the byte
        public void ReadsTheDetachableControllersBackButtons(byte back, string expected)
        {
            var report = GoReport(0x00);
            report[20] = back;
            Assert.Equal(expected, LegionButtons.Decode(LegionControllerKind.Detachable, report)?.ToString());
        }

        [Fact]
        public void ReadsTheWheelsClick()
        {
            var report = GoReport(0x80);
            report[21] = 0x80;
            report[25] = 0x81; // scrolling up isn't a button
            Assert.Equal("LegionL, WheelClick", LegionButtons.Decode(LegionControllerKind.Detachable, report)?.ToString());
        }

        // A Legion Go 2's report as it streamed on 2026-12-11 (17EF:61EB, nothing pressed): header 04 00 A1, the
        // Go's layout two bytes earlier.
        private static byte[] Go2Report()
        {
            var report = new byte[64];
            new byte[] { 0x04, 0x00, 0xA1, 0x64, 0x04, 0x64, 0x04, 0x01, 0x01, 0x01, 0x02, 0x02, 0x80, 0x80, 0x80, 0x80,
                         0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x80, 0x00, 0x00, 0x00, 0x00, 0x80, 0x80, 0x80, 0x80 }.CopyTo(report, 0);
            return report;
        }

        [Fact]
        public void TheGo2sIdleReportHoldsNothing() =>
            Assert.Equal("None", LegionButtons.Decode(LegionControllerKind.Detachable, Go2Report())?.ToString());

        [Theory]
        [InlineData(16, 0x80, "LegionL")]
        [InlineData(16, 0x40, "LegionR")]
        [InlineData(16, 0x3F, "None")]  // stick clicks and the D-pad
        [InlineData(17, 0xFF, "None")]  // face buttons and shoulders
        [InlineData(18, 0x80, "Y1")]
        [InlineData(18, 0x10, "M1")]
        [InlineData(18, 0x04, "M3")]
        [InlineData(19, 0x80, "WheelClick")]
        public void ReadsTheGo2sReportTwoBytesEarlier(int at, byte value, string expected)
        {
            var report = Go2Report();
            report[at] = value;
            Assert.Equal(expected, LegionButtons.Decode(LegionControllerKind.Detachable, report)?.ToString());
        }

        [Theory]
        [InlineData(0x00, false, false)]
        [InlineData(0x04, true, false)]
        [InlineData(0x01, false, true)]
        [InlineData(0x05, true, true)]
        [InlineData(0xFA, false, false)] // A, B, X, Y and the bumpers share the byte
        public void ReadsEachTriggerOnItsOwn(byte face, bool left, bool right)
        {
            var go = GoReport(0x00);
            go[19] = face;
            Assert.Equal((left, right), LegionButtons.DecodeTriggers(LegionControllerKind.Detachable, go));
            var go2 = Go2Report();
            go2[17] = face;
            Assert.Equal((left, right), LegionButtons.DecodeTriggers(LegionControllerKind.Detachable, go2));
        }

        [Fact]
        public void ReadsNoTriggersFromOtherReports()
        {
            Assert.Equal((false, false), LegionButtons.DecodeTriggers(LegionControllerKind.Detachable, Go2Report()));
            Assert.Null(LegionButtons.DecodeTriggers(LegionControllerKind.Detachable, GoReport(0x00, kind: 0x01)));
            Assert.Null(LegionButtons.DecodeTriggers(LegionControllerKind.BuiltIn, new byte[33]));
            var reply = new byte[64];
            new byte[] { 0x04, 0x00, 0x05, 0x02, 0x00, 0x03 }.CopyTo(reply, 0);
            Assert.Null(LegionButtons.DecodeTriggers(LegionControllerKind.Detachable, reply));
        }

        [Fact]
        public void EveryDecodedExtraButtonIsADeviceButtonOfTheLegionGo()
        {
            // One entry each in LegionButtons.Extras and DeviceButtons' Legion Go list, with the same ids, in the same order.
            Assert.Equal(DeviceButtons.ExtrasOn(DeviceButtonFamily.LegionGo).Select(e => e.Id), LegionButtons.Extras.Select(e => e.Id));
            Assert.DoesNotContain(LegionButtons.Extras, e => e.Bit is LegionButtons.Buttons.LegionL or LegionButtons.Buttons.LegionR);
        }

        [Fact]
        public void ExtraButtonsGoDownAndComeUp()
        {
            var y1AndWheel = LegionButtons.Buttons.Y1 | LegionButtons.Buttons.WheelClick;
            Assert.Equal(new[] { (DeviceButtons.Y1, true), (DeviceButtons.WheelClick, true) },
                LegionButtons.ExtraChanges(LegionButtons.Buttons.None, y1AndWheel | LegionButtons.Buttons.LegionL));
            Assert.Equal(new[] { (DeviceButtons.Y1, false), (DeviceButtons.M2, true) },
                LegionButtons.ExtraChanges(y1AndWheel, LegionButtons.Buttons.WheelClick | LegionButtons.Buttons.M2));
            // Everything let go at once (the controller went away): every held one comes up.
            Assert.Equal(new[] { (DeviceButtons.Y1, false), (DeviceButtons.WheelClick, false) },
                LegionButtons.ExtraChanges(y1AndWheel, LegionButtons.Buttons.None));
            // Legion L and R are not extra buttons.
            Assert.Empty(LegionButtons.ExtraChanges(LegionButtons.Buttons.None, LegionButtons.Buttons.LegionL | LegionButtons.Buttons.LegionR));
        }

        [Fact]
        public void TheGo2sRepliesAreNotButtonReports()
        {
            // The vibration read's answer: 04 00 05 02 00 03. The 0x80 in byte 16 must not read as Legion L.
            var reply = new byte[64];
            new byte[] { 0x04, 0x00, 0x05, 0x02, 0x00, 0x03 }.CopyTo(reply, 0);
            reply[16] = 0x80;
            Assert.Null(LegionButtons.Decode(LegionControllerKind.Detachable, reply));
            Assert.Null(LegionButtons.Decode(LegionControllerKind.Detachable, new byte[] { 0x04, 0x00, 0xA1 }));
        }

        [Theory]
        [InlineData(@"\\?\HID#VID_17EF&PID_61EB&MI_01&Col01#8&1a2b3c&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", true)]
        [InlineData(@"\\?\HID#VID_1A86&PID_E310&MI_00#8&1a2b3c&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", true)]
        [InlineData(@"\\?\HID#VID_17EF&PID_6099&MI_00#8&1a2b3c&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", false)] // a Lenovo keyboard
        [InlineData(@"\\?\HID#VID_046D&PID_C52B&MI_00#8&1a2b3c&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", false)]
        public void OnlyTheControllersOwnKeyboardIsLogged(string path, bool own) =>
            Assert.Equal(own, LegionButtons.IsControllerPath(path));

        [Fact]
        public void TheOldReportReadingWithoutTheIdIsNotAButtonReport()
        {
            // What the first version expected (0x74 in byte 0): Raw Input never delivers that.
            var report = new byte[60];
            report[0] = 0x74;
            report[18] = 0xC0;
            Assert.Null(LegionButtons.Decode(LegionControllerKind.Detachable, report));
        }

        [Theory]
        [InlineData(0x00, "None")]
        [InlineData(0x01, "LegionL")]
        [InlineData(0x02, "LegionR")]
        [InlineData(0x03, "LegionL, LegionR")]
        [InlineData(0xFC, "None")] // D-pad and stick clicks share the byte
        public void ReadsTheGoSReportBehindWindowsZeroReportId(byte front, string expected)
        {
            var report = new byte[33]; // a zero report id, then 32 data bytes
            report[1] = front;
            Assert.Equal(expected, LegionButtons.Decode(LegionControllerKind.BuiltIn, report)?.ToString());
        }

        [Fact]
        public void TheGoSReportIdByteIsNeverReadAsButtons()
        {
            Assert.Null(LegionButtons.Decode(LegionControllerKind.BuiltIn, new byte[] { 0x01, 0x00 })); // a report with an id isn't this one
            Assert.Null(LegionButtons.Decode(LegionControllerKind.BuiltIn, new byte[] { 0x00 }));
        }
    }
}
