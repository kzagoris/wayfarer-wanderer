# Lost edits, and the next Passenger gaps

**Status:** All four items are implemented (Items 1 and 2 on 2026-12-17, Items 3 and 4 on 2026-12-18).

Items 0–7 of `2026-12-11-passenger-gaps.md` are done but for what `docs/todo.md` records. This plan takes four of the things
a recheck on 2026-12-17 put first: one loss of work, then three features whose code is largely in the repository already.

Compared: Wayfarer `161c49d` with Passenger `d2808f43b` (v0.5.7 + 13 commits), by dumping the actions registered at start
(`window.Actions.Registry.All`, a throwaway headless test: 338) against upstream's ids, and reading the code of each
doubtful one. The vendored copy is at `ebfb2ddc`; nothing here needs it updated.

| Item | What | Mostly |
|---|---|---|
| 1 | Unsaved changes asked about before a window or project closes | Wayfarer's own |
| 2 | Colours for SQL, HTML, CSS, JavaScript, TypeScript and Dockerfiles | Declarations; grammars vendored |
| 3 | Show History, Compare with Branch, Compare with Revision | Port of `MainWindow.History.cs`; views already here |
| 4 | Go to Type Declaration, Base Symbols, Derived Symbols | New, over the two language servers |

Order: 1 first. 2, 3 and 4 do not depend on each other.

## How every item is done

As in `2026-12-11-passenger-gaps.md`: hand-ported with English literals in place of `Words`, each copied file stamped; every
action registered, placed in `MainMenuPlaces`, found by Find Action, and greyed with its reason (`WhyNot`); one test class
per item; `NoPassengerInUiTests` green. One item, its review, its findings fixed, then the next. A picture of each new
popup or window state for the review. README's feature list follows what a person sees. What is left out goes in
`docs/todo.md` with its reason, and what an item finishes is taken out of it.

---

## Item 1: unsaved changes before a window or project closes

**Today.** Opening another folder asks Save All / Don't Save / Cancel (`AskAboutUnsavedAsync`,
`EditorWindow.Trust.cs`). These ways out do not, and drop the edits:

- **File › Close Project:** `CloseProjectAsync` (`EditorWindow.MainMenu.cs:184`) goes straight to `ResetOpenDocuments`.
- **Closing the window:** `CloseSession` (`EditorWindow.Debug.cs:781`) turns autosave off first, so even the save that
  losing the focus would have made does not happen.
- **Exit, and the system's Quit:** `Quit()` (`EditorWindow.ConfirmClosing.cs:109`) closes every window the same way.
- **Restart to Update:** `RestartToUpdateAsync` (`EditorWindow.Updates.cs:354`) says "Saving and closing to install…" and
  then calls `Quit()`, which saves nothing.

**Decision: ask, with the dialog opening a folder already uses.** Passenger saves everything on close and asks only about
what it cannot save. Wayfarer already asks when one folder is left for another, so leaving it by closing asks the same
way. To save without asking instead, only step 2's "modified" branch changes: it goes straight to Save All.

1. **The dialog names the act.** `UnsavedChangesDialog` takes what is about to happen in place of `opening`: "before
   opening X", "before closing X" (the project), "before closing this window", "before Wayfarer exits", "before
   installing version X". Its three answers and Escape stay as they are.
2. **One question for every leave.** Split `AskAboutUnsavedAsync` so its loop (captured versions, autosave held, asked again
   if a file changed meanwhile) takes those words and the status text for a refused save. Opening a folder keeps its
   behaviour and its tests unchanged.
3. **Close Project** asks before `++workspaceRequest` and everything after it. Cancel leaves the project as it stands. A
   second Close Project, or an open begun while the question stands, is refused as a second open is today.
4. **Closing the window** asks in `OnClosing`, after `ConfirmFirst` and before `base.OnClosing`, where nothing has been let
   go of yet. As `CloseConfirmedAsync` does: `e.Cancel = true`, ask, then close again with the answer remembered. The
   remembered answer holds only for the captured files and versions (`UnsavedStillAsApproved`); an edit since asks again.
