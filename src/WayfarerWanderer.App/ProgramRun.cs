using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

/// <summary>What a program or tests run of: the build, with the model they were started with, and what of it, where that is one thing.</summary>
internal sealed record Worked(SelectedBuild Of, JvmTarget? Target);

/// <summary>One program the session runs or debugs, with all that is its own: its console, its Stop, what ends it, and how it ended. The
/// session has one for Run and one for Debug, which start in the workspace's one operation and are used again by each start; and one for each
/// copy started beside them, whose operation is its own. A UI-thread object.</summary>
internal class ProgramRun(ProjectSession session, bool isBeside)
{
    protected ProjectSession Session { get; } = session;

    /// <summary>Whether it was started beside what ran, by Run Another Copy or Debug Another Copy.</summary>
    public bool IsBeside { get; } = isBeside;

    public virtual bool IsDebug => false;

    /// <summary>What is run: the configuration's own name or its class, without a copy's number.</summary>
    public string Program { get; set; } = string.Empty;

    /// <summary>Which of the programs of that name it is: 1 for the first, which its name does not say.</summary>
    public int Place { get; set; } = 1;

    /// <summary>What it is called on its tab, in the status bar and to an agent; empty before anything ran in it.</summary>
    public string Name => Named(Program, Place);

    /// <summary>What the program of a name and a place among those is called.</summary>
    public static string Named(string program, int place) => place > 1 ? $"{program} #{place}" : program;

    /// <summary>What it was started with last; null before any start, and for a JVM attached to.</summary>
    public JvmLaunchConfiguration? Configuration { get; set; }

    /// <summary>The shell command it runs, or ran last; null for a program of the JVM's.</summary>
    public ShellRunConfiguration? Shell { get; set; }

    /// <summary>Whether it is a shell command, which holds no classes and no build: whatever else runs goes on beside it.</summary>
    public bool IsShell => Shell is not null;

    /// <summary>The start it is a step of, before or after another configuration's program; null for one started itself.</summary>
    public StepsRun? StepOf { get; init; }

    /// <summary>Where a step stands that has not begun: "waiting", or that it was left out; null once it has.</summary>
    public string? Waits { get; set; }

    /// <summary>How often a person or an agent has pressed Stop since it started.</summary>
    public int Stops { get; set; }

    /// <summary>Why it was not started, where one of its steps before kept it; null else.</summary>
    public string? KeptBy { get; set; }

    /// <summary>Its page of the Run window; null for one that is debugged, and in a session with no Run window.</summary>
    public RunPage? Page { get; init; }

    /// <summary>What ends it, from the moment its start begins until all of it is gone; null while nothing runs in it.</summary>
    public CancellationTokenSource? Operation { get; set; }

    /// <summary>Whether it runs, is being started or is being ended.</summary>
    public bool IsActive => Operation is not null;

    /// <summary>Its Stop, while its program runs.</summary>
    public ProgramStop? Stop { get; set; }

    /// <summary>Whether it was asked to end and shuts down, or is being ended.</summary>
    public bool IsShuttingDown => Stop is { Way: not null };

    /// <summary>The UI inspector in its JVM, if any.</summary>
    public JvmUiInspector? Inspector { get; set; }

    /// <summary>What it runs of, while it does.</summary>
    public Worked? Worked { get; set; }

    /// <summary>The program Run started while it runs: its main class, and its JVM's process id where the JVM itself was
    /// started. A build tool's process id is never taken for it.</summary>
    public (string MainClass, VerifiedJvmTarget? Target)? Started { get; set; }

    /// <summary>The file the build tool makes as the program it was asked to run starts (<see cref="JvmLaunchConfiguration.StartedFile"/>).</summary>
    public string? StartedFile { get; set; }

    private bool isLaunched;

    /// <summary>Whether its start is over: its program runs, not merely what compiles it.</summary>
    public bool HasStarted
    {
        get
        {
            if (isLaunched && StartedFile is { } made && File.Exists(made)) DeleteStartedFile();
            return isLaunched && StartedFile is null;
        }
        set => isLaunched = value;
    }

