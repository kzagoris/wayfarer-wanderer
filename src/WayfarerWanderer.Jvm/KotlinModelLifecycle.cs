using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What the Kotlin server has of a project's model, for a window to show. Its words hold no secret and no compiler argument.</summary>
/// <param name="InForce">The revision the server answers by; 0 for none, as where no server runs, it could take none, or it has yet to say so.</param>
/// <param name="Asked">The newest revision that was to be given; 0 before one. One counts up with each model given (<see cref="KotlinModelLifecycle.GiveAsync"/>).</param>
/// <param name="IsWorking">Whether a model is being written, or read by the server: what it comes to is not known yet, and the rest is as it was before.</param>
/// <param name="NeedsRestart">Whether this server is given nothing more: only a new one can have the model.</param>
/// <param name="Reason">Why the server has not the newest model, or none; or, where it has, why that is empty. Null where there is nothing to say.</param>
/// <param name="Gaps">What the model in force lacks or has otherwise than the build, or where none is, the one last written: the first of many.</param>
public sealed record KotlinModelState(long InForce, long Asked, bool IsWorking, bool NeedsRestart, string? Reason, IReadOnlyList<string> Gaps)
{
    /// <summary>What of the project's Kotlin that model leaves out, in words for a person; null where nothing is.</summary>
    public string? LeftOut { get; init; }

    /// <summary>Whether the server answers by an older model than the newest, and goes on doing so.</summary>
    public bool IsStale => !IsWorking && InForce > 0 && InForce < Asked;
}

/// <summary>The one owner of the Kotlin server's model, for as long as a project's session lives: it writes each model for the server
/// (<see cref="KotlinWorkspaceExport"/>) and has the server read it (<see cref="KotlinServerModel"/>), whichever server runs now.
/// <para>One thing at a time: a file is not touched while a server was asked to read it. So which bytes it took or refused is known. Those it took last are kept, as they were written,
/// and given again, once, where it refuses the next, as that leaves it with none. It never falls back to an import of its own.</para>
/// <para>The server watches the file, and reads it unasked. So what is in the file is what it has or is to have: one that was put there is asked for, whatever else is asked for by
/// then, and one that is given up before that is not put there.</para>
/// Of models asked for one after the other the last that the session accepted alone counts, whichever came here last. Any thread.</summary>
/// <param name="make">Makes the export, as the first model is to be written.</param>
/// <param name="longest">How long a server may take over one model (<see cref="KotlinServerModel"/>).</param>
/// <param name="newest">The model the session has now, for when one is asked something before it was given that; null where there is none it may be given.</param>
internal sealed class KotlinModelLifecycle(Func<KotlinWorkspaceExport> make, TimeSpan? longest = null, Func<WorkspaceHold?>? newest = null) : IAsyncDisposable
{
    private const int MostGaps = 200, MostWords = 1000;

    private static readonly TimeSpan LongestClose = TimeSpan.FromSeconds(30);

    private const string None = "There is no model of the project to give to the Kotlin server.", Closed = "The project was closed.", Untrusted = "The project is not trusted.",
        Replaced = "The Kotlin language server was let go.", GivenUp = "Giving the project's model to the Kotlin server was cancelled.",
        Behind = "The project was read again, and the Kotlin language server does not have that model yet.", Older = "The Kotlin language server answers by an older model of the project, so nothing is changed by what it says.";

    /// <summary>A model that was written, what tells its bytes from others, and the builds it is of.</summary>
    private sealed record Told(long Revision, string Print, string? Note, IReadOnlyList<string> Gaps, string? LeftOut, WorkspaceHold Of);

    /// <summary>What the model in the file was made of.</summary>
    /// <param name="Of">The models of the builds.</param>
    /// <param name="Classes">The classes of other languages.</param>
    /// <param name="Disk">What the disk had before it was made.</param>
    /// <param name="Trust">The trust of the builds' folders since before that.</param>
    private sealed record Source(WorkspaceHold Of, IReadOnlyDictionary<JvmSourceSetKey, string>? Classes, WorkspaceDisk Disk, WorkspaceTrust.TrustWatch Trust)
    {
        public bool IsOf(WorkspaceHold hold, IReadOnlyDictionary<JvmSourceSetKey, string>? classes) => Of.IsSame(hold) && (Classes?.Count ?? 0) == (classes?.Count ?? 0)
            && (Classes is null || Classes.All(one => classes!.TryGetValue(one.Key, out string? folder) && folder == one.Value));
    }

