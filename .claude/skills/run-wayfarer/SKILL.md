---
name: run-wayfarer
description: Run, launch, screenshot, or record a short demo video of Wayfarer to see a UI change or showcase a completed new feature — a headless picture, an MP4 feature walkthrough, or the real app opened on a project. Use before starting WayfarerWanderer.App or reaching for omabox or computer-use.
---

Three ways to show the app. Take a **headless picture** for a quick visual check; record a **feature demo video** when a thread or session completes a **new user-facing feature**; open the **real window** only when the check needs interaction the tests can't drive, or the user asked to see it running.

## Headless picture

Tests render the real `EditorWindow` with Avalonia.Headless, so a picture needs no desktop, no computer-use grant and no
running process to lock the build.

1. Find the test that opens the UI in question (`grep -rn "CreateWindow" tests/WayfarerWanderer.Tests`), or write an
   `[AvaloniaFact]` beside it that opens the window the same way.
2. Capture and save the frame, as `tests/WayfarerWanderer.Tests/EditorWindowTests.cs` does after its clicks:
   `window.CaptureRenderedFrame()`, saved as PNG under `Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT")`.
3. Run only that test with `WAYFARER_TEST_OUTPUT` set to the scratchpad, then Read the PNG.
4. Done when the PNG shows the change. Delete a test you wrote only for the picture before committing.

`tools/first-start-pictures.py` is a different job: it regenerates the committed first-start assets. Run it only after a
change to the shell's look or themes.

## Feature demo video

When a thread or session finishes building a **new user-facing feature**, produce a short demo video (`.mp4`, typically
5–20 seconds) showing the feature in action and **embed it in your final reply** so it plays directly in chat.

**Scope:** Required for **new user-facing features**. Skip for bug fixes, internal refactors, pure backend/CLI/doc
changes, or mid-plan intermediate phases where the visible feature is not finished yet.

### Preferred: headless frames → MP4

Headless capture works in any worktree without stealing desktop focus or needing computer-use access, and renders exact
pixels.

1. Reuse a headless `[AvaloniaFact]` for the feature or write a temporary one that drives the real user flow on a
   realistic fixture (`tests/fixtures/jvm/maven`, `gradle`, …) at a clean desktop size (e.g. `1280×800` or `1152×702`).
2. After each step (initial state → invoking the action/menu/shortcut → interacting/typing/selecting → finished result),
   let layout and rendering settle (`Dispatcher.UIThread.RunJobs()`, `window.UpdateLayout()`,
   `window.CaptureRenderedFrame()`) and save numbered PNGs under `artifacts/demo/<slug>-frames/` (via
   `WAYFARER_TEST_OUTPUT`):
   - **Storyboard pacing (default):** name files `001.png`, `002.png`, … (holds each frame 1.5s by default), or append
     per-frame durations right in the filename (`001-1.2s.png`, `002-350ms.png`, `003-2.0s.png`), or write a
     `frames.json` list of `{"file": "001.png", "duration": 1.5}` (or `"ms": 1500`) alongside the PNGs.
   - **Smooth animation / typing bursts:** dump consecutive frames and pass `--fps 15` (with `--end-hold 1.5` so the
     final frame stays readable).
3. Encode a browser/T3-Code-compatible H.264 `.mp4` (`yuv420p`, `+faststart`, even dimensions):
   ```sh
   python3 tools/demo-video.py artifacts/demo/<slug>-frames artifacts/demo/<slug>.mp4 --label "<Feature> demo"
   ```
4. Delete any temporary capture test (and revert any temporary test edits) before committing so git stays clean. Keep
   the `.mp4` under `artifacts/demo/` (which is gitignored).
5. **Embed the video in your final reply** using Markdown image syntax with the **absolute** path:
   ```md
   ![<Feature> demo](/abs/path/to/artifacts/demo/<slug>.mp4)
   ```

### Fallback: real window recording

Use only when the feature genuinely cannot be driven headlessly (e.g. native OS dialogs, live hardware-rendered JavaFX
windows, or compositor-specific behavior).

1. Launch the app using the **Real window** steps below.
2. On Linux record the box: `omabox record start -o artifacts/demo/<slug>.mp4`, drive the feature, `omabox record stop`.
   If `stop` cannot copy the video out, take it from `$(omabox path --home)/.cache/omabox-record/out.mp4` before
   `omabox down`. On Windows use `ffmpeg -f gdigrab`. Transcode if needed to H.264 `yuv420p` with `-movflags +faststart`.
3. Stop the running app cleanly and embed the `.mp4` with its absolute path as above.

## Real window

1. Build the app into its own artifacts path, so the running app never locks `artifacts/bin` for builds and tests:
   `dotnet build src/WayfarerWanderer.App -c Debug --artifacts-path artifacts/run`. The app is in
   `artifacts/run/bin/WayfarerWanderer.App/debug/`.
2. Stage the JVM host once per clone, if `artifacts/jvm-host/host.jar` is missing: `python3 tools/build-jvm-host.py`. The
   app finds it from any artifacts path by walking up to `WayfarerWanderer.slnx`.
3. Start it on a copy of a fixture (`tests/fixtures/jvm/maven`, `gradle`, …), since opening a project writes into it and
   the fixtures are committed. Point `WAYFARER_SETTINGS` at an empty folder, so the user's own settings and recent
   projects stay untouched. The first start then shows the theme picker (**Keep the Defaults**) and asks to trust the
   project.

### Linux

Run it in an `omabox` box, never on the user's desktop; the `omabox` skill covers clicks, keys and screenshots. From the
repository root:

```sh
omabox up --size 1600x1000 --xwayland
cp -r tests/fixtures/jvm/maven "$(omabox path --home)/maven"
omabox run -d --wait --timeout 30s -- env WAYFARER_SETTINGS=/home/sbx/wayfarer-settings \
  dotnet "$PWD/artifacts/run/bin/WayfarerWanderer.App/debug/WayfarerWanderer.App.dll" /home/sbx/maven
omabox shot
omabox down
```

- `--xwayland` is required: the app opens its window through X11 and refuses to start without it.
- Start the `.dll` through `dotnet`: the native launcher does not find the mise-installed runtime in the box.
- The box sees the repository read-only and has its own home, `/home/sbx`, so the project copy and settings go there, not
  in the scratchpad.

Open it on the user's own desktop only when they ask to use it themselves.

### Windows

Put the fixture copy and settings folder in the scratchpad and start `WayfarerWanderer.App.exe` in the background with the
copy's path as its only argument. For computer-use, call `request_access` for `WayfarerWanderer.App.exe` first. Stop the
process when done; a leftover instance holds its exe and the user's screen.
