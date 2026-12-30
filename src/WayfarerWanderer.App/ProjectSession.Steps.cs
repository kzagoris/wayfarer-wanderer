// After Passenger b448f9f24 src/Passenger.App/Run/BuildRunController.Steps.cs, RunSteps.cs and BuildRunController.Beside.cs, MIT (notices/Passenger/LICENSE):
// their behaviour over Wayfarer's own runs.
using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>One configuration of any kind: a shell command, a Gradle task or a main class.</summary>
internal sealed record RunTarget(string Key, string Name)
{
    public ShellRunConfiguration? Shell { get; init; }

    public GradleRunConfiguration? Gradle { get; init; }

    public JvmLaunchConfiguration? Main { get; init; }

    /// <summary>The build of a main class as steps are kept with it; null for the opened folder's own.</summary>
    public string? Build { get; init; }

    /// <summary>It as another configuration names it.</summary>
    public RunStepRef Ref => Main is { } main ? new() { Name = Name, Build = Build, Module = main.Module, MainClass = main.MainClass } : new() { Id = Shell?.Id ?? Gradle!.Id, Name = Name };
}

/// <summary>A configuration with those it runs before it starts and after it ends, each with its own in turn.</summary>
internal sealed record RunStep(RunTarget Of, IReadOnlyList<RunStep> Before, IReadOnlyList<RunStep> After)
{
    /// <summary>Every one of some steps in the order they run, each with its own around it.</summary>
    public static IEnumerable<RunStep> InOrder(IEnumerable<RunStep> steps) => steps.SelectMany(step => (IEnumerable<RunStep>)[.. InOrder(step.Before), step, .. InOrder(step.After)]);
}

/// <summary>One start of a configuration with steps, from the first of them to the last. A UI-thread object.</summary>
internal sealed class StepsRun(RunStep step, ProgramRun? root, CancellationTokenSource cancel)
{
    public RunStep Step { get; } = step;

    /// <summary>The program they are around; null for a Gradle task's, which has no tab.</summary>
    public ProgramRun? Root { get; } = root;

    /// <summary>Ends the steps after, with whatever runs of them.</summary>
    public CancellationTokenSource Cancel { get; } = cancel;

    /// <summary>The steps' tabs of the Run window: a Gradle task has none, as it writes to the Build window.</summary>
    public Dictionary<RunStep, ProgramRun> Tabs { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The step that runs now and has a tab.</summary>
    public ProgramRun? Current { get; set; }

    /// <summary>Whether another start takes its place, or nothing of it is to run on.</summary>
    public bool IsLeftOut { get; set; }

    /// <summary>Whether its last step after is being ended, as its configuration starts again: Stop is of that start then.</summary>
    public bool IsDraining { get; set; }

    /// <summary>Whether none of its steps runs, or will.</summary>
    public bool IsOver { get; set; }

    /// <summary>Its steps after, on their way; done where none runs.</summary>
    public Task After { get; set; } = Task.CompletedTask;
}

/// <summary>A step before a program kept it from starting, and why.</summary>
internal sealed class StepFailedException(string why) : Exception(why);

// What a configuration runs before its program starts and after it ends, for Run, Debug, Profile and a rerun alike, whoever asked: each start goes through
// here in the session itself. Those before run within the start's own operation, so that Stop, the folder's close and lost trust end them as they
// end the start. Those after have an operation each, once the program's is over.
public sealed partial class ProjectSession
{
    /// <summary>The most steps one start has, each with its own counted: a few that name each other's twice over are many soon.</summary>
    internal const int MostSteps = 64;

    /// <summary>The names the person gave the folder's terminal tabs.</summary>
    internal Shell.Terminal.TerminalNames TerminalNames { get; }

    /// <summary>The shell command configurations, and every configuration's steps.</summary>
    internal KeptRuns KeptRuns { get; }

