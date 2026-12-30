using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;
using Asked = WayfarerWanderer.Tests.LinkedWorkspaceTests.Asked;
using Steered = WayfarerWanderer.Tests.LinkedWorkspaceTests.Steered;

namespace WayfarerWanderer.Tests;

/// <summary>What is known and shown of the builds in a folder, and what one of them can be asked for without the others. Importers answer when the test says. No build tool runs.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LinkedBuildsStateTests : IAsyncLifetime
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30) * TestRun.TimeScale;
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly string root = PathNames.Canonical(TestFolders.Create("linked-state-")), state = TestFolders.Create("linked-state-kept-");
    private readonly Steered steered = new();
    private readonly Clock clock = new();
    private readonly List<IAsyncDisposable> opened = [];

    public ValueTask InitializeAsync()
    {
        foreach (string folder in new[] { root, In("a"), In("b") }) Pom(folder);
        WorkspaceTrust.Trust(root);
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (IAsyncDisposable one in opened) await one.DisposeAsync();
        foreach (string folder in new[] { In("a"), In("b"), In("a", "inner") }) WorkspaceTrust.ForgetAlone(folder);
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private string Registry => Path.Combine(state, LinkedBuildRegistry.FileName);

    private static void Pom(string folder, string text = "<project/>")
    {
        Directory.CreateDirectory(folder);
        AtomicFile.Write(Path.Combine(folder, "pom.xml"), System.Text.Encoding.UTF8.GetBytes(text));
    }

    /// <summary>A clock that goes on when the test says, and its timers with it.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly List<Ticker> timers = [];
        private DateTimeOffset now = Noon;

        public int Timers
        {
            get { lock (timers) return timers.Count; }
        }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow()
        {
            lock (timers) return now;
        }

        public void Go(TimeSpan on)
        {
            Ticker[] due;
            lock (timers) (now, due) = (now + on, [.. timers]);
            foreach (Ticker one in due) one.Tick();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Ticker made = new(this, () => callback(state));
            lock (timers) timers.Add(made);
            return made;
        }

        private sealed class Ticker(Clock clock, Action tick) : ITimer
        {
            public void Tick() => tick();

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
                lock (clock.timers) clock.timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return default;
            }
        }
    }

    private LinkedImports Imports()
    {
        LinkedImports imports = new(root, () => new LinkedWorkspaceTests.Asking(steered), Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1)) { Clock = clock };
        opened.Add(imports);
        return imports;
    }

    /// <summary>The next evaluation asked for, which is of this folder and ends as it is cancelled.</summary>
    private async Task<Asked> NextAsync(string folder)
    {
        Asked asked = await steered.NextAsync();
        Assert.Equal(folder, LinkAdmission.Folder(asked.Root), PathNames.Comparer);
        return asked;
    }

    private async Task AnswerAsync(string folder)
    {
        Asked asked = await NextAsync(folder);
        asked.Answer(LinkedWorkspaceTests.Answer(asked));
    }

    private static BuildStatus Status(LinkedImports imports, string folder) => imports.Statuses.Single(one => PathNames.Same(one.Root, folder) && one.Condition != BuildCondition.Unread);

    private static JvmOwnerKey Key(LinkedImports imports, string folder) => Status(imports, folder).Owner!;

    private static Task UntilAsync(LinkedImports imports, string folder, Func<BuildStatus, bool> what) => Wait.UntilAsync(() => what(Status(imports, folder)));

    private async Task LinkAsync(LinkedImports imports, string folder)
    {
        Assert.Null(await imports.LinkBuildAsync(folder, Cancel));
        await AnswerAsync(folder);
        await UntilAsync(imports, folder, one => one is { Condition: BuildCondition.Current, IsImporting: false });
    }

    private async Task<LinkedImports> OpenedAsync(params string[] links)
    {
        LinkedImports imports = Imports();
        Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
        await AnswerAsync(root);
        await opening.WaitAsync(Soon, Cancel);
        foreach (string link in links) await LinkAsync(imports, In(link));
        return imports;
    }

    // The rows alone.

    [Theory]
    [InlineData(BuildCondition.Current, false, true, false, null, "Up to date", "Imported 12:00", "")]
    [InlineData(BuildCondition.Current, false, true, true, null, "Up to date", "Using the model from an earlier run", "")]
    [InlineData(BuildCondition.Stale, true, true, false, "It broke.", "Import failed", "It broke. Using the model from 12:00", "")]
    [InlineData(BuildCondition.Stale, true, true, true, "It broke", "Import failed", "It broke. Using the model from an earlier run", "")]
    [InlineData(BuildCondition.Stale, false, true, false, "Its files changed.", "Out of date", "Its files changed. Using the model from 12:00", "")]
    [InlineData(BuildCondition.Retained, false, true, false, "Some are old.", "Out of date", "Some are old. Using the model from 12:00", "")]
    [InlineData(BuildCondition.Failed, true, false, false, "It broke.", "Import failed", "It broke. No earlier model to use", "")]
    [InlineData(BuildCondition.NotImported, false, false, false, "Cancel was pressed", "Not imported", "Cancel was pressed.", "")]
    [InlineData(BuildCondition.Conflict, false, false, false, "It is in b.", "Conflict", "It is in b.", "reload")]
    [InlineData(BuildCondition.Untrusted, false, false, false, "ignored", "Not trusted", "Nothing of it is read or run until you trust it", "reload trust")]
    [InlineData(BuildCondition.Unavailable, true, true, false, "There is no folder a.", "Unavailable", "There is no folder a.", "")]
    [InlineData(BuildCondition.Unread, false, false, false, "It does not read.", "Unavailable", "It does not read.", "reload")]
    internal void ARowSaysHowItsBuildStands(BuildCondition condition, bool failed, bool has, bool earlier, string? reason, string tag, string detail, string other)
    {
        BuildStatus build = new("server", In("a"), JvmBuildSystem.Maven, condition, reason) { HasFailed = failed, HasModel = has, ImportedAt = has && !earlier ? Noon : null };
        LinkedBuildRow row = LinkedBuildRow.Of(build, Noon.AddMinutes(5), TimeZoneInfo.Utc);
        Assert.Equal(("server", "Maven", tag, detail, false, null), (row.Name, row.Tool, row.Tag, row.Detail, row.IsImporting, row.Used));
        Assert.Equal(!other.Contains("reload", StringComparison.Ordinal), row.WhyNotReload is null);
        Assert.Equal(other.Contains("trust", StringComparison.Ordinal), row.WhyNotTrust is null);
        Assert.Equal("It is not being imported", row.WhyNotCancel);
        Assert.Null(row.WhyNotUnlink);
        // The opened folder's own is never unlinked.
        Assert.Equal("It is the opened folder's own build, not a linked one", LinkedBuildRow.Of(build with { IsOwn = true }, Noon, TimeZoneInfo.Utc).WhyNotUnlink);
    }

    [Fact]
    public void ARowOfAnImportUnderWaySaysForHowLongAndWhatThereWas()
    {
        BuildStatus build = new("server", In("a"), JvmBuildSystem.Gradle, BuildCondition.Current, null) { IsImporting = true, ImportingSince = Noon, HasModel = true, ImportedAt = Noon.AddMinutes(-20) };
        LinkedBuildRow row = LinkedBuildRow.Of(build, Noon.AddSeconds(12.9), TimeZoneInfo.Utc, isUsed: true);
        Assert.Equal(("Importing, 12 s", "Last imported 11:40", true, "Used by the selected run configuration"), (row.Tag, row.Detail, row.IsImporting, row.Used));
        Assert.Equal((null, "It is being imported already", null), (row.WhyNotCancel, row.WhyNotReload, row.WhyNotUnlink));
        Assert.Equal(string.Empty, LinkedBuildRow.Of(build with { HasModel = false, ImportedAt = null }, Noon, TimeZoneInfo.Utc).Detail);
        // A clock set back counts nothing below none.
        Assert.Equal("Importing, 0 s", LinkedBuildRow.Of(build, Noon.AddHours(-1), TimeZoneInfo.Utc).Tag);
        BuildStatus untrusted = new("server", In("a"), null, BuildCondition.Untrusted, null);
        Assert.Equal("The opened folder is not trusted", LinkedBuildRow.Of(untrusted, Noon, TimeZoneInfo.Utc, isFolderTrusted: false).WhyNotTrust);
    }

    // What the imports know.

    /// <summary>One link's import is cancelled as it runs, or as it waits: the other's goes on, and the one cancelled is what it was, its watcher too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelOfOneLeavesTheOthersAndItsModel(bool waits)
    {
        LinkedImports imports = await OpenedAsync("a", "b");
        BuildStatus before = Status(imports, In("a"));
        LinkedWorkspace view = imports.View;
        clock.Go(TimeSpan.FromMinutes(5));
        string first = waits ? "b" : "a", second = waits ? "a" : "b";
        Task one = imports.ReloadAsync(Key(imports, In(first)), Cancel);
        Asked running = await NextAsync(In(first));
        Task two = imports.ReloadAsync(Key(imports, In(second)), Cancel);
        await UntilAsync(imports, In(second), build => build.ImportingSince is not null);
        Assert.Equal(Noon.AddMinutes(5), Status(imports, In("a")).ImportingSince);
        using CancellationTokenRegistration heeded = running.Stopped.Register(() => running.Fail(new OperationCanceledException()));

        await imports.CancelAsync(Key(imports, In("a")), "Cancel was pressed");
        await (waits ? two : one).WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), build => !build.IsImporting);
        Assert.Equal(before with { Kept = null }, Status(imports, In("a")) with { Kept = null });
        Assert.Equal((BuildCondition.Current, true, false, Noon), (before.Condition, before.HasModel, before.HasFailed, before.ImportedAt));
        Assert.Same(view, imports.View);
        Assert.True(Status(imports, In("b")).IsImporting);
        Assert.False(running.Stopped.IsCancellationRequested && waits);

        // The next evaluation is the other's: the one cancelled never began.
        if (waits) running.Answer(LinkedWorkspaceTests.Answer(running, "two"));
        else await AnswerAsync(In("b"));
        await (waits ? one : two).WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("b"), build => build is { IsImporting: false, Condition: BuildCondition.Current } && build.ImportedAt == Noon.AddMinutes(5));
        Assert.False(steered.IsAsked);

        Pom(In("a"), "<project><!-- changed --></project>");
        await AnswerAsync(In("a"));
        await UntilAsync(imports, In("a"), build => build.ImportedAt == Noon.AddMinutes(5));
    }

    [Fact]
    public async Task ALinkCancelledBeforeItsFirstModelIsNoFailureAndCanBeImportedAgain()
    {
        LinkedImports imports = await OpenedAsync();
        Task<WorkspaceSnapshot?> own = imports.ImportAsync(Cancel);
        Asked running = await NextAsync(root);
        Assert.Null(await imports.LinkBuildAsync(In("a"), Cancel));
        await UntilAsync(imports, In("a"), build => build.IsImporting);
        await imports.CancelAsync(Key(imports, In("a")), "Cancel was pressed");
        await UntilAsync(imports, In("a"), build => build is { IsImporting: false, Condition: BuildCondition.NotImported, HasFailed: false, HasModel: false });
        Assert.False(running.Stopped.IsCancellationRequested);
        running.Answer(LinkedWorkspaceTests.Answer(running));
        Assert.NotNull(await own.WaitAsync(Soon, Cancel));
        Assert.False(steered.IsAsked);

        Task again = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        await AnswerAsync(In("a"));
        await again.WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), build => build.Condition == BuildCondition.Current);
    }

    [Fact]
    public async Task AFailureKeepsTheTimeOfTheModelAndASuccessForgetsTheReason()
    {
        LinkedImports imports = await OpenedAsync("a");
        clock.Go(TimeSpan.FromMinutes(1));
        Task reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        (await NextAsync(In("a"))).Fail(new ProjectHostFailed("It broke."));
        await reload.WaitAsync(Soon, Cancel);
        BuildStatus failed = Status(imports, In("a"));
        Assert.Equal((BuildCondition.Stale, "It broke.", true, true, Noon, false), (failed.Condition, failed.Reason, failed.HasFailed, failed.HasModel, failed.ImportedAt, failed.IsImporting));

        // Cancelled after it, what is known is the failure still.
        reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        Asked running = await NextAsync(In("a"));
        using (running.Stopped.Register(() => running.Fail(new OperationCanceledException()))) await imports.CancelAsync("Stop was pressed");
        await reload.WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), build => !build.IsImporting);
        Assert.Equal((BuildCondition.Stale, "It broke.", true), (Status(imports, In("a")).Condition, Status(imports, In("a")).Reason, Status(imports, In("a")).HasFailed));

        reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        await AnswerAsync(In("a"));
        await reload.WaitAsync(Soon, Cancel);
        BuildStatus mended = Status(imports, In("a"));
        Assert.Equal((BuildCondition.Current, null, false, Noon.AddMinutes(1)), (mended.Condition, mended.Reason, mended.HasFailed, mended.ImportedAt));
    }

    /// <summary>A build file written that the model does not have: an import that is stopped then leaves the link said to be stale, whoever stopped it. With nothing written it is as good as it was.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AStoppedImportOfAWrittenBuildLeavesItStale(bool isWritten, bool isAlone)
    {
        LinkedImports imports = await OpenedAsync("a");
        // The import that the write asks for by itself would take the place of the one that is stopped here: AWrittenBuildIsStaleFromTheStopOnWheneverTheWriteIsHeardOf has both.
        imports.Rereading = _ => Task.CompletedTask;
        Task reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        Asked running = await NextAsync(In("a"));
        if (isWritten) File.AppendAllText(Path.Combine(In("a"), "pom.xml"), "<!-- the last -->");
        running.Answer(LinkedWorkspaceTests.Answer(running));
        await reload.WaitAsync(Soon, Cancel);
        reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        running = await NextAsync(In("a"));
        using (running.Stopped.Register(() => running.Fail(new OperationCanceledException())))
        {
            if (isAlone) await imports.CancelAsync(Key(imports, In("a")), "Cancel was pressed");
            else await imports.CancelAsync("Stop was pressed");
        }
        await reload.WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), build => !build.IsImporting);
        BuildStatus left = Status(imports, In("a"));
        Assert.Equal((isWritten ? BuildCondition.Stale : BuildCondition.Current, true, false), (left.Condition, left.HasModel, left.HasFailed));
        // A Stop of everything has the slice older in any case, and the row says what is known of the model.
        Assert.Equal(isWritten || !isAlone ? SliceState.Stale : SliceState.Current, imports.View.Slices.Single(slice => PathNames.Same(slice.Root, In("a"))).Health.State);
    }

    /// <summary>The word of the write comes after the stop, or before it, so that the import that is stopped is the one it asked for. Either way the model is older at
    /// each moment at which nothing imports it, the one before the stop is told of too, and the word that is left has it read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWrittenBuildIsStaleFromTheStopOnWheneverTheWriteIsHeardOf(bool isHeardFirst)
    {
        LinkedImports imports = await OpenedAsync("a");
        ConcurrentQueue<Func<Task>> heard = [];
        imports.Rereading = read =>
        {
            heard.Enqueue(read);
            return Task.CompletedTask;
        };
        Task reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        Asked running = await NextAsync(In("a"));
        File.AppendAllText(Path.Combine(In("a"), "pom.xml"), "<!-- the last -->");
        running.Answer(LinkedWorkspaceTests.Answer(running));
        await reload.WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => !heard.IsEmpty);
        Assert.True(heard.TryDequeue(out Func<Task>? word));
        reload = isHeardFirst ? word() : imports.ReloadAsync(Key(imports, In("a")), Cancel);
        running = await NextAsync(In("a"));
        List<(bool, BuildCondition, string?)> between = [];
        // Its end is noted, and not shown yet.
        imports.Merging = _ => between.Add((Status(imports, In("a")).IsImporting, Status(imports, In("a")).Condition, Status(imports, In("a")).Reason));
        using (running.Stopped.Register(() => running.Fail(new OperationCanceledException()))) await imports.CancelAsync(Key(imports, In("a")), "Cancel was pressed");
        await reload.WaitAsync(Soon, Cancel);
        imports.Merging = null;
        Assert.Equal([(false, BuildCondition.Stale, "Cancel was pressed")], between);
        BuildStatus left = Status(imports, In("a"));
        Assert.Equal((false, BuildCondition.Stale, "Cancel was pressed", true, false), (left.IsImporting, left.Condition, left.Reason, left.HasModel, left.HasFailed));

        clock.Go(TimeSpan.FromMinutes(1));
        Task again = word();
        await AnswerAsync(In("a"));
        await again.WaitAsync(Soon, Cancel);
        Assert.Equal((BuildCondition.Current, Noon.AddMinutes(1)), (Status(imports, In("a")).Condition, Status(imports, In("a")).ImportedAt));
    }

    [Fact]
    public async Task ALookAtAFolderWritesNothing()
    {
        LinkedImports imports = await OpenedAsync();
        Assert.Equal(new LinkCandidate("a", JvmBuildSystem.Maven, "pom.xml", null) { Root = In("a") }, await imports.LookAsync(In("a"), Cancel));
        Directory.CreateDirectory(In("empty"));
        Assert.Contains("has no Maven build", (await imports.LookAsync("empty", Cancel)).WhyNot, StringComparison.Ordinal);
        Assert.False(File.Exists(Registry));
        Assert.Equal(["own"], imports.Statuses.Select(one => one.Id));
        Assert.False(steered.IsAsked);

        await LinkAsync(imports, In("a"));
        byte[] written = File.ReadAllBytes(Registry);
        Assert.Equal("a is linked already.", (await imports.LookAsync(In("a"), Cancel)).WhyNot);
        Assert.Equal("b", (await imports.LookAsync("b", Cancel)).Path);
        Assert.Equal(written, File.ReadAllBytes(Registry));
    }

    [Fact]
    public async Task ALinkThatDoesNotReadAndOneWhoseFolderIsGoneAreThere()
    {
        await (await OpenedAsync("a")).DisposeAsync();
        JsonNode list = JsonNode.Parse(File.ReadAllText(Registry))!;
        list["links"]!.AsArray().Add(new JsonObject { ["path"] = 7 });
        File.WriteAllText(Registry, list.ToJsonString());

        LinkedImports imports = Imports();
        await imports.OpenAsync(Cancel).WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), one => one is { HasModel: true, ImportedAt: null, Condition: BuildCondition.Current });
        BuildStatus unread = Assert.Single(imports.Statuses, one => one.Condition == BuildCondition.Unread);
        Assert.StartsWith("The linked build ", unread.Reason, StringComparison.Ordinal);
        // What an agent is told is of the builds alone, as before.
        Assert.Equal([root, In("a")], imports.Standings.Select(one => one.Root), PathNames.Comparer);
        // Looked at as it is told of: a change of before the unlinking may be told of late.
        int without = 0;
        imports.LinksChanged += () =>
        {
            if (imports.Statuses.All(one => one.Condition != BuildCondition.Unread)) Interlocked.Increment(ref without);
        };
        Assert.Null(await imports.UnlinkAsync(unread, Cancel));
        await Wait.UntilAsync(() => Volatile.Read(ref without) > 0, "the unlinking to be told of");
        Assert.Equal([root, In("a")], imports.Statuses.Select(one => one.Root), PathNames.Comparer);

        Directory.Delete(In("a"), recursive: true);
        await imports.ReloadAsync(Key(imports, In("a")), Cancel).WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), one => one.Condition == BuildCondition.Unavailable);
        Assert.Equal("There is no folder a.", Status(imports, In("a")).Reason);
        Assert.Null(await imports.UnlinkAsync(Status(imports, In("a")), Cancel));
        Assert.Equal(["own"], imports.Statuses.Select(one => one.Id));
    }

    /// <summary>The list is read for an import, the link is taken out of it, and only then is what was read taken: the link does not come back by that.</summary>
    [Fact]
    public async Task ALinkUnlinkedWhileTheListIsTakenInStaysGone()
    {
        LinkedImports imports = await OpenedAsync("a");
        using ManualResetEventSlim read = new(), removed = new();
        int times = 0;
        imports.ListRead = () =>
        {
            if (Interlocked.Increment(ref times) > 1) return;
            read.Set();
            Assert.True(removed.Wait(Soon));
            // As long as the unlinking would take to have let the link go by now.
            SpinWait.SpinUntil(() => imports.Statuses.Count == 1, TimeSpan.FromMilliseconds(300));
        };
        imports.Removed = removed.Set;
        ConcurrentQueue<string> added = [];
        string had = Status(imports, In("a")).Id;
        imports.Dispatching = () =>
        {
            foreach (BuildStatus one in imports.Statuses.Where(one => one.Id != "own" && one.Id != had)) added.Enqueue(one.Id);
        };
        Task<WorkspaceSnapshot?> import = Task.Run(() => imports.ImportAsync(Cancel), Cancel);
        await Wait.UntilAsync(() => read.IsSet, "the list to be read");
        Assert.Null(await imports.UnlinkAsync(Status(imports, In("a")), Cancel).WaitAsync(Soon, Cancel));
        // What was read is taken by now. A later import reads the list again, and would let go of a link that had come back.
        Asked own = await NextAsync(root);
        Assert.Equal(["own"], imports.Statuses.Select(one => one.Id));
        Assert.Empty(added);
        own.Answer(LinkedWorkspaceTests.Answer(own));
        await import.WaitAsync(Soon, Cancel);
    }

    [Fact]
    public async Task LinksChangedTellsOfProgressOnlyWhereSomethingIsLinked()
    {
        LinkedImports imports = await OpenedAsync();
        int raised = 0;
        imports.LinksChanged += () => Interlocked.Increment(ref raised);
        Task<WorkspaceSnapshot?> own = imports.ImportAsync(Cancel);
        Asked running = await NextAsync(root);
        Assert.Equal(Noon, Status(imports, root).ImportingSince);
        // Of the base: SelectedBuild's five values, and nothing of the import.
        Assert.Equal(new BuildStanding(Path.GetFileName(root), root, JvmBuildSystem.Maven, "current", null), Assert.Single(imports.Standings));
        running.Answer(LinkedWorkspaceTests.Answer(running));
        await own.WaitAsync(Soon, Cancel);
        Assert.False(Status(imports, root).IsImporting);
        Assert.Equal(0, Volatile.Read(ref raised));

        await LinkAsync(imports, In("a"));
        await Wait.UntilAsync(() => Volatile.Read(ref raised) > 0);
        LinkedWorkspace view = imports.View;
        ConcurrentQueue<bool> told = [];
        imports.LinksChanged += () => told.Enqueue(Status(imports, In("a")).IsImporting);
        Task reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        running = await NextAsync(In("a"));
        await Wait.UntilAsync(() => told.Contains(true));
        Assert.Same(view, imports.View);
        running.Answer(LinkedWorkspaceTests.Answer(running));
        await reload.WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => told.LastOrDefault(true) is false);
    }

    /// <summary>One that listens late is told of what there was as something has it looked at, while the folder is open; closed, of nothing.</summary>
    [Fact]
    public async Task WhoeverListensLateIsToldWhileTheFolderIsOpenAndNeverAfter()
    {
        LinkedImports imports = await OpenedAsync("a");
        ConcurrentQueue<bool> changes = [];
        imports.Changed += _ => changes.Enqueue(imports.IsClosed);
        Task reload = imports.ReloadAsync(Key(imports, In("a")), Cancel);
        Asked running = await NextAsync(In("a"));
        await Wait.UntilAsync(() => !changes.IsEmpty);
        Assert.Equal([false], changes);
        using CancellationTokenRegistration heeded = running.Stopped.Register(() => running.Fail(new OperationCanceledException()));
        await imports.DisposeAsync().AsTask().WaitAsync(Soon, Cancel);
        await reload.WaitAsync(Soon, Cancel);
        WorkspaceTrust.TakeBack(root);
        Assert.Equal([false], changes);
    }

    // Trust.

    [Fact]
    public void TrustForOneFolderChangesNoAnswerForAnother()
    {
        string outer = In(), a = In("a"), inner = In("a", "inner"), b = In("b");
        TrustedFolders now = TrustedFolders.None.With([outer]).Declining([a, inner, b]);
        Assert.False(now.Trusts(a));
        TrustedFolders next = now.WithAlone(a);
        Assert.Equal((true, true, false, false), (next.Trusts(outer), next.Trusts(a), next.Trusts(inner), next.Trusts(b)));
        // Around it declined: it alone is trusted in that.
        next = TrustedFolders.None.With([outer]).Declining([a]).WithAlone(inner);
        Assert.Equal((false, true, false), (next.Trusts(a), next.Trusts(inner), next.Trusts(In("a", "other"))));

        TrustState kept = new TrustState { Trusted = [outer], Untrusted = [a, inner, b] }.WithAlone(a);
        Assert.Equal([outer], kept.Trusted);
        Assert.Equal([inner, b], kept.Untrusted);
        // The nearest answer holds.
        Assert.Equal((true, true, false), (new TrustState { Trusted = [outer], Untrusted = [a] }.Declines(a), new TrustState { Trusted = [outer], Untrusted = [a] }.Declines(inner), new TrustState { Trusted = [outer, inner], Untrusted = [a] }.Declines(inner)));
        Assert.Equal((false, false), (new TrustState { Trusted = [outer], Untrusted = [a] }.Declines(outer), new TrustState().Declines(a)));
        kept = new TrustState { Trusted = [outer], Untrusted = [a, b] }.WithAlone(inner);
        Assert.Equal([outer, inner], kept.Trusted);
        Assert.Equal([a, b], kept.Untrusted);
    }

    // The holder.

    private ProjectSession Session()
    {
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        ProjectSession session = new(root, () => build, () => tests, () => debug, null, () => new LinkedWorkspaceTests.Asking(steered), null, Path.Combine(state, WorkspaceModelCache.FileName));
        session.Linked.Clock = clock;
        opened.Add(session);
        return session;
    }

    private async Task<ProjectSession> SessionAsync(params string[] links)
    {
        ProjectSession session = Session();
        Task<WorkspaceSnapshot?> opening = session.OpenAsync(Cancel);
        await AnswerAsync(root);
        await opening.WaitAsync(Soon, Cancel);
        foreach (string link in links) await LinkAsync(session.Linked, In(link));
        return session;
    }

    private static LinkedBuildItem Item(LinkedBuildsState shown, string name) => shown.Builds.Single(one => one.Row.Name == name);

    [AvaloniaFact]
    public async Task OnlyTheRowThatChangedIsToldOnTheUiThreadAndNoneOnceLetGoOf()
    {
        ProjectSession session = await SessionAsync("a", "b");
        using LinkedBuildsState shown = new(session, () => (true, session.Linked.Statuses[1].Owner), _ => { }, clock);
        LinkedBuildItem a = Item(shown, "a"), b = Item(shown, "b");
        Assert.Equal(3, shown.Builds.Count);
        Assert.Equal((true, null, null), (shown.Builds[0].Row.IsOwn, shown.Builds[0].Row.Used, b.Row.Used));
        Assert.Equal("Used by the selected run configuration", a.Row.Used);
        List<string> told = [];
        bool isOff = false;
        foreach (LinkedBuildItem item in shown.Builds)
        {
            item.PropertyChanged += (_, _) =>
            {
                isOff |= !Dispatcher.UIThread.CheckAccess();
                told.Add($"{item.Row.Name}: {item.Row.Tag}");
            };
        }

        Task<string?> reload = shown.ReloadAsync(a.Row.Id);
        Asked running = await NextAsync(In("a"));
        await Wait.UntilAsync(() => a.Row.IsImporting);
        Assert.Equal("It is being imported already", await shown.ReloadAsync(a.Row.Id));
        // The seconds go on only while someone looks.
        Assert.Equal(0, clock.Timers);
        using (shown.Look())
        {
            Assert.Equal(1, clock.Timers);
            clock.Go(TimeSpan.FromSeconds(3));
            await Wait.UntilAsync(() => a.Row.Tag == "Importing, 3 s");
        }
        Assert.Equal(0, clock.Timers);
        running.Answer(LinkedWorkspaceTests.Answer(running));
        Assert.Null(await reload.WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => a.Row.Tag == "Up to date");
        Assert.False(isOff);
        Assert.DoesNotContain(told, one => !one.StartsWith("a: ", StringComparison.Ordinal));
        Assert.Contains("a: Importing, 3 s", told);
        Assert.Same(a, Item(shown, "a"));
        Assert.Same(b, Item(shown, "b"));

        shown.Dispose();
        told.Clear();
        Task late = session.Linked.ReloadAsync(Key(session.Linked, In("a")), Cancel);
        (await NextAsync(In("a"))).Fail(new ProjectHostFailed("It broke."));
        await late.WaitAsync(Soon, Cancel);
        // The very same event, heard by one that is not let go of.
        using LinkedBuildsState next = new(session, () => default, _ => { }, clock);
        await Wait.UntilAsync(() => Item(next, "a").Row.Tag == "Import failed");
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(told);
        Assert.Equal("Up to date", a.Row.Tag);
        Assert.Equal("The folder was closed", await shown.UnlinkAsync(a.Row.Id));
    }

    [AvaloniaFact]
    public async Task ABuildIsLinkedCancelledAndUnlinkedThroughIt()
    {
        ProjectSession session = await SessionAsync();
        TaskCompletionSource proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LinkedBuildsState shown = new(session, () => default, _ => { }, clock) { BeforeLink = _ => proceed.Task };
        Assert.False(shown.HasLinks);
        LinkCandidate a = await shown.LookAsync(In("a"), Cancel), b = await shown.LookAsync(In("b"), Cancel);
        Task<string?> linking = shown.LinkAsync(a);
        try { Assert.Equal("A build is being linked already", await shown.LinkAsync(b).WaitAsync(Soon, Cancel)); }
        finally { proceed.SetResult(); }
        Assert.Null(await linking.WaitAsync(Soon, Cancel));
        Asked running = await NextAsync(In("a"));
        await Wait.UntilAsync(() => shown.HasLinks && Item(shown, "a").Row.IsImporting);
        using (running.Stopped.Register(() => running.Fail(new OperationCanceledException()))) Assert.Null(await shown.CancelAsync(Item(shown, "a").Row.Id).WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => Item(shown, "a").Row.Tag == "Not imported");
        Assert.Equal("It is not being imported", await shown.CancelAsync(Item(shown, "a").Row.Id));
        Assert.Equal("It is the opened folder's own build, not a linked one", await shown.UnlinkAsync("own"));

        Task<string?> all = shown.ReloadAllAsync();
        Assert.Equal("All builds are being imported already", await shown.ReloadAllAsync());
        await AnswerAsync(root);
        await AnswerAsync(In("a"));
        Assert.Null(await all.WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => shown.Builds.All(one => one.Row.Tag == "Up to date"));
        string id = Item(shown, "a").Row.Id;
        Assert.Null(await shown.UnlinkAsync(id).WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => shown.Builds.Count == 1);
        Assert.Equal("The build is not linked any more", await shown.UnlinkAsync(id));
        Assert.True(File.Exists(Path.Combine(In("a"), "pom.xml")));
    }

    /// <summary>A reload whose import has ended, but which is not done yet with what follows it, is waited for: reloading all passes over no build that its row offers to reload.</summary>
    [AvaloniaFact]
    public async Task ReloadingAllWaitsForAReloadThatIsNearlyDone()
    {
        ProjectSession session = await SessionAsync("a");
        TaskCompletionSource rest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int own = 0;
        using LinkedBuildsState shown = new(session, () => default, _ => { }, clock)
        {
            ReloadOwn = async () =>
            {
                own++;
                await session.ImportOwnAsync();
                await rest.Task;
            },
        };
        string id = shown.Builds.Single(one => one.Row.IsOwn).Row.Id;
        Task<string?> first = shown.ReloadAsync(id);
        await AnswerAsync(root);
        await Wait.UntilAsync(() => session.Linked.Statuses.All(one => !one.IsImporting));
        Assert.False(first.IsCompleted);

        Task<string?> all = shown.ReloadAllAsync();
        await AnswerAsync(In("a"));
        Assert.Equal(1, own);
        rest.SetResult();
        await AnswerAsync(root).WaitAsync(Soon, Cancel);
        Assert.Null(await first.WaitAsync(Soon, Cancel));
        Assert.Null(await all.WaitAsync(Soon, Cancel));
        Assert.Equal(2, own);
    }

    /// <summary>A build whose row offers to reload it is reloaded, though its last reload is not done yet with what follows the import.</summary>
    [AvaloniaFact]
    public async Task AReloadThatTheRowOffersIsNotRefusedForTheLast()
    {
        ProjectSession session = await SessionAsync();
        TaskCompletionSource rest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LinkedBuildsState shown = new(session, () => default, _ => { }, clock)
        {
            ReloadOwn = async () =>
            {
                await session.ImportOwnAsync();
                await rest.Task;
            },
        };
        string id = shown.Builds.Single(one => one.Row.IsOwn).Row.Id;
        Task<string?> first = shown.ReloadAsync(id);
        Asked running = await NextAsync(root);
        // Until the UI has observed the start, the initial row also offers Reload.
        await Wait.UntilAsync(() => shown.Builds.Single(one => one.Row.IsOwn).Row.IsImporting);
        running.Answer(LinkedWorkspaceTests.Answer(running));
        await Wait.UntilAsync(() => shown.Builds.Single(one => one.Row.IsOwn).Row.WhyNotReload is null);
        Task<string?> second = shown.ReloadAsync(id);
        Assert.False(first.IsCompleted || second.IsCompleted);
        rest.SetResult();
        await AnswerAsync(root).WaitAsync(Soon, Cancel);
        Assert.Null(await first.WaitAsync(Soon, Cancel));
        Assert.Null(await second.WaitAsync(Soon, Cancel));
    }

    /// <summary>A window has one for the folder it has open, and lets go of it with that.</summary>
    [AvaloniaFact]
    public async Task AWindowHasOneForItsFolderAlone()
    {
        bool servers = EditorWindow.StartsLanguageServersOnOpen;
        EditorWindow.StartsLanguageServersOnOpen = false;
        EditorWindow window = new(null) { WorkspaceImporter = () => new LinkedWorkspaceTests.Asking(steered), WorkspaceCache = Path.Combine(state, WorkspaceModelCache.FileName) };
        try
        {
            window.Show();
            Assert.Null(window.LinkedBuilds);
            Task opening = window.OpenWorkspaceAsync(root, Cancel);
            await AnswerAsync(root);
            await Wait.ForTaskAsync(opening, Soon);
            LinkedBuildsState first = window.LinkedBuilds!;
            await Wait.UntilAsync(() => first.Builds[0].Row.Tag == "Up to date");
            Assert.Null(first.WhyNotLink);

            opening = window.OpenWorkspaceAsync(In("a"), Cancel);
            await AnswerAsync(In("a"));
            await Wait.ForTaskAsync(opening, Soon);
            LinkedBuildsState second = window.LinkedBuilds!;
            Assert.NotSame(first, second);
            Assert.Equal(("The folder was closed", null), (first.WhyNotLink, second.WhyNotLink));
            Assert.Equal(Path.GetFileName(root), first.Builds[0].Row.Name);
            Assert.Equal("a", second.Builds[0].Row.Name);

            await window.CloseProjectAsync();
            Assert.Null(window.LinkedBuilds);
            Assert.Equal("The folder was closed", second.WhyNotLink);
        }
        finally
        {
            window.Close();
            EditorWindow.StartsLanguageServersOnOpen = servers;
        }
    }

    [AvaloniaFact]
    public async Task TrustGivenToOneLinkIsThatLinksAlone()
    {
        ProjectSession session = await SessionAsync("a", "b");
        List<string> kept = [];
        using LinkedBuildsState shown = new(session, () => default, kept.Add, clock);
        Assert.Equal("It is trusted already", await shown.TrustAsync(Item(shown, "a").Row.Id));
        WorkspaceTrust.Decline(In("a"), In("b"));
        await Wait.UntilAsync(() => Item(shown, "a").Row.Tag == "Not trusted" && Item(shown, "b").Row.Tag == "Not trusted");
        Assert.True(session.IsTrusted);

        Assert.Null(await shown.TrustAsync(Item(shown, "a").Row.Id).WaitAsync(Soon, Cancel));
        // Its model was kept and its files are the same, so nothing is evaluated.
        await Wait.UntilAsync(() => Item(shown, "a").Row.Tag == "Up to date");
        Assert.Equal([In("a")], kept, PathNames.Comparer);
        Assert.Equal((true, false, "Not trusted"), (WorkspaceTrust.Trusts(In("a")), WorkspaceTrust.Trusts(In("b")), Item(shown, "b").Row.Tag));
        Assert.False(steered.IsAsked);

        WorkspaceTrust.TakeBack(root);
        Assert.Equal("The opened folder is not trusted", await shown.TrustAsync(Item(shown, "b").Row.Id));
        Assert.False(WorkspaceTrust.Trusts(In("b")));
        Assert.Equal("The opened folder is not trusted", shown.WhyNotLink);
    }

    // What a row says while imports cross.

    /// <summary>A cancelled reload of the opened folder's build is no failure: with links the model is as good as it was. Without one it stays older, as it was before there were
    /// links, and the row says that too. What failed before is a failure still.</summary>
    [AvaloniaTheory]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task ACancelledReloadOfTheOpenedBuildAndItsRowAgree(bool isLinked, bool hadFailed, bool fromRow)
    {
        ProjectSession session = await SessionAsync(isLinked ? ["a"] : []);
        using LinkedBuildsState shown = new(session, () => default, _ => { }, clock);
        LinkedBuildItem own = shown.Builds[0];
        if (hadFailed)
        {
            Task<string?> failing = shown.ReloadAsync(own.Row.Id);
            (await NextAsync(root)).Fail(new ProjectHostFailed("It broke."));
            Assert.Null(await failing.WaitAsync(Soon, Cancel));
        }
        Assert.Equal(hadFailed, session.IsStale);

        // One that gave way to the one that is cancelled takes nothing from what was known before both.
        Task gaveWay = session.ImportOwnAsync(Cancel);
        Asked first = await NextAsync(root);
        using CancellationTokenRegistration left = first.Stopped.Register(() => first.Fail(new OperationCanceledException()));
        using CancellationTokenSource stop = new();
        Task reload = session.ImportOwnAsync(stop.Token);
        Asked running = await NextAsync(root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gaveWay.WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => own.Row.IsImporting);
        Assert.True(session.IsStale);
        using CancellationTokenRegistration heeded = running.Stopped.Register(() => running.Fail(new OperationCanceledException()));
        if (fromRow) Assert.Null(await shown.CancelAsync(own.Row.Id));
        else await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reload.WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => !own.Row.IsImporting && !session.IsImporting);

        Assert.Equal(!isLinked || hadFailed, session.IsStale);
        Assert.Equal(hadFailed ? ("Import failed", "It broke. Using the model from 12:00")
            : isLinked ? ("Up to date", "Imported 12:00") : ("Out of date", "Its import was cancelled. Using the model from 12:00"), (own.Row.Tag, own.Row.Detail));
        Task again = shown.ReloadAsync(own.Row.Id);
        await AnswerAsync(root);
        await again.WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => own.Row.Tag == "Up to date");
        Assert.False(session.IsStale);
    }

    /// <summary>A success that is heard of only once a newer import has ended: a failure of that one stays what is said, a cancel of it says nothing, and the time is the model's own.</summary>
    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("all stopped")]
    public async Task ASuccessHeardOfLateTakesNothingFromANewerWord(string newer)
    {
        LinkedImports imports = await OpenedAsync();
        WorkspaceImportSession? made = null;
        imports.Made = session => made = session;
        await LinkAsync(imports, In("a"));
        JvmOwnerKey key = Key(imports, In("a"));
        Task older = imports.ReloadAsync(key, Cancel);
        (await NextAsync(In("a"))).Fail(new ProjectHostFailed("An older one."));
        await older.WaitAsync(Soon, Cancel);
        Assert.True(Status(imports, In("a")).HasFailed);

        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim let = new();
        long late = made!.LastBegun + 1;
        made.Ending = ending =>
        {
            if (ending.Generation != late) return;
            reached.TrySetResult();
            let.Wait(Soon);
        };
        clock.Go(TimeSpan.FromMinutes(1));
        Task first = imports.ReloadAsync(key, Cancel);
        JdkRequirement needed = new(null, 21, null);
        try
        {
            await AnswerAsync(In("a"));
            await reached.Task.WaitAsync(Soon, Cancel);
            clock.Go(TimeSpan.FromMinutes(1));
            Task second = imports.ReloadAsync(key, Cancel);
            Asked running = await NextAsync(In("a"));
            using CancellationTokenRegistration heeded = running.Stopped.Register(() => running.Fail(new OperationCanceledException()));
            if (newer == "failed") running.Fail(new ProjectHostFailed("It broke.", missingJdk: needed));
            else if (newer == "cancelled") await imports.CancelAsync(key, "Cancel was pressed");
            else await imports.CancelAsync("Stop was pressed");
            await second.WaitAsync(Soon, Cancel);
        }
        finally
        {
            let.Set();
        }
        await first.WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), build => !build.IsImporting);
        BuildStatus now = Status(imports, In("a"));
        Assert.Equal(newer == "failed" ? (BuildCondition.Stale, "It broke.", true, needed) : (BuildCondition.Current, null, false, null), (now.Condition, now.Reason, now.HasFailed, now.MissingJdk));
        Assert.Equal(Noon.AddMinutes(1), now.ImportedAt);
    }

    /// <summary>A link that is trusted again and has no kept model is imported, and its row says so and offers Cancel from then on; cancelled, it is one that was not imported.</summary>
    [AvaloniaFact]
    public async Task ALinkImportedAsItsTrustReturnsIsSaidToBe()
    {
        ProjectSession session = await SessionAsync("a");
        using LinkedBuildsState shown = new(session, () => default, _ => { }, clock);
        LinkedBuildItem row = Item(shown, "a");
        string[] Kept() => Directory.GetFiles(state, LinkedImports.CachePrefix + "*.json");
        await Wait.UntilAsync(() => Kept().Length == 1);
        WorkspaceTrust.DeclineAlone(In("a"));
        await Wait.UntilAsync(() => row.Row.Tag == "Not trusted");
        Assert.Equal(("It is not being imported", null), (row.Row.WhyNotCancel, row.Row.WhyNotTrust));
        foreach (string file in Kept()) File.Delete(file);

        Assert.Null(await shown.TrustAsync(row.Row.Id).WaitAsync(Soon, Cancel));
        Asked running = await NextAsync(In("a"));
        using CancellationTokenRegistration heeded = running.Stopped.Register(() => running.Fail(new OperationCanceledException()));
        await Wait.UntilAsync(() => row.Row.Tag == "Importing, 0 s");
        Assert.Equal((true, null, "It is trusted already", string.Empty), (row.Row.IsImporting, row.Row.WhyNotCancel, row.Row.WhyNotTrust, row.Row.Detail));

        Assert.Null(await shown.CancelAsync(row.Row.Id).WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => row.Row.Tag == "Not imported");
        Assert.Equal((false, null, "Cancel was pressed."), (row.Row.IsImporting, row.Row.WhyNotReload, row.Row.Detail));
        Task again = shown.ReloadAsync(row.Row.Id);
        await AnswerAsync(In("a"));
        await again.WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => row.Row.Tag == "Up to date");

        // Taken back once more, it is said again.
        WorkspaceTrust.DeclineAlone(In("a"));
        await Wait.UntilAsync(() => row.Row.Tag == "Not trusted" && row.Row.WhyNotTrust is null);
    }

    /// <summary>A link can be seen, and cancelled, before its import is begun: that import never is.</summary>
    [Fact]
    public async Task ACancelBetweenTheListingAndTheImportIsHeard()
    {
        LinkedImports imports = await OpenedAsync();
        BuildStatus? seen = null;
        imports.Dispatching = () =>
        {
            if (seen is not null || imports.Statuses.FirstOrDefault(one => PathNames.Same(one.Root, In("a"))) is not { } now) return;
            seen = now;
            CancelNow(imports, now.Owner!);
        };
        Assert.Null(await imports.LinkBuildAsync(In("a"), Cancel));
        await UntilAsync(imports, In("a"), build => !build.IsImporting || steered.IsAsked);
        Assert.False(steered.IsAsked);
        Assert.True(seen!.IsImporting);
        Assert.Equal((BuildCondition.NotImported, false), (Status(imports, In("a")).Condition, Status(imports, In("a")).HasFailed));

        Task again = imports.ReloadAsync(seen.Owner!, Cancel);
        await AnswerAsync(In("a"));
        await again.WaitAsync(Soon, Cancel);
        await UntilAsync(imports, In("a"), build => build.Condition == BuildCondition.Current);
    }

    private static void CancelNow(LinkedImports imports, JvmOwnerKey owner) => Assert.True(imports.CancelAsync(owner, "Cancel was pressed").Wait(Soon, CancellationToken.None));

    // What was meant: an answer is for the link and the build it was asked for.

    private const string Gone = "The build is not linked any more";

    [AvaloniaTheory]
    [InlineData("as it was")]
    [InlineData("read again")]
    [InlineData("linked anew")]
    [InlineData("another build")]
    public async Task AnUnlinkIsOfTheLinkItWasAskedFor(string how)
    {
        ProjectSession session = await SessionAsync("a", "b");
        using LinkedBuildsState shown = new(session, () => default, _ => { }, clock);
        string id = Item(shown, "a").Row.Id;
        BuildStatus asked = Status(session.Linked, In("a"));
        bool same = how is "as it was" or "read again";
        if (how == "read again")
        {
            Task<string?> reload = shown.ReloadAsync(id);
            await AnswerAsync(In("a"));
            Assert.Null(await reload.WaitAsync(Soon, Cancel));
        }
        else if (!same)
        {
            Assert.Null(await session.Linked.UnlinkAsync(asked, Cancel));
            if (how == "another build")
            {
                File.Delete(In("a", "pom.xml"));
                File.WriteAllText(In("a", "build.gradle"), string.Empty);
            }
            Assert.Null(await session.Linked.LinkBuildAsync(In("a"), Cancel));
            (await NextAsync(In("a"))).Fail(new ProjectHostFailed("It broke."));
        }
        // By the list's own lock first, then as the window asks.
        if (!same) Assert.Equal(Gone, await session.Linked.UnlinkAsync(asked, Cancel));
        Assert.Equal(same ? null : Gone, await shown.UnlinkAsync(id).WaitAsync(Soon, Cancel));
        Assert.Equal(same ? (string[])[In("b")] : [In("b"), In("a")], session.Linked.Links.Select(link => link.Build!.Root), PathNames.Comparer);
    }

    /// <summary>Trust is looked at on a worker, held here: what changed by then keeps it from being given and from being kept.</summary>
    [AvaloniaTheory]
    [InlineData("nothing", null)]
    [InlineData("closed", "The folder was closed")]
    [InlineData("unlinked", Gone)]
    [InlineData("refused", "Its folder was refused again meanwhile")]
    [InlineData("junction", "Its folder is not there any more, or leads elsewhere")]
    [InlineData("folder", "The opened folder is not trusted")]
    public async Task TrustIsGivenAndKeptOnlyAsThingsStandThen(string meanwhile, string? whyNot)
    {
        ProjectSession session = await SessionAsync("a");
        List<string> kept = [];
        bool refused = false;
        session.Linked.Refuses = _ => refused;
        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously), let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LinkedBuildsState shown = new(session, () => default, kept.Add, clock) { Trusting = () => { reached.TrySetResult(); return let.Task; } };
        WorkspaceTrust.Decline(In("a"));
        await Wait.UntilAsync(() => Item(shown, "a").Row.Tag == "Not trusted");
        BuildStatus asked = Status(session.Linked, In("a"));
        Task<string?> trusting = shown.TrustAsync(Item(shown, "a").Row.Id);
        await reached.Task.WaitAsync(Soon, Cancel);
        switch (meanwhile)
        {
            case "closed": shown.Dispose(); break;
            case "unlinked": Assert.Null(await session.Linked.UnlinkAsync(asked, Cancel)); break;
            case "refused": refused = true; break;
            case "folder": WorkspaceTrust.TakeBack(root); break;
            case "junction":
                Directory.Move(In("a"), In("moved"));
                ModelWindow.LinkFolder(In("a"), In("moved"));
                break;
        }
        let.SetResult();
        string? said = await trusting.WaitAsync(Soon, Cancel);
        // By the folder's own name, not by where it leads.
        if (meanwhile == "junction") Directory.Delete(In("a"));
        Assert.Equal((whyNot, whyNot is null, whyNot is null ? 1 : 0), (said, WorkspaceTrust.Trusts(In("a")), kept.Count));
    }

    [Fact]
    public async Task AKeptRefusalIsAskedBeforeAnythingOfTheFolderIsRead()
    {
        LinkedImports imports = await OpenedAsync();
        Directory.CreateDirectory(In("empty"));
        Assert.Contains("has no Maven build", (await imports.LookAsync("empty", Cancel)).WhyNot, StringComparison.Ordinal);
        imports.Refuses = folder => PathNames.Within(folder, In("empty")) || PathNames.Within(folder, In("a"));
        // Once read, it would be said to have no build.
        Assert.Equal("empty is not trusted, so its build is not read.", (await imports.LookAsync("empty", Cancel)).WhyNot);
        string? linked = await imports.LinkBuildAsync(In("a"), Cancel);
        if (linked is null) (await NextAsync(In("a"))).Fail(new ProjectHostFailed("It broke."));
        Assert.Equal(("a is not trusted, so its build is not read.", 0), (linked, imports.Links.Count));
        Assert.Null((await imports.LookAsync("b", Cancel)).WhyNot);
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("tool")]
    [InlineData("entry")]
    [InlineData("gone")]
    [InlineData("alias")]
    public async Task TheBuildThatWasShownIsLinkedOrNone(string changed)
    {
        LinkedImports imports = await OpenedAsync();
        if (changed == "entry")
        {
            File.Delete(In("a", "pom.xml"));
            File.WriteAllText(In("a", "build.gradle"), string.Empty);
        }
        if (changed == "alias") ModelWindow.LinkFolder(In("alias"), In("a"));
        LinkCandidate shown = await imports.LookAsync(changed == "alias" ? "alias" : "a", Cancel);
        Assert.Equal((null, In("a")), (shown.WhyNot, shown.Root));
        switch (changed)
        {
            case "tool":
                File.Delete(In("a", "pom.xml"));
                File.WriteAllText(In("a", "build.gradle"), string.Empty);
                break;
            case "entry": File.WriteAllText(In("a", "settings.gradle"), string.Empty); break;
            case "gone": File.Delete(In("a", "pom.xml")); break;
            case "alias":
                Directory.Delete(In("alias"));
                ModelWindow.LinkFolder(In("alias"), In("b"));
                break;
        }
        string? whyNot = await imports.LinkBuildAsync(shown, Cancel);
        if (imports.Links.Count > 0) (await steered.NextAsync()).Fail(new ProjectHostFailed("It broke."));
        Assert.Equal(changed == "nothing" ? (null, 1) : (LinkCandidate.Changed, 0), (whyNot, imports.Links.Count));
    }

    /// <summary>A kept refusal that nobody put in force before the list was read, as the list did not read then or another window linked the folder since, holds the link all the same.</summary>
    [Fact]
    public async Task AKeptRefusalHoldsALinkThatIsFoundInTheList()
    {
        await (await OpenedAsync("a", "b")).DisposeAsync();
        LinkedImports imports = Imports();
        imports.Refuses = folder => PathNames.Same(folder, In("a"));
        try
        {
            // Both are to be read anew, the refused one first; the opened folder's own model is kept.
            foreach (string link in new[] { "a", "b" }) Pom(In(link), "<project><!-- another --></project>");
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
            await AnswerAsync(In("b"));
            await opening.WaitAsync(Soon, Cancel);
            await UntilAsync(imports, In("b"), one => one.Condition == BuildCondition.Current);
            await UntilAsync(imports, In("a"), one => one.Condition == BuildCondition.Untrusted);
        }
        finally
        {
            WorkspaceTrust.ForgetAlone(In("a"));
        }
    }

    /// <summary>The answers as 0.6.3 kept them (its <c>TrustState</c>, which had no folders trusted alone) stand, and one trusted alone is put beside them.</summary>
    [AvaloniaFact]
    public void TheTrustOfTheLastReleaseIsReadAndKept()
    {
        string folder = Directory.CreateDirectory(Path.Combine(state, "last-release")).FullName, a = In("a"), b = In("b"), inner = In("b", "inner");
        File.WriteAllText(Path.Combine(folder, "trust.json"), $$"""{ "version": 1, "trusted": [ {{System.Text.Json.JsonSerializer.Serialize(a)}} ], "untrusted": [ {{System.Text.Json.JsonSerializer.Serialize(b)}} ] }""");
        for (int opened = 1; opened <= 2; opened++)
        {
            StateStore store = StateStore.Open(folder);
            try
            {
                Assert.Equal(opened == 1 ? [a] : [a, inner], store.Trust.Value.Trusted);
                Assert.Equal([b], store.Trust.Value.Untrusted);
                Assert.Equal(opened == 1 ? [] : [inner], store.Trust.Value.Alone);
                if (opened == 1) store.Trust.Set(store.Trust.Value.WithAlone(inner));
            }
            finally
            {
                store.Release();
            }
        }
    }

    /// <summary>A link trusted alone inside a refused folder stays trusted alone as the app starts, though the refusal around it was forgotten since: its repository is asked of.</summary>
    [AvaloniaFact]
    public void TrustForOneFolderStaysItsOwnOnceTheRefusalAroundItIsForgotten()
    {
        Directory.CreateDirectory(In(".git"));
        string a = In("a"), inner = In("a", "inner");
        FieldInfo folders = typeof(WorkspaceTrust).GetField("folders", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? before = folders.GetValue(null);
        StateStore store = StateStore.Open(Path.Combine(state, "alone"));
        try
        {
            store.Trust.Set(new TrustState { Untrusted = [a] }.WithAlone(inner).Forgotten(a));
            store.Release();
            store = StateStore.Open(Path.Combine(state, "alone"));
            folders.SetValue(null, TrustedFolders.None);
            EditorWindow.TrustKept(store);
            Assert.Equal((true, false, false), (WorkspaceTrust.Trusts(inner), WorkspaceTrust.Trusts(a), WorkspaceTrust.Trusts(root)));
            // Trusted by itself from then on, it is trusted with its repository, as any folder is.
            store.Trust.Set(store.Trust.Value.With(inner));
            folders.SetValue(null, TrustedFolders.None);
            EditorWindow.TrustKept(store);
            Assert.True(WorkspaceTrust.Trusts(root));
        }
        finally
        {
            store.Release();
            folders.SetValue(null, before);
        }
    }

    /// <summary>In a Git repository, whose top is trusted: a refusal and its return, from Settings and as the app starts, are of the one folder.</summary>
    [AvaloniaFact]
    public void ARefusalInARepositoryIsOfItsFolderAlone()
    {
        Directory.CreateDirectory(In(".git"));
        string a = In("a"), b = In("b"), inner = In("a", "inner");
        void Stand(bool ofRoot, bool ofA, bool ofInner, bool ofB) =>
            Assert.Equal((ofRoot, ofA, ofInner, ofB), (WorkspaceTrust.Trusts(root), WorkspaceTrust.Trusts(a), WorkspaceTrust.Trusts(inner), WorkspaceTrust.Trusts(b)));
        TrustState Changed(TrustState kept, TrustState now) => EditorWindow.PutInForce(kept, kept, now);

        WorkspaceTrust.DeclineAlone(inner, b);
        Stand(true, true, false, false);
        TrustState kept = new() { Trusted = [root], Untrusted = [inner, b] };
        kept = Changed(kept, kept.Forgotten(inner));
        Stand(true, true, true, false);
        Assert.Equal([b], kept.Untrusted);

        WorkspaceTrust.DeclineAlone(inner);
        kept = new() { Trusted = [root], Untrusted = [inner, b] };
        kept = Changed(kept, kept.With(b));
        Stand(true, true, false, true);
        Assert.Equal([inner], kept.Untrusted);

        // One trusted in a refused one, and trusted no more.
        WorkspaceTrust.ForgetAlone(inner);
        WorkspaceTrust.DeclineAlone(a);
        WorkspaceTrust.TrustAlone(inner);
        Stand(true, false, true, true);
        kept = new() { Trusted = [root, inner], Untrusted = [a] };
        Changed(kept, kept.Forgotten(inner));
        Stand(true, false, false, true);

        // As the app starts, with the folder around them trusted no more.
        WorkspaceTrust.TakeBack(root);
        StateStore store = StateStore.Open(Path.Combine(state, "person"));
        try
        {
            store.Trust.Set(new TrustState { Trusted = [inner], Untrusted = [a] });
            EditorWindow.TrustKept(store);
            Stand(false, false, true, false);
        }
        finally
        {
            store.Release();
        }
    }
}
