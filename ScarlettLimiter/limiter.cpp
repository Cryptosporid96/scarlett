// Scarlett's frame rate limiter: loaded into the one game the player has in front, it holds each DXGI Present until
// the frame's deadline so the game presents at the limit Scarlett wrote into the shared block.
//
// Ground rules, all of them about not hurting the game:
//   - The library is never unloaded. Another thread may be inside a hook at any moment, so the module is pinned and
//     the MinHook trampolines are only ever disabled, never removed.
//   - Nothing in the hook path allocates from the CRT heap, throws, logs or opens windows.
//   - When anything is missing or odd, the frame goes straight through to the game's own Present.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <dxgi1_2.h>
#include <d3d11.h>
#include <stddef.h>
#include <stdint.h>

#include "limiter_block.h"
#include "pacing.h"
#include "MinHook.h"

// Older SDK headers do not have it; the value is fixed by the Windows ABI.
#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

namespace
{
    using namespace limiter;

#ifdef _DEBUG
    void Trace(const wchar_t* text) { OutputDebugStringW(text); }
#else
    inline void Trace(const wchar_t*) {}
#endif

    // ---- The shared block ---------------------------------------------------------------------------------------

    // Offsets are summed by hand rather than taking the address of a packed member, which the compiler would
    // (rightly, in general) warn about. Every field the library touches is naturally aligned within the block, and
    // the block starts on a page, so each read and write below is a single aligned load or store.
    constexpr size_t kOffMagic = offsetof(Block, control) + offsetof(Control, magic);
    constexpr size_t kOffVersion = offsetof(Block, control) + offsetof(Control, version);
    constexpr size_t kOffLimit = offsetof(Block, control) + offsetof(Control, limitMilliFps);
    constexpr size_t kOffOwnerPid = offsetof(Block, control) + offsetof(Control, ownerPid);
    constexpr size_t kOffGeneration = offsetof(Block, control) + offsetof(Control, generation);
    constexpr size_t kOffState = offsetof(Block, status) + offsetof(Status, state);
    constexpr size_t kOffError = offsetof(Block, status) + offsetof(Status, error);
    constexpr size_t kOffHooks = offsetof(Block, status) + offsetof(Status, hooks);
    constexpr size_t kOffLibraryVersion = offsetof(Block, status) + offsetof(Status, libraryVersion);
    constexpr size_t kOffFramesSeen = offsetof(Block, status) + offsetof(Status, framesSeen);
    constexpr size_t kOffFramesPaced = offsetof(Block, status) + offsetof(Status, framesPaced);
    constexpr size_t kOffLastWaitMicros = offsetof(Block, status) + offsetof(Status, lastWaitMicros);
    constexpr size_t kOffSeenGeneration = offsetof(Block, status) + offsetof(Status, seenGeneration);

    static_assert(kOffFramesSeen % 8 == 0 && kOffFramesPaced % 8 == 0, "64-bit counters must be 8-byte aligned");

    // Set once by the init thread before any hook is enabled, and never cleared: the hook may run at any time after.
    uint8_t* g_block = nullptr;

    inline uint32_t Read32(size_t offset) { return *reinterpret_cast<volatile uint32_t*>(g_block + offset); }
    inline void Write32(size_t offset, uint32_t value) { *reinterpret_cast<volatile uint32_t*>(g_block + offset) = value; }
    inline void Increment64(size_t offset) { InterlockedIncrement64(reinterpret_cast<volatile LONG64*>(g_block + offset)); }

    void ReportState(State state, Error error)
    {
        // Error first, so a reader that sees the new state also sees why.
        Write32(kOffError, error);
        Write32(kOffState, state);
    }

    // ---- Process-wide state ------------------------------------------------------------------------------------

    HMODULE g_module = nullptr;
    int64_t g_ticksPerSecond = 0;
    int64_t g_spinTicks = 0;              // the last stretch before a deadline, spun rather than slept (about 1 ms)
    bool g_sleepFallback = false;         // no high-resolution timers on this Windows: Sleep at 1 ms resolution

