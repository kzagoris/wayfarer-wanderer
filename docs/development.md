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

Use Python 3.11+ and Pillow locally. For demonstrations install FFmpeg with libx264 and
ffprobe too. The package checks need only Python's standard library. Work on the new
version before committing or tagging it.

1. Choose up to three distinct changes from the notes that benefit from seeing the IDE.
   Omit `docs/releases/X.Y.Z/highlights.json` for a maintenance release without highlights.
   Otherwise follow [0.6.3](releases/0.6.3/highlights.json). Use a task title and describe the
   action and result in text so the demonstration remains optional. Omit `video` and both
   video hashes for a screenshot. Quick fixes is screenshot-only.
2. Register each new scenario in `SCENARIOS` in [release-media.py](../tools/release-media.py).
   Supply a unique test suffix and a crop relative to the final control. In a headless test
   use neutral fixture data, assert the result and call `ReleasePictures.CaptureAsync` with
   the scenario name. For a clip, allow its literal MP4 filename in `ReleaseVideo.Resolve`,
   set `video` to `<scenario>.mp4`, and capture `-0` through `-3` under
   `ReleasePictures.Recording`. See `FileHistoryTests.SelectionHistoryPicture` and
   `ReleasePictures.ChooseAsync`. The final capture supplies both the poster and the last
   frame. Keep the editor and result crops 33 pixels above the subject and popups at their origin.
3. After the locked Debug build run the preparation and verification commands.

```sh
python3 tools/release-media.py --prepare
python3 tools/release-media.py --verify
```

Preparation runs the relevant UI tests together. It decodes the posters and lossless
720 × 1000 strips, checks the silent H.264 stream (720 × 200, 8 to 15 seconds) and limits
each file to 1 MiB. Five views last two seconds each, with two extra seconds for the
result. It writes the posters and SHA-256 values into the release folder, keeping the
MP4s and strips in `artifacts/release-media/X.Y.Z/`. Verification checks these exact bytes.
Both commands accept a missing manifest. For iteration only, omit flags for posters or use
`--videos` for clips. Neither updates hashes. Run `--prepare` again before committing.
Run `python3 tools/test_release_media.py` to exercise the tooling.

Rebuild after preparation so the preview uses the new embedded manifest. For a video release
run the following from the root with `version` set. Omit the video variable for posters alone.

```sh
media="$PWD/artifacts/release-media/$version"
WAYFARER_VIDEO_PREVIEW="$media" WAYFARER_RELEASE_PICTURES="$media" \
  dotnet test tests/WayfarerWanderer.Tests -c Debug \
  --filter 'FullyQualifiedName~ReleaseVideoTests|FullyQualifiedName~BundledHighlights'
```

Inspect the MP4s, posters, overview.png and narrow.png. Check wide.png, narrow-video.png,
enlarged.png, narrow-enlarged.png and offline.png for playback. The preview substitutes
local HTTP responses and exercises the real digest check. Look for clipped results,
notifications, personal paths and unreadable text. For a local 0.6.3 rehearsal check the
selected method, the caret on Square, both Find Action searches and the Git and Find rows.
Keep the generated files for inspection and restore the original 0.6.3 manifest and posters
after the rehearsal. Its released tag has no demonstrations. Never commit its playback hashes.

### Packaging and publication

Commit the prepared manifest, posters and scenarios with the release notes. Keep the exact
generated files until publication. Git times and renderers can change the bytes on recapture.
If files are lost, recover the matching originals or prepare a new release commit before
tagging. Follow the [release skill](../.claude/skills/wayfarer-release/SKILL.md) for publication.

- Tag the verified commit. Build Windows and Linux locally in the same checkout and dispatch
  the existing manual macOS job on that tag. Each package checks the published DLL against
  the manifest. The runners check committed hashes and posters without generating clips.
  Direct CI publication is available only for releases without clips.
- Collect the eight platform files in an empty directory. Run
  `python3 tools/release-media.py --assemble "$dir"` to check the Velopack feed, add only
  the declared MP4s and strips, create and check SHA256SUMS and write the update manifest
  `WayfarerWanderer-release.json`. Upload the entire directory
  with the notes. Download into a fresh directory and run
  `python3 tools/release-media.py --verify --downloads "$download"` against the tagged checkout.
  This checks the exact file list, feed, checksums and media hashes independently of local clips.
  Check Play and Replay from a fresh installed session.
