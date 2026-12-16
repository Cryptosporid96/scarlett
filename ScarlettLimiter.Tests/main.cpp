// Checks the frame limiter's pacing rules and the shared block's layout with made-up clock values. Nothing here
// touches a real clock, a game or the library itself. Prints each failure; exits non-zero if any check failed.
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>

#include "limiter_block.h"
#include "pacing.h"

using namespace limiter;

namespace
{
    int g_failures = 0;
    int g_checks = 0;

    void Check(bool condition, const char* what, int line)
    {
        g_checks++;
        if (!condition)
        {
            g_failures++;
            printf("FAIL (line %d): %s\n", line, what);
        }
    }

#define CHECK(condition) Check((condition), #condition, __LINE__)

    constexpr int64_t kTicks = 10000000;   // QueryPerformanceCounter's rate on current Windows
    constexpr int64_t kStart = 123456789;  // an arbitrary clock value to start schedules from

    Schedule Running(int64_t lastDeadline, int64_t period)
    {
        Schedule schedule;
        schedule.lastDeadline = lastDeadline;
        schedule.period = period;
        return schedule;
    }

    void PeriodValues()
    {
        CHECK(PeriodTicks(kTicks, 60000) == 166666);     // 60 fps
        CHECK(PeriodTicks(kTicks, 30000) == 333333);     // 30 fps
        CHECK(PeriodTicks(kTicks, 1000) == kTicks);      // 1 fps, the lowest accepted
        CHECK(PeriodTicks(kTicks, 59940) == 166833);     // 59.94 fps: 1e10 / 59940 = 166833.5, rounded down
        CHECK(PeriodTicks(kTicks, 0) == 0);              // 0 = pass straight through
        CHECK(PeriodTicks(kTicks, 999) == 0);            // below 1 fps: treated as a damaged block
        CHECK(PeriodTicks(0, 60000) == 0);
        CHECK(PeriodTicks(-1, 60000) == 0);
    }

    void PeriodNoOverflow()
    {
        // Every limit from 10 to 360 fps in steps of a thousandth of a frame a second: the period must be the exact
        // floor of ticks * 1000 / limit, which at 10 MHz is small enough to check directly in 64 bits.
        bool exact = true;
        for (uint32_t milli = 10000; milli <= 360000; milli++)
        {
            const int64_t period = PeriodTicks(kTicks, milli);
            const int64_t scaled = kTicks * 1000;
            if (period <= 0 || period * static_cast<int64_t>(milli) > scaled ||
                (period + 1) * static_cast<int64_t>(milli) <= scaled)
            {
                exact = false;
                printf("  period wrong at %u milli-fps: %lld\n", milli, static_cast<long long>(period));
                break;
            }
        }
        CHECK(exact);

        // Clock rates far above any real one must not overflow either.
        CHECK(PeriodTicks(INT64_MAX, 1000) == INT64_MAX);   // ticks * 1000 / 1000, with no step overflowing
        CHECK(PeriodTicks(INT64_MAX, UINT32_MAX) > 0);
        CHECK(PeriodTicks(3900000000LL, 360000) == 10833333);   // a TSC-rate clock on older Windows
        CHECK(PeriodTicks(kTicks, UINT32_MAX) == 2);             // absurdly high limit: still a positive period
    }

