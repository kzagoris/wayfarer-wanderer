// From Passenger 494009d7 src/Passenger.App/AppActions.cs, MIT (notices/Passenger/LICENSE), without the macOS shell
// command's actions, Parameter Info's overload steps and the completion list's kind filters (Wayfarer has none of them).
// Taken from v0.5.1: RunAnything on Ctrl tapped twice in every keymap (cf7a51450), and ReportProblem. Taken from v0.5.2
// (914d39e52): Next and Previous Split, on their keys; the numbered bookmarks, on their keys; Paste from History, on Rider's
// keys for it; the previews' Editor Only, Editor and Preview and Preview Only, on VS Code's keys, an SVG's and an HTML
// file's toggle taking the Markdown preview's keys (KeysIn). Left at the stamp: Choose Run and Debug Configuration, and the
// rest of v0.5.1's and v0.5.2's actions.
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell;

/// <summary>The ids of the IDE's own actions, beside the editor's (<see cref="EditorActions"/>), and the keymaps of each
/// platform that bind both by id, keys and mouse gestures: Rider's Visual Studio keymaps for these too, its VS Code
/// keymaps and IntelliJ IDEA's. Each action is declared by its feature (<see cref="IdeAction"/>, in the window's <see
/// cref="ActionRegistry"/>).</summary>

public static class AppActions
{
    /// <summary>A folder to open as the workspace, the system's panel taking files or folders, not both: here it takes the
    /// keys Rider's keymaps give Open Solution (RiderOpenSolution), Ctrl+Shift+O in every keymap but VS Code's on Windows,
    /// which gives it VS Code's own Open Folder keys, Ctrl+K, Ctrl+O.</summary>
    public const string OpenFolder = "app.openFolder";

    /// <summary>A file to open in the editor, never as the workspace: IntelliJ's Open (OpenFile), which Rider's Visual Studio
    /// and VS Code keymaps give Ctrl+O (Cmd+O on the Mac) and IntelliJ IDEA's none.</summary>
    public const string OpenFile = "app.openFile";

    /// <summary>Rider's New Solution (RiderNewSolution), which its keymaps give no keys.</summary>
    public const string NewSolution = "app.newSolution";

    /// <summary>Rider's New Project (NewRiderProject), a project added to the open solution.</summary>
    public const string NewProject = "app.newProject";

    /// <summary>IntelliJ's Project Structure (ShowProjectStructureSettings): the project, its modules, libraries and JDKs.</summary>
    public const string ProjectStructure = "app.projectStructure";

    // Wayfarer's own, of the builds linked in the opened folder. No keymap gives them keys.
    public const string LinkBuild = "app.linkBuild";
    public const string LinkedBuilds = "app.linkedBuilds";
    public const string ReloadLinkedBuild = "app.linkedBuild.reload";
    public const string ReloadLinkedBuilds = "app.linkedBuilds.reload";
    public const string CancelLinkedImport = "app.linkedBuild.cancelImport";
    public const string TrustLinkedBuild = "app.linkedBuild.trust";
    public const string UnlinkBuild = "app.linkedBuild.unlink";
    public const string Exit = "app.exit";

    // Rider's NextProjectWindow and PreviousProjectWindow (Next and Previous Solution Window), whose keys its Visual Studio
    // keymaps take from their parents: Mac OS X 10.5+'s and $default's.
    public const string NextProjectWindow = "app.nextProjectWindow";
    public const string PreviousProjectWindow = "app.previousProjectWindow";

    // Rider's File Encoding (ChangeFileEncodingAction) and Line Separators (ConvertTo*LineSeparators), which its keymaps
    // give no keys.
    public const string FileEncoding = "app.fileEncoding";
    public const string LineSeparatorsCrlf = "app.lineSeparators.crlf";
    public const string LineSeparatorsLf = "app.lineSeparators.lf";
    public const string LineSeparatorsCr = "app.lineSeparators.cr";

    // The indent widget's menu, which no keys open, and its conversions of a file's lines.
    public const string FileIndentation = "app.fileIndentation";
    public const string ConvertIndentationToTabs = "app.convertIndentation.tabs";
    public const string ConvertIndentationToSpaces = "app.convertIndentation.spaces";

    // Rider's ChangeTargetFramework (Target Framework), the status bar's context widget, which its keymaps give no keys.
    public const string TargetFramework = "app.code.targetFramework";
    public const string Save = "app.save";
    public const string SaveAll = "app.saveAll";
    public const string CloseTab = "app.closeTab";
    public const string NextTab = "app.nextTab";
    public const string PreviousTab = "app.previousTab";

    // Rider's Switcher: Ctrl+Tab, and Ctrl+Shift+Tab going the other way, in $default's and Mac OS X 10.5+'s own lists,
    // which every keymap here takes; Control on the Mac too.
    public const string Switcher = "app.switcher";
    public const string SwitcherBackward = "app.switcherBackward";
    public const string GoToFile = "app.goToFile";
    public const string GoToLine = "app.goToLine";
    public const string GoToSymbol = "app.goToSymbol";

    // Rider's SearchEverywhere: a double Shift in every keymap, with Ctrl+T (Cmd+T on the Mac) in its Visual Studio keymaps
    // and F1 and Ctrl+Shift+A in its VS Code keymap for Windows and Linux.
    public const string GoToEverything = "app.goToEverything";

    /// <summary>Rider's RunAnything: Ctrl tapped twice in every keymap.</summary>
    public const string RunAnything = "app.runAnything";
    public const string FileStructure = "app.fileStructure";

    // Rider's ShowNavBar (Jump to Navigation Bar): Ctrl+F2 (Cmd+F2 on the Mac) in its Visual Studio keymaps, Ctrl+Shift+;
    // (Cmd+Shift+; on the Mac) in its VS Code keymaps, Alt+Home in $default's and Mac OS X 10.5+'s, whose Cmd+Up is the
    // editor's Text Start here.
    public const string JumpToNavigationBar = "app.jumpToNavigationBar";

    // Rider's GotoRelated (Related Symbol), here a XAML or Razor file's code-behind and back: its Visual Studio keymaps'
    // Ctrl+Alt+F7 and Cmd+Shift+F7, its VS Code keymaps' (from their parents) Ctrl+Alt+Home and Ctrl+Cmd+Up.
    public const string GoToRelated = "app.goToRelated";
    public const string FindAction = "app.findAction";
    public const string FindInFiles = "app.findInFiles";
    public const string RecentFiles = "app.recentFiles";

    // Rider's RecentChangedFiles (Recently Changed Files), RecentLocations, JumpToLastChange (Last Edit Location) and
    // JumpToNextChange (Next Edit Location); the last has no keys in its Visual Studio keymaps, Recent Locations none in
    // the macOS one.
    public const string RecentChangedFiles = "app.recentChangedFiles";
    public const string RecentLocations = "app.recentLocations";
    public const string LastEditLocation = "app.lastEditLocation";
    public const string NextEditLocation = "app.nextEditLocation";

    // Bookmarks: Rider's, on the Visual Studio keymaps' Ctrl+K chords.
    public const string ToggleBookmark = "app.bookmarks.toggle";
    public const string NextBookmark = "app.bookmarks.next";
    public const string PreviousBookmark = "app.bookmarks.previous";
    public const string ShowBookmarks = "app.bookmarks.show";

    // The numbered bookmarks: Rider's ToggleBookmark0 to 9 on Ctrl+Shift and the digit (but 5 in its VS Code keymaps), and
    // GotoBookmark0 to 9 on Ctrl and the digit, in every keymap, the Mac's too.
    public const string ToggleBookmark0 = "app.bookmarks.toggle0";
    public const string ToggleBookmark1 = "app.bookmarks.toggle1";
    public const string ToggleBookmark2 = "app.bookmarks.toggle2";
    public const string ToggleBookmark3 = "app.bookmarks.toggle3";
    public const string ToggleBookmark4 = "app.bookmarks.toggle4";
    public const string ToggleBookmark5 = "app.bookmarks.toggle5";
    public const string ToggleBookmark6 = "app.bookmarks.toggle6";
    public const string ToggleBookmark7 = "app.bookmarks.toggle7";
    public const string ToggleBookmark8 = "app.bookmarks.toggle8";
    public const string ToggleBookmark9 = "app.bookmarks.toggle9";
    public const string GoToBookmark0 = "app.bookmarks.goTo0";
    public const string GoToBookmark1 = "app.bookmarks.goTo1";
    public const string GoToBookmark2 = "app.bookmarks.goTo2";
    public const string GoToBookmark3 = "app.bookmarks.goTo3";
    public const string GoToBookmark4 = "app.bookmarks.goTo4";
    public const string GoToBookmark5 = "app.bookmarks.goTo5";
    public const string GoToBookmark6 = "app.bookmarks.goTo6";
    public const string GoToBookmark7 = "app.bookmarks.goTo7";
    public const string GoToBookmark8 = "app.bookmarks.goTo8";
    public const string GoToBookmark9 = "app.bookmarks.goTo9";

    /// <summary>Each digit's Toggle Bookmark and Go to Bookmark, at the digit's place.</summary>
    public static IReadOnlyList<(string Toggle, string GoTo)> NumberedBookmarks { get; } =
    [
        (ToggleBookmark0, GoToBookmark0), (ToggleBookmark1, GoToBookmark1), (ToggleBookmark2, GoToBookmark2), (ToggleBookmark3, GoToBookmark3),
        (ToggleBookmark4, GoToBookmark4), (ToggleBookmark5, GoToBookmark5), (ToggleBookmark6, GoToBookmark6), (ToggleBookmark7, GoToBookmark7),
        (ToggleBookmark8, GoToBookmark8), (ToggleBookmark9, GoToBookmark9),
    ];
    public const string ReplaceInFiles = "app.replaceInFiles";
    public const string ShowSettings = "app.settings";
    public const string ShowLog = "app.showLog";
    public const string About = "app.about";
    public const string CheckForUpdates = "app.checkForUpdates";

    /// <summary>Help › Report a Problem…: GitHub's new issue page for Wayfarer, filled in, in the browser; no keys.</summary>
    public const string ReportProblem = "app.reportProblem";
    public const string RestartToUpdate = "app.restartToUpdate";

    // The running version's release notes: no key of Rider's.
    public const string WhatsNew = "app.whatsNew";
    public const string ShowNuGet = "app.showNuGet";
    public const string Profile = "app.profile";
    public const string ShowProfiler = "app.showProfiler";

    // DB Deck: its connections, their explorer, a table's data and query consoles.
    public const string ShowDatabase = "app.showDatabase";
    public const string DatabaseRefresh = "app.database.refresh";
    public const string DatabaseConnect = "app.database.connect";
    public const string DatabaseAdd = "app.database.add";
    public const string DatabaseConnectionEdit = "app.database.connectionEdit";
    public const string DatabaseConnectionRename = "app.database.connectionRename";
    public const string DatabaseConnectionRemove = "app.database.connectionRemove";
    public const string DatabaseConnectionShare = "app.database.connectionShare";
    public const string DatabaseConnectionUnshare = "app.database.connectionUnshare";
    public const string DatabaseOpenTable = "app.database.openTable";
    public const string DatabaseCancel = "app.database.cancel";
    // An object's DDL: Show DDL on Go to Declaration's keys in DB Deck, as Rider's Jdbc.OpenEditor.DDL takes them
    // (KeysIn); its scripts into a console, no key of Rider's.
    public const string DatabaseShowDdl = "app.database.showDdl";
    public const string DatabaseScriptCreate = "app.database.scriptCreate";
    public const string DatabaseScriptAlter = "app.database.scriptAlter";
    public const string DatabaseScriptDrop = "app.database.scriptDrop";

    // A console's Run Statement, Rider's Console.Execute.Multiline: Ctrl+Enter, the Mac's Cmd+Enter, which Visual Studio's,
    // VS Code's and IntelliJ IDEA's keymaps give the editor's Start New Line Before, Start New Line and Split Line, so a SQL
    // file takes theirs (KeysIn).
    public const string DatabaseConsole = "app.database.console";
    public const string DatabaseNewConsole = "app.database.newConsole";
    public const string DatabaseRun = "app.database.run";
    // Stop Statement, Rider's Console.Jdbc.Cancel, on Stop's keys in a console running a statement (KeysIn).
    public const string DatabaseRunStop = "app.database.runStop";
    // A SQL file run whole: no key of Rider's. The console's connection's history: Rider's Console.History.Browse, Ctrl+Alt+E.
    public const string DatabaseRunFile = "app.database.runFile";
    public const string DatabaseHistory = "app.database.history";
    // A console's statement explained as a plan's tree: Rider's Console.Jdbc.ExplainPlan, no key of its own.
    public const string DatabaseExplain = "app.database.explain";
    // A console's transaction in manual commit: Rider's Console.Transaction.Commit, $default's Ctrl+Alt+Shift+Enter.
    public const string DatabaseCommit = "app.database.commit";
    public const string DatabaseRollback = "app.database.rollback";
    // A table's changes not yet written: Submit on Run Statement's keys, Add Row on Generate's, Delete Rows on Delete Line's
    // and Revert on Rollback's, as Rider's data grid takes them (KeysIn).
    public const string DatabaseSubmit = "app.database.submit";
    public const string DatabaseRevert = "app.database.revert";
    public const string DatabaseAddRow = "app.database.addRow";
    public const string DatabaseDeleteRows = "app.database.deleteRows";
    // A table's page read again, its first page, the one before or after it and its last, its rows counted, its read
    // stopped, and its filter applied or cleared, as its bar's buttons and its More menu run them: no key of Rider's for any.
    public const string DatabaseTableReadAgain = "app.database.tableReadAgain";
    public const string DatabaseTableFirstPage = "app.database.tableFirstPage";
    public const string DatabaseTablePreviousPage = "app.database.tablePreviousPage";
    public const string DatabaseTableNextPage = "app.database.tableNextPage";
    public const string DatabaseTableLastPage = "app.database.tableLastPage";
    public const string DatabaseTableCount = "app.database.tableCount";
    public const string DatabaseTableStop = "app.database.tableStop";
    public const string DatabaseTableFilter = "app.database.tableFilter";
    public const string DatabaseTableClearFilter = "app.database.tableClearFilter";
    // A Redis key's time to live set or taken away: no key of Rider's.
    public const string DatabaseExpire = "app.database.expire";
    // A connection's AWS profile signed in through IAM Identity Center: no key of Rider's.
    public const string DatabaseSignIn = "app.database.signIn";
    // Its sign-in, or a connection's Entra ID account's, forgotten as Wayfarer kept it: no key of Rider's.
    public const string DatabaseSignOut = "app.database.signOut";
    // A connection marked read-only or production: no key of Rider's.
    public const string DatabaseReadOnly = "app.database.readOnly";
    public const string DatabaseProduction = "app.database.production";
    // A table's or a result's rows written to a file, a file's read into a table, and a grid's chosen cells copied in a
    // format: no key of Rider's for any.
    public const string DatabaseExport = "app.database.export";
    public const string DatabaseImport = "app.database.import";
    // A schema's tables drawn as a diagram, and two schemas compared into a script: no key of Rider's for either.
    public const string DatabaseDiagram = "app.database.diagram";
    public const string DatabaseCompare = "app.database.compare";
    // The diagram shown copied as Mermaid's text, as Aspire's graph is: no key of Rider's.
    public const string DatabaseDiagramMermaid = "app.database.diagramMermaid";
    // The diagram shown read again from its schema, and its boxes laid out as they first were: no key of Rider's.
    public const string DatabaseDiagramReadAgain = "app.database.diagramReadAgain";
    public const string DatabaseDiagramLayOut = "app.database.diagramLayOut";

    // Copies of a grid's cells: no key of their own.
    public const string CopyAsCsv = "app.table.copyAsCsv";
    public const string CopyAsTsv = "app.table.copyAsTsv";
    public const string CopyAsJson = "app.table.copyAsJson";
    public const string CopyAsInserts = "app.table.copyAsInserts";

    // Open a .jfr recording with no program running, and with no folder open. No key of Rider's.
    public const string OpenProfileSnapshot = "app.profiler.openSnapshot";
    public const string GetProfileSnapshot = "app.profiler.snapshot";
    public const string StopProfiling = "app.profiler.stop";
    public const string StopProfiledProgram = "app.profiler.stopProgram";
    public const string DetachProfiler = "app.profiler.detach";

    // Attach the profiler to the program Run or Debug started: no key of Rider's.
    public const string AttachProfiler = "app.profiler.attach";

    // Get Memory Snapshot of the program being profiled: no key of Rider's.
    public const string MemorySnapshot = "app.profiler.memorySnapshot";

    // The Live Visual Tree of an app being debugged: no key of Rider's or Visual Studio's.
    public const string ShowLiveTree = "app.showLiveTree";
    public const string SelectElement = "app.liveTree.selectElement";
    public const string SelectIn3D = "app.liveTree.selectIn3D";

    // A Godot game's loop paused and stepped a frame from the Live Visual Tree, the debugger not breaking in: no key of Rider's.
    public const string PauseGameLoop = "app.godot.pauseLoop";
    public const string NextFrame = "app.godot.nextFrame";

