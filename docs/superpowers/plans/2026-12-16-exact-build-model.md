# The project model matches the real build

**Goal** Wayfarer's one importer (see `2026-12-16-one-java-importer.md`) reports what each source set's build really uses,
so the editor shows no error the build does not have, and imports and builds that work outside Wayfarer work inside it.
m2e and Buildship stay out.

**Rules** Reproduce each item with a small failing test, fix it, run the related tests, commit it by itself on `main`; the
full suite at the end of each phase. Never hide an error to lower a count. Both sides of the host protocol and its examples
change together. New UI reuses a banner, or goes to the user as mockup pictures first. The clones are never changed to pass.
Nothing is pushed until asked. Stop and report after phases 1, 2 and 3.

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
- [ ] Windows baseline.

### Baseline

Linux figures come from the brief (JDK 21, 25 and 26, Wayfarer on 26). Windows is this plan's own baseline.

| Repository | Linux before / after build | Linux build | Windows before / after build | Windows build | Import |
|---|---|---|---|---|---|
| RxJava | 0 / 0 | passes | | | |
| jadx | 0 / 0 | passes | | | |
| java-design-patterns | 0 / 0 | passes | | | |
| dubbo | 538 / 0 | passes | | | |
| halo | 4 / 4 | passes | | | |
| guava | 24 / 24 | fails | | | |
| spring-framework | 42 / 42 | passes | | | |
| spring-boot | 181 / 136 | fails | | | |
| keycloak | 762 / 452 | fails | | | |
| elasticsearch, 1 GB heap | 560 / – (out of memory, incomplete) | fails | | | |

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
- [ ] **1.3** Java server memory. *Proven: with 6 GB the out-of-memory errors stop.*
  - [x] Heap from the number of source sets and the machine's memory; small projects keep 1 GB; the whole process well under
    `HelperWatchdog.Bound`, whose comment is updated. 1 GB up to 200 sets, 5 MB for each more, at most three fifths of the bound (`JavaServerHeap`).
  - [x] An `OutOfMemoryError` is fatal: one restart with more memory where there is room, else the user is told. Never a loop: after the
    second, only a restart asked for starts the server again.
  - [ ] A cap for the project host: 512 MB set; still to be checked on elasticsearch.
  - [ ] Open question: why the server still uses over one core after 40 minutes on elasticsearch (slow compiling, a repeating
    build loop, something else). Report the finding before designing any fix.
- [x] **1.4** A typed `missing-jdk` failure, carried to `ProjectHostFailed` and `ShowMissingJdks`; the import retries after the
  download. *Proven.*
- [x] **1.5** `.sdkmanrc`, `.tool-versions` and `.java-version` as a requirement, after this machine's choice and
  `.wayfarer/project.json`, before `JAVA_HOME`. The same JDK for import, build, test and run. *Proven.*
- [x] **1.6** `getEditableBuilds()`, so `buildSrc` is imported; a fallback for older Gradle; no build twice. *Proven.*
- [ ] **1.7** Generated sources that already exist.
  - [x] An `-s` folder that has sources in it is a generated source root, and JDT then runs no processor for that set: each
    generated type comes from one place. *Likely; to confirm on elasticsearch's `x-pack/plugin/esql` and
    `x-pack/plugin/esql/compute`.*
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
- [ ] **1.8** Smaller items.
  - [x] Offer the pinned JDT LS when the only one found is older, in the Java notice. Not for one chosen in Settings.
  - [x] `--mcp` reads the JDK table without writing the user's state.
  - [x] Kotlin classes and Java project in the build's classpath order. *Confirmed:* spring-boot-docs has 413 classes in both
    languages under one name, which its Java tests use.
  - [x] `--add-exports` on the entry that supplies the module: *no change made.* A test shows that Eclipse's compiler opens
    another project's and a jar's package with the argument on the JDK's entry; the test stays.
  - [x] Launcher shims resolve to the real JDK home in `build-jvm-host.py` and `JdkRegistry.OnPath`.
- [ ] Full suite, every repository measured again, README and `docs/validation/jvm-backends.md`, report.

**Expected:** keycloak about 1 after a build; spring-boot 0 to 2 and its build passes; elasticsearch's build does not fail on
the deprecation warning. No repository gets worse, with one exception: elasticsearch may pass its 560, as far more of it is
compiled. Compare it with 3,888, and only between runs that finished or were stopped after the same time. Many of its errors
stay until phase 2 (`BitMixer`, `OptionParser` "not accessible" or missing, which fits the module path problem).

## Phase 2: the source set becomes the unit of the model

Reading the model resolves and runs no more of the build than today. Old snapshots load or are imported again cleanly.

- [ ] JDK with its vendor per source set (Gradle: each `JavaCompile`'s `javaCompiler`; Maven: the execution or toolchain).
- [ ] Module path and classpath separately, as the build computed them, not guessed by `Jars.Read(path).Named`.
- [ ] Preview below the newest Java: find out what JDT allows first; a known limit if nothing clean exists.
- [ ] Suite, measurement, docs, report.

## Phase 3: generated sources and other languages

- [ ] **3.1** Generated roots with path, producer and state; a notice with an action to generate them, in a trusted project and
  only when asked; a failed generator never fails the import.
- [ ] **3.2** One contract for classes from Kotlin, AspectJ, Groovy and Scala, per source set; one failing module loses only its own.
- [ ] Suite, measurement, docs, report.

## Phase 4: builds and imports that survive one failure

- [ ] **4.1** The lowest Maven phase that satisfies sibling dependencies by type and classifier. Build never runs tests.
- [ ] **4.2** Partial imports with typed problems (`BuildController.fetch` from Gradle 9.3, with a fallback).
- [ ] **4.3** `BuildController.run` where the project allows parallel work; kept only for a clear gain on spring-boot.

## Phase 5: last

- [ ] **5.1** JDT LS 1.64.0; propose, not build, a javac check for errors Eclipse's compiler alone reports.
- [ ] **5.2** Kotlin server: measure and give options only.
- [ ] **5.3** See and enable Maven profiles; mark files no module owns.

## Decisions and findings

- 2026-12-16: the Linux elasticsearch run with a 6 GB heap proved 1.3's cause and fix, and added the esql processor to 1.7.
