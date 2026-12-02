using Passenger.Text;

namespace WayfarerWanderer.App.Fxml;

/// <summary>An attribute of an FXML start tag: its name as written (<c>fx:id</c>), its value without the quotes and
/// where its name starts; where its value starts inside the quotes (-1 for an attribute given none) and where the
/// attribute ends, past its closing quote.</summary>
public sealed record FxmlAttribute(string Name, string Value, int Start, int ValueStart = -1, int End = -1);

/// <summary>An element of an FXML text: its name as written, where its start tag begins (<c>&lt;</c>), where its name
/// begins (where the previewer's boxes point), where its start tag ends and where the element ends (past its end tag, or
/// the text's end for one not closed yet), its depth among the elements and its parent's index (-1 at the top), with its
/// start tag's attributes.</summary>
public sealed record FxmlElement(string Name, int Start, int NameStart, int StartTagEnd, int End, int Depth, int Parent, IReadOnlyList<FxmlAttribute> Attributes)
{
    /// <summary>Whether its start tag closes it (<c>&lt;VBox/&gt;</c>).</summary>
    public bool SelfClosing { get; init; }

    /// <summary>Where its end tag begins (<c>&lt;/</c>): its <see cref="End"/> for one self-closing, closed by an outer
    /// end tag or not closed yet.</summary>
    public int EndTagStart { get; init; } = -1;

    /// <summary>Its <c>fx:id</c>, or null.</summary>
    public string? Id => Attribute("fx:id");

    /// <summary>Its name and <c>fx:id</c> as the navigation bar shows them: <c>Button#convertBtn</c>.</summary>
    public string Label => Id is { Length: > 0 } id ? $"{Name}#{id}" : Name;

    /// <summary>Its start tag.</summary>
    public TextRange StartTag => TextRange.FromBounds(Start, StartTagEnd);

    /// <summary>The whole element, its start tag to its end tag.</summary>
    public TextRange Whole => TextRange.FromBounds(Start, End);

    /// <summary>Whether it makes an object (<c>&lt;Button&gt;</c>, <c>&lt;fx:include&gt;</c>), not one of its parent's
    /// properties (<c>&lt;padding&gt;</c>, <c>&lt;children&gt;</c>): a class name's last part starts in upper case.</summary>
    public bool IsInstance
    {
        get
        {
            if (Name is "fx:include" or "fx:root" or "fx:reference" or "fx:copy")
            {
                return true;
            }
            if (Name.Contains(':', StringComparison.Ordinal))
            {
                return false;
            }
            string last = Name[(Name.LastIndexOf('.') + 1)..];
            return last.Length > 0 && char.IsUpper(last[0]);
        }
    }

    /// <summary>An attribute's value by its name as written, or null.</summary>
    public string? Attribute(string name) => Attributes.FirstOrDefault(a => a.Name == name)?.Value;
}

/// <summary>An FXML text's elements, read as XML is written though the text be half typed: comments, processing
/// instructions (<c>&lt;?import?&gt;</c>), CDATA and a DOCTYPE passed over, an element left open ending where the text
/// does, and an end tag that closes none passed over.</summary>
public static class FxmlElements
{
    /// <summary>The elements in the text's order, parents before their children.</summary>
    public static IReadOnlyList<FxmlElement> Scan(string text)
    {
        List<FxmlElement> elements = [];
        List<int> open = [];
        int at = 0;
        while ((at = text.IndexOf('<', at)) >= 0)
        {
            if (Starts(text, at, "<!--"))
            {
                at = Past(text, at + 4, "-->");
            }
            else if (Starts(text, at, "<![CDATA["))
            {
                at = Past(text, at + 9, "]]>");
            }
            else if (Starts(text, at, "<?"))
            {
                at = Past(text, at + 2, "?>");
            }
            else if (Starts(text, at, "<!"))
            {
                at = Past(text, at + 2, ">");
            }
            else if (Starts(text, at, "</"))
            {
                int nameEnd = NameEnd(text, at + 2);
                string name = text[(at + 2)..nameEnd];
                int end = Past(text, nameEnd, ">");
                // The innermost open element of that name closes, with those left open inside it.
                int which = open.FindLastIndex(index => elements[index].Name == name);
                if (which >= 0)
                {
                    for (int i = open.Count - 1; i >= which; i--)
                    {
                        elements[open[i]] = elements[open[i]] with { End = i == which ? end : at, EndTagStart = at };
                    }
                    open.RemoveRange(which, open.Count - which);
                }
                at = end;
            }
            else
            {
                int nameStart = at + 1;
                int nameEnd = NameEnd(text, nameStart);
                if (nameEnd == nameStart)
                {
                    at++;
                    continue;
                }
                (int tagEnd, bool empty, List<FxmlAttribute> attributes) = StartTag(text, nameEnd);
                int index = elements.Count;
                elements.Add(new FxmlElement(text[nameStart..nameEnd], at, nameStart, tagEnd, empty ? tagEnd : text.Length, open.Count,
                    open.Count > 0 ? open[^1] : -1, attributes) { SelfClosing = empty, EndTagStart = empty ? tagEnd : text.Length });
                if (!empty)
                {
                    open.Add(index);
                }
                at = tagEnd;
            }
        }
        return elements;
    }

