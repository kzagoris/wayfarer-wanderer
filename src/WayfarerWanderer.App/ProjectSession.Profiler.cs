using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

/// <summary>Profiling for a session: a program or a test started with a recording, or a running JVM attached to. A program
/// started holds the workspace's one command as Run's does; its recording is apart from it, as an attached JVM's is, so a
/// snapshot can be asked for meanwhile. Each way in needs a trusted folder.</summary>
public sealed partial class ProjectSession
{
    /// <summary>How long Stop and closing the folder wait for a profiled program: longer than every limit within, so only
    /// what keeps none reaches it.</summary>
    internal TimeSpan ProfileStopLimit { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>How long a profiled test's build has to end once it was told to.</summary>
    private static readonly TimeSpan BuildStopLimit = TimeSpan.FromSeconds(10);

    private readonly Lock profilerGate = new();
    private Task? profileWork;

    /// <summary>The one recording being started, from before anything is made or asked for it until it is
    /// <see cref="Profiling"/> or came to nothing: there is one recording at a time, however it is started.</summary>
    private ProfilerReservation? profilerReserved;

    /// <summary>A recording on its way. Held by its identity.</summary>
    private sealed class ProfilerReservation(JvmProfilingPreset preset)
    {
        public JvmProfilingPreset Preset { get; } = preset;
        public TaskCompletionSource<JvmProfilingSession> Published { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The jcmd to use, by the project and the module; a test gives its own.</summary>
    internal Func<WorkspaceSnapshot?, JvmModuleKey?, JcmdClient> ProfilerTool { get; set; } = (snapshot, module) => JcmdClient.Locate(snapshot, module);

    /// <summary>The program Run started while it runs: its main class, and its JVM's process id where Run started the JVM
    /// itself. A build tool's process id is never taken for it.</summary>
    private (string MainClass, VerifiedJvmTarget? Target)? runningProgram;

    internal void TrackProgram(string mainClass, IJvmProgram program, bool direct) =>
        runningProgram = (mainClass, direct ? VerifiedJvmTarget.Direct(program, SimpleName(mainClass)) : null);

    /// <summary>What a program or tests run of: the build, with the model they were started with, and what of it, where that is one thing.</summary>
    private sealed record Worked(SelectedBuild Of, JvmTarget? Target);

    /// <summary>What the program, debug session or tests under way are of; null while nothing runs.</summary>
    private Worked? worked;

    /// <summary>What <see cref="Profiling"/> records was started of; null where that is not known.</summary>
    private SelectedBuild? recordedOf;

    /// <summary>The build that a recording is of, with the model its program was started with; null where that is not known, or another recording has followed.</summary>
    internal SelectedBuild? BuildRecorded(JvmProfilingSession? recording)
    {
        lock (profilerGate)
        {
            return recording is not null && Profiling == recording ? recordedOf : null;
        }
    }

    /// <summary>The jcmd for the program under way: of its own build's JDKs, where builds are linked.</summary>
    private JcmdClient ProgramTool() => worked is { Of.Owner: not null } its ? ProfilerTool(its.Of.Snapshot, its.Target?.Module) : ProfilerTool(Snapshot, null);

    /// <summary>What a recording is told as: its class or test, with its build in brackets where another build has one that reads alike.</summary>
    private string RecordedAs(Worked? of, string name)
    {
        if (of is not { Of: { Owner: { } owner } build })
        {
            return name;
        }
        string module = of.Target?.Of.Name ?? string.Empty;
        return build.Label(module) != module || linked.Builds.Any(other => !SelectionOwners.Same(other.Owner, owner) && other.Snapshot.MainClasses.Any(main => SimpleName(main.ClassName) == name))
            ? $"{name} ({build.Called})" : name;
    }

    /// <summary><see cref="BuildForWorkAsync"/> for the profiler, whose window says why there is none.</summary>
    private async Task<SelectedBuild> BuildToProfileAsync(WorkSelection selection, CancellationTokenSource running)
    {
        try
        {
            return await BuildForWorkAsync(selection, running);
        }
        catch (SelectionRefusedException refused) when (linked.HasLinks)
        {
            throw new ProfilerFailure(refused.Message) { IsSafeForAgent = true };
        }
    }

    /// <summary>The newest recording: under way, or ended and not yet followed by another.</summary>
    public JvmProfilingSession? Profiling { get; private set; }

    /// <summary>Whether a recording is under way.</summary>
    public bool IsProfiling => Profiling is { } live && !JvmRecordingLifecycle.IsTerminal(live.State);

    /// <summary>Whether a recording is being started, its program perhaps still compiled.</summary>
    public bool IsProfilerStarting
    {
        get
        {
            lock (profilerGate)
            {
                return profilerReserved is not null;
            }
        }
    }

    /// <summary>Whether a program or a test started with the profiler has not been let go of yet.</summary>
    internal bool IsProfiledWorkRunning => profileWork is { IsCompleted: false };

    /// <summary>Raised on the window's thread as a recording begins, changes its state, or ends.</summary>
    public event Action? ProfilingChanged;

    /// <summary>Raised on the window's thread once a recording has ended, with its last file; null where it left none.</summary>
    public event Action<JvmProfilingSession, string?>? ProfilingEnded;

    /// <summary>The state folder this project's recordings are kept in. A test sets one of its own.</summary>
    internal string ProfilerState
    {
        get => profilerState ??= ProjectState.FolderOf(EditorApplication.State?.Root ?? StateStore.DefaultRoot, Root);
        set => profilerState = value;
    }

    private string? profilerState;

    /// <summary>How long each part of a launched recording's work may take. A test sets its own.</summary>
    internal JvmProfilingLimits ProfilerLimits { get; set; } = new();

    /// <summary>Runs a configuration with a recording from its start. Ends as the program does.</summary>
    /// <exception cref="ProfilerFailure">It cannot be profiled; nothing was started.</exception>
    public Task<ProcessResult> ProfileAsync(JvmLaunchConfiguration configuration, JvmProfilingPreset preset = JvmProfilingPreset.Default,
        CancellationToken cancellationToken = default) => StartProfile(configuration, preset, cancellationToken).Completion;

    internal ProfilingCoordinator.Launch StartProfile(JvmLaunchConfiguration configuration, JvmProfilingPreset preset, CancellationToken cancellationToken)
    {
        WorkspaceTrust.Check(Root);
        ProfilerReservation mine = ReserveProfiler(preset);
        Task<ProcessResult> completion = Hold(WithReservationAsync(mine, () => RunAsync(configuration, mine, cancellationToken)));
        return new(completion, mine.Published.Task);
    }

    /// <summary>Runs one test class or method with a recording of the JVM it runs in.</summary>
    /// <exception cref="ProfilerFailure">It cannot be profiled; nothing was started.</exception>
    public Task<TestRunResult> ProfileTestsAsync(TestSelector selector, JvmProfilingPreset preset = JvmProfilingPreset.Default,
        CancellationToken cancellationToken = default)
    {
        WorkspaceTrust.Check(Root);
        ProfilerReservation mine = ReserveProfiler(preset);
        return Hold(WithReservationAsync(mine, () => RunTestsAsync(selector, null, mine, cancellationToken)));
    }

    /// <summary>Takes the one recording's place, at once: a <see cref="ProfilerFailure"/> where another has it.</summary>
    private ProfilerReservation ReserveProfiler(JvmProfilingPreset preset)
    {
        ProfilerReservation mine = new(preset);
        lock (profilerGate)
        {
            if (profilerReserved is not null)
            {
                throw new ProfilerFailure("The profiler is starting already.") { IsSafeForAgent = true };
            }
            if (IsProfiling)
            {
                throw new ProfilerFailure($"'{Profiling!.Target}' is being profiled. Stop profiling it first.") { IsSafeForAgent = true };
            }
            profilerReserved = mine;
        }
        OnUi(() => ProfilingChanged?.Invoke());
        return mine;
    }

    /// <summary>Gives the place up where no recording came to take it (<see cref="Follow"/>).</summary>
    private void ReleaseProfiler(ProfilerReservation mine)
    {
        lock (profilerGate)
        {
            if (profilerReserved != mine)
            {
                return;
            }
            profilerReserved = null;
        }
        OnUi(() => ProfilingChanged?.Invoke());
    }

    /// <summary>Clears a pending reservation whose preparation timed out on Stop so the workspace is not left blocked.</summary>
    private void AbandonPendingProfilerReservation()
    {
        lock (profilerGate)
        {
            if (profilerReserved is null)
            {
                return;
            }
            profilerReserved = null;
        }
        OnUi(() => ProfilingChanged?.Invoke());
    }

    private async Task<T> WithReservationAsync<T>(ProfilerReservation mine, Func<Task<T>> start)
    {
        try
        {
            return await start();
        }
        finally
        {
            ReleaseProfiler(mine);
        }
    }

    /// <summary>Keeps profiled work for Stop to wait for, beside any before it that has not ended: a program whose recording
    /// was stopped runs on.</summary>
    private Task<T> Hold<T>(Task<T> work)
    {
        // What each comes to is its caller's to hear.
        profileWork = profileWork is { IsCompleted: false } before ? Task.WhenAll(before, Task.WhenAny(work)) : Task.WhenAny(work);
        return work;
    }

    /// <summary>The JVMs running on this machine, the one Run or Debug started first.</summary>
    /// <returns>The JVMs, and the process id of Run's or Debug's where it is among them.</returns>
    public async Task<(IReadOnlyList<LocalJvmProcess> Processes, int? Active)> ListLocalJvmsAsync(CancellationToken cancellationToken = default)
    {
        WorkspaceTrust.Check(Root);
        IReadOnlyList<LocalJvmProcess> found = await ProfilerTool(Snapshot, null).ListLocalJvmsAsync(cancellationToken);
        int? active = ActiveAmong(found, WorkspaceTarget()?.ProcessId);
        return ([.. found.OrderByDescending(process => process.Pid == active)], active);
    }

    internal static int? ActiveAmong(IReadOnlyList<LocalJvmProcess> found, int? processId) =>
        processId is not null && found.Any(process => process.Pid == processId) ? processId : null;

    /// <summary>Starts a recording in a JVM running on this machine, which goes on running whatever becomes of it.</summary>
    public async Task<JvmProfilingSession> AttachProfilerAsync(LocalJvmProcess process, JvmProfilingPreset preset = JvmProfilingPreset.Default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(process);
        WorkspaceTrust.Check(Root);
        ProfilerReservation mine = ReserveProfiler(preset);
        try
        {
            RefusePaused(process.Pid);
            using CancellationTokenSource starting = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            Worked? its = WorkspaceTarget()?.ProcessId == process.Pid ? worked : null;
            JvmProfilingSession attached = await JvmProfilingSession.AttachAsync(its is null ? ProfilerTool(Snapshot, null) : ProgramTool(), process.Pid,
                $"{SimpleName(process.MainClass)} ({process.Pid})", preset, ProfilerState, starting.Token);
            if (lifetime.IsCancellationRequested)
            {
                // The folder was closed as the recording began.
                await attached.DisposeAsync();
                throw new OperationCanceledException();
            }
            Follow(attached, mine, its?.Of);
            return attached;
        }
        finally
        {
            ReleaseProfiler(mine);
        }
    }

    /// <summary>Starts a recording in the Java program currently running or being debugged in this workspace, requiring a
    /// verified workspace-owned process ID and never scanning <c>jcmd -l</c> to guess among external JVMs. The program goes on
    /// running whatever becomes of the recording.</summary>
    /// <exception cref="ProfilerFailure">No workspace program with a verified PID is running, it is paused in the debugger,
    /// or another recording is under way.</exception>
    public async Task<JvmProfilingSession> AttachProfilerToActiveAsync(JvmProfilingPreset preset = JvmProfilingPreset.Default,
        CancellationToken cancellationToken = default)
    {
        WorkspaceTrust.Check(Root);
        ProfilerReservation mine = ReserveProfiler(preset);
        try
        {
            using CancellationTokenSource starting = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            VerifiedJvmTarget target = WorkspaceTarget() ?? throw new ProfilerFailure(NoVerifiedTarget) { IsSafeForAgent = true };
            int processId = target.ProcessId;
            RefusePaused(processId);
            Worked? its = worked;
            JvmProfilingSession attached = await JvmProfilingSession.AttachAsync(ProgramTool(), processId,
                RecordedAs(its, target.Name), preset, ProfilerState, starting.Token);
            bool handedOff = false;
            try
            {
                if (lifetime.IsCancellationRequested)
                {
                    throw new OperationCanceledException();
                }
                if (!target.IsAlive || WorkspaceTarget()?.ProcessId != processId)
                {
                    throw new ProfilerFailure("The workspace's active Java program changed or ended while attaching.") { IsSafeForAgent = true };
                }
                RefusePaused(processId);
                Follow(attached, mine, its?.Of);
                handedOff = true;
                return attached;
            }
            finally
            {
                if (!handedOff)
                {
                    await attached.DisposeAsync();
                }
            }
        }
        finally
        {
            ReleaseProfiler(mine);
        }
    }

    private VerifiedJvmTarget? WorkspaceTarget()
    {
        if (Profiling is { Ownership: JvmRecordingOwnership.Launched, HasProgramExited: false } launch)
        {
            // Do not fall back to Run's PID while this launch is settling or awaiting confirmation.
            return launch.VerifiedTarget;
        }
        return VerifiedJvmTarget.Debugged(debugger) ?? (runningProgram?.Target is { IsAlive: true } direct ? direct : null);
    }

    private string NoVerifiedTarget => runningProgram is not null || IsProfiling
        ? "There is no verified workspace-owned process ID yet. Wait for the JVM or choose it in Attach Profiler"
        : "No Java program started in this workspace is running";

    /// <summary>The completion signal for the memory snapshot currently in flight, without retaining the completed
    /// <see cref="MemorySnapshot"/> graph.</summary>
    private Task? memoryWork;

    /// <summary>How a memory snapshot is taken; a test gives one that asks no JVM.</summary>
    internal Func<JcmdClient, IProgress<string>?, JvmHeapCapture>? HeapCapture { get; set; }

    /// <summary>Whether a memory snapshot is being taken.</summary>
    public bool IsTakingMemorySnapshot
    {
        get
        {
            lock (profilerGate)
            {
                return memoryWork is { IsCompleted: false };
            }
        }
    }

    // An explicitly attached JVM may be inspected from the window. An agent is bound to its own session.
    private VerifiedJvmTarget? LiveProgram() => IsProfiling ? Profiling?.VerifiedTarget : WorkspaceTarget();

    /// <summary>Why no memory snapshot can be taken now, or null.</summary>
    public string? WhyNotMemorySnapshot =>
        !IsTrusted ? Refusals.Untrusted
        : IsTakingMemorySnapshot ? "A memory snapshot is being taken already"
        : LiveProgram() is not { } program ? NoVerifiedTarget
        : IsPaused && debugger?.LocalProcessId is var held && (held is null || held == program.ProcessId) ? "The debugger holds the program paused: resume it first"
        : null;

    /// <summary>Takes a memory snapshot of the program running here. It collects all its garbage and stands still meanwhile.</summary>
    /// <exception cref="ProfilerFailure">None could be taken, and why.</exception>
    public Task<MemorySnapshot> TakeMemorySnapshotAsync(HeapReferencePolicy policy = HeapReferencePolicy.StrongOnly, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        WorkspaceTrust.Check(Root);
        if (WhyNotMemorySnapshot is { } why)
        {
            throw new ProfilerFailure(why + ".") { IsPaused = IsPaused && debugger?.LocalProcessId is var held && (held is null || held == LiveProgram()?.ProcessId) };
        }
        VerifiedJvmTarget target = LiveProgram() ?? throw new ProfilerFailure(NoVerifiedTarget);
        return RunMemorySnapshotAsync(IsProfiling ? Profiling : null, target, policy, progress, cancellationToken);
    }

    /// <summary>Takes a memory snapshot bound strictly to <paramref name="expectedSession"/> and its verified
    /// <paramref name="expectedPid"/>. Refuses if the active recording has been replaced, terminated, or paused in the debugger.</summary>
    internal Task<MemorySnapshot> TakeMemorySnapshotForSessionAsync(
        JvmProfilingSession expectedSession,
        int expectedPid,
        HeapReferencePolicy policy = HeapReferencePolicy.StrongOnly,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedSession);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedPid);
        WorkspaceTrust.Check(Root);
        VerifiedJvmTarget target = ValidateExpectedSession(expectedSession, expectedPid);
        return RunMemorySnapshotAsync(expectedSession, target, policy, progress, cancellationToken);
    }

    private VerifiedJvmTarget ValidateExpectedSession(JvmProfilingSession expectedSession, int expectedPid)
    {
        if (!ReferenceEquals(Profiling, expectedSession))
        {
            throw new ProfilerFailure("The profiling session was replaced before the memory snapshot could be taken.") { IsSafeForAgent = true };
        }
        if (expectedSession.HasProgramExited)
        {
            throw new ProfilerFailure("The program ended before its memory snapshot could be taken.") { IsSafeForAgent = true };
        }
        if (JvmRecordingLifecycle.IsTerminal(expectedSession.State))
        {
            throw new ProfilerFailure("The profiling session ended before the memory snapshot could be taken.") { IsSafeForAgent = true };
        }
        if (expectedSession.ProcessId != expectedPid)
        {
            throw new ProfilerFailure("The profiling session process ID changed before the memory snapshot could be taken.") { IsSafeForAgent = true };
        }
        if (expectedSession.VerifiedTarget is not { } target)
        {
            throw new ProfilerFailure("The JVM was not ready for a memory snapshot.") { IsSafeForAgent = true };
        }
        RefusePaused(expectedPid, allowUnboundDebugger: true);
        return target;
    }

    private Task<MemorySnapshot> RunMemorySnapshotAsync(
        JvmProfilingSession? expectedSession,
        VerifiedJvmTarget target,
        HeapReferencePolicy policy,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        TaskCompletionSource memoryDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task tracking = memoryDone.Task;
        lock (profilerGate)
        {
            if (memoryWork is { IsCompleted: false })
            {
                throw new ProfilerFailure("A memory snapshot is being taken already.") { IsSafeForAgent = true };
            }
            memoryWork = tracking;
        }
        OnUi(() => ProfilingChanged?.Invoke());
        return TakeAsync();

        async Task<MemorySnapshot> TakeAsync()
        {
            using CancellationTokenSource taking = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            try
            {
                JcmdClient jcmd = ProgramTool();
                JvmHeapCapture capture = HeapCapture?.Invoke(jcmd, progress) ?? new JvmHeapCapture(jcmd, ProfilerState) { Progress = progress };
                WorkspaceTrust.Check(Root);
                if (expectedSession is not null)
                {
                    ValidateExpectedSession(expectedSession, target.ProcessId);
                }
                else if (!target.IsAlive || LiveProgram()?.ProcessId != target.ProcessId)
                {
                    throw new ProfilerFailure("The active Java program changed before the memory snapshot.");
                }
                RefusePaused(target.ProcessId, allowUnboundDebugger: true);
                return await capture.TakeAsync(target, policy, taking.Token);
            }
            finally
            {
                lock (profilerGate)
                {
                    if (ReferenceEquals(memoryWork, tracking))
                    {
                        memoryWork = null;
                    }
                }
                memoryDone.TrySetResult();
                // Once this has ended, as IsTakingMemorySnapshot then says.
                Dispatcher.UIThread.Post(() => ProfilingChanged?.Invoke());
            }
        }
    }

    /// <summary>Retries deferred temporary heap-dump deletions for this session and surfaces a persistent warning if any
    /// file still cannot be removed on teardown.</summary>
    internal string? RetryHeapDumpCleanup()
    {
        JvmHeapCapture.CleanupFolderLeftovers(ProfilerState);
        if (JvmHeapCapture.CleanupWarningFor(ProfilerState) is { } warning)
        {
            PassengerLog.Write(warning);
            OnUi(() => BuildWindow.AppendError(warning));
            return warning;
        }
        return null;
    }

    internal string? WhyNotRecordingAction(JvmRecordingAction action) =>
        !IsTrusted ? Refusals.Untrusted
        : Profiling is not { } live ? "No recording is active"
        : action != JvmRecordingAction.StopProgram && IsPaused && debugger?.LocalProcessId == live.ProcessId
            ? "Resume the paused JVM first"
            : live.WhyNot(action);

    /// <summary>Get Snapshot: the file written; the recording goes on.</summary>
    public Task<string> SnapshotProfilingAsync() => Asked().SnapshotAsync();

    /// <summary>Stop Profiling: the recording's last file; the program runs on.</summary>
    public Task<string> StopProfilingAsync() => Asked().StopProfilingAsync();

    /// <summary>Detach: the recording ended with no file, the program running on.</summary>
    public Task DetachProfilerAsync() => Asked().DetachAsync();

    /// <summary>Stop Program: the recording's last file, null where none could be written before the program ended.</summary>
    public Task<string?> StopProfiledProgramAsync() =>
        (Profiling ?? throw new ProfilerFailure("Nothing is being profiled.")).StopProgramAsync();

    /// <summary>The recording, for an action its JVM has to answer.</summary>
    private JvmProfilingSession Asked()
    {
        WorkspaceTrust.Check(Root);
        JvmProfilingSession live = Profiling ?? throw new ProfilerFailure("Nothing is being profiled.");
        RefusePaused(live.ProcessId);
        return live;
    }

    /// <summary>A JVM the debugger holds paused answers no jcmd.</summary>
    private void RefusePaused(int? processId, bool allowUnboundDebugger = false)
    {
        if (processId is not null && IsPaused && (debugger?.LocalProcessId == processId || (allowUnboundDebugger && debugger?.LocalProcessId is null)))
        {
            throw new ProfilerFailure("The debugger holds this program paused. Resume it first.") { IsPaused = true, IsSafeForAgent = true };
        }
    }

    /// <summary>Starts a prepared program in Run's console and follows its recording until the program ends. Ended before
    /// that (Stop, or its folder closed), the recording is written first.</summary>
    private async Task<ProcessResult> FollowProfiledAsync(JvmProfilingPlan plan, JcmdClient jcmd, JvmProfilingRecording recording,
        SelectedBuild of, JvmLaunchConfiguration configuration, ProfilerReservation mine, Action ready, CancellationToken cancel)
    {
        IJvmProgramHost host = RunWindow?.Console ?? (IJvmProgramHost)new PipedProgramHost(line => OnUi(() => BuildWindow.Append(line)));
        System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
        await using IJvmProgram program = await host.StartAsync(plan.Start, ready, cancel);
        TrackProgram(configuration.MainClass, program, plan.Handoff is null);
        JvmProfilingSession recorded = JvmProfilingSession.Launched(jcmd, recording, plan.Handoff is { } handoff
            ? JvmProfiledProgram.ThroughBuild(program.Exited, program.Stop, handoff) : JvmProfiledProgram.Direct(program), ProfilerLimits);
        try
        {
            Follow(recorded, mine, of);
            int exitCode = await program.Exited.WaitAsync(cancel);
            // A build tool's end is not the program's: one that its daemon runs on is waited for until it exits (even
            // after Stop Profiling ended its recording), or until Stop / Rerun cancels this operation.
            await recorded.ProgramExited.WaitAsync(cancel);
            return new ProcessResult(exitCode, [], time.Elapsed);
        }
        finally
        {
            if (!recorded.HasProgramExited)
            {
                await recorded.StopLaunchedProgramAsync();
            }
            await recorded.DisposeAsync();
        }
    }

    /// <summary>A test run's recording: what its JVM is started with, and what ends its build.</summary>
    private sealed record ProfiledTests(JcmdClient Jcmd, JvmProfilingRecording Recording, JvmPidHandoff Handoff, CancellationTokenSource Build)
    {
        public IReadOnlyList<string> JvmArguments => [.. Handoff.JvmArguments, Recording.JvmArgument];

        public JvmProfilingSession? Session { get; set; }

        /// <summary>The build that runs the tests.</summary>
        public Task? Running { get; set; }
    }

    /// <summary>Makes what a test run is recorded with; the handoff's folder is <see cref="EndProfiledAsync"/>'s to remove.</summary>
    private ProfiledTests ProfileTests(Worked of, TestSelector selector, JvmProfilingPreset preset)
    {
        JcmdClient jcmd = ProfilerTool(of.Of.Snapshot, of.Target?.Module);
        string target = RecordedAs(of, SimpleName(selector.ClassName) + (selector.MethodName is { Length: > 0 } method ? "." + method : ""));
        JvmProfilingRecording recording = JvmProfilingRecording.New(ProfilerState, target, preset);
        return new ProfiledTests(jcmd, recording, JvmPidHandoff.New(recording), new CancellationTokenSource());
    }

    /// <summary>Makes a test run's recording the session's, once the build that runs the tests has started.</summary>
    private void FollowProfiled(ProfiledTests tests, Task build, SelectedBuild of, ProfilerReservation mine)
    {
        tests.Session = JvmProfilingSession.Launched(tests.Jcmd, tests.Recording,
            JvmProfiledProgram.ThroughBuild(build, tests.Build.Cancel, tests.Handoff) with
            {
                NoJvm = $"No recording of {tests.Recording.Target} was written: its build ended without a test JVM to record. The tests did not compile, "
                    + "none was found, or the build runs them inside its own JVM (Surefire's forkCount is 0).",
            }, ProfilerLimits);
        Follow(tests.Session, mine, of);
    }

    /// <summary>Lets go of a test run's recording: the file its JVM wrote where the build has ended, else the recording
    /// written now and the build ended after it. Whatever does not end in time is said and left, and the handoff's folder
    /// goes all the same.</summary>
    private async Task EndProfiledAsync(ProfiledTests tests, CancellationToken cancel)
    {
        try
        {
            if (tests.Session is { } session)
            {
                if (tests.Running is { IsCompleted: true })
                {
                    // Its JVM ends before its build does, unless the build was cut off.
                    await Task.WhenAny(session.Ended, Task.Delay(BuildStopLimit + BuildStopLimit, cancel));
                }
                await session.DisposeAsync();
            }
        }
        finally
        {
            tests.Handoff.Delete();
            if (tests.Running is { IsCompleted: false } build)
            {
                // Stop Profiling ended the recording before: the build is all there is left to end.
                await tests.Build.CancelAsync();
                if (!await EndsAsync(build, BuildStopLimit))
                {
                    OnUi(() => BuildWindow.AppendError("The build of the profiled test did not stop, and may still be running."));
                }
            }
        }
    }

    /// <summary>Whether a task ends, however it does, before its limit is out.</summary>
    private static async Task<bool> EndsAsync(Task task, TimeSpan limit)
    {
        await Task.WhenAny(task, Task.Delay(limit));
        _ = task.ContinueWith(failed => _ = failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return task.IsCompleted;
    }

    /// <summary>Takes a recording as the session's in the place kept for it, its changes told on the window's thread for as
    /// long as it is the newest. The one before it is let go of.</summary>
    private void Follow(JvmProfilingSession recorded, ProfilerReservation mine, SelectedBuild? of)
    {
        JvmProfilingSession? before;
        lock (profilerGate)
        {
            if (profilerReserved != mine)
            {
                throw new InvalidOperationException("Another recording took this one's place.");
            }
            before = Profiling;
            Profiling = recorded;
            recordedOf = of;
            profilerReserved = null;
        }
        if (before is not null && (before.Ownership == JvmRecordingOwnership.Attached || before.HasProgramExited))
        {
            // A launched program whose recording was stopped still belongs to FollowProfiledAsync until it exits or is
            // explicitly stopped, so replacing Profiling with a new attach does not drop its JVM handle.
            IdeErrors.Observe(before.DisposeAsync().AsTask());
        }
        void Tell(Action told) => OnUi(() =>
        {
            if (Profiling == recorded)
            {
                told();
            }
        });
        recorded.Changed += () => Tell(() => ProfilingChanged?.Invoke());
        Tell(() => ProfilingChanged?.Invoke());
        mine.Published.TrySetResult(recorded);
        _ = TellEndAsync();

        async Task TellEndAsync()
        {
            string? file = await recorded.Ended.ConfigureAwait(false);
            Tell(() =>
            {
                ProfilingChanged?.Invoke();
                ProfilingEnded?.Invoke(recorded, file);
            });
        }
    }

    private static string SimpleName(string className)
    {
        string name = className[(className.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? name : name[(name.LastIndexOf('.') + 1)..];
    }
}
