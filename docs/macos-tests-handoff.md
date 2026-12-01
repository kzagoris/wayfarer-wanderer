# macOS test failures handoff

Make the test suite pass on macOS (Apple Silicon). Work on a Mac, on a branch of its own from `main` at `5800eb0` or
later (for example `macos-tests`). Done means the 17 tests below pass on the Mac, the whole suite still passes on
Windows, and every fix for a real macOS bug is in app code, not in the test.

## Why it matters

v0.2.0 shipped its macOS build untested. The suite had never run on macOS in CI before: the v0.1.0 macOS build ran no
tests, and the first full run (Release workflow run 46504981006, on `9be6148`) failed 17 of 421 tests (370 passed, 34
skipped). The Release workflow now only builds, so nothing in CI runs these tests. Run them on the Mac.

## Set up the Mac

- .NET SDK 11.0.100 (`global.json`), JDK 21 (Temurin), Python 3, Git.
- Build and test as `README.md` says:

```sh
python3 tools/build-jvm-host.py --test
dotnet restore WayfarerWanderer.slnx --locked-mode --configfile vendor/passenger/nuget.config
dotnet test WayfarerWanderer.slnx --no-restore --filter "FullyQualifiedName~DiagnosticsDelayTests|FullyQualifiedName~ProblemCardTests"
```

Use `--filter` on the failing classes while iterating; run the full suite once at the end. The failures as CI reported
them are in `gh run view 46504981006 --log-failed`.

## The failures

Most of them come from one cause, so start with the diagnostics group and rerun the rest after fixing it.

**Diagnostics never reach the window (11 tests).** The language server's problems are applied but nothing shows:
`LiftedLimitationsTests.DiagnosticsPopulateEditorMarkersProblemsWindowAndStatusBar` gets 0 Problems items where it
expects 2 (`LiftedLimitationsTests.cs:102`), and the rest find no markers, no line-end message or no card.

- `DiagnosticsDelayTests`: `NewDiagnosticsWaitForTypingToPauseAndFixedOnesClearAtOnce` (line 33),
  `SettingsSetsTheDelayAndNoneShowsWhatComesWhileTyping` (188), `DiagnosticsLandWhereTheTextTheyWereFoundInMovedAndOlderOnesAreDropped`
  and `WarningsOfTheLastAnswerWithoutErrorsStayWhileTheFileHasErrors` (both 217).
- `ProblemCardTests`: `HoveringASquiggleShowsItsProblemAboveTheDocumentationOrAlone` (34),
  `ProblemsShowAtTheEndOfTheirLineAsSettingsSay` (71), `NextAndPreviousErrorGoFromProblemToProblemWrappingAndShowEach` (142).
- `QuickFixTests`: `TheCardOffersTheServersFixUnderTheProblemAndAppliesItAsOneUndoStep` (48),
  `AFixOfferedWithoutItsEditIsResolvedWhenChosenAndIgnoringTheProblemIsNeverOffered` (104),
  `AStripeMarkSaysItsProblemsAndLineOnHover` (195).

The suspect is how a diagnostic's file is matched to the project and the open document on macOS. The tests write
files under the temporary folder, `/var/folders/…`, which is a link to `/private/var/folders/…`, and send the server's
`file://` URI built from that path. `EditorWindow.ApplyDiagnostics` (`src/WayfarerWanderer.App/EditorWindow.Diagnostics.cs:168`)
keys by `PathNames.Canonical`, which resolves links, so look at what it is compared with: `documents`, the project
root, and whatever `RefreshProblemsViews` filters by. One side is probably not canonical, or URI parsing
(`JvmDiagnostic.ParseNotification`) gives a different spelling. A real project under a linked folder would show no
problems either, so fix it in the app.

**Explorer file moves (2 tests).** `ExplorerActionsTests.CutThenPasteMovesTheFileIntoTheFolder` (`ExplorerActionsTests.cs:247`)
and `UndoBringsADeleteBackFromTheTrashAndRedoDeletesItAgain` (204) assert false. Check the same path matching first;
the second also depends on how macOS's trash works (the file has to come back from it).

**JDK zip unpacking (1 test).** `JdkDownloadTests.AZipIsCheckedUnpackedMovedAndRegistered` fails with "a zip without
modes still gives a runnable java" (`JdkDownloadTests.cs:88`). A macOS JDK lives in `Contents/Home/bin/java` inside the
bundle; check that the unpacker sets the executable bit there, and that the test builds its zip in the macOS layout.

**IntelliJ module compile (1 test).** `JvmRuntimeFoundationTests.ImportsAnIdeaCourseModuleAndCompilesItWithJavac`
asserts false at `JvmRuntimeFoundationTests.cs:288`. Read its output; it may be the JDK lookup on macOS.

**Not macOS bugs (2 tests).**

- `WelcomeTests.WelcomeShowsWhileNothingIsOpenAndSaysWayfarer` expects the hardcoded version `"0.1.0"`
  (`WelcomeTests.cs:39`), and the release raised it to 0.2.0, so it now fails everywhere. Compare with the version in
  `Directory.Build.props` instead of a literal.
- `WorkspaceImportTests.ASwitchWithAReplyInFlightDropsTheOldWorkspacesModel` failed because a fixture's
  `gradle/gradle-daemon-jvm.properties` asks for Java 24 and the runner had no JDK 24. Make the test independent of
  which JDKs the machine has, or skip it with a reason when that JDK is missing.

## Finish

Commit the fixes on the branch with a message that names the root cause, run the full suite on the Mac and on
Windows, and record the macOS run in the "Recorded runs" table of [docs/validation/release.md](validation/release.md).
Move this file to `docs/archive/` once done.
