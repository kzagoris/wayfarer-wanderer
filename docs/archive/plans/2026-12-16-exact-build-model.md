# The project model matches the real build

**Goal** Wayfarer's one importer (see `2026-12-16-one-java-importer.md`) reports what each source set's build really uses,
so the editor shows no error the build does not have, and imports and builds that work outside Wayfarer work inside it.
m2e and Buildship stay out.

**Rules** Reproduce each item with a small failing test, fix it, run the related tests, commit it by itself on `main`; the
full suite at the end of each phase. Never hide an error to lower a count. Both sides of the host protocol and its examples
change together. New UI reuses a banner, or goes to the user as mockup pictures first. The clones are never changed to pass.
The stops after phases 1, 2 and 3 were lifted on 2026-12-16: all phases
were done in one go, and pushed at the end.

## Resuming

- Clones: `C:\wayfarer-repos`, shallow, `core.autocrlf=false`, at the commits below. `git clean -xdfq` in one to measure it
  unbuilt.
- JDKs: Temurin 21, 25, 26 and 27 in `~/.jdks`; `JAVA_HOME` is Temurin 24. JDT LS 1.63.0 is in
  `%LOCALAPPDATA%\wayfarer\jdtls\1.63.0`.
- Measure with `RealRepositoryTests` (`WAYFARER_REPOSITORIES`, `WAYFARER_JDTLS_HOME`). `tests.runsettings` ends a run in which no
  test began or ended for ten minutes, so `artifacts/exact-build-model/measure.py` runs the test
  executable itself, one process for each repository. Reports:
  `artifacts/test-results/repositories/`. Logs and kept baselines: `artifacts/exact-build-model/`.

| Repository | Commit |
|---|---|
| keycloak/keycloak | `7e161846a0cc43f0faaaa4e9e3fbf250a5959e48` |
| spring-projects/spring-boot | `910fa6fde2b62ea00964a2a23f2fadb2cf81768f` |
| spring-projects/spring-framework | `02b958fe746bd490a75eb2320188f22152a66c81` |
| elastic/elasticsearch | `4c848d9e15182d018bed56b3b56b353f714b90b5` |
| apache/dubbo | `d10128c627406b2e7a6720231cd0507e2ccd8dee` |
| google/guava | `011f64445d926609603655b9a44214f59f94da4c` |
| halo-dev/halo | `6e04e96a8c12443fd56903983f18f69258834193` |
| skylot/jadx | `63356dd4742b4703e991d12e261ce2eb35bd5a77` |
| iluwatar/java-design-patterns | `4cabb204f240240bea319605a5ffa46ded728001` |
| ReactiveX/RxJava | `29080e73224fe30d7ed23f61189a2ed7bfef36f1` |

## Phase 0: setup and baseline

- [x] JDK 25 installed; .NET, Python, JDK 21 and 26 were there. `core.longpaths` set.
- [x] Wayfarer and its JVM host build at `3659b4b`.
- [x] Clones at their commits.
- [x] Full suite before any change: 1,524 passed, none failed, 62 skipped. The tests keep a state folder of their own, so those
  that need a language server skip unless `WAYFARER_JDTLS_HOME` and `WAYFARER_KOTLIN_LSP_HOME` name one: set both.
- [x] `RealRepositoryTests`: the six missing repositories, and it goes on when the Kotlin step fails.
- [x] Windows baseline, at `3659b4b` with JDT LS 1.63.0 and Wayfarer on Java 26. `JAVA_HOME` was Temurin 26 for every measurement.

### Baseline

Linux figures come from the brief (JDK 21, 25 and 26, Wayfarer on 26). Windows is this plan's own baseline.

| Repository | Linux before / after build | Linux build | Windows before / after build | Windows build | Windows import, first of its kind |
|---|---|---|---|---|---|
| RxJava | 0 / 0 | passes | 0 / 0 | passes | 33 s |
| jadx | 0 / 0 | passes | 0 / 0 | passes | 100 s |
| java-design-patterns | 0 / 0 | passes | 0 / 0 | passes | 43 s |
| halo | 4 / 4 | passes | 4 / 4 | passes | 36 s |
| guava | 24 / 24 | fails | 24 / 24 | fails | 39 s |
| dubbo | 538 / 0 | passes | 538 / 0 | passes | 62 s |
| spring-framework | 42 / 42 | passes | 42 / 42 | passes | 524 s, 107 s again |
| spring-boot | 181 / 136 | fails | 181 / 0 | fails | 1,229 s, 181 s again |
| keycloak | 762 / 452 | fails | 762 / 452 | fails | failed once, 384 s again |
| elasticsearch, 1 GB heap | 560 / – (out of memory, incomplete) | fails | 559 / not measured (as on Linux) | not measured | 803 s |