    private readonly Lock gate = new();
    private readonly SemaphoreSlim turn = new(1);
    private readonly CancellationTokenSource stop = new();
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool closed, needsRestart;
    private long asked, inForce, asks, restoredFor;
    private int working, queued;
    private string? shortfall, problem;
    private KotlinServerModel? server;

    /// <summary>The last server that was to be started.</summary>
    private object? connecting;
    private CancellationTokenSource? writing;
    private (WorkspaceHold Hold, IReadOnlyDictionary<JvmSourceSetKey, string>? Classes)? given;

    /// <summary>The model that was given for want of anyone giving it as the server was asked something: whoever comes to give it has that.</summary>
    private WorkspaceHold? caught;

    // Only with the turn: the export; what is in its file; what a server last took; what the last one written waits for; and what tells the bytes a server last refused.
    // A server whose model is current has what is in the file.
    private KotlinWorkspaceExport? export;
    private Told? file, taken;

    /// <summary>What the file was made of; null where it is none, or one that was put back, which says nothing of the disk.</summary>
    private Source? source;
    private IReadOnlyList<JvmGenerator> awaited = [];
    private string? refused;

    /// <summary>Of a project whose exports are kept where they are by default.</summary>
    public KotlinModelLifecycle(string project) : this(() => new KotlinWorkspaceExport(project)) { }

    /// <summary>How it stands now.</summary>
    public KotlinModelState State { get; private set; } = new(0, 0, false, false, null, []);

    /// <summary>Told, on any thread, as <see cref="State"/> is another; not once it is closed.</summary>
    public event Action? Changed;

    /// <summary>Told as trust in the project was taken back: the server that has its model is to end.</summary>
    public event Action? Distrusted;

    /// <summary>Whether the session accepted a newer model than the one last given: no answer is of the project as it is known now, though nobody has come to give the newer one yet.</summary>
    public bool IsBehind
    {
        get
        {
            WorkspaceHold? hold;
            lock (gate) hold = given?.Hold;
            return hold is { IsReplaced: true };
        }
    }

    /// <summary>Whether a build of the model last given was read again since that was taken hold of, if only to be found the same: what is on disk of it may be another.</summary>
    public bool IsReadSince { get { WorkspaceHold? hold; lock (gate) hold = given?.Hold; return hold?.Owners.Any(owner => owner.IsReadSince) == true; } }

    /// <summary>Whether a build of the model last given was unlinked, is in conflict or lost its trust since: the model without it is to be given at once.</summary>
    public bool HasGone { get { WorkspaceHold? hold; lock (gate) hold = given?.Hold; return hold is { HasGone: true }; } }

    /// <summary>Whether the model last given is of several builds, or of linked ones alone.</summary>
    public bool HasLinked { get { lock (gate) return given is { Hold.IsAlone: false }; } }

    /// <summary>Whether that is the model last given, whatever became of it: one of the very models of the very builds.</summary>
    public bool WasGiven(WorkspaceHold hold)
    {
        WorkspaceHold? last;
        lock (gate) last = given?.Hold;
        return last is not null && last.IsSame(hold);
    }

    /// <summary>Why nothing may be changed, nor called free of problems, by what a server says: it has not the newest model of the project. Null where it has.</summary>
    public string? WhyNotNewest(KotlinServerModel from)
    {
        if (IsBehind) return Behind;
        lock (gate)
            return ReferenceEquals(server, from) && working == 0 && from.IsCurrent && inForce == asked ? null : !ReferenceEquals(server, from) || working > 0 ? Behind : $"{Older} {State.Reason}".TrimEnd();
    }

    /// <summary>Told as a model is in the file and a server is about to be asked to read it, before the last look at whether the project is trusted, or to be started with it, after that look; for tests.</summary>
    internal Action? Asking { get; set; }

    /// <summary>How often a server was asked to read a model, as it started or as it ran; for tests.</summary>
    internal long Requests => Interlocked.Read(ref asks);

    /// <summary>Told each time the server's modules are worked out of the models, on any thread; for tests.</summary>
    internal Action? Projected { get; set; }

    /// <summary>Told each time it is looked at what the disk has, on any thread; for tests.</summary>
    internal Action? Looked { get; set; }

    /// <summary>Waited for before a model is written, as for one that takes long to be made; for tests.</summary>
    internal Func<Task>? Writing { get; set; }

