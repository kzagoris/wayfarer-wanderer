# To do

Work left for later, each with what it needs.

## Avalonia: shaping with a disposed typeface kills the process

**Status:** avoided in the tests (since 2026-11-29, `tests/WayfarerWanderer.Tests/WindowsCloseWithTheirTest.cs`); not
reported to Avalonia yet.

On Avalonia 12.2.0 the test host died in about half of full runs with an access violation in HarfBuzz's
`hb_shape_full`, under `CodeEditor.PrepareFrame`. Avalonia's headless session gives each test its own `FontManager` and
disposes it, and so every `GlyphTypeface`, as the test ends. Up to 12.1.6 `GlyphTypeface.Dispose` let go of the Skia
typeface only. From 12.2.0 it also disposes its HarfBuzz font and face. HarfBuzzSharp then sets the handle to zero, so
`HarfBuzzTextShaper` passes a null font to `hb_shape_full`. Two things shaped with an earlier test's typefaces:

- An `EditorWindow` with a folder open: `CloseSession` cancels the close until the session has stopped. A test's
  `window.Close()` left it open, and its late close laid it out during a later test
  (`EditorWindowTests.BuildCurrentModuleCompilesAnIntelliJModuleAndShowsOutput`, caught by `WelcomeTests`).
- An editor frame asked for in a test's last moments. The session's teardown (`EnsureIsolatedApplication`) disposes
  the font manager before `Dispatcher.ResetForUnitTests` runs what is still queued.

The app never disposes its font manager while it runs, so it can't reach this.

To make it fail loudly instead of crashing, report to Avalonia that shaping with a disposed typeface should throw
`ObjectDisposedException`, and that the teardown should run the queue before it disposes the font manager. The test
attribute stays either way: a test's windows should end with it.

## New Project: Spring Boot is unsupported

**Status:** not offered in the New Project dialog (since 2026-11-21).

The dialog lists Java and Kotlin only. `ProjectGenerator` still has the Spring Boot starter (`NewProjectKind.SpringBoot`,
Maven or Gradle, Java or Kotlin) and its tests, but nothing in the UI reaches it.

To bring it back as IntelliJ's Spring Boot generator does (screenshot reference: IntelliJ › New Project › Generators ›
Spring Boot):

- Its own page in the dialog under a **Generators** heading, apart from the plain **New Project** families.
- Fields: Server URL (start.spring.io), Name, Location, Language (Java / Kotlin / Groovy), Type (Gradle - Groovy,
  Gradle - Kotlin, Maven), Group, Artifact, Package name, JDK, Java version, Packaging (Jar / War), Configuration
  (Properties / YAML).
- A **Next** step for choosing the Spring Boot version and dependencies, instead of Create on the first page.
- Decide whether the starter comes from start.spring.io (network, the person's choice of dependencies) or stays the
  bundled template (offline, fixed dependencies).
- Re-add the family in `StarterFamily.All` (`src/WayfarerWanderer.App/NewProjectDialog.cs`) and the dialog tests.

## New Project: closer to IntelliJ

- Build system as segmented buttons (IntelliJ / Maven / Gradle) instead of a drop-down.
- An "Add sample code" check box. ("Create Git repository" came with Passenger v0.4.6: `RepositoryFiles`.)
- A one-click "Download <vendor> <version>" row at the top of the JDK drop-down, as IntelliJ shows for the newest JDK
  (needs a catalogue call when the dialog opens).
- A `<No JDK>` choice.
- An IntelliJ build for Kotlin projects (IntelliJ offers it; Wayfarer's Kotlin family has Gradle and Maven only).

## Status bar: the inspection widget

**Status:** missing (since 2026-11-22). The status bar has the path, the caret, the line separator, the encoding, the
indentation, the language with its server's state and the read-only lock (`EditorWindow.StatusBar.cs`), but not
Passenger's ✓ / IntelliJ's error and warning counts.

It needs the language servers' diagnostics first:

- `JvmLanguageClient` ignores `textDocument/publishDiagnostics`; keep each file's latest list and raise a change.
- Draw them in the editor (squiggles, the error stripe) as Passenger's `CodeEditor` already can.
- A Problems tool window (`ToolWindowIds.Problems` is reserved) listing them per file.
- Then the widget: the shown file's errors and warnings, a click opening Problems, as Passenger's `AnalysisButton`.

## Maven library sources reach IntelliJ, not Wayfarer's editor

**Status:** partial (since 2026-11-29). Add from Maven… fetches a library's `-sources` and `-javadoc` jars into the
local repository and lists them in `.idea/libraries/*.xml` as IntelliJ does (`MavenCentral.cs`, `IdeaProjectWriter`),
so IntelliJ shows them. Wayfarer's own Go to Declaration into such a library still finds no source.

It needs:

- `IdeaPlatform.ReadLibraries` and `HostLibrary` to carry a library's `SOURCES` roots, and the host to resolve them as it
  resolves `CLASSES` (`RepositoryLibraries.java`, the `sources` classifier).
- The classpath sent to JDT LS to attach them (a source attachment per jar).
- The import to fetch a listed sources jar that is missing, as it fetches the classes, so a project opened on another
  machine has them too.
