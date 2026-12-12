using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// Keeps a button's own press from the game while a Secondary-function paddle is held (the ROG Allys whose controller
    /// chip Scarlett writes; experimental, on unless turned off). Scarlett sits beside the controller, so the only way to
    /// stop the game seeing A is to have the chip send something else for A: while the paddle is held, each button with
    /// a secondary function in the map in front types a stand-in key instead of its controller button. The game gets no
    /// controller button, a low-level keyboard hook (SecondaryKeyHook) swallows the key before any program sees it, and
    /// Scarlett reads the press from the hook to run the secondary. Letting the paddle go writes the map back.
    /// Only the buttons the chip remaps can be kept back: the triggers, View and Menu still reach the game.
    /// This part decides (which keys, what the chip gets, which presses the keys stand for); GameControllerMapping
    /// writes the chip and SecondaryKeyHook swallows the keys. Free of Windows calls so it can be tested.
    /// </summary>
    internal static class SecondarySilence
    {
        /// <summary>
        /// The stand-in keys, in the order they are given out: F15, then F1 to F12. The chip types only keys in its own
        /// table (AllyController.CanType); F13 and F14 are the paddles' own stand-ins. They are swallowed while in use,
        /// so a game never sees them unless the hook isn't there.
        /// </summary>
        internal static readonly ushort[] StandInKeys =
            { 0x7E, 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B };

        /// <summary>
        /// The buttons to keep back and the stand-in key each types: the buttons of <paramref name="chords"/> (the
        /// secondaries in effect in the map in front) that the chip can remap (<paramref name="remappable"/>), not the
        /// back buttons, in the order of the chords, one key each while keys last.
        /// </summary>
        internal static IReadOnlyDictionary<GamepadInputId, ushort> Plan(IEnumerable<SecondaryLayer.Chord> chords,
            IReadOnlyCollection<GamepadInputId> remappable)
        {
            var plan = new Dictionary<GamepadInputId, ushort>();
            foreach (var button in chords.Select(c => c.Button).Distinct())
            {
                if (plan.Count == StandInKeys.Length) break;
                if (button is GamepadInputId.BackLeft or GamepadInputId.BackRight || !remappable.Contains(button)) continue;
                plan[button] = StandInKeys[plan.Count];
            }
            return plan;
        }

        /// <summary>
        /// The chip's outputs while the paddle is held: <paramref name="normal"/> (what the map has the chip send) with
        /// each planned button typing its stand-in key instead (<paramref name="typing"/> makes that output).
        /// </summary>
        internal static Dictionary<GamepadInputId, TOutput> Outputs<TOutput>(IReadOnlyDictionary<GamepadInputId, TOutput> normal,
            IReadOnlyDictionary<GamepadInputId, ushort> plan, Func<ushort, TOutput> typing)
        {
            var outputs = normal.ToDictionary(e => e.Key, e => e.Value);
            foreach (var (button, key) in plan)
                if (outputs.ContainsKey(button)) outputs[button] = typing(key);
            return outputs;
        }

        /// <summary>
        /// The XInput bits the held stand-in keys stand for: a chord's mask (the button as the map in front shows it)
        /// for each planned button whose key <paramref name="isDown"/>. OR-ed with what the controller reports.
        /// </summary>
        internal static uint PressedMask(IEnumerable<SecondaryLayer.Chord> chords, IReadOnlyDictionary<GamepadInputId, ushort> plan,
            Func<ushort, bool> isDown)
        {
            uint mask = 0;
            foreach (var chord in chords)
                if (plan.TryGetValue(chord.Button, out var key) && isDown(key)) mask |= chord.Mask;
            return mask;
        }

        /// <summary>
        /// Why the buttons can't be kept back for this hold, or null when they can: switched off, nothing to keep back,
        /// another app writes the controller, the key hook isn't there (the game would get the stand-in keys), or a game
        /// is frozen by Quick Resume (a controller change while a game is frozen crashed Unity games, so the chip isn't
        /// touched then).
        /// </summary>
        internal static string? Blocked(bool on, int planned, bool chipWritten, bool hookReady, bool gameFrozen) =>
            !on ? "switched off" : planned == 0 ? "no button to keep back" : !chipWritten ? "Scarlett isn't writing the controller"
            : !hookReady ? "the key hook isn't set" : gameFrozen ? "a game is frozen by Quick Resume" : null;
    }
}
