# To do

Work left for later, each with what it needs.

## Run Tests with Coverage: what was left out (2026-12-30)

Tests run with JaCoCo's agent (Gradle and Maven), the gutter marks the lines they ran and the Coverage window sums them. Left out:

- **Programs.** Only tests are measured; IntelliJ also runs a `main` with coverage. The agent's option would go where the
  profiler's does (`JvmProfilingLaunch`).
- **Percentages in the Project window, a merge of several runs, and an HTML export.** JaCoCo's tool can write the HTML.
- **An agent's tool.** `ide_action` starts `app.tests.coverage`, but no MCP tool reads the percentages.
- **IntelliJ projects,** which have no JUnit runner here, and **Android** variants, whose classes the Android plugin changes.
- **Kover.** A Gradle project's own JaCoCo is turned off for the run. Kover's agent is not, and may change classes before
  JaCoCo reads them, which then count as not run.
- **Undo.** A line typed over loses its mark and does not get it back by Undo.

## CSV / TSV table viewer: what was left out (2026-12-29)

CSV and TSV files open as read-only tables (`TableFile`, `TableViewer`, `TableSearch`, `FilteredTable`) with
Table/Text switching, header row toggle, delimiter detection, sorting, row filtering, cell search and bounded
background reading. Left out:

- **Excel workbooks (`.xlsx` and other spreadsheet formats).** Upstream's `Workbook.cs` and `CellFormat.cs` (sheet
  switching and Excel number/date formatting) are not ported.
- **Resource tables (`.resx`, `.xlf`).** Upstream's `ResourceTable.cs` and resource-file cell editing are not ported.
- **Editing cells in the table.** The table view is strictly read-only; editing happens in the Text view, which the
  table follows on edits and disk reloads.
- **Side-by-side Table and Text split.** Table and Text toggle in place rather than displaying side-by-side in one split
  (the file can still be opened in two editor splits).
- **Oversized files (> 10M characters).** Files larger than `CsvBounds.Default.MaxChars` open in Text view with their
  full editable text; switching to Table parses only the first `MaxChars` characters and displays a partial-file notice.

## Editor display options (2026-12-19)

The editor now supports indentation guides and the line-length ruler (`24ddc10d3`).
Relative line numbers (`61b20c4f3`) are done: a setting in Settings › Editor. How many lines a
wheel notch scrolls and the Markdown text size are settings there too.

Sticky lines and the code map (2026-12-30) have these limits:

- With no folds from a language server (Groovy, CSS, JavaScript, HTML, or Java and Kotlin before their server has answered),
  a block's heading is found by indentation, at most 4,096 lines above the view. Code that is not indented by its blocks can
  pin fewer lines, or none.
- Which line begins a method comes from the grammar (Java, Groovy, JavaScript, TypeScript) or the line's first words (Kotlin). In other
  languages, and in a Gradle script's own blocks, the innermost blocks are pinned.
- Diffs, merges, search previews and Markdown files have no sticky lines.
- The map's blocks fade in 0.3 s under the pointer. Passenger turns that off where the system asks for less motion;
  Wayfarer does not read that setting yet (`CodeEditor.Eases` is there for it).

## Type Declaration, Base and Derived Symbols: what Item 4 left out (2026-12-18)

- **Kotlin places with no source.** kotlin-lsp gives a JDK type as `jrt:///…/String.class`, and a library without a
  sources jar as a compiled class; Wayfarer has no reader for either, so such a place is left out and, when it is the only
  one, the status bar says the place is only in compiled classes. Java's `Object` as a Kotlin type's base is lost the same way,
  and so, on some runs, is `kotlin.String`, which kotlin-lsp then gives as `kotlin-stdlib.jar!/kotlin/kotlin.kotlin_builtins`
  though the sources jar lies beside it.
- **Go to Declaration into Kotlin library sources.** Go to Type Declaration and Base Symbols open kotlin-lsp's
  `jar:///…-sources.jar!/…` places (written read-only under the user's temporary folder, as the JDK's class sources are); Go to Declaration and Go to
  Implementation do not handle `jar:` yet.
- **The type of a Java method.** JDT LS never answers `typeDefinition` on a method or a primitive, so Go to Type
  Declaration says so instead of going to the return type as IntelliJ does. The return type could be read from the hover
  card and found by name, which is the text search the item ruled out.
- **Keys VS Code's and Emacs's keymaps lack.** VS Code's binds no Base Symbols and Emacs's leaves Derived Symbols unbound,
  as upstream's do; Find Action and the menus reach both.
- **Focus back on the editor after a list.** Upstream returns focus to the editor when the Find window shows several
  places from a key; Wayfarer's shared way of going to several places (Go to Implementation's) has no such step.

## File history: what Item 3 left out (2026-12-18)

- **A rename Git cannot see.** A file moved with plain `mv` outside Wayfarer, and not staged, is a new untracked file to
  Git, so Show History, Show History for Selection and Compare with Revision are greyed for it ("not tracked by Git").
  A move made in Wayfarer, or with `git mv`, is followed.
- **A held-back file moved and moved back.** Its hold follows it to the new name, but Git lists a file moved back as
  changed in place, so the hold stays under the other name and the file comes back ticked in the Commit window.
- **A staged rename with `status.renames=false`.** Wayfarer's status follows the person's `status.renames`, so with it
  off a file moved with `git mv` and not committed reads as one deleted and one added: Show History, Show History for
  Selection and Compare with Revision are greyed for it as not committed yet. Turning renames on for that read alone would
  make the Commit window disagree with `git status`, so it was left.
- **Get from Branch or Tag lists the current branch,** as Wayfarer's did before; upstream leaves it out of that list.
- **No keys.** No keymap binds Show History, Show History for Selection, Compare with Branch or Tag or Compare with
  Revision (IntelliJ IDEA's and Rider's have none), so none is bound.

## Kotlin server: give it Wayfarer's model (2026-12-17)

**Status:** switched for Gradle and Maven on 2026-12-23; a project IntelliJ builds itself and a
folder with no build stay on the server's own import, and the status bar's tip says why. The import kotlin-lsp would make of a build is not made any more. Its `json` build tool reads a `workspace.json` instead, named by
`initializationOptions.projects: [{"type": "json", "path": "file:///<folder>"}]`, so the file lies in Wayfarer's own folder and no build is evaluated again.

**What there is:** `KotlinModelLifecycle.cs`, one for each session, writes each accepted model, has the server read it, gives the last one it took again where it refuses one, and tells the window how it stands. `KotlinModelRoute.cs`
says which projects are given a model. `KotlinWorkspaceModel.cs` makes the workspace of a snapshot, with a list of what it cannot tell (`Tellings` has every
compiler setting and what becomes of it); `KotlinWorkspaceExport.cs` writes it while the session still has the model it is of (`WorkspaceImportSession.Hold`), in a
folder of its own (`KotlinExportFolder.cs`); `KotlinServerModel.cs` asks the server for one model at a time and says which it answers by and what of its answers may be shown.
`KotlinWorkspaceModelTests` compares the workspace with the server's own export (kept in `tests/fixtures/jvm/kotlin-export/`, each difference named in
`KotlinExportDifferences`) and, with `WAYFARER_LANGUAGE_ACCEPTANCE=1`, has the server answer by it on Gradle and Maven. Timings are in [`validation/jvm-backends.md`](validation/jvm-backends.md).
Of a multiplatform module and an Android one it tells what `JvmModule.Platforms` has (`PlatformTellings`): a module for each source set, and of Android the selected variant alone. `KotlinVariantTests`
does the same for those two. A folder or an `R.jar` that a task has yet to make is in `Awaited` with that task: run it, then write the workspace again. An Android module with no variant
selected is left out, with a gap that says why and names the modules that use it; all else of the project is told. The workspace is empty only where nothing else has Kotlin. An empty one takes
the last one's place only when the model is current, every variant was read and none has the name asked for, so that the server does not go on answering by the variant before.
Else the last file stays and `KotlinWritten.Why` says it is out of date.

**Of Android's builds, in Java's view of a module since before there were platforms:** the arguments and the processor path of every variant's Java compile are asked for. So the
processor configurations of the variants that are not read are resolved, and with an SDK that lacks the platform Android's plugin looks for it once for each compile, and would
fetch it under a licence that was accepted. What is read for platforms adds neither (`KotlinVariantImportTests`).

**What the server does** (seen on 271.3588.0):

- It takes a changed file by `intellij/reloadWorkspace` in one to three seconds and keeps unsaved text, so it is not restarted. The request's answer is the same
  for a file it could not read, and for about a second after a good one it still answers by the old model, then with no problems at all.
  `intellij/workspaceImportState` says which it was (`KotlinServerModel`); problems published before that are the old model's.
- A file it cannot read, a key it does not know among them, leaves it with **no** model, not the last one, and it does not import by itself. The last good file is to
  be given again, and the problem shown.
- Started with no file there, it answers by the model an earlier session gave it, which it keeps by the project's path: `BLOCKED` is a problem to show too.
- A reload that is cancelled goes on regardless, so the next is asked for once its import has ended.
- A source folder made after the server was told of it is never seen. The projection leaves out those that are not there (`Awaited`), and the
  workspace has to be written again once one is, as after a build that generates sources. Files in folders it knows it sees by itself.

**What it cannot be told:** patterns that leave out some of a folder's files; several source sets compiled as one; a source set that several compilations read by other settings, of which it has the owning one's; one folder in two sets, which it opens in one of them;
an argument with a quotation mark; what is for Kotlin/Native alone (untried), and what a set is for where the import does not know it, which is left out as the server would take it for the JVM's; an option of a compiler plugin given without the plugin's name; a JDK of its own for the Java beside the Kotlin; classes that are no source
set's; a library that the compiler would add itself. Each is a gap the projection says, as is a JDK that is not there, with the one read in its place, and
whatever may hold a secret, without it. The order of the runtime classpath is not told where it is another than the compile classpath's, and is no gap: the server runs nothing.

An earlier try on Linux, one run each, with a model the server had exported itself: seconds until Go to Declaration answered, its own import / `workspace.json`,
spring-boot 136 / 22 on a first open and 17 / 26 on a reopen; jadx 17 / 24 and 19 / 22, slower with the file. Three trials on Windows since have it faster on jadx: 18 / 14 and 29 / 18.

- **No fallback to the server's own import.** JetBrains calls the format temporary but likely to stay for a while, and to
  support multiplatform as Gradle import does (Kotlin/kotlin-lsp issue 153). A model the server refuses is said as a problem.
  An expired server is replaced by JetBrains' latest (`LatestKotlinAsync`), so each new release is to be tried with the format: run the Kotlin classes with `WAYFARER_LANGUAGE_ACCEPTANCE=1`.
  271.3588.0, 271.4960.0 and 271.6135.0 take it. The first stopped starting in the afternoon of 2026-12-23, 30 days after `majorVersionReleaseDate` in its `product-info.json`. By that 271.4960.0
  ends on about 2027-01-09. 271.6135.0, the default since 2026-12-29, ends in the afternoon of 2027-01-23, seen by starting it with a later clock, and the real-server tests end with it.
- **Kotlin compiler settings in the model:** there
  (`JvmCompilation.Kotlin`), read in the one import: versions, JVM target, opt-ins, arguments, compiler plugins and their options, and whose
  `internal` a compile sees, each with where it is from or why it is not known.
