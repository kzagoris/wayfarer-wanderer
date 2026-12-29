using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Tests.Profiling;
using Asked = WayfarerWanderer.Tests.LinkedWorkspaceTests.Asked;

namespace WayfarerWanderer.Tests;

/// <summary>What a session starts where builds are linked in its folder: of the build that was chosen, in its folder and by its wrapper, or nothing, and why. The opened folder and
/// its links desktop (Gradle) and server (Maven) have a module core each. The imports and the processes answer when the test says.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class LinkedWorkTests : IAsyncDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("linked-work-")), state = TestFolders.Create("linked-work-state-");
    private readonly BuildToolWindow buildWindow = new();
    private readonly TestToolWindow testWindow = new();
    private readonly DebugToolWindow debugWindow = new();
    private readonly RecordedRuns runs = new();
    private readonly Answers answers = new();
    private readonly ProjectTrustTests.Everything everything = new();
    private ProjectSession? open;
    private RunToolWindow? runWindow;
    private string keptIn = "";

    public async ValueTask DisposeAsync()
    {
        answers.LetGo();
        if (open is not null) await open.DisposeAsync();
        everything.Dispose();
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ProjectSession Session => open!;

    private string In(string folder) => folder == "." ? root : Path.Combine(root, folder);

    private int Said(string words) => buildWindow.Output.Count(line => line.Contains(words, StringComparison.Ordinal));

    private string[] Folders { get { lock (runs.Starts) return [.. runs.Starts.Select(start => start.WorkingDirectory)]; } }

    /// <summary>Answers each folder's evaluations at once, but those it is told to keep or to fail.</summary>
    private sealed class Answers : IWorkspaceImporter
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> kept = new(PathNames.Comparer);

        public ConcurrentDictionary<string, string> Failing { get; } = new(PathNames.Comparer);

        public ConcurrentQueue<string> Asked { get; } = [];

        public Action<CancellationToken>? WhenHeld { get; set; }

        /// <summary>The JDK that builds are imported with from now on; null for the answer's own.</summary>
        public string? ImportJdk { get; set; }

        /// <summary>A folder that the builds around it have as a build of their own.</summary>
        public string? Covering { get; set; }

        /// <summary>A JDK that is there, in place of each build's own that is not.</summary>
        public string? Jdk { get; set; }

        /// <summary>A folder whose build has its module core no more.</summary>
        public string? Without { get; set; }

        /// <summary>A folder whose build has another module beside core, which stays as it was.</summary>
        public string? Beside { get; set; }

        public ConcurrentDictionary<string, string> Tasks { get; } = new(PathNames.Comparer);

        public void Keep(string folder) => kept[folder] = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void LetGo(string folder)
        {
            if (kept.TryRemove(folder, out TaskCompletionSource? held)) held.TrySetResult();
        }

        public void LetGo()
        {
            foreach (string folder in kept.Keys) LetGo(folder);
        }

        public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            string folder = LinkAdmission.Folder(workspaceRoot);
            Asked.Enqueue(folder);
            if (kept.TryGetValue(folder, out TaskCompletionSource? held))
            {
                Task waiting = held.Task.WaitAsync(cancellationToken);
                WhenHeld?.Invoke(cancellationToken);
                await waiting;
            }
            if (Failing.TryGetValue(folder, out string? why)) throw new ProjectHostFailed(why);
            WorkspaceCandidate answer = LinkedWorkspaceTests.Answer(new Asked(folder, generation, cancellationToken), Tasks.GetValueOrDefault(folder, "one"), Covering is { } covered && !PathNames.Same(covered, folder) ? [covered] : null,
                file: File.Exists(Path.Combine(folder, "pom.xml")) ? "pom.xml" : "settings.gradle");
            // Its classes on its own class path and a JDK of its own (a folder that is not there), without which nothing of it is started directly.
            answer = answer with { Snapshot = answer.Snapshot with { ToolingToolchain = Jdk is null ? answer.Snapshot.ToolingToolchain : new(Jdk, 21, null), Modules = [.. answer.Snapshot.Modules.Select(module => module with { MainClasses = [new("example.Main", "")], RuntimeToolchain = new(Jdk ?? Path.Combine(folder, "jdk"), 21, null), SourceSets = [.. module.SourceSets.Select(set =>
            {
                string output = Path.Combine(module.Root, "out", set.Name);
                return set with { Outputs = [output], RuntimeClasspath = [new(output, null, set.Id) { Target = new(module.Key, set.Name) }] };
            })] })] } };
            if (ImportJdk is { } jdk) answer = answer with { Snapshot = answer.Snapshot with { Modules = [.. answer.Snapshot.Modules.Select(module => module with { ImportToolchain = new(jdk, 21, null) })] } };
            if (Beside is { } more && PathNames.Same(more, folder) && answer.Snapshot.Modules[0] is { } core) answer = answer with { Snapshot = answer.Snapshot with { Modules = [core,
                core with { Id = "beside", Name = "beside", Root = Path.Combine(folder, "beside"), Key = core.Key with { Path = ":beside" }, MainClasses = [], SourceSets = [], Compilations = [] }] } };
            return Without is { } emptied && PathNames.Same(emptied, folder) ? answer with { Snapshot = answer.Snapshot with { Modules = [] } } : answer;
        }
    }

    private JvmOwnerKey Owner(string folder) => Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))).Build!.Key;

    private WorkspaceSlice? Slice(string folder) => Session.Linked.View.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, In(folder)));

    private async Task OpenAsync(bool own = true, params string[] links)
    {
        foreach (string folder in new[] { ".", "desktop", "server" })
        {
            if (folder == "." && !own) continue;
            bool maven = folder == "server";
            Directory.CreateDirectory(Path.Combine(In(folder), "core", "src"));
            File.WriteAllText(Path.Combine(In(folder), maven ? "pom.xml" : "settings.gradle"), maven ? "<project/>" : "");
            string[] wrappers = maven ? ["mvnw", "mvnw.cmd"] : ["gradlew", "gradlew.bat"];
            foreach (string wrapper in wrappers) File.WriteAllText(Path.Combine(In(folder), wrapper), "");
            TestFolders.MakeExecutable(Path.Combine(In(folder), wrappers[0]));
        }
        open = new(root, () => buildWindow, () => testWindow, () => debugWindow, runWindow is { } shown ? () => shown : null, () => answers, new JvmBuild(runs), Path.Combine(state, keptIn, WorkspaceModelCache.FileName))
        {
            DebugTransports = answers.Jdk is null ? adapter : null,
            ProfilerState = Path.Combine(state, "recordings"),
            ProfilerTool = (snapshot, module) =>
            {
                tools.Add((snapshot?.Root, module));
                return new ToldJcmd().Client;
            },
        };
        if (own) await open.OpenAsync(Cancel);
        foreach (string link in links)
        {
            Assert.Null((await open.Linked.LinkAsync(In(link), null, Cancel)).Refusal?.Reason);
            await Wait.UntilAsync(() => Slice(link)?.Snapshot is not null);
        }
    }

    /// <summary>The wrapper a start runs, wherever its command line names it.</summary>
    private static bool RunsOf(ProcessStartInfo start, string folder, string wrapper) => PathNames.Same(start.WorkingDirectory, folder)
        && string.Join('\n', start.ArgumentList.Prepend(start.FileName).Append(start.Arguments)).Contains(Path.Combine(folder, wrapper), StringComparison.OrdinalIgnoreCase);

    [AvaloniaFact]
    public async Task EachBuildRunsInItsOwnFolderByItsOwnWrapper()
    {
        await OpenAsync(true, "desktop", "server");
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("desktop"))).ExitCode);
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("server"))).ExitCode);
        Assert.Equal(1, Said("Building core (server)…"));
        Assert.Equal(0, (await Session.BuildAsync(".", cancellationToken: Cancel, owner: Owner("server"))).ExitCode);
        Assert.Equal(0, (await Session.BuildAsync(".", cancellationToken: Cancel)).ExitCode);
        Assert.Equal(0, (await Session.RunSavedGradleTaskAsync("same", [], "Running same…", Cancel, Owner("desktop"))).ExitCode);
        Assert.Equal(0, (await Session.RunSavedGradleTaskAsync("same", [], "Running same…", Cancel, Session.Linked.View.At(0)!.Key)).ExitCode);
        string gradle = OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew", maven = OperatingSystem.IsWindows() ? "mvnw.cmd" : "mvnw";
        Assert.Collection(runs.Starts, one => Assert.True(RunsOf(one, In("desktop"), gradle)), one => Assert.True(RunsOf(one, In("server"), maven)), one => Assert.True(RunsOf(one, In("server"), maven)),
            one => Assert.True(RunsOf(one, root, gradle)), one => Assert.True(RunsOf(one, In("desktop"), gradle)), one => Assert.True(RunsOf(one, root, gradle)));

        // Nobody said whose core: none is run, and no opened folder's either.
        ProcessResult told = await Session.BuildAsync("core", cancellationToken: Cancel);
        Assert.Equal(1, told.ExitCode);
        Assert.Contains("3 builds have it", Assert.Single(told.Output).Line, StringComparison.Ordinal);
        Assert.Equal(6, runs.Starts.Count);
    }

    /// <summary>The tests of two builds that have a class of one name are each run in its own build, and each has its own outcome.</summary>
    [AvaloniaFact]
    public async Task TheSameTestClassOfTwoBuildsHasTwoOutcomes()
    {
        await OpenAsync(true, "desktop", "server");
        runs.Answer = (start, _) =>
        {
            bool fails = PathNames.Same(start.WorkingDirectory, In("server"));
            string all = string.Join(' ', start.ArgumentList.Append(start.Arguments).Concat(start.Environment.Values.OfType<string>()));
            string id = System.Text.RegularExpressions.Regex.Match(all, "[0-9a-f]{32}").Value;
            string at = fails ? Path.Combine(In("server"), "core", "target", "surefire-reports") : Path.Combine(root, ".wayfarer", "test-results", id, "core", "test");
            Directory.CreateDirectory(at);
            File.WriteAllText(Path.Combine(at, fails ? $"TEST-example.AppTest-wayfarer-{id}.xml" : "TEST-example.AppTest.xml"),
                $"<testsuite name=\"example.AppTest\"><testcase name=\"works\" classname=\"example.AppTest\">{(fails ? "<failure message=\"no\"/>" : "")}</testcase></testsuite>");
            return Task.FromResult(new ProcessResult(fails ? 1 : 0, [], TimeSpan.Zero));
        };
        TestRunResult desktop = await Session.RunTestsAsync(TestSelector.ForClass(JvmBuildSystem.Gradle, "core", "example.AppTest") with { Owner = Owner("desktop") }, cancellationToken: Cancel);
        TestRunResult server = await Session.RunTestsAsync(TestSelector.ForClass(JvmBuildSystem.Maven, "core", "example.AppTest") with { Owner = Owner("server") }, cancellationToken: Cancel);
        Assert.Equal([In("desktop"), In("server")], Folders, PathNames.Comparer);
        Assert.Equal((TestOutcome.Passed, TestOutcome.Failed), (Assert.Single(desktop.Cases).Outcome, Assert.Single(server.Cases).Outcome));
        Assert.Equal(TestOutcome.Passed, Session.TestOutcomeFor("example.AppTest", "works", "core", owner: Owner("desktop")));
        Assert.Equal(TestOutcome.Failed, Session.TestOutcomeFor("example.AppTest", "works", "core", owner: Owner("server")));
        Assert.Null(Session.TestOutcomeFor("example.AppTest", "works", "core"));

        TestRunResult refused = await Session.RunTestsAsync(TestSelector.ForClass(JvmBuildSystem.Maven, "core", "example.AppTest"), cancellationToken: Cancel);
        Assert.Equal((1, 0, 2), (refused.ExitCode, refused.Cases.Count, runs.Starts.Count));
        Assert.Equal(1, Said("Which 'core' is meant cannot be told."));
    }

    /// <summary>A build is waited for as it is imported, and no other: one that hangs keeps only itself.</summary>
    [AvaloniaFact]
    public async Task OnlyTheChosenBuildsImportIsWaitedFor()
    {
        await OpenAsync(false, "desktop");
        answers.Keep(In("server"));
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal);
        await Wait.UntilAsync(() => answers.Asked.Contains(In("server"), PathNames.Comparer));

        Task<ProcessResult> server = Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("server"));
        Assert.True(Session.IsRunning);
        Assert.False(server.IsCompleted);
        await Session.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
        Assert.Empty(runs.Starts);

        // Stopped, that import left no model: it is imported again as it is asked for, and hangs again.
        server = Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("server"));
        await Wait.UntilAsync(() => answers.Asked.Count(folder => PathNames.Same(folder, In("server"))) == 2);
        Assert.False(server.IsCompleted);
        answers.LetGo(In("server"));
        Assert.Equal(0, (await server.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel)).ExitCode);

        answers.Keep(In("server"));
        Task hanging = Session.Linked.ReloadAsync(Session.Linked.Links[1], Cancel);
        await Wait.UntilAsync(() => answers.Asked.Count(folder => PathNames.Same(folder, In("server"))) == 3);
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("desktop")).WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel)).ExitCode);
        Assert.False(hanging.IsCompleted);
        answers.LetGo(In("server"));
        await hanging;
        Assert.Equal([In("server"), In("desktop")], Folders, PathNames.Comparer);
    }

    [AvaloniaTheory]
    [InlineData("failed", "could not be imported")]
    [InlineData("untrusted", "is not trusted")]
    [InlineData("unlinked", "is not linked now")]
    [InlineData("conflict", "is left out")]
    public async Task ABuildThatCannotBeRunIsRefusedInItsWords(string why, string words)
    {
        if (why == "failed") answers.Failing[In("server")] = "The POM is wrong.";
        await OpenAsync(true, "desktop");
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal);
        await Wait.UntilAsync(() => Slice("server") is not null);
        JvmOwnerKey server = Owner("server");
        IDisposable? asking = null;
        switch (why)
        {
            case "untrusted": asking = WorkspaceTrust.Ask(In("server")); break;
            case "unlinked": Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel)); break;
            // The opened folder's build has come to have it.
            case "conflict":
                answers.Tasks[root] = "again";
                answers.Covering = In("server");
                await Session.ImportAsync(Cancel);
                await Wait.UntilAsync(() => Slice("server")?.Health.State == SliceState.Conflict);
                break;
        }
        try
        {
            (SelectedBuild? now, string? tip) = Session.Linked.Selected(WorkSelection.OfModule(server, "core"));
            ProcessResult told = await Session.BuildAsync("core", cancellationToken: Cancel, owner: server);
            TestRunResult tests = await Session.RunTestsAsync(TestSelector.ForModule(JvmBuildSystem.Maven, "core") with { Owner = server }, cancellationToken: Cancel);
            Assert.Empty(runs.Starts);
            Assert.Null(now);
            Assert.Equal((1, 1), (told.ExitCode, tests.ExitCode));
            Assert.Contains(words, tip!, StringComparison.Ordinal);
            Assert.Contains(words, Assert.Single(told.Output).Line, StringComparison.Ordinal);
            Assert.True(Said(words) > 0);
            Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("desktop"))).ExitCode);
            Assert.Equal([In("desktop")], Folders, PathNames.Comparer);
        }
        finally
        {
            asking?.Dispose();
        }
    }

    /// <summary>Between what was asked and the start, held as it waits for Maven's turn: the build is started only if it is there and trusted then.</summary>
    [AvaloniaTheory]
    [InlineData("nothing", true, true)]
    [InlineData("nothing", false, true)]
    [InlineData("link", true, false)]
    [InlineData("link", false, false)]
    [InlineData("folder", true, false)]
    [InlineData("folder", false, false)]
    [InlineData("unlinked", true, false)]
    [InlineData("unlinked", false, false)]
    [InlineData("replaced", true, false)]
    [InlineData("same again", true, true)]
    public async Task TheLastLookIsAtTheBuildAsItIsThen(string what, bool module, bool starts)
    {
        await OpenAsync(true, "server");
        JvmOwnerKey server = Owner("server");
        TaskCompletionSource<ProcessResult> turn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RecordedRuns first = new() { Answer = (_, _) => turn.Task };
        Task<ProcessResult> before = new JvmBuild(first).RunAsync(Slice("server")!.Snapshot!, new JvmBuildRequest(In("server"), ".", "compile", []), cancellationToken: Cancel);
        await Wait.UntilAsync(() => first.Starts.Count == 1);
        Task<ProcessResult> asked = Session.BuildAsync(module ? "core" : ".", cancellationToken: Cancel, owner: server);
        await Wait.UntilAsync(() => Said("Waiting for this project's other Maven run to end") == 1);
        IDisposable? asking = null;
        switch (what)
        {
            case "link": asking = WorkspaceTrust.Ask(In("server")); break;
            case "folder": asking = WorkspaceTrust.Ask(root); break;
            case "unlinked": Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[0], Cancel)); break;
            case "replaced":
            case "same again":
                await ReadAgainAsync("server", what);
                break;
        }
        try
        {
            turn.SetResult(new ProcessResult(0, [], TimeSpan.Zero));
            await before;
            ProcessResult? result = null;
            try { result = await asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel); }
            catch (UntrustedFolderException) { Assert.Contains(what, new[] { "link", "folder" }); }
            Assert.Equal(starts ? [In("server")] : [], Folders, PathNames.Comparer);
            Assert.Equal(starts, result?.ExitCode == 0);
        }
        finally
        {
            asking?.Dispose();
        }
    }

    /// <summary>A program held where it is about to start, with nothing left to do but that: it starts only if its build is there, trusted and has the module then.</summary>
    [AvaloniaTheory]
    [InlineData("nothing", true)]
    [InlineData("link", false)]
    [InlineData("folder", false)]
    [InlineData("unlinked", false)]
    [InlineData("replaced", false)]
    [InlineData("same again", true)]
    public async Task AProgramStartsOnlyIfItsBuildIsThereThen(string what, bool starts)
    {
        await OpenAsync(true, "desktop");
        TaskCompletionSource<ProcessStartInfo> about = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Held = async start =>
        {
            about.TrySetResult(start);
            await let.Task;
        };
        Task<ProcessResult> asked = Session.RunAsync(new JvmLaunchConfiguration { Name = "Main", Module = "core", MainClass = "example.Main", Owner = Owner("desktop") }, Cancel);
        await Task.WhenAny(about.Task, asked).WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        Assert.True(RunsOf(await about.Task, In("desktop"), OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew"));
        Assert.Empty(runs.Starts);
        IDisposable? asking = null;
        switch (what)
        {
            case "link": asking = WorkspaceTrust.Ask(In("desktop")); break;
            case "folder": asking = WorkspaceTrust.Ask(root); break;
            case "unlinked": Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[0], Cancel)); break;
            case "replaced":
            case "same again":
                await ReadAgainAsync("desktop", what);
                break;
        }
        try
        {
            let.SetResult();
            ProcessResult? result = null;
            try { result = await asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel); }
            catch (UntrustedFolderException) { Assert.Contains(what, new[] { "link", "folder" }); }
            Assert.Equal(starts ? [In("desktop")] : [], Folders, PathNames.Comparer);
            Assert.Equal(starts, result?.ExitCode == 0);
            if (what is "unlinked" or "replaced") Assert.Equal(1, Said(what == "unlinked" ? "is not linked now" : "what was to run is not in it as it was"));
        }
        finally
        {
            asking?.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task AnOlderModelRunsAndSaysSoOnce()
    {
        await OpenAsync(true, "desktop", "server");
        const string Older = "The last import of the linked build server failed: this uses the model of the last import that read the build files.";
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("server"))).ExitCode);
        Assert.Equal(0, Said("The last import"));
        answers.Failing[In("server")] = "The POM is wrong.";
        await Session.Linked.ReloadAsync(Session.Linked.Links[1], Cancel);
        await Wait.UntilAsync(() => Slice("server")!.Health.State == SliceState.Stale);
        int evaluations = answers.Asked.Count;
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("server"))).ExitCode);
        Assert.Equal(1, Said(Older));
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("desktop"))).ExitCode);
        Assert.Equal(0, Said("The last import"));
        Assert.Equal((3, evaluations), (runs.Starts.Count, answers.Asked.Count));
    }

    /// <summary>With nothing linked a build runs as it did: in the opened folder as it was given, named by it, of one evaluation; and a selection of a build that is linked no more runs nothing.</summary>
    [AvaloniaFact]
    public async Task WithNoLinkTheOpenedFolderRunsAsItDid()
    {
        await OpenAsync();
        Assert.Null(Assert.Single(Session.Linked.Builds).Owner);
        Assert.Equal(0, (await Session.BuildAsync(".", cancellationToken: Cancel)).ExitCode);
        Assert.Equal([$"Building {Path.GetFileName(root)}…"], buildWindow.Output.Where(line => line.StartsWith("Building", StringComparison.Ordinal)));
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel)).ExitCode);
        Assert.Equal(["Building core…"], buildWindow.Output.Where(line => line.StartsWith("Building", StringComparison.Ordinal)));
        Assert.Equal([root, root], Folders);
        Assert.Single(answers.Asked);
        ProcessResult gone = await Session.BuildAsync("core", cancellationToken: Cancel, owner: new(JvmBuildSystem.Maven, In("server"), "pom.xml"));
        Assert.Equal((1, 2), (gone.ExitCode, runs.Starts.Count));
        Assert.Equal(1, Said("is not linked now"));
    }
}
