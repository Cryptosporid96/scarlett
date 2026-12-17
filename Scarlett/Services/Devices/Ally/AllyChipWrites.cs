using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What one mapping write to an Ally's controller chip sends (AllyController.Apply): the chip's gamepad mode first
    /// when it hasn't been set since the chip last came up, and then every button pair, or else only the pairs whose
    /// mapping differs from what was last written.
    /// <para>
    /// Why the mode: the chip keeps a mapping table for each of its modes (gamepad, WASD, mouse) and a mapping write
    /// goes to the table of the mode it is in. Every other program that writes it sets the mode first and then writes
    /// all the pairs: G-Helper (AllyControl.ApplyMode), Handheld Daemon (COMMANDS_GAME starts with MODE_GAME) and the
    /// Linux hid-asus-ally driver (_gamepad_set_mode, then _gamepad_apply_all). Scarlett wrote the pairs without it, so a
    /// chip left in another mode (by Armoury Crate's desktop mode, or G-Helper's mouse mode outside games) would get
    /// Scarlett's mapping in that mode's table. A back button set to a keyboard key types in any mode, but one set to a
    /// controller button sends it only through the gamepad, which matches the report that keys work on the back
    /// buttons and A or B don't. Unverified on a device: Scarlett's maintainer had no Ally to try it on.
    /// </para>
    /// Pure: the tests check it.
    /// </summary>
    internal static class AllyChipWrites
    {
        /// <summary>One button pair's mapping as the chip takes it: the first button's type and code, then the second's.</summary>
        internal readonly record struct PairMapping(byte Type, byte Code, byte Type2, byte Code2);

        /// <summary>A write: whether the mode goes first, and the pairs to write after it, in order.</summary>
        internal sealed record Plan(bool SetMode, IReadOnlyList<byte> Pairs);

        /// <summary>
        /// The write that brings the chip to <paramref name="wanted"/> (pair index → mapping, in the chip's order).
        /// <paramref name="modeSet"/>: the gamepad mode was sent since the chip last came up. While it wasn't, the mode
        /// goes first and every pair follows, since a mode change brings that mode's table into use and what was written
        /// before it may be in another table. Otherwise only the pairs that differ from <paramref name="written"/>.
        /// </summary>
        internal static Plan For(bool modeSet, IReadOnlyDictionary<byte, PairMapping> written,
            IReadOnlyList<KeyValuePair<byte, PairMapping>> wanted)
        {
            var pairs = new List<byte>();
            foreach (var (pair, mapping) in wanted)
                if (!modeSet || !written.TryGetValue(pair, out var had) || had != mapping) pairs.Add(pair);
            return new Plan(!modeSet, pairs);
        }
    }
}
