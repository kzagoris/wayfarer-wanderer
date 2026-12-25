using Passenger.Core;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class ProjectSession
{
    private JvmDebugSession? debugger;

    /// <summary>The conversation with the debug adapter; its process, unless a test gives its own.</summary>
    internal IDapTransportFactory? DebugTransports { get; init; }

    private Task? debugWork;
    private TaskCompletionSource<bool>? debugStart;

    public bool IsPaused { get; private set; }

    /// <summary>Whether a debug session runs now (paused or not), as against a build, test or run.</summary>
    public bool IsDebugging => debugger is not null;

    /// <summary>Whether the active debug session is attached to a remote/external JVM over JDWP.</summary>
    public bool IsAttachedDebug => debugger?.IsAttached == true;

    /// <summary>Whether the active debug session has completed startup/attach and is ready.</summary>
    internal bool IsDebugReady => debugger?.IsReady == true;

    /// <summary>The host and port the last attach went to, kept across a detach so Reattach to Process can go there
    /// again; null before any attach in this folder's session.</summary>
    internal (string Host, int Port)? LastAttachTarget { get; private set; }

    /// <summary>The build whose sources the last attach went by; null for the opened folder's own.</summary>
    internal JvmOwnerKey? LastAttachOwner { get; private set; }

    /// <summary>Whether breakpoint sends from the model are held: Force Run to Cursor holds them while only its
    /// temporary point is with the adapter, so a model change does not put the person's points back mid-run. The
    /// person's Mute toggle and enabled flags are untouched; the real points are sent again when the hold ends.</summary>
    internal bool BreakpointsSyncHeld { get; set; }

    /// <summary>The active debug session while one runs.</summary>
    internal JvmDebugSession? Debugger => debugger;

    /// <summary>Where the step filters and whether a condition's error stops are read as a session starts:
    /// the window's settings, set as the folder opens; null (a session no window started) leaves the
    /// adapter session's own defaults.</summary>
    internal Func<AppSettings>? DebuggerSettingsProvider { get; set; }

    /// <summary>The step filters and whether a condition's error stops, put to the live session at once where
    /// one runs (both wanted values set together, sent only once the session is connected, so a change while a
    /// session is starting is what its start sends); a failure is said in the Debug window, as a breakpoint
    /// resend's is.</summary>
    internal void ApplyDebuggerSettings(AppSettings settings)
    {
        if (debugger is not { } active || active.HasEnded || IsShuttingDown)
        {
            return;
        }
        _ = ApplyAsync(active, settings);

        async Task ApplyAsync(JvmDebugSession session, AppSettings asked)
        {
            try
            {
                await session.SetDebuggerSettingsAsync(asked.StepFilters, asked.StopOnConditionError);
            }
            catch (Exception error) when (session == debugger)
            {
                DebugWindow.Status = error.Message;
                DebugWindow.Console.Say(error.Message);
            }
            catch (Exception)
            {
                // The session ended under the change; nothing is left to tell.
            }
        }
    }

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

    /// <summary>Attaches the interactive debugger to an external JVM listening for JDWP at <paramref name="host"/>:<paramref name="port"/>. What runs
    /// there is not known: its sources are looked for in the <paramref name="owner"/>'s build, the opened folder's own where none is given.</summary>
    public Task AttachDebugAsync(string host, int port, IReadOnlyDictionary<string, int[]>? breakpoints = null, int timeoutMs = 15000,
        CancellationToken startupCancel = default, JvmOwnerKey? owner = null)
    {
        WorkspaceTrust.Check(Root);
        if (IsRunning) throw new InvalidOperationException("Another workspace command is running.");
        LastAttachTarget = (host.Trim(), port);
        LastAttachOwner = owner;
        debugStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return debugWork = DebugLoopAsync(new DebugStart(true, Breakpoints: breakpoints, Host: host, Port: port,
            TimeoutMs: timeoutMs, StartupCancel: startupCancel, Owner: owner));
    }

    /// <summary>Attaches for a test debug whose caller has already reserved the workspace operation for the whole
    /// build-and-debug lifecycle (see <c>DebugTestAsync</c>): the loop runs inside that reservation instead of
    /// taking its own, so <see cref="IsRunning"/> stands from the build's first moment until both the build and
    /// this session have cleaned up, and Stop (which cancels the operation) ends both at once.</summary>
    /// <param name="of">The build, with the snapshot the test was resolved in: an import that began since is not waited for, as the test's JVM
    /// stands suspended.</param>
    /// <param name="target">What runs in the JVM, whose own sources are looked in first; null for the whole project's tests.</param>
    internal Task AttachDebugForTestAsync(SelectedBuild of, JvmTarget? target, string host, int port, int timeoutMs, CancellationToken startupCancel,
        CancellationTokenSource reservedOperation)
    {
        WorkspaceTrust.Check(Root);
        if (!ReferenceEquals(operation, reservedOperation))
        {
            throw new InvalidOperationException("Another workspace command is running.");
        }
        LastAttachTarget = (host.Trim(), port);
        LastAttachOwner = of.IsLink ? of.Owner : null;
        debugStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return debugWork = DebugLoopAsync(new DebugStart(true, Host: host, Port: port,
            TimeoutMs: timeoutMs, StartupCancel: startupCancel, Of: of, Target: target), reservedOperation);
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
        CancellationToken StartupCancel = default,
        SelectedBuild? Of = null,
        JvmTarget? Target = null,
        JvmOwnerKey? Owner = null)
    {
        public string Starting => Attached ? $"Attaching to {Host}:{Port}…" : "Starting debugger…";

        public string Finished => Attached ? $"Detached from {Host}:{Port}" : "Debugger finished";

        public string Cancelled => Attached ? $"Attach to {Host}:{Port} cancelled" : "Debugger stopped";
    }

    /// <summary>One debug session, launched or attached: wires its events to the window, starts it, and cleans up after it
    /// however it ends. Launch and attach differ only in the start call and the words shown. With
    /// <paramref name="reservedOperation"/> the loop runs inside a caller's reservation (a test debug's) and leaves
    /// ending it to that caller; without one it takes and ends its own operation.</summary>
    private async Task DebugLoopAsync(DebugStart start, CancellationTokenSource? reservedOperation = null)
    {
        CancellationTokenSource running = reservedOperation ?? BeginOperation(default);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = new JvmDebugSession(DebugWindow.Console, DebugTransports, build);
        if (DebuggerSettingsProvider is { } settingsNow)
        {
            AppSettings settings = settingsNow();
            active.StepFilters = settings.StepFilters;
            active.StopOnConditionError = settings.StopOnConditionError;
        }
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
            SelectedBuild of = start.Of ?? await BuildForWorkAsync(start.Configuration is { } asked ? WorkSelection.Of(asked) : WorkSelection.OfBuild(start.Owner), running, startup.Token);
            WorkspaceSnapshot snapshot = of.Snapshot;
            active.SourcesOfOthers = SourcesBeside(of);
            active.ProgramStarts = () => Starts(running, DebugWindow.Console.SayBelow);
            var initial = start.Breakpoints;
            if (initial == null)
            {
                initial = new Dictionary<string, int[]>();
                await active.ConfigureAsync(Breakpoints.ForDebugger());
            }
            if (start.Attached)
            {
                worked = new(of, start.Target);
                // Tests that run go on without their link, but not without trust.
                Action? look = !of.IsLink ? null : start.Of is null ? () => of.Now() : () => WorkspaceTrust.Check(Root);
                if (start.Of is null && of.Owner is not null) OnUi(() => DebugWindow.Console.Say($"Sources are looked for in {of.Called}."));
                // It runs already. Of tests that are debugged their build tool said so.
                if (start.Of is null) Starts(running, DebugWindow.Console.Say, isAttached: true);
                await active.AttachAsync(snapshot, start.Host, start.Port, initial, start.TimeoutMs, startup.Token, start.Target, look);
            }
            else
            {
                JvmLaunchConfiguration configuration = start.Configuration!;
                JvmLaunchConfiguration effective = start.UseGiven
                    ? configuration
                    : JvmTarget.Saved(await launches.ListAsync(running.Token), snapshot, configuration, Linked) ?? configuration;
                JvmTarget target = await JvmDebugSession.DebugTargetAsync(snapshot, effective, startup.Token);
                worked = new(of, target);
                SayOlderModel(of, target.Module);
                // A Stop marks the operation at once, and tells what is linked to it, as the start is, a moment later.
                WorkspaceSnapshot? Now()
                {
                    running.Token.ThrowIfCancellationRequested();
                    return of.Now();
                }
                string? inspectorArg = null;
                if (await PrepareUiInspectorAsync(target, effective, JvmLaunch.Ready(target, effective, direct: true, Now, startup.Token), startup.Token) is { } preparedInspector)
                {
                    inspector = preparedInspector.Inspector;
                    inspectorArg = preparedInspector.AgentArg;
                    ActiveDebugInspector = inspector;
                }
                await active.StartAsync(target, effective, initial, inspectorArg, Now, startup.Token);
            }
            start.StartupCancel.ThrowIfCancellationRequested();
            ready = true;
            debugStart?.TrySetResult(true);
            if (active.TargetExited is { } exited)
            {
                programStop = StopOf(() => AskDebuggedToEndAsync(active), said =>
                {
                    DebugWindow.Console.SayBelow(said);
                    DebugWindow.Status = said;
                }, exited);
            }
            if (!IsPaused) DebugWindow.Status = start.Attached ? $"Attached to {start.Host}:{start.Port}" : "Running";
            await ended.Task.WaitAsync(running.Token);
        }
        catch (OperationCanceledException) when (start.StartupCancel.IsCancellationRequested && !ready)
        {
            status = start.Cancelled;
            LastDebugError = status;
        }
        catch (OperationCanceledException) when (EndedBefore(running) is { } why)
        {
            status = why.Message;
            LastDebugError = why.Message;
            BuildWindow.AppendError(why.Message);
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
                if (reservedOperation is null)
                {
                    worked = null;
                    EndOperation(running);
                }
                EndStop();
                OnUi(() =>
                {
                    Resumed?.Invoke();
                    DebugEnded?.Invoke();
                });
            }
        }
    }

    /// <summary>The source roots of the other builds in the opened folder: a file of theirs is none of the program's, though its name and package are.</summary>
    private IReadOnlyList<string> SourcesBeside(SelectedBuild of) => of.Owner is null ? []
        : [.. linked.Builds.Where(build => !SelectionOwners.Same(build.Owner, of.Owner)).SelectMany(build => build.Snapshot.Modules).SelectMany(module => module.SourceRoots).Select(root => root.Path).Distinct(PathNames.Comparer)];

    /// <summary>Has the debugger let the program go, from a stop too, and asks it to end; what was shown of the stop is gone.</summary>
    private async Task<bool> AskDebuggedToEndAsync(JvmDebugSession active)
    {
        if (!await active.AskToEndAsync(async ask => await Shell.UiThread.InvokeAsync(ask)))
        {
            return false;
        }
        if (debugger == active && IsPaused)
        {
            IsPaused = false;
            LastPause = null;
            DebugWindow.ShowRunning();
            Resumed?.Invoke();
        }
        return true;
    }

    internal Task SendingBreakpoints { get; private set; } = Task.CompletedTask;
    private void SyncBreakpoints() => SendingBreakpoints = SendAsync();

    private async Task SendAsync()
    {
        if (BreakpointsSyncHeld || IsShuttingDown || debugger is not { } active) return;
        try { await active.ConfigureAsync(Breakpoints.ForDebugger()); }
        catch (Exception error) { if (active == debugger) DebugWindow.Status = error.Message; }
    }

    /// <summary>Ends a held breakpoint sync (Force Run to Cursor) and sends the real points again, as the
    /// task <see cref="SendingBreakpoints"/> now is: the assignment stands before this returns, so any resume
    /// begun after it awaits the restore rather than running on without the person's points. A failed
    /// restore on a session still live is said in the Debug window's status and console, not swallowed.</summary>
    internal Task RestoreBreakpointsAsync()
    {
        BreakpointsSyncHeld = false;
        if (debugger is not { } active)
        {
            SendingBreakpoints = Task.CompletedTask;
            return SendingBreakpoints;
        }
        SendingBreakpoints = RestoreAsync(active);
        return SendingBreakpoints;
    }

    private async Task RestoreAsync(JvmDebugSession active)
    {
        try { await active.ConfigureAsync(Breakpoints.ForDebugger()); }
        catch (Exception error) when (active == debugger)
        {
            string message = $"Cannot restore breakpoints: {error.Message}";
            DebugWindow.Status = message;
            DebugWindow.Console.Say(message);
        }
        catch (Exception)
        {
            // The session ended under the restore; nothing is left to send to.
        }
    }

    /// <summary>Waits until a stop past <paramref name="beforeStops"/> or the session's end, at most <paramref name="limit"/>.
    /// An end is the whole operation's: the debugger goes first, then its cleanup and, for a test debug, the build writing
    /// its reports, and another command is refused until they are done.</summary>
    internal async Task WaitForDebugStopOrEndAsync(int beforeStops, TimeSpan limit, CancellationToken cancel)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        await WaitForDebuggerAsync(beforeStops, limit, cancel);
        TimeSpan left = limit - System.Diagnostics.Stopwatch.GetElapsedTime(began);
        if (DebugStopCount > beforeStops || IsDebugging || left <= TimeSpan.Zero)
        {
            return;
        }
        Task ending = Task.WhenAll(debugWork ?? Task.CompletedTask, testDebugEnded?.Task ?? Task.CompletedTask);
        // How it ended is the snapshot's to say; only that it has is waited for.
        await Task.WhenAny(ending, Task.Delay(left, cancel));
        cancel.ThrowIfCancellationRequested();
    }

    private async Task WaitForDebuggerAsync(int beforeStops, TimeSpan limit, CancellationToken cancel)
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

    internal Task ResumeAsync(Func<JvmDebugSession, Task> command) => ResumeAsync(command, throwOnError: false);

    /// <summary>Resumes with <paramref name="command"/>; a rejected resume restores the pause it left and
    /// says why in the Debug window, and with <paramref name="throwOnError"/> also throws, so a caller
    /// waiting for the next stop (the MCP tools) hears the failure at once instead of timing out on the
    /// unchanged pause.</summary>
    internal async Task ResumeAsync(Func<JvmDebugSession, Task> command, bool throwOnError)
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
            if (throwOnError) throw;
        }
    }

    /// <summary>Pause: suspends the target's threads; the stop shows as a breakpoint's does.</summary>
    internal async Task PauseAsync()
    {
        if (IsPaused || debugger is not { IsReady: true } active) return;
        try { await active.PauseAsync(); }
        catch (Exception error) when (active == debugger) { DebugWindow.Status = error.Message; }
    }

    /// <summary>Detach: disconnects from an attached JVM leaving it running; the session ends as Stop's does, without
    /// the target being stopped. The last attach target stays for Reattach to Process.</summary>
    internal async Task DetachDebugAsync()
    {
        if (debugger is not { IsAttached: true } active) return;
        try { await active.DetachAsync(); }
        catch (Exception error) when (active == debugger) { DebugWindow.Status = error.Message; }
    }

    /// <summary>Drop Frame (Reset Frame): execution rewinds to the chosen frame's call site; the adapter's
    /// <c>restart</c> stop follows as any pause does. With <paramref name="throwOnError"/> a rejected pop
    /// also throws, for callers waiting on the restart stop (the MCP tools).</summary>
    internal Task DropFrameAsync(int frameId) => DropFrameAsync(frameId, throwOnError: false);

    internal async Task DropFrameAsync(int frameId, bool throwOnError)
    {
        if (debugger is not { } active) return;
        try { await active.DropFrameAsync(frameId); }
        catch (Exception error) when (active == debugger)
        {
            DebugWindow.Status = error.Message;
            if (throwOnError) throw;
        }
    }
}