    // The Game window over a Godot game drawn in Passenger, and the keys handed to the game drawn there and taken back
    // (heard by Passenger's helper in the game while it has them): no key of Rider's; the second Passenger's own.
    public const string ShowGame = "app.godot.showGame";
    public const string GameKeys = "app.godot.gameKeys";

    // A debugged Godot game's audio muted from the Debug window, kept with the folder: no key of Rider's.
    public const string MuteGameAudio = "app.godot.muteAudio";

    // Passenger made the script editor of the Godot found, in its editor settings: no key of Rider's.
    public const string GodotScriptEditor = "app.godot.scriptEditor";

    // C# script templates for Godot's Attach Script dialog written in the project's style: no key of Rider's.
    public const string GodotScriptTemplates = "app.godot.scriptTemplates";

    // Godot's editor on the scene at hand, at its node, through Passenger's addon where it runs: no key of Rider's.
    public const string GodotOpenInEditor = "app.godot.openInEditor";

    // Passenger's addon written into a Godot project, so Godot's Play builds and debugs here: no key of Rider's.
    public const string GodotAddon = "app.godot.addon";

    // A Godot project's page over its project.godot: no key of Rider's.
    public const string GodotProject = "app.godot.project";

    // The Godot found's export templates installed from a .tpz the person picks: no key of Rider's.
    public const string InstallGodotTemplates = "app.godot.installTemplates";

    // The open folder trusted, so its code runs: no key of Rider's.
    public const string TrustFolder = "app.trustFolder";

    // The .NET SDK installed into the person's own folder, and put on their shell's PATH: no key of Rider's.
    public const string InstallDotnetSdk = "app.dotnet.install";
    public const string AddDotnetToPath = "app.dotnet.addToPath";

    // What a mobile project needs: the .NET workloads it lacks, and the Android SDK and JDK through the Android workload's installer: no keys of Rider's.
    public const string InstallWorkloads = "app.dotnet.installWorkloads";
    public const string InstallAndroidDependencies = "app.android.install";

    // The edits a mobile project's heads need to build here, made to its project and Info.plist: no key of Rider's.
    public const string MakeMobileEdits = "app.mobile.makeEdits";

    // A Mac Catalyst head's Debug build kept whole of .NET's own assemblies, for Passenger's inspector and update handlers' hook: no key of Rider's.
    public const string KeepAssembliesWhole = "app.mobile.keepAssembliesWhole";

    // The Endpoints window over the folder's .http files, and Test of the request chosen there: no key of Rider's.
    public const string ShowEndpoints = "app.showEndpoints";
    public const string TestEndpoint = "app.endpoints.test";

    // The HTTP Client window's own, on the request under way or the one chosen among those sent.
    public const string HttpCancel = "app.endpoints.cancel";
    public const string HttpSendAgain = "app.endpoints.sendAgain";
    public const string HttpSaveBody = "app.endpoints.saveBody";
    public const string HttpClearSent = "app.endpoints.clearSent";

    /// <summary>Requests for a web project's .http file from its app's OpenAPI document: no key of Rider's.</summary>
    public const string GenerateOpenApiRequests = "app.endpoints.openApiRequests";

    /// <summary>Names a web project's OpenAPI document where its code names none: no key of Rider's.</summary>
    public const string NameOpenApiDocument = "app.endpoints.openApiDocument";

    // The Requests window over the running web app's live requests and their database commands: no key of Rider's.
    public const string ShowRequests = "app.showRequests";

    // The Migrations window over the folder's EF Core contexts, its commands, and the fix of what keeps dotnet ef from
    // working that it shows first: no key of Rider's.
    public const string ShowMigrations = "app.showMigrations";
    public const string MigrationsRefresh = "app.migrations.refresh";
    public const string AddMigration = "app.migrations.add";
    public const string RemoveLastMigration = "app.migrations.removeLast";
    public const string UpdateDatabase = "app.migrations.update";
    public const string UpdateDatabaseTo = "app.migrations.updateTo";
    public const string ScriptMigrations = "app.migrations.script";
    public const string BundleMigrations = "app.migrations.bundle";
    public const string MigrationsFix = "app.migrations.fix";
    public const string MigrationsEnvironment = "app.migrations.environment";

    // The Containers window over the person's container engine and its actions on the row chosen there: no keys of Rider's,
    // whose Services window has none in its Visual Studio keymaps.
    public const string ShowContainers = "app.showContainers";
    public const string ContainersRefresh = "app.containers.refresh";
    public const string ContainerStart = "app.containers.start";
    public const string ContainerStop = "app.containers.stop";
    public const string ContainerRestart = "app.containers.restart";
    public const string ContainerPause = "app.containers.pause";
    public const string ContainerRemove = "app.containers.remove";
    public const string ContainerScale = "app.containers.scale";
    public const string ContainerPull = "app.containers.pull";
    public const string ContainerPrune = "app.containers.prune";
    public const string ContainerInspect = "app.containers.inspect";
    public const string ScoutBaseImages = "app.containers.scoutBaseImages";
    public const string ContainerShell = "app.containers.shell";

    // Compose Up and Down on a compose file, and Docker Desktop started: Wayfarer's own, with no keys.
    public const string ComposeUp = "app.containers.composeUp";
    public const string ComposeDown = "app.containers.composeDown";
    public const string StartDockerDesktop = "app.containers.startDockerDesktop";

    // The Containers window's tabs, its log's Find, and its Telemetry's log trace and span logs, as Aspire's are.
    public const string ContainersLog = "app.containers.log";
    public const string ContainersStats = "app.containers.stats";
    public const string ContainersFiles = "app.containers.files";
    public const string ContainersDetails = "app.containers.details";
    public const string ContainersTelemetry = "app.containers.telemetry";
    public const string ContainersLogFind = "app.containers.logFind";
    public const string ContainersShowTrace = "app.containers.showTrace";
    public const string ContainersShowRelatedLogs = "app.containers.showRelatedLogs";

    // A .NET service of a run of services under way (a container run's, an AppHost's), chosen in the Containers or Aspire
    // window or by its gutter icon, the run left up: debugged from its start, attached to as it runs, let go by the debugger,
    // or profiled. No keys of Rider's. The ids each window had for them before they were one set still name them (Formerly).
    public const string ServiceDebug = "app.service.debug";
    public const string ServiceAttach = "app.service.attach";
    public const string ServiceRun = "app.service.runWithoutDebugger";
    public const string ServiceProfile = "app.service.profile";

    /// <summary>The ids actions had before, by the id each has now: a person's shortcuts kept under one (settings.json's
    /// <c>shortcuts</c>, read as the new id's) and an agent's <c>ide_action</c> naming one reach the action it is now.</summary>
    public static IReadOnlyDictionary<string, string> Formerly { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["app.containers.service.debug"] = ServiceDebug,
        ["app.containers.service.attach"] = ServiceAttach,
        ["app.containers.service.run"] = ServiceRun,
        ["app.containers.service.profile"] = ServiceProfile,
        ["app.aspire.debug"] = ServiceDebug,
        ["app.aspire.attach"] = ServiceAttach,
        ["app.aspire.runWithoutDebugger"] = ServiceRun,
        ["app.aspire.profile"] = ServiceProfile,
        ["app.open"] = OpenFile,
    };

    /// <summary>An action's id now, for one it had before (<see cref="Formerly"/>), else the id itself.</summary>
    public static string Now(string id) => Formerly.GetValueOrDefault(id, id);

    // Avalonia's renderer debug overlays in an app Run, Debug or Profile launched (Avalonia's own names): no key of Rider's.
    public const string OverlayFps = "app.avalonia.overlay.Fps";
    public const string OverlayDirtyRects = "app.avalonia.overlay.DirtyRects";
    public const string OverlayLayoutTimeGraph = "app.avalonia.overlay.LayoutTimeGraph";
    public const string OverlayRenderTimeGraph = "app.avalonia.overlay.RenderTimeGraph";
    public const string Find = "app.find";
    public const string Replace = "app.replace";
    public const string FindNext = "app.findNext";
    public const string FindPrevious = "app.findPrevious";

    // Rider's NextOccurrence and PreviousOccurrence (Next/Previous Usage in Find Results), over the Find window's
    // matches or Problems' list, bound as its keymaps bind them (Structural in Keymap(preset, shortcuts)).
    public const string NextOccurrence = "app.find.nextOccurrence";
    public const string PreviousOccurrence = "app.find.previousOccurrence";

    // Rider's FindWordAtCaret and FindPrevWordAtCaret, the word at the caret looked for again forward and back (Ctrl+F3 and
    // Ctrl+Shift+F3, Cmd on the Mac's Visual Studio keymap); ToggleFindInSelection, the find bar's In Selection (Ctrl+Alt+E
    // outside the Visual Studio keymaps); and IncrementalSearch, the find bar opened empty (Ctrl+I, Cmd+I, in them).
    public const string FindWordAtCaret = "app.findWordAtCaret";
    public const string FindPreviousWordAtCaret = "app.findPreviousWordAtCaret";
    public const string FindInSelection = "app.findInSelection";
    public const string IncrementalSearch = "app.incrementalSearch";
    public const string FocusExplorer = "app.focusExplorer";

    // The file shown chosen in the Explorer: Rider's LocateInSolutionView in its Visual Studio keymaps (its own descriptor's
    // Alt+Shift+L), SelectInProjectView in its VS Code keymaps (Ctrl+K, E; Cmd+K, E on macOS), no key in IntelliJ IDEA's.
    public const string SelectOpenedFile = "app.explorer.selectOpenedFile";

    // IntelliJ's OpenModuleSettings, a module row's Open Module Settings: Project Structure at that module. F4 in IntelliJ
    // IDEA's $default keymap; its Mac Cmd+Down is the editor's Text End here, and Rider's keymaps give it no keys.
    public const string OpenModuleSettings = "app.explorer.openModuleSettings";

    // The Explorer switched between the solution's projects and the folder's files on disk: no key of Rider's.
    public const string SwitchExplorerView = "app.explorer.switchView";

    // The Explorer's own actions, on the row its menu opened on or the one chosen while it has the keys: NewFile, NewDir,
    // Class/Interface, the solution's own, Add Reference, Docker Support and Compose, Aspire Orchestration, NuGet, Manage
    // User Secrets (no keys of Rider's), Edit Project File, Unload and Reload Project, Compare Files (CompareTwoFiles, by
    // Duplicate's keys: KeysIn), Copy Path (CopyPaths), Reveal in Finder (RevealIn) and Open in Terminal. Rename and
    // Delete are Rename's and the editor's Delete, one action wherever they are pressed.
    public const string NewFile = "app.explorer.newFile";
    public const string NewFolder = "app.explorer.newFolder";
    public const string NewType = "app.explorer.newType";

    // A JavaFX view: an FXML file and its controller class, made in a package's main source and resources folders: no
    // keys of Rider's.
    public const string NewFxmlView = "app.explorer.newFxmlView";

    // IntelliJ's Swing UI Designer: New GUI Form (a .form and its bound class, made in a Java source folder), Create
    // Listener on a form's component (Ctrl+O in the designer, IntelliJ's own), and Code › Generate's Form main(): no keys
    // of Rider's.
    public const string NewGuiForm = "app.explorer.newGuiForm";
    public const string CreateFormListener = "app.forms.createListener";
    public const string GenerateFormMain = "app.code.generateFormMain";

    // A folder's .editorconfig, .gitignore and .gitattributes made, or opened where one is: no keys of Rider's.
    public const string NewEditorConfig = "app.explorer.newEditorConfig";
    public const string NewGitIgnore = "app.explorer.newGitIgnore";
    public const string NewGitAttributes = "app.explorer.newGitAttributes";

    // New Item: dotnet new's item templates and Passenger's own, by Rider's New (NewElement) keys where Generate does not take
    // them (Visual Studio's keymaps; VS Code's give them all to Generate).
    public const string NewItem = "app.explorer.newItem";
    public const string NewSolutionFolder = "app.explorer.newSolutionFolder";
    public const string AddExistingProject = "app.explorer.addExistingProject";
    public const string AddExistingItem = "app.explorer.addExistingItem";
    public const string AddReference = "app.explorer.addReference";
    public const string AddDockerSupport = "app.explorer.addDockerSupport";
    public const string AddDockerCompose = "app.explorer.addDockerCompose";
    public const string AddAspireOrchestration = "app.explorer.addAspireOrchestration";
    public const string ManageNuGet = "app.explorer.manageNuGet";
    public const string ManageNuGetForSolution = "app.explorer.manageNuGetForSolution";
    public const string ManageUserSecrets = "app.explorer.manageUserSecrets";
    public const string EditProjectFile = "app.explorer.editProjectFile";
    public const string UnloadProject = "app.explorer.unloadProject";
    public const string ReloadProject = "app.explorer.reloadProject";
    public const string IncludeInProject = "app.explorer.includeInProject";
    public const string ExcludeFromProject = "app.explorer.excludeFromProject";
    public const string CompareFiles = "app.explorer.compareFiles";
    public const string CopyPath = "app.explorer.copyPath";
    public const string RevealInFileManager = "app.explorer.reveal";
    public const string OpenInTerminal = "app.explorer.openInTerminal";

    // An HTML file opened in the person's browser (Rider's WebOpenInAction): its plugin's Alt+F2 for $default, which every
    // keymap takes from it, and Ctrl+Alt+F2 beside it in the Visual Studio keymap for Windows and Linux.
    public const string OpenInBrowser = "app.explorer.openInBrowser";

    public const string Build = "app.build";
    public const string RebuildSolution = "app.build.rebuildSolution";
    public const string CleanSolution = "app.build.cleanSolution";
    public const string BuildSelected = "app.build.selected";
    public const string RebuildSelected = "app.build.rebuildSelected";
    public const string CleanSelected = "app.build.cleanSelected";

    // Publish of the chosen project to a folder through a profile, and again with the profile it last published with: no
    // keys of Rider's.
    public const string Publish = "app.build.publish";
    public const string PublishAgain = "app.build.publishAgain";
    public const string RunProgram = "app.run";
    public const string Debug = "app.debug";

    // Run of a Godot game from the scene open (or the scene a script open runs in): no key of Rider's.
    public const string RunCurrentScene = "app.run.currentScene";

    // One more copy of a Godot game run or debugged beside its copies running now: no key of Rider's.
    public const string RunAnotherCopy = "app.run.anotherCopy";
    public const string DebugAnotherCopy = "app.debug.anotherCopy";

    // Run, Debug or Profile again in a tab of the Terminal window, of a program whose output in the Run or Debug window said
    // it needs a terminal: no keys of Rider's.
    public const string RunInTerminal = "app.run.inTerminal";
    public const string DebugInTerminal = "app.debug.inTerminal";
    public const string ProfileInTerminal = "app.profile.inTerminal";

    // Run, Debug and Profile of the program at hand (a gutter icon's, an Explorer row's, the open file's): Rider's RunClass
    // and DebugClass, Ctrl+Alt+F5 in its Visual Studio keymaps and Ctrl+Shift+D on the Mac, the tests' where its other
    // keymaps give the tests the same keys; Profile Here has none.
    public const string RunHere = "app.run.here";
    public const string DebugHere = "app.debug.here";
    public const string ProfileHere = "app.profile.here";
    public const string Stop = "app.stop";
    public const string StopAll = "app.stopAll";
    // What the status bar says is under way that is no program and no build, ended by the bar's own Stop: no key of its own.
    public const string StopWork = "app.stopWork";
    public const string Rerun = "app.rerun";
    public const string EditConfigurations = "app.editConfigurations";

    public const string NewShellRun = "app.run.newShellCommand";

    public const string EditRunSteps = "app.run.beforeAndAfter";

    // Where the chosen configuration's app runs (a device, an emulator or a simulator), the widget beside the configuration's.
    public const string ChooseRunTarget = "app.chooseRunTarget";

    // Rider's ChooseRunConfiguration and ChooseDebugConfiguration (Choose and Run, or Debug), bound as its keymaps
    // bind them (Choosers in Keymap(preset, shortcuts)): a popup of the folder's configurations runs or debugs the
    // one chosen.
    public const string ChooseRunConfiguration = "app.chooseRunConfiguration";
    public const string ChooseDebugConfiguration = "app.chooseDebugConfiguration";

    // The build configuration and platform every build takes, the widget before the run configuration's: no keys of Rider's.
    public const string ChooseBuildConfiguration = "app.chooseBuildConfiguration";

