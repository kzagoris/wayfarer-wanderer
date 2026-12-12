using Passenger.Text;

namespace WayfarerWanderer.App;

/// <summary>The syntactic chain Extend Selection falls back to where no language server answers selection ranges:
/// the word at the caret, a literal's or comment's contents then the whole literal, the contents of the enclosing
/// brackets then the bracketed pair, the trimmed line then the whole line, the enclosing blocks, and the whole
/// document. Brackets inside strings, characters and comments are not brackets, so a <c>"("</c> opens nothing.
/// Each step is the smallest candidate that strictly contains the selection before it.</summary>
public static class SelectionExpander
{
    /// <summary>The next wider range in the chain after <paramref name="current"/>: the smallest of the word, the
    /// enclosing literal or comment (contents first, then whole), the enclosing bracket pairs (contents first, then
    /// whole), the trimmed then whole line, and the whole document that strictly contains it; null past the document.</summary>
    public static TextRange? NextRange(TextSnapshot text, TextRange current)
    {
        string source = text.ToString();
        List<TextRange> candidates = [];
        void Add(int start, int end)
        {
            if (end > start)
            {
                candidates.Add(TextRange.FromBounds(start, end));
            }
        }

        if (WordAt(source, current.Start) is { } word)
        {
            Add(word.Start, word.End);
        }
        List<Literal> literals = Literals(source);
        foreach (Literal literal in literals)
        {
            Add(literal.InnerStart, literal.InnerEnd);
            Add(literal.Start, literal.End);
        }
        foreach ((int open, int close) in Brackets(source, literals))
        {
            Add(open + 1, close);
            Add(open, close + 1);
            // A generic pair's type name with its arguments: List<Integer> between Integer and the outer list.
            if (source[open] == '<')
            {
                int typeStart = open;
                while (typeStart > 0 && (IsWord(source[typeStart - 1]) || source[typeStart - 1] == '.'))
                {
                    typeStart--;
                }
                if (typeStart < open)
                {
                    Add(typeStart, close + 1);
                }
            }
        }
        if (text.Length > 0)
        {
            LineSpan line = text.GetLine(text.GetLineFromOffset(Math.Clamp(current.Start, 0, text.Length)));
            int start = line.Start, end = line.End;
            while (start < end && char.IsWhiteSpace(source[start]))
            {
                start++;
            }
            while (end > start && char.IsWhiteSpace(source[end - 1]))
            {
                end--;
            }
            Add(start, end);
            Add(line.Start, line.End);
        }
        Add(0, source.Length);

        TextRange? best = null;
        foreach (TextRange candidate in candidates)
        {
            if (candidate.Start > current.Start || candidate.End < current.End || candidate.Length <= current.Length)
            {
                continue;
            }
            if (best is null || candidate.Length < best.Value.Length
                || (candidate.Length == best.Value.Length && candidate.Start > best.Value.Start))
            {
                best = candidate;
            }
        }
        return best;
    }

    /// <summary>A string, character or comment, whole and with its delimiters left off its contents.</summary>
    private readonly record struct Literal(int Start, int End, int InnerStart, int InnerEnd);

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static TextRange? WordAt(string source, int at)
    {
        int pos = Math.Clamp(at, 0, source.Length);
        if (pos >= source.Length || !IsWord(source[pos]))
        {
            if (pos > 0 && IsWord(source[pos - 1]))
            {
                pos--;
            }
            else
            {
                return null;
            }
        }
        int start = pos;
        while (start > 0 && IsWord(source[start - 1]))
        {
            start--;
        }
        int end = pos + 1;
        while (end < source.Length && IsWord(source[end]))
        {
            end++;
        }
        return TextRange.FromBounds(start, end);
    }

