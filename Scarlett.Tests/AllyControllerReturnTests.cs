using Scarlett.Services.Devices;
using System;
using Xunit;
using Kind = Scarlett.Services.Devices.AllyControllerReturnRules.Kind;
using Rules = Scarlett.Services.Devices.AllyControllerReturnRules;

namespace Scarlett.Tests
{
    /// <summary>An Ally's controller coming back after a wake or a device change (AllyControllerReturnRules).</summary>
    public sealed class AllyControllerReturnTests
    {
        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

        [Fact]
        public void TheFirstLookIsOnlyABaseline()
        {
            var state = new Rules.State();
            Assert.Equal(Kind.Nothing, Rules.Decide(state, S(0), gamepad: true, leftOff: false, heldOff: false).Kind);
            Assert.Equal(Kind.Nothing, Rules.Decide(state, S(5), gamepad: true, leftOff: false, heldOff: false).Kind);
        }

        [Fact]
        public void AfterAWakeTheLightsGoAgainOnceTheGamepadIsBack()
        {
            var state = new Rules.State();
            Rules.Decide(state, S(0), gamepad: true, leftOff: false, heldOff: false);
            state.Woke();
            // Still gone with its chip at the first look: nothing yet, and nothing switched.
            Assert.Equal(Kind.Nothing, Rules.Decide(state, S(10), gamepad: false, leftOff: false, heldOff: false).Kind);
            Assert.Equal(Kind.LightsAgain, Rules.Decide(state, S(14), gamepad: true, leftOff: false, heldOff: false).Kind);
            // Once only.
            Assert.Equal(Kind.Nothing, Rules.Decide(state, S(16), gamepad: true, leftOff: false, heldOff: false).Kind);
        }

        [Fact]
        public void AWakeWithTheGamepadAlreadyBackStillSendsTheLights()
        {
            var state = new Rules.State();
            Rules.Decide(state, S(0), gamepad: true, leftOff: false, heldOff: false);
            state.Woke();
            Assert.Equal(Kind.LightsAgain, Rules.Decide(state, S(2), gamepad: true, leftOff: false, heldOff: false).Kind);
        }

        [Fact]
        public void AGamepadBackWithinTheWaitIsNotSwitched()
        {
            var state = new Rules.State();
            var first = Rules.Decide(state, S(0), gamepad: false, leftOff: true, heldOff: false);
            Assert.Equal(Kind.LookAgain, first.Kind);
            Assert.Equal(Rules.LeftOffFor, first.After);
            Assert.Equal(Kind.LookAgain, Rules.Decide(state, S(3), gamepad: false, leftOff: true, heldOff: false).Kind);
            Assert.Equal(Kind.LightsAgain, Rules.Decide(state, S(5), gamepad: true, leftOff: false, heldOff: false).Kind);
        }

        [Fact]
        public void AControllerLeftOffIsSwitchedOnAfterTheWaitAtMostTwice()
        {
            var state = new Rules.State();
            Rules.Decide(state, S(0), gamepad: false, leftOff: true, heldOff: false);
            var wait = Rules.Decide(state, S(3), gamepad: false, leftOff: true, heldOff: false);
            Assert.Equal(Kind.LookAgain, wait.Kind);
            Assert.Equal(S(5), wait.After);
            Assert.Equal(Kind.SwitchOn, Rules.Decide(state, S(8), gamepad: false, leftOff: true, heldOff: false).Kind);
            Assert.Equal(Kind.LookAgain, Rules.Decide(state, S(9), gamepad: false, leftOff: true, heldOff: false).Kind);
            Assert.Equal(Kind.SwitchOn, Rules.Decide(state, S(16), gamepad: false, leftOff: true, heldOff: false).Kind);
            Assert.Equal(Kind.Nothing, Rules.Decide(state, S(24), gamepad: false, leftOff: true, heldOff: false).Kind);
            // Seen again: the count starts over.
            Assert.Equal(Kind.LightsAgain, Rules.Decide(state, S(30), gamepad: true, leftOff: false, heldOff: false).Kind);
            Rules.Decide(state, S(40), gamepad: false, leftOff: true, heldOff: false);
            Assert.Equal(Kind.SwitchOn, Rules.Decide(state, S(48), gamepad: false, leftOff: true, heldOff: false).Kind);
        }

        [Fact]
        public void OffOnPurposeIsLeftOff()
        {
            var state = new Rules.State();
            Assert.Equal(Kind.Nothing, Rules.Decide(state, S(0), gamepad: false, leftOff: true, heldOff: true).Kind);
            Assert.Equal(Kind.Nothing, Rules.Decide(state, S(20), gamepad: false, leftOff: true, heldOff: true).Kind);
            // The hold ends: the wait starts then, not at the first look.
            Assert.Equal(Kind.LookAgain, Rules.Decide(state, S(21), gamepad: false, leftOff: true, heldOff: false).Kind);
            Assert.Equal(Kind.LookAgain, Rules.Decide(state, S(25), gamepad: false, leftOff: true, heldOff: false).Kind);
            Assert.Equal(Kind.SwitchOn, Rules.Decide(state, S(29), gamepad: false, leftOff: true, heldOff: false).Kind);
        }
    }
}
