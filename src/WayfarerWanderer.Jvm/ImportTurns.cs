using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// Has the evaluations of different owners follow one another: two at once would start a second Gradle daemon. The turn is an owner's,
/// not an import's, so an import that takes an older one's place has its turn, or its place among those waiting, at once. An owner
/// has it while any of its imports wants it, and until each evaluation it began has ended: one that was cancelled goes on for as long as
/// its build tool does.
/// </summary>
internal sealed class ImportTurns
{
    /// <summary>Held for a moment only, with nothing else taken meanwhile.</summary>
    private readonly Lock gate = new();
    private readonly List<Party> waiting = [];
    private Party? holder;
    private int holds;
    /// <summary>The evaluations begun that have not ended, those the turn was given up for among them, and what is done once there is none.</summary>
    private int going;
    private TaskCompletionSource quiet = Done();

    /// <summary>Done once no evaluation goes on of any owner there ever was, whoever waits for it or not.</summary>
    public Task WhenQuiet
    {
        get
        {
            lock (gate)
            {
                return quiet.Task;
            }
        }
    }

    private static TaskCompletionSource Done()
    {
        TaskCompletionSource none = new(TaskCreationOptions.RunContinuationsAsynchronously);
        none.SetResult();
        return none;
    }

    /// <summary>Gives nobody the next turn until this is disposed: whoever waits is cancelled too, and is not to begin as the one before it ends.</summary>
    public IDisposable Hold()
    {
        lock (gate)
        {
            holds++;
        }
        return new Holding(this);
    }

