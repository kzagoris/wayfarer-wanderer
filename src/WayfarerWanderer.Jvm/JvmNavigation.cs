using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>One source location returned by an LSP navigation request (<c>textDocument/references</c>,
/// <c>textDocument/implementation</c>, <c>textDocument/definition</c>): 0-based line and column.</summary>
public sealed record JvmLocation(string Uri, string? LocalPath, int Line, int Column, int EndLine, int EndColumn);

/// <summary>One type or call hierarchy node returned by <c>textDocument/prepareTypeHierarchy</c>,
/// <c>typeHierarchy/supertypes|subtypes</c>, or <c>textDocument/prepareCallHierarchy</c>.</summary>
public sealed record JvmHierarchyItem(
    string Name,
    int Kind,
    string? Detail,
    string Uri,
    string? LocalPath,
    int Line,
    int Column,
    int EndLine,
    int EndColumn,
    JsonElement Raw)
{
    public string KindName => JvmNavigation.SymbolKindName(Kind);
}

/// <summary>One incoming or outgoing call hierarchy edge: the caller/callee item and each 0-based call-site position.</summary>
public sealed record JvmCallItem(JvmHierarchyItem Item, IReadOnlyList<(int Line, int Column)> Ranges);

/// <summary>One stretch a language server says folds (<c>textDocument/foldingRange</c>): where it begins and ends (0-based
/// lines and columns, the end column null where the server gives only whole lines), and what it holds when the server says
/// (<c>comment</c>, <c>imports</c> or <c>region</c>).</summary>
public sealed record JvmFoldingRange(int StartLine, int? StartCharacter, int EndLine, int? EndCharacter, string? Kind);

/// <summary>One place a language server highlights a symbol's use in its file (<c>textDocument/documentHighlight</c>):
/// 0-based lines and columns, and its <c>DocumentHighlightKind</c> (1 Text, 2 Read, 3 Write).</summary>
public sealed record JvmDocumentHighlight(int StartLine, int StartColumn, int EndLine, int EndColumn, int Kind)
{
    /// <summary>Whether the server marks this use as a write (<c>kind == 3</c>).</summary>
    public bool IsWrite => Kind == 3;
}

/// <summary>One range in a language server's selection-range chain (<c>textDocument/selectionRange</c>): 0-based
/// lines and columns, each range's parent the next wider one, null at the widest.</summary>
public sealed record JvmSelectionRange(int StartLine, int StartColumn, int EndLine, int EndColumn, JvmSelectionRange? Parent);

/// <summary>Parses LSP navigation, type hierarchy and call hierarchy responses from JDT LS and kotlin-lsp.</summary>
public static class JvmNavigation
{
    /// <summary>Parses a <c>Location</c>, <c>Location[]</c> or <c>LocationLink[]</c> JSON response.</summary>
    public static IReadOnlyList<JvmLocation> ParseLocations(JsonElement answer)
    {
        List<JsonElement> places = answer.ValueKind switch
        {
            JsonValueKind.Array => [.. answer.EnumerateArray()],
            JsonValueKind.Object => [answer],
            _ => [],
        };
        List<JvmLocation> found = [];
        foreach (JsonElement place in places)
        {
            if (place.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            string? uri = String(place, "targetUri") ?? String(place, "uri");
            JsonElement range = Object(place, "targetSelectionRange") ?? Object(place, "range") ?? default;
            if (uri is null || range.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            if (!TryReadRange(range, out int line, out int col, out int endLine, out int endCol))
            {
                continue;
            }
            found.Add(new JvmLocation(uri, LocalPathOf(uri), line, col, endLine, endCol));
        }
        return found;
    }

    /// <summary>The references that are not the declaration itself, for a server that still includes the
    /// declaration among its references though <c>includeDeclaration: false</c> was sent. A reference is
    /// the declaration on an exact same-line identifier match; on a zero-width definition point, the
    /// identifier token holding the point; and where a definition is a whole declaration (its header, or
    /// a whole single-line method), only the first contained reference on its first line that stands
    /// before any body/initializer delimiter (<c>{</c>, <c>=&gt;</c>, <c>=</c>, <c>;</c>) when line text is
    /// known — never a recursive call inside its body. Order and repeats of the rest stand as given.</summary>
    public static IReadOnlyList<JvmLocation> ExcludeDeclaration(
        IReadOnlyList<JvmLocation> references,
        IReadOnlyList<JvmLocation> definitions,
        Func<string, int, string?>? lineTextOf = null)
    {
        if (definitions.Count == 0)
        {
            return references;
        }
        bool[] headerTaken = new bool[definitions.Count];
        List<JvmLocation> kept = [];
        foreach (JvmLocation reference in references)
        {
            bool isDeclaration = false;
            for (int i = 0; i < definitions.Count && !isDeclaration; i++)
            {
                JvmLocation definition = definitions[i];
                if (PlaceOf(reference) != PlaceOf(definition))
                {
                    continue;
                }
                if (reference.Line == definition.Line && reference.EndLine == definition.EndLine
                    && reference.Column == definition.Column && reference.EndColumn == definition.EndColumn)
                {
                    isDeclaration = true;
                }
                else if (definition.Line == definition.EndLine && definition.Column == definition.EndColumn
                    && reference.Line == definition.Line && reference.EndLine == definition.Line
                    && definition.Column >= reference.Column && definition.Column <= reference.EndColumn)
                {
                    isDeclaration = true;
                }
                else if (!headerTaken[i] && IsDeclarationHeader(reference, definition, lineTextOf))
                {
                    headerTaken[i] = true;
                    isDeclaration = true;
                }
            }
            if (!isDeclaration)
            {
                kept.Add(reference);
            }
        }
        return kept;
    }

    /// <summary>Whether a reference sits where a whole-declaration definition's header name stands: on the
    /// definition's first line, at or after where the definition starts, inside its range where it is one
    /// line, and — where line text is available — before any body or initializer delimiter (<c>{</c>,
    /// <c>=&gt;</c>, <c>=</c>, <c>;</c>) so a recursive call in <c>void f() { f(); }</c> is never dropped
    /// even when the server already honored <c>includeDeclaration: false</c>.</summary>
    private static bool IsDeclarationHeader(JvmLocation reference, JvmLocation definition, Func<string, int, string?>? lineTextOf)
    {
        if (reference.Line != definition.Line || reference.EndLine != definition.Line
            || reference.Column < definition.Column)
        {
            return false;
        }
        if (definition.EndLine == definition.Line && reference.EndColumn > definition.EndColumn)
        {
            return false;
        }
        string? line = lineTextOf?.Invoke(definition.LocalPath ?? definition.Uri, definition.Line)
            ?? TryReadLine(definition.LocalPath, definition.Line);
        if (line is not null)
        {
            int from = Math.Clamp(definition.Column, 0, line.Length);
            int to = Math.Clamp(reference.Column, from, line.Length);
            ReadOnlySpan<char> before = line.AsSpan(from, to - from);
            if (before.IndexOfAny('{', '=', ';') >= 0)
            {
                return false;
            }
        }
        return true;
    }

    private static string? TryReadLine(string? path, int line)
    {
        if (string.IsNullOrEmpty(path) || line < 0 || !File.Exists(path))
        {
            return null;
        }
        try
        {
            using StreamReader reader = File.OpenText(path);
            for (int current = 0; reader.ReadLine() is { } text; current++)
            {
                if (current == line)
                {
                    return text;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>A location's place for telling it from another: its file on disk where it has one, else its URI.</summary>
    private static string PlaceOf(JvmLocation location)
    {
        string? local = location.LocalPath ?? LocalPathOf(location.Uri);
        return local is not null ? PathNames.Canonical(local) : location.Uri;
    }

    /// <summary>Parses a <c>TypeHierarchyItem[]</c> or <c>CallHierarchyItem[]</c> response.</summary>
    public static IReadOnlyList<JvmHierarchyItem> ParseHierarchyItems(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        List<JvmHierarchyItem> found = [];
        foreach (JsonElement item in answer.EnumerateArray())
        {
            if (ParseHierarchyItem(item) is { } parsed)
            {
                found.Add(parsed);
            }
        }
        return found;
    }

    public static JvmHierarchyItem? ParseHierarchyItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        string? name = String(item, "name");
        string? uri = String(item, "uri");
        if (name is null || uri is null)
        {
            return null;
        }
        int kind = item.TryGetProperty("kind", out JsonElement k) && k.TryGetInt32(out int kindValue) ? kindValue : 0;
        string? detail = String(item, "detail");
        JsonElement range = Object(item, "selectionRange") ?? Object(item, "range") ?? default;
        if (range.ValueKind != JsonValueKind.Object || !TryReadRange(range, out int line, out int col, out int endLine, out int endCol))
        {
            return null;
        }
        return new JvmHierarchyItem(name, kind, detail, uri, LocalPathOf(uri), line, col, endLine, endCol, item.Clone());
    }

    /// <summary>Parses <c>callHierarchy/incomingCalls</c> (<c>from</c> + <c>fromRanges</c>) or
    /// <c>callHierarchy/outgoingCalls</c> (<c>to</c> + <c>fromRanges</c>).</summary>
    public static IReadOnlyList<JvmCallItem> ParseCallItems(JsonElement answer, bool incoming)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        string property = incoming ? "from" : "to";
        List<JvmCallItem> found = [];
        foreach (JsonElement entry in answer.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty(property, out JsonElement target)
                || ParseHierarchyItem(target) is not { } item)
            {
                continue;
            }
            List<(int Line, int Column)> ranges = [];
            if (entry.TryGetProperty("fromRanges", out JsonElement rawRanges) && rawRanges.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement range in rawRanges.EnumerateArray())
                {
                    if (TryReadRange(range, out int line, out int col, out _, out _))
                    {
                        ranges.Add((line, col));
                    }
                }
            }
            found.Add(new JvmCallItem(item, ranges));
        }
        return found;
    }

    /// <summary>Maps an LSP <c>SymbolKind</c> integer to the readable name Wayfarer uses.</summary>
    public static string SymbolKindName(int kind) => kind switch
    {
        1 => "file",
        2 => "module",
        3 => "namespace",
        4 => "package",
        5 => "class",
        6 => "method",
        7 => "property",
        8 => "field",
        9 => "constructor",
        10 => "enum",
        11 => "interface",
        12 => "function",
        13 => "variable",
        14 => "constant",
        15 => "string",
        16 => "number",
        17 => "boolean",
        18 => "array",
        19 => "object",
        20 => "key",
        21 => "null",
        22 => "enum constant",
        23 => "struct",
        24 => "event",
        25 => "operator",
        26 => "type parameter",
        _ => "symbol",
    };

    /// <summary>Parses a <c>FoldingRange[]</c> response (<c>textDocument/foldingRange</c>), or none where it is not one.</summary>
    public static IReadOnlyList<JvmFoldingRange> ParseFoldingRanges(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        List<JvmFoldingRange> found = [];
        foreach (JsonElement item in answer.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !Number(item, "startLine", out int startLine) || !Number(item, "endLine", out int endLine))
            {
                continue;
            }
            found.Add(new JvmFoldingRange(startLine,
                Number(item, "startCharacter", out int startCharacter) ? startCharacter : null,
                endLine,
                Number(item, "endCharacter", out int endCharacter) ? endCharacter : null,
                String(item, "kind")));
        }
        return found;

        static bool Number(JsonElement owner, string property, out int value)
        {
            value = 0;
            return owner.TryGetProperty(property, out JsonElement number) && number.ValueKind == JsonValueKind.Number
                && number.TryGetInt32(out value) && value >= 0;
        }
    }

    /// <summary>Parses a <c>DocumentHighlight[]</c> response, each highlight's kind kept (1 Text, 2 Read, 3 Write).</summary>
    public static IReadOnlyList<JvmDocumentHighlight> ParseDocumentHighlights(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        List<JvmDocumentHighlight> found = [];
        foreach (JsonElement item in answer.EnumerateArray())
        {
            JsonElement range = Object(item, "range") ?? default;
            if (range.ValueKind != JsonValueKind.Object
                || !TryReadRange(range, out int line, out int col, out int endLine, out int endCol))
            {
                continue;
            }
            int kind = item.TryGetProperty("kind", out JsonElement k) && k.TryGetInt32(out int value) ? value : 1;
            found.Add(new JvmDocumentHighlight(line, col, endLine, endCol, kind));
        }
        return found;
    }

    /// <summary>Parses a <c>SelectionRange[]</c> response: one nested chain per position asked for, in order, null
    /// where an entry is no range.</summary>
    public static IReadOnlyList<JvmSelectionRange?> ParseSelectionRanges(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        List<JvmSelectionRange?> found = [];
        foreach (JsonElement item in answer.EnumerateArray())
        {
            found.Add(ParseSelectionRange(item));
        }
        return found;
    }

    /// <summary>One <c>SelectionRange</c> and its parent chain, or null where it is not a range.</summary>
    public static JvmSelectionRange? ParseSelectionRange(JsonElement item)
    {
        JsonElement range = Object(item, "range") ?? default;
        if (range.ValueKind != JsonValueKind.Object
            || !TryReadRange(range, out int line, out int col, out int endLine, out int endCol))
        {
            return null;
        }
        JvmSelectionRange? parent = Object(item, "parent") is { } nested ? ParseSelectionRange(nested) : null;
        return new JvmSelectionRange(line, col, endLine, endCol, parent);
    }

    private static bool TryReadRange(JsonElement range, out int line, out int col, out int endLine, out int endCol)
    {
        line = col = endLine = endCol = 0;
        if (range.ValueKind != JsonValueKind.Object
            || !range.TryGetProperty("start", out JsonElement start) || start.ValueKind != JsonValueKind.Object
            || !start.TryGetProperty("line", out JsonElement sl) || !sl.TryGetInt32(out line) || line < 0
            || !start.TryGetProperty("character", out JsonElement sc) || !sc.TryGetInt32(out col) || col < 0)
        {
            return false;
        }
        if (range.TryGetProperty("end", out JsonElement end) && end.ValueKind == JsonValueKind.Object
            && end.TryGetProperty("line", out JsonElement el) && el.TryGetInt32(out endLine) && endLine >= 0
            && end.TryGetProperty("character", out JsonElement ec) && ec.TryGetInt32(out endCol) && endCol >= 0)
        {
            return true;
        }
        endLine = line;
        endCol = col;
        return true;
    }

    private static string? LocalPathOf(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.IsFile ? parsed.LocalPath : null;

    private static string? String(JsonElement owner, string property) =>
        owner.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
        && value.GetString() is { Length: > 0 } text ? text : null;

    private static JsonElement? Object(JsonElement owner, string property) =>
        owner.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Object ? value : null;
}
