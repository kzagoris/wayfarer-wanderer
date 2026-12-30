using System.Security.Cryptography;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A link that is not evaluated, or whose answer is not taken.</summary>
internal sealed class LinkRefused(LinkRefusal refusal) : Exception(refusal.Reason)
{
    public LinkRefusal Refusal => refusal;
}

/// <summary>
/// The imports of an opened folder and of the builds linked in it: a <see cref="WorkspaceImportSession"/> an owner, each with its own
/// watcher and cache file, whose accepted models are merged into one <see cref="LinkedWorkspace"/>. Evaluations of different owners
/// follow one another (<see cref="ImportTurns"/>). With no link there is the opened folder's session alone.
/// <para>Locks are taken in this order, and never the other way round: a session's lock for telling, <see cref="gate"/>, a session's
/// gate. The turns' lock is taken with any of them held and takes none. A merge takes what a session has at that moment, with both gates
/// held, so whichever of two imports is heard of first the later model is the one shown, and what an older import has to say after a newer
/// one spoke is left out (<see cref="IsNext"/>). <see cref="Changed"/> and <see cref="Said"/> are raised with none held, each on a pool thread and one at
/// a time: nothing here waits for whoever hears them, but a close, and that within its limit.
/// <see cref="changing"/> is waited for with none held, and has the list of links changed by one at a time.</para>
/// </summary>
public sealed class LinkedImports : IAsyncDisposable
{
    /// <summary>What the cache files of links are called, before a digest of whose each is.</summary>
    internal const string CachePrefix = "linked-model-";

    private const string NotTrusted = "The folder is not trusted, so its build is not read.";

    /// <summary>The place in the turns an open of the folder keeps before its import begins: no import has this generation.</summary>
    private const long Opening = 0;

    private const int LongestReason = 1000;

    /// <summary>How many cache files are looked at at a time.</summary>
    internal const int SweptAtOnce = 64;

    /// <summary>The most lines that wait for whoever hears them; further ones are left out.</summary>
    private const int MostLines = 1000;

    /// <summary>How long a cancelled evaluation keeps the others waiting. Gradle ends its daemon itself where a build has not stopped after ten seconds.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly string root;
    private readonly Func<IWorkspaceImporter> importers;
    private readonly string? state;
    private readonly TimeSpan? debounce;
    private readonly TimeSpan patience;
    private readonly LinkedBuildRegistry? registry;
    private readonly LinkScope scope;
    private readonly ImportTurns turns = new();
    private readonly ImportTurns.Party ownTurn;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim changing = new(1, 1);
    private readonly object gate = new();
    /// <summary>Held as the list of links is read and what it says is taken, so that an older reading is never taken after a newer one. It is
    /// taken with nothing held.</summary>
    private readonly Lock reading = new();
    private readonly List<Link> links = [];
    /// <summary>What was wrong with the list as it was last read, which is not said again.</summary>
    private HashSet<string> wrong = [];
    private int lastPlace = LinkedWorkspace.OwnPlace;
    private long lastInstance;
    private LinkedWorkspace view;
    private LinkedWorkspace told;
    private Task telling = Task.CompletedTask;
    private bool isTelling;

    /// <summary>Whether something was linked when it was last told.</summary>
    private bool toldLinks;
    /// <summary>Done once the sessions that no owner has any more write nothing.</summary>
    private Task leaving = Task.CompletedTask;
    private readonly Word ownWord = new();
    private Course ownCourse = new();
    /// <summary>The entries of the list that do not read, as it was last read.</summary>
    private IReadOnlyList<KeptLink> unread = [];
    /// <summary>Whether something other than the workspace changed that is to be told (<see cref="LinksChanged"/>).</summary>
    private bool isRestless;
    /// <summary>Done as the folder closes, once no evaluation goes on or the close waits for none any more; and whether one was left then.</summary>
    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool outlasted;
    /// <summary>The lines still to be said, held while they are read or changed, and who says them.</summary>
    private readonly Queue<string> lines = [];
    private Task saying = Task.CompletedTask;
    private bool isSaying, isSilent;
    /// <summary>The last import of the opened folder's own whose word is in the view, as <see cref="Link.Told"/> is a link's.</summary>
    private long ownTold;
    private volatile bool isContainer;
    private bool left;
    /// <summary>Whether the opened folder's trust was taken back: its links come back as it is opened or imported again, after its own build.</summary>
    private bool folderLost;
    private bool closed;
    private ProjectHosts.HostLease? ownLease;
    private Task? disposal;

    /// <summary>Which ends of a session's imports are taken in, whatever came of them; with the gate held.</summary>
    private sealed class Word
    {
        /// <summary>The last import that was heard to end.</summary>
        public long Last { get; set; }

        private TaskCompletionSource next = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Done as the next is heard.</summary>
        public Task Next => next.Task;

