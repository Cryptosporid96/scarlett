using Scarlett.Services.FrameLimiter;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public class LimiterBlockTests
    {
        /// <summary>The block's memory as plain bytes, recording the order of the writes.</summary>
        private sealed class Bytes : ILimiterMemory
        {
            public readonly byte[] Data = new byte[LimiterBlock.Size];
            public readonly List<int> Writes = new();
            public uint ReadUInt32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(offset));
            public ulong ReadUInt64(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(Data.AsSpan(offset));
            public void Write(int offset, uint value)
            {
                Writes.Add(offset);
                BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(offset), value);
            }
            public void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(offset), value);
            public void Put64(int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Data.AsSpan(offset), value);
        }

        [Fact]
        public void OffsetsMatchTheHeader()
        {
            // ScarlettLimiter/limiter_block.h, numbers copied by hand: a change on either side fails here.
            Assert.Equal(0x4D494C53u, LimiterBlock.Magic);
            Assert.Equal(1u, LimiterBlock.Version);
            Assert.Equal(128, LimiterBlock.Size);
            Assert.Equal(0, LimiterBlock.MagicAt);
            Assert.Equal(4, LimiterBlock.VersionAt);
            Assert.Equal(8, LimiterBlock.LimitAt);
            Assert.Equal(12, LimiterBlock.OwnerAt);
            Assert.Equal(16, LimiterBlock.GenerationAt);
            Assert.Equal(20, LimiterBlock.ControlReservedAt);
            Assert.Equal(64, LimiterBlock.ControlSize);
            Assert.Equal(64, LimiterBlock.StatusAt);
            Assert.Equal(64, LimiterBlock.StateAt);
            Assert.Equal(68, LimiterBlock.ErrorAt);
            Assert.Equal(72, LimiterBlock.HooksAt);
            Assert.Equal(76, LimiterBlock.LibraryVersionAt);
            Assert.Equal(80, LimiterBlock.FramesSeenAt);
            Assert.Equal(88, LimiterBlock.FramesPacedAt);
            Assert.Equal(96, LimiterBlock.LastWaitAt);
            Assert.Equal(100, LimiterBlock.SeenGenerationAt);
            Assert.Equal(104, LimiterBlock.StatusReservedAt);
            Assert.Equal(64, LimiterBlock.StatusSize);
            // reserved[11] and reserved[6] fill each half exactly.
            Assert.Equal(LimiterBlock.ControlSize, LimiterBlock.ControlReservedAt + 11 * 4);
            Assert.Equal(LimiterBlock.Size, LimiterBlock.StatusReservedAt + 6 * 4);
            Assert.Equal(LimiterBlock.Size, LimiterBlock.ControlSize + LimiterBlock.StatusSize);
            Assert.Equal(1u, LimiterBlock.HookPresent);
            Assert.Equal(2u, LimiterBlock.HookPresent1);
            // The 64-bit counters are aligned, as the header writes them whole.
            Assert.Equal(0, LimiterBlock.FramesSeenAt % 8);
            Assert.Equal(0, LimiterBlock.FramesPacedAt % 8);
        }

        [Fact]
        public void StatesAndErrorsMatchTheHeader()
        {
            Assert.Equal(0u, (uint)LimiterState.None);
            Assert.Equal(1u, (uint)LimiterState.Loaded);
            Assert.Equal(2u, (uint)LimiterState.Hooked);
            Assert.Equal(3u, (uint)LimiterState.Failed);
            Assert.Equal(4u, (uint)LimiterState.Idle);
            Assert.Equal(0u, (uint)LimiterError.None);
            Assert.Equal(1u, (uint)LimiterError.Block);
            Assert.Equal(2u, (uint)LimiterError.NoDxgi);
            Assert.Equal(3u, (uint)LimiterError.SwapChain);
            Assert.Equal(4u, (uint)LimiterError.Hook);
        }

        [Fact]
        public void TheNamesMatchTheHeader()
        {
            Assert.Equal(@"Local\ScarlettLimiter-1234", LimiterBlock.Name(1234));
            Assert.Equal(@"Local\ScarlettLimiter-1234-wake", LimiterBlock.WakeName(1234));
        }

        [Fact]
        public void LimitPassing()
        {
            var memory = new Bytes();
            LimiterBlock.WriteControl(memory, LimiterBlock.MilliFps(40), 777, 3);
            Assert.Equal(LimiterBlock.Magic, memory.ReadUInt32(LimiterBlock.MagicAt));
            Assert.Equal(LimiterBlock.Version, memory.ReadUInt32(LimiterBlock.VersionAt));
            Assert.Equal(40_000u, LimiterBlock.ReadLimit(memory));
            Assert.Equal(40, LimiterBlock.Fps(LimiterBlock.ReadLimit(memory)));
            Assert.Equal(777u, memory.ReadUInt32(LimiterBlock.OwnerAt));
            Assert.Equal(3u, LimiterBlock.ReadGeneration(memory));
            // Little-endian on the wire: 40 000 = 0x9C40.
            Assert.Equal(new byte[] { 0x40, 0x9C, 0, 0 }, memory.Data[8..12]);
            // Off passes straight through.
            Assert.Equal(0u, LimiterBlock.MilliFps(0));
            Assert.Equal(0u, LimiterBlock.MilliFps(-5));
        }

        [Fact]
        public void GenerationIsWrittenLast()
        {
            var memory = new Bytes();
            LimiterBlock.WriteControl(memory, LimiterBlock.MilliFps(30), 1, 1);
            Assert.Equal(LimiterBlock.GenerationAt, memory.Writes[^1]);
            Assert.Single(memory.Writes, LimiterBlock.GenerationAt);
            var order = LimiterBlock.ControlWrites(30_000, 1, 1);
            Assert.Equal(LimiterBlock.GenerationAt, order[^1].Offset);
            // Scarlett never writes the library's half.
            Assert.All(memory.Writes, offset => Assert.True(offset < LimiterBlock.StatusAt));
        }

        [Fact]
        public void TheStatusHalfIsRead()
        {
            var memory = new Bytes();
            memory.Put(LimiterBlock.StateAt, 2);
            memory.Put(LimiterBlock.ErrorAt, 0);
            memory.Put(LimiterBlock.HooksAt, LimiterBlock.HookPresent | LimiterBlock.HookPresent1);
            memory.Put(LimiterBlock.LibraryVersionAt, 1);
            memory.Put64(LimiterBlock.FramesSeenAt, 1_000_000_000_000UL);
            memory.Put64(LimiterBlock.FramesPacedAt, 999);
            memory.Put(LimiterBlock.LastWaitAt, 4321);
            memory.Put(LimiterBlock.SeenGenerationAt, 7);
            var status = LimiterBlock.ReadStatus(memory);
            Assert.Equal(new LimiterStatus(LimiterState.Hooked, LimiterError.None, 3, 1, 1_000_000_000_000UL, 999, 4321, 7), status);
        }

        [Fact]
        public void ARealBlockRoundTrips()
        {
            if (!OperatingSystem.IsWindows()) return; // named mappings are Windows'
            int pid = 0x7F000000 + Random.Shared.Next(0xFFFFFF); // no real process has such an id
            using var block = LimiterBlock.OpenOrCreate(pid);
            Assert.False(block.Existed);
            block.Write(45);
            block.Write(60);
            Assert.Equal(60, block.LimitFps);
            using var again = LimiterBlock.OpenOrCreate(pid);
            Assert.True(again.Existed);
            Assert.Equal(60, again.LimitFps);
            Assert.Equal(LimiterState.None, again.Status.State);
            Assert.False(again.Wake()); // no library, no wake event
        }
    }
}
