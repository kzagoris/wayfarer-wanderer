using System.Text.RegularExpressions;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Languages;

/// <summary>Where the lines of a text begin, as its grammar reads them (<see cref="TextMateHighlighter.StringLinesNow"/>): inside a
/// string, or in a YAML block scalar; <paramref name="Within"/> where the place read from stands in either, <paramref name="EndsWithin"/> where
/// the place read to stands in a string.</summary>
internal sealed record StringLinesRead(IReadOnlySet<int> Strings, IReadOnlySet<int> Scalars, bool Within, bool EndsWithin);

/// <summary>What strings hold of the white space beginning the lines of a paste (Passenger has it for C# in <c>StringLines.Pasted</c>).
/// Most languages' strings keep all of it. A Java text block, a Kotlin raw string whose indentation is trimmed off it and a YAML block
/// scalar share an indentation that is the code's: it goes with the block, and what is past it stays. Whatever cannot be told
/// is left as it was copied.</summary>
internal static partial class PastedStringLines
{
    private const string Quotes = "\"\"\"";

    /// <summary>Text larger than this is not scanned on the UI thread for what its language's own rule keeps.</summary>
    private const int LargestScanned = 4_000_000;

    /// <summary>Whether a paste in the language is written in the file's indentation and moved: not where indentation is the text's
    /// own (plain text, Markdown's code blocks).</summary>
    public static bool Reindents(Language? language) => language is not null && language != Language.PlainText && language != Language.Markdown;

    /// <summary>What strings hold of the lines pasted from one offset to another; null for a language with no strings to tell.</summary>
    public static PastedStrings? Of(Language? language, IHighlighter? colours, TextSnapshot text, int start, int end)
    {
        while (colours is CarriedColours over)
        {
            colours = over.Syntax;
        }
        if (language is null || colours is not TextMateHighlighter { Failure: null } grammar)
        {
            return null;
        }
        int first = text.GetLineFromOffset(start);
        int last = text.GetLineFromOffset(end);
        PastedStrings asItCame = PastedStrings.Whole(Enumerable.Range(first, last - first + 1));
        Func<TextSnapshot, IReadOnlySet<int>>? literals = language == Language.Xml ? LiteralLines.XmlText
            : language == Language.Html ? LiteralLines.Preformatted
            : language == Language.Dockerfile ? LiteralLines.Heredocs : null;
        if ((literals is not null && text.Length > LargestScanned) || last - first > PastedBlock.MostLines || grammar.StringLinesNow(text, start, end) is not { } read)
        {
            return asItCame;
        }
        if (language == Language.Yaml)
        {
            return read.Within ? new PastedStrings(new Dictionary<int, int>(), InText: true)
                : Enumerable.Range(first, last - first + 1).Any(line => NamesIndentation().IsMatch(text.GetLineText(line))) ? asItCame
                : Scalars(text, read.Scalars, first, last);
        }
        HashSet<int> inside = [.. read.Strings, .. literals?.Invoke(text) ?? new HashSet<int>()];
        if (language == Language.Java && read.Within)
        {
            // Text put in a text block moves whole, unless it ends the block.
            return read.EndsWithin && Enumerable.Range(first + 1, last - first).All(inside.Contains) ? new PastedStrings(new Dictionary<int, int>(), InText: true) : asItCame;
        }
        if (read.Within)
        {
            inside.Add(first);
        }
        Dictionary<int, int> own = inside.Where(line => line >= first && line <= last).ToDictionary(line => line, _ => 0);
        if ((language == Language.Java || language == Language.Kotlin) && !read.Within)
        {
            foreach ((int from, int to) in Runs(read.Strings, first + 1, last))
            {
                // One the paste does not end is not known whole.
                if (!read.Strings.Contains(to + 1))
                {
                    Share(text, from, to, language == Language.Java ? Shared(text, from, to, all: true) : Trimmed(text, from, to), own);
                }
            }
        }
        return new PastedStrings(own);
    }

