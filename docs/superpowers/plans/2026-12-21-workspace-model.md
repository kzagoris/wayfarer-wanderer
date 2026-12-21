# One workspace model for code insight, build and run

**Status:** Proposed on 2026-12-21 against `f1e149c`. No implementation phases started.

**Outcome** — For a file, Wayfarer can explain which compilations include it, which symbols each can see, which JDK and options apply, and which build supplied them. Editing a build updates those answers consistently across Java, Kotlin, Project Structure, run, tests, debug and MCP. Linking an unrelated project cannot put its classes on the file's classpath.

**Start with A.** A and B deliver a useful single-build refactor even if Kotlin or linked builds take longer. Use the [execution guide](#execution-guide) for model selection, prompts, checks and handoff. Each numbered phase is independently testable and ends in a commit. Each row is a fresh thread.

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
- [Java import decisions](../../archive/plans/2026-12-16-one-java-importer.md), [build fidelity cases](../../archive/plans/2026-12-16-exact-build-model.md) and [Kotlin constraints](../../todo.md) remain in force. Reuse their fixtures and failure cases. Keep JDT stock import disabled even when the extension fails.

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

- [ ] Extend `Tests/WorkspaceImportTests.cs`, `CompilerSettingsTests` and `LanguageServerModelTests`. Reuse copies of `tests/fixtures/jvm/{gradle,maven,idea,gradle-layouts,maven-layouts}`. Add a small deterministic test-only dump of effective contexts. Normalize temporary prefixes and volatile IDs only. Preserve path order and duplicate entries.
- [ ] Cover custom tests, test-only dependency leakage, generated files before/after a build, mixed Java/Kotlin, profiles, IDE module scopes, conflicting JDK and release, included builds and a broken sibling. Assert both presence and absence of symbols. Keep known discrepancies as named reproducers with expected build behavior.
- [ ] Record tool versions, fixture revisions, cold import, warm reopen, first correct navigation, host call count, server-triggered build evaluations, peak memory and diagnostic differences. Keep raw reports in ignored `artifacts/workspace-model/` and a short reproducible summary in `docs/validation/jvm-backends.md`. Use the measurement protocol below.
- **Exit** — Repetition yields stable normalized results. An intentionally reordered classpath or leaked test library fails the comparison. No production changes. Record missing external prerequisites explicitly.

### Phase 1 — Carry build identity across the host protocol

- [ ] Inspect `Host/host/.../Workspaces.java`, `Protocol.java`, the three evaluators, `gradle-model/.../WorkspaceAction.java` and `maven-model/.../Targets.java`. Emit build records, ownership and explicit project/output references. Preserve the existing public selector strings for task execution and saved configurations.
- [ ] Extend `Jvm/HostProtocol.cs` and `WorkspaceSnapshot.cs` with typed keys and validation. Detect collisions and dangling references before publication. Report ambiguous references, never bind by basename. Validate a missing target differently from a malformed protocol reply.
- [ ] Update both protocol versions together from v2 for incompatible changes, all affected `Host/protocol/*.json` examples, Java `ProtocolExamplesTest`, C# `ProjectHostTests` and cache version from v7. Repeat this compatibility check on every later wire change. Bound line reads before allocation in `ProjectHost.cs` and the corresponding host readers. Size limits from phase 0 large cases, test oversize, truncation and cancellation.
- **Exit** — `WorkspaceImportTests` proves distinct stable IDs after reorder, duplicate names, nested composites and buildSrc. Bad versions fail clearly. Old caches miss safely. Renaming a display label leaves identity intact.

### Phase 2 — Publish accepted imports and caches together

- [ ] Today `ProjectHostImporter.ImportAsync` writes before `WorkspaceImportSession` calls `KeepingWhatFailed` and `State.Accept`. Reproduce the race with a controlled importer and barriers. Return a candidate with its cache payload. Give the session sole responsibility for accepting, watching and persisting accepted results.
- [ ] In `WorkspaceSnapshotState.cs`, `WorkspaceModelCache.cs`, `BuildInputWatcher.cs` and `App/ProjectSession.cs`, serialize final publication per workspace. Prepare expensive work outside the critical section. Order cache writers, use unique temporary files and atomic replacement, recheck authorization before rename and clean abandoned files. Cache failure must leave the accepted live view usable.
- [ ] Keep last complete data on partial failure, mark it stale on reopen and force evaluation. Include model version, effective JDK choices, profile and relevant settings fingerprints alongside file stamps. Recompute derived tasks and main classes after module replacement, including record copies. Bound cached reads and handle corrupt or foreign files.
- **Exit** — `WorkspaceImportTests`, `ProjectTrustTests`, `MavenProfilesTests` and new deterministic tests cover late success after cancellation, newer success first, failure then repair, two writes finishing backwards, trust revocation and reopen. No stale cache resurrection, watcher leaks or notifications from old sessions.

### Phase 3 — Represent compilations and option provenance

- [ ] Extend `Jvm/WorkspaceSnapshot.cs`, `JvmCompilerSettings.cs`, `HostProtocol.cs` and the Java producers. Introduce compilation records and explicit source membership. Initially adapt existing Java sets with evidence of a compile. Preserve source-only sets and mark missing Kotlin information unknown.
- [ ] Read Gradle's effective JavaCompile inputs, Maven's effective compiler executions in `Compiles.java` and IDEA levels and scopes in `IdeaEvaluator.java`. Preserve distinct executions over identical roots where the current importer drops them. Retain ordered arguments safely. Resolve release precedence, preview, encoding, processors, JPMS flags and pattern filters once.
- [ ] Keep module root and main/test classpath properties as derived compatibility views with characterization tests. Preserve Maven siblings, profiles, native task names and configured entry points for execution.
- **Exit** — `CompilerSettingsTests`, `BuildJdksTests`, `WorkspaceImportTests` and new `CompilationModelTests` distinguish JDK 21 with release 17, test overrides, multiple releases over one root, disabled versus unspecified processing and an unknown option. No new build calls.

### Phase 4 — Index files and dependency scopes

- [ ] Add a revision-bound query module in `Jvm`. Index canonical roots, IDs, output owners and reverse references once. Store ordered entries separately from reverse indexes. Respect case rules, nested exclusions, missing directories, shared sources, resource folders and symlink aliases.
- [ ] Move generic source-output resolution out of `JdtWorkspaceModels.SourceOutput` into shared handling with `GeneratedRoots.cs` and `GeneratedSources.cs`. Replace `WorkspaceSnapshot.Has` internals. Preserve failed-module membership. Refresh observed generated files and bridge outputs without changing imported declarations.
- [ ] Resolve explicit references first. Use output matching only when unambiguous. Preserve packaged/shaded JARs, cycles, test JAR classifiers and dependency order. Do not expand transitive dependencies beyond what the build exposes.
- **Exit** — New `WorkspaceQueryTests` plus `GeneratedSourcesTests` compare indexed results with a simple fixture oracle, including overlapping roots and cyclic references. Repeated queries do no directory walks. Verify prior captured views are unchanged after refresh.

### Phase 5 — Switch Java to the shared contexts

- [ ] Compare old and candidate projections in tests from identical captured inputs. In `Jvm/JdtWorkspaceModel.cs` replace ID parsing, output ownership guesses and shared JDK decisions. Select a deterministic Java context when Eclipse needs one project for a shared file. Report unsupported alternatives.
- [ ] Keep Eclipse-specific behavior local, including restricted runtime entries, module-path translation, Lombok, processor versus generated-folder selection and Kotlin class bridging. Exercise `JvmLanguageClient.Model.cs`, `LanguageClassBridge.cs` and `Jdtls/WorkspaceModel.java`. Preserve ServiceReady ordering, session guards and apply-before-open.
- [ ] Compare effective server projects, ordered classpaths, navigation and diagnostics before and after add/remove, build and reload. Delete the old projection once parity passes. Keep a test oracle for intentional differences.
- **Exit** — `JavaModelTests`, `KotlinClassBridgeTests`, `LanguageServerModelTests` and real-repository probes pass. No stock import, duplicate generated types, test leakage, repository metadata writes or unexplained diagnostic regressions. Revert this consumer commit if parity fails after integration.

### Phase 6 — Route builds and launches through explicit targets

- [ ] In `JvmBuild.cs`, `JvmLaunch.cs`, `MavenBuildPlan.cs`, `JunitTestDiscovery.cs` and `App/ProjectSession*.cs`, resolve each request once to an owner, native selector, compilation, JDK, ordered outputs and runtime dependencies. Validate revision and trust again before starting the process.
- [ ] Thread that selection through debug, tests, profiling, forms, FXML and Compose. Keep wrapper-specific build plans, Maven reactor ordering and IDEA compilation. Never feed an Eclipse-only dependency into a launch. Preserve legacy saved selectors when unique and explain ambiguity otherwise.
- **Exit** — `GradleLaunchSelectionTests`, `LaunchJdkTests`, `ProjectBuildTasksTests`, `JunitTestDiscoveryTests`, `JvmDebugSessionTests` and `FormCompilerTests` prove custom main, test runtime, class shadowing, JDK and working directory agree with the selected build. Check the actual process arguments using existing launch fixtures.

### Phase 7 — Migrate IDE and MCP reads

- [ ] Audit `JvmProjectStructure.cs`, `App/EditorWindow.{Semantics,Tests,Explorer,RefreshProblems}.cs`, `ProjectStructureDialog.Modules.cs`, `App/Mcp/WayfarerTools*.cs` and preview paths for flattened classpath or first-matching-root assumptions. Migrate by query, preserving existing public MCP fields and limits.
- [ ] Report mixed language levels as mixed where appropriate. Show option origins only when known. Keep stale data readable with diagnostics and preserve `ProjectSession.IsWhole` guards on destructive workspace edits. Recheck file containment independently in MCP and editors. Keep UI updates on Avalonia's thread.
- **Exit** — `ProjectStructureTests`, `ProjectStructureDialogTests`, `ExplorerTests`, `McpIdeTests`, `McpBuildTests` and `McpHardeningTests` agree on shared/generated files, unknown owners and stale state. Inventory remaining compatibility reads with a reason and removal phase.

### Phase 8 — Capture Kotlin JVM settings during the existing import

- [ ] Add internal Kotlin contributors beside Gradle `WayfarerModelBuilder.java` and Maven `Targets.java`. Inspect configured compile tasks and effective Kotlin plugin executions. Isolate plugin-version differences and absent plugins. Reuse shared project and dependency inputs. Do not execute compile tasks merely to inspect them.
- [ ] Carry language/API versions, JVM target, opt-ins, plugin classpaths and options, ordered free arguments, friend visibility, generated roots and associated Java outputs through both protocol ends. Model missing, unsupported and explicitly empty values distinctly. Never grant friend visibility just because a set is a test.
- [ ] Characterize IDEA-only Kotlin projects and existing server support. Read supported project settings or record the gap as a cutover blocker. Keep the production Kotlin server unchanged.
- **Exit** — New `KotlinImportTests` and `ProjectHostTests` cover Maven profiles, Gradle custom sets, plugins absent/present, conflicting Java/Kotlin targets and test access to internal declarations. Assert one owner evaluation for the new contributors and no Kotlin work for Java-only projects.

### Phase 9 — Prove the Kotlin export before enabling it

- [ ] Pin the installed server version in the test report. Reproduce the `exportWorkspace` experiment from `docs/todo.md`. Capture small sanitized examples on disposable projects. Compare semantic fields after normalizing volatile paths and IDs. Preserve dependency order, visibility, source roles, platforms and plugin settings.
- [ ] Add an internal Kotlin projection beside `JdtWorkspaceModel.cs`. Write bounded JSON atomically to private per-session state. Test `initializationOptions.projects` with a JSON project under an isolated server harness. Keep experimental output out of user repositories and the production startup path.
- [ ] Test edit, dependency add/remove, generated output change, cancellation, invalid file and server upgrade. Probe whether the running server can reload safely. If restart is required, restore unsaved buffers and versions, cancel old requests and suppress stale diagnostics. Keep indexes and transient exports on separate retention policies.
- **Exit** — New `KotlinWorkspaceModelTests` plus `LanguageServerModelTests` demonstrate completion, go to declaration, internal access and diagnostics on both JVM build systems. Instrument wrapper and tooling invocations to detect hidden evaluation. Record old versus new cold and warm timings. No production cutover here.

### Phase 10 — Cover multiplatform and Android variants

- [ ] Add small Gradle fixtures for common and JVM sources, shared dependencies, expect/actual navigation, a second target and Android debug/release plus a flavor with different generated sources. Use the supported plugin and SDK matrix recorded in the test report. Probe the reference server first.
- [ ] Capture actual target/compilation membership, refinement edges, platform libraries, selected variant, generated directories and boot classpath. Preserve mutually exclusive variants. Reuse the build's selected/default variant when known. Report unresolved selections. Avoid evaluating all combinations eagerly.
- [ ] Compare the server export and observable behavior for each case. Test changing the active variant removes the previous classpath. Exercise a missing SDK, offline dependencies and unknown plugin version with useful diagnostics.
- **Exit** — New `KotlinVariantTests` and the phase 9 harness show no lost supported contexts. If the format, tooling or SDK cannot establish parity, keep phase 11 blocked and record exact missing evidence. This phase covers editor import, excluding Android packaging and device tooling.

### Phase 11 — Give Kotlin the accepted model

- [ ] Change `JvmLanguageConfiguration.cs`, `JvmLanguageClient.cs`, `JvmLanguageSession.cs`, `JvmLanguageServers.cs` and `App/EditorWindow.LanguageServers.cs` to initialize from the accepted export. Apply the phase 9 reload or restart decision. Guard every reply by session, revision and document version.
- [ ] Test trusted warm restore, changed profiles, concurrent builds, server replacement, closed folders and malformed exports. Show a concrete problem on rejection. No silent second import. A failed refresh retains a compatible prior view clearly marked stale. Test each newly downloaded server version against the format.
- **Exit** — Run the complete phase 8–10 matrix, including IDEA where supported, with actual servers. One trusted cold owner evaluation, zero duplicate server evaluations and no repeat on a valid warm cache. Verify no loss of buffers or navigation. Update the Kotlin entry in `docs/todo.md` only with evidence. Roll back the cutover commit as a unit if required.

### Phase 12 — Compose independent builds behind the session

- [ ] Introduce a private versioned link registry in IDE state. Default to the existing root and current selection precedence in `Workspaces.java`. Store canonical identity, relative location when possible and explicit build type. Distinguish an independent link from a Gradle included build or Maven child already covered. Support a container folder without its own build.
- [ ] Make `ProjectSession` coordinate one import session, watcher set, cache key and health record per independent owner. Start with serialized evaluations. Merge into the latest workspace revision, sharing unchanged immutable slices. Reject conflicting claims rather than silently merging duplicate canonical roots. Reference-count shared host lifetimes. Introduce no UI yet.
- [ ] Discovery only proposes candidates. A link never grants trust. Recheck canonical paths and trust on restore, evaluation and every execution. For the first release limit links to roots within the opened trusted workspace. Keep external source/library references read-only under existing rules. Revocation cancels work and detaches projections.
- **Exit** — New `LinkedBuildTests`, `WorkspaceImportTests` and `ProjectTrustTests` run the two-core example, independent refresh failures, nested composites, alias duplication, symlink escape, simultaneous refresh completion, restart, unlink during import and close. A broken owner never erases a healthy one.

### Phase 13 — Route linked builds end to end

- [ ] Carry owner identity into saved run and task configurations, test discovery, profile selection, debug, MCP target lookup, project tree and dependency edits. Preserve older unique selectors on load. Reject ambiguous legacy selections with the candidate builds listed. No implicit cross-build dependency by matching coordinates or names.
- [ ] Qualify server project identities and outputs. Use a single workspace projection where compatible. Isolate incompatible server settings per owner only with demonstrated need and bounded lifetime. Test cross-build navigation with a real declared dependency and its absence. Reapply combined Kotlin and Java views after unlink.
- **Exit** — `LinkedBuildTests`, `McpLaunchTests`, `TestRunAndDebugTests`, `LanguageServerModelTests` and `GradleTaskConfigurationTests` demonstrate selected wrapper, directory, JDK and classpath, including duplicate module names, differing JDKs and stale selections. Keep mixed Kotlin links unavailable until phase 11 passes.

### Phase 14 — Expose link management and sync status

- [ ] Use existing Project Structure and Build surfaces. Present side-by-side PNG alternatives for new layout choices before settling them. Include link, unlink, reload and cancel per owner, progress, failure reason, last successful state and active selection. Distinguish detaching a link from deleting files.
- [ ] Wire `App/EditorActions.cs`, `ActionRegistry`, `MainMenuPlaces.cs`, Find Action and concrete `WhyNot` reasons. Reuse import progress and guard callbacks against closed or replaced sessions. Refresh only the affected tree. Make inaccessible or untrusted links inert.
- **Exit** — `ProjectStructureDialogTests`, `ImportStatusTests`, `EditorWindowTests` and new linked-build UI tests cover keyboard access, cancellation, failed refresh, recovery and reopen. Record a short demo of linking, resolving duplicate targets, refreshing and unlinking using the run-wayfarer skill. Remove any temporary capture test.

### Phase 15 — Publish meaningful changes and skip redundant work

- [ ] Compare immutable revisions by stable IDs and semantic fields. Separate changes to roots, ordered dependencies, settings, outputs, health and display labels. Invalidate reverse dependents only for relevant scope changes. Include generated files and mixed-language outputs even when the import generation is unchanged.
- [ ] Coalesce bursts through existing watchers. Suppress identical server writes. Use the current complete apply for adapters lacking proven delta support. Retain full recomputation as an oracle and recovery path for incomplete change information. Measure before adding finer caches.
- **Exit** — New `WorkspaceChangeTests` compare incremental results with clean reconstruction across sequences of add, remove, reorder, rename, cancellation, failure, repair and unlink. A no-op causes zero projections, changing a single owner never evaluates unrelated builds, and full and incremental views agree.

### Phase 16 — Retire compatibility paths and validate release

- [ ] Repeat the phase 7 call-site inventory. Remove duplicate storage, old import branches, test switches and migration-only code once all reads are accounted for. Retain documented compatibility at persisted and external interfaces. Ensure projections can be rebuilt from accepted inputs alone.
- [ ] Repeat the phase 0 measurements, including peak memory and teardown after repeated link cycles. Update `docs/development.md`, `docs/jdks-and-project-structure.md`, `docs/validation/jvm-backends.md` and outstanding `docs/todo.md` entries. Record exceptions and release blockers explicitly.
- **Exit** — Full suite and applicable external acceptance checks pass on the combined revision. Verify rollback with older caches and saved configurations on a disposable copy. Update status to Implemented and move this file to `docs/archive/plans/` in the last commit only after all cutovers and demos are complete.

## Execution guide

### Model selection

These are recommendations from the T3 catalog checked on 2026-12-21 and the repository's [orchestration rules](../../../.claude/skills/orchestrate-plan/SKILL.md). They are not measured cost or speed rankings. Discover capabilities once per execution thread before delegating. Check provider, model and supported options. Respect explicit user choices. Report unavailable choices before changing them.

| Work | Implementer | One independent reviewer |
| --- | --- | --- |
| A, B and phase 15. Identity, cache races, classpath semantics, Java parity and deltas | `codex` / `gpt-6.3-astra`, `reasoningEffort=high` | `claudeAgent` / `claude-opus-5-5`, `effort=high` |
| C, D and E. Consumer semantics, JVM tooling, Kotlin parity and lifecycle | `claudeAgent` / `claude-opus-5-5`, `effort=high` | `codex` / `gpt-6.3-astra`, medium for a bounded consumer migration, high for new semantics, permissions or server lifecycle |
| F and phase 16. Trust, mixed targets, persistence and removals | `codex` / `gpt-6.3-astra`, `reasoningEffort=high` | `claudeAgent` / `claude-opus-5-5`, `effort=high` |
| Isolated mechanical work within an approved contract, such as fixture transcription, menu labels or report formatting | `claudeAgent` / `claude-sonnet-5-5`, `effort=medium`, or `antigravity` / `gemini-helium` | `codex` / `gpt-6.3-astra`, `reasoningEffort=medium` |

Use `gpt-6.3-astra` at medium for orchestration when coordinating work and checking evidence. Use high if the orchestrator must make architectural decisions or fix a race. Budget for one implementer and one fresh reviewer per phase. Do not add a separate planning or summarization delegate. The review column covers the whole phase, including mechanical work.

Keep a strong owner for each numbered phase. For a small mechanical edit, have that owner do it inside the phase. A separate delegate is worthwhile only when it saves more work than briefing and reviewing it. Never route compiler precedence, a test oracle, root authorization, lifecycle code or protocol changes to the mechanical tier. If only one strong provider is available, use a fresh independent review context with that provider when authorized.

### Minimize context without losing evidence

1. **One task packet.** Give the implementer the five invariants, the exact phase, the relevant contract paragraphs, the previous handoff and a short file shortlist. Read current definitions and tests on demand. Avoid forwarding the chat, whole plan, past reviews, archived plans and full logs. For example, extract phase 1 with the command below.
2. **One vertical change.** First make a small failing example or parity test. Change producer, mapping, consumer and contract tests together where needed. Keep unrelated cleanup separate. Share no writable checkout between simultaneous writers. Use isolated worktrees for independent sessions, fast-forward clean work back to main and remove finished worktrees.
3. **Use tools for comparisons.** Normalize and compare fixtures mechanically. Return only counts, the first divergent context, changed order or fields and the local report path. Put long logs in ignored artifacts. Preserve reproduction commands, tool versions, failures and skipped tests. Never shorten the actual test matrix to fit a prompt.
4. **Limit coordination.** Aim for 150–250 words of handoff, up to 300 words of implementation summary and a findings-only review. These are reporting targets. Expand for unresolved risks. Avoid repeated whole-repository surveys. Reread a changed definition when necessary.
5. **Calibrate after A.** Record model, effort, input/output tokens when available, elapsed time, retries, blocking defects and verification time per accepted phase. Compare like work. If repeated input dominates, narrow file context. If retries dominate, improve the fixture and strengthen the first pass. If builds dominate, reuse passing results on identical inputs. Never assume a fixed token saving or lower review quality to meet a budget.

```sh
plan=docs/superpowers/plans/2026-12-21-workspace-model.md
sed -n '/^### Phase 1 —/,/^### Phase 2 —/{ /^### Phase 2 —/!p; }' "$plan"
sed -n '/^## Five Wayfarer Engineering Invariants/,/^## UI, Visuals/{ /^## UI, Visuals/!p; }' AGENTS.md
```

### Ready-to-use prompts

**Start a batch** — This is the request to the orchestrator. Change the batch and range for subsequent threads.

```text
Use orchestrate-plan on docs/superpowers/plans/2026-12-21-workspace-model.md.
Execute batch A only, phases 0–2 sequentially. Read the contracts, A and the
execution guide. Verify live models once and route by risk. Preserve the current
Java and Kotlin production startup behavior. One implementation and one fresh
review per phase. Commit each phase, run fast with touched classes at intermediate
boundaries and full once on the final combined inputs. Do not push. Record the
batch handoff and stop before B. Report any unverified acceptance requirement.
```

**Send to an implementer or reviewer** — Prepend the five invariants verbatim from AGENTS.md to each expanded packet. Fill in the brackets. Use the same brief for review, including the original scope and any prior objections.

```text
Plan docs/superpowers/plans/2026-12-21-workspace-model.md, phase [N, exact title].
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
- **Stalled or rate-limited delegate** — Call `task_cancel` on its exact task ID, confirm cancellation, inspect status, diff and untracked files, then replace or take over. Follow the orchestration skill's authorized fallback choices. Do not start a second writer while the first is running.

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
| A | Pending | Begin with phase 0 at the current implementation baseline. |
| B | Pending | Requires accepted snapshot and cache tests. |
| C | Pending | Requires Java projection parity. |
| D | Pending | Requires compilation context contract. |
| E | Pending | Requires successful JVM export experiments. |
| F | Pending | See mixed Kotlin release condition above. |
| G | Pending | Requires completed consumer and link migrations. |