    /// <summary>Whether its program runs on classes known to be compiled: not so of a task of the build's own, which compiles when it will.</summary>
    public bool IsBuilt { get; set; }

    /// <summary>Done once nothing of its last start is left.</summary>
    public Task Work { get; set; } = Task.CompletedTask;

    /// <summary>The Rerun that waits for it to shut down, which Stop gives up; null while none does.</summary>
    public object? RestartWaits { get; set; }

    /// <summary>The exit code its program ended with; null while it runs, and where it was ended before it had one.</summary>
    public int? ExitCode { get; set; }

    /// <summary>Why its start failed, or its session ended; null where neither did.</summary>
    public string? Error { get; set; }

    /// <summary>Its process's id, where it is known to be the JVM's.</summary>
    public virtual VerifiedJvmTarget? Target => Started?.Target is { IsAlive: true } direct ? direct : null;

    /// <summary>A start begins: what was known of the last is forgotten.</summary>
    public virtual void Begin(CancellationTokenSource operation, JvmLaunchConfiguration? configuration)
    {
        (Operation, Configuration) = (operation, configuration);
        (ExitCode, Error, StartedFile, isLaunched, IsBuilt) = (null, null, null, false, false);
        (Stops, Waits, KeptBy) = (0, null, null);
    }

    /// <summary>All of it is gone.</summary>
    public virtual void End()
    {
        (Operation, Worked, Started, isLaunched, IsBuilt) = (null, null, null, false, false);
        DeleteStartedFile();
    }

    /// <summary>The file has said what it is for, or never will.</summary>
    private void DeleteStartedFile()
    {
        if (StartedFile is not { } made) return;
        StartedFile = null;
        try { File.Delete(made); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Passenger.Core.PassengerLog.Write(error.Message); }
    }

    /// <summary>How it does, for its tab's mark.</summary>
    public virtual RunState State =>
        IsActive ? !HasStarted || IsShuttingDown ? RunState.Between : RunState.Running
        : Waits is not null ? RunState.None
        : Error is not null || ExitCode is not (null or 0) && !WasStopped ? RunState.Failed
        : Program.Length == 0 ? RunState.None : RunState.Stopped;

    /// <summary>How it does, in words.</summary>
    public virtual string Said =>
        IsActive ? !HasStarted ? "starting" : IsShuttingDown ? "shutting down" : "running"
        : Waits is { } waits ? waits
        : Error is { } why ? why
        : ExitCode is int code ? $"ended with exit code {code}"
        : Program.Length == 0 ? string.Empty : "ended";

    /// <summary>Whether Stop ended it: what it exited with then is no failure of its own.</summary>
    public bool WasStopped { get; set; }
}

/// <summary>A program that is debugged, launched or attached to: the debugger, what it stopped at, and the page of the Debug window that shows
/// it. What is stepped, looked at or evaluated is this one's alone.</summary>
internal sealed class DebugRun(ProjectSession session, bool isBeside, Func<DebugToolWindow> window) : ProgramRun(session, isBeside)
{
    public override bool IsDebug => true;

    /// <summary>Its page of the Debug window.</summary>
    public DebugToolWindow Window => window();

    /// <summary>The debugger, from its start until it is let go of.</summary>
    public JvmDebugSession? Debugger { get; set; }

    public bool IsPaused { get; set; }

    /// <summary>The latest pause snapshot while suspended, cleared when execution resumes or ends.</summary>
    public JvmDebugPause? LastPause { get; private set; }

    /// <summary>Monotonically incremented on every pause so callers waiting on a step or continue never miss a fast stop.</summary>
    public int StopCount { get; private set; }

    /// <summary>Whether what the model changes is held back (<see cref="ProjectSession.BreakpointsSyncHeld"/>).</summary>
    public bool SyncHeld { get; set; }

    /// <summary>The last breakpoints on their way to it.</summary>
    public Task SendingBreakpoints { get; private set; } = Task.CompletedTask;