    void FirstFrame()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        const PaceStep step = NextFrame(Schedule(), kStart, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == kStart);
        CHECK(step.next.period == period);
    }

    void SteadyEarlyFramesWait()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        Schedule schedule = Running(kStart, period);
        // A game that could run far faster: each frame arrives a tenth of a period after the last deadline.
        bool allWaited = true, onCadence = true;
        for (int frame = 1; frame <= 100; frame++)
        {
            const int64_t now = schedule.lastDeadline + period / 10;
            const PaceStep step = NextFrame(schedule, now, period);
            allWaited = allWaited && step.wait;
            onCadence = onCadence && step.deadline == kStart + frame * period;
            schedule = step.next;
        }
        CHECK(allWaited);
        CHECK(onCadence);
        CHECK(schedule.lastDeadline == kStart + 100 * period);
    }

    void EarlyFrameWaitsToDeadline()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        const PaceStep step = NextFrame(Running(kStart, period), kStart + period / 3, period);
        CHECK(step.wait);
        CHECK(step.deadline == kStart + period);
        CHECK(step.next.lastDeadline == kStart + period);
        CHECK(step.next.period == period);
    }

    void FrameOnDeadlineDoesNotWait()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        const PaceStep step = NextFrame(Running(kStart, period), kStart + period, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == kStart + period);
    }

    void SlightlyLateKeepsCadence()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        // Late by half a period: no wait, and the schedule still counts from the missed deadline.
        PaceStep step = NextFrame(Running(kStart, period), kStart + period + period / 2, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == kStart + period);

        // The next frame, arriving just before the following deadline, waits for it: the cadence held.
        step = NextFrame(step.next, kStart + 2 * period - 10, period);
        CHECK(step.wait);
        CHECK(step.deadline == kStart + 2 * period);

        // Late by exactly one period still keeps the cadence.
        step = NextFrame(Running(kStart, period), kStart + 2 * period, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == kStart + period);
    }

    void VeryLateRestarts()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        // One tick more than a period late.
        const int64_t now = kStart + 2 * period + 1;
        PaceStep step = NextFrame(Running(kStart, period), now, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == now);
        CHECK(step.next.period == period);

        // A game frozen for ten minutes by Quick Resume, or a machine back from sleep: no wait, and no burst after.
        const int64_t thawed = kStart + 600 * kTicks;
        step = NextFrame(Running(kStart, period), thawed, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == thawed);
        step = NextFrame(step.next, thawed + period / 4, period);
        CHECK(step.wait);
        CHECK(step.deadline == thawed + period);
    }

    void PeriodChangeRestarts()
    {
        const int64_t period60 = PeriodTicks(kTicks, 60000);
        const int64_t period40 = PeriodTicks(kTicks, 40000);
        const int64_t now = kStart + period60 / 2;
        const PaceStep step = NextFrame(Running(kStart, period60), now, period40);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == now);
        CHECK(step.next.period == period40);
    }

    void NoPeriodNoWait()
    {
        const PaceStep step = NextFrame(Running(kStart, 166666), kStart + 10, 0);
        CHECK(!step.wait);
        CHECK(step.next.period == 0);   // the next real period starts a new schedule
    }

    void ClockBackwardsRestarts()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        const int64_t now = kStart;
        const PaceStep step = NextFrame(Running(kStart + 10 * period, period), now, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == now);
    }

    void DeadlineOverflowRestarts()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        const int64_t now = INT64_MAX - 5;
        const PaceStep step = NextFrame(Running(INT64_MAX - 10, period), now, period);
        CHECK(!step.wait);
        CHECK(step.next.lastDeadline == now);
    }

    void WaitNeverLongerThanPeriod()
    {
        // Whatever the schedule and the clock say, a wait the rules ask for is never longer than one period.
        uint64_t seed = 0x9E3779B97F4A7C15ULL;
        bool bounded = true;
        for (int i = 0; i < 200000 && bounded; i++)
        {
            seed = seed * 6364136223846793005ULL + 1442695040888963407ULL;
            const uint32_t milli = 10000 + static_cast<uint32_t>((seed >> 33) % 350001);
            const int64_t period = PeriodTicks(kTicks, milli);
            seed = seed * 6364136223846793005ULL + 1442695040888963407ULL;
            const int64_t offset = static_cast<int64_t>((seed >> 20) % static_cast<uint64_t>(8 * period)) - 4 * period;
            const int64_t now = kStart + offset;
            const PaceStep step = NextFrame(Running(kStart, period), now, period);
            if (step.wait && (step.deadline <= now || step.deadline - now > period))
                bounded = false;
        }
        CHECK(bounded);
    }

    void WaitGuard()
    {
        const int64_t period = PeriodTicks(kTicks, 60000);
        const int64_t margin = kTicks / 1000 * kWaitMarginMs;
        const int64_t now = kStart;
        // A deadline far in the future (a bad clock value) is cut to one period plus the margin.
        CHECK(GuardDeadline(now + 1000 * period, now, period, kTicks) == now + period + margin);
        CHECK(GuardDeadline(INT64_MAX, now, period, kTicks) == now + period + margin);
        // A normal deadline is left alone.
        CHECK(GuardDeadline(now + period / 2, now, period, kTicks) == now + period / 2);
        CHECK(GuardDeadline(now + period + margin, now, period, kTicks) == now + period + margin);
        // No period or no clock rate: no wait at all.
        CHECK(GuardDeadline(now + period, now, 0, kTicks) == now);
        CHECK(GuardDeadline(now + period, now, period, 0) == now);
        // A clock near its end must not overflow.
        CHECK(GuardDeadline(INT64_MAX, INT64_MAX - 1, period, kTicks) == INT64_MAX - 1);
    }

    void BlockLayout()
    {
        // These offsets are the contract with Scarlett/Services/FrameLimiter/LimiterBlock.cs.
        CHECK(sizeof(Block) == 128);
        CHECK(kBlockSize == 128);
        CHECK(offsetof(Block, control) == 0);
        CHECK(offsetof(Block, status) == 64);
        CHECK(offsetof(Control, magic) == 0);
        CHECK(offsetof(Control, version) == 4);
        CHECK(offsetof(Control, limitMilliFps) == 8);
        CHECK(offsetof(Control, ownerPid) == 12);
        CHECK(offsetof(Control, generation) == 16);
        CHECK(offsetof(Control, reserved) == 20);
        CHECK(offsetof(Status, state) == 0);
        CHECK(offsetof(Status, error) == 4);
        CHECK(offsetof(Status, hooks) == 8);
        CHECK(offsetof(Status, libraryVersion) == 12);
        CHECK(offsetof(Status, framesSeen) == 16);
        CHECK(offsetof(Status, framesPaced) == 24);
        CHECK(offsetof(Status, lastWaitMicros) == 32);
        CHECK(offsetof(Status, seenGeneration) == 36);
        CHECK(offsetof(Status, reserved) == 40);
        CHECK(kMagic == 0x4D494C53);
        CHECK(kVersion == 1);
        CHECK(kHookPresent == 1 && kHookPresent1 == 2);
    }
}

int main()
{
    PeriodValues();
    PeriodNoOverflow();
    FirstFrame();
    SteadyEarlyFramesWait();
    EarlyFrameWaitsToDeadline();
    FrameOnDeadlineDoesNotWait();
    SlightlyLateKeepsCadence();
    VeryLateRestarts();
    PeriodChangeRestarts();
    NoPeriodNoWait();
    ClockBackwardsRestarts();
    DeadlineOverflowRestarts();
    WaitNeverLongerThanPeriod();
    WaitGuard();
    BlockLayout();

    printf("%d checks, %d failed\n", g_checks, g_failures);
    return g_failures == 0 ? 0 : 1;
}