    /// <summary>Puts the state together again, with the gate held. What is returned is to be told once it is let go.</summary>
    private Action? Publish()
    {
        if (closed) return null;
        Told? shown = inForce > 0 && taken is { } now ? now : file;
        IReadOnlyList<string> gaps = shown?.Gaps ?? [];
        string? why = problem is null ? shortfall : shortfall is null || shortfall == problem ? problem : $"{shortfall} {problem}";
        KotlinModelState next = new(inForce, asked, working > 0, needsRestart, Words(why ?? (inForce > 0 && taken is { } empty ? empty.Note : file?.Note)), gaps) { LeftOut = shown?.LeftOut };
        // Who waits looks again, whether or not what is shown is another.
        TaskCompletionSource before = changed;
        changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool isNew = next != State;
        State = next;
        return () =>
        {
            before.TrySetResult();
            if (isNew && !stop.IsCancellationRequested) Changed?.Invoke();
        };
    }

    /// <summary>With the gate held and nothing under way: whether the last model asked for did not come to be the server's, or the file's where none runs.</summary>
    private bool IsShort => shortfall is not null || problem is not null || server is not null && inForce != asked;

    private static string? Words(string? why) => why is null ? null : TextCuts.To(Secrets.WithoutAny(why), MostWords);

    private void Set(Action change)
    {
        Action? tell;
        lock (gate)
        {
            if (closed) return;
            change();
            tell = Publish();
        }
        tell?.Invoke();
    }

    /// <summary>Writes a session's model and has the server read it, where one runs; ends with how it stands once that is known. One asked for meanwhile takes its place. A model that
    /// the session accepted before the one last given changes nothing, nor does none where the session still has that. One that cannot be written leaves the server what it has.</summary>
    /// <param name="hold">The model, of <see cref="WorkspaceImportSession.Hold"/>; null where the session has none that may be given.</param>
    /// <param name="classes">The folders of classes compiled of other languages, by their source set.</param>
    /// <param name="cancel">Gives up the wait, and the write; what the server was asked for already it still reads.</param>
    public Task<KotlinModelState> GiveAsync(WorkspaceHold? hold, IReadOnlyDictionary<JvmSourceSetKey, string>? classes = null, CancellationToken cancel = default) => GiveAsync(hold, classes, false, cancel);

    private async Task<KotlinModelState> GiveAsync(WorkspaceHold? hold, IReadOnlyDictionary<JvmSourceSetKey, string>? classes, bool isCatchingUp, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        WorkspaceHold? last;
        lock (gate) last = given?.Hold;
        // Whoever has none looked before that one was accepted. The session is asked without the gate held.
        bool isLate = hold is null && last?.End == HoldEnd.None, isCaught = false, hasGone = last is { HasGone: true };
        KotlinServerModel? asking = null;
        long revision = 0;
        CancellationTokenSource? before = null, mine = CancellationTokenSource.CreateLinkedTokenSource(cancel, stop.Token);
        Set(() =>
        {
            WorkspaceHold? newest = given?.Hold;
            if (hold is not null ? newest is not null && hold.IsBefore(newest) : isLate || !ReferenceEquals(newest, last)) return;
            // Read again since, its disk may be another; and one that could not be given was not caught up with.
            if (hold is not null && caught is { } had && had.IsSame(hold) && !had.Owners.Any(owner => owner.IsReadSince) && newest is not null && newest.IsSame(hold) && (working > 0 || !IsShort))
            {
                isCaught = true;
                if (!isCatchingUp) caught = null;
                return;
            }
            caught = isCatchingUp ? hold : null;
            revision = ++asked;
            working++;
            (before, writing) = (writing, mine);
            queued++;
            if (hold is not null) given = (hold, classes);
            // The last linked build went, and the folder has none of its own: nothing is to come that this would be behind of.
            else if (last is { IsAlone: false }) given = null;
            // What the server has is of a build that went: that counts no more from here on, however long the next takes.
            if (hasGone) (inForce, asking) = (0, server);
        });
        if (revision == 0)
        {
            mine.Dispose();
            if (!isCaught) return State;
            await WhenIdleAsync(cancel).ConfigureAwait(false);
            bool isAgain;
            lock (gate) isAgain = !isCatchingUp && !closed && IsShort;
            // It failed as this waited for it.
            if (isAgain) return await GiveAsync(hold, classes, false, cancel).ConfigureAwait(false);
            return State;
        }
        Stop(before);
        asking?.Changing();
        Task run = InTurnAsync(() =>
        {
            lock (gate) queued--;
            return IsLast(revision) ? WriteAsync(revision, hold, classes, false, mine.Token) : Task.CompletedTask;
        }, mine);
        await run.WaitAsync(cancel).ConfigureAwait(false);
        // WriteAsync records cancellation in the state. If it finished before WaitAsync subscribed,
        // the completed task wins even when the caller cancelled during the write.
        cancel.ThrowIfCancellationRequested();
        return State;
    }