    /// <summary>Done as its start succeeded (true) or did not; null before any.</summary>
    public TaskCompletionSource<bool>? Start { get; set; }

    /// <summary>Raised on the UI thread with the full pause snapshot when this program stops.</summary>
    public event Action<JvmDebugPause>? Paused;

    /// <summary>Raised on the UI thread once its session has ended.</summary>
    public event Action? Ended;

    public override VerifiedJvmTarget? Target => VerifiedJvmTarget.Debugged(Debugger);

    public override string Said => IsActive && IsPaused ? "paused" : base.Said;

    public override RunState State => IsActive && IsPaused ? RunState.Between : base.State;

    public override void Begin(CancellationTokenSource operation, JvmLaunchConfiguration? configuration)
    {
        base.Begin(operation, configuration);
        LastPause = null;
        SyncHeld = false;
        Driven();
        Start ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Whether the attached agent beside the person last started or resumed this session, so stops come behind.</summary>
    internal bool AgentBeside { get; private set; } = App.Shell.AgentAsks.Beside;

    /// <summary>Records whoever last set this program going or asked it to stop.</summary>
    internal void Driven() => AgentBeside = App.Shell.AgentAsks.Beside;

    /// <summary>The debugger is let go of: nothing is paused any more.</summary>
    public void LetGo()
    {
        Debugger = null;
        IsPaused = false;
        LastPause = null;
    }

    public void Pause(JvmDebugPause pause)
    {
        IsPaused = true;
        LastPause = pause;
        StopCount++;
    }

    /// <summary>What waits for this program's stops hears of one.</summary>
    public void TellPaused(JvmDebugPause pause) => Paused?.Invoke(pause);

    public void TellEnded() => Ended?.Invoke();

    /// <summary>It runs on: what was shown of the stop is gone.</summary>
    private void RunOn()
    {
        Driven();
        IsPaused = false;
        LastPause = null;
        Window.ShowRunning();
        Session.HasRunOn(this);
    }

    /// <summary>Says a failure in its page's status, and in its console too.</summary>
    private void Say(string said, bool inConsole = false)
    {
        Window.Status = said;
        if (inConsole) Window.Console.Say(said);
    }

    /// <summary>The step filters and whether a condition's error stops, put to the live session at once (both wanted values set together, sent only
    /// once the session is connected, so a change while a session is starting is what its start sends); a failure is said in the Debug window, as a
    /// breakpoint resend's is.</summary>
    public async Task ApplySettingsAsync(Shell.Settings.AppSettings asked)
    {
        if (Debugger is not { } active || active.HasEnded || IsShuttingDown) return;
        try
        {
            await active.SetDebuggerSettingsAsync(asked.StepFilters, asked.StopOnConditionError);
        }
        catch (Exception error) when (active == Debugger)
        {
            Say(error.Message, inConsole: true);
        }
        catch (Exception)
        {
            // The session ended under the change; nothing is left to tell.
        }
    }

    /// <summary>Has the debugger let the program go, from a stop too, and asks it to end; what was shown of the stop is gone.</summary>
    public async Task<bool> AskToEndAsync(JvmDebugSession active)
    {
        if (!await active.AskToEndAsync(async ask => await UiThread.InvokeAsync(ask)))
        {
            return false;
        }
        if (Debugger == active && IsPaused) RunOn();
        return true;
    }

    private Debugging.Breakpoints Points => Session.Breakpoints;

    /// <summary>The points changed: they are sent as they are for this program.</summary>
    public void SyncBreakpoints() => SendingBreakpoints = SendAsync();

    private async Task SendAsync()
    {
        if (SyncHeld || IsShuttingDown || Debugger is not { } active) return;
        try { await active.ConfigureAsync(Points.ForDebugger(this)); }
        catch (Exception error) { if (active == Debugger) Say(error.Message); }
    }

    /// <summary>Ends a held breakpoint sync (Force Run to Cursor) and sends the real points again, as the
    /// task <see cref="SendingBreakpoints"/> now is: the assignment stands before this returns, so any resume
    /// begun after it awaits the restore rather than running on without the person's points. A failed
    /// restore on a session still live is said in the Debug window's status and console, not swallowed.</summary>
    public Task RestoreBreakpointsAsync()
    {
        SyncHeld = false;
        return SendingBreakpoints = Debugger is { } active ? RestoreAsync(active) : Task.CompletedTask;
    }

    private async Task RestoreAsync(JvmDebugSession active)
    {
        try { await active.ConfigureAsync(Points.ForDebugger(this)); }
        catch (Exception error) when (active == Debugger)
        {
            Say($"Cannot restore breakpoints: {error.Message}", inConsole: true);
        }
        catch (Exception)
        {
            // The session ended under the restore; nothing is left to send to.
        }
    }

    /// <summary>Waits until a stop past <paramref name="beforeStops"/> or the session's end, at most <paramref name="limit"/>.</summary>
    public async Task WaitForStopAsync(int beforeStops, TimeSpan limit, CancellationToken cancel)
    {
        if (StopCount > beforeStops || Debugger is null)
        {
            return;
        }
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPaused(JvmDebugPause _)
        {
            if (StopCount > beforeStops)
            {
                done.TrySetResult();
            }
        }
        void OnEnded() => done.TrySetResult();
        Paused += OnPaused;
        Ended += OnEnded;
        try
        {
            if (StopCount > beforeStops || Debugger is null)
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
            Ended -= OnEnded;
        }
    }

    /// <summary>As the other, and past an end until all that ran it is gone too (<see cref="ProjectSession.WaitForDebugStopOrEndAsync"/>).</summary>
    public Task WaitForStopOrEndAsync(int beforeStops, TimeSpan limit, CancellationToken cancel) =>
        Session.WaitForDebugStopOrEndAsync(beforeStops, limit, cancel, this);

    /// <summary>Resumes with <paramref name="command"/>; a rejected resume restores the pause it left and
    /// says why in the Debug window, and with <paramref name="throwOnError"/> also throws, so a caller
    /// waiting for the next stop (the MCP tools) hears the failure at once instead of timing out on the
    /// unchanged pause.</summary>
    public async Task ResumeAsync(Func<JvmDebugSession, Task> command, bool throwOnError)
    {
        if (!IsPaused || Debugger is not { } active) return;
        JvmDebugPause? previous = LastPause;
        RunOn();
        try
        {
            await SendingBreakpoints;
            await command(active);
        }
        catch (Exception error) when (active == Debugger)
        {
            IsPaused = true;
            LastPause = previous;
            Say(error.Message);
            Session.TellRuns();
            if (throwOnError) throw;
        }
    }

    /// <summary>Pause: suspends the target's threads; the stop shows as a breakpoint's does.</summary>
    public async Task PauseAsync()
    {
        if (IsPaused || Debugger is not { IsReady: true } active) return;
        Driven();
        try { await active.PauseAsync(); }
        catch (Exception error) when (active == Debugger) { Say(error.Message); }
    }

    /// <summary>Detach: disconnects from an attached JVM leaving it running; the session ends as Stop's does, without
    /// the target being stopped. The last attach target stays for Reattach to Process.</summary>
    public async Task DetachAsync()
    {
        if (Debugger is not { IsAttached: true } active) return;
        try { await active.DetachAsync(); }
        catch (Exception error) when (active == Debugger) { Say(error.Message); }
    }

    /// <summary>Drop Frame (Reset Frame): execution rewinds to the chosen frame's call site; the adapter's
    /// <c>restart</c> stop follows as any pause does. With <paramref name="throwOnError"/> a rejected pop
    /// also throws, for callers waiting on the restart stop (the MCP tools).</summary>
    public async Task DropFrameAsync(int frameId, bool throwOnError)
    {
        if (Debugger is not { } active) return;
        Driven();
        try { await active.DropFrameAsync(frameId); }
        catch (Exception error) when (active == Debugger)
        {
            Say(error.Message);
            if (throwOnError) throw;
        }
    }
}
