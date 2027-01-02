using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Dap;
using Passenger.Text;
using WayfarerWanderer.App.Debugging;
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
        documents.Where(d => d.Value.HoldsText && (languageSessionInjected || Session is { } session && PathNames.IsUnder(d.Key, session.Root)))
            .Select(d => d.Key).ToArray();

    public TextDocument? FindOpenDocument(string absolutePath) =>
        documents.TryGetValue(absolutePath, out var source) ? source.Document : null;

    public void OpenSource(string path)
    {
        // Let go of once the file opened has its tab: the diff's own file, gone to from it, stays open with its Undo.
        using IDisposable? diffed = PutInlineDiffAway();
        path = Path.GetFullPath(path);
        EditorTabs.Keep(Editor);
        bool opened = !documents.TryGetValue(path, out var source);
        if (opened)
        {
            FileText file = FileText.Load(path) ?? throw new InvalidDataException($"Cannot open binary file '{path}'.");
            Leaving(path);
            documents[path] = source = new OpenDocument(path, new TextDocument(file.Text), file);
            FileOpened(source);
            if (source.HoldsText)
            {
                source.Decorations = Hold(path, source.Document).Decorations;
                ApplyKnownDiagnostics(source);
                DocumentOpened(source);
            }
        }
        else
        {
            Leaving(path);
        }
        ShowIn(splits.Active, source!);
        SourcePath = path;
        if (source!.HoldsText)
        {
            // What folds in it as its server answers, bound to this path and document now both stand.
            if (shown.GetValueOrDefault(source.Document)?.Finder is Shell.Languages.ServerFolds folds)
            {
                Shell.IdeErrors.Observe(AskServerFoldsAsync(path, source.Document, source.Document.Version, folds));
            }
            EnsureLanguageServerStarted(path);
        }
        WorkedOn(source, opened);
    }

    /// <summary>For a test: the deferred landing a save observes, in place of <see cref="FileText.Landed(string)"/>,
    /// which only lands a save later on Windows (a file another program holds), never on Linux where a test runs.</summary>
    internal Func<string, Task<Exception?>?>? LandingOverride { get; set; }

    private void SaveDocument(OpenDocument source, DiskLook? over = null)
    {
        if (!source.HoldsText) return;
        WriteDocument(source, over);
        if (LanguageClassBridge.Compiles(source.Path)) RefreshLanguageClasses(forceCompile: true, saved: true);
    }

    /// <summary>Writes a document's text over its file through the one path explicit Save and autosave share,
    /// final line break first, marking it saved and telling its language server: a refused write keeps its cue
    /// here and throws. One something else changed on disk is not written over (<see cref="ChangedOnDiskException"/>), but for
    /// what the person was shown there and answered to overwrite (<paramref name="over"/>). The caller refreshes Kotlin
    /// classes where its own saves do.</summary>
    private void WriteDocument(OpenDocument source, DiskLook? over = null)
    {
        FileText? stands = LookBeforeWriting(source, over);
        ApplyFinalLineBreak(source);
        var (document, _) = source;
        (FileText Written, Words? Converted) saved;
        try
        {
            saved = FileText.SaveOver(source.Path, source.File, document.Snapshot.ToString(), stands: stands);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            // Refused (read-only, held by another program, a write the system refused): its cue, then as before.
            Cue(Shell.SoundCue.SaveRefused);
            throw;
        }
        source.KeepLanded();
        document.MarkSaved();
        source.OnSaved(saved.Written);
        FollowSaved(source);
        NotifyDocumentSaved(source.Path, document.Snapshot.ToString());
    }

    /// <summary>Whatever saved an open file (Save, an agent, an undo, a change of its encoding or breaks) and is still landing it
    /// is followed to its end: from the file's own <see cref="OpenDocument.Saved"/>.</summary>
    private void FollowLanding(OpenDocument source)
    {
        Task<Exception?>? landing = LandingOverride?.Invoke(source.Path) ?? FileText.Landed(source.Path);
        source.NewestLanding = landing;
        if (landing is not null)
        {
            source.Landing = ObserveLandingAsync(source, source.Landing, landing, (source.Text.LastSave, source.File));
        }
    }

    /// <summary>The look every save of an open file takes right before it writes: refused where something else changed the file
    /// since (<see cref="ChangedOnDiskException"/>), unless it is still as <paramref name="over"/> has it; the encoding or the
    /// breaks alone changed there are taken as the file's. What the file holds, for the save to land over nothing else; null for one
    /// the person answered to write over that is not there or cannot be read.</summary>
    private FileText? LookBeforeWriting(OpenDocument source, DiskLook? over = null)
    {
        DiskLook look = source.LookAtDisk();
        if (look.IsOutside && over?.IsAs(look) != true)
        {
            throw new ChangedOnDiskException(source.Name, look);
        }
        saidOutside.Remove(source);
        source.TakeStorage(look);
        FileText? stands = look.State is DiskState.Gone or DiskState.Unread ? null : look.Text ?? source.File;
        if (look is { State: DiskState.Breaks, Text: { } disk })
        {
            TakeBreaks(source, disk);
        }
        return stands;
    }

    /// <summary>A save of <paramref name="source"/> still landing on Windows, followed after the
    /// <paramref name="earlier"/> ones: once it lands, it is what the file holds; where it never will, the text is
    /// unsaved again against what the file does hold and the status bar says so, unless the file has closed or
    /// been saved again since.</summary>
    private async Task ObserveLandingAsync(OpenDocument source, Task earlier, Task<Exception?> landing,
        (SaveMark Mark, FileText File) wrote)
    {
        await earlier;
        Exception? refused;
        try
        {
            refused = await landing;
        }
        catch (Exception error)
        {
            refused = error;
        }
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (refused is null)
            {
                source.Landed = wrote;
                return;
            }
            if (!documents.Values.Contains(source) || !ReferenceEquals(source.NewestLanding, landing)
                || !ReferenceEquals(source.Text.Saved, wrote.Mark.Text))
            {
                return;
            }
            source.File = source.Landed.File;
            source.Text.MarkSaved(source.Landed.Mark);
            StatusText = $"{source.Name} could not be saved: {refused.Message}";
            if (closing)
            {
                // The system's shutdown alone closes over a save still landing: its window says nothing to anyone.
                Shell.IdeErrors.Write($"{source.Path} could not be saved as the window closed: {refused.Message}");
            }
        });
    }

    /// <summary>Waits until no open file has a save still landing, autosave held meanwhile: before the files are
    /// let go of, so one that never reaches the disk is unsaved again while it is still open to be asked about.</summary>
    private async Task SettleLandingsAsync(CancellationToken cancel)
    {
        autosaveHeld++;
        try
        {
            while (documents.Values.Select(d => d.Landing).Where(l => !l.IsCompleted).ToList() is { Count: > 0 } landing)
            {
                await Task.WhenAll(landing).WaitAsync(cancel);
            }
        }
        finally
        {
            autosaveHeld--;
        }
    }

    private string? TrySaveDocument(OpenDocument source)
    {
        if (WhyNotSavedThere(source) is { } gone)
        {
            return gone;
        }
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
        AddSteppingActions();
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
        Actions.Add(new EditorAction(EditorActions.SaveSource, "Save", () => ShownFile is { HoldsText: true } || inlineDiff?.File is not null || HasTypedCell(),
            () => UnawaitedWork.Observe(SaveExplicitlyAsync(all: false))));
        Actions.Registry.Add(new Shell.IdeAction(Shell.AppActions.SaveAll, "Save All", "File", _ =>
            UnawaitedWork.Observe(SaveExplicitlyAsync(all: true)))
        {
            WhyNot = _ => documents.Values.Any(d => d.IsModified) || HasTypedCell() ? null : "No modified files to save",
        });
    }

    /// <summary>The programs that a Run to Cursor has running, each to a temporary point of its own.</summary>
    private readonly HashSet<DebugRun> runningToCursor = [];

    /// <summary>The Smart Step Into popup open now, if any: for tests.</summary>
    public SmartStepPopup? SmartStepIntoShown => SearchShown as SmartStepPopup;

    private void AddSteppingActions()
    {
        string? PausedWhyNot() => Session?.IsPaused == true ? null : "No paused debug session";
        string? RunToCursorWhy() => Session?.IsPaused != true ? "No paused debug session"
            : SourcePath == null ? "No open file" : null;
        Actions.Add(new EditorAction(EditorActions.ForceStepInto, "Force Step Into", () => Session?.IsPaused == true,
            () => UnawaitedWork.Observe(Session!.ResumeAsync(debug => debug.ForceStepIntoAsync())))
        { WhyNot = PausedWhyNot, Words = ["Step Into Force"] });
        Actions.Add(new EditorAction(EditorActions.ForceStepOver, "Force Step Over", () => Session?.IsPaused == true,
            () => UnawaitedWork.Observe(Session!.ResumeAsync(debug => debug.ForceStepOverAsync())))
        { WhyNot = PausedWhyNot, Words = ["Step Over Force"] });
        Actions.Add(new EditorAction(EditorActions.RunToCursor, "Run to Cursor",
            () => Session?.IsPaused == true && SourcePath != null,
            () => UnawaitedWork.Observe(RunToCursorInteractiveAsync(force: false)))
        { WhyNot = RunToCursorWhy, Words = ["Run to Line"] });
        Actions.Add(new EditorAction(EditorActions.ForceRunToCursor, "Force Run to Cursor",
            () => Session?.IsPaused == true && SourcePath != null,
            () => UnawaitedWork.Observe(RunToCursorInteractiveAsync(force: true)))
        { WhyNot = RunToCursorWhy, Words = ["Run to Line Force"] });
        Actions.Add(new EditorAction(EditorActions.SmartStepInto, "Smart Step Into",
            () => Session?.IsPaused == true && Session.Debugger?.CanSmartStepInto == true,
            () => UnawaitedWork.Observe(ShowSmartStepIntoAsync()))
        {
            WhyNot = () => Session?.IsPaused != true ? "No paused debug session"
                : Session.Debugger?.CanSmartStepInto != true
                    ? "This JVM does not support bytecode or constant pool inspection for Smart Step Into"
                    : null,
            Words = ["Smart Step"],
        });
        Actions.Add(new EditorAction(EditorActions.ShowExecutionPoint, "Show Execution Point",
            () => ExecutionFrame() is not null, ShowExecutionPointNow)
        {
            WhyNot = () => Session?.IsPaused != true ? "No paused debug session"
                : ExecutionFrame() is null ? "Current execution point has no source file" : null,
        });
        Actions.Add(new EditorAction(EditorActions.Detach, "Detach",
            () => Session?.IsAttachedDebug == true && Session.IsDebugReady,
            () => UnawaitedWork.Observe(Session!.DetachDebugAsync()))
        {
            WhyNot = () => Session is not { } session || !session.IsDebugging ? "No debug session is running"
                : !session.IsAttachedDebug ? "Detach is only available for an attached debug session"
                : !session.IsDebugReady ? "The debug session is not ready yet" : null,
        });
        Actions.Add(new EditorAction(EditorActions.ReattachToProcess, "Reattach to Process",
            () => Session is { IsRunning: false } session && session.LastAttachTarget != null,
            () => UnawaitedWork.Observe(ReattachAsync()))
        {
            WhyNot = () => Session is not { } session ? Shell.Refusals.NoFolder
                : session.IsRunning ? "Another workspace command is running"
                : session.LastAttachTarget == null ? "No previous attach target to reattach to" : null,
        });
        Actions.Add(new EditorAction(EditorActions.DropFrame, "Drop Frame",
            () => DroppableFrame() is not null,
            () => UnawaitedWork.Observe(DropFrameAsync(DroppableFrame()!)))
        {
            WhyNot = () => Session?.IsPaused != true ? "No paused debug session"
                : Session.Debugger?.CanPopFrames != true ? "This JVM does not support dropping frames"
                : DroppableFrame() is null ? "The bottom frame cannot be dropped" : null,
            Words = ["Reset Frame"],
        });
    }

    /// <summary>The first frame with a source file at the last stop, while paused.</summary>
    private JvmDebugFrame? ExecutionFrame() => Session?.IsPaused == true
        ? Session.LastPause?.Frames.FirstOrDefault(frame => frame.Path is not null) : null;

    private void ShowExecutionPointNow()
    {
        if (ExecutionFrame() is not { } frame) return;
        OpenFrame(frame);
        MarkExecution(frame);
        Editor.Focus();
    }

    /// <summary>The frame Smart Step Into asks about: the displayed thread's top frame, matching
    /// <see cref="JvmDebugSession.CurrentThread"/> after a thread switch.</summary>
    private JvmDebugFrame? StepIntoFrame(JvmDebugPause pause) => DisplayedStack(pause).FirstOrDefault();

    /// <summary>The chosen frame as displayed (the Frames list's, else its top): after a thread switch that is
    /// the chosen thread's stack, not the stop's. A selection no longer displayed is stale and dropped
    /// (null), never silently replaced by another thread's frame.</summary>
    private JvmDebugFrame? ChosenFrame(JvmDebugPause pause)
    {
        if (debugTool is { } tool)
        {
            if (tool.SelectedFrame is { } selected)
            {
                return tool.DisplayedFrames.FirstOrDefault(frame => frame.Id == selected.Id);
            }
            if (tool.DisplayedThread is not null || tool.DisplayedFrames.Count > 0)
            {
                return tool.DisplayedFrames.FirstOrDefault();
            }
        }
        return pause.Frames.FirstOrDefault();
    }

    /// <summary>The stack Drop Frame and its like act on: the displayed thread's where one is shown
    /// (even an empty one, which holds no droppable frame), else the stop's own stack.</summary>
    private IReadOnlyList<JvmDebugFrame> DisplayedStack(JvmDebugPause pause) =>
        debugTool is { DisplayedThread: not null } ? debugTool.DisplayedFrames
        : debugTool is { DisplayedFrames.Count: > 0 } tool ? tool.DisplayedFrames
        : pause.Frames;

    private static int IndexOfFrame(IReadOnlyList<JvmDebugFrame> frames, JvmDebugFrame frame)
    {
        for (int index = 0; index < frames.Count; index++)
        {
            if (frames[index].Id == frame.Id) return index;
        }
        return -1;
    }

    /// <summary>The chosen frame while paused, where the VM can pop it: a caller frame stands below it
    /// in the displayed thread's stack.</summary>
    private JvmDebugFrame? DroppableFrame()
    {
        if (Session is not { IsPaused: true } session || session.Debugger?.CanPopFrames != true ||
            session.LastPause is not { } pause || ChosenFrame(pause) is not { } frame)
        {
            return null;
        }
        IReadOnlyList<JvmDebugFrame> stack = DisplayedStack(pause);
        int index = IndexOfFrame(stack, frame);
        return index >= 0 && index < stack.Count - 1 ? frame : null;
    }

    /// <summary>Drop Frame on one frame (the action's and the Frames list menu's): execution rewinds to its call
    /// site, and the <c>restart</c> stop follows as any pause does. The frame must stand in the displayed
    /// thread's stack: a stale frame from another thread's stack is refused, not dropped in its place.</summary>
    internal async Task DropFrameAsync(JvmDebugFrame frame)
    {
        if (Session is not { } session || session.Debugger?.CanPopFrames != true ||
            session.LastPause is not { } pause)
        {
            return;
        }
        IReadOnlyList<JvmDebugFrame> stack = DisplayedStack(pause);
        JvmDebugFrame? droppable = stack.FirstOrDefault(candidate => candidate.Id == frame.Id);
        int index = droppable is null ? -1 : IndexOfFrame(stack, droppable);
        if (droppable is null || index < 0 || index >= stack.Count - 1)
        {
            StatusText = droppable is null ? "That frame is no longer displayed" : "The bottom frame cannot be dropped";
            return;
        }
        await session.DropFrameAsync(droppable.Id);
    }

    private async Task RunToCursorInteractiveAsync(bool force)
    {
        if (SourcePath is not { } path) return;
        if (await RunToCursorAsync(path, Editor.CaretPosition.Line, force) is { } refusal)
        {
            StatusText = refusal;
            DebugTool.Console.Say(refusal);
        }
    }

    /// <summary>Sets a temporary point at (<paramref name="path"/>, <paramref name="line"/>), sends it to the
    /// adapter and resumes there: the person's points stop the run on the way, unless <paramref name="force"/>,
    /// where only the temporary point goes with the run and the person's points are sent again at the next stop
    /// (their Mute toggle and enabled flags untouched). Refused where the adapter verifies no code on the line:
    /// nothing resumes, the temporary point goes, and the reason is returned for the status line and the console.
    /// The temporary point is taken away when it is hit, at the next stop (another point's included), or at the
    /// session's end.</summary>
    internal async Task<string?> RunToCursorAsync(string path, int line, bool force, DebugRun? on = null)
    {
        // It is this program's throughout, whichever is looked at by the time it stops.
        if ((on ?? Session?.SelectedDebug) is not { IsPaused: true } run || run.Debugger is not { IsReady: true } debugger)
        {
            return "No paused debug session";
        }
        if (!runningToCursor.Add(run))
        {
            return "Run to Cursor is already in progress";
        }
        var model = Breakpoints.Model;
        var temp = new LineBreakpoint(path, line) { Temporary = true, Only = run };
        bool isolated = force || model.Muted;
        if (isolated) run.SyncHeld = true;
        model.Add(temp);
        IReadOnlyList<JvmBinding> bindings;
        try
        {
            JvmBreakpoint[] all = model.ForDebugger(run);
            bindings = await debugger.ConfigureAndCollectBindingsAsync(
                isolated ? [temp.Capture() with { Line = temp.CompiledIn(run) + 1 }] : all);
        }
        catch (Exception error)
        {
            await FinishRunToCursorAsync(run, temp, isolated);
            return $"Cannot run to line {line + 1}: {error.Message}";
        }
        JvmBinding? binding = bindings.FirstOrDefault(candidate => candidate.Id == temp.Key);
        // The adapter relocates a point forward over blank lines and comments, so verified is
        // not enough: the bound line must be the line asked for, or no code stands on it.
        int requestedLine = temp.CompiledIn(run) + 1;
        if (binding is not { Verified: true } || binding.Line != requestedLine)
        {
            await FinishRunToCursorAsync(run, temp, isolated);
            string message = binding is { Verified: true }
                ? $"No executable code at line {line + 1}"
                : binding?.Message is { Length: > 0 } reason ? reason : $"No executable code at line {line + 1}";
            return $"Cannot run to line {line + 1}: {message}";
        }
        void Unhook()
        {
            run.Paused -= Paused;
            run.Ended -= Finished;
        }
        void Paused(JvmDebugPause _) => Finished();
        void Finished()
        {
            Unhook();
            _ = FinishRunToCursorAsync(run, temp, isolated);
        }
        run.Paused += Paused;
        run.Ended += Finished;
        try
        {
            await run.ResumeAsync(debug => debug.ContinueAsync(), throwOnError: true);
        }
        catch (Exception error) when (error is DapException or InvalidOperationException or IOException)
        {
            Unhook();
            await FinishRunToCursorAsync(run, temp, isolated);
            return $"Cannot run to line {line + 1}: {error.Message}";
        }
        if (run.IsPaused)
        {
            Unhook();
            await FinishRunToCursorAsync(run, temp, isolated);
        }
        return null;
    }

    /// <summary>Run to Cursor's temporary point away, and a forced run's real points back with the adapter
    /// through the program's breakpoint pipeline: the restore is what <c>SendingBreakpoints</c> awaits, so a
    /// resume begun straight after this stop cannot slip past it, and a failed restore is said where the
    /// session is still live (see <see cref="DebugRun.RestoreBreakpointsAsync"/>). Done once.</summary>
    private async Task FinishRunToCursorAsync(DebugRun run, LineBreakpoint temp, bool force)
    {
        if (!runningToCursor.Remove(run)) return;
        if (Breakpoints.Model.All.Contains(temp)) Breakpoints.Model.Remove(temp);
        if (!force) return;
        await run.RestoreBreakpointsAsync();
    }

    /// <summary>Smart Step Into: the calls on the stopped line in a popup at the line; the chosen one is stepped
    /// into. No calls says so and nothing steps.</summary>
    private async Task ShowSmartStepIntoAsync()
    {
        if (Session is not { IsPaused: true, SelectedDebug: { } run } session ||
            run.Debugger is not { CanSmartStepInto: true } debugger ||
            run.LastPause is not { } pause || StepIntoFrame(pause) is not { } frame)
        {
            return;
        }
        int stop = run.StopCount;
        // The calls are those of one stop of one program: another chosen meanwhile has its own.
        bool StandsThere() => Session == session && session.SelectedDebug == run && run.IsPaused && run.Debugger == debugger && run.StopCount == stop;
        IReadOnlyList<JvmStepInTarget> targets;
        try
        {
            targets = await debugger.StepInTargetsAsync(frame.Id);
        }
        catch (Exception error) when (error is DapException or InvalidOperationException or IOException or OperationCanceledException)
        {
            StatusText = error.Message;
            run.Window.Console.Say(error.Message);
            return;
        }
        if (!StandsThere()) return;
        if (targets.Count == 0)
        {
            StatusText = "No method calls on this line";
            return;
        }
        long targetThread = debugger.CurrentThread;
        var popup = new SmartStepPopup(targets);
        int anchor = frame.Path is { } stopped && SourcePath is { } shown && PathNames.Same(stopped, shown)
            ? Math.Max(0, frame.Line - 1) : Editor.CaretPosition.Line;
        ShowSearch(popup, popup,
            chosen =>
            {
                if (chosen == null || !StandsThere()) return;
                UnawaitedWork.Observe(run.ResumeAsync(debug =>
                {
                    debug.CurrentThread = targetThread;
                    return debug.StepIntoTargetAsync(chosen.Id);
                }, throwOnError: false));
            },
            UnderLine(anchor, 150 + targets.Count * 28));
        Dispatcher.UIThread.Post(() =>
        {
            if (SearchShown == popup) popup.Focus();
        }, DispatcherPriority.Loaded);
    }

    private async Task ReattachAsync()
    {
        if (Session is { IsTrusted: false })
        {
            await EnsureTrustedAndRunAsync("debug", "Attach to JVM",
                () => UnawaitedWork.Observe(ReattachAsync()));
            return;
        }
        if (Session is not { IsRunning: false, LastAttachTarget: { } target } session)
        {
            return;
        }
        ToolDock.ShowBehind(Shell.ToolWindowIds.Debug);
        MainDebugPage().Console.Reset();
        await session.AttachDebugAsync(target.Host, target.Port, owner: session.LastAttachOwner);
    }

    /// <summary>Save and Save All: the file <paramref name="diffed"/> a diff's window edits, else the one the diff shown
    /// inline does, else the editor's; or every file with changes.</summary>
    private async Task SaveExplicitlyAsync(bool all, OpenDocument? diffed = null)
    {
        TakeTyped();
        OpenDocument? one = diffed ?? inlineDiff?.File ?? ShownFile;
        if (!all && one is not null) TakeUnsavedOnceGone(one);
        if (!SettingsKept.Value.ReformatOnSave)
        {
            if (all) await SaveAllAskingAsync();
            else if (one is not null) await SaveAskingAsync(one);
            ReleaseHeldDiagnosticsOnSave(all);
            return;
        }

        OpenDocument[] files = all ? [.. documents.Values.Where(d => d.IsModified)]
            : one is not null ? [one] : [];
        List<string> results = [];
        List<OpenDocument> outside = [];
        foreach (OpenDocument file in files)
        {
            if (FindOpenDocument(file.Path) != file.Text) continue;
            if (file.IsModified && WhyNotSavedThere(file) is null && file.LookAtDisk().IsOutside)
            {
                // Not reformatted either: the person may yet cancel.
                outside.Add(file);
                continue;
            }
            if (file.IsModified)
            {
                string originalPath = file.Path;
                results.Add(await ReformatOnSaveAsync(file));
                if (FindOpenDocument(originalPath) != file.Text || !file.IsModified) continue;
            }
            else if (all) continue;

            if (WhyNotSavedThere(file) is null && file.LookAtDisk().IsOutside)
            {
                outside.Add(file);
                continue;
            }
            if (TrySaveDocument(file) is { } refused)
            {
                results.Insert(0, $"{file.Name} could not be saved: {refused}");
                break;
            }
        }
        if (results.Count > 0) StatusText = string.Join(" · ", results);
        await AskAboutOutsideAsync(outside);
        ReleaseHeldDiagnosticsOnSave(all);
    }

    /// <summary>The step filters and whether a condition's error stops follow a Settings change to a live
    /// debug session at once; a session started later is given them as it starts.</summary>
    private void FollowDebuggerSettings(Shell.Settings.SettingsChange change)
    {
        if (change.Before.StopOnConditionError == change.After.StopOnConditionError
            && change.Before.StepFilters.SequenceEqual(change.After.StepFilters))
        {
            return;
        }
        Session?.ApplyDebuggerSettings(change.After);
    }

    private void ToggleCurrentBreakpoint()
    {
        Breakpoints.Toggle(Editor.CaretPosition.Line);
    }

    private void OpenFrame(JvmDebugFrame frame)
    {
        if (frame.Path is not { } path || !File.Exists(path) || frame.Line < 1) return;
        if (Shell.AgentAsks.Beside)
        {
            if (ShownFile is null || !PathNames.Same(ShownFile.Path, path))
            {
                OpenDocumentBehind(path);
            }
            else if (!Editor.IsKeyboardFocusWithin)
            {
                Editor.GoTo(new TextPosition(frame.Line - 1, 0));
            }
            return;
        }
        OpenSource(path);
        Editor.GoTo(new TextPosition(frame.Line - 1, 0));
    }

    private JvmLaunchConfiguration? CurrentLaunch() => CurrentRun()?.Launch;

    /// <summary>The launch target Run, Debug and the toolbar pick for <paramref name="sourcePath"/>: an exact active-file
    /// match, else the runnable module the file is of (<see cref="JvmFileOwners"/>; preferring a configured
    /// main), else the first module with a configured main before any discovered-only module.</summary>
    public static JvmLaunchConfiguration? SelectLaunch(WorkspaceSnapshot snapshot, string? sourcePath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        JvmModule[] modules = [.. snapshot.Modules.Where(module => module.MainClasses.Count > 0)];
        if (modules.Length == 0) return null;

        if (!string.IsNullOrEmpty(sourcePath))
        {
            if (LaunchOfFile(snapshot, sourcePath) is { } own)
            {
                return own;
            }
            JvmFileOwners owners = JvmFileOwners.Of(snapshot, sourcePath);
            if (owners.All.Select(owner => owner.Module).Append(owners.Around).FirstOrDefault(module => module?.MainClasses.Count > 0) is { } containing)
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

    /// <summary>The run of the main class a file declares, as the import lists it: of the set the file is in, though the class may be listed in
    /// another that has it too; null for a file of none.</summary>
    internal static JvmLaunchConfiguration? LaunchOfFile(WorkspaceSnapshot snapshot, string path)
    {
        if (JvmTarget.OfFile(snapshot, path) is { } held
            && held.Of.MainClasses.FirstOrDefault(main => main.SourcePath.Length > 0 && (PathNames.Same(path, main.SourcePath) || IsShadowOf(held, main, path))) is { } its)
        {
            return LaunchFor(held.Of, its, held.Set);
        }
        return null;
    }

    /// <summary>Why the file worked in cannot be run, though it has a main class: two modules or sets have it alike, or the build leaves it out; or why nothing of its build can. Null where it can, and
    /// where what runs is not chosen by the file.</summary>
    private string? WhyNotCurrentFile()
    {
        if (SourcePath is not { Length: > 0 } path) return null;
        (SelectedBuild? of, string? whyNot) = Session?.Linked.HasLinks == true ? RunBuildAt(path) : BuildOf(path);
        return whyNot ?? (of is not null && LaunchOfFile(of.Snapshot, path) is not null && OwnersOf(path) is { All.Count: > 0 } owners ? owners.WhyNotRun : null);
    }

    private void SayWhyNotLaunched(string refused)
    {
        StatusText = refused;
        ToolDock.ShowBehind(Shell.ToolWindowIds.Build);
        BuildTool.AppendError(refused);
    }

    /// <summary>Whether a file is at the place in its set that a main class's file has in the set the class is listed in.</summary>
    private static bool IsShadowOf(JvmTarget held, JvmMainClass main, string path)
    {
        static string? Place(JvmSourceSet? of, string file) =>
            of?.Roots.FirstOrDefault(root => PathNames.IsUnder(file, root.Path)) is { } root ? Path.GetRelativePath(root.Path, file) : null;
        return main.SourcePath.Length > 0 && JvmTarget.SetOf(held.Of, main) is { } listed && listed.Key != held.Set
            && Place(held.In, path) is { } place && Place(listed, main.SourcePath) is { } its && PathNames.Same(place, its);
    }

    /// <param name="set">The set the run is of; null for the one the import lists the class in.</param>
    internal static JvmLaunchConfiguration LaunchFor(JvmModule module, JvmMainClass main, JvmSourceSetKey? set = null) => new()
    {
        Name = "Current",
        Module = module.Id,
        MainClass = main.ClassName,
        SourceSet = (set ?? JvmTarget.SetOf(module, main)?.Key)?.Name ?? string.Empty,
        WorkingDirectory = module.Root,
    };

    /// <summary>The configuration Run and Debug use for the current main class: the one saved for it (its JDK and
    /// arguments), else the module's defaults. Once the login shell's environment stands, as the JDK it names is looked for
    /// next; null where another folder was opened meanwhile.</summary>
    private async Task<JvmLaunchConfiguration?> CurrentLaunchAsync(CancellationToken cancel = default)
    {
        if (WhyNotCurrentFile() is { } refused)
        {
            SayWhyNotLaunched(refused);
            return null;
        }
        if (CurrentLaunch() is not { } current || Session is not { } session)
        {
            return null;
        }
        IReadOnlyList<JvmLaunchConfiguration> saved = await session.Launches.ListAsync(cancel);
        await ShellReady.Landed.WaitAsync(cancel);
        return Session != session ? null
            : ModelOf(session, current) is { } snapshot ? JvmTarget.Saved(saved, snapshot, current, session.Linked) ?? current : current;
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
        MainDebugPage().Console.Reset();
        try
        {
            await AttachAsync(session, target.Host, target.Port);
        }
        catch (SelectionRefusedException refused)
        {
            MainDebugPage().Status = refused.Message;
        }
    }

    internal Task StartAttachDebugForAgentAsync(ProjectSession session, string host, int port, int timeoutMs = 15000,
        CancellationToken startupCancel = default)
    {
        Shell.UiThread.Check();
        ToolDock.ShowBehind(Shell.ToolWindowIds.Debug);
        MainDebugPage().Console.Reset();
        return AttachAsync(session, host, port, timeoutMs, startupCancel);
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
        if ((WhyNotChosenRun() ?? WhyNotCurrentFile()) is { } refused)
        {
            MainDebugPage().Status = refused;
            return;
        }
        if (CurrentLaunch() is not { } configuration)
        {
            MainDebugPage().Status = $"{WhyNoBuilds(session) ?? "No main class was found in this workspace"}.";
            return;
        }
        if (SaveAllModified() is { } unsaved)
        {
            MainDebugPage().Status = unsaved;
            return;
        }
        lastLaunch = LaunchMode.Debug;
        MainDebugPage().Console.Reset();
        UnawaitedWork.Observe(DebugAsync(session, configuration));
    }

    private async void CloseSession(object? sender, WindowClosingEventArgs args)
    {
        if (closing) { args.Cancel = true; return; }
        // Autosave off from the start of closing: work posted as the window deactivated settles after this,
        // against the folder this close lets go of, and must write nothing.
        Autosaves = false;
        idleSave.Stop();
        // A file only a diff has open is saved as the diff closes, while its folder is still open, where nobody was asked.
        CloseDiffsOf(_ => true);
        // Answered about, or kept as the system shuts down: none stays to be worked in while the session ends.
        CloseMerges();
        CancelHttp();
        // Its folds are kept in its session's folds, while the session is still this window's: once it is let go
        // of below, they would go to the window's in-memory folds and be lost.
        RememberAllFolds();
        ResetSemanticSession();
        // Local History hears what the folder watcher heard last before the folder's history is written and let go of.
        TellHistory();
        var session = Session;
        Task checks = IsLastWindow ? FinishUpdateCheck() : Task.CompletedTask;
        // Waited for before the close came this far, but for what the system's shutdown saved.
        var copy = TrashWork;
        copy?.Cancel();
        Task landings = Task.WhenAll(documents.Values.Select(d => d.Landing).Append(copy?.Ended ?? Task.CompletedTask));
        string? gitRoot = Vcs.Repository?.Root ?? closingGitRoot;
        Task gitEnd = (IsLastWindow || args.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown || SystemEnd.Asked) && gitRoot is not null
            ? Passenger.Vcs.GitChanges.EndAsync([gitRoot], Shell.Vcs.VcsController.GitChangesEndLimit)
            : Task.CompletedTask;
        if (session is null && stoppedLanguageClients.IsCompleted && checks.IsCompleted && landings.IsCompleted && gitEnd.IsCompleted) return;
        args.Cancel = true;
        closing = true;
        if (SystemEnd.Asked || args.CloseReason == WindowCloseReason.OSShutdown) session?.ClosesInHaste();
        Explorer.StopUpdating();
        try
        {
            await Task.WhenAll(session?.DisposeAsync().AsTask() ?? Task.CompletedTask, stoppedLanguageClients, checks, landings, gitEnd);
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