        public void Heard()
        {
            next.TrySetResult();
            next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>How an owner's imports go, beside what its slice says of its model; with the gate held.</summary>
    private sealed class Course
    {
        /// <summary>When the import that runs or waits for its turn began; null while there is none.</summary>
        public DateTimeOffset? Since { get; set; }

        /// <summary>The last import that ended by itself and was heard of. What an older one has to say comes too late.</summary>
        public long Heard { get; set; }

        /// <summary>When the model that is shown was accepted; null for one of an earlier run, and for none.</summary>
        public DateTimeOffset? ImportedAt { get; set; }

        /// <summary>Whether the last import that ended by itself failed. A cancelled one says nothing of that.</summary>
        public bool HasFailed { get; set; }

        /// <summary>Whether it was refused as its folder is not there, cannot be read or is another.</summary>
        public bool IsUnavailable { get; set; }

        /// <summary>Why it failed, for one that has no slice to say it.</summary>
        public string? Problem { get; set; }

        /// <summary>The JDK the last import that ended by itself could not start without; null where it could.</summary>
        public JdkRequirement? MissingJdk { get; set; }

        /// <summary>What was known of the model before the import that was cancelled last; null once another ended by itself.</summary>
        public SliceHealth? Before { get; set; }

        /// <summary>What the model is worth since an import was stopped that its written build files needed, until its slice says so too; null at any other time.</summary>
        public SliceHealth? Written { get; set; }

        /// <summary>Whether the import that runs was cancelled for this owner alone, whose slice stays as it is then.</summary>
        public bool IsCancelledAlone { get; set; }
    }

    /// <summary>A build linked in the folder, for as long as it is linked and the folder open. All of it is read and changed with the gate held.</summary>
    private sealed class Link(KeptLink kept, int place, ProjectHosts.HostLease lease)
    {
        /// <summary>Its entry in the list as that was last read, which is of the same build always.</summary>
        public KeptLink Kept { get; set; } = kept;

        public string Root => Kept.Build!.Root;

        /// <summary>Told apart by it from every other link of this folder's, one of the same build before or after it too.</summary>
        public long Instance { get; init; }

        /// <summary>Another where the links' order in the list changed; none is given twice.</summary>
        public int Place { get; set; } = place;

        public ProjectHosts.HostLease Lease => lease;

        public JvmOwnerKey Key { get; set; } = kept.Build!.Key;

        /// <summary>None before it is first admitted, and once its trust was taken back.</summary>
        public WorkspaceImportSession? Session
        {
            get => session;
            set => (session, Told, Word.Last, Course) = (value, 0, 0, new());
        }

        /// <summary>How the imports of its session go; of the refusal, for one that has none.</summary>
        public Course Course { get; private set; } = new();

        /// <summary>Stops every import of it that was asked for until now, wherever that has got to.</summary>
        public CancellationTokenSource Stopping { get; set; } = new();

        /// <summary>What stops its first import, from before the link can be seen until that is begun; null from then on.</summary>
        public CancellationToken? First { get; set; }

        private WorkspaceImportSession? session;

        /// <summary>The last import of its session whose word is in the view.</summary>
        public long Told { get; set; }

        /// <summary>What was heard of its session's imports.</summary>
        public Word Word { get; } = new();

        /// <summary>How many of <see cref="ImportedAsync"/> go on for it or are about to.</summary>
        public int Importing { get; set; }

        /// <summary>The place in the turns of the last session made for it.</summary>
        public ImportTurns.Party? Turn { get; set; }

        /// <summary>Whether it was not imported for being a part of another owner's model, and is to be once it is that no more.</summary>
        public bool IsCovered { get; set; }

        /// <summary>Whether it is to be imported once it is trusted again.</summary>
        public bool IsUntrusted { get; set; }

        /// <summary>Done once its session writes nothing more; null while it is linked.</summary>
        public Task? Gone { get; set; }

        /// <summary>The keys it had before, whose cache files go once a model of the one it has is accepted.</summary>
        public HashSet<JvmOwnerKey> Former { get; } = [];
    }

    /// <param name="root">The opened folder.</param>
    /// <param name="importers">Makes what evaluates, one an owner.</param>
    /// <param name="cacheFile">Where the opened folder's model is kept; the links' list and models are kept beside it. With null nothing is kept, and nothing can be linked.</param>
    /// <param name="debounce">How long build inputs must be quiet before their owner is imported again.</param>
    /// <param name="patience">How long a cancelled evaluation that does not end keeps the other owners waiting; 30 seconds where null.</param>
    public LinkedImports(string root, Func<IWorkspaceImporter> importers, string? cacheFile, TimeSpan? debounce = null, TimeSpan? patience = null)
    {
        this.patience = patience ?? Patience;
        this.root = Path.GetFullPath(root);
        this.importers = importers;
        this.debounce = debounce;
        if (cacheFile is not null)
        {
            state = Path.GetDirectoryName(Path.GetFullPath(cacheFile))!;
            registry = new(Path.Combine(state, LinkedBuildRegistry.FileName));
        }
        view = told = LinkedWorkspace.Of(this.root);
        scope = new(this.root, WorkspaceTrust.Trusts, () => [.. View.Slices.Select(slice => slice.Snapshot).OfType<WorkspaceSnapshot>()]) { Refuses = folder => Refuses?.Invoke(folder) == true };
        ownTurn = new(turns, first: true);
        Own = new(new TurnedImporter(importers(), ownTurn, new(this.patience, generation => GivenUp(null, Own!, generation), lifetime.Token), before: Readable, isLinked: () => Links.Count > 0), cacheFile, debounce) { KeepsFreshness = () => HasLinks, Now = () => Clock.GetUtcNow() };
        Own.Started += generation => Began(null, Own, ownTurn, generation);
        Own.Ended += ending => Ended(null, Own, ownTurn, ending);
        WorkspaceTrust.Changed += OnTrustChanged;
    }

    /// <summary>The opened folder's own imports, whose events are its alone. They are asked for here (<see cref="OpenAsync"/>, <see cref="ImportAsync"/>), its inputs' among them.</summary>
    public WorkspaceImportSession Own { get; }

    /// <summary>The model of the opened folder's own build, the very one <see cref="Own"/> accepted; null where it has none, as for a container.</summary>
    public WorkspaceSnapshot? Snapshot => isContainer ? null : Own.State.Current;

    /// <summary>Whether the folder has no build of its own but builds linked in it, as the last open or import found it.</summary>
    public bool IsContainer => isContainer;

    /// <summary>Tells one state of the builds from another: the same object for as long as none came, went or is another. An import that only began or ended is told of
    /// (<see cref="LinksChanged"/>) and leaves it.</summary>
    public object State => View;

    /// <summary>The workspace as it stands.</summary>
    internal LinkedWorkspace View
    {
        get
        {
            lock (gate)
            {
                return view;
            }
        }
    }

    /// <summary>Takes hold of the models the workspace shows, each owner's as its session has it now; null where there is none that may be used. With no
    /// link it is the opened folder's own hold, merged or not, as <see cref="WorkspaceImportSession.Hold"/> gives it.</summary>
    internal WorkspaceHold? Hold()
    {
        // The gate is held all through, so of two holds one has every owner as it was before the other. No session takes it with its own held.
        lock (gate)
        {
            if (links.Count == 0)
            {
                return Own.Hold() is { } own ? new(this, view.Revision, true, [new(Own, own, own.Snapshot, OwnerName.Alone)]) : null;
            }
            if (closed || !WorkspaceTrust.Trusts(root))
            {
                return null;
            }
            List<HeldOwner> owners = [];
            foreach ((WorkspaceSlice slice, WorkspaceImportSession session) in Shown())
            {
                if (session.Hold() is { } hold)
                {
                    owners.Add(new(session, hold, slice.Snapshot!, OwnerName.Of(view, slice)));
                }
            }
            return owners.Count == 0 ? null : new(this, view.Revision, false, owners);
        }
    }

    /// <summary>The models of all builds, for the Java server; null where nothing is linked, whose server has <see cref="Snapshot"/>, and where no build has a model.</summary>
    public JavaModels? JavaModels => Hold() is { IsAlone: false } hold ? new(hold) : null;

    /// <summary>What has become of the workspace a hold is of: closed, not trusted, or replaced where another set of owners is shown or another model of one.
    /// What became of each owner's own hold is that hold's to say, and all there is to say with no link.</summary>
    internal HoldEnd Standing(WorkspaceHold hold)
    {
        lock (gate)
        {
            if (hold.IsAlone && links.Count == 0)
            {
                return HoldEnd.None;
            }
            if (closed)
            {
                return HoldEnd.Closed;
            }
            if (!WorkspaceTrust.Trusts(root))
            {
                return HoldEnd.Untrusted;
            }
            // Without a link there is nothing to be in conflict with, and the opened folder's own model stands from the moment it was accepted.
            (WorkspaceSnapshot Snapshot, WorkspaceImportSession Session)[] shown = links.Count == 0
                ? Own.State.Current is { } own ? [(own, Own)] : [] : [.. Shown().Select(one => (one.Slice.Snapshot!, one.Session))];
            return shown.Length == hold.Owners.Count
                && shown.All(one => hold.Owners.Any(owner => ReferenceEquals(owner.Session, one.Session) && ReferenceEquals(owner.Snapshot, one.Snapshot))) ? HoldEnd.None : HoldEnd.Replaced;
        }
    }

    /// <summary>Whether every build a hold is of is shown still, by the same session: whatever model it has by now.</summary>
    internal bool HasAll(WorkspaceHold hold)
    {
        lock (gate)
        {
            if (links.Count == 0)
            {
                return hold.IsAlone || !isContainer && hold.Owners.All(owner => ReferenceEquals(owner.Session, Own));
            }
            WorkspaceImportSession[] shown = [.. Shown().Select(one => one.Session)];
            return hold.Owners.All(owner => shown.Contains(owner.Session));
        }
    }

    /// <summary>Whether the build of a session is shown still, with whatever model it has by now.</summary>
    internal bool IsShown(WorkspaceImportSession session)
    {
        lock (gate)
        {
            return links.Count == 0 ? ReferenceEquals(session, Own) : Shown().Any(one => ReferenceEquals(one.Session, session));
        }
    }

    /// <summary>The hold to start a server with. It waits for each build that is read and has no model yet, and for a model that was accepted to be shown, but no longer
    /// than <paramref name="most"/>: a build that hangs keeps no server from the others.</summary>
    internal async Task<WorkspaceHold?> SettledAsync(TimeSpan most, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(most);
        while (true)
        {
            TaskCompletionSource other = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void Heard(LinkedWorkspace now) => other.TrySetResult();
            Changed += Heard;
            try
            {
                WorkspaceImportSession[] sessions;
                lock (gate)
                {
                    sessions = closed ? [] : [Own, .. links.Select(link => link.Session).OfType<WorkspaceImportSession>()];
                }
                Task[] reading = [.. sessions.Where(session => session.IsImporting && session.Hold() is null).Select(session => session.WhenIdleAsync(limit.Token))];
                WorkspaceHold? hold = Hold();
                if (reading.Length == 0 && hold?.End != HoldEnd.Replaced)
                {
                    return hold;
                }
                await (reading.Length == 0 ? other.Task : Task.WhenAll(reading)).WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (!limit.IsCancellationRequested)
            {
                // A link went meanwhile, and its session with it: what is left is looked at again.
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return Hold();
            }
            finally
            {
                Changed -= Heard;
            }
        }
    }

    /// <summary>Does <paramref name="put"/> while nothing is merged, linked or unlinked and no session of the hold's accepts a model, where the hold still stands.</summary>
    internal HoldEnd Put(WorkspaceHold hold, Action put)
    {
        lock (gate)
        {
            if (!hold.IsAlone || links.Count > 0)
            {
                HoldEnd end = hold.End;
                return end == HoldEnd.None ? hold.PutHeld(put) : end;
            }
        }
        return hold.PutHeld(put);
    }

    /// <summary>The owners the workspace shows a model of, with their sessions; asked with the gate held.</summary>
    private IEnumerable<(WorkspaceSlice Slice, WorkspaceImportSession Session)> Shown()
    {
        foreach (WorkspaceSlice slice in view.Slices)
        {
            if (slice.Snapshot is not null && (slice.Place == LinkedWorkspace.OwnPlace ? Own : links.Find(link => link.Place == slice.Place)?.Session) is { } session)
            {
                yield return (slice, session);
            }
        }
    }

    /// <summary>The links that read, as they were linked. They are the registry's as it was last read here: as the folder is opened or imported, and before
    /// each import of a link, with its answer and before its model is kept.</summary>
    internal IReadOnlyList<KeptLink> Links
    {
        get
        {
            lock (gate)
            {
                return [.. links.Select(link => link.Kept)];
            }
        }
    }

    /// <summary>The workspace is another: raised on a pool thread, one at a time, with the newest there is, so some revisions are passed
    /// over. Nothing is raised once closed.</summary>
    internal event Action<LinkedWorkspace>? Changed;

    /// <summary>A linked build came, went or is another by now, or an import of an owner began or ended: raised as <see cref="Changed"/> is. Never where nothing was linked.</summary>
    public event Action? LinksChanged;

    /// <summary>Whether a build is linked, whatever is known of it.</summary>
    public bool HasLinks
    {
        get
        {
            lock (gate)
            {
                return links.Count > 0;
            }
        }
    }

    /// <summary>A line for the log about a link: raised on a pool thread, one at a time and in order. Nothing is raised once closed.</summary>
    public event Action<string>? Said;

    /// <summary>The folder is a container no more, its last link gone: whoever has it imports it again, as a folder like any other. Raised on
    /// any thread with no lock held.</summary>
    public event Action? OwnAgain;

    /// <summary>The folder has become a container, and what it had of a build of its own is gone: its model, the holds of that, its watcher and its
    /// import. Raised once for each time it does, on any thread with no lock held; not as it is opened, where there was none yet.</summary>
    public event Action? OwnGone;

    /// <summary>For tests: told of each session made for a link, and just before a merge of an owner's model, with its place.</summary>
    internal Action<WorkspaceImportSession>? Made { get; set; }

    internal Action<int>? Merging { get; set; }

    /// <summary>For tests: has a link read again as its build files were written, in its own time.</summary>
    internal Func<Func<Task>, Task>? Rereading { get; set; }

    /// <summary>For tests: run before the imports of links are begun, which can be seen by then.</summary>
    internal Action? Dispatching { get; set; }

    /// <summary>How long a close waits for evaluations to stop where builds are linked, and then for whoever hears of them, in place of
    /// <see cref="ProjectHostOptions.StopLimit"/>: for one that is given less time itself.</summary>
    public TimeSpan? ClosesWithin { get; set; }

    /// <summary>Whether a build is or was linked while the folder was open, asked with the gate held. A folder that never had one closes as it did before there were links.</summary>
    private bool HadLinks => lastPlace > LinkedWorkspace.OwnPlace;

    internal bool IsClosed
    {
        get
        {
            lock (gate)
            {
                return closed;
            }
        }
    }

    /// <summary>Opens the folder and the builds linked in it. Answers for the folder's own build, as <see cref="WorkspaceImportSession.OpenAsync"/>
    /// does; null, and nothing asked, for a container. The links are opened after it, unwaited.</summary>
    public async Task<WorkspaceSnapshot?> OpenAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Link> opening = [];
        FolderTrusted();
        // The list is the IDE's own, but what it names is looked at only in a folder that is trusted.
        if (registry is not null && WorkspaceTrust.Trusts(root))
        {
            await changing.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                opening = Listed().Without;
                Sweep();
            }
            finally
            {
                changing.Release();
            }
        }
        if (DecideContainer())
        {
            Import(opening);
            return null;
        }
        if (opening.Count == 0)
        {
            return await OpenOwnAsync(cancellationToken).ConfigureAwait(false);
        }
        ownTurn.Want(Opening);
        try
        {
            Task<WorkspaceSnapshot?> own = OpenOwnAsync(cancellationToken);
            Import(opening);
            return await own.ConfigureAwait(false);
        }
        finally
        {
            ownTurn.End(Opening);
        }
    }

    /// <summary>Imports the opened folder's own build, as <see cref="WorkspaceImportSession.RefreshAsync(string, CancellationToken)"/> does. Null,
    /// and nothing asked, for a container (<see cref="IsContainer"/>), which is looked at anew.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <param name="isForWritten">Whether its build files were written, and nothing else asks: null too, and nothing asked, where an import accepted since has read them.</param>
    public async Task<WorkspaceSnapshot?> ImportAsync(CancellationToken cancellationToken = default, bool isForWritten = false)
    {
        bool returned = FolderTrusted();
        // Another window may have changed the list. With no link in either there is none to read.
        IReadOnlyList<Link> added = registry is not null && WorkspaceTrust.Trusts(root) && (Links.Count > 0 || registry.Exists) ? Listed().Added : [];
        if (DecideContainer())
        {
            Import(added);
            ComeBack();
            return null;
        }
        LeaseOwn();
        Task<WorkspaceSnapshot?> own = isForWritten ? Own.RefreshWrittenAsync(root, cancellationToken) : Own.RefreshAsync(root, cancellationToken);
        Import(added);
        if (returned)
        {
            ComeBack();
        }
        return await own.ConfigureAwait(false);
    }

