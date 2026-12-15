using Scarlett.Services;
using Scarlett.Services.Power;
using System.Linq;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The Ally's stick lighting: the reports built from the settings (byte for byte), and when Scarlett may write the
    /// lights at all (only in control, with no other control app running).
    /// </summary>
    public sealed class StickLightingTests
    {
        private static StickLighting Lighting(bool on = true, int brightness = 3, string colour = "red", string effect = StickLightingReports.Static) =>
            new() { On = on, Brightness = brightness, Colour = colour, Effect = effect };

        /// <summary>A 64-byte report: report id <paramref name="id"/>, then <paramref name="body"/>, then zeros.</summary>
        private static void AssertReportWithId(byte id, byte[] report, params byte[] body)
        {
            Assert.Equal(64, report.Length);
            Assert.Equal(id, report[0]);
            Assert.Equal(body, report.Skip(1).Take(body.Length).ToArray());
            Assert.All(report.Skip(1 + body.Length), b => Assert.Equal(0, b));
        }

        /// <summary>A 64-byte report: report id 0x5A, then <paramref name="body"/>, then zeros.</summary>
        private static void AssertReport(byte[] report, params byte[] body) => AssertReportWithId(0x5A, report, body);

        [Fact]
        public void TheGreetingIsTheChipsAsciiHello()
        {
            AssertReport(StickLightingReports.Greeting(), Encoding.ASCII.GetBytes("ASUS Tech.Inc."));
            AssertReportWithId(0x5D, StickLightingReports.Greeting(0x5D), Encoding.ASCII.GetBytes("ASUS Tech.Inc."));
        }

        [Fact]
        public void TheLightPowerReportIsArmouryCratesWithTheXboxButtonsBit()
        {
            // The rings lit in every state, as Armoury Crate sends them; only the Xbox button's bit differs.
            AssertReport(StickLightingReports.LightPower(ringsBesidesAwake: true, xboxButton: true), 0xD1, 0x09, 0x01, 0x1F);
            AssertReport(StickLightingReports.LightPower(ringsBesidesAwake: true, xboxButton: false), 0xD1, 0x09, 0x01, 0x0F);
        }

        [Fact]
        public void TheXboxButtonLevelIsArmouryCratesBrightnessReport()
        {
            // 5A D1 20 01 <0-3>, as Armoury Crate SE 3.1.7 sends it after the mask; out-of-range levels are clamped.
            AssertReport(StickLightingReports.XboxButtonLevel(3), 0xD1, 0x20, 0x01, 0x03);
            AssertReport(StickLightingReports.XboxButtonLevel(0), 0xD1, 0x20, 0x01, 0x00);
            AssertReport(StickLightingReports.XboxButtonLevel(9), 0xD1, 0x20, 0x01, 0x03);
        }

        [Fact]
        public void RingsSetToOffAreLitOnlyWhileAwake()
        {
            // Boot, sleep and shutdown bits cleared: the chip doesn't light (blink) them while the device sleeps.
            AssertReport(StickLightingReports.LightPower(ringsBesidesAwake: false, xboxButton: false), 0xD1, 0x09, 0x01, 0x02);
            AssertReport(StickLightingReports.LightPower(ringsBesidesAwake: false, xboxButton: true), 0xD1, 0x09, 0x01, 0x12);
        }

        [Theory]
        // Off: every write, so a chip that forgot it is dark asleep again; on the X20 the button's mask carried it.
        [InlineData(true, false, false, true)]
        [InlineData(true, true, false, true)]
        [InlineData(true, false, true, true)]
        [InlineData(true, true, true, false)]
        // On: only to undo Scarlett's own awake-only; the user's or Armoury Crate's setting is left alone otherwise.
        [InlineData(false, true, false, true)]
        [InlineData(false, true, true, true)]
        [InlineData(false, false, false, false)]
        [InlineData(false, false, true, false)]
        public void TheLitStatesAreSentForRingsOffAndToUndoThem(bool ringsOff, bool sentAwakeOnly, bool sentWithButton, bool sent) =>
            Assert.Equal(sent, StickLightingReports.LitStatesNeedSending(ringsOff, sentAwakeOnly, sentWithButton));

        [Fact]
        public void BrightnessIsTheAuraLevelReport()
        {
            AssertReport(StickLightingReports.Brightness(2), 0xBA, 0xC5, 0xC4, 0x02);
            // Out of range is clamped to the hardware's 0–3.
            AssertReport(StickLightingReports.Brightness(9), 0xBA, 0xC5, 0xC4, 0x03);
            AssertReport(StickLightingReports.Brightness(-1), 0xBA, 0xC5, 0xC4, 0x00);
            AssertReportWithId(0x5D, StickLightingReports.Brightness(1, StickLightingReports.AuraReportId), 0xBA, 0xC5, 0xC4, 0x01);
        }

        [Fact]
        public void StaticSendsTheColourWithNoSpeed()
        {
            var look = StickLightingReports.LookFor(Lighting(colour: "blue"), dark: false);
            Assert.Equal(new StickLightingReports.Look(0x00, 0, 0, 255, 3), look);
            AssertReport(StickLightingReports.Effect(look), 0xB3, 0x00, 0x00, 0, 0, 255, 0x00, 0x00);
        }

        [Fact]
        public void BreathingKeepsTheColourAtNormalSpeed()
        {
            var look = StickLightingReports.LookFor(Lighting(colour: "green", brightness: 1, effect: StickLightingReports.Breathing), dark: false);
            // Low: the colour at 15%, the chip at its maximum.
            Assert.Equal(new StickLightingReports.Look(0x01, 0, 38, 0, 3), look);
            AssertReport(StickLightingReports.Effect(look), 0xB3, 0x00, 0x01, 0, 38, 0, 0xEB, 0x00);
        }

        [Fact]
        public void TheColourEffectsSendNoColour()
        {
            var cycle = StickLightingReports.LookFor(Lighting(effect: StickLightingReports.ColourCycle), dark: false);
            AssertReport(StickLightingReports.Effect(cycle), 0xB3, 0x00, 0x02, 0, 0, 0, 0xEB, 0x00);
            var rainbow = StickLightingReports.LookFor(Lighting(effect: StickLightingReports.Rainbow), dark: false);
            AssertReport(StickLightingReports.Effect(rainbow), 0xB3, 0x00, 0x03, 0, 0, 0, 0xEB, 0x00);
            Assert.False(StickLightingReports.UsesColour(StickLightingReports.Rainbow));
            Assert.True(StickLightingReports.UsesColour(StickLightingReports.Breathing));
        }

        // ── Brightness ──────────────────────────────────────────────────

        [Fact]
        public void ColourEffectsAreDimmedInTheColourWithTheChipAtMaximum()
        {
            // White at Low, Medium, High: 15%, 45%, 100% of 255, rounded.
            Assert.Equal(new StickLightingReports.Look(0x00, 38, 38, 38, 3), StickLightingReports.LookFor(Lighting(brightness: 1, colour: "white"), dark: false));
            Assert.Equal(new StickLightingReports.Look(0x00, 115, 115, 115, 3), StickLightingReports.LookFor(Lighting(brightness: 2, colour: "white"), dark: false));
            Assert.Equal(new StickLightingReports.Look(0x00, 255, 255, 255, 3), StickLightingReports.LookFor(Lighting(brightness: 3, colour: "white"), dark: false));
            // Breathing is dimmed the same way.
            Assert.Equal(new StickLightingReports.Look(0x01, 115, 0, 0, 3), StickLightingReports.LookFor(Lighting(brightness: 2, effect: StickLightingReports.Breathing), dark: false));
        }

        [Fact]
        public void ScalingKeepsEveryLitChannelLit()
        {
            // Orange's green (64) and pink's blue (96) are the dimmest lit channels of the palette.
            Assert.Equal(new StickColour("orange", 38, 10, 0), StickLightingReports.Scaled(StickLightingReports.ColourOf("orange"), 1));
            Assert.Equal(new StickColour("pink", 38, 0, 14), StickLightingReports.Scaled(StickLightingReports.ColourOf("pink"), 1));
            foreach (var colour in StickLightingReports.Palette)
            {
                var low = StickLightingReports.Scaled(colour, 1);
                Assert.Equal(colour.R > 0, low.R > 0);
                Assert.Equal(colour.G > 0, low.G > 0);
                Assert.Equal(colour.B > 0, low.B > 0);
            }
            // Level 0 is dark; out of range is clamped.
            Assert.Equal(new StickColour("white", 0, 0, 0), StickLightingReports.Scaled(StickLightingReports.ColourOf("white"), 0));
            Assert.Equal(StickLightingReports.ColourOf("white"), StickLightingReports.Scaled(StickLightingReports.ColourOf("white"), 9));
        }

        [Fact]
        public void TheLevelsGetBrighterInOrder()
        {
            var percent = StickLightingReports.LevelPercent;
            Assert.Equal(StickLightingReports.MaxLevel + 1, percent.Length);
            Assert.Equal(0, percent[0]);
            Assert.Equal(100, percent[StickLightingReports.MaxLevel]);
            for (int i = 1; i < percent.Length; i++) Assert.True(percent[i] > percent[i - 1]);
        }

        [Fact]
        public void CycleAndRainbowSendTheChosenLevelToTheChip()
        {
            for (int level = 1; level <= 3; level++)
            {
                Assert.Equal(new StickLightingReports.Look(0x02, 0, 0, 0, (byte)level),
                    StickLightingReports.LookFor(Lighting(brightness: level, effect: StickLightingReports.ColourCycle), dark: false));
                Assert.Equal(new StickLightingReports.Look(0x03, 0, 0, 0, (byte)level),
                    StickLightingReports.LookFor(Lighting(brightness: level, effect: StickLightingReports.Rainbow), dark: false));
            }
        }

        [Fact]
        public void OffAndDarkAreStaticBlackAtLevelZero()
        {
            var dark = new StickLightingReports.Look(0x00, 0, 0, 0, 0);
            Assert.Equal(dark, StickLightingReports.LookFor(Lighting(on: false, effect: StickLightingReports.Rainbow), dark: false));
            Assert.Equal(dark, StickLightingReports.LookFor(Lighting(effect: StickLightingReports.Breathing), dark: true));
        }

        [Fact]
        public void BlackIsOffForColourEffects()
        {
            string black = StickLightingReports.CustomId(0, 0, 0);
            Assert.True(StickLightingReports.IsOff(Lighting(colour: black)));
            Assert.True(StickLightingReports.IsOff(Lighting(colour: black, effect: StickLightingReports.Breathing)));
            // Cycle and rainbow choose their own colours: the chosen black doesn't turn them off.
            Assert.False(StickLightingReports.IsOff(Lighting(colour: black, effect: StickLightingReports.ColourCycle)));
            Assert.Equal(new StickLightingReports.Look(0x00, 0, 0, 0, 0),
                StickLightingReports.LookFor(Lighting(colour: black), dark: false));
            var cycle = StickLightingReports.LookFor(Lighting(colour: black, effect: StickLightingReports.ColourCycle), dark: false);
            Assert.Equal(StickLightingReports.Effects[StickLightingReports.EffectIndex(StickLightingReports.ColourCycle)].Code, cycle.Effect);
            Assert.Equal(StickLightingReports.MaxLevel, cycle.Level);
        }

        [Fact]
        public void UnknownValuesFallBackInsteadOfFailing()
        {
            // Settings from a later version, or edited by hand.
            var look = StickLightingReports.LookFor(Lighting(brightness: 7, colour: "teal", effect: "sparkle"), dark: false);
            Assert.Equal(new StickLightingReports.Look(0x00, 255, 255, 255, 3), look);
            Assert.Equal(1, StickLightingReports.Level(Lighting(brightness: 0)));
            Assert.Equal(StickLightingReports.Palette.Length - 1, StickLightingReports.ColourIndex(null));
            Assert.Equal(0, StickLightingReports.EffectIndex(null));
        }

        [Fact]
        public void ReportsGoGreetingBrightnessEffectSetApplyThenTheLevelOnTheAuraId()
        {
            var look = StickLightingReports.LookFor(Lighting(colour: "red", brightness: 2), dark: false);
            var set = StickLightingReports.Reports(look, apply: false);
            Assert.Equal(new byte[] { (byte)'A', 0xBA, 0xB3, 0xB5, (byte)'A', 0xBA }, set.Select(r => r[1]).ToArray());
            Assert.Equal(new byte[] { 0x5A, 0x5A, 0x5A, 0x5A, 0x5D, 0x5D }, set.Select(r => r[0]).ToArray());
            AssertReport(set[3], 0xB5);
            Assert.DoesNotContain(set, r => StickLightingReports.IsApply(r));
            var applied = StickLightingReports.Reports(look, apply: true);
            Assert.Equal(new byte[] { (byte)'A', 0xBA, 0xB3, 0xB5, 0xB4, (byte)'A', 0xBA }, applied.Select(r => r[1]).ToArray());
            // Apply comes after set: the other way round the chip shows its previous effect for a moment.
            AssertReport(applied[4], 0xB4);
            Assert.True(StickLightingReports.IsApply(applied[4]));
            // Medium red: the colour at 45%, the chip's level at its maximum on both ids.
            AssertReport(applied[1], 0xBA, 0xC5, 0xC4, 0x03);
            AssertReport(applied[2], 0xB3, 0x00, 0x00, 115, 0, 0, 0x00, 0x00);
            AssertReportWithId(0x5D, applied[5], Encoding.ASCII.GetBytes("ASUS Tech.Inc."));
            AssertReportWithId(0x5D, applied[6], 0xBA, 0xC5, 0xC4, 0x03);
        }

        [Fact]
        public void RainbowAtMediumSendsLevelTwoBothWays()
        {
            var look = StickLightingReports.LookFor(Lighting(brightness: 2, effect: StickLightingReports.Rainbow), dark: false);
            var reports = StickLightingReports.Reports(look, apply: true);
            Assert.Equal(7, reports.Count);
            AssertReport(reports[1], 0xBA, 0xC5, 0xC4, 0x02);
            AssertReport(reports[2], 0xB3, 0x00, 0x03, 0, 0, 0, 0xEB, 0x00);
            AssertReportWithId(0x5D, reports[6], 0xBA, 0xC5, 0xC4, 0x02);
        }

        [Fact]
        public void OffSendsLevelZeroBothWays()
        {
            var reports = StickLightingReports.Reports(StickLightingReports.LookFor(Lighting(on: false), dark: false), apply: false);
            AssertReport(reports[1], 0xBA, 0xC5, 0xC4, 0x00);
            AssertReport(reports[2], 0xB3, 0x00, 0x00, 0, 0, 0, 0x00, 0x00);
            AssertReportWithId(0x5D, reports[^1], 0xBA, 0xC5, 0xC4, 0x00);
        }

        [Fact]
        public void TheLogShowsTheFirstBytesInHex()
        {
            Assert.Equal("5A BA C5 C4 03 00 00 00 00 00", StickLightingReports.Describe(StickLightingReports.Brightness(3)));
            Assert.Equal("5D BA C5 C4", StickLightingReports.Describe(StickLightingReports.Brightness(1, StickLightingReports.AuraReportId), 4));
            Assert.Equal("(empty)", StickLightingReports.Describe(new byte[0]));
        }

        [Fact]
        public void ThePaletteHasUniqueIdsAndWhiteLast()
        {
            var ids = StickLightingReports.Palette.Select(colour => colour.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.Equal(StickLightingReports.DefaultColour, ids[^1]);
            Assert.Equal(StickLightingReports.Static, new StickLighting().Effect);
        }

        [Fact]
        public void CustomColoursAreSavedAsThreeChannels()
        {
            string id = StickLightingReports.CustomId(12, 200, 255);
            Assert.True(StickLightingReports.IsCustom(id));
            Assert.False(StickLightingReports.IsCustom("red"));
            Assert.Equal(new StickColour(id, 12, 200, 255), StickLightingReports.ColourOf(id));
            Assert.Equal(StickLightingReports.Palette.Length, StickLightingReports.ColourIndex(id));
            Assert.Equal(new StickLightingReports.Look(0x00, 12, 200, 255, 3),
                StickLightingReports.LookFor(Lighting(colour: id), dark: false));
            // A broken custom id falls back like any other unknown one.
            Assert.Equal(StickLightingReports.ColourOf("teal"), StickLightingReports.ColourOf("custom:12,x"));
        }

        [Fact]
        public void CopyIsIndependent()
        {
            var original = Lighting(colour: "pink");
            var copy = original.Copy();
            copy.Colour = "cyan";
            copy.On = false;
            Assert.Equal("pink", original.Colour);
            Assert.True(original.On);
        }

        // ── Dynamic Lighting (the ROG Xbox Ally X) ───────────────────────

        [Fact]
        public void TheAllysLampArrayIsFoundByAsusVendorId()
        {
            Assert.True(StickLightingLamps.IsAllyLampArray(@"\\?\HID#VID_0B05&PID_1B4C&MI_00#8&38943c83&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}"));
            Assert.True(StickLightingLamps.IsAllyLampArray(@"\\?\hid#vid_0b05&pid_1b4c&mi_00#x"));
            Assert.False(StickLightingLamps.IsAllyLampArray(@"\\?\HID#VID_046D&PID_C33F#x"));
            Assert.False(StickLightingLamps.IsAllyLampArray(null));
            Assert.Equal(0x0B05, StickLightingLamps.AsusVendorId);
        }

        [Fact]
        public void TheWayToTheLightsFollowsTheLampArray()
        {
            Assert.Equal(StickLightingPath.LampArray, StickLightingLamps.PathFor(true));
            Assert.Equal(StickLightingPath.Aura, StickLightingLamps.PathFor(false));
        }

        [Fact]
        public void DynamicLightingDimsEveryEffectAuraOnlyTheColourOnes()
        {
            foreach (var effect in StickLightingReports.Effects)
                Assert.True(StickLightingLamps.BrightnessDims(StickLightingPath.LampArray, effect.Id));
            Assert.True(StickLightingLamps.BrightnessDims(StickLightingPath.Aura, StickLightingReports.Static));
            Assert.True(StickLightingLamps.BrightnessDims(StickLightingPath.Aura, StickLightingReports.Breathing));
            Assert.False(StickLightingLamps.BrightnessDims(StickLightingPath.Aura, StickLightingReports.ColourCycle));
            Assert.False(StickLightingLamps.BrightnessDims(StickLightingPath.Aura, StickLightingReports.Rainbow));
        }

        [Fact]
        public void LampLooksScaleTheColourLikeAura()
        {
            var low = StickLightingLamps.LookFor(Lighting(brightness: 1, colour: "white"), dark: false);
            Assert.Equal(LampShape.Solid, low.Shape);
            Assert.Equal(new[] { new StickColour("white", 38, 38, 38) }, low.Colours);
            var breathing = StickLightingLamps.LookFor(Lighting(brightness: 2, colour: "red", effect: StickLightingReports.Breathing), dark: false);
            Assert.Equal(LampShape.Breathing, breathing.Shape);
            Assert.Equal(new[] { new StickColour("red", 115, 0, 0) }, breathing.Colours);
            Assert.Equal(StickLightingLamps.BreathMs, breathing.StepMs);
        }

        [Fact]
        public void CycleAndRainbowGoRoundTheWheelAtTheChosenLevel()
        {
            var cycle = StickLightingLamps.LookFor(Lighting(brightness: 2, effect: StickLightingReports.ColourCycle), dark: false);
            Assert.Equal(LampShape.Cycle, cycle.Shape);
            Assert.Equal(StickLightingLamps.Wheel.Length, cycle.Colours.Count);
            Assert.Equal(new StickColour("red", 115, 0, 0), cycle.Colours[0]);
            Assert.Equal(new StickColour("yellow", 115, 115, 0), cycle.Colours[1]);
            Assert.Equal(StickLightingLamps.CycleStepMs, cycle.StepMs);
            var rainbow = StickLightingLamps.LookFor(Lighting(brightness: 3, effect: StickLightingReports.Rainbow), dark: false);
            Assert.Equal(LampShape.Rainbow, rainbow.Shape);
            Assert.Equal(StickLightingLamps.Wheel, rainbow.Colours);
            // The chosen colour isn't used.
            Assert.True(rainbow.SameAs(StickLightingLamps.LookFor(Lighting(colour: "pink", effect: StickLightingReports.Rainbow), dark: false)));
        }

        [Fact]
        public void LampLooksOffAndDarkAreSolidBlack()
        {
            foreach (var look in new[]
            {
                StickLightingLamps.LookFor(Lighting(on: false, effect: StickLightingReports.Rainbow), dark: false),
                StickLightingLamps.LookFor(Lighting(effect: StickLightingReports.Breathing), dark: true),
            })
            {
                Assert.Equal(LampShape.Solid, look.Shape);
                Assert.Equal(new StickColour("black", 0, 0, 0), Assert.Single(look.Colours));
            }
        }

        [Fact]
        public void LampLooksCompareByTheirColours()
        {
            var a = StickLightingLamps.LookFor(Lighting(colour: "blue"), dark: false);
            Assert.True(a.SameAs(StickLightingLamps.LookFor(Lighting(colour: "blue"), dark: false)));
            Assert.False(a.SameAs(StickLightingLamps.LookFor(Lighting(colour: "green"), dark: false)));
            Assert.False(a.SameAs(null));
            Assert.Equal("Solid 0,0,255", a.Describe());
        }

        [Fact]
        public void RainbowSpreadsTheWheelRoundTheLamps()
        {
            var starts = Enumerable.Range(0, 8).Select(lamp => StickLightingLamps.StartFor(LampShape.Rainbow, lamp, 8, 6)).ToArray();
            Assert.Equal(new[] { 0, 0, 1, 2, 3, 3, 4, 5 }, starts);
            // Colour cycle: every lamp together; one lamp or none: the start.
            Assert.Equal(0, StickLightingLamps.StartFor(LampShape.Cycle, 5, 8, 6));
            Assert.Equal(0, StickLightingLamps.StartFor(LampShape.Rainbow, 0, 1, 6));
            Assert.Equal(0, StickLightingLamps.StartFor(LampShape.Rainbow, 3, 0, 6));
        }

        [Fact]
        public void ASequenceWrapsRoundFromItsStart()
        {
            var wheel = StickLightingLamps.Wheel;
            var sequence = StickLightingLamps.Sequence(wheel, 4);
            Assert.Equal(new[] { "blue", "magenta", "red", "yellow", "green", "cyan" }, sequence.Select(colour => colour.Id).ToArray());
            Assert.Equal(wheel, StickLightingLamps.Sequence(wheel, 0));
        }

        [Fact]
        public void WhoHasTheLampsFollowsWhatScarlettSaw()
        {
            Assert.Equal(StickLampsHolder.NotAsked, StickLightingLamps.Holder(asked: false, available: true, scarlettInFront: true, lostInBackground: true));
            Assert.Equal(StickLampsHolder.Scarlett, StickLightingLamps.Holder(true, true, true, false));
            Assert.Equal(StickLampsHolder.Scarlett, StickLightingLamps.Holder(true, true, false, false));
            // In front Windows gives Scarlett the lamps anyway: what counts is that a game lost them.
            Assert.Equal(StickLampsHolder.OtherInBackground, StickLightingLamps.Holder(true, true, true, true));
            Assert.Equal(StickLampsHolder.OtherInBackground, StickLightingLamps.Holder(true, false, false, false));
            Assert.Equal(StickLampsHolder.Other, StickLightingLamps.Holder(true, false, true, false));
        }

        // ── On the controller or through Windows (Dynamic Lighting devices) ──

        private const string AllyXLampArrayId = @"\\?\HID#VID_0B05&PID_1B4C&MI_00#8&38943c83&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        private const string AllyXKey = @"HID#VID_0B05&PID_1B4C&MI_00#8&38943c83&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";

        [Fact]
        public void OnTheControllerIsTheDefaultMode()
        {
            Assert.Equal(StickLightingMode.Controller, StickLightingLamps.ModeOf(null));
            Assert.Equal(StickLightingMode.Controller, StickLightingLamps.ModeOf(""));
            Assert.Equal(StickLightingMode.Controller, StickLightingLamps.ModeOf("something-later"));
            Assert.Equal(StickLightingMode.Controller, StickLightingLamps.ModeOf(StickLightingLamps.ModeController));
            Assert.Equal(StickLightingMode.Windows, StickLightingLamps.ModeOf(StickLightingLamps.ModeWindows));
            foreach (var mode in new[] { StickLightingMode.Controller, StickLightingMode.Windows })
                Assert.Equal(mode, StickLightingLamps.ModeOf(StickLightingLamps.IdOf(mode)));
        }

        [Fact]
        public void TheModeDecidesTheWayOnlyOnDynamicLightingDevices()
        {
            // Aura-only models: no choice, Aura whatever the setting.
            Assert.False(StickLightingLamps.OffersMode(StickLightingPath.Aura, switchedOff: false));
            Assert.Equal(StickLightingPath.Aura, StickLightingLamps.WritePath(StickLightingPath.Aura, StickLightingMode.Windows, false));
            Assert.Equal(StickDynamicLightingRow.None, StickLightingLamps.DynamicLightingRow(StickLightingPath.Aura, StickLightingMode.Controller, false));
            // The Ally X: Aura on the controller, LampArray through Windows.
            Assert.True(StickLightingLamps.OffersMode(StickLightingPath.LampArray, false));
            Assert.Equal(StickLightingPath.Aura, StickLightingLamps.WritePath(StickLightingPath.LampArray, StickLightingMode.Controller, false));
            Assert.Equal(StickLightingPath.LampArray, StickLightingLamps.WritePath(StickLightingPath.LampArray, StickLightingMode.Windows, false));
            // Windows may stop listing the device once Scarlett switched it off: still a Dynamic Lighting device.
            Assert.True(StickLightingLamps.OffersMode(StickLightingPath.Aura, switchedOff: true));
            Assert.Equal(StickLightingPath.Aura, StickLightingLamps.WritePath(StickLightingPath.Aura, StickLightingMode.Windows, true));
        }

        [Fact]
        public void TheDynamicLightingRowFollowsTheMode()
        {
            Assert.Equal(StickDynamicLightingRow.Switch, StickLightingLamps.DynamicLightingRow(StickLightingPath.LampArray, StickLightingMode.Controller, false));
            Assert.Equal(StickDynamicLightingRow.Holder, StickLightingLamps.DynamicLightingRow(StickLightingPath.LampArray, StickLightingMode.Windows, false));
            Assert.Equal(StickDynamicLightingRow.Switch, StickLightingLamps.DynamicLightingRow(StickLightingPath.Aura, StickLightingMode.Controller, true));
        }

        [Fact]
        public void OnTheControllerBrightnessFollowsAuraRules()
        {
            var controller = StickLightingLamps.WritePath(StickLightingPath.LampArray, StickLightingMode.Controller, false);
            var windows = StickLightingLamps.WritePath(StickLightingPath.LampArray, StickLightingMode.Windows, false);
            Assert.True(StickLightingLamps.BrightnessDims(controller, StickLightingReports.Static));
            Assert.True(StickLightingLamps.BrightnessDims(controller, StickLightingReports.Breathing));
            // The "dimmed by the controller" note shows again on the controller.
            Assert.False(StickLightingLamps.BrightnessDims(controller, StickLightingReports.ColourCycle));
            Assert.False(StickLightingLamps.BrightnessDims(controller, StickLightingReports.Rainbow));
            foreach (var effect in StickLightingReports.Effects)
                Assert.True(StickLightingLamps.BrightnessDims(windows, effect.Id));
        }

        [Fact]
        public void TheSwitchIsWantedOffOnlyOnTheControllerWithTheLightsSetAndScarletts()
        {
            Assert.True(StickLightingLamps.WantsSwitchOff(true, true, StickLightingPath.LampArray, StickLightingMode.Controller, false));
            // Nothing is touched before the user set the lights.
            Assert.False(StickLightingLamps.WantsSwitchOff(false, true, StickLightingPath.LampArray, StickLightingMode.Controller, false));
            // Another control app has the lights: put it back.
            Assert.False(StickLightingLamps.WantsSwitchOff(true, false, StickLightingPath.LampArray, StickLightingMode.Controller, true));
            // Through Windows: put it back.
            Assert.False(StickLightingLamps.WantsSwitchOff(true, true, StickLightingPath.LampArray, StickLightingMode.Windows, true));
            // Not a Dynamic Lighting device: nothing to switch.
            Assert.False(StickLightingLamps.WantsSwitchOff(true, true, StickLightingPath.Aura, StickLightingMode.Controller, false));
            // Switched off before and no longer listed: keep it off.
            Assert.True(StickLightingLamps.WantsSwitchOff(true, true, StickLightingPath.Aura, StickLightingMode.Controller, true));
        }

        // ── Windows' Dynamic Lighting switch ─────────────────────────────

        [Fact]
        public void TheDevicesKeyIsItsIdWithoutThePrefix()
        {
            Assert.Equal(AllyXKey, DynamicLightingSwitch.KeyNameFor(AllyXLampArrayId));
            Assert.Equal(AllyXKey, DynamicLightingSwitch.KeyNameFor(AllyXKey));
            Assert.Null(DynamicLightingSwitch.KeyNameFor(null));
            Assert.Null(DynamicLightingSwitch.KeyNameFor(@"\\?\"));
        }

        [Fact]
        public void TheControllersKeyIsFoundByIdThenByAsusVendor()
        {
            const string mouse = @"HID#VID_046D&PID_C33F&MI_00#7&1&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
            const string otherAsus = @"HID#VID_0B05&PID_19B6&MI_02#9&2&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
            // By the LampArray's id, whatever the case.
            Assert.Equal(AllyXKey.ToLowerInvariant(), DynamicLightingSwitch.DeviceKeyFor(AllyXLampArrayId, null, new[] { mouse, AllyXKey.ToLowerInvariant() }));
            // No id: the only ASUS key.
            Assert.Equal(AllyXKey, DynamicLightingSwitch.DeviceKeyFor(null, null, new[] { mouse, AllyXKey }));
            // No id and two of ASUS's: none, rather than a guess.
            Assert.Null(DynamicLightingSwitch.DeviceKeyFor(null, null, new[] { AllyXKey, otherAsus }));
            Assert.Null(DynamicLightingSwitch.DeviceKeyFor(null, null, new[] { mouse }));
            // The remembered key first, so the value Scarlett changed is the one put back.
            Assert.Equal(otherAsus, DynamicLightingSwitch.DeviceKeyFor(AllyXLampArrayId, otherAsus, new[] { AllyXKey, otherAsus }));
            // A remembered key that is gone: by id again.
            Assert.Equal(AllyXKey, DynamicLightingSwitch.DeviceKeyFor(AllyXLampArrayId, otherAsus, new[] { AllyXKey, mouse }));
        }

        [Fact]
        public void TurningOffRemembersTheOriginalButNeverScarlettsOwnZero()
        {
            int? remembered = null;
            Assert.Equal(0, DynamicLightingSwitch.TurnOff(1, ref remembered));
            Assert.Equal(1, remembered);
            // Already off (Scarlett's own 0 after a restart): nothing written, the original kept.
            Assert.Null(DynamicLightingSwitch.TurnOff(0, ref remembered));
            Assert.Equal(1, remembered);
            // The user had it off themselves: nothing to write or remember.
            int? none = null;
            Assert.Null(DynamicLightingSwitch.TurnOff(0, ref none));
            Assert.Null(none);
            // Turned back on by the user meanwhile: off again, the first original kept.
            Assert.Equal(0, DynamicLightingSwitch.TurnOff(1, ref remembered));
            Assert.Equal(1, remembered);
            // A missing value is remembered as missing.
            int? missing = null;
            Assert.Equal(0, DynamicLightingSwitch.TurnOff(DynamicLightingSwitch.NotSet, ref missing));
            Assert.Equal(DynamicLightingSwitch.NotSet, missing);
        }

        [Fact]
        public void RestoringPutsBackExactlyAndForgets()
        {
            int? remembered = 1;
            Assert.Equal(1, DynamicLightingSwitch.Restore(0, ref remembered));
            Assert.Null(remembered);
            // Nothing remembered: nothing to put back.
            Assert.Null(DynamicLightingSwitch.Restore(0, ref remembered));
            // A value that wasn't there is removed again.
            int? missing = DynamicLightingSwitch.NotSet;
            Assert.Equal(DynamicLightingSwitch.NotSet, DynamicLightingSwitch.Restore(0, ref missing));
            Assert.Null(missing);
        }

        [Fact]
        public void AValueTheUserChangedMeanwhileIsLeftAloneAndForgotten()
        {
            int? remembered = 1;
            Assert.Null(DynamicLightingSwitch.Restore(1, ref remembered));
            Assert.Null(remembered);
            int? removed = 1;
            Assert.Null(DynamicLightingSwitch.Restore(DynamicLightingSwitch.NotSet, ref removed));
            Assert.Null(removed);
        }

        [Fact]
        public void TheSwitchRowShowsTheValuesPlainly()
        {
            Assert.Equal(DynamicLightingShown.Unknown, DynamicLightingSwitch.Shown(null));
            Assert.Equal(DynamicLightingShown.Unknown, DynamicLightingSwitch.Shown(DynamicLightingValues.Absent));
            Assert.Equal(DynamicLightingShown.On, DynamicLightingSwitch.Shown(new DynamicLightingValues(true, AllyXKey, 1, 1)));
            Assert.Equal(DynamicLightingShown.On, DynamicLightingSwitch.Shown(new DynamicLightingValues(true, null, DynamicLightingSwitch.NotSet, 1)));
            Assert.Equal(DynamicLightingShown.OffForController, DynamicLightingSwitch.Shown(new DynamicLightingValues(true, AllyXKey, 0, 1)));
            Assert.Equal(DynamicLightingShown.Off, DynamicLightingSwitch.Shown(new DynamicLightingValues(true, AllyXKey, 0, 0)));
            Assert.Equal(DynamicLightingShown.Off, DynamicLightingSwitch.Shown(new DynamicLightingValues(true, AllyXKey, 1, 0)));
        }

        [Fact]
        public void TheSwitchNoteSaysWhatScarlettDid()
        {
            Assert.Equal(DynamicLightingNote.NotSetYet, DynamicLightingSwitch.NoteFor(false, DynamicLightingShown.On, false));
            Assert.Equal(DynamicLightingNote.ScarlettTurnedOff, DynamicLightingSwitch.NoteFor(true, DynamicLightingShown.OffForController, true));
            Assert.Equal(DynamicLightingNote.ScarlettTurnedOff, DynamicLightingSwitch.NoteFor(true, DynamicLightingShown.Off, true));
            // Off by the user's own choice: nothing to say.
            Assert.Equal(DynamicLightingNote.None, DynamicLightingSwitch.NoteFor(true, DynamicLightingShown.OffForController, false));
            Assert.Equal(DynamicLightingNote.StillOn, DynamicLightingSwitch.NoteFor(true, DynamicLightingShown.On, true));
            Assert.Equal(DynamicLightingNote.None, DynamicLightingSwitch.NoteFor(true, DynamicLightingShown.Unknown, false));
        }

        // ── Who may write the lights ────────────────────────────────────

        private static ControlAppState ArmouryCrate(bool running = false) =>
            new(ControlSoftware.ArmouryCrate, "Armoury Crate", true, running, Scripted: true, Maker: true);
        private static ControlAppState GHelper(bool running = false) =>
            new(ControlSoftware.GHelper, "G-Helper", true, running, Scripted: true);
        private static ControlAppState HandheldCompanion(bool running = false) =>
            new(ControlSoftware.HandheldCompanion, "Handheld Companion", running, running, Scripted: false);

        private static ControlAppState? HeldBy(bool scarlett, ControlAppState[] apps, string[]? kept = null) =>
            ControlSoftware.LightingHeldBy(ControlSoftware.Status(scarlett, apps, null, GHelperScripts.ModeGamepad, kept), GHelperScripts.ModeGamepad);

        [Fact]
        public void ScarlettInControlWithNothingElseRunningHasTheLights()
        {
            Assert.Null(HeldBy(true, new[] { ArmouryCrate(), GHelper(), HandheldCompanion() }));
        }

        [Fact]
        public void NotInControlTheLightsAreTheOwnersEvenWhenItIsNotRunning()
        {
            Assert.Equal(ControlSoftware.ArmouryCrate, HeldBy(false, new[] { ArmouryCrate(running: true), GHelper() })?.Id);
            Assert.Equal(ControlSoftware.ArmouryCrate, HeldBy(false, new[] { ArmouryCrate(), GHelper() })?.Id);
        }

        [Fact]
        public void AnyControlAppRunningBesideScarlettHasTheLights()
        {
            // Kept running (for its lighting, often) or not, and in a controller mode that leaves the controller alone.
            Assert.Equal(ControlSoftware.GHelper, HeldBy(true, new[] { ArmouryCrate(), GHelper(running: true) }, new[] { ControlSoftware.GHelper })?.Id);
            Assert.Equal(ControlSoftware.GHelper, HeldBy(true, new[] { ArmouryCrate(), GHelper(running: true) })?.Id);
            // Armoury Crate switched back on behind Scarlett's back.
            Assert.Equal(ControlSoftware.ArmouryCrate, HeldBy(true, new[] { ArmouryCrate(running: true), GHelper() })?.Id);
            Assert.Equal(ControlSoftware.HandheldCompanion, HeldBy(true, new[] { ArmouryCrate(), HandheldCompanion(running: true) })?.Id);
        }

        [Fact]
        public void LightingIsClaimedButNeverListedAsAConflict()
        {
            var gHelper = GHelper(running: true);
            Assert.True(ControlSoftware.Claims(gHelper, GHelperScripts.ModeGamepad).HasFlag(ControlResource.Lighting));
            var status = ControlSoftware.Status(true, new[] { ArmouryCrate(), gHelper }, null, GHelperScripts.ModeGamepad);
            Assert.DoesNotContain(status.Conflicts, conflict => conflict.Resource == ControlResource.Lighting);
        }
    }
}
