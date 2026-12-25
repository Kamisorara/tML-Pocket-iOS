# Debugger-attached gameplay investigation

The physical iPhone 13 session 296b0bdb-19c3-4feb-a22b-f91f5f1b1d14
reports Automatic, Terraria 1.4.4.9, Mono interpreter, JITless. JIT availability
means the backend is packaged; it does not mean this game is running CoreCLR.
The user reports both periodic freezes and a sustained frame-rate reduction.

PocketLauncherViewController retained its three-second main-run-loop Publish
timer while SDL pumps that run loop. Each Publish called CoreClrCanStart, which
maps a fresh executable page and reaches the debugger breakpoint. It also reads
launcher state/mods and serializes the hidden UI. This creates avoidable stops
and hidden work during gameplay.

The fix suppresses Publish only around the synchronous GameRuntime.Run call,
with a finally block restoring publication even after failure. Loading/preparation
updates and JIT authorization in the visible launcher continue to work. This
covers both runtime routes without changing the frozen Legacy binaries.

The repeated probe is a plausible cause of periodic stalls. Sustained frame-rate
loss has not yet been isolated or measured. Physical comparison after the patch
is required; attachment success alone is not gameplay validation.

Physical candidate installed on Dec 14. PID 15020 attached and passed
RAL_COMPANION_PROBE_OK, then terminated with signal 9 before a new game journal
was created. No corresponding new IPS report was listed at inspection time;
termination cause remains unknown. Reopened without debugger for baseline
measurement. Awaiting manual loading of the same player/world.

User reports approximately 5 FPS on patched build. Session
1df62823-c343-4df0-87b3-325286b082ed confirms Automatic/Mono interpreter,
world entered at 07:32:39 UTC. A separately launched translocated older
Preview Dev JIT-1 helper is attached to PID 15045; this is not an unattached
baseline. Instruments sampling attempts failed: Time Profiler rejects iOS,
CPU Profiler requires unavailable hardware counters, Activity Monitor service
is unavailable, targeted process enumeration did not find the process.
No usable CPU sample was captured. Awaiting Save & exit to restart without
that helper and obtain a controlled same-build comparison.

Controlled unattached process PID 15081 reproduces sustained low FPS:
RAL frame submission logger reports 7.1/sec at 07:45:29 UTC. Metal HUD
reports approximately 2–3 ms GPU durations against 130–170 ms frames.
The selected game in this run is 2026.10.3.1, whereas the prior attached
session was 2026.3.3.0. This rules out debugger attachment as necessary
for the slowdown but is not a controlled version-to-version comparison.

Added opt-in coarse FramePerformance timers around modern Main.DoUpdate,
Main.DoDraw, Lighting.LightTiles, LightMap.Blur and TileDrawing.Draw.
Reports aggregate inclusive averages/maxima once per section per five seconds
only when RAL_MEASURE_FRAMES=1. No per-method compiler tracing. Method markers
make preparation idempotent. Modern-only guard excludes frozen Legacy assembly.
Tests execute both branch/return paths, verify idempotency and Legacy exclusion,
and rewrite the actual copied installed 2026.10.3.1 game assembly successfully.
Physical section measurements are still pending installation and world reload.

Correction after physical test: engine assemblies are excluded from the generic
GameLoadContext dependency preparation path. The first diagnostic package
therefore produced no section timings. Moved timing injection into
PrepareIlHooks engine preparation and raised PocketIlRuntime schema to 9 so
cached engines migrate. A timing-patched immutable engine overlay has been
staged on the device; activating its manifest is deferred until Save & exit.
The existing installed ManagedILHooks contains FramePerformance and
FrameTimedAttribute. No original game file has been changed.

Corrected timing overlay produced physical gameplay measurements. Across
285 captured section summaries, median section-average update was 19.85 ms,
draw 48.64 ms, lighting 11.28 ms, light blur 5.50 ms and tiles 20.87 ms.
Sections are inclusive and have independent reporting windows; do not sum
these medians. CPU update already exceeds the 16.67 ms budget in many samples.
Low Power Mode was disabled by the user without improvement.

