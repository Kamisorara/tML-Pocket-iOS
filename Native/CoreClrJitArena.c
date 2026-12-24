#include "CoreClrJitArena.h"

#include <errno.h>
#include <libkern/OSCacheControl.h>
#include <mach/mach.h>
#include <setjmp.h>
#include <signal.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/sysctl.h>
#include <unistd.h>

#define RAL_ARENA_CAPACITY 0x8000000ull    /* 128 MiB requested from StikDebug */
#define RAL_MONOMOD_CAPACITY 0x400000ull   /* 4 MiB reserved at the top */
#define RAL_ARENA_PAGE 0x4000ull           /* Apple arm64 page size */

#ifndef P_TRACED
#define P_TRACED 0x00000800
#endif
#ifndef CS_OPS_STATUS
#define CS_OPS_STATUS 0
#endif
#ifndef CS_DEBUGGED
#define CS_DEBUGGED 0x10000000
#endif

/* csops has no public header in the iOS SDK, but is exported by libSystem. */
extern int csops(pid_t pid, unsigned int ops, void *useraddr, size_t usersize);

typedef enum {
    RAL_ARENA_IDLE = 0,
    RAL_ARENA_READY = 1,
    RAL_ARENA_FAILED = 2,
} RalArenaState;

static volatile RalArenaState arena_state = RAL_ARENA_IDLE;

static void arena_log(const char *message)
{
    fprintf(stderr, "RAL JIT arena: %s\n", message);
}

static void arena_logf(const char *format, ...)
{
    va_list arguments;
    va_start(arguments, format);
    fprintf(stderr, "RAL JIT arena: ");
    vfprintf(stderr, format, arguments);
    fputc('\n', stderr);
    va_end(arguments);
}

static bool live_debugger_attached(void)
{
    pid_t pid = getpid();
    uint32_t flags = 0;
    if (csops(pid, CS_OPS_STATUS, &flags, sizeof(flags)) != 0 || !(flags & CS_DEBUGGED)) {
        return false;
    }

    int mib[4] = { CTL_KERN, KERN_PROC, KERN_PROC_PID, pid };
    struct kinfo_proc info;
    size_t size = sizeof(info);
    memset(&info, 0, sizeof(info));
    if (sysctl(mib, 4, &info, &size, NULL, 0) != 0 || size != sizeof(info)) {
        return false;
    }
    return (info.kp_proc.p_flag & P_TRACED) != 0;
}

__attribute__((noinline, optnone, naked)) static void *arena_prepare(uintptr_t requested, size_t capacity)
{
    __asm__(
        "mov x16, #1\n"
        "brk #0xf00d\n"
        "ret\n"
    );
}

__attribute__((noinline, optnone, naked)) static void arena_detach(void)
{
    __asm__(
        "mov x16, #0\n"
        "brk #0xf00d\n"
        "ret\n"
    );
}

static bool wait_for_live_debugger(int timeout_seconds)
{
    arena_log("waiting for StikDebug and scripts/stikdebug/tml-jit26.js (up to 120 seconds)");
    for (int waited = 0; waited <= timeout_seconds; waited++) {
        if (live_debugger_attached()) {
            return true;
        }
        if (waited == timeout_seconds) {
            break;
        }
        sleep(1);
        if (waited > 0 && waited % 15 == 0) {
            arena_logf("still waiting for a live debugger (%d/%d seconds)", waited, timeout_seconds);
        }
    }
    arena_log("no live debugger after the timeout; refusing to raise an unserved brk");
    return false;
}

static void inspect_arena(uintptr_t arena)
{
    vm_address_t address = (vm_address_t)arena;
    vm_size_t region_size = 0;
    vm_region_basic_info_data_64_t info;
    mach_msg_type_number_t count = VM_REGION_BASIC_INFO_COUNT_64;
    mach_port_t object = MACH_PORT_NULL;
    kern_return_t result = vm_region_64(mach_task_self(), &address, &region_size,
        VM_REGION_BASIC_INFO_64, (vm_region_info_t)&info, &count, &object);
    if (object != MACH_PORT_NULL) {
        mach_port_deallocate(mach_task_self(), object);
    }
    if (result != KERN_SUCCESS) {
        arena_logf("vm_region inspection failed: kr=%d", (int)result);
        return;
    }
    arena_logf("kernel region start=0x%llx size=%llu current=0x%x max=0x%x",
        (unsigned long long)address, (unsigned long long)region_size,
        (unsigned)info.protection, (unsigned)info.max_protection);
}

