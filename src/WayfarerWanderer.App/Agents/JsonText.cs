// From Passenger 914d39e52 src/Passenger.Workspace/JsonText.cs, MIT (notices/Passenger/LICENSE): only what an agent's
// configuration needs (SetMember, its layout and reader), its problems said in English strings in place of Words; the
// last member cut keeps a comment before it.
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Text;

namespace WayfarerWanderer.App.Agents;

/// <summary>A JSON file changed as text where its values stand (an agent's <c>mcpServers</c>): a member's value replaced
/// where it is, a member added after its object's last, indented as they are, one taken out with its line, the comments
/// and trailing commas the agents' readers take kept, every other character as it was.</summary>
public static class JsonText
{
    internal static readonly JsonSerializerOptions Written = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Whether a text reads as JSON: its document, else why it does not.</summary>
    internal static bool TryRead(string text, [NotNullWhen(true)] out Node? root, [NotNullWhen(false)] out string? problem)
    {
        try
        {
            (root, problem) = (new Reader(text).Document(), null);
            return true;
        }
        catch (MalformedException unreadable)
        {
            (root, problem) = (null, unreadable.Message);
            return false;
        }
    }

    /// <summary>The text with a member a path of members from its root names set (an agent's <c>mcpServers</c>,
    /// <c>wayfarer</c>), names taken as written: its value laid out (<see cref="Laid"/>) where one stands, else added after
    /// its object's last, each object the path lacks made around it; a null value takes the member out with its line, and
    /// changes nothing where the path does not reach one. Null with why when the text does not read as JSON, or its root or a
    /// member on the path is no object.</summary>
    public static (string? Text, string? Problem) SetMember(string text, IReadOnlyList<string> path, JsonNode? value)
    {
        if (!TryRead(text, out Node? root, out string? unread))
        {
            return (null, $"it does not read as JSON: {unread}");
        }
        if (root.Kind != Kind.Object)
        {
            return (null, "its root is not an object");
        }
        Layout layout = new(text, Unit(text, root));
        Node holder = root;
        for (int i = 0; i < path.Count; i++)
        {
            if (holder.Member(path[i]) is not { } member)
            {
                if (value is null)
                {
                    return (text, null);
                }
                JsonNode made = value.DeepClone();
                for (int j = path.Count - 1; j > i; j--)
                {
                    made = new JsonObject { [path[j]] = made };
                }
                return (layout.Add(holder, path[i], made), null);
            }
            if (i == path.Count - 1)
            {
                return (value is null ? layout.Remove(holder, member) : layout.RewriteLaid(member.Value, value), null);
            }
            if (member.Value.Kind != Kind.Object)
            {
                return (null, $"its {path[i]} is not an object");
            }
            holder = member.Value;
        }
        return (text, null);
    }

    /// <summary>A value written with each member and item of an object or array on a line of its own, a level of
    /// <paramref name="unit"/> in from the line holding it (which stands at <paramref name="indent"/>).</summary>
    public static string Laid(JsonNode? value, string unit = "  ", string eol = "\n", string indent = "") => value switch
    {
        JsonObject { Count: > 0 } members => "{" + string.Concat(members.Select((member, i) =>
            $"{eol}{indent}{unit}{JsonSerializer.Serialize(member.Key, Written)}: {Laid(member.Value, unit, eol, indent + unit)}{(i < members.Count - 1 ? "," : string.Empty)}"))
            + $"{eol}{indent}}}",
        JsonArray { Count: > 0 } items => "[" + string.Concat(items.Select((item, i) =>
            $"{eol}{indent}{unit}{Laid(item, unit, eol, indent + unit)}{(i < items.Count - 1 ? "," : string.Empty)}")) + $"{eol}{indent}]",
        _ => value?.ToJsonString(Written) ?? "null",
    };

    /// <summary>One level of the file's indentation: what its root's first property stands in from the root's own line,
    /// else two spaces.</summary>
    private static string Unit(string text, Node root)
    {
        if (root.Members.FirstOrDefault()?.Start is { } start && !Layout.SameLine(text, root.Start, start))
        {
            string inner = TextNavigation.IndentOf(text, start);
            string outer = TextNavigation.IndentOf(text, root.Start);
            if (inner.Length > outer.Length && inner.StartsWith(outer, StringComparison.Ordinal))
            {
                return inner[outer.Length..];
            }
        }
        return "  ";
    }

