using System.Text.Json;

namespace WayfarerWanderer.Jvm;

/// <summary>The JSON-RPC conversations' transport: the seam under <see cref="JvmLanguageClient"/>, which knows the
/// protocol but nothing of processes. Production runs it over a language server's standard streams
/// (<see cref="ProcessLanguageTransport"/>); tests answer it in memory (<see cref="InMemoryLanguageTransport"/>).</summary>
public interface ILanguageTransport : IAsyncDisposable
{
    /// <summary>Whether the conversation has ended (the server exited, or a test's transport was closed).</summary>
    bool HasExited { get; }

    /// <summary>The last line the server wrote to its error stream, or empty.</summary>
    string LastError { get; }

    /// <summary>A message from the server, already framed and parsed.</summary>
    event Action<JsonElement>? Received;

    /// <summary>A line the server wrote to its error stream.</summary>
    event Action<string>? ErrorLine;

    /// <summary>The conversation ended.</summary>
    event Action? Ended;

    /// <summary>Sends a message to the server.</summary>
    Task SendAsync(JsonElement message, CancellationToken cancel);

    /// <summary>Waits for the server to stop.</summary>
    Task WaitForExitAsync(CancellationToken cancel = default);

    /// <summary>Stops the server now.</summary>
    void Kill();
}