5. **A file only a diff has open** is saved as the diff closes (`CloseDiffsOf`). Settle those before the question, so one
   whose save fails is asked about with the rest.
6. **Exit, Quit and Restart to Update** ask every window's question before `Quit()` closes the first one, each over its own
   window. One Cancel stops the whole quit with every window still open. This must come before `Quit()`:
   `RestartToUpdateAsync` takes a window still visible and not `closing` as one that refused, which a window waiting on a
   question would look like.
7. **The system shutting down** (`WindowCloseReason.OSShutdown`) cannot wait for an answer: what may be autosaved is saved
   (`CanAutosave`'s rules), the rest named in the log. Nothing is asked.
8. **Save All here never overwrites another program's change.** `SaveAllModified` writes without looking. Before it runs
   for a leave, a file that is `ChangedOnDisk` stops the close, naming the file. The person then saves it themselves,
   or answers Don't Save.
9. **A save still landing** (Windows, `OpenDocument.Landing`) is waited for before the window closes, by the
   `SettleLandingsAsync` that opening a folder uses.
10. **Windows nobody is at** (headless, no kept settings) ask nothing and go on, as `AskAboutUnsavedAsync` does now. An
    agent's input does not reach the dialog: `EditorWindow.Agents.cs:394` refuses it by type already. Closing the project or
    quitting through `ide_action` over unsaved files is refused, as an agent's open is.

**Not in this item** (stays in `docs/todo.md`): Save and Save All overwriting a file changed on disk when asked for
directly, and closing one modified tab, which saves it without asking, as upstream does.

**Tests** (`UnsavedOnLeavingTests`, using `UnsavedChangesPromptRunner` and `WindowsInstead`):

- Close Project and window close, each with Save All (the file holds the text), Don't Save (it does not) and Cancel (still
  open, still modified, the session alive).
- A file edited while the question stands is asked about again.
- A read-only file, and one changed on disk: the window stays open and says which.
- Two windows, the second cancelled: neither closes. Restart to Update cancelled: no restart, the notice back.
- Both questions on (Confirm before closing, then unsaved): each asked once, in that order.
- Nothing modified: nothing asked.

---

## Item 2: colours for SQL, HTML, CSS, JavaScript, TypeScript and Dockerfiles

**Today.** `Shell/Languages/Language.cs` declares Java, Kotlin, Groovy, XML, JSON, GraphQL, YAML, Properties, Markdown,
Shell and the Git files. Anything else opens as plain text, among them the SQL of a Flyway migration, a Thymeleaf
template, JavaFX's CSS and a Dockerfile. The grammars lie in
`vendor/passenger/src/Passenger.Languages/TextMate/Grammars/` and are not embedded.

1. **Declare**, with upstream's names, patterns and comment marks (`Passenger.Languages/Language.cs`):

   | Id | Files | Grammar | Comments |
   |---|---|---|---|
   | `sql` | `*.sql` | `sql.tmLanguage.json` | `--`, `/* */` |
   | `html` | `*.html`, `*.htm` | `html.tmLanguage.json` | `<!-- -->` |
   | `css` | `*.css` | `css.tmLanguage.json` | `/* */` |
   | `scss` | `*.scss` | `scss.tmLanguage.json` | `//`, `/* */` |
   | `less` | `*.less` | `less.tmLanguage.json` | `//`, `/* */` |
   | `javascript` | `*.js`, `*.mjs`, `*.cjs`, `*.jsx` | `JavaScript.tmLanguage.json` | `//`, `/* */` |
   | `typescript` | `*.ts`, `*.mts`, `*.cts` | `TypeScript.tmLanguage.json` | `//`, `/* */` |
   | `typescriptreact` | `*.tsx` | `TypeScriptReact.tmLanguage.json` | `//`, `/* */` |
   | `dockerfile` | `Dockerfile`, `Dockerfile.*`, `Containerfile`, `Containerfile.*`, `*.dockerfile` | `docker.tmLanguage.json` | `#` |

