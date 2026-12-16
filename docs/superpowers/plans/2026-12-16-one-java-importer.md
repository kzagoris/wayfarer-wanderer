# One importer for Java

**Goal** JDT LS builds its projects from Wayfarer's own `WorkspaceSnapshot`. m2e and Buildship no longer import anything,
so the editor cannot disagree with the build because a second importer read it differently.

**Reviewed** by Codex (`gpt-6.2-astra`, high) and approved 2026-12-16. The choices below were tried in a throwaway
extension on JDT LS 1.63.0 and 1.57.0.

## Design

- **No stock import.** The client sends `extendedClientCapabilities.skipProjectConfiguration`, so JDT LS imports nothing
  itself. Without it, an extension that fails to load leaves the Eclipse importer to open a committed `.project`: it
  rewrote that file and compiled into `target/classes` in the trial.
- **One Eclipse project per source set**, in JDT LS's own workspace, its source roots linked folders. Metadata, classes
  and annotation processor output cannot reach the user's tree; build tools allow no cycle between source sets, so there
  is none between projects; main code cannot see tests. A set with no source root on disk gets no project.
- **One command, `wayfarer.applyWorkspaceModel`**, after a start, a reimport, a Kotlin compile and a build. Its argument
  is a file beside the JDT LS workspace: the snapshot, the Kotlin class folders and the generated source roots.
  - A start waits for `ServiceReady` (before it JDT LS removes the Java nature of a project with no `.classpath` yet),
    applies the model, and only then is the client ready and any file opened.
  - Each written file has a revision of its own: a Kotlin compile or a build changes it within one snapshot generation.
    The revision is checked under the workspace rule, and projects are removed only once the rest is applied.
  - A snapshot that arrives while the server starts is applied as it registers.
  - A failed import writes and sends nothing, so the last good model stays.
  - It answers with each source set's project, problems and counts. That replaces `java.project.getSettings` by module
    root, which a private project does not answer, and most of `JdtImportHealth`'s reading of Buildship's log.
- **`WayfarerBuildSupport`** (order 100, by project nature) keeps the projects when JDT LS cleans its workspace, passes
  on file changes and discovers library sources.
- **An extension that cannot load** is an import problem said as such. Nothing falls back to m2e or Buildship.

## What the model gains

- Compiler settings of each source set, from the execution that compiles it: source, target, release, preview,
  `-parameters`, encoding, includes and excludes, `--add-exports`/`--add-reads`/`--add-modules`, processing mode.
  - Maven: from the effective model (`default-compile`, `default-testCompile`, raw `compilerArgs`), not a calculated
    execution plan, which downloads plugins as it imports. A second compile of the same folder is left out.
  - Gradle: from the set's `JavaCompile` task.
- The JDK that compiles it, registered by its home. The JRE container always carries an open access rule: without it
  `com.sun.net.httpserver` is an error at `--release 8`, which javac accepts; `sun.misc.Unsafe` stays one, as in javac.
- Runtime-only dependencies, as restricted entries: Eclipse's compiler needs types javac does not, and using one
  directly is an error.
- Annotation processors (never Lombok, which is the server's agent, nor javac plugins such as Error Prone). Each source
  set takes generated types from one place, JDT's own processing or the build's folder, never both.
- Module path or classpath, from the files the main compile includes: guava-testlib's `module-info.java` is excluded.
- Source jars beside the jar, in `.m2` and in Gradle's cache; others on demand.
- Exact generated roots (`generated-sources/protobuf/java`, not `protobuf`), and which source set an output folder named
  on another module's classpath belongs to (jadx-gui's tests on jadx-core's).
- One owner for a source folder that two source sets share: JDT LS picks a file's project by path length alone.

## Order

- [ ] Measure the four repositories with today's importers (`RealRepositoryTests`).
- [ ] Extend the host model and the snapshot, with tests at both ends.
- [ ] Add the command and build support beside the old path, behind a switch.
- [ ] Prove processors, modules, Lombok, Kotlin, generated sources, outside file changes and recovery on both servers.
- [ ] Switch Maven, Gradle and IntelliJ projects, each once its acceptance tests pass.
- [ ] Remove the old handlers, the switch and the workspaces kept from before; update `docs/validation/jvm-backends.md`.
- [ ] Run the full suites and the four repositories.

## Targets

jadx 0 errors, java-design-patterns 0, guava only where Eclipse's compiler differs from javac, dubbo 0 after a build.
