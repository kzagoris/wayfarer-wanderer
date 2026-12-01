using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Fxml;

/// <summary>A previewer to draw FXML with: requests sent as they come, its answers (<see cref="PreviewReply"/>) and its end
/// told on any thread. The window's own is the FXML previewer's process (<see cref="FxmlPreviewProcess"/>); a test's draws
/// what it is told to.</summary>
public interface IFxmlPreviewTransport : IDisposable
{
    /// <summary>An answer read, on any thread.</summary>
    event EventHandler<PreviewReply>? Replied;

    /// <summary>The previewer ended, with the line it left to say why; on any thread, once.</summary>
    event EventHandler<string>? Ended;

    /// <summary>Sends a request; the previewer answers the newest it has read.</summary>
    void Send(FxmlPreviewRequest request);
}

/// <summary>What a preview is drawn for: the .fxml file, the open folder and the module holding the file, null where the
/// project has not been read.</summary>
public sealed record FxmlPreviewTarget(string Path, string Root, JvmModule? Module)
{
    /// <summary>What one previewer serves: a file of the same module, as its project was read, draws in the same process.</summary>
    public string Key => Module is { } module ? $"{Root}|{module.Id}" : Root;
}

/// <summary>The FXML previewer (<c>jvm/fxml-previewer</c>) as a child process on its module's JDK and classpath, speaking
/// the preview wire over its standard input and output; what it writes to standard error is kept, its last line saying
/// why it ended.</summary>
public sealed class FxmlPreviewProcess : IFxmlPreviewTransport
{
    private readonly Process process;
    private readonly object gate = new();
    private string lastError = string.Empty;
    private bool ended;
    private bool disposed;

    private FxmlPreviewProcess(Process process)
    {
        this.process = process;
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

    /// <summary>The previewer started for a target, or why it cannot be: no module read, no JDK or classpath, no previewer
    /// in this copy of Wayfarer, or a JDK that would not start.</summary>
    public static (IFxmlPreviewTransport? Transport, string? WhyNot) Start(FxmlPreviewTarget target)
    {
        if (target.Module is not { } module)
        {
            return (null, "The preview draws once the project is read");
        }
        if (FxmlPreviewer.Locate() is not { } jar)
        {
            return (null, "The FXML previewer is missing from this copy of Wayfarer");
        }
        (ProcessStartInfo? start, string? whyNot) = FxmlPreviewer.Command(module, jar);
        if (start is null)
        {
            return (null, whyNot);
        }
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        try
        {
            return (new FxmlPreviewProcess(ChildProcesses.Start(start)), null);
        }
        catch (Exception refused) when (refused is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return (null, $"The preview could not start Java: {refused.Message}");
        }
    }

    public void Send(FxmlPreviewRequest request)
    {
        string line = JsonSerializer.Serialize(request, PeerJson.Of<FxmlPreviewRequest>());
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
            Ended?.Invoke(this, lastError.Length > 0 ? lastError : "The previewer stopped");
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
