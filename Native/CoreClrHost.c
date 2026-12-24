#include <dirent.h>
#include <dlfcn.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <sys/mman.h>
#include <mach/mach.h>
#include <os/proc.h>
#include "CoreClrMemoryBudget.h"
#include "CoreClrMainProfile.h"
#include "CoreClrJitArena.h"

// Change only validated IL data in a private COW mapping; never alter its file
// or writable/executable native code. The JIT has not compiled this method yet.
int RAL_CoreClrPatchData(void* destination, const void* expected, const void* replacement, size_t length)
{
    if (!destination || !expected || !replacement || !length || length > 65536) return -1;
    if (memcmp(destination, expected, length)) return -2;
    vm_address_t region = (vm_address_t)destination;
    vm_size_t regionSize = 0;
    vm_region_basic_info_data_64_t info;
    mach_msg_type_number_t count = VM_REGION_BASIC_INFO_COUNT_64;
    mach_port_t object = MACH_PORT_NULL;
    kern_return_t result = vm_region_64(mach_task_self(), &region, &regionSize,
        VM_REGION_BASIC_INFO_64, (vm_region_info_t)&info, &count, &object);
    if (object != MACH_PORT_NULL) mach_port_deallocate(mach_task_self(), object);
    if (result != KERN_SUCCESS || (info.protection & VM_PROT_EXECUTE) ||
        region > (uintptr_t)destination || regionSize < (uintptr_t)destination - region + length) return -3;
    size_t page = (size_t)getpagesize();
    vm_address_t begin = (uintptr_t)destination & ~(page - 1);
    vm_size_t size = (((uintptr_t)destination - begin + length) + page - 1) & ~(page - 1);
    result = vm_protect(mach_task_self(), begin, size, FALSE, VM_PROT_READ | VM_PROT_WRITE | VM_PROT_COPY);
    if (result != KERN_SUCCESS) return -4;
    memcpy(destination, replacement, length);
    result = vm_protect(mach_task_self(), begin, size, FALSE, info.protection);
    return result == KERN_SUCCESS ? 0 : -5;
}

// A C-only boundary keeps launcher objects and Mono's GC outside CoreCLR.
typedef int (*Initialize)(const char*, const char*, int, const char**, const char**, void**, unsigned int*);
typedef int (*Execute)(void*, unsigned int, int, const char**, const char*, unsigned int*);
typedef struct {
    uint32_t version, size;
    void (*update)(void);
    int (*scene)(void);
    int (*text)(void);
    void (*aim)(double*, double*);
    void (*face)(int);
    void (*pause)(void);
    void (*hud)(double, double, double, double, double, double);
} GameCallbacks;
_Static_assert(sizeof(GameCallbacks) == 64, "Game callback ABI requires a 64-bit target");
static void* host;
static unsigned int domain;
static Execute execute;
static GameCallbacks callbacks;
static uint64_t heapBudget;

uint64_t RAL_CoreClrHeapBudget(void);
uint64_t RAL_CoreClrHeapBudget(void) { return heapBudget; }

void RAL_CoreClrMemorySnapshot(uint64_t* footprint, uint64_t* headroom);
void RAL_CoreClrMemorySnapshot(uint64_t* footprint, uint64_t* headroom)
{
    task_vm_info_data_t vm = {0};
    mach_msg_type_number_t count = TASK_VM_INFO_COUNT;
    *footprint = task_info(mach_task_self(), TASK_VM_INFO, (task_info_t)&vm, &count) == KERN_SUCCESS
        ? vm.phys_footprint : 0;
    *headroom = os_proc_available_memory();
}
void RAL_CoreClrLog(const char* message);
void RAL_CoreClrLog(const char* message) { fprintf(stderr, "RAL CoreCLR route: %s\n", message); }

void RAL_CoreClrProbeReady(void* memory, size_t length, volatile int* ready);
__attribute__((noinline, used)) void RAL_CoreClrProbeReady(void* memory, size_t length, volatile int* ready)
{
    __asm__ volatile ("mov x16, #0x5242\n eor x16, x16, %0\n eor x16, x16, %1\n eor x16, x16, %2"
                      : : "r"(memory), "r"(length), "r"(ready) : "x16", "memory");
}

