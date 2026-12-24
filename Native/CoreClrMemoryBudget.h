#ifndef RAL_CORECLR_MEMORY_BUDGET_H
#define RAL_CORECLR_MEMORY_BUDGET_H
#include <stdint.h>

// The GC shares the iOS process limit with Metal, Mono/UIKit, native loader/JIT
// allocations and executable mappings. Physical device RAM is not that limit.
static uint64_t RAL_CoreClrChooseHeapBudget(uint64_t footprint, uint64_t headroom)
{
    const uint64_t mib = 1024 * 1024;
    if (!headroom || footprint > UINT64_MAX - headroom) return 1024 * mib;
    uint64_t processBudget = footprint + headroom;
    uint64_t budget = processBudget / 20 * 9; // Reserve 55% for the other consumers.
    if (budget < 256 * mib) budget = 256 * mib;
    if (budget > 4096 * mib) budget = 4096 * mib;
    return budget / (64 * mib) * (64 * mib);
}
#endif
