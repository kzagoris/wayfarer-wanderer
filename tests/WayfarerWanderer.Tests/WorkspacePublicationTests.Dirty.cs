using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A file written that the model is not known to have is remembered until an import that began after it is accepted, whatever comes between. Beside each stands the same with nothing written.</summary>
public sealed partial class WorkspacePublicationTests
{
    private string Core => Path.Combine(root, "core.xml");

    private static JvmBuildInput Stamp(string path)
    {
        FileInfo file = new(path);
        return file.Exists ? new(path, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds(), file.Length) : new(path, 0, -1);
    }

    /// <summary>An answer that names more files than the one in the folder, as they stand.</summary>
    private WorkspaceCandidate Naming(Asked asked, string task, params string[] paths)
    {
        WorkspaceSnapshot made = Answer(asked, task).Snapshot;
        return new(made with { BuildInputs = [.. made.BuildInputs, .. paths.Select(Stamp)] });
    }

    /// <summary>Writes a file as a build or a person does, and has it told of at once: the system may be late.</summary>
    private void Write(string path, string text)
    {
        DateTime had = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, had.AddSeconds(5));
        foreach (BuildInputWatcher watcher in watchers) watcher.Seen(path);
    }

    /// <summary>The new model's watcher hears of a write while the model is still compared with the last, and the files are quiet before it is the session's. The last one's watcher never had the file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteHeardBeforeTheWatcherIsTheSessionsIsSaid(bool isWritten)
    {
        WorkspaceImportSession session = Following();
        File.WriteAllText(Core, "older");
        File.SetLastWriteTimeUtc(Core, DateTime.UtcNow.AddMinutes(-1));
        await ImportAsync(session, asked => Answer(asked, "one"));
        int compared = 0;
        session.IsEqual = (_, _) =>
        {
            if (Interlocked.Increment(ref compared) > 1) return false;
            if (isWritten) Write(Core, "the last");
            Wait.ForAsync(Quiet * 1.5, "the files are quiet before the model is accepted", Cancel).GetAwaiter().GetResult();
            return false;
        };
        await ImportAsync(session, asked => Naming(asked, "two", Core));
        if (isWritten)
        {
            Asked again = await importer.NextAsync();
            again.Answer(Naming(again, "three", Core));
        }
        await NothingMoreAsync();
        Assert.Equal((isWritten ? 1 : 0, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal([isWritten ? "three" : "two"], session.State.Current!.Tasks);
    }

    /// <summary>An import that came after the write and gave no model has not read it for anyone, whether it ended before the files were quiet or after.</summary>
    [Theory]
    [InlineData("cancelled", false, true)]
    [InlineData("cancelled", true, true)]
    [InlineData("failed", false, true)]
    [InlineData("failed", true, true)]
    [InlineData("cancelled", true, false)]
    [InlineData("failed", true, false)]
    public async Task AWriteOutlivesAnImportThatGaveNoModel(string how, bool isQuiet, bool isWritten)
    {
        WorkspaceImportSession session = Following();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        Task<WorkspaceSnapshot?>? begun = null;
        // As the first is accepted: on a busy machine the files are quiet before a test comes to it, and the word would come before this one began.
        session.Ended += _ => begun ??= session.RefreshAsync(root, stop.Token);
        await ImportAsync(session, asked =>
        {
            if (isWritten) File.WriteAllText(Pom, "<project><!-- the last --></project>");
            return Answer(asked, "older");
        });
        Asked asked = await importer.NextAsync();
        Task<WorkspaceSnapshot?> second = begun!;
        if (isQuiet) await NothingMoreAsync();
        Assert.Equal((0, false), (Volatile.Read(ref said), importer.IsAsked));
        if (how == "cancelled")
        {
            await stop.CancelAsync();
            asked.Answer(Answer(asked, "never"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        }
        else
        {
            asked.Fail(new ProjectHostFailed("broken on purpose"));
            await Assert.ThrowsAsync<ProjectHostFailed>(() => second);
        }
        Assert.Equal(["older"], session.State.Current!.Tasks);
        if (isWritten)
        {
            Asked again = await importer.NextAsync();
            again.Answer(Answer(again, "newer"));
        }
        await NothingMoreAsync();
        Assert.Equal((isWritten ? 1 : 0, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal([isWritten ? "newer" : "older"], session.State.Current!.Tasks);
    }

    /// <summary>The host's stamps are of the bytes after the write, and the model of those before: the next open must not take it for the one there would be. The import that has read them mends it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AModelOlderThanItsStampsIsKeptAsOld(bool isWritten)
    {
        WorkspaceImportSession session = Following();
        await ImportAsync(session, asked =>
        {
            if (isWritten) File.WriteAllText(Pom, "<project><!-- the last --></project>");
            return Answer(asked, "older");
        });
        CachedWorkspaceModel kept = WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)!;
        Assert.Equal((!isWritten, "older"), (kept.Current, kept.Snapshot.Tasks.Single()));
        // The write is said once the files are quiet, so another import may take the place of this one, or this one of it: each is answered.
        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        await Wait.UntilAsync(() =>
        {
            while (importer.TryNext() is { } asked) asked.Answer(Answer(asked, "newer"));
            return import.IsCompleted && !session.IsImporting && session.State.Current!.Tasks.Single() == "newer";
        });
        await import;
        await session.WhenWrittenAsync();
        kept = WorkspaceModelCache.Read(Cache, root, _ => importer.Settings)!;
        Assert.Equal((true, "newer"), (kept.Current, kept.Snapshot.Tasks.Single()));
    }

    /// <summary>After three in a row the same file with the same model is the build's own. Another file, or another model, may be a person's.</summary>
    [Theory]
    [InlineData("another file")]
    [InlineData("another model")]
    public async Task TheFourthWriteInARowIsReadWhereItMayBeAPersons(string what)
    {
        WorkspaceImportSession session = Following();
        _ = session.RefreshAsync(root, Cancel);
        for (int at = 0; at < 4; at++)
        {
            Asked asked = await importer.NextAsync();
            File.WriteAllText(what == "another file" && at == 3 ? Path.Combine(root, "build.gradle") : Pom, $"<project><!-- {new string('x', at)} --></project>");
            asked.Answer(Answer(asked, what == "another model" ? "model " + at : "one"));
        }
        Asked last = await importer.NextAsync();
        last.Answer(Answer(last, "the last"));
        await NothingMoreAsync();
        Assert.Equal((4, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal(["the last"], session.State.Current!.Tasks);
    }

    /// <summary>A build that writes one of its files again early, and runs on for longer than the files must be quiet, is not begun anew for it. One that finds other bytes is, as a person may have written them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileTheRunningBuildHasReadIsNoReasonToBeginItAnew(bool isOther)
    {
        WorkspaceImportSession session = Following();
        await ImportAsync(session, asked => Answer(asked, "one"));
        Task<WorkspaceSnapshot?> second = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        Write(Pom, isOther ? "<project><!-- the last --></project>" : File.ReadAllText(Pom));
        if (isOther)
        {
            Asked again = await importer.NextAsync();
            again.Answer(Answer(again, "two"));
        }
        else
        {
            await NothingMoreAsync();
            Assert.Equal((0, false), (Volatile.Read(ref said), importer.IsAsked));
        }
        asked.Answer(Answer(asked, "two"));
        await second;
        await NothingMoreAsync();
        Assert.Equal((isOther ? 1 : 0, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal(["two"], session.State.Current!.Tasks);
    }

    /// <summary>One that writes other bytes each time would be begun anew for ever: after three it is let run to its end, and what was written is read after that.</summary>
    [Fact]
    public async Task ABuildThatIsBegunAnewByItsOwnWritesComesToAnEnd()
    {
        WorkspaceImportSession session = Following();
        await ImportAsync(session, asked => Answer(asked, "one"));
        _ = session.RefreshAsync(root, Cancel);
        Asked? asked = null;
        for (int at = 0; at < 4; at++)
        {
            asked = await importer.NextAsync();
            Write(Pom, $"<project><!-- {new string('x', at)} --></project>");
        }
        await NothingMoreAsync();
        Assert.Equal((3, false), (Volatile.Read(ref said), importer.IsAsked));
        asked!.Answer(Answer(asked, "one"));
        Asked last = await importer.NextAsync();
        last.Answer(Answer(last, "the last"));
        await NothingMoreAsync();
        Assert.Equal((4, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal(["the last"], session.State.Current!.Tasks);
    }

    /// <summary>A file the first import names was not looked at before it. It is held to the host's stamp and the time the import began, and one that is not there to its folder; what these do not prove is read once more, and then it is known.</summary>
    [Theory]
    [InlineData("nothing", 0)]
    [InlineData("deleted before its stamp", 1)]
    [InlineData("deleted after its stamp", 1)]
    [InlineData("replaced by an older one", 1)]
    [InlineData("written as the import began", 1)]
    [InlineData("never there", 0)]
    [InlineData("never there in a folder", 0)]
    [InlineData("made and deleted in a folder", 1)]
    [InlineData("never there beside the wrapper", 0)]
    [InlineData("deleted beside the wrapper", 1)]
    public async Task AFileFirstNamedByTheImportIsHeldToItsStamp(string what, int more)
    {
        WorkspaceImportSession session = Following();
        string folder = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
        string file = what.EndsWith("in a folder", StringComparison.Ordinal) ? Path.Combine(folder, "core.xml") : Core;
        if (what.EndsWith("beside the wrapper", StringComparison.Ordinal))
        {
            // Maven always names it, there or not, and its folder was made just now, as in a project checked out a moment ago.
            file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, ".mvn")).FullName, "maven.config");
            if (what.StartsWith("deleted", StringComparison.Ordinal)) File.WriteAllText(file, "-o");
        }
        if (!what.StartsWith("never", StringComparison.Ordinal) && file == Core)
        {
            File.WriteAllText(file, "older");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(what == "written as the import began" ? 0 : -1));
        }
        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddMinutes(-1));
        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        // As Gradle does with its own folder: that the opened one was written to says nothing of a file it never had.
        Directory.CreateDirectory(Path.Combine(root, ".gradle"));
        if (what is "deleted before its stamp" or "deleted beside the wrapper") File.Delete(file);
        if (what == "never there beside the wrapper") File.WriteAllText(Path.Combine(root, ".mvn", "made"), "made");
        if (what == "made and deleted in a folder")
        {
            File.WriteAllText(file, "not for long");
            File.Delete(file);
        }
        WorkspaceCandidate read = Naming(asked, "one", file);
        if (what == "deleted after its stamp") File.Delete(file);
        if (what == "replaced by an older one")
        {
            File.WriteAllText(file, "another");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-9));
        }
        asked.Answer(read);
        await import;
        for (int at = 0; at < more; at++)
        {
            Asked again = await importer.NextAsync();
            again.Answer(Naming(again, "one", file));
        }
        await NothingMoreAsync();
        Assert.Equal((more, false), (Volatile.Read(ref said), importer.IsAsked));
    }

    /// <summary>A build read again and again waits longer each time, and never longer than the most.</summary>
    [Fact]
    public void ABuildReadAgainAndAgainWaitsLongerUpToTheMost() =>
        Assert.Equal([1, 1, 1, 2, 4, 8, 16, 32, 64, 64, 64], Enumerable.Range(1, 10).Append(int.MaxValue).Select(WorkspaceImportSession.WaitsFor));

    /// <summary>The look at the files ends between two of them once nobody waits for it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheLookAtTheFilesCanBeStopped(bool isStopped)
    {
        using CancellationTokenSource stop = new();
        BuildInputWatcher.Looking.Value = () => { if (isStopped) stop.Cancel(); };
        try
        {
            if (isStopped) Assert.Throws<OperationCanceledException>(() => BuildInputWatcher.Look(root, [], stop.Token));
            else Assert.True(BuildInputWatcher.Look(root, [], stop.Token).Files.ContainsKey(Pom));
        }
        finally { BuildInputWatcher.Looking.Value = null; }
    }

    /// <summary>Who was told of a write and comes to it late asks for nothing where an import accepted meanwhile has read it. Where none was, it is imported.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteReadMeanwhileIsNotReadOnceMore(bool isRead)
    {
        WorkspaceImportSession session = Session();
        await ImportAsync(session, asked => Answer(asked, "older"));
        Write(Pom, "<project><!-- the last --></project>");
        await Wait.UntilAsync(() => told.Contains("inputs"), "the write to be told of");
        if (isRead) await ImportAsync(session, asked => Answer(asked, "newer"));
        Task<WorkspaceSnapshot?> late = session.RefreshWrittenAsync(root, Cancel);
        if (!isRead)
        {
            Asked asked = await importer.NextAsync();
            asked.Answer(Answer(asked, "newer"));
        }
        Assert.Equal(isRead, await late.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel) is null);
        Assert.Equal((2, false), ((int)session.LastBegun, importer.IsAsked));
        Assert.Equal(["newer"], session.State.Current!.Tasks);
    }

    /// <summary>A word that was passed on is not said again where its import is stopped or fails: a Stop begins nothing, and a failure does not go round. The model is stale from then on, the write
    /// is known still, and a window opened anew reads the build. An import that ends well leaves none of it.</summary>
    [Theory]
    [InlineData("stopped", false)]
    [InlineData("stopped", true)]
    [InlineData("failed", false)]
    [InlineData("failed", true)]
    [InlineData("ended well", false)]
    [InlineData("ended well", true)]
    public async Task AWordPassedOnWhoseImportGaveNoModelLeavesItStale(string how, bool isOpenedAnew)
    {
        // As the window's own sessions are: a cancelled import takes nothing from a model that was good.
        WorkspaceImportSession session = Following(keepsFreshness: true);
        await ImportAsync(session, asked => Answer(asked, "older"));
        Write(Pom, "<project><!-- the last --></project>");
        Asked asked = await importer.NextAsync();
        if (how == "stopped") await session.CancelAsync("Stop was pressed");
        if (how == "failed") asked.Fail(new ProjectHostFailed("broken on purpose"));
        else asked.Answer(Answer(asked, "newer"));
        await session.WhenIdleAsync(Cancel);
        await NothingMoreAsync();
        bool isWell = how == "ended well";
        Assert.Equal((1, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal((!isWell, isWell ? "newer" : "older"), (session.State.IsStale, session.State.Current!.Tasks.Single()));
        if (isOpenedAnew)
        {
            await session.WhenWrittenAsync();
            session.Dispose();
            session = Following(keepsFreshness: true);
        }
        Task<WorkspaceSnapshot?> next = isOpenedAnew ? session.OpenAsync(root, Cancel) : session.RefreshWrittenAsync(root, Cancel);
        if (!isWell)
        {
            Asked again = await importer.NextAsync();
            again.Answer(Answer(again, "newer"));
        }
        Assert.Equal(isWell && !isOpenedAnew, await next.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel) is null);
        Assert.Equal((false, false, "newer"), (importer.IsAsked, session.State.IsStale, session.State.Current!.Tasks.Single()));
    }

    /// <summary>A cancelled import with nothing written takes nothing from the model, as before.</summary>
    [Fact]
    public async Task AStopWithNothingWrittenLeavesTheModelCurrent()
    {
        WorkspaceImportSession session = Following(keepsFreshness: true);
        await ImportAsync(session, asked => Answer(asked, "older"));
        Task<WorkspaceSnapshot?> second = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        await session.CancelAsync("Stop was pressed");
        asked.Answer(Answer(asked, "never"));
        Assert.Null(await second);
        Assert.False(session.State.IsStale);
    }

    /// <summary>A build writes into folders of its own each time it is evaluated, and names files there that never were. That is in doubt once, and then the files are known: an import after it is one evaluation.</summary>
    [Theory]
    [InlineData(".gradle", false, 2)]
    [InlineData(".gradle", true, 2)]
    [InlineData("target", false, 2)]
    [InlineData("target", true, 2)]
    [InlineData("build", false, 2)]
    [InlineData("build", true, 2)]
    [InlineData("", true, 1)]
    public async Task ABuildThatWritesIntoItsOwnFoldersComesToAnEnd(string name, bool isThere, int evaluations)
    {
        string folder = Path.Combine(root, name);
        if (isThere) Directory.CreateDirectory(folder);
        WorkspaceImportSession session = Following();
        int written = 0;
        WorkspaceCandidate Built(Asked asked)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"made{++written}.bin"), "made");
            return Naming(asked, "one", Path.Combine(folder, "never.properties"));
        }
        Task<WorkspaceSnapshot?> first = session.RefreshAsync(root, Cancel);
        for (int at = 0; at < evaluations; at++)
        {
            Asked asked = await importer.NextAsync();
            asked.Answer(Built(asked));
        }
        await first;
        await NothingMoreAsync();
        Assert.Equal((evaluations - 1, false), (Volatile.Read(ref said), importer.IsAsked));
        await ImportAsync(session, Built);
        await NothingMoreAsync();
        Assert.Equal((evaluations - 1, false, evaluations + 1), (Volatile.Read(ref said), importer.IsAsked, (int)session.LastBegun));
    }
}
