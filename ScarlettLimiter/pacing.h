// The frame pacing rules, kept free of Windows headers so the test program can check them with made-up clock values.
//
// All times are QueryPerformanceCounter ticks. Nothing here reads a clock, allocates or throws: the library calls it
// from inside the game's Present.
#pragma once
#include <stdint.h>

namespace limiter
{
    // One swap chain's schedule. A default-made one has no schedule yet, so the next frame starts one.
    struct Schedule
    {
        int64_t lastDeadline = 0;   // the deadline the cadence counts from
        int64_t period = 0;         // the period that deadline was counted with; 0 = no schedule yet
    };

    struct PaceStep
    {
        bool wait = false;          // true: hold the frame until deadline
        int64_t deadline = 0;       // when wait is true, the time to hold the frame until
        Schedule next;              // the schedule to keep for the following frame
    };

    // Below 1 fps a single frame would hold the game for more than a second, which is never a limit anyone set on
    // purpose; a value that low is treated as a damaged block and the frame goes straight through.
    constexpr uint32_t kMinLimitMilliFps = 1000;

    // How far past one period the wait guard lets a wait run, in thousandths of a second.
    constexpr int64_t kWaitMarginMs = 2;

    // Ticks between frames for a limit in thousandths of a frame a second: ticksPerSecond * 1000 / limitMilliFps,
    // split so that no step can overflow 64 bits whatever the clock rate. Returns 0 (no pacing) for a limit of 0, one
    // below kMinLimitMilliFps, or a clock rate that makes no sense.
    inline int64_t PeriodTicks(int64_t ticksPerSecond, uint32_t limitMilliFps)
    {
        if (ticksPerSecond <= 0 || limitMilliFps < kMinLimitMilliFps)
            return 0;
        const uint64_t f = static_cast<uint64_t>(ticksPerSecond);
        const uint64_t m = limitMilliFps;
        const uint64_t whole = f / m;          // <= f, and f / 1000 at most since m >= 1000
        const uint64_t rest = f % m;           // < m < 2^32, so rest * 1000 fits easily
        const uint64_t period = whole * 1000 + rest * 1000 / m;
        // whole * 1000 <= f, so this cannot overflow; the check keeps a zero period out of the schedule.
        return period == 0 ? 0 : static_cast<int64_t>(period);
    }

    // The schedule for one presented frame.
    //   - The deadline is the last deadline plus the period.
    //   - A frame before its deadline waits until it.
    //   - A frame late by up to one period does not wait and keeps the cadence: the next deadline still counts from
    //     the one it missed, so a single slow frame does not shift every frame after it.
    //   - The first frame, a changed period, or a frame more than one period late starts the schedule again from now
    //     with no wait. A game frozen by Quick Resume or a machine back from sleep arrives minutes late; restarting
    //     is what keeps it from either bursting frames to catch up or stalling.
    //   - A frame that would wait longer than a whole period can only come from a clock that went backwards; it too
    //     restarts rather than holding the game.
    inline PaceStep NextFrame(const Schedule& last, int64_t now, int64_t period)
    {
        PaceStep step;
        if (period <= 0)
            return step;   // no pacing: no wait, and no schedule kept

        // A default-made schedule has period 0, so the first frame always restarts here.
        const bool restart =
            last.period != period ||
            last.lastDeadline > INT64_MAX - period;

        if (!restart)
        {
            const int64_t deadline = last.lastDeadline + period;
            if (now < deadline)
            {
                if (deadline - now <= period)
                {
                    step.wait = true;
                    step.deadline = deadline;
                    step.next.lastDeadline = deadline;
                    step.next.period = period;
                    return step;
                }
                // More than a period ahead: the clock went backwards. Fall through to a restart.
            }
            else if (now - deadline <= period)
            {
                step.next.lastDeadline = deadline;
                step.next.period = period;
                return step;
            }
        }

        step.next.lastDeadline = now;
        step.next.period = period;
        return step;
    }

    // The wait guard: whatever the arithmetic produced, a frame is never held longer than one period plus a small
    // margin from now. A bad clock value must not be able to hang the game.
    inline int64_t GuardDeadline(int64_t deadline, int64_t now, int64_t period, int64_t ticksPerSecond)
    {
        if (period <= 0 || ticksPerSecond <= 0)
            return now;
        const int64_t margin = ticksPerSecond / 1000 * kWaitMarginMs;
        const int64_t longest = period + margin;
        if (now > INT64_MAX - longest)
            return now;
        const int64_t latest = now + longest;
        return deadline > latest ? latest : deadline;
    }
}
