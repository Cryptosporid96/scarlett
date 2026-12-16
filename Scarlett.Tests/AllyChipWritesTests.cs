using Scarlett.Services.Devices;
using System.Collections.Generic;
using Xunit;
using Mapping = Scarlett.Services.Devices.AllyChipWrites.PairMapping;

namespace Scarlett.Tests
{
    /// <summary>What a mapping write sends to an Ally's controller chip (AllyChipWrites): the gamepad mode first, then the pairs.</summary>
    public sealed class AllyChipWritesTests
    {
        private const byte Pad = 1, Keyboard = 2;
        private static readonly Mapping ABSelf = new(Pad, 0x01, Pad, 0x02);
        /// <summary>The back paddles (pair 8) sending A and B, as King26 set them.</summary>
        private static readonly Mapping PaddlesAB = new(Pad, 0x01, Pad, 0x02);
        private static readonly Mapping PaddlesKeys = new(Keyboard, 0x1C, Keyboard, 0x32);

        private static List<KeyValuePair<byte, Mapping>> Wanted(Mapping paddles) => new()
        {
            new(0x05, ABSelf),
            new(0x08, paddles),
        };

        [Fact]
        public void TheFirstWriteSetsTheGamepadModeAndWritesEveryPair()
        {
            var plan = AllyChipWrites.For(modeSet: false, new Dictionary<byte, Mapping>(), Wanted(PaddlesAB));
            Assert.True(plan.SetMode);
            Assert.Equal(new byte[] { 0x05, 0x08 }, plan.Pairs);
        }

        [Fact]
        public void AfterTheModeOnlyChangedPairsAreWritten()
        {
            var written = new Dictionary<byte, Mapping> { [0x05] = ABSelf, [0x08] = PaddlesKeys };
            var plan = AllyChipWrites.For(modeSet: true, written, Wanted(PaddlesAB));
            Assert.False(plan.SetMode);
            Assert.Equal(new byte[] { 0x08 }, plan.Pairs);
        }

        [Fact]
        public void NothingChangedWritesNothing()
        {
            var written = new Dictionary<byte, Mapping> { [0x05] = ABSelf, [0x08] = PaddlesAB };
            var plan = AllyChipWrites.For(modeSet: true, written, Wanted(PaddlesAB));
            Assert.False(plan.SetMode);
            Assert.Empty(plan.Pairs);
        }

        [Fact]
        public void WhenTheModeIsForgottenEveryPairIsWrittenAgainEvenIfUnchanged()
        {
            // What was written may be in another mode's table: the chip came up again, or another program left it in
            // its mouse or WASD mode.
            var written = new Dictionary<byte, Mapping> { [0x05] = ABSelf, [0x08] = PaddlesAB };
            var plan = AllyChipWrites.For(modeSet: false, written, Wanted(PaddlesAB));
            Assert.True(plan.SetMode);
            Assert.Equal(new byte[] { 0x05, 0x08 }, plan.Pairs);
        }

        [Fact]
        public void PairsKeepTheChipsOrder()
        {
            var wanted = new List<KeyValuePair<byte, Mapping>> { new(0x01, ABSelf), new(0x08, PaddlesAB), new(0x04, ABSelf) };
            Assert.Equal(new byte[] { 0x01, 0x08, 0x04 }, AllyChipWrites.For(false, new Dictionary<byte, Mapping>(), wanted).Pairs);
        }

        [Fact]
        public void NoMappingSendsNoMode()
        {
            // Another app has the buttons (only trigger ranges are written): no mapping, and the caller passes modeSet.
            var plan = AllyChipWrites.For(modeSet: true, new Dictionary<byte, Mapping>(), new List<KeyValuePair<byte, Mapping>>());
            Assert.False(plan.SetMode);
            Assert.Empty(plan.Pairs);
        }
    }
}