    /// <summary>A YAML block scalar's header that names its own indentation ("|2"), which is counted from a key that may stand
    /// anywhere on its line, and which the grammar tells no scalar by.</summary>
    [GeneratedRegex(@"[|>][+-]?[1-9][+-]?[ \t]*(#.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex NamesIndentation();

    /// <summary>The block scalars' shared indentation, their first line's with text.</summary>
    private static PastedStrings Scalars(TextSnapshot text, IReadOnlySet<int> scalars, int first, int last)
    {
        Dictionary<int, int> own = [];
        foreach ((int from, int to) in Runs(scalars, first, last))
        {
            int line = from;
            while (line < to && string.IsNullOrWhiteSpace(text.GetLineText(line)))
            {
                line++;
            }
            string content = text.GetLineText(line);
            Share(text, from, to, content[..TextNavigation.IndentLength(content)], own);
        }
        return new PastedStrings(own);
    }

    /// <summary>The white space Kotlin's <c>trimIndent()</c> or <c>trimMargin()</c> takes off every line of a raw string, where the
    /// string is written to have it taken and says all it holds; null where all of it is the string's.</summary>
    private static string? Trimmed(TextSnapshot text, int from, int to)
    {
        string closing = text.GetLineText(to);
        int end = closing.IndexOf(Quotes, StringComparison.Ordinal);
        // An expression in the string may bring lines of its own, which would have to be trimmed with them.
        if (end < 0 || closing.LastIndexOf(Quotes, StringComparison.Ordinal) != end || !text.GetLineText(from - 1).TrimEnd().EndsWith(Quotes, StringComparison.Ordinal)
            || Enumerable.Range(from, to - from).Any(line => text.GetLineText(line).Contains(Quotes, StringComparison.Ordinal))
            || Enumerable.Range(from, to - from + 1).Any(line => text.GetLineText(line).Contains('$', StringComparison.Ordinal)))
        {
            return null;
        }
        ReadOnlySpan<char> after = closing.AsSpan(end + Quotes.Length);
        bool blank = string.IsNullOrWhiteSpace(closing[..end]);
        return after.StartsWith(".trimIndent()", StringComparison.Ordinal) ? Shared(text, from, to, all: !blank)
            : after.StartsWith(".trimMargin()", StringComparison.Ordinal)
                && Enumerable.Range(from, to - from + (blank ? 0 : 1)).All(line => text.GetLineText(line).TrimStart().StartsWith('|')) ? Shared(text, from, to, all: true)
            : null;
    }

    /// <summary>The white space every line with text begins with, the last (a text block's closing quotes) among them where
    /// <paramref name="all"/>; null where they begin in tabs and spaces that differ, which no one move keeps apart.</summary>
    private static string? Shared(TextSnapshot text, int from, int to, bool all)
    {
        string? shared = null;
        for (int line = from; line <= (all ? to : to - 1); line++)
        {
            string content = text.GetLineText(line);
            if (string.IsNullOrWhiteSpace(content))
            {
                continue;
            }
            string lead = content[..TextNavigation.IndentLength(content)];
            if (shared is null || shared.StartsWith(lead, StringComparison.Ordinal))
            {
                shared = lead;
            }
            else if (!lead.StartsWith(shared, StringComparison.Ordinal))
            {
                return null;
            }
        }
        return shared;
    }

    /// <summary>Gives a string's lines their shared indentation as the code's; all stay where one with text has not got it.</summary>
    private static void Share(TextSnapshot text, int from, int to, string? shared, Dictionary<int, int> own)
    {
        for (int line = from; line <= to; line++)
        {
            string content = text.GetLineText(line);
            int lead = TextNavigation.IndentLength(content);
            own[line] = shared is null ? 0 : content.StartsWith(shared, StringComparison.Ordinal) ? shared.Length
                // A blank line, or closing quotes standing left of the text, whose indentation is all the code's.
                : shared.StartsWith(content.AsSpan(0, lead), StringComparison.Ordinal) ? lead : 0;
        }
    }

    /// <summary>The stretches of lines that follow each other, from one line to another.</summary>
    private static IEnumerable<(int From, int To)> Runs(IReadOnlySet<int> lines, int first, int last)
    {
        int? from = null;
        for (int line = first; line <= last + 1; line++)
        {
            bool within = line <= last && lines.Contains(line);
            if (within)
            {
                from ??= line;
            }
            else if (from is { } began)
            {
                from = null;
                yield return (began, line - 1);
            }
        }
    }
}