    /// <summary>The starts with steps that are not over, by their configurations' keys.</summary>
    private readonly Dictionary<string, StepsRun> stepped = new(StringComparer.Ordinal);

    /// <summary>Tells what steps come to, for the status bar, empty once what it said last holds no more; on the UI thread. The second says whether the Run window is to come in sight.</summary>
    internal event Action<string, bool>? StepSaid;

    /// <summary>Saves what is modified before a step starts, and says why not where it cannot; the window's.</summary>
    internal Func<string?>? SaveBeforeStep { get; set; }

    // Which configurations there are.

    private string? BuildOf(JvmOwnerKey? owner) => owner is not null && OwnerInFiles.Opened(Root) is var opened && OwnerInFiles.IsLink(owner, opened) ? OwnerInFiles.Folder(owner, opened) : null;

    internal RunTarget TargetOf(ShellRunConfiguration shell) => new(shell.Id.ToString("D"), shell.Name) { Shell = shell };

    internal RunTarget TargetOf(GradleRunConfiguration gradle) => new(gradle.Id.ToString("D"), gradle.Name) { Gradle = gradle };

    internal RunTarget TargetOf(JvmLaunchConfiguration main) => new(RunStepRef.MainKey(BuildOf(main.Owner), main.Module, main.MainClass), ProgramOf(main)) { Main = main, Build = BuildOf(main.Owner) };

    /// <summary>Every configuration of the folder: the shell commands, the Gradle tasks, then each build's main classes.</summary>
    internal IReadOnlyList<RunTarget> Targets() =>
    [
        .. KeptRuns.Shells.Select(TargetOf),
        .. GradleRuns.Read().Configurations.OfType<GradleRunConfiguration>().OrderBy(run => run.Name, StringComparer.CurrentCultureIgnoreCase).Select(TargetOf),
        .. Linked.Builds.SelectMany(build => build.Snapshot.Modules.SelectMany(module => module.MainClasses.Select(main => EditorWindow.LaunchFor(module, main) with { Owner = build.Owner })
            .Select(launch => TargetOf(launch) with { Name = SelectionOwners.LaunchLabel(Linked, build.Snapshot, launch) }))).DistinctBy(target => target.Key),
    ];

    /// <summary>A configuration with its steps, or why it cannot start with them, in words that go on from its name: it names one that is gone, or comes to run itself.</summary>
    internal (RunStep? Step, string? Problem) StepsOf(RunTarget target)
    {
        if (KeptRuns.Steps(target.Key).IsEmpty) return (new(target, [], []), null);
        Dictionary<string, RunTarget> all = Targets().ToDictionary(one => one.Key, StringComparer.Ordinal);
        List<RunTarget> way = [];
        string? problem = null;
        int count = 0;
        RunStep made = Made(target);
        return problem is null ? (made, null) : (null, problem);

        RunStep Made(RunTarget each)
        {
            way.Add(each);
            RunStepsKept kept = KeptRuns.Steps(each.Key);
            RunStep step = new(each, Named(kept.Before), Named(kept.After));
            way.RemoveAt(way.Count - 1);
            return step;
        }

        List<RunStep> Named(IReadOnlyList<RunStepRef> refs)
        {
            List<RunStep> steps = [];
            foreach (RunStepRef named in refs)
            {
                if (problem is not null) break;
                int round = way.FindIndex(one => one.Key == named.Key);
                RunTarget? found = all.GetValueOrDefault(named.Key);
                problem = round >= 0 ? $"it would come to run itself ({string.Join(" → ", [.. way[round..].Select(one => one.Name), way[round].Name])})"
                    : found is null ? $"it runs {named.Name} before or after it, which is no longer here"
                    : ++count > MostSteps ? $"it would run more than {MostSteps} others"
                    : null;
                if (problem is null) steps.Add(Made(found!));
            }
            return steps;
        }
    }

