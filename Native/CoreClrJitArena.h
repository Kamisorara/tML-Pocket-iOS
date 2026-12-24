#ifndef RAL_CORECLR_JIT_ARENA_H
#define RAL_CORECLR_JIT_ARENA_H

#include <stdbool.h>
#include <stddef.h>

bool RAL_JitArenaEnabled(void);
bool RAL_JitArenaReady(void);
bool RAL_JitArenaAcquire(void);

#endif
