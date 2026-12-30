using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Several owners in one opened folder: what becomes of each one's evaluation, in whatever order evaluations, an unlink, a revoked
/// trust and a close come. The importers answer when the test says, and heed no cancellation. No build tool runs.</summary>
public sealed partial class LinkedWorkspaceTests : IAsyncLifetime
{
    private static readonly HostJvm Java = new("/jdk", "24", 24, null);
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30) * TestRun.TimeScale;
    /// <summary>How much sooner than its time a limit may end, as Stopwatch has it: the runtime's timers go by a clock of steps, 15.6 ms on Windows.</summary>
    private static readonly TimeSpan TimerStep = TimeSpan.FromMilliseconds(16);

    private readonly string root = TestFolders.Create("linked-workspace-");
    private readonly string state = TestFolders.Create("linked-workspace-state-");
    private readonly ConcurrentQueue<BuildInputWatcher> watchers = [];
    private readonly ConcurrentQueue<WorkspaceImportSession> sessions = [];
    private readonly ConcurrentQueue<string> said = [];
    private readonly Steered steered = new();
    private readonly List<LinkedImports> opened = [];
    /// <summary>Of how many owners evaluations may have run at once by the test's end.</summary>
    private int mostOwners = 1;

    public ValueTask InitializeAsync()
    {
        foreach (string folder in new[] { root, In("a"), In("b") })
        {
            Put(folder, "pom.xml");
        }
        WorkspaceTrust.Trust(root);
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (LinkedImports imports in opened) await imports.DisposeAsync();
        Assert.InRange(steered.MostOwners, 0, mostOwners);
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private int Watchers => watchers.Count(watcher => !watcher.IsDisposed);

    private string[] Caches => [.. Directory.EnumerateFiles(state, LinkedImports.CachePrefix + "*").Order(StringComparer.Ordinal)];

    /// <summary>A file put whole, as one change: written in place it is empty for a moment, which is a change of its own to a watcher this quick.</summary>
    private static void Put(string folder, string file, string text = "<project/>")
    {
        Directory.CreateDirectory(folder);
        AtomicFile.Write(Path.Combine(folder, file), Encoding.UTF8.GetBytes(text));
    }

    private LinkedImports Imports(TimeSpan? patience = null)
    {
        LinkedImports imports = new(root, () => new Asking(steered), Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1), patience) { Made = session => { session.Watching = watchers.Enqueue; sessions.Enqueue(session); } };
        imports.Said += said.Enqueue;
        opened.Add(imports);
        return imports;
    }

    /// <summary>An answer for a folder, by the build file it has, with a module <c>core</c> and further builds.</summary>
    internal static WorkspaceCandidate Answer(Asked asked, string task = "one", string[]? builds = null, string file = "pom.xml", params string[] modules)
    {
        string folder = LinkAdmission.Folder(asked.Root);
        FileInfo input = new(Path.Combine(folder, file));
        HostBuildTarget Target(string name) => new(name, ":", name + "/pom.xml", name, Path.Combine(folder, name), null, null, null,
            [new HostSourceSet(name + ":main", "main", "main", false, [new(Path.Combine(folder, name, "src"), "java", false)], null, null, null)], [task], [], null, null, null);
        HostWorkspaceResult result = new(asked.Generation, folder, file == "pom.xml" ? "maven" : file.EndsWith(".iml", StringComparison.Ordinal) ? "idea" : "gradle", input.FullName, null,
            [new(":", folder), .. (builds ?? []).Select((build, at) => new HostBuild(":b" + at, build))], [.. (modules.Length == 0 ? ["core"] : modules).Select(Target)],
            [new(input.FullName, new DateTimeOffset(input.LastWriteTimeUtc).ToUnixTimeMilliseconds(), input.Length)], null);
        return new(HostModel.ToSnapshot(result, Java), new(result, Java, string.Empty, []));
    }

    private async Task<Asked> NextAsync(string folder)
    {
        Asked asked = await steered.NextAsync();
        Assert.True(PathNames.Same(LinkAdmission.Folder(folder), LinkAdmission.Folder(asked.Root)), $"{asked.Root} was asked for, not {folder}");
        return asked;
    }

    private async Task OpenAsync(LinkedImports imports)
    {
        Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
        Asked asked = await NextAsync(root);
        asked.Answer(Answer(asked));
        Assert.NotNull(await opening.WaitAsync(Soon, Cancel));
    }

    private static WorkspaceSlice? Slice(LinkedImports imports, string folder) =>
        imports.View.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, LinkAdmission.Folder(folder)));

    private static Task UntilAsync(Func<bool> what, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(what))] string said = "") => Wait.UntilAsync(what, said);

    private static KeptLink Kept(LinkedImports imports, string folder) => imports.Links.Single(link => PathNames.Same(link.Build!.Root, LinkAdmission.Folder(folder)));

    private async Task LinkAsync(LinkedImports imports, string folder, Func<Asked, WorkspaceCandidate>? answer = null)
    {
        Assert.Null((await imports.LinkAsync(folder, null, Cancel)).Refusal?.Reason);
        Asked asked = await NextAsync(folder);
        asked.Answer((answer ?? (one => Answer(one)))(asked));
        await UntilAsync(() => Slice(imports, folder) is not null);
    }

    /// <summary>Opened, with a and b linked, each with a model.</summary>
    private async Task<LinkedImports> LinkedAsync(TimeSpan? patience = null)
    {
        LinkedImports imports = Imports(patience);
        await OpenAsync(imports);
        await LinkAsync(imports, In("a"));
        await LinkAsync(imports, In("b"));
        // Each write ends after its merge.
        await UntilAsync(() => Caches.Length == 2);
        return imports;
    }

    [Fact]
    public async Task AChangeOfOneOwnerLeavesTheOthersTheVeryObjectsTheyWere()
    {
        LinkedImports imports = await LinkedAsync();
        LinkedWorkspace before = imports.View;
        Assert.Equal([root, In("a"), In("b")], before.Slices.Select(slice => slice.Snapshot!.Root), PathNames.Comparer);
        Assert.All(before.Slices, slice => Assert.Equal(SliceState.Current, slice.Health.State));
        Assert.Equal([1L, 2L, 3L], before.Slices.Select(slice => slice.Health.LastSuccess));
        Assert.Same(imports.Snapshot, before.Slices[0].Snapshot);
        // Two modules of one name are two.
        Assert.Equal(3, before.Slices.Select(slice => Assert.Single(slice.Snapshot!.Modules).Key).Distinct().Count());

        Put(In("a"), "pom.xml", "<project><!-- changed --></project>");
        Asked asked = await NextAsync(In("a"));
        Assert.Same(before, imports.View);
        asked.Answer(Answer(asked, "two"));
        await UntilAsync(() => !ReferenceEquals(before, imports.View));

        LinkedWorkspace after = imports.View;
        Assert.Equal(before.Revision + 1, after.Revision);
        Assert.Equal(["two"], after.Slices[1].Snapshot!.Tasks);
        Assert.Same(before.Slices[0], after.Slices[0]);
        Assert.Same(before.Slices[2], after.Slices[2]);
        Assert.False(steered.IsAsked);
    }

    /// <summary>A link that was never imported has no slice, and is linked all the same: a selection is told so, and none is taken for another owner's meanwhile.</summary>
    [Fact]
    public async Task ALinkIsKnownBeforeItsFirstImportEnds()
    {
        LinkedImports imports = Imports();
        await OpenAsync(imports);
        LinkedWorkspace before = imports.View;
        Assert.Empty(before.Links);
        Assert.Equal(OwnerAnswer.Found, SelectionOwners.OfModule(before, null, "core").Answer);
        Assert.Null((await imports.LinkAsync(In("a"), null, Cancel)).Refusal?.Reason);
        Asked asked = await NextAsync(In("a"));
        JvmOwnerKey a = Assert.Single(imports.View.Links);
        Assert.Null(Slice(imports, In("a")));
        Assert.Equal(before.Revision, imports.View.Revision);
        Assert.Equal((OwnerAnswer.NoModel, "The build in a is still being imported, so 'core' cannot be run yet."), (SelectionOwners.OfModule(imports.View, a, "core").Answer, SelectionOwners.OfModule(imports.View, a, "core").WhyNot));
        Assert.Equal(OwnerAnswer.Ambiguous, SelectionOwners.OfModule(imports.View, null, "core").Answer);

        asked.Answer(Answer(asked));
        await UntilAsync(() => Slice(imports, In("a")) is not null);
        Assert.Same(Slice(imports, In("a")), SelectionOwners.OfModule(imports.View, a, "core").Slice);
        // The model's own keys name the owner the slice has.
        Assert.True(SelectionOwners.Same(a, Assert.Single(Slice(imports, In("a"))!.Snapshot!.Modules).Key.Build.Owner));
        Assert.Null(await imports.UnlinkAsync(Kept(imports, In("a")), Cancel));
        Assert.Empty(imports.View.Links);
        Assert.Equal(OwnerAnswer.Unlinked, SelectionOwners.OfModule(imports.View, a, "core").Answer);
        Assert.Equal(OwnerAnswer.Found, SelectionOwners.OfModule(imports.View, null, "core").Answer);
    }

    [Fact]
    public async Task NoTwoOwnersAreEvaluatedAtOnceAndTheOpenedOneGoesFirst()
    {
        LinkedImports imports = await LinkedAsync();
        Task a = imports.ReloadAsync(Kept(imports, In("a")), Cancel);
        Asked first = await NextAsync(In("a"));
        Task b = imports.ReloadAsync(Kept(imports, In("b")), Cancel);
        await UntilAsync(() => said.Count(line => line.StartsWith("Importing ", StringComparison.Ordinal)) == 4);
        Task<WorkspaceSnapshot?> own = imports.ImportAsync(Cancel);
        Assert.True(imports.Own.IsImporting);
        Assert.False(steered.IsAsked);

        // A newer import of the owner whose turn it is waits for nobody. The one it took the place of has the turn until it ends.
        Task newer = imports.ReloadAsync(Kept(imports, In("a")), Cancel);
        Asked second = await NextAsync(In("a"));
        second.Answer(Answer(second, "newer"));
        await newer.WaitAsync(Soon, Cancel);
        Assert.False(steered.IsAsked);
        first.Answer(Answer(first, "older"));
        await a.WaitAsync(Soon, Cancel);
        Asked root1 = await NextAsync(root);
        Assert.False(steered.IsAsked);
        root1.Answer(Answer(root1, "own"));
        await own.WaitAsync(Soon, Cancel);
        Asked last = await NextAsync(In("b"));
        last.Answer(Answer(last, "last"));
        await b.WaitAsync(Soon, Cancel);
        Assert.Equal(["own", "newer", "last"], imports.View.Slices.Select(slice => slice.Snapshot!.Tasks.Single()));
    }

    /// <summary>A cancelled evaluation goes on for as long as its build tool does, and its session may be over before it.</summary>
    [Fact]
    public async Task TheTurnIsTheOwnersUntilTheEvaluationItCancelledHasEnded()
    {
        ImportTurns turns = new();
        ImportTurns.Party a = new(turns, first: false), b = new(turns, first: false);
        TurnedImporter importer = new(new Asking(steered), a, new(Timeout.InfiniteTimeSpan, _ => { }, Cancel));
        using CancellationTokenSource stop = new();
        a.Want(1);
        Task evaluating = importer.EvaluateAsync(root, 1, stop.Token);
        Asked asked = await NextAsync(root);
        b.Want(1);
        await stop.CancelAsync();
        a.End(1);
        Assert.False(b.Turn.IsCompleted);
        asked.Answer(Answer(asked));
        await evaluating.WaitAsync(Soon, Cancel);
        Assert.True(b.Turn.IsCompleted);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("unlink")]
    public async Task TheNextOwnerBeginsOnceACancelledEvaluationHasEnded(string how)
    {
        LinkedImports imports = await LinkedAsync();
        KeptLink kept = Kept(imports, In("a"));
        using CancellationTokenSource stop = new();
        Task a = imports.ReloadAsync(kept, stop.Token);
        Asked first = await NextAsync(In("a"));
        Task b = imports.ReloadAsync(Kept(imports, In("b")), Cancel);
        await UntilAsync(() => said.Count(line => line.StartsWith("Importing ", StringComparison.Ordinal)) == 4);
        if (how == "cancel") await stop.CancelAsync();
        else Assert.Null(await imports.UnlinkAsync(kept, Cancel).WaitAsync(Soon, Cancel));
        Assert.False(steered.IsAsked);
        first.Answer(Answer(first, "late"));
        await Record.ExceptionAsync(() => a.WaitAsync(Soon, Cancel));
        Asked second = await NextAsync(In("b"));
        second.Answer(Answer(second, "two"));
        await b.WaitAsync(Soon, Cancel);
        Assert.Equal(["two"], Slice(imports, In("b"))!.Snapshot!.Tasks);
        Assert.NotEqual("late", Slice(imports, In("a"))?.Snapshot?.Tasks.Single());
        Assert.DoesNotContain(said, line => line.Contains("did not end", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnEvaluationThatNeverEndsHoldsTheOthersUpNoLongerThanTheLimit()
    {
        mostOwners = 2;
        LinkedImports imports = await LinkedAsync(TimeSpan.FromMilliseconds(20));
        WorkspaceSlice before = Slice(imports, In("a"))!;
        using CancellationTokenSource stop = new();
        Task a = imports.ReloadAsync(Kept(imports, In("a")), stop.Token);
        Asked hung = await NextAsync(In("a"));
        Task b = imports.ReloadAsync(Kept(imports, In("b")), Cancel);
        await stop.CancelAsync();
        Asked second = await NextAsync(In("b"));
        await UntilAsync(() => Slice(imports, In("a"))!.Health.State == SliceState.Stale);
        const string why = "Its import was cancelled and did not end within 0.02 s. Other builds are read meanwhile.";
        Assert.Equal(why, Slice(imports, In("a"))!.Health.Reason);
        Assert.Same(before.Snapshot, Slice(imports, In("a"))!.Snapshot);
        await UntilAsync(() => said.Any(line => line.Contains("did not end", StringComparison.Ordinal)));
        Assert.Single(said, line => line == $"{LinkAdmission.Folder(In("a"))} (generation 2): {why}");
        second.Answer(Answer(second, "two"));
        await b.WaitAsync(Soon, Cancel);
        Assert.False(a.IsCompleted);
        hung.Answer(Answer(hung, "late"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a.WaitAsync(Soon, Cancel));
        Assert.Same(before.Snapshot, Slice(imports, In("a"))!.Snapshot);

        // It takes its turn again as any other.
        Task again = imports.ReloadAsync(Kept(imports, In("a")), Cancel);
        Asked next = await NextAsync(In("a"));
        next.Answer(Answer(next, "again"));
        await again.WaitAsync(Soon, Cancel);
        Assert.Equal((SliceState.Current, "again"), (Slice(imports, In("a"))!.Health.State, Slice(imports, In("a"))!.Snapshot!.Tasks.Single()));
    }

    /// <summary>The place an open keeps for the folder's own build goes with the import it began: a root that never answers holds the links up for the limit, and no less.</summary>
    [Fact]
    public async Task AColdOpenThatNeverEndsHoldsTheLinksUpNoLongerThanTheLimit()
    {
        mostOwners = 2;
        await (await LinkedAsync()).DisposeAsync();
        foreach (string kept in Directory.GetFiles(state).Where(file => Path.GetFileName(file) != LinkedBuildRegistry.FileName)) File.Delete(kept);
        said.Clear();
        TimeSpan limit = TimeSpan.FromMilliseconds(300);
        LinkedImports imports = Imports(limit);
        using CancellationTokenSource stop = new();
        Task<WorkspaceSnapshot?> opening = imports.OpenAsync(stop.Token);
        Asked hung = await NextAsync(root);
        await UntilAsync(() => said.Count(line => line.StartsWith("Importing ", StringComparison.Ordinal)) == 2);
        Assert.False(steered.IsAsked);
        long cancelled = System.Diagnostics.Stopwatch.GetTimestamp();
        await stop.CancelAsync();
        Asked a = await NextAsync(In("a"));
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(cancelled) >= limit - TimerStep, "the links did not wait");
        a.Answer(Answer(a));
        Asked b = await NextAsync(In("b"));
        b.Answer(Answer(b));
        await UntilAsync(() => Slice(imports, In("b"))?.Health.State == SliceState.Current);
        Assert.False(opening.IsCompleted);
        hung.Answer(Answer(hung, "late"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(Soon, Cancel));
        Assert.Null(imports.Snapshot);
    }

    /// <summary>An import that ended is heard of after a newer one ended too: what the newer said of the model stands.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatAnOlderImportSaysLateLeavesTheNewersWord(bool olderSucceeds)
    {
        WorkspaceImportSession? session = null;
        LinkedImports imports = Imports();
        imports.Made = made => session = made;
        await OpenAsync(imports);
        await LinkAsync(imports, In("a"));
        using ManualResetEventSlim late = new(), tell = new();
        session!.Ending = ending =>
        {
            if (ending.Generation != 2) return;
            late.Set();
            tell.Wait(Soon);
        };
        Task older = imports.ReloadAsync(Kept(imports, In("a")), Cancel);
        Asked second = await NextAsync(In("a"));
        if (olderSucceeds) second.Answer(Answer(second, "two"));
        else second.Fail(new InvalidOperationException("the older failed"));
        await UntilAsync(() => late.IsSet);
        Task newer = imports.ReloadAsync(Kept(imports, In("a")), Cancel);
        Asked third = await NextAsync(In("a"));
        if (olderSucceeds) third.Fail(new InvalidOperationException("the newer failed"));
        else third.Answer(Answer(third, "three"));
        await newer.WaitAsync(Soon, Cancel);
        (SliceState, string?, string) wanted = olderSucceeds ? (SliceState.Stale, "the newer failed", "two") : (SliceState.Current, null, "three");
        (SliceState, string?, string) Shown() => (Slice(imports, In("a"))!.Health.State, Slice(imports, In("a"))!.Health.Reason, Slice(imports, In("a"))!.Snapshot!.Tasks.Single());
        Assert.Equal(wanted, Shown());
        tell.Set();
        await older.WaitAsync(Soon, Cancel);
        Assert.Equal(wanted, Shown());
    }

    /// <summary>Whoever hears of links may fail, or wait for a thread that has to do with the very session: turns are given on, and it is told in order.</summary>
    [Theory]
    [InlineData("throws")]
    [InlineData("waits")]
    public async Task WhoeverHearsOfLinksStopsNoneOfThem(string how)
    {
        WorkspaceImportSession? session = null;
        ConcurrentQueue<bool> waited = [];
        LinkedImports imports = Imports();
        imports.Made = made => session ??= made;
        imports.Said += line =>
        {
            if (how == "throws") throw new InvalidOperationException("the log is full");
            if (!line.StartsWith("Importing ", StringComparison.Ordinal) && waited.IsEmpty) waited.Enqueue(Task.Run(session!.Dispose).Wait(Soon));
        };
        await OpenAsync(imports);
        Assert.Null((await imports.LinkAsync(In("a"), null, Cancel)).Refusal);
        Asked a = await NextAsync(In("a"));
        Assert.Null((await imports.LinkAsync(In("b"), null, Cancel)).Refusal);
        a.Answer(Answer(a));
        if (how == "waits") await UntilAsync(() => !waited.IsEmpty);
        Asked b = await NextAsync(In("b"));
        b.Answer(Answer(b));
        await UntilAsync(() => Slice(imports, In("b"))?.Health.State == SliceState.Current);
        Task reloading = imports.ReloadAsync(Kept(imports, In("b")), Cancel);
        b = await NextAsync(In("b"));
        await using CancellationTokenRegistration heeded = b.Stopped.Register(() => b.Fail(new OperationCanceledException()));
        await imports.DisposeAsync().AsTask().WaitAsync(Soon, Cancel);
        await reloading.WaitAsync(Soon, Cancel);
        Assert.All(waited, Assert.True);
        string[] ofB = [.. said.Where(line => line.Contains(LinkAdmission.Folder(In("b")), StringComparison.Ordinal))];
        Assert.Equal(4, ofB.Length);
        Assert.StartsWith("Importing ", ofB[0], StringComparison.Ordinal);
        Assert.StartsWith("Importing ", ofB[2], StringComparison.Ordinal);
        Assert.EndsWith(": the folder was closed.", ofB[3], StringComparison.Ordinal);
    }

    /// <summary>A folder with a link is closed once what was evaluated has stopped, or the time for it is up, and the caller is not kept. One without closes at once.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ACloseWaitsForTheEvaluationOfAFolderWithLinks(bool linked, bool stops)
    {
        LinkedImports imports = linked ? await LinkedAsync() : Imports();
        if (!linked) await OpenAsync(imports);
        if (!stops) imports.ClosesWithin = linked ? TimeSpan.FromMilliseconds(300) : Soon * 2;
        Task running = linked ? imports.ReloadAsync(Kept(imports, In("a")), Cancel) : imports.ImportAsync(Cancel);
        Asked asked = await NextAsync(linked ? In("a") : root);
        long asking = System.Diagnostics.Stopwatch.GetTimestamp();
        Task closing = imports.DisposeAsync().AsTask();
        await UntilAsync(() => asked.Stopped.IsCancellationRequested);
        if (stops)
        {
            Assert.False(SpinWait.SpinUntil(() => closing.IsCompleted, TimeSpan.FromMilliseconds(300)));
            Assert.True(ProjectHosts.IsLeased(In("a")));
            asked.Answer(Answer(asked, "late"));
        }
        await closing.WaitAsync(Soon, Cancel);
        if (linked && !stops) Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(asking) >= imports.ClosesWithin - TimerStep);
        Assert.Equal(linked && !stops ? 1 : 0, said.Count(line => line.Contains("did not stop as the folder was closed", StringComparison.Ordinal)));
        Assert.False(ProjectHosts.IsLeased(In("a")));
        int lines = said.Count;
        if (!stops) asked.Answer(Answer(asked, "late"));
        await Task.WhenAny(running).WaitAsync(Soon, Cancel);
        Assert.Equal(lines, said.Count);
    }

    /// <summary>Stop, and a close, are of every owner: one that waits does not begin as the one before it ends.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatWaitsAsAllIsCancelledIsNotEvaluated(bool close)
    {
        LinkedImports imports = await LinkedAsync();
        Task<WorkspaceSnapshot?> own = imports.ImportAsync(Cancel);
        Asked asked = await NextAsync(root);
        Task a = imports.ReloadAsync(Kept(imports, In("a")), Cancel), b = imports.ReloadAsync(Kept(imports, In("b")), Cancel);
        await UntilAsync(() => said.Count(line => line.StartsWith("Importing ", StringComparison.Ordinal)) == 4);
        string[] caches = [.. Caches.Select(File.ReadAllText)];
        // The one evaluated ends at once, and time is given to whoever would begin then.
        using CancellationTokenRegistration heeded = asked.Stopped.Register(() =>
        {
            asked.Fail(new OperationCanceledException());
            SpinWait.SpinUntil(() => steered.IsAsked, TimeSpan.FromMilliseconds(100));
        });
        if (close)
        {
            Task closing = imports.DisposeAsync().AsTask(), again = imports.DisposeAsync().AsTask();
            await closing.WaitAsync(Soon, Cancel);
            Assert.True(again.IsCompletedSuccessfully);
            Assert.Equal(0, Watchers);
            Assert.All(new[] { root, In("a"), In("b") }, held => Assert.False(ProjectHosts.IsLeased(held)));
        }
        else
        {
            await imports.CancelAsync("Stop was pressed").WaitAsync(Soon, Cancel);
        }
        await Task.WhenAll(a, b).WaitAsync(Soon, Cancel);
        Assert.Null(await own.WaitAsync(Soon, Cancel));
        Assert.False(steered.IsAsked);
        Assert.Equal(caches, Caches.Select(File.ReadAllText));
        await UntilAsync(() => said.Count(line => line.EndsWith(": the folder was closed.", StringComparison.Ordinal) || line.EndsWith(": Stop was pressed.", StringComparison.Ordinal)) >= 2);
        Assert.Equal(2, said.Count(line => line.EndsWith(close ? ": the folder was closed." : ": Stop was pressed.", StringComparison.Ordinal)));
        if (close) return;
        Assert.Equal((SliceState.Stale, "Stop was pressed"), (Slice(imports, In("b"))!.Health.State, Slice(imports, In("b"))!.Health.Reason));

        Task next = imports.ReloadAsync(Kept(imports, In("b")), Cancel);
        asked = await NextAsync(In("b"));
        asked.Answer(Answer(asked, "two"));
        await next.WaitAsync(Soon, Cancel);
        Assert.Equal(SliceState.Current, Slice(imports, In("b"))!.Health.State);
    }

    /// <summary>A link that came to start at other files more than once while the folder was closed leaves a file nobody knows the key of.</summary>
    [Theory]
    [InlineData("read", true)]
    [InlineData("damaged", false)]
    [InlineData("another version", false)]
    [InlineData("a link that does not read", false)]
    [InlineData("no list", true)]
    public async Task AFileOfNoLinksModelGoesAsTheFolderIsOpenedWhereTheListReads(string registry, bool goes)
    {
        await (await LinkedAsync()).DisposeAsync();
        string list = Path.Combine(state, LinkedBuildRegistry.FileName), text = File.ReadAllText(list);
        string[] links = Caches;
        string old = Path.Combine(state, LinkedImports.CachePrefix + new string('0', 32) + ".json");
        string[] others =
        [
            Path.Combine(state, LinkedImports.CachePrefix + "of-mine.json"), Path.Combine(state, LinkedImports.CachePrefix + new string('0', 31) + ".json"),
            Path.Combine(state, LinkedImports.CachePrefix + new string('0', 32) + ".json.bak"), Path.Combine(state, "my-" + Path.GetFileName(old)),
            Path.Combine(state, "deeper", Path.GetFileName(old)), Path.Combine(root, Path.GetFileName(old)),
        ];
        foreach (string file in others.Append(old)) Put(Path.GetDirectoryName(file)!, Path.GetFileName(file), "kept " + file);
        switch (registry)
        {
            case "damaged": File.WriteAllText(list, text[..^10]); break;
            case "another version": File.WriteAllText(list, text.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal)); break;
            case "a link that does not read": File.WriteAllText(list, text.Replace("\"links\": [", "\"links\": [ 7,", StringComparison.Ordinal)); break;
            case "no list": File.Delete(list); break;
        }
        Assert.Equal(registry == "read", File.Exists(list) && File.ReadAllText(list) == text);
        string[] stay = [.. others, .. registry == "no list" ? [] : links, .. goes ? [] : new[] { old }, Path.Combine(state, WorkspaceModelCache.FileName)];
        string[] bytes = [.. stay.Select(File.ReadAllText)];
        Assert.NotNull(await Imports().OpenAsync(Cancel));
        Assert.Equal(!goes, File.Exists(old));
        Assert.Equal(bytes, stay.Select(File.ReadAllText));
        if (registry == "no list") Assert.All(links, file => Assert.False(File.Exists(file)));
        Assert.False(steered.IsAsked);
    }

    [Fact]
    public async Task AnImportThatWaitsForItsTurnCanBeCancelled()
    {
        LinkedImports imports = await LinkedAsync();
        Task<WorkspaceSnapshot?> own = imports.ImportAsync(Cancel);
        Asked asked = await NextAsync(root);
        using CancellationTokenSource stop = new();
        Task waiting = imports.ReloadAsync(Kept(imports, In("a")), stop.Token);
        await UntilAsync(() => said.Count(line => line.StartsWith("Importing ", StringComparison.Ordinal)) == 3);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Soon, Cancel));
        asked.Answer(Answer(asked));
        await own.WaitAsync(Soon, Cancel);
        Assert.False(steered.IsAsked);
        Assert.Equal(SliceState.Stale, Slice(imports, In("a"))!.Health.State);
        Assert.Equal(SliceState.Current, Slice(imports, In("b"))!.Health.State);
    }

    [Fact]
    public async Task AFailureIsOfItsOwnerAlone()
    {
        LinkedImports imports = await LinkedAsync();
        LinkedWorkspace before = imports.View;
        Task failing = imports.ReloadAsync(Kept(imports, In("b")), Cancel);
        (await NextAsync(In("b"))).Fail(new ProjectHostFailed("no answer from https://me:secret@repo.example/" + new string('x', 5000)));
        await failing.WaitAsync(Soon, Cancel);
        WorkspaceSlice b = Slice(imports, In("b"))!;
        Assert.Equal((SliceState.Stale, 3L), (b.Health.State, b.Health.LastSuccess));
        Assert.StartsWith("no answer from https://repo.example/", b.Health.Reason, StringComparison.Ordinal);
        Assert.True(b.Health.Reason!.Length <= 1001);
        Assert.Same(before.Slices[2].Snapshot, b.Snapshot);
        Assert.Same(before.Slices[0], imports.View.Slices[0]);
        Assert.Same(before.Slices[1], imports.View.Slices[1]);

        // One that never had a model has none, not an empty one.
        Put(In("c"), "pom.xml");
        await imports.LinkAsync(In("c"), null, Cancel);
        (await NextAsync(In("c"))).Fail(new ProjectHostFailed("broken on purpose"));
        await UntilAsync(() => Slice(imports, In("c")) is not null);
        WorkspaceSlice c = Slice(imports, In("c"))!;
        Assert.Null(c.Snapshot);
        Assert.Equal(new(SliceState.Failed, "broken on purpose"), c.Health);
    }

    /// <summary>Two evaluations never end at once: an owner has its turn until its model is merged, so the next has not begun while the one before awaits that.</summary>
    [Fact]
    public async Task TheNextOwnerBeginsOnlyOnceTheOneBeforeIsMerged()
    {
        LinkedImports imports = Imports();
        await OpenAsync(imports);
        Assert.Null((await imports.LinkAsync(In("a"), null, Cancel)).Refusal);
        Asked first = await NextAsync(In("a"));
        Assert.Null((await imports.LinkAsync(In("b"), null, Cancel)).Refusal);
        bool? begun = null;
        imports.Merging = place => begun ??= SpinWait.SpinUntil(() => steered.IsAsked, TimeSpan.FromMilliseconds(300));
        first.Answer(Answer(first));
        Asked second = await NextAsync(In("b"));
        Assert.False(begun);
        Assert.NotNull(Slice(imports, In("a"))!.Snapshot);
        second.Answer(Answer(second));
        await UntilAsync(() => Slice(imports, In("b"))?.Snapshot is not null);
    }

    /// <summary>What ends a link as its answer is on its way, before its session or before its merge.</summary>
    [Theory]
    [InlineData("nothing", false)]
    [InlineData("nothing", true)]
    [InlineData("unlink", false)]
    [InlineData("unlink", true)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    [InlineData("trust", false)]
    [InlineData("trust", true)]
    public async Task NothingOfALinkComesAfterItsEnd(string end, bool atMerge)
    {
        LinkedImports imports = Imports();
        await OpenAsync(imports);
        ConcurrentQueue<LinkedWorkspace> changes = [];
        imports.Changed += changes.Enqueue;
        Assert.Null((await imports.LinkAsync(In("a"), null, Cancel)).Refusal);
        Asked asked = await NextAsync(In("a"));
        bool ended = false;
        // An accepted model is about to be kept as the end comes, and is let go on only once the session is over.
        if (atMerge && end != "nothing") sessions.Single().Replacing = _ => Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref ended) && Watchers == 0, Soon));
        Task ending = Task.CompletedTask;
        void End()
        {
            switch (end)
            {
                case "unlink":
                    ending = imports.UnlinkAsync(Kept(imports, In("a")), CancellationToken.None);
                    Assert.True(SpinWait.SpinUntil(() => imports.Links.Count == 0, Soon));
                    break;
                case "close":
                    ending = imports.DisposeAsync().AsTask();
                    break;
                case "trust":
                    WorkspaceTrust.TakeBack(root);
                    break;
            }
        }

        int merges = 0;
        imports.Merging = place =>
        {
            if (place == LinkedWorkspace.OwnPlace || Interlocked.Increment(ref merges) != 1 || !atMerge) return;
            End();
            Volatile.Write(ref ended, true);
        };
        if (!atMerge) End();
        asked.Answer(Answer(asked));
        if (atMerge) await UntilAsync(() => Volatile.Read(ref merges) > 0);
        await ending.WaitAsync(Soon, Cancel);
        if (end == "nothing")
        {
            await UntilAsync(() => changes.Any(view => view.Slices.Count == 2) && Caches.Length == 1);
            Assert.Equal(1, Watchers);
            Assert.Equal(SliceState.Current, Slice(imports, In("a"))!.Health.State);
            return;
        }
        await UntilAsync(() => Watchers == 0);
        Assert.Null(Slice(imports, In("a"))?.Snapshot);
        Assert.DoesNotContain(changes, view => view.Slices.Any(slice => slice.Place != LinkedWorkspace.OwnPlace && slice.Snapshot is not null));
        // Said after its watcher is let go of.
        if (end == "trust") await UntilAsync(() => Slice(imports, In("a"))?.Health.State == SliceState.Untrusted);
        else Assert.NotEqual(SliceState.Untrusted, Slice(imports, In("a"))?.Health.State);
        // Its folder is closed, and what was being written with it.
        SliceState? shown = Slice(imports, In("a"))?.Health.State;
        await imports.DisposeAsync().AsTask().WaitAsync(Soon, Cancel);
        Assert.Empty(Caches);
        Assert.Equal(shown, Slice(imports, In("a"))?.Health.State);
        if (end == "unlink") Assert.False(File.Exists(Path.Combine(state, LinkedBuildRegistry.FileName)));
        Assert.True(File.Exists(Path.Combine(In("a"), "pom.xml")));
    }

    [Fact]
    public async Task EachOwnerIsReopenedFromItsOwnFileAndAStaleOneAloneIsEvaluated()
    {
        LinkedImports first = await LinkedAsync();
        await first.DisposeAsync();
        Assert.Equal(0, Watchers);

        LinkedImports warm = Imports();
        Assert.NotNull(await warm.OpenAsync(Cancel));
        await UntilAsync(() => warm.View.Slices.Count == 3);
        Assert.All(warm.View.Slices, slice => Assert.Equal(SliceState.Current, slice.Health.State));
        Assert.False(steered.IsAsked);
        await warm.DisposeAsync();

        Put(In("b"), "pom.xml", "<project><!-- changed --></project>");
        LinkedImports half = Imports();
        Assert.NotNull(await half.OpenAsync(Cancel));
        Asked asked = await NextAsync(In("b"));
        await UntilAsync(() => half.View.Slices.Count == 3);
        Assert.Equal([SliceState.Current, SliceState.Current, SliceState.Stale], half.View.Slices.Select(slice => slice.Health.State));
        Assert.Equal(["one"], half.View.Slices[2].Snapshot!.Tasks);
        Assert.Null(half.View.Slices[2].Health.LastSuccess);
        asked.Answer(Answer(asked, "two"));
        await UntilAsync(() => half.View.Slices[2].Health.State == SliceState.Current);
        Assert.False(steered.IsAsked);
    }

    [Fact]
    public async Task ALinkThatStartsAtAnotherFileIsOneOwnerWithOneCacheFile()
    {
        LinkedImports imports = Imports();
        await OpenAsync(imports);
        Put(In("g"), "build.gradle", "");
        await LinkAsync(imports, In("g"), asked => Answer(asked, file: "build.gradle"));
        await UntilAsync(() => Caches.Length == 1);
        string old = Caches.Single();
        WorkspaceSlice before = Slice(imports, In("g"))!;

        // The importer still answers by the file it started at: that is not the link's any more.
        Put(In("g"), "settings.gradle", "");
        Asked asked = await NextAsync(In("g"));
        asked.Answer(Answer(asked, "wrong", file: "build.gradle"));
        await UntilAsync(() => Slice(imports, In("g"))!.Health.State == SliceState.Stale);
        Assert.Same(before.Snapshot, Slice(imports, In("g"))!.Snapshot);
        Assert.Contains("settings.gradle", Slice(imports, In("g"))!.Health.Reason, StringComparison.Ordinal);

        Task again = imports.ReloadAsync(Kept(imports, In("g")), Cancel);
        asked = await NextAsync(In("g"));
        asked.Answer(Answer(asked, "right", file: "settings.gradle"));
        await again.WaitAsync(Soon, Cancel);
        WorkspaceSlice after = Assert.Single(imports.View.Slices, slice => slice.Place != LinkedWorkspace.OwnPlace);
        Assert.Equal(("settings.gradle", SliceState.Current), (after.Key!.EntryFile, after.Health.State));
        Assert.NotEqual(old, Assert.Single(Caches));

        // The list has the file it was linked by. The model of the one it starts at now is the link's all the same.
        await imports.DisposeAsync();
        string kept = File.ReadAllText(Caches.Single());
        LinkedImports warm = Imports();
        await warm.OpenAsync(Cancel);
        await UntilAsync(() => Slice(warm, In("g"))?.Snapshot is not null);
        Assert.Equal(("settings.gradle", SliceState.Current), (Slice(warm, In("g"))!.Key!.EntryFile, Slice(warm, In("g"))!.Health.State));
        Assert.False(steered.IsAsked);
        Assert.Equal(kept, File.ReadAllText(Assert.Single(Caches)));
    }

    /// <summary>The opened folder's build comes to have a link's folder, and lets it go.</summary>
    [Fact]
    public async Task TheOpenedFoldersModelWinsAFolderAndGivesItBack()
    {
        LinkedImports imports = await LinkedAsync();
        LinkedWorkspace before = imports.View;
        await OwnAsync(In("a"));
        WorkspaceSlice a = Slice(imports, In("a"))!;
        Assert.Null(a.Snapshot);
        Assert.Equal(SliceState.Conflict, a.Health.State);
        Assert.Equal("a is imported already: it is a build that belongs to the Maven build in the opened folder.", a.Health.Reason);
        Assert.Same(before.Slices[2], imports.View.Slices[2]);

        // Not evaluated while it is another's.
        await imports.ReloadAsync(Kept(imports, In("a")), Cancel);
        Assert.False(steered.IsAsked);
        Assert.Same(a, Slice(imports, In("a")));

        Task<WorkspaceSnapshot?> release = imports.ImportAsync(Cancel);
        Asked asked = await NextAsync(root);
        asked.Answer(Answer(asked));
        await release.WaitAsync(Soon, Cancel);
        asked = await NextAsync(In("a"));
        asked.Answer(Answer(asked, "back"));
        await UntilAsync(() => Slice(imports, In("a"))!.Snapshot?.Tasks.Single() == "back");
        Assert.Equal(SliceState.Current, Slice(imports, In("a"))!.Health.State);

        async Task OwnAsync(params string[] builds)
        {
            Task<WorkspaceSnapshot?> import = imports.ImportAsync(Cancel);
            Asked one = await NextAsync(root);
            one.Answer(Answer(one, builds: builds));
            await import.WaitAsync(Soon, Cancel);
        }
    }

    /// <summary>Between links the one linked first stands, whichever of the two models has the other's folder.</summary>
    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public async Task OfTwoLinksTheFirstStandsAndTheOtherComesBackWithIt(string holder, string held)
    {
        LinkedImports imports = await LinkedAsync();
        LinkedWorkspace before = imports.View;
        Task import = imports.ReloadAsync(Kept(imports, In(holder)), Cancel);
        Asked asked = await NextAsync(In(holder));
        asked.Answer(Answer(asked, "both", [In(held)]));
        await import.WaitAsync(Soon, Cancel);
        Assert.Equal([SliceState.Current, SliceState.Current, SliceState.Conflict], imports.View.Slices.Select(slice => slice.Health.State));
        Assert.Same(before.Slices[0], imports.View.Slices[0]);
        Assert.Null(imports.View.Slices[2].Snapshot);

        Assert.Null(await imports.UnlinkAsync(Kept(imports, In("a")), Cancel));
        WorkspaceSlice b = Assert.Single(imports.View.Slices, slice => slice.Place != LinkedWorkspace.OwnPlace);
        Assert.Equal((SliceState.Current, holder == "b" ? "both" : "one"), (b.Health.State, b.Snapshot!.Tasks.Single()));
        Assert.False(steered.IsAsked);
        Assert.Single(Caches);
    }

    [Fact]
    public async Task AContainerIsNotAskedForAndItsLinksAre()
    {
        LinkedImports imports = Imports();
        imports.Own.Watching = watchers.Enqueue;
        int gone = 0;
        imports.OwnGone += () => Interlocked.Increment(ref gone);
        await OpenAsync(imports);
        await LinkAsync(imports, In("a"));
        await LinkAsync(imports, In("b"));
        await UntilAsync(() => Watchers == 3);
        WorkspaceImportSession.ModelHold hold = imports.Own.Hold()!;
        Assert.Equal(HoldEnd.None, hold.End);
        File.Delete(In("pom.xml"));
        Assert.Null(await imports.ImportAsync(Cancel));
        Assert.True(imports.IsContainer);
        Assert.Null(imports.Snapshot);
        // Nothing of the model it had is left to whoever asks its session, or has hold of it already.
        Assert.Null(imports.Own.State.Current);
        Assert.False(imports.Own.State.IsStale);
        Assert.Null(imports.Own.Hold());
        Assert.Equal(HoldEnd.Left, hold.End);
        Assert.Equal(2, Watchers);
        Assert.Null(await imports.ImportAsync(Cancel));
        Assert.Equal(1, gone);
        Assert.Equal([In("a"), In("b")], imports.View.Slices.Select(slice => slice.Snapshot!.Root), PathNames.Comparer);
        Assert.False(steered.IsAsked);

        Put(root, "pom.xml");
        await OwnAgainAsync();
        Assert.False(imports.IsContainer);
        Assert.NotNull(imports.Snapshot);
        Assert.Equal(3, imports.View.Slices.Count);

        async Task OwnAgainAsync()
        {
            Task<WorkspaceSnapshot?> import = imports.ImportAsync(Cancel);
            Asked asked = await NextAsync(root);
            // The watcher of the model it had may ask for nothing here: whoever owns the imports does.
            asked.Answer(Answer(asked));
            await import.WaitAsync(Soon, Cancel);
        }
    }

    /// <summary>With no link there is the session alone: what it tells, evaluates and writes is what one without anything above it does,
    /// and the registry is not made.</summary>
    [Fact]
    public async Task WithNoLinkThereIsTheOpenedFoldersSessionAlone()
    {
        LinkedImports imports = Imports();
        List<string> told = [];
        imports.Own.Started += generation => told.Add($"{generation} started");
        imports.Own.Ended += ending => told.Add($"{ending.Generation} {ending.Outcome}");
        await OpenAsync(imports);
        Task<WorkspaceSnapshot?> failing = imports.ImportAsync(Cancel);
        (await NextAsync(root)).Fail(new ProjectHostFailed("broken on purpose"));
        await Assert.ThrowsAsync<ProjectHostFailed>(() => failing);
        Assert.Equal(["1 started", "1 Succeeded", "2 started", "2 Failed"], told);
        Assert.Same(imports.Own.State.Current, Assert.Single(imports.View.Slices).Snapshot);
        Assert.Equal([WorkspaceModelCache.FileName], Directory.EnumerateFileSystemEntries(state).Select(Path.GetFileName));
        Assert.Empty(said);
        Assert.False(steered.IsAsked);
    }

    [Fact]
    public async Task AFolderIsLetGoWithItsLastLease()
    {
        string folder = In("a");
        ProjectHosts.HostLease one = ProjectHosts.Lease(folder), two = ProjectHosts.Lease(folder);
        Assert.True(ProjectHosts.IsLeased(folder));
        await one.DisposeAsync();
        await one.DisposeAsync();
        Assert.True(ProjectHosts.IsLeased(folder));
        await two.DisposeAsync();
        Assert.False(ProjectHosts.IsLeased(folder));

        LinkedImports first = await LinkedAsync(), second = Imports();
        await second.OpenAsync(Cancel);
        await UntilAsync(() => second.View.Slices.Count == 3);
        await first.DisposeAsync();
        Assert.All(new[] { root, In("a"), In("b") }, held => Assert.True(ProjectHosts.IsLeased(held)));
        await second.UnlinkAsync(Kept(second, In("a")), Cancel);
        Assert.False(ProjectHosts.IsLeased(In("a")));
        Assert.True(ProjectHosts.IsLeased(In("b")));
        await second.DisposeAsync();
        Assert.All(new[] { root, In("b") }, held => Assert.False(ProjectHosts.IsLeased(held)));
    }

    /// <summary>A link's folder makes way for a junction to another build while it is evaluated: the answer is of nobody's then. With the folder left alone the same answer is taken.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAnswerIsNotTakenOnceTheFolderIsElsewhere(bool replaced)
    {
        string outside = TestFolders.Create("linked-elsewhere-");
        Put(outside, "pom.xml");
        LinkedImports imports = Imports();
        await OpenAsync(imports);
        try
        {
            Assert.Null((await imports.LinkAsync(In("a"), null, Cancel)).Refusal);
            Asked asked = await NextAsync(In("a"));
            WorkspaceCandidate answer = Answer(asked);
            if (replaced)
            {
                Directory.Move(In("a"), In("was"));
                ModelWindow.LinkFolder(In("a"), outside);
            }
            asked.Answer(answer);
            await UntilAsync(() => imports.View.At(1) is not null);
            WorkspaceSlice a = imports.View.At(1)!;
            Assert.Equal((replaced ? SliceState.Failed : SliceState.Current, !replaced), (a.Health.State, a.Snapshot is not null));
            if (replaced) Assert.Contains("is not inside the opened folder", a.Health.Reason, StringComparison.Ordinal);
            else await UntilAsync(() => Caches.Length == 1);
            await imports.DisposeAsync();
            Assert.Equal(replaced ? 0 : 1, Caches.Length);
        }
        finally
        {
            if (replaced) Directory.Delete(In("a"));
            TestFolders.Delete(outside);
        }
    }

    /// <summary>A link's folder has started at two files, and a whole model of each was kept. The one of the other file, put where this one's is, is not
    /// the link's though every file it was read from stands; this one's own is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AKeptModelOfAnotherEntryFileIsNotTheLinks(bool exchanged)
    {
        Put(In("g"), "build.gradle", "");
        Dictionary<string, (string File, string Text)> kept = [];
        foreach (string entry in new[] { "build.gradle", "settings.gradle" })
        {
            Put(In("g"), entry, "");
            LinkedImports imports = Imports();
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
            if (kept.Count == 0)
            {
                Asked own = await NextAsync(root);
                own.Answer(Answer(own));
                await opening.WaitAsync(Soon, Cancel);
                Assert.Null((await imports.LinkAsync(In("g"), null, Cancel)).Refusal);
            }
            Asked asked = await NextAsync(In("g"));
            asked.Answer(Answer(asked, entry, file: entry));
            await UntilAsync(() => Slice(imports, In("g"))?.Health.State == SliceState.Current && Caches.Length == 1 && !kept.Values.Any(one => one.File == Caches[0]));
            await imports.DisposeAsync();
            string file = Assert.Single(Caches);
            kept.Add(entry, (file, File.ReadAllText(file)));
        }

        Assert.NotEqual(kept["build.gradle"].File, kept["settings.gradle"].File);
        if (exchanged) File.WriteAllText(kept["settings.gradle"].File, kept["build.gradle"].Text);
        LinkedImports again = Imports();
        Assert.NotNull(await again.OpenAsync(Cancel).WaitAsync(Soon, Cancel));
        if (exchanged)
        {
            Asked asked = await NextAsync(In("g"));
            Assert.Null(Slice(again, In("g"))?.Snapshot);
            Assert.Equal(0, Watchers);
            asked.Answer(Answer(asked, "fresh", file: "settings.gradle"));
        }
        await UntilAsync(() => Slice(again, In("g"))?.Snapshot is not null);
        WorkspaceSlice g = Slice(again, In("g"))!;
        Assert.Equal((SliceState.Current, "settings.gradle", exchanged ? "fresh" : "settings.gradle"), (g.Health.State, g.Key!.EntryFile, g.Snapshot!.Tasks.Single()));
        Assert.False(steered.IsAsked);
    }

    /// <summary>What cannot be looked at is no container: the folder's last model stays, older than its files, and says why. Once it can be looked at, and has no build, it is one.</summary>
    [Theory]
    [InlineData("folder", true)]
    [InlineData("folder", false)]
    [InlineData("list", true)]
    [InlineData("list", false)]
    public async Task AFolderThatCannotBeReadIsNoContainer(string what, bool hadModel)
    {
        LinkedImports imports = hadModel ? await LinkedAsync() : Imports();
        if (!hadModel)
        {
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
            Asked own = await NextAsync(root);
            own.Fail(new ProjectHostFailed("broken on purpose"));
            await Assert.ThrowsAsync<ProjectHostFailed>(() => opening.WaitAsync(Soon, Cancel));
            await LinkAsync(imports, In("a"));
            await LinkAsync(imports, In("b"));
        }
        LinkedWorkspace before = imports.View;
        WorkspaceSnapshot? model = imports.Snapshot;
        Assert.Equal(hadModel, model is not null);
        File.Delete(In("pom.xml"));
        if (what == "list") Put(In(".idea"), "modules.xml", "<project/>");
        using (new HiddenFromAll(what == "list" ? In(".idea", "modules.xml") : root))
        {
            ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => imports.ImportAsync(Cancel).WaitAsync(Soon, Cancel));
            Assert.Contains(what == "list" ? "has an .idea/modules.xml that does not read" : "cannot be read", failed.Message, StringComparison.Ordinal);
            Assert.False(imports.IsContainer);
            Assert.Same(model, imports.Snapshot);
            WorkspaceSlice own = imports.View.At(LinkedWorkspace.OwnPlace)!;
            Assert.Equal((hadModel ? SliceState.Stale : SliceState.Failed, failed.Message), (own.Health.State, own.Health.Reason));
            Assert.Same(model, own.Snapshot);
            // Whose the build would be is not made up.
            Assert.Equal(hadModel ? "pom.xml" : null, own.Key?.EntryFile);
            Assert.Equal(LinkAdmission.Folder(root), own.Root);
            Assert.Equal(before.Slices.Skip(1), imports.View.Slices.Skip(1));
            Assert.False(steered.IsAsked);
        }

        Assert.Null(await imports.ImportAsync(Cancel).WaitAsync(Soon, Cancel));
        Assert.True(imports.IsContainer);
        Assert.Null(imports.Snapshot);
        Assert.Null(imports.View.At(LinkedWorkspace.OwnPlace));
        Assert.False(steered.IsAsked);
    }

    /// <summary>Two owners whose models have the same third build cannot both have it: the later is withheld, saying which and whose, until the earlier has it no more.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABuildThatTwoOwnersIncludeIsTheEarlierOnes(bool opened)
    {
        LinkedImports imports = await LinkedAsync();
        string first = opened ? root : In("a");
        await AgainAsync(In("b"), "with", In("shared"));
        Assert.Equal(SliceState.Current, Slice(imports, In("b"))!.Health.State);
        WorkspaceSnapshot model = Slice(imports, In("b"))!.Snapshot!;

        // Another third one is no matter.
        await AgainAsync(first, "other", In("other"));
        Assert.All(imports.View.Slices, slice => Assert.Equal(SliceState.Current, slice.Health.State));

        await AgainAsync(first, "with", In("shared"));
        WorkspaceSlice b = Slice(imports, In("b"))!;
        Assert.Null(b.Snapshot);
        Assert.Equal(new(SliceState.Conflict, "The build in b has shared, as a part of its own. shared is imported already: it is a build that belongs to the Maven build in "
            + (opened ? "the opened folder." : "a."), b.Health.LastSuccess), b.Health);
        Assert.Equal(["with"], Slice(imports, first)!.Snapshot!.Tasks);

        if (opened) await AgainAsync(first, "without");
        else Assert.Null(await imports.UnlinkAsync(Kept(imports, first), Cancel));
        b = Slice(imports, In("b"))!;
        Assert.Equal((SliceState.Current, model), (b.Health.State, b.Snapshot));
        Assert.False(steered.IsAsked);

        async Task AgainAsync(string folder, string task, params string[] builds)
        {
            Task import = PathNames.Same(folder, root) ? imports.ImportAsync(Cancel) : imports.ReloadAsync(Kept(imports, folder), Cancel);
            Asked asked = await NextAsync(folder);
            asked.Answer(Answer(asked, task, builds));
            await import.WaitAsync(Soon, Cancel);
        }
    }

    internal sealed class Asked(string root, long generation, CancellationToken stopped)
    {
        private readonly TaskCompletionSource<WorkspaceCandidate> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Root => root;

        public long Generation => generation;

        public CancellationToken Stopped => stopped;

        public Task<WorkspaceCandidate> Given => answer.Task;

        public void Answer(WorkspaceCandidate candidate) => answer.SetResult(candidate);

        public void Fail(Exception failure) => answer.SetException(failure);
    }

    internal sealed class Steered
    {
        private readonly Channel<Asked> asked = Channel.CreateUnbounded<Asked>();
        private readonly List<string> running = [];

        /// <summary>Of how many folders evaluations ran at once at most.</summary>
        public int MostOwners { get; private set; }

        public bool IsAsked => asked.Reader.Count > 0;

        public Task<Asked> NextAsync() => asked.Reader.ReadAsync(Cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);

        public async Task<WorkspaceCandidate> AskAsync(string root, long generation, CancellationToken stopped)
        {
            string folder = LinkAdmission.Folder(root);
            lock (running)
            {
                running.Add(folder);
                MostOwners = Math.Max(MostOwners, running.Distinct(PathNames.Comparer).Count());
            }
            Asked asking = new(root, generation, stopped);
            asked.Writer.TryWrite(asking);
            try
            {
                return await asking.Given;
            }
            finally
            {
                lock (running) running.Remove(folder);
            }
        }
    }

    internal sealed class Asking(Steered steered) : IWorkspaceImporter
    {
        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) => steered.AskAsync(workspaceRoot, generation, cancellationToken);
    }
}