    /// <summary>Why a configuration's steps keep it from being started, whole; null where they do not.</summary>
    internal string? WhyNotSteps(RunTarget target) => StepsOf(target).Problem is { } problem ? $"{target.Name} cannot run: {problem}" : null;

    /// <summary>Why a configuration could not be a step of another: that would come to run itself. Null where it can.</summary>
    internal string? WhyNotStep(RunTarget of, RunTarget step)
    {
        List<RunTarget> way = [of];
        HashSet<string> seen = new(StringComparer.Ordinal);
        Dictionary<string, RunTarget> all = Targets().ToDictionary(one => one.Key, StringComparer.Ordinal);
        return Leads(step) ? $"{of.Name} would come to run itself ({string.Join(" → ", way.Select(one => one.Name))})" : null;

        bool Leads(RunTarget at)
        {
            way.Add(at);
            if (at.Key == of.Key) return true;
            if (seen.Add(at.Key))
            {
                RunStepsKept kept = KeptRuns.Steps(at.Key);
                foreach (RunStepRef next in (IEnumerable<RunStepRef>)[.. kept.Before, .. kept.After])
                {
                    if (all.GetValueOrDefault(next.Key) is { } found && Leads(found)) return true;
                }
            }
            way.RemoveAt(way.Count - 1);
            return false;
        }
    }

    // A start's steps.

    /// <summary>The step that runs of a program's start, before it or after it, and has a tab; null for none.</summary>
    private ProgramRun? StepNow(ProgramRun run) => stepped.Values.FirstOrDefault(steps => steps.Root == run && !steps.IsDraining)?.Current is { IsActive: true } step ? step : null;

    /// <summary>The program a step is around, the outermost; the run itself where it is no step's.</summary>
    internal static ProgramRun? RootOf(ProgramRun run) => run.StepOf is { } steps ? steps.Root : run;

    /// <summary>The steps after of a program's start under way are not to run, as it is started again.</summary>
    /// <param name="run">The program; null for a Gradle task.</param>
    internal void LeaveStepsOut(ProgramRun? run)
    {
        foreach (StepsRun steps in stepped.Values.Where(steps => steps.Root == run)) steps.IsLeftOut = true;
    }

    /// <summary>Whether steps after of a program's last start still run.</summary>
    internal bool HasStepsAfter(ProgramRun? run) => stepped.Values.Any(steps => steps.Root == run && !steps.After.IsCompleted);

    /// <summary>Ends the steps after of a program's last start, where they still run, before it is started again. Asked once more meanwhile, they are ended at once.</summary>
    /// <param name="run">The program; null for a Gradle task.</param>
    internal async Task EndStepsAfterAsync(ProgramRun? run)
    {
        foreach (StepsRun steps in stepped.Values.Where(steps => steps.Root == run && !steps.After.IsCompleted).ToArray())
        {
            if (steps.IsDraining) await steps.Cancel.CancelAsync();
            await DrainAsync(steps, default);
        }
    }

    /// <summary>Asks the step after that runs to end, and waits until it has; no other runs. It is known until then, so that the folder's close ends it, and
    /// <paramref name="cancellationToken"/> ends it at once.</summary>
    private async Task DrainAsync(StepsRun last, CancellationToken cancellationToken)
    {
        last.IsLeftOut = true;
        if (last.IsOver) return;
        if (!last.IsDraining)
        {
            last.IsDraining = true;
            if (last.Current is { IsActive: true } left) await StopRunAsync(left);
            else await last.Cancel.CancelAsync();
        }
        try
        {
            await last.After.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!last.IsOver) await last.Cancel.CancelAsync();
            await EndsAsync(last.After, BuildStopLimit);
            throw;
        }
    }

