<!-- The top half follows the landing page (site/layouts/home.html, facts in site/data/product.yaml).
     Pictures: docs/readme/, rendered from the real window (run-wayfarer skill); theme renders: site/static/img/.
     Each release updates the version lines and pictures here (wayfarer-release skill, README step). -->

<p align="center">
  <img src="docs/readme/banner.webp" width="100%" alt="Wayfarer Wanderer. An open IDE for Java and Kotlin. Wayfarer Wanderer keeps IntelliJ IDEA's way of working (the keymap, navigation, run configurations, tests and debugging) on an open language backend. Free and open source. Below the headline, the app paused at a breakpoint in Main.java, showing each variable's value beside its line.">
</p>

<p align="center">
  <a href="#get-started"><b>Get started</b></a> ·
  <a href="#why-wayfarer">Why Wayfarer</a> ·
  <a href="#features">Features</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#faq">FAQ</a> ·
  <a href="#development">Development</a>
</p>

<p align="center"><sub>Latest release: <a href="https://github.com/kzagoris/wayfarer-wanderer/releases/tag/v0.6.3"><b>0.6.3</b></a>
(<a href="docs/releases/0.6.3.md">what's new</a>) · Windows, macOS (alpha), and Linux · <a href="#download">Download</a></sub></p>

## Why Wayfarer

IntelliJ IDEA and [OpenIDEA](https://openidea.sh/en) aim to cover dozens of languages and every tool in one window. Wayfarer stays small and native, built only for Java and Kotlin on the JVM.

| | Wayfarer Wanderer | IntelliJ IDEA | OpenIDEA |
|---|---|---|---|
| **Languages** | Java and Kotlin only | Polyglot (Java, Kotlin, JS/TS, Python, SQL, …) | 60+ languages via generic LSP |
| **UI stack** | Native .NET, Avalonia, and Skia | JVM / Swing | OS WebView (React + CodeMirror 6) on Tauri |
| **JVM tooling** | Mixed Java+Kotlin Maven, `F4` Project Structure, JDK downloads, Spring Boot & JavaFX starters, FXML & Swing GUI designers, Compose previews | Full JVM & enterprise ecosystem | General LSP/DAP integration |
| **Scope** | Edit, build, JUnit, debug, Git, terminal | Full suite + AI assistants + plugin ecosystem | Editor + DB client + HTTP client + WASM plugins |
| **Licence** | MIT (no paid tier) | Free baseline + paid Ultimate tier | Apache-2.0 |
| **Linux download** | `74 MiB` (AppImage) · `80 MiB` (`.tar.gz`) | `1.55 GiB` (`.tar.gz`) | `94 MiB` (`.deb`) · `161 MiB` (AppImage) |
| **Installed on disk** | `74 MiB` (AppImage) · `180 MiB` (`.tar.gz`) | `4.6 GiB` | `261 MiB` (`.deb`) · `504 MiB` (AppImage) |
| **Idle memory (PSS)** | `183 MiB` (1 process) | `2.05 GiB` (`2,098 MiB`) | `522 MiB` (3 processes incl. WebKitGTK) |
| **Project window (warm)** | `0.9 s` | `8.2 s` | `1.1 s` |
| **Ready, CPU settled** | `6.5 s` (JDT LS + cached Kotlin classes) | `35.1 s` | `16.4 s` (JDT LS + Kotlin bridge) |
| **Project memory (PSS)** | `483 MiB` (IDE + JDT LS) | `2,799 MiB` | `1,524 MiB` (app + WebKitGTK + JDT LS + bridge) |
| **Quit** | `0.1 s` (`65 ms` all processes) | `0.7 s` (`727 ms` main process) | `0.1 s` (`55 ms` main; Java helpers stay alive) |

<sub>Measured on Arch Linux x64 (Intel Core i5-6600, Hyprland, full process-tree PSS from `/proc/*/smaps_rollup`, median of 3 runs): Wayfarer (AppImage and `.tar.gz`, ReadyToRun), OpenIDEA v0.1.56 (`.deb` native binary + WebKitGTK), and IntelliJ IDEA 2026.3.0.1. Project timings open `tests/fixtures/jvm/maven` (3-module mixed Java and Kotlin Maven reactor) with warm caches. Wayfarer runs Eclipse JDT LS (282 MiB) with persistent workspace caches and precompiled Kotlin classes on top of its 201 MiB IDE process (starting `kotlin-lsp` on demand when a Kotlin file opens); OpenIDEA runs JDT LS (660 MiB) and its Kotlin build-tools daemon (308 MiB) on top of 556 MiB for its app and WebKitGTK processes (without starting `kotlin-lsp` until a Kotlin file is opened).</sub>

## Features

### Mixed Java and Kotlin projects

Java and Kotlin files are handled by their own language servers: Eclipse JDT LS for Java and
`kotlin-lsp` for Kotlin. In Maven and Gradle projects, Wayfarer compiles Kotlin sources using the project's wrapper
so Java code can resolve Kotlin declarations, letting you jump between languages with
<kbd>Ctrl</kbd>+<kbd>B</kbd>, find usages, or jump to implementations. **Navigate › Go to Type Declaration**
(<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>B</kbd>), **Base Symbols** (<kbd>Ctrl</kbd>+<kbd>U</kbd>) and **Derived Symbols**
(<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>B</kbd>) follow a class or method to what it extends or overrides, or to what extends
or overrides it, across both languages and into library sources: one place is opened, several are listed. Format Java and Kotlin selections or whole files through **Code › Reformat Code**
(<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>L</kbd> in the IntelliJ keymap) or automatically on save, respecting `.editorconfig` and a bundled IntelliJ
default profile for Java. **Settings › Editor › Code Style** chooses that profile: IntelliJ IDEA's style (the default),
Eclipse's built-in style, or an Eclipse formatter XML file you pick (Settings takes its full path; one written into
settings by hand as a relative path is read against the project), told to a running Java language server at once — and
again when it registers, where the choice changed while it was starting — with IntelliJ's style standing in, said once
in the status bar, if the file later goes missing or cannot be read: the file is checked again before each reformat,
its fallback pushed where it has gone and the file itself again where it has returned. Kotlin keeps
IntelliJ's own formatter, with no choice.

**Settings › Editor › Saving** also saves changed files when the focus leaves the window or goes to the terminal, and,
where you turn it on, once no key or click has come for a while. A file changed on disk meanwhile, one that cannot be
read back as text, a read-only file and a file in a folder that is not trusted are left unsaved, autosave never
reformats, and a save that fails says so in the status bar with the file left modified. Autosave saves at once,
on the window's thread, through the same path as Save: no typing can land between its check and its write, so
what it writes is the newest text. On Windows a save another program holds its file against can still be landing
when the save returns; if that landing then fails, the file is left modified and the status bar says it could not
be saved. **Ensure a final line break on save** ends every save, autosave too, with a line
break, unless the file's `.editorconfig` says `insert_final_newline` is false.

<p align="center">
  <img src="docs/readme/java-calls-kotlin.webp" width="760" alt="Main.java calls GreetingKt.message. Quick Documentation shows the Kotlin function as Java sees it: example.GreetingKt, String message(@NotNull String name).">
</p>
<p align="center"><sub>Quick Documentation (<kbd>Ctrl</kbd>+<kbd>Q</kbd>) on a Kotlin function called from Java (using the
<code>tests/fixtures/jvm/maven</code> fixture).</sub></p>

### JavaFX FXML designer

Open an `.fxml` file to switch between **Code**, **Split**, and **Design** modes, all sharing one text buffer and one
undo history. The preview renders with your project's own JDK, JavaFX, and stylesheets, while the filterable Palette,
Component Tree, and Inspector edit the FXML directly. **Bind @FXML** and **Create Handler** keep the view and its
controller in sync, and renaming an `fx:id` or `#handler` updates both files together.

<p align="center">
  <img src="docs/readme/fxml-designer.webp" width="100%" alt="The Temperature Converter view in Design mode: Palette and Component Tree on the left with Button #convertBtn chosen, the real JavaFX canvas outlining the Convert button at line 22, and the Inspector showing fx:id convertBtn bound with @FXML and defaultButton true.">
</p>

### Swing GUI Designer (IntelliJ forms)

IntelliJ GUI Designer forms (`.form`) open in Design, with Code and Split one click away, and are saved in IntelliJ's
own format, so a project moves between IntelliJ and Wayfarer with no extra diff. **Add › GUI Form…** in a Java source
folder makes the form and its bound class. Drag components from the Swing Palette onto the canvas (into a grid cell, a
new row or column, or a span insert on `GridLayoutManager` and `GridBagLayout` panels), resize spans with cell-snapping
handles, insert, split, delete, or drag row and column captions, arrange components in the Component Tree, and set field
names, text, combo box items and grid constraints in the Property editor. Each field name is written into the bound
class as `private JButton runMe;`.
**Create Listener** adds a listener to the class's constructor, as an anonymous class or a lambda, and
**Code › Generate › Form main()** writes the `main` that shows the form in a `JFrame`. The canvas is drawn headless
in Metal by your project's JDK from a stand-in class, so the bound class's constructor, listeners and
`createUIComponents()` never run to draw it (compiled custom Swing components from the module's classpath do draw, so
previewing requires a trusted workspace). IntelliJ projects compile forms into their classes when they build, so Run
and Debug work with every bound field set.

### Compose previews and Hot Reload

A Kotlin file with top-level `@Preview` functions opens in **Split**: the code on the left, and a card for each preview
on the right, drawn by the module's own Compose for Desktop from its built classes at the preview's `widthDp`,
`heightDp`, and background. Saving a file of the module builds it and draws the previews again; **Build & Refresh** does
the same on demand. Click a card to go to its `@Preview`, and the card under the caret is outlined. Previews that take
parameters are listed but not drawn.

For a Gradle module that uses Compose, **Run > Run with Compose Hot Reload** starts the current main class through the
[Compose Hot Reload](https://github.com/JetBrains/compose-hot-reload) plugin's `hotRun` task. While it runs, each save
calls the module's `reload` task, which swaps the changed code into the running window and keeps its state. The ⚡ chip
in the toolbar shows how the last reload went, and clicking it opens the Build output. The module must apply the
`org.jetbrains.compose.hot-reload` plugin.

<p align="center">
  <img src="docs/readme/compose-preview.webp" width="100%" alt="TrailCards.kt open in Split mode: Kotlin @Preview functions on the left with the caret on TrailSummaryLight, and two live Compose Material 3 preview cards (Light outlined in amber, and Dark below it) rendered on the right beside the Build & Refresh button.">
</p>

### Problems and quick fixes

Errors and warnings from JDT LS and `kotlin-lsp` are underlined in the editor, marked on the error stripe, and
repeated at the end of their line. When errors come from sources the build generates and has not written yet, a notice says
so, and **Generate Sources** has your build write them. A module whose build file is broken is named as the problem, while
the rest of the project stays open and readable. The Problems tool window groups them by file (worst severity first) with
Expand All, Collapse All, and a filter that opens matching files, and the status bar
shows the open file's error and warning counts. Hover over a problem to see the server's preferred fix, or press
<kbd>Alt</kbd>+<kbd>Enter</kbd> for every fix at the caret. A light bulb stands in the gutter beside the caret's line where
one is offered — lit where it fixes a problem there, a quiet outline where there are refactorings alone — and clicking
it opens that same list; **Settings › Editor › Analysis and Hints › Show a light bulb beside the caret's line** leaves
it lit for fixes only, or never shows it. A fix within the file is applied as one undo step. A fix
that changes another file, creates a class, or runs a server command first shows a preview listing each file it will
touch (modified, created, renamed or deleted); **Apply** writes them all as one undoable change, and Undo takes the
whole set back. The previewed files are checked again before anything is written — a file changed while the preview
was open, a path that now leaves the folder through a symbolic link, and a binary file that cannot be kept for Undo
are all refused — and a failure part-way through rolls the files already written back, leaving nothing half-applied.
An overwrite (creating over an existing file, or renaming onto one) is one reversible change: Undo restores what was
there and Redo puts the replacement back. New problems wait until you pause typing, so the line you're editing
doesn't light up mid-word.

### Selecting and finding usages

**Extend Selection** (<kbd>Ctrl</kbd>+<kbd>W</kbd>) and **Shrink Selection** (<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>W</kbd>)
widen and narrow the selection by the code's structure: the word, its statement, its block, the file. Where a
server offers no selection ranges, the editor widens by the word, strings and brackets, the line and the block,
step by step instead.

Rest the caret on a name and its uses in the file light up, reads and writes drawn apart. **Highlight Usages in
File** (<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F7</kbd>) keeps them lit until <kbd>Escape</kbd>, and **Next Usage**
and **Previous Usage** (<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Down</kbd> and <kbd>Up</kbd>) step through them.

**Show Usages** (<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>F7</kbd>) lists every usage of the name at the caret in a
popup by the caret, by file and line with the line's code. The declaration itself is not counted: references are
asked for without it, and any place still given for it is left out. <kbd>Up</kbd> and <kbd>Down</kbd> choose,
<kbd>Enter</kbd> goes there, <kbd>Escape</kbd> closes the popup, and **Open in Find Window** puts the same list in
the Find tool window. Find Usages counts the same way, without the declaration.

Above each type and method near what is on screen, a count stands: how many places use it and, for an interface
or a method that can be implemented or overridden, how many implementations it has. Clicking a count lists its
usages or its implementations. The counts are asked only while the file's language server is already running,
kept until the file changes, and can be turned off in **Settings › Editor › Analysis and Hints › Show usage counts over declarations**.

### Refactorings and Parameter Info

**Code › Optimize Imports** (<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>O</kbd>) tidies a file's imports, or every Java and Kotlin
file under a folder or module chosen in the Explorer (asked first; one file chosen optimizes only that file, and a
folder run skips files with unsaved changes open and files whose server offers no organize-imports action rather
than stopping at them). **Refactor › Extract Method**, **Introduce Variable**, **Introduce Constant**, **Introduce
Field**, **Introduce Parameter** and **Inline** ask the server for the refactoring at the caret or selection and
apply it as one undo step, leaving the new name selected for renaming; one that reaches other files goes through
the same preview, revalidation and rollback as a multi-file fix. **Refactor This**
(<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Shift</kbd>+<kbd>T</kbd>) lists Rename and every refactoring the server offers
there. **Parameter Info** (<kbd>Ctrl</kbd>+<kbd>P</kbd>) shows the call's signature above it with the current
parameter in bold — following the caret, including in a call you have not finished typing yet, and highlighting the
right parameter when several share a type — and appears as you type `(` or `,` unless turned off in Settings; it is
greyed, with why, where the running server offers no signature help, as the refactorings are where it offers no
code actions.

<p align="center">
  <img src="docs/readme/problems.webp" width="100%" alt="Main.java with an unresolved name, lines, underlined in red. Its card says lines cannot be resolved to a variable and offers Change to 'line' and More actions…. Two unused-code warnings are faded at the end of their lines, and the Problems tool window lists 1 error and 2 warnings.">
</p>

### Safe opening with Workspace Trust

When you open an unfamiliar repository, Wayfarer asks whether to **Trust Project** (or trust all projects in its parent
folder), **Preview in Safe Mode**, or **Cancel**. In Safe Mode you can browse and edit files right away while build
scripts, Maven or Gradle wrappers, language-server imports, and launches stay paused. Clicking **Trust Project** (or
confirming when you trigger Build, Run, Debug, or Tests) starts the import and keeps any unsaved edits intact, even if
the import fails. You can also pre-trust project directories in **Settings › Trusted Folders**.

Opening a folder while another one is open asks where the new one goes: **This Window**, **New Window**, or **Cancel**,
with **Don't ask again** keeping the answer in **Settings › System Settings › Open project in**. A new window is
another Wayfarer on that folder, asking its own trust question. If the folder being left has unsaved files, Wayfarer
then asks **Save All**, **Don't Save**, or **Cancel** before it goes; a save that fails cancels the opening and says why.
Opening the folder already open, and opening a folder while standalone files are open with no project, ask the same
question before anything closes. Changing a file while the question stands asks again about the files as they then
stand, autosave waits while the question is up, and only one folder opening runs in a window at a time.

**Close Project**, closing the window, **Exit** (or the system's Quit), and **Restart to Update** ask the same question.
With several windows open, each is asked about its own files before the first closes, and one **Cancel** keeps them all
open. **Save All** never overwrites a file another program changed or deleted meanwhile: everything stays open, and the
status bar names the file, for you to save over it yourself or leave with **Don't Save**. When the system shuts down
there is no time to ask, so Wayfarer saves what autosave may and names the rest in its log.

### Moving round the window, and between related files

**Next Region** and **Previous Region** take the keys round the window in one order (the toolbar, the open tool
windows, each editor split, the status bar), wrapping at the ends and passing over anything closed, and give them
back where they last were in the region entered. They work from the terminal and from tool windows, and an open popup
keeps its keys. In Rider's Visual Studio keymap they are <kbd>F6</kbd> and <kbd>Shift</kbd>+<kbd>F6</kbd>; every keymap
keeps <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>`</kbd> and <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Shift</kbd>+<kbd>`</kbd>.

**Open in New Window**, in a tab's menu, the **Window** menu, or Find Action, opens the tab's file in a window of its
own, saving it first where it has unsaved changes. **Go to Related** (<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Home</kbd> in
the VS Code keymap) goes between an FXML view and its controller, a `.form` and its bound class, and a test and the
file it tests, listing the choice where several stand related. Both are greyed, with why, where they cannot run.

| Step | What happens |
|---|---|
| **Open** | Choose **Preview in Safe Mode** to browse and edit files right away |
| **Trust** | Nothing in the repository runs until you click **Trust Project** |
| **Import** | Your Maven or Gradle wrapper imports modules, packages, and source/test roots |
| **Work** | Build, test, run, and debug as usual |

<p align="center">
  <img src="docs/readme/restricted-mode.webp" width="100%" alt="A freshly opened Maven project in Safe Mode. A banner says Safe Mode · Read & edit only and Build, Run, and code assistance are paused until you trust this project, with a Trust Project button.">
</p>

### Familiar keymaps

Select **IntelliJ IDEA** in **Settings › Keymap** if you want the standard JetBrains shortcuts. Visual
Studio, VS Code, and Emacs keymaps are included as well.

| Action | Keys | Action | Keys |
|---|---|---|---|
| Search Everywhere | <kbd>Shift</kbd> <kbd>Shift</kbd> | Build | <kbd>Ctrl</kbd>+<kbd>F9</kbd> |
| Go to Declaration | <kbd>Ctrl</kbd>+<kbd>B</kbd> | Run | <kbd>Shift</kbd>+<kbd>F10</kbd> |
| Quick Documentation | <kbd>Ctrl</kbd>+<kbd>Q</kbd> | Debug | <kbd>Shift</kbd>+<kbd>F9</kbd> |
| Rename | <kbd>Shift</kbd>+<kbd>F6</kbd> | Toggle Breakpoint | <kbd>Ctrl</kbd>+<kbd>F8</kbd> |
| Show Intention Actions | <kbd>Alt</kbd>+<kbd>Enter</kbd> | Step Over | <kbd>F8</kbd> |
| Reformat Code | <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>L</kbd> | Project Structure | <kbd>F4</kbd> |
| Terminal | <kbd>Alt</kbd>+<kbd>F12</kbd> | Step Into | <kbd>F7</kbd> |

<p align="center">
  <img src="docs/readme/keymap.webp" width="560" alt="Settings, Keymap page with IntelliJ IDEA chosen: Build Current Module is Ctrl+F9, Back is Ctrl+Alt+Left, Branches is Ctrl+Shift+backtick.">
</p>

Press **Quick Documentation** again to focus the card. Use <kbd>Tab</kbd> and <kbd>Shift</kbd>+<kbd>Tab</kbd>
to move between links and actions, then <kbd>Enter</kbd> to activate one. Long diagnostics offer **Show Whole Message**.

### Debugging with inline values

Set a breakpoint with <kbd>Ctrl</kbd>+<kbd>F8</kbd>, start a debug session with
<kbd>Shift</kbd>+<kbd>F9</kbd> (or attach to an already-running JVM over JDWP via **Run › Attach to JVM…**), and step through code using <kbd>F8</kbd> and <kbd>F7</kbd>. When
execution pauses, the Debug tab lists the call stack and local variables while the editor displays
variable values inline next to each line. While paused you can use **Run to Cursor** and **Force Run to
Cursor** to run to a line, **Force Step Into** and **Force Step Over** to step through library code and
past breakpoints, and **Smart Step Into** to choose one of the calls on a line. **Show Execution Point**
returns to the stopped line, **Drop Frame** rewinds the chosen frame to its call site, and an attached
session can **Detach** and later **Reattach to Process**.

Right-click a breakpoint or press <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F8</kbd> on its line to edit it.
Set a Java condition (also in Kotlin), a hit count such as `%5`, or a log message like `count = {count}`.
Clear **Suspend** to log and continue. **Remove once hit** makes a breakpoint temporary.
**Settings › Build, Run and Debug › Debugger** lists the class patterns stepping never enters (add, edit or remove
them there; **Force Step Into** ignores the list), says whether a condition that cannot be evaluated stops the
program or is only written to the Debug console while it goes on, and turns off the warning that method
breakpoints can slow HotSpot.
Breakpoints follow edits and are saved per folder. During a debug session, existing breakpoints keep their
locations in the running build. Restart debugging to use the edited source. **Run › View Breakpoints** also manages method entry
and exit, caught and uncaught exceptions, and muting. Use the Run menu to import or export JSON.

<p align="center">
  <img src="docs/readme/debugger.webp" width="100%" alt="Paused at a breakpoint on line 10 of Main.java. Inline values show name = Wanderer and line = Hello, Wanderer. The Debug tab lists the frame main:10 and the locals args, travellers, name and line.">
</p>

### Clickable output in Run, Debug and the Terminal

Stack traces and compiler messages in the Run and Debug consoles are links: click a frame such as
`at example.Main.run(Main.java:5)` to open the file at that line, and a frame naming a JDK or library class
opens its library source where the language server has it. In the Terminal, file and folder paths are links too
(hold <kbd>Ctrl</kbd>, or <kbd>Cmd</kbd> on the Mac, while you click), read against the terminal's working
directory where the shell reports it (OSC 7) or the tab's starting folder, so a relative path still resolves
after you `cd` somewhere else. Web addresses in all three open in your browser.

### Files dropped on the window, and folds kept per file

Drag files or a folder from your file manager onto Wayfarer: a folder, or a `pom.xml` or Gradle build file,
opens as the project through the same trust question as **File › Open**; files dropped with it open only once
that settles, where the folder opened (in this window as before, if the folder was cancelled or went to a new
window), in order, the last one active. Dropped on the Terminal, their paths are typed for the shell, quoted, and
run only when you press Enter — unless a path holds a control character, when nothing is typed and the status bar
says why.

A file's folds are kept with its folder, captured when typing pauses, on closing its tab, on switching folder and
as the window closes. Close its tab, or quit and start Wayfarer again, and the regions you had folded are folded again,
including stretches you folded yourself with **Collapse Selection** or **Collapse Block** — laid at once as the file
opens, in plain text and while its language server is still starting, and kept where the window closes before that
server first answers. Where no folds are kept, **Settings › Editor › Code Folding** decides. Each kept fold carries a
fingerprint of its text (its length and a hash), so a file changed on disk since — text another program put earlier in
it, say — keeps only the folds whose text still stands where it stood; the rest are dropped rather than fold the wrong
lines, as are your own folds kept before fingerprints were kept. Two Wayfarer windows on one folder merge the folds
each changed instead of overwriting each other.

### New project wizard

Create Java projects using IntelliJ, Maven, or Gradle, Kotlin projects using Maven or Gradle, JavaFX applications
with Maven or Gradle, or a Spring Boot web application in Java or Kotlin. You can pick a detected JDK, add one from
disk, or download one directly from the dialog. New Project can also create a Git repository with a `.gitattributes`
and an `.editorconfig`.
New projects are staged first and moved into place only after every file is generated, so you won't be left
with a partial directory if creation fails.

<p align="center">
  <img src="docs/readme/new-project.webp" width="640" alt="New Project dialog: a Spring Boot project named trailhead, in Java with a Gradle build, on JDK temurin-21. Create Git repository is ticked, with a .gitattributes and an .editorconfig.">
</p>

### Project Structure

Project Structure follows IntelliJ's layout: each page lists its items beside the chosen one's details, with a
count of problems on each page. Give a module its own JDK, change a dependency's scope in its row, mark folders
in the Sources tab, and add libraries from Maven Central or from disk. A project with a `.sdkmanrc`, `.tool-versions` or
`.java-version` is imported, built, tested and run on the Java it names, unless you choose another. A Maven project's
profiles are on the Project page: tick one to bring its modules in. In the IntelliJ keymap, <kbd>F4</kbd> on a
module in the project tree opens it here.

<p align="center">
  <img src="docs/readme/project-structure.webp" width="760" alt="Project Structure, Modules page, with the app module chosen: its JDK is temurin-24 at language level 17, and the Sources tab lists app/src/main/java as Sources, resources as Resources, and the test folders as Tests and Test Resources.">
</p>

### GraphQL

Wayfarer colours GraphQL operations and schemas in `.graphql`, `.gql` and `.graphqls` files and opens `.graphqlrc` as YAML.

### SQL, web files and Dockerfiles

The files next to a JVM project's code open coloured: Flyway and Liquibase `.sql` migrations, HTML templates with their
`<style>` and `<script>`, CSS, SCSS and Less stylesheets, JavaScript and TypeScript (JSX and TSX too), and Dockerfiles and
Containerfiles. **Comment with Line Comment** and **Comment with Block Comment** use each language's own marks, and Markdown's
fenced blocks in these languages are coloured as well. This is colouring only: no language server reads these files, so there
is no completion, navigation or error checking in them, and they do not fold.

### Git files

`.gitignore` files get completion for untracked paths, a card explaining what each line ignores, and warnings
for lines that match nothing or only tracked files. `.gitattributes` files get completion, cards, and syntax
colouring. The project tree's Git menu has **Add to .gitignore** and **Go to Ignoring Line**.

### File history

**Show History** opens a file's or folder's commits in a tab of the Git window, following a file through its renames,
committed or staged (a file moved with plain `mv` and not staged is a new file to Git, with no history). **Show History
for Selection** lists the commits that changed the lines you selected, matched to the last commit's lines even with
unsaved edits above them. **Compare with Revision** opens one of the file's commits beside your version, under the name
the file had then, and **Compare with Branch or Tag** does the same for a branch or tag. They are in the Git menu, the
editor's right-click menu and the project tree's Git menu, where they act on the file or folder chosen.
Coding agents get the same history from `vcs_log`.

### JUnit tests, gutter run icons, and the Tests window

JUnit tests run through your project's Maven or Gradle build. Each run writes to a fresh report directory
so stale results from an earlier pass can't mask a failed build.

A run icon sits in the gutter beside each test class, each test method, and each `main` (Java
`public static void main`, the `void main()` of a Java compact source file, a Kotlin top-level `main`, and a
`@JvmStatic main`). A test's icon is coloured by its last outcome. Clicking it offers **Run** and **Debug**
for that method, class, or program. **Run Tests** and **Debug Tests** in the **Tests** menu run what the caret
(or the Explorer selection) stands in, and the menu names it, for example "Run 'AppTest.greets()'". Debugging
a test starts the test JVM suspended on a loopback port Wayfarer chooses, then attaches to it with the
window's breakpoints, for Maven and Gradle alike.

The **Tests** tool window shows the last run as a tree: module, class, then method, with parameterized and
repeated invocations nested under their base method. Each row carries its outcome and time, and the header
carries the counts and total duration (for example `1 failed, 3 passed · 142 ms`, or `Running…` with the
counts so far while a run is under way). A report that could not be read is counted there too (`1 report
unreadable, 3 passed`), since its tests may have failed, and the Build output names its class. Its toolbar has
Rerun, Rerun Failed, Run All, Debug, and Stop, toggles for showing passed and ignored (skipped) tests (kept in
**Settings › Build, Run and Debug › Unit Tests**, changed by the toggles themselves), Expand All and Collapse
All, and Run Until Failure, which runs the last (or caret's) tests again and again until one fails, a run
fails to build, runs no tests or leaves an unreadable report, you stop it, or 100 passes complete, naming the
pass under way and the pass it failed on in the header.
The filter narrows the tree, keeping the module and class rows above matching tests. Enter or a double-click
on a test, class, or invocation goes to its source line: where a report carries no source path (as passing
tests' reports usually do not), the test is found in the module's test sources by its class and method, and
the editor opens at the method (or at its class where the method is not found).

A failed test's detail shows its message, its expected and actual values where the failure carries them, and
its stack trace with clickable links: every frame and file path opens in the editor at its line, as in the
Run and Debug consoles. An `assertEquals` failure adds **Click to see difference**, which opens the same
diff view as Compare Files on the expected and actual strings, titled "Expected" and "Actual".

### MCP server for coding agents

Wayfarer ships a built-in Model Context Protocol (MCP) server so coding agents such as Claude Code, Codex,
Claude Desktop, and OpenCode can work through the same language servers, debugger, and build tools you see in
the window.

- **Attach to your window (`--mcp-attach [PID] [FOLDER]`):** an agent joins the Wayfarer window open on its
  working folder, or starts one if none is open. Every edit is one undo step and opens tabs behind yours without
  moving your caret. On Linux and macOS, an attached agent keeps its session across in-place Wayfarer updates
  (sessions pinned to an explicit PID report that the updated window must be rejoined).
- **Consent and Workspace Trust for attached sessions:** your window asks before admitting an agent (with an
  option to remember a folder in **Settings › MCP Server**), before any tool changes files or runs code, and
  before opening another folder. Untrusted folders stay in Safe Mode for agents too: builds, runs, tests,
  debugging, terminal commands, and dependency edits are refused until you trust the project. Start with
  `--no-mcp` to disable the agent socket for a window.
- **Standalone headless IDE (`--mcp [FOLDER]`):** runs a headless Wayfarer directly on standard input and output
  for unattended agent sessions. Unlike attached sessions, standalone `--mcp` trusts the workspace it starts on
  and runs tools without interactive consent prompts.
- **JVM and UI tools:** agents get semantic Java and Kotlin navigation (`definition`, `usages`, `hierarchy`,
  `find_symbol`, `outline`, `symbol_info`, `diagnostics`), refactoring (`rename`, `refactor`, `format`,
  `code_actions`), Maven/Gradle builds, JUnit runs, JDWP debugging (launching via `debug_start` or attaching to
  an existing JVM via `debug_attach`), Compose Hot Reload, Maven Central search and dependency edits, JDK and
  Project Structure management, Git, terminal commands, and UI inspection (`app_*`) for Wayfarer's own windows
  (`app: "ide"`) and launched Java 17+ Swing or JavaFX applications (`app: "run"` for direct and default Gradle
  runs without a custom build task, and `app: "debug"` for debugger launches started by Wayfarer; external JDWP
  attaches do not inject the UI agent).

Open **Settings › Agents** to detect installed coding agents (Claude Code, Claude Desktop, Codex, Copilot, Antigravity,
Grok Build, OpenCode, Pi, and T3 Code) and connect them in one click with previewed config edits, or open
**Settings › MCP Server** for ready-to-copy configuration snippets pointing at your installed copy of Wayfarer (for
example `./WayfarerWanderer-linux-x64.AppImage`, `wayfarer-wanderer` from the Linux archive installer, or
`WayfarerWanderer.App`).

### Themes and accessibility

Wayfarer includes six themes, each with dark and light variants. Choose Wayfarer, Cubicle, High Contrast (WCAG AAA), Tokyo Night, Dracula (Alucard in light mode), or Catppuccin (Mocha and Latte) at first start or in Settings → Appearance.
Optional sound cues announce what the caret lands on, and UI states never rely on colour alone.

| Theme | Dark | Light |
|---|---|---|
| **Wayfarer**<br>Spacious layout in deep blues | ![Wayfarer dark preview](site/static/img/wayfarer-dark.webp) | ![Wayfarer light preview](site/static/img/wayfarer-light.webp) |
| **Cubicle**<br>Compact layout for dense workspaces | ![Cubicle dark preview](site/static/img/cubicle-dark.webp) | ![Cubicle light preview](site/static/img/cubicle-light.webp) |
| **High Contrast**<br>WCAG AAA contrast for text and borders | ![High Contrast dark preview](site/static/img/high-contrast-dark.webp) | ![High Contrast light preview](site/static/img/high-contrast-light.webp) |
| **Tokyo Night**<br>Blue and violet accents | ![Tokyo Night dark preview](src/WayfarerWanderer.App/Shell/Assets/FirstStart/tokyo-night-dark.webp) | ![Tokyo Night light preview](src/WayfarerWanderer.App/Shell/Assets/FirstStart/tokyo-night-light.webp) |
| **Dracula**<br>Dracula Classic and Alucard | ![Dracula dark preview](src/WayfarerWanderer.App/Shell/Assets/FirstStart/dracula-dark.webp) | ![Dracula light preview](src/WayfarerWanderer.App/Shell/Assets/FirstStart/dracula-light.webp) |
| **Catppuccin**<br>Mocha and Latte pastels | ![Catppuccin dark preview](src/WayfarerWanderer.App/Shell/Assets/FirstStart/catppuccin-dark.webp) | ![Catppuccin light preview](src/WayfarerWanderer.App/Shell/Assets/FirstStart/catppuccin-light.webp) |

## How it works

Wayfarer focuses on the desktop IDE shell and delegates language intelligence and builds to standard tools:

| Component | Role |
|---|---|
| **Wayfarer Wanderer** | Window chrome, actions, keymaps, run configurations, test runner, and debugger UI. Built with .NET and Avalonia on top of the editor, terminal, Git, and DAP libraries from [Passenger](https://github.com/Zaneris/passenger). |
| **Java** | [Eclipse JDT LS](https://github.com/eclipse-jdtls/eclipse.jdt.ls) for completion, navigation, hover docs, formatting, rename, and inlay hints. |
| **Kotlin** | [JetBrains kotlin-lsp](https://github.com/Kotlin/kotlin-lsp/releases) standalone language server. |
| **Build system** | Maven and Gradle invoked through your repository's own wrapper, matching what your team and CI run. |

## Get started

### Download

The current release is **0.6.3** ([release notes](docs/releases/0.6.3.md)). These links always fetch the latest
release.

| | Linux x64 | Windows x64 | macOS Apple Silicon *(alpha)* |
|---|---|---|---|
| **Installer / AppImage** | [`WayfarerWanderer-linux-x64.AppImage`](https://github.com/kzagoris/wayfarer-wanderer/releases/latest/download/WayfarerWanderer-linux-x64.AppImage) | [`WayfarerWanderer-windows-x64.exe`](https://github.com/kzagoris/wayfarer-wanderer/releases/latest/download/WayfarerWanderer-windows-x64.exe) | [`WayfarerWanderer-macos-arm64.dmg`](https://github.com/kzagoris/wayfarer-wanderer/releases/latest/download/WayfarerWanderer-macos-arm64.dmg) |
| **Archive / Portable** | [`WayfarerWanderer-linux-x64.tar.gz`](https://github.com/kzagoris/wayfarer-wanderer/releases/latest/download/WayfarerWanderer-linux-x64.tar.gz) | [`WayfarerWanderer-windows-x64-portable.zip`](https://github.com/kzagoris/wayfarer-wanderer/releases/latest/download/WayfarerWanderer-windows-x64-portable.zip) | [`WayfarerWanderer-macos-arm64.zip`](https://github.com/kzagoris/wayfarer-wanderer/releases/latest/download/WayfarerWanderer-macos-arm64.zip) |

Installed copies and the Linux AppImage update themselves. To run a portable copy, unpack the archive (or place the
Linux AppImage) and put a folder named `data` beside the app (beside `WayfarerWanderer.app` on macOS, or beside the
`.AppImage` file on Linux): Wayfarer then keeps all its settings and state there. Portable copies don't update
themselves.

The Windows installer isn't code-signed, so SmartScreen may ask you to confirm it. macOS support is currently
in **alpha** and the app is ad hoc signed: the first time you open it, allow it in
**System Settings → Privacy & Security**. On Linux, run the AppImage directly, or unpack the `.tar.gz` archive and run
`install.sh`. Every release lists its checksums in `SHA256SUMS` on the
[releases page](https://github.com/kzagoris/wayfarer-wanderer/releases).

### Build from source

Requires .NET SDK 11.0.100, Python 3, and JDK 21.

```sh
git clone https://github.com/kzagoris/wayfarer-wanderer.git
cd wayfarer-wanderer
dotnet restore WayfarerWanderer.slnx --locked-mode --configfile vendor/passenger/nuget.config
python3 tools/build-jvm-host.py
dotnet run --project src/WayfarerWanderer.App --no-restore
```

### Language servers

Wayfarer does not bundle language servers. When a needed language server is not detected, Wayfarer prompts you with a one-click download into its managed folder, or you can install them yourself:

- **Java:** Eclipse JDT LS. Downloaded on demand into `~/.local/share/wayfarer/jdtls/<version>/` (`%LOCALAPPDATA%\wayfarer\jdtls\<version>\` on Windows), or detected via `WAYFARER_JDTLS_HOME` or VS Code's `redhat.java` extension.
- **Kotlin:** JetBrains' standalone `kotlin-lsp`. Downloaded on demand, or unpacked from
  [kotlin-lsp releases](https://github.com/Kotlin/kotlin-lsp/releases) into
  `~/.local/share/wayfarer/kotlin-lsp/<version>/` (`%LOCALAPPDATA%\wayfarer\kotlin-lsp\<version>\` on
  Windows). Wayfarer picks the newest version in that directory containing `bin/intellij-server`. You can
  override the path with `WAYFARER_KOTLIN_LSP_HOME`, or fall back to an installed VS Code Kotlin
  extension.

## FAQ

<details>
<summary><b>Is it free?</b></summary>

Yes. Wayfarer Wanderer is free and open source under the MIT licence, with no subscription or licence
server required.
</details>

<details>
<summary><b>Is it a fork of IntelliJ IDEA?</b></summary>

No. It follows IntelliJ IDEA's workflow and includes its keymap, but it's a separate .NET and Avalonia
application built on the open-source Passenger editor libraries. Java and Kotlin support comes from Eclipse
JDT LS and JetBrains' `kotlin-lsp`.
</details>

<details>
<summary><b>Which projects can it open?</b></summary>

Maven multi-module builds, Gradle builds (Groovy or Kotlin DSL), and folders whose only project file is
an IntelliJ `.iml`. Mixed Java and Kotlin repositories are supported out of the box.
</details>

<details>
<summary><b>Does it create Spring Boot projects?</b></summary>

Yes. New Project offers a Spring Boot web application in Java or Kotlin, built with Maven or Gradle. Choosing
Spring Boot dependencies from start.spring.io, as IntelliJ's generator does, is planned for a future release.
</details>

<details>
<summary><b>Can I use JetBrains' own language server?</b></summary>

Not yet. Support for an optional IntelliJ backend (using your own JetBrains licence) is planned for a
future release, while the open-source language servers will remain the default.
</details>

<details>
<summary><b>Which platforms are supported?</b></summary>

Windows (x64), Linux (x64), and macOS (Apple Silicon, alpha). You can also build from source on any of these
platforms.
</details>

## Development

Wayfarer builds on
[Passenger](https://github.com/Zaneris/passenger)'s editor and libraries, copied
into `vendor/passenger` (see [Passenger copy](#passenger-copy)). The window
itself is Wayfarer's own: the shell pieces it took from Passenger live in
`src/WayfarerWanderer.App/Shell/`, each file headed with the Passenger file it
came from. Wayfarer references only Passenger.Core, Text, Editor, Dap, Terminal
and Vcs, never Passenger.App. Install the .NET SDK named in `global.json` and
Python 3, then build from a clone in its own directory.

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

### Passenger copy

`vendor/passenger` is an ordinary folder of Wayfarer's history, not a
submodule. It keeps only the parts of
[Passenger](https://github.com/Zaneris/passenger) that Wayfarer's build uses:
the Core, Text, Editor, Dap, Terminal, Vcs and Analyzers projects, the four
theme files Editor reads from Passenger.App, the TextMate grammars Wayfarer
embeds, and the licences and root build files.
[`vendor/passenger.json`](vendor/passenger.json) names the upstream commit it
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

#### Shell copies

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

#### No "Passenger" in the window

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

### Tests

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

### Editor themes and publish check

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

### JVM workflows and release validation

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

Wayfarer does not bundle language servers: see [Language servers](#language-servers)
for where it finds JDT LS and `kotlin-lsp`.

`tools/build-jvm-host.py` also builds the FXML previewer (`jvm/fxml-previewer`,
staged to `artifacts/fxml-previewer`). It draws a `.fxml` file offscreen with
the project's own JDK, JavaFX and classpath, and never makes its controller.
`python3 tools/build-jvm-host.py --test` runs the host's and the previewer's
tests. On Linux JavaFX needs a display even offscreen: without one the drawing
tests are skipped, so run them under `xvfb-run`.

It builds the Compose previewer too (`jvm/compose-previewer`, staged to
`artifacts/compose-previewer`). It draws a Kotlin file's `@Preview` functions
headless with `ImageComposeScene`, on the module's own JDK and runtime
classpath, so the project's Compose version draws them. It needs no display.

It builds the GUI form compiler too (`jvm/form-compiler`, staged to
`artifacts/form-compiler` with its JetBrains jars in `lib/`). It runs on an
IntelliJ module's compile JDK after `javac`; its third-party notices are in
[`jvm/form-compiler/NOTICES.md`](jvm/form-compiler/NOTICES.md).

And it builds the GUI form previewer (`jvm/form-previewer`, staged to
`artifacts/form-previewer` with the same JetBrains jars in `lib/`). It draws a
`.form` headless, in Metal, on the module's runtime JDK and classpath, from a
stand-in class, so the form's bound class never runs. It needs no display.

See [JVM backend validation](docs/validation/jvm-backends.md) for the
mixed-language fixture results.

See [release validation](docs/validation/release.md) for packaged application
checks and the required platform evidence.

## Licence

Wayfarer Wanderer is under the [MIT License](LICENSE). The Passenger copy in
`vendor/passenger` and the files adapted from it keep Passenger's own MIT
licence ([`vendor/passenger/LICENSE`](vendor/passenger/LICENSE)), and the
third-party parts they carry are listed in
[`vendor/passenger/THIRD_PARTY_NOTICES.md`](vendor/passenger/THIRD_PARTY_NOTICES.md).
