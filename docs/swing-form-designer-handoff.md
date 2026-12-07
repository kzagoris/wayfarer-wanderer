# Swing GUI Forms (IntelliJ `.form`) — Design & Session Handoff

Created: 2026-12-04 · Baseline commit: `41e1f8e` · Companion of [`javafx-fxml-designer-handoff.md`](javafx-fxml-designer-handoff.md)

Wayfarer's second GUI designer. CS121 Lectures 11 and 12 (and their labs) teach Swing through IntelliJ's **Swing UI
Designer**. You right-click `src`, choose New › Swing UI Designer › GUI Form, drag components from the Palette, set field
names in the Property editor, use Create Listener and Code › Generate › Form main(), then Run. This plan lets a student do
those lectures in Wayfarer, step for step, on files IntelliJ opens unchanged.

Each step below is scoped for **one clean-context coding session**, as in the FXML handoff.

---

## 1. Status Tracker

Update this table at the end of every session.

| Step | Scope | Suggested Branch | Status | Commit | Verification |
|---|---|---|---|---|---|
| **0** | What the lectures need, decisions, spike, mockup | — | **Design drafted** (mockup pending) | — | Spike: forms compiled outside IntelliJ and drawn headless (§4) |
| **1** | Compile & run forms in IntelliJ projects (`jvm/form-compiler`) | `feature/swing-form-designer` | **Done** | `374d704` + review fixes | 11 Gradle tests (`FormCompilerTest`); 8 .NET `FormCompilerTests` + opt-in debug test (`WAYFARER_DEBUG_ACCEPTANCE=1`) + Astra Medium review fixes pass |
| **2** | Out-of-process Swing previewer (`jvm/form-previewer`) | `feature/swing-form-designer` | **Done** | `0e1bfd8` + review fixes | 16 Gradle tests (`FormPreviewerProcessTest`, real process, no `DISPLAY`); `build-jvm-host.py --test` passes in all 5 subprojects; 4 .NET `FormPreviewWireTests` + `FormCompilerTests` + `FxmlPreviewWireTests` + Astra Medium review fixes pass |
| **3** | `.form` tabs: `Code \| Split \| Design` shell, read-only tree, shared designer surface | `feature/swing-form-designer` | **Done** | `38b7b06` + review fixes | 4 `FormDocumentModelTests` + 11 `FormPreviewPaneTests` (stub transport, headless window); all 80 form + FXML tests pass after extraction and Astra Medium review fixes |
| **4** | Design mode editing: Palette, grid drops, Component Tree, Property editor | `feature/swing-form-designer` | **Done** | `e39b87d` + review fixes | 44 `FormTextEditsTests` (exact XML + Astra Medium review fixes) + 4 `FormDesignerTests` (real palette drag, Property editor, tree keys and drag, stub previewer); all 76 targeted Form + FXML tests pass |
| **5** | Bound class: New GUI Form, field binding, Create Listener, Form main() | `feature/swing-form-designer` | **Done** | `62eb5e4` + review fixes | 12 `FormBoundClassTests` (exact Java text + Astra Medium review fixes) + 6 `FormBoundClassSyncTests` (headless window, stub previewer); all 106 targeted Form + FXML + Explorer tests pass |
| **6** | Lecture walkthrough: CS121 L11, L11-lab, L12, L12-lab end to end | `feature/swing-form-designer` | **Done** | `ff748d6` + review fixes | 6 `FormLectureWalkthroughTests` (headless window, real staged previewer and form compiler, real `javac`, headless `java` probes + Astra Medium review fixes); `build-jvm-host.py --test` passes |

Starting a session:

> Implement **Step N** of `docs/swing-form-designer-handoff.md` on a new branch. Read only the files listed under Step N's
> "Read first" before planning edits. When finished, run the step's verification and update the Status Tracker.

---

## 2. What the lectures need

Course decks: `~/Projects/courses-presentations/courses/cs121/lectures/lecture-{11,11-lab,12,12-lab}/slides.md`.

| Where | What the student does | Wayfarer before this plan |
|---|---|---|
| L11 "Create GUI Application" | New plain Java project (IntelliJ build) | ✓ New Project › Java › IntelliJ |
| L11 | Right-click `src` › New › Swing UI Designer › **GUI Form**, name it → `Main.java` + `Main.form` | ✗ |
| L11 "Graphical View" | Four panes: **Component Tree**, **Property editor** (`bind to class`), **design area**, **Palette** (Swing group: HSpacer, VSpacer, JPanel, JScrollPane, JButton, JRadioButton, JCheckBox, JLabel, JTextField, JPasswordField, JFormattedTextField, JTextArea, JTextPane, JEditorPane, JComboBox, JTable, JList, JTree, JTabbedPane, JSplitPane, JSpinner, JSlider, JSeparator, JProgressBar, JToolBar, JToolBar.Separator, JScrollBar) | ✗ (FXML has the same four panes) |
| L11 | Drag a JPanel onto the form | ✗ |
| L11 "Run Application" | In `Main.java`: Code › Generate › **Form main()** → `JFrame frame = new JFrame("Main"); frame.setContentPane(new Main().panel1); …` | ✗ (no Code › Generate menu yet) |
| L11 | Right-click › Run / Debug → an empty window | ✗ (the form is not compiled: `panel1` is null) |
| L11 "Hello World" | Drag JTextField (field name `results`), JButton (field name `runMe`, `text` = "Run Me") | ✗ |
| L11 | Right-click the JButton › **Create Listener** › MouseListener › `mouseClicked` → `runMe.addMouseListener(new MouseAdapter() { @Override public void mouseClicked(MouseEvent e) { super.mouseClicked(e); } });` in the constructor | ✗ |
| L11 | Type `results.setText("Hello World");`, Run, click | ✗ |
| L11 Exercises 1–3, L11-lab | Hand-written Swing (`JFrame`, `BorderLayout`, `GridLayout`, `ActionListener`) | ✓ plain Java |
| L12 Layout Managers, Dialogs | Theory, `JOptionPane`, custom `JDialog` in code | ✓ plain Java |
| L12 Login form, Exercises 1–3, L12-lab | New GUI Form (`CounterGUI`, `GreetApp`, `TempConverter`) with the root bound as **`contentPane`**; JLabel/JButton/JTextField/JPasswordField; **JComboBox items** (`"Celsius → Fahrenheit"`, …); listeners written by hand as lambdas; `main` uses `new TempConverter().contentPane` | ✗ |
| L13 | Recap code with `JButton` | ✓ plain Java |

So every step that touches a `.form` is missing, and the first wall is **Run**. A form project made in IntelliJ, such as
one a student brings from the lab PCs, builds in Wayfarer today, but every bound field is null and `new Main()` throws
`NullPointerException`. The README says so: "IntelliJ GUI Designer forms are not run".

---

## 3. Decisions

Proposed. Confirm before Step 1. Once confirmed, don't re-litigate them.

1. **The file format is IntelliJ's `.form`, written as IntelliJ writes it.** Namespace `http://www.intellij.com/uidesigner/form/`,
   5-hex-digit `id`s, IntelliJ's element and attribute order, two-space indent, empty `<properties/>`. A project goes back
   and forth between the lab's IntelliJ and Wayfarer with no diff beyond the change made.
