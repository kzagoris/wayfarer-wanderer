using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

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

    /// <summary>Whether a previewer is running, shown or kept hidden.</summary>
    public bool IsRunning => live is not null;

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
        if (live is null || drawing?.Serves(target) != true)
        {
            Restart();
            (IPreviewTransport<TRequest>? transport, string? whyNot) = Connect(target);
            if (transport is null)
            {
                return whyNot ?? "The preview could not start";
            }
            Started++;
            live = transport;
            drawing = target;
            transport.Replied += OnReplied;
            transport.Ended += OnEnded;
        }
        newest = request.Sequence;
        live.Send(request);
        WatchForHang();
        return null;
    }

    /// <summary>Lets the running previewer go: the next drawing starts another (after a build, or with the project read
    /// again).</summary>
    public void Restart()
    {
        hung?.Stop();
        if (live is not { } stopping)
        {
            return;
        }
        live = null;
        drawing = null;
        stopping.Replied -= OnReplied;
        stopping.Ended -= OnEnded;
        stopping.Dispose();
    }

    public void Dispose()
    {
        Restart();
        disposed = true;
        GC.SuppressFinalize(this);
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