A modern CoreCLR candidate removes the Legacy-only launcher/host restriction
for prepared tML installations, loads verified modern overlays through
PreloadGameDependencies/LoadSessionAssembly/ConfigureGameResolver, and exposes
explicit JIT selection when the backend is packaged. Automatic retains its
existing JITless behavior. The established Legacy load and three compatibility
repairs stay conditional on Legacy. Host and ios-arm64 compilation, loader
identity/resolver regressions, and managed hook regressions pass. Modern
physical JIT startup/gameplay/performance validation is still required.

Modern JIT candidate installed on iPhone 13, PID 15280. Matching companion
attached and passed authorization (RAL_COMPANION_PROBE_OK). Selected Runtime=JIT
for the active tModLoader installation, preserving other input settings and
backing up the previous profile. Waiting for manual game launch/world load;
no modern CoreCLR startup or gameplay success is claimed yet.

Physical modern JIT startup initially returned -2 before CoreCLR initialization:
dlOpen rejected unsigned Frameworks/CoreCLR/libcoreclr.dylib. Outer app deep
verification had not validated loose dylibs as executable code. Packaging now
signs every Mach-O leaf before framework/app signing and verifies each image
explicitly. Repacked IPA verified eight native images, including all six
CoreCLR native dylibs with CDHash and the app team identifier. Reinstalled
without touching saves/mods and reattached debugger to PID 15893. Awaiting
actual CoreCLR initialization and modern game launch validation.


2026-12-14 physical startup investigation isolated a second failure after signing:
WKS::GCHeap::Initialize returned E_OUTOFMEMORY (0x8007000e). LLDB recorded
failed VirtualReserve requests of 0x140000000 (5 GiB), then 0x80000000 (2 GiB).
The non-region GC rounds the global hard limit into SOH/LOH/POH segment sizes;
this exceeds available contiguous iOS virtual address space before gameplay.
A temporary device-only proof with per-heap hard limits (256/512/128 MiB)
reserved 896 MiB and returned S_OK from both GCHeap::Initialize and
coreclr_initialize. These heap partitions are diagnostic, not shipping defaults.
The native patch instead caps iOS non-large-page hard-limit segment sizes at
128 MiB, allowing multiple segments under the existing global physical budget.
Native rebuild and physical validation of that patch remain pending.

That successful initialization exposed a separate modern dependency failure:
AssemblyRedirects requested Steamworks.NET, but GameLoadContext applied the
Legacy AMD64 PE32+ adaptation to a modern assembly. The adapter now runs only
when the selected engine is tModLoader.Legacy.exe; modern assemblies retain
normal verified session loading. No engine binary or installed save was altered.

The native runtime rebuilt successfully with the iOS segment cap. The CoreCLR
host build (0 warnings/errors), normal loader regressions, and CoreCLR-specific
modern Steamworks / Legacy validation regression all passed. ios-arm64 build
completed with 235 warnings, 0 errors. Development package
TMLPocket-0.1.27-48-jit-gc-reservations.ipa is 70,510,283 bytes; all eight native
images signed/verified and download-only frozen-baseline verification passed.
Installed preserving data. First launch raced installation (LaunchServicesDataMismatch);
retry attached to PID 16869 in the newly installed bundle. This retry has not
yet emitted the JIT probe or created a game session, so native segment-cap
startup and gameplay remain unverified. No per-object-heap environment overrides
or optional startup diagnostic breakpoints are enabled in this retry.

The segment-cap device retry subsequently reached the JIT probe and actual
CoreCLR initialization returned S_OK without per-heap overrides (session
234ecfba-d3bd-44ad-9c54-1474ddf78f28). Steamworks now loaded successfully.
Startup then failed at SoundID.CreateTrackable with InvalidProgramException:
modern generated On dispatchers passed an inaccessible struct directly to
an erased ValueType argument. Existing original trampolines also omitted the
inverse unbox. Modern overlay preparation now repairs these exact inline
argument conversions, preserving fallback and hook chains, with schema 10
only for modern installations (Legacy stays schema 9 and is excluded).
A CoreCLR execution regression verifies original fallback, boxed hook dispatch,
unboxed original trampoline, idempotence and Legacy exclusion. Inspection of
the actual modern engine repairs 78 conversions, including both SoundID
SoundStyleDefaults overloads. Full managed IL-hook regression passes. iOS build
succeeded, 235 warnings and 0 errors; physical startup retry remains pending.

