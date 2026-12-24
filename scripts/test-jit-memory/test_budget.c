#include "../../Native/CoreClrMemoryBudget.h"
#include <assert.h>
#include <stdio.h>
int main(void)
{
    const uint64_t mib = 1024 * 1024;
    assert(RAL_CoreClrChooseHeapBudget(128 * mib, 2220 * mib) == 1024 * mib);
    assert(RAL_CoreClrChooseHeapBudget(256 * mib, 5888 * mib) == 2752 * mib);
    assert(RAL_CoreClrChooseHeapBudget(256 * mib, 9216 * mib) == 4096 * mib);
    assert(RAL_CoreClrChooseHeapBudget(128 * mib, 512 * mib) == 256 * mib);
    assert(RAL_CoreClrChooseHeapBudget(128 * mib, 0) == 1024 * mib);
    assert(RAL_CoreClrChooseHeapBudget(UINT64_MAX, 1) == 1024 * mib);
    for (uint64_t total = 640 * mib; total < 12288 * mib; total += mib) {
        uint64_t budget = RAL_CoreClrChooseHeapBudget(128 * mib, total - 128 * mib);
        assert(budget >= 256 * mib && budget <= 4096 * mib);
        assert(budget % (64 * mib) == 0);
        assert(budget <= total / 20 * 9);
    }
    puts("PASS: iOS process budget leaves native/GPU headroom, respects caps and handles unavailable telemetry.");
}