The first imports download the build's dependencies. spring-boot's 0 is no fault of the count: the failing build got as far as
the gRPC classes its errors miss. keycloak's first import ended with "the JVM project host stopped answering for 15 seconds"
while Maven filled its repository, and did not do so again.

elasticsearch on Linux, not built, by the Java server's heap (the 6 GB run also had 1.1's fix):

| | 1 GB | 6 GB |
|---|---|---|
| Out-of-memory errors | yes | none |
| Files with any diagnostic | 1,455 | 11,202 |
| Java errors | 560 | 3,888 |
| Peak server memory | 1.6 GB | 4.0 GB |
| Time | 6.5 min, incomplete | still busy at 40 min, when stopped |

3,888 is a snapshot of a server still working, not a final count.

## Phase 1: small, high-value fixes

- [x] **1.1** JDK before the jars in `WorkspaceModel.configure`. Modular projects still resolve. *Proven.*
- [x] **1.2** JDK homes to Gradle through `ORG_GRADLE_PROJECT_org.gradle.java.installations.paths`, with the inherited
  environment kept for the Tooling API. A Gradle the build starts itself sees them too. On Linux
  and macOS the wrapper also gets `-Dorg.gradle.project.…`, as dash drops a variable with a dot in its name. *Proven on 8.9 and
  9.9.4.*
- [x] **1.3** Java server memory. *Proven: with 6 GB the out-of-memory errors stop.*
  - [x] Heap from the number of source sets and the machine's memory; small projects keep 1 GB; the whole process well under
    `HelperWatchdog.Bound`, whose comment is updated. 1 GB up to 200 sets, 5 MB for each more, at most three fifths of the bound (`JavaServerHeap`).
  - [x] An `OutOfMemoryError` is fatal: one restart with more memory where there is room, else the user is told. Never a loop: after the
    second, only a restart asked for starts the server again.
  - [x] A cap for the project host: 512 MB, under which elasticsearch imports (543 modules, 201 s).
  - [x] *Answered: no loop.* Eclipse's one "Java indexing" thread reads and parses the whole source tree, about 24 of its 47
    processor minutes here; the server settled after about 28 minutes the first time, 16 in the last run, and then rested. Why the server still uses over one core after 40 minutes on elasticsearch (slow compiling, a repeating
    build loop, something else). Report the finding before designing any fix.
- [x] **1.4** A typed `missing-jdk` failure, carried to `ProjectHostFailed` and `ShowMissingJdks`; the import retries after the
  download. *Proven.*
- [x] **1.5** `.sdkmanrc`, `.tool-versions` and `.java-version` as a requirement, after this machine's choice and
  `.wayfarer/project.json`, before `JAVA_HOME`. The same JDK for import, build, test and run. *Proven.*
