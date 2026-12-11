using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class ProjectSession
{
    private JvmDebugSession? debugger;
    private Task? debugWork;
    private TaskCompletionSource<bool>? debugStart;

    public bool IsPaused { get; private set; }

    /// <summary>Whether a debug session runs now (paused or not), as against a build, test or run.</summary>
    public bool IsDebugging => debugger is not null;

    /// <summary>Whether the active debug session is attached to a remote/external JVM over JDWP.</summary>
    public bool IsAttachedDebug => debugger?.IsAttached == true;

    /// <summary>Whether the active debug session has completed startup/attach and is ready.</summary>
    internal bool IsDebugReady => debugger?.IsReady == true;

    /// <summary>The active debug session while one runs.</summary>
    internal JvmDebugSession? Debugger => debugger;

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

    public Task DebugAsync(JvmLaunchConfiguration configuration, IReadOnlyDictionary<string, int[]>? breakpoints = null, bool useGiven = false)
    {
        WorkspaceTrust.Check(Root);
        if (IsRunning) throw new InvalidOperationException("Another workspace command is running.");
        debugStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return debugWork = DebugLoopAsync(new DebugStart(false, configuration, useGiven, breakpoints));
    }

    /// <summary>Attaches the interactive debugger to an external JVM listening for JDWP at <paramref name="host"/>:<paramref name="port"/>.</summary>
    public Task AttachDebugAsync(string host, int port, IReadOnlyDictionary<string, int[]>? breakpoints = null, int timeoutMs = 15000,
        CancellationToken startupCancel = default)
    {
        WorkspaceTrust.Check(Root);
        if (IsRunning) throw new InvalidOperationException("Another workspace command is running.");
        debugStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return debugWork = DebugLoopAsync(new DebugStart(true, Breakpoints: breakpoints, Host: host, Port: port,
            TimeoutMs: timeoutMs, StartupCancel: startupCancel));
    }

    /// <summary>Waits until the debug session being started is ready (true) or has failed or ended (false).</summary>
    internal Task<bool> WaitForDebugStartAsync(CancellationToken cancel) =>
        (debugStart?.Task ?? Task.FromResult(false)).WaitAsync(cancel);

    /// <summary>What a debug loop starts: a launch of a configuration or an attach to a running JVM.</summary>
    private sealed record DebugStart(
        bool Attached,
        JvmLaunchConfiguration? Configuration = null,
        bool UseGiven = false,
        IReadOnlyDictionary<string, int[]>? Breakpoints = null,
        string Host = "",
        int Port = 0,
        int TimeoutMs = 15000,
        CancellationToken StartupCancel = default)
    {
        public string Starting => Attached ? $"Attaching to {Host}:{Port}…" : "Starting debugger…";

        public string Finished => Attached ? $"Detached from {Host}:{Port}" : "Debugger finished";

        public string Cancelled => Attached ? $"Attach to {Host}:{Port} cancelled" : "Debugger stopped";
    }

    /// <summary>One debug session, launched or attached: wires its events to the window, starts it, and cleans up after it
    /// however it ends. Launch and attach differ only in the start call and the words shown.</summary>
    private async Task DebugLoopAsync(DebugStart start)
    {
        CancellationTokenSource running = BeginOperation(default);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = new JvmDebugSession(DebugWindow.Console);
        debugger = active;
        LastPause = null;
        LastDebugExitCode = null;
        LastDebugError = null;
        DebugWindow.Attach(active);
        void IfCurrent(Action update) => OnUi(() =>
        {
            if (debugger == active && !running.IsCancellationRequested) update();
        });
        active.ConsoleOutput += text => IfCurrent(() => DebugWindow.Console.Say(text));
        active.Binding += result => IfCurrent(() =>
        {
            var point = Breakpoints.All.FirstOrDefault(p => p.Key == result.Id);
            if (point == null || !point.Enabled || Breakpoints.Muted) return;
            if (!result.Verified && result.Message != "Pending class load" && point.Binding?.Message != result.Message)
                DebugWindow.Console.Say($"{point.Display}: {result.Message}");
            Breakpoints.Report(result);
        });
        active.Hit += id => IfCurrent(() => Breakpoints.Hit(id));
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
        DebugWindow.Status = start.Starting;
        BuildWindow.Reset();
        string status = start.Finished;
        JvmUiInspector? inspector = null;
        bool ready = false;
        try
        {
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(running.Token, start.StartupCancel);
            WorkspaceSnapshot snapshot = Snapshot ?? await ImportAsync(running.Token);
            var initial = start.Breakpoints;
            if (initial == null)
            {
                initial = new Dictionary<string, int[]>();
                await active.ConfigureAsync(Breakpoints.Muted ? [] : Breakpoints.Capture());
            }
            if (start.Attached)
            {
                await active.AttachAsync(snapshot, start.Host, start.Port, initial, start.TimeoutMs, startup.Token);
            }
            else
            {
                JvmLaunchConfiguration configuration = start.Configuration!;
                JvmLaunchConfiguration effective = start.UseGiven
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
                await active.StartAsync(snapshot, effective, initial, startup.Token, inspectorArg);
            }
            start.StartupCancel.ThrowIfCancellationRequested();
            ready = true;
            debugStart?.TrySetResult(true);
            if (!IsPaused) DebugWindow.Status = start.Attached ? $"Attached to {start.Host}:{start.Port}" : "Running";
            await ended.Task.WaitAsync(running.Token);
        }
        catch (OperationCanceledException) when (start.StartupCancel.IsCancellationRequested && !ready)
        {
            status = start.Cancelled;
            LastDebugError = status;
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            status = start.Finished;
        }
        catch (Exception error)
        {
            status = error.Message;
            LastDebugError = error.Message;
            BuildWindow.AppendError(error.Message);
        }
        finally
        {
            debugStart?.TrySetResult(false);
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
            debugger = null;
            Breakpoints.Report(null);
            IsPaused = false;
            LastPause = null;
            try { await active.DisposeAsync(); }
            finally
            {
                DebugWindow.Detach(active);
                LastDebugExitCode = active.ExitCode;
                if (active.ExitCode is int code && status == start.Finished) status = $"Process finished with exit code {code}";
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

    internal Task SendingBreakpoints { get; private set; } = Task.CompletedTask;
    private void SyncBreakpoints() => SendingBreakpoints = SendAsync();

    private async Task SendAsync()
    {
        if (debugger is not { } active) return;
        try { await active.ConfigureAsync(Breakpoints.Muted ? [] : Breakpoints.Capture()); }
        catch (Exception error) { if (active == debugger) DebugWindow.Status = error.Message; }
    }

    /// <summary>Waits until a stop past <paramref name="beforeStops"/> or the session's end, at most <paramref name="limit"/>.</summary>
    internal async Task WaitForDebugStopOrEndAsync(int beforeStops, TimeSpan limit, CancellationToken cancel)
    {
        if (DebugStopCount > beforeStops || !IsDebugging)
        {
            return;
        }
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPaused(JvmDebugPause _)
        {
            if (DebugStopCount > beforeStops)
            {
                done.TrySetResult();
            }
        }
        void OnEnded() => done.TrySetResult();
        Paused += OnPaused;
        DebugEnded += OnEnded;
        try
        {
            if (DebugStopCount > beforeStops || !IsDebugging)
            {
                return;
            }
            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(limit);
            try
            {
                await done.Task.WaitAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                // Timed out while still running; caller reports running snapshot.
            }
        }
        finally
        {
            Paused -= OnPaused;
            DebugEnded -= OnEnded;
        }
    }

    internal Task<IReadOnlyList<JvmDebugVariable>> VariablesAsync(int reference) =>
        RunningDebugger().VariablesAsync(reference);

    internal Task<JvmDebugVariable> EvaluateAsync(string expression, int frameId, string context = "watch") =>
        RunningDebugger().EvaluateAsync(expression, frameId, context);

    internal Task<JvmDebugVariable> SetVariableAsync(int reference, string name, string value) =>
        RunningDebugger().SetVariableAsync(reference, name, value);

    private JvmDebugSession RunningDebugger() =>
        debugger ?? throw new InvalidOperationException("No program is being debugged");

    internal async Task ResumeAsync(Func<JvmDebugSession, Task> command)
    {
        if (!IsPaused || debugger is not { } active) return;
        JvmDebugPause? previous = LastPause;
        IsPaused = false;
        LastPause = null;
        DebugWindow.ShowRunning();
        Resumed?.Invoke();
        try
        {
            await SendingBreakpoints;
            await command(active);
        }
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
        if (IsPaused || debugger is not { IsReady: true } active) return;
        try { await active.PauseAsync(); }
        catch (Exception error) when (active == debugger) { DebugWindow.Status = error.Message; }
    }
}