- **What of them is not known, and is not guessed:**
  - *Gradle:* a JDK given to one Kotlin task apart from the project's toolchain (`kotlinJavaToolchain`), as only the plugin's internals tell its
    home: the compilation says it runs on its module's. Of the generated folders, one that the build gives a set with no task that writes it
    (the compile only depends on that), and KSP's where its plugin gives them to the compile alone. A setting that a task makes. The JVM
    default mode where `kotlin-dsl` rewrites an `-Xjvm-default` argument, which it does by its version.
  - *Maven:* the options that a compiler plugin adds of itself, for those but `all-open`, `spring`, `no-arg`, `sam-with-receiver`,
    `kotlinx-serialization`, `power-assert` and `jpa` (not between Kotlin 2.2.20 and 2.4.20): `pluginOptions` is then unread. The JDK that
    maven-toolchains-plugin chooses is the module's. The standard library that the plugin adds as a Maven extension (2.4.20) is not on the classpath.
- **Not switched: projects IntelliJ builds itself.** Their files hold what a person changed and no default, and these are needed before the Kotlin
  server is given such a project: the language and API version and the JVM target of a project that names none (the bundled compiler's of
  whichever IntelliJ opens it); the module name the compiler is given; the compiler plugins that IntelliJ's own plugins add (all-open, no-arg,
  serialization are options in a facet, and their jars are IntelliJ's); a facet of the form written before version 2; modules made friends by an
  imported Gradle or Maven project (`additionalVisibleModuleNames`, whose friends are unread). What is read: `.idea/kotlinc.xml` and a facet's own settings, in both forms.
- **`HelperFolders` was not used for the exports:** where it cannot have a folder of its own it falls back to the system's temporary one, which nothing sweeps; it takes
  a folder for a dead process's by the number in its name alone, and removes it with all that is in it; and on Windows it takes a helper folder that is a link
  (`UserTemporary.Own`). The exports' own folder has none of the three. For the language servers' private state they stand.

**Not seen, or known and left:**

- **What a server without the format does** when it is given one and lives: 271.2085.0 has expired and ends at once. It is refused by its version, before it is started.
- **A Maven source set of its own without an association:** the fixture has none, so that main's `internal` is out of its reach is seen on Gradle alone.
- **IntelliJ's own projects:** the projection makes them, with gaps, and no server was given one. On its own import the server said no errors for its first 19 s.
- **Evaluations on a large project:** none by the server on the two fixtures, by the exact count of each step, reloads too; on jadx none at its start, cold and warm. A reload of
  jadx was not tried.
- **Problems of the model before, said late.** A `publishDiagnostics` names the version of the text and no model. Seen on the real server after a model was given again: problems of the model
  before, for a text that had not changed. So only what is said of a text given since is shown as it is (`KotlinServerModel.IsSure`); else the file is asked about and the answer shown.
- **Nothing found at first.** After a start the server finds declarations at once, and says of every file that it has no problems until its first look through the project is over: 23 s after it said that it
  had read the model, on a small Maven project (271.4960.0). It says so with `intellij/ready-for-test`, which no documentation names. Until then it is asked for no problems, and nothing found is asked again
  (`KotlinServerInstall.FirstLook`); a server that does not say it is believed after two minutes, so on a project that takes longer a file with errors may then be called clean. After a reload the message does not come
  again: nothing found is asked again until a declaration was found (problems: not by that) or 5 s are over (`Settling`), a guess from small projects.
- **271.4960.0 could not import a Maven project by itself on Windows:** `mvnw install:install-file` of its own helper plugin ended with 1 at once. 271.6135.0 can on Linux, and writes the `maven.json` that is kept, so
  `KotlinWorkspaceModelTests.TheServersOwnExportIsTheOneKept` runs for Maven again. It was not tried on Windows. Wayfarer gives the server the model, so only that test needs it.
- **271.4960.0 is slower to its first problems on a warm start** than 271.3588.0 was, by either way (24 s for 10 to 14).
- **A refusal is said without the server's reason,** as its words may hold a repository's address or a compiler argument.
- **Files that go quiet in the middle of a build in a terminal** may have the model given early; it is given again after.
- **Two Wayfarers on one folder:** a second server of the same project fails at `initialize`. Not tried with two windows.
- **Memory of the server** on its own import was not measured. With Wayfarer's model it is in [the measurements](validation/jvm-backends.md#measured-after-the-shared-workspace-model).

## Import: where the model differs from the build (2026-12-21)

Found by comparing the import with the build. The first and the second have a skipped test that states what the build does and was seen to fail
without its `Skip`; the test named under the third holds what the import does now.

### Maven import: generated folders, and modules beside an unreadable POM

- A folder that build-helper's `add-source` adds below `target` is the project's own source (`MainJava`), where Gradle's import
  calls one in its build folder generated. `WorkspaceImportTests.ASourceFolderMavenAddsInItsBuildFolderIsGenerated`. Tried once
  and undone: it needs Maven's evaluated build directory from the importer (the parent of the classes
  folder is not it: `outputDirectory` may be `src/classes` or `target/output/classes`), the root's language and test role kept beside
  its generated status, and a root the build names kept as the Java server's root, not left to `GeneratedRoots.Compiled`'s guess
  (an empty folder, or one with only `module-info.java`, would go). It needs a change of the host's protocol.
- While an aggregator's POM cannot be read, the modules it listed are kept from the last import only where they lie below its folder.
  Those it lists beside it (`../core`) leave the model until the POM is repaired, as the model does not say which POM lists a module.

### IntelliJ projects: tests that use another module's tests

IntelliJ gives a module's tests the test classes of the modules it depends on; the import gives them the main classes alone. Taken
from how IntelliJ works, not run against it here. `WorkspaceImportTests.AnIntelliJModulesTestsSeeTheTestsOfTheModulesItUses`.

### Gradle compile tasks of no source set: which sets they compile is seen, not declared

A `JavaCompile` task that is no set's own (a multi-release jar's `compileJava21Java`) is placed in the sets whose folders hold the
files it lists at import, at most 10,000 of them, an archive not opened. Nothing the build declares says so, and no file of the
build changes when a source file is added or deleted, so a kept model keeps the sets it saw until the next import. Such a compilation
says `Observed`. To settle it, keep the task's folders and patterns and place files by them as
they come and go. The model has only the sets the task was seen to compile, so the
host would have to send the rest (a new protocol). `CompilationModelTests.GradlesCompileTasksAreEachACompilation`.

## Previewers: started and written to on the window's thread (2026-12-22)

`PreviewProcess.Start` forks the FXML, form or Compose previewer on the window's thread, and `PreviewProcess.Send` writes a request to its
standard input there, and flushes it. A previewer that reads nothing more, with its pipe full, holds the window's thread, and with it the
timer (`PreviewHost.HungAfter`) that should end such a previewer. It was so before the workspace model plan. It needs the start on a pool
thread, the drawing sent once it stands and dropped where the file or model changed meanwhile, and requests written by a loop of the
process's own from a bounded queue that keeps the newest, so what waits is never the window.

## Designers: the class of a view or form is looked for on the window's thread (2026-12-22)

`EditorWindow.Fxml.ClassSource`, `EditorWindow.FormBoundClass.FormClassSource` and `FormsBinding` ask the disk for a view's controller, a form's
class and the forms that bind a class: a file in each source folder of the view's module, and for `FormsBinding` a walk of those folders (at most
`FormSearchLimit` forms, kept three seconds). Menus, the designers' inspectors and completion ask them where an answer is needed at once.
It was so before the workspace model plan, which changed only which folders are asked. It needs the designers to take a controller that comes later.

## Project Structure and `java_import_status`: folders listed on the window's thread (2026-12-22)

- Project Structure's Sources tab walks an IntelliJ module's folder as it draws the folder tree (`ProjectStructureDialog.Modules.cs`, the tree of
  marked folders): the open folders' contents, each time a mark or a folder changes.
