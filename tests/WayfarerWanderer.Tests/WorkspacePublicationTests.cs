using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What becomes of an evaluation: which one is the workspace's model, is watched, is kept for the next open and is told of,
/// in whatever order evaluations, writes, a revoked trust and a close come. The importer answers when the test says, and heeds
/// no cancellation, as one whose answer was already on its way.</summary>
public sealed partial class WorkspacePublicationTests : IDisposable
{
    private const string Stop = "Stop was pressed";

    private readonly string root = TestFolders.Create("wayfarer-publish-");
    private readonly string state = TestFolders.Create("wayfarer-publish-state-");
    private readonly List<WorkspaceImportSession> sessions = [];
    private readonly ConcurrentQueue<BuildInputWatcher> watchers = [];
    private readonly ConcurrentQueue<string> told = [];
    private readonly Steered importer = new();

    public WorkspacePublicationTests()
    {
        File.WriteAllText(Pom, "<project/>");
        WorkspaceTrust.Trust(root);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Pom => Path.Combine(root, "pom.xml");

    private string Cache => Path.Combine(state, WorkspaceModelCache.FileName);

    private int Watchers => watchers.Count(watcher => !watcher.IsDisposed);

    public void Dispose()
    {
        foreach (WorkspaceImportSession session in sessions) session.Dispose();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private WorkspaceImportSession Session(string? cache = null)
    {
        WorkspaceImportSession session = new(importer, cache ?? Cache, TimeSpan.FromMilliseconds(1)) { Watching = watchers.Enqueue };
        session.Started += generation => told.Enqueue($"{generation} started");
        session.Ended += ending => told.Enqueue($"{ending.Generation} {ending.Outcome}");
        session.Stepped += step => told.Enqueue($"{step.Generation} step");
        session.InputsChanged += () => told.Enqueue("inputs");
        sessions.Add(session);
        return session;
    }

    private static HostBuildTarget Module(string root, string name, string task, string? problem = null, bool sources = true, IReadOnlyList<string>? arguments = null) =>
        new(name, ":", name + "/pom.xml", name, Path.Combine(root, name), null, null, null,
            sources ? [new HostSourceSet(name + ":main", "main", "main", false, [new(Path.Combine(root, name, "src"), "java", false)], null, null, arguments is null ? null : new HostCompiler(Arguments: arguments))] : [],
            sources ? [task] : [], sources ? [new HostMainClass(name + ".Main", null, null)] : [], null, null, problem);

    private WorkspaceCandidate Answer(long generation, params HostBuildTarget[] modules) => Answer(generation, root, modules);

    private WorkspaceCandidate Answer(long generation, string root, HostBuildTarget[] modules)
    {
        FileInfo pom = new(Path.Combine(root, "pom.xml"));
        HostWorkspaceResult result = new(generation, root, "maven", pom.FullName, null, [new(":", root)], modules,
            [new(pom.FullName, new DateTimeOffset(pom.LastWriteTimeUtc).ToUnixTimeMilliseconds(), pom.Length)], null);
        HostJvm java = new("/jdk", "24", 24, null);
        return new(HostModel.ToSnapshot(result, java), new(result, java, importer.Settings, []));
    }

    /// <summary>A whole answer whose one module has the task <paramref name="task"/>, which tells it from others.</summary>
    private WorkspaceCandidate Answer(Asked asked, string task) => Answer(asked.Generation, Module(root, "core", task));

    private string? Kept() => WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)?.Snapshot.Tasks.Single();

    /// <summary>Imports to the end, as the only import running.</summary>
    private async Task<WorkspaceSnapshot?> ImportAsync(WorkspaceImportSession session, Func<Asked, WorkspaceCandidate> answer)
    {
        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        asked.Answer(answer(asked));
        // Limited: a file written meanwhile may have the import begun anew, and nobody answers that one.
        return await import.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale);
    }

    /// <summary>The system tells of one write more than once, and on a busy machine so late that the first was said already.</summary>
    [Fact]
    public async Task AChangeToldOfAgainIsSaidOnce()
    {
        int said = 0;
        using BuildInputWatcher watcher = new(Answer(1).Snapshot, TimeSpan.FromMilliseconds(1));
        watcher.Changed += () => Interlocked.Increment(ref said);

        AtomicFile.Write(Pom, "<project><!-- one --></project>"u8);
        await Wait.UntilAsync(() => Volatile.Read(ref said) == 1);
        watcher.Seen(Pom);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a change said again would come after the watcher's 1 ms", Cancel);
        Assert.Equal(1, Volatile.Read(ref said));

        // Another change is another matter, and so is the file gone.
        AtomicFile.Write(Pom, "<project><!-- another --></project>"u8);
        await Wait.UntilAsync(() => Volatile.Read(ref said) == 2);
        File.Delete(Pom);
        await Wait.UntilAsync(() => Volatile.Read(ref said) == 3);
    }

