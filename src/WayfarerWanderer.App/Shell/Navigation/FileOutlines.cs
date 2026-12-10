// From Passenger 914d39e52 src/Passenger.App/Editors/MarkdownOutline.cs and Navigation/JsonOutline.cs, MIT
// (notices/Passenger/LICENSE): the Structure window's outlines of the files no language server outlines here, read whole
// as rows in one pass (Wayfarer has no Outline<T> rows nor Markdown parser of its own: a Markdown file's headings are read
// from its lines); an XML file's elements added, read as FXML's are (FxmlElements).
using Passenger.Text;
using WayfarerWanderer.App.Fxml;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>The outlines of the files no language server outlines: a Markdown file's headings, a JSON file's members and an
/// XML file's elements, each row under the one holding it, spanning its lines, in the file's order, as File Structure's rows
/// are. Read from a snapshot, off the window's thread; a file too large or with too many rows says so.</summary>
public static class FileOutlines
{
    /// <summary>The most text read for an outline.</summary>
    public const int MostCharacters = 4 * 1024 * 1024;

    /// <summary>The most rows an outline lists: the rest are cut off, said in its last row's stead.</summary>
    public const int MostRows = 5000;

    /// <summary>Whether a file's kind has an outline read here, by its name.</summary>
    public static bool Outlines(string path) => KindOf(path) is not null;