User crash export 6e347881-dbc9-4e04-9ebb-de0b323b8be1 confirms startup
passed erased-hook validation and reached font loading. AssetLoadException
for Fonts/Death_Text omitted the rejection reason. The file exists on device:
10,631,254 compressed bytes, XNB decompressed length 124,333,653 bytes.
A bounded failure-only host diagnostic now prints content-source rejections
into native-captured game logs (and therefore exported crash logs). Session
37d30a76-65d4-4969-9335-aeed01e789ea reveals OutOfMemoryException in FNA
ContentManager.GetContentReaderFromXnb, not a missing file or iOS jetsam kill.
The initial 128 MiB SOH / 256 MiB LOH segment layout is being retested with
256 MiB SOH / 512 MiB LOH segments, leaving the global 896 MiB committed heap
budget unchanged. The pinned Legacy runtime is untouched. Physical validation
of the enlarged modern CoreCLR segment layout is pending.

The 256 MiB base / 512 MiB LOH segment candidate initialized CoreCLR and
passed the font allocation point (session ec3de2f8-b6c6-46b6-9706-0727a1bcef63).
User confirmed the tModLoader main menu at 12:49 EST, with lag remaining.
Process footprint during loading was ~723 MiB, headroom ~1374 MiB. Main-menu
reachability is confirmed; full world/mod stability and FPS remain unverified.

Physical larger-segment package is 70,035,608 bytes, eight native signatures
verified, download-only frozen XR baseline passed. User confirms main menu
but laggy. Stable menu samples: footprint ~719-738 MiB, headroom ~1359-1378 MiB,
no additional gen2 collections in that window (31). xctrace could enumerate
the device but failed to locate the PID/name for profiling; CoreDevice still
reports PID 16927 alive. Coarse engine timing requires a fresh process with
RAL_MEASURE_FRAMES=1; awaiting confirmation the user has not entered a world.

Coarse-timing run revealed a missing hosted CoreCLR Console sink: native logs
arrived but ordinary Console.WriteLine and CPU lines did not. The game host now
installs bounded, synchronized NativeConsoleWriter output/error sinks, restores
the originals on return, and forwards into the existing nonblocking native
capture. Tests cover chunks/CRLF/flush, long-line bounds and concurrent lines;
host builds without warnings/errors. Signed package is 70,036,122 bytes and
passes eight-image signature verification and frozen baseline validation.
Physical session 0260526b-f0f0-4e2a-92ca-2bd1122515a8 confirms managed tML logs
and engine frame summaries now appear in exported game-process.log.
Startup/mod loading had large spikes (draw ~2981ms, update ~1983ms). Once
settled at 12:57 EST, five-second windows show ~300 updates/draws (60 FPS),
update average ~0.65-1.17ms, draw ~0.52-1.02ms. This establishes stable menu
performance only; awaiting user loading the same world for CPU section timings.

User reported all menu interactions laggy. Uninterrupted frame capture BEFORE
sampling confirms update max 4290.05ms (13:02:53 EST), draw max 5076.57ms
(13:02:58 EST), then return to ~300 calls per 5sec. GC gen2 count stayed 35,
footprint ~710-722 MiB, headroom ~1375-1387 MiB. Thus idle-menu 60 FPS does not
establish responsiveness, and the captured interaction stalls are not full GC.

Reattached existing PID 16938 without restarting it for bounded native samples.
Temporary helper supports sample/detach, outside shipping companion source.
First sample at 13:05:44 showed Mono NSTimer callback / SystemNative_Open on
main thread. Samples 13:06:20-23 show CAMetalLayer nextDrawable / SDL GPU swap
wait; 13:06:25-31 show CoreCLR SystemNative_LStat/Open and managed frames (not
symbolized). No JIT compiler frames were observed in these samples; this is
insufficient to attribute stalls to compilation. Sampling pauses must be
excluded from timing conclusions. Source inspection shows file IPC polling
from the 60Hz GameControls timer and game-side UI state exports; a specific
blocking managed function is not yet established. No speculative timing or
transport behavior change has been applied from these samples.

