# Java & Kotlin Profiler

**Status:** Implemented (Phases 0–4 landed 2026-12-18 in commits `71fe7ac`, `e360914`, `1b8dc1e`, `d6a2a54`, `7a10386`). Reviewed against Passenger (`408f52ae8`, vendored copy pinned at `ebfb2ddc0514`), Wayfarer (`19c7528`), IntelliJ IDEA Ultimate, OpenIDEA, Eclipse MAT, JDK Mission Control, VisualVM, and async-profiler.

**Goal:** Add a built-in JVM profiler to Wayfarer Wanderer that feels like IntelliJ IDEA's daily workflow (offline `.jfr` and `.hprof` analysis, one-click Profile from toolbar and gutter, live attach, flame graph, call tree, method list, timeline, allocations, GC, JFR events, heap dominator/retention analysis, and MCP agent support), built on JDK Flight Recorder (JFR) and HPROF by default across Windows, macOS, and Linux, with zero commercial dependencies.

## Guiding Rules

- **Do not vendor `src/Passenger.Profiler/` in `vendor/passenger.json`.** `Passenger.Profiler.csproj` hard-depends on `Microsoft.Diagnostics.NETCore.Client`, `Microsoft.Diagnostics.Tracing.TraceEvent`, `Microsoft.Diagnostics.Runtime` (ClrMD), `Passenger.Inspector/FrameWire.cs`, and `.resx`/`.xlf` translations.
- **Hand-copy and stamp reusable Passenger files** into `src/WayfarerWanderer.Jvm/Profiling/` and `src/WayfarerWanderer.App/Shell/Profiling/` with `// From Passenger <sha> src/..., MIT (notices/Passenger/LICENSE): ...` so `python3 tools/import-passenger.py copies` tracks upstream fixes.
- **English literals, no `"Passenger"` in UI.** Replace Passenger's `Words`/`ShownWords`/`ProfilerWords`/`ProfilingWords` with English strings matching the rest of `Shell/`; keep `NoPassengerInUiTests` green.
- **Offline-first delivery.** Build measurement contracts, golden fixtures, and offline `.jfr`/`.hprof` analysis before wiring process ownership, Gradle/Maven/JUnit launch hooks, or debugger coordination.
- **Visual UI choices** (any new layout or chart design not already proven in Passenger's profiler) go to the user as side-by-side mockup PNGs before implementing.
- **Every action** is registered in `EditorActions` / `ActionRegistry`, placed in `MainMenuPlaces`, searchable in Find Action, and greyed with a concrete `WhyNot`.

---

## 1. Competitive Benchmark Summary

| Capability | IntelliJ IDEA Ultimate | OpenIDEA | Eclipse MAT / JMC / VisualVM | Wayfarer Target |
|---|---|---|---|---|
| **Default Engine (Win / macOS / Linux)** | async-profiler (incl. proprietary Win build) + JFR | async-profiler (Linux/macOS via `JAVA_TOOL_OPTIONS`) | JMC: JFR · VisualVM: JMX/JFR · MAT: HPROF | **JFR built-in everywhere** (JDK 11–25, incl. JEP 509/518 on JDK 25) + optional **async-profiler** on Linux/macOS (`.jfr` output) |
| **Offline Open (`.jfr` / `.hprof`)** | Drag-and-drop / Open Snapshot without a project | Snapshot open | Core workflow (MAT/JMC) | **P0 — Offline open of `.jfr` & `.hprof`** independent of an open or trusted workspace; never trims user-imported originals |
| **Flame Graph & Call Tree** | Search, highlight, Focus on Subtree, Reset, collapse library frames by default, recursion folding | Flame graph search, keyboard nav, zoom, Call Tree, Method List | JMC flame view | **P1 — Search/highlight, Focus Subtree, reversible library-frame collapse, recursion folding**, Method List with **Back Traces & Merged Callees** |
| **Allocations & GC** | Allocation flame graph + GC events | Python allocs documented; JVM CPU focus | JMC TLAB/GC views | **P1 — 64-bit byte weights** (not Passenger's 1 KB floor), GC correlation by `gcId` (`sumOfPauses` vs collector duration) |
| **Heap Analysis (`.hprof`)** | Biggest Objects (Dominator Tree), Merged Paths, Histogram, Source Jump | — | **MAT**: Dominator Tree, Merge Shortest Paths w/ weak/soft/phantom exclusions, Leak Suspects, Histogram fallback | **P1 — Retained dominator tree arrays** for browsable Biggest Objects, **weak/soft/phantom reference policy**, **histogram-only fallback** for oversized dumps |
| **Entry Points (Gutter & Tests)** | Gutter `Profile` on `main()` & JUnit tests; Attach to local JVM | Run config profiling | External attach | **P1 — Wire `Profile` into `RunMarkColumn`** (`main` + single-fork JUnit Surefire / Gradle Test) |
| **Timeline & Events** | Thread states, GC pauses, time-range filter, JFR Events browser | — | JMC Events tab | **P1 — Searchable thread picker** (remove Passenger's 8-thread cap), interval filter, GC pauses + **generic JFR Events tab** |
| **Live Charts & Thread Dumps** | Live CPU/Heap/GC/Threads charts + Thread Dumps (incl. virtual threads) | — | VisualVM core strength | **P2 — Live metrics charts & `jcmd Thread.print` dump** |

---

## 2. Passenger Import, Adapt & Drop Matrix

### Already Present in Wayfarer (`src/WayfarerWanderer.App/Shell/`)

- `AppActions`: `Profile`, `ShowProfiler`, `AttachProfiler`, `MemorySnapshot`, `ProfileHere`, `ProfileInTerminal` (`AppActions.cs:148-155`, `399-406`).
- `Icon.Profile` / `IconKeys.Profile` (`Shell/Theme/Icons.axaml:62`).
- Chart palette tokens across all themes: `TokenKeys.Graph_0`–`Graph_5`.
- Shell UI controls: `ColumnTitles`, `ToolTabs.Strip<T>`, `TreeRows<T>`, `TreeList`, `TreeKeys`, `ReusedRows`, `ListFilter`, `ListKeys`, `ListMenus`, `PaneSplit`, `EmptyState`, `ToolBars`, `ToolFlow`, `SearchBox`, `Numbers`, `Sizes`, `Durations`.
- Running console PID: `TerminalSession.ProcessId` (`vendor/passenger/src/Passenger.Terminal/TerminalSession.cs:157`).
- Tooling JDK 21 guarantee: `JdkEnvironment.cs:30`.
- Source-file helpers: `ClassFiles.SourceFile` (`WayfarerWanderer.Jvm/ClassFiles.cs:11`) and `ConsoleSourceRoots` (`EditorWindow.ConsoleLinks.cs:88`).

### Engine Files (`../passenger/src/Passenger.Profiler/` → `src/WayfarerWanderer.Jvm/Profiling/`)

| Passenger source | Verdict | Required adaptations |
|---|---|---|
| `Blocks.cs` | **Reuse** | Namespace + stamp; guard integer count limits. |
| `WordedFailures.cs` | **Adapt** | Carry over `ProfilerFailure` (referenced by heap memory guard and snapshot lifecycle) with plain English messages. |
| `HeapGraph.cs` | **Substantial adaptation** | Keep block construction (`Building`), address/ID sorting, BFS shortest paths, Lengauer–Tarjan `Dominators`, `Together`, `Steps`, and `Room`. Strip ClrMD (`Read`, `Reading`, `NothingDownloaded`). Replace CLR array offsets (`HeapGraph.cs:153-156`) with JVM field/element indexing; adapt `RootKind` to JVM roots (`StaticField`, `LocalVariable`, `JniGlobal`, `JniLocal`, `ThreadObject`, `MonitorUsed`, `StickyClass`, `NativeStack`, `Unknown`); **retain dominator parent/child arrays** (`HeapGraph.cs:789-908`) for browsable Dominator Tree; add weak/soft/phantom/finalizer reference filtering; expand `Room` memory budget for HPROF metadata tables. |
| `ObjectSet.cs` | **Reuse algorithms** | Keep `Outermost`, `RetainedTogether`, lazy `Listing`, `ObjectsHolding` (from `081b08451`), `ShortestPathsToRoots`, `KeyRetentionPaths`. Drop `Words`; adapt object ID formatting & holder labels to JVM fields/arrays. |
| `MemorySnapshot.cs` | **Substantial adaptation** | Drop `Words`, `Identity`, `Earlier`, `FollowLost`, single-run comparison lock, and CLR phases. Mark shallow/retained sizes as estimated when VM object layout is unknown. |
| `KeptSnapshots.cs` | **Adapt policy** | Replace fixed 3-graph retention with byte-budgeted eviction; drop object-identity tracking. |
| `SnapshotComparison.cs` | **Rewrite** | JVM does not emit per-object GC-move maps. Compare by class aggregate (`ObjectsDelta`, `BytesDelta`, `RetainedDelta`, older/newer counts & bytes) with an explicit class-loader matching policy and drill-down into either snapshot's `ObjectSet`. |
| `Snapshot.cs` | **Extract selectively** | Reuse `CallNode` aggregation, recursion-safe `HotSpot` counting, `FrameTable` and `StackComparer` (`Snapshot.cs:859-921`), and `Within()` interval slicing. **Replace** `SampleMs`/`Period()` uniform-interval timing, `Allocated` 1 KB floor (`Snapshot.cs:555` → 64-bit byte weights), `MethodCode`, `ThreadWords`, `ScriptFunction`, `ProfilePlace`, and CLR entry-point detection. Drop `TraceEvent`/`Etlx` reader, `UiFrames`, `GameProfile`, `AsyncRecord`. |
| `Snapshots.cs` | **Adapt** | Switch `*.nettrace` → `*.jfr`; drop `GameProfile.PathOf` cleanup; restrict trimming strictly to IDE-owned recordings under `ProjectState`. |
| `FrameName.cs` | **Rewrite** | CLR-specific parser (`..ctor`, `[__Canon]`). Derive JVM method identity and formatted display names directly from structured JFR/JVM metadata (`JvmMethodId` + `JvmProfiledNames`). |

### UI Files (`../passenger/src/Passenger.App/Profiling/` → `src/WayfarerWanderer.App/Shell/Profiling/`)

| Passenger source | Verdict | Required adaptations |
|---|---|---|
| `Labels.cs` | **Reuse** | Verbatim single-glyph-run trimmed text caching. |
| `FlameBars.cs` | **Reuse** | Iterative icicle layout; adapt weight types to `long` and guard zero totals. |
| `FlameGraph.cs` | **Adapt + extend** | Drop `Words`/`UiLanguage.Changed`; colour by Java/Kotlin package + library-vs-app distinction; show sample count/share or metric-appropriate units (not hardcoded ms); add search/highlight, Focus Subtree, and reversible library-frame collapse. |
| `Timeline.cs` | **Substantial adaptation** | Drop `Words` and `AsyncStretch`; remove hard-coded 8-thread cap (`Timeline.cs:24`) in favour of searchable/scrollable threads; render accurate JFR event spans & GC pauses without uniform-1ms interpolation assumptions. |
| `MemoryView.cs` | **Substantial adaptation** | Port from `081b08451` (per-list `ListFilter`, breadcrumbs, `RetentionRow`, off-UI-thread work). Replace New/Dead/Survived delta columns with type-level diff (`Objects Δ`, `Bytes Δ`, `Retained Δ`, `Older`, `Newer`) + add browsable **Biggest Objects (Dominator Tree)** tab and reference-strength filter toggle. |
| `ProfilerView.cs` | **Extract selectively** | Keep tab strip (`CallTree`, `HotSpots` / Method List, `FlameGraph`, `Allocations`, `GC`, `Events`, `Memory`, `Snapshots`), top `Timeline`, async interval selection with stale-result cancellation, and action bar. Remove `Banner`/`OutputView` console-offer coupling (`ProfilerView.cs:83-87, 354-387`), `FramesView`, `GameFramesView`, and `AsyncView`. |
| **Prerequisite Shell ports** | **Port first** | 1. Multi-list overload of `ListFilter` (`Passenger ListFilter.cs:24` → `Wayfarer ListFilter.cs:19`).<br>2. `SearchBox.Rename` (`Passenger MemoryView.cs:570` → `Wayfarer SearchBox.cs:25`). |
| `ProfilerCommands.cs` & `MainWindow.Profiler.cs` | **Blueprint only** | Implement natively in `EditorWindow.Profiler.cs` and `ProjectSession.Profiler.cs`, preserving Passenger's concurrent-snapshot serialization and stale-session guards (`ProfilerCommands.cs:1029-1155`). |
| `PassengerTools.Workflow.cs` (`profile`) | **Blueprint only** | Implement in `Mcp/WayfarerTools.Profile.cs` + `McpTools.cs` + `AgentSocket.cs` consent wiring. |

### Explicitly Dropped (Not Imported)

- **EventPipe / DiagnosticClient:** `ProfilingSession.cs`, `SessionStarts.cs`, `ProgramStarts.cs`, `EventPipeReads.cs`, `EventPipeStops.cs`, `LiveSession.cs`, `LiveMetrics.cs`, `LiveRequests.cs`, `UnansweredPorts.cs`, `TraceFailures.cs`.
- **ClrMD / .NET heap history:** `DumpTool.cs`, `GcHeapDump.cs`, `HeapHistory.cs`, `ProgramRuntimes.cs`.
- **Portable PDB / C# compiler names:** `MethodSources.cs`, `ProfiledNames.cs`.
- **Docker container tooling:** `ContainerHeap.cs`, `ContainerTrace.cs`, `ContainerToolsWords.cs`, `InContainer.cs`, `HeapWire.cs`, `ProfilePlace.cs`.
- **Avalonia UI frames / Godot / .NET TPL Async:** `UiFrames.cs`, `FramesView.cs`, `FrameChart.cs`, `FramesTable.cs`, `BandOverTable.cs`, `GameFrames.cs`, `GameFramesView.cs`, `AsyncOperations.cs`, `AsyncView.cs`.

---

## 3. Core Architectural Decisions (Addressing Review Findings)

### A. Backend-Neutral Metric Model (No Misleading JFR Milliseconds)
Passenger's `SampleMs = Period(busiestThread)` + uniform `SampleRun.Within` interpolation is invalid for JFR. Instead:
- Model explicit **metric series** with 64-bit `long` weights and units:
  - `ExecutionSamples` (`jdk.ExecutionSample`, sample count & share; never silently merged with blocked native calls)
  - `NativeSamples` (`jdk.NativeMethodSample`, kept distinct or opt-in wall/native view so waiting I/O threads are never reported as CPU hotspots)
  - `CpuTimeSamples` (JDK 25 JEP 509 `jdk.CPUTimeSample` with recorded `samplingPeriod`, `failed`, `biased`, `CPUTimeSamplesLost`; also maps cleanly to `async-profiler` CPU `.jfr` events)
  - `WallClockSamples` (`async-profiler` `-e wall` `.jfr` events)
  - `AllocatedBytes` (`long` estimated bytes from `jdk.ObjectAllocationSample.weight` on JDK 16+ or `ObjectAllocationInNewTLAB`/`OutsideTLAB` on JDK 11–15, guarding against double-counting overlapping event families)
  - `ContentionNs` (`jdk.JavaMonitorEnter`, `jdk.ThreadPark` duration)
- Correlate GC events by `gcId`, keeping collector duration distinct from `sumOfPauses` and individual `jdk.GCPhasePause` intervals, and showing collector name, cause, pause, and heap before/after instead of CLR Gen 0/1/2.
- Keep raw timestamps/kinds so interval slicing (`Within(fromMs, toMs)`) recomputes accurately.

### B. Separate Method Identity from Execution Location
Never put `Line` inside `CallNode`'s equality key (`CallNode.Child` at `Snapshot.cs:60`):
- **`JvmMethodId`**: `(ClassLoaderId, BinaryClassName, MethodName, Descriptor)` — used for call-tree nodes, flame-graph merging, hot spots, back traces, and merged callees.
- **`JvmExecutionLocation`**: `(JvmMethodId, Line, BytecodeIndex, SourceFile)` — kept per sample/hot-line for navigation.
- **`JvmProfiledNames`**: formats JVM descriptors (`(Ljava/lang/String;I)V` → `(String, int)`), Java lambdas (`lambda$total$0`), and Kotlin constructs (`*Kt`, `$default`, `invokeSuspend`, inline/SMAP frames).
- **`JvmMethodSourceResolver`**:
  1. Reuse `ClassFiles.SourceFile` (`ClassFiles.cs:11`) and `ConsoleSourceRoots` (`EditorWindow.ConsoleLinks.cs:88`) against `WorkspaceSnapshot` module source roots (instant, works offline and with cold LSP).
  2. Fallback to JDT LS / `kotlin-lsp` `workspace/symbol` via `JvmLanguageSession` with ambiguity handling.

### C. Explicit Profiling Launch Plan & Decoupled Recording Lifecycle
- **Do not inject JFR flags into `configuration.VmOptions`**—doing so alters launch routing in `JvmLaunch.cs:296-299`.
- Introduce a dedicated `JvmProfilingLaunch` plan:
  - **Direct main-class launch:** compile and build command via `DirectJvmLaunchAdapter.ResolvedCommandAsync` (`JvmLaunch.cs:120`), prepend `-XX:StartFlightRecording=name=wayfarer-<id>,filename=<path>.jfr,settings=<jfc>,dumponexit=true`, and preserve `JvmUiInspector` injection (`ProjectSession.cs:333-340`).
  - **Gradle `wayfarerRun` (`JavaExec`):** inject JFR args into the `JavaExec` task in `run.gradle` and record/discover the actual application JVM PID (never treat the Gradle wrapper PID as the app PID).
  - **JUnit tests (single-fork):** inject JFR args into Surefire or Gradle `Test` fork for gutter/test profiling.
  - **Unsupported custom build tasks:** refuse explicitly with a clear `WhyNot` message rather than silently running the wrong launch strategy or leaking `JAVA_TOOL_OPTIONS` across build daemons.
- **Decouple recording lifecycle from `ProjectSession.BeginOperation()` (`ProjectSession.cs:491-503`):**
  - Run and Debug own the single workspace operation slot; profiling tracks its own recording session (`JvmProfilingSession`) with unique recording names (`wayfarer-<id>`) and serialized finalization:
    - **Get Snapshot:** `jcmd <pid> JFR.dump name=wayfarer-<id> filename=<fresh>.jfr` (recording continues).
    - **Stop Profiling:** dump + `jcmd <pid> JFR.stop name=wayfarer-<id>` (application continues).
    - **Stop Program:** best-effort finalize owned recording before terminating owned launch (preventing `CancelAsync` from killing the JVM before `dumponexit` writes).
    - **Detach:** stop owned recording and release resources without killing an externally attached JVM.

### D. JFR & HPROF Readers
- **JFR reader (Java helper using tooling JDK 21's `jdk.jfr.consumer.RecordingFile`):**
  - Compiled & hash-cached like `JvmUiInspector.cs:101-135` (zero third-party dependencies, handles JDK 11–25 formats, multi-chunk recordings, JEP 509/518 events, truncated chunks, 64-bit thread IDs, virtual threads).
  - Versioned, bounded streaming protocol emitting interned frames/stacks, metric samples, allocations, GC events, and generic JFR event summaries.
  - Shipped `.jfc` presets explicitly declared in `WayfarerWanderer.Jvm.csproj`; treat 1 ms sampling as a high-detail preset and benchmark overhead before making it default.
- **HPROF reader (pure-C# two-pass streaming parser for `JAVA PROFILE 1.0.2`):**
  - Handles big-endian records, variable ID widths (4/8 bytes), segmented heap dumps (`0x1C`), forward references, class hierarchy field inheritance, primitive/object arrays, class loaders, static fields, and all `ROOT_*` records.
  - Feeds directly into adapted `HeapGraph.Building` + `Dominators` (retaining `idom` parent/child arrays for Biggest Objects / Dominator Tree).
  - Labels sizes as estimated (serialized HPROF payload size, not live HotSpot padded/compressed-OOP size).
  - Supports weak/soft/phantom/finalizer reference exclusions, disk-space checks, private temp storage, cancellation/progress, and a **histogram-only fallback** when a heap exceeds `HeapGraph.Room`.
  - Surfaces a clear notice that `jcmd GC.heap_dump` triggers a stop-the-world full GC and refuses when the target is paused at a JDWP breakpoint.

---

## 4. Phased Implementation Plan

### Phase 0 — Contracts, Budgets & Golden Fixtures
- Define backend-neutral profiling contracts in `src/WayfarerWanderer.Jvm/Profiling/`:
  - Metric kinds (`ProfileMetricKind`, `ProfileSeries`, 64-bit weights)
  - `JvmMethodId`, `JvmExecutionLocation`, `JvmProfiledNames`
  - Recording lifecycle state machine (`Get Snapshot`, `Stop Profiling`, `Stop Program`, `Detach`)
  - Memory & file-size budgets (`HeapGraph.Room`, bounded JFR/HPROF streaming limits)
- Generate and commit small golden test fixtures in `tests/fixtures/profiling/`:
  - `.jfr` recordings covering CPU loop, allocations, GC pauses, lock contention, Kotlin lambdas/coroutines, and truncated tail.
  - Synthetic `.hprof` dumps covering cyclic graphs, shared dominators, arrays, static/local roots, weak references, and duplicate class loaders.
- Port the two prerequisite Shell helpers: multi-list `ListFilter` overload and `SearchBox.Rename`.

### Phase 1 — Offline `.jfr` Analysis & Core Profiler UI
- Build `JfrReader.java` (using `jdk.jfr.consumer.RecordingFile` on tooling JDK 21) + `JfrSnapshotReader.cs`, plus bundled `.jfc` profiles registered in `WayfarerWanderer.Jvm.csproj`.
- Port & adapt `Snapshot.cs` (selective extraction), `Snapshots.cs` (`*.jfr`), and `WordedFailures.cs`.
- Implement `JvmMethodSourceResolver` (using `ClassFiles.SourceFile` + `ConsoleSourceRoots` + LSP fallback).
- Port & adapt UI controls into `src/WayfarerWanderer.App/Shell/Profiling/`:
  - `Labels.cs`, `FlameBars.cs`, `FlameGraph.cs` (with search/highlight, Focus Subtree, Reset, reversible library-frame collapse)
  - `Timeline.cs` (searchable thread selector, GC pauses, interval drag selection)
  - `ProfilerView.cs` with tabs: **Call Tree**, **Hot Spots / Method List** (with contextual **Back Traces** & **Merged Callees**), **Flame Graph**, **Allocations**, **GC**, **Events** (generic JFR event browser), and **Snapshots**.
- Add `ToolWindowIds.Profiler = "profiler"` and wire **Open Snapshot… (`.jfr`)** to work standalone—even with no open or trusted workspace (never trimming user-imported files).
- **Tests:** `CallTreeTests` (ported from Passenger), `JfrSnapshotReaderTests`, `JvmProfiledNamesTests`, `JvmMethodSourceResolverTests`, headless Avalonia UI tests for `FlameGraph`/`Timeline`/`ProfilerView`, and `NoPassengerInUiTests`.

### Phase 2 — Integrated Live Capture, Attach & IDE Wiring
- Expose `int? ProcessId` on `IJvmProgram` (`ProgramConsole` + `PipedProgramHost`) and local debuggee PID on `JvmDebugSession`.
- Implement `JvmProfilingSession` and `JvmProfilingLaunch`:
  - Direct launch (`DirectJvmLaunchAdapter.ResolvedCommandAsync` + `-XX:StartFlightRecording=...` + preserved `JvmUiInspector`).
  - Gradle `JavaExec` launch (`run.gradle` JFR injection + app-PID handoff).
  - Local `jcmd` attach to active Run/Debug JVM or external JVM selected via `AttachProfilerDialog` (`jcmd -l`, redacting sensitive JVM CLI flags/credentials).
  - Decoupled recording actions: **Get Snapshot**, **Stop Profiling**, **Stop Program**, **Detach**, with unique recording IDs and race-safe exit/snapshot serialization.
- Wire IDE entry points:
  - Toolbar Profile button beside Run & Debug in `EditorWindow.Toolbar.cs`.
  - Run/Tools menus & `EditorActions` (`AppActions.Profile`, `AttachProfiler`, `ShowProfiler`, `ProfileHere`).
  - Replace `lastLaunchDebugs` with a `LaunchMode` enum (`Run`, `Debug`, `Profile`) across `RerunAsync`, hot reload, and workspace reset.
  - Wire **Profile** into `RunMarkColumn` gutter popup (`main()` + single-fork JUnit tests via Surefire / Gradle `Test`).
  - Enforce `WorkspaceTrust.Check(Root)` on all live capture/attach paths.
- **Tests:** JVM integration tests (JDK 11/17/21/25 where available) for direct launch, Gradle `JavaExec`, JUnit test profile, local attach (verifying target stays alive after Stop Profiling), concurrent stop/exit race, and missing `jcmd`/`jdk.jfr` error paths.

### Phase 3 — Offline & Live `.hprof` Heap Analysis
- Port & adapt `Blocks.cs`, `HeapGraph.cs` (retaining dominator parent/child arrays, JVM roots, weak/soft/phantom reference policy, expanded `Room` budget), `ObjectSet.cs`, `MemorySnapshot.cs`, byte-budgeted `KeptSnapshots.cs`, and type-level `SnapshotComparison.cs`.
- Implement pure-C# two-pass streaming `HprofReader.cs` with histogram-only fallback for oversized dumps and strict bounds on malformed files.
- Port & adapt `MemoryView.cs` (from `081b08451`), adding:
  - **Biggest Objects (Dominator Tree)** view
  - **Types (Histogram)** view with `ListFilter`
  - **Object Set** view (Objects, Shortest Paths to Roots, Key Retention Paths, reference-strength toggle)
  - **Compare with…** (type-level `Objects Δ`, `Bytes Δ`, `Retained Δ` with drill-down)
  - Standalone **Open Snapshot… (`.hprof`)** independent of workspace trust.
- Wire live **Get Memory Snapshot** (`AppActions.MemorySnapshot`):
  - `jcmd <pid> GC.heap_dump` to private temp storage (deleted after parse), disk-space check, cancellation/progress, STW full-GC impact notice, and JDWP-paused refusal.
- **Tests:** `TypeRetainedTests` (ported from Passenger), `HprofReaderTests` (golden synthetic dumps + malformed/oversized fallback), `MemorySnapshotsTests` (headless UI + live JVM `jcmd GC.heap_dump` integration test).

### Phase 4 — MCP Agent Support & Advanced Profiling
- **MCP `profile` tool:**
  - Add `McpTools.Profile`, update `McpTools.Covered` (`Profile`, `AttachProfiler`), `McpTools.Untrusted`, and verify `AgentSocket.cs:770-840` consent policies.
  - Implement `WayfarerTools.Profile.cs` following `WayfarerTools.Build.cs:101-139` launch prep and Passenger's bounded response shape (`ProfileInfo`: duration, metric kind, sample count/quality, thread count, top hot spots with workspace-relative `path:line`, busiest hot path, allocations, GC summary, `.jfr` path, optional top heap types when `memory: true` + `seconds` given—never raw heap data or arbitrary external process command lines).
- **Post-v1 enhancements (tracked cleanly after Phase 4 MCP):**
  - Live CPU / Heap / GC / Thread count charts (via JFR event streaming or JMX/jcmd polling).
  - `jcmd Thread.print` thread dumps (including virtual thread grouping).
  - Optional `async-profiler` backend on Linux/macOS (CPU, wall-clock, allocation, lock modes outputting `.jfr` into the existing pipeline).
  - Automated retention/leak-suspects summary over `HeapGraph` dominators.

---

## Verification Checklist (Every Phase)

- `dotnet build WayfarerWanderer.slnx` and targeted test suites pass on Linux (and Windows/macOS paths-with-spaces & JDK discovery verified before release).
- `NoPassengerInUiTests` passes with zero `"Passenger"` literals in UI.
- `python3 tools/import-passenger.py copies` cleanly recognizes every stamped file with zero warnings.
- Headless UI pictures captured for each new profiler tab/state before closing the phase.