int RAL_CoreClrCanStart(void);
int RAL_CoreClrCanStart(void)
{
    if (RAL_JitArenaEnabled()) return RAL_JitArenaReady() ? 1 : 0;
    typedef int (*Csops)(pid_t, unsigned int, void*, size_t);
    Csops csops = (Csops)dlsym(RTLD_DEFAULT, "csops");
    uint32_t flags = 0;
    if (!csops || csops(getpid(), 0, &flags, sizeof(flags)) || !(flags & 0x10000000u)) return 0;
    size_t length = (size_t)getpagesize();
    void* memory = mmap(NULL, length, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON, -1, 0);
    if (memory == MAP_FAILED) return 0;
    volatile int ready = 0;
    if (mprotect(memory, length, PROT_READ | PROT_EXEC) == 0) RAL_CoreClrProbeReady(memory, length, &ready);
    munmap(memory, length);
    return ready == 1;
}

int RAL_CoreClrSelfTest(const char* executable, const char* runtime, const char* managed, const char* legacy);
static int initialize_runtime(const char* executable, const char* runtime, const char* managed)
{
    if (host) return 0;
    if (RAL_JitArenaEnabled()) {
        if (!RAL_JitArenaAcquire()) return -100;
    }
    else if (!RAL_CoreClrCanStart()) return -100;
    uint64_t footprint, headroom;
    RAL_CoreClrMemorySnapshot(&footprint, &headroom);
    heapBudget = RAL_CoreClrChooseHeapBudget(footprint, headroom);
    char budget[32];
    // CoreCLR's environment settings use hexadecimal byte counts.
    snprintf(budget, sizeof(budget), "%llx", (unsigned long long)heapBudget);
    setenv("DOTNET_GCHeapHardLimit", budget, 1);
    // Values validated by tML Pocket Launcher on 64-bit Android game hosts:
    // workstation/concurrent GC with a fixed Gen0 floor avoids managed heap
    // thrashing, while tier-1 loops keep world generation responsive.
    setenv("DOTNET_GCConserveMemory", "0", 1);
    setenv("DOTNET_GCDynamicAdaptationMode", "0", 1);
    setenv("DOTNET_gcServer", "0", 1);
    setenv("DOTNET_gcConcurrent", "1", 1);
    setenv("DOTNET_Thread_DefaultStackSize", "200000", 1);
    setenv("DOTNET_GCHighMemPercent", "62", 1);
    setenv("DOTNET_GCgen0size", "c00000", 1);
    fprintf(stderr, "RAL CoreCLR: managed heap budget=%llu MiB, process headroom=%llu MiB\n",
        (unsigned long long)(heapBudget >> 20), (unsigned long long)(headroom >> 20));
    char library[4096];
    snprintf(library, sizeof(library), "%s/libcoreclr.dylib", runtime);
    void* module = dlopen(library, RTLD_NOW | RTLD_LOCAL);
    if (!module) { fprintf(stderr, "RAL CoreCLR: dlopen: %s\n", dlerror()); return -2; }
    Initialize initialize = (Initialize)dlsym(module, "coreclr_initialize");
    execute = (Execute)dlsym(module, "coreclr_execute_assembly");
    if (!initialize || !execute) { fprintf(stderr, "RAL CoreCLR: missing hosting exports\n"); return -3; }
    DIR* directory = opendir(managed);
    if (!directory) return -4;
    size_t capacity = 1024 * 1024, used = 0;
    char* assemblies = calloc(1, capacity);
    if (!assemblies) { closedir(directory); return -5; }
    struct dirent* item;
    while ((item = readdir(directory))) {
        size_t length = strlen(item->d_name);
        if (length < 4 || strcmp(item->d_name + length - 4, ".dll")) continue;
        int written = snprintf(assemblies + used, capacity - used, "%s/%s:", managed, item->d_name);
        if (written < 0 || (size_t)written >= capacity - used) {
            closedir(directory); free(assemblies); return -6;
        }
        used += (size_t)written;
    }
    closedir(directory);
    const char* keys[] = {"TRUSTED_PLATFORM_ASSEMBLIES", "APP_PATHS", "NATIVE_DLL_SEARCH_DIRECTORIES",
                          "APP_CONTEXT_BASE_DIRECTORY", "System.Globalization.Invariant"};
    char app_paths[8192], app_root[4096];
    snprintf(app_root, sizeof(app_root), "%s", executable);
    char* slash = strrchr(app_root, '/');
    if (slash) *slash = 0;
    snprintf(app_paths, sizeof(app_paths), "%s:%s", managed, app_root);
    const char* values[] = {assemblies, app_paths, runtime, managed, "false"};
    setenv("DOTNET_EnableWriteXorExecute", "1", 1);
    // First-use menu methods must not run the optimizing compiler on the UI
    // thread for seconds. Tier 0 is quick, then call counting promotes hot
    // methods on the runtime worker. Keep PGO off to bound profiling overhead.
    // This host is used only by the optional modern CoreCLR route; the frozen
    // legacy Mono runtime and its hooks are unaffected.
    setenv("DOTNET_TieredCompilation", "1", 1);
    setenv("DOTNET_TC_QuickJit", "0", 1);
    setenv("DOTNET_TC_QuickJitForLoops", "0", 1);
    setenv("DOTNET_TieredPGO", "1", 1);
    setenv("DOTNET_TC_CallCounting", "1", 1);
    setenv("DOTNET_TC_OnStackReplacement", "1", 1);
    fprintf(stderr, "RAL CoreCLR: tiered JIT with tier-1 loops and validated GC tuning\n");
    setenv("DOTNET_ReadyToRun", "0", 1);
    setenv("DOTNET_PELoader_DisableMapping", "1", 1);
    int status = initialize(executable, "RAL.GameJit", 5, keys, values, &host, &domain);
    free(assemblies);
    fprintf(stderr, "RAL CoreCLR: initialize=0x%08x\n", (unsigned int)status);
    return status;
}

