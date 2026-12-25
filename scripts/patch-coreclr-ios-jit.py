"""Adapt pinned CoreCLR 10.0.14 to the one-shot RAL JIT arena."""
from pathlib import Path
import sys

root = Path(sys.argv[1])


def edit(relative, old, new, count=1):
    path = root / relative
    text = path.read_text(encoding="utf-8")
    if new in text:
        return
    if text.count(old) != count:
        raise SystemExit(f"Unexpected upstream code: {relative}: {old[:90]}")
    path.write_text(text.replace(old, new), encoding="utf-8", newline="")


def replace_function(relative, signature, next_signature, replacement):
    path = root / relative
    text = path.read_text(encoding="utf-8")
    start = text.index(signature)
    end = text.index(next_signature, start)
    path.write_text(text[:start] + replacement + text[end:], encoding="utf-8", newline="")


# Preserve the iOS unwind and PAL fixes from the previous experimental build.
edit("src/coreclr/pal/src/map/virtual.cpp",
     "#if defined(HOST_APPLE) && defined(HOST_ARM64) && !defined(HOST_OSX)",
     "#if defined(HOST_APPLE) && defined(HOST_ARM64) && !defined(HOST_OSX) && !defined(HOST_IOS)", 2)
edit("src/coreclr/pal/src/map/virtual.cpp",
     "#ifdef __APPLE__\n    if ((fAllocationType & MEM_RESERVE_EXECUTABLE) && IsRunningOnMojaveHardenedRuntime())",
     "#if defined(__APPLE__) && !defined(HOST_IOS)\n    if ((fAllocationType & MEM_RESERVE_EXECUTABLE) && IsRunningOnMojaveHardenedRuntime())")
edit("src/coreclr/pal/src/map/virtual.cpp",
     "PALAPI VOID PAL_JitWriteProtect(bool writeEnable)\n{",
     "PALAPI VOID PAL_JitWriteProtect(bool writeEnable)\n{\n#ifdef HOST_IOS\n    return; // Arena mode uses separate RX/RW mappings.\n#else")
edit("src/coreclr/pal/src/map/virtual.cpp",
     "}\n#endif // HOST_APPLE && HOST_ARM64",
     "#endif // HOST_IOS\n}\n#endif // HOST_APPLE && HOST_ARM64")

edit("src/coreclr/pal/src/exception/seh-unwind.cpp",
     "    winContext->Pc = winContext->Pc & 0x7fffffffffffull;",
     """#ifdef HOST_IOS
    // XPACLRI strips instruction PAC while preserving a non-PAC return address.
    DWORD64 canonicalPC;
    __asm__ volatile ("mov x16, x30\\n mov x30, %1\\n hint #7\\n mov %0, x30\\n mov x30, x16"
                      : "=r"(canonicalPC) : "r"(winContext->Pc) : "x16", "x30");
    winContext->Pc = canonicalPC;
#else
    winContext->Pc = winContext->Pc & 0x7fffffffffffull;
#endif""")

# ReadyToRun is disabled, but keep image relocation away from iOS MAP_JIT.
edit("src/coreclr/vm/peimagelayout.cpp",
     "defined(__APPLE__) && defined(HOST_ARM64)",
     "defined(__APPLE__) && defined(HOST_ARM64) && !defined(HOST_IOS)", 4)
edit("src/coreclr/vm/peimagelayout.cpp",
     "#else\n                    // On SELinux, we cannot change protection",
     "#elif !defined(HOST_IOS)\n                    // On SELinux, we cannot change protection")
image_path = root / "src/coreclr/vm/peimagelayout.cpp"
if "ral_ios_authorize_image_code" in image_path.read_text():
    raise SystemExit("Stale R2R authorization is already present in upstream checkout")

edit("src/coreclr/utilcode/executableallocator.cpp",
     "#if defined(HOST_APPLE) && defined(HOST_ARM64) || defined(HOST_WASM)\n    return false;",
     "#if defined(HOST_WASM)\n    return false;")
