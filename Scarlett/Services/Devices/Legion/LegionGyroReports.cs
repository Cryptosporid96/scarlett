using Scarlett.Models;
using System;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Legion Go 2's gyro commands (2025 firmware), for the controller's own gyro to right stick (LegionGyroStick).
    /// Laid out as the other 2025 commands, <c>05 00 &lt;cmd&gt; &lt;sub&gt; &lt;device&gt; data</c>, answered with
    /// <c>04 00 &lt;cmd&gt; &lt;sub&gt; &lt;device&gt; data</c>; a set's first data byte is 0 when taken.
    /// <para>Found on the maintainer's Go 2 (controller 17EF:61EB) on 2026-12-16: the controller's replies were read
    /// while Legion Space 1.4.4.41 changed its gyro settings, and two sets were then sent and read back by hand. Each
    /// controller has its own gyro (device 3 left, 4 right): get 0x0D, set 0x0E.</para>
    /// <list type="bullet">
    /// <item>Sub 0x02, what the gyro drives: 1 nothing (what both read before), 3 the right stick (Legion Space's "As
    /// Right Stick"). Setting 1 was taken and read back 1.</item>
    /// <item>Sub 0x05, the activation buttons: <c>01</c> always, <c>02 17</c> while Left Trigger is held (0x17, the
    /// remap command's code for LT). Setting <c>01</c> was taken and read back <c>01</c>.</item>
    /// <item>Sub 0x03, 12 bytes of settings, <c>01 01 01 32 32 05 FF 00 FF 01 01 2D</c> as shipped. Byte 2 is the
    /// mapping type: 1 Instant (the stick follows how fast the device turns and is back at the centre when it is held
    /// still), 2 Continuous (the stick follows the angle the device is turned to, so it stays pushed until it is turned
    /// back). Bytes 3 and 4 are the sensitivity left/right and up/down, 0–100 (50 as shipped). Bytes 9 and 10 invert
    /// left/right and up/down (1 no, 2 yes). The rest is written back as read.</item>
    /// </list>
    /// <para>Sub 0x03's layout is from how Legion Space 1.4.4.41 builds it (its Go 2 gyro module sets Mapping Type in
    /// byte 2, Sensitivity in bytes 3–4 and Axis Reverse in bytes 9–10, with 0 for Instant and not reversed, and its
    /// controller library adds 1 to bytes 2, 9 and 10 before sending), and agrees with the reads. The first version of
    /// this took byte 2 for invert and byte 9 for always/held from a capture: on dev .73 "Invert left and right" then
    /// switched the controller to Continuous, which made the view keep turning while the device was held turned.</para>
    /// Protocol facts only.
    /// </summary>
    internal static class LegionGyroReports
    {
        public const byte Get = 0x0D, Set = 0x0E;
        public const byte SubOutput = 0x02, SubSettings = 0x03, SubActivation = 0x05;
        /// <summary>The right controller's gyro (3 is the left one's).</summary>
        public const byte RightController = 0x04;
        /// <summary>Sub 0x02's values.</summary>
        public const byte OutputNothing = 1, OutputRightStick = 3;
        /// <summary>Sub 0x03's length, and its bytes Scarlett changes.</summary>
        public const int SettingsLength = 12, MappingTypeAt = 2, SensitivityXAt = 3, SensitivityYAt = 4, InvertXAt = 9, InvertYAt = 10;
        /// <summary>Byte 2's values: Instant follows how fast the device turns, Continuous the angle it is turned to.</summary>
        public const byte MappingInstant = 1, MappingContinuous = 2;
        /// <summary>The firmware's booleans here: 1 no, 2 yes.</summary>
        public const byte No = 1, Yes = 2;

        private static byte[] Report(byte cmd, byte sub, params byte[] data)
        {
            var buf = new byte[LegionControllerReports.Length];
            buf[0] = LegionControllerReports.GoReportId;
            buf[1] = 0x00;
            buf[2] = cmd;
            buf[3] = sub;
            buf[4] = RightController;
            data.CopyTo(buf, 5);
            return buf;
        }

        private static LegionCommand Command(string name, byte cmd, byte sub, params byte[] data) =>
            new(name, Report(cmd, sub, data), cmd, sub, ReplyDevice: RightController);

        public static LegionCommand ReadOutput() => Command("read the right gyro's output", Get, SubOutput);
        public static LegionCommand ReadSettings() => Command("read the right gyro's settings", Get, SubSettings);
        public static LegionCommand ReadActivation() => Command("read the right gyro's activation buttons", Get, SubActivation);

        public static LegionCommand SetOutput(byte output) =>
            Command(output == OutputRightStick ? "right gyro to the right stick" : $"right gyro's output back to {output}", Set, SubOutput, output);

        public static LegionCommand SetSettings(byte[] settings) => Command("right gyro's settings", Set, SubSettings, settings);

        public static LegionCommand SetActivation(byte[] data) => Command("right gyro's activation buttons", Set, SubActivation, data);

        /// <summary>Whether a read of sub 0x02 is an output the firmware has (1–4; 0 would be "unknown").</summary>
        public static bool IsOutput(byte value) => value is >= 1 and <= 4;

        /// <summary>
        /// The activation buttons as read, without the zeros after them: <c>01</c> always, <c>02 17</c> while one button
        /// is held, so the first byte is taken as the length, itself included. Null for anything else.
        /// </summary>
        public static byte[]? ActivationOf(byte[]? data) =>
            data is { Length: > 0 } && data[0] is >= 1 and <= 7 && data.Length >= data[0] ? data.AsSpan(0, data[0]).ToArray() : null;

        /// <summary>
        /// The activation buttons for a hold button: <c>01</c> for none (always), <c>02 &lt;code&gt;</c> for one, with the
        /// remap command's code for it (LT 0x17, as seen; RT, LB and RB by the same table, unverified here).
        /// </summary>
        public static byte[] ActivationData(GamepadInputId hold) =>
            ButtonCode(hold) is byte code ? new byte[] { 0x02, code } : new byte[] { 0x01 };

        /// <summary>The code for a hold button gyro aiming offers (LT, RT, LB, RB), or null for Always and anything else.</summary>
        public static byte? ButtonCode(GamepadInputId hold) => hold is GamepadInputId.LT or GamepadInputId.RT or GamepadInputId.LB or GamepadInputId.RB
            ? LegionControllerReports.RemapAction(hold)
            : null;

        /// <summary>
        /// Gyro aiming's sensitivity in percent as the firmware's 0–100: 100% is the firmware's own 50, so the default
        /// feels as Legion Space ships it; double is the most it takes. How it feels in games is untried.
        /// </summary>
        public static byte SensitivityByte(int percent) => (byte)Math.Clamp((int)Math.Round(percent / 2.0, MidpointRounding.AwayFromZero), 1, 100);

        /// <summary>Whether a read of sub 0x03 looks like its settings, before any of it is written back.</summary>
        public static bool LooksLikeSettings(byte[]? data) =>
            data is { Length: >= SettingsLength }
            && data[MappingTypeAt] is MappingInstant or MappingContinuous
            && data[InvertXAt] is No or Yes && data[InvertYAt] is No or Yes
            && data[SensitivityXAt] <= 100 && data[SensitivityYAt] <= 100;

        /// <summary>The first 12 bytes of a read (the settings), for keeping and writing back.</summary>
        public static byte[] SettingsOf(byte[] data) => data.AsSpan(0, SettingsLength).ToArray();

        /// <summary>The gyro as found, for LegionControllerSettings.GyroStickOriginal: "output|activation|settings" in hex.</summary>
        public static string Original(byte output, byte[] activation, byte[] settings) =>
            $"{output:X2}|{Convert.ToHexString(activation)}|{Convert.ToHexString(SettingsOf(settings))}";

        /// <summary>A kept original back as bytes, or null when it doesn't read as one (then nothing is put back).</summary>
        public static (byte Output, byte[] Activation, byte[] Settings)? ParseOriginal(string? text)
        {
            var parts = text?.Split('|');
            if (parts is not { Length: 3 }) return null;
            try
            {
                var output = Convert.FromHexString(parts[0]);
                var activation = Convert.FromHexString(parts[1]);
                var settings = Convert.FromHexString(parts[2]);
                if (output is not [var o] || !IsOutput(o) || ActivationOf(activation) is not { } a || a.Length != activation.Length
                    || !LooksLikeSettings(settings) || settings.Length != SettingsLength) return null;
                return (o, activation, settings);
            }
            catch (FormatException) { return null; }
        }

        /// <summary>
        /// The settings read (<paramref name="current"/>) with what Scarlett sets: Instant, so the stick moves only while
        /// the device turns; the sensitivity; left/right inverted as asked and up/down not (whatever another app left).
        /// When it activates is sub 0x05's (ActivationData).
        /// </summary>
        public static byte[] SettingsFor(byte[] current, GyroStickWanted wanted)
        {
            var settings = SettingsOf(current);
            settings[MappingTypeAt] = MappingInstant;
            settings[SensitivityXAt] = settings[SensitivityYAt] = SensitivityByte(wanted.Sensitivity);
            settings[InvertXAt] = wanted.InvertHorizontal ? Yes : No;
            settings[InvertYAt] = No;
            return settings;
        }
    }
}
