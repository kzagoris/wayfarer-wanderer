# JavaFX + FXML Visual Designer — Implementation Plan & Session Handoff

Created: 2026-12-01 · Baseline commit: `bd6a198` · Visual mockup: [`docs/mockups/javafx-fxml-designer.png`](mockups/javafx-fxml-designer.png) ([HTML source](mockups/javafx-fxml-designer.html))

This document is the living handoff for bringing a modern, tag-based visual GUI workflow (**JavaFX + FXML**) to Wayfarer Wanderer — supporting CS121 Lectures 11–12's drag-and-drop GUI pedagogy while adopting [`Zaneris/passenger`](https://github.com/Zaneris/passenger)'s real out-of-process previewer architecture (`PreviewWire.cs`, already vendored in this repo).

Each step below is scoped for **one clean-context coding session** so you can start a fresh conversation per step without carrying prior context.

---

## 1. Status Tracker (Where We Are → Where We Want to Go)

Update this table at the end of every session before closing it.

| Step | Scope | Suggested Branch | Status | Commit | Verification |
|---|---|---|---|---|---|
| **0** | Architecture, Passenger audit & visual mockup | `main` | **Done** | `bd6a198` + mockup | Visual PNG verified |
| **1** | JavaFX project templates, New FXML View & Run/Debug | `javafx-step-1-templates` | **Done** | `d354ff0` + review fixes `62836dc` | Maven & Gradle starters import, build & test; Run opens the window; Debug stops in `MainController` from `Launcher` and `App` (see Step 1 notes) |
| **2** | Out-of-process JavaFX previewer (`jvm/fxml-previewer`) | `javafx-step-2-previewer` | **Done** | `ddea237` | 21 Gradle tests (8 drive the real previewer process over stdio) + `FxmlPreviewWireTests` golden round trip (PNG + `PreviewBox[]`) (see Step 2 notes) |
| **3** | Live `Code \| Split` FXML preview pane in `EditorWindow` | `javafx-step-3-split-preview` | **Done** | `9e7005d` + review fixes `9b5ed43` | 15 `FxmlPreviewPaneTests` + `FxmlPreviewWireTests` (stub transport: Code ↔ Split keeps focus & edits, click → caret, caret → outline, typing redraws, restricted folder never spawns) + 22 previewer Gradle tests + live headless check with the real previewer on the Step 1 starter (see Step 3 notes) |
| **4** | Interactive `Design` mode (Palette, Component Tree, D&D, Inspector) | `javafx-step-4-visual-designer` | **Done** | `ceb1c01` (with the Codex review fixes) | 14 `FxmlTextEditsTests` + 11 `FxmlDesignerTests` (real mouse drag of `CheckBox` from the Palette onto the canvas, Inspector edits, tree Delete / Alt+Down / row drag, each one Undo step) + 138 editor/FXML regression tests + headless picture with the real previewer (see Step 4 notes) |
| **5** | `@FXML` Controller Sync, Create Handler & FXML Navigation | `javafx-step-5-controller-sync` | **Done** | `9c6787b` (with the Codex review fixes) | 17 `FxmlControllerBridgeTests` (pure edits, parser, references, FXML completion & marks) + 6 `FxmlControllerSyncTests` (Bind @FXML to a closed and an open controller, Create Handler then Go to Handler without duplicating, Go to Declaration on `fx:controller` / `fx:id` / `#onConvert`, FXML ↗, read-only and non-class controllers) + 63 FXML tests + 204 regression tests + a real-previewer smoke test on the Maven starter debugged into `initialize()` (see Step 5 notes) |

### Starting a Clean Context Session

Open a fresh conversation and paste:

> Implement **Step N** of `docs/javafx-fxml-designer-handoff.md` on a new branch. Read only the files listed under Step N's "Read first" section before planning edits. When finished, run the step's verification commands and update the Status Tracker table in `docs/javafx-fxml-designer-handoff.md`.

---

## 2. Decisions Settled (Do Not Re-Litigate)

1. **GUI stack: JavaFX + FXML first.** Clean XML tag language + CSS, standard Maven/Gradle runtime loading (`FXMLLoader`), zero IntelliJ-proprietary bytecode instrumentation (`javac2`/`forms_rt`). Swing support may be added later using the exact same `PreviewWire` host (see §7).
2. **Real JavaFX rendering out-of-process — no Avalonia widget proxies.** Following `Zaneris/passenger`'s `Passenger.WpfPreview` / `Passenger.MauiPreview` architecture, an offscreen Java helper (`jvm/fxml-previewer`) loads the `.fxml` with the project's real JDK, real `FXMLLoader`, real CSS, and real classpath, returning a crisp native-DPI PNG plus exact `PreviewBox(Line, Column, X, Y, Width, Height)` rectangles.
3. **Reuse Passenger's vendored wire protocol.** Use `Passenger.Core.PreviewWire` (`PreviewRequest`, `PreviewReply`, `PreviewBox`, `PreviewNote`, `PreviewKinds`) and `PreviewRequests<T>` directly — do not invent a parallel protocol.
4. **`TextDocument` is the single source of truth.** Every Palette drop, Component Tree reorder/delete, and Inspector property change applies a surgical `TextEdit` to `Editor.Document` as a single Undo step. Unsaved work survival, dirty-tab indicators, and `Ctrl+Z` / `Ctrl+Y` stay unified across `Code`, `Split`, and `Design` modes.
5. **Workspace Trust respected.** Never spawn `jvm/fxml-previewer` in an untrusted workspace (`Session?.IsTrusted != true`); show a clear muted empty state explaining why until trusted.
6. **Repo conventions (`CLAUDE.md`).** LF line endings; preserve non-ASCII UI punctuation (`×`, `…`, `—`); never show the word `"Passenger"` in Wayfarer's UI; match Night Teal / Trail Amber theme tokens.

---

## 3. Architecture Overview

```
┌─────────────────────────────────────────────────────────────────────────┐
│ WayfarerWanderer.App (Avalonia)                                         │
│                                                                         │
│  EditorWindow.NavigationBar.cs (Grid center)                            │
│   ├─ Code mode:   CodeEditor (Passenger.Editor, *.fxml XML grammar)     │
│   ├─ Split mode:  CodeEditor │ HairlineDivider │ FxmlPreviewPane        │
│   └─ Design mode: Palette + TreeList │ FxmlCanvasPane │ FxmlInspector   │
│                                           ▲                             │
│         AnchoredList<PreviewElement> ─────┘ (hit-test + DragGesture +   │
│         TextDocument (single Undo stack)     DropOverlay over real      │
│                                              PreviewBox[] coordinates)  │
│                                  │                                      │
│                    FxmlPreviewHost (ChildPreviewHost pattern)           │
└──────────────────────────────────┼──────────────────────────────────────┘
                                   │ stdin / stdout JSON-lines
                                   │ (vendored Passenger.Core.PreviewWire)
                                   ▼
┌─────────────────────────────────────────────────────────────────────────┐
│ jvm/fxml-previewer (packaged like jvm/project-host via JvmHost.targets) │
│                                                                         │
│  Launched on project JDK + resolved module-path / classpath             │
│   1. Strip/neutralize fx:controller & event handlers (design-safe XML)  │
│   2. Track XML (Line, Column) per instantiated javafx.scene.Node        │
│   3. Load via real FXMLLoader → offscreen Scene → applyCss() + layout() │
│   4. Walk scene graph → localToScene() → PreviewBox(line,col,x,y,w,h)   │
│   5. Snapshot at requested Scale → PNG bytes → PreviewReply JSON line   │
└─────────────────────────────────────────────────────────────────────────┘
```

---

## 4. Seams That Already Exist in This Repo

Every session should build on these existing files instead of duplicating them:

- **XML / FXML language already registered:** `src/WayfarerWanderer.App/Shell/Languages/Language.cs` (`Language.Xml` already matches `*.fxml` with TextMate highlighting, `FoldScan.Xml`, and `Tags.Xml` + `CodeEditor.EndTags.cs`).
- **Preview wire protocol already vendored:**
  - `vendor/passenger/src/Passenger.Core/PreviewWire.cs` (`PreviewRequest`, `PreviewSource`, `PreviewReply`, `PreviewBox`, `PreviewNote`, `PreviewKinds`)
  - `vendor/passenger/src/Passenger.Core/PreviewRequests.cs` (latest-wins request queue)
  - `vendor/passenger/src/Passenger.Text/AnchoredList.cs` (keeps `PreviewBox` source spans anchored while typing)
  - `vendor/passenger/src/Passenger.Editor/Debounce.cs` (400 ms typing settle + 150 ms resize settle)
- **Shell UI controls already themed and accessible:**
  - `src/WayfarerWanderer.App/Shell/Segments.cs` (`Segments<TKey>` for `Code | Split | Design`)
  - `src/WayfarerWanderer.App/Shell/HairlineSplitter.cs` (`HairlineDivider` for 1 px pane dividers)
  - `src/WayfarerWanderer.App/Shell/TreeList.cs` (Component Tree)
  - `src/WayfarerWanderer.App/Shell/EditableTable.cs`, `FormRows.cs`, `FormDropDown.cs` (Inspector)
  - `src/WayfarerWanderer.App/Shell/Docking/DragGesture.cs` & `DropOverlay.cs` (Palette drag-and-drop)
