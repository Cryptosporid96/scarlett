using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public class GamePresetRulesTests
    {
        private static PresetValues Normal() => new()
        {
            Width = 1920, Height = 1200, RefreshRate = 144, Rsr = false, RsrSharpness = 40, Fsr4 = false, FrameGen = false,
            CpuBoost = true, FanMode = "auto",
        };

        [Fact]
        public void TheFirstTimeOnIsACopyOfWhatIsInUse()
        {
            var now = Normal();
            var (preset, isNew) = GamePresetRules.TurnOn(null, () => GamePresetRules.StartFrom(now, 15, 25, 60));
            Assert.True(isNew);
            Assert.True(preset.On);
            Assert.Equal((15, 25, 60), (preset.WattsBattery, preset.WattsPlugged, preset.FrameLimit));
            Assert.Equal(1920, preset.Values.Width);
            // A copy: what changes later in the normal settings doesn't reach it.
            now.Width = 1280;
            Assert.Equal(1920, preset.Values.Width);
            // Turning nothing on changes nothing: the target is what the device has.
            Assert.True(GamePresetRules.IsEmpty(GamePresetRules.Changes(GamePresetRules.Target(preset.Values, Normal()), Normal())));
        }

        [Fact]
        public void ANewPresetCopiesTheNormalWaysOfControl()
        {
            var preset = GamePresetRules.StartFrom(Normal(), 15, 25, 60, "battery", "dynamic", 45, 0);
            Assert.Equal("battery", preset.WayBattery);
            Assert.Equal("dynamic", preset.WayPlugged);
            Assert.Equal((45, 0), (preset.DynamicFpsBattery, preset.DynamicFpsPlugged));
            // Without them (settings from before the ways): Manual, no target chosen.
            var old = GamePresetRules.StartFrom(Normal(), 15, 25, 60);
            Assert.Null(old.WayBattery);
            Assert.Null(old.WayPlugged);
            Assert.Equal((0, 0), (old.DynamicFpsBattery, old.DynamicFpsPlugged));
        }

        [Fact]
        public void LaterTurningItOnBringsTheSavedPresetBack()
        {
            var saved = new GamePreset { On = false, WattsBattery = 8, Values = new PresetValues { RefreshRate = 60 } };
            var (preset, isNew) = GamePresetRules.TurnOn(saved, () => throw new System.InvalidOperationException("not started again"));
            Assert.False(isNew);
            Assert.Same(saved, preset);
            Assert.True(preset.On);
            Assert.Equal(8, preset.WattsBattery);
            Assert.Equal(60, preset.Values.RefreshRate);
        }

        [Fact]
        public void OffItsLimitsDoNotApplyButAreKept()
        {
            var preset = new GamePreset { On = true, WattsBattery = 12, WattsPlugged = -1, FrameLimit = 40 };
            Assert.Equal(12, GamePresetRules.Watts(preset, plugged: false));
            Assert.Equal(-1, GamePresetRules.Watts(preset, plugged: true));
            Assert.Equal(40, GamePresetRules.FrameLimit(preset));
            preset.On = false;
            Assert.Equal(-1, GamePresetRules.Watts(preset, plugged: false));
            Assert.Null(GamePresetRules.FrameLimit(preset));
            Assert.Equal(12, preset.WattsBattery);
            Assert.Equal(-1, GamePresetRules.Watts(null, plugged: false));
            Assert.Null(GamePresetRules.FrameLimit(null));
        }

        [Fact]
        public void APresetIsInForceOnlyForTheRunningGameUnderScarlettControl()
        {
            var on = new GamePreset { On = true };
            Assert.Equal("g1", GamePresetRules.Wanted(true, "g1", on));
            Assert.Null(GamePresetRules.Wanted(false, "g1", on));
            Assert.Null(GamePresetRules.Wanted(true, null, on));
            Assert.Null(GamePresetRules.Wanted(true, "g1", new GamePreset { On = false }));
            Assert.Null(GamePresetRules.Wanted(true, "g1", null));
        }

        [Theory]
        // Scarlett controls performance: presets while it has the controls, not while another app has them.
        [InlineData(true, true, true)]
        [InlineData(true, false, false)]
        // A PC without power control (a living-room PC): presets always, holding its display and frame rate limit.
        [InlineData(false, false, true)]
        [InlineData(false, true, true)]
        public void PresetsAreInForceWhereScarlettHasTheControlsOrThereAreNone(bool powerSupported, bool scarlettControl, bool inForce)
        {
            Assert.Equal(inForce, GamePresetRules.InForceHere(powerSupported, scarlettControl));
        }

        [Fact]
        public void TheNormalSettingsAreTheOnesKeptWhileAPresetIsInForce()
        {
            var kept = Normal();
            var live = new PresetValues { Width = 1280, Height = 800 };
            Assert.Same(kept, GamePresetRules.Normal("g1", kept, live));
            Assert.Same(live, GamePresetRules.Normal(null, kept, live));
            Assert.Same(live, GamePresetRules.Normal("g1", null, live));
        }

        [Fact]
        public void TheTargetTakesThePresetsValuesAndTheNormalOnesElsewhere()
        {
            var preset = new PresetValues { Width = 1280, RefreshRate = 60, Rsr = true, FanMode = "quiet" };
            var target = GamePresetRules.Target(preset, Normal());
            // The resolution only with both width and height held.
            Assert.Equal((1920, 1200), (target.Width, target.Height));
            Assert.Equal(60, target.RefreshRate);
            Assert.True(target.Rsr);
            Assert.Equal(40, target.RsrSharpness);
            Assert.True(target.CpuBoost);
            Assert.Equal("quiet", target.FanMode);
            preset.Height = 800;
            Assert.Equal((1280, 800), (GamePresetRules.Target(preset, Normal()).Width, GamePresetRules.Target(preset, Normal()).Height));
            // No preset: the normal settings, as a copy.
            var back = GamePresetRules.Target(null, Normal());
            Assert.Equal(144, back.RefreshRate);
        }

        [Fact]
        public void OnlyWhatDiffersAndCanBeReadIsWritten()
        {
            var target = Normal();
            target.RefreshRate = 60;
            target.Rsr = true;
            target.RsrSharpness = 70;
            target.FanMode = "quiet";
            var live = Normal();
            live.CpuBoost = null; // out of Scarlett's hands: not read, so not written
            target.CpuBoost = false;
            var changes = GamePresetRules.Changes(target, live);
            Assert.Null(changes.Width);
            Assert.Null(changes.Height);
            Assert.Equal(60, changes.RefreshRate);
            Assert.True(changes.Rsr);
            Assert.Equal(70, changes.RsrSharpness);
            Assert.Null(changes.Fsr4);
            Assert.Null(changes.CpuBoost);
            Assert.Equal("quiet", changes.FanMode);
            // RSR going off: its sharpness isn't written.
            var off = Normal();
            off.RsrSharpness = 10;
            live.Rsr = true;
            var c2 = GamePresetRules.Changes(off, live);
            Assert.False(c2.Rsr);
            Assert.Null(c2.RsrSharpness);
            // A new resolution is written whole.
            var res = Normal();
            res.Width = 1280;
            res.Height = 800;
            var c3 = GamePresetRules.Changes(res, Normal());
            Assert.Equal((1280, 800), (c3.Width, c3.Height));
            Assert.True(GamePresetRules.IsEmpty(GamePresetRules.Changes(Normal(), Normal())));
        }

        [Fact]
        public void AChangeIsKeptForTheSettingItChanged()
        {
            var values = new PresetValues { RefreshRate = 144, Rsr = false, FanMode = "auto" };
            var live = new PresetValues { Width = 1280, Height = 800, RefreshRate = 60, Rsr = true, FanMode = null };
            var next = GamePresetRules.With(values, PresetPart.RefreshRate | PresetPart.FanMode, live);
            Assert.Equal(60, next.RefreshRate);
            Assert.False(next.Rsr);               // not changed
            Assert.Equal("auto", next.FanMode);   // couldn't be read: kept
            Assert.Null(next.Width);
            Assert.Equal(144, values.RefreshRate); // the original is left as it was
            var resized = GamePresetRules.With(values, PresetPart.Resolution, live);
            Assert.Equal((1280, 800), (resized.Width, resized.Height));
        }

        [Fact]
        public void TheWidgetTurnsItOffWithTheNormalLimitForBothSources()
        {
            Assert.True(GamePresetRules.OffByWatts(new GamePreset { On = true, WattsBattery = -1, WattsPlugged = -1 }));
            Assert.False(GamePresetRules.OffByWatts(new GamePreset { On = true, WattsBattery = 0, WattsPlugged = -1 }));
            Assert.False(GamePresetRules.OffByWatts(new GamePreset { On = false, WattsBattery = -1, WattsPlugged = -1 }));
            Assert.False(GamePresetRules.OffByWatts(null));
        }

        [Fact]
        public void EarlierPowerProfilesBecomePresetsThatAreOn()
        {
            var battery = new Dictionary<string, int> { ["a"] = 10, ["b"] = -1, ["c"] = 12, ["d"] = -1 };
            var plugged = new Dictionary<string, int> { ["a"] = 20, ["e"] = 0 };
            var fps = new Dictionary<string, int> { ["a"] = 45, ["c"] = 30 };
            var existing = new Dictionary<string, GamePreset> { ["c"] = new GamePreset { On = false } };
            var added = GamePresetRules.FromProfiles(battery, plugged, fps, existing, Normal());
            Assert.Equal(new[] { "a", "e" }, new List<string>(added.Keys).ToArray());
            Assert.True(added["a"].On);
            Assert.Equal((10, 20, 45), (added["a"].WattsBattery, added["a"].WattsPlugged, added["a"].FrameLimit));
            Assert.Equal((-1, 0), (added["e"].WattsBattery, added["e"].WattsPlugged));
            Assert.Null(added["e"].FrameLimit);
            Assert.Equal(144, added["e"].Values.RefreshRate);
        }

        [Fact]
        public void TheLogSaysWhatIsHeld()
        {
            Assert.Equal("nothing", GamePresetRules.Describe(new PresetValues()));
            Assert.Equal("1920×1200 144 Hz RSR off (40) FSR 4 off AFMF off boost on fans auto", GamePresetRules.Describe(Normal()));
        }
    }
}
