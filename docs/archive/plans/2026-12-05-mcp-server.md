# Wayfarer as an MCP server, as Passenger is

**Status:** plan (2026-12-05). Phases 0–4 done and reviewed.

**Goal** An agent (Claude Code, Codex, OpenCode, Claude Desktop) drives the Wayfarer window the person has open, the way
it drives Passenger today: it reads and edits code through the editor, asks JDT LS and `kotlin-lsp` about symbols,
builds, runs, tests and debugs through the window's own controllers, and the person sees each step and is asked before
anything changes.

**Architecture** Copy Passenger's transport, admission and proxy code (`src/Passenger.App/Mcp/`) into
`src/WayfarerWanderer.App/Mcp/` as headed copies, as the shell copies are. Write the tools fresh over
`ProjectSession`, `EditorWindow` and `JvmLanguageClient`: Passenger's `PassengerTools*.cs` is built on Roslyn, MSBuild
and its own `ProjectSession`, so only its shape (names, parameters, descriptions, answer records) carries over.

## What Passenger has

Upstream `main` (`91ab762a`, after v0.4.6) has 28 files, about 14,200 lines, in `src/Passenger.App/Mcp/`, plus
`Settings/SettingsDialog.Mcp.cs`, the `McpServer`/`AgentFolders` settings and the flags in `LaunchOptions.cs`. It uses
`ModelContextProtocol.Core` 2.4.0. It reaches agents three ways (`McpHost`):

| Mode | What it is | Files |
|---|---|---|
| **Window socket** | Each window listens on a Unix socket in the user-only socket folder, with its folder written beside it. Each connection is its own MCP server over the same tools. Calls wait until the person lets the agent in. | `AgentSocket` (705), `PeerTransport`, `AgentAdmissionDialog`, `AgentToolDialog`, `AgentAnswers`, `AskedArguments`, `AgentCall` |
| **`--mcp-attach [PID] [FOLDER]`** | The command the agent starts. It answers `initialize` and `tools/list` itself, and at the first tool call it joins the window whose folder holds the agent's folder. With none open it has the running process open the folder (`AppSocket`, `PID.open`) or starts Passenger on it. On macOS and Linux it takes its own place from an updated app (`RelayTransport`). | `McpProxy` (991), `AppSocket`, `RelayTransport` (414) |
| **`--mcp [FOLDER]`** | A whole IDE with no window on stdin/stdout, for an agent of its own. It trusts its folder and asks nothing. | `McpHost` (417), `HeadlessPlatform` |

The tools are 72 methods with `[McpServerTool]` on `PassengerTools` (`PassengerTools.cs` 4,603 lines plus 11 partials).
Each runs on the UI thread through `OnUi`. A tool that is not `ReadOnly` asks the person before each call
(`AgentToolDialog`: this call, or this tool until the agent disconnects; `request_full_access` covers every tool). An
untrusted folder refuses the tools that run its code (`McpTools.Untrusted`). Answers past 40,000 characters are cut
with a `more` hint. `AgentReach` checks every path a tool takes. The upstream tests are 52 `Mcp*Tests.cs` files in
`tests/Passenger.Tests`.

## What Wayfarer already has

- `ModelContextProtocol.Core` 2.4.0 is pinned in `vendor/passenger/Directory.Packages.props`, which Wayfarer imports.
  Only a `PackageReference` and the lock file entries are missing.
