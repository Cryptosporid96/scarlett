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

        // ── The ROG Xbox Ally X20: the Armoury Crate button's codes are a hold of Command Center ──

        private static AllyButtonGestures X20() =>
            new(AllyButtonGestures.CommandCenterHoldsByArmouryCrateCode(AllyModel.XboxAllyX20Board),
                AllyButtonGestures.ActionButtonByOwnCodes(AllyModel.XboxAllyX20Board));

        [Theory]
        [InlineData("RC74X", true)]   // ROG Xbox Ally X20
        [InlineData("RC73X", false)]  // ROG Xbox Ally X
        [InlineData("RC73Y", false)]  // ROG Xbox Ally
        [InlineData("RC72L", false)]  // ROG Ally X
        [InlineData("RC71L", false)]  // ROG Ally
        [InlineData("RC75Z", false)]  // an Ally Scarlett doesn't know
        [InlineData(null, false)]     // not an Ally
        public void OnlyTheX20HoldsCommandCenterByTheArmouryCrateCode(string? board, bool expected) =>
            Assert.Equal(expected, AllyButtonGestures.CommandCenterHoldsByArmouryCrateCode(board));

        [Fact]
        public void EveryKnownModelIsOneOrTheOther()
        {
            var x20 = AllyModel.Models.Where(model => AllyButtonGestures.CommandCenterHoldsByArmouryCrateCode(model.BoardPrefix)).Select(model => model.Name);
            Assert.Equal(new[] { "ROG Xbox Ally X20" }, x20);
        }

        [Fact]
        public void OnTheX20TheArmouryCrateCodeIsAHoldOfCommandCenter()
        {
            var gestures = X20();
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Report(Ac, 1000, AllHold));
            // The other buttons' clicks are what they are on every model.
            Assert.Equal(new Gesture(Kind.Tap, CommandCenter), gestures.Report(CommandCenter, 3000, AllHold));
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(Library, 3100, AllHold));
        }

        [Fact]
        public void OnTheX20TheArmouryCrateCodeIsNeverAPressOfTheLibraryButton()
        {
            var gestures = X20();
            // Command Center has no hold right now (Scarlett isn't in control, say): nothing, and not a tap of 56.
            Assert.Null(gestures.Report(Ac, 1000, None));
            Assert.Null(gestures.Report(Ac, 1100, code => code is Ac or Library)); // a hold on the Library slot doesn't count
            Assert.Null(gestures.Report(LongPress, 1200, None));
            Assert.Null(gestures.Report(LongPressEnd, 1300, None));
            // An ignored code leaves no hold behind.
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Report(Ac, 1400, AllHold));
        }

        [Fact]
        public void OnTheX20OnePhysicalHoldIsRaisedOnceHoweverItArrives()
        {
            var gestures = X20();
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Report(Ac, 1000, AllHold));
            Assert.Null(gestures.Report(LongPress, 1100, AllHold));
            Assert.Null(gestures.Key(F21, up: false, 1200, AllHold));
            Assert.Null(gestures.Key(F21, up: true, 1201, AllHold));
            Assert.Null(gestures.Report(Ac, 1900, AllHold)); // repeating while held
            // The end code is nothing and ends nothing: what follows within the second is still the same hold.
            Assert.Null(gestures.Report(LongPressEnd, 2000, AllHold));
            Assert.Null(gestures.Report(Ac, 2100, AllHold));
            // The other way round: the key first, then the codes.
            var other = X20();
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), other.Key(F21, up: false, 1000, AllHold));
            Assert.Null(other.Report(Ac, 1300, AllHold));
            // And the long-press code alone.
            var third = X20();
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), third.Report(LongPress, 1000, AllHold));
            Assert.Null(third.Report(Ac, 1500, AllHold));
        }

        [Fact]
        public void OnTheX20AQuietSecondLetsTheNextHoldCount()
        {
            var gestures = X20();
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Report(Ac, 1000, AllHold));
            Assert.Null(gestures.Report(Ac, 1999, AllHold));
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Report(Ac, 2999, AllHold));
        }

        [Fact]
        public void OnTheX20TheLibraryButtonsHoldIsItsOwn()
        {
            var gestures = X20();
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Report(Ac, 1000, AllHold));
            // A hold of Library right after is not swallowed as the same hold, and the other way round.
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Key(F22, up: false, 1100, AllHold));
            Assert.Null(gestures.Report(Ac, 1200, AllHold));
            Assert.Null(gestures.Key(F22, up: false, 1300, AllHold));
        }

        // ── The ROG Xbox Ally X20: the right-hand (Action / Library) button's own codes ──

        private const byte ActionPress = AllyButtonGestures.X20ActionPress, ActionHold = AllyButtonGestures.X20ActionHold;

        [Theory]
        [InlineData("RC74X", true)]   // ROG Xbox Ally X20
        [InlineData("RC73X", false)]  // ROG Xbox Ally X
        [InlineData("RC73Y", false)]  // ROG Xbox Ally
        [InlineData("RC72L", false)]  // ROG Ally X
        [InlineData("RC71L", false)]  // ROG Ally
        [InlineData("RC75Z", false)]  // an Ally Scarlett doesn't know
        [InlineData(null, false)]     // not an Ally
        public void OnlyTheX20HasTheActionButtonsOwnCodes(string? board, bool expected) =>
            Assert.Equal(expected, AllyButtonGestures.ActionButtonByOwnCodes(board));

        [Fact]
        public void OnTheX20TheActionButtonsPressIsALibraryPress()
        {
            var gestures = X20();
            // A tap with or without any hold shortcut; the zero that follows 1 ms later is nothing.
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(ActionPress, 1000, AllHold));
            Assert.Null(gestures.Report(0, 1001, AllHold));
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(ActionPress, 1200, None));
        }

        [Fact]
        public void OnStableTheX20sActionButtonDoesNothing()
        {
            // The Experimental channel's gate (ExperimentalFeature.X20ActionButton), asked at each press: off, the codes
            // are unmapped taps, as before they were known; on again, they are the Library button at once.
            bool allowed = false;
            var gestures = new AllyButtonGestures(AllyButtonGestures.CommandCenterHoldsByArmouryCrateCode("RC74X"), actionButtonByOwnCodes: true)
            {
                ActionButtonAllowed = () => allowed,
            };
            Assert.Equal(new Gesture(Kind.Tap, ActionPress), gestures.Report(ActionPress, 1000, AllHold));
            Assert.Equal(new Gesture(Kind.Tap, ActionHold), gestures.Report(ActionHold, 2000, AllHold));
            allowed = true;
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(ActionPress, 3000, AllHold));
        }

        [Fact]
        public void OnTheX20TheActionButtonsHoldIsALibraryHold()
        {
            var gestures = X20();
            // No hold shortcut on Library (or Scarlett isn't in control): nothing, and not a press either.
            Assert.Null(gestures.Report(ActionHold, 1000, None));
            Assert.Null(gestures.Report(ActionHold, 1100, code => code == CommandCenter));
            // With one: a hold of the Library button, raised once however it arrives (its code, F22) and repeats.
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Report(ActionHold, 3000, AllHold));
            Assert.Null(gestures.Key(F22, up: false, 3100, AllHold));
            Assert.Null(gestures.Report(ActionHold, 3900, AllHold));
            // A quiet second lets the next hold count.
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Report(ActionHold, 4900, AllHold));
            // Command Center's hold is its own.
            Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Report(Ac, 5000, AllHold));
        }

        [Fact]
        public void OnTheX20APressRightAfterTheActionButtonsHoldIsItsLetGo()
        {
            var gestures = X20();
            Assert.Equal(new Gesture(Kind.Hold, Library), gestures.Report(ActionHold, 1000, AllHold));
            Assert.Null(gestures.Report(ActionPress, 1600, AllHold));
            // After the hold's quiet second, a press is a press again.
            Assert.Equal(new Gesture(Kind.Tap, Library), gestures.Report(ActionPress, 2700, AllHold));
            // A press with no hold before it is never swallowed.
            Assert.Equal(new Gesture(Kind.Tap, Library), X20().Report(ActionPress, 1000, AllHold));
        }

        [Fact]
        public void OnAnOlderAllyTheX20sActionCodesAreNotTheLibraryButton()
        {
            foreach (var board in new[] { "RC71L", "RC72L", "RC73Y", "RC73X" })
            {
                var gestures = new AllyButtonGestures(AllyButtonGestures.CommandCenterHoldsByArmouryCrateCode(board),
                    AllyButtonGestures.ActionButtonByOwnCodes(board));
                // Passed on as they are, as before: no slot takes them there.
                Assert.Equal(new Gesture(Kind.Tap, ActionPress), gestures.Report(ActionPress, 1000, AllHold));
                Assert.Equal(new Gesture(Kind.Tap, ActionHold), gestures.Report(ActionHold, 2000, AllHold));
            }
        }

        [Fact]
        public void OnAnOlderAllyTheArmouryCrateCodesStayThatButtons()
        {
            foreach (var board in new[] { "RC71L", "RC72L", "RC73Y", "RC73X" })
            {
                var gestures = new AllyButtonGestures(AllyButtonGestures.CommandCenterHoldsByArmouryCrateCode(board));
                // A press, even with every hold set; then its long press as a hold of the same button, apart from Command Center's.
                Assert.Equal(new Gesture(Kind.Tap, Ac), gestures.Report(Ac, 1000, AllHold));
                Assert.Equal(new Gesture(Kind.Hold, Ac), gestures.Report(LongPress, 2000, AllHold));
                Assert.Equal(new Gesture(Kind.Hold, CommandCenter), gestures.Key(F21, up: false, 2100, AllHold));
                Assert.Null(gestures.Report(LongPressEnd, 2500, AllHold));
                Assert.Equal(new Gesture(Kind.Tap, Ac), gestures.Report(Ac, 2600, None));
            }
        }

        [Fact]
        public void OnlyTheCodesScarlettHasAMeaningForAreKnown()
        {
            foreach (byte code in new byte[] { 0, Ac, LongPress, LongPressEnd, Library, CommandCenter, 165, ActionPress, ActionHold })
                Assert.True(AllyButtonGestures.IsKnownCode(code));
            foreach (byte code in new byte[] { 1, 55, 57, 146, 148, 159, 161, 163, 169, 255 })
                Assert.False(AllyButtonGestures.IsKnownCode(code));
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