2. **No server folds.** Upstream folds most of these by their servers' answers (`serverFolds: true`). Wayfarer runs no web
   server, so leave that off. `FoldScan.Xml` does not fit HTML, whose `<br>` and `<img>` never close. These files have no
   folds for now; say so in `docs/todo.md`.
3. **Embed** the nine grammars in `WayfarerWanderer.App.csproj` (about 1 MB before compression), and add the missing ids to
   `LanguageIds.All` (`dockerfile` is there). `SyntaxColourTests` already fails for a language not listed.
4. **Notices:** `Shell/Languages/NOTICES.md` gets each grammar's entry from `vendor/passenger/THIRD_PARTY_NOTICES.md`
   (its lines from 1455), and any licence text not linked yet beside the others.
5. **Grammars within grammars:** HTML's includes `source.css` and `source.js`, which resolve once those are declared. SCSS's
   includes `source.sassdoc`, which nobody carries; its `///` comments stay comments. Markdown's fenced blocks in these
   languages should gain their colours by the same lookup.
6. **What follows a language elsewhere:** Comment with Line or Block Comment (CSS and HTML have block marks alone), bracket
   pairs not matched inside strings and comments, the status bar's language name, the HTML preview still opening, diffs
   and Find in Files' preview coloured.

**Tests** (in `SyntaxColourTests`): for each language a short sample whose keyword, string and comment come out in their
scopes; a `<style>` and a `<script>` in HTML; a fenced `sql` block in Markdown; the file-name patterns; commenting a line
in CSS and SQL. Open the largest minified `.js` at hand and confirm typing stays smooth.

---

## Item 3: a file's history, and comparing it with a branch or revision

**Today.** The views were ported without their ways in:

- `GitView.ShowHistory(HistoryScope, title)` (`Shell/ToolWindows/GitView.cs:123`) has no caller.
- `CompareWithAsync` (`EditorWindow.Diffs.cs:158`) is called only from that history tab's menu.
- The editor's right-click menu names all four actions (`EditorWindow.ContextMenu.cs:126`) and leaves them out without a
  word, as they are not registered.

Port `MainWindow.History.cs` (`d2808f43b`) as `EditorWindow.History.cs`:

1. **`HistoryScopeAsync(path, lines)`** decides what Git is asked:
   - A file renamed since the last commit is asked about under its old name (`HistoryScope.From`, `Vcs.Origin`).
   - Lines are the editor's, unsaved changes included, turned into the last commit's through `Vcs.DiffAsync` and
     `FileDiff.HeadLines`. Lines not committed yet are refused, saying so.
   - A path outside the repository is refused.
2. **The agents' `vcs_log`** (`Mcp/WayfarerTools.Ide.cs:285`) builds its own scope and misses both renames and unsaved
   lines. It takes the same method.
