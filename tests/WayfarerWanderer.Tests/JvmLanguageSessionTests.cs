using System.Text.Json;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>The language session over an in-memory transport: the seam's test adapter carrying real protocol
/// answers, so a query crosses the same interface production does.</summary>
public sealed class JvmLanguageSessionTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-language-session-");
    private readonly string jdtSources = TestFolders.Create("wayfarer-jdt-sources-");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(jdtSources)) TestFolders.Delete(jdtSources);
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A file still held by the reader: the temporary folder is the system's to clear.
        }
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private (JvmLanguageSession Session, InMemoryLanguageTransport Transport) Create(
        Func<string, JsonElement, CancellationToken, Task<JsonElement?>>? responder = null)
    {
        InMemoryLanguageTransport transport = new() { Responder = responder };
        JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", root);
        return (new JvmLanguageSession(root, jdtSources, null,
            (_, _) => Task.FromResult(client),
            _ => client,
            _ => null), transport);
    }

    /// <summary>A sources jar with <paramref name="entries"/>, each its name and text.</summary>
    private string SourcesJar(params (string Name, string Text)[] entries)
    {
        string jar = Path.Combine(root, "library-sources.jar");
        using System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.Open(jar, System.IO.Compression.ZipArchiveMode.Create);
        foreach ((string name, string text) in entries)
        {
            using StreamWriter writer = new(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        return jar;
    }

    [Fact]
    public async Task ManyAsksForOneLibrarySourceAtOnceEachGetItWholeAndReadOnly()
    {
        string text = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"fun f{i}() = {i}\n"));
        string jar = SourcesJar(("lib/Shapes.kt", text));
        (JvmLanguageSession session, _) = Create();
        string uri = $"jar://{new Uri(jar).AbsolutePath}!/lib/Shapes.kt";

        string?[] written = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() => session.MaterializeJarSourceAsync(uri, CancellationToken.None))));

        string path = Assert.Single(written.Distinct())!;
        Assert.Equal(text, File.ReadAllText(path));
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        // Nothing half-written is left beside it, and the next ask takes the file as it is.
        Assert.Equal(["Shapes.kt"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
        DateTime before = File.GetLastWriteTimeUtc(path);
        Assert.Equal(path, await session.MaterializeJarSourceAsync(uri, CancellationToken.None));
        Assert.Equal(before, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public async Task ALibrarySourceLargerThanTheBoundIsRefusedSayingSo()
    {
        string jar = SourcesJar(("lib/Big.kt", new string('x', (int)JvmLanguageSession.MostJarSource + 1)));
        (JvmLanguageSession session, _) = Create();
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.MaterializeJarSourceAsync($"jar://{new Uri(jar).AbsolutePath}!/lib/Big.kt", CancellationToken.None));
        Assert.Equal("Big.kt in library-sources.jar is 16 MB, larger than the 16 MB a library's source is read out to", refused.Message);
    }

    [Fact]
    public async Task ADeclarationIntoAJdtClassIsMaterializedThroughTheJavaServer()
    {
        const string Uri = "jdt://contents/java.base/java/lang/String.class?=java.base";
        (JvmLanguageSession session, _) = Create((method, _, _) => Task.FromResult<JsonElement?>(method switch
        {
            "textDocument/definition" => Json($$"""
                [ { "uri": "{{Uri}}", "range": { "start": { "line": 3, "character": 8 }, "end": { "line": 3, "character": 14 } } } ]
                """),
            "java/classFileContents" => Json("\"public final class String {}\""),
            _ => null,
        }));

        (string Path, int Line, int Column)? declared = await session.DeclarationAsync(Path.Combine(root, "Main.java"), 3, 10, CancellationToken.None);

        Assert.NotNull(declared);
        Assert.Equal((3, 8), (declared!.Value.Line, declared.Value.Column));
        Assert.Equal("public final class String {}", File.ReadAllText(declared.Value.Path));
    }

    /// <summary>A command given up on may still be worked at by its server, whose edit nobody waits for any more: it is
    /// refused until the server has answered the command, and one sent of the server's own accord is taken again then. One
    /// given up on before it was sent has nothing to come.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEditOfACommandGivenUpOnIsRefusedUntilTheServerAnswersIt(bool sent)
    {
        InMemoryLanguageTransport transport = new()
        {
            Unanswered = method => sent && method == "workspace/executeCommand",
            // Held at the write, which the token ends.
            Responder = async (_, _, cancel) =>
            {
                await new TaskCompletionSource().Task.WaitAsync(cancel);
                return null;
            },
        };
        await using JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", root);
        int commands = 0, unasked = 0;
        client.ApplyEditHandler = (_, _) =>
        {
            unasked++;
            return Task.FromResult<(bool, string?)>((true, null));
        };
        using CancellationTokenSource giveUp = new();
        Task running = client.ExecuteCommandAsync("java.action.organizeImports", null, _ =>
        {
            commands++;
            return Task.FromResult(true);
        }, giveUp.Token);
        int command = transport.Sent.Single(m => m.TryGetProperty("method", out JsonElement of) && of.GetString() == "workspace/executeCommand").GetProperty("id").GetInt32();
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        Assert.Equal(!sent, Applied(501));
        if (sent)
        {
            transport.Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = command, error = new { code = -32800, message = "cancelled" } }));
            Assert.True(Applied(502));
        }
        Assert.Equal((0, 1), (commands, unasked));

        bool Applied(int id)
        {
            transport.Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id, method = "workspace/applyEdit", @params = new { edit = new { changes = new { } } } }));
            return transport.Sent.Single(m => m.TryGetProperty("id", out JsonElement of) && of.GetInt32() == id && m.TryGetProperty("result", out _))
                .GetProperty("result").GetProperty("applied").GetBoolean();
        }
    }

    /// <summary>An edit says nothing of the command it is of: another runs only once the server has answered the one given up
    /// on, so the late edit is never taken for its own.</summary>
    [Fact]
    public async Task ACommandWaitsForTheOneGivenUpOnBeforeIt()
    {
        InMemoryLanguageTransport transport = new() { Unanswered = method => method == "workspace/executeCommand" };
        await using JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", root);
        int edits = 0;
        Task<bool> Apply(JsonElement _)
        {
            edits++;
            return Task.FromResult(true);
        }
        int[] Commands() => [.. transport.Sent.Where(m => m.TryGetProperty("method", out JsonElement of) && of.GetString() == "workspace/executeCommand")
            .Select(m => m.GetProperty("id").GetInt32())];
        void Edit(int id) => transport.Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id, method = "workspace/applyEdit", @params = new { edit = new { changes = new { } } } }));

        using CancellationTokenSource giveUp = new();
        Task first = client.ExecuteCommandAsync("first", null, Apply, giveUp.Token);
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        // Never answered: the next says why it was not run.
        client.LongestGivenUp = TimeSpan.FromMilliseconds(50);
        InvalidOperationException busy = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.ExecuteCommandAsync("second", null, Apply, TestContext.Current.CancellationToken));
        Assert.Contains("still working at a command that was cancelled", busy.Message, StringComparison.Ordinal);

        client.LongestGivenUp = TimeSpan.FromMinutes(5);
        Task<JsonElement> third = client.ExecuteCommandAsync("third", null, Apply, TestContext.Current.CancellationToken);
        int given = Assert.Single(Commands());
        Edit(601);
        Assert.Equal(0, edits);
        transport.Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = given, result = (object?)null }));
        await Wait.UntilAsync(() => Commands().Length == 2, "the third to be sent");
        Edit(602);
        Assert.Equal(1, edits);
        transport.Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = Commands()[1], result = (object?)null }));
        await third;
    }

    /// <summary>A message to the Kotlin server that is being written is finished though its sender gives it up, so the
    /// command reaches the server all the same.</summary>
    [Fact]
    public async Task ACommandGivenUpOnWhileItIsWrittenIsStillTheServers()
    {
        SlowTransport transport = new();
        await using JvmLanguageClient client = JvmLanguageClient.Attach(transport, "kotlin", root);
        int unasked = 0;
        client.ApplyEditHandler = (_, _) =>
        {
            unasked++;
            return Task.FromResult<(bool, string?)>((true, null));
        };
        using CancellationTokenSource giveUp = new();
        Task running = client.ExecuteCommandAsync("command", null, _ => Task.FromResult(true), giveUp.Token);
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        transport.Written.SetResult();
        transport.Raise(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = 701, method = "workspace/applyEdit", @params = new { edit = new { changes = new { } } } }));
        Assert.Equal(0, unasked);
    }

    /// <summary>A server whose messages are being written until a test says they are, whatever their sender's token.</summary>
    private sealed class SlowTransport : ILanguageTransport
    {
        public TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event Action<JsonElement>? Received;
        public event Action<string>? ErrorLine { add { } remove { } }
        public event Action? Ended { add { } remove { } }

        public bool HasExited { get; private set; }

        public string LastError => "";

        public Task SendAsync(JsonElement message, CancellationToken cancel) => Written.Task;

        public void Raise(JsonElement message) => Received?.Invoke(message);

        public Task WaitForExitAsync(CancellationToken cancel = default) => Task.CompletedTask;

        public void Kill() => HasExited = true;

        public ValueTask DisposeAsync()
        {
            Kill();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task FormattingAsksForTheRangeOnlyWhenLinesAreGiven()
    {
        List<string> methods = [];
        (JvmLanguageSession session, _) = Create((method, _, _) =>
        {
            methods.Add(method);
            return Task.FromResult<JsonElement?>(Json("[]"));
        });
        string path = Path.Combine(root, "Main.java");
        Dictionary<string, object> options = new() { ["insertSpaces"] = true };

        await session.FormatAsync(path, null, null, null, null, options, CancellationToken.None);
        await session.FormatAsync(path, 1, 0, 2, 4, options, CancellationToken.None);

        Assert.Equal(["textDocument/formatting", "textDocument/rangeFormatting"], methods);
    }
}
