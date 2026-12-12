using Scarlett.Services;
using Scarlett.Services.Power;
using System.Linq;
using Xunit;
using Gesture = Scarlett.Services.AllyButtonGestures.Gesture;
using Kind = Scarlett.Services.AllyButtonGestures.Kind;

namespace Scarlett.Tests
{
    public class AllyButtonGesturesTests
    {
        private const byte Ac = AllyButtonGestures.ArmouryCratePress, CommandCenter = 166, Library = 147;
        private const byte LongPress = AllyButtonGestures.ArmouryCrateLongPress, LongPressEnd = AllyButtonGestures.ArmouryCrateLongPressEnd;

        private static bool AcHold(byte code) => code == Ac;
        private static bool None(byte code) => false;

        [Fact]
        public void PressesArePassedOnAtOnceAsTaps()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(Library, 100, AcHold));
            Assert.Equal(new Gesture(Kind.Tap, Ac), gestures.Report(Ac, 200, AcHold)); // even with a hold shortcut
            Assert.Equal(new Gesture(Kind.Tap, CommandCenter), gestures.Report(CommandCenter, 300, None));
        }

        [Fact]
        public void AZeroDoesNothing()
        {
            var gestures = new AllyButtonGestures();
            Assert.Null(gestures.Report(0, 100, AcHold));
            // A click as measured: the code, then a zero within milliseconds.
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(Library, 1000, AcHold));
            Assert.Null(gestures.Report(0, 1019, AcHold));
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(Library, 1100, AcHold));
        }

        [Fact]
        public void TheLongPressCodeIsOneHoldOfTheArmouryCrateButton()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 1000, AcHold));
            Assert.Null(gestures.Report(LongPress, 1200, AcHold)); // repeating while held
            Assert.Null(gestures.Report(LongPress, 2100, AcHold)); // still within a second of the last one
            Assert.Null(gestures.Report(LongPressEnd, 2500, AcHold));
        }

        [Fact]
        public void TheEndCodeLetsTheNextHoldCount()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 1000, AcHold));
            Assert.Null(gestures.Report(LongPressEnd, 1300, AcHold));
            Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 1500, AcHold));
        }

        [Fact]
        public void AQuietSecondLetsTheNextHoldCountWithoutTheEndCode()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 1000, AcHold));
            Assert.Null(gestures.Report(LongPress, 1999, AcHold));
            Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 2999, AcHold));
        }

        [Fact]
        public void WithoutAHoldShortcutTheLongPressCodesArePassedOn()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Tap, LongPress), gestures.Report(LongPress, 100, None));
            Assert.Equal(new Gesture(Kind.Tap, LongPress), gestures.Report(LongPress, 200, None));
            Assert.Equal(new Gesture(Kind.Tap, LongPressEnd), gestures.Report(LongPressEnd, 300, None));
        }

        private const ushort F21 = 0x84, F22 = 0x85;
        private static bool AllHold(byte code) => code is Ac or Library or CommandCenter;

        [Fact]
        public void TheChipsHoldKeysAreHoldsOfCommandCenterAndLibrary()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Key(F21, up: false, 1000, AllHold));
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Key(F22, up: false, 1001, AllHold));
        }

        [Fact]
        public void KeyUpsAndOtherKeysAreNothing()
        {
            var gestures = new AllyButtonGestures();
            Assert.Null(gestures.Key(F21, up: true, 1000, AllHold));
            Assert.Null(gestures.Key(F22, up: true, 1001, AllHold));
            Assert.Null(gestures.Key(0x83 /* F20 */, up: false, 1002, AllHold));
            Assert.Null(gestures.Key(0x41 /* A */, up: false, 1003, AllHold));
            Assert.Null(gestures.Key(0x86 /* F23 */, up: false, 1004, AllHold));
            // The key-ups did not count as a hold: the next key-down still does.
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Key(F21, up: false, 1005, AllHold));
        }

        [Fact]
        public void WithoutAHoldShortcutTheHoldKeysAreIgnoredNotTaps()
        {
            var gestures = new AllyButtonGestures();
            Assert.Null(gestures.Key(F21, up: false, 1000, None));
            Assert.Null(gestures.Key(F22, up: false, 1000, AcHold));
            // An ignored key leaves no hold behind.
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Key(F22, up: false, 1100, AllHold));
        }

        [Fact]
        public void ARepeatedKeyDownIsOneHold()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Key(F22, up: false, 1000, AllHold));
            Assert.Null(gestures.Key(F22, up: true, 1001, AllHold));
            Assert.Null(gestures.Key(F22, up: false, 1500, AllHold));
            // The other button's hold is its own.
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Key(F21, up: false, 1600, AllHold));
        }

        [Fact]
        public void TheLongPressCodeAndF22AreOneHold()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 1000, AllHold));
            Assert.Null(gestures.Key(F22, up: false, 1300, AllHold));
            Assert.Null(gestures.Report(LongPress, 1400, AllHold));
            // And the other way round.
            var other = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, Library), other.Key(F22, up: false, 1000, AllHold));
            Assert.Null(other.Report(LongPress, 1200, AllHold));
        }

        [Fact]
        public void ALaterHoldAfterAQuietSecondCountsAgain()
        {
            var gestures = new AllyButtonGestures();
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Key(F22, up: false, 1000, AllHold));
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Key(F22, up: false, 2000, AllHold));
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Key(F21, up: false, 3000, AllHold));
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Key(F21, up: false, 4500, AllHold));
            Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 3100, AllHold));
        }

        [Fact]
        public void APaddlesStandInKeyComingUpCountsForAShortWhile()
        {
            const ushort F13 = AllyButtonGestures.LeftPaddleStandInKey, F14 = AllyButtonGestures.RightPaddleStandInKey;
            var gestures = new AllyButtonGestures();
            // Nothing seen yet.
            Assert.False(gestures.StandInReleasedWithin(F13, 200, 1000));
            // Held: not a release.
            gestures.StandInKey(F13, up: false, 1000);
            Assert.False(gestures.StandInReleasedWithin(F13, 200, 1100));
            // Let go: counts for the grace time, for that paddle only.
            gestures.StandInKey(F13, up: true, 1500);
            Assert.True(gestures.StandInReleasedWithin(F13, 200, 1500));
            Assert.True(gestures.StandInReleasedWithin(F13, 200, 1700));
            Assert.False(gestures.StandInReleasedWithin(F13, 200, 1701));
            Assert.False(gestures.StandInReleasedWithin(F14, 200, 1600));
            // Pressed again: the release before it no longer counts.
            gestures.StandInKey(F13, up: true, 2000);
            gestures.StandInKey(F13, up: false, 2050);
            Assert.False(gestures.StandInReleasedWithin(F13, 200, 2100));
        }

        [Fact]
        public void OtherKeysAreNotStandInKeys()
        {
            var gestures = new AllyButtonGestures();
            gestures.StandInKey(F21, up: true, 1000);
            gestures.StandInKey(0x41, up: true, 1000);
            Assert.False(gestures.StandInReleasedWithin(AllyButtonGestures.LeftPaddleStandInKey, 200, 1000));
            Assert.False(gestures.StandInReleasedWithin(AllyButtonGestures.RightPaddleStandInKey, 200, 1000));
            Assert.False(gestures.StandInReleasedWithin(F21, 200, 1000));
        }

        [Fact]
        public void OnlyTheAllysBeforeTheXboxAllysLackAnXboxButton()
        {
            var without = AllyModel.Models.Where(model => !model.HasXboxButton).Select(model => model.Name);
            Assert.Equal(new[] { "ROG Ally X", "ROG Ally" }, without);
        }
    }
}
