using System.Text.Json;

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