    // One of the folder's own run configurations saved as a launch profile of its project: no keys of Rider's.
    public const string SaveAsLaunchProfile = "app.saveAsLaunchProfile";
    public const string ShowBuild = "app.showBuild";
    public const string ShowRun = "app.showRun";
    public const string ShowAspire = "app.showAspire";
    public const string AspireRefresh = "app.aspire.refresh";
    public const string AspireDiscover = "app.aspire.discover";
    public const string AspireCommand = "app.aspire.command";
    public const string AspireLogFind = "app.aspire.logFind";
    public const string AspireShowTrace = "app.aspire.showTrace";
    public const string AspireShowRelatedLogs = "app.aspire.showRelatedLogs";
    public const string AspireResources = "app.aspire.resources";
    public const string AspireConsole = "app.aspire.console";
    public const string AspireTelemetry = "app.aspire.telemetry";
    public const string AspireStats = "app.aspire.stats";
    public const string AspireGraph = "app.aspire.graph";
    public const string AspireLogs = "app.aspire.logs";
    public const string AspireTraces = "app.aspire.traces";
    public const string AspireAppHostConsole = "app.aspire.appHostConsole";
    public const string AspireOpenLink = "app.aspire.openLink";
    public const string AspireSource = "app.aspire.source";
    public const string AspireContainer = "app.aspire.container";
    public const string ShowProblems = "app.showProblems";
    public const string ShowFind = "app.showFind";
    public const string ToggleSolutionAnalysis = "app.toggleSolutionAnalysis";

    // Problems' Refresh: rereads files on disk, reloads changed build inputs and asks the language servers for fresh
    // diagnostics. No default key binding.
    public const string RefreshProblems = "app.problems.refresh";

    // The C# language server started again in place of the one running, or of one left stopped for ending too often: no
    // key of Rider's.
    public const string RestartCSharpServer = "app.restartCSharpServer";
    public const string ShowDebug = "app.showDebug";
    public const string HideToolWindow = "app.hideToolWindow";
    public const string CloseToolWindow = "app.closeToolWindow";
    public const string DockToolWindow = "app.dockToolWindow";
    public const string Back = "app.back";
    public const string Forward = "app.forward";

    // Code actions, on the active editor.
    public const string Complete = "app.code.complete";
    public const string QuickFix = "app.code.quickFix";
    public const string Rename = "app.code.rename";
    public const string GoToDeclaration = "app.code.goToDeclaration";
    public const string GoToImplementation = "app.code.goToImplementation";

    // Rider's GotoTypeDeclaration, and GotoSuperMethod and GotoImplementation, which it names Base Symbols and Derived
    // Symbols; its Go to Implementation is ReSharperGotoImplementation.
    public const string GoToTypeDeclaration = "app.code.goToTypeDeclaration";
    public const string BaseSymbols = "app.code.baseSymbols";
    public const string DerivedSymbols = "app.code.derivedSymbols";

    // Moves by the code's structure, as Rider's keymaps bind them (Structural in Keymap(preset, shortcuts)): its
    // MethodUp and MethodDown, GotoNext/PrevElementUnderCaretUsage's cousins here, ReSharperGoto/SelectContainingDeclaration,
    // EditorCodeBlockStart/End and their WithSelection forms, MoveStatementUp/Down, MoveElementLeft/Right, Unwrap and
    // AutoIndentLines; with CollapseSelection and CollapseBlock (its Fold Selection and Fold Block), CopyReference,
    // ShowFilePath and GoToTest.
    public const string MethodUp = "app.editor.methodUp";
    public const string MethodDown = "app.editor.methodDown";
    public const string GoToContainingDeclaration = "app.editor.goToContainingDeclaration";
    public const string SelectContainingDeclaration = "app.editor.selectContainingDeclaration";
    public const string CodeBlockStart = "app.editor.codeBlockStart";
    public const string CodeBlockEnd = "app.editor.codeBlockEnd";
    public const string CodeBlockStartWithSelection = "app.editor.codeBlockStartWithSelection";
    public const string CodeBlockEndWithSelection = "app.editor.codeBlockEndWithSelection";
    public const string ShowFilePath = "app.showFilePath";
    public const string CollapseSelection = "app.editor.collapseSelection";
    public const string CollapseBlock = "app.editor.collapseBlock";
    public const string CopyReference = "app.copyReference";

    // Copy Path with Line, keyless: a file's path and the caret's line or the selection's lines, what stands at the caret
    // aside, in the editor, a diff's side and a merge's result.
    public const string CopyPathWithLine = "app.copyPathWithLine";
    public const string MoveStatementUp = "app.editor.moveStatementUp";
    public const string MoveStatementDown = "app.editor.moveStatementDown";
    public const string MoveElementLeft = "app.editor.moveElementLeft";
    public const string MoveElementRight = "app.editor.moveElementRight";
    public const string Unwrap = "app.editor.unwrap";
    public const string AutoIndentLines = "app.editor.autoIndentLines";
    public const string GoToTest = "app.goToTest";

    public const string FindUsages = "app.code.findUsages";

    // Rider's ShowUsages, its popup at the caret: Shift+Alt+F12 in its Visual Studio keymaps, Shift+F12 in VS Code's, $default's
    // Ctrl+Alt+F7 (Cmd+Alt+F7 on the Mac); none of them gives it a gesture.
    public const string ShowUsages = "app.code.showUsages";
    public const string HighlightUsages = "app.code.highlightUsages";

    // IntelliJ IDEA's NextUsage and PreviousUsage (Ctrl+Alt+Down and Ctrl+Alt+Up, Cmd+Alt+Down and Cmd+Alt+Up on
    // the Mac), through the usages highlighted in the file; other keymaps take the keys where they are free.
    public const string NextUsage = "app.code.nextUsage";
    public const string PreviousUsage = "app.code.previousUsage";
    public const string Reformat = "app.code.reformat";
    public const string CodeCleanup = "app.code.cleanup";

    // Passenger's own, for a GDScript: the style guide's Code order, kept out of Reformat Code; no keymap gives it keys.
    public const string OrderScriptParts = "app.code.orderScriptParts";

    // Reqnroll's Find Unused Step Definitions, which its Visual Studio extension gives no keys either.
    public const string FindUnusedStepDefinitions = "app.code.findUnusedStepDefinitions";

    // The Step Library window over the folder's step definitions, and Insert Step into Feature of the one chosen there: no
    // keys of Rider's.
    public const string ShowStepLibrary = "app.showStepLibrary";
    public const string InsertStep = "app.steps.insert";

    // Rider's ReformatWithPrettierAction (its Visual Studio keymaps give its keys to VcsShowPrevChangeMarker) and
    // Javascript.Linters.EsLint.Fix, which it names Fix ESLint Problems; both in the editor's menu.
    public const string ReformatWithPrettier = "app.code.reformatWithPrettier";
    public const string FixEslintProblems = "app.code.fixEslintProblems";
    public const string RefactorThis = "app.code.refactorThis";
    public const string Generate = "app.code.generate";
    public const string ExtractMethod = "app.code.extractMethod";
    public const string IntroduceVariable = "app.code.introduceVariable";
    // IntelliJ IDEA's Introduce Constant (Ctrl+Alt+C, Cmd+Alt+C on macOS): extracted as a constant through the server.
    public const string IntroduceConstant = "app.code.introduceConstant";
    public const string Inline = "app.code.inline";
    public const string ParameterInfo = "app.code.parameterInfo";

    // Rider's SurroundWith (its Visual Studio keymaps clear its own keys and give theirs to SurroundWithLiveTemplate, which
    // it is here), EditorCompleteStatement, OptimizeImports (named Optimize Imports in C# too; its id says usings, which
    // Find Action reads), SafeDelete, IntroduceField, IntroduceParameter and RiderBackendAction-EncapsulateField.
    public const string SurroundWith = "app.code.surroundWith";
    public const string CompleteStatement = "app.code.completeStatement";
    public const string OptimizeUsings = "app.code.optimizeUsings";
    public const string SafeDelete = "app.code.safeDelete";
    public const string IntroduceField = "app.code.introduceField";
    public const string IntroduceParameter = "app.code.introduceParameter";
    public const string EncapsulateField = "app.code.encapsulateField";

    // Rider's ChangeSignature, ExtractInterface, Move, MembersPullUp and MemberPushDown, the refactorings that ask
    // their options in a dialog.
    public const string ChangeSignature = "app.code.changeSignature";
    public const string ExtractInterface = "app.code.extractInterface";
    public const string Move = "app.code.move";
    public const string PullMembersUp = "app.code.pullMembersUp";
    public const string PushMembersDown = "app.code.pushMembersDown";

    // Rider's XAML refactorings (XamlExtractResource, XamlExtractStyle), which its keymaps give no keys.
    public const string ExtractResource = "app.code.extractResource";
    public const string ExtractStyle = "app.code.extractStyle";
    public const string QuickDocumentation = "app.code.quickDocumentation";

    // Rider's ContextHelp (F1, Cmd+Shift+F1 in Mac OS X 10.5+ and VSCode OSX, none in VSCode) with ExternalJavaDoc's
    // Shift+F1 (and Cmd+F1 in Visual Studio OSX): the caret's symbol's page in its documentation.
    public const string ContextHelp = "app.contextHelp";
    public const string NextError = "app.code.nextError";
    public const string PreviousError = "app.code.previousError";
    public const string FocusEditor = "app.focusEditor";

    // The keys to the window's next and previous region (the toolbar, each tool window shown, the editor, the status bar),
    // which no keymap of Rider's has an action for: Ctrl+Alt+` (Ctrl+Cmd+` on the Mac), Shift for back, in every keymap,
    // with F6 and Shift+F6 in Rider's Visual Studio keymaps (Shift+F6 in its VS Code ones) where those keys are free there.
    public const string NextRegion = "app.nextRegion";
    public const string PreviousRegion = "app.previousRegion";

    // What the thing at hand says, as plain text to read (a card, the terminal's last command, a diff's changes, the last
    // message), which no keymap of Rider's has an action for: Ctrl+Alt+R (Ctrl+Cmd+R on the Mac) in every keymap.
    public const string ReadAsText = "app.readAsText";

    // The debugger's, on the active editor and the session.
    public const string ToggleBreakpoint = "app.debug.toggleBreakpoint";
    public const string ToggleBreakpointEnabled = "app.debug.toggleBreakpointEnabled";
    public const string MuteBreakpoints = "app.debug.muteBreakpoints";
    public const string Resume = "app.debug.resume";
    public const string Pause = "app.debug.pause";
    public const string StepOver = "app.debug.stepOver";
    public const string StepInto = "app.debug.stepInto";
    public const string SmartStepInto = "app.debug.smartStepInto";

    // IntelliJ IDEA's force steps (Force Step Into, Force Step Over), bound in every keymap where their keys are
    // free (SteppingKeys in Keymap(preset, shortcuts)): Alt+Shift+F7 and Alt+Shift+F8.
    public const string ForceStepInto = "app.debug.forceStepInto";
    public const string ForceStepOver = "app.debug.forceStepOver";
    public const string StepOut = "app.debug.stepOut";
    public const string RunToCursor = "app.debug.runToCursor";

    // IntelliJ IDEA's Force Run to Cursor: Ctrl+Alt+F9 (Cmd+Alt+F9 on the Mac), where free.
    public const string ForceRunToCursor = "app.debug.forceRunToCursor";

    // Reset Frame, as IntelliJ names the drop of a frame: no key in IntelliJ IDEA's keymaps or Rider's.
    public const string DropFrame = "app.debug.dropFrame";
    public const string SetNextStatement = "app.debug.setNextStatement";
    public const string ExtendSelection = "app.editor.extendSelection";

    // Rider's PasteMultiple (Paste from History): Ctrl+Shift+V and Ctrl+Shift+Insert in its Visual Studio keymap and
    // $default's (IntelliJ IDEA's), Cmd for Ctrl on the Mac; Ctrl+Shift+Insert alone in its VS Code keymap, none in that
    // keymap's Mac one; Alt+Y in its Emacs keymap.
    public const string PasteFromHistory = "app.editor.pasteFromHistory";
    public const string CallHierarchy = "app.hierarchy.calls";
    public const string TypeHierarchy = "app.hierarchy.types";
    public const string ShrinkSelection = "app.editor.shrinkSelection";
    public const string ShowExecutionPoint = "app.debug.showExecutionPoint";

    // Rider's XDebugger.AttachToProcess and RiderReattach, on its Visual Studio keymaps' Ctrl+Alt+P (Cmd+Alt+P) and
    // Alt+Shift+P, and RiderDetachDebuggerAction, after Stop, which no keymap gives keys.
    public const string AttachToProcess = "app.debug.attachToProcess";
    public const string ReattachToProcess = "app.debug.reattachToProcess";
    public const string Detach = "app.debug.detach";

    // Rider's RiderDebuggerApplyEncChagnes, "Apply Hot Reload Changes", on Alt+F10 in both its Visual Studio keymaps.
    public const string ApplyHotReloadChanges = "app.debug.applyHotReloadChanges";
    public const string Evaluate = "app.debug.evaluate";
    public const string AddToWatches = "app.debug.addToWatches";

    // Rider's QuickEvaluateExpression: $default's Ctrl+Alt+F8 (Cmd+Alt+F8 on the Mac) and Alt-click, which its Visual Studio
    // keymaps take from it; VS Code's give the keys alone, their Alt-click adding a caret.
    public const string QuickEvaluate = "app.debug.quickEvaluate";
    public const string ShowContextMenu = "app.contextMenu";

    // Unit tests, run where the caret or the Unit Tests window's selection is.
    public const string RunTests = "app.tests.run";
    public const string DebugTests = "app.tests.debug";
    public const string RunAllTests = "app.tests.runAll";
    public const string RunTestsUntilFailure = "app.tests.runUntilFailure";
    public const string RunTestsWithCoverage = "app.tests.coverage";
    public const string HideCoverage = "app.coverage.hide";
    public const string ShowCoverage = "app.showCoverage";
    public const string RerunTests = "app.tests.rerun";
    public const string RerunFailedTests = "app.tests.rerunFailed";
    public const string StopTests = "app.tests.stop";
    public const string ShowTests = "app.showTests";
    public const string ShowStructure = "app.showStructure";

    // Editor splits: Rider's, from the tab's menu (no keys in its Visual Studio keymaps).
    public const string SplitRight = "app.editor.splitRight";
    public const string SplitDown = "app.editor.splitDown";
    public const string MoveToOppositeGroup = "app.editor.moveToOppositeGroup";

    // Rider's Open Tab in New Window (EditSourceInNewWindow): Shift+F4 in both of its Visual Studio keymaps, from their parents.
    public const string OpenInNewWindow = "app.editor.openInNewWindow";

    // Rider's Window > Editor Tabs (ReopenClosedTab, PinActiveEditorTab, CloseAllEditorsButActive, CloseAllEditors,
    // CloseAllUnpinnedEditors, CloseAllToTheLeft and -Right, Unsplit, UnsplitAll): no keys in its Visual Studio keymaps
    // or their parents.
    public const string ReopenClosedTab = "app.editor.reopenClosedTab";
    public const string PinTab = "app.editor.pinTab";
    public const string CloseOtherTabs = "app.editor.closeOthers";
    public const string CloseAllTabs = "app.editor.closeAll";
    public const string CloseUnpinned = "app.editor.closeUnpinned";
    public const string CloseTabsLeft = "app.editor.closeLeft";
    public const string CloseTabsRight = "app.editor.closeRight";
    public const string Unsplit = "app.editor.unsplit";
    public const string UnsplitAll = "app.editor.unsplitAll";

    // Rider's View > Active Editor: Soft-Wrap (EditorToggleUseSoftWraps) and Show Whitespaces (EditorToggleShowWhitespaces)
    // on its Visual Studio keymaps' Ctrl+E, W and Ctrl+R, W chords (Cmd on macOS), and Increase, Decrease and Reset Font
    // Size, every editor's (EditorIncreaseFontSizeGlobal and Decrease's, with the VS Code keymaps' EditorIncreaseFontSize).
    public const string SoftWrap = "app.editor.softWrap";
    public const string ShowWhitespaces = "app.editor.showWhitespaces";
    public const string IncreaseFontSize = "app.editor.increaseFontSize";
    public const string DecreaseFontSize = "app.editor.decreaseFontSize";
    public const string ResetFontSize = "app.editor.resetFontSize";

    // The XAML previewer beside the editor, under View: no action of Rider's keymaps.
    public const string XamlPreview = "app.editor.xamlPreview";

    /// <summary>The XAML file's project built for what its preview draws alone: no key of Rider's.</summary>
    public const string BuildForPreview = "app.editor.buildForPreview";

    // A Markdown file's preview beside its editor, under View and on the editor's tab strip: the Visual Studio keymaps and
    // their parents give IntelliJ's Editor and Preview layout (TextEditorWithPreview.Layout.EditorAndPreview) no keys; its
    // VSCode keymaps give it Ctrl+K, V (Cmd+K, V on macOS).
    public const string MarkdownPreview = "app.editor.markdownPreview";

    // An SVG file's picture beside its editor, under View and on the editor's tab strip: an SVG shown takes the Markdown
    // preview's keys for it (KeysIn).
    public const string SvgPreview = "app.editor.svgPreview";

    // An HTML file's page beside its editor, under View and on the editor's tab strip: an HTML file shown takes the Markdown
    // preview's keys for it (KeysIn), as an SVG does.
    public const string HtmlPreview = "app.editor.htmlPreview";

    // A CSV or TSV file's read-only table view toggled against its text view, under View and in Find Action.
    public const string TableView = "app.editor.tableView";