- **Editor host slot:** `src/WayfarerWanderer.App/EditorWindow.NavigationBar.cs` (`Grid center = new() { Children = { Editor, inlineDiffHost } }`) and `src/WayfarerWanderer.App/EditorWindow.Diffs.cs` (inline view swap pattern).
- **JVM helper build pipeline:** `jvm/project-host/` + `src/WayfarerWanderer.Jvm/JvmHost.targets` + `tools/build-jvm-host.py` (exact model for building and staging `jvm/fxml-previewer`).
- **Project templates & launch:**
  - `templates/jvm/manifest.json` and `templates/jvm/templates/`
  - `src/WayfarerWanderer.Jvm/ProjectGenerator.cs` (`NewProjectKind`, `Supports`, `GenerateAsync`)
  - `src/WayfarerWanderer.App/NewProjectDialog.cs`
  - `src/WayfarerWanderer.Jvm/JvmLaunch.cs` (`DirectJvmLaunchAdapter`, `JvmLaunchConfiguration.VmOptions`)

---

## 5. Step-by-Step Session Plans

---

### Step 1 — JavaFX Project Templates, New FXML View & Run/Debug

**Goal:** A student or developer can create a JavaFX project (Maven or Gradle) from **New Project**, create a new paired FXML View + Controller from the Explorer, and **Build / Run / Debug** (including breakpoints and inline values) on any standard JDK 17–26 without needing a special FX-bundled JDK.

**Read first:**
- `templates/jvm/manifest.json`
- `src/WayfarerWanderer.Jvm/ProjectGenerator.cs`
- `src/WayfarerWanderer.App/NewProjectDialog.cs`
- `src/WayfarerWanderer.Jvm/JvmLaunch.cs`
- `src/WayfarerWanderer.App/EditorWindow.Explorer.cs` (search for `New` context menu items)

**Changes:**
1. **`NewProjectKind.JavaFx`** in `src/WayfarerWanderer.Jvm/ProjectGenerator.cs`:
   - Support `Java` + (`Maven` | `Gradle`) initially (`Supports(...)` returns `false` for plain `IntelliJ` build since JavaFX jars come from Maven Central).
   - Pin JavaFX version (`21.0.7` LTS or `23.0.2` based on `values.JdkVersion >= 21 ? "21.0.7" : "17.0.14"`, stored in `templates/jvm/manifest.json` under `versions`).
2. **Starter templates under `templates/jvm/templates/javafx/java/{maven,gradle}/`:**
   - **Important launch detail (standard JDK compatibility):** Include a tiny non-`Application` entry point `Launcher.java` (`public static void main(String[] args) { Application.launch(App.class, args); }`) alongside `App.java` (`extends Application`) + `MainController.java` + `src/main/resources/<pkg>/main-view.fxml` + `styles.css`.
     - *Why:* Calling `Application.launch(...)` from a class that does **not** extend `Application` works seamlessly with `DirectJvmLaunchAdapter`'s `-cp` launch and JDI debugging (`JvmInteractiveDebugger`) on standard OpenJDK/Temurin without module-graph headaches, while Maven `javafx:run` / Gradle `run` also work out of the box!
   - Still configure `javafx-controls` + `javafx-fxml` with platform-resolved classifiers (via Maven `javafx-maven-plugin` or OS-activated profile / Gradle `org.openjfx.javafxplugin` 0.1.0) so `mvn compile` and `DirectJvmLaunchAdapter` both have the native graphics jar on the runtime classpath.
   - Register the new starter in `NewProjectDialog.cs` alongside `Application` and `SpringBoot`.
3. **Explorer action — *New › JavaFX View (FXML + Controller)*:**
   - In `EditorWindow.Explorer.cs`, when right-clicking a package/source directory in a module whose classpath contains `javafx-fxml` (or any Maven/Gradle module), offer **New › JavaFX View…** prompting for a base name (e.g., `TempConverter`).
   - Generates `<Name>Controller.java` in `src/main/java/<pkg>/` and `<kebab-name>.fxml` in `src/main/resources/<pkg>/` with `fx:controller="<pkg>.<Name>Controller"` already wired, and opens the `.fxml` tab.
4. **JavaFX launch polish in `JvmLaunch.cs`:**
   - Ensure `DirectJvmLaunchAdapter` automatically includes `src/main/resources` (or compiled `target/classes` / `build/resources/main`) and, if a user launches an `Application` subclass directly without `Launcher.java`, detects `javafx-*.jar` on the classpath and automatically adds `--module-path <javafx-jars> --add-modules javafx.controls,javafx.fxml` so Run & Debug never fail with `"JavaFX runtime components are missing"`.

**Exit criteria & verification:**
- Unit tests in `tests/WayfarerWanderer.Tests/` verify Maven & Gradle JavaFX project generation, `manifest.json` integrity, and `JvmLaunch.cs` automatic `--module-path` detection.
- End-to-end test generates a Maven JavaFX project, imports it through `ProjectHost`, builds it, and verifies `Launcher` and `App` appear in `MainClasses` with `javafx-controls` & `javafx-fxml` on `Classpath.Runtime`.
- Update §1 Status Tracker.