- `IdeLog.Mcp` (`mcp.log`) and the console-to-log redirect for agents' calls came with the `IdeLog.cs` copy.
- `SocketFolders` (Passenger.Core) is already used for Git's askpass socket (`Shell/Vcs/GitAsking.cs`).
- Workspace Trust (`EditorWindow.Trust.cs`, `ProjectSession.IsTrusted`, Settings' Trusted Folders) maps onto
  `McpTools.Untrusted`.
- `Shell/Vcs/VcsController`, `Shell/Terminal`, `Shell/Settings`, `ActionRegistry` and Find/Replace in Files are
  Passenger copies already, so the `vcs_*`, `terminal_run`, `settings*`, `ide_action*` and `*_in_files` tools port
  with little change.
- `SettingsDialog.cs` says the MCP page was cut, so its place is known.
- Wayfarer is one window per process. A new window is a new process (`--new-window`). So each process has exactly one
  window socket, and the `AppSocket` "open it in this process" path becomes "start Wayfarer on the folder".
- The app is ReadyToRun, not trimmed, so the SDK's reflection over `[McpServerTool]` methods works as it is.

## Tool map

How each Passenger tool lands. **Ready** means Wayfarer has the operation and only needs the tool. **New** means
something under it is missing. **Out** means it doesn't apply.

| Group | Tools | Wayfarer backing | State |
|---|---|---|---|
| Workspace | `workspace`, `open`, `save_all` | `ProjectSession` (root, modules from `WorkspaceSnapshot`, `LaunchConfigurationStore` + `GradleRuns`, trust, server states), editor tabs | Ready |
| Editor | `editor_text`, `edit` | Editor documents. Edits are one Undo step, and the agent's tab opens behind the person's | Ready |
| Navigation | `outline`, `find_symbol`, `symbol_info`, `definition` | `textDocument/documentSymbol`, `workspace/symbol`, `hover`, `definition` (all in `JvmLanguageClient`) | Ready |
| Navigation | `usages`, `hierarchy` | `textDocument/references`, `textDocument/implementation`, `typeHierarchy/*`: no request or UI exists yet | New (worth adding Find Usages to the UI at the same time) |
| Problems | `diagnostics` | `JvmDiagnostics`, `ProblemsToolWindow`, plus import health (`JdtImportHealth`) in the answer | Ready |
| Fixes | `code_actions`, `apply_code_action` | `QuickFixes`. Same limit as the UI: no multi-file edits and no `java.action.*` commands (`docs/todo.md`) | Ready (limited) |
| Refactor | `rename`, `format` | `textDocument/rename` + `MixedMethodRename`, `Reformatting` | Ready |
| Refactor | `refactor` | JDT LS refactorings come as code actions (extract method/variable, organize imports) | New, later |
| Search | `find_in_files`, `replace_in_files` | `EditorWindow.FindInFiles` | Ready |
| Build/run | `build`, `run`, `stop`, `output` | `JvmBuild.BuildAsync`/`BuildModuleAsync`, `JvmLaunch`, `RunToolWindow`, `ProgramConsole` | Ready |
| Tests | `tests_list`, `tests_run` | `JunitTestModel`, `TestToolWindow`, `JunitResults` | Ready |
| Debug | `breakpoint_set`, `debug_start`, `debug_step`, `debug_continue`, `debug_pause`, `debug_evaluate`, `debug_state`, `debug_input` | `JvmInteractiveDebugger` / `JvmDebugSession` (set breakpoints, step in/over/out, continue, pause, evaluate) | Ready |
| Debug | `debug_attach` | JDWP attach exists in `JvmInteractiveDebugger` but has no UI. Check it before offering the tool | New |
| Debug | `debug_set_next_statement` | The JVM can't move the instruction pointer | Out |
| Reload | `hot_reload` | Compose Hot Reload (`EditorWindow.HotReload.cs`). JDWP HotSwap would be new | Ready for Compose |
| VCS | `vcs_status`, `vcs_commit`, `vcs_log`, `vcs_checkout`, `vcs_stash`, `vcs_resolve` | `Shell/Vcs/VcsController` (a Passenger copy) | Ready |
| IDE | `terminal_run`, `settings`, `settings_set`, `ide_actions`, `ide_action` | `Shell/Terminal`, `Shell/Settings`, `ActionRegistry` | Ready |
| IDE window | `app_windows`, `app_tree`, `app_screenshot`, `app_click`, `app_type`, `app_key`, `app_scroll` with `app ide` | The window's own Avalonia tree. This is the in-process half of `PassengerTools.App.cs` | Ready (IDE window only) |
| Debuggee UI | the same `app_*` on a launched Swing/JavaFX/Compose app | Needs a Java agent inspector inside the program | Out for now |
| Local History | `local_history*` | Wayfarer has no Local History | Out |
| .NET-only | `nuget_*`, `containers`, `container_*`, `profile`, `telemetry`, `godot_editor`, `app_binding_errors`, `app_details` | none | Out |
| Java-only (new) | `library_search`, `library_add` (in place of `nuget_*`), `jdks`, `project_structure` | `MavenCentral`, `MavenLibraryDialog`, `JdkRegistry`/`JdkDownloads`, `ProjectStructureDialog` model | New, later |

The **Untrusted** list for Wayfarer: `build`, `run`, `debug_start`, `debug_attach`, `tests_run`, `hot_reload`,
`terminal_run` and `library_add` are refused while the folder isn't trusted. Their Maven/Gradle wrappers would run the
repository's code. `library_search` asks only Maven Central, so it stays allowed.

## Phase 0: groundwork (one commit)

- [x] Add `<PackageReference Include="ModelContextProtocol.Core" />` to `WayfarerWanderer.App.csproj`, then restore and
  update `packages.lock.json` (the README restores with `--locked-mode`).
- [x] Extend `LaunchArguments` with `--mcp-attach [PID] [FOLDER]` and `--no-mcp`, keeping "an unknown flag is fatal".
  Leave `--mcp` for Phase 5.
- [x] `--mcp-attach` runs before Avalonia or Velopack's startup writes anything. Stdout belongs to JSON-RPC, so check
  that `VelopackApp.Build().Run()` and the first-start code print nothing in that mode.
- [x] Names: server `wayfarer` (title "Wayfarer Wanderer"), variables `WAYFARER_MCP_*` / `WAYFARER_START`, socket folder
  `SocketFolders.For(StateStore.DefaultRoot)` (already Wayfarer's state root through `Product`).
- [x] Decide what `[IdentifierHome]` (a Passenger.Analyzers attribute on the copied constants) becomes: keep the
  analyzer rule or drop the attribute from the copies.

### Phase 0 outcome

- **Package.** `ModelContextProtocol.Core` 2.4.0 is referenced by the App, and both lock files (App and Tests) carry it
  and `Microsoft.Extensions.AI.Abstractions` 10.11.0. Both are already in the vendored `THIRD_PARTY_NOTICES.md`, which
  ships as `notices/Passenger/`.
- **Flags.** `LaunchArguments` has `McpAttach`, `AttachTo` and `ListenForAgents`, and parses as Passenger's
  `LaunchOptions` does: a PID only straight after `--mcp-attach` and only digits (`0` or past `int` is fatal), FOLDER
  optional (null means the agent's working folder, as in Passenger) and, when given, a folder that exists (made
  canonical with `PathNames.Canonical`, as Passenger's is), and no other flag with `--mcp-attach`. As in Passenger, an
  empty argument names nothing, anything that begins with `-` is a flag, and a path the system can't read is a
  `FormatException` (exit 2). `--no-mcp` goes with a folder or `--new-window`. Passenger refuses `--new-window --no-mcp`,
  but in Wayfarer each window is its own process, so the pair is allowed. Any flag given twice is now fatal,
  `--new-window` included. `--mcp` stays an unknown flag, until Phase 5. Nothing reads `ListenForAgents` yet. Phase 1's
  `AgentSocket` will.
- **Clean stdout.** `Program.Main` now parses the command line before Velopack, right after `StateStore.NameWhole()`, and
  `--mcp-attach` returns there. That is before Velopack, Avalonia, `IdeErrors` and the first-start questions, and before
  anything that writes to stdout. For now it says `--mcp-attach is not served by this build yet` on stderr and exits 2.
  Phase 1 replaces those two lines with `McpProxy`. Everything that runs before that point (`ThisCopy.Read`,
  `NameWhole`) writes to stderr or to nothing. Git's askpass and gpg helpers are skipped when the command line has
  `--mcp-attach` (see the review below). Velopack only runs on Windows installs, and `VelopackApp.Run()` logs to its
  file (`velopack.log`, with `ConsoleVelopackLogger` opt-in only). So even a window start writes nothing to stdout, but
  attach skips it anyway. An installer's hook (`LaunchArguments.IsInstallerHook`) goes to Velopack before the command
  line is parsed.
- **Names.** These are in `Mcp/McpNames.cs` (Wayfarer's own file, not a copy): `Server` `wayfarer`, `Title`
  `Program.Name`, `StartVariable` `WAYFARER_START`, `StartedForVariable` `WAYFARER_STARTED_FOR`, `ProgressVariable`
  `WAYFARER_MCP_PROGRESS_MS`, `ServerLimitVariable` `WAYFARER_MCP_SERVER_WAIT_MS`, and `SocketFolder`
  (`SocketFolders.For(StateStore.DefaultRoot)`). Phase 1's copies name these and don't declare their own:
  `McpProxy.StartVariable`, `AgentCall.EveryVariable`, `PassengerTools.ServerLimitVariable`, and `McpHost.ServerInfo`
  plus the `"passenger"` given to `StreamServerTransport`. The `--mcp`-only `PASSENGER_MCP_LANGUAGE_SERVER` and the relay's
  `PASSENGER_RELAY_SESSION` come with Phase 5.
- **`[IdentifierHome]`: dropped from the copies.** Wayfarer's projects don't import `vendor/passenger/Directory.Build.props`,
  so Passenger.Analyzers (PSG0001) never runs on them. The earlier shell copies already drop the attribute (for example,
  `Shell/Theme/SystemContrast.cs` keeps `WAYFARER_SYSTEM_CONTRAST` without it).
- **Tests.** `tests/WayfarerWanderer.Tests/Mcp/McpLaunchTests.cs` covers parsing (PID and folder, the fatal cases, `--no-mcp`,
  installer hooks). It also starts the built app host with `--mcp-attach`, with no display, and checks that stdout is
  empty, stderr has the Phase 0 stub's own words and the exit code is 2.
- **Suite.** The full suite ran in an omabox box: 744 passed, 69 skipped and 5 failed. All 5 were Gradle imports
  (`WorkspaceImportTests` ×2, `NewProjectTests` Gradle ×3) failing with "Unsupported class file major version 71". The box's
  HOME is `/home/sbx`, so `JdkRegistry.Installed()` can't see the host's mise JDKs and falls back to the system's JDK 27,
  which Gradle 9.7.1 can't run. With `JAVA_HOME` set to the host's temurin-26, the same 14 cases pass in the box. Later
  phases should run the suite in a box with `--env JAVA_HOME=…temurin-26`.

### Phase 0 review

Reviewed `05cd85bd` against `928e60a4` and Passenger `91ab762a`: six important findings and two nits. Each was checked
against the code before it was settled. The fixes are one commit after `05cd85bd`. Each new test was run against the
Phase 0 code first and failed there.

1. **Attach took malformed folder arguments, and `--mcp-attach ""` aborted the process.** Confirmed: `Path.GetFullPath("")`
   threw an `ArgumentException` that Main doesn't catch. `-1`, a folder that isn't there and `file/` all reached the stub.
   *Fixed* in `LaunchArguments`, following Passenger's `LaunchOptions`: an empty argument names nothing, anything that
   begins with `-` is a flag (so `-1` is an unknown flag), and a path the system can't read becomes a
   `FormatException` (exit 2). An explicit attach FOLDER must pass `Directory.Exists` before `PathNames.Canonical`.
   These rules hold for a window's command line too, except that a window still takes a folder that isn't there (a
   recent folder since moved, which the window reports). Tests: `AnEmptyArgumentNamesNothing`,
   `APathTheSystemCannotReadIsFatal`, `AttachRefusesASecondFolderAFileOrAFolderNotThere` (real temporary folder and
   file), the new `AnythingElseIsFatal` cases, and `AttachThatCannotBeReadSaysWhyOnItsErrorStream` plus
   `AttachWritesNothingOnStandardOutput("")` against the built app.
2. **Git's helpers could take an attach.** Confirmed: with `PASSENGER_GPG` set, `GpgLoopback` ran it with the attach's
   arguments, writing them to stdout. `PASSENGER_GIT_ASKPASS` claimed the one-argument `--mcp-attach`. Passenger has
   the same order. *Fixed:* Main skips both helpers when the command line has `--mcp-attach`
   (`LaunchArguments.AsksForAttach`), which git never passes to either. Test: `GitsHelpersNeverTakeAnAttach`, which
   runs the app with `PASSENGER_GPG` or `PASSENGER_GPGSM` set to `/bin/echo` as a stand-in, or `PASSENGER_GIT_ASKPASS`
   set to a socket that isn't there, with and without a folder.
3. **Parsing before Velopack broke installer hooks.** Confirmed against Velopack 1.2.161's `VelopackApp.Run`: it
   matches `args[0]` case-insensitively against `--veloapp-{install,updated,obsolete,uninstall}` and the former
   `--squirrel-*` names, with a version after it. The parser skipped only a case-sensitive `--velo` prefix, so
   `--VELOAPP-INSTALL 0.4.0` and `--squirrel-install 0.4.0` exited 2, while `--mcp-attach --velo-typo` reached the stub.
   *Fixed:* on a Windows install (`sq.version`), `LaunchArguments.IsInstallerHook` (Velopack's table) hands the hook to
   Velopack before anything is parsed, and Velopack ends the process. The parser no longer skips `--velo…`, so
   such a token is an unknown flag. Velopack's Update.exe signals the first run through `VELOPACK_FIRSTRUN`, not an
   argument (checked in `install.rs` at the same Velopack commit). So `RecentShortcutsTests` no longer expects
   `--veloapp-firstrun` to be ignored. Tests: `InstallerHooksAreVelopacks` and the Velopack cases in
   `AnythingElseIsFatal`. `OnAWindowsInstallHooksAreVelopacksAndAttachLeavesFirst` copies the app beside a
   `sq.version` and checks that the attach leaves first and that both hook spellings reach Velopack (no `wayfarer:`
   diagnostic, exit code not 2). It's Windows-only and hasn't been run yet. These Linux checks skip it.
4. **Phase 1 needs startup paths for the windows the proxy starts.** Agreed. Wayfarer has no `--headless`, and
   `AcceptanceRunner` closes its window, so a literal port's headless child would exit before its socket exists. A
   visible child on fresh state would put up the first-start overlay over the frame. *Settled in the plan:* Phase 1
   now has items for "A headless child for the tests" (`--headless`, alive until stdin closes) and "A window started
   for an agent" (consumes `WAYFARER_STARTED_FOR` and leaves the first start for the next launch with a kept marker,
   since `UsedBefore` alone would be spent).
5. **Phase 1 needs an AppImage launch target.** Agreed. `AppRun` execs the mounted `usr/bin/WayfarerWanderer.App`, so
   `Environment.ProcessPath` would leave the detached window on the proxy's mount. *Settled in the plan:* Phase 1's
   "What the proxy starts" item launches `ThisCopy.AppImage`, detached, with stdio never the agent's, through one
   helper that Phase 2's setup commands share.
6. **The socket needs admission in Phase 1.** Agreed. Passenger's `ConnectedTool` admits before every call, read-only
   ones included, and an unconditional yes would open the project to any same-user process. *Settled in the plan:* a
   minimal admission item moved into Phase 1 (`AdmitAsync` copied; `LetsAgentsIn` true only for the headless window;
   otherwise a plain Allow or Don't allow question once per connection). Phase 2 keeps Always, `AgentFolders`,
   `McpServer` and the restyled dialogs.

Nits:

1. **The process test passed for an unknown-flag rejection too.** *Fixed:* `AttachWritesNothingOnStandardOutput` and
   the helper tests assert the stub's own words (`--mcp-attach is not served by this build yet`). Malformed command
   lines have their own test, which asserts the parser's words and not the stub's.
2. **The checklist and checks pointed to the wrong phases.** *Fixed:* the Phase 0 checklist says Phase 5 for `--mcp`,
   and "Order and checks" says Phase 0's check is the CLI subprocess test, with live Claude Code attach checks from
   Phase 1 on.

**Suite after the fixes.** The build had 0 warnings. The focused run (`McpLaunchTests`, `RecentShortcutsTests`,
`NoPassengerInUiTests`) had 50 passed and 2 Windows-only skips. The full suite in a box with `JAVA_HOME` at temurin-26
had 850 tests: 799 passed, 44 skipped and 7 failed. Six of the failures were picture tests writing PNGs to
`artifacts/test-results`, which the box mounts read-only. One was `FxmlControllerSyncTests`, an import of a temporary
project that failed under the full run's load. With `omabox up --overlay artifacts/test-results`, all 17 cases of those
tests passed, the whole FXML class included. Later boxes should be started with that overlay.

## Phase 1: the window listens, and agents attach (read-only tools)

Copy, each headed `// From Passenger 91ab762a src/Passenger.App/Mcp/<file>, MIT (notices/Passenger/LICENSE).`, and
adapt `MainWindow` to `EditorWindow`:

- [x] `McpTools` (names, Wayfarer's set only), `McpHost` (instructions rewritten for Java/Kotlin, `ServerInfo`,
  `ToolMethods`, `Lean`, `AnswerJson`), `PeerTransport`, `AgentCall`, `AgentSocket`, `AgentAnswers`, `AskedArguments`,
  `AgentReach` (reduced to the open folder, plus read-only JDK sources and Maven library sources that Go to Declaration
  opens).
- [x] `McpProxy` without `Follow`/`RelayTransport`. Joins the process whose window folder holds FOLDER. With none, it
  starts Wayfarer on FOLDER and waits for that window's socket. Following an update comes in Phase 5.
- [x] **What the proxy starts, apart from itself.** Started detached (`ChildProcesses.StartApart`), with
  `WAYFARER_STARTED_FOR=agent`, and with stdin, stdout and stderr never the agent's. The target is the installed app the
  person would start, not always `Environment.ProcessPath`: inside the AppImage it's `ThisCopy.AppImage` (captured
  before Main clears `APPIMAGE`), so the new window runs its own AppImage runtime and mount and doesn't depend on the
  proxy's mount, which goes away when the agent disconnects. On macOS it goes through LaunchServices (`open --env … -a`),
  as in Passenger. Phase 2's setup commands need the same stable path, so share one helper.
- [x] **A window started for an agent.** The window consumes `WAYFARER_STARTED_FOR` at start and takes it out of its
  environment, so nothing it runs inherits it. It doesn't put up the first-start overlay, which disables the frame. That
  question is kept for the person's next launch, so `ShowFirstStartOnce` needs a kept marker (Passenger's
  `UpdatesState.FirstStartLeft`). Today it reads only `StateStore.UsedBefore`, which this start would spend.
- [x] **A headless child for the tests.** `--headless [FOLDER]` in `LaunchArguments` (Passenger's flag: a person's
  window on the headless platform, refused with `--mcp-attach` and `--no-mcp`). It opens a real `EditorWindow` and
  `ProjectSession` on the folder and keeps it and its socket alive until its stdin closes, which ties its life to the
  proxy's. Under `WAYFARER_START=headless` the proxy starts this build that way, as a child with redirected streams, in
  place of the installed app. `AcceptanceRunner` can't stand in for this: it runs a script and closes the window.
- [x] **Minimal admission, which the socket needs from its first call.** Passenger's `ConnectedTool` calls
  `AgentConnection.AdmitAsync` before every call, read-only ones included. Copy that, and don't replace it with an
  unconditional yes: that would let any same-user process read the project through the socket. The Phase 1
  `EditorWindow.LetsAgentsIn` is true only for a window nobody is at (the headless one, Passenger's `AgentsUnattended`).
  Otherwise `AskToLetInAsync` asks once per connection, Allow or Don't allow, in a plain `ConfirmDialog`. There's no
  Always and no setting yet. The question goes away once no call waits, and a later call asks again, as in Passenger.
- [x] `WayfarerTools` (partial class, one file per group), with the read-only tools first: `workspace`, `open`,
  `editor_text`, `outline`, `find_symbol`, `symbol_info`, `definition`, `diagnostics`, `find_in_files`, `vcs_status`,
  `vcs_log`, `settings`, `ide_actions`, `app_windows`/`app_tree`/`app_screenshot` for `app ide`.
- [x] Wait for the language server and the import, as Passenger waits (`ServerLimit`, `WAYFARER_MCP_SERVER_WAIT_MS`), so a
  tool called during the JDT LS import waits instead of answering half a workspace.
- [x] Tests (`tests/WayfarerWanderer.Tests/Mcp/`): an in-process MCP client over a headless window's socket on
  `tests/fixtures/jvm/maven`, plus `--mcp-attach` started as a child with `WAYFARER_START=headless`, which must publish
  its socket and answer before the test closes its stdin. Port the patterns from `McpAttachTests`,
  `McpNavigationTests`, `McpReachTests` and `McpLongAnswersTests`. Also: admission (asked once per connection, no
  answer as a refusal, the headless window unasked), a window started for an agent leaving the first start for the next
  launch, and the launch target inside an AppImage (`ThisCopy.AppImage`, not the mounted program).

**Done when** `claude mcp add wayfarer -- <path> --mcp-attach` in a Maven project lists the tools, joins the open window
once the person lets it in, and answers `workspace`, `outline` and `definition` on a Java→Kotlin call.

### Phase 1 outcome

Commits: `cad16a9` (code and tests) and the plan update after it.

- **What was done.** The copies listed above are in `src/WayfarerWanderer.App/Mcp/`, each with the Passenger header.
  `McpTools` keeps every Passenger name Wayfarer will serve, plus `library_search` and `library_add`. Its `Untrusted`
  table is build, run, debug_start, debug_attach, tests_run, hot_reload, terminal_run and library_add. `McpHost` has new
  Java/Kotlin instructions. `McpProxy` has no relay. `InstalledApp` is the shared launch helper: `ThisCopy.AppImage ??
  Environment.ProcessPath`, or `open --env … -a` on macOS. The window side is in `EditorWindow.Agents.cs` (socket,
  admission dialogs, `AgentsUnattended`, `AgentAnswerLimit`) and `EditorWindow.AgentCode.cs` (what the code tools ask the
  language servers). The tools are `WayfarerTools.cs` (workspace, open, editor_text, and the shared `OnUi`, `Numbered`,
  `Size` and `Room` helpers from `PassengerTools.cs`), `.Code.cs` (outline, find_symbol, symbol_info, definition,
  diagnostics), `.Ide.cs` (find_in_files, vcs_status, vcs_log, settings, ide_actions) and `.App.cs` (app_windows,
  app_tree and app_screenshot for `app ide` only). Every tool is ReadOnly except `open` (Destructive=false). It asks
  before it replaces another folder in a person's window.
- **The start for an agent.** `McpProxy.CheckVariables()` runs in Main's parse block. It takes `WAYFARER_STARTED_FOR=agent`
  out of the environment and makes any other value, or a `WAYFARER_START` other than `headless`, fatal (exit 2).
  `ShowFirstStartOnce` follows Passenger: a start for an agent writes `firstStartLeft` in the state folder and shows no
  question. The next start of a state folder with that marker asks the question and removes the marker.
- **`--headless [FOLDER]`.** It's refused beside any other flag, and `--mcp-attach --headless` is refused too.
  `McpHost.RunHeadless` trusts every folder. It runs an `EditorWindow` with `AgentsUnattended` on the headless platform
  until stdin ends.
- **Changed from the plan.**
  - Ending the headless window: a window's `Closing` cancels and closes again after its session ends, which is after a
    plain `MainLoop` stops. So `RunHeadless` first calls `ShutAgentsOut()` (the socket goes at once), then runs the loop
    until `Closed`, for at most 10 s. The proxy gives the headless child 12 s, not `EndLimit`'s 3 s.
  - Java→Kotlin `definition`: JDT LS answers `[]` for a call into the bridged Kotlin classes, because they have no
    source. Its hover card still names `example.GreetingKt.message`. So when a Java definition is empty, the tool reads
    the class from the card (`EditorWindow.QualifiedInCard`), finds the facade or class file under the Kotlin source
    roots, and gives the `fun`/`val`/`var` (or class) line found in its text. That isn't asked of kotlin-lsp: in the box,
    kotlin-lsp didn't answer a documentSymbol within the 2-minute limit. A `jdt://` answer goes through the same mapping
    (`KotlinClassOf`). An empty answer is logged in `mcp.log` with the server's raw reply.
  - `diagnostics` reads the problems the window already has (`workspaceDiagnostics`), after asking the file's server
    once. It has no Problems-window groups (toolset, build).
  - `settings` lists `AppSettings` as JSON names, values and kinds. It has no choices or ranges yet.
  - `vcs_log` takes `count` and `before`. Path history is Phase 3's.
  - The Phase 0 `McpLaunchTests` now expect the attach to serve: with its input closed at once, it writes nothing on
    stdout and stderr and exits 0.
- **Tests** (`tests/WayfarerWanderer.Tests/Mcp/`):
  - `McpWindowTests`: socket lifetime, `--no-mcp`, asked once a connection (Allow, then Don't Allow on a second
    connection), no answer as a refusal, the unattended window unasked, every read-only tool over the socket, a long file
    held within 40,000 characters, and reach refused outside the folder.
  - `McpAttachTests`: the built app's `--mcp-attach` under `WAYFARER_START=headless` lists tools without starting
    anything. The first call starts the window, which publishes its socket and folder. The agent's going removes the
    socket.
  - Under `WAYFARER_LANGUAGE_ACCEPTANCE=1`, `McpAttachTests` also checks workspace, outline and `definition` Main.java →
    `library/src/main/kotlin/example/Greeting.kt:3:5`.
  - `McpPartsTests`: `--headless` parsing, `AgentReach`, the variables, the first-start marker, the launch command, and
    the card and `jdt://` parsers.
  - Not ported: Passenger's McpNavigation and McpReach cases beyond these. The AppImage test asserts the
    `ThisCopy.AppImage ?? ProcessPath` rule, not a real AppImage.
- **Checked end to end** in an omabox box started with `--xwayland`. JDT LS, kotlin-lsp and the JDK were bound read-only,
  and `JAVA_HOME` was set to temurin-26. A plain stdio MCP client ran `WayfarerWanderer.App --mcp-attach` on a copy of
  `tests/fixtures/jvm/maven`. In order:
  1. It listed 16 tools.
  2. The first call started a visible Wayfarer on the folder, with no first-start question and the marker written.
  3. The window asked for the folder's trust; Trust Project was clicked.
  4. It asked "Let e2e-agent in?"; Allow was clicked.
  5. `workspace`, `outline` and `definition` (→ `Greeting.kt:3:5 fun message`) answered.

  `claude mcp add` itself wasn't run: Claude Code isn't signed in inside the box. The client sends the same JSON-RPC.
- **Suite.** Focused MCP run with language acceptance: 65 passed, 1 skipped (Windows-only). Full suite in a box with
  `--overlay artifacts/test-results` and `JAVA_HOME` at temurin-26: 870 tests, 825 passed, 45 skipped, 0 failed.
- **What Phase 2 must know.**
  - `LetsAgentsIn` is `AgentsUnattended` alone. Phase 2 adds `McpServer` and Always (`AgentFolders`) there, and replaces
    `AskToLetInAsync`'s `ConfirmDialog` with `AgentAdmissionDialog`.
  - `ConnectedTool` refuses every tool that `Asks` (not ReadOnly and not Destructive=false) with no question, since none
    exists yet. Phase 3's changing tools need Passenger's `AgentToolDialog`.
  - `InstalledApp` is the helper the setup commands should reuse.
  - Every shown `EditorWindow` in the tests now opens a socket in the run's socket folder, removed on Close.
  - In the window, JDT's diagnostics for Main.java still said "GreetingKt cannot be resolved" after the bridge refresh,
    while hover and the definition fallback worked. That's the bridge's existing behaviour, not Phase 1's. A box run
    that needs the language servers must bind them (`--ro-bind` and `WAYFARER_JDTLS_HOME`/`WAYFARER_KOTLIN_LSP_HOME`).
    A visible window needs `omabox up --xwayland` (Avalonia uses X11) and `DOTNET_ROOT` for the app host.

### Phase 1 review

Reviewed `c9bfa55..c4276c2` against Passenger `91ab762a`: eight important findings, six nits and two pre-existing.
Each was checked against the code first, and every one was confirmed. The fixes are one commit after `c4276c2`. The new
window and attach tests were run against the Phase 1 code (its `src` with these tests): six of eight failed there, as
each item says. The parts tests exercise seams the fixes added (`KotlinDeclarations`, `RunConfigurationsOf`,
`InstalledApp.BundleCommand`/`ProgramOf`, `AsksFirstStart`, `OwnJdtSources`), so they don't compile against it.

1. **Several tools skipped the path boundary.** *Fixed.* `definition` canonicalizes each place a server names and reads
   its text only where `AgentReach.Reads` allows; elsewhere it gives the place without its text. The Kotlin fallback
   reads only reachable files of the source roots. `find_in_files` drops matches and stopped files the agent can't read
   (Passenger's `Reached`), which covers the open files', current file's and recent files' scopes, a module folder
   outside the open one, and a link leading out. `AgentReach` no longer reads the Maven local repository: no
   declaration opens a file there, since JDT LS's library sources are written to the JDT cache. Outside the folder it
   reads only `.java` files in that cache. Tests: `FindInFilesFindsNothingOutsideTheFolder` (an open file outside, and
   a link out) and `AnAgentChangesTheFolderAndReadsTheSourcesItWasShown`.
2. **The opener could carry over to a later open.** *Fixed* as Passenger does: the opener goes with its own open
   (`OpenWorkspaceInteractiveAsync`, `OpenWorkspaceAsync`, `AgentsGoTo(folder, opener)`), and the `agentOpening`
   field is gone. The trust prompt takes the open's cancellation: the dialog or `TrustPromptRunner` is let go and
   nothing is opened or trusted. An agent's open checks its cancellation again before the session changes. Tests:
   `AnAgentsOpenNeverKeepsItInOnAFolderThePersonOpensMeanwhile` and
   `AnAgentsOpenGivenUpAtTheTrustQuestionOpensNothing`.
3. **An agent's folder switch could discard unsaved tabs.** *Fixed:* it is refused while a tab is modified
   (`UnsavedForAgent`). That is checked before the person is asked, and again in `OpenWorkspaceAsync` just before the
   old session ends, which is the only wait before the tabs close. A save/discard flow is left for Phase 3's `save_all`.
   Test: `AnAgentNeverOpensAnotherFolderOverUnsavedChanges`.
4. **macOS could hand the folder to the running instance.** *Fixed:* `InstalledApp.BundleCommand` is
   `open -n --env … -a APP --args FOLDER`. `StartAsync` waits up to 30 s for LaunchServices' exit status, as upstream
   does, and a refusal is the call's answer. Test: `OnMacOSANewInstanceTakesTheFolderAsItsArgument` (the command's
   shape). It hasn't been run on a Mac.
5. **Symbol queries chose languages before the import.** *Fixed:* `AgentSessionAsync` waits for the folder and its
   import, and refuses an untrusted or unread folder. `AgentServerAsync` and `SymbolsForAgentAsync` both go through it.
   Test: `SymbolsOfAFolderNotTrustedAreRefusedNotMissed` (`find_symbol` and `definition` by symbol).
6. **The Kotlin fallback picked overloads by text.** *Fixed:* `KotlinDeclarations` reads the member and its parameter
   types from JDT's hover card, then matches the file's declarations with comments and strings masked. It counts a
   receiver as the first parameter, maps Java to Kotlin types, keeps a facade's members to the top level, and falls
   back from a class's own members to its companion's. Where more than one declaration fits, `definition` refuses and
   names their lines. With no match it finds nothing, never line 1. Tests:
   `AnOverloadIsToldByItsParametersAndADoubtIsSaidNeverGuessed` (lines and columns) and
   `ACardNamesItsMemberAndItsParametersTypes`.
7. **Headless shutdown had conflicting deadlines.** *Fixed:* `Leave` closes the headless child's input first, so its
   socket goes at once. The rest fits one budget, `LeaveLimit` (12 s): the joined window gets at most 5 s of it, and the
   child gets what is left. SIGTERM's forced exit waits `LeaveLimit + EndLimit`, and the server's own end after `Leave`
   is `EndLimit`. Test: Passenger's EOF-then-SIGTERM case, ported as
   `AnAttachTheSystemAsksToEndAsItsInputClosesEndsCleanlyWithTheWindowItStarted` (exit 0, child gone, no socket left).
   It also passes on the Phase 1 code: the headless child on a one-file folder ends well within the old 3 s, so the
   ordering bug needs a slow child to show. It stays as the regression test upstream has.
8. **`workspace` left out Gradle runs.** *Fixed:* `RunConfigurationsOf` lists what the toolbar's menu lists: saved Gradle
   configurations with their task, then main classes. The saved one selected is marked chosen; with Current File
   selected, the main class Run picks is marked. The old mark compared a module id with a module name, so it could miss.
   Test: `TheRunConfigurationsAreTheToolbarsWithItsChoiceMarked`.

Nits:

1. **The checked items overstated the evidence.** *Agreed.* The "Done when" gate is still open: Claude Code itself
   attaching to a person's window already open on the Maven fixture hasn't been run. It needs a signed-in Claude Code in
   the box. Added `ASecondAgentJoinsTheWindowOpenOnItsFolder`: a second attach in a folder inside an open window's joins
   that window and starts no other. The rejoin after a close or folder switch stays untested.
2. **First-start and AppImage tests exercised helpers in isolation.** *Fixed:* `AsksFirstStart` (what
   `ShowFirstStartOnce` asks) is tested across four starts of one state folder: an agent's, the person's, the person's
   again, then an agent's. `InstalledApp.ProgramOf` is tested with an AppImage path and without.
3. **`vcs_log` paging changed the history.** *Fixed* as upstream: every page walks the same refs, reading `LogDepthAsync`
   past the exact cursor (`CommitNamedAsync`). Test: `TheHistoryReadsOnThroughEveryBranch` (two branches, page by page).
4. **`diagnostics` could be stale, and the instructions advertised `from`.** *Documented:* the tool and the server
   instructions say it gives what the server last published, as the Problems window does, so a change made a moment
   before may not be in it yet. `from` is no longer said for diagnostics. Waiting for the versioned publish is Phase 3's,
   with `edit`.
5. **Unbounded and silent answers.** *Fixed:* `definition` and `vcs_log` answer through `Held` (Passenger's): JSON within
   the room, then how many were left out and how to read on. `vcs_log` says `before HASH reads on` and cuts subjects at
   500 characters, so its first commit always fits. Test: the long-subject half of `TheHistoryReadsOnThroughEveryBranch`.
6. **Two summaries on one declaration.** *Fixed* with the `Leave` rewrite.

Pre-existing:

1. **The JDT source cache had no ownership check.** *Fixed* (small and safe): `JdtSources` is the state's own folder in
   the user's temporary folder (`UserTemporary.Of(…, "jdt-sources")`), made the user's alone by `UserTemporary.Own`.
   That refuses a link or another user's folder, both before a class is written and before `AgentReach` grants reads.
   Test: `TheJdtSourcesAreTheUsersOwnNeverAFolderPlantedInTheSharedTemporary`.
2. **Routing could join a window that just moved.** *Not fixed here:* making the test deterministic needs a seam between
   the two reads of the folder file. It's in `docs/todo.md` with what it needs.

**Suite after the fixes.** The build had 0 warnings. The focused MCP run had no failures. The full suite in an omabox box
(`--overlay artifacts/test-results`, `JAVA_HOME` at temurin-26) had 888 tests: 843 passed, 45 skipped, 0 failed. The
language acceptance cases (`WAYFARER_LANGUAGE_ACCEPTANCE=1`) weren't run again: the box has no JDT LS or kotlin-lsp
bound.

## Phase 2: consent and settings

- [x] Settings `McpServer` (Enable MCP Server) and `AgentFolders` (always let in), with `AppSettings.PersonsAlone`
  refusal helper ready for Phase 3's `settings_set`.
- [x] `AgentAdmissionDialog` (let this agent into this folder: once / always / no) in place of Phase 1's plain
  question, with Always kept in `AgentFolders`. `LetsAgentsIn` gains `McpServer` and Always, as in Passenger. Then
  `AgentToolDialog` (this call / this tool until disconnect), restyled with Wayfarer's dialog pieces (`ConfirmDialog`,
  `DialogFooter`). `request_full_access`.
- [x] A Settings › MCP Server page (copy of `SettingsDialog.Mcp.cs` + `AgentSetup`): the toggle, the folder list, and
  copyable setup for Claude Code, `.mcp.json`, Codex, Claude Desktop and OpenCode.
- [x] **The executable path in those commands must outlive an update.** For the Linux AppImage it's `$APPIMAGE`, not the
  mounted `Product.Program` (Program.cs clears `APPIMAGE` for children, so read it first). For Velopack installs, use
  the stable `current` folder. For macOS, the binary inside `WayfarerWanderer.app`. Portable copies use their own path.
  Use the helper Phase 1's proxy launch uses.
- [x] A status-bar mark while an agent is connected, which opens the list of agents and lets the person shut them out.

### Phase 2 outcome

Commits: `52742cc` (code and tests) and this plan update.

- **What was done.**
  - **Settings & refusals.** `AppSettings` now declares `McpServer` (`bool`, off by default) and `AgentFolders`
    (`IReadOnlyList<string>`, clamped and listed in `AppSettings.Sets` so concurrent window edits merge as a set).
    `AppSettings.PersonsAlone` refuses `McpServer`, `AgentFolders` and `NamingPrograms` (`TerminalShell`) with messages in
    `Refusals` for Phase 3's `settings_set`. `Declared.McpServer` adds the toggle on `SettingsDialog.McpServerPage`.
  - **Consent dialogs and `request_full_access`.** Added headed copies `Mcp/AgentAdmissionDialog.cs` (Allow / Don't allow
    with "Always for this folder" saved into `AgentFolders`) and `Mcp/AgentToolDialog.cs` (Allow Once / Allow for This
    Session / Deny with scrollable framed arguments, separate own-windows warning for `app: "ide"`, and the every-tool
    prompt for `request_full_access`), both using `IdeWindow`, `DialogFooter` and `StyleClasses.Code` with Enter never
    answering Allow and Escape denying. `AgentSocket` / `AgentConnection` now implement `AllowedOnce`, `AllowAsync`,
    `AllowEveryToolAsync`, `Moved` (resetting session allowances and full-access denials on folder switch), `AdmittedAgents`
    and per-connection `ShutOut(AgentConnection)`. `ConnectedTool.ServeAsync` routes tools where `Asks(shown)` is true
    through `AgentConnection.AllowAsync` instead of Phase 1's refusal stub. `WayfarerTools.RequestFullAccess` registers
    `request_full_access` (`Destructive = false`), and `McpHost.Instructions` documents the consent flow.
  - **Settings › MCP Server page & update-safe executable path.** Added headed copies `Shell/Settings/ListTable.cs`,
    `Shell/Settings/SettingsDialog.Mcp.cs` and `Mcp/AgentSetup.cs` (server named `wayfarer`, shell-quoted CLI commands
    for Claude Code and Codex, JSON/TOML snippets for `.mcp.json`, Codex `config.toml`, Claude Desktop, OpenCode 1 and
    OpenCode 2, each with a shared `CopyButton`). `InstalledApp.Program` / `ProgramOf` resolves Linux AppImage via
    `ThisCopy.AppImage`, Windows Velopack via `VelopackLocator.Current.AppContentDir`, macOS bundle via `BundleOf`
    (supporting both `Contents/Resources/app/…` and `Contents/MacOS/…`), portable/archive copies via their own path, and
    `Product.Program` when hosted by `dotnet` or the test runner.
  - **Status-bar mark.** Added `EditorWindow.AgentButton` in `EditorWindow.StatusBar.cs` with the notification bell and
    `StyleClasses.Asking` accent pill while a consent dialog waits (clicking activates the dialog). When agents are
    connected with no question waiting, clicking opens a `MenuFlyout` over `AgentButton` listing each connected agent
    with a per-agent shut-out item, "Shut out all agents" when 2+ are connected, and "MCP Server Settings…".
- **Changed from the plan.**
  - Omitted Passenger's standalone `--mcp` note from the Settings › MCP Server intro copy because `--mcp` is Phase 5.
  - Until Phase 3 adds tools where `ConnectedTool.Asks` is true, `AgentToolDialog`'s every-tool constructor omits the
    empty code box and words the prompt without "below" when the mutating-tool list is empty; once Phase 3 adds mutating
    tools, the comma-separated tool list appears automatically in the scrollable code block.
  - `AgentAdmissionDialog` omits the "Always for this folder" checkbox when the window has no open folder (where ticking
    it would be a no-op).
- **Visual check & tests.**
  - Rendered headless PNGs inside `omabox` (`artifacts/test-results/mcp-settings.png`, `mcp-admission-dialog.png`,
    `mcp-tool-dialog.png`, `mcp-full-access-dialog.png`) and verified typography, alignment, framing and Trail Amber
    primary buttons.
  - Added `tests/WayfarerWanderer.Tests/Mcp/McpConsentTests.cs` and `tests/WayfarerWanderer.Tests/Mcp/AgentSetupTests.cs`,
    and updated `McpWindowTests.cs` and `WelcomeTests.cs`.
  - Build: `dotnet build WayfarerWanderer.slnx -c Debug --no-restore` — 0 warnings, 0 errors.
  - Focused run (`Mcp*`, `AgentSetupTests`, `NoPassengerInUiTests`, `WelcomeTests`) in `omabox`: 108 passed, 0 failed,
    3 skipped.
  - Full suite in `omabox` (`--overlay artifacts/test-results`, `JAVA_HOME` at `temurin-26.0.2+101`): 900 total, 855
    passed, 45 skipped, 0 failed.
- **What Phase 3 must know.**
  - `ConnectedTool.ServeAsync` already enforces `AgentConnection.AllowAsync` for every tool that is neither
    `ReadOnly = true` nor `Destructive = false`, and `AgentConnection.AllowEveryToolAsync` dynamically lists all
    registered tools matching `ConnectedTool.Asks`. Phase 3 tools only need accurate `[McpServerTool]` annotations.
  - `settings_set` should call `AppSettings.PersonsAlone(property, jsonName)` to refuse `McpServer`, `AgentFolders` and
    `TerminalShell`.
  - Phase 3's `app_*` input tools on `app ide` will need Passenger's `KeptFromAgents` guard (`SettingsDialog`,
    `ProjectTrustDialog`, `ConfirmDialog`, and active `agentDialogs`, plus their owned popups) so an agent cannot click
    its own consent or Settings dialogs.
  - When Phase 3 registers tools that ask per call (`ConnectedTool.Asks`), expand the Phase 2 consent copy in
    `AgentAdmissionDialog`, `Declared.McpServer`, `SettingsDialog.Mcp` and `McpHost.Instructions` to describe those
    capabilities (`request_full_access` will automatically start prompting once `McpHost.Tools` includes asking tools).
  - Live Claude Code `--mcp-attach` end-to-end check and Windows/macOS native executable path checks remain untested in
    this Linux box (unit-tested via `InstalledApp.ProgramOf` / `BundleOf`).

### Phase 2 review

Reviewed `0eb28df..c900bcb` against the plan, repo conventions and Passenger `91ab762a`: five important findings, eight
nits and one pre-existing. Each was verified against the code first; all 9 new bug tests were run against the Phase 2
code before the fixes and failed there (9 failed, 0 passed).

1. **Folder switches could leave in-flight calls authorized against the old session.** *Fixed.* Added
   `EditorWindow.WorkspaceGeneration` (incremented in `AgentsGoTo`) and `AgentConnection.WorkspaceMark` / `Generation`
   plus per-call folder-scoped cancellation sources (`BeginFolderCall`/`EndFolderCall`) cancelled by `Moved()`.
   `AskForAgentAsync` returns `Admission.FolderChanged` whenever `WorkspaceGeneration` changed before the closed
   continuation resumes (catching dialogs already closed when `AgentsGoTo` ran). `AdmitAsync` and `AnswerAsync` verify
   `StillAt` before admitting or calling `allowed.Add`. `ConnectedTool.ServeAsync` binds non-`open` calls to a
   folder-scoped token, checks `StillAt` and `McpTools.Untrusted` after every wait, and `WayfarerTools.OnUi` re-checks
   workspace generation and trust right at UI execution (`McpHost.CurrentCall`), while keeping `open`'s own transition
   explicit (`OpenFolderAsync` checks `StillAt` after `AllowAgentOpenAsync` before calling `OpenForAgentAsync`). Tests:
   `QueuedDialogAnswerNeverAuthorizesReplacementFolder` and
   `InFlightCallAdmittedOnOldFolderNeverExecutesOnReplacementFolder`.
2. **Enter could approve a focused consent button.** *Fixed.* Added `AgentToolDialog.IgnoreEnter` (a `Tunnel` `KeyDown`
   handler that swallows `Key.Enter` before `Button.OnKeyDown` runs, while leaving `Key.Space` intact) on `Allow` in
   `AgentAdmissionDialog`, `Allow Once` and `Allow for This Session` in `AgentToolDialog`, and `confirm` in
   `ConfirmDialog` when `EnterAgrees` is false. Test:
   `FocusedAcceptButtonNeverApprovesOnEnterButSpaceWorksAcrossConsentDialogs` (all four consent dialogs, both Enter
   ignored and Space activating).
3. **A window that missed a settings notification could keep admitting agents after revocation.** *Fixed.* Restored
   `Activated += (_, _) => SettingsKept.LookAgain()` in `EditorWindow.Welcome.cs`, added `WatchedFile.HasMoved()` and
   `SettingsStore.LookAgainAsync()` (`EditorWindow.RefreshAgentSettingsAsync`), and called it in
   `ConnectedTool.ServeAsync` and `WayfarerTools.OnUi` before admission, existing-grant use and execution so a missed
   `FileSystemWatcher` write from another window process still triggers `FollowAgentsSettings` / `ShutOut()`. Test:
   `MissedSettingsNotificationStillRevokesAccessOnAgentCallAndWindowActivation` (two `SettingsStore` instances on one
   `settings.json` with `Watched.Deaf()`, covering both `McpServer` revocation on an agent call and `AgentFolders`
   revocation on window activation).
4. **The advertised Codex setup could time out before Wayfarer's question did.** *Fixed.* Added
   `AgentSetup.CodexTimeout = 600` (10 minutes, past two 2-minute consent questions and the operation), emitted
   `tool_timeout_sec = 600` in `AgentSetup.CodexToml`, and updated the Codex CLI and `config.toml` notes in
   `SettingsDialog.Mcp.cs` to instruct CLI users to add the same override. Tests:
   `CodexSetupIncludesToolTimeoutPastConsentQuestions`, `ConfigSnippetsAreValidJsonAndTomlNamingWayfarer`, and
   `SettingsMcpServerPageShowsSetupsCopiesAndPersistsToggle`.
5. **The Codex TOML was invalid for executable paths with supplementary Unicode characters.** *Fixed.* Replaced JSON
   serialization in `AgentSetup.CodexToml` with TOML-specific `TomlQuoted`, escaping quotes, backslashes and control
   characters while emitting supplementary Unicode characters (such as `🧭`) as valid TOML scalar values rather than
   UTF-16 surrogate escapes. Test: `CodexTomlRoundTripsSupplementaryUnicodeExecutablePath` (parsed via Python 3's
   `tomllib`).

Nits:

1. **Repository-wide `.mcp.json` contained a machine-local path.** *Fixed:* renamed the Settings block to "A local
   `.mcp.json`" and clarified that it holds this machine's install path (keep untracked, or substitute an environment
   variable such as `${WAYFARER_EXECUTABLE}` before sharing in Git).
2. **A renamed portable host fell back to the original filename.** *Fixed:* `InstalledApp.ProgramOf` now falls back to
   `productProgram` only for recognized generic hosts (`dotnet`, `testhost`, `*.Tests`, handling both `/` and `\`),
   preserving standard and renamed portable executables. Tests:
   `InstalledAppKeepsRenamedPortableHostEvenWhenProductProgramIsSupplied` and updated
   `InstalledAppPathOutlivesUpdatesAcrossPlatforms` supplying the live `productProgram` argument on every case.
3. **The status-bar menu was unavailable while a question was pending.** *Fixed:* `AgentMenuItems()` lists pending
   questions (`Show question: …`) at the top alongside connected agents and "MCP Server Settings…"; `OnAgentClicked()`
   opens that menu whenever any agent is connected (or multiple questions wait), keeping direct 1-click dialog activation
   when only a single question waits with no agents connected. Test:
   `StatusBarMenuStaysAvailableWithPendingQuestionAlongsideConnectedAgent`.
4. **Setup tests dropped upstream cmd quoting and clipboard payload checks.** *Fixed:* restored `CmdReads` +
   `SplitWindowsCommandLine` from Passenger in `AgentSetupTests` and added `FishReads`, `NushellReads` and live
   `fish`/`nu` round-trip checks when those shells are on `PATH`; restored `ClipboardExtensions.TryGetTextAsync` payload
   assertions in `SettingsMcpServerPageShowsSetupsCopiesAndPersistsToggle`.
5. **Checklist marked tool-level `settings_set` refusal complete before the tool existed.** *Fixed:* updated the Phase 2
   checklist to note the `AppSettings.PersonsAlone` helper, renamed its test accordingly, and added explicit Phase 3 items
   for tool-level `settings_set` refusal tests and `KeptFromAgents` (including owned popups) on `app_*` input tools.
6. **Consent text described tools absent from Phase 2.** *Fixed:* updated `AgentAdmissionDialog`, `Declared.McpServer`,
   `SettingsDialog.Mcp.cs`, `McpHost.Instructions` and `AgentToolDialog`'s full-access copy to accurately describe the
   capabilities installed in Phase 2, and made `AgentConnection.AllowEveryToolAsync` answer without opening a dialog when
   no registered tool matches `ConnectedTool.Asks` (with an internal overload taking the asking-tool list for tests).
   Re-rendered and checked `artifacts/test-results/mcp-*.png`. Test:
   `RequestFullAccessReportsNoAskingToolsWhenEmptyAndAllowsEveryToolWhenPresent`.
7. **`ListTable.cs` header pointed to `91ab762a`, where the file did not exist.** *Fixed:* updated the provenance stamps
   in `ListTable.cs` and `SettingsDialog.Mcp.cs` to Passenger `ad005598` (the commit that introduced `ListTable.cs` and
   switched `SettingsDialog.Mcp.cs` to it).
8. **Completed admission and tool questions retained cancellation registrations on `Gone`.** *Fixed:* `AgentConnection.Asked`
   now disposes its linked `TakenAway` `CancellationTokenSource` once its answer task has settled and all waiters have
   left (for both `AdmitAsync` and `AnswerAsync`). Test:
   `CompletedAdmissionAndToolQuestionsDisposeTheirCancellationSources`.

Pre-existing:

1. **An approved folder open could finish after revocation during old-session shutdown.** *Fixed* (small and safe):
   `EditorWindow.OpenWorkspaceCoreAsync` now commits the workspace move synchronously right after the `cancellationToken`
   and `UnsavedForAgent` guards (closing tabs, installing the new `ProjectSession`, and calling `AgentsGoTo`, matching
   `CloseProjectAsync`'s order) before awaiting `previous.DisposeAsync()` and starting Git/import, and `OpenWorkspaceAsync`
   awaits the committed move with `.WaitAsync(cancellationToken)` for an agent `opener` so disconnecting after commit
   cancels the agent's wait without leaving the window half-opened. Test:
   `OpenWorkspaceCommitsAtomicallyWithGuardsAndStaysCoherentOnAgentCancel`.

**Suite after the fixes.**
- Build: `dotnet build WayfarerWanderer.slnx -c Debug --no-restore` — 0 warnings, 0 errors.
- Focused run (`Mcp*`, `AgentSetupTests`, `NoPassengerInUiTests`, `WelcomeTests`) in `omabox`: 118 passed, 0 failed, 3
  skipped.
- Full suite in `omabox` (`--overlay artifacts/test-results`, `JAVA_HOME` at `temurin-26.0.2+101`): 910 total, 865
  passed, 45 skipped, 0 failed.

## Phase 3: tools that change things

- [x] `edit`, `save_all`, `rename`, `format`, `code_actions`, `apply_code_action`, `replace_in_files`. Each is one Undo
  step, and the agent's tab opens behind the person's without moving their caret.
- [x] `build`, `run`, `stop`, `output`, `tests_list`, `tests_run`, through `ProjectSession`, so the Build/Run/Test tool
  windows show what the agent started. Progress goes out through `AgentCall` every 10 s so long Maven/Gradle builds don't
  time out (OpenCode's 60 s).
- [x] The debugger: `breakpoint_set`, `debug_start`, `debug_step`, `debug_continue`, `debug_pause`, `debug_evaluate`,
  `debug_state`, `debug_input`. Each waits until the program stops and answers with the place and the locals.
- [x] `vcs_commit`, `vcs_checkout`, `vcs_stash`, `vcs_resolve`, `terminal_run`, `settings_set` (enforcing
  `AppSettings.PersonsAlone` with tool-level refusal tests for `mcpServer`, `agentFolders` and `terminalShell`),
  `ide_action`, and the `app_*` input tools on `app ide` (with Passenger's `KeptFromAgents` guard covering protected
  dialogs and their owned popups).
- [x] Untrusted refusals (list above), tested on a fresh, untrusted copy of a fixture.
- [x] Tests ported from `McpBuildConfigurationTests`, `McpDebuggingTests`, `McpRefactorTests`, `McpIdeTests`.

### Phase 3 outcome

- **What was done.** Implemented all Phase 3 changing tools on `WayfarerTools`, wired through `ProjectSession`,
  `EditorWindow`, `JvmLanguageClient`, `JvmBuild`, `JvmLaunch`, `JvmInteractiveDebugger`, `VcsController`,
  `TerminalPanel` (`AgentShell` behind the person's tab) and `ActionRegistry`:
  - Editing, refactoring & search: `edit`, `save_all`, `rename` (including `MixedMethodRename` and `RenameProvider` test
    seam), `format`, `code_actions`, `apply_code_action`, `replace_in_files`, plus `diagnostics` waiting briefly for
    fresh language-server publications (`WaitForDiagnosticsForAgentAsync` + `AgentDiagnosticsFor`). Every edit opens
    behind the person's active tab without moving their caret (`OpenDocumentBehind`), applies as a single Undo step
    (`ApplyEditsAsOneUndo`), respects `AgentReach.Changes`, and refuses read-only or outside-folder files.
  - Build, run, tests & Hot Reload: `build`, `run`, `stop`, `output` (`build`/`run`/`debug`/`terminal`), `tests_list`,
    `tests_run`, `hot_reload`, reporting `AgentCall` progress on long waits and updating the Build/Run/Tests tool windows.
  - Debugger: `breakpoint_set` (without switching active tab), `debug_start`, `debug_state` (`stop`, `breakpoints`,
    `reference` expansion), `debug_step` (`over`/`into`/`out`), `debug_continue`, `debug_pause`, `debug_evaluate`
    (expression evaluation and `value` variable mutation), `debug_input`.
  - VCS, terminal, settings, actions & IDE window input: `vcs_log` extended with `path` + `startLine`/`endLine` file
    history (per Phase 1 outcome), `vcs_commit` (whole, partial `lines`, `stage`, `amend`), `vcs_checkout`, `vcs_stash`,
    `vcs_resolve`, `terminal_run`, `settings_set` (enforcing `AppSettings.PersonsAlone` atomically for `mcpServer`,
    `agentFolders`, `terminalShell`), `ide_action` (always refusing `app.trustFolder` and untrusted code-running actions),
    and `app_click`, `app_type`, `app_key`, `app_scroll` on `app ide` via Avalonia raw input (`RawInputBridge`) with
    `EditorWindow.KeptFromAgents` blocking `SettingsDialog`, `ProjectTrustDialog`, `ConfirmDialog`, `AgentAdmissionDialog`,
    `AgentToolDialog`, active `agentDialogs`, their owned dialogs/popups (`PopupRoot`), and `TrustBanner` (by selector or
    raw coordinates).
  - Updated Phase 2 consent/settings/instructions copy (`AgentAdmissionDialog`, `Declared.McpServer`,
    `SettingsDialog.Mcp.cs`, `McpHost.Instructions`) now that Phase 3 registers asking tools.
- **Bugs caught and fixed while implementing and testing.**
  - `AgentSocket.OnOwnWindows`: omitting `app` on `app_click`/`app_type`/`app_key`/`app_scroll` defaults to `ide`, so
    `OnOwnWindows` now treats omitted `app` as own-windows too (preventing bypass of the own-windows consent warning).
  - `AppSettings.Clamped()`: restored the `foreach (Setting setting in Declared.All)` clamping loop from upstream
    Passenger so numeric settings (such as `caretWidth`) are clamped consistently on `SettingsStore` updates and
    `settings_set`.
  - `JunitTestModel.TestInvocation`: Maven Surefire 3.5.3 ignores `-Dsurefire.reportsDirectory` (not a CLI user
    property) and fails multi-module `-pl app -am -Dtest=...` builds on upstream modules with no matching tests unless
    `-Dsurefire.failIfNoSpecifiedTests=false` is passed. Added `Prepare()` (clears stale module `target/surefire-reports`
    before Maven starts), fallback report copying in `Complete()`, and `-Dsurefire.failIfNoSpecifiedTests=false` for
    filtered Maven runs.
  - `ProjectSession.DebugAsync`: added `useGiven: true` for agent launches so `debug_start` argument overrides are not
    overwritten by a saved launch configuration.
- **What changed from the plan.**
  - Included `hot_reload` and `vcs_log` file/line history (`path`/`startLine`/`endLine`) in Phase 3 alongside the listed
    tools.
  - Added `[Collection(JvmTrustCollection.Name)]` to the new Phase 3 MCP test classes so tests mutating `WorkspaceTrust`
    or running Maven/Gradle serialize cleanly with the rest of the JVM test suites.
- **End-to-end check and suite.**
  - The headless stdio `--mcp-attach` integration
    (`McpAttachTests.AnAgentEditsBuildsTestsAndDebugsTheMavenFixtureOverAttach`) ran in `omabox` against a copy of
    `tests/fixtures/jvm/maven`: `edit` → `build` → `tests_run` (exactly one passing JUnit test) → `breakpoint_set` →
    `debug_start` → `debug_step` → `debug_evaluate` → `debug_continue` all passed end to end. This is not a signed-in
    Claude Code attaching to a person's already-open visible window; that check remains outstanding.
  - Build: `dotnet build WayfarerWanderer.slnx -c Debug --no-restore` — 0 warnings, 0 errors.
  - Focused review run in `omabox`: 12 passed, 0 failed; the headless attach integration separately passed 1/1.
  - Full suite in a persistent `omabox up --overlay artifacts/test-results` with `JAVA_HOME` at
    `temurin-26.0.2+101`: 930 total, 885 passed, 45 skipped, 0 failed.

### Phase 3 review

Reviewed `497e8fe..d09d497` against the plan and Passenger `91ab762a`: seven important findings and three nits. Every
finding below was traced in the Phase 3 code before it was settled. The new regressions were first run on `d09d497`
with test-only hold seams; the targeted old-code run had nine failures, with the corrected launch/replacement setups
also failing after the initial run.

1. **Five mutating tools skipped permission.** *Fixed.* `save_all`, `stop`, `debug_step`, `debug_continue` and
   `debug_pause` now advertise `Destructive = true`; the MCP instructions, exact annotation sets and a denial test cover
   each after admission. `open` remains the Passenger-compatible, read-only navigation tool: opening another folder
   still has its own person question, while opening a file inside the workspace has no mutation permission to grant.
2. **Agent saves could write outside `AgentReach`.** *Fixed.* The common `SaveDocumentForAgent` boundary refuses an
   outside-folder or read-only document. `SaveAllForAgent` validates the whole dirty set before writing any of it, so
   explicit `save_all` and the implicit save before build/run/test/hot-reload cannot partially save an allowed file and
   write an external tab. Tests cover both direct save and Build.
3. **Asynchronous tools could outlive their workspace or operation.** *Fixed.* Launch resolution revalidates the call's
   workspace mark and trust after held preparation and passes cancellation into saved-configuration lookup;
   `ProjectSession.BeginOperation` atomically refuses a second operation rather than cancelling the person's first.
   Replace in Files captures its session/generation and rechecks before applying, cancellation reaches its background
   work, and the Agent Shell records the workspace generation so a later call in a replacement folder gets a shell in
   that folder without touching the person's terminal tabs. Tests hold launch and replacement preflight over a folder
   switch, race two operation starts, and check a post-switch terminal `pwd`. A launch that has passed this preflight is
   independent of its call's wait; a timeout only changes the call's answer, not the person's approved operation.
4. **Closed-file replacements bypassed the editor and Undo.** *Fixed.* The MCP path opens every validated closed file
   behind the person's tab, rechecks the disk stamp and text, and applies its replacements as one editor Undo step
   before saving. The ordinary Find in Files route keeps writing closed files on disk. The replacement regression now
   undoes both the already-open file and the formerly closed file.
5. **Maven reports came from guessed, shared directories.** *Fixed.* Every Maven invocation sets a unique
   `surefire.reportNameSuffix`, leaves existing reports untouched, and recursively collects only that invocation's
   XML from the workspace (including nested modules and custom directories below the workspace). A failed invocation
   keeps its exit code in the summary and build output even when partial cases were produced. Tests cover a nested
   custom report path, stale output preservation, and a failing run with partial cases.
6. **Tool schemas diverged from Passenger.** *Fixed.* Added Passenger's `replace_in_files.project` alias,
   `rename.renameFiles`/`force`, `apply_code_action.choice`/`name`, optional `breakpoint_set.path`/`line`,
   debugger `session`, `tests_run.debug`, and `hot_reload.restart`/`waitSeconds`. JVM-only unsupported choices are
   refused in words rather than silently accepted. `apply_code_action` accepts the exact `title [kind]` value that
   `code_actions` lists. A schema contract test and the refactor round-trip test cover these shapes.
7. **Editor-root confirmation popups escaped the input guard.** *Fixed.* `KeptFromAgents` recognizes the editor's open
   `asking` popup by its effective visual or `PopupRoot`, independent of its host, so raw input cannot confirm Replace
   in Files or another Explorer confirmation. The app-input test now requires an attached popup host and drives the
   real editor confirmation surface, remaining pending after an agent click.
8. **The attach test could pass with no executed test.** *Fixed.* The attach fixture now creates one JUnit 5 test and the
   integration asserts exactly one pass and zero failures. The outcome calls it a headless stdio integration check,
   not a live signed-in Claude Code check.
9. **Owned-popup coverage omitted a hosting mode.** *Fixed.* The Settings popup test asserts an actual attached
   `TopLevel` and exercises rejection on that host's real type; it no longer skips silently when `PopupRoot` is absent.
10. **Server instructions described JDWP Hot Reload.** *Fixed.* The instructions and tool copy now describe Compose
    Hot Reload's Gradle workflow and explicitly distinguish it from JDWP HotSwap; a focused schema/instructions assertion
    keeps that wording.

**Review suite.** Build had 0 warnings and 0 errors. The focused review set passed 12/12, and the attach integration
passed 1/1. The full suite passed 885 tests with 45 skipped and 0 failed (930 total).

- **What Phase 4 must know.**
  - All Phase 3 per-tool consent (`AgentToolDialog`), full-access (`request_full_access`), untrusted-folder
    (`McpTools.Untrusted`), `AgentCall` progress, behind-tab (`OpenDocumentBehind`) and single-Undo
    (`ApplyEditsAsOneUndo`) infrastructure is now active and tested.
  - Phase 4 tools (`usages`, `hierarchy`, `refactor`, `library_search`, `library_add`, `jdks`, `project_structure`,
    `debug_attach`) should follow the same `ConnectedTool.Asks` annotations (`ReadOnly = true` for queries,
    `Destructive = true` for mutating tools), `McpTools.Untrusted` already lists `library_add` and `debug_attach`, and
    `McpWindowTests.TheReadOnlyToolsAnswerOverTheSocket` checks exact tool annotation sets so new Phase 4 tools should
    be added to its lists.

## Phase 4: missing language features and Java-only tools

- [x] `textDocument/references` and `implementation` in `JvmLanguageClient` (both servers), with Find Usages in the UI,
  then `usages`.
- [x] Type hierarchy (`typeHierarchy/supertypes|subtypes`), then `hierarchy`.
- [x] `refactor` over JDT LS's refactoring code actions (extract method/variable/constant, organize imports).
- [x] `library_search` / `library_add` (Maven Central, `MavenCentral.cs`), `jdks`, and a read/write `project_structure`.
- [x] `debug_attach` once JDWP attach has a UI of its own.

### Phase 4 outcome

- **What was done.**
  - **LSP navigation & Find Usages / Go to Implementation UI.** Added `JvmNavigation.cs` (`JvmLocation`,
    `JvmHierarchyItem`, `JvmCallItem`, location/hierarchy/call parsers) and extended `JvmLanguageClient` to advertise and
    query `textDocument/references`, `textDocument/implementation`, `textDocument/prepareTypeHierarchy`,
    `typeHierarchy/supertypes`, `typeHierarchy/subtypes`, `textDocument/prepareCallHierarchy`,
    `callHierarchy/incomingCalls` and `callHierarchy/outgoingCalls`, plus `codeAction` kinds for
    `source.organizeImports` and `refactor.extract.*`. Added `FindToolWindow.ShowUsages` and `EditorWindow.Usages.cs`
    registering `AppActions.FindUsages` and `AppActions.GoToImplementation` in `MainMenuPlaces` under `Navigate`.
  - **`usages`, `hierarchy`, and `refactor` MCP tools.** Added `EditorWindow.AgentNavigation.cs` and extended
    `WayfarerTools.Code.cs`: `usages` (ReadOnly, grouped by file with `within`/`from` paging and `AgentReach.Reads`
    enforced), `hierarchy` (ReadOnly, supporting `callers`, `callees`, `supertypes`, `subtypes`, `implementations` with
    `within` and `AgentReach.Reads`), and `refactor` (Destructive, supporting `optimize_imports`/`organize_imports`,
    `extract_method`/`extract_function`, `extract_variable`, `extract_constant`, `inline`, `describe`, `options.action`,
    resolving `codeAction/resolve` or executing server commands via `ExecuteCommandAsync`, validating `AgentReach.Changes`
    and applying edits behind the active tab as one Undo step per file).
  - **Java-only project tools.** Added `BuildDependencyEdits.cs` for Maven `pom.xml` and Gradle `build.gradle(.kts)`
    edits, added `McpTools.Jdks` and `McpTools.ProjectStructure`, and created `WayfarerTools.Project.cs`:
    `library_search` (ReadOnly, Maven Central search + `versions` mode, allowed on untrusted workspaces), `library_add`
    (Destructive, Untrusted-gated, supporting IntelliJ `.idea/libraries` + `.iml`, Maven `pom.xml` and Gradle
    `build.gradle(.kts)` with re-import), `jdks` (ReadOnly, installed/missing/tooling/project JDK inventory), and
    `project_structure` (Destructive, read + write actions for project JDK, language level, compiler output, module JDK,
    folder marks, dependencies/scopes and library removal with trusted re-import).
  - **JDWP attach UI and `debug_attach`.** Extended `WayfarerDebugAdapter.java` (`com.sun.jdi.SocketAttach` and clean
    resume-and-dispose `disconnect`) and `JvmInteractiveDebugger` (`AttachAsync`, `IsAttached`, clean DAP `disconnect`
    before teardown). Added `AttachDebuggerDialog.cs`, `ProjectSession.AttachDebugAsync`, `EditorActions.DebugAttach`
    (`Run › Attach to JVM…`), untrusted `ide_action` refusal for `DebugAttach`, and `WayfarerTools.DebugAttach`
    (Destructive, Untrusted-gated). Updated `McpHost.Instructions` and `McpWindowTests` exact annotation sets.
- **Validation.**
  - Build: `dotnet build WayfarerWanderer.slnx -c Debug --no-restore` — 0 warnings, 0 errors.
  - Focused Phase 4 + navigation + core MCP tests (`McpPhase4Tests`, `McpWindowTests`, `NavigationTests`): 39 passed, 0
    failed (including live JDWP `debug_attach` hitting a breakpoint, evaluating an expression, and detaching cleanly).
  - Full suite (`JAVA_HOME` at `temurin-26.0.2+101`): 937 total, 891 passed, 44 skipped, 2 failed prior to updating
    `NavigationTests.NavigateMenuListsThePopups` (fixed, 39/39) and `FxmlControllerSyncTests` load flake (re-ran 11/11).

### Phase 4 review

Reviewed `80d0c26..1b02fb7` with GPT-6.2 Sol (high effort): ten important findings, three nits and two exposed
pre-existing issues. Every finding was verified against the code and settled:

1. **IntelliJ project tools could read, write or delete outside the workspace.** *Fixed.* Added `ValidateIdeaPath`,
   `IsIdeaPathReadable` and `SafeIdeaLibraries` in `WayfarerTools.Project.cs` checking canonical paths and existing
   ancestors against `AgentReach.Reads`/`Changes` before every `.idea/misc.xml`, `.idea/libraries`, library XML and
   `.iml` read, write or delete. Tested with a symlinked `.idea/libraries` pointing outside the folder.
2. **Safe Mode still permitted `project_structure` writes.** *Fixed.* Kept `project_structure(read)` available in Safe
   Mode, revalidated `EnsureCurrent` after waiting for import, and refused every mutating action with `Refusals.Untrusted`
   while `!session.IsTrusted`. Tested in `McpPhase4Tests`.
3. **Refactors could apply after cancellation or to text the server never saw.** *Fixed.* `RefactorForAgentAsync`
   captures `Session`, `WorkspaceGeneration` and root, revalidates them (plus trust and cancellation) at every commit
   point including inside `workspace/executeCommand`'s UI callback, checks open documents against `sentSources` snapshots
   on live servers, and preflights `AgentReach.Changes`, read-only attributes and `AgentSaveRefusal` across all targets
   before mutating any file. Tested with read-only second file and cancelled command callback.
4. **Maven classifier downloads lacked a repository boundary.** *Fixed.* `BuildDependencyEdits.ParseCoordinates` and
   `ValidateClassifier` reject path separators, `..` and unsafe characters; `MavenCentral.FetchAsync` checks canonical
   containment under the local repository and stages downloads in unique exclusively created sibling `.part` files.
5. **`library_add` could save a broken build file or ignore `transitive: false`.** *Fixed.* `BuildDependencyEdits` now
   finds `<dependencies>` structurally (handling `<dependencies/>` and inline `<dependencies></dependencies>`), validates
   resulting XML with `XmlReader`, scans Gradle with a comment/string-aware top-level brace scanner (skipping
   `buildscript { dependencies { } }` and comments, handling inline `dependencies { }`), and honors `transitive: false`
   in both Maven (`<exclusions>`) and Gradle (`isTransitive = false` / `transitive = false`).
6. **Cancelling `debug_attach` could leave a debugger running.** *Fixed.* `ProjectSession.AttachDebugAsync` now takes a
   startup-only `CancellationToken` and `onStartupSettled` signal; `WayfarerTools.DebugAttach` uses a single deadline,
   cancels and awaits only that attach on timeout or caller disconnect (without touching imports), and revalidates
   `EnsureCurrent` before returning.
7. **A remote JVM that exited left the IDE busy.** *Fixed.* `JvmInteractiveDebugger.AttachAsync` subscribes to DAP
   `terminated` so `ObserveAttachedEndAsync` converges `terminated` and EOF into idempotent `StopAsync()`, skipping the
   2s `disconnect` wait when `remoteTerminated` is already true. Tested with a live JDWP JVM exiting via `debug_continue`.
8. **Refactor command handling could omit work or leak across commands.** *Fixed.* `RefactorCandidate` keeps both `edit`
   and `command` (applying `edit` then executing `command` and applying any returned `WorkspaceEdit`), and
   `JvmLanguageClient.ExecuteCommandAsync` scopes `commandEdits` to a per-command cancellation token so late callbacks
   from a cancelled command are rejected.
9. **UI navigation could publish stale results and dropped `jdt://` usages.** *Fixed.* `EditorWindow.Usages.cs` captures
   `WorkspaceGeneration` and `TextSnapshot`, resolves `jdt://` locations in Find Usages too, and revalidates before
   updating `FindTool` or navigating. `WayfarerTools.Code.cs` revalidates `EnsureCurrentCall` after snippet enrichment.
10. **Tests missed failure paths and exact tool sets.** *Fixed.* Added regression tests for symlinked `.idea/libraries`,
    Safe Mode `project_structure` writes, single-Undo and no-tab `describe`, read-only multi-file preflight, cancelled
    command callback, POM/Gradle edge cases, coordinate traversal, remote JVM exit, and exact set + `ConnectedTool.Asks`
    assertions in `McpWindowTests`.

Nits:
- **Capability gating and negative coordinates.** *Fixed:* `HasReferences`, `HasImplementation`, `HasTypeHierarchy` and
  `HasCallHierarchy` now gate before requests; `JvmNavigation.TryReadRange` rejects negative coordinates.
- **Usage paging loop and `within` pre-filtering.** *Fixed:* `Usages` filters by canonical `within` and `from` before
  reading snippets, and `FitSingleFileUsages` advances past a single oversized line instead of repeating `from`.
- **Passenger response compatibility.** *Fixed:* `HierarchyEntry` includes `Detail` alongside `Kind`/`Container`, and
  `RefactorAnswer.Files` emits structured `RefactorFile(Path, Change, Lines)` entries.

Pre-existing issues exposed by Phase 4:
- **Debugger source path containment.** *Fixed:* `WayfarerDebugAdapter.java` now rejects absolute source paths and
  verifies `toRealPath().startsWith(canonicalRoot)` under each source root.
- **Trust revocation leaving active operations running.** *Fixed:* `EditorWindow.Trust.cs` cancels active session
  operations (`session.CancelAsync()`) when workspace trust is revoked.

**Review suite.** Build: 0 warnings, 0 errors. Focused MCP & review suite (`McpPhase4Tests`, `McpWindowTests`,
`McpConsentTests`, `McpRefactorTests`, `McpIdeTests`): 45 passed, 0 failed.

## Phase 5: optional

- [x] `--mcp [FOLDER]`: a headless `EditorWindow` on stdio for an agent's own IDE (no questions, folder trusted). The test
  setup (`AcceptanceRunner`, the headless test session) already shows it can run without a screen.
- [x] Following an update (`RelayTransport`, `McpProxy.Follow`), so an attached agent keeps its session when Wayfarer
  updates itself on Linux and macOS.
- [x] `app_*` on a launched Swing/JavaFX program, through a Java agent loaded into the debuggee.
- [x] README feature section and site copy (`wayfarer-copy` skill), plus a release note.

### Phase 5 outcome

- **`--mcp [FOLDER]` standalone headless stdio IDE:**
  - `LaunchArguments` accepts `--mcp [FOLDER]` (validating existing directory, rejecting extra flags, matching
    `AsksForAttach` so git helpers and Velopack hooks never intercept it).
  - `McpNames.LanguageServerVariable` (`WAYFARER_MCP_LANGUAGE_SERVER=on|off`) and `McpHost.RunStdio` serve MCP
    immediately over stdin/stdout while Avalonia headless boots, queueing tool invocations behind `DeferredTool` until
    the headless `EditorWindow` (`AgentsUnattended = true`, `AgentsAllowed = false`) is ready, trusting the workspace
    and exiting cleanly on stdin EOF or `SIGTERM`.
- **Following an update (`RelayTransport`, `McpProxy.Follow`):**
  - Added headed copies of `Descriptors.cs` and `RelayTransport.cs` from Passenger `c15215906`, updated `McpProxy.cs`
    with `RelayTransport`, `RelaySession` (`WAYFARER_RELAY_SESSION`), `.relay`/`.ending`/`.follow`/`.held`/`.session`
    coordination, `ToolList.Relisted()`, and `Follow()` / `execv` via `InstalledApp.Program`.
  - Updated `Updater.cs` and `InPlaceUpdater.cs` (`OtherCopy`, `Others()`, `FollowRelays`, `LetRelaysGo`) so Linux and
    macOS in-place updates signal relays running from the replaced copy to freeze, detach from the binary, and resume
    seamlessly from the updated copy.
- **`app_*` on launched Swing/JavaFX programs:**
  - Added `src/WayfarerWanderer.Jvm/Inspector/WayfarerUiInspector.java` (loopback-only authenticated JSON-over-TCP Java
    agent supporting Swing and JavaFX `windows`, `tree`, `screenshot`, `click`, `type`, `key`, and `scroll`) and
    `JvmUiInspector.cs` (compiling/caching `wayfarer-ui-inspector.jar` with `--release 17`, gating target JDK >= 17,
    and managing per-launch user-only 256-bit token files).
  - Wired `JvmUiInspector` into `ProjectSession.RunAsync` (for Run launches without explicit `BuildTask`) and
    `ProjectSession.DebugLoopAsync` / `JvmInteractiveDebugger.StartAsync`, exposing `ActiveRunInspector` and
    `ActiveDebugInspector` with guaranteed cleanup in `finally`.
  - Extended `WayfarerTools.App.cs` so all seven `app_*` tools support `app: "run"` and `app: "debug"` alongside
    `app: "ide"` (default), keeping `AgentSocket.OnOwnWindows` and `KeptFromAgents` intact.
- **Docs, site copy, and release note:**
  - Added **MCP server for coding agents** to `README.md`, synced a matching bento card in `site/layouts/home.html`
    (verified with `hugo --gc`), updated `SettingsDialog.Mcp.cs` and `McpHost.Instructions`, and wrote the `0.5.0`
    release note in `docs/releases/0.5.0.md`.
- **Tests:** Updated `McpLaunchTests` for `--mcp [FOLDER]` and added `McpPhase5Tests` covering standalone `--mcp` stdio
  operation and env validation, `RelaySession`/`RelayTransport` freeze & silent resume, relay order files, live
  `JvmUiInspector` JAR build / loopback protocol / wrong-token rejection / JDK version gate, and `app_*` target errors.
  Build: 0 warnings, 0 errors. Suite (`McpPhase5Tests`, `McpLaunchTests`, `McpAttachTests`, `McpWindowTests`,
  `McpConsentTests`, `NoPassengerInUiTests`): 90 passed, 0 failed (2 platform/acceptance skipped). Hugo build passed.

### Phase 5 review

Reviewed `41e3b8b..72355fe` with GPT-6.2 Sol (`high` effort). Found 5 P1s, 10 P2s, and nits — all fixed:

1. **P1 — Restart to Update blocked on MCP relays.** *Fixed.* Added `Updater.BlockingProcesses()` (filtering relays
   out on Linux/macOS) and `Updater.HoldRelays()`, called `HoldRelays()` in `EditorWindow.RestartToUpdateAsync` before
   `Quit()`, and released orders via `LetRelaysGo()` if restart is cancelled.
2. **P1 — Launched-app consent could be reused for IDE input via blank `app`.** *Fixed.* Added one shared
   `WayfarerTools.TryParseAppTarget` parser used by both `AgentConnection.OnOwnWindows` and
   `WayfarerTools.ResolveInspectorAsync`, and rejected invalid/blank `app` targets in `ConnectedTool` before prompting.
3. **P1 — Password fields exposed by read-only tree inspection.** *Fixed.* `WayfarerUiInspector.java` now redacts
   Swing `JPasswordField` and JavaFX `PasswordField` before tree descriptions, filtering, selector matching, and input
   descriptions.
4. **P1 — JVM inspector input protocol mismatched MCP tool schema and JavaFX key/scroll/coordinate clicks were stubs.**
   *Fixed.* Aligned `WayfarerUiInspector.java` with `WayfarerTools.App.cs` (`button`, `count`, `modifiers`, `replace`,
   `keys`, `dy`, `dx`), validated all options explicitly, and implemented real Swing & JavaFX `MouseEvent`, `KeyEvent`,
   `ScrollEvent`, coordinate hit-testing, and chord handling.
5. **P1 — Effective JDK version check could inject Java 17 agent into Java 11 launches.** *Fixed.*
   `JvmUiInspector.SupportsTarget` now resolves the effective JDK via `LaunchJdks.Home` / toolchain homes and returns
   `false` when the version is `< 17` or cannot be established; `JvmInteractiveDebugger.StartAsync` also checks
   `SupportsJavaExecutable(launch.FileName)` after launch resolution.

P2s & nits settled:
- **PID-pinned attach after update:** `McpProxy.StartAsync` now reports a clear reconnect error when a PID-pinned
  window closed during an update instead of silently looping on the dead PID.
- **`WAYFARER_RELAY_SESSION` safety & `.held` cleanup:** Restricted consumption to `--mcp-attach`
  (`CheckVariables(acceptRelaySession: launch.McpAttach)`), verified exact PID-bound path in the private socket folder
  (no symlinks, user-only mode, bounded size), validated Base64 `begun` and bounds before deletion, cleared `.held` on
  takeover, and cleaned up session files on `exec` failure in `WaitingShell`.
- **Atomic freeze-vs-forwarding boundary & `initialize` tracking:** Added `RelayTransport.TryForward` to mark and
  enqueue atomically under the transport gate, tracked `initializeAnswered` so pending real `initialize` requests are
  never duplicated by a synthetic one, and clarified uncertain in-flight outcomes in the update refusal message.
- **Updater signal & scope hardening:** Checked `ESRCH` vs other `kill(SIGTERM)` failures in `FollowRelays`, moved
  `FollowRelays` inside `InPlaceUpdater.Install`'s `try/finally`, and registered `McpProxy`'s `SIGTERM` handler before
  publishing `.relay`.
- **JavaFX public API reflection & coordinate parity:** Resolved `PixelReader.getArgb`, `Image`, `Scene`, `Node`,
  `Bounds`, `Labeled`, `TextInputControl`, and `ButtonBase` via public exported API types, and computed scene-space
  bounds (`localToScene`) matching `click`/`scroll`/`screenshot`.
- **Window scoping, EDT safety & weak IDs:** Replaced strong ID maps with `WeakIdentityKey`/`WeakIdRef` +
  `ReferenceQueue`, verified descendant membership on `@id` lookups, scoped untargeted focus strictly to the chosen
  window, validated visibility/enabled state, and moved Swing title/name lookups onto the EDT.
- **Mutual HMAC auth & bounded loopback resources:** Replaced raw bearer token over TCP with a two-step mutual
  HMAC-SHA256 challenge-response (authenticating peer before sending request), capped concurrency (`Semaphore(4)`),
  bounded line reads (64 KiB), hardened `Json` parser (depth limit, strict literals/escapes, no trailing tokens), added
  expiry-guarded 15 s EDT/FX timeouts, and bound C# requests to launch lifetime.
- **Inspector cleanup & `BuildGate` safety:** Moved temp-dir creation inside `BuildGate`'s `try`, made `Dispose()`
  catch `UnauthorizedAccessException`, and wrapped `ProjectSession` inspector cleanup in inner `try/catch`.
- **Standalone `--mcp` error propagation & native fd 1 isolation:** Isolated native fd 1 via `Libc.Duplicate(1)` +
  `Libc.DuplicateTo(2, 1)` on Unix so native libraries cannot corrupt JSON-RPC stdout, propagated startup exceptions
  to `ready`, and returned exit code `1` on server fault or close timeout.
- **Docs & comments:** Aligned CLI examples with packaged names (`wayfarer-wanderer`, AppImage, Settings › MCP Server),
  separated attached vs standalone trust/consent, documented Java 17+ / Run / Debug vs JDWP attach coverage, and
  cleaned up outdated Phase 0/1 comments in `LaunchArguments.cs`, `McpHost.cs`, and `SettingsDialog.Mcp.cs`.

**Final Phase 5 verification:** Build: 0 warnings, 0 errors. Hugo site build (`hugo --gc`): passed. Full MCP & Phase 5
regression suite (`McpPhase5Tests`, `McpLaunchTests`, `McpAttachTests`, `McpWindowTests`, `McpConsentTests`,
`McpPhase4Tests`, `McpPartsTests`, `NoPassengerInUiTests`): **123 passed, 0 failed** (2 platform/acceptance skipped).

## Order and checks

Phases 0–2 ship together as the first usable release: read-only tools behind consent. Phase 3 is the release where an
agent works in the IDE. Phase 4 items stand alone. Each phase runs the full test suite in an omabox box with
`--env JAVA_HOME=…temurin-26`. Phase 0's attach is a stub, so its check is the CLI subprocess test (`McpLaunchTests`).
From Phase 1 on, each phase also runs an `--mcp-attach` check from Claude Code against `tests/fixtures/jvm/maven` in an
isolated desktop (`run-wayfarer`).

## Decisions (2026-12-05)

1. **`--mcp-attach` first.** `--mcp` (no window) stays in Phase 5.
2. **Passenger's tool names, unchanged**, so agents and skills written for Passenger work against Wayfarer. The server
   is named `wayfarer`.
3. **Headed copies**, as the rest of the shell: no shared library and no change upstream.

## How each phase is run

Each phase is implemented in its own session, then reviewed in a fresh session (Sol 6.2, high effort). Findings are
fixed before the next phase starts. Each phase ends with an "outcome" section in this file: what was done, what
was left, and the review's findings and how they were settled.
