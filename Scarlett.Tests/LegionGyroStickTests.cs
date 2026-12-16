using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Gyro as right stick on the Legion Go 2: the command bytes (as found on the maintainer's Go 2, 2026-12-16) and
    /// when gyro aiming asks the controller for it.
    /// </summary>
    public sealed class LegionGyroStickTests
    {
        /// <summary>The right gyro's settings as the Go 2 shipped them.</summary>
        private static readonly byte[] Shipped = { 0x01, 0x01, 0x01, 0x32, 0x32, 0x05, 0xFF, 0x00, 0xFF, 0x01, 0x01, 0x2D };

        private static string Hex(byte[] bytes, int count) => Convert.ToHexString(bytes, 0, count);

        [Fact]
        public void ReadsAndWritesGoToTheRightControllersGyro()
        {
            Assert.Equal("05000D0204", Hex(LegionGyroReports.ReadOutput().Bytes, 5));
            Assert.Equal("05000D0304", Hex(LegionGyroReports.ReadSettings().Bytes, 5));
            Assert.Equal("05000D0504", Hex(LegionGyroReports.ReadActivation().Bytes, 5));
            // The two sets sent by hand on the Go 2, each taken and read back.
            Assert.Equal("05000E020401", Hex(LegionGyroReports.SetOutput(LegionGyroReports.OutputNothing).Bytes, 6));
            Assert.Equal("05000E050401", Hex(LegionGyroReports.SetActivation(new byte[] { 0x01 }).Bytes, 6));
            Assert.Equal("05000E020403", Hex(LegionGyroReports.SetOutput(LegionGyroReports.OutputRightStick).Bytes, 6));
            foreach (var command in new[] { LegionGyroReports.ReadOutput(), LegionGyroReports.SetOutput(3) })
            {
                Assert.Equal(64, command.Bytes.Length);
                Assert.Equal(LegionGyroReports.RightController, command.ReplyDevice);
                Assert.True(command.ExpectsReply);
            }
        }

        [Fact]
        public void TheSettingsGoAfterTheHeader()
        {
            var bytes = LegionGyroReports.SetSettings(Shipped).Bytes;
            Assert.Equal("05000E0304" + Convert.ToHexString(Shipped), Hex(bytes, 17));
            Assert.All(bytes[17..], b => Assert.Equal(0, b));
        }

        [Fact]
        public void OnlyTheRightControllersReplyAnswers()
        {
            var read = LegionGyroReports.ReadOutput();
            byte[] Reply(byte device) { var r = new byte[64]; r[0] = 0x04; r[2] = 0x0D; r[3] = 0x02; r[4] = device; r[5] = 1; return r; }
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, Reply(0x04), read));
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, Reply(0x03), read));
            // Commands without a device still take any reply with their command and sub-command, as before.
            var other = new LegionCommand("x", new byte[64], 0x0D, 0x02);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, Reply(0x03), other));
        }

        [Theory]
        [InlineData(GamepadInputId.Nothing, "01")]
        [InlineData(GamepadInputId.LT, "0217")]
        [InlineData(GamepadInputId.RT, "0219")]
        [InlineData(GamepadInputId.LB, "0216")]
        [InlineData(GamepadInputId.RB, "0218")]
        [InlineData(GamepadInputId.A, "01")]
        public void TheHoldButtonIsTheActivationButton(GamepadInputId hold, string expected) =>
            Assert.Equal(expected, Convert.ToHexString(LegionGyroReports.ActivationData(hold)));

        [Theory]
        [InlineData(100, 50)]
        [InlineData(25, 13)]
        [InlineData(150, 75)]
        [InlineData(200, 100)]
        [InlineData(500, 100)]
        [InlineData(0, 1)]
        public void SensitivityIsHalfThePercentWithinTheFirmwaresRange(int percent, int expected) =>
            Assert.Equal(expected, LegionGyroReports.SensitivityByte(percent));

        [Fact]
        public void OnlyMappingTypeSensitivityAndInversionChange()
        {
            var settings = LegionGyroReports.SettingsFor(Shipped, new GyroStickWanted(GamepadInputId.LT, 150, InvertHorizontal: true));
            Assert.Equal("0101" + "01" + "4B4B" + "05FF00FF" + "02" + "01" + "2D", Convert.ToHexString(settings));
            var plain = LegionGyroReports.SettingsFor(Shipped, new GyroStickWanted(GamepadInputId.Nothing, 100, InvertHorizontal: false));
            Assert.Equal(Convert.ToHexString(Shipped), Convert.ToHexString(plain));
            // The read itself is left as it was.
            Assert.Equal("0101013232", Hex(Shipped, 5));
        }

        [Fact]
        public void TheStickFollowsTurningNotTheAngle()
        {
            // As read on the Go 2 at dev .73: Continuous (byte 2 = 2) and left/right inverted (byte 9 = 2), up/down
            // inverted too, left by another app. Scarlett asks for Instant, its own left/right inversion, and up/down not inverted.
            var left = Convert.FromHexString("010102323205FF00FF02022D");
            Assert.True(LegionGyroReports.LooksLikeSettings(left));
            var settings = LegionGyroReports.SettingsFor(left, new GyroStickWanted(GamepadInputId.RT, 250, InvertHorizontal: false));
            Assert.Equal(LegionGyroReports.MappingInstant, settings[LegionGyroReports.MappingTypeAt]);
            Assert.Equal("01010164" + "6405FF00FF" + "0101" + "2D", Convert.ToHexString(settings));
            // The hold button is sub 0x05's, never a byte of these settings.
            Assert.Equal(
                Convert.ToHexString(LegionGyroReports.SettingsFor(left, new GyroStickWanted(GamepadInputId.Nothing, 250, false))),
                Convert.ToHexString(settings));
        }

        [Fact]
        public void OddReadsAreNotWrittenBack()
        {
            var padded = new byte[59];
            Shipped.CopyTo(padded, 0);
            Assert.True(LegionGyroReports.LooksLikeSettings(padded));
            Assert.Equal(LegionGyroReports.SettingsLength, LegionGyroReports.SettingsOf(padded).Length);
            Assert.False(LegionGyroReports.LooksLikeSettings(null));
            Assert.False(LegionGyroReports.LooksLikeSettings(new byte[59])); // the all-zero read the left controller once gave
            Assert.False(LegionGyroReports.LooksLikeSettings(Shipped[..11]));
            // Read as the 11 bytes first taken for it (the leading 01 dropped), the check must refuse it, as it did on the Go 2.
            Assert.False(LegionGyroReports.LooksLikeSettings(Shipped[1..]));
            var badType = (byte[])Shipped.Clone();
            badType[LegionGyroReports.MappingTypeAt] = 0;
            Assert.False(LegionGyroReports.LooksLikeSettings(badType));
        }

        [Fact]
        public void ActivationReadsKeepTheirOwnLength()
        {
            Assert.Equal("01", Convert.ToHexString(LegionGyroReports.ActivationOf(new byte[] { 0x01, 0, 0, 0 })!));
            Assert.Equal("0217", Convert.ToHexString(LegionGyroReports.ActivationOf(new byte[] { 0x02, 0x17, 0, 0 })!));
            Assert.Null(LegionGyroReports.ActivationOf(new byte[] { 0x00, 0x17 }));
            Assert.Null(LegionGyroReports.ActivationOf(Array.Empty<byte>()));
        }

        [Fact]
        public void TheOriginalIsKeptAndReadBack()
        {
            string kept = LegionGyroReports.Original(1, new byte[] { 0x01 }, Shipped);
            Assert.Equal("01|01|" + Convert.ToHexString(Shipped), kept);
            var back = LegionGyroReports.ParseOriginal(kept);
            Assert.NotNull(back);
            Assert.Equal(1, back!.Value.Output);
            Assert.Equal("01", Convert.ToHexString(back.Value.Activation));
            Assert.Equal(Convert.ToHexString(Shipped), Convert.ToHexString(back.Value.Settings));
            Assert.Equal("0217", Convert.ToHexString(LegionGyroReports.ParseOriginal(LegionGyroReports.Original(3, new byte[] { 2, 0x17 }, Shipped))!.Value.Activation));
            Assert.Null(LegionGyroReports.ParseOriginal(null));
            Assert.Null(LegionGyroReports.ParseOriginal("nonsense"));
            Assert.Null(LegionGyroReports.ParseOriginal("09|01|" + Convert.ToHexString(Shipped)));
            Assert.Null(LegionGyroReports.ParseOriginal("01|0217|" + Convert.ToHexString(Shipped)[..6]));
        }

        [Fact]
        public void RightStickIsTheDefault()
        {
            Assert.Equal(GyroTarget.RightStick, new GyroSettings().Target);
            Assert.Equal(GyroTarget.RightStick, GyroAim.Normalized(null).Target);
            Assert.Equal(GyroTarget.RightStick, GyroAim.Normalized(new GyroSettings { Target = (GyroTarget)7 }).Target);
            Assert.Equal(GyroTarget.Mouse, GyroAim.Normalized(new GyroSettings { Target = GyroTarget.Mouse }).Target);
        }

        [Fact]
        public void RightStickNeedsAControllerThatCan()
        {
            var stick = new GyroSettings { Enabled = true };
            Assert.True(GyroAim.UsesStick(stick, controllerCan: true));
            // Elsewhere (the Ally, a Legion Go without the commands) the same settings aim with the mouse.
            Assert.False(GyroAim.UsesStick(stick, controllerCan: false));
            Assert.False(GyroAim.UsesStick(new GyroSettings { Enabled = true, Target = GyroTarget.Mouse }, controllerCan: true));
        }

        [Fact]
        public void TheStickIsOnOnlyWhileTheGameIsInFront()
        {
            var on = new GyroSettings { Enabled = true };
            Assert.True(GyroAim.ShouldUseStick(on, controllerCan: true, menuOpen: false, sleeping: false, controllerHolder: null));
            Assert.False(GyroAim.ShouldUseStick(on, controllerCan: true, menuOpen: true, sleeping: false, controllerHolder: null));
            Assert.False(GyroAim.ShouldUseStick(on, controllerCan: true, menuOpen: false, sleeping: true, controllerHolder: null));
            Assert.False(GyroAim.ShouldUseStick(on, controllerCan: true, menuOpen: false, sleeping: false, controllerHolder: "Legion Space"));
            Assert.False(GyroAim.ShouldUseStick(on, controllerCan: false, menuOpen: false, sleeping: false, controllerHolder: null));
            Assert.False(GyroAim.ShouldUseStick(new GyroSettings(), controllerCan: true, menuOpen: false, sleeping: false, controllerHolder: null));
            Assert.False(GyroAim.ShouldUseStick(null, controllerCan: true, menuOpen: false, sleeping: false, controllerHolder: null));
            Assert.False(GyroAim.ShouldUseStick(new GyroSettings { Enabled = true, Target = GyroTarget.Mouse }, true, false, false, null));
        }

        [Fact]
        public void TheControllerIsAskedForWhatGyroAimingSays()
        {
            var settings = new GyroSettings { Enabled = true, HoldButton = GamepadInputId.RB, Sensitivity = 150, InvertHorizontal = true, VerticalScale = 50 };
            Assert.Equal(new GyroStickWanted(GamepadInputId.RB, 150, true), GyroAim.StickWanted(settings));
        }
    }
}
