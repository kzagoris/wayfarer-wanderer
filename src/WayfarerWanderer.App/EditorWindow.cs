using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow : Window
{
    private int workspaceRequest;
    /// <summary>The keymap in force (Settings' Keymap page), which the editor and the window's actions follow.</summary>
    private Keymap keys = AppActions.Keymap();
    public CodeEditor Editor { get; } = new();
    public BreakpointColumn Breakpoints { get; }
    public EditorActions Actions { get; }
    private BuildToolWindow? buildTool;
    private TestToolWindow? testsTool;
    private DebugToolWindow? debugTool;
    private ProblemsToolWindow? problemsTool;
    private FindToolWindow? findTool;

    public BuildToolWindow BuildTool => buildTool ?? (BuildToolWindow)ToolDock[ToolWindowIds.Build].Content;
    public TestToolWindow TestsTool => testsTool ?? (TestToolWindow)ToolDock[ToolWindowIds.Tests].Content;
    public DebugToolWindow DebugTool => debugTool ?? (DebugToolWindow)ToolDock[ToolWindowIds.Debug].Content;
    public ProblemsToolWindow ProblemsTool => problemsTool ?? (ProblemsToolWindow)ToolDock[ToolWindowIds.Problems].Content;
    public FindToolWindow FindTool => findTool ?? (FindToolWindow)ToolDock[ToolWindowIds.Find].Content;
    /// <summary>The open folder's files, its modules and source roots marked: the Project tool window, at the left.</summary>
    public ExplorerView Explorer { get; } = new();
    /// <summary>The tool windows' dock, around the editor: Build, Tests and Debug start at the bottom.</summary>
    public DockHost ToolDock { get; } = new();
    public ProjectSession? Session
    {
        get => session;
        private set
        {
            // What the folder watcher heard and has not told yet is the folder's going, not the next one's.
            if (session != value)
            {
                TellHistory();
            }
            session = value;
        }
    }

    private ProjectSession? session;
    public Border TrustBanner { get; }
    /// <summary>The cards over the bottom-right corner telling of what wants settling: a missing JDK or language server, a
    /// failed import.</summary>
    public NoticeStack Notices { get; } = new();

    public EditorWindow(TextDocument? document) : this(document, null)
    {
    }

    internal EditorWindow(TextDocument? document, Shell.Settings.SettingsStore? settings)
    {
        ownSettings = settings;
        Title = "Wayfarer Wanderer";
        Width = 860;
        Height = 540;
        RestorePlacement();
        Editor.Keymap = keys;
        if (document != null)
            Editor.Document = document;
        Editor.IsVisible = document != null;

        Breakpoints = new BreakpointColumn(ToggleClickedLine);
        Actions = new EditorActions(() => Editor.IsVisible, ToggleCurrentBreakpoint,
            () => new ActionContext(Editor, FocusManager?.GetFocusedElement()), () => keys);
        AddGutter();

        AddProjectActions();
        AddSemanticActions();
        AddVcs();
        AddWelcome();
        AddTrust();
        AddMainMenuActions();
        TrustBanner = TrustWorkspaceBanner();
        AddNavigation();
        AddClipboardHistory();
        AddRunAnything();
        AddReportProblem();
        AddWhatsNew();
        AddSwitcher();
        AddDeclarations();
        AddUsages();
        AddQuickDocumentation();
        AddProblemNavigation();
        AddEditedLineHold();
        AddQuickFixes();
        AddReformat();
        AddReadAsText();
        AddActiveEditor();
        AddFrameActions();
        AddFindInFiles();
        AddAccessibility();
        AddToolWindows(new Grid { Children = { EditorWithBar(), Welcome } });
        AddExplorerActions();
        AddGitIgnoreActions();
        AddAgents();
        DockPanel.SetDock(TrustBanner, Dock.Top);
        DockPanel.SetDock(asking, Dock.Top);
        Control bar = Toolbar();
        DockPanel.SetDock(bar, Dock.Top);
        AddMissingJdkNotices();
        AddHelperMemoryNotices();
        Notices.Add(MissingLanguageServerBanner());
        Notices.Add(JavaAdviceNotice());
        frame = new DockPanel { Children = { bar, TrustBanner, asking, StatusLine(), new Panel { Children = { ToolDock, Notices } } } };
        Content = new Panel { Children = { frame, searchLayer } };
        // A chord's second keystroke completing a window action (Ctrl+K, Ctrl+Right: Next Split in VS Code's keymap), which
        // the editor's own keys resolve but cannot run and the window's single keystrokes never see whole.
        AddHandler(KeyDownEvent, RunChord, RoutingStrategies.Bubble, handledEventsToo: true);
        // An editing action's keys (the clipboard's, Undo) are the editor's or a text box's where one has them; elsewhere
        // they run nothing, as a menu item for them would run them in the editor.
        KeyDown += (_, e) => e.Handled = FirstStart is null && keys.ActionFor(new Shortcut(Keystroke.From(e))) is { } pressed
            && Actions.Registry[pressed] is { InEditor: false } && Actions.TryExecute(pressed);
        Opened += (_, _) => Editor.Focus();
        Closing += (_, _) => KeepPlacement();
        Closing += CloseSession;
        Closed += (_, _) => ForgetAllLanguages();
    }

    /// <summary>The window's chords, followed as every key is pressed wherever the keys are.</summary>
    private readonly KeymapDispatcher chords = new(AppActions.Keymap());

    /// <summary>Runs the window action a chord completes, unless what has the keys took the second keystroke itself (an
    /// editor's chord, Ctrl+K, Ctrl+C).</summary>
    private void RunChord(object? sender, KeyEventArgs e)
    {
        if (FirstStart is not null)
        {
            return;
        }
        chords.Keymap = keys;
        bool second = chords.IsPending;
        string? action = chords.Press(e, out _, out _);
        if (second && !e.Handled && action is not null && Actions.Registry[action] is { InEditor: false })
        {
            e.Handled = Actions.TryExecute(action);
        }
    }

    private void RestorePlacement()
    {
        if (EditorApplication.State?.Placement.Value is not { } place || !place.KeepsPlace())
        {
            return;
        }
        Width = place.Width;
        Height = place.Height;
        Position = new Avalonia.PixelPoint(place.X, place.Y);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (place.State is WindowState.Maximized or WindowState.FullScreen)
        {
            WindowState = place.State;
        }
    }

    private void KeepPlacement()
    {
        if (EditorApplication.State is not { } state)
        {
            return;
        }
        Shell.State.WindowPlacementState kept = state.Placement.Value;
        bool normal = WindowState == WindowState.Normal;
        double width = normal && Bounds.Width > 0 ? Bounds.Width : kept.KeepsPlace() ? kept.Width : Width;
        double height = normal && Bounds.Height > 0 ? Bounds.Height : kept.KeepsPlace() ? kept.Height : Height;
        state.Placement.Set(new Shell.State.WindowPlacementState
        {
            X = normal ? Position.X : kept.X,
            Y = normal ? Position.Y : kept.Y,
            Width = width,
            Height = height,
            State = WindowState is WindowState.Maximized or WindowState.FullScreen ? WindowState : WindowState.Normal,
        }.Clamped());
    }

    /// <summary>Find Action: every action by name, the ones that cannot run where the keys were greyed, run by Enter.</summary>
    public void OpenFindAction() => ShowFindAction();

    /// <summary>The last folder's opening, done once its import, language servers' start and Git's read are, however it went:
    /// what an agent's call waits for before it answers of the folder.</summary>
    public Task WorkspaceOpened { get; private set; } = Task.CompletedTask;

    /// <summary>Opens <paramref name="root"/> in place of the folder open. <paramref name="opener"/> is the agent whose own
    /// open it is, which stays let in on it (the person's opens pass none): passed with this open alone, so an open the
    /// person makes meanwhile shuts it out as any other. An agent's open is refused where a file open has unsaved changes,
    /// which the tabs' closing would lose, and given up with <paramref name="cancellationToken"/> before anything changes.</summary>
    public async Task OpenWorkspaceAsync(string root, CancellationToken cancellationToken = default, Mcp.AgentConnection? opener = null)
    {
        if (opener is not null)
        {
            // Checked right where the move commits synchronously below: no await stands between these guards and
            // ResetOpenDocuments or installing the new session.
            cancellationToken.ThrowIfCancellationRequested();
            if (UnsavedForAgent(root) is { } unsaved)
            {
                throw new InvalidOperationException(unsaved);
            }
        }
        TaskCompletionSource opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WorkspaceOpened = opening.Task;
        async Task RunAsync()
        {
            try
            {
                await OpenWorkspaceCoreAsync(root, cancellationToken, opener);
            }
            finally
            {
                opening.TrySetResult();
            }
        }
        Task openingWork = RunAsync();
        if (opener is not null)
        {
            // Once committed synchronously in OpenWorkspaceCoreAsync, disconnecting the agent cancels its wait without
            // leaving the person's window half-opened.
            Shell.IdeErrors.Observe(openingWork);
            await openingWork.WaitAsync(cancellationToken);
            return;
        }
        await openingWork;
    }

    private async Task OpenWorkspaceCoreAsync(string root, CancellationToken cancellationToken, Mcp.AgentConnection? opener)
    {
        int request = ++workspaceRequest;
        ProjectSession? previous = Session;
        ResetSemanticSession();
        Breakpoints.Reset();
        ForgetPlaces();
        ResetOpenDocuments();
        FxmlPreviews.Restart();
        ComposePreviewer.Restart();
        findTool?.Reset();
        CloseInlineDiff();
        lastLaunchDebugs = null;
        ProjectSession opened = new(root, () => BuildTool, () => TestsTool, () => DebugTool, () => RunTool);
        Session = opened;
        opened.KeepMarks(KeptStateRoot, HistoryKeeping);
        BindBookmarks(opened);
        localHistoryView?.CloseAll();
        AgentsGoTo(root, opener);
        FollowImports(opened);
        // The folder is open at once: its name in the title and its files in the tree, while its model is imported.
        Title = $"Wayfarer Wanderer - {Path.GetFileName(Path.TrimEndingDirectorySeparator(root))}";
        UpdateToolbar();
        Remember(root);
        ShowWelcomeWhenEmpty();
        followed = null;
        Explorer.Load(root, opened.Snapshot);
        FollowInExplorer();
        FollowDebugSession(opened);
        BindSoundCues(opened);
        FollowFxmlBuilds(opened);
        // A build file changed and the folder was imported again: the tree shows the new model, or the kept one stale.
        opened.SnapshotChanged += () =>
        {
            if (Session != opened) return;
            Explorer.Update(opened.Snapshot);
            ShowMissingJdks();
            // The running language servers learn the new model; a failed import leaves them on the last good one.
            if (!opened.IsStale && opened.Snapshot is { } snapshot) ReloadLanguageModels(snapshot);
        };
        sessionWasTrusted = opened.IsTrusted;
        trustTransition = null;
        UpdateTrustBanner();
        ShowMissingJdks();
        if (previous is not null)
        {
            await previous.DisposeAsync();
        }
        if (request != workspaceRequest || closing) return;
        debugTool?.Reset();
        runTool?.Console.Reset();
        debugTool?.Console.Reset();
        // Git reads the folder while it is imported; the folder is open once both are done.
        Task git = OpenVcsAsync(root);
        if (opened.IsTrusted)
        {
            try
            {
                await opened.OpenAsync(opener is null ? cancellationToken : CancellationToken.None);
                ShowToolingJvmMissing(false);
                if (request == workspaceRequest && !closing) StartLanguageServers();
                if (request == workspaceRequest && !closing) RedrawFxmlPreview();
            }
            catch (OperationCanceledException) when (request != workspaceRequest || closing)
            {
                Shell.IdeErrors.Observe(git);
                return;
            }
            catch (Exception failure) when (ToolingJvmMissing(failure))
            {
                // No JVM to read the project with: the banner offers one, and the folder stays open without a model.
                ShowToolingJvmMissing(true);
            }
            catch (ProjectHostFailed)
            {
                // The import banner says why, with Try Again; the folder stays open without a model.
            }
        }
        await git;
        if (request != workspaceRequest || closing) return;
        Explorer.Update(opened.Snapshot);
        ShowMissingJdks();
        // A first start shows Build as the folder opens, unless a bottom window already is; after that the layout kept says
        // what is open.
        if (EditorApplication.State?.Layout.IsKept != true
            && !ToolDock.Windows.Any(w => w.IsShown && w.Anchor is ToolAnchor.BottomLeft or ToolAnchor.BottomRight))
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
        }
        UpdateToolbar();
        // The agents installed and not connected, offered once a trusted folder with projects is open.
        OfferAgents();
    }

    /// <summary>Puts the editor in the dock's centre, Project at its left, and Build, Tests and Debug at its bottom, each
    /// shown by its own action; the person's window opens on the layout kept last and keeps each change.</summary>
    private void AddToolWindows(Control center)
    {
        ToolDock.Center = center;
        ToolDock.Actions = Actions.Registry;
        ToolDock.Request = (id, context) =>
        {
            if (Actions.Registry.Run(id, context) is { } why)
            {
                StatusText = why;
                return false;
            }
            return true;
        };
        Explorer.FileOpened += (_, path) => OpenFromExplorer(path);
        AddErrorFiles();
        ToolDock.Add(new ToolWindow(ToolWindowIds.Explorer, "Project", IconKeys.Explorer, Explorer, ToolAnchor.LeftTop)
        {
            Action = AppActions.FocusExplorer,
            // The keys go to the rows, not the filter, as Passenger's Explorer takes them.
            Activate = () =>
            {
                ToolDock.Activate(ToolWindowIds.Explorer);
                Explorer.FocusRows();
            },
            Options = ExplorerOptions,
            HeaderAction = (AppActions.SelectOpenedFile, IconKeys.Locate, SelectOpenedFileTitle),
            // Opening every row would read every folder on disk, build output included: it closes them alone.
            CollapseAll = Explorer.Tree.CollapseAll,
            OpenAtFirst = true,
        });
        ToolDock.Add(new ToolWindow(ToolWindowIds.Build, "Build", IconKeys.Build, MakeBuildTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowBuild, ActionTitle = "Build Tool Window" });
        ToolDock.Add(new ToolWindow(ToolWindowIds.Tests, "Tests", IconKeys.Tests, MakeTestsTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowTests, ActionTitle = "Tests Tool Window" });
        ToolDock.Add(new ToolWindow(ToolWindowIds.Debug, "Debug", IconKeys.Debug, MakeDebugTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowDebug, ActionTitle = "Debug Tool Window" });
        AddRunAndDebugTools();
        AddTerminal();
        AddVcsToolWindows();
        AddBookmarksWindow();
        AddLocalHistory();
        AddStructureWindow();
        AddHierarchyWindow();
        ToolDock.Add(new ToolWindow(ToolWindowIds.Find, "Find", IconKeys.Search, MakeFindTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowFind, ActionTitle = "Find Tool Window" });
        ToolDock.Add(new ToolWindow(ToolWindowIds.Problems, "Problems", IconKeys.Problems, MakeProblemsTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowProblems, ActionTitle = "Problems Tool Window" });
        if (EditorApplication.State is { } state)
        {
            if (state.Layout.IsKept)
            {
                ToolDock.Apply(state.Layout.Value);
            }
            ToolDock.LayoutChanged += (_, _) => state.Layout.Set(ToolDock.Capture());
        }
        // The theme's layout as the dock's default, laid over what the person has not arranged, now and as it changes.
        EventHandler followTheme = (_, _) =>
        {
            ToolDock.UseDefault(Themes.Layout);
            FollowEditorTabs(SettingsKept.Effective);
            FollowToolDock(SettingsKept.Effective);
        };
        followTheme(null, EventArgs.Empty);
        Themes.LayoutChanged += followTheme;
        Closed += (_, _) => Themes.LayoutChanged -= followTheme;
    }

    private BuildToolWindow MakeBuildTool()
    {
        BuildToolWindow tool = buildTool = new BuildToolWindow();
        tool.LocationChosen += (_, location) =>
        {
            string path = location.Path;
            if (!Path.IsPathRooted(path) && Session?.Root is { Length: > 0 } root)
            {
                path = Path.Combine(root, path);
            }
            if (File.Exists(path))
            {
                NavigateTo(path, new TextPosition(Math.Max(0, location.Line - 1), Math.Max(0, location.Column - 1)));
            }
        };
        return tool;
    }

    private TestToolWindow MakeTestsTool()
    {
        TestToolWindow tool = testsTool = new TestToolWindow();
        tool.CaseChosen += (_, chosen) =>
        {
            if (chosen.SourcePath is { Length: > 0 } path && File.Exists(path))
            {
                NavigateTo(path, new TextPosition(Math.Max(0, (chosen.Line ?? 1) - 1), 0));
            }
        };
        return tool;
    }

    private FindToolWindow MakeFindTool()
    {
        FindToolWindow tool = findTool = new FindToolWindow();
        tool.MatchChosen += (_, match) => OpenSearchMatch(match);
        return tool;
    }

    private ProblemsToolWindow MakeProblemsTool()
    {
        ProblemsToolWindow tool = problemsTool = new ProblemsToolWindow();
        tool.ProblemChosen += (_, diagnostic) => NavigateTo(diagnostic.Path, new TextPosition(diagnostic.StartLine, diagnostic.StartColumn));
        if (workspaceDiagnostics.Count > 0)
        {
            tool.Update(workspaceDiagnostics.Values.SelectMany(d => d), Session?.Root);
        }
        return tool;
    }

    /// <summary>Applies Settings' tool-window appearance choices (stripe icons vs titled tabs; keep vs leave on close).</summary>
    private void FollowToolDock(Shell.Settings.AppSettings settings)
    {
        ToolDock.TitledTabs = settings.ToolWindowsAs() == ToolWindowLook.TitledTabs;
        ToolDock.ClosesOffStripe = settings.ClosedWindows() == ClosedToolWindows.LeaveStripe;
    }

    /// <summary>A file chosen in the Explorer, opened in the editor: a binary file has no text to show, so it stays as it was.</summary>
    private void OpenFromExplorer(string path)
    {
        try
        {
            OpenSource(path);
        }
        catch (InvalidDataException)
        {
            // A binary file: the editor keeps what it showed.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Report(error);
        }
    }

    private void ToggleClickedLine(int line)
    {
        Editor.GoTo(new TextPosition(line, 0));
        Actions.TryExecute(EditorActions.ToggleBreakpoint);
    }

    private void AddProjectActions()
    {
        AddBuildActions();
        Actions.Add(new EditorAction(EditorActions.RunTests, "Run Module Tests", () => Session is { IsRunning: false }, TestCurrent));
        Actions.Add(new EditorAction(EditorActions.Run, "Run",
            () => Session is { IsRunning: false } session && (!session.IsImporting || SelectedGradleRun() is null), RunCurrent));
        Actions.Add(new EditorAction(EditorActions.Debug, "Debug", () => Session is { IsRunning: false } && SelectedGradleRun() is null, DebugCurrent)
        {
            WhyNot = () => SelectedGradleRun() is null ? null : "Gradle task configurations support Run",
        });
        Actions.Add(new EditorAction(EditorActions.Stop, "Stop", () => Session is { IsRunning: true } or { IsImporting: true }, () =>
            UnawaitedWork.Observe(Session!.CancelAsync())));
        AddDebugAndFileActions();
        AddRunAndDebugActions();
        Actions.Add(new EditorAction(EditorActions.NewProject, "New Project…", () => true, () =>
            UnawaitedWork.Observe(new NewProjectAction().RunAsync(this))));
        Actions.Add(new EditorAction(EditorActions.ProjectStructure, "Project Structure…", () => Session is not null, () =>
            UnawaitedWork.Observe(ShowProjectStructureAsync())));
        AddLaunchJdkActions();
        AddHotReloadActions();
    }

    /// <summary>The module the open file is in, else the project's first.</summary>
    private JvmModule? CurrentModule() => OpenFileModule() ?? Session?.Snapshot?.Modules.FirstOrDefault();

    /// <summary>The module the open file is in, the innermost where modules nest; null with no file open or outside them.</summary>
    private JvmModule? OpenFileModule() =>
        Session?.Snapshot is { } snapshot && SourcePath is { } path
            ? snapshot.Modules
                .Where(module => PathNames.IsUnder(path, module.Root))
                .OrderByDescending(module => module.Root.Length)
                .FirstOrDefault()
            : null;

    private void TestCurrent()
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("run tests", "Run Tests", TestCurrent));
            return;
        }
        ToolDock.ShowBehind(ToolWindowIds.Tests);
        JvmModule? current = CurrentModule();
        JvmModule? module = current is not null && current.SourceRoots.Any(root => root.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin)
            ? current
            : Session?.Snapshot?.Modules.FirstOrDefault(candidate =>
                candidate.SourceRoots.Any(root => root.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin));
        if (module is not null)
        {
            if (SaveAllModified() is { } unsaved)
            {
                ToolDock.ShowBehind(ToolWindowIds.Build);
                BuildTool.Reset();
                BuildTool.AppendError(unsaved);
                return;
            }
            UnawaitedWork.Observe(Session!.TestAsync(new TestSelector(
                Session.Snapshot!.BuildSystem, module.Id, string.Empty)));
        }
    }

    private void RunCurrent()
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("run", "Run", RunCurrent));
            return;
        }
        if (SelectedGradleRun() is { } configuration)
        {
            RunBuild(session => RunGradleConfigurationAsync(session, configuration));
            return;
        }
        // The build's output goes to Build; the program's to the Run window's console, shown as it starts.
        ToolDock.ShowBehind(ToolWindowIds.Build);
        if (CurrentLaunch() is not null)
        {
            lastLaunchDebugs = false;
            UnawaitedWork.Observe(RunCurrentAsync());
        }
    }
}