**Session notes (done 2026-12-01, `d354ff0`):**
- *As built, where it differs from the plan above:*
  - The Gradle starter does not use `org.openjfx.javafxplugin`. JavaFX publishes no Gradle module metadata, so `build.gradle.kts` picks the platform classifier from `os.name`/`os.arch` and declares `javafx-base`, `-graphics`, `-controls` and `-fxml` with `isTransitive = false`. That puts the native jars on the runtime classpath without a third-party plugin on Gradle 9.7.1. The Maven starter relies on JavaFX's own OS profiles and runs with `javafx-maven-plugin` 0.0.8 (`javafx:run`, `mainClass` = `Launcher`).
  - JavaFX version: `21.0.7` on JDK 21 and newer, `17.0.14` below (`ProjectGenerator.JavaFxVersionFor`). The versions are recorded in `manifest.json` (`javafx`, `javafxLegacy`, `javafxMavenPlugin`), and a test checks them against the constants.
  - Direct launch (`DirectJvmLaunchAdapter`, which Run uses for direct launches and Debug always uses) moves every `javafx-*.jar` that holds `module-info.class` to `--module-path`, adds them with `--add-modules`, and drops Maven's empty JavaFX jars from `-cp`. It does this for **any** main class whenever such jars are on the classpath, not only for `Application` subclasses. This is JavaFX's supported layout and needs no class inspection. VM options that already set `--module-path`, `-p` or `--add-modules` turn it off. The main source set's existing outputs missing from the classpath are added at its end.
  - *Add › JavaFX View…* is listed only in folders that are a package under a main Java or resources root (the snapshot's roots, or the `src/main/{java,resources}` convention before import). A name ending in `Controller` loses that suffix. The controller and the `.fxml` are created together or not at all.
- *Verification run:*
  - `dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build --filter "FullyQualifiedName~JavaFxLaunchTests|FullyQualifiedName~NewProjectDialogTests|FullyQualifiedName~ExplorerActionsTests|FullyQualifiedName~NewProjectTests"`: generation, manifest, launch module-path, dialog and Explorer tests, plus `NewProjectTests.JavaFxStarterImportsBuildsAndPutsJavaFxOnTheRuntimeClasspath` (Maven + Gradle: import, `test` build, `Launcher`/`App` in `MainClasses`, JavaFX on `Classpath.Runtime` and on the module path of a direct `App` launch).
  - `WAYFARER_DEBUG_ACCEPTANCE=1 dotnet test … --filter FullyQualifiedName~JavaFxLaunchTests.DebuggingAJavaFxStarter`: Maven + Gradle, a breakpoint in `MainController.initialize()` is hit with `Launcher` and with `App` as the main class (opens the window for a moment).
  - Manual: the starters' own Run tasks (`mvnw javafx:run`, `gradlew run`) open the window on JDK 24.
- *Codex review (gpt-6.2-astra, high), fixed in `62836dc`:*
  - `starter.json` now names a Maven or Gradle root module `.`, matching the import. This fixes every Maven and Gradle starter: before, Run and Debug never matched their saved configuration.
  - The Maven starter names `Launcher` through `exec-maven-plugin` (`${exec.mainClass}`), so the import lists it first and marks it configured.
  - Only OpenJFX's own jars (`javafx-{base,graphics,controls,fxml,media,swing,web}-<version>`) move to the module path.
  - `--add-modules` in VM options no longer turns the module-path handling off.
  - `javafx:run` passes the program's arguments as `-Djavafx.args`.
  - *JavaFX View* keeps the main-source-set root it was opened in and applies the `src/main` convention only before import. It writes the controller with `SaveNewOnly`, and names made only of `_` and `$` are refused.
- *Known limitation (ARM), not fixed:* JavaFX 21.0.2+ and 17.0.x publish no `linux-aarch64` jars on Maven Central (21, 21.0.1 and 22+ do). No version publishes `win-aarch64`. A JavaFX starter therefore does not build on Linux ARM, and on Windows ARM it needs an x64 JDK. A fix means choosing a different JavaFX version per platform in both templates, or warning in New Project.
- *Review findings not taken:*
  - Choosing between several platform jars of one module (neither starter produces that).
  - `opens` directives for new packages in modular projects (the starters are not modular; better handled with Step 5's controller sync).
  - A UTF-8 declaration vs a `.editorconfig` non-UTF-8 charset for `.fxml`.
  - Java-keyword package folders. *New Java Class* has the same gap.
- *For later:* on JDK 24+ JavaFX 21 prints native-access and `sun.misc.Unsafe` warnings. Adding `--enable-native-access=javafx.graphics` to the direct launch would silence the first. `WelcomeTests.WelcomeShowsWhileNothingIsOpenAndSaysWayfarer` was already failing before this step (it expects version `0.1.0`).

---

### Step 2 — Out-of-Process Real JavaFX Previewer (`jvm/fxml-previewer`)

**Goal:** Build and package a standalone JavaFX offscreen previewer (`jvm/fxml-previewer`) that speaks the exact vendored `Passenger.Core.PreviewWire` JSON-lines protocol over `stdin`/`stdout`, rendering real JavaFX PNGs + exact `PreviewBox[]` rectangles for any `.fxml` file.

**Read first:**
- `vendor/passenger/src/Passenger.Core/PreviewWire.cs`
- `vendor/passenger/src/Passenger.Core/PreviewRequests.cs`
- `src/WayfarerWanderer.Jvm/JvmHost.targets`
- `tools/build-jvm-host.py`
- Reference (optional, via GitHub if needed): `Zaneris/passenger` `src/Passenger.WpfPreview/Previewer.cs` & `LooseXaml.cs`

**Changes:**
1. **New Gradle subproject `jvm/fxml-previewer/`** (staged to `artifacts/fxml-previewer/fxml-previewer.jar` alongside `jvm-host/` via `JvmHost.targets` or a companion `FxmlPreviewer.targets`):
   - Keep zero heavy runtime dependencies beyond JDK stdlib + `javafx-graphics`/`javafx-controls`/`javafx-fxml` provided by the **target project's own runtime classpath** (compileOnly in `fxml-previewer`'s Gradle build!). A tiny minimal JSON reader/writer (or reusing Gson/Jackson already in `jvm/project-host`) keeps the jar tiny.
2. **Protocol & stdio isolation (`FxmlPreviewMain.java`):**
   - Save real `System.out` as the JSON-lines protocol writer (UTF-8, auto-flush), then redirect `System.out` to `System.err` so any user constructor/logging never corrupts the wire.
   - Start a reader thread reading `PreviewRequest` JSON lines with latest-wins coalescing (identical to `PreviewRequests<T>`).
   - Start JavaFX toolkit once via `Platform.startup(() -> {})` with `Platform.setImplicitExit(false)` — never call `Stage.show()`, so no window flashes on the user's desktop.
3. **Design-safe FXML preprocessing & `(Line, Column)` tracking (`LooseFxml.java`):**
   - Parse the incoming `request.xaml` with StAX (`XMLInputFactory` with `Location` enabled) or SAX `Locator`:
     - Strip `fx:controller="..."` (so design mode never executes arbitrary user constructors/DB/network code during typing!).
     - Strip `onAction="#..."`, `onMouseClicked="#..."`, etc. (so `FXMLLoader` never throws `LoadException: No controller specified` when loading handler attributes!).
     - Inject a benign marker attribute or custom `BuilderFactory` / `userData` key (e.g., rewrite start tags or wrap `FXMLLoader`'s `Node` creation via a `Map<Node, SourceLoc>` populated via custom `BuilderFactory` + StAX location tracking) so every instantiated `javafx.scene.Node` records its exact 1-based `(Line, Column)` in the original untouched FXML text!
   - Also record any stylesheet URIs or relative `@...` resource paths resolved against `request.path`'s directory / `target/classes` / `build/resources/main` (fallback to `src/main/resources` for unsaved/unbuilt edits).
4. **Offscreen Layout, Bounding Boxes & PNG Snapshot (`FxmlRenderer.java`):**
   - On the JavaFX Application Thread:
     - Load `Object root = loader.load(stream)`. If `root` is not a `Parent`/`Node`, return `PreviewKinds.Nothing` with a helpful message.
     - Attach `Parent` into an offscreen `Scene` (wrapping a non-`Parent` `Node` in a `StackPane` if needed). Apply any project CSS stylesheets referenced via `stylesheets`.
     - Run `root.applyCss(); root.layout();` (using `prefWidth`/`prefHeight` or default preview dimensions if unconstrained).
     - Check `PreviewWire.Largest` (8192 px guard).
     - Walk the scene graph in pre-order (parents before children — matching Passenger's `XamlPreview.Elements` contract) and for every `Node` with a recorded `(Line, Column)`, compute `Bounds b = node.localToScene(node.getBoundsInLocal())` and emit `PreviewBox(line, col, b.getMinX(), b.getMinY(), b.getWidth(), b.getHeight())`.
     - Snapshot with `SnapshotParameters` scaled by `Transform.scale(scale, scale)` into a `WritableImage`, encode to PNG (using `javax.imageio.ImageIO` + `SwingFXUtils` or a tiny pure-Java PNG encoder using `java.util.zip.Deflater` so `javafx.swing` is **not** required!). *Prefer a ~60-line pure-Java `Deflater` PNG encoder so projects without `javafx-swing` work out of the box!*
     - Catch `LoadException` / `XMLStreamException` and return `PreviewKinds.Error` with `Message`, `Line`, and `Column`.
5. **Headless Linux / CI note:**
   - Document & handle running on Linux (Wayland/X11) and headless CI (`xvfb-run` or Monocle if needed in CI tests).

**Exit criteria & verification:**
- Gradle tests inside `jvm/fxml-previewer` feed sample FXML (including CS121's `TempConverter` with `fx:controller` and `onAction="#onConvert"` and invalid XML error cases) through stdin and assert:
  - Valid `PreviewReply` with `Kind == "frame"`, non-empty valid PNG header (`\x89PNG`), and accurate `PreviewBox` lines matching `<VBox>`, `<HBox>`, `<TextField>`, `<ComboBox>`, `<Button>`, `<Label>`.
  - Invalid XML returns `Kind == "error"` with non-null `Line` and `Column`.
  - C# deserialization test confirms `PreviewWire.Reply` reads the Java helper's JSON output losslessly.
- Update §1 Status Tracker.

**Session notes (done 2026-12-01, `ddea237`):**
- *As built, where it differs from the plan above:*
  - `jvm/fxml-previewer` is a subproject of `jvm/project-host`'s Gradle build (`settings.gradle.kts` points `:fxml-previewer` at `../fxml-previewer`). It shares the host's wrapper, repositories, `-Werror` lint, dependency locks (`jvm/fxml-previewer/gradle.lockfile`) and `gradle/verification-metadata.xml`. The new `stagePreviewer` task stages `fxml-previewer.jar` alone. `tools/build-jvm-host.py` (new `--previewer-stage`) runs both stage tasks in one Gradle call. `JvmHost.targets` builds both and carries `fxml-previewer/` beside `jvm-host/`, and the release workflow checks the jar is published.
  - JavaFX is `compileOnly`: 17.0.14's API, from the `linux` jars, since the API is the same on every platform. Classes target `--release 17`. The tests run on this machine's 21.0.7 jars; verification hashes are recorded for `win`, `linux`, `mac` and `mac-aarch64` (`-PjavafxPlatform=` picks another). The jar has no dependencies: a small JSON reader and writer (`Json`, `Wire`) and a pure-Java PNG encoder (`Png`: RGBA, Sub filter, `Deflater`).
  - Main class `wayfarer.preview.FxmlPreviewMain`. Step 3 runs it as `java -cp fxml-previewer.jar<sep><project runtime classpath> wayfarer.preview.FxmlPreviewMain` on the project's JDK. JavaFX on the plain classpath works (it prints the "unsupported configuration" warning to stderr). C#: `FxmlPreviewRequest` (a `PreviewRequest` with `ResourceRoots`) and `FxmlPreviewer.Locate()`/`MainClass` in `src/WayfarerWanderer.Jvm/FxmlPreview.cs`.
  - *Location tracking:* `LooseFxml` scans the text itself instead of using StAX locations, because JDK StAX reports the end of a start tag and the wire wants the element's name. It gives every instance element without an `fx:id` an `fx:id="wayfarer$preview$N"` (and declares `xmlns:fx` on the root when needed), then reads the nodes back from `FXMLLoader.getNamespace()`. A file's own `fx:id`s are kept, so `$refs` still work, and the generated ids are cleared from `Node.id` before CSS runs. Removed text becomes spaces and line breaks stay, so the loader's line numbers are the original's. It also blanks `<fx:script>`, `<?language?>` and every `on…` attribute on instance elements, rewrites `fx:root` to its `type`, and draws `%key` text as the key.
  - *Includes and resources:* the file loads at an `fxpreview://g<N>/<path>` URL (`PreviewUrls`, registered as a `URLStreamHandlerProvider` service). Relative names (`@styles.css`, `fx:include`, CSS `url(...)`) are read from disk through it. Included `.fxml` files go through `LooseFxml` too, so their controllers are never made. A name that is not beside the file is looked up under the other resource roots: the request's `resourceRoots`, then for a file under `src/main/{resources,java}` that folder plus `target/classes` and `build/resources/main`. A new `g<N>` for every drawing keeps JavaFX's stylesheet and image caches from showing an old saved CSS. The same roots form a `URLClassLoader` set as the loader's and the FX thread's context class loader, for classpath-style `stylesheets`.
  - *Boxes* use `localToScene(getLayoutBounds())`, not `getBoundsInLocal()`. A Parent's local bounds grow with overflowing children and effects, while its layout bounds are its own box. The walk is pre-order over `getChildrenUnmodifiable()`, so content inside skins (ScrollPane, TabPane…) is found too, and invisible subtrees are skipped. Size: the root's pref size (by content bias), with 600 × 400 for a root that asks for none. A design over `PreviewWire.Largest` answers `nothing` with `PreviewWire.TooLarge`'s message. The snapshot uses a white fill and a `Transform.scale` with an explicit viewport, so pixels line up with the boxes.
  - *Errors:* XML that is not well-formed returns StAX's line, column and message. A load error's line comes from `FXMLLoader`'s trace and moves to the start of the element the loader was reading (`LooseFxml.Result.near`), which gives the column. Errors inside an included file say `In <file>:` and point at the `fx:include`.
  - *Headless:* there is no Monocle (it isn't in the OpenJFX jars). Without a display JavaFX can't start, so every request answers `nothing`, with an `xvfb-run` hint on Linux. Without JavaFX on the classpath, every request says to add `javafx-controls`/`javafx-fxml`. On Linux without `DISPLAY`/`WAYLAND_DISPLAY` the drawing tests are skipped (README → JVM workflows).
- *Verification run (Windows, Temurin 24):*
  - `python tools/build-jvm-host.py --test`, and `jvm/project-host/gradlew :fxml-previewer:test --rerun`: 21 previewer tests plus the host's 29. `PreviewerProcessTest` starts the real previewer process with JavaFX on its classpath. It checks the TempConverter frame (PNG header and size, the boxes of `VBox`, `HBox`, `TextField`, `ComboBox`, `Button` and `Label` in pre-order at their names, the HBox spacing, `@temp-converter.css` applied). It also checks: scale 2 doubles the pixels but not the boxes; malformed XML gives line 3 plus a column; `<Buttton>` gives line 3, column 6; an include whose controller throws still draws; a control that prints to `System.out` doesn't corrupt the wire; empty, non-node, too large and empty-pane files; and the no-JavaFX process. `WireExamplesTest` checks the Java writer against `jvm/fxml-previewer/protocol/*.json` byte for byte and reads `request.json`.
  - `dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build --filter "FullyQualifiedName~FxmlPreviewWireTests|FullyQualifiedName~ProjectHostTests"`: `PreviewWire.Reply` reads the golden frame, error and nothing replies with every field, and writes them back as the same JSON. `FxmlPreviewRequest` serializes to exactly the JSON `request.json` holds.
  - Manual: the staged `artifacts/fxml-previewer/fxml-previewer.jar` with the JavaFX 21.0.7 jars draws the TempConverter at 1.5× with its CSS. Three requests sent at once while the toolkit started got one reply (sequence 3), and the process exited 0 when its input closed. The class files are version 61 (Java 17).
- *Not covered:* the previewer has not run on macOS or Linux, on JDK 17, or with JavaFX 17 at runtime. UNC paths (`\\server\share`) don't round-trip through `fxpreview:` URLs. A `${controller.x}` expression fails to load, since there is no controller. Unsaved edits to an included file or a stylesheet aren't seen (they're read from disk). A custom control that hangs blocks the FX thread; Step 3's host should restart the process after a timeout.

---

### Step 3 — Live `Code | Split` FXML Preview Pane in `EditorWindow`

**Goal:** Opening any `.fxml` file in a trusted JavaFX project shows a `Code | Split` toggle (`Segments<FxmlViewMode>`) in the editor tab bar; **Split** displays the real JavaFX PNG beside `CodeEditor`, updating live 400 ms after typing pauses, with bidirectional click-to-tag and caret-to-outline highlighting (matching the top half of [`docs/mockups/javafx-fxml-designer.png`](mockups/javafx-fxml-designer.png)).

**Read first:**
- `src/WayfarerWanderer.App/EditorWindow.NavigationBar.cs`
- `src/WayfarerWanderer.App/EditorWindow.Diffs.cs` (lines 1–60)
- `src/WayfarerWanderer.App/EditorWindow.Tabs.cs`
- `src/WayfarerWanderer.App/Shell/Segments.cs`
- `src/WayfarerWanderer.App/Shell/HairlineSplitter.cs`
- `vendor/passenger/src/Passenger.Text/AnchoredList.cs`
- Reference (optional): `Zaneris/passenger` `src/Passenger.App/Xaml/ChildPreviewHost.cs` & `XamlPreviewPane.cs`

**Changes:**
1. **`FxmlPreviewHost.cs` (`WayfarerWanderer.App/Fxml/`):**
   - Port Passenger's `ChildPreviewHost` pattern to launch `java` (from `module.RuntimeToolchain.Home`) with `fxml-previewer.jar` + module's runtime classpath (and JavaFX `--module-path`/`--add-modules` when needed).
   - Manage process lifecycle: lazy start when a `.fxml` preview is visible, `KeptHidden = 1` so switching to `Controller.java` and back is instant, clean disposal on tab close / workspace close, and automatic restart after `Build` completes.
   - Respect `Session.IsTrusted` (never launch in Restricted Mode).
2. **`FxmlPreviewModel.cs` (`WayfarerWanderer.App/Fxml/`):**
   - Owns `Bitmap? Frame`, `Size FrameSize`, `string Status`, `string? Error`, `IReadOnlyList<PreviewNote> Notes`, and `AnchoredList<FxmlPreviewElement>` mapping `PreviewBox(Line, Column, ...)` onto `TextRange`s of the `TextDocument` snapshot (start tag + whole element range).
   - 400 ms `Debounce` on `TextDocument` changes; 150 ms `Debounce` on pane resize / DPI scale changes.
3. **`FxmlPreviewPane.cs` (`WayfarerWanderer.App/Fxml/`):**
   - Header bar: `"Preview"`, live status/timing, design-size chooser (`Design size`, `380 × 260`, `640 × 480`, `800 × 600`).
   - Error banner (non-destructive: stays over the last valid frame when XML is temporarily incomplete while typing!).
   - Scaled `Image` + transparent `Canvas` overlay with Trail Amber selection `Border` + tag label badge (`Button #convertBtn · L13`).
   - Pointer hit-testing: clicking the frame picks the smallest (deepest) `PreviewBox` under the pointer and selects its start tag in `CodeEditor`.
   - Compact bottom read-only properties strip (showing selected element's FXML attributes + line numbers; becomes the stepping stone for Step 4's full Inspector).
4. **Editor host integration (`EditorWindow.Fxml.cs` + `EditorWindow.NavigationBar.cs`):**
   - Upgrade `Grid center` in `EditorWindow.NavigationBar.cs` so `.fxml` tabs show a right-aligned `Segments<FxmlViewMode>` (`Code | Split | Design` — with `Design` disabled/tooltipped until Step 4, or wired as a placeholder) plus a `Controller ↗` jump button.
   - Persist last chosen mode (`Code` vs `Split`) per workspace in `EditorApplication.State`.
   - Feed FXML element hierarchy into `NavigationBar` breadcrumbs (`temp-converter.fxml › VBox › Button#convertBtn`).

**Exit criteria & verification:**
- Headless Avalonia test (`FxmlPreviewPaneTests.cs`) using a stubbed/mock `IFxmlPreviewTransport` verifies:
  - Switching `Code` ↔ `Split` shows/hides the preview pane without losing `CodeEditor` focus or unsaved edits.
  - Clicking a `PreviewBox` moves `CodeEditor` caret to that tag's line/column.
  - Moving `CodeEditor` caret updates `FxmlPreviewPane.Outlined` to the matching `PreviewBox`.
  - Restricted (untrusted) workspace never spawns the previewer process.
- Live manual check (via `run-wayfarer` skill) opening the Step 1 JavaFX fixture and editing `main-view.fxml` live.
- Update §1 Status Tracker.

**Session notes (done 2026-12-01, `9e7005d`):**
- *As built, where it differs from the plan above:*
  - The `Code | Split | Design` segments and `Controller ↗` are on the tab strip's end, as in the mockup: `EditorTabs.Tools` is a new slot docked past the hidden-tabs button (at the bottom of side tabs). `Design` is disabled, with a tooltip, until Step 4. Changing mode gives the keys back to the editor.
  - `EditorWindow.EditorArea()` (in `EditorWindow.Fxml.cs`) replaces `Grid center`. It holds the editor, a `HairlineDivider` and the pane in a three-column grid, with the inline diff spanning all three. The pane follows `FileShown()` and the editor's `IsVisible`, so an inline diff or the Welcome screen hides it.
  - *Transport and host:* `IFxmlPreviewTransport` (send a request; replies and the end are raised on any thread) with `FxmlPreviewProcess`, the real one: `java -cp fxml-previewer.jar<sep><runtime classpath + main outputs> wayfarer.preview.FxmlPreviewMain` on the module's runtime JDK, built by `FxmlPreviewer.Command` in `WayfarerWanderer.Jvm`. JavaFX stays on the plain classpath, as Step 2 tested, so no `--module-path`. `FxmlPreviewHost` holds one process per module key (`KeptHidden = 1`). It starts it lazily on the first drawing, keeps it while the pane is hidden or the controller is shown, and stops it when the last `.fxml` tab closes, the folder changes or the window closes. It is restarted after `BuildEnded` or `SnapshotChanged`, and after 30 s without an answer (`HungAfter`, for a control that hangs the FX thread). `Connect` is the seam tests replace.
  - *Trust gate:* `EditorWindow.SendFxmlPreview` refuses, before the host is asked, while `Session.IsTrusted` is false. The pane then says `FxmlPreviewRestricted`. A trusted folder whose project is not read yet passes a target with no module, and the real transport answers "The preview draws once the project is read". Trusting the folder, or the import ending, draws again.
  - *Model:* `FxmlPreviewModel` sends the whole text 400 ms after typing pauses (`Debounce`). The scale is the window's render scaling × the zoom that fits the frame, and a change redraws after 150 ms. Each sent text's elements are marked in the document (`AnchoredList<FxmlElement>`, the last 4 kept), so a reply that arrives after more typing still lands on the right ranges. The frame's boxes become `AnchoredList<FxmlPreviewElement>` (box + whole element range + name offset + attributes). Replies older than one already shown are dropped. An `error` reply leaves the last frame and lays a banner over it ("Line 21, column 10: …"). A `nothing` reply or a process end drops the frame and shows why.
  - *FXML text:* `FxmlElements` (`Fxml/FxmlElements.cs`) is a tolerant scanner for half-typed text. It handles comments, PIs, CDATA and DOCTYPE, treats unclosed elements as running to the text's end, and skips stray end tags. A box is matched to the element whose name starts at its (line, column), falling back to the innermost element there. The same scan feeds the navigation bar's outline (`VBox › Button#convertBtn`, instance elements only; property elements such as `<padding>` are skipped) and `Controller ↗`, which looks up `fx:controller` under the module's main Java/Kotlin roots, then `src/main/{java,kotlin}` and `src`.
  - *Pane:* header (`Preview`, status `Starting…` / `Drawing…` / `Live (70 ms)` / `Error`, design-size chooser), the frame shrunk to fit and centred, a Trail Amber (`Accent`) outline with a `Button #liveBtn · L21` tag, and a read-only strip of the outlined element's attributes plus any notes. A click picks the smallest box under the pointer, puts the caret on the tag's name and gives the editor the keys. Moving the caret outlines the innermost element whose range holds it.
  - *Design size (a wire change):* the wire had no size field, so `FxmlPreviewRequest` gained optional `width`/`height` in the design's units (left out when null, so `request.json` is unchanged). The Java `Wire.Request` reads them (0 = the root's own; out-of-range values are ignored), and `FxmlRenderer` lays the root out at them.
  - The mode (`Code`/`Split`) is kept per folder in the new global state document `fxmlViews.json` (`FxmlViewState`, folder → mode).
- *Verification run (Windows, Temurin 24):*
  - `dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build --filter "FullyQualifiedName~FxmlPreviewPaneTests|FullyQualifiedName~FxmlPreviewWireTests"`: 11 passed. `FxmlPreviewPaneTests` uses a stub transport that draws a 200 × 120 PNG with boxes at the tags of the text it is sent. It checks: Code ↔ Split keeps the editor's focus, document and unsaved edit, and the kept previewer serves Split again and the controller round trip (one start); a click goes to the Button's and the VBox's name positions; the caret outlines the Label, then the Button after lines are inserted above it (anchored), then nothing in a comment; typing redraws after the pause with boxes on the moved lines; an error keeps the last frame; the design size reaches the request; a restricted folder never calls `Connect`, even after typing; the navigation bar outline; the half-typed scanner; host keep/restart; `FxmlPreviewer.Command` and the request's width/height JSON.
  - `python tools/build-jvm-host.py --test`: the previewer's 22 Gradle tests (the new `aDesignSizeLaysTheRootOutAtIt` gives a 640 × 480 PNG with the HBox filling the wider VBox) and the host's tests pass; the jar is staged.
  - Editor UI suites (`EditorWindowTests`, `StatusBarTests`, `EditorNavigationTests`, `NoPassengerInUiTests`, `ToolDockTests`, `EditorHostTests`, `AccessibilityTests`, `EditorSettingsTests`, `NavigationTests`): 57 passed.
  - Live check (`run-wayfarer`, headless picture with the **real** previewer): a temporary test generated the Step 1 Maven JavaFX starter, imported it trusted, opened `main-view.fxml` in Split, clicked a control, inserted `<Button fx:id="liveBtn" text="Added live — ×"/>` (redrawn in about 70 ms and outlined at L21), then typed `<Buttton ` (the error banner appeared over the last frame). The test was deleted afterwards.
- *Codex review of Steps 2 and 3 (gpt-5.6-sol, high, `codex review --base d2340f2`), fixed in `9b5ed43`:* four P2 findings, all in Step 3's app side and all fixed, each with a test that fails without its fix. Nothing was found in Step 2's previewer.
  - `FxmlPreviewHost` stops its hang timer only when the newest request sent is answered. Before, an older drawing's answer stopped it while a newer one was still out, so a custom control that hung on that newer drawing was never restarted (`AnOlderAnswerLeavesTheNewerDrawingWatchedForAHang`).
  - An error clears the model's `Empty`, so typing broken FXML into an empty file shows the error alone, not over the stale "nothing to draw" (`AnErrorAfterNothingDrewShowsTheErrorAlone`).
  - *Controller ↗* follows edits to `fx:controller`: it is refreshed with the FXML outline once editing pauses, not only when the file is shown (`TheControllerButtonFollowsEditsToFxController`).
  - Closing the last `.fxml` tab while another tab is shown, from the tab strip or by deleting the file, stops the previewer kept hidden (`ClosingTheLastFxmlTabBehindAnotherStopsThePreviewer`).
  - Verified with the `Fxml|Explorer|Tab|Navigation|Breadcrumb|JavaFx` test filter: 88 passed, 2 skipped.
- *Not covered / for later:*
  - The real window was not driven by hand (the pictures are headless renders of the real `EditorWindow`). The preview has not run on macOS or Linux.
  - Drag-to-resize of the split is the `HairlineDivider`'s; its width is not kept.
  - Unsaved edits to an included `.fxml` or a stylesheet are still read from disk (Step 2's limit).
  - The navigation bar's caret path follows its own debounce, so it can lag one pause behind fast edits.
  - A half-typed tag (`<Buttton <Button …/>`) shows in the outline as a parent until it is finished.

---

### Step 4 — Interactive Visual Designer (`Design` Mode: Palette, Component Tree, Drag-and-Drop & Editable Inspector)

**Goal:** Enable **Design** mode in `Segments<FxmlViewMode>` with CS121 Lecture 11's full 4-pane visual builder (matching the bottom half of [`docs/mockups/javafx-fxml-designer.png`](mockups/javafx-fxml-designer.png)): **Palette** + **Component Tree** (left), interactive **Real JavaFX Canvas** with drag-and-drop guides (center), and **Editable Property / Layout / Events Inspector** (right) — all editing `TextDocument` atomically.

**Read first:**
- `docs/mockups/javafx-fxml-designer.png`
- `src/WayfarerWanderer.App/Fxml/` (files created in Step 3)
- `src/WayfarerWanderer.App/Shell/TreeList.cs`
- `src/WayfarerWanderer.App/Shell/EditableTable.cs`
- `src/WayfarerWanderer.App/Shell/Docking/DragGesture.cs` & `DropOverlay.cs`
- `vendor/passenger/src/Passenger.Text/TextDocument.cs` & `MarkupIndent.cs`

**Changes:**
1. **`FxmlDocumentModel.cs` & `FxmlTextEdits.cs` (`WayfarerWanderer.App/Fxml/`):**
   - Parse `TextDocument.Snapshot` into a lightweight span-accurate FXML tree (`FxmlNode`: tag name, `fx:id`, attributes with exact value spans, start-tag span, whole-element span, children, container capability).
   - Pure, well-tested XML edit builders returning `TextEdit[]` (preserving existing indentation via `MarkupIndent` and comments/imports):
     - `SetAttribute(node, name, value)` / `RemoveAttribute(node, name)`
     - `InsertChild(container, index, controlTemplate)` (also ensures missing `<?import javafx.scene.control.CheckBox?>` processing instruction is inserted at top of file!)
     - `DeleteNode(node)` / `MoveNode(node, targetContainer, targetIndex)`
   - Every operation applies through `Editor.Document` as **one Undo entry** (`Ctrl+Z` reverts both the tag insertion and its `<?import ...?>` line together).
2. **`FxmlPalette.cs`:**
   - Curated CS121-ready control catalog grouped into **Containers** (`VBox`, `HBox`, `GridPane`, `BorderPane`, `StackPane`, `AnchorPane`) and **Controls** (`Label`, `TextField`, `PasswordField`, `Button`, `ComboBox`, `CheckBox`, `RadioButton`, `TextArea`, `ListView`, `Separator`), each with default XML snippet, required `<?import?>`, and container-drop rules.
   - Uses `DragGesture<PaletteEntry>` + `DropOverlay` over both the **Canvas** (computing container hit & vertical/horizontal child insertion slot from real `PreviewBox[]`) and the **Component Tree** (so precise nesting inside empty containers like `BorderPane` regions is effortless!).
3. **`FxmlComponentTree.cs`:**
   - Built on `Shell/TreeList.cs`, showing `TagName #fxId` and key hint (`spacing=12`, `"Μετατροπή"`).
   - Bidirectional selection sync with Canvas & Inspector; supports `Delete` key, Up/Down keyboard navigation, and drag-reordering.
4. **`FxmlInspector.cs`:**
   - Three tabs: **Properties** (`fx:id`, `text`, `promptText`, `styleClass`, `disable`, `defaultButton`, etc. per control metadata), **Layout** (`spacing`, `padding`, `alignment`, `prefWidth`, `prefHeight`, `maxWidth`, `GridPane.rowIndex`/`columnIndex`, `HBox.hgrow`), and **Events** (`onAction`, `onMouseClicked`, `onKeyPressed`).
   - Editing any field debounces/commits on Enter or blur as a clean `TextEdit` → `FxmlPreviewHost` re-renders the real JavaFX frame in ~30 ms.
5. **`FxmlDesignerView.cs`:**
   - Composes Left (`FxmlPalette` / `HairlineDivider` / `FxmlComponentTree`) │ `HairlineDivider` │ Center (`FxmlPreviewPane` in interactive mode) │ `HairlineDivider` │ Right (`FxmlInspector`).
   - Wired to the `Design` segment in `EditorWindow.Fxml.cs`.

**Exit criteria & verification:**
- Pure unit tests for `FxmlTextEdits` (attribute add/update/delete, child insert with auto `<?import?>`, self-closing `<VBox/>` expansion into `<VBox>...</VBox>`, node delete, node move).
- Headless Avalonia tests verifying:
  - Dragging `CheckBox` onto a `VBox` inserts `<CheckBox .../>` + `<?import javafx.scene.control.CheckBox?>`, and a single `Undo` restores the exact original FXML text.
  - Editing `text` in `FxmlInspector` updates `TextDocument` cleanly.
  - Deleting a selected node in `FxmlComponentTree` removes it in one Undo step.
- Render a real window screenshot (via `run-wayfarer` skill) comparing against `docs/mockups/javafx-fxml-designer.png`.
- Update §1 Status Tracker.

**Session notes (done 2026-12-02, committed in `ceb1c01`):**
- *As built, where it differs from the plan above:*
  - *Layout:* `FxmlDesignerView` is a coordinator, not one control: it owns `Left` (Palette over Component Tree, a draggable `HairlineDivider` between, sharing the height 4:5) and `Right` (Inspector). `EditorWindow.EditorArea()` now returns an outer grid `designArea` (`Left | divider | editor area | divider | Right`, 250 / 300 px sides) round Step 3's grid. The canvas **is** Step 3's `FxmlPreviewPane` (one pane, one model, one previewer), with `Designing = true`: titled `Canvas`, no attributes strip. In Design the editor stays `IsVisible` but gets a 0-width column (`MinWidth` 0), so its document, caret and undo history serve the designer and Step 3's show/hide logic is unchanged.
  - *One source of truth for selection:* the chosen element is the one the editor's caret is in. A tree row or canvas click moves the caret to the element's name; any caret move chooses the element in the tree, the Inspector and the canvas outline. Switching back to Code leaves the caret on the last chosen element.
  - *Edits:* every designer change goes through `CodeEditor.ApplyEdits` (one undo step, carets set to the new element's name). After each change the canvas redraws at once (`DrawNow`) instead of waiting out the 400 ms pause. In Design, Edit › Undo/Redo (and Ctrl+Z / Ctrl+Shift+Z from the sides) act on the hidden editor's text without taking the keys from the designer. Ctrl+Y is left alone: it is the keymap's delete-line.
  - *Text model:* `FxmlElements` now records attribute value spans (`ValueStart`, `End`), `SelfClosing` and `EndTagStart`. `FxmlDocumentModel` is read again from the text after every change and holds no document. It builds the object tree through `<children>`, BorderPane regions, `content`, `graphic`, `tabs` and `panes`, and leaves out property values (`<padding><Insets/>`, `<font>`…) and everything inside them.
  - *`FxmlTextEdits` does not use `MarkupIndent`:* that class is `internal` to `Passenger.Text` and answers Enter's indentation, not where a new element goes. Indentation is copied from the siblings, else the container's plus the editor's indent unit, with the file's line ending. Imports go after the last `<?import?>` (else after the XML declaration), and a `pkg.*` import counts. `InsertChild` opens a self-closing container (`<HBox/>` → `<HBox>…</HBox>`) and puts a BorderPane drop in its first empty region (`center`, `top`, `bottom`, `left`, `right`), wrapped in the region element. `DeleteNode` takes the element's own lines, and the region element when the element was its only child. `MoveNode` re-indents the moved lines and refuses a move into itself or back to the same place. Padding is the `<padding><Insets …/></padding>` element (`12`, `8 16` or `16 18 18 18`; one length writes `topRightBottomLeft`). Values are escaped for the attribute's own quote.
  - *Palette (`FxmlCatalog.Palette`):* the 6 containers and 10 controls from the plan, each with one self-closing snippet and its import. Drag onto the canvas (the slot among a container's children comes from the real boxes, across for HBox/FlowPane/TilePane, down otherwise, with a labelled `+ Drop <CheckBox> here (VBox child #3)` bar) or onto the tree (into a container row's middle, else before or after the row). A click (or Space/Enter) inserts after the chosen element, or into it when it is a container. Esc cancels a drag.
  - *Component Tree:* `TagName #fxId` (id in the accent colour) with a hint (`spacing=12`, or the text of an element with no `fx:id`). Delete deletes, Alt+Up/Alt+Down move among siblings, and rows drag to move. Rows keep their containers while the structure stays the same, and the chosen row takes the keys back when the rows are rebuilt.
  - *Inspector:* the three tabs, with properties per class and per parent from `FxmlCatalog.PropertiesOf`. Properties: `fx:id`, `text`, `promptText`, `styleClass`, `style`, and booleans as drop-downs (`defaultButton`, `cancelButton`, `selected`, `editable`, `wrapText`, `disable`, `visible`). Layout: `spacing`, `hgap`/`vgap`, `alignment` (Pos values), padding, pref/min/max sizes, and the parent's constraints (`GridPane.rowIndex`/`columnIndex`/`columnSpan`, `HBox.hgrow`, `VBox.vgrow`, `BorderPane.alignment`, `StackPane.alignment`, `AnchorPane.*Anchor`). Events: `onAction` (for action controls), `onMouseClicked`, `onKeyPressed`, under a heading that names the controller class. A typed field is taken on Enter or when it loses focus (Esc puts it back), a drop-down at once. An empty value removes the attribute, and a handler name gets its `#`. Fields are built through `FormRows`, not `EditableTable` (a two-column form, not a table of rows).
  - The `Design` mode is kept per folder like `Code`/`Split`. A restricted folder still starts no previewer in Design: the tree and Inspector work from the text alone.
- *Verification run (Windows, Temurin 24):*
  - `dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build --filter "FullyQualifiedName~FxmlTextEditsTests|FullyQualifiedName~FxmlDesignerTests|FullyQualifiedName~FxmlPreviewPaneTests"`: 24 passed. `FxmlTextEditsTests` (pure): attribute update/add/remove (own-line attribute, single quotes, entities); child insert with auto `<?import?>` (and none under a `*` import), exact text after and a single `Undo` back to the original; self-closing expansion; an open empty container; `<children>` with tabs and CRLF; BorderPane regions and region removal on delete; delete with its lines (and inline); move into another container, down, up, and refused moves; padding set/even/clear; the tree through property elements. `FxmlDesignerTests` (headless window, Step 3's stub previewer): a real mouse drag of `CheckBox` from the Palette onto the canvas below the Label inserts `<CheckBox text="CheckBox"/>` + `<?import javafx.scene.control.CheckBox?>`, the overlay lights up while dragging, Ctrl+Z from the tree restores the exact original text (nothing left to undo) and Ctrl+Shift+Z redoes it, and Code shows the same unsaved text. Inspector `text` (Enter), `defaultButton` (drop-down), `onAction` (`onGo` → `#onGo`, then removed) and VBox padding each make one undo step. Tree Delete, Alt+Down and a row drag each make one undo step, and a palette click inserts after the chosen element. Design is kept for the folder and a restricted folder starts no previewer.
  - Regression filter `Fxml|Explorer|Tab|Navigation|Breadcrumb|JavaFx|EditorWindowTests|StatusBarTests|NoPassengerInUiTests|ToolDockTests|EditorHostTests|AccessibilityTests|EditorSettingsTests|MainMenu`: 138 passed, 2 skipped (the opt-in `WAYFARER_DEBUG_ACCEPTANCE` debug tests).
  - Picture (`run-wayfarer`, headless, **real** previewer): a temporary test generated the Step 1 Maven JavaFX starter, imported it trusted, opened `main-view.fxml` in Design, added a CheckBox from the Palette (redrawn in about 54 ms) and chose the Button. The picture matches the mockup's bottom half: Palette and Component Tree (7 nodes), the canvas with `Button · L19` outlined, and the Inspector's Properties tab with `text = Greet` and `defaultButton = true`. The test was deleted afterwards.
- *Not covered / for later:*
  - The real window was not driven by hand. Canvas drags were checked headless with a stub frame, and the real-previewer picture used a click insert, not a drag.
  - No drag-to-move of elements on the canvas itself (only from the tree). There is no drop slot by row/column in a GridPane (a drop appends; set `GridPane.rowIndex`/`columnIndex` in the Inspector), and no BorderPane region chosen by pointer (the first empty one is used).
  - The Inspector's `fx:id` is a plain attribute: Step 5 adds the `@FXML` binding badge, Bind @FXML and Create Handler. The mockup's "Undo stack" status text is reduced to the last edit's words in the status bar.
  - The side widths and the Palette/Tree split are not kept between sessions.
- *Codex review (gpt-6.2-sol, high, `codex review --uncommitted`), fixed in `ceb1c01`:* 2 P1, 12 P2 and 2 P3. Fourteen are fixed, each with a test that fails without its fix (13 new tests: 6 in `FxmlTextEditsTests`, 7 in `FxmlDesignerTests`):
  - *P1, Inspector:* text typed in a field without Enter went to the element chosen next (the field's blur came after the switch). The Inspector now takes it for its own element as the choice changes (`SameElement`: same tag at the same place in the tree), and the designer keeps the new choice.
  - *P1, hidden editor:* choosing the tab again in Design focused the zero-width editor, which took typing. The editor's `GotFocus` in Design, and a file shown in Design while the editor had the keys, hand them to the component tree.
  - *Text edits:* the first `fx:` attribute brings `xmlns:fx` where nothing round the element declares it (on the root, in the same insertion). An `<?import?>` in a comment or CDATA no longer counts as an import, or as the place for a new one. `<fx:root type="…">` is looked up by its declared type (`FxmlNode.ClassName`). A parent's constraint (`VBox.vgrow`) on a child of a parent written by its full name imports that class. Moving or deleting the only child of a region keeps a comment written in it (the region stays).
  - *Inspector, catalog, view:* a field blurred unchanged writes nothing, and `text`/`promptText` keep their spaces. Padding and sizes are offered on `Region`s only (not `Group`, shapes, `ImageView`). Alt+Up/Down does nothing among a BorderPane's regions (it moved the child to the first empty region). The canvas guide uses the drawn children either side of the slot, passing over ones the frame has no box for. Undo/Redo from the sides follow the editor's keymap. A palette drag cancelled with Esc inserts nothing on release. Edit › Select All is off in Design unless a text box has the keys.
  - Follow-up completed: drops skip regions assigned by attribute (`center="$x"`), and the Inspector shows attribute-assigned padding (`padding="$insets"`) read-only.
  - Rerun: `FxmlTextEditsTests|FxmlDesignerTests|FxmlPreviewPaneTests` 37 passed; the regression filter above 151 passed, 2 skipped.

---

### Step 5 — `@FXML` Controller Sync, Create Handler & FXML Navigation

**Goal:** Complete the CS121 IntelliJ workflow parity ("right-click → Create Listener" + field binding) with clean JavaFX `@FXML` integration: binding `fx:id` inserts `@FXML private Type id;`, clicking **Create Handler** in the Inspector generates `@FXML private void onXxx(ActionEvent event)` in the controller and jumps the caret there, and `Ctrl+B` navigates between FXML and Java.

**Read first:**
- `src/WayfarerWanderer.App/Fxml/FxmlInspector.cs` & `FxmlDocumentModel.cs` (from Step 4)
- `src/WayfarerWanderer.App/EditorWindow.Navigation.cs`
- `src/WayfarerWanderer.App/EditorWindow.Declarations.cs`
- `src/WayfarerWanderer.App/CompletionModel.cs`

**Changes:**
1. **`FxmlControllerBridge.cs` (`WayfarerWanderer.App/Fxml/`):**
   - Resolve `fx:controller="edu.nup.TempConverterController"` to its `.java` file in the current module's source roots (`module.SourceRoots`).
   - Parse existing `@FXML` fields and handler method names in the controller (works on open unsaved `TextDocument` if open in a tab, or reads/opens the file cleanly — never overwrites unsaved student edits!).
   - **`EnsureFxmlField(controllerDoc, javafxType, fxId)`:** inserts `import javafx.scene.control.<Type>;`, `import javafx.fxml.FXML;` (if missing), and `@FXML\n    private <Type> <fxId>;` at the top of the class body as one undoable edit.
   - **`EnsureEventHandler(controllerDoc, handlerName, eventType)`:** sets `onAction="#<handlerName>"` in FXML, inserts `import javafx.event.ActionEvent;` (or `MouseEvent`/`KeyEvent`) + `@FXML\n    private void <handlerName>(ActionEvent event) {\n        \n    }` before the closing `}` of the controller class, switches to the controller tab, and places the caret inside the new method body.
   - Show green `@FXML ✓` status badge in `FxmlInspector` when `fx:id` is bound, or a one-click **`Bind @FXML`** button when missing.
2. **Navigation & `Controller ↗` button:**
   - Top-right `Controller ↗` button opens the paired controller `.java` file (and on a controller `.java` file that has `@FXML`, optional quick jump back to its `.fxml`).
   - `Ctrl+B` (Go to Declaration) on `fx:controller="..."`, `fx:id="..."`, or `onAction="#onConvert"` inside `.fxml` jumps straight to the class, `@FXML` field, or `@FXML` method in the Java controller.
3. **Lightweight FXML completion & diagnostics (bonus polish):**
   - Offer completion for common JavaFX tags, attributes (`fx:id`, `onAction`, `spacing`, `text`, `prefWidth`), and existing `#handlerMethod` names discovered in the bound controller.

**Exit criteria & verification:**
- Integration tests verifying:
  - Setting `fx:id="convertBtn"` + clicking **Bind @FXML** adds `@FXML private Button convertBtn;` and imports without clobbering existing methods or breaking formatting.
  - Clicking **Create Handler** on `onAction` creates `#onConvert` in FXML + `@FXML private void onConvert(ActionEvent event)` in Java, and a second click jumps directly to the existing method without duplicating it.
  - `Ctrl+B` on `onAction="#onConvert"` navigates to the exact line in `TempConverterController.java`.
- End-to-end CS121 Lecture 12 smoke test: build the entire **Temperature Converter** app using only Wayfarer's New Project → Design mode → Inspector Create Handler → Run & Debug!
- Update §1 Status Tracker.

**Session notes (done 2026-12-02, committed in `9c6787b`):**
- *As built, where it differs from the plan above:*
  - *`FxmlControllerBridge.cs` is pure:* `FxmlJavaController.Parse` reads the controller's text with a small tokenizer (comments, strings, text blocks, nested classes, lambda and array initializers passed over): package, imports, the class body's braces, and the fields and methods declared straight in it (name, type, `@FXML`, parameter count). `EnsureFxmlField` and `EnsureEventHandler` return `TextEdit`s of a text given plus the caret, so the window applies them. They take the text, not a `TextDocument`, so one path serves an open tab and a closed file. The FXML side of Create Handler (`onAction="#…"`) goes through the designer's `SetProperty`, as one undo step of the view.
  - *Where the code goes:* a field goes after the last `@FXML` field (a blank line before it when the fields are written a blank line apart, as the starter writes them), else at the top of the class body. A handler goes before the class's closing brace. Imports go after the last import (not sorted in), else after `package`. Indentation is copied from the first member, else the class line's plus four spaces (a tab in a tab-indented file), with the file's own line ending. A field of that name without `@FXML` gets the annotation; an existing `@FXML` field, or a method of the handler's name, is left as it is and the caret goes to its name. A field's type comes from the tag (fully named, imported by the view, the palette, a short JavaFX table, else the view's one `*` import). Event types: `onAction` → `ActionEvent`, `onMouse…` → `MouseEvent`, `onKey…` → `KeyEvent`, plus drag/scroll/context-menu; any other → `Event`. Handler names: the one written, else `on` + the `fx:id` minus `Btn`/`Button` (`convertBtn` → `onConvert`), with the event for anything but `onAction` (`onResultLabelKeyPressed`), else `on` + tag + `Action`.
  - *Open tab vs. closed file:* an open controller is edited in place (`TextDocument.Edit`, one undo step, unsaved, the student's unsaved edits kept, its tab's caret mapped through). A closed one is written with `FileText.SaveOver` (its encoding, BOM and breaks), as Replace in Files does, and the status bar says it was saved. Bind @FXML leaves the view shown. Create Handler opens the controller, lays the window out first (Design gave the editor no width, which scrolled it sideways), and puts the caret in the new body. A second click (now labelled **Go to Handler**) only navigates.
  - *Inspector:* beside `fx:id`, a green `@FXML ✓` (`Vcs_File_Added` token) or **Bind @FXML**; under each event field, **Create Handler** / **Go to Handler**, under the field rather than beside it so the narrow Inspector does not cut `onMouseClicked` short. They show only when the view names an `fx:controller`, and are disabled with the reason as a tooltip when it is not found or is Kotlin. A field still being typed is taken before the button acts. The window feeds the state through `FxmlDesignerView.Controllers` (read from the open tab, else from disk, cached by write time and length).
  - *Navigation:* Go to Declaration (F12 in the default keymap, Ctrl+B / Cmd+B in IntelliJ IDEA's) and Ctrl+click on `fx:controller`, `fx:id` or `on…="#handler"` in a `.fxml` go to the class name, field or method (Kotlin controllers: by `class`/`fun`/`val`/`var`), and say how to add one that is missing. Controller ↗ was already there from Step 3. On a `.java` file that has `@FXML`, the same button reads **FXML ↗** and opens the first `.fxml` under the folder whose root names that class (build and tool folders skipped).
  - *Completion & marks:* `FxmlAssist` is an `IFileAssist` (like `.gitignore`'s), so it uses the editor's existing completion list. It offers tags after `<` (the palette, more controls and panes, property elements), attributes in a start tag (the Inspector's per-class list plus `fx:id`, and `fx:controller` / `xmlns:fx` on the root, minus those written), and `#handler` names from the controller's methods with at most one parameter. It puts a warning on a `#handler` the controller does not declare.
- *Verification run (Windows, Temurin 24):*
  - `dotnet test tests/WayfarerWanderer.Tests -c Debug --no-build --filter "FullyQualifiedName~FxmlControllerBridgeTests|FullyQualifiedName~FxmlControllerSyncTests|FullyQualifiedName~FxmlTextEditsTests|FullyQualifiedName~FxmlDesignerTests|FullyQualifiedName~FxmlPreviewPaneTests|FullyQualifiedName~FxmlPreviewWireTests"`: 55 passed. `FxmlControllerBridgeTests` (pure): exact text of a bind in the starter controller (field + both imports), after the last bound field with methods untouched, blank-line spacing, an existing field kept or given `@FXML`, tabs + CRLF. Also a handler with its event import and the caret in its body, a second ensure adding nothing, an empty class and a one-line class, the parser past comments/strings/initializers/nested classes, attribute references, handler names and field types, and FXML completion (tags, attributes, handlers) and the missing-handler mark. `FxmlControllerSyncTests` (headless window, stub previewer): set `fx:id="convertBtn"` and click **Bind @FXML** → the closed `TempConverterController.java` gets exactly `@FXML private Button convertBtn;` and its import, the badge turns green, the view stays in Design. With the controller open with an unsaved edit, the field goes into the tab's text as one undo step and the disk is untouched. **Create Handler** on `onAction` writes `onAction="#onConvert"` and `@FXML private void onConvert(ActionEvent event)`, caret in the body, not scrolled. The second click (**Go to Handler**) only jumps to it. The keymap's Go to Declaration key on `#onConvert`, `fx:id` and `fx:controller` lands on the method, field and class lines (and the IntelliJ preset maps Ctrl+B to it). A missing handler says how to add it. FXML ↗ on the controller opens the view.
  - Regression filter (Step 4's plus `Completion|QuickDoc|GitIgnore|GitAttributes|FileAssist|QuickFix|Diagnostics`): 195 passed, 8 skipped (opt-in acceptance tests). The Codex reviewer's own full-suite run also reported JVM and Windows jump-list failures; it did not tie them to this change, and they were not chased here.
  - Smoke test (temporary headless test, deleted afterwards, **real** previewer and debugger): generated the Maven JavaFX starter (`edu.nup`), opened `main-view.fxml` in Design, and built the converter row from the Palette (TextField `celsiusField`, Button `convertBtn` "Convert", Label `fahrenheitLabel`). Each got its `fx:id` in the Inspector and **Bind @FXML**. Then **Create Handler** on the Button, the conversion typed into `onConvert`, Save All, then a debug session of `edu.nup.Launcher` stopped at the breakpoint in `initialize()`, so FXMLLoader injected every bound field and resolved `#onConvert`. No exception was printed. Pictures: the Inspector's Events tab with `#onConvert` / **Go to Handler** and the canvas redrawn in 25 ms; the Properties tab with `@FXML ✓`.
- *Not covered / for later:*
  - The converter was not clicked in a running window (the handler's body ran only as compiled code). The real window was not driven by hand.
  - ~~Stale missing-handler mark, imports not sorted, unknown control types, no rename sync, no `fx:controller` completion~~: closed by the follow-up below.
- *Follow-up (2026-12-02): the gaps above closed.*
  - *Rename sync:* changing an `fx:id` or an event's `#handler` in the Inspector renames the controller's field or method (`FxmlControllerBridge.RenameMember`), unless another element still names the old handler or the controller already has a member of the new name (the view then names that one). Rename (F2 / Shift+F6 in IntelliJ's keymap) on an `fx:id` or `#handler` in a `.fxml` file's code asks for the new name and renames it in the view (the `fx:id` with its `$name` / `${name…}` / `fx:reference source` references, or every event naming the handler) as one undo step, then in the controller. The Java side is renamed in the controller's file only, by its tokens: the declaration, a field's bare uses and `this.name`, a method's calls, `this.name(…)` and `this::name`. `other.name` is left alone. It refuses and changes nothing (the code Rename leaves the view as well) where the name is declared again in the class (a local, parameter, lambda parameter, nested class member, overload) or the new name already appears there, and says to use Rename Symbol. A non-private member's uses in other files are not renamed (the status line says so). The controller is edited like Bind: in place in its open tab, else written to disk, so undoing the view does not undo it.
  - *`fx:controller` completion:* the value completes the classes under the view's module's main source roots (else `src/main/java` / `src/main/kotlin`, else `src`), the ones named `…Controller` first, read off the UI thread.
  - *Stale mark:* an edit in an open `.java` / `.kt` tab (once typing pauses) or its save checks every open `.fxml` file's marks again, as does a rename written to a closed controller.
  - *Imports:* each new import is sorted in before the first import that sorts after it. Where a blank line parts the imports before and after it, it joins the group it shares more of its name with. Static imports stay after the others. With no import there, it goes after `package` as before.
  - *Types:* JavaFX's table of classes grew (menus, tables, trees, charts, shapes, media, web). Under several `*` imports, the one package known to hold the class wins: JavaFX's by the table, the project's by a `.java` / `.kt` file under its source roots (`com.acme.*` + `<Gauge>` → `com.acme.Gauge`, imported). Only a class neither knows still disables Bind with "import it by name".
  - *Tests:* 7 new in `FxmlControllerBridgeTests` (sorted imports, field and handler renames, refusals, view rename edits, `*`-import types, `fx:controller` completion) and 5 new in `FxmlControllerSyncTests` (Inspector `fx:id` rename, handler rename kept while another element names it, code Rename with a refusal and one undo step, mark cleared by an unsaved controller edit, a project control bound with its import). Three existing expectations changed to the sorted import order. The mark test was seen failing with the fix switched off; the others were written alongside the code.
- *Codex review (gpt-6.2-sol, high, `codex review --uncommitted`):* 1 P1 and 16 P2, all fixed. Eight new tests cover them (6 in `FxmlControllerBridgeTests`, 2 in `FxmlControllerSyncTests`). They were written after the fixes, so they were not seen failing first.
  - *P1, source roots:* an `fx:controller` value that is no dotted Java name (a path) is never looked up, and a controller is used only when it resolves under the open folder. Bind @FXML is disabled and says why.
  - *Handlers:* a made name is unused (another element's `#onButtonAction` → `onButtonAction2`). Only a method FXMLLoader can call counts as there: `@FXML` or public, at most one parameter. A private method of that name without `@FXML` is marked `@FXML` rather than duplicated, and the mark and completion use the same rule. Create Handler checks that the controller takes the method (class found, not read-only) before writing `#handler` into the view.
  - *Java edits:* `@FXML` goes on the field's own line only where the field starts its line, else just before it. A new field after one sharing the closing brace's line stays inside the class. Imports go between `package app;` and a class on the same line. A type whose simple name another import takes (`java.awt.Button`) is written with its package and not imported. Edits need the exact class named, never a helper class left in the file. A static or final field is refused with the reason, and the badge only shows for one FXMLLoader can set.
  - *Parser:* annotations are read after modifiers too (`private @FXML Label label;`), and an `=` in an annotation's arguments no longer makes a method look like a field initializer.
  - *Types:* `fx:include` / `fx:reference` / `fx:copy`, a half-typed `fx:root type="app."`, and a custom control under several `*` imports give no type. Bind is then disabled with "import it by name", and handler naming no longer throws on an empty class name.
  - *Other:* the missing-handler marks read each attribute once instead of rescanning the text for each. FXML ↗ does not follow links or junctions (not covered by a test).
  - Rerun after the fixes: the six FXML suites 63 passed; the regression filter 204 passed, 8 skipped; the smoke test passed again (real previewer, debugger stopped in `initialize()`).

---

## 6. Deferred / Future Enhancements (Out of Scope for Steps 1–5)

- **Swing `.form` / FlatLaf Designer (if needed later):** Because `PreviewWire.cs` is framework-agnostic, adding a Swing visual designer later only requires a tiny `jvm/swing-previewer` (rendering `JPanel` offscreen via `BufferedImage` + `Component.getBounds()` → `PreviewBox[]`) and a Swing control palette — `FxmlPreviewHost` / `FxmlPreviewPane` / `FxmlDesignerView` generalize cleanly into a shared UI designer surface.
- **External Scene Builder fallback:** An optional *Open in Scene Builder…* action on `.fxml` files if Gluon Scene Builder is detected on disk.
- **Live CSS editing:** Auto-refreshing `FxmlPreviewHost` whenever a referenced `.css` file in the project is edited.
- **Kotlin JavaFX templates:** Adding `NewProjectLanguage.Kotlin` support to the `JavaFx` starter family.
