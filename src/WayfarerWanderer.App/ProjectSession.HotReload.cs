using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Run with Compose Hot Reload: the program started by its module's <c>hotRun</c> task as the session's one
/// operation (Stop ends it, as it ends Run), its output in the Run window's console; and the reloads asked of it as files
/// are saved, each the wrapper's <c>reload</c> beside it, not an operation, so the program keeps running.</summary>
public sealed partial class ProjectSession
{
    /// <summary>A program that runs with Hot Reload: its module, what ends its reloads as it ends, and the reload under way.</summary>
    private sealed class HotProgram(SelectedBuild build, JvmTarget target, CancellationTokenSource ended)
    {
        public SelectedBuild Build { get; } = build;

        public JvmTarget Target { get; } = target;

        public CancellationTokenSource Ended { get; } = ended;

        public Task Reloading { get; set; } = Task.CompletedTask;
    }

    private HotProgram? hotProgram;

    /// <summary>The module whose program runs with Hot Reload, or null.</summary>
    public JvmModule? HotReloading => hotProgram?.Target.Of;

    /// <summary>A program started with Hot Reload or ended, on the UI thread.</summary>
    public event Action? HotReloadChanged;

    /// <summary>Starts a main class of a module with Compose Hot Reload and waits for it to end. The module, its set and the JDK the configuration
    /// names are those there are once any import has ended.</summary>
    /// <exception cref="InvalidDataException">The module is not in the project any more, the class is not one Hot Reload runs, or the JDK is too old.</exception>
    /// <exception cref="LaunchJdkMissingException">No JDK here is the one the configuration names.</exception>
    public async Task<ProcessResult> HotRunAsync(JvmLaunchConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string mainClass = configuration.MainClass;
        ProgramRun run = MainRun;
        CancellationTokenSource running = Begin(run, configuration, ProgramOf(configuration), cancellationToken);
        TaskCompletionSource work = new(TaskCreationOptions.RunContinuationsAsynchronously);
        run.Work = work.Task;
        using CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(running.Token);
        Stopwatch time = Stopwatch.StartNew();
        HotProgram? mine = null;
        try
        {
            ProgramConsole? console = RunWindow?.Pages.Main.Console;
            await RunBeforeAsync(TargetOf(configuration), run, running, running.Token);
            SelectedBuild of = await BuildForWorkAsync(WorkSelection.Of(configuration), running);
            JvmTarget target = await JvmTarget.ResolveAsync(of.Snapshot, configuration with { BuildTask = string.Empty }, running.Token);
            // It compiles as it starts, and at each change from then.
            if (WhyNotCompile(run, target) is { } used) throw new InvalidOperationException(used + ".");
            string? javaHome = configuration.Jdk.Length > 0 ? JdkEnvironment.Current.ResolveLaunchHome(target.Of, configuration) : null;
            ProcessStartInfo start = ComposeHotReload.RunCommand(target, mainClass, configuration.Arguments, javaHome);
            void Ready()
            {
                target.Check(of.Now, made: null, running.Token);
                Starts(running, console is null ? BuildWindow.Append : console.SayBelow);
            }
            OnUi(() =>
            {
                hotProgram = mine = new HotProgram(of, target, ended);
                HotReloadChanged?.Invoke();
                BuildWindow.Reset();
                BuildWindow.Append($"Running {mainClass[(mainClass.LastIndexOf('.') + 1)..]} with Compose Hot Reload…");
            });
            SayOlderModel(of, target.Module);
            if (console is null)
            {
                return await build.Runner.RunAsync(start, Ready, output => OnUi(() => BuildWindow.Append(output.Line)), running.Token);
            }
            await using IJvmProgram program = await console.StartAsync(start, Ready, running.Token);
            run.Stop = StopOf(run, () => Task.FromResult(program.AskToEnd()), console.SayBelow, program.Exited);
            run.HasStarted = true;
            TellRuns();
            int exitCode = await program.Exited.WaitAsync(running.Token);
            run.ExitCode = exitCode;
            return new ProcessResult(exitCode, [], time.Elapsed);
        }
        catch (StepFailedException kept)
        {
            run.Error = kept.Message;
            StepSaid?.Invoke(kept.Message, false);
            throw new InvalidDataException(kept.Message);
        }
        catch (OperationCanceledException) when (EndedBefore(running) is { } why)
        {
            throw why;
        }
        finally
        {
            // A reload is of this program: none goes on under the next command.
            await ended.CancelAsync();
            if (mine is not null)
            {
                await mine.Reloading;
            }
            End(run, running);
            work.TrySetResult();
            OnUi(() =>
            {
                if (mine is not null && hotProgram == mine)
                {
                    hotProgram = null;
                    HotReloadChanged?.Invoke();
                }
            });
        }
    }

    /// <summary>Reloads what changed in the module running with Hot Reload: its <c>reload</c> task compiles the module
    /// and swaps the changed classes into the program. Null where none runs, or where the program ended meanwhile, and the reload with it;
    /// else the task's result, its output in the Build tool window.</summary>
    public async Task<ProcessResult?> HotReloadAsync(CancellationToken cancellationToken = default)
    {
        if (hotProgram is not { Ended.IsCancellationRequested: false } program || program.Build.Now() is not { } snapshot)
        {
            return null;
        }
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(program.Ended.Token, cancellationToken);
        // The module as the project has it now: it may have been read again since the program was started.
        JvmModule module = snapshot.Module(program.Target.Module) ?? throw new InvalidOperationException($"Module '{program.Target.Of.Name}' is not in this project any more.");
        JvmTarget target = JvmTarget.To(snapshot, module);
        Task<ProcessResult> reload = ReloadAsync();
        program.Reloading = BothAsync(program.Reloading, reload);
        try
        {
            ProcessResult result = await reload;
            if (program.Ended.IsCancellationRequested)
            {
                return null;
            }
            OnUi(() => BuildWindow.Append(result.ExitCode == 0
                ? $"Reloaded in {FormatElapsed(result.Elapsed)}."
                : $"Reload failed (exit code {result.ExitCode}) in {FormatElapsed(result.Elapsed)}."));
            return result;
        }
        catch (OperationCanceledException) when (program.Ended.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        // Each is heard of by who asked for it: the program's end only waits for them.
        static async Task BothAsync(Task before, Task reload)
        {
            await Task.WhenAny(before);
            await Task.WhenAny(reload);
        }

        Task<ProcessResult> ReloadAsync()
        {
            ProcessStartInfo start = ComposeHotReload.ReloadCommand(target);
            OnUi(() =>
            {
                BuildWindow.Reset();
                BuildWindow.Append($"Reloading {module.Name}…");
            });
            return build.Runner.RunAsync(start, () => target.Check(program.Build.Now, made: null, combined.Token),
                output => OnUi(() => BuildWindow.Append(output.Line)), combined.Token);
        }
    }
}