2026-12-14 interaction investigation: a fresh process with explicit CoreDevice
launch variables produced a perf map for PID 17307. Named snapshots identify
PocketSourceTouchView.refresh -> Foundation.Data.write(.atomic)/rename on the
UIKit thread, and MobileTouchInput.ReadConnection -> File.GetLastWriteTime/
SystemNative_LStat from SourceHideCursor/DrawThickCursor/DrawMenu. The bounded
dependency-lookup observer produced no implicated slow lookup, so it was removed
and no dependency-index/cache behavior was changed.

Transport correction: all recurring source-view file I/O uses a serial worker;
poll requests coalesce, decoded layouts are reused when data is unchanged,
heartbeats renew at 250ms under the existing 2s peer expiry, ordered packets are
bounded with reserved edge capacity, and intermediate moves coalesce without
reordering global sequence numbers or dropping press/release/cancel edges.
The adapter caches Live queries for at most one frame, forces a fresh read at
BeginFrame, and invalidates immediately on root/session changes. A worker cache
bridges older delete+move publication gaps only while the previous snapshot is
unexpired and the current session independently validates. Close/revoke cannot
remove a newer connection's lease. Native view behavior/layout and upstream
Android drawing/interaction sources remain unchanged.

Swift worker and actual legacy FNA touch-connector regressions pass: background
callbacks, snapshots/session/expiry, two-finger edges and coalesced movement,
publication gaps, heartbeat write throttling and ownership-safe shutdown.
Bridge packages rebuilt for 0.11.8.11, 2022.9.48.2 and 2026.3.3.0 (the modern
adaptation template). Frozen XR engine/helper/FNA and streaming unchanged.
First installed development package background-touch-transport is 70,048,535
bytes, eight native signatures verified, frozen baseline verifier passed.
Final race-safe native build passes. The user retested the first physical
transport package and reported the same lag. This change is therefore not a
complete performance fix. The capture still shows a 3,839 ms update and a
5,972 ms draw. JIT authorization counters increased by only 0.225 seconds
across that interaction window.

An opt-in bounded native sampler (`RAL_PROFILE_MAIN=1`) is being used to
identify the remaining blocker. It records at most 6,000 frame-pointer samples
over 120 seconds, resumes the sampled thread before file I/O, and reports
suspension duration per sample. It is disabled in ordinary launches and does
not re-enable compiler tracing or high-volume log-pipe output. No remaining
root cause or physical performance improvement is claimed yet.


### Bounded capture: cold menu compilation (physical iPhone, Dec 14)

The 120-second native capture (PID 17362) includes the Single Player transition:
4,283 ms in update and 5,966 ms in draw. In the 8–22 second window, 44 of 78
main-thread samples include MethodDesc::JitCompileCode/PrepareILBasedCode;
29 include CILJit::compileMethod and the optimizing compiler phases. Ordinary
idle samples are mostly swapchain/vsync or frame pacing and must not be
interpreted as the freeze. Suspension overhead in the freeze window totals
16.1 ms (maximum 1.07 ms), not seconds. The user also observed music stopping
and staleSnapshot: the game cannot publish its UI state while compiling.

Candidate correction: use TieredCompilation + QuickJit + QuickJitForLoops,
with call counting and on-stack replacement enabled, TieredPGO disabled.
This restores quick first-use methods and actual hot-method promotion rather
than retaining unoptimized loops indefinitely. It changes only CoreCLR host
configuration, not game IL, Android menus, mod hooks or frozen legacy Mono.
Physical verification, memory behavior and interaction retest remain required.

Candidate quick-tiered package: 70,049,698 bytes, eight native signatures
verified, frozen XR baseline verification passed. Managed hook regressions
pass with the same tiering configuration, including unprepared targets,
constructors, closed generics, removal/restoration and legacy warning fallback.
The bounded sampler is not enabled for the candidate interaction retest.


### World-generation font OOM (build 53 to 54, 2026-12-24)