    /// <summary>The changes made in the text as it is laid out: its line break, its unit of indentation, and each object's
    /// own way of holding its members (each on a line of its own, or on the object's line).</summary>
    internal sealed class Layout
    {
        private readonly string eol;
        private readonly string unit;
        private string text;

        public Layout(string text, string unit)
        {
            this.text = text;
            this.unit = unit;
            eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        }

        /// <summary>A member added after the object's last, its value laid out (<see cref="Laid"/>) a level in from it where
        /// the object holds its members on lines of their own or holds none, else written on the object's line as the
        /// others are.</summary>
        public string Add(Node holder, string name, JsonNode value)
        {
            if (holder.Members.Count == 0 && SameLine(text, holder.Start, holder.Close))
            {
                string outer = TextNavigation.IndentOf(text, holder.Start);
                return Replace(holder.Start + 1, holder.Close, $"{eol}{outer}{unit}{Quoted(name)}: {Laid(value, unit, eol, outer + unit)}{eol}{outer}");
            }
            return Insert(holder, name, Lined(holder) ? Laid(value, unit, eol, MemberIndent(holder)) : value.ToJsonString(Written));
        }

        /// <summary>A member put after the object's last, on a line of its own indented as the others where they have
        /// lines of their own, else on the object's line; the last's trailing comma, if it has one, kept as the new one's.</summary>
        private string Insert(Node holder, string name, string written)
        {
            string member = $"{Quoted(name)}: {written}";
            if (holder.Members.Count == 0)
            {
                return SameLine(text, holder.Start, holder.Close)
                    ? Replace(holder.Start + 1, holder.Close, $" {member} ")
                    : Replace(holder.Start + 1, holder.Start + 1, $"{eol}{TextNavigation.IndentOf(text, holder.Start)}{unit}{member}");
            }
            Member last = holder.Members[^1];
            int after = last.Comma >= 0 ? last.Comma + 1 : last.Value.End;
            string comma = last.Comma >= 0 ? string.Empty : ",";
            string trailing = last.Comma >= 0 ? "," : string.Empty;
            return Lined(holder)
                ? Replace(after, after, $"{comma}{eol}{TextNavigation.IndentOf(text, last.Start)}{member}{trailing}")
                : Replace(after, after, $"{comma} {member}{trailing}");
        }

        /// <summary>A value written in its place, laid out (<see cref="Laid"/>) from the line it stands on.</summary>
        public string RewriteLaid(Node item, JsonNode value) => Replace(item.Start, item.End, Laid(value, unit, eol, TextNavigation.IndentOf(text, item.Start)));

        /// <summary>A member taken out as <see cref="Cut"/> takes one.</summary>
        public string Remove(Node holder, Member member)
        {
            int index = holder.Members.IndexOf(member);
            return Cut(holder, holder.Members.Count, member.Start, member.Value.End, member.Comma, index > 0 ? holder.Members[index - 1].Comma : -1);
        }

