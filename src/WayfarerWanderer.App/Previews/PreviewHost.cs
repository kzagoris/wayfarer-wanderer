using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Previews;

/// <summary>A window's previewer of one kind (FXML's, Compose's), as Passenger keeps its XAML previewers: started once a
/// preview is shown and asks for a drawing, and kept while it is hidden (<see cref="KeptHidden"/>), so going to another
/// file and back draws at once; one previewer per module, the last one let go as another module's file is drawn. It is
/// started again after a build (new classes, new resources on the classpath), and stopped as its folder or window closes.
/// A previewer that answers nothing for <see cref="HungAfter"/> (code that never returns) is stopped and started again
/// with the next drawing. Answers and its end are told on the UI thread. The window starts none for a folder it does not
/// trust.</summary>
public class PreviewHost<TRequest> : IDisposable
    where TRequest : PreviewRequest
{
    /// <summary>How many previewers are kept while no preview shows: one, the last one's.</summary>
    public const int KeptHidden = 1;

    /// <summary>How long a drawing may take before its previewer is taken for hung.</summary>
    public static readonly TimeSpan HungAfter = TimeSpan.FromSeconds(30);

    private readonly string hungWords;
    private IPreviewTransport<TRequest>? live;
    private PreviewTarget? drawing;

    /// <summary>What the disk had of the running previewer's classes and libraries as it was about to start.</summary>
    private Task<WorkspaceDisk>? had;
    private CancellationTokenSource? looking;

    /// <summary>What is to be drawn by a previewer that starts once its files were looked at; null where none is about to.</summary>
    private Queue<TRequest>? waiting;
    private const int MostWaiting = 256;
    private WorkspaceTrust.TrustWatch? trust;
    private DispatcherTimer? hung;
    private int newest;
    private bool disposed;

    /// <param name="connect">Starts the window's own previewer for a target.</param>
    /// <param name="hungWords">What is said of a previewer that stopped answering.</param>
    public PreviewHost(Previewer previewer, string hungWords)
    {
        ArgumentNullException.ThrowIfNull(previewer);
        Connect = target => PreviewProcess<TRequest>.Start(previewer, target);
        this.hungWords = hungWords;
    }

    /// <summary>Starts a previewer for a target, or says why it cannot be: the previewer's process unless a test gives
    /// its own.</summary>
    public Func<PreviewTarget, (IPreviewTransport<TRequest>? Transport, string? WhyNot)> Connect { get; set; }

    /// <summary>How many previewers were started: for tests.</summary>
    public int Started { get; private set; }

    /// <summary>Done before the files a previewer runs on are looked at, not on the window's thread: for tests.</summary>
    internal Action? Looking { get; set; }

    /// <summary>Whether a previewer is running, shown or kept hidden.</summary>
    public bool IsRunning => live is not null || waiting is not null;

    /// <summary>Whether the newest drawing sent is still unanswered, so a hang is watched for: for tests.</summary>
    public bool IsWaiting => hung is { IsEnabled: true };

    /// <summary>An answer of the running previewer, on the UI thread.</summary>
    public event EventHandler<PreviewReply>? Replied;

    /// <summary>The running previewer ended on its own (or hung), with why; on the UI thread.</summary>
    public event EventHandler<string>? Stopped;

    /// <summary>Sends a request to the target's previewer, starting it first where none runs for it; null once sent, else
    /// why it could not be.</summary>
    public string? Send(PreviewTarget target, TRequest request)
    {
        UiThread.Check();
        if (disposed)
        {
            return "The window is closing";
        }
        if (!IsRunning || drawing?.Serves(target) != true || !SameTrust(target) || trust?.IsLost == true)
        {
            Restart();
            // From before it is asked whether it may start.
            if (target.Trusted.Count > 0)
            {
                trust = WorkspaceTrust.Watch([.. target.Trusted]);
                WorkspaceTrust.Changed += OnTrustChanged;
            }
            CancellationToken stopped = (looking = new()).Token;
            drawing = target;
            // Its files are read before it starts, and not on this thread: what is written from then on is another disk than the one it is held to.
            if (target.Module is not null)
            {
                had = Task.Run(() => DiskOf(target, stopped), stopped);
                waiting = [];
                UnawaitedWork.Observe(StartOnceLookedAsync(target, had, looking));
            }
            else if (Start(target) is { } whyNot) return whyNot;
        }
        newest = request.Sequence;
        if (trust?.IsLost == true)
        {
            // It went as the previewer started.
            Restart();
            return TrustLost;
        }
        if (waiting is { } queue)
        {
            if (queue.Count == MostWaiting) queue.Dequeue();
            queue.Enqueue(request);
            return null;
        }
        live!.Send(request);
        WatchForHang();
        return null;
    }

    /// <summary>Starts the previewer that waited for its files to be looked at, and sends it what is to be drawn. Why it cannot is told as of one that stopped.</summary>
    private async Task StartOnceLookedAsync(PreviewTarget target, Task<WorkspaceDisk> before, CancellationTokenSource look)
    {
        // Later even where they were looked at by now: whoever asks has not put the request in the queue yet.
        await ((Task)before).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        // Let go of meanwhile.
        if (looking != look || waiting is not { } queue) return;
        waiting = null;
        // Not started at all where trust went while it waited.
        string? whyNot = trust?.IsLost == true ? null : Start(target);
        if (whyNot is null && trust?.IsLost == true)
        {
            Restart();
            whyNot = TrustLost;
        }
        if (whyNot is not null)
        {
            Stopped?.Invoke(this, whyNot);
            return;
        }
        while (queue.TryDequeue(out TRequest? request)) live!.Send(request);
        WatchForHang();
    }

    private string? Start(PreviewTarget target)
    {
        (IPreviewTransport<TRequest>? transport, string? whyNot) = Connect(target);
        if (transport is null)
        {
            Restart();
            return whyNot ?? "The preview could not start";
        }
        Started++;
        live = transport;
        transport.Replied += OnReplied;
        transport.Ended += OnEnded;
        return null;
    }

    /// <summary>Lets the running previewer go: the next drawing starts another (after a build, or with the project read
    /// again).</summary>
    public void Restart()
    {
        Unwatch();
        StopLooking();
        hung?.Stop();
        (drawing, waiting) = (null, null);
        if (live is not { } stopping)
        {
            return;
        }
        live = null;
        stopping.Replied -= OnReplied;
        stopping.Ended -= OnEnded;
        stopping.Dispose();
    }

    /// <summary>Whether a previewer started now would draw otherwise than the one that runs: its module is of a model that is no more, or its classes and libraries on disk are others than
    /// as it started, as after a build made outside the IDE. Where none runs, one would: what kept it from starting may be gone. False for one let go of meanwhile, as who did so starts
    /// the next.</summary>
    /// <param name="isCurrent">Whether a module is of a model there is.</param>
    public async Task<bool> IsBehindAsync(Func<JvmModule, bool> isCurrent)
    {
        UiThread.Check();
        ArgumentNullException.ThrowIfNull(isCurrent);
        if (drawing is not { Module: { } module } target || had is not { } before || looking is not { } look || !isCurrent(module))
        {
            return true;
        }
        CancellationToken stopped = look.Token;
        try
        {
            WorkspaceDisk was = await before;
            WorkspaceDisk now = await Task.Run(() => DiskOf(target, stopped), stopped);
            return looking == look && !now.IsSame(was);
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested)
        {
            return false;
        }
    }

    private WorkspaceDisk DiskOf(PreviewTarget target, CancellationToken cancel)
    {
        Looking?.Invoke();
        return WorkspaceDisk.OfFiles(target.Module is { } module ? JvmPreviewers.Files(module, target.Set) : [], cancel);
    }

    public void Dispose()
    {
        Restart();
        disposed = true;
        GC.SuppressFinalize(this);
    }

    private void StopLooking()
    {
        looking?.Cancel();
        looking?.Dispose();
        (looking, had) = (null, null);
    }

    private const string TrustLost = "Trust in the linked build was taken back, so its preview was stopped";

    private bool SameTrust(PreviewTarget target) => drawing!.Trusted.SequenceEqual(target.Trusted, PathNames.Comparer);

    private void Unwatch()
    {
        if (trust is null) return;
        WorkspaceTrust.Changed -= OnTrustChanged;
        trust.Dispose();
        trust = null;
    }

    // Lost at any moment since the previewer was started, given again since or not.
    private void OnTrustChanged(object? sender, EventArgs e)
    {
        if (trust is not { IsLost: true } lost) return;
        UiThread.Post(() =>
        {
            if (trust != lost || !IsRunning) return;
            Restart();
            Stopped?.Invoke(this, TrustLost);
        });
    }

    private void WatchForHang()
    {
        if (hung is null)
        {
            hung = new DispatcherTimer { Interval = HungAfter };
            hung.Tick += (_, _) =>
            {
                hung.Stop();
                if (live is not null)
                {
                    Restart();
                    Stopped?.Invoke(this, hungWords);
                }
            };
        }
        hung.Stop();
        hung.Start();
    }

    private void OnReplied(object? sender, PreviewReply reply) => UiThread.Post(() =>
    {
        if (sender != live)
        {
            return;
        }
        // An older drawing's answer leaves the newer one sent after it watched.
        if (reply.Sequence >= newest)
        {
            hung?.Stop();
        }
        Replied?.Invoke(this, reply);
    });

    private void OnEnded(object? sender, string why) => UiThread.Post(() =>
    {
        if (sender != live)
        {
            return;
        }
        Restart();
        Stopped?.Invoke(this, why);
    });
}