2. **Forms are compiled by JetBrains' own forms compiler, into class files.** `com.jetbrains.intellij.java:java-gui-forms-compiler`
   (Apache 2.0, from `https://cache-redirector.jetbrains.com/intellij-repository/releases`, 263.8311.190 as of today)
   runs `AsmCodeGenerator` directly, without Ant, after javac. This is IntelliJ's default "Generate GUI into: Binary class
   files". The student's `.java` gets no generated code and stays as the slides show it. Writing our own form compiler
   would re-implement six layout managers, borders, fonts, mnemonics, bundles and nested forms for no gain.
3. **The form runtime is copied into the output**, as IntelliJ's "Automatically copy form runtime classes to the output
   directory" does. The `com.intellij.uiDesigner.core` classes (GridLayoutManager, Spacer, SupportCode; the
   `java-gui-forms-rt` jar is 62 KB) go into `out/production/<module>` whenever a compiled form uses them. Run, Debug and
   a hand-typed `java -cp out/production/X Main` all work with no classpath change.
4. **Scope: IntelliJ-format (`.iml`) projects**, which is how CS121 builds. In a Maven or Gradle project the designer
   still opens and draws a `.form`. Its header says the build does not compile forms, since IntelliJ itself does not
   compile them when its build is delegated to Gradle. Maven and Gradle support is deferred (§7).
5. **The preview never runs the student's code.** `jvm/form-previewer` compiles the form into a **stand-in class**: one
   public field per component, with a made-up binding for each unbound one, and the form's `custom-create` components
   ignored. It loads that class, takes `$$$getRootComponent$$$()`, lays it out and paints it. The bound class's
   constructor, `createUIComponents()` and listeners never run. The form compiler builds the components, so the preview
   is drawn by the same code that runs the program.
6. **Drawn headless, in Metal.** With `-Djava.awt.headless=true`, Swing's lightweight components lay out and paint into a
   `BufferedImage` with no display. That means no xvfb on Linux CI, unlike the JavaFX previewer. Metal is the look and
   feel the program shows when run on Windows and Linux, which is what the student compares against.
7. **One designer shell, two document models.** The `Code | Split | Design` segments, the three-column Design layout,
   the preview pane's frame, outline, click and drop overlay, and `PreviewHost`/`PreviewProcess` are shared with FXML.
   They move out of `Fxml/` into a `Designer/` folder only as far as forms need them (Step 3). The models stay separate:
   FXML is ordered children, a form is grid cells with explicit row, column and span constraints.
8. **The text is the source of truth**, as in FXML. Every designer action is a `TextEdit` on the `.form` document and one
   undo step. Changes to the bound class are separate edits of the `.java`: in place in an open tab, else written to
   disk, as FXML's Bind @FXML does.
9. **GridLayoutManager first.** It is IntelliJ's default for new forms and every lecture form uses it. A drop lands in an
   empty cell, or between rows or columns, which inserts a row or column and renumbers the siblings. The Property editor
   still offers IntelliJ's other layouts (BorderLayout, FlowLayout, GridBagLayout, CardLayout), with simple drops for
   BorderLayout regions and FlowLayout order. FormLayout (JGoodies) is drawn when present but not offered, since it needs
   a jar at run time.
10. **Generated code reads as IntelliJ writes it.** Create Listener writes an anonymous class with `@Override`, and an
    adapter's method calls `super.…`, as the L11 screenshot shows. Form main() writes IntelliJ's five lines. *Open
    question:* offer a lambda for single-method listeners (`plusButton.addActionListener(e -> { … });`), as L12's
    solutions are written?

---

## 4. Spike (2026-12-04): both runtimes work outside IntelliJ

Done in the scratchpad with JDK 27 and the 263.8311.190 jars. Nothing was added to the repo.

- **Compile:** a copy of L11's `Main.java` was compiled by javac, and IntelliJ's format `Main.form` (GridLayoutManager,
  JTextField `results`, JButton `runMe`) was instrumented with:
  ```java
  URL[] platform = { InstrumentationClassFinder.createJDKPlatformUrl(System.getProperty("java.home")) };
  InstrumentationClassFinder finder = new InstrumentationClassFinder(platform, classpathUrls);
  LwRootContainer root = Utils.getRootContainer(formText, new CompiledClassPropertiesProvider(finder.getLoader()));
  ClassReader reader = new ClassReader(classBytes);
  ClassWriter writer = new InstrumenterClassWriter(
      InstrumenterClassWriter.getAsmClassWriterFlags(InstrumenterClassWriter.getClassFileVersion(reader)), finder);
  AsmCodeGenerator generator = new AsmCodeGenerator(root, finder, nestedFormLoader, /*ignoreCustomCreation*/ false, writer);
  generator.patchFile(classFile);           // then generator.getErrors() / getWarnings(): FormErrorInfo(componentId, message)
  ```
  `Main` gained `$$$setupUI$$$()` and `$$$getRootComponent$$$()`. Its constructor's `runMe.addMouseListener(…)` ran
  without a NullPointerException, so the fields are set before the constructor's own code, as in IntelliJ.
- **Draw:** with `java.awt.headless=true` and Metal, the root was sized to its preferred size, laid out recursively and
  painted into a 2× `BufferedImage`: a correct text field and button, `—` and `×` included. Boxes came from
  `SwingUtilities.convertRectangle`: JPanel `0,0 300×63`, JTextField `8,8 284×18`, JButton `8,31 284×24`.
- **Stand-in preview:** the same form with `results` unbound was bound to a stand-in class made with ASM. It had a public
  field per component, `wayfarer$0` for the unbound text field, and `ignoreCustomCreation = true`. The form was patched in
  memory and loaded from a class loader of its own, and every component came back with its box. The student's class was
  never loaded.
