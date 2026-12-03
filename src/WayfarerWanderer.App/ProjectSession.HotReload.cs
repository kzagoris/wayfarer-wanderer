using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Run with Compose Hot Reload: the program started by its module's <c>hotRun</c> task as the session's one
/// operation (Stop ends it, as it ends Run), its output in the Run window's console; and the reloads asked of it as files
/// are saved, each the wrapper's <c>reload</c> beside it, not an operation, so the program keeps running.</summary>
public sealed partial class ProjectSession
{
    private readonly ChildProcessRunner reloads = new();

    /// <summary>The module whose program runs with Hot Reload, or null.</summary>
    public JvmModule? HotReloading { get; private set; }

    /// <summary>A program started with Hot Reload or ended, on the UI thread.</summary>
    public event Action? HotReloadChanged;

    /// <summary>Starts a main class of a module with Compose Hot Reload and waits for it to end.</summary>
    public async Task<ProcessResult> HotRunAsync(JvmModule module, string mainClass, IReadOnlyList<string> arguments,
        string? javaHome = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        WorkspaceSnapshot snapshot = await SnapshotForWorkAsync(cancellationToken);
        WorkspaceTrust.Check(snapshot.Root);
        ProcessStartInfo start = ComposeHotReload.RunCommand(snapshot, module, mainClass, arguments, javaHome);
        CancellationTokenSource running = BeginOperation(cancellationToken);
        Stopwatch time = Stopwatch.StartNew();
        OnUi(() =>
        {
            HotReloading = module;
            HotReloadChanged?.Invoke();
        });
        try
        {
            OnUi(() =>
            {
                BuildWindow.Reset();
                BuildWindow.Append($"Running {mainClass[(mainClass.LastIndexOf('.') + 1)..]} with Compose Hot Reload…");
            });
            if (RunWindow is null)
            {
                return await new ChildProcessRunner().RunAsync(start, output => OnUi(() => BuildWindow.Append(output.Line)), running.Token);
            }
            await using IJvmProgram program = await RunWindow.Console.StartAsync(start, running.Token);
            int exitCode = await program.Exited.WaitAsync(running.Token);
            return new ProcessResult(exitCode, [], time.Elapsed);
        }
        finally
        {
            EndOperation(running);
            OnUi(() =>
            {
                if (HotReloading == module)
                {
                    HotReloading = null;
                    HotReloadChanged?.Invoke();
                }
            });
        }
    }

    /// <summary>Reloads what changed in the module running with Hot Reload: its <c>reload</c> task compiles the module
    /// and swaps the changed classes into the program. Null where none runs; else the task's result, its output in the
    /// Build tool window.</summary>
    public async Task<ProcessResult?> HotReloadAsync(CancellationToken cancellationToken = default)
    {
        if (HotReloading is not { } module || Snapshot is not { } snapshot)
        {
            return null;
        }
        WorkspaceTrust.Check(snapshot.Root);
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        ProcessStartInfo start = ComposeHotReload.ReloadCommand(snapshot, module);
        OnUi(() =>
        {
            BuildWindow.Reset();
            BuildWindow.Append($"Reloading {module.Name}…");
        });
        ProcessResult result = await reloads.RunAsync(start, output => OnUi(() => BuildWindow.Append(output.Line)), combined.Token);
        OnUi(() => BuildWindow.Append(result.ExitCode == 0
            ? $"Reloaded in {FormatElapsed(result.Elapsed)}."
            : $"Reload failed (exit code {result.ExitCode}) in {FormatElapsed(result.Elapsed)}."));
        return result;
    }
}
