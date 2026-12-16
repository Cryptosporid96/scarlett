using Scarlett.Services.Power;
using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Where the Legion Go's extra buttons are in its controller's reports. Legion L (left, by default opens Legion
    /// Space) and Legion R (right, by default opens Lenovo's quick settings), the back buttons Y1–Y3 and M1–M3 (M1–M3
    /// on the Go and Go 2's right controller back, Y1–Y3 the grips and the right controller's side) and the mouse wheel's
    /// click are not gamepad buttons: Windows' Xbox controller has only its ten. They only show up in the controller's
    /// vendor HID collection (usage page 0xFFA0, usage 1), the collection Legion Space reads. Layouts as Windows' Raw
    /// Input delivers them, which is always report id first (0 when the device has none):
    ///   Legion Go         04 3C 74 …: report id 0x04, the length (60), then 0x74 for input (other values answer
    ///                     settings commands). Byte 18: 0x80 Legion L, 0x40 Legion R (then stick clicks and the D-pad);
    ///                     19: face buttons and shoulders; 20: 0x80 Y1, 0x40 Y2, 0x20 Y3, 0x10 M1, 0x08 M2, 0x04 M3,
    ///                     then View and Menu; 21: 0x80 the wheel's click
    ///   Legion Go 2       04 00 A1 …: the same layout two bytes earlier (front 16, back 18, extra 19). Seen on a Go 2
    ///                     (83N0, 17EF:61EB, MCU firmware 0x0260422A) on 2026-12-11: about 42 reports a second, all
    ///                     with this header, and the battery, attachment, centred stick (0x80) and wheel-idle (0x80)
    ///                     bytes each exactly two places before where the Go has them. Each button was then pressed
    ///                     on that Go 2 and seen at its position: Legion L, Legion R, Y1 to Y3, M1 to M3, the wheel.
    ///   Legion Go S       00 …: no report id, 32 data bytes (USB interface 6; interface 3 is for settings); first data
    ///                     byte: 0x01 Legion L, 0x02 Legion R (its back buttons aren't read here)
    /// Sources (facts only, no code taken):
    ///   InputPlumber      https://github.com/ShadowBlip/InputPlumber/blob/main/src/drivers/legion_go/hid_report.rs
    ///                     (XInputDataReport: report_id, report_size, hid_cmd 0x74, bytes 18–21) and
    ///                     https://github.com/ShadowBlip/InputPlumber/blob/main/src/drivers/legion_go_s/hid_report.rs
    ///   Handheld Companion https://github.com/Valkirie/HandheldCompanion/tree/main/HandheldCompanion/Controllers/Lenovo
    ///                     (FRONT_IDX 18, BACK_IDX 20 with the report id kept; Go S read through hidapi, which drops a
    ///                     zero report id)
    ///   Handheld Daemon   https://github.com/hhd-dev/hhd/blob/master/src/hhd/device/legion_go/tablet/const.py
    /// <see cref="AllyButtons"/> does the listening: Legion L and R act as the Ally's Command Center and Library
    /// buttons; the back buttons and the wheel's click are device buttons of their own (<see cref="Extras"/>), with a
    /// press and a release each.
    /// </summary>
    internal static class LegionButtons
    {
        internal const ushort UsagePage = 0xFFA0, Usage = 0x0001;

        [Flags]
        internal enum Buttons
        {
            None = 0, LegionL = 1, LegionR = 2,
            Y1 = 4, Y2 = 8, Y3 = 16, M1 = 32, M2 = 64, M3 = 128,
            /// <summary>The mouse wheel pressed (on the right controller's back).</summary>
            WheelClick = 256,
        }

        /// <summary>
        /// The buttons that are device buttons of their own (DeviceButtons.ExtrasOn), by their id in the maps. Not Legion
        /// L and R, which stand for the Ally's Command Center and Library buttons. A newly identified button is one bit in
        /// <see cref="Buttons"/>, its place in <see cref="Decode"/>, and one entry here.
        /// </summary>
        internal static readonly (Buttons Bit, string Id)[] Extras =
        {
            (Buttons.Y1, DeviceButtons.Y1), (Buttons.Y2, DeviceButtons.Y2), (Buttons.Y3, DeviceButtons.Y3),
            (Buttons.M1, DeviceButtons.M1), (Buttons.M2, DeviceButtons.M2), (Buttons.M3, DeviceButtons.M3),
            (Buttons.WheelClick, DeviceButtons.WheelClick),
        };

        /// <summary>
        /// Which extra buttons went down and which came up between two readings of the held buttons, as (id, down)
        /// pairs in <see cref="Extras"/>' order.
        /// </summary>
        internal static System.Collections.Generic.List<(string Id, bool Down)> ExtraChanges(Buttons before, Buttons now)
        {
            var changes = new System.Collections.Generic.List<(string, bool)>();
            foreach (var (bit, id) in Extras)
                if ((before & bit) != (now & bit)) changes.Add((id, (now & bit) != 0));
            return changes;
        }

        /// <summary>USB product ids of the detachable controllers (vendor 17EF).</summary>
        private static readonly ushort[] DetachableProducts =
        {
            0x6182, 0x6183, 0x6184, 0x6185, // Xbox, DirectInput, dual DirectInput and FPS modes
            0x61EB, 0x61EC, 0x61ED, 0x61EE, // the same four on 2025 firmware and the Go 2
        };

        /// <summary>Whether a gamepad's USB ids are a Legion Go's own controls, not a controller plugged into it.</summary>
        internal static bool IsBuiltInGamepad(ushort vendorId, ushort productId) =>
            (vendorId == 0x17EF && Array.IndexOf(DetachableProducts, productId) >= 0) ||
            (vendorId == 0x1A86 && productId is 0xE310 or 0xE311);

        /// <summary>Whether a device path (any interface) is a Legion controller's: a detachable one or the Go S's built-in one.</summary>
        internal static bool IsControllerPath(string devicePath)
        {
            string path = devicePath.ToUpperInvariant();
            if (path.Contains("VID_17EF")) return Array.Exists(DetachableProducts, id => path.Contains($"PID_{id:X4}"));
            return path.Contains("VID_1A86") && (path.Contains("PID_E310") || path.Contains("PID_E311"));
        }

        /// <summary>Which Legion controller a HID device path belongs to, or null for any other device.</summary>
        internal static LegionControllerKind? Match(string devicePath)
        {
            string path = devicePath.ToUpperInvariant();
            if (path.Contains("VID_17EF"))
                return Array.Exists(DetachableProducts, id => path.Contains($"PID_{id:X4}")) ? LegionControllerKind.Detachable : null;
            if (path.Contains("VID_1A86") && (path.Contains("PID_E310") || path.Contains("PID_E311")) && path.Contains("MI_06"))
                return LegionControllerKind.BuiltIn;
            return null;
        }

        /// <summary>The detachable controllers' input report id; the original layout's length and input marker; the Go 2's input marker.</summary>
        internal const byte DetachableReportId = 0x04, DetachableLength = 0x3C, DetachableInput = 0x74, Go2Input = 0xA1;
        /// <summary>The original layout's front-button byte (Legion L and R); back and extra buttons are 2 and 3 bytes on.</summary>
        internal const int DetachableFrontByte = 18;
        /// <summary>The Go 2 layout's front-button byte: the original's, two bytes earlier.</summary>
        internal const int Go2FrontByte = 16;

        /// <summary>
        /// Where a detachable controller's report keeps its front buttons, by its header (null: not a button report).
        /// <c>04 xx 74</c> is the original layout (the length in byte 1 isn't checked: firmware may state another);
        /// <c>04 00 A1</c> is the Go 2's.
        /// </summary>
        internal static int? FrontByteOf(ReadOnlySpan<byte> report)
        {
            if (report.Length < 3 || report[0] != DetachableReportId) return null;
            if (report[2] == DetachableInput) return DetachableFrontByte;
            if (report[1] == 0x00 && report[2] == Go2Input) return Go2FrontByte;
            return null;
        }

        /// <summary>
        /// The Legion buttons held in one report as Windows delivers it (report id first; 0 when the device has none),
        /// or null when it isn't a button report.
        /// </summary>
        internal static Buttons? Decode(LegionControllerKind kind, ReadOnlySpan<byte> report)
        {
            if (kind == LegionControllerKind.Detachable)
            {
                if (FrontByteOf(report) is not int at || report.Length <= at + 3) return null;
                byte front = report[at], back = report[at + 2], extra = report[at + 3];
                var held = ((front & 0x80) != 0 ? Buttons.LegionL : 0) | ((front & 0x40) != 0 ? Buttons.LegionR : 0);
                if ((back & 0x80) != 0) held |= Buttons.Y1;
                if ((back & 0x40) != 0) held |= Buttons.Y2;
                if ((back & 0x20) != 0) held |= Buttons.Y3;
                if ((back & 0x10) != 0) held |= Buttons.M1;
                if ((back & 0x08) != 0) held |= Buttons.M2;
                if ((back & 0x04) != 0) held |= Buttons.M3;
                if ((extra & 0x80) != 0) held |= Buttons.WheelClick;
                return held;
            }
            // The Go S has no report ids, so Windows puts a zero in front of its 32 data bytes.
            if (report.Length < 2 || report[0] != 0) return null;
            return ((report[1] & 0x01) != 0 ? Buttons.LegionL : 0) | ((report[1] & 0x02) != 0 ? Buttons.LegionR : 0);
        }

        /// <summary>The face-button byte's bits for the triggers pulled: A 0x80, B 0x40, X 0x20, Y 0x10, LB 0x08, LT 0x04, RB 0x02, RT 0x01.</summary>
        internal const byte LeftTriggerBit = 0x04, RightTriggerBit = 0x01;

        /// <summary>
        /// Whether each trigger is pulled in a detachable controller's report, each on its own, or null when it isn't a
        /// button report (or comes from the Go S, whose layout isn't read here). The gamepad Windows makes of the
        /// controller (xusb22's HID collection) puts both triggers on one axis, so pulling both reads as pulling neither;
        /// this report has a bit for each, in the byte after the front buttons (the Go's byte 19, the Go 2's 17), which
        /// InputPlumber (legion_go/hid_report.rs: d_trigger_l, d_trigger_r) and Handheld Daemon
        /// (legion_go/tablet/const.py: lt, rt) both place there.
        /// </summary>
        internal static (bool Left, bool Right)? DecodeTriggers(LegionControllerKind kind, ReadOnlySpan<byte> report)
        {
            if (kind != LegionControllerKind.Detachable || FrontByteOf(report) is not int at || report.Length <= at + 1) return null;
            byte face = report[at + 1];
            return ((face & LeftTriggerBit) != 0, (face & RightTriggerBit) != 0);
        }
    }
}
