using System.Text.Json;

namespace WayfarerWanderer.Jvm;

/// <summary>A <see cref="ILanguageTransport"/> that answers in memory: requests go to <see cref="Responder"/>, which
/// returns the result JSON (or null for a null result), and notifications are recorded for the test to inspect. Tests
/// can also push a server notification or failure with <see cref="Raise"/> and <see cref="Exit"/>.</summary>
public sealed class InMemoryLanguageTransport : ILanguageTransport
{
    private readonly List<JsonElement> sent = [];
    private bool exited;

    /// <summary>Answers a request: the method, the whole request message, and the cancellation token, to the result
    /// JSON (null for a null result). Left null, every request answers null.</summary>
    public Func<string, JsonElement, CancellationToken, Task<JsonElement?>>? Responder { get; set; }

    /// <summary>Whether a request of this method is sent and left without an answer, as a server still working at one leaves
    /// it, until a test raises one.</summary>
    public Func<string, bool>? Unanswered { get; set; }

    /// <summary>Every message the client sent, requests, notifications and responses alike, in order.</summary>
    public IReadOnlyList<JsonElement> Sent
    {
        get { lock (sent) return [.. sent]; }
    }

    /// <summary>A notification the client sent: its method and message.</summary>
    public event Action<string, JsonElement>? Notification;

    public event Action<JsonElement>? Received;
    public event Action<string>? ErrorLine;
    public event Action? Ended;

    public bool HasExited => exited;

    public string LastError { get; private set; } = "";

    public async Task SendAsync(JsonElement message, CancellationToken cancel)
    {
        lock (sent) sent.Add(message.Clone());
        if (!message.TryGetProperty("method", out JsonElement methodElement) || methodElement.GetString() is not { } method) return;
        if (!message.TryGetProperty("id", out JsonElement id))
        {
            Notification?.Invoke(method, message.Clone());
            return;
        }
        if (Unanswered?.Invoke(method) == true) return;
        JsonElement? result = Responder is null ? null : await Responder(method, message, cancel).ConfigureAwait(false);
        JsonElement response = result is { } value
            ? JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = id.Clone(), result = value })
            : JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = id.Clone(), result = (object?)null });
        Received?.Invoke(response);
    }

    /// <summary>Pushes a line the server's error stream would have written.</summary>
    public void RaiseError(string line)
    {
        LastError = line;
        ErrorLine?.Invoke(line);
    }

    /// <summary>Pushes a message to the client, as a server's notification or request would arrive.</summary>
    public void Raise(JsonElement message) => Received?.Invoke(message.Clone());

    /// <summary>Pushes a notification to the client.</summary>
    public void RaiseNotification(string method, object? parameters = null) =>
        Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", method, @params = parameters }));

    /// <summary>Ends the conversation, as a server exiting would.</summary>
    public void Exit(string? error = null)
    {
        LastError = error ?? "";
        if (exited) return;
        exited = true;
        Ended?.Invoke();
    }

    public Task WaitForExitAsync(CancellationToken cancel = default) => Task.CompletedTask;

    public void Kill() => Exit();

    public ValueTask DisposeAsync()
    {
        Kill();
        return ValueTask.CompletedTask;
    }
}
