---
name: passenger-sync
description: Incrementally triage and sync upstream Zaneris/passenger changes into Wayfarer Wanderer without re-auditing history or re-proposing declined items. Use when checking Passenger updates, updating vendor/passenger, or porting Shell copies.
---

# Passenger Sync

Run a fast, incremental upstream sync against [Zaneris/passenger](https://github.com/Zaneris/passenger) using [`docs/passenger-triage.md`](../../../docs/passenger-triage.md) as the persistent ledger.

## Cadence Rule

Sync Passenger on a fixed cadence (**once per minor release or weekly**), or when pulling a specific known upstream bugfix. If the last audit was less than 48 hours ago and no specific bugfix is needed, tell the user and confirm before spending a full session on it.

## Phase 1 — Incremental Triage (Read-Only / Plan First)

1. **Read the ledger first:**
   - [`docs/passenger-triage.md`](../../../docs/passenger-triage.md) (**Last commit triage**, declined categories, queued fixes).
   - [`vendor/passenger.json`](../../../vendor/passenger.json) (pinned vendored commit and `keep` paths).
2. **Inspect ONLY commits since the last triaged commit** (never re-audit Passenger from scratch):
   - Refresh the upstream mirror:
     ```sh
     python3 tools/import-passenger.py copies --fetch
     ```
   - List upstream commits since the last audited commit (from `artifacts/passenger-upstream.git` or sibling `~/Projects/passenger` if fresh):
     ```sh
     git --git-dir=artifacts/passenger-upstream.git log --oneline <last-triaged-commit>..origin/main
     ```
3. **Auto-filter against Section 2 of `docs/passenger-triage.md`:**
   - Immediately drop `.NET`/Roslyn/C#/Aspire/MAUI/Godot/Unity/NuGet/EF/XAML/localization (`Words`/`xlf`) commits and large standalone subsystems unless explicitly requested.
4. **Present a concise 3-bucket triage table** before editing any code:
   - **Take now** — vendored library updates, bugfixes, or high-value shell ports (with commit SHA & impacted files).
   - **Defer** — potentially useful items to queue in Section 3 of `docs/passenger-triage.md`.
   - **Decline** — new upstream items to record in Section 2 with a one-line reason.
5. Wait for user confirmation on the `Take now` list (unless the user already approved specific commits/items).

## Phase 2 — Execute Approved Sync

### A. Vendored Library Update (`vendor/passenger`)
1. Run:
   ```sh
   python3 tools/import-passenger.py update <target-ref>
   ```
2. Resolve any 3-way merge conflicts in `vendor/passenger` **in place**, preserving Wayfarer's intentional modifications (`python3 tools/import-passenger.py status` shows them).
3. Refresh NuGet lock files:
   ```sh
   dotnet restore WayfarerWanderer.slnx --force-evaluate --configfile vendor/passenger/nuget.config
   ```
4. Check `NoPassengerInUiTests` — replace any newly introduced user-visible `"Passenger"` literals in `vendor/passenger` with `Product.Name` or neutral wording in place.

### B. Adapted Shell Copies (`src/WayfarerWanderer.App/Shell/` & `EditorWindow.*.cs`)
1. List changed origins against `<target-ref>`:
   ```sh
   python3 tools/import-passenger.py copies --to <target-ref>
   ```
2. For each file approved in Phase 1:
   - Inspect upstream's diff:
     ```sh
     python3 tools/import-passenger.py copies --diff <FILE> --to <target-ref>
     ```
   - Port applicable changes using **English literals** (no `Words` / `.xlf`), respecting the 5 Wayfarer Engineering Invariants in [`AGENTS.md`](../../../AGENTS.md).
   - Restamp the provenance header after porting (or after confirming no upstream hunks apply):
     ```sh
     python3 tools/import-passenger.py copies --restamp <FILE> --to <target-ref>
     ```
   - If upstream renamed or deleted the origin file, update the header path by hand as `--restamp` indicates.

## Phase 3 — Verify & Update the Ledger

1. Parallel port contributors run `python3 tools/test.py affected` and add missed classes with `--class`. For a standalone port or the integrated batch, run `python3 tools/test.py full` once. Both commands build with zero warnings and include `NoPassengerInUiTests`. Honor explicit requests for separate suites.
2. Update [`docs/passenger-triage.md`](../../../docs/passenger-triage.md):
   - Bump `Vendored copy` (if changed) and `Last full feature/action audit` commit + date. Bump `Last commit triage` after every review, including one that ports nothing.
   - Record newly ported items in Section 1, newly declined items (with reasons) in Section 2, and remaining deferred items in Section 3.
3. Update `docs/todo.md` if any ported item closes an existing todo or leaves a documented caveat.
4. Commit cleanly (imperative subject + blank line + concise bullets).