    [Fact]
    public async Task ASuccessThatComesAfterItsCancellationChangesNothing()
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked, "one"));
        Task<WorkspaceSnapshot?> stopped = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        await session.CancelAsync(Stop);
        asked.Answer(Answer(asked, "stopped"));
        Assert.Null(await stopped);

        using CancellationTokenSource callers = new();
        Task<WorkspaceSnapshot?> abandoned = session.RefreshAsync(root, callers.Token);
        asked = await importer.NextAsync();
        await callers.CancelAsync();
        asked.Answer(Answer(asked, "abandoned"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);

        Assert.Equal(["one"], session.State.Current!.Tasks);
        Assert.True(session.State.IsStale);
        Assert.False(session.IsImporting);
        Assert.Equal("one", Kept());
        Assert.Equal(1, Watchers);
        Assert.Equal(["1 started", "1 Succeeded", "2 started", "2 Cancelled", "3 started", "3 Cancelled"], told);
    }

    [Fact]
    public async Task AnOlderSuccessThatComesAfterTheNewerChangesNothing()
    {
        WorkspaceImportSession session = Session();
        Task<WorkspaceSnapshot?> older = session.RefreshAsync(root, Cancel);
        Asked first = await importer.NextAsync();
        Task<WorkspaceSnapshot?> newer = session.RefreshAsync(root, Cancel);
        Asked second = await importer.NextAsync();
        second.Answer(Answer(second, "newer"));
        WorkspaceSnapshot? accepted = await newer;
        first.Answer(Answer(first, "older"));
        Assert.Null(await older);

        Assert.Same(accepted, session.State.Current);
        Assert.False(session.State.IsStale);
        Assert.Equal("newer", Kept());
        Assert.Equal(1, Watchers);
        Assert.Equal(["1 started", "2 started", "2 Succeeded", "1 Superseded"], told);
    }

    [Fact]
    public async Task AFailureKeepsWhatWasAcceptedAndARepairReplacesIt()
    {
        WorkspaceImportSession session = Session();
        WorkspaceSnapshot? good = await ImportAsync(session, asked => Answer(asked, "good"));
        Task<WorkspaceSnapshot?> failing = session.RefreshAsync(root, Cancel);
        (await importer.NextAsync()).Fail(new ProjectHostFailed("broken on purpose"));
        await Assert.ThrowsAsync<ProjectHostFailed>(() => failing);
        Assert.Same(good, session.State.Current);
        Assert.True(session.State.IsStale);
        Assert.Equal("good", Kept());
        Assert.Equal(1, Watchers);

        await ImportAsync(session, asked => Answer(asked, "repaired"));
        Assert.False(session.State.IsStale);
        Assert.Equal("repaired", Kept());
        Assert.Equal(1, Watchers);
        Assert.Equal(["1 started", "1 Succeeded", "2 started", "2 Failed", "3 started", "3 Succeeded"], told);
    }

    /// <summary>The model is the workspace's before it is written, and a write that ends late does not put an older one back.</summary>
    [Fact]
    public async Task TwoWritesThatEndBackwardsLeaveTheNewer()
    {
        WorkspaceImportSession session = Session();
        TaskCompletionSource writing = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Replacing = snapshot =>
        {
            if (snapshot.Generation != 1) return;
            writing.TrySetResult();
            release.Task.Wait(Cancel);
        };
        Task<WorkspaceSnapshot?> older = session.RefreshAsync(root, Cancel);
        Asked first = await importer.NextAsync();
        first.Answer(Answer(first, "older"));
        try
        {
            await writing.Task.WaitAsync(Cancel);
            Assert.Equal(["older"], session.State.Current?.Tasks ?? []);
            // The write runs on a thread of its own, and may come to its place before the import that began it has told its end.
            await Wait.UntilAsync(() => told.Contains("1 Succeeded"));
            Assert.False(session.IsImporting);
            await ImportAsync(session, asked => Answer(asked, "newer"));
            Assert.Equal("newer", Kept());
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.Equal(1, (await older)?.Generation);
        Assert.Equal("newer", Kept());
        Assert.Equal([Cache], Directory.GetFiles(state));
        Assert.Equal(["1 started", "1 Succeeded", "2 started", "2 Succeeded"], told);
    }

    /// <summary>An older model is not put in the cache once a newer one is the workspace's, the newer's own write having failed.</summary>
    [Fact]
    public async Task AnOlderModelIsNotKeptWhereTheNewerCouldNotBe()
    {
        WorkspaceImportSession session = Session();
        TaskCompletionSource writing = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Replacing = snapshot =>
        {
            if (snapshot.Generation == 2) throw new IOException("the disk is full");
            writing.TrySetResult();
            release.Task.Wait(Cancel);
        };
        Task<WorkspaceSnapshot?> older = session.RefreshAsync(root, Cancel);
        Asked first = await importer.NextAsync();
        first.Answer(Answer(first, "older"));
        await writing.Task.WaitAsync(Cancel);
        await ImportAsync(session, asked => Answer(asked, "newer"));
        release.TrySetResult();
        await older;
        Assert.Equal(["newer"], session.State.Current!.Tasks);
        Assert.Empty(Directory.GetFiles(state));
    }

    /// <summary>A module kept from the model before is written as that model has it, whatever became of the file it was written to.</summary>
    [Theory]
    [InlineData("not written")]
    [InlineData("deleted")]
    [InlineData("reopened")]
    public async Task AModuleKeptFromTheModelBeforeIsWrittenWhateverTheCacheHas(string before)
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked, "core1"));
        if (before == "reopened")
        {
            session.Dispose();
            session = Session();
            await session.OpenAsync(root, Cancel);
        }
        else
        {
            session.Replacing = snapshot => { if (snapshot.Tasks.Contains("core2") && !snapshot.IsPartlyOld) throw new IOException("the disk is full"); };
            await ImportAsync(session, asked => Answer(asked, before == "deleted" ? "core3" : "core2"));
        }
        string task = session.State.Current!.Tasks.Single();
        if (before != "not written") File.Delete(Cache);
        WorkspaceSnapshot partly = (await ImportAsync(session, asked => Answer(asked.Generation, Module(root, "core", "", "its POM is wrong", sources: false))))!;
        Assert.Equal([task], partly.Tasks);
        Assert.Equal(task, Kept());
    }

    /// <summary>An open that reads a kept model gives way to whatever came meanwhile: it neither shows the model nor imports.</summary>
    [Theory]
    [InlineData("switched")]
    [InlineData("imported")]
    [InlineData("closed")]
    [InlineData("untrusted")]
    [InlineData("cancelled")]
    public async Task AnOpenThatLostItsPlaceAsItReadTakesNoOthers(string to)
    {
        string next = TestFolders.Create("wayfarer-publish-next-");
        File.WriteAllText(Path.Combine(next, "pom.xml"), "<project/>");
        WorkspaceTrust.Trust(next);
        try
        {
            WorkspaceImportSession session = Session();
            await ImportAsync(session, asked => Answer(asked, "kept"));
            session.Dispose();
            told.Clear();
            session = Session();
            using CancellationTokenSource cancel = new();
            Task<WorkspaceSnapshot?>? other = null;
            string of = to == "switched" ? next : root;
            importer.Reading = () =>
            {
                importer.Reading = null;
                importer.Settings = "others now";
                if (to is "switched" or "imported") other = session.RefreshAsync(of, Cancel);
                else if (to == "closed") session.Dispose();
                else if (to == "untrusted") WorkspaceTrust.TakeBack(root);
                else cancel.Cancel();
            };
            Task<WorkspaceSnapshot?> opening = session.OpenAsync(root, cancel.Token);
            Asked? asked = other is null ? null : await importer.NextAsync();
            Assert.False(importer.IsAsked);
            if (to == "cancelled") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
            else Assert.Null(await opening);
            Assert.Null(session.State.Current);
            asked?.Answer(Answer(asked.Generation, of, [Module(of, "core", "other")]));
            if (other is not null) Assert.Equal(["other"], (await other)!.Tasks);
            Assert.Equal(other is null ? [] : ["1 started", "1 Succeeded"], told);
            Assert.Equal(other is null ? 0 : 1, Watchers);
        }
        finally
        {
            foreach (WorkspaceImportSession session in sessions) session.Dispose();
            WorkspaceTrust.TakeBack(next);
            TestFolders.Delete(next);
        }
    }

    /// <summary>An import that gave way and still runs is one the closed folder leaves too.</summary>
    [Fact]
    public async Task EveryImportStillRunningIsToldOfAsTheFolderCloses()
    {
        WorkspaceImportSession session = Session();
        Task<WorkspaceSnapshot?> older = session.RefreshAsync(root, Cancel);
        Asked first = await importer.NextAsync();
        Task<WorkspaceSnapshot?> newer = session.RefreshAsync(root, Cancel);
        Asked second = await importer.NextAsync();
        session.Dispose();
        string[] atClose = ["1 started", "2 started", "1 Superseded", "2 Cancelled"];
        Assert.Equal(atClose, told);
        first.Answer(Answer(first, "older"));
        second.Fail(new ProjectHostFailed("too late"));
        Assert.Null(await older);
        await Task.WhenAny(newer);
        Assert.Equal(atClose, told);
    }

    /// <summary>A close waits for the word that an import began to be out, so that its end comes after it for everyone.</summary>
    [Fact]
    public async Task AnImportsEndIsNeverToldBeforeItsBeginning()
    {
        WorkspaceImportSession session = new(importer, Cache) { Watching = watchers.Enqueue };
        sessions.Add(session);
        TaskCompletionSource telling = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Started += _ =>
        {
            telling.TrySetResult();
            release.Task.Wait(Cancel);
        };
        session.Started += _ => told.Enqueue("started");
        session.Ended += _ => told.Enqueue("ended");
        Task<WorkspaceSnapshot?> import = Task.Run(() => session.RefreshAsync(root, Cancel), Cancel);
        await telling.Task.WaitAsync(Cancel);
        Task closing = Task.Run(() =>
        {
            session.Dispose();
            told.Enqueue("closed");
        }, Cancel);
        await Wait.UntilAsync(() => !session.IsImporting);
        await Task.WhenAny(closing, Wait.ForAsync(TimeSpan.FromMilliseconds(50), "a close that did not wait would be done"));
        release.TrySetResult();
        await closing;
        Assert.Null(await import);
        Assert.False(importer.IsAsked);
        Assert.Equal(["started", "ended", "closed"], told);
    }

    /// <summary>Of two imports asked for at once the last is the last told to begin, however late the other's word comes.</summary>
    [Fact]
    public async Task AnImportThatGaveWayBeforeItWasToldOfIsNotToldOf()
    {
        WorkspaceImportSession session = new(importer, Cache) { Watching = watchers.Enqueue };
        sessions.Add(session);
        TaskCompletionSource telling = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Stepped += _ =>
        {
            telling.TrySetResult();
            release.Task.Wait(Cancel);
        };
        session.Started += generation => told.Enqueue($"{generation} started");
        session.Ended += ending => told.Enqueue($"{ending.Generation} {ending.Outcome}");
        Task<WorkspaceSnapshot?> first = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        // While a step is told, two more are asked for, and neither can be told of yet.
        Task step = Task.Run(() => importer.Step(1), Cancel);
        await telling.Task.WaitAsync(Cancel);
        Task<WorkspaceSnapshot?> second = Task.Run(() => session.RefreshAsync(root, Cancel), Cancel);
        await Wait.UntilAsync(() => session.LastBegun == 2);
        Task<WorkspaceSnapshot?> third = Task.Run(() => session.RefreshAsync(root, Cancel), Cancel);
        await Wait.UntilAsync(() => session.LastBegun == 3);
        release.TrySetResult();
        await step;
        // The second gave way before its evaluation began, so it has none.
        foreach (Asked each in new[] { asked, await importer.NextAsync() }) each.Answer(Answer(each, $"task{each.Generation}"));
        Assert.False(importer.IsAsked);
        Assert.Null(await first);
        Assert.Null(await second);
        Assert.Equal(["task3"], (await third)!.Tasks);
        Assert.Equal(["1 Superseded", "1 started", "3 Succeeded", "3 started"], told.Order(StringComparer.Ordinal));
    }

    /// <summary>A module that uses one that cannot be read is had as it was for as long as that lasts, over a reopening too, and as it
    /// is once that is repaired.</summary>
    [Fact]
    public async Task WhatWasLastGoodOutlivesAnyNumberOfFailures()
    {
        HostBuildTarget core = Module(root, "core", "core1");
        HostBuildTarget App(string? problem, params string[] uses) => Module(root, "app", "app1", problem) with
        {
            SourceSets = [Module(root, "app", "").SourceSets![0] with
            {
                DependencyModules = new Dictionary<string, IReadOnlyList<HostDependencyModule>>
                    { ["compile"] = [.. uses.Select(use => new HostDependencyModule(Path.Combine(root, "core", "target"), null, use, new HostReference(":", "core/pom.xml", "main", null)))] },
            }],
        };
        HostBuildTarget broken = core with { SourceSets = [], Tasks = [], Problem = "its POM is wrong" };
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked.Generation, core, App(null, "core:main")));
        for (int times = 0; times < 4; times++)
        {
            if (times == 2)
            {
                session.Dispose();
                session = Session();
                Task<WorkspaceSnapshot?> opening = session.OpenAsync(root, Cancel);
                Asked asked = await importer.NextAsync();
                Assert.True(session.State.Current!.IsPartlyOld);
                Assert.Equal(2, session.State.Current.Retained.Count);
                asked.Answer(Answer(asked.Generation, broken, App("core is not found")));
                await opening;
            }
            else await ImportAsync(session, asked => Answer(asked.Generation, broken, App("core is not found")));
            JvmModule app = session.State.Current!.Module("app")!;
            Assert.Equal(["core:main"], app.SourceSets[0].CompileClasspath.Select(entry => entry.ModuleRef));
            Assert.Equal("core is not found", app.Problem);
        }
        await ImportAsync(session, asked => Answer(asked.Generation, core, App("another is not found")));
        Assert.Empty(session.State.Current!.Module("app")!.SourceSets[0].CompileClasspath);
        Assert.Empty(session.State.Current.Retained);
    }

    /// <summary>Trust given back before the answer comes does not make the answer to a question asked under the old trust welcome.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrustTakenBackDuringAnEvaluationLeavesNothingOfIt(bool givenAgain)
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked, "trusted"));
        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        WorkspaceTrust.TakeBack(root);
        if (givenAgain) WorkspaceTrust.Trust(root);
        asked.Answer(Answer(asked, "late"));
        Assert.Null(await import);

        Assert.Equal(["trusted"], session.State.Current!.Tasks);
        Assert.Equal(0, Watchers);
        WorkspaceTrust.Trust(root);
        Assert.Equal("trusted", Kept());
        Assert.Equal(["1 started", "1 Succeeded", "2 started", "2 Cancelled"], told);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NothingIsKeptOnceTrustIsTakenBackOrTheFolderClosedAsItIsWritten(bool closed)
    {
        WorkspaceImportSession session = Session();
        session.Replacing = _ =>
        {
            if (closed) session.Dispose();
            else WorkspaceTrust.TakeBack(root);
        };
        Assert.NotNull(await ImportAsync(session, asked => Answer(asked, "one")));
        Assert.Empty(Directory.GetFiles(state));
        Assert.Equal(0, Watchers);
        Assert.Equal(["1 started", "1 Succeeded"], told);
    }

    /// <summary>The import a closed folder leaves is told of as it closes, and nothing after it.</summary>
    [Fact]
    public async Task AFolderClosedDuringItsImportTakesNothingOfItAndTellsNothingMore()
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked, "open"));
        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        importer.Step(asked.Generation);
        session.Dispose();
        string[] atClose = ["1 started", "1 Succeeded", "2 started", "2 step", "2 Cancelled"];
        Assert.Equal(atClose, told);
        Assert.False(session.IsImporting);
        await session.WhenIdleAsync(Cancel);
        importer.Step(asked.Generation);
        asked.Answer(Answer(asked, "closed"));
        Assert.Null(await import);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.RefreshAsync(root, Cancel));

        Assert.Equal(["open"], session.State.Current!.Tasks);
        Assert.Equal("open", Kept());
        Assert.Equal(0, Watchers);
        Assert.Equal(atClose, told);
    }

    [Fact]
    public async Task ASwitchDuringAnImportTakesNothingOfTheOldFolder()
    {
        string next = TestFolders.Create("wayfarer-publish-next-");
        File.WriteAllText(Path.Combine(next, "pom.xml"), "<project/>");
        WorkspaceTrust.Trust(next);
        try
        {
            WorkspaceImportSession session = Session();
            await ImportAsync(session, asked => Answer(asked, "old"));
            Task<WorkspaceSnapshot?> old = session.RefreshAsync(root, Cancel);
            Asked first = await importer.NextAsync();
            Task<WorkspaceSnapshot?> switched = session.RefreshAsync(next, Cancel);
            Asked second = await importer.NextAsync();
            // The old folder is no longer watched, whatever comes of the new one.
            Assert.Equal(0, Watchers);
            second.Answer(Answer(second.Generation, next, [Module(next, "core", "next")]));
            WorkspaceSnapshot? accepted = await switched;
            first.Answer(Answer(first, "old again"));
            Assert.Null(await old);
            Assert.Same(accepted, session.State.Current);
            Assert.Equal(1, Watchers);
            Assert.Null(Kept());
            Assert.Equal("next", WorkspaceModelCache.Read(Cache, next, _ => importer.Settings)!.Snapshot.Tasks.Single());
        }
        finally
        {
            foreach (WorkspaceImportSession session in sessions) session.Dispose();
            WorkspaceTrust.TakeBack(next);
            TestFolders.Delete(next);
        }
    }

    /// <summary>What is kept of an import that failed in part is what was accepted of it: the module it could not read as it was,
    /// with why, and not the one it found gone. It is shown as old, and the project imported.</summary>
    [Fact]
    public async Task AModelThatFailedInPartIsReopenedAsItWasAcceptedAndImportedAgain()
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked.Generation, Module(root, "core", "core1"), Module(root, "gone", "gone1")));
        for (int times = 0; times < 2; times++)
        {
            WorkspaceSnapshot accepted = (await ImportAsync(session, asked => Answer(asked.Generation, Module(root, "core", "", "its POM is wrong", sources: false), Module(root, "api", "api2"))))!;
            Assert.Equal(["core1", "api2"], accepted.Tasks);
            Assert.Equal(["core.Main", "api.Main"], accepted.MainClasses.Select(main => main.ClassName));
        }
        session.Dispose();

        session = Session();
        Task<WorkspaceSnapshot?> opening = session.OpenAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        WorkspaceSnapshot shown = session.State.Current!;
        Assert.True(session.State.IsStale);
        Assert.Equal([("core", "its POM is wrong", 1), ("api", null, 1)], shown.Modules.Select(module => (module.Id, module.Problem, module.SourceSets.Count)));
        Assert.Equal(["core1", "api2"], shown.Tasks);
        asked.Answer(Answer(asked, "core3"));
        await opening;
        Assert.False(session.State.IsStale);
        session.Dispose();

        session = Session();
        Assert.Equal(["core3"], (await session.OpenAsync(root, Cancel))!.Tasks);
        Assert.False(session.State.IsStale);
        Assert.False(importer.IsAsked);
    }

    /// <summary>One whose library was not found is as good as it gets, and may be found the next time.</summary>
    [Fact]
    public async Task AModelWithAModuleNotResolvedIsImportedAgain()
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked.Generation, Module(root, "core", "core1", "no such library")));
        session.Dispose();
        Task<WorkspaceSnapshot?> opening = Session().OpenAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        asked.Answer(Answer(asked, "core2"));
        Assert.Equal(["core2"], (await opening)!.Tasks);
    }

    /// <summary>The modules a Maven POM that does not read had below it are not known to be gone, unless their own files are. Any
    /// other that is no longer there was taken out.</summary>
    [Fact]
    public void ThePomThatDoesNotReadTakesNoModuleOfItsOwnWithIt()
    {
        string[] names = ["parent", "parent/child", "parent/deleted", "leaf", "removed"];
        foreach (string name in names.Where(name => name != "parent/deleted")) TestFiles(name);
        HostBuildTarget Of(string name) => Module(root, name, name, sources: name != "parent");
        WorkspaceSnapshot last = Answer(1, [.. names.Select(Of), Module(root, "user", "user")]).Snapshot;
        HostBuildTarget broken = Of("parent") with { Problem = "not XML" };
        for (int times = 2; times < 5; times++)
        {
            last = Answer(times, broken, Of("leaf")).Snapshot.KeepingWhatFailed(last);
            Assert.Equal(["parent", "leaf", "parent/child"], last.Modules.Select(module => module.Id));
            Assert.Equal("not XML", last.Module("parent/child")!.Problem);
            Assert.Equal([last.Module("parent/child")!.Key], last.Retained);
            Assert.Contains("parent/child", last.Tasks);
        }
        Assert.Equal(["parent", "leaf"], Answer(5, Of("parent"), Of("leaf")).Snapshot.KeepingWhatFailed(last).Modules.Select(module => module.Id));
        // One with sources lists none.
        Assert.Equal(["parent", "leaf"], Answer(5, Of("parent"), Of("leaf") with { SourceSets = [], Problem = "not XML" }).Snapshot.KeepingWhatFailed(last).Modules.Select(module => module.Id));

        void TestFiles(string name)
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            File.WriteAllText(Path.Combine(root, name, "pom.xml"), "<project/>");
        }
    }

    [Fact]
    public async Task AModelAskedForWithOtherSettingsIsShownOldAndImportedAgain()
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked, "before"));
        session.Dispose();
        Assert.Equal(["before"], (await Session().OpenAsync(root, Cancel))!.Tasks);
        Assert.False(importer.IsAsked);

        importer.Settings = "another JDK";
        session = Session();
        Task<WorkspaceSnapshot?> opening = session.OpenAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        Assert.Equal(["before"], session.State.Current!.Tasks);
        Assert.True(session.State.IsStale);
        asked.Answer(Answer(asked, "after"));
        Assert.Equal(["after"], (await opening)!.Tasks);
        Assert.Equal("after", Kept());
    }

    [Fact]
    public async Task AModelThatCannotBeKeptIsTheWorkspacesAllTheSame()
    {
        string file = Path.Combine(state, "file");
        File.WriteAllText(file, "");
        WorkspaceImportSession session = Session(Path.Combine(file, WorkspaceModelCache.FileName));
        WorkspaceSnapshot? accepted = await ImportAsync(session, asked => Answer(asked, "one"));
        Assert.NotNull(accepted);
        Assert.Same(accepted, session.State.Current);
        Assert.False(session.State.IsStale);
        Assert.Equal(1, Watchers);
        Assert.Equal(["1 started", "1 Succeeded"], told);
    }

    [Fact]
    public async Task OneWatcherIsHadHoweverManyImportsAndNoneOnceClosed()
    {
        WorkspaceImportSession session = Session();
        for (int i = 0; i < 5; i++)
        {
            await ImportAsync(session, asked => Answer(asked, "task"));
            Assert.Equal(1, Watchers);
        }
        Assert.Equal(5, watchers.Count);
        File.AppendAllText(Pom, "<!-- changed -->");
        await Wait.UntilAsync(() => told.Contains("inputs"));
        session.Dispose();
        Assert.Equal(0, Watchers);
    }

    /// <summary>What a write left as its process died is taken away; one that may be another process's now is not, nor any other file.</summary>
    [Fact]
    public async Task ATemporaryFileLongLeftIsTakenAway()
    {
        string old = Path.Combine(state, "a.workspace-model.tmp"), older = Cache + ".tmp", now = Path.Combine(state, "b.workspace-model.tmp"), others = Path.Combine(state, "c.tmp");
        foreach (string file in new[] { old, older, now, others }) File.WriteAllText(file, "");
        foreach (string file in new[] { old, older, others }) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        await ImportAsync(Session(), asked => Answer(asked, "one"));
        Assert.Equal([now, others, Cache], Directory.GetFiles(state).Order(StringComparer.Ordinal));
    }

    /// <summary>A cache that has another name as well is given up to the new file, the other name keeping what it had, and a link to
    /// something else named as a write's left-over is not a write's.</summary>
    [Fact]
    public async Task ACacheIsReplacedWhateverElseItIsCalledAndNoLinkIsTakenAway()
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked, "one"));
        string other = Path.Combine(state, "other"), link = Path.Combine(state, "a.workspace-model.tmp");
        string before = File.ReadAllText(Cache);
        Assert.True(OperatingSystem.IsWindows() ? CreateHardLinkW(other, Cache, 0) : HardLink(Cache, other) == 0);
        bool linked = true;
        try
        {
            File.CreateSymbolicLink(link, other);
            File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-2));
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            // Without developer mode Windows lets only an administrator make one.
            linked = false;
        }
        session.Replacing = snapshot => { if (snapshot.Generation == 2) throw new IOException("not to be put in place"); };
        await ImportAsync(session, asked => Answer(asked, "two"));
        Assert.Equal(before, File.ReadAllText(Cache));
        await ImportAsync(session, asked => Answer(asked, "three"));
        Assert.Equal("three", Kept());
        Assert.Equal(before, File.ReadAllText(other));
        Assert.Equal(linked, new FileInfo(link).LinkTarget is not null);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string name, string existing, nint security);

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link", CharSet = System.Runtime.InteropServices.CharSet.Ansi)]
    private static extern int HardLink(string existing, string name);

    [Fact]
    public void WhatIsNoModelOfTheFolderIsNoCache()
    {
        WorkspaceCandidate answer = Answer(1, Module(root, "core", "one"));
        WorkspaceModelCache.Write(Cache, answer.Payload!);
        string kept = File.ReadAllText(Cache);
        Assert.Equal("one", Kept());
        foreach (Action<JsonNode> change in new Action<JsonNode>[]
        {
            node => node["version"] = WorkspaceModelCache.Version - 1,
            node => node["version"] = WorkspaceModelCache.Version + 1,
            node => node["result"]!["root"] = state,
            node => node["result"]!["root"] = "",
            node => node["result"]!["root"] = "a\0b",
            node => node["result"]!["targets"]![0] = null,
            node => node["result"]!["targets"]![0]!["sourceSets"]![0]!["sources"]![0] = null,
            node => node["result"]!["targets"]![0]!["baseDirectory"] = "a\0b",
            node => node["result"]!["targets"]![0]!["baseDirectory"] = null,
            node => node["result"]!["targets"]![0]!["sourceSets"]![0]!["sources"]![0]!["uri"] = "",
            node => node["result"]!["targets"]![0]!["sourceSets"]![0]!["outputs"] = new JsonArray("a\0b"),
            node => node["result"]!["targets"]![0]!["sourceSets"]![0]!["languages"] = new JsonArray(new JsonObject { ["language"] = "groovy", ["folders"] = new JsonArray("") }),
            node => node["result"]!["targets"]![0]!["sourceSets"]![0]!["compiler"] = new JsonObject { ["generated"] = "a\0b" },
            node => node["result"]!["targets"]![0]!["sourceSets"]![0]!["compiler"] = new JsonObject { ["arguments"] = new JsonArray("-s", "a\0b") },
            node => node["result"]!["targets"]![0]!["sourceSets"]![0]!["dependencyModules"] = new JsonObject { ["compile"] = new JsonArray(new JsonObject { ["path"] = "" }) },
            node => node["result"]!["buildInputs"]![0] = null,
            node => node["result"]!["buildInputs"]![0]!["path"] = "",
        })
        {
            JsonNode node = JsonNode.Parse(kept)!;
            change(node);
            File.WriteAllText(Cache, node.ToJsonString());
            Assert.Null(Kept());
        }
        foreach (string text in new[] { "", "null", "[]", "{", kept[..(kept.Length / 2)], kept + "}", "\0\0\0" })
        {
            File.WriteAllText(Cache, text);
            Assert.Null(Kept());
        }
        File.WriteAllText(Cache, kept);
        Assert.NotNull(WorkspaceModelCache.Read(Cache, root, _ => importer.Settings, longest: new FileInfo(Cache).Length));
        Assert.Null(WorkspaceModelCache.Read(Cache, root, _ => importer.Settings, longest: new FileInfo(Cache).Length - 1));
        File.Delete(Cache);
        Directory.CreateDirectory(Cache);
        Assert.Null(Kept());
    }

    /// <summary>What is taken for a secret among a compiler's arguments, and what is not. A model that lacks one is imported again
    /// rather than used without it.</summary>
    [Theory]
    [InlineData(true, "-Adb.password=hunter2")]
    [InlineData(true, "-AapiKey=hunter2")]
    [InlineData(true, "-J-Dstore.passphrase=hunter2")]
    [InlineData(true, "-Xplugin:Gen verbose=true clientSecret=hunter2")]
    [InlineData(true, "-Arepo=https://me:hunter2@host/x")]
    [InlineData(true, "-Arepo=https://me:hunt@er2@host/x")]
    [InlineData(true, "--module-path", "https://me:hunter2@host/x")]
    [InlineData(true, "-Alicense=ghp_16C7e42F292c6912E7710c838347Ae178B4a")]
    [InlineData(true, "-Alicense=3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData(true, "-Alicense=9e107d9d372bb6826bd81d3542a419d6")]
    [InlineData(true, "--unknown", "ghp_16C7e42F292c6912E7710c838347Ae178B4a")]
    [InlineData(true, "--unknown-token", "hunter2")]
    [InlineData(false, "-Amapstruct.verbose=true")]
    [InlineData(false, "-Aauthor=someone")]
    [InlineData(false, "-Agroup=com.example.payments.integration.v2")]
    [InlineData(false, "-Aout=/home/me/token/9e107d9d372bb6826bd81d3542a419d6")]
    [InlineData(false, "-parameters")]
    [InlineData(false, "-Xlint:all")]
    [InlineData(false, "--module-path", "/lib/token.jar")]
    [InlineData(false, "-processor", "com.example.PasswordProcessor")]
    [InlineData(false, "--add-exports=jdk.compiler/com.sun.tools.javac.api=ALL-UNNAMED")]
    // The limit of the rule: a short secret under a name that does not say so is kept.
    [InlineData(false, "-Alicense=hunter2")]
    public async Task ASecretArgumentIsNotKept(bool secret, params string[] arguments)
    {
        await ImportAsync(Session(), asked => Answer(asked.Generation, Module(root, "core", "one", arguments: ["-Amapstruct.verbose=true", .. arguments])));
        string kept = File.ReadAllText(Cache);
        string[] left = [.. JsonNode.Parse(kept)!["result"]!["targets"]![0]!["sourceSets"]![0]!["compiler"]!["arguments"]!.AsArray().Select(argument => argument!.GetValue<string>())];
        Assert.Equal("-Amapstruct.verbose=true", left[0]);
        if (secret) Assert.DoesNotContain(arguments[^1], left);
        else Assert.Equal(arguments, left[1..]);
        Assert.Equal(!secret, WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)!.Current);
    }

    /// <summary>A repository's address is told and kept without its user and password.</summary>
    [Fact]
    public async Task NoFailureSaysTheUserOfAnAddress()
    {
        const string Raw = "Could not get https://me:hunt@er2@host/lib.pom, nor http://me@other/lib.pom", Said = "Could not get https://host/lib.pom, nor http://other/lib.pom";
        List<ImportEnding> ended = [];
        WorkspaceImportSession session = Session();
        session.Ended += ended.Add;
        WorkspaceSnapshot accepted = (await ImportAsync(session, asked => Answer(asked.Generation, Module(root, "core", "one", Raw))))!;
        Assert.Equal(Said, accepted.Modules[0].Problem);
        Assert.DoesNotContain("hunt", File.ReadAllText(Cache), StringComparison.Ordinal);
        foreach (Exception raised in new Exception[] { new ProjectHostFailed(Raw), new InvalidOperationException(Raw) })
        {
            Task<WorkspaceSnapshot?> failing = session.RefreshAsync(root, Cancel);
            (await importer.NextAsync()).Fail(raised);
            Exception thrown = await Assert.ThrowsAnyAsync<Exception>(() => failing);
            Assert.Equal(Said, ended[^1].Reason);
            if (thrown is ProjectHostFailed) Assert.Equal(Said, thrown.Message);
        }
    }

    /// <summary>An evaluation asked for: its answer is given when the test gives it.</summary>
    private sealed class Asked(long generation)
    {
        private readonly TaskCompletionSource<WorkspaceCandidate> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long Generation { get; } = generation;

        public Task<WorkspaceCandidate> Given => answer.Task;

        public void Answer(WorkspaceCandidate candidate) => answer.SetResult(candidate);

        public void Fail(Exception failure) => answer.SetException(failure);
    }

    private sealed class Steered : IWorkspaceImporter, IImportReporter
    {
        private readonly Channel<Asked> asked = Channel.CreateUnbounded<Asked>();

        public string Settings { get; set; } = "these settings";

        public bool IsAsked => asked.Reader.Count > 0;

        public Asked? TryNext() => asked.Reader.TryRead(out Asked? next) ? next : null;

        public event Action<ImportStep>? Stepped;

        public event Action<ImportOutput>? Printed;

        public Task<Asked> NextAsync() => asked.Reader.ReadAsync(Cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale);

        public void Step(long generation)
        {
            Stepped?.Invoke(new(generation, "Configuring"));
            Printed?.Invoke(new(generation, "a line"));
        }

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            Asked asking = new(generation);
            asked.Writer.TryWrite(asking);
            return asking.Given;
        }

        /// <summary>Run as a kept model is read.</summary>
        public Action? Reading { get; set; }

        public string SettingsOf(string workspaceRoot, JvmBuildSystem system)
        {
            Reading?.Invoke();
            return Settings;
        }
    }
}
