using Scarlett.Services.Devices;
using Xunit;
using Flag = Scarlett.Services.Devices.LegionModeSwitchRules.Flag;
using AfterWrite = Scarlett.Services.Devices.LegionModeSwitchRules.AfterWrite;
using Look = Scarlett.Services.Devices.LegionModeSwitchRules.Look;
using Next = Scarlett.Services.Devices.LegionModeSwitchRules.Next;
using Rules = Scarlett.Services.Devices.LegionModeSwitchRules;

namespace Scarlett.Tests
{
    /// <summary>The Legion controller's mode switch for sleep: its commands and rules (LegionModeSwitchRules).</summary>
    public sealed class LegionModeSwitchTests
    {
        [Fact]
        public void OfferedOnlyOnTheGo2()
        {
            Assert.True(Rules.OfferedOn("legion-go-2"));
            Assert.False(Rules.OfferedOn("legion-go"));
            Assert.False(Rules.OfferedOn("legion-go-s"));
        }

        [Fact]
        public void TheFlagSaysWhichSwitch()
        {
            Assert.Equal(Flag.None, Rules.FlagOf(exists: false, content: null));
            Assert.Equal(Flag.Mode, Rules.FlagOf(exists: true, content: "mode"));
            Assert.Equal(Flag.Mode, Rules.FlagOf(exists: true, content: "mode\r\n"));
            Assert.Equal(Flag.Gamepad, Rules.FlagOf(exists: true, content: "gamepad"));
        }

        [Fact]
        public void AnOlderFlagIsTheGamepadInterface()
        {
            Assert.Equal(Flag.Gamepad, Rules.FlagOf(exists: true, content: ""));
            Assert.Equal(Flag.Gamepad, Rules.FlagOf(exists: true, content: null));
        }

        [Fact]
        public void BackMeansReadingXInputWithTheXInputIdOnTheBus()
        {
            Assert.True(Rules.Back(readXInput: true, xinputOnBus: true));
            Assert.False(Rules.Back(readXInput: true, xinputOnBus: false));
            Assert.False(Rules.Back(readXInput: false, xinputOnBus: true));
            Assert.False(Rules.Back(readXInput: null, xinputOnBus: true));
        }

        [Fact]
        public void SwitchingBackIsDoneOnceItIsBack()
        {
            Assert.Equal(Next.Done, Rules.AfterTry(back: true, tries: 1));
            Assert.Equal(Next.Done, Rules.AfterTry(back: true, tries: Rules.MaxTries));
        }

        [Fact]
        public void SwitchingBackIsTriedAFewTimesThenLeftToNoticesAndTheNextStart()
        {
            for (int tries = 1; tries < Rules.MaxTries; tries++) Assert.Equal(Next.TryAgain, Rules.AfterTry(back: false, tries));
            Assert.Equal(Next.GiveUp, Rules.AfterTry(back: false, tries: Rules.MaxTries));
        }

        [Fact]
        public void TheFlagGoesWheneverTheControllerIsBack()
        {
            // However it got back (Scarlett, or the controller's own mode switch), and even while a frozen game holds it.
            Assert.Equal(Look.ClearFlag, Rules.AfterNotice(Flag.Mode, heldForFrozenGame: false, readXInput: true, xinputOnBus: true, writes: 0));
            Assert.Equal(Look.ClearFlag, Rules.AfterNotice(Flag.Mode, heldForFrozenGame: true, readXInput: true, xinputOnBus: true, writes: 0));
            Assert.Equal(Look.ClearFlag, Rules.AfterNotice(Flag.Mode, heldForFrozenGame: false, readXInput: true, xinputOnBus: true, writes: Rules.MaxTries));
        }

        [Fact]
        public void ANoticeSwitchesBackADirectInputControllerNotHeldForAGame()
        {
            Assert.Equal(Look.WriteXInput, Rules.AfterNotice(Flag.Mode, heldForFrozenGame: false, readXInput: false, xinputOnBus: false, writes: 0));
            Assert.Equal(Look.Nothing, Rules.AfterNotice(Flag.Mode, heldForFrozenGame: true, readXInput: false, xinputOnBus: false, writes: 0));
            Assert.Equal(Look.Nothing, Rules.AfterNotice(Flag.Mode, heldForFrozenGame: false, readXInput: false, xinputOnBus: false, writes: Rules.MaxTries));
            Assert.Equal(Look.Nothing, Rules.AfterNotice(Flag.Mode, heldForFrozenGame: false, readXInput: null, xinputOnBus: false, writes: 0));
        }

