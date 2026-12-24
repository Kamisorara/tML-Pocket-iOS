# tML Pocket iOS JIT arena migration plan

Date: 2026-12-24  
Repository: `Kamisorara/tML-Pocket-iOS`  
Checkout: `D:\Data\Code\reverse\Terraria_ios_port\tML-Pocket-iOS`  
Baseline branch: `main` at `bfe411d` ("Improve mobile controls and texture memory")

## Implementation status

- Branch: `jit-arena`.
- Phase 1/2 scaffolding is implemented on this branch.
- `scripts/stikdebug/tml-jit26.js` serves exactly one 128 MiB `_M...,rx`
  request, blesses every 16 KiB page, and answers the detach call.
- `Native/CoreClrJitArena.c` performs the live-debugger checks, native brk
  trampolines, RW alias, detach, 42/43 probe, and `RAL_*` handoff. The
  CoreCLR host hands the validated arena to the runtime through
  `RAL_JIT_RX/RW/SIZE`.
- Phase 3 replaces the CoreCLR 10.0.14 iOS allocator with an arena-backed
  double-mapping backend. The old code pool, LLDB breakpoint hook, and R2R
  image authorization are removed from the build path.
- CoreCLR consumes the host-granted RX view, reserves subranges with
  `PROT_NONE`, commits RX/RW ranges in place, writes through short-lived
  `vm_remap` RW aliases, and never unmaps successful arena pages.
- `System.Private.CoreLib` is staged as IL, `DOTNET_ReadyToRun=0`, and
  crossgen2 is no longer part of staging.
- Apple arm64 `FEATURE_MAP_THUNKS_FROM_IMAGE` remains disabled in pinned
  10.0.14; the patch verifies that invariant.
- CI/device validation for the Phase 3 runtime is still pending.
- The Preview workflow has a game-free mode for device acquisition/probe
  validation. Bundled IPAs still require the private `preview-base.ipa`
  draft-release input.

## Goal

Replace the current experimental LLDB/code-pool CoreCLR JIT authorization with a
RimWorld Port17-style one-shot JIT arena:

1. StikDebug attaches once.
2. The app raises `brk #0xf00d`.
3. A StikDebug JavaScript script allocates and blesses one executable RX arena.
4. The app creates an RW alias, probes execution, and detaches the debugger.
5. CoreCLR and MonoMod/Harmony allocate all later dynamic executable memory only
   from that arena.

Do not mix this migration with a .NET 10 to .NET 11 upgrade. The current pinned
mainline runtime is CoreCLR 10.0.14. Keep it pinned for this experiment.

## Current facts

- Default game path remains Mono/JITless. The current JIT path is optional.
- The active JIT runtime is built from pinned `dotnet/runtime` commit
  `6aa72daa24f66c01c3d7b6a32519e9d21396deec`, archived as 10.0.14.
- `scripts/build-coreclr-ios-jit.sh` builds `clr.runtime+clr.corelib` for
  `ios-arm64` with `FEATURE_INTERPRETER=0`.
- The current patch installs a 64 MiB executable pool and uses
  `ral_coreclr_code_ready` LLDB breakpoints to authorize RX allocations.
- The current Mac companion is still required by the active JIT design.
- `scripts/stage-coreclr-experiment.sh` currently converts
  `System.Private.CoreLib.dll` to R2R with crossgen2. That conflicts with a pure
  arena model because R2R executable sections exist outside the arena.
- `reference/pocket-launcher/docs/ios-poc.md` is an older .NET 11 PoC. It
  mentions StikDebug, but it is not the active mainline implementation.
- RimWorld Port17 uses a proven 128 MiB one-shot arena protocol with StikDebug,
  `brk #0xf00d`, per-page blessing, RW aliasing, detach, and an execution probe.

## Arena layout

Start with a single 128 MiB RX arena:

```text
0 .. 124 MiB    CoreCLR executable code arena
124 .. 128 MiB  MonoMod/Harmony executable slice
```

The 4 MiB top slice mirrors RimWorld's MonoMod reservation. It may be initially
unused by tModLoader, but reserve it from the beginning so later native-detour
support does not require a protocol change.

Host-to-runtime environment:

```text
RAL_JIT_RX
RAL_JIT_RW
RAL_JIT_SIZE
RAL_MONOMOD_RX
RAL_MONOMOD_RW
RAL_MONOMOD_SIZE
```

Keep 128 MiB as the first shipping profile. Add explicit 192/256 MiB profiles
only after measuring startup page-sweep time, CoreCLR heap headroom, Metal/native
memory, and iOS jetsam behavior.

## Implementation phases

### Phase 0: baseline and audit

Create `jit-arena` from `main`.

Keep the old LLDB path temporarily as an A/B fallback. Do not change the frozen
JITless baseline.

Audit executable-memory sources:

- CoreCLR `ExecutableAllocator` and double mapping.
- precode/stub/thunk allocation.
- R2R image executable sections.
- MonoMod, Harmony, tModLoader native detours.
- representative mods that use runtime detours.

Key decision: disable R2R CoreLib for the arena experiment.

