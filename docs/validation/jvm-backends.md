# JVM backend validation

## Fixture baseline

The fixtures run independently under `tests/fixtures/jvm`. Both wrappers append their build tool name to the file selected by `WAYFARER_WRAPPER_MARKER` when that environment variable is set. Each rename manifest uses one-based line and column coordinates.

| Fixture | Build JVM | Independent check |
| --- | --- | --- |
| Gradle 9.7.1, Kotlin 2.4.20 | Temurin 26.0.2 | `./gradlew :service:classes :app:run` compiled both languages and printed `Hello, Wayfarer`. The default JDK 27 failed while evaluating the Groovy script with unsupported class major version 71. |
| Maven 3.9.11, Kotlin 2.2.20 | Temurin 26.0.2 | The Java main calls a Kotlin top-level function. All four reactor projects passed `./mvnw clean package`. |

## Debug information and restart

After `./gradlew :app:installDist :service:installDist`, JDK 26 jdb launched `example.MainKt` with `app/build/install/app/lib/*`. It bound the breakpoint at Main.kt line 4. A single step entered Greeting.java line 5. The stack contained both source locations and the method argument was `name = "Wayfarer"`. Continuing printed the greeting and exited.

A directly launched Gradle service returned HTTP 200 and `Hello, Wayfarer` from `/hello?name=Wayfarer`. After terminating that child and waiting for exit, a fresh JVM served the same response on the same loopback port.

## Release decision

The release now uses the selected wrapper for every build, test and launch. All
eight generated starters were built with their own wrapper, their JUnit tests
ran, command-line applications printed the expected greeting, and both Boot
flavours on both build tools served their handler and stopped without an
orphaned application child. Maven 3.9.11 and Gradle 9.7.1 are the recorded
wrapper versions. Every generated Gradle build uses Kotlin DSL; imported
Groovy and Kotlin settings are both recognized.

## Interactive debugger

The editor now uses Passenger's DAP client and the Java Debug Interface (JDI)
from the tooling JDK. The repository ships the adapter as Java source. A
trusted launch builds the selected module with its project wrapper and
resolves its runtime classpath. Wayfarer starts the adapter, which listens on
an ephemeral loopback port. It then starts the configured target JVM suspended,
with `server=n`, so the target connects out to the adapter. The adapter
installs source breakpoints and resumes the target.
Closing the session stops both owned processes.

On Windows x64 with Temurin 24.0.2 the following cases ran through the adapter.

| Fixture | Observation |
| --- | --- |
| Gradle application | F9 in the headless editor marked Main.kt line 4. Debug stopped there. Step Into entered Greeting.java line 5, Locals showed `name = "Wayfarer"`, and Step Out returned to Kotlin. Continue printed the greeting. |
| Maven application | The Java main called Kotlin. A breakpoint in Greeting.kt line 3 exposed `name = "Wayfarer"`; Step Into reached Prefix.java line 5. Continue printed the greeting. |
| Gradle and Maven Boot services | A breakpoint set after startup stopped each HTTP request at Service.java line 18. Step Into reached Greeting.java on Gradle and Greeting.kt on Maven. Both returned HTTP 200 with `Hello, Wayfarer`, stopped and served the same request after restarting on the same port. |

## Launch fidelity and process ownership (task 6)

`JvmProcessOwnershipTests` runs under `WAYFARER_DEBUG_ACCEPTANCE=1`. On
2026-11-19, on Windows x64 (Intel i7-8700K, 12 threads, 32 GB, Temurin 24.0.2
for the tooling JVM and every module, Gradle 9.7.1, Maven 3.9.11), all eleven
debug acceptance cases passed. These are the Kotlin-to-Java editor stepping, both Boot handlers,
five ownership cases and two launch comparisons.

**Launch.** A direct launch builds with the project wrapper, takes the module's
runtime classpath from the wrapper, and starts `java -cp … main` in the module
directory. On Gradle it printed the same `Hello, Wayfarer` as `:app:run`, with
the same classpath source (`sourceSets.main.runtimeClasspath`) and working
directory. On the Maven reactor, the build task cannot launch a module. With
`-pl app -am exec:java`, Maven 3 runs the goal on the aggregator first and fails
with `ClassNotFoundException: example.Main`. Without `-am` the sibling library
does not resolve. Run therefore launches a Maven reactor module directly unless
the launch configuration names a build task. The debugger uses the same
resolved command, so Run and Debug start the same process. Direct launch is the
selected mode. The IDE owns exactly that application child, and no build tool
sits between them.

**Ownership.** Each case started an unrelated JVM, debugged the Boot service on
an ephemeral port, sent HTTP and then ended the session. It ended by Stop on
Gradle, by closing the window on Gradle and Maven, or by switching the window to
another folder on Gradle and Maven. In every case the service and adapter JVMs
exited and the port refused connections. The unrelated JVM and every Gradle
daemon survived. A new session then bound the same port and served
`Hello, Wayfarer`.

**Debug adapter.** The adapter is Wayfarer's own `WayfarerDebugAdapter.java`,
run from source on the tooling JDK's `jdk.jdi` module. Wayfarer ships the
source and redistributes no adapter binary. JDI is part of the user's JDK
(GPLv2 with the Classpath Exception). It needs no JDT LS plug-in, so the
debugger does not depend on the semantic backend.

