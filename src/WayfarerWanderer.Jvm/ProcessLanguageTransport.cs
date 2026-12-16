using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A language server's standard streams as a <see cref="ILanguageTransport"/>: JSON-RPC messages framed by
/// <c>Content-Length</c> headers, its error stream kept for the last word on why it ended. Named, its process is watched
/// for the memory it holds (<see cref="HelperWatchdog"/>): one past the bound is killed, which ends the conversation with
/// that as its last word.</summary>
public sealed class ProcessLanguageTransport : ILanguageTransport
{
    private readonly Process process;
    private readonly Stream input;
    private readonly Stream output;
    private readonly SemaphoreSlim writes = new(1);
    private readonly Task reader;
    private readonly Task errors;
    private string lastError = "";
    private readonly Lock heard = new();
    private Action<string>? errorLine;
    /// <summary>Error lines read before anyone listened: a server that writes why and exits at once (an expired build)
    /// may do so before its client subscribes, so they wait for the first listener, at most <see cref="MostEarly"/>.</summary>
    private readonly List<string> early = [];
    private const int MostEarly = 200;
    private readonly IDisposable? memory;
    private HelperOverMemory? overMemory;
    private volatile bool over;

    /// <summary>A transport over a started server's process; <paramref name="helper"/>, its name as a person reads it
    /// ("Java language server"), watches the memory it holds.</summary>
    public ProcessLanguageTransport(Process process, string? helper = null)
    {
        this.process = process;
        input = process.StandardInput.BaseStream;
        output = new BufferedStream(process.StandardOutput.BaseStream);
        errors = ReadErrorsAsync();
        reader = ReadAsync();
        memory = helper is null ? null : HelperWatchdog.Watch(process, helper, HeldTooMuch);
    }

    /// <summary>Whether the conversation is over: true from the moment its stream ended, as <see cref="Ended"/> is raised.</summary>
    public bool HasExited => over || reader.IsCompleted;

    /// <summary>The server's process id, null where it cannot be read.</summary>
    public int? ProcessId
    {
        get
        {
            try { return process.Id; }
            catch (InvalidOperationException) { return null; }
        }
    }

    /// <summary>Why the server was killed for the memory it held (<see cref="HelperWatchdog"/>); null for one that was not.</summary>
    public HelperOverMemory? OverMemory => Volatile.Read(ref overMemory);

    /// <summary>Whether the server, a JVM, ended for want of heap (<see cref="JvmLanguageServers.OutOfMemory"/>).</summary>
    public bool OutOfMemory { get; private set; }

    public string LastError => Volatile.Read(ref lastError);

    public event Action<JsonElement>? Received;
    public event Action<string>? ErrorLine
    {
        add
        {
            string[] waiting;
            lock (heard)
            {
                errorLine += value;
                waiting = [.. early];
                early.Clear();
            }
            foreach (string line in waiting) value?.Invoke(line);
        }
        remove
        {
            lock (heard) errorLine -= value;
        }
    }
    public event Action? Ended;

    public async Task SendAsync(JsonElement message, CancellationToken cancel)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message);
        byte[] header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"Content-Length: {body.Length}\r\n\r\n"));
        await writes.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // Once the header is written the frame is finished whatever the caller's token says: a frame cut short
            // would leave the next message read as the rest of this one's body.
            await input.WriteAsync(header, CancellationToken.None).ConfigureAwait(false);
            await input.WriteAsync(body, CancellationToken.None).ConfigureAwait(false);
            await input.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally { writes.Release(); }
    }

    private async Task ReadErrorsAsync()
    {
        while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            Heard(line);
        }
    }

    /// <summary>A line of the server's error stream, or the transport's own last word, told to whoever listens.</summary>
    private void Heard(string line)
    {
        if (JvmLanguageServers.SaysOutOfMemory(line)) OutOfMemory = true;
        Volatile.Write(ref lastError, line);
        Action<string>? listening;
        lock (heard)
        {
            listening = errorLine;
            if (listening is null && early.Count < MostEarly) early.Add(line);
        }
        listening?.Invoke(line);
    }

    /// <summary>The server held more memory than a helper may: killed, then said as its last word, so its end says why;
    /// true where it was ended, told to the watchdog so a failed kill is asked again at its next look.</summary>
    private bool HeldTooMuch(HelperOverMemory held)
    {
        Kill();
        Volatile.Write(ref overMemory, held);
        Heard(held.Message + ", and was stopped.");
        return true;
    }

    private async Task ReadAsync()
    {
        try
        {
            byte[] single = new byte[1];
            while (true)
            {
                StringBuilder headers = new();
                int tail = 0;
                while (tail != 0x0d0a0d0a)
                {
                    await output.ReadExactlyAsync(single).ConfigureAwait(false);
                    headers.Append((char)single[0]);
                    if (headers.Length > 8192) throw new InvalidDataException("Invalid LSP headers.");
                    tail = (tail << 8) | single[0];
                }
                string length = headers.ToString().Split("\r\n").Single(s => s.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))[15..];
                int count = int.Parse(length, CultureInfo.InvariantCulture);
                if (count is < 0 or > 64 * 1024 * 1024) throw new InvalidDataException("Invalid LSP message length.");
                byte[] body = new byte[count];
                await output.ReadExactlyAsync(body).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(body);
                Received?.Invoke(doc.RootElement.Clone());
            }
        }
        catch (Exception)
        {
            // The stream ended or broke: the conversation is over, which Ended says.
        }
        finally
        {
            // Its error stream says why, and ends with it: read first, or the end is told without its reason.
            await Task.WhenAny(errors, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
            over = true;
            Ended?.Invoke();
        }
    }

    public Task WaitForExitAsync(CancellationToken cancel = default) => process.WaitForExitAsync(cancel);

    public void Kill() => ChildProcesses.Kill(process);

    public async ValueTask DisposeAsync()
    {
        memory?.Dispose();
        await Task.WhenAll(errors, reader).ConfigureAwait(false);
        process.Dispose();
        writes.Dispose();
    }
}
