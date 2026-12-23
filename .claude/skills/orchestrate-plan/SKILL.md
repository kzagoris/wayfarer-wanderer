---
name: orchestrate-plan
description: Orchestrate multi-phase implementation plans in Wayfarer Wanderer using risk-based model routing, a 2–3 hop review loop, mandatory task_cancel on fallback, a 2–3 phase thread cap, and build/test/commit gates. Use when executing a written plan from docs/superpowers/plans/.
---

# Orchestrate Plan

Execute an approved implementation plan cleanly without 5-hop review churn, zombie delegates, or runaway mega-threads.

## Pre-Flight Checklist

1. **Plan & Execute stay separate.** This skill executes an already-approved plan. If the work is still open-ended discovery or design, run in Plan mode first and write the plan to `docs/superpowers/plans/YYYY-MM-DD-<slug>.md` before starting execution.
2. **Cap each thread at 2–3 phases max.** Never run 5–7 phases in one orchestrator thread. Stop cleanly after 2–3 committed phases and hand off a fresh thread for the next batch.
3. **Confirm workspace isolation.** Use an isolated worktree (the T3 project default) so parallel sessions never collide on `artifacts/`, git index, or files.
4. **Confirm Finish State.** Honor the user's requested finish state (`commit` vs `commit+push`, `fast tests` vs `full suite`). Default when unspecified: commit per phase on the current branch/worktree, fast tests per phase, full suite at the end of the batch, **do not push** unless asked.
5. **Discover live models once.** Call `orchestrator_capabilities` once at the start of the thread to verify available `providerInstanceId` and exact `model` slugs. Never guess model names or carry typos across runs.

## Risk-Based Model Routing

Route **by technical risk**, not by role. Never assign high-risk code to a weak/cheap implementer hoping a reviewer will rescue it.

| Phase risk | Code characteristics | Implementer | Reviewer (single pass) |
|---|---|---|---|
| **High risk** | Concurrency/async races, autosave/persistence, Workspace Trust & path/symlink security, streaming/memory bounds, JDI/DAP/LSP/MCP protocols, binary parsers (JFR/HPROF), core build/import model | Strong model (`claude-opus-5-6` high or `gpt-6.3-astra` high) | Strong adversarial reviewer (`gpt-6.3-astra` medium or high; use the other provider from the implementer when available) |
| **Low risk / mechanical** | UI wiring, settings pages, boilerplate tests, documentation, mechanical Passenger shell ports | Fast/cost-efficient model (`gemini-helium`, `claude-sonnet-5-6`, `grok-4.7`, or `opencode/muse-ember-1.1-free`) | `gpt-6.3-astra` medium |

**Fallback chains** (only if a model hits quota, rate limit, or error):
- Strong tier: `claude-opus-5-6` ↔ `gpt-6.3-astra` ↔ `gemini-4-neon`
- Fast tier: `gemini-helium` ↔ `claude-sonnet-5-6` ↔ `grok-4.7` ↔ `opencode/muse-ember-1.1-free`

## Mandatory `task_cancel` Rule (Zero Zombies)

**Never swap models, start a replacement delegate, or edit files yourself while a stalled or rate-limited delegate is still running.**

Before ANY fallback or takeover:
1. Call `task_cancel` on the stalled/rate-limited delegate's task ID.
2. Confirm it is cancelled.
3. Run `git status` / `git diff` to inspect any partial edits it left behind.
4. Only then launch the replacement delegate or take over directly.

## 2–3 Hop Phase Loop

Replace the wasteful 5-hop loop (weak impl → review → weak fix → re-review → orchestrator patch) with **2–3 hops**:

### Hop 1 — Implement
Delegate the phase to the risk-appropriate implementer. **Every implementation prompt MUST include:**
- Exact plan file path, phase number/section, and out-of-scope boundaries.
- The **Five Wayfarer Engineering Invariants** verbatim:
  1. **Canonical path containment & Workspace Trust:** resolve symlinks/canonical paths before containment checks; untrusted folders refuse build/run/debug/profile/test/terminal execution.
  2. **Async lifecycle & UI-thread safety:** guard save/close/cancel/workspace-switch races with version/generation tokens; marshal UI updates to the Avalonia UI thread; never overwrite external changes silently.
  3. **Bounded streaming & memory limits:** no unbounded `ReadToEnd()` or unconstrained buffers on process output, binary streams, LSP payloads, or large files.
  4. **Cancellation & teardown hygiene:** propagate `CancellationToken` through child processes, servers, wrappers, and parsers; leave no open windows or locked handles (`TestsLeaveNothingBehind`).
  5. **Product & test constraints:** no `"Passenger"` in UI (`NoPassengerInUiTests`); no `Task.Delay`, `Thread.Sleep`, or `Directory.CreateTempSubdirectory` in tests (`BannedSymbols.txt` — use `Wait.UntilAsync`, `Wait.ForAsync`, `TestFolders.Create`); register every user-facing action in `ActionRegistry` + `MainMenuPlaces` with a concrete `WhyNot`.
- Required verification before returning:
  - `python3 tools/test.py affected` builds with zero warnings and includes `NoPassengerInUiTests`. Inspect the selection and add missing classes with `--class`. Parallel implementers leave full verification to the integrator unless explicitly requested.
- **Budget:** at 22 tool calls decide what still fits; by 32 reach a compiling state, write a handoff of at most 300 words (done, left, files, traps) and return. A fresh agent continues. Agents cannot see their context: three earlier ones peaked at 353k–398k tokens.
- **Short checks only:** a subagent runs checks expected to take under 4 minutes, because its cache lasts 5. The orchestrator runs real-server classes, acceptance and the full suite.
- Instruction: **leave changes uncommitted** so the reviewer inspects a clean `git diff`.

### Hop 2 — Single Adversarial Review
Launch a **new** `delegate_task` reviewer with:
- The plan section being implemented.
- Instruction to inspect `git status` and `git diff` (plus new untracked files).
- Explicit audit against the **Five Wayfarer Engineering Invariants**.
- Required output format: numbered **Blocking** findings (file:line, failure mode, concrete fix) vs **Non-blocking nits**.

### Hop 3 — Fix & Gate
- **0 blocking findings:** proceed directly to the phase gate and commit.
- **1–5 blocking findings (localized bugs/missing checks):** **the orchestrator fixes them directly** (do not spin up another fix child). Only run a focused re-review if a fix changes architecture, trust/security boundaries, or data-loss invariants.
- **More than about 8 findings:** split them between fix delegates, one after the other.
- **>5 blocking findings or architectural rework:** run one strong-model fix delegate with the numbered findings list, followed by one focused re-review limited to the changed files.

## Phase Gate, Commit & Plan Archival

Before committing each phase:
1. For intermediate phases, run one zero-warning build and combined fast check. Repeat `--class` for touched JVM/window classes.
   ```sh
   python3 tools/test.py fast --class EditorWindowTests
   ```
2. For the final phase use the integrated full run below instead. Reuse passing checks on unchanged inputs unless the user asks for an independent run.
3. **Zero-tolerance red-test rule:** if any test fails, fix it now (or verify whether a pre-existing failure exists and resolve/track it immediately) — never ignore or normalize chronic failures.
4. Commit with an imperative subject line, a **blank line**, and concise bullet points.

At the end of the thread's batch (after the final phase):
1. Run the **full test suite**:
   ```sh
   python3 tools/test.py full --parallel
   ```
   If a few tests fail, run `python3 tools/test.py failed` before editing anything, and don't repeat the full run for them.
2. If the entire plan is now complete, update the plan's `**Status:**` to `Implemented`, move it from `docs/superpowers/plans/` to `docs/archive/plans/`, and include that move in the final commit.
3. If the completed batch or plan finishes a **new user-facing feature** (not bug fixes, refactors, pure backend work, or an incomplete intermediate batch), record a short feature demo video following [`.claude/skills/run-wayfarer/SKILL.md`](../run-wayfarer/SKILL.md) (`artifacts/demo/<slug>.mp4`, gitignored — delete any temporary capture test before committing) and embed it in the final reply (`![<Feature> demo](/abs/path/to/artifacts/demo/<slug>.mp4)`).
4. Push only if the user's Finish State requested `push`.

## Example Invocation Prompt

> Run `orchestrate-plan` on `docs/superpowers/plans/2026-12-XX-my-feature.md` for phases 0–2. Commit per phase, fast tests per phase, full suite at the end, do not push.
