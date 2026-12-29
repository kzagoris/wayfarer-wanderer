using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;
using WayfarerWanderer.Tests.Profiling;

namespace WayfarerWanderer.Tests;

/// <summary>Debugging and profiling of builds that each have a module core with an example.Main and an example.MainTest: whose they are, and that nothing of them
/// starts once their build is not there. No program starts here: the adapter answers nothing, and the JDK is none. With real ones it is in <see cref="LinkedRunTests"/>.</summary>
public sealed partial class LinkedWorkTests
{
    private readonly SessionTargetTests.NoAdapter adapter = new();
    private readonly List<(string? Root, JvmModuleKey? Module)> tools = [];

    public enum Work
    {
        Debug,
        DebugTest,
        Profile,
        ProfileTest,
    }

    private static JvmLaunchConfiguration MainOf(JvmOwnerKey? owner) => new() { Name = "Main", Module = "core", MainClass = "example.Main", Owner = owner };

    /// <summary>Asks for work of a build and tells what it said of its end: in the debugger, the build's window, or as an exception.</summary>
    private async Task<string> SaidOfAsync(Work work, JvmOwnerKey? owner, bool maven)
    {
        TestSelector tests = TestSelector.ForMethod(maven ? JvmBuildSystem.Maven : JvmBuildSystem.Gradle, "core", "example.MainTest", "says") with { Owner = owner };
        Task asked = work switch
        {
            Work.Debug => Session.DebugAsync(MainOf(owner), new Dictionary<string, int[]>()),
            Work.DebugTest => Session.DebugTestAsync(tests, Cancel),
            Work.Profile => Session.ProfileAsync(MainOf(owner), cancellationToken: Cancel),
            _ => Session.ProfileTestsAsync(tests, cancellationToken: Cancel),
        };
        string thrown = "";
        try { await asked.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel); }
        catch (Exception error) when (error is not TimeoutException) { thrown = error.Message; }
        Assert.False(Session.IsRunning);
        Assert.False(Session.IsDebugging);
        Assert.False(Session.IsProfilerStarting);
        Assert.Equal(0, adapter.Open);
        return string.Join('\n', [.. buildWindow.Output, work == Work.Debug ? Session.LastDebugError ?? "" : "", thrown]);
    }

    [AvaloniaTheory]
    [InlineData(".")]
    [InlineData("desktop")]
    [InlineData("server")]
    public async Task EachBuildIsDebuggedAndProfiledByItsOwnWrapperAndModel(string folder)
    {
        await OpenAsync(true, "desktop", "server");
        JvmOwnerKey owner = Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(folder))).Owner!;
        bool maven = folder == "server";
        string wrapper = maven ? "mvnw" : "gradlew";
        if (OperatingSystem.IsWindows()) wrapper += maven ? ".cmd" : ".bat";
        string called = folder == "." ? Path.GetFileName(root) : folder;

        string said = await SaidOfAsync(Work.Debug, owner, maven);
        Assert.True(adapter.Of is { } adapted && PathNames.Same(adapted.Root, In(folder)), said);
        Assert.True(RunsOf(Assert.Single(runs.Starts), In(folder), wrapper));
        runs.Starts.Clear();

        await SaidOfAsync(Work.DebugTest, owner, maven);
        Assert.True(RunsOf(Assert.Single(runs.Starts), In(folder), wrapper));
        Assert.True(SelectionOwners.Same(owner, Session.LastTestSelector!.Owner));
        runs.Starts.Clear();
        Assert.Empty(tools);

        await SaidOfAsync(Work.Profile, owner, maven);
        // Gradle runs the program itself, in a process that is not counted here.
        if (maven) Assert.True(RunsOf(runs.Starts[0], In(folder), wrapper));
        Assert.All(Folders, at => Assert.True(PathNames.IsUnder(at, In(folder)) || PathNames.Same(at, In(folder)), at));
        runs.Starts.Clear();

        await SaidOfAsync(Work.ProfileTest, owner, maven);
        Assert.True(RunsOf(Assert.Single(runs.Starts), In(folder), wrapper));
        // Two builds have such a test: the recording says whose it is.
        Assert.Equal($"MainTest.says ({called})", Session.Profiling!.Target);
        Assert.Equal(2, tools.Count);
        Assert.All(tools, tool => Assert.True(PathNames.Same(tool.Root!, In(folder)), tool.Root));
        Assert.All(tools, tool => Assert.True(SelectionOwners.Same(owner, tool.Module!.Build.Owner)));
    }

    [AvaloniaTheory]
    [InlineData("failed", "could not be imported")]
    [InlineData("untrusted", "is not trusted")]
    [InlineData("unlinked", "is not linked now")]
    [InlineData("conflict", "is left out")]
    public async Task NothingIsDebuggedOrProfiledOfABuildThatCannotBeRun(string why, string words)
    {
        if (why == "failed") answers.Failing[In("server")] = "The POM is wrong.";
        await OpenAsync(true, "desktop");
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal);
        await Wait.UntilAsync(() => Slice("server") is not null);
        JvmOwnerKey server = Owner("server");
        IDisposable? asking = why == "untrusted" ? WorkspaceTrust.Ask(In("server")) : null;
        if (why == "unlinked") Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        if (why == "conflict")
        {
            answers.Tasks[root] = "again";
            answers.Covering = In("server");
            await Session.ImportAsync(Cancel);
            await Wait.UntilAsync(() => Slice("server")?.Health.State == SliceState.Conflict);
        }
        using (asking)
        {
            foreach (Work work in Enum.GetValues<Work>())
            {
                buildWindow.Reset();
                Assert.Contains(words, await SaidOfAsync(work, server, maven: true), StringComparison.Ordinal);
                Assert.Empty(runs.Starts);
                Assert.Equal(0, adapter.Started);
                Assert.Null(Session.Profiling);
            }
            Assert.Empty(tools);
            // One that is there is worked on, by the same requests.
            foreach (Work work in Enum.GetValues<Work>()) await SaidOfAsync(work, Owner("desktop"), maven: false);
            Assert.All(Folders, at => Assert.True(PathNames.IsUnder(at, In("desktop")) || PathNames.Same(at, In("desktop")), at));
            Assert.Equal(3, runs.Starts.Count);
            Assert.True(PathNames.Same(adapter.Of!.Root, In("desktop")));
            Assert.NotNull(Session.Profiling);
        }
    }

    public static TheoryData<string, bool, Work> LastLooks
    {
        get
        {
            TheoryData<string, bool, Work> cases = [];
            foreach (string what in new[] { "nothing", "link", "folder", "unlinked", "replaced", "same again", "another module" })
                foreach (Work work in Enum.GetValues<Work>()) cases.Add(what, what is "nothing" or "same again" or "another module", work);
            return cases;
        }
    }

    /// <summary>Held at the end of the compile, the last before the adapter or the program starts; or, for tests, where their build tool is about to start.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(LastLooks))]
    public async Task ADebugOrAProfileStartsOnlyIfItsBuildIsThereThen(string what, bool starts, Work work)
    {
        bool test = work is Work.DebugTest or Work.ProfileTest;
        await OpenAsync(true, "server");
        TaskCompletionSource about = new(TaskCreationOptions.RunContinuationsAsynchronously), let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task HoldAsync()
        {
            about.TrySetResult();
            await let.Task;
        }
        runs.Held = test ? _ => HoldAsync() : null;
        runs.Answer = test ? null : async (_, _) =>
        {
            await HoldAsync();
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        Task<string> asked = SaidOfAsync(work, Owner("server"), maven: true);
        await Task.WhenAny(about.Task, asked).WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        Assert.False(asked.IsCompleted, asked.IsCompletedSuccessfully ? await asked : "");
        Assert.Equal(test ? 0 : 1, runs.Starts.Count);
        Assert.Equal(0, adapter.Started);
        using (what switch { "link" => WorkspaceTrust.Ask(In("server")), "folder" => WorkspaceTrust.Ask(root), _ => null })
        {
            await ChangeAsync(what);
            let.SetResult();
            string said = await asked;
            Assert.True(starts == (Refused(said) is null), said);
            if (work == Work.Debug) Assert.Equal(starts ? 1 : 0, adapter.Started);
            if (test) Assert.Equal(starts ? [In("server")] : [], Folders, PathNames.Comparer);
            // Its program is started, and its JDK is not there to start it.
            if (work == Work.Profile) Assert.Equal(starts, said.Contains(JavaOf("server"), StringComparison.Ordinal));
        }
    }

    /// <summary>Has the link server unlinked, or read again with its module core or without.</summary>
    private async Task ChangeAsync(string what)
    {
        if (what == "unlinked") Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[0], Cancel));
        if (what is not ("replaced" or "same again" or "another module")) return;
        await ReadAgainAsync("server", what);
    }

    /// <summary>Has the first link read again: "replaced" without its module core and "another module" with one more beside it, which are other models, and else to the same one, which stays the very one there was.</summary>
    private async Task ReadAgainAsync(string folder, string what)
    {
        answers.Without = what == "replaced" ? In(folder) : null;
        answers.Beside = what == "another module" ? In(folder) : null;
        WorkspaceSnapshot old = Slice(folder)!.Snapshot!;
        ImportsTaken before = Session.Linked.LinksTaken;
        await Session.Linked.ReloadAsync(Session.Linked.Links[0], Cancel);
        await Wait.UntilAsync(() => !Session.Linked.LinksTaken.IsSame(before) && ReferenceEquals(Slice(folder)!.Snapshot, old) == (what == "same again"), $"{folder} to be read again");
    }

    private static string? Refused(string said) =>
        new[] { "is not trusted", "is not linked now", "what was to run is not in it as it was" }.FirstOrDefault(words => said.Contains(words, StringComparison.Ordinal));

    private string JavaOf(string folder) => Path.Combine(In(folder), "jdk", "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");

    /// <summary>The adapter is there and its debuggee is not yet: the last look before that one.</summary>
    [AvaloniaTheory]
    [InlineData("nothing", true)]
    [InlineData("link", false)]
    [InlineData("folder", false)]
    [InlineData("unlinked", false)]
    [InlineData("replaced", false)]
    [InlineData("same again", true)]
    [InlineData("another module", true)]
    public async Task ADebuggeeStartsOnlyIfItsBuildIsThereOnceTheAdapterIs(string what, bool starts)
    {
        await OpenAsync(true, "server");
        IDisposable? asking = null;
        int came = 0;
        adapter.Starting = () => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
        {
            came++;
            if (what is "link" or "folder") asking = WorkspaceTrust.Ask(what == "link" ? In("server") : root);
            await ChangeAsync(what);
        });
        try
        {
            // Unix can start the terminal successfully before the child reports a missing executable.
            bool started = false;
            debugWindow.Console.Started += (_, _) => started = true;
            string said = await SaidOfAsync(Work.Debug, Owner("server"), maven: true);
            Assert.Equal(1, came);
            Assert.True(starts == (started || said.Contains(JavaOf("server"), StringComparison.Ordinal)), said);
            Assert.True(starts == (Refused(said) is null), said);
        }
        finally
        {
            asking?.Dispose();
        }
    }

    /// <summary>A program that runs is recorded with the jcmd of its own build, under a name that says whose it is, whether it is taken as the one that runs or chosen from the list.</summary>
    [AvaloniaTheory]
    [InlineData(".", true)]
    [InlineData("desktop", true)]
    [InlineData("server", true)]
    [InlineData("server", false)]
    public async Task TheProfilerIsAttachedToTheProgramOfTheBuildThatRuns(string folder, bool active)
    {
        await OpenAsync(true, "desktop", "server");
        SelectedBuild build = Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(folder)));
        TaskCompletionSource about = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ProcessResult> ends = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Answer = (_, _) =>
        {
            about.TrySetResult();
            return ends.Task;
        };
        Task<ProcessResult> running = Session.RunAsync(MainOf(build.Owner), Cancel);
        await about.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        Session.TrackProgram("example.Main", new Here(), direct: true);
        Assert.Empty(tools);
        JvmProfilingSession attached = active ? await Session.AttachProfilerToActiveAsync(cancellationToken: Cancel)
            : await Session.AttachProfilerAsync(new LocalJvmProcess(Environment.ProcessId, "example.Main", ""), cancellationToken: Cancel);
        Assert.Equal(active ? $"Main ({(folder == "." ? Path.GetFileName(root) : folder)})" : $"Main ({Environment.ProcessId})", attached.Target);
        (string? at, JvmModuleKey? module) = Assert.Single(tools);
        Assert.True(PathNames.Same(at!, In(folder)), at);
        Assert.True(SelectionOwners.Same(build.Owner, module!.Build.Owner));
        Assert.Same(build.Snapshot, Session.BuildRecorded(attached)!.Snapshot);
        await Session.StopProfilingAsync();
        ends.SetResult(new ProcessResult(1, [], TimeSpan.Zero));
        await running;
    }

    /// <summary>A program that is this test's own process.</summary>
    private sealed class Here : IJvmProgram
    {
        private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<int> Exited => exited.Task;

        public int? ProcessId => Environment.ProcessId;

        public void Stop() => exited.TrySetResult(0);

        public ValueTask DisposeAsync()
        {
            Stop();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A program of a link that runs is attached to with that build's jcmd, one of the opened folder's as ever; an external debugger goes by the build it was given.</summary>
    [AvaloniaFact]
    public async Task AnAttachIsOfTheBuildItNames()
    {
        await OpenAsync(false, "desktop", "server");
        await Session.AttachDebugAsync("127.0.0.1", 5005, new Dictionary<string, int[]>(), owner: Owner("server"));
        Assert.True(PathNames.Same(adapter.Of!.Root, In("server")));
        await Session.AttachDebugAsync("127.0.0.1", 5005, new Dictionary<string, int[]>());
        Assert.Contains("The folder has no build of its own", Session.LastDebugError, StringComparison.Ordinal);
        Assert.Equal(1, adapter.Started);
    }

    /// <summary>With nothing linked the words, the wrapper's folder, the recording's name and the jcmd asked for are those of 4fb74d1c, and it is read once. The whole of it, as that code said it, is in <see cref="UnlinkedWorkTests"/>.</summary>
    [AvaloniaFact]
    public async Task WithNoLinkTheOpenedFolderIsDebuggedAndProfiledAsItWas()
    {
        await OpenAsync();
        string said = await SaidOfAsync(Work.Debug, null, maven: false);
        Assert.True(ReferenceEquals(Session.Snapshot, adapter.Of), said);
        Assert.Equal("initialize: No adapter here", Session.LastDebugError);
        await SaidOfAsync(Work.DebugTest, null, maven: false);
        Assert.Null(Session.LastTestSelector!.Owner);
        await SaidOfAsync(Work.ProfileTest, null, maven: false);
        Assert.Equal("MainTest.says", Session.Profiling!.Target);
        Assert.Equal([root, root, root], Folders);
        Assert.Equal((root, Session.Snapshot!.Modules[0].Key), Assert.Single(tools));
        Assert.Single(answers.Asked);
    }
}