**JDWP exposure.** JDWP has no authentication, so the target never listens.
The adapter listens on an ephemeral loopback port, accepts one connection and
then stops listening. A local process that connects first gets no control over
the user's program. The real target then finds the port closed and exits
before its `main` runs, so the session fails rather than being hijacked.
`JvmDebugAdapterTests` covers a second JVM being refused and a connected target
staying suspended until `configurationDone`. Wayfarer does not check which JVM
connected. A check would need a method call inside the target before `main`,
which depends on JDK launcher internals.

## Measurements

These figures are history: the test that took them is gone, and `tools/measure-workspace.py` measures now
(see "Measured after the shared workspace model" below). It used a fresh project copy, with
the user's Gradle and Maven caches and the Gradle daemon left warm. Both
language servers run together, so the memory peak covers the pair.

Recorded 2026-11-19 on an Intel Core i5-6600 (4 cores) with 39 GiB of RAM,
Omarchy (Arch Linux), linux-x64. The tools ran on OpenJDK 27 (2026-09-15) from
`PATH`, with `JAVA_HOME` unset. The servers were JDT LS 1.49.0 (redhat.java
1.44.0, the only installed Java extension) and the JetBrains Kotlin server
2027.1 EAP build 271.2085.0, found under
`~/.local/share/wayfarer/kotlin-lsp/271.2085.0/`. The static import reads only
build files, so the snapshot's JDK fields stay empty and the record carries an
`environmentJdk` field instead.

| | Gradle | Maven |
| --- | --- | --- |
| Cold import (static build-file import, no wrapper; superseded, see "Project host" below) | 32 ms | 5 ms |
| Warm reopen (static reader; superseded) | 0 ms | 0 ms |
| Kotlin classes handed to JDT LS (wrapper compile and attach) | not needed | 13.1 s |
| Java completion of a Kotlin member, first useful result | 4.4 s | 0.4 s after the hand-over |
| Java completion, warm median of 5 | 27 ms | 13 ms |
| Kotlin completion of a Java member, first useful result | 8.2 s | 9.4 s |
| Kotlin completion, warm median of 5 | 258 ms | 235 ms |
| Peak working set, both language servers | 2,234 MiB | 2,655 MiB |

Earlier runs the same day, before the Maven hand-over existed, gave similar
Gradle and Kotlin figures and memory peaks between 2,307 and 2,860 MiB.

## Project host (task 4)

