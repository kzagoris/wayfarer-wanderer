using System.ComponentModel;
using System.Diagnostics;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>The program a recording is of, as its launch knows it. <see cref="Exited"/> ends with what was started: the
/// JVM itself, or the build tool that started it, whose end says nothing of the JVM's.</summary>
public sealed record JvmProfiledProgram
{
    private JvmProfiledProgram(Task exited, Action stop) => (Exited, Stop) = (exited, stop);

    public Task Exited { get; }

    public Action Stop { get; }

    /// <summary>The JVM's own process id, where it was started directly.</summary>
    public int? ProcessId { get; private init; }

    /// <summary>How the JVM says which process it is, where a build tool starts it; null for one started directly.</summary>
    public JvmPidHandoff? Handoff { get; private init; }

    /// <summary>What to say where the build tool ended and no JVM of the recording's was ever started.</summary>
    public string? NoJvm { get; init; }

    /// <summary>A program whose process is the JVM.</summary>
    public static JvmProfiledProgram Direct(IJvmProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return new JvmProfiledProgram(program.Exited, program.Stop) { ProcessId = program.ProcessId };
    }

    /// <summary>A build tool that starts the JVM, or has its daemon start it.</summary>
    public static JvmProfiledProgram ThroughBuild(Task exited, Action stop, JvmPidHandoff handoff)
    {
        ArgumentNullException.ThrowIfNull(exited);
        ArgumentNullException.ThrowIfNull(stop);
        ArgumentNullException.ThrowIfNull(handoff);
        return new JvmProfiledProgram(exited, stop) { Handoff = handoff };
    }
}

