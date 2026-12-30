using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

// The programs that run at once. Run, Debug, builds and tests still have one operation between them; Run Another Copy and Debug Another Copy
// start programs beside it, each with an operation, a console and a Stop of its own (after Passenger's copies of a run). One of all of them is the
// current one, which the toolbar's Stop and Rerun are of; and one of those debugged is what is stepped and looked at.
public sealed partial class ProjectSession
{
    /// <summary>The most programs that run at once: past it another is a slip, not a wish.</summary>
    internal const int MostRuns = 16;

    /// <summary>What Run starts, one after another.</summary>
    internal ProgramRun MainRun { get; }

    /// <summary>What Debug starts or attaches to, one after another.</summary>
    internal DebugRun MainDebug { get; }

    /// <summary>The copies whose tabs are there, in the order they were started; replaced as a whole, so that any thread reads it.</summary>
    private volatile ProgramRun[] copies = [];

    /// <summary>All of them, run or not.</summary>
    internal IReadOnlyList<ProgramRun> Runs => [MainRun, MainDebug, .. copies];

    /// <summary>Those that run, are being started or are being ended.</summary>
    internal IReadOnlyList<ProgramRun> ActiveRuns => [.. Runs.Where(run => run.IsActive)];

    /// <summary>Those of them that are programs of the JVM's: a shell command holds no classes, so it keeps nothing else from starting.</summary>
    private IReadOnlyList<ProgramRun> Programs => [.. ActiveRuns.Where(run => !run.IsShell)];

    /// <summary>Whether Stop has anything to end but an import.</summary>
    internal bool HasRunning => IsRunning || ActiveRuns.Count > 0;

    /// <summary>The debug sessions there are now.</summary>
    internal IReadOnlyList<DebugRun> DebugSessions => [.. Runs.OfType<DebugRun>().Where(run => run.IsActive)];

    /// <summary>The program whose page the Run window shows.</summary>
    internal ProgramRun SelectedRun { get; private set; }

    /// <summary>The program whose page the Debug window shows: what is stepped, looked at and evaluated is its alone.</summary>
    internal DebugRun SelectedDebug { get; private set; }

    /// <summary>The one of the two that was chosen or started last: Rerun is of it.</summary>
    internal ProgramRun CurrentRun { get; private set; }

    /// <summary>A copy's page of the Debug window; without a window, which only tests are, a page of none.</summary>
    internal Func<string, DebugToolWindow>? NewDebugPage { get; init; }

    /// <summary>A program started, ended, stopped or ran on, or another was chosen; on the UI thread.</summary>
    internal event Action? RunsChanged;

    /// <summary>Another program debugged is the one shown; on the UI thread.</summary>
    internal event Action? DebugSelected;

    /// <summary>A copy gave up its tab; on the UI thread.</summary>
    internal event Action<ProgramRun>? RunRemoved;

    internal void TellRuns() => OnUi(() => RunsChanged?.Invoke());

    /// <summary>What Stop ends: the current program, else the one of the other window. Null where neither runs.</summary>
    internal ProgramRun? StopTarget => CurrentRun.IsActive ? CurrentRun : StepNow(CurrentRun) is { } step ? step : SelectedDebug.IsActive ? SelectedDebug : SelectedRun.IsActive ? SelectedRun : null;

    /// <summary>Whether a build, a test run or a task has the operation, and no program.</summary>
    internal bool IsCommandRunning => operation is not null && !MainRun.IsActive && !MainDebug.IsActive || testRunActive;

    /// <summary>Whether the one operation is taken, by a program that Run or Debug started or anything else but a copy.</summary>
    internal bool IsMainRunning => operation is not null;

    /// <summary>Why Stop has nothing to end though something runs; null where it has, and where nothing runs.</summary>
    internal string? WhyNotStop() => StopTarget is null && !IsCommandRunning && !IsImporting && ActiveRuns is [{ } other, ..]
        ? $"'{CurrentRun.Name}' has ended: choose the tab of '{other.Name}' to stop that, or use Stop All" : null;

    /// <summary>The program the profiler, or anything else of "the program that runs", means: the one Stop is of, else the only one there is.</summary>
    private ProgramRun ProgramNow => (StopTarget is { IsShell: false } target ? target : null) ?? (Programs is [{ } only] ? only : MainDebug.Target is not null ? MainDebug : MainRun);

    /// <summary>What <see cref="ProgramNow"/>, or the tests under way, are of.</summary>
    private Worked? WorkedNow => ProgramNow is { IsBeside: true } copy ? copy.Worked : worked;

    /// <summary>Makes a program the current one and shows its page.</summary>
    internal void Select(ProgramRun run)
    {
        bool isOther = false;
        CurrentRun = run;
        if (run is DebugRun debugged)
        {
            isOther = SelectedDebug != debugged;
            SelectedDebug = debugged;
        }
        else
        {
            SelectedRun = run;
        }
        OnUi(() =>
        {
            if (isOther) DebugSelected?.Invoke();
            RunsChanged?.Invoke();
        });
    }

