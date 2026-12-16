# ScarlettLimiter

**Experimental.** Scarlett's own frame rate limiter, the native half. Scarlett loads `ScarlettLimiter64.dll` into the
one game the player has in front (never into a game with anti-cheat; Scarlett makes that call), and the library holds
each DXGI `Present` until the frame's deadline so the game presents at the limit Scarlett sets. It is the technique
RivaTuner Statistics Server and Special K use.

Scarlett and the library talk through a 128-byte shared block, `Local\ScarlettLimiter-<game pid>`, and a wake event,
`Local\ScarlettLimiter-<game pid>-wake`. The layout is in [`limiter_block.h`](limiter_block.h); the pacing rules are
in [`pacing.h`](pacing.h), which has no Windows dependencies so `ScarlettLimiter.Tests` can check them.

## Rules it keeps

- **Never unloaded.** The module pins itself, and the hooks are only ever disabled, never removed: a game thread may be
  inside a hook at any moment, and pulling the code out from under it is how such tools crash games.
- **Passes straight through at limit 0**, for `DXGI_PRESENT_TEST`, and whenever anything is missing or odd.
- **Waits before Present**, then calls the game's own Present and returns its result unchanged.
- **Idle without its Scarlett.** When the Scarlett that owns the block ends, the library takes its hooks out and waits
  on the wake event without polling; a new Scarlett sets the event to bring it back.
- A frame that arrives more than one period late (a game thawed from Quick Resume, a machine back from sleep) restarts
  the schedule instead of bursting or stalling. No wait is ever longer than one period plus 2 ms.
- No files, no message boxes, nothing shown: one hidden window exists for a moment while the library looks up
  `Present`, and is destroyed at once. At most `OutputDebugString` in Debug builds.

## Building

Visual Studio 2022 (toolset v143), x64 only, static runtime, no dependencies beyond Windows' own libraries:

```
msbuild ScarlettLimiter\ScarlettLimiter.vcxproj /p:Configuration=Release /p:Platform=x64
msbuild ScarlettLimiter.Tests\ScarlettLimiter.Tests.vcxproj /p:Configuration=Release /p:Platform=x64
```

Output: `ScarlettLimiter\bin\x64\Release\ScarlettLimiter64.dll` and
`ScarlettLimiter.Tests\bin\x64\Release\ScarlettLimiterTests.exe`.

[MinHook](https://github.com/TsudaKageyu/minhook) (BSD 2-Clause) is vendored in `third_party/minhook`; the version is
in its `VERSION.txt`.