    private sealed class Holding(ImportTurns turns) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0)
            {
                lock (turns.gate)
                {
                    turns.holds--;
                    turns.Next();
                }
            }
        }
    }

    private void Next()
    {
        if (holds == 0 && holder is null && waiting.Count > 0)
        {
            holder = waiting[0];
            waiting.RemoveAt(0);
            holder.Granted.TrySetResult();
        }
    }

    /// <summary>An owner among those that take turns.</summary>
    /// <param name="turns">The turns.</param>
    /// <param name="first">Whether it goes before every other that waits.</param>
    internal sealed class Party(ImportTurns turns, bool first)
    {
        private readonly HashSet<long> wanting = [], evaluating = [], unfinished = [];
        private TaskCompletionSource stopped = Done();

        internal TaskCompletionSource Granted { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Done once it is this owner's turn, for the imports that want it now.</summary>
        public Task Turn
        {
            get
            {
                lock (turns.gate)
                {
                    return Granted.Task;
                }
            }
        }

        /// <summary>Done once no evaluation the owner began goes on, or the turn was given up for it.</summary>
        public Task WhenStopped
        {
            get
            {
                lock (turns.gate)
                {
                    return stopped.Task;
                }
            }
        }

        private bool IsIn => wanting.Count + evaluating.Count > 0;

        /// <summary>An import of the owner wants the turn; false where it does already.</summary>
        public bool Want(long import)
        {
            lock (turns.gate)
            {
                bool was = IsIn;
                if (!wanting.Add(import))
                {
                    return false;
                }
                if (!was)
                {
                    turns.waiting.Insert(first ? 0 : turns.waiting.Count, this);
                    turns.Next();
                }
                return true;
            }
        }

        /// <summary>An import wants the turn no more: it ended, or its session did. With the owner's last the turn is another's, once no
        /// evaluation of this owner runs.</summary>
        public void End(long import)
        {
            lock (turns.gate)
            {
                if (wanting.Remove(import))
                {
                    Leave();
                }
            }
        }

        /// <summary>The evaluation of an import begins; false where it is not this owner's turn any more, and it must not.</summary>
        public bool Begin(long import)
        {
            lock (turns.gate)
            {
                if (!ReferenceEquals(turns.holder, this) || !wanting.Contains(import) || !evaluating.Add(import))
                {
                    return false;
                }
                if (unfinished.Add(import) && turns.going++ == 0)
                {
                    turns.quiet = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                if (stopped.Task.IsCompleted)
                {
                    stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                return true;
            }
        }

        /// <summary>The evaluation of an import has ended, however it did.</summary>
        public void Over(long import)
        {
            lock (turns.gate)
            {
                if (unfinished.Remove(import) && --turns.going == 0)
                {
                    turns.quiet.TrySetResult();
                }
                if (evaluating.Remove(import))
                {
                    Leave();
                }
            }
        }

        /// <summary>Waits no longer for an import whose evaluation does not end. False where it has.</summary>
        public bool GiveUp(long import)
        {
            lock (turns.gate)
            {
                if (!evaluating.Remove(import))
                {
                    return false;
                }
                wanting.Remove(import);
                Leave();
                return true;
            }
        }

        /// <summary>Lets the next owner have its turn where this one has nothing more to do with it.</summary>
        private void Leave()
        {
            if (evaluating.Count == 0)
            {
                stopped.TrySetResult();
            }
            if (IsIn)
            {
                return;
            }
            if (ReferenceEquals(turns.holder, this))
            {
                turns.holder = null;
                Granted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else
            {
                turns.waiting.Remove(this);
            }
            turns.Next();
        }
    }
}

/// <summary>How long a cancelled evaluation may keep the turn, and what comes of it.</summary>
/// <param name="Limit">How long after its cancel it is waited for.</param>
/// <param name="GivenUp">Told of the import, on a pool thread, once the turn was given up.</param>
/// <param name="Closed">Ends the wait: nobody takes turns any more.</param>
internal sealed record TurnLimit(TimeSpan Limit, Action<long> GivenUp, CancellationToken Closed);

/// <summary>An importer that asks a process shared with others, whose cancelled evaluations answer before their build tool has stopped.</summary>
internal interface IEvaluationsOutlast
{
    /// <summary>Done once nothing works any more at an evaluation that has answered as cancelled.</summary>
    Task WhenOver(long generation);

    /// <summary>Evaluates in a process that nobody else is given meanwhile: no other's evaluation can end it, nor this one another's.</summary>
    Task<WorkspaceCandidate> EvaluateAloneAsync(string workspaceRoot, long generation, CancellationToken cancellationToken);
}

/// <summary>An importer that takes its time between being asked and running anything of the folder.</summary>
internal interface ILooksOnceMore
{
    /// <summary>Run just before an evaluation is asked of the process that runs it, which stands by then; what it throws ends the evaluation with nothing run.</summary>
    Action? LastLook { set; }
}

/// <summary>An importer whose evaluations wait for their owner's turn, and are judged as it comes and as they end. Without anyone else
/// waiting it does what the importer does.</summary>
/// <param name="importer">What evaluates; one an owner, as what it tells of an import has that owner's generation alone.</param>
/// <param name="party">The owner's place in the turns. Imports are told to it as they begin and end by whoever hears their session.</param>
/// <param name="limit">For how long a cancelled evaluation that does not end keeps the others waiting.</param>
/// <param name="before">Run once it is the owner's turn, and again just before anything is run (<see cref="ILooksOnceMore"/>); what it throws ends the import.</param>
/// <param name="after">Run with the answer, before it can be accepted; what it throws ends the import.</param>
/// <param name="isLinked">Whether builds are linked in the folder, asked as an evaluation's host was ended under it: without a link that is a
/// failure like any other. Null for a link's own.</param>
internal sealed class TurnedImporter(IWorkspaceImporter importer, ImportTurns.Party party, TurnLimit limit, Action? before = null, Action<WorkspaceSnapshot>? after = null, Func<bool>? isLinked = null) : IWorkspaceImporter, IImportReporter
{
    private readonly IWorkspaceImporter importer = Looking(importer, before);

    private static IWorkspaceImporter Looking(IWorkspaceImporter importer, Action? before)
    {
        if (before is not null && importer is ILooksOnceMore looking) looking.LastLook = before;
        return importer;
    }

    /// <summary>How often an evaluation is asked for again whose host ended for a folder that is trusted no more.</summary>
    private const int MostAgain = 3;

    public event Action<ImportStep>? Stepped
    {
        add { if (importer is IImportReporter reporter) reporter.Stepped += value; }
        remove { if (importer is IImportReporter reporter) reporter.Stepped -= value; }
    }

    public event Action<ImportOutput>? Printed
    {
        add { if (importer is IImportReporter reporter) reporter.Printed += value; }
        remove { if (importer is IImportReporter reporter) reporter.Printed -= value; }
    }

    public string SettingsOf(string workspaceRoot, JvmBuildSystem system) => importer.SettingsOf(workspaceRoot, system);

    public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
    {
        // One that gave way before it was told of has no end told of either.
        bool untold = party.Want(generation);
        try
        {
            Task turn = party.Turn;
            if (!turn.IsCompleted)
            {
                await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            before?.Invoke();
            if (!party.Begin(generation))
            {
                throw new OperationCanceledException("The import ended before its turn came.");
            }
            TaskCompletionSource over = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int waits = 0;
            using CancellationTokenRegistration cancelled = cancellationToken.Register(Limit);
            try
            {
                WorkspaceCandidate candidate = await EvaluatedAsync(workspaceRoot, generation, cancellationToken).ConfigureAwait(false);
                after?.Invoke(candidate.Snapshot);
                return candidate;
            }
            finally
            {
                Task stopped = (importer as IEvaluationsOutlast)?.WhenOver(generation) ?? Task.CompletedTask;
                if (stopped.IsCompleted)
                {
                    Over();
                }
                else
                {
                    // The import has ended and says so, but the turn is kept until its build has.
                    Limit();
                    _ = stopped.ContinueWith(_ => Over(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                }
            }

            void Limit()
            {
                if (Interlocked.Exchange(ref waits, 1) == 0)
                {
                    _ = WaitedForAsync(over.Task, generation);
                }
            }

            void Over()
            {
                over.TrySetResult();
                party.Over(generation);
            }
        }
        finally
        {
            if (untold)
            {
                party.End(generation);
            }
        }
    }

    /// <summary>Evaluates, and does so again where the host was ended under it for a folder that is trusted no more, which is no failure
    /// of this one's. Where the host crashed, or was ended for what it held, any of those it worked for may have brought that about: each is asked
    /// for once more, alone, and one that ends that host too has failed. It is judged anew first.</summary>
    private async Task<WorkspaceCandidate> EvaluatedAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
    {
        bool alone = false;
        for (int again = 0; ;)
        {
            try
            {
                return await (alone && importer is IEvaluationsOutlast shared ? shared.EvaluateAloneAsync(workspaceRoot, generation, cancellationToken)
                    : importer.EvaluateAsync(workspaceRoot, generation, cancellationToken)).ConfigureAwait(false);
            }
            catch (ProjectHostFailed ended) when (ended.HostEnded && (ended.TrustEnded ? again < MostAgain : !alone) && !cancellationToken.IsCancellationRequested && (isLinked?.Invoke() ?? true) && WorkspaceTrust.Trusts(workspaceRoot))
            {
                if (ended.TrustEnded) again++;
                else alone = true;
                before?.Invoke();
            }
        }
    }

    /// <summary>Gives the turn up where a cancelled evaluation has not ended in time.</summary>
    private async Task WaitedForAsync(Task over, long generation)
    {
        try
        {
            await over.WaitAsync(limit.Limit, limit.Closed).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            if (party.GiveUp(generation))
            {
                limit.GivenUp(generation);
            }
        }
        catch (OperationCanceledException)
        {
            // Closed.
        }
    }
}
