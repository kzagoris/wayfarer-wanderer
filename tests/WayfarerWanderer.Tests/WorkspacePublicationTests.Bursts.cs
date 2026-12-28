using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Build files written while one is read, one after the other or as the folder closes: the last change is never lost, and none is read for more than once.</summary>
public sealed partial class WorkspacePublicationTests
{
    /// <summary>How long the build files must be quiet: longer than what a test does between a write and the end of the evaluation that missed it.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);

    private int said;

    /// <summary>A session that is imported again as its build files change, as the window does it.</summary>
    private WorkspaceImportSession Following(Func<WorkspaceSnapshot, bool>? takes = null, bool keepsFreshness = false, TimeSpan? quiet = null)
    {
        WorkspaceImportSession session = new(importer, Cache, quiet ?? Quiet) { Watching = watchers.Enqueue, Takes = takes, KeepsFreshness = () => keepsFreshness };
        session.InputsChanged += () =>
        {
            Interlocked.Increment(ref said);
            _ = Task.Run(async () =>
            {
                try { await session.RefreshAsync(root); }
                catch (Exception ended) when (ended is OperationCanceledException or ObjectDisposedException or UntrustedFolderException) { }
            }, CancellationToken.None);
        };
        sessions.Add(session);
        return session;
    }

    private Task NothingMoreAsync(TimeSpan? quiet = null) => Wait.ForAsync((quiet ?? Quiet) * 2.5, "another import would be asked for once the files were quiet", Cancel);

