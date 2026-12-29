using System.Text.Json;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Kotlin servers by hand, each started as the installed one would be: they read the model they are given from its real file, or say that they imported the folder, and keep what they were told.</summary>
internal sealed class KotlinStandIn
{
    private readonly List<(InMemoryLanguageTransport Transport, string? Has)> servers = [];

    public string Home { get; set; } = "kotlin-lsp";

    public string? Version { get; set; } = "271.3588.0";

    /// <summary>How long after a model finding nothing is no answer yet.</summary>
    public TimeSpan Settling { get; set; }

    /// <summary>How long its first look through the project may take, unless it says before that it is over (<see cref="HasLooked"/>).</summary>
    public TimeSpan FirstLook { get; set; }

    public void HasLooked() => Server(Count - 1).RaiseNotification("intellij/ready-for-test", new { });

    /// <summary>Told as a server is reached, before it is told anything, with its number from 0.</summary>
    public Action<int>? Connecting { get; set; }

    /// <summary>What a server waits for before it answers <c>initialize</c>.</summary>
    public Func<Task> Starting { get; set; } = () => Task.CompletedTask;

    /// <summary>What it answers to anything else.</summary>
    public Func<string, JsonElement, JsonElement?> Answers { get; set; } = (_, _) => null;

    /// <summary>Whether a server refuses a model of these libraries, which leaves it with none.</summary>
    public Func<string, bool> Refuses { get; set; } = _ => false;

    /// <summary>What a server waits for before it reads a model it is given while it runs.</summary>
    public Func<Task> Reloading { get; set; } = () => Task.CompletedTask;

    /// <summary>Whether a server never says what became of a model of these libraries.</summary>
    public Func<string, bool> IsSilentOn { get; set; } = _ => false;

    /// <summary>Told of the libraries of each model a server reads.</summary>
    public Action<string>? Read { get; set; }

    /// <summary>What it says as it imports, and of a model it refuses: a build's own words, for all the IDE knows.</summary>
    public string Says { get; set; } = "bad library";

    /// <summary>What it says it can do.</summary>
    public object Capabilities { get; set; } = new { definitionProvider = true, referencesProvider = true };

    /// <summary>How often the last server was asked something.</summary>
    public int Asked(string method) => Server(Count - 1).Sent.Count(sent => sent.TryGetProperty("method", out JsonElement asked) && asked.GetString() == method);

    public int Count { get { lock (servers) return servers.Count; } }

    /// <summary>The libraries of the model the last server has; null for none, "own" for its own import.</summary>
    public string? Has { get { lock (servers) return servers.Count == 0 ? null : servers[^1].Has; } }

    public InMemoryLanguageTransport Server(int at) { lock (servers) return servers[at].Transport; }

    public KotlinServerInstall Install() => new(Home, Version, Connect) { Settling = Settling, FirstLook = FirstLook };

    /// <summary>The options a server was given, at its start and at each reload.</summary>
    public string[] Options(int at) => [.. Server(at).Sent.Where(sent => sent.TryGetProperty("method", out JsonElement method) && method.GetString() is "initialize" or "intellij/reloadWorkspace")
        .Select(sent => sent.GetProperty("params").GetProperty("initializationOptions").GetRawText())];

    public static string? FolderIn(string options) =>
        JsonDocument.Parse(options).RootElement.TryGetProperty("projects", out JsonElement projects) ? new Uri(projects[0].GetProperty("path").GetString()!).LocalPath : null;

    private InMemoryLanguageTransport Connect()
    {
        InMemoryLanguageTransport transport = new();
        int at;
        lock (servers)
        {
            at = servers.Count;
            servers.Add((transport, null));
        }
        Connecting?.Invoke(at);
        transport.Responder = async (method, message, cancel) =>
        {
            if (method is not ("initialize" or "intellij/reloadWorkspace")) return Answers(method, message);
            if (method == "initialize") await Starting().WaitAsync(cancel);
            else await Reloading().WaitAsync(cancel);
            string options = message.GetProperty("params").GetProperty("initializationOptions").GetRawText();
            string has = "own";
            transport.RaiseNotification("intellij/importLog", new { message = Says, started = true });
            if (FolderIn(options) is { } folder)
            {
                using JsonDocument file = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(folder, "workspace.json"), cancel));
                has = string.Join(',', file.RootElement.GetProperty("libraries").EnumerateArray().Select(library =>
                {
                    string name = library.GetProperty("name").GetString()!;
                    return name.Split(':', 3) is [_, var artifact, ..] ? artifact : name;
                }));
                Read?.Invoke(has);
            }
            bool isRefused = has != "own" && Refuses(has);
            lock (servers) servers[at] = (transport, isRefused ? null : has);
            transport.RaiseNotification("intellij/importLog", new { message = "Imported", succeeded = true });
            if (FolderIn(options) is { } read && !IsSilentOn(has))
                transport.RaiseNotification("intellij/workspaceImportState", new { phase = "FINISHED", folders = new[] { new { folderUri = new Uri(read).AbsoluteUri, tool = "json", status = isRefused ? "FAILED" : "SUCCESS", message = isRefused ? Says : null } } });
            return method == "initialize" ? JsonSerializer.SerializeToElement(new { capabilities = Capabilities }) : null;
        };
        return transport;
    }
}

/// <summary>The installed Kotlin server started as the window starts it, of a project that a test imported; closed with its model's file.</summary>
/// <param name="root">The project's folder.</param>
/// <param name="imports">What imports it.</param>
/// <param name="server">The server to start, asked at each start; the installed one where null.</param>
/// <param name="options">How its model is kept; as usual where null.</param>
/// <param name="linked">The project with the builds linked in it; null for the one session.</param>
internal sealed class KotlinOfSession(string root, WorkspaceImportSession imports, Func<KotlinServerInstall>? server = null, KotlinModelOptions? options = null, LinkedImports? linked = null) : IAsyncDisposable
{
    private readonly JvmLanguageSession session = new(root, "", null, (_, _) => throw new InvalidOperationException("Nothing asks for a server here."), _ => null, _ => null, imports) { KotlinServer = server, KotlinModelOptions = options, Linked = linked };

    public Task<JvmLanguageClient> StartAsync(string? state, CancellationToken cancel) => session.StartKotlinAsync(state, cancel);

    public JvmLanguageSession Session => session;

    /// <summary>Has it answer by the project as it was imported last.</summary>
    public async Task ReloadAsync(JvmLanguageClient client, WorkspaceSnapshot snapshot, CancellationToken cancel) =>
        Assert.False(await session.ReloadKotlinAsync(client, snapshot, cancel), session.KotlinState?.Reason);

    public ValueTask DisposeAsync() => session.DisposeAsync();
}
