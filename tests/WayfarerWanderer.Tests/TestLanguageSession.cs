using System.Text.Json;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A window's language session over an in-memory transport: the real session and client, answering through
/// <paramref name="responder"/>, so tests cross the same interface production does.</summary>
internal static class TestLanguageSession
{
    public static InMemoryLanguageTransport Install(EditorWindow window, string root, string language = "java",
        Func<string, JsonElement, CancellationToken, Task<JsonElement?>>? responder = null, IEnumerable<string>? commands = null,
        bool hasSignatureHelp = true, bool hasCodeActions = true, JavaFormatterSelection? formatterChoice = null, bool ready = true,
        bool hasTypeDefinition = true, bool? hasDocumentDiagnostics = null)
    {
        InMemoryLanguageTransport transport = new() { Responder = responder };
        JvmLanguageClient client = JvmLanguageClient.Attach(transport, language, root, commands: commands,
            hasSignatureHelp: hasSignatureHelp, hasCodeActions: hasCodeActions, formatterChoice: formatterChoice, ready: ready,
            hasTypeDefinition: hasTypeDefinition, hasDocumentDiagnostics: hasDocumentDiagnostics);
        client.StatusChanged += () => WayfarerWanderer.App.Shell.UiThread.Post(window.LanguageServerChanged);
        window.LanguageSession = new JvmLanguageSession(root, EditorWindow.JdtSources, null,
            (_, _) => Task.FromResult(client),
            lang => lang == language ? client : null,
            path => window.SentSourceFor(path));
        return transport;
    }

    /// <summary>A responder answering one method with <paramref name="answer"/>, and every other with null.</summary>
    public static Func<string, JsonElement, CancellationToken, Task<JsonElement?>> For(string method, Func<JsonElement, JsonElement?> answer) =>
        (asked, request, _) => Task.FromResult(asked == method ? answer(request) : null);

    /// <summary>A responder answering each method with its answer, and every other with null.</summary>
    public static Func<string, JsonElement, CancellationToken, Task<JsonElement?>> For(
        IReadOnlyDictionary<string, Func<JsonElement, JsonElement?>> answers) =>
        (asked, request, _) => Task.FromResult(answers.TryGetValue(asked, out Func<JsonElement, JsonElement?>? answer) ? answer(request) : null);

    public static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>A Location array, one per place, for references, implementations or definitions.</summary>
    public static JsonElement Locations(params (string Path, int Line, int Column, int EndLine, int EndColumn)[] places) =>
        JsonSerializer.SerializeToElement(places.Select(place => new
        {
            uri = new Uri(place.Path).AbsoluteUri,
            range = new
            {
                start = new { line = place.Line, character = place.Column },
                end = new { line = place.EndLine, character = place.EndColumn },
            },
        }).ToArray());

    /// <summary>A one-item hierarchy array (prepare or super/subtypes), the item named at a place in a file.</summary>
    public static JsonElement HierarchyItem(string name, int kind, string path, int line, int column) =>
        JsonSerializer.SerializeToElement(new[]
        {
            new
            {
                name,
                kind,
                uri = new Uri(path).AbsoluteUri,
                range = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
            },
        });

    /// <summary>A one-edge call hierarchy array: <paramref name="property"/> ("from" for callers, "to" for callees)
    /// holds the item named at a place, with a call site there.</summary>
    public static JsonElement Calls(string property, string name, int kind, string path, int line, int column)
    {
        object item = new
        {
            name,
            kind,
            uri = new Uri(path).AbsoluteUri,
            range = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
            selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
        };
        Dictionary<string, object>[] entries =
        [
            new()
            {
                [property] = item,
                ["fromRanges"] = new[] { new { start = new { line, character = column }, end = new { line, character = column } } },
            },
        ];
        return JsonSerializer.SerializeToElement(entries);
    }
}
