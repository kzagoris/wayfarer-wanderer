# One workspace model for code insight, build and run

**Status:** Implemented. Phases 0 to 16, 2026-12-21 to 27. What is left for a release is in [to do](../../todo.md#workspace-model-exceptions-and-release-blockers-2026-12-26).

**Outcome** — For a file, Wayfarer can explain which compilations include it, which symbols each can see, which JDK and options apply, and which build supplied them. Editing a build updates those answers consistently across Java, Kotlin, Project Structure, run, tests, debug and MCP. Linking an unrelated project cannot put its classes on the file's classpath.

**Start with A.** A and B deliver a useful single-build refactor even if Kotlin or linked builds take longer. Use the [execution guide](#execution-guide) for review priorities, prompts, checks and handoff. Each numbered phase is independently testable and ends in a commit. Each row is a fresh thread.

| Batch | Phases | Deliverable | Requires |
| --- | --- | --- | --- |
| A | 0–2 | Evidence, stable identities and safe publication | Current main |
| B | 3–5 | Compilation contexts, file queries and Java parity | A |
| C | 6–7 | Build, IDE and MCP consumers agree | B |
| D | 8–9 | Kotlin JVM options and a tested experimental export | B |
| E | 10–11 | Multiplatform and Android coverage, then Kotlin cutover | D and server parity |
| F | 12–14 | Independent linked builds, execution routing and UI | C and D for development, E for mixed Kotlin release |
| G | 15–16 | Selective refresh, measurements and retirement of compatibility code | C, E and F |

Default order is alphabetical. If the Kotlin server cannot represent a required case, keep its existing production path, document the failing fixture and continue independent work in F. Never mark a dependent cutover complete on the strength of a skipped test.

## Contracts to carry between threads

### What changes and what stays

- Keep the existing JVM project host and actual build evaluation. Gradle reads evaluated task and variant data, Maven reads effective executions, properties and active profiles, IDEA reads project and module metadata. Each importer owns precedence and reports effective values. The shared model preserves that answer. No extra Gradle invocation per language.
- Keep one immutable published view per revision. Evolve `WorkspaceSnapshot` and derive compatibility views from the same data. Start with typed records, read-only indexes and pure functions in `src/WayfarerWanderer.Jvm`. Avoid a second mutable graph, generic entity database, public plugin framework or new solution format.
- Importers supply facts. Workspace queries resolve shared meaning. Adapters encode JDT, Kotlin or launch requirements. Source indexing and semantic analysis remain with the language engines. Keep build execution with the owning wrapper or existing IDEA compiler.
- [Java import decisions](2026-12-16-one-java-importer.md), [build fidelity cases](2026-12-16-exact-build-model.md) and [Kotlin constraints](../../todo.md) remain in force. Reuse their fixtures and failure cases. Keep JDT stock import disabled even when the extension fails.

### Identity, ownership and state

| Concept | Proposed key and invariant |
| --- | --- |
| Workspace | Local state for one opened root and its explicit links. Opening a single project requires no migration action. |
| Import owner | Build system plus canonical linked root and entry file. One independently refreshed unit. Settings such as profiles are inputs, never part of identity. |
| Build | Owner plus native build identity and canonical root. Gradle included builds and buildSrc have distinct identities within the owner's evaluation. Never infer ownership by splitting display names. |
| Module | Build plus stable external project path or relative descriptor path. Keep the external task selector separately. GAV, display names and import order can change. |
| Source set | Module plus native set key. Preserve language, source/resource role, generated status, test role, patterns and producers separately. Allow a root in multiple sets. |
| Compilation | Module plus language, target, variant and native task or execution key. References one or more sets. A set can participate in multiple compilations. Do not invent a compiler from a directory name. |
| Dependency | Ordered compile and runtime entries with explicit target or output, artifact path, coordinates/classifier when known, and scope. Preserve archive versus project output and module path distinctions. Keep unresolved entries with reasons. |
| Options | Typed Java and Kotlin settings, ordered original arguments when available, and provenance for meaningful overrides. Distinguish declared, effective, inferred and unknown. Keep tool JVM, import JVM, compile JDK, release and runtime JDK separate. |
| Health | Per-owner and per-module current, stale, failed or retained state with reason and last successful revision. Workspace-wide edits still require a whole current view. |

Intern shared data only after measuring. Treat paths as data, never authority. Canonicalize existing ancestors of missing outputs, check containment again at use, and keep external dependency reads separate from edit and execution permissions. Bound argument and payload sizes. Never log raw compiler arguments or environment secrets. Exclude sensitive options from durable caches and diagnostic exports. If that would make a cached model incomplete, invalidate it and re-evaluate.

### Publication and queries

```text
trusted inputs -> owner evaluation -> validate candidate -> merge with latest accepted owners
               -> build immutable indexes -> publish one revision -> notify adapters
                                           -> persist accepted owner data
```

- A session epoch invalidates closed, switched or untrusted sessions. An owner generation orders competing evaluations. A workspace revision orders accepted merges. A server session and projection revision order asynchronous applies, including output changes within one import. Never compare unrelated counters.
- Recheck eligibility at commit. A superseded or cancelled result changes no cache, watcher, state or server. A partial failure retains only compatible last-good entries from that owner, marks them stale and keeps failure diagnostics. A successful authoritative removal deletes the entry. A failed scan proves no deletions.
- Proposed queries are `ContextsFor(file)`, `Context(compilationId)`, `DependentsOf(id)` and `ChangesSince(previous)`. A context returns ordered compile and runtime views, effective options, outputs, ownership and freshness. A query reads one captured revision. Keep filesystem scans, JAR inspection and build invocation off the editor hot path.
- A file can have zero, one or several contexts. Preserve all matches. Prefer explicit active target, then most specific eligible root, then production main and stable ID for display. Respect include/exclude rules first. Never union competing classpaths. Require explicit selection for ambiguous execution or writes. Keep workspace membership distinct from compilability, especially under failed modules.

**Running example** — A Gradle desktop project and a Maven server both contain `core`. Desktop tests can see a test fixture JAR. Desktop main and server cannot. Losing the server POM during an edit preserves its last good context as stale. Reloading desktop changes neither server identity nor its diagnostics. Unlinking server removes its entities and watchers, leaving its files untouched. Run this as a contract test from phase 12 onward.

## Implementation phases

Paths below use `Jvm` for `src/WayfarerWanderer.Jvm`, `App` for `src/WayfarerWanderer.App`, `Host` for `jvm/project-host` and `Tests` for `tests/WayfarerWanderer.Tests`. Unqualified test names are class filters. Names marked new are proposals. Write the failing example first for changed behavior. For parity work first capture existing behavior, including negative cases.

### Phase 0 — Establish the comparison harness

- [x] Extend `Tests/WorkspaceImportTests.cs`, `CompilerSettingsTests` and `LanguageServerModelTests`. Reuse copies of `tests/fixtures/jvm/{gradle,maven,idea,gradle-layouts,maven-layouts}`. Add a small deterministic test-only dump of effective contexts. Normalize temporary prefixes and volatile IDs only. Preserve path order and duplicate entries.
- [x] Cover custom tests, test-only dependency leakage, generated files before/after a build, mixed Java/Kotlin, profiles, IDE module scopes, conflicting JDK and release, included builds and a broken sibling. Assert both presence and absence of symbols. Keep known discrepancies as named reproducers with expected build behavior.
- [x] Record tool versions, fixture revisions, cold import, warm reopen, first correct navigation, host call count, server-triggered build evaluations, peak memory and diagnostic differences. Keep raw reports in ignored `artifacts/workspace-model/` and a short reproducible summary in `docs/validation/jvm-backends.md`. Use the measurement protocol below.
- **Exit** — Repetition yields stable normalized results. An intentionally reordered classpath or leaked test library fails the comparison. No production changes. Record missing external prerequisites explicitly.

### Phase 1 — Carry build identity across the host protocol

- [x] Inspect `Host/host/.../Workspaces.java`, `Protocol.java`, the three evaluators, `gradle-model/.../WorkspaceAction.java` and `maven-model/.../Targets.java`. Emit build records, ownership and explicit project/output references. Preserve the existing public selector strings for task execution and saved configurations.
- [x] Extend `Jvm/HostProtocol.cs` and `WorkspaceSnapshot.cs` with typed keys and validation. Detect collisions and dangling references before publication. Report ambiguous references, never bind by basename. Validate a missing target differently from a malformed protocol reply.
- [x] Update both protocol versions together from v2 for incompatible changes, all affected `Host/protocol/*.json` examples, Java `ProtocolExamplesTest`, C# `ProjectHostTests` and cache version from v7. Repeat this compatibility check on every later wire change. Bound line reads before allocation in `ProjectHost.cs` and the corresponding host readers. Size limits from phase 0 large cases, test oversize, truncation and cancellation.
- **Exit** — `WorkspaceImportTests` proves distinct stable IDs after reorder, duplicate names, nested composites and buildSrc. Bad versions fail clearly. Old caches miss safely. Renaming a display label leaves identity intact.

### Phase 2 — Publish accepted imports and caches together

- [x] Today `ProjectHostImporter.ImportAsync` writes before `WorkspaceImportSession` calls `KeepingWhatFailed` and `State.Accept`. Reproduce the race with a controlled importer and barriers. Return a candidate with its cache payload. Give the session sole responsibility for accepting, watching and persisting accepted results.
- [x] In `WorkspaceSnapshotState.cs`, `WorkspaceModelCache.cs`, `BuildInputWatcher.cs` and `App/ProjectSession.cs`, serialize final publication per workspace. Prepare expensive work outside the critical section. Order cache writers, use unique temporary files and atomic replacement, recheck authorization before rename and clean abandoned files. Cache failure must leave the accepted live view usable.
- [x] Keep last complete data on partial failure, mark it stale on reopen and force evaluation. Include model version, effective JDK choices, profile and relevant settings fingerprints alongside file stamps. Recompute derived tasks and main classes after module replacement, including record copies. Bound cached reads and handle corrupt or foreign files.
- **Exit** — `WorkspaceImportTests`, `ProjectTrustTests`, `MavenProfilesTests` and new deterministic tests cover late success after cancellation, newer success first, failure then repair, two writes finishing backwards, trust revocation and reopen. No stale cache resurrection, watcher leaks or notifications from old sessions.

### Phase 3 — Represent compilations and option provenance

- [x] Extend `Jvm/WorkspaceSnapshot.cs`, `JvmCompilerSettings.cs`, `HostProtocol.cs` and the Java producers. Introduce compilation records and explicit source membership. Initially adapt existing Java sets with evidence of a compile. Preserve source-only sets and mark missing Kotlin information unknown.
- [x] Read Gradle's effective JavaCompile inputs, Maven's effective compiler executions in `Compiles.java` and IDEA levels and scopes in `IdeaEvaluator.java`. Preserve distinct executions over identical roots where the current importer drops them. Retain ordered arguments safely. Resolve release precedence, preview, encoding, processors, JPMS flags and pattern filters once.
- [x] Keep module root and main/test classpath properties as derived compatibility views with characterization tests. Preserve Maven siblings, profiles, native task names and configured entry points for execution.
- **Exit** — `CompilerSettingsTests`, `BuildJdksTests`, `WorkspaceImportTests` and new `CompilationModelTests` distinguish JDK 21 with release 17, test overrides, multiple releases over one root, disabled versus unspecified processing and an unknown option. No new build calls.

### Phase 4 — Index files and dependency scopes

- [x] Add a revision-bound query module in `Jvm`. Index canonical roots, IDs, output owners and reverse references once. Store ordered entries separately from reverse indexes. Respect case rules, nested exclusions, missing directories, shared sources, resource folders and symlink aliases.
- [x] Move generic source-output resolution out of `JdtWorkspaceModels.SourceOutput` into shared handling with `GeneratedRoots.cs` and `GeneratedSources.cs`. Replace `WorkspaceSnapshot.Has` internals. Preserve failed-module membership. Refresh observed generated files and bridge outputs without changing imported declarations.
- [x] Resolve explicit references first. Use output matching only when unambiguous. Preserve packaged/shaded JARs, cycles, test JAR classifiers and dependency order. Do not expand transitive dependencies beyond what the build exposes.
- **Exit** — New `WorkspaceQueryTests` plus `GeneratedSourcesTests` compare indexed results with a simple fixture oracle, including overlapping roots and cyclic references. Repeated queries do no directory walks. Verify prior captured views are unchanged after refresh.

### Phase 5 — Switch Java to the shared contexts

- [x] Compare old and candidate projections in tests from identical captured inputs. In `Jvm/JdtWorkspaceModel.cs` replace ID parsing, output ownership guesses and shared JDK decisions. Select a deterministic Java context when Eclipse needs one project for a shared file. Report unsupported alternatives.
- [x] Keep Eclipse-specific behavior local, including restricted runtime entries, module-path translation, Lombok, processor versus generated-folder selection and Kotlin class bridging. Exercise `JvmLanguageClient.Model.cs`, `LanguageClassBridge.cs` and `Jdtls/WorkspaceModel.java`. Preserve ServiceReady ordering, session guards and apply-before-open.
- [x] Compare effective server projects, ordered classpaths, navigation and diagnostics before and after add/remove, build and reload. Delete the old projection once parity passes. Keep a test oracle for intentional differences.
- **Exit** — `JavaModelTests`, `KotlinClassBridgeTests`, `LanguageServerModelTests` and real-repository probes pass. No stock import, duplicate generated types, test leakage, repository metadata writes or unexplained diagnostic regressions. Revert this consumer commit if parity fails after integration.

### Phase 6 — Route builds and launches through explicit targets

- [x] In `JvmBuild.cs`, `JvmLaunch.cs`, `MavenBuildPlan.cs`, `JunitTestDiscovery.cs` and `App/ProjectSession*.cs`, resolve each request once to an owner, native selector, compilation, JDK, ordered outputs and runtime dependencies. Validate revision and trust again before starting the process.
- [x] Thread that selection through debug, tests, profiling, forms, FXML and Compose. Keep wrapper-specific build plans, Maven reactor ordering and IDEA compilation. Never feed an Eclipse-only dependency into a launch. Preserve legacy saved selectors when unique and explain ambiguity otherwise.
- **Exit** — `GradleLaunchSelectionTests`, `LaunchJdkTests`, `ProjectBuildTasksTests`, `JunitTestDiscoveryTests`, `JvmDebugSessionTests` and `FormCompilerTests` prove custom main, test runtime, class shadowing, JDK and working directory agree with the selected build. Check the actual process arguments using existing launch fixtures.

### Phase 7 — Migrate IDE and MCP reads

- [x] Audit `JvmProjectStructure.cs`, `App/EditorWindow.{Semantics,Tests,Explorer,RefreshProblems}.cs`, `ProjectStructureDialog.Modules.cs`, `App/Mcp/WayfarerTools*.cs` and preview paths for flattened classpath or first-matching-root assumptions. Migrate by query, preserving existing public MCP fields and limits.
- [x] Report mixed language levels as mixed where appropriate. Show option origins only when known. Keep stale data readable with diagnostics and preserve `ProjectSession.IsWhole` guards on destructive workspace edits. Recheck file containment independently in MCP and editors. Keep UI updates on Avalonia's thread.
- **Exit** — `ProjectStructureTests`, `ProjectStructureDialogTests`, `ExplorerTests`, `McpIdeTests`, `McpBuildTests` and `McpHardeningTests` agree on shared/generated files, unknown owners and stale state. Inventory remaining compatibility reads with a reason and removal phase.

### Phase 8 — Capture Kotlin JVM settings during the existing import

- [x] Add internal Kotlin contributors beside Gradle `WayfarerModelBuilder.java` and Maven `Targets.java`. Inspect configured compile tasks and effective Kotlin plugin executions. Isolate plugin-version differences and absent plugins. Reuse shared project and dependency inputs. Do not execute compile tasks merely to inspect them.
- [x] Carry language/API versions, JVM target, opt-ins, plugin classpaths and options, ordered free arguments, friend visibility, generated roots and associated Java outputs through both protocol ends. Model missing, unsupported and explicitly empty values distinctly. Never grant friend visibility just because a set is a test.
- [x] Characterize IDEA-only Kotlin projects and existing server support. Read supported project settings or record the gap as a cutover blocker. Keep the production Kotlin server unchanged.
- **Exit** — New `KotlinImportTests` and `ProjectHostTests` cover Maven profiles, Gradle custom sets, plugins absent/present, conflicting Java/Kotlin targets and test access to internal declarations. Assert one owner evaluation for the new contributors and no Kotlin work for Java-only projects.

### Phase 9 — Prove the Kotlin export before enabling it

- [x] Pin the installed server version in the test report. Reproduce the `exportWorkspace` experiment from `docs/todo.md`. Capture small sanitized examples on disposable projects. Compare semantic fields after normalizing volatile paths and IDs. Preserve dependency order, visibility, source roles, platforms and plugin settings.
- [x] Add an internal Kotlin projection beside `JdtWorkspaceModel.cs`. Write bounded JSON atomically to private per-session state. Test `initializationOptions.projects` with a JSON project under an isolated server harness. Keep experimental output out of user repositories and the production startup path.
- [x] Test edit, dependency add/remove, generated output change, cancellation, invalid file and server upgrade. Probe whether the running server can reload safely. If restart is required, restore unsaved buffers and versions, cancel old requests and suppress stale diagnostics. Keep indexes and transient exports on separate retention policies.
- **Exit** — New `KotlinWorkspaceModelTests` plus `LanguageServerModelTests` demonstrate completion, go to declaration, internal access and diagnostics on both JVM build systems. Instrument wrapper and tooling invocations to detect hidden evaluation. Record old versus new cold and warm timings. No production cutover here.

### Phase 10 — Cover multiplatform and Android variants

- [x] Add small Gradle fixtures for common and JVM sources, shared dependencies, expect/actual navigation, a second target and Android debug/release plus a flavor with different generated sources. Use the supported plugin and SDK matrix recorded in the test report. Probe the reference server first.
- [x] Capture actual target/compilation membership, refinement edges, platform libraries, selected variant, generated directories and boot classpath. Preserve mutually exclusive variants. Reuse the build's selected/default variant when known. Report unresolved selections. Avoid evaluating all combinations eagerly.
- [x] Compare the server export and observable behavior for each case. Test changing the active variant removes the previous classpath. Exercise a missing SDK, offline dependencies and unknown plugin version with useful diagnostics.
- **Exit** — New `KotlinVariantTests` and the phase 9 harness show no lost supported contexts. If the format, tooling or SDK cannot establish parity, keep phase 11 blocked and record exact missing evidence. This phase covers editor import, excluding Android packaging and device tooling.

### Phase 11 — Give Kotlin the accepted model

- [x] Change `JvmLanguageConfiguration.cs`, `JvmLanguageClient.cs`, `JvmLanguageSession.cs`, `JvmLanguageServers.cs` and `App/EditorWindow.LanguageServers.cs` to initialize from the accepted export. Apply the phase 9 reload or restart decision. Guard every reply by session, revision and document version.
- [x] Test trusted warm restore, changed profiles, concurrent builds, server replacement, closed folders and malformed exports. Show a concrete problem on rejection. No silent second import. A failed refresh retains a compatible prior view clearly marked stale. Test each newly downloaded server version against the format.
- **Exit** — Run the complete phase 8–10 matrix, including IDEA where supported, with actual servers. One trusted cold owner evaluation, zero duplicate server evaluations and no repeat on a valid warm cache. Verify no loss of buffers or navigation. Update the Kotlin entry in `docs/todo.md` only with evidence. Roll back the cutover commit as a unit if required.

### Phase 12 — Compose independent builds behind the session

- [ ] Introduce a private versioned link registry in IDE state. Default to the existing root and current selection precedence in `Workspaces.java`. Store canonical identity, relative location when possible and explicit build type. Distinguish an independent link from a Gradle included build or Maven child already covered. Support a container folder without its own build.
- [ ] Make `ProjectSession` coordinate one import session, watcher set, cache key and health record per independent owner. Start with serialized evaluations. Merge into the latest workspace revision, sharing unchanged immutable slices. Reject conflicting claims rather than silently merging duplicate canonical roots. Reference-count shared host lifetimes. Introduce no UI yet.
- [ ] Discovery only proposes candidates. A link never grants trust. Recheck canonical paths and trust on restore, evaluation and every execution. For the first release limit links to roots within the opened trusted workspace. Keep external source/library references read-only under existing rules. Revocation cancels work and detaches projections.
- **Exit** — New `LinkedBuildTests`, `WorkspaceImportTests` and `ProjectTrustTests` run the two-core example, independent refresh failures, nested composites, alias duplication, symlink escape, simultaneous refresh completion, restart, unlink during import and close. A broken owner never erases a healthy one.

#### Phase 12 decisions (written before its code)

**What `Root`, `BuildSystem` and `BuildFile` mean.** A `WorkspaceSnapshot` stays the model of *one* import owner, and the three are that owner's. Some 90 places read them so (wrapper, working directory, trust, selectors, exports), and each is right as it stands. The workspace of several owners is a record above it, `LinkedWorkspace`: a revision, the canonical opened folder, and a slice per owner (`JvmOwnerKey`, its snapshot or none, its health). It has no `Root`, `BuildSystem` or `BuildFile`, so none can be read by mistake; what differs by owner is asked of a slice. Slices of owners that did not change are the same objects from one revision to the next. This departs from "evolve `WorkspaceSnapshot`" on purpose: a snapshot of several owners would make each of those readers wrong without a compiler error.

- `ProjectSession.Snapshot` is the opened root's own snapshot, the very object its `WorkspaceImportSession` accepted. A reader takes that or the `LinkedWorkspace`, never both for one answer.
- With no link there is no registry file, second session, watcher, cache file or evaluation; the `LinkedWorkspace` has the opened root's slice alone.
- **Container folder**: one with none of the files `Workspaces.java` takes, and at least one link. It has no slice of its own, `Snapshot` is null as for a folder with no build today, and the host is never asked for it. Work that needs a model says that the folder has no build of its own. Without a link such a folder is refused in the host's words, as today. Whether the folder has a build is looked at again on each open and reload.

**What reads the links until phase 13.** The Java and Kotlin servers, run, debug, profile, tests, project tree and MCP get the opened root's own model alone; tests alone read the links' part, through internal members. A link's import raises none of the window's import events: it writes log lines and its slice's health. `ModelHold` stays the opened root's session's, so the order `KotlinModelLifecycle` relies on is untouched.

**Rules that follow.**
- One `WorkspaceImportSession` an owner, unchanged in what it does. A coordinator above them gives owners turns to evaluate; evaluations of one owner may still overlap as a newer takes the older's place. Merges are ordered by each owner's own accepted order and numbered by the workspace revision; the two are never compared.
- An owner's canonical root may be claimed once, whatever its type or entry file. A link to a build that an accepted model already has (an included build, buildSrc, a Maven module) is refused. Where a later import of the opened root comes to have it, the opened root wins, and the link's slice leaves with the reason in its health. Between links, the one registered first wins.
- The type of a link is stored and is the one the order of `Workspaces.java` finds. Another type for the same folder is refused in words, and an evaluation that answers with another is not accepted. Choosing Gradle where a `pom.xml` lies beside it needs a host parameter: left out, so host protocol 6 and cache 13 stay.
- The registry is one versioned file in the IDE's state of the opened folder. An unknown version or a damaged file gives no links and a reason, and is never written over. Each link's cache file lies in that state folder too, by a digest of its owner key.
- A host is held by leases, one an owner and session. It ends when the last lease of the last folder goes.

### Phase 13 — Route linked builds end to end

- [x] Carry owner identity into saved run and task configurations, test discovery, profile selection, debug, MCP target lookup, project tree and dependency edits. Preserve older unique selectors on load. Reject ambiguous legacy selections with the candidate builds listed. No implicit cross-build dependency by matching coordinates or names.
- [x] Qualify server project identities and outputs. Use a single workspace projection where compatible. Isolate incompatible server settings per owner only with demonstrated need and bounded lifetime. Test cross-build navigation with a real declared dependency and its absence. Reapply combined Kotlin and Java views after unlink.
- **Exit** — `LinkedBuildTests`, `McpLaunchTests`, `TestRunAndDebugTests`, `LanguageServerModelTests` and `GradleTaskConfigurationTests` demonstrate selected wrapper, directory, JDK and classpath, including duplicate module names, differing JDKs and stale selections. Keep mixed Kotlin links unavailable until phase 11 passes.

#### Phase 13 decisions (written before its code)

**How a selection names its owner.** In memory by `JvmOwnerKey`: `JvmLaunchConfiguration`, `GradleRunConfiguration`, `TestSelector`, `JvmBuildRequest` and `TestCaretTarget` get an owner beside their module, null where none was stated. In files by the link's folder relative to the opened one, with forward slashes (`.` for the opened folder's own build), and its build system. Never an absolute path, so a move of the opened folder and a restart keep it. The folder finds the owner, compared as `PathNames` does. Another build system there is a stale selection, refused in words. Neither the path nor the file's word is authority: the owner is one of the slices there are, or none.

- **Written** for a new selection only while the workspace has a link, so without one a file has the base's very bytes. An owner that was read from a file is kept and written back whether or not its link is there, and is refused as unlinked meanwhile: launch files lie in the project and reach people without the link, and a plain `core` saved after an unlink would run the opened folder's.
- **An older file, or one without an owner**: with no link, the opened folder's build, as today. With links, the one owner that has the module and main class (for a Gradle task, the one Gradle owner that has its project). Several: refused with the candidate builds listed, the opened folder's own among them, never guessed. None: today's words. A slice without a model counts as "cannot be told", not as "has it not". Loading writes nothing back.
- **An older Wayfarer with a new file** must never run another build's module of the same name. A launch file of the opened folder's own build keeps its plain `module` with an extra property, which older versions pass over: right, as that is the build they run. One of a link has in `module` words that no build has (`core (linked build //server)`: no name or path that an importer gives has two slashes together) and the plain id in the new property: older versions list it and refuse to run it, by those words. Gradle runs of links are kept in a file of their own beside `gradle-runs.json`, versioned, which older versions neither show nor write over; the selected id stays in the old file, where an unknown one is none.

**What a selection runs with.** Resolved once to an owner and its `JvmTarget`, whose snapshot is the slice's. Wrapper, folder, JDK, classpath, trust, import wait and staleness are asked of that slice, and again just before a process starts. A stale or retained slice works on and says so, as today. Failed, conflict, untrusted, unlinked and still importing without a model each refuse in words of their own.

**Labels** (chosen by the user). The linked folder in brackets, `core · Main (server)`, only where two builds would otherwise read alike; the opened folder's own build by its folder name. Refusal: `Which 'core' is meant cannot be told. 2 builds have it: desktop (Gradle), server (Maven). Choose it again.` An agent may give a name as it is labelled (`core (server)`), and refusals to it list those labels: no tool gets a new parameter for it. Where the opened folder's name is also a link's path, its label is `(opened folder)`.

**Running work** (chosen by the user).

| | Program, debug session, tests that run | Build under way before its program starts | Run again |
| --- | --- | --- | --- |
| Unlinked or in conflict | go on, and the Run window says so | cancelled | refused with the reason |
| Trust in the link or the opened folder taken back | stopped | stopped | refused with the reason |

A test run that the build tool itself runs is a test run from the moment its tool starts. So is a Gradle task that a person named, as it may be a program (`:run`): it goes on after an unlink, and a build that Wayfarer asked for is cancelled. An attached program is not Wayfarer's to end: trust lost detaches from it. A stale or failed reload ends nothing. Trust counts as lost if it was at any moment since the start (`WorkspaceTrust.Watch`), given again since or not. A link lies in the opened folder, whose trust covers it, so a link alone loses it only by `WorkspaceTrust.Decline`, which nothing in the window calls yet: tests do. What runs keeps the snapshot it was started with, for its sources and frames.

**Shared builds** (chosen by the user). Two links whose models share a third build stay in conflict, the later losing. A build and a module have one owner. A source folder outside both builds may still be in sets of two owners, which is no conflict: such a file is run, tested or debugged only by a selection that names the owner, and is refused with the candidates otherwise, as `JvmFileOwners.WhyNotRun` does within one build. Two linked projects that share a `common` build are not supported yet: in [to do](../../todo.md).

**Servers.** One Java and one Kotlin server, each with one projection of all slices that have a model. No per-JDK or per-level server, as both are per project in a projection; a second server only where a test shows two owners' settings cannot stand together.
- The opened folder's own projects keep their names, byte for byte. A linked project is `<plain name>@<folder>`, `@` being in no plain name; where the folder's text had to be changed for a name, a hash of the folder is always added, never by who came first. So no link renames another owner's project.
- Project entries are made within one owner. Between owners there is one only where the build itself says so: an entry whose path is an output or artifact that another owner's model declares as its own. Equal coordinates, names or a jar in a repository never make one.
- Kotlin: the opened folder's route decides. In one IntelliJ builds, the server reads that itself, and Kotlin of links is left out, saying so. A link IntelliJ builds is left out of a given model, saying so.

**Order.** The hold of several owners is a `LinkedWorkspace` with each shown slice's own `ModelHold`. It is before another by workspace revision; the same where it has the same holds, so a change of health alone writes nothing again; replaced as soon as any session accepted another model or the set of shown owners is another; and ended by the first of its holds that is closed or untrusted. An owner that goes makes a next hold without it: it ends no server while another owner is left. With no link it is the opened session's `ModelHold` alone, as at the base. Revisions and sessions' own numbers are never compared.

**Second opinion.** Passenger's own answers were read before the code (a local checkout of October 2026): one server for all, relative project paths and refusing what is gone agree with the above. It takes the first of two equal names and the nearest project folder for a shared file, both guesses, so neither was taken over. An owner kept after an unlink, names as labelled for agents, files of two owners and trust watched from the start came of that reading.

### Phase 14 — Expose link management and sync status

- [x] Use existing Project Structure and Build surfaces. Present side-by-side PNG alternatives for new layout choices before settling them. Include link, unlink, reload and cancel per owner, progress, failure reason, last successful state and active selection. Distinguish detaching a link from deleting files.
- [x] Wire `App/EditorActions.cs`, `ActionRegistry`, `MainMenuPlaces.cs`, Find Action and concrete `WhyNot` reasons. Reuse import progress and guard callbacks against closed or replaced sessions. Refresh only the affected tree. Make inaccessible or untrusted links inert.
- **Exit** — `ProjectStructureDialogTests`, `ImportStatusTests`, `EditorWindowTests` and new linked-build UI tests cover keyboard access, cancellation, failed refresh, recovery and reopen. Record a short demo of linking, resolving duplicate targets, refreshing and unlinking using the run-wayfarer skill. Remove any temporary capture test.

#### Phase 14 decisions (written before its code)

Chosen by the user on 2026-12-25 from side-by-side pictures.

**Where.** Project Structure has a page "Linked Builds" after Modules (after Libraries in an IntelliJ project), there with no link too: it is the new entry point. It holds "Link Build…", "Reload All" (with a link) and a row a build, the opened folder's own first. What it does happens at once and outlives the dialog, which follows the state while it is open. Closing the dialog cancels nothing and imports nothing again for a link.

**A row** says everything in words, never by colour alone: name (`OwnerName`), build tool, state, one line of detail, buttons.

| State | Tag | Detail | Buttons |
| --- | --- | --- | --- |
| Current | Up to date | Imported 14:02 | Reload, Unlink… |
| Importing | bar without a percentage, `Importing, 12 s` | Last imported 13:40, or nothing where it never was | Cancel, Unlink… |
| Stale, retained, failed with a model | Import failed, or Out of date where nothing failed | The reason. Using the model from 14:02 | Reload, Unlink… |
| Failed without a model | Import failed | The reason. No earlier model to use | Reload, Unlink… |
| No model, cancelled or not read yet | Not imported | Nothing, or that its import was cancelled | Reload, Unlink… |
| Conflict | Conflict | The reason, naming the other build | Unlink… |
| Untrusted | Not trusted | Nothing of it is read or run until you trust it | Trust…, Unlink… |
| Folder gone or unreadable | Unavailable | The reason | Reload, Unlink… |

The opened folder's own row has no Unlink…. The build that the selected run configuration resolves to adds `Used by the selected run configuration`. A time is this run's; a model kept from an earlier run is `the model from an earlier run`. Reasons are bounded and hold no secrets, as the slice's health has them.

**The Build window** gets a strip above its output only while there is a link: each build's name and state, Cancel at one that imports, and "Manage…", which opens the page. It wraps, and scrolls beyond three lines. Without links the window is the base's, control for control.

**Words.** *Link Build*: a folder field with Browse…, the build found (`Maven build: server/pom.xml`) or the refusal in the resolver's words, `Its build scripts run when it is imported, with the trust you gave <folder>. Nothing in either folder is changed.`, Cancel and Link. Link stays off until a build is found. *Unlink*: `Unlink 'server'?`, `Its modules leave the project tree, and its run configurations wait until it is linked again. Programs that are running go on.`, `No file is deleted.`, Cancel and Unlink; the safe answer has the keys first. *Trust*: `Trust 'legacy'?`, `Importing it runs its build scripts, which can run any code on this computer. Trust it only if you know where it came from.`, its path, Leave Untrusted and Trust and Import.

**Trust.** It is given to that link's folder alone, and never widens what else is trusted. Where the opened folder itself is not trusted, every link is inert, Link Build… says so, and Trust… is the folder's own prompt. Nothing of an untrusted or unavailable link is read, watched or started by showing it.

**Cancel** is for one owner: the others' imports, waiting or running, go on, and the last good model stays. A cancelled import is no failure: the row says what it had before.

**JDK banner.** One card. With links it names the build where the missing JDK is a link's: `Module 'core' of server needs JDK 21 (any vendor), and 1 more. No installed JDK matches.`, the requirement in the base's words. Choose… and Download… are for the build named, and reload that build alone; the next missing JDK then takes its place. Project Structure… opens on that build. With no link the words are the base's.

### Phase 15 — Publish meaningful changes and skip redundant work

- [x] Compare immutable revisions by stable IDs and semantic fields. Separate changes to roots, ordered dependencies, settings, outputs, health and display labels. Invalidate reverse dependents only for relevant scope changes. Include generated files and mixed-language outputs even when the import generation is unchanged.
- [x] Coalesce bursts through existing watchers. Suppress identical server writes. Use the current complete apply for adapters lacking proven delta support. Retain full recomputation as an oracle and recovery path for incomplete change information. Measure before adding finer caches.
- **Exit** — New `WorkspaceChangeTests` compare incremental results with clean reconstruction across sequences of add, remove, reorder, rename, cancellation, failure, repair and unlink. A no-op causes zero projections, changing a single owner never evaluates unrelated builds, and full and incremental views agree.

#### Phase 15 decisions (written before its code)

**What is done again at the base**, counted by `RepeatedWorkTests` in a real window with a hand-made importer and servers. Java and Kotlin: projections built / file replaced / server asked. "Other" says whether the file then held anything new.

| Change | Evaluations | Java | other | Kotlin | other | Trees marked | Indexes | JDK looks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| None, or other file stamps | 1 | 1/1/1 | no | 1/1/1 | no | 1 | 1 | 2 |
| Dependency, source root or Java option | 1 | 1/1/1 | yes | 1/1/1 | yes | 1 | 1 | 2 |
| Output folder | 1 | 1/1/1 | no | 1/1/1 | yes | 1 | 1 | 2 |
| Health alone (fails, then the same) | 2 | 1/1/1 | no | 1/1/1 | no | 1 | 1 | 3 |
| Label alone | 1 | 1/1/1 | no | 1/1/1 | no | 1 | 1 | 2 |
| Five file events at once | 1 | 1/1/1 | no | 1/1/1 | no | 1, with a link 2 | 1 | 2 |
| A link: none / dependency | its own 1, the opened folder's 0 | 1/1/1 | no / yes | 1/1/1 | no / yes | 1 | 1 | 1 |

With a link beside it the opened folder's rows are the same but for a JDK look or two more. So no other build is evaluated today, and everything after the evaluation is always done again.

**Meaning, label, health, stamp.** Each field of `WorkspaceSnapshot` and of every record reached from it is one of five, held in one table that a test compares with the records by reflection: a field with no entry fails it.
- *Stamp*: `Generation`, and a build input's `Modified` and `Length`. Never a change of the model. The set of input paths is meaning, as it decides what is watched.
- *Label*: a module's `Name`, a set's `Id`, an entry's `ModuleRef`, where a JDK requirement was read. A module's `Id` is meaning: command lines and saved configurations name it.
- *Health*: `Problem`, `Failed`, `IsPartlyOld`, `Retained`, `IsRetained`, and every `Unresolved`, `Unknown`, `Unread`, `MadeByUnknown`, `Unplaced`, `Unselected`.
- *Derived*: made of the others, and not compared twice.
- *Meaning*: all else, origins of settings among it, as null, unknown and unsupported differ.

Order counts for classpaths, options, arguments, source roots, sets, compilations, modules and boot classpath. It does not for builds, build inputs and `Retained`. Where it was not known, it counts: a change too many costs time, one too few is wrong. The comparison names what changed and never says a value, as options may hold secrets.

**What a change invalidates**

| Change | Itself | Users of it (`DependentsOf`, in the older and the newer revision) |
| --- | --- | --- |
| Module or set added or removed | all | those that have it, in turn |
| Source roots | tree, owners of files, both servers, tests | those that compile against it |
| Ordered dependencies | both servers, launches | none of itself: what they get is in their own lists, which are compared too |
| Settings | the servers, launches where the JDK is another | none, but for Kotlin sets that depend on or are friends of it |
| Outputs | the servers, launches | those that have it, in turn |
| Health | banners, tree, status, edits of the whole workspace | none |
| Labels | tree, lists, words | none |
| Anything of the owner itself (root, build system, build file, settings) | all of that owner | all of that owner |

No owner's change says anything of another's model. With no earlier revision, one of another owner or an incomplete reading, the answer is "all of it", never "nothing".

**An import that gives an equal model** (nothing but stamps) leaves the session with the very snapshot it had, and the hold stays the same one. So indexes, marks and everything kept by reference stand without checks of their own. What is new of it goes where it is needed: the watcher, the cache, the time shown, the end of being stale, and the stamps by which a later import with failures is judged. The import still ends as succeeded, and is told of.

**A server is left alone** only where all of this holds; else it is given the whole model as today:
1. it took the last one without a problem, and nothing went, was replaced or lost its trust since;
2. the holds are the same, or what is made of the newer model is equal but for its revision;
3. the disk is as it was when the server took it: jars and outputs on the classpaths, folders generated or appeared, and the files of the source folders, by path, length and time. The server reads those again on every reload at the base (it refreshes folders in depth and jars rewritten in place), so a skipped request must not lose that. A folder that cannot be read, or more files than a bound, is doubt.

Where the holds are the same nothing is projected. Where they are not, one projection is made, and an equal one is not written. No finer cache, and no projection by parts: both servers take a whole model, and neither has a proven delta.

**The window.** The tree takes a new model without marking again where neither roots, modules, outputs, health nor labels changed. The JDK banner is still looked at, as a JDK may have been installed meanwhile, and drawn again only where its words change. A reload asked for by a person tries again what had failed, whatever the model.

**Not changed for the user**, so nothing was asked. The base's one red test in the full run, `LinkedJavaServerTests.ModelsReplacedAsTheyWereMadeReadyAreNotGiven`, passed five times alone: the watcher imports the file that the test wrote once more, and the equal model counted as another.

**After it**, the same counts (evaluations; Java; Kotlin; trees; indexes). At the base every row was 1/1/1 for both servers, one tree, one index.

| Change | Evaluations | Java | Kotlin | Trees | Indexes |
| --- | --- | --- | --- | --- | --- |
| None, other file stamps, five file events | 1 | 0/0/0 | 0/0/0 | 0 | 0 |
| Health alone (fails, then the same) | 2 | 0/0/0 | 0/0/0 | 0 | 0 |
| Label alone | 1 | 1/0/0 | 1/0/0 | 1 | 1 |
| Dependency or Java option | 1 | 1/1/1 | 1/1/1 | 0 | 1 |
| Source root, output folder | 1 | 1/1/1 | 1/1/1 | 1 | 1 |
| A link with nothing new | its own 1 | 0/0/0 | 0/0/0 | 0 | 0 |

An output folder still costs Java a file and a request that say the same: another folder is another disk.

**Times** in ms from an accepted import until all has settled, median (range) of three paired trials on 2026-12-26, with stand-in servers (`ReloadMeasurementTests`):

| Clone | Case | Base | Now |
| --- | --- | --- | --- |
| jadx, 26 modules | equal import | 228 (215 to 253) | 141 (135 to 219) |
| jadx | a dependency more | 229 (225 to 234) | 298 (297 to 355) |
| dubbo, 117 modules, Java alone | equal import | 3,079 (3,053 to 3,136) | 433 (427 to 485) |
| dubbo | a dependency more | 3,035 (3,023 to 3,167) | 3,366 (3,287 to 3,462) |

A real change is slower by 69 and 331 ms, beside an import of 5.6 and 12.1 s. The reason is the look at the disk (95 ms for 5,156 files, 380 ms for 9,661), without which a skipped request would lose a jar or class rewritten in place. The comparison takes 1 and 7 ms, the check of where paths lead 54 and 129 ms. Opening and importing are within their ranges.

**Added by the review.** One "dirty" state in `WorkspaceImportSession` says that a build file was written which the model is not known to have; only an accepted import that missed nothing ends it. A model with such a write is kept as an older one, so the next opening reads the build. Files that either build tool names whether or not they are there are looked at before the evaluation (`BuildInputWatcher.NamedAnyway`); a file first named by it that cannot be proved costs one evaluation more. A build that writes the same input in four imports in a row, with equal models, is taken to write it itself. An import stopped after a write leaves the model stale. A previewer starts once its files were read, a moment later than before.

### Phase 16 — Retire compatibility paths and validate release

- [x] Repeat the phase 7 call-site inventory. Remove duplicate storage, old import branches, test switches and migration-only code once all reads are accounted for. Retain documented compatibility at persisted and external interfaces. Ensure projections can be rebuilt from accepted inputs alone.
- [x] Repeat the phase 0 measurements, including peak memory and teardown after repeated link cycles. Update `docs/development.md`, `docs/jdks-and-project-structure.md`, `docs/validation/jvm-backends.md` and outstanding `docs/todo.md` entries. Record exceptions and release blockers explicitly.
- **Exit** — Full suite and applicable external acceptance checks pass on the combined revision. Verify rollback with older caches and saved configurations on a disposable copy. Update status to Implemented and move this file to `docs/archive/plans/` in the last commit only after all cutovers and demos are complete.

#### Phase 16 decisions (written before its code)

**The inventory of phase 7, repeated** at `1b9ae8d1`. The main finding: no importer gives a module source roots or a classpath of its own. The host's answer and the cache go through the same place, which passes both empty, so every "no sets, then the module's own" branch served models that tests make by hand.

| Old path, store, switch or migration | Who reads it | Persisted or external | Decision and reason |
| --- | --- | --- | --- |
| A module's own `SourceRoots` and `Classpath` beside those of its sets, and their entries in the comparison | Given by tests alone | No | **Remove** the store. Both stay as views of the sets. Tests get a real `main` set |
| "No sets" branches in file ownership, source scan, class bridge, form and FXML previews, target outputs, Explorer, Run Tests, Project Structure | Models made by hand | No | **Remove**, in one change with the store |
| Main's classpath by the first set *named* `main`, its outputs by the set's *key* | Launch, debug, test, previews | No | **Remove** the first. They differ where another Maven execution's set is called `main`: the classpath was then another set's. A failing test first |
| `JvmClasspath` from three strings, `HasKotlin`'s second look at the roots, `HostTargetEvaluated` | Tests | The wire message stays | **Remove** |
| `ResetKotlinBridge`, `RunningFor`, `DefaultKotlinBaseUri`, `AttachedConsoleLinks` | Nobody | No | **Remove** |
| The Java projection of before phase 5 (`LegacyJdtProjection`) and the older ownership rules, both in tests | Two parity tests | No | **Remove**, once their answers for every fixture are pinned in files made at the base |
| `sourceSet: "main"` accepted for a module that has no sets | Saved configurations | Yes | **Keep**: refusing it at once would change what a user sees. Its comment is corrected |
| `sourceSet`, `owner` and `JavaHome` of a launch configuration, `project.json` schema 1, `"."` and `":"` for the root, modules found by the name a person uses | Launches, MCP, dialogs | Yes | **Keep**: documented compatibility |
| Clearing what m2e, Buildship and earlier caches left | State folder | Yes | **Keep**: it cleans a user's disk |
| A set's own compiler and JDK beside its compilation's; labels beside typed keys | Editor, Java projection, words | Protocol 6, cache 13 | **Keep**: the first is how a set of no known compilation would be compiled, the others are labels |
| Branches for a session without links | Session, commands, MCP, servers | No | **Keep**: a standing decision, pinned by the `Unlinked*` tests |
| The Kotlin server's own import (`Idea`, `NoBuild`) | IntelliJ's projects, folders with no build | No | **Keep**: not dead. No enabling flag is left |
| Computed views (`Failed`, `MainClasses`, `Tasks`, a module as a whole in MCP, reports and Project Structure), reads over every module by class name | Many | MCP's fields are public | **Keep**: one store, computed |
| Hooks by which tests hold a race; pins of older values; variables of the measurements and of a chosen host | Tests, tools | Some in the docs | **Keep**: none selects an old path |
| Older host protocols, a stock Java import | None found | No | Nothing to remove |
| A run of the current file found by the listed mains; names in Java's problems by folder; four entry points of tested logic (`ContextsThroughLinks`, `AffectedSets`, `HolderIn`, `Projects`); `JvmLaunch.Command` from a snapshot; `LaunchCommandParityTests` and the dumps that write a pin anew; `McpProxy.TellEnding` | As named | The last, a file beside the sockets | **Not sure**, so kept until proven unused |

**What became of "not sure".** Removed, as proven unused: the run of the current file by the listed mains (a source folder behind a junction has its set all the same), `McpProxy.TellEnding` with its reader (no version ever wrote the file), and `JvmLaunch.Command`, whose callers were all tests and which is a test helper now. Kept: names in Java's problems by folder, as they can differ while a newer model is on its way; the four entry points and the dumps, as tests go through them.

**Corrected while it was done.** A *failed* module was refused with `sourceSet: "main"` already; the branch that stays serves modules that were read and have no sets. The rule for the main set is one, `JvmTarget.SetOf`, for the view, the target, previews and `SourceSet(name)`. An execution's set called `main` is passed by its key from the gutter and by an agent. A test selection that names a set the module no longer has is refused. Retained modules come back from the cache though an unrelated included build moved.

**Faults found on the way, mended with a test each**: a build whose import the close ended said "Build failed"; signposts that cancelled their own counts, kept an early empty outline, or never asked again after a timeout (now three tries); a stash opened as the list was read again lost its files; a windowless test could take the UI thread from the next one; a stopped program's folder was still held as the folder closed, as Windows tells of an end before it lets go; a stopped import of a written build said "Current" for a moment.

**Rollback, shown on a disposable copy** with a built `1b9ae8d1`: a project with two links, five launches, three runs, a JDK choice and trust was written by each version and read, changed and saved by the other. 692 and 930 lines of what they say are the same, no import was needed, nothing was lost. Protocol 6 and cache 13 stay. Files as 0.6.3 wrote them open here (pinned); what 0.6.3 does with ours was read in its code and is in to do.

**Rebuilt from accepted inputs alone.** Classpath queries, Kotlin's projection, launches and Project Structure need the snapshot, the disk and the JDK table. Java's needs, besides, the classes compiled of other languages, which are made by a build and not read. A snapshot from the cache differs from the live one by its `Generation`, by arguments withheld as secret, and by how retained modules are named.

**Nothing asked.** No removal changes what a user sees, drops a format or a setting, or gives up a guarantee. The one classpath that changes was wrong.

## Execution guide

### Review priorities

Use one implementer and one independent reviewer per phase. Keep small mechanical edits with the phase owner. Delegate a separate task only when the time saved justifies briefing and reviewing it.

- **A and B** — Challenge identity collisions, out-of-order cache writes, file ownership and classpath ordering. Check Java behavior against the baseline.
- **C through E** — Trace one setting from the build through the workspace to its consumers. Test both permitted and forbidden symbol access, including after reload.
- **F and G** — Check trust revocation, ambiguous targets, unlinking during import and incremental updates against a clean rebuild.

### Minimize context without losing evidence

1. **One task packet.** Give the implementer the five invariants, the exact phase, the relevant contract paragraphs, the previous handoff and a short file shortlist. Read current definitions and tests on demand. Avoid forwarding the chat, whole plan, past reviews, archived plans and full logs. For example, extract phase 1 with the command below.
2. **One vertical change.** First make a small failing example or parity test. Change producer, mapping, consumer and contract tests together where needed. Keep unrelated cleanup separate. Share no writable checkout between simultaneous writers. Use isolated worktrees for independent sessions, fast-forward clean work back to main and remove finished worktrees.
3. **Use tools for comparisons.** Normalize and compare fixtures mechanically. Return only counts, the first divergent context, changed order or fields and the local report path. Put long logs in ignored artifacts. Preserve reproduction commands, tool versions, failures and skipped tests. Never shorten the actual test matrix to fit a prompt.
4. **Limit coordination.** Aim for 150–250 words of handoff, up to 300 words of implementation summary and a findings-only review. These are reporting targets. Expand for unresolved risks. Avoid repeated whole-repository surveys. Reread a changed definition when necessary.
5. **Calibrate after A.** Record input/output tokens when available, elapsed time, retries, blocking defects and verification time per accepted phase. Compare like work. If repeated input dominates, narrow file context. If retries dominate, improve the fixture and strengthen the first pass. If builds dominate, reuse passing results on identical inputs. Never assume a fixed token saving or lower review quality to meet a budget.

```sh
plan=docs/archive/plans/2026-12-21-workspace-model.md
sed -n '/^### Phase 1 —/,/^### Phase 2 —/{ /^### Phase 2 —/!p; }' "$plan"
sed -n '/^## Five Wayfarer Engineering Invariants/,/^## UI, Visuals/{ /^## UI, Visuals/!p; }' AGENTS.md
```

### Ready-to-use prompts

**Start a batch** — This is the request to the orchestrator. Change the batch and range for subsequent threads.

```text
Use orchestrate-plan on docs/archive/plans/2026-12-21-workspace-model.md.
Execute batch A only, phases 0–2 sequentially. Read the contracts, A and the
execution guide. Use the batch review priorities. Preserve the current
Java and Kotlin production startup behavior. One implementation and one fresh
review per phase. Commit each phase, run fast with touched classes at intermediate
boundaries and full once on the final combined inputs. Do not push. Record the
batch handoff and stop before B. Report any unverified acceptance requirement.
```

**Send to an implementer or reviewer** — Prepend the five invariants verbatim from AGENTS.md to each expanded packet. Fill in the brackets. Use the same brief for review, including the original scope and any prior objections.

```text
Plan docs/archive/plans/2026-12-21-workspace-model.md, phase [N, exact title].
Base [SHA]. Goal [observable outcome]. Exclude [later phases and unrelated work].
Relevant contract [short extract]. Entry files [paths]. Known failure [repro].
Implement only this phase. Exercise [positive case] and [negative case].
Inspect affected selection, add missed classes and run the focused check.
Leave changes uncommitted. Return changed files, evidence, skips and risks.
```

```text
Read-only independent review of phase [N] against [same brief and exit criteria].
Inspect status, staged and unstaged diffs and new files. Check each invariant.
Try to disprove [phase-specific failure case] and inspect actual test evidence.
Return numbered blockers with file, line, failure mode and fix, then optional
nits. State any missing evidence. Do not edit files or repeat the full suite.
```

Use a new reviewer against the actual edited checkout after the writer stops. If the reviewer cannot see it, supply the complete patch including new files against the stated base. A review of an untouched checkout is invalid.

- **No blockers** — Run the phase gate and commit.
- **One to five localized blockers** — The integrator fixes them and reruns the affected check. Focused re-review only for changes to architecture, trust or data-loss guarantees.
- **More than five or structural rework** — One strong fix pass using the numbered list, then a focused review of the changes. If still blocked, record the unresolved gate. Avoid repeated general reviews.
- **Stalled or rate-limited delegate** — Call `task_cancel` on its exact task ID, confirm cancellation, inspect status, diff and untracked files, then replace or take over. Do not start a second writer while the first is running.

### Verification and measurement

Use [development instructions](../../development.md). Start in a trusted checkout. Inspect the selection and run one appropriate check per step. Example for phase 1, replacing classes as each phase requires:

```sh
python3 tools/test.py affected --dry-run
python3 tools/test.py affected --class ProjectHostTests --class WorkspaceImportTests
```

For changes to the JVM helpers, also exercise their own tests at the protocol or tooling gate. On headless Linux with JavaFX use `xvfb-run -a python3 tools/build-jvm-host.py --test`. At an intermediate phase boundary run one combined check, for example `python3 tools/test.py fast --class ProjectHostTests --class WorkspaceImportTests`. At the last phase in each batch the integrator runs `python3 tools/test.py full` once instead of a redundant fast run. No simultaneous full runs. Require zero build warnings and a passing `NoPassengerInUiTests`. Resolve failures immediately per AGENTS.md. Do not lower existing acceptance thresholds.

**External acceptance** — Configure prerequisites before the relevant check. Enable them on the integrated run when practical. Otherwise use focused runs with the required classes. A class filter alone cannot enable a skipped test.

| Evidence | Setup and comparison |
| --- | --- |
| Language servers | Install supported JDT LS and Kotlin LSP, record versions, set `WAYFARER_LANGUAGE_ACCEPTANCE=1`. Run `LanguageServerModelTests`, `KotlinClassBridgeTests` and applicable new tests. Exercise one successful and one forbidden resolution for each scope. |
| Real builds | Use trusted disposable pinned clones under `WAYFARER_REPOSITORIES` and set `WAYFARER_JDTLS_HOME` if needed. Run `RealRepositoryTests`. Start with jadx, Guava, Spring Boot and a Maven reactor such as Dubbo, then the available full matrix before release. Check per-repo reports under `artifacts/test-results/repositories/`. Never clean a user's checkout. |
| Debug and teardown | For launch changes configure `WAYFARER_DEBUG_ACCEPTANCE=1` with the required JDKs. Check wrapper, arguments, working directory, breakpoints, process exit and handle release. |
| Performance | Compare the same hardware, revisions, JDKs, server versions and dependency caches. Use fresh IDE state for cold runs and the same state for warm reopens. Take three paired trials per representative case and report median and range, including first correct navigation, process counts and peak memory. Separate downloading from import. |
| Decision | Require no lost supported capabilities, unapproved diagnostic changes, stale overwrites or unintended evaluations. Investigate sustained median time or memory regression above 10% and outside baseline variation before promotion. This is a proposed investigation threshold, not an existing project guarantee. Record results for slower as well as faster cases. |

### Handoff and rollback

After each phase mark its evidence in the handoff. After each batch summarize below and update status. Include the last **implementation** SHA when known, or use the phase commit subject to avoid a self-referencing commit. Preserve only durable decisions in the plan. Keep local measurements and large diffs out of Git.

```text
Batch / phases / base / last implementation commit
What now works and which path remains authoritative
Tests run, outcomes, skips and external evidence paths
Contract or schema changes, migration and rollback point
Open blockers, exact next phase and first files to read
```

If a gate fails, keep the prior production consumer active. Fix the smallest failing case. If rollback is necessary, revert the affected phase and dependent changes in reverse order, keeping user edits intact. Invalidate incompatible IDE caches and reconstruct them under trust. Never roll back by editing the user's project or silently launching a second importer.

## Batch record

| Batch | State | Evidence and next step |
| --- | --- | --- |
| A | Done | Phases 0–2, reviewed once each. Full suite passes. See the handoff below. |
| B | Done | Phases 3–5, reviewed once each. Full suite passes. See the handoff below. |
| C | Done | Phases 6–7, reviewed once each. Full suite passes but for one timing test that passes alone. See the handoff below. |
| D | Done | Phases 8–9, reviewed once each. The export works on Gradle and Maven, nothing in production uses it. Full suite passes but for two tests that pass alone. See the handoff below. |
| E | Done | Phases 10–11, reviewed once each. The Kotlin server is given Wayfarer's model on Gradle and Maven, multiplatform and Android among them, and evaluates no build. Projects IntelliJ builds itself stay on the server's own import. See the handoffs below. |
| F | Done | Phases 12–14, reviewed once each, 15, 25 and 15 blocking findings, all answered. Runs, debug, profile, tests, Gradle tasks, dependency edits, MCP and both language servers follow the owner of what was picked. Links are made, reloaded, cancelled, trusted and unlinked in Project Structure, the Build window and by commands. See the handoffs below. |
| G | Done | Phases 15–16, reviewed once each, 13 and 7 blocking findings, all answered. An import that changes nothing asks no server and draws nothing again. A module has one store of roots and classpaths, its sets, and every projection is rebuilt from a kept model and the disk alone. See the record below. |

### Handoff from batch A to batch B

**Batch / phases / base / last implementation commit** — A, 0–2, base `0577b18e`. Phase 0 is `7774ce52`, phase 1 `3f8194a3`, phase 2 the
commit "Publish an import's model, watcher and cache together".

**What works, and what remains authoritative**

- `EffectiveContexts` in the tests dumps a snapshot, or the Java server's projects, as lines and names the first that differs. Take a dump
  before a change and compare after it. `tools/measure-workspace.py` repeats the timings in `docs/validation/jvm-backends.md`.
- Owners, builds, modules and source sets have keys (`WorkspaceKeys.cs`). References carry `Target`, or `Unresolved` with a reason and no output.
  String ids stay what people, saved configurations and the build's command line use. IntelliJ modules that share a name take their `.iml` path as id.
- `WorkspaceImportSession` alone accepts, watches, writes and tells. An importer's `EvaluateAsync` returns a candidate and changes nothing.
- `JdtWorkspaceModel` still reads string ids and guesses by output, on purpose: its projects are the same as at the base. Phase 5 owns that change.
  Kotlin starts and imports as before.

**Tests** — The last full run, in four processes after one build, passed 2,369 of 2,476 with 99 skipped and 8 failed, all in one profiler
test helper that read an option's quotes. With it fixed every profiler class passed again, which makes 2,377; the suite was not run whole
after that last edit to a test. Zero warnings. The Java and Kotlin servers' acceptance tests of the import classes passed at each phase. The
skips are other platforms', pictures', installed servers' and the ones below. Logs and TRX files are in `artifacts/test-results/`, dumps and
timings in `artifacts/workspace-model/`.

**Contract, migration, rollback** — Host protocol 3, answers of at most 128 Mi characters at both ends. Cache 9, where any other version is a
miss. Extra Maven executions have set keys `execution:<id>`. Phases are undone in reverse order, 2 before 1, and the cache then rebuilds itself.

**Open, none blocking phase 3**

- Skipped tests that state the build's behaviour, each with an entry in `docs/todo.md`: Maven profiles turned on are not active in the import,
  `add-source` below `target` is not marked generated, and IntelliJ tests lack the tests of the modules they use. **Phase 3 reads Maven's
  effective executions, so settle the first of these there or before.**
- Modules an unreadable Maven POM lists beside its own folder (`../core`) leave the model until it is repaired.
- Compiler arguments that look secret are left out of the cache, and such a model is evaluated at each open. A short secret under an ordinary
  name is not recognized (`Secrets.cs`). Phase 3 keeps ordered arguments, so it has to keep to this rule.
- 1,104 of Elasticsearch's references stay unresolved (its own `testArtifacts` capabilities). Phase 4 decides on them by unambiguous output.
- A warm Gradle open took 10 ms (9–11), against 6 (5–6) before. Not tried: Gradle 8.0–8.2, an answer near the limit, macOS and Linux.
- `tools/build-jvm-host.py --test` and one Maven profiling test do not run on Windows, before this batch either (`docs/todo.md`).

**Next** — Phase 3. Read first `WorkspaceSnapshot.cs`, `WorkspaceKeys.cs`, `JvmCompilerSettings.cs`, `HostProtocol.cs`, then `Compiles.java`,
`Targets.java`, `WayfarerModelBuilder.java` and `IdeaEvaluator.java`. Protocol 4 and cache 10 if the wire changes.

**Calibration** — One implementer, one review and one fix pass a phase.

| Phase | Implementer's tokens, fixes included | Implementing / fixing | Review findings |
| --- | --- | --- | --- |
| 0 | 448,000 | 71 / 23 min | 7 |
| 1 | 542,000 | 43 min / not known, a usage limit fell in it | 8 |
| 2 | 479,000 | 41 / 48 min | 10, two of them declined in part |

Findings, not reading, cost the second pass: ambiguous names (1) and interleavings (2) were in the brief, and still found by the reviewer.
For phase 3 list the ambiguous and the missing cases of each producer in the brief, with a failing test for each before the code.

### Handoff from batch B to batch C

**Batch / phases / base / last implementation commit** — B, 3–5, base `30312f15`. Before phase 3, `9c824846` turned on the Maven profiles chosen
for a project in its import, which settles the first of batch A's skipped reproducers. Phase 3 is `e7739a39`, phase 4 `82400323`, phase 5 the commit
"Make the Java server's projects of the compilations and queries".

**What works, and what remains authoritative**

- `JvmModule.Compilations` holds each compile the build runs, over the sets it takes, with options, ordered arguments, provenance (declared,
  effective, inferred, unknown) and JDK. Its sources are Gradle's JavaCompile tasks, every effective Maven compiler execution, and IntelliJ's main and
  test. Kotlin compilations have unknown options. `JvmSourceSet.Compile` names a set's own compilation. A set's compiler and JDK, and a module's roots
  and classpaths, are derived from them and are compatibility views.
- `WorkspaceQueries` (`snapshot.ReadyQueries`, `PrepareQueriesAsync`) answers `ContextsFor`, `Context` and `DependentsOf` without the disk. It is built
  once per snapshot on a pool thread the session owns. A path is taken as given, and made canonical only on a miss through `ContextsThroughLinks`. An
  output has one identity whatever path names it, and an entry is taken for a set's classes only where one set owns it. What was observed on disk
  (`JvmObserved`) is kept apart from the import.
- The Java server's projects are made of those (`JdtWorkspaceModel.cs`). Its compile JDK is `JvmModule.CompileHome`. The old projection lives on only as
  `LegacyJdtProjection` in the tests, and `JavaProjectionParityTests` compares the two over the fixtures. Listed differences, each tested:
  1. A reference's set is the one its key names.
  2. A module's build is its key's: another build's jar links to that project, a shaded jar of the same build is the jar.
  3. An output two sets declare is a plain folder.
  4. Names stay unique when ids repeat.
  5. Other languages' classes go to the set of their key.
  6. Among sets of one rank, the first by key owns a shared folder.
  7. An entry with coordinates at one set's output is that set.
  8. The order of nested exclusions.
  9. An output named through a link.
- Still by string id, the build and launch paths: `JvmBuild`, `JvmLaunch`, `GeneratedSources.Missed`. Phase 6 owns them, phase 7 the IDE and MCP reads.

**Tests** — The full suite on the combined revision, after one build, in six processes: 2,456 passed, 98 skipped and none failed, zero warnings. The skips are other platforms', pictures', installed servers', acceptance tests left off and the tracked reproducers. Each phase passed the fast suite plus its classes. The JVM host's own tests passed after phase 3 (54), with the Compose
previewer left out (`docs/todo.md`). The language servers' acceptance tests passed in phase 5 (102 of 102, `WAYFARER_LANGUAGE_ACCEPTANCE=1`).
`RealRepositoryTests` on fresh clones: jadx 0 errors before and after its build, and dubbo 538 before and 0 after. The other eight were not run.
Dumps of the eight fixtures are equal to the old projection. jadx and dubbo give identical projects. Elasticsearch differs in 8 of 952 projects: 5 by
difference 2, and 3 that lose a duplicate the old projection had. Logs and dumps are in `artifacts/workspace-model/phase{3,4,5}-*` and
`artifacts/workspace-model/batch-b/` (briefs, reviews, fix lists).

**Contract, migration, rollback** — Host protocol 4 and cache 10 (phase 3). Phases 4 and 5 change neither. Undo in reverse order, 5 before 4 before 3,
and the cache rebuilds itself. Reverting phase 5 alone restores the old projection; its oracle in the tests is the same code.

**Open, none blocking phase 6**

- Left from reviews, predating batch B:
  - Gradle's `tasks()` realizes every task to read its group.
  - There are no compilations where a project has no `SourceSetContainer`.
  - A conventional task whose sources `setSource` replaced keeps its set.
  - Toolchain provisioning is possible through the own-task code paths.
  - IntelliJ's adapter passes `-source/-target` for Java 8 and earlier, while the compilation says release, Inferred.
  - Project names that collide take the hash in import order.
  - A cross-build jar links to its project even if it differs from it (Gradle's substitution).
- Phase 5's queued Kotlin class refresh takes the latest snapshot and drops a stale result. That is not tested, and obsolete class folders are not cleared.
- `docs/todo.md`:
  - "Maven import: generated folders…" needs Maven's evaluated build directory on the wire, and changes Java's projects.
  - "Gradle compile tasks of no source set" needs each task's folders and patterns on the wire.
- Warm reopen of jadx: 25–29 ms at the base, 34–49 ms after phase 3, 28 ms (27–31) after phase 4. The Elasticsearch index takes 1.07 s, and its reverse index
  0.88 s, both off the window's thread. 0 of Elasticsearch's 1,104 unresolved references are settled by an unambiguous output: phase 4 chose not to guess.

**Next** — Phase 6. Read first `JvmBuild.cs`, `JvmLaunch.cs`, `MavenBuildPlan.cs`, `JunitTestDiscovery.cs`, `App/ProjectSession*.cs`, then
`WorkspaceQueries.cs` (`Context`, `ContextsFor`) and `JvmCompilation.Selector`. A Gradle compilation's selector is its build-tree path, null where two
would be alike. IntelliJ's test compilation has none.

**Calibration** — One implementer (Opus), one Codex review (`gpt-6.3-astra`, high) and one fix pass by the same implementer a phase. Tests ran in
groups at once: Gradle's importers in one process, the rest in five.

| Phase | Implementer's tokens, fix included | Implementing / fixing | Review findings: blocking, fixed / declined |
| --- | --- | --- | --- |
| 3 | 594,000 | 55 / 35 min | 15: 11 / 4 |
| 4 | 524,000 | 78 / 34 min | 9: 7 / 2 (one moved to phase 5, then left) |
| 5 | 459,000 | 80 / 32 min | 7: 5 / 2 |

Reviews found what the briefs had not listed: interleavings and the window's thread in phase 4, cancellation and late snapshots in phase 5. For phase 6,
list for each request (run, test, debug, profile) the stale, cancelled and untrusted cases in the brief, with a failing test for each.

### Handoff from batch C to batch D

**Batch / phases / base / last implementation commit** — C, 6–7, base `740080f2`. Phase 6 is `a114010d`, phase 7 the commit "Ask one rule which module and set a file is of".

**What works, and what remains authoritative**

- `JvmTarget` is what a build, run, debug, test, profile, preview or hot reload is of: module, set, compilation, the tool's selector and task, JDKs, outputs and runtime classpath, resolved once in one snapshot. `Check` asks
  cancellation, trust and revision again on the thread that starts the process. A command Wayfarer made of the old model is refused if it would differ now, a build tool's own only where its target is gone or ambiguous.
- A name, main class or test class that several modules or sets have is refused with the candidates. `JvmLaunchConfiguration.SourceSet` and `TestSelector.SourceSet` say which. Older saved configurations without one run as they did.
- `JvmFileOwners` is the one rule for a file's module and set, with or without the snapshot's answers: a compilation takes it, the deepest folder, production main, key. The editor, Tests, Explorer, Project Structure and MCP use it. The window's thread never makes
  the answers nor waits for them, and `ProjectSession.AnswersReady` puts right what was said before.
- `SourceScan` holds the looks through sources: off the window's thread, cancellable, bounded (50,000 files, 1 MB each), each file contained by its canonical path.
- [The reads left on compatibility views](2026-12-21-workspace-model-reads.md), each with its reason and the phase that removes it.
- Kotlin is as before: its compilations have unknown options, and its server imports the project itself.

**Behaviour that changed on purpose**

- A file of no module, in no set or left out by a pattern runs nothing, and says why. It ran the first module's tests before. Run Tests in a module without tests says so too.
- Tests of a custom Gradle set run by the task of the set's name, and are refused where the build has none. Debugging gives Gradle the task, so another `Test` task it depends on is not suspended.
- Hot Reload of a main outside the main set is refused. An IntelliJ module is not compiled into a folder another module writes to.
- Project levels that differ, or are not known, are said as "Mixed: …" or unknown, and the MCP number is then null. The new MCP fields are additive: `languageLevels`, `levels`, `unresolved`, `older`, `module`.
- Edits worked out for several files (rename, quick fixes, Optimize Imports over a folder) wait for a whole model, and are refused if the model or a file changed since. Replace in Files and edits of the project's structure are not held back.
- The operation begins before it waits for an import, so `IsRunning` is true during that wait and Stop ends it.

**Tests** — The full suite on the combined revision, after one build, in seven processes: 2,653 passed, 109 skipped, one failed, zero warnings. The one
(`ExplorerTests.TreeShowsTheFolder…`) is a disk look in the background that did not land in 10 s under that load, in code the batch did not change, and its class passed alone three times. Phase 6's gate was the fast suite plus its classes: 1,924 passed, 53 skipped, and one failure of
the same kind (`Passenger053PortTests`), which passed alone. `WAYFARER_DEBUG_ACCEPTANCE=1` passed after phase 6 (67 of 67) and again on the final code together with `WAYFARER_LANGUAGE_ACCEPTANCE=1` (79 passed, one skipped as not for Windows): wrapper, arguments, folder, breakpoints,
process exit and handles, and the import, Kotlin class and MCP tests with the real servers. Command lines of 813 requests over the fixtures differ from the base in two ways, both meant: Gradle's test debugging names its task, and Hot Reload of a custom set is refused.
Phase 7 also took the other non-test sets' folders from the form and FXML previews' roots. All 610 fixture files keep their module and set. The tests of phase 7 were mostly written with or after the code; those of its fixes were in the main seen to fail with the fix undone.
The other skips are other platforms', pictures' and the tracked ones. Briefs, reviews, fix lists, reports and logs are in `artifacts/workspace-model/batch-c/`.

**Contract, migration, rollback** — Host protocol 4 and cache 10, unchanged. `sourceSet` in a saved launch configuration is written only where it is set, and older files load. Undo phase 7 before phase 6.

**Open, none blocking phase 8**

- `docs/todo.md` has three new entries, all older than this batch: previewers started and written to on the window's thread, the designers' class lookup there, and two folder listings there. A fourth fault found here, Base Symbols from Kotlin on Windows, is fixed by `75bc9da5`.
- Kotlin mains and tests in files of other names are not seen as shadowing. Debugging the whole project's Gradle tests suspends each test task. A main class renamed during its own compile fails in `java`.
- Results name a module by its id, so two modules of one id are shown under it and neither is marked. Phase 13 gives reports an owner.
- Not covered by a test of its own: the containment checks at the edit and save of an FXML controller, a closed file that changes while a rename is worked out, and a rename across Java and Kotlin with the real servers.
- `RealRepositoryTests` was not run in this batch, as neither phase changes what the Java server is given.

**Next** — Phase 8. Read first `WayfarerModelBuilder.java`, `Targets.java`, `Compiles.java`, `Protocol.java`, then `HostProtocol.cs`, `JvmCompilerSettings.cs` and `JvmCompilation` in `WorkspaceSnapshot.cs`, and "Kotlin server: give it Wayfarer's model" in
[the to-do list](../../todo.md). The wire changes: protocol 5 and cache 11. Kotlin's compilations exist already with `Unknown` said, so fill those in rather than add a second kind. Keep to `Secrets.cs` for free arguments and plugin options.

**Calibration** — One implementer (Opus), one Codex review (`gpt-6.3-astra`, high) and one fix pass a phase. The fix pass ran the new and touched classes only, and the orchestrator ran the gate once.

| Phase | Implementing / review / fixing / gate | Of it waiting on builds and tests: implementing / fixing | Review findings: blocking, fixed / declined |
| --- | --- | --- | --- |
| 6 | 69 / 8 / 22 / 18 min | 51 min, partly worked beside / 10 min | 18: 18, four of them in part / 0 |
| 7 | 54 / 8 / 31 / 31 min | 31 min, 12 worked beside / 18 min, some worked beside | 16: 16, three of them in part / 0 |

- Fixing took 22 and 31 minutes against 32–35 in batch B, and its waits 10 and 18 against 19–23.
- The implementer of phase 7 ran out of context in its fix pass, about 11 minutes in, after some 796,000 tokens on the phase. A fresh one finished it in 20 minutes from the numbered list. For phases of this size start the fix pass with a fresh implementer and the list.
- The full run took 16.5 minutes after its build, set again by the Gradle group (991 s, without `JavaModelTests`, which passes beside it in 462 s). The other five ended in 12–13 minutes. Seven processes slow each other, so one more would not help.
- Each review found cases the brief had not listed. In phase 6: the last moment before a start, and work left running after its file or trust went. In phase 7: links, excluded files, and an answer given for a model that was replaced since. For phase 8 list absent, unsupported and explicitly empty for every Kotlin option of each
  producer, with secrets and sizes, and a failing test for each.

### Handoff from batch D to batch E

**Batch / phases / base / last implementation commit** — D, 8–9, base `4892e7be`. Phase 8 is `199a036a`, phase 9 the commit "Prove the Kotlin server on Wayfarer's model".

**What works, and what remains authoritative**

- `JvmCompilation.Kotlin` (`JvmKotlinSettings`) says how the build compiles Kotlin: versions, target, opt-ins, arguments, compiler plugins and their options, friends, generated folders, Java outputs. `SourceOf(option)` is null for one that nothing sets, else
  declared, effective, inferred, unsupported by this plugin version, or unknown because it could not be read, with the reason in `Unknown`. It is read in the one import, of Gradle's tasks, Maven's executions and IntelliJ's files. `KotlinArgument` alone takes kotlinc's arguments apart.
- Friends are what the build passes. A test set sees no internals for being a test.
- `KotlinWorkspaceModel.cs` makes kotlin-lsp's `workspace.json` of a snapshot, with a gap for everything it cannot tell; `Tellings` has every setting, and a test walks the enum. `KotlinWorkspaceExport.cs` writes it while the session still has that model
  (`WorkspaceImportSession.Hold`), in a folder of its own (`KotlinExportFolder.cs`). `KotlinServerModel.cs` asks the server for one model at a time and says which it answers by.
- **Only tests use the export.** The Kotlin server still imports the project itself, and what both servers are told at start and reload is pinned by value (`TheIdeGivesTheServersWhatItDid`).

**What the server (271.3588.0) does, which decides phase 11's design** — the details are in [to do](../../todo.md#kotlin-server-give-it-wayfarers-model-2026-12-17).

- No build is evaluated with Wayfarer's model, by exact counts on Gradle and Maven. By itself it evaluates one at each start.
- `intellij/reloadWorkspace` takes a changed file in 1–3 s and keeps unsaved text, so no restart is needed. Its answer is the same for a file it refused: only `intellij/workspaceImportState` tells.
- After a file it refuses it has no model at all and does not import by itself. Give it the last good one again and show the problem. A key it does not know is refused, so try each new server release.
- With no file at the start it answers by the model of an earlier session. Source folders made later need a new export (`Awaited`).

**Tests** — The full suite on the combined revision, after one build, in seven processes: 2,839 passed, 116 skipped, two failed, zero warnings. Both passed alone three times, in code the batch did not change: the recording written as a program is stopped, which has a time limit
(`JvmProfilingIntegrationTests.StopProgram…`), and a refactoring cancelled by an agent (`McpPhase4Tests.RefactorDescribes…`, a race in the test, [tracked](../../todo.md)). Phase 8's gate: 1,791 passed, 33 skipped, none failed; the JVM host's own tests 65 passed, the Compose previewer left out.
With the real servers (`WAYFARER_LANGUAGE_ACCEPTANCE=1`) on the same build: 314 passed and one skipped, as no JVM older than 21 is installed, over 17 classes with the exit classes of both phases. `RealRepositoryTests` on fresh clones: jadx 0 errors before and after its build, on phase 9 before its fix pass;
dubbo 538 before and 0 after, on the final code. The other eight were not run, nor `WAYFARER_DEBUG_ACCEPTANCE`, as no launch changed.
Dumps of the eight fixtures differ from the base in Kotlin's lines alone. The Go to Declaration and first problems of both ways are in [the validation notes](../../validation/jvm-backends.md): Wayfarer's model was slower in no pair of trials.
The tests of both phases were mostly written with or after the code; faults put in on purpose were then seen to fail them, not each one. Briefs, reviews, fix lists, reports and logs are in `artifacts/workspace-model/batch-d/`.

**Contract, migration, rollback** — Host protocol 5 and cache 11 (phase 8); an older cache is evaluated again. Phase 9 changes neither. Undo phase 9 before phase 8.

**Open, none blocking phase 10**

- **Blocks the cutover:** projects IntelliJ builds itself. Their files name no default for the versions and target, nor the jars of IntelliJ's own compiler plugins.
- **Not seen:** a living server without the format (271.2085.0 has expired, so it is refused by version before a start); a Maven set of its own without an association; a server on an IntelliJ project; evaluations when jadx is reloaded;
  the Gradle DSL of a Kotlin plugin before 1.8 on a real plugin, and KSP.
- A late `publishDiagnostics` of the old model with the same text version cannot be told from a new one. The rule is in `KotlinServerModel.Shows`, and `JvmLanguageClient` does not have it yet.
- A Gradle Kotlin import now resolves the compiler plugins' classpath, so a first import may download those jars. A generated folder that the build ties to the compile by `dependsOn` alone is taken for a hand-written one.
- Not known, and said as unknown: a JDK given to one Kotlin task, the JVM default mode where `kotlin-dsl` rewrites it, and options that a Maven compiler plugin Wayfarer does not know adds.

**Next** — Phase 10. Read first `KotlinCompiles.java` of `gradle-model`, `WayfarerModelBuilder.java`, `JvmKotlinSettings.cs`, `KotlinWorkspaceModel.cs`, `KotlinExportProjects.cs` and `KotlinWorkspaceModelTests.cs`. The host's plugin check is `org.jetbrains.kotlin.jvm` alone and a compilation's target is `jvm` alone at both
ends of the wire. Probe the server's own export of a multiplatform and an Android project before the design: `implementedModuleNames`, `dependsOnModuleNames`, `isHmppEnabled` and `targetPlatform` are where the format has them.

**Calibration** — One implementer (Opus), one Codex review (`gpt-6.3-astra`, high) and one fix pass by a fresh implementer a phase.

| Phase | Implementing / review / fixing / gate | Of it waiting on builds and tests: implementing / fixing | Review findings: blocking, fixed / declined |
| --- | --- | --- | --- |
| 8 | 33 / 6 / 40 / 9 min | 13 / 17 min | 14: 14, three of them in part / 0 |
| 9 | 90 / 5 / 77 / 41 min | 69 / 52 min, 23 and 24 of it timings | 13: 13 / 0 |

- Tokens: phase 8 took 516,000 and 585,000, phase 9 497,000 and a fix pass that a usage limit ended as it was done. No implementer ran out of context.
- The full run took 16.3 minutes with its build, set by the Gradle group (976 s). `KotlinWorkspaceModelTests` takes 249 s with the real server.
- Phase 9's gate is the batch's: the full run 17, the servers' acceptance 13 and dubbo 10 minutes.
- `RealRepositoryTests` needs dubbo alone: beside jadx it passed the ten minutes without a finished test after which the runner ends a run.
- Each review found what the brief had not listed. In phase 8: a failed read shown as a default, provenance against its value, secrets in messages, identity by a shared output path. In phase 9: assertions that an empty answer passes, a session let go of and taken again, timings of unequal starts.
  For phase 10 list for each target and variant what a wrong or missing selection must look like, and a positive control beside every "does not see".

### Handoff from phase 10 to phase 11

**Base / commit** — `504afb7e` / "Import multiplatform and Android variants for the Kotlin server". Host protocol 6, cache 12: older caches are evaluated again.

**Works** — `JvmModule.Platforms` has targets, Kotlin source sets with their edges and libraries, and of Android every variant's name with the selected one's contents. It is apart from what production reads, which `ProductionView` pins from the base's own code. The variant asked for is `androidVariant` in `.wayfarer/project.json`, then `lsp.android.variant` or `LSP_ANDROID_VARIANT`, then the server's rule. A library has the variant its users resolved, or none with a reason. `KotlinWorkspaceModel` projects it; every row of `KotlinVariantTests` passes on the real server (271.3588.0; Kotlin 2.4.20, Android plugin 9.5.3, platform 36). **Only tests use it.**

**Phase 11 is unblocked** for Gradle and Maven. Projects IntelliJ builds itself still are not.

**Watch in phase 11**
- Once, after a faulted reload, a published diagnostic was not the new model's. Cause unknown, no test covers it: `KotlinServerModel.Shows` may let a late one through.
- Problems of platforms do not make a cached model stale: read `Platforms.Problems` and `IsRetained`.
- Unread variants beside other Kotlin replace the file without that module, with a gap.
- Generated folders and `R.jar` are `Awaited` with their tasks.

**Not verified** — Kotlin/Native, `wasmWasi`, multiplatform with an Android target, older Android plugins, isolated projects; several owners of a set and ambiguous artifacts by hand-made models only; the cost to plain JVM builds, read from the code.

**Tests** — Full: 2,926 passed, 122 skipped, two failed under load, each passing alone three times ([to do](../../todo.md)). Acceptance: 352 passed, two skipped. jadx: 0 errors before and after its build. Host: 75 passed.

**Calibration, phase 10** — From start to the end of the gate 4 h 50 min: probe 37, import 18 + 30, projection 40, review 6 (server tests beside it, 18), fixing 26 + 41 + 36, gate 41 minutes. The review found 16 blocking, 16 fixed, some proven in part as above.

| Agent | Calls | Context, average / peak | Cache reads |
| --- | --- | --- | --- |
| Probe | 55 | 194k / 277k | 10.4M |
| Import, continued | 30, 42 | 255k / 401k, 251k / 326k | 7.3M, 10.2M |
| Projection | 43 | 285k / 379k | 11.9M |
| Fixing import, continued | 33, 54 | 263k / 365k, 226k / 306k | 8.3M, 12.0M |
| Fixing projection | 43 | 290k / 372k | 12.1M |

Batch D had 58–81 calls and 20–29M reads an agent: here 72M in all over seven. No agent ended below the 250k aimed at, so give each less. The full run took 18.7 minutes with its build, acceptance 20, jadx 2.4.

### Handoff from phase 11 to phase 12

**Base / commit** — `36acaaca` / "Give the Kotlin server Wayfarer's model". Host protocol 6, cache 13. Rollback: revert that commit alone; a cache of 13 is then evaluated again.

**Works** — `KotlinModelLifecycle`, one a session, writes each accepted model, has the server read it, and gives the last one it took again where it refuses one. `KotlinModelRoute` decides who is given one: IntelliJ projects and folders with no build are not, and the tip says so. Answers carry their model and text (`JvmAnswerMark`); what writes needs the newest. One evaluation cold, none by the server, none on a warm cache.

**Server** — 271.3588.0 expired during the phase. 271.4960.0 is the default now and ends about 2027-01-09. What it does otherwise is in [to do](../../todo.md#kotlin-server-give-it-wayfarers-model-2026-12-17): above all, it calls every file clean until its first look is over.

**Phase 12 meets**
- `WorkspaceSnapshot` has one `Root`, `BuildSystem` and `BuildFile`, read in some 35 files. `JvmOwnerKey` is made in `HostProtocol.cs` alone.
- `WorkspaceImportSession` is epoch, generation, watcher and cache of one root, made once in `ProjectSession`. A `ModelHold` orders models of one session only, and the Kotlin lifecycle relies on it.
- `Workspaces.java` takes `pom.xml`, then Gradle's files, then an `.iml`; a folder with none is refused.
- `WorkspaceTrust` trusts a whole repository, and tells of changes on any thread.

**Tests** — The full suite with the real servers (271.4960.0) in one pass: 3,150 passed, 79 skipped, 17 failed; each of the 17 passed after it at a lower load, two with a corrected version pin, twelve with longer limits, three as they were. That pass was too much for one machine: run the servers' classes apart from the suite. jadx: 0 errors before and after its build; dubbo passed before the last fixes. Host: 75 passed.

**Not verified** — Two windows on one folder; `R.jar` made through a run configuration; projects whose first look takes over two minutes; memory; the server's own Maven import (skipped, to do).

**Calibration** — Steps 21, 28, 24, 29 and 63 minutes, review 7, fixing 24, 29 and 49: eight agents, 25–56 calls, 207–272k average and 268–359k peak context, 71M cache reads. The review found 18 blocking: 16 fixed, two in part. A usage limit ended the session before its gate was read; the new server then showed two faults more.

### Handoff from phase 12 to phase 13

**Base / commit** — on `a530929e`, "Compose independent builds behind the session". Host protocol 6, cache 13. Rollback: revert that commit alone.

**Works** — `LinkedImports` (`ProjectSession.Linked`) has the opened root's `WorkspaceImportSession` (`Own`) and one a link, gives them turns, and publishes one `LinkedWorkspace` with a `WorkspaceSlice` an owner: key, snapshot, health. Nothing in production links anything.

**Phase 13 meets**
- Every reader has the opened root's snapshot alone (`ProjectSession.Snapshot`; null for a container, `WhyNoBuild` says why).
- `ModelHold` orders one session's models; the Kotlin lifecycle relies on it. A slice's `Key` is null where the build is unknown.
- `TestSelector`, `JvmLaunchConfiguration`, `JvmBuildRequest` and `TestCaretTarget` name a module by id.
- Two links whose models share a third build conflict, the later one losing.

**Limits** — A link's type is the one `Workspaces.java` would take. Closing with links waits up to 15 s. What stays as it was without links, and two windows on one list: [to do](../../todo.md).

**Tests** — Full suite: 3,341 passed, 146 skipped, 1 failed (`KotlinVariantImportTests.TheConfigurationCacheAndParallelProjectsChangeNothing`, multiplatform). Real servers apart: 555 passed, 3 skipped, 1 failed (`RelatedSymbolsTests`, too late an answer). jadx: 0 errors. dubbo was cut off beside another session's run. **Open:** alone, that test passed and `AMultiplatformModuleIsReadBySourceSetAndTarget` of the same class failed: its Gradle daemon disappeared. Cause unknown. The other failure and dubbo were not judged again.

**Not verified** — Two evaluations that both await their merge (turns forbid it); a folder swapped between the last look and the build tool's own read; Linux and macOS.

**Calibration** — Steps 11, 35, 21, 26 and 52 minutes, review 5, fixing 30, 26, 34 and 23, gate 83: nine agents, 21–36 calls, 172–276k average and 227–360k peak context, 68M cache reads. The review found 15 blocking: all fixed.

### Handoff from phase 13 to phase 14

**Base / commit** — on `2f4b112b`, "Route linked builds end to end". Host protocol 6, cache 13. Rollback: revert that commit alone; `linked-gradle-runs.json` then lies unread, and launch files of links are refused as in no project.

**Works** — One way in: `WorkSelection` to `LinkedImports.SelectedAsync` to `SelectedBuild` (snapshot, `Now`, `WhyNotEdit`). `SelectionOwners` resolves names, `OwnerName` labels them. Each server has one projection of all owners. Unlinked behaviour is pinned to the base's values.

**Phase 14 meets**
- `LinkAsync`, `UnlinkAsync`, `ReloadAsync(owner)`, `Standings` and `Labels` are there; no user can reach them.
- Project Structure opens on a link only from its module's row. The missing-JDK banner knows the opened build alone.
- With links, a damaged `gradle-runs.json` blocks Run until it is mended; closing with links may wait 10 s for a command to end.
- Refresh Problems rereads the opened build alone. All limits: [to do](../../todo.md).

**Changed without links** — Stop pressed as a debug's compile ends starts nothing now.

**Tests** — Full: 3,780 passed, 152 skipped, 1 failed. Real servers: 617 passed, 4 skipped, 3 failed. jadx and dubbo passed. Two failures were races in new tests, mended after the run and green with their class; the signpost timing and `RelatedSymbolsTests` pass alone.

**Not verified** — Linux and macOS; two real windows at once; a real previewer losing trust; the wrapper in `LanguageServerModelTests` (it starts none).

**Calibration** — 22 agents: 17 step parts of about 15–40 minutes where not interrupted; review 11; fixing 25, 18, 16, 22, 37; gate 81. 14–66 calls, 127–295k average and 170–398k peak context, about 112M cache reads.

### Handoff from phase 14 to phase 15

**Base / commit** — on `65b553f9`, two commits: `ed702589`, "Expose linked builds and their status", and `525ac1df`, "Hold every linked build to a kept refusal". Rollback: revert both, the later one first; kept links stay in their list, and phase 13's code goes on reading them. Refusals given to one link then no longer hold it.

**Works** — One state for all surfaces: `LinkedBuildsState` over `LinkedImports.Statuses`; rows are keyed by the link's instance. `CancelAsync(owner)`, `WorkspaceTrust.TrustAlone`/`DeclineAlone`. Page, dialogs, strip, seven actions, JDK banner and Refresh Problems follow it.

**Phase 15 meets**
- `LinksChanged` tells of progress too; `FollowLinks` passes over what only begins or ends an import.
- A cancelled import gives back the model's freshness with links alone; without, the base's.
- Limits: [to do](../../todo.md).

**Changed without links** — Page "Linked Builds", and "Link Build…" and "Linked Builds…" in File.

**Tests** — Full, twice: 3,913 passed and 2 failed, then 3,915 and 1; 152 skipped. Real servers: 619 passed, 1 failed, 4 skipped. jadx and dubbo passed. Two causes mended after they showed: Reload All passed over a build whose reload was ending; a test read a file held by another process. The others pass alone: a folder held after its program was killed, a Gradle daemon that vanished. After the last mend, in a test, its class ran, not the suite.

**Not verified** — Linux and macOS; a screen reader; two real windows writing at once; the system's folder dialog; a program run to its end on the model from before a broken POM (Maven refuses the POM).

**Calibration** — 11 agents: 7 step parts of 7–25 minutes, 4 for fixing of 11–25; review 7; gate 81, second full run 29. 27–36 tool calls, 130–209k average and 160–280k peak context, 32M cache reads.

### Handoff from phase 15 to phase 16

**Base / commit** — on `525ac1df`, "Skip what an import does not change". Host protocol and cache version as before. Rollback: revert that commit alone; a kept model is read by both.

**Works** — `WorkspaceChanges.Between` compares two revisions; `WorkspaceDisk` says what the disk had. An equal import leaves the very snapshot, so what is kept by reference stands. `WorkspaceImportSession.Taken` counts imports, a model's `Generation` does not; one from the cache has 0.

**Phase 16 meets**
- Both servers still take a whole model; neither has a proven delta.
- `WorkspaceChangeTests` is the oracle: a new kind of change belongs in it, and a new field of the snapshot in the comparison's table.
- Limits: [to do](../../todo.md), among them the bridge's unbounded walks.

**Changed without links** — A stop after a write leaves the model stale; a previewer starts a moment later.

**Tests** — Gate: full 4,387 passed, 2 failed, 155 skipped; real servers 743, 5, 4; jadx and dubbo passed. Two causes mended, in the product and in a test. Two failures under load pass alone. The signpost test fails after others at the base too: in to do. Full again: 4,388 passed, 1 failed, a race in a test, mended; then its class ran, not the suite. The real servers did not run again after the last product change, two names in a list.

**Not verified** — Linux and macOS; Kotlin's guard of trust by mutation; `time.sh` past a missing trial.

**Calibration** — 19 agents, two sessions, a usage limit between; steps 10–40 minutes; review 6; fixing 45 and 170; gate 90, second full 34, timing 15.

### Record of phase 16

**Base / commit** — on `1b9ae8d1`, "Keep one store of a module's roots and classpath". Host protocol 6 and cache 13 as before. Rollback: revert that commit alone; both versions read each other's files.

**Works** — `JvmModule.SourceRoots` and `Classpath` are views of the sets. `ProjectionRebuildTests` makes every projection again from a kept model. `JvmPins` compares Java projections and file owners with files made at the base. `TeardownMeasurementTests` links and unlinks ten times.

**Tests** — At the base: full 4,387 passed, 2 failed, 155 skipped; real servers 746, 2, 4. Three of the four were run again alone and passed; the signpost test was not. At the end no full run was without a red test. The last two, on the same product code: 4,455 passed, 1 failed, 157 skipped, and 4,454, 2, 157; three different tests, each of which passes alone, and none of them failed at the base. Real servers 752 passed, 2 failed, 4 skipped, the first two below; jadx and dubbo passed, their clones unchanged.

**Measured** — three pairs of eight cases against the base, in [the validation](../../validation/jvm-backends.md#measured-after-the-shared-workspace-model) with phase 0's figures. Two medians are over 10 %, each inside the base's range: Java's first navigation on reopening Maven (7.9 against 7.1 s, +12 % over twelve pairs, no cause found in the code) and Kotlin's first warm declaration on Gradle (+18 % over nine). Handles, threads, hosts, watchers and folders are flat from the second cycle of linking and unlinking to the tenth.

The whole gate ran twice, as the first one led to repairs in the product; no product code changed after the second, and the full suite ran once more on the tree of the commit.

**Known failures under load** — each passes alone: the signpost test's 500 ms limit, `RelatedSymbolsTests.JdtLsAndKotlinLspGoAcrossJavaAndKotlinOnTheMavenFixture`, `NewProjectTests.AllGeneratedStarters…` (a generated service not ready in time) and, once in ten runs, `JavaModelTests.ChangesOutsideTheEditorReachTheServer` (Windows still held a library of the ended Java server), and in the last full run `KotlinModelLifecycleTests.WhereNothingIsWrittenTheServerKeepsWhatItHas` (a model of 9,000 libraries, 4 s alone, not made within 30) and `DiagnosticsDelayTests.TheEditedLinesWaitRunsOutAndNoneHoldsItLongerThanTheFile` (it looks within a wait of 100 ms); both 14 of 14 after it, eight of them beside 20 busy processes.

**Not verified** — Linux and macOS; Kotlin's guard of trust by mutation; 0.6.3 itself run on newer files.

**Calibration** — 15 agents, 4 to 79 minutes each, some 38M tokens read from the cache, contexts 106–193k on average and 282k at most. The review took 9 minutes, after a wait of three hours for its usage limit; measuring 85, 60 and 45; a full run 35, real servers 45, jadx and dubbo 13. A repair of the test rig broke a test that no focused run had: the gate found it.
