using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Previews;

/// <summary>A previewer to draw with: requests sent as they come, its answers (<see cref="PreviewReply"/>) and its end
/// told on any thread. The window's own is a previewer's process (<see cref="PreviewProcess{TRequest}"/>); a test's
/// draws what it is told to.</summary>
public interface IPreviewTransport<in TRequest> : IDisposable where TRequest : PreviewRequest
{
    /// <summary>An answer read, on any thread.</summary>
    event EventHandler<PreviewReply>? Replied;

    /// <summary>The previewer ended, with the line it left to say why; on any thread, once.</summary>
    event EventHandler<string>? Ended;

    /// <summary>Sends a request; the previewer answers it, or the newest it has read.</summary>
    void Send(TRequest request);
}

/// <summary>What a preview is drawn for: the file, the open folder and the module holding the file, null where the
/// project has not been read, and the module's source set that does, null for its main one.</summary>
public record PreviewTarget(string Path, string Root, JvmModule? Module, JvmSourceSet? Set = null)
{
    /// <summary>Whether a previewer may start for it, asked just before it does: what it throws keeps it from starting.</summary>
    public Action? Ready { get; init; }

    /// <summary>Whose trust a previewer started for it needs for as long as it runs: the opened folder and the linked build's own. None for the opened folder's own build,
    /// whose previewers the window ends itself.</summary>
    public IReadOnlyList<string> Trusted { get; init; } = [];

    /// <summary>Whether a previewer started for this target draws another's file as well: one of the same module and set, which have
    /// the same JDK and classpath now.</summary>
    public bool Serves(PreviewTarget other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Root == other.Root && (Module, other.Module) switch
        {
            (null, null) => true,
            ({ } module, { } now) => JvmPreviewers.Serves(module, Set, now, other.Set),
            _ => false,
        };
    }
}

/// <summary>A previewer of <c>jvm/</c> (the FXML previewer, the Compose previewer) as a child process on its module's
/// JDK and classpath, speaking the preview wire over its standard input and output; what it writes to standard error is
/// kept, its last line saying why it ended.</summary>
public class PreviewProcess<TRequest> : IPreviewTransport<TRequest> where TRequest : PreviewRequest
{
    private readonly Process process;
    private readonly object gate = new();
    private string lastError = string.Empty;
    private bool ended;
    private bool disposed;
    private readonly IDisposable? memory;
    private volatile string? stoppedFor;

    /// <summary>A previewer over its started process; <paramref name="helper"/>, its name as a person reads it ("FXML
    /// previewer"), watches the memory it holds (<see cref="HelperWatchdog"/>): one past the bound is killed, its end
    /// saying why, and the next drawing starts another.</summary>
    public PreviewProcess(Process process, string? helper = null)
    {
        this.process = process;
        memory = helper is null ? null : HelperWatchdog.Watch(process, helper, over =>
        {
            // Said before the kill: its output may close, and its end be told, before the kill returns.
            stoppedFor = over.Message + ", and was stopped; the next drawing starts it again";
            try
            {
                ChildProcesses.Kill(process);
            }
            catch
            {
                stoppedFor = null;
                throw;
            }
            return true;
        });
        Task heard = ChildProcesses.Hear(process, Heard, line =>
        {
            if (line.Trim().Length > 0)
            {
                lastError = line.Trim();
            }
        });
        UnawaitedWork.Observe(EndAsync(heard));
    }

    public event EventHandler<PreviewReply>? Replied;

    public event EventHandler<string>? Ended;

    /// <summary>The previewer's process started for a target, or why it cannot be: no module read, no JDK or classpath,
    /// no previewer in this copy of Wayfarer, or a JDK that would not start.</summary>
    public static (IPreviewTransport<TRequest>? Transport, string? WhyNot) Start(Previewer previewer, PreviewTarget target)
    {
        ArgumentNullException.ThrowIfNull(previewer);
        ArgumentNullException.ThrowIfNull(target);
        if (target.Module is not { } module)
        {
            return (null, "The preview draws once the project is read");
        }
        if (previewer.Locate() is not { } jar)
        {
            return (null, $"The {previewer.Name} is missing from this copy of Wayfarer");
        }
        (ProcessStartInfo? start, string? whyNot) = previewer.Command(module, target.Set, jar);
        try
        {
            target.Ready?.Invoke();
        }
        catch (UntrustedFolderException untrusted)
        {
            return (null, untrusted.Message);
        }
        catch (TargetChangedException)
        {
            return (null, "The project was read again: the preview draws with the next change or build");
        }
        (Process? process, string? failed) = Start(start, whyNot);
        return process is null ? (null, failed) : (new PreviewProcess<TRequest>(process, previewer.Name), null);
    }

    /// <summary>A previewer's command started with its pipes, or why it could not be: no command (with
    /// <paramref name="whyNot"/>), or a JDK that would not start.</summary>
    protected static (Process? Process, string? WhyNot) Start(ProcessStartInfo? start, string? whyNot)
    {
        if (start is null)
        {
            return (null, whyNot);
        }
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        try
        {
            return (ChildProcesses.Start(start), null);
        }
        catch (Exception refused) when (refused is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return (null, $"The preview could not start Java: {refused.Message}");
        }
    }

    public void Send(TRequest request)
    {
        string line = JsonSerializer.Serialize(request, PeerJson.Of<TRequest>());
        lock (gate)
        {
            if (ended || disposed)
            {
                return;
            }
            try
            {
                StreamWriter input = ChildProcesses.Input(process);
                input.WriteLine(line);
                input.Flush();
            }
            catch (Exception gone) when (gone is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // It ended: its end is told as its output closes.
            }
        }
    }

    private void Heard(string line)
    {
        PreviewReply? reply;
        try
        {
            reply = JsonSerializer.Deserialize(line, PreviewWire.Reply);
        }
        catch (JsonException)
        {
            return;
        }
        if (reply is not null)
        {
            Replied?.Invoke(this, reply);
        }
    }

    private async Task EndAsync(Task heard)
    {
        try
        {
            await heard.ConfigureAwait(false);
        }
        catch (Exception unread) when (unread is IOException or ObjectDisposedException)
        {
            // Its pipes broke as it ended.
        }
        lock (gate)
        {
            if (ended)
            {
                return;
            }
            ended = true;
        }
        if (!disposed)
        {
            Ended?.Invoke(this, stoppedFor ?? (lastError.Length > 0 ? lastError : "The previewer stopped"));
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
        }
        GC.SuppressFinalize(this);
        memory?.Dispose();
        UnawaitedWork.Observe(StopAsync());
    }

    private async Task StopAsync()
    {
        try
        {
            await ChildProcesses.EndThroughInputAsync(process, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        finally
        {
            process.Dispose();
        }
    }
}
