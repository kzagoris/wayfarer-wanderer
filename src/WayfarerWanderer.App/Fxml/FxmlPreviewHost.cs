using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Fxml;

/// <summary>The window's FXML previewer, as Passenger keeps its XAML previewers: started once a preview is shown and asks
/// for a drawing, and kept while it is hidden (<see cref="KeptHidden"/>), so going to the controller and back draws at
/// once; one previewer per module, the last one let go as another module's file is drawn. It is started again after a
/// build (new classes, new CSS on the classpath), and stopped as its folder or window closes. A previewer that answers
/// nothing for <see cref="HungAfter"/> (a custom control that never returns) is stopped and started again with the next
/// drawing. Answers and its end are told on the UI thread. The window starts none for a folder it does not trust.</summary>
public sealed class FxmlPreviewHost : IDisposable
{
    /// <summary>How many previewers are kept while no preview shows: one, the last one's.</summary>
    public const int KeptHidden = 1;

    /// <summary>How long a drawing may take before its previewer is taken for hung.</summary>
    public static readonly TimeSpan HungAfter = TimeSpan.FromSeconds(30);

    private IFxmlPreviewTransport? live;
    private string? liveKey;
    private DispatcherTimer? hung;
    private int newest;
    private bool disposed;

    /// <summary>Starts a previewer for a target, or says why it cannot be: the FXML previewer's process unless a test
    /// gives its own.</summary>
    public Func<FxmlPreviewTarget, (IFxmlPreviewTransport? Transport, string? WhyNot)> Connect { get; set; } = FxmlPreviewProcess.Start;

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
    public string? Send(FxmlPreviewTarget target, FxmlPreviewRequest request)
    {
        UiThread.Check();
        if (disposed)
        {
            return "The window is closing";
        }
        if (live is null || liveKey != target.Key)
        {
            Restart();
            (IFxmlPreviewTransport? transport, string? whyNot) = Connect(target);
            if (transport is null)
            {
                return whyNot ?? "The preview could not start";
            }
            Started++;
            live = transport;
            liveKey = target.Key;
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
        liveKey = null;
        stopping.Replied -= OnReplied;
        stopping.Ended -= OnEnded;
        stopping.Dispose();
    }

    public void Dispose()
    {
        Restart();
        disposed = true;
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
                    Stopped?.Invoke(this, "The preview stopped answering: it starts again as you type");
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