Sessions 625ee31d and 06108b8f on the iPad16,8 (CoreCLR JIT, build 53) reached
"Creating world" and failed on the first progress-screen frame with
`TargetInvocationException -> OutOfMemoryException` in FNA
`ContentManager.GetContentReaderFromXnb`, reached from
`ModernVanillaTextures.ReadFontPage` through `Texture.GetTextureHandle` and
`GraphicsDevice.ApplySamplers`. The menu rendered because its font had already
materialized; the world-generation screen draws a larger font for the first time.
MetricKit shows EXC_BREAKPOINT/SIGTRAP, i.e. CoreCLR's managed fail-fast, not a
jetsam kill.

All five vanilla font XNBs are LZX-compressed (flags 0x80) and expand to 20-120
MiB each: Mouse_Text 20,692,565; Death_Text 124,333,653; Combat_Crit 38,811,262;
Combat_Text 20,844,158; Item_Stack 20,020,821 bytes. The helper returned a
deferred placeholder at startup, so each font page re-decompressed its whole XNB
on first draw. Death_Text needs a contiguous 118.6 MiB LOH allocation for the
decompressed stream plus 10.1 MiB for the compressed copy.

The allocation fails even though tML reports "RAM: 4.0 GB". Under
`DOTNET_GCHeapHardLimit` the non-region workstation GC never creates segments
beyond the initial ones (`gc_heap::get_segment` returns NULL while
`heap_hard_limit` is set), so the effective capacity is the initial segment
sizes, not the global limit. With the iOS caps in `patch-coreclr-ios-jit.py`
(256 MiB SOH, LOH = 2x SOH = 512 MiB, POH 512 MiB), the LOH must hold
world-generation tile chunks and temporaries plus the 118.6 MiB block; after one
full compacting GC it still did not fit. This matches the 2026-12-14 finding that
Death_Text only passed the allocation point with a 512 MiB LOH segment.

Fix in build 54: font pages are uploaded inside `TryRead` from the
already-decompressed stream of the initial load instead of being deferred. That
removes the second decompression and moves the large allocation to startup while
the LOH is empty. It mirrors the Android launcher, which does not defer fonts.
Non-font XnaAsset pages keep the deferred reopen path. The helper prints
`[ral-vanilla-textures] font page uploaded from live stream ...` with GC
live/committed/budget and logs heap state when a page decompression fails.
`PocketDiagnostics.Finish` copies the `ral-coreclr-memory.log` tail into the
session folder so a raw `Documents/Logs` export shows GC pressure.

Open: the 256/512 MiB segment caps remain the real managed-heap ceiling for world
generation and mods. If build 54 fails elsewhere in world generation, use the
exported `ral-coreclr-memory.log` (`managed_live_mib`, `gc_committed_mib`,
`gen2`) to size a larger iOS cap. A single 2 GiB reservation failed on this
device on 2026-12-14, so raise SOH and LOH together and validate on device.

### World-generation invalid wrapper (build 54 to 55, 2026-12-24)

Session `5cb50a5a-cf4c-450e-bdd8-f96773c3a01d` proved that build 54 removed the
font OOM: all font pages uploaded during content loading, including Combat_Crit;
`managed_live_mib` stayed near 409 and `gc_committed_mib` at 450. The arena
protocol also succeeded and CoreCLR adopted its 124 MiB core arena. Two
6400x1800 worlds then stopped at "Full Desert" with
`InvalidProgramException` in `DesertHive.PlaceClustersArea`.

This was generated-IL validation, not an arena allocation failure. The portable
target wrapper's fresh body lacked an explicit `MaxStackSize`; build 55 fixed
that and added an eight-parameter regression. The device run on build 55 still
stopped at the same call site. Local verification narrowed the failure further:
the generated wrapper and its original both pass CoreCLR `ilverify`, and a
desktop x64 CoreCLR JIT compiles both. Therefore this is not merely a stack
depth defect. Build 56 leaves `DesertHive.PlaceClustersArea` on its original
body, but another device session still reaches the same exception at
"Full Desert". Its arena protocol, RW alias and post-detach probes all pass.
This identifies the failure as the optimized iOS ARM64 CoreCLR compile of the
original body rather than arena acquisition. Build 57 marks that one method
`NoOptimization` and adds CoreCLR arena high-water/exhaustion logging; it
otherwise keeps tiered JIT and all other dispatch paths unchanged.
