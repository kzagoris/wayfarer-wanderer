using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class ProjectSession
{
    private JvmInteractiveDebugger? debugger;
    private Task? debugWork;
    private bool ready;
    private readonly Dictionary<string, int[]> pendingBreakpoints = new(PathNames.Comparer);

    public bool IsPaused { get; private set; }

    /// <summary>Whether a debug session runs now (paused or not), as against a build, test or run.</summary>
    public bool IsDebugging => debugger is not null;

    /// <summary>Whether the active debug session is attached to a remote/external JVM over JDWP.</summary>
    public bool IsAttachedDebug => debugger?.IsAttached == true;

    /// <summary>Whether the active debug session has completed startup/attach and is ready.</summary>
    internal bool IsDebugReady => ready;

    /// <summary>The active interactive debugger while a debug session runs.</summary>
    internal JvmInteractiveDebugger? Debugger => debugger;

    /// <summary>The UI inspector agent attached to the currently debugged program, if any.</summary>
    internal JvmUiInspector? ActiveDebugInspector { get; private set; }

    /// <summary>The latest pause snapshot while suspended, cleared when execution resumes or ends.</summary>
    internal JvmDebugPause? LastPause { get; private set; }

    /// <summary>Monotonically incremented on every pause so callers waiting on a step or continue never miss a fast stop.</summary>
    internal int DebugStopCount { get; private set; }

    /// <summary>Exit code of the most recently ended debuggee, if it exited cleanly.</summary>
    internal int? LastDebugExitCode { get; private set; }

    /// <summary>Error message if the most recent debug session failed to launch or run.</summary>
    internal string? LastDebugError { get; private set; }

    public event Action<JvmDebugFrame>? PausedAt;

    /// <summary>Raised on the UI thread with the full pause snapshot when the debugger suspends.</summary>
    internal event Action<JvmDebugPause>? Paused;

    /// <summary>Raised on the UI thread when a debug session ends.</summary>
    internal event Action? DebugEnded;

    /// <summary>Raised on the window's thread as the target runs on after a stop, or the session ends.</summary>
    public event Action? Resumed;

    public Task DebugAsync(JvmLaunchConfiguration configuration, IReadOnlyDictionary<string, int[]> breakpoints, bool useGiven = false)
    {
        WorkspaceTrust.Check(Root);
        if (IsRunning) throw new InvalidOperationException("Another workspace command is running.");
        return debugWork = DebugLoopAsync(configuration, breakpoints, useGiven);
    }

    /// <summary>Attaches the interactive debugger to an external JVM listening for JDWP at <paramref name="host"/>:<paramref name="port"/>.</summary>
    public Task AttachDebugAsync(string host, int port, IReadOnlyDictionary<string, int[]> breakpoints, int timeoutMs = 15000,
        CancellationToken startupCancel = default, TaskCompletionSource<bool>? onStartupSettled = null)
    {
        WorkspaceTrust.Check(Root);
        if (IsRunning) throw new InvalidOperationException("Another workspace command is running.");
        return debugWork = DebugAttachLoopAsync(host, port, breakpoints, timeoutMs, startupCancel, onStartupSettled);
    }

    private async Task DebugAttachLoopAsync(string host, int port, IReadOnlyDictionary<string, int[]> breakpoints, int timeoutMs,
        CancellationToken startupCancel, TaskCompletionSource<bool>? onStartupSettled)
    {
        CancellationTokenSource running = BeginOperation(default);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = new JvmInteractiveDebugger(DebugWindow.Console);
        debugger = active;
        LastPause = null;
        LastDebugExitCode = null;
        LastDebugError = null;
        DebugWindow.Attach(active);
        void IfCurrent(Action update) => OnUi(() =>
        {
            if (debugger == active && !running.IsCancellationRequested) update();
        });
        active.Output += line => IfCurrent(() => BuildWindow.Append(line));
        active.Ended += () => ended.TrySetResult();
        active.Paused += pause => IfCurrent(() =>
        {
            IsPaused = true;
            LastPause = pause;
            DebugStopCount++;
            DebugWindow.ShowPause(pause);
            if (pause.Frames.FirstOrDefault(frame => frame.Path is not null) is { } top) PausedAt?.Invoke(top);
            Paused?.Invoke(pause);
        });
        DebugWindow.Status = $"Attaching to {host}:{port}…";
        BuildWindow.Reset();
        string status = $"Detached from {host}:{port}";
        try
        {
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(running.Token, startupCancel);
            WorkspaceSnapshot snapshot = Snapshot ?? await ImportAsync(startup.Token);
            await active.AttachAsync(snapshot, host, port, breakpoints, timeoutMs, startup.Token);
            startupCancel.ThrowIfCancellationRequested();
            ready = true;
            onStartupSettled?.TrySetResult(true);
            if (!IsPaused) DebugWindow.Status = $"Attached to {host}:{port}";
            foreach (var (path, lines) in pendingBreakpoints.ToArray())
                await active.SetBreakpointsAsync(path, lines);
            await ended.Task.WaitAsync(running.Token);
        }
        catch (OperationCanceledException) when (startupCancel.IsCancellationRequested && !ready)
        {
            status = $"Attach to {host}:{port} cancelled";
            LastDebugError = status;
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            status = $"Detached from {host}:{port}";
        }
        catch (Exception error)
        {
            status = error.Message;
            LastDebugError = error.Message;
            BuildWindow.AppendError(error.Message);
        }
        finally
        {
            onStartupSettled?.TrySetResult(false);
            ready = false;
            debugger = null;
            IsPaused = false;
            LastPause = null;
            pendingBreakpoints.Clear();
            try { await active.DisposeAsync(); }
            finally
            {
                DebugWindow.Detach(active);
                LastDebugExitCode = active.ExitCode;
                DebugWindow.Status = status;
                EndOperation(running);
                OnUi(() =>
                {
                    Resumed?.Invoke();
                    DebugEnded?.Invoke();
                });
            }
        }
    }

    private async Task DebugLoopAsync(JvmLaunchConfiguration configuration, IReadOnlyDictionary<string, int[]> breakpoints, bool useGiven)
    {
        CancellationTokenSource running = BeginOperation(default);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = new JvmInteractiveDebugger(DebugWindow.Console);
        debugger = active;
        LastPause = null;
        LastDebugExitCode = null;
        LastDebugError = null;
        DebugWindow.Attach(active);
        void IfCurrent(Action update) => OnUi(() =>
        {
            if (debugger == active && !running.IsCancellationRequested) update();
        });
        active.Output += line => IfCurrent(() => BuildWindow.Append(line));
        active.Ended += () => ended.TrySetResult();
        active.Paused += pause => IfCurrent(() =>
        {
            IsPaused = true;
            LastPause = pause;
            DebugStopCount++;
            DebugWindow.ShowPause(pause);
            if (pause.Frames.FirstOrDefault(frame => frame.Path is not null) is { } top) PausedAt?.Invoke(top);
            Paused?.Invoke(pause);
        });
        DebugWindow.Status = "Starting debugger…";
        BuildWindow.Reset();
        string status = "Debugger finished";
        JvmUiInspector? inspector = null;
        try
        {
            WorkspaceSnapshot snapshot = Snapshot ?? await ImportAsync(running.Token);
            JvmLaunchConfiguration effective = useGiven
                ? configuration
                : (await launches.ListAsync(running.Token)).FirstOrDefault(item =>
                    item.MainClass == configuration.MainClass && snapshot.Module(item.Module) == snapshot.Module(configuration.Module))
                    ?? configuration;
            string? inspectorArg = null;
            if (await PrepareUiInspectorAsync(snapshot, effective, running.Token) is { } preparedInspector)
            {
                inspector = preparedInspector.Inspector;
                inspectorArg = preparedInspector.AgentArg;
                ActiveDebugInspector = inspector;
            }
            await active.StartAsync(snapshot, effective, breakpoints, running.Token, inspectorArg);
            ready = true;
            if (!IsPaused) DebugWindow.Status = "Running";
            foreach (var (path, lines) in pendingBreakpoints.ToArray())
                await active.SetBreakpointsAsync(path, lines);
            await ended.Task.WaitAsync(running.Token);
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            status = "Debugger stopped";
        }
        catch (Exception error)
        {
            status = error.Message;
            LastDebugError = error.Message;
            BuildWindow.AppendError(error.Message);
        }
        finally
        {
            try
            {
                if (ReferenceEquals(ActiveDebugInspector, inspector))
                {
                    ActiveDebugInspector = null;
                }
                inspector?.Dispose();
            }
            catch (Exception)
            {
            }
            ready = false;
            debugger = null;
            IsPaused = false;
            LastPause = null;
            pendingBreakpoints.Clear();
            try { await active.DisposeAsync(); }
            finally
            {
                DebugWindow.Detach(active);
                LastDebugExitCode = active.ExitCode;
                if (active.ExitCode is int code && status == "Debugger finished") status = $"Process finished with exit code {code}";
                DebugWindow.Status = status;
                EndOperation(running);
                OnUi(() =>
                {
                    Resumed?.Invoke();
                    DebugEnded?.Invoke();
                });
            }
        }
    }

    internal async Task UpdateBreakpointsAsync(string path, int[] lines)
    {
        if (debugger is not { } active) return;
        if (!ready)
        {
            pendingBreakpoints[path] = lines;
            return;
        }
        try { await active.SetBreakpointsAsync(path, lines); }
        catch (Exception error) when (active == debugger) { DebugWindow.Status = error.Message; }
    }

    internal async Task ResumeAsync(Func<JvmInteractiveDebugger, Task> command)
    {
        if (!IsPaused || debugger is not { } active) return;
        JvmDebugPause? previous = LastPause;
        IsPaused = false;
        LastPause = null;
        DebugWindow.ShowRunning();
        Resumed?.Invoke();
        try { await command(active); }
        catch (Exception error) when (active == debugger)
        {
            IsPaused = true;
            LastPause = previous;
            DebugWindow.Status = error.Message;
        }
    }

    /// <summary>Pause: suspends the target's threads; the stop shows as a breakpoint's does.</summary>
    internal async Task PauseAsync()
    {
        if (IsPaused || !ready || debugger is not { } active) return;
        try { await active.PauseAsync(); }
        catch (Exception error) when (active == debugger) { DebugWindow.Status = error.Message; }
    }
}