        /// <summary>A member (from <paramref name="start"/> to <paramref name="end"/>) taken out with its comma, and where
        /// it has a line of its own, with that line; the last without a comma of its own takes the one before it
        /// (<paramref name="before"/>); the only one leaves its object empty.</summary>
        private string Cut(Node holder, int count, int start, int end, int comma, int before)
        {
            if (count == 1)
            {
                return Replace(holder.Start + 1, holder.Close, string.Empty);
            }
            if (comma < 0)
            {
                // Wayfarer: a comment between the comma before it and it (the previous member's, as JSONC writes one) stays;
                // only that comma and the member, with its line where it has one of its own, go.
                ReadOnlySpan<char> between = text.AsSpan(before + 1, start - before - 1);
                if (!between.Contains("//", StringComparison.Ordinal) && !between.Contains("/*", StringComparison.Ordinal))
                {
                    return Replace(before, end, string.Empty);
                }
                int from = start, to = end;
                int memberLine = TextNavigation.LineStart(text, start);
                if (text.AsSpan(memberLine, start - memberLine).IsWhiteSpace())
                {
                    int rest = end;
                    while (rest < text.Length && text[rest] is ' ' or '\t')
                    {
                        rest++;
                    }
                    if (rest == text.Length || text[rest] is '\r' or '\n')
                    {
                        from = memberLine;
                        to = rest < text.Length && text[rest] == '\r' && rest + 1 < text.Length && text[rest + 1] == '\n' ? rest + 2 : Math.Min(rest + 1, text.Length);
                    }
                }
                Replace(from, to, string.Empty);
                return Replace(before, before + 1, string.Empty);
            }
            end = comma + 1;
            int lineStart = TextNavigation.LineStart(text, start);
            if (text.AsSpan(lineStart, start - lineStart).IsWhiteSpace())
            {
                int rest = end;
                while (rest < text.Length && text[rest] is ' ' or '\t')
                {
                    rest++;
                }
                if (rest == text.Length || text[rest] is '\r' or '\n')
                {
                    // Alone on its line: the line goes, its break with it.
                    start = lineStart;
                    end = rest < text.Length && text[rest] == '\r' && rest + 1 < text.Length && text[rest + 1] == '\n' ? rest + 2 : Math.Min(rest + 1, text.Length);
                    return Replace(start, end, string.Empty);
                }
            }
            while (end < text.Length && text[end] is ' ' or '\t')
            {
                end++;
            }
            return Replace(start, end, string.Empty);
        }

        private string Replace(int start, int end, string with) => text = string.Concat(text.AsSpan(0, start), with, text.AsSpan(end));

        /// <summary>Whether an object holds its members on lines of their own (its first is not on its brace's line).</summary>
        private bool Lined(Node holder) => holder.Members.Count > 0 ? !SameLine(text, holder.Start, holder.Members[0].Start) : !SameLine(text, holder.Start, holder.Close);

        /// <summary>Where a member of an object stands: as its others do, else a level in from the object's line.</summary>
        private string MemberIndent(Node holder) => holder.Members.Count > 0 ? TextNavigation.IndentOf(text, holder.Members[^1].Start) : TextNavigation.IndentOf(text, holder.Start) + unit;

        public static bool SameLine(string text, int from, int to) => text.AsSpan(from, to - from).IndexOfAny('\r', '\n') < 0;

        private static string Quoted(string name) => JsonSerializer.Serialize(name, Written);
    }

    internal enum Kind
    {
        Object,
        Array,
        Other,
    }

    /// <summary>A value where the text holds it: from its first character to just past its last, an object's members and
    /// closing brace.</summary>
    internal sealed class Node(Kind kind, int start)
    {
        public Kind Kind { get; } = kind;

        public int Start { get; } = start;

        public int End { get; set; }

        public int Close { get; set; }

        public List<Member> Members { get; } = [];

        /// <summary>An array's items, in order.</summary>
        public List<Node> Items { get; } = [];

        /// <summary>Where the comma after it stands, as an array's item; -1 for none.</summary>
        public int Comma { get; set; } = -1;

        /// <summary>The last member of that name, the one a reader takes.</summary>
        public Member? Member(string name) => Members.LastOrDefault(m => m.Name == name);
    }

    /// <summary>An object's member: its name, where its name's quote stands, its value and the comma after it (-1 for none).</summary>
    internal sealed class Member(string name, int start, Node value)
    {
        public string Name { get; } = name;

        public int Start { get; } = start;

        public Node Value { get; } = value;

        public int Comma { get; set; } = -1;
    }

    /// <summary>Why a text does not read as JSON.</summary>
    internal sealed class MalformedException(string why, Exception? inner = null) : Exception(why, inner);

    /// <summary>JSON as the agents read their configuration (comments and trailing commas allowed), into where each value
    /// stands; a text that does not read is a <see cref="MalformedException"/>.</summary>
    internal sealed class Reader(string text)
    {
        /// <summary>How deep values are read inside one another: past what any file written by hand reaches, and short of
        /// what this reader reaches on a thread's stack.</summary>
        private const int DeepestNesting = 256;