    // Whether the first row of a CSV or TSV table names its columns, under View and in Find Action.
    public const string TableHeaderRow = "app.editor.tableHeaderRow";

    // A previewed file's layouts, Markdown's, an SVG's and an HTML file's alike, on the tab strip's segments: IntelliJ's
    // TextEditorWithPreview.Layout actions. Only the VS Code keymaps give any keys, Preview Only's Ctrl+Shift+V (Cmd+Shift+V
    // on macOS); Editor and Preview's are the Markdown toggle's above, which each other kind's toggle takes for its own files.
    public const string EditorOnly = "app.editor.editorOnly";
    public const string EditorAndPreview = "app.editor.editorAndPreview";
    public const string PreviewOnly = "app.editor.previewOnly";

    // Rider's Close Solution (CloseProject) and Restore Default Layout (RiderRestoreDefaultLayout, in Window > Layout
    // Settings): no keys there either; both Visual Studio keymaps take IntelliJ's Shift+F12 off its layout action.
    public const string CloseSolution = "app.closeSolution";
    public const string RestoreDefaultLayout = "app.window.restoreDefaultLayout";

    // The terminal: a shell per tab in the open folder, and its New Session: no key of Rider's outside its terminal.
    public const string ShowTerminal = "app.showTerminal";
    public const string NewTerminalSession = "app.terminal.newSession";
    public const string RenameTerminalTab = "app.terminal.renameTab";

    // The tool windows' frame, and a tree's Expand All and Collapse All in its header: no keys of Rider's there.
    public const string MaximizeToolWindow = "app.window.maximize";
    public const string HideAllToolWindows = "app.window.hideAll";

    // Rider's HideSideWindows, the left and right tool windows hidden and brought back: Ctrl+B (Cmd+B on the Mac) in its VS
    // Code keymaps alone. Its JumpToLastWindow, the tool window that last had the keys given them again: Ctrl+Alt+Backspace
    // and Alt+Shift+F6 in its Visual Studio keymap, Alt+Shift+F6 in its macOS one, F12 in IntelliJ IDEA's, none in VS
    // Code's. Its CloseActiveTab, the open tab of the tool window with the keys closed: Ctrl+Shift+F4 in every keymap but VS
    // Code's macOS one.
    public const string HideSideWindows = "app.window.hideSides";
    public const string LastToolWindow = "app.window.last";
    public const string CloseToolTab = "app.window.closeTab";

    // Rider's ZoomInIdeAction, ZoomOutIdeAction and ResetIdeScaleAction, the whole window's scale stepped through Settings'
    // Display scale: Alt+Shift+=, - and 0 in IntelliJ IDEA's and VS Code's keymaps, Ctrl+Alt on the Mac; its Visual
    // Studio keymap gives Reset alone its keys, as Alt+Shift+= and - are Extend and Shrink Selection's there. Its
    // ToggleFullScreen: Alt+Shift+Enter in its Visual Studio keymaps, Ctrl+Cmd+F in its other Mac ones.
    public const string ZoomIn = "app.window.zoomIn";
    public const string ZoomOut = "app.window.zoomOut";
    public const string ResetZoom = "app.window.resetZoom";
    public const string FullScreen = "app.window.fullScreen";

    // Rider's NextSplitter and PrevSplitter, the keys to the next and previous split of the window's editors: Alt+Tab and
    // Alt+Shift+Tab in its Mac keymaps, Ctrl+K and Ctrl+Right or Left in its VS Code keymap, none in its other ones.
    public const string NextSplit = "app.editor.nextSplit";
    public const string PreviousSplit = "app.editor.previousSplit";
    public const string ExpandAll = "app.window.expandAll";
    public const string CollapseAll = "app.window.collapseAll";

    // The Refresh of the windows that read what they show again on asking: no keys of Rider's.
    public const string EndpointsRefresh = "app.endpoints.refresh";
    public const string GitLogRefresh = "app.vcs.refreshLog";

    // The Git log's own: the commit at the other end of a line its graph cuts short. No keys of Rider's.
    public const string GitLogOtherEnd = "app.vcs.logOtherEnd";
    public const string StashesRefresh = "app.vcs.refreshStashes";

    // Commit Signing…, the Commit window's and the Git menu's: no keys of Rider's.
    public const string CommitSigning = "app.vcs.commitSigning";
    public const string CommitRefresh = "app.vcs.refreshChanges";

    // Rider's ChangesView.GroupBy.Directory, Group By › Directory over the Commit window's and the Git window's changed files.
    public const string GroupByDirectory = "app.vcs.groupByDirectory";

    // The Commit window's message history, Rider's Vcs.ShowMessageHistory: no keys in Wayfarer's keymaps (Rider's Ctrl+M is
    // the commit message's own there), its button in the Commit window's bar.
    public const string CommitMessageHistory = "app.vcs.commitMessageHistory";
    public const string NuGetRefresh = "app.nuget.refresh";
    public const string NuGetUpdateAll = "app.nuget.updateAll";
    public const string LiveTreeRefresh = "app.liveTree.refresh";

    // The breakpoints' windows, the window's to show.
    public const string ToggleTemporaryBreakpoint = "app.debug.toggleTemporaryBreakpoint";
    public const string ToggleMethodBreakpoint = "app.debug.toggleMethodBreakpoint";
    public const string RemoveAllBreakpoints = "app.debug.removeAllBreakpoints";
    public const string BreakpointsExport = "app.breakpoints.export";
    public const string BreakpointsImport = "app.breakpoints.import";
    public const string EditBreakpoint = "app.breakpoints.edit";
    public const string ViewBreakpoints = "app.breakpoints.view";

    // Version control: Git over the open folder's working tree.
    public const string ShowCommit = "app.vcs.showCommit";
    public const string Commit = "app.vcs.commit";
    public const string Push = "app.vcs.push";

    // Rider's Git.Commit.And.Push.Executor (Commit and Push), Vcs.QuickListPopupAction (VCS Operations, the Git
    // menu's actions in a quick popup) and Git.CreateNewBranch (New Branch…), bound as its keymaps bind them
    // (Choosers in Keymap(preset, shortcuts)).
    public const string CommitAndPush = "app.vcs.commitAndPush";
    public const string VcsOperations = "app.vcs.operations";
    public const string NewBranch = "app.vcs.newBranch";
    public const string Branches = "app.vcs.branches";
    public const string DeleteGoneBranches = "app.vcs.deleteGoneBranches";
    public const string NextChange = "app.vcs.nextChange";
    public const string PreviousChange = "app.vcs.previousChange";
    public const string RollbackLines = "app.vcs.rollbackLines";
    // Rider's Git.Stage.Add, which takes ChangesView.AddUnversioned's keys ($default's Ctrl+Alt+A); Unstage takes them
    // where what they act on is staged whole, as the change's own button turns.
    public const string Stage = "app.vcs.stage";
    public const string Unstage = "app.vcs.unstage";
    public const string ShowDiff = "app.vcs.showDiff";

    // Rider's Diff.ShowSettingsPopup, a diff's Settings: $default's Ctrl+Shift+D, none in its VS Code keymaps.
    public const string DiffSettings = "app.vcs.diffSettings";

    // Rider's EditSource in a diff, Jump to Source: F4 there, as in every list, no key of the keymap's (which would take F4
    // from the lists).
    public const string DiffJumpToSource = "app.vcs.diffJumpToSource";
    public const string ShowGit = "app.vcs.showGit";
    public const string Annotate = "app.vcs.annotate";
    public const string UpdateProject = "app.vcs.update";
    public const string Fetch = "app.vcs.fetch";
    public const string UpdateSubmodules = "app.vcs.updateSubmodules";
    public const string Stash = "app.vcs.stash";
    public const string Unstash = "app.vcs.unstash";
    public const string CloneRepository = "app.vcs.clone";

    // IntelliJ's Vcs.Push's Push to… (another remote than the one tracked) and Git.Configure.Remotes, Manage Remotes…: no
    // keys in any keymap.
    public const string PushTo = "app.vcs.pushTo";
    public const string ManageRemotes = "app.vcs.manageRemotes";

    // IntelliJ's Git.CreateNewTag, New Tag…, Git.Rebase.Interactive, Interactively Rebase from Here…, and
    // Git.CreateNewWorkingTree, New Worktree…: no keys in any keymap.
    public const string NewTag = "app.vcs.newTag";
    public const string InteractiveRebase = "app.vcs.interactiveRebase";
    public const string NewWorktree = "app.vcs.newWorktree";

    // Rider's Git.WorkingTrees.Open, Open Worktree…: no keys in any of its keymaps.
    public const string Worktrees = "app.vcs.worktrees";

    // Rider's Git.Get.From.Branch, Get from Branch or Tag…: no keys in any of its keymaps.
    public const string GetFromBranch = "app.vcs.getFromBranch";

    // Rider's Git.Init, Create Git Repository: no keys in its Visual Studio keymaps or their parents.
    public const string CreateRepository = "app.vcs.createRepository";

    // Rider's Git.ResolveConflicts, Git.Rebase.Continue, Git.Rebase.Abort, Git.Merge.Abort, Git.CherryPick.Abort and
    // Git.Revert.Abort: no keys in its Visual Studio keymaps or their parents.
    public const string ResolveConflicts = "app.vcs.resolveConflicts";

    // A conflict solved earlier in the merge opened again: no action of Rider's.
    public const string ReopenConflict = "app.vcs.reopenConflict";
    public const string ContinueRebase = "app.vcs.continueRebase";

    /// <summary>Skip Commit: the commit a rebase stopped at for its conflicts left out, the rest replayed.</summary>
    public const string SkipRebase = "app.vcs.skipRebase";
    public const string AbortRebase = "app.vcs.abortRebase";
    public const string AbortMerge = "app.vcs.abortMerge";
    public const string AbortCherryPick = "app.vcs.abortCherryPick";
    public const string AbortRevert = "app.vcs.abortRevert";

    // Rider's Passenger.Vcs.ShowTabbedFileHistory, Passenger.Vcs.ShowHistoryForBlock, Git.CompareWithBranch and Compare.Selected: no keys in
    // its Visual Studio keymaps or their parents.
    public const string ShowHistory = "app.vcs.showHistory";
    public const string ShowHistoryForSelection = "app.vcs.showHistoryForSelection";
    public const string CompareWithBranch = "app.vcs.compareWithBranch";
    public const string CompareWithRevision = "app.vcs.compareWithRevision";

    // A file or folder added to the repository's .gitignore, and the ignore file's line deciding whether git ignores one:
    // no keys of Rider's.
    public const string AddToGitIgnore = "app.vcs.addToGitIgnore";
    public const string GoToIgnoringLine = "app.vcs.goToIgnoringLine";

    // Rider's Local History (LocalHistory.ShowHistory, LocalHistory.ShowProjectHistory, RecentChanges and
    // LocalHistory.PutLabel): its Visual Studio keymaps give none of them keys, and take Recent Changes' Alt+Shift+C off.
    public const string ShowLocalHistory = "app.localHistory.show";
    public const string ShowProjectHistory = "app.localHistory.showProject";
    public const string RecentChanges = "app.localHistory.recentChanges";
    public const string PutLabel = "app.localHistory.putLabel";

    /// <summary>The keymap the person chose (<see cref="KeymapPreset"/>), the platform's.</summary>
    public static KeymapPreset Preset { get; private set; }

    /// <summary>The person's own shortcuts over the chosen keymap's, by action (an empty list unbinds it), as Settings
    /// keeps them for that keymap. The process's: every window has the one keymap, which the settings' store puts in
    /// force (<see cref="Settings.SettingsStore"/>).</summary>
    public static IReadOnlyDictionary<string, string[]> UserShortcuts { get; private set; } = new Dictionary<string, string[]>();

    private static Keymap? inForce;

    /// <summary>Puts a keymap and the person's shortcuts over it in force.</summary>
    public static void Choose(KeymapPreset preset, IReadOnlyDictionary<string, string[]> shortcuts)
    {
        Preset = preset;
        UserShortcuts = shortcuts;
        inForce = null;
    }

    /// <summary>The keymap in force: the chosen keymap with the person's shortcuts over it, made once until those
    /// change, since every tip and menu reads it; a caller reads it and never binds into it.</summary>
    public static Keymap Keymap() => inForce ??= Keymap(Preset, UserShortcuts);

    /// <summary>The action whose keys a place takes for one of its own, where Rider's keymaps give a key two actions by
    /// place and the keymap gives it to the other: Show Diff and Compare Files take Duplicate's (none in VS Code's), the
    /// evaluate box's Add to Watches Complete Statement's (Start New Line Before's in VS Code's), a tool window Escape for
    /// Focus Editor; outside Visual Studio's, New Item Generate's and Edit Breakpoint View Breakpoints', and IntelliJ IDEA's
    /// Rerun on the Mac Replace's Cmd+R. The action's own once the person gives it some.</summary>
    public static string KeysIn(string id) => UserShortcuts.ContainsKey(id) ? id : id switch
    {
        ShowDiff or CompareFiles when Preset is not (KeymapPreset.VSCode or KeymapPreset.Emacs) => Passenger.Editor.EditorActions.Duplicate,
        SvgPreview or HtmlPreview => MarkdownPreview,
        AddToWatches => Preset == KeymapPreset.VSCode ? Passenger.Editor.EditorActions.StartNewLineBefore : CompleteStatement,
        FocusEditor => Passenger.Editor.EditorActions.Escape,
        NewItem when Preset != KeymapPreset.VisualStudio => Generate,
        EditBreakpoint when Preset != KeymapPreset.VisualStudio => ViewBreakpoints,
        Rerun when Preset == KeymapPreset.IntelliJ && OperatingSystem.IsMacOS() => Replace,
        DatabaseRun when Preset == KeymapPreset.VisualStudio => Passenger.Editor.EditorActions.StartNewLineBefore,
        DatabaseRun when Preset == KeymapPreset.VSCode => Passenger.Editor.EditorActions.StartNewLine,
        DatabaseRun when Preset == KeymapPreset.IntelliJ => Passenger.Editor.EditorActions.SplitLine,
        DatabaseSubmit => KeysIn(DatabaseRun),
        DatabaseAddRow => Generate,
        DatabaseDeleteRows => Passenger.Editor.EditorActions.DeleteLine,
        DatabaseRunStop => Stop,
        _ => id,
    };

    /// <summary>Whether a key pressed is one a place takes for an action (<see cref="KeysIn"/>), in the keymap in force.</summary>
    public static bool Presses(string id, Avalonia.Input.KeyEventArgs e) =>
        Keymap().ShortcutsFor(KeysIn(id)).Any(s => s.Second is null && s.First == Keystroke.From(e));

    /// <summary>The Visual Studio keymap with these shortcuts over it.</summary>
    public static Keymap Keymap(IReadOnlyDictionary<string, string[]> overrides) => Keymap(KeymapPreset.VisualStudio, overrides);

    /// <summary>The keymap settings choose, with their shortcuts for it over it.</summary>
    public static Keymap Keymap(Settings.AppSettings settings) => Keymap(settings.Keymap, settings.OwnShortcuts());

