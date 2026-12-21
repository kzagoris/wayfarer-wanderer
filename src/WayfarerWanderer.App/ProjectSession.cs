using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

public sealed partial class ProjectSession : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? operation;
    private Task? disposal;
    private readonly WorkspaceImportSession importer;

    /// <summary>For tests, which hold its writes.</summary>
    internal WorkspaceImportSession Imports => importer;

    private readonly JvmBuild build;
    private readonly JvmLaunch launch = new();
    private readonly LaunchConfigurationStore launches;

    private readonly Func<BuildToolWindow> buildWindow;
    private readonly Func<TestToolWindow> testWindow;
    private readonly Func<DebugToolWindow> debugWindow;
    private readonly Func<RunToolWindow>? runWindow;

    public ProjectSession(string root, BuildToolWindow buildWindow, TestToolWindow testWindow, DebugToolWindow debugWindow,
        RunToolWindow? runWindow = null)
        : this(root, () => buildWindow, () => testWindow, () => debugWindow, runWindow is null ? null : () => runWindow)
    {
    }

    internal ProjectSession(string root, Func<BuildToolWindow> buildWindow, Func<TestToolWindow> testWindow, Func<DebugToolWindow> debugWindow,
        Func<RunToolWindow>? runWindow = null, IWorkspaceImporter? evaluates = null, JvmBuild? builds = null, string? cache = null)
    {
        build = builds ?? new JvmBuild();
        Root = Path.GetFullPath(root);
        this.runWindow = runWindow;
        this.buildWindow = buildWindow;
        this.testWindow = testWindow;
        this.debugWindow = debugWindow;
        launches = new LaunchConfigurationStore(Path.Combine(Root, ".wayfarer", "launches"));
        // The last good model is kept in the IDE's state for this folder, never in the repository.
        string? cacheFile = cache ?? (EditorApplication.State is { } state
            ? Path.Combine(ProjectState.FolderOf(state.Root, Root), WorkspaceModelCache.FileName)
            : null);
        GradleRuns = new GradleRunConfigurations(cacheFile is null
            ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, "gradle-runs.json"));
        RecentCommands = new RecentCommands(cacheFile is null
            ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, "run-commands.json"));
        GitKept = new KeptFile<GitKept>(cacheFile is null
            ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, "git-kept.json"), () => new GitKept());
        CommitMessages = new CommitMessages(GitKept);
        importer = new WorkspaceImportSession(evaluates, cacheFile);
        // Off the thread it is told on: the session tells nothing else meanwhile, and closing it waits.
        importer.InputsChanged += () => IdeErrors.Observe(Task.Run(ReimportAsync));
        // Every import leaves a line in the log as it starts and as it ends, whatever ended it, and the window hears both.
        importer.Started += generation =>
        {
            IdeLog.Write(IdeLog.Ide, $"Importing {Root} (generation {generation})");
            OnUi(() => ImportStarted?.Invoke(generation));
        };
        importer.Stepped += step => OnUi(() => ImportStepped?.Invoke(step));
        importer.Printed += line => OnUi(() => ImportPrinted?.Invoke(line));
        importer.Ended += ending =>
        {
            IdeLog.Write(IdeLog.Ide, ending.Said);
            OnUi(() => ImportEnded?.Invoke(ending));
        };
    }

    /// <summary>An import of the folder began, on the UI thread.</summary>
    public event Action<long>? ImportStarted;

    /// <summary>The step the running import is on, on the UI thread.</summary>
    public event Action<ImportStep>? ImportStepped;

    /// <summary>A line the running import's build tool printed, on the UI thread.</summary>
    public event Action<ImportOutput>? ImportPrinted;

    /// <summary>An import ended, once for each started, on the UI thread.</summary>
    public event Action<ImportEnding>? ImportEnded;

    /// <summary>Whether an import of the folder is running now.</summary>
    public bool IsImporting => importer.IsImporting;

    /// <summary>Raised on the UI thread, once, when an import the window did not ask for (a build file changed) gave the session
    /// the model it has. One that failed leaves the model as it was, now stale, and <see cref="ImportEnded"/> says why.</summary>
    public event Action? SnapshotChanged;

    /// <summary>A build ran to its end, passed (true) or failed: not one cancelled. On the UI thread.</summary>
    public event Action<bool>? BuildEnded;

    /// <summary>A test run ended, not one cancelled. On the UI thread.</summary>
    public event Action<TestRunResult>? TestsEnded;

    /// <summary>Whether the model shown is older than the build files: an import failed or is running.</summary>
    public bool IsStale => importer.State.IsStale;

    /// <summary>Whether all of the model is of the last import that read the build files: what edits files all over the project
    /// (a rename) waits until it is.</summary>
    public bool IsWhole => !IsStale && Snapshot is not { IsPartlyOld: true };

    /// <summary>Opens the trusted folder with the model kept from the last run when it still stands, else imports it.</summary>
    public async Task<WorkspaceSnapshot?> OpenAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token, cancellationToken);
        return await importer.OpenAsync(Root, combined.Token);
    }

    /// <summary>Imports again unasked and tells the window of the model that comes of it, if it is still the session's by then. Of an
    /// import that gives none <see cref="ImportEnded"/> tells: a newer one, asked for since, has its own model told of.</summary>
    internal async Task ReimportAsync()
    {
        WorkspaceSnapshot snapshot;
        try
        {
            snapshot = await ImportAsync();
        }
        catch (Exception ended) when (ended is OperationCanceledException || ended is ObjectDisposedException && lifetime.IsCancellationRequested)
        {
            return;
        }
        OnUi(() =>
        {
            if (!lifetime.IsCancellationRequested && IsTrusted && ReferenceEquals(snapshot, Snapshot)) SnapshotChanged?.Invoke();
        });
    }

    /// <summary>The model a build, test or run uses: once any import of this folder has ended, so the two never run side
    /// by side, and once the login shell's environment stands, which the commands made from it copy; the window's Cancel
    /// ends the wait.</summary>
    private async Task<WorkspaceSnapshot> SnapshotForWorkAsync(CancellationToken cancellationToken)
    {
        await ShellReady.Landed.WaitAsync(cancellationToken);
        await WaitForImportAsync(cancellationToken);
        return Snapshot ?? await ImportAsync(cancellationToken);
    }

    public string Root { get; }

    public WorkspaceSnapshot? Snapshot => importer.State.Current;

    public BuildToolWindow BuildWindow => buildWindow();

    public TestToolWindow TestWindow => testWindow();

    public DebugToolWindow DebugWindow => debugWindow();

    /// <summary>Where Run starts the program, in a console that takes its input; without one its output goes to Build.</summary>
    public RunToolWindow? RunWindow => runWindow?.Invoke();

    public ILaunchConfigurationStore Launches => launches;

    /// <summary>The configuration saved for a main class, for what is asked again and again (a button's state).</summary>
    internal JvmLaunchConfiguration? SavedLaunch(string module, string mainClass) => launches.Find(module, mainClass);

    public bool IsRunning => operation is not null;

    public bool IsTrusted => WorkspaceTrust.Trusts(Root);

    internal Task WaitForImportAsync(CancellationToken cancellationToken) => importer.WhenIdleAsync(cancellationToken);

    public async Task<WorkspaceSnapshot> ImportAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token, cancellationToken);
        WorkspaceSnapshot snapshot = await importer.RefreshAsync(Root, combined.Token)
            ?? throw new OperationCanceledException(combined.Token);
        return snapshot;
    }

    /// <summary>The project's name, as the window's title shows it.</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Root));

    /// <summary>Runs a build task on one module alone (a Gradle root project without its subprojects), with the modules
    /// it needs, its output in the Build tool window.</summary>
    public async Task<ProcessResult> BuildModuleAsync(string module, string task = "classes", CancellationToken cancellationToken = default)
    {
        WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(cancellationToken);
        string target = snapshot.Module(module)?.Name ?? module;
        return await BuildAsync(JvmBuild.ModuleOnly(snapshot, module), task, cancellationToken: cancellationToken,
            heading: task is "classes" or "compile" ? $"Building {target}…" : null);
    }

    internal GradleRunConfigurations GradleRuns { get; }

    /// <summary>The command lines Run Anything ran here, the latest first.</summary>
    internal RecentCommands RecentCommands { get; }

    /// <summary>What the folder keeps of its Git: the stashes checkouts left to unstash on the way back, and the messages
    /// committed here.</summary>
    internal KeptFile<GitKept> GitKept { get; }

    /// <summary>The messages committed from the Commit window, each repository's newest first.</summary>
    internal CommitMessages CommitMessages { get; }

    internal async Task<IReadOnlyList<string>> DiscoverGradleTasksAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(combined.Token);
        return await build.DiscoverGradleTasksAsync(snapshot, combined.Token);
    }

    /// <summary>Runs a saved Gradle task configuration (see <see cref="JvmBuild.SavedTaskRequest"/>) at the project's root,
    /// its output in the Build tool window under <paramref name="heading"/>.</summary>
    public async Task<ProcessResult> RunSavedGradleTaskAsync(string task, IReadOnlyList<string> arguments, string heading,
        CancellationToken cancellationToken = default)
    {
        WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(cancellationToken);
        return await BuildAsync(snapshot, JvmBuild.SavedTaskRequest(Root, task, arguments), heading, cancellationToken);
    }

    /// <summary>Has the build write the generated sources that are missing (<see cref="GeneratedSources"/>), its output in the
    /// Build tool window.</summary>
    public async Task<ProcessResult> GenerateSourcesAsync(IReadOnlyList<GeneratedSourceRoot> roots, CancellationToken cancellationToken = default)
    {
        WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(cancellationToken);
        return await BuildAsync(snapshot, GeneratedSources.Request(snapshot, roots), "Generating sources…", cancellationToken);
    }

    /// <summary>Runs a build task on a module, or on the whole project for <c>"."</c>, its output in the Build tool window
    /// under <paramref name="heading"/> (Building core…, by default).</summary>
    public async Task<ProcessResult> BuildAsync(
        string module,
        string task = "classes",
        IReadOnlyList<string>? arguments = null,
        CancellationToken cancellationToken = default,
        string? heading = null)
    {
        WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(cancellationToken);
        return await BuildAsync(snapshot, new JvmBuildRequest(Root, module, task, arguments ?? []), heading, cancellationToken);
    }

    /// <summary>Runs <paramref name="request"/> on <paramref name="snapshot"/>, its output in the Build tool window under
    /// <paramref name="heading"/> (by default one made from its module and task).</summary>
    private async Task<ProcessResult> BuildAsync(WorkspaceSnapshot snapshot, JvmBuildRequest request, string? heading, CancellationToken cancellationToken)
    {
        CancellationTokenSource running = BeginOperation(cancellationToken);
        string target = request.Module == "." ? Name : snapshot.Module(request.Module)?.Name ?? request.Module;
        heading ??= request.Task is "classes" or "compile"
            ? $"Building {target}…"
            : $"Building {target} ({request.Task})…";
        System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            OnUi(() =>
            {
                BuildWindow.Reset();
                BuildWindow.Append(heading);
            });
            ProcessResult built = await build.RunAsync(
                snapshot,
                request,
                output => OnUi(() => BuildWindow.Append(output.Line)),
                running.Token);
            elapsed.Stop();
            OnUi(() =>
            {
                BuildWindow.Append(built.ExitCode == 0
                    ? $"Build succeeded in {FormatElapsed(elapsed.Elapsed)}."
                    : $"Build failed (exit code {built.ExitCode}) in {FormatElapsed(elapsed.Elapsed)}.");
                BuildEnded?.Invoke(built.ExitCode == 0);
            });
            return built;
        }
        catch (OperationCanceledException)
        {
            OnUi(() => BuildWindow.Append("Build cancelled."));
            throw;
        }
        catch (UntrustedFolderException)
        {
            throw;
        }
        catch (Exception error)
        {
            elapsed.Stop();
            OnUi(() =>
            {
                BuildWindow.Append($"Build failed: {error.Message}");
                BuildEnded?.Invoke(false);
            });
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, error.Message)], elapsed.Elapsed);
        }
        finally
        {
            EndOperation(running);
        }
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < 1)
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} ms", Math.Max(0, (int)Math.Round(elapsed.TotalMilliseconds)));
        }
        if (elapsed.TotalMinutes < 1)
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0} s", elapsed.TotalSeconds);
        }
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} m {1} s", (int)elapsed.TotalMinutes, elapsed.Seconds);
    }

    /// <summary>Runs the tests <paramref name="selector"/> selects (see <see cref="RunTestsAsync"/>).</summary>
    public Task<TestRunResult> TestAsync(
        TestSelector selector,
        CancellationToken cancellationToken = default) =>
        RunTestsAsync(selector, null, cancellationToken);

    /// <summary>The UI inspector agent attached to the currently running program, if any.</summary>
    internal JvmUiInspector? ActiveRunInspector { get; private set; }

    public Task<ProcessResult> RunAsync(
        JvmLaunchConfiguration configuration,
        CancellationToken cancellationToken = default) =>
        RunAsync(configuration, null, cancellationToken);

    /// <summary>Runs a configuration, with the profiler where <paramref name="profile"/> says how much it samples.</summary>
    private async Task<ProcessResult> RunAsync(
        JvmLaunchConfiguration configuration,
        ProfilerReservation? profile,
        CancellationToken cancellationToken)
    {
        WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(cancellationToken);
        if (profile is not null && JvmProfilingLaunch.WhyNot(snapshot, configuration) is { } refused)
        {
            throw new ProfilerFailure(refused + ".");
        }
        CancellationTokenSource running = BeginOperation(cancellationToken);
        System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        JvmUiInspector? inspector = null;
        bool buildsFirst = JvmLaunch.BuildsBeforeLaunch(snapshot, configuration);
        bool usesBuildWindow = RunWindow is null || buildsFirst;
        bool buildFinished = false;
        try
        {
            if (usesBuildWindow)
            {
                string target = configuration.Module == "."
                    ? Name
                    : snapshot.Module(configuration.Module)?.Name ?? configuration.Module;
                string heading = buildsFirst ? $"Building {target}…" : $"Running {target}…";
                OnUi(() =>
                {
                    BuildWindow.Reset();
                    BuildWindow.Append(heading);
                });
            }
            JvmLaunchConfiguration effective = configuration;
            string? agent = null;
            if (configuration.BuildTask.Length == 0
                && await PrepareUiInspectorAsync(snapshot, configuration, running.Token) is { } preparedInspector)
            {
                inspector = preparedInspector.Inspector;
                agent = preparedInspector.AgentArg;
                ActiveRunInspector = inspector;
                if (profile is null)
                {
                    effective = configuration with { VmOptions = [agent, .. configuration.VmOptions] };
                }
            }
            if (profile is not null)
            {
                JcmdClient jcmd = ProfilerTool(snapshot, configuration.Module);
                JvmProfilingRecording recording = JvmProfilingRecording.New(ProfilerState, SimpleName(configuration.MainClass), profile.Preset);
                JvmProfilingPlan plan = await WaitWithStopLimitAsync(
                    JvmProfilingLaunch.PrepareAsync(snapshot, configuration, recording, agent,
                        output => OnUi(() => BuildWindow.Append(output.Line)), build, running.Token),
                    running.Token,
                    ProfileStopLimit,
                    "The profiled program did not stop in time, and may still be running.");
                running.Token.ThrowIfCancellationRequested();
                try
                {
                    buildFinished = true;
                    if (buildsFirst)
                    {
                        elapsed.Stop();
                        OnUi(() =>
                        {
                            BuildWindow.Append($"Build succeeded in {FormatElapsed(elapsed.Elapsed)}.");
                            BuildEnded?.Invoke(true);
                        });
                    }
                    return await FollowProfiledAsync(plan, jcmd, recording, configuration, profile, running.Token);
                }
                finally
                {
                    plan.Handoff?.Delete();
                }
            }
            if (RunWindow is null)
            {
                return await launch.RunAsync(
                    snapshot,
                    effective,
                    output => OnUi(() => BuildWindow.Append(output.Line)),
                    running.Token);
            }
            JvmPreparedLaunch prepared = await launch.PrepareAsync(
                snapshot,
                effective,
                output => OnUi(() => BuildWindow.Append(output.Line)),
                running.Token);
            if (prepared.Start is not { } start)
            {
                ProcessResult failed = prepared.Failed!;
                elapsed.Stop();
                OnUi(() =>
                {
                    BuildWindow.Append($"Build failed (exit code {failed.ExitCode}) in {FormatElapsed(elapsed.Elapsed)}.");
                    BuildEnded?.Invoke(false);
                });
                return failed;
            }
            buildFinished = true;
            if (buildsFirst)
            {
                elapsed.Stop();
                OnUi(() =>
                {
                    BuildWindow.Append($"Build succeeded in {FormatElapsed(elapsed.Elapsed)}.");
                    BuildEnded?.Invoke(true);
                });
            }
            System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
            await using IJvmProgram program = await RunWindow.Console.StartAsync(start, running.Token);
            TrackProgram(configuration.MainClass, program, JvmProfilingLaunch.Direct(snapshot, configuration));
            int exitCode = await program.Exited.WaitAsync(running.Token);
            return new ProcessResult(exitCode, [], time.Elapsed);
        }
        catch (OperationCanceledException)
        {
            if (usesBuildWindow && !buildFinished)
            {
                OnUi(() => BuildWindow.Append("Build cancelled."));
            }
            throw;
        }
        catch (UntrustedFolderException)
        {
            throw;
        }
        catch (ProfilerFailure) when (profile is not null)
        {
            // The program was not started: the profiler's window says why.
            throw;
        }
        catch (TimeoutException stuck) when (buildFinished)
        {
            // The program, and not its build, did not end.
            OnUi(() => BuildWindow.AppendError(stuck.Message));
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, stuck.Message)], elapsed.Elapsed);
        }
        catch (Exception error)
        {
            elapsed.Stop();
            OnUi(() =>
            {
                if (!usesBuildWindow)
                {
                    BuildWindow.Reset();
                }
                BuildWindow.Append($"Build failed: {error.Message}");
                BuildEnded?.Invoke(false);
            });
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, error.Message)], elapsed.Elapsed);
        }
        finally
        {
            runningProgram = null;
            try
            {
                if (ReferenceEquals(ActiveRunInspector, inspector))
                {
                    ActiveRunInspector = null;
                }
                inspector?.Dispose();
            }
            catch (Exception)
            {
            }
            finally
            {
                EndOperation(running);
            }
        }
    }

    internal static async Task<(JvmUiInspector Inspector, string AgentArg)?> PrepareUiInspectorAsync(
        WorkspaceSnapshot snapshot,
        JvmLaunchConfiguration configuration,
        CancellationToken cancel)
    {
        if (!JvmUiInspector.SupportsTarget(snapshot, configuration))
        {
            return null;
        }
        try
        {
            string jar = await JvmUiInspector.EnsureAgentJarAsync(snapshot.ToolingToolchain.Home, cancel);
            JvmUiInspector inspector = JvmUiInspector.Create(Shell.State.StateStore.DefaultRoot);
            return (inspector, inspector.AgentArgument(jar));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Never prevent an ordinary Run or Debug if the optional UI inspector cannot be built.
            return null;
        }
    }

    /// <summary>Why an import ended as its window let its folder go.</summary>
    public const string FolderClosed = WorkspaceImportSession.Closed;

    public async Task CancelAsync() => await CancelAsync("Stop was pressed");

    private async Task CancelAsync(string why)
    {
        await importer.CancelAsync(why);
        CancellationTokenSource? current = operation;
        if (current is not null)
        {
            // One cancellation ends the whole operation: a build, a test run, or a test debug's build and
            // debugger together (both are linked to the reserved operation for its entire lifecycle).
            await current.CancelAsync();
        }
        if (pendingTestDebug is { } pending && !ReferenceEquals(pending, current))
        {
            pending.Cancel();
        }
        if (debugWork is { } cleanup) await cleanup;
        // A profiled program's recording is written before the program is ended. Wait slightly past ProfileStopLimit so
        // an abandoned preparation releases its operation and reservation slots before Stop returns.
        if (profileWork is { } profiled && !await EndsAsync(profiled, ProfileStopLimit + TimeSpan.FromMilliseconds(200)))
        {
            if (current is not null)
            {
                Interlocked.CompareExchange(ref operation, null, current);
            }
            AbandonPendingProfilerReservation();
            OnUi(() => BuildWindow.AppendError("The profiled program did not stop in time, and may still be running."));
        }
    }

    private async Task<T> WaitWithStopLimitAsync<T>(Task<T> task, CancellationToken cancel, TimeSpan limit, string timedOutMessage)
    {
        if (!cancel.CanBeCanceled)
        {
            return await task;
        }
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (cancel.Register(() => cancelled.TrySetResult()))
        {
            if (await Task.WhenAny(task, cancelled.Task) == task)
            {
                return await task;
            }
        }
        if (await Task.WhenAny(task, Task.Delay(limit)) == task)
        {
            return await task;
        }
        _ = task.ContinueWith(failed => _ = failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        OnUi(() => BuildWindow.AppendError(timedOutMessage));
        throw new OperationCanceledException(cancel);
    }

    public void Trust() => WorkspaceTrust.Trust(Root);

    public ValueTask DisposeAsync() => new(disposal ??= DisposeSessionAsync());

    private async Task DisposeSessionAsync()
    {
        await LetGoOfMarksAsync();
        // The reason first, so the import's ending says what ended it.
        await importer.CancelAsync(FolderClosed);
        await lifetime.CancelAsync();
        await CancelAsync(FolderClosed);
        // One attached to goes on running, its recording ended.
        if (Profiling is { } live) await live.DisposeAsync();
        Task? memory;
        lock (profilerGate)
        {
            memory = memoryWork;
        }
        if (memory is not null) await EndsAsync(memory, BuildStopLimit);
        RetryHeapDumpCleanup();
        // The window lets its folder go: a project host that serves no other window's folder ends with it.
        importer.Dispose();
        // A model being written is not put in the cache's place any more: its file is let go of and taken away.
        await importer.WhenWrittenAsync();
        await ProjectHosts.ReleaseAsync(Root);
        lifetime.Dispose();
    }

    private CancellationTokenSource BeginOperation(CancellationToken cancellationToken)
    {
        if (lifetime.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(ProjectSession));
        }
        CancellationTokenSource next = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token, cancellationToken);
        if (Interlocked.CompareExchange(ref operation, next, null) is not null)
        {
            next.Dispose();
            throw new InvalidOperationException("Another workspace command is running.");
        }
        return next;
    }

    private void EndOperation(CancellationTokenSource ended)
    {
        Interlocked.CompareExchange(ref operation, null, ended);
        ended.Dispose();
    }

    internal CancellationTokenSource BeginOperationForAgent(CancellationToken cancellationToken = default) =>
        BeginOperation(cancellationToken);

    internal void EndOperationForAgent(CancellationTokenSource ended) => EndOperation(ended);

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