    /// <summary>Done once nothing is written or read any more.</summary>
    public async Task WhenIdleAsync(CancellationToken cancel)
    {
        while (true)
        {
            Task next;
            lock (gate)
            {
                if (closed || working == 0) return;
                next = changed.Task;
            }
            await next.WaitAsync(cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Trust in the project was taken back: from here on nothing of its server counts and that is to end, what is being written stops, and the file goes.</summary>
    public void Distrust()
    {
        KotlinServerModel? old = null;
        CancellationTokenSource? before = null;
        long revision = 0;
        Set(() =>
        {
            (old, server, connecting, before, revision) = (server, null, null, writing, asked);
            (inForce, problem, shortfall) = (0, null, Untrusted);
            if (old is not null) needsRestart = true;
        });
        old?.Close();
        Distrusted?.Invoke();
        Stop(before);
        // Trusted again by then or not: one given since is another's.
        UnawaitedWork.Observe(InTurnAsync(() =>
        {
            if (IsLast(revision)) LetGo();
            return Task.CompletedTask;
        }, null, isCounted: false));
    }

    /// <summary>After a build: where it made what the last model waits for (<see cref="KotlinProjection.Awaited"/>), folders of generated sources or files of classes, writes that model
    /// again and gives it, if it is another now. With nothing new made nothing is asked of the server, nor written.</summary>
    public async Task<KotlinModelState> TakeWhatWasMadeAsync(CancellationToken cancel = default)
    {
        CancellationTokenSource mine = CancellationTokenSource.CreateLinkedTokenSource(cancel, stop.Token);
        Task run = InTurnAsync(async () =>
        {
            if (!awaited.Any(IsThere)) return;
            long revision = 0;
            (WorkspaceHold Hold, IReadOnlyDictionary<JvmSourceSetKey, string>? Classes)? last = null;
            Set(() =>
            {
                // Another waits for its turn: it reads the disk as it is by then.
                if (queued > 0 || given is null) return;
                (revision, last, writing) = (++asked, given, mine);
                working++;
            });
            if (revision == 0) return;
            try { await WriteAsync(revision, last!.Value.Hold, last.Value.Classes, true, mine.Token).ConfigureAwait(false); }
            finally { Set(() => working--); }
        }, mine, isCounted: false);
        await run.WaitAsync(cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return State;
    }

    private static bool IsThere(JvmGenerator one) => Directory.Exists(one.Path) || File.Exists(one.Path);

    /// <summary>With the turn: what the file is made of from here on; null for nothing that is known.</summary>
    private void Made(Source? now) => Interlocked.Exchange(ref source, now)?.Trust.Dispose();

    private bool IsLast(long revision) { lock (gate) return !closed && asked == revision; }

    private static void Stop(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException)
        {
            // It ended as this asked.
        }
    }

    /// <summary>Does one thing once what was begun before has ended. It counts as work under way from when it was asked for, unless it is not <paramref name="isCounted"/>.</summary>
    private async Task InTurnAsync(Func<Task> work, CancellationTokenSource? mine, bool isCounted = true)
    {
        try
        {
            await turn.WaitAsync(stop.Token).ConfigureAwait(false);
            try { await Task.Run(work).ConfigureAwait(false); }
            finally { turn.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        // Whatever it is, it is said: the state is all that anyone hears of this.
        catch (Exception error) { Set(() => shortfall = "The project's model could not be given to the Kotlin server: " + Secrets.WithoutAny(error.Message)); }
        finally
        {
            Set(() =>
            {
                if (isCounted) working--;
                if (ReferenceEquals(writing, mine)) writing = null;
            });
            mine?.Dispose();
        }
    }

    // ---- with the turn ------------------------------------------------------------------------------

    private async Task WriteAsync(long revision, WorkspaceHold? hold, IReadOnlyDictionary<JvmSourceSetKey, string>? classes, bool isAgain, CancellationToken cancel)
    {
        string? why = hold is null ? "The project has no model that may be given to the Kotlin server: it was not imported, or it is not trusted." : Ended(hold);
        KotlinServerModel? asking;
        lock (gate) asking = server;
        // Before anything that takes long.
        LetGoneGo(asking);
        Told? put = null;
        bool isKnown = false;
        WorkspaceDisk? disk = null;
        WorkspaceTrust.TrustWatch? trust = null;
        // With all written and nothing in the file yet: from here on it is put there and asked for, or neither.
        string? WhyNot(KotlinWritten made, string print)
        {
            if (!IsLast(revision)) return GivenUp;
            Told next = new(revision, print, made.Why, Gaps(made.Projection), made.Projection is { } projected ? KotlinLeftOutWords.Of(projected.Gaps) : null, hold!);
            awaited = made.Projection?.Awaited ?? [];
            if (isKnown = IsKnown(next, asking, isAgain ? null : disk)) return None;
            lock (gate) asking = server;
            asking?.Changing();
            put = next;
            return null;
        }
        if (why is null)
        {
            try
            {
                if (Writing is { } slow) await slow().ConfigureAwait(false);
                export ??= make();
                export.Projected = Projected;
                why = Secure();
                if (why is null)
                {
                    WorkspaceSnapshot[] builds = [.. hold!.Owners.Select(owner => owner.Snapshot)];
                    trust = WorkspaceTrust.Watch([.. builds.Select(build => build.Root)]);
                    Looked?.Invoke();
                    // Before anything is read for the workspace: what is written meanwhile is another disk the next time.
                    disk = WorkspaceDisk.Read(builds, classes, cancel, forKotlin: true);
                    // The very models on the very disk come to the very file, unless what it waits for came.
                    if (!isAgain && file is { } there && source is { } last && last.IsOf(hold, classes) && !awaited.Any(IsThere))
                    {
                        if (!IsLast(revision)) return;
                        if (IsKnown(there with { Revision = revision, Of = hold }, asking, disk))
                        {
                            Made(new(hold, classes, disk, trust));
                            trust = null;
                            return;
                        }
                    }
                    KotlinWritten made = await export.WriteAsync(hold!, classes, WhyNot, cancel).ConfigureAwait(false);
                    if (isKnown && isAgain) return;
                    if (isKnown || made.Written)
                    {
                        if (!isKnown) file = put;
                        Made(new(hold, classes, disk, trust));
                        trust = null;
                        if (isKnown) return;
                    }
                    // That a linked build is not trusted is no word on the project.
                    else why = made.Why == Untrusted && hold!.Over == HoldEnd.None ? Behind : made.Why ?? None;
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { why = GivenUp; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                why = "The Kotlin server's workspace could not be written: " + Secrets.WithoutAny(error.Message);
            }
            finally { trust?.Dispose(); }
        }
        if (why is null && asking is not null) Asking?.Invoke();
        // It gives way to the one that waits, but where it is in the file: that the server may have read already.
        if (why is not null && !IsLast(revision)) return;
        // A build that went stays in no file that a server is to read, whatever became of the model without it.
        if (LetGoneGo(asking)) why ??= Behind;
        // What there was to say stands until it is known what becomes of this one.
        if (why is not null || asking is null) Set(() => (shortfall, problem) = (why, asking is null ? null : problem));
        // Asked again right before the server is.
        if (MayNot() is { } ended && (ended == Untrusted || why is null))
        {
            Set(() => shortfall = ended);
            LetGo();
            return;
        }
        if (asking is null) return;
        if (why is null) await SettleAsync(asking, file!, revision, asking.ApplyAsync(++asks)).ConfigureAwait(false);
        else await RestoreAsync(asking, revision).ConfigureAwait(false);
    }

    /// <summary>Has what a server took last kept, as another is about to take its place in the file. Answers why the file is to stay as it is, in words; null where it may be another.</summary>
    private string? Secure()
    {
        if (taken is not { } good || export!.Keep(good.Print) is not { } unkept) return null;
        if (export.Print() == good.Print) return $"The model the Kotlin server has could not be kept ({unkept}), so the newer one is not put in its place.";
        // It is nowhere any more: there is nothing to lose.
        taken = null;
        return null;
    }

    /// <summary>Whether a model written again is not to be put in the file, as its bytes are no others: those there, which are of the new revision too, or those the server
    /// refused, in whose place the ones it took are there.</summary>
    /// <param name="disk">What the disk has now, which is to be what it had as the file was made: the server would read its files and jars again. Null after a build of ours, for which the
    /// server is asked only where the bytes are others, as it was told of what it waited for.</param>
    private bool IsKnown(Told next, KotlinServerModel? asking, WorkspaceDisk? disk)
    {
        if (file is not { } there || export!.Print() != there.Print) return false;
        if (disk is not null)
        {
            // Nor where a build went or lost its trust since, though it be back, and only of a server that has it now. What it refused it is asked again.
            if (source is not { } last || !disk.IsSame(last.Disk) || last.Trust.IsLost || last.Of.HasGone || asking is { IsCurrent: false } || next.Print != there.Print
                || next.Of.Put(static () => { }) != HoldEnd.None) return false;
        }
        else if (next.Print == refused && next.Print != there.Print) return there == taken;
        if (next.Print != there.Print || asking is not null && there != taken) return false;
        if (there == taken) taken = next;
        file = next;
        Set(() =>
        {
            if (inForce == there.Revision) (inForce, shortfall) = (next.Revision, null);
            else if (disk is not null && asking is null) (shortfall, problem) = (null, null);
        });
        return true;
    }

    /// <summary>What becomes of a model the server was asked to read, and what is given in its place where it could not.</summary>
    private async Task SettleAsync(KotlinServerModel asking, Told told, long revision, Task<KotlinApplied> ending)
    {
        KotlinApplied how = await ending.ConfigureAwait(false);
        if (how == KotlinApplied.Superseded) return;
        if (how == KotlinApplied.InForce)
        {
            Took(asking, told);
            return;
        }
        if (!asking.IsSilent)
        {
            refused = told.Print;
            // Taken by the server before this one, and not by this.
            if (taken == told) taken = null;
        }
        Set(() =>
        {
            if (!ReferenceEquals(server, asking)) return;
            (inForce, needsRestart, problem, shortfall) = (0, asking.IsSilent, null, asking.Problem);
        });
        await RestoreAsync(asking, revision).ConfigureAwait(false);
    }

    /// <summary>The server has what is in the file.</summary>
    private void Took(KotlinServerModel asking, Told told)
    {
        // A build of it went as the server read it: it is not kept to be put back, nor in force, and the one without that build is on its way.
        if (told.Of.HasGone)
        {
            LetGoneGo(asking);
            Set(() =>
            {
                if (ReferenceEquals(server, asking)) (inForce, needsRestart, problem, shortfall) = (0, asking.IsSilent, null, Behind);
            });
            return;
        }
        if (taken != told)
        {
            taken = told;
            // Where it cannot be kept now it is tried again before another takes its place (Secure).
            export!.Keep(told.Print);
        }
        if (refused == told.Print) refused = null;
        Set(() =>
        {
            if (!ReferenceEquals(server, asking)) return;
            // Lost again since, as it says itself: that is dealt with in its own turn.
            (inForce, needsRestart, problem) = (asking.IsCurrent ? told.Revision : 0, asking.IsSilent, null);
            if (told.Revision == asked) shortfall = null;
        });
        // Trust that was taken back while the server read it: what it took goes too, as nothing else may come to say so.
        if (MayNot() != Untrusted) return;
        Set(() => shortfall = Untrusted);
        LetGo();
    }

    /// <summary>Gives the server what it last took, once for each model asked for, where it has none now and no newer one waits. What it refuses then goes: it is not given again.</summary>
    private async Task RestoreAsync(KotlinServerModel asking, long revision)
    {
        // It may be reading the file by itself, and have it after that.
        await asking.WhenReadAsync().ConfigureAwait(false);
        if (asking.IsSilent || !IsServer(asking)) return;
        if (IsLast(revision)) LetGoneGo(asking);
        string? there = export?.Print();
        if (asking.IsCurrent && file is { } has && there == has.Print)
        {
            Took(asking, has);
            return;
        }
        if (!IsLast(revision)) return;
        if (MayNot() is { } why)
        {
            Set(() => shortfall = why);
            if (why == Untrusted) LetGo();
            return;
        }
        if (taken is not { } good || restoredFor == revision)
        {
            // What it refused is no other server's to start with.
            if (taken is null) Withdraw(asking);
            Set(() => problem = "The Kotlin server has no model of the project." + (asking.Problem is { } said && said != shortfall ? " " + said : ""));
            return;
        }
        restoredFor = revision;
        if (there != good.Print)
        {
            Made(null);
            asking.Changing();
            if (export!.PutBack(good.Print) is { } failed)
            {
                taken = null;
                Withdraw(asking);
                Set(() => (inForce, problem) = (0, $"The model before could not be put back ({failed}), so the Kotlin server has none."));
                return;
            }
        }
        file = good;
        Asking?.Invoke();
        // Whatever came in between: a newer model is written and given in its own turn.
        if (!IsLast(revision)) return;
        if (MayNot() is { } late)
        {
            Set(() => shortfall = late);
            if (late == Untrusted) LetGo();
            return;
        }
        if (LetGoneGo(asking))
        {
            Set(() => (inForce, problem) = (0, Behind));
            return;
        }
        KotlinApplied how = await asking.ApplyAsync(++asks).ConfigureAwait(false);
        if (how == KotlinApplied.Superseded) return;
        if (how == KotlinApplied.InForce)
        {
            Took(asking, good);
            return;
        }
        if (!asking.IsSilent)
        {
            taken = null;
            Withdraw(asking);
        }
        Set(() =>
        {
            if (!ReferenceEquals(server, asking)) return;
            (inForce, needsRestart, problem) = (0, asking.IsSilent, $"The model before was given to it again, and it has none now. {asking.Problem}");
        });
    }

    /// <summary>Takes the file away. A server that reads it as it goes has nothing that counts.</summary>
    private void Withdraw(KotlinServerModel? asking = null)
    {
        asking?.Changing();
        export?.Withdraw();
        file = null;
        Made(null);
    }

    /// <summary>Takes away what is of a build that is none of the workspace's any more, in the file or kept to be put back: neither is for a server then, though the builds that
    /// are left have one. Whether the file went. The server is not let go: it is given the model of those that are left.</summary>
    private bool LetGoneGo(KotlinServerModel? asking = null)
    {
        if (taken is { Of.HasGone: true }) taken = null;
        if (file is not { Of.HasGone: true }) return false;
        Withdraw(asking);
        Set(() => inForce = 0);
        return true;
    }

    /// <summary>The project is not trusted any more: neither a file nor a server's answers stay of it.</summary>
    private void LetGo()
    {
        Withdraw();
        taken = null;
        KotlinServerModel? old = null;
        Set(() =>
        {
            (old, server, inForce, problem) = (server, null, 0, null);
            if (old is not null) needsRestart = true;
        });
        old?.Close();
        if (old is not null) Distrusted?.Invoke();
    }

    /// <summary>Why what is in the file may not be given to a server any more; null where it may. That a newer model was accepted is no reason: it is given in its turn.</summary>
    private string? MayNot()
    {
        WorkspaceHold? hold;
        lock (gate) hold = given?.Hold;
        // A linked build that went is no reason either: the next model is without it.
        return hold is null ? None : hold.Over is HoldEnd.Replaced ? null : KotlinWorkspaceExport.Ended(hold.Over);
    }

    /// <summary>Why a hold is not to be written, in words; null where it is.</summary>
    private static string? Ended(WorkspaceHold hold) => hold.End == HoldEnd.None ? null : KotlinWorkspaceExport.Ended(hold.Over is not HoldEnd.None and var over ? over : HoldEnd.Replaced);

    private bool IsServer(KotlinServerModel asking) { lock (gate) return !closed && ReferenceEquals(server, asking); }

    private static IReadOnlyList<string> Gaps(KotlinProjection? made) => made is null ? []
        : [.. made.Gaps.Take(MostGaps).Select(gap => Words(gap.ToString())!), .. made.Gaps.Count > MostGaps ? [$"and {made.Gaps.Count - MostGaps} more"] : Array.Empty<string>()];

    // ---- the server ---------------------------------------------------------------------------------

    /// <summary>The folder a server is told of (<c>projects: [{"type": "json", "path": …}]</c>), once it is connected.</summary>
    public string Folder => export?.Folder ?? throw new InvalidOperationException(None);

    /// <summary>Whether there is a model to start a server with, before one is: why there is none, in words; null where there is.</summary>
    public async Task<string?> WhyNoneAsync(CancellationToken cancel)
    {
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(cancel, stop.Token);
        try
        {
            await turn.WaitAsync(either.Token).ConfigureAwait(false);
            try { return Missing(); }
            finally { turn.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return Closed; }
    }

    /// <summary>With the turn: why no server can be started with what is in the file; null where one can.</summary>
    private string? Missing()
    {
        string? why = MayNot();
        if (why is null or None && (file is null || !File.Exists(export!.File))) lock (gate) why = shortfall ?? None;
        return why;
    }

    /// <summary>A new server is about to be started, in the place of the one there was: nothing that one says counts any more. It is to be started with the file as it is now, right after this,
    /// and what it says is to be told (<see cref="Take"/>). Where there is no model to start it with, or it cannot be given one, there is none, and why.</summary>
    /// <param name="version">The server's version, by which it is told whether it takes a model.</param>
    /// <param name="reload">Asks that server to read the file again.</param>
    /// <param name="cancel">Gives it up.</param>
    public async Task<(KotlinServerModel? Server, string? WhyNot)> ConnectAsync(string? version, Func<CancellationToken, Task> reload, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        KotlinServerModel? old = null;
        object mark = new();
        Set(() =>
        {
            (old, server, connecting) = (server, null, mark);
            (inForce, needsRestart, problem) = (0, false, null);
            working++;
        });
        old?.Close();
        string? refusal = KotlinWorkspaceFormat.Refusal(version);
        bool isStarting = false;
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(cancel, stop.Token);
        try
        {
            await turn.WaitAsync(either.Token).ConfigureAwait(false);
            try
            {
                string? why = refusal ?? Missing();
                if (why == Untrusted) LetGo();
                KotlinServerModel? made = null;
                Set(() =>
                {
                    if (!ReferenceEquals(connecting, mark)) why = Replaced;
                    else if (why is not null) problem = why;
                    else server = made = new(export!.Folder, reload, longest);
                });
                if (made is null) return (null, why ?? Closed);
                Asking?.Invoke();
                // Asked again right before it is started: whoever took trust back meanwhile may not have been heard yet.
                if (MayNot() == Untrusted)
                {
                    Set(() => shortfall = Untrusted);
                    LetGo();
                    return (null, Untrusted);
                }
                if (LetGoneGo())
                {
                    Set(() =>
                    {
                        if (ReferenceEquals(server, made)) (server, problem) = (null, Behind);
                    });
                    made.Close();
                    return (null, Behind);
                }
                long revision;
                lock (gate) revision = asked;
                Task<KotlinApplied> started = made.StartAsync(++asks);
                // Closed, or let go for another, since it was made.
                if (!IsServer(made)) lock (gate) return (null, closed ? Closed : Replaced);
                isStarting = true;
                UnawaitedWork.Observe(StartedAsync(made, file!, revision, started));
                return (made, null);
            }
            finally { if (!isStarting) turn.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return (null, Closed); }
        finally { if (!isStarting) Set(() => working--); }
    }

    private async Task StartedAsync(KotlinServerModel made, Told told, long revision, Task<KotlinApplied> started)
    {
        try { await SettleAsync(made, told, revision, started).ConfigureAwait(false); }
        finally
        {
            turn.Release();
            Set(() => working--);
        }
    }

    /// <summary>Takes a notification of a server's, in the order they came. Of one that was let go it changes nothing.</summary>
    public void Take(KotlinServerModel from, System.Text.Json.JsonElement message)
    {
        if (!from.Take(message)) return;
        // With nobody asking it read its file again: it has none now, or has what is in the file.
        bool isLost = !from.IsCurrent;
        long revision = 0;
        Set(() =>
        {
            if (!ReferenceEquals(server, from)) return;
            revision = asked;
            if (!isLost) return;
            (inForce, problem) = (0, from.Problem ?? problem);
            working++;
        });
        if (revision > 0) UnawaitedWork.Observe(InTurnAsync(() => RestoreAsync(from, revision), null, isCounted: isLost));
    }

    /// <summary>A server ended or is let go: nothing it says counts any more.</summary>
    /// <param name="from">The server.</param>
    /// <param name="why">Why it is gone, where that is to be shown.</param>
    public void Disconnect(KotlinServerModel from, string? why = null)
    {
        Set(() =>
        {
            if (!ReferenceEquals(server, from)) return;
            (server, inForce, needsRestart, problem) = (null, 0, false, why);
        });
        from.Close();
    }

    /// <summary>Waits until a server answers by the newest model it is to have. Answers why it will not, in words; null once it does.</summary>
    public async Task<string?> WaitAsync(KotlinServerModel from, CancellationToken cancel)
    {
        while (true)
        {
            Task next;
            bool isBehind = IsBehind;
            lock (gate)
            {
                if (closed) return Closed;
                if (!ReferenceEquals(server, from)) return server is null ? State.Reason ?? Replaced : Replaced;
                // One that is written now is the newest already: the server has yet to be asked to read it, and answers by the one before.
                if (working == 0 && !isBehind) return from.IsCurrent ? null : State.Reason ?? None;
                isBehind &= working == 0;
                next = changed.Task;
            }
            // Whoever read the project gives its model once all else is told of that, or not at all, as where they were stopped: who asks waits for neither.
            if (isBehind)
            {
                if (newest?.Invoke() is not { } hold) return Behind;
                UnawaitedWork.Observe(GiveAsync(hold, null, true, CancellationToken.None));
            }
            await next.WaitAsync(cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Ends all that is under way and removes the folder. Nothing is told of it after this began; done once nothing holds a file any more.</summary>
    public async ValueTask DisposeAsync()
    {
        KotlinServerModel? old;
        TaskCompletionSource waits;
        lock (gate)
        {
            if (closed) return;
            State = State with { InForce = 0, IsWorking = false, Reason = Closed };
            closed = true;
            (old, server, waits) = (server, null, changed);
        }
        // First: whoever has the turn is not to ask it for anything more, nor start it.
        old?.Close();
        await stop.CancelAsync().ConfigureAwait(false);
        waits.TrySetResult();
        // What has the turn ends by that. Should it not, what it writes goes as it ends.
        await turn.WaitAsync(LongestClose, CancellationToken.None).ConfigureAwait(false);
        Made(null);
        export?.Dispose();
    }
}