Use IL `System.Private.CoreLib`, set `DOTNET_ReadyToRun=0`, and remove the
crossgen2 step from staging. All JIT-emitted executable code must come from the
arena. A later, separate experiment may investigate copying bounded R2R sections
into arena memory, but that must not enter the first implementation.

### Phase 1: StikDebug JavaScript

Add `scripts/stikdebug/tml-jit26.js`.

Protocol:

1. `get_pid()`, then `send_command("vAttach;<pid>")`.
2. Continue and parse stop replies.
3. Check whether `pc` points at `brk #0xf00d`.
4. Parse `x0`, `x1`, `x2`, `x16`, `thread`, and `pc`.
5. On `x16 == 1`:
   - require `x0 == NULL`;
   - allocate with `_M<x1>,rx`;
   - write one byte to every 16 KiB page so pages remain executable after
     detach;
   - return the arena address in `x0`;
   - set `pc = pc + 4`;
   - continue.
6. On `x16 == 0`:
   - detach with `D`;
   - end the script.
7. For non-brk stops, re-deliver the original signal with
   `vCont;S<signal>:<thread>`. CoreCLR and managed null dereferences rely on
   SIGSEGV/SIGBUS delivery; swallowing these signals causes hangs.

Package the script inside the IPA and expose it through Diagnostics or About for
sharing into StikDebug. Assign the script to `com.ral.tmlpocketios` in StikDebug.

### Phase 2: native one-shot acquisition

Add `Native/CoreClrJitArena.h` and `Native/CoreClrJitArena.c`, or equivalent
bounded modules. Refactor `Native/CoreClrHost.c` to call acquisition before
`coreclr_initialize`.

Acquisition flow:

1. Confirm a live debugger:
   - `csops(pid, CS_OPS_STATUS, ...)`;
   - require `CS_DEBUGGED`;
   - `sysctl(KERN_PROC_PID)` and require `P_TRACED`.
2. Wait up to 120 seconds, logging progress.
3. Immediately recheck the live debugger before raising `brk #0xf00d`.
4. Use naked trampolines:
   - prepare: `x16=1`, `x0=NULL`, `x1=capacity`, `brk #0xf00d`, `ret`;
   - detach: `x16=0`, `brk #0xf00d`, `ret`.
5. On success, `vm_remap(..., copy=FALSE)` the granted RX arena into an RW alias.
6. `mprotect` the alias `PROT_READ | PROT_WRITE`; fall back to `vm_protect`.
7. Detach before any managed execution.
8. Execute the post-detach probe:
   - write `mov w0,#42; ret` through RW;
   - invalidate icache for RX/RW;
   - call through RX;
   - rewrite to `mov w0,#43; ret` and call again;
   - install SIGBUS/SIGSEGV/SIGILL handlers only after detach.
9. Inspect `vm_region` protections and alignment.
10. Split the top 4 MiB for MonoMod/Harmony.
11. Set the six arena environment variables.
12. Keep mappings alive until process exit. Never free or unmap a successful
    arena.

Change launcher text from "connect the Mac JIT helper" to StikDebug launch with
the bundled script. Update:

- `CoreClrRuntime.cs`;
- `ControlsViewController.cs`;
- native launcher strings if needed.

The requested runtime remains explicit. Do not silently fall back from JIT to
JITless.

### Phase 3: CoreCLR arena allocator

Refactor `scripts/patch-coreclr-ios-jit.py`.

Keep:

- iOS PAC/unwind fix;
- iOS GC segment cap;
- tiered JIT host configuration.

Remove or disable:

- `scripts/coreclr-ios-code-pool.inc`;
- `ral_coreclr_code_ready`;
- LLDB breakpoint authorization;
- R2R executable-section authorization;
- Mac companion as a required runtime dependency.

Implement the CoreCLR backend in `minipal/Unix/doublemapping.cpp`:

1. `CreateDoubleMemoryMapper` reads `RAL_JIT_RX/RW/SIZE`, validates 16 KiB
   alignment and bounds, and fails closed on iOS if no arena exists.
2. `ReserveDoubleMappedMemory` returns `rxBase + offset` with bounds checks.
   Range-restricted requests may be granted with a warning while all JIT code
   lives inside one 128 MiB arena.
3. `CommitDoubleMappedMemory` flips executable ranges to `PROT_READ|PROT_EXEC`
   and non-executable ranges to `PROT_READ|PROT_WRITE`. Log every failure and
   return null instead of crashing silently.
4. `GetRWMapping` follows RimWorld's proven short-lived `vm_remap` RW alias
   design for the first implementation.
5. `ReleaseDoubleMappedMemory` is a no-op.
6. `DestroyDoubleMemoryMapper` does not release successful mappings.

Also audit and, if enabled in the pinned source, disable
`FEATURE_MAP_THUNKS_FROM_IMAGE` for Apple/iOS ARM64 so precode and thunk memory
uses the arena-backed allocator rather than image remapping.

Build/staging changes:

