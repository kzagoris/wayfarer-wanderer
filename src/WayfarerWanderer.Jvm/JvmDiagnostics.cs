using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>LSP diagnostic severity levels (<c>DiagnosticSeverity</c>).</summary>
public enum JvmDiagnosticSeverity
{
    Error = 1,
    Warning = 2,
    Information = 3,
    Hint = 4,
}

/// <summary>One diagnostic published by a Java or Kotlin language server for a workspace file; <see cref="Data"/> is what
/// the server attached to it for later asks (its JSON), handed back when asking how to fix it.</summary>
public sealed record JvmDiagnostic(
    string Path,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    JvmDiagnosticSeverity Severity,
    string Message,
    string? Code = null,
    string? Source = null,
    bool Unnecessary = false,
    string? Data = null)
{
    /// <summary>Parses a <c>textDocument/publishDiagnostics</c> params object into a local file path, the version of the
    /// file's text they were found in (null where the server does not say), and its diagnostics.</summary>
    public static (string Path, int? Version, IReadOnlyList<JvmDiagnostic> Diagnostics)? ParseNotification(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("uri", out JsonElement uriElement)
            || uriElement.GetString() is not { Length: > 0 } rawUri
            || !Uri.TryCreate(rawUri, UriKind.Absolute, out Uri? uri)
            || !uri.IsFile)
        {
            return null;
        }
        string path = PathNames.Canonical(uri.LocalPath);
        int? version = parameters.TryGetProperty("version", out JsonElement versionElement)
            && versionElement.ValueKind == JsonValueKind.Number && versionElement.TryGetInt32(out int number) ? number : null;
        if (!parameters.TryGetProperty("diagnostics", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
        {
            return (path, version, []);
        }
        return (path, version, ParseItems(path, items));
    }

    /// <summary>Parses a <c>textDocument/diagnostic</c> report (<c>kind: "full"</c>, <c>items: [...]</c>) for
    /// <paramref name="path"/>; returns null for an <c>"unchanged"</c> report or a non-object answer.</summary>
    public static IReadOnlyList<JvmDiagnostic>? ParseDocumentReport(string path, JsonElement report)
    {
        if (report.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (report.TryGetProperty("kind", out JsonElement kind) && kind.ValueKind == JsonValueKind.String
            && string.Equals(kind.GetString(), "unchanged", StringComparison.Ordinal))
        {
            return null;
        }
        if (!report.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return ParseItems(PathNames.Canonical(path), items);
    }

    private static List<JvmDiagnostic> ParseItems(string path, JsonElement items)
    {
        List<JvmDiagnostic> list = [];
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("range", out JsonElement range)
                || !range.TryGetProperty("start", out JsonElement start)
                || !range.TryGetProperty("end", out JsonElement end)
                || !item.TryGetProperty("message", out JsonElement msgElement))
            {
                continue;
            }
            string message = msgElement.ValueKind == JsonValueKind.String ? msgElement.GetString() ?? string.Empty : msgElement.ToString();
            int startLine = start.TryGetProperty("line", out JsonElement sl) && sl.TryGetInt32(out int slv) ? Math.Max(0, slv) : 0;
            int startCol = start.TryGetProperty("character", out JsonElement sc) && sc.TryGetInt32(out int scv) ? Math.Max(0, scv) : 0;
            int endLine = end.TryGetProperty("line", out JsonElement el) && el.TryGetInt32(out int elv) ? Math.Max(startLine, elv) : startLine;
            int endCol = end.TryGetProperty("character", out JsonElement ec) && ec.TryGetInt32(out int ecv) ? Math.Max(0, ecv) : startCol;
            JvmDiagnosticSeverity severity = item.TryGetProperty("severity", out JsonElement sev) && sev.TryGetInt32(out int sv) && sv is >= 1 and <= 4
                ? (JvmDiagnosticSeverity)sv
                : JvmDiagnosticSeverity.Error;
            string? code = null;
            if (item.TryGetProperty("code", out JsonElement codeEl))
            {
                code = codeEl.ValueKind switch
                {
                    JsonValueKind.String => codeEl.GetString(),
                    JsonValueKind.Number => codeEl.ToString(),
                    _ => null,
                };
            }
            string? source = item.TryGetProperty("source", out JsonElement srcEl) && srcEl.ValueKind == JsonValueKind.String ? srcEl.GetString() : null;
            bool unnecessary = item.TryGetProperty("tags", out JsonElement tags) && tags.ValueKind == JsonValueKind.Array
                && tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.Number && tag.GetInt32() == 1);
            string? data = item.TryGetProperty("data", out JsonElement dataEl) && dataEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                ? dataEl.GetRawText() : null;
            list.Add(new JvmDiagnostic(path, startLine, startCol, endLine, endCol, severity, message, code, source, unnecessary, data));
        }
        return list;
    }
}