3. **Show History** (a file, or a folder from the Explorer) and **Show History for Selection…** (the lines selected, or the
   caret's) open their tab in the Git window, or bring forward the one already open.
4. **Compare with Branch or Tag…** lists branches and tags, the current branch first, in the existing `RevisionsPopup` (Get
   from Branch's), and opens the version beside the file.
5. **Compare with Revision…** lists the file's own commits (subject, then short hash, author and time) and opens the one
   chosen under the name the file had then. `RevisionsPopup` lists `BranchInfo` only, so this needs a second
   `SearchPopup<HistoryCommit>`.
6. **`CompareWithAsync` takes `origin`**, as upstream's does: a file renamed since the last commit is found in the other
   version under its old name.
7. **Where they act:** the file shown, or the Explorer's chosen row while it has the keys (`Target`). The Explorer's Git
   submenu (`EditorWindow.Explorer.cs:358`) has only the .gitignore actions; add Compare with Revision, Compare with Branch
   and Get from Branch for a file, and Show History for a file or folder. Get from Branch acts on `SourcePath` alone today
   and takes the same target.
8. **Menus:** Git, beside Get from Branch (`MainMenuPlaces.cs:265`).

**Tests** (`FileHistoryTests`, on a repository made in the test): a file's history across a rename; a folder's; a
selection's with unsaved lines above it; uncommitted lines refused; comparing with a branch, with a revision from before
a rename, and with a branch that lacks the file; the Explorer's row winning over the open file; each action greyed with
its reason outside a repository; the same scope from `vcs_log`.

---

## Item 4: Go to Type Declaration, Base Symbols, Derived Symbols

**Today.** The keymaps bind all three (in IntelliJ IDEA's: Ctrl+Shift+B, Ctrl+U, Ctrl+Alt+B) and the right-click menu's Go
To names them, but none is registered.

**What the servers offer.** Started once each on an empty folder (2026-12-17), JDT LS 1.64.0 and kotlin-lsp 271.3588.0 both
advertise `typeDefinitionProvider`, `implementationProvider` and `typeHierarchyProvider`. What they answer for a given
symbol was not tried.

1. **Try the answers first**, on the Maven fixture, for a class, an interface, an overriding method and a variable, in Java
   and Kotlin: `typeDefinition`, `implementation`, and `prepareTypeHierarchy` with its supertypes. The open question is
   whether `prepareTypeHierarchy` on a method gives the methods it overrides. JDT LS's 1.21.0 release notes say it has
   method hierarchy; for kotlin-lsp nothing was found either way. Write what comes back here before building on it.

   **Found (2026-12-18),** with JDT LS 1.64.0 and kotlin-lsp 271.3588.0 started as Wayfarer starts them, on the Maven fixture
   with `example.shapes` added: `Shape` and `Polygon` in Java (library), `Square` and `RoundedSquare` in Kotlin (library),
   `Tile` in Java (app) extending `Square`, and `describe()` beside `describe(String)`.
   - *JDT LS, `typeDefinition`:* on a class, the class itself; on a variable of a Kotlin type, the class bridge's
     `jdt://…/Square.class` at 0:0; on a `String` variable, the JDK's `String.class`. On a method's declaration or call, and
     on a primitive variable, it never answers (waited 3 minutes).
   - *JDT LS, `prepareTypeHierarchy`:* on a type, the type; on a method, the **containing type** with `data.method` and
     `method_name`: a method hierarchy. Its supertypes and subtypes are the types declaring that method, at the method;
     a type that only passes it on comes as kind 21 (Null). Overloads are told apart (`describe(String)` gives
     `Shape.describe(String)` alone). Type supertypes include `java.lang.Object`; bridge classes come at 0:0 and can be
     walked through (`Square` → `Polygon`). On a variable, nothing.
   - *JDT LS, `implementation`:* on `Shape`, `Polygon`, `Tile` and the bridge's `Square` and `RoundedSquare`; at a call of
     `describe()` it also lists `Polygon.describe` (a base) and `Square` twice. `documentSymbol` works on `jdt://` too,
     with names like `describe(String)`.
   - *kotlin-lsp, `typeDefinition`:* on a method, its return type; on `Double` or `String`, the standard library's source
     as `jar:///…/kotlin-stdlib-2.2.20-sources.jar!/…/String.kt`, though on other runs `kotlin.String` came as the compiled
     `kotlin-stdlib-2.2.20.jar!/kotlin/kotlin.kotlin_builtins`; on a parameter of a Java type, the Java source; on a JDK
     type, `jrt:///…/String.class`, which has no source.
   - *kotlin-lsp, `prepareTypeHierarchy`:* always the type, also on a method (no method hierarchy), and at a call the
     **enclosing class** rather than the method called's. Supertypes: `Square` → `Polygon` (no `Any`), `Polygon` →
     `Object` (`jrt:`) and `Shape`. Subtypes: `Square` → `RoundedSquare` and `Tile`, across into Java.
   - *kotlin-lsp, `implementation`:* on `Square.area`, `RoundedSquare.area` and `Tile.area`; at `shape.describe(…)`, the
     Java and Kotlin overrides; on `describe(prefix)`'s declaration, nothing. `documentSymbol` gives `describe` with the
     detail `(String): String`, and nothing for Java files.

   So: a method's bases come from JDT LS's method hierarchy and, in Kotlin, from each base type's outline matched by name
   and parameters; Derived Symbols on a Java method uses the method hierarchy rather than `implementation`, which lists a
   base at a call. A call is first taken to its declaration (`definition`), so kotlin-lsp's hierarchy is the method's own
   class. Go to Type Declaration on a Java method or primitive is said rather than asked; any other unanswered ask is
   given 20 s.
2. **Client** (`JvmLanguageClient`): declare `typeDefinition` (with `linkSupport`) at `initialize`, read `HasTypeDefinition`
   there and in `Registered`, and add `TypeDefinitionAsync` beside `ImplementationAsync`.
3. **One way to go to several places.** `GoToImplementationAtAsync` (`EditorWindow.Usages.cs:558`) already does it: one
   target is gone to, several are listed in the Find window, and an answer that comes after the caret moved is dropped.
   Take its body out as a method given the request and the words, and have all four actions use it.
4. **Go to Type Declaration:** the type of the variable, parameter, field or expression at the caret. A library's type opens
   its source, as Go to Declaration's does (`jdt://`). A primitive has no declaration, and the status bar says so.
5. **Base Symbols:** on a type, its supertypes through every level, nearest first, each once (`RelatedSymbols.Walk`, with its
   limit and its guard against cycles). On a method, the methods it overrides or implements, by what step 1 found. Where
   a server gives only the type's supertypes for a method, find the method in each by `documentSymbol`, matching name and
   parameter types. Where the parameters cannot be told apart, list the candidates rather than choose one.
6. **Derived Symbols:** on a type, its subtypes through every level; on a method, `implementation` without the method
   itself.
7. **A class in Java with a base in Kotlin, or the reverse:** each server sees the other language through compiled classes or
   Wayfarer's class bridge. Places in those are mapped back to source by `ResolveLocationsForUiAsync`; check that it does so
   for hierarchy items too.
8. **Menus:** Navigate, beside Go to Implementation (`MainMenuPlaces.cs:96`). Greyed, with the reason, where no file is open,
   the file is not Java or Kotlin, or the server lacks the request.

**Tests** (`RelatedSymbolsTests`): against `TestLanguageSession` for one, several, none, a stale answer and a cycle; against
the real servers on the Maven fixture for each case of step 1, with an overloaded method and a mixed Java and Kotlin
hierarchy.

---

## Left for later

Found by the same recheck and not planned here:

- **Vim mode:** the engine is vendored; the window's side, its settings and the order of keys are not done.
- **Next in value:** the documentation card beside the completion list; several programs running at once (Run Another Copy,
  Stop All); Change Signature, Move, Safe Delete, Extract Interface and Pull Up/Push Down, which need dialogs of
  Wayfarer's own.
- **Upstream fixes since the vendored commit:** the login shell read again where its files start tmux or end early
  (`9c96112a3`), programs found past a dead link on the PATH (`8a66acc69`), a text changed on its window's thread alone
  (`c08a90db9`), tool windows moved by hand kept through a theme's layout (`b924b7597`). The first three arrive with the
  next vendored update, the first needing Wayfarer's own change to `Load` merged.
- **Large systems:** Item 8 of `2026-12-11-passenger-gaps.md`, with the web, JSON and YAML language servers (about 6,700
  lines of App code), which that table does not list.