        [Fact]
        public void NoticesLeaveOtherFlagsAlone()
        {
            Assert.Equal(Look.Nothing, Rules.AfterNotice(Flag.Gamepad, heldForFrozenGame: false, readXInput: true, xinputOnBus: true, writes: 0));
            Assert.Equal(Look.Nothing, Rules.AfterNotice(Flag.None, heldForFrozenGame: false, readXInput: false, xinputOnBus: false, writes: 0));
        }

        [Fact]
        public void AWriteThatWentNowhereGivesUpAtOnce()
        {
            Assert.Equal(AfterWrite.GiveUp, Rules.AfterDirectInputWrite(taken: null, readXInput: null));
            Assert.Equal(AfterWrite.GiveUp, Rules.AfterDirectInputWrite(taken: false, readXInput: true));
            Assert.Equal(AfterWrite.GiveUp, Rules.AfterDirectInputWrite(taken: false, readXInput: null));
            Assert.Equal(AfterWrite.Wait, Rules.AfterDirectInputWrite(taken: false, readXInput: false));
            Assert.Equal(AfterWrite.Wait, Rules.AfterDirectInputWrite(taken: true, readXInput: null));
        }

        [Fact]
        public void TheSwitchOffHoldsTheSleepScreenEightSecondsAtMost() =>
            Assert.Equal(System.TimeSpan.FromSeconds(8), Rules.SwitchOffBudget);

        [Fact]
        public void XInputIsOnlyWrittenWhenItDoesNotReadXInput()
        {
            Assert.False(Rules.WriteXInput(readXInput: true));
            Assert.True(Rules.WriteXInput(readXInput: false));
            Assert.True(Rules.WriteXInput(readXInput: null));
        }

        [Fact]
        public void TheModeCommandsAreThe2025FirmwaresFeatureStatus()
        {
            var dinput = LegionControllerReports.GamepadModeCommand(LegionProtocol.Go2025, xinput: false);
            var xinput = LegionControllerReports.GamepadModeCommand(LegionProtocol.Go2025, xinput: true);
            var read = LegionControllerReports.ReadGamepadModeCommand(LegionProtocol.Go2025);
            Assert.NotNull(dinput);
            Assert.NotNull(xinput);
            Assert.NotNull(read);
            Assert.Equal(new byte[] { 0x05, 0x00, 0x04, 0x0E, 0x00, 0x02 }, dinput!.Bytes[..6]);
            Assert.Equal(new byte[] { 0x05, 0x00, 0x04, 0x0E, 0x00, 0x01 }, xinput!.Bytes[..6]);
            Assert.Equal(new byte[] { 0x05, 0x00, 0x03, 0x0E, 0x00, 0x00 }, read!.Bytes[..6]);
            Assert.Equal(64, dinput.Bytes.Length);
            Assert.True(dinput.ExpectsReply);
        }

        [Fact]
        public void OnlyThe2025FirmwareHasTheModeCommand()
        {
            foreach (var protocol in new[] { LegionProtocol.GoLegacy, LegionProtocol.GoS })
            {
                Assert.Null(LegionControllerReports.GamepadModeCommand(protocol, xinput: false));
                Assert.Null(LegionControllerReports.ReadGamepadModeCommand(protocol));
            }
        }

        [Fact]
        public void TheModeReadsAsTheGo2AnsweredIt()
        {
            // 04 00 03 0E 00 01 in XInput, … 02 on 61EC (Go 2, 2026-12-15): the data byte after the five-byte header.
            var reply = LegionControllerReports.ReplyData(LegionProtocol.Go2025, new byte[] { 0x04, 0x00, 0x03, 0x0E, 0x00, 0x02, 0x00 });
            Assert.Equal(false, LegionControllerReports.XInputModeOf(LegionProtocol.Go2025, reply[0]));
            Assert.Equal(true, LegionControllerReports.XInputModeOf(LegionProtocol.Go2025, 0x01));
            Assert.Null(LegionControllerReports.XInputModeOf(LegionProtocol.Go2025, 0x03));
            Assert.Null(LegionControllerReports.XInputModeOf(LegionProtocol.Go2025, 0x00));
        }
    }
}
