// From Passenger 018932bc src/Passenger.App/Mcp/McpTools.cs, MIT (notices/Passenger/LICENSE): Wayfarer's set alone (the
// .NET-only tools and debug_set_next_statement cut), its untrusted list the JVM's, and Covered the actions
// Wayfarer's tools do.
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary>Each MCP tool's name, as an agent calls it: what its [McpServerTool] declares and what the tests call, so a
/// misspelt one is a build error. Passenger's names, so agents and skills written for Passenger work against Wayfarer.</summary>
public static class McpTools
{
    public const string AppKey = "app_key";
    public const string AppClick = "app_click";
    public const string AppScreenshot = "app_screenshot";
    public const string AppScroll = "app_scroll";
    public const string AppTree = "app_tree";
    public const string AppType = "app_type";
    public const string AppWindows = "app_windows";
    public const string ApplyCodeAction = "apply_code_action";
    public const string BreakpointSet = "breakpoint_set";
    public const string Build = "build";
    public const string CodeActions = "code_actions";
    public const string Database = "database";
    public const string ContainerAction = "container_action";
    public const string ContainerExec = "container_exec";
    public const string Containers = "containers";
    public const string DebugAttach = "debug_attach";
    public const string DebugContinue = "debug_continue";
    public const string DebugEvaluate = "debug_evaluate";
    public const string DebugInput = "debug_input";
    public const string DebugPause = "debug_pause";
    public const string DebugStart = "debug_start";
    public const string DebugState = "debug_state";
    public const string DebugStep = "debug_step";
    public const string Definition = "definition";
    public const string Diagnostics = "diagnostics";
    public const string Edit = "edit";
    public const string EditorText = "editor_text";
    public const string FindInFiles = "find_in_files";
    public const string FindSymbol = "find_symbol";
    public const string Format = "format";
    public const string Hierarchy = "hierarchy";
    public const string HotReload = "hot_reload";
    public const string IdeAction = "ide_action";
    public const string IdeActions = "ide_actions";
    public const string Jdks = "jdks";
    public const string JavaImportStatus = "java_import_status";
    public const string LibraryAdd = "library_add";
    public const string LibrarySearch = "library_search";
    public const string LocalHistory = "local_history";
    public const string LocalHistoryLabel = "local_history_label";
    public const string LocalHistoryRevert = "local_history_revert";
    public const string Open = "open";
    public const string Outline = "outline";
    public const string Output = "output";
    public const string Profile = "profile";
    public const string ProjectStructure = "project_structure";
    public const string Refactor = "refactor";
    public const string Rename = "rename";
    public const string ReplaceInFiles = "replace_in_files";
    public const string RequestFullAccess = "request_full_access";
    public const string Run = "run";
    public const string SaveAll = "save_all";
    public const string Settings = "settings";
    public const string SettingsSet = "settings_set";
    public const string Stop = "stop";
    public const string SymbolInfo = "symbol_info";
    public const string TerminalRun = "terminal_run";
    public const string TestsList = "tests_list";
    public const string TestsRun = "tests_run";
    public const string Usages = "usages";
    public const string VcsCheckout = "vcs_checkout";
    public const string VcsCommit = "vcs_commit";
    public const string VcsLog = "vcs_log";
    public const string VcsResolve = "vcs_resolve";
    public const string VcsStash = "vcs_stash";
    public const string VcsStatus = "vcs_status";
    public const string Workspace = "workspace";

    /// <summary>The tools that mean something only beside a person, on their window (<c>--mcp-attach</c>): asking them for
    /// every tool at once. An agent's own Wayfarer (<c>--mcp</c>), which asks nobody, lists the rest.</summary>
    public static IReadOnlySet<string> AttachedOnly { get; } = new HashSet<string>(StringComparer.Ordinal) { RequestFullAccess };

