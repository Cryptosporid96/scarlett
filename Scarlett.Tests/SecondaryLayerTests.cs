using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace Scarlett.Tests
{
    [JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(Dictionary<GamepadInputId, SecondaryFunction>))]
    [JsonSerializable(typeof(Dictionary<string, Dictionary<GamepadInputId, SecondaryFunction>>))]
    [JsonSerializable(typeof(List<GamepadInputId>))]
    internal partial class SecondaryJsonContext : JsonSerializerContext { }

    // Adapted from the unreleased BackButtonChordsTests: one shared layer instead of per-back-button shortcuts.
    public class SecondaryLayerTests
    {
        private const uint A = 0x1000, RB = 0x0200, LB = 0x0100, RT = 1 << 17;
        private static readonly int CtrlShiftH = KeyCombo.Pack(0x48, ctrl: true, shift: true);
        private static readonly int F12 = 0x7B;

        private static readonly Dictionary<uint, IReadOnlyList<ushort>> NoBindings = new();
        private static readonly Dictionary<GamepadInputId, IReadOnlyList<ushort>> NoBackKeys = new();
        private static readonly HashSet<GamepadInputId> Up = new();
        private static readonly HashSet<GamepadInputId> LeftDown = new() { GamepadInputId.BackLeft };

        private static Dictionary<GamepadInputId, SecondaryFunction> Secondaries() => new()
        {
            [GamepadInputId.RB] = new SecondaryFunction { Key = CtrlShiftH },
            [GamepadInputId.RT] = new SecondaryFunction { Key = F12 },
            [GamepadInputId.A] = new SecondaryFunction { Action = HoldShortcuts.TaskView },
        };

        /// <summary>Every button shows up as itself (as outside games).</summary>
        private static uint Itself(GamepadInputId id) => id switch
        {
            GamepadInputId.A => A, GamepadInputId.RB => RB, GamepadInputId.LB => LB, GamepadInputId.RT => RT, _ => 0,
        };

        private static List<SecondaryLayer.Chord> Chords() => SecondaryLayer.Build(Secondaries(), Itself);

        [Fact]
        public void SendsTheSecondaryWhileTheLayerIsHeld()
        {
            Assert.Equal(new ushort[] { 0xA2, 0xA0, 0x48 }, SecondaryLayer.Wanted(NoBindings, NoBackKeys, Chords(), true, LeftDown, RB));
            Assert.Equal(new ushort[] { 0x7B }, SecondaryLayer.Wanted(NoBindings, NoBackKeys, Chords(), true, LeftDown, RT));
        }

        [Fact]
        public void SendsNothingWhenTheLayerIsUp()
        {
            Assert.Empty(SecondaryLayer.Wanted(NoBindings, NoBackKeys, Chords(), false, Up, RB | RT));
            uint fired = 0;
            Assert.Empty(SecondaryLayer.ActionsToRun(Chords(), false, A, ref fired));
        }

        [Fact]
        public void ASecondaryReplacesTheButtonsOrdinaryBinding()
        {
            var bindings = new Dictionary<uint, IReadOnlyList<ushort>> { [RB] = new ushort[] { 0x45 }, [LB] = new ushort[] { 0x20 } };
            Assert.Equal(new ushort[] { 0x45 }, SecondaryLayer.Wanted(bindings, NoBackKeys, Chords(), false, Up, RB));
            // Held: RB sends its secondary instead, and LB (no secondary) keeps its own key.
            Assert.Equal(new ushort[] { 0xA2, 0xA0, 0x20, 0x48 }, SecondaryLayer.Wanted(bindings, NoBackKeys, Chords(), true, LeftDown, RB | LB));
        }

        [Fact]
        public void AnActionRunsOncePerPress()
        {
            uint fired = 0;
            Assert.Equal(new[] { HoldShortcuts.TaskView }, SecondaryLayer.ActionsToRun(Chords(), true, A, ref fired));
            Assert.Empty(SecondaryLayer.ActionsToRun(Chords(), true, A, ref fired));
            Assert.Empty(SecondaryLayer.ActionsToRun(Chords(), true, 0, ref fired));
            Assert.Equal(new[] { HoldShortcuts.TaskView }, SecondaryLayer.ActionsToRun(Chords(), true, A, ref fired));
            // An action sends no keys.
            Assert.Empty(SecondaryLayer.Wanted(NoBindings, NoBackKeys, Chords(), true, LeftDown, A));
        }

        [Fact]
        public void KeysSharedByTwoSourcesAreWantedOnce()
        {
            var backKeys = new Dictionary<GamepadInputId, IReadOnlyList<ushort>>
            {
                [GamepadInputId.BackRight] = KeyCombo.Keys(KeyCombo.Pack(0x09, ctrl: true)),
            };
            var both = new HashSet<GamepadInputId> { GamepadInputId.BackLeft, GamepadInputId.BackRight };
            Assert.Equal(new ushort[] { 0xA2, 0xA0, 0x09, 0x48 }, SecondaryLayer.Wanted(NoBindings, backKeys, Chords(), true, both, RB));
        }

        [Fact]
        public void SkipsButtonsThatCantBeSeenAndPaddles()
        {
            var secondaries = Secondaries();
            secondaries[GamepadInputId.BackRight] = new SecondaryFunction { Key = F12 };
            secondaries[GamepadInputId.Y] = new SecondaryFunction { Key = F12 };   // Y shows up as nothing here
            var chords = SecondaryLayer.Build(secondaries, Itself);
            Assert.Equal(3, chords.Count);
            Assert.DoesNotContain(chords, c => c.Mask == 0);
        }

        [Fact]
        public void FollowsWhatTheChipSendsForTheButton()
        {
            // In a game whose map has RB send LB, XInput sees LB when RB is pressed.
            var chords = SecondaryLayer.Build(Secondaries(), id => id == GamepadInputId.RB ? LB : Itself(id));
            Assert.Equal(new ushort[] { 0xA2, 0xA0, 0x48 }, SecondaryLayer.Wanted(NoBindings, NoBackKeys, chords, true, LeftDown, LB));
            Assert.Empty(SecondaryLayer.Wanted(NoBindings, NoBackKeys, chords, true, LeftDown, RB));
        }

        [Fact]
        public void SettingAndClearing()
        {
            var secondaries = new Dictionary<GamepadInputId, SecondaryFunction>();
            SecondaryLayer.Set(secondaries, GamepadInputId.RB, new SecondaryFunction { Key = CtrlShiftH, Action = HoldShortcuts.GameBar });
            Assert.Equal(CtrlShiftH, secondaries[GamepadInputId.RB].Key);
            Assert.Null(secondaries[GamepadInputId.RB].Action);
            SecondaryLayer.Set(secondaries, GamepadInputId.BackLeft, new SecondaryFunction { Key = F12 });
            SecondaryLayer.Set(secondaries, GamepadInputId.A, new SecondaryFunction { Action = "unknown" });
            SecondaryLayer.Set(secondaries, GamepadInputId.B, new SecondaryFunction { Action = HoldShortcuts.Nothing });
            Assert.Single(secondaries);
            SecondaryLayer.Set(secondaries, GamepadInputId.RB, null);
            Assert.Empty(secondaries);

            var paddles = new List<GamepadInputId>();
            Assert.False(SecondaryLayer.HasPaddle(paddles));
            SecondaryLayer.SetPaddle(paddles, GamepadInputId.BackRight, true);
            SecondaryLayer.SetPaddle(paddles, GamepadInputId.BackRight, true);
            SecondaryLayer.SetPaddle(paddles, GamepadInputId.A, true);
            Assert.Equal(new[] { GamepadInputId.BackRight }, paddles);
            SecondaryLayer.SetPaddle(paddles, GamepadInputId.BackRight, false);
            Assert.Empty(paddles);
        }

        [Fact]
        public void MigratesBackButtonShortcuts()
        {
            var shortcuts = new Dictionary<GamepadInputId, Dictionary<GamepadInputId, int>>
            {
                [GamepadInputId.BackLeft] = new() { [GamepadInputId.RB] = CtrlShiftH, [GamepadInputId.BackRight] = F12 },
                [GamepadInputId.BackRight] = new() { [GamepadInputId.RB] = F12, [GamepadInputId.A] = F12 },
            };
            var paddles = new List<GamepadInputId>();
            var secondaries = new Dictionary<GamepadInputId, SecondaryFunction>();
            Assert.True(SecondaryLayer.Migrate(shortcuts, paddles, secondaries));
            Assert.Equal(new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight }, paddles);
            // The left paddle's shortcut wins on a button both had; a paddle can't be the second button.
            Assert.Equal(CtrlShiftH, secondaries[GamepadInputId.RB].Key);
            Assert.Equal(F12, secondaries[GamepadInputId.A].Key);
            Assert.Equal(2, secondaries.Count);
        }

        [Fact]
        public void OldSettingsWithoutShortcutsChangeNothing()
        {
            var paddles = new List<GamepadInputId>();
            var secondaries = new Dictionary<GamepadInputId, SecondaryFunction>();
            Assert.False(SecondaryLayer.Migrate(null, paddles, secondaries));
            Assert.True(SecondaryLayer.Migrate(new() { [GamepadInputId.BackLeft] = new() }, paddles, secondaries));
            Assert.Empty(paddles);
            Assert.Empty(secondaries);
        }

        // ── Per map: a game's own over the Global map's ──

        [Fact]
        public void AGamesOwnSecondaryWinsOverGlobalPerButton()
        {
            var global = Secondaries();
            var own = new Dictionary<GamepadInputId, SecondaryFunction> { [GamepadInputId.RB] = new SecondaryFunction { Key = F12 } };

            var (rb, rbOwn) = SecondaryLayer.Of(global, own, GamepadInputId.RB);
            Assert.Equal(F12, rb!.Key);
            Assert.True(rbOwn);
            // Buttons the game doesn't set follow the Global map.
            var (a, aOwn) = SecondaryLayer.Of(global, own, GamepadInputId.A);
            Assert.Equal(HoldShortcuts.TaskView, a!.Action);
            Assert.False(aOwn);
            // Outside games (no own map) the Global map's.
            Assert.Equal(CtrlShiftH, SecondaryLayer.Of(global, null, GamepadInputId.RB).Value!.Key);

            var effect = SecondaryLayer.InEffect(global, own);
            Assert.Equal(3, effect.Count);
            Assert.Equal(F12, effect[GamepadInputId.RB].Key);
            Assert.Equal(HoldShortcuts.TaskView, effect[GamepadInputId.A].Action);
            // The Global map itself is left as it was.
            Assert.Equal(CtrlShiftH, global[GamepadInputId.RB].Key);
        }

        [Fact]
        public void AGamesOwnNothingHidesGlobalsAndMakesNoChord()
        {
            var global = Secondaries();
            var own = new Dictionary<GamepadInputId, SecondaryFunction> { [GamepadInputId.A] = SecondaryLayer.NothingHere() };

            var (a, aOwn) = SecondaryLayer.Of(global, own, GamepadInputId.A);
            Assert.True(aOwn);
            Assert.True(SecondaryLayer.IsNothingHere(a));
            Assert.False(SecondaryLayer.IsSet(a));
            var effect = SecondaryLayer.InEffect(global, own);
            Assert.False(effect.ContainsKey(GamepadInputId.A));
            Assert.Equal(2, effect.Count);
            // Built straight from the game's map, the nothing is skipped too.
            Assert.Empty(SecondaryLayer.Build(own, Itself));
            Assert.Equal(2, SecondaryLayer.Build(effect, Itself).Count);
        }

        [Fact]
        public void AGameEntryThisVersionCantReadFollowsGlobal()
        {
            var global = Secondaries();
            var own = new Dictionary<GamepadInputId, SecondaryFunction> { [GamepadInputId.A] = new SecondaryFunction { Action = "teleport" } };
            var (a, aOwn) = SecondaryLayer.Of(global, own, GamepadInputId.A);
            Assert.False(aOwn);
            Assert.Equal(HoldShortcuts.TaskView, a!.Action);
            // Nothing in either map: none.
            var none = SecondaryLayer.Of(new Dictionary<GamepadInputId, SecondaryFunction>(), new Dictionary<GamepadInputId, SecondaryFunction>(), GamepadInputId.B);
            Assert.Null(none.Value);
            Assert.False(none.Own);
        }

        [Fact]
        public void OnlyAGamesMapKeepsNothingHere()
        {
            var global = new Dictionary<GamepadInputId, SecondaryFunction>();
            SecondaryLayer.Set(global, GamepadInputId.A, SecondaryLayer.NothingHere());
            Assert.Empty(global);

            var own = new Dictionary<GamepadInputId, SecondaryFunction>();
            SecondaryLayer.Set(own, GamepadInputId.A, SecondaryLayer.NothingHere(), gameMap: true);
            Assert.True(SecondaryLayer.IsNothingHere(own[GamepadInputId.A]));
            SecondaryLayer.Set(own, GamepadInputId.A, new SecondaryFunction { Key = F12 }, gameMap: true);
            Assert.Equal(F12, own[GamepadInputId.A].Key);
            // A paddle has none in any map; null removes the game's own (it follows Global again).
            SecondaryLayer.Set(own, GamepadInputId.BackLeft, SecondaryLayer.NothingHere(), gameMap: true);
            SecondaryLayer.Set(own, GamepadInputId.A, null, gameMap: true);
            Assert.Empty(own);
        }

        [Fact]
        public void AGamesNothingHereRoundTripsThroughSourceGeneratedJson()
        {
            var games = new Dictionary<string, Dictionary<GamepadInputId, SecondaryFunction>>
            {
                ["steam:620"] = new() { [GamepadInputId.A] = SecondaryLayer.NothingHere(), [GamepadInputId.RB] = new SecondaryFunction { Key = F12 } },
            };
            var json = JsonSerializer.Serialize(games, SecondaryJsonContext.Default.DictionaryStringDictionaryGamepadInputIdSecondaryFunction);
            var back = JsonSerializer.Deserialize(json, SecondaryJsonContext.Default.DictionaryStringDictionaryGamepadInputIdSecondaryFunction)!;
            Assert.True(SecondaryLayer.IsNothingHere(back["steam:620"][GamepadInputId.A]));
            Assert.Equal(F12, back["steam:620"][GamepadInputId.RB].Key);
            Assert.False(SecondaryLayer.InEffect(Secondaries(), back["steam:620"]).ContainsKey(GamepadInputId.A));
        }

        [Fact]
        public void RoundTripsThroughSourceGeneratedJson()
        {
            var json = JsonSerializer.Serialize(Secondaries(), SecondaryJsonContext.Default.DictionaryGamepadInputIdSecondaryFunction);
            Assert.Contains("\"RB\"", json);
            var back = JsonSerializer.Deserialize(json, SecondaryJsonContext.Default.DictionaryGamepadInputIdSecondaryFunction)!;
            Assert.Equal(CtrlShiftH, back[GamepadInputId.RB].Key);
            Assert.Equal(HoldShortcuts.TaskView, back[GamepadInputId.A].Action);
        }
    }
}
