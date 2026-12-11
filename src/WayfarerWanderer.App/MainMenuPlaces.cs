using WayfarerWanderer.App.Shell;
using EditorKeys = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.App;

/// <summary>Where the main menu lists each of Wayfarer's actions, in one table: the registry gives an action its places
/// as it is added (<see cref="ActionRegistry.Places"/>), so the menus, Settings' Keymap page ("Main Menu | File") and
/// any later action read them alike. The menus follow IntelliJ IDEA's: File, Edit, View, Navigate, Code, Refactor, Build, Run,
/// Tests, Tools, Git, Window and Help, each a run of groups split by separators.</summary>
public static class MainMenuPlaces
{
    private static readonly Dictionary<string, MenuPlace[]> Table = new(StringComparer.Ordinal)
    {
        // File: making and opening projects (Recent Projects stands at 0, 4), the file, the settings, leaving.
        [EditorActions.NewProject] = [new("File", 0, 0)],
        [EditorActions.OpenWorkspace] = [new("File", 0, 1)],
        [EditorActions.OpenSource] = [new("File", 0, 2)],
        [AppActions.CloneRepository] = [new("File", 0, 3), new("Git", 3, 2)],
        [AppActions.CloseSolution] = [new("File", 0, 5)],
        [EditorActions.SaveSource] = [new("File", 1, 0)],
        [AppActions.SaveAll] = [new("File", 1, 1)],
        // File Properties (1, 2), as IntelliJ IDEA's: the status bar's widgets File Encoding, Line Separators (0, 1) and
        // File Indentation.
        [AppActions.FileEncoding] = [new("File/File Properties", 0, 0)],
        [AppActions.FileIndentation] = [new("File/File Properties", 0, 2)],
        [AppActions.LineSeparatorsCrlf] = [new("File/File Properties/Line Separators", 0, 0)],
        [AppActions.LineSeparatorsLf] = [new("File/File Properties/Line Separators", 0, 1)],
        [AppActions.LineSeparatorsCr] = [new("File/File Properties/Line Separators", 0, 2)],
        [AppActions.ShowSettings] = [new("File", 2, 0)],
        [EditorActions.ProjectStructure] = [new("File", 2, 1)],
        [AppActions.Exit] = [new("File", 3, 0)],

        // Edit: the editor's, or a text box's where one has the keys.
        [EditorKeys.Undo] = [new("Edit", 0, 0)],
        [EditorKeys.Redo] = [new("Edit", 0, 1)],
        [EditorKeys.Cut] = [new("Edit", 1, 0)],
        [EditorKeys.Copy] = [new("Edit", 1, 1)],
        [EditorKeys.Paste] = [new("Edit", 1, 2)],
        // Paste from History beside Paste, as IntelliJ IDEA's Paste Special lists it before Paste without Formatting.
        [AppActions.PasteFromHistory] = [new("Edit", 1, 3)],
        [EditorKeys.PasteAsPlainText] = [new("Edit", 1, 4)],
        [EditorKeys.SelectAll] = [new("Edit", 2, 0)],
        [EditorKeys.ToggleColumnMode] = [new("Edit", 2, 1)],
        // Edit's Find (3, 0), as IntelliJ IDEA's: the file shown's, then the folder's.
        [AppActions.Find] = [new("Edit/Find", 0, 0)],
        [AppActions.Replace] = [new("Edit/Find", 0, 1)],
        [AppActions.FindNext] = [new("Edit/Find", 0, 2)],
        [AppActions.FindPrevious] = [new("Edit/Find", 0, 3)],
        [AppActions.FindWordAtCaret] = [new("Edit/Find", 0, 4)],
        [AppActions.FindPreviousWordAtCaret] = [new("Edit/Find", 0, 5)],
        [AppActions.FindInSelection] = [new("Edit/Find", 0, 6)],
        [AppActions.IncrementalSearch] = [new("Edit/Find", 0, 7)],
        [AppActions.FindInFiles] = [new("Edit/Find", 1, 0)],
        [AppActions.ReplaceInFiles] = [new("Edit/Find", 1, 1)],

        // View: Tool Windows (0, 0) lists the dock's windows as it opens.
        [AppActions.ReadAsText] = [new("View", 1, 0)],
        [AppActions.QuickDocumentation] = [new("View", 1, 1)],
        // View's Active Editor (2, 0): the file shown's wrapping and whitespace, the editor's font size.
        [AppActions.SoftWrap] = [new("View/Active Editor", 0, 0)],
        [AppActions.ShowWhitespaces] = [new("View/Active Editor", 0, 1)],
        [AppActions.IncreaseFontSize] = [new("View/Active Editor", 1, 0)],
        [AppActions.DecreaseFontSize] = [new("View/Active Editor", 1, 1)],
        [AppActions.ResetFontSize] = [new("View/Active Editor", 1, 2)],
        // Each kind's preview turned on or off beside Active Editor, checked while its files show it.
        [AppActions.MarkdownPreview] = [new("View", 2, 1)],
        [AppActions.SvgPreview] = [new("View", 2, 2)],
        [AppActions.HtmlPreview] = [new("View", 2, 3)],
        // View's tool windows (3) and Appearance (4, 0): the whole window's scale, Full Screen.
        [AppActions.HideSideWindows] = [new("View", 3, 0)],
        [AppActions.HideAllToolWindows] = [new("View", 3, 1)],
        [AppActions.MaximizeToolWindow] = [new("View", 3, 2)],
        [AppActions.RestoreDefaultLayout] = [new("View", 3, 3)],
        [AppActions.LastToolWindow] = [new("View", 3, 4)],
        [AppActions.CloseToolTab] = [new("View", 3, 5)],
        [AppActions.FullScreen] = [new("View/Appearance", 0, 0)],
        [AppActions.ZoomIn] = [new("View/Appearance", 1, 0)],
        [AppActions.ZoomOut] = [new("View/Appearance", 1, 1)],
        [AppActions.ResetZoom] = [new("View/Appearance", 1, 2)],

        // Navigate: Back and Forward, the Go to popups, the recent files.
        [AppActions.Back] = [new("Navigate", 0, 0)],
        [AppActions.Forward] = [new("Navigate", 0, 1)],
        [AppActions.GoToEverything] = [new("Navigate", 1, 0)],
        [AppActions.GoToFile] = [new("Navigate", 1, 1)],
        [AppActions.GoToSymbol] = [new("Navigate", 1, 2)],
        [AppActions.GoToLine] = [new("Navigate", 1, 3)],
        [AppActions.FileStructure] = [new("Navigate", 1, 4)],
        [AppActions.JumpToNavigationBar] = [new("Navigate", 1, 5)],
        [AppActions.GoToDeclaration] = [new("Navigate", 2, 0)],
        [AppActions.GoToImplementation] = [new("Navigate", 2, 1)],
        [AppActions.FindUsages] = [new("Navigate", 2, 2)],
        // The hierarchies, as IntelliJ IDEA's Navigate lists them: Type Hierarchy, then Call Hierarchy.
        [AppActions.TypeHierarchy] = [new("Navigate", 2, 3)],
        [AppActions.CallHierarchy] = [new("Navigate", 2, 4)],
        [AppActions.GoToContainingDeclaration] = [new("Navigate", 2, 5)],
        [AppActions.GoToTest] = [new("Navigate", 2, 6)],
        [AppActions.NextOccurrence] = [new("Navigate", 2, 7)],
        [AppActions.PreviousOccurrence] = [new("Navigate", 2, 8)],
        [AppActions.ShowFilePath] = [new("Navigate", 2, 9)],
        [AppActions.RecentFiles] = [new("Navigate", 3, 0)],
        [AppActions.RecentLocations] = [new("Navigate", 3, 1)],
        [AppActions.RecentChangedFiles] = [new("Navigate", 3, 2)],
        [AppActions.NextError] = [new("Navigate", 4, 0)],
        [AppActions.PreviousError] = [new("Navigate", 4, 1)],
        // Bookmarks (5, 0), as Rider's: Toggle Bookmark, Next and Previous Bookmark, the Bookmarks window.
        [AppActions.ToggleBookmark] = [new("Navigate/Bookmarks", 0, 0)],
        [AppActions.NextBookmark] = [new("Navigate/Bookmarks", 0, 1)],
        [AppActions.PreviousBookmark] = [new("Navigate/Bookmarks", 0, 2)],
        [AppActions.ShowBookmarks] = [new("Navigate/Bookmarks", 0, 3)],

        // Code and Refactor: the language servers'.
        [EditorWindow.CompleteAction] = [new("Code", 0, 0)],
        [AppActions.QuickFix] = [new("Code", 0, 1)],
        // Code's Generate (1, 0): IntelliJ's Generate list, Form main() first.
        [AppActions.GenerateFormMain] = [new("Code/Generate", 0, 0)],
        // Code's structural moves (1, 2–…): by the code's structure, as IntelliJ IDEA lists its moves.
        [AppActions.MethodUp] = [new("Code", 1, 2)],
        [AppActions.MethodDown] = [new("Code", 1, 3)],
        [AppActions.CodeBlockStart] = [new("Code", 1, 4)],
        [AppActions.CodeBlockEnd] = [new("Code", 1, 5)],
        [AppActions.CodeBlockStartWithSelection] = [new("Code", 1, 6)],
        [AppActions.CodeBlockEndWithSelection] = [new("Code", 1, 7)],
        [AppActions.SelectContainingDeclaration] = [new("Code", 1, 8)],
        [AppActions.MoveStatementUp] = [new("Code", 1, 9)],
        [AppActions.MoveStatementDown] = [new("Code", 1, 10)],
        [AppActions.MoveElementLeft] = [new("Code", 1, 11)],
        [AppActions.MoveElementRight] = [new("Code", 1, 12)],
        [AppActions.Unwrap] = [new("Code", 1, 13)],
        [AppActions.AutoIndentLines] = [new("Code", 1, 14)],
        [AppActions.CopyReference] = [new("Code", 1, 15)],
        [AppActions.SurroundWith] = [new("Code", 1, 16)],
        // Code's Reformat Code, after Folding, as IntelliJ IDEA lists it.
        [AppActions.Reformat] = [new("Code", 4, 0)],
        // Code's Folding (3, 0), its levels' submenus at (0, 3) and (0, 4).
        [EditorKeys.Unfold] = [new("Code/Folding", 0, 0)],
        [EditorKeys.UnfoldAll] = [new("Code/Folding", 0, 1)],
        [EditorKeys.UnfoldRecursively] = [new("Code/Folding", 0, 2)],
        [EditorKeys.Fold] = [new("Code/Folding", 1, 0)],
        [EditorKeys.FoldToDefinitions] = [new("Code/Folding", 1, 1)],
        [EditorKeys.FoldAll] = [new("Code/Folding", 1, 2)],
        [EditorKeys.FoldRecursively] = [new("Code/Folding", 1, 3)],
        [EditorKeys.UnfoldDocComments] = [new("Code/Folding", 2, 0)],
        [EditorKeys.FoldDocComments] = [new("Code/Folding", 2, 1)],
        [EditorKeys.ToggleFold] = [new("Code/Folding", 3, 0)],
        [AppActions.CollapseBlock] = [new("Code/Folding", 3, 1)],
        [AppActions.CollapseSelection] = [new("Code/Folding", 3, 2)],
        [EditorKeys.UnfoldToLevel1] = [new("Code/Folding/Expand to Level", 0, 0)],
        [EditorKeys.UnfoldToLevel2] = [new("Code/Folding/Expand to Level", 0, 1)],
        [EditorKeys.UnfoldToLevel3] = [new("Code/Folding/Expand to Level", 0, 2)],
        [EditorKeys.UnfoldToLevel4] = [new("Code/Folding/Expand to Level", 0, 3)],
        [EditorKeys.UnfoldToLevel5] = [new("Code/Folding/Expand to Level", 0, 4)],
        [EditorKeys.UnfoldAllToLevel1] = [new("Code/Folding/Expand All to Level", 0, 0)],
        [EditorKeys.UnfoldAllToLevel2] = [new("Code/Folding/Expand All to Level", 0, 1)],
        [EditorKeys.UnfoldAllToLevel3] = [new("Code/Folding/Expand All to Level", 0, 2)],
        [EditorKeys.UnfoldAllToLevel4] = [new("Code/Folding/Expand All to Level", 0, 3)],
        [EditorKeys.UnfoldAllToLevel5] = [new("Code/Folding/Expand All to Level", 0, 4)],
        [EditorWindow.RenameAction] = [new("Refactor", 0, 0)],
        [EditorWindow.UndoRenameAction] = [new("Refactor", 0, 1)],

        // Build: the project and the open file's module, then packaging, then the build tool's own.
        [EditorActions.Build] = [new("Build", 0, 0)],
        [EditorActions.BuildModule] = [new("Build", 0, 1)],
        [EditorActions.Rebuild] = [new("Build", 0, 2)],
        [EditorActions.Clean] = [new("Build", 0, 3)],
        [EditorActions.Package] = [new("Build", 1, 0)],
        [EditorActions.ReloadProject] = [new("Build", 2, 0)],
        [EditorActions.ExecuteBuildTask] = [new("Build", 2, 1)],

        // Run: starting and stopping, stepping, breakpoints, the run's JDK.
        [EditorActions.Run] = [new("Run", 0, 0)],
        [EditorActions.Debug] = [new("Run", 0, 1)],
        [EditorActions.Stop] = [new("Run", 0, 2)],
        [EditorActions.Rerun] = [new("Run", 0, 3)],
        [EditorActions.RunWithHotReload] = [new("Run", 0, 4)],
        [EditorActions.DebugAttach] = [new("Run", 0, 5)],
        [AppActions.RunAnything] = [new("Run", 0, 6)],
        [EditorActions.Continue] = [new("Run", 1, 0)],
        [EditorActions.Pause] = [new("Run", 1, 1)],
        [EditorActions.StepOver] = [new("Run", 1, 2)],
        [EditorActions.StepInto] = [new("Run", 1, 3)],
        [EditorActions.StepOut] = [new("Run", 1, 4)],
        [AppActions.Evaluate] = [new("Run", 2, 0)],
        [AppActions.QuickEvaluate] = [new("Run", 2, 1)],
        [AppActions.AddToWatches] = [new("Run", 2, 2)],
        [EditorActions.ToggleBreakpoint] = [new("Run", 3, 0)],
        [EditorActions.ChooseRunJdk] = [new("Run", 4, 0)],
        [EditorActions.EditVmOptions] = [new("Run", 4, 1)],

        [EditorActions.RunTests] = [new("Tests", 0, 0)],

        [AppActions.NewTerminalSession] = [new("Tools", 0, 0)],

        // Git: sharing, shelving, the file's changes, the repository itself.
        [AppActions.Commit] = [new("Git", 0, 0)],
        [AppActions.Push] = [new("Git", 0, 1)],
        [AppActions.PushTo] = [new("Git", 0, 2)],
        [AppActions.UpdateProject] = [new("Git", 0, 3)],
        [AppActions.Fetch] = [new("Git", 0, 4)],
        [AppActions.UpdateSubmodules] = [new("Git", 0, 5)],
        [AppActions.Branches] = [new("Git", 0, 6)],
        [AppActions.NewTag] = [new("Git", 0, 7)],
        [AppActions.NewWorktree] = [new("Git", 0, 8)],
        [AppActions.Worktrees] = [new("Git", 0, 9)],
        [AppActions.Stash] = [new("Git", 1, 0)],
        [AppActions.Unstash] = [new("Git", 1, 1)],
        [AppActions.ShowDiff] = [new("Git", 2, 0)],
        [AppActions.Annotate] = [new("Git", 2, 1)],
        [AppActions.RollbackLines] = [new("Git", 2, 2)],
        [AppActions.NextChange] = [new("Git", 2, 3)],
        [AppActions.PreviousChange] = [new("Git", 2, 4)],
        [AppActions.ResolveConflicts] = [new("Git", 2, 5)],
        [AppActions.Stage] = [new("Git", 2, 6)],
        [AppActions.Unstage] = [new("Git", 2, 7)],
        [AppActions.AddToGitIgnore] = [new("Git", 2, 8)],
        [AppActions.GoToIgnoringLine] = [new("Git", 2, 9)],
        [AppActions.GetFromBranch] = [new("Git", 2, 10)],
        [AppActions.ManageRemotes] = [new("Git", 3, 0)],
        [AppActions.CreateRepository] = [new("Git", 3, 1)],
        [AppActions.CommitSigning] = [new("Git", 3, 2)],

        // Window: Editor Tabs (1, 0), as IntelliJ IDEA's, the tabs of the split worked in and the splits; then the tab moved
        // to the split beside it.
        [AppActions.NextTab] = [new("Window/Editor Tabs", 0, 0)],
        [AppActions.PreviousTab] = [new("Window/Editor Tabs", 0, 1)],
        [AppActions.PinTab] = [new("Window/Editor Tabs", 0, 2)],
        [AppActions.CloseTab] = [new("Window/Editor Tabs", 1, 0)],
        [AppActions.CloseOtherTabs] = [new("Window/Editor Tabs", 1, 1)],
        [AppActions.CloseAllTabs] = [new("Window/Editor Tabs", 1, 2)],
        [AppActions.CloseUnpinned] = [new("Window/Editor Tabs", 1, 3)],
        [AppActions.CloseTabsLeft] = [new("Window/Editor Tabs", 1, 4)],
        [AppActions.CloseTabsRight] = [new("Window/Editor Tabs", 1, 5)],
        [AppActions.ReopenClosedTab] = [new("Window/Editor Tabs", 2, 0)],
        [AppActions.SplitRight] = [new("Window/Editor Tabs", 2, 1)],
        [AppActions.SplitDown] = [new("Window/Editor Tabs", 2, 2)],
        [AppActions.Unsplit] = [new("Window/Editor Tabs", 2, 3)],
        [AppActions.UnsplitAll] = [new("Window/Editor Tabs", 2, 4)],
        [AppActions.NextSplit] = [new("Window/Editor Tabs", 2, 5)],
        [AppActions.PreviousSplit] = [new("Window/Editor Tabs", 2, 6)],
        [AppActions.MoveToOppositeGroup] = [new("Window", 2, 0)],

        [AppActions.CheckForUpdates] = [new("Help", 1, 0)],
        [AppActions.RestartToUpdate] = [new("Help", 1, 1)],
        // The running version's notes, after the update that brought it.
        [AppActions.WhatsNew] = [new("Help", 1, 2)],
        [AppActions.FindAction] = [new("Help", 0, 0)],
        [AppActions.ReportProblem] = [new("Help", 0, 1)],
        [AppActions.About] = [new("Help", 2, 0)],
    };

    /// <summary>Where the main menu lists an action; nowhere for one the table does not name.</summary>
    public static IReadOnlyList<MenuPlace> Of(string id) => Table.TryGetValue(id, out MenuPlace[]? places) ? places : [];
}
