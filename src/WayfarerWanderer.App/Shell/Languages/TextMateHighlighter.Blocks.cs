using System.Text;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Languages;

/// <summary>The blocks of code around an offset, read from the colours of the text as it stands once a pass has caught up
/// with it, as <see cref="PairAt"/> reads a bracket's pair: what holds a caret while new problems wait.</summary>
public sealed partial class TextMateHighlighter : ICodeBlocks
{
    /// <summary>How far back a block's header is read, in lines from its brace: a declaration over several lines, no more.</summary>
    private const int HeaderLines = 30;

    public IReadOnlyList<CodeBlock>? BlocksAround(TextSnapshot text, int offset, int levels)
    {
        if (!grammar.CodeBrackets || !Settled(text) || offset < 0 || offset > text.Length)
        {
            return null;
        }
        List<CodeBlock> found = [];
        if (text.Length == 0)
        {
            return found;
        }
        int line = text.GetLineFromOffset(offset);
        int lowest = Math.Max(0, line - NearLines);
        int closers = 0;
        for (int at = line; at >= lowest && found.Count < levels; at--)
        {
            ReadOnlySpan<char> chars = LineChars(text, at, out int lineStart);
            GrammarSpan[] spans = table![at].Spans;
            for (int column = at == line ? Math.Min(offset - lineStart, chars.Length) - 1 : chars.Length - 1; column >= 0 && found.Count < levels; column--)
            {
                char c = chars[column];
                if (c is not ('{' or '}') || KindIn(spans, column) != TokenKind.Text)
                {
                    continue;
                }
                if (c == '}')
                {
                    closers++;
                }
                else if (closers > 0)
                {
                    closers--;
                }
                else
                {
                    found.Add(Block(text, lineStart + column, at));
                    // Reading the block went over other lines: this one is read again.
                    chars = LineChars(text, at, out lineStart);
                }
            }
        }
        return found;
    }

    public bool? BracketsClosed(TextSnapshot text) =>
        !grammar.CodeBrackets || !Settled(text) ? null : table!.Count == 0 || table[table.Count - 1].EndDepth == 0;

    /// <summary>The block whose brace is at <paramref name="open"/>, on <paramref name="line"/>.</summary>
    private CodeBlock Block(TextSnapshot text, int open, int line)
    {
        BracePair? pair = PairAt(text, open);
        (int headerStart, string header) = Header(text, open, line);
        return new CodeBlock(headerStart, open, pair is { } found ? found.Matching.Start : -1, header);
    }

    /// <summary>The code that heads the brace at <paramref name="open"/>, read back from it to the semicolon, brace or
    /// unclosed parenthesis before it, or to the end of the line before where the brace's own line holds code (a statement
    /// of Kotlin ends with its line), its strings and comments blanked; and where it starts.</summary>
    private (int Start, string Header) Header(TextSnapshot text, int open, int line)
    {
        StringBuilder reversed = new();
        int parens = 0;
        int start = open;
        int lowest = Math.Max(0, line - HeaderLines);
        for (int at = line; at >= lowest; at--)
        {
            ReadOnlySpan<char> chars = LineChars(text, at, out int lineStart);
            GrammarSpan[] spans = table![at].Spans;
            if (at != line)
            {
                if (parens == 0 && reversed.ToString().Trim().Length > 0)
                {
                    break;
                }
                reversed.Append('\n');
            }
            for (int column = at == line ? open - lineStart - 1 : chars.Length - 1; column >= 0; column--)
            {
                char c = chars[column];
                TokenKind kind = KindIn(spans, column);
                bool code = kind is not (TokenKind.Comment or TokenKind.DocComment or TokenKind.String or TokenKind.StringEscape);
                if (code && kind == TokenKind.Text && parens == 0 && c is ';' or '{' or '}' or '(')
                {
                    return (SkipSpace(text, start), Reverse(reversed));
                }
                if (code && kind == TokenKind.Text)
                {
                    parens += c switch { ')' => 1, '(' => -1, _ => 0 };
                }
                reversed.Append(code ? c : ' ');
                start = lineStart + column;
            }
        }
        return (SkipSpace(text, start), Reverse(reversed));
    }

    private static int SkipSpace(TextSnapshot text, int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at]))
        {
            at++;
        }
        return at;
    }

    private static string Reverse(StringBuilder reversed)
    {
        char[] chars = new char[reversed.Length];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = reversed[chars.Length - 1 - i];
        }
        return new string(chars);
    }
}