- **Dependencies** (`java-gui-forms-compiler`'s POM): `java-gui-forms-rt`, `util-jdom`, `asm-all` 9.6.1 (IntelliJ's
  repackaged ASM), `java-compiler-instrumentation-util` (+ `-java8`), `com.jgoodies:forms` 1.1-preview,
  `org.jetbrains:annotations`. That is about 1.3 MB together. Their licences need checking for the release's third-party
  notices (Apache 2.0, BSD and JDOM's).

---

## 5. Architecture

```
┌───────────────────────────────────────────────────────────────────────────────┐
│ WayfarerWanderer.App (Avalonia)                                               │
│  .form tab: Code (XML) │ Split │ Design                                       │
│   Design: Palette + Component Tree │ canvas (shared preview pane) │ Property  │
│           editor          ▲ TextEdits on the .form (one undo step each)       │
│   Bound class: FormBoundClass edits the .java (fields, listeners, Form main)  │
│                    FormPreviewHost (PreviewHost<,>, as FXML and Compose)      │
└────────────────────────────┼──────────────────────────────────────────────────┘
                             │ stdio JSON lines (Passenger.Core.PreviewWire)
┌────────────────────────────▼──────────────────┐  ┌───────────────────────────┐
│ jvm/form-previewer (headless, module's JDK)   │  │ jvm/form-compiler         │
│  .form text → LwRootContainer → stand-in class│  │  after javac (IntelliJ    │
│  → AsmCodeGenerator → load → layout → paint   │  │  modules): instrument the │
│  → PNG + PreviewBox(line, col of each element)│  │  bound classes, copy the  │
└───────────────────────────────────────────────┘  │  form runtime, report     │
                                                   │  errors as file:line      │
                                                   └───────────────────────────┘
```

Both helpers are subprojects of `jvm/project-host`'s Gradle build, as `fxml-previewer` and `compose-previewer` are.

**Decided in Step 1: two subprojects, two staged folders.** `jvm/form-compiler` is staged as
`artifacts/form-compiler/form-compiler.jar` with the JetBrains jars in `lib/` beside it (named by the jar's
`Class-Path`), and runs on the compile JDK with no project classpath on the JVM's own. Step 2's `jvm/form-previewer`
is a subproject of its own (main `wayfarer.preview.FormPreviewMain`), staged the same way to
`artifacts/form-previewer/` (its own `lib/`, about 1.4 MB again), because it runs differently: on the runtime JDK with
the module's runtime classpath after its jar, and with the wire classes (`Json`, `Wire`, `Png`) carried from
`fxml-previewer` as `compose-previewer` carries them. It takes `implementation(project(":form-compiler"))` to share
`wayfarer.forms.FormElements` (each element's line, column and `id`, which the compiler already uses to place
`FormErrorInfo`) and `FormCompiler.classFile`/`runtimeLocation`; make those `public` as needed. `form-compiler` is Java 8
bytecode (`options.release = 8`), as the JetBrains jars are; the previewer can be the same or 17.

---

## 6. Steps

### Step 1 — Compile and run forms in IntelliJ projects

**Goal:** a CS121 form project made in IntelliJ (for example L11's Hello World) builds, runs and debugs in Wayfarer.
This alone makes Wayfarer usable for the lectures with forms made in the lab.

**Read first:** `src/WayfarerWanderer.Jvm/JvmBuild.cs` (`IdeaJvmBuildAdapter`, `JvmBuild.RunAsync`,
`CompileEveryModuleAsync`), `jvm/project-host/settings.gradle.kts`, `jvm/fxml-previewer/build.gradle.kts`,
`src/WayfarerWanderer.Jvm/JvmHost.targets`, `tools/build-jvm-host.py`, `src/WayfarerWanderer.Jvm/FxmlPreview.cs`
(`Locate`/`Command` pattern), how Build output becomes problems (`JvmDiagnostics.cs` / the Build tool window).

**Changes:**
1. `jvm/form-compiler` (main `wayfarer.forms.FormCompilerMain`). Arguments: the output folder, the compile classpath, and
   the `.form` files of the module's source roots. It runs on the module's **compile JDK**, so `createJDKPlatformUrl`
   sees the right platform classes. It does the following:
   - Instruments each form's bound class. A class that already has `$$$setupUI$$$` is skipped, so instrumenting twice is harmless.
   - Gives nested forms (`<nested-form form-file="…"/>`) a `NestedFormLoader` reading from the source roots.
   - Copies the `com.intellij.uiDesigner.core` classes into the output when any form needs them.
   - Prints each `FormErrorInfo` as `path/Main.form:LINE: error: message`. The line is that of the element whose `id`
     the error names, so Build output links to it.
   - Leaves a form with no `bind-to-class` uncompiled, as IntelliJ does.
2. The build runs it after javac for each IntelliJ module that has `.form` files, and Build Project / Rebuild run it too.
   A form error fails the build like a javac error.
3. The JetBrains repository is added to the host build, limited to `com.jetbrains.intellij.*` and
   `org.jetbrains.intellij.deps`. It goes in the dependency lock and `verification-metadata.xml`, and the jar is staged
   and checked by the release workflow like the previewers.
4. The README's "IntelliJ GUI Designer forms are not run" changes.

**Verification:**
- Gradle tests over fixture forms: GridLayoutManager, BorderLayout, FlowLayout and GridBagLayout; a JComboBox `model`;
  a nested form; a missing bound field (error at the element's line); a missing bound class.
- A .NET test builds an IntelliJ fixture project with L11's `Main.form`. It checks that `Main.class` has `$$$setupUI$$$`
  and the output has `com/intellij/uiDesigner/core/GridLayoutManager.class`. A headless `java` run of a probe main then
  prints that the fields are set.
- An opt-in debug test stops at a breakpoint in the constructor after `addMouseListener`.
- Manual: open a real L11 project made in IntelliJ, then Run and click **Run Me**.

**As built:**
- `FormCompilerMain [@file] --output DIR [--classpath PATH]... [--source-root DIR]... [FORM]...`. The build writes the
  arguments to a temporary `@file`, one per line, so long classpaths and paths with spaces pass on every system and on
  JDK 8. The source roots are the module's and those of the modules it needs, for nested forms. No FORM means every
  `.form` under the source roots.
- It follows IntelliJ's `FormsInstrumenter`: `AsmClassPropertiesProvider` (no Swing class is loaded), a missing bound
  class is an **error** ("Class to bind does not exist: X"), a second form bound to the same class is a **warning**, an
  alien (non-IntelliJ) form is skipped, and the runtime is copied when any form names a bound class. A form with errors
  leaves its class as javac wrote it. Exit code 1 on any error, 2 for a bad command line.
- `JvmBuild.CompileIdeaModuleAsync` runs javac and then, when the module has forms, the compiler, for the target module,
  each dependency module, and every module of Build Project. Build output colours `X.form:N: error:` as javac errors
  (`OutputDiagnostics`).
- The JetBrains jars come from two repositories: `intellij-repository/releases` (`com.jetbrains.intellij.*`) and
  `intellij-dependencies` (`org.jetbrains.intellij.deps`, for `asm-all`), each `exclusiveContent`. `jaxen` is excluded.
  Their notices are `jvm/form-compiler/NOTICES.md`, shipped as `notices/FormCompiler/`.

### Step 2 — Swing previewer (`jvm/form-previewer`)

**Goal:** a `.form` text in, a PNG plus a `PreviewBox` per component out, over the vendored `PreviewWire`, as
`fxml-previewer` does.

**Read first:** `vendor/passenger/src/Passenger.Core/PreviewWire.cs`, `jvm/fxml-previewer/src/main/java/**`
(`FxmlPreviewMain`, `Wire`, `Json`, `Png`), this doc §4.

**Changes:** the stand-in class of §3.5. `PreviewBox(line, column)` is the start tag of the element with that component's
`id`. The design size is the root's `<xy width height>`, or the request's `width`/`height`. The classpath is the module's
output plus its runtime classpath, so a project's own `JComponent` subclasses draw once built. An unbuilt one draws as a
labelled placeholder. Errors carry a line and column, from not well-formed XML or from the compiler's `FormErrorInfo` →
element. Output stays on the wire (`System.out` saved, then pointed at `System.err`), and a hang triggers a restart as
in FXML Step 3.

**Verification:** Gradle tests driving the real process. They check L11's form and L12's TempConverter (boxes in
pre-order, PNG size), an unbound component, a custom-create component, malformed XML, an unknown component class, a
hint of 2× scale, and no `DISPLAY` set.

**As built:**
- `jvm/form-previewer` (Java 17, main `wayfarer.preview.FormPreviewMain`), staged by `stageFormPreviewer` to
  `artifacts/form-previewer/form-previewer.jar` with the JetBrains jars (the form compiler's set, plus
  `form-compiler.jar`) in `lib/`, named by the jar's `Class-Path`. It carries `Json`, `Wire`, `Png` and `Requests` from
  `fxml-previewer` (`compileOnly`), so the request has **the FXML request's shape**: `resourceRoots`, `width`, `height`,
  newest first. `FormPreviewRequest`/`FormPreviewer` (`src/WayfarerWanderer.Jvm/FormPreview.cs`) follow
  `FxmlPreview.cs`: `Command` (headless, via `JvmPreviewers.Command`), `Locate`, and `ResourceRoots(snapshot, module)`:
  the main source and resource roots of the module and the modules it needs (as the compiler's `--source-root`s), then
  its outputs. The golden request is `jvm/form-previewer/protocol/request.json`, read by both ends' tests.
- `FormStandIns` reads the text into a JDOM document (as the compiler does: no DTD), then rewrites it before
  `LwRootContainer.read`: `bind-to-class` becomes `wayfarer.standin.Form`, every component element is bound to a field
  of its own (its binding when that is a usable, unique Java name, else `wayfarer$N`), and a class the finder cannot
  load, or that is not a JComponent, becomes a generated `FormPlaceholder` subclass labelled with its simple name, with
  a note at the element's line (a `<scrollpane>`, `<tabbedpane>`, `<splitpane>` or `<toolbar>` gets its standard class
  instead). The stand-in (ASM: public fields typed `JComponent` for the root, `Component` otherwise, `Object` for a
  nested form) is patched by `AsmCodeGenerator` with `ignoreCustomCreation = true`. One `InstrumentationClassFinder`
  per process (the platform from `FormCompiler.platform()`, then `java.class.path`, the form runtime and the previewer's
  own jar) serves the generated classes from memory (`lookupClassBeforeClasspath`) and lets its classpath go after each
  drawing, so a rebuilt module is read again.
- Nested forms are read from the request's roots, then the form's own folder and those above it, then the classpath, and
  compiled into stand-ins of their own (`wayfarer.standin.NestedN`), so a nested form's bound class never runs either.
  One that is missing, not well-formed, nests itself or does not compile is a placeholder (`Gone.form`) with a note.
  Only the drawn form's own elements get boxes.
- `FormRenderer` sets Metal once, then for each request loads the classes in a fresh `URLClassLoader` (parent: the
  system loader, which has the module's classpath; URLs: the roots, for icons and bundles not built yet), creates the
  stand-in on Swing's thread, takes `$$$getRootComponent$$$()`, sizes it to the request's `width`/`height`, else the
  root's `<xy width height>`, else its preferred size, lays it out recursively (`doLayout`, twice) and paints it, double
  buffering off, into a white `BufferedImage` scaled by `scale`. Too large is `nothing` with `PreviewWire.TooLarge`'s
  text. Boxes are in pre-order (the `Lw` tree), skip invisible components (hidden tabs and cards), are in design units,
  and sit at `FormElements`' element `line` and `column + 1` (the name, as FXML's boxes do). A test draws one form 25
  times in one process and sees the stand-in classes unloaded.
- Errors: XML that is not well-formed gives the parser's line and column (the end tag's name for a mismatched end tag);
  a compiler `FormErrorInfo` gives its component's element (`line`, `column + 1`), else the `<form>` element's.
- A module's own component that throws while it is created, laid out or painted (a frame of its class in the stack
  trace; a `LinkageError` blames all of them) is drawn again as a placeholder with a note, up to six times.
- Left for Step 3's `FormPreviewHost`: the module's own component classes are loaded by the system class loader, so
  after a build the host restarts the previewer to draw the rebuilt classes; a hang is handled by the host's restart,
  as in FXML. The previewer needs a runtime JDK 17 or later, as the FXML previewer does.

### Step 3 — `.form` tabs: `Code | Split | Design`, read-only

**Goal:** opening a `.form` shows the shared segments. **Split** shows the live preview, with click-to-element and
caret-to-outline, and a read-only Component Tree. This is the FXML Step 3 experience, on a shared surface.

**Read first:** `src/WayfarerWanderer.App/Fxml/FxmlPreviewPane.cs`, `FxmlPreviewModel.cs`, `FxmlDesignerView.cs`,
`EditorWindow.Fxml.cs`, `src/WayfarerWanderer.App/Previews/PreviewHost.cs`, `Shell/Languages/Language.cs`.

**Changes:**
- Register `*.form` as XML.
- Extract into `Designer/` what forms reuse: the preview pane and its frame, outline, hit-test and design-size chooser;
  the mode segments and their per-folder state; the three-column layout with dividers.
- `FormElements` / `FormDocumentModel`: a span-accurate tree of `<grid>`, `<component>`, `<hspacer>`, `<vspacer>`,
  `<scrollpane>`, `<tabbedpane>`, `<splitpane>` and `<toolbar>`, with each one's `id`, `class`, `binding`, constraints
  and properties.
- **Design** opens by default for `.form` files (IntelliJ shows no XML at all). Code stays one click away.

**Verification:** headless pane tests with a stub transport, as `FxmlPreviewPaneTests`, plus the FXML suites unchanged
after the extraction.

**As built:**
- `*.form` is XML (`Language.Xml`).
- `Designer/` holds what both designers share, moved out of `Fxml/` with the FXML types kept as thin subclasses, so the
  FXML tests compile and pass unchanged:
  - `DesignerPreviewModel` (was `FxmlPreviewModel`): frames, errors, notes, empty states, typing and resize pauses,
    elements anchored to the text, hit-test and caret lookup. A designer passes its `scan` (text → `DesignerScanned`
    elements: span, name, label, attributes for the strip), its request (from a neutral `DesignerDrawing`) and its
    error words. `IsDrawing` keeps a file followed again while its first drawing is in flight from sending a second.
    `FxmlPreviewModel` and `FormPreviewModel` are subclasses; `DesignSize` is shared (`FxmlDesignSize.Offered` forwards).
  - `DesignerPreviewPane` (was `FxmlPreviewPane`): header, design-size chooser, frame, outline and badge, click
    hit-test, error banner, empty text, the Split attributes strip, and a new header `Notice` banner. Its design-size
    chooser is capped at 150 px (a `FormDropDown` takes all the room offered, which hid the status and spilled over the
    right side in a narrow Design canvas). `FxmlPreviewPane`
    is an empty subclass; the form pane is the shared one.
  - `DesignerModes<TMode>`: a tab's `Code | Split | Design` segments and the mode kept per folder, each kind with its
    own first mode (FXML Code, forms Design) and state file (`fxmlViews.json`, new `formViews.json`; the record is now
    `DesignerViewState`).
  - `DesignerLayout`: the five-column surface (left side, hairline, editor area, hairline, right side) and the editor
    area's three (editor, hairline, preview column), with `AddPreview` (FXML, form, Compose panes), `AddSides` (each
    designer's own pair, hidden unless its file shows in Design), `AddOverlay` (FXML's drop overlay; forms' Step 4 drag
    overlay goes here too) and `Arrange(code, divider, preview, designing)`. `Header(title, hint)` moved here from
    `FxmlDesignerView`.
  - The tolerant XML scan (`FxmlElements.Scan`) is reused as it is by the form model; it was not moved.
