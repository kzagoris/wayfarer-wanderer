using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>Whose end a recording's is, which process may be ended for it, and how long any of it may take: with a jcmd told
/// what to answer, and processes that stand for JVMs.</summary>
public sealed class JvmProfilingSessionTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static readonly JvmProfilingLimits Short = new()
    {
        Settling = TimeSpan.FromMilliseconds(20),
        GivenUp = TimeSpan.FromMilliseconds(200),
        Answer = TimeSpan.FromMilliseconds(300),
        Finalizing = TimeSpan.FromMilliseconds(500),
        Stopping = TimeSpan.FromMilliseconds(400),
        Ending = TimeSpan.FromSeconds(20),
    };

    /// <summary>For what does answer: only a program that ignores its stop is waited out, and a busy machine takes nothing for hung.</summary>
    private static readonly JvmProfilingLimits Patient = Short with { GivenUp = Limit, Answer = Limit, Finalizing = Limit, Stopping = TimeSpan.FromSeconds(1), Ending = TimeSpan.FromMinutes(2) };

    private readonly string root = TestFolders.Create("wayfarer-profile-session-");
    private readonly StandIns processes = new();
    private readonly ToldJcmd jcmd = new();
    private readonly TaskCompletionSource wrapper = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private JvmProfilingRecording recording = null!;
    private JvmPidHandoff handoff = null!;
    private int stops;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        processes.Dispose();
        TestFolders.Delete(root);
    }

    [Fact]
    public async Task SamplingWaitsForTheVerifiedHandoffAndCanBeCancelledIndependently()
    {
        Process jvm = processes.Start();
        await using JvmProfilingSession session = Launch();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        ProfilingCoordinator.Launch launch = new(new TaskCompletionSource<ProcessResult>().Task, Task.FromResult(session));
        Task<JvmProfilingSession> ready = launch.ReadyAsync(stop.Token);
        Assert.False(ready.IsCompleted);
        Says(jvm.Id);
        Assert.Same(session, await Wait.ForTaskAsync(ready, Limit));
        Assert.Equal(jvm.Id, session.VerifiedTarget?.ProcessId);
        Task<bool> sampling = ProfilingCoordinator.SampleAsync(session, Limit, () => { }, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sampling);
        Assert.Equal(JvmRecordingState.Recording, session.State);
        wrapper.SetResult();
    }

    [Fact]
    public async Task AStalledBuildHasADeadlineBeforeAnySessionIsPublished()
    {
        ProfilingCoordinator.Launch launch = new(new TaskCompletionSource<ProcessResult>().Task, new TaskCompletionSource<JvmProfilingSession>().Task);
        ProfilerFailure failure = await Assert.ThrowsAsync<ProfilerFailure>(() => launch.ReadyAsync(Cancel, TimeSpan.Zero));
        Assert.Contains("Timed out", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadersOfOneFinalRecordingShareWorkUntilTheLastReaderLeaves()
    {
        Process jvm = processes.Start();
        await using JvmProfilingSession session = await JvmProfilingSession.AttachAsync(jcmd.Client, jvm.Id, "App", JvmProfilingPreset.Default, root, Cancel);
        ProfileAnalysisService analysis = new();
        TaskCompletionSource<JvmProfileSnapshot> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        Task<JvmProfileSnapshot> Read(string path, CancellationToken token)
        {
            Interlocked.Increment(ref reads);
            return pending.Task.WaitAsync(token);
        }
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        Task<JvmProfileSnapshot> view = analysis.ReadAsync(session, "final.jfr", Read, stop.Token);
        Task<JvmProfileSnapshot> agent = analysis.ReadAsync(session, "final.jfr", Read, Cancel);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => view);
        JvmProfileSnapshot snapshot = JvmProfileSnapshot.From(new ProfileRecording("final.jfr", false, 0, 0, 0, 0, 0, 0, [], [], [], [], [], [], [], [], []), Cancel);
        pending.SetResult(snapshot);
        Assert.Same(snapshot, await Wait.ForTaskAsync(agent, Limit));
        Assert.Same(snapshot, await analysis.ReadAsync(session, "final.jfr", Read, Cancel));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task LastReaderCancellationStopsAnalysisAndAllowsARetry()
    {
        Process jvm = processes.Start();
        await using JvmProfilingSession session = await JvmProfilingSession.AttachAsync(jcmd.Client, jvm.Id, "App", JvmProfilingPreset.Default, root, Cancel);
        ProfileAnalysisService analysis = new();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<JvmProfileSnapshot> waiting = analysis.ReadAsync(session, "final.jfr", (_, token) =>
        {
            started.SetResult(token);
            return new TaskCompletionSource<JvmProfileSnapshot>().Task.WaitAsync(token);
        }, stop.Token);
        CancellationToken worker = await Wait.ForTaskAsync(started.Task, Limit);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Wait.ForTaskAsync(waiting, Limit));
        Assert.True(worker.IsCancellationRequested);
        await Assert.ThrowsAsync<ProfilerFileMisread>(() =>
            analysis.ReadAsync(session, "final.jfr", (_, _) => throw new ProfilerFileMisread("Retried"), Cancel));
    }

    [Fact]
    public async Task ABuildToolsEndIsNotItsJvmsWhoseRecordingIsTakenOnlyOnceItHasEnded()
    {
        Process jvm = processes.Start();
        JvmProfilingSession session = Launch();
        Says(jvm.Id);
        await ReadyAsync(session);
        File.WriteAllBytes(recording.Path, ToldJcmd.Whole);

        wrapper.SetResult();
        await Wait.ForAsync(TimeSpan.FromMilliseconds(1500), "the wrapper's end to be taken for the program's, were it to be");
        Assert.Equal(JvmRecordingState.Recording, session.State);
        Assert.False(session.Ended.IsCompleted);
        Assert.True(session.IsProgramRunning);
        Assert.True(File.Exists(recording.Path));
        Assert.DoesNotContain(Path.GetFileName(recording.Path), Manifest(), StringComparison.Ordinal);
        // It is recorded on.
        Assert.True(File.Exists(await Wait.ForTaskAsync(session.SnapshotAsync(), Limit)));

        jvm.Kill();
        string? last = await Wait.ForTaskAsync(session.Ended, Limit);
        Assert.Equal(JvmRecordingState.ProgramExited, session.State);
        Assert.Equal(ToldJcmd.Whole, File.ReadAllBytes(last!));
        Assert.Contains(Path.GetFileName(last!), Manifest(), StringComparison.Ordinal);
        Assert.Null(session.Problem);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    [Fact]
    public async Task AJvmItsBuildToolLeftIsStillStoppedOnceItIsKnownToBeTheRecordings()
    {
        Process jvm = processes.Start();
        JvmProfilingSession session = Launch();
        Says(jvm.Id);
        await ReadyAsync(session);
        wrapper.SetResult();
        string? last = await Wait.ForTaskAsync(session.StopProgramAsync(), Limit);
        Assert.NotNull(last);
        Assert.Equal(1, stops);
        Assert.True(jvm.HasExited);
        Assert.Equal(JvmRecordingState.ProgramStopped, session.State);
        Assert.Contains("JFR.check name=" + recording.Name, jcmd.Asked);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
        Assert.False(session.IsWatching);
    }

    /// <summary>A short program ends as it is asked whose it is: jcmd fails a moment before its end is heard of, and its recording is kept with nothing said against it.</summary>
    [Fact]
    public async Task AJvmThatEndsAsItIsAskedWhoseItIsIsInNoDoubt()
    {
        Process jvm = processes.Start();
        jcmd.Answer = (_, _) =>
        {
            jvm.Kill();
            return Task.FromResult<string?>("No such process.");
        };
        JvmProfilingSession session = Launch();
        File.WriteAllBytes(recording.Path, ToldJcmd.Whole);
        Says(jvm.Id);
        await Wait.UntilAsync(() => jcmd.Asked.Count > 0, "the JVM to be asked");
        wrapper.SetResult();
        Assert.NotNull(await Wait.ForTaskAsync(session.Ended, Limit));
        Assert.Null(session.Problem);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    /// <summary>A JVM that has only just begun may refuse to write its recording, and one that is killed writes none as it ends: it is asked again, and why there is none is said.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AProgramStoppedAsItBeganIsAskedAgainForItsRecording(int refusals)
    {
        Process jvm = processes.Start();
        JvmProfilingSession session = Launch();
        Says(jvm.Id);
        await ReadyAsync(session);
        int asked = 0;
        jcmd.Answer = (command, _) => Task.FromResult(command == "JFR.dump" && ++asked <= refusals ? "Dump failed. No data found in the specified interval." : null);
        wrapper.SetResult();
        string? last = await Wait.ForTaskAsync(session.StopProgramAsync(), Limit);
        Assert.Equal((2, refusals == 1), (asked, last is not null));
        Assert.Equal(refusals == 1, session.Problem is null);
        Assert.True(jvm.HasExited);
        Assert.Equal(JvmRecordingState.ProgramStopped, session.State);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    [Fact]
    public async Task AProcessThatHasNotTheRecordingIsNeverEnded()
    {
        jcmd.Answer = (_, _) => Task.FromResult<string?>("Could not find it.");
        Process other = processes.Start();
        JvmProfilingSession session = Launch();
        Says(other.Id);
        await Wait.UntilAsync(() => session.IsReady || session.Problem is not null, "ownership check");
        Assert.False(session.IsReady);
        Assert.NotNull(session.WhyNot(JvmRecordingAction.GetSnapshot));
        Assert.DoesNotContain(jcmd.Asked, command => command.StartsWith("JFR.dump", StringComparison.Ordinal));
        wrapper.SetResult();
        ProfilerFailure unsure = await Assert.ThrowsAsync<ProfilerFailure>(() => Wait.ForTaskAsync(session.StopProgramAsync(), Limit));
        Assert.Contains("could not be confirmed", unsure.Message, StringComparison.Ordinal);
        Assert.Null(await Wait.ForTaskAsync(session.EndAsync(), Limit));
        Assert.Contains("could not be confirmed", session.Problem, StringComparison.Ordinal);
        Assert.True(JvmRecordingLifecycle.IsTerminal(session.State));
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
        Assert.False(other.HasExited);
    }

    [Fact]
    public async Task TwoJvmsOfOneLaunchAreNeitherRecordedNorEnded()
    {
        Process one = processes.Start(), two = processes.Start();
        JvmProfilingSession session = Launch(beforehand: () =>
        {
            Says(one.Id);
            Says(two.Id);
        });
        File.WriteAllBytes(recording.Path, ToldJcmd.Whole);
        await Wait.UntilAsync(() => session.Problem is not null);
        Assert.Contains("2 JVMs", session.Problem, StringComparison.Ordinal);
        Assert.False(session.IsReady);
        wrapper.SetResult();
        Assert.Null(await Wait.ForTaskAsync(session.Ended, Limit));
        Assert.False(one.HasExited);
        Assert.False(two.HasExited);
        // Either may be writing it still.
        Assert.True(File.Exists(recording.Path));
        Assert.Empty(jcmd.Asked);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    [Fact]
    public async Task ASecondJvmStartedAfterTheFirstEndedLeavesNoRecordingOfEither()
    {
        Process one = processes.Start();
        JvmProfilingSession session = Launch();
        Says(one.Id);
        await ReadyAsync(session);
        File.WriteAllBytes(recording.Path, ToldJcmd.Whole);
        one.Kill();
        await Wait.UntilAsync(() => session.State == JvmRecordingState.ProgramExited);
        Process two = processes.Start();
        Says(two.Id);
        two.Kill();
        two.WaitForExit();
        Assert.False(session.Ended.IsCompleted);
        wrapper.SetResult();
        Assert.Null(await Wait.ForTaskAsync(session.Ended, Limit));
        Assert.Contains("2 JVMs", session.Problem, StringComparison.Ordinal);
        Assert.False(File.Exists(recording.Path));
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    [Fact]
    public async Task ABuildThatStartsNoJvmSaysSo()
    {
        JvmProfilingSession session = Launch();
        wrapper.SetResult();
        Assert.Null(await Wait.ForTaskAsync(session.Ended, Limit));
        Assert.Equal("No JVM.", session.Problem);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    [Fact]
    public async Task NothingThatHangsKeepsARecordingFromBeingLetGoOf()
    {
        // A jcmd that goes on past its cancellation, and a build tool that does not stop.
        TaskCompletionSource<string?> never = new();
        Process jvm = processes.Start();
        JvmProfilingSession session = Launch(Short with { Ending = TimeSpan.FromSeconds(2) });
        Says(jvm.Id);
        await ReadyAsync(session);
        jcmd.Answer = (_, _) => never.Task;
        Task<string> snapshot = session.SnapshotAsync();
        Stopwatch time = Stopwatch.StartNew();
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), time.Elapsed.ToString());
        Assert.True(JvmRecordingLifecycle.IsTerminal(session.State));
        Assert.True(session.Ended.IsCompletedSuccessfully);
        never.SetResult(null);
        await Wait.ForTaskAsync(Task.WhenAny(snapshot), Limit);
    }

    [Fact]
    public async Task AProgramThatDoesNotEndIsSaid()
    {
        // Never seen: its build tool hangs before it starts one.
        JvmProfilingSession session = Launch(Short);
        Assert.Null(await Wait.ForTaskAsync(session.EndAsync(), Limit));
        Assert.Contains("may still be running", session.Problem, StringComparison.Ordinal);
        Assert.Equal(1, stops);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    [Theory]
    [InlineData("hangs")]
    [InlineData("breaks")]
    [InlineData("refuses")]
    [InlineData("cancelled")]
    public async Task ARecordingThatMayHaveBegunIsStoppedAndWhyItDidNotIsSaid(string how)
    {
        Process jvm = processes.Start();
        using CancellationTokenSource person = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        if (how == "hangs") jcmd.Limit = TimeSpan.FromMilliseconds(400);
        jcmd.Answer = async (command, cancel) =>
        {
            if (command != "JFR.start")
            {
                // What the cleanup fails with is not what is said.
                throw new IOException("the cleanup's own");
            }
            switch (how)
            {
                case "breaks":
                    throw new IOException("the pipe broke");
                case "refuses":
                    return "Flight Recorder can not be enabled.";
                case "cancelled":
                    await person.CancelAsync();
                    break;
            }
            await new TaskCompletionSource().Task.WaitAsync(cancel);
            return null;
        };
        Exception failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            Wait.ForTaskAsync(JvmProfilingSession.AttachAsync(jcmd.Client, jvm.Id, "App", JvmProfilingPreset.Default, root, Short, person.Token), Limit));
        if (how == "cancelled")
        {
            Assert.IsAssignableFrom<OperationCanceledException>(failure);
        }
        else
        {
            string why = how switch { "hangs" => "did not answer jcmd in time", "breaks" => "the pipe broke", _ => "no Flight Recorder" };
            Assert.Contains(why, Assert.IsType<ProfilerFailure>(failure).Message, StringComparison.Ordinal);
        }
        Assert.Equal(2, jcmd.Asked.Count);
        Assert.Equal(jcmd.Asked[0].Replace("JFR.start", "JFR.stop", StringComparison.Ordinal), jcmd.Asked[1]);
        Assert.False(jvm.HasExited);
    }

    [Fact]
    public async Task AProgramAttachedToIsWatchedNoLongerThanItIsRecorded()
    {
        Process jvm = processes.Start();
        JvmProfilingSession session = await JvmProfilingSession.AttachAsync(jcmd.Client, jvm.Id, "App", JvmProfilingPreset.Default, root, Patient, Cancel);
        Assert.True(session.IsWatching);
        await Wait.ForTaskAsync(session.StopProfilingAsync(), Limit);
        await Wait.UntilAsync(() => !session.IsWatching);
        Assert.False(jvm.HasExited);
        Assert.Equal(JvmRecordingState.Stopped, session.State);
        await Wait.ForTaskAsync(session.DisposeAsync().AsTask(), Limit);
    }

    [Fact]
    public async Task AProgramsOutputHeldOpenByAnotherDoesNotKeepItFromBeingLetGoOf()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "setsid is Linux's");
        // Out of the program's group, so not ended with it, and writing to its output.
        IJvmProgram program = await new PipedProgramHost(_ => { }) { EndLimit = TimeSpan.FromMilliseconds(300) }
            .StartAsync(ChildProcesses.Command("/bin/sh", ["-c", "setsid sleep 4 & sleep 0.2"]), Cancel);
        await Wait.ForTaskAsync(program.DisposeAsync().AsTask(), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task StoppingProfilingDoesNotOrphanABuildLaunchedJvm()
    {
        Process jvm = processes.Start();
        await using JvmProfilingSession session = Launch();
        Says(jvm.Id);
        await ReadyAsync(session);

        // User stops profiling while the daemon-launched JVM keeps running.
        await Wait.ForTaskAsync(session.StopProfilingAsync(), Limit);
        Assert.Equal(JvmRecordingState.Stopped, session.State);
        Assert.False(session.HasProgramExited);
        Assert.False(jvm.HasExited);

        // Wrapper disappears, then user clicks Stop / Rerun -> StopLaunchedProgramAsync must terminate the surviving JVM.
        wrapper.TrySetResult();
        await Wait.ForTaskAsync(session.StopLaunchedProgramAsync(), Limit);
        await Wait.UntilAsync(() => jvm.HasExited);
        Assert.True(session.HasProgramExited);
    }

    /// <summary>A launch through a build tool that only the test ends.</summary>
    private JvmProfilingSession Launch(JvmProfilingLimits? limits = null, Action? beforehand = null)
    {
        recording = JvmProfilingRecording.New(root, "App", JvmProfilingPreset.Default);
        handoff = JvmPidHandoff.New(recording);
        beforehand?.Invoke();
        return JvmProfilingSession.Launched(jcmd.Client, recording,
            JvmProfiledProgram.ThroughBuild(wrapper.Task, () => stops++, handoff) with { NoJvm = "No JVM." }, limits ?? Patient);
    }

    /// <summary>A JVM says which process it is.</summary>
    private void Says(int pid)
    {
        string file = handoff.JvmArguments[1];
        File.WriteAllText(file[(file.IndexOf("file=", StringComparison.Ordinal) + "file=".Length)..].Trim('"').Replace("%p", pid.ToString(), StringComparison.Ordinal), "");
    }

    private string Manifest() => File.ReadAllText(Path.Combine(Path.GetDirectoryName(recording.Path)!, Snapshots.ManifestName));

    private static Task ReadyAsync(JvmProfilingSession session) => Wait.UntilAsync(() => session.IsReady);
}