- [x] **1.6** `getEditableBuilds()`, so `buildSrc` is imported; a fallback for older Gradle; no build twice. *Proven.*
- [x] **1.7** Generated sources that already exist.
  - [x] An `-s` folder that has sources in it is a generated source root, and JDT then runs no processor for that set: each
    generated type comes from one place. *Confirmed on elasticsearch's `x-pack/plugin/esql` and
    `x-pack/plugin/esql/compute`: no error in either `-s` folder.*
  - [x] Fixture: a processor that names its package by `elements.getPackageOf(type).toString()`. JDT's text starts with
    `package `, which it then rejects as a package name, so the classes are missing; this is how esql's processor fails.
    Over 1,300 of the 3,888 errors are in esql's main sources and their generated code, not all proven to come from this.
  - [x] A missing or empty `-s` folder: JDT runs the processor itself, as for any set, since its types are then the only ones.
    Once a build writes to the folder, the folder is the source and the processor stops. A processor that works in javac alone
    leaves its types missing until then.
  - [x] `GeneratedRoots.RootOf` by package declaration and folder, not by `.class` files. *Proven.* Left out: a file the set
    also has in its own sources, and one a later compile passed over (a plugin's samples, which would be false errors).
  - [x] Roots refreshed after a run, a test or a terminal build: the window's file watcher already told the Java server, which
    now knows a generated folder that it has no project folder for. *Proven.*
- [x] **1.8** Smaller items.
  - [x] Offer the pinned JDT LS when the only one found is older, in the Java notice. Not for one chosen in Settings.
  - [x] `--mcp` reads the JDK table without writing the user's state.
  - [x] Kotlin classes and Java project in the build's classpath order. *Confirmed:* spring-boot-docs has 413 classes in both
    languages under one name, which its Java tests use.
  - [x] `--add-exports` on the entry that supplies the module: *no change made.* A test shows that Eclipse's compiler opens
    another project's and a jar's package with the argument on the JDK's entry; the test stays.
  - [x] Launcher shims resolve to the real JDK home in `build-jvm-host.py` and `JdkRegistry.OnPath`.
- [x] Not measured by itself: the later phases had replaced its code. The results below are of all phases.

**Expected:** keycloak about 1 after a build; spring-boot 0 to 2 and its build passes; elasticsearch's build does not fail on
the deprecation warning. No repository gets worse, with one exception: elasticsearch may pass its 560, as far more of it is
compiled. Compare it with 3,888, and only between runs that finished or were stopped after the same time. Many of its errors
stay until phase 2 (`BitMixer`, `OptionParser` "not accessible" or missing, which fits the module path problem).

## Phase 2: the source set becomes the unit of the model

Reading the model resolves and runs no more of the build than today. Old snapshots load or are imported again cleanly.

- [x] JDK with its vendor per source set (Gradle: each `JavaCompile`'s `javaCompiler`; Maven: the execution's `jdkToolchain`).
  Gradle is not asked where its answer could be a download: a release above the project's own JDK, that none of the JDKs it was
  told of has. The set then has its module's JDK.
- [x] The module path a build gives itself (`--module-path`), read from the compile's arguments. Without one each build tool's own
  rule: a jar that names itself, and on Maven one that `module-info.java` requires by the name its file gives it.
- [x] Preview below the newest Java: such a set is read at JDT's newest level with preview on, over its own JDK's classes. Preview
  API alone was no error before. Known limit: syntax newer than the set's Java passes in the editor, and a preview feature since
  withdrawn (string templates) is an error still.
- [x] Suite, measurement, docs: with all phases, below.

## Phase 3: generated sources and other languages

- [x] **3.1** `GeneratedSources`: each folder with its producers (Gradle's tasks from the set's build dependencies; Maven's goals by the
  phase their plugin gives them, read from the local repository or the plugin's own module) and its state, read off the disk. The
  notice shows only while the Java server misses a type of a set that uses missing sources, in the existing notice card. It runs
  Gradle's producing tasks, or Maven as far as compiling the modules takes.
- [x] **3.2** `LanguageClassBridge`, per source set, by the class's own `SourceFile`. Main sets are compiled at the start as Kotlin's
  were; test sets give the classes a build has left. A set that does not compile keeps back its own classes alone.
- [x] Suite, measurement, docs: with all phases, below.

## Phase 4: builds and imports that survive one failure

- [x] **4.1** `MavenBuildPlan`: `process-classes`, `test-compile` for a sibling's test jar, `package -DskipTests` for any other file.
- [x] **4.2** Partial imports. *The brief's way does not work:* on Gradle 9.7.1 `BuildController.fetch` gives no model of any project once
  one fails to configure ("The build could not be configured"). Instead the project that failed is left unconfigured by
  Wayfarer's init script and the rest is asked for again, on every Gradle. Maven's own results already hold the modules that
  stand. A module that fails keeps the model of the last import, so a build file half edited takes no code from the editor. Still
  whole failures: the settings, the root project, and more than ten projects.
- [x] **4.3** `BuildController.run`: spring-boot's import is 34 to 39 s in place of 83 to 87 s, with an identical model (seven runs of
  each). The host of `3659b4b` takes 85 s, so phase 2's questions cost nothing.

## Phase 5: last

- [x] **5.1** JDT LS 1.64.0 pinned. The javac check is proposed below, not built.
- [x] **5.2** Kotlin server measured; findings and options below. Nothing redesigned.
- [x] **5.3** Maven profiles on Project Structure's Project page, kept in `.wayfarer/project.json`; the status bar says "Not in the build"
  for a source file no module has, and points to the profiles where some are off.

### Proposal: ask the module's own javac about Eclipse's errors

What is left in guava, halo, keycloak and elasticsearch is code javac takes and Eclipse's compiler does not.

- **When:** after the Java server settles, for files with errors alone, one source set at a time, in a trusted project. Not while
  typing: the file as saved.
- **How:** a small helper on the set's JDK calls `javax.tools.JavaCompiler` with the set's own settings (release, module path, exports),
  `-proc:none` with the generated sources on the source path, `-implicit:none`, and `analyze()` only, so nothing is written.
- **What it changes:** an error of Eclipse's on a line where javac has none becomes a warning that says so: "Eclipse's compiler
  reports this; javac does not". It is never hidden, and stays in the Problems window. Where javac fails for want of a class, or
  does not finish, every error stays as it is.
- **Cost:** a JVM with the set's classpath, some seconds for each set. Results are kept by the file's and classpath's stamps.
- **Risk:** a set javac cannot compile by itself (a generator not run) would confirm nothing; then nothing is lowered.

### Findings: the Kotlin server

kotlin-lsp 271.3588.0, Windows, 2026-12-17, nothing else running. "Useful" is the first Go to Declaration from an import that finds the
type; asked every 20 s.

| | Server up | Its own Gradle import | Useful after start |
|---|---|---|---|
| jadx | 4 s | 18 s | between 26 and 47 s |
| spring-framework | 4 s | 121 s | between 126 and 147 s |
| spring-boot | 4 s | not done after 160 s | not within 160 s |

- **Proven:** the server imports the build itself, in full, at every start ("the import cycle imports every target: the reload asks for
  every target"), even right after loading its own cached model. Wayfarer has just done the same work.
- **Proven:** until that ends it answers at once, with nothing: no declaration, no completion. This version did not time out here.
- **Seen:** its import runs in Gradle daemons of its own, beside Wayfarer's import, the class bridge's compile and a build. It tells
  Gradle of the JDKs by `-Porg.gradle.java.installations.paths`, which fails elasticsearch as it did for Wayfarer.
- **Not reproduced:** the two-minute timeouts and eight minutes to ready seen on Linux. The likely reading is the import above
  competing with the other three for the same build's locks and processors; that is not shown.

Options, none built:

1. *Say it.* The status bar shows "Importing…" for Kotlin until the first useful answer, and completion says why it is empty. Small.
2. *Take turns.* Start the server only once Wayfarer's import and the class bridge's compile are done. Small; shortens nothing by itself.
3. *Give it the model.* The server has a `json` build tool beside Maven and Gradle (`WorkspaceData`), so Wayfarer could write its own
   import for it and the second import would go. The largest gain and the only one that removes the cause; the format is JetBrains'
   and not settled, and where the file must lie has to be found out first. Recommended as the next investigation, after 1.

## Results

2026-12-17, Windows, all phases, JDT LS 1.64.0, the code as pushed. Full suite with `WAYFARER_LANGUAGE_ACCEPTANCE=1`: 1,632 tests, none failed, 39
skipped (other systems, debug acceptance, release packages).

| Repository | Errors at `3659b4b`, before / after build | Build | Errors now, before / after build | Build now | Import now |
|---|---|---|---|---|---|
| RxJava | 0 / 0 | passes | 0 / 0 | passes | 18 s |
| jadx | 0 / 0 | passes | 0 / 0 | passes | 35 s |
| java-design-patterns | 0 / 0 | passes | 0 / 0 | passes | 33 s |
| halo | 4 / 4 | passes | 2 / 2 | passes | 23 s |
| guava | 24 / 24 | fails | 24 / 24 | passes | 26 s |
| dubbo | 538 / 0 | passes | 538 / 0 | passes | 47 s |
| spring-framework | 42 / 42 | passes | 0 / 0 | passes | 58 s |
| spring-boot | 181 / 0 | fails | 171 / 0 | passes | 111 s |
| keycloak | 762 / 452 | fails | 311 / 1 | passes | 116 s |
| elasticsearch | 559, out of memory | not measured | 2,985 / 607 | passes | 201 s |

What is left before a build is the sources the build generates, which the notice offers to make. elasticsearch's 2,985 is a whole
count, to be held against the 3,888 that the unfinished run on Linux had.

Left in elasticsearch after its build:

- About 170 "Access restriction" and missing-type errors around `X509Credential`: `es-opensaml-security-api` is a shaded jar of a project that
  has Java of its own too, and the model gives its users that Java and not the libraries shaded in with it.
- 88 in `compute`'s `generated-src/org/elasticsearch/xpack`, whose files declare another package than their folder.
- JMH's generated classes, and errors of Eclipse's type inference.

What a set's dependencies are compiled with and keep to themselves is given to the Java server as closed entries: without hppc, which
elasticsearch's server keeps to itself, Eclipse's compiler left off in the middle of x-pack's core, and 5,456 errors were of the classes
it had not written.

## Decisions and findings

- 2026-12-16: `-s` folders. `getPackageOf(type).toString()` fails in JDT as reported ("Invalid name specified: package a"), shown by a
  fixture.
- 2026-12-16: a JDK manager's file names a release and a vendor; the exact update is not held to.
- 2026-12-16: `tools/build-jvm-host.py --test` cannot pass on Windows, before this work or after: the Compose previewer's test
  dependencies are locked to the Linux artifact.
- 2026-12-16: the Linux elasticsearch run with a 6 GB heap proved 1.3's cause and fix, and added the esql processor to 1.7.