    /// <summary>The deepest element whose range holds an offset (its start tag's first character to its end), or -1.</summary>
    public static int Innermost(IReadOnlyList<FxmlElement> elements, int offset, Func<FxmlElement, bool>? which = null)
    {
        int found = -1;
        for (int i = 0; i < elements.Count; i++)
        {
            FxmlElement element = elements[i];
            if (element.Start <= offset && offset < Math.Max(element.End, element.Start + 1) && (which is null || which(element)))
            {
                found = i;
            }
        }
        return found;
    }

    /// <summary>The elements that make objects, as the navigation bar's outline: each under the nearest such element
    /// holding it, at the line (from zero) its name is on, spanning the lines to its end.</summary>
    public static IReadOnlyList<(FxmlElement Element, int Depth)> Instances(IReadOnlyList<FxmlElement> elements)
    {
        List<(FxmlElement, int)> rows = [];
        int[] depth = new int[elements.Count];
        for (int i = 0; i < elements.Count; i++)
        {
            int parent = elements[i].Parent;
            while (parent >= 0 && !elements[parent].IsInstance)
            {
                parent = elements[parent].Parent;
            }
            depth[i] = parent < 0 ? 0 : depth[parent] + 1;
            if (elements[i].IsInstance)
            {
                rows.Add((elements[i], depth[i]));
            }
            else
            {
                // A property element stands at its object's depth, so the objects inside it are its object's children.
                depth[i] = parent < 0 ? -1 : depth[parent];
            }
        }
        return rows;
    }

    private static bool Starts(string text, int at, string with) => string.CompareOrdinal(text, at, with, 0, with.Length) == 0;

    /// <summary>Past the next <paramref name="end"/> from an offset, or the text's end where none follows.</summary>
    private static int Past(string text, int from, string end)
    {
        int found = text.IndexOf(end, from, StringComparison.Ordinal);
        return found < 0 ? text.Length : found + end.Length;
    }

    private static int NameEnd(string text, int from)
    {
        int at = from;
        while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('>' or '/' or '<' or '=' or '"' or '\''))
        {
            at++;
        }
        return at;
    }

    /// <summary>A start tag's attributes from past its name, and where it ends: past its <c>&gt;</c>, else where the next
    /// tag begins or the text ends, for one half typed.</summary>
    private static (int End, bool Empty, List<FxmlAttribute> Attributes) StartTag(string text, int from)
    {
        List<FxmlAttribute> attributes = [];
        int at = from;
        while (at < text.Length)
        {
            char c = text[at];
            if (char.IsWhiteSpace(c))
            {
                at++;
            }
            else if (c == '>')
            {
                return (at + 1, false, attributes);
            }
            else if (c == '/' && at + 1 < text.Length && text[at + 1] == '>')
            {
                return (at + 2, true, attributes);
            }
            else if (c == '<')
            {
                return (at, false, attributes);
            }
            else
            {
                int nameEnd = NameEnd(text, at);
                if (nameEnd == at)
                {
                    at++;
                    continue;
                }
                string name = text[at..nameEnd];
                int start = at;
                int attributeEnd = nameEnd;
                at = nameEnd;
                while (at < text.Length && char.IsWhiteSpace(text[at]))
                {
                    at++;
                }
                string value = string.Empty;
                int valueStart = -1;
                if (at < text.Length && text[at] == '=')
                {
                    at++;
                    while (at < text.Length && char.IsWhiteSpace(text[at]))
                    {
                        at++;
                    }
                    if (at < text.Length && text[at] is '"' or '\'')
                    {
                        char quote = text[at];
                        int close = text.IndexOf(quote, at + 1);
                        int valueEnd = close < 0 ? text.Length : close;
                        value = text[(at + 1)..valueEnd];
                        valueStart = at + 1;
                        at = close < 0 ? text.Length : close + 1;
                    }
                    attributeEnd = at;
                }
                attributes.Add(new FxmlAttribute(name, value, start, valueStart, attributeEnd));
            }
        }
        return (text.Length, false, attributes);
    }
}