static uint8_t *map_rw_alias(void *source, size_t size)
{
    vm_address_t alias = 0;
    vm_prot_t current = VM_PROT_NONE;
    vm_prot_t maximum = VM_PROT_NONE;
    kern_return_t result = vm_remap(mach_task_self(), &alias, size, 0, VM_FLAGS_ANYWHERE,
        mach_task_self(), (vm_address_t)source, FALSE, &current, &maximum, VM_INHERIT_NONE);
    if (result != KERN_SUCCESS) {
        arena_logf("vm_remap RW alias failed: kr=%d (0x%x)", (int)result, (unsigned)result);
        return NULL;
    }
    arena_logf("RW alias at 0x%llx (current=0x%x max=0x%x)",
        (unsigned long long)alias, (unsigned)current, (unsigned)maximum);

    if (mprotect((void *)alias, size, PROT_READ | PROT_WRITE) == 0) {
        return (uint8_t *)(uintptr_t)alias;
    }
    arena_logf("BSD mprotect RW failed (errno=%d); trying vm_protect", errno);
    result = vm_protect(mach_task_self(), alias, size, FALSE, VM_PROT_READ | VM_PROT_WRITE);
    if (result == KERN_SUCCESS) {
        return (uint8_t *)(uintptr_t)alias;
    }
    arena_logf("vm_protect RW failed: kr=%d (0x%x)", (int)result, (unsigned)result);
    vm_deallocate(mach_task_self(), alias, size);
    return NULL;
}

static sigjmp_buf probe_jump;
static volatile sig_atomic_t probe_faulted;

static void probe_fault_handler(int signal_number, siginfo_t *info, void *context)
{
    (void)context;
    probe_faulted = 1;
    arena_logf("probe fault sig=%d address=%p", signal_number, info ? info->si_addr : NULL);
    siglongjmp(probe_jump, 1);
}

/* Runs only after detach: a live debugger would take the Mach exception first. */
static bool probe_execution(uint8_t *rx_view, uint8_t *rw_view)
{
    struct sigaction action;
    struct sigaction old_bus;
    struct sigaction old_segv;
    struct sigaction old_ill;
    memset(&action, 0, sizeof(action));
    action.sa_sigaction = probe_fault_handler;
    action.sa_flags = SA_SIGINFO;
    sigemptyset(&action.sa_mask);
    if (sigaction(SIGBUS, &action, &old_bus) != 0 ||
        sigaction(SIGSEGV, &action, &old_segv) != 0 ||
        sigaction(SIGILL, &action, &old_ill) != 0) {
        return false;
    }

    const uint32_t return_42[2] = { 0x52800540u, 0xd65f03c0u }; /* mov w0,#42; ret */
    const uint32_t return_43 = 0x52800560u;                     /* mov w0,#43 */
    bool ok = false;
    probe_faulted = 0;
    if (sigsetjmp(probe_jump, 1) == 0) {
        memcpy(rw_view, return_42, sizeof(return_42));
        sys_icache_invalidate(rw_view, sizeof(return_42));
        sys_icache_invalidate(rx_view, sizeof(return_42));
        int32_t (*function)(void) = (int32_t (*)(void))rx_view;
        int32_t first = function();
        arena_logf("post-detach probe #1 returned %d (expected 42)", first);
        if (first == 42) {
            memcpy(rw_view, &return_43, sizeof(return_43));
            sys_icache_invalidate(rw_view, sizeof(return_43));
            sys_icache_invalidate(rx_view, sizeof(return_43));
            int32_t second = function();
            arena_logf("post-detach probe #2 returned %d (expected 43)", second);
            ok = second == 43;
        }
    }

    sigaction(SIGBUS, &old_bus, NULL);
    sigaction(SIGSEGV, &old_segv, NULL);
    sigaction(SIGILL, &old_ill, NULL);
    return !probe_faulted && ok;
}

static void set_hex_environment(const char *name, unsigned long long value)
{
    char text[32];
    snprintf(text, sizeof(text), "%llx", value);
    setenv(name, text, 1);
}