/// <summary>How long each part of a recording's work may take. A test sets its own.</summary>
public sealed record JvmProfilingLimits
{
    /// <summary>How long after its process is seen a JVM is left alone: jcmd wakes it with a signal that ends one that does
    /// not listen for it yet.</summary>
    public TimeSpan Settling { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long what is given up has to end.</summary>
    public TimeSpan GivenUp { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a JVM has to say whether a recording is its own, or to drop one that may not have begun.</summary>
    public TimeSpan Answer { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a recording has to be written before the program is stopped without it.</summary>
    public TimeSpan Finalizing { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a program told to stop has before its process is ended, and how long it then has to go.</summary>
    public TimeSpan Stopping { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How long all of <see cref="JvmProfilingSession.EndAsync"/> may take, whatever does not answer.</summary>
    public TimeSpan Ending { get; init; } = TimeSpan.FromSeconds(50);
}

/// <summary>One recording in one JVM, from its start to its end, apart from the workspace's one command at a time: a snapshot
/// and the recording's end are asked for while the program runs, launched here or not. One action runs at a time
/// (<see cref="JvmRecordingLifecycle"/>, every move under one lock); stopping the program gives up the snapshot being
/// written, and the program's own end is taken whenever it comes. A file is registered among the project's recordings only
/// once it has been written whole.</summary>
public sealed class JvmProfilingSession : IAsyncDisposable
{
    /// <summary>How long a failed jcmd waits for news that the program had ended under it.</summary>
    private static readonly TimeSpan ExitNews = TimeSpan.FromSeconds(1.5);

    /// <summary>How often a JVM is asked whether it has the recording before it is not taken for the program's.</summary>
    private const int MostChecks = 2;

    /// <summary>How often a program about to be stopped is asked for its recording, where it refuses.</summary>
    private const int MostDumps = 2;

    private readonly Lock gate = new();
    private readonly JcmdClient jcmd;
    private readonly string stateRoot;
    private readonly string id;
    private readonly string? launchFile;
    private readonly JvmProfiledProgram? program;
    private readonly JvmProfilingLimits limits;
    private readonly CancellationTokenSource released = new();
    private readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Done once the JVM's process is known, or is known not to become so.</summary>
    private readonly TaskCompletionSource looked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Done once the recording is asked to end: what only waits to be sure is cut short.</summary>
    private readonly TaskCompletionSource ending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string?> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stopwatch time = Stopwatch.StartNew();

    private JvmRecordingState state = JvmRecordingState.Recording;
    private Process? jvm;
    private Task following = Task.CompletedTask;
    private Task? disposal;
    private readonly TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile VerifiedJvmTarget? verified;
    private int files;

    /// <summary>The last file written as the program was being stopped, kept whatever became of the stop.</summary>
    private string? written;

    /// <summary>The action under way: done once it has settled, and what gives it up.</summary>
    private Task working = Task.CompletedTask;
    private CancellationTokenSource? work;

    private JvmProfilingSession(JcmdClient jcmd, string stateRoot, string id, string target, JvmProfilingPreset preset,
        JvmRecordingOwnership ownership, JvmProfilingLimits limits, string? launchFile = null, JvmProfiledProgram? program = null)
    {
        this.limits = limits;
        this.jcmd = jcmd;
        this.stateRoot = stateRoot;
        this.id = id;
        this.launchFile = launchFile;
        this.program = program;
        Target = target;
        Preset = preset;
        Ownership = ownership;
    }

    /// <summary>What is recorded, in words: a class, a test.</summary>
    public string Target { get; }

    public JvmProfilingPreset Preset { get; }

    public JvmRecordingOwnership Ownership { get; }

    /// <summary>The recording's name in the JVM.</summary>
    public string RecordingName => JvmRecordingLifecycle.Name(id);

    public JvmRecordingState State
    {
        get
        {
            lock (gate)
            {
                return state;
            }
        }
    }

    /// <summary>What went wrong with the recording or with the program's end, in words; null where nothing did.</summary>
    public string? Problem { get; private set; }

    /// <summary>The JVM's process id, once it is known.</summary>
    public int? ProcessId { get; private set; }

    /// <summary>Whether the JVM runs and can be asked for a snapshot: not while a build tool still compiles for it.</summary>
    public bool IsReady => VerifiedTarget is not null;

    public VerifiedJvmTarget? VerifiedTarget => !HasProgramExited && verified is { IsAlive: true } target ? target : null;

    /// <summary>Wait for the actual JVM, including a build's PID handoff. Short programs may exit first.</summary>
    public async Task WaitForStartupAsync(CancellationToken cancel)
    {
        await Task.WhenAny(settled.Task, ProgramExited, Ended).WaitAsync(cancel).ConfigureAwait(false);
        if (!HasProgramExited && !Ended.IsCompleted && verified is null)
        {
            throw new ProfilerFailure("The application JVM could not be verified.") { IsSafeForAgent = true };
        }
    }

    /// <summary>How long it has recorded: until now, or until it ended.</summary>
    public TimeSpan Elapsed => time.Elapsed;

    /// <summary>Whether the recorded program still runs, as it may once its recording has been stopped.</summary>
    public bool IsProgramRunning => !exited.Task.IsCompleted;

    /// <summary>Whether the program's process is still watched for its end.</summary>
    internal bool IsWatching => !following.IsCompleted;

    /// <summary>Why an action is not to be had now, or null.</summary>
    public string? WhyNot(JvmRecordingAction action)
    {
        lock (gate)
        {
            return StopsOnly(action) || (Starting(action) is null && JvmRecordingLifecycle.Apply(state, Ownership, action).Accepted) ? null
                : Starting(action) ?? JvmRecordingLifecycle.Apply(state, Ownership, action).WhyNot;
        }
    }

    /// <summary>Whether Stop Program has a program left to stop whose recording was stopped before it.</summary>
    private bool StopsOnly(JvmRecordingAction action) =>
        action == JvmRecordingAction.StopProgram && state == JvmRecordingState.Stopped && Ownership == JvmRecordingOwnership.Launched && IsProgramRunning;

    private string? Starting(JvmRecordingAction action) =>
        !IsReady && action != JvmRecordingAction.StopProgram && !JvmRecordingLifecycle.IsTerminal(state)
            ? Problem ?? "The program is still starting." : null;

    /// <summary>Done once the recording has ended, however it did, with its last file: null where it left none (a detach, or
    /// a program ended before it wrote one).</summary>
    public Task<string?> Ended => ended.Task;

    /// <summary>The state changed, or the JVM came. Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>Follows a program just started with <paramref name="recording"/>'s JVM option.</summary>
    public static JvmProfilingSession Launched(JcmdClient jcmd, JvmProfilingRecording recording, JvmProfiledProgram program) =>
        Launched(jcmd, recording, program, new JvmProfilingLimits());

    /// <summary>The same, its work limited otherwise than usual.</summary>
    public static JvmProfilingSession Launched(JcmdClient jcmd, JvmProfilingRecording recording, JvmProfiledProgram program, JvmProfilingLimits limits)
    {
        ArgumentNullException.ThrowIfNull(jcmd);
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(program);
        JvmProfilingSession session = new(jcmd, recording.StateRoot, recording.Id, recording.Target, recording.Preset,
            JvmRecordingOwnership.Launched, limits, recording.Path, program);
        session.following = session.FollowLaunchedAsync(program);
        return session;
    }

    /// <summary>Starts a recording in a JVM that runs already.</summary>
    public static Task<JvmProfilingSession> AttachAsync(JcmdClient jcmd, int processId, string target, JvmProfilingPreset preset,
        string stateRoot, CancellationToken cancel = default) =>
        AttachAsync(jcmd, processId, target, preset, stateRoot, new JvmProfilingLimits(), cancel);

    internal static async Task<JvmProfilingSession> AttachAsync(JcmdClient jcmd, int processId, string target, JvmProfilingPreset preset,
        string stateRoot, JvmProfilingLimits limits, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(jcmd);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        string settings = JvmProfilingPresets.Settings(preset);
        // Held from before the recording starts, so an id the system gives to another program later is never taken for it.
        (Process? found, ProcessObservation observation) = FindProcess(processId);
        Process process = found ?? throw new ProfilerFailure(observation == ProcessObservation.Unavailable
            ? $"Process {processId} could not be observed."
            : $"Process {processId} has ended.");
        JvmProfilingSession session = new(jcmd, stateRoot, Guid.NewGuid().ToString("N")[..12], target, preset, JvmRecordingOwnership.Attached, limits)
        {
            ProcessId = processId,
        };
        try
        {
            await jcmd.StartRecordingAsync(processId, session.RecordingName, settings, cancel).ConfigureAwait(false);
        }
        catch
        {
            // jcmd given up as it asked, or failing on the way back, says nothing of the JVM: the recording may have begun.
            await session.DropRecordingAsync(processId).ConfigureAwait(false);
            process.Dispose();
            session.released.Dispose();
            throw;
        }
        session.verified = VerifiedJvmTarget.Recorded(process, target, JvmRecordingOwnership.Attached);
        session.settled.TrySetResult();
        session.following = session.FollowAttachedAsync(process);
        return session;
    }

    /// <summary>Get Snapshot: what is recorded so far, written to a file of its own. The recording goes on.</summary>
    public Task<string> SnapshotAsync() => DoAsync(JvmRecordingAction.GetSnapshot, DumpAsync);

    /// <summary>Stop Profiling: the recording written and ended, the program running on. The program's own last file where it
    /// ended meanwhile.</summary>
    public async Task<string> StopProfilingAsync()
    {
        try
        {
            string made = await DoAsync(JvmRecordingAction.StopProfiling, async (pid, cancel) =>
            {
                string file = await DumpAsync(pid, cancel).ConfigureAwait(false);
                await jcmd.StopRecordingAsync(pid, RecordingName, cancel).ConfigureAwait(false);
                // Stopped, a recording started with a file is written there too: the same again.
                DropLaunchFile();
                return file;
            }).ConfigureAwait(false);
            End(made);
            return made;
        }
        catch (ProfilerFailure) when (exited.Task.IsCompleted && Ownership == JvmRecordingOwnership.Launched)
        {
            if (await Ended.ConfigureAwait(false) is { } last)
            {
                return last;
            }
            throw;
        }
    }

    /// <summary>Detach: the recording ended and let go of, the program running on.</summary>
    public async Task DetachAsync()
    {
        await DoAsync(JvmRecordingAction.Detach, async (pid, cancel) =>
        {
            await jcmd.StopRecordingAsync(pid, RecordingName, cancel).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        End(null);
    }

    /// <summary>Stop Program: the recording written first, then the program ended, whatever became of the recording. A
    /// snapshot being written is given up for it. The recording's file, or null where none was written.</summary>
    public async Task<string?> StopProgramAsync()
    {
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource? snapshot;
        Task before;
        int? pid;
        bool only;
        lock (gate)
        {
            only = StopsOnly(JvmRecordingAction.StopProgram);
        }
        if (only)
        {
            // Its recording was stopped before and has been kept: there is only the program to end.
            await EndProgramAsync().ConfigureAwait(false);
            DropLaunchFile();
            return null;
        }
        lock (gate)
        {
            Move(JvmRecordingAction.StopProgram);
            (before, snapshot) = (working, work);
            (working, work) = (done.Task, null);
            pid = VerifiedTarget?.ProcessId;
        }
        Changed?.Invoke();
        string? file = null, notWritten = null;
        try
        {
            GiveUp(snapshot);
            await WithinAsync(before, limits.GivenUp).ConfigureAwait(false);
            if (pid is { } process && !exited.Task.IsCompleted)
            {
                using CancellationTokenSource limit = new(limits.Finalizing);
                for (int tries = 1; file is null; tries++)
                {
                    try
                    {
                        // Past its limit it is waited for no longer, whether or not jcmd itself goes.
                        Task<string> dump = Task.Run(() => DumpAsync(process, limit.Token));
                        Observe(dump);
                        written = file = await dump.WaitAsync(limits.Finalizing + limits.GivenUp).ConfigureAwait(false);
                    }
                    catch (Exception error) when (Expected(error))
                    {
                        // Refused, as by a JVM that has only just begun, it is asked once more: one that is killed, as on Windows, writes nothing as it ends.
                        if (error is ProfilerFailure && tries < MostDumps && !limit.IsCancellationRequested)
                        {
                            await Task.WhenAny(exited.Task, Task.Delay(ExitNews)).ConfigureAwait(false);
                            if (!exited.Task.IsCompleted) continue;
                        }
                        // The program is stopped all the same; as it ends it may still write the recording itself.
                        notWritten = error is ProfilerFailure failure ? failure.Why : "The program did not write its recording in time.";
                        break;
                    }
                }
            }
            bool byItself = exited.Task.IsCompleted;
            await EndProgramAsync().ConfigureAwait(false);
            if (file is null)
            {
                file = await Task.Run(Harvest).ConfigureAwait(false);
                if (file is null)
                {
                    Problem ??= notWritten;
                }
            }
            else
            {
                DropLaunchFile();
            }
            Settle(JvmRecordingAction.StopProgram, JvmRecordingOutcome.Succeeded, byItself);
            End(file);
            return file;
        }
        catch
        {
            // Its end, come too late for the stop, was left to the stop to take.
            bool gone = exited.Task.IsCompleted;
            Settle(JvmRecordingAction.StopProgram, JvmRecordingOutcome.Failed, gone);
            if (gone)
            {
                End(file);
            }
            throw;
        }
        finally
        {
            done.SetResult();
            Changed?.Invoke();
        }
    }

    /// <summary>Completes once the recording's program has ended (or this session is disposed). Unlike <see cref="Ended"/>,
    /// this remains incomplete after <see cref="StopProfilingAsync"/> while a launched program keeps running.</summary>
    public Task ProgramExited => exited.Task;

    /// <summary>Whether the recording's program has exited or been stopped.</summary>
    public bool HasProgramExited => exited.Task.IsCompleted;

    /// <summary>Ends the recording in the one way its owner may, waiting for or giving up what is under way: the program it
    /// launched stopped, or the one it attached to let go of. Never throws for the recording's sake, and never takes longer
    /// than its limit: what could not be confirmed is <see cref="Problem"/>.</summary>
    public async Task<string?> EndAsync()
    {
        ending.TrySetResult();
        Task all = EndOwnedAsync();
        Observe(all);
        if (!await WithinAsync(all, limits.Ending).ConfigureAwait(false))
        {
            Abandon("The recording did not end in time" + (Ownership == JvmRecordingOwnership.Launched && !exited.Task.IsCompleted
                ? $": {Target}{(ProcessId is { } id ? $" (process {id})" : "")} may still be running." : "."));
        }
        else
        {
            await all.ConfigureAwait(false);
        }
        return await Ended.ConfigureAwait(false);
    }

    /// <summary>Stops a launched program even if its recording already ended via <see cref="StopProfilingAsync"/>,
    /// ensuring a daemon-owned Gradle or test JVM is not orphaned when the user stops, reruns, or closes the workspace.</summary>
    public async Task StopLaunchedProgramAsync()
    {
        if (Ownership != JvmRecordingOwnership.Launched || exited.Task.IsCompleted)
        {
            return;
        }
        if (!JvmRecordingLifecycle.IsTerminal(State))
        {
            await EndAsync().ConfigureAwait(false);
            if (exited.Task.IsCompleted)
            {
                return;
            }
        }
        Task stopping = StopRemainingLaunchedAsync();
        Observe(stopping);
        if (!await WithinAsync(stopping, limits.Ending).ConfigureAwait(false))
        {
            Problem ??= $"{Target}{(ProcessId is { } id ? $" (process {id})" : "")} did not stop in time, and may still be running.";
            Changed?.Invoke();
        }
        else
        {
            await stopping.ConfigureAwait(false);
        }
    }

    private async Task StopRemainingLaunchedAsync()
    {
        try
        {
            await EndProgramAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (Expected(error))
        {
            Problem ??= error is ProfilerFailure failure ? failure.Why : $"{Target} did not stop, and may still be running.";
            Changed?.Invoke();
        }
    }

    private async Task EndOwnedAsync()
    {
        while (true)
        {
            Task busy;
            CancellationTokenSource? under;
            lock (gate)
            {
                if (JvmRecordingLifecycle.IsTerminal(state) || ended.Task.IsCompleted)
                {
                    break;
                }
                bool now = !JvmRecordingLifecycle.IsBusy(state)
                    || (state == JvmRecordingState.Snapshotting && Ownership == JvmRecordingOwnership.Launched);
                (busy, under) = now ? (Task.CompletedTask, null) : (working, work);
                if (state == JvmRecordingState.Snapshotting)
                {
                    GiveUp(under);
                }
            }
            if (!busy.IsCompleted)
            {
                // A program being stopped is so within its own limits; anything else is given up once it has had its time.
                if (under is not null && !await WithinAsync(busy, limits.Finalizing).ConfigureAwait(false))
                {
                    GiveUp(under);
                }
                await busy.ConfigureAwait(false);
                continue;
            }
            try
            {
                if (Ownership == JvmRecordingOwnership.Launched)
                {
                    await StopProgramAsync().ConfigureAwait(false);
                }
                else
                {
                    Task let = DetachAsync();
                    Observe(let);
                    await let.WaitAsync(limits.Finalizing).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (Expected(error))
            {
                if (!JvmRecordingLifecycle.IsTerminal(State))
                {
                    // A JVM that does not answer is let go of as it is.
                    Abandon(error is ProfilerFailure failure ? failure.Why : "The program did not answer as its recording was ended.");
                }
            }
            break;
        }
        await Ended.ConfigureAwait(false);
    }

    /// <summary>Lets go of a recording whose end could not be confirmed, so nothing waits for it or is kept from starting
    /// another. A program launched may still be stopped.</summary>
    private void Abandon(string why)
    {
        lock (gate)
        {
            Problem ??= why;
            if (!JvmRecordingLifecycle.IsTerminal(state))
            {
                state = Ownership == JvmRecordingOwnership.Launched ? JvmRecordingState.Stopped : JvmRecordingState.Detached;
            }
        }
        End(written);
        Changed?.Invoke();
    }

    /// <summary>Ends the recording (<see cref="EndAsync"/>) and lets go of its process. A program whose recording was stopped
    /// before runs on.</summary>
    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            return new ValueTask(disposal ??= ReleaseAsync());
        }
    }

    private async Task ReleaseAsync()
    {
        // Off the caller's lock.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await EndAsync().ConfigureAwait(false);
        await released.CancelAsync().ConfigureAwait(false);
        bool over = await WithinAsync(following, limits.GivenUp).ConfigureAwait(false);
        Process? process;
        lock (gate)
        {
            (process, jvm) = (jvm, null);
        }
        if (process is not null)
        {
            VerifiedJvmTarget.LetGo(process);
        }
        if (over)
        {
            released.Dispose();
        }
        // Nothing more is heard of the program here, and nothing more can be asked of it.
        exited.TrySetResult();
        Changed?.Invoke();
    }

    private void End(string? file)
    {
        time.Stop();
        ended.TrySetResult(file);
    }

    /// <summary>Runs one action: refused where the recording's state does not take it, and settled before its task ends. A
    /// failure under which the program ended says so.</summary>
    private async Task<T> DoAsync<T>(JvmRecordingAction action, Func<int, CancellationToken, Task<T>> act)
    {
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource mine = new();
        VerifiedJvmTarget target;
        lock (gate)
        {
            if (Starting(action) is { } starting)
            {
                throw new ProfilerFailure(starting);
            }
            target = VerifiedTarget ?? throw new ProfilerFailure("The target JVM has ended.");
            Move(action);
            (working, work) = (done.Task, mine);
        }
        Changed?.Invoke();
        try
        {
            T made = await Task.Run(() => act(target.RequireLivePid(), mine.Token)).ConfigureAwait(false);
            Settle(action, JvmRecordingOutcome.Succeeded);
            return made;
        }
        catch (Exception error)
        {
            if (!mine.IsCancellationRequested)
            {
                await Task.WhenAny(exited.Task, Task.Delay(ExitNews)).ConfigureAwait(false);
            }
            Settle(action, JvmRecordingOutcome.Failed);
            if (exited.Task.IsCompleted)
            {
                throw new ProfilerFailure("The program ended before its recording was written.", error);
            }
            if (error is OperationCanceledException)
            {
                throw new ProfilerFailure("The snapshot was given up as the recording was ended.", error);
            }
            throw;
        }
        finally
        {
            lock (gate)
            {
                if (work == mine)
                {
                    work = null;
                }
            }
            done.SetResult();
            Changed?.Invoke();
        }
    }

    /// <summary>Takes an action's first move, under the lock.</summary>
    private void Move(JvmRecordingAction action)
    {
        if (ended.Task.IsCompleted)
        {
            throw new ProfilerFailure("The recording has already ended.");
        }
        JvmRecordingTransition move = JvmRecordingLifecycle.Apply(state, Ownership, action);
        if (!move.Accepted)
        {
            throw new ProfilerFailure(move.WhyNot!);
        }
        state = move.State;
    }

    /// <summary>Takes an action's last move. One given up for another, or that the program's end overtook, changes nothing.</summary>
    private void Settle(JvmRecordingAction action, JvmRecordingOutcome outcome, bool programExited = false)
    {
        lock (gate)
        {
            state = JvmRecordingLifecycle.Finish(state, action, outcome, programExited).State;
        }
    }

    /// <summary>Finds the program's JVM and waits for its end: the JVM's own, since a build tool's may come before it (its
    /// client stopped, the daemon's JVM running on and still writing the recording) as well as after.</summary>
    private async Task FollowLaunchedAsync(JvmProfiledProgram launched)
    {
        // Whether a JVM of the recording's is confirmed to have run and exited.
        bool ran = true;
        try
        {
            int? pid = launched.Handoff is { } handoff
                ? await handoff.WaitAsync(launched.Exited, released.Token).ConfigureAwait(false) : launched.ProcessId;
            if (pid is not { } id)
            {
                ran = launched.Handoff is null;
                if (!ran && State != JvmRecordingState.StoppingProgram)
                {
                    Problem ??= launched.NoJvm;
                }
                looked.TrySetResult();
                await QuietlyAsync(launched.Exited).WaitAsync(released.Token).ConfigureAwait(false);
            }
            else
            {
                (Process? process, ProcessObservation found) = FindProcess(id);
                if (process is not null)
                {
                    ProcessObservation endedAs = await FollowJvmAsync(launched, process, id).ConfigureAwait(false);
                    if (endedAs != ProcessObservation.ConfirmedExited)
                    {
                        ran = false;
                        if (!released.IsCancellationRequested)
                        {
                            Problem ??= $"Process {id} could not be observed to confirm exit, so its recording was left untouched.";
                        }
                    }
                }
                else if (found == ProcessObservation.Unavailable)
                {
                    ran = false;
                    Problem ??= $"Process {id} could not be observed to confirm exit, so its recording was left untouched.";
                    looked.TrySetResult();
                    Changed?.Invoke();
                    await QuietlyAsync(launched.Exited).WaitAsync(released.Token).ConfigureAwait(false);
                }
                else
                {
                    // The OS confirmed the PID no longer exists (short-lived JVM exited before handle acquisition).
                    looked.TrySetResult();
                    await QuietlyAsync(launched.Exited).WaitAsync(released.Token).ConfigureAwait(false);
                }
            }
        }
        catch (ProfilerFailure unsure)
        {
            // No one JVM is the recording's: none is touched, and nothing of what they write is kept.
            ran = false;
            Problem ??= unsure.Why;
            looked.TrySetResult();
            Changed?.Invoke();
            await Task.WhenAny(launched.Exited, Task.Delay(Timeout.InfiniteTimeSpan, released.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            looked.TrySetResult();
        }
        if (!released.IsCancellationRequested)
        {
            await TakeExitAsync(ran).ConfigureAwait(false);
        }
    }

    private async Task<ProcessObservation> FollowJvmAsync(JvmProfiledProgram launched, Process process, int id)
    {
        if (launched.Handoff is { } handoff && !Began(handoff, process, id))
        {
            process.Dispose();
            throw new ProfilerFailure($"Process {id} is not the program that was started, so it was left alone.");
        }
        lock (gate)
        {
            jvm = process;
            ProcessId = id;
        }
        looked.TrySetResult();
        Task<ProcessObservation> gone = WaitObservationAsync(process, released.Token);
        await Task.WhenAny(gone, Task.Delay(limits.Settling, released.Token)).ConfigureAwait(false);
        if (!gone.IsCompleted)
        {
            bool confirmed = launched.Handoff is null;
            if (!confirmed)
            {
                confirmed = await ConfirmAsync(id, gone).ConfigureAwait(false);
            }
            if (!gone.IsCompleted && !released.IsCancellationRequested)
            {
                if (confirmed)
                {
                    verified = VerifiedJvmTarget.Recorded(process, Target, Ownership);
                }
                else
                {
                    Problem ??= $"Process {id} could not be confirmed as the JVM running this recording.";
                }
                settled.TrySetResult();
                Changed?.Invoke();
            }
        }
        return await gone.ConfigureAwait(false);
    }

    private static bool Began(JvmPidHandoff handoff, Process process, int id)
    {
        try
        {
            return handoff.Began(id, process.StartTime);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            // Only accept if the process is confirmed to have exited as it was inspected; unavailable observation is refused.
            return ObservedState(process) == ProcessObservation.ConfirmedExited;
        }
    }

    /// <summary>The same, asked once more where it was not said. A JVM that ends as it is asked says nothing either, a moment before its end is heard of: that is no doubt about whose it was.</summary>
    private async Task<bool> ConfirmAsync(int pid, Task gone)
    {
        for (int tries = 1; ; tries++)
        {
            Task<bool> check = ConfirmAsync(pid);
            if (await Task.WhenAny(gone, check).ConfigureAwait(false) == gone) return false;
            if (await check.ConfigureAwait(false)) return true;
            if (tries == MostChecks) return false;
            await Task.WhenAny(gone, Task.Delay(ExitNews, released.Token)).ConfigureAwait(false);
            if (gone.IsCompleted || released.IsCancellationRequested) return false;
        }
    }

    /// <summary>Whether the process has the recording, which only the program's JVM has.</summary>
    private async Task<bool> ConfirmAsync(int pid)
    {
        using CancellationTokenSource limit = new(limits.Answer);
        Task<bool> has = jcmd.HasRecordingAsync(pid, RecordingName, limit.Token);
        Observe(has);
        try
        {
            return await has.WaitAsync(limits.Answer + limits.GivenUp).ConfigureAwait(false);
        }
        catch (Exception error) when (Expected(error))
        {
        }
        return false;
    }

    /// <summary>Waits for the end of a program attached to, as long as it is recorded.</summary>
    private async Task FollowAttachedAsync(Process process)
    {
        ProcessObservation endedAs;
        try
        {
            using CancellationTokenSource watch = CancellationTokenSource.CreateLinkedTokenSource(released.Token);
            Task<ProcessObservation> gone = WaitObservationAsync(process, watch.Token);
            await Task.WhenAny(gone, ended.Task).ConfigureAwait(false);
            if (ended.Task.IsCompleted || released.IsCancellationRequested)
            {
                await watch.CancelAsync().ConfigureAwait(false);
                await gone.ConfigureAwait(false);
                return;
            }
            endedAs = await gone.ConfigureAwait(false);
        }
        finally
        {
            VerifiedJvmTarget.LetGo(process);
        }
        if (endedAs == ProcessObservation.Unavailable)
        {
            Abandon($"Process {ProcessId} could not be observed to confirm exit.");
            return;
        }
        await TakeExitAsync(ran: true).ConfigureAwait(false);
    }

    /// <summary>The program ended by itself, at whatever moment: what was under way is given up, and the recording it wrote
    /// as it ended is kept. A program being stopped is the stop's to finish.</summary>
    /// <param name="ran">Whether the recording's JVM ran and has ended, so what it wrote is whole.</param>
    private async Task TakeExitAsync(bool ran)
    {
        exited.TrySetResult();
        Task under;
        CancellationTokenSource? giveUp;
        bool over;
        lock (gate)
        {
            over = JvmRecordingLifecycle.IsTerminal(state) || state == JvmRecordingState.StoppingProgram;
            if (!over)
            {
                state = JvmRecordingLifecycle.ProgramExited(state).State;
            }
            (under, giveUp) = (working, work);
        }
        if (over)
        {
            if (Ownership == JvmRecordingOwnership.Launched && State == JvmRecordingState.Stopped)
            {
                // Kept as its recording was stopped.
                DropLaunchFile();
            }
            Changed?.Invoke();
            return;
        }
        GiveUp(giveUp);
        await WithinAsync(under, limits.GivenUp).ConfigureAwait(false);
        string? last = null;
        try
        {
            if (ran && program?.Handoff is not null)
            {
                // Its build may start another JVM that writes to the same file, which is told only once the build has ended.
                await Task.WhenAny(program.Exited, ending.Task, Task.Delay(limits.Finalizing)).ConfigureAwait(false);
            }
            if (ran)
            {
                last = await Task.Run(Harvest).ConfigureAwait(false);
            }
        }
        finally
        {
            End(last);
            Changed?.Invoke();
        }
    }

    /// <summary>Stops the program and waits for both what was started and its JVM, ending the JVM itself where its build tool
    /// left it: only once it is known to be the program's.</summary>
    /// <exception cref="ProfilerFailure">It may still be running.</exception>
    private async Task EndProgramAsync()
    {
        program!.Stop();
        bool wrapper = await WithinAsync(Task.WhenAll(QuietlyAsync(program.Exited), looked.Task), limits.Stopping).ConfigureAwait(false);
        Process? process;
        lock (gate)
        {
            process = jvm;
        }
        if (process is null)
        {
            if (!wrapper)
            {
                throw new ProfilerFailure($"{Target} did not stop, and may still be running.");
            }
            return;
        }
        int id = ProcessId!.Value;
        Task<ProcessObservation> naturalExit = WaitObservationAsync(process, CancellationToken.None);
        if ((await WithinAsync(naturalExit, wrapper ? limits.Stopping : TimeSpan.Zero).ConfigureAwait(false)
                && await naturalExit.ConfigureAwait(false) == ProcessObservation.ConfirmedExited)
            || ObservedState(process) == ProcessObservation.ConfirmedExited)
        {
            exited.TrySetResult();
            return;
        }
        // The original process handle is retained, including after Stop Profiling removed its recording.
        if (program.Handoff is not null && VerifiedTarget is not { Ownership: JvmRecordingOwnership.Launched }
            && !await ConfirmAsync(id, naturalExit).ConfigureAwait(false))
        {
            if (ObservedState(process) == ProcessObservation.ConfirmedExited)
            {
                exited.TrySetResult();
                return;
            }
            throw new ProfilerFailure($"{Target} did not stop. Process {id} could not be confirmed to be it, so it was left running.");
        }
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
        }
        Task<ProcessObservation> killedExit = WaitObservationAsync(process, CancellationToken.None);
        bool confirmed = (await WithinAsync(killedExit, limits.Stopping).ConfigureAwait(false)
                && await killedExit.ConfigureAwait(false) == ProcessObservation.ConfirmedExited)
            || ObservedState(process) == ProcessObservation.ConfirmedExited;
        if (!confirmed)
        {
            throw new ProfilerFailure($"{Target} did not stop: process {id} may still be running.");
        }
        exited.TrySetResult();
    }

    private async Task<string> DumpAsync(int pid, CancellationToken cancel)
    {
        string file = Snapshots.NewRecording(stateRoot, JvmProfilingRecording.FileName(Target, id, Interlocked.Increment(ref files)));
        try
        {
            await jcmd.DumpRecordingAsync(pid, RecordingName, file, cancel).ConfigureAwait(false);
        }
        catch
        {
            Delete(file);
            throw;
        }
        return Keep(file);
    }

    private string Keep(string file)
    {
        Snapshots.RegisterRecording(stateRoot, file);
        Snapshots.Trim(stateRoot);
        return file;
    }

    /// <summary>The recording the program wrote as it ended, or null where it wrote none whole. Only asked for once its JVM has
    /// ended: until then it may be writing it.</summary>
    private string? Harvest()
    {
        // Of one let go of already, its JVM is not known to have ended.
        if (launchFile is null || ended.Task.IsCompleted || !File.Exists(launchFile))
        {
            return null;
        }
        if (program?.Handoff?.Seen() is { } seen && seen.Count != 1)
        {
            // None of them is sure to have written it alone, and one of them may be writing it now.
            Problem ??= seen.Count == 0 ? null : JvmPidHandoff.Several(seen);
            if (seen.Count > 0 && seen.All(IsConfirmedExited))
            {
                Delete(launchFile);
            }
            return null;
        }
        try
        {
            if (IsWhole(launchFile))
            {
                string file = launchFile;
                if (program?.Handoff is not null)
                {
                    // Out of the way of any JVM its build starts yet.
                    file = Snapshots.NewRecording(stateRoot, JvmProfilingRecording.FileName(Target, id, Interlocked.Increment(ref files)));
                    File.Move(launchFile, file);
                }
                return Keep(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ProfilerFailure)
        {
            return null;
        }
        // Cut off as its program was ended.
        Delete(launchFile);
        return null;

        static bool IsConfirmedExited(int pid)
        {
            (Process? running, ProcessObservation state) = FindProcess(pid);
            if (running is null)
            {
                return state == ProcessObservation.ConfirmedExited;
            }
            using (running)
            {
                return ObservedState(running) == ProcessObservation.ConfirmedExited;
            }
        }
    }

    /// <summary>Whether a recording ends where its last chunk does: each begins with its mark, its version and its length.</summary>
    internal static bool IsWhole(string file) => JfrChunks.Read(file, CancellationToken.None).Whole;

    private void DropLaunchFile()
    {
        if (launchFile is not null)
        {
            Delete(launchFile);
        }
    }

    /// <summary>Stops a recording that may or may not have begun. Nothing that comes of it is said: why the recording did not
    /// begin is.</summary>
    private async Task DropRecordingAsync(int pid)
    {
        using CancellationTokenSource limit = new(limits.Answer);
        Task stopped = Task.Run(() => jcmd.StopRecordingAsync(pid, RecordingName, limit.Token));
        Observe(stopped);
        await WithinAsync(stopped, limits.Answer + limits.GivenUp).ConfigureAwait(false);
    }

    /// <summary>What an action on a recording may fail with, which never keeps a program from being stopped.</summary>
    private static bool Expected(Exception error) =>
        error is ProfilerFailure or OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException;

    private enum ProcessObservation
    {
        Running,
        ConfirmedExited,
        Unavailable,
    }

    private static (Process? Process, ProcessObservation State) FindProcess(int pid)
    {
        try
        {
            Process process = Process.GetProcessById(pid);
            _ = process.SafeHandle;
            return (process, ProcessObservation.Running);
        }
        catch (ArgumentException)
        {
            // GetProcessById throws ArgumentException when no process with this PID exists.
            return (null, ProcessObservation.ConfirmedExited);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            // Access denied or transient failure: cannot confirm exit.
            return (null, ProcessObservation.Unavailable);
        }
    }

    /// <summary>Waits for a process to end, distinguishing confirmed exit from observation failure.</summary>
    private static async Task<ProcessObservation> WaitObservationAsync(Process process, CancellationToken cancel)
    {
        try
        {
            await process.WaitForExitAsync(cancel).ConfigureAwait(false);
            return ObservedState(process) == ProcessObservation.Unavailable
                ? ProcessObservation.Unavailable
                : ProcessObservation.ConfirmedExited;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or OperationCanceledException)
        {
            return ObservedState(process);
        }
    }

    /// <summary>Whether a process is running, confirmed exited, or unobservable.</summary>
    private static ProcessObservation ObservedState(Process process)
    {
        try
        {
            return process.HasExited ? ProcessObservation.ConfirmedExited : ProcessObservation.Running;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return ProcessObservation.Unavailable;
        }
    }

    /// <summary>A program's end, whatever it ended with.</summary>
    private static async Task QuietlyAsync(Task task) => await Task.WhenAny(task).ConfigureAwait(false);

    /// <summary>Whether a task is done, however it ended, before <paramref name="limit"/> is out.</summary>
    private static async Task<bool> WithinAsync(Task task, TimeSpan limit)
    {
        if (!task.IsCompleted)
        {
            using CancellationTokenSource early = new();
            await Task.WhenAny(task, Task.Delay(limit, early.Token)).ConfigureAwait(false);
            await early.CancelAsync().ConfigureAwait(false);
        }
        return task.IsCompleted;
    }

    /// <summary>Hears what became of a task that may no longer be waited for.</summary>
    private static void Observe(Task task) =>
        _ = task.ContinueWith(failed => _ = failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private static void GiveUp(CancellationTokenSource? work)
    {
        try
        {
            work?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It had just ended.
        }
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