    /// <summary>Whether the person's kept answer for a folder about to be linked, by its canonical path, is that it is not trusted, whatever trust it has by the folder around it. Asked on any
    /// thread, before anything of the folder is read.</summary>
    public Func<string, bool>? Refuses { get; set; }

    /// <summary>What time it is, for <see cref="Statuses"/>.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>What linking a folder would come to now, by the very judgement <see cref="LinkAsync"/> makes. Nothing is written, and nothing of the folder is run.</summary>
    internal async Task<LinkDecision> JudgedAsync(string folder, CancellationToken cancellationToken = default)
    {
        if (registry is null)
        {
            return NothingKept;
        }
        ObjectDisposedException.ThrowIf(IsClosed, this);
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        CancellationToken stop = either.Token;
        LinkDecision decision = await Task.Run(() => registry.Judged(scope with { Stop = stop }, folder), stop).ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        return decision;
    }

    /// <summary>The build that linking a folder would link, or why it would be refused. Off the caller's thread; it writes and runs nothing.</summary>
    public async Task<LinkCandidate> LookAsync(string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        LinkDecision decision = await JudgedAsync(folder, cancellationToken).ConfigureAwait(false);
        return decision.Link is { } link ? new(link.Path, link.System, link.EntryFile, null) { Root = link.Root } : new(null, null, null, Bounded(decision.Refusal!.Reason));
    }

    /// <summary>Links the build that was found (<see cref="LookAsync"/>), and no other, and begins its import. Null once it is linked; else why it is not: <see cref="LinkCandidate.Changed"/> where
    /// another is there by now.</summary>
    public async Task<string?> LinkBuildAsync(LinkCandidate shown, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shown);
        if (shown.WhyNot is { } whyNot) return whyNot;
        return (await LinkAsync(scope with { Shown = shown }, shown.Path!, null, cancellationToken).ConfigureAwait(false)).Refusal is { } refusal ? Bounded(refusal.Reason) : null;
    }

    /// <summary>Links whatever build a folder has: for tests, which show none first.</summary>
    internal async Task<string?> LinkBuildAsync(string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return (await LinkAsync(folder, null, cancellationToken).ConfigureAwait(false)).Refusal is { } refusal ? Bounded(refusal.Reason) : null;
    }

    /// <summary>Takes a link away, one too that does not read or is refused (<see cref="Statuses"/>), and leaves its folder as it is. Null once it is gone; else why it stays.</summary>
    public async Task<string?> UnlinkAsync(BuildStatus build, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(build);
        return build.Kept is { } kept ? await UnlinkAsync(kept, kept.Build is null ? null : build.Instance, cancellationToken).ConfigureAwait(false) : "The opened folder's own build is no link.";
    }

    /// <summary>Why a link is not in the list any more as it was, which another window may have changed; null where it is. It reads a file, so not on a window's thread.</summary>
    public string? WhyNotLinked(BuildStatus build)
    {
        ArgumentNullException.ThrowIfNull(build);
        KeptLinks? kept = registry?.Read();
        return kept?.Problem ?? (build.Kept?.Build is { } its && kept?.Links.Any(one => one.Build == its) == true ? null : BuildStatus.NotLinked);
    }

    private static LinkDecision NothingKept => new(null, new(LinkRefusalKind.Registry, "Nothing is kept of this folder, so no build can be linked in it."));

    /// <summary>Links a folder and begins its import, or says why not.</summary>
    internal Task<LinkDecision> LinkAsync(string folder, JvmBuildSystem? stated = null, CancellationToken cancellationToken = default) => LinkAsync(scope, folder, stated, cancellationToken);