    /// <summary>The parameters by which a call names a file or folder, whatever tool has them, each with whether a relative
    /// path is one: a module is a name too, so only a full path there is a place. The worktree they lie in is the one the call
    /// is answered about (<see cref="WorktreeRouter"/>); vcs_commit's lines name files as its keys.</summary>
    public static IReadOnlyDictionary<string, bool> Places { get; } = new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        ["path"] = true,
        ["paths"] = true,
        ["lines"] = true,
        ["within"] = true,
        ["directory"] = true,
        ["module"] = false,
        ["project"] = false,
    };

    /// <summary>The tools whose call is the open folder's whatever worktree a path it names lies in: open, which chooses what is
    /// open; the debugger's places, which are a debugged program's, built anywhere; and Local History, which the Wayfarer
    /// that saw a file's versions keeps.</summary>
    public static IReadOnlySet<string> OfTheOpenFolder { get; } =
        new HashSet<string>(StringComparer.Ordinal) { Open, BreakpointSet, DebugContinue, LocalHistory, LocalHistoryRevert };

    /// <summary>The tools whose answer is of no folder's code: a program's that runs, an app's shown, a database's, a
    /// repository of libraries', or Wayfarer's own.</summary>
    public static IReadOnlySet<string> OfNoFolder { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Open, RequestFullAccess, SaveAll, Settings, SettingsSet, IdeActions, Output, Stop, Database, LibrarySearch, Containers, ContainerExec, ContainerAction,
        AppWindows, AppScreenshot, AppTree, AppClick, AppType, AppKey, AppScroll,
        DebugAttach, DebugState, DebugContinue, DebugStep, DebugPause, DebugInput, DebugEvaluate,
    };

    /// <summary>How a call of <paramref name="tool"/> is made about another worktree of the open folder's repository, or that
    /// none is, for an agent whose call named no place.</summary>
    public static string HowToName(Tool tool)
    {
        string[] takes = OfTheOpenFolder.Contains(tool.Name) || JsonMembers.Object(tool.InputSchema, "properties") is not { } parameters ? []
            : [.. ((string[])["path", "paths", "directory", "module", "within"]).Where(name => parameters.TryGetProperty(name, out _))];
        return takes.Length == 0 ? $"{tool.Name} works in the open folder alone."
            : $"For one, give {string.Join(" or ", takes)} as a full path in it.";
    }

    /// <summary>The IDE's actions a tool does for an agent, each with that tool, so an agent has one way to do each thing:
    /// ide_action refuses them naming the tool, and ide_actions leaves them out. The tool takes a path, a name or a place
    /// where the action takes the person's caret, tab or chosen row, and answers what it came to. Only the actions the window
    /// declares: hierarchy does Go to Implementation, Call Hierarchy and Type Hierarchy, and the refactorings are refactor's
    /// and code_actions' alone.
    /// Go to Declaration stays ide_action's: it goes from an FXML or form file to its controller, where definition reads
    /// Java and Kotlin alone.</summary>
    public static IReadOnlyDictionary<string, string> Covered { get; } = Covering(
        (Build, [AppActions.Build, EditorActions.BuildModule, EditorActions.Rebuild, EditorActions.Clean, EditorActions.Package]),
        (Run, [AppActions.RunProgram]),
        (DebugStart, [AppActions.Debug]),
        (Profile, [AppActions.Profile, AppActions.AttachProfiler, AppActions.ProfileHere, AppActions.MemorySnapshot]),
        (Stop, [AppActions.Stop]),
        (SaveAll, [AppActions.SaveAll]),
        (Format, [AppActions.Reformat]),
        (Rename, [AppActions.Rename]),
        (Usages, [AppActions.FindUsages]),
        (Hierarchy, [AppActions.GoToImplementation, AppActions.CallHierarchy, AppActions.TypeHierarchy]),
        (SymbolInfo, [AppActions.QuickDocumentation]),
        (FindSymbol, [AppActions.GoToSymbol]),
        (Outline, [AppActions.FileStructure]),
        (FindInFiles, [AppActions.FindInFiles]),
        (ReplaceInFiles, [AppActions.ReplaceInFiles]),
        (Open, [AppActions.OpenFolder, AppActions.OpenFile]),
        (BreakpointSet, [AppActions.ToggleBreakpoint]),
        (DebugContinue, [AppActions.Resume, AppActions.RunToCursor, AppActions.ForceRunToCursor]),
        (DebugPause, [AppActions.Pause]),
        (DebugStep, [AppActions.StepOver, AppActions.StepInto, AppActions.StepOut, AppActions.ForceStepInto,
            AppActions.ForceStepOver, AppActions.SmartStepInto, AppActions.DropFrame]),
        (DebugEvaluate, [AppActions.Evaluate, AppActions.QuickEvaluate]),
        (DebugAttach, [AppActions.AttachToProcess]),
        (VcsCommit, [AppActions.Commit]),
        (VcsStash, [AppActions.Stash, AppActions.Unstash]),
        (LocalHistoryLabel, [AppActions.PutLabel]),
        (ContainerAction, [AppActions.ContainerStart, AppActions.ContainerStop, AppActions.ContainerRestart, AppActions.ContainerRemove]),
        (SettingsSet, [AppActions.ShowSettings]));

    private static Dictionary<string, string> Covering(params (string Tool, string[] Actions)[] tools) =>
        tools.SelectMany(tool => tool.Actions.Select(action => (Action: action, tool.Tool))).ToDictionary(c => c.Action, c => c.Tool, StringComparer.Ordinal);

    /// <summary>The tools a window whose folder is not trusted refuses, each with why: those that run the open folder's code,
    /// its Maven or Gradle wrapper first (build it, run, debug or test its programs, apply Hot Reload, run a command in its
    /// terminal or in a container, act on a container, add a library to its build, <see cref="Refusals.Untrusted"/>). library_search asks Maven Central alone, so
    /// it stays allowed.</summary>
    public static IReadOnlyDictionary<string, string> Untrusted { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Build] = Refusals.Untrusted,
        [Run] = Refusals.Untrusted,
        [DebugStart] = Refusals.Untrusted,
        [DebugAttach] = Refusals.Untrusted,
        [Profile] = Refusals.Untrusted,
        [TestsRun] = Refusals.Untrusted,
        [HotReload] = Refusals.Untrusted,
        [TerminalRun] = Refusals.Untrusted,
        [ContainerExec] = Refusals.Untrusted,
        [ContainerAction] = Refusals.Untrusted,
        [LibraryAdd] = Refusals.Untrusted,
    };
}
