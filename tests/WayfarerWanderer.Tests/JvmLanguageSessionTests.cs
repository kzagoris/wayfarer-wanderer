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
