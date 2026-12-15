using Scarlett.Services.Devices;
using Xunit;
using Flag = Scarlett.Services.Devices.LegionModeSwitchRules.Flag;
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
        public void SwitchingBackIsDoneOnceTheGamepadIsBack()
        {
            Assert.Equal(Next.Done, Rules.AfterTry(gamepadBack: true, tries: 1));
            Assert.Equal(Next.Done, Rules.AfterTry(gamepadBack: true, tries: Rules.MaxTries));
        }

        [Fact]
        public void SwitchingBackIsTriedAFewTimesThenLeftToTheNextStart()
        {
            for (int tries = 1; tries < Rules.MaxTries; tries++) Assert.Equal(Next.TryAgain, Rules.AfterTry(gamepadBack: false, tries));
            Assert.Equal(Next.GiveUp, Rules.AfterTry(gamepadBack: false, tries: Rules.MaxTries));
        }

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