    /// <summary>What a program is called: its configuration's name, or its class's where that has none of its own.</summary>
    internal static string ProgramOf(JvmLaunchConfiguration configuration) =>
        configuration.Name is "Current" or "" ? SimpleName(configuration.MainClass) : configuration.Name;

    /// <summary>What a program is, as one started beside another tells itself from it: which of those of its name it is.</summary>
    private int PlaceOf(string program, ProgramRun? but = null)
    {
        ProgramRun[] others = [.. Runs.Where(run => run != but && (run.IsBeside || run.IsActive))];
        int place = others.Where(run => run.Program == program).Select(run => run.Place).DefaultIfEmpty(0).Max() + 1;
        // Another configuration may itself be called "App #2", or "app".
        while (others.Any(run => run.Name.Equals(ProgramRun.Named(program, place), StringComparison.OrdinalIgnoreCase))) place++;
        return place;
    }

    /// <summary>Begins a start in a program's own page: of the workspace's one operation, or of a copy's own.</summary>
    /// <param name="reserved">The operation that a test debug holds already.</param>
    /// <param name="isShown">Whether its page is shown: not a step's that runs after a program, whose output stays.</param>
    private CancellationTokenSource Begin(ProgramRun run, JvmLaunchConfiguration? configuration, string name, CancellationToken cancellationToken, CancellationTokenSource? reserved = null,
        bool isShown = true)
    {
        CancellationTokenSource running;
        if (run.IsBeside)
        {
            if (lifetime.IsCancellationRequested) throw new ObjectDisposedException(nameof(ProjectSession));
            running = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            Begun(running);
        }
        else
        {
            running = reserved ?? BeginOperation(cancellationToken, besideCopies: true);
            if (Programs.Count == 0) RemoveEnded();
            run.Place = 1;
            run.Place = PlaceOf(run.Program = name, run);
        }
        run.Begin(running, configuration);
        run.WasStopped = false;
        if (isShown) Select(run);
        else TellRuns();
        return running;
    }

    /// <summary>All of a program's last start is gone.</summary>
    private void End(ProgramRun run, CancellationTokenSource ended, bool isReserved = false)
    {
        if (run.Operation != ended)
        {
            // It was given up, as it did not end in time: another start may have the page by now.
            if (!isReserved) EndOperation(ended);
            return;
        }
        bool ran = run.HasStarted;
        run.WasStopped = run.IsShuttingDown || ended.IsCancellationRequested;
        if (!run.IsBeside && !isReserved) worked = null;
        run.End();
        if (!isReserved) EndOperation(ended);
        ProgramStop? stop = run.Stop;
        run.Stop = null;
        stop?.Finish();
        TellRuns();
        if (stepped.Values.FirstOrDefault(steps => steps.Root == run) is { } around) AfterProgram(around, ran, run.Stops);
    }

