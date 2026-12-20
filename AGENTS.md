# Wayfarer Wanderer — Agent Instructions

Canonical repository instructions for all coding agents (Claude, Codex, Gemini, Cursor, OpenCode, Copilot).

## Workspace & Git

- **Isolated worktrees for parallel work:** Independent or parallel sessions run in their own Git worktree (the T3 project default is `worktree`). Fast-forward merge cleanly back to `main` and remove the worktree when done. Push only when asked.
- **Never run two writing sessions concurrently in the same checkout.** Parallel sessions on a shared directory must be read-only (research, planning, auditing).
- **File hygiene:** Edit files with Read + Edit/Write tools. The repo uses LF line endings (`.gitattributes`), and comments/strings carry non-ASCII (`×`, `…`, `—`).
- **Commit messages:** Imperative subject line, followed by a **blank line** before any body or bullet list.

## Build, Test & JVM Host

Full reference (publish checks, acceptance matrix, test rig internals): [`docs/development.md`](docs/development.md).

```sh
# 1. Restore (locked mode against Passenger's nuget.config)
dotnet restore WayfarerWanderer.slnx --locked-mode --configfile vendor/passenger/nuget.config

# 2. Build (0 warnings — TreatWarningsAsErrors=true; auto-stages JVM host when missing)
dotnet build WayfarerWanderer.slnx -c Debug --no-restore

# 3. Fast tests while iterating (skips JVM/LSP + JvmTrustCollection; also name touched classes)
dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build --filter "Category!=JVM"

# 4. Full test suite (mandatory before push or at the end of multi-phase work)
dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build

# 5. Stage JVM host & previewers explicitly (once per clean worktree if using -p:WayfarerSkipJvmHost=true)
python3 tools/build-jvm-host.py
# With JVM helper tests (wrap with xvfb-run on headless Linux for JavaFX):
python3 tools/build-jvm-host.py --test
```

- **Zero-tolerance red-test rule:** If a test is red on `main`, fix it immediately (or `[Skip]` with a tracked `docs/todo.md` entry) before starting new features. Do not leave chronic failures for future sessions to re-diagnose.

## Vendored Passenger Copy

- `vendor/passenger` is a plain tracked folder pinned in [`vendor/passenger.json`](vendor/passenger.json), not a submodule. **Edit and commit Wayfarer changes in place**; never push back to Passenger.
- Adapted shell files in `src/WayfarerWanderer.App/Shell/` (and sibling `EditorWindow.*.cs`) carry provenance headers (`// From Passenger <sha> <path>, MIT ...`). Track drift with `python3 tools/import-passenger.py copies` and restamp ported files with `--restamp`.
- **Always read [`docs/passenger-triage.md`](docs/passenger-triage.md) before proposing or auditing Passenger ports** so already-declined items are never re-proposed. For upstream syncs, follow [`.claude/skills/passenger-sync/SKILL.md`](.claude/skills/passenger-sync/SKILL.md).

## Five Wayfarer Engineering Invariants

Front-load these into every implementation prompt and adversarial review:

1. **Canonical path containment & Workspace Trust:** Resolve symlinks and canonical paths before checking containment (`WorkspaceTrust`, source resolvers, MCP file/edit tools). Untrusted folders must refuse builds, runs, debug, profiling, tests, and terminal execution.
2. **Async lifecycle & UI-thread safety:** Guard save/close/cancel/workspace-switch races with generation or version checks; marshal all UI mutations to the Avalonia UI thread; never silently overwrite files changed on disk.
3. **Bounded streaming & memory limits:** Never use unbounded `ReadToEnd()` or unconstrained buffers on process streams, JFR/HPROF readers, LSP payloads, or huge/minified files.
4. **Cancellation & teardown hygiene:** Propagate `CancellationToken` into child processes, language servers, Gradle/Maven wrappers, and parsers. Closing a window must cancel background work and release every file/folder handle (`TestsLeaveNothingBehind`).
5. **Product & test constraints:**
   - Never show `"Passenger"` in user-facing UI (`NoPassengerInUiTests`).
   - Tests must never call `Task.Delay`, `Thread.Sleep`, or `Directory.CreateTempSubdirectory` (`tests/WayfarerWanderer.Tests/BannedSymbols.txt` — use `Wait.UntilAsync`, `Wait.ForAsync`, `TestFolders.Create`).
   - Every user-facing action is registered in `ActionRegistry`, placed in `MainMenuPlaces`, searchable in Find Action, and greyed with a concrete `WhyNot`.

## UI, Visuals & Skills

- **Seeing a UI change** (headless picture, feature demo video, or running window): [`.claude/skills/run-wayfarer/SKILL.md`](.claude/skills/run-wayfarer/SKILL.md).
- **Feature completion video (new features only):** When a thread or session finishes a **new user-facing feature**, record a short demo video (`.mp4`) showing the feature working end-to-end and embed it directly in your final reply (`![<Feature> demo](/abs/path/to/demo.mp4)`). Follow [`.claude/skills/run-wayfarer/SKILL.md`](.claude/skills/run-wayfarer/SKILL.md) (headless Avalonia frames + `python3 tools/demo-video.py`, or real-window capture only if headless cannot drive the flow). Keep videos under `artifacts/demo/` (gitignored) and delete any throwaway capture test before committing. Skip for bug fixes, refactors, pure backend/CLI/doc changes, or incomplete intermediate phases of a multi-phase plan.
- **Visual UI choices** go to the user as side-by-side mockup PNGs (e.g., HTML rendered via headless browser) so layouts can be compared visually before choosing. Non-visual technical options go directly in text.
- **Multi-phase orchestration:** Use [`.claude/skills/orchestrate-plan/SKILL.md`](.claude/skills/orchestrate-plan/SKILL.md) (risk-based model routing, max 2–3 review hops, cap 2–3 phases per thread, **mandatory `task_cancel` before swapping or taking over any stalled/rate-limited delegate**).
- **Finish state:** Respect the requested finish state (`commit` vs `commit+push`, `fast tests` vs `full suite`). Default when unspecified: commit cleanly on the current branch/worktree, do not push.

## Key Documentation & Plan Hygiene

- [`docs/development.md`](docs/development.md) — build, vendored Passenger commands, test rig, publish checks, JVM workflows.
- [`docs/passenger-triage.md`](docs/passenger-triage.md) — upstream Passenger sync ledger (`last-triaged-commit`, ported, deferred, declined).
- [`docs/todo.md`](docs/todo.md) — deferred work and known limitations.
- [`docs/jdks-and-project-structure.md`](docs/jdks-and-project-structure.md) — JDK and Project Structure reference.
- `docs/superpowers/plans/` — **active plans only.** Move finished plans to `docs/archive/plans/` as part of the feature's final commit. Finished handoffs live in `docs/archive/`.