- Use the tagged poster URLs and MP4 download links in the generated `links.json` for the
  README, GitHub notes or existing website links. Use descriptive alt text. Attach the same
  local MP4 to social drafts or use its poster on the announcement card. Keep the website's
  large screenshots at their existing resolution. Leave strips, previews and links.json out
  of editorial content. The URLs work only after the tag and assets are public.

The IDE uses Avalonia's WebP decoder on every platform. Play fetches just the strip with a
ten-second deadline including at most one redirect to GitHub's HTTPS release asset host.
Only bytes matching the embedded digest enter the process cache (three strips, at most
3 MiB). Closing the tab cancels work and releases decoded frames. Reopening it offline
can replay a cached strip until exit. A fresh offline start still has the posters and text.
FFmpeg stays on the generation machine.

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

Choose one command in a trusted checkout. Each runs a locked restore and incremental Debug build, then
tests the built assembly headlessly. The build stages the JVM helpers when needed. Use a Gradle-compatible
JDK for the build. The runner needs Python 3.10+ and Git.

| When | Command |
|---|---|
| Editing a feature | `python3 tools/test.py affected` |
| Checking an intermediate phase | `python3 tools/test.py fast --class EditorWindowTests` |
| Checking the integrated batch or preparing to push | `python3 tools/test.py full` |
| The same, in several processes | `python3 tools/test.py full --parallel` |
| After a full run with failures | `python3 tools/test.py failed` |
| Running chosen classes | `python3 tools/test.py only --class FindBarTests` |

`affected` compares the working tree to the merge base with local `main` (override with `--base REF`).
It includes branch commits, staged edits, unstaged edits and untracked files. It selects edited test classes
and those that name the type a changed C# file is called after, or else a type or member declared in it. For one part
of a type that over 20 classes name, such as `EditorWindow.Tabs.cs`, it takes only the classes that name a member declared
there, those called after the part and `EditorWindowTests`. Names that over 10 classes use are left out of that match. A fixture
selects the classes that name its folder, and a file in `jvm/` those in `JVM_FOLDERS` in `tools/test.py`. Translations (`.xlf`),
documents and scripts that no test names select nothing. It adds the fast suite for other
unmapped changes, deletions or an empty selection, and names the files. This heuristic can miss indirect dependencies,
which the full run at the end is for.
Inspect the filter with `--dry-run` and repeat `--class ClassName` for missing coverage.
Every run requires a pass from `NoPassengerInUiTests` and each explicitly named class.
Inferred classes must appear in the results. The runner flags any that were entirely skipped.

`fast` combines `Category!=JVM` with the requested classes in one process. Include touched window
tests because the serialized `JvmTrustCollection` also carries the JVM category. For mixed classes,
mark tests that start real builds or language servers with `[Trait("Category", "JVM")]`.

Parallel contributors run focused checks. The integrator runs `full` once after combining their changes.
The runner refuses simultaneous runs in one checkout. Heavy runs take turns across linked worktrees: `full`, `fast`, any
`--parallel` run, and one whose classes took over 300 seconds before. Such a run waits up to 90 minutes for the lock, then as
long for free memory: 8 GB with `--parallel`, else 4. `--wait MINUTES` and `--min-free GB` change those, and `--wait 0` refuses at once.

`failed` runs only the classes that failed or did not run in this checkout's last full run. Where the source, build and tools
are still those of that run and all pass, the full run counts as passed, and it prints which tests needed the second try. After an
edit it says that a full run is still needed. It has nothing to run after a run that was cut short (a hang or a crash).

`only` runs just the classes given with `--class`. With `--parallel [N]` it splits them as `full` does.
`full --parallel [N]` holds the same lock. It splits the suite over N processes (5 unless given), with the classes that
import with Gradle in two more and `JavaModelTests` in another. Add a new class that imports with Gradle to `GRADLE` in
`tools/test.py`: two processes that share a Gradle daemon end each other's builds, so each of the two has a Gradle home of its
own in `<your Gradle home>-wayfarer-tests`, which links to your caches and keeps its own daemons. Deleting that folder is safe as
long as the tool deletes links and not what they lead to.
 It balances by the times of earlier runs, kept in `.git/wayfarer-test-seconds.json`, prints each failure,