edit("src/coreclr/utilcode/executableallocator.cpp",
     '#include "pedecoder.h"\n#include "executableallocator.h"\n#include <configuration.h>',
     '#include "pedecoder.h"\n#include "executableallocator.h"\n#include <configuration.h>\n#ifdef HOST_IOS\n#include <stdio.h>\n#endif')
edit("src/coreclr/utilcode/executableallocator.cpp",
     """bool ExecutableAllocator::AllocateOffset(size_t* pOffset, size_t size)
{
    LIMITED_METHOD_CONTRACT;

    size_t offset = m_freeOffset;
    size_t newFreeOffset = offset + size;

    if (newFreeOffset > m_maxExecutableCodeSize)
    {
        return false;
    }

    m_freeOffset = newFreeOffset;

    *pOffset = offset;

    return true;
}""",
     """bool ExecutableAllocator::AllocateOffset(size_t* pOffset, size_t size)
{
    LIMITED_METHOD_CONTRACT;

    size_t offset = m_freeOffset;
    size_t newFreeOffset = offset + size;

    if (newFreeOffset > m_maxExecutableCodeSize)
    {
#ifdef HOST_IOS
        fprintf(stderr, "[ral-coreclr-arena] exhausted requested=%zu used=%zu capacity=%zu\\n",
            size, offset, m_maxExecutableCodeSize);
#endif
        return false;
    }

    m_freeOffset = newFreeOffset;

#ifdef HOST_IOS
    {
        static size_t ralLoggedPeak;
        const size_t megabyte = 1024 * 1024;
        if (m_freeOffset / megabyte >= ralLoggedPeak + 8)
        {
            ralLoggedPeak = m_freeOffset / megabyte;
            fprintf(stderr, "[ral-coreclr-arena] used=%zu MiB capacity=%zu MiB\\n",
                m_freeOffset / megabyte, m_maxExecutableCodeSize / megabyte);
        }
    }
#endif

    *pOffset = offset;

    return true;
}""")
edit("src/coreclr/utilcode/executableallocator.cpp",
     "#if defined(HOST_APPLE) && defined(HOST_ARM64)\n    return true;\n#else\n    return g_isWXorXEnabled;\n#endif",
     "#if defined(HOST_APPLE) && defined(HOST_ARM64)\n    return g_isWXorXEnabled;\n#else\n    return g_isWXorXEnabled;\n#endif")
edit("src/coreclr/utilcode/executableallocator.cpp",
     '    g_isWXorXEnabled = Configuration::GetKnobBooleanValue(W("System.Runtime.EnableWriteXorExecute"), CLRConfig::EXTERNAL_EnableWriteXorExecute);',
     """#if defined(HOST_APPLE) && defined(HOST_ARM64) && defined(HOST_IOS)
    // An iOS CoreCLR request is an arena request. A missing arena fails below.
    g_isWXorXEnabled = true;
#else
    g_isWXorXEnabled = Configuration::GetKnobBooleanValue(W("System.Runtime.EnableWriteXorExecute"), CLRConfig::EXTERNAL_EnableWriteXorExecute);
#endif""")
edit("src/coreclr/utilcode/executableallocator.cpp",
     """        if (!VMToOSInterface::CreateDoubleMemoryMapper(&m_doubleMemoryMapperHandle, &m_maxExecutableCodeSize))
        {
            g_isWXorXEnabled = false;
            return true;
        }""",
     """        if (!VMToOSInterface::CreateDoubleMemoryMapper(&m_doubleMemoryMapperHandle, &m_maxExecutableCodeSize))
        {
            g_isWXorXEnabled = false;
#if defined(HOST_APPLE) && defined(HOST_ARM64) && defined(HOST_IOS)
            return false;
#else
            return true;
#endif
        }""")

# Make ExecutableWriterHolder consult the runtime allocator mode.
path = root / "src/coreclr/inc/executableallocator.h"
header = path.read_text(encoding="utf-8")
private_decl = """    // Return true if double mapping is enabled.
    static bool IsDoubleMappingEnabled();

"""
public_decl = """    // Return true if double mapping is enabled.
    static bool IsDoubleMappingEnabled();

"""
if private_decl not in header:
    raise SystemExit("Unexpected ExecutableAllocator private section")
