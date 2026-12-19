# What Passenger has that Wayfarer still lacks

**Status** (2026-12-12) — Item 1 (1a and 1b), Item 2, Item 3, Item 4, Item 5, Item 6 (6a and 6b) and Item 7
(7a, 7b, 7c and 7d: the Settings pages, dropped files, kept folds, Next and Previous Region, Open in New Window,
Go to Related, and the "Open project in" question with its unsaved-files question) are implemented. Left out of
Item 7: Run Another Copy, Debug Another Copy and Stop All (the Run window holds one console and ProjectSession
one program), and what Steps 7b and 7c record in `docs/todo.md` (among them the Build page of Build, Run and
Debug, and the settings nothing reads yet). Their starting points are described below.

Wayfarer's vendored copy is at Passenger `72f86ac48` (v0.5.3 + 76). Upstream `main` is at `d97d75a0f` (v0.5.3 + 131).
The three ports of 2026-12-11 (v0.5.3, post-v0.5.3 polish, the remaining IDE features) closed most of the earlier list.
This plan is what is left, found by:

- dumping the actions Wayfarer registers at start (`window.Actions.Registry.All`, a headless test, 250 `app.*` actions)
  and comparing them with Passenger's 678 action ids;
- reading the code where an id is declared for the keymap but never registered (it does nothing, and a menu that names
  it leaves it out without a word, as the editor's right-click menu does with Refactor › Extract Method);
- comparing tool windows, Settings pages and MCP tools.

.NET-only work stays out (see the last section). Each item below is a unit of work: one implementation, then one review,
its findings fixed before the next item starts. The order is by value to a Java or Kotlin user.

## How every item is done

- Hand-ported from upstream where upstream has the feature, with English literals in place of `Words`, each copied
  file stamped (`// From Passenger <sha> <path>, MIT (notices/Passenger/LICENSE)`). Where upstream's is C#-only, the
  behaviour is copied and the backend is the JVM's (JDI, JDT LS, kotlin-lsp).
- Every new action is registered in the window's `ActionRegistry`, placed in the main menu (`MainMenuPlaces`), found by
  Find Action, and greyed with its reason (`WhyNot`) where it cannot run. The keymaps already bind most ids below
  (`Shell/AppActions.cs`); check each keymap (IntelliJ IDEA's first) and bind what is missing.
- Agents get the same feature through MCP where Passenger's tool has it (parameters named as upstream's).
- Tests in `tests/WayfarerWanderer.Tests` (`[AvaloniaFact]`, the `tests/fixtures/jvm/*` projects), one test class per
  item. `NoPassengerInUiTests` passes.
- What is left out goes in `docs/todo.md` with its reason. README's feature list follows user-visible changes.

---

## Item 0: upstream's tail (`72f86ac48..d97d75a0f`)

Small. 55 commits, almost all .NET-only (the Profiler's Async page, Aspire, MAUI Hot Reload, iOS simulators, C# class
diagrams, C# full documentation on hover).

- **Vendored update** to `d97d75a0f`: 5 files in the kept paths — `graphql.tmLanguage.json` (new), `ShownWords.cs`,
  `CompilerNames.cs`, `Tokens.axaml`, `ThemePalettes.cs`. Lock files regenerated.
- **GraphQL files** (`.graphql`, `.gql`, `.graphqls`) coloured by the new grammar; `.graphqlrc` opened as YAML; the
  grammar listed in the notices.
- **A card's actions take Tab** (`PopupFrame.Action`, #2963): Tab and Shift+Tab step through a card's links and its
  action buttons in reading order, Enter presses the one with the keys. Applies to Wayfarer's Quick Documentation and
  problem cards (Show Whole Message, More actions…).
- **Toolbar widgets stay readable** (`ToolbarRow.ReadableLeast`, `WidgetWordsMost`): the project, branch and run
  configuration widgets give way only down to about eight letters beside their icon and chevron, in a fixed order, and
  each holds its words to one shared maximum.
- **Key hints in fields** (`ActionTips.SetWords`): a search or filter field's hint naming its keys uses its whole
  words where they fit and a shorter form where they would end in an ellipsis.
- **A tooltip over cut-off text follows the text** as it changes (#2954's `8a2f78b44`).

Not taken: everything under Profiler, Aspire, MAUI, iOS/Android, class diagrams, and the C# hover expansion
(`WholeDocumentations.CanExpand`), whose backend is Roslyn's.

---

## Item 1: breakpoints that do more than stop on a line

**Before item 1** — `BreakpointColumn` held a set of line numbers per file. The adapter (`Jvm/Debug/WayfarerDebugAdapter.java`)
took `setBreakpoints` with lines only and advertised no breakpoint capabilities. Breakpoints were lost when the
folder closed and stayed in place when lines above them changed. `EditBreakpoint`, `ViewBreakpoints`,
`ToggleBreakpointEnabled` and `MuteBreakpoints` had key bindings but no registered actions.

This item is large: split it as **1a** (model and adapter) and **1b** (the person's UI). 1a lands first.

### 1a. The breakpoint model, its keeping, and the adapter

**Model** (after upstream `Debugging/Breakpoints.cs`, `BreakpointStates.cs`; new `Debugging/` folder in the App):

- `Breakpoint` (abstract): `Enabled`, `Condition`, `HitCondition`, `LogMessage`, `Suspend` (false = a tracepoint that
  logs and goes on), a `Key` unique per window, and a `Status` per running session (bound, moved by N lines, pending,
  not bound with the adapter's reason, off, muted).
- `LineBreakpoint` (path, line, `Temporary`), `ExceptionBreakpoint` (a type's full name or "Any exception";
  `Caught`, `Uncaught`, and optionally a class filter), `MethodBreakpoint` (type and method, optionally its parameter
  types; stops on entry, optionally on exit).
- `Breakpoints` (the window's set): add, remove, change, `In(path)`, `Muted`, a `Changed` event. `BreakpointColumn`
  draws from it instead of its own sets.

**Drawing** (the gutter, as IntelliJ draws them): a filled dot; a hollow one when off; a dot with a question mark when a
condition is set; a diamond for a tracepoint; greyed with a slash when muted; a cross while the adapter says not bound,
its reason in the hover. A line breakpoint the adapter bound on another line is drawn where it bound, and says so.

**Following edits:** a line breakpoint moves with its line as text is inserted or deleted above it (follow the
editor's line changes, as bookmarks already do — reuse that code). A deleted line deletes its breakpoint.

**Keeping:** the folder's breakpoints in its state (`Shell/State`, a `breakpoints.json` beside the folder's other kept
files), written after a short wait, read when the folder opens. `Reset()` on folder switch stays, then loads the new
folder's.

**Adapter** (`WayfarerDebugAdapter.java`):

- `initialize` answers `supportsConditionalBreakpoints`, `supportsHitConditionalBreakpoints`, `supportsLogPoints`,
  `supportsFunctionBreakpoints`, `supportsExceptionOptions`, and `exceptionBreakpointFilters` (`caught`, `uncaught`).
- `setBreakpoints` takes each breakpoint's `condition`, `hitCondition` and `logMessage`, and answers each with
  `verified`, `line` (the line it bound on) and `message` (why not). Each `BreakpointRequest` carries its breakpoint's
  properties.
- **Conditions** are evaluated by the adapter's own interpreter (the one Evaluate uses) in the stopped frame. False:
  resume without reporting a stop. An error: stop, and say the condition's error in the Debug console (IntelliJ's
  choice). In a Kotlin file the condition is read as Java (the interpreter is Java's); the edit popup says so.
- **Hit conditions** `N`, `==N`, `>=N`, `%N`: counted in the adapter per breakpoint. `==N` can use
  `BreakpointRequest.addCountFilter` once; the others count by hand.
- **Log messages** `text {expression}` evaluated at the hit, sent as an `output` event (`category: console`), then
  resumed unless `Suspend` is also asked.
- `setExceptionBreakpoints` (filters and `exceptionOptions` with type names): an `ExceptionRequest` per type
  (`createExceptionRequest(refType, caught, uncaught)`), a `ClassPrepareRequest` for a type not loaded yet. The stop
  reports `reason: exception` and `description`/`text` with the type and message; `exceptionInfo` answers type,
  message and stack.
- `setFunctionBreakpoints`: a `MethodEntryRequest` filtered by class (`addClassFilter`), checked against the method
  name and signature at the event. Method entry events are slow on HotSpot; the popup says so, as IntelliJ does.
- Temporary breakpoints: removed by the shell after their first hit (`stopped` event's `hitBreakpointIds`).
- Muting: the shell sends empty sets for every file (and no exception filters) while muted, then the real ones again.

**MCP:** `breakpoint_set` takes `condition`, `hitCondition`, `logMessage`, `suspend`, `enabled`, `temporary`,
`exception` (with `caught`/`uncaught`) and `method`, as upstream's does without its .NET-only parameters (attribute,
control, property, bindingErrors, scriptErrors, waitFor, snapshot). `debug_state` reports each breakpoint's status.

**Tests:** the adapter against a fixture program: condition true/false/error, each hit condition, a log message with
two expressions, an exception caught and uncaught, a method entry, a temporary breakpoint gone after its hit, a line
with no code binding to the next. The model: a breakpoint following an insert above it, removed with its line,
kept across a folder close and open.

### 1b. The person's breakpoint UI

- **Edit Breakpoint popup** (`EditBreakpoint`, IntelliJ's Ctrl+Shift+F8 at a line; also right-click on a dot): Enabled,
  Suspend, Condition (an editor field with completion from the adapter while debugging), Log message, Hit count,
  Remove once hit; More (Ctrl+Shift+F8 again) opens the dialog on it. Enter applies, Escape cancels. After upstream's
  `BreakpointPopup` and `BreakpointViews`.
- **Breakpoints dialog** (`ViewBreakpoints`): every breakpoint grouped by kind (Line, Method, Exception), each with a
  check box for Enabled; the chosen one's fields on the right as in the popup, plus an exception breakpoint's Caught /
  Uncaught and class filter. Add (+): Line is not offered (it is set in the gutter); Method… and Java Exception… (a
  type picked from `workspace/symbol` and the JDK's types). Remove, Go to Source, Mute. After upstream's
  `BreakpointsWindow`.
- **Actions:** Toggle Breakpoint Enabled (`ToggleBreakpointEnabled`; Ctrl+click on the dot), Toggle Temporary
  Breakpoint (`ToggleTemporaryBreakpoint`), Toggle Method Breakpoint (`ToggleMethodBreakpoint`, the method at the
  caret, via `documentSymbol`), Mute Breakpoints (`MuteBreakpoints`, also a button in the Debug window's bar), Remove
  All Breakpoints (`RemoveAllBreakpoints`, asks first), Export/Import Breakpoints (`BreakpointsExport`/`Import`, a
  JSON file in the folder's format).
- **The exception's card** (after upstream `ExceptionCard`): stopped on an exception, a card under the throwing line
  gives its type, message and the first frames, with Copy and a link to each frame; Escape closes it.
- **Debug window:** the Console says each tracepoint's line, each condition error, and why a breakpoint did not bind.

**Tests:** headless pictures of the popup and dialog (`run-wayfarer` skill for a look); the actions greyed with their
reasons outside a debug session where they need one.

---

## Item 2: stepping and the debug session's actions

**Today:** Run to Cursor, Smart Step Into, Show Execution Point and Detach are bound in the keymaps but not
registered. The adapter excludes `java.*`, `javax.*`, `jdk.*`, `sun.*`, `com.sun.*` and `kotlin.jvm.internal.*` from
every step.

- **Run to Cursor** (`RunToCursor`, IntelliJ's Alt+F9): resume until the caret's line, stopping at breakpoints on the
  way, as IntelliJ does. **Force Run to Cursor** (`ForceRunToCursor`, Ctrl+Alt+F9) passes them. The shell sets a
  temporary line breakpoint (Item 1a) at the caret and, for Force, disables the others until the stop, then restores
  them. Refused on a line with no code (the adapter's `verified: false`), saying so.
- **Force Step Into** (`ForceStepInto`, Alt+Shift+F7): a step with no class exclusions. **Force Step Over**
  (`ForceStepOver`): over, ignoring breakpoints in the calls (breakpoint requests disabled for the step).
- **Smart Step Into** (`SmartStepInto`, Shift+F7): the calls on the current line offered in a popup; the one chosen is
  stepped into. Adapter: answer `stepInTargets` from the current method's bytecode for the line (JDI's
  `Method.bytecodes()` over the line's code index range, reading the `invoke*` instructions against the class's
  constant pool, which `ReferenceType.constantPool()` gives), in call order, lambdas' bodies included as IntelliJ
  lists them. `stepIn` with a `targetId` steps into until that method's first line (a `MethodEntryRequest` filtered on
  its class, checked against name and signature), then stops. A JDK where `canGetBytecodes()` or
  `canGetConstantPool()` is false: Smart Step Into greyed, saying why.
- **Show Execution Point** (`ShowExecutionPoint`, Alt+F10): reveal the stopped line in its file.
- **Detach** (`Detach`): for an attached session, disconnect leaving the program running (`vm.dispose()` without
  `exit`). Reattach (`ReattachToProcess`): attach again to the last host and port.
- **Drop Frame / Reset Frame** (IntelliJ's; not in Passenger): `ThreadReference.popFrames` on the chosen frame, from the
  Frames list's menu. Optional within this item.

**Tests:** each step kind on the fixture program, stopping where expected; Detach leaving the target alive.

---

## Item 3: running and debugging one test, and the test window

**Today:** the only test action is Run Module Tests (`app.tests.run`). The Tests window is a flat list of the last
run's cases with a filter, no toolbar. `TestSelector` already takes a class or a method (`-Dtest=` for Maven,
`--tests` for Gradle), and `JunitTestDiscovery` finds JUnit tests in source — only the MCP `tests_run` tool uses them.
Main classes are found already (`JvmMainClass` in the workspace snapshot).

- **Gutter run icons** (after upstream `Testing/TestGutter`, `MainWindow.RunMarks`): a run icon beside each test
  method and test class (`JunitTestDiscovery`, read again on a typing pause), and beside each `main` (Java
  `public static void main`, Kotlin top-level `fun main` and `@JvmStatic main`). A test's icon shows its last outcome
  (passed, failed, not run). Click: a menu with Run, Debug, and for a class Run all its tests; for `main`, Run and Debug
  that class (making a run configuration for it if none exists, named as IntelliJ names it).
- **Run/Debug at the caret** (`RunTests`, IntelliJ's Ctrl+Shift+F10, and `DebugTests`): in a test file, the method or
  class at the caret; in the Explorer, the module or package chosen; in a file with `main`, that program. The Run menu
  names what will run ("Run 'GreetingTest.message()'").
- **Debug a test:** Maven: `-Dmaven.surefire.debug="-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:<port>"`;
  Gradle: an init script setting the test task's `debugOptions` (enabled, server, suspend, the port Wayfarer chose).
  Wayfarer attaches as Attach to JVM does (`AttachDebugAsync`) once the port listens, with the window's breakpoints.
- **The Tests window:**
  - A tree: module › class › method, each with its outcome and time; parameterized and repeated tests under their
    method. Counts in the header.
  - A toolbar: Rerun (`RerunTests`), Rerun Failed (`RerunFailedTests`, the failed methods as one selector list), Run
    All (`RunAllTests`), Debug (`DebugTests`), Stop (`StopTests`), Show Passed / Show Ignored toggles, Expand/Collapse
    All, Run Until Failure (`RunTestsUntilFailure`).
  - Enter or double-click goes to the test; a failed test's detail shows its message, expected/actual, and its stack
    with links (Item 4). Click to See Difference for an `assertEquals` failure (Compare Files' view on the two
    strings).
  - Running tests show as they finish where the build reports them (Gradle's test events through the project host,
    or the report folder read as files appear); otherwise at the end, as today.
- **MCP:** `tests_list` and `tests_run` already exist; `tests_run` takes `debug` as upstream's does.

**Tests:** a Maven and a Gradle fixture: run one method, one class, rerun failed after a failure, debug one test
stopping at a breakpoint inside it; the gutter icons on a test file and on a `main`.

---

## Item 4: links in the consoles and the terminal

**Today:** the vendored `TerminalView` has a `Links` hook (`Func<ReadOnlySpan<char>, …>`) and `LinkTo`, which Wayfarer
never sets. A stack trace in the Run or Debug console, or a path in the Terminal, cannot be clicked.

After upstream `ToolWindows/ConsoleLinks.cs` (888 lines; its .NET frame forms replaced by the JVM's):

- **Java and Kotlin stack frames:** `at com.example.Main.run(Main.java:12)`, `at app//com.example.Foo.bar(Foo.kt:7)`,
  module-prefixed frames (`at java.base/java.lang.Thread.run(Thread.java:1583)`), `Caused by:` lines. The file is found
  from the package and the file name under the folder's source roots (the snapshot's modules), else by
  `workspace/symbol` on the class; JDK and library frames open the library source as Go to Declaration does
  (`java/classFileContents` for `jdt://`), or are drawn as plain text where none is found.
- **Compiler messages** in the Run console (javac's `path:12: error:`, kotlinc's `e: file:///…:12:5`), as the Build
  window's `OutputDiagnostics` reads them.
- **Paths** in the Terminal: absolute, and relative to the shell's folder or the open folder, with `:line[:column]`;
  web addresses; OSC 8 links.
- Each found off the window's thread and remembered per line; Ctrl+click (or a plain click, as upstream's setting says)
  opens the file at the line.
- The same finder serves the Tests window's failure detail (Item 3) and the Debug console.

**Tests:** each frame form resolved against the Maven fixture; a library frame; a relative path in the Terminal after
`cd`; a line drawn again finding nothing new.

---

## Item 5: refactorings and code actions people can reach

**Today:** the MCP `refactor` tool already runs Optimize Imports, Extract Method, Extract Variable, Extract Constant
and Inline through the servers' code actions (`EditorWindow.AgentNavigation.cs`, `NormalizeRefactorKind`,
`RefactorOnlyKinds`). None of them is an action a person can run; the keymaps bind them, and the editor's right-click
menu lists them, but they are not registered, so they are dropped. Show Context Actions (Alt+Enter) lists them among
the rest.

- **Actions**, each asking the server for code actions of its kind at the caret or selection and applying the one it
  finds (one undo step, through the same path as quick fixes), or listing them where there are several:
  - Optimize Imports (`OptimizeUsings`, Ctrl+Alt+O) — `source.organizeImports`. On a folder or module in the
    Explorer: every file under it, asked first.
  - Extract Method (`ExtractMethod`, Ctrl+Alt+M), Introduce Variable (`IntroduceVariable`, Ctrl+Alt+V), Introduce
    Constant (Ctrl+Alt+C, a new id), Introduce Field (`IntroduceField`, Ctrl+Alt+F; JDT's `refactor.extract.field`
    where offered), Introduce Parameter (`IntroduceParameter`, Ctrl+Alt+P; JDT's `refactor.introduce.parameter`),
    Inline (`Inline`, Ctrl+Alt+N).
  - After the edit, the new name is selected for inline rename where the server's edit says where it is (JDT puts the
    caret there; start Rename on it).
  - Refactor This (`RefactorThis`, Ctrl+Alt+Shift+T): a popup of every `refactor.*` action at the caret, plus Rename.
- **Change Signature** (`ChangeSignature`, Ctrl+F6) where JDT LS offers it (check the bundled version's
  `java.action.changeSignature` / `refactor.changeSignature`); otherwise left out with its reason. Move, Safe Delete,
  Pull Members Up, Push Members Down, Extract Interface: JDT LS offers some as commands (`java/move`, extract
  interface in recent versions) — check the bundled version; take what it answers, leave the rest in `docs/todo.md`.
- **Parameter Info** (`ParameterInfo`, Ctrl+P): `textDocument/signatureHelp` at the caret in a card above the call,
  the current parameter in bold, overloads listed; follows the caret while it stays inside the call's parentheses;
  also shown on typing `(` and `,` (a setting, on by default). After upstream's Parameter Info card.
- **Quick fixes that change other files** (left over from 2026-11-30, `QuickFixes.Parse`): Create class, Create
  method in another class, and fixes that run a server command, applied through `workspace/applyEdit` with a preview
  of the files touched, as Rename's.

**Tests:** each action on the Maven fixture, Java and Kotlin where the server offers it; one undo step each; greyed
with its reason where the server offers nothing.

---

## Item 6: selection and usages in the editor

- **Extend / Shrink Selection** (`ExtendSelection`, Ctrl+W; `ShrinkSelection`, Ctrl+Shift+W): `textDocument/selectionRange`
  at each caret, the chain kept so Shrink walks back exactly; each step one selection change (multi-caret: each caret
  its own chain). Where a server lacks the request (check kotlin-lsp's capabilities at start), fall back to word →
  string/bracket contents → brackets → line → block by the editor's brackets. Upstream's `SelectionRanges` is C#'s; take
  its behaviour and its tests' cases, not its code.
- **Highlight usages at the caret:** the caret resting on a name highlights its reads and writes in the file
  (`textDocument/documentHighlight`, already used by inline rename), after a short pause, kinds drawn apart (write
  stronger), on the error stripe too. Highlight Usages in File (`HighlightUsages`, Ctrl+Shift+F7) keeps them until
  Escape, and F3/Shift+F3 step through them.
- **Show Usages popup** (`ShowUsages`, Ctrl+Alt+F7): the usages of the name at the caret in a popup by file and line
  with the line's code, Enter going there, a button to open them in the Find window. Usages counted without the
  declaration where the server marks it (see `docs/todo.md`, "Declaration-excluded usage counts").
- **Next / Previous Usage** (`NextUsage`, `PreviousUsage`, Ctrl+Alt+Down/Up in IntelliJ): through the highlighted
  usages in the file.
- **Usage counts over declarations** (upstream's Signposts, IntelliJ's code vision): "N usages" and "N implementations"
  above each type and method, from `textDocument/references` and `implementation` per visible declaration, batched
  and cached by the file's version; a click lists them. A setting, on by default. Optional within this item: it is the
  most expensive request load here — measure on the Maven fixture before turning it on by default.

**Tests:** selection chains on Java and Kotlin snippets; highlight kinds; Show Usages' rows and Enter.

---

## Item 7: Settings pages, and small shell gaps

**Settings.** Wayfarer has one Editor page of about 30 rows and one Build, Run and Debug page. Upstream splits them;
Items 1–6 add settings that need a place.

- Editor › **Typing** (auto-close brackets, smart indent, Parameter Info on typing, completion), Editor › **Analysis
  and Hints** (problems at the end of the line, holding problems while typing, inlay hints, usage counts), Editor ›
  **Saving** (reformat on save, autosave), Editor › **Code Style** (the Java formatter profile and Kotlin's, which
  `docs/todo.md` asks for).
- Build, Run and Debug › **Build**, **Run**, **Debugger** (step filters as a list: the excluded packages Item 2's step
  uses, editable; whether a condition's error stops; the method breakpoint warning), **Unit Tests** (show passed and
  ignored tests, and the other choices Item 3's window adds).
- **Explorer** page (what the Explorer shows, sort, follow the open file).
- Each moved row keeps its setting's key; search finds it under its new page.

**Small gaps:**

- **Files dropped on the window** from the system's file manager (upstream `MainWindow.Drops`): a folder opens as the
  workspace (asking where a project is open); files open in the editor.
- **Folds kept per file** (upstream `MainWindow.Folding`): a file reopens folded as it was closed, with the folder's
  state.
- **Next / Previous Region** (`NextRegion`/`PreviousRegion`, F6 / Shift+F6 in Rider's maps): the keys go round the
  window's regions (editor, open tool windows, toolbar, status bar) in one order.
- **Open in New Window** (`OpenInNewWindow`): a tab's file in a window of its own (Wayfarer runs one window per
  process, so it starts another Wayfarer on the folder with the file, as Open Worktree does).
- **Run Another Copy / Stop All** (`RunAnotherCopy`, `DebugAnotherCopy`, `StopAll`): only if the Run window takes
  several runs at once. Decide first; if not, leave them out with that reason.
- **Go to Related** (`GoToRelated`, Ctrl+Alt+Home): for an FXML view its controller and back, for a `.form` its bound
  class and back, for a test its subject (Go to Test's other way).

---

## Item 8 (optional): the large subsystems

Each is its own plan if taken. None depends on Roslyn, so each could be ported; sizes are upstream's App code only.

| Subsystem | Upstream | Size | What a JVM user gets | Notes |
|---|---|---|---|---|
| DB Deck | `Database/` | 69 files, ~19k lines | Database tool window, SQL console, table editor, schema diagram | Its drivers are .NET (Npgsql, MySqlConnector, SQLite, DuckDB); a JDBC URL from `application.properties` could feed its connection list |
| Containers | `Containers/` | 42 files, ~12k lines | Docker/Podman tool window, logs, shell, compose | Spring Boot's `compose.yaml` and Testcontainers are the JVM's uses |
| HTTP Requests | `Endpoints/` | 24 files, ~5.8k lines | `.http` files run in the editor, request variables, responses | Endpoint discovery is ASP.NET's; for Spring, `@RequestMapping` via `workspace/symbol` would be new |
| Table Viewer | `Tables/` | 15 files, ~3.7k lines | CSV/TSV/XLSX opened as a sortable grid, copy as CSV/TSV/JSON/SQL | `Collation.ShownNumbered` is already vendored for it |
| Discord | `Discord/` | 3 files, ~0.6k lines | Rich Presence | Settings › General › Discord |
| UI languages | `xlf/` everywhere | — | Wayfarer in the 12 languages upstream ships | Wayfarer's literals are English by design (each port replaced `Words`); this would undo that choice |
| Coverage | `Testing/Coverage*` | — | Coverage in the gutter and a tree | Upstream instruments .NET; the JVM needs JaCoCo's agent on the test JVM and its XML report |
| Profiler | `Passenger.Profiler` | — | CPU and memory profiling | Upstream reads EventPipe; the JVM would need Java Flight Recorder (`jcmd JFR.start`) and its own reader |

## Not taken, and why

- **.NET-only:** Aspire, Godot, Unity, NuGet, EF Core Migrations, MAUI and mobile, XAML/WPF/WinForms designers and Live
  Tree, the IL Viewer, Modules, step-back debugging (Timeline, Step Back, Restart to Record), snapshots and Debug
  Memory, .NET Hot Reload's specifics, Code Metrics, Find Clones, Inspect This, Dependency Map and class diagrams,
  Syntax Tree, Run Inspection by Name, Create Fake, test sessions' .NET runners, completion kind filters, Target
  Framework, user secrets, Docker Support for .NET projects, `passenger-ide` command install.
- **Set Next Statement:** the JVM cannot move a thread's position within a frame; Drop Frame (Item 2) is its nearest.
- **MCP:** Wayfarer has every MCP tool of upstream's that applies; `app_binding_errors`, `app_details`,
  `debug_set_next_statement`, `clones`, `dependencies`, `profile`, `telemetry`, `godot_editor`, `nuget_*`,
  `containers`/`container_*` and `database` stay out with their features (the last two come back with Item 8).

## Order and checks

0 → 1a → 1b → 2 → 3 → 4 → 5 → 6 → 7, then Item 8's subsystems only if asked. Item 4 before Item 3's failure detail
if Item 3 runs long (the detail's links need it). Each item: build with 0 warnings, its test class and the touched
suites green, the full suite before its review; a picture of each new popup, dialog or window state for the review.