        private int at;
        private int nesting;

        public Node Document()
        {
            if (text.Length > 0 && text[0] == '﻿')
            {
                at = 1;
            }
            Node root = Value();
            Trivia();
            return at < text.Length ? throw new MalformedException(At("more follows its value", at)) : root;
        }

        private static string At(string what, int at) => string.Create(CultureInfo.InvariantCulture, $"{what} at {at}");

        private Node Value()
        {
            Trivia();
            if (at >= text.Length)
            {
                throw new MalformedException("it ends where a value should be");
            }
            if (++nesting > DeepestNesting || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                throw new MalformedException(At("it is nested too deeply to read", at));
            }
            Node value = text[at] switch
            {
                '{' => Object(),
                '[' => Array(),
                '"' => String(),
                _ => Literal(),
            };
            nesting--;
            return value;
        }

        private Node Object()
        {
            Node node = new(Kind.Object, at++);
            while (true)
            {
                Trivia();
                if (at >= text.Length)
                {
                    throw new MalformedException("an object is not closed");
                }
                if (text[at] == '}')
                {
                    node.Close = at++;
                    node.End = at;
                    return node;
                }
                if (text[at] != '"')
                {
                    throw new MalformedException(At("a property's name is not quoted", at));
                }
                int start = at;
                Node key = String();
                string name;
                try
                {
                    name = JsonSerializer.Deserialize<string>(text.AsSpan(key.Start, key.End - key.Start)) ?? string.Empty;
                }
                catch (JsonException unreadable)
                {
                    throw new MalformedException(At("a property's name does not read", start), unreadable);
                }
                Trivia();
                if (at >= text.Length || text[at] != ':')
                {
                    throw new MalformedException(At("a property's name is not followed by ':'", at));
                }
                at++;
                Member member = new(name, start, Value());
                node.Members.Add(member);
                member.Comma = Comma('}', property: true);
            }
        }

        private Node Array()
        {
            Node node = new(Kind.Array, at++);
            while (true)
            {
                Trivia();
                if (at >= text.Length)
                {
                    throw new MalformedException("an array is not closed");
                }
                if (text[at] == ']')
                {
                    node.Close = at++;
                    node.End = at;
                    return node;
                }
                Node item = Value();
                node.Items.Add(item);
                item.Comma = Comma(']', property: false);
            }
        }

        /// <summary>Where the comma after an object's or an array's entry is, past the white space and comments before it;
        /// -1 where <paramref name="close"/> ends the collection next instead, which is left to read.</summary>
        private int Comma(char close, bool property)
        {
            Trivia();
            if (at < text.Length && text[at] == ',')
            {
                return at++;
            }
            if (at >= text.Length || text[at] != close)
            {
                throw new MalformedException(At($"{(property ? "a property" : "an item")} is followed by neither ',' nor '{close}'", at));
            }
            return -1;
        }

        private Node String()
        {
            Node node = new(Kind.Other, at++);
            while (at < text.Length && text[at] != '"')
            {
                at += text[at] == '\\' ? 2 : 1;
            }
            if (at >= text.Length)
            {
                throw new MalformedException("a string is not closed");
            }
            node.End = ++at;
            return node;
        }

        private Node Literal()
        {
            Node node = new(Kind.Other, at);
            while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not (',' or '}' or ']' or '/'))
            {
                at++;
            }
            if (at == node.Start)
            {
                throw new MalformedException(At("no value", at));
            }
            node.End = at;
            return node;
        }

        /// <summary>Passes over whitespace and comments.</summary>
        private void Trivia()
        {
            while (at < text.Length)
            {
                if (char.IsWhiteSpace(text[at]))
                {
                    at++;
                }
                else if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '/')
                {
                    while (at < text.Length && text[at] is not ('\r' or '\n'))
                    {
                        at++;
                    }
                }
                else if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '*')
                {
                    int end = text.IndexOf("*/", at + 2, StringComparison.Ordinal);
                    at = end < 0 ? throw new MalformedException("a comment is not closed") : end + 2;
                }
                else
                {
                    return;
                }
            }
        }
    }
}