    /// <summary>A keymap with these shortcuts over the platform's, each action's keys and mouse shortcuts exactly those its
    /// list names; one that does not read is passed over.</summary>
    public static Keymap Keymap(KeymapPreset preset, IReadOnlyDictionary<string, string[]> overrides)
    {
        // A chord no keymap here takes and a game is unlikely to want, as the game hears it while it has the keys.
        Keymap keymap = Base(preset).Bind(GameKeys, "control F11")
            .Bind(RunAnything, "control , control")
            .Bind(NextRegion, OperatingSystem.IsMacOS() ? "control meta BACK_QUOTE" : "control alt BACK_QUOTE")
            .Bind(PreviousRegion, OperatingSystem.IsMacOS() ? "control meta shift BACK_QUOTE" : "control alt shift BACK_QUOTE")
            .Bind(ReadAsText, OperatingSystem.IsMacOS() ? "control meta R" : "control alt R");
        // Rider's Visual Studio keymaps give Next and Previous Region F6 and Shift+F6, their VS Code keymaps
        // Shift+F6 (F6 is Pause there); every other keymap keeps the keys above, IntelliJ IDEA's Move and Rename
        // holding F6 and Shift+F6 there. Given only where the preset has not given the key another action, so a
        // person's own shortcut over them (applied below) still stands.
        void BindRegion(string action, string key)
        {
            if (keymap.ActionFor(Shortcut.Parse(key)) is null)
            {
                keymap.Bind(action, key);
            }
        }
        if (preset == KeymapPreset.VisualStudio)
        {
            BindRegion(NextRegion, "F6");
            BindRegion(PreviousRegion, "shift F6");
        }
        else if (preset == KeymapPreset.VSCode)
        {
            BindRegion(PreviousRegion, "shift F6");
        }
        string command = OperatingSystem.IsMacOS() ? "meta" : "control";
        keymap.Bind(ToggleTemporaryBreakpoint, command + " alt shift F8")
            .Bind(ToggleMethodBreakpoint, command + " alt shift M")
            .Bind(RemoveAllBreakpoints, command + " shift F9")
            .Bind(BreakpointsImport, command + " alt shift F6")
            .Bind(BreakpointsExport, command + " alt shift F7");
        if (keymap.ShortcutsFor(MuteBreakpoints).Count == 0) keymap.Bind(MuteBreakpoints, command + " alt shift F10");
        if (keymap.ShortcutsFor(ToggleBreakpointEnabled).Count == 0) keymap.Bind(ToggleBreakpointEnabled, command + " alt shift B");
        keymap = Structural(keymap, preset, OperatingSystem.IsMacOS());
        keymap = Choosers(keymap, preset, OperatingSystem.IsMacOS());
        SteppingKeys(keymap, OperatingSystem.IsMacOS());
        if (preset != KeymapPreset.Emacs)
        {
            // The Switcher's keys are the same in every keymap of Rider's but Emacs's, whose own list gives it Ctrl+X, B.
            keymap.Bind(Switcher, "control TAB").Bind(SwitcherBackward, "control shift TAB");
        }
        for (int digit = 0; digit < NumberedBookmarks.Count; digit++)
        {
            keymap.Bind(NumberedBookmarks[digit].GoTo, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"control {digit}"));
            // Rider's VS Code keymaps give Toggle Bookmark 5 no keys, its Emacs keymap Toggle Bookmark 2.
            if (!(preset == KeymapPreset.VSCode && digit == 5) && !(preset == KeymapPreset.Emacs && digit == 2))
            {
                keymap.Bind(NumberedBookmarks[digit].Toggle, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"control shift {digit}"));
            }
        }
        bool onMac = OperatingSystem.IsMacOS();
        if (preset == KeymapPreset.Emacs)
        {
            keymap.Own(PasteFromHistory, "alt Y");
        }
        else if (preset == KeymapPreset.VSCode)
        {
            keymap.Own(PasteFromHistory, onMac ? [] : ["control shift INSERT"]);
        }
        else
        {
            keymap.Own(PasteFromHistory, onMac ? ["meta shift V", "meta shift INSERT"] : ["control shift V", "control shift INSERT"]);
        }
        foreach ((string action, string[] shortcuts) in overrides)
        {
            List<Shortcut> keys = [];
            List<MouseShortcut> gestures = [];
            foreach (string text in shortcuts)
            {
                try
                {
                    if (MouseShortcut.IsMouse(text))
                    {
                        gestures.Add(MouseShortcut.Parse(text));
                    }
                    else
                    {
                        keys.Add(Shortcut.Parse(text));
                    }
                }
                catch (FormatException)
                {
                }
            }
            keymap.Set(Now(action), keys, gestures);
        }
        return keymap;
    }

    /// <summary>The structural moves' keys over a preset's own, as Rider's keymaps bind them: Move Statement and
    /// Element, Method Up and Down, the containing declaration, code block start and end (with selection), Unwrap,
    /// Auto-Indent Lines, Collapse Selection and Block, Copy Reference, Show File Path, Go to Test, and Next and
    /// Previous Occurrence. Bound after the preset's own, each key only where the preset has not given it another
    /// action (the editor's Clone Caret Below keeps Ctrl+Alt+Down in $default, where Rider's own list clears it
    /// for Next Occurrence in its Visual Studio keymap alone).</summary>
    private static Keymap Structural(Keymap keymap, KeymapPreset preset, bool mac)
    {
        void Bind(string action, params string[] keys)
        {
            string[] free = [.. keys.Where(Free)];
            if (free.Length > 0)
            {
                keymap.Bind(action, free);
            }

            bool Free(string key) =>
                (MouseShortcut.IsMouse(key) ? keymap.ActionFor(MouseShortcut.Parse(key)) : keymap.ActionFor(Shortcut.Parse(key))) is null;
        }

        if (preset == KeymapPreset.Emacs)
        {
            Bind(MethodUp, "alt UP", "control alt A");
            Bind(MethodDown, "alt DOWN", "control alt E");
            Bind(CodeBlockStart, "control OPEN_BRACKET", "control alt OPEN_BRACKET");
            Bind(CodeBlockEnd, "control CLOSE_BRACKET", "control alt CLOSE_BRACKET");
            Bind(AutoIndentLines, "control alt I", "control alt Q");
            Bind(NextUsage, "control alt DOWN");
            Bind(PreviousUsage, "control alt UP");
            return keymap;
        }
        Bind(AutoIndentLines, "control alt I");
        Bind(CopyReference, mac ? "meta alt shift C" : "control alt shift C");
        Bind(NextOccurrence, mac ? "meta alt DOWN" : "control alt DOWN");
        Bind(PreviousOccurrence, mac ? "meta alt UP" : "control alt UP");
        // Next and Previous Usage take the same keys where Next Occurrence did not, as in IntelliJ IDEA's list.
        Bind(NextUsage, mac ? "meta alt DOWN" : "control alt DOWN");
        Bind(PreviousUsage, mac ? "meta alt UP" : "control alt UP");
        Bind(MoveElementLeft, mac ? "meta alt shift LEFT" : "control alt shift LEFT");
        Bind(MoveElementRight, mac ? "meta alt shift RIGHT" : "control alt shift RIGHT");
        Bind(Unwrap, mac ? "meta shift DELETE" : "control shift DELETE");
        if (preset == KeymapPreset.IntelliJ)
        {
            Bind(MoveStatementUp, mac ? "meta shift UP" : "control shift UP");
            Bind(MoveStatementDown, mac ? "meta shift DOWN" : "control shift DOWN");
            Bind(ShowFilePath, mac ? "meta alt F12" : "control alt F12");
            Bind(GoToTest, mac ? "meta shift T" : "control shift T");
            if (mac)
            {
                Bind(MethodUp, "control shift UP");
                Bind(MethodDown, "control shift DOWN");
                Bind(GoToContainingDeclaration, "control OPEN_BRACKET");
                Bind(SelectContainingDeclaration, "control shift OPEN_BRACKET");
                Bind(CodeBlockStart, "meta alt OPEN_BRACKET");
                Bind(CodeBlockEnd, "meta alt CLOSE_BRACKET");
                Bind(CodeBlockStartWithSelection, "meta alt shift OPEN_BRACKET");
                Bind(CodeBlockEndWithSelection, "meta alt shift CLOSE_BRACKET");
                Bind(CollapseSelection, "meta PERIOD");
                Bind(CollapseBlock, "meta shift PERIOD");
            }
            else
            {
                Bind(MethodUp, "alt UP");
                Bind(MethodDown, "alt DOWN");
                Bind(GoToContainingDeclaration, "alt shift OPEN_BRACKET");
                Bind(SelectContainingDeclaration, "control alt shift OPEN_BRACKET");
                Bind(CodeBlockStart, "control OPEN_BRACKET");
                Bind(CodeBlockEnd, "control CLOSE_BRACKET");
                Bind(CodeBlockStartWithSelection, "control shift OPEN_BRACKET");
                Bind(CodeBlockEndWithSelection, "control shift CLOSE_BRACKET");
                Bind(CollapseSelection, "control PERIOD");
                Bind(CollapseBlock, "control shift PERIOD");
            }
        }
        else if (preset == KeymapPreset.VSCode)
        {
            Bind(ShowFilePath, mac ? "meta alt F12" : "control alt F12");
            if (mac)
            {
                Bind(MethodUp, "control shift UP");
                Bind(MethodDown, "control shift DOWN");
                Bind(GoToContainingDeclaration, "control OPEN_BRACKET");
                Bind(SelectContainingDeclaration, "control shift OPEN_BRACKET");
                Bind(CodeBlockEnd, "control CLOSE_BRACKET");
                Bind(CodeBlockStartWithSelection, "meta alt shift OPEN_BRACKET");
                Bind(CodeBlockEndWithSelection, "meta alt shift CLOSE_BRACKET");
                Bind(CollapseBlock, "meta K , meta L");
            }
            else
            {
                Bind(GoToContainingDeclaration, "alt shift OPEN_BRACKET");
                Bind(SelectContainingDeclaration, "control alt shift OPEN_BRACKET");
                Bind(CodeBlockStart, "control OPEN_BRACKET");
                Bind(CodeBlockEnd, "control CLOSE_BRACKET");
                Bind(CollapseBlock, "control K , control L");
            }
        }
        else if (!mac)
        {
            // Visual Studio's, Windows and Linux.
            Bind(MoveStatementUp, "control alt shift UP");
            Bind(MoveStatementDown, "control alt shift DOWN");
            Bind(GoToContainingDeclaration, "control OPEN_BRACKET");
            Bind(SelectContainingDeclaration, "control shift OPEN_BRACKET");
            Bind(CodeBlockStart, "alt shift OPEN_BRACKET");
            Bind(CodeBlockEnd, "alt shift CLOSE_BRACKET");
            Bind(CodeBlockStartWithSelection, "control alt shift OPEN_BRACKET");
            Bind(CodeBlockEndWithSelection, "control alt shift CLOSE_BRACKET");
            Bind(CollapseSelection, "control M , H", "control M , control H");
            Bind(CollapseBlock, "control shift PERIOD");
            Bind(NextOccurrence, "F8");
            Bind(PreviousOccurrence, "shift F8");
            Bind(GoToTest, "control U , G", "control U , control G");
        }
        else
        {
            // Visual Studio's, macOS.
            Bind(MoveStatementUp, "meta shift UP");
            Bind(MoveStatementDown, "meta shift DOWN");
            Bind(GoToContainingDeclaration, "meta OPEN_BRACKET");
            Bind(SelectContainingDeclaration, "meta alt OPEN_BRACKET");
            Bind(CodeBlockStart, "alt shift OPEN_BRACKET");
            Bind(CodeBlockEnd, "meta alt CLOSE_BRACKET");
            Bind(CodeBlockStartWithSelection, "meta alt shift OPEN_BRACKET");
            Bind(CodeBlockEndWithSelection, "meta alt shift CLOSE_BRACKET");
            Bind(CollapseSelection, "meta PERIOD");
            Bind(CollapseBlock, "meta shift PERIOD");
            Bind(GoToTest, "meta U , G", "meta U , meta G");
        }
        return keymap;
    }

    /// <summary>Choose Run and Debug Configuration's keys, Commit and Push's, VCS Operations' and New Branch's,
    /// as Rider's keymaps bind them, over a preset's own, each key only where the preset has not given it
    /// another action.</summary>
    private static Keymap Choosers(Keymap keymap, KeymapPreset preset, bool mac)
    {
        void Bind(string action, params string[] keys)
        {
            string[] free = [.. keys.Where(key =>
                (MouseShortcut.IsMouse(key) ? keymap.ActionFor(MouseShortcut.Parse(key)) : keymap.ActionFor(Shortcut.Parse(key))) is null)];
            if (free.Length > 0)
            {
                keymap.Bind(action, free);
            }
        }

        if (preset == KeymapPreset.Emacs)
        {
            return keymap;
        }
        if (preset == KeymapPreset.IntelliJ)
        {
            Bind(ChooseRunConfiguration, mac ? "control alt R" : "alt shift F10");
            Bind(ChooseDebugConfiguration, mac ? "control alt D" : "alt shift F9");
            Bind(CommitAndPush, mac ? "meta alt K" : "control alt K");
            Bind(VcsOperations, mac ? "control V" : "alt BACK_QUOTE");
        }
        else if (preset == KeymapPreset.VSCode)
        {
            Bind(ChooseRunConfiguration, mac ? "meta SEMICOLON , A" : "control SEMICOLON , A");
            Bind(ChooseDebugConfiguration, mac ? "control alt D" : "alt shift F9");
            Bind(CommitAndPush, mac ? "meta alt K" : "control alt K");
            Bind(VcsOperations, mac ? "control V" : "alt BACK_QUOTE");
        }
        else if (!mac)
        {
            Bind(ChooseRunConfiguration, "control alt shift R");
            Bind(ChooseDebugConfiguration, "alt shift F9");
            Bind(NewBranch, "control alt N");
            Bind(CommitAndPush, "control alt shift K");
            Bind(VcsOperations, "control alt Q");
        }
        else
        {
            Bind(ChooseRunConfiguration, "meta alt shift R");
            Bind(ChooseDebugConfiguration, "control alt D");
            Bind(NewBranch, "meta alt N");
            Bind(CommitAndPush, "meta alt K");
            Bind(VcsOperations, "control V");
        }
        return keymap;
    }

    /// <summary>Force Step Into, Force Step Over and Force Run to Cursor's keys: IntelliJ IDEA's (Alt+Shift+F7,
    /// Alt+Shift+F8, Ctrl+Alt+F9, Cmd+Alt+F9 on the Mac) in every keymap where the preset has not given the key
    /// another action (VS Code's Previous Error keeps Alt+Shift+F8 there, leaving Force Step Over unbound in it).
    /// IntelliJ IDEA's own list binds them already (<see cref="IntelliJ"/>), where this finds them taken by
    /// themselves.</summary>
    private static void SteppingKeys(Keymap keymap, bool mac)
    {
        void BindFree(string action, string key)
        {
            if (keymap.ActionFor(Shortcut.Parse(key)) is null)
            {
                keymap.Bind(action, key);
            }
        }

        BindFree(ForceStepInto, "alt shift F7");
        BindFree(ForceStepOver, "alt shift F8");
        BindFree(ForceRunToCursor, mac ? "meta alt F9" : "control alt F9");
    }

    private static Keymap Base(KeymapPreset preset)
    {
        if (preset == KeymapPreset.VSCode)
        {
            return VSCode(DefaultKeymaps.For(preset));
        }
        if (preset == KeymapPreset.IntelliJ)
        {
            return IntelliJ(DefaultKeymaps.For(preset), OperatingSystem.IsMacOS());
        }
        if (preset == KeymapPreset.Emacs)
        {
            // $default's whole, the editor's and the IDE's, then Emacs's own lists over both.
            return Emacs(DefaultKeymaps.Emacs(IntelliJ(DefaultKeymaps.IntelliJ(DefaultKeymaps.NameOf(preset)), mac: false)));
        }
        Keymap keymap = DefaultKeymaps.ForPlatform();
        if (OperatingSystem.IsMacOS())
        {
            return keymap
                .Bind(OpenFolder, "control shift O")
                .Bind(OpenFile, "meta O")
                .Bind(NewProject, "meta shift N")
                .Bind(ProjectStructure, "meta SEMICOLON")
                .Bind(NewItem, "meta N", "alt INSERT")
                .Bind(Save, "meta S")
                .Bind(SaveAll, "meta shift S")
                .Bind(CloseTab, "meta W", "meta F4")
                .Bind(NextTab, "meta shift CLOSE_BRACKET", "control RIGHT")
                .Bind(PreviousTab, "meta shift OPEN_BRACKET", "control LEFT")
                .Bind(GoToFile, "meta shift T")
                .Bind(GoToLine, "meta G")
                .Bind(GoToSymbol, "meta shift alt T")
                .Bind(GoToEverything, "shift , shift", "meta T")
                .Bind(FindAction, "meta shift A")
                .Bind(FindInFiles, "meta shift F")
                .Bind(RecentFiles, "control COMMA")
                .Bind(RecentChangedFiles, "meta shift COMMA")
                .Bind(LastEditLocation, "shift meta BACK_SPACE")
                .Bind(ToggleBookmark, "meta K , K", "meta K , meta K")
                .Bind(NextBookmark, "meta K , N", "meta K , meta N")
                .Bind(PreviousBookmark, "meta K , P", "meta K , meta P")
                .Bind(ShowBookmarks, "meta K , W", "meta K , meta W", "control BACK_QUOTE", "meta 2")
                .Bind(ReplaceInFiles, "meta shift H")
                .Bind(ShowSettings, "meta COMMA")
                .Bind(ShowNuGet, "meta 7", "meta shift 7")
                .Bind(FileStructure, "alt BACK_SLASH")
                .Bind(JumpToNavigationBar, "meta F2")
                .Bind(GoToRelated, "meta shift F7")
                .Bind(Find, "meta F")
                .Bind(Replace, "control H")
                .Bind(FindNext, "F3", "meta alt PAGE_DOWN")
                .Bind(FindPrevious, "shift F3", "meta alt PAGE_UP")
                .Bind(FindWordAtCaret, "meta F3")
                .Bind(FindPreviousWordAtCaret, "meta shift F3")
                .Bind(IncrementalSearch, "meta I")
                .Bind(FocusExplorer, "meta 1", "meta alt L")
                .Bind(SelectOpenedFile, "alt shift L")
                // CopyPaths: $default's Ctrl+Shift+C as Mac OS X 10.5+ takes it; RevealIn has none.
                .Bind(CopyPath, "meta shift C")
                .Bind(OpenInBrowser, "alt F2")
                .Bind(Build, "meta shift B")
                .Bind(RunProgram, "control F5")
                .Bind(Debug, "alt F5")
                .Bind(Stop, "shift F5")
                .Bind(Rerun, "alt shift F5")
                .Bind(RunHere, "control alt F5")
                .Bind(DebugHere, "control shift D")
                .Bind(ShowBuild, "meta 0")
                .Bind(ShowRun, "meta 4")
                .Bind(ShowFind, "meta 3", "meta alt F12")
                .Bind(ShowDebug, "meta 5")
                .Bind(ShowProblems, "meta 6")
                .Bind(ToggleBreakpoint, "F9")
                .Bind(ToggleBreakpointEnabled, "meta F9")
                .Bind(Resume, "F5")
                .Bind(Pause, "meta PAUSE", "shift meta P")
                .Bind(StepOver, "F10")
                .Bind(StepInto, "F11", "meta F11")
                .Bind(SmartStepInto, "shift F7")
                .Bind(StepOut, "shift F11")
                .Bind(RunToCursor, "meta F10")
                .Bind(SetNextStatement, "meta shift F10")
                .Bind(ApplyHotReloadChanges, "alt F10")
                .Bind(ExtendSelection, "meta alt RIGHT")
                .Bind(CallHierarchy, "control alt H")
                .Bind(TypeHierarchy, "meta E , H", "meta E , meta H")
                .Bind(ShrinkSelection, "meta alt LEFT")
                .Bind(ShowExecutionPoint, "alt MULTIPLY")
                .Bind(AttachToProcess, "meta alt P")
                .Bind(ReattachToProcess, "alt shift P")
                .Bind(Evaluate, "shift F9")
                .Bind(QuickEvaluate, "meta alt F8", "alt button1")
                .Bind(ShowContextMenu, "shift F10")
                .Bind(EditBreakpoint, "alt F9")
                .Bind(ViewBreakpoints, "meta alt B")
                .Bind(MuteBreakpoints, "meta alt shift F10")
                .Bind(RunTests, "meta U , R", "meta U , meta R")
                .Bind(DebugTests, "meta U , D", "meta U , meta D")
                .Bind(RerunTests, "meta U , U", "meta U , meta U")
                .Bind(RerunFailedTests, "meta U , F", "meta U , meta F")
                .Bind(RunAllTests, "meta U , L", "meta U , meta L")
                .Bind(RunTestsUntilFailure, "meta U , W", "meta U , meta W")
                .Bind(StopTests, "meta U , S", "meta U , meta S")
                .Bind(ShowTests, "meta 8", "meta shift 8")
                .Bind(ShowStructure, "control alt F")
                .Bind(MaximizeToolWindow, "meta shift QUOTE")
                .Bind(ZoomIn, "control alt EQUALS")
                .Bind(ZoomOut, "control alt MINUS")
                .Bind(ResetZoom, "control alt 0")
                .Bind(FullScreen, "alt shift ENTER")
                .Bind(NextSplit, "alt TAB")
                .Bind(PreviousSplit, "alt shift TAB")
                .Bind(LastToolWindow, "alt shift F6")
                .Bind(CloseToolTab, "control shift F4")
                .Bind(HideAllToolWindows, "meta shift F12")
                .Bind(HideToolWindow, "shift ESCAPE")
                .Bind(Commit, "meta alt shift K")
                .Bind(Push, "meta shift K")
                .Bind(NextChange, "shift meta alt N")
                .Bind(PreviousChange, "shift meta alt P")
                .Bind(RollbackLines, "meta alt Z")
                .Bind(Stage, "meta alt A")
                .Bind(DiffSettings, "meta shift D")
                .Bind(ShowGit, "meta 9")
                .Bind(ShowTerminal, "meta control 1")
                .Bind(UpdateProject, "meta alt W")
                .Bind(Back, "meta MINUS", "meta SUBTRACT", "button4")
                .Bind(Forward, "meta shift MINUS", "meta shift SUBTRACT", "button5")
                .Bind(Complete, "control SPACE", "control J")
                .Bind(QuickFix, "alt ENTER")
                .Bind(Rename, "meta R , R", "meta R , meta R")
                .Bind(GoToDeclaration, "F12", "meta button1")
                .Bind(GoToImplementation, "meta F12")
                .Bind(DerivedSymbols, "alt END", "meta alt button1")
                .Bind(GoToTypeDeclaration, "meta shift F11", "meta shift button1", "shift button2")
                .Bind(BaseSymbols, "control alt LEFT", "alt HOME")
                .Bind(FindUsages, "shift F12")
                .Bind(ShowUsages, "shift alt F12")
                .Bind(HighlightUsages, "shift alt F11")
                .Bind(Reformat, "meta alt ENTER", "meta K , F", "meta K , meta F", "meta K , D", "meta K , meta D")
                .Bind(ParameterInfo, "meta P")
                .Bind(CodeCleanup, "meta E , C", "meta E , meta C", "meta E , F", "meta E , meta F")
                .Bind(RefactorThis, "meta shift R")
                // Visual Studio OSX's own, which gives Cmd+N to New (NewElement).
                .Bind(Generate, "control meta N")
                .Bind(ExtractMethod, "meta R , M", "meta R , meta M")
                .Bind(IntroduceVariable, "meta R , V", "meta R , meta V")
                .Bind(IntroduceConstant, "meta R , C", "meta R , meta C")
                .Bind(Inline, "meta R , I", "meta R , meta I")
                .Bind(SurroundWith, "meta E , U", "meta E , meta U")
                // From Mac OS X 10.5+, which takes $default's Ctrl as Cmd.
                .Bind(CompleteStatement, "meta shift ENTER")
                .Bind(OptimizeUsings, "control alt O")
                // The keymap's third, Alt+Delete, is the editor's Delete to Word End there, which its parent gives it.
                .Bind(SafeDelete, "meta R , D", "meta R , meta D")
                .Bind(IntroduceField, "meta R , F", "meta R , meta F")
                .Bind(IntroduceParameter, "meta R , P", "meta R , meta P")
                .Bind(EncapsulateField, "meta R , E", "meta R , meta E")
                .Bind(ChangeSignature, "meta R , S", "meta R , meta S")
                .Bind(Move, "meta R , O", "meta R , meta O")
                .Bind(QuickDocumentation, "meta K , I", "meta K , meta I", "control shift F1")
                .Bind(ContextHelp, "F1", "shift F1", "meta F1")
                .Bind(NextError, "alt PAGE_DOWN")
                .Bind(PreviousError, "alt PAGE_UP")
                .Bind(OpenInNewWindow, "shift F4")
                .Bind(SoftWrap, "meta E , W", "meta E , meta W")
                .Bind(ShowWhitespaces, "meta R , W", "meta R , meta W")
                .Bind(IncreaseFontSize, "control shift PERIOD")
                .Bind(DecreaseFontSize, "control shift COMMA")
                .Bind(NextProjectWindow, "meta alt BACK_QUOTE")
                .Bind(PreviousProjectWindow, "meta shift alt BACK_QUOTE");
        }
        return keymap
            .Bind(OpenFolder, "control shift O")
            .Bind(OpenFile, "control O")
            .Bind(NewProject, "control shift N")
            .Bind(ProjectStructure, "control alt shift S")
            .Bind(NewItem, "control N")
            .Bind(Save, "control S")
            .Bind(SaveAll, "control shift S")
            .Bind(CloseTab, "control F4")
            .Bind(NextTab, "alt RIGHT")
            .Bind(PreviousTab, "alt LEFT")
            .Bind(GoToFile, "control shift T")
            .Bind(GoToLine, "control G")
            .Bind(GoToSymbol, "control shift alt T")
            .Bind(GoToEverything, "shift , shift", "control T")
            .Bind(FindAction, "control shift A")
            .Bind(FindInFiles, "control shift F")
            .Bind(RecentFiles, "control COMMA")
            .Bind(RecentChangedFiles, "control shift COMMA")
            .Bind(RecentLocations, "control shift E")
            .Bind(LastEditLocation, "shift control BACK_SPACE")
            .Bind(ToggleBookmark, "control K , K", "control K , control K")
            .Bind(NextBookmark, "control K , N", "control K , control N")
            .Bind(PreviousBookmark, "control K , P", "control K , control P")
            .Bind(ShowBookmarks, "control K , W", "control K , control W", "control BACK_QUOTE", "alt 2")
            .Bind(ReplaceInFiles, "control shift H")
            .Bind(ShowSettings, "control alt S")
            .Bind(ShowNuGet, "alt 7", "alt shift 7")
            .Bind(FileStructure, "alt BACK_SLASH")
            .Bind(JumpToNavigationBar, "control F2")
            .Bind(GoToRelated, "control alt F7")
            .Bind(Find, "control F", "alt F3")
            .Bind(Replace, "control H")
            .Bind(FindNext, "F3", "control alt PAGE_DOWN", "alt shift SLASH")
            .Bind(FindPrevious, "shift F3", "control alt PAGE_UP")
            .Bind(FindWordAtCaret, "control F3")
            .Bind(FindPreviousWordAtCaret, "control shift F3")
            .Bind(IncrementalSearch, "control I")
            .Bind(FocusExplorer, "alt 1", "control alt L")
            .Bind(SelectOpenedFile, "alt shift L")
            .Bind(CopyPath, "control shift C")
            .Bind(OpenInBrowser, "control alt F2", "alt F2")
            .Bind(Build, "control shift B")
            .Bind(BuildSelected, "control shift F7")
            .Bind(RunProgram, "control F5")
            .Bind(Debug, "alt F5")
            .Bind(Stop, "shift F5")
            .Bind(Rerun, "control shift F5")
            .Bind(RunHere, "control alt F5")
            .Bind(ShowBuild, "alt 0")
            .Bind(ShowRun, "alt 4")
            .Bind(ShowFind, "alt 3", "control alt F12")
            .Bind(ShowDebug, "alt 5")
            .Bind(ShowProblems, "alt 6")
            .Bind(ToggleBreakpoint, "F9")
            .Bind(ToggleBreakpointEnabled, "control F9")
            .Bind(Resume, "F5")
            .Bind(Pause, "control PAUSE", "shift control P", "control alt CANCEL")
            .Bind(StepOver, "F10")
            .Bind(StepInto, "F11")
            .Bind(SmartStepInto, "shift F7")
            .Bind(StepOut, "shift F11")
            .Bind(RunToCursor, "control F10")
            .Bind(SetNextStatement, "control shift F10")
            .Bind(ApplyHotReloadChanges, "alt F10")
            .Bind(ExtendSelection, "control W", "shift alt EQUALS", "control alt RIGHT")
            .Bind(CallHierarchy, "control alt H")
            .Bind(TypeHierarchy, "control E , H", "control E , control H")
            .Bind(ShrinkSelection, "control shift W", "shift alt MINUS", "control alt LEFT")
            .Bind(ShowExecutionPoint, "alt MULTIPLY")
            .Bind(AttachToProcess, "control alt P")
            .Bind(ReattachToProcess, "alt shift P")
            .Bind(Evaluate, "shift F9")
            .Bind(QuickEvaluate, "control alt F8", "alt button1")
            .Bind(ShowContextMenu, "shift F10", "CONTEXT_MENU")
            .Bind(EditBreakpoint, "alt F9")
            .Bind(ViewBreakpoints, "control alt B")
            .Bind(MuteBreakpoints, "control alt shift F10")
            .Bind(RunTests, "control U , R", "control U , control R")
            .Bind(DebugTests, "control U , D", "control U , control D")
            .Bind(RerunTests, "control U , U", "control U , control U")
            .Bind(RerunFailedTests, "control U , F", "control U , control F")
            .Bind(RunAllTests, "control U , L", "control U , control L")
            .Bind(RunTestsUntilFailure, "control U , W", "control U , control W")
            .Bind(StopTests, "control U , S", "control U , control S")
            .Bind(ShowTests, "alt 8", "alt shift 8")
            .Bind(ShowStructure, "control alt F")
            .Bind(MaximizeToolWindow, "control shift QUOTE")
            .Bind(ResetZoom, "alt shift 0")
            .Bind(FullScreen, "alt shift ENTER")
            .Bind(LastToolWindow, "control alt BACK_SPACE", "alt shift F6")
            .Bind(CloseToolTab, "control shift F4")
            .Bind(HideAllToolWindows, "control shift F12")
            .Bind(HideToolWindow, "shift ESCAPE")
            .Bind(Commit, "control alt K")
            .Bind(Push, "control shift K")
            .Bind(NextChange, "shift control alt N")
            .Bind(PreviousChange, "shift control alt P")
            .Bind(RollbackLines, "control alt Z")
            .Bind(Stage, "control alt A")
            .Bind(DiffSettings, "control shift D")
            .Bind(ShowGit, "alt 9")
            .Bind(Branches, "control shift BACK_QUOTE")
            .Bind(ShowTerminal, "control alt 1")
            .Bind(UpdateProject, "control alt W")
            .Bind(Back, "control MINUS", "control SUBTRACT", "button4")
            .Bind(Forward, "control shift MINUS", "control shift SUBTRACT", "button5")
            .Bind(Complete, "control SPACE", "control J")
            .Bind(QuickFix, "alt ENTER", "control PERIOD", "alt shift F10")
            .Bind(Rename, "control R , R", "control R , control R")
            .Bind(GoToDeclaration, "F12", "control button1", "button2")
            .Bind(GoToImplementation, "control F12")
            .Bind(DerivedSymbols, "alt END")
            .Bind(GoToTypeDeclaration, "control shift F11", "control shift button1")
            .Bind(BaseSymbols, "alt HOME")
            .Bind(FindUsages, "shift F12")
            .Bind(ShowUsages, "shift alt F12")
            .Bind(HighlightUsages, "shift alt F11")
            .Bind(Reformat, "control alt ENTER", "control K , F", "control K , control F", "control K , D", "control K , control D")
            .Bind(ParameterInfo, "shift control SPACE")
            .Bind(CodeCleanup, "control E , C", "control E , control C", "control E , F", "control E , control F")
            .Bind(RefactorThis, "control shift R")
            // Ctrl+N is New's (NewElement), and Alt+Insert, which Rider gives both, is Generate's in the editor.
            .Bind(Generate, "alt INSERT")
            .Bind(ExtractMethod, "control R , M", "control R , control M")
            .Bind(IntroduceVariable, "control R , V", "control R , control V")
            .Bind(IntroduceConstant, "control R , C", "control R , control C")
            .Bind(Inline, "control R , I", "control R , control I")
            .Bind(SurroundWith, "control E , U", "control E , control U", "control K , S", "control K , control S")
            .Bind(CompleteStatement, "control shift ENTER")
            .Bind(OptimizeUsings, "control R , G", "control R , control G", "control alt O")
            .Bind(SafeDelete, "control R , D", "control R , control D", "alt DELETE")
            .Bind(IntroduceField, "control R , F", "control R , control F")
            .Bind(IntroduceParameter, "control R , P", "control R , control P")
            .Bind(EncapsulateField, "control R , E", "control R , control E")
            .Bind(ChangeSignature, "control R , S", "control R , control S")
            .Bind(Move, "control R , O", "control R , control O")
            .Bind(QuickDocumentation, "control K , I", "control K , control I", "control shift F1")
            .Bind(ContextHelp, "F1", "shift F1")
            .Bind(NextError, "alt PAGE_DOWN")
            .Bind(PreviousError, "alt PAGE_UP")
            .Bind(OpenInNewWindow, "shift F4")
            .Bind(SoftWrap, "control E , W", "control E , control W")
            .Bind(ShowWhitespaces, "control R , W", "control R , control W")
            .Bind(NextProjectWindow, "control alt CLOSE_BRACKET")
            .Bind(PreviousProjectWindow, "control alt OPEN_BRACKET");
    }

    /// <summary>Rider's VSCode and VSCode OSX keymaps, with what they take from $default and Mac OS X 10.5+. A key IntelliJ
    /// gives two actions, told apart by where it is pressed, goes to one: F5 to Resume (Debug with nothing debugged), Ctrl+D
    /// to Select Next Occurrence (not Show Diff), Ctrl+Shift+F8 to View Breakpoints; else the keymap's own over the one it
    /// inherits: Ctrl+; L to Rerun, Ctrl+Shift+W to Close Solution, macOS's Ctrl+Shift+R to Refactor This and Alt+Shift+F5
    /// to Previous Change (not Run All Tests, Shrink Selection, Run Tests and Attach to Process).</summary>
    private static Keymap VSCode(Keymap keymap)
    {
        if (OperatingSystem.IsMacOS())
        {
            return keymap
                .Bind(OpenFolder, "control shift O")
                .Bind(OpenFile, "meta O")
                // VS Code's Ctrl+W, Switch Window; Cmd+Q is the application menu's Quit, as in the Visual Studio keymap.
                .Bind(NextProjectWindow, "control W")
                .Bind(PreviousProjectWindow, "meta alt shift BACK_QUOTE")
                .Bind(Save, "meta S")
                .Bind(SaveAll, "meta alt S")
                .Bind(CloseTab, "meta W")
                .Bind(NextTab, "meta shift CLOSE_BRACKET", "meta alt RIGHT")
                .Bind(PreviousTab, "meta shift OPEN_BRACKET", "meta alt LEFT")
                .Bind(GoToFile, "meta P")
                .Bind(GoToLine, "control G")
                .Bind(GoToSymbol, "meta T")
                .Bind(GoToEverything, "shift , shift")
                .Bind(FileStructure, "meta alt O", "meta shift O")
                .Bind(JumpToNavigationBar, "meta shift SEMICOLON")
                .Bind(GoToRelated, "control meta UP")
                .Bind(FindAction, "F1", "meta shift P", "meta shift A")
                .Bind(FindInFiles, "meta shift F")
                .Bind(RecentFiles, "meta E")
                .Bind(LastEditLocation, "meta K , meta Q")
                .Bind(ReplaceInFiles, "meta shift H")
                .Bind(ShowSettings, "meta COMMA")
                .Bind(ShowNuGet, "meta alt 7")
                .Bind(Find, "meta F")
                .Bind(Replace, "meta alt F")
                .Bind(FindNext, "meta G", "F3", "meta K , meta D")
                // Its third, Cmd+Shift+F5, is VS Code's Restart, Rerun here.
                .Bind(FindPrevious, "meta shift G", "shift F3")
                .Bind(FindInSelection, "control alt E")
                .Bind(FocusExplorer, "meta shift E")
                .Bind(SelectOpenedFile, "meta K , E")
                .Bind(NewFile, "meta N")
                .Bind(CopyPath, "meta alt C", "meta K , P")
                .Bind(RevealInFileManager, "meta K , R", "meta alt R")
                .Bind(OpenInBrowser, "alt F2")
                .Bind(Build, "meta shift B")
                .Bind(RunProgram, "control F5")
                .Bind(Stop, "shift F5")
                .Bind(Rerun, "meta SEMICOLON , L", "meta shift F5")
                .Bind(ShowRun, "meta shift U")
                .Bind(ShowProblems, "meta shift M")
                .Bind(ShowFind, "meta 3")
                .Bind(ShowDebug, "meta shift D", "meta shift Y")
                .Bind(ShowBookmarks, "meta 2")
                .Bind(ShowContainers, "meta 8")
                .Bind(HideToolWindow, "meta J")
                .Bind(Back, "control MINUS", "button4")
                .Bind(Forward, "control shift MINUS", "button5")
                .Bind(Complete, "meta I", "alt ESCAPE", "control SPACE")
                .Bind(QuickFix, "meta PERIOD", "alt ENTER")
                .Bind(Rename, "F2")
                .Bind(GoToDeclaration, "F12", "meta button1", "button2")
                .Bind(GoToTypeDeclaration, "control shift B", "shift meta button1")
                .Bind(DerivedSymbols, "meta F12")
                .Bind(FindUsages, "alt shift F12")
                .Bind(ShowUsages, "shift F12")
                .Bind(QuickEvaluate, "meta alt F8")
                .Bind(HighlightUsages, "meta shift F7")
                .Bind(Reformat, "alt shift F")
                .Bind(ReformatWithPrettier, "meta alt shift P")
                .Bind(RefactorThis, "control shift R")
                .Bind(Generate, "control ENTER")
                .Bind(ExtractMethod, "meta alt M")
                .Bind(IntroduceVariable, "meta alt V")
                // Cmd+Alt+C is Copy Path's in this keymap, so Introduce Constant gets no keys here.
                .Bind(Inline, "meta alt N")
                .Bind(ParameterInfo, "meta shift SPACE")
                .Bind(SurroundWith, "meta alt J")
                .Bind(OptimizeUsings, "alt shift O")
                .Bind(IntroduceParameter, "meta alt P")
                .Bind(ChangeSignature, "meta F6")
                .Bind(QuickDocumentation, "meta K , meta I", "control button2")
                .Bind(ContextHelp, "meta shift F1", "shift F1")
                .Bind(NextError, "alt F8")
                .Bind(PreviousError, "shift F8", "alt shift F8")
                .Bind(ToggleBreakpoint, "F9")
                .Bind(Resume, "F5")
                .Bind(Pause, "F6")
                .Bind(StepOver, "F10")
                .Bind(StepInto, "F11", "F7")
                .Bind(SmartStepInto, "shift F7")
                .Bind(StepOut, "shift F11")
                .Bind(RunToCursor, "alt F9")
                .Bind(SetNextStatement, "meta alt shift F9")
                .Bind(ExtendSelection, "meta control shift RIGHT", "control shift RIGHT")
                .Bind(CallHierarchy, "alt shift H")
                .Bind(TypeHierarchy, "control H")
                .Bind(ShrinkSelection, "meta control shift LEFT")
                .Bind(ShowExecutionPoint, "alt F10")
                .Bind(ReattachToProcess, "meta alt shift F5")
                .Bind(ShowContextMenu, "shift F10")
                .Bind(RunTests, "meta SEMICOLON , R", "meta SEMICOLON , meta R")
                .Bind(DebugTests, "meta SEMICOLON , D", "meta SEMICOLON , meta D", "control shift D")
                .Bind(RunAllTests, "meta SEMICOLON , meta L")
                .Bind(RunTestsUntilFailure, "meta SEMICOLON , W", "meta SEMICOLON , meta W")
                .Bind(RerunTests, "meta SEMICOLON , T", "meta SEMICOLON , meta T")
                .Bind(RerunFailedTests, "meta SEMICOLON , F", "meta SEMICOLON , meta F")
                .Bind(StopTests, "meta SEMICOLON , S", "meta SEMICOLON , meta S")
                .Bind(ShowTests, "meta alt 8")
                .Bind(ShowStructure, "meta 7")
                .Bind(SplitRight, "meta BACK_SLASH")
                .Bind(MoveToOppositeGroup, "meta control RIGHT")
                .Bind(OpenInNewWindow, "meta K , O")
                .Bind(MarkdownPreview, "meta K , V")
                .Bind(PreviewOnly, "meta shift V")
                .Bind(ReopenClosedTab, "meta shift T")
                .Bind(PinTab, "meta K , shift ENTER")
                .Bind(CloseOtherTabs, "meta alt T", "meta K , U")
                .Bind(CloseAllTabs, "meta K , meta W")
                .Bind(SoftWrap, "alt Z")
                // VS Code's Zoom In takes Cmd+Shift+= (Cmd++) and the keypad's + beside Cmd+=, Zoom Out the keypad's -, and
                // Reset Zoom Cmd+Numpad0.
                .Bind(IncreaseFontSize, "meta EQUALS", "meta shift EQUALS", "meta ADD", "control shift PERIOD")
                .Bind(DecreaseFontSize, "meta MINUS", "meta SUBTRACT", "control shift COMMA")
                .Bind(ResetFontSize, "meta NUMPAD0")
                .Bind(CloseSolution, "meta K , F", "meta shift W")
                .Bind(ShowTerminal, "control BACK_QUOTE")
                .Bind(MaximizeToolWindow, "meta shift QUOTE")
                .Bind(ZoomIn, "control alt EQUALS")
                .Bind(ZoomOut, "control alt MINUS")
                .Bind(ResetZoom, "control alt 0")
                .Bind(FullScreen, "control meta F")
                .Bind(NextSplit, "alt TAB")
                .Bind(PreviousSplit, "alt shift TAB")
                .Bind(HideSideWindows, "meta B")
                .Bind(ViewBreakpoints, "meta shift F8")
                .Bind(ShowCommit, "meta 0")
                .Bind(NextChange, "alt F3", "alt F5")
                .Bind(PreviousChange, "alt shift F3", "alt shift F5")
                .Bind(RollbackLines, "meta alt Z")
                .Bind(Stage, "meta alt A")
                .Bind(ShowGit, "control shift G")
                .Bind(RecentChanges, "alt shift C");
        }
        return keymap
            .Bind(OpenFolder, "control K , control O")
            .Bind(OpenFile, "control O")
            // VS Code's Ctrl+W closes the editor here, its Switch Window macOS's Ctrl+W; Next Project Window has no key.
            .Bind(Save, "control S")
            .Bind(SaveAll, "control K , S")
            .Bind(CloseTab, "control W")
            .Bind(NextTab, "control PAGE_DOWN")
            .Bind(PreviousTab, "control PAGE_UP")
            .Bind(GoToFile, "control P")
            .Bind(GoToLine, "control G")
            .Bind(GoToSymbol, "control T")
            .Bind(GoToEverything, "shift , shift", "F1", "control shift A")
            .Bind(FileStructure, "control shift O")
            .Bind(JumpToNavigationBar, "control shift SEMICOLON")
            .Bind(GoToRelated, "control alt HOME")
            .Bind(FindAction, "control shift P")
            .Bind(FindInFiles, "control shift F")
            .Bind(RecentFiles, "control E")
            .Bind(LastEditLocation, "control K , control Q")
            .Bind(ReplaceInFiles, "control shift H")
            .Bind(ShowSettings, "control COMMA")
            .Bind(ShowNuGet, "alt shift 7")
            .Bind(Find, "control F")
            .Bind(Replace, "control H")
            .Bind(FindNext, "F3", "control K , control D")
            .Bind(FindPrevious, "shift F3", "control shift F3")
            .Bind(FindInSelection, "control alt E")
            .Bind(FocusExplorer, "control shift E")
            .Bind(SelectOpenedFile, "control K , E")
            .Bind(CopyPath, "shift alt C", "control K , P")
            .Bind(RevealInFileManager, "shift alt R", "control K , R")
            .Bind(OpenInBrowser, "alt F2")
            .Bind(Build, "control shift B")
            .Bind(RunProgram, "control F5")
            .Bind(Stop, "shift F5")
            .Bind(Rerun, "control SEMICOLON , L", "control shift F5")
            .Bind(ShowRun, "control shift U")
            .Bind(ShowProblems, "control shift M")
            .Bind(ShowFind, "alt 3")
            .Bind(ShowDebug, "control shift Y", "control shift D")
            .Bind(ShowBookmarks, "alt 2")
            .Bind(ShowContainers, "alt 8")
            .Bind(HideToolWindow, "control J")
            .Bind(Back, "alt LEFT", "button4")
            .Bind(Forward, "alt RIGHT", "button5")
            .Bind(Complete, "control I", "control SPACE")
            .Bind(QuickFix, "control PERIOD")
            .Bind(Rename, "F2")
            .Bind(GoToDeclaration, "F12", "control button1")
            .Bind(GoToTypeDeclaration, "shift control button1")
            .Bind(DerivedSymbols, "control F12")
            .Bind(FindUsages, "alt shift F12")
            .Bind(ShowUsages, "shift F12")
            .Bind(QuickEvaluate, "control alt F8")
            .Bind(HighlightUsages, "control shift F7")
            .Bind(Reformat, "alt shift F")
            .Bind(ReformatWithPrettier, "control alt shift P")
            .Bind(RefactorThis, "control shift R")
            .Bind(Generate, "alt INSERT")
            .Bind(ExtractMethod, "control alt M")
            .Bind(IntroduceVariable, "control alt V")
            .Bind(IntroduceConstant, "control alt C")
            .Bind(Inline, "control alt N")
            .Bind(ParameterInfo, "control shift SPACE")
            .Bind(SurroundWith, "control alt J", "control alt T")
            .Bind(OptimizeUsings, "alt shift O")
            .Bind(SafeDelete, "alt DELETE")
            .Bind(IntroduceField, "control alt F")
            .Bind(IntroduceParameter, "control alt P")
            .Bind(ChangeSignature, "control F6")
            .Bind(QuickDocumentation, "control K , control I")
            .Bind(ContextHelp, "shift F1")
            .Bind(NextError, "alt F8")
            .Bind(PreviousError, "alt shift F8", "shift F8")
            .Bind(ToggleBreakpoint, "F9")
            .Bind(Resume, "F5")
            .Bind(Pause, "F6")
            .Bind(StepOver, "F10")
            .Bind(StepInto, "F11")
            .Bind(SmartStepInto, "shift F7")
            .Bind(StepOut, "shift F11")
            .Bind(RunToCursor, "alt F9")
            .Bind(SetNextStatement, "control alt shift F9")
            .Bind(ExtendSelection, "alt shift RIGHT")
            .Bind(CallHierarchy, "alt shift H")
            .Bind(ShowExecutionPoint, "alt F10")
            .Bind(AttachToProcess, "control alt F5")
            .Bind(ReattachToProcess, "control alt shift F5")
            .Bind(ShowContextMenu, "shift F10", "CONTEXT_MENU")
            .Bind(RunTests, "control SEMICOLON , R", "control SEMICOLON , control R", "control shift F10")
            .Bind(DebugTests, "control SEMICOLON , D", "control SEMICOLON , control D")
            .Bind(RunAllTests, "control SEMICOLON , control L")
            .Bind(RunTestsUntilFailure, "control SEMICOLON , W", "control SEMICOLON , control W")
            .Bind(RerunTests, "control SEMICOLON , T", "control SEMICOLON , control T")
            .Bind(RerunFailedTests, "control SEMICOLON , F", "control SEMICOLON , control F")
            .Bind(StopTests, "control SEMICOLON , S", "control SEMICOLON , control S")
            .Bind(ShowTests, "alt shift 8")
            .Bind(ShowStructure, "alt 7")
            .Bind(SplitRight, "control BACK_SLASH")
            .Bind(MoveToOppositeGroup, "control alt RIGHT")
            .Bind(OpenInNewWindow, "control K , O")
            .Bind(MarkdownPreview, "control K , V")
            .Bind(PreviewOnly, "control shift V")
            .Bind(ReopenClosedTab, "control shift T")
            .Bind(PinTab, "control K , shift ENTER")
            .Bind(CloseOtherTabs, "control K , U")
            .Bind(CloseAllTabs, "control K , control W")
            .Bind(SoftWrap, "alt Z")
            // VS Code's Zoom In takes Ctrl+Shift+= (Ctrl++) and the keypad's + beside Ctrl+=, Zoom Out the keypad's -, and
            // Reset Zoom Ctrl+Numpad0.
            .Bind(IncreaseFontSize, "control EQUALS", "control shift EQUALS", "control ADD", "alt shift PERIOD")
            .Bind(DecreaseFontSize, "control MINUS", "control SUBTRACT", "alt shift COMMA")
            .Bind(ResetFontSize, "control NUMPAD0")
            .Bind(CloseSolution, "control K , F", "control shift W")
            .Bind(ShowTerminal, "control BACK_QUOTE")
            .Bind(MaximizeToolWindow, "control shift QUOTE")
            .Bind(ZoomIn, "alt shift EQUALS")
            .Bind(ZoomOut, "alt shift MINUS")
            .Bind(ResetZoom, "alt shift 0")
            .Bind(NextSplit, "control K , control RIGHT")
            .Bind(PreviousSplit, "control K , control LEFT")
            .Bind(HideSideWindows, "control B")
            .Bind(CloseToolTab, "control shift F4")
            .Bind(ViewBreakpoints, "control shift F8")
            .Bind(ShowCommit, "alt 0")
            .Bind(Branches, "control shift BACK_QUOTE")
            .Bind(NextChange, "alt F5")
            .Bind(PreviousChange, "alt shift F5")
            .Bind(RollbackLines, "control alt Z")
            .Bind(Stage, "control alt A")
            .Bind(ShowGit, "control shift G");
    }

    /// <summary>IntelliJ IDEA's $default and Mac OS X 10.5+ keymaps, with what Rider's descriptors add (its tests' Ctrl+;
    /// chords, Open Solution's Ctrl+Shift+O, here Open Folder's); Go to Symbol takes Go to Class's keys too, and Search
    /// Everywhere is a double Shift. A key IntelliJ gives two actions by place goes to one: Ctrl+Shift+F10 (macOS's Ctrl+Shift+R and D) to the
    /// tests, not Run and Debug Here; Ctrl+Shift+F8 to View Breakpoints; Alt+Insert (Cmd+N) to Generate, not New Item; the
    /// Mac's Cmd+R to Replace, not Rerun, and Cmd+T to Update Project, not the terminal's New Session.</summary>
    private static Keymap IntelliJ(Keymap keymap, bool mac)
    {
        if (mac)
        {
            // Cmd+Q, Exit's here, is the application menu's Quit, as in the other keymaps.
            return keymap
                .Bind(OpenFolder, "control shift O")
                .Bind(NextProjectWindow, "meta alt BACK_QUOTE")
                .Bind(PreviousProjectWindow, "meta alt shift BACK_QUOTE")
                .Bind(SaveAll, "meta S")
                .Bind(CloseTab, "meta W")
                .Bind(NextTab, "meta shift CLOSE_BRACKET", "control RIGHT")
                .Bind(PreviousTab, "meta shift OPEN_BRACKET", "control LEFT")
                .Bind(GoToFile, "meta shift O")
                .Bind(GoToLine, "meta L")
                .Bind(GoToSymbol, "meta O", "meta alt O")
                .Bind(GoToEverything, "shift , shift")
                .Bind(FileStructure, "meta F12")
                .Bind(JumpToNavigationBar, "alt HOME")
                .Bind(GoToRelated, "control meta UP")
                .Bind(FindAction, "meta shift A")
                .Bind(FindInFiles, "meta shift F")
                .Bind(RecentFiles, "meta E")
                .Bind(RecentLocations, "meta shift E")
                .Bind(LastEditLocation, "meta shift BACK_SPACE")
                .Bind(ToggleBookmark, "F3")
                .Bind(ShowBookmarks, "meta F3", "meta 2")
                .Bind(ReplaceInFiles, "meta shift R")
                .Bind(ShowSettings, "meta COMMA")
                .Bind(ShowNuGet, "meta alt 7")
                .Bind(Find, "meta F")
                .Bind(Replace, "meta R")
                .Bind(FindNext, "meta G")
                .Bind(FindPrevious, "meta shift G")
                .Bind(FindInSelection, "control alt E")
                .Bind(FocusExplorer, "meta 1")
                .Bind(CopyPath, "meta shift C")
                .Bind(OpenInBrowser, "alt F2")
                .Bind(Build, "meta F9")
                .Bind(RunProgram, "control R")
                .Bind(Debug, "control D")
                .Bind(Stop, "meta F2")
                .Bind(ShowRun, "meta 4")
                .Bind(ShowFind, "meta 3")
                .Bind(ShowDebug, "meta 5")
                .Bind(ShowProblems, "meta 6")
                .Bind(ShowStructure, "meta 7")
                .Bind(ShowContainers, "meta 8")
                .Bind(ShowTests, "meta alt 8")
                .Bind(ShowGit, "meta 9")
                .Bind(ShowCommit, "meta 0")
                .Bind(ShowTerminal, "alt F12")
                .Bind(HideToolWindow, "shift ESCAPE")
                .Bind(HideAllToolWindows, "meta shift F12")
                .Bind(MaximizeToolWindow, "meta shift QUOTE")
                .Bind(ZoomIn, "control alt EQUALS")
                .Bind(ZoomOut, "control alt MINUS")
                .Bind(ResetZoom, "control alt 0")
                .Bind(FullScreen, "control meta F")
                .Bind(NextSplit, "alt TAB")
                .Bind(PreviousSplit, "alt shift TAB")
                .Bind(LastToolWindow, "F12")
                .Bind(CloseToolTab, "control shift F4")
                .Bind(Back, "meta OPEN_BRACKET", "meta alt LEFT", "button4")
                .Bind(Forward, "meta CLOSE_BRACKET", "meta alt RIGHT", "button5")
                .Bind(Complete, "control SPACE")
                .Bind(QuickFix, "alt ENTER")
                .Bind(Rename, "shift F6")
                .Bind(GoToDeclaration, "meta B", "meta button1", "button2")
                .Bind(GoToTypeDeclaration, "meta shift B", "control shift B", "meta shift button1")
                .Bind(BaseSymbols, "meta U")
                .Bind(DerivedSymbols, "meta alt B", "meta alt button1")
                .Bind(FindUsages, "alt F7")
                .Bind(ShowUsages, "meta alt F7")
                .Bind(HighlightUsages, "meta shift F7")
                .Bind(NextUsage, "meta alt DOWN")
                .Bind(PreviousUsage, "meta alt UP")
                .Bind(Reformat, "meta alt L")
                .Bind(ReformatWithPrettier, "meta alt shift P")
                .Bind(RefactorThis, "control T")
                .Bind(Generate, "meta N", "control ENTER")
                .Bind(ExtractMethod, "meta alt M")
                .Bind(IntroduceVariable, "meta alt V")
                .Bind(IntroduceConstant, "meta alt C")
                .Bind(Inline, "meta alt N")
                .Bind(ParameterInfo, "meta P")
                .Bind(SurroundWith, "meta alt T", "meta alt J")
                .Bind(CompleteStatement, "meta shift ENTER")
                .Bind(OptimizeUsings, "control alt O")
                .Bind(SafeDelete, "meta DELETE")
                .Bind(IntroduceField, "meta alt F")
                .Bind(IntroduceParameter, "meta alt P")
                .Bind(ChangeSignature, "meta F6")
                .Bind(Move, "F6")
                .Bind(QuickDocumentation, "F1", "control J", "control button2")
                .Bind(ContextHelp, "meta shift F1", "shift F1")
                .Bind(NextError, "F2")
                .Bind(PreviousError, "shift F2")
                .Bind(ToggleBreakpoint, "meta F8")
                .Bind(Resume, "meta alt R", "F9")
                .Bind(StepOver, "F8")
                .Bind(StepInto, "F7")
                .Bind(SmartStepInto, "shift F7")
                .Bind(ForceStepInto, "alt shift F7")
                .Bind(ForceStepOver, "alt shift F8")
                .Bind(StepOut, "shift F8")
                .Bind(RunToCursor, "alt F9")
                .Bind(ForceRunToCursor, "meta alt F9")
                .Bind(SetNextStatement, "meta alt shift F9")
                .Bind(ExtendSelection, "alt UP")
                .Bind(ShrinkSelection, "alt DOWN")
                .Bind(CallHierarchy, "control alt H")
                .Bind(TypeHierarchy, "control H")
                .Bind(ShowExecutionPoint, "alt F10")
                .Bind(AttachToProcess, "alt shift F5")
                .Bind(ReattachToProcess, "meta alt shift F5")
                .Bind(Evaluate, "alt F8")
                .Bind(QuickEvaluate, "meta alt F8", "alt button1")
                .Bind(ViewBreakpoints, "meta shift F8")
                .Bind(RunTests, "meta SEMICOLON , R", "meta SEMICOLON , meta R", "control shift R")
                .Bind(DebugTests, "meta SEMICOLON , D", "meta SEMICOLON , meta D", "control shift D")
                .Bind(RunAllTests, "meta SEMICOLON , L", "meta SEMICOLON , meta L")
                .Bind(RunTestsUntilFailure, "meta SEMICOLON , W", "meta SEMICOLON , meta W")
                .Bind(RerunTests, "meta SEMICOLON , T", "meta SEMICOLON , meta T")
                .Bind(RerunFailedTests, "meta SEMICOLON , F", "meta SEMICOLON , meta F")
                .Bind(StopTests, "meta SEMICOLON , S", "meta SEMICOLON , meta S")
                .Bind(OpenInNewWindow, "shift F4")
                .Bind(IncreaseFontSize, "control shift PERIOD")
                .Bind(DecreaseFontSize, "control shift COMMA")
                .Bind(RestoreDefaultLayout, "shift F12")
                .Bind(Commit, "meta K")
                .Bind(Push, "meta shift K")
                .Bind(UpdateProject, "meta T")
                .Bind(NextChange, "control alt shift DOWN")
                .Bind(PreviousChange, "control alt shift UP")
                .Bind(RollbackLines, "meta alt Z")
                .Bind(Stage, "meta alt A")
                .Bind(DiffSettings, "meta shift D")
                .Bind(RecentChanges, "alt shift C");
        }
        return keymap
            .Bind(OpenFolder, "control shift O")
            .Bind(NextProjectWindow, "control alt CLOSE_BRACKET")
            .Bind(PreviousProjectWindow, "control alt OPEN_BRACKET")
            .Bind(SaveAll, "control S")
            .Bind(CloseTab, "control F4")
            .Bind(NextTab, "alt RIGHT")
            .Bind(PreviousTab, "alt LEFT")
            .Bind(GoToFile, "control shift N")
            .Bind(GoToLine, "control G")
            .Bind(GoToSymbol, "control N", "control alt shift N")
            .Bind(GoToEverything, "shift , shift")
            .Bind(FileStructure, "control F12")
            .Bind(JumpToNavigationBar, "alt HOME")
            .Bind(GoToRelated, "control alt HOME")
            .Bind(FindAction, "control shift A")
            .Bind(FindInFiles, "control shift F")
            .Bind(RecentFiles, "control E")
            .Bind(RecentLocations, "control shift E")
            .Bind(LastEditLocation, "control shift BACK_SPACE")
            .Bind(ToggleBookmark, "F11")
            .Bind(ShowBookmarks, "shift F11", "alt 2")
            .Bind(ReplaceInFiles, "control shift R")
            .Bind(ShowSettings, "control alt S")
            .Bind(ShowNuGet, "alt shift 7")
            .Bind(Find, "control F", "alt F3")
            .Bind(Replace, "control R")
            .Bind(FindNext, "F3", "control L")
            .Bind(FindPrevious, "shift F3", "control shift L")
            .Bind(FindWordAtCaret, "control F3")
            .Bind(FindPreviousWordAtCaret, "control shift F3")
            .Bind(FindInSelection, "control alt E")
            .Bind(FocusExplorer, "alt 1")
            .Bind(CopyPath, "control shift C")
            .Bind(OpenModuleSettings, "F4")
            .Bind(OpenInBrowser, "alt F2")
            .Bind(Build, "control F9")
            .Bind(RunProgram, "shift F10")
            .Bind(Debug, "shift F9")
            .Bind(Stop, "control F2")
            .Bind(Rerun, "control F5")
            .Bind(ShowRun, "alt 4")
            .Bind(ShowFind, "alt 3")
            .Bind(ShowDebug, "alt 5")
            .Bind(ShowProblems, "alt 6")
            .Bind(ShowStructure, "alt 7")
            .Bind(ShowContainers, "alt 8")
            .Bind(ShowTests, "alt shift 8")
            .Bind(ShowGit, "alt 9")
            .Bind(ShowCommit, "alt 0")
            .Bind(ShowTerminal, "alt F12")
            .Bind(HideToolWindow, "shift ESCAPE")
            .Bind(HideAllToolWindows, "control shift F12")
            .Bind(MaximizeToolWindow, "control shift QUOTE")
            .Bind(ZoomIn, "alt shift EQUALS")
            .Bind(ZoomOut, "alt shift MINUS")
            .Bind(ResetZoom, "alt shift 0")
            .Bind(LastToolWindow, "F12")
            .Bind(CloseToolTab, "control shift F4")
            .Bind(Back, "control alt LEFT", "button4")
            .Bind(Forward, "control alt RIGHT", "button5")
            .Bind(Complete, "control SPACE")
            .Bind(QuickFix, "alt ENTER")
            .Bind(Rename, "shift F6")
            .Bind(GoToDeclaration, "control B", "control button1")
            .Bind(GoToTypeDeclaration, "control shift B", "control shift button1")
            .Bind(BaseSymbols, "control U")
            .Bind(DerivedSymbols, "control alt B", "control alt button1")
            .Bind(FindUsages, "alt F7")
            .Bind(ShowUsages, "control alt F7")
            .Bind(HighlightUsages, "control shift F7")
            .Bind(NextUsage, "control alt DOWN")
            .Bind(PreviousUsage, "control alt UP")
            .Bind(Reformat, "control alt L")
            .Bind(ReformatWithPrettier, "control alt shift P")
            .Bind(RefactorThis, "control alt shift T")
            .Bind(Generate, "alt INSERT")
            .Bind(ExtractMethod, "control alt M")
            .Bind(IntroduceVariable, "control alt V")
            .Bind(IntroduceConstant, "control alt C")
            .Bind(Inline, "control alt N")
            .Bind(ParameterInfo, "control P")
            .Bind(SurroundWith, "control alt T", "control alt J")
            .Bind(CompleteStatement, "control shift ENTER")
            .Bind(OptimizeUsings, "control alt O")
            .Bind(SafeDelete, "alt DELETE")
            .Bind(IntroduceField, "control alt F")
            .Bind(IntroduceParameter, "control alt P")
            .Bind(ChangeSignature, "control F6")
            .Bind(Move, "F6")
            .Bind(QuickDocumentation, "control Q", "alt button2")
            .Bind(ContextHelp, "F1", "shift F1")
            .Bind(NextError, "F2")
            .Bind(PreviousError, "shift F2")
            .Bind(ToggleBreakpoint, "control F8")
            .Bind(Resume, "F9")
            .Bind(StepOver, "F8")
            .Bind(StepInto, "F7")
            .Bind(SmartStepInto, "shift F7")
            .Bind(ForceStepInto, "alt shift F7")
            .Bind(ForceStepOver, "alt shift F8")
            .Bind(StepOut, "shift F8")
            .Bind(RunToCursor, "alt F9")
            .Bind(ForceRunToCursor, "control alt F9")
            .Bind(SetNextStatement, "control alt shift F9")
            .Bind(ExtendSelection, "control W")
            .Bind(ShrinkSelection, "control shift W")
            .Bind(CallHierarchy, "control alt H")
            .Bind(TypeHierarchy, "control H")
            .Bind(ShowExecutionPoint, "alt F10")
            .Bind(AttachToProcess, "control alt F5")
            .Bind(ReattachToProcess, "control alt shift F5")
            .Bind(Evaluate, "alt F8")
            .Bind(QuickEvaluate, "control alt F8", "alt button1")
            .Bind(ShowContextMenu, "CONTEXT_MENU")
            .Bind(ViewBreakpoints, "control shift F8")
            .Bind(RunTests, "control SEMICOLON , R", "control SEMICOLON , control R", "control shift F10")
            .Bind(DebugTests, "control SEMICOLON , D", "control SEMICOLON , control D")
            .Bind(RunAllTests, "control SEMICOLON , L", "control SEMICOLON , control L")
            .Bind(RunTestsUntilFailure, "control SEMICOLON , W", "control SEMICOLON , control W")
            .Bind(RerunTests, "control SEMICOLON , T", "control SEMICOLON , control T")
            .Bind(RerunFailedTests, "control SEMICOLON , F", "control SEMICOLON , control F")
            .Bind(StopTests, "control SEMICOLON , S", "control SEMICOLON , control S")
            .Bind(OpenInNewWindow, "shift F4")
            .Bind(IncreaseFontSize, "alt shift PERIOD")
            .Bind(DecreaseFontSize, "alt shift COMMA")
            .Bind(RestoreDefaultLayout, "shift F12")
            .Bind(Commit, "control K")
            .Bind(Push, "control shift K")
            .Bind(UpdateProject, "control T")
            .Bind(Branches, "control shift BACK_QUOTE")
            .Bind(NextChange, "control alt shift DOWN")
            .Bind(PreviousChange, "control alt shift UP")
            .Bind(RollbackLines, "control alt Z")
            .Bind(Stage, "control alt A")
            .Bind(DiffSettings, "control shift D")
            .Bind(RecentChanges, "alt shift C");
    }

    /// <summary>Rider's Emacs keymap's own lists of the IDE's actions over $default's, each in place of what $default gives
    /// it and taken from any action that had a key of it, as the keymap's own list goes before its parent's: Find's
    /// Ctrl+Alt+S from Settings, Ctrl+K (Cut to Line End) from Commit. Its Ctrl+X and Escape chords (Ctrl+X, Ctrl+S to Save
    /// All, Esc, X to Find Action) are chords as any; Reformat Code, Safe Delete, Introduce Field, Recent Files, Derived
    /// Symbols, Previous Project Window and the font size in every editor have none.</summary>
    private static Keymap Emacs(Keymap keymap)
    {
        Keymap emacs = EmacsOwn(keymap);
        // The Mac's Cmd+S, W and , which Rider's Emacs leaves out (Cmd+Q is the application menu's Quit in every keymap).
        return !OperatingSystem.IsMacOS() ? emacs : emacs
            .Bind(Save, "meta S")
            .Bind(CloseTab, "meta W")
            .Bind(ShowSettings, "meta COMMA");
    }

    private static Keymap EmacsOwn(Keymap keymap) => keymap
        .Own(FindAction, "alt X", "ESCAPE , X")
        .Own(Find, "control alt S", "alt F3", "control S")
        .Own(FindNext, "F3", "alt S")
        .Own(FindPrevious, "shift F3", "alt R", "control R")
        .Own(Replace, "shift alt 5")
        .Own(FindUsages, "alt F7", "shift alt S")
        .Own(GoToDeclaration, "alt PERIOD", "control alt G", "ESCAPE , PERIOD", "control button1")
        .Own(GoToSymbol, "shift alt G", "control alt shift N")
        .Own(GoToFile, "control X , control F")
        .Own(GoToLine, "alt G")
        .Own(Switcher, "control X , B")
        .Own(SwitcherBackward)
        .Own(NextError, "F2", "control X , BACK_QUOTE")
        .Own(PreviousError, "shift F2", "shift control X , BACK_QUOTE")
        .Own(Complete, "alt SLASH")
        .Own(ParameterInfo, "shift alt P")
        .Own(IntroduceConstant, "control alt C")
        .Own(ExtendSelection, "control alt W")
        .Own(SaveAll, "control X , control S")
        .Own(NextTab, "alt RIGHT", "control X , N")
        .Own(PreviousTab, "alt LEFT", "control X , P")
        .Own(CloseTab, "control F4", "control X , K", "control X , 0")
        .Own(CloseAllTabs, "control X , control C")
        .Own(SplitRight, "control X , 3")
        .Own(SplitDown, "control X , 2")
        .Own(UnsplitAll, "control X , 1")
        .Own(NextSplit, "control X , O")
        .Own(NextProjectWindow, "control X , control O")
        .Own(PreviousProjectWindow)
        .Own(Reformat)
        .Own(SafeDelete)
        .Own(IntroduceField)
        .Own(RecentFiles)
        .Own(DerivedSymbols)
        .Own(IncreaseFontSize)
        .Own(DecreaseFontSize);
}