- `Forms/FormDocumentModel`: `FormNode`s for `<form>`, `<grid>`, `<xy>`, `<scrollpane>`, `<tabbedpane>`,
  `<splitpane>`, `<toolbar>`, `<component>`, `<hspacer>`, `<vspacer>`, `<nested-form>`, each with its exact
  `FormSpan` (start, name, start tag end, end, line and column from 1), attributes (entities read), `Id`, `ClassName`
  (standard class for containers, `Spacer`, the nested form's file), `Binding`, `CustomCreate`, layout manager (grid →
  GridLayoutManager, xy → XYLayout by default), `RowCount`/`ColumnCount`/gaps/same-size, `Margin`, `Border`,
  `Constraints` (`border-constraint`, then `grid` with min/preferred/max sizes, `xy`, `tabbedpane`, `splitpane`,
  `card`…) and `Properties` (value, attributes, `<model>` items). Only elements in a container's `<children>` (or right
  in the form) are nodes. It never throws: every prefix of a form is read in the tests.
- `Forms/FormPreviewHost` (`PreviewHost<FormPreviewTarget, FormPreviewRequest>`, `FormPreviewProcess.Start` via
  `FormPreviewer.Command`/`Locate`), `FormPreviewModel` (labels `JButton runMe`; `Shown(node)` lists class, field name,
  custom create, constraints, layout, margins, border, properties and id for the strip and the Design side).