    // 1 while there is no live Scarlett: the hook passes every frame straight through.
    volatile LONG g_ownerGone = 1;

    HANDLE g_wakeEvent = nullptr;         // set by a new Scarlett (named, see limiter_block.h)
    HANDLE g_changeEvent = nullptr;       // set by the hook when it sees a new generation (unnamed, ours only)
    volatile LONG g_lastGeneration = 0;   // the generation the hook last saw

    DWORD g_depthSlot = TLS_OUT_OF_INDEXES;   // per thread: 1 while inside a hook (some layers call one Present from another)
    DWORD g_timerSlot = FLS_OUT_OF_INDEXES;   // per thread: its waitable timer, closed by the FLS callback when the thread ends

    using PresentFn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT);
    using Present1Fn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);

    PresentFn g_originalPresent = nullptr;
    Present1Fn g_originalPresent1 = nullptr;
    void* g_presentTarget = nullptr;
    void* g_present1Target = nullptr;
    uint32_t g_hooks = 0;

    // ---- One schedule per swap chain ---------------------------------------------------------------------------

    // A game with two swap chains (a launcher window, a second view) must not have each frame paced twice against a
    // single schedule. Eight is far more than any game uses; the least recently used slot is the one given up.
    struct Slot
    {
        const void* swapChain;
        Schedule schedule;
        uint64_t lastUse;
        bool retry;               // the last Present on this chain said "still drawing": its retry is the same frame
    };

    constexpr int kSlots = 8;
    Slot g_slots[kSlots] = {};
    uint64_t g_useCounter = 0;
    SRWLOCK g_slotLock = SRWLOCK_INIT;

    // Callers hold g_slotLock.
    Slot& FindSlot(const void* swapChain)
    {
        int oldest = 0;
        for (int i = 0; i < kSlots; i++)
        {
            if (g_slots[i].swapChain == swapChain)
            {
                g_slots[i].lastUse = ++g_useCounter;
                return g_slots[i];
            }
            if (g_slots[i].lastUse < g_slots[oldest].lastUse)
                oldest = i;
        }
        Slot& slot = g_slots[oldest];
        slot.swapChain = swapChain;
        slot.schedule = Schedule();
        slot.retry = false;
        slot.lastUse = ++g_useCounter;
        return slot;
    }

    // ---- Waiting ----------------------------------------------------------------------------------------------

    // Converts a tick count to another unit, rounding down, split so it stays in 64 bits for any clock rate up to
    // about 900 GHz (QueryPerformanceCounter runs at 10 MHz on current Windows).
    int64_t TicksTo(int64_t ticks, int64_t unitsPerSecond)
    {
        if (ticks <= 0 || g_ticksPerSecond <= 0)
            return 0;
        return ticks / g_ticksPerSecond * unitsPerSecond + ticks % g_ticksPerSecond * unitsPerSecond / g_ticksPerSecond;
    }

    int64_t Now()
    {
        LARGE_INTEGER t;
        QueryPerformanceCounter(&t);
        return t.QuadPart;
    }

    void WINAPI CloseThreadTimer(void* timer)
    {
        if (timer)
            CloseHandle(timer);
    }

    // A waitable timer for the calling thread, made the first time the thread presents. A timer cannot be waited on
    // by two threads at once, so a game presenting from two threads needs two.
    HANDLE ThreadTimer()
    {
        if (g_sleepFallback || g_timerSlot == FLS_OUT_OF_INDEXES)
            return nullptr;
        HANDLE timer = FlsGetValue(g_timerSlot);
        if (timer)
            return timer;
        timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (!timer)
            return nullptr;
        if (!FlsSetValue(g_timerSlot, timer))
        {
            CloseHandle(timer);
            return nullptr;
        }
        return timer;
    }

    // Sleeps until about 1 ms before the deadline, then spins the rest: the timer alone wakes a little late now and
    // then, and a late wake is a stutter. The deadline has already been through GuardDeadline, so the spin is bounded.
    void WaitUntil(int64_t deadline)
    {
        int64_t now = Now();
        if (deadline - now > g_spinTicks)
        {
            const int64_t sleepTicks = deadline - now - g_spinTicks;
            HANDLE timer = ThreadTimer();
            if (timer)
            {
                LARGE_INTEGER due;
                due.QuadPart = -TicksTo(sleepTicks, 10000000);   // negative = relative, in 100 ns units
                if (due.QuadPart < 0 && SetWaitableTimerEx(timer, &due, 0, nullptr, nullptr, nullptr, 0))
                {
                    // The timeout is a second guard: even a timer that never fires cannot hold the frame for long.
                    const DWORD timeout = static_cast<DWORD>(TicksTo(sleepTicks, 1000)) + 50;
                    WaitForSingleObject(timer, timeout);
                }
            }
            else
            {
                const int64_t ms = TicksTo(sleepTicks, 1000);
                if (ms > 0)
                    Sleep(static_cast<DWORD>(ms));
            }
        }
        while (Now() < deadline)
            YieldProcessor();
    }

    // ---- The hooks ----------------------------------------------------------------------------------------------

    // Returns true when this is the outermost hook on the thread. A Present that calls the other Present inside
    // dxgi (or an overlay that does) must only be paced once.
    bool EnterHook()
    {
        if (g_depthSlot == TLS_OUT_OF_INDEXES)
            return true;
        if (TlsGetValue(g_depthSlot) != nullptr)
            return false;
        TlsSetValue(g_depthSlot, reinterpret_cast<void*>(1));
        return true;
    }

    void LeaveHook()
    {
        if (g_depthSlot != TLS_OUT_OF_INDEXES)
            TlsSetValue(g_depthSlot, nullptr);
    }

    // Everything that happens before the game's own Present: counting, noticing a new generation, and the wait.
    void BeforePresent(const void* swapChain, UINT flags)
    {
        Increment64(kOffFramesSeen);

        // A new generation may mean a new Scarlett: let the watcher thread look, once per generation. The watcher
        // has no timer of its own, so this is how an owner change is noticed while the old owner is still alive.
        const uint32_t generation = Read32(kOffGeneration);
        if (generation != static_cast<uint32_t>(g_lastGeneration) &&
            static_cast<uint32_t>(InterlockedExchange(&g_lastGeneration, static_cast<LONG>(generation))) != generation)
        {
            Write32(kOffSeenGeneration, generation);
            if (g_changeEvent)
                SetEvent(g_changeEvent);
        }

        if (g_ownerGone || (flags & DXGI_PRESENT_TEST) || !swapChain)
            return;

        // One aligned read: Scarlett writes the limit whole, so this is either the old limit or the new one.
        const int64_t period = PeriodTicks(g_ticksPerSecond, Read32(kOffLimit));
        if (period == 0)
            return;

        const int64_t now = Now();
        PaceStep step;
        AcquireSRWLockExclusive(&g_slotLock);
        Slot& slot = FindSlot(swapChain);
        if (slot.retry)
        {
            // The previous call was refused with "still drawing" and this is the game trying the same frame again:
            // it already waited for its deadline once.
            slot.retry = false;
            ReleaseSRWLockExclusive(&g_slotLock);
            return;
        }
        step = NextFrame(slot.schedule, now, period);
        slot.schedule = step.next;
        ReleaseSRWLockExclusive(&g_slotLock);

        uint32_t waitedMicros = 0;
        if (step.wait)
        {
            WaitUntil(GuardDeadline(step.deadline, now, period, g_ticksPerSecond));
            const int64_t waited = TicksTo(Now() - now, 1000000);
            waitedMicros = waited > UINT32_MAX ? UINT32_MAX : static_cast<uint32_t>(waited);
            Increment64(kOffFramesPaced);
        }
        Write32(kOffLastWaitMicros, waitedMicros);
    }

    void AfterPresent(const void* swapChain, HRESULT result)
    {
        // DXGI_PRESENT_DO_NOT_WAIT lets a game poll Present. Without this, each retry would be taken for a new frame
        // and wait a whole period again, halving the frame rate.
        if (result != DXGI_ERROR_WAS_STILL_DRAWING || !swapChain)
            return;
        AcquireSRWLockExclusive(&g_slotLock);
        FindSlot(swapChain).retry = true;
        ReleaseSRWLockExclusive(&g_slotLock);
    }

    HRESULT STDMETHODCALLTYPE HookPresent(IDXGISwapChain* swapChain, UINT syncInterval, UINT flags)
    {
        // The game may read its own last error after Present; nothing the hook does may change it.
        DWORD lastError = GetLastError();
        const bool outer = EnterHook();
        if (outer)
            BeforePresent(swapChain, flags);
        SetLastError(lastError);

        const HRESULT result = g_originalPresent(swapChain, syncInterval, flags);

        if (outer)
        {
            lastError = GetLastError();
            AfterPresent(swapChain, result);
            LeaveHook();
            SetLastError(lastError);
        }
        return result;
    }

    HRESULT STDMETHODCALLTYPE HookPresent1(IDXGISwapChain1* swapChain, UINT syncInterval, UINT flags,
                                           const DXGI_PRESENT_PARAMETERS* parameters)
    {
        DWORD lastError = GetLastError();
        const bool outer = EnterHook();
        if (outer)
            BeforePresent(swapChain, flags);
        SetLastError(lastError);

        const HRESULT result = g_originalPresent1(swapChain, syncInterval, flags, parameters);

        if (outer)
        {
            lastError = GetLastError();
            AfterPresent(swapChain, result);
            LeaveHook();
            SetLastError(lastError);
        }
        return result;
    }

    // ---- Finding Present ----------------------------------------------------------------------------------------

    // Present lives in dxgi.dll's swap chain class; its address is the same for every swap chain in the process, so a
    // throw-away swap chain on a hidden window is enough to read it from the vtable.
    Error FindPresent()
    {
        // Prefer whatever d3d11.dll the game already has (a wrapper in its folder would present through its own dxgi).
        // dxgi.dll is known to be loaded, so loading the system d3d11 does not bring in a dxgi the game did not use.
        HMODULE d3d11 = GetModuleHandleW(L"d3d11.dll");
        if (!d3d11)
            d3d11 = LoadLibraryExW(L"d3d11.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!d3d11)
            return kErrorSwapChain;
        const auto create = reinterpret_cast<PFN_D3D11_CREATE_DEVICE_AND_SWAP_CHAIN>(
            reinterpret_cast<void*>(GetProcAddress(d3d11, "D3D11CreateDeviceAndSwapChain")));
        if (!create)
            return kErrorSwapChain;

        const wchar_t* className = L"ScarlettLimiterProbe";
        WNDCLASSEXW windowClass = {};
        windowClass.cbSize = sizeof(windowClass);
        windowClass.lpfnWndProc = DefWindowProcW;
        windowClass.hInstance = g_module;
        windowClass.lpszClassName = className;
        const bool registered = RegisterClassExW(&windowClass) != 0;
        if (!registered && GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
            return kErrorSwapChain;

        // Never shown: no WS_VISIBLE, a tool window so it could not reach the taskbar even if it were.
        HWND window = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, className, L"", WS_POPUP,
                                      0, 0, 16, 16, nullptr, nullptr, g_module, nullptr);
        if (!window)
        {
            if (registered)
                UnregisterClassW(className, g_module);
            return kErrorSwapChain;
        }

        DXGI_SWAP_CHAIN_DESC desc = {};
        desc.BufferDesc.Width = 16;
        desc.BufferDesc.Height = 16;
        desc.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BufferDesc.RefreshRate.Numerator = 60;
        desc.BufferDesc.RefreshRate.Denominator = 1;
        desc.SampleDesc.Count = 1;
        desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 1;
        desc.OutputWindow = window;
        desc.Windowed = TRUE;
        desc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;

        // The null driver touches no GPU; hardware, then WARP, only if it cannot make a swap chain.
        const D3D_DRIVER_TYPE drivers[] = { D3D_DRIVER_TYPE_NULL, D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP };
        IDXGISwapChain* swapChain = nullptr;
        ID3D11Device* device = nullptr;
        ID3D11DeviceContext* context = nullptr;
        for (const D3D_DRIVER_TYPE driver : drivers)
        {
            const HRESULT hr = create(nullptr, driver, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &desc,
                                      &swapChain, &device, nullptr, &context);
            if (SUCCEEDED(hr) && swapChain)
                break;
            if (swapChain) { swapChain->Release(); swapChain = nullptr; }
            if (context) { context->Release(); context = nullptr; }
            if (device) { device->Release(); device = nullptr; }
        }

        Error error = kErrorSwapChain;
        if (swapChain)
        {
            void** vtable = *reinterpret_cast<void***>(swapChain);
            if (vtable && vtable[8])
            {
                g_presentTarget = vtable[8];   // IDXGISwapChain::Present
                error = kErrorNone;
            }
            IDXGISwapChain1* swapChain1 = nullptr;
            if (SUCCEEDED(swapChain->QueryInterface(__uuidof(IDXGISwapChain1), reinterpret_cast<void**>(&swapChain1))) &&
                swapChain1)
            {
                void** vtable1 = *reinterpret_cast<void***>(swapChain1);
                if (vtable1 && vtable1[22] && vtable1[22] != g_presentTarget)
                    g_present1Target = vtable1[22];   // IDXGISwapChain1::Present1
                swapChain1->Release();
            }
            swapChain->Release();
        }
        if (context)
            context->Release();
        if (device)
            device->Release();

        DestroyWindow(window);
        // DXGI may have posted to the window; drain this thread's queue so nothing is left behind for it.
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
        }
        if (registered)
            UnregisterClassW(className, g_module);
        return error;
    }

    // ---- Turning the hooks on and off ---------------------------------------------------------------------------

    bool SetHooks(bool enable)
    {
        // Queued and applied together, so the game's threads are suspended once for both patches, not twice.
        void* targets[2] = { (g_hooks & kHookPresent) ? g_presentTarget : nullptr,
                             (g_hooks & kHookPresent1) ? g_present1Target : nullptr };
        for (void* target : targets)
        {
            if (target && (enable ? MH_QueueEnableHook(target) : MH_QueueDisableHook(target)) != MH_OK)
                return false;
        }
        return MH_ApplyQueued() == MH_OK;
    }

    // The owner ended: pass straight through from the next frame, take the patches out, and wait for a new Scarlett.
    void GoIdle()
    {
        InterlockedExchange(&g_ownerGone, 1);
        SetHooks(false);
        ReportState(kStateIdle, kErrorNone);
        Trace(L"ScarlettLimiter: owner gone, idle\n");
    }

    bool GoActive()
    {
        if (!SetHooks(true))
        {
            ReportState(kStateFailed, kErrorHook);
            return false;
        }
        InterlockedExchange(&g_ownerGone, 0);
        ReportState(kStateHooked, kErrorNone);
        Trace(L"ScarlettLimiter: hooked\n");
        return true;
    }

    HANDLE OpenOwner(uint32_t pid)
    {
        if (pid == 0 || pid == GetCurrentProcessId())
            return nullptr;
        return OpenProcess(SYNCHRONIZE, FALSE, pid);
    }

    bool BlockValid()
    {
        return Read32(kOffMagic) == kMagic && Read32(kOffVersion) == kVersion;
    }

    // ---- The watcher -------------------------------------------------------------------------------------------

    // Waits on kernel objects only, so it costs the game nothing while nothing happens: no periodic wake-ups.
    void Watch(HANDLE owner, uint32_t ownerPid)
    {
        for (;;)
        {
            if (owner)
            {
                HANDLE handles[3];
                DWORD count = 0;
                handles[count++] = owner;
                if (g_wakeEvent)
                    handles[count++] = g_wakeEvent;
                if (g_changeEvent)
                    handles[count++] = g_changeEvent;

                const DWORD result = WaitForMultipleObjects(count, handles, FALSE, INFINITE);
                if (result == WAIT_OBJECT_0 || result == WAIT_FAILED || result >= WAIT_OBJECT_0 + count)
                {
                    // The owner ended (or the wait broke, which is treated the same: passing through is the safe side).
                    CloseHandle(owner);
                    owner = nullptr;
                    // A new Scarlett may already have taken over before the old one ended: follow it straight away.
                    const uint32_t pid = BlockValid() ? Read32(kOffOwnerPid) : 0;
                    if (result != WAIT_FAILED && pid != ownerPid)
                    {
                        owner = OpenOwner(pid);
                        if (owner)
                        {
                            ownerPid = pid;
                            continue;
                        }
                    }
                    ownerPid = 0;
                    GoIdle();
                    if (result == WAIT_FAILED)
                        return;
                    continue;
                }

                // Woken by Scarlett or by a new generation: see whether the owner changed. A change of limit alone
                // needs nothing here; the hook reads the limit every frame.
                if (!BlockValid())
                    continue;
                const uint32_t pid = Read32(kOffOwnerPid);
                if (pid != ownerPid)
                {
                    CloseHandle(owner);
                    owner = OpenOwner(pid);
                    ownerPid = owner ? pid : 0;
                    if (!owner)
                        GoIdle();
                }
                continue;
            }

            // Idle: hooks out, nothing to watch until a Scarlett sets the wake event.
            if (!g_wakeEvent || WaitForSingleObject(g_wakeEvent, INFINITE) != WAIT_OBJECT_0)
                return;
            if (!BlockValid())
                continue;
            const uint32_t pid = Read32(kOffOwnerPid);
            owner = OpenOwner(pid);
            if (!owner)
                continue;
            ownerPid = pid;
            InterlockedExchange(&g_lastGeneration, static_cast<LONG>(Read32(kOffGeneration)));
            Write32(kOffSeenGeneration, static_cast<uint32_t>(g_lastGeneration));
            if (!GoActive())
            {
                CloseHandle(owner);
                owner = nullptr;
                ownerPid = 0;
            }
        }
    }

    // ---- Start-up ----------------------------------------------------------------------------------------------

    // "Local\ScarlettLimiter-<pid><suffix>", built by hand to keep the CRT out of start-up.
    void BlockName(wchar_t* out, size_t capacity, DWORD pid, const wchar_t* suffix)
    {
        const wchar_t* prefix = L"Local\\ScarlettLimiter-";
        size_t n = 0;
        for (const wchar_t* p = prefix; *p && n + 1 < capacity; p++)
            out[n++] = *p;
        wchar_t digits[16];
        int count = 0;
        do
        {
            digits[count++] = static_cast<wchar_t>(L'0' + pid % 10);
            pid /= 10;
        } while (pid != 0 && count < 16);
        while (count > 0 && n + 1 < capacity)
            out[n++] = digits[--count];
        for (const wchar_t* p = suffix; *p && n + 1 < capacity; p++)
            out[n++] = *p;
        out[n] = L'\0';
    }

    DWORD WINAPI InitThread(void*)
    {
        const DWORD pid = GetCurrentProcessId();
        wchar_t name[64];

        BlockName(name, 64, pid, L"");
        HANDLE mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name);
        if (!mapping)
        {
            Trace(L"ScarlettLimiter: no block\n");
            return 0;
        }
        // Mapping exactly kBlockSize bytes fails if the section is smaller, which is the size check.
        void* view = MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, kBlockSize);
        if (!view)
        {
            CloseHandle(mapping);
            return 0;
        }
        g_block = static_cast<uint8_t*>(view);
        if (!BlockValid())
        {
            // Another version's block: its status half may mean something else, so nothing is written to it.
            Trace(L"ScarlettLimiter: block of another version\n");
            return 0;
        }

        // Claim the block. If another copy of the library (loaded from another path) already did, this one stays
        // inert: two copies would pace every frame twice.
        if (InterlockedCompareExchange(reinterpret_cast<volatile LONG*>(g_block + kOffState),
                                       static_cast<LONG>(kStateLoaded), static_cast<LONG>(kStateNone))
            != static_cast<LONG>(kStateNone))
        {
            Trace(L"ScarlettLimiter: another copy owns the block\n");
            return 0;
        }
        Write32(kOffLibraryVersion, kVersion);
        Write32(kOffError, kErrorNone);
        g_lastGeneration = static_cast<LONG>(Read32(kOffGeneration));
        Write32(kOffSeenGeneration, static_cast<uint32_t>(g_lastGeneration));

        LARGE_INTEGER frequency;
        QueryPerformanceFrequency(&frequency);
        g_ticksPerSecond = frequency.QuadPart;
        g_spinTicks = g_ticksPerSecond / 1000;

        BlockName(name, 64, pid, L"-wake");
        g_wakeEvent = CreateEventW(nullptr, FALSE, FALSE, name);
        g_changeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);

        g_depthSlot = TlsAlloc();
        g_timerSlot = FlsAlloc(CloseThreadTimer);

        // High-resolution waitable timers came with Windows 10 1803. Without them, raise the timer resolution once
        // and Sleep; winmm is only loaded on such a system.
        HANDLE probe = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (probe)
        {
            CloseHandle(probe);
        }
        else
        {
            g_sleepFallback = true;
            if (HMODULE winmm = LoadLibraryExW(L"winmm.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32))
            {
                using TimeBeginPeriodFn = UINT(WINAPI*)(UINT);
                const auto beginPeriod = reinterpret_cast<TimeBeginPeriodFn>(
                    reinterpret_cast<void*>(GetProcAddress(winmm, "timeBeginPeriod")));
                if (beginPeriod)
                    beginPeriod(1);
            }
        }

        // The library must not be the one to bring DXGI into a game that does not use it.
        if (!GetModuleHandleW(L"dxgi.dll"))
        {
            ReportState(kStateFailed, kErrorNoDxgi);
            return 0;
        }

        const Error found = FindPresent();
        if (found != kErrorNone)
        {
            ReportState(kStateFailed, found);
            return 0;
        }

        if (MH_Initialize() != MH_OK)
        {
            ReportState(kStateFailed, kErrorHook);
            return 0;
        }
        if (MH_CreateHook(g_presentTarget, reinterpret_cast<void*>(&HookPresent),
                          reinterpret_cast<void**>(&g_originalPresent)) == MH_OK)
            g_hooks |= kHookPresent;
        if (g_present1Target &&
            MH_CreateHook(g_present1Target, reinterpret_cast<void*>(&HookPresent1),
                          reinterpret_cast<void**>(&g_originalPresent1)) == MH_OK)
            g_hooks |= kHookPresent1;
        if (!(g_hooks & kHookPresent))
        {
            // Without plain Present most games would go unpaced; Present1 alone is not worth the risk of patching.
            ReportState(kStateFailed, kErrorHook);
            return 0;
        }
        Write32(kOffHooks, g_hooks);

        // An owner already gone (or never written) means idle from the start, waiting for a Scarlett to wake it.
        uint32_t ownerPid = Read32(kOffOwnerPid);
        HANDLE owner = OpenOwner(ownerPid);
        if (owner)
        {
            if (!GoActive())
                return 0;
        }
        else
        {
            ownerPid = 0;
            ReportState(kStateIdle, kErrorNone);
        }

        Watch(owner, ownerPid);
        return 0;
    }
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = module;
        DisableThreadLibraryCalls(module);
        // Pinned before the thread starts, so not even a stray FreeLibrary can pull the code out from under the init
        // thread or a hook.
        HMODULE pinned = nullptr;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                           reinterpret_cast<LPCWSTR>(&DllMain), &pinned);
        HANDLE thread = CreateThread(nullptr, 0, InitThread, nullptr, 0, nullptr);
        if (thread)
            CloseHandle(thread);
    }
    // Process detach: nothing. The process is ending; the hooks stay in until it does.
    return TRUE;
}
