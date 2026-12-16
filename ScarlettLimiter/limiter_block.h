// The block Scarlett and its frame limiter library share: one per game process.
//
// Scarlett creates a page-file mapping named  Local\ScarlettLimiter-<game pid>  (kBlockSize bytes, zeroed), writes the
// control half and only then loads the library into the game. The library opens the mapping by its own process id,
// reads the control half once per presented frame and writes the status half. Both keep their handle, so the block
// lives as long as either does: a Scarlett that starts while a game is already hooked opens the same block, writes its
// own process id and a new generation, and sets the wake event  Local\ScarlettLimiter-<game pid>-wake  (created by the
// library, auto-reset).
//
// All fields are little-endian and written whole (aligned 32- and 64-bit stores). Scarlett writes generation last.
// The C# side mirrors these offsets in Scarlett/Services/FrameLimiter/LimiterBlock.cs; a test there pins them.
#pragma once
#include <stdint.h>

namespace limiter
{
    constexpr uint32_t kMagic = 0x4D494C53;   // "SLIM"
    constexpr uint32_t kVersion = 1;
    constexpr uint32_t kBlockSize = 128;

    // What the library reports in Status::state.
    enum State : uint32_t
    {
        kStateNone = 0,     // not loaded (the block as Scarlett made it)
        kStateLoaded = 1,   // loaded, hooks not in yet
        kStateHooked = 2,   // pacing (or passing through at limit 0)
        kStateFailed = 3,   // see Status::error; the library stays loaded and does nothing
        kStateIdle = 4,     // its Scarlett ended: hooks taken out, waiting for the wake event
    };

    enum Error : uint32_t
    {
        kErrorNone = 0,
        kErrorBlock = 1,        // the block is missing, too small, or of another version
        kErrorNoDxgi = 2,       // the game has not loaded dxgi.dll
        kErrorSwapChain = 3,    // the throw-away swap chain could not be made
        kErrorHook = 4,         // patching Present failed
    };

    // Status::hooks bits.
    constexpr uint32_t kHookPresent = 1, kHookPresent1 = 2;

#pragma pack(push, 1)
    // Offset 0. Written by Scarlett.
    struct Control
    {
        uint32_t magic;           //  0  kMagic
        uint32_t version;         //  4  kVersion
        uint32_t limitMilliFps;   //  8  the limit in thousandths of a frame a second; 0 = pass straight through
        uint32_t ownerPid;        // 12  the Scarlett process that owns this block; when it ends the library goes idle
        uint32_t generation;      // 16  raised by one with every change, written last
        uint32_t reserved[11];    // 20
    };

    // Offset 64. Written by the library.
    struct Status
    {
        uint32_t state;           // 64  State
        uint32_t error;           // 68  Error
        uint32_t hooks;           // 72  kHookPresent | kHookPresent1
        uint32_t libraryVersion;  // 76  kVersion of the library that is loaded
        uint64_t framesSeen;      // 80  presents that went through the hook
        uint64_t framesPaced;     // 88  of those, the ones a wait was put before
        uint32_t lastWaitMicros;  // 96  the last wait, in microseconds
        uint32_t seenGeneration;  // 100 the control generation last read
        uint32_t reserved[6];     // 104
    };

    struct Block
    {
        Control control;
        Status status;
    };
#pragma pack(pop)

    static_assert(sizeof(Control) == 64, "Control is 64 bytes");
    static_assert(sizeof(Status) == 64, "Status is 64 bytes");
    static_assert(sizeof(Block) == kBlockSize, "Block is 128 bytes");
}