The project model now comes from the JVM project host under `jvm/project-host/`,
which asks Gradle (Tooling API with Wayfarer's own model builder) and Maven
(the wrapper's Maven in an isolated class loader) instead of reading build files.

### Protocol examples

One JSON object per line on stdio, logs on stderr. The examples under
`jvm/project-host/protocol/` are checked by both ends (`ProtocolExamplesTest` in
the host, `ProjectHostTests` in .NET):

| File | What it shows |
| --- | --- |
| `ready.json` | The first line: protocol version, the tooling JVM, the host's pid |
| `refused.json` | A first line saying why the host cannot start |
| `request-import.json` | `import` with folder, generation, JDK and Maven profiles |
| `partial-target.json` | One module as a BSP-shaped build target (sources, dependency modules, JVM run environment) |
| `result-import.json` | The complete result: every target, the import JVM and the build inputs |
| `request-cancel.json`, `error-cancelled.json` | `cancel` by id and the reply it ends with |
| `request-ping.json`, `result-ping.json` | The liveness ping, answered on the reader thread |

### Snapshot against the language servers

`LanguageServerModelTests` (`WAYFARER_LANGUAGE_ACCEPTANCE=1`) imports the mixed
fixtures, starts a server on the snapshot, adds
`org.apache.commons:commons-text:1.12.0` to the Kotlin module (Maven `library`,
Gradle `app`), reimports, tells the server through
`JvmLanguageClient.ReloadModelAsync`, compares, removes the dependency, and
compares again. The Java module `service` sees the library through the Kotlin
module. JDT LS is compared on its own model of the module's main source set: the
libraries, projects and source roots of its Eclipse project's classpath and its
compiler compliance, from `java.project.getSettings`.

Until 2026-12-16 JDT LS imported the build itself, with m2e and Buildship, and the
two imports were compared after the fact. They disagreed on real projects (jadx
showed 51 errors its build did not have). JDT LS now imports nothing: see "One
importer for Java" below.

| Compared | Maven and Gradle, JDT LS 1.63.0 |
| --- | --- |
| Library jars, before, added, removed | The union of the set's compile and runtime classpaths. What the set only runs with is there and closed to its code, since Eclipse's compiler asks for types javac does not |
| Projects on the classpath | The source sets the snapshot names, where they hold Java; a set of Kotlin alone has no project, and its classes come from the Kotlin bridge |
| Existing source roots | Same |
| Language level | Same, 17 on Maven and 24 on Gradle |
| Kotlin server 271.2085.0, `WordUtils` from the added library | Not resolved before, resolved after the reload, gone after the removal |

A failed import sends nothing, so both servers stay on the last good model.

The Kotlin server has no model query, so it is compared by what it resolves: a
completion after `org.apache.commons.text.` in a Kotlin file of the module that
gets the dependency. With the library in the build from the start it resolves
about 15 s after start. It registers no file watchers and ignores
watched-file notifications, so the first run never saw the added library. It
imports again on the request `intellij/reloadWorkspace` (with the
initialization options), which is what JetBrains' own VS Code extension sends
when a build file is saved; `ReloadModelAsync` now sends it, and the request
returns once the new workspace is loaded. The JetBrains Kotlin server build that
came with the VS Code extension 0.0.12 no longer starts (it asks for a newer
build); these runs used the standalone 271.2085.0 archive unpacked under
`%LOCALAPPDATA%\wayfarer\kotlin-lsp\271.2085.0`, its SHA-256 checked against the
published one. All this is of the server's own import. On Maven and Gradle it has been given Wayfarer's model since
2026-12-23, by the same request: see "The Kotlin server given Wayfarer's model" below.

### Failure, repair and switch

`WorkspaceImportTests` covers these against the real host:

- `AFailedImportKeepsTheLastGoodSnapshotStaleAndARepairRestoresIt`: a broken
  `pom.xml` fails the generation with the file named; the last good snapshot
  stays current and stale; the repaired file brings a current one back.
- `ASwitchWithAReplyInFlightDropsTheOldWorkspacesModel`: switching from a Maven to
  a Gradle workspace while the Maven reply is pending; the old reply is dropped.
- `AModuleWhoseDependencyDoesNotResolveCarriesItsProblem`: one module's problem,
  the rest current.

`EditorWindowTests.AStaleModelTurnsRenameOffKeepsEditsAndARepairTurnsItBackOn`
drives the window: the build-file watcher reimports after the break, the kept
model shows stale, Rename Symbol turns off (it edits files from the model) while
Complete Code stays, the unsaved edit survives, and the repair turns Rename back on.

### Measurements

History too, by a test that is gone. Recorded 2026-11-20
on an Intel Core i7-8700K (6 cores, 12 threads) with 32 GiB of RAM, Windows 11
(10.0.26300), win-x64. The host and the imports ran on Temurin 24.0.2. The user's
Gradle caches, Maven repository and wrapper distributions were warm. For the
cold daemon the Gradle fixture got a JVM argument no running daemon had, so
Gradle started its own daemon without stopping anyone else's. Four runs agreed
within 3%; the table gives the last.

| | Gradle (Gradle 9.7.1) | Maven (Maven 3.9.11) |
| --- | --- | --- |
| Host start, to its first line | 204 ms | 147 ms |
| Cold import, cold daemon (Maven: first import in the host) | 9.1 s | 2.0 s |
| Cold import, warm daemon, new host | 2.3 s | 2.1 s |
| Warm import, same host and daemon | 0.70 s | 0.23 s |
| Warm reopen from the kept model (no import) | 7 ms | 2 ms |
| Peak host working set | 245 MiB | 200 MiB |

The cold Gradle import is mostly the daemon starting and configuring the build;
a Maven import in a new host pays for loading Maven into a fresh class loader.

## One importer for Java

JDT LS builds its projects from Wayfarer's own `WorkspaceSnapshot`
(`JdtWorkspaceModel.cs`). The client sends `skipProjectConfiguration`, so m2e,
Buildship and Eclipse's own importer take nothing, not even a committed
`.project`. Each source set that holds Java is one Eclipse project in JDT LS's
own workspace, its source roots linked folders. JDT LS's metadata, classes and
annotation processor output are all there, and none is in the user's tree.

The model is a file beside the JDT LS workspace, and the command
`wayfarer.applyWorkspaceModel` applies it: after a start (once the server says
`ServiceReady`, and before any file is opened), a reimport, a Kotlin compile and
a build, which may have generated sources. The server answers with the newest Java
its compiler knows and each project's problems. Those, and the errors JDT LS
reports against a project itself, are the module's import problems
(`JavaImportProblems`), which the status bar, the notice and the MCP tool
`java_import_status` show.

The command lives in a small JDT LS extension under `src/WayfarerWanderer.Jvm/Jdtls/`.
It is compiled with the `javac` of a JDK Wayfarer knows against the installed
server's plugins and cached under `~/.local/share/wayfarer/jdtls-bundles/`, so no
Eclipse binary is redistributed. It implements JDT LS's internal
`IDelegateCommandHandler` and `IBuildSupport`, which a Java extension update can
change. `JdtlsKotlinBundleTests` runs in the default suite whenever JDT LS is
installed, builds and loads the extension and calls its command. With an extension
that does not load, the server has no projects and the window says so; nothing
falls back to another importer.

**Generated sources.** Each generated type comes from one place. Where the build has its
annotation processors write to a folder with `-s`, and that folder holds sources, they are
the set's and JDT runs no processor for it. Elasticsearch keeps esql's generated classes in
Git so, and its processor fails in JDT: it names a package by
`getPackageOf(type).toString()`, which there begins with `package `. With that folder
missing or empty JDT runs the processors, as for any other set. Folders under Maven's
`target/generated-sources` are roots where their files' packages say, compiled or not,
except files the set also has in its own sources and files that a later compile left out.
The window's file watcher has the model made again when a generated file comes or goes, so a
run, a test or a build in a terminal counts as Wayfarer's own Build does.

**What a set is compiled with.** Each source set has its own JDK where the build gives it one
(a multi-release jar's `main22`), and the module path of its compile: the build's own
`--module-path`, else its build tool's rule. A set compiled with preview features is read at
the server's newest level over its own JDK, as Eclipse's compiler has them there alone;
syntax newer than the set's Java passes in such a set.

**When a module fails.** On Maven the modules whose POMs stand are imported. On Gradle the
project whose script failed is left unconfigured and the rest is evaluated again, ten such
projects at most. The module carries its problem, and the JDK it lacks where that is why, and
keeps the model of the last import. The settings or the root project failing fails the import.

**How far Build goes.** Maven runs to `process-classes`, to `test-compile` where a module uses
another's test jar, and to `package -DskipTests` where one uses any other file of another
(`MavenBuildPlan`).

**Memory.** The server's heap is 1 GB up to 200 source sets and 5 MB more for each one
past them, at most three fifths of what `HelperWatchdog` lets a helper hold
(`JavaServerHeap`). The server ends at its first `OutOfMemoryError`, where it would go on
without the threads that met it. It is then started once with twice the heap where there
is room; after a second, only a restart that is asked for starts it.

`JavaModelTests` covers what a source set sees, the JDK and modules as javac has
them, annotation processors, Lombok's configuration, changes outside the editor,
library sources and a server without its extension.

**Lombok's configuration.** Lombok looks for `lombok.config` upward from the source
file, and asks Eclipse's workspace where that is. It runs with the classes of the
compiler's bundle (`org.eclipse.jdt.core.compiler.batch`), which can see neither
`org.eclipse.core.resources` nor `org.eclipse.core.runtime.IPath`. On the first
`NoClassDefFoundError` it stops asking for good, and takes
`/project/folder/File.java` for a path on disk. `Jdtls/LombokWorkspace.java` gives
that bundle both packages as the extension starts. Without it java-design-patterns,
whose root configuration renames every log field, had 1,058 errors.

**Library classes.** The client says it can read a class the server has no file for
(`classFileContentsSupport`), without which a library's class had no declaration to
go to. JDT LS then also gives usages and symbols inside the JDK's and libraries'
classes. Wayfarer keeps both to the project's own (`ReferencesAsync`,
`OwnSymbolsAsync`), and takes a class compiled of the project's Kotlin back to the
Kotlin file that declares it.

**What the server cannot be told.** Eclipse's compiler reads nothing older than
Java 8, so a module of Java 7 is read as Java 8 and a lambda in it is no error here,
though it is one in its build. It also has every JDK module that exports a package,
so code that uses an incubator module without the `--add-modules` javac asks for is
no error either.

**Named processors.** The server runs every processor a jar's services name. Where
the build names those it runs, each jar is copied without its services, and a small
jar of the server's own names the build's.

### Measured on real repositories

`RealRepositoryTests` (`WAYFARER_REPOSITORIES` names a folder of clones) imports
each repository, opens it in the Java server, builds it and counts the server's
errors before and after. Clean clones, 2026-12-16, JDT LS 1.63.0, one run each, the
earlier ones on a machine doing other work; "before" is the import by m2e and Buildship.

| | Errors before | Errors now | Server ready before | Now | Server's peak memory before | Now |
| --- | --- | --- | --- | --- | --- | --- |
| jadx (Gradle, 25 modules) | 51 | 0 | 20 s | 10 s | 1,081 MiB | 978 MiB |
| java-design-patterns (Maven, 211) | 0 | 0 | 117 s | 38 s | 1,133 MiB | 1,007 MiB |
| guava (Maven, 6) | 24 | 24 | 25 s | 11 s | 1,200 MiB | 1,014 MiB |
| dubbo (Maven, 117) | 538, 0 once built | 538, 0 once built | 234 s | 41 s | 1,469 MiB | 1,025 MiB |

guava's 24 are code javac takes and Eclipse's compiler does not.
dubbo's 538 are types its build generates. Nothing of the server's was left in any of the trees.

`RealRepositoryChangeTests`, under the same variable, holds a model kept open while a build file is changed
and put back to one opened anew each time, for jadx and dubbo. It writes to the clone and restores the file.

`ReloadMeasurementTests` times one of them (`WAYFARER_MEASURE_RELOAD` names the clone) from an accepted import, equal or with a
dependency more, until its answers are made and both stand-in language servers have settled. `docs/development.md` has the command.

Ten repositories, 2026-12-17, on Windows with JDT LS 1.64.0, after the work in
`docs/archive/plans/2026-12-16-exact-build-model.md`, which has the numbers from before it:

| | Errors before / after its build | Build | Import | Server's peak memory |
| --- | --- | --- | --- | --- |
| RxJava (Gradle) | 0 / 0 | passes | 18 s | 1,276 MiB |
| jadx (Gradle) | 0 / 0 | passes | 35 s | 1,147 MiB |
| java-design-patterns (Maven) | 0 / 0 | passes | 33 s | 1,145 MiB |
| halo (Gradle) | 2 / 2 | passes | 23 s | 1,137 MiB |
| guava (Maven) | 24 / 24 | passes | 26 s | 1,079 MiB |
| dubbo (Maven) | 538 / 0 | passes | 47 s | 1,144 MiB |
| spring-framework (Gradle) | 0 / 0 | passes | 58 s | 1,526 MiB |
| spring-boot (Gradle) | 171 / 0 | passes | 111 s | 2,731 MiB |
| keycloak (Maven) | 311 / 1 | passes | 116 s | 1,539 MiB |
| elasticsearch (Gradle) | 2,985 / 607 | passes | 201 s | 5,305 MiB |

### Baseline before the shared workspace model

Taken 2026-12-21 at `0577b18e`, before any production change of the
[workspace model plan](../archive/plans/2026-12-21-workspace-model.md), to compare its phases with.

```sh
python3 tools/measure-workspace.py gradle --build
python3 tools/measure-workspace.py maven --build
python3 tools/measure-workspace.py <clones>/jadx --build
# Then, for each of the three (<name>): the daemon's memory and the contexts, and the errors.
python3 tools/measure-workspace.py <workspace> --import-only --out artifacts/workspace-model/imports-<name>
python3 tools/measure-workspace.py <workspace> --build --trials 1 --out artifacts/workspace-model/errors-<name>
```

Windows 11 (26300), Intel i7-8700K (as the registry names it), 12 threads, `JAVA_HOME` and tooling Java Temurin 24.0.2, JDT LS
1.63.0, kotlin-lsp 271.3588.0 (its `build.txt`); `run.json` beside the raw reports of the last two commands has both, with where
they were read. Gradle fixture last changed in `58dd2a4a` (Gradle 9.7.1, Kotlin 2.4.20), Maven fixture in `106c41ba` (Maven 3.9.11,
Kotlin 2.2.20), jadx `63356dd4` (Gradle 9.8.2, 26 modules). Three trials each, one after another with no other test or build
running, each in a new copy with no IDE state and a Gradle daemon of its own; dependencies were downloaded before. Median
(range).

| | Gradle fixture | Maven fixture | jadx |
| --- | --- | --- | --- |
| Cold open: host start and import | 17.4 s (17.3–19.8) | 2.4 s (2.3–2.4) | 38.9 s (37.3–49.4) |
| Warm open, model kept | 6 ms (5–6) | 5 ms (5–5) | 17 ms (14–18) |
| Imports asked of the host, cold / warm | 1 / 0 | 1 / 0 | 1 / 0 |
| Build evaluations by the import, cold / warm | 1 / 0 | not counted | 1 / 0 |
| Java server start to first right declaration, cold | 8.3 s (7.1–9.4) | 7.3 s (6.5–9.7) | 12.2 s (11.3–12.5) |
| The same, warm | 9.0 s (7.8–9.0) | 7.5 s (7.4–8.4) | 11.5 s (11.0–14.0) |
| Kotlin server start to first right declaration, cold | 17.1 s (16.1–19.2) | 12.5 s (12.4–17.5) | not run |
| The same, warm | 7.3 s (7.1–7.5) | 7.7 s (7.4–7.7) | not run |
| Build evaluations by the Java server, cold / warm | 0 / 0 | not counted | 0 / 0 |
| Build evaluations by the Kotlin server, cold / warm | 1 / 0 | not counted | not run |
| Peak memory: project host | 253 MiB (250–259) | 197 MiB (196–197) | 252 MiB (249–259) |
| Gradle's daemon, right after the import | 637 MiB (631–701) | none | 729 MiB (720–734) |
| Java server, cold | 842 MiB (812–867) | 815 MiB (810–917) | 1,179 MiB (1,176–1,201) |
| Kotlin server, cold | 892 MiB (885–911) | 724 MiB (664–742) | not run |
| Java server's errors: by itself / with the other languages' classes / after a build | 1 / 0 / 0 | 8 / 0 / 0 | 64 / 0 / 0 |

The first three commands gave the times, the calls and evaluations and the servers' and host's memory. The daemon's memory is of the
`imports` runs (three trials), the errors of the `errors` runs: one trial, each count once the server was done. Both came after
the script had been changed in what it copies, checks and counts, not in what it times; no number is of two runs. The errors by
itself are Java that uses Kotlin, before `LanguageClassBridge` has the build compile it.

The effective contexts (`EffectiveContexts` in the tests: each set's roots, outputs, ordered classpaths, compiler settings, JDKs, and
the Java server's projects made of them) were the same in each trial of the `imports` runs, cold and warm, jadx's 7,551 lines
too. They are in `artifacts/workspace-model/imports-<name>`, so a later version can be compared with `diff`.

Evaluations are counted by a line the measured copy's settings script writes, so one that Gradle's configuration cache spared
would not count. **Not measured:** evaluations on Maven, which runs nothing on reading a POM and whose servers read it in their
own process; the memory of a server's child processes; the daemon's memory while a server or a build uses it; and
guava, dubbo and spring-boot. The Kotlin server keeps its index in the user's own
`JetBrains/IntelliJServer` folder by the project's path, which is new in each trial, so its cold start is cold there too.

`WorkspaceImportTests`, `CompilerSettingsTests` and `LanguageServerModelTests` hold what each set sees and does not. Where the
import differs from the build is in [to do](../todo.md#import-where-the-model-differs-from-the-build-2026-12-21), each with a skipped test.

### The Kotlin server given Wayfarer's model

Taken 2026-12-22, before the switch of 2026-12-23: the Kotlin server importing the build itself, as the IDE had it do then, against the same server given a `workspace.json` made of
Wayfarer's import ([to do](../todo.md#kotlin-server-give-it-wayfarers-model-2026-12-17)). Seconds from the server's start until, its import done, Go to Declaration into another
module was right, and until a type error in the file was said. Both copies of a pair were first imported by Wayfarer, untimed, as the IDE does either way, and the
host it ran in was let go, so both start with the same build state and daemon. Making and writing the file is in the new (at most 0.2 s; 10, 25 and 257 KB).
Median (range) of three paired trials, the two in turn first, after one pair not counted.

```sh
WAYFARER_KOTLIN_MEASURE=gradle dotnet test tests/WayfarerWanderer.Tests --filter "FullyQualifiedName~.KotlinModelMeasurementTests."
# maven the same; for another project "<folder>|<Kotlin file>|<line>|<word>|<file that declares it>", which is copied for each trial
# jadx: "<clone>|jadx-plugins/jadx-apkm-input/src/main/kotlin/jadx/plugins/input/apkm/ApkmInputPlugin.kt|17|DexInputPlugin|input/dex/DexInputPlugin.java"
```

| | | Its own import | Wayfarer's model |
| --- | --- | --- | --- |
| Gradle project of `KotlinExportProjects` | cold, declaration / problems | 8.8 (8.8–8.8) / 26.8 (26.1–26.8) | 7.3 (7.1–7.7) / 24.5 (23.5–25.8) |
| | warm | 12.5 (11.5–15.7) / 13.8 (12.7–16.9) | 8.2 (8.0–10.8) / 9.7 (9.5–12.2) |
| Its Maven twin | cold | 15.1 (15.1–34.1) / 31.6 (29.8–72.6) | 7.3 (7.1–7.4) / 26.2 (24.9–28.9) |
| | warm | 21.1 (20.8–23.4) / 21.9 (21.6–24.7) | 14.0 (8.6–16.5) / 15.5 (10.2–17.9) |
| jadx `63356dd` | cold, declaration | 18.0 (16.4–18.5) | 14.4 (13.7–14.9) |
| | warm | 28.9 (24.2–30.8) | 17.5 (16.8–20.2) |

The machine and server are those of the baseline above; Gradle's daemon was warm. Cold is a new copy, which the server has no index of; warm is the same copy again.
Wayfarer's model was the slower in no pair. The gain in the first problems of a cold start is small, 2 s of 27 on Gradle, as the server indexes the JDK first. One cold Maven
start by the server's own import took twice the others' time, for a reason not found. Three trials tell no more than that.
A warm start is slower to its declaration than a cold one because the import is waited for, not the model kept from before, which may answer sooner.

Evaluations of the build, counted in each trial: none by the server with Wayfarer's model, cold or warm, on all three; by itself one at each start on Gradle and jadx, and one at each on Maven.
**Again on 2026-12-23 with kotlin-lsp 271.4960.0,** the switch made, on the Gradle project alone, as that version cannot import the Maven one by itself here ([to do](../todo.md#kotlin-server-give-it-wayfarers-model-2026-12-17)); another median of three paired trials:

| | Its own import, declaration / problems | Wayfarer's model |
| --- | --- | --- |
| cold | 12.0 (11.3–15.4) / 31.1 (30.0–37.7) | 7.8 (7.1–8.8) / 25.6 (24.7–25.9) |
| warm | 21.9 (20.6–23.4) / 24.0 (23.9–26.1) | 13.8 (12.2–16.7) / 25.4 (24.1–28.1) |

The first problems of a warm start are the one figure where Wayfarer's model was not the faster, by 6 % and with ranges that overlap. The server looks through the whole project again at each start, whoever imports it,
and that decides it. Peak memory was not measured then.

An earlier table here had only the new copies imported first, and other figures (jadx, its own import: 23.0 and 39.3). Raw figures: `artifacts/workspace-model/kotlin-model-<name>.json`.

### Measured after the shared workspace model

Taken 2026-12-26. "Now" is the last phase of the plan, "base" is `1b9ae8d1`, the commit before it, and "phase 0" is from the two sections above. Base and now ran in turn on one machine, three
pairs each; twelve pairs of Maven, nine of the Kotlin projects and six of jadx, where the figure says so. Three of the Maven pairs and six of the Kotlin project on Gradle ran on 2026-12-27, after the last repairs. Median (range). Lower is better.

| Case | Measure | Phase 0 | Base | Now | Now against base |
| --- | --- | --- | --- | --- | --- |
| Gradle fixture | Cold open | 17.4 s (17.3–19.8) | 18.8 s (17.9–19.5) | 18.3 s (18.1–19.4) | -3 % |
| | Warm open, model kept | 6 ms (5–6) | 17 ms (12–21) | 13 ms (12–164) | -24 % |
| | Java server to first right declaration, cold | 8.3 s (7.1–9.4) | 6.3 s (6.3–6.9) | 6.4 s (6.3–6.4) | +1 % |
| | The same, warm | 9.0 s (7.8–9.0) | 7.1 s (7.0–7.6) | 7.1 s (7.0–8.4) | -1 % |
| | Kotlin server to first right declaration, cold | 17.1 s (16.1–19.2) | 8.0 s (7.7–8.0) | 7.4 s (7.3–7.8) | -8 % |
| | The same, warm | 7.3 s (7.1–7.5) | 7.3 s (7.1–8.5) | 7.1 s (7.0–9.1) | -2 % |
| | Build evaluations by the import, cold / warm | 1 / 0 | 1 / 0 | 1 / 0 | same |
| | Build evaluations by the Kotlin server, cold / warm | 1 / 0 | 0 / 0 | 0 / 0 | same |
| | Peak memory: project host | 253 MiB (250–259) | 273 MiB (273–278) | 277 MiB (262–277) | +1 % |
| | Gradle's daemon during the import | 637 MiB (631–701) | 681 MiB (658–696) | 660 MiB (605–692) | -3 % |
| | Java server, cold | 842 MiB (812–867) | 894 MiB (859–900) | 899 MiB (829–910) | +1 % |
| | Kotlin server, cold | 892 MiB (885–911) | 1,087 MiB (1,002–1,160) | 1,146 MiB (1,138–1,256) | +5 % |
| | All processes at one moment | not measured | 2,118 MiB (2,115–2,120) | 2,165 MiB (2,064–2,174) | +2 % |
| Maven fixture | Cold open, 12 pairs | 2.4 s (2.3–2.4) | 2.7 s (2.3–3.9) | 2.8 s (2.3–3.1) | +3 % |
| | Warm open, model kept | 5 ms (5–5) | 10 ms (10–11) | 11 ms (10–12) | +10 % |
| | Java server to first right declaration, cold | 7.3 s (6.5–9.7) | 6.3 s (6.2–6.4) | 6.5 s (6.2–6.9) | +4 % |
| | The same, warm, 12 pairs | 7.5 s (7.4–8.4) | 7.1 s (6.9–9.3) | 7.9 s (6.8–9.0) | +12 % |
| | Kotlin server to first right declaration, cold | 12.5 s (12.4–17.5) | 8.1 s (8.1–9.3) | 7.6 s (7.5–7.7) | -7 % |
| | The same, warm | 7.7 s (7.4–7.7) | 8.6 s (7.7–9.3) | 8.2 s (7.8–9.1) | -5 % |
| | Peak memory: project host | 197 MiB (196–197) | 200 MiB (195–201) | 197 MiB (196–199) | -2 % |
| | Java server, cold | 815 MiB (810–917) | 827 MiB (775–887) | 864 MiB (863–926) | +4 % |
| | Kotlin server, cold | 724 MiB (664–742) | 1,100 MiB (1,087–1,147) | 1,127 MiB (993–1,215) | +2 % |
| | All processes at one moment | not measured | 1,843 MiB (1,794–2,029) | 1,849 MiB (1,754–1,974) | 0 % |
| jadx `63356dd4` | Cold open | 38.9 s (37.3–49.4) | 39.5 s (37.8–39.8) | 38.8 s (38.8–41.3) | -2 % |
| | Warm open, model kept | 17 ms (14–18) | 23 ms (22–24) | 22 ms (21–25) | -4 % |
| | Java server to first right declaration, cold | 12.2 s (11.3–12.5) | 10.6 s (10.4–11.3) | 11.5 s (10.2–13.0) | +8 % |
| | The same, warm, 6 pairs | 11.5 s (11.0–14.0) | 10.7 s (9.9–14.4) | 11.6 s (10.1–15.0) | +8 % |
| | Peak memory: project host | 252 MiB (249–259) | 259 MiB (259–263) | 261 MiB (255–263) | +1 % |
| | Gradle's daemon during the import | 729 MiB (720–734) | 742 MiB (734–788) | 792 MiB (752–824) | +7 % |
| | Java server, cold | 1,179 MiB (1,176–1,201) | 1,193 MiB (1,167–1,239) | 1,170 MiB (1,164–1,198) | -2 % |
| | All processes at one moment | not measured | 2,106 MiB (2,103–2,185) | 2,122 MiB (2,059–2,155) | +1 % |
| Kotlin project on Gradle | Cold, declaration / problems, 9 pairs | 7.8 / 25.6 s, of 2026-12-23 | 6.6 / 24.2 s | 6.8 / 23.2 s | +3 % / -4 % |
| | Warm, declaration, 9 pairs | 13.8 s (12.2–16.7), of 2026-12-23 | 11.2 s (7.2–18.0) | 13.2 s (11.5–16.0) | +18 % |
| | Warm, problems, 9 pairs | 25.4 s (24.1–28.1), of 2026-12-23 | 23.3 s (19.8–30.2) | 24.2 s (22.4–27.9) | +4 % |
| Its Maven twin | Cold, declaration, 9 pairs | 7.3 s (7.1–7.4), of 2026-12-22 | 6.6 s (6.4–8.1) | 6.6 s (6.4–8.0) | 0 % |
| | Cold, problems | 26.2 s (24.9–28.9), of 2026-12-22 | 25.9 s (25.2–26.6) | 25.1 s (24.4–26.0) | -3 % |
| | Warm, declaration | 14.0 s (8.6–16.5), of 2026-12-22 | 10.7 s (10.5–15.7) | 10.8 s (10.6–17.2) | +1 % |
| | Warm, problems | 15.5 s (10.2–17.9), of 2026-12-22 | 21.6 s (21.4–25.6) | 21.7 s (19.8–27.7) | 0 % |
| jadx, imported again | Equal model, until settled | not measured | 141 ms (120–163) | 140 ms (137–142) | -1 % |
| | One dependency more, until settled | not measured | 334 ms (286–396) | 322 ms (288–415) | -4 % |
| dubbo, imported again | Equal model, until settled | not measured | 417 ms (414–515) | 443 ms (418–451) | +6 % |
| | One dependency more, until settled | not measured | 3,243 ms (3,195–3,383) | 3,162 ms (3,156–3,258) | -2 % |

An equal model is given to neither language server; one with a dependency more is given once to each that runs (on dubbo Java's alone).

**More than 10 % worse than the base.** Two figures, both inside the base's own range, and all pairs are counted, the first ones too.

- **Reopening Maven, the first Java navigation**: 7.9 s (6.8–9.0) against 7.1 s (6.9–9.3). No cause was found in the code. What the Java server is given for this project equals the pins made at the base, and its client and
  what publishes the model are the same files. The same code built in a second folder was at times slower still (median 8.8 s). Where the work of other programs was recorded, the time followed it (correlation 0.96, or 0.83 with
  one run of 13.3 s), and the base had slow runs too. In runs with little else going on the difference was 3 %, a split made after the figures were seen: so small an effect of the code is not ruled out. jadx has 8 % in the same measure.
- **The Kotlin project on Gradle, warm, the first declaration**: 13.2 s (11.5–16.0) against 11.2 s (7.2–18.0). The first three pairs gave 35 %, the six after them 3 %.

Three more measures were over 10 % in the first three pairs and are not with more: Maven's cold open, jadx's first Java navigation on reopening, and the cold declaration of the Kotlin project on Maven.

**More than 10 % worse than phase 0.** All of it is in the base too, so it came before the last phase.

- The Kotlin server's memory, and the first problems of a warm start on Maven: phase 0 and the run of 2026-12-22 used kotlin-lsp 271.3588.0, which has expired, and phase 0 used the server's own import. These runs used 271.4960.0 with Wayfarer's model.
  How much is due to which was not separated. The newer server was already seen to be slower to its first problems on a warm start.
- Warm open: 5 to 7 ms more. The cause was not looked for.
- Maven's cold open: 0.3 s more. The cause was not looked for.

**Teardown.** `TeardownMeasurementTests` opens a window, links a Maven build, unlinks it, and does so ten times; its control leaves a link in place in each of six cycles. The importer is real and the language servers are stand-ins. Three
trials, median, now:

| Count | Links that come and go: cycle 2 / 10 / window closed | Links that stay: cycle 2 / 6 / window closed |
| --- | --- | --- |
| Managed memory, KiB | 47,571 / 48,073 / 19,874 | 50,072 / 54,100 / 20,302 |
| Handles | 437 / 439 / 426 | 458 / 499 / 439 |
| Threads | 23 / 23 / 23 | 24 / 24 / 23 |
| Project hosts, and their child processes | 1 / 1 / 0 | 1 / 1 / 0 |
| Folders the hosts serve | 1 / 1 / 0 | 3 / 7 / 0 |
| Import sessions of links | 1 / 1 / 0 | 2 / 6 / 0 |
| Watchers of build files | 0 / 0 / 0 | 2 / 6 / 0 |
| Entries in the state folders | 7 / 7 / 2 | 10 / 14 / 9 |
| Entries in the temporary folders | 4,638 / 4,638 / 4,637 | 4,638 / 4,638 / 4,637 |

No leak was found: with links that come and go every count is level between cycle 2 and 10, but for 2 handles and about 60 KiB a cycle, and the base does much the same (40 KiB). The control shows that the counts see what stays: one session, one
watcher and one state entry a cycle, with about 1 MiB and 10 handles. Its state entries after the close are the links themselves, kept for the next opening. The session of the last unlinked build stays in memory until the window closes, and does not add up.
Hosts, child processes and threads do not rise in the control either, as one host serves all links, so nothing shows that those counts would see a leak.

**To repeat it,** run each command in turn in a checkout of each version, with no other build or test running:

```sh
python3 tools/measure-workspace.py gradle --trials 1       # and maven, and <clones>/jadx
WAYFARER_KOTLIN_MEASURE=gradle WAYFARER_KOTLIN_MEASURE_TRIALS=1 WAYFARER_KOTLIN_MEASURE_ALONE=1 \
  dotnet test tests/WayfarerWanderer.Tests --filter "FullyQualifiedName~.KotlinModelMeasurementTests."   # and maven
WAYFARER_MEASURE_RELOAD=<clones>/jadx WAYFARER_MEASURE_OUT=reload.jsonl \
  dotnet test tests/WayfarerWanderer.Tests --filter FullyQualifiedName~ReloadMeasurementTests            # and dubbo
WAYFARER_MEASURE_TEARDOWN=1 WAYFARER_MEASURE_OUT=teardown.jsonl \
  dotnet test tests/WayfarerWanderer.Tests --filter FullyQualifiedName~TeardownMeasurementTests
```

`ReloadMeasurementTests.cs`, `KotlinModelMeasurementTests.cs` and `TeardownMeasurementTests.cs` can be copied to the older version. The memory of all processes at one moment came from a sampler that is not in the repository.

Windows 11 (26300), Intel i7-8700K, 12 threads, Temurin 24.0.2, JDT LS 1.63.0, kotlin-lsp 271.4960.0; the same fixtures and jadx commit as phase 0.

**Not measured:** Linux and macOS; the app itself, as the test program stands in for it and so takes less memory than the app; evaluations on Maven; the Kotlin server's own import, now that Wayfarer does not use it for Maven and Gradle; ten different
folders linked one after another, as the test links one folder ten times. The memory at one moment is the sum of working sets read about every 110 ms, so pages that processes share are counted in each. Another session's
work on the machine during the runs was not ruled out.

## Classes of other languages for Java

JDT LS compiles Java alone. `LanguageClassBridge` has the project's wrapper compile the main
source sets that hold Kotlin, AspectJ, Groovy or Scala, and copies the classes that were not
compiled of Java (the class's `SourceFile` says) into a folder Wayfarer owns for each set,
which the model then puts on the classpath of that set and of each set that uses it. Test sets
give the classes that a build has left. A set that fails to compile keeps back its own classes
alone. The editor refreshes when the Java server
starts and after each save of such a source, coalescing saves made during a refresh. Each
refresh uses a new folder, so JDT LS reindexes it. Java sees saved Kotlin
changes after the wrapper compile, not unsaved edits. `KotlinClassBridgeTests`
(`WAYFARER_LANGUAGE_ACCEPTANCE=1`) proves Java completes a Kotlin function on Maven
and sees a newly added one after a refresh.

The JetBrains IntelliJ server can serve Java and Kotlin from one model. The
installed, unlicensed 271.2085.0 build did not complete Java on Maven within five
minutes, and Java support there needs a paid licence. The decision (2026-11-19)
is to support both. The first release ships only the open backend above. A later
release (milestone 4) adds a setting that selects the IntelliJ server for
developers with a JetBrains subscription. See "Language backend setting" in the
specification and task 10 of the implementation plan.