and fails if a test class did not run. Use it instead of a private copy of a parallel runner.
Direct `dotnet test` commands bypass those locks. A full run always executes. For one hour a plain
`fast` can reuse a successful full result in the same checkout when the source files, test output and
selected tool environment still match. Use `fast --force` for an independent run or after changes to
external tools, caches or services. A failed test run invalidates reuse.

Before you delete or trim a test, look in [`good-tests.md`](good-tests.md): it lists those that caught a real fault.

The latest results for each mode live in `artifacts/test-results/<mode>.trx`, a parallel run's in `full-part<N>.trx` and `.log`. The runner prints elapsed
time and the five longest cases. Durations overlap where xUnit runs cases concurrently. Run
`python3 tools/test_runner.py` to check the runner itself in disposable Git repositories.

### JVM startup and isolation

`ProjectHosts` already shares a project host per tooling JVM. The starter matrix runs its builds
concurrently with a limit of four. Keep these tests in a single process so they can share the host.
`JavaModelTests.Made` records the duration of each successful Java language client start in the TRX,
including initialization and model setup. The December 20, 2026 Linux full run recorded 17 such
starts totaling 55.1 seconds. This excludes later waits for diagnostics and calls outside that helper.
Keep a private workspace and state directory per fixture.
Some cases verify the exact projects created on first start, then reopen the same state to verify a
warm restart. Others deliberately disable the extension before launch. A shared live language server
would bypass those checks.

### Test rig

What the tests share is in `Rig/`:

- **Their own state.** A run keeps its state, logs, sockets, Git configuration and test folders in
  `wayfarer-run-<process id>-…` under the temporary folder (`TestRun`), never in your own Wayfarer's, and removes it as it
  ends; the next run removes what a killed one left. Make a folder with `TestFolders.Create`: it goes with its test.
- **Waits.** Wait for what the test checks with `Wait.UntilAsync`, which fails naming the condition. Time that must pass
  is `Wait.ForAsync`, with why. `Task.Delay` and `Thread.Sleep` fail the build (`BannedSymbols.txt`). A condition reads a
  file that the IDE writes with `Wait.TextOf`: on Windows `File.ReadAllText` fails while the file is written, and can get
  in the way of the save. On a slow machine
  set `WAYFARER_TEST_TIME_SCALE=2.5` to lengthen every limit; where tests are expected to fail, `0.2` has each say so in a
  fifth of the time. `--parallel` sets 2.5 unless you set another. A limit given to `WaitAsync` is multiplied by
  `TestRun.TimeScale`, and one of the product's own (how long a JVM may take to answer) is set longer by the test,
  unless the test is of what happens past it.
- **After each test.** Its windows close and their background work lands before the next begins
  (`TestsLeaveNothingBehind`), or it fails. Work of tests with no window, which run beside it, is not waited for. A window
  test also fails where the IDE caught an error, unless
  `[ExpectsIdeError("words of it")]` says the test means it to, and any test fails where something it started still
  holds its folder, or a project host still serves it: a test that asks for a host itself lets the folder go with
  `ProjectHosts.ReleaseAsync`, as the host is every later test's too.
- **A hang** ends the run after ten minutes in which no test began or ended, naming the test (`tests.runsettings`).
- **The JDK.** Without `JAVA_HOME`, a run sets it to the newest JDK installed that the bundled Gradle runs on (Java 26
  for Gradle 9.7.1), so a newer system JDK fails no Gradle import. A `JAVA_HOME` you give is kept.
  The Gradle fixtures need one compatible JDK (21–26). Their copies use it for the daemon and inherited language
  levels. The mixed layout still asks for Java 8 and 22, and a second copy uses the daemon JDK for both modules
  to check the complete import even where those toolchains are missing.

### Database servers

`DatabaseServerTests` is skipped unless these name throwaway servers. The PostgreSQL user must be able to make schemas and roles.

- `WAYFARER_TEST_POSTGRES`: a connection string, reached directly.
- `WAYFARER_TEST_SSH`: `Host=…;User=…;Password=…;Port=…;Asking=…;Refusing=…;Server=…;ServerPort=…`. `Port` takes a password, `Asking`
  asks for it as a question (keyboard-interactive only), `Refusing` forbids forwarding, and `Server` and `ServerPort` are where the
  first reaches PostgreSQL.

Set `WAYFARER_SSH_HOME` to an empty folder too, so no test reads your own keys or known hosts.

## Agents in several worktrees

