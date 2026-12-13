using Scarlett.Surfaces;
using System.Text.Json.Nodes;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The menu's reads of the ways of control (Dynamic, Battery life) from Command Center's state.</summary>
    public sealed class GameMenuWayTests
    {
        // A state as the bridge writes it: the default's and the game's way per source, whether the ways may use frame
        // times and, while a way is on, "dyn".
        private static JsonObject State(string? defaultBattery = null, string? gameBattery = null, bool game = false, bool preset = false,
            string src = "battery", bool frames = true, bool? scarlett = true, JsonObject? dyn = null)
        {
            var way = new JsonObject { ["default"] = new JsonObject { ["battery"] = defaultBattery, ["plugged"] = "manual" } };
            if (game) way["game"] = new JsonObject { ["battery"] = gameBattery, ["plugged"] = "manual" };
            var st = new JsonObject
            {
                ["scarlett"] = scarlett,
                ["src"] = src,
                ["watts"] = new JsonObject { ["way"] = way, ["frames"] = frames },
                ["disp"] = new JsonObject { ["hz"] = 120 },
                ["dyn"] = dyn,
            };
            if (game)
            {
                st["game"] = new JsonObject { ["key"] = "g", ["name"] = "G" };
                st["preset"] = new JsonObject { ["on"] = preset };
            }
            return st;
        }

        [Fact]
        public void WayIsTheProfileInUse()
        {
            Assert.Equal("dynamic", GameMenuState.MenuWay(State(defaultBattery: "dynamic")));
            Assert.Equal("battery", GameMenuState.MenuWay(State(defaultBattery: "battery")));
            // A game with its preset on has its own; with it off the default applies.
            Assert.Equal("battery", GameMenuState.MenuWay(State(defaultBattery: "dynamic", gameBattery: "battery", game: true, preset: true)));
            Assert.Equal("dynamic", GameMenuState.MenuWay(State(defaultBattery: "dynamic", gameBattery: "battery", game: true, preset: false)));
            // The other power source's.
            Assert.Equal("manual", GameMenuState.MenuWay(State(defaultBattery: "dynamic", src: "plugged")));
        }

        [Fact]
        public void WayIsManualWhenUnknownMissingOrNotOurs()
        {
            Assert.Equal("manual", GameMenuState.MenuWay(new JsonObject()));
            Assert.Equal("manual", GameMenuState.MenuWay(State()));
            Assert.Equal("manual", GameMenuState.MenuWay(State(defaultBattery: "turbo")));
            Assert.Equal("manual", GameMenuState.MenuWay(State(defaultBattery: "dynamic", scarlett: false)));
            Assert.Equal("dynamic", GameMenuState.MenuDefaultWay(State(defaultBattery: "dynamic"), "battery"));
            Assert.Equal("manual", GameMenuState.MenuDefaultWay(State(defaultBattery: "dynamic"), "plugged"));
        }

        [Fact]
        public void FramesReadableOnlyWhenSetUp()
        {
            Assert.True(GameMenuState.MenuFramesReadable(State()));
            Assert.False(GameMenuState.MenuFramesReadable(State(frames: false)));
            // The frame counter's own status doesn't decide: on a safe start it is set up, and the ways still get no frames.
            var safeStart = State(frames: false);
            safeStart["ov"] = new JsonObject { ["fps"] = "ok" };
            Assert.False(GameMenuState.MenuFramesReadable(safeStart));
            Assert.False(GameMenuState.MenuFramesReadable(new JsonObject()));
        }

        [Fact]
        public void NextWayFollowsWhatIsOffered()
        {
            Assert.Equal("dynamic", GameMenuState.MenuNextWay(State()));
            Assert.Equal("battery", GameMenuState.MenuNextWay(State(defaultBattery: "dynamic")));
            Assert.Equal("manual", GameMenuState.MenuNextWay(State(defaultBattery: "battery")));
            // Plugged in Battery life is skipped; without the frame counter Dynamic is.
            Assert.Equal("dynamic", GameMenuState.MenuNextWay(State(src: "plugged")));
            Assert.Equal("battery", GameMenuState.MenuNextWay(State(frames: false)));
            // Nothing to switch to: the way in use.
            Assert.Equal("manual", GameMenuState.MenuNextWay(State(src: "plugged", frames: false)));
        }

        [Fact]
        public void DynFpsStepsInsideItsRange()
        {
            var st = State(defaultBattery: "dynamic", dyn: new JsonObject { ["way"] = "dynamic", ["fps"] = 60, ["fpsMax"] = 62 });
            Assert.Equal(55, GameMenuState.NextDynFps(st, -1));
            Assert.Equal(62, GameMenuState.NextDynFps(st, +1));
            var top = State(defaultBattery: "dynamic", dyn: new JsonObject { ["way"] = "dynamic", ["fps"] = 62, ["fpsMax"] = 62 });
            Assert.Null(GameMenuState.NextDynFps(top, +1));
            Assert.Null(GameMenuState.NextDynFps(State(defaultBattery: "dynamic"), +1));
        }

        [Fact]
        public void BatteryLeftStepsOnQuarterHours()
        {
            var st = State(defaultBattery: "battery", dyn: new JsonObject { ["way"] = "battery", ["left"] = 200, ["leftMin"] = 90, ["leftMax"] = 300 });
            Assert.Equal(195, GameMenuState.NextBatteryLeft(st, -1));
            Assert.Equal(210, GameMenuState.NextBatteryLeft(st, +1));
            var end = State(defaultBattery: "battery", dyn: new JsonObject { ["way"] = "battery", ["left"] = 300, ["leftMin"] = 90, ["leftMax"] = 300 });
            Assert.Null(GameMenuState.NextBatteryLeft(end, +1));
            Assert.Null(GameMenuState.NextBatteryLeft(State(defaultBattery: "battery", dyn: new JsonObject { ["way"] = "battery", ["left"] = null }), +1));
        }

        [Fact]
        public void ShareRunsAlongTheWaysRange()
        {
            var dyn = State(defaultBattery: "dynamic", dyn: new JsonObject { ["fps"] = 75, ["fpsMax"] = 120 });
            Assert.Equal(0.5, GameMenuState.MenuWayShare(dyn, "dynamic")!.Value, 3);
            var bat = State(defaultBattery: "battery", dyn: new JsonObject { ["left"] = 150, ["leftMin"] = 60, ["leftMax"] = 240 });
            Assert.Equal(0.5, GameMenuState.MenuWayShare(bat, "battery")!.Value, 3);
            Assert.Null(GameMenuState.MenuWayShare(dyn, "manual"));
            Assert.Null(GameMenuState.MenuWayShare(State(defaultBattery: "battery"), "battery"));
        }

        [Fact]
        public void GuessDynKeepsTheStatesOrStartsWhereANewTargetDoes()
        {
            Assert.Null(GameMenuState.GuessDyn(State(), "manual", 0));
            // A target never chosen: 60 fps without a frame limit (the screen here is 120 Hz), the limit with one.
            var fresh = GameMenuState.GuessDyn(State(), "dynamic", 0)!;
            Assert.Equal(60, GameMenuState.Num(fresh, "fps"));
            Assert.Equal(120, GameMenuState.Num(fresh, "fpsMax"));
            Assert.Equal(40, GameMenuState.Num(GameMenuState.GuessDyn(State(), "dynamic", 40), "fps"));
            Assert.Equal(60, GameMenuState.Num(GameMenuState.GuessDyn(State(), "dynamic", 60), "fpsMax"));
            var had = State(defaultBattery: "dynamic", dyn: new JsonObject { ["way"] = "dynamic", ["fps"] = 45, ["fpsMax"] = 120 });
            Assert.Equal(45, GameMenuState.Num(GameMenuState.GuessDyn(had, "dynamic", 0), "fps"));
            Assert.Null(GameMenuState.Num(GameMenuState.GuessDyn(had, "battery", 0), "left"));
        }
    }
}
