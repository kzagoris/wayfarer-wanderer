# Development

Wayfarer builds on
[Passenger](https://github.com/Zaneris/passenger)'s editor and libraries, copied
into `vendor/passenger` (see [Passenger copy](#passenger-copy)). The window
itself is Wayfarer's own: the shell pieces it took from Passenger live in
`src/WayfarerWanderer.App/Shell/`, each file headed with the Passenger file it
came from. Wayfarer references only Passenger.Core, Text, Editor, Dap, Terminal
and Vcs, never Passenger.App. Install the .NET SDK named in `global.json` and
Python 3, then build from a clone in its own directory.

For quick agent rules, invariants, and orchestration workflows, see [`AGENTS.md`](../AGENTS.md).

```sh
git clone https://github.com/kzagoris/wayfarer-wanderer.git
cd wayfarer-wanderer
dotnet --version
dotnet restore WayfarerWanderer.slnx --locked-mode --configfile vendor/passenger/nuget.config
dotnet build WayfarerWanderer.slnx -c Debug --no-restore
rm -f artifacts/test-results/editorhost.trx
dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build --filter FullyQualifiedName~EditorHostTests \
  --logger 'trx;LogFileName=editorhost.trx' --results-directory artifacts/test-results
python3 tools/check-trx.py artifacts/test-results/editorhost.trx \
  WayfarerWanderer.Tests.EditorHostTests.TypingThenUndoRestoresTextAndCaret \
  WayfarerWanderer.Tests.EditorHostTests.PasteShortcutUsesWindowClipboard
```

## What's New media

After the Debug build, run these commands from the repository root with Pillow installed.
The first command alone regenerates the bundled screenshots and needs no video tools.
For clips, put FFmpeg with libx264 and ffprobe on PATH.

```sh
python3 tools/release-media.py --no-build
python3 tools/test_release_media.py
python3 tools/release-media.py --videos --no-build
media="$PWD/artifacts/release-media/0.6.3"
WAYFARER_VIDEO_PREVIEW="$media" WAYFARER_RELEASE_PICTURES="$media" \
  dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build \
  --filter 'FullyQualifiedName~ReleaseVideoTests|FullyQualifiedName~BundledHighlights'
```

For 0.6.3 inspect both MP4s, the injected previews (`wide.png`, `narrow-video.png`, `enlarged.png`)
and the bundled page (`overview.png`, `narrow.png`).
Check the selected method, the caret on Square, the Find Action results and the final Git and Find
rows. Look for clipped text, notifications and local paths. Quick fixes has only a poster.

The optional `video` field names a silent MP4. Each headless scenario supplies five views,
two seconds each with four seconds for the result. The generator checks the single H.264
stream, 720 × 200 dimensions, 8 to 15 second duration and 1 MiB per asset limit.
It writes the same views to a lossless `.frames.webp` strip. The IDE plays that strip with
Avalonia on Windows, Linux and macOS. This supports these timed demonstrations only.
It avoids relying on system H.264 codecs or adding native player binaries and their
licensing obligations to each installer. FFmpeg and libx264 stay on the generation machine.

The IDE offers playback only when the bundled manifest includes the verified strip's
`framesSha256` printed by the generator. Leave it out for the unpublished 0.6.3 demos.
Play requests the strip under the matching GitHub release tag, with a ten-second timeout
and a digest check before decoding. Offline readers keep the local WebP and text.
Phase 3 covers publishing the assets, CI verification and reuse outside the IDE.

## Passenger copy

`vendor/passenger` is an ordinary folder of Wayfarer's history, not a
submodule. It keeps only the parts of
[Passenger](https://github.com/Zaneris/passenger) that Wayfarer's build uses:
the Core, Text, Editor, Dap, Terminal, Vcs and Analyzers projects, the four
theme files Editor reads from Passenger.App, the TextMate grammars Wayfarer
embeds, and the licences and root build files.
[`vendor/passenger.json`](../vendor/passenger.json) names the upstream commit it
was copied from and the paths it keeps. Nothing is pushed back to Passenger.
Wayfarer's own changes to the copy are edited and committed in place.

```sh
python3 tools/import-passenger.py status        # Wayfarer's changes against upstream
python3 tools/import-passenger.py diff [PATH]   # the same as a diff
python3 tools/import-passenger.py update        # bring in upstream main (or: update v0.5.0)
```

`update` fetches upstream into `artifacts/passenger-upstream.git` and copies
upstream's changes to kept paths. Files Wayfarer never changed are taken as they
are. Files Wayfarer changed are three-way merged, and any conflict is left with
markers and listed. Afterwards run
`dotnet restore WayfarerWanderer.slnx --force-evaluate --configfile vendor/passenger/nuget.config`
to refresh the lock files, then build, test and commit. After editing the keep
rules, `prune` deletes what they no longer keep and `fill` copies in what they
now keep, such as a Passenger project Wayfarer starts to reference.

See [`passenger-triage.md`](passenger-triage.md) for the sync ledger of ported,
deferred, and intentionally declined Passenger items.

### Shell copies

`update` never touches the shell files Wayfarer adapted by hand from
Passenger.App (`src/WayfarerWanderer.App/Shell/` and a few files beside it).
Each starts with a stamp naming the upstream commit and the file(s) it was
copied from, such as
`// From Passenger 2044e49b src/Passenger.App/ActionButtons.cs, MIT ...`.
`copies` lists the files whose originals upstream has changed since their
stamp. By default it compares them with the copy's recorded commit, so it shows
what a finished `update` left behind. It reads the mirror as it is, and
`--fetch` refreshes the mirror first.

```sh
python3 tools/import-passenger.py copies [--to v0.5.0]          # files behind, largest change first
python3 tools/import-passenger.py copies --diff FILE [--to REF]  # upstream's change to FILE's originals
python3 tools/import-passenger.py copies --restamp FILE [--to REF]
```

To port a file, take the largest one in the list and read its `--diff`, which
shows upstream's change from the file's stamp to the target. Carry over what
applies to Wayfarer, build and test, then run `--restamp` with the same `--to`.
That moves the file's stamp to the target, leaving the rest of the header and
the line endings as they were, and drops the file from the list. When upstream
renamed or deleted an origin, the listing says so, and `--restamp` reminds you
to correct the stamp's path by hand. `--json` prints the listing as JSON.

### No "Passenger" in the window

Wayfarer never shows the word "Passenger". `NoPassengerInUiTests` reads every
string literal in Wayfarer's projects and in the vendored libraries they
reference, and fails on any that says it. Comments, namespaces, provenance
headers and resource keys such as `Passenger.Panel` don't count. The few
literals that name Passenger without showing it, such as the default
`Product.Name` and the look ID that old settings kept, are listed in the test
with a reason. The test also fails when one of those listed literals is gone.
`WelcomeTests` render the Welcome screen, the first start and Settings
headlessly and check that they say "Wayfarer Wanderer".

After an `update`, run the tests. Fix any upstream text the scan lists with
`Product.Name` (which `EditorApplication.Identify` sets to Wayfarer Wanderer) or
neutral words, editing `vendor/passenger` in place. Add a literal to the test's
list only when no one sees it.

## Split editor ownership

[`EditorSplits`](../src/WayfarerWanderer.App/Shell/Editors/EditorSplits.cs) owns the split tree and
its active group. Each leaf owns one `CodeEditor` for its lifetime, along with its tab strip, find and
navigation bars, gutter columns and file previews. Changing tabs binds a file to that editor. Changing
focus selects a group and updates window context without rebinding the buffer or moving the editor.
[`EditorWindow.Splits`](../src/WayfarerWanderer.App/EditorWindow.Splits.cs) coordinates those transitions.

- **Per file.** The window's document map owns one `OpenDocument` per open file. Every view shares its
  text, undo history, dirty state, highlighting and decorations (including folds). A split adds a tab
  referencing that document. Closing the last tab ends the document's lifetime with the language server.
- **Per view.** The live editor owns selections and scroll. `EditorTabs.Keep` saves them before a tab
  switch. Each strip maps its hidden selections through subsequent edits and drops the entry on removal.
  When groups join, a tab already present in the surviving group retains its own view.
- **Per window.** Commands resolve `Editor` through `splits.Active`. Capture the originating editor and
  document before awaiting a contextual result and check `Shows` on return, alongside any version,
  workspace and cancellation checks. Two groups can have the same path and document at different carets.
  Only one designer of each kind runs per window. The active matching group has priority.

Register events once during setup with `ForEachEditor` or `ForEachGroup`. These hooks run immediately
and for future groups. For one-time updates such as applying settings, iterate `splits.Groups` directly
to avoid retaining a new hook on every change. `Retire` transfers shared designers and removes focus
references. `EditorGroup.Release` detaches the group's document, bars, previews and gutters on removal
or window close. See [EditorSplitTests](../tests/WayfarerWanderer.Tests/EditorSplitTests.cs) for
interaction, ownership and collection checks.

## Tests

`dotnet test tests/WayfarerWanderer.Tests` runs everything, headless. For a quicker run while working, leave out the tests
that start JVMs, build tools and language servers with `--filter "Category!=JVM"`, and run everything before a push. That
also leaves out the window tests in the `JvmTrustCollection`, so name the classes a change touches as well. What the tests
share is in `Rig/`:

- **Their own state.** A run keeps its state, logs, sockets, Git configuration and test folders in
  `wayfarer-run-<process id>-…` under the temporary folder (`TestRun`), never in your own Wayfarer's, and removes it as it
  ends; the next run removes what a killed one left. Make a folder with `TestFolders.Create`: it goes with its test.
- **Waits.** Wait for what the test checks with `Wait.UntilAsync`, which fails naming the condition. Time that must pass
  is `Wait.ForAsync`, with why. `Task.Delay` and `Thread.Sleep` fail the build (`BannedSymbols.txt`). On a slow machine
  set `WAYFARER_TEST_TIME_SCALE=2.5` to lengthen every limit; where tests are expected to fail, `0.2` has each say so in a
  fifth of the time.
- **After each test.** Its windows close and their background work lands before the next begins
  (`TestsLeaveNothingBehind`), or it fails. A window test also fails where the IDE caught an error, unless
  `[ExpectsIdeError("words of it")]` says the test means it to, and any test fails where something it started still
  holds its folder.
- **A hang** ends the run after ten minutes in which no test began or ended, naming the test (`tests.runsettings`).
- **The JDK.** Without `JAVA_HOME`, a run sets it to the newest JDK installed that the bundled Gradle runs on (Java 26
  for Gradle 9.7.1), so a newer system JDK fails no Gradle import. A `JAVA_HOME` you give is kept.

## Editor themes and publish check

Run `dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build` after the
locked Debug build. The two Skia renders are written to `artifacts/test-results`
or to the directory given by `WAYFARER_TEST_OUTPUT`. The tests compare the
editor's resolved brushes, including its syntax, diff, VCS and test colours,
and syntax style strings with the pinned Tokens dictionary. They also resolve
the editor text padding, popup radius and the Error, Problems and Check icons.
The host links the two dictionaries and Passenger's Skia font fallback source.
Passenger's control themes and shell styles are inputs to its key generator.

For a self-contained desktop publish on Linux x64, select the singular MSBuild
property at restore time. The .NET 11 restore CLI's `-r` switch also overrides
the list of RIDs that NuGet compares with the eight-RID lockfiles.

```sh
dotnet restore src/WayfarerWanderer.App -p:RuntimeIdentifier=linux-x64 -p:SelfContained=true \
  -p:Configuration=Release --locked-mode --configfile vendor/passenger/nuget.config
dotnet publish src/WayfarerWanderer.App -c Release -r linux-x64 --self-contained --no-restore
python3 tools/check-publish.py artifacts/publish/WayfarerWanderer.App/release_linux-x64 \
  artifacts/test-results/publish.json
```

The inventory includes the file tree and the dependency manifest's libraries
and runtime assets. Passenger's build-time analyzers generate the editor keys.
Passenger.Core uses Microsoft.Diagnostics.NETCore.Client for process diagnostics.

## JVM workflows and release validation

The JVM session imports a trusted Maven or Gradle workspace before it exposes
build, test and launch targets. Builds and tests use the workspace wrapper, and
each test invocation owns a fresh report directory so a failed build cannot
inherit older successful reports. Window close cancels the session's operations.

A trusted folder whose only build file is an IntelliJ `.iml` is compiled with
`javac` into `out/production/<module>` and launched with `java`. Maven and
Gradle projects are unchanged. After `javac`, each module's IntelliJ GUI
Designer forms (`.form`) are compiled into the classes they are bound to with
JetBrains' own forms compiler, as IntelliJ does, and the form runtime
(`com.intellij.uiDesigner.core`) is copied into the module's output. A form
error fails the build like a `javac` error, at the form's line. Run, Debug and
a plain `java -cp out/production/<module> Main` all find the fields set. Forms
in Maven and Gradle projects open and draw in the designer, but are not
compiled, as IntelliJ does not compile them when its build is delegated.

The designer side follows CS121's Swing lectures step by step:
Add › GUI Form…, Palette drops, field names and properties in the Property
editor (written into the bound class), Create Listener, and
Code › Generate › Form main(). `FormLectureWalkthroughTests` does L11's Hello
World, L11-lab, L12's Login form and the CounterGUI, GreetApp and TempConverter
exercises in a headless window, with the real form previewer and compiler, and
runs headless probes that exercise each program's panels and buttons.

The `--acceptance <case-file> --results <directory>` application mode runs the
normal host through Avalonia's headless Skia platform and writes a PNG plus
structured observations. Trust remains disabled unless a case explicitly
exercises and accepts the prompt. Run the complete selector matrix with:

```sh
python3 tools/acceptance.py --results artifacts/test-results/acceptance
```

New Project generates application starters for Java (IntelliJ, Maven or Gradle),
Kotlin (Maven or Gradle), JavaFX (Java, Maven or Gradle) and Spring Boot (Java or Kotlin, Maven or Gradle). Its JDK
drop-down lists the JDKs Wayfarer keeps and detects, with Download JDK… and Add JDK
from Disk…; the module name or coordinates and the package sit under Advanced
Settings. Projects are staged beside the destination and published only
after every file has landed. The generated wrapper, source, test, launch
configuration and notices form one complete project.

To debug, open a workspace from **File > Open Workspace**, trust it, and open a
Java or Kotlin source file. Save edits before launching. Press **F9** on an
executable line and choose **Run > Debug**. The Debug tab shows the paused
stack and the top frame's locals. Use the Run menu to step into, over or out,
continue, or stop. Set `JAVA_HOME` to a full JDK compatible with the build.

Wayfarer does not bundle language servers: see [Language servers](../README.md#language-servers)
for where it finds JDT LS and `kotlin-lsp`.

`tools/build-jvm-host.py` builds the JVM project host (`jvm/project-host`,
staged to `artifacts/jvm-host`) and also builds the FXML previewer
(`jvm/fxml-previewer`, staged to `artifacts/fxml-previewer`). It draws a `.fxml`
file offscreen with the project's own JDK, JavaFX and classpath, and never makes
its controller. `python3 tools/build-jvm-host.py --test` runs the host's and the
previewer's tests. On Linux JavaFX needs a display even offscreen: without one
the drawing tests are skipped, so run them under `xvfb-run`.

It builds the Compose previewer too (`jvm/compose-previewer`, staged to
`artifacts/compose-previewer`). It draws a Kotlin file's `@Preview` functions
headless with `ImageComposeScene`, on the module's own JDK and runtime
classpath, so the project's Compose version draws them. It needs no display.

It builds the GUI form compiler too (`jvm/form-compiler`, staged to
`artifacts/form-compiler` with its JetBrains jars in `lib/`). It runs on an
IntelliJ module's compile JDK after `javac`; its third-party notices are in
[`jvm/form-compiler/NOTICES.md`](../jvm/form-compiler/NOTICES.md).

And it builds the GUI form previewer (`jvm/form-previewer`, staged to
`artifacts/form-previewer` with the same JetBrains jars in `lib/`). It draws a
`.form` headless, in Metal, on the module's runtime JDK and classpath, from a
stand-in class, so the form's bound class never runs. It needs no display.

See [JVM backend validation](validation/jvm-backends.md) for the
mixed-language fixture results.

See [release validation](validation/release.md) for packaged application
checks and the required platform evidence.