    private async Task<LinkDecision> LinkAsync(LinkScope by, string folder, JvmBuildSystem? stated, CancellationToken cancellationToken)
    {
        if (registry is null)
        {
            return NothingKept;
        }
        LinkDecision decision;
        await changing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            CancellationToken stop = either.Token;
            decision = await Task.Run(() => registry.Add(by, folder, stated, stop), stop).ConfigureAwait(false);
            if (decision.Link is { } made)
            {
                // The others are as they were: a link refused before is not tried again for this one.
                (IReadOnlyList<Link> without, IReadOnlyList<Link> added) = Listed();
                Import([.. without.Where(link => PathNames.Same(link.Root, made.Root) || added.Contains(link))]);
            }
        }
        finally
        {
            changing.Release();
        }
        if (decision.Link is not null && !isContainer)
        {
            // A folder that has no build is a container from its first link on.
            DecideContainer();
        }
        return decision;
    }

    /// <summary>Takes a link away with its imports, watcher, slice and cache file, and leaves its folder as it is. The reason where the
    /// list could not be written, and the link stays then; null once it is gone.</summary>
    internal Task<string?> UnlinkAsync(KeptLink kept, CancellationToken cancellationToken = default) => UnlinkAsync(kept, null, cancellationToken);

    /// <param name="kept">Its entry in the list.</param>
    /// <param name="instance">Which link it has to be still (<see cref="BuildStatus.Instance"/>); null for whichever has the entry.</param>
    /// <param name="cancellationToken">Ends it before the list is changed.</param>
    private async Task<string?> UnlinkAsync(KeptLink kept, long? instance, CancellationToken cancellationToken)
    {
        if (registry is null)
        {
            return null;
        }
        await changing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            Link? gone;
            lock (gate)
            {
                // Before the list is changed: an import that reads it then may be the one that lets the link go.
                gone = links.Find(link => kept.Build is { } build && PathNames.Same(link.Root, build.Root));
                if (instance is { } asked && gone?.Instance != asked)
                {
                    return BuildStatus.NotLinked;
                }
            }
            using (CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken))
            {
                CancellationToken stop = either.Token;
                if (await Task.Run(() => registry.Remove(kept, stop), stop).ConfigureAwait(false) is { } problem)
                {
                    return problem;
                }
            }
            if (gone is null)
            {
                if (kept.Build is null && WorkspaceTrust.Trusts(root))
                {
                    // It was never one of the links, only said to be in the list.
                    Import(Listed().Added);
                }
                return null;
            }
            Removed?.Invoke();
            // Not while the list is taken in as it was read before: whoever took it would find this link in it, and none of its own, and have it anew.
            lock (reading)
            {
                lock (gate)
                {
                    if (links.Contains(gone))
                    {
                        LetGo(gone);
                    }
                }
            }
            Settle();
            await gone.Gone!.ConfigureAwait(false);
            Forget([gone.Key, .. gone.Former]);
        }
        finally
        {
            changing.Release();
        }
        OwnMayReturn();
        return null;
    }

    /// <summary>For tests: run once a link is out of the list, and before its session is let go of.</summary>
    internal Action? Removed { get; set; }

    /// <summary>For tests: run once the list was read, and before what it says is taken.</summary>
    internal Action? ListRead { get; set; }

    /// <summary>For tests: the list, as this window reads and changes it.</summary>
    internal LinkedBuildRegistry? Registry => registry;

    /// <summary>After links went: a container that has none left is a folder like any other, and whoever has it is told.</summary>
    private void OwnMayReturn()
    {
        if (isContainer && !IsClosed && !DecideContainer() && WorkspaceTrust.Trusts(root) && !IsClosed)
        {
            OwnAgain?.Invoke();
        }
    }

    /// <summary>Imports one link again, and no other owner. Done once that ended, however it did: its slice says how.</summary>
    internal async Task ReloadAsync(KeptLink kept, CancellationToken cancellationToken = default)
    {
        Link? link;
        lock (gate)
        {
            link = closed ? null : links.Find(one => kept.Build is { } build && PathNames.Same(one.Root, build.Root));
        }
        if (link is null)
        {
            return;
        }
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        CancellationToken stop = either.Token;
        await Task.Run(() => ImportedAsync(link, again: true, stop), CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Cancels every import, running or waiting for its turn: none of those begins as the one before it ends.</summary>
    public async Task CancelAsync(string reason)
    {
        using IDisposable held = turns.Hold();
        await Own.CancelAsync(reason).ConfigureAwait(false);
        foreach (WorkspaceImportSession session in Sessions())
        {
            await session.CancelAsync(reason).ConfigureAwait(false);
        }
    }

    /// <summary>Cancels the imports of one owner, running or waiting; null is the opened folder's own build. Those of the others go on, and the owner keeps its model, what is
    /// known of that, and its watcher. Nothing where nothing of it is imported, or it is not linked now.</summary>
    public async Task CancelAsync(JvmOwnerKey? owner, string reason)
    {
        Link? link = owner is null || PathNames.Same(owner.Root, View.Opened) ? null : LinkAt(owner);
        if (link is null && owner is not null && !PathNames.Same(owner.Root, View.Opened))
        {
            return;
        }
        WorkspaceImportSession? session;
        CancellationTokenSource? stopping = null;
        lock (gate)
        {
            session = link is null ? Own : link.Session;
            (link?.Course ?? ownCourse).IsCancelledAlone = true;
            if (link is not null)
            {
                (stopping, link.Stopping) = (link.Stopping, new());
            }
        }
        if (session is not null)
        {
            // First, as it has the reason with it.
            await session.CancelAsync(reason).ConfigureAwait(false);
        }
        if (stopping is not null)
        {
            // What was asked for and has not begun yet does not either.
            await stopping.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Cancels every import as the folder is let go of, and begins none of a link from here on. What is held is given up by <see cref="DisposeAsync"/>.</summary>
    public async Task LeaveAsync()
    {
        lock (gate)
        {
            if (left)
            {
                return;
            }
            left = true;
        }
        // Never given back: nobody has a turn any more.
        _ = turns.Hold();
        await CancelAsync(WorkspaceImportSession.Closed).ConfigureAwait(false);
        await lifetime.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>Ends it all: done once nothing is imported, watched, written or said any more, and no host is held. Where builds are linked no evaluation
    /// goes on either: one that has not stopped in time (<see cref="ClosesWithin"/>) is ended with its host and what that started, unless
    /// the host works for another window. Asked again, it is the same end. The caller's thread is not kept.</summary>
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource ending;
        bool linked;
        lock (gate)
        {
            linked = HadLinks;
            if (disposal is not null)
            {
                return new(disposal);
            }
            closed = true;
            ending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            disposal = ending.Task;
        }
        // With the gate given back, as sessions tell of their end.
        _ = linked ? Task.Run(EndAsync) : EndAsync();
        return new(ending.Task);

        async Task EndAsync()
        {
            try
            {
                await CloseAsync().ConfigureAwait(false);
                ending.SetResult();
            }
            catch (Exception failed)
            {
                ending.SetException(failed);
            }
        }
    }

    private async Task CloseAsync()
    {
        WorkspaceTrust.Changed -= OnTrustChanged;
        await LeaveAsync().ConfigureAwait(false);
        TimeSpan limit = ClosesWithin ?? (patience < ProjectHosts.Options.StopLimit ? patience : ProjectHosts.Options.StopLimit);
        WorkspaceImportSession[] sessions = [Own, .. Sessions()];
        foreach (WorkspaceImportSession session in sessions)
        {
            session.Dispose();
        }
        foreach (WorkspaceImportSession session in sessions)
        {
            await session.WhenWrittenAsync().ConfigureAwait(false);
        }
        // A change of the links under way was cancelled with the rest, and begins nothing; what it lets go of is waited for below.
        if (await changing.WaitAsync(limit).ConfigureAwait(false))
        {
            changing.Release();
        }
        bool linked;
        lock (gate)
        {
            linked = HadLinks;
        }
        if (linked && !await EndsAsync(turns.WhenQuiet, limit).ConfigureAwait(false))
        {
            outlasted = true;
            Say($"A build in {root} did not stop as the folder was closed.");
        }
        drained.SetResult();
        ProjectHosts.HostLease?[] leases;
        Task others, heard;
        lock (gate)
        {
            others = leaving;
        }
        while (true)
        {
            await others.ConfigureAwait(false);
            lock (gate)
            {
                // What leaves may have had more to let go of.
                if (ReferenceEquals(others, leaving))
                {
                    leases = [ownLease, .. links.Select(link => link.Lease)];
                    heard = telling;
                    break;
                }
                others = leaving;
            }
        }
        foreach (ProjectHosts.HostLease? lease in leases)
        {
            if (lease is not null)
            {
                await lease.GiveUpAsync(outlasted).ConfigureAwait(false);
            }
        }
        lock (lines)
        {
            heard = Task.WhenAll(heard, saying);
        }
        // Whoever hears of links may wait for the very one that closes them.
        await EndsAsync(heard, limit).ConfigureAwait(false);
        lock (lines)
        {
            isSilent = true;
        }
    }

    private static async Task<bool> EndsAsync(Task work, TimeSpan limit)
    {
        try
        {
            await work.WaitAsync(limit).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Has a line said, by nobody who waits for it.</summary>
    private void Say(string line)
    {
        lock (lines)
        {
            if (isSilent || lines.Count == MostLines)
            {
                return;
            }
            lines.Enqueue(line);
            if (!isSaying)
            {
                isSaying = true;
                saying = Task.Run(SayAll);
            }
        }
    }

    private void SayAll()
    {
        while (true)
        {
            string line;
            lock (lines)
            {
                if (isSilent || lines.Count == 0)
                {
                    isSaying = false;
                    return;
                }
                line = lines.Dequeue();
            }
            try
            {
                Said?.Invoke(line);
            }
            catch (Exception)
            {
                // The log itself failed, so there is nowhere to say it; the next line has its chance.
            }
        }
    }

    private WorkspaceImportSession[] Sessions()
    {
        lock (gate)
        {
            return [.. links.Select(link => link.Session).OfType<WorkspaceImportSession>()];
        }
    }

    /// <summary>Ends a session that is no longer any owner's, and waits until it writes nothing.</summary>
    private Task LetGo(WorkspaceImportSession session, string reason)
    {
        // On another thread: the end of a session waits until what it is telling is told, which may wait for whoever asks this.
        Task letting = Task.Run(LetGoAsync);
        lock (gate)
        {
            leaving = Task.WhenAll(leaving, letting);
        }
        return letting;

        async Task LetGoAsync()
        {
            await session.CancelAsync(reason).ConfigureAwait(false);
            session.Dispose();
            await session.WhenWrittenAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Takes a link out, with the gate held, and in the same step has a close wait for the end of its session and its hold on the host.</summary>
    private void LetGo(Link gone)
    {
        links.Remove(gone);
        WorkspaceImportSession? session = gone.Session;
        gone.Session = null;
        view = view.Without(gone.Place).Linking([.. links.Select(link => link.Key)]);
        Task quiet = session is null ? Task.CompletedTask : LetGo(session, "the build was unlinked");
        gone.Gone = Task.Run(async () =>
        {
            await quiet.ConfigureAwait(false);
            await LetHostGo(gone).ConfigureAwait(false);
        });
        leaving = Task.WhenAll(leaving, gone.Gone);
    }

    /// <summary>Gives up the hold on the host of a link that is no more. Where an evaluation of it still goes on the host is kept until that has
    /// stopped or the folder closes and waits for it no more, unwaited: ended before, it could not say when its build tool has.</summary>
    private Task LetHostGo(Link gone)
    {
        Task stopped = gone.Turn?.WhenStopped ?? Task.CompletedTask;
        if (stopped.IsCompleted)
        {
            return gone.Lease.DisposeAsync().AsTask();
        }
        Task letting = LetGoAsync();
        lock (gate)
        {
            leaving = Task.WhenAll(leaving, letting);
        }
        return Task.CompletedTask;

        async Task LetGoAsync()
        {
            await Task.WhenAny(stopped, drained.Task).ConfigureAwait(false);
            await gone.Lease.GiveUpAsync(outlasted).ConfigureAwait(false);
        }
    }

    private void LeaseOwn()
    {
        lock (gate)
        {
            if (!closed)
            {
                ownLease ??= ProjectHosts.Lease(root);
            }
        }
    }

    private async Task<WorkspaceSnapshot?> OpenOwnAsync(CancellationToken cancellationToken)
    {
        LeaseOwn();
        WorkspaceSnapshot? opened = await Own.OpenAsync(root, cancellationToken).ConfigureAwait(false);
        Restored(null, Own);
        return opened;
    }

    /// <summary>What the opened folder's build is, by its files. One that is not there cannot be read: it is none that has no build.</summary>
    private FolderBuild Found() => Directory.Exists(root) ? FolderBuild.Of(root) : FolderBuild.Unreadable;

    /// <summary>Refuses to have the opened folder evaluated where builds are linked in it and it cannot be read. The build tool would say it has no build, and it
    /// is not known whether it has: its last model stays, older than its files. With no link the build tool is asked, as it was before there were links.</summary>
    private void Readable()
    {
        if (Links.Count > 0 && WorkspaceTrust.Trusts(root) && Found() is { IsUnreadable: true, Problem: { } problem })
        {
            throw new ProjectHostFailed($"The folder {LinkAdmission.Shown(Path.GetFileName(Path.TrimEndingDirectorySeparator(root)))} {problem}, so its build is not known.");
        }
    }

    /// <summary>Looks at whether the folder is a container, as each open, import and first link does: it has none of the files the project host takes, and a link.
    /// One that cannot be read is none.</summary>
    private bool DecideContainer()
    {
        bool has;
        lock (gate)
        {
            has = links.Count > 0;
        }
        bool container = has && WorkspaceTrust.Trusts(root) && Found() is { System: null, Problem: null };
        bool changed;
        lock (gate)
        {
            changed = container != isContainer;
            isContainer = container;
            if (container)
            {
                view = view.Without(LinkedWorkspace.OwnPlace);
                ownCourse = new();
            }
        }
        if (changed && container)
        {
            bool had = Own.Forget("the folder has no build of its own any more");
            Settle();
            if (had)
            {
                OwnGone?.Invoke();
            }
        }
        return container;
    }

    /// <summary>The folders in the list of links as it is kept, whether or not they are read here yet. It reads a file, so not on a window's thread.</summary>
    public IReadOnlyList<string> KeptFolders() => registry is { Exists: true } ? [.. registry.Read().Links.Select(link => link.Build?.Root).OfType<string>()] : [];

    /// <summary>Reads the list of links and has those there are be the ones it has, in its order: one that another window took out goes with its session,
    /// watcher and slice, and one that names another build now is a new link. A list that does not read has none, which the workspace says,
    /// and takes nothing from the opened folder's own build. Answers with the links that have no session, and those new among them.</summary>
    private (IReadOnlyList<Link> Without, IReadOnlyList<Link> Added) Listed()
    {
        List<string> said = [];
        List<Link> without, added = [], went;
        lock (reading)
        {
            KeptLinks kept = registry!.Read();
            ListRead?.Invoke();
            HashSet<string> now = [.. kept.Links.Where(one => one.Build is null).Select(one => $"The linked build {one.Name} {one.Problem}.")];
            if (kept.Problem is { } problem)
            {
                now.Add(problem);
            }
            KeptLink[] read = [.. kept.Links.Where(one => one.Build is not null).DistinctBy(one => one.Build!.Root, PathNames.Comparer)];
            lock (gate)
            {
                if (closed)
                {
                    return ([], []);
                }
                said.AddRange(now.Where(one => !wrong.Contains(one)));
                wrong = now;
                KeptLink[] broken = [.. kept.Links.Where(one => one.Build is null)];
                isRestless |= !broken.Select(one => (one.Name, one.Problem)).SequenceEqual(unread.Select(one => (one.Name, one.Problem)));
                unread = broken;
                went = [.. links.Where(link => !read.Any(one => one.Build == link.Kept.Build))];
                foreach (Link gone in went)
                {
                    LetGo(gone);
                    said.Add($"{gone.Root} is not linked any more.");
                }
                List<Link> order = [];
                foreach (KeptLink one in read)
                {
                    Link? link = links.Find(there => there.Kept.Build == one.Build);
                    if (link is null)
                    {
                        added.Add(link = new(one, ++lastPlace, ProjectHosts.Lease(one.Build!.Root, linkedIn: root)) { Instance = ++lastInstance });
                        link.First = link.Stopping.Token;
                    }
                    link.Kept = one;
                    order.Add(link);
                }
                if (order.Zip(order.Skip(1)).Any(two => two.First.Place > two.Second.Place))
                {
                    Dictionary<int, int> places = [];
                    foreach (Link link in order)
                    {
                        places[link.Place] = ++lastPlace;
                        link.Place = lastPlace;
                    }
                    view = view.Moved(places);
                }
                links.Clear();
                links.AddRange(order);
                view = view.WithList(kept.Problem).Linking([.. links.Select(link => link.Key)]);
                without = [.. links.Where(link => link.Session is null)];
            }
        }
        // Held to a kept refusal here too, before the import of any of them begins: whoever put the refusals in force may have read the list before this one was in it, or while it did not read.
        string[] refused = [.. added.Select(link => link.Root).Where(folder => Refuses?.Invoke(folder) == true && !WorkspaceTrust.Refuses(folder))];
        if (refused.Length > 0)
        {
            WorkspaceTrust.DeclineAlone(refused);
        }
        said.ForEach(Say);
        Settle();
        return (without, added);
    }

    /// <summary>Reads the list again on behalf of a link's import, as another window may have changed it.</summary>
    private void Relisted()
    {
        if (IsClosed || registry is null || !WorkspaceTrust.Trusts(root))
        {
            return;
        }
        Import(Listed().Added);
        OwnMayReturn();
    }

    /// <summary>Begins the imports of links in their order, off the caller's thread.</summary>
    private void Import(IReadOnlyList<Link> opening, bool again = false)
    {
        if (opening.Count > 0)
        {
            Dispatching?.Invoke();
            CancellationToken[] cancels = new CancellationToken[opening.Count];
            bool isReturning = false;
            lock (gate)
            {
                for (int at = 0; at < cancels.Length; at++)
                {
                    // A cancel from here on is one of these too, though none has begun, and so is one since a new link could be seen.
                    Link link = opening[at];
                    (cancels[at], link.First) = (link.First ?? link.Stopping.Token, null);
                    link.Importing++;
                    isReturning |= IsSaidUntrusted(link);
                }
            }
            if (isReturning) Progressed();
            _ = Task.Run(() =>
            {
                for (int at = 0; at < opening.Count; at++)
                {
                    // To where it waits for its turn, so that they wait in this order.
                    _ = ImportedAsync(opening[at], again, lifetime.Token, cancels[at]);
                }
            });
        }
    }

    /// <summary>Whether the last thing said of a link's model is that it is not trusted, with the gate held.</summary>
    private bool IsSaidUntrusted(Link link) => view.At(link.Place) is { Health.State: SliceState.Untrusted };

    /// <summary>Opens a link that has no session, or imports again one that has. Never fails: what ended it is in its slice and the log.</summary>
    /// <param name="link">The link.</param>
    /// <param name="again">Whether one that has a session is imported again.</param>
    /// <param name="asked">Stops it.</param>
    /// <param name="cancel">What cancels it, where it was counted as importing already (<see cref="Import"/>); null where neither was done yet.</param>
    /// <param name="isForWritten">Whether its build files were written, and nothing else asks.</param>
    private async Task ImportedAsync(Link link, bool again, CancellationToken asked, CancellationToken? cancel = null, bool isForWritten = false)
    {
        CancellationToken cancelled;
        lock (gate)
        {
            if (cancel is null) link.Importing++;
            cancelled = cancel ?? link.Stopping.Token;
        }
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(asked, cancelled);
        CancellationToken stop = either.Token;
        try
        {
            stop.ThrowIfCancellationRequested();
            Relisted();
            WorkspaceImportSession? session;
            lock (gate)
            {
                if (!links.Contains(link))
                {
                    return;
                }
                session = link.Session;
            }
            if (session is not null)
            {
                if (again)
                {
                    await (isForWritten ? session.RefreshWrittenAsync(link.Root, stop) : session.RefreshAsync(link.Root, stop)).ConfigureAwait(false);
                }
                return;
            }
            // From before it is judged: trust taken back from here on is the end of the session that comes of it.
            WorkspaceTrust.TrustWatch? trust = WorkspaceTrust.Watch(root, link.Root);
            try
            {
                RestoredLink judged = Judged(link);
                LinkRefusal? refusal = judged.Refusal;
                lock (gate)
                {
                    if (closed || left || !links.Contains(link) || link.Session is not null)
                    {
                        return;
                    }
                    if (refusal is null && trust.IsLost)
                    {
                        // Whoever took it back may have been heard of already, and has found no session to end.
                        refusal = new(LinkRefusalKind.Untrusted, NotTrusted);
                    }
                    if (refusal is null)
                    {
                        Take(link, judged.Link!);
                        session = link.Session = Session(link, trust);
                        trust = null;
                        link.IsUntrusted = false;
                    }
                }
                if (refusal is not null)
                {
                    Say(refusal.Reason);
                    Refused(link, null, refusal);
                    return;
                }
            }
            finally
            {
                trust?.Dispose();
            }
            await session!.OpenAsync(link.Root, stop).ConfigureAwait(false);
            Restored(link, session);
        }
        catch (Exception ended) when (ended is OperationCanceledException or ObjectDisposedException or LinkRefused or ProjectHostFailed or UntrustedFolderException)
        {
            // Told of as its import ended, or of a link that is no more. One that was cancelled before it began has nobody to tell of it.
            WorkspaceImportSession? session;
            bool isUntold;
            lock (gate)
            {
                session = link.Session;
                isUntold = cancelled.IsCancellationRequested && view.At(link.Place) is null;
            }
            if (isUntold) Publish(link, session, "The import was cancelled.", 0);
        }
        catch (Exception failed)
        {
            Say(Bounded($"The linked build {link.Kept.Name} was not imported: {Secrets.WithoutTokens(failed.Message)}"));
        }
        finally
        {
            bool isSaid;
            lock (gate)
            {
                link.Importing--;
                link.Word.Heard();
                isSaid = link.Importing > 0 || !IsSaidUntrusted(link);
            }
            // It was said to be importing meanwhile (StatusOf).
            if (!isSaid) Progressed();
        }
    }

    /// <summary>The builds there are to choose from, each with its model as it is now: the opened folder's own, then the linked ones as they were linked. One without a
    /// model is left out.</summary>
    public IReadOnlyList<SelectedBuild> Builds
    {
        get
        {
            LinkedWorkspace now = View;
            IEnumerable<SelectedBuild> linkedOnes = now.Slices.Where(slice => slice is { Place: not LinkedWorkspace.OwnPlace, Snapshot: not null }).Select(slice => Of(now, slice));
            return Snapshot is { } own ? [OwnBuild(now, own), .. linkedOnes] : [.. linkedOnes];
        }
    }

    /// <summary>The imports accepted so far, of the opened folder's own build and of each linked one: others once one of them is read again, though its model is the same.</summary>
    public ImportsTaken Taken
    {
        get
        {
            lock (gate)
            {
                return new([Own, .. links.Select(link => link.Session).OfType<WorkspaceImportSession>()]);
            }
        }
    }

    /// <summary>For tests: done once every model accepted by now is in its cache file, or was not put there. A folder closed before that has them read again, as nothing is written for one that is closed.</summary>
    internal Task WhenWrittenAsync() => Task.WhenAll([Own.WhenWrittenAsync(), .. Sessions().Select(session => session.WhenWrittenAsync())]);

    /// <summary>The same of the linked builds alone.</summary>
    public ImportsTaken LinksTaken
    {
        get
        {
            lock (gate)
            {
                return new([.. links.Select(link => link.Session).OfType<WorkspaceImportSession>()]);
            }
        }
    }

    /// <summary>Whether a linked build's session has a model that is not shown yet: <see cref="LinksChanged"/> tells of it once it is.</summary>
    public bool IsMerging
    {
        get
        {
            lock (gate)
            {
                return links.Any(link => link.Session?.State.Current is { } has && view.At(link.Place)?.Own.Snapshot is { } shown && !ReferenceEquals(has, shown));
            }
        }
    }

    /// <summary>The same of one linked build alone; null where it is not linked now, or was never read.</summary>
    public ImportsTaken? TakenOf(JvmOwnerKey owner)
    {
        lock (gate)
        {
            return LinkAt(owner)?.Session is { } session ? new([session]) : null;
        }
    }

    /// <summary>Whether a build file of one of the builds is another than when its model was last imported, whether that import made the model or found it again. It reads the disk.</summary>
    public bool HaveInputsChanged(WorkspaceSnapshot model)
    {
        WorkspaceImportSession[] sessions;
        lock (gate)
        {
            sessions = [Own, .. links.Select(link => link.Session).OfType<WorkspaceImportSession>()];
        }
        return BuildInputWatcher.HaveChanged(model, sessions.Select(session => session.InputsOf(model)).FirstOrDefault(read => read is not null));
    }

    /// <summary>The build a selection is of as things stand, waiting for nothing, or why there is none; neither where the opened folder is yet to be imported and nothing is linked.</summary>
    public (SelectedBuild? Build, string? WhyNot) Selected(WorkSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        LinkedWorkspace now = View;
        OwnerChoice choice = selection.In(now);
        return IsOwn(now, selection, choice) ? Snapshot is { } own ? (OwnBuild(now, own) with { Name = choice.Name }, null) : (null, choice.WhyNot)
            : choice.Slice is { } slice ? (Of(now, slice) with { Name = choice.Name }, null) : (null, choice.WhyNot);
    }

    /// <summary>What <paramref name="name"/> is to be given as, where a selection by it may be of several builds: <c>core (server)</c> for each that has it. None where it is not in doubt.</summary>
    public IReadOnlyList<string> Labels(WorkSelection selection, string name)
    {
        ArgumentNullException.ThrowIfNull(selection);
        LinkedWorkspace now = View;
        return [.. selection.In(now).Candidates.Select(slice => $"{name} ({SelectionOwners.Called(now, slice.Root)})")];
    }

    /// <summary>The links that a text names by their labels, alone or before a colon (<c>core (server):test</c>), whether or not they have a model; none where it names the opened folder's own
    /// build too, or only that.</summary>
    public IReadOnlyList<JvmOwnerKey> Named(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        LinkedWorkspace now = View;
        IReadOnlyList<string> roots = SelectionOwners.Named(now, text);
        return roots.Any(root => PathNames.Same(root, now.Opened)) ? [] : [.. roots.Select(root => now.Links.FirstOrDefault(link => PathNames.Same(link.Root, root)) ?? now.Slices.FirstOrDefault(slice => PathNames.Same(slice.Root, root))?.Key).OfType<JvmOwnerKey>()];
    }

    /// <summary>Whether a path lies in the folder of a linked build, whatever is known of that.</summary>
    public bool IsInLink(string path)
    {
        LinkedWorkspace now = View;
        return now.Links.Select(link => link.Root).Concat(now.Slices.Where(slice => slice.Place != LinkedWorkspace.OwnPlace).Select(slice => slice.Root)).Any(root => PathNames.Within(path, root));
    }

    /// <summary>What there is to say of each build in the opened folder, one that has no model too: its own first, then the linked ones as they were linked.</summary>
    public IReadOnlyList<BuildStanding> Standings
    {
        get
        {
            LinkedWorkspace now = View;
            return [.. now.Slices.Select(slice => new BuildStanding(SelectionOwners.Called(now, slice.Root), slice.Root, slice.Snapshot?.BuildSystem ?? slice.Key?.System, slice.Health.State.ToString().ToLowerInvariant(), slice.Health.Reason)),
                .. now.Links.Where(link => !now.Slices.Any(slice => PathNames.Same(slice.Root, link.Root))).Select(link => new BuildStanding(SelectionOwners.Called(now, link.Root), link.Root, link.System, "importing", null))];
        }
    }

    /// <summary>What a page of the builds says of each: the opened folder's own first, unless the folder has none, then the links as they were linked, then the entries of the list that
    /// do not read. Unlike <see cref="Standings"/> it tells an import under way from a model without one.</summary>
    public IReadOnlyList<BuildStatus> Statuses
    {
        get
        {
            bool trusted = WorkspaceTrust.Trusts(root);
            lock (gate)
            {
                List<BuildStatus> all = [];
                if (!isContainer)
                {
                    all.Add(StatusOf(null, view.At(LinkedWorkspace.OwnPlace), ownCourse, trusted));
                }
                all.AddRange(links.Select(link => StatusOf(link, view.At(link.Place), link.Course, trusted)));
                all.AddRange(unread.Select(one => new BuildStatus(one.Name, root, null, BuildCondition.Unread, Bounded($"The linked build {one.Name} {one.Problem}.")) { Kept = one }));
                return all;
            }
        }
    }

    /// <summary>Why the list of linked builds does not read; null where it does, or there is none.</summary>
    public string? ListProblem => View.ListProblem;

    private BuildStatus StatusOf(Link? link, WorkspaceSlice? slice, Course course, bool trusted)
    {
        SliceHealth? health = slice?.Health;
        BuildCondition condition;
        // Trusted again and imported, it has nothing newer said of its model until that ends.
        bool isReturning = trusted && health is { State: SliceState.Untrusted } && (course.Since is not null || link is { Importing: > 0 }) && Trusts(link);
        if (isReturning) health = null;
        if (!trusted || health is { State: SliceState.Untrusted })
        {
            (condition, health) = (BuildCondition.Untrusted, new(SliceState.Untrusted, NotTrusted));
        }
        else if (health is { State: SliceState.Conflict })
        {
            condition = BuildCondition.Conflict;
        }
        else
        {
            // A cancelled import says nothing of the model.
            health = course.Written ?? course.Before ?? health ?? (course.HasFailed ? new(SliceState.Failed, course.Problem) : null);
            condition = course.IsUnavailable ? BuildCondition.Unavailable : health?.State switch
            {
                null => BuildCondition.NotImported,
                SliceState.Current => BuildCondition.Current,
                SliceState.Stale => BuildCondition.Stale,
                SliceState.Retained => BuildCondition.Retained,
                _ => course.HasFailed ? BuildCondition.Failed : BuildCondition.NotImported,
            };
            if (link is null && condition is BuildCondition.Current or BuildCondition.Retained && course.Since is null && Own.State.IsStale && !Own.IsImporting)
            {
                // Without links a cancelled import leaves the model older for all that works from it, and the row says what they do.
                (condition, health) = (BuildCondition.Stale, new(SliceState.Stale, "Its import was cancelled."));
            }
        }
        bool has = condition != BuildCondition.Untrusted && slice?.Snapshot is not null;
        return new(SelectionOwners.Called(view, link?.Root ?? view.Opened), link?.Root ?? view.Opened, slice?.Snapshot?.BuildSystem ?? slice?.Key?.System ?? link?.Key.System, condition, health?.Reason)
        {
            Owner = link?.Key ?? slice?.Key,
            IsOwn = link is null,
            IsImporting = condition != BuildCondition.Untrusted && (course.Since is not null || isReturning || link is not null && slice is null),
            ImportingSince = course.Since,
            HasModel = has,
            ImportedAt = has ? course.ImportedAt : null,
            HasFailed = course.HasFailed,
            MissingJdk = condition is BuildCondition.Untrusted or BuildCondition.Conflict or BuildCondition.Unavailable ? null : course.MissingJdk,
            Kept = link?.Kept,
            Instance = link?.Instance ?? 0,
        };
    }

    /// <summary>Done once no build that has no model yet is being read.</summary>
    public async Task SettleAsync(CancellationToken cancellationToken) => await SettledAsync(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);

    /// <summary>Imports one linked build again, and no other; nothing where it is not linked now.</summary>
    public async Task ReloadAsync(JvmOwnerKey owner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (Links.FirstOrDefault(link => link.Build is { } build && PathNames.Same(build.Root, owner.Root)) is { } kept) await ReloadAsync(kept, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The build a file or folder is of as things stand: of the one whose folder it is, or that has the file (<see cref="WorkSelection.OfFile"/>). Neither for one in no
    /// build, and where nothing is linked the opened folder's own, whatever the file.</summary>
    public (SelectedBuild? Build, string? WhyNot) BuildOfFile(string path)
    {
        LinkedWorkspace now = View;
        if (!SelectionOwners.IsLinked(now)) return (Snapshot is { } own ? OwnBuild(now, own) : null, null);
        if (Builds.FirstOrDefault(build => PathNames.Same(build.Snapshot.Root, path)) is { } whole) return (whole, null);
        return SelectionOwners.OfFile(now, path).Answer == OwnerAnswer.None ? (null, null) : Selected(WorkSelection.OfFile(path));
    }

    /// <summary>The build a selection is of, once that build's import has ended; no other link's is waited for. One that has no model is imported for it, but not one in conflict or
    /// not trusted. What names no linked build is looked for once the opened folder's own is read, as it was before there were links.</summary>
    /// <param name="selection">What is worked on.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <param name="waited">Asked after each wait for an import, before another is begun: what it throws ends this, as a Stop does that ended the import waited for.</param>
    /// <exception cref="SelectionRefusedException">There is none, or it cannot be told, and why.</exception>
    public async Task<SelectedBuild> SelectedAsync(WorkSelection selection, CancellationToken cancellationToken = default, Func<Task>? waited = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        Link? read = null;
        if (LinkAt(selection.Owner) is null)
        {
            await OwnReadAsync(cancellationToken).ConfigureAwait(false);
            if (waited is not null) await waited().ConfigureAwait(false);
        }
        while (true)
        {
            LinkedWorkspace now = View;
            OwnerChoice choice = selection.In(now);
            if (IsOwn(now, selection, choice))
            {
                WorkspaceSnapshot? own = Snapshot ?? await ImportAsync(cancellationToken).ConfigureAwait(false);
                return own is not null ? OwnBuild(View, own) with { Name = choice.Name } : IsContainer ? throw new SelectionRefusedException("The folder has no build of its own, only builds linked in it.")
                    : throw new OperationCanceledException(cancellationToken);
            }
            if (LinkAt(selection.Owner ?? choice.Slice?.Key) is { } link && !ReferenceEquals(link, read))
            {
                await ReadAsync(link, cancellationToken).ConfigureAwait(false);
                if (waited is not null) await waited().ConfigureAwait(false);
                read = link;
                continue;
            }
            return choice.Slice is { } slice ? Of(now, slice) with { Name = choice.Name } : throw new SelectionRefusedException(choice.WhyNot ?? "There is no such build here.");
        }
    }

    /// <summary>Whether the opened folder's own build is meant, whether or not it has a model.</summary>
    private static bool IsOwn(LinkedWorkspace now, WorkSelection selection, OwnerChoice choice) => choice.Slice is { } slice ? slice.Place == LinkedWorkspace.OwnPlace
        : choice.Answer == OwnerAnswer.NoModel && (selection.Owner is null ? choice.WhyNot is null || ReferenceEquals(selection, WorkSelection.Opened) : PathNames.Same(selection.Owner.Root, now.Opened));

    private SelectedBuild OwnBuild(LinkedWorkspace now, WorkspaceSnapshot own) => new(this, null, own, SelectionOwners.IsLinked(now) ? now.At(LinkedWorkspace.OwnPlace)?.Key ?? KeyOf(own) : null);

    private SelectedBuild Of(LinkedWorkspace now, WorkspaceSlice slice) => new(this, slice, slice.Snapshot!, SelectionOwners.Stated(now, slice));

    private Link? LinkAt(JvmOwnerKey? owner)
    {
        lock (gate)
        {
            return owner is null ? null : links.Find(link => PathNames.Same(link.Root, owner.Root));
        }
    }

    /// <summary>Done once no import of the opened folder's own build runs, and, where builds are linked, what the last came to is in the view.</summary>
    private async Task OwnReadAsync(CancellationToken cancel)
    {
        while (true)
        {
            await Own.WhenIdleAsync(cancel).ConfigureAwait(false);
            Task next;
            lock (gate)
            {
                if (closed || links.Count == 0 || ownWord.Last >= Own.LastBegun)
                {
                    return;
                }
                next = ownWord.Next;
            }
            await next.WaitAsync(cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Done once no import of a link runs and what the last came to is in the view. One that has no model, and of which none was under way, is imported, once.</summary>
    private async Task ReadAsync(Link link, CancellationToken cancel)
    {
        Task? asked = null;
        bool isAsked = false;
        while (true)
        {
            Task next;
            lock (gate)
            {
                if (closed || !links.Contains(link))
                {
                    return;
                }
                next = link.Word.Next;
                if (link.Importing == 0 && asked is null or { IsCompleted: true } && (link.Session is not { } session || !session.IsImporting && link.Word.Last >= session.LastBegun))
                {
                    WorkspaceSlice? slice = view.At(link.Place);
                    if (isAsked || slice is not (null or { Snapshot: null, Health.State: SliceState.Failed }))
                    {
                        return;
                    }
                    // One that no import was begun of yet may be about to be: it is opened then, by whoever comes first.
                    asked = Task.Run(() => ImportedAsync(link, again: slice is not null, lifetime.Token), CancellationToken.None);
                }
                isAsked = true;
            }
            await (asked is null ? next : Task.WhenAny(next, asked)).WaitAsync(cancel).ConfigureAwait(false);
        }
    }

    private WorkspaceImportSession Session(Link link, WorkspaceTrust.TrustWatch trust)
    {
        // The session's own, as its generations are: a late end of the one before it ends nothing of this one.
        ImportTurns.Party turn = new(turns, first: false);
        link.Turn = turn;
        WorkspaceImportSession? made = null;
        made = new(new TurnedImporter(importers(), turn, new(patience, generation => GivenUp(link, made!, generation), lifetime.Token), () => Admitted(link, made!), answer => Answered(link, made!, answer)), CacheOf(link.Key), debounce) { KeepsFreshness = () => true, Now = () => Clock.GetUtcNow(), OpenedIn = root, Trust = trust, Takes = kept => IsOf(kept, link), Keeps = replace => registry!.While(link.Kept.Build!, replace, lifetime.Token) };
        made.Started += generation =>
        {
            Say($"Importing {link.Root} (generation {generation})");
            Began(link, made, turn, generation);
        };
        made.Ended += ending =>
        {
            Say(Secrets.WithoutTokens(ending.Said));
            Ended(link, made, turn, ending);
        };
        // Off the thread it is told on: the session tells nothing else meanwhile, and closing it waits.
        made.InputsChanged += () =>
        {
            Func<Task> read = () => ImportedAsync(link, again: true, lifetime.Token, isForWritten: true);
            _ = Task.Run(() => Rereading is { } rereading ? rereading(read) : read());
        };
        Made?.Invoke(made);
        return made;
    }

    /// <summary>A link as it is now: whether it may be read, and the file it starts at. Reads the disk.</summary>
    private RestoredLink Judged(Link link) => LinkAdmission.Restore(scope, Links) is { } all && all.FirstOrDefault(one => one.Kept.Build == link.Kept.Build) is { } found
        ? found : throw new OperationCanceledException("The build was unlinked.");

    /// <summary>Whether a model has the whole key a link has now.</summary>
    private bool IsOf(WorkspaceSnapshot model, Link link)
    {
        lock (gate)
        {
            return IsSame(KeyOf(model), link.Key);
        }
    }

    private static bool IsSame(JvmOwnerKey one, JvmOwnerKey other) => one.System == other.System && PathNames.Same(one.Root, other.Root) && PathNames.Same(one.EntryFile, other.EntryFile);

    /// <summary>Looks at a link again as its turn to be evaluated comes, and once more as the host stands and is about to be asked.</summary>
    private void Admitted(Link link, WorkspaceImportSession session)
    {
        Relisted();
        RestoredLink judged = Judged(link);
        if (judged.Refusal is { } refusal)
        {
            throw new LinkRefused(refusal);
        }
        lock (gate)
        {
            if (!Stands(link, session))
            {
                throw new OperationCanceledException("The build was unlinked.");
            }
            if (session.Trust is { IsLost: true })
            {
                throw new LinkRefused(new(LinkRefusalKind.Untrusted, NotTrusted));
            }
            Take(link, judged.Link!);
            session.KeepIn(CacheOf(link.Key));
        }
    }

    /// <summary>Refuses an answer that is of another build than the link's, one of a folder that is not where the link was any more, and one that
    /// came after trust was taken back.</summary>
    private void Answered(Link link, WorkspaceImportSession session, WorkspaceSnapshot answer)
    {
        JvmOwnerKey key = KeyOf(answer), wanted;
        Relisted();
        lock (gate)
        {
            // A close or an unlink comes to the session a moment after it is asked for.
            if (!Stands(link, session))
            {
                throw new OperationCanceledException("The build was unlinked, or its folder closed.");
            }
            wanted = link.Key;
        }
        if (Judged(link).Refusal is { Kind: LinkRefusalKind.Outside or LinkRefusalKind.Moved or LinkRefusalKind.Missing or LinkRefusalKind.WrapperOutside } elsewhere)
        {
            throw new LinkRefused(elsewhere);
        }
        if (!IsSame(key, wanted))
        {
            throw new LinkRefused(new(LinkRefusalKind.OtherSystem, $"{link.Kept.Name} was read as another build than the one linked: by {LinkAdmission.Shown(key.EntryFile)} ({key.System}), not by {LinkAdmission.Shown(wanted.EntryFile)} ({wanted.System})."));
        }
        if (!Trusts(link))
        {
            throw new LinkRefused(new(LinkRefusalKind.Untrusted, NotTrusted));
        }
    }

    /// <summary>Has a link be as it was judged, with the gate held.</summary>
    private static void Take(Link link, LinkedBuild build)
    {
        if (link.Key != build.Key)
        {
            link.Former.Add(link.Key);
            link.Key = build.Key;
        }
        link.Former.Remove(link.Key);
    }

    private string CacheOf(JvmOwnerKey key) =>
        Path.Combine(state!, CachePrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', key.System, key.Root, key.EntryFile))))[..32] + ".json");

    private void Forget(IEnumerable<JvmOwnerKey> keys)
    {
        foreach (JvmOwnerKey key in keys)
        {
            Delete(CacheOf(key), LinkAdmission.Shown(key.Root));
        }
    }

    private void Delete(string file, string whose)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception held) when (held is IOException or UnauthorizedAccessException)
        {
            Say($"The kept model of {whose} could not be deleted ({held.GetType().Name}).");
        }
    }

    /// <summary>The files there are of links' models, by the names given here (<see cref="CacheOf"/>) and no other.</summary>
    private IEnumerable<string> CacheFiles() => Directory.EnumerateFiles(state!, CachePrefix + "*.json").Where(file => Path.GetFileName(file) is var name
        && name.StartsWith(CachePrefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal)
        && name[CachePrefix.Length..^".json".Length] is { Length: 32 } digest && digest.All(char.IsAsciiHexDigitLower));

    /// <summary>Takes away the files of links' models that are no registered link's: of one that came to start at other files more than once
    /// while the folder was closed, the key in between is known to nobody. None goes where it cannot be told whose each is. However many there
    /// are, some are looked at at a time, and the list is read after those were found: what another window links meanwhile has its file later.</summary>
    private void Sweep()
    {
        try
        {
            foreach (string[] files in CacheFiles().Chunk(SweptAtOnce))
            {
                if (Wanted(registry!.Read()) is not { } wanted)
                {
                    return;
                }
                foreach (string file in files.Where(file => !wanted.Contains(file)))
                {
                    Delete(file, "a build that is not linked any more");
                }
            }
        }
        catch (Exception none) when (none is IOException or UnauthorizedAccessException)
        {
            // They go another time.
        }
    }

    /// <summary>The files of the models of registered links; null where that cannot be told of each.</summary>
    private HashSet<string>? Wanted(KeptLinks kept)
    {
        if (kept.Problem is not null)
        {
            return null;
        }
        HashSet<string> wanted = new(PathNames.Comparer);
        foreach (KeptLink one in kept.Links)
        {
            if (one.Build is not { } build || !WorkspaceTrust.Trusts(build.Root) || FolderBuild.Of(build.Root) is not { Problem: null } now)
            {
                return null;
            }
            wanted.Add(CacheOf(build.Key));
            if (now is { System: { } system, EntryFile: { } entry })
            {
                wanted.Add(CacheOf(new(system, build.Root, entry)));
            }
        }
        return wanted;
    }

    /// <summary>Whose a model is, as its own keys say.</summary>
    private static JvmOwnerKey KeyOf(WorkspaceSnapshot model) => model.Builds.Count > 0 ? model.Builds[0].Key.Owner
        : new(model.BuildSystem, LinkAdmission.Folder(model.Root), PathNames.Slashed(Path.GetRelativePath(model.Root, model.BuildFile)));

    /// <summary>Whether an owner is trusted, and a link's session was all the while: trust taken back and given again ends it too. The opened folder's own goes by the trust there is.</summary>
    private bool Trusts(Link? link) => WorkspaceTrust.Trusts(root) && (link is null || WorkspaceTrust.Trusts(link.Root) && link.Session?.Trust is not { IsLost: true });

    /// <summary>Whether what a session has is still an owner's to show, with the gate held.</summary>
    private bool Stands(Link? link, WorkspaceImportSession? session) => !closed && (link is null ? !isContainer : links.Contains(link) && ReferenceEquals(link.Session, session));

    private void Began(Link? link, WorkspaceImportSession session, ImportTurns.Party turn, long generation)
    {
        turn.Want(generation);
        if (link is null)
        {
            // The place kept for the open is this import's now, and goes with it, or with the time it has once it is cancelled.
            turn.End(Opening);
        }
        // Before its first import a session has a model only where it was kept. One that is shown stood as the folder was opened, and is only asked for again.
        if (generation == 1 && session.Hold() is { Snapshot: var kept } && !ReferenceEquals(View.At(link?.Place ?? LinkedWorkspace.OwnPlace)?.Own.Snapshot, kept))
        {
            Publish(link, session, "It was kept from an earlier run, and its build files or settings changed since.", generation);
        }
        lock (gate)
        {
            if (!Stands(link, session) || generation != session.LastBegun)
            {
                return;
            }
            Course course = link?.Course ?? ownCourse;
            (course.Since, course.IsCancelledAlone) = (Clock.GetUtcNow(), false);
        }
        Progressed();
    }

    /// <summary>Has it told that an import began or ended, where builds are linked.</summary>
    private void Progressed()
    {
        lock (gate)
        {
            if (links.Count == 0)
            {
                return;
            }
            isRestless = true;
        }
        Settle();
    }

    /// <summary>Notes how an import ended. False where its slice is to stay as it is: it was cancelled for its owner alone, which has one.</summary>
    private bool Noted(Link? link, WorkspaceImportSession session, ImportEnding ending)
    {
        lock (gate)
        {
            if (!Stands(link, session))
            {
                return true;
            }
            Course course = link?.Course ?? ownCourse;
            bool isLast = ending.Generation == session.LastBegun;
            if (isLast)
            {
                course.Since = null;
            }
            if (ending.Outcome == ImportOutcome.Succeeded)
            {
                // It may be heard of only after a newer one: a failure of that one stands, and a cancel said nothing of the model.
                if (ending.Generation > course.Heard)
                {
                    (course.Heard, course.HasFailed, course.IsUnavailable, course.Problem, course.MissingJdk) = (ending.Generation, false, false, null, null);
                    course.Before = (link?.Told ?? ownTold) > ending.Generation && session.State.Current is { } accepted ? HealthOf(accepted) : null;
                }
            }
            else if (isLast && ending.Outcome == ImportOutcome.Failed)
            {
                LinkRefusalKind? kind = (ending.Failure as LinkRefused)?.Refusal.Kind;
                course.Heard = ending.Generation;
                (course.HasFailed, course.IsUnavailable, course.Before) = (kind is not (LinkRefusalKind.Covered or LinkRefusalKind.Untrusted), IsGone(kind), null);
                course.Problem = Bounded(Secrets.WithoutTokens(ending.Reason ?? "The import failed."));
                course.MissingJdk = (ending.Failure as ProjectHostFailed)?.MissingJdk;
            }
            else if (isLast && ending.Outcome == ImportOutcome.Cancelled && view.At(link?.Place ?? LinkedWorkspace.OwnPlace)?.Own is { Health.State: not SliceState.Untrusted } slice)
            {
                if (session.IsDirty && session.KeepsFreshness?.Invoke() == true && course.Before is null or { State: SliceState.Current or SliceState.Retained })
                {
                    // Its build files were written, which nobody has read: the model is older than they are, whoever stopped the import.
                    (course.Before, course.Written) = (null, new(SliceState.Stale, Bounded(ToldOf(ending))));
                    return true;
                }
                course.Before ??= slice.Health;
                return !course.IsCancelledAlone;
            }
            return true;
        }
    }

    /// <summary>What a model that was just accepted is worth.</summary>
    private static SliceHealth HealthOf(WorkspaceSnapshot model) =>
        model.IsPartlyOld ? new(SliceState.Retained, "Some modules could not be read, and what is known of them is of an earlier import.") : new(SliceState.Current, null);

    private static bool IsGone(LinkRefusalKind? kind) => kind is LinkRefusalKind.Missing or LinkRefusalKind.Unreadable or LinkRefusalKind.Moved or LinkRefusalKind.Outside;

    private void Ended(Link? link, WorkspaceImportSession session, ImportTurns.Party turn, ImportEnding ending)
    {
        try
        {
            bool isSaid = Noted(link, session, ending);
            if (ending.Outcome == ImportOutcome.Succeeded)
            {
                Publish(link, session, null, ending.Generation);
            }
            // The end of an import that a newer one took the place of says nothing of the model.
            else if (isSaid && ending.Outcome != ImportOutcome.Superseded && ending.Generation == session.LastBegun)
            {
                if (link is not null && ending.Failure is LinkRefused { Refusal: var refusal })
                {
                    Refused(link, session, refusal, ending.Generation);
                }
                else
                {
                    Publish(link, session, ToldOf(ending), ending.Generation);
                }
            }
        }
        finally
        {
            // Only now: the next owner is judged by the models there are.
            turn.End(ending.Generation);
            lock (gate)
            {
                Word word = link?.Word ?? ownWord;
                if (link is null || ReferenceEquals(link.Session, session))
                {
                    word.Last = Math.Max(word.Last, ending.Generation);
                }
                word.Heard();
                (link?.Course ?? ownCourse).Written = null;
            }
            Progressed();
        }
    }

    private static string ToldOf(ImportEnding ending) => ending.Reason is { } said ? Secrets.WithoutTokens(said) : "The import failed.";

    /// <summary>Says that an evaluation goes on though it was cancelled, and that nobody waits for it any more. With no link nobody did.</summary>
    private void GivenUp(Link? link, WorkspaceImportSession session, long generation)
    {
        lock (gate)
        {
            if (closed || left || link is null && links.Count == 0)
            {
                return;
            }
        }
        string reason = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Its import was cancelled and did not end within {patience.TotalSeconds:0.###} s. Other builds are read meanwhile.");
        Say($"{link?.Root ?? root} (generation {generation}): {reason}");
        Publish(link, session, reason, generation, onlyLast: true);
    }

    /// <summary>Shows a kept model that stands, for which no import began.</summary>
    private void Restored(Link? link, WorkspaceImportSession session)
    {
        if (session.LastBegun == 0 && session.Hold() is not null)
        {
            Publish(link, session, null, 0);
        }
    }

    private void Refused(Link link, WorkspaceImportSession? session, LinkRefusal refusal, long generation = 0)
    {
        if (session is null)
        {
            // One that has a session is noted as its import ends.
            lock (gate)
            {
                if (Stands(link, session))
                {
                    (link.Course.HasFailed, link.Course.IsUnavailable) = (refusal.Kind is not (LinkRefusalKind.Covered or LinkRefusalKind.Untrusted), IsGone(refusal.Kind));
                }
            }
        }
        if (refusal.Kind != LinkRefusalKind.Covered)
        {
            Publish(link, session, refusal.Reason, generation, refused: refusal.Kind == LinkRefusalKind.Untrusted);
            if (refusal.Kind == LinkRefusalKind.Untrusted)
            {
                lock (gate)
                {
                    link.IsUntrusted = true;
                }
                // Trust given back before this was noted is told of no more.
                ComeBack();
            }
            return;
        }
        lock (gate)
        {
            if (!Stands(link, session) || !IsNext(link, generation))
            {
                return;
            }
            // A model it has stays withheld for as long as the other stands (LinkedWorkspace.With).
            link.IsCovered = true;
            if (view.At(link.Place)?.Own is null or { Health.State: SliceState.Untrusted })
            {
                view = view.With(new(link.Place, link.Key, null, new(SliceState.Conflict, Bounded(refusal.Reason))));
            }
        }
        Settle();
    }

    /// <summary>Merges what an owner has now into the workspace as it is now.</summary>
    /// <param name="link">The owner; null for the opened folder's own build.</param>
    /// <param name="session">Its session; null for a link that has none.</param>
    /// <param name="problem">Why the model is older than the build files, or there is none; null where it is not.</param>
    /// <param name="generation">The import this is said of; 0 for what was so before the session's first.</param>
    /// <param name="refused">Whether it was refused for want of trust.</param>
    /// <param name="onlyLast">Whether a newer import that began has a word of its own to say.</param>
    private void Publish(Link? link, WorkspaceImportSession? session, string? problem, long generation, bool refused = false, bool onlyLast = false)
    {
        lock (gate)
        {
            if (!Stands(link, session))
            {
                return;
            }
        }
        int place = link?.Place ?? LinkedWorkspace.OwnPlace;
        WorkspaceImportSession.ModelHold? hold = session?.Hold();
        WorkspaceSlice? given = null, before = View.At(place)?.Own;
        bool trusted = !refused && Trusts(link);
        if (!trusted)
        {
            hold = null;
            // Nothing is read of the opened folder to say whose it would be.
            given = before is not null || link is not null ? new(place, before?.Key ?? link?.Key, null, new(SliceState.Untrusted, NotTrusted), root: before?.Root) : null;
        }
        else if (hold?.Snapshot is { } model)
        {
            LinkAdmission.Holders claims = before is { Claims: { } made } && ReferenceEquals(before.Snapshot, model) ? made : new([model]);
            if (Links.Count > 0)
            {
                // The folders are found by the disk, so before the gate is taken.
                claims.Find();
            }
            given = new(place, KeyOf(model), model, problem is not null ? new(SliceState.Stale, Bounded(problem)) : HealthOf(model), claims);
        }
        else if (problem is not null && (link is not null || Found() is not { System: null, Problem: null }))
        {
            // A folder that has a build, or may have one that cannot be told: whose it would be is not guessed.
            given = new(place, link is null ? OwnKey() : link.Key, null, new(SliceState.Failed, Bounded(problem)), root: View.Opened);
        }
        if (given is null)
        {
            return;
        }
        Merging?.Invoke(place);
        HashSet<JvmOwnerKey> former = [];
        lock (gate)
        {
            // Trust that was taken back since is heard of by itself.
            if (!Stands(link, session) || trusted && !Trusts(link) || onlyLast && session?.LastBegun != generation || !IsNext(link, generation))
            {
                return;
            }
            // The links' order may have changed since.
            void Put()
            {
                view = view.With(given.MovedTo(link?.Place ?? LinkedWorkspace.OwnPlace));
                // The time goes with the model it is of, whichever import has it shown.
                if (hold is not null) (link?.Course ?? ownCourse).ImportedAt = hold.AcceptedAt;
            }
            if (hold is null)
            {
                Put();
            }
            else if (hold.Put(Put) == HoldEnd.None && problem is null && link is not null)
            {
                former = [.. link.Former];
                link.Former.Clear();
                link.IsCovered = false;
            }
        }
        Forget(former);
        Settle();
    }

    /// <summary>Whether no newer import of an owner had its word yet, with the gate held; it has had it then. An older one may be heard of later, whether it
    /// succeeded or not, and what the model is worth is for the newer one to say.</summary>
    private bool IsNext(Link? link, long generation)
    {
        if (generation < (link?.Told ?? ownTold))
        {
            return false;
        }
        if (link is null) ownTold = generation;
        else link.Told = generation;
        return true;
    }

    /// <summary>Whose the opened folder's build would be, found by its files; null where it has none, or that cannot be told.</summary>
    private JvmOwnerKey? OwnKey() => Found() is { System: { } system, EntryFile: { } entry } ? new(system, View.Opened, entry) : null;

    /// <summary>After each change of the workspace: imports the links that nobody stands in the way of any more, and has it told.</summary>
    private void Settle()
    {
        Link[] free;
        lock (gate)
        {
            if (closed)
            {
                return;
            }
            free = [.. links.Where(link => link.IsCovered && view.At(link.Place) is { Withheld: null })];
            foreach (Link link in free)
            {
                link.IsCovered = false;
            }
            if (!isTelling && ((Changed is not null || LinksChanged is not null && (links.Count > 0 || toldLinks)) && !ReferenceEquals(told, view) || isRestless && LinksChanged is not null))
            {
                isTelling = true;
                telling = Task.Run(Tell);
            }
        }
        foreach (Link link in free)
        {
            _ = Task.Run(() => ImportedAsync(link, again: true, lifetime.Token));
        }
    }

    private void Tell()
    {
        while (true)
        {
            LinkedWorkspace now;
            bool isLinked, isAnother;
            lock (gate)
            {
                isAnother = !ReferenceEquals(told, view);
                if (closed || !isAnother && !isRestless)
                {
                    isTelling = false;
                    return;
                }
                now = told = view;
                isLinked = links.Count > 0 || toldLinks || isRestless;
                isRestless = false;
                toldLinks = links.Count > 0;
            }
            try
            {
                if (isAnother) Changed?.Invoke(now);
                if (isLinked) LinksChanged?.Invoke();
            }
            catch (Exception failed)
            {
                Say(Bounded($"What hears of linked builds failed: {failed.Message}"));
            }
        }
    }

    /// <summary>Takes away what is shown of each owner whose trust was taken back, and has a link that is trusted again come back. A link's
    /// session ends with its trust, and what it was asked for never lands, trusted again or not. This runs on whatever thread changed the
    /// trust, which may hold locks of its own: it takes <see cref="gate"/> and sessions' gates, each for a moment, and waits for nothing.</summary>
    private void OnTrustChanged(object? sender, EventArgs e)
    {
        List<(Link Link, WorkspaceImportSession? Session)> lost = [];
        lock (gate)
        {
            if (closed)
            {
                return;
            }
            lost.AddRange(links.Where(link => !Trusts(link)).Select(link => (link, link.Session)));
        }
        // Before a session can be made anew for any of them.
        foreach ((_, WorkspaceImportSession? session) in lost)
        {
            session?.Revoke();
        }
        lock (gate)
        {
            if (closed)
            {
                return;
            }
            if (!Trusts(null))
            {
                folderLost = true;
                ownCourse = new();
                if (view.At(LinkedWorkspace.OwnPlace) is { } own)
                {
                    view = view.With(new(own.Place, own.Key, null, new(SliceState.Untrusted, NotTrusted), root: own.Root));
                }
            }
            foreach ((Link link, WorkspaceImportSession? session) in lost.Where(one => links.Contains(one.Link) && ReferenceEquals(one.Link.Session, one.Session)))
            {
                link.Session = null;
                link.IsUntrusted = true;
                view = view.With(new(link.Place, view.At(link.Place)?.Key ?? link.Key, null, new(SliceState.Untrusted, NotTrusted)));
                if (session is not null)
                {
                    // In the same step, or a close now would find it nowhere.
                    _ = LetGo(session, "trust in the folder was taken back");
                }
            }
            foreach ((Link link, _) in lost.Where(one => !WorkspaceTrust.Trusts(one.Link.Root)))
            {
                EndHostOf(link.Root);
            }
        }
        Settle();
        ComeBack();
    }

    /// <summary>Ends the host that serves a folder trusted no more, as the window does for the opened one, once what it builds has stopped. Another
    /// owner it served asks again.</summary>
    private void EndHostOf(string folder)
    {
        Task ending = Task.Run(() => ProjectHosts.EndServingAsync(folder, "trust in the folder was taken back"));
        lock (gate)
        {
            leaving = Task.WhenAll(leaving, ending);
        }
    }

    /// <summary>Notes that the opened folder is trusted, as it is opened or imported. Whether it was not before.</summary>
    private bool FolderTrusted()
    {
        lock (gate)
        {
            bool returned = folderLost && WorkspaceTrust.Trusts(root);
            folderLost &= !returned;
            return returned;
        }
    }

    /// <summary>Imports the links that are trusted again. Those of a folder that lost its own trust wait for it to be opened or imported.</summary>
    private void ComeBack()
    {
        Link[] back;
        lock (gate)
        {
            if (closed || left || folderLost)
            {
                return;
            }
            back = [.. links.Where(link => link.IsUntrusted && Trusts(link))];
            foreach (Link link in back)
            {
                link.IsUntrusted = false;
            }
        }
        Import(back, again: true);
    }

    private static string Bounded(string reason) => TextCuts.To(Secrets.Withheld(reason), LongestReason);
}
