using Passenger.Core;

namespace WayfarerWanderer.Jvm;

public sealed class WorkspaceSnapshotState
{
    private readonly object gate = new();
    private long requestedGeneration;
    private WorkspaceSnapshot? current;
    private bool stale;
    /// <summary>Whether the model was stale before the imports that have not ended: what a cancelled one leaves it at.</summary>
    private bool settled;

    public WorkspaceSnapshot? Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    public bool IsStale
    {
        get
        {
            lock (gate)
            {
                return stale;
            }
        }
    }

    public long BeginImport()
    {
        lock (gate)
        {
            long generation = Interlocked.Increment(ref requestedGeneration);
            stale = current is not null;
            return generation;
        }
    }

    public bool Accept(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (gate)
        {
            if (snapshot.Generation != Volatile.Read(ref requestedGeneration))
            {
                return false;
            }
            current = snapshot;
            stale = settled = false;
            return true;
        }
    }

    /// <summary>Shows a model kept from an earlier run before any import of this one: current when every file its
    /// evaluation read still stands, else stale. Refused once a snapshot or an import of this run exists.</summary>
    public bool Restore(WorkspaceSnapshot snapshot, bool isCurrent)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (gate)
        {
            if (current is not null || requestedGeneration != 0)
            {
                return false;
            }
            current = snapshot;
            stale = settled = !isCurrent;
            return true;
        }
    }

    /// <summary>Lets the model go: it is of a build that is no more.</summary>
    internal void Clear()
    {
        lock (gate)
        {
            current = null;
            stale = settled = false;
        }
    }

    public bool Reject(long generation)
    {
        lock (gate)
        {
            if (generation != requestedGeneration || current is null)
            {
                return false;
            }
            stale = settled = true;
            return true;
        }
    }

    /// <summary>Takes back the beginning of an import that was cancelled: the model is as good as it was before. Nothing where a newer one began.</summary>
    internal void Withdraw(long generation)
    {
        lock (gate)
        {
            if (generation == requestedGeneration)
            {
                stale = settled;
            }
        }
    }
}

/// <summary>
/// The one place that says what becomes of an evaluation of a workspace. Evaluations may run side by side, and end in any order;
/// each is a candidate until <see cref="gate"/> is held, where the newest one asked for, not cancelled, of a folder still
/// open and trusted becomes the model, with its watcher in the last one's place. Only then is it told of and written for the next
/// open. What takes time (evaluating, making a watcher, writing the model beside the cache) is done before the gate is taken, and
/// nothing is raised while it is held. Events are raised one at a time, under a lock of their own (<see cref="telling"/>): an
/// import's end follows its beginning for whoever hears both, and a close is not done while something is still being said.
/// </summary>
public sealed class WorkspaceImportSession : IDisposable
{
    /// <summary>Why an import ended as its folder was let go.</summary>
    public const string Closed = "the folder was closed";

    private readonly IWorkspaceImporter importer;
    private string? cacheFile;
    private readonly TimeSpan? debounce;
    private readonly object gate = new();
    /// <summary>Held as an event is raised, and never waited for with <see cref="gate"/> held. A handler may call the session.</summary>
    private readonly Lock telling = new();
    private string? root;
    /// <summary>Goes up as the folder is closed, another is opened or its trust is taken back: what was begun before is of a
    /// session that is no more, trusted again or not.</summary>
    private int epoch;
    /// <summary>The generation of the last import begun: an open keeps its place while it is what it was.</summary>
    private long begun;
    /// <summary>The import whose answer is wanted, and every one whose end is not told yet, those that gave way to it among them.</summary>
    private Run? current;
    private readonly List<Run> running = [];
    private BuildInputWatcher? watcher;
    private bool disposed;
    /// <summary>How many models were accepted: only the last one is put in the cache, whatever order their writes end in.</summary>
    private long accepted;
    /// <summary>The epoch the model was accepted or restored in: once it is another, the model is of a folder that was let go.</summary>
    private int modelled;
    /// <summary>When the model was accepted; null for one of an earlier run.</summary>
    private DateTimeOffset? acceptedAt;
    /// <summary>What is kept of the model that is the workspace's, for the modules the next one may have to keep of it: the cache's
    /// file may not have been written, or be gone. It shares its text with the model, and costs what its lists take.</summary>
    private WorkspaceModelPayload? held;
    private Task writes = Task.CompletedTask;

