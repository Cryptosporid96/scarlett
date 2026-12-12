using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// What an ROG Ally's firmware says about the memory it sets aside for the graphics, and what may be written back:
    /// the plain decoding, with no call to the device, so it can be checked without one. Two settings exist. The newer
    /// one lists its own sizes; the older one has a fixed table of codes. Both apply only after the device restarts,
    /// and a read gives the size that will apply then.
    /// </summary>
    internal static class AsusVideoMemory
    {
        /// <summary>The newer setting: the firmware lists the sizes it offers (a ROG Xbox Ally X lists more than 16).</summary>
        public const uint ListedSetting = 0x000600C4;
        /// <summary>The older setting, with a fixed table of codes (the original ROG Ally).</summary>
        public const uint FixedSetting = 0x000600C1;

        /// <summary>How long the newer setting's answer is, and how many zero bytes follow the device id when it is asked.</summary>
        public const int ListedAnswerLength = 64;
        public const int ListedReadZeroBytes = 8;

        private const int PresentBit = 0x00010000;
        private const int HalfGigabyteUnitsBit = 0x00020000;
        private const int ListedUnavailableBit = 0x00080000;
        /// <summary>The most sizes the answer has room for: two bytes each, after the first six.</summary>
        internal const int MaxListed = (ListedAnswerLength - 6) / 2;

        /// <summary>The older setting's codes and the sizes they stand for (MB, 0 = Auto), smallest first. 8 GB's code is out of order.</summary>
        private static readonly (int Code, long Megabytes)[] FixedTable =
        {
            (0x000, 0),
            (0x102, 1024),
            (0x103, 2048),
            (0x104, 3072),
            (0x105, 4096),
            (0x107, 5120),
            (0x108, 6144),
            (0x109, 7168),
            (0x106, 8192),
        };

        /// <summary>What the older setting reads back once Auto was written.</summary>
        private const int FixedAutoReadBack = 0x100;

        /// <summary>
        /// The newer setting's answer: the values it offers in its own units (the first is always 0, Auto), how many MB
        /// one unit is, and the value stored for the next start.
        /// </summary>
        internal sealed record ListedSizes(IReadOnlyList<uint> Values, long UnitMegabytes, uint Stored)
        {
            /// <summary>The sizes in MB, in the firmware's order (0 = Auto first).</summary>
            public IReadOnlyList<long> Megabytes
            {
                get
                {
                    var list = new List<long>(Values.Count);
                    foreach (var value in Values) list.Add(value * UnitMegabytes);
                    return list;
                }
            }

            /// <summary>The stored size in MB when it is one of the values offered (0 = Auto); null otherwise.</summary>
            public long? StoredMegabytes => Contains(Stored) ? Stored * UnitMegabytes : null;

            private bool Contains(uint value)
            {
                foreach (var v in Values)
                    if (v == value) return true;
                return false;
            }
        }

        /// <summary>
        /// The newer setting's 64-byte answer, or null when the firmware doesn't offer it (its presence bit clear, its
        /// unavailable bit set, fewer than two sizes, or an answer too short). A value repeated, or 0 after the first,
        /// is left out.
        /// </summary>
        internal static ListedSizes? DecodeListed(ReadOnlySpan<byte> answer)
        {
            if (answer.Length < ListedAnswerLength) return null;
            int status = BinaryPrimitives.ReadInt32LittleEndian(answer);
            if ((status & PresentBit) == 0 || (status & ListedUnavailableBit) != 0) return null;
            int count = Math.Min(status & 0xFFFF, MaxListed);
            if (count < 2) return null;
            long unit = (status & HalfGigabyteUnitsBit) != 0 ? 512 : 1;
            var values = new List<uint> { 0 };
            for (int i = 1; i < count; i++)
            {
                uint value = BinaryPrimitives.ReadUInt16LittleEndian(answer.Slice(6 + 2 * i));
                if (!values.Contains(value)) values.Add(value);
            }
            if (values.Count < 2) return null;
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(answer.Slice(4));
            return new ListedSizes(values, unit, stored);
        }

        /// <summary>The value to write to the newer setting for a size (MB) the answer offers, or null for any other size.</summary>
        internal static uint? ListedValueFor(ListedSizes sizes, long megabytes)
        {
            foreach (var value in sizes.Values)
                if (value * sizes.UnitMegabytes == megabytes) return value;
            return null;
        }

        /// <summary>The older setting's sizes (MB, 0 = Auto first), smallest first.</summary>
        internal static IReadOnlyList<long> FixedMegabytes
        {
            get
            {
                var list = new List<long>(FixedTable.Length);
                foreach (var (_, megabytes) in FixedTable) list.Add(megabytes);
                return list;
            }
        }

        /// <summary>
        /// The older setting's read: whether the firmware has it (its presence bit, on an answer that isn't an error), and
        /// the code read with that bit taken off.
        /// </summary>
        internal static (bool Present, int Code) DecodeFixed(int answer) =>
            answer >= 0 && (answer & PresentBit) != 0 ? (true, answer & ~PresentBit) : (false, 0);

        /// <summary>The size (MB, 0 = Auto) an older setting's code stands for, or null for a code that isn't in the table.</summary>
        internal static long? FixedMegabytesFor(int code)
        {
            if (code == FixedAutoReadBack) return 0;
            foreach (var (c, megabytes) in FixedTable)
                if (c == code) return megabytes;
            return null;
        }

        /// <summary>The code to write to the older setting for a size (MB), or null for a size it doesn't have.</summary>
        internal static int? FixedCodeFor(long megabytes)
        {
            foreach (var (code, mb) in FixedTable)
                if (mb == megabytes) return code;
            return null;
        }

        /// <summary>
        /// A value may be written to <paramref name="device"/>: anything for other settings, only a code from the table for
        /// the older video memory setting. 0x100 and 0x101 are never written there: they can leave the device needing a
        /// hard reset. Checked by AsusAcpi's write itself.
        /// </summary>
        internal static bool MayWrite(uint device, int value)
        {
            if (device != FixedSetting) return true;
            if (value is 0x100 or 0x101) return false;
            foreach (var (code, _) in FixedTable)
                if (code == value) return true;
            return false;
        }
    }
}