    /// <summary>Runs what a configuration runs before itself, within the start that has begun: returns once each has ended with exit code 0. What still runs of its last start's steps
    /// is asked to end first.</summary>
    /// <param name="target">The configuration.</param>
    /// <param name="root">Its program; null for a Gradle task's.</param>
    /// <param name="holding">The start's operation, where that is the workspace's one, in which a Gradle task before it runs; null for a program beside.</param>
    /// <param name="cancellationToken">Ends the start.</param>
    /// <exception cref="StepFailedException">The program is not to start, and why.</exception>
    private async Task RunBeforeAsync(RunTarget target, ProgramRun? root, CancellationTokenSource? holding, CancellationToken cancellationToken)
    {
        if (stepped.Count == 0 && KeptRuns.Steps(target.Key).IsEmpty && copies.All(run => run.StepOf is null)) return;
        UiThread.Check();
        if (stepped.GetValueOrDefault(target.Key) is { } last) await DrainAsync(last, cancellationToken);
        // The tabs of its last start's steps make room for this one's.
        foreach (ProgramRun ended in copies.Where(run => run is { IsActive: false, StepOf: { IsOver: true } its } && its.Step.Of.Key == target.Key)) Remove(ended);
        if (KeptRuns.Steps(target.Key).IsEmpty) return;
        if (!IsTrusted) throw new StepFailedException(Refusals.Untrusted);
        (RunStep? step, string? problem) = StepsOf(target);
        if (step is null) throw new StepFailedException($"{target.Name} cannot run: {problem}");
        StepsRun run = stepped[target.Key] = new StepsRun(step, root, CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token));
        try
        {
            foreach (RunStep each in (IEnumerable<RunStep>)[.. RunStep.InOrder(step.Before), .. RunStep.InOrder(step.After)])
            {
                if (each.Of.Gradle is null) AddStepTab(run, each);
            }
            TellRuns();
            foreach (RunStep each in step.Before)
            {
                if (await RunStepAsync(run, each, target.Name, isBefore: true, holding, cancellationToken) is { } failed)
                {
                    throw new StepFailedException($"{target.Name} did not start: {failed.Why}");
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            run.Current = null;
            StepSaid?.Invoke(string.Empty, false);
            if (root is not null) Select(root);
        }
        catch (Exception error)
        {
            Finish(run);
            if (error is StepFailedException && root is not null)
            {
                root.KeptBy = error.Message;
                Select(root);
            }
            throw;
        }
    }

    /// <summary>A start has ended, all of its program gone: its steps after run, where the program ran and Stop was pressed once at most.</summary>
    /// <param name="run">The start.</param>
    /// <param name="ran">Whether the program ran at all.</param>
    /// <param name="stops">How often Stop was pressed.</param>
    private void AfterProgram(StepsRun run, bool ran, int stops)
    {
        if (!ran || stops > 1 || run.IsLeftOut || run.Step.After.Count == 0 || lifetime.IsCancellationRequested) Finish(run);
        else IdeErrors.Observe(run.After = RunAfterAsync(run));
    }

    /// <summary>Runs the steps after in their order, one that fails holding back none of the rest, and one that is stopped all of them.</summary>
    private async Task RunAfterAsync(StepsRun run)
    {
        string? first = null;
        try
        {
            // What started the program hears of its end first, as another start of it leaves them out.
            if (run.Root is { } root) await root.Work;
            await Task.Yield();
            foreach (RunStep each in run.Step.After)
            {
                if (run.IsLeftOut || lifetime.IsCancellationRequested) break;
                if (await RunStepAsync(run, each, run.Step.Of.Name, isBefore: false, null, run.Cancel.Token) is not { } failed) continue;
                if (lifetime.IsCancellationRequested) break;
                StepSaid?.Invoke(failed.Why, false);
                first ??= failed.Why;
                if (failed.IsStopped) break;
            }
            // The status bar has said since that the next ones run.
            if (!run.IsLeftOut && !lifetime.IsCancellationRequested) StepSaid?.Invoke(first ?? string.Empty, false);
        }
        catch (OperationCanceledException)
        {
            // The folder closes, or the configuration starts again.
        }
        finally
        {
            Finish(run);
        }
    }

    /// <summary>Nothing more of a start's steps runs: those that waited say so.</summary>
    private void Finish(StepsRun run)
    {
        if (run.IsOver) return;
        run.IsOver = true;
        run.Current = null;
        if (stepped.GetValueOrDefault(run.Step.Of.Key) == run) stepped.Remove(run.Step.Of.Key);
        foreach (ProgramRun waiting in run.Tabs.Values.Where(tab => tab.Waits is not null)) waiting.Waits = "did not run";
        run.Cancel.Dispose();
        TellRuns();
    }

    /// <summary>What kept a step from a good end, and whether it was stopped.</summary>
    private sealed record StepFailed(string Why, bool IsStopped = false);

    /// <summary>Runs one step with its own around it; null once each has ended with exit code 0, else what came of the first that did not.</summary>
    private async Task<StepFailed?> RunStepAsync(StepsRun run, RunStep step, string of, bool isBefore, CancellationTokenSource? holding, CancellationToken cancellationToken)
    {
        foreach (RunStep each in step.Before)
        {
            if (await RunStepAsync(run, each, step.Of.Name, isBefore: true, holding, cancellationToken) is { } failed)
            {
                return failed with { Why = $"{step.Of.Name} did not start: {failed.Why}" };
            }
        }
        (StepFailed? own, bool ran) = await RunStepProgramAsync(run, step, of, isBefore, holding, cancellationToken);
        if (!ran || own is { IsStopped: true }) return own;
        foreach (RunStep each in step.After)
        {
            StepFailed? after = await RunStepAsync(run, each, step.Of.Name, isBefore: false, holding, cancellationToken);
            own ??= after;
            if (after is { IsStopped: true }) return after;
        }
        return own;
    }

    private async Task<(StepFailed? Failed, bool Ran)> RunStepProgramAsync(StepsRun run, RunStep step, string of, bool isBefore, CancellationTokenSource? holding, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string when = isBefore ? "before" : "after", which = $"{step.Of.Name}, which runs {when} {of},";
        ProgramRun? tab = run.Tabs.GetValueOrDefault(step);
        run.Current = tab;
        // Its tab was closed while it waited.
        if (tab is not null && !copies.Contains(tab)) return Stopped();
        if (!IsTrusted) return NotStarted(Refusals.Untrusted);
        if (SaveBeforeStep?.Invoke() is { } unsaved) return NotStarted(unsaved);
        // Of a program beside others the first step's tab is what is looked at; the output of one that has ended stays shown.
        StepSaid?.Invoke($"Running {step.Of.Name} {when} {of}…", isBefore && tab is not null);
        try
        {
            if (step.Of.Gradle is { } gradle)
            {
                ProcessResult built = await BuildAsync(WorkSelection.OfTask(gradle.Owner, gradle.OwnerProblem, gradle.Task), build => JvmBuild.SavedTaskRequest(FolderOf(build), gradle.Task, gradle.Arguments),
                    $"Running {gradle.Name}…", cancellationToken, runs: true, held: holding);
                return Ended(built.ExitCode);
            }
            JvmLaunchConfiguration? main = step.Of.Main is { } asked ? Linked.Selected(WorkSelection.Of(asked)).Build is { } its ? SavedLaunch(its.Snapshot, asked) ?? asked : asked : null;
            if (main is not null && WhyNotBeside(main, debug: false) is { } alone) return NotStarted(alone);
            CancellationTokenSource running = Begin(tab!, main, step.Of.Name, cancellationToken, isShown: isBefore);
            Task<ProcessResult> work = main is not null ? RunAsync(tab!, running, main, null) : RunShellAsync(tab!, running, step.Of.Shell!, null);
            tab!.Work = Task.WhenAny(work);
            ProcessResult result = await work;
            return tab.Stops > 0 ? Stopped() : tab.ExitCode is null ? NotStarted(tab.Error ?? "its program did not run") : Ended(result.ExitCode);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Stopped();
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or IOException or UntrustedFolderException or SelectionRefusedException or TargetChangedException or LaunchJdkMissingException)
        {
            return NotStarted(error.Message.TrimEnd('.'));
        }

        (StepFailed?, bool) Ended(int code) => (code == 0 ? null : new($"{which} ended with exit code {code}"), true);
        (StepFailed?, bool) Stopped() => (new($"{which} was stopped", IsStopped: true), false);
        (StepFailed?, bool) NotStarted(string why)
        {
            if (tab is { Waits: not null } waited)
            {
                (waited.Waits, waited.Error) = (null, why);
                waited.Page?.Console.Say(why);
                TellRuns();
            }
            return (new($"{which} did not start: {why}"), false);
        }
    }

    private void AddStepTab(StepsRun run, RunStep step)
    {
        RunToolWindow window = RunWindow ?? throw new StepFailedException($"{step.Of.Name} has no Run window to run in");
        int place = PlaceOf(step.Of.Name);
        ProgramRun tab = new(this, isBeside: true)
        {
            Program = step.Of.Name, Place = place, Page = window.Pages.Add(ProgramRun.Named(step.Of.Name, place)), Shell = step.Of.Shell, StepOf = run, Waits = "waiting",
        };
        copies = [.. copies, tab];
        run.Tabs[step] = tab;
    }

    // Shell commands.

    /// <summary>Why a shell command cannot be started now, in words; null where it can. It runs beside whatever else does.</summary>
    internal string? WhyNotShell(ShellRunConfiguration shell) =>
        !IsTrusted ? Refusals.Untrusted
        : shell.RunsNothing ? $"{shell.Name} cannot run: {ShellCommands.NamesNothing}"
        : ActiveRuns.Any(run => run.StepOf is null && run.Shell?.Id == shell.Id) ? $"'{shell.Name}' is running: Rerun in its tab starts it again"
        : ActiveRuns.Count >= MostRuns ? $"{MostRuns} programs are running, the most there can be"
        : WhyNotSteps(TargetOf(shell));

    /// <summary>Runs a shell command in a tab of its own of the Run window, whatever else runs going on: its program, and its end.</summary>
    /// <param name="shell">The configuration.</param>
    /// <param name="arguments">What its script is given in place of the configuration's own; null for those.</param>
    /// <exception cref="InvalidOperationException">It cannot be started now (<see cref="WhyNotShell"/>).</exception>
    internal (ProgramRun Run, Task<ProcessResult> Ended) StartShell(ShellRunConfiguration shell, string? arguments = null)
    {
        UiThread.Check();
        WorkspaceTrust.Check(Root);
        if (lifetime.IsCancellationRequested) throw new ObjectDisposedException(nameof(ProjectSession));
        if (WhyNotShell(shell) is { } why) throw new InvalidOperationException(why + ".");
        RunToolWindow window = RunWindow ?? throw new InvalidOperationException("There is no Run window for the shell command.");
        RemoveEnded();
        int place = PlaceOf(shell.Name);
        ProgramRun run = new(this, isBeside: true) { Program = shell.Name, Place = place, Shell = shell, Page = window.Pages.Add(ProgramRun.Named(shell.Name, place)) };
        copies = [.. copies, run];
        return (run, StartShell(run, shell, arguments));
    }

    /// <summary>Starts a shell command that has ended again, in its own tab.</summary>
    internal Task<ProcessResult> RestartShellAsync(ProgramRun run, ShellRunConfiguration shell)
    {
        WorkspaceTrust.Check(Root);
        if (run.IsActive || !copies.Contains(run)) throw new InvalidOperationException($"'{run.Name}' cannot be started again.");
        if (WhyNotShell(shell) is { } why) throw new InvalidOperationException(why + ".");
        return StartShell(run, shell, null);
    }

    private Task<ProcessResult> StartShell(ProgramRun run, ShellRunConfiguration shell, string? arguments)
    {
        CancellationTokenSource running = Begin(run, null, shell.Name, default);
        Task<ProcessResult> work = RunShellAsync(run, running, shell, arguments);
        run.Work = Task.WhenAny(work);
        return work;
    }

    private async Task<ProcessResult> RunShellAsync(ProgramRun run, CancellationTokenSource running, ShellRunConfiguration shell, string? arguments)
    {
        ProgramConsole console = run.Page!.Console;
        Stopwatch time = Stopwatch.StartNew();
        ShellStart? made = null;
        run.Shell = shell;
        try
        {
            console.Reset();
            if (run.StepOf is null) await RunBeforeAsync(TargetOf(shell), run, null, running.Token);
            (made, string? problem) = await ShellCommands.StartAsync(shell, arguments, Root);
            running.Token.ThrowIfCancellationRequested();
            if (made is null) return NotStarted($"{shell.Name} cannot run: {problem}");
            await using IJvmProgram program = await console.StartAsync(made.Start, () =>
            {
                // The last look before the program itself.
                running.Token.ThrowIfCancellationRequested();
                WorkspaceTrust.Check(Root);
            }, running.Token);
            run.Stop = StopOf(run, () => Task.FromResult(program.AskToEnd()), console.SayBelow, program.Exited);
            run.HasStarted = true;
            TellRuns();
            int code = await program.Exited.WaitAsync(running.Token);
            run.ExitCode = code;
            return new ProcessResult(code, [], time.Elapsed);
        }
        catch (StepFailedException kept)
        {
            return NotStarted(kept.Message);
        }
        catch (Exception error) when (error is InvalidOperationException or UntrustedFolderException or TimeoutException or IOException)
        {
            return NotStarted(error.Message);
        }
        finally
        {
            made?.LetGo();
            End(run, running);
        }

        ProcessResult NotStarted(string why)
        {
            run.Error = why;
            console.Say(why);
            return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, why)], time.Elapsed);
        }
    }

    /// <summary>Runs a saved Gradle configuration with what it runs before and after itself.</summary>
    internal async Task<ProcessResult> RunGradleAsync(GradleRunConfiguration gradle, CancellationToken cancellationToken = default)
    {
        RunTarget target = TargetOf(gradle);
        CancellationTokenSource running = BeginOperation(cancellationToken);
        bool ran = false;
        int stopsBefore = stops;
        try
        {
            try
            {
                await RunBeforeAsync(target, null, running, running.Token);
            }
            catch (StepFailedException kept)
            {
                OnUi(() => BuildWindow.AppendError(kept.Message));
                StepSaid?.Invoke(kept.Message, false);
                return new ProcessResult(1, [new ProcessOutput(ProcessOutputStream.StandardError, kept.Message)], TimeSpan.Zero);
            }
            ran = true;
            return await BuildAsync(WorkSelection.OfTask(gradle.Owner, gradle.OwnerProblem, gradle.Task), of => JvmBuild.SavedTaskRequest(FolderOf(of), gradle.Task, gradle.Arguments),
                $"Running {gradle.Name}…", running.Token, runs: true, held: running);
        }
        catch (Exception refused) when (refused is not OperationCanceledException)
        {
            // It never came to Gradle, so nothing runs after it.
            ran = false;
            throw;
        }
        finally
        {
            EndOperation(running);
            if (stepped.GetValueOrDefault(target.Key) is { } steps) AfterProgram(steps, ran, stops - stopsBefore);
        }
    }

    /// <summary>All the steps are left out and what runs of them ended, as everything is: their ends.</summary>
    private Task LeaveAllStepsOutAsync()
    {
        StepsRun[] all = [.. stepped.Values];
        foreach (StepsRun steps in all)
        {
            steps.IsLeftOut = true;
            steps.Cancel.Cancel();
        }
        return Task.WhenAll(all.Select(steps => steps.After));
    }
}