if header.count(public_decl) != 1:
    raise SystemExit("Unexpected ExecutableAllocator accessor declaration")
header = header.replace(private_decl, "", 1)
anchor = """    // Return true if W^X is enabled
    static bool IsWXORXEnabled();

"""
if anchor not in header:
    raise SystemExit("Unexpected ExecutableAllocator public section")
path.write_text(header.replace(anchor, anchor + public_decl), encoding="utf-8", newline="")

edit("src/coreclr/inc/executableallocator.h",
     """#if defined(HOST_APPLE) && defined(HOST_ARM64) && !defined(DACCESS_COMPILE)
        if (m_addressRX != NULL)
        {
            PAL_JitWriteProtect(false);
        }
#else
        if (m_addressRX != m_addressRW)
        {
            ExecutableAllocator::Instance()->UnmapRW((void*)m_addressRW);
        }
#endif""",
     """#if defined(HOST_APPLE) && defined(HOST_ARM64) && !defined(DACCESS_COMPILE)
        if (!ExecutableAllocator::Instance()->IsDoubleMappingEnabled())
        {
            if (m_addressRX != NULL)
            {
                PAL_JitWriteProtect(false);
            }
        }
        else
#endif
        if (m_addressRX != m_addressRW)
        {
            ExecutableAllocator::Instance()->UnmapRW((void*)m_addressRW);
        }""")
edit("src/coreclr/inc/executableallocator.h",
     """#if defined(HOST_APPLE) && defined(HOST_ARM64)
        m_addressRW = addressRX;
        PAL_JitWriteProtect(true);
#else
        m_addressRW = (T *)ExecutableAllocator::Instance()->MapRW((void*)addressRX, size, cacheMapping);
#endif""",
     """#if defined(HOST_APPLE) && defined(HOST_ARM64)
        if (!ExecutableAllocator::Instance()->IsDoubleMappingEnabled())
        {
            m_addressRW = addressRX;
            PAL_JitWriteProtect(true);
        }
        else
#endif
        {
            m_addressRW = (T *)ExecutableAllocator::Instance()->MapRW((void*)addressRX, size, cacheMapping);
        }""")

# The old LLDB hook and R2R authorization are deliberately absent.
edit("src/coreclr/minipal/Unix/doublemapping.cpp",
     "bool IsMapJitFlagNeeded()\n{",
     "bool IsMapJitFlagNeeded()\n{\n#ifdef TARGET_IOS\n    return false;\n#endif")

cmake_path = root / "src/coreclr/clrdefinitions.cmake"
cmake = cmake_path.read_text(encoding="utf-8")
feature_block = """if (CLR_CMAKE_TARGET_APPLE)
#  Re-enable when dbgshim containing https://github.com/dotnet/diagnostics/pull/5487 is generally available
#  add_definitions(-DFEATURE_MAP_THUNKS_FROM_IMAGE)
endif()
"""
if feature_block not in cmake:
    raise SystemExit("Unexpected upstream FEATURE_MAP_THUNKS_FROM_IMAGE configuration")

mapping_relative = "src/coreclr/minipal/Unix/doublemapping.cpp"
mapping_path = root / mapping_relative
mapping = mapping_path.read_text(encoding="utf-8")

