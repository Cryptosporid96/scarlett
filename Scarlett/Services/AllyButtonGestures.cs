using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Turns what the Ally's extra buttons send into taps and holds. The chip decides by itself what a press
    /// is and only reports the result. On a ROG Xbox Ally X (USB 0B05:1B4C, measured 2026-12-05 with the Armoury
    /// Crate SE service stopped) a short press arrives on the buttons' vendor collection as the button's code followed
    /// by a zero within milliseconds, however the button is pressed: a pulse, so the zero does not mark the button
    /// coming up and a press cannot be timed there. So every press code is a tap, passed on at once, and a zero means
    /// nothing.
    /// Holds arrive somewhere else: about one second into a hold, the controller chip's own keyboard interface
    /// (HID\VID_0B05&amp;PID_1B4C&amp;MI_03) types a key, a down followed by an up 1 ms later: F21 (VK 0x84) for a held
    /// Command Center button, F22 (VK 0x85) for a held Library button. A hold sends no click code (147/166) at all,
    /// neither when the key is typed nor when the button is let go. Each was seen twice. ASUS's ACPI event feed mirrors
    /// only the clicks. Armoury Crate SE, when it runs, presumably turns these keys into its own long-press actions.
    /// A key-down of F21 from the chip is a hold of Command Center (166), of F22 a hold of Library (147), when that
    /// button has a hold shortcut; otherwise, and for key-ups and every other key, nothing.
    /// The older Allys are said to report a hold of the Armoury Crate button as a code of its own: 167 while held,
    /// 168 when let go (named in the Linux hid-asus driver and in Handheld Companion; not yet seen by Scarlett).
    /// 167 is that button's hold when it has a hold shortcut, raised once per hold. Whether their chip also types
    /// F21/F22 is not known either. Armoury Crate (56) and Library (147) count as one button for holds, so one physical
    /// hold that arrives both ways (167 and F22) is raised once: a second hold of the same button within a second of the
    /// last one is ignored (168 ends the hold early).
    /// 165 (0xA5) is the back paddles while they carry the chip's default binding (keyboard-type codes 0x8E/0x8F):
    /// both paddles send the same 165, then a zero when let go. Seen once on the Xbox Ally X on 2026-12-05 right after
    /// wake, before Scarlett rewrote the mapping: 5A-A5, then 5A-00 729 ms later. G-Helper (both the M1 and M2 keys,
    /// zero = released) and Linux hid-asus ("ROG Ally left back") agree. It passes on as a tap like any other code.
    /// The ROG Xbox Ally X20 (board RC74X) is read differently, on an inference nobody has measured: its owner's
    /// report (0.2.6, 2026-12-13) that holding Command Center runs whatever the Library button's press is set to, and
    /// Armoury Crate's own name for that hold there ("Long press: Armoury Crate SE"), fit a held Command Center button
    /// sending the Armoury Crate button's code, 56, which every other model counts as a Library press. So on that model
    /// (<see cref="CommandCenterHoldsByArmouryCrateCode"/>) the Armoury Crate button's codes belong to Command Center:
    /// 56 and 167 are its hold when it has a hold shortcut, raised once per hold together with F21 (the same quiet
    /// second), 168 is nothing and ends nothing, and none of them is ever a tap. What a held Library button sends there
    /// is not known (not F22, by the same report).
    /// The X20's right-hand button (Armoury Crate's "Action" button, Scarlett's Library button) has codes of its own
    /// (<see cref="ActionButtonByOwnCodes"/>): 160 (0xA0) for a press, as the other models' 147, followed by a zero 1 ms
    /// later however long it is held (measured on an X20 by the ally-x20-steamos project; also in Handheld Daemon and in
    /// rog-ally-x20-steamos-speaker-qam-fix), and 164 (0xA4) for a hold (Handheld Daemon only, beside the older Xbox
    /// Allys' 167). So there 160 is a tap of the Library button and 164 its hold when it has a hold shortcut, raised once
    /// per hold together with F22, and a 160 within the hold's quiet second is taken for that hold's let-go, not a press.
    /// Scarlett did nothing with either before, so the button did nothing. Not seen by Scarlett yet.
    /// </summary>
    internal sealed class AllyButtonGestures
    {
        internal const byte ArmouryCratePress = 56, ArmouryCrateLongPress = 167, ArmouryCrateLongPressEnd = 168;
        internal const byte LibraryPress = 147, CommandCenterPress = 166;
        /// <summary>The ROG Xbox Ally X20's right-hand (Action / Library) button: its press and its hold.</summary>
        internal const byte X20ActionPress = 160, X20ActionHold = 164;
        /// <summary>The keys the chip's keyboard types for a held button (Windows virtual-key codes).</summary>
        internal const ushort CommandCenterHoldKey = 0x84 /* VK_F21 */, LibraryHoldKey = 0x85 /* VK_F22 */;
        // A hold's signal may repeat while the button stays down, or arrive both ways; a quiet second ends the hold.
        private const int HoldRepeatMs = 1000;

        /// <summary>The keys the chip types for a back paddle that has a stand-in key (GameControllerMapping.SentinelOf).</summary>
        internal const ushort LeftPaddleStandInKey = 0x7C /* VK_F13 */, RightPaddleStandInKey = 0x7D /* VK_F14 */;

        /// <summary>The back paddles' code while they carry the chip's default binding.</summary>
        internal const byte PaddlesDefault = 165;

        internal enum Kind { Tap, Hold }
        internal readonly record struct Gesture(Kind Kind, byte Button);

        // Whether the Armoury Crate button's codes (56, 167, 168) are a hold of Command Center on this device.
        private readonly bool _armouryCrateCodesHoldCommandCenter;
        // Whether the X20's own codes (160, 164) are the Library button on this device.
        private readonly bool _actionButtonByOwnCodes;

        /// <param name="armouryCrateCodesHoldCommandCenter">
        /// Whether the Armoury Crate button's codes are a hold of the Command Center button on this device
        /// (<see cref="CommandCenterHoldsByArmouryCrateCode"/>); false: they are the Armoury Crate button's own.
        /// </param>
        /// <param name="actionButtonByOwnCodes">
        /// Whether the Library button reports with the X20's codes, 160 and 164 (<see cref="ActionButtonByOwnCodes"/>).
        /// </param>
        /// <summary>
        /// Asked at each of the X20's own codes: whether they act as the Library button now. The app ties it to the
        /// Experimental channel (ExperimentalFeature.X20ActionButton); off, the codes do nothing, as before they were known.
        /// </summary>
        internal Func<bool> ActionButtonAllowed { get; init; } = () => true;

        internal AllyButtonGestures(bool armouryCrateCodesHoldCommandCenter = false, bool actionButtonByOwnCodes = false)
        {
            _armouryCrateCodesHoldCommandCenter = armouryCrateCodesHoldCommandCenter;
            _actionButtonByOwnCodes = actionButtonByOwnCodes;
        }

        /// <summary>
        /// Whether an Ally (by its board code; null: not a known Ally) reports its Library button with the X20's own
        /// codes, 160 for a press and 164 for a hold: the ROG Xbox Ally X20 only (see the class summary).
        /// </summary>
        internal static bool ActionButtonByOwnCodes(string? boardPrefix) =>
            boardPrefix == Power.AllyModel.XboxAllyX20Board;

        /// <summary>
        /// Whether an Ally (by its model's board code, AllyModel.BoardPrefix; null: not a known Ally) reports a held
        /// Command Center button with the Armoury Crate button's codes: the ROG Xbox Ally X20 only, by inference (see the
        /// class summary). Every other model keeps 56 as its Armoury Crate / Library button.
        /// </summary>
        internal static bool CommandCenterHoldsByArmouryCrateCode(string? boardPrefix) =>
            boardPrefix == Power.AllyModel.XboxAllyX20Board;

        /// <summary>Whether this code, on this device, is part of a hold of Command Center and never a press of its own.</summary>
        internal bool IsCommandCenterHoldCode(byte code) =>
            _armouryCrateCodesHoldCommandCenter && code is ArmouryCratePress or ArmouryCrateLongPress or ArmouryCrateLongPressEnd;

        /// <summary>Whether Scarlett knows what a code on the buttons' collection is (on some model). Zero is no code.</summary>
        internal static bool IsKnownCode(byte code) =>
            code is 0 or ArmouryCratePress or ArmouryCrateLongPress or ArmouryCrateLongPressEnd or LibraryPress or CommandCenterPress or PaddlesDefault
                or X20ActionPress or X20ActionHold;

        // When the last hold signal of each button arrived (raised or ignored as a repeat); null: no hold going on.
        private long? _libraryHoldAt, _commandCenterHoldAt;

        // When each paddle's stand-in key last came up (as the chip's keyboard reported it); long.MinValue: not yet.
        // Written on the listener's thread, read there too when a click arrives (and from tests).
        private long _leftStandInUpAt = long.MinValue, _rightStandInUpAt = long.MinValue;

        /// <summary>A paddle's stand-in key went down or came up on the chip's keyboard. Any other key is ignored.</summary>
        internal void StandInKey(ushort vk, bool up, long now)
        {
            if (vk != LeftPaddleStandInKey && vk != RightPaddleStandInKey) return;
            ref long at = ref vk == LeftPaddleStandInKey ? ref _leftStandInUpAt : ref _rightStandInUpAt;
            // Down again: the release before it no longer counts.
            at = up ? now : long.MinValue;
        }

        /// <summary>
        /// Whether a paddle's stand-in key came up within the last <paramref name="withinMs"/>: a device button let go
        /// together with the paddle reports its click a moment after the paddle's key is up.
        /// </summary>
        internal bool StandInReleasedWithin(ushort vk, int withinMs, long now)
        {
            long at = vk == LeftPaddleStandInKey ? _leftStandInUpAt : vk == RightPaddleStandInKey ? _rightStandInUpAt : long.MinValue;
            return at != long.MinValue && now - at >= 0 && now - at <= withinMs;
        }

        /// <summary>The button (by press code) a key from the chip's keyboard holds, or null for any other key.</summary>
        internal static byte? HoldButtonForKey(ushort vk) => vk switch
        {
            CommandCenterHoldKey => CommandCenterPress,
            LibraryHoldKey => LibraryPress,
            _ => null,
        };

        /// <summary>A report arrived on the buttons' collection.</summary>
        /// <param name="hasHold">Whether a button (by its press code) has a hold shortcut right now.</param>
        internal Gesture? Report(byte code, long now, Func<byte, bool> hasHold)
        {
            if (code == 0) return null;
            if (_actionButtonByOwnCodes && code is (X20ActionHold or X20ActionPress) && !ActionButtonAllowed())
                return new(Kind.Tap, code); // a code nothing is set for: does nothing
            if (_actionButtonByOwnCodes && code == X20ActionHold)
                return hasHold(LibraryPress) ? Hold(LibraryPress, now) : null;
            if (_actionButtonByOwnCodes && code == X20ActionPress)
            {
                // A press code right after this button's hold signal is that hold being let go, not a press of its own.
                if (_libraryHoldAt is { } heldAt && now - heldAt >= 0 && now - heldAt < HoldRepeatMs) return null;
                return new(Kind.Tap, LibraryPress);
            }
            if (IsCommandCenterHoldCode(code))
            {
                // The end code leaves the hold's quiet second running: whatever else this hold still sends is the same hold.
                if (code == ArmouryCrateLongPressEnd || !hasHold(CommandCenterPress)) return null;
                return Hold(CommandCenterPress, now);
            }
            if ((code == ArmouryCrateLongPress || code == ArmouryCrateLongPressEnd) && hasHold(ArmouryCratePress))
            {
                if (code == ArmouryCrateLongPressEnd) { _libraryHoldAt = null; return null; }
                return Hold(ArmouryCratePress, now);
            }
            return new(Kind.Tap, code);
        }

        /// <summary>A key arrived from the chip's own keyboard (never from any other keyboard).</summary>
        /// <param name="up">Whether the key went up (RI_KEY_BREAK).</param>
        internal Gesture? Key(ushort vk, bool up, long now, Func<byte, bool> hasHold)
        {
            if (up || HoldButtonForKey(vk) is not { } button || !hasHold(button)) return null;
            return Hold(button, now);
        }

        private Gesture? Hold(byte button, long now)
        {
            ref long? last = ref button == CommandCenterPress ? ref _commandCenterHoldAt : ref _libraryHoldAt;
            bool repeat = last is { } at && now - at < HoldRepeatMs;
            last = now;
            return repeat ? null : new(Kind.Hold, button);
        }
    }
}