bool RAL_JitArenaEnabled(void)
{
    const char *legacy = getenv("RAL_JIT_LLDB");
    if (legacy && legacy[0] && strcmp(legacy, "0") != 0) {
        return false;
    }
    const char *disabled = getenv("RAL_JIT_ARENA");
    return !(disabled && disabled[0] && strcmp(disabled, "0") == 0);
}

bool RAL_JitArenaReady(void)
{
    return arena_state == RAL_ARENA_READY;
}

bool RAL_JitArenaAcquire(void)
{
    if (arena_state == RAL_ARENA_READY) {
        return true;
    }
    if (arena_state == RAL_ARENA_FAILED) {
        arena_log("one-shot acquisition already failed; not retrying");
        return false;
    }

    if (!wait_for_live_debugger(120)) {
        arena_state = RAL_ARENA_FAILED;
        return false;
    }
    /* The session can disappear between the wait loop and the brk. */
    if (!live_debugger_attached()) {
        arena_log("debugger disappeared immediately before brk; refusing the request");
        arena_state = RAL_ARENA_FAILED;
        return false;
    }

    arena_log("raising brk #0xf00d for 128 MiB RX; StikDebug is sweeping 8192 pages");
    void *arena = arena_prepare((uintptr_t)NULL, (size_t)RAL_ARENA_CAPACITY);
    if (arena == NULL) {
        arena_log("StikDebug did not return an arena");
        arena_state = RAL_ARENA_FAILED;
        return false;
    }
    if (((uintptr_t)arena & (RAL_ARENA_PAGE - 1)) != 0) {
        arena_logf("granted arena 0x%llx is not 16 KiB aligned", (unsigned long long)(uintptr_t)arena);
        if (live_debugger_attached()) {
            arena_detach();
        }
        arena_state = RAL_ARENA_FAILED;
        return false;
    }
    arena_logf("RX arena granted at 0x%llx", (unsigned long long)(uintptr_t)arena);
    inspect_arena((uintptr_t)arena);

    uint8_t *rw_alias = map_rw_alias(arena, (size_t)RAL_ARENA_CAPACITY);
    arena_log("requesting detach before any managed execution");
    if (live_debugger_attached()) {
        arena_detach();
        arena_log("debugger detached; page blessings remain in force");
    } else {
        arena_log("debugger was already gone; skipping the detach brk");
    }
    if (rw_alias == NULL) {
        arena_log("RW alias creation failed; keeping the granted arena unmapped from CoreCLR");
        arena_state = RAL_ARENA_FAILED;
        return false;
    }

    if (!probe_execution((uint8_t *)arena, rw_alias)) {
        arena_log("42/43 execution probe failed; CoreCLR will not start");
        /* Keep the failed mappings out of diagnostics instead of unmapping a
           debugger-owned region. Only the private alias is reclaimed. */
        munmap(rw_alias, (size_t)RAL_ARENA_CAPACITY);
        arena_state = RAL_ARENA_FAILED;
        return false;
    }

    const uintptr_t monomod_offset = RAL_ARENA_CAPACITY - RAL_MONOMOD_CAPACITY;
    set_hex_environment("RAL_JIT_RX", (uintptr_t)arena);
    set_hex_environment("RAL_JIT_RW", (uintptr_t)rw_alias);
    set_hex_environment("RAL_JIT_SIZE", (unsigned long long)(RAL_ARENA_CAPACITY - RAL_MONOMOD_CAPACITY));
    set_hex_environment("RAL_MONOMOD_RX", (uintptr_t)arena + monomod_offset);
    set_hex_environment("RAL_MONOMOD_RW", (uintptr_t)rw_alias + monomod_offset);
    set_hex_environment("RAL_MONOMOD_SIZE", (unsigned long long)RAL_MONOMOD_CAPACITY);
    arena_logf("arena ready rx=0x%llx rw=0x%llx coreclr-size=0x%llx monomod-size=0x%llx",
        (unsigned long long)(uintptr_t)arena, (unsigned long long)(uintptr_t)rw_alias,
        (unsigned long long)(RAL_ARENA_CAPACITY - RAL_MONOMOD_CAPACITY),
        (unsigned long long)RAL_MONOMOD_CAPACITY);
    arena_state = RAL_ARENA_READY;
    return true;
}