if "RAL_JIT_ARENA_BACKEND" not in mapping:
    helpers = """#if defined(TARGET_APPLE) && defined(TARGET_ARM64) && defined(TARGET_IOS)

// RAL_JIT_ARENA_HELPERS
static const size_t RalArenaPageSize = 0x4000;

struct RalArenaMapper
{
    uint8_t* rxBase;
    uint8_t* rwBase;
    size_t capacity;
};

#define RAL_ARENA_LOG(...) do { fprintf(stderr, "[ral-coreclr-arena] " __VA_ARGS__); } while (0)

static bool RalParseHexPointer(const char* text, uintptr_t* value)
{
    if (text == NULL || text[0] == '\\0')
        return false;
    errno = 0;
    char* end = NULL;
    unsigned long long parsed = strtoull(text, &end, 16);
    if (errno != 0 || end == text || end == NULL || *end != '\\0' ||
        parsed > (unsigned long long)(uintptr_t)-1)
        return false;
    *value = (uintptr_t)parsed;
    return true;
}

static bool RalValidateArenaRegion(uint8_t* base, size_t size, bool requireExecute)
{
    // StikDebug blesses pages individually, so the kernel can report the
    // granted arena as many 16 KiB VM regions rather than one 128 MiB region.
    for (size_t offset = 0; offset < size; offset += RalArenaPageSize)
    {
        uint8_t* page = base + offset;
        vm_address_t address = (vm_address_t)(uintptr_t)page;
        vm_size_t regionSize = 0;
        vm_region_basic_info_data_64_t info;
        mach_msg_type_number_t count = VM_REGION_BASIC_INFO_COUNT_64;
        mach_port_t object = MACH_PORT_NULL;
        kern_return_t kr = vm_region_64(mach_task_self(), &address, &regionSize,
            VM_REGION_BASIC_INFO_64, (vm_region_info_t)&info, &count, &object);
        if (object != MACH_PORT_NULL)
            mach_port_deallocate(mach_task_self(), object);
        vm_prot_t required = VM_PROT_READ | (requireExecute ? VM_PROT_EXECUTE : VM_PROT_WRITE);
        if (kr != KERN_SUCCESS || (address & (RalArenaPageSize - 1)) != 0 ||
            address > (vm_address_t)(uintptr_t)page || regionSize < RalArenaPageSize ||
            (uint64_t)address + regionSize < (uint64_t)(uintptr_t)page + RalArenaPageSize ||
            (info.protection & required) != required ||
            (!requireExecute && (info.protection & VM_PROT_EXECUTE) != 0))
        {
            RAL_ARENA_LOG("page %p validation failed: kr=%d region=%llx+%llu prot=%x\\n",
                page, (int)kr, (unsigned long long)address, (unsigned long long)regionSize,
                kr == KERN_SUCCESS ? (unsigned)info.protection : 0u);
            return false;
        }
    }
    return true;
}

static bool RalAdoptHostArena(void** pHandle, size_t* pMaxExecutableCodeSize, RalArenaMapper* mapper)
{
    const char* rxText = getenv("RAL_JIT_RX");
    const char* rwText = getenv("RAL_JIT_RW");
    const char* sizeText = getenv("RAL_JIT_SIZE");
    if (rxText == NULL || rwText == NULL || sizeText == NULL)
    {
        RAL_ARENA_LOG("RAL_JIT_RX/RW/SIZE are absent\\n");
        return false;
    }

    uintptr_t rx = 0;
    uintptr_t rw = 0;
    uintptr_t capacity = 0;
    if (!RalParseHexPointer(rxText, &rx) || !RalParseHexPointer(rwText, &rw) ||
        !RalParseHexPointer(sizeText, &capacity))
    {
        RAL_ARENA_LOG("RAL_JIT_RX/RW/SIZE are not valid hexadecimal values\\n");
        return false;
    }
    if (rx == 0 || rw == 0 || rx == rw || (rx & (RalArenaPageSize - 1)) != 0 ||
        (rw & (RalArenaPageSize - 1)) != 0 || capacity < RalArenaPageSize ||
        (capacity & (RalArenaPageSize - 1)) != 0)
    {
        RAL_ARENA_LOG("RAL_JIT_RX/RW/SIZE have invalid alignment or bounds\\n");
        return false;
    }
    if (capacity > SIZE_MAX - rx || capacity > SIZE_MAX - rw)
    {
        RAL_ARENA_LOG("RAL_JIT_SIZE overflows the arena range\\n");
        return false;
    }
    if (!RalValidateArenaRegion((uint8_t*)rx, capacity, true) ||
        !RalValidateArenaRegion((uint8_t*)rw, capacity, false))
    {
        RAL_ARENA_LOG("RAL_JIT_RX/RW do not describe a live RX/RW pair\\n");
        return false;
    }

    mapper->rxBase = (uint8_t*)rx;
    mapper->rwBase = (uint8_t*)rw;
    mapper->capacity = capacity;
    *pHandle = mapper;
    *pMaxExecutableCodeSize = capacity;
    RAL_ARENA_LOG("adopted host arena rx=%p rw=%p size=%zu\\n", mapper->rxBase, mapper->rwBase, capacity);
    return true;
}

#endif // TARGET_APPLE && TARGET_ARM64 && TARGET_IOS

"""
    anchor = "#endif // TARGET_APPLE\n\nbool VMToOSInterface::CreateDoubleMemoryMapper"
    if anchor not in mapping:
        raise SystemExit("Unexpected doublemapping insertion point")
    mapping_path.write_text(mapping.replace(anchor, "#endif // TARGET_APPLE\n\n" + helpers + "bool VMToOSInterface::CreateDoubleMemoryMapper"), encoding="utf-8", newline="")

