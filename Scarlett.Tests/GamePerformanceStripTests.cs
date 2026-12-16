using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The game page's Performance strip as a list (GamePerformanceStrip): which tiles show for each kind of device and
    /// each state of the game's preset, in their order, "Make one" first for a game without one, and the editor's row each
    /// opens at; and Home's Game preset button's rule (HomeViewModel.ShowsPresetButton).
    /// </summary>
    public sealed class GamePerformanceStripTests
    {
        private static readonly Game Hades = new() { Key = "steam:hades", Source = GameSource.Steam, SourceId = "1145360", Name = "Hades" };
        private static readonly Game Spotify = new() { Key = "app:spotify", Source = GameSource.Steam, SourceId = "spotify", Name = "Spotify", IsApp = true };

        /// <summary>A handheld Scarlett controls the power of, with every feature (an Ally, a Legion Go).</summary>
        private static GamePerformanceState Handheld(bool on = true, bool saved = true) =>
            new(Hades, InForce: true, On: on, Saved: saved, Power: true, FrameLimit: true, Display: true, Rsr: true, Fsr4: false,
                FrameGen: true, CpuBoost: true, Fan: true);

        /// <summary>A PC Scarlett doesn't control the power of: the display, and the frame rate limit its driver has.</summary>
        private static GamePerformanceState Pc(bool frameLimit = true) =>
            new(Hades, InForce: true, On: true, Saved: true, Power: false, FrameLimit: frameLimit, Display: true, Rsr: false, Fsr4: false,
                FrameGen: false, CpuBoost: false, Fan: false);

        private static (ContributionRegistry Registry, ContributionPoint<GamePerformanceTile<string>, GamePerformanceState> Point, List<string> Pressed) Registered()
        {
            var registry = new ContributionRegistry();
            var point = new ContributionPoint<GamePerformanceTile<string>, GamePerformanceState>(GamePerformanceStrip.PointId);
            var pressed = new List<string>();
            GamePerformanceTile<string> Tile(string id) => new(id, () => pressed.Add(id));
            GamePerformanceStrip.AddBuiltInTiles(registry, point, Tile(GamePerformanceStrip.Preset), Tile(GamePerformanceStrip.Battery),
                Tile(GamePerformanceStrip.Plugged), Tile(GamePerformanceStrip.FrameLimit), Tile(GamePerformanceStrip.Display),
                Tile(GamePerformanceStrip.Graphics), Tile(GamePerformanceStrip.FanCpu));
            return (registry, point, pressed);
        }

        private static string[] Shown(GamePerformanceState state)
        {
            var (registry, point, _) = Registered();
            return GamePerformanceStrip.Tiles(registry, point, state).Select(t => t.Id).ToArray();
        }

        [Fact]
        public void TheContractIdsNeverChange()
        {
            Assert.Equal("gamepage.performance.tile", GamePerformanceStrip.PointId);
            Assert.Equal(new[] { "preset", "battery", "plugged", "frameLimit", "display", "graphics", "fanCpu" },
                new[] { GamePerformanceStrip.Preset, GamePerformanceStrip.Battery, GamePerformanceStrip.Plugged, GamePerformanceStrip.FrameLimit,
                    GamePerformanceStrip.Display, GamePerformanceStrip.Graphics, GamePerformanceStrip.FanCpu });
        }

        [Fact]
        public void AHandheldShowsEveryTileInOrderAHundredApart()
        {
            Assert.Equal(new[] { "preset", "battery", "plugged", "frameLimit", "display", "graphics", "fanCpu" }, Shown(Handheld()));
            var (registry, point, _) = Registered();
            Assert.Equal(new[] { 100, 200, 300, 400, 500, 600, 700 }, registry.All(point).Select(c => c.Order));
        }

        [Fact]
        public void APcWithoutPowerControlShowsTheDisplayAndTheFrameLimitOnly()
        {
            Assert.Equal(new[] { "preset", "frameLimit", "display" }, Shown(Pc()));
            // A driver without a frame rate limit: the display alone besides the preset.
            Assert.Equal(new[] { "preset", "display" }, Shown(Pc(frameLimit: false)));
        }

        [Fact]
        public void ATileShowsOnlyWhereTheDeviceHasWhatItSets()
        {
            // Before the first read of what the device has: the power and the frame rate limit only.
            var unread = Handheld() with { Display = false, Rsr = false, Fsr4 = false, FrameGen = false, CpuBoost = false, Fan = false };
            Assert.Equal(new[] { "preset", "battery", "plugged", "frameLimit" }, Shown(unread));
            // Graphics with any one of RSR, FSR 4 or AFMF; Fan · CPU with either.
            Assert.Contains("graphics", Shown(unread with { Fsr4 = true }));
            Assert.Contains("fanCpu", Shown(unread with { CpuBoost = true }));
            Assert.Contains("fanCpu", Shown(unread with { Fan = true }));
        }

        [Fact]
        public void ThereIsNoStripWithoutAGameOrWherePresetsArentInForce()
        {
            Assert.Empty(Shown(GamePerformanceState.None));
            Assert.Empty(Shown(Handheld() with { Game = null }));
            // Another app controls performance (Armoury Crate, Legion Space): no strip.
            Assert.Empty(Shown(Handheld() with { InForce = false }));
            Assert.False((Handheld() with { InForce = false }).Shown);
        }

        [Fact]
        public void AGameWithoutAPresetMakesOneFirst()
        {
            var none = Handheld(on: false, saved: false);
            Assert.True(none.MakesOne);
            Assert.Equal("preset", Shown(none)[0]);
            // The other tiles still show, with the normal values.
            Assert.Equal(Shown(Handheld()), Shown(none));
            // A preset that is kept but off isn't made again: its tile is the switch.
            Assert.False(Handheld(on: false).MakesOne);
            Assert.False(Handheld().MakesOne);
        }

        [Fact]
        public void ATileOpensTheEditorAtItsRow()
        {
            var all = Handheld();
            Assert.Equal(PresetRow.Switch, GamePerformanceStrip.RowOf("preset", all));
            Assert.Equal(PresetRow.Battery, GamePerformanceStrip.RowOf("battery", all));
            Assert.Equal(PresetRow.Plugged, GamePerformanceStrip.RowOf("plugged", all));
            Assert.Equal(PresetRow.FrameLimit, GamePerformanceStrip.RowOf("frameLimit", all));
            Assert.Equal(PresetRow.Resolution, GamePerformanceStrip.RowOf("display", all));
            // The first row of a section the device has.
            Assert.Equal(PresetRow.Rsr, GamePerformanceStrip.RowOf("graphics", all));
            Assert.Equal(PresetRow.FrameGen, GamePerformanceStrip.RowOf("graphics", all with { Rsr = false }));
            Assert.Equal(PresetRow.Fsr4, GamePerformanceStrip.RowOf("graphics", all with { Rsr = false, Fsr4 = true }));
            Assert.Equal(PresetRow.CpuBoost, GamePerformanceStrip.RowOf("fanCpu", all));
            Assert.Equal(PresetRow.FanMode, GamePerformanceStrip.RowOf("fanCpu", all with { CpuBoost = false }));
            Assert.Null(GamePerformanceStrip.RowOf("plugin.tile", all));
        }

        [Fact]
        public void OnlyThePowerTilesSwitchTheirWay()
        {
            Assert.True(GamePerformanceStrip.IsPower("battery"));
            Assert.True(GamePerformanceStrip.IsPower("plugged"));
            Assert.All(new[] { "preset", "frameLimit", "display", "graphics", "fanCpu" }, id => Assert.False(GamePerformanceStrip.IsPower(id)));
        }

        [Fact]
        public void APluginsTileGoesBetweenTwoAndATileCarriesWhatAPressDoes()
        {
            var (registry, point, pressed) = Registered();
            Assert.True(registry.Add(point, "example.thermals", new GamePerformanceTile<string>("thermals", () => pressed.Add("thermals")), 650,
                state => state.Power, owner: "example.plugin"));
            var tiles = GamePerformanceStrip.Tiles(registry, point, Handheld());
            Assert.Equal(new[] { "preset", "battery", "plugged", "frameLimit", "display", "graphics", "example.thermals", "fanCpu" }, tiles.Select(t => t.Id));
            Assert.DoesNotContain("example.thermals", GamePerformanceStrip.Tiles(registry, point, Pc()).Select(t => t.Id));
            foreach (var (_, press) in tiles) press();
            Assert.Equal(new[] { "preset", "battery", "plugged", "frameLimit", "display", "graphics", "thermals", "fanCpu" }, pressed);
        }

        [Fact]
        public void HomesPresetButtonShowsOnlyForAGameWithItsPresetOnWherePresetsAreInForce()
        {
            Assert.True(HomeViewModel.ShowsPresetButton(Hades, presetOn: true, presetsInForce: true));
            Assert.False(HomeViewModel.ShowsPresetButton(Hades, presetOn: false, presetsInForce: true));
            Assert.False(HomeViewModel.ShowsPresetButton(Hades, presetOn: true, presetsInForce: false));
            // The Full library tile, and an app.
            Assert.False(HomeViewModel.ShowsPresetButton(null, presetOn: true, presetsInForce: true));
            Assert.False(HomeViewModel.ShowsPresetButton(Spotify, presetOn: true, presetsInForce: true));
        }
    }
}
