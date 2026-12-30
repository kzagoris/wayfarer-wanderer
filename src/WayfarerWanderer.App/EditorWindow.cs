using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow : Window
{
    private int workspaceRequest;
    /// <summary>The keymap in force (Settings' Keymap page), which the editor and the window's actions follow.</summary>
    private Keymap keys = AppActions.Keymap();

    /// <summary>The editor of the split worked in, one of its own for as long as the split stands: another as another split
    /// is worked in, so what outlives a press, a key or an answer waited for keeps the editor it began with.</summary>
    public CodeEditor Editor => splits.Active.Editor;

    /// <summary>The breakpoints column of the split worked in.</summary>
    public BreakpointColumn Breakpoints => splits.Active.Breakpoints;

    /// <summary>The window's breakpoints, which every split's column draws.</summary>
    private readonly BreakpointMarks breakpointMarks = new();
    public EditorActions Actions { get; }
    private BuildToolWindow? buildTool;
    private TestToolWindow? testsTool;
    private ProblemsToolWindow? problemsTool;
    private FindToolWindow? findTool;

    public BuildToolWindow BuildTool => buildTool ?? (BuildToolWindow)ToolDock[ToolWindowIds.Build].Content;
    public TestToolWindow TestsTool => testsTool ?? (TestToolWindow)ToolDock[ToolWindowIds.Tests].Content;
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
                LinkedBuilds?.Dispose();
                LinkedBuilds = null;
            }
            bool another = session != value;
            session = value;
            FollowWorktreeHold(value);
            if (another)
            {
                ShowCoverageOf(value);
            }
        }
    }

    private ProjectSession? session;
    public Border TrustBanner { get; }
    /// <summary>The cards over the bottom-right corner telling of what wants settling: a missing JDK or language server, a
    /// failed import.</summary>
    public NoticeStack Notices { get; } = new();

    /// <summary>Makes the importers, one an owner, in place of the JVM project host's, in headless tests.</summary>
    internal Func<IWorkspaceImporter>? WorkspaceImporter { get; set; }

    /// <summary>For tests: the file the folder's model is kept in, and its links beside; the one in the IDE's state when null.</summary>
    internal string? WorkspaceCache { get; set; }

    public EditorWindow(TextDocument? document) : this(document, null)
    {
    }

    internal EditorWindow(TextDocument? document, Shell.Settings.SettingsStore? settings)
    {
        ownSettings = settings;
        splits = new EditorSplits(NewGroup());
        AddEditorHooks();
        Title = "Wayfarer Wanderer";
        Width = 860;
        Height = 540;
        Opened += (_, _) => placementOpened = true;
        AddLeaving();
        RestorePlacement();
        if (document != null)
            Editor.Document = document;
        Editor.IsVisible = document != null;

        Actions = new EditorActions(() => Editor.IsVisible, ToggleCurrentBreakpoint,
            () => new ActionContext(Editor, FocusManager?.GetFocusedElement()), () => keys);
        AddGutter();

        AddProjectActions();
        AddSemanticActions();
        AddVcs();
        AddWelcome();
        AcceptDrops();
        AddAutosave();
        AddTrust();
        AddMainMenuActions();
        TrustBanner = TrustWorkspaceBanner();
        AddNavigation();
        AddClipboardHistory();
        AddRunAnything();
        AddShellRunActions();
        AddReportProblem();
        AddWhatsNew();
        AddSwitcher();
        AddDeclarations();
        AddUsages();
        AddRelatedSymbols();
        AddSelectionActions();
        AddSignposts();
        AddQuickDocumentation();
        AddProblemNavigation();
        AddRefreshProblems();
        AddEditedLineHold();
        AddQuickFixes();
        AddLightBulb();
        AddRefactorings();
        AddDialogRefactorings();
        AddReformat();
        AddCodeStructure();
        AddTemplates();
        AddContextMenus();
        AddReadAsText();
        AddActiveEditor();
        AddFrameActions();
        AddFindInFiles();
        AddAccessibility();
        AddToolWindows(new Grid { Children = { EditorWithBar(), Welcome } });
        AddRegions();
        AddRelated();
        AddExplorerActions();
        AddGitIgnoreActions();
        AddAgents();
        DockPanel.SetDock(TrustBanner, Dock.Top);
        DockPanel.SetDock(UnsavedTextBanner, Dock.Top);
        DockPanel.SetDock(GoneBanner, Dock.Top);
        DockPanel.SetDock(asking, Dock.Top);
        Control bar = Toolbar();
        DockPanel.SetDock(bar, Dock.Top);
        AddMissingJdkNotices();
        AddHelperMemoryNotices();
        Notices.Add(MissingLanguageServerBanner());
        Notices.Add(JavaAdviceNotice());
        Notices.Add(GeneratedSourcesNotice());
        Notices.Add(MakeGradleRunsNotice());
        Notices.Add(MakeKeptFilesNotice());
        frame = new DockPanel { Children = { bar, TrustBanner, UnsavedTextBanner, GoneBanner, asking, StatusLine(), new Panel { Children = { ToolDock, Notices } } } };
        Panel root = new() { Children = { frame, searchLayer } };
        Content = root;
        Announcer = new Announcer(this, root);
        // A chord's second keystroke completing a window action (Ctrl+K, Ctrl+Right: Next Split in VS Code's keymap), which
        // the editor's own keys resolve but cannot run and the window's single keystrokes never see whole.
        AddHandler(KeyDownEvent, RunChord, RoutingStrategies.Bubble, handledEventsToo: true);
        // Undo and Redo by their keys in the editor reach the last multi-file command first, asked.
        AddHandler(KeyDownEvent, HearUndoKeys, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, HearDatabaseKeys, RoutingStrategies.Tunnel);
        // An editing action's keys (the clipboard's, Undo) are the editor's or a text box's where one has them; elsewhere
        // they run nothing, as a menu item for them would run them in the editor. Release notes scroll on the editor's moves.
        KeyDown += (_, e) =>
        {
            if (MenuKeys.Asks(e) && keys.ActionFor(new Shortcut(Keystroke.From(e))) is null or AppActions.ShowContextMenu)
            {
                MenuKeys.Press(e);
                return;
            }
            if (FirstStart is not null || keys.ActionFor(new Shortcut(Keystroke.From(e))) is not { } pressed)
            {
                return;
            }
            if (WhatsNewShown is { IsKeyboardFocusWithin: true } notesView && notesView.Move(pressed))
            {
                e.Handled = true;
                return;
            }
            e.Handled = Actions.Registry[pressed] is { InEditor: false } && Actions.TryExecute(pressed);
        };
        Opened += (_, _) => FocusEditor();
        Closing += (_, _) => KeepPlacement();
        Closing += CloseSession;
        foldCapture.Tick += (_, _) => CapturePendingFolds();
        Closed += (_, _) => breakpointMarks.Model.Flush();
        Closed += (_, _) => IdeErrors.SayRepeats();
        Closed += (_, _) => foldCapture.Stop();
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

    /// <summary>Maximized or full screen as it was asked to show (<see cref="ShowsIn"/>) until the platform first tells
    /// its state once shown, as X11's does only once its window manager has taken it; normal where none was asked. The
    /// main window is fitted only here, before it shows, so nothing moves it again in that state: a window closed
    /// maximized or full screen reopens so, in place, on Linux too (#2891, as upstream's <c>IdeWindow.ShowsIn</c>).</summary>
    private WindowState askedState;
    private bool placementOpened;

    /// <summary>The state the window shows in, asked before it is shown: maximized or full screen, it keeps the bounds it
    /// was fitted to for when it is restored.</summary>
    private void ShowsIn(WindowState state)
    {
        askedState = state is WindowState.Maximized or WindowState.FullScreen ? state : WindowState.Normal;
        WindowState = state;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && placementOpened)
        {
            askedState = WindowState.Normal;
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
            ShowsIn(place.State);
        }
    }

    private void KeepPlacement()
    {
        if (EditorApplication.State is not { } state)
        {
            return;
        }
        Shell.State.WindowPlacementState kept = state.Placement.Value;
        // Maximized or full screen as asked of it, though the platform has told nothing since, keeps its normal bounds
        // and its state, as a restored window's does.
        WindowState shown = WindowState is WindowState.Maximized or WindowState.FullScreen ? WindowState : askedState;
        bool normal = shown == WindowState.Normal && WindowState != WindowState.Minimized;
        double width = normal && Bounds.Width > 0 ? Bounds.Width : kept.KeepsPlace() ? kept.Width : Width;
        double height = normal && Bounds.Height > 0 ? Bounds.Height : kept.KeepsPlace() ? kept.Height : Height;
        state.Placement.Set(new Shell.State.WindowPlacementState
        {
            X = normal ? Position.X : kept.X,
            Y = normal ? Position.Y : kept.Y,
            Width = width,
            Height = height,
            State = shown,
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
                if (!closed) terminal?.FolderCame();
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
        // No await stands between these checks and ResetOpenDocuments below, which commit this switch
        // synchronously: cancelled, an agent's unsaved file, or a person's files changed since they
        // answered about them (approved in that session) refuse the reset rather than discard unanswered edits.
        cancellationToken.ThrowIfCancellationRequested();
        if (opener is not null && UnsavedForAgent(root) is { } unsaved)
        {
            throw new InvalidOperationException(unsaved);
        }
        if (opener is null && approvedModified is { } approved && approvedSession == previous
            && !StillAsCaptured(approved, previous))
        {
            throw new InvalidOperationException("Files changed while the folder was opening: nothing was closed");
        }
        ForgetLeave();
        CloseMerges();
        ResetSemanticSession();
        ResetBreakpoints();
        jdkExceptions.Clear();
        ForgetOwners();
        ForgetPlaces();
        ResetOpenDocuments(keepReleaseNotes: previous is null);
        FxmlPreviews.Restart();
        ComposePreviewer.Restart();
        findTool?.Reset();
        CloseInlineDiff();
        lastLaunch = null;
        lastOfBuild = null;
        ProjectSession opened = new(root, () => BuildTool, () => TestsTool, () => DebugPages.Main, () => RunTool, evaluates: WorkspaceImporter, cache: WorkspaceCache) { NewDebugPage = name => DebugPages.Add(name) };
        opened.DebuggerSettingsProvider = () => SettingsKept.Value;
        Session = opened;
        Commands.Clear();
        // Every folder opens on the person's one layout, as another window changed it last.
        if (EditorApplication.State is { } state)
        {
            TakePersonsLayout(state);
        }
        opened.KeepMarks(KeptStateRoot, HistoryKeeping);
        breakpointMarks.Bind(opened.Breakpoints);
        BindBookmarks(opened);
        BindDatabase(opened);
        BindUnsavedTexts(opened);
        ResetHttpClient();
        opened.TestOutcomesChanged += () =>
        {
            if (Session == opened)
            {
                foreach (EditorGroup group in splits.Groups)
                {
                    group.RunMarks.RefreshOutcomes();
                }
            }
        };
        FollowCoverage(opened);
        localHistoryView?.CloseAll();
        AgentsGoTo(root, opener);
        FollowImports(opened);
        // The folder is open at once: its name in the title and its files in the tree, while its model is imported.
        Title = $"Wayfarer Wanderer - {Path.GetFileName(Path.TrimEndingDirectorySeparator(root))}";
        UpdateToolbar();
        Remember(root);
        BindFolderGone(opened);
        ShowWelcomeWhenEmpty();
        followed = null;
        Explorer.Load(root, opened.Snapshot);
        FollowInExplorer();
        FollowDebugSession(opened);
        FollowRuns(opened);
        FollowProfiling(opened);
        BindSoundCues(opened);
        FollowFxmlBuilds(opened);
        // A build file changed and the folder was imported again: the tree shows the new model, or the kept one stale.
        opened.AnswersReady += _ =>
        {
            if (Session == opened && !closing) AskOwnersAgain();
        };
        FollowLinks(opened);
        opened.SnapshotChanged += () =>
        {
            if (Session != opened) return;
            ForgetConsoleLinks();
            PutImportProblemAway(opened);
            IdeErrors.Observe(MarkExplorerAsync(opened));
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
        ResetRunPages();
        ForgetConsoleLinks();
        // Git reads the folder while it is imported; the folder is open once both are done.
        Task git = OpenVcsAsync(root);
        if (opened.IsTrusted)
        {
            try
            {
                await HoldDeclinedLinksAsync(opened);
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
        await MarkExplorerAsync(opened);
        if (request != workspaceRequest || closing) return;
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
        ToolDock.Add(new ToolWindow(ToolWindowIds.Debug, "Debug", IconKeys.Debug, MakeDebugTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowDebug, ActionTitle = "Debug Tool Window", Tools = () => DebugPages.Tabs });
        AddRunAndDebugTools();
        AddTerminal();
        AddVcsToolWindows();
        AddBookmarksWindow();
        AddBreakpointActions();
        AddLocalHistory();
        AddStructureWindow();
        AddHierarchyWindow();
        AddProfiler();
        AddCoverage();
        AddDatabase();
        AddUnsavedTexts();
        AddContainers();
        AddHttpClient();
        ToolDock.Add(new ToolWindow(ToolWindowIds.Find, "Find", IconKeys.Search, MakeFindTool, ToolAnchor.BottomLeft) { Action = AppActions.ShowFind, ActionTitle = "Find Tool Window" });
        ToolDock.Add(new ToolWindow(ToolWindowIds.Problems, "Problems", IconKeys.Problems, MakeProblemsTool, ToolAnchor.BottomLeft)
        {
            Action = AppActions.ShowProblems,
            ActionTitle = "Problems Tool Window",
            ExpandAll = () => ProblemsTool.ExpandAll(),
            CollapseAll = () => ProblemsTool.CollapseAll(),
        });
        // Settings are already in force. Establish their default before interpreting an older saved layout.
        EventHandler followTheme = (_, _) =>
        {
            UseThemeLayout();
            FollowEditorTabs(SettingsKept.Effective);
            FollowToolDock(SettingsKept.Effective);
        };
        followTheme(null, EventArgs.Empty);
        if (EditorApplication.State is { } state)
        {
            TakePersonsLayout(state);
            ToolDock.LayoutChanged += (_, _) => KeepDock(state);
        }
        Themes.LayoutChanged += followTheme;
        Themes.SaidChanged += followTheme;
        Closed += (_, _) =>
        {
            Themes.LayoutChanged -= followTheme;
            Themes.SaidChanged -= followTheme;
        };
    }

    private void UseThemeLayout() => ToolDock.UseDefault(Themes.Layout, Themes.LaysChosen);

    /// <summary>The tool windows' layout as this window last took the person's or gave its own to it: what it changes from
    /// this is its own change, told apart from what other windows changed meanwhile. Null where its next change is the
    /// whole layout.</summary>
    private DockLayout? laid;

    /// <summary>The person's one layout laid over the tool windows, where one is kept: every folder, in every window, opens
    /// on it, as it was changed last in any window.</summary>
    private void TakePersonsLayout(StateStore state)
    {
        if (state.Layout.IsKept)
        {
            ToolDock.Apply(state.Layout.Value);
        }
        laid = ToolDock.Capture();
        UseThemeLayout();
    }

    /// <summary>The window's change of layout made the person's, which another window takes at its next folder's opening,
    /// never under the person at once: only what this one changed, put over the layout as others changed it since
    /// (<see cref="StateFile.Merged{T}"/>), so no window's arrangement is lost to another's; the whole of it where
    /// none is kept yet or the default was restored.</summary>
    private void KeepDock(StateStore state)
    {
        DockLayout now = ToolDock.Capture();
        StateDocument<DockLayout> persons = state.Layout;
        persons.Set(laid is { } before && persons.IsKept
            ? StateFile.Merged(persons.Value, before, now).WithMineShownAtEachAnchor(now)
            : now);
        laid = now;
    }

    /// <summary>Restore Default Layout: the default laid in the window and made the whole of the person's layout, what
    /// other windows changed of it too.</summary>
    private void RestoreDefaultLayout()
    {
        laid = null;
        ToolDock.RestoreDefault();
    }

    private BuildToolWindow MakeBuildTool()
    {
        BuildToolWindow tool = buildTool = new BuildToolWindow();
        tool.ActionRequested += (_, action) => Actions.TryExecute(action);
        tool.ManageRequested += (_, _) => UnawaitedWork.Observe(ShowProjectStructureAsync(ProjectStructureDialog.LinkedBuildsPage));
        tool.Follow(LinkedBuilds);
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
        tool.ActionRequested += (_, action) => Actions.TryExecute(action);
        tool.CaseChosen += (_, chosen) =>
        {
            // Real reports omit the source path for passing tests (and carry only a file name in a failure's
            // stack): the test's own source is found by scanning the module's test roots for its method.
            IdeErrors.Observe(GoToTestCaseAsync(chosen));
        };
        tool.LinkChosen += (_, target) => OpenConsoleLink(target);
        tool.DiffRequested += (_, chosen) => IdeErrors.Observe(ShowTestDiffAsync(chosen));
        tool.AttachLinks(MakeConsoleLinks(filePaths: false));
        // Show Passed and Show Ignored, kept in Settings and changed by the toolbar toggles too.
        tool.ShowPassed = SettingsKept.Value.ShowPassedTests;
        tool.ShowIgnored = SettingsKept.Value.ShowIgnoredTests;
        tool.ShowPassedToggle.IsCheckedChanged += (_, _) =>
        {
            if (SettingsKept.Value.ShowPassedTests != tool.ShowPassed)
            {
                SettingsKept.Update(s => s with { ShowPassedTests = tool.ShowPassed });
            }
        };
        tool.ShowIgnoredToggle.IsCheckedChanged += (_, _) =>
        {
            if (SettingsKept.Value.ShowIgnoredTests != tool.ShowIgnored)
            {
                SettingsKept.Update(s => s with { ShowIgnoredTests = tool.ShowIgnored });
            }
        };
        return tool;
    }

    /// <summary>The Tests window's Show Passed and Show Ignored toggles follow Settings where they changed;
    /// the toggles themselves write Settings back (in <see cref="MakeTestsTool"/>), each once.</summary>
    private void FollowTestsSettings(Shell.Settings.AppSettings settings)
    {
        if (testsTool is null)
        {
            return;
        }
        if (testsTool.ShowPassed != settings.ShowPassedTests)
        {
            testsTool.ShowPassed = settings.ShowPassedTests;
        }
        if (testsTool.ShowIgnored != settings.ShowIgnoredTests)
        {
            testsTool.ShowIgnored = settings.ShowIgnoredTests;
        }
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
        tool.ActionRequested += (_, action) => RunFromMenu(action);
        ActionButtons.Greys(tool.Refresh, AppActions.RefreshProblems, Actions.Registry);
        tool.Refresh.AttachedToVisualTree += (_, _) => ShowChecking();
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
        ToolDock.Wide = settings.WideLayout;
    }

    /// <summary>A file chosen in the Explorer, opened in the editor: a binary file has no text to show, so it stays as it was.</summary>
    private void OpenFromExplorer(string path)
    {
        if (MayShowInDatabase(path))
        {
            IdeErrors.Observe(ShowDatabaseFileAsync(path));
            return;
        }
        OpenWhole(path);
    }

    private void OpenWhole(string path)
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
        Actions.Add(new EditorAction(EditorActions.RunTests, "Run Module Tests", () => WhyNotTests() is null, TestCurrent)
        {
            WhyNot = WhyNotTests,
            TitleNow = () => RunTestsTitleNow(debug: false),
        });
        Actions.Add(new EditorAction(EditorActions.DebugTests, "Debug Tests", () => WhyNotTests() is null, () => StartCaretTarget(LaunchMode.Debug))
        {
            WhyNot = WhyNotTests,
            TitleNow = () => RunTestsTitleNow(debug: true),
        });
        AddTestActions();
        AddCoverageActions();
        Actions.Add(new EditorAction(EditorActions.Run, "Run",
            () => SelectedShellRun() is { } shell ? Session!.WhyNotShell(shell) is null
                : Session is { IsRunning: false } session && (!session.IsImporting || SelectedGradleRun() is null) && (WhyNotRunOfBuild() ?? WhyNotSteps()) is null, RunCurrent)
        {
            WhyNot = () => SelectedShellRun() is { } shell ? Session!.WhyNotShell(shell) : WhyNotRunOfBuild() ?? WhyNotSteps(),
        });
        Actions.Add(new EditorAction(EditorActions.Debug, "Debug", () => Session is { IsRunning: false } && SelectedShellRun() is null && SelectedGradleRun() is null && (WhyNotRunOfBuild() ?? WhyNotSteps()) is null, DebugCurrent)
        {
            WhyNot = () => WhyNotOfShell("Run alone starts") ?? (SelectedGradleRun() is null ? WhyNotRunOfBuild() ?? WhyNotSteps() : "Gradle task configurations support Run"),
        });
        bool CanStop() => TrashWork is not null || Session is { HasRunning: true } or { IsImporting: true } && Session.WhyNotStop() is null;
        Actions.Add(new EditorAction(EditorActions.Stop, "Stop", CanStop, () =>
        {
            if (TrashWork is { } copy)
            {
                copy.Cancel();
            }
            else if (Session is { } session)
            {
                UnawaitedWork.Observe(StopNowAsync(session));
            }
        })
        {
            WhyNot = () => CanStop() ? null : Session?.WhyNotStop() ?? NothingToStop,
            TitleNow = () => Session is { ActiveRuns.Count: > 1, StopTarget: { } target } ? $"Stop '{target.Name}'" : "Stop",
        });
        AddDebugAndFileActions();
        AddRunAndDebugActions();
        AddCopyActions();
        Actions.Add(new EditorAction(EditorActions.NewProject, "New Project…", () => true, () =>
            UnawaitedWork.Observe(new NewProjectAction().RunAsync(this))));
        Actions.Add(new EditorAction(EditorActions.ProjectStructure, "Project Structure…", () => Session is not null, () =>
            UnawaitedWork.Observe(ShowProjectStructureAsync()))
        {
            ExecuteIn = context => UnawaitedWork.Observe(ShowProjectStructureInFrontAsync(context)),
        });
        AddLinkedBuildActions();
        AddLaunchJdkActions();
        AddHotReloadActions();
    }

    /// <summary>Run Tests: the test method or class at the caret, the Explorer's chosen file, package or module, a
    /// file's <c>main</c>, else the active module's tests (see <see cref="ResolveCaretTarget"/>).</summary>
    private void TestCurrent() => StartCaretTarget(LaunchMode.Run);

    private void RunCurrent()
    {
        if (SelectedShellRun() is { } shell)
        {
            RunShell(shell);
            return;
        }
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("run", "Run", RunCurrent));
            return;
        }
        if (WhyNotChosenRun() is { } unread)
        {
            SayWhyNotLaunched(unread);
            return;
        }
        if (SelectedGradleRun() is { } configuration)
        {
            RunBuild(session => RunGradleConfigurationAsync(session, configuration));
            return;
        }
        if (Session is not { } session)
        {
            return;
        }
        if (CurrentLaunch() is not { } launch)
        {
            if (WhyNotCurrentFile() is { } refused) SayWhyNotLaunched(refused);
            else StatusText = $"{WhyNoBuilds(session) ?? "No main class was found in this workspace"}.";
            return;
        }
        // A launch that compiles first shows Build until the program starts; a build tool's own run (Gradle's
        // wayfarerRun) compiles and runs in the Run window's console directly.
        ToolDock.ShowBehind(RunStartWindow(session, launch));
        lastLaunch = LaunchMode.Run;
        UnawaitedWork.Observe(RunCurrentAsync());
    }
}
