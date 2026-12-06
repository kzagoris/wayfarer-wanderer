using System.Text.Json;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>The language session over an in-memory transport: the seam's test adapter carrying real protocol
/// answers, so a query crosses the same interface production does.</summary>
public sealed class JvmLanguageSessionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("wayfarer-language-session-").FullName;
    private readonly string jdtSources = Directory.CreateTempSubdirectory("wayfarer-jdt-sources-").FullName;

    public void Dispose()
    {
        try
        {
            foreach (string file in Directory.Exists(jdtSources) ? Directory.EnumerateFiles(jdtSources, "*", SearchOption.AllDirectories) : [])
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            if (Directory.Exists(jdtSources)) Directory.Delete(jdtSources, true);
            Directory.Delete(root, true);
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
