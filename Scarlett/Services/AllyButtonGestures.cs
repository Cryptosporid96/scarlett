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
    /// </summary>
    internal sealed class AllyButtonGestures
    {
        internal const byte ArmouryCratePress = 56, ArmouryCrateLongPress = 167, ArmouryCrateLongPressEnd = 168;
        internal const byte LibraryPress = 147, CommandCenterPress = 166;
        /// <summary>The keys the chip's keyboard types for a held button (Windows virtual-key codes).</summary>
        internal const ushort CommandCenterHoldKey = 0x84 /* VK_F21 */, LibraryHoldKey = 0x85 /* VK_F22 */;
        // A hold's signal may repeat while the button stays down, or arrive both ways; a quiet second ends the hold.
        private const int HoldRepeatMs = 1000;

        /// <summary>The keys the chip types for a back paddle that has a stand-in key (GameControllerMapping.SentinelOf).</summary>
        internal const ushort LeftPaddleStandInKey = 0x7C /* VK_F13 */, RightPaddleStandInKey = 0x7D /* VK_F14 */;

        internal enum Kind { Tap, Hold }
        internal readonly record struct Gesture(Kind Kind, byte Button);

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
