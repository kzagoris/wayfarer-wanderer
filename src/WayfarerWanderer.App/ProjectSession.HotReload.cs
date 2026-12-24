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
    private sealed class HotProgram(JvmTarget target, CancellationTokenSource ended)
    {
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
        CancellationTokenSource running = BeginOperation(cancellationToken);
        using CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(running.Token);
        Stopwatch time = Stopwatch.StartNew();
        HotProgram? mine = null;
        try
        {
            WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(running);
            JvmTarget target = await JvmTarget.ResolveAsync(snapshot, configuration with { BuildTask = string.Empty }, running.Token);
            string? javaHome = configuration.Jdk.Length > 0 ? JdkEnvironment.Current.ResolveLaunchHome(target.Of, configuration) : null;
            ProcessStartInfo start = ComposeHotReload.RunCommand(target, mainClass, configuration.Arguments, javaHome);
            void Ready() => target.Check(() => Snapshot, made: null, running.Token);
            OnUi(() =>
            {
                hotProgram = mine = new HotProgram(target, ended);
                HotReloadChanged?.Invoke();
                BuildWindow.Reset();
                BuildWindow.Append($"Running {mainClass[(mainClass.LastIndexOf('.') + 1)..]} with Compose Hot Reload…");
            });
            SayOlderModel(snapshot, target.Module);
            if (RunWindow is null)
            {
                return await build.Runner.RunAsync(start, Ready, output => OnUi(() => BuildWindow.Append(output.Line)), running.Token);
            }
            await using IJvmProgram program = await RunWindow.Console.StartAsync(start, Ready, running.Token);
            programStop = StopOf(() => Task.FromResult(program.AskToEnd()), RunWindow.Console.SayBelow, program.Exited);
            int exitCode = await program.Exited.WaitAsync(running.Token);
            return new ProcessResult(exitCode, [], time.Elapsed);
        }
        finally
        {
            // A reload is of this program: none goes on under the next command.
            await ended.CancelAsync();
            if (mine is not null)
            {
                await mine.Reloading;
            }
            EndOperation(running);
            EndStop();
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
        if (hotProgram is not { Ended.IsCancellationRequested: false } program || Snapshot is not { } snapshot)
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
            return build.Runner.RunAsync(start, () => target.Check(() => Snapshot, made: null, combined.Token),
                output => OnUi(() => BuildWindow.Append(output.Line)), combined.Token);
        }
    }
}