    // The answers of the snapshot last published, being made on a pool thread, and what stops them.
    private CancellationTokenSource? preparing;
    private Task<WorkspaceQueries?> prepared = Task.FromResult<WorkspaceQueries?>(null);

    /// <param name="importer">What evaluates the workspace; the JVM project host when null.</param>
    /// <param name="cacheFile">Where the last accepted model is kept for a warm reopen (<see cref="WorkspaceModelCache"/>);
    /// null keeps none.</param>
    /// <param name="debounce">How long the build inputs must be quiet before <see cref="InputsChanged"/>.</param>
    public WorkspaceImportSession(IWorkspaceImporter? importer = null, string? cacheFile = null, TimeSpan? debounce = null)
    {
        this.importer = importer ?? new ProjectHostImporter();
        this.cacheFile = cacheFile;
        this.debounce = debounce;
        if (this.importer is IImportReporter reporter)
        {
            reporter.Stepped += step =>
            {
                lock (telling)
                {
                    if (IsRunning(step.Generation)) Stepped?.Invoke(step);
                }
            };
            reporter.Printed += line =>
            {
                lock (telling)
                {
                    if (IsRunning(line.Generation)) Printed?.Invoke(line);
                }
            };
        }
        WorkspaceTrust.Changed += OnTrustChanged;
    }

    /// <summary>An import began, with its generation; raised on the thread that asked for it.</summary>
    public event Action<long>? Started;

    /// <summary>The step an import is on (an importer that reports, as the project host's does), raised on its thread.</summary>
    public event Action<ImportStep>? Stepped;

    /// <summary>A line an import's build tool printed, raised on the importer's thread.</summary>
    public event Action<ImportOutput>? Printed;

    /// <summary>An import ended: raised exactly once for each <see cref="Started"/>, whatever ended it. Those still running as the
    /// session is disposed end there, and nothing is raised after.</summary>
    public event Action<ImportEnding>? Ended;

    /// <summary>The answers of the workspace's model are made (<see cref="WorkspaceSnapshot.ReadyQueries"/>): what was answered without them may be asked
    /// again. Raised on a pool thread, with the snapshot, while that is still the model.</summary>
    public event Action<WorkspaceSnapshot>? Prepared;

    public WorkspaceSnapshotState State { get; } = new();

    /// <summary>Raised a debounce after a file the current model was evaluated from changed: the model may no longer
    /// stand, and whoever owns the session reimports.</summary>
    public event Action? InputsChanged;

    /// <summary>For tests: told of an import that ended, before anyone hears of it and with nothing held.</summary>
    internal Action<ImportEnding>? Ending { get; set; }

    /// <summary>Told of a model written and about to be put in the cache's place, and of each watcher made; for tests.</summary>
    internal Action<WorkspaceSnapshot>? Replacing { get; set; }

    internal Action<BuildInputWatcher>? Watching { get; set; }

    /// <summary>Where the models accepted from now on are kept; what is where they were kept before is left there. For an owner whose
    /// key changed, as each has a file of its own.</summary>
    internal void KeepIn(string? file)
    {
        lock (gate)
        {
            cacheFile = file;
        }
    }

    /// <summary>The folder a linked build is opened in, which must be trusted as well as its own; null for the opened folder itself.</summary>
    internal string? OpenedIn { get; init; }

    /// <summary>Follows the trust a linked build has, from before it was judged: once that was taken back the session is over, though it be given
    /// again before anyone hears of it. Null for the opened folder itself, which goes by the trust there is. It is the session's to give up.</summary>
    internal WorkspaceTrust.TrustWatch? Trust { get; init; }

    /// <summary>Whether a kept model is the owner's it is to be shown for, asked before anything is made of it; null where any of the folder is.</summary>
    internal Func<WorkspaceSnapshot, bool>? Takes { get; init; }