    /// <summary>Every string (text blocks included), character and comment in the text, in order.</summary>
    private static List<Literal> Literals(string source)
    {
        List<Literal> literals = [];
        int i = 0;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                int start = i;
                i += 2;
                int inner = i;
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }
                literals.Add(new Literal(start, i, inner, i));
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                int start = i;
                i += 2;
                int inner = i;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    i++;
                }
                int innerEnd = Math.Min(i, source.Length);
                i = Math.Min(i + 2, source.Length);
                literals.Add(new Literal(start, i, inner, innerEnd));
            }
            else if (c == '"' && i + 2 < source.Length && source[i + 1] == '"' && source[i + 2] == '"')
            {
                int start = i;
                i += 3;
                int inner = i;
                int close = source.IndexOf("\"\"\"", i, StringComparison.Ordinal);
                int innerEnd = close >= 0 ? close : source.Length;
                i = close >= 0 ? close + 3 : source.Length;
                literals.Add(new Literal(start, i, inner, innerEnd));
            }
            else if (c == '"')
            {
                int start = i;
                i++;
                int inner = i;
                while (i < source.Length && source[i] != '\n')
                {
                    if (source[i] == '\\')
                    {
                        i = Math.Min(i + 2, source.Length);
                        continue;
                    }
                    if (source[i] == '"')
                    {
                        break;
                    }
                    i++;
                }
                int innerEnd = i;
                if (i < source.Length && source[i] == '"')
                {
                    i++;
                }
                literals.Add(new Literal(start, i, inner, innerEnd));
            }
            else if (c == '\'')
            {
                int start = i;
                i++;
                int inner = i;
                while (i < source.Length && source[i] != '\n' && source[i] != '\'')
                {
                    i += source[i] == '\\' ? 2 : 1;
                }
                if (i < source.Length && source[i] == '\'')
                {
                    literals.Add(new Literal(start, i + 1, inner, i));
                    i++;
                }
                else
                {
                    i = start + 1;
                }
            }
            else
            {
                i++;
            }
        }
        return literals;
    }

    /// <summary>Each matched bracket pair outside strings, characters and comments, as its opener and closer.</summary>
    private static List<(int Open, int Close)> Brackets(string source, List<Literal> literals)
    {
        bool[] skipped = new bool[source.Length];
        foreach (Literal literal in literals)
        {
            for (int i = literal.Start; i < literal.End && i < skipped.Length; i++)
            {
                skipped[i] = true;
            }
        }
        List<(int, int)> pairs = [];
        List<(char Opener, int At)> stack = [];
        static bool Matches(char opener, char closer) => opener switch
        {
            '(' => closer == ')',
            '[' => closer == ']',
            '{' => closer == '}',
            '<' => closer == '>',
            _ => false,
        };
        for (int i = 0; i < source.Length; i++)
        {
            if (skipped[i])
            {
                continue;
            }
            char c = source[i];
            if (c is '(' or '[' or '{' || c == '<' && IsGenericOpen(source, skipped, i))
            {
                stack.Add((c, i));
            }
            else if (c is ')' or ']' or '}' or '>')
            {
                for (int k = stack.Count - 1; k >= 0; k--)
                {
                    if (!Matches(stack[k].Opener, c))
                    {
                        continue;
                    }
                    pairs.Add((stack[k].At, i));
                    stack.RemoveRange(k, stack.Count - k);
                    break;
                }
            }
        }
        return pairs;
    }

    /// <summary>The type-and-keyword words a generic list may follow a space after: a declaration's own word,
    /// or a modifier before a method's type parameters.</summary>
    private static readonly HashSet<string> GenericPreceders =
        ["class", "interface", "enum", "record", "fun", "typealias", "public", "private", "protected",
         "static", "final", "abstract", "sealed", "open", "suspend", "inline", "operator", "infix",
         "external", "override"];

    /// <summary>Whether the <c>&lt;</c> at <paramref name="at"/> opens a generic argument or parameter list, not a
    /// comparison: it stands hard against a type (or a space after a declaration word or modifier, as in
    /// <c>fun &lt;T&gt;</c>), and the list to its matching <c>&gt;</c> on the same line holds only a type's
    /// characters: words, dots, commas, <c>?</c>, single <c>&amp;</c> bounds, spaces and nested lists. A
    /// comparison (<c>a &lt; b &amp;&amp; c &gt; d</c>) holds operators, or stands spaced after an expression.</summary>
    private static bool IsGenericOpen(string source, bool[] skipped, int at)
    {
        if (at == 0)
        {
            return false;
        }
        char before = source[at - 1];
        if (IsWord(before))
        {
            int start = at - 1;
            while (start > 0 && IsWord(source[start - 1]))
            {
                start--;
            }
            if (char.IsDigit(source[start]))
            {
                return false;
            }
        }
        else if (before == '>')
        {
            // A nested list's closer, as in List<List<Integer>>: the inner '<' stands against List (checked there).
        }
        else if (before is ' ' or '\t')
        {
            int end = at - 1;
            while (end > 0 && source[end - 1] is ' ' or '\t')
            {
                end--;
            }
            int start = end;
            while (start > 0 && IsWord(source[start - 1]))
            {
                start--;
            }
            if (start == end || !GenericPreceders.Contains(source[start..end]))
            {
                return false;
            }
        }
        else
        {
            return false;
        }
        int depth = 0;
        for (int i = at; i < source.Length; i++)
        {
            if (skipped[i])
            {
                return false;
            }
            char c = source[i];
            if (c is '\n' or '\r')
            {
                return false;
            }
            if (c == '<')
            {
                depth++;
            }
            else if (c == '>')
            {
                depth--;
                if (depth == 0)
                {
                    return true;
                }
            }
            else if (c == '&')
            {
                if (i + 1 < source.Length && source[i + 1] == '&')
                {
                    return false;
                }
            }
            else if (!IsWord(c) && c is not ('.' or ',' or '?' or ' ' or '\t'))
            {
                return false;
            }
        }
        return false;
    }
}
