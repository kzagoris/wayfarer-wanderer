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
    /// <summary>The imports of the folder's own build, whose events are the window's, and of the builds linked in it, which leave lines in the log alone.</summary>
    private readonly LinkedImports linked;

    /// <summary>The imports of the folder's own build.</summary>
    internal WorkspaceImportSession Imports => linked.Own;

    /// <summary>The builds linked in the folder: for tests alone so far, as nothing shows them.</summary>
    internal LinkedImports Linked => linked;

    private readonly JvmBuild build;
    private readonly JvmLaunch launch;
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
        Func<RunToolWindow>? runWindow = null, Func<IWorkspaceImporter>? evaluates = null, JvmBuild? builds = null, string? cache = null)
    {
        build = builds ?? new JvmBuild();
        build.Ended += () => OnUi(() => BuildRan?.Invoke());
        launch = new JvmLaunch(build);
        Root = Path.GetFullPath(root);
        this.runWindow = runWindow;
        this.buildWindow = buildWindow;
        this.testWindow = testWindow;
        this.debugWindow = debugWindow;
        MainRun = SelectedRun = CurrentRun = new ProgramRun(this, isBeside: false);
        MainDebug = SelectedDebug = new DebugRun(this, isBeside: false, debugWindow);
        launches = new LaunchConfigurationStore(Path.Combine(Root, ".wayfarer", "launches"));
        // The last good model is kept in the IDE's state for this folder, never in the repository.
        string? cacheFile = cache ?? (EditorApplication.State is { } state
            ? Path.Combine(ProjectState.FolderOf(state.Root, Root), WorkspaceModelCache.FileName)
            : null);
        GradleRuns = new GradleRunConfigurations(cacheFile is null
            ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, "gradle-runs.json"), Root, () => linked?.HasLinks == true, () => linked?.KeepsLinks == true);
        TerminalNames = new(cacheFile is null ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, Shell.Terminal.TerminalTabsState.FileName));
        KeptRuns = new KeptRuns(cacheFile is null ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, RunsState.FileName));
        RecentCommands = new RecentCommands(cacheFile is null
            ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, "run-commands.json"));
        GitKept = new KeptFile<GitKept>(cacheFile is null
            ? null : Path.Combine(Path.GetDirectoryName(cacheFile)!, "git-kept.json"), () => new GitKept());
        CommitMessages = new CommitMessages(GitKept);
        // An agent's own Wayfarer keeps none of the folder's state: what the person held back is read from theirs.
        HeldBack = new HeldBack(GitKept, cacheFile is null && EditorApplication.StandsStill
            ? Path.Combine(ProjectState.FolderOf(StateStore.DefaultRoot, Root), "git-kept.json") : null);
        linked = new LinkedImports(Root, evaluates ?? (() => new ProjectHostImporter()), cacheFile);
        linked.Said += line => IdeLog.Write(IdeLog.Ide, line);
        WorkspaceImportSession importer = linked.Own;
        // Off the thread it is told on: the session tells nothing else meanwhile, and closing it waits.
        importer.InputsChanged += () => IdeErrors.Observe(Task.Run(async () =>
        {
            try { await ReimportAsync(isForWritten: true); }
            // A build file that is wrong is no fault of the IDE's, and ImportEnded has told of it.
            catch (ProjectHostFailed) { }
        }));
        linked.OwnAgain += () => IdeErrors.Observe(Task.Run(async () =>
        {
            try { await ReimportAsync(); }
            // The folder has no build: it is refused as any such folder is, and ImportEnded has told of it.
            catch (ProjectHostFailed) { }
        }));
        linked.OwnGone += () => OnUi(() =>
        {
            if (!lifetime.IsCancellationRequested && WhyNoBuild is not null) SnapshotChanged?.Invoke();
        });
        importer.Prepared += snapshot => OnUi(() =>
        {
            if (!lifetime.IsCancellationRequested && ReferenceEquals(snapshot, Snapshot)) AnswersReady?.Invoke(snapshot);
        });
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
    public bool IsImporting => Imports.IsImporting;

    /// <summary>Raised on the UI thread, once, when an import the window did not ask for (a build file changed) gave the session
    /// the model it has, or the folder was found to have no build of its own any more (<see cref="WhyNoBuild"/>), whoever asked. One that failed leaves the model as it was, now stale, and <see cref="ImportEnded"/> says why.</summary>
    public event Action? SnapshotChanged;

    /// <summary>The answers of the session's model are made (<see cref="WorkspaceSnapshot.ReadyQueries"/>), on the UI thread, while it is still that model:
    /// what was shown before them, by the folders' paths alone, is asked again.</summary>
    public event Action<WorkspaceSnapshot>? AnswersReady;

    /// <summary>A build ran to its end, passed (true) or failed: not one cancelled. On the UI thread.</summary>
    public event Action<bool>? BuildEnded;

    /// <summary>The build tool ran and ended, for a build, a run, a debugged or profiled program, tests or a preview, however it did, stopped too: what it made is on the disk. On the UI thread.</summary>
    internal event Action? BuildRan;

    /// <summary>A test run ended, not one cancelled. On the UI thread.</summary>
    public event Action<TestRunResult>? TestsEnded;

    /// <summary>Whether the model shown is older than the build files: an import failed or is running. It is of the folder's own build, as
    /// <see cref="IsImporting"/> and <see cref="IsWhole"/> are, whatever becomes of a build linked in it.</summary>
    public bool IsStale => !linked.IsContainer && Imports.State.IsStale;

    /// <summary>Whether all of the model is of the last import that read the build files: what edits files all over the project
    /// (a rename) waits until it is.</summary>
    public bool IsWhole => !IsStale && Snapshot is not { IsPartlyOld: true };

    /// <summary>Why an edit of files all over the project waits, in words; null where the model is whole, and where there is none to be old.</summary>
    internal string? WhyNotWhole() => Snapshot is null || IsWhole ? null
        : IsStale ? IsImporting ? "The project is being read again: wait for it to end" : "The project's model is older than its build files: reload the project first"
        : "Some modules could not be read, and what is known of them is of an earlier import: correct their build files and reload the project first";

    /// <summary>Opens the trusted folder with the model kept from the last run when it still stands, else imports it.</summary>
    public async Task<WorkspaceSnapshot?> OpenAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token, cancellationToken);
        return await linked.OpenAsync(combined.Token);
    }

    /// <summary>Imports again unasked and tells the window of the model that comes of it, if it is still the session's by then. Of an
    /// import that gives none <see cref="ImportEnded"/> tells: a newer one, asked for since, has its own model told of.</summary>
    /// <param name="isForWritten">Whether its build files were written, and nothing else asks: nothing is imported where the model has them by now.</param>
    internal async Task ReimportAsync(bool isForWritten = false)
    {
        WorkspaceSnapshot? snapshot;
        try
        {
            snapshot = await ImportOwnAsync(isForWritten: isForWritten);
        }
        catch (Exception ended) when (ended is OperationCanceledException || ended is ObjectDisposedException && lifetime.IsCancellationRequested)
        {
            return;
        }
        // In the queue even on the UI thread: that the import ended was posted there, and what awaited it may come before what was posted.
        // There it is waited for, so that the model has been told of once this is done.
        if (Dispatcher.UIThread.CheckAccess()) await Dispatcher.UIThread.InvokeAsync(Tell, DispatcherPriority.Default);
        else Dispatcher.UIThread.Post(Tell);

        void Tell()
        {
            // That there is none was told as it was found.
            if (!lifetime.IsCancellationRequested && IsTrusted && snapshot is not null && ReferenceEquals(snapshot, Snapshot)) SnapshotChanged?.Invoke();
        }
    }

    /// <summary>The build that a selection is of, with the model that is worked from: once that build's import has ended, so the two never run side by side, and once the
    /// login shell's environment stands, which the commands made from it copy; the window's Cancel ends the wait.</summary>
    /// <param name="selection">What is worked on.</param>
    /// <param name="running">The operation the model is for: a Stop that ended the import it waited for ends it too, whichever of the two
    /// is heard of first.</param>
    /// <param name="starting">What else ends the wait, linked to the operation's token; that alone where there is none.</param>
    /// <param name="isQuestion">Whether the build is only asked something beside what the window runs: no console shows it, and it is followed all the same.</param>
    /// <exception cref="SelectionRefusedException">There is none, or it cannot be told, and why.</exception>
    private async Task<SelectedBuild> BuildForWorkAsync(WorkSelection selection, CancellationTokenSource running, CancellationToken? starting = null, bool isQuestion = false)
    {
        CancellationToken cancel = starting ?? running.Token;
        int before = Volatile.Read(ref stops);
        await ShellReady.Landed.WaitAsync(cancel);
        try
        {
            SelectedBuild of = await linked.SelectedAsync(selection, cancel, StoppedAsync);
            if (!isQuestion && !SelectionOwners.Same(WorkedOn, of.Owner))
            {
                WorkedOn = of.Owner;
                OnUi(() => WorkedOnChanged?.Invoke());
            }
            FollowBuild(running, of, isQuestion);
            return of;
        }
        finally
        {
            await StoppedAsync();
        }

        // Stop ended the import it waited for, which may have left no model: what is told is that it was stopped, and no other import is begun.
        async Task StoppedAsync()
        {
            // A copy has a Stop of its own, and is not ended by another's.
            if (Volatile.Read(ref stops) != before && !copies.Any(copy => copy.Operation == running)) await running.CancelAsync();
            cancel.ThrowIfCancellationRequested();
        }
    }

    /// <summary>The build that was worked on last, as a selection states it: what a console shows is its output. Null while nothing is linked.</summary>
    internal JvmOwnerKey? WorkedOn { get; private set; }

    /// <summary><see cref="WorkedOn"/> is another; on the UI thread.</summary>
    internal event Action? WorkedOnChanged;

    /// <summary>The folder a build's wrapper is run in: the linked build's own, or the opened one.</summary>
    private string FolderOf(SelectedBuild of) => of.IsLink ? of.Snapshot.Root : Root;

    /// <summary>What a whole build is called in what is said of its work.</summary>
    private string NameOf(SelectedBuild of) => of.IsLink ? of.Called : Name;

    /// <summary>Says that an older model is worked from, of the build that is worked on, in the Build window.</summary>
    private void SayOlderModel(SelectedBuild of, JvmModuleKey? module)
    {
        if ((of.IsLink ? of.Older ?? PartlyOlder(of.Snapshot, module) : OlderModel(of.Snapshot, module)) is { } said) OnUi(() => BuildWindow.Append(said));
    }

    /// <summary>How many times Stop was pressed, or the folder closed.</summary>
    private int stops;

    /// <summary>What to say where the model that is worked from is an older one than the build files (the last import failed, or the module's
    /// own build file is wrong now); null where it is not. Work goes on from it all the same.</summary>
    private string? OlderModel(WorkspaceSnapshot snapshot, JvmModuleKey? module) =>
        IsStale ? "The project's last import failed: this uses the model of the last import that read the build files." : PartlyOlder(snapshot, module);

    private static string? PartlyOlder(WorkspaceSnapshot snapshot, JvmModuleKey? module) =>
        module is null ? snapshot.IsPartlyOld ? "Some modules could not be read: this uses the model of the last import that read the build files." : null
        : snapshot.Retained.Contains(module) ? $"The build file of '{snapshot.Module(module)?.Name}' could not be read: this uses the model of the last import that read the build files."
        : null;

    /// <summary>Says <see cref="OlderModel"/> in the Build window, on its thread.</summary>
    private void SayOlderModel(WorkspaceSnapshot snapshot, JvmModuleKey? module)
    {
        if (OlderModel(snapshot, module) is { } said) OnUi(() => BuildWindow.Append(said));
    }

    public string Root { get; }

    /// <summary>The model of the folder's own build; null before there is one, and where the folder has none (<see cref="WhyNoBuild"/>).</summary>
    public WorkspaceSnapshot? Snapshot => linked.Snapshot;

    /// <summary>Why the trusted folder has no model and is to have none, in words: it has no build of its own, but builds linked in it. Null for
    /// any other folder, which has a model or is to be imported for one. The folder is looked at as it is opened and reloaded.</summary>
    internal string? WhyNoBuild => linked.IsContainer && IsTrusted ? NoBuild : null;

    private const string NoBuild = "The folder has no build of its own, only builds linked in it";

    public BuildToolWindow BuildWindow => buildWindow();

    public TestToolWindow TestWindow => testWindow();

    public DebugToolWindow DebugWindow => debugWindow();

    /// <summary>Where Run starts the program, in a console that takes its input; without one its output goes to Build.</summary>
    public RunToolWindow? RunWindow => runWindow?.Invoke();

    public ILaunchConfigurationStore Launches => launches;

    /// <summary>The configuration saved for what is about to run (<see cref="JvmTarget.Saved"/>), for what is asked again and again (a
    /// button's state).</summary>
    internal JvmLaunchConfiguration? SavedLaunch(WorkspaceSnapshot snapshot, JvmLaunchConfiguration wanted) => JvmTarget.Saved(launches.Kept(), snapshot, wanted, Linked);

    /// <summary>Whether a program, a build or tests run: nothing but another copy of a program starts then.</summary>
    /// <remarks>Not a shell command that runs, beside which anything may start.</remarks>
    public bool IsRunning => operation is not null || copies.Any(copy => copy is { IsActive: true, IsShell: false });

    public bool IsTrusted => WorkspaceTrust.Trusts(Root);

    internal Task WaitForImportAsync(CancellationToken cancellationToken) => Imports.WhenIdleAsync(cancellationToken);

    /// <summary>Imports the folder's own build, for what needs its model: throws, saying so, where the folder has none (<see cref="WhyNoBuild"/>).</summary>
    public async Task<WorkspaceSnapshot> ImportAsync(CancellationToken cancellationToken = default) =>
        await ImportOwnAsync(cancellationToken) ?? throw new InvalidOperationException(NoBuild + ".");

    /// <summary>Imports the folder's own build, for a reload; null, and nothing imported, where the folder has none (<see cref="WhyNoBuild"/>).</summary>
    internal async Task<WorkspaceSnapshot?> ImportOwnAsync(CancellationToken cancellationToken = default, bool isForWritten = false)
    {
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token, cancellationToken);
        return await linked.ImportAsync(combined.Token, isForWritten)
            ?? (linked.IsContainer ? null : throw new OperationCanceledException(combined.Token));
    }

    /// <summary>The project's name, as the window's title shows it.</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Root));

    /// <summary>Runs a build task on one module alone (a Gradle root project without its subprojects), with the modules
    /// it needs, its output in the Build tool window. The module is the <paramref name="owner"/>'s, or of the one build that has it.</summary>
    public async Task<ProcessResult> BuildModuleAsync(string module, string task = "classes", IReadOnlyList<string>? arguments = null,
        CancellationToken cancellationToken = default, JvmOwnerKey? owner = null, bool isNamed = false) =>
        // "." is the root module here; the whole project is BuildAsync's.
        await BuildAsync(module is "." or ":" && owner is null ? WorkSelection.Opened : WorkSelection.OfModule(owner, module),
            of => JvmBuildRequest.Of(JvmTarget.To(of.Snapshot, module is "." or ":" ? module : of.Name), task, arguments), null, cancellationToken, isNamed);

    /// <summary>Builds what a file is of, for what is drawn of it: the module, set and task there are once any import has ended.</summary>
    public async Task<ProcessResult> BuildFileAsync(string path, CancellationToken cancellationToken = default) =>
        await BuildAsync(WorkSelection.OfFile(path), of => JvmBuildRequest.Of(JvmTarget.OfFile(of.Snapshot, path)
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} is in no module of this project.")), null, cancellationToken);

    internal GradleRunConfigurations GradleRuns { get; }

    /// <summary>The command lines Run Anything ran here, the latest first.</summary>
    internal RecentCommands RecentCommands { get; }

    /// <summary>What the folder keeps of its Git: the stashes checkouts left to unstash on the way back, the messages
    /// committed here and the files held back.</summary>
    internal KeptFile<GitKept> GitKept { get; }

    /// <summary>The messages committed from the Commit window, each repository's newest first.</summary>
    internal CommitMessages CommitMessages { get; }

    /// <summary>The files and changes unticked in the Commit window, left out of its commits and of an agent's that names no
    /// file, followed through each status read.</summary>
    internal HeldBack HeldBack { get; }

    /// <summary>The tasks of the <paramref name="owner"/>'s Gradle build, the opened folder's own where none is given.</summary>
    internal async Task<IReadOnlyList<string>> DiscoverGradleTasksAsync(CancellationToken cancellationToken, JvmOwnerKey? owner = null)
    {
        CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        Begun(combined);
        try
        {
            SelectedBuild of = await BuildForWorkAsync(WorkSelection.OfBuild(owner), combined, isQuestion: true);
            return await build.DiscoverGradleTasksAsync(of.Snapshot, combined.Token, of.IsLink ? of.Now : null, of.IsLink ? of.Owner : null);
        }
        catch (OperationCanceledException) when (EndedBefore(combined) is { } why)
        {
            throw why;
        }
        finally
        {
            LetGoOf(combined);
        }
    }

    /// <summary>Runs a saved Gradle task configuration (see <see cref="JvmBuild.SavedTaskRequest"/>) at the root of
    /// the build it is of, its output in the Build tool window under <paramref name="heading"/>.</summary>
    public async Task<ProcessResult> RunSavedGradleTaskAsync(string task, IReadOnlyList<string> arguments, string heading,
        CancellationToken cancellationToken = default, JvmOwnerKey? owner = null, string? ownerProblem = null) =>
        await BuildAsync(WorkSelection.OfTask(owner, ownerProblem, task), of => JvmBuild.SavedTaskRequest(FolderOf(of), task, arguments), heading, cancellationToken, runs: true);

    /// <summary>Has the build write the generated sources that are missing (<see cref="GeneratedSources"/>), its output in the
    /// Build tool window. They are of the <paramref name="owner"/>'s model, the opened folder's own where none is given.</summary>
    public async Task<ProcessResult> GenerateSourcesAsync(IReadOnlyList<GeneratedSourceRoot> roots, CancellationToken cancellationToken = default, JvmOwnerKey? owner = null) =>
        await BuildAsync(WorkSelection.OfBuild(owner), of => GeneratedSources.Request(of.Snapshot, roots), "Generating sources…", cancellationToken);

    /// <summary>Runs a build task on a module, or on the whole project for <c>"."</c>, its output in the Build tool window
    /// under <paramref name="heading"/> (Building core…, by default). <paramref name="isNamed"/> says that a person or an agent named the task: it may be a
    /// program, and goes on without its link.</summary>
    public async Task<ProcessResult> BuildAsync(
        string module,
        string task = "classes",
        IReadOnlyList<string>? arguments = null,
        CancellationToken cancellationToken = default,
        string? heading = null,
        JvmOwnerKey? owner = null,
        bool isNamed = false) =>
        await BuildAsync(module is "." or "" ? WorkSelection.OfBuild(owner) : WorkSelection.OfModule(owner, module),
            of => module is "." or "" ? new JvmBuildRequest(FolderOf(of), ".", task, arguments ?? [])
            : JvmBuildRequest.Of(JvmTarget.To(of.Snapshot, of.Name), task, arguments), heading, cancellationToken, isNamed);

    /// <summary>Runs what <paramref name="asked"/> makes of the build that <paramref name="selection"/> is of, once any import of it has ended, its output in the Build tool window
    /// under <paramref name="heading"/> (by default one made from its module and task). The operation is this one's from before the wait, so
    /// Stop ends it there too.</summary>
    /// <param name="selection">What build it is of.</param>
    /// <param name="asked">What is asked of that build.</param>
    /// <param name="heading">What the window says first; null for one made here.</param>
    /// <param name="cancellationToken">Ends it.</param>
    /// <param name="runs">Whether it is a task a person named, which may run a program or tests: like those it goes on without its link.</param>
    /// <param name="held">The workspace's operation where its caller has it, and ends it; null to take it here.</param>
    private async Task<ProcessResult> BuildAsync(WorkSelection selection, Func<SelectedBuild, JvmBuildRequest> asked, string? heading, CancellationToken cancellationToken, bool runs = false,
        CancellationTokenSource? held = null)
    {
        CancellationTokenSource running = held ?? BeginOperation(cancellationToken);
        System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            SelectedBuild of = await BuildForWorkAsync(selection, running);
            OnUi(BuildWindow.Reset);
            JvmBuildRequest request = asked(of);
            if (of.IsLink) request = request with { Owner = of.Owner };
            JvmTarget? only = request.Targets.Count == 1 ? request.Targets[0] : null;
            string target = only is null ? NameOf(of) : of.Label(only.Of.Name);
            heading ??= request.Task is "classes" or "compile"
                ? $"Building {target}…"
                : $"Building {target} ({request.Task})…";
            OnUi(() => BuildWindow.Append(heading));
            SayOlderModel(of, only?.Module);
            elapsed.Restart();
            ProcessResult built = await build.RunAsync(
                of.Snapshot,
                request,
                output => OnUi(() => BuildWindow.Append(output.Line)),
                held is null ? running.Token : cancellationToken,
                of.Now,
                runs ? () => Starts(running, BuildWindow.Append) : null);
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
        catch (OperationCanceledException) when (EndedBefore(running) is null)
        {
            OnUi(() => BuildWindow.Append("Build cancelled."));
            throw;
        }
        catch (OperationCanceledException) when (EndedBefore(running) is UntrustedFolderException lost)
        {
            throw lost;
        }
        catch (UntrustedFolderException)
        {
            throw;
        }
        catch (Exception error)
        {
            elapsed.Stop();
            string said = EndedBefore(running)?.Message ?? error.Message;
            OnUi(() =>
            {
                BuildWindow.Append($"Build failed: {said}");
                BuildEnded?.Invoke(false);
            });
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, said)], elapsed.Elapsed);
        }
        finally
        {
            if (held is null) EndOperation(running);
            else OnUi(() => BuildRan?.Invoke());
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

    /// <summary>The UI inspector agent attached to the program the Run window shows, if any.</summary>
    internal JvmUiInspector? ActiveRunInspector => SelectedRun.Inspector;

    public Task<ProcessResult> RunAsync(
        JvmLaunchConfiguration configuration,
        CancellationToken cancellationToken = default) =>
        RunAsync(configuration, null, null, cancellationToken);

    /// <summary>Runs a configuration, with the profiler where <paramref name="profile"/> says how much it samples; or a <paramref name="copy"/> of it
    /// beside what runs, in that one's own console, by <c>java</c> itself and on the classes there are where a program runs on them.</summary>
    private Task<ProcessResult> RunAsync(JvmLaunchConfiguration configuration, ProfilerReservation? profile, ProgramRun? copy, CancellationToken cancellationToken)
    {
        ProgramRun run = copy ?? MainRun;
        CancellationTokenSource running = Begin(run, configuration, ProgramOf(configuration), cancellationToken);
        Task<ProcessResult> work = RunAsync(run, running, configuration, profile);
        run.Work = Task.WhenAny(work);
        return work;
    }

    private async Task<ProcessResult> RunAsync(ProgramRun run, CancellationTokenSource running, JvmLaunchConfiguration configuration, ProfilerReservation? profile)
    {
        ProgramConsole? console = (run.Page ?? RunWindow?.Pages.Main)?.Console;
        System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        JvmUiInspector? inspector = null;
        // Until it is known what is started, what ends it is said in the Build window.
        bool usesBuildWindow = true, headed = false;
        bool buildFinished = false, asBuilt = false;
        try
        {
            if (!run.IsBeside)
            {
                if (console is not null && !KeptRuns.Steps(TargetOf(configuration).Key).IsEmpty) console.Reset();
                await RunBeforeAsync(TargetOf(configuration), run, running, running.Token);
            }
            WorkSelection selection = WorkSelection.Of(configuration);
            SelectedBuild of = profile is null ? await BuildForWorkAsync(selection, running) : await BuildToProfileAsync(selection, running);
            WorkspaceSnapshot snapshot = of.Snapshot;
            (JvmTarget? resolved, string? whyNot) = await JvmTarget.ForLaunchAsync(snapshot, configuration, running.Token);
            if (profile is not null && (resolved is null ? whyNot : JvmProfilingLaunch.WhyNot(resolved, configuration)) is { } refused)
            {
                throw new ProfilerFailure(refused.TrimEnd('.') + ".");
            }
            JvmTarget launched = resolved ?? throw new InvalidDataException(whyNot);
            run.Worked = new(of, launched);
            if (!run.IsBeside) worked = run.Worked;
            // Run again beside its copies, the first is one of them: nothing is compiled under those.
            asBuilt = (run.IsBeside || profile is null && configuration.BuildTask.Length == 0) && Sibling(run, of, launched) is not null;
            if (!asBuilt && WhyNotCompile(run, launched) is { } used) throw new InvalidOperationException(used + ".");
            bool isDirect = run.IsBeside || asBuilt || JvmLaunch.IsDirect(launched, configuration);
            bool buildsFirst = isDirect && !asBuilt;
            usesBuildWindow = console is null || buildsFirst;
            if (usesBuildWindow)
            {
                string target = configuration.Module == "." ? NameOf(of) : of.Label(launched.Of.Name);
                string heading = buildsFirst ? $"Building {target}…" : $"Running {target}…";
                OnUi(() =>
                {
                    BuildWindow.Reset();
                    BuildWindow.Append(heading);
                });
                headed = true;
            }
            SayOlderModel(of, launched.Module);
            elapsed.Restart();
            // Asked wherever something of it starts: the inspector's compiler, and the program.
            Action ready = JvmLaunch.Ready(launched, configuration, isDirect, of.Now, running.Token);
            // The last look before the program itself, which runs on without its link from then.
            void Go()
            {
                ready();
                Starts(running, console is null ? BuildWindow.Append : console.SayBelow);
            }
            JvmLaunchConfiguration effective = configuration;
            string? agent = null;
            if (configuration.BuildTask.Length == 0
                && await PrepareUiInspectorAsync(launched, configuration, ready, running.Token) is { } preparedInspector)
            {
                inspector = preparedInspector.Inspector;
                agent = preparedInspector.AgentArg;
                run.Inspector = inspector;
                if (profile is null)
                {
                    effective = configuration with { VmOptions = [agent, .. configuration.VmOptions] };
                }
            }
            if (profile is not null)
            {
                JcmdClient jcmd = ProfilerTool(snapshot, launched.Module);
                JvmProfilingRecording recording = JvmProfilingRecording.New(ProfilerState, RecordedAs(run.Worked, SimpleName(configuration.MainClass)), profile.Preset);
                JvmProfilingPlan plan = await WaitWithStopLimitAsync(
                    JvmProfilingLaunch.PrepareAsync(launched, configuration, recording, agent,
                        output => OnUi(() => BuildWindow.Append(output.Line)), build, of.Now, running.Token),
                    running.Token,
                    ProfileStopLimit,
                    "The profiled program did not stop in time, and may still be running.");
                try
                {
                    ready();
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
                    run.IsBuilt = plan.Handoff is null;
                    return await FollowProfiledAsync(run, plan, jcmd, recording, of, configuration, profile, Go, running.Token);
                }
                finally
                {
                    plan.Handoff?.Delete();
                }
            }
            if (console is null)
            {
                return await launch.RunAsync(
                    launched,
                    effective,
                    output => OnUi(() => BuildWindow.Append(output.Line)),
                    of.Now,
                    running.Token,
                    () => Starts(running, BuildWindow.Append));
            }
            if (!isDirect && effective.BuildTask.Length == 0)
            {
                // The build tool compiles and then runs it, all in the console: a copy waits until the file is there.
                run.StartedFile = NewStartedFile();
                effective = effective with { StartedFile = run.StartedFile };
            }
            void Print(ProcessOutput output) => OnUi(() => BuildWindow.Append(output.Line));
            JvmPreparedLaunch prepared = run.IsBeside || asBuilt
                ? await launch.PrepareBesideAsync(launched, effective, asBuilt, Print, of.Now, running.Token)
                : await launch.PrepareAsync(launched, effective, Print, of.Now, running.Token);
            if (prepared.Start is not { } start)
            {
                ProcessResult failed = prepared.Failed!;
                run.Error = "the build failed";
                elapsed.Stop();
                OnUi(() =>
                {
                    BuildWindow.Append($"Build failed (exit code {failed.ExitCode}) in {FormatElapsed(elapsed.Elapsed)}.");
                    BuildEnded?.Invoke(false);
                });
                return failed;
            }
            // This thread may have had other work since the command was made: a build whose program is not to run says no success.
            ready();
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
            await using IJvmProgram program = await console.StartAsync(start, Go, running.Token);
            TrackProgram(run, configuration.MainClass, program, isDirect);
            run.Stop = StopOf(run, () => Task.FromResult(program.AskToEnd()), console.SayBelow, program.Exited);
            run.IsBuilt = isDirect || run.StartedFile is not null;
            run.HasStarted = true;
            TellRuns();
            int exitCode = await program.Exited.WaitAsync(running.Token);
            run.ExitCode = exitCode;
            return new ProcessResult(exitCode, [], time.Elapsed);
        }
        catch (StepFailedException kept) when (profile is not null)
        {
            run.Error = kept.Message;
            throw new ProfilerFailure(kept.Message.TrimEnd('.') + ".");
        }
        catch (StepFailedException kept)
        {
            run.Error = kept.Message;
            OnUi(() =>
            {
                if (console is not null) console.Say(kept.Message);
                else BuildWindow.AppendError(kept.Message);
                StepSaid?.Invoke(kept.Message, true);
            });
            return new ProcessResult(1, [], elapsed.Elapsed);
        }
        catch (OperationCanceledException) when (EndedBefore(running) is UntrustedFolderException lost)
        {
            run.Error = lost.Message;
            throw lost;
        }
        catch (OperationCanceledException) when (EndedBefore(running) is null)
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
        catch (TargetChangedException changed) when (buildFinished)
        {
            // Who heard of the build's end, or what came as the console got ready, changed the project: the build stands.
            OnUi(() => BuildWindow.AppendError(changed.Message));
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, changed.Message)], elapsed.Elapsed);
        }
        catch (TimeoutException stuck) when (buildFinished)
        {
            // The program, and not its build, did not end.
            OnUi(() => BuildWindow.AppendError(stuck.Message));
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, stuck.Message)], elapsed.Elapsed);
        }
        catch (OperationCanceledException) when (buildFinished && EndedBefore(running) is { } left)
        {
            OnUi(() => BuildWindow.AppendError(left.Message));
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, left.Message)], elapsed.Elapsed);
        }
        catch (Exception error)
        {
            elapsed.Stop();
            string said = EndedBefore(running)?.Message ?? error.Message;
            run.Error = said;
            if (console is not null && asBuilt && !usesBuildWindow)
            {
                // Nothing was built for it: its own console says why it did not start.
                OnUi(() => console.Say(said));
                return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, said)], elapsed.Elapsed);
            }
            OnUi(() =>
            {
                if (!headed)
                {
                    BuildWindow.Reset();
                }
                BuildWindow.Append($"Build failed: {said}");
                BuildEnded?.Invoke(false);
            });
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, said)], elapsed.Elapsed);
        }
        finally
        {
            try
            {
                run.Inspector = null;
                inspector?.Dispose();
            }
            catch (Exception)
            {
            }
            finally
            {
                End(run, running);
            }
        }
    }

    internal static async Task<(JvmUiInspector Inspector, string AgentArg)?> PrepareUiInspectorAsync(
        JvmTarget target,
        JvmLaunchConfiguration configuration,
        Action ready,
        CancellationToken cancel)
    {
        if (!JvmUiInspector.SupportsTarget(target.Of, configuration))
        {
            return null;
        }
        try
        {
            string jar = await JvmUiInspector.EnsureAgentJarAsync(target.Snapshot.ToolingToolchain.Home, cancel, ready);
            // Another build of the jar may have been waited for.
            ready();
            JvmUiInspector inspector = JvmUiInspector.Create(Shell.State.StateStore.DefaultRoot);
            return (inspector, inspector.AgentArgument(jar));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not (UntrustedFolderException or TargetChangedException))
        {
            // Never prevent an ordinary Run or Debug if the optional UI inspector cannot be built. What ends the run ends it here too.
            return null;
        }
    }

    /// <summary>Why an import ended as its window let its folder go.</summary>
    public const string FolderClosed = WorkspaceImportSession.Closed;

    /// <summary>Whether the program that Stop is of was asked to end and shuts down, or is being ended.</summary>
    internal bool IsShuttingDown => StopTarget is { IsShuttingDown: true };

    /// <summary>The Stop of the program that it ends (<see cref="StopTarget"/>), while that runs.</summary>
    internal ProgramStop? RunningStop => StopTarget?.Stop;

    /// <summary>The Stop of what Run or Debug started, whichever has the workspace's operation.</summary>
    internal ProgramStop? MainStop => MainRun.Stop ?? MainDebug.Stop;

    /// <summary>How long a program asked to end is given; a test sets its own.</summary>
    internal TimeSpan? StopLimit { get; set; }

    /// <summary>Stop, as a person presses it: the current program is asked to end, and ended at the next press
    /// or once its time is up (<see cref="ProgramStop"/>); anything else (a build, a test run, an import, a profiled
    /// program) is ended at once. The other programs run on, and where only they run nothing is ended.</summary>
    internal Task StopAsync(string saying = ProgramStop.Stopping) =>
        StopTarget is { } run ? StopRunAsync(run, saying)
        : IsCommandRunning || ActiveRuns.Count == 0 ? CancelCommandAsync("Stop was pressed")
        : IsImporting ? linked.CancelAsync("Stop was pressed") : Task.CompletedTask;

    /// <summary>Stop of what Run or Debug started, or of any other command, whichever program is the current one.</summary>
    internal Task StopMainAsync(string saying) => MainStop is { } stop ? stop.PressAsync(saying) : CancelCommandAsync("Stop was pressed");

    private ProgramStop StopOf(ProgramRun run, Func<Task<bool>> ask, Action<string> say, Task<int> exited)
    {
        Func<Task> end = run.IsBeside ? () => CancelRunAsync(run) : () => CancelCommandAsync("Stop was pressed");
        return StopLimit is { } limit ? new(ask, end, say, exited) { Limit = limit } : new(ask, end, say, exited);
    }

    /// <summary>Ends whatever runs, the copies too, at once.</summary>
    public async Task CancelAsync() => await CancelAsync("Stop was pressed");

    private async Task CancelAsync(string why)
    {
        Task stepsGone = LeaveAllStepsOutAsync();
        Task copiesGone = Task.WhenAll([stepsGone, .. copies.Where(copy => copy.IsActive).Select(CancelRunAsync)]);
        await CancelCommandAsync(why, withImports: true);
        if (!await EndsAsync(copiesGone, BuildStopLimit))
        {
            OnUi(() => BuildWindow.AppendError("A copy of the program did not stop in time, and may still be running."));
        }
    }

    /// <summary>Ends the workspace's one operation, and the imports it may wait for: the copies run on. An import that a copy being started waits
    /// for goes on too.</summary>
    internal async Task CancelCommandAsync(string why, bool withImports = false)
    {
        Interlocked.Increment(ref stops);
        if (withImports || !copies.Any(copy => copy is { IsActive: true, HasStarted: false })) await linked.CancelAsync(why);
        CancellationTokenSource? current = operation;
        // One that its steps before keep has nothing to be stopped but those: gone with them, it may be started again at once.
        Task kept = MainRun is { IsActive: true, HasStarted: false } && stepped.Values.Any(steps => steps.Root == MainRun) ? MainRun.Work : Task.CompletedTask;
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
        await MainDebug.Work;
        await EndsAsync(kept, BuildStopLimit);
        // A profiled program's recording is written before the program is ended. Wait slightly past ProfileStopLimit so
        // an abandoned preparation releases its operation and reservation slots before Stop returns.
        if (profileWork is { } profiled && !await EndsAsync(profiled, ProfileStopLimit + TimeSpan.FromMilliseconds(200)))
        {
            if (current is not null)
            {
                Interlocked.CompareExchange(ref operation, null, current);
                if (MainRun.Operation == current)
                {
                    MainRun.End();
                    MainRun.Work = Task.CompletedTask;
                }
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

    /// <summary>Has the close of a folder with linked builds wait for them no longer than the system leaves the process as it ends it (<see cref="SystemEnd.Limit"/>):
    /// what they started is ended before the process is.</summary>
    internal void ClosesInHaste() => linked.ClosesWithin = SystemEnd.Limit / 2;

    private async Task DisposeSessionAsync()
    {
        await LetGoOfMarksAsync();
        TimeSpan within = linked.ClosesWithin ?? BuildStopLimit;
        // Before any import is ended: what waited for one ends as cancelled, not as failed.
        Interlocked.Increment(ref stops);
        // The reason first, so the import's ending says what ended it.
        await linked.LeaveAsync();
        await lifetime.CancelAsync();
        await CancelAsync(FolderClosed);
        // No program is left behind, nor a file it holds: its console has let go of it by then.
        if (!await EndsAsync(MainRun.Work, within))
        {
            OnUi(() => BuildWindow.AppendError("The program did not stop in time, and may still be running."));
        }
        // Of a folder with links nothing runs on, nor holds a file, once this returns.
        // What a cancelled command started is killed at once, with all it started: only its own clearing up can last.
        if (!atWork.IsEmpty && !await EndsAsync(Task.WhenAll(atWork.Values.Select(work => work.Task)), within))
        {
            OnUi(() => BuildWindow.AppendError("What was running did not stop in time, and may still be running."));
        }
        // One attached to goes on running, its recording ended.
        if (Profiling is { } live) await live.DisposeAsync();
        Task? memory;
        lock (profilerGate)
        {
            memory = memoryWork;
        }
        if (memory is not null) await EndsAsync(memory, BuildStopLimit);
        RetryHeapDumpCleanup();
        // A model being written is not put in the cache's place any more: its file is let go of and taken away. The window lets its
        // folder go with it: a project host that serves no other window's folder ends.
        await linked.DisposeAsync();
        lifetime.Dispose();
    }

    /// <param name="besideCopies">Whether it goes on beside the copies that run: Run's and Debug's own start does. A build or tests, which write what the copies run on,
    /// do not.</param>
    private CancellationTokenSource BeginOperation(CancellationToken cancellationToken, bool besideCopies = false)
    {
        if (lifetime.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(ProjectSession));
        }
        if (copies.Any(copy => copy is { IsActive: true, IsShell: false } && !(besideCopies && copy.HasStarted)))
        {
            throw new InvalidOperationException("Another workspace command is running.");
        }
        CancellationTokenSource next = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token, cancellationToken);
        if (Interlocked.CompareExchange(ref operation, next, null) is not null)
        {
            next.Dispose();
            throw new InvalidOperationException("Another workspace command is running.");
        }
        Begun(next);
        return next;
    }

    private void EndOperation(CancellationTokenSource ended)
    {
        LetGoOf(ended);
        // A program started by the build tool was built by it too, and no build of its own told of that.
        OnUi(() => BuildRan?.Invoke());
    }

    /// <summary>Whether a build goes on, whose end <see cref="BuildRan"/> tells: not so of a program that the build tool runs, which was built first and may run for hours.</summary>
    internal bool IsBuilding => build.IsRunning;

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
