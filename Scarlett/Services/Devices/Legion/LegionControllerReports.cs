using Scarlett.Models;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>Which command set a Legion controller speaks, chosen by its USB product id (<see cref="LegionControllerReports.ProtocolFor"/>).</summary>
    internal enum LegionProtocol
    {
        /// <summary>
        /// Legion Go before its 2025 firmware (17EF:6182–6185): <c>05 &lt;len&gt; &lt;cmd&gt; &lt;sub&gt; &lt;dev&gt; … 01</c>,
        /// each controller addressed on its own (3 left, 4 right). No replies are documented.
        /// </summary>
        GoLegacy,
        /// <summary>
        /// Legion Go with 2025 firmware, and the Legion Go 2 (17EF:61EB–61EE): <c>05 &lt;id&gt; &lt;cmd&gt; &lt;sub&gt; &lt;dev&gt; data</c>,
        /// one light zone for both sticks, and a reply from the controller's MCU to every command.
        /// </summary>
        Go2025,
        /// <summary>Legion Go S (1A86:E310, E311), USB interface 3: <c>&lt;cmd&gt; &lt;sub&gt; data</c>, a reply to every command.</summary>
        GoS,
    }

    /// <summary>
    /// One report to send, as the controller sees it (for the Go and Go 2 with the report id 0x05 first; for the Go S
    /// without the zero report id Windows wants in front), and the command and sub-command of the reply it answers
    /// with (null: no reply is documented). <paramref name="LengthReply"/>: the reply is laid out as the older commands
    /// are, <c>04 &lt;len&gt; &lt;cmd&gt; &lt;sub&gt; &lt;device&gt; data</c>, for the device <paramref name="ReplyDevice"/>
    /// (<see cref="LegionControllerReports.IsReply(LegionProtocol, ReadOnlySpan{byte}, LegionCommand)"/>).
    /// </summary>
    internal sealed record LegionCommand(string Name, byte[] Bytes, byte? ReplyCmd = null, byte? ReplySub = null,
        bool LengthReply = false, byte? ReplyDevice = null)
    {
        public bool ExpectsReply => ReplyCmd != null;
    }

    /// <summary>The vibration strengths the Legion Go's controllers offer (the Go S has no documented command).</summary>
    internal enum LegionVibration { Off, Low, Medium, High }

    /// <summary>
    /// What the stick lights are to show: on or off, the effect (its place in <see cref="StickLightingReports.Effects"/>:
    /// static, breathing, colour cycle, rainbow), the colour at full strength, and the brightness in percent.
    /// </summary>
    internal readonly record struct LegionLook(bool On, int Effect, byte R, byte G, byte B, int Percent)
    {
        public static readonly LegionLook Off = new(false, 0, 0, 0, 0, 0);
    }

    /// <summary>
    /// The lights as read back from a controller that answers (2025 firmware, Go S): the mode (dynamic or custom), the
    /// profile in use, that profile's bytes (effect, R, G, B, brightness, speed) and whether the lights are on. Each is
    /// null when the controller didn't answer it.
    /// </summary>
    internal sealed record LegionLightsRead(byte? Mode, byte? Profile, byte[]? ProfileData, bool? On)
    {
        public bool Any => Mode != null || Profile != null || ProfileData != null || On != null;

        public string Describe() =>
            $"mode {(Mode is byte m ? m.ToString() : "?")}, profile {(Profile is byte p ? p.ToString() : "?")}, "
            + $"profile bytes {(ProfileData is { } d ? LegionControllerReports.Hex(d, d.Length) : "?")}, "
            + $"lights {(On is bool on ? on ? "on" : "off" : "?")}";
    }

    /// <summary>
    /// The reports that set the Legion controllers' stick lighting, vibration strength and touchpad, and how their replies read. Free of Windows calls so it can be tested; <see cref="LegionHid"/> sends them.
    /// Facts only, reimplemented from the projects' documented protocols (none of their code is included):
    /// <list type="bullet">
    /// <item>Linux hid-lenovo-go and hid-lenovo-go-s drivers, and their ABI documents (2025 firmware and the Go S: every
    /// command id, sub-command, value range and reply layout):
    /// https://github.com/torvalds/linux/blob/master/drivers/hid/hid-lenovo-go.c,
    /// https://github.com/torvalds/linux/blob/master/drivers/hid/hid-lenovo-go-s.c,
    /// https://github.com/torvalds/linux/blob/master/Documentation/ABI/testing/sysfs-driver-hid-lenovo-go</item>
    /// <item>Handheld Daemon (older Go firmware and the Go S, lighting and the Go S's sensor):
    /// https://github.com/hhd-dev/hhd/blob/master/src/hhd/device/legion_go/tablet/hid.py,
    /// https://github.com/hhd-dev/hhd/blob/master/src/hhd/device/legion_go/slim/hid.py</item>
    /// <item>Handheld Companion (the same, from Windows; report lengths and the collection):
    /// https://github.com/Valkirie/HandheldCompanion/blob/main/HandheldCompanion/Devices/Lenovo/LegionGoTablet.cs,
    /// https://github.com/Valkirie/HandheldCompanion/blob/main/HandheldCompanion/Devices/Lenovo/LegionGoSZ1.cs</item>
    /// <item>LegionGoRemapper (older Go firmware: lighting, and the only source for its vibration and touchpad commands):
    /// https://github.com/aarron-lee/LegionGoRemapper/blob/main/py_modules/legion_configurator.py</item>
    /// </list>
    /// Where the sources disagree, the majority is followed and the conflict is noted at the value.
    /// <para>Checked read-only on a Legion Go 2 (83N0, controller 17EF:61EB, MCU firmware 0x0260422A) on 2026-12-11: the
    /// configuration collection is MI_02, usage page 0xFFA0 usage 1, with one 64-byte output report (id 0x05) and one
    /// 64-byte input report (id 0x04). The 2025 firmware's reads below (version, light mode, light profile, lights on,
    /// vibration intensity, a profile's bytes) each got their answer within 15 ms, as input report 0x04 laid out
    /// <c>04 00 &lt;cmd&gt; &lt;sub&gt; &lt;device&gt; data</c>, among the controller's own status reports. No command
    /// that changes anything has been sent to a Go 2 yet, apart from the remap command (see <see cref="Remap"/>).</para>
    /// </summary>
    internal static class LegionControllerReports
    {
        /// <summary>Every report is 64 bytes as the controller sees it (all four sources; the kernel's GO_PACKET_SIZE, GO_S_PACKET_SIZE).</summary>
        public const int Length = 64;

        /// <summary>The Go and Go 2's output report id, first in every report on both firmwares.</summary>
        public const byte GoReportId = 0x05;

        /// <summary>
        /// The user light profile Scarlett writes and selects: 3, the one Handheld Daemon and Handheld Companion use on
        /// every model (profiles 1 and 2 stay as Legion Space left them).
        /// </summary>
        public const byte Profile = 0x03;

        /// <summary>
        /// The protocol for a controller's USB ids, or null for any other device. The original Go reports 6182–6185 on
        /// older firmware and 61EB–61EE (the Go 2's ids) once updated to the 2025 firmware; the kernel driver speaks
        /// the newer commands to 61EB–61EE, and a Go 2 answered them (see the class notes). Handheld Daemon, Handheld
        /// Companion and LegionGoRemapper send the older commands to 61EB–61EE too, so <see cref="LegionController"/>
        /// falls back to them when the newer ones go unanswered (an original Go on the 2025 firmware may need that).
        /// </summary>
        public static LegionProtocol? ProtocolFor(ushort vendorId, ushort productId) => (vendorId, productId) switch
        {
            (0x17EF, >= 0x6182 and <= 0x6185) => LegionProtocol.GoLegacy,
            (0x17EF, >= 0x61EB and <= 0x61EE) => LegionProtocol.Go2025,
            (0x1A86, 0xE310 or 0xE311) => LegionProtocol.GoS,
            _ => null,
        };

        /// <summary>
        /// The vendor id, product id and USB interface (null when the path has none) in a Windows HID device path, as
        /// "\\?\hid#vid_1a86&amp;pid_e310&amp;mi_03#…". Null when the path has no vendor and product id.
        /// </summary>
        /// <summary>
        /// Whether a Windows Dynamic Lighting device (a LampArray's PnP interface path) is a detachable Legion
        /// controller's: Lenovo's vendor id, one of the controller's product ids (it changes with the controller's mode)
        /// and USB interface 3, where a Legion Go 2 lists its LampArray ("\\?\HID#VID_17EF&amp;PID_61EB&amp;MI_03#…").
        /// </summary>
        public static bool IsControllerLampArray(string? deviceId) =>
            ParsePath(deviceId) is { Vid: 0x17EF, Interface: 3 } ids && ProtocolFor(ids.Vid, ids.Pid) != null;

        public static (ushort Vid, ushort Pid, int? Interface)? ParsePath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string p = path.ToLowerInvariant();
            ushort? HexAt(string key, int digits)
            {
                int at = p.IndexOf(key, StringComparison.Ordinal);
                if (at < 0 || at + key.Length + digits > p.Length) return null;
                return ushort.TryParse(p.AsSpan(at + key.Length, digits), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;
            }
            if (HexAt("vid_", 4) is not ushort vid || HexAt("pid_", 4) is not ushort pid) return null;
            return (vid, pid, HexAt("mi_", 2) is ushort mi ? mi : null);
        }

        // ── Older Go firmware ───────────────────────────────────────────
        // 05 <len> <cmd> <sub> <dev> data… 01, where len counts itself through the closing 01 (05 0C 72 01 … 01 has
        // 12 bytes from 0C on). The same in Handheld Daemon, Handheld Companion and LegionGoRemapper.

        /// <summary>The detachable controllers, addressed one at a time (all three sources).</summary>
        public const byte LegacyLeft = 0x03, LegacyRight = 0x04;
        private const byte LegacyCmdSetProfile = 0x72, LegacyCmdLoadProfile = 0x73, LegacyCmdEnable = 0x70, LegacyCmdVibration = 0x67, LegacyCmdTouchpad = 0x6B;

        /// <summary>
        /// The brightness byte's top: 63 in Handheld Daemon and Handheld Companion (64 steps), 100 in LegionGoRemapper's
        /// comment. The majority (and the safe side) is 63.
        /// </summary>
        public const int LegacyMaxBrightness = 63;

        /// <summary>
        /// The animated effects' period (0–63 in Handheld Daemon and Handheld Companion, which disagree on its direction:
        /// one sends 64 × (1 − speed), the other 64 × speed). The middle reads as a medium speed either way.
        /// </summary>
        public const byte LegacyPeriod = 32;

        private static byte[] Legacy(byte cmd, byte sub, byte dev, params byte[] data)
        {
            // The rest of the report is zeros, as Handheld Companion sends it (LegionGoRemapper pads with 0xCD; Handheld
            // Daemon sends only the bytes up to the closing 01). The length byte marks where the command ends either way.
            var buf = new byte[Length];
            buf[0] = GoReportId;
            buf[1] = (byte)(data.Length + 5);
            buf[2] = cmd;
            buf[3] = sub;
            buf[4] = dev;
            data.CopyTo(buf, 5);
            buf[5 + data.Length] = 0x01;
            return buf;
        }

        /// <summary><c>05 0C 72 01 &lt;dev&gt; &lt;mode 1–4&gt; R G B &lt;brightness&gt; &lt;period&gt; &lt;profile&gt; 01</c>: write a light profile.</summary>
        public static byte[] LegacyRgbProfile(byte dev, byte mode, byte r, byte g, byte b, byte brightness, byte period, byte profile) =>
            Legacy(LegacyCmdSetProfile, 0x01, dev, mode, r, g, b, brightness, period, profile);

        /// <summary><c>05 06 73 02 &lt;dev&gt; &lt;profile&gt; 01</c>: show a light profile.</summary>
        public static byte[] LegacyRgbLoad(byte dev, byte profile) => Legacy(LegacyCmdLoadProfile, 0x02, dev, profile);

        /// <summary><c>05 06 70 02 &lt;dev&gt; &lt;0|1&gt; 01</c>: lights on or off.</summary>
        public static byte[] LegacyRgbEnable(byte dev, bool on) => Legacy(LegacyCmdEnable, 0x02, dev, (byte)(on ? 1 : 0));

        /// <summary><c>05 06 67 02 &lt;dev&gt; &lt;0 off, 1 weak, 2 medium, 3 strong&gt; 01</c> (LegionGoRemapper only).</summary>
        public static byte[] LegacyVibration(byte dev, int level) => Legacy(LegacyCmdVibration, 0x02, dev, (byte)Math.Clamp(level, 0, 3));

        /// <summary>
        /// <c>05 06 6B 02 04 &lt;1 on | 0 off&gt; 01</c>: the touchpad on or off, addressed to the right controller, which
        /// carries it (LegionGoRemapper's create_touchpad_command; no read command is documented).
        /// </summary>
        public static byte[] LegacyTouchpad(bool on) => Legacy(LegacyCmdTouchpad, 0x02, LegacyRight, (byte)(on ? 1 : 0));

        // ── Back buttons as controller buttons ──────────────────────────
        // LegionGoRemapper's remap command (written for the original Legion Go, where it says M1 is not supported):
        // https://github.com/aarron-lee/LegionGoRemapper/blob/main/py_modules/legion_configurator.py
        // Tried on a Legion Go 2 (controller 17EF:61EB) on 2026-12-11, sent as below with the rest of the report 0xCD
        // (zeros were not tried): Y1 set to A on the left controller made Y1 act as the A button in Windows. The Go 2
        // answered it although Scarlett speaks the 2025 commands to it, so it is sent the same on every Go firmware.
        // While a button is remapped, its bit in the controller's button report (LegionButtons) still shows it pressed.

        private const byte LegacyCmdRemap = 0x6C;
        /// <summary>What the rest of a remap report is filled with: LegionGoRemapper's padding, as tried on the Go 2.</summary>
        public const byte RemapFill = 0xCD;

        /// <summary>
        /// The action codes of the remap command for the controller buttons Scarlett offers (DeviceButtons.ControllerButtons),
        /// and 0x00 for disabled (Target null). The stick directions it also has (0x04–0x07, 0x09–0x0C) aren't offered.
        /// Null for a button it has no code for.
        /// </summary>
        public static byte? RemapAction(GamepadInputId? target) => target switch
        {
            null => 0x00,
            GamepadInputId.LS => 0x03,
            GamepadInputId.RS => 0x08,
            GamepadInputId.DPadUp => 0x0D,
            GamepadInputId.DPadDown => 0x0E,
            GamepadInputId.DPadLeft => 0x0F,
            GamepadInputId.DPadRight => 0x10,
            GamepadInputId.A => 0x12,
            GamepadInputId.B => 0x13,
            GamepadInputId.X => 0x14,
            GamepadInputId.Y => 0x15,
            GamepadInputId.LB => 0x16,
            GamepadInputId.LT => 0x17,
            GamepadInputId.RB => 0x18,
            GamepadInputId.RT => 0x19,
            GamepadInputId.View => 0x23,
            GamepadInputId.Menu => 0x24,
            _ => null,
        };

        /// <summary>
        /// The controller a back button is on, by its remap code: Y1 (0x1C) and Y2 (0x1D) on the left one, the others on
        /// the right, by the hardware. Confirmed on the Go 2 for Y1 only; LegionController tries the other controller
        /// when one refuses.
        /// </summary>
        public static byte RemapController(byte button) => button is 0x1C or 0x1D ? LegacyLeft : LegacyRight;

        /// <summary>
        /// <c>05 07 6C 02 &lt;controller&gt; &lt;button&gt; &lt;action&gt; 01</c>, the rest <see cref="RemapFill"/>: a back
        /// button (its remap code) on one controller (3 left, 4 right) set to send a controller button, or 0x00 disabled.
        /// </summary>
        public static byte[] Remap(byte controller, byte button, byte action)
        {
            var buf = Legacy(LegacyCmdRemap, 0x02, controller, button, action);
            for (int i = 8; i < buf.Length; i++) buf[i] = RemapFill;
            return buf;
        }

        /// <summary>The remap command, answered as the older commands lay out their replies, for the controller it went to.</summary>
        public static LegionCommand RemapCommand(byte controller, byte button, byte action, string name) =>
            new(name, Remap(controller, button, action), LegacyCmdRemap, 0x02, LengthReply: true, ReplyDevice: controller);

        /// <summary>
        /// A remap reply's verdict from its data bytes (after <see cref="ReplyOffset"/>): seen on the Go 2,
        /// <c>04 06 6C 02 03 01 01</c> when the left controller took it (Y1 set to A, and Y1 disabled) and
        /// <c>04 07 6C 02 04 00 04 01</c> when the right one refused it (Y1 isn't on it). So 1 taken, 0 refused; null for
        /// no reply or anything else.
        /// </summary>
        public static bool? RemapTaken(byte[]? replyData) => replyData is { Length: > 0 } data
            ? data[0] switch { 1 => true, 0 => false, _ => null }
            : null;

        // ── 2025 Go firmware and the Go 2 ───────────────────────────────
        // 05 <id> <cmd> <sub> <device> data…, zeros after (the kernel's mcu_property_out). Id 0 is the MCU's
        // configuration; the device byte is 0 (unspecified) for everything Scarlett sends. Each command is answered on
        // the same collection with the same first five bytes: a set's first data byte is 0 when taken, a get's data
        // bytes are the value.

        private const byte McuConfig = 0x00, Unspecified = 0x00;
        public const byte GoGetFeature = 0x03, GoSetFeature = 0x04, GoGetMotor = 0x05, GoSetMotor = 0x06, GoGetRgb = 0x0F, GoSetRgb = 0x10;
        /// <summary>Feature sub-command: the lights on or off. Motor sub-command: the vibration intensity.</summary>
        public const byte GoFeatureLight = 0x08, GoMotorIntensity = 0x02;
        /// <summary>
        /// Feature sub-command: the touchpad on or off (the kernel's FEATURE_TOUCHPAD_ENABLE, sysfs touchpad/enabled), with
        /// the firmware's booleans. The kernel sends it, read and write, with the device byte 0 (UNSPECIFIED), as it does
        /// "lights on": hid-lenovo-go.c declares touchpad_enabled with LEGO_DEVICE_ATTR_RW(..., UNSPECIFIED, index,
        /// feature_status), and its reply handler keeps the first data byte whatever device byte comes back.
        /// </summary>
        public const byte GoFeatureTouchpad = 0x07;
        /// <summary>Light sub-commands: mode (1 dynamic, 2 custom), profile in use (1–3); a profile's data is profile + 3.</summary>
        public const byte GoRgbMode = 0x02, GoRgbProfile = 0x03;
        public const byte GoRgbCustom = 0x02;
        /// <summary>The firmware's booleans: 1 true, 2 false (0 is "unknown").</summary>
        public const byte GoTrue = 1, GoFalse = 2;
        /// <summary>
        /// Feature sub-command: the gamepad mode, 1 XInput (Xbox, USB id 61EB) or 2 DirectInput (61EC), read and written
        /// with the device byte 0 like the touchpad (the kernel's FEATURE_GAMEPAD_MODE, sysfs gamepad_mode, which its ABI
        /// documents for the Go and the Go 2). A change makes the controller leave the bus and come back with the other id,
        /// as the controller's own mode switch does: tried on a Go 2, 2026-12-15 (61EB surprise-removed 0.2 s after the
        /// write, 61EC there after 2.6 s, and back the same way). Protocol facts only; no driver code.
        /// </summary>
        public const byte GoFeatureGamepadMode = 0x0E;
        /// <summary>The gamepad modes' values.</summary>
        public const byte GoModeXInput = 1, GoModeDInput = 2;

        /// <summary>
        /// The 2025 firmware's light speed byte. The kernel stores 100 − speed (a delay), 0–100. The middle reads as a
        /// medium speed in either direction.
        /// </summary>
        public const byte GoSpeed = 50;

        private static byte[] Go(byte cmd, byte sub, params byte[] data)
        {
            var buf = new byte[Length];
            buf[0] = GoReportId;
            buf[1] = McuConfig;
            buf[2] = cmd;
            buf[3] = sub;
            buf[4] = Unspecified;
            data.CopyTo(buf, 5);
            return buf;
        }

        private static LegionCommand GoCommand(string name, byte cmd, byte sub, params byte[] data) => new(name, Go(cmd, sub, data), cmd, sub);

        // ── Legion Go S ─────────────────────────────────────────────────
        // <cmd> <sub> data…, zeros after (kernel, Handheld Daemon, Handheld Companion). Answered with the same first two
        // bytes; a set's first data byte is 0 when taken.

        public const byte GoSGetConfig = 0x03, GoSSetConfig = 0x04, GoSGetRgb = 0x0F, GoSSetRgb = 0x10;
        /// <summary>Configuration sub-command: the lights on or off.</summary>
        public const byte GoSRgbEnable = 0x06;
        /// <summary>Light sub-commands: mode (0 dynamic, 1 custom), profile in use (1–3); a profile's data is profile + 2.</summary>
        public const byte GoSRgbMode = 0x01, GoSRgbProfile = 0x02;
        public const byte GoSCustom = 0x01;

        /// <summary>
        /// The Go S's light speed byte: 0–100 in the kernel (as is) and Handheld Companion (inverted), 0–63 in Handheld
        /// Daemon (as is). The middle of the range they share reads as a medium speed in either direction.
        /// </summary>
        public const byte GoSSpeed = 50;

        private static byte[] GoS(byte cmd, byte sub, params byte[] data)
        {
            var buf = new byte[Length];
            buf[0] = cmd;
            buf[1] = sub;
            data.CopyTo(buf, 2);
            return buf;
        }

        private static LegionCommand GoSCommand(string name, byte cmd, byte sub, params byte[] data) => new(name, GoS(cmd, sub, data), cmd, sub);

        // ── Mappings ────────────────────────────────────────────────────

        /// <summary>
        /// Scarlett's effects (static, breathing, colour cycle, rainbow) as each protocol numbers them. Handheld Daemon
        /// maps its shared effect names the same way on the Ally and the Legions: its "rainbow" (the Ally's colour cycle)
        /// is the older firmware's "dynamic" and the Go S's "chroma"; its "spiral" (the Ally's rainbow) is "spiral" and
        /// "rainbow". The kernel names the 2025 and Go S effects monocolor, breathe, chroma, rainbow.
        /// </summary>
        public static byte EffectByte(LegionProtocol protocol, int effect)
        {
            int index = Math.Clamp(effect, 0, 3);
            // Older firmware: 1 solid, 2 pulse, 3 dynamic, 4 spiral. Others: 0 mono, 1 breathe, 2 chroma, 3 rainbow.
            return (byte)(protocol == LegionProtocol.GoLegacy ? index + 1 : index);
        }

        /// <summary>
        /// A brightness in percent as the protocol's byte: older firmware 0–63 (see <see cref="LegacyMaxBrightness"/>);
        /// the 2025 firmware and the Go S 0–100 (the kernel's max_brightness 0x64; Handheld Companion clamps the Go S to
        /// 100 too, Handheld Daemon to 63: the majority is 100).
        /// </summary>
        public static byte BrightnessByte(LegionProtocol protocol, int percent)
        {
            int p = Math.Clamp(percent, 0, 100);
            return (byte)(protocol == LegionProtocol.GoLegacy ? (p * LegacyMaxBrightness + 50) / 100 : p);
        }

        /// <summary>
        /// The look for Scarlett's lighting settings. The colour goes at full strength and the device's own brightness
        /// dims it, for every effect (Handheld Daemon offers brightness on all of them). The levels keep the Ally's
        /// steps (<see cref="StickLightingReports.LevelPercent"/>: 15, 45, 100), for the same reason: LEDs look brighter
        /// than their power. Off, or dark (download mode's screen-off): the lights switched off.
        /// </summary>
        public static LegionLook LookFor(StickLighting lighting, bool dark)
        {
            if (dark || !lighting.On) return LegionLook.Off;
            var colour = StickLightingReports.ColourOf(lighting.Colour);
            int percent = StickLightingReports.LevelPercent[StickLightingReports.Level(lighting)];
            return new LegionLook(true, StickLightingReports.EffectIndex(lighting.Effect), colour.R, colour.G, colour.B, percent);
        }

        /// <summary>
        /// The vibration strength for one of Scarlett's percentages (steps of 10): 0 off, 10–30 low, 40–70 medium,
        /// 80–90 high. 100 (or more) is null: the device's own setting, which Scarlett doesn't change.
        /// </summary>
        public static LegionVibration? VibrationFor(int percent) => percent switch
        {
            >= 100 => null,
            <= 0 => LegionVibration.Off,
            < 40 => LegionVibration.Low,
            < 80 => LegionVibration.Medium,
            _ => LegionVibration.High,
        };

        /// <summary>A strength as the protocol's number: older firmware 0 off to 3 strong; the 2025 firmware 1 off to 4 high.</summary>
        public static byte VibrationByte(LegionProtocol protocol, LegionVibration strength) =>
            (byte)(protocol == LegionProtocol.GoLegacy ? (int)strength : (int)strength + 1);

        /// <summary>A protocol's vibration number back as a strength, or null for one outside its range (0 on the 2025 firmware: unknown).</summary>
        public static LegionVibration? VibrationOf(LegionProtocol protocol, byte value) => protocol switch
        {
            LegionProtocol.GoLegacy when value <= 3 => (LegionVibration)value,
            LegionProtocol.Go2025 when value is >= 1 and <= 4 => (LegionVibration)(value - 1),
            _ => null,
        };

        /// <summary>
        /// What to put back on the older firmware when Scarlett's strength goes back to 100% ("the device's own"): it
        /// has no read command, and none of the sources documents the level it ships with. Scarlett's 100% means as
        /// strong as the game asks, so the strongest level.
        /// </summary>
        public const LegionVibration LegacyRestore = LegionVibration.High;

        // ── Command lists ───────────────────────────────────────────────

        /// <summary>
        /// The commands that show a look, in the order they are sent. Off: the lights switched off (both controllers on
        /// the older firmware). On: the older firmware writes profile 3 to each controller, shows it and switches the
        /// lights on (Handheld Daemon's and Handheld Companion's order); the 2025 firmware selects custom mode (only
        /// when <paramref name="setCustomMode"/>: the mode read back wasn't custom), selects profile 3, writes it and
        /// switches the lights on; the Go S switches the lights on, selects profile 3 and writes it (Handheld Daemon's
        /// order), after custom mode when <paramref name="setCustomMode"/>.
        /// </summary>
        public static IReadOnlyList<LegionCommand> LightsCommands(LegionProtocol protocol, LegionLook look, bool setCustomMode = false)
        {
            var list = new List<LegionCommand>();
            byte effect = EffectByte(protocol, look.Effect), brightness = BrightnessByte(protocol, look.Percent);
            switch (protocol)
            {
                case LegionProtocol.GoLegacy:
                    if (!look.On)
                    {
                        list.Add(new("lights off (left)", LegacyRgbEnable(LegacyLeft, false)));
                        list.Add(new("lights off (right)", LegacyRgbEnable(LegacyRight, false)));
                        break;
                    }
                    foreach (var (dev, side) in new[] { (LegacyLeft, "left"), (LegacyRight, "right") })
                        list.Add(new($"profile {Profile} ({side})", LegacyRgbProfile(dev, effect, look.R, look.G, look.B, brightness, LegacyPeriod, Profile)));
                    list.Add(new($"show profile {Profile} (left)", LegacyRgbLoad(LegacyLeft, Profile)));
                    list.Add(new($"show profile {Profile} (right)", LegacyRgbLoad(LegacyRight, Profile)));
                    list.Add(new("lights on (left)", LegacyRgbEnable(LegacyLeft, true)));
                    list.Add(new("lights on (right)", LegacyRgbEnable(LegacyRight, true)));
                    break;
                case LegionProtocol.Go2025:
                    if (!look.On)
                    {
                        list.Add(GoCommand("lights off", GoSetFeature, GoFeatureLight, GoFalse));
                        break;
                    }
                    if (setCustomMode) list.Add(GoCommand("custom mode", GoSetRgb, GoRgbMode, GoRgbCustom));
                    list.Add(GoCommand($"select profile {Profile}", GoSetRgb, GoRgbProfile, Profile));
                    list.Add(GoCommand($"profile {Profile}", GoSetRgb, (byte)(Profile + 3), effect, look.R, look.G, look.B, brightness, GoSpeed));
                    list.Add(GoCommand("lights on", GoSetFeature, GoFeatureLight, GoTrue));
                    break;
                case LegionProtocol.GoS:
                    if (!look.On)
                    {
                        list.Add(GoSCommand("lights off", GoSSetConfig, GoSRgbEnable, 0));
                        break;
                    }
                    list.Add(GoSCommand("lights on", GoSSetConfig, GoSRgbEnable, 1));
                    if (setCustomMode) list.Add(GoSCommand("custom mode", GoSSetRgb, GoSRgbMode, GoSCustom));
                    list.Add(GoSCommand($"select profile {Profile}", GoSSetRgb, GoSRgbProfile, Profile));
                    list.Add(GoSCommand($"profile {Profile}", GoSSetRgb, (byte)(Profile + 2), effect, look.R, look.G, look.B, brightness, GoSSpeed));
                    break;
            }
            return list;
        }

        /// <summary>The reads of the lights' state (mode, profile in use, on/off); none on the older firmware, which has no read command.</summary>
        public static IReadOnlyList<LegionCommand> ReadLightsCommands(LegionProtocol protocol) => protocol switch
        {
            LegionProtocol.Go2025 =>
            [
                GoCommand("read mode", GoGetRgb, GoRgbMode),
                GoCommand("read profile", GoGetRgb, GoRgbProfile),
                GoCommand("read lights on", GoGetFeature, GoFeatureLight),
            ],
            LegionProtocol.GoS =>
            [
                GoSCommand("read mode", GoSGetRgb, GoSRgbMode),
                GoSCommand("read profile", GoSGetRgb, GoSRgbProfile),
                GoSCommand("read lights on", GoSGetConfig, GoSRgbEnable),
            ],
            _ => [],
        };

        /// <summary>The read of one light profile's bytes (effect, R, G, B, brightness, speed), or null where there is none.</summary>
        public static LegionCommand? ReadProfileCommand(LegionProtocol protocol, byte profile) =>
            profile is < 1 or > 3 ? null
            : protocol switch
            {
                LegionProtocol.Go2025 => GoCommand($"read profile {profile}", GoGetRgb, (byte)(profile + 3)),
                LegionProtocol.GoS => GoSCommand($"read profile {profile}", GoSGetRgb, (byte)(profile + 2)),
                _ => null,
            };

        /// <summary>The read of whether the lights are on, or null where there is none.</summary>
        public static LegionCommand? ReadLightsOnCommand(LegionProtocol protocol) => protocol switch
        {
            LegionProtocol.Go2025 => GoCommand("read lights on", GoGetFeature, GoFeatureLight),
            LegionProtocol.GoS => GoSCommand("read lights on", GoSGetConfig, GoSRgbEnable),
            _ => null,
        };

        /// <summary>A "lights on" value as read: the 2025 firmware's 1 true / 2 false, the Go S's 1 / 0. Null for anything else.</summary>
        public static bool? LightsOnOf(LegionProtocol protocol, byte value) => protocol switch
        {
            LegionProtocol.Go2025 => value == GoTrue ? true : value == GoFalse ? false : null,
            LegionProtocol.GoS => value == 1 ? true : value == 0 ? false : null,
            _ => null,
        };

        /// <summary>Whether a mode read back is custom (the user profiles), on the protocols that have one.</summary>
        public static bool IsCustomMode(LegionProtocol protocol, byte mode) =>
            protocol == LegionProtocol.Go2025 ? mode == GoRgbCustom : mode == GoSCustom;

        /// <summary>
        /// The commands that set a vibration strength: both controllers on the older firmware, the one setting on the
        /// 2025 firmware. None on the Go S, which has no documented command.
        /// </summary>
        public static IReadOnlyList<LegionCommand> VibrationCommands(LegionProtocol protocol, LegionVibration strength)
        {
            byte value = VibrationByte(protocol, strength);
            return protocol switch
            {
                LegionProtocol.GoLegacy =>
                [
                    new($"vibration {strength} (left)", LegacyVibration(LegacyLeft, value)),
                    new($"vibration {strength} (right)", LegacyVibration(LegacyRight, value)),
                ],
                LegionProtocol.Go2025 => [GoCommand($"vibration {strength}", GoSetMotor, GoMotorIntensity, value)],
                _ => [],
            };
        }

        /// <summary>
        /// The commands that switch the touchpad: the 2025 firmware's feature status (1 on, 2 off), the older firmware's
        /// command to the right controller. None on the Go S, which has no documented command.
        /// </summary>
        public static IReadOnlyList<LegionCommand> TouchpadCommands(LegionProtocol protocol, bool on) => protocol switch
        {
            LegionProtocol.GoLegacy => [new($"touchpad {(on ? "on" : "off")}", LegacyTouchpad(on))],
            LegionProtocol.Go2025 => [GoCommand($"touchpad {(on ? "on" : "off")}", GoSetFeature, GoFeatureTouchpad, on ? GoTrue : GoFalse)],
            _ => [],
        };

        /// <summary>The read of whether the touchpad is on, or null where there is none (only the 2025 firmware has one).</summary>
        public static LegionCommand? ReadTouchpadCommand(LegionProtocol protocol) =>
            protocol == LegionProtocol.Go2025 ? GoCommand("read touchpad", GoGetFeature, GoFeatureTouchpad) : null;

        /// <summary>A touchpad state as read: the 2025 firmware's 1 on / 2 off. Null for anything else (0 is "unknown").</summary>
        public static bool? TouchpadOnOf(LegionProtocol protocol, byte value) =>
            protocol == LegionProtocol.Go2025 ? value == GoTrue ? true : value == GoFalse ? false : null : null;

        /// <summary>The write of the gamepad mode (XInput or DirectInput), or null where there is none (only the 2025 firmware has one).</summary>
        public static LegionCommand? GamepadModeCommand(LegionProtocol protocol, bool xinput) =>
            protocol == LegionProtocol.Go2025
                ? GoCommand($"gamepad mode {(xinput ? "XInput" : "DirectInput")}", GoSetFeature, GoFeatureGamepadMode, xinput ? GoModeXInput : GoModeDInput)
                : null;

        /// <summary>The read of the gamepad mode, or null where there is none (only the 2025 firmware has one).</summary>
        public static LegionCommand? ReadGamepadModeCommand(LegionProtocol protocol) =>
            protocol == LegionProtocol.Go2025 ? GoCommand("read gamepad mode", GoGetFeature, GoFeatureGamepadMode) : null;

        /// <summary>A gamepad mode as read: true XInput, false DirectInput; null for anything else (another mode, or unknown).</summary>
        public static bool? XInputModeOf(LegionProtocol protocol, byte value) =>
            protocol == LegionProtocol.Go2025 ? value == GoModeXInput ? true : value == GoModeDInput ? false : null : null;

        /// <summary>The read of the vibration strength, or null where there is none (only the 2025 firmware has one).</summary>
        public static LegionCommand? ReadVibrationCommand(LegionProtocol protocol) =>
            protocol == LegionProtocol.Go2025 ? GoCommand("read vibration", GoGetMotor, GoMotorIntensity) : null;

        // ── Replies ─────────────────────────────────────────────────────

        /// <summary>
        /// Where a reply's data starts in the report as Windows delivers it (report id first): the Go's replies carry
        /// the report id, the MCU id, the command, the sub-command and the device byte (5); the Go S's a zero report id
        /// Windows adds, the command and the sub-command (3).
        /// </summary>
        public static int ReplyOffset(LegionProtocol protocol) => protocol == LegionProtocol.GoS ? 3 : 5;

        /// <summary>
        /// Whether an input report, as Windows delivers it, answers a command. Go and Go 2: byte 1 is the MCU id (0;
        /// the original layout's button reports carry their length there), then the command and sub-command. The Go 2's
        /// own button reports also have 0 in byte 1 but 0xA1 in byte 2, which is no command Scarlett sends. Go S: a
        /// zero report id, then the command and sub-command.
        /// </summary>
        public static bool IsReply(LegionProtocol protocol, ReadOnlySpan<byte> report, byte cmd, byte sub)
        {
            int offset = ReplyOffset(protocol);
            if (report.Length <= offset) return false;
            return protocol == LegionProtocol.GoS
                ? report[0] == 0x00 && report[1] == cmd && report[2] == sub
                : report[1] == McuConfig && report[2] == cmd && report[3] == sub;
        }

        /// <summary>
        /// Whether an input report answers this command: <see cref="IsReply(LegionProtocol, ReadOnlySpan{byte}, byte, byte)"/>,
        /// or for a command answered the older way (<see cref="LegionCommand.LengthReply"/>), a length in byte 1, then the
        /// command, the sub-command and the device it went to (a Go 2 sent these replies to the remap command).
        /// </summary>
        public static bool IsReply(LegionProtocol protocol, ReadOnlySpan<byte> report, LegionCommand command)
        {
            if (command.ReplyCmd is not byte cmd || command.ReplySub is not byte sub) return false;
            // A command for one of the two controllers (the gyro's) is answered by that one: the device byte must match.
            if (!command.LengthReply)
                return IsReply(protocol, report, cmd, sub)
                    && (command.ReplyDevice is not byte to || protocol == LegionProtocol.GoS || report[4] == to);
            return protocol != LegionProtocol.GoS && report.Length > ReplyOffset(protocol)
                && report[1] >= 5 && report[2] == cmd && report[3] == sub
                && (command.ReplyDevice is not byte device || report[4] == device);
        }

        /// <summary>A reply's data bytes (after <see cref="ReplyOffset"/>).</summary>
        public static byte[] ReplyData(LegionProtocol protocol, ReadOnlySpan<byte> report)
        {
            int offset = ReplyOffset(protocol);
            return report.Length <= offset ? Array.Empty<byte>() : report[offset..].ToArray();
        }

        /// <summary>Whether a set command was taken: its reply's first data byte is 0 (the kernel's set_event_return).</summary>
        public static bool Taken(byte[]? replyData) => replyData is { Length: > 0 } && replyData[0] == 0;

        /// <summary>The first bytes of a report in hex, for the log.</summary>
        public static string Hex(byte[] bytes, int count = 14) =>
            bytes.Length == 0 ? "(empty)" : BitConverter.ToString(bytes, 0, Math.Min(count, bytes.Length)).Replace('-', ' ');
    }
}
