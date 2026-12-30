using System.Collections.Concurrent;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

// What becomes of work that goes on as its build's link goes, or trust does.
public sealed partial class ProjectSession
{
    /// <summary>The work that goes on while builds are linked, by its operation; none of a folder with no links.</summary>
    private readonly ConcurrentDictionary<CancellationTokenSource, LinkedWork> linkedWork = new();

    /// <summary>What a close waits for, by its operation: all that began while builds are linked, from before it knows its build; none of a folder with no links.</summary>
    private readonly ConcurrentDictionary<CancellationTokenSource, TaskCompletionSource> atWork = new();

    /// <summary>Cancellation signals the wrapper before its build releases the operation slot.
    /// Rerun must wait for that specific operation, without waiting on a replacement.</summary>
    internal async Task<bool> CancelForRerunAsync()
    {
        Task? ending = operation is { } current && atWork.TryGetValue(current, out var work) ? work.Task : null;
        await CancelCommandAsync("Stop was pressed");
        if (ending is not null && !ending.IsCompleted && !await EndsAsync(ending, BuildStopLimit)) return false;
        return !IsMainRunning;
    }

    /// <summary>An operation, or a question to a build, begins. One that begins as the folder closes is cancelled already, and starts nothing.</summary>
    private void Begun(CancellationTokenSource running)
    {
        if (linked.HasLinks) atWork.TryAdd(running, new(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    /// <summary>It has ended, and every process of it.</summary>
    private void LetGoOf(CancellationTokenSource ended)
    {
        if (linkedWork.TryGetValue(ended, out LinkedWork? work)) work.LetGo();
        Interlocked.CompareExchange(ref operation, null, ended);
        ended.Dispose();
        linkedWork.TryRemove(ended, out _);
        if (atWork.TryRemove(ended, out TaskCompletionSource? waited)) waited.TrySetResult();
    }

    /// <summary>Follows the build an operation works on, from now until the operation ends (<see cref="LetGoOf"/>).</summary>
    private void FollowBuild(CancellationTokenSource running, SelectedBuild of, bool isQuestion)
    {
        if (of.Owner is null || !isQuestion && !ReferenceEquals(operation, running) && !copies.Any(copy => copy.Operation == running)) return;
        atWork.TryAdd(running, new(TaskCreationOptions.RunContinuationsAsynchronously));
        // A Gradle task that a start runs before its program has the start's operation, and was of a build of its own.
        if (linkedWork.TryRemove(running, out LinkedWork? step)) step.LetGo();
        LinkedWork work = new(this, of, running);
        linkedWork[running] = work;
        work.Look();
    }

    /// <summary>The operation's program, or the build tool that runs its tests or task, starts as this returns: from here on it outlives its link. Asked last of all before the
    /// start, as it throws where the link or trust went before.</summary>
    /// <param name="running">The operation.</param>
    /// <param name="say">Tells of a link that went, in the window that shows the program; on the UI thread.</param>
    /// <param name="isAttached">Whether the program is not of this session, which then only lets go of it.</param>
    private void Starts(CancellationTokenSource running, Action<string> say, bool isAttached = false)
    {
        if (linkedWork.TryGetValue(running, out LinkedWork? work)) work.Starts(say, isAttached);
    }

    /// <summary>Why the operation was ended before anything of it was started, by its link that went or by lost trust; null where it was not, and for a Stop.</summary>
    private Exception? EndedBefore(CancellationTokenSource running) => linkedWork.TryGetValue(running, out LinkedWork? work) ? work.EndedBefore : null;

    /// <summary>One operation on a build in a folder with links. Before its program starts, a link that is taken away or gives way to another build ends it; what runs by then goes
    /// on, and that is said once. Trust that was lost at any moment since it began ends either, given again or not. A build that is read again, or fails to be, ends nothing.</summary>
    private sealed class LinkedWork
    {
        private readonly Lock gate = new();
        private readonly ProjectSession session;
        private readonly SelectedBuild of;
        private readonly CancellationTokenSource running;
        private readonly string[] folders;
        private readonly WorkspaceTrust.TrustWatch trust;
        private Action<string>? say;
        private bool isStopped, isTold, isOver, isAttached;

        public LinkedWork(ProjectSession session, SelectedBuild of, CancellationTokenSource running)
        {
            (this.session, this.of, this.running) = (session, of, running);
            folders = of.IsLink ? [session.Root, of.Snapshot.Root] : [session.Root];
            trust = WorkspaceTrust.Watch(folders);
            WorkspaceTrust.Changed += OnTrustChanged;
            session.linked.LinksChanged += LookAtLink;
        }

        public Exception? EndedBefore { get; private set; }

        public void Look()
        {
            LookAtTrust();
            LookAtLink();
        }

        public void Starts(Action<string> say, bool isAttached)
        {
            lock (gate)
            {
                if (EndedBefore is { } why) throw why;
                (this.say, this.isAttached) = (say, isAttached);
            }
        }

        private void OnTrustChanged(object? sender, EventArgs e) => LookAtTrust();

        private void LookAtTrust()
        {
            if (!trust.IsLost) return;
            UntrustedFolderException lost = new(folders.FirstOrDefault(folder => !WorkspaceTrust.Trusts(folder)) ?? folders[^1]);
            Action<string>? told;
            bool detached;
            lock (gate)
            {
                if (isOver || isStopped) return;
                (told, detached) = (say, isAttached);
                if (told is null) EndedBefore = lost;
                Stop();
            }
            // With no lock held: on the UI thread it is told here and now, and who hears of it may do anything.
            if (told is not null) OnUi(() => told($"{lost.Message.TrimEnd('.')}. {(detached ? "The debugger was detached, and the program goes on." : "What ran of it was stopped.")}"));
        }

        private void LookAtLink()
        {
            if (of.WhyLeft() is not { } why) return;
            Action<string>? told;
            lock (gate)
            {
                if (isOver || isStopped || isTold) return;
                told = say;
                if (told is null)
                {
                    EndedBefore = new TargetChangedException(why);
                    Stop();
                }
                else
                {
                    isTold = true;
                }
            }
            if (told is not null) OnUi(() => told($"{why} What is already running will continue."));
        }

        // Under the gate, so that the operation's token is not disposed yet. What hears of it runs elsewhere.
        private void Stop()
        {
            isStopped = true;
            IdeErrors.Observe(running.CancelAsync());
        }

        /// <summary>Nothing of it is followed any more.</summary>
        public void LetGo()
        {
            WorkspaceTrust.Changed -= OnTrustChanged;
            session.linked.LinksChanged -= LookAtLink;
            trust.Dispose();
            lock (gate) isOver = true;
        }
    }
}