One agent connection can serve helpers in several worktrees of the open repository. The code is in
`src/WayfarerWanderer.App/Mcp/`, and the decisions and measurements are in
[the archived plan](archive/plans/2026-12-31-agents-per-worktree.md).

- `WorktreeRouter` decides which worktree a call is about from the arguments in `McpTools.Places`. A new tool parameter
  that names a file or folder belongs there. A tool that always acts on the open folder belongs in `OfTheOpenFolder`, and
  one whose answer is about no folder in `OfNoFolder`.
- `WorktreeWayfarers` sends the call to the person's window on that worktree, or starts a child (`--mcp` with
  `WAYFARER_WORKTREE` set). A relay and an agent's own `--mcp` each have one.
- **Nobody can answer a question in a child.** Code that asks must check `EditorWindow.AnswersForWorktree` and choose the
  safe answer, or the call hangs.
- `WorktreeClaims` keeps a file for each child beside the agent sockets. The claim goes a moment after the child's process,
  once its Gradle daemons have ended, so a test waits for the claim.
- A child whose file is unsaved, or that can't say, stays until its agent goes. Withdrawn trust, a `--no-mcp` window or a
  removed worktree ends it at once.
- `--no-mcp` leaves a `.shut` file beside the sockets (`ShutWindow`), which closes that window's worktree to agents on every
  connection. `--headless` refuses `--no-mcp`, as such a window exists only for agents.
- `PrivateDaemons` keeps a child's Gradle and Kotlin daemons in a registry of its own. They end with the child, and the
  watchdog deletes the registry where the child was killed (Linux and macOS).

`WAYFARER_WORKTREE_IDLE_MS` and `WAYFARER_WORKTREE_RESTING_MS` shorten the 20 minutes until an idle child ends and the 2
minutes until one makes room for another. `WorktreeRig` in the tests starts the built app on a repository with two
worktrees.

## Editor themes and publish check

Run `python3 tools/test.py full`. The two Skia renders are written to `artifacts/test-results`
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

The check also requires the HTML, SVG and Markdown previews' packages and notices,
and one native Skia and HarfBuzz: `Avalonia.Controls.WebView`, `Svg.Skia` and
`Meziantou.Framework.Mermaid` are managed and bring no native library. The web view itself is the system's: WebKitGTK 4.1
on Linux, the WebView2 Runtime on Windows, WKWebView on macOS. Without it the
HTML preview draws the page's text and structure and says what to install.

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

To time what follows an import, name a clone of jadx or dubbo, and a file that gets a line of JSON for each run. The test changes one build
file there and restores it. `ReloadMeasurementTests.cs` alone can be copied to an older version, to compare the two:

```sh
WAYFARER_MEASURE_RELOAD=<clones>/jadx WAYFARER_MEASURE_OUT=reload.jsonl dotnet test tests/WayfarerWanderer.Tests --filter FullyQualifiedName~ReloadMeasurementTests
```

Two more measurements are skipped unless a variable asks for them:

| Variable | What it measures |
| --- | --- |
| `WAYFARER_KOTLIN_MEASURE` | The Kotlin server on Wayfarer's model against its own import: `gradle`, `maven` or a project of yours. `WAYFARER_KOTLIN_MEASURE_TRIALS` says how many pairs (3), and `WAYFARER_KOTLIN_MEASURE_ALONE=1` leaves the server's own import out. |
| `WAYFARER_MEASURE_TEARDOWN=1` | What a window keeps of builds that are linked and unlinked again and again. `WAYFARER_MEASURE_OUT` names the file for the counts. |

[JVM backend validation](validation/jvm-backends.md#measured-after-the-shared-workspace-model) has the results and all the commands. Known limits and what is to be checked before a release are in
[to do](todo.md#workspace-model-exceptions-and-release-blockers-2026-12-26).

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

It also stages JaCoCo's agent and report tool, unchanged from Maven Central, to `artifacts/coverage` for **Run Tests with
Coverage** (`src/WayfarerWanderer.Jvm/Coverage`). Their version is in `jvm/project-host/build.gradle.kts`; their notices are in
[`src/WayfarerWanderer.Jvm/Coverage/NOTICES.md`](../src/WayfarerWanderer.Jvm/Coverage/NOTICES.md).

See [JVM backend validation](validation/jvm-backends.md) for the
mixed-language fixture results.

See [release validation](validation/release.md) for packaged application
checks and the required platform evidence.