- `Forms/FormDesignerView`: Design's left side is the read-only `FormComponentTree` (`Form (Main) › JPanel panel1 ›
  JButton runMe`, binding in the accent, text as hint), the right side a read-only Properties list. The chosen node is
  the caret's: a row chosen moves the caret (and so the canvas outline), a canvas click moves the caret (and so the
  row). Both sides are `DockPanel`s so Step 4 docks the Palette over the tree and swaps the list for the Property editor.
- `EditorWindow.Forms.cs`: `FormModes` (after `FxmlModes`), Design first; `SendFormPreview` refuses in a folder not
  trusted (`FormPreviewRestricted`) without starting anything, and sends `FormPreviewer.ResourceRoots(snapshot,
  module)` once the project is read, and the design size. `FormBuildNotice()` puts "Maven/Gradle builds do not compile
  IntelliJ GUI Designer forms…" in the pane's notice, by the snapshot's build system or, before it is read, the root's
  build files. `PreviewsFollowBuild` (every build end, success or not, and every re-import) restarts the FXML and
  form previewers and redraws, so rebuilt components load fresh; a hang is the host's restart. `DesignersFollowFile`
  (was `FxmlFollowsFile`) lays out all three previews; `PreviewersFollowOpenFiles` stops a kept previewer once the
  last file of its kind closes.
- Not done here: a navigation-bar outline for `.form` files (FXML has one), and drawing the canvas at once after a
  designer edit (Step 4's edits will call `DrawNow` as FXML's designer does).

### Step 4 — Design mode editing

**Goal:** CS121 L11's four panes, editable.

**Read first:** Step 3's files, `Fxml/FxmlTextEdits.cs`, `FxmlPalette.cs`, `FxmlComponentTree.cs`, `FxmlInspector.cs`,
`Shell/Docking/DragGesture.cs`, `DropOverlay.cs`, the mockup.

**Changes:**
- `FormTextEdits`:
  - Insert a component in a cell or a new row/column, renumbering siblings and the grid's `row-count`/`column-count`.
  - Delete; move; set and remove a property; set a constraint.
  - New ids are unique 5-hex values.
  - New components take the palette's `<default-constraints>` (IntelliJ's palette table, also written into
    `.idea/uiDesigner.xml` by IntelliJ: JTextField grows horizontally with a preferred width of 150, JButton fills
    horizontally, JLabel anchors west…).
- **Palette:** IntelliJ's Swing group in IntelliJ's order (§2).
- **Canvas drops** on GridLayoutManager:
  - Cell highlight, or a row/column insertion line, from the real boxes.
  - The first drop into an empty panel takes cell 0,0.
  - Simple drops for BorderLayout and FlowLayout.
- **Component Tree:** `Form (Main) › JPanel panel1 › JButton runMe`, with Delete, Alt+Up/Down and drag.
- **Property editor:**
  - Every component: `field name` (binding), `custom create`.
  - Containers: `layout manager`, `hgap`/`vgap`, `margins`, `same size horizontally/vertically`, `border` title.
  - Grid constraints: horizontal/vertical align, size policies, indent, minimum/preferred/maximum size.
  - Common properties: `text`, `toolTipText`, `enabled`, `editable`, `horizontalAlignment`, `columns`, `font`.
  - Item lists: `model` (JComboBox/JList items, as `<model><item value="…"/></model>`).
  - The list is curated per class for now. A "Show expert properties" fed by the previewer's bean introspection comes later.
- Each change is one undo step, and the canvas redraws at once.

**Verification:**
- Pure `FormTextEditsTests`: exact XML for each operation, compared with forms saved by IntelliJ.
- Headless designer tests: a real mouse drag of a JButton below a JTextField adds row 1, and one Undo restores the
  original text; the field name and `text`; JComboBox items.
- A picture compared with the mockup.

**As built:**
- `Forms/FormCatalog`: IntelliJ's Swing palette group in its order, each `FormPaletteEntry` with the element it writes
  (`component`, `grid` for JPanel, `scrollpane`, `tabbedpane`, `splitpane`, `toolbar`, `hspacer`, `vspacer`), its class,
  `<default-constraints>` (size policies, anchor, fill, preferred size), starting `text` and `auto-create-binding`, all
  as IntelliJ's `uiDesigner.xml` palette has them. Also the offered layout managers (no FormLayout), BorderLayout's
  regions, the size-policy and align words (anchor/fill bits), `horizontalAlignment`'s `SwingConstants`, the
  curated properties per class, and `FieldStem` (`JButton` → `button`).
- `Forms/FormTextEdits` (pure, `FormEdit(Edits, Select, Words)` plus `Bound`): `Insert` at a `FormPlace` (`Cell`,
  `NewRow`, `NewColumn`, `Region`, `Index`), `Delete`, `Move`, `Step` (Alt+Up/Down), `SetBinding`, `SetCustomCreate`,
  `SetProperty`, `SetItems` (`<model><item value="…"/></model>`), `SetFont`, `SetContainerAttribute`, `SetMargin`,
  `SetBorderTitle`, `SetGrid`, `SetSize`, `SetLayoutManager`, plus `HoldsOf`, `PlaceIn`, `Occupant`, `CountsOf`,
  `NewId` and `SuggestBinding`. Since 2026-12-07 (`docs/swing-grid-editing.md`, step 2) also `InsertCells` (an empty
  row or column: the children at or past it shift, those spanning across it widen), `SplitCell` (insert after, then
  every child whose span ends in the split one spans one more), `DeleteCells` (the children wholly inside go, spans
  across shrink, those past it shift back; never below one row or column), `HeldIn` (what a delete takes) and
  `CellsGrow` (a row or column with a span-1 child whose size policy has Want Grow). Details:
  - The text is scanned once per edit (`FxmlElements.Scan`) to find `<children>`, `<properties>`, sizes and margins;
    `FormDocumentModel` is unchanged. Indentation is the file's own level (the root's indent under `<form>`), else two
    spaces; the line ending is the file's.
  - A new component is bound like IntelliJ (`binding="button1" default-binding="true"`) when its entry auto-binds and
    the form has a `bind-to-class`. Setting a field name drops `default-binding`. Attribute order: `id`, `class`,
    `binding`, `custom-create`, `default-binding`, then the layout's attributes.
  - A new row or column renumbers the siblings at or past it, widens those spanning it, and grows
    `row-count`/`column-count`. A cell drop grows the counts where the cell is past them. Deleting a component keeps
    its emptied row (delete the row from its caption); a container's last child going leaves `<children/>`; the last property going leaves `<properties/>`; the last
    size going closes `<grid …/>` again.
  - Properties go in by name (IntelliJ's order). Values are escaped (`&amp; &lt; &gt; &quot;`), with non-ASCII (`→`) kept.
  - A move inside its own grid changes the constraints alone (spans back to 1); in its own BorderLayout, the region
    alone. Anywhere else the element is moved whole and its `<constraints>` rewritten for the new layout (grid with the
    class's palette defaults, `border-constraint`, `<tabbedpane title="Untitled"/>`, `<splitpane position>`,
    `<card name>`, `<gridbag weightx weighty>`).
  - `Step` swaps two one-cell components in a grid, steps a component into an empty cell above or below it, and
    reorders ordered children; it does nothing in a BorderLayout.
  - `SetLayoutManager` rewrites the layout's attributes as IntelliJ writes them new, keeps `<margin>` for
    GridLayoutManager only, and rewrites every child's constraints. Grid ↔ GridBag keeps the cells; anything else
    becomes one column of rows, the regions in turn, flow order, or cards.
- `Forms/FormDropTargets`: the grid's cells come from the previewer (`PreviewBox.Rows`/`Columns`, GridLayoutManager's
  `getYs`/`getHeights`), else from the real boxes (rows that nothing shows share the room left evenly). Since
  2026-12-07 it follows IntelliJ's rule (`docs/swing-grid-editing.md`, step 1): within 4 screen pixels of a cell's
  edge a new row or column (the column in a corner), in free space more than 15 past a component in its cell a span
  insert (`FormPlace.Beside`, the neighbours spanning the new row or column; it goes in at the component's span
  start or end, so beside one spanning two columns it lands past both), an empty cell lights the cell, and over a
  component nothing. A grid's no-drop is final: `FormDesignerView.CanvasTargetAt` does not hand the point on to an
  outer container (which could offer, say, an empty West the pointer is not at). An empty panel's first drop is
  always cell 0,0. BorderLayout splits the box into quarters by region; FlowLayout and tool bars go by box middles.
- `Designer/DesignerPalette<TEntry>` (`IDesignerPaletteEntry`) is the FXML palette, made generic. `FxmlPalette` and
  the new `FormPalette` are one-line subclasses, and the FXML tests pass unchanged.
- `Forms/FormComponentTree` (moved out of `FormDesignerView.cs`): Delete (never the form's row), Alt+Up/Down,
  `RowAt` for drags.
- `Forms/FormInspector` (Property editor, right side): sections Component (`field name`, `custom create`), Layout
  (`layout manager`, `hgap`/`vgap`, `margins`, `same size horizontally/vertically`, `border title`), Constraints
  (`horizontal`/`vertical align`, size policies, `indent`, minimum/preferred/maximum size) and Properties (curated per
  class; `model` one item a line, Ctrl+Enter or leaving the box takes it). It raises `Edited(node, name, value)`. Text
  typed into a field is kept for its own node when another node is chosen, as FXML's Inspector does.
- `Forms/FormDesignerView`: the Palette over the tree (hairline between), the Property editor on the right, and
  `DragGesture` over a `DropOverlay` (added with `DesignerLayout.AddOverlay`) for palette drags and tree-row drags.
  Canvas targets search outward from the container under the pointer until one takes the drop. Tree targets put a
  drop into a container in the middle of its row, else beside the row's component (a new row over or under it in a
  grid). A palette click inserts into the chosen container, else beside the chosen component. Every edit goes through
  `Apply`: one `CodeEditor.ApplyEdits` undo step, the caret on the edited node, then `Edited(words)` for the status
  bar. Events for Step 5: `BindingChanged(FormBindingChange(Node, Was, Now))` is raised on a field name set or
  removed, and on a drop that bound a new component; `CustomCreateChanged(node, on)`. `Ids` lets tests fix new ids.
- `Forms/FormGridCaptions` (2026-12-07, `docs/swing-grid-editing.md` step 2): IntelliJ's `GridCaptionPanel`s, a
  layer over the canvas (`DesignerPreviewPane.AddLayer`, under the error banner) that draws a 16 px column strip along
  the top and a row strip down the left of the captioned grid's real box (`FormDesignerView.CaptionedGrid`: the chosen
  grid panel, GridLayoutManager or (step 5) GridBagLayout, or the one holding the chosen component). Captions are laid out from
  `FormDropTargets.BandsOf`, the same bands the drops use, meeting halfway across each gap and kept inside the box as
  it shows (a grid cut off by a scroll pane's viewport: rows past it get no caption). A row or column Swing gives no
  room (an empty one) still gets an 8 px caption (`FormGridCaptions.Least`), taken from the longer ones, so a row just
  inserted can be chosen and deleted. Numbered from 0; ↔ / ↕ on those `CellsGrow` marks. Only the strips take the pointer (`ICustomHitTest`), so a press on one never starts a
  component drag. Click chooses a row or column, Ctrl+click toggles, Shift+click takes the range; the chosen captions
  and their rows or columns across the grid are lit. Right-click opens *Insert row/column before this*, *… after
  this*, *Split row/column* (one chosen alone), *Delete row(s)/column(s)* (disabled where none would be left). Delete
  on the strips deletes; one holding components asks first through `FormDesignerView.ConfirmDelete` (the window's
  confirm popup: "Column 0 holds JLabel. Delete the column and the component?"). A yes counts only if the file, its
  text and the captioned grid are all as they were when it asked; the keys come back to the strips after the popup
  (which otherwise hands them to the Project tool window's rows, where Ctrl+Z would undo a file deletion). Each edit
  is one undo step and keeps the chosen component chosen; Undo/Redo keys work on the strips.
- Span handles (2026-12-07, `docs/swing-grid-editing.md` step 3, IntelliJ's `ResizeProcessor`): `Designer/DesignerHandles`
  is a layer over the canvas (shared, not form-specific; FXML does not use it yet) drawing eight 7 px handles round a
  box, taking the pointer on them alone (`ICustomHitTest`; where reaches overlap, on a narrow box or a zoomed-out
  canvas, the nearest handle wins), with each handle's resize cursor and the no-drop cursor
  while `Refused`. `FormDesignerView` gives it the chosen node's box where that node is a child of a GridLayoutManager
  or GridBagLayout grid (no handles on the panel itself or in other layouts), and drags from a handle with a second
  `DragGesture<FormSpanDrag>` over the same `DropOverlay`. `FormDropTargets.SpanDragged` snaps each moved edge to
  whole cells of `BandsOf` (a start edge to the band it is before the end of, an end edge to the last band it is past
  the start of; at least one cell, never out of the grid; an axis the pointer has moved no more than 4 screen pixels
  along keeps its span, so a corner dragged straight right leaves the rows of a component painted short of its cells
  alone), and the overlay lights the range (`RangeBox`) named
  `JTextField: 2 rows × 2 columns` (`FormDesignerView.SpanShown`). A range over another component
  (`FormTextEdits.SpanIsFree`) lights nothing and shows the no-drop cursor; let go there, nothing happens. On release
  `FormTextEdits.SetSpan` writes row, column, row-span and col-span as one undo step (`Resize JButton`), the component
  staying chosen. A press on the body away from the handles still moves the component.
- Moving rows and columns (2026-12-07, `docs/swing-grid-editing.md` step 4, IntelliJ's `GridCaptionPanel` drag →
  `GridChangeUtil.moveCells`): a left press on a caption chooses it as before and, where the pressed caption is
  chosen, begins a third `DragGesture<FormCellsDrag>` over the same `DropOverlay`, the strips taking the pointer. A
  plain press on one of several chosen keeps them all and chooses it alone only when let go without a drag, so a drag
  from it moves them all. Along the strip, the drop place is the line between two captions nearest the pointer
  (`FormGridCaptions.GapAt`: 0 before the first, the count after the last), lit as an 8 px bar across the strip and the
  grid (`GapLine`), named `Move row 1 before row 0` / `Move rows 0, 1 after row 2` (`FormDesignerView.MoveShown`).
  `FormTextEdits.CellsMoved` gives the new order (the moved ones side by side at the gap, in their order) and
  `MoveCells` renumbers the moved components and the ones passed over, as one undo step (`Move row`, `Move 2 rows`),
  the counts unchanged, the moved rows or columns chosen where they went. A spanning component moves by its rows as a
  whole; a move is refused (null, no-drop cursor `FormGridCaptions.Refused`, nothing lit, nothing done on release)
  where its rows would no longer lie side by side (the gap cuts it, or some of its rows move and others stay), or where
  nothing would change. IntelliJ's `moveCell` moves a component by its start cell alone and can leave such a span
  straddling rows it no longer covers; Wayfarer refuses that instead. The pointer may leave the strip but not the
  canvas: over the palette or outside the designer the move is refused and a release there does nothing. In a grid
  whose first rows are scrolled out of sight, the strip's start is the line before the first row shown. Any change to
  the text during the drag (a Delete on the strips, an undo) ends it, so a release never moves rows by indices that
  have shifted since the press.
- GridBagLayout as a grid (2026-12-07, `docs/swing-grid-editing.md` step 5, IntelliJ's `RadGridBagLayoutManager`, a
  `RadAbstractGridLayoutManager` like GridLayoutManager's): `FormTextEdits.IsGrid` is true for both, and every grid
  path above takes a GridBag panel too: cell-edge drops and span inserts, `PlaceIn` (first empty cell, else a new
  row), tree drops beside a component (a new row), `Move`/`Step` by constraints, the captions with Insert/Split/Delete,
  span handles and caption moves. Only the `<grid row column row-span col-span>` attributes change, so each child's
  `<gridbag>` (weights, insets, ipad) stays as written; a new child gets `<gridbag weightx="0.0" weighty="0.0"/>`.
  GridBagLayout writes no `row-count`/`column-count` (`Grow` and `SetGrid` write none for it): its rows and columns
  are as far as its children reach (`CountsOf`), so an empty row inserted past the last child, as in IntelliJ, leaves
  nothing in the text, and one between children shows 0 px high (its caption still 8 px). A drop within 4 screen px
  of a row or column laid out with no room fills its empty cell (`FormDropTargets.InGrid`, lit as an 8 px strip
  across the line) instead of inserting another beside it; this holds for GridLayoutManager's empty rows too. Grow
  markers come from the weights the layout gave each row or column (`PreviewBand.Weight`, from
  `GridBagLayout.getLayoutWeights`, so a spanning child's weight counts where Swing puts it), else from the text (a
  span-1 child with `weightx` or `weighty` above 0). `SetGrid` checks overlap only when the cells change, so two
  children sharing a cell (Swing allows it) still take an anchor or fill. The previewer sends a GridBag panel's cells
  too (`FormRenderer.gridBagCells`: `GridBagLayout.getLayoutOrigin`, `getLayoutDimensions` and the weights; the wire's
  `Band` has an optional `weight`), and the form compiler and
  previewer already read GridBag children from their `<grid>` constraints (`FormCompilerTest.borderFlowAndGridBagLayouts`).
- Redraw: a designer edit, and any Undo/Redo, calls `DrawNow` at once. Text typed (or written by another tool)
  still waits out typing's pause, as Step 3's test asks.
- Not done here: a picture compared with the mockup (none was taken this session); XY and FormLayout containers take no drops; a nested form is not on the palette.

### Step 5 — Bound class

**Goal:** the bound-class half of the lectures.

**Read first:** `Fxml/FxmlControllerBridge.cs` (Java tokenizer, field/import/handler insertion, rename), `EditorWindow.FxmlController.cs`,
`EditorWindow.Explorer.cs` (`A.NewFxmlView`), `MainMenuPlaces.cs` / `EditorWindow.MainMenu.cs`.

**Changes:**
- **Explorer › Add › GUI Form…**: IntelliJ's dialog. It asks for the form name, the base layout manager
  (GridLayoutManager by default), a "Create bound class" check box and the class name. It writes the `.form` (a root
  JPanel, 1×1 grid) and the class, and opens the form in Design.
- **Field name** writes `private <Type> <name>;` in the bound class, with imports sorted in as FXML's Bind does.
  Renaming the binding renames the field, and a binding with no field is marked in the tree and the Property editor.
  - The access modifier follows IntelliJ's "Default accessibility for UI-bound fields" (private).
  - Bound fields get no JDT "value of the field … is not used" warnings, as IntelliJ hides them.
- **Create Listener** (component context menu, and Ctrl+O in IntelliJ's keymap):
  - The component class's `add…Listener` methods (ActionListener, MouseListener, KeyListener, FocusListener,
    ChangeListener, ItemListener…), then which methods to implement.
  - The code goes in the bound class's constructor (made if missing), and the caret lands in the body.
- **Code › Generate › Form main()**, a new Code › Generate… menu with Form main() its first item:
  - It is offered in a class bound by a form.
  - It writes IntelliJ's `main`, binding the root as `panel1` first if it is unbound (the L11 screenshot shows that field).
- `custom create` writes a `createUIComponents()` stub.
- Navigation:
  - **Form ↗ / Class ↗** jumps between the form and its class.
  - Go to Declaration on `bind-to-class` and `binding` goes to the class and the field.

**Verification:** pure edit tests (exact Java text) plus headless window tests: Field name → field, Create Listener →
L11's MouseAdapter code, Form main() → L11's `main`.

**As built:**
- `Forms/FormBoundClass` (pure): every edit is a `FxmlControllerEdit(Edits, Caret, Added, Words)` built on
  `FxmlControllerBridge`'s helpers (now `internal`) and its tolerant `FxmlJavaController`. No new Java lexer.
  - The GUI designer's imports are IntelliJ's: `javax.swing.*` (unless the class imports Swing classes one by one),
    listener and event types by name. They are sorted into IntelliJ's layout (others, `javax.*`, `java.*`).
    `ImportEdits`/`AppendedImports` take an optional order for this; FXML's order is unchanged.
  - `EnsureField` puts `private <Type> <name>;` after the last field, else at the top of the body. `RenameField`
    renames the field and its uses, or adds the field where the old one is missing.
  - `FormMain` and `CreateListener` chain the field (where missing) with the method or the listener call, and come out
    as one diff edit, so each is one undo step.
  - `FormMain` writes IntelliJ's five lines exactly; a static `main` already there is gone to, not written again.
  - `CreateListener` uses a curated catalog per class: `ListenersOf` gives the class's own listeners plus the common
    ones. Document listeners go through `getDocument().addDocumentListener`. The call goes before the constructor's
    `}`, or a `public X() {…}` is made after the last field. An adapter (MouseAdapter…) implements the ticked methods,
    each as `super.m(e);` as L11 shows, with the caret before `super.`. Without an adapter, every method is written.
    A one-method listener can be a lambda.
  - `EnsureCreateUIComponents` writes IntelliJ's stub with its TODO.
  - `IsUnusedBoundField`/`WithoutUnusedBound` drop JDT's "The value of the field C.f is not used" for bound fields.
  - `ReferenceAt` finds `bind-to-class`'s and `binding`'s values for Go to Declaration.
- `FormTextEdits.NewForm` writes IntelliJ's new-form template: a root grid, `<margin>` for GridLayoutManager only,
  `xy 20,20 500×400`, an empty `<properties/>`, `<border type="none"/>` and `<children/>`.
  `SetLayoutManager`'s attribute writing became `LayoutWritten`.
- `EditorWindow.FormBoundClass.cs` holds the window's side.
  - The bound class is found from `bind-to-class`, under the form's module's Java roots, then `ClassRoots`.
    `FxmlControllerState` is reused for it.
  - Edits go through `EditController`: an open tab is changed as one undo step, else the file is written
    ("(Main.java saved)").
  - A field name set or renamed (`BindingChanged`) writes or renames the field. A palette drop's auto-binding writes
    the field without replacing the drop's status. A field name removed leaves the field, as IntelliJ does.
  - Missing fields: `FormBoundFields` drives a `⚠` in the warning colour on the tree row, and the Property editor's
    "Main has no field x" note with **Create field**. The tree row's and canvas's context menu offer Create Listener…
    and Create Field x, or Go to Field x where the field exists.
  - Create Listener… is offered from the context menus, from Ctrl+O (Cmd+O) in the side panes, and as the action
    `app.forms.createListener`. `FormListenerDialog` shows the listeners, then the methods; ActionListener is chosen
    first, an adapter's first method is ticked, and "Use a lambda" is shown for one-method listeners. The `.java` tab
    is opened and the caret lands in the method.
  - **Code › Generate › Form main()** (`app.code.generateFormMain`) is in a new Code › Generate submenu, and in
    Generate… (`app.code.generate`, Alt+Insert, which had no action before). It is offered in a `.java` a form binds:
    a form in the same folder or open, or one found under the open folder (kept 3 s for menus). An unbound root is
    bound as `panel1` in the form first, and both edits are reported in the status line.
  - `custom create` turned on adds `createUIComponents()`.
  - **Class ↗** shows on `.form` tabs (disabled with the reason where the class is not found). **Form ↗** shows on a
    `.java` tab a form binds. Go to Declaration (and Ctrl+click) on `bind-to-class` goes to the class name, and on
    `binding` to the field. A missing field says so.
  - JDT's unused warnings for fields a form binds are dropped in `ApplyDiagnostics`.
- **Explorer › Add › GUI Form…** (`app.explorer.newGuiForm`) is offered in a Java main or test source folder (before
  import: a conventional root or `<open folder>/src`).
  - `NewGuiFormDialog` has: Form name; Base layout manager (GridLayoutManager, then IntelliJ's others); Create bound
    class (ticked); Class name, which follows the form name until it is typed in. It stays open with the reason when
    something is refused.
  - `CreateGuiForm` writes `package p;\n\npublic class X {\n}\n` and the form, never over an existing file. The class
    is taken back if the form cannot be written. The form is then opened in Design and revealed in the Explorer.
- Test note: in a checkout whose `artifacts/` still has the JVM host jars from a build without
  `WayfarerSkipJvmHost`, a real import runs and fails during headless tests. Its "Import of … failed" status can race
  `FxmlControllerSyncTests.RenamingAnIdInTheInspectorRenamesTheFieldAndItsUses`. The race was seen on the Step 4
  commit as well.
- Not done here: no picture of the new dialogs was taken; Create Listener writes nothing for nested forms or
  spacers; a renamed field's uses in other classes are not followed (the rename is of the bound class only).

### Step 6 — Lecture walkthrough

Do L11 (Hello World), L11-lab, L12's Login form, and Exercises 1–3 + L12-lab (`CounterGUI`, `GreetApp`,
`TempConverter`) in Wayfarer only. Record each as an acceptance test where possible, with real previewer pictures. Then
update the README (features, the JVM workflows paragraph) and `docs/todo.md`.

**As built:**
- `tests/WayfarerWanderer.Tests/FormLectureWalkthroughTests.cs`, six `[AvaloniaFact]`s in the `JVM trust` collection,
  run by default with no display. Each makes an IntelliJ project with `ProjectGenerator` (New Project's Java ›
  IntelliJ starter, on the lowest JDK 17+ here), opens it in a headless `EditorWindow` whose form previewer is the
  **real** staged process, and does the lecture through the window: `CreateGuiForm` (Add › GUI Form…), canvas drops
  with `FormDesignerView.TargetAt`/`Drop` at points of the boxes the previewer drew (the drop's words are checked:
  `cell 0, 0`, `new row 1`, `new column 1`, `cell 1, 1`…), field names, `text` and `model` typed into the Property
  editor's boxes and committed, `CreateFormListener` (anonymous class or lambda, asserting the caret lands in the new
  method body), `GenerateFormMain`, Save All. Then `JvmBuild` (javac and the form compiler; L11 uses the window's
  **Build Project** instead and checks `FormPreviews.Started` increases as the previewer restarts on the built classes
  and draws the same boxes), and a probe class run headless with `java -cp out/production/<module>` that exercises each
  program's panels and buttons. The five designer tests skip if the previewer or compiler is not staged or no JDK 17+ is
  found; the form-free L11-lab only needs a JDK 17+.
  - Each of the five designer walkthroughs checks its final drawing as a PNG (IHDR size = design × the reply's scale,
    more than eight colours, paint inside the components' boxes), and its probe lays the root out at 500 × 400 and
    prints its fields' bounds, which must equal the previewer's boxes exactly: the canvas and the program use one
    layout, the form compiler's.
  - L11: `Main.java` comes out exactly as the slides show it (fields, the constructor's `MouseAdapter`, Form main());
    the probe's `mouseClicked` sets `results` to `Hello World`.
  - L11-lab: Exercises 1–3 (`SimpleForm`, `ActionListenerDemo`, `CalculatorUI`) expose their panel factory methods called
    by both `main()` and `LabProbe`, so the probe clicks `ActionListenerDemo`'s real listener and lays out
    `CalculatorUI`'s real 4 × 4 `GridLayout`, while each `main()` runs headless up to its `JFrame` (`HeadlessException`).
    A module with no forms gets no form runtime.
  - L12 Login: labels, `JTextField`, `JPasswordField`, Login and Reset in a 3 × 2 grid made by a column drop and
    empty-cell drops; cells, echo char, Reset clearing both fields, Login reaching its `JOptionPane`.
  - CounterGUI (+ a Reset button beyond the slides), GreetApp (one `ActionListener` for the button and Enter, Greek
    text, a `" "` label) and TempConverter (`JComboBox` items `Celsius → Fahrenheit`/`Fahrenheit → Celsius`, the field
    changed to `JComboBox<String>` and still found; 100 °C → 212 °F, 32 °F → 0 °C, plus invalid input `"abc"` reaching
    its `JOptionPane`) with the root bound as `contentPane` and Form main() using it.
- `WAYFARER_LECTURE_PICTURES=<folder>` keeps each form's last drawing there; no pictures are committed.
- No product bug turned up: every step worked as Steps 1–5 built it. Friction noted, not changed: a combo box's field
  is written raw (`JComboBox`, Step 5's IntelliJ parity), so JDT warns until `<String>` is typed; rows of a form with
  no spacer spread over its 400-pixel height, as IntelliJ's GridLayoutManager lays them out; the canvas draws at its
  zoom (0.86× in a 1400 × 800 window), so small glyphs such as `→` read small. Deferred work is in `docs/todo.md`.
- README: a "Swing GUI Designer (IntelliJ forms)" feature section, and the JVM workflows paragraph. `site/` is left
  for the release that ships the designer.

---

## 7. Deferred

- **Maven / Gradle builds:** run the same instrumenter after `target/classes` / `build/classes` for Wayfarer's Run.
  Packaging (`mvn package`, `gradle jar`) would still lack it, so that needs a plugin or a documented antrun setup. Not
  needed by CS121.
- "Generate GUI into: Java source files" mode, Create Dialog Class, Form Snapshot, and a custom palette from
  `.idea/uiDesigner.xml`.
- Offering FormLayout (JGoodies); a look-and-feel chooser for the preview; editing nested forms in place.
- Bundled strings (`resource-bundle` text): drawn from the bundle on the classpath; editing them in the Property editor.