    /// <summary>A file for the build tool to make as the program it runs starts; null where there can be none, and then when it does is not known.</summary>
    private static string? NewStartedFile()
    {
        try
        {
            return Path.Combine(UserTemporary.Own(UserTemporary.Of(Shell.State.StateStore.DefaultRoot, "run-started")), Guid.NewGuid().ToString("N"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PassengerLog.Write(error.Message);
            return null;
        }
    }

    /// <summary>Whether the classes a program needs are compiled, and used by one that runs: they are not compiled again under it.</summary>
    private ProgramRun? Sibling(ProgramRun? run, SelectedBuild of, JvmTarget target)
    {
        ProgramRun[] same = [.. ActiveRuns.Where(other => other != run && other is { HasStarted: true, IsBuilt: true, Worked.Target: { } its }
            && its.Module == target.Module && its.Set == target.Set && SelectionOwners.Same(other.Worked!.Of.Owner, of.Owner))];
        // The points' lines are known of one that is debugged.
        return same.OfType<DebugRun>().FirstOrDefault() ?? same.FirstOrDefault();
    }

    /// <summary>Why a program's classes cannot be compiled now: another program runs on them, or on some that are compiled with them. Null where none does.</summary>
    private string? WhyNotCompile(ProgramRun? run, JvmTarget target) =>
        ActiveRuns.FirstOrDefault(other => other != run && (other.Worked?.Target ?? (other == MainRun ? hotProgram?.Target : null)) is { } its && target.WritesClassesOf(its)) is { } used
            ? $"'{used.Name}' runs on classes that compiling {target.Of.Name} would write: stop it first" : null;

    /// <summary>Why a configuration cannot be started again, or another time, beside what else runs, as its classes would have to be compiled under that; null where
    /// it can, or where only its start can tell.</summary>
    /// <param name="run">The program started again; null for another copy.</param>
    internal string? WhyNotCompiledFor(JvmLaunchConfiguration configuration, ProgramRun? run)
    {
        if (!Programs.Any(other => other != run) || Linked.Selected(WorkSelection.Of(configuration)).Build is not { } of) return null;
        bool usesTask = run is { IsBeside: false, IsDebug: false } && configuration.BuildTask.Length > 0;
        return JvmTarget.ForLaunch(of.Snapshot, usesTask ? configuration : configuration with { BuildTask = string.Empty }).Target is not { } target
            || !usesTask && Sibling(run, of, target) is not null ? null : WhyNotCompile(run, target);
    }

    /// <summary>Why another copy of a configuration cannot be started beside what runs, in words; null where it can.</summary>
    internal string? WhyNotAnotherCopy(JvmLaunchConfiguration configuration, bool debug)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        IReadOnlyList<ProgramRun> active = ActiveRuns;
        ProgramRun[] programs = [.. active.Where(run => !run.IsShell)];
        return !IsTrusted ? Refusals.Untrusted
            : testRunActive ? "Tests are running: wait for them to end"
            : IsCommandRunning ? "A build is running: wait for it to end"
            : programs.Length == 0 ? $"Nothing is running: use {(debug ? "Debug" : "Run")}"
            : active.Count >= MostRuns ? $"{MostRuns} programs are running, the most there can be"
            : programs.FirstOrDefault(run => !run.HasStarted) is { } starting ? $"'{starting.Name}' is still starting: wait until it runs"
            : WhyNotBeside(configuration, debug) ?? WhyNotCompiledFor(configuration, null);
    }

    /// <summary>What of a configuration itself keeps it from running beside others, a copy started again too; null where nothing does.</summary>
    internal string? WhyNotBeside(JvmLaunchConfiguration configuration, bool debug)
    {
        string name = ProgramOf(configuration);
        return hotProgram is { } hot && (configuration.Module == hot.Target.Of.Id || configuration.Module == hot.Target.Of.Name)
                ? $"{hot.Target.Of.Name} runs with Compose Hot Reload, which changes the classes a copy would run"
            : !debug && RunsByTask(configuration, Linked.Selected(WorkSelection.Of(configuration)).Build?.Snapshot.BuildSystem) ? $"'{name}' is run by the build's own task '{configuration.BuildTask}', which runs once at a time"
            : configuration.VmOptions.Any(ListensForDebugger) ? $"'{name}' has a debug port of its own in its VM options, which only one copy can listen at"
            : null;
    }

    /// <summary>Whether Run starts a configuration by the build's own task: never in an IntelliJ project, whose programs are started directly whatever
    /// task the configuration names, as a new project's names 'classes'.</summary>
    internal static bool RunsByTask(JvmLaunchConfiguration configuration, JvmBuildSystem? system) =>
        configuration.BuildTask.Length > 0 && system != JvmBuildSystem.Idea;

    /// <summary>Whether a VM option has the JVM listen for a debugger at a port of its own choosing, which a second one could not have.</summary>
    private static bool ListensForDebugger(string option) =>
        (option.StartsWith("-agentlib:jdwp", StringComparison.Ordinal) || option.StartsWith("-Xrunjdwp", StringComparison.Ordinal)) && option.Contains("server=y", StringComparison.Ordinal);

    /// <summary>Runs another copy of a configuration in a page of its own, whatever runs meanwhile. Ends as the program does.</summary>
    /// <exception cref="InvalidOperationException">It cannot be started beside what runs (<see cref="WhyNotAnotherCopy"/>).</exception>
    internal Task<ProcessResult> RunAnotherCopyAsync(JvmLaunchConfiguration configuration)
    {
        ProgramRun run = AddCopy(configuration, debug: false);
        return RunAsync(configuration, null, run, default);
    }

    /// <summary>Debugs another copy of a configuration in a page of its own, whatever runs meanwhile.</summary>
    /// <exception cref="InvalidOperationException">It cannot be started beside what runs (<see cref="WhyNotAnotherCopy"/>).</exception>
    internal Task DebugAnotherCopyAsync(JvmLaunchConfiguration configuration)
    {
        DebugRun run = (DebugRun)AddCopy(configuration, debug: true);
        return DebugAsync(run, new DebugStart(false, configuration, UseGiven: true));
    }

    /// <summary>Starts a copy that has ended again, in its own page.</summary>
    internal Task RestartCopyAsync(ProgramRun run, JvmLaunchConfiguration configuration)
    {
        WorkspaceTrust.Check(Root);
        if (!run.IsBeside || run.IsActive || !copies.Contains(run)) return Task.CompletedTask;
        if (IsCommandRunning || IsStarting) throw new InvalidOperationException("Another workspace command is running.");
        return run is DebugRun debugged ? DebugAsync(debugged, new DebugStart(false, configuration, UseGiven: true)) : RunAsync(configuration, null, run, default);
    }

    /// <summary>Whether a program is being started, and may still be compiled.</summary>
    internal bool IsStarting => Programs.Any(run => !run.HasStarted);

    private ProgramRun AddCopy(JvmLaunchConfiguration configuration, bool debug)
    {
        UiThread.Check();
        WorkspaceTrust.Check(Root);
        if (lifetime.IsCancellationRequested) throw new ObjectDisposedException(nameof(ProjectSession));
        if (WhyNotAnotherCopy(configuration, debug) is { } why) throw new InvalidOperationException(why + ".");
        RemoveEnded();
        string program = ProgramOf(configuration);
        int place = PlaceOf(program);
        string name = ProgramRun.Named(program, place);
        ProgramRun run;
        if (debug)
        {
            DebugToolWindow page = NewDebugPage?.Invoke(name) ?? new DebugToolWindow();
            run = new DebugRun(this, isBeside: true, () => page) { Program = program, Place = place };
        }
        else
        {
            RunToolWindow window = RunWindow ?? throw new InvalidOperationException("There is no Run window for another copy.");
            run = new ProgramRun(this, isBeside: true) { Program = program, Place = place, Page = window.Pages.Add(name) };
        }
        copies = [.. copies, run];
        return run;
    }

    /// <summary>The copies that have ended give up their tabs, as another program starts.</summary>
    private void RemoveEnded()
    {
        foreach (ProgramRun ended in copies.Where(run => run is { IsActive: false, RestartWaits: null, StepOf: null or { IsOver: true } })) Remove(ended);
    }

    private void Remove(ProgramRun run)
    {
        copies = [.. copies.Where(other => other != run)];
        // The tab beside it is what stays: the page that Run and Debug start in.
        if (SelectedRun == run) SelectedRun = MainRun;
        if (SelectedDebug == run)
        {
            SelectedDebug = MainDebug;
            OnUi(() => DebugSelected?.Invoke());
        }
        if (CurrentRun == run) CurrentRun = run.IsDebug ? SelectedDebug : SelectedRun;
        OnUi(() =>
        {
            RunRemoved?.Invoke(run);
            RunsChanged?.Invoke();
        });
    }

    /// <summary>The × of a copy's tab: the program is ended at once, and its page goes.</summary>
    internal async Task CloseCopyAsync(ProgramRun run)
    {
        if (!run.IsBeside) return;
        run.RestartWaits = null;
        LeaveStepsOut(run);
        await CancelRunAsync(run);
        if (copies.Contains(run)) Remove(run);
    }

    /// <summary>Stop of one program, as a person presses it: it is asked to end, and ended at the next press or once its time is up. One that is
    /// still being started is ended at once.</summary>
    internal Task StopRunAsync(ProgramRun run, string saying = ProgramStop.Stopping)
    {
        run = StoppedFor(run);
        run.Stops++;
        return run.Stop is { } stop ? stop.PressAsync(saying) : run.IsBeside ? CancelRunAsync(run) : CancelCommandAsync("Stop was pressed");
    }

    /// <summary>What Stop of a program ends: of one still kept by a step before it, the step, as that is what runs, and once it has ended the program does not start.</summary>
    private ProgramRun StoppedFor(ProgramRun run) => run is { HasStarted: false } && StepNow(run) is { } step ? step : run;

    /// <summary>Stop All: every program is asked to end, and what else runs is ended. Where all of them were asked before, they are ended at once.</summary>
    internal async Task StopAllAsync()
    {
        IReadOnlyList<ProgramRun> active = ActiveRuns;
        foreach (ProgramRun run in Runs) run.RestartWaits = null;
        // A step and the start it keeps are stopped as one: asked twice, the step would be ended at once.
        ProgramRun[] targets = [.. active.Select(StoppedFor).Distinct()];
        ProgramRun[] unasked = [.. targets.Where(run => !run.IsShuttingDown)];
        List<Task> stopping = [.. (unasked.Length > 0 ? unasked : targets).Select(run => StopRunAsync(run))];
        // A build, tests, or an import that no program waits for.
        if (IsCommandRunning && !MainDebug.IsActive || active.Count == 0) stopping.Add(CancelCommandAsync("Stop was pressed"));
        await Task.WhenAll(stopping);
    }

    /// <summary>Ends a program now, with all it started, and waits until it is gone; what else runs goes on.</summary>
    private async Task CancelRunAsync(ProgramRun run)
    {
        if (run.Operation is { } running)
        {
            try { await running.CancelAsync(); }
            // It ended meanwhile.
            catch (ObjectDisposedException) { }
        }
        await run.Work;
    }
}