    /// <summary>The build tool read the file, and it was written before the import ended. The host's stamps are of before the write or after it; either way the model is of the older bytes.</summary>
    [Theory]
    [InlineData("first", false)]
    [InlineData("first", true)]
    [InlineData("equal", false)]
    [InlineData("equal", true)]
    [InlineData("another", false)]
    [InlineData("another", true)]
    public async Task AWriteDuringAnEvaluationIsReadOnceMore(string gives, bool isStampedAfter)
    {
        WorkspaceImportSession session = Following();
        string had = File.ReadAllText(Pom);
        WorkspaceSnapshot? before = gives == "first" ? null : await ImportAsync(session, asked => Answer(asked, gives == "equal" ? had : "older"));

        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        WorkspaceCandidate read = Answer(asked, had);
        File.WriteAllText(Pom, "<project><!-- the last --></project>");
        asked.Answer(isStampedAfter ? Answer(asked, had) : read);
        WorkspaceSnapshot? given = await import;
        Assert.Equal([had], given!.Tasks);
        Assert.Equal(gives == "equal", ReferenceEquals(given, before));

        Asked again = await importer.NextAsync();
        again.Answer(Answer(again, File.ReadAllText(Pom)));
        await Wait.UntilAsync(() => session.State.Current!.Tasks.Single() == "<project><!-- the last --></project>", "the model of the last bytes");
        await NothingMoreAsync();
        Assert.Equal((1, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal(1, Watchers);
    }

    /// <summary>The build files are read before the evaluation, on no thread of whoever asks: a window's would stand still meanwhile. One that a newer import took the place of by then evaluates nothing.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TheFilesAreReadOffTheCallersThread(bool isSuperseded, bool isFirst)
    {
        WorkspaceImportSession session = Following();
        if (!isFirst) await ImportAsync(session, asked => Answer(asked, "older"));
        using ManualResetEventSlim go = new();
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        int caller = Environment.CurrentManagedThreadId, looks = 0;
        // The pool may give the look the caller's thread once the call is back.
        bool isCalling = true, isCallers = false;
        BuildInputWatcher.Looking.Value = () =>
        {
            // On the caller's thread nobody would let it go.
            if (Volatile.Read(ref isCalling) && Environment.CurrentManagedThreadId == caller && (isCallers = true)) return;
            if (Interlocked.Increment(ref looks) == 1) go.Wait(limit.Token);
        };
        Task<WorkspaceSnapshot?> first = session.RefreshAsync(root, Cancel);
        Volatile.Write(ref isCalling, false);
        Assert.False(isCallers);
        await Wait.UntilAsync(() => Volatile.Read(ref looks) == 1, "the look at the files");
        Assert.False(importer.IsAsked);
        Task<WorkspaceSnapshot?>? second = isSuperseded ? session.RefreshAsync(root, Cancel) : null;
        go.Set();
        Asked asked = await importer.NextAsync();
        asked.Answer(Answer(asked, "a"));
        Assert.Equal(["a"], (await (second ?? first))!.Tasks);
        if (isSuperseded) Assert.Null(await first);
        Assert.False(importer.IsAsked);
        Assert.Equal(isSuperseded ? 2 : 1, looks);
    }

    /// <summary>A file no earlier import named is held to the time the evaluation began.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileFirstNamedByTheImportCountsWhereItWasWrittenMeanwhile(bool isWritten)
    {
        WorkspaceImportSession session = Following();
        string core = Path.Combine(root, "core.xml");
        File.WriteAllText(core, "older");
        File.SetLastWriteTimeUtc(core, DateTime.UtcNow.AddMinutes(-1));
        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        WorkspaceCandidate Of(Asked asked)
        {
            FileInfo file = new(core);
            WorkspaceSnapshot made = Answer(asked, "one").Snapshot;
            return new(made with { BuildInputs = [.. made.BuildInputs, new(core, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds(), file.Length)] });
        }
        Asked asked = await importer.NextAsync();
        if (isWritten) File.WriteAllText(core, "the last");
        asked.Answer(Of(asked));
        await import;
        if (isWritten)
        {
            Asked again = await importer.NextAsync();
            again.Answer(Of(again));
        }
        await NothingMoreAsync();
        Assert.Equal((isWritten ? 1 : 0, false), (Volatile.Read(ref said), importer.IsAsked));
    }

    /// <summary>A file's time is of a clock that goes in steps, so one written right after an import began may bear a time before that. A step is a doubt, and no more than that.</summary>
    [Theory]
    [InlineData(10, true)]
    [InlineData(1000, false)]
    public void AFileWrittenAsTheImportBeganIsInDoubt(int millisecondsBefore, bool isMissed)
    {
        DateTime began = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(Pom, began.AddMilliseconds(-millisecondsBefore));
        FileInfo file = new(Pom);
        using BuildInputWatcher watcher = new(Answer(new Asked(1), "one").Snapshot with { BuildInputs = [new(Pom, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds(), file.Length)] });
        BuildInputWatcher.Outset outset = new(began, root, new Dictionary<string, BuildInputWatcher.Before>(), null);
        Assert.Equal(isMissed, watcher.Missed(outset, Cancel).Contains(Pom));
    }

    /// <summary>An import that began after the write has read it: the word kept for it is of no use any more.</summary>
    [Fact]
    public async Task AnImportBegunSinceHasReadWhatWasWritten()
    {
        WorkspaceImportSession session = Following();
        Task<WorkspaceSnapshot?>? newer = null;
        // As the first is accepted: on a busy machine the files are quiet before a test comes to it, and the one asked first would be another.
        session.Ended += _ => newer ??= session.RefreshAsync(root, Cancel);
        await ImportAsync(session, asked =>
        {
            File.WriteAllText(Pom, "<project><!-- the last --></project>");
            return Answer(asked, "older");
        });
        Asked begun = await importer.NextAsync();
        // The files are quiet while it still runs: it is not begun anew for them.
        await NothingMoreAsync();
        begun.Answer(Answer(begun, "newer"));
        Assert.NotNull(await newer!.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel));
        await NothingMoreAsync();
        Assert.Equal((0, false), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal(["newer"], session.State.Current!.Tasks);
    }

    /// <summary>A build that writes its own build file each time it is read is read a few times more, and not for ever. What is written later counts as ever.</summary>
    [Fact]
    public async Task ABuildThatWritesItsOwnFileIsNotReadForEver()
    {
        WorkspaceImportSession session = Following();
        _ = session.RefreshAsync(root, Cancel);
        for (int at = 0; at < 4; at++)
        {
            Asked asked = await importer.NextAsync();
            File.WriteAllText(Pom, $"<project><!-- {new string('x', at)} --></project>");
            asked.Answer(Answer(asked, "one"));
        }
        await NothingMoreAsync();
        Assert.Equal((3, false), (Volatile.Read(ref said), importer.IsAsked));
        File.WriteAllText(Pom, "<project><!-- by a person --></project>");
        Asked last = await importer.NextAsync();
        last.Answer(Answer(last, "one"));
        await NothingMoreAsync();
        Assert.Equal((4, false), (Volatile.Read(ref said), importer.IsAsked));
    }

    /// <summary>A kept model is held to the disk once more as its files are watched: one written between the two is read.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileWrittenAsAKeptModelIsTakenIsRead(bool isWritten)
    {
        WorkspaceImportSession first = Following();
        await ImportAsync(first, asked => Answer(asked, "older"));
        first.Dispose();
        WorkspaceImportSession session = Following(_ =>
        {
            if (isWritten) File.WriteAllText(Pom, "<project><!-- the last --></project>");
            return true;
        });
        Task<WorkspaceSnapshot?> open = session.OpenAsync(root, Cancel);
        if (isWritten)
        {
            Asked asked = await importer.NextAsync();
            asked.Answer(Answer(asked, "newer"));
        }
        Assert.Equal([isWritten ? "newer" : "older"], (await open)!.Tasks);
        await NothingMoreAsync();
        Assert.Equal((0, false), (Volatile.Read(ref said), importer.IsAsked));
    }

    /// <summary>Nothing is read after the folder closed, lost its trust or was let go of within the wait, whether the write came after the import or during it. The control: with none of these it is.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("closed", false)]
    [InlineData("closed", true)]
    [InlineData("untrusted", false)]
    [InlineData("untrusted", true)]
    [InlineData("forgotten", false)]
    [InlineData("forgotten", true)]
    public async Task ABurstEndsWithItsFolder(string how, bool isDuring)
    {
        // The folder has to end within the wait, which began in the import where the write came during it: on a busy machine a second is over before.
        TimeSpan quiet = isDuring && how.Length > 0 ? Quiet * 4 : Quiet;
        WorkspaceImportSession session = Following(quiet: quiet);
        void Write() => File.WriteAllText(Pom, "<project><!-- the last --></project>");
        await ImportAsync(session, asked =>
        {
            WorkspaceCandidate read = Answer(asked, "older");
            if (isDuring) Write();
            return read;
        });
        if (!isDuring)
        {
            Write();
            // The system may tell of it a moment later.
            watchers.Last().Seen(Pom);
        }
        if (how.Length > 0) Assert.False(importer.IsAsked, "The wait for quiet files was over before the folder ended: nothing is shown by this run");
        if (how == "closed") session.Dispose();
        else if (how == "untrusted") WorkspaceTrust.TakeBack(root);
        else if (how == "forgotten") session.Forget("it was unlinked");
        await NothingMoreAsync(quiet);
        Assert.Equal((how.Length == 0 ? 1 : 0, how.Length == 0), (Volatile.Read(ref said), importer.IsAsked));
        Assert.Equal(how.Length == 0 ? 1 : 0, Watchers);
    }

    /// <summary>One written and put back, stamps and all, is no change; one saved with the same bytes is read once.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFilePutBackIsNotRead(bool isPutBack)
    {
        WorkspaceImportSession session = Following();
        await ImportAsync(session, asked => Answer(asked, "one"));
        string had = File.ReadAllText(Pom);
        DateTime written = File.GetLastWriteTimeUtc(Pom);
        File.WriteAllText(Pom, "<project><!-- not for long --></project>");
        File.WriteAllText(Pom, had);
        File.SetLastWriteTimeUtc(Pom, isPutBack ? written : written.AddSeconds(5));
        if (!isPutBack)
        {
            Asked asked = await importer.NextAsync();
            asked.Answer(Answer(asked, "one"));
        }
        await NothingMoreAsync();
        Assert.Equal((isPutBack ? 0 : 1, false), (Volatile.Read(ref said), importer.IsAsked));
    }

    /// <summary>Files written on and on are said to have changed while that lasts, and not only once it is over.</summary>
    [Fact]
    public async Task WritesWithoutAPauseAreSaidMeanwhile()
    {
        using BuildInputWatcher watcher = new(Answer(1).Snapshot, TimeSpan.FromMilliseconds(250));
        watcher.Changed += () => Interlocked.Increment(ref said);
        File.WriteAllText(Pom, "<project><!-- written on --></project>");
        await Wait.UntilAsync(() =>
        {
            watcher.Seen(Pom);
            return Volatile.Read(ref said) > 0;
        }, "the change to be said while more are told of", cancel: Cancel);
        Assert.Equal(1, Volatile.Read(ref said));
    }

    /// <summary>A build that writes one of its own files again as it is read (a lock file, generated properties) was not changed by that where the bytes are the same, and is read once. With others it
    /// is read once more, and so is one whose bytes are not known: too large, or held by another as the evaluation began.</summary>
    [Theory]
    [InlineData("the same", false, false)]
    [InlineData("the same", true, false)]
    [InlineData("others", false, true)]
    [InlineData("others", true, true)]
    [InlineData("others as long", false, true)]
    [InlineData("too many", false, true)]
    [InlineData("held", false, true)]
    public async Task AFileTheBuildWroteAgainIsReadAgainOnlyWithOtherBytes(string what, bool isFirst, bool isRead)
    {
        WorkspaceImportSession session = Following();
        if (what == "too many") File.WriteAllText(Pom, new string(' ', BuildInputWatcher.MostHashed + 1));
        if (!isFirst) await ImportAsync(session, asked => Answer(asked, "one"));
        string had = File.ReadAllText(Pom);
        DateTime written = File.GetLastWriteTimeUtc(Pom);

        FileStream? held = what == "held" ? new(Pom, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        Task<WorkspaceSnapshot?> import = session.RefreshAsync(root, Cancel);
        Asked asked = await importer.NextAsync();
        held?.Dispose();
        File.WriteAllText(Pom, what switch { "others" => had + "<!-- more -->", "others as long" => had.Replace("project", "another", StringComparison.Ordinal), _ => had });
        Assert.Equal(what == "others", new FileInfo(Pom).Length != had.Length);
        File.SetLastWriteTimeUtc(Pom, written.AddSeconds(5));
        asked.Answer(Answer(asked, "one"));
        Assert.NotNull(await import);
        if (isRead)
        {
            Asked again = await importer.NextAsync();
            again.Answer(Answer(again, "one"));
        }
        await NothingMoreAsync();
        Assert.Equal((isRead ? 1 : 0, false), (Volatile.Read(ref said), importer.IsAsked));
    }
}