- remove crossgen2 from `scripts/stage-coreclr-experiment.sh`;
- copy IL `System.Private.CoreLib.dll`;
- set `DOTNET_ReadyToRun=0` in `Native/CoreClrHost.c`;
- account for arena physical memory when selecting `DOTNET_GCHeapHardLimit`;
- bump the CI CoreCLR cache key.

### Phase 4: MonoMod/Harmony arena

This phase is required for broad tModLoader mod compatibility, but only after a
no-mod world passes.

First audit:

- exact MonoMod/Harmony versions bundled with the selected tModLoader;
- `MonoMod.Core` `IMemoryAllocator` and native-detour paths;
- whether the current managed IL hook preparation already avoids native detours
  for the tested mods;
- whether mods use native detours outside the managed IL hook subset.

Then port RimWorld's concept without copying version constants blindly:

1. Add managed `RAL.JitArena.dll`.
2. Implement MonoMod's allocator interface against the top 4 MiB slice.
3. Return RX addresses for execution and expose RW alias memory for writes.
4. Patch MonoMod/Harmony executable allocation to use the arena allocator.
5. Route `PatchData` writes through the RW alias.
6. Invalidate icache after patching.
7. If JIT compiler vtable hooking is needed, copy the vtable into arena memory,
   patch the copied vtable, and swap the compiler object's vtable pointer.

RimWorld targets .NET 11.0.0; tML currently uses CoreCLR 10.0.14. Do not copy
`ICorJitInfo` vtable counts or offsets without proving them against this runtime.

### Phase 5: build, CI, packaging, documentation

Update:

- `scripts/build-coreclr-ios-jit.sh`;
- `scripts/patch-coreclr-ios-jit.py`;
- `scripts/stage-coreclr-experiment.sh`;
- `.github/workflows/preview-ipa.yml`;
- `scripts/package-preview-prerelease.py`;
- launcher UI and diagnostics.

Packaging requirements:

- include and hash the StikDebug JS script;
- sign every Mach-O leaf before app/framework signing;
- preserve `get-task-allow=true`;
- preserve increased-memory entitlement for device testing;
- keep JITless behavior unchanged;
- clearly label the IPA as a JIT arena experimental build.

## Validation ladder

Do not skip stages.

1. StikDebug script-only test:
   - attach;
   - allocate;
   - bless every page;
   - create RW alias;
   - detach;
   - native probe returns 42 and then 43.
2. CoreCLR self-test:
   - launch with `--ral-coreclr-self-test`;
   - `coreclr_initialize` returns `S_OK`;
   - emitted-code proof is 42;
   - no `ral_coreclr_code_ready` call occurs.
3. JITless regression:
   - normal JITless launch remains unchanged.
4. tML JIT main menu:
   - no mods;
   - CoreCLR starts;
   - main menu is stable;
   - log arena usage.
5. No-mod world:
   - create world;
   - enter world;
   - move, jump, place blocks, mine;
   - save and exit.
6. Mod matrix:
   - PocketUIBridge only;
   - simple tML mod;
   - Harmony mod;
   - mod using MonoMod native detour.
7. Performance comparison:
   - JITless;
   - old LLDB JIT;
   - arena JIT;
   - cold startup;
   - world entry;
   - 60 seconds of combat;
   - peak memory;
   - Gen2 GC count.

## Acceptance criteria

The migration is successful only when, on a physical device:

- StikDebug attaches and detaches exactly once;
- gameplay continues without an attached debugger;
- CoreCLR initialization succeeds;
- self-test returns 42;
- tML main menu is stable;
- a no-mod world is playable and saves;
- common mods do not allocate executable memory outside the arena;
- failures produce explicit diagnostics instead of black screen or SIGTRAP.

## Risks

- tModLoader's MonoMod/Harmony versions differ from RimWorld's.
- 128 MiB may be insufficient for large mod packs; larger arenas increase page
  sweep time and memory pressure.
- Removing R2R increases cold-start cost.
- Debugger-blessed page `mprotect` behavior must be verified on real iOS.
- StikDebug must re-deliver CoreCLR fault signals or CoreCLR will hang.
- CoreCLR may allocate stub/precode memory outside the double-mapping path; the
  source audit must cover these paths before declaring success.

## Next task prompt

Use this prompt after context compression:

```text
Read docs/jit-arena.md first. Phase 1/2/3 are implemented on jit-arena: the
StikDebug one-shot arena is acquired by the native host and consumed by the
pinned CoreCLR 10.0.14 arena-backed double-mapping allocator. Do not upgrade
.NET or implement Phase 4 MonoMod/Harmony yet. Start with the latest GitHub
Actions game-free IPA, install it with StikDebug assigned to
com.ral.tmlpocketios and scripts/stikdebug/tml-jit26.js, launch the CoreCLR
self-test, and collect stderr/game logs. Validate these exact milestones:
arena acquisition, post-detach 42/43 probe, [ral-coreclr-arena] adoption,
coreclr_initialize S_OK, emitted-code proof 42, and stable return. Then test
the no-mod tML main menu. If allocation or protection fails, preserve the
first [ral-coreclr-arena] error and decide from logs before changing protocol.
```

