using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    private readonly Dictionary<string, OpenDocument> documents = new(PathNames.Comparer);
    private bool closing;
    /// <summary>The file the editor shows, or null; the status bar follows it.</summary>
    public string? SourcePath
    {
        get => sourcePath;
        private set
        {
            sourcePath = value;
            FileShown();
        }
    }

    private string? sourcePath;
    public IReadOnlyCollection<string> OpenSourcePaths =>
        documents.Keys.Where(path => languageSessionInjected || Session is { } session && PathNames.IsUnder(path, session.Root)).ToArray();

    public TextDocument? FindOpenDocument(string absolutePath) =>
        documents.TryGetValue(absolutePath, out var source) ? source.Document : null;

    public void OpenSource(string path)
    {
        CloseInlineDiff();
        path = Path.GetFullPath(path);
        // Moving to another split, the editor still shows the file of the split it leaves, whose carets that one kept.
        if (!switchingGroups)
        {
            EditorTabs.Keep(Editor);
        }
        bool opened = !documents.TryGetValue(path, out var source);
        if (opened)
        {
            FileText file = FileText.Load(path) ?? throw new InvalidDataException($"Cannot open binary file '{path}'.");
            Leaving(path);
            documents[path] = source = new OpenDocument(path, new TextDocument(file.Text), file);
            FileOpened(source);
            ShowDocument(path, source.Document);
            source.Decorations = Decorated(source.Document);
            ApplyKnownDiagnostics(source);
            DocumentOpened(source);
        }
        else
        {
            Leaving(path);
            (SelectionSet selections, Avalonia.Vector scroll) = EditorTabs.ViewOf(source!);
            ShowDocument(path, source!.Document, selections, scroll);
        }
        Editor.IsVisible = true;
        EditorTabs.Show(source);
        SourcePath = path;
        // What folds in it as its server answers, bound to this path and document now both stand.
        if (shown.GetValueOrDefault(source.Document)?.Finder is Shell.Languages.ServerFolds folds)
        {
            Shell.IdeErrors.Observe(AskServerFoldsAsync(path, source.Document, source.Document.Version, folds));
        }
        FollowInExplorer();
        ShowBlameOf(source);
        Breakpoints.Select(path);
        SwitcherFollowsFile(source);
        Title = $"Wayfarer Wanderer - {path}";
        Visited(path, source.Document, opened);
        EnsureLanguageServerStarted(path);
    }

    private void SaveSource()
    {
        if (SourcePath is not { } path) return;
        SaveDocument(documents[path]);
    }

    private void SaveDocument(OpenDocument source)
    {
        var (document, file) = source;
        (FileText Written, Words? Converted) saved;
        try
        {
            saved = FileText.SaveOver(source.Path, file, document.Snapshot.ToString());
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            // Refused (read-only, held by another program, a write the system refused): its cue, then as before.
            Cue(Shell.SoundCue.SaveRefused);
            throw;
        }
        document.MarkSaved();
        source.OnSaved(saved.Written);
        NotifyDocumentSaved(source.Path, document.Snapshot.ToString());
        if (Language(source.Path) == "kotlin") RefreshKotlinClasses(forceCompile: true);
    }

    private string? TrySaveDocument(OpenDocument source)
    {
        try
        {
            SaveDocument(source);
            return null;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return refused.Message;
        }
    }

    private async Task PickWorkspaceAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } root)
            await OpenWorkspaceInteractiveAsync(root);
    }

    private async Task PickSourceAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            SuggestedStartLocation = Session is null ? null : await StorageProvider.TryGetFolderFromPathAsync(Session.Root),
            FileTypeFilter = [new FilePickerFileType("JVM source") { Patterns = ["*.java", "*.kt", "*.kts"] }, FilePickerFileTypes.All]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            OpenSource(path);
    }

    private void AddDebugAndFileActions()
    {
        void AddStep(string id, string title, Func<JvmDebugSession, Task> command) =>
            Actions.Add(new EditorAction(id, title, () => Session?.IsPaused == true,
                () => UnawaitedWork.Observe(Session!.ResumeAsync(command))));

        AddStep(EditorActions.Continue, "Continue", debug => debug.ContinueAsync());
        AddStep(EditorActions.StepInto, "Step Into", debug => debug.StepIntoAsync());
        AddStep(EditorActions.StepOver, "Step Over", debug => debug.StepOverAsync());
        AddStep(EditorActions.StepOut, "Step Out", debug => debug.StepOutAsync());
        AddDebugValueActions();
        Actions.Add(new EditorAction(EditorActions.DebugAttach, "Attach to JVM…",
            () => Session is { IsRunning: false },
            () => UnawaitedWork.Observe(AttachDebuggerInteractiveAsync()))
        {
            WhyNot = () => Session is null ? Shell.Refusals.NoFolder : Session.IsRunning ? "Another workspace command is running" : null,
            Words = ["Attach", "JDWP", "Remote Debug", "Attach to Process"],
        });
        // Open…, as IntelliJ IDEA's: a project's folder, or its build file (pom.xml, build.gradle) by its path.
        Actions.Add(new EditorAction(EditorActions.OpenWorkspace, "Open…", () => true,
            () => UnawaitedWork.Observe(PickWorkspaceAsync())) { KeepsMenuOrder = true, Words = ["Open Folder", "Open Project"] });
        Actions.Add(new EditorAction(EditorActions.OpenSource, "Open File…", () => true,
            () => UnawaitedWork.Observe(PickSourceAsync())) { KeepsMenuOrder = true });
        Actions.Add(new EditorAction(EditorActions.SaveSource, "Save", () => SourcePath != null,
            () => UnawaitedWork.Observe(SaveExplicitlyAsync(all: false))));
        Actions.Registry.Add(new Shell.IdeAction(Shell.AppActions.SaveAll, "Save All", "File", _ =>
            UnawaitedWork.Observe(SaveExplicitlyAsync(all: true)))
        {
            WhyNot = _ => documents.Values.Any(d => d.IsModified) ? null : "No modified files to save",
        });
    }

    private async Task SaveExplicitlyAsync(bool all)
    {
        if (!SettingsKept.Value.ReformatOnSave)
        {
            if (!all) SaveSource();
            else if (SaveAllModified() is { } refused) StatusText = refused;
            ReleaseHeldDiagnosticsOnSave(all);
            return;
        }

        OpenDocument[] files = all ? [.. documents.Values.Where(d => d.IsModified)]
            : SourcePath is { } path ? [documents[path]] : [];
        List<string> results = [];
        foreach (OpenDocument file in files)
        {
            if (FindOpenDocument(file.Path) != file.Text) continue;
            if (file.IsModified)
            {
                string originalPath = file.Path;
                results.Add(await ReformatOnSaveAsync(file));
                if (FindOpenDocument(originalPath) != file.Text || !file.IsModified) continue;
            }
            else if (all) continue;

            if (TrySaveDocument(file) is { } refused)
            {
                results.Insert(0, $"{file.Name} could not be saved: {refused}");
                break;
            }
        }
        ReleaseHeldDiagnosticsOnSave(all);
        if (results.Count > 0) StatusText = string.Join(" · ", results);
    }

    private void ToggleCurrentBreakpoint()
    {
        Breakpoints.Toggle(Editor.CaretPosition.Line);
        if (SourcePath is { } path && Session is { } session)
            UnawaitedWork.Observe(session.UpdateBreakpointsAsync(path, Breakpoints.DebugLines()));
    }

    private void OpenFrame(JvmDebugFrame frame)
    {
        if (frame.Path is not { } path || !File.Exists(path) || frame.Line < 1) return;
        OpenSource(path);
        Editor.GoTo(new TextPosition(frame.Line - 1, 0));
    }

    private JvmLaunchConfiguration? CurrentLaunch() =>
        Session?.Snapshot is { } snapshot ? SelectLaunch(snapshot, SourcePath) : null;

    /// <summary>The launch target Run, Debug and the toolbar pick for <paramref name="sourcePath"/>: an exact active-file
    /// match across all runnable modules, else the deepest runnable module containing the file (preferring a configured
    /// main), else the first module with a configured main before any discovered-only module.</summary>
    public static JvmLaunchConfiguration? SelectLaunch(WorkspaceSnapshot snapshot, string? sourcePath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        JvmModule[] modules = [.. snapshot.Modules.Where(module => module.MainClasses.Count > 0)];
        if (modules.Length == 0) return null;

        if (!string.IsNullOrEmpty(sourcePath))
        {
            foreach (JvmModule module in modules)
            {
                JvmMainClass? exact = module.MainClasses.FirstOrDefault(main =>
                    main.SourcePath.Length > 0 && PathNames.Same(sourcePath, main.SourcePath));
                if (exact is not null)
                {
                    return LaunchFor(module, exact);
                }
            }
            JvmModule? containing = modules
                .Where(module => PathNames.IsUnder(sourcePath, module.Root))
                .OrderByDescending(module => Path.GetFullPath(module.Root).Length)
                .FirstOrDefault();
            if (containing is not null)
            {
                return LaunchFor(containing, PreferredMain(containing));
            }
        }

        JvmModule selected = modules.FirstOrDefault(module => module.MainClasses.Any(main => main.Configured))
            ?? modules[0];
        return LaunchFor(selected, PreferredMain(selected));
    }

    private static JvmMainClass PreferredMain(JvmModule module) =>
        module.MainClasses.FirstOrDefault(main => main.Configured) ?? module.MainClasses[0];

    private static JvmLaunchConfiguration LaunchFor(JvmModule module, JvmMainClass main) => new()
    {
        Name = "Current",
        Module = module.Id,
        MainClass = main.ClassName,
        WorkingDirectory = module.Root,
    };

    /// <summary>The configuration Run and Debug use for the current main class: the one saved for it (its JDK and
    /// arguments), else the module's defaults.</summary>
    private async Task<JvmLaunchConfiguration?> CurrentLaunchAsync(CancellationToken cancel = default)
    {
        if (CurrentLaunch() is not { } current || Session is not { } session)
        {
            return null;
        }
        IReadOnlyList<JvmLaunchConfiguration> saved = await session.Launches.ListAsync(cancel);
        return saved.FirstOrDefault(item => item.MainClass == current.MainClass && item.Module == current.Module) ?? current;
    }

    /// <summary>Asks the person for a JDWP host and port to attach to; a test may replace this.</summary>
    public Func<Task<JdwpAttachTarget?>>? AttachPrompt { get; set; }

    private async Task AttachDebuggerInteractiveAsync()
    {
        if (Session is { IsTrusted: false })
        {
            await EnsureTrustedAndRunAsync("debug", "Attach to JVM", () => UnawaitedWork.Observe(AttachDebuggerInteractiveAsync()));
            return;
        }
        if (Session is not { IsRunning: false } session)
        {
            return;
        }
        JdwpAttachTarget? target = AttachPrompt is not null
            ? await AttachPrompt()
            : await new AttachDebuggerDialog().ShowDialog<JdwpAttachTarget?>(this);
        if (target is null || Session != session || session.IsRunning)
        {
            return;
        }
        ToolDock.ShowBehind(Shell.ToolWindowIds.Debug);
        DebugTool.Console.Reset();
        await session.AttachDebugAsync(target.Host, target.Port, Breakpoints.Snapshot());
    }

    internal Task StartAttachDebugForAgentAsync(ProjectSession session, string host, int port, int timeoutMs = 15000,
        CancellationToken startupCancel = default)
    {
        Shell.UiThread.Check();
        ToolDock.ShowBehind(Shell.ToolWindowIds.Debug);
        DebugTool.Console.Reset();
        return session.AttachDebugAsync(host, port, Breakpoints.Snapshot(), timeoutMs, startupCancel);
    }

    private void DebugCurrent()
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("debug", "Debug", DebugCurrent));
            return;
        }
        ToolDock.ShowBehind(Shell.ToolWindowIds.Debug);
        if (Session is not { } session) return;
        if (CurrentLaunch() is not { } configuration)
        {
            DebugTool.Status = "No main class was found in this workspace.";
            return;
        }
        if (SaveAllModified() is { } unsaved)
        {
            DebugTool.Status = unsaved;
            return;
        }
        lastLaunchDebugs = true;
        DebugTool.Console.Reset();
        UnawaitedWork.Observe(DebugAsync(session, configuration));
    }

    private async void CloseSession(object? sender, WindowClosingEventArgs args)
    {
        if (closing) { args.Cancel = true; return; }
        ResetSemanticSession();
        // Local History hears what the folder watcher heard last before the folder's history is written and let go of.
        TellHistory();
        var session = Session;
        Task checks = IsLastWindow ? FinishUpdateCheck() : Task.CompletedTask;
        if (session is null && stoppedLanguageClients.IsCompleted && checks.IsCompleted) return;
        args.Cancel = true;
        closing = true;
        try
        {
            await Task.WhenAll(session?.DisposeAsync().AsTask() ?? Task.CompletedTask, stoppedLanguageClients, checks);
        }
        catch (Exception error) { Shell.IdeErrors.Report(error); }
        finally
        {
            Session = null;
            Closing -= CloseSession;
            Avalonia.Threading.Dispatcher.UIThread.Post(Close);
        }
    }
}
