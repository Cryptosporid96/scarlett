using System;
using System.Buffers.Binary;
using System.Globalization;
using Scarlett.Services;
using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The ROG Ally's video memory: decoding the newer setting's 64-byte answer, the older setting's fixed codes, the
    /// values that are never written, and how Settings shows a size and when it says it waits for a restart.
    /// </summary>
    public sealed class VideoMemoryTests
    {
        private const int Present = 0x10000;
        private const int HalfGigabyteUnits = 0x20000;
        private const int Unavailable = 0x80000;

        /// <summary>A newer setting's answer: the status, the stored value at bytes 4–7, and the values from i = 1 at 6 + 2i.</summary>
        private static byte[] Answer(int status, uint stored, params ushort[] values)
        {
            var answer = new byte[AsusVideoMemory.ListedAnswerLength];
            BinaryPrimitives.WriteInt32LittleEndian(answer, status);
            BinaryPrimitives.WriteUInt32LittleEndian(answer.AsSpan(4), stored);
            for (int i = 0; i < values.Length && 6 + 2 * (i + 1) + 1 < answer.Length; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(answer.AsSpan(6 + 2 * (i + 1)), values[i]);
            return answer;
        }

        [Fact]
        public void ListedSizesInHalfGigabyteUnits()
        {
            var sizes = AsusVideoMemory.DecodeListed(Answer(Present | HalfGigabyteUnits | 4, 4, 2, 4, 8));
            Assert.NotNull(sizes);
            Assert.Equal(512, sizes!.UnitMegabytes);
            Assert.Equal(new long[] { 0, 1024, 2048, 4096 }, sizes.Megabytes);
            Assert.Equal(2048, sizes.StoredMegabytes);
        }

        [Fact]
        public void ListedSizesInMegabytes()
        {
            var sizes = AsusVideoMemory.DecodeListed(Answer(Present | 3, 0, 512, 4096));
            Assert.NotNull(sizes);
            Assert.Equal(1, sizes!.UnitMegabytes);
            Assert.Equal(new long[] { 0, 512, 4096 }, sizes.Megabytes);
            // Entry 0 is always Auto, and a stored 0 is Auto.
            Assert.Equal(0, sizes.StoredMegabytes);
        }

        [Fact]
        public void ListedStoredValueIsReadFromBytesFourToSeven()
        {
            var answer = Answer(Present | HalfGigabyteUnits | 3, 0, 4, 8);
            BinaryPrimitives.WriteUInt32LittleEndian(answer.AsSpan(4), 8);
            Assert.Equal(4096, AsusVideoMemory.DecodeListed(answer)!.StoredMegabytes);
        }

        [Fact]
        public void ListedStoredValueNotOfferedIsUnknown()
        {
            var sizes = AsusVideoMemory.DecodeListed(Answer(Present | HalfGigabyteUnits | 3, 6, 4, 8));
            Assert.Null(sizes!.StoredMegabytes);
        }

        [Theory]
        [InlineData(0x0003)]                       // presence bit clear
        [InlineData(Present | Unavailable | 3)]    // unavailable bit set
        [InlineData(Present | 1)]                  // only Auto
        [InlineData(Present | 0)]
        [InlineData(-2)]                           // an error answer
        public void ListedNotAvailable(int status) =>
            Assert.Null(AsusVideoMemory.DecodeListed(Answer(status, 0, 4, 8)));

        [Fact]
        public void ListedAnswerTooShortIsNotAvailable() =>
            Assert.Null(AsusVideoMemory.DecodeListed(new byte[16]));

        [Fact]
        public void ListedCountIsCappedAtTwentyNine()
        {
            var values = new ushort[40];
            for (int i = 0; i < values.Length; i++) values[i] = (ushort)(i + 1);
            var sizes = AsusVideoMemory.DecodeListed(Answer(Present | 0xFFFF, 0, values));
            Assert.Equal(29, AsusVideoMemory.MaxListed);
            Assert.Equal(29, sizes!.Values.Count);
            Assert.Equal(0u, sizes.Values[0]);
            Assert.Equal(28u, sizes.Values[28]); // the last one, at bytes 62–63
        }

        [Fact]
        public void ListedSeventeenSizesAllRead()
        {
            var values = new ushort[17];
            for (int i = 0; i < values.Length; i++) values[i] = (ushort)(i + 1);
            var sizes = AsusVideoMemory.DecodeListed(Answer(Present | HalfGigabyteUnits | 18, 17, values));
            Assert.Equal(18, sizes!.Values.Count);
            Assert.Equal(17 * 512, sizes.StoredMegabytes);
        }

        [Fact]
        public void ListedWritesOnlyOfferedValues()
        {
            var sizes = AsusVideoMemory.DecodeListed(Answer(Present | HalfGigabyteUnits | 3, 0, 4, 8))!;
            Assert.Equal(0u, AsusVideoMemory.ListedValueFor(sizes, 0));
            Assert.Equal(4u, AsusVideoMemory.ListedValueFor(sizes, 2048));
            Assert.Equal(8u, AsusVideoMemory.ListedValueFor(sizes, 4096));
            Assert.Null(AsusVideoMemory.ListedValueFor(sizes, 3072));
            Assert.Null(AsusVideoMemory.ListedValueFor(sizes, 4));
        }

        [Theory]
        [InlineData(0, 0x000)]
        [InlineData(1024, 0x102)]
        [InlineData(2048, 0x103)]
        [InlineData(3072, 0x104)]
        [InlineData(4096, 0x105)]
        [InlineData(5120, 0x107)]
        [InlineData(6144, 0x108)]
        [InlineData(7168, 0x109)]
        [InlineData(8192, 0x106)] // out of order
        public void FixedTableBothWays(long megabytes, int code)
        {
            Assert.Equal(code, AsusVideoMemory.FixedCodeFor(megabytes));
            Assert.Equal(megabytes, AsusVideoMemory.FixedMegabytesFor(code));
        }

        [Fact]
        public void FixedSizesAreAutoThenOneToEightGigabytes() =>
            Assert.Equal(new long[] { 0, 1024, 2048, 3072, 4096, 5120, 6144, 7168, 8192 }, AsusVideoMemory.FixedMegabytes);

        [Fact]
        public void FixedAutoReadsBackAsOneHundredHex()
        {
            Assert.Equal(0, AsusVideoMemory.FixedMegabytesFor(0x100));
            Assert.Equal(0, AsusVideoMemory.FixedMegabytesFor(0x000));
        }

        [Theory]
        [InlineData(0x101)]
        [InlineData(0x10A)]
        [InlineData(0x001)]
        public void FixedUnknownCodeHasNoSize(int code) => Assert.Null(AsusVideoMemory.FixedMegabytesFor(code));

        [Fact]
        public void FixedSizeNotInTableHasNoCode() => Assert.Null(AsusVideoMemory.FixedCodeFor(512));

        [Fact]
        public void FixedReadStripsThePresenceBit()
        {
            Assert.Equal((true, 0x106), AsusVideoMemory.DecodeFixed(Present | 0x106));
            Assert.Equal((true, 0x100), AsusVideoMemory.DecodeFixed(Present | 0x100));
            Assert.False(AsusVideoMemory.DecodeFixed(0x106).Present);
            Assert.False(AsusVideoMemory.DecodeFixed(-2).Present);
        }

        [Theory]
        [InlineData(0x100)]
        [InlineData(0x101)]
        [InlineData(0x10A)]
        [InlineData(0x110106)]
        [InlineData(4)]
        public void FixedUnsafeOrUnknownValuesAreNeverWritten(int value)
        {
            Assert.False(AsusVideoMemory.MayWrite(AsusVideoMemory.FixedSetting, value));
            // The driver call itself refuses them, before the device is even opened.
            Assert.Null(AsusAcpi.Write(AsusVideoMemory.FixedSetting, value));
            Assert.False(AsusAcpi.Set(AsusVideoMemory.FixedSetting, value));
        }

        [Theory]
        [InlineData(0x000)]
        [InlineData(0x102)]
        [InlineData(0x106)]
        [InlineData(0x109)]
        public void FixedTableValuesMayBeWritten(int value) =>
            Assert.True(AsusVideoMemory.MayWrite(AsusVideoMemory.FixedSetting, value));

        [Fact]
        public void OtherSettingsAreNotLimited()
        {
            Assert.True(AsusVideoMemory.MayWrite(AsusVideoMemory.ListedSetting, 0x100));
            Assert.True(AsusVideoMemory.MayWrite(0x00120057, 80)); // the charge limit
        }

        [Theory]
        [InlineData(512, "512 MB")]
        [InlineData(1024, "1 GB")]
        [InlineData(1536, "1.5 GB")]
        [InlineData(4096, "4 GB")]
        [InlineData(6144, "6 GB")]
        [InlineData(16384, "16 GB")]
        [InlineData(2560, "2.5 GB")]
        [InlineData(1100, "1.1 GB")]
        public void SizeText(long megabytes, string expected) =>
            Assert.Equal(expected, VideoMemoryRules.Size(megabytes, CultureInfo.InvariantCulture));

        [Fact]
        public void SizeTextFollowsTheLanguagesDecimalSeparator() =>
            Assert.Equal("1,5 GB", VideoMemoryRules.Size(1536, CultureInfo.GetCultureInfo("it-IT")));

        [Theory]
        [InlineData(6144L, 4096L, 4096L, true)]   // Scarlett changed it this run
        [InlineData(0L, 4096L, 4096L, true)]      // changed to Auto this run
        [InlineData(4096L, 4096L, 4096L, false)]  // as in use
        [InlineData(4096L, 4096L, 4080L, false)]  // Windows reports a little less
        [InlineData(6144L, 6144L, 4096L, true)]   // changed before this run, both sizes
        [InlineData(0L, 0L, 512L, false)]         // Auto: can't be compared
        [InlineData(4096L, 4096L, null, false)]   // in use unknown
        [InlineData(null, 4096L, 4096L, false)]   // stored unknown
        [InlineData(4096L, null, 2048L, true)]
        public void AppliesAfterRestart(long? stored, long? firstRead, long? inUse, bool expected) =>
            Assert.Equal(expected, VideoMemoryRules.AppliesAfterRestart(stored, firstRead, inUse));
    }
}
