using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Editing a game's preset from Home (GamePresetEdits), and the write queue's "again" for a preset in force.</summary>
    public class GamePresetEditsTests
    {
        private static PresetValues Normal() => new()
        {
            Width = 1920, Height = 1200, RefreshRate = 144, Rsr = false, RsrSharpness = 40, Fsr4 = false, FrameGen = false,
            CpuBoost = true, FanMode = "auto",
        };

        private static GamePreset Start() => GamePresetRules.StartFrom(Normal(), 15, 25, 60, "dynamic", null, 45, 0);

        private static readonly List<(int W, int H, int Hz)> Modes = new()
        {
            (1920, 1200, 144), (1920, 1200, 60), (1280, 800, 144), (1280, 800, 60), (1024, 768, 60), (800, 600, 60),
        };

        private static PresetChoices Everything() => new(Modes, true, true, true, true, new[] { "quiet", "auto", "turbo" });

        // ── The first change ────────────────────────────────────────

        [Fact]
        public void TheFirstChangeTurnsANewPresetOnAsACopyOfTheNormalSettings()
        {
            var (preset, turnedOn) = GamePresetEdits.ForChange(null, Start);
            Assert.True(turnedOn);
            Assert.True(preset.On);
            // The change itself, on top of the copy: only it differs.
            preset.Values.RefreshRate = 60;
            Assert.Equal((15, 25, 60), (preset.WattsBattery, preset.WattsPlugged, preset.FrameLimit));
            Assert.Equal(("dynamic", 45), (preset.WayBattery, preset.DynamicFpsBattery));
            var target = GamePresetRules.Target(preset.Values, Normal());
            var changes = GamePresetRules.Changes(target, Normal());
            Assert.Equal(60, changes.RefreshRate);
            Assert.Null(changes.Width);
            Assert.Null(changes.Fsr4);
        }

        [Fact]
        public void AChangeToAPresetThatIsOffTurnsTheSavedOneBack()
        {
            var saved = new GamePreset { On = false, WattsBattery = 9, Values = new PresetValues { RefreshRate = 60 } };
            var (preset, turnedOn) = GamePresetEdits.ForChange(saved, () => throw new InvalidOperationException("not made again"));
            Assert.True(turnedOn);
            Assert.Same(saved, preset);
            Assert.Equal(9, preset.WattsBattery);
            // One that is on already: not turned on by the change, so nothing is said.
            var (same, again) = GamePresetEdits.ForChange(saved, () => throw new InvalidOperationException());
            Assert.False(again);
            Assert.Same(saved, same);
        }

        // ── Use normal ──────────────────────────────────────────────

        [Fact]
        public void UseNormalMakesEveryRowFollowTheNormalSetting()
        {
            foreach (var row in GamePresetEdits.ValueRows)
            {
                var preset = Start();
                Assert.False(GamePresetEdits.Follows(preset, row)); // a copy holds its own values
                GamePresetEdits.UseNormal(preset, row);
                Assert.True(GamePresetEdits.Follows(preset, row), row.ToString());
                // Only that row.
                foreach (var other in GamePresetEdits.ValueRows.Where(o => o != row))
                    Assert.False(GamePresetEdits.Follows(preset, other), $"{row} made {other} follow");
            }
            // Rows that aren't settings never follow.
            Assert.False(GamePresetEdits.Follows(Start(), PresetRow.Switch));
            Assert.False(GamePresetEdits.Follows(Start(), PresetRow.Reset));
        }

        [Fact]
        public void ValuesFollowingNormalPutTheNormalOnesInForce()
        {
            var preset = Start();
            preset.Values.RefreshRate = 60;
            preset.Values.Fsr4 = true;
            GamePresetEdits.UseNormal(preset, PresetRow.RefreshRate);
            GamePresetEdits.UseNormal(preset, PresetRow.Resolution);
            var normal = Normal();
            normal.RefreshRate = 120;
            normal.Width = 1280;
            normal.Height = 800;
            var target = GamePresetRules.Target(preset.Values, normal);
            Assert.Equal((1280, 800, 120), (target.Width, target.Height, target.RefreshRate));
            Assert.True(target.Fsr4); // its own value stays
            // The frame rate limit: null is the normal one.
            GamePresetEdits.UseNormal(preset, PresetRow.FrameLimit);
            Assert.Null(GamePresetRules.FrameLimit(preset));
        }

        [Fact]
        public void PowerRowsFollowTheNormalWayTargetAndLimit()
        {
            var preset = Start(); // its own: Dynamic 45 fps on battery, 15 W; Manual 25 W plugged in
            GamePresetEdits.UseNormal(preset, PresetRow.Battery);
            Assert.True(preset.NormalPowerBattery);
            Assert.Equal(-1, preset.WattsBattery);
            Assert.Equal(-1, GamePresetRules.Watts(preset, plugged: false)); // the normal limit applies

            // The normal ways and targets are copied in (DynamicPowerControl reads the preset's fields).
            Assert.True(GamePresetEdits.FollowNormalPower(preset, "battery", "dynamic", 50, 60));
            Assert.Equal(("battery", 50), (preset.WayBattery, preset.DynamicFpsBattery));
            // Plugged in has its own: untouched.
            Assert.Equal((null, 0, 25), (preset.WayPlugged, preset.DynamicFpsPlugged, preset.WattsPlugged));
            // Nothing new: nothing changes.
            Assert.False(GamePresetEdits.FollowNormalPower(preset, "battery", "dynamic", 50, 60));
            // The normal way changes: the preset follows.
            Assert.True(GamePresetEdits.FollowNormalPower(preset, null, "dynamic", 50, 60));
            Assert.Null(preset.WayBattery);

            var view = GamePresetEdits.PowerOf(preset, plugged: false, "dynamic", 55, 13);
            Assert.Equal(new PowerView(PowerWay.Dynamic, 13, 55, 0, true), view);
            var own = GamePresetEdits.PowerOf(preset, plugged: true, "dynamic", 55, 13);
            Assert.Equal(new PowerView(PowerWay.Manual, 25, 0, 0, false), own);
        }

        [Fact]
        public void AChangeToAPowerRowThatFollowsKeepsWhatItFollowedAndStopsFollowing()
        {
            var preset = Start();
            GamePresetEdits.UseNormal(preset, PresetRow.Battery);
            GamePresetEdits.FollowNormalPower(preset, "dynamic", null, 50, 0);
            GamePresetEdits.OwnPower(preset, plugged: false, normalWatts: 13);
            Assert.False(preset.NormalPowerBattery);
            // What it followed is now its own: only the change made after differs.
            Assert.Equal(("dynamic", 50, 13), (preset.WayBattery, preset.DynamicFpsBattery, preset.WattsBattery));
            // No longer followed: a later normal change doesn't reach it.
            Assert.False(GamePresetEdits.FollowNormalPower(preset, null, null, 30, 0));
            Assert.Equal("dynamic", preset.WayBattery);
            // A row with its own values is left as it is.
            GamePresetEdits.OwnPower(preset, plugged: true, normalWatts: 99);
            Assert.Equal(25, preset.WattsPlugged);
        }

        [Fact]
        public void BatteryLifeIsNeverPluggedIn()
        {
            var preset = Start();
            preset.WayPlugged = PowerWays.BatteryId;
            Assert.Equal(PowerWay.Manual, GamePresetEdits.PowerOf(preset, plugged: true, null, 0, 20).Way);
            preset.NormalPowerPlugged = true;
            Assert.Equal(PowerWay.Manual, GamePresetEdits.PowerOf(preset, plugged: true, PowerWays.BatteryId, 0, 20).Way);
        }

        // ── Copy and reset ──────────────────────────────────────────

        [Fact]
        public void ACopyIsOnAndHasItsOwnValues()
        {
            var source = Start();
            source.On = false;
            source.PlayMinutes = 120;
            source.NormalPowerPlugged = true;
            var copy = GamePresetEdits.CopyOf(source);
            Assert.True(copy.On);
            Assert.Equal((15, 25, 60, 120, true), (copy.WattsBattery, copy.WattsPlugged, copy.FrameLimit, copy.PlayMinutes, copy.NormalPowerPlugged));
            Assert.Equal(("dynamic", 45), (copy.WayBattery, copy.DynamicFpsBattery));
            // Not shared: a change to one doesn't reach the other.
            copy.Values.RefreshRate = 60;
            Assert.Equal(144, source.Values.RefreshRate);
            Assert.False(source.On);
        }

        [Fact]
        public void ResetMakesEveryRowFollowAndKeepsItOn()
        {
            var preset = Start();
            preset.PlayMinutes = 90;
            GamePresetEdits.Reset(preset);
            Assert.True(preset.On);
            Assert.All(GamePresetEdits.ValueRows, row => Assert.True(GamePresetEdits.Follows(preset, row), row.ToString()));
            Assert.Equal(0, preset.PlayMinutes);
            Assert.True(GamePresetRules.IsEmpty(preset.Values));
            // In force, it is the normal settings exactly.
            Assert.True(GamePresetRules.IsEmpty(GamePresetRules.Changes(GamePresetRules.Target(preset.Values, Normal()), Normal())));
            var off = Start();
            off.On = false;
            GamePresetEdits.Reset(off);
            Assert.False(off.On);
        }

        // ── Battery life's play time ────────────────────────────────

        [Fact]
        public void PlayTimeStepsByAQuarterHourInsideHalfAnHourToTenHours()
        {
            Assert.Equal(180, GamePresetEdits.StepPlayTime(0, +1)); // none chosen: 3 h
            Assert.Equal(180, GamePresetEdits.StepPlayTime(0, -1));
            Assert.Equal(195, GamePresetEdits.StepPlayTime(180, +1));
            Assert.Equal(165, GamePresetEdits.StepPlayTime(180, -1));
            Assert.Equal(30, GamePresetEdits.StepPlayTime(30, -1)); // the shortest
            Assert.Equal(600, GamePresetEdits.StepPlayTime(600, +1)); // the longest
            // Off a mark: to the next mark that way.
            Assert.Equal(105, GamePresetEdits.StepPlayTime(100, +1));
            Assert.Equal(90, GamePresetEdits.StepPlayTime(100, -1));
        }

        [Fact]
        public void PlayTimeSetsTheEndTimeOnlyForBatteryLifeOfItsOwn()
        {
            var preset = Start();
            preset.WayBattery = PowerWays.BatteryId;
            preset.PlayMinutes = 180;
            Assert.Equal(TimeSpan.FromHours(3), GamePresetEdits.PlayTimeAtLaunch(preset, control: true));
            // Not without Scarlett's power control, a play time, its preset on, or its own way.
            Assert.Null(GamePresetEdits.PlayTimeAtLaunch(preset, control: false));
            Assert.Null(GamePresetEdits.PlayTimeAtLaunch(null, control: true));
            preset.On = false;
            Assert.Null(GamePresetEdits.PlayTimeAtLaunch(preset, control: true));
            preset.On = true;
            preset.NormalPowerBattery = true;
            Assert.Null(GamePresetEdits.PlayTimeAtLaunch(preset, control: true));
            preset.NormalPowerBattery = false;
            preset.WayBattery = PowerWays.DynamicId;
            Assert.Null(GamePresetEdits.PlayTimeAtLaunch(preset, control: true));
            preset.WayBattery = PowerWays.BatteryId;
            preset.PlayMinutes = 0;
            Assert.Null(GamePresetEdits.PlayTimeAtLaunch(preset, control: true));
            // A time saved outside the range (an edited settings file) is kept inside it.
            preset.PlayMinutes = 5000;
            Assert.Equal(TimeSpan.FromMinutes(600), GamePresetEdits.PlayTimeAtLaunch(preset, control: true));
        }

        // ── What the device has ─────────────────────────────────────

        [Fact]
        public void ValuesTheDeviceDoesNotHaveFallBackToTheNormalOnes()
        {
            var preset = new PresetValues
            {
                Width = 2560, Height = 1600, RefreshRate = 165, Rsr = true, RsrSharpness = 60, Fsr4 = true, FrameGen = true,
                CpuBoost = false, FanMode = "whisper",
            };
            var nothing = new PresetChoices(Modes, false, false, false, false, null);
            var usable = GamePresetEdits.Usable(preset, nothing, Normal());
            Assert.True(GamePresetRules.IsEmpty(usable));
            // In force: the normal settings, nothing written.
            Assert.True(GamePresetRules.IsEmpty(GamePresetRules.Changes(GamePresetRules.Target(usable, Normal()), Normal())));
            // The preset itself is left as it was (the device may have them again later).
            Assert.Equal(2560, preset.Width);
            // A fan mode id this device lacks, among those it has.
            Assert.Null(GamePresetEdits.Usable(preset, Everything(), Normal()).FanMode);
        }

        [Fact]
        public void ARefreshRateIsCheckedAtTheResolutionUsed()
        {
            var choices = Everything();
            // 144 Hz at 1280×800: listed.
            var ok = GamePresetEdits.Usable(new PresetValues { Width = 1280, Height = 800, RefreshRate = 144 }, choices, Normal());
            Assert.Equal((1280, 800, 144), (ok.Width, ok.Height, ok.RefreshRate));
            // 144 Hz at 1024×768: not listed there; the resolution stays.
            var no = GamePresetEdits.Usable(new PresetValues { Width = 1024, Height = 768, RefreshRate = 144 }, choices, Normal());
            Assert.Equal((1024, 768, (int?)null), (no.Width, no.Height, no.RefreshRate));
            // The preset follows the normal resolution: checked at the normal one.
            var normalRes = GamePresetEdits.Usable(new PresetValues { RefreshRate = 60 }, choices, Normal());
            Assert.Equal(60, normalRes.RefreshRate);
            // Modes that couldn't be read: the display values are kept.
            var unknown = GamePresetEdits.Usable(new PresetValues { Width = 4000, Height = 3000, RefreshRate = 999 }, choices with { Modes = null }, Normal());
            Assert.Equal((4000, 3000, 999), (unknown.Width, unknown.Height, unknown.RefreshRate));
            // A half resolution (a hand-edited file) never throws and is dropped.
            var half = GamePresetEdits.Usable(new PresetValues { Width = 1280 }, choices, null);
            Assert.Null(half.Width);
        }

        [Fact]
        public void DynamicsHighestFollowsThePresetsOwnLimitAndRefreshRate()
        {
            var preset = Start(); // its own limit: 60
            Assert.Equal(60, GamePresetEdits.DynamicHighest(preset, defaultLimit: 0, driverLimit: 0, refreshHz: 144));
            preset.FrameLimit = 0; // off: the refresh rate it plays at
            Assert.Equal(144, GamePresetEdits.DynamicHighest(preset, 0, 0, 144));
            preset.FrameLimit = null; // the normal limit
            Assert.Equal(40, GamePresetEdits.DynamicHighest(preset, 40, 0, 144));
            // None chosen in Scarlett yet: the driver's own.
            Assert.Equal(50, GamePresetEdits.DynamicHighest(preset, null, 50, 144));
            // A target saved above it is shown and used at the highest.
            Assert.Equal(40, DynamicTarget.Effective(90, 40, 144));
        }

        [Fact]
        public void TheEditorStepsThroughWhatTheDisplayLists()
        {
            var resolutions = GamePresetEdits.Resolutions(Modes, 1920, 1200);
            // The normal shape only (16:10), smallest first; 800×600 and 1024×768 are 4:3.
            Assert.Equal(new[] { (1280, 800), (1920, 1200) }, resolutions);
            Assert.Equal((1920, 1200), GamePresetEdits.Stepped(resolutions, (1280, 800), +1));
            Assert.Equal((1920, 1200), GamePresetEdits.Stepped(resolutions, (1920, 1200), +1)); // the end stops
            Assert.Equal(new[] { 60, 144 }, GamePresetEdits.Rates(Modes, 1280, 800));
            Assert.Equal(new[] { 60 }, GamePresetEdits.Rates(Modes, 1024, 768));
            // A value not in the list steps to the nearest on that side.
            Assert.Equal(144, GamePresetEdits.Stepped(new[] { 60, 144 }, 120, +1));
            Assert.Equal(60, GamePresetEdits.Stepped(new[] { 60, 144 }, 120, -1));
            Assert.Equal(7, GamePresetEdits.Stepped(Array.Empty<int>(), 7, +1));
            // Frame rate limits: the in-game menu's steps.
            var limits = FrameRateLimits.Steps(0, 0, 144, 0);
            Assert.Equal(30, GamePresetEdits.Stepped(limits, 0, +1));
        }

        // ── Summary ─────────────────────────────────────────────────

        [Fact]
        public void TheSummaryNamesThePowerAndWhatDiffersFromNormal()
        {
            var preset = Start();
            preset.Values.RefreshRate = 60;
            preset.Values.Fsr4 = true;
            var battery = GamePresetEdits.PowerOf(preset, false, null, 0, 15);
            var plugged = GamePresetEdits.PowerOf(preset, true, null, 0, 15);
            var parts = GamePresetEdits.Summary(preset, GamePresetEdits.Usable(preset.Values, Everything(), Normal()), Normal(), 60, battery, plugged, power: true);
            Assert.Equal(new[] { SummaryKind.Power, SummaryKind.Power, SummaryKind.RefreshRate, SummaryKind.Fsr4 }, parts.Select(p => p.Kind));
            Assert.Equal((PowerWay.Dynamic, false), (parts[0].Power.Way, parts[0].Plugged));
            Assert.Equal((PowerWay.Manual, 25, true), (parts[1].Power.Way, parts[1].Power.Watts, parts[1].Plugged));
            Assert.Equal(60, parts[2].Number);
            Assert.True(parts[3].On);
            // Without power control: only what differs; the same power on both sources is named once.
            var none = GamePresetEdits.Summary(Start(), Normal(), Normal(), 60, battery, battery, power: false);
            Assert.Empty(none);
            var once = GamePresetEdits.Summary(Start(), Normal(), Normal(), 60, battery, battery, power: true);
            Assert.Single(once);
        }

        // ── Writing a preset in force again ─────────────────────────

        [Fact]
        public void APresetInForceEditedFromHomeIsWrittenAgain()
        {
            var queue = new PresetWriteQueue<int>("game", known: true);
            Assert.False(queue.Request("game", 1)); // what is in force: nothing
            Assert.True(queue.Request("game", 2, again: true)); // edited: written once more
            Assert.True(queue.TakeNext(out var key, out var job));
            Assert.Equal(("game", 2), (key, job));
            // Edited again during that write: once more after it.
            Assert.False(queue.Request("game", 3, again: true));
            Assert.True(queue.TakeNext(out key, out job));
            Assert.Equal(("game", 3), (key, job));
            Assert.False(queue.TakeNext(out _, out _));
        }
    }
}