- `java_import_status` (`WayfarerTools.Project.cs`) lists the installed Java servers (`JdtlsInstalls.Find` and the lookups of Wayfarer's own copy and VS
  Code's), which reads each candidate's plugin folder.

Both were so before the workspace model plan. The first needs the tree read on a pool thread and put in as it comes, the later of two winning; the
second an answer made on a pool thread, of the choices as they were when asked.

## Profiling tests of a Maven project on Windows (2026-12-21)

A profiled test run of a Maven project does not start on Windows, nor did it at `0577b18e`. The JVM options go to Surefire on
`mvnw.cmd`'s command line (`-Dmaven.surefire.debug=…`), and cmd takes the `%p` that names the log by the process's id, with all up to
the next option's colon, for a variable of its own; Surefire then says `unbalanced quotes`. Options in a file of the launch's own, named
to the forked JVM as `@<file>` (Java 9 and later, as `-Xlog` is), would need no quoting on any of the ways there. Until then
`JvmProfilingIntegrationTests.ATestIsRecordedInItsOneForkWhateverTheBuildSays` skips its Maven case on Windows.

## Tests that failed once under load: what is still open (2026-12-28)

These failed in parallel on 2026-12-29 and passed in the unchanged rerun. Their causes are still open.

- `KotlinCutoverTests` (older model actions, another route), `LinkedKotlinServerTests.OneBuildIsGivenOnlyWhileItStands` and `WorkspacePublicationTests.TwoWritesThatEndBackwardsLeaveTheNewer` saw an unexpected publication or cancellation state.
- `LinkedBuildTests.ABuildStopsWithTheTrustOfItsFolder` disagreed with the observed order of events. `ProjectHostTests.ACrashMidRequestFailsItWithTheHostsLastWords` missed the host's last output.
- `CompletionDocumentationTests.AnotherSuggestionThatReadsAlikeHasItsOwnCard` failed once in a five-part run of 65 classes (waited 75 s for the first's card), and passed when its class was run again.
- `LinkedListTests.AnEntryThatChangedIsAnotherLink`, `LinkedWindowTests.NoClosedFileOfAnUnavailableBuildIsAskedAbout` and the standalone SIGTERM check in `McpPhase5Tests` each failed once.
- `SelfUpdateTests.RateLimitRefusalIsRememberedAcrossRestartAndManualCheckSaysWhenToTryAgain` (0 where it expects 1) and `LinkedBuildsStateTests.ALinkThatDoesNotReadAndOneWhoseFolderIsGoneAreThere`
  (the link taken away was still listed) each failed once in a 34-minute affected run, and passed when their classes were run again.
- `KotlinVariantImportTests.TheConfigurationCacheAndParallelProjectsChangeNothing` (`kotlin-multiplatform`) found the root project with "task :rootPackageJson: its configuration failed
  (TaskCreationException)" in a 43-minute affected run and in one of two reruns with two other classes; alone, and on `main`, it passed. `SelfUpdateTests`' rate limit test above failed again in that long run, and
  `GitCompletenessTests.GetFromBranchTakesTheBranchsVersionOnceAgreed` missed the file it had sent to the Trash; both passed when run again.
- `KotlinCutoverTests.ProblemsThatWaitAreDroppedWithWhatTheyAreOf` (held, nothing) waits in vain for the problems it held. It failed in two worktrees that day, and once more in a rerun of eight classes.
- `LinkedBuildTests.NothingComesOfAnImportWhoseLinkOrFolderIsGone` (Maven, evaluating) saw the build write twice after its end, `JvmProfilingIntegrationTests.ATestIsRecordedInItsOneForkWhateverTheBuildSays`
  (`maven-layouts`) could not confirm the process as the JVM it started, and `ContextFindTests.TipsAtTheWindowsFootOpenClearOfWhatTheyName` had its tip placed another way.
- In the full run after four features were merged, these failed once and passed in the unchanged rerun: `JvmDebugSteppingTests.DetachLeavesTheAttachedJvmRunning` (`VMDisconnectedException` from setBreakpoints),
  `LightBulbTests.NothingWaitsOrAsksOnceTheWindowHasClosed` and `LightBulbTests.LitForAFixOfALinesProblemUnlitForRefactoringsAloneNoneForNothingAndNothingAskedTwice` (one after the other, with the light bulb's
  background work left over), and `ProjectHostTests.OneHostNamesItselfAnswersInPartsSurvivesAnErrorAndACancelAndOutlastsSilence` (the host silent for its 1 s limit). `LinkedBuildTests.NothingComesOfAnImportWhoseLinkOrFolderIsGone`
  (Maven, evaluating), `WorkspacePublicationTests.TwoWritesThatEndBackwardsLeaveTheNewer` and the standalone SIGTERM check in `McpPhase5Tests` failed again there.
- In the full run after the four ports of 2026-12-29 were merged, `JvmDebugSteppingTests.DetachLeavesTheAttachedJvmRunning` (attach: connection refused), `KotlinCutoverTests` (older model, agent's action; queued,
  nothing) and `WorkspacePublicationTests.TwoWritesThatEndBackwardsLeaveTheNewer` failed again, and passed in the unchanged rerun. `SshTunnelTests.OneWhoStopsWaitingLeavesTheOtherItsTunnel` failed there and in the next
  one, and is mended: a cancel that the socket tells as its own error is a cancel.
- In the full run after the second group of ports of 2026-12-30, `LinkedBuildTests.ACancelOfOneBuildStopsNoOther` (not waiting; the build wrote once after it was to have stopped),
  `CompletionDocumentationTests.TheCardFollowsTheChoiceBesideTheListAndGoesWithIt` (the card passed was still open) and `JvmDebugSteppingTests.DetachLeavesTheAttachedJvmRunning` (`VMDisconnectedException` from
  setBreakpoints, again) each failed once and passed in the unchanged rerun.
- In the full run after that was merged with coverage and the agent permissions (2026-12-30, Linux), `FolderGoneTests.AFolderDeletedOrMovedIsLeftForTheWelcomeScreenThatSaysSo` (moved) waited 75 s for the window to
  leave the folder, cause open, and `McpConsentTests.MissedSettingsNotificationStillRevokesAccessOnAgentCallAndWindowActivation` counted two agents for one: it connects the second without waiting for the one shut
  out to be gone. `WorkspacePublicationTests.TwoWritesThatEndBackwardsLeaveTheNewer` and `CompletionDocumentationTests.AnotherSuggestionThatReadsAlikeHasItsOwnCard` failed again. All passed in the unchanged rerun.
- In the full run after the kept work and DB Deck's shared connections were merged (2026-12-30, Linux, with another project's emulator and builds running), `LinkedWorkspaceTests.NothingOfALinkComesAfterItsEnd`
  (trust, at the merge) looked once for the untrusted state after the watchers were gone and did not have it yet, and `RepeatedWorkTests.WhatAChangeCosts` (files of both, with a link) counted one step three
  times where two are allowed. `JvmDebugSteppingTests.DetachLeavesTheAttachedJvmRunning` (attach: connection refused),
  `LinkedBuildsStateTests.ALinkThatDoesNotReadAndOneWhoseFolderIsGoneAreThere`, `CompletionDocumentationTests.TheCardFollowsTheChoiceBesideTheListAndGoesWithIt` and the standalone SIGTERM check in
  `McpPhase5Tests` failed again. All passed in the unchanged rerun.
- In the full run after the save and DB Deck stop changes (2026-12-30, Linux), `AccessibilityBusTests.OrcaIsToldOnceAndHowSoonWhatAWindowTellsAPerson` (nothing was heard),
  `CsvViewerTests.SortFilterSearchCopyAndTruncationBannerWorkWithoutModifyingFile` (75 s for a cleared filter) and `ProjectTrustTests.TrustIsTakenBackWithinALockThatTheLinksLogWaitsFor` (not evaluating) failed.
  `LightBulbTests.LitForAFixOfALinesProblemUnlitForRefactoringsAloneNoneForNothingAndNothingAskedTwice`, `LinkedListTests.AnEntryThatChangedIsAnotherLink`,
  `WorkspacePublicationTests.TwoWritesThatEndBackwardsLeaveTheNewer` and the standalone SIGTERM check in `McpPhase5Tests` failed again. All passed in the unchanged rerun.
- In the affected runs of the line counts, gone branches and Mermaid work (2026-12-30), `ConcurrentRunsTests.ACopyRunsBesideTheFirstWithAConsoleInputAndStopOfItsOwn` (the process asked for was not running) and
  `HttpClientWindowTests.AnAgentSendsNothing` ("Import of shop failed" shown in place of what it waits for) each failed once and passed in the rerun. `JvmDebugSteppingTests.DetachLeavesTheAttachedJvmRunning`
  (attach: connection refused), `LightBulbTests.LitForAFixOfALinesProblemUnlitForRefactoringsAloneNoneForNothingAndNothingAskedTwice`, `KotlinCutoverTests` (older model, agent's rename) and the standalone SIGTERM
  check in `McpPhase5Tests` failed again there, and passed in the rerun.
- In the full run after Cubicle's framed panels (2026-12-30, Linux), `DatabaseWindowTests.NothingRunsWhileTheCommitDropDownSaysOtherwise` ("Sequence contains no matching element") failed for the first
  time. `LinkedBuildTests.ACancelOfOneBuildStopsNoOther` (not waiting), `SelfUpdateTests.RateLimitRefusalIsRememberedAcrossRestartAndManualCheckSaysWhenToTryAgain`, the standalone SIGTERM check in
  `McpPhase5Tests` (exit code 143) and both `CompletionDocumentationTests` named above failed again. All passed in the unchanged rerun.
- In the full run after Run Tests with Coverage was merged (2026-12-30, Windows), `LinkedBuildTests.WithNoLinkACancelledImportHoldsNothingUp` (not closed) got "Gradle build daemon disappeared unexpectedly"
  and `CompletionDocumentationTests.AnAnswerForTheTextBeforeALetterWasTypedIsNotShown` waited 75 s for the card in vain. Both passed in the unchanged rerun.
- In the full run after the agent permissions were put on that (2026-12-30, Windows), `ProfilerLiveUiTests.TheGuttersProfileIsRecordedRerunAndStoppedFromTheWindow` got no recording from the program it
  profiled again and stopped at once (`second.Ended` was null). It passed in the unchanged rerun.

The others recorded here were mended on 2026-12-28, in the product or in the test. `test.py --parallel` also gives every wait 2.5 times as long. Three causes are not certain:

- `EditorHostTests.PasteShortcutUsesWindowClipboard`: `The calling thread cannot access this object because a different thread owns it`, from `HeadlessUnitTestSession.EnsureIsolatedApplication`
  of Avalonia's own test runner, in 1 ms and before the test's code. Where it is a process's first window test, the cause is mended: a test with no window posted through `UiThread` before any window
  had owned it, which made that test's thread the UI thread (`BackgroundWorkOfTests` holds it). Code that asks for `Dispatcher.UIThread` itself off the UI thread (`IdeErrors.Report`, `ProjectSession.OnUi`)
  can still do so between two window tests: if the message comes back, send those through `UiThread`.
- `LinkedWindowTests.ABuildFileIsLookedAtAgainJustBeforeItIsWritten(retargeted)` failed once in a full run, and what it said was not kept. It moves a folder that the window has open, which Windows
  refuses while a file in it is being read: look for that first if it returns.
- `LinkedJavaServerTests.NoCompileStartsOfALinkThatWent(unlinked)` failed once in a full run: the opened folder's own build was not compiled either. 250 repeats under load passed, and so did the
  unlinking put before that compile. The test now checks the errors reported first: if it fails again, its message says why.

## A test that fails in a folder with "passenger" in its path (2026-12-24)

`AgentConnectTests.TheAgentsFoundAreOfferedOnceAndDontAskAgainIsForGood` looks for the word in all the dialog says, and the dialog shows the path of
the program it would write, so it fails in a worktree named after a Passenger port. The same commit passes elsewhere. The path should be left out of what
it looks through.

## Trust taken back in a folder without linked builds: the import's build tool may go on (2026-12-24)

`ProjectHosts.EndServingAsync` kills the project host's own process (`JvmProjectHost.End`), so what it had started is nobody's any more: Maven's `mvnw.cmd` was seen alive 15 seconds
later, and Gradle's daemon goes on with the script it is in. No answer of it is taken, but the folder's code runs on after its trust was taken back. A host that serves linked builds
cancels what it runs first, waits until the build tool has stopped (15 seconds at most) and then ends, with every process it started where that was not enough (`JvmProjectHost.StopAsync`).

**To do:** the same without links. It was left as it was because linked builds were to change nothing in a folder that has none;
have `EndServingAsync` always stop, and test it with `LinkedBuildTests.ABuildStopsWithTheTrustOfItsFolder` without the link.

Three more of the same kind stay as they were without links, and are mended with them: a close ends the host while Gradle's script runs on for up to ten seconds; an evaluation whose shared host
crashed, or was ended for its memory, fails though another window's build brought that about; and a host that reads nothing while a long request is written to it is never found to have hung, as
`JvmProjectHost.WatchAsync` waits to write its ping behind that request.

Two limits with links: a window hears that another one linked, unlinked or reordered builds only as it next opens or imports the folder or a link of it (nothing watches the list), and a secret a build
tool prints is found by its name, by its shape or in an address (`Secrets.Withheld`, the host's `Redaction`): one in plain words is told as it is, and one with `,`, `;` or `&` in it from there on.
Without links only what surely is a secret is withheld (`Secrets.WithoutSure`), so that every other word stays: `password: letters` is told there, as it was.

Limits of an agent's tools with links: `project_structure` edits a linked build only by an action that names one of its modules; what is named while a link is still being imported
is refused with that said, and not waited for, unless no build in the folder has a model yet. Rename from the editor goes by the opened folder's own model for the Java and Kotlin sides of a name, where an
agent's goes by the model of the file's build.

Limits of edits with links: a JDK that is added or downloaded in Project Structure has only the build it was opened on read again, not another that lacked it; and a module whose folder lies
outside its linked build's folder (`projectDir = ../shared`) is run but its build file is not edited. Without links `library_add` writes over a build file that another program changed while its tab was open, as it did
before; with links it refuses.

Limits of links that are left: two linked projects that share a build (both include `../common`) are not supported, the later one stays in conflict (plan, "Shared builds"). A JDK chosen in the
banner for missing JDKs has only the build it names read again: another that lacks the same one is named next, though the table has a JDK for it by then. Refresh Problems passes over a linked build that has no
model yet. With nothing linked, a cancelled import leaves the model counted as older until one succeeds: Run says that the last import failed, and edits of several files wait. Refresh Problems asks the Kotlin server about 200 closed files at most, of all builds together.
A folder the person said not to trust, in one they trust, is held to that only where it is linked (`HoldDeclinedLinksAsync`): opened by itself after a restart it is trusted with the one around it, as before there were links.

The opened folder's own build, with links or without, still goes by the trust there is: taken back on one thread and given again on another before `WorkspaceTrust.Changed` is heard, its loss is seen by
nobody, and an import under way is accepted. A link's session follows its folders with `WorkspaceTrust.Watch`; give the opened folder's one too, and have `EditorWindow.FollowTrustChangedAsync` ask it.

Work of the opened folder's own build keeps faults it had before there were links, mended for linked builds alone: a build tool held before its start runs by a wrapper that leads to another file by then, and
with the JDK of the model before (`JvmBuildAdapter.CheckCommand`); with nothing linked Rerun ends what runs and then starts whatever is selected by then, and a close does not wait for a command or a question for
Gradle tasks to end; a previewer goes on where the folder's trust was taken back and given again at once; and a heap dump that does not stop as the folder closes is not told of. **To do:** the same for both.

The language servers of a folder with nothing linked keep three such faults: the Java server may start with the project's own Lombok though the folder's trust was taken back while its extension was made ready
(`JvmLanguageClient.StartAsync`); two windows of one project share the folder of its other languages' classes, with links or without, where the newer compile deletes the other window's (`LanguageClassBridge`); and a
cancelled model leaves its `.tmp` file for the next to write over. **To do:** the trust looked at just before the start, and a lease on the folder as the classes of links have it (`BuildClasses.Open`).

## Files kept through `KeptFiles`: limits (2026-12-30)

`jdks.json`, `project-jdks.json`, `.wayfarer/project.json` and the launch files are never written over where they do not read: the next change sets one aside as `.bad` and a notice says so. What is left:

- Where two windows change the same property of one launch configuration, the later save wins; two saves of `project.json` or a table are merged by what each changed.
- A launch file has no `schema`, so what a newer Wayfarer puts there is kept word for word but not recognised as newer.
- Deleting a launch configuration deletes its file as it is then, also where another window saved it meanwhile.

## A module kept from the last import may be missing after a restart (2026-12-26)

A module whose build script is wrong keeps its last good model. It is left out of the saved model when, in the same import, an included build of the same name moved to another folder and the module uses
that build, has a file in its old folder, or uses a module that does (`WorkspaceModelCache.Misplaced`). The folder opened again shows the module as failed, and its code has no model, until the script is
right. Every other kept module is saved. **To do:** nothing unless it is met: the saved form names a build by its path, so keeping these needs a new form.
`ProjectionRebuildTests.AModuleKeptWhileAnotherBuildMovesIsSaved` pins both.

## Names and source sets: three small limits (2026-12-26)

- **A Maven execution called `main` reads as the module's own main set** where a set is shown by its name: file hints, "in 2 source sets alike", Project Structure. What runs goes by the key.
- **A renamed module in Java's import problems.** `JvmLanguageClient.NameOf` takes the name from the newest model. Until the Java server has taken that model, a problem of a module that was just renamed may carry
  the wrong name. Found by reading.
- **Two source sets named `main`, neither with the key `main`.** `JvmTarget.SetOf` cannot tell which is meant, so the module taken as a whole has no classpath: name the source set in the launch
  configuration. No fixture has such a build.

## Signposts: a test's time limit, and a row in the wrong place (2026-12-26)

- `ShowUsagesAndSignpostsTests.MavenFixtureSignpostCountsAreBoundedAndFastOnceTheServerIsReady` can miss its 500 ms limit beside other test processes: 494 to 1,064 ms there, 220 ms alone. In the run of 494 ms, 334 ms
  were the Java server's answer to `references`. Run it alone before a miss counts.
- The same test once found a row above `main(String[])` and none above `Main`: twice of two at 525ac1df, after another test with real servers in the same process. It was not seen again in four forced pairs or
  under load, and its cause is unknown. A window could show the wrong row too, until the next edit. An outline of the text before the edit would give exactly this. **To do:** when it is seen next, log each `documentSymbol` answer with the
  document's version.
- An outline that the navigation bar asks for and that does not come in time is reported as an error of the IDE (`OutlineAsync` in `EditorWindow.Breadcrumbs.cs` does not catch `TimeoutException`), as it was before
  phase 16. **To do:** treat it as its other failures: the path keeps the file's own parts, and the next edit asks again.

## Compose previewer: its tests build on Linux x64 alone (2026-12-21)

`python3 tools/build-jvm-host.py --test` fails on Windows at `:compose-previewer:compileTestJava`, and so it did at `0577b18e`. The tests
take Compose's and Skiko's natives of the system they run on (`composePlatform`), and `jvm/compose-previewer/gradle.lockfile` locks
the ones for `linux-x64`. With those left out of the lock (`dependencyLocking.ignoredDependencies`), Gradle still refuses the
Windows ones: `gradle/verification-metadata.xml` has no checksums of them. Both are to be settled together, with checksums for each
system taken from a trusted source. Until then run the others with `-x :compose-previewer:compileTestJava -x :compose-previewer:test`.

## Java server: one that stops reading keeps its senders waiting (2026-12-23)

`ProcessLanguageTransport.SendAsync` finishes a message it has begun whatever the caller's token says, as a message cut short
would leave the next one read as the rest of it. So a server that lives and reads nothing more keeps whoever sends it something
waiting without limit: a request's own limit counts from when it was sent. `DisposeAsync` too, whose `shutdown` is sent before
the process is killed. It was so before the Kotlin server had Wayfarer's model. The Kotlin server's client stops such a server after a minute (`JvmLanguageClient.LongestSend`);
Java's was left as it is, as JDT LS may read nothing for a while as it makes its projects, and nobody measured for how long.
It needs that measurement, and then the same limit.

## Find Action's keys while a program's console has the keys (2026-12-25)

A program's start gives its console the keys, and they stay there when it ends. The console then takes Ctrl+Shift+A as the terminal does, so Find Action does not open until the
editor, or another place, has the keys. `EditorWindow.TerminalTakes` lets through only actions marked `FromTerminal`, and Find Action is not one. It was so before linked builds.

## Kotlin server: indexes left by older versions (2026-12-28)

kotlin-lsp's index of a project is now kept in the project's own state and cleared once unused (`KotlinServerIndexes`). Two things stay:

- Indexes from before are still in `%LOCALAPPDATA%\JetBrains\IntelliJServer\workspaces` (`~/.cache/JetBrains/IntelliJServer/workspaces` on
  Linux): 485 GB in 1,382 folders on one machine, most of them probably from test runs. Other editors' kotlin-lsp keeps its own there too, so Wayfarer does not
  delete them. With no Kotlin server running they can be deleted by hand.
- Within one index the server makes a folder for each version of its format (`rocks/v678`). Whether it removes the older ones was not looked at.

## DB Deck: what the port left out (2026-12-24)

DB Deck came from Passenger `32c967849` (see [the ledger](passenger-triage.md)).

- **H2, HSQLDB, Derby, Oracle and DB2** have no driver here, so a URL naming one lists no connection. They would need a JVM
  helper that speaks JDBC, or Oracle's and IBM's .NET drivers.
- **Connections found** are those of `application*.properties|yml|yaml` and `bootstrap*`. Not read: `persistence.xml`,
  Flyway's and Liquibase's own configuration, `.env`, Gradle's and Maven's properties, a run configuration's environment, and
  a compose file's services. YAML is read a line at a time: flow mappings (`{url: …}`), anchors and lists are passed over.
- **DuckDB's engine ships in the app**, 37 MB on Windows x64 to 117 MB on macOS before compression. Passenger downloads it on
  first use, which needs an asset of the engine for each system in the release.
- **SQL keywords' case** in Reformat Code is upper; Passenger has a setting for it.
- **Servers are tested only by hand.** The tests run SQLite, a stand-in Netezza and a stand-in PostgreSQL connection.
  `DatabaseServerTests` runs against a real PostgreSQL server and SSH servers where variables name them
  ([how](development.md#database-servers)), else is skipped. Passenger's own suite for the other servers
  (`DatabaseServersTests`) and its cloud sign-in stand-ins were not brought over.
- **Compare Schemas on PostgreSQL** says in a comment, and does not script, what it can't make: types and domains, materialized
  views, rules, row security, partitioning, inheritance, aggregates, collations and a computed or serial column changed in place.
- **An SSH server that asks more than a password** (a one-time code) can't be signed in to: nothing is sent and the message says what it asked.
- **SQLite's parameters whose names end in brackets** (`$x(…)`, `@x(…)`, `:x(…)`, `#x(…)`) are read whole, but none is asked a
  value for, and a table's SQL condition, an agent's query or a read-only connection's console holding one is refused.
- **The explorer opens one connection at a time.** While one is slow to answer (a silent SSH server takes 30 seconds), opening another is refused until it ends or Stop is pressed. Consoles and tables already open keep working.
- **A table's Edit menu:** Copy, Undo and Redo work by their keys in a table; the Edit menu's items still act on the editor.
- **A console's database** can be chosen on PostgreSQL, MySQL and SQL Server. Redshift, Netezza, ClickHouse and Snowflake show
  no drop-down: a console there runs in the database its connection opens, or where a `USE` takes it.
- **A `USE` with automatic commits** holds for the statements run with it only, as each run opens a connection of its own. The
  results, history and output say which database each statement ran in.
- **A table's SQL condition** is one expression that only reads. A comment at its end is refused, and a function that may
  write (PostgreSQL's `nextval`, `NEXT VALUE FOR`) is too. It is not kept once the tab closes.
- **Go to Declaration in SQL** follows tables, views and routines, not columns, aliases or a routine's own variables. A name
  in another database opens where the engine has a `USE`; on PostgreSQL and SQLite it is refused, saying why. A definition
  opened again as a plain file (Reopen Closed Tab) is no longer tied to its connection.
- **The console's database** is tested against a stand-in server (`PostgresStandIn`), not MySQL or SQL Server.
- **Shared connections** (`.wayfarer/databases.json`) hold only options known to say where a connection goes, so a MongoDB
  URI's or a Redis configuration's option outside that list refuses the share, and any other option stays the person's own. A
  database file or certificate is shared only from inside the project.
- **A shared connection belongs to the file**, so it goes with a branch that lacks it. What the person has of it (secrets, SSH
  key, trusted host keys, cloud sign-in) stays and is there again as it comes back, with nothing to clear it but Remove.
- **A shared certificate is trusted by its path**, not its content: one changed by a pull asks nothing again.
- **The shared file's own secrets are not looked for.** An entry somebody wrote a password into is left out and said; the
  password is in the file, and its history, until they take it out.

## Containers window: what the port left out (2026-12-24)

- **Not every engine is checked.** The tests use a stand-in `docker` (`Rig/StandInDocker.cs`). On 2026-12-28 the window's
  listing, Compose, logs, stats, files, details, shell and actions were run by hand against Docker Engine 29.10.2 in WSL, and
  all but Compose, pause and shell against WSL Containers' `wslc`. Docker Desktop, Podman, pulling an image and confirming a
  prune have not been tried.
- **Dev Containers.** Opening a folder inside the container its `devcontainer.json` describes is only a proposal upstream
  (issue 589), so there was nothing to port. It needs the JDK, Gradle or Maven, the language servers, the debugger and the
  terminal to run in the container, with paths mapped both ways. `Shell/Containers/ContainerEngine.cs` would be its base.
- **Running and debugging in containers.** Upstream's is .NET's. A JVM version could publish a JDWP port and attach.
- **Compose files:** no quick fixes, and no hints of what a `${VAR}` or an override file comes to.
- **Docker Scout** checks an image from its Details. A Dockerfile's `FROM` lines are not marked with what it finds.

## HTTP client: what the port left out (2026-12-29)

Ported from Passenger's unreleased `origin/1.0.0` at `72381699e`.

- **Finding requests:** no list of the folder's requests, and no routes. Reading Spring, Quarkus or Micronaut routes from
  Java and Kotlin sources would be new work, since upstream's discovery rests on Roslyn. Requests are not made from an
  OpenAPI document either: upstream's generator rests on its routes and reads JSON only.
- **Agents** cannot send a request, show its secrets or save a body. Upstream has a tool that sends, asking the person per
  host; that is later work.
- **File syntax not read:** `# @expect` criteria and response handler scripts (`> {% … %}`, passed over), and `<@ file`
  (refused: a body's file goes as it is).
- **Sending:** one request at a time in a window; only from a file under the open folder, so not from a linked build
  elsewhere. A body's file is read from the disk, not from an unsaved editor. No cookies are kept, and HTTP/2 cannot be
  asked for. The limits are 16 MiB sent, 16 MiB read and 256 K characters shown.
- **Kept in memory alone:** requests sent, their answers, the chosen environment, trusted certificates and allowed
  environment variables all go as the folder closes.
- Nothing warns when `http-client.private.env.json` is not ignored by Git.

## SQL, web files and Dockerfiles: what colouring them left out (2026-12-17)

HTML, CSS, SCSS, Less, JavaScript, TypeScript and Dockerfiles are coloured and commented, and nothing more, but for the
container engine's checks of Dockerfiles. SQL is also completed, marked and laid out, by DB Deck.

- **No folds.** No server reads them, and `FoldScan.Xml` does not fit HTML (void elements, `<script>` and `<style>` bodies).
  HTML would want a tag scan like upstream's; CSS, JS and TS a brace scan that skips strings, comments, regexps and templates.
- **No language servers:** completion, navigation and errors need the web languages' servers (and Node), and Wayfarer is for
  the JVM.
- **No HTML editing help.** Enter's indentation and tag closing are XML's alone (`MarkupOf`); HTML would need its own kind,
  with void elements and names compared ignoring case.
- **No rainbow braces** (`Grammar.CodeBrackets`) in them: their depth is carried line to line, so one bracket left open in a
  large bundled script would have every line after it read again on each key.
- **SCSS's SassDoc** (`source.sassdoc`) is not carried, as upstream does not carry it: `///` comments are coloured as comments.
- **Typing in large and minified scripts.** Measured headless in a Debug build, a key and its frame, median: 12–13 ms on a
  7.3 MB one-line script before (plain text), 19–22 ms after, as each pass copies the line and reads it twice within
  `LongLineTime` only to run out of time; on a 9 MB, 201k-line script, 16–18 ms before and 25–57 ms after while a `(` typed
  has the rest of the file read again off the UI thread (about 3 s). Both are upstream's bounds. Keeping the long line's
  buffer between passes, or not reading the state a last line ends in, would cut the first.

## Passenger changes through d97d75a0f (2026-12-11)

The .NET profiler, Aspire, MAUI Hot Reload, mobile simulators, C# class diagrams and expanded C# hover
documentation depend on Passenger's .NET tooling or Roslyn. They stay outside the JVM port.

## Problems groups and worktrees across windows: what was left out (2026-12-15)

- **Problems by module.** Problems groups by file (Passenger c18f4e38e's chevrons, keys, Expand All, Collapse All and
  filter). Upstream's project level above the files is left out, as are its C#, Godot and Bindings tabs.
- **A worktree's window brought forward on Windows.** Choosing a worktree another window has open, or naming it with
  `--worktree`, asks that window's process to come forward (`OpenWorktrees.AskForwardAsync`). Windows may only flash its
  taskbar button, as it keeps a program from taking the front by itself; the asking process could hand its right over
  (`AllowSetForegroundWindow`). Not tried on Windows or macOS.

## Passenger post-v0.5.3 port: what was left out (2026-12-11)

**Status:** left out of the 72f86ac48 port, each for the reason given; the rest of v0.5.3..72f86ac48's shell
improvements are ported (FindMarks routing, Open Worktree… Delete and worktree watching, ActionButtons.Follow,
usages by line, server folding ranges, cards following their size, and the uiux054 sweeps' applicable items).

- **Declaration-excluded usage counts.** Done with Item 6 (2026-12-12): upstream counts a symbol's usages without
  its declaration (`Usage.Uses`), alike in the signpost, Show Usages and the Find window, and Wayfarer now does the
  same there. References are asked for with `includeDeclaration: false`, and any place still given for the
  declaration itself (where a server returns it anyway) is removed against what the server says its definition is
  (`JvmNavigation.ExcludeDeclaration`), so Show Usages, Find Usages and the signposts' counts agree. Highlight
  Usages in File still lights the declaration itself, as a write, where it stands in the file.
- **Table files.** Upstream's GridPlace, TableSort.AsAsked and Collation.ShownNumbered table sorting serve its
  CSV/workbook/.resx table viewer and DB Deck. Wayfarer has its own DB Deck and a read-only CSV table, but no
  workbook or .resx table.
- **Passenger's own templates in the language in force** (TemplateWords) and the template lists' row height:
  Wayfarer's New Item and New Project make JVM files and projects of their own, with no template list to name.
- **--click-name by action id.** Upstream's launch options take an action's dotted id; Wayfarer has no such launch
  option (its screenshots go through the MCP app tools).
- **Empty consoles' caret line** (CodeEditor.MarksCaretLine): Wayfarer's Build window is a list and its Run/Debug
  consoles are terminals, so no editor stands empty under words for the bar to draw across; the vendored property
  is there for a console editor to take.
- **Extract Style's check list as one Tab stop**: Wayfarer has no such dialog. Extract Interface's list is one stop
  (`CheckRows.List`).

## Java refactorings with a dialog: what they leave out

**Status:** Change Signature, Move, Safe Delete, Extract Interface, Pull Members Up and Push Members Down ship. They run
JDT's own processors in Wayfarer's extension (`src/WayfarerWanderer.Jvm/Jdtls/Refactorings.java`), not JDT LS's
`java/move` and `java/getRefactorEdit`, which leave out the conflicts JDT found. A change that adds a compile error is refused.

- **Java files only.** kotlin-lsp has no such requests. Places in Kotlin, FXML, `.form`, service, build and resource files
  that say a changed name are listed, and have to be ticked as looked at; Wayfarer changes none of them.
- **Move** goes to packages that exist already in the same source folder, and to classes of the same source set. Instance
  fields do not move. A class with a `.form` beside it, and a package with Kotlin, `.form` or `.fxml` files in it, are refused.
- **Push Members Down** goes to every direct subclass, as JDT does it: there is no choice among them.
- **Pull Members Up** makes no stubs in other subclasses: where one would need the method, the change is refused.
- **Safe Delete** does not take local variables, parameters (Change Signature removes those) or record components.
- **Change Signature** does not edit exceptions, annotations or varargs beyond what the type field says, keeps no delegate
  under the old signature, and does not work on record constructors, enum constructors or annotation members.
- **Extract Interface** puts the interface in the class's package, in a file of its own.
- **At most 2,000 files that use the code** are compiled with a change to see that they stay right; with more it is refused.
  A package or class reached through a symbolic link is not moved or deleted.
- **Not in the agents' `refactor` tool.** The six are the person's, through their dialogs.

## Git in a folder not trusted: its limits (2026-12-30)

- A rebase, Continue Rebase, Skip Commit, Remove Worktree and an abort that would put back changes set aside wait for the
  folder's trust. So does all of Git where the repository's own settings include another file or cannot be answered for.
- A cloned repository asks for trust as any folder does. A new project, made by Wayfarer in an empty folder, does not.
- The rule against paths on another machine reads the text of git's own files. A disk of another machine that the system
  mounts at an ordinary path (not `/net` or another automount root) is taken for this machine's.

## Line counts and branches gone from the remote: their limits (2026-12-30)

- **The Commit window counts what a commit takes**: a file staged in part as Git's index holds it, one held back in part by
  the changes that go in, and a group by the files ticked in it, so Held Back has no total of its own.
- **What is not counted.** A binary file, a link, one over 16 MB, one that `.gitattributes` gives no diff or stores through
  a filter (LFS), a submodule and a folder. One asking compares at most 512 million characters, and starts a git of its own
  for at most 100 files stored in another encoding or with `$Id$`; the files past either say nothing.
- **A count is of the text as a diff shows it**, so a file whose line ends alone changed says +0 −0, where
  `git diff --numstat` counts every line.
- **Gone is as last fetched**, and known only where that fetch pruned (`fetch.prune`, or Fetch here). While git warns of any
  ref that it cannot read, no branch is called gone.
- **A deleted branch comes back only while git keeps its commits**, and the command goes as the folder closes. Its reflog
  does not come back.

## Git's safer questions: what was left out (2026-12-29)

- **Undo of a Rollback keeps what it took in memory** (`Shell/Vcs/KeptRollback.cs`): 32 MB of files a rollback, 96 MB in
  all, gone as the folder or the window closes. Over that, and for a submodule's checkout, the question says it cannot be
  undone. Undo is whole or not at all: one file changed since refuses it for every file.
- **Abort Merge does not mention Local History.** Upstream has it read the files first (`LookBeforeAsync`) and says whether
  it holds each; Wayfarer's Local History has no such look, so the question says that this cannot be undone.
- **Staging has no Undo here**, so upstream's refusal to stage where the index does not read (`IndexChangedAsync`) has
  nothing to guard; `VcsController.IndexEntriesAsync` throws where git could not say, for when it comes.

## Cross-file Undo: upstream CommandHistory's remaining fidelity

**Status:** left out of the v0.5.3 port (2026-12-11); Wayfarer's `Shell/Editors/CommandHistory` records Replace in
Files, renames and Explorer moves at their call sites and puts them back whole, asking first.

- **Ordered writes of closed files.** Upstream (`CommandHistory.InTurnAsync`) runs every write of a file not open —
  a command's, Replace in Files', Undo's — in one order off the window's thread, so a write never lands over a newer
  one asked for since. Wayfarer's writes go as they come.
- **Folders let go while a move is put.** Upstream lets go of what builds in or watches inside the folders an Undo
  moves (its `LetGo`), done once they may move. Wayfarer moves them as they stand.
- **The command that is a file's next step.** Where a file's own newer steps stand between its editor's Undo and the
  latest command, upstream reaches the command whose change is that file's next undo step (`ToUndo`, by step
  identity) unasked, as a form's design takes its own. Wayfarer's reaching stops at the latest command: Undo there
  is the file's own until its steps run out.
- **Next/Previous Occurrence on a long line.** Upstream says a match far along a line cut the same way in the status
  bar; Wayfarer's find bar says the count, and the editor shows the match.

## Helper memory and runtime hygiene: what Item 8 left out

**Status:** left out of Item 8 of the v0.5.2 port (2026-12-11).

- **global.json at 11.0.101.** Upstream pins SDK 11.0.101 (runtime 11.0.1, its security fixes). This machine has SDK
  11.0.100 alone, and `rollForward: latestFeature` never goes below the version named, so the pin stays at 11.0.100 until
  11.0.101 is installed here. The release workflow already installs 11.0.101 beside it, which the roll-forward picks, so
  published builds carry runtime 11.0.1. Once it is installed: set `global.json` to 11.0.101 and drop the extra line.
- **The Kotlin language server's temporary folder.** JDT LS, the JVM project host and the previewers run with
  `-Djava.io.tmpdir` in this Wayfarer's helper folder (`HelperFolders`), which the next Wayfarer removes when this one is
  gone. kotlin-lsp starts through its own launcher script, which takes no JVM option Wayfarer could add without its
  environment (`JAVA_OPTS`), and an environment variable would reach the Gradle daemons it starts, which outlive it; it
  keeps the system's temporary folder.
- **The JVM's own sockets and pipes.** HotSpot puts its attach socket (`.java_pidN`) and `hsperfdata_USER` in `/tmp` on
  Linux and the user's temporary folder on macOS whatever `java.io.tmpdir` says, and cleans `hsperfdata` up itself at the
  next JVM's start; upstream's `HelperTemporary` is for .NET runtimes' diagnostic sockets, and Wayfarer starts no .NET
  helper (its `--mcp` sockets are swept by `McpHost` already).
- **A setting for the bound.** The bound is half the machine (`HelperMemory.Bound`), or `WAYFARER_HELPER_MEMORY_MB`;
  Settings has no row for it, as upstream has none.

## Previews, Explorer and updates: what Item 7 left out

**Status:** left out of Item 7 of the v0.5.2 port (2026-12-11).

- **The web view on Windows and macOS.** The HTML preview's web view (WebView2, WKWebView) and its server have only been
  run on Linux with WebKitGTK 4.1 (2026-12-29). The macOS bundle allows local HTTP for it (`NSAllowsLocalNetworking`,
  `tools/package-release.py`), untried on a Mac. WPE WebKit, taken where WebKitGTK is missing, is untried too.
- **What the web view covers.** It is a native window over Wayfarer's own drawing, so a card or list of the editor's that
  reaches over the preview (completion, Quick Documentation) is covered by the page there.
- **WebKitGTK's sharing with the graphics card.** Avalonia's web view on X11 shows WebKitGTK's frames with red and blue
  changed for each other when they come through the card (WebKitGTK 2.54.3, AMD), so `WebKitGtk.Prepare` has them come
  through memory (`WEBKIT_DMABUF_RENDERER_FORCE_SHM`, unless the person sets it), which costs a copy a frame. Try without
  it at the next WebView package.
- **A page's other files.** The page is given again as its own text changes. A stylesheet, script or picture it names,
  edited and saved, shows the next time the HTML file is typed in or shown.
- **What SVG previews refuse.** An SVG past `SvgGuard`'s, `SvgWeight`'s and `SvgPicture`'s bounds is not drawn, saying why:
  16 million characters, 250,000 elements with every copy drawn, 256 levels, 65,536 units a side, 10 seconds; and in a
  filter 100 parts (500 with each worked out again for every part that takes it, each counting as 25 elements), a blur,
  displacement or CSS filter length of 2,000, a morphology radius of 100, a matrix of 16 a side, 16 octaves, and a place
  of 65,536 units or 100 times the shape. One with a filter too slow to draw enlarged is zoomed to 1× or 4× at the most.
  Pictures come from the open folder alone, and no `@import`, no font in the SVG's own text and no animation is taken.
  `SvgCss` writes the CSS again and keeps the properties it lists, so one new to Svg.Skia is to be added there; a rule
  nested in another is dropped. Svg.Skia cannot be told to stop, so one given up runs to its end on its own thread; two at
  a time are read, so two that never end leave every later SVG undrawn until a restart. Theme icons are still drawn by
  Wayfarer's own `SvgDrawing`, which is read at once on the window's thread and names no file.
- **What Mermaid diagrams refuse** (`Shell/Previews/MermaidDrawings.cs`). A block shows its code, saying why, past 50,000
  characters, 500 edges, 2,000 nodes, 32 levels, 500,000 characters measured, 5 seconds to lay out, or what an SVG may
  hold. One is drawn at a time. The library cannot be told to stop: a layout given up ends at the next word it measures,
  and with two still running no other begins. The version of `Meziantou.Framework.Mermaid` says which kinds of diagram are
  read. `click` links are not followed, and the picture is not zoomed or saved by itself.
- **A page's downloads.** Every download a page starts is cancelled: WebKitGTK tells its web context (run on 2.54.3), WPE
  WebKit its network session and WebView2 its `DownloadStarting`, both written from their headers and never run. WKWebView
  starts none unless its navigation delegate answers with one, which Avalonia's never does; read from its code, not run.
- **The HTML preview's server on macOS.** Its address is `localhost` while it listens on IPv4 alone (`PageServer`). A Mac
  that tries `::1` first should fall back to `127.0.0.1`, or the page does not load; untested.
- **What `.gitignore` leaves out may be two seconds old.** `ServedPage` keeps git's answer for that long, as a page asks
  for its files together, so a file newly ignored may be served until then.
- **A file changed for a link while it is served.** `PageAnswer.Opened` looks where a file leads once it is open. One
  changed for a link and back in that moment is served from where the link led; who can do that writes in the folder
  already.
- **Avalonia's message bridge.** A page's scripts can send text to Avalonia's web view (`invokeCSharpAction`), which raises
  an event Wayfarer listens to nowhere. Look again before anything does.
- **Concurrent designers.** Each window hosts one FXML designer, one form designer and one Compose preview. When two splits need the same designer, the active one takes priority and the other shows code. Markdown, SVG and HTML previews work independently in each split.
- **Compare with the clipboard.** Compare Files takes two files chosen together or one and a file picked, as upstream;
  IntelliJ's Compare with Clipboard has no action yet.
- **Add as Link on Windows.** A symbolic link needs Developer Mode or an administrator there; refused otherwise, saying
  why. A copy is the way round it.

## Navigation windows: what Item 6 left out

**Status:** left out of Item 6 of the v0.5.2 port (2026-12-10).

- **Inspect This and Method Hierarchy.** Upstream's value tracking rides on Roslyn's extension; JDT LS has no such
  request. Method Hierarchy (IntelliJ's Ctrl+Shift+H) needs the overriding methods up and down the type hierarchy, which
  the servers do not answer as one request.
- **A navigation bar list read from Structure's outlines.** The navigation bar still shows only Java, Kotlin and FXML
  outlines; Markdown, JSON and XML files have one in the Structure window alone (`FileOutlines`).
- **Recent Locations in the files' colours.** Its rows draw a place's lines in the code's font, the place's own line
  strong, not with a read-only editor and the file's highlighter as upstream's do.
## Avalonia: shaping with a disposed typeface kills the process

**Status:** avoided in the tests (since 2026-11-29, now `tests/WayfarerWanderer.Tests/Rig/TestsLeaveNothingBehind.cs`);
not reported to Avalonia yet.

On Avalonia 12.2.0 the test host died in about half of full runs with an access violation in HarfBuzz's
`hb_shape_full`, under `CodeEditor.PrepareFrame`. Avalonia's headless session gives each test its own `FontManager` and
disposes it, and so every `GlyphTypeface`, as the test ends. Up to 12.1.6 `GlyphTypeface.Dispose` let go of the Skia
typeface only. From 12.2.0 it also disposes its HarfBuzz font and face. HarfBuzzSharp then sets the handle to zero, so
`HarfBuzzTextShaper` passes a null font to `hb_shape_full`. Two things shaped with an earlier test's typefaces:

- An `EditorWindow` with a folder open: `CloseSession` cancels the close until the session has stopped. A test's
  `window.Close()` left it open, and its late close laid it out during a later test
  (`EditorWindowTests.BuildProjectAndBuildModuleCompileAnIntelliJProjectAndShowOutput`, caught by `WelcomeTests`).
- An editor frame asked for in a test's last moments. The session's teardown (`EnsureIsolatedApplication`) disposes
  the font manager before `Dispatcher.ResetForUnitTests` runs what is still queued.

The app never disposes its font manager while it runs, so it can't reach this.

To make it fail loudly instead of crashing, report to Avalonia that shaping with a disposed typeface should throw
`ObjectDisposedException`, and that the teardown should run the queue before it disposes the font manager. The test
attribute stays either way: a test's windows should end with it.

## New Project: Spring Boot generator wizard

**Status:** bundled Spring Boot starter is offered in New Project (`StarterFamily.All`, Java or Kotlin, Gradle or Maven).

To upgrade it from the bundled starter to IntelliJ's multi-step `start.spring.io` generator (screenshot reference:
IntelliJ › New Project › Generators › Spring Boot):

- Its own page in the dialog under a **Generators** heading, apart from the plain **New Project** families.
- Fields: Server URL (start.spring.io), Name, Location, Language (Java / Kotlin / Groovy), Type (Gradle - Groovy,
  Gradle - Kotlin, Maven), Group, Artifact, Package name, JDK, Java version, Packaging (Jar / War), Configuration
  (Properties / YAML).
- A **Next** step for choosing the Spring Boot version and dependencies, instead of Create on the first page.
- Decide whether the starter comes from start.spring.io (network, the person's choice of dependencies) or stays the
  bundled template (offline, fixed dependencies).

## New Project: closer to IntelliJ

- Build system as segmented buttons (IntelliJ / Maven / Gradle) instead of a drop-down.
- An "Add sample code" check box. ("Create Git repository" came with Passenger v0.4.6: `RepositoryFiles`.)
- A one-click "Download <vendor> <version>" row at the top of the JDK drop-down, as IntelliJ shows for the newest JDK
  (needs a catalogue call when the dialog opens).
- A `<No JDK>` choice.
- An IntelliJ build for Kotlin projects (IntelliJ offers it; Wayfarer's Kotlin family has Gradle and Maven only).

## Status bar: the inspection widget

**Status:** wired (2026-11-29). `JvmLanguageClient` now parses `textDocument/publishDiagnostics`, `EditorWindow.Diagnostics.cs`
draws squiggles/error stripe markers on open files, `ProblemsToolWindow` (`ToolWindowIds.Problems`) lists workspace
diagnostics with click/Enter navigation, and the status bar inspection widget displays `✓` or error/warning counts and
opens Problems on click. Reading a problem in place (2026-11-30, `EditorWindow.ProblemCards.cs`): the hover and Quick
Documentation card lists the problems under the pointer above the documentation, Next/Previous Highlighted Error (F2,
Alt+F8, Alt+PgDn by keymap) jump between the file's problems and show each in that card, and Settings' "Show problems at
the end of the line" (default: errors and warnings) writes the line's worst message after its code (Passenger
`CodeEditor.LineEndMessages`). Quick fixes (2026-11-30, `EditorWindow.QuickFixes.cs`): the card offers the server's
first fix under its problems and More actions… for the rest, and Show Context Actions (Alt+Enter, Ctrl+. by keymap)
lists every code action at the caret. An error stripe mark's tooltip gives its problems, each after a glyph in its
colour, and its line. While a file has errors, the warnings of its last answer without errors stay (2026-11-30,
`EditorWindow.WithGoodWarnings`): JDT stops analysing a method once it finds an error there, so it stops sending that
method's warnings (an unused local, a resource leak) until the code compiles again. A kept warning whose text is edited is
dropped. Where the caret types (2026-12-04, `ProblemHolds`): new problems in the block of a method typed in (an `if`'s, a
`for`'s, a `try`'s, a lambda's; not a type's or a member's own body) wait until the caret leaves it or the edited line's
delay runs out, as do new syntax errors anywhere while the file's brackets don't balance. Settings' "Hold new problems
while typing in" chooses the block or the line alone, and "What waits where you are typing" chooses the whole problem or
only its message at the end of the line (`Marker.MessageHeld`). A chain of syntax errors on a statement (JDT's `insert ")"`
and `insert ";"` at one place, and the errors on its line they cause; Kotlin's `Expecting …` running on over space to the
next line) shows as its first syntax error, the rest read in its card and stripe tooltip (`Marker.Also`); Problems lists
every one. Fixes whose edit changes another file or creates, renames or deletes one (JDT LS's Create class, Create
method in another class), applied through `workspace/applyEdit` with a preview of the files touched (modified,
created, renamed, deleted) as Rename's review, landed with Item 5 (2026-12-12, `QuickFixes.Parse`,
`WorkspaceEditPlanner`): the client advertises `workspace.applyEdit` and the create, rename and delete resource
operations, every touched path is checked inside the workspace root, and the whole edit is one cross-file command
Undo takes back. Fixes that are only a server command (`java.action.*` prompts) run through
`workspace/executeCommand`, their edits coming back as `workspace/applyEdit` to the same preview. A fix within the
open file alone still applies at once, with no preview.

## Maven library sources in Wayfarer's editor

**Status:** wired for local `-sources.jar` and `jdt://` declarations (2026-11-29). `IdeaPlatform.ReadLibraries` reads
`SOURCES` and `JAVADOC` roots, `JdtWorkspaceModel` attaches `-sources.jar` files beside a jar or in Gradle's cache,
and Go to Declaration resolves `jdt://` URIs via `java/classFileContents`.

Remaining nice-to-have:

- Have the JVM host automatically fetch a listed `-sources.jar` on another machine when missing from `~/.m2/repository`,
  as it already fetches missing `CLASSES` jars.

## Swing GUI Designer (IntelliJ `.form`): what comes after it

**Status:** done for CS121 L11–L12 (2026-12-04, `docs/swing-form-designer-handoff.md` Steps 1–6). IntelliJ projects
compile forms after `javac` (`jvm/form-compiler`) and copy the form runtime; `.form` tabs open in Design with the
Palette, Component Tree, Property editor and a headless Metal canvas (`jvm/form-previewer`); Add › GUI Form…, field
names written into the bound class, Create Listener and Code › Generate › Form main(). The lectures are acceptance
tests (`FormLectureWalkthroughTests`: L11, L11-lab, L12 Login, CounterGUI, GreetApp, TempConverter, each built and
exercised headless).

Left for later (the handoff's §7), roughly in order of use:

- **Maven and Gradle builds.** Forms draw, and the pane says they are not compiled. Run the same instrumenter after
  `target/classes` / `build/classes` for Wayfarer's Run; packaging (`mvn package`, `gradle jar`) would still lack it,
  so that needs a plugin or a documented antrun setup. CS121 does not need it.
- **"Generate GUI into: Java source files"**: IntelliJ's other mode, writing `$$$setupUI$$$()` into the `.java`.
- **Create Dialog Class**, **Form Snapshot** (a form from a running window), and a custom palette read from
  `.idea/uiDesigner.xml`.
- **FormLayout (JGoodies)** offered in the Property editor (drawn today, not offered, since it needs a jar at run time).
- **A look-and-feel chooser** for the canvas (Metal only today).
- **Nested forms edited in place** (drawn, but not on the palette and not editable inside the outer form).
- **Bundled strings**: `resource-bundle` text is drawn from the bundle on the classpath; editing it in the Property
  editor is not done.
- Smaller gaps from Steps 4–5: drops into XY and FormLayout containers; Create
  Listener for nested forms and spacers; a renamed field's uses in classes other than the bound one; pictures of the
  New GUI Form and Create Listener dialogs.
- A combo box's field is written raw (`private JComboBox comboBox1;`), as Step 5 chose for IntelliJ parity, so JDT warns
  of a raw type until the student adds `<String>`. The form and the build accept either (TempConverter's walkthrough
  declares `JComboBox<String>`). Check what current IntelliJ writes and match it.

## FXML designer: `$reference` regions and padding

**Status:** done. Palette drops and their guides skip BorderPane regions filled by attributes such as
`center="$header"`. The Inspector shows `padding="$insets"` as read-only with the text `set by $insets`.

## Reformat Code: what comes after it

**Status:** Reformat Code works (2026-12-03, `EditorWindow.Reformat.cs`, `Reformatting.cs`). It is in Code › Reformat
Code, with each keymap's keys (Ctrl+Alt+L in IntelliJ IDEA's). It lays out the selected lines, or the whole file, through
the language server, as one undo step. JDT LS lays Java out in IntelliJ IDEA's default style by Wayfarer's Eclipse
profile (`src/WayfarerWanderer.Jvm/Formatter/intellij-java.xml`, adapted from OpenIDEA, `JvmLanguageConfiguration.cs`); kotlin-lsp
uses IntelliJ's own formatter. The file's indentation goes with each request, and JDT LS follows it. Settings › Editor ›
Saving › Reformat on save applies whole-file formatting to changed files on Save and Save All, with a three-second wait per file.

Left to do, roughly in order of use:

- **Optimize Imports** (Ctrl+Alt+O): done (Item 5, Step 5a) as a user-facing action through JDT LS's
  `source.organizeImports` code action, in the editor as one undo step and over an Explorer folder or module after
  asking. IntelliJ's star thresholds (5 classes, 3 static names) would still go in the settings document as
  `java.sources.organizeImports.starThreshold` and `staticStarThreshold` (JDT LS's own default is 99).
- **The project's own Java style.** Done in part (Step 7b, 2026-12-12): Settings › Editor › Code Style offers IntelliJ
  IDEA's style (Wayfarer's profile, the default), Eclipse's built-in one, or an Eclipse formatter XML file picked by the
  person (by its full path — Settings refuses a relative one; one hand-edited into settings is read against the project —
  with its profile named where the file has several), sent to a running JDT LS without a restart, and again when a server
  registers where the choice changed while it was starting; a file gone or unreadable later falls back to IntelliJ's style
  and says so once in the status bar, checked again before each reformat and pushed again where the file returns. Still out: reading `.idea/codeStyles`
  (Project.xml's indent, continuation indent, right margin and tabs) into a copy of the profile, as OpenIDEA patches its
  profile. Kotlin keeps IntelliJ's own formatter in kotlin-lsp, with no choice; the Code Style page says so.
- **Kotlin indentation.** kotlin-lsp 271.2085.0 lays Kotlin out with 4 spaces whatever the request's `tabSize` or an
  `.editorconfig`'s `indent_size` says (`ReformatTests.EachServerLaysOutAFileInIntelliJsStyle`). A file with 2-space
  indents is reindented to 4. One indented with tabs should keep them, since `Indentation.Fit` writes the server's spaces
  in the file's own characters, but that is untested. Check later kotlin-lsp releases, or the
  `ij_kotlin_*` `.editorconfig` keys.
- **Reformat File dialog** (Ctrl+Alt+Shift+L): only the lines changed since the last commit, Optimize Imports with it, and
  reformatting the files chosen in the Explorer.
- **`@formatter:off` / `@formatter:on`** work in Java (the profile turns on `use_on_off_tags`); kotlin-lsp's support for
  them is untested.

## Settings pages: what Step 7b left out (2026-12-12)

- **No Build page.** Build, Run and Debug's Build page in upstream holds only whether the Build window opens on a build
  and which builds bring it forward; Wayfarer implements neither (below), so the page is left out rather than shown
  empty.
- **Settings nothing reads.** These `AppSettings` members are declared and kept in `settings.json` with their
  defaults, but no code reads them yet, and Step 7b did not implement them: `VimMode`, `CompletionParentheses`,
  `ConsoleBufferKb`, `OpenBuildWindowOnBuild`, `OpenBuildWindowOnImplicitBuild`, `ShowBuildResults`, `NestFiles`,
  `OpenFilesWithSingleClick` and `DownloadJsonSchemas`. Implement each with its feature, or take it out, in a later item.

## Step 7c: what it left out (2026-12-12)

- **"Open project in" is now asked (Step 7d, 2026-12-12).** A folder opened over the one open, on the person's
  path (File › Open, a recent project, the Welcome screen, Clone, a folder dropped on the window, New Project,
  a worktree in this window), asks This Window, New Window or Cancel first, as Settings › System Settings ›
  Open project in says; Don't ask again keeps the answer there. New Window starts another Wayfarer process on
  the folder, through the same start Open Worktree uses, its trust question its own window's. In this window,
  the folder left with unsaved files is then asked about after the trust question: Save All (a failed save
  cancels the opening, saying why), Don't Save, or Cancel, which leaves everything untouched. An agent's open
  is never asked either question: it is refused over unsaved files as it always was.
- **A file closed before its server first answers, with nothing of the person's own folded in it and nothing
  kept from before, keeps no entry.** Its own folds — laid at once on opening, fingerprinted, and any made meanwhile —
  are kept (as an unsettled entry whose regular folds are a previous entry's, or none, where Settings decide). What is not kept is a "nothing
  folded" answer the file never gave: the server's silence is never taken as the person's choice.

## Step 7d: what it left out (2026-12-12)

- **Next and Previous Region's announcement has not been heard in a real screen reader.** The region entered, banners, a
  search's choice and a dialog's refusal are told through each window's `Announcer`; tests cover what it tells, not what
  Orca, NVDA, Narrator or VoiceOver say of it.

## Pasted blocks, Back, popups under Hyprland, Restore Defaults and Orca: their limits (2026-12-30)

- **Pasted blocks.** One of over 5,000 lines stands as it was copied, as does YAML with a scalar that names its own indentation
  (`|2`). A Kotlin raw string keeps all its white space unless it ends in `trimIndent()` or `trimMargin()` and holds no `$`.
  There is no Python language, so a `.py` file is plain text and is pasted as copied. Undo takes the paste and its move back
  in one step, where Passenger takes two. A block with no indentation is laid out only by a Java or Kotlin server already running.
- **Back** leaves no place for a press on the code map, which moves the view and never the caret.
- **Popups under Hyprland** are plain by its environment variable, read as Wayfarer starts. Another desktop that blurs behind
  see-through windows keeps the shadow's frame.
- **Restore Defaults** clears the person's shortcuts over every keymap, and takes out their own live templates; Cancel brings
  both back. The folders agents join unasked are kept, each with its own Remove.
- **Orca itself has not been heard over Wayfarer.** Tests cover what is told, and a listener on a real accessibility bus read the
  editor's lines and heard the caret and a letter typed. What Avalonia keeps to itself is mended
  through its internal members, so a move of Avalonia's version needs `AccessibilityBusTests` and a new look. Where in a text
  box a letter stands is not known: the whole box is told.

## Concurrent runs: what a copy cannot do (2026-12-29)

Run Another Copy and Debug Another Copy start a further copy beside the programs running (`ProjectSession.Runs.cs`), 16 at
most; Stop All ends them all. The workspace's one operation is still the ordinary Run, Debug, build and test's alone.

- **A copy cannot be started where two would be one another's trouble**, and the action says so: the build's own task
  (`bootRun`, a Gradle task configuration), a module Hot Reload holds, and VM options with a debug port of their own.
  Giving each copy a port, or a daemon, of its own would let them in.
- **Nothing is compiled under a program that runs.** A copy of what runs starts on the classes there are, so an edit since
  is not in it, and neither is it in the first one run again beside a copy. Another program that shares a module with one
  that runs is refused (`JvmTarget.WritesClassesOf`), as is a debugged copy beside `bootRun`, whose build is not known to
  be over: classes of each program's own, copied as it starts, would let them in.
- **An ordinary Run, a build, tests, profiling and attaching to a program are refused while any program runs**, a copy
  included, for the same reason, or as they need the main debugger.
- **The profiler and the inspectors look at one program**, the one selected in the Run or Debug window.

## Shell command runs, Run before and after, terminal tab names: what the port left out (2026-12-30)

- **They are one person's.** Shell commands and steps live in the state folder's `run-configurations.json`, never in `.wayfarer/launches`, so a project cannot
  add a command to what Run starts. Nothing shares them with a team or moves them to another computer.
- **A main class's steps are kept by its build's folder, module and class.** A module or class with a new name has none, and a step that names the old one
  says that it is gone. Shell and Gradle configurations are known by an id, so a new name changes nothing for them.
- **Run Another Copy and Debug Another Copy run no steps**, nor do tests. A copy is a second look at a program whose steps have run.
- **A Gradle step writes to the Build window** and has no tab. After a program it needs the workspace's one operation: with a build under way it does not
  start, and the status bar says so.
- **A main class with a build task of its own (`bootRun`) cannot be a step**, as it cannot be a copy: it is refused as the step starts, not in the dialog.
- **A step waits for its program's end**, so a server that runs on cannot be one before another. Upstream has no "ready" test either.
- **No shell command in an external terminal**, and none is debugged or profiled.
- **A terminal tab closes without asking** what runs in it; upstream asks and names the program. Alt+click on a tab's × (closing the others) is not ported.
- **bash, PowerShell and cmd say no command line**, so a tab has the program's name alone ("npm"), where zsh and fish give "npm run dev".

## Saving and closing: unsaved changes still discarded or overwritten without asking (2026-12-12)

- **A merge kept after a crash is offered as text** (`EditorWindow.OpenMerges.cs`, 2026-12-30): its result is put back over the conflicted file in the editor, and which changes were taken is not kept, so
  the merge window begins anew. Changes that leave the result's text as it was (one ignored) are not kept.
- **Text typed and never saved is offered at the next start** (`EditorWindow.UnsavedText.cs`, `Shell/Editors/UnsavedTexts.cs`,
  2026-12-29): after a crash, a kill, a power cut or the system's shutdown, which asks nothing, saves what autosave may
  write and keeps the rest. Not kept: files open with no folder open, a text over 20 MB,
  and what was typed in the last 0.4 s (up to 5 s in a text over 256K characters; five times that while typing never
  pauses). For a file that is gone only Compare and Copy Text are offered, as making it again was judged the person's to
  do. Upstream keeps these texts among a file's Local History versions, where they stay after Hide; here Hide deletes them.
- **Closing a modified tab saves it without asking** (`EditorWindow.Tabs.cs:186`, `CloseTab`): it does not discard
  the changes — it saves through the normal save path and keeps the tab open if that fails — but offers no
  Save / Don't Save / Cancel choice.
- **A file changed on disk is said, not asked about, where a tab or a folder closes** (2026-12-30): closing its tab saves nothing over the change and keeps the tab, and Save All before files are left stops the
  leave. Save and Save All ask. The look and the write are two steps, so a change landing between them, in well under a millisecond, is still written over.
- **On Windows, a held-up save compares before each try** (`FileText.LandAsync`, 2026-12-30). A file nothing can read as the save begins is compared with what it held when last read. A rollback of a failed change, and
  Local History's revert, still write over such a file without comparing.
- **On Windows, a save another program briefly holds up is followed to its end** (`EditorWindow.Debug.cs`, `FollowLanding`), but waited for only before another folder opens in the
  window, the project closes or the window does. Closing a tab straight after such a save takes it as written. Renaming, moving or deleting a file in that moment can bring the old file back when the save lands. Not seen happening; it needs
  the file held by another program at that instant.
- **`McpBuildTests.BuildRunOutputAndProgressWorkThroughProjectSession` fails since before Item 7.** Its debug run
  ends in "Unresolved compilation problem: GreetingKt cannot be resolved", which is the Eclipse compiler's
  wording, so JDT LS's build probably overwrote Maven's class in `target/classes` in a mixed Java and Kotlin
  project; cause not confirmed.

## Without linked builds: faults of answers and edits that only links mend (2026-12-25)

A folder with nothing linked keeps what it did before there were links: `workspace` lists a saved Gradle run with its arguments, secrets among them, and takes back neither that text nor `(chosen)`;
a failed compile of the opened folder's Kotlin classes shows the wrapper's last lines as they are, with links too; a Kotlin class is looked for in every module, whether or not the asking one uses it
(with links in every module of the asking build), in as many and as long files as there are; and `library_add` looks at neither the model nor where the build file leads again just before it writes.
With nothing linked, a JDK chosen for the opened folder is still set for it though its trust was taken back while the question was open; with links it is not.
A Refresh Problems whose reload of the opened build is cancelled from elsewhere ends without a word; with links it says so and reads those.
Trusting a refused folder in Settings while its project is not open trusts its whole Git repository and forgets the refusals of the folders beside it, as at 65b553f9.

A build that writes the same one of its own build files in four imports in a row, each finding the model there was, is taken to write it itself and is not read again (`WorkspaceImportSession.MostAlike`). A
person's write to that very file during the fourth cannot be told from it, and is read at the next change or reload.

A build that fails each time and writes one of its own build files as it does is begun anew after each failure, as at 525ac1df: what a failed import read is not held against the watcher's next word.

The bridge that gives Java other languages' classes walks sources and outputs without a bound, through links to folders, and reads each class file whole where it looks for sources, makes its fingerprint and
copies, as at 525ac1df; only its look at whether a compile is needed again has bounds. A reload of the opened folder's build while the Java server starts compiles nothing by itself, also as there: classes made
outside meanwhile come with the next reload or save. **To do:** one budget for those walks, and a refresh as of a reload once the server stands.

The Build window may show "Build succeeded in" above a build's last lines, and those lines after the next build's start: `ProjectSession.OnUi`
runs at once on the UI thread, before the lines queued for it. With links or without. **To do:** queue every line of a run the same way.

## Completion documentation card: what it left out (2026-12-29)

The card beside the completion list (`EditorWindow.CompletionDocumentation.cs`, drawn by `QuickDocCard`) documents the chosen
Java or Kotlin suggestion through `completionItem/resolve`, and one of a file's own help by its words.

- **A JDK without sources documents nothing.** JDT LS answers with no documentation for a class whose `src.zip` is missing,
  so there is no card, as there is none for a member without Javadoc or KDoc.
- **The keys do not reach the card.** It scrolls by the wheel or its bar, and its links are clicked, as the arrows move in the
  list. A screen reader is not told of it: Passenger says it on Quick Documentation while the list is open
  (`CodeCompletion.SayDocumentation`), where Wayfarer closes the list and documents the caret.
- **Overloads have a row each**, so Passenger's list of a suggestion's overloads in the card was not ported.
- **At most 16,000 characters are laid out** (`CompletionDocumentation.MostCharacters`); Quick Documentation still shows the whole.

## Refresh Problems: Kotlin language server limits (2026-12-20)

- **Workspace-wide Kotlin refresh is capped at 200 closed `.kt` files.** `kotlin-lsp` advertises
  `workspaceDiagnostics: false` and does not implement `workspace/diagnostic` or
  `workspace/didChangeWatchedFiles` (it watches files internally and answers per-document
  `textDocument/diagnostic` requests). Refresh Problems therefore rereads clean open files on disk,
  clears stale diagnostics for deleted closed `.kt` files, and pulls `textDocument/diagnostic` for all
  open `.kt` files, all previously diagnosed `.kt` files and up to 200 closed `.kt` files under the
  workspace's source roots (`EditorWindow.MaxKotlinWorkspacePullFiles`). In a Kotlin project with more
  than 200 closed `.kt` files, closed files past the cap are not pulled during Refresh Problems until
  opened or until `kotlin-lsp` adds `workspace/diagnostic`.

## Next release: what only a real release can prove (2026-12-20)

- **The update manifest.** `WayfarerWanderer-release.json` is written by `tools/release-media.py --assemble`, or by the
  Release workflow's `assemble` job, and checked by `--verify --downloads`. Releases up to 0.6.3 have none, so update
  checks use GitHub's API until the next release. Then confirm that a check reads the manifest without asking the API.
- **What's New demonstrations.** Windows and Linux packages were rehearsed with simulated downloads. macOS packaging with
  a prepared manifest, and playback from GitHub's own downloads, are still to be checked. 0.6.3 stays without playback.
- **Name WebKitGTK 4.1 in the README and on the website.** Held until the release that ships the HTML preview, as 0.7.1 has
  none. At the end of the README's Linux downloads, and under the website's: "On Linux, WebKitGTK 4.1 is optional and only
  used for the HTML preview, which says so where it's missing." Packages: `libwebkit2gtk-4.1-0` (Ubuntu, Debian),
  `webkit2gtk4.1` (Fedora), `webkit2gtk-4.1` (Arch).

## Workspace model: exceptions and release blockers (2026-12-26)

One model of the build serves the editor, both language servers, launches and an agent's tools. The [plan](archive/plans/2026-12-21-workspace-model.md) has its history, the
[measurements](validation/jvm-backends.md#measured-after-the-shared-workspace-model) its cost.

### Exceptions: known and accepted

- **Going back to 0.6.3 widens trust.** A linked build that was trusted by itself is in `trust.json`, and 0.6.3 does not know that it was meant alone: as it starts it trusts the whole Git repository around that folder.
  Accepted because a published release cannot be mended. Who goes back should look at **Settings › Trusted Folders** there.
- **Going back to 0.6.3 drops what it does not know.** It ignores `sourceSet` of a launch configuration, so a class of another source set is run as the module's, and refuses one of a linked build. Saving a configuration there drops `sourceSet`
  and `owner`; saving or choosing a Gradle run drops `owner` from all of them. It does not show linked builds and leaves their files alone. It imports the project once, as it does not take the newer kept model. This was read in its code, not run.
- **Tests that fail beside others and pass alone.** Run one alone before its failure counts: `RelatedSymbolsTests.JdtLsAndKotlinLspGoAcrossJavaAndKotlinOnTheMavenFixture` (the Kotlin server answers too late),
  `NewProjectTests.AllGeneratedStartersBuildRunTestsAndLaunchWithoutEditingBuildFiles` (a generated service is not ready in time, once at `1b9ae8d1` too) and `JavaModelTests.ChangesOutsideTheEditorReachTheServer` (once in ten
  runs: Windows still held a library of the Java server 15 s after the server had ended; the next Wayfarer removes that folder), `KotlinModelLifecycleTests.WhereNothingIsWrittenTheServerKeepsWhatItHas` (9,000 libraries, 4 s alone,
  not done within 30 s once). No full run of phase 16 was without one such failure, nor was the one before it.
  **To do:** let the last one wait for the moment it means, and run fewer processes at once.
- **Reopening a Maven project may take longer to the first Java navigation**: 12 % in the median of twelve pairs, with no cause found in the code. The [measurements](validation/jvm-backends.md#measured-after-the-shared-workspace-model) say what was ruled out.
- **The signpost test's 500 ms limit** is missed beside other test processes. [Run it alone](#signposts-a-tests-time-limit-and-a-row-in-the-wrong-place-2026-12-26) before a miss counts. The row in the wrong place has no known cause.
- **A kept module may be missing after a restart** when its script is wrong and an included build that it uses moved in the same import. The [entry above](#a-module-kept-from-the-last-import-may-be-missing-after-a-restart-2026-12-26) has the case. Accepted because it is
  rare and ends once the script is right.
- **Projects that IntelliJ builds, and folders with no build, stay on the Kotlin server's own import.** Their files do not say all that the server would have to be told.
- **Both language servers take a whole model** when something in it changed for them. Neither has a tested way to take a part.
- **A folder with nothing linked keeps older faults** that are mended for linked builds only. They are named in the entries on trust and on folders without linked builds.
- **Compatibility that stays in the code:** the launch configurations' `javaHome`, `project.json` schema 1, `sourceSet: "main"` for a module without source sets, and the clearing of what m2e and Buildship left. Saved files need them.
  `ContextsThroughLinks`, `AffectedSets`, `HolderIn` and `Projects` have no caller but tests; they stay as the way to test the logic behind them.
- **On Windows a program's grandchildren may be gone a moment after Stop or a close.** What a stopped program started is waited for, at most 2 s. A process whose own parent had ended before is ended with the terminal, but
  not waited for, so it may keep the folder from being deleted for that moment. The same holds for what a program left running when it ended by itself.

### Release blockers: to do or check before a release

- **Linux and macOS.** The workspace model was tested on Windows alone, its pinned answers were made there, and no real language server ran with it elsewhere. Run the full suite and the real-server classes on both.
- **Kotlin's guard of trust.** Nobody has shown by mutation that a test fails when the last look at trust, before the Kotlin server is given a model, is taken out. Take it out, see a test fail, or write that test.
- **The Kotlin server 271.6135.0 ends on 2027-01-23,** in the afternoon. After that it does not start, and Wayfarer offers JetBrains' latest, whichever that is then. Before a release, and before that day, try the newest one with Wayfarer's model: `WAYFARER_LANGUAGE_ACCEPTANCE=1` and the Kotlin classes.
