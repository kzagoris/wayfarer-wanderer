# Passenger Upstream Triage Ledger

Single source of truth for what has been **ported**, **deferred**, or **intentionally declined** from [Zaneris/passenger](https://github.com/Zaneris/passenger).

**Read this file before auditing Passenger or proposing any Passenger port.** Do not re-propose declined items unless the user explicitly asks to revisit one.

## Sync Metadata

| Field | Value |
|---|---|
| Vendored copy (`vendor/passenger.json`) | `873631443bc4a9caeb828b3a589fa985c67ae390` |
| Last full feature/action audit | `873631443` (2026-12-19, v0.5.8 + 47 commits) |
| Last targeted audit (Profiler) | `408f52ae8` (2026-12-18) |
| Recommended sync cadence | Once per minor release or weekly — never reactively every 24–48 hours |

Use [`.claude/skills/passenger-sync/SKILL.md`](../.claude/skills/passenger-sync/SKILL.md) to run an incremental sync from `last-triaged-commit..HEAD`.

---

## 1. Ported & Adapted Milestones

- **Frozen memory table columns (`873631443`, #3309, 2026-12-20)** — Ported `ColumnTitles.Across` (`Sideways`, `FrozenCells`) into `src/WayfarerWanderer.App/Shell/ColumnTitles.cs` and wired all six `MemoryView` tables (including snapshot comparison) to it. When wider than the viewport and the first column takes at most half the width, the first column, its title and the chosen row's mark stay pinned at the left edge; scrolled-past number columns drop whole only once the frozen edge reaches their words; the last column clears the vertical scrollbar; and keyboard navigation leaves horizontal scroll unchanged. Left out Code Metrics (declined .NET feature).

- **Path trimming & menu chords (`3639bfb3b`, `344332059`, `ea297eeaa`, 2026-12-20)** — Ported `PathTrimming.LastNames`, `FittingWords`, and `ListMenus` chord/mouse shortcuts through `ActionRegistry.ShowKeys`. Replaced `PathSegmentEllipsis` across shell and dialog path labels, added `ListRow.BesideText(path: true)` for Conflicts, switched Remotes and ThemePicker sources onto `PathTrimming.LastNames`, and left out declined NuGet, Godot and Code Clones callers.

- **Rate-limit-resistant update checks (`929484b25`, 2026-12-20)** — Update checks now read `WayfarerWanderer-release.json` from `releases/latest/download/` first (written by `tools/release-file.py` in `.github/workflows/release.yml` after `SHA256SUMS`), falling back to GitHub's API only when the manifest is missing or unreadable, with ETag/304 caching and `Retry-After` / rate-limit reset backoff persisted in `UpdatesState`.

- **JVM-aware Refresh Problems (`2a2da6d75`, 2026-12-20)** — Added `Refresh Problems` beside the Problems filter, in `Code`, `ActionRegistry` and Find Action, with concrete `WhyNot` tooltips and a 1 s delayed progress ring for background re-analysis. Rereads clean open files on disk without overwriting unsaved edits, reloads the Maven/Gradle/IntelliJ build only when build inputs changed (never in untrusted folders), rebuilds Java diagnostics via JDT LS (`wayfarer.refreshDiagnostics` with `java/buildWorkspace` fallback) and pulls Kotlin diagnostics via `textDocument/diagnostic`.

- **Persistent split editors (2026-12-20)** — Adapted the group ownership, active editor and registration hooks from `EditorArea`, `EditorGroup` and `MainWindow.Settings` at `a14a9c681`. Wayfarer retains its document store, JVM lifecycle and designers. [Ownership and teardown](development.md#split-editor-ownership) cover the merged guides and ruler wiring too. No vendor update or detached windows.

- **Editor guides (`24ddc10d3`, 2026-12-19)** — Connected the vendored renderer to Wayfarer’s languages, editor settings, splits, diff and merge panes, Find in Files previews and theme colours. The ruler respects `max_line_length` in open files. Search previews show indentation guides alone.

- **v0.4.6 → v0.5.3 + post-v0.5.3 (`72f86ac48` → `ebfb2ddc`):** Vendored libraries (`Core`, `Text`, `Editor`, `Dap`, `Terminal`, `Vcs`, `Analyzers`, themes, TextMate grammars), MCP server (Phases 0–4 + v0.5.1 hardening), split editors, bookmarks, Local History, Structure/Hierarchy/Recent Locations, Paste from History, Run Anything, Markdown/HTML/SVG previews, Compare Files, Worktrees & Problems grouping, FindMarks, server folding ranges, action cards & toolbar polish.
- **Passenger Gaps Items 0–7 (2026-12-11 – 2026-12-12):** GraphQL grammar, full breakpoint model/UI & DAP extensions, stepping actions (Run to Cursor, Smart Step Into, Force steps, Detach, Drop Frame), single-test run/debug + gutter icons + Tests tree window, clickable stack-trace/path console & terminal links, refactorings & Parameter Info card, Extend/Shrink Selection + Highlight Usages + Show Usages + Signposts, split Settings pages, dropped files, kept folds, Next/Previous Region, Open in New Window, Go to Related.
- **Dec 17–18 Gaps Items 1–4 (`d2808f43b`):** Unsaved-changes prompts on close/project-close/quit/update, syntax colouring for SQL/HTML/CSS/SCSS/Less/JS/TS/TSX/Dockerfile, File History / Compare with Branch / Compare with Revision, Go to Type Declaration / Base Symbols / Derived Symbols.
- **JVM Profiler (`408f52ae8`, 2026-12-18):** Hand-copied reusable Profiler UI/engine pieces into `src/WayfarerWanderer.Jvm/Profiling/` and `src/WayfarerWanderer.App/Shell/Profiling/` with JFR/HPROF JVM backends and MCP `profile` tool. `src/Passenger.Profiler/` stays **un-vendored**.
- **Dec 19 sync (`873631443`):** Updated the vendor copy, including login-shell retries, executable lookup past broken links, Windows output decoding and UI-thread edit guards. Ported remote terminal path suppression, ordered parallel Find in Files with bounded summaries, cancellable Linux Trash moves, safer destructive confirmations, Markdown folder links, update checksum BOM handling and action button refresh.
- **Dec 19 Phase 2 follow-ups** — UI and MCP Replace All now count matches per file and process bounded batches under one Undo command. The 100,000-match limit is gone. Files whose match counts change before their batch are skipped. Cancelling a Linux cross-disk Trash move reopens clean tabs in the same workspace and preserves intervening tab choices.
- **Dec 19 shell ports:** Manual tool-window placement across themes, Parameter Info selection and placement alongside completion, opaque menu backgrounds, field sizing, Git ref labels and diff controls.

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

- **Passenger packaging (`2ded72d93`, `64153b125`, `a8cab581a`, `0c92c197c`)** — Wayfarer uses different distribution and signing workflows.
- **Profiler filter worker (`c00b8bad7`)** — Wayfarer already cancels superseded passes and waits for filtering before opening a selection.
- **Database tab close tracking (`8e1a3b076`)** — applies to excluded database consoles.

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

### Optional ports reviewed through `873631443`
- Relative line numbers (`61b20c4f3`) and Vim scrolling (`db97ca4fc`) need editor, settings or window wiring. The existing line-number toggle still controls On and Off.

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