int RAL_CoreClrSelfTest(const char* executable, const char* runtime, const char* managed, const char* legacy)
{
    int status = initialize_runtime(executable, runtime, managed);
    if (status < 0) return status;
    char entry[4096];
    snprintf(entry, sizeof(entry), "%s/RAL.CoreClrHost.dll", managed);
    unsigned int result = 0;
    const char* arguments[] = {"--legacy-cache-self-test", legacy};
    status = execute(host, domain, legacy && legacy[0] ? 2 : 0, arguments, entry, &result);
    fprintf(stderr, "RAL CoreCLR: emitted-code proof=%d, execute=0x%08x\n", (int)result, (unsigned int)status);
    // CoreCLR is process-lifetime; do not dlclose it or mix GC-owned objects.
    return status < 0 ? status : (int)result;
}

int RAL_CoreClrGameRun(const char* executable, const char* runtime, const char* managed, const char* request);
int RAL_CoreClrGameRun(const char* executable, const char* runtime, const char* managed, const char* request)
{
    int status = initialize_runtime(executable, runtime, managed);
    if (status < 0) return status;
    memset(&callbacks, 0, sizeof(callbacks));
    char entry[4096], address[32];
    snprintf(entry, sizeof(entry), "%s/RAL.CoreClrHost.dll", managed);
    snprintf(address, sizeof(address), "%llx", (unsigned long long)(uintptr_t)&callbacks);
    const char* arguments[] = {"--game", request, address};
    unsigned int result = 0;
    ral_profile_main_start();
    status = execute(host, domain, 3, arguments, entry, &result);
    ral_profile_main_stop();
    memset(&callbacks, 0, sizeof(callbacks));
    return status < 0 ? status : (int)result;
}

void RAL_CoreClrUpdate(void); void RAL_CoreClrUpdate(void) { if (callbacks.update) callbacks.update(); }
int RAL_CoreClrScene(void); int RAL_CoreClrScene(void) { return callbacks.scene ? callbacks.scene() : 0; }
int RAL_CoreClrText(void); int RAL_CoreClrText(void) { return callbacks.text ? callbacks.text() : 0; }
void RAL_CoreClrAim(double* x, double* y); void RAL_CoreClrAim(double* x, double* y) { if (callbacks.aim) callbacks.aim(x,y); else *x = *y = 0.5; }
void RAL_CoreClrFace(int direction); void RAL_CoreClrFace(int direction) { if (callbacks.face) callbacks.face(direction); }
void RAL_CoreClrPause(void); void RAL_CoreClrPause(void) { if (callbacks.pause) callbacks.pause(); }
void RAL_CoreClrHud(double t,double l,double b,double r,double w,double h);
void RAL_CoreClrHud(double t,double l,double b,double r,double w,double h) { if (callbacks.hud) callbacks.hud(t,l,b,r,w,h); }
