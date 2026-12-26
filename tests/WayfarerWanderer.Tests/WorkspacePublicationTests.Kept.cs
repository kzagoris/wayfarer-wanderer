using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>An import that finds the model there is: the session keeps the very object, and takes from the import what is new of it (when it was, the files' stamps, the watcher, the cache).</summary>
public sealed partial class WorkspacePublicationTests
{
    /// <summary>The build file with other stamps: its length is another each time.</summary>
    private void Touch(int more = 1) => File.WriteAllText(Pom, $"<project>{new string('\n', more)}</project>");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnImportThatFindsTheSameModelLeavesTheVeryOneThereWas(bool same)
    {
        WorkspaceImportSession session = Session();
        int prepared = 0;
        session.Prepared += _ => Interlocked.Increment(ref prepared);
        WorkspaceSnapshot first = (await ImportAsync(session, asked => Answer(asked, "one")))!;
        await Wait.UntilAsync(() => Volatile.Read(ref prepared) == 1);
        WorkspaceImportSession.ModelHold hold = session.Hold()!;
        Touch();
        WorkspaceSnapshot second = (await ImportAsync(session, asked => Answer(asked, same ? "one" : "two")))!;
        Assert.NotNull(await session.WhenPreparedAsync());
        Assert.Same(second, session.State.Current);
        Assert.Equal(same, ReferenceEquals(first, second));
        Assert.Equal((same, !same, same ? HoldEnd.None : HoldEnd.Replaced), (hold.IsSame(session.Hold()!), hold.IsReplaced, hold.End));
        Assert.Equal(2, session.Taken);
        // A third that is another model has its own answers told of: by then those of the second would have been, had they been made again.
        await ImportAsync(session, asked => Answer(asked, "three"));
        await session.WhenPreparedAsync();
        await Wait.UntilAsync(() => Volatile.Read(ref prepared) >= (same ? 2 : 3));
        Assert.Equal(same ? 2 : 3, prepared);
        Assert.Equal(["1 started", "1 Succeeded", "2 started", "2 Succeeded", "3 started", "3 Succeeded"], told.Where(line => line != "inputs"));
    }

    [Fact]
    public async Task AModelFoundAgainAfterAFailureIsOldNoMore()
    {
        WorkspaceImportSession session = Session();
        WorkspaceSnapshot first = (await ImportAsync(session, asked => Answer(asked, "one")))!;
        Task<WorkspaceSnapshot?> failing = session.RefreshAsync(root, Cancel);
        (await importer.NextAsync()).Fail(new InvalidDataException("no"));
        await Assert.ThrowsAsync<InvalidDataException>(() => failing);
        Assert.True(session.State.IsStale);
        Assert.Equal(1, session.Taken);
        Assert.Same(first, await ImportAsync(session, asked => Answer(asked, "one")));
        Assert.False(session.State.IsStale);
    }

    [Fact]
    public async Task WhenAModelWasFoundAgainIsWhenItWasImported()
    {
        DateTimeOffset now = new(2026, 12, 25, 14, 0, 0, TimeSpan.Zero);
        using WorkspaceImportSession session = new(importer) { Now = () => now };
        WorkspaceSnapshot first = (await ImportAsync(session, asked => Answer(asked, "one")))!;
        Assert.Equal(now, session.Hold()!.AcceptedAt);
        now = now.AddMinutes(2);
        Assert.Same(first, await ImportAsync(session, asked => Answer(asked, "one")));
        Assert.Equal(now, session.Hold()!.AcceptedAt);
    }

    /// <summary>The watcher is of the newer stamps: one of the older would tell of a change that was imported already.</summary>
    [Fact]
    public async Task AModelFoundAgainIsWatchedAsItWasFoundLast()
    {
        WorkspaceImportSession session = Session();
        WorkspaceSnapshot first = (await ImportAsync(session, asked => Answer(asked, "one")))!;
        Assert.Same(first, await ImportAsync(session, asked => Answer(asked, "one")));
        Assert.Equal([true, false], watchers.Select(watcher => watcher.IsDisposed));
        Touch();
        await Wait.UntilAsync(() => told.Contains("inputs"));
    }

    /// <summary>What is kept for the next open has the newest stamps, though the write of the first import ends after that of the second.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AModelFoundAgainIsKeptWithItsNewestStamps(bool backwards)
    {
        WorkspaceImportSession session = Session();
        TaskCompletionSource writing = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        session.Replacing = _ =>
        {
            if (Interlocked.Increment(ref writes) != 1 || !backwards) return;
            writing.TrySetResult();
            release.Task.Wait(Cancel);
        };
        Task<WorkspaceSnapshot?> older = session.RefreshAsync(root, Cancel);
        Asked first = await importer.NextAsync();
        first.Answer(Answer(first, "one"));
        try
        {
            if (backwards) await writing.Task.WaitAsync(Cancel);
            else await older;
            Touch();
            Assert.False(!backwards && WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)!.Current);
            WorkspaceSnapshot? had = session.State.Current;
            Assert.Same(had, await ImportAsync(session, asked => Answer(asked, "one")));
            Assert.True(WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)!.Current);
        }
        finally
        {
            release.TrySetResult();
        }
        await older;
        Assert.Equal(2, writes);
        Assert.True(WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)!.Current);
    }

    /// <summary>A module that fails keeps its Android variant only where no other build file is another than when the variant was last chosen so, which was as the model was found again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatFailsAfterAModelWasFoundAgainIsJudgedByTheNewestStamps(bool changedSince)
    {
        WorkspaceCandidate Android(Asked asked)
        {
            WorkspaceCandidate made = Answer(asked, "one");
            JvmPlatforms platforms = new([], [], []) { Android = new(["debug", "release"]) { Selected = "debug", SelectedBy = JvmOptionOrigin.Inferred } };
            return new(made.Snapshot with { Modules = [made.Snapshot.Modules[0] with { Platforms = platforms }] }, made.Payload);
        }
        WorkspaceImportSession session = Session();
        WorkspaceSnapshot first = (await ImportAsync(session, Android))!;
        Touch();
        Assert.Same(first, await ImportAsync(session, Android));
        if (changedSince) Touch(2);
        WorkspaceSnapshot failed = (await ImportAsync(session, asked => Answer(asked.Generation, Module(root, "core", "one", "It does not read", sources: false))))!;
        Assert.NotSame(first, failed);
        Assert.Equal([first.Modules[0].Key], failed.Retained);
        Assert.Equal(changedSince ? null : "debug", failed.Modules[0].Platforms?.Android?.Selected);
        // The same failure again is the same model.
        Assert.Same(failed, await ImportAsync(session, asked => Answer(asked.Generation, Module(root, "core", "one", "It does not read", sources: false))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AModelOfAnEarlierRunThatTheFirstImportFindsStays(bool same)
    {
        WorkspaceImportSession earlier = Session();
        await ImportAsync(earlier, asked => Answer(asked, "one"));
        earlier.Dispose();
        Touch();
        WorkspaceImportSession session = Session();
        Task<WorkspaceSnapshot?> opening = session.OpenAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        WorkspaceSnapshot restored = session.State.Current!;
        WorkspaceImportSession.ModelHold hold = session.Hold()!;
        Assert.Equal((true, null), (hold.IsStale, hold.AcceptedAt));
        asked.Answer(Answer(asked, same ? "one" : "two"));
        WorkspaceSnapshot opened = (await opening)!;
        Assert.Same(opened, session.State.Current);
        Assert.Equal((same, same), (ReferenceEquals(restored, opened), hold.IsSame(session.Hold()!)));
        Assert.False(session.State.IsStale);
        Assert.NotNull(session.Hold()!.AcceptedAt);
        Assert.NotNull(await session.WhenPreparedAsync());
        Assert.True(WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)!.Current);
    }

    /// <summary>A comparison that fails says nothing of the model, and one of a folder whose trust was taken back meanwhile is of a model that was let go.</summary>
    [Theory]
    [InlineData("nothing", true)]
    [InlineData("the comparison fails", false)]
    [InlineData("trust was taken back and given again", false)]
    public async Task InDoubtTheNewerModelIsTaken(string what, bool stays)
    {
        WorkspaceImportSession session = Session();
        WorkspaceSnapshot first = (await ImportAsync(session, asked => Answer(asked, "one")))!;
        WorkspaceImportSession.ModelHold hold = session.Hold()!;
        if (what == "the comparison fails") session.IsEqual = (_, _) => throw new InvalidOperationException("no");
        if (what.StartsWith("trust", StringComparison.Ordinal))
        {
            WorkspaceTrust.TakeBack(root);
            WorkspaceTrust.Trust(root);
        }
        WorkspaceSnapshot second = (await ImportAsync(session, asked => Answer(asked, "one")))!;
        Assert.Same(second, session.State.Current);
        Assert.Equal((stays, stays), (ReferenceEquals(first, second), hold.IsSame(session.Hold()!)));
        Assert.Equal(1, Watchers);
        Assert.False(session.State.IsStale);
    }

    /// <summary>The same words may name another folder by now: a link in a path of the model leads elsewhere, and all that was made of the older one, by the folders' own names, is of the wrong place. So is it
    /// where nothing was made that could tell.</summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("source")]
    [InlineData("output")]
    [InlineData("module")]
    [InlineData("no index")]
    public async Task AModelWhosePathsLeadElsewhereIsAnother(string what)
    {
        string canonical = PathNames.Canonical(root), link = Path.Combine(canonical, "link");
        foreach (string folder in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(canonical, folder));
            File.WriteAllText(Path.Combine(canonical, folder, "Of.java"), "class Of { }\n");
        }
        WorkspaceDiskTests.LinkFolder(link, Path.Combine(canonical, "a"), isJunction: OperatingSystem.IsWindows());
        WorkspaceCandidate Linked(Asked asked)
        {
            WorkspaceCandidate made = Answer(asked, "one");
            JvmModule module = made.Snapshot.Modules[0];
            string plain = Path.Combine(canonical, "plain");
            JvmSourceSet set = new("core:main", "main", false, [new(what is "source" or "nothing" ? link : plain, JvmSourceKind.MainJava)], [what == "output" ? link : Path.Combine(canonical, "out")], [], []) { Key = new(module.Key, "main") };
            return new(made.Snapshot with { Modules = [module with { Root = what == "module" ? link : module.Root, SourceSets = [set] }] }, made.Payload);
        }
        WorkspaceImportSession session = Session();
        if (what == "no index") WorkspaceQueries.Starting.Value = _ => throw new IOException("no");
        WorkspaceSnapshot first = (await ImportAsync(session, Linked))!;
        Assert.Equal(what == "no index", await session.WhenPreparedAsync() is null);
        WorkspaceQueries.Starting.Value = null;
        if (what is not ("nothing" or "no index"))
        {
            Assert.Same(first, await ImportAsync(session, Linked));
            Directory.Delete(link);
            WorkspaceDiskTests.LinkFolder(link, Path.Combine(canonical, "b"), isJunction: OperatingSystem.IsWindows());
        }
        WorkspaceSnapshot second = (await ImportAsync(session, Linked))!;
        Assert.Equal(what == "nothing", ReferenceEquals(first, second));
        Assert.Same(second, session.State.Current);
        if (what == "source") Assert.Equal((false, true), (first.Queries.Has(Path.Combine(canonical, "b", "Of.java")), second.Queries.Has(Path.Combine(canonical, "b", "Of.java"))));
        Assert.Same(second, await ImportAsync(session, Linked));
        Directory.Delete(link);
    }
}
