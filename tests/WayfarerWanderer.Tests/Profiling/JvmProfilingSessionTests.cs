using System.Diagnostics;
using Passenger.Core;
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
        Assert.True(File.Exists(await session.SnapshotAsync().WaitAsync(Limit, Cancel)));

        jvm.Kill();
        string? last = await session.Ended.WaitAsync(Limit, Cancel);
        Assert.Equal(JvmRecordingState.ProgramExited, session.State);
        Assert.Equal(ToldJcmd.Whole, File.ReadAllBytes(last!));
        Assert.Contains(Path.GetFileName(last!), Manifest(), StringComparison.Ordinal);
        Assert.Null(session.Problem);
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
    }

    [Fact]
    public async Task AJvmItsBuildToolLeftIsStillStoppedOnceItIsKnownToBeTheRecordings()
    {
        Process jvm = processes.Start();
        JvmProfilingSession session = Launch();
        Says(jvm.Id);
        await ReadyAsync(session);
        wrapper.SetResult();
        string? last = await session.StopProgramAsync().WaitAsync(Limit, Cancel);
        Assert.NotNull(last);
        Assert.Equal(1, stops);
        Assert.True(jvm.HasExited);
        Assert.Equal(JvmRecordingState.ProgramStopped, session.State);
        Assert.Contains("JFR.check name=" + recording.Name, jcmd.Asked);
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
        Assert.False(session.IsWatching);
    }

    [Fact]
    public async Task AProcessThatHasNotTheRecordingIsNeverEnded()
    {
        jcmd.Answer = (_, _) => Task.FromResult<string?>("Could not find it.");
        Process other = processes.Start();
        JvmProfilingSession session = Launch();
        Says(other.Id);
        await ReadyAsync(session);
        wrapper.SetResult();
        ProfilerFailure unsure = await Assert.ThrowsAsync<ProfilerFailure>(() => session.StopProgramAsync().WaitAsync(Limit, Cancel));
        Assert.Contains("could not be confirmed", unsure.Message, StringComparison.Ordinal);
        Assert.Null(await session.EndAsync().WaitAsync(Limit, Cancel));
        Assert.Contains("could not be confirmed", session.Problem, StringComparison.Ordinal);
        Assert.True(JvmRecordingLifecycle.IsTerminal(session.State));
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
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
        Assert.Null(await session.Ended.WaitAsync(Limit, Cancel));
        Assert.False(one.HasExited);
        Assert.False(two.HasExited);
        // Either may be writing it still.
        Assert.True(File.Exists(recording.Path));
        Assert.Empty(jcmd.Asked);
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
    }

    [Fact]
    public async Task ASecondJvmStartedAfterTheFirstEndedLeavesNoRecordingOfEither()
    {
        Process one = processes.Start();
        JvmProfilingSession session = Launch(Short with { Finalizing = Limit });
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
        Assert.Null(await session.Ended.WaitAsync(Limit, Cancel));
        Assert.Contains("2 JVMs", session.Problem, StringComparison.Ordinal);
        Assert.False(File.Exists(recording.Path));
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
    }

    [Fact]
    public async Task ABuildThatStartsNoJvmSaysSo()
    {
        JvmProfilingSession session = Launch();
        wrapper.SetResult();
        Assert.Null(await session.Ended.WaitAsync(Limit, Cancel));
        Assert.Equal("No JVM.", session.Problem);
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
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
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), time.Elapsed.ToString());
        Assert.True(JvmRecordingLifecycle.IsTerminal(session.State));
        Assert.True(session.Ended.IsCompletedSuccessfully);
        never.SetResult(null);
        await Task.WhenAny(snapshot).WaitAsync(Limit, Cancel);
    }

    [Fact]
    public async Task AProgramThatDoesNotEndIsSaid()
    {
        // Never seen: its build tool hangs before it starts one.
        JvmProfilingSession session = Launch();
        Assert.Null(await session.EndAsync().WaitAsync(Limit, Cancel));
        Assert.Contains("may still be running", session.Problem, StringComparison.Ordinal);
        Assert.Equal(1, stops);
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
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
            JvmProfilingSession.AttachAsync(jcmd.Client, jvm.Id, "App", JvmProfilingPreset.Default, root, Short, person.Token).WaitAsync(Limit, Cancel));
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
        JvmProfilingSession session = await JvmProfilingSession.AttachAsync(jcmd.Client, jvm.Id, "App", JvmProfilingPreset.Default, root, Short, Cancel);
        Assert.True(session.IsWatching);
        await session.StopProfilingAsync().WaitAsync(Limit, Cancel);
        await Wait.UntilAsync(() => !session.IsWatching);
        Assert.False(jvm.HasExited);
        Assert.Equal(JvmRecordingState.Stopped, session.State);
        await session.DisposeAsync().AsTask().WaitAsync(Limit, Cancel);
    }

    [Fact]
    public async Task AProgramsOutputHeldOpenByAnotherDoesNotKeepItFromBeingLetGoOf()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "setsid is Linux's");
        // Out of the program's group, so not ended with it, and writing to its output.
        IJvmProgram program = await new PipedProgramHost(_ => { }) { EndLimit = TimeSpan.FromMilliseconds(300) }
            .StartAsync(ChildProcesses.Command("/bin/sh", ["-c", "setsid sleep 4 & sleep 0.2"]), Cancel);
        await program.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3), Cancel);
    }

    [Fact]
    public async Task StoppingProfilingDoesNotOrphanABuildLaunchedJvm()
    {
        Process jvm = processes.Start();
        await using JvmProfilingSession session = Launch();
        Says(jvm.Id);
        await ReadyAsync(session);

        // User stops profiling while the daemon-launched JVM keeps running.
        await session.StopProfilingAsync().WaitAsync(Limit, Cancel);
        Assert.Equal(JvmRecordingState.Stopped, session.State);
        Assert.False(session.HasProgramExited);
        Assert.False(jvm.HasExited);

        // Wrapper disappears, then user clicks Stop / Rerun -> StopLaunchedProgramAsync must terminate the surviving JVM.
        wrapper.TrySetResult();
        await session.StopLaunchedProgramAsync().WaitAsync(Limit, Cancel);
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
            JvmProfiledProgram.ThroughBuild(wrapper.Task, () => stops++, handoff) with { NoJvm = "No JVM." }, limits ?? Short);
    }

    /// <summary>A JVM says which process it is.</summary>
    private void Says(int pid)
    {
        string file = handoff.JvmArguments[1];
        File.WriteAllText(file[(file.IndexOf('"') + 1)..file.LastIndexOf('"')].Replace("%p", pid.ToString(), StringComparison.Ordinal), "");
    }

    private string Manifest() => File.ReadAllText(Path.Combine(Path.GetDirectoryName(recording.Path)!, Snapshots.ManifestName));

    private static Task ReadyAsync(JvmProfilingSession session) => Wait.UntilAsync(() => session.IsReady);
}
