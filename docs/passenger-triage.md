# Passenger Upstream Triage Ledger

Single source of truth for what has been **ported**, **deferred**, or **intentionally declined** from [Zaneris/passenger](https://github.com/Zaneris/passenger).

**Read this file before auditing Passenger or proposing any Passenger port.** Do not re-propose declined items unless the user explicitly asks to revisit one.

## Sync Metadata

| Field | Value |
|---|---|
| Vendored copy (`vendor/passenger.json`) | `b9682dc5b305f2469d19aa7aa537a69fead17ef3` |
| Last full feature/action audit | `873631443` (2026-12-19, v0.5.8 + 47 commits) |
| Last commit triage | `b9682dc5b` (2027-01-02, `main`; v0.5.13 and v0.5.14 security releases ported below; the rest German tool-window reviews, website/previews page, Windows Forms guide, or first-start shots) |
| Last look at the unreleased `1.0.0` | `6da701feb` (2027-01-02; 582 non-merge commits since `cc00f2c5b`, filtered by title; `c0b299f17` already included via `b9682dc5b` in `Libc.Folders.cs`/`LinksAway.cs`) |
| Last targeted review (databases) | `7a4897f90` (2026-12-27, v0.5.10 + 4 commits) |
| Last targeted audit (Profiler) | `408f52ae8` (2026-12-18) |
| Recommended sync cadence | Once per minor release or weekly — never reactively every 24–48 hours |

Use [`.claude/skills/passenger-sync/SKILL.md`](../.claude/skills/passenger-sync/SKILL.md) to run an incremental sync from the **Last commit triage** commit to `HEAD`. Section 3 holds what that triage queued.

---

## 1. Ported & Adapted Milestones

- **Vendor update to `b9682dc5b` + v0.5.13 & v0.5.14 security releases (2027-01-02)** — Updated `vendor/passenger` from `32c967849` to `b9682dc5b` (preserving Wayfarer's `Git`, `GitPointers`, `UntrustedGit`, `ComposedKeys`, `FoldersUp.OwnerOf`, and `PathNames.resolvedOnThread` edits) and bumped `MySqlConnector` to `3.1.1` and `JustyBase.NetezzaDriver` to `2.2.1` (`NetezzaConnections.Proven`).
  - **v0.5.13 DB Deck TLS verification (`bbaa3f116`, `d1e531298`, `f56b10fea`, `930546a16`; `GHSA-3436-wg79-hm48`, `GHSA-cwmm-6395-fr7q`, `GHSA-96hm-wrxx-6rmm`)** — `DatabaseSsl` now checks server-auth EKU (`1.3.6.1.5.5.7.3.1`), matches DNS SANs for IPv4/IPv6 addresses consistently across OSes, centralizes `Authorities`/`Asked`/`Verified`, and surfaces unreadable CA files before connecting; wired into `MySqlEngine.Driver.cs` (preserving `DeferCertificateValidation = false`) and `NpgsqlEngine.Driver.cs` (including `PGSSLROOTCERT` and PostgreSQL's `root.crt`). Covered by `DatabaseSslTests`.
  - **v0.5.14 pre-trust remote share & symlink guards (`6c3ec4196`, `1b829c048`, plus `c0b299f17` raw Linux symlink bytes already included in `b9682dc5b`; `GHSA-px7p-rq8p-5h57`)** — Vendored `NamedPaths`, `LinksAway`, `Libc.Folders`, `FoldersUp.Links`, `PathNames.Found`, and `FoundPaths.StandInShare`/`ComputerOf`/`Canonical`. Ported `FoundPaths.Canonical` into `DuckDbEngine.Driver.cs` and `SqliteEngine.Driver.cs`; added `LinksTold` to `TrustState.cs`, remote-link warnings (hiding `ParentCheckBox`) to `ProjectTrustDialog.cs`, and pre-open link checks / agent refusal to `EditorWindow.Trust.cs` (`ProjectFolderOf` guarded with `FoundPaths.Askable`). Hardened Wayfarer's `DatabaseDiscovery.cs`, `DatabaseFiles.cs`, and `SharedConnections.cs` against remote-share symlinks. Covered by `NamedPathsAndLinksAwayTests`. Left out `.NET`/solution/MSBuild/XAML/`YarnPnp`/`ContainerConfigurations` parts not present in Wayfarer.
- **Agents in several worktrees over one connection (`d0f3e6ce7`, `92c0fbf23`, 2027-01-01)** — A call that names a place in another worktree of the open repository is answered about it, by the person's window there or a headless Wayfarer. Differences: that Wayfarer ends once a window opens on its worktree, keeps Gradle and Kotlin daemons of its own, counts as 8 GB and takes back an edit it can't save; `--no-mcp` closes a worktree to `--mcp` agents too; a module's folder names a worktree for `build`, `tests_run`, `library_add` and `project_structure`; tests are not debugged in another worktree. `962deaf76` does not apply (no solution-wide analysis). Decisions in [the plan](archive/plans/2026-12-31-agents-per-worktree.md).
- **Git in a folder not trusted (`c5af3f4e4`, `a9a976f79`, v0.5.11, a security release, 2026-12-30)** — Git runs there only by settings that can be answered for whole, and a repository's own file pointers (`GitPointers`) are read as text first. Rebases, Continue, Skip, worktrees added or removed and an abort that restores changes set aside wait for trust. Limits in [`docs/todo.md`](todo.md).
- **A clone asks for trust (`1d06aa04e`, v0.5.11, 2026-12-30)** — as any folder does. Wayfarer's own beside it: a worktree the person declined is no longer trusted along with its repository.
- **An agent's SQLite and DuckDB reads (`49530c75e`, v0.5.12, a security release, 2026-12-30)** — the library itself finds one statement that only reads before any of it runs.
- **MySQL and MariaDB driver (`258e21d0b`, from `1.0.0`, 2026-12-30)** — MySqlConnector 3.1.0, a security release over 3.0.0. Upstream's `MySqlCertificatesTests` and its stand-in server were not ported.
- **DB Deck's shared connections and saved logins (`c3f139807`, `949dfafcf`, `798badb28`, `6f27fa91e`, `697df6069`, from `1.0.0`, 2026-12-30)** — connections the person chooses are shared in `.wayfarer/databases.json`, which never holds a secret, a key file, host keys or a cloud sign-in. A login goes only to the server it was saved for, or one the person agrees to. Wayfarer's own: only options on a list are read from or written to the file, and a shared connection goes nowhere before the first agreement.
- **Work kept (Wayfarer's own, 2026-12-30)** — a save asks before it replaces a file changed on disk, an unfinished merge is asked about, and kept files that do not read are set aside as `.bad` (`KeptFiles`).
- **Cubicle's blue frame (`5f63a6a32`, and the header's part of `6b3c361ff`, 2026-12-30)** — each panel a box of its own in the frame (`Panels`, `PanelGap`). Wayfarer's own: gaps of 4 rather than 6, a quiet status bar that turns orange only while the debugger is paused, and colours of their own for what stands on the paused bar. The bottom still opens on Build. The source stamps stay, as commits between them and these are not all ported.
- **Cubicle's bottom windows in one place (`4a7f8882d`), a menu's whole shadow (`d93755c40`) and Korean typed on a Mac in the terminal (`be74c1d89`, with `MacFirstLetter` and `ViewInputMethod` of `e617d21e1`) (2026-12-30)** — the Korean fix has not been tried on a Mac.
- **Sticky headers (`ff4561ad1`, `1fcc5089e`, `4eb6ea6cb`, `19e87bfb0`, from `1.0.0`, 2026-12-30)** — on at first, three lines. `CodeBlocks` has additions of Wayfarer's own (`HeadingWidth`, a wider `FindAbove`) for a sync to keep. With parts of `a89b8e995` and `e3848c3c3`.
- **Code map (`730d9e454` to `18bdfc501`, from `1.0.0`, 2026-12-30)** — off at first.
- **Run before, Run after and shell command configurations (`4bdb44154`, `f8c9fd472`, `b448f9f24`, `bec405d57`, from `1.0.0`, 2026-12-30)** — fitted to Wayfarer's own runs, Gradle tasks and main classes, refused in an untrusted folder. Left out: steps shared in the project, and steps of tests and of copies.
- **Terminal tabs named for what runs in them (`a7db99f61`, `464b9ec64`, from `1.0.0`, 2026-12-30)**.
- **Lines added and removed beside each change (`2290346ba`, from `1.0.0`, 2026-12-30)** — over the Held Back model: they show what a commit takes, so Held Back has no total.
- **Local branches gone from the remote deleted together (`9fdc93e39`, from `1.0.0`, 2026-12-30)** — with Undo.
- **Mermaid diagrams in the Markdown preview (`40b073372`, `601183cde`, from `1.0.0`, 2026-12-30)** — left out: `click` links and zoom.
- **DB Deck (`e874e81e3`, `7c6e244b1`, `28b954446`, `4d318cec2`, `9159b9d19`, from `1.0.0`, 2026-12-30)** — a console chooses its database, tables filter by one SQL condition that reads, definitions and alter scripts open from SQL, and results filter off the UI thread by the CSV table's own row search.
- **Pasted blocks (`fab15bc8f`, `0b7ef6938`, `23e14dac4`, from `1.0.0`, 2026-12-30)** — moved to the level they land on, one Undo step where upstream has two. Strings are told by the grammars.
- **Back after a click far away (`3ef5169f2`), popups under Hyprland (`a0fa4317e`), Restore Defaults (`38af4b6eb`) and Orca (`ff3e0ea3b`, `9e7f78f92`, `21f84c061`, `4505d7f2f`), from `1.0.0`, 2026-12-30** — Orca's brings the build-only Krafs.Publicizer: an Avalonia upgrade must pass `AccessibilityBusTests`.
- **Agent tool permissions (`8259e5ec1`, `3c62e77db`, asked for by the user, 2026-12-30)** — An agent tool’s question says what the tool does, shows its arguments by name and takes Allow Once, Allow until Close, Allow Always or Deny. Until Close and Always hold for any agent in the folder. Differences: Always is kept in `settings.json` by canonical folder and tool (`AllowedAgentTool`), so taking it back reaches every window at the next call, and Settings › Agents lists every folder’s; an Always for every tool leaves input to Wayfarer’s own windows asking; shutting an agent out ends what was allowed until Close; Enter answers no Allow; and agents’ file tools never write `settings.json` or `trust.json`. Left out: `AgentAsks.PersonsAlone`, as `KeptFromAgents` already keeps agents’ input from the question and Settings.
- **Commit window model (`fcdc6ee3f`, `872a04ae2`, `6802a515e`, `192739eb0`, `501166c35`, `8c92fdd23`, and `ab9852973` from `1.0.0`, asked for by the user, 2026-12-30)** — one list whatever Git’s index holds, in place of Staged and Unstaged: unticked files wait under Held Back, a file going in in part stays under Changes with “1 of 2 changes”, staged files are tagged and go in as staged, and `vcs_commit` leaves out what is held back. Holds are kept as hashes in the folder’s `git-kept.json`. `CommitView` takes them in its constructor, as upstream lists the first files before it knows them.
- **A failed Git read is never "not there" (`37e241d1f`, `fe141fbbf`, from `1.0.0`, 2026-12-29)** — `GitAnswers` tells a file or commit that is not there from one Git could not read; Unstage, commit, merge, push, rebase, update, stash and Amend refuse and say why.
- **Typed text kept across a crash (`3d402594b`, from `1.0.0`, 2026-12-29)** — `UnsavedTexts` keeps any open file's unsaved text in owner-only drafts and offers it at the next start. It took over DB Deck's `ConsoleRecovery`.
- **Safer Git questions (`6c6ed2bad`, `4fcdbc7a7`, `b5dee9be5`, `1a3a76bd0`, from `1.0.0`, 2026-12-29)** — Undo and Redo of a rollback, what Abort Merge loses, a warning before a pushed commit is amended, and Update offered where a push is behind.
- **HTTP Client (`Endpoints/` at `1.0.0` `72381699e`, asked for by the user, 2026-12-29)** — `.http` and `.rest` files with variables and environments, sent by the person alone from a trusted folder, with answers, saved bodies and a list of what was sent. Left out: OpenAPI, route discovery, `@expect`, response scripts, cookies and an agents' tool.
- **CSV and TSV as tables (`Tables/` at `33a182be9`, asked for by the user, 2026-12-29)** — `TableFile` and `TableViewer` over DB Deck's grid, read-only, with sorting, filtering, search and a Table/Text switch. Files over 10 million characters open as text. Left out: workbooks, `.resx` and writing cells.
- **Queued interface work (2026-12-29)** — Long Markdown paragraphs in parts (`9eec3b3c5`, `f5aa10f95`), Markdown zoom (`89ff5d80c`), wheel lines (`77a46c04c`), the Keymap page as a list (`510ba4dcc`), sortable profiler tables and trees (`6aba4d719`, `3707ff180`, `863d7cdac`, `dd1b169ab`, `8cbf56985`, `2077f1b6a`) and screen reader words (`8c42aaa7c`, `5a6d058e8`, `417267b53`, `ebf34a257`).
- **Completion documentation card (2026-12-29)** — The chosen suggestion's signature and documentation stand beside the completion list, for Java, Kotlin and files with their own help, drawn by `QuickDocCard`. Left out: scrolling it by keyboard, telling a screen reader, and Passenger's list of overloads.
- **Several programs at once (`RunAnotherCopy`, `DebugAnotherCopy`, `StopAll`, 2026-12-29)** — Each program has its own tab, console, input, exit state and Stop, and each debug session its own stepping and values (`ProgramRun`, `DebugRun`). At most 16. Refused with a reason: a second `bootRun`, Gradle task, Hot Reload module or fixed debug port, and another program of a module that is running.
- **Java refactoring dialogs (`Change Signature`, `Move`, `Safe Delete`, `Extract Interface`, `Pull Members Up`, `Push Members Down`, 2026-12-29)** — Worked out in Wayfarer's own JDT LS extension, with a preview and one Undo step; a change that adds compile errors is refused. Java only. The remaining limits are in `docs/todo.md`.
- **HTML in the system's web view and SVG by Svg.Skia (2026-12-29)** — `Avalonia.Controls.WebView` shows a trusted folder's page from a loopback server (`ServedPage`, `PageServer`), with the drawn text and structure where there is no web view. `SvgGuard` bounds an SVG and reads its pictures from the open folder alone before Svg.Skia draws it, with `ZoomedPicture`'s keys. Theme icons keep Wayfarer's own reader (`SvgDrawing`). Run on Linux only so far; the remaining limits are in `docs/todo.md`.
- **The open folder gone from disk (`0f3ff4f05`, 2026-12-29)** — Looked at twice, 2 s apart (10 s where its drive went too), then left as Close Project leaves one. Files with unsaved changes stay open under a banner (Save Elsewhere, Close Without Saving, Open Worktree) and terminals stay. For a removed worktree the Welcome screen offers the repository's others. Differences: a watch of the folder above hears the folder go, every file with changes is kept rather than those elsewhere being saved first, and uncommitted DB Deck changes are asked about. Close Project now also puts the import notice away and does not empty a folder opened while it ends.
- **Recent projects that are gone (`b32804b1e`, `14ca8be72`, 2026-12-29)** — `RecentDisk` looks at recent folders off the window's thread. Missing ones are marked in every list, Remove Missing takes them off, and one whose worktree Git no longer lists is forgotten. A start gives a drive 2 s before it tries the next folder.
- **`--mcp-attach` joins the right window (`1f938cdb2`, `b3d6ff421`, 2026-12-29)** — An agent joins the window on the folder it names and brings none forward. Left out: `AppSocket`'s answer for a window started with `--no-mcp` and the refusal inside a window of a folder that another has open, as Wayfarer runs one window a process and its lock is per Git worktree; and the `PASSENGER_RELAY_MEET_READ` test hook.
- **Conflict handling, scroll position and Linux input (2026-12-29)** — Apply Changes defaults to returning to the conflict. Reopen Conflict restores Git’s index stages before commit and leaves the working file alone (`f0abaf83c`, `ea609050e`). KeepPlace retains the top line as folds arrive (`d206cfd08`). X11 dead keys and Compose work with IBus (`638054c34`). These are targeted vendor edits at the existing pin.
- **DB Deck safeguards (2026-12-29)** — Distinguish same-named connections and refuse ambiguous agent selections (`8bb2526cf`), confirm whole-table UPDATE and DELETE (`743b9fd79`), warn about values that do not fit (`f5408e808`), keep the cell being edited on Save, Build and Run (`80aee7c71`) and recover unsaved SQL consoles from private drafts (`8e8f8c852`).
- **Git and editor (2026-12-29)** — Diffs start at the first change and use the full width for added or deleted files (`dd8681b5f`, `269f50f7b`). Skip redundant Git reads (`294eee4b9`) and show worktree removal progress (`2a9efc96b`). Added relative line numbers (`61b20c4f3`), Copy Path with Line (`30b1277ae`), disabled unavailable Undo and Redo (`e10343c36`), whole tabs in Hidden Tabs (`d784f1f97`, `51228c005`, `5a36eca93`, `9d9a8016f`) and inline colour editing (`86da11776`, `bd45325ea`). A bounded scanner recognizes common markup and JVM literals. Named JavaFX constants require the full qualifier.

- **A save on Linux asks before it replaces a file (`bc3618caf`, #3709, v0.5.10, 2026-12-27)** — `SavePanel` gets the name as it was typed, and `Pickers.SaveAsync` adds the extension and asks about the file of that very name. DB Deck’s export and Export Breakpoints ask through it, and `PickersTests` fails a save panel asked anywhere else. Windows’ and macOS’ panels ask for themselves, as before. `PickersTests` run on Windows too. Left out: the `UiRulesTests` change, as Wayfarer has no such rule.

- **Wide query results show at once (`612dfc7f5`, #3732, v0.5.10, 2026-12-27)** — A pass over many cells (`Table.Cells`: fitting columns, a frame, a sort, Filter Rows, a copy, a screen reader’s text) and an agent’s query answer read the known secrets once, not once a cell. What is masked stays the same (`CellMaskingTests`). Left out: `TableSearch`, part of the table viewer.

- **A console's failed transaction (`2c2801b19`, 2026-12-27)** — From branch `1.0.0`, ahead of a sync: a commit PostgreSQL answers by rolling back is no longer said to have saved, and a script's own `COMMIT` and `ROLLBACK` end the console's transaction. Adapted with clearer wording, a check before the commit is sent, and a commit whose answer is lost said as unknown. The rest came on 2026-12-30: Run is refused while the commit drop-down shows another mode than the console is in, and the log says why a console changed mode or let go of its connection (without upstream's stack trace).
- **Stopping an import or export (`e11ca3519`, 2026-12-30)** — From branch `1.0.0`. Stop never ended them here, but nothing else did either. Stop Background Work (Tools, and a button in the status bar) and Stop Database Operation now do, and leaving the folder asks first. Work that cannot be stopped partway no longer offers it.
- **A found connection's own name (`5bfefa67a`) and a console's database named in what it says (`fa6f09c41`)** — Compared on 2026-12-30: both were already here. Added: a change of name alone no longer touches the connection's secret or server, and a test.
- **Vendor update to `32c967849` (2026-12-23)** — Brings two-byte Windows code pages (`ab245f6ee`), the system’s wheel lines (`8536bd722`), a scrollbar and ruler that fit at once (`622e14086`), the caret kept in sight as a view shrinks (`fa3a140d9`, `292d1bc0d`), cheaper signpost scrolling (`442c2345e`), no layout in a closed window (`fce794da1`), Windows screen reader order (`bef709bef`), nearest-answer trust rules (`eacaad6f0`) and the Vim engine work.

- **DB Deck (`32c967849`, asked for by the user, 2026-12-24)** — `Database/` whole, with the grid of `Tables/` it shows rows in, `MainWindow.Database`, the graph drawing its schema diagrams use, `ContainerSecrets`’ masking and the agents’ `database` tool: 14 kinds of database over Passenger’s .NET drivers, their explorer, table data, query consoles, plans, DDL, diagrams, schema comparison, import, export, SSH tunnels and cloud sign-ins. In place of a .NET project’s settings, connections are found in Spring’s, Quarkus’s and Micronaut’s `application` files (`ConfiguredDatabases`, `JdbcUrls`) and the folder’s database files. An agent opens a server the folder’s files name only once the person has. `SqlAssist` is an `IFileAssist`. Left out: AppHost, compose and EF Core connections, the grid under a tool window’s titles (`CellGrid.Listing`), the table viewer of CSV and workbook files, DuckDB’s engine as a download (it ships in the app) and the setting for SQL keywords’ case ([`docs/todo.md`](todo.md)).
- **Containers window (`32c967849`, 2026-12-24, asked for by the user)** — The engine through the person's `docker` CLI and context (Docker, Podman, WSL Containers' `wslc`): Compose projects, services, containers, images, volumes and networks; a row's Log, Stats, Files and Details; start, stop, restart, pause, remove, pull, scale, prune, inspect and shell; secrets masked by `ContainerSecrets`; an image's Docker Scout check; BuildKit's checks on a Dockerfile and Compose's on a compose file, in Problems; and the agent tools `containers`, `container_exec` and `container_action`, the last two refused in an untrusted folder. In `Shell/Containers/`, `EditorWindow.Containers.cs` and `WayfarerTools.Containers.cs`. Wayfarer's own: Compose Up and Compose Down on a compose file, Start Docker Desktop as an action, and logs in `ProgramConsole`. Also Wayfarer's own, from a security review: a project's compose files, which image labels can name, are read only in trusted folders and never from a share; engine commands run in the home folder rather than the IDE's; masking reads at most 6 KB of a line; and an agent's call checks folder and trust again after the engine answers. Left out: running, debugging, profiling and publishing .NET services in containers (`ContainerRun`, `ContainerTools`, `ContainerConfigurations`, `Passenger.ContainerTools`), telemetry, Aspire, registry logins, compose quick fixes, `${VAR}` and override value hints, completion of image names, and Scout's marks on `FROM` lines.

- **Stop asks first (`ef8e91df7`, `23e4e619e`, 2026-12-24)** — Stop, Rerun and an agent’s `stop` ask a program run or debugged to end as Ctrl+C does, so JVM shutdown hooks run, and end it at a second press or after 35 s (`ProgramStop`). The debugger lets the program go first. Closing a window or folder, builds, test runs and profiled programs still end at once, as does a build wrapper’s batch file on Windows. Wayfarer also takes back the choice to ignore Ctrl+C that some launchers hand on (`ConsoleInterrupts`).

- **The system’s request to end (`9e747248c`, 2026-12-24)** — SIGTERM on macOS and Linux saves what Autosave may write, names the rest in the log and closes every window within 3 s, asking nothing (`SystemEnd`).

- **Agent sockets and exit codes (`715b26ac8`, `a6911abfd`, 2026-12-24)** — A headless Wayfarer takes SIGTERM before its window opens, any Wayfarer takes its own sockets away as it exits past the limit (`McpHost.LetGoAtExit`), and an agent’s relay takes away what a headless one it had to end left. The relay ends on SIGTERM as on the end of its input, with 0, for as long as its process lives. No `AppSocket` here: each window is a process of its own.

- **The end of a merge or rebase is heard (`8df6cdcce`, naming from `294eee4b9`, 2026-12-24)** — `GitWatcher` watches what the vendored `GitState` names, so `git merge --quit` or a rebase ended in a terminal clears the operation shown. Left out: `Git.StateHeld` and `StateWritten`, with which Passenger skips a second read after its own git commands. Wayfarer reads at every change heard, so it never took a state for known too early.

- **Menu keys everywhere (`c2cdba775`, 2026-12-24)** — The menu key and Shift+F10 open the menu of what has the keys as they go down, in the window, dialogs and the terminal (`MenuKeys`). Wayfarer’s window hears them after its keymap, so IntelliJ IDEA’s Shift+F10 still runs the program.

- **Find in Files starts from what Find in the file does (`fb7efa5c0`, 2026-12-24)** — A selection on one line as it is, else the caret’s word, else the folder’s last search with its choices. Find turned to Replace, or back, goes on with what it was asked. Each folder’s last search is kept while the window is open, as the scope and the mask are, not across a restart. Go to File and Go to Symbol still start from one selected word.

- **Menus as wide as their commands need, the arrow over popups (`35a127417`, `c67eacd14`, 2026-12-24)** — `MenuRows` lays out every menu. Without `Words`, an item counts as a name (stopping at 442 px) when its title quotes one or it shows no keys. The English main menu already fitted, so this shows with long shortcuts and small windows.

- **Dialog keys (`fd928588b`, `92878a9ef`, 2026-12-24)** — Left and Right (Up and Down where stacked) move along a dialog’s buttons, and a dialog opens with the keys in sight by the one rule of `IdeWindow.Keys.cs`, which Wayfarer’s own dialogs follow too. The trust question opens on Cancel. Kept as Wayfarer’s: in a question about something that lasts, Enter cancels whichever button has the keys, so its action takes Space or a click. Left out: the dialogs of declined features.

- **Docking outlines (`539a7be75`, `ba5902c15`, 2026-12-24)** — A dragged tool window is outlined where it will land (`DockHost.LandingOf`), fitted to Wayfarer’s older `Fit` and gutter. `187a2c835` does not apply: it mends `TwoPlaces`, two places’ tabs on one line, which Wayfarer’s edges and feet do not have. `DockLandingTests` holds the foot to naming every tab it has room for.

- **Trees stay on their rows (`1f4ce2b70`, 2026-12-24)** — `TreeList` moves its view with the rows it shows as others come or go above, in the Explorer and every other tree.

- **MCP instructions an agent reads whole (`49f741a6d`, 2026-12-23)** — Claude Code cuts a server’s instructions at 4,096 characters and Wayfarer’s attached ones ran to about 5,200, so the consent and trust rules were lost. They now go by task, with what a tool’s own description says left there, and `McpBoundsTests` holds both modes to the limit.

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
- **Cubicle's toolbar row and a menu bar a theme chooses (`a9e331969`, `52b903715`, `d8c47440d`)** — the menus have what the row holds, the row takes height from a compact theme, and Wayfarer's menu bar is on at first in every theme.
- **Empty-console caret line (`CodeEditor.MarksCaretLine`)** — Wayfarer's Build window is a list and Run/Debug consoles are terminals.
- **MCP tools tied to excluded .NET/unported features:** `app_binding_errors`, `app_details`, `debug_set_next_statement`, `clones`, `dependencies`, `telemetry`, `godot_editor`, `nuget_*`.

- **Passenger packaging (`2ded72d93`, `64153b125`, `a8cab581a`, `0c92c197c`)** — Wayfarer uses different distribution and signing workflows.
- **Profiler filter worker (`c00b8bad7`)** — Wayfarer already cancels superseded passes and waits for filtering before opening a selection.

### Reviewed in `873631443..d346150f2` (2026-12-20)
- **XAML value diagnostics (`8b7362dab`, `22a8a4b39`, `8e429cbe4`)** — .NET designers only.
- **Solution, `dotnet new` and ASP.NET changes (`999ac4e88`, `003259fb8`, `cb5343711`, `0a914e641`, `56e4dded7`, `c615a2046`)** — Wayfarer has its own JVM templates and builds.
- **`--click-name` by action id (`0d337e388`)** — the launch option is already declined.
- **Svg.Skia 6.0.0 (`12c3f4a75`)** — not a Wayfarer dependency then; it is since 2026-12-29 (Section 1).
- **Upstream’s website, glossaries, `CLAUDE.md`, flake notes, version pins and test-only commits** — nothing to port.

### Reviewed in `d346150f2..32c967849` (2026-12-23)
- **New Item and New Project over `dotnet new`, NuGet window, test frameworks, Roslyn load and restore, MAUI, Aspire, Godot, Unity, DB Deck and Containers changes** — excluded .NET features and subsystems (DB Deck and the Containers window have since been ported).
- **Graph pictures (`9918914f9` and what follows, #3361) and value charts (`1d7a5c438`)** — mostly draw the declined Dependency Map, schema, Aspire and Containers views.
- **Interface words following a language change (`981804dcb`, `5b5a9e37f`, `15d564bd0`, `03048e882`) and the German and Russian translations** — Wayfarer uses English literals.
- **`passenger FOLDER --run`, `--wait-for` screenshots, `site-shots`, the website, `CLAUDE.md`, `FLAKES.md`, version pins and test-only commits** — nothing to port.

### Reviewed in `32c967849..3bf648a33` (2026-12-29)
- Completion dismissal and fast live templates (`68bb6b1e2`, `4dc059247`) change the C# completion path. Wayfarer has its own completion model.
- MSBuild host process changes (`917ed2b2b`), Razor fixes and the managed debugger change concern .NET. No separate JVM port. The remaining translations, packaging, version pins, tests, CI and documentation need no shell work.

- **Windows program input encoding (`667a31c16`)** — Not applicable: Wayfarer runs programs in a pseudoconsole (`TerminalSession`), never over a redirected standard input.
- **WinForms guide's package version (`ebff048d9`)** — .NET only.

### Reviewed in `cafc75d1f..b9682dc5b` (2027-01-02)
- **German ToolWindows reviews (`#3860`/`6b3b66c9e`, `#3861`/`5d5a68b5a`)** — Wayfarer uses English literals directly.
- **Website previews page, share cards, Windows Forms guide updates, first-start shots, licence year bump (`cc857346f`, `1e728ebde`, `2310ef21b`, `60efe4788`, `87a83f028`, `4cf53be90`, `fb38d7f68`, `da34053ab`, `b9682dc5b`, release notes/version pins)** — upstream website, .NET WinForms guide, or release housekeeping.
- **v0.5.14 `.NET`/solution/container callers (`ContainerConfigurations`, `Dotnet`, `GlobalJsonSdk`, `ProjectEdits`, `SharedProjects`, `SolutionEdits`, `SolutionFilter`, `SolutionModel`, `WorkspaceModel`, `YarnPnp`, `ProjectInputs`, `ExplorerTree` solution items, `MainWindow.BreakpointFiles`, `MainWindow.Requests`)** — not present in Wayfarer (JVM IDE; Wayfarer's `FileIndex` already skips reparse points).

### Reviewed in `33a182be9..cafc75d1f` (2026-12-30)
- **JSON schemas and stylesheets from the web wait for trust (`a0dad6078`)** — Wayfarer downloads neither: HTML is withheld in an untrusted folder, and Markdown and SVG previews load local files alone. Apply it with the first feature that fetches one.
- **MSBuild project files and C# programs of other folders (`28ba2d1ae`, `f2440c026`)** — .NET only.

### Large Subsystems — Declined for Routine Syncs (Require Dedicated User-Requested Plan)
Do not bundle these into Passenger sync plans unless the user explicitly asks to build one as its own project:

| Subsystem | Upstream path | Reason deferred |
|---|---|---|
| Containers: running programs in them | `ContainerRun`, `ContainerTools` (~4k lines) | The window is ported (Section 1). Runs and debugging are .NET-specific and need a JVM design |
| Dev Containers | none | Only a proposal upstream (issue 589, open, no code on `main`, `0.6.0` or any pull request on 2026-12-24). Would be new work |
| HTTP: route discovery and OpenAPI | `Endpoints/` | The client is ported (Section 1). Discovery is ASP.NET-specific; Spring, Quarkus and Micronaut would be new |
| Table Viewer: workbooks and `.resx` | `Workbook.cs`, `ResourceTable.cs` | CSV and TSV are ported (Section 1) |
| Discord Rich Presence | `Discord/` (~0.6k lines) | Low priority unless requested |
| Web / JSON / YAML Language Servers | ~6.7k lines | Wayfarer focuses on JVM languages; web files have TextMate colouring |
| Code Coverage | `Testing/Coverage*` | Built for the JVM as Wayfarer's own on 2026-12-30, with JaCoCo's agent and XML report (`src/WayfarerWanderer.Jvm/Coverage`). Upstream instruments .NET, so its code is not ported |

---

## 3. Queued / Deferred for Future Syncs

### Optional ports reviewed through `873631443`
- Vim scrolling (`db97ca4fc`) still needs window wiring.

### Vendored, waiting for its window wiring
Vim engine work (`439ca3273`, `8362fdac7`, `43aaf6a5b`, `0335960da`, `51d02f2fe`, `8a0dee19f`, `9a15fa938`, `4e10a9d41`, `baecc1933`, `588e8354d`, `90dbf4271`, `9faa14e3b`, `9e8bab3c2`, `12fd7623b`) is in the vendor copy since `32c967849` and shows nothing until Vim mode is wired.

### Left on the unreleased `1.0.0` (2027-01-02)

Its database, editor, Git and run features picked on 2026-12-29 are ported (Section 1). Between `cc00f2c5b` and `6da701feb` there are 582 non-merge commits (mostly `.NET`/WinForms/WPF/ASP.NET/AOT/NuGet/Unity 7/F#/VB/Step-Back); `c0b299f17` (raw Linux symlink bytes) is already included via `b9682dc5b`. High-value bugfix cherry-picks queued for the next sync pass:
- **Git/VCS:** partial-line staging/unstaging (`441ae182c`), pre-commit hook index sync (`41eaf0fe9`), non-UTF-8 partial staging (`d4781a3c9`), Amend target guard (`9148f8f83`), multi-repo Commit actions (`64a960a19`, `809f7bbb2`), quit waiting on Git lock (`77d8817fb`), Abort Rebase/Skip Commit lists (`af65c0e38`, `56c006a44`), rollback/merge Undo fidelity (`3ab80a473`, `be31d0826`, `79fd4c12a`, `d65de0aff`, `4679f463b`), branch-vs-tag names (`7cb50dcd8`, `3f1ba8f48`).
- **DB Deck:** CSV import encoding/date parsing (`368a4536d`, `28b649257`), >28-digit decimals & `datetime2`/offset fidelity (`6610bb728`, `50230c3d1`, `edd1af6e4`), console close/transaction lifecycle (`136f78c7c`, `fefcb398d`, `437b9aa3f`, `854072aca`), POSIX `fcntl` lock guard (`a982aa4ff`), SQL quoting & tree filter (`563c7dfb6`, `1cd22c6d2`).
- **HTTP, Containers, Editor, Debugging & MCP:** binary HTTP bodies (`95904012b`), sticky HTTP env (`1529b0e68`), `.env` parsing (`f15dcb5e3`), Container Pull/Scale timeout removal (`7875469af`), diff whitespace & scroll bounds (`f24b2aef5`, `8be227c87`), scaled hover/completion cards (`d1ca62963`), line-range links (`4a12ffa7d`), agent focus stealing & bounded log tails (`fe0437b18`, `2497ae9ad`, `477a20202`), multi-file close/Undo safety (`ebef8872e`, `871e4fe63`, `f58cd21a3`), plus `Porta.Pty 2.2.7` (`041f86f54`) and `Meziantou.Framework.Mermaid 1.0.23` (`4ddd1872a`).
- **Deferred larger `1.0.0` features (require dedicated plans):** Agent UI inspection (`ui_show`, #3851), MCP tool consolidation & `code_usages` (#3435/#3436), `.passenger` shared settings/state layout (#2893/#3872), Go to Declaration → Usages (`fe53d1a0e`), edit-tracking Coverage/Profiler marks (`1d19afa95`, `461ec23ef`).

### Larger Optional Gaps (Tracked in `docs/todo.md`, Build Only When Prioritized)
- **Vim mode** — engine is vendored; window key ordering and Settings wiring are not done yet.

---

## 4. Ledger Maintenance Rules

Every time a Passenger sync or audit finishes:
1. Update **Vendored copy** (if `vendor/passenger.json` changed) and **Last full feature/action audit** commit + date. For a review of commits alone, update **Last commit triage** and leave the full audit as it is.
2. Move ported items from Section 3 into Section 1.
3. Add any newly reviewed and rejected upstream commits/features to Section 2 with a one-line reason so future sessions never re-audit them.
