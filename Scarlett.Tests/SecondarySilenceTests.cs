using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class SecondarySilenceTests
    {
        private static readonly GamepadInputId[] Remappable =
        {
            GamepadInputId.A, GamepadInputId.B, GamepadInputId.X, GamepadInputId.Y, GamepadInputId.LB, GamepadInputId.RB,
            GamepadInputId.LS, GamepadInputId.RS, GamepadInputId.DPadUp, GamepadInputId.DPadDown, GamepadInputId.DPadLeft,
            GamepadInputId.DPadRight, GamepadInputId.BackLeft, GamepadInputId.BackRight,
        };

        private static SecondaryLayer.Chord Chord(GamepadInputId button, uint mask) => new(button, mask, new ushort[] { 0x41 }, null);

        [Fact]
        public void PlanGivesEachRemappableButtonItsOwnKeyInChordOrder()
        {
            var plan = SecondarySilence.Plan(new[] { Chord(GamepadInputId.Y, 0x8000), Chord(GamepadInputId.A, 0x1000) }, Remappable);
            Assert.Equal(new ushort[] { 0x7E, 0x70 }, new[] { plan[GamepadInputId.Y], plan[GamepadInputId.A] });
        }

        [Fact]
        public void PlanLeavesOutTriggersAndBackButtons()
        {
            var plan = SecondarySilence.Plan(new[]
            {
                Chord(GamepadInputId.RT, 1 << 17), Chord(GamepadInputId.BackLeft, 0), Chord(GamepadInputId.B, 0x2000),
            }, Remappable);
            Assert.Equal(new[] { GamepadInputId.B }, plan.Keys.ToArray());
            Assert.Equal((ushort)0x7E, plan[GamepadInputId.B]);
        }

        [Fact]
        public void PlanStopsWhenTheKeysRunOut()
        {
            var many = Remappable.Concat(Remappable).Select(id => Chord(id, 1)).ToList();
            var plan = SecondarySilence.Plan(many, Remappable);
            Assert.Equal(12, plan.Count);
            Assert.Equal(plan.Count, plan.Values.Distinct().Count());
            Assert.True(plan.Values.All(key => SecondarySilence.StandInKeys.Contains(key)));
        }

        [Fact]
        public void OutputsReplaceOnlyThePlannedButtons()
        {
            var normal = new Dictionary<GamepadInputId, string> { [GamepadInputId.A] = "pad A", [GamepadInputId.B] = "pad B" };
            var plan = new Dictionary<GamepadInputId, ushort> { [GamepadInputId.A] = 0x7E, [GamepadInputId.X] = 0x70 };
            var outputs = SecondarySilence.Outputs(normal, plan, key => $"key {key:X2}");
            Assert.Equal("key 7E", outputs[GamepadInputId.A]);
            Assert.Equal("pad B", outputs[GamepadInputId.B]);
            Assert.False(outputs.ContainsKey(GamepadInputId.X));
            Assert.Equal("pad A", normal[GamepadInputId.A]);
        }

        [Fact]
        public void PressedMaskIsTheChordsMaskOfEachHeldKey()
        {
            // A is sent as B in this game's map, so its chord watches B's bit.
            var chords = new[] { Chord(GamepadInputId.A, 0x2000), Chord(GamepadInputId.X, 0x4000) };
            var plan = new Dictionary<GamepadInputId, ushort> { [GamepadInputId.A] = 0x7E, [GamepadInputId.X] = 0x70 };
            Assert.Equal(0x2000u, SecondarySilence.PressedMask(chords, plan, key => key == 0x7E));
            Assert.Equal(0u, SecondarySilence.PressedMask(chords, plan, _ => false));
            Assert.Equal(0x6000u, SecondarySilence.PressedMask(chords, plan, _ => true));
        }

        [Fact]
        public void BlockedSaysWhyAndNeverWithAFrozenGame()
        {
            Assert.Null(SecondarySilence.Blocked(on: true, planned: 2, chipWritten: true, hookReady: true, gameFrozen: false));
            Assert.NotNull(SecondarySilence.Blocked(on: true, planned: 2, chipWritten: true, hookReady: true, gameFrozen: true));
            Assert.NotNull(SecondarySilence.Blocked(on: false, planned: 2, chipWritten: true, hookReady: true, gameFrozen: false));
            Assert.NotNull(SecondarySilence.Blocked(on: true, planned: 0, chipWritten: true, hookReady: true, gameFrozen: false));
            Assert.NotNull(SecondarySilence.Blocked(on: true, planned: 2, chipWritten: false, hookReady: true, gameFrozen: false));
            Assert.NotNull(SecondarySilence.Blocked(on: true, planned: 2, chipWritten: true, hookReady: false, gameFrozen: false));
        }
    }
}