    /// <summary>Puts a written model in the cache's place, if it is to be kept still: a linked build's only while it is linked, whoever unlinks it. Null
    /// where nobody else has a say.</summary>
    internal Action<Action>? Keeps { get; init; }

    private bool Trusts(string folder) => WorkspaceTrust.Trusts(folder) && (OpenedIn is null || WorkspaceTrust.Trusts(OpenedIn)) && Trust is not { IsLost: true };

    private void CheckTrust(string folder)
    {
        WorkspaceTrust.Check(folder);
        if (OpenedIn is not null) WorkspaceTrust.Check(OpenedIn);
        if (Trust is { IsLost: true }) throw new UntrustedFolderException(folder);
    }

    /// <summary>Whether a cancelled import leaves the model as good as it was before, asked as one ends and with nothing held. Where not, or null, it counts as older from then on.</summary>
    internal Func<bool>? KeepsFreshness { get; init; }

    /// <summary>What time it is, asked with <see cref="gate"/> held.</summary>
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    internal long LastBegun => Interlocked.Read(ref begun);

    /// <summary>
    /// Opens a trusted workspace: the model kept from the last run, when an evaluation now would find the same, is
    /// current and no import runs; a kept model that no longer stands is shown stale while an import runs; with none
    /// kept, it imports. Nothing is read before trust: an untrusted folder throws as an import would. Null, and nothing done,
    /// where an import or another folder was asked for since, or this one was closed or is no longer trusted.
    /// </summary>
    public async Task<WorkspaceSnapshot?> OpenAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        CheckTrust(workspaceRoot);
        Place place;
        lock (gate)
        {
            place = new(Enter(workspaceRoot, cancellationToken), begun);
        }
        if (Volatile.Read(ref this.cacheFile) is { } cacheFile && File.Exists(cacheFile))
        {
            // Where IntelliJ's settings are, and the JDKs looked for where the model lacks one, are the shell's to say.
            await ShellReady.Landed.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (Holds(place) && WorkspaceModelCache.Read(cacheFile, workspaceRoot, system => importer.SettingsOf(workspaceRoot, system)) is { } read && Takes?.Invoke(read.Snapshot) != false)
            {
                BuildInputWatcher? made = Watch(read.Snapshot);
                bool restored;
                lock (gate)
                {
                    restored = Holds(place) && !cancellationToken.IsCancellationRequested && Trusts(workspaceRoot) && State.Restore(read.Snapshot, read.Current);
                    if (restored)
                    {
                        held = read.Payload;
                        modelled = epoch;
                        acceptedAt = null;
                        (watcher, made) = (made, watcher);
                    }
                }
                made?.Dispose();
                if (restored)
                {
                    Prepare(read.Snapshot);
                }
                if (restored && read.Current)
                {
                    return read.Snapshot;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        return await RefreshAsync(workspaceRoot, place, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether an import is running now.</summary>
    public bool IsImporting => Volatile.Read(ref current) is not null;

    /// <summary>Done once no import runs: what Build, Test and Run wait for, so a build of the same folder never runs
    /// beside the import's (which would make Gradle start a second daemon). A failed import counts as done.</summary>
    public async Task WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        while (Volatile.Read(ref current) is { } run)
        {
            await run.Done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Done once no model is being written: the cache's folder is then held by nothing of this session's.</summary>
    public Task WhenWrittenAsync()
    {
        lock (gate)
        {
            return writes;
        }
    }

    /// <summary>Imports the workspace, in place of an import of it that runs. Answers once the model is accepted and written for the
    /// next open; null where a newer import took its place, it was stopped, or its folder closed or no longer trusted.</summary>
    public Task<WorkspaceSnapshot?> RefreshAsync(string workspaceRoot, CancellationToken cancellationToken = default) => RefreshAsync(workspaceRoot, null, cancellationToken);

    /// <param name="workspaceRoot">The folder.</param>
    /// <param name="place">Where an open asks for the import, the place it must still have.</param>
    /// <param name="cancellationToken">Stops it.</param>
    private async Task<WorkspaceSnapshot?> RefreshAsync(string workspaceRoot, Place? place, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        Run run;
        Run? previous;
        lock (gate)
        {
            if (place is { } asked && !Holds(asked))
            {
                return null;
            }
            int entered = Enter(workspaceRoot, cancellationToken);
            previous = current;
            begun = State.BeginImport();
            run = new(workspaceRoot, begun, entered, CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
            running.Add(run);
            Volatile.Write(ref current, run);
        }
        // The new model's until it is accepted, and from then on the last one's.
        BuildInputWatcher? unused = null;
        try
        {
            lock (telling)
            {
                // One that another took the place of before a word was out is not told of at all: the last begun is the last told.
                if (ReferenceEquals(Volatile.Read(ref current), run) && run.Begins())
                {
                    Started?.Invoke(run.Generation);
                }
            }
            if (previous is not null)
            {
                // A newer import takes its place: no reason, so it ends as superseded.
                await previous.StopAsync().ConfigureAwait(false);
            }
            WorkspaceCandidate candidate = await importer.EvaluateAsync(workspaceRoot, run.Generation, run.Cancellation.Token).ConfigureAwait(false);
            // No other import can be accepted between this and the gate and leave this one's place.
            WorkspaceSnapshot snapshot = candidate.Snapshot.KeepingWhatFailed(State.Current);
            WorkspaceModelPayload? payload = candidate.Payload is { } answered ? WorkspaceModelCache.Retaining(answered, snapshot, held) : null;
            unused = Watch(snapshot);
            Task write = Task.CompletedTask;
            lock (gate)
            {
                if (!Holds(run))
                {
                    throw new OperationCanceledException(run.Cancellation.Token);
                }
                CheckTrust(workspaceRoot);
                if (!State.Accept(snapshot))
                {
                    throw new InvalidOperationException($"The importer answered for generation {snapshot.Generation} when asked for {run.Generation}.");
                }
                run.IsAccepted = true;
                accepted++;
                modelled = epoch;
                acceptedAt = Now();
                held = payload;
                (watcher, unused) = (unused, watcher);
                if (cacheFile is not null && payload is not null)
                {
                    write = Write(cacheFile, payload, snapshot);
                }
            }
            Prepare(snapshot);
            End(run, ImportOutcome.Succeeded);
            await write.ConfigureAwait(false);
            return snapshot;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !Holds(run))
        {
            if (KeepsFreshness?.Invoke() == true) State.Withdraw(run.Generation);
            End(run, run.Reason is null ? ImportOutcome.Superseded : ImportOutcome.Cancelled, run.Reason);
            return null;
        }
        catch (Exception failure)
        {
            if (failure is OperationCanceledException && KeepsFreshness?.Invoke() == true) State.Withdraw(run.Generation);
            else State.Reject(run.Generation);
            if (failure is OperationCanceledException)
            {
                End(run, ImportOutcome.Cancelled, run.Reason ?? "cancelled");
            }
            else
            {
                End(run, ImportOutcome.Failed, Secrets.WithoutSure(Secrets.WithoutUsers(failure.Message)), failure);
            }
            throw;
        }
        finally
        {
            unused?.Dispose();
            run.Cancellation.Dispose();
        }
    }

    /// <summary>Cancels the import running, if one is, saying why ("Stop was pressed", "the folder was closed"): its
    /// ending carries the reason to the log and the window.</summary>
    public async Task CancelAsync(string reason = "cancelled")
    {
        Run? cancelling;
        lock (gate)
        {
            cancelling = current;
            if (cancelling is not null)
            {
                cancelling.Reason = reason;
            }
        }
        if (cancelling is not null)
        {
            await cancelling.StopAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Done once the answers of the snapshot last published are made (<see cref="WorkspaceSnapshot.Queries"/>), or were stopped
    /// by a newer snapshot, the folder's close or switch, or trust taken back; null where they were not made. Never faults.</summary>
    public Task<WorkspaceQueries?> WhenPreparedAsync()
    {
        lock (gate)
        {
            return prepared;
        }
    }

    /// <summary>Has a published snapshot's answers made on a pool thread, those of the one before stopped.</summary>
    private void Prepare(WorkspaceSnapshot snapshot)
    {
        CancellationTokenSource next = new();
        CancellationTokenSource? last;
        lock (gate)
        {
            if (disposed)
            {
                next.Dispose();
                return;
            }
            (last, preparing) = (preparing, next);
            Task<WorkspaceQueries?> making = prepared = snapshot.PrepareQueriesAsync(next.Token);
            _ = Task.Run(() => TellAsync(making), CancellationToken.None);
        }
        Stop(last);

        async Task TellAsync(Task<WorkspaceQueries?> making)
        {
            if (await making.ConfigureAwait(false) is null) return;
            lock (telling)
            {
                if (!Volatile.Read(ref disposed) && ReferenceEquals(State.Current, snapshot)) Prepared?.Invoke(snapshot);
            }
        }
    }

    private static void Stop(CancellationTokenSource? preparation)
    {
        if (preparation is null)
        {
            return;
        }
        preparation.Cancel();
        preparation.Dispose();
    }

    public void Dispose()
    {
        Run[] ending;
        Run? wanted;
        BuildInputWatcher? last;
        CancellationTokenSource? stopping;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            epoch++;
            ending = [.. running];
            wanted = current;
            held = null;
            (last, watcher) = (watcher, null);
            (stopping, preparing) = (preparing, null);
        }
        Stop(stopping);
        WorkspaceTrust.Changed -= OnTrustChanged;
        Trust?.Dispose();
        last?.Dispose();
        foreach (Run run in ending)
        {
            if (run.IsAccepted) End(run, ImportOutcome.Succeeded);
            else if (run != wanted && run.Reason is null) End(run, ImportOutcome.Superseded);
            else End(run, ImportOutcome.Cancelled, run.Reason ?? Closed);
            _ = run.StopAsync();
        }
        lock (telling)
        {
            // What was being said as the session closed is out, and nothing is said of it from here on.
        }
    }

    /// <summary>A folder whose trust was taken back is watched no more, and what is being evaluated of it is not taken, whether or
    /// not it is trusted again by then.</summary>
    private void OnTrustChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref root) is { } open && !Trusts(open))
        {
            Revoke(open);
        }
    }

    /// <summary>What is to be done once the folder's trust was taken back, though it may be trusted again by now.</summary>
    internal void Revoke()
    {
        if (Volatile.Read(ref root) is { } open)
        {
            Revoke(open);
        }
    }

    private void Revoke(string open) => LetModelGo(open, "trust in the folder was taken back", clear: false);

    /// <summary>Lets go of the model of a build that is no more, with what holds of it there are and what watches it, and of what is being
    /// evaluated. The folder may be imported again. Whether there was anything to let go of.</summary>
    internal bool Forget(string reason) => Volatile.Read(ref root) is { } open && LetModelGo(open, reason, clear: true);

    private bool LetModelGo(string open, string reason, bool clear)
    {
        bool had;
        Run? stopping;
        BuildInputWatcher? last;
        CancellationTokenSource? preparation;
        lock (gate)
        {
            if (disposed || root != open)
            {
                return false;
            }
            had = State.Current is not null || begun != 0;
            epoch++;
            stopping = current;
            if (stopping is not null)
            {
                stopping.Reason ??= reason;
            }
            if (clear)
            {
                State.Clear();
                held = null;
            }
            (last, watcher) = (watcher, null);
            (preparation, preparing) = (preparing, null);
        }
        Stop(preparation);
        last?.Dispose();
        _ = stopping?.StopAsync();
        return had;
    }

    /// <summary>The epoch of work on a folder begun now: a new one where another folder was open, which is watched no more.</summary>
    private int Enter(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        string entered = Path.GetFullPath(workspaceRoot);
        BuildInputWatcher? last = null;
        CancellationTokenSource? preparation = null;
        int now;
        lock (gate)
        {
            if (disposed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new ObjectDisposedException(nameof(WorkspaceImportSession));
            }
            if (root is not null && !PathNames.Same(root, entered))
            {
                epoch++;
                (last, watcher) = (watcher, null);
                (preparation, preparing) = (preparing, null);
            }
            root = entered;
            now = epoch;
        }
        Stop(preparation);
        last?.Dispose();
        return now;
    }

    /// <summary>The model as it stands now, for what is made of it and put somewhere later; null where there is none, or its folder is no longer
    /// the one open and trusted, trusted again since or not.</summary>
    internal ModelHold? Hold()
    {
        ModelHold hold;
        lock (gate)
        {
            if (State.Current is not { } model) return null;
            hold = new(this, model, modelled, accepted) { AcceptedAt = acceptedAt };
        }
        return hold.End == HoldEnd.None ? hold : null;
    }

    /// <summary>A model as it stood when it was taken hold of. What is made of it takes its time, and is put in its place only while the session
    /// has the same model still, of the same folder, which was neither closed, left for another nor untrusted in between.</summary>
    internal sealed class ModelHold(WorkspaceImportSession session, WorkspaceSnapshot snapshot, int opened, long revision)
    {
        public WorkspaceSnapshot Snapshot => snapshot;

        /// <summary>When the session accepted it; null for one of an earlier run.</summary>
        public DateTimeOffset? AcceptedAt { get; init; }

        internal WorkspaceImportSession Session => session;

        private (WorkspaceImportSession Session, int Opened, long Revision) Place => (session, opened, revision);

        /// <summary>Whether the session accepted this model before that one, or had this one's folder open before: whichever of the two is asked with later.</summary>
        public bool IsBefore(ModelHold other) => ReferenceEquals(session, other.Place.Session) && (opened, revision).CompareTo((other.Place.Opened, other.Place.Revision)) < 0;

        /// <summary>Whether that model is this one: taken hold of twice.</summary>
        public bool IsSame(ModelHold other) => Place == other.Place;

        /// <summary>Whether the session accepted another model since, of the same folder still open. It is so from that very moment, and asks the disk nothing.</summary>
        public bool IsReplaced { get { lock (session.gate) return !session.disposed && opened == session.epoch && revision != session.accepted; } }

        /// <summary>Why nothing of it may be put anywhere any more; <see cref="HoldEnd.None"/> where it may.</summary>
        public HoldEnd End
        {
            get
            {
                lock (session.gate)
                {
                    return session.disposed ? HoldEnd.Closed
                        : !session.Trusts(snapshot.Root) ? HoldEnd.Untrusted
                        : opened != session.epoch ? HoldEnd.Left
                        : revision != session.accepted ? HoldEnd.Replaced
                        : HoldEnd.None;
                }
            }
        }

        /// <summary>Whether the model may be older than its build files: an import of them failed, or one is under way.</summary>
        public bool IsStale => session.State.IsStale;

        /// <summary>Does <paramref name="put"/> with the session held as it is, where the model still stands; else says why not. It is to
        /// be short, and to ask nothing of the session but <see cref="IsStale"/>, which stays as it is meanwhile.</summary>
        public HoldEnd Put(Action put)
        {
            lock (session.gate)
            {
                HoldEnd end = End;
                if (end == HoldEnd.None) put();
                return end;
            }
        }
    }

    /// <summary>Whether nothing was asked for since an open was, and its folder is still open and trusted.</summary>
    private bool Holds(Place place)
    {
        lock (gate)
        {
            return !disposed && place.Epoch == epoch && place.Begun == begun;
        }
    }

    /// <summary>Whether an import is still the one whose answer is wanted.</summary>
    private bool Holds(Run run)
    {
        lock (gate)
        {
            return !disposed && ReferenceEquals(current, run) && run.Epoch == epoch && run.Reason is null && !run.Cancellation.IsCancellationRequested;
        }
    }

    private bool IsRunning(long generation) => Volatile.Read(ref current) is { } run && run.Generation == generation;

    private void End(Run run, ImportOutcome outcome, string? reason = null, Exception? failure = null)
    {
        lock (gate)
        {
            // The first to say how it ended has it: a close in the middle of this tells the same.
            run.Ending ??= new ImportEnding(run.Root, run.Generation, outcome, run.Clock.Elapsed, reason, failure);
            if (ReferenceEquals(current, run))
            {
                Volatile.Write(ref current, null);
            }
        }
        run.Done.TrySetResult();
        Ending?.Invoke(run.Ending);
        lock (telling)
        {
            if (run.Ends())
            {
                Ended?.Invoke(run.Ending);
            }
        }
        lock (gate)
        {
            running.Remove(run);
        }
    }

    /// <summary>A watcher of a model's build inputs, heard only once it is the session's; null where they cannot be watched, which
    /// takes nothing from the model.</summary>
    private BuildInputWatcher? Watch(WorkspaceSnapshot snapshot)
    {
        if (!Directory.Exists(snapshot.Root))
        {
            return null;
        }
        BuildInputWatcher made;
        try
        {
            made = new(snapshot, debounce);
        }
        catch (Exception unwatched) when (unwatched is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        made.Changed += () =>
        {
            lock (telling)
            {
                if (ReferenceEquals(Volatile.Read(ref watcher), made))
                {
                    InputsChanged?.Invoke();
                }
            }
        };
        Watching?.Invoke(made);
        return made;
    }

    /// <summary>Begins writing the model just accepted, with the gate held. It is put in the cache's place only while it is the last
    /// one accepted, whether or not a later one could be written, and the session goes on. Never fails (<see cref="WorkspaceModelCache.Write"/>).</summary>
    private Task Write(string file, WorkspaceModelPayload payload, WorkspaceSnapshot snapshot)
    {
        ModelHold hold = new(this, snapshot, epoch, accepted);
        Task write = Task.Run(() => WorkspaceModelCache.Write(file, payload, replace =>
        {
            Replacing?.Invoke(snapshot);
            if (Keeps is null) hold.Put(replace);
            else Keeps(() => hold.Put(replace));
        }));
        writes = Task.WhenAll(writes, write);
        return write;
    }

    /// <summary>What an open has from when it was asked for, and loses to whatever is asked for after.</summary>
    private readonly record struct Place(int Epoch, long Begun);

    /// <summary>One import under way: what cancels it, and why it was cancelled (null for a newer import taking its place).</summary>
    private sealed class Run(string root, long generation, int epoch, CancellationTokenSource cancellation)
    {
        private const int Begun = 1, Over = 2;
        private int stage;
        private string? reason;

        public string Root { get; } = root;

        public long Generation { get; } = generation;

        public int Epoch { get; } = epoch;

        public CancellationTokenSource Cancellation { get; } = cancellation;

        public System.Diagnostics.Stopwatch Clock { get; } = System.Diagnostics.Stopwatch.StartNew();

        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsAccepted { get; set; }

        public ImportEnding? Ending { get; set; }

        public string? Reason
        {
            get => Volatile.Read(ref reason);
            set => Volatile.Write(ref reason, value);
        }

        /// <summary>Whether its beginning is to be told: not when it was ended first.</summary>
        public bool Begins() => Interlocked.CompareExchange(ref stage, Begun, 0) == 0;

        /// <summary>Whether its end is to be told: once, of one whose beginning was.</summary>
        public bool Ends() => Interlocked.Exchange(ref stage, Over) == Begun;

        public async Task StopAsync()
        {
            try
            {
                await Cancellation.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // It ended as this asked.
            }
        }
    }
}

/// <summary>Why what was made of a model may not be put in its place (<see cref="WorkspaceImportSession.ModelHold"/>).</summary>
internal enum HoldEnd
{
    /// <summary>It may.</summary>
    None,

    /// <summary>The session is over.</summary>
    Closed,

    /// <summary>The folder is not trusted.</summary>
    Untrusted,

    /// <summary>Another folder was opened since, or the folder's trust was taken back, given again or not.</summary>
    Left,

    /// <summary>Another model was accepted since.</summary>
    Replaced,
}
