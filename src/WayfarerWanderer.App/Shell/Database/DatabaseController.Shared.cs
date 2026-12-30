// From Passenger 697df6069 src/Passenger.App/Database/DatabaseController.File.cs and DatabaseController.Marks.cs, MIT
// (notices/Passenger/LICENSE): English literals in place of Words. In place of a whole document of the folder's, the file
// shared is .wayfarer/databases.json, which only connections the person chose to share are in, each written on its own.
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>The project folder's shared connections, listed before the person's own and followed as others change their file (a
/// pull, a teammate's branch checked out): taken in whole, but for one that something works on now, whose change waits until
/// that ends. A changed server is sent no login until the person agrees (<see cref="LoginServers"/>).</summary>
public sealed partial class DatabaseController
{
    private WatchedFile? sharedWatch;

    /// <summary>For tests: the watch of the shared file.</summary>
    internal WatchedFile? SharedWatch => sharedWatch;

    /// <summary>The file's entry each shared connection listed was made from, which a change of the person's is written over.</summary>
    private readonly Dictionary<Guid, SharedConnection> sharedAs = [];

    /// <summary>The shared connections whose change in the file waits, or whose going does.</summary>
    private readonly HashSet<Guid> sharedWaits = [];

    /// <summary>The file as last read, and the work on it, each after the one before: a read, or a change written.</summary>
    private SharedRead shared = new([], []);
    private Task sharing = Task.CompletedTask;

    /// <summary>The connections whose change is being written to the file, which take no other until that ends.</summary>
    private readonly HashSet<Guid> writing = [];

    /// <summary>What is wrong in the shared file, for the explorer to say: it does not read, or entries of it were left out.
    /// Null for nothing, and once the person closed it.</summary>
    public string? SharedProblem => sharedProblem == sharedProblemClosed ? null : sharedProblem;

    private string? sharedProblem;
    private string? sharedProblemClosed;

    public void CloseSharedProblem()
    {
        UiThread.Check();
        sharedProblemClosed = sharedProblem;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void FollowShared(ProjectSession? next)
    {
        sharedWatch?.Dispose();
        sharedWatch = null;
        sharedAs.Clear();
        sharedWaits.Clear();
        shared = new SharedRead([], []);
        sharedProblem = sharedProblemClosed = null;
        writing.Clear();
        if (next is null)
        {
            return;
        }
        sharedWatch = new WatchedFile(SharedConnections.FileOf(next.Root), "DB Deck", _ =>
        {
            UiThread.Post(ReadShared);
            return true;
        }, asSeen: true, makesFolder: false);
        ReadShared();
    }

    /// <summary>Looks again whether the shared file moved, as the window comes in front.</summary>
    public void LookAgain() => sharedWatch?.LookAgain();

    /// <summary>Work on the shared file, after what was asked of it before.</summary>
    private Task Next(Func<Task> work)
    {
        Task before = sharing;
        Task now = InTurnAsync();
        sharing = now;
        IdeErrors.Observe(now);
        return now;

        async Task InTurnAsync()
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            await work();
        }
    }

    /// <summary>Reads the shared file and takes it in, nothing of it opened.</summary>
    private void ReadShared()
    {
        if (session is not { } reading || lifetime.IsCancellationRequested)
        {
            return;
        }
        Next(async () =>
        {
            SharedRead read = await BackgroundWork.Run(() => SharedConnections.Read(reading.Root));
            if (session != reading || lifetime.IsCancellationRequested)
            {
                return;
            }
            if (read.Unread is null)
            {
                shared = read;
            }
            SaySharedProblem(read);
            TakeShared();
        });
    }

    private void SaySharedProblem(SharedRead read)
    {
        string? problem = read.Unread ?? (read.LeftOut.Count == 0 ? null : $"{SharedConnections.Said} has entries that are left out. {string.Join(". ", read.LeftOut.Take(3))}{(read.LeftOut.Count > 3 ? $", and {read.LeftOut.Count - 3} more" : string.Empty)}");
        if (problem == sharedProblem)
        {
            return;
        }
        sharedProblem = problem;
        sharedProblemClosed = null;
        if (problem is not null)
        {
            IdeErrors.Write($"Database: {problem}");
            say(problem);
        }
    }

    /// <summary>Whether something works on a connection now, which a change under it would break.</summary>
    private bool Works(DatabaseSource source) => Busy || Holds(source);

    /// <summary>Takes in the shared connections as their file has them now, in its order.</summary>
    private void TakeShared()
    {
        UiThread.Check();
        if (session?.Root is not { } folder)
        {
            return;
        }
        DatabaseSource[] before = [.. made.Where(m => m.Shared)];
        DatabaseSource[] own = [.. made.Where(m => !m.Shared)];
        List<DatabaseSource> listed = [];
        List<Guid> moved = [];
        sharedWaits.Clear();
        // One of the person's own keeps its place where a file names its id too.
        foreach (SharedConnection entry in shared.Connections.Where(e => own.All(o => o.Id != e.Id)))
        {
            DatabaseSource? had = before.FirstOrDefault(m => m.Id == entry.Id);
            DatabaseSource taken;
            try
            {
                taken = SharedConnections.AsMade(entry, State.SharedOwn.GetValueOrDefault(entry.Id.ToString()), folder);
            }
            catch (Exception gone) when (gone is FormatException or ArgumentException or IOException)
            {
                // What it names left the project folder since its file was read.
                IdeErrors.Write($"Database: {ContainerSecrets.InSaid(entry.Name)} of {SharedConnections.Said} is left out: {ContainerSecrets.InSaid(gone.Message)}");
                continue;
            }
            if (had is not null && had != taken && Works(had))
            {
                sharedWaits.Add(entry.Id);
                listed.Add(had);
                continue;
            }
            sharedAs[entry.Id] = entry;
            listed.Add(had == taken ? had : taken);
            if (had is not null && !had.GoesAs(taken))
            {
                moved.Add(had.Id);
            }
        }
        foreach (DatabaseSource gone in before.Where(b => listed.All(l => l.Id != b.Id)))
        {
            if (Works(gone))
            {
                sharedWaits.Add(gone.Id);
                listed.Add(gone);
            }
            else
            {
                sharedAs.Remove(gone.Id);
                moved.Add(gone.Id);
            }
        }
        bool named = !before.Select(b => (b.Id, b.Kind, b.ConnectionString)).ToHashSet().SetEquals(listed.Select(l => (l.Id, l.Kind, l.ConnectionString)));
        made.Clear();
        made.AddRange(listed);
        made.AddRange(own);
        foreach (Guid id in moved)
        {
            ForgetOf(id);
        }
        LetGoOf(moved);
        if (named)
        {
            // One found in the folder gives way to a connection of its database, and comes back as that goes.
            found = GiveWay([.. found.Where(f => !made.Any(m => m.Opens(f)))]);
            Follow();
        }
        if (listed.Any(l => !State.SharedOwn.ContainsKey(l.Id.ToString())))
        {
            Keep();
        }
        SeeMarks();
        Judge();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Takes what waited of the shared file, as what may have held a connection ends.</summary>
    private void TakeSharedWaiting()
    {
        if (sharedWaits.Any(id => Find(id) is not { } held || !Works(held)))
        {
            TakeShared();
        }
    }

    /// <summary>The person's own parts of the shared connections, those of one the file no longer names kept, as it may come back
    /// with a branch.</summary>
    private Dictionary<string, SharedOwn> OwnParts()
    {
        Dictionary<string, SharedOwn> parts = new(State.SharedOwn);
        foreach (DatabaseSource source in made.Where(m => m.Shared && !sharedWaits.Contains(m.Id)))
        {
            try
            {
                if (session is { } open)
                {
                    SharedOwn own = SharedConnections.Of(source, open.Root).Own;
                    // Of another kind of database for now, as on another branch: the options of the one before wait for it.
                    parts[source.Id.ToString()] = own.Options.Length == 0 && parts.GetValueOrDefault(source.Id.ToString()) is { Options.Length: > 0 } before && before.Kind != own.Kind
                        ? own with { Kind = before.Kind, Options = before.Options } : own;
                }
            }
            catch (Exception unfit) when (unfit is FormatException or ArgumentException or IOException)
            {
                parts.TryAdd(source.Id.ToString(), new SharedOwn(source.Kind, string.Empty, source.Tunnel?.KeyFile, source.Tunnel?.HostKeys ?? [], source.SignIn));
            }
        }
        return parts;
    }

    /// <summary>Why a connection can't be shared in the project folder, or no longer be: null where it can. What it would hold is
    /// <see cref="SharedAs"/>'s to say.</summary>
    public string? WhyNotShare(DatabaseSource source) => session is not { } open ? Refusals.NoFolder
        : !open.IsTrusted ? Refusals.Untrusted
        : source.Found is not null ? Refusals.SharesFound
        : writing.Contains(source.Id) ? Refusals.SharedWriting(source.Named)
        : Works(source) || sharedWaits.Contains(source.Id) ? Refusals.ConnectionInUse(source.Named) : null;

    /// <summary>What sharing a connection writes, as text, and the names of what of it stays the person's own; the refusal where
    /// it can't be shared.</summary>
    public (string? Written, IReadOnlyList<string> Stays, string? WhyNot) SharedAs(DatabaseSource source)
    {
        UiThread.Check();
        if (WhyNotShare(source) is { } why)
        {
            return (null, [], why);
        }
        try
        {
            (SharedConnection entry, _, IReadOnlyList<string> stays) = SharedConnections.Of(source, session!.Root);
            return (SharedConnections.Shown(entry), stays, null);
        }
        catch (Exception refused) when (refused is FormatException or ArgumentException or IOException)
        {
            return (null, [], Refusals.NotShared(source.Named, ContainerSecrets.InSaid(refused.Message)));
        }
    }

    /// <summary>Shares one of the person's own connections in the project folder, its secrets, key file, host keys and cloud
    /// sign-in staying with them: written to the file first, then no longer kept as their own. False where it was not, said.</summary>
    public Task<bool> ShareAsync(DatabaseSource source) => MoveSharedAsync(source, share: true);

    /// <summary>Takes a shared connection out of the project's file and keeps it as the person's own, whole.</summary>
    public Task<bool> UnshareAsync(DatabaseSource source) => MoveSharedAsync(source, share: false);

    private async Task<bool> MoveSharedAsync(DatabaseSource asked, bool share)
    {
        UiThread.Check();
        bool done = false;
        ProjectSession? asking = session;
        await Next(async () =>
        {
            if (session is not { } open || open != asking || Find(asked.Id) is not { } listed || made.FirstOrDefault(m => m.Id == asked.Id) is not { } source || source.Shared == share
                || !listed.GoesAs(asked) || listed.Mark != asked.Mark || listed.Name != asked.Name)
            {
                Refuse(Refusals.ConnectionMoved(asked.Named));
                return;
            }
            if (ByAgent() || WhyNotShare(source) is not null)
            {
                Refuse(ByAgent() ? Refusals.AsksThePerson : WhyNotShare(source)!);
                return;
            }
            SharedConnection? next = null;
            SharedOwn? own = null;
            if (share)
            {
                try
                {
                    (next, own, _) = SharedConnections.Of(source, open.Root);
                }
                catch (Exception refused) when (refused is FormatException or ArgumentException or IOException)
                {
                    Refuse(Refusals.NotShared(source.Named, ContainerSecrets.InSaid(refused.Message)));
                    return;
                }
            }
            SharedConnection? was = share ? null : sharedAs.GetValueOrDefault(source.Id);
            // Asked before it moves: whether its login goes where it belongs now, which it then goes on to.
            bool belonged = LoginServers.Belongs(source);
            string? why;
            writing.Add(source.Id);
            try
            {
                why = await ChangeSharedAsync(open, source.Id, was, next);
            }
            finally
            {
                if (session == open)
                {
                    writing.Remove(source.Id);
                }
            }
            if (session != open)
            {
                return;
            }
            if (why is not null)
            {
                Refuse(why);
                ReadShared();
                return;
            }
            int at = made.FindIndex(m => m.Id == source.Id);
            // As its file is read back, so nothing of it moves as it is.
            DatabaseSource kept = share ? SharedConnections.AsMade(next!, own, open.Root) : (at >= 0 ? made[at] : source) with { Shared = false };
            if (!kept.GoesAs(source))
            {
                ForgetOf(source.Id);
                LetGoOf([source.Id]);
            }
            if (at >= 0)
            {
                made.RemoveAt(at);
            }
            made.Insert(share ? made.Count(m => m.Shared) : made.Count, kept);
            if (share)
            {
                sharedAs[source.Id] = next!;
                shared = shared with { Connections = [.. shared.Connections.Where(c => c.Id != source.Id), next!] };
            }
            else
            {
                sharedAs.Remove(source.Id);
                shared = shared with { Connections = [.. shared.Connections.Where(c => c.Id != source.Id)] };
            }
            Keep();
            if (belonged)
            {
                KeepServer(kept, LoginServers.RecordOf(kept));
            }
            SeeMark(kept, kept.Mark);
            Judge();
            Tell(share ? $"{kept.Named} is shared in {SharedConnections.Said}. Commit the file for your team to get it" : $"{kept.Named} is no longer shared: {SharedConnections.Said} was changed, and the connection is yours alone");
            done = true;
            // What others changed beside it meanwhile.
            ReadShared();
        });
        return done;
    }

    /// <summary>Writes a change to the shared file: why it was not written, null where it was. The file is then taken for seen, and is to be read
    /// after this: one put back before its watch heard of the change would look as if it had never moved.</summary>
    private async Task<string?> ChangeSharedAsync(ProjectSession open, Guid id, SharedConnection? was, SharedConnection? next)
    {
        (string? why, FileStamp? stamp) = await BackgroundWork.Run(() => (SharedConnections.Change(open.Root, id, was, next), FileStamp.Of(SharedConnections.FileOf(open.Root))));
        if (why is null && session == open)
        {
            sharedWatch?.Saw(stamp);
        }
        return why;
    }

    /// <summary>Why the person's change of a shared connection can't be written to the project's file; null where it can.</summary>
    private string? WhyNotWritten(DatabaseSource original, DatabaseSource? changed)
    {
        if (writing.Contains(original.Id))
        {
            return Refusals.SharedWriting(original.Named);
        }
        if (!original.Shared)
        {
            return null;
        }
        if (session is not { IsTrusted: true } open)
        {
            return Refusals.Untrusted;
        }
        if (sharedWaits.Contains(original.Id))
        {
            return Refusals.ConnectionInUse(original.Named);
        }
        // Others changed it while the person did (its dialog stood open): theirs is not written over.
        if (made.FirstOrDefault(m => m.Id == original.Id) is not { } now || !now.GoesAs(original) || now.Name != original.Name || now.Mark != original.Mark)
        {
            return Refusals.ConnectionMoved(original.Named);
        }
        try
        {
            _ = changed is null ? default : SharedConnections.Of(changed, open.Root);
            return null;
        }
        catch (Exception refused) when (refused is FormatException or ArgumentException or IOException)
        {
            return Refusals.NotShared(original.Named, ContainerSecrets.InSaid(refused.Message));
        }
    }

    /// <summary>Writes the person's change of a shared connection to the project's file, null taking it out, and only then has
    /// it so here (<paramref name="done"/>); one that is not written is said, and the connection stands as it was, whole. A
    /// connection of the person's own, or a change of what they alone have of one, is done at once.</summary>
    private Task<bool> WrittenAsync(DatabaseSource original, DatabaseSource? changed, Action done)
    {
        SharedConnection? was = sharedAs.GetValueOrDefault(original.Id);
        SharedConnection? next = original.Shared && changed is not null && session is not null ? SharedConnections.Of(changed, session.Root).Entry : null;
        if (!original.Shared || was == next || session is not { } open)
        {
            done();
            return Task.FromResult(true);
        }
        writing.Add(original.Id);
        return WriteAsync();

        async Task<bool> WriteAsync()
        {
            bool written = false;
            await Next(async () =>
            {
                string? why;
                try
                {
                    why = session == open ? await ChangeSharedAsync(open, original.Id, was, next) : null;
                }
                finally
                {
                    if (session == open)
                    {
                        writing.Remove(original.Id);
                    }
                }
                if (session != open)
                {
                    return;
                }
                if (why is not null)
                {
                    Refuse(why);
                    ReadShared();
                    return;
                }
                if (next is null)
                {
                    sharedAs.Remove(original.Id);
                }
                else
                {
                    sharedAs[original.Id] = next;
                }
                shared = shared with { Connections = [.. shared.Connections.Select(c => c.Id == original.Id ? next : c).OfType<SharedConnection>()] };
                done();
                written = true;
                // What others changed beside it meanwhile.
                ReadShared();
            });
            return written;
        }
    }

    /// <summary>The mark the person last saw on a connection that the project's shared file no longer gives it; none where it has
    /// it still, where they took it off themselves or closed the notice, and for a connection of their own.</summary>
    public DatabaseMark MarkGone(DatabaseSource source) =>
        source.Shared && logins?.Value.Marks.GetValueOrDefault(source.SettingsAccount) is { } seen && seen != source.Mark ? seen : DatabaseMark.None;

    /// <summary>The first connection listed whose mark is gone, null for none.</summary>
    public DatabaseSource? FirstMarkGone => Sources.FirstOrDefault(s => MarkGone(s) != DatabaseMark.None);

    /// <summary>Marks a connection again as the person last saw it, in the project's shared file.</summary>
    public void MarkAgain(DatabaseSource source)
    {
        if (!AgentsMark() && MarkGone(source) is var gone && gone != DatabaseMark.None)
        {
            SetMark(source, gone);
        }
    }

    /// <summary>Closes the notice that a connection's mark is gone, which then says nothing more of it.</summary>
    public void CloseMarkGone(DatabaseSource source)
    {
        if (!AgentsMark())
        {
            SeeMark(source, source.Mark);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether this flow is an agent's, which hears of a mark gone and answers nothing for the person, told so.</summary>
    private bool AgentsMark()
    {
        if (!ByAgent())
        {
            return false;
        }
        Refuse(Refusals.MarkByThePerson);
        return true;
    }

    /// <summary>Takes each mark the shared connections have now for seen, but over one that is gone, which waits to be told.</summary>
    private void SeeMarks()
    {
        if (logins is not { } document)
        {
            return;
        }
        Dictionary<string, DatabaseMark> seen = new(document.Value.Marks);
        foreach (DatabaseSource source in made.Where(m => m.Shared && m.Mark != DatabaseMark.None && seen.GetValueOrDefault(m.SettingsAccount) == DatabaseMark.None))
        {
            seen[source.SettingsAccount] = source.Mark;
        }
        KeepMarks(document, seen);
    }

    /// <summary>Takes a shared connection's mark as the person has it now, their own change; an agent's is none of theirs.</summary>
    private void SeeMark(DatabaseSource source, DatabaseMark mark)
    {
        if (logins is { } document && !ByAgent() && source.Shared)
        {
            KeepMarks(document, new(document.Value.Marks) { [source.SettingsAccount] = mark });
        }
    }

    private static void KeepMarks(StateDocument<LoginServersState> document, Dictionary<string, DatabaseMark> marks)
    {
        if (marks.Count != document.Value.Marks.Count || marks.Any(m => !document.Value.Marks.TryGetValue(m.Key, out DatabaseMark was) || was != m.Value))
        {
            document.Set((document.Value with { Marks = marks }).Clamped());
        }
    }
}
