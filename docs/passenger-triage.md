# Passenger Upstream Triage Ledger

Single source of truth for what has been **ported**, **deferred**, or **intentionally declined** from [Zaneris/passenger](https://github.com/Zaneris/passenger).

**Read this file before auditing Passenger or proposing any Passenger port.** Do not re-propose declined items unless the user explicitly asks to revisit one.

## Sync Metadata

| Field | Value |
|---|---|
| Vendored copy (`vendor/passenger.json`) | `ebfb2ddc0514906abea8374f41753f4511570493` |
| Last full feature/action audit | `d2808f43b` (2026-12-17, v0.5.7 + 13 commits) |
| Last targeted audit (Profiler) | `408f52ae8` (2026-12-18) |
| Recommended sync cadence | Once per minor release or weekly — never reactively every 24–48 hours |

Use [`.claude/skills/passenger-sync/SKILL.md`](../.claude/skills/passenger-sync/SKILL.md) to run an incremental sync from `last-triaged-commit..HEAD`.

---

## 1. Ported & Adapted Milestones

- **v0.4.6 → v0.5.3 + post-v0.5.3 (`72f86ac48` → `ebfb2ddc`):** Vendored libraries (`Core`, `Text`, `Editor`, `Dap`, `Terminal`, `Vcs`, `Analyzers`, themes, TextMate grammars), MCP server (Phases 0–4 + v0.5.1 hardening), split editors, bookmarks, Local History, Structure/Hierarchy/Recent Locations, Paste from History, Run Anything, Markdown/HTML/SVG previews, Compare Files, Worktrees & Problems grouping, FindMarks, server folding ranges, action cards & toolbar polish.
- **Passenger Gaps Items 0–7 (2026-12-11 – 2026-12-12):** GraphQL grammar, full breakpoint model/UI & DAP extensions, stepping actions (Run to Cursor, Smart Step Into, Force steps, Detach, Drop Frame), single-test run/debug + gutter icons + Tests tree window, clickable stack-trace/path console & terminal links, refactorings & Parameter Info card, Extend/Shrink Selection + Highlight Usages + Show Usages + Signposts, split Settings pages, dropped files, kept folds, Next/Previous Region, Open in New Window, Go to Related.
- **Dec 17–18 Gaps Items 1–4 (`d2808f43b`):** Unsaved-changes prompts on close/project-close/quit/update, syntax colouring for SQL/HTML/CSS/SCSS/Less/JS/TS/TSX/Dockerfile, File History / Compare with Branch / Compare with Revision, Go to Type Declaration / Base Symbols / Derived Symbols.
- **JVM Profiler (`408f52ae8`, 2026-12-18):** Hand-copied reusable Profiler UI/engine pieces into `src/WayfarerWanderer.Jvm/Profiling/` and `src/WayfarerWanderer.App/Shell/Profiling/` with JFR/HPROF JVM backends and MCP `profile` tool. `src/Passenger.Profiler/` stays **un-vendored**.

---

## 2. Intentionally Declined (Do Not Re-Propose)

### .NET / Roslyn / C#-Only Subsystems
- **Aspire, Godot, Unity, NuGet, EF Core Migrations, MAUI & mobile simulators (iOS/Android)** — .NET ecosystem only.
- **XAML / WPF / WinForms designers & Live Tree** — Wayfarer has its own JVM FXML, Compose, and Swing `.form` designers.
- **IL Viewer, Modules, Code Metrics, Find Clones, Dependency Map, C# Class Diagrams, Syntax Tree, Inspect This (Roslyn value tracking), C# expanded hover (`WholeDocumentations.CanExpand`), Run Inspection by Name, Create Fake** — depend on Roslyn or .NET runtime internals.
- **Step-back debugging (Timeline, Step Back, Restart to Record), Debug Memory / snapshots, .NET Hot Reload specifics, Target Framework, user secrets, .NET test runners, .NET Docker Support** — .NET-only.
- **Vendoring `src/Passenger.Profiler/`** — hard-depends on `Microsoft.Diagnostics.NETCore.Client`, `TraceEvent`, `ClrMD`, and `.resx`/`.xlf`; Wayfarer uses its own JFR/HPROF JVM profiler.
- **`passenger-ide` CLI command install & `--click-name` launch option** — Passenger-specific CLI / screenshot hooks (Wayfarer uses MCP app tools).

### Architectural & Product Choices
- **UI Localization (`xlf/` / `Words` / `ShownWords`)** — Wayfarer intentionally uses English literals directly across its shell; porting `Words` plumbing would undo that choice.
- **Set Next Statement** — HotSpot/JDI cannot move execution pointer within a frame; Drop Frame is the JVM equivalent.
- **C#, Godot, and Bindings tabs in Problems; project-level Problems grouping** — .NET solution concepts; Wayfarer groups Problems by file.
- **Passenger's `.NET` template lists (`TemplateWords`)** — Wayfarer's New Project / New Item own JVM templates directly.
- **Empty-console caret line (`CodeEditor.MarksCaretLine`)** — Wayfarer's Build window is a list and Run/Debug consoles are terminals.
- **MCP tools tied to excluded .NET/unported features:** `app_binding_errors`, `app_details`, `debug_set_next_statement`, `clones`, `dependencies`, `telemetry`, `godot_editor`, `nuget_*`.

### Large Subsystems — Declined for Routine Syncs (Require Dedicated User-Requested Plan)
Do not bundle these into Passenger sync plans unless the user explicitly asks to build one as its own project:

| Subsystem | Upstream path | Reason deferred |
|---|---|---|
| DB Deck | `Database/` (~19k lines) | Uses .NET drivers; would need a dedicated JDBC/JVM design |
| Containers | `Containers/` (~12k lines) | Large standalone Docker/Podman subsystem |
| HTTP Requests | `Endpoints/` (~5.8k lines) | Endpoint discovery is ASP.NET-specific; Spring would be new |
| Table Viewer | `Tables/` (~3.7k lines) | CSV/XLSX/grid editor; `Collation.ShownNumbered` already vendored if ever needed |
| Discord Rich Presence | `Discord/` (~0.6k lines) | Low priority unless requested |
| Web / JSON / YAML Language Servers | ~6.7k lines | Wayfarer focuses on JVM languages; web files have TextMate colouring |
| Code Coverage | `Testing/Coverage*` | Upstream instruments .NET; JVM requires JaCoCo agent + XML report integration |

---

## 3. Queued / Deferred for Future Syncs

### Small Upstream Fixes to Pull on Next Vendored Bump
- `9c96112a3` — login shell read retry where shell rc starts tmux or exits early (merge carefully with Wayfarer's `Load` change).
- `8a66acc69` — finding programs past a dead symlink on `PATH`.
- `c08a90db9` — guarding text edits onto the window's UI thread.
- `b924b7597` — preserving hand-moved tool windows across theme layout changes.
- `d59755eae` / `f4575cf8c` / `5585be219` — Parameter Info chosen-overload contrast on light themes and scroll stability (#3310).

### Larger Optional Gaps (Tracked in `docs/todo.md`, Build Only When Prioritized)
- **Vim mode** — engine is vendored; window key ordering and Settings wiring are not done yet.
- **Completion documentation card** beside the completion popup.
- **Multiple concurrent runs** (`RunAnotherCopy`, `DebugAnotherCopy`, `StopAll` — `ProjectSession` currently runs one program at a time).
- **Dialog-driven JDT LS refactorings** (`Change Signature`, `Move`, `Safe Delete`, `Extract Interface`, `Pull Members Up`, `Push Members Down` — JDT LS does not return plain workspace edits for these).
- **System WebView HTML preview & `Svg.Skia`** — currently uses lightweight Markdown/custom SVG renderers without WebView/Svg.Skia dependencies.

---

## 4. Ledger Maintenance Rules

Every time a Passenger sync or audit finishes:
1. Update **Vendored copy** (if `vendor/passenger.json` changed) and **Last full feature/action audit** commit + date.
2. Move ported items from Section 3 into Section 1.
3. Add any newly reviewed and rejected upstream commits/features to Section 2 with a one-line reason so future sessions never re-audit them.