if "RAL_JIT_ARENA_BACKEND" not in mapping_path.read_text(encoding="utf-8"):
    edit(mapping_relative,
         """#else // !TARGET_APPLE

    *pMaxExecutableCodeSize = SIZE_MAX;
    *pHandle = NULL;
#endif // !TARGET_APPLE
""",
         """#else // !TARGET_APPLE

#if defined(TARGET_IOS)
    void* arenaHandle = NULL;
    size_t arenaSize = 0;
    RalArenaMapper* mapper = (RalArenaMapper*)calloc(1, sizeof(RalArenaMapper));
    if (mapper == NULL || !RalAdoptHostArena(&arenaHandle, &arenaSize, mapper))
    {
        free(mapper);
        return false;
    }
    *pHandle = arenaHandle;
    *pMaxExecutableCodeSize = arenaSize;
#else
    *pMaxExecutableCodeSize = SIZE_MAX;
    *pHandle = NULL;
#endif
#endif // !TARGET_APPLE
""")
    edit(mapping_relative,
         """void VMToOSInterface::DestroyDoubleMemoryMapper(void *mapperHandle)
{
#ifndef TARGET_APPLE
    close((int)(size_t)mapperHandle);
#endif
}""",
         """void VMToOSInterface::DestroyDoubleMemoryMapper(void *mapperHandle)
{
#ifndef TARGET_APPLE
    close((int)(size_t)mapperHandle);
#elif defined(TARGET_IOS)
    free(mapperHandle);
#endif
}""")

    replace_function(
        mapping_relative,
        "void* VMToOSInterface::ReserveDoubleMappedMemory(void *mapperHandle, size_t offset, size_t size, const void *rangeStart, const void* rangeEnd)",
        "void *VMToOSInterface::CommitDoubleMappedMemory(void* pStart, size_t size, bool isExecutable)",
        """#if defined(TARGET_APPLE) && defined(TARGET_ARM64) && defined(TARGET_IOS)
// RAL_JIT_ARENA_BACKEND: reservation is pointer arithmetic in the granted RX view.
void* VMToOSInterface::ReserveDoubleMappedMemory(void *mapperHandle, size_t offset, size_t size, const void *rangeStart, const void* rangeEnd)
{
    (void)rangeStart;
    (void)rangeEnd;
    RalArenaMapper* mapper = (RalArenaMapper*)mapperHandle;
    if (mapper == NULL || offset > mapper->capacity || size > mapper->capacity - offset)
    {
        RAL_ARENA_LOG("reservation exceeds the host arena bounds\\n");
        return NULL;
    }

    uint8_t* reserved = mapper->rxBase + offset;
    if ((rangeStart != NULL || rangeEnd != NULL) &&
        (reserved < (const uint8_t*)rangeStart || (reserved + size) > (const uint8_t*)rangeEnd))
    {
        RAL_ARENA_LOG("granting range-restricted request inside the single JIT arena\\n");
    }
    if (mprotect(reserved, size, PROT_NONE) == -1)
    {
        RAL_ARENA_LOG("reserving %p (%zu bytes) failed: errno=%d\\n", reserved, size, errno);
        return NULL;
    }
    return reserved;
}
#else
void* VMToOSInterface::ReserveDoubleMappedMemory(void *mapperHandle, size_t offset, size_t size, const void *rangeStart, const void* rangeEnd)
{
    int fd = (int)(size_t)mapperHandle;
    bool isUnlimitedRange = (rangeStart == NULL) && (rangeEnd == NULL);
    if (isUnlimitedRange)
    {
        rangeEnd = (void*)SIZE_MAX;
    }

    void* result = PAL_VirtualReserveFromExecutableMemoryAllocatorWithinRange(rangeStart, rangeEnd, size, 0);
#ifndef TARGET_APPLE
    int mmapFlags = MAP_SHARED;
#ifdef TARGET_HAIKU
    mmapFlags |= MAP_NORESERVE;
#endif
    if (result != NULL)
    {
        result = mmap(result, size, PROT_NONE, mmapFlags | MAP_FIXED, fd, offset);
        if (result == MAP_FAILED)
        {
            assert(false);
            result = NULL;
        }
    }
#endif
    if ((result != NULL) || !isUnlimitedRange)
    {
        return result;
    }

#ifndef TARGET_APPLE
    result = mmap(NULL, size, PROT_NONE, mmapFlags, fd, offset);
#else
    int mmapFlags = MAP_ANON | MAP_PRIVATE;
    if (IsMapJitFlagNeeded())
    {
        mmapFlags |= MAP_JIT;
    }
    result = mmap(NULL, size, PROT_NONE, mmapFlags, -1, 0);
#endif
    if (result == MAP_FAILED)
    {
        assert(false);
        result = NULL;
    }
    return result;
}
#endif

""")

    replace_function(
        mapping_relative,
        "void *VMToOSInterface::CommitDoubleMappedMemory(void* pStart, size_t size, bool isExecutable)",
        "bool VMToOSInterface::ReleaseDoubleMappedMemory(void *mapperHandle, void* pStart, size_t offset, size_t size)",
        """#if defined(TARGET_APPLE) && defined(TARGET_ARM64) && defined(TARGET_IOS)
// RAL_JIT_ARENA_BACKEND: flip protection in the granted execution view.
void *VMToOSInterface::CommitDoubleMappedMemory(void* pStart, size_t size, bool isExecutable)
{
    if (mprotect(pStart, size, isExecutable ? (PROT_READ | PROT_EXEC) : (PROT_READ | PROT_WRITE)) == -1)
    {
        RAL_ARENA_LOG("commit %p (%zu bytes, %s) failed: errno=%d\\n",
            pStart, size, isExecutable ? "rx" : "rw", errno);
        return NULL;
    }
    return pStart;
}
#else
void *VMToOSInterface::CommitDoubleMappedMemory(void* pStart, size_t size, bool isExecutable)
{
    if (mprotect(pStart, size, isExecutable ? (PROT_READ | PROT_EXEC) : (PROT_READ | PROT_WRITE)) == -1)
    {
        return NULL;
    }
    return pStart;
}
#endif

""")

    replace_function(
        mapping_relative,
        "bool VMToOSInterface::ReleaseDoubleMappedMemory(void *mapperHandle, void* pStart, size_t offset, size_t size)",
        "void* VMToOSInterface::GetRWMapping(void *mapperHandle, void* pStart, size_t offset, size_t size)",
        """#if defined(TARGET_APPLE) && defined(TARGET_ARM64) && defined(TARGET_IOS)
// RAL_JIT_ARENA_BACKEND: offsets return to the arena free list; never unmap.
bool VMToOSInterface::ReleaseDoubleMappedMemory(void *mapperHandle, void* pStart, size_t offset, size_t size)
{
    (void)mapperHandle;
    (void)pStart;
    (void)offset;
    (void)size;
    return true;
}
#else
bool VMToOSInterface::ReleaseDoubleMappedMemory(void *mapperHandle, void* pStart, size_t offset, size_t size)
{
#ifndef TARGET_APPLE
    int fd = (int)(size_t)mapperHandle;
    if (mmap(pStart, size, PROT_READ | PROT_WRITE, MAP_SHARED | MAP_FIXED, fd, offset) == MAP_FAILED)
    {
        return false;
    }
    memset(pStart, 0, size);
#endif
    return munmap(pStart, size) != -1;
}
#endif

""")

    replace_function(
        mapping_relative,
        "void* VMToOSInterface::GetRWMapping(void *mapperHandle, void* pStart, size_t offset, size_t size)",
        "bool VMToOSInterface::ReleaseRWMapping(void* pStart, size_t size)",
        """#if defined(TARGET_APPLE) && defined(TARGET_ARM64) && defined(TARGET_IOS)
// RAL_JIT_ARENA_BACKEND: short-lived alias of the same granted physical pages.
void* VMToOSInterface::GetRWMapping(void *mapperHandle, void* pStart, size_t offset, size_t size)
{
    RalArenaMapper* mapper = (RalArenaMapper*)mapperHandle;
    if (mapper == NULL || pStart < mapper->rxBase ||
        (uint8_t*)pStart != mapper->rxBase + offset ||
        offset > mapper->capacity || size > mapper->capacity - offset)
    {
        RAL_ARENA_LOG("invalid RW alias request pStart=%p offset=%zu size=%zu\\n", pStart, offset, size);
        return NULL;
    }

    vm_address_t alias = 0;
    vm_prot_t currentProtection = VM_PROT_NONE;
    vm_prot_t maxProtection = VM_PROT_NONE;
    kern_return_t kr = vm_remap(mach_task_self(), &alias, size, 0, VM_FLAGS_ANYWHERE,
        mach_task_self(), (vm_address_t)(uintptr_t)pStart, FALSE,
        &currentProtection, &maxProtection, VM_INHERIT_NONE);
    if (kr != KERN_SUCCESS)
    {
        RAL_ARENA_LOG("RW vm_remap failed: kr=%d (0x%x)\\n", (int)kr, (unsigned)kr);
        return NULL;
    }
    if (mprotect((void*)(uintptr_t)alias, size, PROT_READ | PROT_WRITE) == -1)
    {
        RAL_ARENA_LOG("RW alias mprotect failed: errno=%d\\n", errno);
        vm_deallocate(mach_task_self(), alias, size);
        return NULL;
    }
    return (void*)(uintptr_t)alias;
}
#else // TARGET_APPLE
#ifdef TARGET_AMD64
    vm_address_t startRW;
    vm_prot_t curProtection, maxProtection;
    kern_return_t kr = vm_remap(mach_task_self(), &startRW, size, 0, VM_FLAGS_ANYWHERE | VM_FLAGS_RANDOM_ADDR,
                                mach_task_self(), (vm_address_t)pStart, FALSE, &curProtection, &maxProtection, VM_INHERIT_NONE);
    if (kr != KERN_SUCCESS)
    {
        return NULL;
    }

    int st = mprotect((void*)startRW, size, PROT_READ | PROT_WRITE);
    if (st == -1)
    {
        munmap((void*)startRW, size);
        return NULL;
    }
    return (void*)startRW;
#else
    assert(false);
    return NULL;
#endif
#endif

""")

print("Applied RAL one-shot JIT arena backend to pinned CoreCLR 10.0.14")

# Keep the validated iOS GC segment adaptation.
gc_path = root / "src/coreclr/gc/gc.cpp"
gc_path.write_text(gc_path.read_text(encoding="utf-8").replace(
    "if (!use_large_pages_p && seg_size > (128 * 1024 * 1024))\n        seg_size = 128 * 1024 * 1024;",
    "if (!use_large_pages_p && seg_size > (256 * 1024 * 1024))\n        seg_size = 256 * 1024 * 1024;"), encoding="utf-8", newline="")
edit("src/coreclr/gc/gc.cpp",
     "size_t gc_heap::adjust_segment_size_hard_limit_va (size_t seg_size)\n{",
     "size_t gc_heap::adjust_segment_size_hard_limit_va (size_t seg_size)\n{\n#ifdef HOST_IOS\n    if (!use_large_pages_p && seg_size > (256 * 1024 * 1024))\n        seg_size = 256 * 1024 * 1024;\n#endif")
