using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>One recording at a time, however it is started and whichever comes first, beside whatever Run does; and a folder
/// let go of by every one that fails or hangs. The build and jcmd answer when the test says.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ProfilerReservationTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly string root = TestFolders.Create("wayfarer-profile-one-");
    private readonly StandIns processes = new();
    private readonly ToldJcmd jcmd = new();
    private readonly HeldBuild builds = new();
    private readonly BuildToolWindow buildWindow = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string State => Path.Combine(root, "state");

    private static JvmLaunchConfiguration App => new() { Module = "app", MainClass = "example.App" };

    private static TestSelector Test => new(JvmBuildSystem.Maven, "app", "example.AppTest");

    public ProfilerReservationTests()
    {
        File.WriteAllText(Path.Combine(root, OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw"), "");
        WorkspaceTrust.Trust(root);
    }

    public void Dispose()
    {
        processes.Dispose();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }

    [AvaloniaFact]
    public async Task AnAttachUnderWayKeepsEveryOtherRecordingFromStarting()
    {
        await using ProjectSession session = await OpenAsync();
        TaskCompletionSource<string?> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        jcmd.Answer = (command, _) => command == "JFR.start" ? answer.Task : Task.FromResult<string?>(null);
        LocalJvmProcess jvm = new(processes.Start().Id, "example.Served", "");
        // Beside a command of the workspace's, as a program that Run started is.
        CancellationTokenSource running = session.BeginOperationForAgent(Cancel);
        Task<JvmProfilingSession> attaching = session.AttachProfilerAsync(jvm, cancellationToken: Cancel);
        Assert.True(session.IsProfilerStarting);
        Assert.Throws<ProfilerFailure>(() => { _ = session.ProfileAsync(App, cancellationToken: Cancel); });
        Assert.Throws<ProfilerFailure>(() => { _ = session.ProfileTestsAsync(Test, cancellationToken: Cancel); });
        await Assert.ThrowsAsync<ProfilerFailure>(() => session.AttachProfilerAsync(jvm, cancellationToken: Cancel));
        Assert.Null(session.Profiling);

        answer.SetResult(null);
        JvmProfilingSession attached = await Wait.ForTaskAsync(attaching, Limit);
        Assert.Same(attached, session.Profiling);
        Assert.False(session.IsProfilerStarting);
        Assert.True(session.IsRunning);
        ProfilerFailure busy = Assert.Throws<ProfilerFailure>(() => { _ = session.ProfileAsync(App, cancellationToken: Cancel); });
        Assert.Contains("being profiled", busy.Message, StringComparison.Ordinal);
        Assert.Same(attached, session.Profiling);
        Assert.Equal(0, builds.Asked);
        session.EndOperationForAgent(running);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProgramOrATestOnItsWayKeepsAnAttachOutAndLetsItInOnceItFails(bool tests)
    {
        await using ProjectSession session = await OpenAsync();
        LocalJvmProcess jvm = new(processes.Start().Id, "example.Served", "");
        Task profiling = tests ? session.ProfileTestsAsync(Test, cancellationToken: Cancel) : session.ProfileAsync(App, cancellationToken: Cancel);
        // At once, before anything is compiled or even looked for.
        await Assert.ThrowsAsync<ProfilerFailure>(() => session.AttachProfilerAsync(jvm, cancellationToken: Cancel));
        await Wait.UntilAsync(() => builds.Asked == 1);
        await Assert.ThrowsAsync<ProfilerFailure>(() => session.AttachProfilerAsync(jvm, cancellationToken: Cancel));
        Assert.Empty(jcmd.Asked);

        builds.Fail();
        await Wait.ForTaskAsync(Task.WhenAny(profiling), Limit);
        Assert.True(profiling.IsCompleted);
        Assert.False(session.IsRunning);
        Assert.False(session.IsProfilerStarting);
        await NoHandoffAsync();
        JvmProfilingSession attached = await session.AttachProfilerAsync(jvm, cancellationToken: Cancel);
        Assert.Same(attached, session.Profiling);
    }

    [AvaloniaFact]
    public async Task AFailedAttachGivesItsPlaceUp()
    {
        await using ProjectSession session = await OpenAsync();
        LocalJvmProcess jvm = new(processes.Start().Id, "example.Served", "");
        jcmd.Answer = (_, _) => Task.FromResult<string?>("Flight Recorder can not be enabled.");
        await Assert.ThrowsAsync<ProfilerFailure>(() => session.AttachProfilerAsync(jvm, cancellationToken: Cancel));
        Assert.False(session.IsProfilerStarting);
        jcmd.Answer = null;
        Assert.NotNull(await session.AttachProfilerAsync(jvm, cancellationToken: Cancel));
    }

    [AvaloniaFact]
    public async Task ARecordingAnotherFollowedIsLetGoOfAndTellsNothingMore()
    {
        await using ProjectSession session = await OpenAsync();
        List<JvmProfilingSession> told = [];
        session.ProfilingEnded += (recorded, _) => told.Add(recorded);
        LocalJvmProcess jvm = new(processes.Start().Id, "example.Served", "");
        JvmProfilingSession first = await session.AttachProfilerAsync(jvm, cancellationToken: Cancel);
        // Its end is heard of only after the next has begun: the window's thread is busy till then.
        await first.StopProfilingAsync().ConfigureAwait(true);
        JvmProfilingSession second = await session.AttachProfilerAsync(jvm, cancellationToken: Cancel);
        Assert.Same(second, session.Profiling);
        await Wait.ForTaskAsync(first.DisposeAsync().AsTask(), Limit);
        int before = told.Count;
        int changes = 0;
        session.ProfilingChanged += () => changes++;
        await first.DisposeAsync();
        await second.StopProfilingAsync();
        await Wait.UntilAsync(() => told.Contains(second));
        Assert.Equal(before + 1, told.Count);
        Assert.True(changes > 0);
    }

    [AvaloniaFact]
    public async Task StopWaitsNoLongerThanItsLimitForABuildThatDoesNotGo()
    {
        await using ProjectSession session = await OpenAsync();
        session.ProfileStopLimit = TimeSpan.FromMilliseconds(300);
        builds.IgnoresCancel = true;
        Task<ProcessResult> profiling = session.ProfileAsync(App, cancellationToken: Cancel);
        await Wait.UntilAsync(() => builds.Asked == 1);
        await Wait.ForTaskAsync(session.CancelAsync(), TimeSpan.FromSeconds(10));
        // Slots must be released immediately after Stop's timeout without waiting for the stuck build to finish.
        await Wait.UntilAsync(() => !session.IsRunning && !session.IsProfilerStarting);
        await Wait.UntilAsync(() => buildWindow.Output.Any(line => line.Contains("did not stop in time", StringComparison.Ordinal)));
        // Completing the stuck build later must not re-occupy or break a subsequent operation.
        builds.Fail();
        await Wait.ForTaskAsync(Task.WhenAny(profiling), Limit);
        Assert.False(session.IsRunning);
        Assert.False(session.IsProfilerStarting);
    }

    [AvaloniaFact]
    public async Task ATestWhoseRecordingCannotBeMadeLeavesTheWorkspaceFree()
    {
        await using ProjectSession session = await OpenAsync();
        // Where the handoff's folders go there is a file.
        Directory.CreateDirectory(Path.Combine(State, "profiler"));
        File.WriteAllText(Path.Combine(State, "profiler", "pids"), "");
        await Assert.ThrowsAnyAsync<Exception>(() => session.ProfileTestsAsync(Test, cancellationToken: Cancel));
        Assert.False(session.IsRunning);
        Assert.False(session.IsTestRunActive);
        Assert.False(session.IsProfilerStarting);
        Assert.Equal(0, builds.Asked);
    }

    private async Task NoHandoffAsync()
    {
        string pids = Path.Combine(State, "profiler", "pids");
        await Wait.UntilAsync(() => !Directory.Exists(pids) || Directory.GetDirectories(pids).Length == 0);
    }

    private async Task<ProjectSession> OpenAsync()
    {
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        ProjectSession session = new(root, () => buildWindow, () => tests, () => debug, null, () => new Model(), new JvmBuild(builds))
        {
            ProfilerState = State,
            ProfilerTool = (_, _) => jcmd.Client,
        };
        await session.ImportAsync(Cancel);
        return session;
    }

    private sealed class Model : IWorkspaceImporter
    {
        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            JvmToolchain toolchain = new(null, 21, null);
            JvmModule app = new("app", "app", Path.Combine(workspaceRoot, "app"), [], new JvmClasspath([], [], []), toolchain, toolchain, toolchain,
                [], [new JvmMainClass("example.App", "")]) { Key = TestKeys.Module("app") };
            return Task.FromResult(new WorkspaceCandidate(new(generation, workspaceRoot, JvmBuildSystem.Maven, "pom.xml", toolchain, [app])));
        }
    }

    /// <summary>A build that ends, failed, when it is told to.</summary>
    private sealed class HeldBuild : IChildProcessRunner
    {
        private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int asked;

        public int Asked => Volatile.Read(ref asked);

        public bool IgnoresCancel { get; set; }

        public void Fail() => ended.TrySetResult();

        public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref asked);
            await (IgnoresCancel ? ended.Task : ended.Task.WaitAsync(cancellationToken));
            return new ProcessResult(1, [], TimeSpan.Zero);
        }
    }
}
