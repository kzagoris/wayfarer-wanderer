using Passenger.Core;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class ProjectSession
{
    /// <summary>The conversation with the debug adapter; its process, unless a test gives its own.</summary>
    internal IDapTransportFactory? DebugTransports { get; init; }

    // What is asked of "the debugger" is asked of the session the Debug window shows (SelectedDebug).

    /// <summary>Whether the program shown is paused.</summary>
    public bool IsPaused => SelectedDebug.IsPaused;

    /// <summary>Whether the debug session shown runs now (paused or not), as against a build, test or run.</summary>
    public bool IsDebugging => SelectedDebug.Debugger is not null;

    /// <summary>Whether the debug session shown is attached to a remote/external JVM over JDWP.</summary>
    public bool IsAttachedDebug => SelectedDebug.Debugger?.IsAttached == true;

    /// <summary>Whether the debug session shown has completed startup/attach and is ready.</summary>
    internal bool IsDebugReady => SelectedDebug.Debugger?.IsReady == true;

    /// <summary>The host and port the last attach went to, kept across a detach so Reattach to Process can go there
    /// again; null before any attach in this folder's session.</summary>
    internal (string Host, int Port)? LastAttachTarget { get; private set; }

    /// <summary>The build whose sources the last attach went by; null for the opened folder's own.</summary>
    internal JvmOwnerKey? LastAttachOwner { get; private set; }

    /// <summary>Whether breakpoint sends from the model to the program shown are held: Force Run to Cursor holds them while only its
    /// temporary point is with the adapter, so a model change does not put the person's points back mid-run. The
    /// person's Mute toggle and enabled flags are untouched; the real points are sent again when the hold ends.</summary>
    internal bool BreakpointsSyncHeld => SelectedDebug.SyncHeld;

    /// <summary>The debug session shown while it runs.</summary>
    internal JvmDebugSession? Debugger => SelectedDebug.Debugger;

    /// <summary>Where the step filters and whether a condition's error stops are read as a session starts:
    /// the window's settings, set as the folder opens; null (a session no window started) leaves the
    /// adapter session's own defaults.</summary>
    internal Func<AppSettings>? DebuggerSettingsProvider { get; set; }

    /// <summary>The step filters and whether a condition's error stops, put to every live session at once (<see cref="DebugRun.ApplySettingsAsync"/>).</summary>
    internal void ApplyDebuggerSettings(AppSettings settings)
    {
        foreach (DebugRun run in Runs.OfType<DebugRun>()) _ = run.ApplySettingsAsync(settings);
    }

    /// <summary>The UI inspector agent attached to the debugged program shown, if any.</summary>
    internal JvmUiInspector? ActiveDebugInspector => SelectedDebug.Inspector;

    /// <summary>The latest pause snapshot of the program shown while suspended, cleared when execution resumes or ends.</summary>
    internal JvmDebugPause? LastPause => SelectedDebug.LastPause;

    /// <summary>Counts the pauses of the program shown (<see cref="DebugRun.StopCount"/>).</summary>
    internal int DebugStopCount => SelectedDebug.StopCount;

    /// <summary>Exit code of the debuggee shown, once it exited cleanly.</summary>
    internal int? LastDebugExitCode => SelectedDebug.ExitCode;

    /// <summary>Error message if the debug session shown failed to launch or run.</summary>
    internal string? LastDebugError => SelectedDebug.Error;

    // Of the program shown alone, but for DebugEnded: one that stops comes to be shown, unless the one that is stands paused itself.

    public event Action<JvmDebugFrame>? PausedAt;

    /// <summary>Raised on the UI thread with the full pause snapshot when the debugger suspends.</summary>
    internal event Action<JvmDebugPause>? Paused;

    /// <summary>Raised on the UI thread when a debug session ends, whichever it is.</summary>
    internal event Action? DebugEnded;

    /// <summary>Raised on the window's thread as the target runs on after a stop, or the session ends.</summary>
    public event Action? Resumed;

    public Task DebugAsync(JvmLaunchConfiguration configuration, IReadOnlyDictionary<string, int[]>? breakpoints = null, bool useGiven = false) =>
        DebugAsync(MainDebug, new DebugStart(false, configuration, useGiven, breakpoints));

    /// <summary>Starts a debug session in a page of its own or in Debug's, whose operation a test debug may hold already.</summary>
    private Task DebugAsync(DebugRun run, DebugStart start, CancellationTokenSource? reserved = null)
    {
        WorkspaceTrust.Check(Root);
        if (!run.IsBeside && reserved is null && IsMainRunning) throw new InvalidOperationException("Another workspace command is running.");
        run.Start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task work = DebugLoopAsync(run, start, reserved);
        run.Work = Task.WhenAny(work);
        return work;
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
        return DebugAsync(MainDebug, new DebugStart(true, Breakpoints: breakpoints, Host: host, Port: port,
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
        return DebugAsync(MainDebug, new DebugStart(true, Host: host, Port: port,
            TimeoutMs: timeoutMs, StartupCancel: startupCancel, Of: of, Target: target), reservedOperation);
    }

    /// <summary>Waits until the debug session being started is ready (true) or has failed or ended (false).</summary>
    internal Task<bool> WaitForDebugStartAsync(CancellationToken cancel) =>
        (MainDebug.Start?.Task ?? Task.FromResult(false)).WaitAsync(cancel);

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
    private async Task DebugLoopAsync(DebugRun run, DebugStart start, CancellationTokenSource? reservedOperation = null)
    {
        CancellationTokenSource running = Begin(run, start.Configuration, start.Configuration is { } named ? ProgramOf(named) : $"{start.Host}:{start.Port}", default, reservedOperation);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DebugToolWindow window = run.Window;
        var active = new JvmDebugSession(window.Console, DebugTransports, build);
        if (DebuggerSettingsProvider is { } settingsNow)
        {
            AppSettings settings = settingsNow();
            active.StepFilters = settings.StepFilters;
            active.StopOnConditionError = settings.StopOnConditionError;
        }
        run.Debugger = active;
        window.Attach(active);
        void IfCurrent(Action update) => OnUi(() =>
        {
            if (run.Debugger == active && !running.IsCancellationRequested) update();
        });
        active.ConsoleOutput += text => IfCurrent(() => window.Console.Say(text));
        active.Binding += result => IfCurrent(() =>
        {
            var point = Breakpoints.All.FirstOrDefault(p => p.Key == result.Id);
            if (point == null || !point.Enabled || Breakpoints.Muted) return;
            if (!result.Verified && result.Message != "Pending class load" && point.BindingIn(run)?.Message != result.Message)
                window.Console.Say($"{point.Display}: {result.Message}");
            Breakpoints.Report(run, result);
        });
        active.Hit += id => IfCurrent(() => Breakpoints.Hit(id));
        active.Output += line => IfCurrent(() => BuildWindow.Append(line));
        active.Ended += () => ended.TrySetResult();
        active.Paused += pause => IfCurrent(() =>
        {
            // Heard in the flow of whoever last set the program going: an attached agent's stop stays behind.
            using Shell.AgentAsks.Scope _ = Shell.AgentAsks.Begin(run.AgentBeside);
            // One that stands paused is being looked at: this one's tab says that it stopped too.
            if (SelectedDebug != run && !SelectedDebug.IsPaused) Select(run);
            run.Pause(pause);
            window.ShowPause(pause);
            run.TellPaused(pause);
            if (SelectedDebug == run)
            {
                if (pause.Frames.FirstOrDefault(frame => frame.Path is not null) is { } top) PausedAt?.Invoke(top);
                Paused?.Invoke(pause);
            }
            RunsChanged?.Invoke();
        });
        window.Status = start.Starting;
        if (!run.IsBeside) BuildWindow.Reset();
        string status = start.Finished;
        JvmUiInspector? inspector = null;
        bool ready = false;
        try
        {
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(running.Token, start.StartupCancel);
            if (start.Configuration is { } stepped && !run.IsBeside) await RunBeforeAsync(TargetOf(stepped), run, running, startup.Token);
            SelectedBuild of = start.Of ?? await BuildForWorkAsync(start.Configuration is { } asked ? WorkSelection.Of(asked) : WorkSelection.OfBuild(start.Owner), running, startup.Token);
            WorkspaceSnapshot snapshot = of.Snapshot;
            active.SourcesOfOthers = SourcesBeside(of);
            active.ProgramStarts = () => Starts(running, window.Console.SayBelow);
            var initial = start.Breakpoints;
            if (initial == null)
            {
                initial = new Dictionary<string, int[]>();
                await active.ConfigureAsync(Breakpoints.ForDebugger(run));
            }
            if (start.Attached)
            {
                worked = run.Worked = new(of, start.Target);
                // Tests that run go on without their link, but not without trust.
                Action? look = !of.IsLink ? null : start.Of is null ? () => of.Now() : () => WorkspaceTrust.Check(Root);
                if (start.Of is null && of.Owner is not null) OnUi(() => window.Console.Say($"Sources are looked for in {of.Called}."));
                // It runs already. Of tests that are debugged their build tool said so.
                if (start.Of is null) Starts(running, window.Console.Say, isAttached: true);
                await active.AttachAsync(snapshot, start.Host, start.Port, initial, start.TimeoutMs, startup.Token, start.Target, look);
            }
            else
            {
                JvmLaunchConfiguration configuration = start.Configuration!;
                JvmLaunchConfiguration effective = start.UseGiven
                    ? configuration
                    : JvmTarget.Saved(await launches.ListAsync(running.Token), snapshot, configuration, Linked) ?? configuration;
                JvmTarget target = await JvmDebugSession.DebugTargetAsync(snapshot, effective, startup.Token);
                run.Worked = new(of, target);
                if (!run.IsBeside) worked = run.Worked;
                if (Sibling(run, of, target) is { } sibling)
                {
                    active.AsBuilt = true;
                    if (sibling is DebugRun like && start.Breakpoints is null)
                    {
                        // An edit since that one's build moved the points, and not the classes: their lines there are what that was told.
                        Breakpoints.Report(run, null);
                        await active.ConfigureAsync(Breakpoints.ForDebugger(run, like));
                    }
                }
                else if (WhyNotCompile(run, target) is { } used)
                {
                    throw new InvalidOperationException(used + ".");
                }
                else if (run.IsBeside)
                {
                    BuildWindow.Reset();
                }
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
                    run.Inspector = inspector;
                }
                await active.StartAsync(target, effective, initial, inspectorArg, Now, startup.Token);
            }
            start.StartupCancel.ThrowIfCancellationRequested();
            ready = true;
            run.IsBuilt = !start.Attached;
            run.HasStarted = true;
            run.Start?.TrySetResult(true);
            if (active.TargetExited is { } exited)
            {
                run.Stop = StopOf(run, () => run.AskToEndAsync(active), said =>
                {
                    window.Console.SayBelow(said);
                    window.Status = said;
                }, exited);
            }
            if (!run.IsPaused) window.Status = start.Attached ? $"Attached to {start.Host}:{start.Port}" : "Running";
            TellRuns();
            await ended.Task.WaitAsync(running.Token);
        }
        catch (OperationCanceledException) when (start.StartupCancel.IsCancellationRequested && !ready)
        {
            status = start.Cancelled;
            run.Error = status;
        }
        catch (OperationCanceledException) when (EndedBefore(running) is { } why)
        {
            status = why.Message;
            run.Error = why.Message;
            BuildWindow.AppendError(why.Message);
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            status = start.Finished;
        }
        catch (StepFailedException kept)
        {
            status = kept.Message;
            run.Error = kept.Message;
            window.Console.Say(kept.Message);
            StepSaid?.Invoke(kept.Message, false);
        }
        catch (Exception error)
        {
            status = error.Message;
            run.Error = error.Message;
            BuildWindow.AppendError(error.Message);
        }
        finally
        {
            run.Start?.TrySetResult(false);
            try
            {
                run.Inspector = null;
                inspector?.Dispose();
            }
            catch (Exception)
            {
            }
            run.LetGo();
            Breakpoints.Report(run, null);
            try { await active.DisposeAsync(); }
            finally
            {
                window.Detach(active);
                run.ExitCode = active.ExitCode;
                if (active.ExitCode is int code && status == start.Finished) status = $"Process finished with exit code {code}";
                window.Status = status;
                End(run, running, isReserved: reservedOperation is not null);
                OnUi(() =>
                {
                    if (SelectedDebug == run) Resumed?.Invoke();
                    run.TellEnded();
                    DebugEnded?.Invoke();
                });
            }
        }
    }

    /// <summary>The source roots of the other builds in the opened folder: a file of theirs is none of the program's, though its name and package are.</summary>
    private IReadOnlyList<string> SourcesBeside(SelectedBuild of) => of.Owner is null ? []
        : [.. linked.Builds.Where(build => !SelectionOwners.Same(build.Owner, of.Owner)).SelectMany(build => build.Snapshot.Modules).SelectMany(module => module.SourceRoots).Select(root => root.Path).Distinct(PathNames.Comparer)];

    /// <summary>A program runs on after a stop: where it is the one shown, its mark goes from the editor.</summary>
    internal void HasRunOn(DebugRun run)
    {
        if (SelectedDebug == run) Resumed?.Invoke();
        TellRuns();
    }

    /// <summary>The breakpoints on their way to the debuggers, all of them.</summary>
    internal Task SendingBreakpoints => Task.WhenAll(Runs.OfType<DebugRun>().Select(run => run.SendingBreakpoints));

    private void SyncBreakpoints()
    {
        foreach (DebugRun run in Runs.OfType<DebugRun>()) run.SyncBreakpoints();
    }

    /// <summary>Waits until a stop past <paramref name="beforeStops"/> or the session's end, at most <paramref name="limit"/>.
    /// An end is the whole operation's: the debugger goes first, then its cleanup and, for a test debug, the build writing
    /// its reports, and another command is refused until they are done.</summary>
    /// <param name="run">The program waited for; the one shown where none is given.</param>
    internal async Task WaitForDebugStopOrEndAsync(int beforeStops, TimeSpan limit, CancellationToken cancel, DebugRun? run = null)
    {
        run ??= SelectedDebug;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        await run.WaitForStopAsync(beforeStops, limit, cancel);
        TimeSpan left = limit - System.Diagnostics.Stopwatch.GetElapsedTime(began);
        if (run.StopCount > beforeStops || run.Debugger is not null || left <= TimeSpan.Zero)
        {
            return;
        }
        Task ending = Task.WhenAll(run.Work, run.IsBeside ? Task.CompletedTask : testDebugEnded?.Task ?? Task.CompletedTask);
        // How it ended is the snapshot's to say; only that it has is waited for.
        await Task.WhenAny(ending, Task.Delay(left, cancel));
        cancel.ThrowIfCancellationRequested();
    }

    internal Task<IReadOnlyList<JvmDebugVariable>> VariablesAsync(int reference) =>
        RunningDebugger().VariablesAsync(reference);

    internal Task<JvmDebugVariable> EvaluateAsync(string expression, int frameId, string context = "watch") =>
        RunningDebugger().EvaluateAsync(expression, frameId, context);

    internal Task<JvmDebugVariable> SetVariableAsync(int reference, string name, string value) =>
        RunningDebugger().SetVariableAsync(reference, name, value);

    private JvmDebugSession RunningDebugger() =>
        SelectedDebug.Debugger ?? throw new InvalidOperationException("No program is being debugged");

    internal Task ResumeAsync(Func<JvmDebugSession, Task> command) => ResumeAsync(command, throwOnError: false);

    /// <summary>Has the program shown run on (<see cref="DebugRun.ResumeAsync"/>).</summary>
    internal Task ResumeAsync(Func<JvmDebugSession, Task> command, bool throwOnError) => SelectedDebug.ResumeAsync(command, throwOnError);

    /// <summary>Pauses the program shown.</summary>
    internal Task PauseAsync() => SelectedDebug.PauseAsync();

    /// <summary>Detaches from the JVM shown, where it was attached to.</summary>
    internal Task DetachDebugAsync() => SelectedDebug.DetachAsync();

    /// <summary>Drops a frame of the program shown.</summary>
    internal Task DropFrameAsync(int frameId) => DropFrameAsync(frameId, throwOnError: false);

    internal Task DropFrameAsync(int frameId, bool throwOnError) => SelectedDebug.DropFrameAsync(frameId, throwOnError);
}
