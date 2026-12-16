using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Scarlett.Services.FrameLimiter
{
    /// <summary>What the library reports in the block's status half (limiter_block.h, State).</summary>
    internal enum LimiterState : uint
    {
        /// <summary>Not loaded: the block as Scarlett made it.</summary>
        None = 0,
        /// <summary>Loaded, hooks not in yet.</summary>
        Loaded = 1,
        /// <summary>Pacing, or passing straight through at limit 0.</summary>
        Hooked = 2,
        /// <summary>See the error; the library stays loaded and does nothing.</summary>
        Failed = 3,
        /// <summary>Its Scarlett ended: hooks taken out, waiting for the wake event.</summary>
        Idle = 4,
    }

    /// <summary>Why the library failed (limiter_block.h, Error).</summary>
    internal enum LimiterError : uint
    {
        None = 0,
        /// <summary>The block is missing, too small, or of another version.</summary>
        Block = 1,
        /// <summary>The game has not loaded dxgi.dll: it doesn't present through DirectX 10, 11 or 12.</summary>
        NoDxgi = 2,
        /// <summary>The throw-away swap chain could not be made.</summary>
        SwapChain = 3,
        /// <summary>Patching Present failed.</summary>
        Hook = 4,
    }

    /// <summary>The status half of the block, as the library last wrote it.</summary>
    internal readonly record struct LimiterStatus(LimiterState State, LimiterError Error, uint Hooks, uint LibraryVersion,
        ulong FramesSeen, ulong FramesPaced, uint LastWaitMicros, uint SeenGeneration)
    {
        public override string ToString() =>
            $"{State}{(Error != LimiterError.None ? " (" + Error + ")" : "")}, hooks {Hooks}, library v{LibraryVersion}, {FramesSeen} frames seen, {FramesPaced} paced, last wait {LastWaitMicros} µs, generation {SeenGeneration}";
    }

    /// <summary>The block's memory, read and written whole in aligned 32- and 64-bit pieces. A test gives its own.</summary>
    internal interface ILimiterMemory
    {
        uint ReadUInt32(int offset);
        ulong ReadUInt64(int offset);
        void Write(int offset, uint value);
    }

    /// <summary>
    /// The block Scarlett and its frame limiter library share, one per game process: the C# mirror of
    /// ScarlettLimiter/limiter_block.h, which is the contract (a test pins every offset here against its numbers).
    /// Scarlett writes the control half (the limit, its own process id, a generation written last) and reads the status
    /// half the library writes. The block is a page-file mapping named <c>Local\ScarlettLimiter-&lt;game pid&gt;</c>;
    /// both sides keep a handle, so a Scarlett started while a game is already hooked opens the same block again.
    /// </summary>
    internal sealed class LimiterBlock : IDisposable
    {
        public const uint Magic = 0x4D494C53; // "SLIM"
        public const uint Version = 1;
        public const int Size = 128;

        // Control, offset 0, written by Scarlett.
        public const int MagicAt = 0, VersionAt = 4, LimitAt = 8, OwnerAt = 12, GenerationAt = 16, ControlReservedAt = 20, ControlSize = 64;
        // Status, offset 64, written by the library.
        public const int StatusAt = 64, StateAt = 64, ErrorAt = 68, HooksAt = 72, LibraryVersionAt = 76, FramesSeenAt = 80,
            FramesPacedAt = 88, LastWaitAt = 96, SeenGenerationAt = 100, StatusReservedAt = 104, StatusSize = 64;

        /// <summary>Status hooks bits.</summary>
        public const uint HookPresent = 1, HookPresent1 = 2;

        public static string Name(int pid) => $@"Local\ScarlettLimiter-{pid}";
        public static string WakeName(int pid) => Name(pid) + "-wake";

        /// <summary>A limit in frames a second as the block has it: thousandths of a frame a second (0 = pass straight through).</summary>
        public static uint MilliFps(int fps) => fps <= 0 ? 0u : (uint)fps * 1000u;

        /// <summary>The block's limit back in whole frames a second (rounded).</summary>
        public static int Fps(uint milliFps) => (int)((milliFps + 500) / 1000);

        /// <summary>
        /// The control half's writes, in the order they are made: generation last, so the library never reads a new
        /// generation with an old limit beside it.
        /// </summary>
        public static IReadOnlyList<(int Offset, uint Value)> ControlWrites(uint limitMilliFps, uint ownerPid, uint generation) => new[]
        {
            (MagicAt, Magic), (VersionAt, Version), (LimitAt, limitMilliFps), (OwnerAt, ownerPid), (GenerationAt, generation),
        };

        /// <summary>Writes the control half, generation last, with a full fence before it.</summary>
        public static void WriteControl(ILimiterMemory memory, uint limitMilliFps, uint ownerPid, uint generation)
        {
            var writes = ControlWrites(limitMilliFps, ownerPid, generation);
            for (int i = 0; i < writes.Count; i++)
            {
                if (i == writes.Count - 1) Interlocked.MemoryBarrier();
                memory.Write(writes[i].Offset, writes[i].Value);
            }
        }

        public static uint ReadLimit(ILimiterMemory memory) => memory.ReadUInt32(LimitAt);
        public static uint ReadGeneration(ILimiterMemory memory) => memory.ReadUInt32(GenerationAt);

        public static LimiterStatus ReadStatus(ILimiterMemory memory) => new(
            (LimiterState)memory.ReadUInt32(StateAt), (LimiterError)memory.ReadUInt32(ErrorAt), memory.ReadUInt32(HooksAt),
            memory.ReadUInt32(LibraryVersionAt), memory.ReadUInt64(FramesSeenAt), memory.ReadUInt64(FramesPacedAt),
            memory.ReadUInt32(LastWaitAt), memory.ReadUInt32(SeenGenerationAt));

        // ── One game's block ──────────────────────────────────────

        private sealed class Mapped : ILimiterMemory
        {
            private readonly MemoryMappedViewAccessor _view;
            public Mapped(MemoryMappedViewAccessor view) => _view = view;
            public uint ReadUInt32(int offset) => _view.ReadUInt32(offset);
            public ulong ReadUInt64(int offset) => _view.ReadUInt64(offset);
            public void Write(int offset, uint value) => _view.Write(offset, value);
        }

        private readonly MemoryMappedFile _file;
        private readonly MemoryMappedViewAccessor _view;
        private readonly Mapped _memory;
        private uint _generation;

        public int Pid { get; }

        /// <summary>The block was already there: an earlier Scarlett made it, and the library may be loaded and idle.</summary>
        public bool Existed { get; }

        /// <summary>The limit last written here, in whole frames a second (0: pass straight through).</summary>
        public int LimitFps { get; private set; }

        private LimiterBlock(int pid, MemoryMappedFile file, bool existed)
        {
            Pid = pid;
            _file = file;
            Existed = existed;
            _view = file.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
            _memory = new Mapped(_view);
            // Carry on from the generation already there, so the library sees every write of this run as a change.
            _generation = existed ? ReadGeneration(_memory) : 0;
            LimitFps = existed && _view.ReadUInt32(MagicAt) == Magic ? Fps(ReadLimit(_memory)) : 0;
        }

        /// <summary>Opens the game's block, or makes it (zeroed by Windows) when there is none. Throws when neither works.</summary>
        public static LimiterBlock OpenOrCreate(int pid)
        {
            string name = Name(pid);
            try
            {
                return new LimiterBlock(pid, MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite), existed: true);
            }
            catch (FileNotFoundException) { }
            return new LimiterBlock(pid, MemoryMappedFile.CreateOrOpen(name, Size, MemoryMappedFileAccess.ReadWrite), existed: false);
        }

        /// <summary>Writes the limit and Scarlett's process id under a new generation.</summary>
        public void Write(int limitFps)
        {
            LimitFps = Math.Max(0, limitFps);
            WriteControl(_memory, MilliFps(LimitFps), (uint)Environment.ProcessId, ++_generation);
        }

        public LimiterStatus Status => ReadStatus(_memory);

        /// <summary>
        /// Tells an idle library its Scarlett is back (the library makes the event; there is none before it loads). False
        /// when there is no such event.
        /// </summary>
        public bool Wake()
        {
            if (!EventWaitHandle.TryOpenExisting(WakeName(Pid), out var wake)) return false;
            using (wake) return wake.Set();
        }

        public void Dispose()
        {
            _view.Dispose();
            _file.Dispose();
        }
    }
}
