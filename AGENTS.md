# Wayfarer Wanderer — Agent Instructions

Canonical repository instructions for all coding agents (Claude, Codex, Gemini, Cursor, OpenCode, Copilot).

## Workspace & Git

- **Isolated worktrees for parallel work:** Independent or parallel sessions run in their own Git worktree (the T3 project default is `worktree`). Fast-forward merge cleanly back to `main` and remove the worktree when done. Push only when asked.
- **Never run two writing sessions concurrently in the same checkout.** Parallel sessions on a shared directory must be read-only (research, planning, auditing).
- **Worktree names:** leave "passenger" out of the folder name; `AgentConnectTests` fails on it (see `docs/todo.md`).
- **File hygiene:** Edit files with Read + Edit/Write tools. The repo uses LF line endings (`.gitattributes`), and comments/strings carry non-ASCII (`×`, `…`, `—`).
- **Commit messages:** Imperative subject line, followed by a **blank line** before any body or bullet list.

## Build, Test & JVM Host

Full reference (publish checks, acceptance matrix, test rig internals): [`docs/development.md`](docs/development.md).

```sh
# Use the runner from a trusted checkout. Each mode restores locked packages and builds Debug.
python3 tools/test.py affected
python3 tools/test.py fast --class EditorWindowTests
python3 tools/test.py only --class FindBarTests   # just these; add --parallel for many
python3 tools/test.py full --parallel
python3 tools/test.py failed   # after a red full run: only the classes that failed

# For a standalone build only
dotnet restore WayfarerWanderer.slnx --locked-mode --configfile vendor/passenger/nuget.config
dotnet build WayfarerWanderer.slnx -c Debug --no-restore
# Stage JVM host & previewers explicitly if using -p:WayfarerSkipJvmHost=true
python3 tools/build-jvm-host.py
# With JVM helper tests (wrap with xvfb-run on headless Linux for JavaFX):
python3 tools/build-jvm-host.py --test
```

- **Choose one check per step.** Use `affected` while editing. Inspect the selection and add missed classes with repeated `--class`. Use `fast` plus touched JVM/window classes at intermediate phase boundaries. Every mode includes `NoPassengerInUiTests`.
- **Integrate once.** Parallel contributors run focused checks. The integrator runs `full` once on the combined build before pushing or finishing a multi-phase batch. A passing full run covers fast on the same inputs. Avoid concurrent full runs across worktrees. Honor explicit requests for separate runs or a specific finish state.
- **One suite per computer.** Run every test through `tools/test.py`. Its heavy runs (`full`, `fast`, `--parallel`, or over five minutes of tests) take turns across worktrees and wait up to 90 minutes for the lock and for free memory, so start them in the background. Never bypass it with a private runner or parallel `dotnet test` processes: suites side by side slow each other and cause false failures.
- **At most two sessions that write code at a time** on one computer. Six at once left it with under 4 GB of memory. Queue the rest.
- **Never repeat a full run for a few failures.** Run `python3 tools/test.py failed` before you edit anything, `docs/todo.md` included: if the classes pass on unchanged code, the full run counts as passed. Then look for them in `docs/todo.md` and add them if missing. After a fix, run `failed` and `affected`, and `full` once at the end.
- **Zero-tolerance red-test rule:** If a test is red on `main`, fix it immediately (or `[Skip]` with a tracked `docs/todo.md` entry) before starting new features. Do not leave chronic failures for future sessions to re-diagnose.

## Context & Token Budget

Every call reads the whole context again, so a long session costs far more than two short ones.

- **Read narrowly.** Find with `grep -n`, then read ranges of up to about 200 lines. Don't `cat` whole source files or read again what hasn't changed. Read only the sections you need of `docs/todo.md` and plans.
- **Keep output short.** Send build, test and server output to a file. Print counts, failures and the first differing lines.
- **Split large work.** Do a port or feature in separate sessions: code that compiles, then wiring and tests, then review and full suite. End each with a commit and a handoff of at most 300 words: done, left, files, traps.
- **Don't wait in a large session.** Its cache expires after about an hour, and the next message pays for the whole context again. Start a new session for a follow-up that comes later.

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
- **Feature completion video (new features only):** When a session finishes a **new user-facing feature**, record a short `.mp4` of it working end-to-end, as the `run-wayfarer` skill describes, and embed it in the final reply (`![<Feature> demo](/abs/path/to/demo.mp4)`). Keep it under `artifacts/demo/` and delete the capture test before committing. Skip for fixes, refactors, backend/CLI/doc changes and intermediate phases.
- **Visual UI choices** go to the user as side-by-side mockup PNGs (e.g., HTML rendered via headless browser) so layouts can be compared visually before choosing. Non-visual technical options go directly in text.
- **Multi-phase orchestration:** Use [`.claude/skills/orchestrate-plan/SKILL.md`](.claude/skills/orchestrate-plan/SKILL.md) (risk-based model routing, max 2–3 review hops, cap 2–3 phases per thread, **mandatory `task_cancel` before swapping or taking over any stalled/rate-limited delegate**).
- **Finish state:** Respect the requested finish state (`commit` vs `commit+push`, `fast tests` vs `full suite`). Default when unspecified: commit cleanly on the current branch/worktree, do not push.

## Key Documentation & Plan Hygiene

- [`docs/development.md`](docs/development.md) — build, vendored Passenger commands, test rig, publish checks, JVM workflows.
- [`docs/passenger-triage.md`](docs/passenger-triage.md) — upstream Passenger sync ledger (`last-triaged-commit`, ported, deferred, declined).
- [`docs/todo.md`](docs/todo.md) — deferred work and known limitations.
- [`docs/jdks-and-project-structure.md`](docs/jdks-and-project-structure.md) — JDK and Project Structure reference.
- `docs/superpowers/plans/` — **active plans only.** Move finished plans to `docs/archive/plans/` as part of the feature's final commit. Finished handoffs live in `docs/archive/`.