    /// <summary>What kind of outline a file has, by its name: "markdown", "json" or "xml"; null for none of them.</summary>
    public static string? KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".md" or ".markdown" => "markdown",
        ".json" or ".jsonc" => "json",
        ".xml" or ".xsd" or ".xsl" or ".xslt" or ".svg" or ".pom" or ".fxml" or ".form" or ".iml" or ".plist" or ".xhtml" => "xml",
        _ => null,
    };

    /// <summary>The outline of a file's text by its kind (<see cref="KindOf"/>), or null for a kind with none.</summary>
    public static IReadOnlyList<SymbolRow>? Of(TextSnapshot text, string path, CancellationToken cancel = default) => KindOf(path) switch
    {
        "markdown" => Markdown(text, path, cancel),
        "json" => Json(text, path, cancel),
        "xml" => Xml(text, path, cancel),
        _ => null,
    };

    /// <summary>A Markdown text's headings, ATX (<c>## Name</c>) and setext (a line underlined with <c>===</c> or <c>---</c>),
    /// none inside a fenced code block: each under the nearest heading of a higher level before it, spanning its lines up to
    /// the next heading of its level or higher, named by its words without the marks around them.</summary>
    public static IReadOnlyList<SymbolRow> Markdown(TextSnapshot text, string path, CancellationToken cancel = default)
    {
        List<(int Level, string Name, TextPosition At)> headings = [];
        string? fence = null;
        string? previous = null;
        int lines = text.LineCount;
        for (int line = 0; line < lines; line++)
        {
            if ((line & 1023) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }
            string read = text.GetLineText(line);
            string trimmed = read.TrimStart(' ');
            int indent = read.Length - trimmed.Length;
            if (fence is not null)
            {
                // A fence in a list item or a quote closes indented as its item's text is, or after the quote's mark.
                string closer = Unquoted(read).Trim();
                if (closer.StartsWith(fence, StringComparison.Ordinal) && closer.Trim(fence[0]).Length == 0)
                {
                    fence = null;
                }
                previous = null;
                continue;
            }
            if (Opener(read) is { } opened)
            {
                fence = opened;
                previous = null;
                continue;
            }
            if (indent < 4 && Atx(trimmed) is { } atx)
            {
                if (atx.Words.Length > 0)
                {
                    headings.Add((atx.Level, atx.Words, new TextPosition(line, indent + atx.Start)));
                }
                previous = null;
                continue;
            }
            // A line of = or - under a line of words makes that line a heading.
            if (previous is not null && indent < 4 && trimmed.TrimEnd() is { Length: > 0 } rule && (rule.All(c => c == '=') || rule.All(c => c == '-')))
            {
                string words = Plain(previous.Trim());
                if (words.Length > 0)
                {
                    headings.Add((rule[0] == '=' ? 1 : 2, words, new TextPosition(line - 1, previous.Length - previous.TrimStart(' ').Length)));
                }
                previous = null;
                continue;
            }
            previous = trimmed.Trim().Length == 0 || indent >= 4 ? null : read;
        }
        List<SymbolRow> rows = [];
        List<int> open = [];
        for (int i = 0; i < headings.Count && rows.Count < MostRows; i++)
        {
            (int level, string name, TextPosition at) = headings[i];
            while (open.Count > 0 && headings[open[^1]].Level >= level)
            {
                open.RemoveAt(open.Count - 1);
            }
            int end = lines - 1;
            for (int next = i + 1; next < headings.Count; next++)
            {
                if (headings[next].Level <= level)
                {
                    end = Math.Max(at.Line, headings[next].At.Line - 1);
                    break;
                }
            }
            rows.Add(new SymbolRow(name, null, LineOf(at), SymbolKind.String, path, at, open.Count, end));
            open.Add(i);
        }
        return rows;
    }

    /// <summary>The run of backticks or tildes a line opens a fenced code block with, after any indentation, quote marks and
    /// list item markers (<c>- ```</c>, <c>1. ~~~</c>); null for a line that opens none.</summary>
    private static string? Opener(string line)
    {
        string rest = Unquoted(line).TrimStart();
        // A list item's marker, then its text.
        int marker = rest.Length > 1 && rest[0] is '-' or '*' or '+' && rest[1] is ' ' or '\t' ? 1
            : rest.TakeWhile(char.IsAsciiDigit).Count() is int digits and > 0 and < 10 && digits + 1 < rest.Length
                && rest[digits] is '.' or ')' && rest[digits + 1] is ' ' or '\t' ? digits + 1 : 0;
        rest = rest[marker..].TrimStart();
        if (!rest.StartsWith("```", StringComparison.Ordinal) && !rest.StartsWith("~~~", StringComparison.Ordinal))
        {
            return null;
        }
        char mark = rest[0];
        string run = new(mark, rest.Length - rest.TrimStart(mark).Length);
        // A backtick fence's words after it hold no backtick.
        return mark == '`' && rest[run.Length..].Contains('`', StringComparison.Ordinal) ? null : run;
    }

    /// <summary>A line without the quote marks (<c>&gt;</c>) it begins with.</summary>
    private static string Unquoted(string line)
    {
        string rest = line.TrimStart();
        while (rest.StartsWith('>'))
        {
            rest = rest[1..].TrimStart();
        }
        return rest;
    }

    /// <summary>A row's line as File Structure's rows say it, from one.</summary>
    private static string LineOf(TextPosition at) => (at.Line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>An ATX heading's level, where its words begin in the line and its words, or null for a line that is none.</summary>
    private static (int Level, int Start, string Words)? Atx(string trimmed)
    {
        int level = 0;
        while (level < trimmed.Length && trimmed[level] == '#')
        {
            level++;
        }
        if (level is 0 or > 6 || (level < trimmed.Length && trimmed[level] is not (' ' or '\t')))
        {
            return null;
        }
        string rest = trimmed[level..].Trim();
        // A closing run of #s, after a space, is no part of the words.
        string closed = rest.TrimEnd('#');
        if (closed.Length < rest.Length && (closed.Length == 0 || closed[^1] is ' ' or '\t'))
        {
            rest = closed.TrimEnd();
        }
        int start = level + (trimmed.Length > level ? trimmed[level..].Length - trimmed[level..].TrimStart().Length : 0);
        return (level, start, Plain(rest));
    }

    /// <summary>A heading's words as a person reads them: emphasis, code marks and a link's address taken off.</summary>
    private static string Plain(string words)
    {
        System.Text.StringBuilder plain = new(words.Length);
        for (int i = 0; i < words.Length; i++)
        {
            char c = words[i];
            if (c is '*' or '_' or '`')
            {
                continue;
            }
            if (c == ']' && i + 1 < words.Length && words[i + 1] == '(' && words.IndexOf(')', i + 1) is int close and > 0)
            {
                i = close;
                continue;
            }
            if (c == '[' || (c == '!' && i + 1 < words.Length && words[i + 1] == '['))
            {
                continue;
            }
            plain.Append(c);
        }
        return plain.ToString().Trim();
    }

    /// <summary>A JSON text's members, each object's and array's under it (a property by its key, an item by its index), a
    /// scalar's value after its name, kinded as a JSON language server kinds them.</summary>
    public static IReadOnlyList<SymbolRow> Json(TextSnapshot text, string path, CancellationToken cancel = default)
    {
        List<SymbolRow> rows = [];
        if (text.Length > MostCharacters)
        {
            return rows;
        }
        Add(null, 0);
        return rows;

        void Add(int? container, int depth)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (JsonMember member in JsonPath.In(text, container))
            {
                if (rows.Count >= MostRows)
                {
                    return;
                }
                TextPosition at = text.GetPosition(member.Start);
                TextPosition? last = member.End >= 0 ? text.GetPosition(Math.Min(member.End, text.Length)) : null;
                string? detail = member.Detail is { } said && said != member.Name ? $": {said}" : null;
                rows.Add(new SymbolRow(member.Name, detail, LineOf(at), JsonKindOf(member.Kind), path, at, depth, last?.Line)
                {
                    Start = last is null ? null : at,
                    End = last,
                });
                if (member.HoldsMembers && depth < 64)
                {
                    Add(member.Start, depth + 1);
                }
            }
        }
    }

    /// <summary>A value's kind as the JSON server gives its symbol.</summary>
    private static SymbolKind JsonKindOf(JsonKind kind) => kind switch
    {
        JsonKind.Object => SymbolKind.Module,
        JsonKind.Array => SymbolKind.Array,
        JsonKind.String => SymbolKind.String,
        JsonKind.Number => SymbolKind.Number,
        JsonKind.Boolean => SymbolKind.Boolean,
        _ => SymbolKind.Variable,
    };

    /// <summary>An XML text's elements, each under the one holding it: an element named by its tag, with its id or name
    /// after it where it has one (<c>fx:id</c>, <c>id</c>, <c>name</c>), else its text where it holds only a short text
    /// (a POM's <c>&lt;artifactId&gt;app&lt;/artifactId&gt;</c>).</summary>
    public static IReadOnlyList<SymbolRow> Xml(TextSnapshot text, string path, CancellationToken cancel = default)
    {
        List<SymbolRow> rows = [];
        if (text.Length > MostCharacters)
        {
            return rows;
        }
        string whole = text.ToString();
        cancel.ThrowIfCancellationRequested();
        IReadOnlyList<FxmlElement> elements = FxmlElements.Scan(whole);
        cancel.ThrowIfCancellationRequested();
        bool[] holds = new bool[elements.Count];
        foreach (FxmlElement element in elements)
        {
            if (element.Parent >= 0)
            {
                holds[element.Parent] = true;
            }
        }
        for (int i = 0; i < elements.Count && rows.Count < MostRows; i++)
        {
            FxmlElement element = elements[i];
            TextPosition at = text.GetPosition(element.NameStart);
            int endLine = text.GetPosition(Math.Max(element.Start, Math.Min(text.Length, element.End) - 1)).Line;
            string? named = element.Attribute("fx:id") ?? element.Attribute("id") ?? element.Attribute("android:id") ?? element.Attribute("name");
            string? detail = named is { Length: > 0 } ? named : holds[i] || element.SelfClosing ? null : LeafText(whole, element);
            rows.Add(new SymbolRow(element.Name, detail, LineOf(at), SymbolKind.Object, path, at, element.Depth, endLine)
            {
                Start = text.GetPosition(element.Start),
                End = text.GetPosition(Math.Min(text.Length, element.End)),
            });
        }
        return rows;
    }

    /// <summary>The text an element holds alone, trimmed, where it is short and on one line; null otherwise.</summary>
    private static string? LeafText(string whole, FxmlElement element)
    {
        int from = element.StartTagEnd;
        int to = element.EndTagStart >= from ? element.EndTagStart : element.End;
        if (to <= from || to - from > 120)
        {
            return null;
        }
        string inner = whole[from..to].Trim();
        return inner.Length is > 0 and <= 60 && !inner.Contains('\n', StringComparison.Ordinal) && !inner.Contains('<', StringComparison.Ordinal) ? inner : null;
    }
}
